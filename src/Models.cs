using System;
using System.Text;

namespace NowPlaying
{
    // What the current playback item actually is. Only a Track can be liked or added to a
    // playlist; episodes, ads, API local files and unknown items must never be resolved into a
    // track by searching.
    internal enum PlaybackItemKind
    {
        None,
        Track,
        Episode,
        Advertisement,
        LocalFile,
        Unknown
    }

    internal sealed class TrackInfo
    {
        public bool HasSession { get; set; }
        // Track is the default because the local Windows media session only reports songs and its
        // reader constructs TrackInfo without a type. API parsing always sets the kind explicitly;
        // TrackInfo.Empty() sets None.
        public PlaybackItemKind ItemKind { get; set; } = PlaybackItemKind.Track;
        public string Source { get; set; }
        public string SourceAppId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }
        public int? Year { get; set; }
        public string StatusMessage { get; set; }
        public bool IsPlaying { get; set; }
        public bool CanTogglePlayPause { get; set; }
        public bool CanSkipNext { get; set; }
        public bool CanSkipPrevious { get; set; }
        public double Progress { get; set; }
        public double DurationMs { get; set; }
        public string SpotifyId { get; set; }
        public string DeviceName { get; set; }
        public string CoverUrl { get; set; }
        public byte[] CoverBytes { get; set; }
        public DateTime ReadAtUtc { get; set; }

        public string Key
        {
            get
            {
                // Fields are length-prefixed so a separator inside a title, artist or album cannot
                // collide with a different (title, artist, album) tuple. Backslashes and the old
                // \u001f separator are escaped, so a new key never contains a raw \u001f and can
                // never equal an old raw-separator key (old index entries stay inert until trimmed
                // and re-cached).
                string title = EscapeKeyPart(Title);
                string artist = EscapeKeyPart(Artist);
                string album = EscapeKeyPart(Album);
                return "v2:" + title.Length + ":" + title +
                       artist.Length + ":" + artist +
                       album.Length + ":" + album;
            }
        }

        public bool HasCover
        {
            get { return CoverBytes != null && CoverBytes.Length > 0; }
        }

        public bool IsTrack
        {
            get { return ItemKind == PlaybackItemKind.Track; }
        }

        // A track is actionable only when Spotify can identify it: an API track with a usable id,
        // or a local-session track (which has no id and is resolved through playback/search).
        // API local files (is_local), episodes, ads and idless API items are deliberately not
        // actionable; searching their title could like or add a different song.
        public bool SupportsLibraryActions
        {
            get
            {
                if (!HasSession || ItemKind != PlaybackItemKind.Track) return false;
                return string.Equals(Source, "local", StringComparison.Ordinal) ||
                       !string.IsNullOrEmpty(SpotifyId);
            }
        }

        public bool IsSameSong(TrackInfo other)
        {
            if (other == null) return false;
            // A frame with no title has no song identity: blank metadata (for example during an
            // API gap) must never match another blank frame as "the same song".
            if (string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(other.Title)) return false;
            if (!SameText(Title, other.Title)) return false;

            // Windows media sessions do not always expose an artist, so the artist may only
            // be compared when both sides have one.
            if (string.IsNullOrWhiteSpace(Artist) || string.IsNullOrWhiteSpace(other.Artist)) return true;
            return SameText(Artist, other.Artist);
        }

        private static bool SameText(string left, string right)
        {
            return string.Equals((left ?? string.Empty).Trim(), (right ?? string.Empty).Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string EscapeKeyPart(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.IndexOf('\\') < 0 && value.IndexOf('\u001f') < 0) return value;

            var builder = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                if (c == '\\') builder.Append("\\\\");
                else if (c == '\u001f') builder.Append("\\u001f");
                else builder.Append(c);
            }
            return builder.ToString();
        }

        public static TrackInfo Empty()
        {
            return new TrackInfo
            {
                HasSession = false,
                ItemKind = PlaybackItemKind.None,
                Title = string.Empty,
                Artist = string.Empty,
                Album = string.Empty,
                SpotifyId = string.Empty,
                Progress = 0,
                CanTogglePlayPause = false,
                CanSkipNext = false,
                CanSkipPrevious = false,
                ReadAtUtc = DateTime.UtcNow
            };
        }
    }

    internal sealed class PlaylistInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string OwnerId { get; set; }
        public string SnapshotId { get; set; }
        public bool Collaborative { get; set; }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }
}

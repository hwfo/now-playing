using System;

namespace NowPlaying
{
    internal sealed class TrackInfo
    {
        public bool HasSession { get; set; }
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
                return (Title ?? string.Empty) + "\u001f" +
                       (Artist ?? string.Empty) + "\u001f" +
                       (Album ?? string.Empty);
            }
        }

        public bool HasCover
        {
            get { return CoverBytes != null && CoverBytes.Length > 0; }
        }

        public bool IsSameSong(TrackInfo other)
        {
            if (other == null) return false;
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

        public static TrackInfo Empty()
        {
            return new TrackInfo
            {
                HasSession = false,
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
        public bool Editable { get; set; }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }
}

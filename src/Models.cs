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

        public static TrackInfo Empty()
        {
            return new TrackInfo
            {
                HasSession = false,
                Title = string.Empty,
                Artist = string.Empty,
                Album = string.Empty,
                Progress = 0,
                CanTogglePlayPause = false,
                CanSkipNext = false,
                CanSkipPrevious = false,
                ReadAtUtc = DateTime.UtcNow
            };
        }
    }
}

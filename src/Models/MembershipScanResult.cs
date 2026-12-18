namespace NowPlaying.Models
{
    internal sealed class MembershipScanResult
    {
        public int Attempted { get; set; }
        public int Applied { get; set; }
        public int Failed { get; set; }
        public int Incomplete { get; set; }
        public int Throttled { get; set; }
        public bool Stopped { get; set; }
        public bool Dirty { get; set; }
    }
}

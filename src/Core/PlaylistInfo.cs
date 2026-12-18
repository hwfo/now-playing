namespace NowPlaying.Core
{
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

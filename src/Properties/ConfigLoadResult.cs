namespace NowPlaying.Properties
{
    internal sealed class ConfigLoadResult
    {
        public ConfigLoadResult(UserSettings config, ConfigLoadStatus status,
            string error = null, string backupPath = null)
        {
            Config = config;
            Status = status;
            Error = error;
            BackupPath = backupPath;
        }

        public UserSettings Config { get; }
        public ConfigLoadStatus Status { get; }

        // A short non-secret diagnostic (JSON path/line or IO exception type/message).
        public string Error { get; }

        // Where an unreadable file was copied, if preservation succeeded.
        public string BackupPath { get; }

        public bool Failed
        {
            get { return Status == ConfigLoadStatus.Failed; }
        }
    }
}

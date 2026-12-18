using System.Drawing;

namespace NowPlaying.Presentation.Forms
{
    // The pure, user-visible connection state the dialog shows: status text/colour, connect button
    // label, whether Disconnect is available, and the full non-secret reason for screen readers.
    internal sealed class ConnectionUiState
    {
        public ConnectionUiState(string statusText, Color statusColor, string connectButtonText,
            bool disconnectEnabled, string accessibleDescription)
        {
            StatusText = statusText;
            StatusColor = statusColor;
            ConnectButtonText = connectButtonText;
            DisconnectEnabled = disconnectEnabled;
            AccessibleDescription = accessibleDescription;
        }

        public string StatusText { get; }
        public Color StatusColor { get; }
        public string ConnectButtonText { get; }
        public bool DisconnectEnabled { get; }
        public string AccessibleDescription { get; }
    }
}

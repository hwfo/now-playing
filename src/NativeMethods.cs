using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace NowPlaying
{
    internal static class NativeMethods
    {
        public const int WmNcLButtonDown = 0xA1;
        public const int HtCaption = 0x2;
        public const int WmSysCommand = 0x0112;
        public const int ScMinimize = 0xF020;

        public const int DwmwaUseImmersiveDarkMode = 20;
        public const int DwmwaWindowCornerPreference = 33;
        public const int DwmwaBorderColor = 34;
        public const int DwmwcpRound = 2;

        public const int AttachParentProcess = -1;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AttachConsole(int processId);

        public static void EnableDarkTitleBar(IntPtr handle)
        {
            TrySetDwm(handle, DwmwaUseImmersiveDarkMode, 1);
            TrySetDwm(handle, DwmwaWindowCornerPreference, DwmwcpRound);
            TrySetDwm(handle, DwmwaBorderColor, ColorTranslator.ToWin32(Theme.Border));
        }

        private static void TrySetDwm(IntPtr handle, int attribute, int value)
        {
            try
            {
                DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
            }
            catch
            {
                // DWM attributes are cosmetic and are absent on older Windows versions.
            }
        }
    }
}

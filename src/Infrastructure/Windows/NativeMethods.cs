using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Serilog;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Presentation.Controls;

namespace NowPlaying.Infrastructure.Windows
{
    internal static class NativeMethods
    {
        private static readonly LogThrottle Warnings = new LogThrottle();
        public const int WmNcLButtonDown = 0xA1;
        public const int HtCaption = 0x2;
        public const int WmSysCommand = 0x0112;
        public const int ScMinimize = 0xF020;

        public const int WsExTopmost = 0x00000008;

        public const int GwlExStyle = -20;
        public const int HwndTopMost = -1;
        public const uint SwpNoSize = 0x0001;
        public const uint SwpNoMove = 0x0002;
        public const uint SwpNoActivate = 0x0010;

        public const int DwmwaUseImmersiveDarkMode = 20;
        public const int DwmwaWindowCornerPreference = 33;
        public const int DwmwaBorderColor = 34;
        public const int DwmwcpRound = 2;
        public const int DwmwcpDoNotRound = 1;
        public const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo,
            [MarshalAs(UnmanagedType.Bool)] bool attach);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        public static bool? HasTopMostStyle(IntPtr handle)
        {
            int style = GetWindowLong(handle, GwlExStyle);
            int error = Marshal.GetLastPInvokeError();
            if (style == 0 && error != 0)
            {
                WarnWin32("reading the card window style", error);
                return null;
            }
            Warnings.ResetCategory("reading the card window style");
            return (style & WsExTopmost) != 0;
        }

        // Sets the topmost band directly. Setting Form.TopMost again is a no-op while the
        // property still reads true, so this is what actually restores a dropped style.
        public static void ApplyTopMost(IntPtr handle)
        {
            if (SetWindowPos(handle, (IntPtr)HwndTopMost, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoActivate))
                Warnings.ResetCategory("restoring always-on-top");
            else
                WarnWin32("restoring always-on-top", Marshal.GetLastPInvokeError());
        }

        // Windows only lets the foreground process raise another window. The card is shown from
        // a tray icon click or a second-instance signal, so the process is in the background and
        // a plain Form.Activate() is refused: the card appears without ever becoming active, and
        // because it never got activation it never gets the Deactivate that hides it when the
        // user clicks elsewhere. Sharing the foreground thread's input state for the duration of
        // the call lifts the restriction, so the card takes focus like any other tray popup.
        public static bool ActivateForeground(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return false;
            IntPtr foreground = GetForegroundWindow();
            if (foreground == handle) return true;

            uint currentThread = GetCurrentThreadId();
            uint foregroundThread = foreground == IntPtr.Zero
                ? 0
                : GetWindowThreadProcessId(foreground, IntPtr.Zero);
            bool attached = false;
            try
            {
                if (foregroundThread != 0 && foregroundThread != currentThread)
                {
                    attached = AttachThreadInput(foregroundThread, currentThread, true);
                    if (attached) Warnings.ResetCategory("attaching to the foreground thread");
                    else WarnWin32("attaching to the foreground thread", Marshal.GetLastPInvokeError());
                }
                return SetForegroundWindow(handle);
            }
            finally
            {
                if (attached)
                {
                    if (AttachThreadInput(foregroundThread, currentThread, false))
                        Warnings.ResetCategory("detaching from the foreground thread");
                    else
                        WarnWin32("detaching from the foreground thread", Marshal.GetLastPInvokeError());
                }
            }
        }

        public static void ReleaseDragCapture()
        {
            if (GetCapture() == IntPtr.Zero) return;
            if (ReleaseCapture()) Warnings.ResetCategory("releasing drag capture");
            else WarnWin32("releasing drag capture", Marshal.GetLastPInvokeError());
        }

        private static void WarnWin32(string operation, int error)
        {
            Warnings.LogOnce(operation + "|" + error,
                () => Log.Warning("Windows call failed while {Operation} (Win32 error {Error})", operation, error));
        }

        public static void EnableDarkTitleBar(IntPtr handle)
        {
            TrySetDwm(handle, DwmwaUseImmersiveDarkMode, 1);
            TrySetDwm(handle, DwmwaWindowCornerPreference, DwmwcpRound);
            TrySetDwm(handle, DwmwaBorderColor, ColorTranslator.ToWin32(Theme.Border));
        }

        // The card clips itself to a rounded region and paints its own border, so the DWM frame
        // has to stay out of the way. A rounded DWM frame draws its own smaller corner and border
        // on top of the region, which leaves a second, misaligned corner floating outside the card.
        public static void UseCustomWindowShape(IntPtr handle)
        {
            TrySetDwm(handle, DwmwaWindowCornerPreference, DwmwcpDoNotRound);
            TrySetDwm(handle, DwmwaBorderColor, DwmwaColorNone);
        }

        private static void TrySetDwm(IntPtr handle, int attribute, int value)
        {
            try
            {
                int result = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
                string category = "dwm|" + attribute;
                if (result >= 0) Warnings.ResetCategory(category);
                else if (result != unchecked((int)0x80070057) && result != unchecked((int)0x80004001) &&
                         result != unchecked((int)0x80263001))
                    Warnings.LogOnce(category + "|" + result,
                        () => Log.Warning("Could not apply DWM window attribute {Attribute} (HRESULT {HResult:X8})", attribute, result));
            }
            catch (Exception ex)
            {
                Warnings.Warn("dwm|" + attribute, "Could not apply a DWM window attribute", ex);
            }
        }
    }
}

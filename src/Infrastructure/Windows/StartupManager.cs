using System;
using Microsoft.Win32;
using Serilog;
using WinFormsApplication = System.Windows.Forms.Application;

namespace NowPlaying.Infrastructure.Windows
{
    internal static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupApprovedKeyPath =
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string ValueName = "NowPlaying";

        // The command Windows should launch for the current executable: exactly the quoted
        // Application.ExecutablePath, with no arguments. Pure so tests can cover stale/unquoted/
        // wrong-kind values without touching the registry.
        internal static string BuildStartupCommand(string executablePath)
        {
            if (string.IsNullOrEmpty(executablePath)) return string.Empty;
            return "\"" + executablePath + "\"";
        }

        internal static bool IsExpectedStartupCommand(string storedCommand, string executablePath)
        {
            if (string.IsNullOrEmpty(storedCommand) || string.IsNullOrEmpty(executablePath)) return false;
            return string.Equals(storedCommand, BuildStartupCommand(executablePath),
                StringComparison.OrdinalIgnoreCase);
        }

        // A Run value must be a REG_SZ command matching the current executable. Stale paths,
        // arguments and wrong registry value kinds are not reported as enabled; enabling rewrites
        // the value to the expected command.
        internal static bool IsCurrentStartupRunValue(object rawValue, string executablePath)
        {
            return rawValue is string && IsExpectedStartupCommand((string)rawValue, executablePath);
        }

        // Windows Task Manager leaves the Run value in place and records a disabled flag in
        // StartupApproved\Run. The value is a binary blob whose first byte is odd for disabled
        // (commonly 0x03) and even for enabled (commonly 0x02). A missing value means enabled.
        // A malformed/unexpected value is treated as disabled so the app never claims Windows will
        // start it when the state cannot be verified; enabling deletes the value to repair it.
        internal static bool IsStartupApprovedDisabled(object rawValue)
        {
            if (rawValue == null) return false;
            byte[] bytes = rawValue as byte[];
            if (bytes == null) return true;
            if (bytes.Length == 0) return true;
            return (bytes[0] & 1) != 0;
        }

        internal static bool DecideStartupEnabled(object runValue, object approvedValue,
            string executablePath)
        {
            return IsCurrentStartupRunValue(runValue, executablePath) &&
                   !IsStartupApprovedDisabled(approvedValue);
        }

        public static bool IsEnabled()
        {
            try
            {
                object runValue;
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    runValue = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (runValue == null) return false;
                    if (key.GetValueKind(ValueName) != RegistryValueKind.String) return false;
                }

                object approvedValue = null;
                using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, false))
                {
                    if (approved != null)
                    {
                        approvedValue = approved.GetValue(ValueName, null,
                            RegistryValueOptions.DoNotExpandEnvironmentNames);
                    }
                }

                return DecideStartupEnabled(runValue, approvedValue, WinFormsApplication.ExecutablePath);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not read the Windows startup entry");
                return false;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            try
            {
                if (enabled)
                {
                    string command = BuildStartupCommand(WinFormsApplication.ExecutablePath);
                    if (string.IsNullOrEmpty(command))
                    {
                        throw new InvalidOperationException("The application path is unavailable.");
                    }
                    using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                    {
                        if (key == null) throw new InvalidOperationException("The Windows startup key is unavailable.");
                        key.SetValue(ValueName, command, RegistryValueKind.String);
                    }
                    // Clear a Task Manager "disabled" flag without creating the key when it does
                    // not exist (a missing value already means enabled).
                    using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, true))
                    {
                        if (approved != null) approved.DeleteValue(ValueName, false);
                    }
                }
                else
                {
                    // Disabling must not create either key. Open writable only when it exists and
                    // delete both the Run value and any StartupApproved state.
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    {
                        if (key != null) key.DeleteValue(ValueName, false);
                    }
                    using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, true))
                    {
                        if (approved != null) approved.DeleteValue(ValueName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not update the Windows startup entry");
                throw;
            }
        }
    }
}

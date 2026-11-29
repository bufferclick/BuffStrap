using Microsoft.Win32;
using System.Diagnostics;

namespace Bloxstrap.Utility
{
    /// <summary>
    /// Windows Media Player is the decoder the .NET audio classes rely on. Some
    /// Windows installs (N editions, or a PC where the optional feature was
    /// removed) do not have it, and then every track fails with "Windows Media
    /// Player version 10 or later is required".
    ///
    /// BuffStrap cannot install Windows components without permission, so it
    /// detects the missing feature and offers a single button that adds it with
    /// the standard Windows tool, as an administrator.
    /// </summary>
    public static class WindowsMedia
    {
        private const string CapabilityName = "Media.WindowsMediaPlayer~~~~0.0.12.0";

        private static bool? _available;
        private static DateTime _lastCheck = DateTime.MinValue;

        /// <summary>
        /// True when the media feature Windows Media Player provides is present.
        /// Cached, because the answer only changes across a restart.
        /// </summary>
        public static bool IsAvailable(bool refresh = false)
        {
            if (!refresh && _available is bool known && (DateTime.UtcNow - _lastCheck) < TimeSpan.FromMinutes(5))
                return known;

            bool available = CheckRegistry();
            _available = available;
            _lastCheck = DateTime.UtcNow;
            return available;
        }

        private static bool CheckRegistry()
        {
            try
            {
                // The player's own class id is what the decoder registers; the
                // version key alone survives even when the feature is removed.
                using var classId = Registry.ClassesRoot.OpenSubKey(@"CLSID\{6BF52A52-394A-11d3-B153-00C04F79FAA6}");
                if (classId is null)
                    return false;

                using var player = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Media Player");
                return player is not null;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("WindowsMedia::CheckRegistry", ex.Message);
                return true; // Unknown is better treated as present: no nagging.
            }
        }

        /// <summary>
        /// Marks the feature as missing after a decode failed for that reason.
        /// </summary>
        public static void MarkMissing()
        {
            _available = false;
            _lastCheck = DateTime.UtcNow;
        }

        /// <summary>
        /// Starts the standard Windows feature install, elevated. Returns false when
        /// the user cancels the permission prompt.
        /// </summary>
        public static bool StartInstall()
        {
            const string command =
                "Add-WindowsCapability -Online -Name '" + CapabilityName + "'; " +
                "Write-Host ''; Write-Host 'When this finishes, close this window and restart BuffStrap.'";

            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -NoExit -Command \"" + command + "\"",
                    UseShellExecute = true,
                    Verb = "runas"
                };

                Process.Start(start);
                return true;
            }
            catch (Exception ex)
            {
                // A cancelled UAC prompt lands here too; it is not an app failure.
                App.Logger.WriteLine("WindowsMedia::StartInstall", ex.Message);
                return false;
            }
        }

        public static string ExplainMissing() =>
            "This PC is missing the Windows Media Player feature, which is the part of Windows that decodes audio. " +
            "Install it once and music will work from then on.";
    }
}

using System.Windows;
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
        /// Starts the standard Windows feature install, elevated, and restarts
        /// BuffStrap by itself once Windows is done — the feature only takes effect
        /// for a freshly started app.
        ///
        /// <paramref name="onProgress"/> receives a line of status text for the UI.
        /// Returns false only when the permission prompt was refused or the
        /// installer could not start at all.
        /// </summary>
        public static bool StartInstall(Action<string>? onProgress = null)
        {
            const string command =
                "Write-Host 'Adding Windows Media Player...'; " +
                "Add-WindowsCapability -Online -Name '" + CapabilityName + "' | Format-List | Out-Host";

            Process process;

            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + command + "\"",
                    UseShellExecute = true,
                    Verb = "runas"
                };

                process = Process.Start(start) ?? throw new InvalidOperationException("PowerShell did not start.");
            }
            catch (Exception ex)
            {
                // A cancelled UAC prompt lands here too; it is not an app failure.
                App.Logger.WriteLine("WindowsMedia::StartInstall", ex.Message);
                return false;
            }

            onProgress?.Invoke("Windows is adding Media Player. BuffStrap will restart itself when it finishes.");

            var thread = new Thread(() => WatchInstall(process, onProgress))
            {
                IsBackground = true,
                Name = "BuffStrap media install"
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            return true;
        }

        private static void WatchInstall(Process process, Action<string>? onProgress)
        {
            try
            {
                process.WaitForExit();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("WindowsMedia::WatchInstall", ex.Message);
            }

            // The registry is only rewritten once the capability is fully applied,
            // so give Windows a moment before deciding whether to restart.
            bool available = false;

            for (int attempt = 0; attempt < 20 && !available; attempt++)
            {
                available = IsAvailable(refresh: true);

                if (!available)
                    Thread.Sleep(1500);
            }

            var dispatcher = Application.Current?.Dispatcher;

            if (dispatcher is null)
                return;

            dispatcher.BeginInvoke(() =>
            {
                if (!available)
                {
                    _available = false;
                    onProgress?.Invoke("Windows did not finish adding Media Player. Try the install again, or add it from Windows settings.");
                    return;
                }

                onProgress?.Invoke("Media Player is installed. Restarting BuffStrap...");

                if (!Restart())
                    onProgress?.Invoke("Media Player is installed. Close BuffStrap and open it again to use music.");
            });
        }

        /// <summary>Opens a fresh copy of BuffStrap and closes this one.</summary>
        public static bool Restart()
        {
            try
            {
                var start = new ProcessStartInfo(Paths.Process)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Paths.Base
                };

                Process.Start(start);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("WindowsMedia::Restart", ex.Message);
                return false;
            }

            // Give the new process a moment to take over the single-instance lock.
            Thread.Sleep(400);
            App.SoftTerminate();
            return true;
        }

        public static string ExplainMissing() =>
            "This PC is missing the Windows Media Player feature, which is the part of Windows that decodes audio. " +
            "Install it once and music will work from then on.";
    }
}

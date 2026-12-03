using System.Windows;

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

using Bloxstrap.UI.Elements.Dialogs;
using Bloxstrap.Integrations;

namespace Bloxstrap
{
    public static class LaunchHandler
    {
        public static void ProcessNextAction(NextAction action, bool isUnfinishedInstall = false)
        {
            const string LOG_IDENT = "LaunchHandler::ProcessNextAction";

            switch (action)
            {
                case NextAction.LaunchSettings:
                    App.Logger.WriteLine(LOG_IDENT, "Opening settings");
                    LaunchSettings();
                    break;

                case NextAction.LaunchRoblox:
                    App.Logger.WriteLine(LOG_IDENT, "Opening Roblox");
                    LaunchRoblox(LaunchMode.Player);
                    break;

                case NextAction.LaunchRobloxStudio:
                    App.Logger.WriteLine(LOG_IDENT, "Opening Roblox Studio");
                    LaunchRoblox(LaunchMode.Studio);
                    break;

                default:
                    App.Logger.WriteLine(LOG_IDENT, "Closing");
                    App.Terminate(isUnfinishedInstall ? ErrorCode.ERROR_INSTALL_USEREXIT : ErrorCode.ERROR_SUCCESS);
                    break;
            }
        }

        public static void ProcessLaunchArgs()
        {
            const string LOG_IDENT = "LaunchHandler::ProcessLaunchArgs";

            // this order is specific

            if (App.LaunchSettings.UninstallFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Opening uninstaller");
                LaunchUninstaller();
            }
            else if (App.LaunchSettings.MenuFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Opening settings");
                LaunchSettings();
            }
            else if (App.LaunchSettings.AccountFlag.Active || App.LaunchSettings.AccountPlaceFlag.Active)
            {
                long.TryParse(App.LaunchSettings.AccountPlaceFlag.Data, NumberStyles.None, CultureInfo.InvariantCulture, out long placeId);

                if (!App.LaunchSettings.FavoriteFlag.Active && App.LaunchSettings.RobloxLaunchMode == LaunchMode.None &&
                    Guid.TryParse(App.LaunchSettings.AccountFlag.Data, out Guid accountId) && accountId != Guid.Empty)
                    FavoritesLauncher.LaunchAccount(accountId, placeId);
                else
                {
                    Frontend.ShowMessageBox("The account launch request is invalid.", MessageBoxImage.Warning);
                    App.Terminate();
                }
            }
            else if (App.LaunchSettings.FavoriteFlag.Active)
            {
                if (Guid.TryParse(App.LaunchSettings.FavoriteFlag.Data, out Guid favoriteId))
                    FavoritesLauncher.Launch(favoriteId);
                else
                {
                    Frontend.ShowMessageBox("The favorite shortcut is invalid.", MessageBoxImage.Warning);
                    App.Terminate();
                }
            }
            else if (App.LaunchSettings.WatcherFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Opening watcher");
                LaunchWatcher();
            }
            else if (App.LaunchSettings.BackgroundUpdaterFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Opening background updater");
                LaunchBackgroundUpdater();
            }
            else if (App.LaunchSettings.DiscordJoinFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Joining from Discord");
                LaunchDiscordJoin();
            }
            else if (App.LaunchSettings.RobloxLaunchMode != LaunchMode.None)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Opening bootstrapper ({App.LaunchSettings.RobloxLaunchMode})");
                LaunchRoblox(App.LaunchSettings.RobloxLaunchMode);
            }
            else if (App.LaunchSettings.BloxshadeFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Opening Bloxshade");
                LaunchBloxshadeConfig();
            }
            else if (!App.LaunchSettings.QuietFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Opening menu");
                LaunchMenu();
            }
            else
            {
                App.Logger.WriteLine(LOG_IDENT, "Closing - quiet flag active");
                App.Terminate();
            }
        }

        public static void LaunchInstaller()
        {
            using var interlock = new InterProcessLock("Installer");

            if (!interlock.IsAcquired)
            {
                Frontend.ShowMessageBox(Strings.Dialog_AlreadyRunning_Installer, MessageBoxImage.Stop);
                App.Terminate();
                return;
            }

            if (App.LaunchSettings.UninstallFlag.Active)
            {
                Frontend.ShowMessageBox(Strings.Bootstrapper_FirstRunUninstall, MessageBoxImage.Error);
                App.Terminate(ErrorCode.ERROR_INVALID_FUNCTION);
                return;
            }

            if (App.LaunchSettings.QuietFlag.Active)
            {
                var installer = new Installer();

                if (!installer.CheckInstallLocation())
                    App.Terminate(ErrorCode.ERROR_INSTALL_FAILURE);

                installer.DoInstall();

                interlock.Dispose();

                ProcessLaunchArgs();
            }
            else
            {
#if QA_BUILD
                Frontend.ShowMessageBox("You are about to install a QA build of Bloxstrap. The red window border indicates that this is a QA build.\n\nQA builds are handled completely separately of your standard installation, like a virtual environment.", MessageBoxImage.Information);
#endif

                new LanguageSelectorDialog().ShowDialog();

                var installer = new UI.Elements.Installer.MainWindow();
                installer.ShowDialog();

                interlock.Dispose();

                ProcessNextAction(installer.CloseAction, !installer.Finished);
            }

        }

        public static void LaunchUninstaller()
        {
            using var interlock = new InterProcessLock("Uninstaller");

            if (!interlock.IsAcquired)
            {
                Frontend.ShowMessageBox(Strings.Dialog_AlreadyRunning_Uninstaller, MessageBoxImage.Stop);
                App.Terminate();
                return;
            }

            bool confirmed = false;
            bool keepData = true;

            if (App.LaunchSettings.QuietFlag.Active)
            {
                confirmed = true;
            }
            else
            {
                var dialog = new UninstallerDialog();
                dialog.ShowDialog();

                confirmed = dialog.Confirmed;
                keepData = dialog.KeepData;
            }

            if (!confirmed)
            {
                App.Terminate();
                return;
            }

            Installer.DoUninstall(keepData);

            Frontend.ShowMessageBox(Strings.Bootstrapper_SuccessfullyUninstalled, MessageBoxImage.Information);

            App.Terminate();
        }

        public static void LaunchSettings()
        {
            const string LOG_IDENT = "LaunchHandler::LaunchSettings";

            var interlock = TryAcquireSettingsLock();

            // Another instance has settings open and is alive to show it:
            // bring that window forward instead of opening a second one.
            if (interlock is null && RaiseExistingSettingsWindow())
            {
                App.Terminate();
                return;
            }

            // No lock, and nothing responsive to raise. If no window exists,
            // the instance holding the lock is on its way out (window gone,
            // still tearing down): give it a fair chance to finish, which
            // the mutex signals the moment it is released. If a window does
            // exist but did not respond, waiting cannot help — force it.
            if (interlock is null && FindSettingsWindow() is null)
                interlock = TryAcquireSettingsLock(TimeSpan.FromSeconds(15));

            if (interlock is null)
            {
                App.Logger.WriteLine(LOG_IDENT, "Previous instance would not let go of the settings lock; forcing launch");
                ForceCloseStaleInstances(LOG_IDENT);
                interlock = TryAcquireSettingsLock(TimeSpan.FromSeconds(5));
            }

            if (interlock is null)
            {
                App.Logger.WriteLine(LOG_IDENT, "Could not open settings: the settings lock is still held");
                RaiseExistingSettingsWindow();
                App.Terminate();
                return;
            }

            using (interlock)
            {
                bool showAlreadyRunningWarning = Process.GetProcessesByName(App.ProjectName).Length > 1;

                var window = new UI.Elements.Settings.MainWindow(showAlreadyRunningWarning);

                // typically we'd use Show(), but we need to block to ensure IPL stays in scope
                window.ShowDialog();
            }
        }

        /// <summary>The settings lock, or null (with the attempt disposed) if
        /// another instance holds it.</summary>
        private static InterProcessLock? TryAcquireSettingsLock(TimeSpan timeout = default)
        {
            var interlock = timeout == default
                ? new InterProcessLock("Settings")
                : new InterProcessLock("Settings", timeout);

            if (interlock.IsAcquired)
                return interlock;

            interlock.Dispose();
            return null;
        }

        /// <summary>
        /// Raises the running instance's settings window, restoring it first
        /// if it is minimized (SetForegroundWindow alone leaves a minimized
        /// window in the taskbar, which also reads as "won't open"). Returns
        /// false when there is no window, or the window's process is hung —
        /// the caller then takes the force-launch path instead.
        /// </summary>
        private static bool RaiseExistingSettingsWindow()
        {
            var process = FindSettingsWindow();
            if (process is null)
                return false;

            try
            {
                if (!process.Responding)
                    return false;
            }
            catch (Exception)
            {
                return false;
            }

            var handle = (HWND)process.MainWindowHandle;
            PInvoke.ShowWindow(handle, SHOW_WINDOW_CMD.SW_RESTORE);
            PInvoke.SetForegroundWindow(handle);
            return true;
        }

        /// <summary>
        /// Force-closes other BuffStrap instances that cannot be used: ones
        /// with no window at all (stuck in teardown, or helpers left behind)
        /// and ones whose window no longer responds. An instance showing a
        /// live, responding window is never touched.
        /// </summary>
        private static void ForceCloseStaleInstances(string logIdent)
        {
            foreach (var process in Utilities.GetProcessesSafe())
            {
                try
                {
                    if (process.ProcessName != App.ProjectName || process.Id == Environment.ProcessId)
                        continue;

                    if (process.MainWindowHandle != IntPtr.Zero && process.Responding)
                        continue;

                    App.Logger.WriteLine(logIdent, $"Force-closing stale BuffStrap instance (PID {process.Id})");
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(logIdent, $"Could not force-close a stale instance: {ex.Message}");
                }
            }
        }

        /// <summary>The running instance's settings window, if it has one.</summary>
        private static Process? FindSettingsWindow() =>
            Utilities.GetProcessesSafe()
                .Where(x => x.MainWindowHandle != IntPtr.Zero)
                .FirstOrDefault(x => x.MainWindowTitle == Strings.Menu_Title)
            ?? Utilities.GetProcessesSafe()
                .Where(x => x.ProcessName == App.ProjectName && x.MainWindowHandle != IntPtr.Zero)
                .FirstOrDefault();

        public static void LaunchMenu()
        {
            var dialog = new LaunchMenuDialog();
            dialog.ShowDialog();

            ProcessNextAction(dialog.CloseAction);
        }

        public static void LaunchRoblox(LaunchMode launchMode)
        {
            // The portable player is independent of Roblox. Keep playback running
            // while its detached window remains open.
            const string LOG_IDENT = "LaunchHandler::LaunchRoblox";

            if (launchMode == LaunchMode.None)
                throw new InvalidOperationException("No Roblox launch mode set");

            if (!File.Exists(Path.Combine(Paths.System, "mfplat.dll")))
            {
                Frontend.ShowMessageBox(Strings.Bootstrapper_WMFNotFound, MessageBoxImage.Error);

                if (!App.LaunchSettings.QuietFlag.Active)
                    Utilities.ShellExecute("https://support.microsoft.com/en-us/topic/media-feature-pack-list-for-windows-n-editions-c1c6fffa-d052-8338-7a79-a4bb980a700a");

                App.Terminate(ErrorCode.ERROR_FILE_NOT_FOUND);
            }

            if (App.Settings.Prop.ConfirmLaunches && Utilities.IsRobloxRunning() && launchMode != LaunchMode.Studio)
            {
                // this currently doesn't work very well since it relies on checking the existence of the singleton mutex
                // which often hangs around for a few seconds after the window closes
                // it would be better to have this rely on the activity tracker when we implement IPC in the planned refactoring

                var result = Frontend.ShowMessageBox(Strings.Bootstrapper_ConfirmLaunch, MessageBoxImage.Warning, MessageBoxButton.YesNo);

                if (result != MessageBoxResult.Yes)
                {
                    App.Terminate();
                    return;
                }
            }

            // start bootstrapper and show the bootstrapper modal if we're not running silently
            App.Logger.WriteLine(LOG_IDENT, "Initializing bootstrapper");
            App.Bootstrapper = new Bootstrapper(launchMode);
            IBootstrapperDialog? dialog = null;

            if (!App.LaunchSettings.QuietFlag.Active)
            {
                App.Logger.WriteLine(LOG_IDENT, "Initializing bootstrapper dialog");
                dialog = App.Settings.Prop.BootstrapperStyle.GetNew();
                App.Bootstrapper.Dialog = dialog;
                dialog.Bootstrapper = App.Bootstrapper;
            }

            Task.Run(App.Bootstrapper.Run).ContinueWith(t =>
            {
                App.Logger.WriteLine(LOG_IDENT, "Bootstrapper task has finished");

                if (t.IsFaulted)
                {
                    App.Logger.WriteLine(LOG_IDENT, "An exception occurred when running the bootstrapper");

                    if (t.Exception is not null)
                        App.FinalizeExceptionHandling(t.Exception);
                }

                App.Terminate();
            });

            dialog?.ShowBootstrapper();

            App.Logger.WriteLine(LOG_IDENT, "Exiting");
        }

        public static void LaunchWatcher()
        {
            const string LOG_IDENT = "LaunchHandler::LaunchWatcher";

            // this whole topology is a bit confusing, bear with me:
            // main thread: strictly UI only, handles showing of the notification area icon, context menu, server details dialog
            // - server information task: queries server location, invoked if either the explorer notification is shown or the server details dialog is opened
            // - discord rpc thread: handles rpc connection with discord
            //    - discord rich presence tasks: handles querying and displaying of game information, invoked on activity watcher events
            // - watcher task: runs activity watcher + waiting for roblox to close, terminates when it has

            var watcher = new Watcher();

            Task.Run(watcher.Run).ContinueWith(t =>
            {
                App.Logger.WriteLine(LOG_IDENT, "Watcher task has finished");

                watcher.Dispose();

                if (t.IsFaulted)
                {
                    App.Logger.WriteLine(LOG_IDENT, "An exception occurred when running the watcher");

                    if (t.Exception is not null)
                        App.FinalizeExceptionHandling(t.Exception);
                }

                // shouldnt this be done after client closes?
                if (App.Settings.Prop.CleanerOptions != CleanerOptions.Never)
                    Cleaner.DoCleaning();

                App.Terminate();
            });
        }

        public static void LaunchDiscordJoin()
        {
            const string LOG_IDENT = "LaunchHandler::LaunchDiscordJoin";

            Task.Run(DiscordInvites.WaitForJoinSecret).ContinueWith(t =>
            {
                if (t.IsFaulted && t.Exception is not null)
                    App.Logger.WriteException(LOG_IDENT, t.Exception);

                if (!t.IsCompletedSuccessfully || t.Result is null || !DiscordInvites.Join(t.Result))
                {
                    App.Logger.WriteLine(LOG_IDENT, "No invite to join, opening Roblox");
                    Process.Start(Paths.Process, "-player");
                }

                App.Terminate();
            });
        }

        public static void LaunchBloxshadeConfig()
        {
            const string LOG_IDENT = "LaunchHandler::LaunchBloxshade";

            App.Logger.WriteLine(LOG_IDENT, "Showing unsupported warning");

            new BloxshadeDialog().ShowDialog();
            App.SoftTerminate();
        }

        public static void LaunchBackgroundUpdater()
        {
            const string LOG_IDENT = "LaunchHandler::LaunchBackgroundUpdater";

            // Activate some LaunchFlags we need
            App.LaunchSettings.QuietFlag.Active = true;
            App.LaunchSettings.NoLaunchFlag.Active = true;

            App.Logger.WriteLine(LOG_IDENT, "Initializing bootstrapper");
            App.Bootstrapper = new Bootstrapper(LaunchMode.Player)
            {
                MutexName = $"{App.ProjectName}-BackgroundUpdater",
                QuitIfMutexExists = true
            };

            CancellationTokenSource cts = new CancellationTokenSource();

            Task.Run(() =>
            {
                App.Logger.WriteLine(LOG_IDENT, "Started event waiter");
                using (EventWaitHandle handle = new EventWaitHandle(false, EventResetMode.AutoReset, $"{App.ProjectName}-BackgroundUpdaterKillEvent"))
                    handle.WaitOne();

                App.Logger.WriteLine(LOG_IDENT, "Received close event, killing it all!");
                App.Bootstrapper.Cancel();
            }, cts.Token);

            Task.Run(App.Bootstrapper.Run).ContinueWith(t =>
            {
                App.Logger.WriteLine(LOG_IDENT, "Bootstrapper task has finished");
                cts.Cancel(); // stop event waiter

                if (t.IsFaulted)
                {
                    App.Logger.WriteLine(LOG_IDENT, "An exception occurred when running the bootstrapper");

                    if (t.Exception is not null)
                        App.FinalizeExceptionHandling(t.Exception);
                }

                App.Terminate();
            });

            App.Logger.WriteLine(LOG_IDENT, "Exiting");
        }
    }
}

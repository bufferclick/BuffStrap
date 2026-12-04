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
                    RunMenuFlow(openSettingsFirst: true);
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
                RunMenuFlow(openSettingsFirst: true);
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

        public static void LaunchSettings() => RunMenuFlow(openSettingsFirst: true);

        /// <summary>
        /// Owns the menu/settings lifecycle as one iterative state machine.
        /// The old implementation recursively called ShowDialog from
        /// ProcessNextAction and reopened the menu from inside LaunchSettings;
        /// each trip could leave nested modal dispatcher frames and orphaned
        /// windows behind. Here each dialog fully returns before the next one
        /// is created, and Back-to-menu is just a state transition.
        /// </summary>
        private static void RunMenuFlow(bool openSettingsFirst) =>
            RunMenuFlow(openSettingsFirst, ShowLaunchMenuDialog, ShowSettingsWindow, action => ProcessNextAction(action));

        /// <summary>
        /// Pure transition loop separated from WPF construction so menu →
        /// Settings → Back → menu can be tested without hiding windows or
        /// relying on a user's dispatcher timing.
        /// </summary>
        private static void RunMenuFlow(
            bool openSettingsFirst,
            Func<NextAction> showMenu,
            Func<bool> showSettings,
            Action<NextAction> dispatch)
        {
            bool settings = openSettingsFirst;

            while (Application.Current is not null && !Application.Current.Dispatcher.HasShutdownStarted)
            {
                if (settings)
                {
                    if (!showSettings())
                        return;

                    // Back is an ordinary transition, not a recursive dialog
                    // call. The previous modal frame and its lock have ended.
                    settings = false;
                    continue;
                }

                NextAction action = showMenu();
                if (action == NextAction.LaunchSettings)
                {
                    settings = true;
                    continue;
                }

                dispatch(action);
                return;
            }
        }

        private static NextAction ShowLaunchMenuDialog()
        {
            App.Logger.WriteLine("LaunchHandler::LaunchMenu", "Creating launch menu window");
            var dialog = new LaunchMenuDialog();
            dialog.ShowDialog();
            App.Logger.WriteLine("LaunchHandler::LaunchMenu", $"Launch menu closed with action {dialog.CloseAction}");
            return dialog.CloseAction;
        }

        /// <summary>Shows Settings and returns true only for an explicit Back-to-menu request.</summary>
        private static bool ShowSettingsWindow()
        {
            const string LOG_IDENT = "LaunchHandler::LaunchSettings";

            using var interlock = AcquireSettingsLock(LOG_IDENT);
            if (!interlock.IsAcquired)
            {
                App.Logger.WriteLine(LOG_IDENT, "Found an already existing settings instance");

                var process = FindSettingsWindow();
                if (process is not null)
                {
                    var handle = (HWND)process.MainWindowHandle;
                    PInvoke.ShowWindow(handle, SHOW_WINDOW_CMD.SW_RESTORE);
                    PInvoke.SetForegroundWindow(handle);
                }
                else
                {
                    App.Logger.WriteLine(LOG_IDENT, "Settings lock is held but no settings window can be raised");
                }

                App.Terminate();
                return false;
            }

            bool showAlreadyRunningWarning = Process.GetProcessesByName(App.ProjectName).Length > 1;
            var window = new UI.Elements.Settings.MainWindow(showAlreadyRunningWarning);

            // Hold the mutex only for this dialog. Returning from this method
            // disposes it before RunMenuFlow creates another window.
            window.ShowDialog();

            bool returnToMenu = window.ReturnToMenu;
            App.Logger.WriteLine(LOG_IDENT, $"Settings window closed; ReturnToMenu={returnToMenu}");
            return returnToMenu;
        }

        /// <summary>
        /// Takes the settings lock, patiently when the previous instance is
        /// on its way out. That instance holds the mutex for the whole
        /// ShowDialog() — including its close teardown, when the window is
        /// already gone but the process is still stopping music and theme
        /// work. A relaunch in that gap used to find no lock and no window
        /// and terminate without a trace: BuffStrap looked like it would not
        /// open again after being closed. When an existing window can be
        /// raised instead, this returns at once.
        /// </summary>
        private static InterProcessLock AcquireSettingsLock(string logIdent)
        {
            var interlock = new InterProcessLock("Settings");

            if (interlock.IsAcquired || FindSettingsWindow() is not null)
                return interlock;

            App.Logger.WriteLine(logIdent, "Previous instance is still closing; waiting for it to finish");

            interlock.Dispose();
            return new InterProcessLock("Settings", TimeSpan.FromSeconds(15));
        }

        /// <summary>The running instance's settings window, if it has one.</summary>
        private static Process? FindSettingsWindow() =>
            Utilities.GetProcessesSafe()
                .Where(x => x.MainWindowHandle != IntPtr.Zero)
                .FirstOrDefault(x => x.MainWindowTitle == Strings.Menu_Title)
            ?? Utilities.GetProcessesSafe()
                .Where(x => x.ProcessName == App.ProjectName && x.MainWindowHandle != IntPtr.Zero)
                .FirstOrDefault();

        public static void LaunchMenu() => RunMenuFlow(openSettingsFirst: false);

        /// <summary>
        /// Set by the launch menu when Launch Roblox is pressed with Alt+F
        /// held: the next Roblox launch is forced (stale Roblox clients are
        /// closed first, and the already-running prompt is skipped). Consumed
        /// by the launch it arms, so it can never leak into a later one.
        /// </summary>
        public static bool ForceNextRobloxLaunch { get; set; }

        public static void LaunchRoblox(LaunchMode launchMode)
        {
            // The portable player is independent of Roblox. Keep playback running
            // while its detached window remains open.
            const string LOG_IDENT = "LaunchHandler::LaunchRoblox";

            bool force = ForceNextRobloxLaunch;
            ForceNextRobloxLaunch = false;

            if (force)
                App.Logger.WriteLine(LOG_IDENT, "Force launch requested (Alt+F): clearing stale Roblox clients first");

            if (launchMode == LaunchMode.None)
                throw new InvalidOperationException("No Roblox launch mode set");

            if (!File.Exists(Path.Combine(Paths.System, "mfplat.dll")))
            {
                Frontend.ShowMessageBox(Strings.Bootstrapper_WMFNotFound, MessageBoxImage.Error);

                if (!App.LaunchSettings.QuietFlag.Active)
                    Utilities.ShellExecute("https://support.microsoft.com/en-us/topic/media-feature-pack-list-for-windows-n-editions-c1c6fffa-d052-8338-7a79-a4bb980a700a");

                App.Terminate(ErrorCode.ERROR_FILE_NOT_FOUND);
            }

            if (force)
                ForceClearRobloxProcesses(LOG_IDENT);

            if (!force && App.Settings.Prop.ConfirmLaunches && Utilities.IsRobloxRunning() && launchMode != LaunchMode.Studio)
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

        /// <summary>
        /// Force launch, first step: close every Roblox client process.
        /// A crashed or invisible RobloxPlayerBeta keeps the client's
        /// singleton held, which is the usual reason Roblox "will not open"
        /// even through a bootstrapper: the new client sees the old one and
        /// quietly gives up. Closing them all gives the launch a clean run.
        /// </summary>
        private static void ForceClearRobloxProcesses(string logIdent)
        {
            string[] names =
            {
                Path.GetFileNameWithoutExtension(App.RobloxPlayerAppName),
                Path.GetFileNameWithoutExtension(App.RobloxStudioAppName),
                "RobloxCrashHandler"
            };

            foreach (var process in Utilities.GetProcessesSafe())
            {
                try
                {
                    if (!names.Contains(process.ProcessName))
                        continue;

                    App.Logger.WriteLine(logIdent, $"Force launch: closing {process.ProcessName} (PID {process.Id})");
                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(logIdent, $"Force launch: could not close a Roblox process: {ex.Message}");
                }
            }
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

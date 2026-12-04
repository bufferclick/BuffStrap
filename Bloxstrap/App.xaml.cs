using Bloxstrap.Distribution;
using BuffStrap.Release;
using Microsoft.Win32;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Bloxstrap
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
#if QA_BUILD
        public const string ProjectName = "BuffStrap-QA";
#else
        public const string ProjectName = "BuffStrap";
#endif
        public const string ProjectOwner = "Buffer";
        public const string ProjectRepository = ReleaseClient.Repository;
        public const string ProjectDownloadLink = "https://github.com/" + ProjectRepository + "/releases";
        public const string ProjectHelpLink = "https://github.com/bloxstraplabs/bloxstrap/wiki";
        public const string ProjectSupportLink = "https://github.com/" + ProjectRepository;
        public const string ProjectRemoteDataLink = "https://config.fishstrap.app/v1/Data.json";

        public const string RobloxPlayerAppName = "RobloxPlayerBeta.exe";
        public const string RobloxStudioAppName = "RobloxStudioBeta.exe";

        // simple shorthand for extremely frequently used and long string - this goes under HKCU
        public const string UninstallKey = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{ProjectName}";

        public const string ApisKey = $"Software\\{ProjectName}";

        public static LaunchSettings LaunchSettings { get; private set; } = null!;

        public static BuildMetadataAttribute BuildMetadata = Assembly.GetExecutingAssembly().GetCustomAttribute<BuildMetadataAttribute>()!;

        public static string Version = Assembly.GetExecutingAssembly().GetName().Version!.ToString()[..^2];

        /// <summary>
        /// The version the way a tester reads it: "1.8.2 alpha 13" for a
        /// pre-release build, plain "1.8.2" otherwise.
        /// </summary>
        public static string DisplayVersion
        {
            get
            {
                if (IsPreReleaseBuild)
                {
                    string tag = BuildMetadata.CommitRef;
                    int slash = tag.LastIndexOf('/');
                    string name = slash >= 0 ? tag[(slash + 1)..] : tag;

                    var alpha = Regex.Match(name, @"alpha\.(\d+)", RegexOptions.IgnoreCase);
                    if (alpha.Success)
                        return $"{Version} alpha {alpha.Groups[1].Value}";
                }

                return Version;
            }
        }

        public static Bootstrapper? Bootstrapper { get; set; } = null!;

        public static bool IsActionBuild => !String.IsNullOrEmpty(BuildMetadata.CommitRef);

        public static bool IsProductionBuild => IsActionBuild && BuildMetadata.CommitRef.StartsWith("tag", StringComparison.Ordinal);

        // Pre-release test builds are tagged vX.Y.Z-alpha.N and published to the
        // pre-release channel only. Setup and the updater never install them.
        public static bool IsPreReleaseBuild => IsActionBuild && BuildMetadata.CommitRef.Contains("-alpha.", StringComparison.Ordinal);

        public static bool IsStudioVisible => !String.IsNullOrEmpty(App.RobloxState.Prop.Studio.VersionGuid);

        public static readonly MD5 MD5Provider = MD5.Create();

        public static readonly Logger Logger = new();

        public static readonly Dictionary<string, BaseTask> PendingSettingTasks = new();

        public static readonly JsonManager<Settings> Settings = new();

        public static readonly JsonManager<State> State = new();

        public static readonly JsonManager<RobloxState> RobloxState = new();

        public static readonly RemoteDataManager RemoteData = new();

        public static readonly FastFlagManager FastFlags = new();

        public static readonly GlobalSettingsManager GlobalSettings = new();

        public static readonly CookiesManager Cookies = new();

        public static readonly HttpClient HttpClient = new(
            new HttpClientLoggingHandler(
                new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }
            )
        );

        public static IDistribution Distribution => Distributions.Get();

        private static bool _showingExceptionDialog = false;

        /// <summary>
        /// Pre-release builds ask once at startup whether to start from a clean slate.
        /// If the answer is yes, BuffStrap's own data is deleted and a fresh copy is
        /// opened, so the answer never has to be given twice.
        /// </summary>
        private static void OfferPreReleaseReset()
        {
            if (!IsPreReleaseBuild)
                return;

            // Once per build. Answering, or even just closing the window, counts:
            // a test build must not ask the same question every time it starts.
            string build = $"{Version}/{BuildMetadata.CommitRef}";
            if (Settings.Prop.PreReleasePromptFor?.Equals(build, StringComparison.Ordinal) == true)
                return;

            Settings.Prop.PreReleasePromptFor = build;
            Settings.Save();

            var result = Frontend.ShowMessageBox(
                "You are running a pre-release build of BuffStrap.\n\n" +
                "Do you want to factory reset BuffStrap before continuing?\n\n" +
                "Yes clears BuffStrap's settings, themes, accounts and cached Roblox data, then reopens the app. No keeps everything as it is.",
                MessageBoxImage.Question, MessageBoxButton.YesNo, MessageBoxResult.No);

            if (result != MessageBoxResult.Yes)
                return;

            int removed = Utility.FactoryReset.Clear();
            Logger.WriteLine("App::OfferPreReleaseReset", $"Pre-release reset removed {removed} entries");

            // The reset deletes the record of this question too. Write a clean
            // settings file that carries only the marker, so the copy that opens
            // next starts from defaults and does not ask the same thing again.
            Utility.ThemeManager.Shutdown();
            Settings.Prop = new Models.Persistable.Settings { PreReleasePromptFor = build, LastSeenVersion = DisplayVersion };
            Settings.Save();

            // The reset also removed the installed executable. Put THIS build
            // back as the installed copy and point the shortcuts at it before
            // reopening, otherwise the next launch from Windows Search finds
            // whatever older copy happens to still be on disk.
            try
            {
                if (!String.Equals(Paths.Process, Paths.Application, StringComparison.OrdinalIgnoreCase))
                    File.Copy(Paths.Process, Paths.Application, true);

                Installer.RefreshShortcuts();
            }
            catch (Exception ex)
            {
                Logger.WriteLine("App::OfferPreReleaseReset", $"Could not install this build after the reset: {ex.Message}");
            }

            if (!Utility.FactoryReset.Reopen())
                return;

            // The files this process is running from are gone; a fresh copy is starting.
            Terminate();
        }

        /// <summary>
        /// Says "BuffStrap has been upgraded to …" once per new build. The
        /// first run only records the build; an announcement needs a previous
        /// different build to have been seen.
        /// </summary>
        private static void NotifyIfUpgraded()
        {
            string current = DisplayVersion;
            string? previous = Settings.Prop.LastSeenVersion;

            if (String.Equals(previous, current, StringComparison.Ordinal))
                return;

            Settings.Prop.LastSeenVersion = current;
            Settings.Save();

            // Announce when an earlier build was recorded — or when settings
            // exist at all: builds from before this marker existed never
            // recorded one, and their users upgraded too. A genuine first
            // install (nothing could be loaded) only records the build.
            if (previous is not null || Settings.Loaded)
                Frontend.ShowMessageBox($"BuffStrap has been upgraded to {current}.", MessageBoxImage.Information);
        }

        private static ErrorCode? _deferredExitCode;
        public static bool HasDeferredExit => _deferredExitCode.HasValue;

        public static void Terminate(ErrorCode exitCode = ErrorCode.ERROR_SUCCESS)
        {
            // Termination is sometimes requested by a worker continuation. Serialize
            // the keep-alive decision with the window's Closed event on the UI thread.
            if (!Current.Dispatcher.CheckAccess() && Utility.MusicPlayer.DetachedWindowOpen)
            {
                Current.Dispatcher.BeginInvoke(new Action(() => Terminate(exitCode)));
                return;
            }

            if (Utility.MusicPlayer.DetachedWindowOpen)
            {
                _deferredExitCode = exitCode;
                Utility.MusicPlayer.ExitAfterDetachedWindowCloses = true;
                Logger.WriteLine("App::Terminate", "Keeping BuffStrap alive while the music player window is open");
                return;
            }

            int exitCodeNum = (int)exitCode;
            Logger.WriteLine("App::Terminate", $"Terminating with exit code {exitCodeNum} ({exitCode})");
            Environment.Exit(exitCodeNum);
        }

        public static void CompleteDeferredExit()
        {
            if (_deferredExitCode is not ErrorCode exitCode)
                return;

            _deferredExitCode = null;
            Utility.MusicPlayer.ExitAfterDetachedWindowCloses = false;
            Terminate(exitCode);
        }

        public static void SoftTerminate(ErrorCode exitCode = ErrorCode.ERROR_SUCCESS)
        {
            int exitCodeNum = (int)exitCode;

            // Whatever happens below, this process must not outlive its
            // windows. Cleanup stops audio devices on the UI thread, and an
            // audio driver that answers slowly would otherwise leave a
            // windowless process holding the settings lock — the next launch
            // then opens nothing. The watchdog exits hard if shutdown has
            // not completed in time; on a clean shutdown it never fires.
            var watchdog = new Thread(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(10));
                Environment.Exit(exitCodeNum);
            })
            { IsBackground = true, Name = "ShutdownWatchdog" };
            watchdog.Start();

            try
            {
                // Stop the animated background and the playlist before the UI goes away.
                Utility.ThemeManager.Shutdown();
                Utility.MusicPlayer.Stop();
            }
            catch (Exception ex)
            {
                // Cleanup must never be able to keep the app alive: if it
                // throws here, the window is already closed and, with
                // OnExplicitShutdown, the process would linger invisibly
                // (and hold the settings mutex) instead of exiting.
                Logger.WriteLine("App::SoftTerminate", $"Cleanup failed, shutting down anyway: {ex.Message}");
            }

            Logger.WriteLine("App::SoftTerminate", $"Terminating with exit code {exitCodeNum} ({exitCode})");

            Current.Dispatcher.Invoke(() => Current.Shutdown(exitCodeNum));
        }

        void GlobalExceptionHandler(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;

            Logger.WriteLine("App::GlobalExceptionHandler", "An exception occurred");

            FinalizeExceptionHandling(e.Exception);
        }

        public static void FinalizeExceptionHandling(AggregateException ex)
        {
            foreach (var innerEx in ex.InnerExceptions)
                Logger.WriteException("App::FinalizeExceptionHandling", innerEx);

            FinalizeExceptionHandling(ex.GetBaseException(), false);
        }

        public static void FinalizeExceptionHandling(Exception ex, bool log = true)
        {
            if (log)
                Logger.WriteException("App::FinalizeExceptionHandling", ex);

            if (_showingExceptionDialog)
                return;

            _showingExceptionDialog = true;

            SendLog();

            if (Bootstrapper?.Dialog != null)
            {
                if (Bootstrapper.Dialog.TaskbarProgressValue == 0)
                    Bootstrapper.Dialog.TaskbarProgressValue = 1; // make sure it's visible

                Bootstrapper.Dialog.TaskbarProgressState = TaskbarItemProgressState.Error;
            }

            Frontend.ShowExceptionDialog(ex);

            Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
        }

        public static void SendLog()
        {

        }

        public static void AssertWindowsOSVersion()
        {
            const string LOG_IDENT = "App::AssertWindowsOSVersion";

            int major = Environment.OSVersion.Version.Major;
            if (major < 10) // Windows 10 and newer only
            {
                Logger.WriteLine(LOG_IDENT, $"Detected unsupported Windows version ({Environment.OSVersion.Version}).");

                if (!LaunchSettings.QuietFlag.Active)
                    Frontend.ShowMessageBox(Strings.App_OSDeprecation_Win7_81, MessageBoxImage.Error);

                Terminate(ErrorCode.ERROR_INVALID_FUNCTION);
            }
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            const string LOG_IDENT = "App::OnStartup";

            Locale.Initialize();

            base.OnStartup(e);

            Logger.WriteLine(LOG_IDENT, $"Starting {ProjectName} v{Version}");

            string userAgent = $"{ProjectName}/{Version}";

            if (IsActionBuild)
            {
                Logger.WriteLine(LOG_IDENT, $"Compiled {BuildMetadata.Timestamp.ToFriendlyString()} from commit {BuildMetadata.CommitHash} ({BuildMetadata.CommitRef})");

                if (IsProductionBuild)
                    userAgent += $" (Production)";
                else
                    userAgent += $" (Artifact {BuildMetadata.CommitHash}, {BuildMetadata.CommitRef})";
            }
            else
            {
                Logger.WriteLine(LOG_IDENT, $"Compiled {BuildMetadata.Timestamp.ToFriendlyString()} from {BuildMetadata.Machine}");

#if QA_BUILD
                userAgent += " (QA)";
#else
                userAgent += $" (Build {Convert.ToBase64String(Encoding.UTF8.GetBytes(BuildMetadata.Machine))})";
#endif
            }

            Logger.WriteLine(LOG_IDENT, $"OSVersion: {Environment.OSVersion}");
            Logger.WriteLine(LOG_IDENT, $"Loaded from {Paths.Process}");
            Logger.WriteLine(LOG_IDENT, $"Temp path is {Paths.Temp}");
            Logger.WriteLine(LOG_IDENT, $"WindowsStartMenu path is {Paths.WindowsStartMenu}");

            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();

            HttpClient.Timeout = TimeSpan.FromSeconds(30);
            HttpClient.DefaultRequestHeaders.Add("User-Agent", userAgent);

            LaunchSettings = new LaunchSettings(e.Args);

            // installation check begins here
            using var uninstallKey = Registry.CurrentUser.OpenSubKey(UninstallKey);
            string? installLocation = null;
            bool fixInstallLocation = false;

            if (uninstallKey?.GetValue("InstallLocation") is string value)
            {
                if (Directory.Exists(value))
                {
                    installLocation = value;
                }
                else
                {
                    // check if user profile folder has been renamed
                    var match = Regex.Match(value, @"^[a-zA-Z]:\\Users\\([^\\]+)", RegexOptions.IgnoreCase);

                    if (match.Success)
                    {
                        string newLocation = value.Replace(match.Value, Paths.UserProfile, StringComparison.InvariantCultureIgnoreCase);

                        if (Directory.Exists(newLocation))
                        {
                            installLocation = newLocation;
                            fixInstallLocation = true;
                        }
                    }
                }
            }

            // silently change install location if we detect a portable run
            if (installLocation is null && Directory.GetParent(Paths.Process)?.FullName is string processDir)
            {
                var files = Directory.GetFiles(processDir).Select(x => Path.GetFileName(x)).ToArray();

                // check if settings.json and state.json are the only files in the folder
                if (files.Length <= 3 && files.Contains("Settings.json") && files.Contains("State.json"))
                {
                    installLocation = processDir;
                    fixInstallLocation = true;
                }
            }

            if (fixInstallLocation && installLocation is not null)
            {
                var installer = new Installer
                {
                    InstallLocation = installLocation,
                    IsImplicitInstall = true
                };

                if (installer.CheckInstallLocation())
                {
                    Logger.WriteLine(LOG_IDENT, $"Changing install location to '{installLocation}'");
                    installer.DoInstall();
                }
                else
                {
                    // force reinstall
                    installLocation = null;
                }
            }

            if (installLocation is null)
            {
                Logger.Initialize(true);
                AssertWindowsOSVersion();
                Logger.WriteLine(LOG_IDENT, "Not installed, launching the installer");
                AssertWindowsOSVersion(); // prevent new installs from unsupported operating systems
                LaunchHandler.LaunchInstaller();
            }
            else
            {
                Paths.Initialize(installLocation);

                // ensure executable is in the install directory
                if (Paths.Process != Paths.Application && !File.Exists(Paths.Application))
                    File.Copy(Paths.Process, Paths.Application);

                Logger.Initialize(LaunchSettings.UninstallFlag.Active);

                if (!Logger.Initialized && !Logger.NoWriteMode)
                {
                    Logger.WriteLine(LOG_IDENT, "Possible duplicate launch detected, terminating.");
                    Terminate();
                }

                Settings.Load();

                State.Load();
                RobloxState.Load();
                FastFlags.Load();
                GlobalSettings.Load();

                Logger.WriteLine(LOG_IDENT, $"Distributor: {Settings.Prop.DistributorType}");

                if (Settings.Prop.AllowCookieAccess)
                    _ = Task.Run(Cookies.LoadCookies);

                if (!Locale.SupportedLocales.ContainsKey(Settings.Prop.Locale))
                {
                    Settings.Prop.Locale = "nil";
                    Settings.Save();
                }

                Locale.Set(Settings.Prop.Locale);

                // Test builds are where things break, including a theme that makes the
                // app unusable. Ask before anything from disk is applied, so the reset
                // is reachable even when the saved look is the problem.
                if (!LaunchSettings.UninstallFlag.Active && !LaunchSettings.UpgradeFlag.Active &&
                    !LaunchSettings.BackgroundUpdaterFlag.Active)
                    OfferPreReleaseReset();

                // Saved appearance comes back on every start.
                ThemeManager.ApplyByName(Settings.Prop.ActiveThemeName);

                // Launcher music belongs to the process, not a window, so opening
                // settings or accounts never interrupts it.
                if (!LaunchSettings.UninstallFlag.Active && !LaunchSettings.WatcherFlag.Active)
                    MusicPlayer.EnsureStart();

                if (!LaunchSettings.BypassUpdateCheck)
                    Installer.HandleUpgrade();

                // Announce an upgrade once, whichever way the new build got
                // here (updater, or a tester running the new exe by hand).
                // Helper processes (watcher, updater, uninstaller) never do.
                if (!LaunchSettings.WatcherFlag.Active && !LaunchSettings.BackgroundUpdaterFlag.Active &&
                    !LaunchSettings.UninstallFlag.Active && !LaunchSettings.QuietFlag.Active)
                    NotifyIfUpgraded();

#if !DEBUG && !QA_BUILD
                // Check at app startup, not just when Roblox is launched. Helper and
                // upgrade processes are excluded to avoid interrupting active sessions.
                if (!LaunchSettings.BypassUpdateCheck && !LaunchSettings.UpgradeFlag.Active &&
                    !LaunchSettings.BackgroundUpdaterFlag.Active && Settings.Prop.CheckForUpdates &&
                    await AppUpdater.CheckForUpdatesAsync())
                {
                    Terminate();
                    return;
                }
#endif

                _ = Task.Run(App.RemoteData.LoadData); // Load the upstream configuration in the background.

                WindowsRegistry.RegisterApis(); // we want to register those early on
                                                // so we wont have any issues with bloxshade

                LaunchHandler.ProcessLaunchArgs();
            }

            // you must *explicitly* call terminate when everything is done, it won't be called implicitly
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Bloxstrap.UI.ViewModels.Dialogs;
using Bloxstrap.UI.ViewModels.Installer;
using Wpf.Ui.Mvvm.Interfaces;

namespace Bloxstrap.UI.Elements.Dialogs
{
    /// <summary>
    /// Interaction logic for LaunchMenuDialog.xaml
    /// </summary>
    public partial class LaunchMenuDialog
    {
        private bool _animateBackground = true;
        private bool _actionWasDispatched;

        protected override bool AnimateThemeBackground => _animateBackground;

        public NextAction CloseAction = NextAction.Terminate;

        public event EventHandler? SettingsRequested;
        public event EventHandler<NextAction>? ActionRequested;

        public LaunchMenuDialog()
        {
            var viewModel = new LaunchMenuViewModel();
            viewModel.CloseWindowRequest += (_, closeAction) =>
            {
                CloseAction = closeAction;

                if (closeAction == NextAction.LaunchSettings)
                {
                    // Keep this exact menu window alive underneath Settings,
                    // but suspend its visual-tree updates and GIF decoder while
                    // the modal child edits the theme. Resume from current
                    // ThemeManager state after Settings returns.
                    SuspendThemeRefresh = true;
                    SetThemeBackgroundAnimation(false);
                    SettingsRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }

                _actionWasDispatched = true;
                Close();
                ActionRequested?.Invoke(this, closeAction);
            };

            viewModel.FactoryResetRequested += (_, _) => ConfirmFactoryReset();

            DataContext = viewModel;

            InitializeComponent();

            ApplyPreReleaseIdentity();
            WireMusic();

            // Closing with the window's system close button is the same as
            // selecting Exit. During application shutdown, do not dispatch a
            // second termination request from Closed.
            Closed += (_, _) =>
            {
                if (!_actionWasDispatched && Application.Current?.Dispatcher.HasShutdownStarted != true)
                    ActionRequested?.Invoke(this, CloseAction);
            };
        }

        public void SetThemeBackgroundAnimation(bool enabled)
        {
            if (_animateBackground == enabled)
                return;

            _animateBackground = enabled;
            ReapplyThemeBackground();
        }

        /// <summary>
        /// Test builds wear the alpha mark: the hourglass replaces the usual icon on
        /// the launch menu and in the taskbar.
        /// </summary>
        private void ApplyPreReleaseIdentity()
        {
            if (!App.IsPreReleaseBuild) return;

            try
            {
                var icon = new BitmapImage(new Uri("pack://application:,,,/Resources/BuffStrapAlpha.png", UriKind.Absolute));
                icon.Freeze();
                Icon = icon;
                AlphaLogo.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("LaunchMenuDialog::ApplyPreReleaseIdentity", ex.Message);
            }
        }

        private bool _suppressVolumeChange;
        private MusicWindow? _musicWindow;

        private void WireMusic()
        {
            MusicPlayer.Changed += OnMusicChanged;
            Closed += (_, _) => MusicPlayer.Changed -= OnMusicChanged;

            _suppressVolumeChange = true;
            MusicVolumeSlider.Value = MusicPlayer.Volume;
            _suppressVolumeChange = false;

            // The menu is where the music is heard, so it is started here as well:
            // startup order should never be the reason it stays silent.
            if (App.Settings.Prop.MusicEnabled && !MusicPlayer.IsStarted && !Bloxstrap.Utility.ThemeManager.IsThemeSongPlaying)
                MusicPlayer.Play(TimeSpan.FromSeconds(2));

            UpdateMusicBar();
        }

        private void OnMusicChanged(object? sender, EventArgs e) => UpdateMusicBar();

        private void UpdateMusicBar()
        {
            bool playing = MusicPlayer.IsPlaying && !MusicPlayer.IsPaused;

            MusicToggleButton.Content = playing ? "Pause" : "Play";

            var name = MusicPlayer.CurrentName;
            MusicTrackText.Text = name is not null
                ? "Music: " + name
                : App.Settings.Prop.MusicEnabled ? "Music is on, no tracks yet" : "Music is off";
        }

        private void MusicToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!App.Settings.Prop.MusicEnabled || MusicPlayer.Playlist().Count == 0)
            {
                OpenMusicWindow();
                return;
            }

            MusicPlayer.TogglePlayPause();
        }

        private void MusicLibrary_Click(object sender, RoutedEventArgs e) => OpenMusicWindow();

        /// <summary>
        /// The music library is a modeless tool window. Showing it modally disabled
        /// the launch menu underneath, which looked like BuffStrap had frozen.
        /// </summary>
        private void OpenMusicWindow()
        {
            if (_musicWindow is not null)
            {
                if (_musicWindow.WindowState == System.Windows.WindowState.Minimized)
                    _musicWindow.WindowState = System.Windows.WindowState.Normal;

                _musicWindow.Activate();
                return;
            }

            // The library is intentionally independent of the launch menu: closing
            // the menu to start Roblox must not close the portable music player.
            _musicWindow = new MusicWindow { ShowInTaskbar = true, WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen };
            Bloxstrap.Utility.MusicPlayer.SetDetachedWindowOpen(true);
            _musicWindow.Closed += (_, _) =>
            {
                _musicWindow = null;
                Bloxstrap.Utility.MusicPlayer.SetDetachedWindowOpen(false);
                UpdateMusicBar();
                if (App.HasDeferredExit)
                    App.CompleteDeferredExit();
            };
            _musicWindow.Show();
        }

        private void MusicVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressVolumeChange) return;

            MusicPlayer.Volume = (int)Math.Round(MusicVolumeSlider.Value);
            App.Settings.Save();
        }

        private void ConfirmFactoryReset()
        {
            var result = Frontend.ShowMessageBox(
                "Factory reset BuffStrap?\n\n" +
                "This deletes every BuffStrap setting, saved account session, favorite, imported cursor, log " +
                "and installed client copy on this Windows user, then reopens BuffStrap as if it were new.\n\n" +
                "Roblox itself, your games and Windows files are not touched.",
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo);

            if (result != MessageBoxResult.Yes)
                return;

            int removed;
            try
            {
                removed = Bloxstrap.Utility.FactoryReset.Clear();
            }
            catch (Exception ex)
            {
                Frontend.ShowMessageBox("The reset could not finish.\n\n" + ex.Message, MessageBoxImage.Error);
                return;
            }

            App.Logger.WriteLine("LaunchMenuDialog::ConfirmFactoryReset", $"Removed {removed} data entries");

            if (!Bloxstrap.Utility.FactoryReset.Reopen())
            {
                Frontend.ShowMessageBox("BuffStrap was reset but could not reopen itself. Start it again from its shortcut.", MessageBoxImage.Information);
            }

            // Exit without saving settings again, so nothing is written back.
            App.Terminate();
        }
    }
}

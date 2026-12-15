using System.Windows;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

using Bloxstrap.UI.Elements.Dialogs;

namespace Bloxstrap.UI.ViewModels.Installer
{
    public class LaunchMenuViewModel
    {
        public string Version
        {
            get
            {
                string version = string.Format(Strings.Menu_About_Version, App.Version);

                if (App.IsPreReleaseBuild)
                {
                    // The exact test build matters to a tester: alpha.3 and alpha.4
                    // look identical otherwise.
                    string tag = App.BuildMetadata.CommitRef;
                    int slash = tag.LastIndexOf('/');
                    string name = slash >= 0 ? tag[(slash + 1)..] : tag;

                    return String.IsNullOrWhiteSpace(name)
                        ? version + " (pre-release)"
                        : $"{version} · {name}";
                }
                if (!App.IsActionBuild || App.IsProductionBuild) return version;
                string commit = App.BuildMetadata.CommitHash;
                string revision = String.IsNullOrEmpty(commit) ? "" : " " + commit[..Math.Min(commit.Length, 7)];
                return version + " · test build" + revision;
            }
        }

        public ICommand LaunchSettingsCommand => new RelayCommand(LaunchSettings);

        public ICommand LaunchRobloxCommand => new RelayCommand(LaunchRoblox);

        public ICommand LaunchFavoritesCommand => new RelayCommand(LaunchFavorites);

        public ICommand LaunchAccountsCommand => new RelayCommand(LaunchAccounts);

        public event EventHandler<NextAction>? CloseWindowRequest;

        /// <summary>Raised when Global settings is pressed with Alt+Shift+Control held.</summary>
        public event EventHandler? FactoryResetRequested;

        private void LaunchSettings()
        {
            // Hidden gesture. Holding all three modifiers turns this one action
            // into a factory reset, so the destructive option has no button of its own.
            const ModifierKeys resetKeys = ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Control;

            if ((Keyboard.Modifiers & resetKeys) == resetKeys)
            {
                FactoryResetRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            CloseWindowRequest?.Invoke(this, NextAction.LaunchSettings);
        }

        private void LaunchRoblox() => CloseWindowRequest?.Invoke(this, NextAction.LaunchRoblox);

        private void LaunchFavorites() => ShowModelessOwnedWindow<FavoritesWindow>();

        private void LaunchAccounts() => ShowModelessOwnedWindow<AccountsWindow>();

        private static void ShowModelessOwnedWindow<T>() where T : Window, new()
        {
            var existing = Application.Current.Windows.OfType<T>().FirstOrDefault();
            if (existing is not null)
            {
                if (existing.WindowState == System.Windows.WindowState.Minimized)
                    existing.WindowState = System.Windows.WindowState.Normal;
                existing.Activate();
                return;
            }

            // Keep tool windows independent of the modal launch-menu window. Assigning
            // it as Owner here caused Windows/WPF activation to leave the menu disabled
            // after opening Accounts or Favorites.
            var window = new T
            {
                ShowInTaskbar = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            };
            window.Show();
            window.Activate();
        }
    }
}

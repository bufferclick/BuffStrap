using System.Text.RegularExpressions;
using System.Windows;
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
                    // The exact test build matters to a tester: alpha X and
                    // alpha XI look identical otherwise.
                    string tag = App.BuildMetadata.CommitRef;
                    int slash = tag.LastIndexOf('/');
                    string name = slash >= 0 ? tag[(slash + 1)..] : tag;

                    var alpha = Regex.Match(name, @"alpha\.(\d+)", RegexOptions.IgnoreCase);
                    if (alpha.Success && int.TryParse(alpha.Groups[1].Value, out int number))
                        return $"{version} · alpha {ToRomanNumeral(number)}";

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

        /// <summary>1 → I, 9 → IX, 11 → XI. Build names are small, so a short table does it.</summary>
        internal static string ToRomanNumeral(int number)
        {
            if (number <= 0)
                return number.ToString();

            var builder = new System.Text.StringBuilder();
            foreach ((int value, string numeral) in new[]
            {
                (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")
            })
            {
                while (number >= value)
                {
                    builder.Append(numeral);
                    number -= value;
                }
            }
            return builder.ToString();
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

        private void LaunchRoblox()
        {
            // Hold Alt+F while pressing Launch Roblox to force the launch:
            // any stuck or invisible Roblox clients are closed first and the
            // "Roblox is already running" prompt is skipped, for PCs where
            // Roblox refuses to open the normal way.
            bool force = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt
                         && Keyboard.IsKeyDown(Key.F);

            if (force)
                LaunchHandler.ForceNextRobloxLaunch = true;

            CloseWindowRequest?.Invoke(this, NextAction.LaunchRoblox);
        }

        // Favorites and Accounts are modeless, exactly like the music window.
        // They used to be shown with ShowDialog(), which disables every other
        // BuffStrap window for as long as they are open — the main menu looked
        // completely frozen, with no way back except closing the dialog.
        private static FavoritesWindow? _favoritesWindow;
        private static AccountsWindow? _accountsWindow;

        private void LaunchFavorites()
        {
            if (_favoritesWindow is not null)
            {
                Activate(_favoritesWindow);
                return;
            }

            _favoritesWindow = new FavoritesWindow();
            _favoritesWindow.Closed += (_, _) => _favoritesWindow = null;
            _favoritesWindow.Show();
        }

        private void LaunchAccounts()
        {
            if (_accountsWindow is not null)
            {
                Activate(_accountsWindow);
                return;
            }

            _accountsWindow = new AccountsWindow();
            _accountsWindow.Closed += (_, _) => _accountsWindow = null;
            _accountsWindow.Show();
        }

        private static void Activate(Window window)
        {
            if (window.WindowState == System.Windows.WindowState.Minimized)
                window.WindowState = System.Windows.WindowState.Normal;

            window.Activate();
        }
    }
}

using Bloxstrap.Models.Persistable;
using Bloxstrap.Utility;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    /// <summary>
    /// Theme editor: one place for the accent colour, background, icon and font,
    /// with up to 15 saved appearances and an encrypted exchange format.
    /// </summary>
    public partial class ThemesPage
    {
        private LauncherTheme _draft = new();
        private bool _loading;

        public ThemesPage()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshAll();
        }

        private static readonly string[] FontSuggestions =
        {
            "Segoe UI", "Inter", "Bahnschrift", "Cascadia Mono", "Consolas", "Comic Sans MS",
            "Georgia", "Impact", "Segoe UI Black", "Trebuchet MS", "Verdana"
        };

        private void RefreshAll()
        {
            _loading = true;

            ThemeList.Items.Clear();
            foreach (var theme in ThemeManager.Saved)
                ThemeList.Items.Add(theme.Name);

            ThemeList.SelectedItem = _draft.Name;
            CountText.Text = $"{ThemeManager.Saved.Count} of 15 saved";

            FontBox.Items.Clear();
            FontBox.Items.Add("Default");
            foreach (string font in FontSuggestions)
                FontBox.Items.Add(font);
            FontBox.SelectedItem = _draft.FontFamily ?? "Default";

            _loading = false;
            UpdateFields();
        }

        private void UpdateFields()
        {
            NameBox.Text = _draft.Name;
            AccentText.Text = _draft.AccentColor;
            OpacityText.Text = $"{(int)Math.Round(_draft.BackgroundOpacity * 100)}%";

            try
            {
                var colour = (Color)ColorConverter.ConvertFromString(_draft.AccentColor);
                AccentSwatch.Background = new SolidColorBrush(colour);
            }
            catch (Exception) { AccentSwatch.Background = Brushes.IndianRed; }

            BackgroundText.Text = _draft.BackgroundImage is null ? "None" : Path.GetFileName(_draft.BackgroundImage);
            IconText.Text = _draft.IconPath is null ? "Default" : Path.GetFileName(_draft.IconPath);
            FontText.Text = _draft.FontPath is not null
                ? "Imported: " + Path.GetFileName(_draft.FontPath)
                : _draft.FontFamily ?? "Default";
        }

        private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ThemeList.SelectedItem is not string name) return;

            if (ThemeManager.Find(name) is LauncherTheme theme)
            {
                _draft = theme.Clone();
                UpdateFields();
            }
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            _draft = new LauncherTheme { Name = NextName() };
            ThemeList.SelectedItem = null;
            RefreshAll();
        }

        private string NextName()
        {
            for (int index = 1; index < 100; index++)
            {
                string name = index == 1 ? "My theme" : $"My theme {index}";
                if (ThemeManager.Find(name) is null) return name;
            }

            return "My theme";
        }

        private void PickAccent_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
            try
            {
                var current = (Color)ColorConverter.ConvertFromString(_draft.AccentColor);
                dialog.Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B);
            }
            catch (Exception) { }

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            _draft.AccentColor = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
            UpdateFields();
        }

        private void PickBackground_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a background",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            _draft.BackgroundImage = dialog.FileName;
            UpdateFields();
        }

        private void ClearBackground_Click(object sender, RoutedEventArgs e)
        {
            _draft.BackgroundImage = null;
            UpdateFields();
        }

        private void PickIcon_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a launcher icon",
                Filter = "Images (*.png;*.jpg;*.ico)|*.png;*.jpg;*.ico|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            _draft.IconPath = dialog.FileName;
            UpdateFields();
        }

        private void ClearIcon_Click(object sender, RoutedEventArgs e)
        {
            _draft.IconPath = null;
            UpdateFields();
        }

        private void PickFont_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a font",
                Filter = "Fonts (*.ttf;*.otf)|*.ttf;*.otf"
            };

            if (dialog.ShowDialog() != true) return;

            _draft.FontPath = dialog.FileName;
            UpdateFields();
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();
            ThemeManager.Apply(_draft);
        }

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();

            if (ThemeManager.Store(_draft.Clone()))
            {
                Frontend.ShowMessageBox($"\"{_draft.Name}\" is saved.", MessageBoxImage.Information);
                RefreshAll();
            }
            else
            {
                Frontend.ShowMessageBox("You already have 15 themes. Delete one before saving another.", MessageBoxImage.Warning);
            }
        }

        private void Update_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();

            if (ThemeManager.Find(_draft.Name) is null)
            {
                Frontend.ShowMessageBox("That name is not saved yet. Use Save as new.", MessageBoxImage.Information);
                return;
            }

            ThemeManager.Store(_draft.Clone());
            RefreshAll();
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (ThemeList.SelectedItem is not string name || ThemeManager.Find(name) is not LauncherTheme theme)
            {
                Frontend.ShowMessageBox("Pick a saved theme first.", MessageBoxImage.Information);
                return;
            }

            if (Frontend.ShowMessageBox($"Delete \"{theme.Name}\"?", MessageBoxImage.Question, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;

            ThemeManager.Delete(theme);
            _draft = new LauncherTheme { Name = NextName() };
            RefreshAll();
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();

            var dialog = new SaveFileDialog
            {
                Title = "Export theme",
                Filter = "BuffStrap theme (*.buffstrap)|*.buffstrap",
                FileName = _draft.Name + ".buffstrap"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                ThemeManager.Export(_draft, dialog.FileName);
                Frontend.ShowMessageBox("Theme exported. The file is encrypted, so it can be shared safely.", MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Frontend.ShowMessageBox("Could not export that theme.\n\n" + ex.Message, MessageBoxImage.Error);
            }
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import a theme",
                Filter = "BuffStrap theme (*.buffstrap)|*.buffstrap|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                var theme = ThemeManager.Import(dialog.FileName);

                if (ThemeManager.Store(theme))
                {
                    _draft = theme.Clone();
                    ThemeManager.Apply(_draft);
                    RefreshAll();
                    Frontend.ShowMessageBox($"\"{theme.Name}\" was added to your themes and applied.", MessageBoxImage.Information);
                }
                else
                {
                    Frontend.ShowMessageBox("The theme was read, but you already have 15 saved. Delete one and import again.", MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Frontend.ShowMessageBox("That theme file could not be used.\n\n" + ex.Message, MessageBoxImage.Error);
            }
        }

        private void ReadFields()
        {
            string name = NameBox.Text.Trim();
            _draft.Name = name.Length == 0 ? "My theme" : name[..Math.Min(name.Length, 60)];
            _draft.BackgroundOpacity = OpacitySlider.Value;

            _draft.FontFamily = FontBox.SelectedItem is string font && font != "Default" ? font : null;
        }
    }
}

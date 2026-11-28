using Bloxstrap.Models.Persistable;
using Bloxstrap.Utility;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MediaFont = System.Windows.Media.FontFamily;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    /// <summary>
    /// Theme editor: one place for the accent colour, background, icon and font,
    /// with the built-in Default preset, up to 15 saved appearances, and an
    /// encrypted exchange format.
    /// </summary>
    public partial class ThemesPage
    {
        /// <summary>One row in the theme list.</summary>
        public class ThemeEntry
        {
            public string Name { get; set; } = "";
            public bool IsPreset { get; set; }
            public Visibility BadgeVisibility => IsPreset ? Visibility.Visible : Visibility.Collapsed;
            public LauncherTheme Theme { get; set; } = new();
        }

        /// <summary>One row in the font picker, drawn in its own typeface.</summary>
        public class FontChoice
        {
            public string Name { get; set; } = "";
            public string? Source { get; set; }
            public MediaFont? Family { get; set; }
        }

        private LauncherTheme _draft = new();
        private bool _loading;
        private bool _built;
        private bool _isPreset;
        private List<FontChoice> _fonts = new();

        public ThemesPage()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshAll();
        }

        private void RefreshAll()
        {
            _loading = true;

            if (!_built)
            {
                BuildFontList();
                _built = true;
            }

            // Presets first, then whatever the user has saved.
            var entries = new List<ThemeEntry>();

            foreach (var preset in ThemeManager.Presets)
                entries.Add(new ThemeEntry { Name = preset.Name, IsPreset = true, Theme = preset });

            foreach (var theme in ThemeManager.Saved)
                entries.Add(new ThemeEntry { Name = theme.Name, Theme = theme });

            ThemeList.ItemsSource = entries;
            CountText.Text = $"{ThemeManager.Saved.Count} of 15 of your own themes";

            string target = _isPreset ? _draft.Name : _draft.Name;
            ThemeList.SelectedItem = entries.FirstOrDefault(x => x.Name.Equals(target, StringComparison.OrdinalIgnoreCase));

            _loading = false;
            UpdateFields();
        }

        private void UpdateFields()
        {
            NameBox.Text = _draft.Name;
            AccentText.Text = _draft.AccentColor.ToUpperInvariant();

            var colour = ParseColour(_draft.AccentColor);
            AccentSwatch.Background = new SolidColorBrush(colour);
            Picker.SelectedColor = colour;

            OpacitySlider.Value = _draft.BackgroundOpacity;

            BackgroundText.Text = _draft.BackgroundImage is null ? "None" : Path.GetFileName(_draft.BackgroundImage);
            IconText.Text = _draft.IconPath is null ? "Default" : Path.GetFileName(_draft.IconPath);
            FontText.Text = _draft.FontPath is not null
                ? "Imported: " + Path.GetFileName(_draft.FontPath)
                : _draft.FontFamily ?? "Default";

            PresetNotice.Visibility = _isPreset ? Visibility.Visible : Visibility.Collapsed;

            if (!_loading)
            {
                _loading = true;
                FontBox.SelectedItem = _fonts.FirstOrDefault(x =>
                    (x.Source ?? "").Equals(_draft.FontFamily ?? "", StringComparison.OrdinalIgnoreCase));
                _loading = false;
            }
        }

        private static Color ParseColour(string? hex)
        {
            try
            {
                if (hex is not null)
                    return (Color)ColorConverter.ConvertFromString(hex);
            }
            catch (Exception) { }

            return Color.FromRgb(0xA3, 0x4D, 0x54);
        }

        /// <summary>Every installed font, each drawn in itself, plus any imported file.</summary>
        private void BuildFontList()
        {
            var list = new List<FontChoice> { new() { Name = "Default", Source = null, Family = null } };

            try
            {
                foreach (var family in Fonts.SystemFontFamilies)
                {
                    string name = family.FamilyNames.Values.FirstOrDefault() ?? family.Source;

                    list.Add(new FontChoice
                    {
                        Name = name,
                        Source = family.Source,
                        Family = family
                    });
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemesPage::BuildFontList", ex.Message);
            }

            if (_draft.FontPath is string path && File.Exists(path))
            {
                try
                {
                    var directory = new Uri(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar);
                    var imported = Fonts.GetFontFamilies(directory, Path.GetFileName(path)).FirstOrDefault();

                    if (imported is not null)
                        list.Insert(1, new FontChoice { Name = "Imported: " + imported.Source, Source = null, Family = imported });
                }
                catch (Exception) { }
            }

            _fonts = list
                .Take(1)
                .Concat(list.Skip(1).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
                .ToList();

            _loading = true;
            FontBox.ItemsSource = _fonts;
            _loading = false;
        }

        private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ThemeList.SelectedItem is not ThemeEntry entry) return;

            _isPreset = entry.IsPreset;

            // A copy, so editing never writes into a preset or an unsaved theme.
            _draft = entry.IsPreset ? entry.Theme.Clone() : entry.Theme.Clone();

            // Pressing a theme applies it there and then.
            ThemeManager.Apply(entry.Theme);

            UpdateFields();
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            _isPreset = false;
            _draft = new LauncherTheme { Name = NextName() };

            _loading = true;
            ThemeList.SelectedItem = null;
            _loading = false;

            UpdateFields();
        }

        private string NextName()
        {
            for (int index = 1; index < 100; index++)
            {
                string name = index == 1 ? "My theme" : $"My theme {index}";

                if (ThemeManager.Find(name) is null)
                    return name;
            }

            return "My theme";
        }

        private void Accent_Click(object sender, RoutedEventArgs e)
        {
            Picker.SelectedColor = ParseColour(_draft.AccentColor);
            ColorPopup.IsOpen = true;
        }

        private void Picker_ColorChanged(object? sender, EventArgs e)
        {
            var colour = Picker.SelectedColor;

            _draft.AccentColor = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";
            AccentSwatch.Background = new SolidColorBrush(colour);
            AccentText.Text = _draft.AccentColor.ToUpperInvariant();

            // Show the new colour straight away, on every open window.
            ThemeManager.PreviewAccent(colour);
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
            ThemeManager.Apply(_draft);
            UpdateFields();
        }

        private void ClearBackground_Click(object sender, RoutedEventArgs e)
        {
            _draft.BackgroundImage = null;
            ThemeManager.Apply(_draft);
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
            ThemeManager.Apply(_draft);
            UpdateFields();
        }

        private void ClearIcon_Click(object sender, RoutedEventArgs e)
        {
            _draft.IconPath = null;
            ThemeManager.Apply(_draft);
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
            _draft.FontFamily = null;

            BuildFontList();
            ThemeManager.Apply(_draft);
            UpdateFields();
        }

        private void FontBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || FontBox.SelectedItem is not FontChoice choice) return;

            // Picking an installed font clears an imported file, and the other way round.
            if (choice.Name.StartsWith("Imported:", StringComparison.Ordinal))
                return;

            _draft.FontPath = null;
            _draft.FontFamily = choice.Source;

            ThemeManager.Apply(_draft);
            UpdateFields();
        }

        private void ReadFields()
        {
            string name = NameBox.Text.Trim();
            _draft.Name = name.Length == 0 ? "My theme" : name[..Math.Min(name.Length, 60)];
            _draft.BackgroundOpacity = OpacitySlider.Value;
        }

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();

            if (_isPreset)
            {
                // Copying a preset is fine; it just needs its own name.
                _draft = _draft.Clone();
                _draft.Name = NextName();
                NameBox.Text = _draft.Name;
            }

            if (!ThemeManager.Store(_draft.Clone()))
            {
                Frontend.ShowMessageBox("You already have 15 themes. Delete one before saving another.", MessageBoxImage.Warning);
                return;
            }

            _isPreset = false;
            RefreshAll();
        }

        private void Update_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();

            if (_isPreset || ThemeManager.IsPreset(_draft.Name))
            {
                Frontend.ShowMessageBox("The Default theme is built in and cannot be changed. Use Save as new to keep a copy of your own.", MessageBoxImage.Information);
                return;
            }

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
            if (ThemeList.SelectedItem is not ThemeEntry entry)
            {
                Frontend.ShowMessageBox("Pick one of your themes first.", MessageBoxImage.Information);
                return;
            }

            if (entry.IsPreset)
            {
                Frontend.ShowMessageBox("The Default theme is built in and cannot be deleted.", MessageBoxImage.Information);
                return;
            }

            if (Frontend.ShowMessageBox($"Delete \"{entry.Name}\"?", MessageBoxImage.Question, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;

            ThemeManager.Delete(entry.Theme);

            _draft = ThemeManager.Default.Clone();
            _isPreset = true;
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
                    _isPreset = false;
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
    }
}

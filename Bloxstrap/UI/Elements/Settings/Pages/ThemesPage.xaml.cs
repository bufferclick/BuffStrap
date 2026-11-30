using Bloxstrap.Models.Persistable;
using Bloxstrap.Utility;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MediaFont = System.Windows.Media.FontFamily;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    /// <summary>
    /// Theme editor: accent, button gradient, panels, background, icon and font,
    /// with the built-in Default preset, up to 15 saved themes and an encrypted
    /// exchange format.
    ///
    /// Nothing here has to be confirmed: selecting a theme applies it, and every
    /// edit is applied at once and saved a moment later into the selected theme.
    /// </summary>
    public partial class ThemesPage
    {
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

        private enum ColourTarget
        {
            Accent,
            GradientStart,
            GradientEnd,
            Panel,
            BackgroundStart,
            BackgroundEnd
        }

        private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

        private LauncherTheme _draft = new();
        private List<FontChoice> _fonts = new();
        private ColourTarget _colourTarget = ColourTarget.Accent;
        private bool _loading;
        private bool _built;
        private bool _isPreset;

        /// <summary>The saved theme being edited, or null for a preset or a new draft.</summary>
        private string? _savedName;

        public ThemesPage()
        {
            InitializeComponent();

            Loaded += (_, _) => RefreshAll();
            _saveTimer.Tick += (_, _) => Persist();
        }

        // ------------------------------------------------------------- list

        private void RefreshAll()
        {
            _loading = true;

            if (!_built)
            {
                BuildFontList();
                _built = true;
            }

            var entries = new List<ThemeEntry>();

            foreach (var preset in ThemeManager.Presets)
                entries.Add(new ThemeEntry { Name = preset.Name, IsPreset = true, Theme = preset });

            foreach (var theme in ThemeManager.Saved)
                entries.Add(new ThemeEntry { Name = theme.Name, Theme = theme });

            ThemeList.ItemsSource = entries;
            CountText.Text = $"{ThemeManager.Saved.Count} of 15 of your own themes";

            ThemeList.SelectedItem = entries.FirstOrDefault(x => x.Name.Equals(_draft.Name, StringComparison.OrdinalIgnoreCase));

            _loading = false;
            UpdateFields();
        }

        private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ThemeList.SelectedItem is not ThemeEntry entry) return;

            // Anything pending belongs to the theme being left behind.
            _saveTimer.Stop();

            _isPreset = entry.IsPreset;
            _savedName = entry.IsPreset ? null : entry.Name;

            // A copy, so editing never writes into a preset.
            _draft = entry.Theme.Clone();

            // Pressing a theme applies it there and then.
            ThemeManager.Apply(entry.Theme);

            UpdateFields();
        }

        // ----------------------------------------------------------- editing

        private void UpdateFields()
        {
            _loading = true;

            NameBox.Text = _draft.Name;

            var accent = ParseColour(_draft.AccentColor);
            AccentSwatch.Background = new SolidColorBrush(accent);
            AccentText.Text = _draft.AccentColor.ToUpperInvariant();

            var start = ParseColour(_draft.ButtonStartColor ?? _draft.AccentColor);
            var end = ParseColour(_draft.ButtonEndColor ?? _draft.AccentColor);
            GradientStartSwatch.Background = new SolidColorBrush(start);
            GradientEndSwatch.Background = new SolidColorBrush(end);
            GradientText.Text = _draft.ButtonStartColor is null
                ? "Flat accent"
                : $"{_draft.ButtonStartColor.ToUpperInvariant()} to {(end).ToString()[3..]}";

            var panel = ParseColour(_draft.PanelColor ?? "#202020");
            PanelSwatch.Background = new SolidColorBrush(panel);
            PanelText.Text = _draft.PanelColor?.ToUpperInvariant() ?? "Default";

            var backgroundStart = ParseColour(_draft.BackgroundStartColor ?? "#202020");
            var backgroundEnd = ParseColour(_draft.BackgroundEndColor ?? _draft.BackgroundStartColor ?? "#202020");
            BackgroundStartSwatch.Background = new SolidColorBrush(backgroundStart);
            BackgroundEndSwatch.Background = new SolidColorBrush(backgroundEnd);
            BackgroundGradientText.Text = _draft.BackgroundStartColor is null && _draft.BackgroundEndColor is null
                ? "None"
                : $"{_draft.BackgroundStartColor ?? _draft.BackgroundEndColor} to {_draft.BackgroundEndColor ?? _draft.BackgroundStartColor}";

            BackgroundAngleSlider.Value = Math.Clamp(_draft.BackgroundGradientAngle, 0, 360);
            BackgroundAngleText.Text = $"{(int)Math.Round(_draft.BackgroundGradientAngle)}°";
            FocusXSlider.Value = Math.Clamp(_draft.BackgroundFocusX, 0, 1);
            FocusYSlider.Value = Math.Clamp(_draft.BackgroundFocusY, 0, 1);

            OpacitySlider.Value = _draft.BackgroundOpacity;
            OpacityText.Text = $"{(int)Math.Round(_draft.BackgroundOpacity * 100)}%";

            BackgroundText.Text = _draft.BackgroundImage is null ? "None" : Path.GetFileName(_draft.BackgroundImage);
            ThemeSongText.Text = _draft.ThemeSongPath is null ? "None" : Path.GetFileName(_draft.ThemeSongPath);
            IconText.Text = _draft.IconPath is null ? "Default" : Path.GetFileName(_draft.IconPath);
            FontText.Text = _draft.FontPath is not null
                ? "Imported: " + Path.GetFileName(_draft.FontPath)
                : _draft.FontFamily ?? "Default";

            PresetNotice.Visibility = _isPreset ? Visibility.Visible : Visibility.Collapsed;

            FontBox.SelectedItem = _fonts.FirstOrDefault(x =>
                (x.Source ?? "").Equals(_draft.FontFamily ?? "", StringComparison.OrdinalIgnoreCase));

            _loading = false;
        }

        /// <summary>Writes the draft back into its saved theme, renaming it if needed.</summary>
        private void Persist()
        {
            if (_isPreset)
                return;

            // A theme that has never been stored is created here, on the first
            // edit, so nothing in the editor needs a save button.
            if (_savedName is null)
            {
                string name = NameBox.Text.Trim();

                if (name.Length == 0 || ThemeManager.Find(name) is not null)
                    name = NextName();

                _draft.Name = name;
                _savedName = name;

                if (!ThemeManager.Store(_draft.Clone()))
                {
                    NameHint.Text = "You already have 15 themes. Delete one before creating another.";
                    NameHint.Visibility = Visibility.Visible;
                    return;
                }

                RefreshAll();
                return;
            }

            string desired = NameBox.Text.Trim();
            if (desired.Length == 0)
                desired = _savedName;

            if (desired.Length > 60)
                desired = desired[..60];

            if (!desired.Equals(_savedName, StringComparison.Ordinal))
            {
                if (!ThemeManager.Rename(ThemeManager.Find(_savedName) ?? _draft, desired))
                {
                    NameHint.Text = "That name is already used by another theme.";
                    NameHint.Visibility = Visibility.Visible;
                    return;
                }

                _savedName = desired;
            }

            NameHint.Visibility = Visibility.Collapsed;

            _draft.Name = _savedName!;
            ThemeManager.Store(_draft.Clone());
        }

        private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;

            _draft.Name = NameBox.Text.Trim();

            if (_savedName is not null)
            {
                _saveTimer.Stop();
                _saveTimer.Start();
            }
        }

        private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // The slider raises this while the XAML is still being read, before the
            // label that shows the value exists.
            if (_loading || OpacityText is null) return;

            _draft.BackgroundOpacity = e.NewValue;
            OpacityText.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
            ThemeManager.SetBackgroundOpacity(_draft, e.NewValue);
            QueueSave();
        }

        private void BackgroundAngle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading || BackgroundAngleText is null) return;

            _draft.BackgroundGradientAngle = e.NewValue;
            BackgroundAngleText.Text = $"{(int)Math.Round(e.NewValue)}°";
            ThemeManager.PreviewBrushes(_draft);
            QueueSave();
        }

        private void BackgroundFocus_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // XAML initializes the sliders before both named controls exist.
            if (_loading || FocusXSlider is null || FocusYSlider is null) return;

            _draft.BackgroundFocusX = FocusXSlider.Value;
            _draft.BackgroundFocusY = FocusYSlider.Value;
            ThemeManager.RefreshBackgroundPosition(_draft);
            QueueSave();
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            _saveTimer.Stop();
            _isPreset = false;

            // Starts from what is on screen, so pressing New theme never changes
            // the look the owner just set up.
            _draft = _draft.Clone();
            _draft.Name = NextName();

            if (!ThemeManager.Store(_draft.Clone()))
            {
                Frontend.ShowMessageBox("You already have 15 themes. Delete one before creating another.", MessageBoxImage.Warning);
                return;
            }

            _savedName = _draft.Name;

            ThemeManager.Apply(_draft);
            RefreshAll();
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

        // ---------------------------------------------------------- colours

        private void Accent_Click(object sender, RoutedEventArgs e) => OpenPicker(sender, ColourTarget.Accent);
        private void GradientStart_Click(object sender, RoutedEventArgs e) => OpenPicker(sender, ColourTarget.GradientStart);
        private void GradientEnd_Click(object sender, RoutedEventArgs e) => OpenPicker(sender, ColourTarget.GradientEnd);
        private void Panel_Click(object sender, RoutedEventArgs e) => OpenPicker(sender, ColourTarget.Panel);
        private void BackgroundStart_Click(object sender, RoutedEventArgs e) => OpenPicker(sender, ColourTarget.BackgroundStart);
        private void BackgroundEnd_Click(object sender, RoutedEventArgs e) => OpenPicker(sender, ColourTarget.BackgroundEnd);

        private void OpenPicker(object sender, ColourTarget target)
        {
            _colourTarget = target;

            Picker.SelectedColor = target switch
            {
                ColourTarget.GradientStart => ParseColour(_draft.ButtonStartColor ?? _draft.AccentColor),
                ColourTarget.GradientEnd => ParseColour(_draft.ButtonEndColor ?? _draft.AccentColor),
                ColourTarget.Panel => ParseColour(_draft.PanelColor ?? "#202020"),
                ColourTarget.BackgroundStart => ParseColour(_draft.BackgroundStartColor ?? _draft.BackgroundEndColor ?? "#202020"),
                ColourTarget.BackgroundEnd => ParseColour(_draft.BackgroundEndColor ?? _draft.BackgroundStartColor ?? "#202020"),
                _ => ParseColour(_draft.AccentColor)
            };

            if (sender is UIElement element)
                ColorPopup.PlacementTarget = element;

            ColorPopup.IsOpen = true;
        }

        private void Picker_ColorChanged(object? sender, EventArgs e)
        {
            var colour = Picker.SelectedColor;
            string hex = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";

            switch (_colourTarget)
            {
                case ColourTarget.GradientStart:
                    _draft.ButtonStartColor = hex;
                    GradientStartSwatch.Background = new SolidColorBrush(colour);
                    break;

                case ColourTarget.GradientEnd:
                    _draft.ButtonEndColor = hex;
                    GradientEndSwatch.Background = new SolidColorBrush(colour);
                    break;

                case ColourTarget.Panel:
                    _draft.PanelColor = hex;
                    PanelSwatch.Background = new SolidColorBrush(colour);
                    PanelText.Text = hex.ToUpperInvariant();
                    break;

                case ColourTarget.BackgroundStart:
                    _draft.BackgroundStartColor = hex;
                    BackgroundStartSwatch.Background = new SolidColorBrush(colour);
                    break;

                case ColourTarget.BackgroundEnd:
                    _draft.BackgroundEndColor = hex;
                    BackgroundEndSwatch.Background = new SolidColorBrush(colour);
                    break;

                default:
                    _draft.AccentColor = hex;
                    AccentSwatch.Background = new SolidColorBrush(colour);
                    AccentText.Text = hex.ToUpperInvariant();
                    break;
            }

            BackgroundGradientText.Text = _draft.BackgroundStartColor is null && _draft.BackgroundEndColor is null
                ? "None"
                : $"{_draft.BackgroundStartColor ?? _draft.BackgroundEndColor} to {_draft.BackgroundEndColor ?? _draft.BackgroundStartColor}";

            // Cheap while dragging: repaint shared brushes; do not restyle windows.
            ThemeManager.PreviewBrushes(_draft);
            QueueSave();
        }

        private void QueueSave()
        {
            if (_isPreset) return;

            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void GradientClear_Click(object sender, RoutedEventArgs e)
        {
            _draft.ButtonStartColor = null;
            _draft.ButtonEndColor = null;
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        private void PanelClear_Click(object sender, RoutedEventArgs e)
        {
            _draft.PanelColor = null;
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        private void BackgroundGradientClear_Click(object sender, RoutedEventArgs e)
        {
            _draft.BackgroundStartColor = null;
            _draft.BackgroundEndColor = null;
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        // --------------------------------------------------------- artwork

        private void PickBackground_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a background",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            _draft.BackgroundImage = dialog.FileName;
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        private void ClearBackground_Click(object sender, RoutedEventArgs e)
        {
            _draft.BackgroundImage = null;
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        private void PickThemeSong_Click(object sender, RoutedEventArgs e)
        {
            if (_isPreset)
            {
                Frontend.ShowMessageBox("Duplicate the built-in theme before adding a song.", MessageBoxImage.Information);
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = "Choose a looping theme song (20 MB maximum)",
                Filter = "Audio files (*.mp3;*.wav;*.aiff;*.aif;*.wma;*.m4a)|*.mp3;*.wav;*.aiff;*.aif;*.wma;*.m4a"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var info = new FileInfo(dialog.FileName);
                if (info.Length == 0 || info.Length > ThemeManager.MaxAssetBytes)
                    throw new InvalidDataException("Theme songs must be between 1 byte and 20 MB.");

                string extension = info.Extension.ToLowerInvariant();
                string safeName = new string((_savedName ?? _draft.Name).Select(c =>
                    Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim();
                string directory = Path.Combine(ThemeManager.ThemesRoot, String.IsNullOrWhiteSpace(safeName) ? "theme" : safeName);
                Directory.CreateDirectory(directory);
                string destination = Path.Combine(directory, "theme-song" + extension);
                File.Copy(dialog.FileName, destination, true);

                _draft.ThemeSongPath = destination;
                _draft.ThemeSongExtension = extension;
                ThemeSongText.Text = Path.GetFileName(destination);
                ThemeManager.Apply(_draft);
                QueueSave();
            }
            catch (Exception ex)
            {
                Frontend.ShowMessageBox("Could not use that theme song.\n\n" + ex.Message, MessageBoxImage.Error);
            }
        }

        private void ClearThemeSong_Click(object sender, RoutedEventArgs e)
        {
            _draft.ThemeSongPath = null;
            _draft.ThemeSongExtension = null;
            ThemeSongText.Text = "None";
            ThemeManager.Apply(_draft);
            QueueSave();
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
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        private void ClearIcon_Click(object sender, RoutedEventArgs e)
        {
            _draft.IconPath = null;
            ThemeManager.ApplySilently(_draft);
            QueueSave();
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
            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        private void FontBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || FontBox.SelectedItem is not FontChoice choice) return;
            if (choice.Name.StartsWith("Imported:", StringComparison.Ordinal)) return;

            _draft.FontPath = null;
            _draft.FontFamily = choice.Source;

            ThemeManager.ApplySilently(_draft);
            QueueSave();
            UpdateFields();
        }

        /// <summary>Every installed font, each drawn in itself, plus an imported file.</summary>
        private void BuildFontList()
        {
            var list = new List<FontChoice> { new() { Name = "Default", Source = null, Family = null } };

            try
            {
                foreach (var family in Fonts.SystemFontFamilies)
                {
                    list.Add(new FontChoice
                    {
                        Name = family.FamilyNames.Values.FirstOrDefault() ?? family.Source,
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
                        list.Insert(1, new FontChoice { Name = "Imported: " + imported.Source, Family = imported });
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

        // ------------------------------------------------------- save/delete

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            // Copies the theme on screen (including a preset) into a new saved one.
            _draft = _draft.Clone();
            _draft.Name = NextName();
            NameBox.Text = _draft.Name;

            if (!ThemeManager.Store(_draft.Clone()))
            {
                Frontend.ShowMessageBox("You already have 15 themes. Delete one before saving another.", MessageBoxImage.Warning);
                return;
            }

            _isPreset = false;
            _savedName = _draft.Name;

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

            _saveTimer.Stop();
            ThemeManager.Delete(entry.Theme);

            _draft = ThemeManager.Default.Clone();
            _isPreset = true;
            _savedName = null;
            RefreshAll();
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export theme",
                Filter = "BuffStrap theme (*.buffstrap)|*.buffstrap",
                FileName = NameBox.Text.Trim() + ".buffstrap"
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

                if (!ThemeManager.Store(theme))
                {
                    Frontend.ShowMessageBox("The theme was read, but you already have 15 saved. Delete one and import again.", MessageBoxImage.Warning);
                    return;
                }

                _draft = theme.Clone();
                _isPreset = false;
                _savedName = theme.Name;

                ThemeManager.Apply(_draft);
                RefreshAll();

                Frontend.ShowMessageBox($"\"{theme.Name}\" was added to your themes and applied.", MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Frontend.ShowMessageBox("That theme file could not be used.\n\n" + ex.Message, MessageBoxImage.Error);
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
    }
}

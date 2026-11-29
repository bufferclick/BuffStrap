using Bloxstrap.Models.Persistable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaFont = System.Windows.Media.FontFamily;

namespace Bloxstrap.Utility
{
    /// <summary>
    /// Applies and stores launcher themes, and moves them in and out of encrypted
    /// .buffstrap files. Local themes are plain settings; only the exported file is
    /// encrypted, with an integrity check, and it carries no code: the payload is a
    /// whitelisted JSON document plus image and font bytes.
    ///
    /// Everything a theme changes is applied through one shared brush set, and an
    /// animated background swaps the image inside a single brush instead of
    /// restyling windows, which is what used to make a GIF feel like a freeze.
    /// </summary>
    public static class ThemeManager
    {
        private const string Magic = "BUFFSTRAPTHEME1";
        private const int MaxAssetBytes = 8 * 1024 * 1024;
        private static readonly byte[] Salt = Encoding.UTF8.GetBytes("BuffStrap theme vault v1");

        private static readonly Color FallbackAccent = Color.FromRgb(0xA3, 0x4D, 0x54);

        private static DispatcherTimer? _gifTimer;
        private static ImageBrush? _backgroundBrush;
        private static int _gifFrame;
        private static string? _backgroundPath;
        private static int _backgroundToken;
        private static string? _appliedFontKey;
        private static string? _appliedIconKey;

        public static string ThemesRoot => Path.Combine(Paths.Base, "Themes");

        public static LauncherTheme? Active { get; private set; }

        /// <summary>Accent every window is painted with, defaulting to BuffStrap red.</summary>
        public static Color AccentColor { get; private set; } = FallbackAccent;

        /// <summary>The themed window backdrop, or null for the normal transparent one.</summary>
        public static Brush? WindowBackgroundBrush => _backgroundBrush;

        public static IReadOnlyList<LauncherTheme> Saved => App.Settings.Prop.Themes;

        /// <summary>
        /// The look BuffStrap ships with. It is always in the list, always first,
        /// and cannot be edited or removed: it is the way back to stock.
        /// </summary>
        public static LauncherTheme Default => Presets[0];

        public static IReadOnlyList<LauncherTheme> Presets { get; } = new[]
        {
            new LauncherTheme
            {
                Name = "Default",
                AccentColor = "#A34D54",
                BackgroundOpacity = 0.35
            }
        };

        public static bool IsPreset(string? name) =>
            name is not null && Presets.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public static LauncherTheme? Find(string? name)
        {
            var preset = Presets.FirstOrDefault(x => x.Name.Equals(name ?? Default.Name, StringComparison.OrdinalIgnoreCase));
            if (preset is not null)
                return preset;

            return name is null ? null : Saved.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        public static void ApplyByName(string? name) => Apply(Find(name) ?? Default);

        /// <summary>Applies a theme and remembers it as the active one.</summary>
        public static void Apply(LauncherTheme? theme)
        {
            bool changed = App.Settings.Prop.ActiveThemeName != theme?.Name;

            ApplySilently(theme);

            App.Settings.Prop.ActiveThemeName = theme?.Name;

            if (changed)
                App.Settings.Save();
        }

        /// <summary>
        /// Applies a theme without touching the saved settings: used while the
        /// editor is being dragged around, so every change is visible at once.
        /// </summary>
        public static void ApplySilently(LauncherTheme? theme)
        {
            try
            {
                Active = theme;

                SetAccent(ParseColour(theme?.AccentColor) ?? FallbackAccent);
                ApplyBrushes(theme);
                ApplyFontAndIcon(theme);
                ApplyBackground(theme);
            }
            catch (Exception ex)
            {
                // A theme must never be able to lock the app out of its own settings.
                App.Logger.WriteLine("ThemeManager::ApplySilently", ex.ToString());

                Active = Default;
                SetAccent(FallbackAccent);
                ApplyBrushes(Default);
                ApplyBackground(null);
            }

            RefreshWindows();
        }

        /// <summary>Shows an accent colour while the picker is open, without rebuilding anything.</summary>
        public static void PreviewAccent(Color colour)
        {
            SetAccent(colour);
            PaintAccentBrushes(Active);
        }

        /// <summary>
        /// The editor's live path: repaint the shared brushes only. Windows are not
        /// restyled and no image is decoded, which is what keeps the colour picker
        /// smooth instead of lagging behind the cursor.
        /// </summary>
        public static void PreviewBrushes(LauncherTheme? theme, Color accent)
        {
            Active = theme;
            SetAccent(accent);
            ApplyBrushes(theme);
        }

        /// <summary>Changes how strong the background is without decoding it again.</summary>
        public static void SetBackgroundOpacity(double opacity)
        {
            if (Active is not null)
                Active.BackgroundOpacity = Math.Clamp(opacity, 0, 1);

            if (_backgroundBrush is not null)
                _backgroundBrush.Opacity = Math.Clamp(opacity, 0, 1);
        }

        /// <summary>
        /// Puts the theme's gradient and panel colours into the resource keys WPF-UI
        /// reads, so buttons and panels follow the theme instead of the stock accent.
        /// Called after the accent is applied, which would otherwise overwrite them.
        /// </summary>
        public static void ApplyBrushes(LauncherTheme? theme)
        {
            try
            {
                PaintAccentBrushes(theme);
                PaintPanelBrush(theme);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ApplyBrushes", ex.Message);
            }
        }

        private static void PaintAccentBrushes(LauncherTheme? theme)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            // A theme is re-read every time, because the editor changes it live.
            Color start = ParseColour(theme?.ButtonStartColor) ?? AccentColor;
            Color end = ParseColour(theme?.ButtonEndColor) ?? AccentColor;

            Brush fill = start == end
                ? Solid(start)
                : Gradient(start, end);

            foreach (string key in new[]
            {
                "AccentButtonBackground",
                "AccentButtonBackgroundPointerOver",
                "AccentButtonBackgroundPressed"
            })
            {
                resources[key] = fill;
            }

            resources["AccentButtonBackgroundDisabled"] = Solid(Blend(start, end, 0.5), 0.45);
            resources["AccentButtonBorderBrush"] = Solid(start, 0.9);
        }

        private static void PaintPanelBrush(LauncherTheme? theme)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            if (ParseColour(theme?.PanelColor) is not Color panel)
            {
                resources.Remove("ApplicationBackgroundBrush");
                return;
            }

            resources["ApplicationBackgroundBrush"] = Solid(panel);
        }

        private static SolidColorBrush Solid(Color colour, double opacity = 1)
        {
            var brush = new SolidColorBrush(colour) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush Gradient(Color start, Color end)
        {
            var brush = new LinearGradientBrush(start, end, new Point(0, 0), new Point(1, 1));
            brush.Freeze();
            return brush;
        }

        private static Color Blend(Color a, Color b, double amount) => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * amount),
            (byte)(a.G + (b.G - a.G) * amount),
            (byte)(a.B + (b.B - a.B) * amount));

        private static Color? ParseColour(string? hex)
        {
            if (String.IsNullOrWhiteSpace(hex))
                return null;

            try
            {
                return (Color)ColorConverter.ConvertFromString(hex);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void SetAccent(Color accent)
        {
            AccentColor = accent;

            var resources = Application.Current?.Resources;
            if (resources is null) return;

            var brush = Solid(accent);

            resources["SystemAccentColor"] = accent;
            resources["SystemAccentBrush"] = brush;
            resources["SystemAccentColorPrimary"] = accent;
            resources["SystemAccentColorSecondary"] = accent;
            resources["SystemAccentColorPrimaryBrush"] = brush;
            resources["SystemAccentColorSecondaryBrush"] = brush;
        }

        /// <summary>Repaints windows that are already open, so a change shows at once.</summary>
        private static void RefreshWindows(bool restyle = true)
        {
            var windows = Application.Current?.Windows;
            if (windows is null) return;

            Brush backdrop = (Brush?)_backgroundBrush ?? Brushes.Transparent;

            foreach (Window window in windows)
            {
                window.Resources["MainWindowBackgroundBrush"] = backdrop;

                if (restyle && window is Bloxstrap.UI.Elements.Base.WpfUiWindow wpfWindow)
                    wpfWindow.ApplyTheme();

                window.InvalidateVisual();
            }
        }

        private static void ApplyFontAndIcon(LauncherTheme? theme)
        {
            string fontKey = theme?.FontPath ?? theme?.FontFamily ?? "";
            string iconKey = theme?.IconPath ?? "";

            // Rebuilding implicit window styles for every colour change is what
            // made dragging the picker feel heavy, so it only happens on a real
            // font or icon change.
            if (fontKey == _appliedFontKey && iconKey == _appliedIconKey)
                return;

            _appliedFontKey = fontKey;
            _appliedIconKey = iconKey;

            MediaFont? family = null;

            try
            {
                if (theme?.FontPath is string path && File.Exists(path))
                {
                    var directory = new Uri(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar);
                    family = Fonts.GetFontFamilies(directory, Path.GetFileName(path)).FirstOrDefault();
                }
                else if (!String.IsNullOrWhiteSpace(theme?.FontFamily))
                {
                    family = new MediaFont(theme!.FontFamily!);
                }
            }
            catch (Exception) { }

            ImageSource? icon = LoadIcon(theme);

            ApplyWindowStyle(typeof(Window), family, icon);
            ApplyWindowStyle(typeof(Wpf.Ui.Controls.UiWindow), family, icon);
        }

        private static void ApplyWindowStyle(Type windowType, MediaFont? family, ImageSource? icon)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            try
            {
                Style? basis = resources[windowType] as Style;

                var style = basis is null ? new Style(windowType) : new Style(windowType, basis);

                if (family is not null)
                    style.Setters.Add(new Setter(Window.FontFamilyProperty, family));

                if (icon is not null)
                    style.Setters.Add(new Setter(Window.IconProperty, icon));

                if (family is null && icon is null)
                {
                    if (basis is null) return;
                    style = basis;
                }

                resources[windowType] = style;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ApplyWindowStyle", ex.Message);
            }
        }

        private static ImageSource? LoadIcon(LauncherTheme? theme)
        {
            try
            {
                if (theme?.IconPath is not string path || !File.Exists(path)) return null;

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// One brush for the whole app. An animated GIF swaps the bitmap inside it,
        /// so frames never touch a window's resources.
        ///
        /// The file is decoded on a background thread and only installed when it is
        /// ready. Decoding a large GIF on the UI thread is what used to make BuffStrap
        /// look frozen at startup, with the settings unreachable.
        /// </summary>
        private static void ApplyBackground(LauncherTheme? theme)
        {
            string? requested = theme?.BackgroundImage;

            // Same picture, only the opacity moved: no decode, no new frames.
            if (requested is not null && requested == _backgroundPath && _backgroundBrush is not null)
            {
                _backgroundBrush.Opacity = Math.Clamp(theme!.BackgroundOpacity, 0, 1);
                return;
            }

            _gifTimer?.Stop();
            _gifTimer = null;
            _backgroundBrush = null;
            _backgroundPath = null;

            if (requested is not string path || !File.Exists(path))
                return;

            int token = ++_backgroundToken;
            double opacity = Math.Clamp(theme!.BackgroundOpacity, 0, 1);

            var worker = new Thread(() => DecodeBackground(path, opacity, token))
            {
                IsBackground = true,
                Name = "BuffStrap theme background"
            };

            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private static void DecodeBackground(string path, double opacity, int token)
        {
            try
            {
                var decoder = BitmapDecoder.Create(
                    new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.IgnoreImageCache,
                    BitmapCacheOption.OnLoad);

                var frames = decoder.Frames;
                if (frames.Count == 0)
                    return;

                // Very long GIFs cost more than they add; keep every other frame.
                int step = frames.Count > 240 ? 2 : 1;
                var selected = new List<BitmapSource>();

                for (int i = 0; i < frames.Count; i += step)
                {
                    var frame = Shrink(frames[i]);

                    if (!frame.IsFrozen && frame.CanFreeze)
                        frame.Freeze();

                    selected.Add(frame);
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null)
                    return;

                dispatcher.BeginInvoke(() =>
                {
                    if (token != _backgroundToken)
                        return;

                    var brush = new ImageBrush(selected[0])
                    {
                        Stretch = Stretch.UniformToFill,
                        AlignmentX = AlignmentX.Center,
                        AlignmentY = AlignmentY.Center,
                        Opacity = opacity
                    };

                    _backgroundBrush = brush;
                    _backgroundPath = path;
                    _gifFrame = 0;

                    if (selected.Count > 1)
                    {
                        _gifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
                        _gifTimer.Tick += (_, _) =>
                        {
                            _gifFrame = (_gifFrame + 1) % selected.Count;
                            brush.ImageSource = selected[_gifFrame];
                        };
                        _gifTimer.Start();
                    }

                    RefreshWindows(restyle: false);
                });
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::DecodeBackground", ex.ToString());
            }
        }

        /// <summary>Keeps a huge GIF from being decoded at full size for every frame.</summary>
        private static BitmapSource Shrink(BitmapSource frame)
        {
            const int limit = 1600;

            if (frame.PixelWidth <= limit && frame.PixelHeight <= limit)
                return frame;

            double scale = Math.Min((double)limit / frame.PixelWidth, (double)limit / frame.PixelHeight);
            var scaled = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            scaled.Freeze();
            return scaled;
        }

        /// <summary>Releases the animated background, so no frames tick while the app exits.</summary>
        public static void Shutdown()
        {
            _backgroundToken++;
            _gifTimer?.Stop();
            _gifTimer = null;
            _backgroundBrush = null;
            _backgroundPath = null;
        }

        public static void Save() => App.Settings.Save();

        /// <summary>Adds or replaces a saved theme, keeping at most 15.</summary>
        public static bool Store(LauncherTheme theme)
        {
            // The built-in presets are not stored, so they can never be overwritten.
            if (IsPreset(theme.Name))
                return false;

            var themes = App.Settings.Prop.Themes;
            int index = themes.FindIndex(x => x.Name.Equals(theme.Name, StringComparison.OrdinalIgnoreCase));

            if (index >= 0)
            {
                themes[index] = theme;
            }
            else
            {
                if (themes.Count >= 15)
                    return false;

                themes.Add(theme);
            }

            App.Settings.Save();
            return true;
        }

        /// <summary>Gives a saved theme a new name, keeping it in its place in the list.</summary>
        public static bool Rename(LauncherTheme theme, string newName)
        {
            newName = newName.Trim();

            if (newName.Length == 0 || IsPreset(newName))
                return false;

            if (theme.Name.Equals(newName, StringComparison.Ordinal))
                return true;

            if (Find(newName) is not null)
                return false;

            int index = App.Settings.Prop.Themes.FindIndex(x => x.Name.Equals(theme.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return false;

            string oldName = theme.Name;
            App.Settings.Prop.Themes[index].Name = newName;

            if (App.Settings.Prop.ActiveThemeName?.Equals(oldName, StringComparison.OrdinalIgnoreCase) == true)
                App.Settings.Prop.ActiveThemeName = newName;

            App.Settings.Save();
            return true;
        }

        public static void Delete(LauncherTheme theme)
        {
            if (IsPreset(theme.Name))
                return;

            App.Settings.Prop.Themes.RemoveAll(x => x.Name.Equals(theme.Name, StringComparison.OrdinalIgnoreCase));

            if (App.Settings.Prop.ActiveThemeName?.Equals(theme.Name, StringComparison.OrdinalIgnoreCase) == true)
            {
                App.Settings.Prop.ActiveThemeName = null;
                Apply(Default);
            }

            App.Settings.Save();
        }

        // ---------------------------------------------------------------- export

        private static byte[] DeriveKey()
        {
            using var kdf = new Rfc2898DeriveBytes(
                Encoding.UTF8.GetBytes("BuffStrap themes are shared, so this key is public."),
                Salt, 100_000, HashAlgorithmName.SHA256);
            return kdf.GetBytes(32);
        }

        /// <summary>Writes an encrypted, tamper-evident .buffstrap file.</summary>
        public static void Export(LauncherTheme theme, string destination)
        {
            var portable = theme.Clone();
            portable.BackgroundData = ReadBase64(theme.BackgroundImage);
            portable.IconData = ReadBase64(theme.IconPath);
            portable.FontData = ReadBase64(theme.FontPath);

            byte[] json = JsonSerializer.SerializeToUtf8Bytes(portable);

            using var aes = Aes.Create();
            aes.Key = DeriveKey();
            aes.GenerateIV();

            byte[] cipher;
            using (var encryptor = aes.CreateEncryptor())
                cipher = encryptor.TransformFinalBlock(json, 0, json.Length);

            byte[] mac;
            using (var hmac = new HMACSHA256(aes.Key))
                mac = hmac.ComputeHash(Combine(aes.IV, cipher));

            using var file = File.Create(destination);
            file.Write(Encoding.ASCII.GetBytes(Magic));
            file.Write(aes.IV);
            file.Write(mac);
            file.Write(cipher);
        }

        /// <summary>Decrypts a shared theme, rejecting anything that fails the check.</summary>
        public static LauncherTheme Import(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            int header = Magic.Length;

            if (data.Length < header + 16 + 32 + 16 || Encoding.ASCII.GetString(data, 0, header) != Magic)
                throw new InvalidDataException("That is not a BuffStrap theme file.");

            byte[] iv = data[header..(header + 16)];
            byte[] mac = data[(header + 16)..(header + 48)];
            byte[] cipher = data[(header + 48)..];

            byte[] key = DeriveKey();

            using (var hmac = new HMACSHA256(key))
            {
                if (!CryptographicOperations.FixedTimeEquals(hmac.ComputeHash(Combine(iv, cipher)), mac))
                    throw new InvalidDataException("The theme file is damaged or has been modified.");
            }

            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;

            byte[] json;
            using (var decryptor = aes.CreateDecryptor())
                json = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);

            var theme = JsonSerializer.Deserialize<LauncherTheme>(json)
                ?? throw new InvalidDataException("The theme file is empty.");

            if (String.IsNullOrWhiteSpace(theme.Name))
                theme.Name = "Imported theme";

            if (theme.Name.Length > 60) theme.Name = theme.Name[..60];
            if (IsPreset(theme.Name)) theme.Name += " (imported)";

            theme.BackgroundOpacity = Math.Clamp(theme.BackgroundOpacity, 0, 1);

            string directory = Path.Combine(ThemesRoot, SafeName(theme.Name));
            Directory.CreateDirectory(directory);

            theme.BackgroundImage = WriteAsset(directory, "background", theme.BackgroundData);
            theme.IconPath = WriteAsset(directory, "icon", theme.IconData);
            theme.FontPath = WriteAsset(directory, "font", theme.FontData);
            theme.BackgroundData = theme.IconData = theme.FontData = null;

            return theme;
        }

        private static string? WriteAsset(string directory, string prefix, string? base64)
        {
            if (String.IsNullOrWhiteSpace(base64)) return null;

            byte[] bytes;
            try { bytes = Convert.FromBase64String(base64); }
            catch (FormatException) { return null; }

            if (bytes.Length == 0 || bytes.Length > MaxAssetBytes) return null;

            string extension = prefix switch
            {
                "font" => bytes.Length > 4 && bytes[0] == 0x4F && bytes[1] == 0x54 ? ".otf" : ".ttf",
                "icon" => ".png",
                _ => GuessImageExtension(bytes)
            };

            string path = Path.Combine(directory, prefix + extension);
            File.WriteAllBytes(path, bytes);
            return File.Exists(path) ? path : null;
        }

        private static string GuessImageExtension(byte[] bytes)
        {
            if (bytes.Length > 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return ".gif";
            if (bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8) return ".jpg";
            return ".png";
        }

        private static string SafeName(string name)
        {
            var cleaned = new string(name.Select(c => Char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '-').ToArray()).Trim();
            return String.IsNullOrWhiteSpace(cleaned) ? "theme" : cleaned;
        }

        private static string? ReadBase64(string? path)
        {
            try
            {
                if (path is null || !File.Exists(path)) return null;
                var info = new FileInfo(path);
                if (info.Length == 0 || info.Length > MaxAssetBytes) return null;
                return Convert.ToBase64String(File.ReadAllBytes(path));
            }
            catch (Exception) { return null; }
        }

        private static byte[] Combine(byte[] first, byte[] second)
        {
            var result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }
}

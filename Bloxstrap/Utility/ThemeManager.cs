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
    /// </summary>
    public static class ThemeManager
    {
        private const string Magic = "BUFFSTRAPTHEME1";
        private const int MaxAssetBytes = 8 * 1024 * 1024;
        private static readonly byte[] Salt = Encoding.UTF8.GetBytes("BuffStrap theme vault v1");

        private static DispatcherTimer? _gifTimer;
        private static int _gifFrame;

        public static string ThemesRoot => Path.Combine(Paths.Base, "Themes");

        public static LauncherTheme? Active { get; private set; }

        /// <summary>Accent every window is painted with, defaulting to BuffStrap red.</summary>
        public static Color AccentColor { get; private set; } = Color.FromRgb(0xA3, 0x4D, 0x54);

        /// <summary>The themed window backdrop, or null for the normal transparent one.</summary>
        public static Brush? WindowBackgroundBrush { get; private set; }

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

        /// <summary>Applies a theme to the running app; null restores the default look.</summary>
        public static void Apply(LauncherTheme? theme)
        {
            if (IsPreset(theme?.Name))
                theme = Presets.First(x => x.Name.Equals(theme!.Name, StringComparison.OrdinalIgnoreCase));

            bool changed = App.Settings.Prop.ActiveThemeName != theme?.Name;
            Active = theme;
            App.Settings.Prop.ActiveThemeName = theme?.Name;
            ApplyAccent(theme);
            ApplyFont(theme);
            ApplyBackground(theme);
            RefreshWindows();

            if (changed)
                App.Settings.Save();
        }

        private static void RefreshBackground()
        {
            var windows = Application.Current?.Windows;
            if (windows is null) return;

            foreach (Window window in windows)
                window.Resources["MainWindowBackgroundBrush"] = WindowBackgroundBrush
                    ?? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        }

        /// <summary>Repaints windows that are already open, so a change shows at once.</summary>
        private static void RefreshWindows()
        {
            var windows = Application.Current?.Windows;
            if (windows is null) return;

            foreach (Window window in windows)
            {
                window.Resources["MainWindowBackgroundBrush"] = WindowBackgroundBrush
                    ?? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

                if (window is Bloxstrap.UI.Elements.Base.WpfUiWindow wpfWindow)
                    wpfWindow.ApplyTheme();

                window.InvalidateVisual();
            }
        }

        private static void ApplyAccent(LauncherTheme? theme)
        {
            Color accent = Color.FromRgb(0xA3, 0x4D, 0x54);
            try
            {
                if (theme?.AccentColor is string hex)
                    accent = (Color)ColorConverter.ConvertFromString(hex);
            }
            catch (Exception) { }

            SetAccent(accent);
        }

        /// <summary>Shows a colour while the picker is open, without saving anything.</summary>
        public static void PreviewAccent(Color colour)
        {
            SetAccent(colour);
            RefreshWindows();
        }

        private static void SetAccent(Color accent)
        {
            AccentColor = accent;

            var brush = new SolidColorBrush(accent);
            brush.Freeze();

            var resources = Application.Current?.Resources;
            if (resources is null) return;

            resources["SystemAccentColor"] = accent;
            resources["SystemAccentBrush"] = brush;
            resources["SystemAccentColorPrimary"] = accent;
            resources["SystemAccentColorSecondary"] = accent;
            resources["SystemAccentColorPrimaryBrush"] = brush;
            resources["SystemAccentColorSecondaryBrush"] = brush;
        }

        private static void ApplyFont(LauncherTheme? theme)
        {
            MediaFont? family = null;

            try
            {
                if (theme?.FontPath is string path && File.Exists(path))
                {
                    var directory = new Uri(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar);
                    family = Fonts.GetFontFamilies(directory, Path.GetFileName(path)).FirstOrDefault();
                }
                else if (!String.IsNullOrWhiteSpace(theme?.FontFamily))
                    family = new MediaFont(theme!.FontFamily!);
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

        private static void ApplyBackground(LauncherTheme? theme)
        {
            _gifTimer?.Stop();
            _gifTimer = null;

            if (theme?.BackgroundImage is not string path || !File.Exists(path))
            {
                WindowBackgroundBrush = null;
                return;
            }

            try
            {
                var decoder = BitmapDecoder.Create(new Uri(path, UriKind.Absolute), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);

                if (decoder.Frames.Count <= 1)
                {
                    SetBackgroundBrush(decoder.Frames[0], theme.BackgroundOpacity);
                    return;
                }

                // An animated GIF: cycle its frames through the same brush.
                _gifFrame = 0;
                SetBackgroundBrush(decoder.Frames[0], theme.BackgroundOpacity);

                _gifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                _gifTimer.Tick += (_, _) =>
                {
                    _gifFrame = (_gifFrame + 1) % decoder.Frames.Count;
                    SetBackgroundBrush(decoder.Frames[_gifFrame], theme.BackgroundOpacity);
                    RefreshBackground();
                };
                _gifTimer.Start();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ApplyBackground", ex.Message);
            }
        }

        private static void SetBackgroundBrush(BitmapSource frame, double opacity)
        {
            var brush = new ImageBrush(frame)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center,
                Opacity = Math.Clamp(opacity, 0, 1)
            };
            brush.Freeze();

            WindowBackgroundBrush = brush;
        }

        public static void Save()
        {
            App.Settings.Save();
        }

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

        public static void Delete(LauncherTheme theme)
        {
            if (IsPreset(theme.Name))
                return;

            App.Settings.Prop.Themes.RemoveAll(x => x.Name.Equals(theme.Name, StringComparison.OrdinalIgnoreCase));

            if (App.Settings.Prop.ActiveThemeName?.Equals(theme.Name, StringComparison.OrdinalIgnoreCase) == true)
            {
                App.Settings.Prop.ActiveThemeName = null;
                Apply(null);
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

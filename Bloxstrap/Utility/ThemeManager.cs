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
        ///
        /// The accent comes from the theme itself, never from whichever swatch is
        /// being dragged: editing the button gradient must not quietly rewrite the
        /// accent as well.
        /// </summary>
        public static void PreviewBrushes(LauncherTheme? theme)
        {
            Active = theme;
            SetAccent(ParseColour(theme?.AccentColor) ?? FallbackAccent);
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

        /// <summary>
        /// The accent drives the selection colour; the gradient is what fills every
        /// button. Both go into the brush keys WPF-UI's own styles read, so a theme
        /// changes the launcher instead of only the editor's preview.
        /// </summary>
        private static void PaintAccentBrushes(LauncherTheme? theme)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            Color start = ParseColour(theme?.ButtonStartColor) ?? AccentColor;
            Color end = ParseColour(theme?.ButtonEndColor) ?? AccentColor;

            Brush fill = ParseColour(theme?.ButtonStartColor) is not null
                ? Gradient(start, end)
                : Solid(AccentColor);

            foreach (string key in new[]
            {
                "ButtonBackground",
                "ButtonBackgroundPointerOver",
                "ButtonBackgroundPressed",
                "AccentButtonBackground",
                "AccentButtonBackgroundPointerOver",
                "AccentButtonBackgroundPressed"
            })
            {
                resources[key] = fill;
            }

            Brush disabled = Solid(Blend(start, end, 0.5), 0.45);
            resources["ButtonBackgroundDisabled"] = disabled;
            resources["AccentButtonBackgroundDisabled"] = disabled;
            resources["AccentButtonBorderBrush"] = Solid(start, 0.9);

            // Button text has to stay readable on whatever colour is picked.
            resources["TextOnAccentFillColorPrimaryBrush"] = Solid(Contrast(start, end));
        }

        /// <summary>Black or white, whichever reads better on the button fill.</summary>
        private static Color Contrast(Color start, Color end)
        {
            double luminance = (0.2126 * (start.R + end.R) + 0.7152 * (start.G + end.G) + 0.0722 * (start.B + end.B)) / 510.0;
            return luminance > 0.6 ? Color.FromRgb(0x11, 0x11, 0x11) : Colors.White;
        }

        private static void PaintPanelBrush(LauncherTheme? theme)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            if (ParseColour(theme?.PanelColor) is not Color panel)
            {
                resources.Remove("ApplicationBackgroundBrush");
                resources.Remove("SolidBackgroundFillColorBaseBrush");
                resources.Remove("SolidBackgroundFillColorSecondaryBrush");
                return;
            }

            resources["ApplicationBackgroundBrush"] = Solid(panel);
            resources["SolidBackgroundFillColorBaseBrush"] = Solid(panel);
            resources["SolidBackgroundFillColorSecondaryBrush"] = Solid(Lighten(panel, 0.06));
        }

        private static Color Lighten(Color colour, double amount) => Color.FromRgb(
            (byte)Math.Min(255, colour.R + 255 * amount),
            (byte)Math.Min(255, colour.G + 255 * amount),
            (byte)Math.Min(255, colour.B + 255 * amount));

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

                // WPF-UI's text styles read these keys, so a theme font reaches
                // labels, buttons and dialogs rather than only the window itself.
                if (family is not null)
                {
                    resources["ContentControlThemeFontFamily"] = family;
                    resources["ControlContentThemeFontFamily"] = family;
                    Application.Current.Windows.Cast<Window>().ToList()
                        .ForEach(w => w.FontFamily = family);
                }
                else
                {
                    resources.Remove("ContentControlThemeFontFamily");
                    resources.Remove("ControlContentThemeFontFamily");
                }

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

            // Any request cancels one that is still decoding, including clearing the
            // background: a picture from the previous theme must never reappear.
            int token = ++_backgroundToken;

            _gifTimer?.Stop();
            _gifTimer = null;
            _backgroundBrush = null;
            _backgroundPath = null;

            if (requested is not string path || !File.Exists(path))
                return;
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
                // GIFs need the GIF decoder to guarantee every frame is decoded.
                // The generic decoder is fine for still images, but an explicit
                // GifBitmapDecoder is the reliable path for animated backgrounds.
                BitmapDecoder decoder;

                if (path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                {
                    using var stream = File.OpenRead(path);
                    decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                }
                else
                {
                    decoder = BitmapDecoder.Create(
                        new Uri(path, UriKind.Absolute),
                        BitmapCreateOptions.IgnoreImageCache,
                        BitmapCacheOption.OnLoad);
                }

                var frames = decoder.Frames;
                if (frames.Count == 0)
                    return;

                // A GIF's own timing is part of the animation; playing it at a fixed
                // rate is what made a real GIF look mangled.
                List<int> delays = ReadGifDelays(path);
                var durations = new List<int>(frames.Count);

                for (int i = 0; i < frames.Count; i++)
                    durations.Add(i < delays.Count ? delays[i] : 100);

                // Only whole frames are kept, and a dropped frame's time is added to
                // the one that stays, so long GIFs keep their speed and act.
                int budget = FrameBudget(frames[0]);
                int stride = Math.Max(1, (int)Math.Ceiling(frames.Count / (double)budget));

                var pictures = new List<BitmapSource>();
                var timings = new List<int>();
                int pending = 0;

                // A layered, transparent window has to recompose itself on every
                // frame, so short GIF frames are merged into ~12 per second. The
                // picture still plays at the speed the file asks for.
                const int MinFrame = 80;

                for (int i = 0; i < frames.Count; i++)
                {
                    pending += durations[i];

                    bool last = i == frames.Count - 1;
                    bool first = i == 0;

                    // Frame 0 is always kept: skipping it when its delay is short
                    // made the first shown picture a later frame, and for very
                    // short GIFs could leave nothing to show at all.
                    if (!first && !last && !(i % stride == 0 && pending >= MinFrame))
                        continue;

                    pictures.Add(FreezeFrame(frames[i]));
                    timings.Add(Math.Clamp(pending, 30, 4000));
                    pending = 0;
                }

                if (pictures.Count == 0)
                    return;

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null)
                    return;

                dispatcher.BeginInvoke(() =>
                {
                    if (token != _backgroundToken)
                        return;

                    if (pictures.Count == 0)
                        return;

                    ImageBrush brush;

                    try
                    {
                        brush = new ImageBrush(pictures[0])
                        {
                            Stretch = Stretch.UniformToFill,
                            AlignmentX = AlignmentX.Center,
                            AlignmentY = AlignmentY.Center,
                            Opacity = opacity
                        };
                    }
                    catch (Exception ex)
                    {
                        // A frame that could not be frozen cannot be shown on the
                        // UI thread. Leave the background transparent instead of
                        // crashing the whole app from a Dispatcher callback.
                        App.Logger.WriteLine("ThemeManager::DecodeBackground", ex.ToString());
                        return;
                    }

                    _backgroundBrush = brush;
                    _backgroundPath = path;
                    _gifFrame = 0;

                    if (pictures.Count > 1)
                    {
                        _gifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(timings[0]) };

                        _gifTimer.Tick += (_, _) =>
                        {
                            // Nothing is repainted while BuffStrap is in the background
                            // or minimised, so a GIF never costs anything it cannot show.
                            if (Application.Current?.Windows.Cast<Window>().Any(w => w.IsActive) != true)
                                return;

                            _gifFrame = (_gifFrame + 1) % pictures.Count;
                            brush.ImageSource = pictures[_gifFrame];

                            // Changing a brush's ImageSource does not always
                            // invalidate DynamicResource consumers, so force the
                            // repaint explicitly. Without this the first frame
                            // shows but the animation never appears to move.
                            foreach (Window window in Application.Current.Windows)
                                window.InvalidateVisual();

                            // Each frame keeps its own delay in the file.
                            _gifTimer!.Interval = TimeSpan.FromMilliseconds(timings[_gifFrame]);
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

        /// <summary>
        /// Frames are decoded on a background thread but shown on the UI thread,
        /// so every frame must be frozen first. A frame that cannot be frozen
        /// is copied through a PNG round-trip to get a freezable bitmap.
        /// </summary>
        private static BitmapSource FreezeFrame(BitmapFrame frame)
        {
            if (frame.IsFrozen)
                return frame;

            if (frame.CanFreeze)
            {
                frame.Freeze();
                return frame;
            }

            try
            {
                using var stream = new MemoryStream();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(frame);
                encoder.Save(stream);
                stream.Position = 0;

                var copy = new BitmapImage();
                copy.BeginInit();
                copy.CacheOption = BitmapCacheOption.OnLoad;
                copy.StreamSource = stream;
                copy.EndInit();
                copy.Freeze();
                return copy;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::FreezeFrame", ex.Message);
                return frame;
            }
        }

        /// <summary>
        /// Reads the delay of every GIF frame straight from the file, in
        /// milliseconds. Anything that is not a GIF gets one frame's worth.
        /// </summary>
        private static List<int> ReadGifDelays(string path)
        {
            var delays = new List<int>();

            try
            {
                byte[] data = File.ReadAllBytes(path);

                if (data.Length < 13 || Encoding.ASCII.GetString(data, 0, 3) != "GIF")
                    return delays;

                int p = 6;
                int screen = data[p + 4];
                p += 7;

                if ((screen & 0x80) != 0)
                    p += 3 * (1 << ((screen & 0x07) + 1));

                int last = 0;

                while (p < data.Length)
                {
                    byte block = data[p++];

                    if (block == 0x21)
                    {
                        if (p >= data.Length) break;

                        byte label = data[p++];

                        if (label == 0xF9 && p + 4 < data.Length && data[p] == 4)
                        {
                            int delay = data[p + 2] | (data[p + 3] << 8);
                            // 0 and 1 hundredths are shown as 100ms by every browser.
                            last = delay <= 1 ? 100 : delay * 10;
                        }

                        while (p < data.Length && data[p] != 0)
                            p += 1 + data[p];

                        p++;
                    }
                    else if (block == 0x2C)
                    {
                        if (p + 9 > data.Length) break;

                        int image = data[p + 8];
                        p += 9;

                        if ((image & 0x80) != 0)
                            p += 3 * (1 << ((image & 0x07) + 1));

                        p++; // LZW minimum code size

                        while (p < data.Length && data[p] != 0)
                            p += 1 + data[p];

                        p++;
                        delays.Add(last == 0 ? 100 : last);
                        last = 0;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ReadGifDelays", ex.Message);
            }

            return delays;
        }

        /// <summary>
        /// How many frames fit in a sensible amount of memory for one picture,
        /// based on the size of a single frame.
        /// </summary>
        private static int FrameBudget(BitmapSource frame)
        {
            long perFrame = Math.Max(1L, (long)frame.PixelWidth * frame.PixelHeight * 4);
            long budget = 384L * 1024 * 1024;

            return (int)Math.Clamp(budget / perFrame, 30, 600);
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

using Bloxstrap.Models.Persistable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.Wave;
using MediaFont = System.Windows.Media.FontFamily;

namespace Bloxstrap.Utility
{
    /// <summary>
    /// Applies and stores launcher themes, and moves them in and out of encrypted
    /// .buffstrap files. Local themes are plain settings; only the exported file is
    /// encrypted, with an integrity check, and it carries no code: the payload is a
    /// whitelisted JSON document plus image and font bytes.
    ///
    /// Colors and gradients use shared brushes; artwork is layered as a non-hit-testable
    /// Image control below each window's content. GIFs use XamlAnimatedGif so the
    /// platform animation/compositing path handles palettes and partial-frame disposal.
    /// </summary>
    public static class ThemeManager
    {
        private const string Magic = "BUFFSTRAPTHEME1";
        public const int MaxAssetBytes = 20 * 1024 * 1024;
        private static readonly byte[] Salt = Encoding.UTF8.GetBytes("BuffStrap theme vault v1");

        private static readonly Color FallbackAccent = Color.FromRgb(0xA3, 0x4D, 0x54);
        private static string? _windowStyleKey;

        private static Brush? _backgroundBrush;
        private static BitmapSource? _backgroundSource;
        private static string? _backgroundPath;
        private static int _backgroundToken;
        private static string? _appliedFontKey;
        private static string? _appliedIconKey;
        private static IWavePlayer? _themeSongOutput;
        private static AudioFileReader? _themeSongReader;
        private static LoopingAudioReader? _themeSongLoopReader;
        private static string? _themeSongPath;
        private static DispatcherTimer? _themeSongFadeTimer;
        private static DispatcherTimer? _themeSongLoopTimer;
        private static double _themeSongTargetVolume;
        private static bool _themeSongFadingOut;

        public static bool IsThemeSongPlaying => _themeSongOutput is not null && _themeSongPath is not null;

        public static void SetThemeSongVolume(int volume)
        {
            _themeSongTargetVolume = Math.Clamp(volume, 0, 100) / 100.0;
            if (_themeSongReader is not null && _themeSongFadeTimer?.IsEnabled != true)
                _themeSongReader.Volume = (float)_themeSongTargetVolume;
        }

        /// <summary>Manual playlist playback takes priority over a theme soundtrack.</summary>
        public static void StopThemeSong()
        {
            _themeSongFadeTimer?.Stop();
            _themeSongLoopTimer?.Stop();
            _themeSongFadeTimer = null;
            _themeSongLoopTimer = null;
            try { _themeSongOutput?.Stop(); } catch (Exception) { }
            _themeSongOutput?.Dispose();
            _themeSongReader?.Dispose();
            _themeSongOutput = null;
            _themeSongReader = null;
            _themeSongLoopReader = null;
            _themeSongPath = null;
            _themeSongFadingOut = false;
        }

        private static void FadeThemeSong(double target, TimeSpan duration, Action? completed = null)
        {
            var reader = _themeSongReader;
            if (reader is null) return;

            _themeSongFadeTimer?.Stop();
            double initial = reader.Volume;
            DateTime started = DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += (_, _) =>
            {
                if (!ReferenceEquals(_themeSongReader, reader))
                {
                    timer.Stop();
                    return;
                }

                double progress = Math.Clamp((DateTime.UtcNow - started).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
                reader.Volume = (float)(initial + (target - initial) * progress);
                if (progress < 1) return;

                timer.Stop();
                if (ReferenceEquals(_themeSongFadeTimer, timer)) _themeSongFadeTimer = null;
                completed?.Invoke();
            };
            _themeSongFadeTimer = timer;
            timer.Start();
        }

        private static void ApplyThemeSong(LauncherTheme? theme)
        {
            string? path = theme?.ThemeSongPath;
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                StopThemeSong();
                return;
            }

            if (String.Equals(path, _themeSongPath, StringComparison.OrdinalIgnoreCase)
                && _themeSongOutput is not null)
                return;

            StopThemeSong();
            if (MusicPlayer.State != MusicState.Stopped)
                MusicPlayer.Stop();

            try
            {
                var reader = new AudioFileReader(path) { Volume = 0 };
                var loopReader = new LoopingAudioReader(reader);
                var output = new WaveOutEvent();
                output.Init(loopReader);
                _themeSongReader = reader;
                _themeSongLoopReader = loopReader;
                _themeSongOutput = output;
                _themeSongPath = path;
                _themeSongTargetVolume = Math.Clamp(App.Settings.Prop.MusicVolume / 100.0, 0, 1);
                output.Play();
                FadeThemeSong(_themeSongTargetVolume, TimeSpan.FromSeconds(2));

                _themeSongLoopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _themeSongLoopTimer.Tick += (_, _) =>
                {
                    if (!ReferenceEquals(_themeSongReader, reader) || _themeSongFadingOut
                        || reader.TotalTime <= TimeSpan.FromSeconds(4))
                        return;

                    if (reader.CurrentTime < reader.TotalTime - TimeSpan.FromSeconds(2))
                        return;

                    _themeSongFadingOut = true;
                    FadeThemeSong(0, TimeSpan.FromSeconds(2), () =>
                    {
                        if (!ReferenceEquals(_themeSongReader, reader)) return;
                        reader.CurrentTime = TimeSpan.Zero;
                        FadeThemeSong(_themeSongTargetVolume, TimeSpan.FromSeconds(2), () => _themeSongFadingOut = false);
                    });
                };
                _themeSongLoopTimer.Start();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ThemeSong", ex.ToString());
                StopThemeSong();
            }
        }

        public static string ThemesRoot => Path.Combine(Paths.Base, "Themes");

        public static LauncherTheme? Active { get; private set; }

        /// <summary>Accent every window is painted with, defaulting to BuffStrap red.</summary>
        public static Color AccentColor { get; private set; } = FallbackAccent;

        /// <summary>
        /// The backdrop behind every window. This is never transparent: a
        /// transparent root lets clicks fall through an AllowsTransparency
        /// window onto whatever is behind it, which looked exactly like the
        /// window closing when a random spot was clicked after switching back
        /// to the Default theme. Stock means an opaque, theme-aware solid.
        /// </summary>
        public static Brush WindowBackgroundBrush => _backgroundBrush ?? DefaultBackdropBrush;

        public static Brush DefaultBackdropBrush => Solid(
            App.Settings.Prop.Theme.GetFinal() == Enums.Theme.Light
                ? Color.FromRgb(0xF3, 0xF3, 0xF3)
                : Color.FromRgb(0x20, 0x20, 0x20));

        public static string? BackgroundImagePath => _backgroundPath;
        public static BitmapSource? BackgroundImageSource => _backgroundSource;

        private static string? _backgroundAnimationPath;

        /// <summary>True when the current background is a GIF small enough to
        /// animate. Oversized GIFs are shown as their first frame instead;
        /// animating them decodes every frame and can cost gigabytes.</summary>
        public static bool BackgroundAnimationAllowed =>
            _backgroundPath is not null
            && String.Equals(_backgroundPath, _backgroundAnimationPath, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Animation budget for a background GIF: all frames are extracted
        /// and played in order via XamlAnimatedGif, which composites partial
        /// frames correctly. The budget is only a safety cap against
        /// multi-gigabyte decodes (frames × logical size × 4); it never
        /// skips or merges frames. The frame count is read from the file's
        /// headers; pixels are never decoded just to make this decision.
        /// </summary>
        private static bool IsGifWithinAnimationBudget(string path)
        {
            const int MaxFrames = 2000;
            const long MaxDecodedBytes = 1024L * 1024 * 1024;

            try
            {
                Size size = GetImageLogicalSize(path);
                if (size.Width <= 0 || size.Height <= 0)
                    return false;

                var decoder = BitmapDecoder.Create(
                    new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.DelayCreation,
                    BitmapCacheOption.None);

                int frames = decoder.Frames.Count;
                long decodedBytes = (long)frames * (long)size.Width * (long)size.Height * 4;

                if (frames <= MaxFrames && decodedBytes <= MaxDecodedBytes)
                    return true;

                App.Logger.WriteLine("ThemeManager::IsGifWithinAnimationBudget",
                    $"{Path.GetFileName(path)}: {frames} frames at {(int)size.Width}x{(int)size.Height} " +
                    $"would need ~{decodedBytes / (1024 * 1024)} MB decoded; showing the first frame instead.");
                return false;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::IsGifWithinAnimationBudget", ex.Message);
                return false;
            }
        }
        public static double BackgroundOpacity => Math.Clamp(Active?.BackgroundOpacity ?? 0.35, 0, 1);
        public static Enums.BackgroundFit BackgroundFitMode =>
            String.Equals(Active?.BackgroundFit, "Fit", StringComparison.OrdinalIgnoreCase)
                ? Enums.BackgroundFit.Fit
                : Enums.BackgroundFit.Cover;
        public static double BackgroundZoom => Math.Clamp(Active?.BackgroundZoom ?? 1, 0.05, 8);
        public static double BackgroundFocusX => Math.Clamp(Active?.BackgroundFocusX ?? 0.5, 0, 1);
        public static double BackgroundFocusY => Math.Clamp(Active?.BackgroundFocusY ?? 0.5, 0, 1);

        /// <summary>
        /// A file's real image size. For GIFs this reads the logical screen
        /// size from the file header: optimized GIFs store partial frames, so
        /// trusting the first frame's size crops off part of the picture.
        /// </summary>
        private static string? _logicalSizeKey;
        private static Size _logicalSize;

        public static Size GetImageLogicalSize(string path)
        {
            // Keyed by path plus file stamp, so replacing the file at the same
            // path is picked up while repeat calls stay free.
            string key = path;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                    key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            }
            catch (Exception) { }

            if (String.Equals(key, _logicalSizeKey, StringComparison.Ordinal))
                return _logicalSize;

            Size size = ReadImageLogicalSize(path);
            _logicalSizeKey = key;
            _logicalSize = size;
            return size;
        }

        private static Size ReadImageLogicalSize(string path)
        {
            try
            {
                if (String.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase))
                {
                    using var stream = File.OpenRead(path);
                    Span<byte> header = stackalloc byte[13];
                    if (stream.Read(header) == header.Length
                        && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F')
                    {
                        int width = header[6] | (header[7] << 8);
                        int height = header[8] | (header[9] << 8);
                        if (width > 0 && height > 0)
                            return new Size(width, height);
                    }
                }

                var decoder = BitmapDecoder.Create(
                    new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.DelayCreation,
                    BitmapCacheOption.None);
                if (decoder.Frames.Count > 0)
                    return new Size(decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::GetImageLogicalSize", ex.Message);
            }

            return new Size(0, 0);
        }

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

            ApplyThemeSong(theme);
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
        public static void PreviewAccent(Color colour) => SetAccent(colour);

        /// <summary>
        /// The editor's live path: repaint the shared brushes only. Windows are not
        /// restyled and no image is decoded, which is what keeps the colour picker
        /// smooth instead of lagging behind the cursor.
        ///
        /// The accent is read from the theme itself, independently of whichever
        /// colour swatch is currently being previewed.
        /// </summary>
        public static void PreviewBrushes(LauncherTheme? theme)
        {
            Active = theme;
            SetAccent(ParseColour(theme?.AccentColor) ?? FallbackAccent);
            ApplyBrushes(theme);

            // Keep the background preview responsive while a gradient stop is
            // adjusted. An image, when selected, always takes precedence.
            if (string.IsNullOrWhiteSpace(theme?.BackgroundImage))
                ApplyBackgroundGradient(theme);
        }

        /// <summary>Reapplies image focal-point positioning without reloading image data.</summary>
        public static void RefreshBackgroundPosition(LauncherTheme? theme)
        {
            Active = theme;
            RefreshWindows(restyle: false);
        }

        /// <summary>Changes how strong the background is without decoding it again.</summary>
        public static void SetBackgroundOpacity(LauncherTheme? theme, double opacity)
        {
            double value = Math.Clamp(opacity, 0, 1);
            Active = theme;
            if (theme is not null)
                theme.BackgroundOpacity = value;

            if (!String.IsNullOrWhiteSpace(theme?.BackgroundImage) && _backgroundPath is not null)
            {
                RefreshWindows(restyle: false);
                return;
            }

            // Gradient brushes are frozen for safe sharing between windows. Rebuild
            // rather than mutating a frozen DrawingBrush (which used to crash here).
            ApplyBackgroundGradient(theme);
        }

        /// <summary>Applies custom panel colours to the shared WPF resources.</summary>
        public static void ApplyBrushes(LauncherTheme? theme)
        {
            try
            {
                PaintPanelBrush(theme);
                PaintTextBrush(theme);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ApplyBrushes", ex.Message);
            }
        }

        /// <summary>
        /// Panels are frosted "liquid glass": the flat panel colour at the
        /// theme's panel opacity. At full opacity it is the familiar solid
        /// panel; lowering the opacity lets the window's background (image,
        /// gradient or Mica) show through the cards.
        /// </summary>
        private static void PaintPanelBrush(LauncherTheme? theme)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            bool light = App.Settings.Prop.Theme.GetFinal() == Enums.Theme.Light;
            Color panel = ParseColour(theme?.PanelColor)
                ?? (light ? Color.FromRgb(0xF9, 0xF9, 0xF9) : Color.FromRgb(0x20, 0x20, 0x20));
            double opacity = Math.Clamp(theme?.PanelOpacity ?? 1, 0, 1);

            resources["ApplicationBackgroundBrush"] = GlassBrush(panel, opacity);
            resources["SolidBackgroundFillColorBaseBrush"] = GlassBrush(panel, opacity);
            resources["SolidBackgroundFillColorSecondaryBrush"] = GlassBrush(Lighten(panel, 0.06), opacity);
        }

        /// <summary>
        /// One flat translucent colour. The old build layered a lightened /
        /// plain / darkened diagonal ramp over every panel, which read as
        /// stripes across the glass; the frosted look comes from the
        /// transparency itself, not from a sheen drawn on top of it.
        /// </summary>
        private static Brush GlassBrush(Color colour, double opacity)
        {
            byte alpha = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);

            var brush = new SolidColorBrush(Color.FromArgb(alpha, colour.R, colour.G, colour.B));
            brush.Freeze();
            return brush;
        }

        /// <summary>Custom text colour, with secondary/tertiary shades derived
        /// from it as translucent versions, like the stock text brushes.</summary>
        private static void PaintTextBrush(LauncherTheme? theme)
        {
            var resources = Application.Current?.Resources;
            if (resources is null) return;

            if (ParseColour(theme?.TextColor) is not Color text)
            {
                resources.Remove("TextFillColorPrimaryBrush");
                resources.Remove("TextFillColorSecondaryBrush");
                resources.Remove("TextFillColorTertiaryBrush");
                return;
            }

            resources["TextFillColorPrimaryBrush"] = Solid(text);
            resources["TextFillColorSecondaryBrush"] = Solid(text, 0.75);
            resources["TextFillColorTertiaryBrush"] = Solid(text, 0.55);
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

        /// <summary>
        /// Exactly two colours: the first at one end of the window, the
        /// second at the other, one straight ramp between them along the
        /// chosen angle. (An earlier build mirrored the ramp about the
        /// centre — first colour in the middle, second at both edges —
        /// which read as three colours; the owner asked for two.)
        /// Interpolation stays in linear light so the middle of the ramp
        /// does not dip darker than either end. Angle is measured clockwise
        /// from "to the right": 90 points down, 180 points left, 0/360
        /// points right.
        /// </summary>
        private static LinearGradientBrush Gradient(Color start, Color end, double angle, double opacity = 1)
        {
            double radians = Math.Clamp(angle, 0, 360) * Math.PI / 180.0;
            double dx = Math.Cos(radians) * 0.5;
            double dy = Math.Sin(radians) * 0.5;

            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5 - dx, 0.5 - dy),
                EndPoint = new Point(0.5 + dx, 0.5 + dy),
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                ColorInterpolationMode = ColorInterpolationMode.SRgbLinearInterpolation
            };

            brush.GradientStops.Add(new GradientStop(start, 0));
            brush.GradientStops.Add(new GradientStop(end, 1));

            brush.Opacity = Math.Clamp(opacity, 0, 1);
            brush.Freeze();
            return brush;
        }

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
        private static string StyleKey(LauncherTheme? theme) => String.Join("|",
            App.Settings.Prop.Theme.GetFinal(),
            theme?.AccentColor ?? "",
            theme?.PanelColor ?? "",
            (theme?.PanelOpacity ?? 1).ToString("0.###", CultureInfo.InvariantCulture),
            theme?.TextColor ?? "",
            theme?.FontPath ?? "",
            theme?.FontFamily ?? "",
            theme?.IconPath ?? "");

        /// <summary>
        /// Repaints windows that are already open, so a change shows at once.
        ///
        /// A full restyle replaces the merged theme dictionaries, which makes
        /// every open window flash (the "theme selection blinking"). Restyling
        /// now only happens when something that needs it — accent, panel, font,
        /// icon or light/dark — actually changed since the last refresh;
        /// background-only changes just move the background layer.
        /// </summary>
        private static void RefreshWindows(bool restyle = true)
        {
            var windows = Application.Current?.Windows;
            if (windows is null) return;

            Brush backdrop = WindowBackgroundBrush;
            string styleKey = StyleKey(Active);
            bool styleChanged = !String.Equals(styleKey, _windowStyleKey, StringComparison.Ordinal);
            if (styleChanged)
                _windowStyleKey = styleKey;

            foreach (Window window in windows)
            {
                if (window is Bloxstrap.UI.Elements.Base.WpfUiWindow wpfWindow
                    && wpfWindow.SuspendThemeRefresh)
                {
                    // A modal child is using the dispatcher while its owner is
                    // inactive. Avoid replacing that owner's image layer or
                    // resources mid-edit; it will receive the latest theme on
                    // resume.
                    continue;
                }

                try
                {
                    window.Resources["MainWindowBackgroundBrush"] = backdrop;

                    if (window is Bloxstrap.UI.Elements.Base.WpfUiWindow activeWindow)
                    {
                        if (restyle && styleChanged)
                            activeWindow.ApplyTheme();

                        activeWindow.ApplyThemeBackground(_backgroundPath, _backgroundSource, BackgroundOpacity, backdrop);
                    }
                }
                catch (Exception ex)
                {
                    // A single window's artwork/resource tree must not be able
                    // to crash every other open BuffStrap window.
                    App.Logger.WriteLine("ThemeManager::RefreshWindows", ex.ToString());
                }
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

            if (requested is string path && File.Exists(path))
            {
                if (String.Equals(path, _backgroundPath, StringComparison.OrdinalIgnoreCase))
                {
                    RefreshWindows(restyle: false);
                    return;
                }

                int token = ++_backgroundToken;
                _backgroundPath = path;
                _backgroundSource = null;
                _backgroundBrush = null;

                // GIF animation is hosted by XamlAnimatedGif in a dedicated Image
                // visual behind each window's content. Static images are decoded
                // once off-thread and shared as a frozen bitmap.
                //
                // Animating decodes every frame of the GIF, so a big imported
                // GIF costs frames × width × height × 4 bytes before it shows
                // a single pixel — testers saw BuffStrap at 4 GB and stuck
                // before its window ever appeared. Oversized GIFs therefore
                // fall through to the bounded static path below and show
                // their first frame instead of animating.
                if (String.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase)
                    && IsGifWithinAnimationBudget(path))
                {
                    _backgroundAnimationPath = path;
                    RefreshWindows(restyle: false);

                    // One window animates; the rest show the first frame.
                    // Decode that frame here (bounded, off-thread) so every
                    // window has artwork without a second GIF decoder.
                    var frameWorker = new Thread(() => DecodeStaticBackground(path, token))
                    {
                        IsBackground = true,
                        Name = "BuffStrap theme background"
                    };
                    frameWorker.SetApartmentState(ApartmentState.STA);
                    frameWorker.Start();
                    return;
                }

                _backgroundAnimationPath = null;

                // The saved theme is applied during startup before any windows are
                // constructed. Decode a bounded-size bitmap now so the first window
                // is created with the real artwork, not a default-colour flash.
                if (Application.Current?.Windows.Count == 0)
                {
                    try
                    {
                        var startupImage = new BitmapImage();
                        startupImage.BeginInit();
                        startupImage.CacheOption = BitmapCacheOption.OnLoad;
                        startupImage.DecodePixelWidth = 1920;
                        startupImage.UriSource = new Uri(path, UriKind.Absolute);
                        startupImage.EndInit();
                        startupImage.Freeze();
                        _backgroundSource = startupImage;
                        RefreshWindows(restyle: false);
                        return;
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteLine("ThemeManager::StartupBackground", ex.Message);
                    }
                }

                RefreshWindows(restyle: false);
                var worker = new Thread(() => DecodeStaticBackground(path, token))
                {
                    IsBackground = true,
                    Name = "BuffStrap theme background"
                };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                return;
            }

            ApplyBackgroundGradient(theme);
        }

        /// <summary>Builds the optional, editable backdrop gradient without decoding assets.</summary>
        private static void ApplyBackgroundGradient(LauncherTheme? theme)
        {
            // A previous static decode must not replace the user's new gradient.
            ++_backgroundToken;
            _backgroundPath = null;
            _backgroundSource = null;

            Color? start = ParseColour(theme?.BackgroundStartColor);
            Color? end = ParseColour(theme?.BackgroundEndColor);

            if (start is null && end is null)
            {
                _backgroundBrush = null;
            }
            else
            {
                Color first = start ?? end!.Value;
                Color last = end ?? start!.Value;
                double angle = Math.Clamp(theme?.BackgroundGradientAngle ?? 45, 0, 360);
                _backgroundBrush = Gradient(first, last, angle,
                    Math.Clamp(theme?.BackgroundOpacity ?? 0.35, 0, 1));
            }

            RefreshWindows(restyle: false);
        }

        private static void DecodeStaticBackground(string path, int token)
        {
            try
            {
                // Decode at backdrop size, never at the file's full
                // resolution: the result sits dimmed behind every window,
                // and a full-size frame of a large photo (or an oversized
                // GIF's first frame) is hundreds of megabytes for nothing.
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 1920;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();

                if (!image.IsFrozen)
                    image.Freeze();

                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (token != _backgroundToken || !String.Equals(path, _backgroundPath, StringComparison.OrdinalIgnoreCase))
                        return;

                    _backgroundSource = image;
                    RefreshWindows(restyle: false);
                });
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::DecodeStaticBackground", ex.ToString());
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (token == _backgroundToken && String.Equals(path, _backgroundPath, StringComparison.OrdinalIgnoreCase))
                        ApplyBackgroundGradient(Active);
                });
            }
        }

        /// <summary>Stops pending image work and releases theme artwork at application shutdown.</summary>
        public static void Shutdown()
        {
            _backgroundToken++;
            _backgroundBrush = null;
            _backgroundSource = null;
            _backgroundPath = null;
            _backgroundAnimationPath = null;
            StopThemeSong();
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
            {
                App.Settings.Prop.ActiveThemeName = newName;
                if (Active is not null && Active.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                    Active.Name = newName;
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
            // The font travels with the theme even when it is an installed
            // system font the user merely picked from the list: resolve its
            // file so the recipient's PC does not need it installed.
            portable.FontData = ReadBase64(theme.FontPath)
                ?? ReadBase64(ResolveInstalledFontPath(theme.FontFamily));
            portable.ThemeSongData = ReadBase64(theme.ThemeSongPath);
            portable.ThemeSongFileName = theme.ThemeSongPath is null
                ? null
                : theme.ThemeSongFileName ?? Path.GetFileName(theme.ThemeSongPath);
            portable.ThemeSongExtension = theme.ThemeSongPath is null ? null : Path.GetExtension(theme.ThemeSongPath);
            portable.BackgroundImage = portable.IconPath = portable.FontPath = portable.ThemeSongPath = null;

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
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length > 110L * 1024 * 1024)
                throw new InvalidDataException("The theme file is too large to import.");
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
            theme.ButtonGradientAngle = Math.Clamp(theme.ButtonGradientAngle, 0, 360);
            theme.BackgroundGradientAngle = Math.Clamp(theme.BackgroundGradientAngle, 0, 360);
            theme.BackgroundFocusX = Math.Clamp(theme.BackgroundFocusX, 0, 1);
            theme.BackgroundFocusY = Math.Clamp(theme.BackgroundFocusY, 0, 1);
            theme.PanelOpacity = Math.Clamp(theme.PanelOpacity, 0, 1);
            theme.BackgroundZoom = Math.Clamp(theme.BackgroundZoom <= 0 ? 1 : theme.BackgroundZoom, 0.05, 8);
            if (!String.Equals(theme.BackgroundFit, "Fit", StringComparison.OrdinalIgnoreCase))
                theme.BackgroundFit = "Cover";

            string directory = Path.Combine(ThemesRoot, SafeName(theme.Name));
            Directory.CreateDirectory(directory);

            theme.BackgroundImage = WriteAsset(directory, "background", theme.BackgroundData);
            theme.IconPath = WriteAsset(directory, "icon", theme.IconData);
            theme.FontPath = WriteAsset(directory, "font", theme.FontData);
            theme.ThemeSongPath = WriteAsset(directory, "song", theme.ThemeSongData, theme.ThemeSongExtension, theme.ThemeSongFileName);
            theme.BackgroundData = theme.IconData = theme.FontData = theme.ThemeSongData = null;

            return theme;
        }

        private static string? WriteAsset(string directory, string prefix, string? base64, string? requestedExtension = null, string? preferredFileName = null)
        {
            if (String.IsNullOrWhiteSpace(base64)) return null;

            byte[] bytes;
            try { bytes = Convert.FromBase64String(base64); }
            catch (FormatException) { return null; }

            if (bytes.Length == 0) return null;
            if (bytes.Length > MaxAssetBytes)
                throw new InvalidDataException($"Each theme asset must be no larger than {MaxAssetBytes / 1024 / 1024} MB.");

            string extension = prefix switch
            {
                "font" => bytes.Length > 4 && bytes[0] == 0x4F && bytes[1] == 0x54 ? ".otf" : ".ttf",
                "icon" => ".png",
                "song" when new[] { ".mp3", ".wav", ".aiff", ".aif", ".wma", ".m4a" }
                    .Contains((requestedExtension ?? "").ToLowerInvariant()) => requestedExtension!.ToLowerInvariant(),
                "song" => throw new InvalidDataException("The theme song format is not supported."),
                _ => GuessImageExtension(bytes)
            };

            string fileName = prefix + extension;
            if (!String.IsNullOrWhiteSpace(preferredFileName))
            {
                // Keep the asset's real name (a theme song shows as the file
                // the user picked, not "song.mp3"), sanitized for disk.
                var cleaned = new string(preferredFileName.Select(c =>
                    Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim();
                if (cleaned.Length > extension.Length
                    && String.Equals(Path.GetExtension(cleaned), extension, StringComparison.OrdinalIgnoreCase))
                    fileName = cleaned;
            }

            string path = Path.Combine(directory, fileName);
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
                if (info.Length == 0) return null;
                if (info.Length > MaxAssetBytes)
                    throw new InvalidDataException($"Theme assets must be no larger than {MaxAssetBytes / 1024 / 1024} MB.");
                return Convert.ToBase64String(File.ReadAllBytes(path));
            }
            catch (InvalidDataException) { throw; }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Installed font families mapped to their files, from the Windows
        /// font registry. Picking a font from the list can then store the
        /// actual file with the theme, instead of only a family name that
        /// another PC may not have.
        /// </summary>
        public static IReadOnlyDictionary<string, string> InstalledFontFiles()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                string fontsDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
                if (key is null) return map;

                foreach (string valueName in key.GetValueNames())
                {
                    if (key.GetValue(valueName) is not string file || file.Length == 0)
                        continue;

                    string family = valueName;
                    int paren = family.IndexOf(" (", StringComparison.Ordinal);
                    if (paren > 0)
                        family = family[..paren].Trim();

                    if (family.Length == 0)
                        continue;

                    string path = Path.IsPathFullyQualified(file) ? file : Path.Combine(fontsDirectory, file);

                    // The plain family entry wins over its Bold/Italic variants.
                    if (!map.ContainsKey(family)
                        || valueName.Equals(family + " (TrueType)", StringComparison.OrdinalIgnoreCase))
                        map[family] = path;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::InstalledFontFiles", ex.Message);
            }

            return map;
        }

        /// <summary>Finds the file for an installed font family, or null.</summary>
        public static string? ResolveInstalledFontPath(string? familyName)
        {
            if (String.IsNullOrWhiteSpace(familyName))
                return null;

            var map = InstalledFontFiles();
            if (map.TryGetValue(familyName, out string? direct) && File.Exists(direct))
                return direct;

            // Registry names can carry style suffixes; take the closest family.
            var candidate = map
                .Where(x => x.Key.StartsWith(familyName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Key.Length)
                .FirstOrDefault();
            if (candidate.Value is not null && File.Exists(candidate.Value))
                return candidate.Value;

            // Last resort: ask WPF about the files in the Fonts folder directly.
            try
            {
                string fontsDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
                var directory = new Uri(fontsDirectory + Path.DirectorySeparatorChar);

                foreach (string file in Directory.GetFiles(fontsDirectory))
                {
                    if (!new[] { ".ttf", ".otf", ".ttc" }.Contains(Path.GetExtension(file).ToLowerInvariant()))
                        continue;

                    try
                    {
                        foreach (var family in Fonts.GetFontFamilies(directory, Path.GetFileName(file)))
                        {
                            if (family.Source.Equals(familyName, StringComparison.OrdinalIgnoreCase)
                                || family.FamilyNames.Values.Any(n => n.Equals(familyName, StringComparison.OrdinalIgnoreCase)))
                                return file;
                        }
                    }
                    catch (Exception) { /* One unreadable font file must not stop the search. */ }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("ThemeManager::ResolveInstalledFontPath", ex.Message);
            }

            return null;
        }

        private sealed class LoopingAudioReader : WaveStream
        {
            private readonly AudioFileReader _reader;
            public LoopingAudioReader(AudioFileReader reader) => _reader = reader;
            public override WaveFormat WaveFormat => _reader.WaveFormat;
            public override long Length => _reader.Length;
            public override long Position
            {
                get => _reader.Position;
                set => _reader.Position = value;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int total = 0;
                while (total < count)
                {
                    int read = _reader.Read(buffer, offset + total, count - total);
                    if (read > 0)
                    {
                        total += read;
                        continue;
                    }

                    _reader.Position = 0;
                    read = _reader.Read(buffer, offset + total, count - total);
                    if (read <= 0) break;
                    total += read;
                }
                return total;
            }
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

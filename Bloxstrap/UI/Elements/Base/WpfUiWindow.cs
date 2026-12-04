using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

using Windows.Win32.Foundation;
using Windows.Win32;

using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Mvvm.Contracts;
using Wpf.Ui.Mvvm.Services;

using Bloxstrap.UI.Elements.Controls;

namespace Bloxstrap.UI.Elements.Base
{
    public abstract class WpfUiWindow : UiWindow
    {
        private Grid? _themeBackgroundRoot;
        private BackgroundLayer? _themeBackgroundLayer;
        private Image? _themeBackgroundImage;
        private string? _themeBackgroundPath;
        private bool _isAnimatingBackground;

        // Only one window animates the background GIF at a time. Every
        // animator owns a decoder that caches decoded frames, so two
        // windows animating meant two full copies of the GIF in memory —
        // and a closed window's copy could keep the UI thread busy. Other
        // windows show the shared first frame instead.
        private static WpfUiWindow? _animatingWindow;

        /// <summary>Enable accurate non-client resize hit testing for this borderless window.</summary>
        public bool EnableNativeResizeHitTesting { get; set; }

        /// <summary>
        /// Prevents global theme edits from walking this window's visual tree
        /// while it is inactive behind a modal window. The caller reapplies
        /// the latest theme when the window becomes active again.
        /// </summary>
        public bool SuspendThemeRefresh { get; set; }

        /// <summary>
        /// Whether this window should own the animated theme GIF decoder.
        /// Settings opts out so closing immediately after choosing a new GIF
        /// cannot race GIF startup against the Settings-to-menu handoff. It
        /// still displays the shared first frame; the launch menu animates it.
        /// </summary>
        protected virtual bool AnimateThemeBackground => true;

        private readonly IThemeService _themeService = new ThemeService();

        // The light/dark style dictionary currently merged into the app, shared
        // by every window. Replacing it makes all open windows repaint from
        // scratch (the visible "blink" when a theme was selected), so it only
        // happens when the light/dark mode actually changes.
        private static Enums.Theme? _appliedStyleMode;

        // F11 fullscreen bookkeeping: the resize mode to give back afterwards.
        private ResizeMode _resizeModeBeforeFullscreen = ResizeMode.CanResize;

        public WpfUiWindow()
        {
            ApplyTheme();
            Loaded += (_, _) => ApplyThemeBackground(
                Bloxstrap.Utility.ThemeManager.BackgroundImagePath,
                Bloxstrap.Utility.ThemeManager.BackgroundImageSource,
                Bloxstrap.Utility.ThemeManager.BackgroundOpacity,
                Bloxstrap.Utility.ThemeManager.WindowBackgroundBrush);
            Closed += (_, _) => TeardownThemeBackground();
        }

        /// <summary>
        /// Stops this window's background work for good when it closes. The
        /// GIF animator and its decoded frames must never outlive the
        /// window: a closed settings window that kept them held hundreds of
        /// megabytes and kept the renderer busy, which is why going back
        /// to the main menu could leave BuffStrap running but unopenable.
        /// </summary>
        protected void ReapplyThemeBackground()
        {
            TeardownThemeBackground();
            ApplyThemeBackground(
                Bloxstrap.Utility.ThemeManager.BackgroundImagePath,
                Bloxstrap.Utility.ThemeManager.BackgroundImageSource,
                Bloxstrap.Utility.ThemeManager.BackgroundOpacity,
                Bloxstrap.Utility.ThemeManager.WindowBackgroundBrush);
        }

        private void TeardownThemeBackground()
        {
            if (ReferenceEquals(_animatingWindow, this))
                _animatingWindow = null;

            _isAnimatingBackground = false;

            if (_themeBackgroundImage is not null)
            {
                try
                {
                    XamlAnimatedGif.AnimationBehavior.SetAutoStart(_themeBackgroundImage, false);
                    XamlAnimatedGif.AnimationBehavior.SetSourceUri(_themeBackgroundImage, null);
                }
                catch (Exception) { /* The animator is going away either way. */ }

                _themeBackgroundImage.Source = null;
            }

            if (_themeBackgroundRoot is not null && _themeBackgroundLayer is not null)
                _themeBackgroundRoot.Children.Remove(_themeBackgroundLayer);

            _themeBackgroundLayer = null;
            _themeBackgroundImage = null;
            _themeBackgroundPath = null;
        }

        public void ApplyTheme(bool useAcrylic = true)
        {
            const int customThemeIndex = 2; // index for CustomTheme merged dictionary

            var mode = App.Settings.Prop.Theme.GetFinal();

            // Use the same restrained red in both themes instead of the Windows blue accent,
            // unless a saved theme has picked its own colour.
            Wpf.Ui.Appearance.Accent.Apply(Bloxstrap.Utility.ThemeManager.AccentColor,
                mode == Enums.Theme.Dark ? ThemeType.Dark : ThemeType.Light);

            // The window backdrop is always opaque (see ThemeManager): a
            // transparent root on an AllowsTransparency window lets clicks fall
            // through to the desktop, which reads as the window closing.
            this.Resources["MainWindowBackgroundBrush"] = Bloxstrap.Utility.ThemeManager.WindowBackgroundBrush;

            // Swapping the merged style dictionary forces every control in
            // every window to re-template, which is the flash people saw when
            // picking a theme. Accent, panel, text and background changes all
            // travel through resources and need no dictionary swap; only a
            // light/dark change does.
            if (_appliedStyleMode != mode)
            {
                _appliedStyleMode = mode;
                _themeService.SetTheme(mode == Enums.Theme.Dark ? ThemeType.Dark : ThemeType.Light);

                // there doesn't seem to be a way to query the name for merged dictionaries
                var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/UI/Style/{Enum.GetName(mode)}.xaml") };
                Application.Current.Resources.MergedDictionaries[customThemeIndex] = dict;
            }

            // WPF-UI resets its accent brushes above, so the theme's own panel
            // colour is put back afterwards.
            Bloxstrap.Utility.ThemeManager.ApplyBrushes(Bloxstrap.Utility.ThemeManager.Active);

#if QA_BUILD
            this.BorderBrush = System.Windows.Media.Brushes.Red;
            this.BorderThickness = new Thickness(4);
#endif
        }

        /// <summary>
        /// Keeps custom artwork in a dedicated, non-interactive layer behind the
        /// window's controls. The layer (<see cref="BackgroundLayer"/>) owns all
        /// placement maths — cover/fit, focus point and zoom — so windows and
        /// the image editor can never disagree about what is shown, and a GIF
        /// is sized by its logical screen size rather than its first frame.
        /// Animated GIFs are rendered by XamlAnimatedGif.
        /// </summary>
        public void ApplyThemeBackground(string? imagePath, BitmapSource? imageSource, double opacity, Brush? backdrop)
        {
            backdrop ??= Bloxstrap.Utility.ThemeManager.DefaultBackdropBrush;
            Resources["MainWindowBackgroundBrush"] = backdrop;

            if (Content is not Grid root)
                return;

            if (!ReferenceEquals(root, _themeBackgroundRoot))
            {
                TeardownThemeBackground();
                _themeBackgroundRoot = root;
            }

            root.Background = backdrop;

            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                TeardownThemeBackground();
                InvalidateVisual();
                return;
            }

            if (_themeBackgroundImage is null || !String.Equals(_themeBackgroundPath, imagePath, StringComparison.OrdinalIgnoreCase))
            {
                // Replacing the artwork: release the old image (and its
                // animator, if it had one) before building the new layer.
                TeardownThemeBackground();

                var image = new Image
                {
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

                var layer = new BackgroundLayer
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                layer.Children.Add(image);
                Grid.SetRow(layer, 0);
                Grid.SetColumn(layer, 0);
                Grid.SetRowSpan(layer, Math.Max(1, root.RowDefinitions.Count));
                Grid.SetColumnSpan(layer, Math.Max(1, root.ColumnDefinitions.Count));
                Panel.SetZIndex(layer, -1);
                root.Children.Insert(0, layer);

                _themeBackgroundLayer = layer;
                _themeBackgroundImage = image;
                _themeBackgroundPath = imagePath;

                try
                {
                    // Only GIFs within the animation budget are animated:
                    // animating decodes every frame, and an oversized GIF
                    // costs gigabytes before the window is usable. And only
                    // one window animates at a time (see _animatingWindow).
                    // Everywhere else shows the shared first frame through
                    // imageSource, like any static image.
                    bool animate = String.Equals(Path.GetExtension(imagePath), ".gif", StringComparison.OrdinalIgnoreCase)
                                   && Bloxstrap.Utility.ThemeManager.BackgroundAnimationAllowed
                                   && AnimateThemeBackground
                                   && (_animatingWindow is null || ReferenceEquals(_animatingWindow, this));

                    if (animate)
                    {
                        _animatingWindow = this;
                        _isAnimatingBackground = true;

                        // Show the shared first frame at once so the window
                        // appears immediately. Starting the GIF decoder here
                        // on the UI thread can block the window from ever
                        // appearing for a large GIF (process in Task Manager,
                        // no window, memory climbing as frames decode).
                        if (imageSource is not null)
                            image.Source = imageSource;

                        // The animator decodes every frame, so start it after
                        // the window is shown instead of during Loaded.
                        Dispatcher.BeginInvoke(() =>
                        {
                            // The window may have closed (or lost the
                            // animation to another window) while waiting.
                            if (!ReferenceEquals(_animatingWindow, this) || !_isAnimatingBackground)
                                return;

                            if (!ReferenceEquals(_themeBackgroundImage, image))
                                return;

                            try
                            {
                                XamlAnimatedGif.AnimationBehavior.SetRepeatBehavior(image,
                                    System.Windows.Media.Animation.RepeatBehavior.Forever);
                                XamlAnimatedGif.AnimationBehavior.SetSourceUri(image, new Uri(imagePath, UriKind.Absolute));
                            }
                            catch (Exception ex)
                            {
                                App.Logger.WriteLine("WpfUiWindow::ApplyThemeBackground", ex.Message);
                            }
                        }, System.Windows.Threading.DispatcherPriority.Background);
                    }
                    else if (imageSource is not null)
                    {
                        image.Source = imageSource;
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("WpfUiWindow::ApplyThemeBackground", ex.Message);
                }
            }
            else if (imageSource is not null && !ReferenceEquals(_themeBackgroundImage.Source, imageSource)
                     && !_isAnimatingBackground)
            {
                // Static files (and GIF first frames outside the animating
                // window) are decoded once off-thread and shared as a frozen
                // bitmap. The animating window's image is driven by its
                // animation behavior and must not be touched here.
                _themeBackgroundImage.Source = imageSource;
            }

            // Placement is read fresh on every apply, so focus/zoom/fit edits
            // from the image editor show up without touching the image itself.
            var activeLayer = _themeBackgroundLayer!;
            activeLayer.Fit = Bloxstrap.Utility.ThemeManager.BackgroundFitMode;
            activeLayer.FocusX = Bloxstrap.Utility.ThemeManager.BackgroundFocusX;
            activeLayer.FocusY = Bloxstrap.Utility.ThemeManager.BackgroundFocusY;
            activeLayer.Zoom = Bloxstrap.Utility.ThemeManager.BackgroundZoom;
            activeLayer.ImageSize = Bloxstrap.Utility.ThemeManager.GetImageLogicalSize(imagePath);
            activeLayer.Background = backdrop;
            activeLayer.InvalidateArrange();

            _themeBackgroundImage.Opacity = Math.Clamp(opacity, 0, 1);
            InvalidateVisual();
        }

        #region Fullscreen (F11)

        /// <summary>F11 toggles fullscreen, like any other application.</summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
                return;
            }

            base.OnPreviewKeyDown(e);
        }

        /// <summary>
        /// F11 behaves exactly like the maximize/restore button in the title
        /// bar: a maximized window goes back to a normal window, and any other
        /// window maximizes. (The first version remembered a "before" state,
        /// so on an already-maximized window F11 appeared to do nothing.)
        /// </summary>
        public void ToggleFullscreen()
        {
            if (WindowState == System.Windows.WindowState.Maximized)
            {
                ResizeMode = _resizeModeBeforeFullscreen;
                WindowState = System.Windows.WindowState.Normal;
                return;
            }

            _resizeModeBeforeFullscreen = ResizeMode;

            // A NoResize window (the launch menu) must still be able to grow.
            if (ResizeMode == ResizeMode.NoResize)
                ResizeMode = ResizeMode.CanResize;

            WindowState = System.Windows.WindowState.Maximized;
        }

        #endregion

        protected override void OnSourceInitialized(EventArgs e)
        {
            if (App.Settings.Prop.WPFSoftwareRender || App.LaunchSettings.NoGPUFlag.Active)
            {
                if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
                    hwndSource.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            }

            base.OnSourceInitialized(e);

            if (EnableNativeResizeHitTesting && PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(WindowMessageHook);
        }

        private static readonly IntPtr WmNcHitTest = new(0x0084);
        private const int HtLeft = 10;
        private const int HtRight = 11;
        private const int HtTop = 12;
        private const int HtTopLeft = 13;
        private const int HtTopRight = 14;
        private const int HtBottom = 15;
        private const int HtBottomLeft = 16;
        private const int HtBottomRight = 17;

        /// <summary>Supplies the native resize hit zones missing from a transparent, borderless WPF window.</summary>
        private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WmNcHitTest.ToInt32()
                || !EnableNativeResizeHitTesting
                || ResizeMode is System.Windows.ResizeMode.NoResize or System.Windows.ResizeMode.CanMinimize
                || WindowState != System.Windows.WindowState.Normal)
                return IntPtr.Zero;

            long packed = lParam.ToInt64();
            int screenX = unchecked((short)(packed & 0xffff));
            int screenY = unchecked((short)((packed >> 16) & 0xffff));

            PInvoke.GetWindowRect((HWND)hwnd, out RECT bounds);

            double scaleX = 1;
            double scaleY = 1;
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                scaleX = source.CompositionTarget.TransformToDevice.M11;
                scaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            int edgeX = Math.Max(7, (int)Math.Ceiling(8 * scaleX));
            int edgeY = Math.Max(7, (int)Math.Ceiling(8 * scaleY));
            bool left = screenX >= bounds.left && screenX < bounds.left + edgeX;
            bool right = screenX < bounds.right && screenX >= bounds.right - edgeX;
            bool top = screenY >= bounds.top && screenY < bounds.top + edgeY;
            bool bottom = screenY < bounds.bottom && screenY >= bounds.bottom - edgeY;

            int hit = top
                ? left ? HtTopLeft : right ? HtTopRight : HtTop
                : bottom
                    ? left ? HtBottomLeft : right ? HtBottomRight : HtBottom
                    : left ? HtLeft : right ? HtRight : 0;

            if (hit == 0)
                return IntPtr.Zero;

            handled = true;
            return new IntPtr(hit);
        }

        // Window dragging is deliberately not overridden here. An earlier
        // hand-rolled implementation captured the mouse on title-bar presses
        // and moved the window with MoveWindow on a timer: it swallowed
        // clicks, could leave the capture stuck, and repainted a large
        // background image on every tick, which made dragging laggy. The
        // WPF-UI title bar already asks Windows to move the window, and the
        // system drag loop is smooth with or without a background image.
    }
}

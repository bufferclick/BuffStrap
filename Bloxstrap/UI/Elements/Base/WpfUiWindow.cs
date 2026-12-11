using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.ComponentModel;

using Windows.Win32.Foundation;
using Windows.Win32;

using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Mvvm.Contracts;
using Wpf.Ui.Mvvm.Services;

namespace Bloxstrap.UI.Elements.Base
{
    public abstract class WpfUiWindow : UiWindow
    {
        #region Drag Variables
        private bool _isManualDrag;
        private System.Drawing.Point _dragStartMousePos;
        private System.Drawing.Point _dragStartWindowPos;
        private DateTime _hitTime = DateTime.Now;
        private readonly int _dragDelay = 10;
        #endregion

        private static readonly Brush HitTestableTransparentBackground = CreateHitTestableTransparentBackground();
        private Grid? _themeBackgroundRoot;
        private Border? _themeBackgroundClip;
        private Image? _themeBackgroundImage;
        private string? _themeBackgroundPath;
        private int _layoutPixelWidth;
        private int _layoutPixelHeight;
        private double _layoutRootWidth = -1;
        private double _layoutRootHeight = -1;
        private double _layoutFocusX = -1;
        private double _layoutFocusY = -1;
        private double _layoutZoom = -1;
        private string? _layoutFit;
        private readonly DispatcherTimer _backgroundLayoutTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

        /// <summary>Enable accurate non-client resize hit testing for this borderless window.</summary>
        public bool EnableNativeResizeHitTesting { get; set; }

        private readonly IThemeService _themeService = new ThemeService();

        public WpfUiWindow()
        {
            _backgroundLayoutTimer.Tick += (_, _) =>
            {
                _backgroundLayoutTimer.Stop();
                UpdateBackgroundImageLayout();

                if (_themeBackgroundImage?.Source is BitmapSource)
                    RenderOptions.SetBitmapScalingMode(_themeBackgroundImage, BitmapScalingMode.HighQuality);
            };

            ApplyTheme();
            Loaded += (_, _) => ApplyThemeBackground(
                Bloxstrap.Utility.ThemeManager.BackgroundImagePath,
                Bloxstrap.Utility.ThemeManager.BackgroundImageSource,
                Bloxstrap.Utility.ThemeManager.BackgroundOpacity,
                Bloxstrap.Utility.ThemeManager.WindowBackgroundBrush);
        }

        public void ApplyTheme(bool useAcrylic = true)
        {
            const int customThemeIndex = 2; // index for CustomTheme merged dictionary

            _themeService.SetTheme(App.Settings.Prop.Theme.GetFinal() == Enums.Theme.Dark ? ThemeType.Dark : ThemeType.Light);
            // Use the same restrained red in both themes instead of the Windows blue accent,
            // unless a saved theme has picked its own colour.
            Wpf.Ui.Appearance.Accent.Apply(Bloxstrap.Utility.ThemeManager.AccentColor,
                App.Settings.Prop.Theme.GetFinal() == Enums.Theme.Dark ? ThemeType.Dark : ThemeType.Light);

            // there doesn't seem to be a way to query the name for merged dictionaries
            var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/UI/Style/{Enum.GetName(App.Settings.Prop.Theme.GetFinal())}.xaml") };

            // A saved theme can put an image or GIF behind everything; otherwise the
            // window keeps its transparent backdrop.
            this.Resources["MainWindowBackgroundBrush"] = Bloxstrap.Utility.ThemeManager.WindowBackgroundBrush;

            //if (App.Settings.Prop.UseAcrylicBackground && useAcrylic)
            //{
            //    this.WindowStyle = WindowStyle.None;

            //    if (!AllowsTransparency)
            //        this.AllowsTransparency = true;

            //    this.ExtendsContentIntoTitleBar = true;
            //    this.WindowBackdropType = BackgroundType.Acrylic;

            //    byte opacity = App.Settings.Prop.AcrylicBackgroundOpacity;

            //    if (App.Settings.Prop.Theme.GetFinal() == Enums.Theme.Light)
            //        this.Resources["MainWindowBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(opacity, 250, 250, 250));
            //    else
            //        this.Resources["MainWindowBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(opacity, 32, 32, 32));
            //}
            //else
            //{
            //    this.ExtendsContentIntoTitleBar = true;
            //    this.WindowBackdropType = BackgroundType.Mica;

            //    this.Resources["MainWindowBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            //}

            Application.Current.Resources.MergedDictionaries[customThemeIndex] = dict;

            // WPF-UI resets its accent brushes above, so the theme's own button
            // gradient and panel colour are put back afterwards.
            Bloxstrap.Utility.ThemeManager.ApplyBrushes(Bloxstrap.Utility.ThemeManager.Active);

#if QA_BUILD
            this.BorderBrush = System.Windows.Media.Brushes.Red;
            this.BorderThickness = new Thickness(4);
#endif
        }

        private static Brush CreateHitTestableTransparentBackground()
        {
            var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            brush.Freeze();
            return brush;
        }

        private static Brush GetHitTestBackground(Brush? backdrop) =>
            backdrop is null || backdrop is SolidColorBrush solid && solid.Color.A == 0
                ? HitTestableTransparentBackground
                : backdrop;

        /// <summary>
        /// Keeps custom artwork in a dedicated, non-interactive visual behind the
        /// window's controls. Animated GIFs are rendered by XamlAnimatedGif rather
        /// than swapped through a layered-window ImageBrush.
        /// </summary>
        public void ApplyThemeBackground(string? imagePath, BitmapSource? imageSource, double opacity, Brush? backdrop)
        {
            Brush hitTestBackdrop = GetHitTestBackground(backdrop);
            Resources["MainWindowBackgroundBrush"] = hitTestBackdrop;

            if (Content is not Grid root)
                return;

            if (!ReferenceEquals(root, _themeBackgroundRoot))
            {
                if (_themeBackgroundRoot is not null && _themeBackgroundClip is not null)
                    _themeBackgroundRoot.Children.Remove(_themeBackgroundClip);

                _themeBackgroundRoot = root;
                _themeBackgroundClip = null;
                _themeBackgroundImage = null;
                _themeBackgroundPath = null;
                root.SizeChanged += (_, _) => QueueBackgroundLayoutUpdate();
            }

            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                if (_themeBackgroundClip is not null)
                    root.Children.Remove(_themeBackgroundClip);

                _themeBackgroundClip = null;
                _themeBackgroundImage = null;
                _themeBackgroundPath = null;
                root.Background = hitTestBackdrop;
                InvalidateVisual();
                return;
            }

            // Keep the configured theme backdrop behind the artwork. The image
            // layer itself is non-interactive and clipped to the window's content.
            root.Background = hitTestBackdrop;

            if (_themeBackgroundImage is null || !String.Equals(_themeBackgroundPath, imagePath, StringComparison.OrdinalIgnoreCase))
            {
                if (_themeBackgroundClip is not null)
                    root.Children.Remove(_themeBackgroundClip);

                var image = new Image
                {
                    Stretch = Stretch.Fill,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

                var clip = new Border
                {
                    ClipToBounds = true,
                    IsHitTestVisible = false,
                    Background = Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Child = image
                };
                Grid.SetRow(clip, 0);
                Grid.SetColumn(clip, 0);
                Grid.SetRowSpan(clip, Math.Max(1, root.RowDefinitions.Count));
                Grid.SetColumnSpan(clip, Math.Max(1, root.ColumnDefinitions.Count));
                Panel.SetZIndex(clip, -1);
                root.Children.Insert(0, clip);

                _themeBackgroundClip = clip;
                _themeBackgroundImage = image;
                _themeBackgroundPath = imagePath;
                DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image))?
                    .AddValueChanged(image, (_, _) => UpdateBackgroundImageLayout());

                try
                {
                    if (String.Equals(Path.GetExtension(imagePath), ".gif", StringComparison.OrdinalIgnoreCase))
                    {
                        XamlAnimatedGif.AnimationBehavior.SetRepeatBehavior(image,
                            System.Windows.Media.Animation.RepeatBehavior.Forever);
                        XamlAnimatedGif.AnimationBehavior.SetSourceUri(image, new Uri(imagePath, UriKind.Absolute));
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
            else if (imageSource is not null && !ReferenceEquals(_themeBackgroundImage.Source, imageSource))
            {
                // Static files are decoded once off-thread and shared as a frozen
                // bitmap. A GIF is handled by its animation behavior above.
                _themeBackgroundImage.Source = imageSource;
            }

            _themeBackgroundImage.Opacity = Math.Clamp(opacity, 0, 1);
            UpdateBackgroundImageLayout();
            InvalidateVisual();
        }

        private void QueueBackgroundLayoutUpdate()
        {
            if (_themeBackgroundImage?.Source is BitmapSource)
            {
                // A full-quality resample on every WM_SIZE during a drag can pin
                // the WPF dispatcher for large artwork. Use the fast scaler while
                // resizing and do the precise crop once the user pauses.
                RenderOptions.SetBitmapScalingMode(_themeBackgroundImage, BitmapScalingMode.LowQuality);
                UpdateBackgroundImageLayout();
                _backgroundLayoutTimer.Stop();
                _backgroundLayoutTimer.Start();
            }
        }

        private void UpdateBackgroundImageLayout()
        {
            if (_themeBackgroundRoot is null || _themeBackgroundImage is null
                || _themeBackgroundImage.Source is not BitmapSource bitmap
                || _themeBackgroundRoot.ActualWidth <= 0 || _themeBackgroundRoot.ActualHeight <= 0)
                return;

            double rootWidth = _themeBackgroundRoot.ActualWidth;
            double rootHeight = _themeBackgroundRoot.ActualHeight;
            string fit = Bloxstrap.Utility.ThemeManager.Active?.BackgroundFit ?? "Cover";
            double scale = String.Equals(fit, "Contain", StringComparison.OrdinalIgnoreCase)
                ? Math.Min(rootWidth / bitmap.PixelWidth, rootHeight / bitmap.PixelHeight)
                : String.Equals(fit, "Fill", StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : Math.Max(rootWidth / bitmap.PixelWidth, rootHeight / bitmap.PixelHeight);
            double zoom = Math.Clamp(Bloxstrap.Utility.ThemeManager.Active?.BackgroundZoom ?? 1, 0.5, 3);
            double width = (fit.Equals("Fill", StringComparison.OrdinalIgnoreCase) ? rootWidth : bitmap.PixelWidth * scale) * zoom;
            double height = (fit.Equals("Fill", StringComparison.OrdinalIgnoreCase) ? rootHeight : bitmap.PixelHeight * scale) * zoom;
            var active = Bloxstrap.Utility.ThemeManager.Active;
            double focusX = Math.Clamp(active?.BackgroundFocusX ?? 0.5, 0, 1);
            double focusY = Math.Clamp(active?.BackgroundFocusY ?? 0.5, 0, 1);
            if (_layoutPixelWidth == bitmap.PixelWidth && _layoutPixelHeight == bitmap.PixelHeight
                && Math.Abs(_layoutRootWidth - rootWidth) < 0.1 && Math.Abs(_layoutRootHeight - rootHeight) < 0.1
                && Math.Abs(_layoutFocusX - focusX) < 0.0001 && Math.Abs(_layoutFocusY - focusY) < 0.0001
                && Math.Abs(_layoutZoom - zoom) < 0.0001 && String.Equals(_layoutFit, fit, StringComparison.OrdinalIgnoreCase))
                return;

            _layoutPixelWidth = bitmap.PixelWidth;
            _layoutPixelHeight = bitmap.PixelHeight;
            _layoutRootWidth = rootWidth;
            _layoutRootHeight = rootHeight;
            _layoutFocusX = focusX;
            _layoutFocusY = focusY;
            _layoutZoom = zoom;
            _layoutFit = fit;

            _themeBackgroundImage.Stretch = Stretch.Fill;
            _themeBackgroundImage.HorizontalAlignment = HorizontalAlignment.Left;
            _themeBackgroundImage.VerticalAlignment = VerticalAlignment.Top;
            _themeBackgroundImage.Width = width;
            _themeBackgroundImage.Height = height;
            double translateX = width <= rootWidth
                ? (rootWidth - width) / 2
                : Math.Clamp(rootWidth / 2 - width * focusX, rootWidth - width, 0);
            double translateY = height <= rootHeight
                ? (rootHeight - height) / 2
                : Math.Clamp(rootHeight / 2 - height * focusY, rootHeight - height, 0);
            _themeBackgroundImage.RenderTransform = new TranslateTransform(translateX, translateY);
        }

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

        #region Acrylic Drag Logic
        // basically, the default acrylic implementation is horrible as it causes a crap ton of lag (on windows 10) when the window is moved
        // the reason afaik is due to the window being redrawn every single time it moves, which is a no no
        // so, we're going to do the window moving ourselves.
        // the drag delay is controlled by the _dragDelay variable (wow). any variable between 5 and 15 should work good.
        // 5 should not cause that much lag but i'm going to keep it at that for now
        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            // skip if acrylic is not on
            if (!App.Settings.Prop.UseAcrylicBackground)
            {
                base.OnPreviewMouseLeftButtonDown(e);
                return;
            }

            if (e.ClickCount > 1)
            {
                base.OnPreviewMouseLeftButtonDown(e);
                return;
            }

            var clickedElement = e.OriginalSource as DependencyObject;
            bool isTitleBarClick = false;

            while (clickedElement != null)
            {
                if (clickedElement is System.Windows.Controls.Button || clickedElement is Wpf.Ui.Controls.Button)
                {
                    base.OnPreviewMouseLeftButtonDown(e);
                    return;
                }

                if (clickedElement is TitleBar)
                {
                    isTitleBarClick = true;
                    break;
                }
                // Mouse events from editable text are often sourced from a
                // ContentElement (for example, a Run inside a TextBox), which is
                // not valid input to VisualTreeHelper.GetParent. Walk the right
                // tree for each element type so typing and slider interaction can
                // never throw out of the preview mouse handler.
                clickedElement = clickedElement is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(clickedElement)
                    : LogicalTreeHelper.GetParent(clickedElement);
            }

            if (isTitleBarClick)
            {
                _isManualDrag = true;

                PInvoke.GetCursorPos(out _dragStartMousePos);

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                PInvoke.GetWindowRect((HWND)hwnd, out RECT rect);
                _dragStartWindowPos = new System.Drawing.Point { X = rect.left, Y = rect.top };

                this.CaptureMouse();
                e.Handled = true;
                return;
            }

            base.OnPreviewMouseLeftButtonDown(e);
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_isManualDrag)
            {
                _isManualDrag = false;
                this.ReleaseMouseCapture();
                e.Handled = true;
            }
            base.OnPreviewMouseLeftButtonUp(e);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            // If focus changes or a control takes capture during a drag, never leave
            // the window in a state that consumes the next click.
            _isManualDrag = false;
            base.OnLostMouseCapture(e);
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            if (_isManualDrag && this.IsMouseCaptured)
            {
                if ((DateTime.Now - _hitTime).TotalMilliseconds < _dragDelay)
                    return;

                _hitTime = DateTime.Now;

                PInvoke.GetCursorPos(out System.Drawing.Point pt);

                int deltaX = pt.X - _dragStartMousePos.X;
                int deltaY = pt.Y - _dragStartMousePos.Y;

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                PInvoke.GetWindowRect((HWND)hwnd, out Windows.Win32.Foundation.RECT rect);

                int width = rect.right - rect.left;
                int height = rect.bottom - rect.top;

                PInvoke.MoveWindow((HWND)hwnd, _dragStartWindowPos.X + deltaX, _dragStartWindowPos.Y + deltaY, width, height, true);
            }
            base.OnPreviewMouseMove(e);
        }
        #endregion
    }
}

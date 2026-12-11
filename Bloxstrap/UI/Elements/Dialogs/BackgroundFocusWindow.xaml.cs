using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Bloxstrap.Models.Persistable;
using Bloxstrap.UI.Elements.Controls;
using Bloxstrap.Utility;

namespace Bloxstrap.UI.Elements.Dialogs
{
    /// <summary>
    /// Advanced editor for a theme's background image, replacing the old
    /// inline "pivot" marker that sat on a small cover-cropped thumbnail.
    ///
    /// New logic, deliberately unlike the old control:
    ///  • The stage always shows the ENTIRE image (Uniform), so no part of a
    ///    picture or GIF can be hidden while editing.
    ///  • What a window will show is drawn as a movable frame over the whole
    ///    picture, computed with the same <see cref="BackgroundLayer"/> maths
    ///    the windows themselves use — the preview cannot disagree with the
    ///    result, which is why the old control kept "not working".
    ///  • GIFs are sized by their logical screen size from the file header,
    ///    so optimized GIFs with partial frames keep their bottom half.
    ///  • Fit mode and zoom-below-cover exist, so an image can be shown in
    ///    full with no cropping at all.
    /// Every change is written into the theme draft and reported through the
    /// changed callback, so other windows update live.
    /// </summary>
    public partial class BackgroundFocusWindow
    {
        // The two preview controls intentionally use a single static frame.
        // Do not let the base WpfUiWindow add another animated GIF decoder
        // behind this editor; the launch menu is the sole animation owner.
        protected override bool AnimateThemeBackground => false;

        private readonly LauncherTheme _theme;
        private readonly Action _changed;
        private readonly Size _imageSize;
        private bool _loading = true;
        private bool _dragging;
        private bool _isClosed;
        private double _aspect = 1000.0 / 580.0;

        public BackgroundFocusWindow(LauncherTheme theme, Action changed)
        {
            _theme = theme;
            _changed = changed;
            _imageSize = ThemeManager.GetImageLogicalSize(theme.BackgroundImage ?? "");

            InitializeComponent();

            PathText.Text = theme.BackgroundImage ?? "";
            Closed += (_, _) => _isClosed = true;
            LoadPreviewFrame();

            FitBox.SelectedIndex = String.Equals(theme.BackgroundFit, "Fit", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            AspectBox.SelectedIndex = 0;

            SyncControlsFromTheme();
            _loading = false;
            UpdateEverything();
        }

        /// <summary>
        /// Loads one bounded, frozen preview bitmap for both editor surfaces.
        /// The old code attached an XamlAnimatedGif decoder to each image here,
        /// in addition to the window background animator. A newly selected GIF
        /// could therefore start three independent decoders before the user
        /// pressed Back, bypassing the app-wide single-animation limit and
        /// keeping the Settings-to-menu transition busy. GIF animation belongs
        /// to the launch menu; the editor only needs a representative frame.
        /// </summary>
        private void LoadPreviewFrame()
        {
            string? path = _theme.BackgroundImage;
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            var worker = new Thread(() =>
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 1600;
                    bitmap.UriSource = new Uri(path, UriKind.Absolute);
                    bitmap.EndInit();
                    bitmap.Freeze();

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed)
                            return;

                        // Both controls share the same frozen image; neither
                        // creates a second decoder or retains a separate copy.
                        StageImage.Source = bitmap;
                        PreviewImage.Source = bitmap;
                    });
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("BackgroundFocusWindow::LoadPreviewFrame", ex.Message);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!_isClosed)
                            ImageInfoText.Text = "This image could not be previewed, but it is still saved with the theme.";
                    });
                }
            })
            {
                IsBackground = true,
                Name = "BuffStrap background preview"
            };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        // ------------------------------------------------------------ state

        private Enums.BackgroundFit Fit =>
            String.Equals(_theme.BackgroundFit, "Fit", StringComparison.OrdinalIgnoreCase)
                ? Enums.BackgroundFit.Fit
                : Enums.BackgroundFit.Cover;

        private void SyncControlsFromTheme()
        {
            ZoomSlider.Value = Math.Clamp(_theme.BackgroundZoom <= 0 ? 1 : _theme.BackgroundZoom, ZoomSlider.Minimum, ZoomSlider.Maximum);
            FocusXSlider.Value = Math.Clamp(_theme.BackgroundFocusX, 0, 1);
            FocusYSlider.Value = Math.Clamp(_theme.BackgroundFocusY, 0, 1);
        }

        private void UpdateEverything()
        {
            ZoomText.Text = $"{ZoomSlider.Value:0.00}×";
            FocusXText.Text = $"{(int)Math.Round(FocusXSlider.Value * 100)}%";
            FocusYText.Text = $"{(int)Math.Round(FocusYSlider.Value * 100)}%";

            ImageInfoText.Text = _imageSize.Width > 0
                ? $"{Path.GetFileName(_theme.BackgroundImage)} · {(int)_imageSize.Width}×{(int)_imageSize.Height}" +
                  (Fit == Enums.BackgroundFit.Fit ? " · whole image shown, nothing cropped" : " · frame shows the visible part")
                : Path.GetFileName(_theme.BackgroundImage) ?? "";

            // The preview is the BackgroundLayer itself, not a reimplementation.
            PreviewLayer.Fit = Fit;
            PreviewLayer.FocusX = _theme.BackgroundFocusX;
            PreviewLayer.FocusY = _theme.BackgroundFocusY;
            PreviewLayer.Zoom = Math.Clamp(_theme.BackgroundZoom <= 0 ? 1 : _theme.BackgroundZoom, 0.05, 8);
            PreviewLayer.ImageSize = _imageSize;
            PreviewLayer.Background = ThemeManager.WindowBackgroundBrush;
            PreviewLayer.InvalidateArrange();

            PositionViewportFrame();
        }

        /// <summary>The rectangle of the image (normalized 0..1) a window of the
        /// chosen aspect would display, via BackgroundLayer's own maths.</summary>
        private Rect VisibleImageRegion()
        {
            var rendered = BackgroundLayer.ComputeImageRect(
                new Size(_aspect, 1), _imageSize, Fit,
                _theme.BackgroundFocusX, _theme.BackgroundFocusY,
                Math.Clamp(_theme.BackgroundZoom <= 0 ? 1 : _theme.BackgroundZoom, 0.05, 8));

            if (rendered.IsEmpty)
                return new Rect(0, 0, 1, 1);

            double x = Math.Clamp(-rendered.X / rendered.Width, 0, 1);
            double y = Math.Clamp(-rendered.Y / rendered.Height, 0, 1);
            double width = Math.Clamp(_aspect / rendered.Width, 0, 1);
            double height = Math.Clamp(1 / rendered.Height, 0, 1);

            // Fit (or zoomed out) shows everything: the frame is the whole image.
            if (rendered.Width <= _aspect + 0.0001 && rendered.Height <= 1.0001
                && rendered.X >= -0.0001 && rendered.Y >= -0.0001)
                return new Rect(0, 0, 1, 1);

            return new Rect(x, y, width, height);
        }

        // ------------------------------------------------------------ stage

        /// <summary>Where the whole image sits inside the stage (Uniform fit).</summary>
        private Rect StageImageRect()
        {
            double stageWidth = Stage.ActualWidth;
            double stageHeight = Stage.ActualHeight;
            if (stageWidth <= 0 || stageHeight <= 0 || _imageSize.Width <= 0 || _imageSize.Height <= 0)
                return new Rect(0, 0, Math.Max(stageWidth, 0), Math.Max(stageHeight, 0));

            double scale = Math.Min(stageWidth / _imageSize.Width, stageHeight / _imageSize.Height);
            double width = _imageSize.Width * scale;
            double height = _imageSize.Height * scale;
            return new Rect((stageWidth - width) / 2, (stageHeight - height) / 2, width, height);
        }

        private void PositionViewportFrame()
        {
            var imageRect = StageImageRect();
            var region = VisibleImageRegion();

            double left = imageRect.X + region.X * imageRect.Width;
            double top = imageRect.Y + region.Y * imageRect.Height;
            double width = Math.Max(24, region.Width * imageRect.Width);
            double height = Math.Max(24, region.Height * imageRect.Height);

            Canvas.SetLeft(ViewportFrame, left);
            Canvas.SetTop(ViewportFrame, top);
            ViewportFrame.Width = width;
            ViewportFrame.Height = height;
        }

        private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => PositionViewportFrame();

        private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e) => ResizePreview();

        private void ResizePreview()
        {
            double width = PreviewHost.ActualWidth;
            if (width <= 0) return;
            PreviewLayer.Width = width;
            PreviewLayer.Height = Math.Clamp(width / _aspect, 40, 150);
            PreviewLayer.HorizontalAlignment = HorizontalAlignment.Center;
            PreviewLayer.VerticalAlignment = VerticalAlignment.Center;
        }

        private void Stage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            StageOverlay.CaptureMouse();
            MoveFocusTo(e.GetPosition(StageOverlay));
            e.Handled = true;
        }

        private void Stage_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging && e.LeftButton == MouseButtonState.Pressed)
                MoveFocusTo(e.GetPosition(StageOverlay));
        }

        private void Stage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            StageOverlay.ReleaseMouseCapture();
            e.Handled = true;
        }

        /// <summary>Dragging moves the visible frame's centre to the pointer,
        /// clamped so the frame never leaves the picture.</summary>
        private void MoveFocusTo(Point point)
        {
            var imageRect = StageImageRect();
            if (imageRect.Width <= 0 || imageRect.Height <= 0)
                return;

            double normalizedX = Math.Clamp((point.X - imageRect.X) / imageRect.Width, 0, 1);
            double normalizedY = Math.Clamp((point.Y - imageRect.Y) / imageRect.Height, 0, 1);

            var region = VisibleImageRegion();

            // In Fit mode the whole image is already visible; dragging adjusts
            // the focus point used when a narrower window crops by zoom.
            _theme.BackgroundFocusX = Math.Clamp(normalizedX, region.Width / 2, 1 - region.Width / 2);
            if (region.Width >= 1) _theme.BackgroundFocusX = normalizedX;
            _theme.BackgroundFocusY = Math.Clamp(normalizedY, region.Height / 2, 1 - region.Height / 2);
            if (region.Height >= 1) _theme.BackgroundFocusY = normalizedY;

            SyncControlsQuietly();
            Commit();
        }

        private void SyncControlsQuietly()
        {
            _loading = true;
            FocusXSlider.Value = _theme.BackgroundFocusX;
            FocusYSlider.Value = _theme.BackgroundFocusY;
            ZoomSlider.Value = Math.Clamp(_theme.BackgroundZoom <= 0 ? 1 : _theme.BackgroundZoom, ZoomSlider.Minimum, ZoomSlider.Maximum);
            _loading = false;
        }

        // ------------------------------------------------------------ controls

        private void Commit()
        {
            UpdateEverything();
            _changed();
        }

        private void FitBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            _theme.BackgroundFit = (FitBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Cover";
            Commit();
        }

        private void AspectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if ((AspectBox.SelectedItem as ComboBoxItem)?.Tag is not string tag)
                return;

            var parts = tag.Split('x');
            if (parts.Length == 2 && double.TryParse(parts[0], out double w) && double.TryParse(parts[1], out double h) && h > 0)
                _aspect = w / h;

            ResizePreview();
            if (!_loading)
                UpdateEverything();
        }

        private void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading || ZoomText is null) return;
            _theme.BackgroundZoom = e.NewValue;
            Commit();
        }

        private void FocusX_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading || FocusXText is null) return;
            _theme.BackgroundFocusX = e.NewValue;
            Commit();
        }

        private void FocusY_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading || FocusYText is null) return;
            _theme.BackgroundFocusY = e.NewValue;
            Commit();
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            _theme.BackgroundFit = "Fit";
            _theme.BackgroundZoom = 1;
            _theme.BackgroundFocusX = 0.5;
            _theme.BackgroundFocusY = 0.5;
            FitBox.SelectedIndex = 1;
            SyncControlsQuietly();
            Commit();
        }

        private void Centre_Click(object sender, RoutedEventArgs e)
        {
            _theme.BackgroundFocusX = 0.5;
            _theme.BackgroundFocusY = 0.5;
            SyncControlsQuietly();
            Commit();
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Close();
    }
}

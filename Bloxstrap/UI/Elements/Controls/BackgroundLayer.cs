using System.Windows;
using System.Windows.Controls;

namespace Bloxstrap.UI.Elements.Controls
{
    /// <summary>
    /// Arranges one background image inside a window without ever distorting it.
    ///
    /// This replaces the old approach of giving an <see cref="Image"/> an explicit
    /// pixel size plus a translate transform, which broke whenever the image's
    /// first decoded frame did not match the file's real dimensions (optimized
    /// GIFs store partial frames, so the bottom half of some GIFs vanished) and
    /// whenever the window and the preview disagreed about the crop maths.
    ///
    /// The maths here is the single source of truth, shared by every window and
    /// by the background image editor:
    ///   scale  = (Cover ? max(W/iw, H/ih) : min(W/iw, H/ih)) * Zoom
    ///   offset = clamp(centre - focus * rendered, min(0, W-rendered), max(0, W-rendered))
    /// With Zoom below the cover scale, or with Fit, the whole image stays
    /// visible and the backdrop brush shows around it instead of cropping.
    /// </summary>
    public class BackgroundLayer : Panel
    {
        public static readonly DependencyProperty FitProperty = DependencyProperty.Register(
            nameof(Fit), typeof(Enums.BackgroundFit), typeof(BackgroundLayer),
            new FrameworkPropertyMetadata(Enums.BackgroundFit.Cover, FrameworkPropertyMetadataOptions.AffectsArrange));

        public static readonly DependencyProperty FocusXProperty = DependencyProperty.Register(
            nameof(FocusX), typeof(double), typeof(BackgroundLayer),
            new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsArrange));

        public static readonly DependencyProperty FocusYProperty = DependencyProperty.Register(
            nameof(FocusY), typeof(double), typeof(BackgroundLayer),
            new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsArrange));

        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            nameof(Zoom), typeof(double), typeof(BackgroundLayer),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsArrange));

        /// <summary>The image's real (logical) size, which for a GIF is its screen
        /// size from the file header, not the size of any single frame.</summary>
        public static readonly DependencyProperty ImageSizeProperty = DependencyProperty.Register(
            nameof(ImageSize), typeof(Size), typeof(BackgroundLayer),
            new FrameworkPropertyMetadata(new Size(0, 0), FrameworkPropertyMetadataOptions.AffectsArrange));

        public Enums.BackgroundFit Fit
        {
            get => (Enums.BackgroundFit)GetValue(FitProperty);
            set => SetValue(FitProperty, value);
        }

        public double FocusX
        {
            get => (double)GetValue(FocusXProperty);
            set => SetValue(FocusXProperty, value);
        }

        public double FocusY
        {
            get => (double)GetValue(FocusYProperty);
            set => SetValue(FocusYProperty, value);
        }

        public double Zoom
        {
            get => (double)GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        public Size ImageSize
        {
            get => (Size)GetValue(ImageSizeProperty);
            set => SetValue(ImageSizeProperty, value);
        }

        public BackgroundLayer()
        {
            ClipToBounds = true;
            IsHitTestVisible = false;
        }

        /// <summary>The rectangle (in layer coordinates) the image occupies for a
        /// given available size. Exposed so the editor previews exactly what a
        /// window will draw, instead of reimplementing the maths.</summary>
        public static Rect ComputeImageRect(Size available, Size imageSize, Enums.BackgroundFit fit, double focusX, double focusY, double zoom)
        {
            if (available.Width <= 0 || available.Height <= 0)
                return Rect.Empty;

            double imageWidth = imageSize.Width > 0 ? imageSize.Width : available.Width;
            double imageHeight = imageSize.Height > 0 ? imageSize.Height : available.Height;

            double coverScale = Math.Max(available.Width / imageWidth, available.Height / imageHeight);
            double fitScale = Math.Min(available.Width / imageWidth, available.Height / imageHeight);
            double scale = (fit == Enums.BackgroundFit.Cover ? coverScale : fitScale) * Math.Clamp(zoom, 0.05, 8);

            double renderedWidth = imageWidth * scale;
            double renderedHeight = imageHeight * scale;

            double focusXClamped = Math.Clamp(focusX, 0, 1);
            double focusYClamped = Math.Clamp(focusY, 0, 1);

            double x = Math.Clamp(
                available.Width / 2 - focusXClamped * renderedWidth,
                Math.Min(0, available.Width - renderedWidth),
                Math.Max(0, available.Width - renderedWidth));
            double y = Math.Clamp(
                available.Height / 2 - focusYClamped * renderedHeight,
                Math.Min(0, available.Height - renderedHeight),
                Math.Max(0, available.Height - renderedHeight));

            return new Rect(x, y, renderedWidth, renderedHeight);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (UIElement child in InternalChildren)
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            return availableSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (UIElement child in InternalChildren)
            {
                Size imageSize = ImageSize;

                // A still image knows its own size even before the caller sets it.
                if ((imageSize.Width <= 0 || imageSize.Height <= 0) && child is Image image && image.Source is System.Windows.Media.Imaging.BitmapSource bitmap)
                    imageSize = new Size(bitmap.PixelWidth, bitmap.PixelHeight);

                child.Arrange(ComputeImageRect(finalSize, imageSize, Fit, FocusX, FocusY, Zoom));
            }

            return finalSize;
        }
    }
}

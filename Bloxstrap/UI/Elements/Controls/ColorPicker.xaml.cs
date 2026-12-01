using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Bloxstrap.UI.Elements.Controls
{
    /// <summary>
    /// A small colour picker in the launcher's own style: a saturation and
    /// brightness square, a hue bar, a hex box and a few ready made swatches.
    /// The Windows Forms colour dialog looked nothing like the rest of the app.
    /// </summary>
    public partial class ColorPicker : UserControl
    {
        public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
            nameof(SelectedColor), typeof(Color), typeof(ColorPicker),
            new PropertyMetadata(Color.FromRgb(0xA3, 0x4D, 0x54), OnColorPropertyChanged));

        public event EventHandler? ColorChanged;

        private double _hue;
        private double _saturation = 0.6;
        private double _brightness = 0.65;
        private bool _draggingSpectrum;
        private bool _draggingHue;
        private bool _updating;
        private DateTime _lastEmit = DateTime.MinValue;
        private double _paintedHue = Double.NaN;

        public ColorPicker()
        {
            InitializeComponent();
            BuildSwatches();
            Loaded += (_, _) => SyncFromColor(SelectedColor);
        }

        public Color SelectedColor
        {
            get => (Color)GetValue(ColorProperty);
            set => SetValue(ColorProperty, value);
        }

        private static void OnColorPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is ColorPicker picker && !picker._updating)
                picker.SyncFromColor((Color)e.NewValue);
        }

        private void BuildSwatches()
        {
            string[] colours =
            {
                "#A34D54", "#E33B5C", "#F0763A", "#F2C14E", "#4FB06B",
                "#3FA9B5", "#4C6FE3", "#8257E6", "#C455C9", "#8A8D96"
            };

            foreach (string hex in colours)
            {
                var colour = (Color)ColorConverter.ConvertFromString(hex);

                var button = new Border
                {
                    Width = 20,
                    Height = 20,
                    Margin = new Thickness(0, 0, 6, 6),
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(colour),
                    Cursor = Cursors.Hand,
                    ToolTip = hex.ToUpperInvariant()
                };

                button.MouseLeftButtonUp += (_, _) => SetColor(colour, raise: true);
                Swatches.Children.Add(button);
            }
        }

        private void SetColor(Color colour, bool raise)
        {
            _updating = true;
            SelectedColor = colour;
            _updating = false;

            SyncFromColor(colour);

            if (!raise)
                return;

            // Dragging fires dozens of times a second; the app only needs a few of
            // those to look live, and the rest just cost frames.
            var now = DateTime.UtcNow;
            if ((_draggingSpectrum || _draggingHue) && (now - _lastEmit).TotalMilliseconds < 30)
                return;

            Emit();
        }

        private void Emit()
        {
            _lastEmit = DateTime.UtcNow;
            ColorChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Pulls hue, saturation and brightness out of a colour and redraws.</summary>
        private void SyncFromColor(Color colour)
        {
            _hue = HueFromColor(colour);
            (_saturation, _brightness) = SaturationAndBrightness(colour);

            if (Double.IsNaN(_paintedHue) || Math.Abs(_paintedHue - _hue) > 0.01)
            {
                var hueBrush = new SolidColorBrush(ColorFromHsv(_hue, 1, 1));
                hueBrush.Freeze();
                HueLayer.Background = hueBrush;
                _paintedHue = _hue;
            }

            var previewBrush = new SolidColorBrush(colour);
            previewBrush.Freeze();
            Preview.Background = previewBrush;

            if (!HexBox.IsFocused)
                HexBox.Text = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";

            DrawCursor();
        }

        private void DrawCursor()
        {
            if (Spectrum.ActualWidth <= 0) return;

            double x = _saturation * Spectrum.ActualWidth;
            double y = (1 - _brightness) * Spectrum.ActualHeight;

            Canvas.SetLeft(CursorDot, Math.Clamp(x - CursorDot.Width / 2, 0, Spectrum.ActualWidth - CursorDot.Width));
            Canvas.SetTop(CursorDot, Math.Clamp(y - CursorDot.Height / 2, 0, Spectrum.ActualHeight - CursorDot.Height));
        }

        private void Pick(Point position, bool brightnessFromY)
        {
            double width = Math.Max(Spectrum.ActualWidth, 1);
            double height = Math.Max(Spectrum.ActualHeight, 1);

            _saturation = Math.Clamp(position.X / width, 0, 1);
            _brightness = Math.Clamp(brightnessFromY ? 1 - position.Y / height : _brightness, 0, 1);

            SetColor(ColorFromHsv(_hue, _saturation, _brightness), raise: true);
        }

        private void Spectrum_Down(object sender, MouseButtonEventArgs e)
        {
            _draggingSpectrum = true;
            Spectrum.CaptureMouse();
            Pick(e.GetPosition(Spectrum), brightnessFromY: true);
        }

        private void Spectrum_Move(object sender, MouseEventArgs e)
        {
            if (!_draggingSpectrum) return;
            Pick(e.GetPosition(Spectrum), brightnessFromY: true);
        }

        private void Spectrum_Up(object sender, MouseButtonEventArgs e)
        {
            bool wasDragging = _draggingSpectrum;
            _draggingSpectrum = false;
            Spectrum.ReleaseMouseCapture();

            if (wasDragging)
                Emit();
        }

        private void Spectrum_Leave(object sender, MouseEventArgs e)
        {
            _draggingSpectrum = false;
            if (Spectrum.IsMouseCaptured) Spectrum.ReleaseMouseCapture();
        }

        private void Hue_Down(object sender, MouseButtonEventArgs e)
        {
            _draggingHue = true;
            HueBar.CaptureMouse();
            PickHue(e.GetPosition(HueBar));
        }

        private void Hue_Move(object sender, MouseEventArgs e)
        {
            if (!_draggingHue) return;
            PickHue(e.GetPosition(HueBar));
        }

        private void Hue_Up(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingHue) return;
            _draggingHue = false;
            if (HueBar.IsMouseCaptured) HueBar.ReleaseMouseCapture();
            Emit();
        }

        private void Hue_Leave(object sender, MouseEventArgs e)
        {
            if (!_draggingHue) return;
            _draggingHue = false;
            if (HueBar.IsMouseCaptured) HueBar.ReleaseMouseCapture();
        }

        private void PickHue(Point position)
        {
            double width = Math.Max(HueBar.ActualWidth, 1);
            _hue = Math.Clamp(position.X / width, 0, 1) * 360;
            SetColor(ColorFromHsv(_hue, _saturation, _brightness), raise: true);
        }

        private void Hex_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ApplyHex();
        }

        private void Hex_LostFocus(object sender, RoutedEventArgs e) => ApplyHex();

        private void ApplyHex()
        {
            string text = HexBox.Text.Trim();

            if (!text.StartsWith('#'))
                text = "#" + text;

            if (text.Length == 7)
            {
                try
                {
                    var colour = (Color)ColorConverter.ConvertFromString(text);
                    SetColor(colour, raise: true);
                    return;
                }
                catch (Exception) { }
            }

            // Put the last good value back rather than leaving nonsense behind.
            SyncFromColor(SelectedColor);
        }

        private static Color ColorFromHsv(double hue, double saturation, double brightness)
        {
            hue = ((hue % 360) + 360) % 360;
            saturation = Math.Clamp(saturation, 0, 1);
            brightness = Math.Clamp(brightness, 0, 1);

            double c = brightness * saturation;
            double x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
            double m = brightness - c;

            (double r, double g, double b) = hue switch
            {
                < 60 => (c, x, 0.0),
                < 120 => (x, c, 0.0),
                < 180 => (0.0, c, x),
                < 240 => (0.0, x, c),
                < 300 => (x, 0.0, c),
                _ => (c, 0.0, x)
            };

            return Color.FromRgb(
                (byte)Math.Round((r + m) * 255),
                (byte)Math.Round((g + m) * 255),
                (byte)Math.Round((b + m) * 255));
        }

        private static (double Saturation, double Brightness) SaturationAndBrightness(Color colour)
        {
            double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));

            double brightness = max;
            double saturation = max <= 0 ? 0 : (max - min) / max;

            return (saturation, brightness);
        }

        private static double HueFromColor(Color colour)
        {
            double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;

            if (delta <= 0) return 0;

            double hue = max == r ? 60 * (((g - b) / delta) % 6)
                : max == g ? 60 * ((b - r) / delta + 2)
                : 60 * ((r - g) / delta + 4);

            return ((hue % 360) + 360) % 360;
        }
    }
}

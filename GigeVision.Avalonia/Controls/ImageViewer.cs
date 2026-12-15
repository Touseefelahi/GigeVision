using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using System.Windows.Input;

namespace GigeVision.Avalonia.Controls
{
    /// <summary>
    /// Image display for camera frames: mouse wheel zoom around the cursor, drag to pan, double click (or "Fit") to zoom to fit,
    /// keyboard + - 0 1, and a readout of the pixel under the mouse. Pixels are drawn sharp (no smoothing) when zoomed in.
    /// </summary>
    public class ImageViewer : Control
    {
        public static readonly StyledProperty<IImage?> SourceProperty =
            AvaloniaProperty.Register<ImageViewer, IImage?>(nameof(Source));

        public static readonly StyledProperty<double> ZoomProperty =
            AvaloniaProperty.Register<ImageViewer, double>(nameof(Zoom), 1.0, coerce: (_, value) => Math.Clamp(value, MinZoom, MaxZoom));

        public static readonly StyledProperty<bool> IsZoomToFitProperty =
            AvaloniaProperty.Register<ImageViewer, bool>(nameof(IsZoomToFit), true);

        public static readonly StyledProperty<bool> ShowOverlayProperty =
            AvaloniaProperty.Register<ImageViewer, bool>(nameof(ShowOverlay), true);

        public static readonly StyledProperty<IBrush?> BackgroundProperty =
            AvaloniaProperty.Register<ImageViewer, IBrush?>(nameof(Background), Brushes.Transparent);

        public static readonly StyledProperty<Func<int, int, string>?> PixelValueProviderProperty =
            AvaloniaProperty.Register<ImageViewer, Func<int, int, string>?>(nameof(PixelValueProvider));

        public static readonly DirectProperty<ImageViewer, PixelPoint?> PointerPixelProperty =
            AvaloniaProperty.RegisterDirect<ImageViewer, PixelPoint?>(nameof(PointerPixel), o => o.PointerPixel);

        public static readonly DirectProperty<ImageViewer, string> PositionTextProperty =
            AvaloniaProperty.RegisterDirect<ImageViewer, string>(nameof(PositionText), o => o.PositionText);

        public const double MinZoom = 0.02;
        public const double MaxZoom = 64;
        private const double ZoomStep = 1.25;

        private Vector offset;          // position of the image origin in control coordinates
        private Point? panStart;
        private Vector panStartOffset;
        private Point? lastPointer;
        private PixelPoint? pointerPixel;
        private string positionText = string.Empty;
        private Size lastImageSize;

        static ImageViewer()
        {
            AffectsRender<ImageViewer>(SourceProperty, ZoomProperty, ShowOverlayProperty, BackgroundProperty);
            FocusableProperty.OverrideDefaultValue<ImageViewer>(true);
            ClipToBoundsProperty.OverrideDefaultValue<ImageViewer>(true);
        }

        public ImageViewer()
        {
            ZoomInCommand = new RelayCommand(ZoomIn);
            ZoomOutCommand = new RelayCommand(ZoomOut);
            ZoomToFitCommand = new RelayCommand(ZoomToFit);
            ActualSizeCommand = new RelayCommand(ActualSize);
        }

        /// <summary>Image to show (a WriteableBitmap from <see cref="Imaging.FrameBitmapRenderer"/> for live video)</summary>
        public IImage? Source
        {
            get => GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        /// <summary>Scale: 1 = one image pixel per screen pixel</summary>
        public double Zoom
        {
            get => GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        /// <summary>True while the image follows the control size; any manual zoom or pan turns it off</summary>
        public bool IsZoomToFit
        {
            get => GetValue(IsZoomToFitProperty);
            set => SetValue(IsZoomToFitProperty, value);
        }

        /// <summary>Shows zoom and pixel readout at the bottom left</summary>
        public bool ShowOverlay
        {
            get => GetValue(ShowOverlayProperty);
            set => SetValue(ShowOverlayProperty, value);
        }

        public IBrush? Background
        {
            get => GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        /// <summary>Returns the value of an image pixel as text (raw camera value), shown with the mouse position</summary>
        public Func<int, int, string>? PixelValueProvider
        {
            get => GetValue(PixelValueProviderProperty);
            set => SetValue(PixelValueProviderProperty, value);
        }

        /// <summary>Image pixel under the mouse, null outside the image</summary>
        public PixelPoint? PointerPixel
        {
            get => pointerPixel;
            private set => SetAndRaise(PointerPixelProperty, ref pointerPixel, value);
        }

        /// <summary>"X 12  Y 40  Value 128" for the pixel under the mouse</summary>
        public string PositionText
        {
            get => positionText;
            private set => SetAndRaise(PositionTextProperty, ref positionText, value);
        }

        public ICommand ZoomInCommand { get; }

        public ICommand ZoomOutCommand { get; }

        public ICommand ZoomToFitCommand { get; }

        public ICommand ActualSizeCommand { get; }

        /// <summary>Zooms in around the centre of the view</summary>
        public void ZoomIn() => ZoomAround(ViewCentre, Zoom * ZoomStep);

        /// <summary>Zooms out around the centre of the view</summary>
        public void ZoomOut() => ZoomAround(ViewCentre, Zoom / ZoomStep);

        /// <summary>Fits the whole image in the view and keeps fitting when the view is resized</summary>
        public void ZoomToFit()
        {
            IsZoomToFit = true;
            Fit();
        }

        /// <summary>One image pixel per screen pixel, centred</summary>
        public void ActualSize()
        {
            IsZoomToFit = false;
            var size = ImageSize;
            SetCurrentValue(ZoomProperty, 1.0);
            offset = new Vector((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2);
            InvalidateVisual();
        }

        /// <summary>Converts a point of the control to image pixel coordinates</summary>
        public Point ToImage(Point point) => new((point.X - offset.X) / Zoom, (point.Y - offset.Y) / Zoom);

        /// <summary>Converts image pixel coordinates to a point of the control</summary>
        public Point FromImage(Point point) => new((point.X * Zoom) + offset.X, (point.Y * Zoom) + offset.Y);

        private Point ViewCentre => new(Bounds.Width / 2, Bounds.Height / 2);

        private Size ImageSize => Source?.Size ?? default;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SourceProperty)
            {
                var size = ImageSize;
                if (size != lastImageSize)
                {
                    lastImageSize = size;
                    if (IsZoomToFit) Fit();
                }
                UpdatePointerReadout();
            }
            else if (change.Property == IsZoomToFitProperty && IsZoomToFit)
            {
                Fit();
            }
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsZoomToFit)
            {
                Fit();
            }
            else
            {
                // Keep the same image point in the middle
                offset += new Vector((e.NewSize.Width - e.PreviousSize.Width) / 2, (e.NewSize.Height - e.PreviousSize.Height) / 2);
            }
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            if (Background != null)
            {
                context.FillRectangle(Background, bounds);
            }
            var source = Source;
            if (source != null)
            {
                var size = source.Size;
                var destination = new Rect(offset.X, offset.Y, size.Width * Zoom, size.Height * Zoom);
                var interpolation = Zoom >= 2 ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality;
                using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = interpolation }))
                {
                    context.DrawImage(source, new Rect(size), destination);
                }
                if (Zoom >= 24)
                {
                    DrawPixelGrid(context, size, bounds);
                }
            }
            if (ShowOverlay)
            {
                DrawOverlay(context, bounds);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            double factor = Math.Pow(ZoomStep, e.Delta.Y);
            ZoomAround(e.GetPosition(this), Zoom * factor);
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            var point = e.GetCurrentPoint(this);
            if (e.ClickCount == 2 && point.Properties.IsLeftButtonPressed)
            {
                ZoomToFit();
                e.Handled = true;
                return;
            }
            if (point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
            {
                panStart = point.Position;
                panStartOffset = offset;
                e.Pointer.Capture(this);
                Cursor = new Cursor(StandardCursorType.SizeAll);
                e.Handled = true;
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var position = e.GetPosition(this);
            lastPointer = position;
            if (panStart is Point start)
            {
                IsZoomToFit = false;
                offset = panStartOffset + (position - start);
                InvalidateVisual();
            }
            UpdatePointerReadout();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (panStart != null)
            {
                panStart = null;
                e.Pointer.Capture(null);
                Cursor = null;
            }
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            lastPointer = null;
            UpdatePointerReadout();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.Key)
            {
                case Key.Add:
                case Key.OemPlus:
                    ZoomIn();
                    break;
                case Key.Subtract:
                case Key.OemMinus:
                    ZoomOut();
                    break;
                case Key.D0:
                case Key.NumPad0:
                    ZoomToFit();
                    break;
                case Key.D1:
                case Key.NumPad1:
                    ActualSize();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private void ZoomAround(Point anchor, double newZoom)
        {
            newZoom = Math.Clamp(newZoom, MinZoom, MaxZoom);
            var imagePoint = ToImage(anchor);
            IsZoomToFit = false;
            SetCurrentValue(ZoomProperty, newZoom);
            offset = new Vector(anchor.X - (imagePoint.X * newZoom), anchor.Y - (imagePoint.Y * newZoom));
            InvalidateVisual();
            UpdatePointerReadout();
        }

        private void Fit()
        {
            var size = ImageSize;
            if (size.Width <= 0 || size.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            {
                return;
            }
            double zoom = Math.Clamp(Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height), MinZoom, MaxZoom);
            SetCurrentValue(ZoomProperty, zoom);
            offset = new Vector((Bounds.Width - (size.Width * zoom)) / 2, (Bounds.Height - (size.Height * zoom)) / 2);
            InvalidateVisual();
        }

        private void UpdatePointerReadout()
        {
            var size = ImageSize;
            if (lastPointer is not Point position || size.Width <= 0)
            {
                PointerPixel = null;
                PositionText = string.Empty;
                InvalidateVisual();
                return;
            }
            var imagePoint = ToImage(position);
            int x = (int)Math.Floor(imagePoint.X), y = (int)Math.Floor(imagePoint.Y);
            if (x < 0 || y < 0 || x >= size.Width || y >= size.Height)
            {
                PointerPixel = null;
                PositionText = string.Empty;
            }
            else
            {
                PointerPixel = new PixelPoint(x, y);
                string value = string.Empty;
                try
                {
                    value = PixelValueProvider?.Invoke(x, y) ?? string.Empty;
                }
                catch (Exception)
                {
                }
                PositionText = string.IsNullOrEmpty(value) ? $"X {x}  Y {y}" : $"X {x}  Y {y}  Value {value}";
            }
            InvalidateVisual();
        }

        private void DrawPixelGrid(DrawingContext context, Size size, Rect bounds)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), 1);
            var topLeft = ToImage(bounds.TopLeft);
            var bottomRight = ToImage(bounds.BottomRight);
            int x0 = Math.Max(0, (int)topLeft.X), x1 = Math.Min((int)size.Width, (int)bottomRight.X + 1);
            int y0 = Math.Max(0, (int)topLeft.Y), y1 = Math.Min((int)size.Height, (int)bottomRight.Y + 1);
            for (int x = x0; x <= x1; x++)
            {
                double sx = (x * Zoom) + offset.X;
                context.DrawLine(pen, new Point(sx, Math.Max(0, offset.Y + (y0 * Zoom))), new Point(sx, Math.Min(bounds.Height, offset.Y + (y1 * Zoom))));
            }
            for (int y = y0; y <= y1; y++)
            {
                double sy = (y * Zoom) + offset.Y;
                context.DrawLine(pen, new Point(Math.Max(0, offset.X + (x0 * Zoom)), sy), new Point(Math.Min(bounds.Width, offset.X + (x1 * Zoom)), sy));
            }
        }

        private void DrawOverlay(DrawingContext context, Rect bounds)
        {
            if (Source == null) return;
            string text = $"{Zoom * 100:0.#}%";
            if (!string.IsNullOrEmpty(PositionText))
            {
                text += "   " + PositionText;
            }
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
            var box = new Rect(6, bounds.Height - formatted.Height - 12, formatted.Width + 12, formatted.Height + 6);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), box, 4);
            context.DrawText(formatted, new Point(box.X + 6, box.Y + 3));
        }
    }
}

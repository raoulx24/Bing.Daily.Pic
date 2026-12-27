using BingDaily.App.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace BingDaily.App;

/// <summary>
/// An image that changes without a flash: the old picture stays until the new one is ready, but not longer than a moment,
/// because it would no longer fit the text next to it. Zooms with the wheel, a pinch or a double click, and moves by dragging.
/// </summary>
public sealed partial class SteadyImage : UserControl
{
    private const int FullWidth = 3840, FullHeight = 2160;

    public static readonly DependencyProperty UrlsProperty = DependencyProperty.Register(
        nameof(Urls), typeof(object), typeof(SteadyImage), new PropertyMetadata(null, (d, _) => ((SteadyImage)d).ShowPicture()));

    public static readonly DependencyProperty SharpUrlsProperty = DependencyProperty.Register(
        nameof(SharpUrls), typeof(object), typeof(SteadyImage), new PropertyMetadata(null, (d, _) => ((SteadyImage)d).Sharpen()));

    // The images are laid out at full size and scaled down to fit. Laid out at the size of the view,
    // they would also be decoded at that size, and be blurred when zoomed.
    private readonly Canvas _layers = new();
    private readonly CompositeTransform _transform = new();
    private readonly PictureZoom _zoom = new();
    private readonly ProgressRing _ring = new() { IsActive = false, Width = 40, Height = 40 };
    private readonly DispatcherTimer _patience = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Image? _shown;
    private Image? _coming;
    private bool _isSharpened;
    private Point? _draggedFrom;

    public SteadyImage()
    {
        _patience.Tick += (_, _) =>
        {
            _patience.Stop();
            Remove(ref _shown);
            _ring.IsActive = true;
        };
        _layers.RenderTransform = _transform;
        Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { _layers, _ring } };
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY | ManipulationModes.Scale;

        SizeChanged += (_, e) =>
        {
            Clip = new RectangleGeometry { Rect = new Rect(new Point(), e.NewSize) };
            UpdateSizes();
        };
        PointerWheelChanged += OnWheel;
        DoubleTapped += OnDoubleTapped;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) => _draggedFrom = null;
        ManipulationDelta += (_, e) =>
        {
            if (e.PointerDeviceType == PointerDeviceType.Mouse)
                return; // see OnPointerMoved
            _zoom.MoveBy(e.Delta.Translation.X, e.Delta.Translation.Y);
            ZoomTo(_zoom.Zoom * e.Delta.Scale, e.Position);
            e.Handled = true;
        };
    }

    /// <summary>A list of addresses, tried in order until one works.</summary>
    public object? Urls
    {
        get => GetValue(UrlsProperty);
        set => SetValue(UrlsProperty, value);
    }

    /// <summary>The same picture with more detail, loaded only when zooming in; empty when there is none.</summary>
    public object? SharpUrls
    {
        get => GetValue(SharpUrlsProperty);
        set => SetValue(SharpUrlsProperty, value);
    }

    public static readonly DependencyProperty PixelSizeProperty = DependencyProperty.Register(
        nameof(PixelSize), typeof(string), typeof(SteadyImage), new PropertyMetadata(""));

    /// <summary>The size of the image on screen, e.g. "1366 × 768"; empty while there is none.</summary>
    public string PixelSize
    {
        get => (string)GetValue(PixelSizeProperty);
        private set => SetValue(PixelSizeProperty, value);
    }

    private double PixelsPerUnit => XamlRoot?.RasterizationScale ?? 1;

    /// <summary>For the keyboard: zooms at the middle.</summary>
    public void ZoomBy(double factor) => ZoomTo(_zoom.Zoom * factor, new Point(ActualWidth / 2, ActualHeight / 2));

    public void ResetZoom()
    {
        _zoom.Reset();
        Draw();
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsHorizontalMouseWheel)
            return;
        ZoomTo(_zoom.Zoom * Math.Pow(1.2, point.Properties.MouseWheelDelta / 120.0), point.Position);
        e.Handled = true;
    }

    // The mouse is followed directly; touch goes through manipulation, which also knows pinching.
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && point.Properties.IsLeftButtonPressed && _zoom.IsZoomed && CapturePointer(e.Pointer))
            _draggedFrom = point.Position;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_draggedFrom is not { } from)
            return;
        var to = e.GetCurrentPoint(this).Position;
        _draggedFrom = to;
        _zoom.MoveBy(to.X - from.X, to.Y - from.Y);
        Draw();
    }

    /// <summary>Switches between the whole picture and its actual size, or twice as large when that would hardly differ.</summary>
    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_shown?.Source is not BitmapImage bitmap)
            return;
        var actual = _zoom.ActualSize(HasSharper ? FullWidth : bitmap.PixelWidth, PixelsPerUnit);
        ZoomTo(_zoom.IsZoomed ? 1 : actual > 1.2 ? actual : 2, e.GetPosition(this));
        e.Handled = true;
    }

    private void ZoomTo(double zoom, Point at)
    {
        if (_shown is null)
            return;
        _zoom.ZoomTo(zoom, at.X, at.Y);
        Draw();
        Sharpen();
    }

    private void UpdateSizes()
    {
        var (width, height) = (FullWidth / PixelsPerUnit, FullHeight / PixelsPerUnit);
        foreach (var image in _layers.Children.OfType<Image>())
            (image.Width, image.Height) = (width, height);
        _zoom.SetSizes(ActualWidth, ActualHeight, width, height);
        Draw();
    }

    private void Draw()
    {
        (_transform.ScaleX, _transform.ScaleY) = (_zoom.Scale, _zoom.Scale);
        (_transform.TranslateX, _transform.TranslateY) = (_zoom.X, _zoom.Y);
        ProtectedCursor = _zoom.IsZoomed ? InputSystemCursor.Create(InputSystemCursorShape.SizeAll) : null;
    }

    private void ShowPicture()
    {
        _isSharpened = false;
        PixelSize = "";
        ResetZoom();
        Load(Urls, 0);
    }

    private bool HasSharper => SharpUrls is IReadOnlyList<Uri> { Count: > 0 };

    private void Sharpen()
    {
        if (_isSharpened || !_zoom.IsZoomed || !HasSharper || _coming is not null)
            return;
        _isSharpened = true;
        Load(SharpUrls, 0, isSharper: true);
    }

    private void Load(object? value, int index, bool isSharper = false)
    {
        Remove(ref _coming);
        if (value is not IReadOnlyList<Uri> urls || index >= urls.Count)
        {
            if (isSharper)
                return; // what is there stays
            _patience.Stop();
            _ring.IsActive = false;
            Remove(ref _shown);
            return;
        }

        var bitmap = new BitmapImage();
        var image = _coming = new Image { Opacity = 0, Source = bitmap };
        bitmap.ImageOpened += (_, _) =>
        {
            if (_coming != image)
                return; // the user has moved on
            _patience.Stop();
            _ring.IsActive = false;
            if (isSharper && _shown?.Source is BitmapImage old && old.PixelWidth >= bitmap.PixelWidth)
            {
                Remove(ref _coming);
                return;
            }
            Remove(ref _shown);
            image.Opacity = 1;
            _shown = image;
            _coming = null;
            PixelSize = $"{bitmap.PixelWidth} × {bitmap.PixelHeight}";
            _zoom.SetPicture(Math.Max(1, bitmap.PixelWidth), Math.Max(1, bitmap.PixelHeight));
            Draw();
        };
        bitmap.ImageFailed += (_, _) =>
        {
            if (_coming == image)
                Load(value, index + 1, isSharper);
        };
        _layers.Children.Add(image);
        UpdateSizes();
        if (!isSharper)
        {
            if (_shown is not null)
                _patience.Start();
            else
                _ring.IsActive = true;
        }
        bitmap.UriSource = urls[index];
    }

    private void Remove(ref Image? image)
    {
        if (image is not null)
            _layers.Children.Remove(image);
        image = null;
    }
}

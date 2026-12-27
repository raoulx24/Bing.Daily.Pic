using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace BingDaily.App;

/// <summary>The left half of a new picture beside the right half of the known one that it looks like, to say at once whether they are the same.</summary>
public sealed partial class SimilarSplit
{
    public static readonly DependencyProperty UrlsProperty = DependencyProperty.Register(
        nameof(Urls), typeof(object), typeof(SimilarSplit), new PropertyMetadata(null, (d, e) => FallbackImage.SetUrls(((SimilarSplit)d).ThisImage, e.NewValue)));

    public static readonly DependencyProperty KnownUrlsProperty = DependencyProperty.Register(
        nameof(KnownUrls), typeof(object), typeof(SimilarSplit), new PropertyMetadata(null, (d, e) => FallbackImage.SetUrls(((SimilarSplit)d).KnownImage, e.NewValue)));

    public static readonly DependencyProperty KnownCaptionProperty = DependencyProperty.Register(
        nameof(KnownCaption), typeof(string), typeof(SimilarSplit), new PropertyMetadata("", (d, e) =>
            ToolTipService.SetToolTip(((SimilarSplit)d).KnownImage, e.NewValue)));

    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(object), typeof(SimilarSplit), new PropertyMetadata(null));

    public SimilarSplit() => InitializeComponent();

    /// <summary>The user said whether they are the same.</summary>
    public event EventHandler<bool>? Answered;

    public object? Urls
    {
        get => GetValue(UrlsProperty);
        set => SetValue(UrlsProperty, value);
    }

    public object? KnownUrls
    {
        get => GetValue(KnownUrlsProperty);
        set => SetValue(KnownUrlsProperty, value);
    }

    public string KnownCaption
    {
        get => (string)GetValue(KnownCaptionProperty);
        set => SetValue(KnownCaptionProperty, value);
    }

    /// <summary>The <see cref="PictureViewModel"/> that this is about.</summary>
    public object? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    /// <summary>Loads nothing while there is no question.</summary>
    public static object? UrlsIf(bool isAsking, IReadOnlyList<Uri> urls) => isAsking ? urls : null;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var (half, height) = (e.NewSize.Width / 2, e.NewSize.Height);
        ThisHalf.Clip = new RectangleGeometry { Rect = new Rect(0, 0, half, height) };
        KnownHalf.Clip = new RectangleGeometry { Rect = new Rect(half, 0, half, height) };
    }

    private void OnSameClick(object sender, RoutedEventArgs e) => Answered?.Invoke(this, true);

    private void OnDiffClick(object sender, RoutedEventArgs e) => Answered?.Invoke(this, false);

    private void OnLaterClick(object sender, RoutedEventArgs e) => (Picture as PictureViewModel)?.AskSimilar(isLater: true);
}

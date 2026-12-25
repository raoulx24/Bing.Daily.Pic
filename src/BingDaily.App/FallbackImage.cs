using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BingDaily.App;

/// <summary>Lets an Image try several addresses until one works: <c>local:FallbackImage.Urls="{x:Bind ...}"</c>.</summary>
public static class FallbackImage
{
    public static readonly DependencyProperty UrlsProperty = DependencyProperty.RegisterAttached(
        "Urls", typeof(object), typeof(FallbackImage), new PropertyMetadata(null, (d, e) => ShowNext((Image)d, e.NewValue, 0)));

    /// <summary>Decode to this width, to save memory when many large files are shown small. Changing it loads the picture again.</summary>
    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.RegisterAttached(
        "DecodeWidth", typeof(int), typeof(FallbackImage), new PropertyMetadata(0, (d, _) => ShowNext((Image)d, GetUrls((Image)d), 0)));

    public static object? GetUrls(Image image) => image.GetValue(UrlsProperty);
    public static void SetUrls(Image image, object? value) => image.SetValue(UrlsProperty, value);
    public static int GetDecodeWidth(Image image) => (int)image.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(Image image, int value) => image.SetValue(DecodeWidthProperty, value);

    private static void ShowNext(Image image, object? value, int index)
    {
        if (value is not IReadOnlyList<Uri> urls || index >= urls.Count)
        {
            image.Source = null;
            return;
        }

        var bitmap = new BitmapImage();
        if (GetDecodeWidth(image) is > 0 and var width)
        {
            bitmap.DecodePixelType = DecodePixelType.Logical;
            bitmap.DecodePixelWidth = width;
        }
        bitmap.ImageFailed += (_, _) =>
        {
            // Unless the element has moved on to another picture meanwhile.
            if (ReferenceEquals(image.Source, bitmap))
                ShowNext(image, value, index + 1);
        };
        image.Source = bitmap;
        bitmap.UriSource = urls[index];
    }
}

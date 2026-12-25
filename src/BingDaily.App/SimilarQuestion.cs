using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BingDaily.App;

/// <summary>Shows a picture and the known one that it looks like.</summary>
public static class SimilarQuestion
{
    /// <returns>Whether they are the same, or null when the user leaves that open.</returns>
    public static async Task<bool?> AskAsync(XamlRoot root, PictureViewModel picture)
    {
        if (!picture.HasSimilar)
            return null;
        var pictures = new StackPanel { Spacing = 12 };
        pictures.Children.Add(Labelled("This one: " + picture.Caption, picture.CardUrls));
        pictures.Children.Add(Labelled("Known: " + picture.SimilarCaption, picture.SimilarUrls));
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Is this the same picture?",
            Content = new ScrollViewer { Content = pictures },
            PrimaryButtonText = "Same",
            SecondaryButtonText = "Different",
            CloseButtonText = "Decide later",
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => true,
            ContentDialogResult.Secondary => false,
            _ => null,
        };
    }

    private static StackPanel Labelled(string text, IReadOnlyList<Uri> urls)
    {
        var image = new Image { Height = 260, Stretch = Stretch.Uniform };
        FallbackImage.SetUrls(image, urls);
        return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, image } };
    }
}

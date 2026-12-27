using Microsoft.UI.Xaml;

namespace BingDaily.App;

/// <summary>A sign for one picture: filled when it is in the collection, crossed when rejected, otherwise hollow.</summary>
public sealed partial class PictureDot
{
    public static readonly DependencyProperty IsOwnedProperty = DependencyProperty.Register(
        nameof(IsOwned), typeof(bool), typeof(PictureDot), new PropertyMetadata(false, (d, _) => ((PictureDot)d).Bindings.Update()));

    public static readonly DependencyProperty IsRejectedProperty = DependencyProperty.Register(
        nameof(IsRejected), typeof(bool), typeof(PictureDot), new PropertyMetadata(false, (d, _) => ((PictureDot)d).Bindings.Update()));

    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.Register(
        nameof(IsCurrent), typeof(bool), typeof(PictureDot), new PropertyMetadata(false, (d, _) => ((PictureDot)d).Bindings.Update()));

    public PictureDot() => InitializeComponent();

    public bool IsOwned
    {
        get => (bool)GetValue(IsOwnedProperty);
        set => SetValue(IsOwnedProperty, value);
    }

    public bool IsRejected
    {
        get => (bool)GetValue(IsRejectedProperty);
        set => SetValue(IsRejectedProperty, value);
    }

    /// <summary>The picture of the chosen country; it gets a line below.</summary>
    public bool IsCurrent
    {
        get => (bool)GetValue(IsCurrentProperty);
        set => SetValue(IsCurrentProperty, value);
    }

    public bool IsMissing => !IsOwned && !IsRejected;
}

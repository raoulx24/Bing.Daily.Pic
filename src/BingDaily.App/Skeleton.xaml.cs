using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BingDaily.App;

/// <summary>Grey lines where text is about to appear.</summary>
public sealed partial class Skeleton
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(Skeleton), new PropertyMetadata(false, (d, _) => ((Skeleton)d).Update()));

    public Skeleton()
    {
        InitializeComponent();
        Update();
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private void Update()
    {
        Pulse.Stop();
        Visibility = Show.If(IsActive);
        if (IsActive)
            Pulse.Begin();
    }
}

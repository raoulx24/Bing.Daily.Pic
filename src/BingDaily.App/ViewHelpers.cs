using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace BingDaily.App;

/// <summary>For visibility bindings in XAML.</summary>
public static class Show
{
    public static Visibility If(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility IfNot(bool value) => If(!value);
    public static Visibility IfText(string text) => If(!string.IsNullOrEmpty(text));
}

public static class Columns
{
    /// <summary>A row is laid out in slightly less space than its list says it has (measured: 1 to 2 pixels less).</summary>
    private const int SparePixels = 4;

    /// <summary>
    /// The width of each of some equal columns. Windows rounds it to whole pixels of the screen, so it has to be that already:
    /// rounded up, the last column would no longer fit.
    /// </summary>
    public static double GetWidth(UIElement element, double available, int count)
    {
        var scale = element.XamlRoot?.RasterizationScale ?? 1;
        return Math.Floor((available * scale - SparePixels) / count) / scale;
    }
}

public static class Keys
{
    public static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    public static bool HasModifier => IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu) || IsDown(VirtualKey.Shift);
}

/// <summary>Keys only reach a page while the focus is somewhere on it.</summary>
public static class PageFocus
{
    /// <summary>A click beside the buttons takes the focus away from the page; this gives it back.</summary>
    public static void KeepOn(Control page) => page.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => page.DispatcherQueue.TryEnqueue(() =>
    {
        if (page.Visibility == Visibility.Visible && page.IsEnabled && !HasOpenList(page) && !IsWithin(page))
            page.Focus(FocusState.Programmatic);
    })), handledEventsToo: true);

    public static bool IsWithin(Control page)
    {
        var focused = FocusManager.GetFocusedElement(page.XamlRoot) as DependencyObject;
        while (focused is not null && focused != page)
            focused = VisualTreeHelper.GetParent(focused);
        return focused is not null;
    }

    private static bool HasOpenList(Control page) => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot).Any(p => p.Child is not ToolTip);
}

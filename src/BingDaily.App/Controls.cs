using System.Runtime.InteropServices;
using System.Windows.Input;
using BingDaily.App.ViewModels;
using BingDaily.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace BingDaily.App;

/// <summary>Country tags, side by side and wrapping to the next line when needed.</summary>
public sealed partial class CountryTags : Panel
{
    private const double Gap = 4;

    public static readonly DependencyProperty CountriesProperty = DependencyProperty.Register(
        nameof(Countries), typeof(object), typeof(CountryTags), new PropertyMetadata(null, (d, _) => ((CountryTags)d).CreateTags()));

    /// <summary>A list of markets.</summary>
    public object? Countries
    {
        get => GetValue(CountriesProperty);
        set => SetValue(CountriesProperty, value);
    }

    public static readonly DependencyProperty HighlightedProperty = DependencyProperty.Register(
        nameof(Highlighted), typeof(object), typeof(CountryTags), new PropertyMetadata(null, (d, _) => ((CountryTags)d).CreateTags()));

    /// <summary>The market whose tag stands out, if it is among them.</summary>
    public object? Highlighted
    {
        get => GetValue(HighlightedProperty);
        set => SetValue(HighlightedProperty, value);
    }

    private void CreateTags()
    {
        Children.Clear();
        foreach (var market in Countries as IEnumerable<Market> ?? [])
        {
            var text = new TextBlock { Text = market.Code, Style = (Style)Application.Current.Resources["TagTextStyle"] };
            var tag = new Border { Style = (Style)Application.Current.Resources["TagStyle"], Child = text };
            if (market.Equals(Highlighted))
            {
                tag.Background = tag.BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                text.Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
            }
            ToolTipService.SetToolTip(tag, market.Name);
            Children.Add(tag);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Place(availableSize.Width, null);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, (child, place) => child.Arrange(place));
        return finalSize;
    }

    private Size Place(double width, Action<UIElement, Rect>? place)
    {
        double x = 0, y = 0, lineHeight = 0, widest = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width + 1) // the given width may have been rounded down
            {
                x = 0;
                y += lineHeight + Gap;
                lineHeight = 0;
            }
            place?.Invoke(child, new Rect(x, y, size.Width, size.Height));
            x += size.Width + Gap;
            widest = Math.Max(widest, x - Gap);
            lineHeight = Math.Max(lineHeight, size.Height);
        }
        return new Size(widest, y + lineHeight);
    }
}

/// <summary>Shows in which size pictures are saved, and lets one choose the other.</summary>
public sealed partial class SaveSizeButton : UserControl
{
    private readonly DropDownButton _button = new();
    private readonly List<(SaveSize Size, RadioMenuFlyoutItem Item)> _items = [];
    private SaveSizeViewModel? _choice;

    public SaveSizeButton()
    {
        var menu = new MenuFlyout();
        foreach (var size in Enum.GetValues<SaveSize>())
        {
            var item = new RadioMenuFlyoutItem { Text = SaveSizeViewModel.GetText(size) + (size == SaveSize.FourK ? " (about 10 times larger files)" : ""), GroupName = "SaveSize" };
            item.Click += (_, _) => _choice?.Size = size;
            _items.Add((size, item));
            menu.Items.Add(item);
        }
        _button.Flyout = menu;
        Content = _button;
        IsTabStop = false;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public SaveSizeViewModel? Choice
    {
        get => _choice;
        set
        {
            _choice?.PropertyChanged -= OnChanged;
            _choice = value;
            _choice?.PropertyChanged += OnChanged;
            Update();
        }
    }

    private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        if (_choice is not { } choice)
            return;
        _button.Content = choice.Text;
        foreach (var (size, item) in _items)
            item.IsChecked = size == choice.Size;
        ToolTipService.SetToolTip(_button, "Size to save in");
        AutomationProperties.SetName(_button, "Size to save in: " + choice.Text);
    }
}

/// <summary>"Save 1080p": saves in the chosen size, and its arrow lets one choose the other.</summary>
public sealed partial class SaveButton : UserControl
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(SaveButton), new PropertyMetadata(null, (d, e) => ((SaveButton)d)._button.Command = (ICommand?)e.NewValue));

    private readonly SplitButton _button = new();
    private readonly List<(SaveSize Size, RadioMenuFlyoutItem Item)> _items = [];

    public SaveButton()
    {
        var menu = new MenuFlyout();
        foreach (var size in Enum.GetValues<SaveSize>())
        {
            // No group name: every card has its own menu, and a group would be shared by them all.
            var item = new RadioMenuFlyoutItem { Text = SaveSizeViewModel.GetText(size) + (size == SaveSize.FourK ? " (about 10 times larger files)" : "") };
            item.GroupName = Guid.NewGuid().ToString();
            item.Click += (_, _) =>
            {
                Choice?.Size = size;
                Update(); // clicking the chosen one must not switch it off
            };
            _items.Add((size, item));
            menu.Items.Add(item);
        }
        _button.Flyout = menu;
        Content = _button;
        IsTabStop = false;
        VerticalAlignment = VerticalAlignment.Center;
        // Only while on screen: the choice outlives the cards.
        Loaded += (_, _) =>
        {
            Choice?.PropertyChanged -= OnChanged;
            Choice?.PropertyChanged += OnChanged;
            Update();
        };
        Unloaded += (_, _) => Choice?.PropertyChanged -= OnChanged;
    }

    /// <summary>The one choice of the app; set before any screen is made.</summary>
    public static SaveSizeViewModel? Choice { get; set; }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        if (Choice is not { } choice)
            return;
        _button.Content = "Save " + choice.Text;
        foreach (var (size, item) in _items)
            item.IsChecked = size == choice.Size;
        AutomationProperties.SetName(_button, "Save " + choice.Text);
    }
}

/// <summary>A small button that copies the text it stands next to; hidden when there is none.</summary>
public sealed partial class CopyButton : UserControl
{
    private const string CopyGlyph = "\uE8C8", DoneGlyph = "\uE73E";

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CopyButton), new PropertyMetadata("", (d, _) => ((CopyButton)d).Update()));

    private readonly FontIcon _icon = new() { Glyph = CopyGlyph, FontSize = 12 };
    private readonly Button _button;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    public CopyButton()
    {
        _button = new Button { Content = _icon, Style = (Style)Application.Current.Resources["CopyButtonStyle"] };
        _button.Click += (_, _) => Copy();
        _timer.Tick += (_, _) => Update();
        Content = _button;
        IsTabStop = false;
        VerticalAlignment = VerticalAlignment.Center;
        Update();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>What it copies, for the tooltip and screen readers, e.g. "caption".</summary>
    public string What { get; set; } = "text";

    private void Update()
    {
        _timer.Stop();
        _icon.Glyph = CopyGlyph;
        Visibility = Show.IfText(Text);
        SetHint("Copy " + What);
    }

    private void Copy()
    {
        try
        {
            var data = new DataPackage();
            data.SetText(Text);
            Clipboard.SetContent(data);
            Clipboard.Flush(); // so that it is still there after closing the app
        }
        catch (COMException)
        {
            SetHint("Another app is using the clipboard, try again");
            return;
        }
        _icon.Glyph = DoneGlyph;
        SetHint("Copied");
        _timer.Start();
    }

    private void SetHint(string hint)
    {
        ToolTipService.SetToolTip(_button, hint);
        AutomationProperties.SetName(_button, hint);
    }
}

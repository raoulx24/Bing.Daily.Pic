using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace BingDaily.App;

/// <summary>A vertical slider through the months of a list, with the years beside it. In the order of the list, its start at the top.</summary>
public sealed partial class Timeline : UserControl
{
    private const double ThumbSize = 20, MinLabelGap = 20;

    /// <summary>With fewer months than this, they are named themselves instead of the years.</summary>
    private const int FewMonths = 25;

    public static readonly DependencyProperty PeriodsProperty = DependencyProperty.Register(
        nameof(Periods), typeof(object), typeof(Timeline), new PropertyMetadata(null, (d, _) => ((Timeline)d).ShowPeriods()));

    private readonly Slider _slider = new()
    {
        Orientation = Orientation.Vertical, IsDirectionReversed = true, StepFrequency = 1, SmallChange = 1, LargeChange = 12, Minimum = 0,
        VerticalAlignment = VerticalAlignment.Stretch,
    };
    private readonly Canvas _labels = new() { Width = 64 };
    private IReadOnlyList<Period> _periods = [];
    private bool _isShowing;

    public Timeline()
    {
        var panel = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(_labels, 1);
        panel.Children.Add(_slider);
        panel.Children.Add(_labels);
        Content = panel;
        IsTabStop = false;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(_slider, "Month");
        _slider.ThumbToolTipValueConverter = new PeriodText(this);
        _slider.ValueChanged += (_, e) =>
        {
            if (!_isShowing && (int)e.NewValue is var i && i < _periods.Count)
                PeriodChosen?.Invoke(_periods[i]);
        };
        _labels.SizeChanged += (_, _) => PlaceLabels();
    }

    /// <summary>A list of <see cref="Period"/>.</summary>
    public object? Periods
    {
        get => GetValue(PeriodsProperty);
        set => SetValue(PeriodsProperty, value);
    }

    public event Action<Period>? PeriodChosen;

    /// <summary>Moves to the month of the picture at this place in the list, without choosing it.</summary>
    public void Show(int pictureIndex)
    {
        for (var i = _periods.Count - 1; i >= 0; i--)
        {
            if (_periods[i].First > pictureIndex)
                continue;
            SetValue(i);
            return;
        }
    }

    private void SetValue(int value)
    {
        _isShowing = true;
        _slider.Value = value;
        _isShowing = false;
    }

    private void ShowPeriods()
    {
        _periods = Periods as IReadOnlyList<Period> ?? [];
        _isShowing = true; // a lower maximum may change the value
        _slider.Maximum = Math.Max(1, _periods.Count - 1);
        _isShowing = false;
        SetValue(0);
        Visibility = BingDaily.App.Show.If(_periods.Count > 1);
        PlaceLabels();
    }

    private void PlaceLabels()
    {
        _labels.Children.Clear();
        if (_periods.Count < 2 || _labels.ActualHeight <= ThumbSize)
            return;
        var namesMonths = _periods.Count < FewMonths;
        var last = double.NegativeInfinity;
        for (var i = 0; i < _periods.Count; i++)
        {
            if (!namesMonths && i > 0 && _periods[i].Month.Year == _periods[i - 1].Month.Year)
                continue;
            var y = ThumbSize / 2 + (_labels.ActualHeight - ThumbSize) * i / (_periods.Count - 1);
            if (y - last < MinLabelGap)
                continue;
            last = y;

            var index = i;
            var label = new TextBlock
            {
                Text = _periods[i].Month.ToString(namesMonths ? "MMM yyyy" : "yyyy", System.Globalization.CultureInfo.InvariantCulture),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            label.Tapped += (_, _) => _slider.Value = index;
            Canvas.SetLeft(label, 8);
            Canvas.SetTop(label, y - 8);
            _labels.Children.Add(label);
        }
    }

    /// <summary>For the bubble beside the thumb while dragging, e.g. "June 2021".</summary>
    private sealed partial class PeriodText(Timeline timeline) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            System.Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) is var i && i >= 0 && i < timeline._periods.Count ? timeline._periods[i].Text : "";

        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }
}

using System.Globalization;
using BingDaily.App.ViewModels;
using BingDaily.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BingDaily.App;

/// <summary>The view of <see cref="ArchiveScreenViewModel"/>. Choosing a day opens it with all countries.</summary>
public sealed partial class ArchiveScreen
{
    private const double MinRowHeight = 90;

    private DateOnly? _current; // the day that has, or should have, the focus

    public ArchiveScreenViewModel ViewModel { get; }

    public event Action<DateOnly>? DayRequested;
    public event Action? DownloadRequested;

    public ArchiveScreen(ArchiveScreenViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        PageFocus.KeepOn(this);

        var names = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames;
        for (var i = 0; i < 7; i++)
        {
            var name = new TextBlock { Text = names[(7 - i) % 7], Margin = new Thickness(8, 0, 0, 4) };
            Grid.SetColumn(name, i);
            Weekdays.Children.Add(name);
        }

        foreach (var year in viewModel.Years)
            YearBox.Items.Add(year.ToString(CultureInfo.InvariantCulture));
        foreach (var country in viewModel.Countries)
            CountryBox.Items.Add(country);
        ShowChoices();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(viewModel.Year) or nameof(viewModel.Country))
                ShowChoices();
        };
        viewModel.Cells.CollectionChanged += (_, e) =>
        {
            SizeCells();
            // While a month loads its cells are replaced, and with them the one that has the focus.
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset && FocusedDate is { } date)
            {
                _current = date;
                FocusDays();
            }
        };
    }

    /// <summary>Green for what is in the collection, amber for days with nothing, grey for the rest.</summary>
    public static Brush MarkBrush(bool isOwned, bool hasNothing) => (Brush)Application.Current.Resources[
        isOwned ? "SystemFillColorSuccessBrush" : hasNothing ? "SystemFillColorCautionBrush" : "SystemFillColorNeutralBrush"];

    private void ShowChoices()
    {
        YearBox.SelectedItem = ViewModel.Year.ToString(CultureInfo.InvariantCulture);
        CountryBox.SelectedItem = ViewModel.Country;
    }

    private async void OnYearChosen(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.Month != default && YearBox.SelectedItem is string year)
            await ViewModel.ChooseYearAsync(int.Parse(year, CultureInfo.InvariantCulture));
    }

    private async void OnCountryChosen(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.Month != default && CountryBox.SelectedItem is Market country)
            await ViewModel.ChooseCountryAsync(country);
    }

    private void OnDayClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ArchiveDayViewModel { Date: { } date })
        {
            _current = date;
            DayRequested?.Invoke(date);
        }
    }

    private void OnDownloadClick(object sender, RoutedEventArgs e) => DownloadRequested?.Invoke();

    private void OnDropDownClosed(object? sender, object e) => FocusDays();

    // ---- Keyboard: from day to day, also into the months before and after

    private DateOnly? FocusedDate => ((FocusManager.GetFocusedElement(XamlRoot) as GridViewItem)?.Content as ArchiveDayViewModel)?.Date;

    /// <summary>Takes the focus, and gives it to the current day as soon as that is there.</summary>
    public void FocusDays()
    {
        Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), this) && _current is { } date)
                FocusDay(date);
        });
    }

    private void FocusDay(DateOnly date)
    {
        _current = date;
        if (ViewModel.Cells.FirstOrDefault(c => c.Date == date) is not { } cell)
            return;
        Calendar.ScrollIntoView(cell);
        Calendar.UpdateLayout();
        (Calendar.ContainerFromItem(cell) as Control)?.Focus(FocusState.Programmatic); // shows a box only after a key, not after a click
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Keys.HasModifier || e.OriginalSource is ComboBox or ComboBoxItem || ViewModel.Month == default)
            return;
        switch (e.Key) // left and up are newer, as the days are laid out
        {
            case VirtualKey.Left:
                Move(d => d.AddDays(1));
                break;
            case VirtualKey.Right:
                Move(d => d.AddDays(-1));
                break;
            case VirtualKey.Up:
                Move(d => d.AddDays(7));
                break;
            case VirtualKey.Down:
                Move(d => d.AddDays(-7));
                break;
            case VirtualKey.PageUp:
                Move(d => d.AddMonths(1), always: true);
                break;
            case VirtualKey.PageDown:
                Move(d => d.AddMonths(-1), always: true);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private async void Move(Func<DateOnly, DateOnly> step, bool always = false)
    {
        var isShown = _current is { } known && known.Year == ViewModel.Month.Year && known.Month == ViewModel.Month.Month;
        var from = FocusedDate ?? (isShown ? _current : null);
        if (from is null && !always)
        {
            FocusDay(ViewModel.DefaultDay);
            return;
        }

        var to = ViewModel.Limit(step(from ?? ViewModel.DefaultDay));
        if (to.Year == ViewModel.Month.Year && to.Month == ViewModel.Month.Month)
        {
            FocusDay(to);
            return;
        }
        Focus(FocusState.Programmatic); // the day that has it is about to go
        _current = to;
        var loading = ViewModel.ShowMonthAsync(to);
        FocusDays();
        await loading;
    }

    /// <summary>The cells before the last day of the month are only there to fill the week.</summary>
    private void OnContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs e) =>
        e.ItemContainer.IsEnabled = e.Item is ArchiveDayViewModel { IsInMonth: true };

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => SizeCells();

    /// <summary>The whole month fits the window, unless that is very low.</summary>
    private void SizeCells()
    {
        if (Calendar.ItemsPanelRoot is not ItemsWrapGrid panel || ViewModel.Cells.Count == 0 || Calendar.ActualWidth <= 0)
            return;
        var rows = (ViewModel.Cells.Count + 6) / 7;
        panel.ItemWidth = Math.Max(40, Columns.GetWidth(this, Calendar.ActualWidth - Calendar.Padding.Left - Calendar.Padding.Right, 7));
        panel.ItemHeight = Math.Max(MinRowHeight, Math.Floor((Calendar.ActualHeight - Calendar.Padding.Bottom) / rows));
        Weekdays.Width = panel.ItemWidth * 7;
    }
}

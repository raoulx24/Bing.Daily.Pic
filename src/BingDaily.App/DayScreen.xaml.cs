using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace BingDaily.App;

/// <summary>The view of <see cref="DayScreenViewModel"/>: only sizing, keyboard and the comparison dialog live here.</summary>
public sealed partial class DayScreen
{
    private const double MinCardWidth = 560, CardTextHeight = 100, CardMargin = 8, ScrollBarWidth = 16;

    private readonly PictureViewer _viewer;
    private bool _isViewing;

    public DayScreenViewModel ViewModel { get; }

    /// <summary>Opened from another screen, to which it leads back, instead of being the daily screen itself.</summary>
    public bool IsDetail { get; }

    public event Action? BackRequested;

    public DayScreen(DayScreenViewModel viewModel, PictureViewer viewer, SaveSizeViewModel saveSize, bool isDetail = false)
    {
        IsDetail = isDetail;
        ViewModel = viewModel;
        _viewer = viewer;
        InitializeComponent();
        SaveSize.Choice = saveSize;
        PageFocus.KeepOn(this);
        DayPicker.MinDate = ToOffset(DayScreenViewModel.FirstDay);
        ViewModel.Pictures.CollectionChanged += (_, _) =>
        {
            if (_isViewing)
                _viewer.Close();
            SizeCards();
        };
        ViewModel.PropertyChanged += (_, e) =>
        {
            // In a narrow window not all recent days fit.
            if (e.PropertyName == nameof(ViewModel.Date) && ViewModel.RecentDays.FirstOrDefault(d => d.Date == ViewModel.Date) is { } day)
                (DayStrip.TryGetElement(ViewModel.RecentDays.IndexOf(day)) as FrameworkElement)?.StartBringIntoView();
        };
    }

    // ---- Sizing: as many columns as leave the pictures big, and never taller than the window

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e) => SizeCards();

    private void SizeCards()
    {
        if (PictureGrid.ItemsPanelRoot is not ItemsWrapGrid panel || ViewModel.Pictures.Count == 0)
            return;
        var width = PictureGrid.ActualWidth - PictureGrid.Padding.Left - PictureGrid.Padding.Right - ScrollBarWidth;
        var height = PictureGrid.ActualHeight - PictureGrid.Padding.Bottom;
        if (width <= 0 || height <= 0)
            return;

        var columns = Math.Clamp((int)(width / MinCardWidth), 1, Math.Min(3, ViewModel.Pictures.Count));
        var cardWidth = width / columns;
        var pictureHeight = Math.Min((cardWidth - CardMargin) * 9 / 16, Math.Max(200, height - CardTextHeight - CardMargin));
        panel.ItemWidth = Math.Floor(cardWidth);
        panel.ItemHeight = Math.Floor(pictureHeight + CardTextHeight + CardMargin);
    }

    // ---- Choosing a day

    private void OnBackClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private async void OnDayClick(object sender, RoutedEventArgs e)
    {
        var button = (ToggleButton)sender;
        var day = (DayTabViewModel)button.Tag;
        button.IsChecked = true; // clicking the current day must not switch it off
        Focus(FocusState.Programmatic); // for the arrow keys
        await ViewModel.GoToAsync(day.Date);
        button.IsChecked = day.IsCurrent;
    }

    private async void OnDayPicked(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs e)
    {
        if (e.NewDate is not { } date)
            return;
        sender.Date = null; // the title shows the day; this is only for jumping
        Focus(FocusState.Programmatic);
        await ViewModel.GoToAsync(DateOnly.FromDateTime(date.LocalDateTime));
    }

    private void OnTodayShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (!IsDetail)
            ViewModel.GoToTodayCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>Left and right go through the days, in the order of the strip; up and down through the pictures of the day.</summary>
    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Keys.HasModifier)
            return;
        switch (e.Key)
        {
            case VirtualKey.Left:
                GoTo(ViewModel.NextDayCommand);
                break;
            case VirtualKey.Right:
                GoTo(ViewModel.PreviousDayCommand);
                break;
            case VirtualKey.Up:
                MoveToPicture(-1);
                break;
            case VirtualKey.Down:
                MoveToPicture(1);
                break;
            case VirtualKey.Enter or VirtualKey.Space when ReferenceEquals(e.OriginalSource, this) && ViewModel.Pictures.Count > 0:
                OpenPreview(ViewModel.Pictures[0]);
                break;
            default:
                return;
        }
        e.Handled = true;

        void GoTo(System.Windows.Input.ICommand command)
        {
            if (!command.CanExecute(null))
                return;
            Focus(FocusState.Programmatic); // the picture that has it is about to go
            command.Execute(null);
        }
    }

    private void MoveToPicture(int step)
    {
        if (ViewModel.Pictures.Count == 0)
            return;
        var current = (FocusManager.GetFocusedElement(XamlRoot) as GridViewItem)?.Content is PictureViewModel focused ? ViewModel.Pictures.IndexOf(focused) : -1;
        FocusPicture(ViewModel.Pictures[current < 0 ? 0 : Math.Clamp(current + step, 0, ViewModel.Pictures.Count - 1)]);
    }

    private void FocusPicture(PictureViewModel picture)
    {
        PictureGrid.SelectedItem = picture;
        PictureGrid.ScrollIntoView(picture);
        PictureGrid.UpdateLayout();
        (PictureGrid.ContainerFromItem(picture) as Control)?.Focus(FocusState.Programmatic); // shows a box only after a key, not after a click
    }

    private static DateTimeOffset ToOffset(DateOnly date) => new(date.ToDateTime(new TimeOnly(12, 0)));

    // ---- Pictures

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.Selected = PictureGrid.SelectedItems.OfType<PictureViewModel>().ToList();

    private void OnImageTapped(object sender, TappedRoutedEventArgs e)
    {
        // With Ctrl or Shift the click selects several.
        if (!Keys.IsDown(VirtualKey.Control) && !Keys.IsDown(VirtualKey.Shift) && ((FrameworkElement)sender).DataContext is PictureViewModel picture)
            OpenPreview(picture);
    }

    private void OpenPreview(PictureViewModel picture)
    {
        _isViewing = true;
        _viewer.Open(new ViewerRequest(ViewModel.Pictures, picture, last =>
        {
            _isViewing = false;
            if (!ViewModel.Pictures.Contains(last))
                return;
            FocusPicture(last);
        }, ViewModel.LoadDetailsAsync));
    }

    private void OnGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is ButtonBase || Keys.IsDown(VirtualKey.Control) || Keys.IsDown(VirtualKey.Menu))
            return;

        var focused = (e.OriginalSource as GridViewItem)?.Content as PictureViewModel;
        switch (e.Key)
        {
            case VirtualKey.Space or VirtualKey.Enter when focused is not null:
                OpenPreview(focused);
                break;
            case VirtualKey.S:
                ViewModel.SaveSelectedCommand.Execute(null);
                break;
            case VirtualKey.R:
                foreach (var picture in ViewModel.Selected)
                    Reject(picture);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static void Reject(PictureViewModel picture)
    {
        if (picture.ToggleRejectedCommand.CanExecute(null))
            picture.ToggleRejectedCommand.Execute(null);
    }

    private async void OnSimilarClick(object sender, RoutedEventArgs e)
    {
        var picture = (PictureViewModel)((FrameworkElement)sender).Tag;
        if (await SimilarQuestion.AskAsync(XamlRoot, picture) is { } isSame)
            await ViewModel.AnswerSimilarAsync(picture, isSame);
    }
}

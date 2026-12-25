using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BingDaily.App;

/// <summary>The view of <see cref="CollectionScreenViewModel"/>.</summary>
public sealed partial class CollectionScreen
{
    private const double CardTextHeight = 60, CardMargin = 8;

    private readonly PictureViewer _viewer;
    private PictureViewModel? _last; // opened last
    private int _thumbnailWidth = 480;
    private bool _isFollowing;
    private int? _jumpedTo; // the first picture of the month that was chosen on the timeline, while it is on screen

    public CollectionScreenViewModel ViewModel { get; }

    public CollectionScreen(CollectionScreenViewModel viewModel, PictureViewer viewer)
    {
        ViewModel = viewModel;
        _viewer = viewer;
        InitializeComponent();
        PageFocus.KeepOn(this);
        ColumnsSlider.Maximum = CollectionScreenViewModel.MaxColumns; // first, as it starts with 0 to 100
        ColumnsSlider.Minimum = CollectionScreenViewModel.MinColumns;
        ColumnsSlider.Value = viewModel.Columns;
        SortBox.ItemsSource = viewModel.Sorts.ToList();
        SortBox.SelectedItem = viewModel.Sort;
        CountryBox.ItemsSource = viewModel.Countries.ToList();
        ShowChoices();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(viewModel.Year) or nameof(viewModel.Country) or nameof(viewModel.Sort) or nameof(viewModel.Search) or nameof(viewModel.ShowsRejected))
                _last = null; // another list starts at its top
            if (e.PropertyName == nameof(viewModel.Periods))
            {
                _jumpedTo = null;
                // The timeline does the same better; without it, sorted by name, there has to be something.
                ScrollViewer.SetVerticalScrollBarVisibility(PictureGrid, viewModel.Periods.Count > 1 ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto);
            }
            if (e.PropertyName is nameof(viewModel.Years) or nameof(viewModel.Year) or nameof(viewModel.Country))
                ShowChoices();
        };
    }

    private void ShowChoices()
    {
        if (YearBox.ItemsSource is not List<string> shown || !shown.SequenceEqual(ViewModel.Years))
            YearBox.ItemsSource = ViewModel.Years.ToList();
        YearBox.SelectedItem = ViewModel.Year;
        CountryBox.SelectedItem = ViewModel.Country;
    }

    // While its list is being replaced, a ComboBox has nothing selected; that is not a choice.
    private void OnYearChosen(object sender, SelectionChangedEventArgs e) => ViewModel.Year = YearBox.SelectedItem as string ?? ViewModel.Year;

    private void OnCountryChosen(object sender, SelectionChangedEventArgs e) => ViewModel.Country = CountryBox.SelectedItem as string ?? ViewModel.Country;

    private void OnSortChosen(object sender, SelectionChangedEventArgs e) => ViewModel.Sort = SortBox.SelectedItem as string ?? ViewModel.Sort;

    private void OnDropDownClosed(object? sender, object e) => Focus(FocusState.Programmatic); // for the arrow keys

    /// <summary>Among the pictures the grid itself knows the arrows; this leads there from elsewhere.</summary>
    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Keys.HasModifier || ViewModel.Pictures.Count == 0 || e.OriginalSource is GridViewItem or ComboBox or ComboBoxItem or Slider)
            return;
        var isArrow = e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down;
        if (e.OriginalSource is TextBox ? e.Key != VirtualKey.Down : !isArrow)
            return;
        FocusPicture(_last is not null && ViewModel.Pictures.Contains(_last) ? _last : ViewModel.Pictures[0]);
        e.Handled = true;
    }

    public void FocusPictures()
    {
        Focus(FocusState.Programmatic);
        if (_last is not null && ViewModel.Pictures.Contains(_last))
            FocusPicture(_last);
    }

    private void FocusPicture(PictureViewModel picture)
    {
        PictureGrid.UpdateLayout();
        PictureGrid.ScrollIntoView(picture);
        PictureGrid.UpdateLayout();
        (PictureGrid.ContainerFromItem(picture) as Control)?.Focus(FocusState.Programmatic); // shows a box only after a key, not after a click
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ViewModel.Search = SearchBox.Text;

    private void OnRejectedClick(object sender, RoutedEventArgs e) => ViewModel.ShowsRejected = !ViewModel.ShowsRejected;

    private void OnPictureClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PictureViewModel picture)
            _viewer.Open(new ViewerRequest(ViewModel.Pictures, picture, OnViewerClosed, ViewModel.LoadDetailsAsync, OffersDay: true));
    }

    private async void OnViewerClosed(PictureViewModel last)
    {
        await ViewModel.ShowAsync(); // a rejected picture may have been restored
        _last = last;
        if (Visibility == Visibility.Visible) // not when going on to its day
            FocusPictures();
    }

    // ---- Size

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        FollowScrolling();
        SizeCards();
    }

    private void OnColumnsChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ViewModel.Columns == (int)e.NewValue || (int)ColumnsSlider.Minimum != CollectionScreenViewModel.MinColumns)
            return; // the slider is only being set up
        var first = FirstVisible;
        ViewModel.Columns = (int)e.NewValue;
        SizeCards();
        ScrollTo(first); // so that one still sees the same pictures
    }

    private void SizeCards()
    {
        if (PictureGrid.ItemsPanelRoot is not ItemsWrapGrid panel)
            return;
        var width = PictureGrid.ActualWidth - PictureGrid.Padding.Left - PictureGrid.Padding.Right;
        if (width <= 0)
            return;
        var cardWidth = Columns.GetWidth(this, width, ViewModel.Columns);
        panel.ItemWidth = cardWidth;
        panel.ItemHeight = Math.Floor((cardWidth - CardMargin) * 9 / 16 + CardTextHeight + CardMargin);

        // Sharp enough, without filling the memory with large pictures that are shown small.
        _thumbnailWidth = ThumbnailWidths.FirstOrDefault(w => w >= cardWidth, ThumbnailWidths[^1]);
        for (var i = panel.FirstCacheIndex; i >= 0 && i <= panel.LastCacheIndex; i++)
            SetThumbnailWidth(PictureGrid.ContainerFromIndex(i));
    }

    private static readonly int[] ThumbnailWidths = [240, 480, 960, 1920];

    private void OnContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (!e.InRecycleQueue)
            SetThumbnailWidth(e.ItemContainer);
    }

    private void SetThumbnailWidth(DependencyObject? container)
    {
        if (container is GridViewItem { ContentTemplateRoot: Grid card } && card.Children[0] is Image image && FallbackImage.GetDecodeWidth(image) != _thumbnailWidth)
            FallbackImage.SetDecodeWidth(image, _thumbnailWidth);
    }

    // ---- Timeline

    private int FirstVisible => (PictureGrid.ItemsPanelRoot as ItemsWrapGrid)?.FirstVisibleIndex ?? -1;

    private void ScrollTo(int index)
    {
        if (index < 0 || index >= ViewModel.Pictures.Count)
            return;
        PictureGrid.UpdateLayout();
        PictureGrid.ScrollIntoView(ViewModel.Pictures[index], ScrollIntoViewAlignment.Leading);
    }

    private void OnPeriodChosen(Period period)
    {
        _jumpedTo = period.First;
        ScrollTo(period.First);
    }

    /// <summary>The grid only gets its scroller when it is first shown, which is later than it is loaded.</summary>
    private void FollowScrolling()
    {
        if (_isFollowing || Find(PictureGrid) is not { } scroller)
            return;
        _isFollowing = true;
        scroller.ViewChanged += OnScrolled;

        static ScrollViewer? Find(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if ((child as ScrollViewer ?? Find(child)) is { } found)
                    return found;
            }
            return null;
        }
    }

    private void OnScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => ShowPeriod(retries: 10);

    /// <summary>The timeline follows the list.</summary>
    /// <param name="retries">After a long way the grid only knows what is visible once it has been laid out.</param>
    private void ShowPeriod(int retries)
    {
        if (PictureGrid.ItemsPanelRoot is not ItemsWrapGrid panel || ViewModel.Pictures.Count == 0)
            return;
        if (panel.FirstVisibleIndex < 0)
        {
            if (retries > 0)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShowPeriod(retries - 1));
            return;
        }
        // A month may start in the middle of a row, or be too near the end to come to the top; it is still the one chosen.
        if (_jumpedTo >= panel.FirstVisibleIndex && _jumpedTo <= panel.LastVisibleIndex)
            return;
        _jumpedTo = null;
        Timeline.Show(panel.FirstVisibleIndex);
    }
}

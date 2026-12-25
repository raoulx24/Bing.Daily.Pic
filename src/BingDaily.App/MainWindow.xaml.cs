using BingDaily.App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BingDaily.App;

/// <summary>
/// Holds the four screens, of which one is visible, a day page that Archive and Collection open on top of themselves, the
/// download page that Archive opens in the same way, and the full-size viewer they all share.
/// </summary>
public sealed partial class MainWindow
{
    private DayScreen? _daily;
    private ArchiveScreen? _archive;
    private CollectionScreen? _collection;
    private NamesScreen? _names;
    private DayScreen? _detail;
    private DownloadScreen? _download;
    private Control? _onTop; // the day or the download page, when one is open
    private bool _isClosing;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "BingDaily.ico")); // title bar and taskbar
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 1000));
        (AppWindow.Presenter as OverlappedPresenter)?.Maximize();
        Activated += OnActivated;
        AppWindow.Closing += OnClosing;
        Viewer.DayRequested += OpenDetail;
        // What is behind the viewer must not react to the keyboard.
        Viewer.IsOpenChanged += isOpen =>
        {
            Navigation.Visibility = Show.IfNot(isOpen);
            Navigation.IsEnabled = !isOpen;
        };
    }

    public async Task StartAsync(DayScreenViewModel daily, DayScreenViewModel detail, ArchiveScreenViewModel archive, CollectionScreenViewModel collection, NamesScreenViewModel names, DownloadScreenViewModel download, SaveSizeViewModel saveSize)
    {
        Viewer.SaveSizeChoice = saveSize;
        _daily = new DayScreen(daily, Viewer, saveSize);
        _archive = new ArchiveScreen(archive);
        _archive.DayRequested += OpenDetail;
        _collection = new CollectionScreen(collection, Viewer);
        _names = new NamesScreen(names, Viewer);
        _detail = new DayScreen(detail, Viewer, saveSize, isDetail: true);
        _detail.BackRequested += CloseTop;
        _download = new DownloadScreen(download, Viewer);
        _download.BackRequested += CloseTop;
        _archive.DownloadRequested += OpenDownload;
        Screens.Children.Add(_daily);
        Screens.Children.Add(_archive);
        Screens.Children.Add(_collection);
        Screens.Children.Add(_names);
        Screens.Children.Add(_detail);
        Screens.Children.Add(_download);
        Navigation.SelectedItem = DailyItem;
        await daily.StartAsync();
        await RefreshScreenAsync(); // the folder has been read, and the user may already be elsewhere
    }

    public void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        AppWindow.MoveInZOrderAtTop();
    }

    /// <summary>Shows a day over the current screen, which stays as it is for the way back.</summary>
    private async void OpenDetail(DateOnly date)
    {
        _onTop = _detail;
        ShowScreen();
        await _detail!.ViewModel.GoToAsync(date);
    }

    private void OpenDownload()
    {
        _download!.ViewModel.Open(_archive!.ViewModel.Month, _archive.ViewModel.Country);
        _onTop = _download;
        ShowScreen();
    }

    /// <summary>A file that is just being written should be finished or removed first.</summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_isClosing || _download is not { ViewModel.IsBusy: true })
            return;
        e.Cancel = true;
        _isClosing = true;
        await Task.WhenAny(_download.ViewModel.StopAsync(), Task.Delay(TimeSpan.FromSeconds(10)));
        Close();
    }

    private async void CloseTop()
    {
        if (_onTop is null)
            return;
        _onTop = null;
        ShowScreen();
        await RefreshScreenAsync(); // something may have been saved
    }

    private async void OnScreenChosen(NavigationView sender, NavigationViewSelectionChangedEventArgs e)
    {
        _onTop = null;
        ShowScreen();
        await RefreshScreenAsync();
    }

    /// <summary>Choosing the screen one is already on leads back to it from a day.</summary>
    private void OnScreenInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs e)
    {
        if (!ReferenceEquals(e.InvokedItemContainer, sender.SelectedItem))
            return;
        CloseTop();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusScreen);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(null).Properties.IsXButton1Pressed) // the back button of a mouse
            CloseTop();
    }

    private void ShowScreen()
    {
        SetVisible(_daily, IsChosen(DailyItem));
        SetVisible(_archive, IsChosen(ArchiveItem));
        SetVisible(_collection, IsChosen(CollectionItem));
        SetVisible(_names, IsChosen(NamesItem));
        SetVisible(_detail, _onTop == _detail);
        SetVisible(_download, _onTop == _download);
        // Later, because a click on the menu is still going to take the focus.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusScreen);

        bool IsChosen(NavigationViewItem item) => _onTop is null && ReferenceEquals(Navigation.SelectedItem, item);

        static void SetVisible(Control? screen, bool isVisible)
        {
            if (screen is null)
                return;
            screen.Visibility = Show.If(isVisible);
            screen.IsEnabled = isVisible; // its shortcuts must not work while it is hidden
        }
    }

    /// <summary>So that the arrow keys work at once.</summary>
    private void FocusScreen()
    {
        if (Viewer.Picture is not null)
            return;
        if (_onTop is not null)
            _onTop.Focus(FocusState.Programmatic);
        else if (ReferenceEquals(Navigation.SelectedItem, ArchiveItem))
            _archive?.FocusDays();
        else if (ReferenceEquals(Navigation.SelectedItem, CollectionItem))
            _collection?.FocusPictures();
        else if (ReferenceEquals(Navigation.SelectedItem, NamesItem))
            _names?.Focus(FocusState.Programmatic);
        else
            _daily?.Focus(FocusState.Programmatic);
    }

    private void OnScreenShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (ReferenceEquals(Navigation.SelectedItem, e.Element))
            CloseTop();
        else
            Navigation.SelectedItem = e.Element;
        e.Handled = true;
    }

    private async Task RefreshScreenAsync()
    {
        if (_onTop is not null)
        {
            if (_onTop == _detail)
                _detail.ViewModel.RefreshStatuses();
            else if (_download is { ViewModel.IsBusy: false })
                _download.ViewModel.RefreshStatuses();
        }
        else if (ReferenceEquals(Navigation.SelectedItem, DailyItem))
            _daily?.ViewModel.RefreshStatuses();
        else if (ReferenceEquals(Navigation.SelectedItem, ArchiveItem) && _archive is not null)
            await _archive.ViewModel.ShowAsync();
        else if (ReferenceEquals(Navigation.SelectedItem, NamesItem) && _names is not null)
            await _names.ViewModel.ShowAsync();
        else if (_collection is not null)
            await _collection.ViewModel.ShowAsync();
    }

    private async void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated || _daily is null)
            return;
        await _daily.ViewModel.ResumeAsync();
        await RefreshScreenAsync();
    }
}

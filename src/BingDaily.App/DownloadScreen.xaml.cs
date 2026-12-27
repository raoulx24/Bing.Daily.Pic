using System.Globalization;
using System.Runtime.InteropServices;
using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BingDaily.App;

/// <summary>The view of <see cref="DownloadScreenViewModel"/>.</summary>
public sealed partial class DownloadScreen
{
    private readonly PictureViewer _viewer;

    public DownloadScreenViewModel ViewModel { get; }

    public event Action? BackRequested;

    public DownloadScreen(DownloadScreenViewModel viewModel, PictureViewer viewer)
    {
        ViewModel = viewModel;
        _viewer = viewer;
        InitializeComponent();
        PageFocus.KeepOn(this);
        SaveSizeButton.Choice = viewModel.SaveSize;
        foreach (var name in CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames.Take(12))
            MonthNames.Children.Add(new TextBlock { Text = name, Width = 60, TextAlignment = TextAlignment.Center });
        foreach (var name in (string[])["Newest first", "Oldest first", "Lookalikes first"]) // as in DownloadSort
            SortBox.Items.Add(name);
        SortBox.SelectedIndex = (int)viewModel.Sort;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(viewModel.Sort))
                SortBox.SelectedIndex = (int)viewModel.Sort;
        };
    }

    public static string BackHint(bool showsOverview) => showsOverview ? "Back (Esc). A download goes on." : "Back to all months (Esc). A download goes on.";

    public static Visibility IfPictures(bool hasItems, bool showsOverview) => Show.If(hasItems && !showsOverview);

    public static double MonthOpacity(bool exists) => exists ? 1 : 0;

    /// <summary>Green when nothing is missing, pale while that is not known.</summary>
    public static Brush MonthBrush(bool isChecked, bool isComplete) => (Brush)Application.Current.Resources[
        isComplete ? "SystemFillColorSuccessBrush" : isChecked ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush"];

    public static Visibility IfNoText(string text) => Show.If(text.Length == 0);

    private void OnYearClick(object sender, RoutedEventArgs e) => ViewModel.SelectYear((int)((FrameworkElement)sender).Tag, Keys.IsDown(VirtualKey.Shift));

    private void OnMonthClick(object sender, RoutedEventArgs e)
    {
        var month = MonthOf(sender);
        ViewModel.SelectMonths(month, month, Keys.IsDown(VirtualKey.Shift));
    }

    private async void OnMonthDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var month = MonthOf(sender);
        ViewModel.SelectMonths(month, month);
        if (ViewModel.CanShowPictures)
            await ViewModel.SearchAsync(AskToLookAsync);
    }

    private static DateOnly MonthOf(object sender) => ((OverviewMonthViewModel)((FrameworkElement)sender).Tag).Month;

    private void OnAllMonthsClick(object sender, RoutedEventArgs e) => ViewModel.SelectAllMonths();

    private void OnAllCountriesClick(object sender, RoutedEventArgs e) => ViewModel.ChooseCountries(all: true);

    private void OnNoCountriesClick(object sender, RoutedEventArgs e) => ViewModel.ChooseCountries(all: false);

    private void OnAllClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ChooseAll(AllBox.IsChecked == true);
        AllBox.IsChecked = ViewModel.AreAllChosen; // stays empty when there is nothing to tick
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await ViewModel.SearchAsync(AskToLookAsync);

    private async void OnCompareClick(object sender, RoutedEventArgs e) => await ViewModel.CompareAsync(AskToLookAsync);

    private async void OnDownloadMonthsClick(object sender, RoutedEventArgs e) =>
        await ViewModel.DownloadMonthsAsync(AskToLookAsync, question => AskAsync("Download these pictures?", question, "Download"));

    private async void OnCheckClick(object sender, RoutedEventArgs e) => await ViewModel.CheckAsync(AskToLookAsync);

    private Task<bool> AskToLookAsync(string question) => AskAsync("Look at these pictures?", question, "Start");

    private async void OnDownloadClick(object sender, RoutedEventArgs e) => await ViewModel.DownloadAsync();

    private async void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (await AskAsync("Undo the last download?", $"This moves its files to the recycle bin ({ViewModel.LastDownloaded:N0}).", "Move to recycle bin"))
            await ViewModel.UndoAsync();
    }

    private void OnStopClick(object sender, RoutedEventArgs e) => ViewModel.Stop();

    private void OnBackClick(object sender, RoutedEventArgs e) => GoBack();

    private void GoBack()
    {
        if (!ViewModel.GoBack())
            BackRequested?.Invoke();
    }

    private async Task<bool> AskAsync(string title, string question, string yes)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = yes, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        while (true)
        {
            try
            {
                return await dialog.ShowAsync() == ContentDialogResult.Primary;
            }
            catch (COMException) when (VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(p => p.Child is ContentDialog))
            {
                await Task.Delay(500); // only one can be open, and another screen may be asking something
            }
        }
    }

    private void OnSortChosen(object sender, SelectionChangedEventArgs e) => ViewModel.Sort = (DownloadSort)SortBox.SelectedIndex;

    private void OnDropDownClosed(object sender, object e) => Focus(FocusState.Programmatic);

    private async void OnAllSameClick(object sender, RoutedEventArgs e) => await ViewModel.AnswerAllSimilarAsync(true, question => AskAsync("All remaining are the same?", question, "Same"));

    private async void OnAllDiffClick(object sender, RoutedEventArgs e) => await ViewModel.AnswerAllSimilarAsync(false, question => AskAsync("All remaining are different?", question, "Diff"));

    private async void OnSimilarAnswered(object? sender, bool isSame) => await ViewModel.AnswerSimilarAsync((DownloadItemViewModel)((FrameworkElement)sender!).Tag, isSame);

    private void OnSimilarClick(object sender, RoutedEventArgs e) => ((PictureViewModel)((FrameworkElement)sender).Tag).AskSimilar(isLater: false);

    private void OnPictureClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DownloadItemViewModel item)
            _viewer.Open(new ViewerRequest(ViewModel.Items.Select(i => i.Picture).ToList(), item.Picture, _ =>
            {
                ViewModel.RefreshStatuses(); // it can be saved or rejected there
                Focus(FocusState.Programmatic);
            }));
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || Keys.HasModifier)
            return;
        e.Handled = true;
        GoBack();
    }
}

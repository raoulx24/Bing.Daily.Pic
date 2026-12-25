using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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
        foreach (var picker in (MonthPicker[])[FromPicker, ToPicker])
            picker.SetYears(viewModel.FirstMonth.Year, viewModel.LastMonth.Year);
        FromPicker.MonthChosen += month => Choose(() => viewModel.ChooseFrom(month));
        ToPicker.MonthChosen += month => Choose(() => viewModel.ChooseTo(month));
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(viewModel.From) or nameof(viewModel.To))
                ShowMonths();
        };

        void Choose(Action choose)
        {
            choose();
            ShowMonths(); // also when it stayed the same, because there is no later month
        }

        void ShowMonths()
        {
            FromPicker.Show(viewModel.From);
            ToPicker.Show(viewModel.To);
        }
    }

    public static Visibility IfNoText(string text) => Show.If(text.Length == 0);

    private void OnThisMonthClick(object sender, RoutedEventArgs e) => ViewModel.ChooseMonths(ViewModel.LastMonth, ViewModel.LastMonth);

    private void OnThisYearClick(object sender, RoutedEventArgs e) => ViewModel.ChooseMonths(new DateOnly(ViewModel.LastMonth.Year, 1, 1), ViewModel.LastMonth);

    private void OnEverythingClick(object sender, RoutedEventArgs e) => ViewModel.ChooseMonths(ViewModel.FirstMonth, ViewModel.LastMonth);

    private void OnAllCountriesClick(object sender, RoutedEventArgs e) => ViewModel.ChooseCountries(all: true);

    private void OnNoCountriesClick(object sender, RoutedEventArgs e) => ViewModel.ChooseCountries(all: false);

    private void OnAllClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ChooseAll(AllBox.IsChecked == true);
        AllBox.IsChecked = ViewModel.AreAllChosen; // stays empty when there is nothing to tick
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await ViewModel.SearchAsync(question => AskAsync("Look at these pictures?", question, "Start"));

    private async void OnDownloadClick(object sender, RoutedEventArgs e) => await ViewModel.DownloadAsync();

    private async void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (await AskAsync("Undo the last download?", $"This moves its files to the recycle bin ({ViewModel.LastDownloaded:N0}).", "Move to recycle bin"))
            await ViewModel.UndoAsync();
    }

    private void OnStopClick(object sender, RoutedEventArgs e) => ViewModel.Stop();

    private void OnBackClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private async Task<bool> AskAsync(string title, string question, string yes) => await new ContentDialog
    {
        XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap },
        PrimaryButtonText = yes, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
    }.ShowAsync() == ContentDialogResult.Primary;

    private async void OnSimilarClick(object sender, RoutedEventArgs e)
    {
        var item = (DownloadItemViewModel)((FrameworkElement)sender).Tag;
        if (await SimilarQuestion.AskAsync(XamlRoot, item.Picture) is { } isSame)
            await ViewModel.AnswerSimilarAsync(item, isSame);
    }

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
        BackRequested?.Invoke();
    }
}

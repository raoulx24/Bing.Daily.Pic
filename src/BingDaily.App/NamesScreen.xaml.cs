using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace BingDaily.App;

/// <summary>The view of <see cref="NamesScreenViewModel"/>.</summary>
public sealed partial class NamesScreen
{
    private static readonly Uri CreateTranslatorUrl = new("https://portal.azure.com/#create/Microsoft.CognitiveServicesTextTranslation");

    private readonly PictureViewer _viewer;

    public NamesScreenViewModel ViewModel { get; }

    public NamesScreen(NamesScreenViewModel viewModel, PictureViewer viewer)
    {
        ViewModel = viewModel;
        _viewer = viewer;
        InitializeComponent();
        ListBox.ItemsSource = viewModel.Lists.ToList();
        ListBox.SelectedItem = viewModel.List;
    }

    private void OnListChosen(object sender, SelectionChangedEventArgs e) => ViewModel.List = ListBox.SelectedItem as string ?? ViewModel.List;

    private void OnAllClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ChooseAll(AllBox.IsChecked == true);
        AllBox.IsChecked = ViewModel.AreAllChosen; // stays empty when there is nothing to tick
    }

    private async void OnFindTitlesClick(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.DescribeSearchAsync() is { } question)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "Compare with Bing's English editions?", Content = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Start", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
        }
        await ViewModel.FindTitlesAsync();
    }

    private void OnStopClick(object sender, RoutedEventArgs e) => ViewModel.StopSearch();

    private async void OnTranslateClick(SplitButton sender, SplitButtonClickEventArgs e)
    {
        if (!ViewModel.HasAccount && !await AskForAccountAsync())
            return;
        while (!await ViewModel.TranslateAsync())
            if (!await AskForAccountAsync(ViewModel.Message))
                return;
    }

    private async void OnKeyClick(object sender, RoutedEventArgs e) => await AskForAccountAsync();

    /// <returns>Whether there is a new key.</returns>
    private async Task<bool> AskForAccountAsync(string problem = "")
    {
        var help = new TextBlock { TextWrapping = TextWrapping.Wrap };
        help.Inlines.Add(new Run { Text = "Create a " });
        var link = new Hyperlink { NavigateUri = CreateTranslatorUrl };
        link.Inlines.Add(new Run { Text = "Translator resource in Azure" });
        help.Inlines.Add(link);
        help.Inlines.Add(new Run { Text = " with the pricing tier Free F0. Its page \"Keys and Endpoint\" shows both. Only the names are sent to Azure, never the pictures. Windows keeps the key encrypted on this computer." });

        var key = new PasswordBox { Header = "Key", PlaceholderText = ViewModel.HasAccount ? "Enter a new key to replace the one you have" : "" };
        var region = new TextBox { Header = "Location/Region", PlaceholderText = "e.g. westeurope", Text = ViewModel.AccountRegion };
        var panel = new StackPanel { Spacing = 12, Width = 420 };
        if (problem.Length > 0)
            panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = problem });
        panel.Children.Add(help);
        panel.Children.Add(key);
        panel.Children.Add(region);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Azure Translator", Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel",
            SecondaryButtonText = ViewModel.HasAccount ? "Remove key" : "", DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false,
        };
        key.PasswordChanged += (_, _) => Update();
        region.TextChanged += (_, _) => Update();

        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                ViewModel.SetAccount(key.Password, region.Text);
                return true;
            case ContentDialogResult.Secondary:
                ViewModel.RemoveAccount();
                return false;
            default:
                return false;
        }

        void Update() => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(key.Password) && !string.IsNullOrWhiteSpace(region.Text);
    }

    private async void OnRenameClick(object sender, RoutedEventArgs e) => await ViewModel.RenameAsync();

    private async void OnUndoClick(object sender, RoutedEventArgs e) => await ViewModel.UndoAsync();

    private void OnPictureClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NameViewModel name)
            _viewer.Open(new ViewerRequest(ViewModel.Names.Select(n => n.Picture).ToList(), name.Picture, _ => Focus(FocusState.Programmatic), OffersDay: true));
    }
}

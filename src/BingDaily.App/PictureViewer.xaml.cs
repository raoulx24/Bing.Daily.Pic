using System.ComponentModel;
using System.Diagnostics;
using BingDaily.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace BingDaily.App;

/// <summary>What a screen wants when it shows its pictures at full size.</summary>
/// <param name="Closed">Gets the picture that was on screen last.</param>
/// <param name="Opened">Called for every picture shown, e.g. to look up more about it.</param>
public sealed record ViewerRequest(
    IReadOnlyList<PictureViewModel> Pictures, PictureViewModel First, Action<PictureViewModel> Closed,
    Func<PictureViewModel, Task>? Opened = null, bool OffersDay = false);

/// <summary>Shows one picture as large as the window, over whichever screen opened it.</summary>
public sealed partial class PictureViewer : INotifyPropertyChanged
{
    private const double SideWidth = 520, MinTextWidth = 300;

    private ViewerRequest? _request;

    public PictureViewer()
    {
        InitializeComponent();
        PageFocus.KeepOn(Layer);
        SizeChanged += (_, e) =>
        {
            TextWidth = Math.Max(MinTextWidth, e.NewSize.Width - SideWidth);
            Notify(nameof(TextWidth));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event Action<DateOnly>? DayRequested;
    public event Action<bool>? IsOpenChanged;

    public SaveSizeViewModel? SaveSizeChoice
    {
        get => SaveSize.Choice;
        set => SaveSize.Choice = value;
    }

    public PictureViewModel? Picture { get; private set; }
    public bool OffersDay => _request?.OffersDay == true;

    /// <summary>The room for text beside the buttons.</summary>
    public double TextWidth { get; private set; } = MinTextWidth;

    public void Open(ViewerRequest request)
    {
        _request = request;
        Visibility = Visibility.Visible;
        IsOpenChanged?.Invoke(true);
        Notify(nameof(OffersDay));
        Show(request.First);
    }

    public void Close()
    {
        if (_request is not { } request || Picture is not { } picture)
            return;
        _request = null;
        Visibility = Visibility.Collapsed;
        Picture = null;
        Notify(nameof(Picture));
        IsOpenChanged?.Invoke(false);
        request.Closed(picture);
    }

    private async void Show(PictureViewModel picture)
    {
        Picture = picture;
        Notify(nameof(Picture));
        DescriptionScroll.ChangeView(null, 0, null, disableAnimation: true);
        Layer.Focus(FocusState.Programmatic);
        if (_request?.Opened is not { } opened)
            return;
        await opened(picture);
        // The neighbours are likely next; then their text is there at once.
        if (Neighbour(1) is { } next)
            await opened(next);
        if (Neighbour(-1) is { } previous)
            await opened(previous);
    }

    private void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    private void Move(int step)
    {
        if (Neighbour(step) is { } picture)
            Show(picture);
    }

    private PictureViewModel? Neighbour(int step)
    {
        if (_request is not { } request || Picture is not { } picture)
            return null;
        for (var i = 0; i < request.Pictures.Count; i++)
            if (request.Pictures[i] == picture)
                return i + step >= 0 && i + step < request.Pictures.Count ? request.Pictures[i + step] : null;
        return null;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnDayClick(object sender, RoutedEventArgs e)
    {
        if (Picture?.Day is not { } day)
            return;
        Close();
        DayRequested?.Invoke(day);
    }

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (Picture?.FilePath is { } path)
            Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    private bool Zoom(VirtualKey key)
    {
        const VirtualKey PlusKey = (VirtualKey)187, MinusKey = (VirtualKey)189; // beside the digits, on any keyboard layout
        switch (key)
        {
            case VirtualKey.Add or PlusKey:
                Preview.ZoomBy(1.25);
                return true;
            case VirtualKey.Subtract or MinusKey:
                Preview.ZoomBy(1 / 1.25);
                return true;
            case VirtualKey.Number0 or VirtualKey.NumberPad0:
                Preview.ResetZoom();
                return true;
            default:
                return false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Picture is not { } picture || Keys.IsDown(VirtualKey.Menu))
            return;
        if (Keys.IsDown(VirtualKey.Control))
        {
            e.Handled = Zoom(e.Key);
            return;
        }
        switch (e.Key)
        {
            case VirtualKey.Space or VirtualKey.Enter when e.OriginalSource is ButtonBase:
                return;
            case VirtualKey.Escape or VirtualKey.Space:
                Close();
                break;
            case VirtualKey.Left:
                Move(-1);
                break;
            case VirtualKey.Right:
                Move(1);
                break;
            case VirtualKey.S when picture.SaveCommand.CanExecute(null):
                picture.SaveCommand.Execute(null);
                break;
            case VirtualKey.R when picture.ToggleRejectedCommand.CanExecute(null):
                picture.ToggleRejectedCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}

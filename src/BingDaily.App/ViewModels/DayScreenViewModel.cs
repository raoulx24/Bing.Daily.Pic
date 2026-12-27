using System.Collections.ObjectModel;
using System.Globalization;
using BingDaily.Core;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BingDaily.App.ViewModels;

/// <summary>One day at a time: every different picture once, marked with what the history knows about it.</summary>
/// <param name="onlyRecent">Goes back only as far as Bing's own feed, as the strip of recent days does; older days are for the archive.</param>
public sealed partial class DayScreenViewModel(
    DayService days, DayCatalog catalog, PictureLibrary library, PictureSaver saver, string picturesFolder, TimeProvider? clock = null, bool onlyRecent = false) : ObservableObject
{
    /// <summary>The first day the archive knows, for the US.</summary>
    public static readonly DateOnly FirstDay = new(2010, 1, 1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CancellationTokenSource? _loading;
    private DateOnly _today;

    public ObservableCollection<PictureViewModel> Pictures { get; } = [];
    /// <summary>Today first, then back.</summary>
    public ObservableCollection<DayTabViewModel> RecentDays { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(PreviousDayCommand), nameof(NextDayCommand))]
    public partial DateOnly Date { get; private set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>What went wrong, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; private set; } = "";

    /// <summary>Something worth knowing that is not a problem, e.g. which countries have not published yet.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeveralSelected), nameof(SaveSelectedText))]
    public partial IReadOnlyList<PictureViewModel> Selected { get; set; } = [];

    /// <summary>Whether there is anything on screen that could be saved.</summary>
    public bool HasUnsaved => Pictures.Any(p => !p.IsOwned);
    public bool HasProblem => Problem.Length > 0;
    public bool HasSeveralSelected => Selected.Count > 1;
    public string SaveSelectedText => $"Save {Selected.Count} selected";
    public string Title => Date.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);
    public DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    /// <summary>Reads the pictures folder, then shows today.</summary>
    public async Task StartAsync()
    {
        _today = Today;
        Date = _today;
        IsLoading = true;
        await IndexFolderAsync();
        await GoToAsync(_today);
    }

    /// <summary>Call when the window becomes active: notices a new day and changes made in the folder meanwhile.</summary>
    public async Task ResumeAsync()
    {
        if (_today == default || IsLoading)
            return;

        await IndexFolderAsync();
        if (IsLoading) // the user went on to another day meanwhile
            return;
        if (Today != _today)
        {
            var wasOnToday = Date == _today;
            _today = Today;
            catalog.Refresh();
            if (wasOnToday || Date < OldestDay)
            {
                await GoToAsync(wasOnToday ? _today : OldestDay);
                return;
            }
        }
        RefreshStatuses();
    }

    // Concurrent, so that one can browse on without waiting for each day to load.
    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private Task PreviousDayAsync() => GoToAsync(Date.AddDays(-1));
    private bool CanGoBack => Date > OldestDay;
    private DateOnly OldestDay => onlyRecent ? Today.AddDays(1 - BingSource.DaysAvailable) : FirstDay;

    [RelayCommand(CanExecute = nameof(CanGoForward), AllowConcurrentExecutions = true)]
    private Task NextDayAsync() => GoToAsync(Date.AddDays(1));
    private bool CanGoForward => Date < Today;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task GoToTodayAsync() => GoToAsync(Today);

    [RelayCommand]
    private async Task ReloadAsync()
    {
        catalog.Refresh();
        await IndexFolderAsync();
        await GoToAsync(Date);
    }

    /// <summary>Saves what is selected and not yet owned.</summary>
    [RelayCommand]
    private Task SaveSelectedAsync() =>
        Task.WhenAll(Selected.Where(p => p.SaveCommand.CanExecute(null)).Select(p => p.SaveCommand.ExecuteAsync(null)));

    /// <summary>Shows the day. Going to another day before this one has loaded abandons it.</summary>
    public async Task GoToAsync(DateOnly date)
    {
        date = date < OldestDay ? OldestDay : date > Today ? Today : date;

        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var isOtherDay = date != Date;
        Date = date;
        IsLoading = true;
        Problem = Note = "";
        if (isOtherDay)
            ShowPictures([]);
        RefreshDays();

        try
        {
            var day = await Task.Run(() => days.GetDayAsync(date, loading.Token), loading.Token);
            if (loading.IsCancellationRequested)
                return;
            ShowPictures(day.Pictures);
            Describe(day);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (_loading == loading)
                IsLoading = false;
        }

        // The day is on screen; whether a picture is another crop of a saved one follows.
        try
        {
            foreach (var picture in Pictures.ToList())
                await picture.FindOtherCropAsync(days, loading.Token);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            // The user went on to another day.
        }
    }

    /// <summary>Call when a picture is opened at full size.</summary>
    public Task LoadDetailsAsync(PictureViewModel picture) => picture.LoadDetailsAsync(() => picture.FindDescriptionAsync(catalog));

    /// <summary>The user's answer to "is this the same picture?".</summary>
    public Task AnswerSimilarAsync(PictureViewModel picture, bool isSame)
    {
        if (picture.Similar is not { } similar)
            return Task.CompletedTask;
        if (isSame)
            library.ConfirmSame(similar.PictureId, picture.PictureId);
        else
            library.ConfirmNew(picture.PictureId, similar.PictureId);
        return GoToAsync(Date);
    }

    private void ShowPictures(IEnumerable<DayPicture> pictures)
    {
        foreach (var old in Pictures)
            old.PropertyChanged -= OnPictureChanged;
        Pictures.Clear();
        Selected = [];
        foreach (var picture in InDisplayOrder(pictures))
        {
            var added = new PictureViewModel(picture.Status, picture.Images, picture.PossiblySame.FirstOrDefault(), library, saver, picturesFolder);
            added.PropertyChanged += OnPictureChanged;
            Pictures.Add(added);
        }
        OnPropertyChanged(nameof(HasUnsaved));
    }

    /// <summary>The global picture first, the others by the first country in their list.</summary>
    public static IReadOnlyList<DayPicture> InDisplayOrder(IEnumerable<DayPicture> pictures)
    {
        var remaining = pictures.ToList();
        return Markets.InDisplayOrder(remaining.SelectMany(p => p.Images).Select(i => i.Market))
            .Select(m => remaining.Find(p => p.Images.Any(i => i.Market == m))).OfType<DayPicture>().Distinct().ToList();
    }

    private void OnPictureChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PictureViewModel.Status))
            return;
        RefreshDays();
        OnPropertyChanged(nameof(HasUnsaved));
    }

    private void Describe(Day day)
    {
        if (day.Failures.Count == Markets.All.Count)
            Problem = "No pictures could be loaded. Are you online?";
        else if (day.Failures.Count > 0)
            Problem = "Could not load: " + string.Join(", ", day.Failures.Select(f => f.Market.Name));

        var known = day.Pictures.SelectMany(p => p.Images).Select(i => i.Market).Concat(day.Failures.Select(f => f.Market)).ToHashSet();
        var missing = Markets.All.Where(m => !known.Contains(m)).ToList();
        if (missing.Count == 0)
            return;
        // Days start at different moments around the world, so the newest one fills up during the day.
        var isNew = day.Date >= Today.AddDays(-1);
        Note = (isNew ? "Not published yet: " : "No picture for: ") + string.Join(", ", missing.Select(m => m.Name));
    }

    private async Task IndexFolderAsync()
    {
        if (!Directory.Exists(picturesFolder))
            return; // nothing saved yet, or its drive is not connected
        try
        {
            await Task.Run(() => FolderIndexer.IndexAsync(library, picturesFolder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = "The pictures folder could not be read: " + e.Message;
        }
    }

    /// <summary>Updates the marks, e.g. after something was saved or restored on another screen.</summary>
    public void RefreshStatuses()
    {
        if (RecentDays.Count == 0)
            return; // not started yet
        foreach (var picture in Pictures)
            if (library.FindStatus(picture.PictureId) is not null)
                picture.Refresh();
        RefreshDays();
    }

    private void RefreshDays()
    {
        if (RecentDays.Count == 0 || RecentDays[0].Date != Today)
        {
            RecentDays.Clear();
            for (var i = 0; i < BingSource.DaysAvailable; i++)
                RecentDays.Add(new DayTabViewModel(Today.AddDays(-i)));
        }

        var saved = library.GetFiles().Select(f => f.Date).OfType<DateOnly>().CountBy(d => d).ToDictionary();
        foreach (var day in RecentDays)
        {
            day.IsCurrent = day.Date == Date;
            day.SavedCount = saved.GetValueOrDefault(day.Date);
        }
    }
}

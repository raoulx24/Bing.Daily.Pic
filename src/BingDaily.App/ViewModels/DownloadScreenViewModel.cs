using System.Collections.ObjectModel;
using System.Globalization;
using BingDaily.Core;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>A country to download from, or not.</summary>
public sealed partial class CountryChoice(Market market) : ObservableObject
{
    public Market Market => market;

    [ObservableProperty]
    public partial bool IsChosen { get; set; }
}

/// <summary>A missing picture that was found.</summary>
public sealed partial class DownloadItemViewModel : ObservableObject
{
    public DownloadItemViewModel(BulkPicture found, PictureViewModel picture)
    {
        Found = found;
        Picture = picture;
        IsChosen = !picture.HasSimilar;
        picture.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(PictureViewModel.Status) or nameof(PictureViewModel.Similar)))
                return;
            OnPropertyChanged(nameof(CanBeChosen));
            OnPropertyChanged(nameof(IsWanted));
        };
    }

    public BulkPicture Found { get; }
    public PictureViewModel Picture { get; }
    public string DayText => Found.Images[0].Date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWanted))]
    public partial bool IsChosen { get; set; }

    /// <summary>Why it could not be saved, or empty.</summary>
    [ObservableProperty]
    public partial string Problem { get; set; } = "";

    /// <summary>First the user has to say whether it is the same as a known one.</summary>
    public bool CanBeChosen => !Picture.IsOwned && !Picture.HasSimilar;
    public bool IsWanted => IsChosen && CanBeChosen;
}

/// <summary>
/// Downloads many pictures at once: finds out which ones of a period are missing, shows them, and saves those the user
/// leaves ticked. Goes on while other screens are open.
/// </summary>
public sealed partial class DownloadScreenViewModel(
    BulkPlanner planner, BulkSaver bulk, DayService days, PictureLibrary library, PictureSaver saver, SaveSizeViewModel saveSize, string picturesFolder,
    TimeProvider? clock = null) : ObservableObject
{
    /// <summary>Above this the user is asked before pictures are downloaded only to look at them.</summary>
    private const int AskAboveMegabytes = 100;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CancellationTokenSource? _work;
    private Task _running = Task.CompletedTask;
    private (DateOnly Month, Market Country) _openedWith;
    private BulkRequest? _searched;

    public IReadOnlyList<CountryChoice> Countries { get; } = Markets.InDisplayOrder(Markets.All).Select(m => new CountryChoice(m)).ToList();
    public SaveSizeViewModel SaveSize => saveSize;

    private DateOnly Limit(DateOnly month) => month > LastMonth ? LastMonth : month < FirstMonth ? FirstMonth : month;

    public DateOnly FirstMonth => DayScreenViewModel.FirstDay;
    public DateOnly LastMonth => MonthOf(DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));

    /// <summary>The first day of the first month.</summary>
    [ObservableProperty]
    public partial DateOnly From { get; set; }

    /// <summary>The first day of the last month.</summary>
    [ObservableProperty]
    public partial DateOnly To { get; set; }

    [ObservableProperty]
    public partial bool OnlyEmptyDays { get; set; }

    [ObservableProperty]
    public partial bool IncludeRejected { get; set; }

    /// <summary>The missing pictures, newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    public partial ObservableCollection<DownloadItemViewModel> Items { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanSearch), nameof(CanDownload), nameof(CanUndo))]
    public partial bool IsBusy { get; private set; }

    /// <summary>What is going on, or how the last thing went.</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    /// <summary>From 0 to 100.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo), nameof(UndoText))]
    public partial int LastDownloaded { get; private set; }

    public bool IsIdle => !IsBusy;
    public bool HasItems => Items.Count > 0;
    public IEnumerable<Market> ChosenCountries => Countries.Where(c => c.IsChosen).Select(c => c.Market);
    public string CountriesText => ChosenCountries.ToList() switch
    {
        [] => "No country",
        [var only] => only.Name,
        var all when all.Count == Countries.Count => "All countries",
        var some => $"{some.Count} countries",
    };

    /// <summary>What the choices leave out without saying so.</summary>
    public string Hint =>
        From >= BulkPlanner.AllCountriesSince || !ChosenCountries.Any() ? ""
        : ChosenCountries.Any(m => m.Code == "US") ? ChosenCountries.Count() == 1 ? "" : "Before April 2024 only the pictures of the United States are known."
        : "Before April 2024 only the pictures of the United States are known. Tick that country to get them.";

    public bool CanSearch => IsIdle && ChosenCountries.Any();
    private List<DownloadItemViewModel> Wanted => Items.Where(i => i.IsWanted).ToList();
    public bool CanDownload => IsIdle && Items.Any(i => i.IsWanted);
    public string DownloadText => Wanted is { Count: > 0 } wanted ? string.Create(CultureInfo.InvariantCulture, $"Download {wanted.Count:N0} (about {GetSizeText(wanted.Sum(GetMegabytes))})") : "Download";
    public bool AreAllChosen => Items.Any(i => i.CanBeChosen) && Items.All(i => i.IsChosen || !i.CanBeChosen);
    public bool CanUndo => IsIdle && LastDownloaded > 0;
    public string UndoText => LastDownloaded == 0 ? "Undo last download" : string.Create(CultureInfo.InvariantCulture, $"Undo last download ({LastDownloaded:N0})");

    /// <summary>Call when the page is opened. Starts with what was on screen, unless there is still something to do from before.</summary>
    public void Open(DateOnly month, Market country)
    {
        if (IsBusy)
            return;
        LastDownloaded = library.GetLastDownloads().Paths.Count;
        RefreshStatuses();
        if (_openedWith == default)
        {
            foreach (var choice in Countries)
                choice.PropertyChanged += (_, _) => OnChoiceChanged();
            saveSize.PropertyChanged += (_, _) => OnPropertyChanged(nameof(DownloadText));
        }
        if (_openedWith == (month, country))
            return;
        _openedWith = (month, country);
        SetItems([]);
        Message = "";
        From = To = MonthOf(month);
        foreach (var choice in Countries)
            choice.IsChosen = choice.Market == country;
    }

    public void ChooseMonths(DateOnly from, DateOnly to) => (From, To) = (Limit(from), Limit(to));

    /// <summary>The user chose one end; the other follows when it has to.</summary>
    public void ChooseFrom(DateOnly month) => ChooseMonths(month, month > To ? month : To);

    public void ChooseTo(DateOnly month) => ChooseMonths(month < From ? month : From, month);

    public void ChooseCountries(bool all)
    {
        foreach (var choice in Countries)
            choice.IsChosen = all;
    }

    partial void OnFromChanged(DateOnly value)
    {
        if (To < value)
            To = value;
        OnChoiceChanged();
    }

    partial void OnToChanged(DateOnly value)
    {
        if (From > value)
            From = value;
        OnChoiceChanged();
    }

    private void OnChoiceChanged()
    {
        foreach (var name in (string[])[nameof(CountriesText), nameof(Hint), nameof(CanSearch)])
            OnPropertyChanged(name);
    }

    /// <summary>Finds the missing pictures. Saves nothing.</summary>
    /// <param name="confirm">Asks the user whether to go on, when that means a large download.</param>
    public Task SearchAsync(Func<string, Task<bool>> confirm) => RunAsync(async ct =>
    {
        SetItems([]);
        Message = "Loading the lists…";
        var request = new BulkRequest(From, To, ChosenCountries.ToList(), OnlyEmptyDays, IncludeRejected);
        var list = await Task.Run(() => planner.ListAsync(request, ct), ct);
        if (list.Megabytes >= AskAboveMegabytes && !await confirm(string.Create(CultureInfo.InvariantCulture,
                $"To know which pictures you have already, {list.NotSeen:N0} have to be looked at. That downloads about {GetSizeText(list.Megabytes)}. What they look like is remembered, so the next time is quick.")))
        {
            Message = "";
            return;
        }

        var progress = Report("Looking at", ct); // here, so that it reports to this thread
        var plan = await Task.Run(() => planner.ExamineAsync(request, list, progress, ct), ct);
        _searched = request;
        SetItems(plan.Pictures.Select(p => new DownloadItemViewModel(p, new PictureViewModel(p.Status, p.Images, p.Similar, library, saver, picturesFolder))));
        Message = Describe(plan);
    }, "Stopped. Searching again goes on from here.");

    private static string Describe(BulkPlan plan)
    {
        var parts = new List<string> { plan.Pictures.Count == 0 ? "Nothing is missing" : string.Create(CultureInfo.InvariantCulture, $"{plan.Pictures.Count:N0} missing") };
        if (plan.Owned > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{plan.Owned:N0} you have already"));
        if (plan.Rejected > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{plan.Rejected:N0} rejected"));
        if (plan.Failures > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{plan.Failures:N0} could not be loaded, searching again tries only those"));
        var unsure = plan.Pictures.Count(p => p.Similar is not null);
        return string.Join(" · ", parts) + (unsure == 0 ? "" : unsure == 1 ? ". One looks like a picture you know; it waits for your answer." : $". {unsure} look like pictures you know; they wait for your answer.");
    }

    /// <summary>Saves the ticked pictures.</summary>
    public Task DownloadAsync()
    {
        var wanted = Wanted;
        return wanted.Count == 0 ? Task.CompletedTask : RunAsync(async ct =>
        {
            var byPicture = wanted.ToDictionary(i => i.Found);
            foreach (var item in wanted)
                item.Problem = "";
            int saved = 0, failed = 0;
            var isDone = false;
            Message = "Downloading…";
            // Comes back to the screen's thread, so nothing here runs at the same time.
            var progress = new Progress<BulkResult>(result =>
            {
                var item = byPicture[result.Picture];
                item.Problem = result.Problem ?? "";
                item.Picture.Refresh();
                if (result.Problem is null)
                    saved++;
                else
                    failed++;
                if (isDone)
                    return;
                Progress = 100.0 * (saved + failed) / wanted.Count;
                if (!ct.IsCancellationRequested)
                    Message = string.Create(CultureInfo.InvariantCulture, $"Downloading: {saved + failed:N0} of {wanted.Count:N0}");
            });
            var end = "";
            try
            {
                var batch = bulk.StartBatch();
                await Task.Run(() => bulk.SaveAsync(batch, wanted.Select(i => i.Found).ToList(), progress, ct), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                end = " Stopped; Download goes on with the rest.";
            }
            catch (Exception e) when (e is PictureUnavailableException or IOException or UnauthorizedAccessException)
            {
                end = $" Stopped: {e.Message.Split('\n')[0]}";
            }
            isDone = true;
            RefreshStatuses();
            LastDownloaded = library.GetLastDownloads().Paths.Count;
            var count = wanted.Count(i => i.Picture.IsOwned);
            var problems = wanted.Count(i => i.Problem.Length > 0 && !i.Picture.IsOwned);
            Message = string.Create(CultureInfo.InvariantCulture, $"Saved {count:N0} of {wanted.Count:N0}.")
                + (problems > 0 ? $" {problems} could not be downloaded; they are marked, and Download tries them again." : "") + end;
        }, "");
    }

    /// <summary>Moves the files of the last download to the recycle bin.</summary>
    public Task UndoAsync() => !CanUndo ? Task.CompletedTask : RunAsync(async _ =>
    {
        Message = "Moving the files to the recycle bin…";
        var (removed, problems) = await Task.Run(bulk.UndoLast);
        RefreshStatuses();
        LastDownloaded = library.GetLastDownloads().Paths.Count;
        Message = string.Create(CultureInfo.InvariantCulture, $"Moved {removed:N0} {(removed == 1 ? "file" : "files")} to the recycle bin.")
            + (problems.Count > 0 ? $" {problems.Count} could not be moved, e.g. {problems[0]}" : "");
    }, "");

    public void Stop()
    {
        if (_work is not { IsCancellationRequested: false } work)
            return;
        Message = "Stopping…";
        work.Cancel();
    }

    /// <summary>Stops, and waits until no file is being written any more.</summary>
    public Task StopAsync()
    {
        Stop();
        return _running;
    }

    /// <summary>The user's answer to "is this the same picture?".</summary>
    public async Task AnswerSimilarAsync(DownloadItemViewModel item, bool isSame)
    {
        if (item.Picture.Similar is not { } similar)
            return;
        if (isSame)
        {
            library.ConfirmSame(similar.PictureId, item.Picture.PictureId);
            Items.Remove(item); // it was the known one, whatever that is
            NotifyChosen();
            return;
        }
        library.ConfirmNew(item.Picture.PictureId, similar.PictureId);
        item.Picture.SetSimilar(null);
        item.IsChosen = true;
        NotifyChosen();

        // It may still be another crop of a saved one. Finding out takes a while, so the answer must not wait for it.
        if (await Task.Run(() => days.ExamineAsync(item.Found.Images[0], _ => true)) is { Similar: { } next })
        {
            item.Picture.SetSimilar(next);
            item.IsChosen = item.CanBeChosen;
            NotifyChosen();
        }
    }

    public void ChooseAll(bool isChosen)
    {
        foreach (var item in Items)
            item.IsChosen = isChosen && item.CanBeChosen;
    }

    /// <summary>Call when the page is shown again: pictures may have been saved, rejected or deleted elsewhere.</summary>
    public void RefreshStatuses()
    {
        foreach (var item in Items)
        {
            if (library.FindStatus(item.Picture.PictureId) is null)
                continue;
            item.Picture.Refresh();
            if (item.Picture.IsRejected && _searched is { IncludeRejected: false })
                item.IsChosen = false;
        }
        NotifyChosen();
    }

    private void SetItems(IEnumerable<DownloadItemViewModel> items)
    {
        Items = new ObservableCollection<DownloadItemViewModel>(items);
        foreach (var item in Items)
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DownloadItemViewModel.IsWanted) && !IsBusy)
                    NotifyChosen();
            };
        NotifyChosen();
    }

    private void NotifyChosen()
    {
        foreach (var name in (string[])[nameof(CanDownload), nameof(DownloadText), nameof(AreAllChosen), nameof(HasItems)])
            OnPropertyChanged(name);
    }

    private Task RunAsync(Func<CancellationToken, Task> work, string whenStopped)
    {
        if (IsBusy)
            return Task.CompletedTask;
        return _running = Run();

        async Task Run()
        {
            using var source = _work = new CancellationTokenSource();
            IsBusy = true;
            Progress = 0;
            try
            {
                await work(source.Token);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                Message = whenStopped;
            }
            finally
            {
                _work = null;
                IsBusy = false;
                NotifyChosen();
            }
        }
    }

    private Progress<(int Done, int Total)> Report(string what, CancellationToken ct)
    {
        var last = 0;
        return new Progress<(int Done, int Total)>(p =>
        {
            if (!IsBusy || ct.IsCancellationRequested || p.Done <= last || (p.Done % 10 != 0 && p.Done != p.Total))
                return;
            last = p.Done;
            Progress = 100.0 * p.Done / p.Total;
            if (p.Done < p.Total) // the last report may come after the result
                Message = string.Create(CultureInfo.InvariantCulture, $"{what} {p.Done:N0} of {p.Total:N0}");
        });
    }

    /// <summary>Averages. The archive has older pictures in one size only.</summary>
    private double GetMegabytes(DownloadItemViewModel item) => item.Found.Images[0].BingId is null ? 0.75 : saveSize.Size == Core.SaveSize.FourK ? 3.6 : 0.33;

    private static string GetSizeText(double megabytes) =>
        megabytes >= 1000 ? string.Create(CultureInfo.InvariantCulture, $"{megabytes / 1000:0.0} GB") : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, megabytes):0} MB");

    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);
}

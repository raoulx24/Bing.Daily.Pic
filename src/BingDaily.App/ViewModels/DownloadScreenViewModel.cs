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

    /// <summary>With the first year, unless it is known from the start.</summary>
    public string Text => DayCatalog.KnownSince(market) is var since && since > DayScreenViewModel.FirstDay
        ? string.Create(CultureInfo.InvariantCulture, $"{market.Name} (since {since.Year})") : market.Name;

    [ObservableProperty]
    public partial bool IsChosen { get; set; }
}

/// <summary>The order of the missing pictures.</summary>
public enum DownloadSort { Newest, Oldest, LookalikesFirst }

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

    /// <summary>Why it could not be saved, in a few words, or empty.</summary>
    [ObservableProperty]
    public partial string Problem { get; set; } = "";

    /// <summary>The same with every address that was tried.</summary>
    [ObservableProperty]
    public partial string ProblemDetails { get; set; } = "";

    /// <summary>First the user has to say whether it is the same as a known one.</summary>
    public bool CanBeChosen => !Picture.IsOwned && !Picture.HasSimilar;
    public bool IsWanted => IsChosen && CanBeChosen;
    public bool IsMissing(bool evenRejected) => !Picture.IsOwned && (evenRejected || !Picture.IsRejected);
}

/// <summary>
/// Downloads many pictures at once. Starts with an overview of all months, in which the user selects some, to check what is
/// missing, to look at those pictures, or to save them all. Goes on while other screens are open.
/// </summary>
public sealed partial class DownloadScreenViewModel(
    BulkPlanner planner, MonthOverview overview, BulkSaver bulk, DayService days, PictureLibrary library, PictureSaver saver, SaveSizeViewModel saveSize, string picturesFolder,
    TimeProvider? clock = null) : ObservableObject
{
    /// <summary>Above this the user is asked before pictures are downloaded only to look at them.</summary>
    private const int AskAboveMegabytes = 100;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CancellationTokenSource? _work;
    private Task _running = Task.CompletedTask;
    private (DateOnly Month, Market Country) _openedWith;
    private BulkRequest? _searched;
    private string _searchedPeriod = "";
    private int _overviewVersion;

    /// <summary>What was selected before extending that.</summary>
    private (DateOnly From, DateOnly To) _anchor;

    /// <summary>All months, the newest year first, with how many pictures of the chosen countries are missing.</summary>
    public IReadOnlyList<OverviewYearViewModel> Overview => field ??= Enumerable.Range(FirstMonth.Year, LastMonth.Year - FirstMonth.Year + 1).Reverse()
        .Select(y => new OverviewYearViewModel(y, Enumerable.Range(1, 12).Select(m => new OverviewMonthViewModel(new DateOnly(y, m, 1))).ToList())).ToList();

    private IEnumerable<OverviewMonthViewModel> OverviewMonths => Overview.SelectMany(y => y.Months);

    /// <summary>The overview is on screen, instead of the pictures that a search found.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial bool ShowsOverview { get; private set; } = true;

    public string Title => ShowsOverview ? "Download many"
        : IsBusy || Items.Count == 0 ? _searchedPeriod : string.Create(CultureInfo.InvariantCulture, $"{_searchedPeriod}, {Items.Count(i => i.IsMissing(_searched is { IncludeRejected: true })):N0} missing");

    /// <summary>Some months are selected; otherwise everything is about all of them.</summary>
    [ObservableProperty]
    public partial bool HasSelection { get; private set; }

    public string PeriodText => !HasSelection ? "All months"
        : From == To ? Name(From)
        : From.Year == To.Year && From.Month == 1 && To == Limit(new DateOnly(To.Year, 12, 1)) ? From.Year.ToString(CultureInfo.InvariantCulture)
        : $"{Name(From)} to {Name(To)}";

    private static string Name(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>Those that it is about and of which something can be known, the newest first.</summary>
    private List<OverviewMonthViewModel> SelectedMonths => OverviewMonths.Where(m => m.Exists && m.Month >= From && m.Month <= To).OrderByDescending(m => m.Month).ToList();
    private List<OverviewMonthViewModel> UncheckedMonths => SelectedMonths.Where(m => !m.IsChecked).ToList();
    public bool CanCheck => IsIdle && UncheckedMonths.Count > 0;
    public string CheckText => UncheckedMonths.Count is > 0 and var count ? $"Check {count} {(count == 1 ? "month" : "months")}" : SelectedMonths.Count > 0 ? "All checked" : "Check";
    public bool CanShowPictures => CanSearch && SelectedMonths.Count > 0;
    public bool CanDownloadMonths => CanSearch && SelectedMonths.Any(m => !m.IsChecked || m.Count!.Ready > 0 || IncludeRejected);
    private int UnsureInMonths => SelectedMonths.Sum(m => m.Count!.Unsure);
    public bool HasUnsureInMonths => UnsureInMonths > 0;
    public string CompareText => string.Create(CultureInfo.InvariantCulture, $"Compare {UnsureInMonths:N0}…");

    /// <summary>With the number only when that is what it will be.</summary>
    public string DownloadMonthsText => !OnlyEmptyDays && !IncludeRejected && UncheckedMonths.Count == 0 && SelectedMonths.Sum(m => m.Count!.Ready) is > 0 and var count
        ? string.Create(CultureInfo.InvariantCulture, $"Download {count:N0}…") : "Download…";
    public string OverviewSummary
    {
        get
        {
            var (months, notChecked) = (SelectedMonths, UncheckedMonths.Count);
            var missing = months.Where(m => m.IsChecked).Sum(m => m.Count!.Missing);
            return PeriodText + ": " + (months.Count == 0 ? "nothing is known of the chosen countries"
                : notChecked == months.Count ? "not checked yet"
                : (missing == 0 ? "nothing missing" : string.Create(CultureInfo.InvariantCulture, $"{missing:N0} missing") + (UnsureInMonths is > 0 and var unsure ? string.Create(CultureInfo.InvariantCulture, $", {unsure:N0} to compare first") : ""))
                    + (notChecked == 0 ? "" : $", {notChecked} {(notChecked == 1 ? "month" : "months")} not checked yet"));
        }
    }

    public IReadOnlyList<CountryChoice> Countries { get; } = Markets.InDisplayOrder(Markets.All).Select(m => new CountryChoice(m)).ToList();
    public SaveSizeViewModel SaveSize => saveSize;

    private DateOnly Limit(DateOnly month) => month > LastMonth ? LastMonth : month < FirstMonth ? FirstMonth : month;

    public DateOnly FirstMonth => DayScreenViewModel.FirstDay;
    public DateOnly LastMonth => MonthOf(DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));

    /// <summary>The first day of the first month.</summary>
    [ObservableProperty]
    public partial DateOnly From { get; private set; }

    /// <summary>The first day of the last month.</summary>
    [ObservableProperty]
    public partial DateOnly To { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(DownloadMonthsText))]
    public partial bool OnlyEmptyDays { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(DownloadMonthsText), nameof(CanDownloadMonths))]
    public partial bool IncludeRejected { get; set; }

    /// <summary>The missing pictures, newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    public partial ObservableCollection<DownloadItemViewModel> Items { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanSearch), nameof(CanDownload), nameof(CanUndo), nameof(CanCheck), nameof(CanShowPictures), nameof(CanDownloadMonths), nameof(CanAnswerAll), nameof(Title))]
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

    /// <summary>What the choices do without saying so.</summary>
    public string Hint
    {
        get
        {
            var later = ChosenCountries.Where(m => MonthOf(DayCatalog.KnownSince(m)) > From)
                .Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Name} since {DayCatalog.KnownSince(m):MMMM yyyy}")).ToList();
            return string.Join(" ", (string[])[
                .. later.Count == 0 ? (string[])[] : [$"Known only from later on: {string.Join(", ", later)}."],
                .. OnlyEmptyDays || IncludeRejected ? (string[])["The numbers do not take the ticks above into account; the pictures and the download do."] : []]);
        }
    }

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
        ShowsOverview = true;
        SelectMonths(MonthOf(month), MonthOf(month));
        foreach (var choice in Countries)
            choice.IsChosen = choice.Market == country;
    }

    /// <param name="extend">Everything from what was selected before up to these, too.</param>
    public void SelectMonths(DateOnly from, DateOnly to, bool extend = false)
    {
        (from, to) = (Limit(from), Limit(to));
        if (!extend || !HasSelection)
            _anchor = (from, to);
        Select(from < _anchor.From ? from : _anchor.From, to > _anchor.To ? to : _anchor.To, true);
    }

    public void SelectYear(int year, bool extend = false) => SelectMonths(new DateOnly(year, 1, 1), new DateOnly(year, 12, 1), extend);

    public void SelectAllMonths() => Select(FirstMonth, LastMonth, false);

    private void Select(DateOnly from, DateOnly to, bool isSelection)
    {
        (From, To, HasSelection) = (from, to, isSelection);
        foreach (var month in OverviewMonths)
            month.IsSelected = isSelection && month.Month >= from && month.Month <= to;
        OnPropertyChanged(nameof(Hint));
        NotifyOverview();
    }

    public void ChooseCountries(bool all)
    {
        foreach (var choice in Countries)
            choice.IsChosen = all;
    }

    private void OnChoiceChanged()
    {
        foreach (var name in (string[])[nameof(CountriesText), nameof(Hint), nameof(CanSearch)])
            OnPropertyChanged(name);
        _ = RefreshOverviewAsync();
    }

    /// <summary>Counts again, from what is known. When called several times in a row only the last one counts.</summary>
    public async Task RefreshOverviewAsync()
    {
        var version = ++_overviewVersion;
        await Task.Yield();
        if (version != _overviewVersion)
            return;
        var (countries, from, to) = (ChosenCountries.ToList(), FirstMonth, LastMonth);
        var counts = await Task.Run(() => overview.Count(countries, from, to));
        if (version != _overviewVersion)
            return;
        foreach (var month in OverviewMonths)
            month.Count = counts.GetValueOrDefault(month.Month);
        NotifyOverview();
    }

    private void NotifyOverview()
    {
        foreach (var name in (string[])[nameof(CanCheck), nameof(CheckText), nameof(CanShowPictures), nameof(CanDownloadMonths), nameof(DownloadMonthsText), nameof(HasUnsureInMonths), nameof(CompareText), nameof(OverviewSummary)])
            OnPropertyChanged(name);
    }

    /// <summary>Looks at the selected months that are not known yet, the newest first. Saves nothing.</summary>
    /// <param name="confirm">Asks the user whether to go on, when that means a large download.</param>
    public Task CheckAsync(Func<string, Task<bool>> confirm) => RunAsync(async ct =>
    {
        await RefreshOverviewAsync();
        Message = "";
        var (countries, months) = (ChosenCountries.ToList(), UncheckedMonths);
        // Countries share most pictures, which are downloaded once: each further one adds about a fifth of a month.
        var megabytes = months.Sum(m => 0.8 + 0.2 * m.Count!.Unchecked) * 30 * 0.05;
        if (megabytes >= AskAboveMegabytes && !await confirm(string.Create(CultureInfo.InvariantCulture,
                $"To know what is missing, the pictures of {months.Count:N0} months have to be looked at. That downloads about {GetSizeText(megabytes)} in small versions and can take a while. You can stop at any time; what was checked is remembered.")))
            return;

        var (done, failed) = (0, 0);
        foreach (var month in months)
        {
            Message = string.Create(CultureInfo.InvariantCulture, $"Checking {month.Month:MMMM yyyy}, {done + 1:N0} of {months.Count:N0}");
            var result = await Task.Run(async () => (Failures: await overview.CheckAsync(countries, month.Month, ct), Counts: overview.Count(countries, month.Month, month.Month)), ct);
            if (result.Failures > 0)
                failed++;
            month.Count = result.Counts.GetValueOrDefault(month.Month);
            NotifyOverview();
            Progress = 100.0 * ++done / months.Count;
        }
        Message = failed == 0 ? "" : $"{failed} {(failed == 1 ? "month" : "months")} could not be checked completely. Checking again tries only those.";
    }, "Stopped. Checking again goes on from here.");

    /// <summary>From the pictures back to the overview.</summary>
    /// <returns>Whether there was a way back; otherwise the page is to be left.</returns>
    public bool GoBack()
    {
        if (ShowsOverview)
            return false;
        ShowsOverview = true;
        if (IsIdle)
            Message = ""; // it was about the pictures
        _ = RefreshOverviewAsync();
        return true;
    }

    /// <summary>Shows the missing pictures of the selected months. Saves nothing.</summary>
    /// <param name="confirm">Asks the user whether to go on, when that means a large download.</param>
    public Task SearchAsync(Func<string, Task<bool>> confirm) => RunAsync(async ct =>
    {
        ShowsOverview = false;
        try
        {
            if (await FindAsync(confirm, ct) is { } plan)
                Message = Describe(plan);
            else
                ShowsOverview = true;
        }
        catch (OperationCanceledException)
        {
            ShowsOverview = true;
            throw;
        }
    }, "Stopped. Show pictures goes on from here.");

    /// <summary>Shows the missing pictures, with those first that look like a known one.</summary>
    public Task CompareAsync(Func<string, Task<bool>> confirm)
    {
        Sort = DownloadSort.LookalikesFirst;
        return SearchAsync(confirm);
    }

    /// <summary>Saves everything that is missing in the selected months, except for what may be known already.</summary>
    /// <param name="confirmLooking">Asks the user whether to go on, when a lot has to be downloaded to find out what is missing.</param>
    /// <param name="confirmSaving">Asks whether to save what was found.</param>
    public Task DownloadMonthsAsync(Func<string, Task<bool>> confirmLooking, Func<string, Task<bool>> confirmSaving) => RunAsync(async ct =>
    {
        var period = PeriodText;
        if (await FindAsync(confirmLooking, ct) is not { } plan)
            return;
        var wanted = Wanted;
        var unsure = plan.Pictures.Count(p => p.Similar is not null);
        if (wanted.Count == 0)
        {
            Message = $"{period}: {Describe(plan)}";
            if (unsure == 0)
                return;
            // Leads to what is to be done; otherwise it would look as if nothing had happened.
            Sort = DownloadSort.LookalikesFirst;
            ShowsOverview = false;
            Message = $"Nothing to download yet: {(unsure == 1 ? "this one looks like a picture" : string.Create(CultureInfo.InvariantCulture, $"these {unsure:N0} look like pictures"))} you know. Say Same or Diff first.";
            return;
        }

        var question = string.Create(CultureInfo.InvariantCulture, $"{period}: {wanted.Count:N0} {(wanted.Count == 1 ? "picture" : "pictures")}, about {GetSizeText(wanted.Sum(GetMegabytes))}.")
            + (unsure == 0 ? "" : $" {LeftOut(unsure)}")
            + (plan.Failures == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" {plan.Failures:N0} could not be loaded and are not among them."));
        Message = "";
        if (!await confirmSaving(question))
            return;
        ct.ThrowIfCancellationRequested();
        await SaveAsync(wanted, ct);
        if (unsure > 0)
            Message += $" {LeftOut(unsure)}";
    }, "Stopped. Download goes on from here.");

    private static string LeftOut(int unsure) => (unsure == 1 ? "1 looks like a picture you know and is" : string.Create(CultureInfo.InvariantCulture, $"{unsure:N0} look like pictures you know and are"))
        + " left out: Show pictures lets you compare.";

    /// <summary>Finds the missing pictures of the selected months.</summary>
    /// <returns>Null when the user did not want to.</returns>
    private async Task<BulkPlan?> FindAsync(Func<string, Task<bool>> confirm, CancellationToken ct)
    {
        _searchedPeriod = PeriodText;
        OnPropertyChanged(nameof(Title));
        SetItems([]);
        Message = "Loading the lists…";
        var request = new BulkRequest(From, To, ChosenCountries.ToList(), OnlyEmptyDays, IncludeRejected);
        var loading = Report("Loading the lists:", ct);
        var list = await Task.Run(() => planner.ListAsync(request, loading, ct), ct);
        if (list.Megabytes >= AskAboveMegabytes && !await confirm(string.Create(CultureInfo.InvariantCulture,
                $"To know which pictures you have already, {list.NotSeen:N0} have to be looked at. That downloads about {GetSizeText(list.Megabytes)}. What they look like is remembered, so the next time is quick.")))
        {
            Message = "";
            return null;
        }

        var progress = Report("Looking at", ct); // here, so that it reports to this thread
        var plan = await Task.Run(() => planner.ExamineAsync(request, list, progress, ct), ct);
        _searched = request;
        if (list.Failures == 0 && !request.OnlyEmptyDays) // then it was everything
            await Task.Run(() =>
            {
                for (var month = request.From; month <= request.To; month = month.AddMonths(1))
                    overview.Record(request.Countries, month, list.Images);
            }, ct);
        _ = RefreshOverviewAsync();
        SetItems(plan.Pictures.Select(p => new DownloadItemViewModel(p, new PictureViewModel(p.Status, p.Images, p.Similar, library, saver, picturesFolder))));
        return plan;
    }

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
        return wanted.Count == 0 ? Task.CompletedTask : RunAsync(ct => SaveAsync(wanted, ct), "");
    }

    private async Task SaveAsync(List<DownloadItemViewModel> wanted, CancellationToken ct)
    {
        var byPicture = wanted.ToDictionary(i => i.Found);
        foreach (var item in wanted)
            (item.Problem, item.ProblemDetails) = ("", "");
        int saved = 0, failed = 0;
        var isDone = false;
        Message = "Downloading…";
        // Comes back to the screen's thread, so nothing here runs at the same time.
        var progress = new Progress<BulkResult>(result =>
        {
            var item = byPicture[result.Picture];
            (item.Problem, item.ProblemDetails) = (result.Problem ?? "", result.Details ?? "");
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
        var reasons = wanted.Where(i => i.Problem.Length > 0 && !i.Picture.IsOwned).GroupBy(i => i.Problem).OrderByDescending(g => g.Count()).ToList();
        var problems = reasons.Sum(g => g.Count());
        Message = string.Create(CultureInfo.InvariantCulture, $"Saved {count:N0} of {wanted.Count:N0}.")
            + (problems > 0 ? $" {problems} could not be downloaded ({string.Join(", ", reasons.Select(g => reasons.Count == 1 ? g.Key : $"{g.Key}: {g.Count()}"))}); Download tries again." : "") + end;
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
        // The known one may have been merged with another meanwhile.
        if ((library.FindSimilar(item.Picture.PictureId) ?? item.Picture.Similar) is not { } similar || !item.Picture.HasSimilar)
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

    private List<DownloadItemViewModel> Unsure => Items.Where(i => i.Picture.HasSimilar).ToList();
    public bool HasUnsure => Unsure.Count > 0;
    public bool CanAnswerAll => IsIdle && HasUnsure;
    public string UnsureText => string.Create(CultureInfo.InvariantCulture, $"{Unsure.Count:N0} to compare");

    /// <summary>One answer for all that still wait for one.</summary>
    /// <param name="confirm">Asks the user whether to go on, because it cannot be undone.</param>
    public Task AnswerAllSimilarAsync(bool isSame, Func<string, Task<bool>> confirm) => RunAsync(async ct =>
    {
        var unsure = Unsure;
        var count = string.Create(CultureInfo.InvariantCulture, $"{unsure.Count:N0} {(unsure.Count == 1 ? "picture" : "pictures")}");
        if (unsure.Count == 0 || !await confirm(isSame
                ? $"{count} will count as the known one beside it, and will not be offered again. This cannot be undone."
                : $"{count} will count as different from the known one beside it, and will be ticked for download. This cannot be undone."))
            return;
        ct.ThrowIfCancellationRequested();
        Message = "";
        var done = 0;
        // Comes back to the screen's thread. What was not reached when it is stopped still waits for an answer.
        var progress = new Progress<(DownloadItemViewModel Item, PictureStatus? Next)>(answered =>
        {
            if (isSame)
            {
                Items.Remove(answered.Item);
            }
            else
            {
                answered.Item.Picture.SetSimilar(answered.Next);
                answered.Item.IsChosen = answered.Item.CanBeChosen;
            }
            done++;
            if (IsBusy)
                Progress = 100.0 * done / unsure.Count;
            NotifyChosen();
        });
        await Task.Run(() => Parallel.ForEachAsync(unsure, new ParallelOptions { MaxDegreeOfParallelism = isSame ? 1 : 8, CancellationToken = ct }, async (item, token) =>
        {
            var picture = item.Picture.PictureId;
            var known = (library.FindSimilar(picture) ?? item.Picture.Similar!).PictureId;
            if (isSame)
            {
                library.ConfirmSame(known, picture);
                ((IProgress<(DownloadItemViewModel, PictureStatus?)>)progress).Report((item, null));
                return;
            }
            library.ConfirmNew(picture, known);
            // It may still be another crop of a saved one, which the user has not seen beside it.
            var next = (await days.ExamineAsync(item.Found.Images[0], _ => true, token))?.Similar;
            ((IProgress<(DownloadItemViewModel, PictureStatus?)>)progress).Report((item, next));
        }), ct);
        await Task.Yield(); // the last reports come first
        var left = Unsure.Count;
        Message = $"{count} marked as {(isSame ? "the same" : "different")}."
            + (left == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" {left:N0} also {(left == 1 ? "looks" : "look")} like another one that you know."));
    }, "Stopped. The others still wait for an answer.");

    [ObservableProperty]
    public partial DownloadSort Sort { get; set; }

    partial void OnSortChanged(DownloadSort value) => Items = new ObservableCollection<DownloadItemViewModel>(InOrder(Items));

    private IEnumerable<DownloadItemViewModel> InOrder(IEnumerable<DownloadItemViewModel> items) => Sort switch
    {
        DownloadSort.Oldest => items.OrderBy(i => i.Found.Images[0].Date),
        DownloadSort.LookalikesFirst => items.OrderByDescending(i => i.Picture.HasSimilar).ThenByDescending(i => i.Found.Images[0].Date),
        _ => items.OrderByDescending(i => i.Found.Images[0].Date),
    };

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
        _ = RefreshOverviewAsync();
    }

    private void SetItems(IEnumerable<DownloadItemViewModel> items)
    {
        Items = new ObservableCollection<DownloadItemViewModel>(InOrder(items));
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
        foreach (var name in (string[])[nameof(CanDownload), nameof(DownloadText), nameof(AreAllChosen), nameof(HasItems), nameof(Title), nameof(HasUnsure), nameof(CanAnswerAll), nameof(UnsureText)])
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

    /// <summary>Averages. Older pictures are there in one size only.</summary>
    private double GetMegabytes(DownloadItemViewModel item) => item.Found.Images[0] is { BingId: null } older && !(PeapixSource.IsFrom(older) && PeapixSource.IsLarge(older))
        ? PeapixSource.IsFrom(older) ? 0.25 : 0.75 : saveSize.Size == Core.SaveSize.FourK ? 3.6 : 0.33;

    private static string GetSizeText(double megabytes) =>
        megabytes >= 1000 ? string.Create(CultureInfo.InvariantCulture, $"{megabytes / 1000:0.0} GB") : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, megabytes):0} MB");

    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);
}

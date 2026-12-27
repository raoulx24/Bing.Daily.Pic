using System.Collections.ObjectModel;
using System.Globalization;
using BingDaily.Core;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BingDaily.App.ViewModels;

/// <summary>One of the different pictures of a day, for its dot and for the details.</summary>
/// <param name="country">The chosen one.</param>
public sealed class ArchivePictureViewModel(DayPicture picture, Market country)
{
    public Market Country => country;
    public bool IsCurrent { get; } = picture.Images.Any(i => i.Market == country);
    public DayPicture Picture => picture;
    public string Caption => picture.Images[0].Caption;
    public IReadOnlyList<Market> Countries { get; } = Markets.InDisplayOrder(picture.Images.Select(i => i.Market));
    public IReadOnlyList<Uri> ThumbnailUrls { get; } = ImageDownloader.DisplayUrls(picture.Images[0], 640).ToList();
    public bool IsOwned => picture.Status.IsOwned;
    public bool IsRejected => picture.Status.IsRejected && !IsOwned;

    /// <summary>Also when and under which country it was saved, which may be another one.</summary>
    public string StateText => !IsOwned ? IsRejected ? "Rejected" : "Not saved"
        : picture.Status.Files.FirstOrDefault(f => f.Date is not null) is { Date: { } date } file
            ? $"Have it: {date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} {file.Market?.Code}".TrimEnd() : "Have it";
}

/// <summary>A cell of the month calendar: what the chosen country showed that day. Cells outside the month have no date.</summary>
public sealed partial class ArchiveDayViewModel(DateOnly? date, MarketImage? image, int savedCount) : ObservableObject
{
    public DateOnly? Date => date;
    public MarketImage? Image => image;
    public bool IsInMonth => date is not null;
    public string DayNumber => date?.Day.ToString(CultureInfo.InvariantCulture) ?? "";
    public string Caption => image?.Caption ?? "";
    public IReadOnlyList<Uri> ThumbnailUrls { get; } = image is null ? [] : ImageDownloader.DisplayUrls(image, 640).ToList();

    /// <summary>What the history knows about the picture; null until it has been looked up.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mark), nameof(IsOwned), nameof(ImageOpacity), nameof(HasNothing), nameof(AccessibleName))]
    public partial PictureStatus? Status { get; set; }

    /// <summary>How many saved pictures, from any country, are dated this day.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mark), nameof(HasNothing), nameof(AccessibleName))]
    public partial int SavedCount { get; set; } = savedCount;

    public bool IsOwned => Status?.IsOwned == true;
    public double ImageOpacity => Status is { IsRejected: true, IsOwned: false } ? 0.3 : 1;

    /// <summary>Nothing was saved from this day, and what is shown here is not in the collection either.</summary>
    public bool HasNothing => image is not null && Status is not null && !IsOwned && SavedCount == 0;

    public string Mark =>
        IsOwned ? "✓ Have it"
        : Status?.IsRejected == true ? "Rejected"
        : SavedCount > 0 ? $"{SavedCount} from other countries"
        : HasNothing ? "Nothing saved" : "";

    /// <summary>All different pictures of the day, that of the chosen country first; empty until they are known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeveral), nameof(HasPictures), nameof(AccessibleName))]
    public partial IReadOnlyList<ArchivePictureViewModel> Pictures { get; set; } = [];

    public bool HasPictures => Pictures.Count > 0;

    /// <summary>Not every country showed the same.</summary>
    public bool HasSeveral => Pictures.Count > 1;

    public string AccessibleName => date is null ? "" : $"{date.Value.ToString("d MMMM", CultureInfo.InvariantCulture)}, {Caption}, {Mark}"
        + (HasSeveral ? $", {Pictures.Count} different pictures, {Pictures.Count(p => p.IsOwned)} saved" : "");
}

/// <summary>
/// A month of one country as a calendar, to spot days worth going back to. Like everywhere in the app the newest comes first:
/// the last day of the month is at the top left.
/// </summary>
public sealed partial class ArchiveScreenViewModel(
    DayCatalog catalog, DayService days, PictureLibrary library, TimeProvider? clock = null, MonthOverview? overview = null) : ObservableObject
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CancellationTokenSource? _loading;
    private int _shownVersion;

    public IReadOnlyList<Market> Countries { get; } = [Markets.Global, .. Markets.All.Where(m => m != Markets.Global)];
    public IReadOnlyList<int> Years => Enumerable.Range(DayScreenViewModel.FirstDay.Year, Today.Year - DayScreenViewModel.FirstDay.Year + 1).Reverse().ToList();
    public ObservableCollection<ArchiveDayViewModel> Cells { get; } = [];

    [ObservableProperty]
    public partial Market Country { get; private set; } = Markets.Global;

    /// <summary>The first day of the month shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Year))]
    [NotifyCanExecuteChangedFor(nameof(PreviousMonthCommand), nameof(NextMonthCommand))]
    public partial DateOnly Month { get; private set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; private set; } = "";

    [ObservableProperty]
    public partial string Note { get; private set; } = "";

    public bool HasProblem => Problem.Length > 0;
    public string Title => Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
    public int Year => Month.Year;
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    /// <summary>Call when the screen is shown: loads the current month the first time, later only updates the marks.</summary>
    public async Task ShowAsync()
    {
        if (Month == default)
            await GoToAsync(Country, Today);
        else if (!IsLoading && library.Version != _shownVersion)
            RefreshMarks();
    }

    // Concurrent, so that one can browse on without waiting for each month to load.
    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private Task PreviousMonthAsync() => GoToAsync(Country, Month.AddMonths(-1));
    private bool CanGoBack => Month > DayScreenViewModel.FirstDay;

    [RelayCommand(CanExecute = nameof(CanGoForward), AllowConcurrentExecutions = true)]
    private Task NextMonthAsync() => GoToAsync(Country, Month.AddMonths(1));
    private bool CanGoForward => Month != default && Month.AddMonths(1) <= Today;

    /// <summary>Where the keyboard starts: today, or in other months the last day.</summary>
    public DateOnly DefaultDay => Limit(Month.AddMonths(1).AddDays(-1));

    /// <summary>The nearest day of which there can be a picture.</summary>
    public DateOnly Limit(DateOnly date) => date > Today ? Today : date < DayScreenViewModel.FirstDay ? DayScreenViewModel.FirstDay : date;

    public Task ShowMonthAsync(DateOnly date) => GoToAsync(Country, date);

    public Task ChooseCountryAsync(Market country) => country == Country ? Task.CompletedTask : GoToAsync(country, Month);

    public Task ChooseYearAsync(int year) => year == Year ? Task.CompletedTask : GoToAsync(Country, new DateOnly(year, Month.Month, 1));

    private async Task GoToAsync(Market country, DateOnly date)
    {
        date = Limit(date);

        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var ct = loading.Token;
        Country = country;
        var month = Month = new DateOnly(date.Year, date.Month, 1);
        IsLoading = true;
        Problem = Note = "";
        ShowCells([]);

        try
        {
            var (images, failure) = await Task.Run(() => catalog.GetMonthAsync(country, month.Year, month.Month, ct), ct);
            if (ct.IsCancellationRequested)
                return;
            ShowCells(images);
            if (failure is not null)
                Problem = images.Count == 0 ? "The month could not be loaded. Are you online?" : "Some days could not be loaded.";
            else if (images.Count == 0)
                Note = month.AddMonths(1) > DayCatalog.KnownSince(country) ? "No pictures are known for this month."
                    : string.Create(CultureInfo.InvariantCulture, $"{country.Name}: pictures are known since {DayCatalog.KnownSince(country):MMMM yyyy}.");

            // The pictures are already on screen; what the history knows about them follows one by one.
            await Task.WhenAll(Cells.Where(c => c.Image is not null).ToList().Select(async cell =>
            {
                var status = await Task.Run(() => days.IdentifyAsync(cell.Image!, ct), ct);
                if (ct.IsCancellationRequested)
                    return;
                cell.Status = status;
                if (status is not null) // the others follow
                    cell.Pictures = [new ArchivePictureViewModel(new DayPicture(status, [cell.Image!], []), country)];
            }));
            RefreshMarks();
            if (images.Count > 0 || failure is null) // otherwise the others will hardly do better
                await ShowOthersAsync(images, failure, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (_loading == loading)
                IsLoading = false;
        }
    }

    /// <summary>Finds out which other pictures there were each day, because some countries had their own.</summary>
    private async Task ShowOthersAsync(IReadOnlyList<MarketImage> shown, MarketFailure? failure, CancellationToken ct)
    {
        var (country, month) = (Country, Month);
        var others = await Task.Run(() => Task.WhenAll(Markets.All.Where(m => m != country && month.AddMonths(1) > DayCatalog.KnownSince(m))
            .Select(m => catalog.GetMonthAsync(m, month.Year, month.Month, ct))), ct);
        ct.ThrowIfCancellationRequested();
        var failed = others.Select(o => o.Failure).Append(failure).OfType<MarketFailure>().Select(f => f.Market).ToList();
        if (failed.Count > 0 && !HasProblem)
            Problem = "Could not load what these showed: " + string.Join(", ", failed.Select(m => m.Name));

        var cells = Cells.Where(c => c.IsInMonth).ToDictionary(c => c.Date!.Value);
        await foreach (var (date, pictures) in days.GetPicturesAsync([.. shown, .. others.SelectMany(o => o.Images)], ct))
        {
            ct.ThrowIfCancellationRequested();
            if (cells.TryGetValue(date, out var cell))
                cell.Pictures = DayScreenViewModel.InDisplayOrder(pictures).OrderBy(p => p.Images.All(i => i.Market != country))
                    .Select(p => new ArchivePictureViewModel(p, country)).ToList();
        }
        RefreshMarks(); // something may have been saved meanwhile
        if (overview is not null)
            await Task.Run(() => overview.Record(Markets.All.Except(failed).ToList(), month, [.. shown, .. others.SelectMany(o => o.Images)]), ct);
    }

    private void ShowCells(IReadOnlyList<MarketImage> images)
    {
        var byDate = images.ToDictionary(i => i.Date);
        var saved = CountSaved();
        var last = Month.AddMonths(1).AddDays(-1);
        var blanksBefore = (7 - (int)last.DayOfWeek) % 7; // weeks end on Sunday, which is on the left

        Cells.Clear();
        for (var i = 0; i < blanksBefore; i++)
            Cells.Add(new ArchiveDayViewModel(null, null, 0));
        for (var date = last; date >= Month; date = date.AddDays(-1))
            Cells.Add(new ArchiveDayViewModel(date, byDate.GetValueOrDefault(date), saved.GetValueOrDefault(date)));
    }

    private void RefreshMarks()
    {
        _shownVersion = library.Version;
        var saved = CountSaved();
        foreach (var cell in Cells.Where(c => c.IsInMonth))
        {
            cell.SavedCount = saved.GetValueOrDefault(cell.Date!.Value);
            if (cell.Status is { } status)
                cell.Status = library.FindStatus(status.PictureId);
            if (cell.HasPictures)
                cell.Pictures = cell.Pictures.Select(p => library.FindStatus(p.Picture.Status.PictureId) is { } now
                    ? new ArchivePictureViewModel(p.Picture with { Status = now }, Country) : p).ToList();
        }

        var known = Cells.Where(c => c.Status is not null).ToList();
        if (known.Count > 0)
            Note = $"Something saved from {known.Count(c => !c.HasNothing && (c.IsOwned || c.SavedCount > 0))} of {known.Count} days";
    }

    private Dictionary<DateOnly, int> CountSaved() =>
        library.GetFiles().Select(f => f.Date).OfType<DateOnly>().CountBy(d => d).ToDictionary();
}

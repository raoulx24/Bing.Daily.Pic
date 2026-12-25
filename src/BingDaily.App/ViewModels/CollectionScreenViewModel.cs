using System.Globalization;
using BingDaily.Core;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>A month of the collection, for jumping to it.</summary>
/// <param name="First">Where it starts in the list of pictures.</param>
public sealed record Period(DateOnly Month, int First)
{
    public string Text => Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>Everything saved, each picture once; or everything rejected, to change one's mind.</summary>
public sealed partial class CollectionScreenViewModel(
    DayCatalog catalog, DayService days, PictureLibrary library, PictureSaver saver, string picturesFolder, SettingsStore? settings = null) : ObservableObject
{
    public const string AnyYear = "All years", AnyCountry = "All countries";
    public const string NewestFirst = "Newest first", OldestFirst = "Oldest first", RecentlySaved = "Recently saved", NameUp = "Name A–Z", NameDown = "Name Z–A";

    private List<PictureViewModel> _all = [];
    private int _loadedVersion = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(IsEmpty))]
    public partial IReadOnlyList<PictureViewModel> Pictures { get; private set; } = [];

    /// <summary>The months in the order of the list; none when it is not in the order of the days.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Period> Periods { get; private set; } = [];

    public const int MinColumns = 2, MaxColumns = 7;

    /// <summary>Pictures per row, remembered between runs.</summary>
    public int Columns
    {
        get => field;
        set
        {
            value = Math.Clamp(value, MinColumns, MaxColumns);
            if (!SetProperty(ref field, value))
                return;
            settings?.Update(s => s with { CollectionColumns = value });
        }
    } = Math.Clamp(settings?.Current.CollectionColumns ?? 4, MinColumns, MaxColumns);

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> Years { get; private set; } = [AnyYear];

    public IReadOnlyList<string> Countries { get; } = [AnyCountry, .. Markets.OfFiles.Select(m => m.Code)];

    [ObservableProperty]
    public partial string Year { get; set; } = AnyYear;

    /// <summary>Under which country it was saved, or for rejected ones, where it was shown.</summary>
    [ObservableProperty]
    public partial string Country { get; set; } = AnyCountry;

    public IReadOnlyList<string> Sorts { get; } = [NewestFirst, OldestFirst, RecentlySaved, NameUp, NameDown];

    [ObservableProperty]
    public partial string Sort { get; set; } = NewestFirst;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool ShowsRejected { get; set; }

    public bool IsEmpty => Pictures.Count == 0 && !IsLoading;

    public string Summary
    {
        get
        {
            var pictures = string.Create(CultureInfo.InvariantCulture, $"{Pictures.Count:N0} {(Pictures.Count == 1 ? "picture" : "pictures")}");
            if (ShowsRejected)
                return pictures + " rejected";
            var files = Pictures.SelectMany(p => p.Status.Files).ToList();
            return string.Create(CultureInfo.InvariantCulture, $"{pictures} in {files.Count:N0} {(files.Count == 1 ? "file" : "files")}, {files.Sum(f => f.Size) / 1024.0 / 1024.0:N0} MB");
        }
    }

    /// <summary>Call when the screen is shown; reloads only when something changed.</summary>
    public async Task ShowAsync()
    {
        while (_loadedVersion != library.Version && !IsLoading)
        {
            IsLoading = true;
            try
            {
                var version = library.Version;
                _all = await Task.Run(() => library.GetCollection()
                    .Select(p => new PictureViewModel(p.Status, InSavedLanguage(p.Status, p.Images), null, library, saver, picturesFolder) { PrefersFile = true })
                    .ToList());
                _loadedVersion = version;

                var year = Year;
                Years = [AnyYear, .. _all.Select(p => p.Day?.Year).OfType<int>().Distinct().OrderDescending().Select(y => y.ToString(CultureInfo.InvariantCulture))];
                Year = Years.Contains(year) ? year : AnyYear;
            }
            finally
            {
                IsLoading = false;
            }
            Filter();
        }
    }

    /// <summary>
    /// A picture saved with an English name may so far be known only from, say, the German archive. Then its own name is better
    /// than the German caption, until <see cref="LoadDetailsAsync"/> finds the right one.
    /// </summary>
    private static IReadOnlyList<MarketImage> InSavedLanguage(PictureStatus status, IReadOnlyList<MarketImage> images)
    {
        var languages = status.Files.Select(f => f.Market?.Language).OfType<string>().ToHashSet();
        return languages.Count == 0 || images.Any(i => languages.Contains(i.Market.Language)) ? images : [];
    }

    /// <summary>
    /// Files saved by the old app come without a description. Finds the original publication by date and country,
    /// and uses it when it really is this picture.
    /// </summary>
    public Task LoadDetailsAsync(PictureViewModel picture) =>
        picture.LoadDetailsAsync(() => picture.HasImages ? picture.FindDescriptionAsync(catalog) : FindPublicationAsync(picture));

    private async Task FindPublicationAsync(PictureViewModel picture)
    {
        foreach (var file in picture.Status.Files)
        {
            if (file is not { Market: { } market, Date: { } date })
                continue;
            var status = await Task.Run(async () => await catalog.FindAsync(market, date) is { } image ? await days.IdentifyAsync(image) : null);
            if (status?.PictureId != picture.PictureId)
                continue;
            picture.SetImages(library.GetAppearances(picture.PictureId));
            return;
        }
    }

    partial void OnYearChanged(string value) => Filter();
    partial void OnCountryChanged(string value) => Filter();
    partial void OnSortChanged(string value) => Filter();
    partial void OnSearchChanged(string value) => Filter();
    partial void OnShowsRejectedChanged(bool value) => Filter();

    private void Filter()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Pictures = InOrder(_all.Where(p =>
            (ShowsRejected ? p.IsRejected : p.IsOwned)
            && (Year == AnyYear || p.Day?.Year.ToString(CultureInfo.InvariantCulture) == Year)
            && (Country == AnyCountry || (p.IsOwned ? p.Status.Files.Any(f => f.Market?.Code == Country) : p.Countries.Split("  ").Contains(Country)))
            && words.All(w => Matches(p, w)))).ToList();
        Periods = Sort is NewestFirst or OldestFirst ? GetPeriods() : [];
    }

    private List<Period> GetPeriods()
    {
        var periods = new List<Period>();
        for (var i = 0; i < Pictures.Count; i++)
            if (Pictures[i].Day is { } day && (periods.Count == 0 || periods[^1].Month != new DateOnly(day.Year, day.Month, 1)))
                periods.Add(new Period(new DateOnly(day.Year, day.Month, 1), i));
        return periods;
    }

    private IEnumerable<PictureViewModel> InOrder(IEnumerable<PictureViewModel> pictures)
    {
        var byName = StringComparer.InvariantCultureIgnoreCase;
        return (Sort switch
        {
            OldestFirst => pictures.OrderBy(p => p.Day is null).ThenBy(p => p.Day), // those without a day come last either way
            RecentlySaved => pictures.OrderByDescending(p => p.IsOwned ? p.Status.Files.Max(f => f.ModifiedUtc) : p.Status.RejectedAt?.UtcDateTime),
            NameUp => pictures.OrderBy(p => p.Caption, byName),
            NameDown => pictures.OrderByDescending(p => p.Caption, byName),
            _ => pictures.OrderByDescending(p => p.Day),
        }).ThenBy(p => p.PictureId);
    }

    /// <summary>Ignores case and accents, so that "goreme" finds "Göreme".</summary>
    private static bool Matches(PictureViewModel picture, string word) =>
        picture.Status.Files.Select(f => f.Path).Append(picture.Caption).Append(picture.Headline).Any(text =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
}

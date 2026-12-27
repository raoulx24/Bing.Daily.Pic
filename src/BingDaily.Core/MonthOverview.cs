using System.Globalization;
using System.Text.Json;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core;

/// <param name="Missing">How many different pictures are neither saved nor rejected, as far as known.</param>
/// <param name="Unchecked">Of how many of the countries it is not known yet what they showed.</param>
/// <param name="Unsure">How many of the missing ones look like a known one, and wait for the user to compare them.</param>
public sealed record MonthCount(int Missing, int Unchecked, int Unsure = 0)
{
    /// <summary>How many could be downloaded right away.</summary>
    public int Ready => Missing - Unsure;
}

/// <summary>
/// How many pictures are missing in each month. That can only be told for months of which every picture has been looked at,
/// so this remembers which those are. What they showed is in the history.
/// </summary>
public sealed class MonthOverview(DayCatalog catalog, DayService days, PictureLibrary library, string path, TimeProvider? clock = null)
{
    /// <summary>After this many days all countries have published and the archive has it.</summary>
    private const int SettledAfterDays = 5;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateOnly> _checkedOn = []; // for months that are not settled yet
    private HashSet<string>? _checked;

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    /// <summary>Whether anything can be known of what the market showed that month.</summary>
    public static bool Covers(Market market, DateOnly month) => month.AddMonths(1) > DayCatalog.KnownSince(market);

    /// <summary>By the first day of each month from one to the other. Months of which nothing can be known are left out.</summary>
    public IReadOnlyDictionary<DateOnly, MonthCount> Count(IReadOnlyCollection<Market> countries, DateOnly from, DateOnly to)
    {
        var codes = countries.Select(m => m.Code).ToHashSet();
        var shown = library.GetShown(from, to.AddMonths(1).AddDays(-1)).Where(s => codes.Contains(s.Market)).ToLookup(s => new DateOnly(s.Date.Year, s.Date.Month, 1));
        var counts = new Dictionary<DateOnly, MonthCount>();
        for (var month = from; month <= to; month = month.AddMonths(1))
        {
            var covered = countries.Where(m => Covers(m, month)).ToList();
            if (covered.Count == 0)
                continue;
            var known = shown[month].Select(s => s.Market).ToHashSet(); // empty when the history was started anew
            counts[month] = new MonthCount(shown[month].Where(s => s.IsMissing).Select(s => s.PictureId).Distinct().Count(),
                covered.Count(m => !known.Contains(m.Code) || !IsChecked(m, month)),
                shown[month].Where(s => s is { IsMissing: true, IsUnsure: true }).Select(s => s.PictureId).Distinct().Count());
        }
        return counts;
    }

    /// <summary>Looks at what the countries showed that month, unless that is known already.</summary>
    /// <returns>Of how many countries it could not be found out completely.</returns>
    public async Task<int> CheckAsync(IReadOnlyCollection<Market> countries, DateOnly month, CancellationToken ct = default)
    {
        var unknown = countries.Where(m => Count([m], month, month).TryGetValue(month, out var count) && count.Unchecked > 0).ToList();
        if (unknown.Count == 0)
            return 0;
        var lists = await Task.WhenAll(unknown.Select(m => catalog.GetMonthAsync(m, month.Year, month.Month, ct)));
        var images = lists.SelectMany(l => l.Images).Where(i => i.Date <= Today).ToList();
        // It is only about what this leaves in the history.
        var missing = new Dictionary<long, MarketImage>();
        await foreach (var (_, pictures) in days.GetPicturesAsync(images, ct))
            foreach (var picture in pictures.Where(p => IsMissing(p.Status)))
                missing.TryAdd(picture.Status.PictureId, picture.Images[0]);
        await Parallel.ForEachAsync(missing.Values, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (image, token) => await days.ExamineAsync(image, IsMissing, token));
        var loaded = unknown.Except(lists.Select(l => l.Failure?.Market).OfType<Market>()).ToList();
        return unknown.Count - Record(loaded, month, images);

        static bool IsMissing(PictureStatus status) => status is { IsOwned: false, IsRejected: false };
    }

    /// <summary>Call after pictures of a month were looked at; remembers the countries of which that worked for all.</summary>
    /// <param name="images">Everything that these countries showed that month.</param>
    /// <returns>How many countries those are.</returns>
    public int Record(IReadOnlyCollection<Market> countries, DateOnly month, IReadOnlyCollection<MarketImage> images)
    {
        var next = month.AddMonths(1);
        var known = library.GetShown(month, next.AddDays(-1)).Select(s => (s.Market, s.Date)).ToHashSet();
        var shown = images.Where(i => i.Date >= month && i.Date < next && i.Date <= Today).ToLookup(i => i.Market.Code);
        var complete = countries.Where(m => shown[m.Code].Any() && shown[m.Code].All(i => known.Contains((m.Code, i.Date)))).ToList();
        lock (_lock)
        {
            var all = Load();
            var isSettled = next.AddDays(SettledAfterDays) <= Today;
            var isChanged = false;
            foreach (var key in complete.Select(m => Key(m, month)))
            {
                if (isSettled)
                    isChanged |= all.Add(key);
                else
                    _checkedOn[key] = Today;
            }
            if (isChanged)
                Save(all);
        }
        return complete.Count;
    }

    private bool IsChecked(Market market, DateOnly month)
    {
        var key = Key(market, month);
        lock (_lock)
            return Load().Contains(key) || _checkedOn.TryGetValue(key, out var day) && day == Today;
    }

    private static string Key(Market market, DateOnly month) => string.Create(CultureInfo.InvariantCulture, $"{market.Code} {month:yyyy-MM}");

    private HashSet<string> Load()
    {
        if (_checked is not null)
            return _checked;
        try
        {
            return _checked = File.Exists(path) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllBytes(path)) ?? [] : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return _checked = []; // then the months are looked at again, which is quick
        }
    }

    private void Save(HashSet<string> all)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllBytes(path + ".part", JsonSerializer.SerializeToUtf8Bytes(all.Order(StringComparer.Ordinal)));
            File.Move(path + ".part", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is still known until the app is closed.
        }
    }
}

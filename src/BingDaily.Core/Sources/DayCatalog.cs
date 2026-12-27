using System.Collections.Concurrent;
using System.Text.Json;

namespace BingDaily.Core.Sources;

public sealed record MarketFailure(Market Market, string Reason);

/// <param name="Failures">Markets that could not be loaded. Markets that simply have no picture for the day are not listed.</param>
public sealed record DayListing(DateOnly Date, IReadOnlyList<MarketImage> Images, IReadOnlyList<MarketFailure> Failures);

/// <summary>What every market showed on a given day: recent days from Bing, older ones from the archive, and what that does not have from Peapix.</summary>
public sealed class DayCatalog(BingSource bing, ArchiveSource archive, PeapixSource peapix, TimeProvider? clock = null)
{
    private static readonly TimeSpan RecentLifetime = TimeSpan.FromMinutes(30);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAt, IReadOnlyList<MarketImage> Images)> _recent = new();

    /// <summary>The first day of which a market's picture is known.</summary>
    public static DateOnly KnownSince(Market market) =>
        market.Code == "US" ? new DateOnly(2010, 1, 1) : PeapixSource.FirstDay(market) ?? new DateOnly(2024, 4, 1);

    public async Task<DayListing> GetDayAsync(DateOnly date, CancellationToken ct = default)
    {
        var results = await Task.WhenAll(Markets.All.Select(m => GetImageAsync(m, date, ct)));
        return new DayListing(date,
            results.Select(r => r.Image).OfType<MarketImage>().ToList(),
            results.Select(r => r.Failure).OfType<MarketFailure>().ToList());
    }

    /// <summary>
    /// What one market showed on one day, or null when unknown or unreachable. Does not ask Bing first,
    /// because that has no descriptions.
    /// </summary>
    public async Task<MarketImage?> FindAsync(Market market, DateOnly date, CancellationToken ct = default)
    {
        try
        {
            if (await FindOlderAsync(market, date, ct) is { } image)
                return PeapixSource.IsFrom(image) ? await peapix.FindAsync(market, date, ct) : image;
        }
        catch (Exception e) when (IsSourceError(e, ct))
        {
            // Bing may still know it.
        }
        return (await GetImageAsync(market, date, ct)).Image;
    }

    /// <summary>What one market showed in a month, by date.</summary>
    public async Task<(IReadOnlyList<MarketImage> Images, MarketFailure? Failure)> GetMonthAsync(Market market, int year, int month, CancellationToken ct = default)
    {
        var images = new Dictionary<DateOnly, MarketImage>();
        string? error = null;
        try
        {
            foreach (var image in await GetArchivedAsync(market, year, ct))
                images[image.Date] = image;
        }
        catch (Exception e) when (IsSourceError(e, ct))
        {
            error = e.Message;
        }

        try
        {
            foreach (var image in await peapix.GetMonthAsync(market, year, month, ct))
                images[image.Date] = images.TryGetValue(image.Date, out var archived) ? PeapixSource.AddSmall(archived, image) : image;
        }
        catch (Exception e) when (IsSourceError(e, ct))
        {
            if (market.Code != "US") // the archive has that
                error ??= e.Message;
        }

        var lastDay = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        if (lastDay > OldestBingDay)
        {
            try
            {
                foreach (var image in await GetRecentAsync(market, ct))
                    images.TryAdd(image.Date, image);
            }
            catch (Exception e) when (IsSourceError(e, ct))
            {
                error ??= e.Message;
            }
        }

        return (images.Values.Where(i => i.Date.Year == year && i.Date.Month == month).OrderBy(i => i.Date).ToList(),
            error is null ? null : new MarketFailure(market, error));
    }

    private DateOnly OldestBingDay => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime).AddDays(-BingSource.DaysAvailable);

    /// <summary>Makes the next request ask Bing again, e.g. because a new day started.</summary>
    public void Refresh() => _recent.Clear();

    private async Task<(MarketImage? Image, MarketFailure? Failure)> GetImageAsync(Market market, DateOnly date, CancellationToken ct)
    {
        string? bingError = null;
        if (date > OldestBingDay)
        {
            try
            {
                if ((await GetRecentAsync(market, ct)).FirstOrDefault(i => i.Date == date) is { } image)
                    return (image, null);
            }
            catch (Exception e) when (IsSourceError(e, ct))
            {
                bingError = e.Message;
            }
        }

        try
        {
            var image = await FindOlderAsync(market, date, ct);
            return image is null && bingError is not null ? (null, new MarketFailure(market, bingError)) : (image, null);
        }
        catch (Exception e) when (IsSourceError(e, ct))
        {
            return (null, new MarketFailure(market, bingError ?? e.Message));
        }
    }

    private async Task<MarketImage?> FindOlderAsync(Market market, DateOnly date, CancellationToken ct) =>
        (await GetArchivedAsync(market, date.Year, ct)).FirstOrDefault(i => i.Date == date)
        ?? (PeapixSource.Covers(market, date) ? (await peapix.GetMonthAsync(market, date.Year, date.Month, ct)).FirstOrDefault(i => i.Date == date) : null);

    /// <summary>The archive has only the US from before 2024, so there is no need to ask for others.</summary>
    private async Task<IReadOnlyList<MarketImage>> GetArchivedAsync(Market market, int year, CancellationToken ct) =>
        market.Code == "US" || year >= PeapixSource.LastDay.Year ? await archive.GetYearAsync(market, year, ct) : [];

    private async Task<IReadOnlyList<MarketImage>> GetRecentAsync(Market market, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        if (_recent.TryGetValue(market.Code, out var cached) && now - cached.LoadedAt < RecentLifetime)
            return cached.Images;

        var images = await bing.GetRecentAsync(market, ct);
        _recent[market.Code] = (now, images);
        return images;
    }

    private static bool IsSourceError(Exception e, CancellationToken ct) =>
        !ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException or IOException;
}

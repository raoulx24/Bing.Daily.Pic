using System.Collections.Concurrent;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core;

/// <param name="From">The first month.</param>
/// <param name="To">The last month, included.</param>
/// <param name="OnlyEmptyDays">Leave out days from which something was saved already, from whatever country.</param>
public sealed record BulkRequest(DateOnly From, DateOnly To, IReadOnlyCollection<Market> Countries, bool OnlyEmptyDays, bool IncludeRejected);

/// <param name="Images">Where it was shown, the one that names the file first.</param>
/// <param name="Similar">A known picture that may be the same; the user should decide before it is downloaded.</param>
public sealed record BulkPicture(PictureStatus Status, IReadOnlyList<MarketImage> Images, PictureStatus? Similar);

/// <param name="NotSeen">How many have to be downloaded to find out what they look like.</param>
/// <param name="Megabytes">About how much that is.</param>
public sealed record BulkList(IReadOnlyList<MarketImage> Images, int NotSeen, double Megabytes, int Failures);

/// <param name="Pictures">The missing ones, newest first.</param>
/// <param name="Owned">How many different pictures of the period are in the collection already.</param>
/// <param name="Rejected">How many were left out because they were rejected.</param>
/// <param name="Failures">How many lists or images could not be loaded.</param>
public sealed record BulkPlan(IReadOnlyList<BulkPicture> Pictures, int Owned, int Rejected, int Failures);

/// <summary>Finds out which pictures of a period are missing, each picture once. Saves nothing.</summary>
public sealed class BulkPlanner(DayCatalog catalog, DayService days, PictureLibrary library, TimeProvider? clock = null)
{
    /// <summary>Earlier the archive has only the United States.</summary>
    public static readonly DateOnly AllCountriesSince = new(2024, 4, 1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Everything that was shown in the period.</summary>
    public async Task<BulkList> ListAsync(BulkRequest request, CancellationToken ct = default)
    {
        var failures = 0;
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        var taken = request.OnlyEmptyDays ? library.GetFiles().Select(f => f.Date).OfType<DateOnly>().ToHashSet() : [];
        var images = new List<MarketImage>();
        for (var month = request.From; month <= request.To && month <= today; month = month.AddMonths(1))
        {
            foreach (var market in request.Countries)
            {
                if (month < AllCountriesSince && market.Code != "US")
                    continue;
                var (shown, failure) = await catalog.GetMonthAsync(market, month.Year, month.Month, ct);
                if (failure is not null)
                    failures++;
                images.AddRange(shown.Where(i => i.Date <= today && !taken.Contains(i.Date)));
            }
        }

        // The archive has only full-size images from before 2024; later ones come small from Bing.
        var notSeen = images.Where(i => library.FindFingerprint(i.Key) is null).DistinctBy(i => i.Key).ToList();
        return new BulkList(images, notSeen.Count, notSeen.Sum(i => i.BingId is null ? 0.75 : 0.05), failures);
    }

    /// <summary>Which pictures of the list are missing.</summary>
    public async Task<BulkPlan> ExamineAsync(BulkRequest request, BulkList list, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var (images, failures) = (list.Images, list.Failures);
        var found = new ConcurrentBag<(MarketImage Image, PictureStatus Status, PictureStatus? Similar)>();
        var done = 0;
        await Parallel.ForEachAsync(images, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (image, token) =>
        {
            if (await days.ExamineAsync(image, IsWanted, token) is { } result)
                found.Add((image, result.Status, result.Similar));
            else
                Interlocked.Increment(ref failures);
            progress?.Report((Interlocked.Increment(ref done), images.Count));
        });

        var pictures = found.GroupBy(f => f.Status.PictureId).ToList();
        var missing = pictures.Where(g => IsWanted(g.First().Status))
            .Select(g => new BulkPicture(g.First().Status,
                g.Select(f => f.Image).OrderBy(i => Markets.NamingRank(i.Market)).ThenBy(i => i.Date).ToList(),
                g.Select(f => f.Similar).FirstOrDefault(s => s is not null)))
            .OrderByDescending(p => p.Images[0].Date).ThenBy(p => Markets.NamingRank(p.Images[0].Market)).ToList();
        var rejected = request.IncludeRejected ? 0 : pictures.Count(g => g.First().Status is { IsOwned: false, IsRejected: true });
        return new BulkPlan(missing, pictures.Count(g => g.First().Status.IsOwned), rejected, failures);

        bool IsWanted(PictureStatus status) => !status.IsOwned && (request.IncludeRejected || !status.IsRejected);
    }
}

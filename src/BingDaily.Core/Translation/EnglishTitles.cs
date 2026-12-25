using System.Text.Json;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core.Translation;

/// <summary>
/// Finds the title Bing itself gave a picture in English. Often a picture was on in one country months before or after another,
/// so this compares with everything the English editions have shown. That takes minutes the first time; what the
/// images look like is remembered in the library.
/// </summary>
public sealed class EnglishTitles(ArchiveSource archive, DayService days, PictureLibrary library, TimeProvider? clock = null)
{
    private static readonly Market[] English = Markets.All.Where(m => m.Language == "en").ToArray();

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// About how much <see cref="FindAsync"/> is going to download. The archive has only full-size images from before 2024, of
    /// about 0.75 MB; later ones come small from Bing.
    /// </summary>
    public async Task<(int Images, int Megabytes)> EstimateAsync(IReadOnlyDictionary<long, DateOnly> pictures, CancellationToken ct = default)
    {
        var missing = (await GetImagesAsync(pictures, ct)).Images.Where(i => library.FindFingerprint(i.Key) is null).ToList();
        return (missing.Count, (int)missing.Sum(i => i.BingId is null ? 0.75 : 0.05));
    }

    /// <param name="pictures">The pictures wanted, with the day they were saved from.</param>
    /// <returns>The titles by picture, and how many images or lists could not be loaded.</returns>
    public async Task<(IReadOnlyDictionary<long, MarketImage> Titles, int Failures)> FindAsync(
        IReadOnlyDictionary<long, DateOnly> pictures, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var (distinct, failures) = await GetImagesAsync(pictures, ct);
        var found = new Dictionary<long, MarketImage>();
        var done = 0;
        await Parallel.ForEachAsync(distinct, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (image, token) =>
        {
            var fingerprint = await days.FindFingerprintAsync(image, token);
            var id = fingerprint is { } value ? library.Find(value) : null;
            lock (found)
            {
                if (fingerprint is null)
                    failures++;
                if (id is { } picture && pictures.TryGetValue(picture, out var date) && (!found.TryGetValue(picture, out var other) || Rank(image, date).CompareTo(Rank(other, date)) < 0))
                    found[picture] = image;
                progress?.Report((++done, distinct.Count));
            }
        });
        return (found, failures);

        static (int, int) Rank(MarketImage image, DateOnly date) => (Markets.NamingRank(image.Market), Math.Abs(image.Date.DayNumber - date.DayNumber));
    }

    /// <summary>Everything the English editions have shown since a year before the oldest picture.</summary>
    private async Task<(List<MarketImage> Images, int Failures)> GetImagesAsync(IReadOnlyDictionary<long, DateOnly> pictures, CancellationToken ct)
    {
        var failures = 0;
        var images = new List<MarketImage>();
        if (pictures.Count == 0)
            return (images, failures);
        for (var year = pictures.Values.Min().Year - 1; year <= _clock.GetUtcNow().Year; year++)
        {
            foreach (var market in English)
            {
                try
                {
                    images.AddRange(await archive.GetYearAsync(market, year, ct));
                }
                catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException or IOException)
                {
                    failures++;
                }
            }
        }

        // The same picture has the same name in every edition: OHR.HimejiCastle_EN-GB123 and OHR.HimejiCastle_EN-US456.
        return (images.GroupBy(i => i.BingId?.Split('_')[0] ?? i.Key).Select(g => g.MinBy(i => Markets.NamingRank(i.Market))!).ToList(), failures);
    }
}

using System.Runtime.CompilerServices;
using BingDaily.Core.Matching;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core;

/// <summary>One distinct picture of a day, with every market that showed it. The first image names the file when saving.</summary>
public sealed record DayPicture(PictureStatus Status, IReadOnlyList<MarketImage> Images, IReadOnlyList<PictureStatus> PossiblySame);

public sealed record Day(DateOnly Date, IReadOnlyList<DayPicture> Pictures, IReadOnlyList<MarketFailure> Failures);

/// <summary>Turns a day's listing into distinct pictures, matched against the history.</summary>
public sealed class DayService(DayCatalog catalog, ImageDownloader downloader, PictureLibrary library, CropFinder? crops = null)
{
    /// <summary>Pictures that no known one looked like, with the version of the library at that time.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> _nothingSimilar = new();

    public async Task<Day> GetDayAsync(DateOnly date, CancellationToken ct = default)
    {
        var listing = await catalog.GetDayAsync(date, ct);
        var failures = listing.Failures.ToList();
        var identified = new List<(MarketImage Image, long PictureId)>();
        var possible = new Dictionary<long, HashSet<long>>();

        // Countries often share an image, which needs to be downloaded only once.
        var byKey = listing.Images.DistinctBy(i => i.Key).ToDictionary(i => i.Key, i => GetFingerprintAsync(i, ct));
        var fingerprints = await Task.WhenAll(listing.Images.Select(async i => (await byKey[i.Key]) with { Image = i }));
        foreach (var (image, fingerprint, error, content) in fingerprints.OrderBy(f => Markets.NamingRank(f.Image.Market)))
        {
            if (fingerprint is null)
            {
                failures.Add(new MarketFailure(image.Market, error!));
                continue;
            }
            var match = library.Resolve(fingerprint.Value);
            library.RecordAppearance(image, match.PictureId);
            identified.Add((image, match.PictureId));
            possible.TryAdd(match.PictureId, []);
            possible[match.PictureId].UnionWith(await RuleOutDifferentAsync(match.PictureId, match.PossiblySame, image, content, ct));
        }

        var pictures = identified.GroupBy(i => i.PictureId, i => i.Image)
            .Select(g => new DayPicture(library.GetStatus(g.Key), g.ToList(), possible[g.Key].Select(library.GetStatus).ToList()))
            .ToList();
        return new Day(date, pictures, failures);
    }

    /// <summary>
    /// The different pictures of each day of a month, with the countries that had them; each day as soon as it is known.
    /// Does not look for possibly similar ones: that is for when the day is opened.
    /// </summary>
    /// <param name="images">What the markets showed.</param>
    public async IAsyncEnumerable<(DateOnly Date, IReadOnlyList<DayPicture> Pictures)> GetPicturesAsync(
        IReadOnlyList<MarketImage> images, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var limit = new SemaphoreSlim(4, 4);
        var running = images.GroupBy(i => i.Date).OrderByDescending(d => d.Key).Select(day => Task.Run(async () =>
        {
            await limit.WaitAsync(ct);
            try
            {
                return (day.Key, await GetPicturesOfDayAsync(day.ToList(), ct));
            }
            finally
            {
                limit.Release();
            }
        }, ct)).ToList();
        try
        {
            await foreach (var done in Task.WhenEach(running).WithCancellation(ct))
                yield return await done;
        }
        finally
        {
            await Task.WhenAll(running).ContinueWith(_ => { }, TaskScheduler.Default); // they still use the limit
        }
    }

    private async Task<IReadOnlyList<DayPicture>> GetPicturesOfDayAsync(IReadOnlyList<MarketImage> images, CancellationToken ct)
    {
        var identified = new List<(MarketImage Image, long PictureId)>();
        // The same picture has the same name in every country, OHR.HimejiCastle_EN-GB123 and OHR.HimejiCastle_EN-US456, so one look is enough.
        foreach (var same in images.OrderBy(i => Markets.NamingRank(i.Market)).GroupBy(i => i.BingId?.Split('_')[0] ?? i.Key))
        {
            Fingerprint? fingerprint = null;
            foreach (var image in same.OrderBy(i => library.FindFingerprint(i.Key) is null))
                if ((fingerprint = (await GetFingerprintAsync(image, ct)).Fingerprint) is not null)
                    break;
            if (fingerprint is not { } found)
                continue;
            var id = library.Resolve(found).PictureId;
            foreach (var image in same)
            {
                library.RecordAppearance(image, id);
                identified.Add((image, id));
            }
        }
        return identified.GroupBy(i => i.PictureId, i => i.Image).Select(g => new DayPicture(library.GetStatus(g.Key), g.ToList(), [])).ToList();
    }

    /// <summary>Finds the picture that an image shows and records where it was shown; null when it cannot be downloaded.</summary>
    public async Task<PictureStatus?> IdentifyAsync(MarketImage image, CancellationToken ct = default)
    {
        if ((await GetFingerprintAsync(image, ct)).Fingerprint is not { } fingerprint)
            return null;
        var id = library.Resolve(fingerprint).PictureId;
        library.RecordAppearance(image, id);
        return library.GetStatus(id);
    }

    /// <summary>Downloads the image unless its fingerprint is known already; null when that fails.</summary>
    public async Task<Fingerprint?> FindFingerprintAsync(MarketImage image, CancellationToken ct = default) =>
        (await GetFingerprintAsync(image, ct)).Fingerprint;

    /// <summary>
    /// Like <see cref="IdentifyAsync"/>, and for pictures that are wanted also looks for a known one that may be the same: one that
    /// looks alike, or a saved one in another crop. That is remembered, and not looked for again while nothing has changed.
    /// </summary>
    public async Task<(PictureStatus Status, PictureStatus? Similar)?> ExamineAsync(MarketImage image, Func<PictureStatus, bool> isWanted, CancellationToken ct = default)
    {
        var (_, fingerprint, _, content) = await GetFingerprintAsync(image, ct);
        if (fingerprint is null)
            return null;
        var match = library.Resolve(fingerprint.Value);
        library.RecordAppearance(image, match.PictureId);
        var status = library.GetStatus(match.PictureId);
        if (!isWanted(status))
            return (status, null);
        if (library.FindSimilar(match.PictureId) is { } asked)
            return (status, asked);
        var version = library.Version;
        if (_nothingSimilar.TryGetValue(match.PictureId, out var lookedAt) && lookedAt == version)
            return (status, null);

        content ??= await TryGetThumbnailAsync(image, ct);
        var decided = match.PossiblySame.Where(id => library.FindStatus(id) is { IsOwned: true } or { IsRejected: true }).ToList();
        var similar = (await RuleOutDifferentAsync(match.PictureId, decided, image, content, ct)).Select(library.FindStatus).FirstOrDefault();
        similar ??= await FindOtherCropAsync(match.PictureId, image, ct, content);
        library.RememberSimilar(match.PictureId, similar?.PictureId);
        if (similar is null && content is not null)
            _nothingSimilar[match.PictureId] = version;
        return (status, similar);
    }

    private async Task<byte[]?> TryGetThumbnailAsync(MarketImage image, CancellationToken ct)
    {
        try
        {
            return await downloader.GetThumbnailAsync(image, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fingerprints of dark pictures are often alike, so before bothering the user the pictures themselves are compared.
    /// What turns out to be different is remembered as that.
    /// </summary>
    /// <returns>Those that may really be the same, or that could not be compared.</returns>
    private async Task<IReadOnlyList<long>> RuleOutDifferentAsync(long pictureId, IReadOnlyList<long> possiblySame, MarketImage image, byte[]? content, CancellationToken ct)
    {
        if (crops is null || possiblySame.Count == 0 || await TryGetPreviewAsync(image, content, ct) is not { } preview)
            return possiblySame;
        var remaining = new List<long>();
        foreach (var id in possiblySame)
        {
            var known = library.FindStatus(id)?.Files.Select(f => crops.TryCreatePreview(f.Path)).FirstOrDefault(p => p is not null);
            if (known is null && library.GetAppearances(id) is [var shown, ..])
                known = await TryGetPreviewAsync(shown, null, ct);
            if (known is not null && CropMatcher.CompareWhole(known, preview) < CropMatcher.DifferentBelow)
                library.ConfirmDifferent(id, pictureId);
            else
                remaining.Add(id);
        }
        return remaining;
    }

    private async Task<byte[]?> TryGetPreviewAsync(MarketImage image, byte[]? content, CancellationToken ct)
    {
        try
        {
            content ??= await downloader.GetThumbnailAsync(image, ct);
            return await Task.Run(() => CropMatcher.CreatePreview(content), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A saved picture that seems to be the same photo in another crop; null when there is none, or it cannot be found out.</summary>
    /// <param name="content">The image, if it has been downloaded already.</param>
    public async Task<PictureStatus?> FindOtherCropAsync(long pictureId, MarketImage image, CancellationToken ct = default, byte[]? content = null)
    {
        if (crops is null)
            return null;
        try
        {
            return await crops.FindAsync(pictureId, content ?? await downloader.GetThumbnailAsync(image, ct), ct) is { } id ? library.FindStatus(id) : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    private async Task<(MarketImage Image, Fingerprint? Fingerprint, string? Error, byte[]? Content)> GetFingerprintAsync(MarketImage image, CancellationToken ct)
    {
        if (library.FindFingerprint(image.Key) is { } known)
            return (image, known, null, null);
        try
        {
            var content = await downloader.GetThumbnailAsync(image, ct);
            var fingerprint = await Task.Run(() => PictureInspector.Inspect(content).Fingerprint, ct);
            library.RememberFingerprint(image.Key, fingerprint);
            return (image, fingerprint, null, content);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            return (image, null, e.Message, null);
        }
    }
}

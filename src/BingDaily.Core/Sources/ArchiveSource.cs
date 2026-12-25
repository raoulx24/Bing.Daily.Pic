using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BingDaily.Core.Sources;

/// <summary>
/// Older pictures, from https://github.com/npanuhin/Bing-Wallpaper-Archive: every market since April 2024, the US since 2010.
/// Year files are cached on disk, and a stale copy is used when the site cannot be reached.
/// </summary>
public sealed partial class ArchiveSource(HttpClient http, string cacheFolder, TimeProvider? clock = null)
{
    private static readonly TimeSpan CurrentYearLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan PastYearLifetime = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAt, IReadOnlyList<MarketImage> Images)> _loaded = new();

    public async Task<IReadOnlyList<MarketImage>> GetYearAsync(Market market, int year, CancellationToken ct = default)
    {
        var name = $"{market.ArchiveKey}.{year}.json";
        var gate = _locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var now = _clock.GetUtcNow();
            var lifetime = year >= now.Year ? CurrentYearLifetime : PastYearLifetime;
            if (_loaded.TryGetValue(name, out var loaded) && now - loaded.LoadedAt < lifetime)
                return loaded.Images;

            var path = Path.Combine(cacheFolder, name);
            var age = File.Exists(path) ? now - File.GetLastWriteTimeUtc(path) : TimeSpan.MaxValue;
            if (age >= lifetime)
            {
                try
                {
                    await DownloadAsync(name, path, now, ct);
                }
                catch (Exception e) when (File.Exists(path) && !ct.IsCancellationRequested
                    && e is HttpRequestException or OperationCanceledException or JsonException)
                {
                    // Offline or the site is down: the stale copy is still good for everything but the latest days.
                    return Read(market, await File.ReadAllBytesAsync(path, ct));
                }
            }

            var images = Read(market, await File.ReadAllBytesAsync(path, ct));
            _loaded[name] = (now, images);
            return images;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task DownloadAsync(string name, string path, DateTimeOffset now, CancellationToken ct)
    {
        using var response = await http.GetAsync($"https://bing.npanuhin.me/{name}", ct);

        // Years before the archive started for this market do not exist.
        byte[] content;
        if (response.StatusCode == HttpStatusCode.NotFound)
            content = "[]"u8.ToArray();
        else
            content = await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync(ct);

        JsonSerializer.Deserialize<List<Entry>>(content, Json); // never replace a good cached file with a broken one

        Directory.CreateDirectory(cacheFolder);
        var temp = path + ".part";
        await File.WriteAllBytesAsync(temp, content, ct);
        File.Move(temp, path, overwrite: true);
        File.SetLastWriteTimeUtc(path, now.UtcDateTime);
    }

    private static List<MarketImage> Read(Market market, byte[] content) =>
        (JsonSerializer.Deserialize<List<Entry>>(content, Json) ?? [])
            .Select(e => ToImage(market, e)).OfType<MarketImage>().ToList();

    private static MarketImage? ToImage(Market market, Entry e)
    {
        if (!DateOnly.TryParseExact(e.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return null;

        var bingId = BingUrlPattern().Match(e.BingUrl ?? "") is { Success: true } m ? m.Groups[1].Value : null;
        var archiveUrl = Uri.TryCreate(e.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;
        if (bingId is null && archiveUrl is null)
            return null;

        // The archive's "title" is Bing's caption, and its "caption" is Bing's headline.
        var headline = BingSource.CleanHeadline(e.Caption);
        var caption = string.IsNullOrWhiteSpace(e.Title) ? headline ?? "Untitled" : e.Title.Trim();
        return new MarketImage(market, date, caption, headline, e.Copyright, e.Description, bingId, archiveUrl);
    }

    [GeneratedRegex(@"[?&]id=(OHR\.[^&]+?)(?:_UHD|_\d+x\d+)?\.jpg")]
    private static partial Regex BingUrlPattern();

    private sealed record Entry(string? Title, string? Caption, string? Copyright, string? Description, string? Date, string? BingUrl, string? Url);
}

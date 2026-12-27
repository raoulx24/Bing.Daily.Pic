using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BingDaily.Core.Sources;

/// <summary>
/// What countries showed before the archive started, from the web pages of https://peapix.com. Those days are long over, so every
/// page is asked for only once and then kept on disk. The archive has the US from then, but not in small.
/// </summary>
public sealed partial class PeapixSource(HttpClient http, string cacheFolder)
{
    private const string Site = "https://peapix.com", ImageHost = "img.peapix.com";

    /// <summary>The archive has nearly everything since the first days of April 2024; this fills those days too.</summary>
    public static readonly DateOnly LastDay = new(2024, 4, 30);

    /// <summary>From here on the original images are 4K or larger; before, they are at most 1920 wide.</summary>
    private static readonly DateOnly LargeSince = new(2021, 11, 1);

    private static readonly Dictionary<string, DateOnly> FirstDays = new()
    {
        ["GB"] = new(2010, 1, 1),
        ["US"] = new(2010, 1, 1),
        ["CA"] = new(2010, 1, 1),
        ["DE"] = new(2010, 1, 1),
        ["JP"] = new(2010, 1, 1),
        ["CN"] = new(2010, 1, 1),
        ["FR"] = new(2011, 10, 1),
        ["IN"] = new(2018, 8, 1),
        ["ES"] = new(2019, 7, 20),
        ["IT"] = new(2022, 3, 31),
        ["BR"] = new(2022, 4, 22),
    };

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, object> _loaded = new();
    private readonly SemaphoreSlim _requests = new(4, 4); // it is a small site

    /// <summary>The first day it knows of a market; null when it does not have that market.</summary>
    public static DateOnly? FirstDay(Market market) => FirstDays.TryGetValue(market.Code, out var day) ? day : null;

    public static bool Covers(Market market, DateOnly date) => FirstDay(market) is { } first && date >= first && date <= LastDay;

    public static bool IsFrom(MarketImage image) => image.BingId is null && image.ArchiveUrl?.Host == ImageHost;

    /// <summary>The web page with the picture, among the others of its month.</summary>
    public static Uri PageOf(MarketImage image) => MonthPage(image.Market, image.Date.Year, image.Date.Month);

    public static bool IsLarge(MarketImage image) => image.Date >= LargeSince;

    /// <summary>The image scaled down to a width. It also offers "_UHD", but for older pictures that is only blown up.</summary>
    internal static Uri Scaled(Uri original, int width) => new(original.AbsoluteUri[..^".jpg".Length] + $"_{width}.jpg");

    /// <summary>The archive's image with the small copy from here, if both sites agree on what it shows.</summary>
    internal static MarketImage AddSmall(MarketImage archived, MarketImage own)
    {
        var (a, b) = (Letters(archived.Caption), Letters(own.Caption));
        return archived.BingId is null && a.Length > 0 && b.Length > 0 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))
            ? archived with { SmallUrl = Scaled(own.ArchiveUrl!, 640) } : archived;

        static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();
    }

    /// <summary>What a market showed in a month, without the copyright and description.</summary>
    public async Task<IReadOnlyList<MarketImage>> GetMonthAsync(Market market, int year, int month, CancellationToken ct = default) =>
        (await GetEntriesAsync(market, year, month, ct)).Select(e => ToImage(market, e)).ToList();

    /// <summary>What a market showed on a day, with the copyright and description if they can be loaded.</summary>
    public async Task<MarketImage?> FindAsync(Market market, DateOnly date, CancellationToken ct = default)
    {
        if ((await GetEntriesAsync(market, date.Year, date.Month, ct)).FirstOrDefault(e => e.Date == date) is not { } entry)
            return null;
        var image = ToImage(market, entry);
        try
        {
            var details = await LoadAsync($"peapix.{entry.Page}.json", new Uri($"{Site}/bing/{entry.Page}"), ReadDetails, ct);
            return image with { Copyright = details.Copyright ?? image.Copyright, Description = details.Description };
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            return image;
        }
    }

    private async Task<IReadOnlyList<Entry>> GetEntriesAsync(Market market, int year, int month, CancellationToken ct)
    {
        var first = new DateOnly(year, month, 1);
        if (!Covers(market, first) && !Covers(market, first.AddMonths(1).AddDays(-1)))
            return [];
        return await LoadAsync($"peapix.{market.Code}.{year}.{month:00}.json", MonthPage(market, year, month), html => ReadMonth(html, year, month), ct);
    }

    private static Uri MonthPage(Market market, int year, int month) => new($"{Site}/bing/{market.Code.ToLowerInvariant()}/{year}/{month:00}");

    private static MarketImage ToImage(Market market, Entry e) => new(market, e.Date, e.Caption, null, e.Copyright, null, null, e.Image);

    /// <summary>From memory, else from disk, else from the site.</summary>
    private async Task<T> LoadAsync<T>(string name, Uri page, Func<string, T> read, CancellationToken ct) where T : class
    {
        var gate = _locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_loaded.TryGetValue(name, out var loaded))
                return (T)loaded;

            var path = Path.Combine(cacheFolder, name);
            var value = await ReadCacheAsync<T>(path, ct);
            if (value is null)
            {
                value = read(await DownloadAsync(page, ct));
                Directory.CreateDirectory(cacheFolder);
                var temp = path + ".part";
                await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(value), ct);
                File.Move(temp, path, overwrite: true);
            }
            _loaded[name] = value;
            return value;
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<T?> ReadCacheAsync<T>(string path, CancellationToken ct) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(await File.ReadAllBytesAsync(path, ct));
        }
        catch (JsonException)
        {
            return null; // damaged, so get it again
        }
    }

    private async Task<string> DownloadAsync(Uri page, CancellationToken ct)
    {
        await _requests.WaitAsync(ct);
        try
        {
            return await http.GetStringAsync(page, ct);
        }
        finally
        {
            _requests.Release();
        }
    }

    /// <exception cref="HttpRequestException">The page does not look as expected. What is read is kept for good, so it has to be complete.</exception>
    private static List<Entry> ReadMonth(string html, int year, int month)
    {
        var entries = new List<Entry>();
        foreach (Match match in EntryPattern().Matches(html))
        {
            if (!DateOnly.TryParseExact($"{match.Groups["day"].Value.Trim()} {year}", "MMMM d yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || date.Month != month || !Uri.TryCreate(match.Groups["image"].Value + ".jpg", UriKind.Absolute, out var image))
                throw Unexpected();
            var (caption, copyright) = SplitCredit(Clean(match.Groups["caption"].Value));
            entries.Add(new Entry(match.Groups["page"].Value, date, caption.Length > 0 ? caption : "Untitled", copyright, image));
        }
        var links = PageLinkPattern().Matches(html).Select(m => m.Groups[1].Value).Distinct().Count();
        if (entries.Count == 0 || entries.Count != links)
            throw Unexpected();
        return entries.DistinctBy(e => e.Date).ToList();
    }

    private static Details ReadDetails(string html)
    {
        var match = DetailsPattern().Match(html);
        if (!match.Success)
            throw Unexpected();
        var description = string.Join("\n", ParagraphPattern().Matches(match.Groups["text"].Value).Select(m => Clean(m.Groups[1].Value)).Where(p => p.Length > 0));
        return new Details(Clean(match.Groups["copyright"].Value) is { Length: > 0 } copyright ? copyright : null, description.Length > 0 ? description : null);
    }

    private static HttpRequestException Unexpected() => new("The page of Peapix could not be read; the site may have changed.");

    /// <summary>Until 2011 captions end with the author: "Royal Pavilion, Brighton, UK - Steve Day/Photolibrary ©".</summary>
    internal static (string Caption, string? Copyright) SplitCredit(string text)
    {
        var match = CreditPattern().Match(text);
        if (BingSource.SplitCopyright(text) is { Copyright: not null } split)
            return split;
        var first = match.Groups[1].Success ? 1 : 3;
        return match.Success ? (match.Groups[first].Value, "© " + match.Groups[first + 1].Value) : (text.TrimEnd('©', ' '), null);
    }

    private static string Clean(string html) => SpacePattern().Replace(WebUtility.HtmlDecode(TagPattern().Replace(html, "")), " ").Trim();

    [GeneratedRegex("""
        href="/bing/(?<page>\d+)">\s*<img[^>]*\bdata-src="(?<image>https://img\.peapix\.com/\w+)_640\.jpg"(?:(?!<img).)*?<a class="text-body[^>]*>(?<caption>[^<]*)</a>(?:(?!<img).)*?<span[^>]*>(?<day>[^<]*)</span>
        """, RegexOptions.Singleline)]
    private static partial Regex EntryPattern();

    [GeneratedRegex("""href="/bing/(\d+)["]""")]
    private static partial Regex PageLinkPattern();

    [GeneratedRegex("""<h1[^>]*>.*?</h1>\s*(?:<p[^>]*>(?<copyright>.*?)</p>)?(?<text>.*?)(?:<div class="tag-list"|<div class="gad"|Related Images)""", RegexOptions.Singleline)]
    private static partial Regex DetailsPattern();

    [GeneratedRegex("<p[^>]*>(.*?)</p>", RegexOptions.Singleline)]
    private static partial Regex ParagraphPattern();

    [GeneratedRegex(@"^(.+?)\s*©\s*(\S.*?)\s*©?$|^(.+)\s[-–—]\s*(\S.*?)\s*©$")]
    private static partial Regex CreditPattern();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacePattern();

    private sealed record Entry(string Page, DateOnly Date, string Caption, string? Copyright, Uri Image);

    private sealed record Details(string? Copyright, string? Description);
}

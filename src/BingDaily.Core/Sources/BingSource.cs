using System.Globalization;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace BingDaily.Core.Sources;

/// <summary>Bing's own (unofficial) feed. It only reaches back about 15 days.</summary>
public sealed partial class BingSource(HttpClient http)
{
    public const int DaysAvailable = 15;

    public async Task<IReadOnlyList<MarketImage>> GetRecentAsync(Market market, CancellationToken ct = default)
    {
        // The feed returns at most 8 images per request; the two pages overlap by one day.
        var pages = await Task.WhenAll(GetPageAsync(market, 0, ct), GetPageAsync(market, 8, ct));
        return pages.SelectMany(p => p).DistinctBy(i => i.Date).OrderByDescending(i => i.Date).ToList();
    }

    private async Task<IEnumerable<MarketImage>> GetPageAsync(Market market, int index, CancellationToken ct)
    {
        var url = $"https://www.bing.com/HPImageArchive.aspx?format=js&idx={index}&n=8&mkt={market.BingMarket}";
        var feed = await http.GetFromJsonAsync<Feed>(url, ct);
        return (feed?.Images ?? []).Select(i => ToImage(market, i)).OfType<MarketImage>();
    }

    private static MarketImage? ToImage(Market market, FeedImage image)
    {
        if (image.UrlBase is null || image.FullStartDate is null || BingIdPattern().Match(image.UrlBase) is not { Success: true } id)
            return null;

        // Bing sometimes answers with another market's pictures; the archive has the right ones.
        if (!id.Groups[1].Value.Contains($"_{market.ImageTag}", StringComparison.OrdinalIgnoreCase))
            return null;

        var (caption, copyright) = SplitCopyright(image.Copyright ?? "");
        var headline = CleanHeadline(image.Title);
        return new MarketImage(market, LocalDate(image.FullStartDate, market), caption.Length > 0 ? caption : headline ?? "Untitled",
            headline, copyright, null, id.Groups[1].Value, null);
    }

    /// <summary>
    /// The day the picture belongs to in its own market. Pictures change at local midnight, but around clock changes
    /// Bing can be an hour off, so take the nearest midnight instead of just the date part.
    /// </summary>
    public static DateOnly LocalDate(string fullStartDate, Market market)
    {
        var utc = DateTime.ParseExact(fullStartDate, "yyyyMMddHHmm", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(market.TimeZoneId));
        return DateOnly.FromDateTime(local.AddHours(12));
    }

    /// <summary>Splits "Caption (© Author)" into its two parts.</summary>
    internal static (string Caption, string? Copyright) SplitCopyright(string text)
    {
        var match = CopyrightPattern().Match(text);
        return match.Success ? (match.Groups[1].Value.Trim(), match.Groups[2].Value.Trim()) : (text.Trim(), null);
    }

    /// <summary>The global feed has the placeholder "Info" where other markets have a headline.</summary>
    internal static string? CleanHeadline(string? headline) =>
        string.IsNullOrWhiteSpace(headline) || headline == "Info" ? null : headline.Trim();

    [GeneratedRegex(@"[?&]id=([^&]+)")]
    private static partial Regex BingIdPattern();

    [GeneratedRegex(@"^(.*?)\s*[(（]\s*(©.*?)[)）]\s*$", RegexOptions.Singleline)]
    private static partial Regex CopyrightPattern();

    private sealed record Feed(List<FeedImage>? Images);

    private sealed record FeedImage(string? FullStartDate, string? UrlBase, string? Copyright, string? Title);
}

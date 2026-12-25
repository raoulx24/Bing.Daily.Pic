namespace BingDaily.Core;

/// <summary>A country (or the global feed) for which Bing publishes a daily picture.</summary>
public sealed record Market(string Code, string Name, string BingMarket, string ArchiveKey, string TimeZoneId)
{
    /// <summary>How Bing marks this market's images: the EN-GB in OHR.LittleReindeer_EN-GB3789558594.</summary>
    public string ImageTag => this == Markets.Global ? "ROW" : BingMarket.ToUpperInvariant();

    public string Language => BingMarket[..2];

    public override string ToString() => Code;
}

public static class Markets
{
    /// <summary>What Bing shows in countries without their own edition; Bing calls it ROW, "rest of world".</summary>
    public static readonly Market Global = new("GLOBAL", "Global", "en-WW", "ROW-en", "Pacific Standard Time");

    /// <summary>
    /// All markets with a picture of the day. The order matters: when several show the same picture, the first one names
    /// the saved file: global, then the others with English captions.
    /// </summary>
    public static readonly IReadOnlyList<Market> All =
    [
        Global,
        new("GB", "Great Britain", "en-GB", "GB-en", "GMT Standard Time"),
        new("US", "United States", "en-US", "US-en", "Pacific Standard Time"),
        new("CA", "Canada", "en-CA", "CA-en", "Eastern Standard Time"),
        new("IN", "India", "en-IN", "IN-en", "India Standard Time"),
        new("DE", "Germany", "de-DE", "DE-de", "W. Europe Standard Time"),
        new("FR", "France", "fr-FR", "FR-fr", "Romance Standard Time"),
        new("IT", "Italy", "it-IT", "IT-it", "W. Europe Standard Time"),
        new("ES", "Spain", "es-ES", "ES-es", "Romance Standard Time"),
        new("JP", "Japan", "ja-JP", "JP-ja", "Tokyo Standard Time"),
        new("CN", "China", "zh-CN", "CN-zh", "China Standard Time"),
        new("BR", "Brazil", "pt-BR", "BR-pt", "E. South America Standard Time"),
    ];

    /// <summary>Had its own edition until some years ago; now Bing shows the global one there. Only old files are marked with it.</summary>
    public static readonly Market Australia = new("AU", "Australia", "en-AU", "AU-en", "AUS Eastern Standard Time");

    /// <summary>All markets that a saved file can be from.</summary>
    public static readonly IReadOnlyList<Market> OfFiles = [.. All, Australia];

    /// <summary>What the old app called the global picture in file names.</summary>
    private const string LegacyGlobalCode = "RO";

    public static Market? Find(string code) =>
        code == LegacyGlobalCode ? Global : OfFiles.FirstOrDefault(m => m.Code == code);

    /// <summary>The order on screen: global first, then by code. Not to be confused with <see cref="NamingRank"/>.</summary>
    public static IReadOnlyList<Market> InDisplayOrder(IEnumerable<Market> markets) =>
        markets.Distinct().OrderBy(m => m != Global).ThenBy(m => m.Code, StringComparer.Ordinal).ToList();

    public static int NamingRank(Market market)
    {
        for (var i = 0; i < All.Count; i++)
            if (All[i].Code == market.Code)
                return i;
        return int.MaxValue;
    }
}

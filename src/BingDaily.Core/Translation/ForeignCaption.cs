using System.Text.RegularExpressions;

namespace BingDaily.Core.Translation;

/// <summary>Tells which captions are not in English, and prepares them for translation.</summary>
public static partial class ForeignCaption
{
    /// <summary>
    /// Until about then the old app saved all captions in English, translated by Bing, whatever the country.
    /// Decides about captions that consist of names only.
    /// </summary>
    private static readonly DateOnly OwnLanguageSince = new(2020, 4, 1);

    private static readonly HashSet<string> English = Words(
        "the of and with near from during at by over under above between through into for to its his her is are an view aerial sunset sunrise");

    private static readonly Dictionary<string, HashSet<string>> Others = new()
    {
        ["de"] = Words("der die das des dem den ein eine einer eines einem und mit von vom im am bei zum zur auf über unter durch für nach vor aus an während ist sich blick luftaufnahme deutschland bayern"),
        ["fr"] = Words("le la les un une des du et sur au aux dans avec pendant devant près par pour en son sa ses vue lors depuis à"),
        ["it"] = Words("il lo la gli le un una di del della dei delle dello degli e nel nella nei nelle su sul sulla al alla con dal dalla veduta vista italia"),
        ["es"] = Words("el la los las un una del y en con durante desde sobre al por vista españa"),
        ["pt"] = Words("o a os as um uma do da dos das e em no na nos nas com ao durante sobre vista brasil"),
    };

    public static bool IsForeign(string caption, Market market, DateOnly? date)
    {
        if (EastAsian().IsMatch(caption))
            return true;
        if (!Others.TryGetValue(market.Language, out var other))
            return false; // English markets, and Japanese or Chinese ones with a caption in Latin letters
        var words = Word().Matches(caption).Select(m => m.Value.ToLowerInvariant()).ToList();
        var score = words.Count(English.Contains) - words.Count(other.Contains);
        // "La Rochelle, France" does not make an old caption French.
        return date is { } day && day < OwnLanguageSince ? score < -1 : score <= 0;
    }

    /// <summary>
    /// Japanese captions name the country before the town, or put the title in brackets, which comes out odd in English:
    /// "｢折り鶴の灯篭｣広島, 元安川" becomes "折り鶴の灯篭, 元安川, 広島".
    /// </summary>
    public static string Prepare(string caption, Market market)
    {
        var text = Sources.BingSource.SplitCopyright(caption).Caption;
        if (market.Language == "zh")
            return Spaces().Replace(text.Replace("【", "").Replace('】', ' ').Replace("，", ", "), " ").Trim();
        if (market.Language != "ja")
            return text;

        var (title, place) = Bracketed().Match(text) is { Success: true } b
            ? (b.Groups[1].Value, b.Groups[2].Value)
            : text.IndexOf(',') is > 0 and var comma ? (text[..comma], text[(comma + 1)..]) : (text, "");
        var places = place.Split([',', '、', ' ', '　'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(", ", places.Reverse().Prepend(title.Trim()));
    }

    /// <summary>Makes a translation or title fit for a file name, without the ugly dashes that would replace what is not allowed.</summary>
    public static string Tidy(string text)
    {
        text = text.Replace(": ", " - ").Replace("?", "").Replace("*", "").Replace('"', '\'').Replace('“', '\'').Replace('”', '\'');
        text = Spaces().Replace(text, " ").Trim().TrimEnd('.').TrimEnd();
        return text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static HashSet<string> Words(string words) => [.. words.Split(' ')];

    [GeneratedRegex(@"[\u3040-\u30ff\u3400-\u9fff\uff66-\uff9f]")]
    private static partial Regex EastAsian();

    /// <summary>The French l' and d' are left out: they are in names, too.</summary>
    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^\s*[｢「](.+?)[｣」]\s*(.*)$")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

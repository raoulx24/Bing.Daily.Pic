using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BingDaily.Core.Storage;

/// <summary>File names look like "2026.12.25 GB.Reindeer in Lapland, Finland.jpg".</summary>
public static partial class PictureFileName
{
    private const int MaxCaptionLength = 150;

    public static string Create(DateOnly date, Market market, string caption) =>
        $"{date.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture)} {market.Code}.{Clean(caption)}.jpg";

    /// <summary>Reads the date and market; also understands the old app's RO, which was the global picture.</summary>
    public static (DateOnly Date, Market? Market)? Parse(string fileName)
    {
        var match = Pattern().Match(fileName);
        if (!match.Success || !DateOnly.TryParseExact(match.Groups[1].Value, "yyyy.MM.dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return null;
        return (date, match.Groups[2].Success ? Markets.Find(match.Groups[2].Value) : null);
    }

    /// <summary>The caption part of a file name, or the whole name when it has another form.</summary>
    public static string GetCaption(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var caption = Pattern().Match(name) is { Success: true } match ? name[match.Length..].Trim() : name;
        return caption.Length == 0 ? name : caption;
    }

    private static string Clean(string caption)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new StringBuilder();
        foreach (var c in caption)
        {
            if (!invalid.Contains(c))
                text.Append(c);
            else if (text.Length == 0 || text[^1] != '-')
                text.Append('-');
        }

        var cleaned = text.ToString();
        if (cleaned.Length > MaxCaptionLength)
        {
            var end = char.IsHighSurrogate(cleaned[MaxCaptionLength - 1]) ? MaxCaptionLength - 1 : MaxCaptionLength;
            cleaned = cleaned[..end];
        }
        cleaned = cleaned.Trim().TrimEnd('.', ' ');
        return cleaned.Length == 0 ? "Untitled" : cleaned;
    }

    [GeneratedRegex(@"^(\d{4}\.\d{2}\.\d{2})(?: ([A-Z]{2,6})\.)?")]
    private static partial Regex Pattern();
}

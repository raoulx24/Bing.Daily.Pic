namespace BingDaily.Core;

/// <summary>The picture one market showed on one day.</summary>
/// <param name="BingId">Bing's image id without size suffix, e.g. OHR.LittleReindeer_EN-GB3789558594.</param>
/// <param name="ArchiveUrl">Copy kept by the online archive; the only source for pictures without a <paramref name="BingId"/>.</param>
public sealed record MarketImage(
    Market Market,
    DateOnly Date,
    string Caption,
    string? Headline,
    string? Copyright,
    string? Description,
    string? BingId,
    Uri? ArchiveUrl)
{
    /// <summary>A small copy on another site, for images that their own source has only in full size. Not remembered in the history.</summary>
    public Uri? SmallUrl { get; init; }

    /// <summary>Identifies the published image. Different keys may still be the same picture.</summary>
    public string Key => BingId ?? ArchiveUrl?.AbsoluteUri
        ?? throw new InvalidOperationException("An image needs a Bing id or an archive URL.");
}

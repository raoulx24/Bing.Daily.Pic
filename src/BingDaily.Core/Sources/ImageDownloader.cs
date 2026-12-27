namespace BingDaily.Core.Sources;

public sealed class ImageDownloader(HttpClient http)
{
    /// <summary>A small version (about 640x360) where there is one, otherwise the archive's full image.</summary>
    public Task<byte[]> GetThumbnailAsync(MarketImage image, CancellationToken ct = default) =>
        GetFirstAsync(ThumbnailUrls(image), ct);

    public Task<byte[]> GetAsync(Uri url, CancellationToken ct = default) => http.GetByteArrayAsync(url, ct);

    /// <summary>Whether <see cref="GetThumbnailAsync"/> gets a small version.</summary>
    public static bool HasThumbnail(MarketImage image) => image.BingId is not null || image.SmallUrl is not null || PeapixSource.IsFrom(image);

    /// <summary>Where to get the image to save, the wanted size first; another size is better than nothing.</summary>
    public static IEnumerable<Uri> SaveUrls(MarketImage image, SaveSize size)
    {
        if (size == SaveSize.FullHd && image.BingId is not null)
        {
            yield return BingUrl(image.BingId, "1920x1080");
            yield return new Uri(BingUrl(image.BingId, "UHD") + "&w=1920&h=1080&c=4");
        }
        if (image.BingId is not null)
            yield return BingUrl(image.BingId, "UHD");
        if (size == SaveSize.FullHd && PeapixSource.IsFrom(image) && PeapixSource.IsLarge(image))
            yield return PeapixSource.Scaled(image.ArchiveUrl!, 1920);
        if (image.ArchiveUrl is not null)
            yield return image.ArchiveUrl;
        if (size == SaveSize.FourK && image.BingId is not null)
            yield return BingUrl(image.BingId, "1920x1080");
    }

    private static IEnumerable<Uri> ThumbnailUrls(MarketImage image) => DisplayUrls(image, 640);

    /// <summary>Where to get a version to show on screen, scaled down by the site when possible.</summary>
    public static IEnumerable<Uri> DisplayUrls(MarketImage image, int width)
    {
        if (image.BingId is not null)
            yield return new Uri(BingUrl(image.BingId, "UHD") + $"&w={width}&h={width * 9 / 16}&c=4");
        if (width <= 640 && image.SmallUrl is not null)
            yield return image.SmallUrl;
        if (PeapixSource.IsFrom(image) && (width <= 640 || width < 3840 && PeapixSource.IsLarge(image)))
            yield return PeapixSource.Scaled(image.ArchiveUrl!, width <= 640 ? 640 : 3840);
        if (image.ArchiveUrl is not null)
            yield return image.ArchiveUrl;
    }

    private static Uri BingUrl(string bingId, string size) => new($"https://www.bing.com/th?id={bingId}_{size}.jpg");

    private async Task<byte[]> GetFirstAsync(IEnumerable<Uri> urls, CancellationToken ct)
    {
        Exception? first = null;
        foreach (var url in urls)
        {
            try
            {
                return await GetAsync(url, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
            {
                first ??= e;
            }
        }
        throw new HttpRequestException("The image could not be downloaded.", first);
    }
}

using System.Collections.Concurrent;
using BingDaily.Core.Matching;
using BingDaily.Core.Sources;

namespace BingDaily.Core.Storage;

/// <summary>Downloads the full picture into the pictures folder and records it.</summary>
public sealed class PictureSaver(PictureLibrary library, ImageDownloader downloader, string picturesFolder)
{
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _saving = new();

    /// <summary>For the pictures saved from now on.</summary>
    public SaveSize Size { get; set; }

    /// <param name="images">The images, from any markets, that show this picture.</param>
    /// <returns>The saved file, or the existing one when the picture was already in the folder.</returns>
    /// <exception cref="PictureUnavailableException">No source delivered this picture.</exception>
    public async Task<LibraryFile> SaveAsync(long pictureId, IReadOnlyList<MarketImage> images, CancellationToken ct = default) =>
        (await SaveOnceAsync(pictureId, images, ct)).File;

    /// <summary>Like <see cref="SaveAsync"/>, and tells whether the file was written now.</summary>
    public async Task<(LibraryFile File, bool IsNew)> SaveOnceAsync(long pictureId, IReadOnlyList<MarketImage> images, CancellationToken ct = default)
    {
        // The user may save a picture that is also part of a large download.
        var gate = _saving.GetOrAdd(pictureId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await SaveOneAsync(pictureId, images, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(LibraryFile File, bool IsNew)> SaveOneAsync(long pictureId, IReadOnlyList<MarketImage> images, CancellationToken ct)
    {
        if (FindFile(pictureId) is { } existing)
            return (existing, false);

        var ordered = images.OrderBy(i => Markets.NamingRank(i.Market)).ToList();
        var (content, info) = await DownloadAsync(pictureId, ordered, Size, ct);
        if (FindFile(pictureId) is { } known) // it turned out to be one that is there already
            return (known, false);

        Directory.CreateDirectory(picturesFolder);
        var named = ordered[0];
        var temp = Path.Combine(picturesFolder, $"{Guid.NewGuid():N}.part");
        try
        {
            await File.WriteAllBytesAsync(temp, content, ct);
            var name = MoveToFreeName(temp, PictureFileName.Create(named.Date, named.Market, named.Caption));
            var written = new FileInfo(Path.Combine(picturesFolder, name));
            var file = new LibraryFile(name, written.Length, written.LastWriteTimeUtc, info.Width, info.Height, named.Market, named.Date);
            library.PutFile(file, pictureId);
            library.SetRejected(pictureId, null);
            return (file, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private LibraryFile? FindFile(long pictureId) => library.GetStatus(pictureId).Files.FirstOrDefault(f => File.Exists(Path.Combine(picturesFolder, f.Path)));

    private async Task<(byte[], PictureInfo)> DownloadAsync(long pictureId, List<MarketImage> images, SaveSize size, CancellationToken ct)
    {
        var problems = new List<(Uri Url, string Reason)>();
        // The wanted size from any market before settling for another one.
        var urls = images.SelectMany(i => ImageDownloader.SaveUrls(i, size).Select((url, rank) => (url, rank))).OrderBy(u => u.rank).Select(u => u.url).Distinct();
        foreach (var url in urls)
        {
            try
            {
                var content = await downloader.GetAsync(url, ct);
                var info = PictureInspector.Inspect(content);
                // Bing replaces images it no longer has with a dummy one, so check that this really is the picture.
                if (library.IsPicture(pictureId, info.Fingerprint))
                    return (content, info);
                // Fine patterns such as leaves can change the fingerprint a bit from one size to another, and black areas a lot.
                if (await LooksSameAsync(content))
                {
                    var other = library.Find(info.Fingerprint);
                    if (other is { } saved && !library.AreDifferent(pictureId, saved) && FindFile(saved) is not null)
                        library.ConfirmSame(pictureId, saved); // the small version only seemed to be a new picture
                    else
                        library.AddFingerprint(pictureId, info.Fingerprint);
                    return (content, info);
                }
                problems.Add((url, "Another picture is there"));
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or InvalidDataException)
            {
                problems.Add((url, GetReason(e)));
            }
        }
        // That another picture is there says more than that further addresses do not exist.
        throw new PictureUnavailableException("The picture could not be downloaded.\n" + string.Join("\n", problems.Select(p => $"{p.Reason}: {p.Url}")))
        {
            Reason = problems.OrderBy(p => p.Reason.StartsWith("Not there", StringComparison.Ordinal)).Select(p => p.Reason).FirstOrDefault() ?? "No address known",
        };

        async Task<bool> LooksSameAsync(byte[] content)
        {
            // Only an image that is known to be this picture can tell.
            var shown = images.FirstOrDefault(i => library.FindFingerprint(i.Key) is { } known && library.IsPicture(pictureId, known));
            return shown is not null && await Task.Run(async () => CropMatcher.CompareWhole(
                CropMatcher.CreatePreview(await downloader.GetThumbnailAsync(shown, ct)), CropMatcher.CreatePreview(content)) >= CropMatcher.SameFrom, ct);
        }
    }

    private static string GetReason(Exception e) => e switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone } => "Not there any more (404)",
        HttpRequestException { StatusCode: { } status } => $"The site refused it ({(int)status})",
        HttpRequestException => "No connection",
        OperationCanceledException => "It took too long",
        _ => "The file is damaged",
    };

    private string MoveToFreeName(string temp, string name)
    {
        for (var attempt = 1; ; attempt++)
        {
            var candidate = attempt == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({attempt}).jpg";
            var path = Path.Combine(picturesFolder, candidate);
            if (File.Exists(path))
                continue;
            try
            {
                File.Move(temp, path); // fails rather than overwrites
                return candidate;
            }
            catch (IOException) when (File.Exists(path) && File.Exists(temp))
            {
                // Another download has just taken the name.
            }
        }
    }
}

/// <param name="message">With a line for each address that was tried.</param>
public sealed class PictureUnavailableException(string message) : Exception(message)
{
    /// <summary>In a few words.</summary>
    public string Reason { get; init; } = message;
}

namespace BingDaily.Core.Storage;

/// <param name="Problem">Why it could not be saved, in a few words, or null.</param>
/// <param name="Details">The same with every address that was tried.</param>
public sealed record BulkResult(BulkPicture Picture, string? Problem, string? Details = null);

/// <summary>Saves many pictures, and remembers which files came from it, so that they can be removed together.</summary>
/// <param name="recycle">Moves a file, given by its full path, to the recycle bin.</param>
public sealed class BulkSaver(PictureLibrary library, PictureSaver saver, string picturesFolder, Action<string> recycle)
{
    /// <summary>So many problems in a row are not the pictures' fault.</summary>
    private const int GiveUpAfter = 12;

    public long StartBatch() => library.GetLastDownloads().Batch + 1;

    /// <exception cref="IOException">Nothing can be written, e.g. because the disk is full. What was saved before stays.</exception>
    /// <exception cref="PictureUnavailableException">Nothing can be loaded any more, e.g. without internet.</exception>
    public async Task SaveAsync(long batch, IReadOnlyList<BulkPicture> pictures, IProgress<BulkResult> progress, CancellationToken ct)
    {
        var problemsInARow = 0;
        await Parallel.ForEachAsync(pictures, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (picture, token) =>
        {
            try
            {
                var (file, isNew) = await saver.SaveOnceAsync(picture.Status.PictureId, picture.Images, token);
                if (isNew) // what the user had already must survive an undo
                    library.NoteDownload(batch, file.Path);
                Interlocked.Exchange(ref problemsInARow, 0);
                progress.Report(new BulkResult(picture, null));
            }
            catch (PictureUnavailableException e)
            {
                progress.Report(new BulkResult(picture, e.Reason, e.Message));
                if (Interlocked.Increment(ref problemsInARow) >= GiveUpAfter)
                    throw new PictureUnavailableException("Many pictures in a row could not be downloaded. Are you online?");
            }
        });
    }

    /// <summary>Moves the files of the last batch to the recycle bin.</summary>
    /// <returns>How many were moved, and what went wrong with the others.</returns>
    public (int Removed, IReadOnlyList<string> Problems) UndoLast()
    {
        var removed = 0;
        var problems = new List<string>();
        foreach (var path in library.GetLastDownloads().Paths)
        {
            var full = Path.Combine(picturesFolder, path);
            try
            {
                if (File.Exists(full))
                {
                    recycle(full);
                    removed++;
                }
                library.RemoveFile(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                problems.Add($"{path}: {e.Message}");
            }
        }
        return (removed, problems);
    }
}

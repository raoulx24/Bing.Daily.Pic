using System.Collections.Concurrent;
using BingDaily.Core.Matching;

namespace BingDaily.Core.Storage;

public sealed record IndexResult(int Added, int Unchanged, int Removed, IReadOnlyList<(string Path, string Reason)> Unreadable);

/// <summary>Brings the library in line with the pictures folder. Only reads the folder, never changes it.</summary>
public static class FolderIndexer
{
    /// <exception cref="DirectoryNotFoundException">
    /// The folder is not there, e.g. because its drive is not connected. The library is left as it was.
    /// </exception>
    public static async Task<IndexResult> IndexAsync(PictureLibrary library, string folder, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"The pictures folder {folder} was not found.");

        var known = library.GetFiles().ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var present = new DirectoryInfo(folder).GetFiles("*.jpg");
        var changed = present.Where(f => !known.TryGetValue(f.Name, out var k) || k.Size != f.Length || k.ModifiedUtc != f.LastWriteTimeUtc).ToList();

        var read = new ConcurrentBag<(FileInfo File, PictureInfo Info)>();
        var unreadable = new ConcurrentBag<(string, string)>();
        var done = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct };
        await Parallel.ForEachAsync(changed, options, async (file, token) =>
        {
            try
            {
                read.Add((file, PictureInspector.Inspect(await File.ReadAllBytesAsync(file.FullName, token))));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                unreadable.Add((file.Name, e.Message));
            }
            progress?.Report(Interlocked.Increment(ref done));
        });

        foreach (var (file, info) in read.OrderBy(r => r.File.Name, StringComparer.Ordinal))
        {
            var name = PictureFileName.Parse(file.Name);
            library.PutFile(new LibraryFile(file.Name, file.Length, file.LastWriteTimeUtc, info.Width, info.Height, name?.Market, name?.Date),
                library.Resolve(info.Fingerprint).PictureId);
        }

        var names = present.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = known.Keys.Where(path => !names.Contains(path)).ToList();
        removed.ForEach(library.RemoveFile);

        return new IndexResult(read.Count, present.Length - changed.Count, removed.Count, unreadable.ToList());
    }
}

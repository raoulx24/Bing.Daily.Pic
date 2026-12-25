namespace BingDaily.Core.Storage;

/// <param name="OldPath">What the file was called before.</param>
public sealed record Rename(string OldPath, string NewPath);

/// <param name="Failures">The files that kept their name, and why.</param>
public sealed record RenameResult(int Renamed, IReadOnlyList<(string Path, string Reason)> Failures);

/// <summary>
/// Gives saved pictures another caption, only when the user asks for it. The old names are kept in the library, so that
/// it can be undone. Never overwrites a file.
/// </summary>
public sealed class PictureRenamer(PictureLibrary library, string picturesFolder)
{
    /// <summary>The date and country stay as they are.</summary>
    public RenameResult Apply(IReadOnlyList<(LibraryFile File, string Caption)> changes)
    {
        var batch = library.GetLastRenames().Batch + 1;
        return Run(changes, c => c.File.Path, c =>
        {
            if (c.File is not { Market: { } market, Date: { } date })
                throw new IOException("the name has no date or country");
            var name = FindFreeName(c.File.Path, PictureFileName.Create(date, market, c.Caption));
            if (name == c.File.Path)
                return false;
            // Noted first: should the app stop halfway, the old name is still known.
            library.NoteRename(batch, new Rename(c.File.Path, name));
            try
            {
                Move(c.File.Path, name);
            }
            catch
            {
                library.ForgetRename(batch, name);
                throw;
            }
            return true;
        });
    }

    /// <summary>Gives the files of the last <see cref="Apply"/> their old names back.</summary>
    public RenameResult UndoLast()
    {
        var (batch, renames) = library.GetLastRenames();
        return Run(renames, r => r.NewPath, r =>
        {
            var isThere = File.Exists(Path.Combine(picturesFolder, r.NewPath));
            if (isThere)
                Move(r.NewPath, r.OldPath);
            library.ForgetRename(batch, r.NewPath); // also when the user has deleted the file
            return isThere;
        });
    }

    private static RenameResult Run<T>(IReadOnlyList<T> items, Func<T, string> getPath, Func<T, bool> rename)
    {
        var renamed = 0;
        var failures = new List<(string, string)>();
        foreach (var item in items)
        {
            try
            {
                if (rename(item))
                    renamed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failures.Add((getPath(item), e.Message));
            }
        }
        return new RenameResult(renamed, failures);
    }

    private void Move(string from, string to)
    {
        File.Move(Path.Combine(picturesFolder, from), Path.Combine(picturesFolder, to)); // fails rather than overwrites
        library.RenameFile(from, to);
    }

    private string FindFreeName(string current, string wanted)
    {
        for (var attempt = 1; ; attempt++)
        {
            var name = attempt == 1 ? wanted : $"{Path.GetFileNameWithoutExtension(wanted)} ({attempt}).jpg";
            if (name.Equals(current, StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.Combine(picturesFolder, name)))
                return name;
        }
    }
}

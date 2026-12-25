using System.Globalization;
using System.Text.RegularExpressions;

namespace BingDaily.Core.Storage;

/// <summary>One copy of the database per day, keeping the newest few.</summary>
public static partial class LibraryBackup
{
    public const int Keep = 2;

    /// <returns>The new backup, or null when today's already exists.</returns>
    public static string? Run(PictureLibrary library, string folder, DateOnly today)
    {
        var path = Path.Combine(folder, $"bing-daily-{today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.db");
        if (File.Exists(path))
            return null;

        Directory.CreateDirectory(folder);
        var temp = path + ".part";
        File.Delete(temp);
        library.CopyTo(temp);
        File.Move(temp, path);

        // Only ever delete our own files.
        foreach (var old in Directory.GetFiles(folder).Where(f => NamePattern().IsMatch(Path.GetFileName(f))).OrderDescending().Skip(Keep))
            File.Delete(old);
        return path;
    }

    /// <summary>Brings the backups along from where they used to be. A folder that is empty after that goes, too.</summary>
    public static void Move(string from, string to)
    {
        if (!Directory.Exists(from) || Path.GetFullPath(from).Equals(Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
            return;
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from).Where(f => NamePattern().IsMatch(Path.GetFileName(f))))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (!File.Exists(target))
                File.Move(file, target);
        }
        if (!Directory.EnumerateFileSystemEntries(from).Any())
            Directory.Delete(from);
    }

    [GeneratedRegex(@"^bing-daily-\d{4}-\d{2}-\d{2}\.db$")]
    private static partial Regex NamePattern();
}

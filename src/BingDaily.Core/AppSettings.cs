using System.Text.Json;
using System.Text.Json.Serialization;

namespace BingDaily.Core;

/// <summary>In which size pictures are saved.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SaveSize>))]
public enum SaveSize
{
    /// <summary>1920x1080.</summary>
    FullHd,
    /// <summary>The largest there is, usually 3840x2160.</summary>
    FourK,
}

public sealed record AppSettings(string PicturesFolder, string BackupFolder, SaveSize SaveSize = SaveSize.FullHd, int CollectionColumns = 4)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string? TrialFolder => Environment.GetEnvironmentVariable("BING_DAILY_DATA") is { Length: > 0 } folder ? folder : null;

    /// <summary>Where the database, settings and cache live. Deliberately not next to the pictures: syncing a live database can damage it.</summary>
    /// <remarks>The environment variable BING_DAILY_DATA points a trial run somewhere else.</remarks>
    public static string DataFolder { get; } = TrialFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bing.Daily");

    public static string DatabasePath => Path.Combine(DataFolder, "bing-daily.db");
    public static string CacheFolder => Path.Combine(DataFolder, "cache");
    public static string SettingsPath => Path.Combine(DataFolder, "settings.json");

    /// <summary>In the user profile: neither among the pictures nor in the data folder, so that it outlives both.</summary>
    private static string DefaultBackupFolder => TrialFolder is { } trial
        ? Path.Combine(trial, "backup")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Bing.Daily.Backup");

    public static AppSettings Default =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Bing.Daily"), DefaultBackupFolder);

    /// <summary>Where the backups used to be.</summary>
    [JsonIgnore]
    public string FormerBackupFolder => Path.Combine(PicturesFolder, ".backup");

    public static AppSettings Load(string path)
    {
        var settings = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? Default : Default;
        return Path.GetFullPath(settings.BackupFolder).Equals(Path.GetFullPath(settings.FormerBackupFolder), StringComparison.OrdinalIgnoreCase)
            ? settings with { BackupFolder = DefaultBackupFolder }
            : settings;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".part";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }
}

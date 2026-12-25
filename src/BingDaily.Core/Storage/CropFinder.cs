using BingDaily.Core.Matching;
using Microsoft.Data.Sqlite;

namespace BingDaily.Core.Storage;

/// <summary>
/// Finds saved pictures that show the same photo in another crop. Keeps a small preview of every saved picture in a
/// file of its own, not in the library: it can always be made again, so it need not be in the backups.
/// </summary>
public sealed class CropFinder(PictureLibrary library, string picturesFolder, string cachePath) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CropMatcher.Hashes> _hashes = [];
    private SqliteConnection? _connection;
    private int _version = -1;

    /// <summary>The saved picture that most likely is the same photo, or null. The first time it reads the whole folder.</summary>
    /// <param name="pictureId">The picture itself, so as not to find that.</param>
    public async Task<long?> FindAsync(long pictureId, byte[] content, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                Update(ct);
                return Find(pictureId, content);
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private long? Find(long pictureId, byte[] content)
    {
        var preview = CropMatcher.CreatePreview(content);
        var hashes = CropMatcher.CreateHashes(preview);
        var candidates = _hashes.AsParallel().WithDegreeOfParallelism(Threads)
            .Select(known => (Key: known.Key, Known: CropMatcher.FindFrame(known.Value, hashes), New: CropMatcher.FindFrame(hashes, known.Value)))
            .Where(c => c.Known >= 0 || c.New >= 0).ToList();

        var best = (Id: (long?)null, Score: CropMatcher.Threshold);
        foreach (var (key, knownFrame, newFrame) in candidates)
        {
            if (library.FindPictureId(PathOf(key)) is not { } id || id == pictureId || library.AreDifferent(id, pictureId) || ReadPreview(key) is not { } known)
                continue;
            var score = Math.Max(knownFrame < 0 ? 0 : CropMatcher.Compare(known, preview, knownFrame), newFrame < 0 ? 0 : CropMatcher.Compare(preview, known, newFrame));
            if (score >= best.Score)
                best = (id, score);
        }
        return best.Id;
    }

    /// <summary>Brings the previews in line with the saved files.</summary>
    private void Update(CancellationToken ct)
    {
        var version = library.Version;
        if (version == _version)
            return;

        var connection = _connection ??= Open();
        var wanted = library.GetFiles().ToDictionary(KeyOf);
        if (_hashes.Count == 0)
        {
            var stored = new List<(string Key, byte[] Preview)>();
            using var read = connection.CreateCommand();
            read.CommandText = "SELECT key, preview FROM previews";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                if (reader.GetFieldValue<byte[]>(1) is { Length: CropMatcher.Width * CropMatcher.Height } preview)
                    stored.Add((reader.GetString(0), preview));
            foreach (var (key, hashes) in stored.AsParallel().WithDegreeOfParallelism(Threads).Select(s => (s.Key, CropMatcher.CreateHashes(s.Preview))).ToList())
                _hashes[key] = hashes;
        }

        foreach (var gone in _hashes.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            Execute(connection, "DELETE FROM previews WHERE key = $key", gone, null);
            _hashes.Remove(gone);
        }

        // In portions, so that closing the app during the first time does not lose everything.
        foreach (var portion in wanted.Where(f => !_hashes.ContainsKey(f.Key)).Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            var made = portion.AsParallel().WithDegreeOfParallelism(Threads).Select(f => (f.Key, Preview: TryCreatePreview(f.Value.Path)))
                .Where(f => f.Preview is not null).Select(f => (f.Key, Preview: f.Preview!, Hashes: CropMatcher.CreateHashes(f.Preview!))).ToList();
            using var transaction = connection.BeginTransaction();
            foreach (var (key, preview, hashes) in made)
            {
                Execute(connection, "INSERT OR REPLACE INTO previews (key, preview) VALUES ($key, $preview)", key, preview);
                _hashes[key] = hashes;
            }
            transaction.Commit();
        }
        _version = version;
    }

    private static int Threads => Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>Another size or time means another content.</summary>
    private static string KeyOf(LibraryFile file) => $"{file.Size}|{file.ModifiedUtc.Ticks}|{file.Path}";

    private static string PathOf(string key) => key.Split('|', 3)[2];

    /// <summary>The preview of a saved file, or null when it cannot be read.</summary>
    public byte[]? TryCreatePreview(string path)
    {
        try
        {
            return CropMatcher.CreatePreview(File.ReadAllBytes(Path.Combine(picturesFolder, path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null; // deleted meanwhile, or damaged
        }
    }

    private byte[]? ReadPreview(string key)
    {
        using var command = _connection!.CreateCommand();
        command.CommandText = "SELECT preview FROM previews WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as byte[];
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath))!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = cachePath, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Execute(connection, "CREATE TABLE IF NOT EXISTS previews (key TEXT PRIMARY KEY, preview BLOB NOT NULL)", null, null);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Execute(SqliteConnection connection, string sql, string? key, byte[]? preview)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (key is not null)
            command.Parameters.AddWithValue("$key", key);
        if (preview is not null)
            command.Parameters.AddWithValue("$preview", preview);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _gate.Wait(); // the app may be closed during a search
        _connection?.Dispose();
        _connection = null;
        _version = -1;
        _hashes.Clear();
        _gate.Release();
    }
}

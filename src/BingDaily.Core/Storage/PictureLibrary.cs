using System.Globalization;
using BingDaily.Core.Matching;
using Microsoft.Data.Sqlite;

namespace BingDaily.Core.Storage;

/// <param name="Path">Relative to the pictures folder.</param>
/// <param name="Market">Null when the file name does not say.</param>
public sealed record LibraryFile(string Path, long Size, DateTime ModifiedUtc, int Width, int Height, Market? Market, DateOnly? Date)
{
    /// <summary>The user gave it its present name with this app.</summary>
    public bool IsRenamed { get; init; }

    /// <summary>The translation of its name was the same, so there is nothing to translate.</summary>
    public bool IsNameEnglish { get; init; }

    /// <summary>The name need not be looked at again, whatever language it seems to be in.</summary>
    public bool IsNameSettled => IsRenamed || IsNameEnglish;
}

public sealed record PictureStatus(long PictureId, DateTimeOffset? RejectedAt, IReadOnlyList<LibraryFile> Files)
{
    public bool IsOwned => Files.Count > 0;
    public bool IsRejected => RejectedAt is not null;
}

/// <param name="PossiblySame">Known pictures that look similar but not clearly the same; the user should decide.</param>
public sealed record PictureMatch(long PictureId, bool IsNew, IReadOnlyList<long> PossiblySame);

/// <summary>
/// The history: every picture seen, where it was shown, which files hold it and whether it was rejected.
/// Safe to use from several threads.
/// </summary>
public sealed class PictureLibrary : IDisposable
{
    private const int SchemaVersion = 3;

    private readonly Lock _lock = new();
    private readonly SqliteConnection _connection;
    private readonly List<(long PictureId, Fingerprint Fingerprint)> _fingerprints = [];
    private readonly HashSet<(long, long)> _different = [];
    private int _version;

    /// <summary>Changes whenever a picture is saved, removed, rejected or merged, so that screens know when to reload.</summary>
    public int Version => Volatile.Read(ref _version);

    public PictureLibrary(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Pooling = false,
        }.ToString());
        try
        {
            _connection.Open();
            Execute("PRAGMA journal_mode = WAL");
            CreateSchema();
            // Not worth a new version, which older copies of the app would refuse: they can do without it.
            Execute("""
                CREATE TABLE IF NOT EXISTS similar_pictures (
                    picture_id INTEGER PRIMARY KEY REFERENCES pictures ON DELETE CASCADE,
                    known_id INTEGER NOT NULL REFERENCES pictures ON DELETE CASCADE
                );
                CREATE TABLE IF NOT EXISTS english_names (path TEXT PRIMARY KEY COLLATE NOCASE) WITHOUT ROWID;
                """);
            LoadFingerprints();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <summary>Finds the picture that looks like this, or registers a new one.</summary>
    public PictureMatch Resolve(Fingerprint fingerprint)
    {
        lock (_lock)
        {
            var nearest = _fingerprints
                .Select(f => (f.PictureId, Distance: f.Fingerprint.DistanceTo(fingerprint)))
                .Where(f => f.Distance <= Fingerprint.UnsureLimit)
                .GroupBy(f => f.PictureId, (id, all) => (PictureId: id, Distance: all.Min(f => f.Distance)))
                .OrderBy(f => f.Distance).ThenBy(f => f.PictureId)
                .ToList();

            var isNew = nearest.Count == 0 || nearest[0].Distance > Fingerprint.SameLimit;
            var id = isNew ? AddPicture(fingerprint) : nearest[0].PictureId;
            var possible = nearest.Select(f => f.PictureId).Where(other => other != id && !_different.Contains(Pair(id, other)));
            return new PictureMatch(id, isNew, possible.ToList());
        }
    }

    /// <summary>The known picture that clearly looks like this, or null; registers nothing.</summary>
    public long? Find(Fingerprint fingerprint)
    {
        lock (_lock)
        {
            var (best, distance) = ((long?)null, Fingerprint.SameLimit + 1);
            foreach (var (id, known) in _fingerprints)
                if (known.DistanceTo(fingerprint) is var d && d < distance)
                    (best, distance) = (id, d);
            return best;
        }
    }

    /// <summary>Whether the fingerprint clearly belongs to this picture.</summary>
    public bool IsPicture(long pictureId, Fingerprint fingerprint, int limit = Fingerprint.SameLimit)
    {
        lock (_lock)
            return _fingerprints.Any(f => f.PictureId == pictureId && f.Fingerprint.DistanceTo(fingerprint) <= limit);
    }

    /// <summary>Remembers another look of a known picture, so that it is recognised by that, too.</summary>
    public void AddFingerprint(long pictureId, Fingerprint fingerprint)
    {
        lock (_lock)
        {
            if (_fingerprints.Contains((pictureId, fingerprint)))
                return;
            Execute("INSERT INTO fingerprints (picture_id, value) VALUES ($id, $value)", ("$id", pictureId), ("$value", fingerprint.ToBytes()));
            _fingerprints.Add((pictureId, fingerprint));
        }
    }

    /// <summary>The user decided that two pictures are the same: everything known about one moves to the other.</summary>
    public void ConfirmSame(long keepId, long otherId)
    {
        if (keepId == otherId)
            return;
        lock (_lock)
        {
            using (var transaction = _connection.BeginTransaction())
            {
                Execute("""
                    UPDATE OR IGNORE fingerprints SET picture_id = $keep WHERE picture_id = $other;
                    UPDATE appearances SET picture_id = $keep WHERE picture_id = $other;
                    UPDATE files SET picture_id = $keep WHERE picture_id = $other;
                    UPDATE similar_pictures SET known_id = $keep WHERE known_id = $other AND picture_id <> $keep;
                    UPDATE pictures SET rejected_at = coalesce(rejected_at, (SELECT rejected_at FROM pictures WHERE id = $other)) WHERE id = $keep;
                    INSERT OR IGNORE INTO different_pictures (a, b)
                        SELECT min($keep, x), max($keep, x)
                        FROM (SELECT CASE WHEN a = $other THEN b ELSE a END AS x FROM different_pictures WHERE a = $other OR b = $other)
                        WHERE x <> $keep;
                    DELETE FROM different_pictures WHERE a = $keep AND b = $other OR a = $other AND b = $keep;
                    DELETE FROM pictures WHERE id = $other;
                    """, ("$keep", keepId), ("$other", otherId));
                transaction.Commit();
            }
            LoadFingerprints();
            _version++;
        }
    }

    /// <summary>The user decided that two pictures differ; do not ask again.</summary>
    public void ConfirmDifferent(long firstId, long secondId)
    {
        lock (_lock)
        {
            var (a, b) = Pair(firstId, secondId);
            Execute("""
                INSERT OR IGNORE INTO different_pictures (a, b) VALUES ($a, $b);
                DELETE FROM similar_pictures WHERE picture_id = $a AND known_id = $b OR picture_id = $b AND known_id = $a;
                """, ("$a", a), ("$b", b));
            _different.Add((a, b));
        }
    }

    /// <summary>Remembers that the user has to say whether a picture is the same as a known one, or with null that there is nothing to ask.</summary>
    public void RememberSimilar(long pictureId, long? knownId)
    {
        lock (_lock)
        {
            if (knownId is { } known)
                Execute("INSERT OR REPLACE INTO similar_pictures (picture_id, known_id) VALUES ($id, $known)", ("$id", pictureId), ("$known", known));
            else
                Execute("DELETE FROM similar_pictures WHERE picture_id = $id", ("$id", pictureId));
        }
    }

    /// <summary>The known picture that the user has to compare this one with, or null. Known means that it is still saved or rejected.</summary>
    public PictureStatus? FindSimilar(long pictureId)
    {
        lock (_lock)
            return Query("SELECT known_id FROM similar_pictures WHERE picture_id = $id", r => (long?)r.GetInt64(0), ("$id", pictureId)).FirstOrDefault() is { } known
                && !AreDifferent(known, pictureId) && FindStatus(known) is { } status && (status.IsOwned || status.IsRejected) ? status : null;
    }

    public bool AreDifferent(long firstId, long secondId)
    {
        lock (_lock)
            return _different.Contains(Pair(firstId, secondId));
    }

    /// <summary>
    /// The user decided that a picture is not the known one it was compared with. That was the most similar one, so the less
    /// similar ones are not asked about either: dark pictures with little detail look a bit like dozens of others.
    /// </summary>
    public void ConfirmNew(long pictureId, long comparedWithId)
    {
        lock (_lock)
        {
            ConfirmDifferent(comparedWithId, pictureId);
            var own = _fingerprints.Where(f => f.PictureId == pictureId).Select(f => f.Fingerprint).ToList();
            foreach (var other in _fingerprints.Where(f => f.PictureId != pictureId && own.Any(o => o.DistanceTo(f.Fingerprint) <= Fingerprint.UnsureLimit))
                .Select(f => f.PictureId).Distinct().ToList())
                ConfirmDifferent(other, pictureId);
        }
    }

    /// <summary>The picture that a saved file shows, or null when there is no such file.</summary>
    public long? FindPictureId(string path)
    {
        lock (_lock)
            return Query("SELECT picture_id FROM files WHERE path = $path", r => (long?)r.GetInt64(0), ("$path", path)).FirstOrDefault();
    }

    public void RecordAppearance(MarketImage image, long pictureId)
    {
        lock (_lock)
            Execute("""
                INSERT INTO appearances (market, date, picture_id, image_key, caption, headline, copyright, description)
                VALUES ($market, $date, $picture, $key, $caption, $headline, $copyright, $description)
                ON CONFLICT (market, date) DO UPDATE SET
                    picture_id = excluded.picture_id, image_key = excluded.image_key, caption = excluded.caption,
                    headline = excluded.headline, copyright = excluded.copyright,
                    description = coalesce(excluded.description, description)
                """,
                ("$market", image.Market.Code), ("$date", Format(image.Date)), ("$picture", pictureId), ("$key", image.Key),
                ("$caption", image.Caption), ("$headline", image.Headline), ("$copyright", image.Copyright), ("$description", image.Description));
    }

    /// <summary>Every place and day the picture was shown, as far as known; English captions first.</summary>
    public IReadOnlyList<MarketImage> GetAppearances(long pictureId)
    {
        lock (_lock)
            return QueryAppearances("WHERE picture_id = $id", ("$id", pictureId)).Select(a => a.Image).ToList();
    }

    /// <summary>
    /// What is known to have been shown in a period, whether each picture is still missing, neither saved nor rejected,
    /// and whether it looks like a known one, so that the user has to decide about it.
    /// </summary>
    public IReadOnlyList<(string Market, DateOnly Date, long PictureId, bool IsMissing, bool IsUnsure)> GetShown(DateOnly from, DateOnly to)
    {
        lock (_lock)
            return Query("""
                SELECT a.market, a.date, a.picture_id, p.rejected_at IS NULL AND a.picture_id NOT IN (SELECT picture_id FROM files),
                    a.picture_id IN (SELECT s.picture_id FROM similar_pictures s JOIN pictures k ON k.id = s.known_id
                        WHERE k.rejected_at IS NOT NULL OR k.id IN (SELECT picture_id FROM files))
                FROM appearances a JOIN pictures p ON p.id = a.picture_id WHERE a.date BETWEEN $from AND $to
                """, r => (r.GetString(0), DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.GetInt64(2), r.GetInt64(3) != 0, r.GetInt64(4) != 0),
                ("$from", Format(from)), ("$to", Format(to)));
    }

    /// <summary>All pictures that are saved or rejected, with where they were shown.</summary>
    public IReadOnlyList<(PictureStatus Status, IReadOnlyList<MarketImage> Images)> GetCollection()
    {
        lock (_lock)
        {
            const string Decided = "(SELECT picture_id FROM files UNION SELECT id FROM pictures WHERE rejected_at IS NOT NULL)";
            var images = QueryAppearances("WHERE picture_id IN " + Decided).ToLookup(a => a.PictureId, a => a.Image);
            var paths = Query("SELECT picture_id, path FROM files", r => (Id: r.GetInt64(0), Path: r.GetString(1))).ToDictionary(f => f.Path, f => f.Id);
            var files = QueryFiles("ORDER BY date, path").ToLookup(f => paths[f.Path]);
            return Query("SELECT id, rejected_at FROM pictures WHERE id IN " + Decided, r => (Id: r.GetInt64(0), RejectedAt: ReadTime(r, 1)))
                .Select(p => (new PictureStatus(p.Id, p.RejectedAt, files[p.Id].ToList()), (IReadOnlyList<MarketImage>)images[p.Id].ToList()))
                .ToList();
        }
    }

    private IEnumerable<(long PictureId, MarketImage Image)> QueryAppearances(string filter, params (string, object?)[] parameters)
    {
        return Query("SELECT picture_id, market, date, caption, headline, copyright, description, image_key FROM appearances " + filter + " ORDER BY date",
                r => Markets.Find(r.GetString(1)) is not { } market ? default : (PictureId: r.GetInt64(0), Image: Read(r, market)), parameters)
            .Where(a => a.Image is not null)
            .OrderBy(a => Markets.NamingRank(a.Image.Market));

        static MarketImage Read(SqliteDataReader r, Market market)
        {
            var key = r.GetString(7);
            var isBingId = key.StartsWith("OHR.", StringComparison.Ordinal);
            return new MarketImage(market, DateOnly.ParseExact(r.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.GetString(3), Text(r, 4), Text(r, 5), Text(r, 6), isBingId ? key : null, isBingId ? null : new Uri(key));
        }

        static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static DateTimeOffset? ReadTime(SqliteDataReader r, int i) =>
        r.IsDBNull(i) ? null : DateTimeOffset.Parse(r.GetString(i), CultureInfo.InvariantCulture);

    /// <summary>Like <see cref="GetStatus"/>, but null when the picture is gone, e.g. merged with another.</summary>
    public PictureStatus? FindStatus(long pictureId)
    {
        lock (_lock)
        {
            var rejected = Query("SELECT rejected_at FROM pictures WHERE id = $id",
                r => ReadTime(r, 0), ("$id", pictureId));
            if (rejected.Count == 0)
                return null;
            return new PictureStatus(pictureId, rejected[0], QueryFiles("WHERE picture_id = $id ORDER BY date, path", ("$id", pictureId)));
        }
    }

    public PictureStatus GetStatus(long pictureId) =>
        FindStatus(pictureId) ?? throw new KeyNotFoundException($"There is no picture {pictureId}.");

    /// <param name="at">When it was rejected, or null to undo.</param>
    public void SetRejected(long pictureId, DateTimeOffset? at)
    {
        lock (_lock)
        {
            Execute("UPDATE pictures SET rejected_at = $at WHERE id = $id",
                ("$at", at?.ToString("O", CultureInfo.InvariantCulture)), ("$id", pictureId));
            _version++;
        }
    }

    public IReadOnlyList<LibraryFile> GetFiles()
    {
        lock (_lock)
            return QueryFiles("ORDER BY path");
    }

    public void PutFile(LibraryFile file, long pictureId)
    {
        lock (_lock)
        {
            Execute("""
                INSERT OR REPLACE INTO files (path, picture_id, size, modified_at, width, height, market, date)
                VALUES ($path, $picture, $size, $modified, $width, $height, $market, $date)
                """,
                ("$path", file.Path), ("$picture", pictureId), ("$size", file.Size), ("$modified", file.ModifiedUtc.Ticks),
                ("$width", file.Width), ("$height", file.Height), ("$market", file.Market?.Code),
                ("$date", file.Date is { } date ? Format(date) : null));
            _version++;
        }
    }

    /// <summary>
    /// Forgets that the file exists, with all names it had; does not touch the file itself. Otherwise another file that gets
    /// the same name later would count as renamed, and an undo would give it the old name of this one.
    /// </summary>
    public void RemoveFile(string path)
    {
        lock (_lock)
        {
            // A name that a later rename started from belongs to the history of a file that is now called something else.
            Execute("""
                DELETE FROM files WHERE path = $path;
                DELETE FROM downloads WHERE path = $path;
                WITH RECURSIVE history (batch, new_path, old_path) AS (
                    SELECT batch, new_path, old_path FROM renames r WHERE new_path = $path
                        AND NOT EXISTS (SELECT 1 FROM renames later WHERE later.old_path = r.new_path COLLATE NOCASE AND later.batch > r.batch)
                    UNION
                    SELECT r.batch, r.new_path, r.old_path FROM history h JOIN renames r ON r.new_path = h.old_path AND r.batch < h.batch)
                DELETE FROM renames WHERE (batch, new_path) IN (SELECT batch, new_path FROM history);
                """, ("$path", path));
            _version++;
        }
    }

    /// <summary>The file has got another name, but is otherwise the same.</summary>
    public void RenameFile(string oldPath, string newPath)
    {
        lock (_lock)
        {
            Execute("UPDATE files SET path = $new WHERE path = $old; UPDATE downloads SET path = $new WHERE path = $old", ("$new", newPath), ("$old", oldPath));
            _version++;
        }
    }

    /// <summary>The file was saved together with the others of the batch.</summary>
    public void NoteDownload(long batch, string path)
    {
        lock (_lock)
            Execute("INSERT OR REPLACE INTO downloads (path, batch) VALUES ($path, $batch)", ("$path", path), ("$batch", batch));
    }

    /// <summary>What is left of the last batch of downloads; batch 0 when there is nothing.</summary>
    public (long Batch, IReadOnlyList<string> Paths) GetLastDownloads()
    {
        lock (_lock)
        {
            var batch = Query("SELECT coalesce(max(batch), 0) FROM downloads", r => r.GetInt64(0))[0];
            return (batch, Query("SELECT path FROM downloads WHERE batch = $batch ORDER BY path", r => r.GetString(0), ("$batch", batch)));
        }
    }

    /// <param name="batch">What was renamed together has the same number, and is undone together.</param>
    public void NoteRename(long batch, Rename rename)
    {
        lock (_lock)
            Execute("INSERT INTO renames (batch, renamed_at, old_path, new_path) VALUES ($batch, $now, $old, $new)", ("$batch", batch),
                ("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)), ("$old", rename.OldPath), ("$new", rename.NewPath));
    }

    public void ForgetRename(long batch, string newPath)
    {
        lock (_lock)
            Execute("DELETE FROM renames WHERE batch = $batch AND new_path = $new", ("$batch", batch), ("$new", newPath));
    }

    /// <summary>
    /// Notes that these names are in English already, so that they are not translated again. That is about the name, not
    /// the file: it stays true when the file is deleted, and another one gets the same name.
    /// </summary>
    public void NoteEnglishNames(IReadOnlyList<string> paths)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            foreach (var path in paths)
                Execute("INSERT OR IGNORE INTO english_names (path) VALUES ($path)", ("$path", path));
            transaction.Commit();
        }
    }

    /// <summary>What was renamed last and not undone; batch 0 when there is nothing.</summary>
    public (long Batch, IReadOnlyList<Rename> Renames) GetLastRenames()
    {
        lock (_lock)
        {
            var batch = Query("SELECT coalesce(max(batch), 0) FROM renames", r => r.GetInt64(0))[0];
            return (batch, Query("SELECT old_path, new_path FROM renames WHERE batch = $batch ORDER BY old_path",
                r => new Rename(r.GetString(0), r.GetString(1)), ("$batch", batch)));
        }
    }

    /// <summary>The fingerprint computed earlier for a published image, so that it need not be downloaded again.</summary>
    public Fingerprint? FindFingerprint(string imageKey)
    {
        lock (_lock)
        {
            var found = Query("SELECT value FROM image_fingerprints WHERE image_key = $key",
                r => Fingerprint.FromBytes(r.GetFieldValue<byte[]>(0)), ("$key", imageKey));
            return found.Count == 0 ? null : found[0];
        }
    }

    public void RememberFingerprint(string imageKey, Fingerprint fingerprint)
    {
        lock (_lock)
            Execute("INSERT OR REPLACE INTO image_fingerprints (image_key, value) VALUES ($key, $value)",
                ("$key", imageKey), ("$value", fingerprint.ToBytes()));
    }

    /// <summary>Writes a consistent copy, also while the library is in use.</summary>
    public void CopyTo(string path)
    {
        lock (_lock)
        {
            using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            target.Open();
            _connection.BackupDatabase(target);
            using var command = target.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = DELETE"; // a single self-contained file
            command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_lock)
            _connection.Dispose();
    }

    private long AddPicture(Fingerprint fingerprint)
    {
        using var transaction = _connection.BeginTransaction();
        var id = Query("INSERT INTO pictures (first_seen) VALUES ($now) RETURNING id", r => r.GetInt64(0),
            ("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)))[0];
        Execute("INSERT INTO fingerprints (picture_id, value) VALUES ($id, $value)", ("$id", id), ("$value", fingerprint.ToBytes()));
        transaction.Commit();
        _fingerprints.Add((id, fingerprint));
        return id;
    }

    private void CreateSchema()
    {
        var version = Query("PRAGMA user_version", r => r.GetInt32(0))[0];
        if (version == SchemaVersion)
            return;
        if (version is < 0 or > SchemaVersion)
            throw new InvalidOperationException($"The database has version {version}, but this app only knows version {SchemaVersion}.");

        using var transaction = _connection.BeginTransaction();
        if (version < 1)
            CreateFirstTables();
        if (version < 2)
            Execute("""
            CREATE TABLE renames (
                batch INTEGER NOT NULL,
                new_path TEXT NOT NULL COLLATE NOCASE,
                old_path TEXT NOT NULL,
                renamed_at TEXT NOT NULL,
                PRIMARY KEY (batch, new_path)) WITHOUT ROWID;
            CREATE INDEX renames_path ON renames (new_path);
            """);
        Execute($"""
            CREATE TABLE downloads (
                path TEXT PRIMARY KEY COLLATE NOCASE,
                batch INTEGER NOT NULL) WITHOUT ROWID;
            PRAGMA user_version = {SchemaVersion};
            """);
        transaction.Commit();
    }

    private void CreateFirstTables()
    {
        Execute("""
            CREATE TABLE pictures (
                id INTEGER PRIMARY KEY,
                first_seen TEXT NOT NULL,
                rejected_at TEXT);
            CREATE TABLE fingerprints (
                picture_id INTEGER NOT NULL REFERENCES pictures ON DELETE CASCADE,
                value BLOB NOT NULL,
                PRIMARY KEY (picture_id, value)) WITHOUT ROWID;
            CREATE TABLE different_pictures (
                a INTEGER NOT NULL REFERENCES pictures ON DELETE CASCADE,
                b INTEGER NOT NULL REFERENCES pictures ON DELETE CASCADE,
                PRIMARY KEY (a, b)) WITHOUT ROWID;
            CREATE TABLE appearances (
                market TEXT NOT NULL,
                date TEXT NOT NULL,
                picture_id INTEGER NOT NULL REFERENCES pictures,
                image_key TEXT NOT NULL,
                caption TEXT NOT NULL,
                headline TEXT,
                copyright TEXT,
                description TEXT,
                PRIMARY KEY (market, date)) WITHOUT ROWID;
            CREATE INDEX appearances_picture ON appearances (picture_id);
            CREATE TABLE files (
                path TEXT PRIMARY KEY COLLATE NOCASE,
                picture_id INTEGER NOT NULL REFERENCES pictures,
                size INTEGER NOT NULL,
                modified_at INTEGER NOT NULL,
                width INTEGER NOT NULL,
                height INTEGER NOT NULL,
                market TEXT,
                date TEXT);
            CREATE INDEX files_picture ON files (picture_id);
            CREATE TABLE image_fingerprints (
                image_key TEXT PRIMARY KEY,
                value BLOB NOT NULL) WITHOUT ROWID;
            """);
    }

    private void LoadFingerprints()
    {
        _fingerprints.Clear();
        _fingerprints.AddRange(Query("SELECT picture_id, value FROM fingerprints",
            r => (r.GetInt64(0), Fingerprint.FromBytes(r.GetFieldValue<byte[]>(1)))));
        _different.Clear();
        _different.UnionWith(Query("SELECT a, b FROM different_pictures", r => (r.GetInt64(0), r.GetInt64(1))));
    }

    private List<LibraryFile> QueryFiles(string filter, params (string, object?)[] parameters) =>
        Query("SELECT path, size, modified_at, width, height, market, date, EXISTS (SELECT 1 FROM renames WHERE new_path = path), EXISTS (SELECT 1 FROM english_names e WHERE e.path = files.path) FROM files " + filter,
            r => new LibraryFile(r.GetString(0), r.GetInt64(1), new DateTime(r.GetInt64(2), DateTimeKind.Utc), r.GetInt32(3), r.GetInt32(4),
                r.IsDBNull(5) ? null : Markets.Find(r.GetString(5)),
                r.IsDBNull(6) ? null : DateOnly.ParseExact(r.GetString(6), "yyyy-MM-dd", CultureInfo.InvariantCulture)) { IsRenamed = r.GetBoolean(7), IsNameEnglish = r.GetBoolean(8) },
            parameters);

    private static (long, long) Pair(long x, long y) => (Math.Min(x, y), Math.Max(x, y));

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void Execute(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand(); // takes part in the connection's current transaction
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
}

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using Microsoft.Data.Sqlite;

namespace GameServer.Storage;

/// <summary>
/// Builds a database from the SQL in git (Agents/docs/dev/databases.md): the schema files in <c>sql/base/&lt;db&gt;/</c>,
/// then the update files of the database's folders in name order, then its pending files. Each file runs once, in a
/// transaction of its own, and is recorded in the database's <c>updates</c> table with the SHA-1 of its text: a recorded
/// file whose text changed stops the server (a fix is a new update), and so does a file that fails. A file renamed with the
/// same text (a pending update the merge moved and dated) only has its record renamed.
/// <para>A mod (Agents/docs/dev/modding.md) brings world data the same way: the update files in its
/// <c>sql/updates/world/</c> run after the repository's own, under the same rules.</para>
/// <para>Several processes may update one file at once (Auth and the Gateway both open the player databases): each file
/// is applied under SQLite's write lock and checked again there, so it runs once.</para>
/// </summary>
public static class SqlUpdater
{
    /// <summary>The databases and the folders of <c>sql/updates/</c> each one applies, merged in name order.</summary>
    static readonly Dictionary<string, string[]> UpdateFolders = new(StringComparer.Ordinal)
    {
        ["auth"] = ["auth"],
        ["characters"] = ["characters"],
        ["client"] = ["client", "client_fixes"],
        ["world"] = ["world", "ruthless"],
        ["logs"] = ["logs"],
    };

    public static IReadOnlyCollection<string> Databases => UpdateFolders.Keys;

    /// <summary>sql/ at the repository root (servers run there), or <c>Game_SQL_DIR</c>.</summary>
    public static string Root => Environment.GetEnvironmentVariable("Game_SQL_DIR") ?? "sql";

    public sealed record Script(string Name, string Path, bool Base, bool Pending);

    /// <summary>The database a mod may bring updates for.</summary>
    const string ModDatabase = "world";

    /// <summary>The update files the mods bring for <paramref name="database"/>, from each mod's sql folder
    /// (<c>Mods/Binaries/&lt;id&gt;/sql</c>): its <c>updates/world/</c> files, all mods merged in name order. A name is
    /// <c>mods/&lt;id&gt;/updates/world/x.sql</c>. Only the world database takes them.</summary>
    public static IReadOnlyList<Script> ModUpdates(string database, IEnumerable<string> mods) =>
        database != ModDatabase ? [] :
        [.. mods.SelectMany(sql => Files(sql, $"updates/{database}")
                .Select(s => s with { Name = $"mods/{System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(sql)))}/{s.Name}" }))
            .OrderBy(s => System.IO.Path.GetFileName(s.Name), StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal)];

    /// <summary>The files that build <paramref name="database"/>, in the order they apply. A name is the path under
    /// <paramref name="root"/> with forward slashes (<c>updates/world/2026_11_09_120000_x.sql</c>).</summary>
    public static IReadOnlyList<Script> Scripts(string database, string? root = null)
    {
        root ??= Root;
        if (!UpdateFolders.TryGetValue(database, out var folders)) throw new ArgumentException($"no database {database}", nameof(database));
        if (!Directory.Exists(System.IO.Path.Combine(root, "base", database)))
            throw new DirectoryNotFoundException($"{System.IO.Path.Combine(root, "base", database)} is missing: run the server from the repository root " +
                "(or set Game_SQL_DIR to the sql folder)");
        var result = Files(root, $"base/{database}").Select(f => f with { Base = true }).ToList();
        result.AddRange(folders.SelectMany(f => Files(root, $"updates/{f}"))
            .OrderBy(s => System.IO.Path.GetFileName(s.Name), StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal));
        result.AddRange(folders.SelectMany(f => Files(root, $"updates/pending_{f}")).Select(s => s with { Pending = true })
            .OrderBy(s => s.Name, StringComparer.Ordinal));
        return result;
    }

    static IEnumerable<Script> Files(string root, string folder)
    {
        string path = System.IO.Path.Combine(root, folder);
        return Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.sql").Order(StringComparer.Ordinal)
                .Select(f => new Script($"{folder}/{System.IO.Path.GetFileName(f)}", f, false, false))
            : [];
    }

    const int DefaultBusyTimeoutMs = 10_000;
    const int UpdateBusyTimeoutMs = 600_000;
    // Mirror git's racy-file guard: never trust an mtime stamp written within 2 seconds of the file's mtime.
    const long RacyMarginTicks = 2 * TimeSpan.TicksPerSecond;

    readonly record struct VerifiedStamp(string Path, long Size, long MtimeTicks, string Hash, long VerifiedUtc);

    /// <summary>The text a file's hash and run use: line ends as LF, so a checkout with CRLF hashes the same.</summary>
    public static string Text(string path) => File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n");

    public static string Hash(string text) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(text)));

    // Streams UTF-8 SQL directly into SHA-1 while normalizing CRLF -> LF (matching Hash(Text(path))) without
    // allocating ~1.6 GiB of UTF-16 strings across 2,000+ client SQL files on every startup.
    static string HashFile(string path, IncrementalHash sha1, byte[] buffer)
    {
        Span<byte> digest = stackalloc byte[SHA1.HashSizeInBytes];
        using var stream = File.OpenRead(path);
        int carry = 0;
        bool firstChunk = true;
        bool pendingCr = false;
        while (true)
        {
            int read = stream.Read(buffer, carry, buffer.Length - carry);
            int total = carry + read;
            bool eof = read == 0;
            // On the first read, fill at least 3 bytes (until EOF) so a BOM is never split across reads.
            while (firstChunk && total < 3 && !eof)
            {
                int more = stream.Read(buffer, total, buffer.Length - total);
                if (more == 0) { eof = true; break; }
                total += more;
            }
            if (total == 0) break;

            int start = 0;
            if (firstChunk)
            {
                firstChunk = false;
                if (total >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF)))
                {
                    sha1.GetHashAndReset(digest);
                    return Hash(Text(path));
                }
                if (total >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF) start = 3;
            }

            var span = buffer.AsSpan(start, total - start);
            carry = 0;
            if (!span.IsEmpty && !Ascii.IsValid(span))
            {
                if (!eof)
                {
                    int tail = span.Length - 1;
                    int back = 0;
                    while (tail > 0 && back < 3 && (span[tail] & 0xC0) == 0x80) { tail--; back++; }
                    if (Rune.DecodeFromUtf8(span[tail..], out _, out _) == OperationStatus.NeedMoreData)
                    {
                        carry = span.Length - tail;
                        span = span[..tail];
                    }
                }
                if (!Utf8.IsValid(span))
                {
                    sha1.GetHashAndReset(digest);
                    return Hash(Text(path));
                }
            }

            if (!span.IsEmpty)
            {
                if (pendingCr)
                {
                    if (span[0] != (byte)'\n') sha1.AppendData("\r"u8);
                    pendingCr = false;
                }
                var rest = span;
                while (true)
                {
                    int cr = rest.IndexOf((byte)'\r');
                    if (cr < 0) { sha1.AppendData(rest); break; }
                    if (cr > 0) sha1.AppendData(rest[..cr]);
                    if (cr + 1 < rest.Length)
                    {
                        if (rest[cr + 1] != (byte)'\n') sha1.AppendData(rest.Slice(cr, 1));
                        rest = rest[(cr + 1)..];
                    }
                    else
                    {
                        pendingCr = true;
                        break;
                    }
                }
            }

            if (carry > 0) Buffer.BlockCopy(buffer, total - carry, buffer, 0, carry);
            if (eof) break;
        }

        if (pendingCr) sha1.AppendData("\r"u8);
        sha1.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>Opens <paramref name="path"/> (creating it), the way every database here is opened: write-ahead log,
    /// synchronous=FULL, a busy timeout, and no pooling (closing lets go of the file).</summary>
    public static SqliteConnection Open(string path) => Open(path, DefaultBusyTimeoutMs);

    static SqliteConnection Open(string path, int busyTimeoutMs)
    {
        if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        try
        {
            // Set busy_timeout before journal_mode=WAL so concurrent fresh-DB openers wait instead of failing SQLITE_BUSY.
            Execute(db, $"PRAGMA busy_timeout={busyTimeoutMs}");
            if (Scalar(db, "PRAGMA journal_mode=WAL") is not "wal") throw new IOException($"{path}: SQLite's write-ahead log is not available here");
            Execute(db, "PRAGMA synchronous=FULL");
        }
        catch
        {
            db.Dispose();
            throw;
        }
        return db;
    }

    /// <summary>Brings the database at <paramref name="path"/> up to date (<see cref="Update(SqliteConnection, string, string?, Action{string}?, IEnumerable{string}?)"/>).</summary>
    public static int Update(string path, string database, string? root = null, Action<string>? log = null)
    {
        using var db = Open(path, UpdateBusyTimeoutMs);
        return Update(db, database, root, log);
    }

    /// <summary>Applies every file of <paramref name="database"/> not yet recorded in the connection's main database.
    /// Returns how many ran. Throws <see cref="SqlUpdateException"/> on a failed or changed file; what ran before it
    /// stays. <paramref name="mods"/>: the sql folders of the mods that are on (<see cref="ModUpdates"/>).</summary>
    public static int Update(SqliteConnection db, string database, string? root = null, Action<string>? log = null,
        IEnumerable<string>? mods = null)
    {
        log ??= Console.WriteLine;
        root ??= Root;
        var baseScripts = Scripts(database, root);
        var modScripts = ModUpdates(database, mods ?? []);
        int totalCount = baseScripts.Count + modScripts.Count;

        // A large update may hold the write lock a while; raise busy_timeout before reads/DDL so another process waits.
        Execute(db, $"PRAGMA busy_timeout={UpdateBusyTimeoutMs}");
        int ran = 0;
        try
        {
            bool hasUpdatesTable = TableExists(db, "updates");
            var recorded = hasUpdatesTable ? Recorded(db) : new Dictionary<string, string>(StringComparer.Ordinal);
            bool hasVerifiedTable = TableExists(db, "updates_verified");
            var verified = hasVerifiedTable ? LoadVerified(db) : new Dictionary<string, VerifiedStamp>(StringComparer.Ordinal);

            var allScripts = new Script[totalCount];
            var fullPaths = new string[totalCount];
            var sizes = new long[totalCount];
            var mtimes = new long[totalCount];
            var isSymlink = new bool[totalCount];
            var hashes = new string?[totalCount];
            var hashed = new bool[totalCount];
            var toHash = new List<int>();
            long nowTicks = DateTime.UtcNow.Ticks;

            for (int i = 0; i < totalCount; i++)
            {
                var script = i < baseScripts.Count ? baseScripts[i] : modScripts[i - baseScripts.Count];
                allScripts[i] = script;
                string fullPath = System.IO.Path.GetFullPath(script.Path);
                var info = new FileInfo(fullPath);
                bool symlink = info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
                fullPaths[i] = fullPath;
                isSymlink[i] = symlink;
                sizes[i] = info.Length;
                mtimes[i] = info.LastWriteTimeUtc.Ticks;

                if (!symlink
                    && recorded.TryGetValue(script.Name, out string? recordedHash)
                    && verified.TryGetValue(script.Name, out var stamp)
                    && stamp.Hash == recordedHash
                    && stamp.Size == sizes[i]
                    && stamp.MtimeTicks == mtimes[i]
                    && string.Equals(stamp.Path, fullPath, StringComparison.Ordinal)
                    && mtimes[i] <= stamp.VerifiedUtc - RacyMarginTicks
                    && nowTicks - mtimes[i] >= RacyMarginTicks)
                {
                    hashes[i] = stamp.Hash;
                }
                else
                {
                    toHash.Add(i);
                }
            }

            if (toHash.Count >= 16)
            {
                Parallel.ForEach(toHash,
                    () => (Sha1: IncrementalHash.CreateHash(HashAlgorithmName.SHA1), Buffer: ArrayPool<byte>.Shared.Rent(65536)),
                    (index, _, local) =>
                    {
                        hashes[index] = HashFile(allScripts[index].Path, local.Sha1, local.Buffer);
                        hashed[index] = true;
                        return local;
                    },
                    local =>
                    {
                        local.Sha1.Dispose();
                        ArrayPool<byte>.Shared.Return(local.Buffer);
                    });
            }
            else if (toHash.Count > 0)
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                    foreach (int index in toHash)
                    {
                        hashes[index] = HashFile(allScripts[index].Path, sha1, buffer);
                        hashed[index] = true;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            var scripts = new List<(Script Script, string Hash, int Index)>(totalCount);
            var texts = new Dictionary<string, string>(baseScripts.Count, StringComparer.Ordinal);
            for (int i = 0; i < baseScripts.Count; i++)
            {
                var script = allScripts[i];
                string hash = hashes[i]!;
                scripts.Add((script, hash, i));
                if (!script.Base) texts.TryAdd(hash, script.Name);
            }
            // A mod's file with the text of a file already here (the repository's own first) is that file, not a second
            // one: while a file moves between the two, a server may see both.
            for (int i = baseScripts.Count; i < totalCount; i++)
            {
                var script = allScripts[i];
                string hash = hashes[i]!;
                if (texts.TryAdd(hash, script.Name)) scripts.Add((script, hash, i));
                else log($"[sql] {database}: {script.Name} has the text of {texts[hash]}: not run beside it");
            }

            bool needsApply = false;
            for (int i = 0; i < scripts.Count; i++)
            {
                var (script, hash, _) = scripts[i];
                if (recorded.TryGetValue(script.Name, out string? had))
                {
                    if (had != hash) throw Changed(database, script);
                }
                else
                {
                    needsApply = true;
                }
            }

            if (!hasUpdatesTable || needsApply)
            {
                if (!hasUpdatesTable)
                {
                    Execute(db, """
                        CREATE TABLE IF NOT EXISTS updates (
                            name TEXT PRIMARY KEY,
                            hash TEXT NOT NULL,
                            state TEXT NOT NULL CHECK (state IN ('BASE', 'UPDATE', 'PENDING')),
                            applied_utc TEXT NOT NULL,
                            speed_ms INTEGER NOT NULL
                        ) STRICT
                        """);
                    recorded = Recorded(db);
                }
                var present = scripts.Select(s => s.Script.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var (script, hash, _) in scripts)
                {
                    if (recorded.TryGetValue(script.Name, out string? had))
                    {
                        if (had != hash) throw Changed(database, script);
                        continue;
                    }
                    string text = Text(script.Path);
                    if (Apply(db, database, root, script, text, Hash(text), log, present)) ran++;
                    recorded[script.Name] = hash;
                }
            }

            List<(string Name, VerifiedStamp Stamp)>? stampsToWrite = null;
            // Use the timestamp captured before statting/hashing so files edited in-place during the run stay racy.
            long verifiedUtc = nowTicks;
            foreach (var (script, hash, index) in scripts)
            {
                if (!hashed[index] || isSymlink[index]) continue;
                var next = new VerifiedStamp(fullPaths[index], sizes[index], mtimes[index], hash, verifiedUtc);
                if (!verified.TryGetValue(script.Name, out var prev)
                    || prev.Hash != next.Hash || prev.Size != next.Size || prev.MtimeTicks != next.MtimeTicks
                    || !string.Equals(prev.Path, next.Path, StringComparison.Ordinal)
                    || prev.MtimeTicks > prev.VerifiedUtc - RacyMarginTicks)
                {
                    (stampsToWrite ??= []).Add((script.Name, next));
                }
            }
            if (stampsToWrite is { Count: > 0 })
                SaveVerified(db, hasVerifiedTable, stampsToWrite);
        }
        finally
        {
            Execute(db, $"PRAGMA busy_timeout={DefaultBusyTimeoutMs}");
        }
        if (ran > 0) log($"[sql] {database}: {ran} file(s) applied");
        return ran;
    }

    static bool TableExists(SqliteConnection db, string tableName)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name";
        c.Parameters.AddWithValue("$name", tableName);
        return c.ExecuteScalar() is not null;
    }

    static Dictionary<string, VerifiedStamp> LoadVerified(SqliteConnection db)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT name, path, size, mtime_ticks, hash, verified_utc FROM updates_verified";
        using var r = c.ExecuteReader();
        var result = new Dictionary<string, VerifiedStamp>(StringComparer.Ordinal);
        while (r.Read())
            result[r.GetString(0)] = new(r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4), r.GetInt64(5));
        return result;
    }

    static void SaveVerified(SqliteConnection db, bool hasTable, List<(string Name, VerifiedStamp Stamp)> stamps)
    {
        if (!hasTable)
        {
            Execute(db, """
                CREATE TABLE IF NOT EXISTS updates_verified (
                    name TEXT PRIMARY KEY,
                    path TEXT NOT NULL,
                    size INTEGER NOT NULL,
                    mtime_ticks INTEGER NOT NULL,
                    hash TEXT NOT NULL,
                    verified_utc INTEGER NOT NULL
                ) STRICT
                """);
        }
        using var tx = db.BeginTransaction(deferred: false);
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = """
            INSERT OR REPLACE INTO updates_verified (name, path, size, mtime_ticks, hash, verified_utc)
            VALUES ($name, $path, $size, $mtime, $hash, $verified)
            """;
        var pName = c.Parameters.Add("$name", SqliteType.Text);
        var pPath = c.Parameters.Add("$path", SqliteType.Text);
        var pSize = c.Parameters.Add("$size", SqliteType.Integer);
        var pMtime = c.Parameters.Add("$mtime", SqliteType.Integer);
        var pHash = c.Parameters.Add("$hash", SqliteType.Text);
        var pVerified = c.Parameters.Add("$verified", SqliteType.Integer);
        c.Prepare();
        foreach (var (name, stamp) in stamps)
        {
            pName.Value = name;
            pPath.Value = stamp.Path;
            pSize.Value = stamp.Size;
            pMtime.Value = stamp.MtimeTicks;
            pHash.Value = stamp.Hash;
            pVerified.Value = stamp.VerifiedUtc;
            c.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Whether <see cref="Update(SqliteConnection, string, string?, Action{string}?, IEnumerable{string}?)"/>
    /// has a file of <paramref name="database"/> (not a mod's) to run.</summary>
    public static bool Pending(SqliteConnection db, string database, string? root = null, SqliteTransaction? tx = null)
    {
        using (var c = db.CreateCommand())
        {
            c.Transaction = tx;
            c.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'updates'";
            if (c.ExecuteScalar() is 0L) return true;
        }
        var recorded = Recorded(db, tx);
        return Scripts(database, root ?? Root).Any(s => !recorded.ContainsKey(s.Name));
    }

    static Dictionary<string, string> Recorded(SqliteConnection db, SqliteTransaction? tx = null)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT name, hash FROM updates";
        using var r = c.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (r.Read()) result[r.GetString(0)] = r.GetString(1);
        return result;
    }

    // One file in one transaction, under the write lock taken at its start (BEGIN IMMEDIATE): another process that applied
    // it in the meantime is seen here, and the file is skipped.
    static bool Apply(SqliteConnection db, string database, string root, Script script, string text, string hash, Action<string> log,
        HashSet<string> present)
    {
        using var tx = db.BeginTransaction(deferred: false);
        string? had = Lookup(db, tx, "SELECT hash FROM updates WHERE name = $v", script.Name);
        if (had is not null)
        {
            tx.Rollback();
            if (had != hash) throw Changed(database, script);
            return false;
        }
        // The same text under a new name: a pending update the merge renamed, or a file that moved between the
        // repository and a mod, whose old file is gone. Rename the record.
        if (!script.Base && Names(db, tx, hash).FirstOrDefault(name => name != script.Name && !present.Contains(name)
                && !File.Exists(System.IO.Path.Combine(root, name))) is { } old)
        {
            Run(db, tx, "UPDATE updates SET name = $name, state = $state WHERE name = $old",
                ("$name", script.Name), ("$state", State(script)), ("$old", old));
            tx.Commit();
            log($"[sql] {database}: {old} is now {script.Name}");
            return false;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (text.Trim().Length > 0) Run(db, tx, text);
        }
        catch (SqliteException e)
        {
            tx.Rollback();
            throw new SqlUpdateException($"[sql] {database}: {script.Name} failed: {e.Message}. Nothing of it was applied; fix the file " +
                (ModOf(script) is { } mod ? $"({script.Path}), or turn the mod {mod} off ({Off(mod)}), and start again"
                    : "(a merged one with a new update) and start again"), e);
        }
        Run(db, tx, "INSERT INTO updates (name, hash, state, applied_utc, speed_ms) VALUES ($name, $hash, $state, $utc, $ms)",
            ("$name", script.Name), ("$hash", hash), ("$state", State(script)), ("$utc", DateTime.UtcNow.ToString("O")),
            ("$ms", watch.ElapsedMilliseconds));
        tx.Commit();
        if (watch.ElapsedMilliseconds >= 1000) log($"[sql] {database}: {script.Name} ({watch.ElapsedMilliseconds} ms)");
        return true;
    }

    static string State(Script s) => s.Base ? "BASE" : s.Pending ? "PENDING" : "UPDATE";

    static SqlUpdateException Changed(string database, Script script) => new(
        ModOf(script) is { } mod
            ? $"[sql] {database}: {script.Name} ({script.Path}) changed after it was applied. A released file never changes: put it back " +
                $"and add a new file, or turn the mod {mod} off ({Off(mod)}). While it is being written, delete its " +
                "row from the updates table to run it again"
            : $"[sql] {database}: {script.Name} changed after it was applied. A merged file never changes: put it back and add a new " +
        (script.Pending ? "update. While it is still pending, delete its row from the updates table (or the database) to run it again"
            : "update with the fix"), null);

    // How a mod is turned off (ModFolders.On): the state file's line wins over its mod.json.
    static string Off(string mod) => $"mod.json \"enabled\": false, or \"{mod} off\" in mod-state.txt when it is listed there";

    // The mod a script is from (its name is mods/<id>/...), or null for the repository's own.
    static string? ModOf(Script script) => script.Name.Split('/') is ["mods", var id, ..] ? id : null;

    static List<string> Names(SqliteConnection db, SqliteTransaction tx, string hash)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT name FROM updates WHERE hash = $v AND state <> 'BASE' ORDER BY rowid";
        c.Parameters.AddWithValue("$v", hash);
        using var r = c.ExecuteReader();
        var names = new List<string>();
        while (r.Read()) names.Add(r.GetString(0));
        return names;
    }

    static string? Lookup(SqliteConnection db, SqliteTransaction tx, string sql, string value)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        c.Parameters.AddWithValue("$v", value);
        return c.ExecuteScalar() as string;
    }

    static void Run(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        c.CommandTimeout = 0;
        foreach (var (name, value) in parameters) c.Parameters.AddWithValue(name, value);
        c.ExecuteNonQuery();
    }

    internal static void Execute(SqliteConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        return c.ExecuteScalar();
    }
}

/// <summary>A database could not be brought up to date: the server does not start.</summary>
public sealed class SqlUpdateException(string message, Exception? inner) : Exception(message, inner);

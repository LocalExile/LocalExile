using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using GameServer.Core.Accounts;
using GameServer.Core.Diagnostics;
using Microsoft.Data.Sqlite;

namespace GameServer.Storage;

/// <summary>
/// The player databases (Agents/docs/dev/databases.md): <c>characters.db</c> (character saves, stashes, the login
/// character list, friends) with <c>auth.db</c> (accounts) attached as <c>auth</c>, so a table of either is named
/// without its database. Both are built and updated from <c>sql/</c> (<see cref="SqlUpdater"/>) when opened.
/// Write-ahead log with synchronous=FULL: a committed transaction survives a crash or a power cut, and one that did not
/// commit leaves nothing behind. Every write runs in a transaction (<see cref="Atomically{T}"/>), so changes that belong
/// together (an item leaving the stash and entering the inventory) are saved together or not at all. The rows written
/// together (a deleted character and its save set aside) are in one file; a transaction across both files is atomic in
/// each of them only.
/// <para>Several processes may open the files (the Gateway saves, Auth sets deleted characters aside); a write waits for
/// another process's transaction to end.</para>
/// </summary>
public sealed class SaveDatabase : IDisposable
{
    public enum Table { Characters, Stashes }

    readonly SqliteConnection _db;
    // Every use of the connection is under this lock, and a transaction holds it from begin to commit: nothing else
    // writes in between. Reentrant, so a transaction can run inside another (it joins it).
    readonly Lock _gate = new();
    bool _inAtomic;
    int _txStartChanges;
    SqliteTransaction? _tx;
    List<Action>? _undo;
    List<Action>? _commit;
    long _ended;
    SqliteCommand? _dataVersion;
    SqliteCommand? _preparedRead;
    static readonly ConditionalWeakTable<Type, object> StatelessConfiguratorTargets = new();
    static readonly object BoxedTrue = new();
    static readonly object BoxedFalse = new();
    const string ProbeSize1 = "a";
    const string ProbeSize2 = "ab";
    static readonly object BoxedZero = 0;
    readonly Dictionary<(string Sql, MethodInfo? Configurator), (SqliteCommand Command, ConfiguredParameter[] Configured)> _preparedCommands = new();
    readonly Dictionary<SqliteCommand, PreparedCheckoutState> _checkedOutPrepared = new(ReferenceEqualityComparer.Instance);
    bool _disposed;

    /// <summary>Called under the connection lock before commit, with whether SQLite has already changed rows.</summary>
    public Action<SaveDatabase, bool>? BeforeCommit { get; set; }

    /// <summary>Optional hook called under the connection lock after an outermost transaction finishes (commit or rollback).</summary>
    public Action<SaveDatabase>? AfterAtomic { get; set; }

    bool HasTransactionWrites => _tx is not null && _db.Handle is { } handle
        && SQLitePCL.raw.sqlite3_total_changes(handle) != _txStartChanges;

    /// <summary>The characters database.</summary>
    public string Path { get; }

    public string AuthPath { get; }

    /// <summary>data/characters.db, or <c>Game_CHARACTERS_DB</c>.</summary>
    public static string DefaultPath => Environment.GetEnvironmentVariable("Game_CHARACTERS_DB") ?? System.IO.Path.Combine("data", "characters.db");

    /// <summary>data/auth.db, or <c>Game_AUTH_DB</c>.</summary>
    public static string DefaultAuthPath => Environment.GetEnvironmentVariable("Game_AUTH_DB") ?? AuthPathFor(DefaultPath);

    /// <summary>The accounts database that goes with a characters database: auth.db beside a characters.db, else
    /// &lt;name&gt;-auth.db (a copied or scratch database keeps its accounts beside it).</summary>
    public static string AuthPathFor(string charactersPath)
    {
        string folder = System.IO.Path.GetDirectoryName(charactersPath) ?? "";
        string name = System.IO.Path.GetFileNameWithoutExtension(charactersPath);
        return System.IO.Path.Combine(folder, name.Equals("characters", StringComparison.OrdinalIgnoreCase) ? "auth.db" : name + "-auth.db");
    }

    /// <summary>The database from before the split (data/saves.db), migrated when a server first opens the default player
    /// databases (<see cref="SavesMigration.MigrateIfNeeded"/>).</summary>
    public static string LegacyPath => System.IO.Path.Combine("data", "saves.db");

    public SaveDatabase(string path, string? authPath = null)
    {
        Path = path;
        AuthPath = authPath ?? (path == DefaultPath ? DefaultAuthPath : AuthPathFor(path));
        SavesMigration.MigrateIfNeeded(path);
        SqlUpdater.Update(AuthPath, "auth");
        _db = SqlUpdater.Open(path);
        try
        {
            SqlUpdater.Update(_db, "characters");
            using (var attach = Command("ATTACH DATABASE $path AS auth", ("$path", AuthPath))) attach.ExecuteNonQuery();
            if (Scalar("PRAGMA auth.journal_mode=WAL") is not "wal") throw new IOException($"{AuthPath}: SQLite's write-ahead log is not available here");
            Execute("PRAGMA auth.synchronous=FULL");
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction: every write it makes is saved when it returns, and none when it
    /// throws (the exception goes on, after the <see cref="OnRollback"/> actions ran). Inside another transaction it joins
    /// that one, and is saved or undone with it. Keep the work synchronous and short: other writers wait for it.
    /// </summary>
    public bool InAtomic { get { lock (_gate) return _inAtomic; } }

    public T Atomically<T>(Func<T> work)
    {
        lock (_gate)
        {
            if (_inAtomic) return work();
            _inAtomic = true;
            bool committed = false;
            try
            {
                T result = work();
                BeforeCommit?.Invoke(this, HasTransactionWrites);
                if (_tx is not null) _tx.Commit();
                committed = true;
                return result;
            }
            catch
            {
                Undo();
                throw;
            }
            finally
            {
                bool hadTx = _tx is not null;
                _tx?.Dispose();
                _tx = null;
                // Reuse the small rollback list on normal saves without retaining a bulk transaction's buffer.
                if (_undo is { Capacity: > 64 }) _undo = null;
                else _undo?.Clear();
                Action[]? commits = committed && _commit is { Count: > 0 } ? [.. _commit] : null;
                if (_commit is { Capacity: > 64 }) _commit = null;
                else _commit?.Clear();
                _inAtomic = false;
                if (hadTx) _ended++;
                AfterAtomic?.Invoke(this);
                if (commits is not null)
                    for (int i = 0; i < commits.Length; i++)
                        try { commits[i](); }
                        catch (Exception e) { Console.WriteLine($"[saves] post-commit hook failed: {ServerLog.Describe(e)}"); }
            }
        }
    }

    /// <summary>
    /// A value that is the same only while nothing in the characters database can have changed: this connection has ended
    /// no transaction (every write is in one) and no other connection has committed (SQLite's data_version, which also
    /// sees Auth's process). What was read under one value may be kept and used again while the value stays the same.
    /// Null inside a transaction, whose reads see its own unfinished writes: read the rows then.
    /// </summary>
    public (long Own, long Others)? Unchanged
    {
        get
        {
            lock (_gate)
            {
                if (_inAtomic) return null;
                return (_ended, ExternalVersion);
            }
        }
    }

    /// <summary>SQLite's <c>data_version</c> for main: advances whenever another connection commits. Safe inside or
    /// outside a transaction; inside <see cref="Atomically{T}"/> it begins the transaction first so the version matches
    /// the transaction's WAL snapshot.</summary>
    public long ExternalVersion
    {
        get
        {
            lock (_gate)
            {
                EnsureTransaction();
                if (_dataVersion is null)
                {
                    _dataVersion = _db.CreateCommand();
                    _dataVersion.CommandText = "PRAGMA main.data_version";
                }
                _dataVersion.Transaction = _tx;
                return Convert.ToInt64(_dataVersion.ExecuteScalar());
            }
        }
    }

    public void Atomically(Action work) => Atomically(() => { work(); return 0; });

    /// <summary>Within a transaction: <paramref name="undo"/> runs if it is undone, so what was changed in memory along
    /// with the rows can be put back (or dropped, to be loaded again).</summary>
    public void OnRollback(Action undo)
    {
        lock (_gate)
        {
            if (!_inAtomic) throw new InvalidOperationException("OnRollback outside a transaction");
            (_undo ??= []).Add(undo);
        }
    }

    /// <summary>Within a transaction: <paramref name="work"/> runs once the transaction commits, while the
    /// database lock is still held (never when it rolls back).</summary>
    public void OnCommit(Action work)
    {
        lock (_gate)
        {
            if (!_inAtomic) throw new InvalidOperationException("OnCommit outside a transaction");
            (_commit ??= []).Add(work);
        }
    }

    void Undo()
    {
        // A commit that failed may already have rolled back on its own.
        if (_tx is not null)
            try { _tx.Rollback(); } catch (Exception e) when (e is SqliteException or InvalidOperationException) { }
        for (int i = (_undo?.Count ?? 0) - 1; i >= 0; i--)
            try { _undo![i](); }
            catch (Exception e) { Console.WriteLine($"[saves] undoing a failed save: {ServerLog.Describe(e)}"); }
    }

    /// <summary>The meta key set once the JSON saves were moved into the save tables (the Gateway's SaveRows.Migrate).</summary>
    public const string RelationalKey = "relational_saves";

    /// <summary>Whether the JSON saves were moved into the save tables (character_saves, stash_saves, items ...).</summary>
    public bool Relational => GetMeta(RelationalKey) is not null;

    /// <summary>The JSON save stored under <paramref name="key"/> in the tables from before the save tables (characters,
    /// stashes), or null when there is none. Only the import of older saves and the move into the save tables use them.</summary>
    public string? Get(Table table, string key)
    {
        lock (_gate)
        {
            using var c = Command($"SELECT save FROM {Name(table)} WHERE {KeyColumn(table)} = $key", ("$key", key));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>Stores a JSON <paramref name="save"/> under <paramref name="key"/> in the tables from before the save
    /// tables, replacing what was there (the import of older saves).</summary>
    public void Put(Table table, string key, string save) => Atomically(() =>
    {
        using var c = Command($"INSERT INTO {Name(table)} ({KeyColumn(table)}, save) VALUES ($key, $save) " +
                              $"ON CONFLICT({KeyColumn(table)}) DO UPDATE SET save = excluded.save", ("$key", key), ("$save", save));
        c.ExecuteNonQuery();
    });

    /// <summary>The items of one stash tab (a stash's row holds its header: tabs, gold, last tab), or null.</summary>
    public string? GetStashTab(string account, int tab)
    {
        lock (_gate)
        {
            using var c = Command("SELECT items FROM stash_tabs WHERE account = $account AND tab = $tab", ("$account", account), ("$tab", tab));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>Stores one stash tab's items, replacing what was there: a change to one tab writes only that tab.</summary>
    public void PutStashTab(string account, int tab, string items) => Atomically(() =>
    {
        using var c = Command("INSERT INTO stash_tabs (account, tab, items) VALUES ($account, $tab, $items) " +
                              "ON CONFLICT(account, tab) DO UPDATE SET items = excluded.items", ("$account", account), ("$tab", tab), ("$items", items));
        c.ExecuteNonQuery();
    });

    /// <summary>Renames a character's live save row (character_saves.name, or legacy characters.name before the move)
    /// inside the active transaction. Child tables reference character_saves.id, so only the name column changes.
    /// Returns false if a live save already exists under <paramref name="newName"/> or a database error occurs.</summary>
    public bool RenameCharacterSave(string oldName, string newName)
    {
        try
        {
            return Atomically(() =>
            {
                bool sameName = SaveNameComparer.Instance.Equals(oldName, newName);
                if (!sameName)
                {
                    using var conflict = Command("SELECT 1 FROM character_saves WHERE name = $new AND deleted_utc IS NULL LIMIT 1",
                        ("$new", newName));
                    if (conflict.ExecuteScalar() is not null) return false;
                }
                using (var rename = Command("UPDATE character_saves SET name = $new WHERE name = $old AND deleted_utc IS NULL",
                           ("$old", oldName), ("$new", newName)))
                    if (rename.ExecuteNonQuery() > 0) return true;
                if (Relational) return true;
                if (!sameName)
                {
                    using var legacyConflict = Command("SELECT 1 FROM characters WHERE name = $new LIMIT 1", ("$new", newName));
                    if (legacyConflict.ExecuteScalar() is not null) return false;
                }
                using var legacy = Command("UPDATE characters SET name = $new WHERE name = $old",
                    ("$old", oldName), ("$new", newName));
                legacy.ExecuteNonQuery();
                return true;
            });
        }
        catch (SqliteException ex)
        {
            Console.WriteLine($"[saves] renaming character save {oldName} -> {newName} failed: {ServerLog.Describe(ex)}");
            return false;
        }
    }

    /// <summary>Sets a deleted character's save aside (character_saves.deleted_utc), so a new character of that name starts
    /// over and the old one can still be put back by hand. Before the saves were moved into the save tables, the JSON save
    /// goes to deleted_characters instead. False when it had no save.</summary>
    public bool SetAside(string character) => Atomically(() =>
    {
        using (var mark = Command("UPDATE character_saves SET deleted_utc = $at WHERE name = $name AND deleted_utc IS NULL",
                   ("$name", character), ("$at", DateTime.UtcNow.ToString("O"))))
            if (mark.ExecuteNonQuery() > 0) return true;
        if (Relational) return false;
        using var copy = Command("INSERT INTO deleted_characters (name, deleted_utc, save) SELECT name, $at, save FROM characters WHERE name = $name",
            ("$name", character), ("$at", DateTime.UtcNow.ToString("O")));
        if (copy.ExecuteNonQuery() == 0) return false;
        using var delete = Command("DELETE FROM characters WHERE name = $name", ("$name", character));
        delete.ExecuteNonQuery();
        return true;
    });

    public string? GetMeta(string key)
    {
        lock (_gate)
        {
            using var c = Command("SELECT value FROM meta WHERE key = $key", ("$key", key));
            return c.ExecuteScalar() as string;
        }
    }

    public void SetMeta(string key, string value) => Atomically(() =>
    {
        using var c = Command("INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$key", key), ("$value", value));
        c.ExecuteNonQuery();
    });

    // Table and column names come from the enum only, never from callers' text.
    static string Name(Table t) => t switch { Table.Characters => "characters", Table.Stashes => "stashes", _ => throw new ArgumentOutOfRangeException(nameof(t)) };
    static string KeyColumn(Table t) => t == Table.Characters ? "name" : "account";

    /// <summary>A text column of a character's save (a column of character_saves, or a JSON property before the move into
    /// the save tables), or null: Auth's reads of what the Gateway saved.</summary>
    public string? CharacterText(string character, string column, string property) => Read(() =>
    {
        if (column is not ("selected_hideout")) throw new ArgumentException($"no text column {column}", nameof(column));
        using (var c = Command($"SELECT {column}, 1 FROM character_saves WHERE name = $name AND deleted_utc IS NULL", ("$name", character)))
        using (var r = c.ExecuteReader())
            if (r.Read()) return r.IsDBNull(0) ? null : r.GetString(0);
        if (Relational || Get(Table.Characters, character) is not { } json) return null;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(property, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString() : null;
    });

    /// <summary>The id of a character's main ascendancy (Ascendancy.dat Id), or null when it has none.</summary>
    public string? Ascendancy(string character) => Read(() =>
    {
        using (var c = Command("SELECT a.ascendancy, 1 FROM character_saves s LEFT JOIN character_ascendancies a ON a.save = s.id " +
                               "WHERE s.name = $name AND s.deleted_utc IS NULL", ("$name", character)))
        using (var r = c.ExecuteReader())
            if (r.Read()) return r.IsDBNull(0) ? null : r.GetString(0);
        if (Relational || Get(Table.Characters, character) is not { } json) return null;
        using var save = System.Text.Json.JsonDocument.Parse(json);
        return save.RootElement.TryGetProperty("MainAscendancy", out var progress) && progress.ValueKind == System.Text.Json.JsonValueKind.Object
            && progress.TryGetProperty("Selection", out var selection) && selection.ValueKind == System.Text.Json.JsonValueKind.Object
            && selection.TryGetProperty("Id", out var id) ? id.GetString() : null;
    });

    /// <summary>Runs a read under the connection's lock (inside a transaction, it sees that transaction's writes).</summary>
    public T Read<T>(Func<T> read)
    {
        lock (_gate) return read();
    }

    /// <summary>Runs a read under the connection lock and retains one prepared statement batch for repeated queries.</summary>
    public T ReadPrepared<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        lock (_gate)
        {
            EnsureTransaction();
            var command = _preparedRead ?? _db.CreateCommand();
            _preparedRead = null; // A nested read needs its own command while this reader is open.
            try
            {
                command.Transaction = _tx;
                bool prepare = command.CommandText != sql;
                if (prepare) command.CommandText = sql;
                foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
                if (prepare) command.Prepare();

                T result;
                using (var reader = command.ExecuteReader()) result = read(reader);
                command.Parameters.Clear();
                command.Transaction = null;
                _preparedRead?.Dispose();
                _preparedRead = command;
                return result;
            }
            catch
            {
                command.Dispose();
                throw;
            }
        }
    }

    internal readonly record struct ConfiguredParameter(
        SqliteParameter Parameter,
        string Name,
        bool HasExplicitType,
        SqliteType Type,
        bool HasExplicitSize,
        int Size,
        ParameterDirection Direction,
        bool IsNullable,
        bool InitialDbNull,
        DbType DbType);

    internal sealed class PreparedCheckoutState(string sql, MethodInfo? configurator, bool poolable, SqliteCommand command, ConfiguredParameter[] configured)
    {
        public readonly string Sql = sql;
        public readonly MethodInfo? Configurator = configurator;
        public readonly bool Poolable = poolable;
        public readonly SqliteCommand Command = command;
        public readonly ConfiguredParameter[] Configured = configured;
        public volatile bool Returned;
        public volatile bool Discarded;
    }

    /// <summary>A checked-out prepared command that returns to its connection's cache on dispose.</summary>
    public readonly struct PreparedCommandHandle : IDisposable
    {
        readonly SaveDatabase? _owner;
        readonly PreparedCheckoutState? _state;

        internal PreparedCommandHandle(SaveDatabase owner, PreparedCheckoutState state)
        {
            _owner = owner;
            _state = state;
        }

        public SqliteCommand Command =>
            _state is { Returned: false } state ? state.Command : throw new ObjectDisposedException(nameof(PreparedCommandHandle));

        /// <summary>Marks the checked-out command to be disposed instead of returned to the cache.</summary>
        public void Discard()
        {
            if (_state is { } state) state.Discarded = true;
        }

        public void Dispose()
        {
            if (_owner is null || _state is null || _state.Returned) return;
            _owner.ReturnPrepared(_state);
        }
    }

    static bool IsDefaultLoadContextType(Type? type)
    {
        if (type is null) return true;
        if (AssemblyLoadContext.GetLoadContext(type.Assembly) != AssemblyLoadContext.Default) return false;
        if (type.HasElementType && !IsDefaultLoadContextType(type.GetElementType())) return false;
        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
                if (!IsDefaultLoadContextType(arg)) return false;
        }
        return true;
    }

    static bool IsDefaultLoadContextMethod(MethodInfo method)
    {
        if (method is System.Reflection.Emit.DynamicMethod) return false;
        if (AssemblyLoadContext.GetLoadContext(method.Module.Assembly) != AssemblyLoadContext.Default) return false;
        if (!IsDefaultLoadContextType(method.DeclaringType)) return false;
        if (method.IsGenericMethod)
        {
            foreach (var arg in method.GetGenericArguments())
                if (!IsDefaultLoadContextType(arg)) return false;
        }
        return true;
    }

    static bool IsStatelessConfigurator(Action<SqliteCommand>? configureParameters)
    {
        if (configureParameters is null) return true;
        if (!configureParameters.HasSingleTarget) return false;
        if (!IsDefaultLoadContextMethod(configureParameters.Method)) return false;
        if (configureParameters.Target is null) return true;
        var type = configureParameters.Target.GetType();
        if (!IsDefaultLoadContextType(type)) return false;
        return ReferenceEquals(
            StatelessConfiguratorTargets.GetValue(type, static t => IsStatelessClosureType(t) ? BoxedTrue : BoxedFalse),
            BoxedTrue);
    }

    static bool IsStatelessClosureType(Type t) =>
        t.IsSealed
        && t.BaseType == typeof(object)
        && Attribute.IsDefined(t, typeof(CompilerGeneratedAttribute), inherit: false)
        && t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length == 0;

    static void ProbeParameter(
        SqliteParameter parameter,
        out bool hasExplicitSize,
        out int explicitSize,
        out bool hasExplicitType,
        out SqliteType explicitType)
    {
        parameter.Value = ProbeSize1;
        int s1 = parameter.Size;
        SqliteType tStr = parameter.SqliteType;
        parameter.Value = ProbeSize2;
        int s2 = parameter.Size;
        parameter.Value = BoxedZero;
        SqliteType tInt = parameter.SqliteType;
        hasExplicitSize = s1 == s2;
        explicitSize = hasExplicitSize ? s1 : 0;
        hasExplicitType = tStr == tInt;
        explicitType = hasExplicitType ? tStr : default;
    }

    /// <summary>Checks out a prepared <see cref="SqliteCommand"/> for <paramref name="sql"/>, preparing it once per
    /// connection and caching it on dispose. Must be called under <see cref="Read{T}"/> or <see cref="Atomically{T}"/>.</summary>
    public PreparedCommandHandle PreparedCommand(string sql, Action<SqliteCommand>? configureParameters = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureTransaction();
            bool poolable = IsStatelessConfigurator(configureParameters);
            var configurator = poolable ? configureParameters?.Method : null;
            var key = (sql, configurator);
            SqliteCommand command;
            ConfiguredParameter[] configured;
            if (poolable && _preparedCommands.Remove(key, out var cached))
            {
                command = cached.Command;
                configured = cached.Configured;
            }
            else
            {
                command = _db.CreateCommand();
                configured = [];
                try
                {
                    command.CommandText = sql;
                    command.Transaction = _tx;
                    configureParameters?.Invoke(command);
                    if (poolable)
                    {
                        if (!ReferenceEquals(command.Connection, _db)
                            || !string.Equals(command.CommandText, sql, StringComparison.Ordinal)
                            || command.CommandType != CommandType.Text
                            || command.CommandTimeout != _db.DefaultTimeout)
                        {
                            poolable = false;
                        }
                        else
                        {
                            try { command.Connection = _db; }
                            catch (InvalidOperationException) { poolable = false; }
                        }
                    }
                    if (poolable)
                    {
                        var parameters = command.Parameters;
                        int count = parameters.Count;
                        if (count > 0)
                        {
                            var snapshot = new ConfiguredParameter[count];
                            for (int i = 0; i < count; i++)
                            {
                                var p = parameters[i];
                                if (p.Value is not null and not DBNull)
                                {
                                    poolable = false;
                                    break;
                                }
                                bool initialDbNull = p.Value is DBNull;
                                ProbeParameter(p, out bool hasSize, out int size, out bool hasType, out SqliteType type);
                                p.Value = initialDbNull ? DBNull.Value : null;
                                snapshot[i] = new ConfiguredParameter(
                                    p, p.ParameterName, hasType, type, hasSize, size, p.Direction, p.IsNullable, initialDbNull, p.DbType);
                            }
                            if (poolable) configured = snapshot;
                        }
                    }
                    command.Prepare();
                }
                catch
                {
                    command.Dispose();
                    throw;
                }
            }
            command.Transaction = _tx;
            var state = new PreparedCheckoutState(sql, configurator, poolable, command, configured);
            _checkedOutPrepared[command] = state;
            return new(this, state);
        }
    }

    void ReturnPrepared(PreparedCheckoutState state)
    {
        lock (_gate)
        {
            if (state.Returned || !_checkedOutPrepared.TryGetValue(state.Command, out var active) || !ReferenceEquals(active, state))
                return;
            state.Returned = true;
            _checkedOutPrepared.Remove(state.Command);
            var command = state.Command;
            command.Transaction = null;
            var parameters = command.Parameters;
            var configured = state.Configured;
            bool broken = !state.Poolable
                || state.Discarded
                || _disposed
                || !ReferenceEquals(command.Connection, _db)
                || command.CommandType != CommandType.Text
                || !string.Equals(command.CommandText, state.Sql, StringComparison.Ordinal)
                || parameters.Count < configured.Length;
            if (!broken)
            {
                try { command.Connection = _db; }
                catch (InvalidOperationException) { broken = true; }
            }
            if (!broken)
            {
                for (int i = 0; i < configured.Length; i++)
                {
                    var actual = parameters[i];
                    var expected = configured[i];
                    if (!ReferenceEquals(actual, expected.Parameter))
                    {
                        broken = true;
                        break;
                    }
                    ProbeParameter(actual, out bool hasSize, out int size, out bool hasType, out SqliteType type);
                    actual.Value = expected.InitialDbNull ? DBNull.Value : null;
                    if (hasSize != expected.HasExplicitSize
                        || (hasSize && size != expected.Size)
                        || hasType != expected.HasExplicitType
                        || (hasType && type != expected.Type)
                        || !string.Equals(actual.ParameterName, expected.Name, StringComparison.Ordinal)
                        || actual.Direction != expected.Direction
                        || actual.IsNullable != expected.IsNullable
                        || actual.DbType != expected.DbType)
                    {
                        broken = true;
                        break;
                    }
                }
            }
            if (!broken)
            {
                if (command.CommandTimeout != _db.DefaultTimeout)
                    command.CommandTimeout = _db.DefaultTimeout;
                while (parameters.Count > configured.Length)
                    parameters.RemoveAt(parameters.Count - 1);
            }
            if (broken || _preparedCommands.Count >= 64
                || !_preparedCommands.TryAdd((state.Sql, state.Configurator), (command, configured)))
                command.Dispose();
        }
    }

    /// <summary>A command on the connection, in the current transaction. Use it under <see cref="Read{T}"/> or
    /// <see cref="Atomically{T}"/>, which hold the connection's lock.</summary>
    public SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        EnsureTransaction();
        var c = _db.CreateCommand();
        c.CommandText = sql;
        c.Transaction = _tx;
        foreach (var (name, value) in parameters) c.Parameters.AddWithValue(name, value);
        return c;
    }

    // A pinned session can complete an entire logical transaction in memory.
    // Sample the change counter only when the first SQLite command actually needs a transaction.
    void EnsureTransaction()
    {
        if (!_inAtomic || _tx is not null) return;
        _tx = _db.BeginTransaction();
        if (BeforeCommit is not null && _db.Handle is { } handle)
            _txStartChanges = SQLitePCL.raw.sqlite3_total_changes(handle);
    }

    void Execute(string sql) { using var c = Command(sql); c.ExecuteNonQuery(); }

    object? Scalar(string sql) { using var c = Command(sql); return c.ExecuteScalar(); }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var entry in _preparedCommands.Values) entry.Command.Dispose();
            _preparedCommands.Clear();
            foreach (var state in _checkedOutPrepared.Values)
            {
                state.Returned = true;
                state.Command.Dispose();
            }
            _checkedOutPrepared.Clear();
            _dataVersion?.Dispose();
            _preparedRead?.Dispose();
            _db.Dispose();
        }
    }
}

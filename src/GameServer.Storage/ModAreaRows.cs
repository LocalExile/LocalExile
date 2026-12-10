using System.Text.Json;
using GameServer.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace GameServer.Storage;

/// <summary>
/// Puts the mods' areas (<see cref="ModArea"/>) in client.db after its updates (<see cref="SqlUpdater"/>): each one's
/// WorldAreas row, a copy of its <see cref="ModArea.CopyOf"/> row with its Id, Name, HASH16 and overrides, after the game's
/// rows, and the copy's rows of the generated atlas tables (area_transition_areas, area_transition_connections,
/// area_topologies, area_topology_transitions) so /goto and the area's exits find it. The rows are the mods' that are on
/// now: what was applied is recorded in <c>mod_areas</c> (no <c>_row</c>: not a client table), and when the list changes
/// the rows of the last one are taken out and the new ones put in, in one transaction under the write lock.
/// </summary>
public static class ModAreaRows
{
    /// <summary>Brings client.db at <paramref name="path"/> up to date (<see cref="SqlUpdater"/>, "client"), then its mod
    /// areas to <paramref name="areas"/>. While files are still to run the mods' rows are taken out first: a file's rows
    /// name their <c>_row</c> (the client's row index), and the copies are then made from the updated rows.</summary>
    public static int Update(string path, IReadOnlyList<ModArea> areas, Action<string>? log = null, string? root = null)
    {
        using var db = SqlUpdater.Open(path);
        // The other server (Auth, Gateway) may be running the client's large files: wait for its write lock as the updater does.
        SqlUpdater.Execute(db, "PRAGMA busy_timeout=600000");
        try
        {
            // Checked again under the write lock: the other server may have run the files and put the rows back meanwhile.
            if (SqlUpdater.Pending(db, "client", root))
                Apply(db, [], log, tx => SqlUpdater.Pending(db, "client", root, tx), "taken out while the client updates run");
            SqlUpdater.Update(db, "client", root, log);
            SqlUpdater.Execute(db, "PRAGMA busy_timeout=600000");
            return Apply(db, areas, log);
        }
        finally
        {
            SqlUpdater.Execute(db, "PRAGMA busy_timeout=10000");
        }
    }

    /// <summary>The <c>_row</c> of each mod area in client.db: the row index the client and the level generator's
    /// WorldAreas must give it too.</summary>
    public static Dictionary<string, long> RowsOf(string path)
    {
        using var db = SqlUpdater.Open(path);
        using var c = db.CreateCommand();
        c.CommandText = "SELECT m.id, w._row FROM mod_areas m JOIN WorldAreas w ON w.Id = m.id";
        using var r = c.ExecuteReader();
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        while (r.Read()) rows[r.GetString(0)] = r.GetInt64(1);
        return rows;
    }

    /// <summary>Brings client.db's mod areas to <paramref name="areas"/>; how many rows were put in (0 when nothing changed).</summary>
    public static int Apply(string path, IReadOnlyList<ModArea> areas, Action<string>? log = null)
    {
        using var db = SqlUpdater.Open(path);
        return Apply(db, areas, log);
    }

    /// <param name="when">Checked under the write lock: false leaves the rows as they are.</param>
    /// <param name="why">Logged instead of the list of areas.</param>
    public static int Apply(SqliteConnection db, IReadOnlyList<ModArea> areas, Action<string>? log = null,
        Func<SqliteTransaction, bool>? when = null, string? why = null)
    {
        log ??= Console.WriteLine;
        SqlUpdater.Execute(db, "CREATE TABLE IF NOT EXISTS mod_areas (id TEXT PRIMARY KEY, position INTEGER NOT NULL, definition TEXT NOT NULL) STRICT");
        string[] wanted = [.. areas.Select(a => a.Definition)];
        if (Applied(db, null).SequenceEqual(wanted)) return 0;
        using var tx = db.BeginTransaction(deferred: false);
        // Checked again under the write lock: another server may have applied them meanwhile.
        if (Applied(db, tx).SequenceEqual(wanted) || when?.Invoke(tx) == false) return 0;
        var tables = Tables(db, tx);
        foreach (string id in Ids(db, tx)) Remove(db, tx, tables, id);
        Run(db, tx, "DELETE FROM mod_areas");
        int put = 0, position = 0;
        foreach (var area in areas)
        {
            put += Add(db, tx, tables, area);
            Run(db, tx, "INSERT INTO mod_areas (id, position, definition) VALUES ($id, $p, $d)", ("$id", area.Id), ("$p", position++), ("$d", area.Definition));
        }
        tx.Commit();
        log($"[sql] client: mod areas {why ?? (areas.Count == 0 ? "none" : string.Join(", ", areas.Select(a => $"{a.Id} ({a.Mod})")))}");
        return put;
    }

    static List<string> Applied(SqliteConnection db, SqliteTransaction? tx)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT definition FROM mod_areas ORDER BY position";
        using var r = c.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    static List<string> Ids(SqliteConnection db, SqliteTransaction tx)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT id FROM mod_areas";
        using var r = c.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    static HashSet<string> Tables(SqliteConnection db, SqliteTransaction tx)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        using var r = c.ExecuteReader();
        var set = new HashSet<string>(StringComparer.Ordinal);
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    const string Atlas = "(SELECT _row FROM area_transition_areas WHERE id = $id)";

    static void Remove(SqliteConnection db, SqliteTransaction tx, HashSet<string> tables, string id)
    {
        var p = ("$id", (object)id);
        if (tables.Contains("area_transition_areas"))
        {
            if (tables.Contains("area_topology_transitions"))
                Run(db, tx, $"DELETE FROM area_topology_transitions WHERE topology IN (SELECT _row FROM area_topologies WHERE area = {Atlas})", p);
            if (tables.Contains("area_topologies")) Run(db, tx, $"DELETE FROM area_topologies WHERE area = {Atlas}", p);
            if (tables.Contains("area_transition_connections")) Run(db, tx, $"DELETE FROM area_transition_connections WHERE area = {Atlas}", p);
            Run(db, tx, "DELETE FROM area_transition_areas WHERE id = $id", p);
        }
        Run(db, tx, "DELETE FROM WorldAreas WHERE Id = $id", p);
    }

    static int Add(SqliteConnection db, SqliteTransaction tx, HashSet<string> tables, ModArea area)
    {
        if (Scalar(db, tx, "SELECT count(*) FROM WorldAreas WHERE Id = $id", ("$id", area.Id)) is not 0L)
            throw Bad(area, "WorldAreas already has a row with this id");
        if (Scalar(db, tx, "SELECT _row FROM WorldAreas WHERE Id = $src", ("$src", area.CopyOf)) is not long source)
            throw Bad(area, $"copyOf {area.CopyOf} is not a WorldAreas row");
        if (Scalar(db, tx, "SELECT count(*) FROM WorldAreas WHERE HASH16 = $h", ("$h", (long)area.Hash16)) is not 0L)
            throw Bad(area, $"HASH16 {area.Hash16} is another area's");
        var columns = Columns(db, tx, "WorldAreas");
        var set = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["_row"] = "(SELECT MAX(_row) + 1 FROM WorldAreas)", ["Id"] = "$id", ["Name"] = "$name", ["HASH16"] = "$h",
        };
        var parameters = new List<(string, object)> { ("$id", area.Id), ("$name", area.Name), ("$h", (long)area.Hash16), ("$src", source) };
        int k = 0;
        foreach (var (name, value) in area.Overrides)
        {
            string column = columns.FirstOrDefault(c => c.Equals(name, StringComparison.Ordinal)) ?? throw Bad(area, $"override {name} is not a WorldAreas column");
            set[column] = $"$o{k}";
            parameters.Add(($"$o{k++}", value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!,
                JsonValueKind.True => 1L,
                JsonValueKind.False => 0L,
                _ => value.TryGetInt64(out long l) ? l : value.GetDouble(),
            }));
        }
        int put = Copy(db, tx, "WorldAreas", columns, set, "_row = $src", [.. parameters]);
        if (!tables.Contains("area_transition_areas")) return put;
        if (Scalar(db, tx, "SELECT _row FROM area_transition_areas WHERE id = $src", ("$src", area.CopyOf)) is not long atlas) return put;
        var p = new (string, object)[] { ("$id", area.Id), ("$name", area.Name), ("$h", (long)area.Hash16), ("$a", atlas) };
        put += Copy(db, tx, "area_transition_areas", null, new() { ["_row"] = "(SELECT MAX(_row) + 1 FROM area_transition_areas)", ["id"] = "$id", ["name"] = "$name", ["hash16"] = "$h" }, "_row = $a", p);
        if (tables.Contains("area_transition_connections"))
            put += Copy(db, tx, "area_transition_connections", null,
                new() { ["_row"] = "_row - (SELECT MIN(_row) FROM area_transition_connections WHERE area = $a) + (SELECT MAX(_row) + 1 FROM area_transition_connections)", ["area"] = Atlas },
                "area = $a", p);
        if (!tables.Contains("area_topologies")) return put;
        foreach (long topology in Rows(db, tx, "SELECT _row FROM area_topologies WHERE area = $a ORDER BY _row", ("$a", atlas)))
        {
            var t = new (string, object)[] { ("$id", area.Id), ("$t", topology) };
            put += Copy(db, tx, "area_topologies", null, new() { ["_row"] = "(SELECT MAX(_row) + 1 FROM area_topologies)", ["area"] = Atlas }, "_row = $t", t);
            if (tables.Contains("area_topology_transitions"))
                put += Copy(db, tx, "area_topology_transitions", null,
                    new() { ["_row"] = "_row - (SELECT MIN(_row) FROM area_topology_transitions WHERE topology = $t) + (SELECT MAX(_row) + 1 FROM area_topology_transitions)", ["topology"] = "(SELECT MAX(_row) FROM area_topologies)" },
                    "topology = $t", t);
        }
        return put;
    }

    // INSERT ... SELECT of the rows the condition picks, each column copied unless set.
    static int Copy(SqliteConnection db, SqliteTransaction tx, string table, List<string>? columns, Dictionary<string, string> set, string where, params (string Name, object Value)[] parameters)
    {
        columns ??= Columns(db, tx, table);
        string list = string.Join(", ", columns.Select(Quote));
        string picks = string.Join(", ", columns.Select(c => set.GetValueOrDefault(c) ?? Quote(c)));
        return Run(db, tx, $"INSERT INTO {Quote(table)} ({list}) SELECT {picks} FROM {Quote(table)} WHERE {where}", parameters);
    }

    static List<string> Columns(SqliteConnection db, SqliteTransaction tx, string table) =>
        [.. Rows<string>(db, tx, $"SELECT name FROM pragma_table_info('{table}')")];

    static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    static IEnumerable<long> Rows(SqliteConnection db, SqliteTransaction tx, string sql, params (string, object)[] parameters) => Rows<long>(db, tx, sql, parameters);

    static List<T> Rows<T>(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var c = Command(db, tx, sql, parameters);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(r.GetFieldValue<T>(0));
        return list;
    }

    static object? Scalar(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var c = Command(db, tx, sql, parameters);
        return c.ExecuteScalar();
    }

    static int Run(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var c = Command(db, tx, sql, parameters);
        return c.ExecuteNonQuery();
    }

    static SqliteCommand Command(SqliteConnection db, SqliteTransaction tx, string sql, (string Name, object Value)[] parameters)
    {
        var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        // SQLite rejects a parameter the text does not use; only the ones it names are bound.
        foreach (var (name, value) in parameters)
            if (sql.Contains(name, StringComparison.Ordinal)) c.Parameters.AddWithValue(name, value);
        return c;
    }

    static InvalidDataException Bad(ModArea area, string why) => new($"{area.Mod}: area {area.Id}: {why}");
}

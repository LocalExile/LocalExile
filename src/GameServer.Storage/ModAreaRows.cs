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
                ApplyCore(db, [], log, tx => SqlUpdater.Pending(db, "client", root, tx), "taken out while the client updates run", root);
            SqlUpdater.Update(db, "client", root, log);
            SqlUpdater.Execute(db, "PRAGMA busy_timeout=600000");
            return ApplyCore(db, areas, log, null, null, root);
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
        Func<SqliteTransaction, bool>? when = null, string? why = null) =>
        ApplyCore(db, areas, log, when, why, null);

    static readonly HashSet<string> ReservedOverrides = new(StringComparer.OrdinalIgnoreCase) { "_row", "Id", "Name", "HASH16" };

    static int ApplyCore(SqliteConnection db, IReadOnlyList<ModArea> areas, Action<string>? log,
        Func<SqliteTransaction, bool>? when, string? why, string? root)
    {
        log ??= Console.WriteLine;
        SqlUpdater.Execute(db, "CREATE TABLE IF NOT EXISTS mod_areas (id TEXT PRIMARY KEY, position INTEGER NOT NULL, definition TEXT NOT NULL) STRICT");
        string[] wanted = [.. areas.Select(a => a.Definition)];
        if (Applied(db, null).SequenceEqual(wanted)) return 0;
        var schema = areas.Count > 0 ? LoadWorldAreasSchema(root) : null;
        using var tx = db.BeginTransaction(deferred: false);
        // Checked again under the write lock: another server may have applied them meanwhile.
        if (Applied(db, tx).SequenceEqual(wanted) || when?.Invoke(tx) == false) return 0;
        var tables = Tables(db, tx);
        foreach (string id in Ids(db, tx)) Remove(db, tx, tables, id);
        Run(db, tx, "DELETE FROM mod_areas");
        var addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int put = 0, position = 0;
        foreach (var area in areas)
        {
            put += Add(db, tx, tables, area, addedIds, schema);
            addedIds.Add(area.Id);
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

    static int Add(SqliteConnection db, SqliteTransaction tx, HashSet<string> tables, ModArea area,
        HashSet<string> addedIds, Dictionary<string, (string Type, bool IsScalar)>? schema)
    {
        if (addedIds.Contains(area.Id) || Scalar(db, tx, "SELECT count(*) FROM WorldAreas WHERE Id = $id COLLATE NOCASE", ("$id", area.Id)) is not 0L)
            throw Bad(area, "WorldAreas already has a row with this id");
        if (addedIds.Contains(area.CopyOf))
            throw Bad(area, $"copyOf {area.CopyOf} is not a stock WorldAreas row");
        if (Scalar(db, tx, "SELECT _row FROM WorldAreas WHERE Id = $src COLLATE NOCASE", ("$src", area.CopyOf)) is not long source)
            throw Bad(area, $"copyOf {area.CopyOf} is not a stock WorldAreas row");
        if (Scalar(db, tx, "SELECT count(*) FROM WorldAreas WHERE HASH16 = $h", ("$h", (long)area.Hash16)) is not 0L)
            throw Bad(area, $"HASH16 {area.Hash16} is another area's");
        var columnDefs = ColumnDefs(db, tx, "WorldAreas");
        var columns = columnDefs.Select(c => c.Name).ToList();
        var columnTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (colName, colType) in columnDefs) columnTypes[colName] = colType;
        var set = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["_row"] = "(SELECT MAX(_row) + 1 FROM WorldAreas)", ["Id"] = "$id", ["Name"] = "$name", ["HASH16"] = "$h",
        };
        var parameters = new List<(string, object)> { ("$id", area.Id), ("$name", area.Name), ("$h", (long)area.Hash16), ("$src", source) };
        long? isTownOverride = null;
        int k = 0;
        foreach (var (name, value) in area.Overrides)
        {
            if (ReservedOverrides.Contains(name))
                throw Bad(area, $"override {name} may not set {name}");
            if (name.StartsWith("__col", StringComparison.Ordinal))
                throw Bad(area, $"override {name} is not a WorldAreas column of one value");
            if (!columnTypes.TryGetValue(name, out string? sqlType))
                throw Bad(area, $"override {name} is not a WorldAreas column");
            object bound = BindOverride(area, name, value, sqlType, schema);
            if (name == "IsTown") isTownOverride = (long)bound;
            set[name] = $"$o{k}";
            parameters.Add(($"$o{k++}", bound));
        }
        int put = Copy(db, tx, "WorldAreas", columns, set, "_row = $src", [.. parameters]);
        if (!tables.Contains("area_transition_areas")) return put;
        if (Scalar(db, tx, "SELECT _row FROM area_transition_areas WHERE id = $src COLLATE NOCASE", ("$src", area.CopyOf)) is not long atlas) return put;
        var areaSet = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["_row"] = "(SELECT MAX(_row) + 1 FROM area_transition_areas)", ["id"] = "$id", ["name"] = "$name", ["hash16"] = "$h",
        };
        var areaParams = new List<(string, object)> { ("$id", area.Id), ("$name", area.Name), ("$h", (long)area.Hash16), ("$a", atlas) };
        if (isTownOverride is { } isTown)
        {
            areaSet["isTown"] = "$isTown";
            areaParams.Add(("$isTown", isTown));
        }
        var p = areaParams.ToArray();
        put += Copy(db, tx, "area_transition_areas", null, areaSet, "_row = $a", p);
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

    static object BindOverride(ModArea area, string name, JsonElement value, string sqlType,
        Dictionary<string, (string Type, bool IsScalar)>? schema)
    {
        // Reject array/JSON columns and validate scalar value kinds consistently with DatAppend.Override so Auth and
        // Gateway reject bad overrides before writing into non-STRICT client.db.
        string normalizedSql = sqlType.Trim().ToUpperInvariant();
        if (normalizedSql is not ("BOOLEAN" or "TEXT" or "INTEGER" or "REAL"))
            throw Bad(area, $"override {name} is not a WorldAreas column of one value");

        if (schema is not null && schema.TryGetValue(name, out var sc))
        {
            if (!sc.IsScalar)
                throw Bad(area, $"override {name} is not a WorldAreas column of one value");
            bool number = value.ValueKind == JsonValueKind.Number;
            return sc.Type switch
            {
                "bool" when normalizedSql == "BOOLEAN" && value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.ValueKind == JsonValueKind.True ? 1L : 0L,
                "i16" when normalizedSql == "INTEGER" && number && value.TryGetInt16(out short x) => (long)x,
                "u16" when normalizedSql == "INTEGER" && number && value.TryGetUInt16(out ushort x) => (long)x,
                "i32" when normalizedSql == "INTEGER" && number && value.TryGetInt32(out int x) => (long)x,
                "u32" when normalizedSql == "INTEGER" && number && value.TryGetUInt32(out uint x) => (long)x,
                "f32" when normalizedSql == "REAL" && number && value.TryGetSingle(out float x) && float.IsFinite(x) => (double)x,
                "string" when normalizedSql == "TEXT" && value.ValueKind == JsonValueKind.String => value.GetString()!,
                _ => throw Bad(area, $"override {name} is not a {sc.Type}"),
            };
        }

        return normalizedSql switch
        {
            "BOOLEAN" when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.ValueKind == JsonValueKind.True ? 1L : 0L,
            "TEXT" when value.ValueKind == JsonValueKind.String => value.GetString()!,
            "INTEGER" when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long l) => l,
            "REAL" when value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float f) && float.IsFinite(f) => (double)f,
            _ => throw Bad(area, $"override {name} is not a {normalizedSql.ToLowerInvariant()}"),
        };
    }

    static Dictionary<string, (string Type, bool IsScalar)>? LoadWorldAreasSchema(string? root)
    {
        string path = root is null
            ? Path.Combine("data", "schema", "schema.min.json")
            : Path.Combine(root, "data", "schema", "schema.min.json");
        if (!File.Exists(path)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var table in tables.EnumerateArray())
        {
            if (!table.TryGetProperty("name", out var n) || n.GetString() != "WorldAreas") continue;
            if (!table.TryGetProperty("columns", out var cols) || cols.ValueKind != JsonValueKind.Array) return null;
            var map = new Dictionary<string, (string Type, bool IsScalar)>(StringComparer.Ordinal);
            foreach (var col in cols.EnumerateArray())
            {
                if (!col.TryGetProperty("name", out var cn) || cn.ValueKind != JsonValueKind.String) continue;
                string? colName = cn.GetString();
                if (string.IsNullOrEmpty(colName)) continue;
                string type = col.TryGetProperty("type", out var ct) && ct.ValueKind == JsonValueKind.String
                    ? ct.GetString() ?? "" : "";
                bool isArray = col.TryGetProperty("array", out var ca) && ca.ValueKind == JsonValueKind.True;
                bool isInterval = col.TryGetProperty("interval", out var ci) && ci.ValueKind == JsonValueKind.True;
                bool isScalar = !isArray && !isInterval && type is "bool" or "i16" or "u16" or "i32" or "u32" or "f32" or "string";
                map[colName] = (type, isScalar);
            }
            return map;
        }
        return null;
    }

    static List<(string Name, string Type)> ColumnDefs(SqliteConnection db, SqliteTransaction tx, string table)
    {
        using var c = Command(db, tx, $"SELECT name, type FROM pragma_table_info('{table}')", []);
        using var r = c.ExecuteReader();
        var list = new List<(string, string)>();
        while (r.Read()) list.Add((r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1)));
        return list;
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

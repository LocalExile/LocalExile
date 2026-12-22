using System.Collections;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace GameServer.Core;

/// <summary>
/// One of the client's tables, held in memory (<see cref="ClientTables.Table"/>): its rows in order, so a row's position
/// is its index (<c>_row</c>), the key other tables refer to it by. Immutable, so catalogues share it.
/// The columns keep their declared SQLite types: <c>INTEGER</c>, <c>REAL</c>, <c>TEXT</c>, <c>BOOLEAN</c>, and the list
/// columns (<c>JSON</c>, flat lists of numbers or strings), read with <see cref="ClientRow.Ints"/> and its kin.
/// <para>Stored by column: integers as 32-bit values unless one needs 64, each distinct string once per load, and a list
/// column's items parsed once into one array for the whole column (a row's items are a slice of it), so a list read is a
/// copy, never a JSON parse.</para>
/// </summary>
public sealed class ClientTable : IReadOnlyList<ClientRow>
{
    internal enum Kind { Integer, Real, Text, Boolean, List }

    /// <summary>What a list column's items are: all integers, any number with a fraction (then all as reals), strings,
    /// or none in any row. <see cref="Json"/>: items of more than one kind (or not a flat list), kept as text and parsed
    /// on read, as every list was before.</summary>
    internal enum Items { None, Integers, Reals, Texts, Json }

    internal sealed class Column(string name, Kind kind, int rows)
    {
        readonly int rowCount = rows;
        public readonly string Name = name;
        public readonly Kind Kind = kind;
        public BitArray? Nulls;
        public BitArray? Bools = kind == Kind.Boolean ? new BitArray(rows) : null;
        /// <summary>Integer values; <see cref="Longs"/> instead when one needs 64 bits.</summary>
        public int[]? Ints = kind == Kind.Integer ? new int[rows] : null;
        public long[]? Longs;
        public readonly double[]? Reals = kind == Kind.Real ? new double[rows] : null;
        /// <summary>Text values; a <see cref="Items.Json"/> list column's raw text.</summary>
        public string?[]? Texts = kind == Kind.Text ? new string?[rows] : null;

        /// <summary>List columns: row i's items are [Starts[i], Starts[i + 1]) of the item array of <see cref="ItemKind"/>.</summary>
        public int[]? Starts;
        public Items ItemKind;
        public int[]? ItemInts;
        public long[]? ItemLongs;
        public double[]? ItemReals;
        public string[]? ItemTexts;

        public bool IsNull(int row) => Nulls is not null && Nulls[row];

        public void SetNull(int row) => (Nulls ??= new BitArray(rowCount))[row] = true;

        public long Integer(int row) => Bools is { } b ? (b[row] ? 1 : 0) : Ints is { } i ? i[row] : Longs![row];

        public void SetBoolean(int row, bool value) => Bools![row] = value;

        public void SetInteger(int row, long value)
        {
            if (Bools is { } b) { b[row] = value != 0; return; }
            if (Ints is { } ints)
            {
                if (value is >= int.MinValue and <= int.MaxValue) { ints[row] = (int)value; return; }
                Longs = new long[ints.Length];
                for (int i = 0; i < row; i++) Longs[i] = ints[i];
                Ints = null;
            }
            Longs![row] = value;
        }
    }

    readonly Column[] columns;
    readonly Dictionary<string, Column> byName;
    readonly ConcurrentDictionary<string, ILookup<long, ClientRow>> indexes = new(StringComparer.Ordinal);

    public string Name { get; }
    public int Count { get; }

    internal ClientTable(string name, int count, Column[] columns)
    {
        Name = name;
        Count = count;
        this.columns = columns;
        byName = new Dictionary<string, Column>(columns.Length, StringComparer.Ordinal);
        foreach (var c in columns) byName.TryAdd(c.Name, c);
    }

    /// <summary>The column names in table order (without <c>_row</c>).</summary>
    public IEnumerable<string> Columns => columns.Select(c => c.Name);

    public bool HasColumn(string column) => byName.ContainsKey(column);

    public ClientRow this[int index] =>
        (uint)index < (uint)Count ? new(this, index) : throw new ArgumentOutOfRangeException(nameof(index), $"{Name} has {Count} rows");

    /// <summary>The row at <paramref name="index"/>, or null past the end.</summary>
    public ClientRow? Row(int index) => (uint)index < (uint)Count ? new ClientRow(this, index) : null;

    public IEnumerator<ClientRow> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return new ClientRow(this, i);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal Column? Find(string column) => byName.GetValueOrDefault(column);

    internal Column Get(string column) =>
        byName.TryGetValue(column, out var c) ? c : throw new KeyNotFoundException($"the client table {Name} has no column {column}");

    /// <summary>The rows by the value of a number column (a generated table's link column: Agents/docs/dev/databases.md,
    /// "Generated tables"; or any key, such as GrantedEffects by <c>ActiveSkill</c>), in table order; rows where it is
    /// null are left out, and a table without the column has none. Built on the first call for the column and kept
    /// with the table, so a lookup by key is a hash probe, never a scan.</summary>
    public ILookup<long, ClientRow> By(string column) => indexes.GetOrAdd(column, static (c, t) =>
    {
        if (t.Find(c) is not { } col) return Array.Empty<ClientRow>().ToLookup(r => 0L);
        if (col.Kind is not (Kind.Integer or Kind.Boolean or Kind.Real))
            throw new InvalidCastException($"{t.Name}.{c} is not a number column");
        return t.Where(r => !r.IsNull(c)).ToLookup(r => r.Long(c));
    }, this);

    /// <summary>The first row whose text column holds <paramref name="value"/>, or null: an Id lookup. Uses an index built
    /// on the first call for the column.</summary>
    public ClientRow? First(string column, string value) =>
        textIndexes.GetOrAdd(column, static (c, t) =>
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            var col = t.Get(c);
            if (col.Kind != Kind.Text) throw new InvalidCastException($"{t.Name}.{c} is not a text column");
            for (int i = 0; i < t.Count; i++)
                if (!col.IsNull(i) && col.Texts![i] is { } s) index.TryAdd(s, i);
            return index;
        }, this).TryGetValue(value, out int row) ? new ClientRow(this, row) : null;

    readonly ConcurrentDictionary<string, Dictionary<string, int>> textIndexes = new(StringComparer.Ordinal);

    internal static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>Reads the table's rows (<c>SELECT * ... ORDER BY _row</c>) on an open connection, straight from SQLite's
    /// statement API (no per-value boxing); strings go through <paramref name="strings"/>, so each distinct one is kept
    /// once.</summary>
    internal static ClientTable Read(SqliteConnection db, string name, StringPool strings, int? knownCount = null)
    {
        int count;
        if (knownCount.HasValue)
        {
            count = knownCount.Value;
        }
        else
        {
            using var c = db.CreateCommand();
            c.CommandText = $"SELECT count(*) FROM {Quote(name)}";
            count = Convert.ToInt32(c.ExecuteScalar());
        }
        int rc = raw.sqlite3_prepare_v2(db.Handle, $"SELECT * FROM {Quote(name)} ORDER BY \"_row\"", out sqlite3_stmt stmt);
        if (rc != raw.SQLITE_OK) throw new SqliteException($"reading {name}: {raw.sqlite3_errmsg(db.Handle).utf8_to_string()}", rc);
        using (stmt)
        {
            var columns = new List<Column>();
            var ordinals = new List<(int Index, bool ArtStat, bool InvalidDeclaration, bool OptionalKey)>();
            var lists = new List<ListBuilder?>();
            int fields = raw.sqlite3_column_count(stmt);
            for (int i = 0; i < fields; i++)
            {
                string column = raw.sqlite3_column_name(stmt, i).utf8_to_string();
                if (column == "_row") continue;
                Kind kind = (raw.sqlite3_column_decltype(stmt, i).utf8_to_string() ?? "").ToUpperInvariant() switch
                {
                    "INTEGER" => Kind.Integer,
                    "REAL" => Kind.Real,
                    "TEXT" => Kind.Text,
                    "BOOLEAN" => Kind.Boolean,
                    _ => Kind.List,
                };
                bool optionalKey = (name, column) is ("GrantedEffects", "__col23")
                    or ("SkillGems", "BaseItemTypesKey")
                    or ("GemEffects", "GrantedEffect" or "GrantedEffect2" or "GrantedEffectHardmode" or "GrantedEffect2Hardmode");
                if (optionalKey && kind != Kind.Integer) continue;
                bool artStat = (name, column) is ("SkillArtVariations", "Stat")
                    or ("MiscAnimatedArtVariations" or "ProjectilesArtVariations", "Variant");
                bool invalidDeclaration = artStat && kind != Kind.Integer;
                if (artStat) kind = Kind.Integer;
                columns.Add(new Column(column, kind, count));
                ordinals.Add((i, artStat, invalidDeclaration, optionalKey));
                bool deferInvalidJson = ValidateArtList(name, column);
                lists.Add(kind == Kind.List ? new ListBuilder(count, deferInvalidJson, column == "Variants", column == "__col7") : null);
            }
            int row = 0;
            while (row < count && (rc = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW)
            {
                for (int k = 0; k < columns.Count; k++)
                {
                    var column = columns[k];
                    var (i, artStat, invalidDeclaration, optionalKey) = ordinals[k];
                    int storage = raw.sqlite3_column_type(stmt, i);
                    if (artStat && storage != raw.SQLITE_NULL && (invalidDeclaration || storage != raw.SQLITE_INTEGER))
                    {
                        // Malformed is not the same as SQL NULL, which means the row applies without a stat filter.
                        column.SetInteger(row, long.MinValue);
                        continue;
                    }
                    // A malformed optional quest notice key must not turn into a different ClientStrings row.
                    if (storage == raw.SQLITE_NULL
                        || (optionalKey && (storage != raw.SQLITE_INTEGER || raw.sqlite3_column_int64(stmt, i) is < 0 or > int.MaxValue))
                        || (name == "QuestStaticRewards" && column.Name == "ClientStringsKey"
                            && (column.Kind != Kind.Integer || storage != raw.SQLITE_INTEGER)))
                    {
                        column.SetNull(row);
                        lists[k]?.Add(row, default, strings, sqlNull: true);
                        continue;
                    }
                    switch (column.Kind)
                    {
                        case Kind.Integer: column.SetInteger(row, raw.sqlite3_column_int64(stmt, i)); break;
                        case Kind.Boolean: column.SetBoolean(row, raw.sqlite3_column_int64(stmt, i) != 0); break;
                        case Kind.Real: column.Reals![row] = raw.sqlite3_column_double(stmt, i); break;
                        case Kind.Text: column.Texts![row] = strings.Get(raw.sqlite3_column_blob(stmt, i)); break;
                        default:
                            var json = raw.sqlite3_column_blob(stmt, i);
                            // Untouched cells must remain valid JSON during a column merge. A broken restriction or variant list
                            // must still fail validation, unlike an unrestricted empty array or SQL NULL.
                            if (json.IsEmpty && ValidateArtList(name, column.Name))
                                json = column.Name is "BaseItemTypes" or "ItemClasses" or "Variants" ? "null"u8 : "[]"u8;
                            lists[k]!.Add(row, json, strings);
                            break;
                    }
                }
                row++;
            }
            if (rc is not (raw.SQLITE_ROW or raw.SQLITE_DONE))
                throw new SqliteException($"reading {name}: {raw.sqlite3_errmsg(db.Handle).utf8_to_string()}", rc);
            for (int k = 0; k < columns.Count; k++) lists[k]?.Finish(columns[k]);
            return new ClientTable(name, row, [.. columns]);
        }
    }

    internal static bool ValidateArtList(string table, string column) => (table, column) is
        ("SkillArtVariations", "Variants" or "GrantedEffect" or "ActiveSkill" or "ProjectileArt" or "AnimatedArt" or "MonsterVarieties")
        or ("SkillGems", "GemVariants") or ("ItemisedVisualEffect", "Stats" or "__col7" or "BaseItemTypes" or "ItemClasses")
        or ("MiscAnimatedArtVariations", "Animation") or ("ProjectilesArtVariations", "Projectiles");

    /// <summary>A list column being read: the items of every row so far, in one array per kind. A column whose items
    /// turn out to be of more than one kind switches to keeping each row's JSON text (the rows already parsed are written
    /// back from their items, which were of one kind) and is parsed on read.</summary>
    sealed class ListBuilder(int rows, bool deferInvalidJson = false, bool artNames = false, bool signed = false)
    {
        readonly int[] starts = new int[rows + 1];
        readonly List<int> ints = [];
        List<long>? longs;
        List<double>? reals;
        readonly List<string> texts = [];
        readonly BitArray present = new(rows);
        string?[]? raws;
        bool numbers, strings;

        int Count => strings ? texts.Count : reals?.Count ?? longs?.Count ?? ints.Count;

        void PromoteIntsToLongs()
        {
            if (longs is not null) return;
            longs = new List<long>(ints.Count + 4);
            for (int i = 0; i < ints.Count; i++) longs.Add(ints[i]);
            ints.Clear();
        }

        void PromoteNumbersToReals()
        {
            if (reals is not null) return;
            if (longs is not null)
            {
                reals = new List<double>(longs.Count + 4);
                for (int i = 0; i < longs.Count; i++) reals.Add(longs[i]);
                longs = null;
            }
            else
            {
                reals = new List<double>(ints.Count + 4);
                for (int i = 0; i < ints.Count; i++) reals.Add(ints[i]);
                ints.Clear();
            }
        }

        void SwitchToRaw(int row, string? rowRaw)
        {
            raws = new string?[starts.Length - 1];
            for (int r = 0; r < row; r++) raws[r] = present[r] ? Write(r) : null;
            raws[row] = rowRaw;
        }

        public void Add(int row, ReadOnlySpan<byte> json, StringPool pool, bool sqlNull = false)
        {
            bool missing = sqlNull || (json.IsEmpty && !deferInvalidJson);
            if (raws is not null) { raws[row] = missing ? null : pool.Get(json); return; }
            int mark = Count;
            bool wasNumbers = numbers, wasStrings = strings;
            if (!missing && !TryParse(json, pool))
            {
                Truncate(mark, wasNumbers, wasStrings);
                SwitchToRaw(row, pool.Get(json));
                return;
            }
            present[row] = !missing;
            starts[row + 1] = Count;
        }

        public void AddFromStock(int row, Column stockCol, int stockRow, StringPool pool)
        {
            if (stockCol.IsNull(stockRow))
            {
                Add(row, default, pool, sqlNull: true);
                return;
            }
            if (stockCol.ItemKind == Items.Json)
            {
                string? raw = stockCol.Texts![stockRow];
                if (raw is null) { Add(row, default, pool, sqlNull: true); return; }
                Add(row, Encoding.UTF8.GetBytes(raw), pool);
                return;
            }
            if (raws is not null)
            {
                raws[row] = SerializeStockSlice(stockCol, stockRow);
                return;
            }
            int from = stockCol.Starts is { } s ? s[stockRow] : 0;
            int to = stockCol.Starts is { } s2 ? s2[stockRow + 1] : 0;
            if (from == to)
            {
                present[row] = true;
                starts[row + 1] = Count;
                return;
            }
            switch (stockCol.ItemKind)
            {
                case Items.Integers:
                    if (strings || (deferInvalidJson && artNames))
                    {
                        SwitchToRaw(row, SerializeStockSlice(stockCol, stockRow));
                        return;
                    }
                    if (deferInvalidJson && !signed)
                    {
                        if (stockCol.ItemInts is { } checkInts)
                        {
                            for (int i = from; i < to; i++)
                                if (checkInts[i] < 0) { SwitchToRaw(row, SerializeStockSlice(stockCol, stockRow)); return; }
                        }
                        else
                        {
                            for (int i = from; i < to; i++)
                                if (stockCol.ItemLongs![i] is < 0 or > int.MaxValue) { SwitchToRaw(row, SerializeStockSlice(stockCol, stockRow)); return; }
                        }
                    }
                    else if (deferInvalidJson && stockCol.ItemLongs is { } checkLongs)
                    {
                        for (int i = from; i < to; i++)
                            if (checkLongs[i] is < int.MinValue or > int.MaxValue) { SwitchToRaw(row, SerializeStockSlice(stockCol, stockRow)); return; }
                    }
                    numbers = true;
                    if (stockCol.ItemInts is { } srcInts)
                    {
                        if (reals is not null) for (int i = from; i < to; i++) reals.Add(srcInts[i]);
                        else if (longs is not null) for (int i = from; i < to; i++) longs.Add(srcInts[i]);
                        else for (int i = from; i < to; i++) ints.Add(srcInts[i]);
                    }
                    else
                    {
                        var srcLongs = stockCol.ItemLongs!;
                        if (reals is not null) for (int i = from; i < to; i++) reals.Add(srcLongs[i]);
                        else
                        {
                            for (int i = from; i < to; i++)
                            {
                                long v = srcLongs[i];
                                if (longs is null && v is >= int.MinValue and <= int.MaxValue) ints.Add((int)v);
                                else { PromoteIntsToLongs(); longs!.Add(v); }
                            }
                        }
                    }
                    present[row] = true;
                    starts[row + 1] = Count;
                    return;

                case Items.Reals:
                    if (strings || deferInvalidJson)
                    {
                        SwitchToRaw(row, SerializeStockSlice(stockCol, stockRow));
                        return;
                    }
                    numbers = true;
                    PromoteNumbersToReals();
                    var srcReals = stockCol.ItemReals!;
                    for (int i = from; i < to; i++) reals!.Add(srcReals[i]);
                    present[row] = true;
                    starts[row + 1] = Count;
                    return;

                case Items.Texts:
                    if (numbers)
                    {
                        SwitchToRaw(row, SerializeStockSlice(stockCol, stockRow));
                        return;
                    }
                    strings = true;
                    var srcTexts = stockCol.ItemTexts!;
                    for (int i = from; i < to; i++) texts.Add(srcTexts[i]);
                    present[row] = true;
                    starts[row + 1] = Count;
                    return;

                default:
                    present[row] = true;
                    starts[row + 1] = Count;
                    return;
            }
        }

        static string SerializeStockSlice(Column stockCol, int stockRow)
        {
            int from = stockCol.Starts is { } s ? s[stockRow] : 0;
            int to = stockCol.Starts is { } s2 ? s2[stockRow + 1] : 0;
            int len = to - from;
            if (len <= 0) return "[]";
            return stockCol.ItemKind switch
            {
                Items.Texts => JsonSerializer.Serialize(stockCol.ItemTexts.AsSpan(from, len).ToArray()),
                Items.Reals => JsonSerializer.Serialize(stockCol.ItemReals.AsSpan(from, len).ToArray()),
                Items.Integers => stockCol.ItemInts is { } ii
                    ? JsonSerializer.Serialize(ii.AsSpan(from, len).ToArray())
                    : JsonSerializer.Serialize(stockCol.ItemLongs.AsSpan(from, len).ToArray()),
                _ => "[]",
            };
        }

        // Keep invalid optional art cells for the catalog field reader to diagnose.
        bool TryParse(ReadOnlySpan<byte> json, StringPool pool)
        {
            try { return Parse(json, pool); }
            catch (Exception ex) when (deferInvalidJson && ex is (JsonException or InvalidOperationException))
            {
                return false;
            }
        }

        bool Parse(ReadOnlySpan<byte> json, StringPool pool)
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType == JsonTokenType.Number && !strings)
                {
                    if (deferInvalidJson && (artNames || !reader.TryGetInt32(out int id) || (!signed && id < 0))) return false;
                    numbers = true;
                    if (reals is null && longs is null && reader.TryGetInt32(out int i32)) ints.Add(i32);
                    else if (reals is null && reader.TryGetInt64(out long l))
                    {
                        PromoteIntsToLongs();
                        longs!.Add(l);
                    }
                    else
                    {
                        PromoteNumbersToReals();
                        reals!.Add(reader.GetDouble());
                    }
                }
                else if (reader.TokenType == JsonTokenType.String && !numbers)
                {
                    strings = true;
                    texts.Add(reader.ValueIsEscaped ? pool.Intern(reader.GetString()!) : pool.Get(reader.ValueSpan));
                }
                else return false;
            }
            return !deferInvalidJson || (reader.TokenType == JsonTokenType.EndArray && !reader.Read());
        }

        // Drops what a row that failed added (its items before the one of the other kind).
        void Truncate(int count, bool wasNumbers, bool wasStrings)
        {
            if (strings && wasStrings) texts.RemoveRange(count, texts.Count - count);
            else if (strings) { texts.Clear(); strings = false; }
            if (numbers && wasNumbers)
            {
                if (reals is not null) reals.RemoveRange(count, reals.Count - count);
                if (longs is not null) longs.RemoveRange(Math.Min(count, longs.Count), longs.Count - Math.Min(count, longs.Count));
                ints.RemoveRange(Math.Min(count, ints.Count), ints.Count - Math.Min(count, ints.Count));
            }
            else if (numbers) { ints.Clear(); longs = null; reals = null; numbers = false; }
        }

        // A parsed row as JSON again (items of one kind: the value round-trips).
        string Write(int row)
        {
            int from = starts[row], to = starts[row + 1];
            object[] items = strings ? [.. texts.GetRange(from, to - from)]
                : reals is not null ? [.. reals.GetRange(from, to - from).Cast<object>()]
                : longs is not null ? [.. longs.GetRange(from, to - from).Cast<object>()]
                : [.. ints.GetRange(from, to - from).Cast<object>()];
            return JsonSerializer.Serialize(items);
        }

        public void Finish(Column column)
        {
            if (raws is not null) { column.ItemKind = Items.Json; column.Texts = raws; return; }
            column.Starts = starts;
            if (strings) { column.ItemKind = Items.Texts; column.ItemTexts = [.. texts]; }
            else if (reals is not null) { column.ItemKind = Items.Reals; column.ItemReals = [.. reals]; }
            else if (longs is not null) { column.ItemKind = Items.Integers; column.ItemLongs = [.. longs]; }
            else if (numbers) { column.ItemKind = Items.Integers; column.ItemInts = [.. ints]; }
            else column.ItemKind = Items.None;
        }
    }

    /// <summary>Reads one table from the client.db at <paramref name="dbPath"/>, read-only and uncached: for tools and
    /// tests that find the database themselves. The servers use <see cref="ClientTables.Table"/>.</summary>
    public static ClientTable Load(string dbPath, string name)
    {
        using var db = ClientTables.OpenReadOnly(dbPath);
        return Read(db, name, new StringPool(1));
    }

    /// <summary>A table made in memory, for a test: <paramref name="rows"/> hold each row's values by column name
    /// (long/int, double/float, string, bool, null, or an array of numbers or strings for a list column).</summary>
    public static ClientTable FromRows(string name, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var names = rows.SelectMany(r => r.Keys).Distinct().ToArray();
        return Build(name, names, rows.Count, (i, key) => rows[i].GetValueOrDefault(key), exported: false);
    }

    /// <summary>Build the same column store as client_sql.py and Read, one column at a time. The position is _row.
    /// Preserve SQL fixes on untouched rows, including raw JSON lists that have no typed array accessor.</summary>
    public static ClientTable FromMergedRows(string name, IEnumerable<string> columns, int count,
        Func<int, string, object?> decoded, ClientTable? stock, IReadOnlySet<int>? modified)
    {
        IReadOnlyDictionary<int, IReadOnlySet<string>>? map = modified is null ? null
            : modified.ToDictionary(r => r, _ => (IReadOnlySet<string>)EmptyColumnSet);
        return FromMergedRows(name, columns, count, decoded, stock, map);
    }

    static readonly HashSet<string> EmptyColumnSet = new(StringComparer.Ordinal);

    /// <summary>Column-granular merge: when <paramref name="modifiedColumns"/> is non-null, stock SQL fixes are kept
    /// on untouched rows and on untouched columns of modified rows (an empty set for a row replaces the whole row).</summary>
    public static ClientTable FromMergedRows(string name, IEnumerable<string> columns, int count,
        Func<int, string, object?> decoded, ClientTable? stock, IReadOnlyDictionary<int, IReadOnlySet<string>>? modifiedColumns)
    {
        var fields = columns.ToHashSet(StringComparer.Ordinal);
        string[] allNames = [.. columns.Union(stock?.Columns ?? [])];

        bool TakeDecoded(int i, string key)
        {
            if (stock is null || i >= stock.Count) return true;
            if (!fields.Contains(key)) return false;
            if (modifiedColumns is null) return true;
            if (!modifiedColumns.TryGetValue(i, out var cols)) return false;
            return cols.Count == 0 || cols.Contains(key);
        }

        object? Value(int i, string key)
        {
            if (TakeDecoded(i, key))
                return fields.Contains(key) ? decoded(i, key) : null;
            if (!stock!.HasColumn(key)) return decoded(i, key);
            if (stock.Get(key) is { ItemKind: Items.Json } c && !c.IsNull(i) && c.Texts![i] is { } raw)
                return ValidateArtList(name, key) ? new RawArtList(raw) : JsonSerializer.Deserialize<JsonElement>(raw);
            return stock[i].Get(key);
        }

        if (stock is null)
            return Build(name, allNames, count, Value, exported: true);

        var resultColumns = new Column[allNames.Length];
        var pool = new StringPool(1);
        object?[]? scratch = null;
        int stockLimit = Math.Min(count, stock.Count);

        for (int k = 0; k < allNames.Length; k++)
        {
            string colName = allNames[k];
            if (stock.Find(colName) is { } stockCol)
            {
                bool inFields = fields.Contains(colName);
                // Matches TakeDecoded: stock-only columns (!inFields) keep stock values for all i < stock.Count
                // regardless of modifiedColumns, and are null only for appended rows (i >= stock.Count).
                bool anyModifiedInStock = false;
                if (inFields)
                {
                    if (modifiedColumns is null)
                    {
                        anyModifiedInStock = stockLimit > 0;
                    }
                    else
                    {
                        foreach (var (rowIdx, cols) in modifiedColumns)
                        {
                            if (rowIdx >= 0 && rowIdx < stockLimit && (cols.Count == 0 || cols.Contains(colName)))
                            {
                                anyModifiedInStock = true;
                                break;
                            }
                        }
                    }
                }

                // Fast path 1: completely untouched stock column with matching row count -> reuse immutable Column directly.
                if (!anyModifiedInStock && count == stock.Count)
                {
                    resultColumns[k] = stockCol;
                    continue;
                }

                // Fast path 2: partial column merge (e.g. appended rows or sparse cell patches) -> copy typed stock
                // values directly without boxing to object[]/JSON and re-parsing.
                if (modifiedColumns is not null || !inFields)
                {
                    if (TryMergeWithStockColumn(name, colName, count, stock.Count, stockCol, inFields, modifiedColumns, decoded, pool) is { } merged)
                    {
                        resultColumns[k] = merged;
                        continue;
                    }
                }
            }

            scratch ??= new object?[count];
            resultColumns[k] = BuildColumn(name, colName, count, Value, exported: true, pool, scratch);
        }

        return new ClientTable(name, count, resultColumns);
    }

    static bool MatchesExportedKind(Kind kind, object value) => kind switch
    {
        Kind.Boolean => value is bool,
        Kind.Integer => value is sbyte or byte or short or ushort or int or uint or long or ulong
            || (value is double d && d == Math.Truncate(d) && Math.Abs(d) < 9e15),
        Kind.Real => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal,
        Kind.Text => value is string,
        Kind.List => value is not string and (IEnumerable or JsonElement or RawArtList),
        _ => false,
    };

    static Column? TryMergeWithStockColumn(string tableName, string colName, int count, int stockRowCount, Column stockCol,
        bool inFields, IReadOnlyDictionary<int, IReadOnlySet<string>>? modifiedColumns,
        Func<int, string, object?> decoded, StringPool pool)
    {
        int stockCount = Math.Min(count, stockRowCount);

        Dictionary<int, object?>? overrides = null;
        if (inFields && modifiedColumns is not null)
        {
            foreach (var (rowIdx, cols) in modifiedColumns)
            {
                if (rowIdx < 0 || rowIdx >= stockCount) continue;
                if (cols.Count != 0 && !cols.Contains(colName)) continue;
                object? v = decoded(rowIdx, colName);
                if (v is not null && !MatchesExportedKind(stockCol.Kind, v)) return null;
                (overrides ??= [])[rowIdx] = v;
            }
        }
        if (inFields && count > stockCount)
        {
            for (int i = stockCount; i < count; i++)
            {
                object? v = decoded(i, colName);
                if (v is not null && !MatchesExportedKind(stockCol.Kind, v)) return null;
                (overrides ??= [])[i] = v;
            }
        }

        var column = new Column(colName, stockCol.Kind, count);
        var list = stockCol.Kind == Kind.List
            ? new ListBuilder(count, ValidateArtList(tableName, colName), colName == "Variants", colName == "__col7") : null;

        for (int i = 0; i < count; i++)
        {
            if (overrides is not null && overrides.TryGetValue(i, out object? v))
            {
                WriteExportedCell(column, list, i, v, pool);
                continue;
            }
            if (i >= stockCount)
            {
                column.SetNull(i);
                list?.Add(i, default, pool, sqlNull: true);
                continue;
            }
            if (stockCol.IsNull(i))
            {
                column.SetNull(i);
                list?.Add(i, default, pool, sqlNull: true);
                continue;
            }
            switch (stockCol.Kind)
            {
                case Kind.Boolean: column.SetBoolean(i, stockCol.Bools![i]); break;
                case Kind.Integer: column.SetInteger(i, stockCol.Integer(i)); break;
                case Kind.Real: column.Reals![i] = stockCol.Reals![i]; break;
                case Kind.Text: column.Texts![i] = stockCol.Texts![i]; break;
                default: list!.AddFromStock(i, stockCol, i, pool); break;
            }
        }
        list?.Finish(column);
        return column;
    }

    static void WriteExportedCell(Column column, ListBuilder? list, int row, object? v, StringPool pool)
    {
        if (v is null) { column.SetNull(row); list?.Add(row, default, pool, sqlNull: true); return; }
        switch (column.Kind)
        {
            case Kind.Boolean: column.SetBoolean(row, v is bool b ? b : Convert.ToInt64(v) != 0); break;
            case Kind.Integer: column.SetInteger(row, Convert.ToInt64(v)); break;
            case Kind.Real: column.Reals![row] = Convert.ToDouble(v); break;
            case Kind.Text: column.Texts![row] = pool.Intern((string)v); break;
            default: list!.Add(row, v is RawArtList raw ? Encoding.UTF8.GetBytes(raw.Json) : JsonSerializer.SerializeToUtf8Bytes(v), pool); break;
        }
    }

    readonly record struct RawArtList(string Json);

    static ClientTable Build(string name, string[] names, int count, Func<int, string, object?> read, bool exported)
    {
        var columns = new Column[names.Length];
        var pool = new StringPool(1);
        var values = new object?[count];
        for (int k = 0; k < names.Length; k++)
            columns[k] = BuildColumn(name, names[k], count, read, exported, pool, values);
        return new ClientTable(name, count, columns);
    }

    static Column BuildColumn(string tableName, string columnName, int count, Func<int, string, object?> read, bool exported, StringPool pool, object?[] values)
    {
        Kind? inferred = null;
        for (int i = 0; i < count; i++)
        {
            object? value = values[i] = read(i, columnName);
            if (value is null || (!exported && inferred.HasValue)) continue;
            // The extractor writes integral doubles as JSON integers. A fractional value promotes the column.
            Kind kind = value switch
            {
                bool => Kind.Boolean,
                double d when exported && d == Math.Truncate(d) && Math.Abs(d) < 9e15 => Kind.Integer,
                double or float or decimal => Kind.Real,
                string => Kind.Text,
                IEnumerable or JsonElement or RawArtList => Kind.List,
                _ => Kind.Integer,
            };
            if (inferred is null || kind == Kind.Real) inferred = kind;
        }
        var column = new Column(columnName, inferred ?? (exported ? Kind.List : Kind.Integer), count);
        var list = column.Kind == Kind.List
            ? new ListBuilder(count, exported && ValidateArtList(tableName, column.Name), column.Name == "Variants", column.Name == "__col7") : null;
        for (int i = 0; i < count; i++)
            WriteExportedCell(column, list, i, values[i], pool);
        list?.Finish(column);
        return column;
    }
}

/// <summary>Strings read from client.db, each distinct value kept once across all loading threads: 2.25 million text
/// cells of the tables the servers read hold 382 thousand distinct strings. Sharded into 64 lock-striped tables and
/// looked up by UTF-8 decoded characters in a thread-local buffer, so a repeat allocates nothing.</summary>
internal sealed class StringPool
{
    public const int DefaultShardCount = 64;
    const int MaxCachedBufferChars = 65536;

    sealed class Shard
    {
        public readonly Lock Gate = new();
        public readonly Dictionary<string, string> Strings = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup;
        public Shard() => Lookup = Strings.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    readonly Shard[] shards;
    readonly int shardMask;
    [ThreadStatic] static char[]? t_buffer;

    internal int ShardCount => shards.Length;

    public StringPool(int shardCount = DefaultShardCount)
    {
        if (shardCount < 1 || (shardCount & (shardCount - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(shardCount), shardCount, "Shard count must be a positive power of two.");
        shards = new Shard[shardCount];
        shardMask = shardCount - 1;
        for (int i = 0; i < shardCount; i++) shards[i] = new Shard();
    }

    public int Count
    {
        get
        {
            int total = 0;
            for (int i = 0; i < shards.Length; i++)
                lock (shards[i].Gate) total += shards[i].Strings.Count;
            return total;
        }
    }

    public void Clear()
    {
        for (int i = 0; i < shards.Length; i++)
            lock (shards[i].Gate) shards[i].Strings.Clear();
    }

    public string Get(ReadOnlySpan<byte> utf8, string? decoded = null)
    {
        if (decoded is not null) return Intern(decoded);
        if (utf8.IsEmpty) return "";
        int max = Encoding.UTF8.GetMaxCharCount(utf8.Length);
        char[]? rented = null;
        char[] buf;
        if (max <= MaxCachedBufferChars)
        {
            buf = t_buffer!;
            if (buf is null || buf.Length < max)
                t_buffer = buf = new char[Math.Min(MaxCachedBufferChars, Math.Max(max, buf is null ? 256 : buf.Length * 2))];
        }
        else
        {
            rented = System.Buffers.ArrayPool<char>.Shared.Rent(max);
            buf = rented;
        }
        try
        {
            var chars = buf.AsSpan(0, Encoding.UTF8.GetChars(utf8, buf));
            var shard = shards.Length == 1 ? shards[0] : shards[string.GetHashCode(chars) & shardMask];
            lock (shard.Gate)
            {
                if (shard.Lookup.TryGetValue(chars, out var known)) return known;
                string s = new(chars);
                shard.Strings[s] = s;
                return s;
            }
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    public string Intern(string s)
    {
        if (s.Length == 0) return "";
        var shard = shards.Length == 1 ? shards[0] : shards[string.GetHashCode(s.AsSpan()) & shardMask];
        lock (shard.Gate)
        {
            if (shard.Strings.TryGetValue(s, out var known)) return known;
            shard.Strings[s] = s;
            return s;
        }
    }
}

/// <summary>A row of a <see cref="ClientTable"/>. A column it does not have throws, as does a typed read of a null
/// value; the <c>...OrNull</c> reads return null for both.</summary>
public readonly struct ClientRow(ClientTable table, int index)
{
    public ClientTable Table { get; } = table;

    /// <summary>The row's index in its table (<c>_row</c>): the key other tables use for it.</summary>
    public int Index { get; } = index;

    /// <summary>Whether the table has the column.</summary>
    public bool Has(string column) => Table.HasColumn(column);

    /// <summary>Whether the column is missing or null in this row.</summary>
    public bool IsNull(string column) => Table.Find(column) is not { } c || c.IsNull(Index);

    ClientTable.Column Value(string column)
    {
        var c = Table.Get(column);
        if (c.IsNull(Index)) throw new InvalidOperationException($"{Table.Name}[{Index}].{column} is null");
        return c;
    }

    public string? Text(string column) => Table.Get(column) is var c && c.IsNull(Index) ? null
        : c.Kind == ClientTable.Kind.Text ? c.Texts![Index] : throw Mismatch(column, "text");

    /// <summary>The text, or null when the column is missing or null.</summary>
    public string? TextOrNull(string column) => Table.HasColumn(column) ? Text(column) : null;

    public long Long(string column)
    {
        var c = Value(column);
        return c.Kind switch
        {
            ClientTable.Kind.Integer or ClientTable.Kind.Boolean => c.Integer(Index),
            ClientTable.Kind.Real => (long)c.Reals![Index],
            _ => throw Mismatch(column, "a number"),
        };
    }

    public int Int(string column) => checked((int)Long(column));
    public uint UInt(string column) => unchecked((uint)Long(column));
    public long? LongOrNull(string column) => IsNull(column) ? null : Long(column);
    public int? IntOrNull(string column) => IsNull(column) ? null : Int(column);
    public uint? UIntOrNull(string column) => IsNull(column) ? null : UInt(column);

    public double Real(string column)
    {
        var c = Value(column);
        return c.Kind switch
        {
            ClientTable.Kind.Real => c.Reals![Index],
            ClientTable.Kind.Integer or ClientTable.Kind.Boolean => c.Integer(Index),
            _ => throw Mismatch(column, "a number"),
        };
    }

    public double? RealOrNull(string column) => IsNull(column) ? null : Real(column);

    public bool Bool(string column)
    {
        var c = Value(column);
        return c.Kind is ClientTable.Kind.Boolean or ClientTable.Kind.Integer ? c.Integer(Index) != 0 : throw Mismatch(column, "a boolean");
    }

    public bool? BoolOrNull(string column) => IsNull(column) ? null : Bool(column);

    /// <summary>A list column's numbers (empty when null or missing). A fresh array the caller may keep or change.</summary>
    public int[] Ints(string column)
    {
        if (List(column) is not { } c) return [];
        if (c.ItemKind == ClientTable.Items.Json) return Parse(c, "a list of numbers", static (ref Utf8JsonReader r) =>
            r.TokenType != JsonTokenType.Number ? throw new FormatException() : r.TryGetInt32(out int i) ? i : checked((int)r.GetDouble()));
        var (from, to) = Slice(c);
        var result = new int[to - from];
        switch (c.ItemKind)
        {
            case ClientTable.Items.Integers:
                if (c.ItemInts is { } ii) ii.AsSpan(from, to - from).CopyTo(result);
                else for (int i = from; i < to; i++) result[i - from] = checked((int)c.ItemLongs![i]);
                break;
            case ClientTable.Items.Reals: for (int i = from; i < to; i++) result[i - from] = checked((int)c.ItemReals![i]); break;
            case ClientTable.Items.Texts when to > from: throw Mismatch(column, "a list of numbers");
        }
        return result;
    }

    public long[] Longs(string column)
    {
        if (List(column) is not { } c) return [];
        if (c.ItemKind == ClientTable.Items.Json) return Parse(c, "a list of numbers", static (ref Utf8JsonReader r) =>
            r.TokenType != JsonTokenType.Number ? throw new FormatException() : r.TryGetInt64(out long i) ? i : (long)r.GetDouble());
        var (from, to) = Slice(c);
        var result = new long[to - from];
        switch (c.ItemKind)
        {
            case ClientTable.Items.Integers:
                if (c.ItemInts is { } ii) for (int i = from; i < to; i++) result[i - from] = ii[i];
                else c.ItemLongs.AsSpan(from, to - from).CopyTo(result);
                break;
            case ClientTable.Items.Reals: for (int i = from; i < to; i++) result[i - from] = (long)c.ItemReals![i]; break;
            case ClientTable.Items.Texts when to > from: throw Mismatch(column, "a list of numbers");
        }
        return result;
    }

    public double[] Reals(string column)
    {
        if (List(column) is not { } c) return [];
        // Only unordered associations can drop an invalid sibling without shifting art slots.
        bool associations = Table.Name == "SkillArtVariations" && c.Name is "GrantedEffect" or "ActiveSkill";
        if (c.ItemKind == ClientTable.Items.Json)
        {
            if (associations)
                return Parse<double>(c, "a list of art links", static (ref Utf8JsonReader r) =>
                {
                    if (r.TokenType == JsonTokenType.Number && r.TryGetInt32(out int id) && id >= 0) return id;
                    r.Skip();
                    return -1;
                }, validate: true).Where(id => id >= 0).ToArray();
            if (ClientTable.ValidateArtList(Table.Name, c.Name) && c.Name != "Variants")
                return Parse<double>(c, "a list of art integers", (ref Utf8JsonReader r) =>
                    r.TokenType == JsonTokenType.Number && r.TryGetInt32(out int id) && (id >= 0 || c.Name == "__col7") ? id : throw new FormatException(), validate: true);
            return Parse(c, "a list of numbers", static (ref Utf8JsonReader r) =>
                r.TokenType != JsonTokenType.Number ? throw new FormatException() : r.GetDouble());
        }
        var (from, to) = Slice(c);
        var result = new double[to - from];
        switch (c.ItemKind)
        {
            case ClientTable.Items.Reals: c.ItemReals.AsSpan(from, to - from).CopyTo(result); break;
            case ClientTable.Items.Integers:
                if (c.ItemInts is { } ii) for (int i = from; i < to; i++) result[i - from] = ii[i];
                else for (int i = from; i < to; i++) result[i - from] = c.ItemLongs![i];
                break;
            case ClientTable.Items.Texts when to > from: throw Mismatch(column, "a list of numbers");
        }
        return associations ? result.Where(id => id is >= 0 and <= int.MaxValue && id == Math.Truncate(id)).ToArray() : result;
    }

    /// <summary>A list column's strings (empty when null or missing).</summary>
    public string[] Texts(string column)
    {
        if (List(column) is not { } c) return [];
        if (c.ItemKind == ClientTable.Items.Json) return Parse(c, "a list of strings", static (ref Utf8JsonReader r) =>
            r.TokenType != JsonTokenType.String ? throw new FormatException() : r.GetString()!, validate: ClientTable.ValidateArtList(Table.Name, c.Name));
        var (from, to) = Slice(c);
        return c.ItemKind switch
        {
            ClientTable.Items.Texts => c.ItemTexts.AsSpan(from, to - from).ToArray(),
            ClientTable.Items.Integers or ClientTable.Items.Reals when to > from => throw Mismatch(column, "a list of strings"),
            _ => [],
        };
    }

    (int From, int To) Slice(ClientTable.Column c) => c.Starts is { } s ? (s[Index], s[Index + 1]) : (0, 0);

    /// <summary>The list column, or null when it is missing or null in this row.</summary>
    ClientTable.Column? List(string column)
    {
        if (Table.Find(column) is not { } c || c.IsNull(Index)) return null;
        return c.Kind == ClientTable.Kind.List ? c : throw Mismatch(column, "a list");
    }

    delegate T Item<T>(ref Utf8JsonReader reader);

    // A list column whose items are of more than one kind keeps its text: parsed on every read.
    T[] Parse<T>(ClientTable.Column c, string wanted, Item<T> item, bool validate = false)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(c.Texts![Index]!));
        var values = new List<T>();
        try
        {
            reader.Read();
            if (validate && reader.TokenType != JsonTokenType.StartArray) throw Mismatch(c.Name, wanted);
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) values.Add(item(ref reader));
            if (validate && (reader.TokenType != JsonTokenType.EndArray || reader.Read())) throw Mismatch(c.Name, wanted);
        }
        catch (FormatException) { throw Mismatch(c.Name, wanted); }
        return [.. values];
    }

    /// <summary>The value as stored: long, double, string, bool, an array for a list column, or null.</summary>
    public object? Get(string column)
    {
        if (IsNull(column)) return null;
        var c = Table.Get(column);
        return c.Kind switch
        {
            ClientTable.Kind.Integer => c.Integer(Index),
            ClientTable.Kind.Boolean => c.Integer(Index) != 0,
            ClientTable.Kind.Real => c.Reals![Index],
            ClientTable.Kind.Text => c.Texts![Index],
            _ => c.ItemKind switch
            {
                ClientTable.Items.Texts => Texts(column).Cast<object>().ToArray(),
                ClientTable.Items.Integers => Longs(column).Cast<object>().ToArray(),
                ClientTable.Items.Reals => Reals(column).Select(d => d == Math.Floor(d) && Math.Abs(d) < 9e15 ? (object)(long)d : d).ToArray(),
                ClientTable.Items.None => Array.Empty<object>(),
                _ => Parse<object>(c, "a list of numbers or strings", static (ref Utf8JsonReader r) => r.TokenType switch
                {
                    JsonTokenType.String => r.GetString()!,
                    JsonTokenType.Number => r.TryGetInt64(out long i) ? i : r.GetDouble(),
                    _ => throw new FormatException(),
                }),
            },
        };
    }

    InvalidCastException Mismatch(string column, string wanted) => new($"{Table.Name}.{column} is not {wanted}");

    public override string ToString() => $"{Table.Name}[{Index}]";
}

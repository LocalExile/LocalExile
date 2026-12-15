using System.Collections.Frozen;
using System.Text.Json;
using GameServer.Core;

/// <summary>LECE's schema-1 content-row-map.json. Row indices stay wide until a particular packet needs a u16.</summary>
public sealed class ContentRowMap
{
    public sealed record Entry(string ModId, int RowIndex, uint? Hash32, ushort? Hash16, string? StockId);
    public sealed record ModifiedRow(string ModId, int RowIndex, string? Key, IReadOnlyList<string> Columns);
    public sealed record TableInfo(int StockRowCount, int MergedRowCount, string? TableSha256, string? RelativePath,
        IReadOnlyDictionary<string, Entry> Entries, IReadOnlyList<ModifiedRow> ModifiedRows)
    {
        // An explicit [] means no stock edits. Older mergers did not report edits at all.
        internal bool ReportsModifications { get; init; }
    }

    /// <summary>Keep generation-specific metadata even when a newer merger adds fields.</summary>
    public sealed record GeneratedOverlay(JsonElement Metadata)
    {
        public string? VirtualPath => Metadata.ValueKind == JsonValueKind.String ? Metadata.GetString()
            : Text(Metadata, "virtualPath") ?? Text(Metadata, "relativePath");
        public string? RelativePath => VirtualPath;
        public string? Sha256 => Text(Metadata, "sha256");
        public string? ModId => Text(Metadata, "modId");
    }

    public string? Digest { get; }
    public string? GameplayDigest { get; }
    public string? CosmeticDigest { get; }
    public string? AreaRowsDigest { get; }
    public string? ClientBuild { get; }
    public string? SchemaFingerprint { get; }
    public IReadOnlyList<string> Mods { get; }
    public IReadOnlyList<GeneratedOverlay> GeneratedOverlays { get; }
    public IReadOnlyDictionary<string, TableInfo> Tables { get; }

    // V2 manifests separate gameplay and cosmetic digests explicitly: when cosmeticDigest is set with no gameplayDigest,
    // the cache is cosmetic-only. Legacy maps without either digest fall back to checking table deltas.
    public bool HasGameplayContent => !string.IsNullOrWhiteSpace(GameplayDigest) ||
        (string.IsNullOrWhiteSpace(CosmeticDigest) &&
            Tables.Values.Any(t => t.Entries.Count > 0 || t.ModifiedRows.Count > 0 || t.MergedRowCount > t.StockRowCount
                || !t.ReportsModifications));

    public static string DefaultPath => Path.GetFullPath(Path.Combine(ServerConfig.MergedCache, "content-row-map.json"));

    public static ContentRowMap? Load(string? path = null)
    {
        path ??= DefaultPath;
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
    }

    static JsonElement? Field(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    static string? Text(JsonElement e, string name) => Field(e, name)?.GetString();
    static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        Field(e, name) is { } list ? Array.AsReadOnly(list.EnumerateArray().Select(s => s.GetString() ?? "").ToArray()) : [];

    static int NonNegative(int value, string field) => value >= 0 ? value
        : throw new InvalidDataException($"content-row-map.json: negative {field} ({value})");

    ContentRowMap(JsonElement root)
    {
        if (Field(root, "schemaVersion")?.GetInt32() != 1)
            throw new InvalidDataException("content-row-map.json: only schemaVersion 1 is understood");
        Digest = Text(root, "digest");
        GameplayDigest = Text(root, "gameplayDigest");
        CosmeticDigest = Text(root, "cosmeticDigest");
        AreaRowsDigest = Text(root, "areaRowsDigest");
        ClientBuild = Text(root, "clientBuild");
        SchemaFingerprint = Text(root, "schemaFingerprint");
        Mods = Strings(root, "mods");
        GeneratedOverlays = Field(root, "generatedOverlays") is { } overlays
            ? Array.AsReadOnly(overlays.EnumerateArray().Select(o => new GeneratedOverlay(o.Clone())).ToArray()) : [];

        var tables = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);
        if (Field(root, "tables") is { } all)
            foreach (var property in all.EnumerateObject())
            {
                var (name, table) = (property.Name, property.Value);
                if (table.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Invalid table {name}");
                var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
                if (Field(table, "entries") is { } rows)
                    foreach (var row in rows.EnumerateObject())
                    {
                        var (key, e) = (row.Name, row.Value);
                        entries[key] = new(Text(e, "modId") ?? "", NonNegative(e.GetProperty("rowIndex").GetInt32(), $"{name}.{key}.rowIndex"),
                            Field(e, "hash32") is { ValueKind: JsonValueKind.Number } h32 ? h32.GetUInt32() : null,
                            Field(e, "hash16") is { ValueKind: JsonValueKind.Number } h16 ? h16.GetUInt16() : null, Text(e, "stockId"));
                    }
                var edits = Field(table, "modifiedRows");
                var modified = new List<ModifiedRow>();
                if (edits is { } changes)
                    foreach (var e in changes.EnumerateArray())
                        modified.Add(new(Text(e, "modId") ?? "", NonNegative(e.GetProperty("rowIndex").GetInt32(), $"{name}.rowIndex"),
                            Text(e, "key"), Strings(e, "columns")));
                tables.Add(name, new(NonNegative(Field(table, "stockRowCount")?.GetInt32() ?? 0, $"{name}.stockRowCount"),
                    NonNegative(Field(table, "mergedRowCount")?.GetInt32() ?? 0, $"{name}.mergedRowCount"),
                    Text(table, "tableSha256"), Text(table, "relativePath"), entries.ToFrozenDictionary(), modified.AsReadOnly())
                    { ReportsModifications = edits.HasValue });
            }
        Tables = tables.ToFrozenDictionary(tables.Comparer);
    }

    public static ContentRowMap Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return new(doc.RootElement);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            throw new InvalidDataException($"content-row-map.json: {e.Message}", e);
        }
    }

    public Entry? Find(string table, string key) =>
        string.IsNullOrEmpty(table) || string.IsNullOrEmpty(key) ? null : Tables.GetValueOrDefault(table)?.Entries.GetValueOrDefault(key);

    public bool TryFind(string table, string key, out Entry entry) => (entry = Find(table, key)!) is not null;

    public bool TryGetUInt16Row(string table, string key, out ushort row)
    {
        row = 0;
        if (Find(table, key) is not { RowIndex: <= ushort.MaxValue } e) return false;
        row = (ushort)e.RowIndex;
        return true;
    }

    public ushort RequireUInt16Row(string table, string key) => TryGetUInt16Row(table, key, out var row) ? row
        : throw new InvalidDataException($"{table}.{key}: missing row or row outside the UInt16 range");

    public uint RequireUInt32Row(string table, string key) => Find(table, key) is { } e ? checked((uint)e.RowIndex)
        : throw new InvalidDataException($"{table}.{key}: missing row");
}

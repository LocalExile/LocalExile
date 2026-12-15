using System.Text.Json;
using GameServer.Core;

/// <summary>
/// The rows a client mod's table patches appended, as LocalExile-ClientExtender's merger records them in
/// <c>&lt;client&gt;/Mods/.merged-cache/content-row-map.json</c> (schema 1, camelCase names as the merger writes them):
/// per table, per patch entry key (the <c>"key"</c> of an <c>append</c> entry), the row index and hashes the client's
/// merged table gives it. A server mod that mirrors such a row (a re-skinned monster's
/// <see cref="MonsterCatalog.Variety"/>) takes its row and HASH16 from here, so the server sends what the client's
/// table has.
/// </summary>
public sealed class ContentRowMap
{
    public sealed record Entry(string ModId, int RowIndex, uint? Hash32, ushort? Hash16, string? StockId);

    readonly Dictionary<(string Table, string Key), Entry> _entries;

    ContentRowMap(Dictionary<(string, string), Entry> entries) => _entries = entries;

    /// <summary>The configured client's map: <c>Client.Folder</c>/Mods/.merged-cache/content-row-map.json.</summary>
    public static string DefaultPath =>
        Path.GetFullPath(Path.Combine(ServerConfig.ClientFolder, "Mods", ".merged-cache", "content-row-map.json"));

    /// <summary>The map at <paramref name="path"/> (<see cref="DefaultPath"/> when null), or null when there is no
    /// file (no client mod patches a table). A file that is not a schema-1 map throws
    /// <see cref="InvalidDataException"/>.</summary>
    public static ContentRowMap? Load(string? path = null)
    {
        path ??= DefaultPath;
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
    }

    public static ContentRowMap Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
                throw new InvalidDataException("content-row-map.json: only schemaVersion 1 is understood");
            var entries = new Dictionary<(string, string), Entry>();
            if (root.TryGetProperty("tables", out var tables))
                foreach (var table in tables.EnumerateObject())
                    if (table.Value.TryGetProperty("entries", out var rows))
                        foreach (var row in rows.EnumerateObject())
                        {
                            var e = row.Value;
                            int rowIndex = e.GetProperty("rowIndex").GetInt32();
                            if (rowIndex is < 0 or > ushort.MaxValue)
                                throw new InvalidDataException($"content-row-map.json: {table.Name}.{row.Name}: rowIndex {rowIndex} out of range 0..{ushort.MaxValue}");
                            entries[(table.Name, row.Name)] = new(
                                e.TryGetProperty("modId", out var mod) ? mod.GetString() ?? "" : "",
                                rowIndex,
                                e.TryGetProperty("hash32", out var h32) && h32.ValueKind == JsonValueKind.Number ? h32.GetUInt32() : null,
                                e.TryGetProperty("hash16", out var h16) && h16.ValueKind == JsonValueKind.Number ? h16.GetUInt16() : null,
                                e.TryGetProperty("stockId", out var stock) ? stock.GetString() : null);
                        }
            return new(entries);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"content-row-map.json: {e.Message}", e);
        }
    }

    /// <summary>The row a mod's patch appended to <paramref name="table"/> (e.g. "MonsterVarieties") under
    /// <paramref name="key"/>, or null.</summary>
    public Entry? Find(string table, string key) =>
        string.IsNullOrEmpty(table) || string.IsNullOrEmpty(key) ? null : _entries.GetValueOrDefault((table, key));
}

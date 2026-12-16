using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// NPC voice lines by <c>NPCTextAudio</c> Id, for mods: a stock line from the client tables, or a line a client mod adds
/// through LocalExile-ClientExtender (a <c>voiceLines</c> entry of its <c>.datpatch.json</c>). The client merges those into
/// <c>Client/Mods/.merged-cache/</c>, and the row it gave each one is in that folder's <c>content-row-map.json</c>; the
/// Gateway loads that table at startup. While a snapshot is active, only its validated rows may be sent.
/// S→C 0x1c7 (<see cref="InstanceNpcs.TextAudio"/>) shows the line's text and plays its audio file.
/// </summary>
public static class VoiceLines
{
    /// <summary>The row map of the client's merged cache (under <see cref="ServerConfig.ClientFolder"/>).</summary>
    public static string RowMapPath => ContentRowMap.DefaultPath;

    /// <summary>The <c>NPCTextAudio</c> row of <paramref name="id"/>: a stock line's, else a mod line's from the row map, else
    /// null (the line is not in the game, or the client's mods are not merged).</summary>
    public static ushort? Row(string id) =>
        !string.IsNullOrWhiteSpace(id) && ClientTables.TableOrNull("NPCTextAudio") is { } table
            ? table.First("Id", id) is { } row ? Index(row.Index) : ModRow(id, ClientTables.StockTableOrNull("NPCTextAudio")?.Count ?? table.Count, table.Count)
            : null;

    /// <summary>The <c>NPCs</c> row of an NPC by its Id (<c>Metadata/NPC/Act1/Nessa</c>), or null.</summary>
    public static ushort? NpcRow(string npcId) =>
        !string.IsNullOrWhiteSpace(npcId) && ClientTables.TableOrNull("NPCs")?.First("Id", npcId) is { } row
            ? Index(row.Index) : null;

    /// <summary>Plays the line <paramref name="id"/> spoken by <paramref name="npcId"/> to the player, from the object
    /// <paramref name="objectId"/> (0: not from an object, heard everywhere), after <paramref name="delayMs"/>. False, sending
    /// nothing, when the line or the NPC is not known.</summary>
    public static async Task<bool> Play(IPlayer player, string npcId, string id, uint objectId = 0, uint delayMs = 0)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (NpcRow(npcId) is not { } npc || Row(id) is not { } row) return false;
        await player.Send(InstanceNpcs.TextAudio(objectId, npc, row, delayMs), $"voice line {id} ({npcId})");
        return true;
    }

    /// <summary>The <c>NPCTextAudio</c> mod rows of a <c>content-row-map.json</c> text, by Id, and the stock row count the
    /// client merged them onto (null when the map has none). Throws <see cref="JsonException"/> on a malformed map or one
    /// that is not <c>schemaVersion</c> 1 (as <see cref="ContentRowMap"/>).</summary>
    public static (int? StockRows, Dictionary<string, ushort> Rows) Parse(string rowMapJson)
    {
        var rows = new Dictionary<string, ushort>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(rowMapJson);
        if (Child(doc.RootElement, "schemaVersion") is not { ValueKind: JsonValueKind.Number } version
            || !version.TryGetInt32(out int schema) || schema != 1)
            throw new JsonException("only schemaVersion 1 is understood");
        if (Child(doc.RootElement, "tables") is not { ValueKind: JsonValueKind.Object } tables
            || Child(tables, "NPCTextAudio") is not { ValueKind: JsonValueKind.Object } table) return (null, rows);
        int? stock = Child(table, "stockRowCount") is { ValueKind: JsonValueKind.Number } s && s.TryGetInt32(out int n) ? n : null;
        if (Child(table, "entries") is { ValueKind: JsonValueKind.Object } entries)
            foreach (var entry in entries.EnumerateObject())
                if (Child(entry.Value, "rowIndex") is { ValueKind: JsonValueKind.Number } index
                    && index.TryGetUInt16(out ushort row)
                    && (stock is not { } sCount || (sCount >= 0 && row >= sCount)))
                    rows[entry.Name] = row;
        return (stock, rows);
    }

    // A property of an object, or null (also when e is not an object).
    static JsonElement? Child(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var c) ? c : null;

    static ushort? Index(int index) => index is < 0 or > ushort.MaxValue ? null : (ushort)index;

    // The row map is rewritten whenever the client's mods change: parsed again when the file, its time, or the stock
    // row count changes, and a problem with one version of it is logged once.
    static (string Path, DateTime Written, int StockRows, Dictionary<string, ushort> Rows)? cache;
    static readonly Lock gate = new();

    static ushort? ModRow(string id, int stockRows, int mergedRows)
    {
        // A later client merge must not introduce a row that was never negotiated on this connection.
        if (MergedContentSnapshot.Current is { } snapshot)
            return snapshot.Map.TryGetUInt16Row("NPCTextAudio", id, out ushort index) && index < mergedRows ? index : null;
        string path = RowMapPath;
        lock (gate)
        {
            DateTime written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (cache is not { } c || c.Path != path || c.Written != written || c.StockRows != stockRows)
                cache = (path, written, stockRows, Load(path, written, stockRows));
            return cache.Value.Rows.TryGetValue(id, out ushort row) ? row : null;
        }
    }

    static Dictionary<string, ushort> Load(string path, DateTime written, int stockRows)
    {
        if (written == DateTime.MinValue)
        {
            Console.WriteLine($"[gateway] voice lines: no {path}: no client mod lines");
            return [];
        }
        try
        {
            var (stock, rows) = Parse(File.ReadAllText(path));
            if (stock is { } s && s != stockRows)
            {
                Console.WriteLine($"[gateway] voice lines: {path} was merged onto {s} NPCTextAudio rows, the server has {stockRows}: mod lines skipped");
                return [];
            }
            if (stock is null && rows.Count > 0)
            {
                var filtered = new Dictionary<string, ushort>(rows.Count, StringComparer.Ordinal);
                foreach (var (key, row) in rows)
                    if (row >= stockRows) filtered[key] = row;
                return filtered;
            }
            return rows;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[gateway] voice lines: {path}: {ex.Message}");
            return [];
        }
    }
}

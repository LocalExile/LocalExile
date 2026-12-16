using System.Collections.Frozen;
using System.Security.Cryptography;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Data.Dat;
using GameServer.Data.Ggpk;

/// <summary>Fully decoded and verified before publication. The map and tables share one lifetime.</summary>
public sealed class MergedContentSnapshot
{
    internal MergedContentSnapshot(ContentRowMap map, IReadOnlyDictionary<string, ClientTable> tables)
    {
        Map = map;
        bool hasExplicitClassification = !string.IsNullOrWhiteSpace(map.GameplayDigest) || !string.IsNullOrWhiteSpace(map.CosmeticDigest);
        HasGameplayContent = map.HasGameplayContent || (!hasExplicitClassification && tables.Any(t =>
            t.Value.Count > (ClientTables.StockTableOrNull(t.Key)?.Count ?? 0)));
        Tables = tables.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal AnimationContacts.Overlay? Animations { get; init; }
    public ContentRowMap Map { get; }
    public IReadOnlyDictionary<string, ClientTable> Tables { get; }
    public bool HasGameplayContent { get; }
    public static MergedContentSnapshot? Current => ClientTables.OverlayIdentity as MergedContentSnapshot;
    public void Apply() => ClientTables.ApplyOverlay(Tables, this);
}

public static class MergedContentLoader
{
    static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'));

    /// <summary>Read the entire cache without changing live tables. A missing map leaves a stock server alone.</summary>
    public static MergedContentSnapshot? Load(string? directory = null, string schemaPath = GamePack.SchemaFile,
        Action<string>? log = null, IReadOnlyList<ModArea>? areas = null)
    {
        directory = Path.GetFullPath(directory ?? ServerConfig.MergedCache);
        if (ContentRowMap.Load(Path.Combine(directory, "content-row-map.json")) is not { } map) return null;
        IReadOnlyDictionary<string, SchemaTable> schema;
        try { schema = DatSchema.LoadFile(schemaPath); }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or ArgumentException)
        {
            throw new InvalidDataException($"Invalid DAT schema at {schemaPath}: {e.Message}", e);
        }
        var tables = new Dictionary<string, ClientTable>(StringComparer.Ordinal);
        foreach (var (name, info) in map.Tables)
        {
            if (!schema.TryGetValue(name, out var table) || (table.ValidFor & 1) == 0)
                throw new InvalidDataException($"No game 1 schema for {name} in {schemaPath}");
            if (!IsSha256Hex(info.TableSha256))
                throw new InvalidDataException($"{name}: missing or invalid tableSha256 in content-row-map.json. Rebuild the merged cache.");
            string path = Resolve(directory, info.RelativePath ?? $"Data/{name}.datc64");
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException($"{name}: unable to read merged DAT at {path}: {e.Message}", e);
            }
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(info.TableSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{name}: SHA-256 mismatch at {path}. Rebuild the merged cache.");
            try
            {
                var dat = DatFile.Parse(bytes);
                var stock = ClientTables.StockTableOrNull(table.Name);
                // The existing mod-area importer has already added a tail to WorldAreas in the local database.
                // Its Ids and HASH16s must also agree with the decoded rows below.
                var imported = table.Name == "WorldAreas" && stock is not null ? areas : null;
                int stockCount = stock is null ? info.StockRowCount : stock.Count - (imported?.Count ?? 0);
                if (stockCount < 0 || (stock is not null && info.StockRowCount > 0 && stockCount != info.StockRowCount))
                    throw new InvalidDataException($"{name}: stock row count {stockCount}, expected {info.StockRowCount}. Check the client build.");
                if ((info.MergedRowCount > 0 && dat.RowCount != info.MergedRowCount) || dat.RowCount < stockCount)
                    throw new InvalidDataException($"{name}: merged row count {dat.RowCount}, expected {info.MergedRowCount} (stock {stockCount})");
                if (info.Entries.Values.Any(e => e.RowIndex >= dat.RowCount))
                    throw new InvalidDataException($"{name}: entry outside merged rows");
                if (table.Name is "BuffDefinitions" or "BuffVisuals" or "MonsterVarieties" && dat.RowCount > ushort.MaxValue + 1)
                    throw new InvalidDataException($"{name}: row index exceeds the UInt16 wire field");

                Dictionary<int, IReadOnlySet<string>>? modifiedColumns = null;
                if (info.ReportsModifications)
                {
                    modifiedColumns = new Dictionary<int, IReadOnlySet<string>>();
                    int maxStock = stock is null && stockCount == 0 ? dat.RowCount : stockCount;
                    foreach (var edit in info.ModifiedRows)
                    {
                        if (edit.RowIndex >= maxStock)
                            throw new InvalidDataException($"{name}: modified row outside stock rows");
                        if (!modifiedColumns.TryGetValue(edit.RowIndex, out var set))
                        {
                            var cols = new HashSet<string>(edit.Columns.Where(c => !string.IsNullOrWhiteSpace(c)), StringComparer.Ordinal);
                            modifiedColumns[edit.RowIndex] = cols;
                        }
                        else if (set is HashSet<string> existing && existing.Count > 0)
                        {
                            if (edit.Columns.Count == 0) existing.Clear(); // empty column list means whole-row edit
                            else existing.UnionWith(edit.Columns.Where(c => !string.IsNullOrWhiteSpace(c)));
                        }
                    }
                    if (imported is not null)
                        foreach (int idx in Enumerable.Range(stockCount, imported.Count))
                            modifiedColumns[idx] = new HashSet<string>(StringComparer.Ordinal);
                }
                else if (stock is not null)
                    (log ?? Console.WriteLine)($"[content] {name}: legacy map omits modifiedRows. Using all DAT rows, including stock differences.");
                var merged = dat.ReadClientTable(table, stock, modifiedColumns);
                if (imported is not null)
                    foreach (var area in imported)
                    {
                        var row = stock!.First("Id", area.Id);
                        if (row is null || row.Value.Index < stockCount || merged.Row(row.Value.Index) is not { } copy
                            || copy.Text("Id") != area.Id || copy.Int("HASH16") != area.Hash16)
                            throw new InvalidDataException($"WorldAreas: merged row for {area.Id} disagrees with server areas");
                    }
                tables.Add(table.Name, merged);
            }
            catch (Exception e) when (e is DatFormatException or OverflowException or IndexOutOfRangeException
                or System.Text.Json.JsonException or InvalidCastException or InvalidOperationException or ArgumentException)
            {
                throw new InvalidDataException($"{name}: invalid merged DAT at {path}: {e.Message}", e);
            }
        }
        string contacts;
        try { contacts = Resolve(directory, "animation-contacts.json", optional: true); }
        catch (FileNotFoundException) { return new(map, tables); }
        string contactsJson;
        try { contactsJson = File.ReadAllText(contacts); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"animation-contacts.json: unable to read {contacts}: {e.Message}", e);
        }
        return new(map, tables) { Animations = AnimationContacts.ReadOverlay(contactsJson) };
    }

    // Accept Windows cache separators on Unix. Resolve one component at a time, without traversal or links.
    static string Resolve(string directory, string relative, bool optional = false)
    {
        string path = directory;
        foreach (string part in relative.Replace('\\', '/').Split('/'))
        {
            if (part is "" or "." or ".." || part.Contains(':'))
                throw new InvalidDataException($"Invalid merged path: {relative}");
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.Directory) == 0)
                throw new InvalidDataException($"Merged path parent is not a directory: {relative}");
            string? exact = null;
            string? insensitive = null;
            int insensitiveCount = 0;
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                string fileName = Path.GetFileName(entry);
                if (fileName.Equals(part, StringComparison.Ordinal))
                {
                    exact = entry;
                    break;
                }
                if (fileName.Equals(part, StringComparison.OrdinalIgnoreCase))
                {
                    insensitive = entry;
                    insensitiveCount++;
                }
            }
            if (optional && exact is null && insensitiveCount == 0)
                throw new FileNotFoundException(null, relative);
            string? match = exact ?? (insensitiveCount == 1 ? insensitive : null);
            if (match is null || (File.GetAttributes(match) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Missing, ambiguous or linked merged path: {relative}");
            path = match;
        }
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new InvalidDataException($"Merged path is a directory, expected a file: {relative}");
        return path;
    }
}

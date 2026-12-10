using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using GameServer.Core.Accounts;

namespace GameServer.Data.Dat;

/// <summary>
/// Appends the mods' areas (<see cref="ModArea"/>) to a <c>WorldAreas.datc64</c>, the server's side of the client's LECE
/// datpatch append: each new row is a copy of its <see cref="ModArea.CopyOf"/> row that owns its own copy of every array (the
/// 3.29.3d client crashes entering an area whose row shares an array with another row: an access violation at
/// 0x1400F2E73 reading its LoadingScreens), arrays of unknown type left empty, and its own Id, Name and HASH16. Its other
/// strings still point at its copy's (the game's rows share strings too). The rows of the file are kept as they are.
/// </summary>
public static class DatAppend
{
    static readonly HashSet<string> ReservedOverrides = new(StringComparer.OrdinalIgnoreCase) { "_row", "Id", "Name", "HASH16" };

    public static byte[] Areas(byte[] file, SchemaTable table, IReadOnlyList<ModArea> areas)
    {
        if (areas.Count == 0) return file;
        var dat = DatFile.Parse(file);
        int stride = dat.RowLength, rows = dat.RowCount, fixedEnd = 4 + dat.FixedLength;
        if ((long)rows + areas.Count > ushort.MaxValue)
            throw new DatFormatException($"{table.Name}: {rows} + {areas.Count} rows exceeds {ushort.MaxValue}");
        var named = new Dictionary<string, (int At, SchemaColumn Column)>(StringComparer.Ordinal);
        var arrays = new List<(int At, SchemaColumn Column)>();
        int at = 0;
        foreach (var c in table.Columns)
        {
            if (c.IsArray) arrays.Add((at, c));
            if (!string.IsNullOrEmpty(c.Name)) named[c.Name] = (at, c);
            at += DatFile.ColumnSize(c);
        }
        if (at != stride) throw new DatFormatException($"{table.Name}: the schema's row is {at} bytes, the file's {stride}");
        int idAt = Column("Id", DatColumnType.String), nameAt = Column("Name", DatColumnType.String), hashAt = Column("HASH16", DatColumnType.U16);

        // The variable section (from its 8 x 0xBB marker): the new rows' arrays and strings go after the file's.
        var heap = new MemoryStream();
        int varLen = file.Length - fixedEnd;
        heap.Write(file, fixedEnd, varLen);
        if ((heap.Length & 1) != 0) heap.WriteByte(0);
        var added = new byte[areas.Count * stride];
        var stockIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var allIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new HashSet<ushort>();
        for (int r = 0; r < rows; r++)
        {
            string stockId = StringAt(file, Fixed(r) + idAt);
            stockIds.TryAdd(stockId, r);
            allIds.Add(stockId);
            hashes.Add(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(Fixed(r) + hashAt)));
        }
        for (int i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            if (allIds.Contains(area.Id)) throw Bad(area, $"{table.Name} already has a row {area.Id}");
            if (!stockIds.TryGetValue(area.CopyOf, out int source)) throw Bad(area, $"copyOf {area.CopyOf} is not a stock {table.Name} row");
            if (!hashes.Add(area.Hash16)) throw Bad(area, $"HASH16 {area.Hash16} is another area's");
            int rowAt = i * stride;
            Buffer.BlockCopy(file, Fixed(source), added, rowAt, stride);
            foreach (var (columnAt, c) in arrays)
            {
                int cell = rowAt + columnAt;
                long count = BinaryPrimitives.ReadInt64LittleEndian(added.AsSpan(cell));
                if (count == 0 || c.Type == DatColumnType.Array)
                {
                    // Elements of unknown type cannot be copied: the array is left empty.
                    added.AsSpan(cell, 16).Clear();
                    continue;
                }
                long fromRaw = BinaryPrimitives.ReadInt64LittleEndian(added.AsSpan(cell + 8));
                int size = DatFile.AtomSize(c.Type);
                if (count < 0 || fromRaw < 0 || fromRaw > varLen || count > (varLen - fromRaw) / size)
                    throw new DatFormatException($"{table.Name}: array {c.Name ?? $"@{columnAt}"} (count={count}, offset={fromRaw}) exceeds variable section ({varLen} bytes)");
                int from = (int)fromRaw, byteCount = (int)(count * size);
                long to = heap.Length;
                heap.Write(file, fixedEnd + from, byteCount);
                if (c.Type == DatColumnType.String)
                    for (int k = 0; k < count; k++)
                    {
                        long copy = Put(heap, StringAt(file, fixedEnd + from + k * size));
                        BinaryPrimitives.WriteInt64LittleEndian(heap.GetBuffer().AsSpan((int)to + k * size), copy);
                    }
                BinaryPrimitives.WriteInt64LittleEndian(added.AsSpan(cell + 8), to);
            }
            BinaryPrimitives.WriteInt64LittleEndian(added.AsSpan(rowAt + idAt), Put(heap, area.Id));
            BinaryPrimitives.WriteInt64LittleEndian(added.AsSpan(rowAt + nameAt), Put(heap, area.Name));
            BinaryPrimitives.WriteUInt16LittleEndian(added.AsSpan(rowAt + hashAt), area.Hash16);
            foreach (var (name, value) in area.Overrides)
            {
                if (ReservedOverrides.Contains(name))
                    throw Bad(area, $"override {name} may not set {name}");
                if (!named.TryGetValue(name, out var o) || o.Column.IsArray || o.Column.IsInterval)
                    throw Bad(area, $"override {name} is not a {table.Name} column of one value");
                if (!Override(added.AsSpan(rowAt + o.At), o.Column.Type, value, heap))
                    throw Bad(area, $"override {name} is not a {o.Column.Type.ToString().ToLowerInvariant()}");
            }
            allIds.Add(area.Id);
        }

        var result = new byte[fixedEnd + added.Length + heap.Length];
        BinaryPrimitives.WriteInt32LittleEndian(result, rows + areas.Count);
        file.AsSpan(4, dat.FixedLength).CopyTo(result.AsSpan(4));
        added.CopyTo(result.AsSpan(fixedEnd));
        heap.GetBuffer().AsSpan(0, (int)heap.Length).CopyTo(result.AsSpan(fixedEnd + added.Length));
        return result;

        int Fixed(int r) => 4 + r * stride;
        int Column(string name, DatColumnType type) =>
            named.TryGetValue(name, out var o) && o.Column.Type == type && !o.Column.IsArray ? o.At
                : throw new DatFormatException($"{table.Name} has no {type} column {name}");
        // The string a cell of the file at pos points to (an offset into the variable section).
        string StringAt(byte[] data, int pos)
        {
            long offset = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(pos));
            if (offset < 0 || offset > int.MaxValue)
                throw new DatFormatException($"{table.Name}: string offset {offset} out of variable bounds ({dat.VariableLength})");
            return dat.ReadString((int)offset);
        }
    }

    // A UTF-16 string and its terminator at the end of the variable section; its offset.
    static long Put(MemoryStream heap, string s)
    {
        if ((heap.Length & 1) != 0) heap.WriteByte(0);
        long pos = heap.Length;
        heap.Write(Encoding.Unicode.GetBytes(s));
        heap.Write([0, 0, 0, 0]);
        return pos;
    }

    static bool Override(Span<byte> cell, DatColumnType type, JsonElement v, MemoryStream heap)
    {
        bool number = v.ValueKind == JsonValueKind.Number;
        switch (type)
        {
            case DatColumnType.Bool when v.ValueKind is JsonValueKind.True or JsonValueKind.False: cell[0] = v.GetBoolean() ? (byte)1 : (byte)0; return true;
            case DatColumnType.I16 when number && v.TryGetInt16(out short x): BinaryPrimitives.WriteInt16LittleEndian(cell, x); return true;
            case DatColumnType.U16 when number && v.TryGetUInt16(out ushort x): BinaryPrimitives.WriteUInt16LittleEndian(cell, x); return true;
            case DatColumnType.I32 when number && v.TryGetInt32(out int x): BinaryPrimitives.WriteInt32LittleEndian(cell, x); return true;
            case DatColumnType.U32 when number && v.TryGetUInt32(out uint x): BinaryPrimitives.WriteUInt32LittleEndian(cell, x); return true;
            case DatColumnType.F32 when number && v.TryGetSingle(out float x) && float.IsFinite(x): BinaryPrimitives.WriteSingleLittleEndian(cell, x); return true;
            case DatColumnType.String when v.ValueKind == JsonValueKind.String: BinaryPrimitives.WriteInt64LittleEndian(cell, Put(heap, v.GetString()!)); return true;
            default: return false;
        }
    }

    /// <summary>Throws unless each mod area of client.db (<paramref name="rows"/>: Id, <c>_row</c>) has the same row index in
    /// <paramref name="worldAreas"/> (the level generator's, mods applied): a mod's own WorldAreas file or client SQL rows
    /// after the game's would set them apart, and the client then names another area by that index.</summary>
    public static void CheckRows(IReadOnlyDictionary<string, long> rows, byte[] worldAreas)
    {
        var dat = new Terrain.Generation.RawDat(worldAreas);
        foreach (var (id, row) in rows)
            if (dat.Find(r => dat.String(r, 0) == id) is var at && at != row)
                throw new InvalidDataException($"mod area {id} is row {row} of client.db's WorldAreas but {(at < 0 ? "not" : $"row {at}")} in the game files'");
    }

    static InvalidDataException Bad(ModArea area, string why) => new($"{area.Mod}: area {area.Id}: {why}");
}

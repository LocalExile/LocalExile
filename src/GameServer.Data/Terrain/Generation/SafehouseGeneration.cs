using GameServer.Core;

namespace GameServer.Data.Terrain.Generation;

/// <summary>The BetrayalSafehousePlugin constructor (0x141d92810 → 0x141f2ff30) copies eight bytes per
/// target followed by a u32. OnCreateDungeonGraph (0x141f30020) reads byte +2 of each record and uses
/// BetrayalTargets +0x59 as the room file and the source of its graph tag.</summary>
public sealed class SafehouseGeneration(TerrainCache files, byte[] state)
{
    public const string PluginId = "BetrayalSafehousePlugin";
    // Each of the four safehouse graphs has one leader node and four other target nodes.
    public const int Capacity = 5;
    readonly Dictionary<int, List<string>> rooms = [];

    public static bool Valid(ReadOnlySpan<byte> bytes) =>
        bytes.Length is >= 12 and <= 8 * Capacity + 4 && (bytes.Length - 4) % 8 == 0;

    public static byte[] Encode(ReadOnlySpan<byte> targets)
    {
        if (targets.Length is < 1 or > Capacity) throw new ArgumentOutOfRangeException(nameof(targets));
        var bytes = new byte[8 * targets.Length + 4];
        for (int i = 0; i < targets.Length; i++) bytes[i * 8 + 2] = targets[i];
        return bytes;
    }

    internal string? Select(int record, int slot)
    {
        if (slot >= (state.Length - 4) / 8) return null;
        int row = state[slot * 8 + 2];
        // The levelgen tool reads the archive directly. Packaged servers have the table in client.db.
        string? path = null;
        if (ClientTables.TableOrNull("BetrayalTargets") is { } targets)
            path = targets.Row(row)?.TextOrNull("Safehouse_ARMFile");
        else if (files.Raw("Data/BetrayalTargets.datc64") is { } data)
        {
            var table = new RawDat(data);
            if (row < table.Count) path = table.String(row, 0x59);
        }
        if (string.IsNullOrEmpty(path)) return null;
        var room = files.Room(path) ?? throw new FileNotFoundException(path);
        if (!rooms.TryGetValue(record, out var paths)) rooms[record] = paths = [];
        paths.Add(path);
        return room.Tag;
    }

    internal void Inject(DungeonRoomSet set, int record)
    {
        if (!rooms.TryGetValue(record, out var paths)) return;
        foreach (string path in paths)
            if (DungeonRoomSet.Parse(files, path, 1, 255) is { } room) set.All.Add(room);
    }
}

using System.Text.Json;

namespace GameServer.Core.World;

/// <summary>
/// The waypoint areas in the order of the client's waypoint bitset (S→C 0x4c, Agents/docs/protocol/16-waypoints.md):
/// the WorldAreas rows with <c>HasWaypoint</c> whose column at row +0x1e4 (<c>__col51</c> in the WorldAreas table:
/// 1 town, 2 area, 11 the Labyrinth's Aspirants' Plaza) is 1, 2, 5 or 11, in table order (0x141fe37b0 counts them the
/// same way, up to 150). 3.29.3b and 3.29.3c have 90, from Lioneye's Watch (bit 0) to Aspirants' Plaza (bit 89).
/// <para>AccessFlags: the QuestFlags rows of the row's list at +0x54 (<c>EndQuestFlags</c> in the extracted table, a name
/// that does not fit): the World panel shows the area's pin only when the player has all of them (0x14077ecf0), e.g.
/// a1q1-KilledHillock for Lioneye's Watch and The Coast, a1q4-PlacedGlyphs for The Submerged Passage.</para>
/// </summary>
public sealed class WorldAreaWaypoints
{
    public sealed record Entry(string Id, string Name, ushort Hash16, bool IsTown, IReadOnlyList<int>? AccessFlags = null);

    /// <summary>Row +0x1e4 values that count (0x826 = bits 1, 2, 5, 11).</summary>
    static readonly int[] Kinds = [1, 2, 5, 11];

    public const int MaxWaypoints = 150;

    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>Every area that is a town (WorldAreas <c>IsTown</c>), by HASH16. <see cref="Entries"/> holds only the rows
    /// with a waypoint, so a town without one (Oriath, <c>2_11_town</c>) is not in it: whether an area is a town is asked
    /// here, never of the waypoint list.</summary>
    public IReadOnlySet<ushort> Towns { get; }

    readonly IReadOnlyDictionary<ushort, ushort> _parentTowns;

    public WorldAreaWaypoints(IReadOnlyList<Entry> entries) : this(entries, new HashSet<ushort>(), new Dictionary<ushort, ushort>()) { }

    public WorldAreaWaypoints(IReadOnlyList<Entry> entries, IReadOnlySet<ushort> towns)
        : this(entries, towns, new Dictionary<ushort, ushort>()) { }

    public WorldAreaWaypoints(IReadOnlyList<Entry> entries, IReadOnlySet<ushort> towns, IReadOnlyDictionary<ushort, ushort> parentTowns)
    {
        Entries = entries;
        Towns = towns;
        _parentTowns = parentTowns;
    }

    /// <summary>Whether the area is a town (WorldAreas <c>IsTown</c>), whether or not it has a waypoint.</summary>
    public bool IsTown(ushort hash16) => Towns.Contains(hash16);

    /// <summary>The area's parent town (WorldAreas <c>ParentTown_WorldAreasKey</c>) by HASH16, or null when the area has none.</summary>
    public ushort? ParentTown(ushort areaHash) =>
        _parentTowns.TryGetValue(areaHash, out ushort town) ? town : null;

    /// <summary>The bit of an area's waypoint, or null when the area has none.</summary>
    public int? BitOf(ushort hash16)
    {
        for (int i = 0; i < Entries.Count; i++) if (Entries[i].Hash16 == hash16) return i;
        return null;
    }

    public Entry? Find(ushort hash16) => BitOf(hash16) is int i ? Entries[i] : null;

    public Entry? FindById(string id) => Entries.FirstOrDefault(e => e.Id == id);

    /// <summary>Loads the order from the WorldAreas table; empty without it or when a column is missing.</summary>
    public static WorldAreaWaypoints Load(ClientTable? worldAreas)
    {
        if (worldAreas is null) return new([]);
        try
        {
            var entries = new List<Entry>();
            var towns = new HashSet<ushort>();
            var parentTowns = new Dictionary<ushort, ushort>();
            foreach (var r in worldAreas)
            {
                ushort hash = (ushort)r.Int("HASH16");
                if (r.Bool("IsTown")) towns.Add(hash);
                if (r.IntOrNull("ParentTown_WorldAreasKey") is int parentRow && parentRow >= 0 && parentRow < worldAreas.Count
                    && worldAreas[parentRow].IntOrNull("HASH16") is int parentHash and > 0 and <= ushort.MaxValue)
                    parentTowns.TryAdd(hash, (ushort)parentHash);
                if (entries.Count == MaxWaypoints) continue;
                if (!r.Bool("HasWaypoint")) continue;
                if (r.IntOrNull("__col51") is not { } kind || !Kinds.Contains(kind)) continue;
                entries.Add(new(r.Text("Id")!, r.Text("Name") ?? "", hash, r.Bool("IsTown"), r.Ints("EndQuestFlags")));
            }
            return new(entries, towns, parentTowns);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or InvalidCastException)
        {
            return new([]);
        }
    }
}

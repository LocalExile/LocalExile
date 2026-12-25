using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>Loot from the ground carries Dredge until the Bathysphere or a capsule secures it.
/// The header flags keep it separate from other stacks and follow it through inventory moves and saves.</summary>
internal static class DeepwaterDredge
{
    // Saves created before Dredge flags were persisted stored the IDs separately.
    const string Key = "deepwater-dredge";
    /// <summary>Item header flags bit 1 (contraband, +0x29) and bit 2 (the Deepwater marker, +0x2a).</summary>
    public const ushort DredgeFlags = 0x0006;

    public static bool Dredged(Item item) => (item.HeaderFlags & DredgeFlags) == DredgeFlags;

    static HashSet<uint> Parse(string? text) =>
        [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ? id : 0).Where(id => id != 0)];

    static IReadOnlySet<uint> Ids(Player player) => Parse(WorldOf(player).CharacterData.Get(Key));

    static void Change(Player player, Action<HashSet<uint>> change) =>
        WorldOf(player).CharacterData.Change(Key, old =>
        {
            var ids = Parse(old);
            change(ids);
            return string.Join(',', ids.Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));
        });

    // Offered items are not in RowOf; an end of the run takes them back so cleanup covers them too.
    static (byte Row, InventoryItem Stack)? Locate(PlayerInventories items, uint id)
    {
        if (items.IsOffered(id))
        {
            foreach (var offered in items.OfferedInPlace())
                if (offered.Item.Id == id) return offered;
            return null;
        }
        if (items.RowOf(id) is { } row)
        {
            if (items.Items(row).FirstOrDefault(i => i.Id == id) is { } found) return (row, found);
        }
        if (items.Items(PlayerInventories.Cursor).FirstOrDefault(i => i.Id == id) is { } cursor)
            return (PlayerInventories.Cursor, cursor);
        return null;
    }

    static async Task Unmark(Player player, IEnumerable<uint> ids, bool live)
    {
        var items = ItemsOf(player);
        var changed = new Dictionary<byte, List<InventoryItem>>();
        foreach (uint id in ids)
        {
            if (Locate(items, id) is not { } found || !Dredged(found.Stack.Item)) continue;
            var row = found.Row;
            if (items.IsOffered(id))
            {
                if (items.TakeBack(id) is not { } back) continue;
                row = back.Row;
            }
            if (items.Change(row, id, i => i with { HeaderFlags = (ushort)(i.HeaderFlags & ~DredgeFlags) }) is { } now)
                (changed.TryGetValue(row, out var l) ? l : changed[row] = []).Add(now);
        }
        if (!live) return;
        foreach (var (row, list) in changed)
        {
            try
            {
                await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                    items.NextRevision(row), [.. list.Select(i => i.Id)], list),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: "
                    + $"{list.Count} items no longer Dredge (header flags 0x{DredgeFlags:x4})");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets
                .SocketException)
            {
                break;
            }
        }
    }

    /// <summary>A Bathysphere end: what the player carries is theirs, and unmarked.</summary>
    public static async Task Clear(IModuleContext module, Player player)
    {
        var held = HeldIds(player);
        if (held.Count == 0) return;
        Change(player, ids => ids.Clear());
        await Unmark(player, held, live: !player.Closed && !player.LeavingArea);
        module.Log($"{CharacterName(player)}: Dredge cleared (the Bathysphere)");
    }

    /// <summary>Items sent through a capsule are no longer Dredge.</summary>
    public static void Untrack(Player player, IReadOnlyCollection<uint> sent) => Untrack(CharacterName(player), sent);

    public static void Untrack(string character, IReadOnlyCollection<uint> sent)
    {
        if (sent.Count == 0) return;
        CharacterSaves.ChangeModuleData(character, Key, old =>
        {
            var ids = Parse(old);
            if (!ids.Overlaps(sent)) return null;
            ids.ExceptWith(sent);
            return string.Join(',', ids.Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));
        });
    }

    /// <summary>Any end but a ride up (the Bathysphere, or the backup capsule, G): a death, drowning, a portal, a waypoint,
    /// a logout, or a crash found at the next entry. The Dredge items are removed from every inventory and the list is
    /// cleared. <paramref name="live"/> sends the inventories' changes (a leaving player gets them with
    /// its next area).</summary>
    public static async Task Remove(IModuleContext module, Player player, bool live, string why)
    {
        var ids = HeldIds(player);
        if (ids.Count == 0) return;
        var items = ItemsOf(player);
        var removed = new Dictionary<byte, List<uint>>();
        foreach (uint id in ids)
        {
            if (Locate(items, id) is not { } found) continue;
            var row = found.Row;
            if (items.IsOffered(id))
            {
                if (items.TakeBack(id) is not { } back) continue;
                row = back.Row;
            }
            if (items.Remove(row, id) is null) continue;
            (removed.TryGetValue(row, out var l) ? l : removed[row] = []).Add(id);
        }
        Change(player, set => set.Clear());
        module.Log($"{CharacterName(player)}: Dredge lost ({why}): {removed.Values.Sum(l => l.Count)} of {ids.Count} items removed"
            + (removed.Count > 0 ? $" from rows {string.Join(", ", removed.Keys)}" : ""));
        if (!live) return;
        foreach (var (row, list) in removed)
        {
            try
            {
                await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                    items.NextRevision(row), list, []),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: {list.Count} Dredge items lost");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets
                .SocketException)
            {
                break;
            }
        }
    }

    static HashSet<uint> HeldIds(Player player)
    {
        var target = new HashSet<uint>(Ids(player));
        var items = ItemsOf(player);
        foreach (byte row in (ReadOnlySpan<byte>)[PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor, DeepwaterExtraction.CapsuleRow])
            foreach (var it in items.Items(row))
                if (Dredged(it.Item)) target.Add(it.Id);
        return target;
    }
}

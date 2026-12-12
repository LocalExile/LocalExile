using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>Contraband (ClientStrings 313 ItemPopupStolen, 5318 ItemPopupStolenAdvancedDescription): every item that
/// drops in a Heist contract carries header flag bit 1 (+0x29) alone, which the client shows as "Contraband" with the
/// Heist description (0x1416c37e8; bit 2 with it is Deepwater's Dredge) and keeps out of every inventory but the
/// main/expanded ones (0x141d65f80). The server refuses the same, plus using it (currency, socketing, 0x58 use).
/// <para>The mark comes off every contraband item the character holds when they leave through the extraction portal
/// once the contract paid out its target (the user's rule). A death in the contract, or leaving it any other way
/// (logout included), loses the contraband (5318: "dropped"; here removed, not put on the ground). Leaving through the
/// extraction portal without the target keeps the items contraband (the user's rule; retail clears them: open
/// question). Header flags are not saved, so the ids of contraband carried out of a contract are kept in the
/// character's save (<see cref="Key"/>) and marked again at the next area entry.</para></summary>
internal static class HeistContraband
{
    /// <summary>The character save's key: the ids of contraband carried out of a contract, comma-separated.</summary>
    public const string Key = "heist-contraband";
    /// <summary>Item header flags bit 1 (+0x29) without bit 2 (+0x2a, Deepwater's Dredge marker).</summary>
    public const ushort Flag = 0x0002;
    const ushort FlagMask = 0x0006;

    static readonly byte[] Rows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor];
    // Set by the extraction portal for the PlayerLeaving that follows it.
    static readonly ConditionalWeakTable<Player, object> Extracting = new();
    static IModuleContext? _module;

    public static bool Contraband(Item item) => (item.HeaderFlags & FlagMask) == Flag;

    public static void Register(IModuleContext module)
    {
        _module = module;
        string id = module.Manifest.Id;
        GameEvents.GroundItemPreparing.Add(id, (player, item) =>
            HeistTrip.Current(player) is not null && ItemsFor(player).ByHash(item.TypeHash)?.Class != ItemDrops.GoldClass
                ? item with { HeaderFlags = (ushort)(item.HeaderFlags | Flag) } : item);
        GameEvents.InventoryRefusal.Add(id, (_, row, item) =>
            Contraband(item) && Array.IndexOf(Rows, row) < 0 ? "Heist contraband stays in the main inventory" : null);
        GameEvents.CurrencyRefusal.Add(id, (_, target, _) => Contraband(target) ? "the target is Heist contraband" : null);
        GameEvents.ItemUseRefusal.Add(id, (_, item) => Contraband(item) ? "Heist contraband" : null);
        GameEvents.PlayerDied.Add(id, async (player, _) =>
        {
            if (HeistTrip.Current(player) is not null) await Remove(module, player, live: true, "died in the contract");
        });
        GameEvents.PlayerLeaving.Add(id, async (player, why) =>
        {
            bool extracting = Extracting.TryGetValue(player, out _);
            Extracting.Remove(player);
            if (extracting || HeistTrip.Current(player) is null) return;
            if (player.LeavingArea && player.PendingTransfer is { New: false } transfer && transfer.Area == player.Layout.Hash
                && (transfer.Instance == player.InstanceNumber || transfer.Instance == 0)) return;
            await Remove(module, player, live: !player.Closed && !player.LeavingArea, $"left the contract ({why})");
        });
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            var ids = Ids(player);
            if (ids.Count > 0) await Mark(player, ids, on: true, live: true);
        });
    }

    /// <summary>The extraction portal, after <see cref="HeistWingEncounter.Leave"/> paid the target out
    /// (<see cref="HeistWingEncounter.Escaped"/>, the owner's or an earlier party member's): every contraband
    /// item the character holds is theirs; without it, the contraband is kept, its ids saved for the next login.</summary>
    public static async Task Extracted(Player player, bool withTarget)
    {
        if (HeistTrip.Current(player) is null) return;
        Extracting.AddOrUpdate(player, Key);
        var held = new HashSet<uint>(Ids(player));
        CollectFlagged(player, held);
        if (withTarget)
        {
            if (held.Count == 0) return;
            Change(player, ids => ids.Clear());
            await Mark(player, held, on: false, live: !player.Closed && !player.LeavingArea);
            _module?.Log($"{CharacterName(player)}: Heist contraband cleared, {held.Count} items (escaped with the target)");
            return;
        }
        if (held.Count == 0) return;
        Change(player, ids => ids.UnionWith(held));
        _module?.Log($"{CharacterName(player)}: left the contract without the target, {held.Count} items stay contraband");
    }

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

    static byte? RowOf(PlayerInventories items, uint id) =>
        items.RowOf(id) ?? (items.Items(PlayerInventories.Cursor).Any(i => i.Id == id) ? PlayerInventories.Cursor : null);

    /// <summary>Sets or clears <see cref="Flag"/> on these items wherever the player holds them; <paramref name="live"/>
    /// re-sends each changed row as one 0xbf removing and re-adding the same ids.</summary>
    static async Task Mark(Player player, IEnumerable<uint> ids, bool on, bool live)
    {
        var items = ItemsOf(player);
        var changed = new Dictionary<byte, List<InventoryItem>>();
        foreach (uint id in ids)
        {
            if (RowOf(items, id) is not { } r || items.Items(r).FirstOrDefault(i => i.Id == id) is not { } it || Contraband(it.Item) == on) continue;
            if (items.Change(r, id, i => i with { HeaderFlags = (ushort)(on ? i.HeaderFlags | Flag : i.HeaderFlags & ~Flag) }) is { } now)
                (changed.TryGetValue(r, out var l) ? l : changed[r] = []).Add(now);
        }
        if (!live) return;
        foreach (var (row, list) in changed)
            await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [.. list.Select(i => i.Id)], list),
                $"0x00bf inventory {PlayerInventories.InventoryId(row)}: {list.Count} items {(on ? "marked" : "no longer")} Heist contraband");
    }

    /// <summary>A death in the contract or leaving it but by the extraction portal: the contraband is lost.</summary>
    static async Task Remove(IModuleContext module, Player player, bool live, string why)
    {
        var ids = new HashSet<uint>(Ids(player));
        CollectFlagged(player, ids);
        if (ids.Count == 0) return;
        var items = ItemsOf(player);
        var removed = new Dictionary<byte, List<uint>>();
        foreach (uint id in ids)
        {
            if (RowOf(items, id) is not { } r || items.Items(r).FirstOrDefault(i => i.Id == id) is not { } it || !Contraband(it.Item)
                || items.Remove(r, id) is null) continue;
            (removed.TryGetValue(r, out var l) ? l : removed[r] = []).Add(id);
        }
        Change(player, set => set.Clear());
        module.Log($"{CharacterName(player)}: Heist contraband lost ({why}): {removed.Values.Sum(l => l.Count)} items");
        if (!live) return;
        foreach (var (row, list) in removed)
            await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), list, []),
                $"0x00bf inventory {PlayerInventories.InventoryId(row)}: {list.Count} Heist contraband items lost");
    }

    // Every item carrying the mark in the rows it may be in (a stack split off a contraband stack has a new id).
    static void CollectFlagged(Player player, HashSet<uint> target)
    {
        var items = ItemsOf(player);
        foreach (byte row in Rows)
            foreach (var it in items.Items(row))
                if (Contraband(it.Item)) target.Add(it.Id);
    }
}

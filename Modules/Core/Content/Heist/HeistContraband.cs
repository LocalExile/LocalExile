using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>Contraband (ClientStrings 313 ItemPopupStolen, 5318 ItemPopupStolenAdvancedDescription): every item that
/// drops in a Heist contract carries header flag bit 1 (+0x29) alone, which the client shows as "Contraband" with the
/// Heist description (0x1416c37e8; bit 2 with it is Deepwater's Dredge) and keeps out of every inventory but the
/// main/expanded ones (0x141d65f80). The server refuses the same, plus using it (currency, socketing, 0x58 use).
/// <para>5318: "Contraband is dropped if you die or leave a Heist in any way other than an Extraction Point." Leaving
/// through the extraction portal, with or without the target, clears the mark on everything the character carries; a
/// death in the contract, or leaving it any other way (logout, disconnect), drops their contraband where they are, still
/// contraband, for anyone to pick up. Header flags are not saved: no contraband outlives its contract, so none needs a
/// record in the save.</para></summary>
internal static class HeistContraband
{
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
            if (HeistTrip.Current(player) is not null) await Drop(player, live: true, "died in the contract");
        });
        GameEvents.PlayerLeaving.Add(id, async (player, why) =>
        {
            bool extracting = Extracting.TryGetValue(player, out _);
            Extracting.Remove(player);
            if (extracting || HeistTrip.Current(player) is null) return;
            if (player.LeavingArea && player.PendingTransfer is { New: false } transfer && transfer.Area == player.Layout.Hash
                && (transfer.Instance == player.InstanceNumber || transfer.Instance == 0)) return;
            await Drop(player, live: !player.Closed && !player.LeavingArea, $"left the contract ({why})");
        });
    }

    /// <summary>The extraction portal: every contraband item the character carries is theirs now.</summary>
    public static async Task Extracted(Player player)
    {
        if (HeistTrip.Current(player) is null) return;
        Extracting.AddOrUpdate(player, _module!);
        var items = ItemsOf(player);
        bool live = !player.Closed && !player.LeavingArea;
        int count = 0;
        foreach (byte row in Rows)
        {
            List<InventoryItem> changed = [];
            foreach (var it in items.Items(row).Where(i => Contraband(i.Item)).ToList())
                if (items.Change(row, it.Id, i => i with { HeaderFlags = (ushort)(i.HeaderFlags & ~Flag) }) is { } now) changed.Add(now);
            if (changed.Count == 0) continue;
            count += changed.Count;
            if (live)
                await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [.. changed.Select(i => i.Id)], changed),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: {changed.Count} items no longer Heist contraband");
        }
        if (count > 0) _module?.Log($"{CharacterName(player)}: extracted, {count} Heist contraband items are theirs");
    }

    /// <summary>A death in the contract, or leaving it but by the extraction portal: the contraband falls around the
    /// character, still contraband, into the instance's ground (shown to whoever is in the area, kept for later entrants).</summary>
    static async Task Drop(Player player, bool live, string why)
    {
        var items = ItemsOf(player);
        var at = player.Walk.Position(AreaTime(player));
        var rng = Random.Shared;
        int count = 0;
        foreach (byte row in Rows)
        {
            List<uint> removed = [];
            foreach (var it in items.Items(row).Where(i => Contraband(i.Item)).ToList())
            {
                if (items.Remove(row, it.Id) is null) continue;
                removed.Add(it.Id);
                var (x, y) = ScatterDropPosition(player, at, rng);
                var ground = new WorldItemObject(x, y, it.Item) { PlayerDropped = true };
                uint id = player.Instance.Ground.Add(ground, player, shared: QuestFlagsOf(player, it.Item) is null);
                await SendGroundItem(player, id, ground, $"0x02bb Heist contraband 0x{id:x} dropped at ({x}, {y})", justDropped: true);
            }
            if (removed.Count == 0) continue;
            count += removed.Count;
            if (live)
                await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), removed, []),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: {removed.Count} Heist contraband items dropped");
        }
        if (count > 0) _module?.Log($"{CharacterName(player)}: {why}, {count} Heist contraband items dropped");
    }
}

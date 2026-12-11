using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

// The Essence stash tab's Upgrade button. In upgrade mode a click on an essence stack sends C→S 0x01d8 (10 bytes:
// u16 id, u32 inventory id, u32 item id; sender 0x140302ae0, cursor mode 8) instead of a pick-up. Every 3 essences of
// the stack become 1 of the next tier, as the vendor recipe does; what is left over stays. The client also sends it
// for stacks of 1-2 and for max-tier essences (seen live), so the server refuses those.
public static partial class Game
{
    public const ushort EssenceStashUpgradeId = 0x01d8;
    const int EssenceStashUpgradeLength = 10;

    static Dictionary<int, int>? _essenceNextTier;

    // Essence base row → next tier's base row, for the upgradable slots of EssenceStashTabLayout only.
    static Dictionary<int, int> EssenceNextTier()
    {
        if (_essenceNextTier is { } known) return known;
        var next = new Dictionary<int, int>();
        if (ClientTables.Has("Essences") && ClientTables.Has("EssenceStashTabLayout"))
        {
            var essences = ClientTables.Table("Essences");
            var byTypeLevel = new Dictionary<(int Type, int Level), int>();
            foreach (var e in essences)
                byTypeLevel.TryAdd((e.Int("EssenceTypeKey"), e.Int("Level")), e.Int("BaseItemTypesKey"));
            var upgradable = ClientTables.Table("EssenceStashTabLayout")
                .Where(r => r.Bool("IsUpgradableEssenceSlot") && r.IntOrNull("StoredItem") is not null)
                .Select(r => r.Int("StoredItem")).ToHashSet();
            foreach (var e in essences)
                if (upgradable.Contains(e.Int("BaseItemTypesKey"))
                    && byTypeLevel.TryGetValue((e.Int("EssenceTypeKey"), e.Int("Level") + 1), out int higher))
                    next.TryAdd(e.Int("BaseItemTypesKey"), higher);
        }
        return _essenceNextTier = next;
    }

    /// <summary>GameEvents.Packet(0x01d8): an Upgrade-mode click on an essence stack in the open personal stash.</summary>
    public static async Task<bool> UpgradeEssenceInStash(Player player, byte[] message)
    {
        string hex = Convert.ToHexString(message);
        if (message.Length != EssenceStashUpgradeLength) return false;
        var reader = new GameServer.Core.Protocol.Login.LoginReader(message.AsSpan(2));
        uint inventoryId = reader.U32(), itemId = reader.U32();
        void Log(string text) =>
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01d8 essence upgrade inventory {inventoryId} item {itemId} ({hex}): {text}");
        // Only the personal stash: the guild stash's rights for this are not known.
        if (!player.StashOpen || player.GuildStashOpen || player.TradeStashOpen || player.Closed || player.LeavingArea)
        {
            Log("refused (no personal stash open)");
            return true;
        }
        var stash = PersonalStashOf(player);
        if (stash.TabOf(inventoryId) is not int tab || !stash.IsShownTab(tab) || stash.TabType(tab) != StashRules.Essence
            || stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId) is not { } stack)
        {
            Log("refused (not an essence stack in a shown Essence tab)");
            return true;
        }
        var items = ItemsFor(player);
        if (items.ByHash(stack.Item.TypeHash) is not { } from || !EssenceNextTier().TryGetValue(from.Row, out int nextRow)
            || items.Row(nextRow) is not { Supported: true } to)
        {
            Log($"refused (type 0x{stack.Item.TypeHash:x8} has no next tier)");
            return true;
        }
        int upgrades = stack.Item.StackSize / 3;
        if (upgrades == 0)
        {
            Log($"refused (stack of {stack.Item.StackSize})");
            return true;
        }
        // Take the essences first, then put the higher tier in; what does not fit goes back as the lower tier.
        int spent = upgrades * 3;
        var left = spent < stack.Item.StackSize ? stash.Shrink(tab, itemId, spent) : null;
        if (left is null && (spent < stack.Item.StackSize || stash.Take(tab, itemId) is null))
        {
            Log("refused (the stack changed)");
            return true;
        }
        var gone = new List<uint> { itemId };
        var now = new List<InventoryItem>();
        if (left is not null) now.Add(left);
        var upgraded = stash.AddStacked(tab, ItemCatalog.Create(to) with { StackSize = (ushort)upgrades }, ShapeOf, out string why);
        int placed = upgraded is null ? 0 : upgrades - upgraded.Left;
        if (upgraded is not null)
        {
            gone.AddRange(upgraded.Changed.Select(i => i.Id));
            now.AddRange(upgraded.Changed);
            now.AddRange(upgraded.Added);
        }
        if (placed < upgrades)
        {
            // Give back the essences whose upgrade had no room.
            var back = stash.AddStacked(tab, stack.Item with { StackSize = (ushort)((upgrades - placed) * 3) }, ShapeOf, out _);
            if (back is not null)
            {
                gone.AddRange(back.Changed.Select(i => i.Id));
                now.RemoveAll(i => back.Changed.Any(c => c.Id == i.Id));
                now.AddRange(back.Changed);
                now.AddRange(back.Added);
            }
            Log($"only {placed} of {upgrades} upgraded ({why}), {(upgrades - placed) * 3} put back" + (back is { Left: > 0 } ? $", {back.Left} lost" : ""));
        }
        await SendTabChange(player, stash, tab, [.. gone.Distinct()], now, $"0x00bf stash tab {tab}: {spent} {from.Name} -> {placed} {to.Name}");
        if (placed > 0) Log($"{placed * 3} {from.Name} -> {placed} {to.Name}");
        return true;
    }
}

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
        if (!player.StashOpen || player.GuildStashOpen || player.TradeStashOpen || player.Closed || player.LeavingArea || player.PlayerLife == 0)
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
        var higher = ItemCatalog.Create(to) with { StackSize = (ushort)upgrades };
        if (UpgradeEssenceStack(stash, tab, stack, higher) is not { } change)
        {
            Log("refused (no room or the stack changed)");
            return true;
        }
        var gone = new List<uint> { itemId };
        gone.AddRange(change.Result.Changed.Select(i => i.Id));
        var now = new List<InventoryItem>();
        if (change.Left is not null) now.Add(change.Left);
        now.AddRange(change.Result.Changed);
        now.AddRange(change.Result.Added);
        string summary = $"{change.Spent} {from.Name} -> {change.Spent / 3} {to.Name}";
        await SendTabChange(player, stash, tab, gone, now, $"0x00bf stash tab {tab}: {summary}");
        Log(summary);
        return true;
    }

    sealed record EssenceUpgrade(int Spent, InventoryItem? Left, AccountStash.Stacking Result);

    // A refund cannot always fit in the tab (e.g. a source in the crafting slot). Place the output first,
    // then charge only for what fit, in the same transaction as the placement.
    static EssenceUpgrade? UpgradeEssenceStack(AccountStash stash, int tab, InventoryItem source, Item higher) =>
        Saves.Atomically(() =>
        {
            if (!stash.IsShownTab(tab) || stash.TabType(tab) != StashRules.Essence
                || !stash.Inventory(tab).Items.Contains(source)
                || stash.AddStacked(tab, higher, ShapeOf, out _) is not { Any: true } result) return null;

            int spent = 3 * (higher.StackSize - result.Left);
            InventoryItem? left = null;
            if (spent == source.Item.StackSize)
            {
                if (stash.TakeMatching(tab, source.Id, (_, current) => current == source) is null)
                    throw new InvalidOperationException("Essence stack changed during upgrade");
            }
            else
            {
                left = stash.Shrink(tab, source.Id, spent);
                if (left is null || left.Item.TypeHash != source.Item.TypeHash || left.Item.StackSize != source.Item.StackSize - spent)
                    throw new InvalidOperationException("Essence stack changed during upgrade");
            }
            return new EssenceUpgrade(spent, left, result);
        });
}

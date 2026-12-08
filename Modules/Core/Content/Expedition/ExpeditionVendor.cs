using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition NPC services for Tujen (Haggle), Gwennen (Gamble), Rog (Deal), and Dannig (Exchange):
/// opens native vendor inventory windows priced in each faction's Expedition Artifacts, spends artifacts directly from
/// the Expedition Locker (<c>ExpeditionStorage1</c>, row 69), inventory, or stash, and supports stock refresh using
/// Exotic Coinage / Astragali / Scrap Metal / Burial Medallions (C→S 0x00da or <c>/expedition_refresh</c>).
/// </summary>
public static class ExpeditionVendor
{
    public enum VendorKind { Gwennen = 0, Tujen = 1, Rog = 2, Dannig = 3 }

    sealed class ActiveVendorShop(VendorKind kind, uint npcObject, SpawnedNpc npc, uint tabId,
        Dictionary<uint, InventoryItem> offers, Dictionary<uint, bool> gambleFlags)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public VendorKind Kind { get; } = kind;
        public uint NpcObject { get; } = npcObject;
        public SpawnedNpc Npc { get; } = npc;
        public uint TabId { get; } = tabId;
        public Dictionary<uint, InventoryItem> Offers { get; } = offers;
        public Dictionary<uint, bool> GambleFlags { get; } = gambleFlags;
        public uint Revision;
    }

    static readonly ConditionalWeakTable<Player, StrongBox<ActiveVendorShop?>> ActiveShops = new();
    static readonly ConditionalWeakTable<AccountStash, Dictionary<VendorKind, List<Item>>> StockCache = new();
    const uint ShopTabId = NpcShops.FirstTabId + 0x20;

    public static void ClearAll() => ActiveShops.Clear();

    public static VendorKind? KindOf(string npcId) => npcId switch
    {
        "Metadata/NPC/League/Expedition/Gambler" or "Metadata/NPC/League/Expedition/GamblerHideout"
            or "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionGwennen_" => VendorKind.Gwennen,
        "Metadata/NPC/League/Expedition/Haggler" or "Metadata/NPC/League/Expedition/HagglerHideout"
            or "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionTujen" => VendorKind.Tujen,
        "Metadata/NPC/League/Expedition/Dealer" or "Metadata/NPC/League/Expedition/DealerHideout"
            or "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionRog" => VendorKind.Rog,
        "Metadata/NPC/League/Expedition/Saga" or "Metadata/NPC/League/Expedition/SagaHideout"
            or "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionDannig" => VendorKind.Dannig,
        _ => null,
    };

    public static bool HasActiveShop(Player player) =>
        ActiveShops.TryGetValue(player, out var box) && box.Value is not null;

    public static void Clear(Player player)
    {
        if (ActiveShops.TryGetValue(player, out var box)) box.Value = null;
    }

    static string TabTitle(VendorKind kind) => kind switch
    {
        VendorKind.Tujen => "Tujen's Haggle",
        VendorKind.Gwennen => "Gwennen's Gamble",
        VendorKind.Rog => "Rog's Deals",
        _ => "Dannig's Exchange",
    };

    /// <summary>Opens the Expedition vendor's stock window (S→C 0x00c0 + 0x008c).</summary>
    public static async Task OpenAsync(Player player, uint npcObject, SpawnedNpc npc, VendorKind kind, bool forceRefresh = false)
    {
        await ExpeditionLocker.SyncBalancesAsync(player);
        player.Shop = null;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        player.ModuleWindowAnchor = null;
        var stash = PersonalStashOf(player);
        var cache = StockCache.GetValue(stash, _ => []);
        List<Item> stock;
        lock (cache)
        {
            if (forceRefresh || !cache.TryGetValue(kind, out stock!) || stock.Count == 0)
            {
                stock = RollStock(player, kind, Random.Shared);
                cache[kind] = stock;
            }
            stock = [.. stock];
        }

        var items = ItemsOf(player);
        var arranged = ArrangeTab(stock, items.NewItemId, out var gambleFlags, kind == VendorKind.Gwennen);
        var active = new ActiveVendorShop(kind, npcObject, npc, ShopTabId,
            arranged.ToDictionary(i => i.Id), gambleFlags);
        ActiveShops.GetOrCreateValue(player).Value = active;

        await Send(player,
            InstanceInventories.AddInventory(ShopTabId, NpcShops.Tab, NpcShops.Manager, arranged),
            $"0x00c0 Expedition shop tab {ShopTabId} ({TabTitle(kind)}): {arranged.Count} item(s)");
        player.InNpcTalk = false;
        await Send(player,
            InstanceNpcs.Dialogue(npcObject, 0, false, [ShopTabId], [new InstanceNpcs.Choice(0, TabTitle(kind))]),
            $"0x008c open {TabTitle(kind)} ({npc.Npc.Name})");
    }

    /// <summary>Spends 1 faction refresh currency (Exotic Coinage / Astragali / Scrap Metal / Burial Medallion)
    /// from Expedition Locker / Inventory / Stash and rolls fresh stock.</summary>
    public static async Task<bool> RefreshActiveShopAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Shop is not null || player.StashOpen || player.GuildStashOpen)
            return false;
        if (!ActiveShops.TryGetValue(player, out var box) || box.Value is not { } active)
            return false;
        await active.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(box.Value, active)) return false;
            var pools = ExpeditionTables.RewardsFor(ItemsFor(player));
            var reroll = pools.Rerolls[(int)active.Kind];
            if (reroll is null) return false;
            if (!await ExpeditionLocker.TrySpendCurrencyAsync(player, reroll.Hash, 1))
            {
                await Send(player, InstanceChat.ChatLine($"Refreshing {TabTitle(active.Kind)} requires 1 {reroll.Name}."),
                    "0x0017 expedition refresh missing currency");
                return true;
            }
            await OpenAsync(player, active.NpcObject, active.Npc, active.Kind, forceRefresh: true);
            await Send(player, InstanceChat.ChatLine($"{active.Npc.Npc.Name} refreshed their stock (spent 1 {reroll.Name})."),
                "0x0017 expedition stock refreshed");
            return true;
        }
        finally { active.Gate.Release(); }
    }

    static bool CanTransact(Player player) =>
        HasActiveShop(player) && !player.Closed && !player.LeavingArea && player.Shop is null && !player.StashOpen && !player.GuildStashOpen;

    /// <summary>Handles C→S 0x0088 (Buy) while an Expedition vendor window is open.</summary>
    public static async Task<bool> HandleBuyAsync(Player player, byte[] bytes)
    {
        if (!CanTransact(player)) return false;
        if (InstanceNpcs.BuyLength(bytes) is null) return true;
        var buy = InstanceNpcs.ReadBuy(bytes);
        byte? row = PlayerInventories.Row(buy.InventoryId);
        await PurchaseAsync(player, buy.ItemId, row, buy.X, buy.Y);
        return true;
    }

    /// <summary>Handles C→S 0x008a (Ctrl+Buy) while an Expedition vendor window is open.</summary>
    public static async Task<bool> HandleCtrlBuyAsync(Player player, byte[] bytes)
    {
        if (!CanTransact(player)) return false;
        if (InstanceNpcs.CtrlBuyLength(bytes) is null) return true;
        var buy = InstanceNpcs.ReadCtrlBuy(bytes);
        await PurchaseAsync(player, buy.ItemId);
        return true;
    }

    /// <summary>Handles C→S 0x00da (Expedition vendor refresh button) while an Expedition vendor window is open.</summary>
    public static async Task<bool> HandleRerollPacketAsync(Player player, byte[] _)
    {
        if (!CanTransact(player)) return false;
        return await RefreshActiveShopAsync(player);
    }

    static async Task PurchaseAsync(Player player, uint offerId, byte? targetRow = null, byte x = 0, byte y = 0)
    {
        if (!ActiveShops.TryGetValue(player, out var box) || box.Value is not { } active) return;
        await active.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(box.Value, active) || !active.Offers.TryGetValue(offerId, out var offer)) return;

            var items = ItemsOf(player);
            var catalog = ItemsFor(player);
            var bought = offer.Item;

            // Verify all artifact prices can be paid before rolling or mutating anything.
            if (bought.Price is { Count: > 0 } prices)
            {
                foreach (var (currencyHash, cost) in prices)
                {
                    if (ExpeditionLocker.AvailableCurrency(player, currencyHash) < cost)
                    {
                        string name = catalog.ByHash(currencyHash)?.Name ?? "Expedition Artifacts";
                        await Send(player, InstanceChat.ChatLine($"Not enough {name} (need {cost})."),
                            "0x0017 expedition purchase insufficient artifacts");
                        return;
                    }
                }
            }

            // Gwennen gambles roll the final rarity/unique on purchase!
            Item delivered = bought with { Price = [] };
            if (active.GambleFlags.TryGetValue(offerId, out bool isGamble) && isGamble
                && catalog.ByHash(delivered.TypeHash) is { } baseType)
            {
                delivered = RollGambleOutcome(player, baseType, delivered.ItemLevel, Random.Shared);
            }

            var shape = ShapeOf(delivered) ?? new(1, 1, "");
            var receipt = new ExpeditionLocker.SpendReceipt();
            if (bought.Price is { Count: > 0 } toMigrate && toMigrate.Any(p => ExpeditionLocker.IsArtifact(p.TypeHash)))
                ExpeditionLocker.ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

            byte destRow = PlayerInventories.MainInventory;
            InventoryItem? placed = null;
            bool insufficient = false, noRoom = false;

            Saves.Atomically(() =>
            {
                destRow = targetRow is byte req && (req == PlayerInventories.MainInventory
                    || (req == PlayerInventories.ExpandedInventory && ExpandedInventoryGranted(player))
                    || req == PlayerInventories.Cursor)
                    ? req : PlayerInventories.MainInventory;

                (byte X, byte Y)? cell = null;
                if (destRow == PlayerInventories.Cursor)
                {
                    if (items.Items(PlayerInventories.Cursor).Count == 0) cell = (0, 0);
                    else destRow = PlayerInventories.MainInventory;
                }
                if (cell is null)
                {
                    if (targetRow == destRow && items.PreviewPurchase(destRow, x, y, delivered, ShapeOf, ExpandedInventoryGranted(player), allowDisplace: false) is not null)
                        cell = (x, y);
                    else
                        cell = items.FreeCell(destRow, shape.Width, shape.Height, ShapeOf);
                    if (cell is null && destRow == PlayerInventories.MainInventory && ExpandedInventoryGranted(player))
                    {
                        destRow = PlayerInventories.ExpandedInventory;
                        cell = items.FreeCell(destRow, shape.Width, shape.Height, ShapeOf);
                    }
                }
                if (cell is not { } dest)
                {
                    noRoom = true;
                    return;
                }

                if (bought.Price is { Count: > 0 } toPay && !ExpeditionLocker.TrySpendInTransaction(player, toPay, receipt))
                {
                    insufficient = true;
                    return;
                }

                placed = items.Add(destRow, dest.X, dest.Y, delivered)
                    ?? throw new InvalidOperationException($"Expedition purchase could not place item into row {destRow} at ({dest.X}, {dest.Y}).");
            });

            if (noRoom)
            {
                await Send(player, InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                    "0x0017 expedition purchase inventory full");
                return;
            }
            if (insufficient || placed is null)
            {
                await Send(player, InstanceChat.ChatLine("Unable to complete purchase: insufficient artifacts."),
                    "0x0017 expedition purchase payment failed");
                return;
            }

            active.Offers.Remove(offerId);
            // Keep persistent league stock in sync so bought items stay removed until refreshed.
            var stash = PersonalStashOf(player);
            if (StockCache.TryGetValue(stash, out var cache))
            {
                lock (cache)
                {
                    if (cache.TryGetValue(active.Kind, out var list))
                    {
                        int idx = list.FindIndex(i => i.TypeHash == offer.Item.TypeHash && i.StackSize == offer.Item.StackSize);
                        if (idx >= 0) list.RemoveAt(idx);
                    }
                }
            }

            await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
            await Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(destRow), items.NextRevision(destRow), [], [placed]),
                $"0x00bf Expedition purchase item {placed.Id} into row {destRow} at ({placed.X}, {placed.Y})");
            await Send(player,
                InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                $"0x00bf Expedition shop remove bought offer {offerId}");
        }
        finally { active.Gate.Release(); }
    }

    static Item RollGambleOutcome(Player player, ItemCatalog.BaseType baseType, byte level, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);

        // ~8% chance to hit a real drop-eligible Unique of this base type (Gwennen gamble feel).
        if (rng.Next(100) < LootConstants.Get("expedition.gamble.unique_chance_pct", 8))
        {
            var matching = uniques.All
                .Where(u => u.BaseTypeId.Equals(baseType.Id, StringComparison.OrdinalIgnoreCase)
                    && drops.IsDropEligibleUnique(u, level, context))
                .ToArray();
            if (matching.Length > 0 && drops.PickUnique(matching, rng, level, context) is { } chosen
                && uniques.Create(chosen, rng) is { } uniqueItem)
                return uniqueItem with { ItemLevel = level, Identified = true };
        }
        var (sockets, links) = catalog.DropSockets(baseType, level, rng);
        var rarity = rng.Next(100) < 60 ? ItemRarity.Rare : ItemRarity.Magic;
        var item = ItemCatalog.Create(baseType, sockets, links, random: rng) with { ItemLevel = level };
        return rolls.Roll(item, rarity, rng) with { Identified = true };
    }

    static List<Item> RollStock(Player player, VendorKind kind, Random rng)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        var league = LeagueFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        int level = Math.Clamp(Math.Max(player.Pools.Level, 68), 1, 86);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var artifacts = pools.Artifacts[(int)kind];
        var result = new List<Item>();

        Item Priced(Item item, int tierIdx, int amount)
        {
            tierIdx = Math.Clamp(tierIdx, 0, artifacts.Length - 1);
            var art = artifacts[tierIdx] ?? artifacts.FirstOrDefault(a => a is not null);
            return art is null ? item : item with { Price = [(art.Hash, (uint)Math.Max(1, amount))] };
        }

        switch (kind)
        {
            case VendorKind.Tujen:
            {
                // Currency stacks, Stacked Decks, Scarabs, Fossils, Essences, Catalysts, Oils, Gems.
                for (int i = 0; i < 10; i++)
                {
                    if (drops.CurrencyDrop(level, rng, weights: null, context: context) is not { } d) continue;
                    int stack = d.Type.MaxStack > 1 ? Math.Min(d.Type.MaxStack, rng.Next(1, 6)) : 1;
                    int tier = rng.Next(100) switch { < 45 => 0, < 80 => 1, < 95 => 2, _ => 3 };
                    int cost = rng.Next(8, 35) * stack;
                    result.Add(Priced(d.Item with { StackSize = (ushort)stack, ItemLevel = (byte)level }, tier, cost));
                }
                if (pools.StackedDeck is { } sd)
                {
                    int stack = rng.Next(2, 6);
                    result.Add(Priced(ItemCatalog.Create(sd) with { StackSize = (ushort)stack, ItemLevel = (byte)level }, 1, stack * 18));
                }
                for (int i = 0; i < 3; i++)
                {
                    if (pools.Essences.Length > 0)
                    {
                        var ess = pools.Essences[rng.Next(pools.Essences.Length)];
                        result.Add(Priced(ItemCatalog.Create(ess) with { StackSize = (ushort)rng.Next(1, 4), ItemLevel = (byte)level }, 1, rng.Next(15, 45)));
                    }
                    if (pools.Fossils.Length > 0 && i < 2)
                    {
                        var fos = pools.Fossils[rng.Next(pools.Fossils.Length)];
                        result.Add(Priced(ItemCatalog.Create(fos) with { StackSize = (ushort)rng.Next(1, 3), ItemLevel = (byte)level }, 2, rng.Next(12, 30)));
                    }
                }
                if (drops.Scarab(rng, level, null, null, context) is { } scarab)
                    result.Add(Priced(scarab.Item with { ItemLevel = (byte)level }, 2, rng.Next(20, 50)));
                if (pools.BlightOils.Length > 0)
                {
                    var oil = pools.BlightOils[rng.Next(pools.BlightOils.Length)];
                    result.Add(Priced(ItemCatalog.Create(oil) with { StackSize = 1, ItemLevel = (byte)level }, 1, rng.Next(15, 40)));
                }
                if (pools.Catalysts.Length > 0)
                {
                    var cat = pools.Catalysts[rng.Next(pools.Catalysts.Length)];
                    result.Add(Priced(ItemCatalog.Create(cat) with { StackSize = (ushort)rng.Next(2, 6), ItemLevel = (byte)level }, 1, rng.Next(20, 45)));
                }
                if (drops.GemDrop(level, rng, supportsOnly: false, context) is { } gem)
                    result.Add(Priced(gem.Item with { Quality = (byte)rng.Next(10, 21) }, 2, rng.Next(25, 60)));
                break;
            }

            case VendorKind.Gwennen:
            {
                var eq = pools.Equipment.Where(t => t.DropLevel <= level).ToArray();
                if (eq.Length == 0) eq = pools.Equipment;
                for (int i = 0; i < 16 && eq.Length > 0; i++)
                {
                    var type = eq[rng.Next(eq.Length)];
                    var (sockets, links) = catalog.DropSockets(type, level, rng);
                    var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level, Identified = true };
                    int tier = type.DropLevel >= 65 ? 2 : type.DropLevel >= 40 ? 1 : 0;
                    int cost = rng.Next(12, 40);
                    result.Add(Priced(item, tier, cost));
                }
                break;
            }

            case VendorKind.Rog:
            {
                var eq = pools.Equipment.Where(t => t.DropLevel <= level).ToArray();
                if (eq.Length == 0) eq = pools.Equipment;
                for (int i = 0; i < 12 && eq.Length > 0; i++)
                {
                    var type = eq[rng.Next(eq.Length)];
                    var (sockets, links) = catalog.DropSockets(type, level, rng);
                    var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)Math.Min(86, level + 2) };
                    item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = true };
                    int tier = i < 4 ? 0 : i < 8 ? 1 : 2;
                    int cost = rng.Next(20, 65);
                    result.Add(Priced(item, tier, cost));
                }
                break;
            }

            case VendorKind.Dannig:
            {
                // Exchange Sun Artifacts for other factions' Artifacts, Refresh Currencies, and Expedition Logbooks!
                for (int f = 0; f < 3; f++)
                {
                    for (int t = 0; t < 4; t++)
                    {
                        if (pools.Artifacts[f][t] is not { } otherArt) continue;
                        int qty = t switch { 0 => rng.Next(25, 60), 1 => rng.Next(15, 40), 2 => rng.Next(8, 25), _ => rng.Next(4, 12) };
                        int cost = Math.Max(4, (int)Math.Round(qty * 0.75));
                        result.Add(Priced(ItemCatalog.Create(otherArt) with { StackSize = (ushort)qty }, t, cost));
                    }
                    if (pools.Rerolls[f] is { } reroll)
                    {
                        int qty = rng.Next(1, 4);
                        result.Add(Priced(ItemCatalog.Create(reroll) with { StackSize = (ushort)qty }, 2, qty * 30));
                    }
                }
                for (int b = 0; b < 3; b++)
                {
                    if (ExpeditionLogbooks.Create(level, rng, false) is { } book)
                        result.Add(Priced(book, 3, rng.Next(35, 75)));
                }
                break;
            }
        }

        return result;
    }

    static List<InventoryItem> ArrangeTab(IReadOnlyList<Item> stock, Func<uint> nextId,
        out Dictionary<uint, bool> gambleFlags, bool isGamble)
    {
        gambleFlags = [];
        int w = NpcShops.Tab.Width, h = NpcShops.Tab.Height;
        bool[,] used = new bool[w, h];
        var placed = new List<InventoryItem>();
        foreach (var item in stock)
        {
            var shape = ShapeOf(item) ?? new(1, 1, "");
            bool fit = false;
            for (int x = 0; x + shape.Width <= w && !fit; x++)
            {
                for (int y = 0; y + shape.Height <= h && !fit; y++)
                {
                    bool blocked = false;
                    for (int dx = 0; dx < shape.Width && !blocked; dx++)
                        for (int dy = 0; dy < shape.Height && !blocked; dy++)
                            if (used[x + dx, y + dy]) blocked = true;
                    if (blocked) continue;
                    for (int dx = 0; dx < shape.Width; dx++)
                        for (int dy = 0; dy < shape.Height; dy++)
                            used[x + dx, y + dy] = true;
                    uint id = nextId();
                    placed.Add(new(id, (byte)x, (byte)y, item));
                    if (isGamble) gambleFlags[id] = true;
                    fit = true;
                }
            }
        }
        return placed;
    }
}

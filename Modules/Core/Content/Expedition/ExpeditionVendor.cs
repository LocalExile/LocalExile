using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition NPC services for Gwennen (Gamble), Tujen (Haggle), Rog (Deal), and Dannig (Exchange):
/// opens native vendor inventory windows priced in each faction's Expedition Artifacts, persists vendor stock and
/// per-offer haggle/discount state in <see cref="AccountStash.ModuleData"/> across Gateway restarts and module
/// hot-reload, handles stock refresh via C→S <c>0x0171</c> (<c>ExpeditionVendorRefreshId</c>) or
/// <c>/expedition_refresh</c>, routes Tujen haggles (<c>0x0177</c>), Rog crafting (<c>0x008a</c> + <c>0x00da</c>),
/// Dannig discounted stack exchanges (<c>0x0173</c> + <c>0x008a</c> <c>Extra</c>), and Gwennen Ward-enabled gambles.
/// </summary>
public static class ExpeditionVendor
{
    public enum VendorKind { Gwennen = 0, Tujen = 1, Rog = 2, Dannig = 3 }

    /// <summary>Retail minimum character level (<c>ClientStrings[5864]</c> <c>ErrorTooLowLevelForExpeditionShop</c>).</summary>
    public const int MinVendorLevel = 35;

    /// <summary>Client Dannig exchange cap on owned artifacts (<c>FUN_140759c00</c>).</summary>
    public const int MaxArtifactBalanceCap = 50000;

    const uint ShopTabId = NpcShops.FirstTabId + 0x20;
    const string StockKeyPrefix = "expedition.vendor.stock.v1.";

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly ItemInfluence[] GambleInfluences =
    [
        ItemInfluence.Shaper,
        ItemInfluence.Elder,
        ItemInfluence.Crusader,
        ItemInfluence.Redeemer,
        ItemInfluence.Hunter,
        ItemInfluence.Warlord,
    ];

    // Expedition Ward Armour uniques (world.db marks encounter_only=1; retail Gwennen can gamble them on matching Ward bases).
    static readonly HashSet<string> GwennenExpeditionUniques = new(StringComparer.OrdinalIgnoreCase)
    {
        "Faithguard",
        "Nightgrip",
        "Olroth's Charge",
        "Cadigan's Crown",
        "Medved's Challenge",
        "Vorana's March",
    };

    sealed record SavedPrice(uint Currency, uint Amount);

    sealed record SavedOffer(
        Guid Token,
        int SlotIndex,
        byte X,
        byte Y,
        CharacterSaves.SavedItem Item,
        List<SavedPrice> Price,
        byte DiscountPct = 0,
        bool IsGamble = false,
        ExpeditionTujen.HaggleState? Haggle = null);

    sealed record SavedStock(int Version, List<SavedOffer> Offers);

    internal sealed record VendorOffer(
        Guid Token,
        int SlotIndex,
        byte X,
        byte Y,
        Item Item,
        byte DiscountPct = 0,
        bool IsGamble = false,
        ExpeditionTujen.HaggleState? Haggle = null,
        bool IsBaseExchange = false);

    internal sealed class ActiveVendorShop(VendorKind kind, NpcDialogue dialogue, SpawnedNpc npc, uint tabId,
        Dictionary<uint, (InventoryItem InvItem, VendorOffer Offer)> offers)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public VendorKind Kind { get; } = kind;
        public uint NpcObject { get; } = dialogue.Id;
        public uint DialogueRevision { get; } = dialogue.Revision;
        public SpawnedNpc Npc { get; } = npc;
        public uint TabId { get; } = tabId;
        public Dictionary<uint, (InventoryItem InvItem, VendorOffer Offer)> Offers { get; } = offers;
        public uint Revision;
    }

    internal sealed class VendorItemPools
    {
        public ItemCatalog.BaseType[] WardArmour { get; }
        public ItemCatalog.BaseType[] EquipmentWithWard { get; }
        public ItemCatalog.BaseType[] StandardJewels { get; }

        public VendorItemPools(ItemCatalog catalog)
        {
            var rewards = ExpeditionTables.RewardsFor(catalog);
            WardArmour = rewards.WardBases;
            EquipmentWithWard = rewards.Equipment;
            StandardJewels =
            [
                .. catalog.All.Where(t => t.Supported && t.Id is "Metadata/Items/Jewels/JewelStr"
                    or "Metadata/Items/Jewels/JewelDex"
                    or "Metadata/Items/Jewels/JewelInt"),
            ];
        }
    }

    static readonly ConditionalWeakTable<Player, StrongBox<ActiveVendorShop?>> ActiveShops = new();
    static readonly ConditionalWeakTable<ItemCatalog, VendorItemPools> ExtraPoolCache = new();

    internal static VendorItemPools PoolsFor(ItemCatalog catalog) =>
        ExtraPoolCache.GetValue(catalog, static c => new VendorItemPools(c));

    /// <summary>Loads vendor-related client data (delegates to <see cref="ExpeditionRog.LoadGameData"/>).</summary>
    public static void LoadGameData() => ExpeditionRog.LoadGameData();

    public static void ClearAll()
    {
        ActiveShops.Clear();
        ExpeditionRog.ClearAll();
    }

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

    public static bool HasActiveShop(Player player) => GetActiveShop(player) is not null;

    internal static ActiveVendorShop? GetActiveShop(Player player)
    {
        lock (player.Npcs)
            return ActiveShops.TryGetValue(player, out var box) && box.Value is { } active
                && active.DialogueRevision == player.NpcDialogueRevision ? active : null;
    }

    public static void Clear(Player player)
    {
        lock (player.Npcs)
            if (ActiveShops.TryGetValue(player, out var box)) box.Value = null;
    }

    /// <summary>Lifecycle hook for <c>GameEvents.PlayerEntered</c>.</summary>
    public static Task OnPlayerEnteredAsync(Player player) => ExpeditionLocker.SyncBalancesAsync(player);

    /// <summary>Lifecycle hook for <c>GameEvents.PlayerLeaving</c>.</summary>
    public static Task OnPlayerLeavingAsync(Player player)
    {
        Clear(player);
        ExpeditionRog.Clear(player);
        return Task.CompletedTask;
    }

    static string StockKey(VendorKind kind) => StockKeyPrefix + kind;

    static string TabTitle(VendorKind kind) => kind switch
    {
        VendorKind.Tujen => "Tujen's Haggle",
        VendorKind.Gwennen => "Gwennen's Gamble",
        VendorKind.Rog => "Rog's Deals",
        _ => "Dannig's Exchange",
    };

    /// <summary>Character-appropriate vendor item level (retail cap 86, honoring actual level without an ilvl 68 floor).</summary>
    public static int VendorItemLevel(Player player) => Math.Clamp(player.Pools.Level, 1, 86);

    internal static Item Priced(ItemCatalog.BaseType?[] artifacts, Item item, int tierIdx, int amount)
    {
        tierIdx = Math.Clamp(tierIdx, 0, artifacts.Length - 1);
        var art = artifacts[tierIdx] ?? artifacts.FirstOrDefault(a => a is not null);
        return art is null ? item : item with { Price = [(art.Hash, (uint)Math.Max(1, amount))] };
    }

    /// <summary>Maximum stack of an artifact offer at its client <c>CurrencyItems.StackSize</c> (Lesser/Greater 50000,
    /// Grand 25000, Exceptional 5000), also bounded by <see cref="MaxArtifactBalanceCap"/>.</summary>
    internal static int ArtifactOfferStackCap(ItemCatalog.BaseType type) =>
        Math.Clamp(Math.Min(MaxArtifactBalanceCap, Math.Max(1, (int)type.MaxStack)), 1, ushort.MaxValue);

    /// <summary>Guards every presented vendor offer against an item stack larger than its base type allows (old saved
    /// stock or a mod-created offer): clamps the stack and scales its price to keep the unit cost.</summary>
    static List<VendorOffer> NormalizeOfferStacks(ItemCatalog catalog, List<VendorOffer> offers)
    {
        List<VendorOffer>? normalized = null;
        for (int i = 0; i < offers.Count; i++)
        {
            var offer = offers[i];
            if (catalog.ByHash(offer.Item.TypeHash) is not { MaxStack: > 0 } type || offer.Item.StackSize <= type.MaxStack) continue;
            int cap = Math.Max(1, (int)type.MaxStack);
            IReadOnlyList<(uint TypeHash, uint Amount)> price = offer.Item.Price is { Count: > 0 } full
                ? [.. full.Select(p => (p.TypeHash, (uint)Math.Max(1L, (long)p.Amount * cap / offer.Item.StackSize)))]
                : offer.Item.Price;
            var item = offer.Item with { StackSize = (ushort)cap, Price = price };
            normalized ??= [.. offers];
            normalized[i] = offer with { Item = item };
        }
        return normalized ?? offers;
    }

    /// <summary>Computes Dannig's exact client-verified discounted artifact cost (<c>FUN_14075b340</c>:
    /// <c>qty - (qty * discountPct) / 100</c>).</summary>
    public static uint ComputeDannigExchangeCost(uint quantity, byte discountPct)
    {
        if (quantity == 0) return 0;
        byte clampedDiscount = Math.Min(discountPct, (byte)100);
        long cost = quantity - (quantity * (long)clampedDiscount) / 100L;
        return (uint)Math.Max(1L, cost);
    }

    /// <summary>Opens the Expedition vendor's native stock window (S→C <c>0x028a</c>, <c>0x00c0</c>, <c>0x008c</c>, plus
    /// <c>0x0176</c> mood bitmask for Tujen, <c>0x0173</c> discount map for Dannig, or resumed <c>0x0172</c> for Rog).</summary>
    public static Task OpenAsync(Player player, uint npcObject, SpawnedNpc npc, VendorKind kind, bool forceRefresh = false) =>
        OpenAsync(NpcDialogue.Capture(player, npcObject), npc, kind, GetActiveShop(player), forceRefresh);

    internal static async Task OpenAsync(NpcDialogue dialogue, SpawnedNpc npc, VendorKind kind,
        ActiveVendorShop? previous, bool forceRefresh = false)
    {
        var player = dialogue.Player;
        if (!dialogue.Current() || player.Trade is not null) return;
        // Retail level 35 gate (ClientStrings[5864] ErrorTooLowLevelForExpeditionShop).
        if (player.Pools.Level < MinVendorLevel)
        {
            await Send(player,
                InstanceChat.ChatLine($"You must be at least level {MinVendorLevel} to access this shop."),
                $"0x0017 expedition vendor level gate ({player.Pools.Level} < {MinVendorLevel})");
            return;
        }

        await ExpeditionLocker.SyncBalancesAsync(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife <= 0
            || player.Trade is not null || !dialogue.Current() || GetActiveShop(player) != previous
            || player.Pools.Level < MinVendorLevel)
            return;

        var offers = LoadOrRollPersistedStock(player, kind, forceRefresh, Random.Shared);
        await PresentShopAsync(dialogue, npc, kind, offers, previous);
    }

    static async Task PresentShopAsync(NpcDialogue dialogue, SpawnedNpc npc, VendorKind kind,
        List<VendorOffer> offers, ActiveVendorShop? previous)
    {
        var player = dialogue.Player;
        var items = ItemsOf(player);

        if (kind == VendorKind.Dannig)
            offers = AddDannigBaseExchanges(player, offers);
        offers = NormalizeOfferStacks(ItemsFor(player), offers);

        var arranged = new List<InventoryItem>(offers.Count);
        var byId = new Dictionary<uint, (InventoryItem InvItem, VendorOffer Offer)>(offers.Count);
        foreach (var offer in offers)
        {
            uint id = items.NewItemId();
            var invItem = new InventoryItem(id, offer.X, offer.Y, offer.Item);
            arranged.Add(invItem);
            byId[id] = (invItem, offer);
        }

        var active = new ActiveVendorShop(kind, dialogue, npc, ShopTabId, byId);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Trade is not null || GetActiveShop(player) != previous
                || player.Sale is not null || player.Shop is not null
                || !ReferenceEquals(player.Npcs.GetValueOrDefault(dialogue.Id), npc)) return;
            ActiveShops.GetOrCreateValue(player).Value = active;
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
            global::Game.CloseBenchState(player);
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }

        // A refresh can replace the offer ids without changing the speaker or dialogue revision.
        bool Current()
        {
            lock (player.Npcs)
                return dialogue.Current() && player.NpcWindowOpen && player.Trade is null
                    && player.Shop is null && player.Sale is null && GetActiveShop(player) == active;
        }

        await Send(player,
            InstanceInventories.AddInventory(ShopTabId, NpcShops.Tab, NpcShops.Manager, arranged),
            $"0x00c0 Expedition shop tab {ShopTabId} ({TabTitle(kind)}): {arranged.Count} item(s)", still: Current);

        if (!Current()) return;
        if (kind == VendorKind.Dannig)
            await SendDannigDiscountMapAsync(player, active, Current);

        await Send(player,
            InstanceNpcs.Dialogue(dialogue.Id, 0, false, [ShopTabId], [new InstanceNpcs.Choice(0, TabTitle(kind))]),
            $"0x008c open {TabTitle(kind)} ({npc.Npc.Name})", still: Current);

        if (kind == VendorKind.Tujen)
        {
            await ExpeditionTujen.SendMoodBitmaskAsync(player,
                byId.Values.Select(v => (v.Offer.SlotIndex, v.Offer.Haggle?.MoodNibble ?? (byte)4)), Current);
        }
        else if (kind == VendorKind.Rog)
        {
            await ExpeditionRog.OnRogShopOpenedAsync(player, Current);
        }
    }

    static async Task SendDannigDiscountMapAsync(Player player, ActiveVendorShop active, Func<bool>? still = null)
    {
        if (player.Closed || player.LeavingArea) return;
        var entries = new List<(uint ItemId, byte Value)>();
        foreach (var (id, (_, offer)) in active.Offers)
        {
            if (offer.DiscountPct > 0 && ExpeditionLocker.IsArtifact(offer.Item.TypeHash))
            {
                entries.Add((id, offer.DiscountPct));
                if (entries.Count >= byte.MaxValue) break;
            }
        }
        await Send(player,
            InstanceExpedition.VendorDiscountMap(entries),
            $"0x0173 Dannig discount map: {entries.Count} discounted artifact offer(s)", still: still);
    }

    /// <summary>Spends 1 faction refresh currency (Astragali / Exotic Coinage / Scrap Metal / Burial Medallion)
    /// from Expedition Locker / Inventory / Stash and rolls &amp; persists fresh stock atomically.</summary>
    public static async Task<bool> RefreshActiveShopAsync(Player player)
    {
        if (!CanTransact(player)) return false;
        if (GetActiveShop(player) is not { } active) return false;

        await active.Gate.WaitAsync();
        try
        {
            if (!CanTransact(player) || !ReferenceEquals(GetActiveShop(player), active)) return false;
            var catalog = ItemsFor(player);
            var pools = ExpeditionTables.RewardsFor(catalog);
            var reroll = pools.Rerolls[(int)active.Kind];
            if (reroll is null) return false;

            var rolled = RollVendorOffers(player, active.Kind, Random.Shared);
            string serialized = SerializeStock(rolled, catalog.Mods);
            var stash = PersonalStashOf(player);
            string key = StockKey(active.Kind);
            var receipt = new ExpeditionLocker.SpendReceipt();
            bool paid = false;

            Saves.Atomically(() =>
            {
                if (!ExpeditionLocker.TrySpendInTransaction(player, [(reroll.Hash, 1u)], receipt))
                    return;
                if (!stash.ChangeModuleData(key, _ => serialized))
                    throw new InvalidOperationException($"Failed to persist refreshed Expedition stock for {active.Kind}.");
                paid = true;
            });

            if (!paid)
            {
                await Send(player, InstanceChat.ChatLine($"Refreshing {TabTitle(active.Kind)} requires 1 {reroll.Name}."),
                    "0x0017 expedition refresh missing currency");
                return true;
            }

            try
            {
                await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
                await ExpeditionLocker.SyncBalancesAsync(player);
                await PresentShopAsync(new(player, active.NpcObject, active.DialogueRevision), active.Npc, active.Kind, rolled, active);
                await Send(player, InstanceChat.ChatLine($"{active.Npc.Npc.Name} refreshed their stock (spent 1 {reroll.Name})."),
                    "0x0017 expedition stock refreshed");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            return true;
        }
        finally { active.Gate.Release(); }
    }

    internal static bool CanTransact(Player player)
    {
        lock (player.Npcs)
            return GetActiveShop(player) is { } active
                && player.TalkingTo == active.NpcObject
                && player.Npcs.ContainsKey(active.NpcObject)
                && player.Pools.Level >= MinVendorLevel
                && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                && player.Shop is null && !player.StashOpen && !player.GuildStashOpen
                && !Volatile.Read(ref player.BenchOpen) && !player.TradeStashOpen
                && player.ModuleWindow is null && player.Sale is null
                && player.NpcRewardOffer is null && player.Trade is null;
    }

    /// <summary>Handles C→S <c>0x0171</c> (<see cref="InstanceItems.ExpeditionVendorRefreshId"/>, 2 bytes) while an
    /// Expedition vendor window is open.</summary>
    public static async Task<bool> HandleRefreshPacketAsync(Player player, byte[] bytes)
    {
        if (bytes is null || bytes.Length != InstanceExpedition.VendorRefreshLength) return false;
        if (!CanTransact(player)) return false;
        return await RefreshActiveShopAsync(player);
    }

    /// <summary>Handles C→S <c>0x0088</c> (Buy) while an Expedition vendor window is open.</summary>
    public static async Task<bool> HandleBuyAsync(Player player, byte[] bytes)
    {
        if (!CanTransact(player)) return false;
        if (InstanceNpcs.BuyLength(bytes) is null) return true;
        var buy = InstanceNpcs.ReadBuy(bytes);
        var active = GetActiveShop(player);
        if (active is null) return false;

        // Tujen haggles via C->S 0x0177; Rog starts crafting deals via StartDealAsync.
        if (active.Kind == VendorKind.Tujen) return true;
        if (active.Kind == VendorKind.Rog)
        {
            await ExpeditionRog.StartDealAsync(player, buy.ItemId);
            return true;
        }

        byte? row = PlayerInventories.Row(buy.InventoryId);
        await PurchaseAsync(player, buy.ItemId, chosenQty: buy.Extra, targetRow: row, x: buy.X, y: buy.Y);
        return true;
    }

    /// <summary>Handles C→S <c>0x008a</c> (Ctrl+Buy / Rog Deal confirm / Dannig Exchange confirm with <c>Extra = chosenQty</c>)
    /// while an Expedition vendor window is open.</summary>
    public static async Task<bool> HandleCtrlBuyAsync(Player player, byte[] bytes)
    {
        if (!CanTransact(player)) return false;
        if (InstanceNpcs.CtrlBuyLength(bytes) is null) return true;
        var buy = InstanceNpcs.ReadCtrlBuy(bytes);
        var active = GetActiveShop(player);
        if (active is null) return false;

        if (active.Kind == VendorKind.Tujen) return true;
        if (active.Kind == VendorKind.Rog)
        {
            await ExpeditionRog.StartDealAsync(player, buy.ItemId);
            return true;
        }

        await PurchaseAsync(player, buy.ItemId, chosenQty: buy.Extra);
        return true;
    }

    static async Task PurchaseAsync(Player player, uint offerId, uint chosenQty = 0, byte? targetRow = null, byte x = 0, byte y = 0)
    {
        if (GetActiveShop(player) is not { } active) return;
        await active.Gate.WaitAsync();
        try
        {
            if (!CanTransact(player) || !ReferenceEquals(GetActiveShop(player), active) || !active.Offers.TryGetValue(offerId, out var slot))
                return;

            var invItem = slot.InvItem;
            var offer = slot.Offer;
            var bought = invItem.Item;

            // Dannig artifact exchange: honor chosenQty (buy.Extra), apply 0x0173 discount formula, and credit
            // directly into ExpeditionArtifacts + S->C 0x028a without consuming main inventory space!
            if (active.Kind == VendorKind.Dannig && ExpeditionLocker.IsArtifact(bought.TypeHash))
            {
                await PurchaseDannigArtifactAsync(player, active, offerId, invItem, offer, chosenQty);
                return;
            }

            var items = ItemsOf(player);
            var catalog = ItemsFor(player);

            // Support partial quantity purchase if a stackable non-artifact item is ever bought with chosenQty > 0.
            bool partialStack = chosenQty > 0 && chosenQty < bought.StackSize && bought.StackSize > 1;
            ushort buyQty = partialStack ? (ushort)chosenQty : bought.StackSize;
            IReadOnlyList<(uint TypeHash, uint Amount)> requiredPrices = bought.Price;
            if (partialStack && bought.Price is { Count: > 0 } fullPrices)
            {
                requiredPrices = [.. fullPrices.Select(p =>
                {
                    long scaled = ((long)p.Amount * buyQty + bought.StackSize - 1) / bought.StackSize;
                    return (p.TypeHash, (uint)Math.Max(1L, scaled));
                })];
            }

            // Verify all artifact prices can be paid before rolling or mutating anything.
            if (requiredPrices is { Count: > 0 })
            {
                foreach (var (currencyHash, cost) in requiredPrices)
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

            // Gwennen gambles roll final rarity / unique / influence / corruption on purchase!
            Item delivered = bought with { Price = [], StackSize = buyQty };
            if (offer.IsGamble && catalog.ByHash(delivered.TypeHash) is { } baseType)
            {
                delivered = RollGambleOutcome(player, baseType, delivered.ItemLevel, Random.Shared);
            }

            var receipt = new ExpeditionLocker.SpendReceipt();
            if (requiredPrices is { Count: > 0 } && requiredPrices.Any(p => ExpeditionLocker.IsArtifact(p.TypeHash)))
                ExpeditionLocker.ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

            byte destRow = PlayerInventories.MainInventory;
            InventoryItem? placed = null;
            bool insufficient = false, noRoom = false, alreadySold = false;
            ushort remaining = partialStack ? (ushort)(bought.StackSize - buyQty) : (ushort)0;
            VendorOffer? updatedOffer = null;
            InventoryItem? updatedInv = null;
            if (partialStack)
            {
                IReadOnlyList<(uint TypeHash, uint Amount)> remainingPrice = bought.Price is { Count: > 0 } fp
                    ? [.. fp.Select(p => (p.TypeHash, (uint)Math.Max(1L, (long)p.Amount * remaining / bought.StackSize)))]
                    : [];
                Item updatedItem = bought with { StackSize = remaining, Price = remainingPrice };
                updatedOffer = offer with { Item = updatedItem };
                updatedInv = new InventoryItem(items.NewItemId(), invItem.X, invItem.Y, updatedItem);
            }

            Saves.Atomically(() =>
            {
                if (!PersistHasOffer(player, active.Kind, offer.Token))
                {
                    alreadySold = true;
                    return;
                }
                var cell = FindInventoryCell(player, delivered, targetRow, x, y);
                if (cell is not { } dest)
                {
                    noRoom = true;
                    return;
                }
                destRow = dest.Row;

                if (requiredPrices is { Count: > 0 } && !ExpeditionLocker.TrySpendInTransaction(player, requiredPrices, receipt))
                {
                    insufficient = true;
                    return;
                }

                placed = items.Add(destRow, dest.X, dest.Y, delivered)
                    ?? throw new InvalidOperationException($"Expedition purchase could not place item into row {destRow} at ({dest.X}, {dest.Y}).");
                bool stockSaved = partialStack
                    ? PersistUpdateOffer(player, active.Kind, updatedOffer!)
                    : PersistRemoveOffer(player, active.Kind, offer.Token);
                if (!stockSaved)
                    throw new InvalidOperationException($"Expedition purchase could not update persisted offer {offer.Token}.");
            });

            if (alreadySold)
            {
                active.Offers.Remove(offerId);
                await FlushMigratedAsync(player, receipt);
                await SafeSendAsync(player,
                    InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                    $"0x00bf Expedition shop remove stale offer {offerId}");
                return;
            }
            if (noRoom)
            {
                await FlushMigratedAsync(player, receipt);
                await Send(player, InstanceItems.InventoryFull(), "0x0117 expedition purchase inventory full");
                await Send(player, InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                    "0x0017 expedition purchase inventory full");
                return;
            }
            if (insufficient || placed is null)
            {
                await FlushMigratedAsync(player, receipt);
                await Send(player, InstanceChat.ChatLine("Unable to complete purchase: insufficient artifacts."),
                    "0x0017 expedition purchase payment failed");
                return;
            }

            active.Offers.Remove(offerId);
            if (partialStack)
                active.Offers[updatedInv!.Id] = (updatedInv, updatedOffer!);

            try
            {
                await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
                // The client keeps the glow (and its sound, by rarity) until the item shows in the inventory.
                if (offer.IsGamble)
                    await Send(player, InstanceItems.ItemUseResult(PlayerInventories.InventoryId(destRow), placed.Id, 0),
                        $"0x0174 Expedition gambled item {placed.Id} reveal glow");
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(destRow), items.NextRevision(destRow), [], [placed]),
                    $"0x00bf Expedition purchase item {placed.Id} into row {destRow} at ({placed.X}, {placed.Y})");
                if (partialStack)
                    await Send(player,
                        InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [updatedInv!], NpcShops.Manager),
                        $"0x00bf Expedition shop update partial stack {offerId} -> {updatedInv!.Id} (x{remaining})");
                else
                    await Send(player,
                        InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                        $"0x00bf Expedition shop remove bought offer {offerId} (token {offer.Token})");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
        finally { active.Gate.Release(); }
    }

    static async Task PurchaseDannigArtifactAsync(Player player, ActiveVendorShop active, uint offerId,
        InventoryItem invItem, VendorOffer offer, uint chosenQty)
    {
        var bought = invItem.Item;
        if (bought.Price is not { Count: > 0 } prices) return;
        uint sunCurrencyHash = prices[0].TypeHash;
        if (sunCurrencyHash == bought.TypeHash) return;
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);

        var receipt = new ExpeditionLocker.SpendReceipt();
        ExpeditionLocker.ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

        uint wantQty = chosenQty > 0 ? Math.Min(chosenQty, bought.StackSize) : bought.StackSize;
        uint qty = 0, cost = 0;
        bool paid = false, atCap = false, alreadySold = false;
        VendorOffer? updatedOffer = null;
        InventoryItem? updatedInv = null;
        ushort remaining = 0;

        Saves.Atomically(() =>
        {
            if (!offer.IsBaseExchange && !PersistHasOffer(player, VendorKind.Dannig, offer.Token))
            {
                alreadySold = true;
                return;
            }
            long currentBalance = ExpeditionArtifacts.Balance(player, bought.TypeHash);
            long maxAdd = Math.Max(0L, MaxArtifactBalanceCap - currentBalance);
            qty = (uint)Math.Min(wantQty, maxAdd);
            if (qty == 0)
            {
                atCap = true;
                return;
            }
            cost = ComputeDannigExchangeCost(qty, offer.DiscountPct);
            if (!ExpeditionLocker.TrySpendInTransaction(player, [(sunCurrencyHash, cost)], receipt))
                return;
            ExpeditionArtifacts.Credit(player, new Dictionary<uint, int> { [bought.TypeHash] = (int)qty });
            receipt.AccountChanged = true;
            paid = true;

            if (offer.IsBaseExchange) return;

            bool stockSaved;
            if (qty < bought.StackSize)
            {
                remaining = (ushort)(bought.StackSize - qty);
                uint remainingCost = ComputeDannigExchangeCost(remaining, offer.DiscountPct);
                Item updatedItem = bought with
                {
                    StackSize = remaining,
                    Price = [(sunCurrencyHash, remainingCost)],
                };
                updatedOffer = offer with { Item = updatedItem };
                updatedInv = new InventoryItem(items.NewItemId(), invItem.X, invItem.Y, updatedItem);
                stockSaved = PersistUpdateOffer(player, VendorKind.Dannig, updatedOffer);
            }
            else
            {
                stockSaved = PersistRemoveOffer(player, VendorKind.Dannig, offer.Token);
            }
            if (!stockSaved)
                throw new InvalidOperationException($"Dannig exchange could not update persisted offer {offer.Token}.");
        });

        if (alreadySold)
        {
            active.Offers.Remove(offerId);
            await FlushMigratedAsync(player, receipt);
            await SafeSendAsync(player,
                InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                $"0x00bf Dannig shop remove stale offer {offerId}");
            return;
        }
        if (atCap)
        {
            await FlushMigratedAsync(player, receipt);
            await Send(player,
                InstanceChat.ChatLine("You cannot hold any more of this Expedition Artifact (50,000 cap)."),
                "0x0017 Dannig exchange balance cap");
            return;
        }
        if (!paid)
        {
            await FlushMigratedAsync(player, receipt);
            string name = catalog.ByHash(sunCurrencyHash)?.Name ?? "Sun Artifacts";
            await Send(player,
                InstanceChat.ChatLine($"Not enough {name} (need {cost})."),
                "0x0017 Dannig exchange insufficient Sun Artifacts");
            return;
        }

        if (!offer.IsBaseExchange) active.Offers.Remove(offerId);
        if (updatedInv is not null)
            active.Offers[updatedInv.Id] = (updatedInv, updatedOffer!);

        try
        {
            await ExpeditionLocker.SendSpendReceiptAsync(player, receipt);
            if (offer.IsBaseExchange) return;
            if (updatedInv is not null)
                await Send(player,
                    InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [updatedInv], NpcShops.Manager),
                    $"0x00bf Dannig shop partial exchange {offerId} -> {updatedInv.Id} (remaining x{remaining})");
            else
                await Send(player,
                    InstanceItems.InventoryChange(active.TabId, ++active.Revision, [offerId], [], NpcShops.Manager),
                    $"0x00bf Dannig shop remove exhausted artifact exchange {offerId}");

            // Refresh client 0x0173 discount map whenever Dannig shop IDs change.
            await SendDannigDiscountMapAsync(player, active);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
    }

    internal static async Task FlushMigratedAsync(Player player, ExpeditionLocker.SpendReceipt receipt)
    {
        if (receipt.MigratedIds.Count == 0) return;
        await ExpeditionLocker.SendSpendReceiptAsync(player, new ExpeditionLocker.SpendReceipt { MigratedIds = receipt.MigratedIds, AccountChanged = true });
    }

    internal static async Task SafeSendAsync(Player player, byte[] packet, string note)
    {
        try { await Send(player, packet, note); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
    }

    internal static (byte Row, byte X, byte Y)? FindInventoryCell(Player player, Item item, byte? targetRow = null, byte x = 0, byte y = 0)
    {
        var items = ItemsOf(player);
        var shape = ShapeOf(item) ?? new(1, 1, "");
        bool expanded = ExpandedInventoryGranted(player);

        byte destRow = targetRow is byte req && (req == PlayerInventories.MainInventory
            || (req == PlayerInventories.ExpandedInventory && expanded)
            || req == PlayerInventories.Cursor)
            ? req : PlayerInventories.MainInventory;

        if (destRow == PlayerInventories.Cursor)
        {
            if (items.Items(PlayerInventories.Cursor).Count == 0)
                return (PlayerInventories.Cursor, 0, 0);
            destRow = PlayerInventories.MainInventory;
        }

        if (targetRow == destRow
            && items.PreviewPurchase(destRow, x, y, item, ShapeOf, expanded, allowDisplace: false) is { Displaced: null })
            return (destRow, x, y);

        if (items.FreeCell(destRow, shape.Width, shape.Height, ShapeOf) is { } cell)
            return (destRow, cell.X, cell.Y);

        if (destRow == PlayerInventories.MainInventory && expanded
            && items.FreeCell(PlayerInventories.ExpandedInventory, shape.Width, shape.Height, ShapeOf) is { } expCell)
            return (PlayerInventories.ExpandedInventory, expCell.X, expCell.Y);

        return null;
    }

    // --- Stock Persistence (AccountStash.ModuleData, survives Gateway restarts & module hot-reload) ---

    static List<VendorOffer> LoadOrRollPersistedStock(Player player, VendorKind kind, bool forceRefresh, Random rng)
    {
        var stash = PersonalStashOf(player);
        var catalog = ItemsFor(player);
        string key = StockKey(kind);

        if (!forceRefresh && stash.ModuleData(key) is { Length: > 0 } existingJson)
        {
            var loaded = DeserializeStock(existingJson, catalog);
            if (loaded is not null)
                return loaded;
        }

        // Dannig's extra offers are created by the paid refresh transaction alone.
        if (kind == VendorKind.Dannig) return [];

        var rolled = RollVendorOffers(player, kind, rng);
        string serialized = SerializeStock(rolled, catalog.Mods);
        stash.ChangeModuleData(key, _ => serialized);
        return rolled;
    }

    internal static bool PersistHasOffer(Player player, VendorKind kind, Guid token)
    {
        string? raw = PersonalStashOf(player).ModuleData(StockKey(kind));
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedStock>(raw, JsonOpts);
            return saved?.Offers is { } list && list.Exists(e => e.Token == token);
        }
        catch { return false; }
    }

    internal static bool PersistRemoveOffer(Player player, VendorKind kind, Guid token)
    {
        var stash = PersonalStashOf(player);
        string key = StockKey(kind);
        return stash.ChangeModuleData(key, raw =>
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            SavedStock? saved;
            try { saved = JsonSerializer.Deserialize<SavedStock>(raw, JsonOpts); }
            catch { return null; }
            if (saved?.Offers is null) return null;
            int removed = saved.Offers.RemoveAll(e => e.Token == token);
            if (removed == 0) return null;
            return JsonSerializer.Serialize(saved, JsonOpts);
        });
    }

    internal static bool PersistUpdateOffer(Player player, VendorKind kind, VendorOffer updated)
    {
        var stash = PersonalStashOf(player);
        var catalog = ItemsFor(player);
        string key = StockKey(kind);
        return stash.ChangeModuleData(key, raw =>
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            SavedStock? saved;
            try { saved = JsonSerializer.Deserialize<SavedStock>(raw, JsonOpts); }
            catch { return null; }
            if (saved?.Offers is null) return null;
            int idx = saved.Offers.FindIndex(e => e.Token == updated.Token);
            if (idx < 0) return null;
            saved.Offers[idx] = ToSavedOffer(updated, catalog.Mods);
            return JsonSerializer.Serialize(saved, JsonOpts);
        });
    }

    static SavedOffer ToSavedOffer(VendorOffer offer, ModCatalog mods) => new(
        Token: offer.Token,
        SlotIndex: offer.SlotIndex,
        X: offer.X,
        Y: offer.Y,
        Item: CharacterSaves.ToSaved(offer.Item, mods),
        Price: [.. offer.Item.Price.Select(p => new SavedPrice(p.TypeHash, p.Amount))],
        DiscountPct: offer.DiscountPct,
        IsGamble: offer.IsGamble,
        Haggle: offer.Haggle);

    static string SerializeStock(IReadOnlyList<VendorOffer> offers, ModCatalog mods)
    {
        var list = new List<SavedOffer>(offers.Count);
        for (int i = 0; i < offers.Count; i++)
            list.Add(ToSavedOffer(offers[i], mods));
        return JsonSerializer.Serialize(new SavedStock(1, list), JsonOpts);
    }

    static List<VendorOffer>? DeserializeStock(string raw, ItemCatalog catalog)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SavedStock>(raw, JsonOpts);
            if (saved?.Offers is null) return null;
            var result = new List<VendorOffer>(saved.Offers.Count);
            foreach (var entry in saved.Offers)
            {
                if (catalog.ByHash(entry.Item.Type) is not { Supported: true }) continue;
                var restored = CharacterSaves.FromSaved(entry.Item, catalog) with
                {
                    Price = entry.Price is null ? [] : [.. entry.Price.Select(p => (p.Currency, p.Amount))],
                };
                result.Add(new VendorOffer(
                    Token: entry.Token,
                    SlotIndex: entry.SlotIndex,
                    X: entry.X,
                    Y: entry.Y,
                    Item: restored,
                    DiscountPct: entry.DiscountPct,
                    IsGamble: entry.IsGamble,
                    Haggle: entry.Haggle));
            }
            return result;
        }
        catch { return null; }
    }

    // --- Gwennen Gambling & Vendor Stock Generation ---

    /// <summary>Rolls Gwennen's gamble outcome for <paramref name="baseType"/> at <paramref name="level"/>:
    /// retail-informed Unique roll (including Expedition Ward uniques on matching Ward bases), weighted Normal / Magic /
    /// Rare rarity, and small chances for Shaper/Elder/Conqueror influence, quality, or corruption.</summary>
    public static Item RollGambleOutcome(Player player, ItemCatalog.BaseType baseType, byte level, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);

        double uniquePct = LootConstants.Get("expedition.gamble.unique_chance_pct", 8);
        if (league.HardMode) uniquePct *= 0.4;
        if (rng.NextDouble() * 100.0 < uniquePct)
        {
            bool isWardBase = baseType.Tags.Contains("ward_armour");
            var matching = uniques.All
                .Where(u => u.BaseTypeId.Equals(baseType.Id, StringComparison.OrdinalIgnoreCase)
                    && (drops.IsDropEligibleUnique(u, level, context)
                        || (isWardBase && GwennenExpeditionUniques.Contains(u.Name))))
                .ToArray();
            if (matching.Length > 0
                && drops.PickUnique(matching, rng, level, context) is { } chosen
                && uniques.Create(chosen, rng) is { } uniqueItem)
            {
                return uniqueItem with { ItemLevel = level, Identified = true };
            }
        }

        var (sockets, links) = catalog.DropSockets(baseType, level, rng);
        byte quality = baseType.Components.Contains("Quality") && rng.Next(100) < 15
            ? (byte)rng.Next(1, 21) : (byte)0;
        ItemInfluence influence = level >= 68
            && !baseType.Components.Contains("Flask")
            && baseType.Class is not ("Jewel" or "AbyssJewel")
            && rng.Next(100) < 4
            ? GambleInfluences[rng.Next(GambleInfluences.Length)] : ItemInfluence.None;

        var item = ItemCatalog.Create(baseType, sockets, links, random: rng) with
        {
            ItemLevel = level,
            Quality = quality,
            Influences = influence,
        };

        int rarityRoll = rng.Next(100);
        ItemRarity rarity = rarityRoll < 20 ? ItemRarity.Normal : rarityRoll < 55 ? ItemRarity.Magic : ItemRarity.Rare;
        if (rarity != ItemRarity.Normal)
            item = rolls.Roll(item, rarity, rng);
        item = item with { Identified = true };

        // Small retail-like Gwennen chance (~5%) for a corrupted gamble outcome.
        if (baseType.CanBeCorrupted && rng.Next(100) < 5
            && VaalCorruption.Apply(catalog, rolls, uniques, maps: null, uniqueWeight: null, item, rng) is { } corrupted
            && !ReferenceEquals(corrupted, VaalCorruption.Destroyed))
        {
            item = corrupted with { Identified = true };
        }

        return item;
    }

    static List<VendorOffer> RollVendorOffers(Player player, VendorKind kind, Random rng)
    {
        int level = VendorItemLevel(player);
        bool hardMode = LeagueFor(player).HardMode;
        var raw = new List<(Item Item, byte DiscountPct, bool IsGamble)>();

        switch (kind)
        {
            case VendorKind.Tujen:
                foreach (var item in ExpeditionTujen.RollStock(player, level, hardMode, rng))
                    raw.Add((item, 0, false));
                break;

            case VendorKind.Rog:
                foreach (var item in ExpeditionRog.RollStock(player, level, hardMode, rng))
                    raw.Add((item, 0, false));
                break;

            case VendorKind.Gwennen:
                foreach (var item in RollGwennenStock(player, level, hardMode, rng))
                    raw.Add((item, 0, true));
                break;

            case VendorKind.Dannig:
                raw.AddRange(RollDannigStock(player, level, hardMode, rng));
                break;
        }

        return ArrangeOffers(raw, kind, rng);
    }

    static List<Item> RollGwennenStock(Player player, int level, bool hardMode, Random rng)
    {
        var catalog = ItemsFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var vendorPools = PoolsFor(catalog);
        var artifacts = pools.Artifacts[(int)VendorKind.Gwennen];

        // ExpeditionNPCs row 0 (Gambler): 16 items normal, 10 Ruthless.
        int count = hardMode ? 10 : 16;
        var eq = vendorPools.EquipmentWithWard.Where(t => t.DropLevel <= level).ToArray();
        if (eq.Length == 0) eq = vendorPools.EquipmentWithWard;
        var ward = vendorPools.WardArmour.Where(t => t.DropLevel <= level).ToArray();
        var result = new List<Item>(count);

        for (int i = 0; i < count && eq.Length > 0; i++)
        {
            var type = ward.Length > 0 && rng.Next(100) < 12
                ? ward[rng.Next(ward.Length)]
                : eq[rng.Next(eq.Length)];
            var (sockets, links) = catalog.DropSockets(type, level, rng);
            var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level, Identified = true };
            int tier = type.DropLevel >= 72 ? 3 : type.DropLevel >= 58 ? 2 : type.DropLevel >= 35 ? 1 : 0;
            int cost = tier switch
            {
                0 => rng.Next(15, 45),
                1 => rng.Next(15, 42),
                2 => rng.Next(12, 36),
                _ => rng.Next(8, 26),
            };
            result.Add(Priced(artifacts, item, tier, cost));
        }

        return result;
    }

    static List<VendorOffer> AddDannigBaseExchanges(Player player, List<VendorOffer> paidOffers)
    {
        var artifacts = ExpeditionTables.RewardsFor(ItemsFor(player)).Artifacts;
        var sun = artifacts[(int)VendorKind.Dannig];
        var raw = new List<(Item Item, byte DiscountPct, bool IsGamble)>();
        for (int faction = 0; faction < (int)VendorKind.Dannig; faction++)
        {
            for (int tier = 0; tier < sun.Length; tier++)
            {
                if (sun[tier] is null || artifacts[faction][tier] is not { } type) continue;
                // Each tier's exchange stack cannot exceed its CurrencyItems StackSize (Exceptional is 5,000, Grand 25,000).
                int cap = ArtifactOfferStackCap(type);
                var item = ItemCatalog.Create(type) with { StackSize = (ushort)cap };
                raw.Add((Priced(sun, item, tier, cap), 0, false));
            }
        }
        return ArrangeOffers(raw, VendorKind.Dannig, Random.Shared, paidOffers);
    }

    static List<(Item Item, byte DiscountPct, bool IsGamble)> RollDannigStock(Player player, int level, bool hardMode, Random rng)
    {
        var catalog = ItemsFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var sunArtifacts = pools.Artifacts[(int)VendorKind.Dannig];
        var result = new List<(Item, byte, bool)>();

        // 1. Weighted random subset of other-faction artifact exchanges (6..10 normal, 3..5 Ruthless — NOT all 12 every time!).
        var candidates = new List<(int Faction, int Tier, int Weight)>();
        int[] tierWeights = [35, 30, 22, 13];
        for (int f = 0; f < 3; f++)
        {
            for (int t = 0; t < 4; t++)
            {
                if (pools.Artifacts[f][t] is not null && sunArtifacts[t] is not null)
                    candidates.Add((f, t, tierWeights[t]));
            }
        }

        int artifactOffers = Math.Min(candidates.Count, hardMode ? rng.Next(3, 6) : rng.Next(6, 11));
        for (int i = 0; i < artifactOffers && candidates.Count > 0; i++)
        {
            int totalW = candidates.Sum(c => c.Weight);
            int roll = rng.Next(totalW);
            int pickIdx = 0;
            for (int c = 0; c < candidates.Count; c++)
            {
                roll -= candidates[c].Weight;
                if (roll < 0) { pickIdx = c; break; }
            }
            var (f, t, _) = candidates[pickIdx];
            candidates.RemoveAt(pickIdx);

            var otherArt = pools.Artifacts[f][t]!;
            int qty = t switch
            {
                0 => hardMode ? rng.Next(15, 40) : rng.Next(30, 81),
                1 => hardMode ? rng.Next(10, 30) : rng.Next(20, 56),
                2 => hardMode ? rng.Next(6, 20) : rng.Next(10, 36),
                _ => hardMode ? rng.Next(3, 10) : rng.Next(5, 19),
            };
            byte discountPct = RollDannigDiscountPct(rng);
            uint fullCost = ComputeDannigExchangeCost((uint)qty, discountPct);
            var item = Priced(sunArtifacts, ItemCatalog.Create(otherArt) with { StackSize = (ushort)qty }, t, (int)fullCost);
            result.Add((item, discountPct, false));
        }

        // 2. Weighted random subset of other-faction reroll currencies (1..3 normal, 0..2 Ruthless).
        // Each offer is StackSize = 1 so clicking uses direct Item.Price instead of the 1:1 artifact exchange modal.
        int rerollCount = hardMode ? rng.Next(0, 3) : rng.Next(1, 4);
        var rerollFactions = Enumerable.Range(0, 3).Where(f => pools.Rerolls[f] is not null).ToList();
        for (int i = 0; i < rerollCount && rerollFactions.Count > 0; i++)
        {
            int idx = rng.Next(rerollFactions.Count);
            int f = rerollFactions[idx];
            rerollFactions.RemoveAt(idx);
            var reroll = pools.Rerolls[f]!;
            byte discountPct = RollDannigDiscountPct(rng);
            int baseCost = rng.Next(24, 46);
            int discountedCost = Math.Max(8, baseCost - baseCost * discountPct / 100);
            var item = Priced(sunArtifacts, ItemCatalog.Create(reroll) with { StackSize = 1 }, 2, discountedCost);
            result.Add((item, 0, false));
        }

        // 3. Rare discounted Expedition Logbooks (0..2 normal: 35% 0, 45% 1, 20% 2; rarer in Ruthless).
        int bookRoll = rng.Next(100);
        int bookCount = hardMode ? (bookRoll < 70 ? 0 : 1) : (bookRoll < 35 ? 0 : bookRoll < 80 ? 1 : 2);
        int bookLevel = Math.Clamp(level, 1, 83);
        for (int b = 0; b < bookCount; b++)
        {
            if (ExpeditionLogbooks.Create(bookLevel, rng, false) is not { } book) continue;
            byte discountPct = RollDannigDiscountPct(rng);
            int tier = rng.Next(100) < 60 ? 3 : 2;
            int baseCost = tier == 3 ? rng.Next(38, 78) : rng.Next(55, 110);
            int discountedCost = Math.Max(15, baseCost - baseCost * discountPct / 100);
            result.Add((Priced(sunArtifacts, book, tier, discountedCost), 0, false));
        }

        return result;
    }

    static byte RollDannigDiscountPct(Random rng)
    {
        int r = rng.Next(100);
        if (r < 25) return 0;
        if (r < 65) return (byte)rng.Next(5, 16);
        if (r < 90) return (byte)rng.Next(16, 26);
        return (byte)rng.Next(26, 36);
    }

    static List<VendorOffer> ArrangeOffers(IReadOnlyList<(Item Item, byte DiscountPct, bool IsGamble)> raw,
        VendorKind kind, Random rng, IReadOnlyList<VendorOffer>? paidDannigOffers = null)
    {
        int w = NpcShops.Tab.Width, h = NpcShops.Tab.Height;
        bool[,] used = new bool[w, h];
        var placed = new List<VendorOffer>(raw.Count + (paidDannigOffers?.Count ?? 0));
        int slotIndex = 0;
        if (paidDannigOffers is not null)
        {
            foreach (var offer in paidDannigOffers)
            {
                var shape = ShapeOf(offer.Item) ?? new(1, 1, "");
                for (int x = offer.X; x < offer.X + shape.Width; x++)
                    for (int y = offer.Y; y < offer.Y + shape.Height; y++)
                        used[x, y] = true;
                placed.Add(offer);
                slotIndex = Math.Max(slotIndex, offer.SlotIndex + 1);
            }
        }

        foreach (var (item, discountPct, isGamble) in raw)
        {
            if (kind == VendorKind.Tujen && slotIndex >= ExpeditionTujen.MaxSlots) break;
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

                    ExpeditionTujen.HaggleState? haggle = null;
                    if (kind == VendorKind.Tujen)
                    {
                        uint ask = item.Price is { Count: > 0 } p ? Math.Max(1u, p[0].Amount) : 10u;
                        haggle = ExpeditionTujen.CreateHaggleState(ask, rng);
                    }

                    placed.Add(new VendorOffer(
                        Token: Guid.NewGuid(),
                        SlotIndex: slotIndex++,
                        X: (byte)x,
                        Y: (byte)y,
                        Item: item,
                        DiscountPct: discountPct,
                        IsGamble: isGamble,
                        Haggle: haggle,
                        IsBaseExchange: paidDannigOffers is not null));
                    fit = true;
                }
            }
        }
        return placed;
    }
}

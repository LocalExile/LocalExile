using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The free unique of the Nameless Seer (River's End) and of Ipaatiki (Forgotten Shrine, twice corrupted): the NPC "will
/// always offer one free unique item from a random selection" (poewiki, R7.2), not influenced by item rarity or quantity.
/// The selection is shown in the native vendor window (the Expedition vendors' path: a tab with explicit empty prices, bought with
/// C→S 0x88/0x8a); taking one item consumes the Anomaly, closing the window keeps it (the selection is saved per Anomaly
/// on the account, so it is the same on the next visit).
/// </summary>
public static partial class AtlasAnomalies
{
    /// <summary>
    /// Selection size: the wiki states only "a random selection"; retail clips show 8-13 distinct uniques, so each
    /// anomaly rolls a persisted count in that range (local estimate). The version key re-rolls old 3-item saves.
    /// </summary>
    public const int GiftOfferMin = 8, GiftOfferMax = 13;
    /// <summary>Source-compatibility alias for callers compiled against the old constant; the gift range is
    /// <see cref="GiftOfferMin"/>..<see cref="GiftOfferMax"/> and Cadiro uses an explicit count of 3.</summary>
    [Obsolete("Use GiftOfferMin/GiftOfferMax or an explicit count (Cadiro keeps 3).")]
    public const int OfferSize = 3;
    /// <summary>The unique pool's item level: the Anomaly areas are level 83, so uniques that drop at 83.</summary>
    const int OfferLevel = 83;
    const uint OfferTabId = NpcShops.FirstTabId + 0x30;
    const string OfferKeyPrefix = "atlas.anomalyOffer.", OfferVersionKeyPrefix = "atlas.anomalyOfferVersion.";
    const string OfferVersion = "2";

    static readonly JsonSerializerOptions OfferJson = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    sealed class ActiveOffer(InstanceState instance, NpcDialogue dialogue, bool corrupted, Dictionary<uint, InventoryItem> offers)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public InstanceState Instance { get; } = instance;
        public NpcDialogue Dialogue { get; } = dialogue;
        public bool Corrupted { get; } = corrupted;
        public Dictionary<uint, InventoryItem> Offers { get; } = offers;
        public uint Revision;
    }

    // The window a player has open, emptied with the module's unload; it closes with the dialogue and when the player leaves.
    static readonly Store<Player, ActiveOffer> ActiveOffers = new();

    static bool OfferWindowOpen(Player player, ActiveOffer? expected = null)
    {
        lock (player.Npcs)
            return ActiveOffers.TryGetValue(player, out var active) && (expected is null || active == expected)
                && active.Dialogue.Current() && ReferenceEquals(active.Instance, player.Instance)
                && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.NpcWindowOpen
                && player.Shop is null && player.Sale is null && player.ModuleWindow is null
                && !Volatile.Read(ref player.BenchOpen) && !player.StashOpen && !player.GuildStashOpen
                && !player.TradeStashOpen;
    }

    static Task ClearOfferWindow(Player player)
    {
        lock (player.Npcs) ActiveOffers.Remove(player);
        return Task.CompletedTask;
    }

    static string OfferKey(int lqf) => OfferKeyPrefix + lqf;
    static string OfferVersionKey(int lqf) => OfferVersionKeyPrefix + lqf;

    static string GiftDiscovery(int flag) => OfferKey(flag) + ".discovery";

    // NPCTalk 3529 and 3530 require IsMapOwner. A later discovery must not revive an old
    // instance or vendor window. Legacy discoveries and their active runs both lack an id.
    static bool CurrentGiftOwner(Player player, out int flag)
    {
        flag = RunAnomalyLqf(player) ?? 0;
        if (!OwnsAnomalyRun(player) || !player.Character.LeagueQuestFlags.Contains(flag)) return false;
        string key = GiftDiscovery(flag);
        return PersonalStashOf(player).ModuleData(key) == MapDevice.ForInstance(player)?.ContentData?.GetValueOrDefault(key);
    }

    /// <summary>The Anomaly's owner when this encounter may still pay out: the Atlas, the saved selection and the box
    /// progress are the run owner's (as <see cref="ClearInstanceAnomaly"/> consumes it from them), so the owner must be
    /// online and still have the Anomaly. A player without it (a party member, an old instance whose gift was taken
    /// elsewhere) gets a chat line and nothing.</summary>
    static async Task<Player?> LiveAnomalyOwner(Player player, EncounterState state)
    {
        if (state.AnomalyLqf > 0 && RunOwner(player) is { } owner && owner.Character.LeagueQuestFlags.Contains(state.AnomalyLqf))
            return owner;
        await PlayerOf(player).Tell("This Anomaly is no longer open on its owner's Atlas.");
        return null;
    }

    // AtlasNode 171–173 / MapDeviceRecipes 79–81 are separate offers in one Forgotten Shrine.
    static bool GiftType(ItemCatalog.BaseType type, string? invitation) => invitation switch
    {
        "RandomContentVaalTraderJewellery" => CurrencyEffects.IsJewellery(type),
        "RandomContentVaalTraderWeapons" => type.Tags.Contains("weapon"),
        "RandomContentVaalTraderArmour" => type.Tags.Contains("armour"),
        _ => true,
    };

    /// <summary>Rolls <paramref name="count"/> different uniques: drop-enabled at level <see cref="OfferLevel"/> (the drop
    /// roller's eligibility and weights, with the area's IIQ/IIR not applied: nothing here reads them), each twice
    /// corrupted for Ipaatiki (<see cref="VaalCorruption.CorruptTwice"/>, estimated). Ipaatiki's pool is corruptible
    /// equipment only: unique jewels (ItemClasses CanBeDoubleCorrupted is set for them) are left out as local policy, since
    /// their corruption implicits are another domain; flasks, gems and maps do not take it. The Seer/Ipaatiki callers pass
    /// the gift count; Cadiro passes 3.</summary>
    internal static List<Item> RollOffer(Player player, bool twiceCorrupted, Random rng, int count = GiftOfferMin, string? invitation = null)
    {
        var catalog = ItemsFor(player);
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var pool = uniques.All.Where(d => drops.IsDropEligibleUnique(d, OfferLevel, context)
            && catalog.Find(d.BaseTypeId) is { Supported: true } type && ItemDrops.Droppable(type)
            && (!twiceCorrupted || GiftType(type, invitation) && type.CanBeCorrupted && type.CanBeMirrored && type.Class is not ("Jewel" or "AbyssJewel")
                && type.Components.Contains("Mods") && !type.Components.Contains("Flask"))).ToList();
        var result = new List<Item>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 600 && result.Count < count && pool.Count > 0; attempt++)
        {
            // Only positive weights: a null pick (the weights add up to less than the roll) is rolled again.
            if (drops.PickUnique(pool, rng, OfferLevel, context) is not { } def) continue;
            if (names.Contains(def.Name) || uniques.Create(def with { ItemLevel = OfferLevel }, rng) is not { } item) continue;
            item = item with { Identified = true };
            if (twiceCorrupted)
            {
                if (VaalCorruption.CorruptTwice(catalog, RollsFor(player), item, rng) is not { } corrupted) continue;
                item = corrupted;
            }
            names.Add(def.Name);
            result.Add(item);
        }
        return result;
    }

    static bool FitsOfferGrid(IReadOnlyList<Item> items, ItemCatalog catalog)
    {
        try
        {
            QuestRewardCatalog.Arrange(items.Select((item, index) => ((uint)(index + 1), item)), catalog);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    static List<Item> FitOfferGrid(List<Item> items, ItemCatalog catalog)
    {
        var fitted = new List<Item>(items);
        while (fitted.Count > 0 && !FitsOfferGrid(fitted, catalog)) fitted.RemoveAt(fitted.Count - 1);
        return fitted;
    }

    /// <summary>The Anomaly's saved selection, or a new one (saved). A selection the game data can no longer read,
    /// or one whose items exceed the 12x11 vendor grid, is rolled again into a fitting selection.</summary>
    static List<Item> LoadOrRollOffer(Player player, Player owner, int lqf, bool twiceCorrupted)
    {
        var stash = PersonalStashOf(owner);
        var catalog = ItemsFor(player);
        if (stash.ModuleData(OfferVersionKey(lqf)) == OfferVersion
            && stash.ModuleData(OfferKey(lqf)) is { Length: > 0 } saved)
        {
            try
            {
                var read = JsonSerializer.Deserialize<List<CharacterSaves.SavedItem>>(saved, OfferJson)!
                    .Select(s => CharacterSaves.FromSaved(s, catalog)).ToList();
                if (read.Count > 0 && FitsOfferGrid(read, catalog)) return read;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or OverflowException) { }
        }
        var rng = Random.Shared;
        var rolled = FitOfferGrid(RollOffer(player, twiceCorrupted, rng,
            rng.Next(GiftOfferMin, GiftOfferMax + 1), FindByLqf(lqf)?.Id), catalog);
        if (rolled.Count > 0)
        {
            stash.ChangeModuleData(OfferKey(lqf), _ => JsonSerializer.Serialize(
                rolled.Select(i => CharacterSaves.ToSaved(i, catalog.Mods)).ToList(), OfferJson));
            stash.ChangeModuleData(OfferVersionKey(lqf), _ => OfferVersion);
        }
        return rolled;
    }

    /// <summary>Opens the NPC's selection as a vendor window (S→C 0x00c0 + 0x008c) while the dialogue is open.</summary>
    static async Task OpenOfferAsync(NpcDialogue dialogue, EncounterState state, bool twiceCorrupted)
    {
        var player = dialogue.Player;
        uint npcObject = dialogue.Id;
        if (await LiveAnomalyOwner(player, state) is not { } owner) return;
        var offered = LoadOrRollOffer(player, owner, state.AnomalyLqf, twiceCorrupted);
        if (offered.Count == 0 || player.Instance is not { } instance || npcObject == 0)
        {
            await PlayerOf(player).Tell("There is nothing on offer.");
            return;
        }
        var items = ItemsOf(player);
        var arranged = QuestRewardCatalog.Arrange(offered.Select(i => (items.NewItemId(), i)), ItemsFor(player));
        var active = new ActiveOffer(instance, dialogue, twiceCorrupted, arranged.ToDictionary(i => i.Id));
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Sale is not null || state.Cleared) return;
            ActiveOffers.AddOrUpdate(player, active);
            player.Shop = null;
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
            global::Game.CloseBenchState(player);
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        bool Current() => OfferWindowOpen(player, active);
        string title = twiceCorrupted ? "Ipaatiki's Gift" : "The Nameless Seer's Gift";
        var display = arranged.Select(i => i with { Item = i.Item with { ExplicitEmptyPrice = true } }).ToArray();
        await Send(player, InstanceInventories.AddInventory(OfferTabId, NpcShops.Tab, NpcShops.Manager, display),
            $"0x00c0 Anomaly offer tab {OfferTabId} ({title}): {arranged.Count} item(s)", still: Current);
        await Send(player, InstanceNpcs.Dialogue(npcObject, 0, false, [OfferTabId], [new InstanceNpcs.Choice(0, title)]),
            $"0x008c open {title}", still: Current);
    }

    static async Task<bool> HandleOfferBuy(Player player, byte[] bytes)
    {
        if (!OfferWindowOpen(player)) return false;
        if (InstanceNpcs.BuyLength(bytes) is null) return true;
        var buy = InstanceNpcs.ReadBuy(bytes);
        if (PlayerInventories.Row(buy.InventoryId) is byte row)
            await TakeOfferAsync(player, buy.ItemId, row, buy.X, buy.Y);
        return true;
    }

    static async Task<bool> HandleOfferCtrlBuy(Player player, byte[] bytes)
    {
        if (!OfferWindowOpen(player)) return false;
        if (InstanceNpcs.CtrlBuyLength(bytes) is null) return true;
        await TakeOfferAsync(player, InstanceNpcs.ReadCtrlBuy(bytes).ItemId);
        return true;
    }

    // Normal buys name the destination. Only Ctrl-click searches the bags for space.
    static async Task TakeOfferAsync(Player player, uint offerId, byte? destination = null, byte x = 0, byte y = 0)
    {
        if (!ActiveOffers.TryGetValue(player, out var active)
            || player.Instance is not { } instance || !Instances.TryGetValue(instance, out var state)) return;
        await active.Gate.WaitAsync();
        bool gateReleased = false;
        void ReleaseGateOnce() { if (!gateReleased) { gateReleased = true; active.Gate.Release(); } }
        try
        {
            if (state.Cleared || !OfferWindowOpen(player, active) || !GameEvents.AllowsLoot(player)
                || !active.Offers.TryGetValue(offerId, out var offer)) return;
            if (await LiveAnomalyOwner(player, state) is not { } owner) return;
            var items = ItemsOf(player);
            var item = offer.Item with { Price = [] };
            byte row = destination ?? PlayerInventories.MainInventory;
            bool expanded = ExpandedInventoryGranted(player);
            if (destination is null)
            {
                if (ShapeOf(item) is not { } shape) return;
                var cell = items.FreeCell(row, shape.Width, shape.Height, ShapeOf);
                if (cell is null && expanded)
                {
                    row = PlayerInventories.ExpandedInventory;
                    cell = items.FreeCell(row, shape.Width, shape.Height, ShapeOf);
                }
                if (cell is not { } at)
                {
                    await PlayerOf(player).Tell("Not enough room in your inventory for this item.");
                    return;
                }
                (x, y) = at;
            }

            bool taken = false;
            var ownerStash = PersonalStashOf(owner);
            var itemLimits = PlayerInventories.ResolveStackLimits(item, ShapeOf);
            PlayerInventories.Placement? Claim()
            {
                lock (player.Npcs)
                    return OfferWindowOpen(player, active) ? Saves.Atomically(ClaimLocked) : null;
            }
            PlayerInventories.Placement? ClaimLocked()
            {
                if (!CurrentGiftOwner(player, out int flag) || flag != state.AnomalyLqf || !ownerStash.LeagueQuestFlags.Contains(flag))
                { taken = true; return null; }
                PlayerInventories.Placement? placement;
                if (row == PlayerInventories.Cursor)
                {
                    if (items.Items(row).Count != 0) return null;
                    var placed = items.Add(row, 0, 0, item);
                    placement = new(row, placed, placed, null);
                }
                else
                {
                    placement = items.PlaceIncoming(row, x, y, item, ShapeOf, out _, itemLimits, expanded,
                        allowDisplace: row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory));
                    if (placement is null) return null;
                }
                ownerStash.ChangeModuleData(OfferKey(flag), _ => "");
                ownerStash.ChangeModuleData(OfferVersionKey(flag), _ => "");
                ownerStash.ChangeLeagueQuestFlags([flag], false);
                return placement;
            }
            if (!await ClaimNpcItemAt(player, item, row, x, y, Claim) && !taken) return;
            lock (player.Npcs)
            {
                if (ActiveOffers.TryGetValue(player, out var current) && current == active) ActiveOffers.Remove(player);
                state.Cleared = true;
            }
            ReleaseGateOnce();
            if (taken)
            {
                await PlayerOf(player).Tell("This Anomaly is no longer open on its owner's Atlas.");
                return;
            }
            await global::Game.SyncLeagueQuestFlagsFromStash(owner, [state.AnomalyLqf]);
            await Send(player, InstanceItems.InventoryChange(OfferTabId, ++active.Revision, [.. active.Offers.Keys], [], NpcShops.Manager),
                "0x00bf Anomaly offer: the other items removed", still: active.Dialogue.Current);
            await TransitionAnomalyDealerAsync(player, active.Corrupted ? VaalUniqueDealerPath : NamelessSeerPath);
            if (active.Dialogue.TryClose() is { } closed)
                await closed.SendClose("0x0084 close Anomaly dealer dialogue after the gift");
            await ClearInstanceAnomaly(player, state);
            await PlayerOf(player).Tell(active.Corrupted ? "Ipaatiki grants you a twice corrupted Vaal gift." : "The Nameless Seer grants you a gift.");
        }
        finally { ReleaseGateOnce(); }
    }
}

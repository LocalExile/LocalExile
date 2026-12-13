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
    /// <summary>Selection size: not stated by the wiki (local policy, unknown-source).</summary>
    public const int OfferSize = 3;
    /// <summary>The unique pool's item level: the Anomaly areas are level 83, so uniques that drop at 83.</summary>
    const int OfferLevel = 83;
    const uint OfferTabId = NpcShops.FirstTabId + 0x30;
    const string OfferKeyPrefix = "atlas.anomalyOffer.";

    static readonly JsonSerializerOptions OfferJson = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    sealed class ActiveOffer(InstanceState instance, uint npcObject, bool corrupted, Dictionary<uint, InventoryItem> offers)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public InstanceState Instance { get; } = instance;
        public uint NpcObject { get; } = npcObject;
        public bool Corrupted { get; } = corrupted;
        public Dictionary<uint, InventoryItem> Offers { get; } = offers;
        public uint Revision;
    }

    // The window a player has open, emptied with the module's unload; it closes with the dialogue and when the player leaves.
    static readonly Store<Player, ActiveOffer> ActiveOffers = new();

    static bool OfferWindowOpen(Player player) =>
        ActiveOffers.TryGetValue(player, out var active) && ReferenceEquals(active.Instance, player.Instance)
        && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.Shop is null && player.ModuleWindow is null
        && !player.BenchOpen && !player.StashOpen && !player.GuildStashOpen && !player.TradeStashOpen;

    static Task ClearOfferWindow(Player player)
    {
        ActiveOffers.Remove(player);
        return Task.CompletedTask;
    }

    static string OfferKey(int lqf) => OfferKeyPrefix + lqf;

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

    /// <summary>Rolls <see cref="OfferSize"/> different uniques: drop-enabled at level <see cref="OfferLevel"/> (the drop
    /// roller's eligibility and weights, with the area's IIQ/IIR not applied: nothing here reads them), each twice
    /// corrupted for Ipaatiki (<see cref="VaalCorruption.CorruptTwice"/>, estimated). Ipaatiki's pool is corruptible
    /// equipment only: unique jewels (ItemClasses CanBeDoubleCorrupted is set for them) are left out as local policy, since
    /// their corruption implicits are another domain; flasks, gems and maps do not take it.</summary>
    internal static List<Item> RollOffer(Player player, bool twiceCorrupted, Random rng, int count = OfferSize, string? invitation = null)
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
        for (int attempt = 0; attempt < 300 && result.Count < count && pool.Count > 0; attempt++)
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

    /// <summary>The Anomaly's saved selection, or a new one (saved). A selection the game data can no longer read is
    /// rolled again.</summary>
    static List<Item> LoadOrRollOffer(Player player, Player owner, int lqf, bool twiceCorrupted)
    {
        var stash = PersonalStashOf(owner);
        var catalog = ItemsFor(player);
        if (stash.ModuleData(OfferKey(lqf)) is { Length: > 0 } saved)
        {
            try
            {
                var read = JsonSerializer.Deserialize<List<CharacterSaves.SavedItem>>(saved, OfferJson)!
                    .Select(s => CharacterSaves.FromSaved(s, catalog)).ToList();
                if (read.Count > 0) return read;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or OverflowException) { }
        }
        var rolled = RollOffer(player, twiceCorrupted, Random.Shared, invitation: FindByLqf(lqf)?.Id);
        if (rolled.Count > 0)
            stash.ChangeModuleData(OfferKey(lqf), _ => JsonSerializer.Serialize(
                rolled.Select(i => CharacterSaves.ToSaved(i, catalog.Mods)).ToList(), OfferJson));
        return rolled;
    }

    /// <summary>Opens the NPC's selection as a vendor window (S→C 0x00c0 + 0x008c) while the dialogue is open.</summary>
    static async Task OpenOfferAsync(Player player, EncounterState state, bool twiceCorrupted)
    {
        if (await LiveAnomalyOwner(player, state) is not { } owner) return;
        var offered = LoadOrRollOffer(player, owner, state.AnomalyLqf, twiceCorrupted);
        if (offered.Count == 0 || player.Instance is not { } instance || player.TalkingTo == 0)
        {
            await PlayerOf(player).Tell("There is nothing on offer.");
            return;
        }
        var items = ItemsOf(player);
        var arranged = QuestRewardCatalog.Arrange(offered.Select(i => (items.NewItemId(), i)), ItemsFor(player));
        var npcObject = player.TalkingTo;
        ActiveOffers.AddOrUpdate(player, new ActiveOffer(instance, npcObject, twiceCorrupted, arranged.ToDictionary(i => i.Id)));
        player.Shop = null;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        string title = twiceCorrupted ? "Ipaatiki's Gift" : "The Nameless Seer's Gift";
        var display = arranged.Select(i => i with { Item = i.Item with { ExplicitEmptyPrice = true } }).ToArray();
        await Send(player, InstanceInventories.AddInventory(OfferTabId, NpcShops.Tab, NpcShops.Manager, display),
            $"0x00c0 Anomaly offer tab {OfferTabId} ({title}): {arranged.Count} item(s)");
        player.InNpcTalk = false;
        await Send(player, InstanceNpcs.Dialogue(npcObject, 0, false, [OfferTabId], [new InstanceNpcs.Choice(0, title)]),
            $"0x008c open {title}");
    }

    static async Task<bool> HandleOfferBuy(Player player, byte[] bytes)
    {
        if (!OfferWindowOpen(player)) return false;
        if (InstanceNpcs.BuyLength(bytes) is null) return true;
        await TakeOfferAsync(player, InstanceNpcs.ReadBuy(bytes).ItemId);
        return true;
    }

    static async Task<bool> HandleOfferCtrlBuy(Player player, byte[] bytes)
    {
        if (!OfferWindowOpen(player)) return false;
        if (InstanceNpcs.CtrlBuyLength(bytes) is null) return true;
        await TakeOfferAsync(player, InstanceNpcs.ReadCtrlBuy(bytes).ItemId);
        return true;
    }

    /// <summary>Gives the chosen item (main inventory, else the expanded one), removes the others, ends the dialogue and
    /// consumes the Anomaly.</summary>
    static async Task TakeOfferAsync(Player player, uint offerId)
    {
        if (!ActiveOffers.TryGetValue(player, out var active)
            || player.Instance is not { } instance || !Instances.TryGetValue(instance, out var state)) return;
        await active.Gate.WaitAsync();
        try
        {
            if (!ActiveOffers.TryGetValue(player, out var still) || !ReferenceEquals(still, active) || state.Cleared
                || !OfferWindowOpen(player) || player.TalkingTo != active.NpcObject || !GameEvents.AllowsLoot(player)
                || !active.Offers.TryGetValue(offerId, out var offer)) return;
            if (await LiveAnomalyOwner(player, state) is not { } owner) return;
            var items = ItemsOf(player);
            var item = offer.Item with { Price = [] };
            var shape = ShapeOf(item) ?? new(1, 1, "");
            byte row = PlayerInventories.MainInventory;
            InventoryItem? placed = null;
            bool taken = false;
            var ownerStash = PersonalStashOf(owner);
            Saves.Atomically(() =>
            {
                // Read again under the save lock: a party member or another instance of the Anomaly may have taken it.
                if (!CurrentGiftOwner(player, out int flag) || flag != state.AnomalyLqf || !ownerStash.LeagueQuestFlags.Contains(flag))
                { taken = true; return; }
                var cell = items.FreeCell(row, shape.Width, shape.Height, ShapeOf);
                if (cell is null && ExpandedInventoryGranted(player))
                {
                    row = PlayerInventories.ExpandedInventory;
                    cell = items.FreeCell(row, shape.Width, shape.Height, ShapeOf);
                }
                if (cell is not { } at || items.Add(row, at.X, at.Y, item) is not { } added) return;
                // The item, the saved selection and the Anomaly go together: a crash must not leave a repeatable gift.
                ownerStash.ChangeModuleData(OfferKey(state.AnomalyLqf), _ => "");
                ownerStash.ChangeLeagueQuestFlags([state.AnomalyLqf], false);
                placed = added;
            });
            if (taken)
            {
                ActiveOffers.Remove(player);
                state.Cleared = true;
                await PlayerOf(player).Tell("This Anomaly is no longer open on its owner's Atlas.");
                return;
            }
            if (placed is null)
            {
                await Send(player, InstanceChat.ChatLine("Not enough room in your inventory for this item."),
                    "0x0017 Anomaly offer inventory full");
                return;
            }
            ActiveOffers.Remove(player);
            state.Cleared = true;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], [placed]),
                $"0x00bf Anomaly offer item {placed.Id} into row {row} at ({placed.X}, {placed.Y})");
            await Send(player, InstanceItems.InventoryChange(OfferTabId, ++active.Revision, [.. active.Offers.Keys], [], NpcShops.Manager),
                "0x00bf Anomaly offer: the other items removed");
            await TransitionAnomalyDealerAsync(player, active.Corrupted ? VaalUniqueDealerPath : NamelessSeerPath);
            if (player.TalkingTo != 0)
            {
                player.TalkingTo = 0;
                player.InNpcTalk = false;
                await Send(player, InstanceNpcs.Talk(0), "0x0084 close Anomaly dealer dialogue after the gift");
            }
            await ClearInstanceAnomaly(player, state);
            await PlayerOf(player).Tell(active.Corrupted ? "Ipaatiki grants you a twice corrupted Vaal gift." : "The Nameless Seer grants you a gift.");
        }
        finally { active.Gate.Release(); }
    }
}

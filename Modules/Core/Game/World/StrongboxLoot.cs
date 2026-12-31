using GameServer.Core.Protocol.Instance;
using static StrongboxCatalog;
using static Game;
using static Program;

/// <summary>
/// What an opened box drops: its base item count (<see cref="Definition.Items"/>) × (100 + <c>map_strongbox_item_quantity_+%</c>
/// + the box's <c>chest_item_quantity_+%</c>) / 100 × the league's item drop multiplier (a fraction is a chance of one more),
/// of the kind its Chests row names, at the area level plus the box's <c>chest_dropped_item_level_+</c>, through the
/// server's drop pipeline (<see cref="ItemDrops"/>, the item rolls). A box of no kind is the general table
/// (<see cref="ItemDrops.Container"/>). Then the contents its mods and the area add (additional normal, magic, rare and
/// unique items, utility flasks, Vaal gems, scarabs, fragments, a Vaal Orb), and what they do to every item (identified,
/// quality, sockets, links, mirrored copies; the atlas's "… are duplicated" stats).
/// </summary>
public static class StrongboxLoot
{
    // Artisan's: the quality currencies of the general currency table (ItemDrops.Currency), at their weights there.
    static readonly HashSet<string> QualityCurrency = new(StringComparer.Ordinal)
    {
        "Metadata/Items/Currency/CurrencyArmourQuality", "Metadata/Items/Currency/CurrencyWeaponQuality",
        "Metadata/Items/Currency/CurrencyFlaskQuality", "Metadata/Items/Currency/CurrencyGemQuality",
    };

    static readonly HashSet<string> ArmourClasses = new(StringComparer.Ordinal) { "Body Armour", "Helmet", "Gloves", "Boots", "Shield" };
    static readonly HashSet<string> JewelleryClasses = new(StringComparer.Ordinal) { "Ring", "Amulet", "Belt" };

    // Our own bound on the same-base rares and the Sacrifice fragments of one box (the client's mods give at most 10
    // and 5).
    const int MaxGrandmasterExtras = 64;
    // Our own bound on the Maelström Cell's full-stack cards (the client's mod gives at most 10).
    const int MaxFullStackCards = 64;

    /// <summary>The scarab stats of the "of Scarabs" suffixes (chest_drop_additional_&lt;word&gt;_scarabs) and the
    /// BaseItemTypes family (Metadata/Items/Scarabs/Scarab&lt;family&gt;…) each names.</summary>
    static readonly Dictionary<string, string> ScarabFamilies = new(StringComparer.Ordinal)
    {
        ["abyss"] = "Abyss", ["anarchy"] = "Anarchy", ["bestiary"] = "Beasts", ["betrayal"] = "Betrayal", ["beyond"] = "Beyond",
        ["blight"] = "Blight", ["breach"] = "Breach", ["cartography"] = "Maps", ["delirium"] = "Delirium",
        ["divination"] = "DivinationCards", ["domination"] = "Domination", ["essence"] = "Essence", ["expedition"] = "Expedition",
        ["harvest"] = "Harvest", ["incursion"] = "Incursion", ["influence"] = "Influence", ["legion"] = "Legion", ["misc"] = "Misc",
        ["reliquary"] = "Uniques", ["ritual"] = "Ritual", ["strongbox"] = "Strongbox", ["sulphite"] = "Sulphite",
        ["torment"] = "Torment", ["ultimatum"] = "Ultimatum",
    };

    /// <summary>The unique families a unique box's mods add one of, by stat: the warband caches' uniques and the Strange
    /// Barrel's poison uniques and Weylam's War Chest's pirate uniques, as poedb lists them (the client data names no
    /// family: https://poedb.tw/us/Mutewind_Cache, …/Redblade_Cache, …/Brinerot_Cache, …/Renegades_Cache,
    /// …/Strange_Barrel; Weylam's from …/Weylams_War_Chest's loot table, read as its pirate uniques).</summary>
    static readonly (string Stat, HashSet<string> Names)[] UniqueFamilies =
    [
        ("chest_drop_additional_cold_warband_uniques", ["Mutewind Pennant", "Mutewind Seal", "Mutewind Whispersteps"]),
        ("chest_drop_additional_fire_warband_uniques", ["Redblade Band", "Redblade Tramplers", "Redblade Banner"]),
        ("chest_drop_additional_lightning_warband_uniques", ["Brinerot Flag", "Brinerot Whalers", "Brinerot Mark"]),
        ("chest_drop_additional_chaos_warband_uniques", ["The Pariah", "Steppan Eard", "Broken Faith"]),
        ("chest_number_of_additional_spider_uniques_to_drop", ["Mark of the Doubting Knight", "Mortem Morsu", "Snakebite",
            "The Consuming Dark", "Bino's Kitchen Knife", "Dendrobate", "The Wasp Nest", "Coated Shrapnel", "Taproot",
            "The Embalmer", "Coralito's Signature"]),
        ("chest_number_of_additional_pirate_uniques_to_drop", ["Mao Kun", "Wheel of the Stormsail", "The Princess",
            "Fairgraves' Tricorne", "Roth's Reach", "Rotgut"]),
    ];

    /// <summary>A divination card's reward as world.db's divination_card_rewards gives it.</summary>
    public sealed record CardReward(string Card, string Kind, bool Corrupted);

    // One immutable record, so a reader never sees a new snapshot with the old rows (or none).
    sealed record CardRewardsCache(object Snapshot, IReadOnlyList<CardReward> Rows);

    static CardRewardsCache? _cardRewardsCache;

    static IReadOnlyList<CardReward> CardRewards()
    {
        if (GameData.Store is not { } store) return [];
        var snapshot = DropDataProvider.Default.Current;
        if (Volatile.Read(ref _cardRewardsCache) is { } cached && ReferenceEquals(cached.Snapshot, snapshot)) return cached.Rows;
        CardReward[] loaded =
        [
            .. store.LoadRows("divination_card_rewards", "card_id")
                .Where(r => Convert.ToInt64(r["enabled"]) != 0)
                .Select(r => new CardReward((string)r["card_id"]!, (string)r["reward_kind"]!, Convert.ToInt64(r["corrupted"]) != 0)),
        ];
        Volatile.Write(ref _cardRewardsCache, new CardRewardsCache(snapshot, loaded));
        return loaded;
    }

    internal static void AddCards(ItemCatalog catalog, int level, Random rng, List<ItemDrops.Drop> result,
        int count, Func<CardReward, bool> wanted)
    {
        if (count <= 0) return;
        var pool = CardRewards().Where(wanted).Select(r => catalog.Find(r.Card))
            .OfType<ItemCatalog.BaseType>().Where(t => t.Supported && t.DropLevel <= level).ToArray();
        if (pool.Length == 0) return;
        var weights = DropDataProvider.Default.Current.ItemWeights;
        var weighted = new List<(ItemCatalog.BaseType Type, double Weight)>(pool.Length);
        double total = 0;
        foreach (var card in pool)
        {
            if (weights.TryGetValue(("card", card.Id), out var row) && row is { Enabled: true, Weight: > 0 })
            {
                weighted.Add((card, row.Weight));
                total += row.Weight;
            }
        }
        for (int i = 0; i < count; i++)
        {
            ItemCatalog.BaseType type;
            if (total > 0)
            {
                double roll = rng.NextDouble() * total;
                type = weighted[^1].Type;
                for (int j = 0; j < weighted.Count; j++)
                {
                    if ((roll -= weighted[j].Weight) < 0) { type = weighted[j].Type; break; }
                }
            }
            else
            {
                type = pool[rng.Next(pool.Length)];
            }
            result.Add(new(ItemCatalog.Create(type) with { StackSize = 1 }, type));
        }
    }

    static ItemCatalog.BaseType[] DroppableVaalGems(ItemCatalog catalog, int level) =>
        catalog.All.Where(t => t.Supported && t.DropLevel <= level
            && t.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal)
            && t.Id != "Metadata/Items/Gems/SkillGemVaalPortal"
            && catalog.Gem(t) is { Variants: [{ Creatable: true }, ..] }).ToArray();

    static List<ItemDrops.Drop> RollAtziriVessel(Player player, int level, Random rng)
    {
        var catalog = ItemsFor(player);
        var vaal = DroppableVaalGems(catalog, level);
        var fragments = Enumerable.Range(1, 4).Select(i => catalog.Find($"Metadata/Items/MapFragments/CurrencyVaalFragment1_{i}"))
            .OfType<ItemCatalog.BaseType>().Where(t => t.Supported).ToArray();
        var contents = new List<ItemDrops.Drop>(8);
        for (int i = 0; i < 8; i++)
        {
            // shortcut: the two reward categories have no published split, replace the equal chance if measured.
            bool gem = vaal.Length > 0 && (fragments.Length == 0 || rng.Next(2) == 0);
            var pool = gem ? vaal : fragments;
            if (pool.Length == 0) break;
            var type = pool[rng.Next(pool.Length)];
            contents.Add(new(ItemCatalog.Create(type) with { ItemLevel = (byte)(gem ? 1 : level), Corrupted = gem }, type));
        }
        return contents;
    }

    /// <param name="corrupted">The box is corrupted (a Vaal Orb, <c>map_strongboxes_are_corrupted</c>): its non-stackable
    /// contents roll Vaal corruption outcomes (including white sockets, Vaal implicits, bricked rares with a 1/144
    /// corrupted 6-link chance on eligible 6-socket bases, corrupted maps, and corrupted/Vaal gems).</param>
    /// <param name="boxStat">A stat of the box's own mods (its implicits and rolled explicits).</param>
    public static List<ItemDrops.Drop> Roll(Player player, Definition box, Func<string, int> boxStat, int level,
        MapMods stats, Random rng, bool corrupted = false, (int X, int Y)? at = null)
    {
        if (box.Row == FindUnique(AtziriVessel)?.ChestRow) return RollAtziriVessel(player, level, rng);

        int Stat(string name) => Stats.Key(name) is uint key ? stats.Get(key) : 0;
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        var league = LeagueFor(player);
        var rules = league.Rules;
        var boxContext = DropContext.Strongbox(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        // The over-level penalty compares the character with the area's level, not with the box's raised item level.
        double dropPenalty = ItemDrops.DropPenaltyMultiplier(player.Pools.Level, level);
        level = Math.Clamp(level + Math.Max(0, boxStat("chest_dropped_item_level_+")), 1, 100);
        // Official PoE: Area/Map IIQ and IIR (including additive Eldritch Altars) scale Strongboxes; Player IIQ/IIR
        // NEVER apply to chests or strongboxes. Party quantity applies to eligible strongboxes except Cartographer's
        // (Map), Diviner's (Card), and fixed-content unique boxes (e.g. Vaults of Atziri).
        var (areaIiq, areaIir) = AreaQuantityRarityPct(player, stats, player.Instance);
        var boxLoot = LootModifiers.Neutral with { AreaIiqPct = areaIiq, AreaIirPct = areaIir };
        bool partyExempt = box.Kind is Contents.Map or Contents.Card || boxStat("chest_no_regular_drops") != 0
            || boxStat("map_disable_chest_drop_scaling") != 0;
        var scale = ContainerLoot.Of(player, boxLoot, partyExempt, at: at);
        int boxIiqPct = Stat("map_strongbox_item_quantity_+%") + boxStat("chest_item_quantity_+%") + boxStat("chest_hidden_item_quantity_+%");
        double quantity = box.Items
            * scale.Quantity(boxIiqPct)
            * Math.Max(0, rules.ItemDropMultiplier);
        // Items that ignore quantity bonuses keep a chance of 1 / (area and box quantity), without the base count.
        double nonPartyQuantity = scale.Quantity(boxIiqPct) / scale.Party.Quantity * Math.Max(0, rules.ItemDropMultiplier);
        int count = (int)Math.Clamp(Math.Floor(quantity) + (rng.NextDouble() < quantity - Math.Floor(quantity) ? 1 : 0), 1, ItemDrops.MaxContainerItems);
        // The box's "more rarity" on top of its hidden rarity, multiplied by Area/Map IIR (never Player IIR).
        double moreRarity = 1 + boxStat("chest_item_rarity_+%_final_from_mod") / 100.0;
        int boxIirPct = (int)Math.Round((100 + boxStat("chest_hidden_item_rarity_+%") + boxStat("chest_item_rarity_+%")) * moreRarity) - 100;
        int increasedRarity = boxLoot.ContainerIncreasedRarityPct(boxIirPct);
        // Natural strongbox items use the low container rarity base, not the rare-monster table: most strongboxes
        // drop mostly normal/magic items unless rarity modifiers raise them (a rare Ornate box would otherwise be
        // entirely rare/unique once its hidden +500% rarity applies).
        var baseChances = ItemDrops.RarityChances(MonsterRarity.Normal);
        var chances = ItemDrops.WithIncreasedRarity(baseChances, increasedRarity, rules.EquipmentRarityMultiplier);
        double uniqueDropScale = SystemSettings.Default.DropUniqueChanceMultiplier * SystemSettings.Default.DropMultiplier("unique_rarity");
        var result = new List<ItemDrops.Drop>();
        int mapTier = Stat("map_tier");
        bool supportsOnly = boxStat("chest_drops_only_support_gems") != 0;
        ItemCatalog.BaseType[] bases = box.Kind switch
        {
            Contents.Armour => Bases(t => ArmourClasses.Contains(t.Class)),
            Contents.Weapon => Bases(t => t.Components.Contains("Weapon")),
            Contents.Jewellery => Bases(t => JewelleryClasses.Contains(t.Class)),
            Contents.Jewel => [.. catalog.All.Where(t => ItemDrops.Droppable(t) && t.DropLevel <= level && t.Class == "Jewel")],
            Contents.Flask => boxStat("chest_drops_only_hybrid_flasks") != 0
                ? catalog.All.Where(t => ItemDrops.Droppable(t) && t.DropLevel <= level && t.Class == "HybridFlask").ToArray() is { Length: > 0 } hybrids
                    ? hybrids
                    : [.. catalog.All.Where(t => ItemDrops.Droppable(t) && t.Class == "HybridFlask")]
                : [.. catalog.All.Where(t => ItemDrops.Droppable(t) && t.DropLevel <= level
                    && t.Class.EndsWith("Flask", StringComparison.Ordinal))],
            _ => [],
        };
        // "All contained Scarabs are the same type" (Operative's): one scarab type for the box.
        bool uniformScarabs = boxStat("chest_all_dropped_scarabs_are_same_content_type") != 0;
        ItemCatalog.BaseType? sameScarab = null;
        // "Contains no regular drops" (the unique boxes that hold only their own contents).
        int scaledCount = int.MaxValue;
        if (boxStat("chest_no_regular_drops") != 0) { }
        else if (box.Kind == Contents.General)
        {
            result.AddRange(drops.Container(level, count, increasedRarity, rng, null, boxContext, out int regular,
                rules.EquipmentRarityMultiplier, scale.UniqueChanceRatio, baseChances));
            scaledCount = regular;
        }
        else
        {
            for (int i = 0; i < count; i++)
                if (One() is { } drop) result.Add(drop);
            scaledCount = result.Count;
            result.AddRange(drops.RollSourceExtras(level, rng, boxContext, increasedRarity, rules.EquipmentRarityMultiplier));
        }
        // The party bonus covers only the listed item classes; the rest stay at the solo rate.
        // The source extras and chance overlays were never party-scaled, so they are skipped.
        scale.KeepSoloRate(result, rng, drops, level, boxContext,
            accepts: box.Kind switch
            {
                Contents.QualityCurrency => t => QualityCurrency.Contains(t.Id),
                Contents.Currency => t => !QualityCurrency.Contains(t.Id),
                _ => null,
            }, scaledCount: scaledCount);

        // The contents the box's mods and the area add.
        int normal = boxStat("chest_drop_additional_normal_items_up_to"), magic = boxStat("chest_drop_additional_magic_items_up_to");
        int rare = boxStat("chest_drop_additional_rare_items_up_to") + Stat("map_strongboxes_drop_x_additional_rare_items");
        for (int i = 0; i < normal; i++) if (ExtraItem(ItemRarity.Normal) is { } d) result.Add(d);
        for (int i = 0; i < magic; i++) if (ExtraItem(ItemRarity.Magic) is { } d) result.Add(d);
        for (int i = 0; i < rare; i++) if (ExtraItem(ItemRarity.Rare) is { } d) result.Add(d);
        // "Additional Rare Items of the same type" (Grandmaster's Trove): one base, picked once for the box.
        if (boxStat("chest_drops_extra_rare_items_of_same_base_type") is int sameBaseCount and > 0
            && Bases(_ => true) is { Length: > 0 } anyBase)
        {
            ItemCatalog.BaseType[] sameBase = [ItemDrops.PickLevelWeighted(anyBase, level, rng)];
            for (int i = 0; i < Math.Min(sameBaseCount, MaxGrandmasterExtras); i++)
                if (Equipment(sameBase, ItemRarity.Rare) is { } d) result.Add(d);
        }
        int uniques = boxStat("chest_drop_additional_unqiue_items"), poolUniques = boxStat("chest_drop_additional_number_of_uniques_of_drop_pool_types");
        for (int i = 0; i < uniques; i++) if (Unique(_ => true) is { } d) result.Add(d);
        for (int i = 0; i < poolUniques; i++) if (Unique(KindClass) is { } d) result.Add(d);
        // The unique boxes' own contents: a family of uniques, unique maps, rare Maraketh weapons.
        for (int i = 0; i < boxStat("chest_number_of_additional_kaom_uniques_to_drop"); i++)
            if (Unique(_ => true, u => u.Name.StartsWith("Kaom's", StringComparison.Ordinal)) is { } d) result.Add(d);
        foreach (var (stat, names) in UniqueFamilies)
            for (int i = 0; i < boxStat(stat); i++)
                if (Unique(_ => true, u => names.Contains(u.Name)) is { } d) result.Add(d);
        for (int i = 0; i < boxStat("chest_drop_additional_unique_maps"); i++)
            if (drops.UniqueMapDrop(level, rng, itemLevel: level) is { } d) result.Add(d);
        for (int i = 0; i < boxStat("chest_drop_additional_rare_maraketh_weapons"); i++)
            if (Equipment(Bases(t => t.Components.Contains("Weapon") && t.Tags.Contains("maraketh")), ItemRarity.Rare) is { } d) result.Add(d);
        // Diviner's suffixes: cards whose reward is a unique item, a corrupted item, or currency (divination_card_rewards).
        AddCards(catalog, level, rng, result, boxStat("chest_drop_additional_unique_item_divination_cards"), r => r.Kind == "unique");
        AddCards(catalog, level, rng, result, boxStat("chest_drop_additional_corrupted_item_divination_cards"), r => r.Corrupted);
        AddCards(catalog, level, rng, result, boxStat("chest_drop_additional_currency_item_divination_cards"), r => r.Kind == "currency");
        // The Maelström Cell: X cards whose full stack (CurrencyItems.StackSize) is its rolled number. Never boss-only
        // cards; boss_drop_card and source-limited ones only when the card area, resolved as for monster kills, lists
        // them. Cards tied to other maps stay: without them the areas checked had no card with a full stack of 10 or
        // 11. Its "additional Shaper or Elder cards" line has no count in the client's tables, so it adds nothing.
        if (boxStat("chest_drop_X_divination_cards") is int stackCards and > 0)
        {
            int fullStack = boxStat("chest_drop_divination_cards_with_full_stack_number_X");
            var map = MapRunOf(player);
            var cardArea = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, stats, rng);
            var allowed = drops.CardIdsAllowedIn(cardArea,
                map?.Area.Tier ?? 0, map?.Area.SecondaryDivinationCardArea);
            AddCards(catalog, level, rng, result, Math.Min(stackCards, MaxFullStackCards),
                r => allowed.Contains(r.Card) && catalog.Find(r.Card)?.MaxStack == fullStack);
        }
        for (int i = 0; i < boxStat("chest_drop_additional_divination_cards_from_current_world_area"); i++)
        {
            if (RollAreaCard() is { } areaCard) result.Add(areaCard);
        }
        if (boxStat("chest_drop_additional_divination_cards_from_same_set") is int sameSetCount and > 0
            && RollAreaCard() is { } sameSetCard)
        {
            for (int i = 0; i < sameSetCount; i++)
                result.Add(new(ItemCatalog.Create(sameSetCard.Type) with { StackSize = 1 }, sameSetCard.Type));
        }
        var flasks = catalog.All.Where(t => t.Supported && ItemDrops.Droppable(t) && t.DropLevel <= level && t.Class == "UtilityFlask").ToArray();
        for (int i = 0; i < boxStat("chest_drops_additional_utility_flasks") && flasks.Length > 0; i++)
        {
            var type = flasks[rng.Next(flasks.Length)];
            result.Add(new(ItemCatalog.Create(type) with { ItemLevel = (byte)level }, type));
        }
        var vaal = DroppableVaalGems(catalog, level);
        for (int i = 0; i < boxStat("chest_drops_extra_vaal_gems") && vaal.Length > 0; i++)
        {
            var type = vaal[rng.Next(vaal.Length)];
            result.Add(new(ItemCatalog.Create(type) with { ItemLevel = 1, Corrupted = true }, type));
        }
        // Sacrifice fragments, each of the four at an equal chance (as Izaro's chests give them).
        for (int i = 0; i < Math.Min(boxStat("chest_drops_extra_vaal_fragments"), MaxGrandmasterExtras); i++)
            if (catalog.Find($"Metadata/Items/MapFragments/CurrencyVaalFragment1_{rng.Next(1, 5)}")
                is { Supported: true } sacrifice)
                result.Add(new(ItemCatalog.Create(sacrifice), sacrifice));
        foreach (var (word, family) in ScarabFamilies)
            for (int i = 0; i < boxStat($"chest_drop_additional_{word}_scarabs"); i++)
                if (Scarab(family) is { } d) result.Add(d);
        var fragments = catalog.All.Where(t => t.Class == "MapFragment" && ItemDrops.Droppable(t) && t.DropLevel <= level
            && !t.Id.Contains("/Scarabs/", StringComparison.Ordinal) && !t.Name.StartsWith("Allflame Ember", StringComparison.Ordinal)).ToArray();
        for (int i = 0; i < boxStat("chest_drop_additional_map_fragments") && fragments.Length > 0; i++)
        {
            var type = fragments[rng.Next(fragments.Length)];
            result.Add(new(ItemCatalog.Create(type), type));
        }
        if (Stat("map_strongboxes_vaal_orb_drop_chance_%") is int vaalOrb and > 0 && rng.Next(100) < vaalOrb
            && catalog.Find("Metadata/Items/Currency/CurrencyCorrupt") is { Supported: true } orb)
            result.Add(new(ItemCatalog.Create(orb), orb));

        // What the box does to every item.
        // "Contained Gems have Experience": each gem drops with a random experience, at a level from 1 to its cap
        // (at most 20), anywhere within that level (the user's account of the retail box; the stat is only a flag).
        if (boxStat("chest_gems_drop_with_experience") != 0)
            for (int i = 0; i < result.Count; i++)
                if (catalog.Gem(result[i].Type) is { Thresholds.Count: > 0 } gem && result[i].Item.GemExperience >= 0)
                {
                    int top = Math.Min(20, gem.MaxLevel), gemLevel = rng.Next(1, top + 1);
                    int low = gem.ExperienceFor(gemLevel), high = gemLevel < top ? gem.ExperienceFor(gemLevel + 1) : low + 1;
                    result[i] = result[i] with { Item = result[i].Item with { GemExperience = low + rng.Next(Math.Max(1, high - low)) } };
                }
        // The strongbox animates these weapons on release; the original identified item is recovered on their death.
        bool animated = boxStat("weapons_drop_animated") != 0;
        if (animated)
            for (int i = 0; i < result.Count; i++)
                if (result[i].Type.Components.Contains("Weapon") && !result[i].Item.Identified)
                    result[i] = result[i] with { Item = result[i].Item with { Identified = true } };
        bool identified = boxStat("chest_items_drop_identified") != 0;
        int quality = Math.Clamp(boxStat("chest_dropped_items_have_quality_%"), 0, 20);
        int sockets = boxStat("dropped_items_have_additional_sockets");
        bool linked = boxStat("dropped_items_are_fully_linked") != 0;
        for (int i = 0; i < result.Count; i++)
        {
            var (item, type) = (result[i].Item, result[i].Type);
            bool equipment = ItemDrops.EquipmentClasses.Contains(type.Class);
            if (identified && !item.Identified) item = item with { Identified = true };
            if (quality > item.Quality && (equipment || catalog.Gem(type) is not null || type.Class.EndsWith("Flask", StringComparison.Ordinal)))
                item = item with { Quality = (byte)quality };
            if (equipment && type.Components.Contains("Sockets") && item.Sockets.Count > 0 && (sockets > 0 || linked))
            {
                var socketList = item.Sockets.ToList();
                var links = (item.Links ?? [.. socketList.Select(_ => (byte)1)]).ToList();
                for (int s = 0; s < sockets && socketList.Count < SystemSettings.Default.SocketMax(type.Class); s++)
                {
                    socketList.Add(new(SocketColours.Roll(catalog.Requirements(type), level, 0, rng)));
                    links.Add(1);
                }
                if (linked) links = [(byte)socketList.Count];
                item = item with { Sockets = socketList, Links = links };
            }
            result[i] = new(item, type);
        }
        if (corrupted)
            for (int i = 0; i < result.Count; i++)
                if (result[i].Type.MaxStack <= 1 && !result[i].Item.Corrupted)
                    result[i] = CorruptOneDrop(catalog, rolls, UniquesFor(player), MapDevices, drops.UniqueWeight, result[i], rng);
        // Copies: "Contains Mirrored Items" (Kalandra) drops each item alongside a mirrored copy (only the duplicate
        // is marked Mirrored, keeping the original modifiable as in retail PoE); atlas duplication stats copy their kind.
        bool mirrored = boxStat("dropped_items_are_duplicated") != 0 || Stat("map_strongbox_items_dropped_are_mirrored") != 0;
        var copies = result.Where(d => mirrored
            || d.Type.Class == "StackableCurrency" && Stat("map_strongboxes_currency_is_duplicated") != 0
            || d.Type.Class is "Map" or "MapKey" && Stat("map_strongboxes_maps_are_duplicated") != 0
            || d.Type.Class == "DivinationCard" && Stat("map_strongboxes_divination_cards_are_duplicated") != 0
            || catalog.Gem(d.Type) is not null && Stat("map_strongboxes_gems_are_duplicated") != 0).ToList();
        result.AddRange(copies.Select(c => mirrored && c.Type.MaxStack <= 1 ? c with { Item = c.Item with { Mirrored = true } } : c));
        return result;

        // Area cards use the pool monster kills use: a Scrying Orb puts its source map's in place of the map's own.
        ItemDrops.Drop? RollAreaCard()
        {
            var map = MapRunOf(player);
            var cardArea = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, stats, rng);
            return drops.Card(rng, level, cardArea, mapTier, factors: null, context: boxContext,
                    secondaryArea: map?.Area.SecondaryDivinationCardArea)
                ?? drops.Card(rng, level, factors: null, context: boxContext);
        }

        ItemDrops.Drop? One()
        {
            switch (box.Kind)
            {
                case Contents.Card:
                    if (dropPenalty < 1.0 && rng.NextDouble() >= dropPenalty) return null;
                    return RollAreaCard();
                case Contents.Scarab:
                {
                    if (ScarabsDisabled(stats)) return null;
                    if (sameScarab is not null) return new(ItemCatalog.Create(sameScarab) with { StackSize = 1 }, sameScarab);
                    var drop = drops.Scarab(rng, level, stats, factors: null, context: boxContext);
                    if (drop is not null && uniformScarabs) sameScarab = drop.Type;
                    return drop;
                }
                case Contents.Map: return Map();
                case Contents.Currency:
                    if (dropPenalty < 1.0 && rng.NextDouble() >= dropPenalty) return null;
                    // Arcanist's: currency that does not affect quality (Artisan's holds those).
                    return ThinQuantityIgnoring(drops.CurrencyDrop(level, rng, weights: null, context: boxContext,
                        accepts: t => !QualityCurrency.Contains(t.Id)));
                case Contents.QualityCurrency:
                    if (dropPenalty < 1.0 && rng.NextDouble() >= dropPenalty) return null;
                    return ThinQuantityIgnoring(drops.CurrencyDrop(level, rng, weights: null, context: boxContext,
                        accepts: t => QualityCurrency.Contains(t.Id)));
                case Contents.Gem:
                    return drops.GemDrop(level, rng, supportsOnly, boxContext);
                default: return Equipment(bases, null);
            }
        }

        // Items that ignore quantity bonuses (Cartographer's Chisel, Orb of Horizons) are thinned by the area and box
        // quantity; the party's part is thinned by KeepSoloRate.
        ItemDrops.Drop? ThinQuantityIgnoring(ItemDrops.Drop? drop)
        {
            return drop is { Type.IgnoreQuantBonus: true } && nonPartyQuantity > 1.0 && rng.NextDouble() >= 1.0 / nonPartyQuantity ? null : drop;
        }

        // A piece of equipment of these bases: of the given rarity, or by the box's rarity chances (unique, rare, else magic).
        ItemDrops.Drop? Equipment(ItemCatalog.BaseType[] pool, ItemRarity? rarity)
        {
            if (pool.Length == 0) return null;
            var type = ItemDrops.PickLevelWeighted(pool, level, rng);
            var (socketList, links) = catalog.DropSockets(type, level, rng);
            byte naturalQuality = type.Components.Contains("Quality")
                && rng.NextDouble() < SystemSettings.Default.DropNaturalQualityChancePct / 100.0
                ? (byte)Math.Clamp(1 + (int)(Math.Pow(rng.NextDouble(), 1.5) * 20), 1, 20)
                : (byte)0;
            var item = ItemCatalog.Create(type, socketList, links, random: rng) with { ItemLevel = (byte)level, Quality = naturalQuality };
            if (rarity is null)
            {
                bool rolledUnique = rng.NextDouble() < chances.Unique * uniqueDropScale * scale.UniqueChanceRatio;
                if (rolledUnique && drops.UniqueDrop(level, rng, acceptsBase: KindClass, itemLevel: level, inMap: level >= 68, context: boxContext) is { } uniqueDrop)
                    return uniqueDrop;
                if (type.Class.EndsWith("Flask", StringComparison.Ordinal))
                    rarity = rolledUnique || rng.NextDouble() < chances.Magic ? ItemRarity.Magic : ItemRarity.Normal;
                else if (type.Class == "Jewel")
                    rarity = rolledUnique || rng.NextDouble() < chances.Rare ? ItemRarity.Rare : ItemRarity.Magic;
                else
                    rarity = rolledUnique || rng.NextDouble() < chances.Rare ? ItemRarity.Rare
                        : rng.NextDouble() < chances.Magic ? ItemRarity.Magic : ItemRarity.Normal;
            }
            else if (rarity == ItemRarity.Normal && type.Class == "Jewel")
            {
                rarity = ItemRarity.Magic;
            }
            if (rarity != ItemRarity.Normal) item = rolls.Roll(item, rarity.Value, rng) with { Identified = false };
            return new(item, type);
        }

        // A unique of these bases (and names) by its weight; one is certain when any qualifies (the weights are absolute,
        // so PickUnique may decline: then one of the pool at random).
        ItemDrops.Drop? Unique(Func<ItemCatalog.BaseType, bool> kind, Func<UniqueCatalog.Definition, bool>? named = null)
        {
            var uniqueCatalog = UniquesFor(player);
            var pool = uniqueCatalog.All.Where(u => (named is null ? drops.IsDropEligibleUnique(u, level, boxContext) : named(u))
                && catalog.Find(u.BaseTypeId) is { } t && ItemDrops.Droppable(t) && kind(t)).ToArray();
            if (pool.Length == 0) return null;
            var chosen = drops.PickUnique(pool, rng, level, boxContext) ?? (named is null ? null : pool[rng.Next(pool.Length)]);
            if (chosen is null || uniqueCatalog.Create(chosen, rng) is not { } item
                || catalog.ByHash(item.TypeHash) is not { } type) return null;
            return new(item with { ItemLevel = (byte)level, Identified = false }, type);
        }

        // The box kind's own classes, for "additional Unique Items" of its drop pool types.
        bool KindClass(ItemCatalog.BaseType t) => box.Kind switch
        {
            Contents.Armour => ArmourClasses.Contains(t.Class),
            Contents.Weapon => t.Components.Contains("Weapon"),
            Contents.Jewellery => JewelleryClasses.Contains(t.Class),
            Contents.Jewel => t.Class == "Jewel",
            Contents.Flask => t.Class.EndsWith("Flask", StringComparison.Ordinal) || t.Class == "Tincture",
            Contents.Map => t.Class is "Map" or "MapKey",
            _ => true,
        };

        ItemDrops.Drop? Scarab(string family)
        {
            if (ScarabsDisabled(stats)) return null;
            if (sameScarab is { } same)
                return new(ItemCatalog.Create(same) with { StackSize = 1, ItemLevel = (byte)level }, same);
            string prefix = "Metadata/Items/Scarabs/Scarab" + family;
            var picked = drops.ScarabByFilter(rng, level, t => t.Id.StartsWith(prefix, StringComparison.Ordinal), stats, context: boxContext)
                ?? drops.Scarab(rng, level, stats, factors: null, context: boxContext);
            if (picked is not null && uniformScarabs) sameScarab = picked.Type;
            return picked;
        }

        ItemCatalog.BaseType[] Bases(Func<ItemCatalog.BaseType, bool> kind) =>
            [.. catalog.All.Where(t => ItemDrops.Droppable(t) && t.DropLevel <= level && ItemDrops.EquipmentClasses.Contains(t.Class) && kind(t))];

        // A generic map key honoring Voidstones, Atlas completion bonus, map drop rarity, 8-mod corruption, and Nightmare conversion.
        ItemDrops.Drop? ExtraItem(ItemRarity rarity) => box.Kind == Contents.Map
            ? Map(rarity) : Equipment(Bases(_ => true), rarity);

        ItemDrops.Drop? Map(ItemRarity? forcedRarity = null)
        {
            int tier = MapRunOf(player)?.Area.Tier is int open and > 0 ? open : Math.Clamp(level - 67, 1, 16);
            int voidstones = tier > 0 ? System.Numerics.BitOperations.PopCount((uint)SocketedVoidstoneMask(player)) : 0;
            int upgrade = stats.Get(global::Stat.MapTierBonusPermillage);
            int mapRarity = stats.Get(global::Stat.MapDroppedMapsRarityPlusPct);
            int uniqueMapPermillage = stats.Get(global::Stat.MapDroppedMapAsRandomUniqueMapPermilliage);
            bool corruptEight = Stat("map_dropped_maps_are_corrupted_with_8_mods") != 0;
            return drops.Map(MapRunOf(player) is null ? null : stats, global::MapInfluence.MapRollFor(player), level, MonsterRarity.Rare, tier, rng, voidstones: voidstones, chanceFactor: 1000,
                tierUpgradePermillage: upgrade, increasedRarity: mapRarity, corruptEightMods: corruptEight,
                nightmareChancePermyriad: 0, elevatedRegion: stats.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant),
                uniqueMapPermillage: uniqueMapPermillage,
                nightmareDroppedInArea: LootStateIfAny(player.Instance)?.NightmareMapsDropped ?? 0,
                goldQuantityFactor: boxLoot.AreaQuantityFactor, goldIncreasedRarity: boxLoot.AreaIirPct,
                equity: player.Instance is { } equityInstance ? LootStateOf(equityInstance).Equity : null,
                forcedRarity: forcedRarity);
        }
    }
}

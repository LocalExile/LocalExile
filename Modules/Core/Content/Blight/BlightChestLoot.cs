using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Blight;

/// <summary>
/// What a Blight reward chest holds. Its type (<c>BlightChestTypes</c>) names the contents ("BlightArmour6Linked",
/// "BlightGems15To20Quality"); the client has no weights or counts for them, so those are estimates. Items come from
/// the server's live drop tables with a container's context: what a mod adds to them for containers drops here as
/// well, by the mod's own weights and chances.
/// </summary>
public static class BlightChestLoot
{
    const string Folder = "Metadata/Chests/", StackedDeckId = "Metadata/Items/DivinationCards/DivinationCardDeck";

    /// <summary>The armour, weapon and trinket chests' <c>chest_item_rarity_+%</c> (Chests.ModsKeys, Mods 8762).
    /// </summary>
    const int EquipmentRarity = 2000;

    /// <summary>The chest types of each lane reward with their weights and lowest area level [estimated]; the
    /// <c>drop_reward_pools</c> pool <c>blight_chest_types</c> replaces them. Left out: the types of leagues the
    /// project keeps off these chests, those only a boss or another league gives (guardian maps, incursion items), and
    /// the ones whose contents no source describes.</summary>
    static readonly (string Type, double Weight, int MinLevel)[] Types =
    [
        ("BlightMushrunes", 100, 1),
        ("BlightCurrencyLow", 60, 1), ("BlightCurrencyMid", 30, 1), ("BlightCurrencyHigh", 10, 40),
        ("BlightUniqueItem", 100, 1),
        ("BlightGems6To9Quality", 28, 1), ("BlightGems10To14Quality", 22, 1), ("BlightGems15To20Quality", 14, 30),
        ("BlightGemsHighQuality", 6, 60), ("BlightGemsHighLevel", 16, 30), ("BlightGemsHighLevelQuality", 6, 60),
        ("BlightGemsGCPGem", 8, 12),
        ("BlightMaps", 90, 1), ("BlightMapsCorruptedRare8Mods", 6, 78), ("BlightMapsUnique", 4, 68),
        ("BlightTrinkets", 50, 1), ("BlightTrinketsJewels", 20, 20), ("BlightTrinketsFractured", 8, 68),
        ("BlightTrinketsFracturedJewel", 4, 68), ("BlightTrinketsVeiled", 10, 60),
        ("BlightTrinketsDoubleVeiled", 2, 68), ("BlightTrinketsUniques", 6, 1),
        ("BlightArmourGeneric", 52, 1), ("BlightArmour20Quality", 14, 1), ("BlightArmour5Linked", 5, 50),
        ("BlightArmour6Linked", 1, 68), ("BlightArmourUnique", 6, 1), ("BlightArmourFractured", 8, 68),
        ("BlightArmourVeiled", 11, 60), ("BlightArmourDoubleVeiled", 3, 68),
        ("BlightWeaponGeneric", 52, 1), ("BlightWeapon20Quality", 14, 1), ("BlightWeapon5Linked", 5, 50),
        ("BlightWeapon6Linked", 1, 68), ("BlightWeaponUnique", 6, 1), ("BlightWeaponFractured", 8, 68),
        ("BlightWeaponVeiled", 11, 60), ("BlightWeaponDoubleVeiled", 3, 68),
        ("BlightEssences", 96, 1), ("BlightEssenceCorrupted", 4, 68),
        ("BlightFragments", 100, 1),
        ("BlightScarabs", 100, 1),
        ("BlightDivinationCardsStackedDeck", 100, 1),
        ("BlightGenericCurrencyLow", 28, 1), ("BlightGenericCurrencyMid", 10, 1), ("BlightGenericCurrencyHigh", 2, 40),
        ("BlightGenericQualityCurrencyLow", 12, 1), ("BlightGenericGemQuality", 8, 1), ("BlightGenericMap", 6, 68),
        ("BlightGenericTrinkets", 10, 1), ("BlightGenericArmour", 12, 1), ("BlightGenericWeapons", 12, 1),
    ];

    /// <summary>The lane reward a chest type belongs to, by how its name starts.</summary>
    static readonly (string Start, string Reward)[] Rewards =
    [
        ("BlightMushrunes", "Blight"), ("BlightCurrency", "Currency"), ("BlightUnique", "Uniques"),
        ("BlightGems", "Gems"), ("BlightMaps", "Maps"), ("BlightTrinkets", "Trinkets"), ("BlightArmour", "Armour"),
        ("BlightWeapon", "Weapon"), ("BlightEssence", "Essences"), ("BlightFragments", "Fragments"),
        ("BlightScarabs", "Scarabs"), ("BlightDivination", "DivinationCards"), ("BlightGeneric", "Generic"),
    ];

    /// <summary>The quality the gem chests' names give, the most telling part first.</summary>
    static readonly (string Name, int Least, int Most)[] GemQualities =
    [
        ("6To9Quality", 6, 9), ("10To14Quality", 10, 14), ("15To20Quality", 15, 20), ("HighQuality", 18, 20),
        ("HighLevelQuality", 15, 20), ("GemQuality", 6, 14),
    ];

    /// <summary>A chest type (<c>Chests.Id</c>) for a lane reward, by the weights of its types. HardMode has chests of
    /// its own, a Blight-ravaged map its own oil chest.</summary>
    public static string PickType(string rewardId, bool ravaged, int level, Random rng)
    {
        bool hardMode = rewardId.StartsWith("HardMode", StringComparison.Ordinal);
        string reward = hardMode ? rewardId["HardMode".Length..] : rewardId;
        if (reward == "Essences2") reward = "Essences";
        string own = Folder + (hardMode ? "BlightChest" + rewardId : reward switch
        {
            "Faridun" => "BlightFaridunChest",
            "FaridunBossWave" => "BlightFaridunBossChest",
            "Blight" when ravaged => "BlightMushrunesBlightRavaged",
            _ => "",
        });
        if (Exists(own)) return own;
        if (reward is "Faridun" or "FaridunBossWave") reward = "Blight";

        var rows = LootConstants.RewardPool("blight_chest_types") is { } pool
            ? pool.Select(r => (Type: r.EntryId, r.Weight, r.MinLevel)) : Types;
        var types = rows.Where(r => r.MinLevel <= level && RewardOf(r.Type) == reward && Exists(Folder + r.Type))
            .ToList();
        double roll = rng.NextDouble() * types.Sum(r => r.Weight);
        foreach (var (type, weight, _) in types)
            if ((roll -= weight) < 0) return Folder + type;
        return types.Count > 0 ? Folder + types[^1].Type : BlightTables.BlightChestBaseType;

        static bool Exists(string id) => BlightTables.Chests.Any(c => c.Id == id);
        static string? RewardOf(string type) => Array.Find(Rewards,
            r => type.StartsWith(r.Start, StringComparison.Ordinal)).Reward;
    }

    /// <summary>One roll of a chest's contents: <c>blight.chest.base_drop_count</c> items and one more by the area's
    /// "chance to contain an additional Reward". A lucky chest picks its currency from twice as many
    /// (<see cref="BlightChests"/> compares two rolls of the others).</summary>
    public static List<Item> Roll(Player player, string rewardId, string chestType, int level,
        IReadOnlyDictionary<uint, int> areaStats, bool ravaged, bool blighted, bool corrupted, bool lucky, Random rng)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        string type = chestType[(chestType.LastIndexOf('/') + 1)..];
        bool Has(string name) => type.Contains(name, StringComparison.Ordinal);
        string kind = rewardId.Replace("HardMode", "", StringComparison.Ordinal);
        if (kind == "Generic")
            kind = Has("Currency") ? "Currency" : Has("GemQuality") ? "Gems" : Has("Map") ? "Maps"
                : Has("Trinkets") ? "Trinkets" : Has("Armour") ? "Armour" : Has("Weapon") ? "Weapon" : kind;

        int additional = areaStats.GetValueOrDefault(Stat.MapBlightChestPctChanceForAdditionalDrop);
        int extra = additional > 0 && rng.Next(100) < additional ? 1 : 0;
        int count = Constant("blight.chest.base_drop_count", 3) + extra;
        double scale = Math.Max(LootConstants.Get("blight.chest.item_drop_multiplier_floor", 0.2),
            league.Rules.ItemDropMultiplier);
        int scaled = Math.Max(1, (int)Math.Round(count * scale));
        byte itemLevel = (byte)Math.Clamp(level, 1, 100);

        var items = new List<Item>();
        void Add(ItemDrops.Drop? drop) { if (drop is not null) items.Add(drop.Item); }
        ItemDrops.Drop? Base(string id) => catalog.Find(id) is { Supported: true } t
            ? new(ItemCatalog.Create(t) with { ItemLevel = itemLevel }, t) : null;

        switch (kind)
        {
            case "Blight" or "Faridun" or "FaridunBossWave":
                Oils();
                break;
            case "Currency":
            {
                // poewiki: "Basic currency, such as Orb of Alchemy, Chaos Orb, Divine Orb".
                int picks = Has("High") ? Constant("blight.chest.currency_high_picks", 10)
                    : Has("Mid") ? Constant("blight.chest.currency_mid_picks", 4)
                    : Constant("blight.chest.currency_low_picks", 2);
                Func<ItemCatalog.BaseType, bool>? only = Has("Quality") ? IsQualityCurrency : null;
                for (int i = 0; i < count; i++) Add(Currency(picks * (lucky ? 2 : 1), only));
                break;
            }
            case "Uniques":
                for (int i = 0; i < Math.Max(1, count - 1); i++) Add(Unique(null));
                break;
            case "Maps":
                Maps();
                break;
            case "Scarabs":
                for (int i = 0; i < scaled; i++) Add(drops.Scarab(rng, level, null, null, context));
                break;
            case "DivinationCards":
                for (int i = 0; i <= extra; i++) Add(Base(StackedDeckId));
                break;
            case "Trinkets" or "Armour" or "Weapon":
                // The first item is what the chest is named after, the rest come with it.
                var special = Special();
                Add(special);
                items.AddRange(drops.Container(level, special is null ? count : count - 1, EquipmentRarity, rng, Fits,
                    context, out _, 1, 1, ItemDrops.RarityChances(MonsterRarity.Normal)).Select(d => d.Item));
                break;
            case "Gems":
                for (int i = 0; i < count; i++)
                    Add(i == 0 && Has("GCPGem") ? Base(CurrencyEffects.GemcuttersPrism) : Gem());
                break;
            case "Essences" or "Essences2" or "Fragments":
                for (int i = 0; i < count; i++)
                    if (BlightChests.PoolFor(catalog, i == 0 && Has("Corrupted") ? "RareEssences" : kind, level)
                        is { Count: > 0 } pool)
                        Add(Base(pool[rng.Next(pool.Count)].Id));
                break;
        }
        // What mods add to containers by a chance of its own; the equipment roll above has asked for it already.
        if (kind is not ("Trinkets" or "Armour" or "Weapon"))
            items.AddRange(drops.RollSourceExtras(level, rng, context).Where(d => Belongs(d)).Select(d => d.Item));
        if (items.Count == 0)
            items.AddRange(drops.Container(level, count, 100, rng, null, context,
                league.Rules.EquipmentRarityMultiplier).Select(d => d.Item));
        return items;

        void Oils()
        {
            int oilBonus = areaStats.GetValueOrDefault(Stat.MapBlightChestOilChancePlusPct);
            int tierUp = areaStats.GetValueOrDefault(Stat.MapBlightOilsChanceToDropATierHigherPct);
            int least = Constant("blight.chest.oil_rolls_min", 1), most = Constant("blight.chest.oil_rolls_max", 3);
            int oils = rng.Next(least, most + 1)
                + (ravaged ? Constant("blight.chest.oil_rolls_ravaged_bonus", 2) : 0)
                + (oilBonus > 0 && rng.Next(100) < oilBonus ? 1 : 0);
            for (int i = 0; i < oils; i++)
                if (BlightChests.RollOil(catalog, level, rng, tierUp, ravaged, blighted, corrupted) is { } oil)
                    items.Add(oil);

            // poewiki, Blight: "Oil rewards chests have a baseline ~15% chance to drop a Blighted Map"; the Atlas
            // passives read "X% more chance to contain Blighted Maps".
            double chance = LootConstants.Get("blight.chest.oil_chest_blighted_map_chance_pct", 15)
                * (100 + areaStats.GetValueOrDefault(Stat.MapBlightChestBlightedMapChancePlusPct)
                    + areaStats.GetValueOrDefault(Stat.MapBlightEncounterBlightedMapRewardChancePlusPct)) / 100;
            if (level >= 68 && rng.NextDouble() * 100 < chance
                && BlightChests.RollBlightedMap(player, level, areaStats, ravaged, rng) is { } map) items.Add(map);

            // shortcut: estimated 1% reward roll until retail drop rates are measured.
            if (ravaged && rng.Next(100) == 0
                && BlightAnointing.RollDoubleAnointedAmulet(player, level, rng) is { } amulet) items.Add(amulet);

            // Mirage's Afarud lane: the Blight oils above plus a Cord Belt (poewiki, Mirage).
            if (kind != "Blight" && rng.Next(100) < LootConstants.Get("blight.chest.faridun_cord_belt_chance_pct", 25)
                && catalog.Find(BlightChests.CordBeltId) is { Supported: true } belt)
            {
                var cord = ItemCatalog.Create(belt) with { ItemLevel = itemLevel };
                if (!league.HardMode && cord.Rarity == ItemRarity.Normal && belt.Components.Contains("Mods"))
                    cord = rolls.Roll(cord, ItemRarity.Rare, rng) with { Identified = false };
                items.Add(cord);
            }
        }

        // The rarest of a number of currency rolls, the lowest weight of the drop table.
        ItemDrops.Drop? Currency(int picks, Func<ItemCatalog.BaseType, bool>? only)
        {
            (ItemDrops.Drop Drop, double Weight)? rarest = null;
            for (int i = 0; i < picks; i++)
                if (drops.CurrencyDropWithWeight(level, rng, null, context, t => only?.Invoke(t) ?? !IsScroll(t))
                    is { } pick && (rarest is not { } so || pick.Weight < so.Weight)) rarest = pick;
            if (rarest is not { } found) return null;
            int most = found.Weight >= LootConstants.Get("blight.chest.currency_multi_stack_weight_min", 50)
                ? Constant("blight.chest.currency_multi_stack_max", 2) : 1;
            int stack = Math.Min(Math.Max(found.Drop.Item.StackSize, rng.Next(1, most + 1)), found.Drop.Type.MaxStack);
            return found.Drop with { Item = found.Drop.Item with { StackSize = (ushort)stack } };
        }

        ItemDrops.Drop? Unique(Func<ItemCatalog.BaseType, bool>? accepts) =>
            drops.UniqueDrop(level, rng, accepts, inMap: level >= 68, context: context) is { } drop
                ? drop with { Item = drop.Item with { ItemLevel = itemLevel, Identified = false } } : null;

        // Fixed Blight reward chests must NOT leak Area IIQ or Atlas map-drop chance via RollMapDropForKill.
        void Maps()
        {
            if (level < 68) return;
            int tier = Math.Clamp(level - 67, 1, 16);
            int voidstones = System.Numerics.BitOperations.PopCount((uint)SocketedVoidstoneMask(player));
            var area = global::Game.MapModsOf(player);
            for (int i = 0; i < scaled; i++)
                Add(drops.Map(area, global::MapInfluence.MapRollFor(player), level, MonsterRarity.Rare, tier, rng,
                    voidstones: voidstones, chanceFactor: LootConstants.Get("blight.chest.map_chance_factor", 1000),
                    corruptEightMods: i == 0 && Has("8Mods"),
                    elevatedRegion: area?.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant) == true,
                    uniqueMapPermillage: i == 0 && Has("Unique") ? 1000 : 0,
                    equity: player.Instance is { } inst ? global::Game.LootStateOf(inst).Equity : null));
        }

        ItemDrops.Drop? Gem()
        {
            if (drops.GemDrop(level, rng, context: context) is not { } drop || catalog.Gem(drop.Type) is not { } gem)
                return null;
            var item = drop.Item;
            if (Array.Find(GemQualities, q => Has(q.Name)) is { Name: not null } named)
                item = item with { Quality = (byte)rng.Next(named.Least, named.Most + 1) };
            // No source gives the levels: 10 to 18, fewer below maps [estimated].
            if (Has("HighLevel") && gem.MaxLevel > 1)
            {
                int most = Math.Min(gem.MaxLevel, level >= 68 ? 18 : Math.Max(2, level / 4));
                item = item with { GemExperience = gem.ExperienceFor(rng.Next(Math.Max(2, most - 8), most + 1)) };
            }
            return drop with { Item = item };
        }

        bool Fits(ItemCatalog.BaseType t) => kind switch
        {
            "Trinkets" when Has("Jewel") => t.Class is "Jewel" or "AbyssJewel",
            "Trinkets" => t.Class is "Ring" or "Amulet" or "Belt",
            "Armour" => t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield",
            _ => ItemDrops.EquipmentClasses.Contains(t.Class)
                && (t.Components.Contains("Weapon") || t.Class == "Quiver"),
        };

        // The item an equipment chest is named after, null for a plain one. One plain chest in 25 brings an influenced
        // item [estimated; poewiki lists influenced armour, weapons and jewellery without a chance].
        ItemDrops.Drop? Special()
        {
            if (league.HardMode) return null;
            if (Has("Unique")) return Unique(Fits);
            bool veiled = Has("Veiled"), both = Has("DoubleVeiled"), fractured = Has("Fractured");
            bool fine = Has("20Quality");
            int links = Has("6Linked") ? 6 : Has("5Linked") ? 5 : 0;
            bool plain = !veiled && !fractured && !fine && links == 0;
            var influence = plain && !Has("Jewel") && level >= 68
                && rng.NextDouble() * 100 < LootConstants.Get("blight.chest.influence_chance_pct", 4)
                    ? (ItemInfluence)(1 << rng.Next(6)) : ItemInfluence.None;
            if (plain && influence == ItemInfluence.None) return null;

            var pool = catalog.All.Where(t => t.DropLevel <= level && ItemDrops.Droppable(t) && Fits(t)
                && (!veiled || t.CanHaveVeiledMods) && (!fractured || t.CanBeFractured)
                && (!fine || t.Class != "Quiver")
                && (links == 0 || t.Components.Contains("Sockets") && !t.HasOneSocket
                    && SystemSettings.Default.SocketMax(t.Class) >= links)
                && (influence == ItemInfluence.None || rolls.TagsWith(t, influence).Count > t.Tags.Count)).ToArray();
            if (pool.Length == 0) return null;
            var picked = ItemDrops.PickLevelWeighted(pool, level, rng);
            var (sockets, groups) = catalog.DropSockets(picked, itemLevel, rng);
            if (links > 0)
            {
                sockets = [.. Enumerable.Range(0, links).Select(_ =>
                    new ItemSocket(SocketColours.Roll(catalog.Requirements(picked), itemLevel, 0, rng)))];
                groups = [(byte)links];
            }
            // poewiki: armour and weapons of up to 30% quality.
            var item = ItemCatalog.Create(picked, sockets, groups, random: rng) with
            {
                ItemLevel = itemLevel, Quality = (byte)(fine ? rng.Next(20, 31) : 0), Influences = influence,
            };
            if (veiled)
            {
                var veil = catalog.Mods.ById(both || rng.Next(2) == 0 ? "VeiledPrefix" : "VeiledSuffix");
                item = rolls.Roll(item, ItemRarity.Rare, rng, shape: both ? (4, 2) : null, guaranteed: veil);
                if (both && catalog.Mods.ById("VeiledSuffix") is { } suffix)
                    item = rolls.AddExplicit(item, suffix, rng);
            }
            else item = rolls.Roll(item, ItemRarity.Rare, rng);
            if (fractured) item = ItemRolls.FractureDropped(item, picked, rng) ?? item;
            if (influence != ItemInfluence.None) item = InfluencedItems.WithInfluencedAffix(rolls, picked, item, rng);
            return new(item with { Identified = false }, picked);
        }

        // Whether a mod's item is one this chest would give.
        bool Belongs(ItemDrops.Drop drop) => kind switch
        {
            "Blight" or "Faridun" or "FaridunBossWave" => BlightTables.OilByItemId.ContainsKey(drop.Type.Id),
            "Currency" => drop.Type.Class == "StackableCurrency" && !BlightTables.OilByItemId.ContainsKey(drop.Type.Id)
                && !IsEssence(drop.Type),
            "Uniques" => drop.Item.Rarity == ItemRarity.Unique,
            "Gems" => catalog.Gem(drop.Type) is not null,
            "Maps" => CurrencyEffects.IsMap(drop.Type),
            "Scarabs" => IsScarab(drop.Type),
            "Fragments" => drop.Type.Class == "MapFragment" && !IsScarab(drop.Type),
            "Essences" or "Essences2" => IsEssence(drop.Type),
            "DivinationCards" => drop.Type.Class == "DivinationCard",
            _ => true,
        };
    }

    static int Constant(string key, int fallback) => (int)LootConstants.Get(key, fallback);

    static bool IsScroll(ItemCatalog.BaseType t) =>
        t.Id is "Metadata/Items/Currency/CurrencyIdentification" or "Metadata/Items/Currency/CurrencyPortal";

    static bool IsQualityCurrency(ItemCatalog.BaseType t) => t.Id is CurrencyEffects.ArmourersScrap
        or CurrencyEffects.BlacksmithsWhetstone or CurrencyEffects.GemcuttersPrism
        or "Metadata/Items/Currency/CurrencyFlaskQuality";

    static bool IsEssence(ItemCatalog.BaseType t) =>
        t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal);

    static bool IsScarab(ItemCatalog.BaseType t) => t.Id.Contains("/Scarabs/", StringComparison.Ordinal);
}

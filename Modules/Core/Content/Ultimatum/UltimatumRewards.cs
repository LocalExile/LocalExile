using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using System.Runtime.CompilerServices;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    static readonly string[] RewardCategories = ["currency_items", "divination_cards", "unique_items", "gem", "jewellery", "maps",
        "abyss", "breach", "essence", "fragments", "fossils", "legion", "blight", "delirium", "heist", "corrupted_rares", "catalyst", "inscribed_ultimatums"];

    static readonly ConditionalWeakTable<ItemCatalog, GemRewards> GemPools = new();

    // Pieces of working sets only. MapFragment also contains legacy non-stackable copies,
    // completed sets, the Divine Vessel, Allflames and other unrelated device inputs.
    static int[] rewardFragments = [];

    static void LoadRewardFragments() =>
        rewardFragments = [.. ClientTables.TableOrEmpty("MapDeviceRecipes")
            .Where(r => r.IntOrNull("WorldArea") > 0).Select(r => r.Ints("RecipeItems"))
            .Where(rows => rows.Distinct().Count() == 4).SelectMany(rows => rows).Distinct()];

    sealed class GemRewards
    {
        (long Items, long Sources) revision = (-1, -1);
        ItemCatalog.BaseType[] gems = [];

        public ItemCatalog.BaseType[] AtLevel(ItemCatalog items, byte level)
        {
            lock (this)
            {
                var current = (items.Revision, GemSources.Revision);
                if (revision != current)
                {
                    var rows = GemSources.DropPool(items);
                    gems = [.. items.All.Where(t => t.Supported && t.Id != "Metadata/Items/Gems/SkillGemVaalPortal"
                        && (rows.Contains(t.Row) || t.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal))
                        && items.Gem(t) is { Variants: [{ Creatable: true }, ..] })];
                    revision = current;
                }
                return [.. gems.Where(t => t.DropLevel <= level)];
            }
        }
    }

    void TrialDrops(DropRoll drop)
    {
        if (Of(drop.Player) is not { } live || !live.Members.ContainsKey(drop.Monster.ObjectId)) return;
        if (drop.Monster.VarietyId != UltimatumTables.Boss)
        {
            drop.Cancel = true;
            drop.Gold = 0;
            return;
        }
        if (Stats(drop.Player).GetValueOrDefault(Stat.MapTrialmasterDropsStackOfCatalysts) > 0
            && PickBase(drop.Player, live.Level, "catalyst", Random.Shared) is { } catalyst)
            drop.Stacks.Add((catalyst.Id, 10));
    }

    // Within a category use the same enabled bases and relative weights as the drop catalog.
    // The client exposes category modifiers but no Ultimatum-specific item weight overrides.
    static string? WeightCategory(string category) => category switch
    {
        "catalyst" or "essence" => category,
        "fossils" => "fossil",
        "breach" => "breachstone",
        "delirium" => "delirium-orb",
        "legion" => "legion-splinter",
        _ => null,
    };

    static ItemCatalog.BaseType? PickBase(Player p, byte level, string category, Random rng)
    {
        var drops = DropsFor(p);
        if (category == "blight") return drops.RewardPoolDrop("blight_oils", level, rng,
            t => t.Id.StartsWith("Metadata/Items/Currency/Mushrune", StringComparison.Ordinal))?.Type;
        var pool = RewardPool(p, level, category);
        if (pool.Length == 0) return null;
        if (WeightCategory(category) is not { } weights) return pool[rng.Next(pool.Length)];
        double total = pool.Sum(t => drops.PublishedCategoryWeight(weights, t.Id));
        double pick = rng.NextDouble() * total;
        foreach (var t in pool)
            if ((pick -= drops.PublishedCategoryWeight(weights, t.Id)) < 0) return t;
        return null;
    }

    static ItemCatalog.BaseType[] RewardPool(Player p, byte level, string category)
    {
        var items = ItemsFor(p);
        if (category == "gem") return GemPools.GetOrCreateValue(items).AtLevel(items, level);
        IEnumerable<ItemCatalog.BaseType> candidates = category switch
        {
            "maps" when level >= 68 => items.Find($"Metadata/Items/Maps/MapKeyTier{Math.Clamp(level - 67, 1, 16)}")
                is { Class: "MapKey" } map ? [map] : [],
            "fragments" => rewardFragments.Select(items.Row).OfType<ItemCatalog.BaseType>().Where(t => t.Class == "MapFragment"
                && !t.Id.StartsWith("Metadata/Items/MapFragments/CurrencyLegionFragment", StringComparison.Ordinal)),
            "catalyst" => ClientTables.TableOrEmpty("AlternateQualityTypes").Where(row => row.Bool("IsCatalyst"))
                .Select(row => items.Row(row.Int("Item"))).OfType<ItemCatalog.BaseType>(),
            _ when WeightCategory(category) is { } weight => DropDataProvider.Default.Current.ItemWeights
                .Where(pair => pair.Key.Category == weight && pair.Value is { Enabled: true, Weight: > 0 })
                .Select(pair => items.Find(pair.Key.ItemId)).OfType<ItemCatalog.BaseType>()
                .Where(t => category switch
                {
                    // Only ordinary Timeless Emblems. Splinters are encounter-exclusive and
                    // Unrelenting Emblems were removed in 3.29.
                    "legion" => t.Class == "MapFragment" && !t.Id.EndsWith("Uber", StringComparison.Ordinal),
                    "delirium" => ItemDrops.Droppable(t),
                    _ => true,
                }),
            _ => items.All.Where(t => category switch
            {
                "jewellery" => t.Class is "Ring" or "Amulet" or "Belt" && ItemDrops.Droppable(t),
                "abyss" => t.Class == "AbyssJewel" && t.Id != "Metadata/Items/Jewels/JewelAbyssConglomerate",
                "heist" => t.Id == "Metadata/Items/Heist/HeistCoin",
                "corrupted_rares" => ItemDrops.EquipmentClasses.Contains(t.Class) && ItemDrops.Droppable(t),
                _ => false,
            }),
        };
        return [.. candidates.Where(t => t.Supported && t.DropLevel <= level)];
    }

    static Item? RollReward(Player p, byte level, int round, Random rng, bool mapOwner)
    {
        // Both Catalysing and Inscription explicitly address the map owner.
        bool forcedCatalyst = mapOwner && Stats(p).GetValueOrDefault(Stat.MapUltimatumRewardsAreCatalysts) > 0;
        // Category weights and stack growth are server calibration; native area stats multiply the corresponding category.
        var pools = (forcedCatalyst ? new[] { "catalyst" } : RewardCategories).Select(category =>
            (Category: category, Weight: Math.Max(0L, (category is "unique_items" or "inscribed_ultimatums" ? 10 : 100)
                * (100L + S(p, $"map_ultimatum_reward_{category}_chance_+%"))))).Where(c => c.Weight > 0).ToList();
        // Draw lazily. A level-gated or disabled pool cannot consume a reward slot.
        while (pools.Count > 0)
        {
            long pick = rng.NextInt64(pools.Sum(c => c.Weight));
            int index = pools.FindIndex(c => (pick -= c.Weight) < 0);
            string category = pools[index].Category;
            if (RollCategory(p, level, round, rng, mapOwner, category) is { } item) return item;
            pools.RemoveAt(index);
        }
        return null;
    }

    static Item? RollCategory(Player p, byte level, int round, Random rng, bool mapOwner, string category)
    {
        if (category == "heist")
        {
            if (Stats(p).GetValueOrDefault(Stat.MapDisableHeistCoinContractBlueprintDrops) > 0) return null;
            var contracts = new HeistContractDrops(p, level);
            // One candidate per eligible contract alongside the ordinary Marker stack.
            if (contracts.Count > 0 && rng.Next(contracts.Count + 1) < contracts.Count)
                return contracts.Roll(rng)?.Item;
        }
        if (category == "inscribed_ultimatums") return CreateInscribedReward(p, level, rng);
        if (category == "unique_items")
        {
            var uniques = UniquesFor(p).All.Where(u => !u.EncounterOnly && DropsFor(p).IsDropEligibleUnique(u, level)
                && ItemsFor(p).Find(u.BaseTypeId) is { Supported: true }).ToArray();
            var selected = DropsFor(p).PickUnique(uniques, rng);
            return selected is not null && UniquesFor(p).Create(selected, rng) is { } unique
                ? unique with { ItemLevel = level, Corrupted = true } : null;
        }
        var weighted = category == "currency_items" ? DropsFor(p).CurrencyDrop(level, rng, excludeScrolls: true)
            : category == "divination_cards" ? DropsFor(p).Card(rng, level, areaId: null, mapTier: 0) : null;
        var type = category is "currency_items" or "divination_cards" ? weighted?.Type : PickBase(p, level, category, rng);
        if (type is null) return null;
        int tier = Math.Max(1, round + S(p, "map_ultimatum_reward_tiers_+"));
        int stackCount;
        if (category == "currency_items")
        {
            double w = DropDataProvider.Default.Current.CurrencyWeights.TryGetValue(type.Id, out var row) ? row.Weight : 10.0;
            // Prevent rare chase currency (Divine, Exalt, Sacred, Mirror, Lock) from exploding into stacks of 10 on round 10.
            stackCount = w >= 80.0 ? Math.Min(tier, 8) : w >= 20.0 ? Math.Clamp((tier + 1) / 2, 1, 4) : 1;
        }
        else if (category == "divination_cards")
        {
            double w = DropsFor(p).PublishedCategoryWeight("card", type.Id);
            stackCount = w >= 0.002 ? Math.Clamp((tier + 1) / 3, 1, 3) : 1;
        }
        else
        {
            // A device piece opens one slot, even if the inventory supports stacking it.
            stackCount = type.Class is "MapFragment" or "Breachstone" ? 1 : tier;
        }
        var item = (weighted?.Item ?? ItemCatalog.Create(type)) with { ItemLevel = level,
            StackSize = (ushort)Math.Clamp(stackCount, 1, Math.Max(1, (int)type.MaxStack)) };
        if (category is "jewellery" or "abyss" or "corrupted_rares" or "maps")
        {
            if (RollsFor(p).Alchemy(item, rng) is not { } rare) return null;
            item = rare;
        }
        if (category is "corrupted_rares" or "gem" or "maps") item = item with { Corrupted = true };
        if (category == "gem")
            item = item with { GemExperience = ItemsFor(p).Gem(type)?.ExperienceFor(Math.Clamp(1 + tier, 1, 20)) ?? 0,
                Quality = (byte)Math.Min(20, tier) };
        if (category == "catalyst" && mapOwner
            && (Stats(p).GetValueOrDefault(Stat.MapUltimatumCatalystsToInscribed) > 0
                || rng.Next(100) < Stats(p).GetValueOrDefault(Stat.MapUltimatumFaridunPctChanceCatalystRewardsConvertedToNewType)))
            return CreateInscribedReward(p, level, rng);
        return item;
    }

    static ClientRow? PickInscribedReward(ClientRow[] rows, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        int currency = stats.GetValueOrDefault(Stat.MapInscribedUltimatumRewardCurrencyItemsChancePlusPct);
        int cards = stats.GetValueOrDefault(Stat.MapInscribedUltimatumRewardDivinationCardsChancePlusPct);
        int uniques = stats.GetValueOrDefault(Stat.MapInscribedUltimatumRewardUniqueItemsChancePlusPct);
        if (currency == 0 && cards == 0 && uniques == 0) return rows[rng.Next(rows.Length)];

        // Weight the native rows, preserving their relative frequencies. Type 3 mirrors a rare.
        long Weight(ClientRow row) => Math.Max(0L, 100L + (row.Int("RewardType") switch
        {
            1 => currency, 2 => cards, 4 => uniques, _ => 0,
        }));
        long total = rows.Sum(Weight);
        if (total == 0) return null;
        long pick = rng.NextInt64(total);
        foreach (var row in rows) if ((pick -= Weight(row)) < 0) return row;
        return null;
    }

    public static Item? CreateInscribedReward(Player p, byte level, Random rng)
    {
        var items = ItemsFor(p);
        if (items.Find(UltimatumTables.ItemisedTrial) is not { Supported: true } type) return null;
        bool ruthless = LeagueFor(p).HardMode;
        var rows = ClientTables.Table("UltimatumItemisedRewards")
            .Where(r => r.Text("Id")!.StartsWith("HardMode", StringComparison.Ordinal) == ruthless
                && r.Int("RewardType") is >= 1 and <= 4
                && (r.Int("RewardType") != 1 || r.IntOrNull("SacrificeItem") is int key && items.Row(key) is { Supported: true }))
            .ToArray();
        if (rows.Length == 0 || UltimatumTables.PickEncounter(rng, _ => 0) is not { } encounter) return null;
        if (PickInscribedReward(rows, Stats(p), rng) is not { } row) return null;
        uint sacrifice = uint.MaxValue, result = uint.MaxValue;
        int rewardType = row.Int("RewardType");
        if (rewardType == 2)
        {
            if (DropsFor(p).Card(rng, level) is not { } card) return null;
            sacrifice = card.Type.Hash;
        }
        else if (rewardType == 4)
        {
            var catalog = UniquesFor(p);
            var drops = DropsFor(p);
            var uniques = catalog.All.Where(u => !u.EncounterOnly && drops.IsDropEligibleUnique(u, level)
                && catalog.NameWord(u) is not null && items.Find(u.BaseTypeId) is { Supported: true })
                .DistinctBy(catalog.NameWord).ToArray();
            // Only the Ruthless rows name the two rarity bands. [ESTIMATE] Group the drop
            // catalog's six unique tiers into Common, Uncommon, Rare and Mythic.
            int Band(UniqueCatalog.Definition unique) => drops.UniqueTierOf(unique.Name) switch
            {
                "T0" or "T1" => 3, "T2" => 2, "T3" => 1, _ => 0,
            };
            int band = row.Text("Id") switch
            {
                "HardModeCommonUncommon" => 0, "HardModeUncommonRare" => 1, "HardModeRareMythic" => 2, _ => -1,
            };
            // A named exchange needs both items. PickUnique's ordinary no-drop chance
            // can otherwise discard almost every Ruthless Mythic result (total weight < 1).
            UniqueCatalog.Definition? PickExchange(UniqueCatalog.Definition[] pool)
            {
                double Weight(UniqueCatalog.Definition u) => Math.Max(0, drops.UniqueWeight(u.Name));
                double pick = rng.NextDouble() * pool.Sum(Weight);
                foreach (var u in pool) if ((pick -= Weight(u)) < 0) return u;
                return null;
            }
            var inputs = band < 0 ? uniques : uniques.Where(u => Band(u) == band).ToArray();
            if (PickExchange(inputs) is not { } input) return null;
            sacrifice = catalog.NameWord(input)!.Value;
            var outputs = uniques.Where(u => catalog.NameWord(u) != sacrifice && (band < 0 || Band(u) == band + 1)).ToArray();
            if (PickExchange(outputs) is not { } output) return null;
            result = catalog.NameWord(output)!.Value;
        }
        var modifiers = new List<ushort>();
        for (int i = 0; i < Math.Clamp(level / 15, 1, 6); i++)
        {
            var offered = UltimatumTables.Offers(modifiers, rng.Next(), i, encounter.Row, new(Faridun: true));
            if (offered.Count == 0) break;
            ushort selected = offered[rng.Next(offered.Count)];
            if (UltimatumTables.Find(selected)?.Previous is int previous)
                modifiers.RemoveAll(h => UltimatumTables.Find(h)?.Row == previous);
            modifiers.Add(selected);
        }
        return ItemCatalog.Create(type) with { ItemLevel = level, UltimatumTrial = new(level, encounter.Hash,
            (ushort)row.Int("HASH16"), modifiers, (byte)rewardType, sacrifice, result) };
    }
}

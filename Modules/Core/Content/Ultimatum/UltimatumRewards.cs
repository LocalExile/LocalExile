using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using System.Runtime.CompilerServices;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    static readonly string[] RewardCategories = ["currency_items", "divination_cards", "unique_items", "gem", "jewellery", "maps",
        "breach", "essence", "fragments", "fossils", "legion", "blight", "delirium", "heist", "corrupted_rares", "catalyst", "inscribed_ultimatums"];

    static readonly ConditionalWeakTable<ItemCatalog, GemRewards> GemPools = new();

    // Scarabs retired in 3.29 (Rusted/Polished/Gilded/Winged) are not in the client Scarabs table; no table (synthetic tests) means no filter.
    static HashSet<int>? liveScarabs;

    static void LoadScarabs() =>
        liveScarabs = ClientTables.Has("Scarabs") ? ClientTables.Table("Scarabs").SelectMany(r => r.Ints("Items")).ToHashSet() : null;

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
            && RewardPool(drop.Player, live.Level, "catalyst") is { Length: > 0 } catalysts)
            drop.Stacks.Add((catalysts[Random.Shared.Next(catalysts.Length)].Id, 10));
    }

    static ItemCatalog.BaseType[] RewardPool(Player p, byte level, string category)
    {
        var items = ItemsFor(p);
        if (category == "gem") return GemPools.GetOrCreateValue(items).AtLevel(items, level);
        if (category == "heist" && Stats(p).GetValueOrDefault(Stat.MapDisableHeistCoinContractBlueprintDrops) > 0)
            return [];
        var live = liveScarabs;
        IEnumerable<ItemCatalog.BaseType> candidates = category switch
        {
            "currency_items" => ItemDrops.Currency.Select(c => items.Find(c.Id)).OfType<ItemCatalog.BaseType>(),
            "catalyst" => ClientTables.TableOrEmpty("AlternateQualityTypes").Where(row => row.Bool("IsCatalyst"))
                .Select(row => items.Row(row.Int("Item"))).OfType<ItemCatalog.BaseType>(),
            _ => items.All.Where(t => !(live is not null && t.Id.StartsWith("Metadata/Items/Scarabs/", StringComparison.Ordinal)
                    && !live.Contains(t.Row))
                && !t.Id.Contains("/ScoutingReports/", StringComparison.Ordinal)
                && !t.Id.StartsWith("Metadata/Items/Currency/CurrencyAfflictionOrb", StringComparison.Ordinal)
                && category switch
            {
                "divination_cards" => t.Class == "DivinationCard",
                "jewellery" => t.Class is "Ring" or "Amulet" or "Belt" && ItemDrops.Droppable(t),
                "maps" => t.Class == "Map" && ItemDrops.Droppable(t),
                "breach" => t.Id.Contains("Breach", StringComparison.Ordinal) && t.Class is "StackableCurrency" or "MapFragment",
                "essence" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal),
                // Unrelenting Timeless Emblems (...Uber) were removed in 3.29.0.
                "fragments" => t.Class == "MapFragment" && t.Id.StartsWith("Metadata/Items/MapFragments/", StringComparison.Ordinal)
                    && !(t.Id.Contains("CurrencyLegionFragment", StringComparison.Ordinal) && t.Id.EndsWith("Uber", StringComparison.Ordinal)),
                "fossils" => t.Id.Contains("DelveCrafting", StringComparison.Ordinal) || t.Id.Contains("DelveFossil", StringComparison.Ordinal),
                // 3.29.0: Timeless Splinters (Legion encounters only), Unrelenting emblems (removed) and Enshrouding Crystals
                // (Generals in maps only) do not drop here.
                "legion" => t.Id.Contains("Legion", StringComparison.Ordinal) && t.Class is "StackableCurrency" or "MapFragment"
                    && !t.Id.StartsWith("Metadata/Items/Currency/CurrencyLegion", StringComparison.Ordinal)
                    && !t.Id.Contains("LegionCocoon", StringComparison.Ordinal)
                    && !t.Id.EndsWith("Uber", StringComparison.Ordinal),
                "blight" => t.Id.StartsWith("Metadata/Items/Currency/Mushrune", StringComparison.Ordinal),
                "delirium" => t.Id.Contains("Delirium", StringComparison.Ordinal) && t.Class is "StackableCurrency" or "MapFragment",
                "heist" => t.Id == "Metadata/Items/Heist/HeistCoin",
                "corrupted_rares" => ItemDrops.EquipmentClasses.Contains(t.Class) && ItemDrops.Droppable(t),
                "inscribed_ultimatums" => t.Id == UltimatumTables.ItemisedTrial,
                _ => false,
            }),
        };
        return [.. candidates.Where(t => t.Supported && t.DropLevel <= level && (category != "maps" || level >= 68))];
    }

    static Item? RollReward(Player p, byte level, int round, Random rng, bool mapOwner)
    {
        bool forcedCatalyst = S(p, "map_ultimatum_rewards_are_catalysts") > 0;
        // Category weights and stack growth are server calibration; native area stats multiply the corresponding category.
        var pools = (forcedCatalyst ? new[] { "catalyst" } : RewardCategories).Select(category =>
            (Category: category, Pool: RewardPool(p, level, category), Weight: Math.Max(0L,
                (category is "unique_items" or "inscribed_ultimatums" ? 10 : 100) * (100L + S(p, $"map_ultimatum_reward_{category}_chance_+%")))))
            .Where(c => c.Pool.Length > 0 || c.Category == "unique_items").ToArray();
        long total = pools.Sum(c => c.Weight);
        if (total <= 0) return null;
        long pick = rng.NextInt64(total);
        var chosen = pools[^1];
        foreach (var candidate in pools) if ((pick -= candidate.Weight) < 0) { chosen = candidate; break; }
        if (chosen.Category == "heist")
        {
            var contracts = new HeistContractDrops(p, level);
            // One candidate per eligible contract alongside the ordinary Marker stack.
            if (contracts.Count > 0 && rng.Next(contracts.Count + chosen.Pool.Length) < contracts.Count)
                return contracts.Roll(rng)?.Item;
        }
        if (chosen.Category == "inscribed_ultimatums") return CreateInscribedReward(p, level, rng);
        if (chosen.Category == "unique_items")
        {
            var uniques = UniquesFor(p).All.Where(u => !u.EncounterOnly && DropsFor(p).IsDropEligibleUnique(u, level)
                && ItemsFor(p).Find(u.BaseTypeId) is { Supported: true }).ToArray();
            var selected = DropsFor(p).PickUnique(uniques, rng);
            return selected is not null && UniquesFor(p).Create(selected, rng) is { } unique
                ? unique with { ItemLevel = level, Corrupted = true } : null;
        }
        var weighted = chosen.Category == "currency_items" ? DropsFor(p).CurrencyDrop(level, rng, excludeScrolls: true)
            : chosen.Category == "divination_cards" ? DropsFor(p).Card(rng, level, areaId: null, mapTier: 0) : null;
        var type = weighted?.Type ?? chosen.Pool[rng.Next(chosen.Pool.Length)];
        int tier = Math.Max(1, round + S(p, "map_ultimatum_reward_tiers_+"));
        int stackCount;
        if (chosen.Category == "currency_items")
        {
            double w = DropDataProvider.Default.Current.CurrencyWeights.TryGetValue(type.Id, out var row) ? row.Weight : 10.0;
            // Prevent rare chase currency (Divine, Exalt, Sacred, Mirror, Lock) from exploding into stacks of 10 on round 10.
            stackCount = w >= 80.0 ? Math.Min(tier, 8) : w >= 20.0 ? Math.Clamp((tier + 1) / 2, 1, 4) : 1;
        }
        else if (chosen.Category == "divination_cards")
        {
            double w = DropsFor(p).PublishedCategoryWeight("card", type.Id);
            stackCount = w >= 0.002 ? Math.Clamp((tier + 1) / 3, 1, 3) : 1;
        }
        else
        {
            stackCount = tier;
        }
        var item = (weighted?.Item ?? ItemCatalog.Create(type)) with { ItemLevel = level,
            StackSize = (ushort)Math.Clamp(stackCount, 1, Math.Max(1, (int)type.MaxStack)) };
        if (chosen.Category is "jewellery" or "corrupted_rares" || type.Class == "Map")
            item = RollsFor(p).Alchemy(item, rng) ?? item;
        if (chosen.Category is "corrupted_rares" or "gem" || type.Class == "Map") item = item with { Corrupted = true };
        if (chosen.Category == "gem")
            item = item with { GemExperience = ItemsFor(p).Gem(type)?.ExperienceFor(Math.Clamp(1 + tier, 1, 20)) ?? 0,
                Quality = (byte)Math.Min(20, tier) };
        if (chosen.Category == "catalyst" && mapOwner
            && rng.Next(100) < Math.Clamp(S(p, "map_ultimatum_faridun_%_chance_catalyst_rewards_converted_to_new_type"), 0, 100))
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
            var cards = RewardPool(p, level, "divination_cards");
            if (cards.Length == 0) return null;
            sacrifice = cards[rng.Next(cards.Length)].Hash;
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
            var inputs = band < 0 ? uniques : uniques.Where(u => Band(u) == band).ToArray();
            if (inputs.Length == 0) return null;
            sacrifice = catalog.NameWord(inputs[rng.Next(inputs.Length)])!.Value;
            var outputs = uniques.Where(u => catalog.NameWord(u) != sacrifice && (band < 0 || Band(u) == band + 1)).ToArray();
            if (outputs.Length == 0) return null;
            result = catalog.NameWord(outputs[rng.Next(outputs.Length)])!.Value;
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

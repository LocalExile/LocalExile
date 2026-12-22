using GameServer.Modding;

namespace GameServer.Modules.Harvest;

/// <summary>
/// What a grove monster gives when it dies: Crystallised Lifeforce of its seed's colour (HarvestSeedItems: 1 Wild,
/// 2 Vivid, 3 Primal) and its experience, both scaled by the grove's stats (<see cref="HarvestStats"/>, from the map's
/// composed area stats, so an Atlas passive, an Idol and a scarab that grant the same stat act the same). Both rules
/// run per kill and per experience gain: outside a grove instance they cost one table lookup.
/// </summary>
public static class HarvestLifeforce
{
    static readonly string[] HarvestLifeforceScaledInputs = ["base_amount", "doubled", "map_iiq", "lifeforce_inc", "quantity_divisor"];

    static int ComputeHarvestLifeforceScaled(double baseAmount, int doubled, int mapIiq, int lifeforceInc, double quantityDivisor)
    {
        int code = (int)Math.Round(baseAmount * (doubled != 0 ? 2d : 1d) * Math.Max(0d, 1d + mapIiq / quantityDivisor + lifeforceInc / 100d));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_harvest_lifeforce_roll", code, HarvestLifeforceScaledInputs,
            [baseAmount, doubled, mapIiq, lifeforceInc, quantityDivisor]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    const string FaridunItem = "Metadata/Items/Currency/HarvestSeedFaridun";

    /// <summary>The Sacred Blossom (BaseItemTypes CurrencyHarvestBossKey): in a map device it opens Oshabi's grove
    /// (MapDeviceRecipes HarvestBoss, WorldAreas HarvestLeagueBoss).</summary>
    public const string BlossomId = "Metadata/Items/MapFragments/CurrencyHarvestBossKey";

    // The drop chance (percent) and the base amount range by seed tier 1–4 (ForgottenArbiter's measurements, 3.19–3.22;
    // the server tables hold no lifeforce amounts).
    // The numbers live in world.db loot_constants (harvest.lifeforce.*); these literals are the logged fallbacks.
    static readonly LootConstant[] Chance = [null!, new("harvest.lifeforce.chance_pct.tier1", 2), new("harvest.lifeforce.chance_pct.tier2", 10), new("harvest.lifeforce.chance_pct.tier3", 100), new("harvest.lifeforce.chance_pct.tier4", 100)];
    static readonly LootConstant[] BaseMin = [null!, new("harvest.lifeforce.base_min.tier1", 4.5), new("harvest.lifeforce.base_min.tier2", 12), new("harvest.lifeforce.base_min.tier3", 37), new("harvest.lifeforce.base_min.tier4", 190)];
    static readonly LootConstant[] BaseMax = [null!, new("harvest.lifeforce.base_max.tier1", 10), new("harvest.lifeforce.base_max.tier2", 25), new("harvest.lifeforce.base_max.tier3", 57), new("harvest.lifeforce.base_max.tier4", 280)];
    static readonly LootConstant QuantityDivisor = new("harvest.lifeforce.quantity_divisor", 200), BlossomQuantityDivisor = new("harvest.blossom.quantity_divisor", 100);
    static readonly string[] HarvestBlossomDropChanceInputs = ["base_chance", "qty", "divisor"];
    static readonly string[] HarvestGroveXpScaledInputs = ["base_xp", "inc_pct"];

    // Tier 4 bosses in the Overgrown Grove (the whole-area grove, WorldAreas HarvestLeagueMemoryLine) also drop Crystallised
    // Rancour (3.29.0, poewiki "very high chance"); the percent is world.db loot_constants harvest.overgrown_grove.rancour_chance_pct.
    const string OvergrownGroveArea = "HarvestLeagueMemoryLine";
    static readonly LootConstant OvergrownRancourChance = new("harvest.overgrown_grove.rancour_chance_pct", 80);

    // The lifeforce BaseItemTypes Ids by colour (HarvestSeedItems.BaseItem), resolved on the first grove kill.
    static string?[]? _items;

    static string?[] Items(Player player)
    {
        if (_items is { } items) return items;
        items = new string?[4];
        foreach (var (colour, (baseItem, _)) in HarvestTables.Current.SeedItems)
            if ((uint)colour < 4) items[colour] = ItemsFor(player).Row(baseItem)?.Id;
        return _items = items;
    }

    /// <summary>The lifeforce one kill of a seed of <paramref name="tier"/> drops, as stacks (0, 1 or 2 counts): the tier's
    /// chance, then a uniform base amount × 2 with the Doubling scarab × (1 + map item quantity / 200 + increased lifeforce
    /// / 100), rounded; Doubling Season's chance drops a second stack of the same size.</summary>
    public static int Roll(Random random, HarvestStats stats, int tier, out int second)
    {
        second = 0;
        tier = Math.Clamp(tier, 1, 4);
        if (random.Next(100) >= Chance[tier].Value) return 0;
        double min = BaseMin[tier].Value, max = BaseMax[tier].Value;
        double amount = min + random.NextDouble() * (max - min);
        int count = ComputeHarvestLifeforceScaled(amount * stats.AstrolabeRewardFactor, stats.DoubleLifeforce ? 1 : 0,
            stats.Quantity, stats.LifeforceIncrease, QuantityDivisor.Value);
        if (count <= 0) return 0;
        if (stats.DuplicateLifeforceChance > 0 && random.Next(100) < stats.DuplicateLifeforceChance) second = count;
        return count;
    }

    /// <summary>GameEvents.Drops: a grove monster's lifeforce.</summary>
    public static void Drops(DropRoll drop)
    {
        if (!SacredGrove.TryMonster(drop.Player, drop.Monster.ObjectId, out var tag, out var stats)) return;
        drop.Quantity *= stats.AstrolabeRewardFactor;
        drop.Rarity *= stats.AstrolabeRewardFactor;
        // A Corpse-Grown monster (a Faridun seed, which replaces a Tier 3 seed) drops Crystallised Rancour (the wiki's
        // Harvest page); [G] one, in place of lifeforce.
        if (tag.Faridun)
        {
            drop.Stacks.Add((FaridunItem, 1));
            return;
        }
        if (tag.Tier >= 4)
        {
            Blossom(drop, stats);
            if (drop.Player.Layout.Id == OvergrownGroveArea && AreaRng(drop.Player).Next(100) < OvergrownRancourChance.Value)
                drop.Stacks.Add((FaridunItem, 1));
        }
        // Refiner's Bargain grants random Kingsmarch crops (250% of rolled Lifeforce) instead of Lifeforce.
        if (stats.RandomCropsInstead)
        {
            int cropJuice = Roll(AreaRng(drop.Player), stats, tag.Tier, out int cropSecond);
            if (cropJuice + cropSecond > 0)
                VillageResourceHooks.OnHarvestRefinersBargain(drop.Player, cropJuice + cropSecond, MapModsOf(drop.Player));
            return;
        }
        if ((uint)tag.Colour >= 4 || Items(drop.Player)[tag.Colour] is not { } item) return;
        int count = Roll(AreaRng(drop.Player), stats, tag.Tier, out int second);
        if (count > 0) drop.Stacks.Add((item, count));
        if (second > 0) drop.Stacks.Add((item, second));
    }

    /// <summary>A Tier 4 seed's boss drops the Sacred Blossom at world.db's chance for its variety (drop_boss_items),
    /// scaled by the area's item quantity (wiki: the chance scales with quantity). No row, no Blossom.</summary>
    static void Blossom(DropRoll drop, HarvestStats stats)
    {
        if (!DropDataProvider.Default.Current.BossItems.TryGetValue((drop.Monster.VarietyId, BlossomId), out var row)
            || row.Chance is not { } chance) return;
        double divisor = BlossomQuantityDivisor.Value;
        double scaledChance = chance * Math.Max(0, 1 + stats.Quantity / divisor);
        if (Quantities.HasOverrides)
            scaledChance = Quantities.OfDouble("harvest_blossom_drop_chance", scaledChance,
                HarvestBlossomDropChanceInputs, [chance, stats.Quantity, divisor], LeagueFor(drop.Player));
        if (AreaRng(drop.Player).NextDouble() >= scaledChance * stats.AstrolabeRewardFactor) return;
        drop.Items.Add(BlossomId);
        if (GameServer.Core.Diagnostics.ServerTrace.Drops)
            Console.WriteLine($"[harvest] {drop.Monster.VarietyId} rolled a Sacred Blossom");
    }

    /// <summary>GameEvents.Experience: map_harvest_monster_granted_experience_+% on a grove monster's kill.</summary>
    public static void Experience(ExperienceGain gain)
    {
        if (!SacredGrove.TryMonster(gain.Player, gain.Monster.ObjectId, out _, out var stats) || stats.ExperienceIncrease == 0) return;
        double scaled = Math.Clamp(gain.Experience * (1 + stats.ExperienceIncrease / 100.0), 0, uint.MaxValue);
        if (Quantities.HasOverrides)
            scaled = Math.Clamp(Quantities.OfDouble("harvest_grove_xp_scaled", scaled,
                HarvestGroveXpScaledInputs, [gain.Experience, stats.ExperienceIncrease], LeagueFor(gain.Player)), 0, uint.MaxValue);
        gain.Experience = (uint)scaled;
    }
}

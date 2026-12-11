using GameServer.Core.Protocol.Instance;


/// <summary>The native item-tooltip defences, before character-wide modifiers and slot conversions.</summary>
public static class ItemDefences
{
    public readonly record struct AltQualityBonus(int Life, int Mana, int Strength, int Dexterity, int Intelligence,
        int FireResistance, int ColdResistance, int LightningResistance)
    {
        public bool Any => Life != 0 || Mana != 0 || Strength != 0 || Dexterity != 0 || Intelligence != 0
            || FireResistance != 0 || ColdResistance != 0 || LightningResistance != 0;
    }

    static readonly string[] QualityInputs = ["quality", "plus_quality", "no_defences"],
        StepsInputs = ["effective_quality"],
        WardBasisInputs = ["ward_min", "ward_max", "roll"],
        RatingInputs = ["basis", "added", "increased", "quality"];

    internal static long AltQualitySteps(int quality, int plusQuality)
    {
        long q = Math.Max(0L, (long)quality + plusQuality);
        long code = q < 2 ? 0 : q / 2;
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("item_alt_quality_steps", code, StepsInputs, [q]), 0, long.MaxValue);
    }

    internal static AltQualityBonus AltQuality(Item item, ModCatalog mods)
    {
        long steps = AltQualitySteps(item.Quality, ItemModStats.LocalValue(item, mods, Stat.LocalItemQualityPlus));
        if (steps <= 0) return default;
        return new(
            Life: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalMaximumLifePer2PctQuality) * steps),
            Mana: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalMaximumManaPer2PctQuality) * steps),
            Strength: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalStrengthPer2PctQuality) * steps),
            Dexterity: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalDexterityPer2PctQuality) * steps),
            Intelligence: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalIntelligencePer2PctQuality) * steps),
            FireResistance: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalFireResistancePctPer2PctQuality) * steps),
            ColdResistance: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalColdResistancePctPer2PctQuality) * steps),
            LightningResistance: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalLightningResistancePctPer2PctQuality) * steps));
    }

    public static (int Armour, int Evasion, int EnergyShield) Calculate(Item item, ItemCatalog.BaseDefences defences,
        ModCatalog mods, byte? baseRoll = null) =>
        CalculateLocal(defences.AtRoll(baseRoll ?? item.DefenceBaseRoll), ItemModStats.Local(item, mods), item.Quality);

    internal static long EffectiveQuality(int itemQuality, long plusQuality, bool noDefences)
    {
        long code = noDefences ? 0 : Math.Max(0L, (long)itemQuality + plusQuality);
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("item_defence_effective_quality", code, QualityInputs, [itemQuality, plusQuality, noDefences ? 1 : 0]), 0, long.MaxValue);
    }

    internal static long WardBasis(int wardMin, int wardMax, int roll)
    {
        long code = wardMin + (((long)wardMax - wardMin) * roll + 15) / 31;
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("item_defence_ward_basis", code, WardBasisInputs, [wardMin, wardMax, roll]), 0, int.MaxValue);
    }

    internal static int Rating(long basis, long added, long increased, long quality)
    {
        float factor = Math.Max(0f, 1f + increased * 0.01f) * (1f + quality * 0.01f);
        float value = Math.Max(0L, basis + added) * factor + 0.5f;
        int code = value >= int.MaxValue ? int.MaxValue : (int)value;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("item_defence_rating", code, RatingInputs, [basis, added, increased, quality]), 0, int.MaxValue);
    }

    public static int Ward(Item item, ItemCatalog.BaseDefences defences, ModCatalog mods, byte? baseRoll = null)
    {
        int roll = baseRoll ?? item.DefenceBaseRoll;
        if (roll > Item.SpecialDefenceBaseRoll) throw new ArgumentOutOfRangeException(nameof(baseRoll));
        if (roll == Item.SpecialDefenceBaseRoll) roll = 0;
        long basis = WardBasis(defences.WardMin, defences.WardMax, roll);
        var local = ItemModStats.Local(item, mods);
        long quality = EffectiveQuality(item.Quality, local.GetValueOrDefault(Stat.LocalItemQualityPlus),
            local.GetValueOrDefault(Stat.LocalQualityDoesNotIncreaseDefences) != 0);
        return Rating(basis, local.GetValueOrDefault(Stat.LocalWard), local.GetValueOrDefault(Stat.LocalWardPlusPct), quality);
    }

    /// <summary>Local defences from an already resolved modifier map, using the minimum base roll.</summary>
    public static (int Armour, int Evasion, int EnergyShield) Of(
        ItemCatalog.BaseDefences baseDefences, IReadOnlyDictionary<uint, int> local, int quality) =>
        CalculateLocal(baseDefences.AtRoll(0), local, quality);

    static (int Armour, int Evasion, int EnergyShield) CalculateLocal(
        (int Armour, int Evasion, int EnergyShield) basis, IReadOnlyDictionary<uint, int> local, int itemQuality)
    {
        long Get(uint name) => local.GetValueOrDefault(name);
        long quality = EffectiveQuality(itemQuality, Get(Stat.LocalItemQualityPlus), Get(Stat.LocalQualityDoesNotIncreaseDefences) != 0);
        long shared = Get(Stat.LocalArmourAndEvasionPlusPct) + Get(Stat.LocalArmourAndEvasionAndEnergyShieldPlusPct);
        int armour = Rating(basis.Armour, Get(Stat.LocalBasePhysicalDamageReductionRating),
            Get(Stat.LocalPhysicalDamageReductionRatingPlusPct) + Get(Stat.LocalArmourAndEnergyShieldPlusPct) + shared, quality);
        int evasion = Rating(basis.Evasion, Get(Stat.LocalBaseEvasionRating) + Get(Stat.LocalEvasionRatingAndEnergyShield),
            Get(Stat.LocalEvasionRatingPlusPct) + Get(Stat.LocalEvasionAndEnergyShieldPlusPct) + shared, quality);
        // Native 3.29.3c ES getter 0x1424b5f00: either prohibition wins over base, flat mods, increases and quality.
        int energyShield = Get(Stat.LocalNoEnergyShield) != 0
            || Get(Stat.LocalUniqueTabulaRasaNoRequirementOrEnergyShield) != 0 ? 0
            : Rating(basis.EnergyShield, Get(Stat.LocalEnergyShield) + Get(Stat.LocalEvasionRatingAndEnergyShield),
                Get(Stat.LocalEnergyShieldPlusPct) + Get(Stat.LocalArmourAndEnergyShieldPlusPct)
                + Get(Stat.LocalEvasionAndEnergyShieldPlusPct) + Get(Stat.LocalArmourAndEvasionAndEnergyShieldPlusPct), quality);
        return (armour, evasion, energyShield);
    }
}

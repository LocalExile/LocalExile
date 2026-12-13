using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;


/// <summary>A weapon's local item damage and duration, before character, skill and support modifiers.</summary>
public static class ItemWeaponStats
{
    public readonly record struct AltQualityBonus(int AttackSpeedPct, int CriticalStrikeChancePct, int WeaponRange,
        int AccuracyPct, int ElementalDamagePct, int AreaOfEffectPct)
    {
        public bool Any => AttackSpeedPct != 0 || CriticalStrikeChancePct != 0 || WeaponRange != 0
            || AccuracyPct != 0 || ElementalDamagePct != 0 || AreaOfEffectPct != 0;
    }

    public sealed record Result(DamagePacket Damage, int AttackMs)
    {
        public AltQualityBonus AltQuality { get; init; }
    }

    static readonly string[] QualityInputs = ["item_quality", "bonus_quality"],
        BoundInputs = ["flat", "increased", "quality"],
        AttackMsInputs = ["base_ms", "local_speed_pct"];

    internal static long EffectiveQuality(int itemQuality, long bonusQuality)
    {
        long code = Math.Max(0L, (long)itemQuality + bonusQuality);
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("item_weapon_effective_quality", code, QualityInputs, [itemQuality, bonusQuality]), 0, long.MaxValue);
    }

    internal static AltQualityBonus AltQuality(Func<uint, long> get, int itemQuality)
    {
        long q = EffectiveQuality(itemQuality, get(Stat.LocalItemQualityPlus));
        if (q < 2) return default;
        return new(
            AttackSpeedPct: ActorScale.Saturate(get(Stat.LocalAttackSpeedPlusPctPer8PctQuality) * (q / 8)),
            CriticalStrikeChancePct: ActorScale.Saturate(get(Stat.LocalCriticalStrikeChancePlusPctPer4PctQuality) * (q / 4)),
            WeaponRange: ActorScale.Saturate(get(Stat.LocalWeaponRangePlusPer10PctQuality) * (q / 10)),
            AccuracyPct: ActorScale.Saturate(get(Stat.LocalAccuracyRatingPlusPctPer2PctQuality) * (q / 2)),
            ElementalDamagePct: ActorScale.Saturate(get(Stat.LocalElementalDamagePlusPctPer2PctQuality) * (q / 2)),
            AreaOfEffectPct: ActorScale.Saturate(get(Stat.LocalAreaOfEffectPlusPctPer4PctQuality) * (q / 4)));
    }

    internal static AltQualityBonus AltQuality(Item item, ModCatalog mods)
    {
        long q = EffectiveQuality(item.Quality, ItemModStats.LocalValue(item, mods, Stat.LocalItemQualityPlus));
        if (q < 2) return default;
        return new(
            AttackSpeedPct: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalAttackSpeedPlusPctPer8PctQuality) * (q / 8)),
            CriticalStrikeChancePct: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalCriticalStrikeChancePlusPctPer4PctQuality) * (q / 4)),
            WeaponRange: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalWeaponRangePlusPer10PctQuality) * (q / 10)),
            AccuracyPct: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalAccuracyRatingPlusPctPer2PctQuality) * (q / 2)),
            ElementalDamagePct: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalElementalDamagePlusPctPer2PctQuality) * (q / 2)),
            AreaOfEffectPct: ActorScale.Saturate((long)ItemModStats.LocalValue(item, mods, Stat.LocalAreaOfEffectPlusPctPer4PctQuality) * (q / 4)));
    }

    /// <summary>PoB 3.29.x Item.lua: local physical increases and ordinary quality multiply, then round once.
    /// Elemental local increases apply to fire, cold and lightning; chaos has only its local flat range here.</summary>
    public static Result Calculate(Item item, (int AttackMs, int Min, int Max, int Range) basis, ModCatalog mods,
        StatConditions.Subject subject = default, Func<string, bool>? statExists = null, int level = 0)
    {
        // Keep signed sources wide until the completed item value is bounded. Multiple native mod sections can
        // contribute to the same local key, including opposing values that cancel before scaling.
        var local = new Dictionary<uint, long>();
        foreach (var (name, value) in ItemModStats.Values(item, mods, local: true, subject: subject, statExists: statExists))
        {
            // Stats 1678-1683 are weapon-local. The subject has already selected the active hand.
            uint key = name switch
            {
                Stat.UniqueLocalMinimumAddedFireDamageWhenInMainHand => Stat.LocalMinimumAddedFireDamage,
                Stat.UniqueLocalMaximumAddedFireDamageWhenInMainHand => Stat.LocalMaximumAddedFireDamage,
                Stat.UniqueLocalMinimumAddedColdDamageWhenInOffHand => Stat.LocalMinimumAddedColdDamage,
                Stat.UniqueLocalMaximumAddedColdDamageWhenInOffHand => Stat.LocalMaximumAddedColdDamage,
                Stat.UniqueLocalMinimumAddedChaosDamageWhenInOffHand => Stat.LocalMinimumAddedChaosDamage,
                Stat.UniqueLocalMaximumAddedChaosDamageWhenInOffHand => Stat.LocalMaximumAddedChaosDamage,
                _ => name,
            };
            if (key != name && subject.Value is null) continue;
            local[key] = local.GetValueOrDefault(key) + value;
        }
        return Calculate(basis, name => local.GetValueOrDefault(name), item.Quality, level);
    }

    public static Result Calculate((int AttackMs, int Min, int Max, int Range) basis,
        Func<uint, long> Get, int itemQuality) => Calculate(basis, Get, itemQuality, 0);

    static Result Calculate((int AttackMs, int Min, int Max, int Range) basis,
        Func<uint, long> Get, int itemQuality, int level)
    {
        long effectiveQuality = EffectiveQuality(itemQuality, Get(Stat.LocalItemQualityPlus));
        long quality = Get(Stat.LocalQualityDoesNotIncreasePhysicalDamage) != 0 ? 0 : effectiveQuality;
        var altQuality = AltQuality(Get, itemQuality);

        int Bound(long value, long increased, long quality = 0)
        {
            decimal flat = Math.Max(0L, value);
            decimal factor = Math.Max(0m, 100m + increased) / 100m;
            decimal qualityFactor = 1 + quality / 100m;
            int code;
            if (flat == 0 || factor == 0) code = 0;
            // Compare before multiplying: extreme synthetic source totals cannot overflow decimal, and no
            // intermediate saturation can erase a later reduction. Real item values round halfway up once.
            else if (flat >= int.MaxValue / factor / qualityFactor) code = int.MaxValue;
            else code = (int)Math.Round(flat * factor * qualityFactor, 0, MidpointRounding.AwayFromZero);
            return !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("item_weapon_damage_bound", code, BoundInputs, [flat, increased, quality]), 0, int.MaxValue);
        }

        var hit = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            if (type == DamageType.Physical && Get(Stat.LocalWeaponNoPhysicalDamage) != 0) continue;
            string slug = type.ToString().ToLowerInvariant();
            long minimum = (type == DamageType.Physical ? basis.Min : 0L) + Get(Stat.Of($"local_minimum_added_{slug}_damage"));
            long maximum = (type == DamageType.Physical ? basis.Max : 0L) + Get(Stat.Of($"local_maximum_added_{slug}_damage"));
            if (type == DamageType.Physical && level >= 3)
            {
                int steps = level / 3;
                minimum += steps * Get(Stat.LocalAttackMinimumAddedPhysicalDamagePer3Levels);
                maximum += steps * Get(Stat.LocalAttackMaximumAddedPhysicalDamagePer3Levels);
            }
            long increased = type == DamageType.Physical ? Get(Stat.LocalPhysicalDamagePlusPct)
                : DamageTypes.IsElemental(type) ? Get(Stat.LocalElementalDamagePlusPct) : 0;

            int lo = Bound(minimum, increased, type == DamageType.Physical ? quality : 0);
            int hi = Bound(maximum, increased, type == DamageType.Physical ? quality : 0);
            hit = hit.Add(type, new DamageRange(lo, Math.Max(lo, hi)));
        }

        // Local attack speed belongs to the item duration and must not be multiplied into the character's
        // increased-speed bucket again. Preserve the existing integer-ms convention and its one-ms floor.
        // The positive denominator guard is numeric protection, not a measured official minimum attack rate.
        long localAttackSpeedPct = Get(Stat.LocalAttackSpeedPlusPct) + altQuality.AttackSpeedPct;
        decimal duration = Math.Max(1, basis.AttackMs) * 100m / Math.Max(1m, 100m + localAttackSpeedPct);
        int attackMs = (int)Math.Clamp(Math.Round(duration), 1, int.MaxValue);
        if (Quantities.HasOverrides)
            attackMs = (int)Math.Clamp(Quantities.Of("item_weapon_attack_ms", attackMs, AttackMsInputs, [basis.AttackMs, localAttackSpeedPct]), 1, int.MaxValue);
        return new(hit, attackMs) { AltQuality = altQuality };
    }
}

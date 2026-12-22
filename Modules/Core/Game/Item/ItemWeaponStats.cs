using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;


/// <summary>A weapon's local item damage and duration, before character, skill and support modifiers.</summary>
public static class ItemWeaponStats
{
    public sealed record Result(DamagePacket Damage, int AttackMs);

    static readonly string[] QualityInputs = ["item_quality", "bonus_quality"],
        BoundInputs = ["flat", "increased", "quality"],
        AttackMsInputs = ["base_ms", "local_speed_pct"];

    static readonly (DamageType Type, uint Min, uint Max)[] LocalAddedStats =
    [
        (DamageType.Physical, Stat.Of("local_minimum_added_physical_damage"), Stat.Of("local_maximum_added_physical_damage")),
        (DamageType.Lightning, Stat.Of("local_minimum_added_lightning_damage"), Stat.Of("local_maximum_added_lightning_damage")),
        (DamageType.Cold, Stat.Of("local_minimum_added_cold_damage"), Stat.Of("local_maximum_added_cold_damage")),
        (DamageType.Fire, Stat.Of("local_minimum_added_fire_damage"), Stat.Of("local_maximum_added_fire_damage")),
        (DamageType.Chaos, Stat.Of("local_minimum_added_chaos_damage"), Stat.Of("local_maximum_added_chaos_damage")),
    ];

    internal static long EffectiveQuality(int itemQuality, long bonusQuality)
    {
        long code = Math.Max(0L, (long)itemQuality + bonusQuality);
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("item_weapon_effective_quality", code, QualityInputs, [itemQuality, bonusQuality]), 0, long.MaxValue);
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
        for (int i = 0; i < LocalAddedStats.Length; i++)
        {
            var (type, minStat, maxStat) = LocalAddedStats[i];
            if (type == DamageType.Physical && Get(Stat.LocalWeaponNoPhysicalDamage) != 0) continue;
            long minimum = (type == DamageType.Physical ? basis.Min : 0L) + Get(minStat);
            long maximum = (type == DamageType.Physical ? basis.Max : 0L) + Get(maxStat);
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
        long localAttackSpeedPct = Get(Stat.LocalAttackSpeedPlusPct);
        decimal duration = Math.Max(1, basis.AttackMs) * 100m / Math.Max(1m, 100m + localAttackSpeedPct);
        int attackMs = (int)Math.Clamp(Math.Round(duration), 1, int.MaxValue);
        if (Quantities.HasOverrides)
            attackMs = (int)Math.Clamp(Quantities.Of("item_weapon_attack_ms", attackMs, AttackMsInputs, [basis.AttackMs, localAttackSpeedPct]), 1, int.MaxValue);
        return new(hit, attackMs);
    }
}

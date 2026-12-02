using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;


/// <summary>A weapon's local item damage and duration, before character, skill and support modifiers.</summary>
public static class ItemWeaponStats
{
    public sealed record Result(DamagePacket Damage, int AttackMs);

    /// <summary>PoB 3.29.x Item.lua: local physical increases and ordinary quality multiply, then round once.
    /// Elemental local increases apply to fire, cold and lightning; chaos has only its local flat range here.</summary>
    public static Result Calculate(Item item, (int AttackMs, int Min, int Max, int Range) basis, ModCatalog mods,
        StatConditions.Subject subject = default, Func<string, bool>? statExists = null, int level = 0, bool mainHand = true)
    {
        // Keep signed sources wide until the completed item value is bounded. Multiple native mod sections can
        // contribute to the same local key, including opposing values that cancel before scaling.
        var local = new Dictionary<uint, long>();
        foreach (var (name, value) in ItemModStats.Values(item, mods, local: true, subject: subject, statExists: statExists))
            local[name] = local.GetValueOrDefault(name) + value;
        return Calculate(basis, name => local.GetValueOrDefault(name), item.Quality, level, mainHand);
    }

    public static Result Calculate((int AttackMs, int Min, int Max, int Range) basis,
        Func<uint, long> Get, int itemQuality, bool mainHand = true) => Calculate(basis, Get, itemQuality, 0, mainHand);

    static Result Calculate((int AttackMs, int Min, int Max, int Range) basis,
        Func<uint, long> Get, int itemQuality, int level, bool mainHand)
    {
        long rawQuality = Math.Max(0L, itemQuality + Get(Stat.LocalItemQualityPlus));
        long quality = Get(Stat.LocalQualityDoesNotIncreasePhysicalDamage) != 0 ? 0 : rawQuality;

        int Bound(long value, long increased, long quality = 0)
        {
            decimal flat = Math.Max(0L, value);
            decimal factor = Math.Max(0m, 100m + increased) / 100m;
            decimal qualityFactor = 1 + quality / 100m;
            if (flat == 0 || factor == 0) return 0;
            // Compare before multiplying: extreme synthetic source totals cannot overflow decimal, and no
            // intermediate saturation can erase a later reduction. Real item values round halfway up once.
            if (flat >= int.MaxValue / factor / qualityFactor) return int.MaxValue;
            return (int)Math.Round(flat * factor * qualityFactor, 0, MidpointRounding.AwayFromZero);
        }

        var hit = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            if (type == DamageType.Physical && Get(Stat.LocalWeaponNoPhysicalDamage) != 0) continue;
            string slug = type.ToString().ToLowerInvariant();
            long minimum = (type == DamageType.Physical ? basis.Min : 0L) + Get(Stat.Of($"local_minimum_added_{slug}_damage"))
                + (mainHand && type == DamageType.Fire ? Get(Stat.UniqueLocalMinimumAddedFireDamageWhenInMainHand) : 0L)
                + (!mainHand && type == DamageType.Chaos ? Get(Stat.UniqueLocalMinimumAddedChaosDamageWhenInOffHand) : 0L);
            long maximum = (type == DamageType.Physical ? basis.Max : 0L) + Get(Stat.Of($"local_maximum_added_{slug}_damage"))
                + (mainHand && type == DamageType.Fire ? Get(Stat.UniqueLocalMaximumAddedFireDamageWhenInMainHand) : 0L)
                + (!mainHand && type == DamageType.Chaos ? Get(Stat.UniqueLocalMaximumAddedChaosDamageWhenInOffHand) : 0L);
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
        long altQualitySpeed = (rawQuality / 8) * Get(Stat.LocalAttackSpeedPlusPctPer8PctQuality);
        decimal duration = Math.Max(1, basis.AttackMs) * 100m / Math.Max(1m, 100m + Get(Stat.LocalAttackSpeedPlusPct) + altQualitySpeed);
        int attackMs = (int)Math.Clamp(Math.Round(duration), 1, int.MaxValue);
        return new(hit, attackMs);
    }
}

using GameServer.Core.World;

/// <summary>
/// Zero-allocation, table-driven dynamic scaling engine for Batch 8 (<c>_per_*</c> / count-based stats).
/// Converts attribute, pool, charge, and nearby-corpse coefficients into existing plain stats
/// inside <see cref="Game"/> player stat steps.
/// </summary>
public static class DynamicScalingStats
{
    /// <summary>Nearby corpse search radius in world cells (6 metres, matching Necromancer corpse auras).</summary>
    public const int NearbyCorpseRadius = 60;

    /// <summary>Cap for <c>life_regeneration_rate_per_minute_%_per_nearby_corpse_up_to_3%</c> (3%/s = 180%/min).</summary>
    public const int NearbyCorpseLifeRegenPctCap = 180;

    enum AttributeOrPoolSource : byte { Strength, Ward, EnduranceCharges }

    readonly record struct AttributeOrPoolRule(
        uint SourceStat,
        uint TargetStat,
        AttributeOrPoolSource Source,
        int Divisor = 1);

    readonly record struct CorpseRule(
        uint SourceStat,
        uint TargetStat,
        int Cap = int.MaxValue);

    static readonly AttributeOrPoolRule[] AttributeAndPoolRules =
    [
        new(Stat.SkillEffectDurationPlusPctPer10Strength, Stat.SkillEffectDurationPlusPct, AttributeOrPoolSource.Strength, Divisor: 10),
        new(Stat.CooldownRecoveryRatePlusPctPer100Ward, Stat.BaseCooldownSpeedPlusPct, AttributeOrPoolSource.Ward, Divisor: 100),
        new(Stat.BleedingDotMultiplierPlusPerEnduranceCharge, Stat.BleedingDotMultiplierPlus, AttributeOrPoolSource.EnduranceCharges),
    ];

    static readonly CorpseRule[] CorpseRules =
    [
        new(Stat.LifeRegenerationRatePerMinutePctPerNearbyCorpseUpTo3Pct, Stat.LifeRegenerationRatePerMinutePct, Cap: NearbyCorpseLifeRegenPctCap),
    ];

    /// <summary>Counts non-shattered corpses within <see cref="NearbyCorpseRadius"/> of <paramref name="player"/> without allocations.</summary>
    public static int CountNearbyCorpses(Player player, double now)
    {
        if (player.Area is not { } area) return 0;
        var dead = area.SyncDeadMonsters();
        if (dead.Count == 0) return 0;
        var position = player.Walk.Position(now);
        int count = 0;
        for (int i = 0; i < dead.Count; i++)
        {
            var monster = dead[i].Monster;
            if (monster.Dead && monster.Life == 0 && !monster.CorpseConsumed
                && !monster.Ailments.Shattered && Game.CorpseTypeAllowsUse(monster)
                && Game.Dist(monster.Walk.Position(now), position) <= NearbyCorpseRadius)
                count++;
        }
        return count;
    }

    /// <summary>Applies nearby-corpse percent life regeneration scaling. Returns true when any corpse-scaling
    /// stat is present on the player so the caller can schedule periodic re-evaluation.</summary>
    public static bool ApplyCorpseStats(Player player, StatMap stats, double now)
    {
        bool anyRule = false;
        for (int i = 0; i < CorpseRules.Length; i++)
            if (stats.GetValueOrDefault(CorpseRules[i].SourceStat) != 0)
            {
                anyRule = true;
                break;
            }
        if (!anyRule || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        int corpses = CountNearbyCorpses(player, now);
        if (corpses <= 0) return true;
        for (int i = 0; i < CorpseRules.Length; i++)
        {
            var rule = CorpseRules[i];
            int perCorpse = stats.GetValueOrDefault(rule.SourceStat);
            if (perCorpse == 0) continue;
            long scaled = (long)perCorpse * corpses;
            if (rule.Cap != int.MaxValue) scaled = Math.Clamp(scaled, 0L, rule.Cap);
            AddTo(stats, rule.TargetStat, scaled);
        }
        return true;
    }

    /// <summary>Applies strength, ward, and endurance-charge scaling after <c>ClassAttributes</c> populates final attributes.</summary>
    public static void ApplyAttributeAndPoolStats(StatMap stats, uint ward)
    {
        for (int i = 0; i < AttributeAndPoolRules.Length; i++)
        {
            var rule = AttributeAndPoolRules[i];
            int coefficient = stats.GetValueOrDefault(rule.SourceStat);
            if (coefficient == 0) continue;
            long count = rule.Source switch
            {
                AttributeOrPoolSource.Strength => Math.Max(0, stats.GetValueOrDefault(Stat.Strength)) / rule.Divisor,
                AttributeOrPoolSource.Ward => ward / (uint)rule.Divisor,
                AttributeOrPoolSource.EnduranceCharges => Math.Max(0, stats.GetValueOrDefault(Stat.CurrentEnduranceCharges)),
                _ => 0,
            };
            if (count > 0) AddTo(stats, rule.TargetStat, (long)coefficient * count);
        }
    }

    /// <summary>Ensures Elemental Conflux (e.g. Venarius' Astrolabe 6-influence gate) grants 100% ignite/shock chance.</summary>
    public static void ApplyElementalConflux(StatMap stats)
    {
        if (stats.GetValueOrDefault(Stat.VirtualHasElementalConflux) == 0) return;
        stats[Stat.BaseChanceToIgnitePct] = Math.Max(100, stats.GetValueOrDefault(Stat.BaseChanceToIgnitePct));
        stats[Stat.ChanceToShockPct] = Math.Max(100, stats.GetValueOrDefault(Stat.ChanceToShockPct));
    }

    static void AddTo(StatMap stats, uint key, long value)
    {
        if (value != 0) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
    }
}

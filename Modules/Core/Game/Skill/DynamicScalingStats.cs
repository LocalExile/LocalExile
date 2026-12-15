using System.Numerics;
using GameServer.Core;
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

    enum AttributeSource : byte { Strength, Dexterity, Intelligence }

    readonly record struct AttributeRule(
        uint SourceStat,
        uint TargetStat,
        AttributeSource Source,
        int Divisor = 1);

    readonly record struct CorpseRule(
        uint SourceStat,
        uint TargetStat,
        int Cap = int.MaxValue);

    static readonly AttributeRule[] AttributeRules =
    [
        new(Stat.MinionDamagePlusPctPer5Dex, Stat.MinionDamagePlusPct, AttributeSource.Dexterity, Divisor: 5),
        new(Stat.SkillEffectDurationPlusPctPer10Strength, Stat.SkillEffectDurationPlusPct, AttributeSource.Strength, Divisor: 10),
        new(Stat.ColdDamagePlusPctPer25Strength, Stat.ColdDamagePlusPct, AttributeSource.Strength, Divisor: 25),
        new(Stat.ColdDamagePlusPctPer25Dexterity, Stat.ColdDamagePlusPct, AttributeSource.Dexterity, Divisor: 25),
        new(Stat.ColdDamagePlusPctPer25Intelligence, Stat.ColdDamagePlusPct, AttributeSource.Intelligence, Divisor: 25),
    ];

    static readonly CorpseRule[] CorpseRules =
    [
        new(Stat.LifeRegenerationRatePerMinutePctPerNearbyCorpseUpTo3Pct, Stat.LifeRegenerationRatePerMinutePct, Cap: NearbyCorpseLifeRegenPctCap),
    ];

    /// <summary>Counts non-shattered corpses within <see cref="NearbyCorpseRadius"/> of <paramref name="player"/> without allocations.</summary>
    public static int CountNearbyCorpses(Player player, double now)
    {
        if (player.Area is not { } area) return 0;
        var position = player.Walk.Position(now);
        int count = 0;
        lock (area.Monsters)
        {
            var dead = area.SyncDeadMonsters();
            for (int i = 0; i < dead.Count; i++)
            {
                var monster = dead[i].Monster;
                if (monster.Dead && monster.Life == 0 && !monster.CorpseConsumed
                    && !monster.Ailments.Shattered && Game.CorpseTypeAllowsUse(monster)
                    && Game.Dist(monster.Walk.Position(now), position) <= NearbyCorpseRadius)
                    count++;
            }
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
        if (!anyRule || player.Closed || player.LeavingArea || player.PlayerLife == 0 || Game.InTown(player)) return false;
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

    /// <summary>Applies attribute scaling after <c>ClassAttributes</c> populates final attributes.</summary>
    public static void ApplyAttributeAndPoolStats(StatMap stats) => ApplyAttributeAndPoolStats(stats, null);

    internal static void ApplyAttributeAndPoolStats(StatMap stats, Player? player)
    {
        if (player is not null)
        {
            long level = player.Pools.Level;
            AddTo(stats, Stat.AttackDamagePlusPct, level * stats.GetValueOrDefault(Stat.AttackDamagePlusPctPerLevel));
            AddTo(stats, Stat.SpellDamagePlusPct, level * stats.GetValueOrDefault(Stat.SpellDamagePlusPctPerLevel));
            AddTo(stats, Stat.ElementalDamagePlusPct, level * stats.GetValueOrDefault(Stat.ElementalDamagePlusPctPerLevel));
            AddTo(stats, Stat.BasePhysicalDamagePctToConvertToChaos,
                level * stats.GetValueOrDefault(Stat.BasePhysicalDamagePctToConvertToChaosPerLevel));
        }
        if (stats.GetValueOrDefault(Stat.Dexterity) >= 200)
            AddTo(stats, Stat.ProjectileAttackDamagePlusPct, stats.GetValueOrDefault(Stat.ProjectileAttackDamagePlusPctWithAtLeast200Dex));
        for (int i = 0; i < AttributeRules.Length; i++)
        {
            var rule = AttributeRules[i];
            int coefficient = stats.GetValueOrDefault(rule.SourceStat);
            if (coefficient == 0) continue;
            if (rule.SourceStat == Stat.SkillEffectDurationPlusPctPer10Strength && player is not null
                && PhreciaNodeStats.ModRunsFor(GameEvents.DerivedStats, player)) continue;
            long count = rule.Source switch
            {
                AttributeSource.Strength => Math.Max(0, stats.GetValueOrDefault(Stat.Strength)) / rule.Divisor,
                AttributeSource.Dexterity => Math.Max(0, stats.GetValueOrDefault(Stat.Dexterity)) / rule.Divisor,
                AttributeSource.Intelligence => Math.Max(0, stats.GetValueOrDefault(Stat.Intelligence)) / rule.Divisor,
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

    /// <summary>Shield-defence conversions ("per 5 Maximum Energy Shield on Equipped Shield" / "per 5 Armour on Equipped Shield").</summary>
    public static (long Evasion, long EnergyShield) ShieldConversionBonuses(
        decimal shieldArmour, int shieldEnergyShield, Func<uint, int> get)
    {
        long evasion = shieldEnergyShield >= 5
            ? (long)(shieldEnergyShield / 5) * get(Stat.EvasionRatingPlusPer5MaximumEnergyShieldOnShield) : 0;
        long energyShield = shieldArmour >= 5m
            ? (long)(shieldArmour / 5m) * get(Stat.MaximumEnergyShieldPlusPer5ArmourOnShield) : 0;
        return (evasion, energyShield);
    }

    /// <summary>Radius for Bound By Destiny's 2-Elder nearby Unnerve aura (matching Intimidate's 25 cells), or 0 when inactive.</summary>
    public static int NearbyUnnerveRadius(IReadOnlyDictionary<uint, int> playerStats) =>
        playerStats.GetValueOrDefault(Stat.NearbyEnemiesAreUnnerved) > 0
        || playerStats.GetValueOrDefault(Stat.VirtualNearbyEnemiesAreUnnerved) > 0 ? 25 : 0;

    /// <summary>Whether the player is unaffected by Desecrated Ground.</summary>
    public static bool UnaffectedByDesecratedGround(Player player) =>
        Game.PlayerStat(player, Stat.UnaffectedByDesecratedGround) != 0;

    static readonly ushort[] FallbackPlayerBuffRows =
    [
        11,   // blood_rage
        12,   // righteous_fire
        65,   // phase_run
        108,  // immortal_call (legacy)
        109,  // vaal_immortal_call
        110,  // immortal_call (TriggeredGuards)
        114,  // molten_shell_damage_absorption
        215,  // onslaught
        269,  // stolen_mods_buff
        279,  // soul_eater
        297,  // unholy_might
        336,  // phasing
        407,  // fortify
        874,  // stolen_mods_inspired_learning
        895,  // arcane_surge
        901,  // innervation
        960,  // physical_aegis
        979,  // her_embrace_unique
        1012, // avatar_of_fire rotation
        1035, // intimidating_cry
        1090, // adrenaline
        1279, // intensity
        1302, // steelskin (TriggeredGuards)
        1310, // berserk
        1372, // puppet_master (Feeding Frenzy)
        1374, // elusive
        1484, // arcane_cloak (TriggeredGuards)
        1579, // empowered_attacks
        1699, // convergence
        1702, // primal_aegis
        1723, // unhinged
        1815, // cruelty
        1819, // petrified_blood
        1846, // lifetap
        1873, // trauma
        2221, // support_momentum_buff
    ];

    static volatile ulong[]? PlayerBuffRowMask;

    static ulong[] BuildPlayerBuffRowMask()
    {
        var table = ClientTables.Has("BuffDefinitions") ? ClientTables.Table("BuffDefinitions") : null;
        int maxRow = 2250;
        if (table is not null)
            for (int i = 0; i < table.Count; i++)
                if (table[i].Index > maxRow) maxRow = table[i].Index;
        var mask = new ulong[(maxRow >> 6) + 1];
        if (table is not null)
        {
            for (int i = 0; i < table.Count; i++)
            {
                var r = table[i];
                int row = r.Index;
                if ((uint)row > (uint)maxRow || row is 7 or 8) continue; // exclude god_mode / experience
                // BuffCategory: 1=Buff, 7=Shrine, 12=Aspect, 13=Herald, 15=StolenMods, 16=Link.
                // Excludes 2=Debuff/Ailment, 3=Charge, 4=Flask, 5=Curse, 14=Mark, 18=Misc/Hidden.
                int cat = r.Int("BuffCategory");
                if (cat is 1 or 7 or 12 or 13 or 15 or 16 && !r.Bool("Invisible"))
                    mask[row >> 6] |= 1UL << (row & 63);
            }
        }
        // Keep known server-published player buff rows covered even when BuffDefinitions is absent or uses legacy rows.
        foreach (ushort row in FallbackPlayerBuffRows)
            mask[row >> 6] |= 1UL << (row & 63);
        return mask;
    }

    /// <summary>Zero-allocation count of active buffs on <paramref name="player"/> (auras, heralds, aspects, passive buffs,
    /// and active player buffs in <see cref="AreaBuffs"/>; excludes debuffs, charges, and flasks).</summary>
    public static int CountActiveBuffs(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var mask = PlayerBuffRowMask ?? (PlayerBuffRowMask = BuildPlayerBuffRowMask());
        Span<ulong> seenRows = stackalloc ulong[mask.Length];
        seenRows.Clear();
        static bool TrackRow(ushort row, Span<ulong> rows)
        {
            int word = row >> 6;
            if (row == 0 || word >= rows.Length) return true;
            ulong bit = 1UL << (row & 63);
            if ((rows[word] & bit) != 0) return false;
            rows[word] |= bit;
            return true;
        }

        int count = 0;
        foreach (var aura in player.Auras.Values)
            if (aura.AffectsSelf && TrackRow(aura.BuffRow, seenRows)) count++;
        foreach (var aura in player.ReceivedAuras.Values)
            if (aura.AffectsSelf && TrackRow(aura.BuffRow, seenRows)) count++;
        foreach (var row in player.PassiveBuffs.Keys)
            if (TrackRow(row, seenRows)) count++;

        if (Game.HasOnslaught(player) && TrackRow(215, seenRows)) count++;
        if (player.IsPhasing && TrackRow(336, seenRows)) count++;
        if (player.IsElusive && TrackRow(1374, seenRows)) count++;
        if (stats.GetValueOrDefault(Stat.CurrentFortification) > 0)
        {
            int grants = Game.FortificationOf(player).State.ActiveGrantCount(now);
            if (stats.GetValueOrDefault(Stat.YouHaveYourMaximumFortification) != 0) grants++;
            if (TrackRow(Game.FortificationBuffRow, seenRows)) count++;
            count += Math.Max(0, grants - 1);
        }
        if ((stats.GetValueOrDefault(Stat.HasArcaneSurge) != 0 || player.SupportGems.ArcaneSurgeActiveAt(now))
            && TrackRow(895, seenRows)) count++;
        if (stats.GetValueOrDefault(Stat.HasUnholyMight) != 0 && TrackRow(297, seenRows)) count++;
        if (player.AdrenalineBuff != 0 && TrackRow(1090, seenRows)) count++;
        if (player.StolenModsBuff != 0 && TrackRow(269, seenRows)) count++;
        if (player.InspiredLearningBuff != 0 && TrackRow(874, seenRows)) count++;
        if (player.PetrifiedBlood.Active && TrackRow(1819, seenRows)) count++;
        if (player.Lifetap.ActiveAt(now) && TrackRow(1846, seenRows)) count++;
        if (player.RighteousFire is not null && TrackRow(12, seenRows)) count++;
        if (player.Summons.FeedingFrenzyUntil > now && player.PlayerLife > 0 && TrackRow(1372, seenRows)) count++;
        // Each Trauma stack has its own duration. The area publishes one icon for all stacks.
        if (stats.GetValueOrDefault(Stat.CurrentTrauma) is > 0 and var trauma)
        {
            if (TrackRow(1873, seenRows)) count++;
            count += trauma - 1;
        }

        if (player.Area is { Buffs: { } areaBuffs })
        {
            Span<ulong> activeRows = stackalloc ulong[mask.Length];
            activeRows.Clear();
            areaBuffs.CopyActiveRowBits(player.Id, activeRows);
            for (int i = 0; i < mask.Length; i++)
                count += BitOperations.PopCount(activeRows[i] & mask[i] & ~seenRows[i]);
        }

        return count;
    }

    /// <summary>Applies per-active-buff life regeneration and Mantra of Flames added fire damage in <c>Recovery</c>.</summary>
    public static void ApplyActiveBuffStats(Player player, StatMap stats, double now)
    {
        int atkMin = stats.GetValueOrDefault(Stat.MinimumAddedFireAttackDamagePerActiveBuff);
        int atkMax = stats.GetValueOrDefault(Stat.MaximumAddedFireAttackDamagePerActiveBuff);
        int splMin = stats.GetValueOrDefault(Stat.MinimumAddedFireSpellDamagePerActiveBuff);
        int splMax = stats.GetValueOrDefault(Stat.MaximumAddedFireSpellDamagePerActiveBuff);
        int regen = stats.GetValueOrDefault(Stat.LifeRegenerationPerMinutePerActiveBuff);
        bool needed = (atkMin | atkMax | splMin | splMax | regen) != 0;
        Game.ObserveBuffRows(player, needed);
        if (!needed) return;

        int buffs = CountActiveBuffs(player, stats, now);
        if (buffs <= 0) return;
        AddTo(stats, Stat.BaseLifeRegenerationRatePerMinute, (long)regen * buffs);
        AddTo(stats, Stat.AttackMinimumAddedFireDamage, (long)atkMin * buffs);
        AddTo(stats, Stat.AttackMaximumAddedFireDamage, (long)atkMax * buffs);
        AddTo(stats, Stat.SpellMinimumAddedFireDamage, (long)splMin * buffs);
        AddTo(stats, Stat.SpellMaximumAddedFireDamage, (long)splMax * buffs);
    }

    static void AddTo(StatMap stats, uint key, long value)
    {
        if (value != 0) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
    }
}

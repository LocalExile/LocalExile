using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int MonsterSlamActiveSkillRow = 798;

    static bool IsMonsterSlamEffect(int effect) =>
        effect == 5590
        || ClientTables.TableOrNull("GrantedEffects") is { } effects
            && effects.HasColumn("ActiveSkill")
            && effects.Row(effect)?.IntOrNull("ActiveSkill") == MonsterSlamActiveSkillRow;

    const uint FreshMeatDurationPercent = Stat.SupportRecentMinionsEffectDurationIsPctSummonDuration;
    const uint WakenedFuryChance = Stat.SupportRecentMinionsAdditionalCriticalStrikeChanceFromWakenedFury;
    const uint WakenedFuryMultiplier = Stat.SupportRecentMinionsAdditionalCriticalStrikeMultiplierFromWakenedFury;
    static readonly uint ClawCriticalStrikeChancePlusPct = Stat.Of("claw_critical_strike_chance_+%");
    static readonly uint ClawCriticalStrikeMultiplierPlus = Stat.Of("claw_critical_strike_multiplier_+");
    static readonly uint ClawCritChanceAppliesToMinion = Stat.Of("modifiers_to_claw_critical_strike_chance_apply_minion_critical_strike_chance");
    static readonly uint ClawCritMultiplierAppliesToMinion = Stat.Of("modifiers_to_claw_critical_strike_multiplier_apply_minion_critical_strike_multiplier");
    static readonly DamageType[] AvatarOfFireConversionSources = [DamageType.Physical, DamageType.Cold, DamageType.Lightning];

    sealed class MinionStatIndex
    {
        public readonly StatCatalog Table;
        public readonly uint[] RelevantIds;
        public readonly (uint Source, uint Target)[] ModifierMappings;
        public readonly uint[] OwnTargetIds; // 0 => keep key, uint.MaxValue => skip, else mapped target

        public MinionStatIndex(StatCatalog table)
        {
            Table = table;
            var names = table.Names;
            var relevant = new List<uint>();
            var mappings = new List<(uint Source, uint Target)>();
            var ownTargets = new uint[names.Count];
            for (int i = 0; i < names.Count; i++)
            {
                uint key = (uint)(i + 1);
                string name = names[i];
                if (!name.StartsWith("number_of_active_", StringComparison.Ordinal)
                    && (name.Contains("minion", StringComparison.Ordinal)
                        || name.Contains("golem", StringComparison.Ordinal)
                        || name.Contains("zombie", StringComparison.Ordinal)))
                {
                    relevant.Add(key);
                }
                if (name.StartsWith("minion_", StringComparison.Ordinal))
                {
                    uint mapped = MinionSourceStat(name);
                    if (key != Stat.MinionDamagePlusPctPer5Dex)
                        mappings.Add((key, mapped));
                    ownTargets[i] = mapped;
                }
                else if (key != Stat.MinionDamagePlusPctPer5Dex
                    && key is Stat.EnergyShieldPlusPctFinalForMinion or Stat.MinionsHaveNoArmourOrEnergyShield)
                {
                    mappings.Add((key, key));
                }
                if (key is WakenedFuryChance or WakenedFuryMultiplier
                    || name is "is_totem" or "base_skill_is_totemified" or "skill_is_totemified" or "is_ranged_attack_totem")
                {
                    ownTargets[i] = uint.MaxValue;
                }
            }
            RelevantIds = [.. relevant];
            ModifierMappings = [.. mappings];
            OwnTargetIds = ownTargets;
        }
    }

    static volatile MinionStatIndex? CachedMinionStatIndex;

    static MinionStatIndex GetMinionStatIndex()
    {
        var table = Stats;
        var cached = CachedMinionStatIndex;
        if (cached is not null && ReferenceEquals(cached.Table, table)) return cached;
        cached = new MinionStatIndex(table);
        CachedMinionStatIndex = cached;
        return cached;
    }

    static ulong MixStatPair(uint key, int value)
    {
        ulong z = ((ulong)key << 32) | (uint)value;
        z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
        z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
        return z ^ (z >> 31);
    }

    static ulong HashStatMap(IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.Count == 0) return 0;
        ulong xor = 0, sum = 0;
        foreach (var (key, value) in stats)
        {
            ulong z = MixStatPair(key, value);
            xor ^= z;
            sum += z;
        }
        return xor ^ (sum * 0x9e3779b97f4a7c15UL) ^ (ulong)stats.Count;
    }

    static ulong HashMinionPlayerStatsRaw(IReadOnlyDictionary<uint, int> playerStats, MinionStatIndex index)
    {
        var ids = index.RelevantIds;
        ulong xor = 0, sum = 0;
        uint count = 0;
        for (int i = 0; i < ids.Length; i++)
        {
            uint id = ids[i];
            if (playerStats.TryGetValue(id, out int value))
            {
                ulong z = MixStatPair(id, value);
                xor ^= z;
                sum += z;
                count++;
            }
        }
        return xor ^ (sum * 0x9e3779b97f4a7c15UL) ^ count;
    }

    sealed class PlayerMinionStatHashEntry
    {
        public long Version = -1;
        public IReadOnlyDictionary<uint, int>? StatsRef;
        public ulong Hash;
    }
    static readonly RuleTable<Player, PlayerMinionStatHashEntry> PlayerMinionStatHashes = new();

    static ulong HashMinionPlayerStats(Player player, IReadOnlyDictionary<uint, int> playerStats,
        long statVersion, MinionStatIndex index)
    {
        if (statVersion >= 0)
        {
            var entry = PlayerMinionStatHashes.GetOrCreateValue(player);
            if (entry.Version == statVersion && ReferenceEquals(entry.StatsRef, playerStats))
                return entry.Hash;
            ulong hash = HashMinionPlayerStatsRaw(playerStats, index);
            entry.Version = statVersion;
            entry.StatsRef = playerStats;
            entry.Hash = hash;
            return hash;
        }
        return HashMinionPlayerStatsRaw(playerStats, index);
    }

    sealed class GolemRefreshFastCache
    {
        public GameArea? Area;
        public AreaBuffs.RowChanges? OwnerBuffRows;
        public AreaBuffs.RowChanges? MinionBuffRows;
        public long OwnerBuffVersion = -1;
        public long MinionBuffVersion = -1;
        public long Frame = -1;
        public double Now = double.NaN;
        public int InputHash;
        public long StatVersion = -1;
        public IReadOnlyDictionary<uint, int>? PlayerStatsRef;
        public int MonstersVersion = -1;
        public long MotionRevision = -1;
        public int OwnerAurasCount;
        public ulong OwnerAurasHash;
        public int SharedAurasCount;
        public ulong SharedAurasHash;
        public int PeerCount;
        public int StatBuffsRevision = -1;
        public uint Life, MaxLife, Shield, OwnerLife;
        public byte Level;
        public bool Dead, InTown, MinionMoving, ChargesFollowOwner;
        public int Endurance, Frenzy, Power;
        public double BlockedAt, SuppressedAt, LastDevouredCorpseAt, RaisedAdrenalineUntil, UnholyMightUntil;
        public double SummonedAt, FreshMeatUntil, LastShockedEnemyAt;
        public IReadOnlyDictionary<uint, int>? OwnRef, GearRef, UtilityRef, AurasRef, RetainedRef;
        public int OwnCount, GearCount, UtilityCount, EquipCount;
        public object? SkeletonWeaponRef, VarietyRef, ModsRef, EffectsRef, InheritedModsRef, DefinitionRef;
        public (int X, int Y) OwnerCell, MinionCell;
        public (bool Zombie, bool Skeleton, bool Spectre)? LoyalFew;
    }
    static readonly RuleTable<GolemState.Golem, GolemRefreshFastCache> GolemRefreshFastCaches = new();

    static double FreshMeatSeconds(IReadOnlyDictionary<uint, int> own, double summonSeconds)
    {
        int percent = GolemStat(own, FreshMeatDurationPercent);
        if (percent <= 0) return 0;
        double maximum = GolemStat(own, Stat.SupportRecentMinionsMaxEffectDurationMs) / 1000.0;
        return Math.Max(0, Math.Min(maximum, summonSeconds * (percent / 100.0)));
    }

    static bool FreshMeatActive(GolemState.Golem minion, double now) =>
        minion.FreshMeatUntil > 0 && minion.FreshMeatUntil > now && GolemStat(minion.Own, FreshMeatDurationPercent) > 0;

    static int ExemplarAttackCriticals(Player player, GolemState.Golem minion, double now) =>
        GolemStat(minion.Own, Stat.MinionCriticalStrikeChancePlusPctPerAttackCritRecentlyUpTo100) > 0
        || GolemStat(minion.Own, Stat.MinionCriticalStrikeMultiplierPlusPerAttackCritRecentlyUpTo100) > 0
            ? player.RecentEvents.RecentAttackCriticals(now) : 0;

    static double MindlessAggressionDamage(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, 1 + GolemStat(stats, Stat.NecromancerMinionDamagePlusPctFinal) / 100.0);

    // The Loyal Few (Destructive Aspiration keystone): active Zombie/Skeleton/Spectre checks for minion defence/offence.
    static (bool Zombie, bool Skeleton, bool Spectre) LoyalFewPresenceFor(Player player, double now)
    {
        bool zombie = false, skeleton = false, spectre = false;
        foreach (var fighter in player.Summons.Fighters.Values)
        {
            if (!GolemCurrent(player, fighter) || !LivingSummonAt(player, fighter, now)) continue;
            switch (fighter.Definition.Kind)
            {
                case "Zombie": zombie = true; break;
                case "Skeleton" or "VaalSkeleton": skeleton = true; break;
                case "Spectre": spectre = true; break;
            }
            if (zombie && skeleton && spectre) break;
        }
        return (zombie, skeleton, spectre);
    }

    static (bool Zombie, bool Skeleton, bool Spectre) LoyalFewPresence(Player player, IReadOnlyDictionary<uint, int> ownerStats, double now) =>
        GolemStat(ownerStats, Stat.KeystoneAbyssGhastly) == 0 ? default : LoyalFewPresenceFor(player, now);

    static double LoyalFewDamageDealt(Player player, IReadOnlyDictionary<uint, int> ownerStats, double now) =>
        LoyalFewPresence(player, ownerStats, now).Skeleton ? 1.1 : 1;

    static double LoyalFewDamageTaken(Player player, IReadOnlyDictionary<uint, int> ownerStats, double now) =>
        LoyalFewPresence(player, ownerStats, now).Zombie ? .9 : 1;

    public static bool GolemSummonedInPastEightSeconds(GolemState.Golem golem, double at) =>
        golem.Definition.IsGolem && at >= golem.SummonedAt && at - golem.SummonedAt < 8;

    public static int GolemRecentDamageIncrease(GolemState.Golem golem, double at) =>
        GolemSummonedInPastEightSeconds(golem, at)
            ? GolemStat(golem.Player, Stat.GolemDamagePlusPctIfSummonedInPast8Seconds) : 0;

    static bool HasRecentCreationEffects(IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.MinionSummonedRecentlyMovementSpeedPlusPct) != 0
        || GolemStat(stats, Stat.MinionSummonedRecentlyAttackAndCastSpeedPlusPct) != 0
        || GolemStat(stats, Stat.MinionSummonedRecentlyCriticalStrikeChancePlusPct) != 0
        || GolemStat(stats, Stat.MinionSummonedRecentlyCannotBeDamaged) != 0;

    static bool MinionCreatedRecently(GolemState.Golem golem, double now) =>
        !golem.RestoredInArea && now >= golem.SummonedAt && now < golem.SummonedAt + RecentEvents.WindowSeconds;

    static bool MatchingGolemImpale(Player player, GolemState.Golem golem, IReadOnlyDictionary<uint, int> stats)
    {
        if (!golem.Definition.IsGolem) return false;
        var (key, other) = golem.Definition.Kind switch
        {
            "Chaos" => (Stat.ChaosGolemImpaleOnHitIfSameNumberOfSummonedStoneGolems, "Stone"),
            "Stone" => (Stat.StoneGolemImpaleOnHitIfSameNumberOfSummonedCarrionGolems, "Carrion"),
            "Carrion" => (Stat.CarrionGolemImpaleOnHitIfSameNumberOfSummonedChaosGolems, "Chaos"),
            _ => (0u, ""),
        };
        if (key == 0 || GolemStat(stats, key) == 0) return false;
        int ownCount = 0, otherCount = 0;
        foreach (var active in player.Golems.All.Values)
        {
            if (active.Monster.Dead || active.Monster.Life == 0) continue;
            if (active.Definition.Kind == golem.Definition.Kind) ownCount++;
            if (active.Definition.Kind == other) otherCount++;
        }
        return ownCount > 0 && ownCount == otherCount;
    }

    static bool MinionRecentlySummonedImmune(GolemState.Golem g, double now) =>
        MinionCreatedRecently(g, now) && GolemStat(g.Player, Stat.MinionSummonedRecentlyCannotBeDamaged) != 0;

    static bool MinionShockedRecently(GolemState.Golem golem, double now) =>
        now >= golem.LastShockedEnemyAt && now - golem.LastShockedEnemyAt < RecentEvents.WindowSeconds;

    static bool OwnerUsedMinionSkillRecently(Player player, IReadOnlyDictionary<uint, int> stats, double now) =>
        GolemStat(stats, Stat.MinionDamagePlusPctIfHaveUsedAMinionSkillRecently) != 0
        && player.RecentEvents.Happened(StatConditions.UsedMinionSkill, now);

    static int PlaguebringerArea(Player player, IReadOnlyDictionary<uint, int> stats, double now) =>
        GolemStat(stats, Stat.AreaOfEffectPlusPctForYouAndMinionsIfConsumedCorpseRecently) is int area and not 0
        && player.RecentEvents.Happened(StatConditions.ConsumedCorpse, now) ? area : 0;

    static int MinionHeraldCount(Player player, IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.MinionDamagePlusPctWhileAffectedByAHerald) == 0
        && GolemStat(stats, Stat.MinionMovementVelocityPlusPctForEachHeraldAffectingYou) == 0 ? 0
        : player.Auras.Values.Count(a => a.AffectsSelf && a.EffectId.StartsWith("HeraldOf", StringComparison.Ordinal));

    public readonly record struct GolemOwnerResistances(int Fire, int Cold, int Lightning, int Chaos);

    static GolemOwnerResistances GolemOwnerResistancesFor(Player player)
    {
        int Capped(DamageType type) => DamageModel.Capped(Resistance(player, type), MaxResistance(player, type));
        return new(Capped(DamageType.Fire), Capped(DamageType.Cold), Capped(DamageType.Lightning), Capped(DamageType.Chaos));
    }

    // Owner and skill sources feed the same actor stats. Some consumers read a base stat or a different name.
    static uint MinionSourceStat(string name) => name[7..] switch
    {
        "elemental_resistance_%" => Stat.BaseResistAllElementsPct,
        "maximum_all_elemental_resistances_%" => Stat.AdditionalMaximumAllElementalResistancesPct,
        "fire_damage_resistance_%" => Stat.BaseFireDamageResistancePct,
        "cold_damage_resistance_%" => Stat.BaseColdDamageResistancePct,
        "lightning_damage_resistance_%" => Stat.BaseLightningDamageResistancePct,
        "chaos_resistance_%" => Stat.BaseChaosDamageResistancePct,
        "energy_shield_leech_from_elemental_damage_permyriad" => Stat.BaseEnergyShieldLeechFromElementalDamagePermyriad,
        "spell_suppression_chance_%" => Stat.BaseSpellSuppressionChancePct,
        "additional_physical_damage_reduction_%" => Stat.BaseAdditionalPhysicalDamageReductionPct,
        "chance_to_impale_on_attack_hit_%" => Stat.AttacksImpaleOnHitPctChance,
        "chance_to_gain_power_charge_on_hit_%" => Stat.AddPowerChargeOnHitPct,
        "maim_on_hit_%" => Stat.MinionMaimOnHitPct,
        "skill_area_of_effect_+%" or "area_of_effect_+%" => Stat.BaseSkillAreaOfEffectPlusPct,
        "actor_scale_+%" => Stat.BaseActorScalePlusPct,
        "chance_to_ignite_%" => Stat.BaseChanceToIgnitePct,
        "aggravate_bleeding_on_attack_hit_chance_%" => Stat.BaseAggravateBleedingOnAttackHitChancePct,
        "life_leech_from_elemental_damage_permyriad" => Stat.BaseLifeLeechFromElementalDamagePermyriad,
        "stun_threshold_reduction_+%" => Stat.BaseStunThresholdReductionPlusPct,
        "ailment_damage_+%" => Stat.BaseAilmentDamagePlusPct,
        "burning_damage_+%" => Stat.BurnDamagePlusPct,
        "damage_over_time_multiplier_+" => Stat.DotMultiplierPlus,
        "elemental_bow_damage_+%" => Stat.BowElementalDamagePlusPct,
        var plain => Stat.Of(plain),
    };

    // Include the same family inputs in the live refresh key and in the initial summon.
    readonly record struct SummonBonuses(int Damage = 0, int Resistance = 0, int Speed = 0, int Life = 0,
        int Area = 0, int PhysicalDot = 0, int Projectiles = 0);

    static SummonBonuses SummonFamilyStats(string kind, IReadOnlyDictionary<uint, int> owner)
    {
        int Get(uint key) => GolemStat(owner, key);
        return kind switch
        {
            "Spectre" => new(Get(Stat.SpectreDamagePlusPct), Get(Stat.SpectreElementalResistancesPct),
                Get(Stat.SpectreAttackAndCastSpeedPlusPct), Get(Stat.SpectreMaximumLifePlus)),
            "AnimatedGuardian" => new(Get(Stat.AnimateGuardianDamagePlusPct), Get(Stat.AnimateGuardianElementalResistancesPct)),
            "AnimatedWeapon" or "VaalAnimatedWeapon" => new(Get(Stat.AnimateWeaponDamagePlusPct)),
            "Skeleton" or "VaalSkeleton" => new(Get(Stat.SkeletonsDamagePlusPct)),
            "Reaper" => new(Get(Stat.SummonedReaperDamagePlusPct), PhysicalDot: Get(Stat.SummonedReaperPhysicalDotMultiplierPlus)),
            "Absolution" or "VaalAbsolution" => new(Area: Get(Stat.AbsolutionMinionAreaOfEffectPlusPct)),
            "HolyRelic" => new(Get(Stat.HolyRelicDamagePlusPct), Area: Get(Stat.HolyRelicAreaOfEffectPlusPct)),
            "Agony" => new(Projectiles: Get(Stat.HeraldScorpionNumberOfAdditionalProjectiles)),
            _ when kind == "VaalDomination" || kind.StartsWith("Dominating", StringComparison.Ordinal)
                => new(Get(Stat.DominatingBlowMinionDamagePlusPct)),
            _ => default,
        };
    }

    static bool HasAttributeEquipment(GolemState.Golem golem) =>
        golem.Definition.Kind is "AnimatedGuardian" or "AnimatedWeapon" or "VaalAnimatedWeapon" or "Clone"
        || golem.SkeletonWeapon is not null;

    static bool GuardianFortified(Player player, GolemState.Golem golem, double now) =>
        MinionFortification.TryGetValue(golem, out var session) && session.Read(now).Current > 0
        || golem.Monster is { Walk: { } walk }
            && MinionFortificationStacksLocked(player, golem, walk.Position(now), now) > 0;

    static int MinionChargeMaximum(GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> values, ChargeType type) =>
        golem.ChargesFollowOwner || GolemStat(playerStats, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
            ? ChargeMaxima.Of(type, key => GolemStat(playerStats, key))
            : ChargeMaxima.Of(type, key => GolemStat(values, key));

    static int MinionHeldCharges(GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> values, ChargeType type) =>
        MinionChargeCount(golem, values, type, MinionChargeMaximum(golem, playerStats, values, type));

    static bool MinionHasChargeMinimum(IReadOnlyDictionary<uint, int> values) =>
        GolemStat(values, Stat.MinimumFrenzyPowerEnduranceCharges) != 0
        || GolemStat(values, Stat.BaseMinimumEnduranceCharges) != 0
        || GolemStat(values, Stat.BaseMinimumFrenzyCharges) != 0
        || GolemStat(values, Stat.BaseMinimumPowerCharges) != 0;

    static int MinionChargeCount(GolemState.Golem golem, IReadOnlyDictionary<uint, int> values, ChargeType type, int maximum)
    {
        int held = golem.CombatCharges?.Held(type) ?? 0;
        // The owner-following snapshot already contains the owner's minimum. Local minimums
        // contribute to effects but are never stored as expiring or spendable charges.
        if (golem.ChargesFollowOwner || !MinionHasChargeMinimum(values)) return Math.Min(maximum, held);
        int minimum = Charges.LimitsOf(type, key => GolemStat(values, key), held, maximum).Minimum;
        return Math.Clamp(held, minimum, maximum);
    }

    static int MinionEffectiveCharges(GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> values, ChargeType type)
    {
        int maximum = MinionChargeMaximum(golem, playerStats, values, type);
        return ChargeScaling.CountsAsMaximum(type, key => GolemStat(values, key))
            ? maximum
            : MinionChargeCount(golem, values, type, maximum);
    }

    // The signature before spawnLevel was added, kept so mods compiled against it (spectremanager) still bind.
    public static MonsterModSet GolemModifiers(Player player, GolemState.Golem golem,
        IReadOnlyDictionary<uint, int> playerStats, double at,
        GolemOwnerResistances? ownerResistances) =>
        GolemModifiers(player, golem, playerStats, at, ownerResistances, spawnLevel: 0);

    public static MonsterModSet GolemModifiers(Player player, GolemState.Golem golem,
        IReadOnlyDictionary<uint, int> playerStats, double at = double.NegativeInfinity,
        GolemOwnerResistances? ownerResistances = null, int spawnLevel = 0)
    {
        var values = new Dictionary<uint, int>(golem.InheritedMods.Effects.Stats);
        var statIndex = GetMinionStatIndex();
        var modifierMappings = statIndex.ModifierMappings;
        for (int i = 0; i < modifierMappings.Length; i++)
        {
            var (source, target) = modifierMappings[i];
            if (playerStats.TryGetValue(source, out int value))
                values[target] = ActorScale.Saturate((long)values.GetValueOrDefault(target) + value);
        }
        var ownTargetIds = statIndex.OwnTargetIds;
        foreach (var (key, value) in golem.Own)
        {
            uint id;
            if (key >= 1 && key <= (uint)ownTargetIds.Length)
            {
                uint mapped = ownTargetIds[(int)key - 1];
                if (mapped == uint.MaxValue) continue;
                id = mapped == 0 ? key : mapped;
            }
            else
            {
                if (key is WakenedFuryChance or WakenedFuryMultiplier) continue;
                string name = Stats.Name(key) ?? "";
                // Spell Totem changes the summoning skill, not the actor that skill summons.
                if (name is "is_totem" or "base_skill_is_totemified" or "skill_is_totemified" or "is_ranged_attack_totem") continue;
                id = name.StartsWith("minion_", StringComparison.Ordinal) ? MinionSourceStat(name) : key;
            }
            values[id] = ActorScale.Saturate((long)values.GetValueOrDefault(id) + value);
        }
        double now = double.IsNegativeInfinity(at) ? AreaTime(player) : at;
        if (OwnerUsedMinionSkillRecently(player, playerStats, now))
            values[Stat.DamagePlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.DamagePlusPct)
                + GolemStat(playerStats, Stat.MinionDamagePlusPctIfHaveUsedAMinionSkillRecently));
        var (aliveDamage, aliveTaken) = MinionAliveBonus(golem, playerStats, now);
        if (aliveDamage != 0)
            values[Stat.DamagePlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.DamagePlusPct) + aliveDamage);
        if (aliveTaken != 0)
            values[Stat.BaseDamageTakenPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseDamageTakenPlusPct) + aliveTaken);
        if (MinionCreatedRecently(golem, now) && HasRecentCreationEffects(playerStats))
        {
            values[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
                + GolemStat(playerStats, Stat.MinionSummonedRecentlyMovementSpeedPlusPct));
            values[Stat.AttackAndCastSpeedPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct)
                + GolemStat(playerStats, Stat.MinionSummonedRecentlyAttackAndCastSpeedPlusPct));
            values[Stat.CriticalStrikeChancePlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct)
                + GolemStat(playerStats, Stat.MinionSummonedRecentlyCriticalStrikeChancePlusPct));
            if (GolemStat(playerStats, Stat.MinionSummonedRecentlyCannotBeDamaged) != 0)
                values[Stat.BaseCannotBeDamaged] = 1;
        }
        var link = MinionLinkOffenceAt(player, golem, playerStats, now);
        void AddStat(uint stat, int value)
        {
            if (value != 0) values[stat] = ActorScale.Saturate((long)values.GetValueOrDefault(stat) + value);
        }
        if (MatchingGolemImpale(player, golem, playerStats))
            AddStat(Stat.AttacksImpaleOnHitPctChance, 100);
        if (GolemStat(playerStats, Stat.ReclaimedMalevolenceNotableAbyssGhastly) != 0)
            AddStat(Stat.ImpaleOnHitPctChance, 100);
        if (LoyalFewPresence(player, playerStats, now).Spectre)
            AddStat(Stat.NonChaosDamageToAddAsChaosDamagePct, 10);
        if (golem.Definition.Kind is "Skeleton" or "VaalSkeleton" or "HolyRelic")
        {
            AddStat(Stat.NonDamagingAilmentEffectPlusPct, GolemStat(playerStats, Stat.SkeletonsAndHolyRelicsPlusPctEffectOfNonDamagingAilments));
            AddStat(Stat.BaseConvertPctPhysicalDamageToRandomElement, GolemStat(playerStats, Stat.SkeletonsAndHolyRelicsConvertPctPhysicalDamageToARandomElement));
        }
        var deathWish = DeathWishMinionSpeeds(player, golem.Id);
        AddStat(Stat.AttackSpeedPlusPct, deathWish.Attack);
        AddStat(Stat.CastSpeedPlusPct, deathWish.Cast);
        AddStat(Stat.BaseMovementVelocityPlusPct, deathWish.Move);
        if (GolemStat(golem.Own, ClawCritChanceAppliesToMinion) != 0)
            AddStat(Stat.CriticalStrikeChancePlusPct, GolemStat(playerStats, ClawCriticalStrikeChancePlusPct));
        if (GolemStat(golem.Own, ClawCritMultiplierAppliesToMinion) != 0)
            AddStat(Stat.BaseCriticalStrikeMultiplierPlus, GolemStat(playerStats, ClawCriticalStrikeMultiplierPlus));
        AddStat(Stat.BaseSkillAreaOfEffectPlusPct, PlaguebringerArea(player, playerStats, now));
        int helmetPhysical = MinionPhysicalFromHelmet(player, playerStats);
        AddStat(Stat.GlobalMinimumAddedPhysicalDamage, helmetPhysical);
        AddStat(Stat.GlobalMaximumAddedPhysicalDamage, helmetPhysical);
        AddStat(Stat.GlobalMinimumAddedFireDamage, link.FireMin);
        AddStat(Stat.GlobalMaximumAddedFireDamage, link.FireMax);
        AddStat(Stat.BaseChanceToIgnitePct, link.Ignite);
        AddStat(Stat.BaseCriticalStrikeMultiplierPlus, link.CritMultiplier);
        AddStat(Stat.AccuracyRatingPlusPct, link.Accuracy);
        if (MinionHeraldCount(player, playerStats) is > 0 and int heralds)
        {
            AddStat(Stat.DamagePlusPct, GolemStat(playerStats, Stat.MinionDamagePlusPctWhileAffectedByAHerald));
            AddStat(Stat.BaseMovementVelocityPlusPct, ActorScale.Saturate((long)heralds
                * GolemStat(playerStats, Stat.MinionMovementVelocityPlusPctForEachHeraldAffectingYou)));
        }
        if (MinionSoulEaterStacksLocked(golem, now) is > 0 and int souls)
        {
            int inherited = InheritedSoulEaterStacks(golem, now);
            int other = souls - inherited;
            var inheritance = golem.InheritedMods.Effects;
            AddStat(Stat.AttackSpeedPlusPct, 5 * other + inherited * inheritance[Stat.GrantAttackSpeedPlusPctToAuraOwnerOnDeath]);
            AddStat(Stat.CastSpeedPlusPct, 5 * other + inherited * inheritance[Stat.GrantCastSpeedPlusPctToAuraOwnerOnDeath]);
            AddStat(Stat.CappedActorScalePlusPct, Math.Min(other + inherited * inheritance[Stat.GrantActorScalePlusPctToAuraOwnerOnDeath], 50));
        }
        if (link.MainHandCrit is int linkedCrit)
        {
            values[Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance] = 1;
            values[Stat.OverrideMainHandCriticalStrikeChancePctFromCriticalLink] = linkedCrit;
        }
        bool freshMeat = FreshMeatActive(golem, now);
        if (freshMeat || now < golem.RaisedAdrenalineUntil)
            foreach (var (key, value) in WardBreakEffects.AdrenalineStats)
                values[key] = ActorScale.Saturate((long)values.GetValueOrDefault(key) + value);
        if (freshMeat)
        {
            values[WakenedFuryChance] = GolemStat(golem.Own, WakenedFuryChance);
            values[Stat.BaseCriticalStrikeMultiplierPlus] = ActorScale.Saturate(
                (long)values.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus) + GolemStat(golem.Own, WakenedFuryMultiplier));
        }
        if (ExemplarAttackCriticals(player, golem, now) is int criticals and > 0)
        {
            // Exemplar's native chance cap is 200% despite the legacy stat ID.
            AddStat(Stat.CriticalStrikeChancePlusPct, (int)Math.Min(200,
                (long)criticals * GolemStat(golem.Own, Stat.MinionCriticalStrikeChancePlusPctPerAttackCritRecentlyUpTo100)));
            AddStat(Stat.BaseCriticalStrikeMultiplierPlus, (int)Math.Min(100,
                (long)criticals * GolemStat(golem.Own, Stat.MinionCriticalStrikeMultiplierPlusPerAttackCritRecentlyUpTo100)));
        }
        foreach (var (name, value) in golem.Auras.Concat(golem.Utility)) values[name] = values.GetValueOrDefault(name) + value;
        if (MinionStatBuffSets.TryGetValue(golem, out var statBuffs))
            foreach (var (key, value) in statBuffs.Combined)
                values[key] = ActorScale.Saturate((long)values.GetValueOrDefault(key) + value);
        foreach (var (name, value) in golem.Gear) values[name] = values.GetValueOrDefault(name) + value;
        if (GearConditions(golem) is { Effects.Length: > 0 } conditions)
        {
            var shieldConditions = GearConditions(NecromanticShieldStats(player, playerStats));
            var state = conditions.Read(player, golem, now, shieldConditions);
            foreach (var effect in conditions.Effects)
            {
                bool present = (state & effect.When) != 0;
                if (present != effect.Absent) AddStat(effect.Target, GolemStat(golem.Gear, effect.Source));
            }
        }
        if (values.GetValueOrDefault(Stat.LifeAndEnergyShieldRecoveryRatePlusPct) is int recovery and not 0)
        {
            AddStat(Stat.LifeRecoveryRatePlusPct, recovery);
            AddStat(Stat.EnergyShieldRecoveryRatePlusPct, recovery);
        }
        MonsterModEffects.FoldArmourAndEvasion(values); // a quiver's "+X to Armour and Evasion Rating" on a clone
        if ((golem.Definition.Kind is "AnimatedGuardian" or "AnimatedWeapon" or "VaalAnimatedWeapon" || golem.SkeletonWeapon is not null)
            && !golem.Equipment.ContainsKey(PlayerInventories.Offhand1)
            && !((golem.SkeletonWeapon ?? golem.Equipment.GetValueOrDefault(PlayerInventories.Weapon1)) is { } guardianWeapon
                && GuardianWeaponUsesBothHands(guardianWeapon, ItemsFor(player))))
        {
            AddStat(Stat.ColdDamagePlusPct, GolemStat(golem.Gear, Stat.ColdDamagePlusPctWhileOffHandIsEmpty));
            AddStat(Stat.BaseSpellSuppressionChancePct, GolemStat(golem.Gear, Stat.SpellSuppressionChancePctWhileOffHandEmpty));
        }
        if (golem.Gear.Count > 0 && golem.Monster is { } wearer && MonsterOnLowLife(wearer))
        {
            AddStat(Stat.AccuracyRatingPlusPct, GolemStat(golem.Gear, Stat.AccuracyRatingPlusPctWhenOnLowLife));
            AddStat(Stat.BaseResistAllElementsPct, GolemStat(golem.Gear, Stat.ElementalResistancePctWhenOnLowLife));
            AddStat(Stat.BaseCannotBeStunned, GolemStat(golem.Gear, Stat.CannotBeStunnedWhenOnLowLife));
            AddStat(Stat.BaseEnergyShieldRegenerationRatePerMinutePct, GolemStat(golem.Gear, Stat.EnergyShieldRegenerationRatePerMinutePctWhileOnLowLife));
            AddStat(Stat.CastSpeedPlusPct, GolemStat(golem.Gear, Stat.CastSpeedPlusPctWhenOnLowLife));
            AddStat(Stat.DamagePlusPct, GolemStat(golem.Gear, Stat.DamagePlusPctWhenOnLowLife));
            AddStat(Stat.AttackSpeedPlusPct, GolemStat(golem.Gear, Stat.AttackSpeedPlusPctWhenOnLowLife));
        }
        if (golem.Gear.Count > 0 && golem.Monster is { } full && MonsterOnFullLife(full))
        {
            AddStat(Stat.AttackSpeedPlusPct, GolemStat(golem.Gear, Stat.AttackSpeedPlusPctWhenOnFullLife));
            AddStat(Stat.CastSpeedPlusPct, GolemStat(golem.Gear, Stat.CastSpeedPlusPctWhenOnFullLife));
        }
        if (MinionShockedRecently(golem, now))
            AddStat(Stat.DamagePlusPct, GolemStat(golem.Gear, Stat.DamagePlusPctIfYouHaveShockedRecently));
        if (golem.Monster is { } fighter && MonsterOnFullLife(fighter))
        {
            AddStat(Stat.BaseEvasionRating, GolemStat(golem.Gear, Stat.EvasionRatingPlusWhenOnFullLife));
            AddStat(Stat.BaseMovementVelocityPlusPct, GolemStat(golem.Gear, Stat.MovementVelocityPlusPctWhenOnFullLife));
        }
        if (HearsWhispers(golem, now))
        {
            AddStat(Stat.IsCrazy, 1);
            AddStat(Stat.AttackSpeedPlusPct, WhispersAttackSpeed);
            AddStat(Stat.DamagePlusPct, WhispersDamage);
        }
        if (golem.LinkedModifiers is { } stolen)
            foreach (var (name, value) in stolen.Stats())
                AddStat(name, value);
        // The shield's attributes belong to the recipient before percentage increases and gear thresholds.
        AddNecromanticShieldStats(player, golem, playerStats, values, now);
        int addedStrength = SharedMinionStrength(playerStats);
        var attributes = AttributeModifiers.From(key => values.GetValueOrDefault(key));
        int baseStrength = Math.Max(0, values.GetValueOrDefault(Stat.Strength));
        var (finalStrength, finalDexterity, finalIntelligence) = attributes.Apply(
            baseStrength + addedStrength,
            Math.Max(0, values.GetValueOrDefault(Stat.Dexterity)),
            Math.Max(0, values.GetValueOrDefault(Stat.Intelligence)));
        if (finalStrength > finalIntelligence && HasAttributeEquipment(golem)
            && GolemStat(golem.Gear, Stat.DexterityPlusPctIfStrengthHigherThanIntelligence) is int extraDex and not 0)
        {
            attributes = attributes with { DexterityPct = ActorScale.Saturate((long)attributes.DexterityPct + extraDex) };
            finalDexterity = attributes.Apply(dexterity: Math.Max(0, values.GetValueOrDefault(Stat.Dexterity))).Dexterity;
        }
        if (finalStrength != values.GetValueOrDefault(Stat.Strength)) values[Stat.Strength] = finalStrength;
        if (finalDexterity != values.GetValueOrDefault(Stat.Dexterity)) values[Stat.Dexterity] = finalDexterity;
        if (finalIntelligence != values.GetValueOrDefault(Stat.Intelligence)) values[Stat.Intelligence] = finalIntelligence;
        if (HasAttributeEquipment(golem) && golem.Gear.Count > 0)
        {
            using var leagueScope = new GameEvents.ItemLeagueScope(player);
            bool fortified = GolemStat(golem.Gear, Stat.MeleePhysicalDamagePlusPctPer10StrengthWhileFortified) != 0
                && GuardianFortified(player, golem, now);
            AttributeOffenceSources.ApplyFrom(values, golem.Gear, finalStrength, finalDexterity, finalIntelligence,
                GameData.CurrentLeague(), fortified);
            AttributeOffenceSources.ApplyCompanionThresholds(values, golem.Gear, finalStrength, finalDexterity, finalIntelligence);
            ApplyEldritchAttributeBonuses(values, golem.Gear, finalStrength, finalDexterity);
            // GolemPools (ES per 5 Str) and GolemDamage (Block per 50 Str) evaluate those two rules from final Strength.
            AttributeDefenceSources.ApplyFrom(values, golem.Gear, finalStrength, includeEnergyShieldAndBlock: false);
            // There is no body yet while building the first set of abilities.
            int wearerLevel = golem.Monster?.Level ?? spawnLevel;
            void PerLevel(uint source, uint destination)
            {
                int coefficient = GolemStat(golem.Gear, source);
                if (coefficient != 0) AddStat(destination, ActorScale.Saturate((long)wearerLevel * coefficient));
            }
            PerLevel(Stat.ChaosDamagePlusPctPerLevel, Stat.ChaosDamagePlusPct);
            PerLevel(Stat.CriticalStrikeChancePlusPctPerLevel, Stat.CriticalStrikeChancePlusPct);
            PerLevel(Stat.EnergyShieldPerLevel, Stat.BaseMaximumEnergyShield);
            PerLevel(Stat.LifeRegenerationRatePerMinutePerLevel, Stat.BaseLifeRegenerationRatePerMinute);
            PerLevel(Stat.AttackDamagePlusPctPerLevel, Stat.AttackDamagePlusPct);
            PerLevel(Stat.SpellDamagePlusPctPerLevel, Stat.SpellDamagePlusPct);
            PerLevel(Stat.ElementalDamagePlusPctPerLevel, Stat.ElementalDamagePlusPct);
            PerLevel(Stat.BasePhysicalDamagePctToConvertToChaosPerLevel, Stat.BasePhysicalDamagePctToConvertToChaos);
            PerLevel(Stat.AccuracyRatingPerLevel, Stat.AccuracyRating);
            if (golem.Gear.Keys.Any(LifeManaPoolSources.IsLifeInput))
                AddStat(Stat.BaseMaximumLife, ActorScale.Saturate(LifeManaPoolSources.AdditionalLife(
                    wearerLevel, finalDexterity, finalIntelligence, new(
                        LifePerLevel: GolemStat(golem.Gear, Stat.LifePerLevel),
                        LifePerTenDexterity: GolemStat(golem.Gear, Stat.MaximumLifePer10Dexterity),
                        LifePerTenIntelligence: GolemStat(golem.Gear, Stat.MaximumLifePer10Intelligence),
                        LifePerFourDexterity: GolemStat(golem.Gear, Stat.XLifePer4Dexterity),
                        LifePerTwoIntelligence: GolemStat(golem.Gear, Stat.XToMaximumLifePer2Intelligence)))));
            AddStat(Stat.MaximumEnergyShieldPlusPct, ActorScale.Saturate(
                (long)GolemStat(golem.Gear, AttributeDefenceSources.EnergyShieldPerTenStrength) * (finalStrength / 10)));
            AddStat(Stat.EvasionRatingPlusPct, ActorScale.Saturate(
                ((long)GolemStat(golem.Gear, AttributeDefenceSources.EvasionPerTenIntelligence)
                    + GolemStat(golem.Gear, AttributeDefenceSources.MasteryEvasionPerTenIntelligence)) * (finalIntelligence / 10)));
        }
        if (finalStrength > baseStrength && values.GetValueOrDefault(Stat.GainNoInherentBonusFromStrength) == 0)
        {
            if (values.GetValueOrDefault(Stat.GainNoMaximumLifeFromStrength) == 0)
                AddStat(Stat.BaseMaximumLife, finalStrength / 2 - baseStrength / 2);
            bool ironFortress = values.GetValueOrDefault(Stat.StrengthDamageBonusGrantsMeleePhysicalDamagePlus3PctPer10StrengthInstead) != 0;
            AddStat(Stat.MeleePhysicalDamagePlusPct, ironFortress
                ? finalStrength / 10 * 3 - baseStrength / 10 * 3
                : finalStrength / 5 - baseStrength / 5);
        }
        if (golem.Weapon is not null && golem.Equipment.GetValueOrDefault((byte)2) is { } mainHand
            && PlainItemSum(mainHand, ItemsFor(player).Mods).GetValueOrDefault(Stat.DamagePlus1PctPerXStrengthWhenInMainHand) is > 0 and var divisor)
            AddStat(Stat.DamagePlusPct, Math.Max(0, values.GetValueOrDefault(Stat.Strength)) / divisor);
        var guardianDefences = SharedGuardianDefences(player, golem, playerStats);
        AddStat(Stat.BasePhysicalDamageReductionRating, guardianDefences.Armour);
        AddStat(Stat.BaseEvasionRating, guardianDefences.Evasion);
        AddStat(Stat.BaseMaximumEnergyShield, guardianDefences.EnergyShield);
        if (golem.Definition.Kind is "Skeleton" or "VaalSkeleton")
        {
            const uint conversion = Stat.PhysicalDamagePctToConvertToChaos;
            values[conversion] = ActorScale.Saturate((long)values.GetValueOrDefault(conversion)
                + GolemStat(playerStats, Stat.SummonedSkeletonPctPhysicalToChaos));
            values[Stat.WitheredOnHitFor2SecondsPctChance] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.WitheredOnHitFor2SecondsPctChance)
                + GolemStat(playerStats, Stat.SummonedSkeletonPctChanceToWitherFor2Seconds));
        }
        AddMapMinionActionStats(MapModsOf(player), values);
        if (LivingZombieCorpse(golem, playerStats)) values[Stat.IsUsableAsCorpseWhenAlive] = 1;
        var surge = AllyArcaneSurgeAt(player, golem.Monster, golem.Id, now);
        if (now < surge.Until)
        {
            values[Stat.CastSpeedPlusPct] = values.GetValueOrDefault(Stat.CastSpeedPlusPct) + surge.CastSpeed;
            values[Stat.ManaRegenerationRatePlusPct] = values.GetValueOrDefault(Stat.ManaRegenerationRatePlusPct) + surge.ManaRegen;
            values[Stat.HasArcaneSurge] = 1;
        }
        var flaskSources = MinionUtilityFlaskSources(player, golem, now);
        IEnumerable<UtilityFlasks.Source> utility = flaskSources;
        bool hasOnslaught = MinionHasOnslaught(player, golem, playerStats, now, values);
        if (ItemsFor(player).Onslaught is { } onslaught && (flaskSources.Count > 0 || hasOnslaught))
        {
            if (hasOnslaught)
            {
                double effect = Math.Max(0, 1 + values.GetValueOrDefault(Stat.OnslaughtEffectPlusPct) / 100d);
                utility = utility.Concat(UtilityFlasks.OnslaughtSources(onslaught, effect));
                values[Stat.CurrentlyHasOnslaught] = 1;
            }
            else if (flaskSources.Any(source => source.Effect == $"buff {onslaught.BuffRow}"))
                values[Stat.CurrentlyHasOnslaught] = 1;
        }
        if (flaskSources.Count > 0 || hasOnslaught)
            foreach (var (stat, value) in UtilityFlasks.Strongest(utility))
                AddStat(stat, value);
        if (values.GetValueOrDefault(Stat.CurrentlyHasOnslaught) != 0)
        {
            int During(uint stat) => values.GetValueOrDefault(stat);
            int combined = During(Stat.AvoidFreezeChillIgnitePctWhileHaveOnslaught);
            void Avoid(uint target, uint baseChance, uint chance, int extra = 0) =>
                AddStat(target, ActorScale.Saturate((long)During(baseChance) + During(chance) + extra));
            Avoid(Stat.BaseAvoidChillPct, Stat.BaseAvoidChillPctWhileHaveOnslaught, Stat.AvoidChillPctWhileHaveOnslaught, combined);
            Avoid(Stat.BaseAvoidFreezePct, Stat.BaseAvoidFreezePctWhileHaveOnslaught, Stat.AvoidFreezePctWhileHaveOnslaught, combined);
            Avoid(Stat.BaseAvoidIgnitePct, Stat.BaseAvoidIgnitePctWhileHaveOnslaught, Stat.AvoidIgnitePctWhileHaveOnslaught, combined);
            Avoid(Stat.BaseAvoidShockPct, Stat.BaseAvoidShockPctWhileHaveOnslaught, Stat.AvoidShockPctWhileHaveOnslaught);
            int speed = During(Stat.AttackCastAndMovementSpeedPlusPctDuringOnslaught);
            AddStat(Stat.BaseMovementVelocityPlusPct, speed);
            AddStat(Stat.AttackAndCastSpeedPlusPct, ActorScale.Saturate((long)speed + During(Stat.AttackAndCastSpeedPlusPctDuringOnslaught)));
            AddStat(Stat.AccuracyRatingPlusPct, During(Stat.AccuracyRatingPlusPctDuringOnslaught));
            AddStat(Stat.CombinedArmourAndEvasionRatingPlusPct, During(Stat.ArmourAndEvasionPlusPctDuringOnslaught));
            AddStat(Stat.PhysicalDamageReductionRatingPlusPct, During(Stat.ArmourPlusPctDuringOnslaught));
            AddStat(Stat.AttackDamagePlusPct, During(Stat.AttackDamagePlusPctWhileOnslaughtActive));
        }
        bool MinionCountsAsMax(ChargeType type) => ChargeScaling.CountsAsMaximum(type, key => GolemStat(values, key));
        bool anyCountedMax = MinionCountsAsMax(ChargeType.Endurance)
            || MinionCountsAsMax(ChargeType.Frenzy)
            || MinionCountsAsMax(ChargeType.Power);
        if (golem.CombatCharges is not null || anyCountedMax || MinionHasChargeMinimum(values))
        {
            if (values.ContainsKey(Stat.DamageVsEnemiesOnFullLifePerPowerChargePlusPct)
                || values.ContainsKey(Stat.DamageVsEnemiesOnLowLifePerPowerChargePlusPct))
                values[Stat.CurrentPowerCharges] = MinionEffectiveCharges(golem, playerStats, values, ChargeType.Power);
            int frenzy = MinionEffectiveCharges(golem, playerStats, values, ChargeType.Frenzy);
            values[Stat.AttackSpeedPlusPct] = values.GetValueOrDefault(Stat.AttackSpeedPlusPct) + 4 * frenzy;
            values[Stat.CastSpeedPlusPct] = values.GetValueOrDefault(Stat.CastSpeedPlusPct) + 4 * frenzy;
            values[Stat.CriticalStrikeChancePlusPct] = values.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct)
                + MinionPowerChargeCritIncrease * MinionEffectiveCharges(golem, playerStats, values, ChargeType.Power);
            int endurance = MinionEffectiveCharges(golem, playerStats, values, ChargeType.Endurance);
            values[Stat.BaseAdditionalPhysicalDamageReductionPct] = values.GetValueOrDefault(Stat.BaseAdditionalPhysicalDamageReductionPct)
                + 4 * endurance;
            values[Stat.AdditionalElementalDamageReductionPct] = values.GetValueOrDefault(Stat.AdditionalElementalDamageReductionPct)
                + 4 * endurance;
        }
        // Weapons and clones already combine per-charge rolls with skill coefficients before applying caps.
        bool chargeGear = golem.Definition.Kind is "AnimatedWeapon" or "VaalAnimatedWeapon" or "Clone"
            || golem.SkeletonWeapon is not null;
        if (golem.Own.Count > 0 || chargeGear && golem.Gear.Count > 0)
        {
            using var leagueScope = new GameEvents.ItemLeagueScope(player);
            if (ChargeEffects.HasAny(golem.Own, ChargeScaling.RuleStats)
                || chargeGear && ChargeEffects.HasAny(golem.Gear, ChargeScaling.RuleStats))
            {
                int Held(ChargeType type) => MinionHeldCharges(golem, playerStats, values, type);
                int Maximum(ChargeType type) => MinionChargeMaximum(golem, playerStats, values, type);
                int Coefficient(uint key) => ActorScale.Saturate((long)GolemStat(golem.Own, key)
                    + (chargeGear ? GolemStat(golem.Gear, key) : 0));
                foreach (var (stat, value) in ChargeEffects.Expand(Coefficient, Held, static _ => false,
                    ChargeScaling.Rules, Maximum, includePhysicalReduction: false, countsAsMax: MinionCountsAsMax))
                    AddStat(ProjectShieldStatKey(stat), value);
            }
        }
        if (golem.Definition.Kind == "AnimatedGuardian")
        {
            int life = GolemStat(golem.Gear, Stat.LifePlusPctWithNoCorruptedEquippedItems);
            int regen = GolemStat(golem.Gear, Stat.LifeRegenerationPerMinuteWithNoCorruptedEquippedItems);
            if ((life != 0 || regen != 0) && !golem.Equipment.Values.Any(item => item.Corrupted))
            {
                AddStat(Stat.MaximumLifePlusPct, life);
                AddStat(Stat.BaseLifeRegenerationRatePerMinute, regen);
            }
        }
        if ((chargeGear || golem.Definition.Kind == "AnimatedGuardian") && golem.Gear.Count != 0)
        {
            int frenzy = MinionEffectiveCharges(golem, playerStats, values, ChargeType.Frenzy);
            if (frenzy > 0 && GolemStat(golem.Gear, Stat.AttacksChanceToPoisonPctOnMaxFrenzyCharges) is > 0 and var poisonChance)
            {
                int maxFrenzy = MinionChargeMaximum(golem, playerStats, values, ChargeType.Frenzy);
                if (maxFrenzy > 0 && frenzy >= maxFrenzy) AddStat(Stat.ChanceToPoisonOnHitWithAttacksPct, poisonChance);
            }
            if (GolemStat(golem.Gear, Stat.CannotBeShockedWhileAtMaximumEnduranceCharges) != 0)
            {
                int maxEndurance = MinionChargeMaximum(golem, playerStats, values, ChargeType.Endurance);
                if (StandardChargesAtMaximum(MinionHeldCharges(golem, playerStats, values, ChargeType.Endurance),
                        maxEndurance, converted: false, MinionCountsAsMax(ChargeType.Endurance)))
                    AddStat(Stat.BaseImmuneToShock, 1);
            }
            // Maximum-charge gates and item-only rules are separate from ChargeEffects.Expand.
            using var leagueScope = new GameEvents.ItemLeagueScope(player);
            int Held(ChargeType type) => MinionHeldCharges(golem, playerStats, values, type);
            int Maximum(ChargeType type) => MinionChargeMaximum(golem, playerStats, values, type);
            int Effective(ChargeType type) => MinionEffectiveCharges(golem, playerStats, values, type);
            ApplyMaximumChargeGear(golem.Gear, values, Held, Maximum, guardian: true,
                countsAsMaximum: MinionCountsAsMax, mapTarget: ProjectShieldStatKey);
            if (!chargeGear && ChargeEffects.HasAny(golem.Gear, ChargeScaling.RuleStats))
                foreach (var (stat, value) in ChargeEffects.Expand(key => GolemStat(golem.Gear, key),
                    Held, static _ => false, ChargeScaling.Rules, maximum: Maximum,
                    includePhysicalReduction: false, countsAsMax: MinionCountsAsMax))
                    AddStat(ProjectShieldStatKey(stat), value);
            if (HasItemChargeEffects(golem.Gear))
            {
                foreach (var (stat, value) in ItemChargeDefences.Expand(key => GolemStat(golem.Gear, key), Effective, static _ => false))
                    AddStat(ProjectShieldStatKey(stat), value);
                foreach (var (stat, value) in ItemChargeDamage.Expand(key => GolemStat(golem.Gear, key), Effective, static _ => false))
                    AddStat(ProjectShieldStatKey(stat), value);
            }
        }
        if (values.GetValueOrDefault(Stat.AdditiveLifeModifiersApplyToAttackDamageAt30PctValue) != 0)
            AddStat(Stat.AttackDamagePlusPct, ActorScale.Saturate(((long)values.GetValueOrDefault(Stat.MaximumLifePlusPct)
                + values.GetValueOrDefault(Stat.MaximumLifeManaAndEnergyShieldPlusPct)) * 30 / 100));
        if (golem.Shield == 0)
            AddStat(Stat.DamagePlusPct, values.GetValueOrDefault(Stat.DamagePlusPctWhenCurrentlyHasNoEnergyShield));
        // Unnatural Strength: "Your Minions have Unholy Might". The buff row (BuffDefinitions unholy_might)
        // grants full physical-to-chaos conversion and a 25% chance to Wither on hit for 2 seconds; the minion's
        // own mods gain both here, so GolemAbilities converts the damage and the minion hit path rolls the wither
        // from them. Ghastly Gaze of the Lich also grants withered_effect_+% and reduce_enemy_chaos_resistance_%
        // to Unholy Might the owner grants when enough Minion Abyss Jewels are socketed.
        bool skeletonWeaponMight = golem.SkeletonWeapon is not null
            && GolemStat(golem.Gear, Stat.BaseShouldHaveUnholyMight) > 0;
        if (values.GetValueOrDefault(Stat.HasUnholyMight) > 0 || skeletonWeaponMight || now < golem.UnholyMightUntil
            || golem.Shield == 0 && values.GetValueOrDefault(Stat.UnholyMightWhileYouHaveNoEnergyShield) > 0)
        {
            uint chaos = Stat.Of("physical_damage_%_to_convert_to_chaos");
            values[chaos] = values.GetValueOrDefault(chaos) + 100;
            values[Stat.WitheredOnHitFor2SecondsPctChance] =
                values.GetValueOrDefault(Stat.WitheredOnHitFor2SecondsPctChance) + 25;
            int gazeWithered = GolemStat(playerStats, Stat.AbyssalGazeUnholyMightOnYouWitheredEffectPlusPctIfEnoughMinionAbyssJewels);
            int gazePenetration = GolemStat(playerStats, Stat.AbyssalGazeUnholyMightOnYouPenetrateEnemyChaosResistancePctIfEnoughMinionAbyssJewels);
            if ((gazeWithered != 0 || gazePenetration != 0)
                && GolemStat(playerStats, Stat.AbyssalGazeMinionAbyssJewelsNeeded) is > 0 and var minionJewels
                && GolemStat(playerStats, Stat.NumberOfMinionAbyssJewels) >= minionJewels)
            {
                AddStat(Stat.WitheredEffectPlusPct, gazeWithered);
                AddStat(Stat.ReduceEnemyChaosResistancePct, gazePenetration);
            }
        }
        int Get(uint n) => GolemStat(playerStats, n);
        if (Get(Stat.MinionsDealNoDamage) != 0) values[Stat.BaseDealNoDamage] = 1;
        GolemAdd(values, Stat.GlobalChanceToBlindOnHitPct, Get(Stat.MinionsPctChanceToBlindOnHit));
        GolemAdd(values, Stat.BaseChanceToPoisonOnHitPct, Get(Stat.MinionsChanceToPoisonOnHitPct));
        // "Minions have X% increased Damage over Time Multiplier": the id carries the
        // minion prefix in the middle, so the strip above never reaches it.
        GolemAdd(values, Stat.DotMultiplierPlus, Get(Stat.BaseMinionDotMultiplierPlus));
        GolemAdd(values, Stat.WitheredOnHitFor2SecondsPctChance, Get(Stat.MinionsHavePctChanceToInflictWitherOnHit));
        int ashChance = golem.Definition.Kind switch
        {
            "Skeleton" or "VaalSkeleton" => Get(Stat.SummonedSkeletonsCoverInAshOnHitPct),
            "Zombie" => Get(Stat.RaisedZombiesCoverInAshOnHitPct),
            _ => 0,
        };
        GolemAdd(values, Stat.CoverInAshOnHitPct, ashChance);
        if (Get(Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0)
            foreach (var (stat, value) in ChargeMaxima.Compute(Get)) values[stat] = value;
        if (Get(Stat.NecromancerMinionDamagePlusPctFinal) is int damageMore and not 0)
            values[Stat.NecromancerMinionDamagePlusPctFinal] = damageMore;
        // Ancient Skull scales from the owner's resolved Power Charge maximum, including the base and conditional sources.
        int maximumPowerChargeCrit = ActorScale.Saturate((long)Get(Stat.MinionCriticalStrikeChancePlusPctPerMaximumPowerCharge)
            * OwnerMaximumPowerCharges(playerStats));
        if (maximumPowerChargeCrit != 0)
            values[Stat.CriticalStrikeChancePlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct)
                + maximumPowerChargeCrit);
        // Speaker's Wreath's real rows are per complete 50 of the owner's final Dexterity. This is the same
        // authoritative attribute snapshot the character pools use (class, equipment, flat and percentage sources),
        // never the minion's Dexterity. The attack row intentionally does not enter cast speed.
        int dexGroups = Math.Max(0, Get(Stat.Dexterity)) / 50;
        int dexAttackSpeed = ActorScale.Saturate((long)dexGroups * Get(Stat.MinionAttackSpeedPlusPctPer50Dex));
        int dexMovementSpeed = ActorScale.Saturate((long)dexGroups * Get(Stat.MinionMovementSpeedPlusPctPer50Dex));
        values[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.AttackSpeedPlusPct) + dexAttackSpeed);
        values[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
            + dexMovementSpeed);
        int inheritedCoefficient = Get(Stat.MinionsGainXPercentOfYourResistances);
        if (inheritedCoefficient != 0)
        {
            var owner = ownerResistances ?? GolemOwnerResistancesFor(player);
            void Inherit(string type, int resistance)
            {
                uint key = Stat.Of($"base_{type}_damage_resistance_%");
                long inherited = (long)Math.Floor((double)resistance * inheritedCoefficient / 100d);
                values[key] = ActorScale.Saturate((long)values.GetValueOrDefault(key) + inherited);
            }
            Inherit("fire", owner.Fire); Inherit("cold", owner.Cold);
            Inherit("lightning", owner.Lightning); Inherit("chaos", owner.Chaos);
        }
        if (values.GetValueOrDefault(Stat.MovementVelocityPlus1PctPerXEvasionRating) is > 0 and var evasionStep)
            AddStat(Stat.BaseMovementVelocityPlusPct, Math.Min(75,
                GolemEvasion(golem.Monster?.Level ?? spawnLevel, golem.Monster, values.GetValueOrDefault, now) / evasionStep));
        if (values.GetValueOrDefault(Stat.AttackDamagePlusPctPer450Evasion) is > 0 and var attackPer450)
            AddStat(Stat.AttackDamagePlusPct, ActorScale.Saturate((long)(GolemEvasion(
                golem.Monster?.Level ?? spawnLevel, golem.Monster, values.GetValueOrDefault, now) / 450) * attackPer450));
        if (values.GetValueOrDefault(Stat.MinionsHaveNoArmourOrEnergyShield) != 0)
            values.Remove(Stat.BasePhysicalDamageReductionRating);
        if (!golem.Definition.IsGolem)
        {
            var summon = SummonFamilyStats(golem.Definition.Kind, playerStats);
            if (golem.AnimatedLingeringBlade && golem.Definition.Kind is "AnimatedWeapon" or "VaalAnimatedWeapon")
            {
                GolemAdd(values, Stat.AdditionalBaseCriticalStrikeChance, Get(Stat.AnimatedEtherealBladesHaveAdditionalCriticalStrikeChance));
                GolemAdd(values, Stat.AttackMinimumAddedPhysicalDamage, GolemStat(golem.Own, Stat.AttackMinimumAddedPhysicalDamageForEtherealBlades));
                GolemAdd(values, Stat.AttackMaximumAddedPhysicalDamage, GolemStat(golem.Own, Stat.AttackMaximumAddedPhysicalDamageForEtherealBlades));
            }
            AddStat(Stat.DamagePlusPct, summon.Damage);
            AddStat(Stat.BaseResistAllElementsPct, summon.Resistance);
            AddStat(Stat.AttackAndCastSpeedPlusPct, summon.Speed);
            AddStat(Stat.BaseMaximumLife, summon.Life);
            AddStat(Stat.BaseSkillAreaOfEffectPlusPct, summon.Area);
            AddStat(Stat.PhysicalDotMultiplierPlus, summon.PhysicalDot);
            AddStat(Stat.NumberOfAdditionalProjectiles, summon.Projectiles);
            if (golem.Definition.Kind == "RagingSpirit" && Get(Stat.RagingSpiritDamagePlusPct) is int spiritDamage and not 0)
                values[Stat.DamagePlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.DamagePlusPct) + spiritDamage);
            if (golem.Definition.Kind == ArbalistFamily)
            {
                GolemAdd(values, Stat.AttackSpeedPlusPct, GolemStat(golem.Own, Stat.SummonArbalistAttackSpeedPlusPct));
                GolemAdd(values, Stat.NumberOfAdditionalProjectiles, GolemStat(golem.Own, Stat.SummonArbalistNumberOfAdditionalProjectiles));
            }
            if (golem.Definition.Kind == "Spectre")
            {
                GolemAdd(values, Stat.CriticalStrikeChancePlusPct, Get(Stat.SpectresCriticalStrikeChancePlusPct));
                GolemAdd(values, Stat.AdditionalBaseCriticalStrikeChance, Get(Stat.SpectresAdditionalBaseCriticalStrikeChance));
                GolemAdd(values, Stat.NumberOfAdditionalProjectiles, Get(Stat.SpectresNumberOfAdditionalProjectiles));
            }
            values[Stat.GlobalMinimumAddedPhysicalDamage] = values.GetValueOrDefault(Stat.GlobalMinimumAddedPhysicalDamage)
                + Get(Stat.NonGolemMinionGlobalMinimumAddedPhysicalDamage);
            values[Stat.GlobalMaximumAddedPhysicalDamage] = values.GetValueOrDefault(Stat.GlobalMaximumAddedPhysicalDamage)
                + Get(Stat.NonGolemMinionGlobalMaximumAddedPhysicalDamage);
            // Beast companions use the native monster planner, which adds the combined speed itself.
            bool beast = IsBeastCompanionKind(golem.Definition.Kind);
            if (!beast) AddStat(Stat.AttackSpeedPlusPct, values.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct));
            else
            {
                // Normal minions read these from their owner in GolemDamage and GolemCombat.
                // Beast companions instead use the monster's block, armour and regeneration inputs.
                long Source(uint key) => (long)Get(key) + GolemStat(golem.Own, key);
                AddStat(Stat.MonsterBaseBlockPct, ActorScale.Saturate(Source(Stat.MinionBlockPct)));
                AddStat(Stat.BaseSpellBlockPct, ActorScale.Saturate(Source(Stat.MinionAdditionalSpellBlockPct)));
                AddStat(Stat.BasePhysicalDamageReductionRating, ActorScale.Saturate(Source(Stat.MinionPhysicalDamageReductionRating)));
                AddStat(Stat.BaseLifeRegenerationRatePerMinute, ActorScale.Saturate(60 * Source(Stat.MinionLifeRegenerationRatePerSecond)));
                AddStat(Stat.BaseDamageTakenPlusPct, ActorScale.Saturate(Source(Stat.MinionDamageTakenPlusPct)));
                int defences = ActorScale.Saturate(MinionArmourAndEvasionIncrease(values.GetValueOrDefault));
                AddStat(Stat.PhysicalDamageReductionRatingPlusPct, defences);
                AddStat(Stat.EvasionRatingPlusPct, defences);
            }
            values[Stat.BaseMovementVelocityPlusPct] = values.GetValueOrDefault(Stat.Of("movement_speed_+%")) + values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
            if (golem.Definition.Kind is "Skeleton" or "VaalSkeleton")
            {
                values[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.AttackSpeedPlusPct)
                    + Get(Stat.SkeletonAttackSpeedPlusPct));
                values[Stat.CastSpeedPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.CastSpeedPlusPct)
                    + Get(Stat.SkeletonCastSpeedPlusPct));
                values[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
                    + Get(Stat.SkeletonMovementSpeedPlusPct));
            }
            if (golem.Definition.Kind == "Zombie")
            {
                AddStat(Stat.BaseActorScalePlusPct, Get(Stat.ZombieScalePlusPct));
                AddStat(Stat.DamagePlusPct, Get(Stat.ZombieDamagePlusPct));
                AddStat(Stat.PhysicalDamagePlusPct, Get(Stat.ZombiePhysicalDamagePlusPct));
                AddStat(Stat.AttackSpeedPlusPct, Get(Stat.ZombieAttackSpeedPlusPct));
                AddStat(Stat.BaseResistAllElementsPct, Get(Stat.ZombieElementalResistancesPct));
                if (Get(Stat.ZombieChaosElementalDamageResistancePct) is int zombieResistance and not 0)
                {
                    AddStat(Stat.BaseResistAllElementsPct, zombieResistance);
                    AddStat(Stat.BaseChaosDamageResistancePct, zombieResistance);
                }
            }
            MinionAndThresholdMechanics.ApplyMinionExtraStatsInto(Get, golem.Definition.Kind, isGolem: false,
                k => values.GetValueOrDefault(k), (k, v) => values[k] = v);
            // Only the golem tick supplies its own proportional regeneration.
            if (!beast) values.Remove(Stat.LifeRegenerationRatePerMinutePct);
            return golem.InheritedMods with { Effects = new(values) };
        }
        string family = golem.Definition.Kind == "Carrion" ? "bone" : golem.Definition.Kind.ToLowerInvariant();
        int recent = GolemSummonedInPastEightSeconds(golem, now)
            ? Get(Stat.GolemDamagePlusPctIfSummonedInPast8Seconds) : 0;
        // golem_damage_+% is not a Stats row, so the term was always 0; the family golem_damage_+% stats and the
        // per-golem / per-type stats below are the real golem damage sources.
        values[Stat.DamagePlusPct] = values.GetValueOrDefault(Stat.DamagePlusPct) + Get(Stat.Of(family + "_golem_damage_+%"))
            + Get(Stat.GolemDamagePlusPctPerActiveGolemType) * Math.Max(1, Get(Stat.VirtualCurrentNumberOfGolemTypes))
            + Get(Stat.GolemDamagePlusPctPerActiveGolem) * Get(Stat.VirtualTotalNumberOfActiveGolems) + recent;
        values[Stat.AttackAndCastSpeedPlusPct] = values.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct) + Get(Stat.GolemAttackAndCastSpeedPlusPct);
        values[Stat.AttackSpeedPlusPct] = values.GetValueOrDefault(Stat.AttackSpeedPlusPct) + values.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct);
        values[Stat.BaseMovementVelocityPlusPct] = values.GetValueOrDefault(Stat.Of("movement_speed_+%")) + values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + Get(Stat.GolemMovementSpeedPlusPct);
        values[Stat.BaseResistAllElementsPct] = values.GetValueOrDefault(Stat.BaseResistAllElementsPct) + Get(Stat.Of(family + "_golem_elemental_resistances_%"));
        MinionAndThresholdMechanics.ApplyMinionExtraStatsInto(Get, golem.Definition.Kind, isGolem: true,
            k => values.GetValueOrDefault(k), (k, v) => values[k] = v);
        // Recovery is stepped once by the owner controller, not again by RegenerateMonstersLocked.
        values.Remove(Stat.LifeRegenerationRatePerMinutePct);
        return golem.InheritedMods with { Effects = new(values) };
    }

    static int OwnerMaximumPowerCharges(IReadOnlyDictionary<uint, int> player) =>
        ChargeMaxima.Of(ChargeType.Power, name => GolemStat(player, name));

    public static uint NativeEnergyShield(double value) => value <= 0 ? 0
        : value >= int.MaxValue ? int.MaxValue : (uint)Math.Floor(value);

    static uint SnapshotMaximumEnergyShield(MonsterObject monster) =>
        Stat.MaximumEnergyShield is var key
            ? (uint)Math.Max(0, monster.Stats?.FirstOrDefault(stat => stat.Key == key).Value ?? 0) : 0;

    internal static void PublishEnergyShieldLocked(Player player, GolemState.Golem golem)
    {
        if (!player.MinionOrigins.TryGetValue(golem.Id, out var origin)) return;
        var current = golem.Shield;
        var maximum = golem.MaximumShield;
        var previousCurrent = origin.Object.EnergyShield;
        var previousMaximum = SnapshotMaximumEnergyShield(origin.Object);
        if (current == previousCurrent && maximum == previousMaximum) return;
        var maximumKey = Stat.MaximumEnergyShield;
        IReadOnlyList<(uint Key, int Value)>? stats = origin.Object.Stats;
        if (maximum != previousMaximum)
        {
            var rebuilt = stats?.Where(stat => stat.Key != maximumKey).ToList() ?? [];
            if (maximumKey is uint key) rebuilt.Add((key, (int)maximum));
            stats = rebuilt.Count == 0 ? null : rebuilt;
        }
        var synced = origin.Object with { EnergyShield = current, Stats = stats };
        player.MinionOrigins[golem.Id] = origin with { Object = synced };
        if (!player.Minions.OutputQueue.Any(output => output.Kind == PlayerMinions.OutputKind.EnergyShield
                && output.TargetId == golem.Id))
            player.Minions.OutputQueue.Add(new([], "golem energy shield", golem.Id, golem.Monster, PlayerMinions.OutputKind.EnergyShield));
    }

    public static byte[]? GolemEnergyShieldPresentation(Player player, PlayerMinions.Output output) =>
        GolemEnergyShieldRecords(player, output) is { } records ? [.. records.SelectMany(p => p)] : null;

    static byte[][]? GolemEnergyShieldRecords(Player player, PlayerMinions.Output output)
    {
        if (output.TargetId is not uint id || output.Target is null) return null;
        GolemState.Golem? golem = player.Golems.All.GetValueOrDefault(id)
            ?? player.Reservations.Fighters.GetValueOrDefault(id)
            ?? player.Summons.Fighters.GetValueOrDefault(id);
        if (golem is null || !ReferenceEquals(golem.Monster, output.Target) || !GolemCurrent(player, golem)) return null;
        var maximum = golem.MaximumShield;
        var current = Math.Min(maximum, golem.Shield);
        player.Area.Life.Set(id, AreaLife.EnergyShieldPool, current);
        SetStats(player, id, [(Stat.MaximumEnergyShield, (int)maximum)]);
        return [];
    }

    static int SkeletonShieldChaos(Player player, GolemState.Golem fighter, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (fighter.Definition.Kind != "Skeleton") return 0;
        int percent = GolemStat(playerStats, Stat.YourSkeletonsGainAddedChaosDamageEqualToPctOfEnergyShieldOnShield);
        if (percent <= 0 || ActiveOffHand(player) is not { Type: { Class: "Shield" } shield } hand) return 0;
        var items = ItemsFor(player);
        if (items.Defences(shield) is not { } defences) return 0;
        int localShield = ItemDefences.Calculate(hand.Item, defences, items.Mods).EnergyShield;
        return (int)Math.Min(int.MaxValue, (long)localShield * percent / 100);
    }

    static int GuardianAnimatedWeaponDamage(Player player, GolemState.Golem guardian, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (guardian.Definition.Kind != "AnimatedGuardian") return 0;
        int perWeapon = playerStats.GetValueOrDefault(Stat.AnimateGuardianDamagePlusPctPerAnimatedWeapon);
        if (perWeapon == 0) return 0;
        int weapons = player.Summons.Fighters.Values.Count(minion =>
            (minion.Definition.Kind is "AnimatedWeapon" or "VaalAnimatedWeapon") && LivingSummonAt(player, minion, now));
        return ActorScale.Saturate((long)perWeapon * weapons);
    }

    public static IReadOnlyList<GolemState.Ability> GolemAbilities(Player player, MonsterCatalog.Variety variety, byte level,
        GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats, DamageType element) =>
        GolemAbilities(player, variety, level, golem, playerStats, at: null, prismatic: element);

    // The signature before randomAddedElement was added, kept so mods compiled against it (spectremanager) still bind.
    public static IReadOnlyList<GolemState.Ability> GolemAbilities(Player player, MonsterCatalog.Variety variety, byte level,
        GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats, double? at,
        GolemOwnerResistances? ownerResistances, DamageType prismatic) =>
        GolemAbilities(player, variety, level, golem, playerStats, at, ownerResistances, prismatic, randomAddedElement: null);

    public static IReadOnlyList<GolemState.Ability> GolemAbilities(Player player, MonsterCatalog.Variety variety, byte level,
        GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats, double? at = null,
        GolemOwnerResistances? ownerResistances = null, DamageType prismatic = DamageType.Fire,
        DamageType? randomAddedElement = null) =>
        BuildGolemAbilities(player, variety, level, golem, playerStats, at, ownerResistances, prismatic, randomAddedElement, null);

    static IReadOnlyList<GolemState.Ability> BuildGolemAbilities(Player player, MonsterCatalog.Variety variety, byte level,
        GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats, double? at,
        GolemOwnerResistances? ownerResistances, DamageType prismatic, DamageType? randomAddedElement, int? weaponRollSeed)
    {
        if (golem.Definition.Id == MistyReflectionEffect) return [];
        var catalog = SkillsFor(player); var result = new List<GolemState.Ability>();
        double now = at ?? AreaTime(player);
        var mods = GolemModifiers(player, golem, playerStats, now, ownerResistances, spawnLevel: level).Effects;
        bool brined = HasAllyBrine(golem.Monster);
        int shieldChaos = SkeletonShieldChaos(player, golem, playerStats);
        int animatedWeaponDamage = GuardianAnimatedWeaponDamage(player, golem, playerStats, now);
        int devourDamage = now - golem.LastDevouredCorpseAt < 4
            ? GolemStat(golem.Own, Stat.DamagePlusPctIfYouHaveConsumedACorpseRecently) : 0;
        bool avatarOfFire = golem.Definition.Kind switch
        {
            "Skeleton" or "VaalSkeleton" => GolemStat(playerStats, Stat.SummonedSkeletonsHaveAvatarOfFire) != 0,
            "Zombie" => GolemStat(playerStats, Stat.RaisedZombiesHaveAvatarOfFire) != 0,
            _ => false,
        };
        int attackMs = golem.Definition.Kind != "Spectre"
            && GolemStat(playerStats, Stat.NonSpectreMinionsUseYourMainHandBaseAttackDurationFromWeapon) != 0
            && ActiveMainHand(player) is not null
            ? WeaponFor(player).AttackMs : golem.Weapon?.AttackMs ?? variety.AttackMs;
        double zombiePhysicalMore = golem.Definition.Kind == "Zombie"
            ? Math.Max(0, 1 + GolemStat(playerStats, Stat.ZombiePhysicalDamagePlusPctFinal) / 100d) : 1;
        var minionHand = MinionWeaponProfile(player, golem);
        int? ownerAttackCrit = MinionOwnerAttackCritical(player, playerStats);
        int Own(uint name) => GolemStat(golem.Own, name);
        int shieldLeechIncrease = Own(Stat.DamagePlusPctWhileEsLeeching);
        if (shieldLeechIncrease != 0 && !MinionShieldLeeching(golem, now)) shieldLeechIncrease = 0;
        int abyssalIncrease = GolemStat(playerStats, Stat.MinionDamagePlusPctVsAbyssalMonsters);
        int ignitedIncrease = GolemStat(playerStats, Stat.MinionDamageAgainstIgnitedEnemiesPlusPct)
            + Own(Stat.MinionDamageAgainstIgnitedEnemiesPlusPct);
        IEnumerable<int> granted = variety.GrantedEffects ?? [];
        if (golem.Definition.Kind == "Spectre" && granted.Contains(NavalTidalWave))
            granted = granted.Append(NavalTidalImpact);
        foreach (var (effect, index) in granted.Select((e, i) => (e, i)))
        {
            var (skillLevel, raw, multiplier, crit) = GolemData.Skill(catalog, effect, level);
            if (effect == ElementalHitCloneShot)
            {
                foreach (var element in new[] { DamageType.Fire, DamageType.Cold, DamageType.Lightning })
                    if (Stats.Key($"elemental_hit_cannot_roll_{element.ToString().ToLowerInvariant()}_damage") is uint key)
                        raw[key] = element == prismatic ? 0 : 1;
                foreach (var type in DamageTypes.ConversionOrder)
                    if (type != prismatic && Stats.Key($"base_deal_no_{type.ToString().ToLowerInvariant()}_damage") is uint prohibited)
                        raw[prohibited] = 1;
            }
            int Raw(uint name) => GolemStat(raw, name);
            bool spell = catalog.IsSpell(effect) && !catalog.IsAttack(effect);
            var projectile = effect == ElementalHitCloneShot ? ElementalHitCloneArrow(catalog, prismatic) : null;
            if (effect == SpectreSpark
                && (catalog.VariationProjectileInfo(effect) ?? NamedProjectile(catalog, "Metadata/Projectiles/Spark")) is { } spark)
                projectile = spark with { Count = Math.Max(1, Math.Max(1, Raw(Stat.BaseNumberOfProjectiles))
                    + Raw(Stat.NumberOfAdditionalProjectiles)) };
            if (effect == SpectreHydraForkArrow)
                projectile = NamedProjectile(catalog, "Metadata/Projectiles/HydraSnipeArrow");
            if (effect == SpectreHydraBarrage
                && NamedProjectile(catalog, "Metadata/Projectiles/HydraBarrage") is { } barrage)
                projectile = barrage with { Count = Math.Max(1, Math.Max(1, Raw(Stat.BaseNumberOfProjectiles))
                    + Raw(Stat.NumberOfAdditionalProjectiles)) };
            if (effect == SpectreTarMortar)
                projectile = NamedProjectile(catalog, "Metadata/Projectiles/TarMortar", lobbed: true);
            if (effect != CannibalMoltenStrike)
                projectile ??= catalog.MonsterProjectile(effect, includeWeaponAttacks: true) ?? GolemProjectile(effect, catalog, raw);
            if (SpectreExplosiveArrow(effect)) projectile ??= NamedProjectile(catalog, FuseArrowProjectile);
            if (effect == SpectreSlaveNet) projectile ??= BossKits.ArtShot(catalog, effect, level);
            // MinerThrowFire uses the lantern's target-location projectile without a SkillArtVariations entry.
            if (effect is 4375 or 4377)
                projectile ??= NamedProjectile(catalog, "Metadata/Projectiles/MinerLanternFire", lobbed: true);
            if (effect == SpectreTornadoShot && NamedProjectile(catalog, "Metadata/Projectiles/TornadoShotArrow") is { } tornado)
                projectile = tornado with { AnimationKey = "Ranged", Count = Math.Max(1, 1 + Raw(Stat.NumberOfAdditionalProjectiles)),
                    SpreadRadians = Math.PI / 6 };
            if (SpectreFireSpray(effect) && NamedProjectile(catalog, effect == 2358
                ? "Metadata/Projectiles/FlameBearerFireSpray" : "Metadata/Projectiles/FlameBearerFireSprayGold") is { } spray)
                projectile = spray with { AnimationKey = "SpellProjectile" };
            if (effect == SpectreSpiderMortar && projectile is not null)
                projectile = projectile with { Count = Math.Max(1, 1 + Raw(Stat.NumberOfAdditionalProjectiles)) };
            // Hostile monster profiles use Count as a simultaneous volley. Only the minion launcher
            // expands a spiral into separately timed shots.
            if (projectile is { SpiralAngle: not 0 } && Raw(Stat.NumberOfProjectilesOverride) <= 0
                && Raw(Stat.BaseNumberOfProjectilesInSpiralNova) is > 0 and var spiralCount)
                projectile = projectile with { Count = Math.Max(projectile.Count, spiralCount + Raw(Stat.NumberOfAdditionalProjectiles)) };
            if (effect is not (9511 or NeedleHorrorRainOfSpines) && !spell && (variety.RangedWeapon || golem.Weapon is { Melee: false }))
                projectile ??= new(golem.Weapon is { WieldingWand: true } ? OrdinaryRangedAttack.Wand : OrdinaryRangedAttack.Arrow, 750, false, 2);
            if (effect == 405 && projectile is { } splitArrow)
                projectile = splitArrow with { Count = Math.Clamp(1 + Raw(Stat.NumberOfAdditionalArrows), 1, 256) };
            // The default attack (406) lists both types. Use its actual delivery for support and damage checks.
            bool rangedDefault = effect == 406 && projectile is not null;
            bool melee = !spell && catalog.IsMelee(effect) && projectile is null && golem.Weapon is not { Melee: false };
            bool projectileSkill = effect == 406 ? rangedDefault : !melee && effect != CannibalMoltenStrike
                && (projectile is not null || Raw(Stat.BaseIsProjectile) != 0 || catalog.IsProjectile(effect));
            double seconds = (spell || Raw(Stat.CastTimeOverridesAttackDuration) != 0) && catalog.CastTimeMs(effect) > 0
                ? catalog.CastTimeMs(effect) / 1000.0 : attackMs / 1000.0;
            // Only beasts keep attack and combined speed separate in GolemModifiers.
            long increasedSpeed = spell
                ? (long)mods[Stat.CastSpeedPlusPct] + mods[Stat.BaseCastSpeedPlusPct] + mods[Stat.AttackAndCastSpeedPlusPct] + Raw(Stat.BaseCastSpeedPlusPct)
                : (long)mods[Stat.AttackSpeedPlusPct] + Raw(Stat.AttackSpeedPlusPct)
                        + (IsBeastCompanionKind(golem.Definition.Kind) ? mods[Stat.AttackAndCastSpeedPlusPct] : 0)
                        + (long)Raw(Stat.BaseAttackSpeedPlusPctPerFrenzyCharge) * MinionEffectiveCharges(golem, playerStats, mods.Stats, ChargeType.Frenzy);
            if (!spell && catalog.IsAttack(effect))
                increasedSpeed += MinionAttackSpeed(minionHand, key => mods[key], melee);
            double speed = (1 + mods[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100d)
                * (1 + increasedSpeed / 100.0);
            speed *= Math.Max(.01, 1 + Raw(spell ? Stat.ActiveSkillCastSpeedPlusPctFinal : Stat.ActiveSkillAttackSpeedPlusPctFinal) / 100.0);
            speed *= Math.Max(.01, 1 + Own(spell ? Stat.Of("active_skill_minion_cast_speed_+%_final") : Stat.ActiveSkillMinionAttackSpeedPlusPctFinal) / 100d);
            bool multistrike = !rangedDefault && MinionMultistrikeMatches(player, golem, effect);
            bool spellEcho = spell && MinionSpellEchoRepeats(player, effect, Own) > 0;
            if (spellEcho) speed *= Math.Max(.01, 1 + Own(Stat.SupportMulticastCastSpeedPlusPctFinal) / 100d);
            if (!spell && !rangedDefault && catalog.IsMelee(effect))
                speed *= (multistrike ? Math.Max(.01, 1 + Own(Stat.SupportMultipleAttacksMeleeAttackSpeedPlusPctFinal) / 100d) : 1)
                    * Math.Max(.01, 1 + Own(Stat.SupportMeleePhysicalDamageAttackSpeedPlusPctFinal) / 100d)
                    * Math.Max(.01, 1 + Own(Stat.SupportPulveriseAttackSpeedPlusPctFinal) / 100d);
            if (!spell && projectileSkill)
                speed *= Math.Max(.01, 1 + Own(Stat.SupportProjectileAttackSpeedPlusPctFinal) / 100d);
            if (!spell)
            {
                speed *= Math.Max(.01, 1 + catalog.AttackSpeedMultiplier(effect, skillLevel) / 100.0);
                speed *= Math.Max(.01, 1 + mods[Stat.AttacksYouUseYourselfAttackSpeedPlusPctFinalFromLioneyeGlare] / 100d);
            }
            if (golem.Definition.Kind == LivingLightningFamily && effect == LivingLightningZapEffect)
                seconds = Own(Stat.LivingLightningBeamAttackTimeMs) / 1000d;
            seconds = Math.Max(.1, seconds / Math.Max(.1, speed));
            var damage = DamagePacket.Empty;
            if (effect == SpectreDischarge)
                damage = MonsterKits.DischargeBaseDamage(Raw,
                    RemovableSpectreCharge(golem, ChargeType.Endurance, now),
                    RemovableSpectreCharge(golem, ChargeType.Frenzy, now),
                    RemovableSpectreCharge(golem, ChargeType.Power, now));
            else if (spell)
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    string slug = type.ToString().ToLowerInvariant();
                    int min = Raw(Stat.Of($"spell_minimum_base_{slug}_damage")), max = Raw(Stat.Of($"spell_maximum_base_{slug}_damage"));
                    if (max > 0) damage = damage.Add(type, new(min, max));
                }
            else if (catalog.IsAttack(effect) && Raw(Stat.BaseDealNoDamage) == 0)
            {
                if (ownerAttackCrit is int inheritedCrit) crit = inheritedCrit;
                else if (crit == 0 || golem.SkeletonWeapon is not null) crit = MinionWeaponCritical(player, golem);
                if (mods[Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance] != 0)
                    crit = mods[Stat.OverrideMainHandCriticalStrikeChancePctFromCriticalLink];
                var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
                damage = golem.Weapon is { } equipped ? equipped.LocalDamage ?? DamagePacket.Of(DamageType.Physical, equipped.MinDamage, equipped.MaxDamage)
                    : DamagePacket.Of(golem.Definition.Id == SummonBeastialSnakeEffect && projectileSkill
                        ? DamageType.Chaos : DamageType.Physical, min, max);
                int lightningFromShield = golem.Weapon?.LocalSources?.GetValueOrDefault(Stat.EphemeralEdgeMaximumLightningDamageFromEsPct) ?? 0;
                if (golem.Definition.Kind == "AnimatedGuardian" && lightningFromShield > 0)
                    damage = damage.Add(DamageType.Lightning, new(0, golem.MaximumShield * lightningFromShield / 100d));
                damage = damage.Scale(multiplier);
            }
            if (!spell && golem.Definition.Kind == "Spectre" && effect == 324 && Raw(Stat.SkillDoubleHitsWhenDualWielding) != 0)
                damage = damage.Scale(2);
            if (effect is 5268 or 1119 or 1120 && damage.MaxTotal <= 0)
            {
                var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
                damage = DamagePacket.Of(DamageType.Physical, min, max).Scale(multiplier);
            }
            if (shieldChaos > 0 && damage.MaxTotal > 0 && Raw(Stat.BaseDealNoDamage) == 0)
            {
                double added = shieldChaos * AddedEffectiveness(player, effect, skillLevel);
                damage = damage.Add(DamageType.Chaos, new(added, added));
            }
            double addedDamageEffectiveness = catalog.DamageCoefficients(effect, skillLevel).Added / 10000d;
            // Flat damage augments an existing hit; it must not turn movement, auras or DoTs into attacks.
            if (addedDamageEffectiveness > 0 && damage.MaxTotal > 0 && Raw(Stat.BaseDealNoDamage) == 0)
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    string slug = type.ToString().ToLowerInvariant();
                    int min = mods[Stat.Of($"global_minimum_added_{slug}_damage")] + mods[Stat.Of($"{(spell ? "spell" : "attack")}_minimum_added_{slug}_damage")];
                    int max = mods[Stat.Of($"global_maximum_added_{slug}_damage")] + mods[Stat.Of($"{(spell ? "spell" : "attack")}_maximum_added_{slug}_damage")];
                    if (!spell && type == DamageType.Fire && MinionBlockRecent(golem.BlockedAt, now))
                    {
                        min += mods[Stat.MinimumAddedFireDamageIfBlockedRecently];
                        max += mods[Stat.MaximumAddedFireDamageIfBlockedRecently];
                    }
                    var attribute = DamageStats.AttributeAdded(key => key == Stat.Level ? level : mods[key], type, spell);
                    if (max != 0 || !attribute.IsZero)
                        damage = damage.Add(type, new DamageRange(min, max).Add(attribute).Scale(addedDamageEffectiveness));
                }
            if (!spell && golem.Definition.IsGolem && catalog.IsAttack(effect) && damage.MaxTotal > 0
                && Raw(Stat.BaseDealNoDamage) == 0
                && GolemStat(playerStats, Stat.GolemAttackMaximumAddedPhysicalDamage) is > 0 and var golemMax)
            {
                int golemMin = GolemStat(playerStats, Stat.GolemAttackMinimumAddedPhysicalDamage);
                damage = damage.Add(DamageType.Physical, new(golemMin, golemMax));
            }
            int DamageStat(uint name) => avatarOfFire && name == Stat.DealNoNonFireDamage ? 1 : mods[name] + Raw(name);
            var conversion = BuildConversion(false);
            var coneConversion = effect == SpectreDockhandIceShot ? BuildConversion(true) : null;
            DamageConversion BuildConversion(bool iceCone, DamageType? wild = null)
            {
                var result = DamageStats.FixedConversion(mods.Stats,
                    spell ? false : catalog.IsAttack(effect) ? true : null);
                if (randomAddedElement is { } convertedElement)
                    result.AddGlobal(DamageType.Physical, convertedElement, mods[Stat.BaseConvertPctPhysicalDamageToRandomElement]);
                if (!spell && catalog.IsAttack(effect) && golem.Weapon is { } weapon)
                {
                    SupportedAttackDamage.WithWeaponGains(result, weapon);
                    // A reserved strike and its contact rebuild must use the same elements.
                    if (weaponRollSeed is int seed && result.HasRandomElementGain)
                        result = result.ResolveRandomElement(new Random(seed));
                    if (weapon.WieldingWand)
                    {
                        result.AddGlobal(DamageType.Physical, DamageType.Lightning, mods[Stat.WandPhysicalDamagePctToConvertToLightning]);
                        SupportedAttackDamage.AddWandGains(result, key => mods[key]);
                    }
                }
                foreach (var type in DamageTypes.ConversionOrder.Where(t => t != DamageType.Physical))
                {
                    string slug = type.ToString().ToLowerInvariant();
                    result.AddSkill(DamageType.Physical, type, iceCone && type == DamageType.Cold ? 100
                        : Raw(Stat.Of($"base_physical_damage_%_to_convert_to_{slug}")) + Raw(Stat.Of($"skill_physical_damage_%_to_convert_to_{slug}")));
                    if (brined)
                        result.AddGain(DamageType.Physical, type,
                            BrineAllyStats.GetValueOrDefault(Stat.Of($"physical_damage_%_to_add_as_{slug}")));
                }
                int physicalAsChaos = GolemStat(playerStats, Stat.MinionsDealPctOfPhysicalDamageAsAdditionalChaosDamage)
                    + (golem.Monster is { Walk: { } walk } && AllyOnChaoticMightProfaneGround(player, walk.Position(now), now)
                        ? ChaoticMightPhysicalAsChaos : 0);
                if (physicalAsChaos != 0) result.AddGain(DamageType.Physical, DamageType.Chaos, physicalAsChaos);
                if (avatarOfFire)
                    foreach (var type in AvatarOfFireConversionSources)
                        result.AddGlobal(type, DamageType.Fire, 50);
                if (effect == ElementalHitCloneShot) result.AddSkill(DamageType.Physical, prismatic, 100);
                if (golem.Definition.Kind == LivingLightningFamily && effect == LivingLightningZapEffect)
                    result.AddSkill(DamageType.Physical, DamageType.Lightning, Own(Stat.MinionBasePhysicalDamagePctToConvertToLightning));
                // GolemModifiers has already included support and equipment rolls in the actor's stats.
                result.AddSkill(DamageType.Cold, DamageType.Fire, Raw(Stat.SkillColdDamagePctToConvertToFire));
                result.AddGain(DamageType.Cold, DamageType.Fire, Raw(Stat.ColdDamagePctToAddAsFire));
                if (!spell && catalog.IsAttack(effect))
                {
                    result.AddPhysicalRandomElementGain(mods[Stat.PhysicalDamagePctToAddAsRandomElement]);
                    if (randomAddedElement is { } element) result = result.WithRandomElement(element);
                }
                if (wild is { } chosen) result.AddSkill(DamageType.Physical, chosen, Raw(Stat.ElementalStrikePhysicalDamagePctToConvert));
                return result;
            }
            var strikingWeapon = !spell && catalog.IsAttack(effect) ? golem.Weapon : null;
            var weaponDamageStat = WeaponAttributeDamage.Read(strikingWeapon?.ItemClass is not null, stat => mods[stat]);
            var rawDamage = damage;
            bool lowLifeClaw = !spell && catalog.IsAttack(effect) && golem.Weapon is { } claw
                && (mods[Stat.ClawDamagePlusPctWhileOnLowLife] != 0 || mods[Stat.PhysicalClawDamagePlusPctWhenOnLowLife] != 0)
                && WeaponIdentity.CountsAs(claw.ItemClass, claw.LocalSources, "Claw")
                && golem.Monster is { } attacker && MonsterOnLowLife(attacker);
            double more = Math.Max(0, 1 + mods[Stat.MonsterRarityDamagePlusPctFinal] / 100d)
                * Math.Max(0, 1 - mods[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100d)
                * Math.Max(0, 1 + Own(Stat.VaalUpgradeMinionDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.ActiveSkillMinionDamagePlusPctFinal) / 100.0)
                * Math.Max(0, 1 + Own(Stat.SupportMinionDamagePlusPctFinal) / 100.0)
                // minion_damage_+%_final is not a Stats row, so the factor was always 1; the chain already carries
                // the active-skill, support, necromancer and non-Reaper finals.
                * (1 + GolemStat(golem.Auras, RadiantDamage) / 100d)
                * DamageStats.QuillRainMore(key => mods[key])
                * MindlessAggressionDamage(playerStats)
                * LoyalFewDamageDealt(player, playerStats, now)
                * MinionNecromancerCorpseDamage(mods)
                * Math.Max(0, 1 + Raw(Stat.ActiveSkillDamagePlusPctFinal) / 100.0)
                * (golem.Definition.IsGolem ? Math.Max(0, 1 + GolemTether(playerStats, "damage") / 100.0) : 1);
            more *= 1 + .04 * MinionEffectiveCharges(golem, playerStats, mods.Stats, ChargeType.Frenzy);
            // The abilities are also built while a minion is being summoned, before its monster exists.
            if (GolemStat(playerStats, Stat.MinionDamagePlusPctFinalWhileOnLowLifeFromCatarinaBloodline) is var lowLifeMore and not 0
                && golem.Monster is { } self && MonsterOnLowLife(self))
                more *= Math.Max(0, 1 + lowLifeMore / 100d);
            if (spellEcho) more *= Math.Max(0, 1 + Own(Stat.SupportEchoDamagePlusPctFinal) / 100d);
            if (golem.Definition.Kind != "Reaper") more *= Math.Max(0, 1 + GolemStat(playerStats, Stat.ActiveSkillNonReaperMinionDamagePlusPctFinal) / 100d);
            if (IsHeraldAura(golem.Definition.Id))
                more *= LoneMessengerHeraldMinionMore(playerStats);
            more *= HeraldLifeReservationDamageMore(player, HeraldAuraForMinion(player, golem), playerStats);
            var types = new HashSet<int>();
            if (spell) types.Add(1);
            else { types.Add(0); if (melee) types.Add(19); }
            bool areaDamage = Raw(Stat.IsAreaDamage) != 0 || effect is 9927 or 9928;
            if (areaDamage) types.Add(7);
            if (projectileSkill) types.Add(2);
            var supportStats = golem.Own.Select(p => (Id: p.Key, p.Value))
                .Where(p => multistrike || p.Id != Stat.SupportMultipleAttackDamagePlusPctFinal).ToArray();
            bool zombieSlam = golem.Definition.Kind == "Zombie" && IsMonsterSlamEffect(effect);
            bool bow = strikingWeapon is { Bow: true };
            double SkillIncrease(DamageTypeHistory history)
            {
                bool Has(DamageTypeHistory type) => (history & type) != 0;
                if (spell)
                    return (Has(DamageTypeHistory.Physical) ? (double)mods[Stat.PhysicalDamageWithSpellSkillsPlusPct] : 0)
                        + (Has(DamageTypeHistory.Fire) ? mods[Stat.FireDamageWithSpellSkillsPlusPct] : 0)
                        + (Has(DamageTypeHistory.Cold) ? mods[Stat.ColdDamageWithSpellSkillsPlusPct] : 0)
                        + (Has(DamageTypeHistory.Lightning) ? mods[Stat.LightningDamageWithSpellSkillsPlusPct] : 0)
                        + (Has(DamageTypeHistory.Chaos) ? mods[Stat.ChaosDamageWithSpellSkillsPlusPct] : 0);
                if (!catalog.IsAttack(effect)) return 0;
                double amount = melee ? mods[Stat.MeleeDamagePlusPct] : 0;
                if (bow) amount += (double)mods[Stat.BowDamagePlusPct] + mods[Stat.BowHitAndAilmentDamagePlusPct]
                    + mods[Stat.DamagePlusPctWithBowSkills];
                if (Has(DamageTypeHistory.Physical))
                    amount += (double)mods[Stat.PhysicalAttackDamagePlusPct] + mods[Stat.PhysicalDamageWithAttackSkillsPlusPct]
                        + (bow ? mods[Stat.PhysicalBowDamagePlusPct] : 0);
                if (Has(DamageTypeHistory.Elemental))
                    amount += (double)mods[Stat.ElementalDamageWithAttackSkillsPlusPct] + (bow ? mods[Stat.BowElementalDamagePlusPct] : 0);
                if (Has(DamageTypeHistory.Fire))
                    amount += (double)mods[Stat.FireDamageWithAttackSkillsPlusPct] + (melee ? mods[Stat.MeleeFireDamagePlusPct] : 0);
                if (Has(DamageTypeHistory.Cold)) amount += mods[Stat.ColdDamageWithAttackSkillsPlusPct];
                if (Has(DamageTypeHistory.Lightning)) amount += mods[Stat.LightningDamageWithAttackSkillsPlusPct];
                if (Has(DamageTypeHistory.Chaos)) amount += mods[Stat.ChaosDamageWithAttackSkillsPlusPct];
                return amount;
            }
            int withWeapon = 0;
            HitIncreases weaponIncreases = default;
            if (strikingWeapon?.ItemClass is not null)
            {
                withWeapon = WeaponTypeDamage.Any(strikingWeapon, weaponDamageStat, melee);
                weaponIncreases = WeaponTypeDamage.Of(strikingWeapon, weaponDamageStat, melee);
            }
            bool trackPhysicalOrigin = types.Contains(19) && Own(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) != 0;
            var areaTypes = coneConversion is not null || effect == VaalGargantuanWildStrike ? new HashSet<int>(types) { 7 }
                : SpectreExplosiveArrow(effect) ? new HashSet<int>(types.Where(t => t is not (0 or 19))) { 7 } : null;
            (DamagePacket Hit, DamagePacket Ignited) ResolveDamage(DamagePacket source, int againstIgnited,
                bool areaHit = false, bool secondary = false, TargetStateEffects against = default, AllyContact contactMods = default,
                DamageConversion? selected = null)
            {
                var modified = DamagePacket.Empty;
                var versusIgnited = DamagePacket.Empty;
                var contactConversion = against.ApplyConversionGain(selected ?? (areaHit ? coneConversion ?? conversion : conversion));
                foreach (var path in contactConversion.Trace(source))
                {
                    if (effect == ElementalHitCloneShot && path.Type != prismatic) continue;
                    if (DamageStats.HitProhibited(path.Type, DamageStat, spell, secondary)
                        || GemSupportDamage.HitProhibited(path.Type, supportStats, spell, secondary)) continue;
                    double increase = (double)mods[Stat.DamagePlusPct] + animatedWeaponDamage + devourDamage + shieldLeechIncrease
                        + (secondary ? 0 : spell ? mods[Stat.SpellDamagePlusPct] : mods[Stat.AttackDamagePlusPct]
                            + ArcaneMight.Increase(key => mods[key] + Raw(key)))
                        + (areaHit || areaDamage ? mods[Stat.AreaDamagePlusPct] : 0)
                        + (zombieSlam ? Own(Stat.ZombieSlamDamagePlusPct) + GolemStat(playerStats, Stat.ZombieSlamDamagePlusPct) : 0);
                    increase += against.HitIncreased + contactMods.HitIncrease;
                    if ((path.History & DamageTypeHistory.Physical) != 0) increase += contactMods.Physical;
                    if ((path.History & DamageTypeHistory.Fire) != 0) increase += contactMods.Fire;
                    if ((path.History & DamageTypeHistory.Cold) != 0) increase += contactMods.ColdHit;
                    if ((path.History & DamageTypeHistory.Lightning) != 0) increase += contactMods.LightningHit;
                    if ((path.History & DamageTypeHistory.Physical) != 0) increase += against.PhysicalIncreased;
                    if ((path.History & DamageTypeHistory.Elemental) != 0) increase += against.ElementalIncreased;
                    if (lowLifeClaw && !secondary)
                    {
                        increase += mods[Stat.ClawDamagePlusPctWhileOnLowLife];
                        if ((path.History & DamageTypeHistory.Physical) != 0)
                            increase += mods[Stat.PhysicalClawDamagePlusPctWhenOnLowLife];
                    }
                    if (projectileSkill)
                        increase += mods[Stat.ProjectileDamagePlusPct]
                            + (IsBeastCompanionKind(golem.Definition.Kind) ? Raw(Stat.ProjectileDamagePlusPct) : 0);
                    foreach (var type in DamageTypes.ConversionOrder)
                        if ((path.History & DamageTypes.HistoryOf(type)) != 0)
                        {
                            uint typedStat = Stat.Of(type.ToString().ToLowerInvariant() + "_damage_+%");
                            increase += secondary ? mods[typedStat] : weaponDamageStat(typedStat);
                        }
                    if ((path.History & DamageTypeHistory.Elemental) != 0) increase += mods[Stat.ElementalDamagePlusPct];
                    if (!secondary)
                    {
                        // Apply each family bonus once. A converted portion keeps the original types.
                        increase += withWeapon + SkillIncrease(path.History);
                        if ((path.History & DamageTypeHistory.Physical) != 0) increase += weaponIncreases.Physical;
                        if ((path.History & DamageTypeHistory.Elemental) != 0)
                            increase += weaponIncreases.Elemental;
                        if (weaponIncreases.Typed is { } extra)
                            foreach (var bonus in extra)
                                if ((path.History & bonus.History) != 0) increase += bonus.Increased;
                    }
                    if (!secondary && types.Contains(19) && (path.History & DamageTypeHistory.Physical) != 0)
                        increase += mods[Stat.MeleePhysicalDamagePlusPct];
                    var (general, typed) = GemSupportDamage.Multipliers(path.History, supportStats, areaHit ? areaTypes! : types);
                    double physicalMore = (path.History & DamageTypeHistory.Physical) != 0
                        ? Math.Max(0, 1 + Own(Stat.ActiveSkillMinionPhysicalDamagePlusPctFinal) / 100.0) * zombiePhysicalMore : 1;
                    double auraMore = spell ? Math.Max(0, 1 + mods[Stat.SpellDamageAuraSpellDamagePlusPctFinal] / 100.0) : 1;
                    if (!secondary && types.Contains(19) && (path.History & DamageTypeHistory.Physical) != 0)
                        auraMore *= Math.Max(0, 1 + mods[Stat.WarBannerPhysicalDamagePlusPctFinalWithMeleeSkills] / 100.0);
                    if ((path.History & DamageTypeHistory.Cold) != 0)
                        auraMore *= Math.Max(0, 1 + mods[Stat.HatredAuraColdDamagePlusPctFinal] / 100.0);
                    if (spell && (path.History & DamageTypeHistory.Lightning) != 0)
                        auraMore *= Math.Max(0, 1 + mods[Stat.WrathAuraSpellLightningDamagePlusPctFinal] / 100.0);
                    // Elemental Army: "Minions deal 10% more Elemental Damage" (the support's other half is the exposure).
                    double elementalMore = (path.History & DamageTypeHistory.Elemental) != 0
                        ? MinionElementalArmyMore(golem.Own) : 1;
                    var baseRange = path.Range.Scale(more * physicalMore * auraMore * general * typed * elementalMore);
                    bool physicalOrigin = trackPhysicalOrigin && (path.History & DamageTypeHistory.Physical) != 0;
                    modified = modified.Add(path.Type, baseRange.Scale(Math.Max(0, 1 + increase / 100)), physicalOrigin);
                    if (againstIgnited != 0)
                        versusIgnited = versusIgnited.Add(path.Type,
                            baseRange.Scale(Math.Max(0, 1 + (increase + againstIgnited) / 100)), physicalOrigin);
                }
                return (modified, versusIgnited);
            }
            int blindedIncrease = golem.Definition.Kind == "Clone" ? mods[Stat.DamagePlusPctVsBlindedEnemies] : 0;
            var (modified, versusIgnited) = ResolveDamage(rawDamage, ignitedIncrease);
            damage = spell ? modified : Volatility.Apply(modified, name => mods[name] + Raw(name));
            string id = catalog.EffectId(effect) ?? "";
            double range = spell ? Math.Max(20, 70 * (1 + Raw(Stat.SpellMaximumActionDistancePlusPct) / 100.0)) : variety.AttackRange;
            if (!spell && golem.Weapon is { } weapon)
            {
                range = weapon.Melee ? weapon.Range : 70;
                if (weapon.Melee && types.Contains(19))
                {
                    int bonus = MeleeWeaponRangeBonus(weapon, key => mods[key] + Raw(key));
                    int withShield = mods[Stat.MeleeRangePlusWhileWieldingShield] + Raw(Stat.MeleeRangePlusWhileWieldingShield);
                    if (withShield != 0 && golem.Equipment.GetValueOrDefault(PlayerInventories.Offhand1) is { } offhand
                        && ItemsFor(player).ByHash(offhand.TypeHash)?.Class == "Shield")
                        bonus += withShield;
                    range = Math.Max(1, range + bonus);
                }
            }
            if (!spell && golem.Weapon is null)
            {
                if (Raw(Stat.MainHandBaseMaximumAttackDistance) is > 0 and var baseDist) range = baseDist;
                if (!variety.RangedWeapon && Raw(Stat.MeleeWeaponRangePlus) is > 0 and var extraRange) range += extraRange;
            }
            if (!spell && catalog.IsStrike(effect)) range += Own(Stat.MeleeRangePlus);
            if (golem.Definition.Kind == "HolyArmament") range += Own(Stat.MinionMeleeRangePlus);
            if (effect == EldritchEyeChannel) range = EldritchEyeBeamLength;
            if (effect == 9638) range = Math.Max(range, Raw(Stat.SmiteLightningTargetRange));
            if (SpectreShieldCharge(effect)) range = MonsterSkills.ChargeDistance - Math.Max(0, Raw(Stat.ShieldChargeExtraDistance));
            if (effect == ZarokhNova) range = Math.Max(Raw(Stat.LeapSlamMinimumDistance),
                variety.AggroRange * (1 + Raw(Stat.SpellMaximumActionDistancePlusPct) / 100d));
            if (effect == SpectreSpectralThrow && projectile is { } thrownWeapon)
            {
                double throwSpeed = ProjectileSpeed.CellsPerSecond(thrownWeapon.Speed,
                    key => key == Stat.ProjectileSpeedPlusPct ? mods[key] + mods[Stat.BaseProjectileSpeedPlusPct] : 0,
                    key => Raw(key) + (key == Stat.SupportSlowerProjectilesProjectileSpeedPlusPctFinal ? mods[key] : 0));
                range = SpectralThrowLegs.Leash(throwSpeed, ToruulDeceleration(Raw(Stat.SpectralThrowDecelerationOverride)));
            }
            if (SpectreIncaLaser(effect)) range = 105;
            if (id.Contains("Whirling", StringComparison.Ordinal) || id.Contains("Cyclone", StringComparison.Ordinal) || id.Contains("Leap", StringComparison.Ordinal)) range = 45;
            bool dominanceSunder = AscendedDominanceSunder(effect);
            if (dominanceSunder) range = DominanceSunderLength;
            double radius = GolemSkillRadius(golem, effect, id, mods, Raw,
                zombieSlam ? Own(Stat.ZombieSlamAreaOfEffectPlusPct) : 0);
            ushort skill = (ushort)(0x4000 + index);
            var contact = projectile is null ? null : MonsterReleaseFor(player, variety, effect, level, projectile);
            double? contactFraction = SpectreIncaLaser(effect) ? VaalOversoul.LaserContactFraction
                : effect == ZarokhNova ? catalog.MonsterContact(variety.Id, "GroundSlam", 0xffff)?.ContactFraction ?? 2.612 / 3.333
                : dominanceSunder
                ? catalog.MonsterContact(variety.Id, "GroundSlam", 0xffff)?.ContactFraction : contact?.Fraction;
            if (TentacleSnipeParent(effect)) contactFraction = catalog.MonsterContact(variety.Id, "Snipe", MonsterActionSequence)?.ContactFraction ?? .233;
            if (effect == SpectreThicketSlam) contactFraction = catalog.MonsterContact(variety.Id, "GroundSlam", MonsterActionSequence)?.ContactFraction ?? 833d / 1500;
            if (effect == SpectreBlight) contactFraction = 1.0 / SpectreBlightPulses;
            if (effect == SpectreSolarCannon) contactFraction = 1.4269 / 2.5;
            var attack = new MonsterAttack(skill, seconds, range, damage)
            {
                Spell = spell,
                Ranged = spell || variety.RangedWeapon || golem.Weapon is { Melee: false }
                    || projectile is not null
                    || (!spell && range >= 25 && (Raw(Stat.MainHandBaseMaximumAttackDistance) > 0 || Raw(Stat.MeleeWeaponRangePlus) > 0)),
                Scripted = true,
                CorruptedBlood = CorruptedBloodFor(Raw),
                Release = contact,
            };
            long cooldownRecovery = (long)GolemStat(playerStats, Stat.MinionCooldownRecoveryPlusPct)
                + Own(Stat.MinionCooldownRecoveryPlusPct);
            if (spell || catalog.IsAttack(effect))
            {
                uint typed = spell ? Stat.MinionSpellCooldownRecoveryPlusPct : Stat.MinionAttackCooldownRecoveryPlusPct;
                cooldownRecovery += (long)GolemStat(playerStats, typed) + Own(typed);
            }
            if (golem.Definition.IsGolem) cooldownRecovery += GolemStat(playerStats, Stat.GolemCooldownRecoveryPlusPct);
            if (golem.Definition.Kind == "Purity" || SentinelNativeType(golem.Definition.Kind) != 0)
                cooldownRecovery += GolemStat(playerStats, Stat.SentinelMinionCooldownSpeedPlusPct);
            if (zombieSlam) cooldownRecovery += Own(Stat.ZombieSlamCooldownSpeedPlusPct);
            if (golem.Definition.Kind == "HolyRelic" && effect is 9927 or 9928)
                cooldownRecovery += GolemStat(playerStats, Stat.HolyRelicCooldownRecoveryPlusPct)
                    + Own(Stat.HolyRelicCooldownRecoveryPlusPct);
            double cd = catalog.CooldownMs(effect, skillLevel) / 1000.0 / Math.Max(.01, 1 + cooldownRecovery / 100.0);
            if (effect == SpectreDischarge)
            {
                attack = attack with { Range = radius, Ranged = false };
                cd = Math.Max(cd, 4);
            }
            if (effect == SpectreFrostBomb)
                cd = Math.Max(cd, 3.5 / Math.Max(.01, 1 + cooldownRecovery / 100.0));
            if (effect is SpectreUnrighteousFire or SpectreBladeVortex or SpectreBlight)
                attack = attack with { Range = radius, Ranged = false };
            if (TentacleSnipeParent(effect))
                attack = attack with { Range = Math.Max(35, variety.AttackRange), Ranged = true };
            if (effect == SpectreThicketSlam)
                attack = attack with { Range = 34 * radius / GroundSlamWave.GenericAreaRadius };
            if (SpectreFireSpray(effect))
            {
                int shots = FireSprayShots(raw);
                if (shots > 0)
                {
                    attack = attack with { Seconds = attack.Seconds * shots, Range = ActionClasses.SpellActionDistance(effect, Raw) };
                    contactFraction = Math.Clamp(contactFraction ?? .5, .05, 1) / shots;
                }
            }
            var ability = new GolemState.Ability(effect, skill, id, attack, raw, radius, cd, Math.Max(1, catalog.CooldownUses(effect, skillLevel)),
                Math.Clamp(effect == NavalGeyserCast ? 2.85633 / 4.67 : contactFraction ?? .5, SpectreFireSpray(effect) ? .001 : .05, 1), projectile, crit)
            {
                RandomAddedElement = !spell || mods[Stat.BaseConvertPctPhysicalDamageToRandomElement] > 0 ? randomAddedElement : null,
                WeaponRollSeed = spell ? null : weaponRollSeed,
            };
            result.Add(ability);
            bool spiritAlwaysIgnites = golem.Definition.Kind == "RagingSpirit"
                && GolemStat(playerStats, Stat.RagingSpiritsAlwaysIgnite) != 0;
            string hand = spell ? "spell" : "main_hand";
            var weaponLocal = spell ? null : golem.Weapon?.LocalSources;
            var penetration = damage.MaxTotal > 0 ? Penetration.Of(mods.Stats, Stats, !spell, raw, weaponLocal) : default;
            int LeechStat(uint name) => ActorScale.Saturate((long)mods[name] + Raw(name));
            var recovery = LeechSources.From(LeechStat, !spell, weaponLocal is null ? null : weaponLocal.GetValueOrDefault);
            var targetContext = new TargetStateContext(Spell: spell, Melee: types.Contains(19), Projectile: projectileSkill,
                Bow: golem.Weapon is { Bow: true }, HasWeapon: golem.Weapon is not null, EffectId: id);
            bool checkTarget = MinionHasTargetCritical(mods.Stats, raw, targetContext)
                || (mods[Stat.IgniteDamagePlusPctVsChilledEnemies] | Raw(Stat.IgniteDamagePlusPctVsChilledEnemies)) != 0
                || TargetStateModifiers.HasAnyHitModifier(key => mods[key] | Raw(key), weaponLocal)
                || mods[Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies] != 0
                || Raw(Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies) != 0
                || Raw(Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies) != 0
                || mods[Stat.ReduceEnemyFireResistancePctVsBlindedEnemies] != 0;
            int ContactStat(uint key) => mods[key] | Raw(key);
            bool checkContact = HasLowLifeDamage(ContactStat) || HasContactDamage(ContactStat)
                || HasTypedTargetDamage(ContactStat) || HasLocalTargetDamage(weaponLocal)
                || ContactStat(Stat.MeleeDamagePlusPctAtCloseRange) != 0 || ContactStat(Stat.CloseCombatDamageToCloseRangePlusPct) != 0
                || ContactStat(Stat.AttackDamagePlusPctVsMaimedEnemies) != 0;
            bool canAddDamage = !rawDamage.IsZero && Raw(Stat.BaseDealNoDamage) == 0 && addedDamageEffectiveness > 0;
            int pierceIncrease = !spell && projectile is not null && golem.Weapon is { Bow: true }
                ? ActorScale.Saturate((long)mods[Stat.ArrowDamagePlusPctVsPiercedTargets]
                    + (mods[Stat.ArrowDamagePlus50PctVsPiercedTargets] != 0 ? 50 : 0)) : 0;
            var profile = BuildHitProfile(0) with { AgainstPierced = PiercedAlternative(0) };
            GolemState.Ability? PiercedAlternative(int increase)
            {
                if (pierceIncrease == 0) return null;
                int total = ActorScale.Saturate((long)increase + pierceIncrease);
                return Alternative(total, ResolveDamage(rawDamage, total).Item2, pierced: true);
            }
            GolemState.Ability? Alternative(int increase, DamagePacket packet, GolemState.Ability? ignited = null, bool blinded = false, bool pierced = false)
            {
                if (increase == 0 || (modified.MaxTotal <= 0 && packet.MaxTotal <= 0)) return null;
                var alternative = ability with { Attack = attack with
                {
                    Damage = spell ? packet : Volatility.Apply(packet, name => mods[name] + Raw(name)),
                }};
                MinionHitProfiles.Add(alternative, BuildHitProfile(increase) with
                {
                    AgainstIgnited = ignited,
                    AgainstBlinded = blinded || pierced ? null : BlindedAlternative(increase),
                    AgainstPierced = pierced ? null : PiercedAlternative(increase),
                });
                return alternative;
            }
            GolemState.Ability? BlindedAlternative(int increase)
            {
                if (blindedIncrease == 0) return null;
                int total = ActorScale.Saturate((long)increase + blindedIncrease);
                return Alternative(total, ResolveDamage(rawDamage, total).Item2, blinded: true);
            }
            if (blindedIncrease != 0) profile = profile with { AgainstBlinded = BlindedAlternative(0) };
            if (ignitedIncrease != 0)
                profile = profile with { AgainstIgnited = Alternative(ignitedIncrease, versusIgnited) };
            if (abyssalIncrease != 0)
            {
                int both = ActorScale.Saturate((long)abyssalIncrease + ignitedIncrease);
                var ignited = ignitedIncrease == 0 ? null : Alternative(both, ResolveDamage(rawDamage, both).Item2);
                profile = profile with { AgainstAbyssal = Alternative(abyssalIncrease,
                    ResolveDamage(rawDamage, abyssalIncrease).Item2, ignited) };
            }
            if (effect == VaalGargantuanWildStrike)
            {
                var variants = new Dictionary<DamageType, (GolemState.Ability Strike, GolemState.Ability FollowUp)>();
                foreach (var chosen in new[] { DamageType.Fire, DamageType.Cold, DamageType.Lightning })
                {
                    var recipe = BuildConversion(false, chosen);
                    GolemState.Ability Variant(bool followUp)
                    {
                        bool area = followUp && chosen == DamageType.Fire;
                        var hit = ResolveDamage(rawDamage, 0, areaHit: area, selected: recipe).Hit;
                        var variant = ability with { Attack = attack with
                        {
                            Damage = Volatility.Apply(hit, name => mods[name] + Raw(name)),
                            Ranged = followUp || attack.Ranged,
                        }};
                        MinionHitProfiles.Add(variant, BuildHitProfile(0, selected: recipe, wildArea: area));
                        return variant;
                    }
                    variants.Add(chosen, (Variant(false), Variant(true)));
                }
                profile = profile with { WildStrike = variants };
            }
            if (coneConversion is not null)
            {
                var cone = ability with { Attack = attack with { Damage = ResolveDamage(rawDamage, 0, areaHit: true).Hit } };
                MinionHitProfiles.Add(cone, BuildHitProfile(0, iceCone: true));
                profile = profile with { ContactArea = cone };
            }
            if (SpectreExplosiveArrow(effect))
            {
                var fire = DamagePacket.Empty.Add(DamageType.Fire, new(Raw(Stat.MinimumFireDamagePerFuseArrowOrb),
                    Raw(Stat.MaximumFireDamagePerFuseArrowOrb)));
                var blast = ability with { Attack = attack with { Damage = ResolveDamage(fire, 0, areaHit: true, secondary: true).Hit, Secondary = true } };
                MinionHitProfiles.Add(blast, BuildHitProfile(0, contactDamage: fire, secondary: true));
                profile = profile with { ContactArea = blast };
            }
            MinionHitProfiles.Add(ability, profile);

            MinionHitProfile BuildHitProfile(int extraDamage, DamagePacket? contactDamage = null, bool iceCone = false, bool secondary = false,
                TargetStateEffects against = default, AllyContact contactMods = default, bool atContact = false,
                DamageConversion? selected = null, bool wildArea = false)
            {
                int AilmentStat(uint name)
                {
                    int value = mods[name] + Raw(name);
                    return name switch
                    {
                        // Zero denotes a one-handed sword. An absent weapon needs the explicit empty-hand value.
                        Stat.MainHandWeaponType => WeaponTypeStats.Of(strikingWeapon?.ItemClass),
                        Stat.BaseChanceToIgnitePct when spiritAlwaysIgnites => Math.Max(100, value),
                        Stat.CriticalAilmentDotMultiplierPlus => value + 30,
                        Stat.DamagePlusPct => ActorScale.Saturate((long)value + extraDamage + devourDamage + shieldLeechIncrease
                            + against.AilmentIncreased + contactMods.AilmentIncrease),
                        Stat.PhysicalDamagePlusPct => ActorScale.Saturate((long)value + contactMods.Physical),
                        Stat.FireDamagePlusPct => ActorScale.Saturate((long)value + contactMods.Fire),
                        Stat.ElementalDamagePlusPct => ActorScale.Saturate((long)value + against.ElementalIncreased),
                        _ => value,
                    };
                }
                string ailmentHand = secondary ? "secondary" : hand;
                // The default attack supports both delivery modes, including when a melee hand swings it.
                bool projectileAttack = !spell && !secondary && !melee && projectileSkill;
                // Only additions to the base damage can feed ailments. Hit-only damage stays in WithAddedDamage.
                var source = contactDamage ?? rawDamage;
                if (canAddDamage && contactDamage is null)
                {
                    source = against.AddBaseTo(source, addedDamageEffectiveness);
                    if (contactMods.Flat is { } flat) source = source.Add(flat.Scale(addedDamageEffectiveness));
                }
                var rows = AilmentPanelStats.Compute(new(ailmentHand, spell && !secondary, !secondary && melee)
                {
                    WeaponStats = secondary ? null : weaponLocal,
                    BleedIncreased = against.BleedIncreased,
                    BleedMorePct = against.BleedMorePct,
                    BleedDotMultiplierPlus = against.BleedDotMultiplierPlus,
                    IgniteIncreased = against.IgniteIncreased,
                }, source.Scale(more), against.ApplyConversionGain(selected ?? (iceCone ? coneConversion! : conversion)), AilmentStat);
                var ignite = IgniteSettingsFrom(rows, ailmentHand, AilmentStat);
                if (!secondary && !spell && weaponLocal is not null)
                {
                    int chanceOnHit = weaponLocal.GetValueOrDefault(Stat.LocalHitsAlwaysInflictElementalAilments) != 0
                        ? 100 : weaponLocal.GetValueOrDefault(Stat.UniqueIgniteChancePctWhenInMainHand);
                    ignite = ignite with
                    {
                        Chance = (int)Math.Clamp((long)ignite.Chance + chanceOnHit, 0, 100),
                        WeaponSpread = weaponLocal.GetValueOrDefault(Stat.LocalEmberglowIgniteProliferationRadius),
                    };
                }
                ignite = WithIgniteSpread(ignite,
                    mods.Stats, raw, spell && !secondary, ailmentHand, includeActorBaseArea: true);
                double elementalMore = MinionElementalArmyMore(golem.Own);
                ignite = ignite with { Min = ignite.Min * elementalMore, Max = ignite.Max * elementalMore,
                    CriticalMin = ignite.CriticalMin * elementalMore, CriticalMax = ignite.CriticalMax * elementalMore };
                var bleed = spell || secondary ? MonsterIgnites.Settings.None
                    : BleedSettings(rows, ailmentHand, AilmentStat, weaponLocal, melee,
                        strikingWeapon?.Bow ?? (projectile is not null), projectileAttack);
                double bleedMore = Math.Max(0, 1 + Own(Stat.ActiveSkillMinionBleedingDamagePlusPctFinal) / 100d) * zombiePhysicalMore;
                bleed = bleed with { Min = bleed.Min * bleedMore, Max = bleed.Max * bleedMore,
                    CriticalMin = bleed.CriticalMin * bleedMore, CriticalMax = bleed.CriticalMax * bleedMore };
                var poison = PoisonSettingsFrom(rows, ailmentHand, AilmentStat, secondary ? null : weaponLocal,
                    projectileAttack, melee: melee && !secondary, weaponClass: secondary ? null : strikingWeapon?.ItemClass);
                if (Raw(Stat.PoisonDurationIsSkillDuration) != 0 && Raw(Stat.BaseSkillEffectDuration) is > 0 and var poisonMs)
                {
                    double seconds = SkillDurationModifiers.Seconds(poisonMs, key => mods[key], Raw);
                    poison = poison with { Seconds = poison.Seconds * seconds / Ailments.PoisonDurationSeconds };
                }
                int chance = AilmentStat(Stat.GlobalPoisonOnHit) != 0 ? 100 : ActorScale.Saturate((long)AilmentStat(Stat.BaseChanceToPoisonOnHitPct)
                    + (secondary ? 0 : (long)poison.WeaponChance + poison.ProjectileChance
                        + AilmentStat(spell ? Stat.SpellsChanceToPoisonOnHitPct : Stat.ChanceToPoisonOnHitWithAttacksPct)));
                return new(ignite, bleed, poison, chance, AilmentStat(Stat.AdditionalPoisonsPlusToApplyVsNonPoisonedEnemies),
                    penetration, secondary ? LeechSources.From(LeechStat, false, secondary: true) : recovery)
                {
                    Hand = minionHand with { Melee = melee },
                    TargetContext = secondary ? targetContext with { Spell = false, Melee = false, Secondary = true } : targetContext,
                    AreaSkill = iceCone || wildArea || secondary || catalog.IsArea(effect),
                    ElementalSkill = IsElementalSkill(player, effect),
                    CheckTarget = checkTarget,
                    CheckContact = checkContact,
                    AilmentsAtContact = !atContact && (checkTarget || checkContact)
                        ? (state, ally) => BuildHitProfile(extraDamage, contactDamage, iceCone, secondary, state, ally, true, selected, wildArea) : null,
                    HitWithAddedDamage = canAddDamage && contactDamage is null ? WithAddedDamage : null,
                };

                DamagePacket WithAddedDamage(DamageRange physical, DamageRange fire, DamageRange lightning,
                    TargetStateEffects against, AllyContact contactMods)
                {
                    var additional = against.AddBaseTo(rawDamage, addedDamageEffectiveness);
                    additional = against.AddHitOnlyTo(additional, addedDamageEffectiveness);
                    if (!lightning.IsZero) additional = additional.Add(DamageType.Lightning, lightning.Scale(addedDamageEffectiveness));
                    if (contactMods.Flat is { } flat) additional = additional.Add(flat.Scale(addedDamageEffectiveness));
                    if (!physical.IsZero) additional = additional.Add(DamageType.Physical, physical.Scale(addedDamageEffectiveness));
                    if (!fire.IsZero) additional = additional.Add(DamageType.Fire, fire.Scale(addedDamageEffectiveness));
                    var (hit, conditionalHit) = ResolveDamage(additional, extraDamage, iceCone || wildArea,
                        against: against, contactMods: contactMods, selected: selected);
                    if (extraDamage != 0) hit = conditionalHit;
                    return spell ? hit : Volatility.Apply(hit, name => mods[name] + Raw(name));
                }
            }
        }
        return result;
    }

    // The owner can hold a different weapon. Resolve the hand actually used by the minion.
    static WeaponProfile MinionWeaponProfile(Player player, GolemState.Golem golem)
    {
        var weapon = golem.Weapon;
        string? itemClass = weapon?.ItemClass;
        var items = ItemsFor(player);
        bool shield = golem.Equipment.GetValueOrDefault(PlayerInventories.Offhand1) is { } item
            && items.ByHash(item.TypeHash)?.Class == "Shield";
        bool dualWield = golem.Equipment.GetValueOrDefault(PlayerInventories.Weapon1) is { } mainItem
            && CountsAsDualWielding(mainItem, items.Mods);
        bool two = WeaponTypeDamage.TwoHanded(itemClass);
        bool one = !two && itemClass is not null;
        bool melee = weapon?.Melee ?? true;
        var family = WeaponTypeDamage.FamilyOf(itemClass);
        bool all = WeaponIdentity.AllOneHandMelee(weapon?.LocalSources);
        return new WeaponProfile(shield, dualWield, family == "staff", weapon?.Bow == true, false,
            Unarmed: itemClass is null, OneHand: one, TwoHand: two, Melee: melee,
            OneHandMelee: one && melee, TwoHandMelee: two && melee,
            Axe: all || family == "axe", Sword: all || family == "sword", Mace: all || family == "mace",
            Claw: all || family == "claw", Dagger: all || family == "dagger", Wand: family == "wand");
    }

    static long MinionAttackSpeed(WeaponProfile hand, Func<uint, int> get, bool melee) =>
        AttackFamilySpeed(hand, get)
        + (melee ? get(Stat.MeleeAttackSpeedPlusPct) : 0)
        + (melee && hand.Unarmed ? get(Stat.UnarmedMeleeAttackSpeedPlusPct) : 0)
        + (hand.OneHand ? get(Stat.OneHandedAttackSpeedPlusPct) : 0)
        + (hand.OneHandMelee ? get(Stat.OneHandedMeleeAttackSpeedPlusPct) : 0)
        + (hand.TwoHandMelee ? get(Stat.TwoHandedMeleeAttackSpeedPlusPct) : 0)
        + (hand.DualWield ? get(Stat.AttackSpeedWhileDualWieldingPlusPct) : 0)
        + (hand.Shield ? (long)get(Stat.AttackSpeedPlusPctWhileHoldingShield) + get(Stat.ShieldAttackSpeedPlusPct) : 0)
        + (hand.Bow ? get(Stat.BowAttackSpeedPlusPct) : 0)
        + (hand.Staff ? get(Stat.StaffAttackSpeedPlusPct) : 0);

    static int MinionWeaponCritical(Player player, GolemState.Golem golem)
    {
        // Natural minion weapons have 5% base crit. Animated weapons use the equipped item's local chance.
        if (golem.Weapon is not { } weapon || (golem.SkeletonWeapon ?? golem.Equipment.GetValueOrDefault((byte)2)) is not { } item
            || ItemsFor(player).ByHash(item.TypeHash) is not { } type) return 500;
        return AddedBaseCriticalStrike.LocalWeaponChance(ItemsFor(player).WeaponCritical(type),
            weapon.LocalSources?.GetValueOrDefault(Stat.LocalCriticalStrikeChance) ?? 0,
            weapon.LocalSources?.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPct) ?? 0,
            (weapon.LocalSources?.GetValueOrDefault(Stat.LocalWeaponCritChanceIs100) ?? 0) != 0);
    }

    static int? MinionOwnerAttackCritical(Player player, IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.MinionsUseYourMainHandBaseCritChanceFromWeapon) != 0 && WeaponIn(player, ActiveMainHand(player)) is not null
            ? HandWeaponCritical(player, AttackHand.Main) : null;

    internal static int SharedMinionStrength(IReadOnlyDictionary<uint, int> owner)
    {
        int halves = (GolemStat(owner, Stat.MinionsGainYourStrength) > 0 ? 1 : 0)
            + (GolemStat(owner, Stat.MinionsGainHalfYourStrengthFromAscendancy) > 0 ? 1 : 0);
        return (int)(Math.Max(0, GolemStat(owner, Stat.Strength)) * (long)halves / 2);
    }

    static bool LivingZombieCorpse(GolemState.Golem golem, IReadOnlyDictionary<uint, int> stats) =>
        golem.Definition.Kind == "Zombie" && GolemStat(stats, Stat.RaisedZombiesAreUsableAsCorpsesWhenAlive) > 0;

    static int GolemTether(IReadOnlyDictionary<uint, int> player, string kind)
    {
        uint? derived = Stats.Key($"golem_{kind}_+%_final_from_unique_primordial_tether");
        return derived is uint key && player.ContainsKey(key) ? player[key]
            : GolemStat(player, Stat.Of($"unique_primordial_tether_golem_{kind}_+%_final"));
    }

    static SkillCatalog.MonsterProjectileInfo? GolemProjectile(int effect, SkillCatalog skills,
        IReadOnlyDictionary<uint, int> raw) => effect switch
    {
        // GuardianFire spectres use MonsterMultiFireball/SplitFireball/LesserMultiFireball (ActiveSkill 'fireball',
        // art variation 21 -> FlameSentinelFireball), so MonsterProjectile returns null. Resolve the Flame Sentinel
        // fireball and carry the skill's native projectile count (3 for Multi, 2 for LesserMulti, 1 for Split).
        35 or 36 or 37 or 38 or 39 or 40 => NamedProjectile(skills, "Metadata/Projectiles/FlameSentinelFireball",
            count: BossKits.SkillProjectileCount(raw)),
        2471 or 5229 when MonsterBallLightningArt(effect) is { } art => NamedProjectile(skills, art),
        2378 => new("Metadata/Projectiles/FireElementalSpray", 750, false, 2),
        5025 or 5026 => new("Metadata/Projectiles/IceElementalProjectile", 750, false, 2),
        SpectreSpectralThrow when NamedProjectile(skills, "Metadata/Projectiles/ThrownWeapon") is { } thrown
            => thrown with { AnimationKey = "SpectralThrow" },
        16 when NamedProjectile(skills, "Metadata/Projectiles/FireballHoly") is { } fireball
            => fireball with { AnimationKey = "SpellProjectileFire", FallbackAnimationKey = "SpellProjectile" },
        529 => NamedProjectile(skills, "Metadata/Projectiles/AtlasEyrieArcherArrow"),
        1858 => NamedProjectile(skills, "Metadata/Projectiles/AtlasEyrieArcherShatterProjectile"),
        6525 or 6526 or 6527 => NamedProjectile(skills, "Metadata/Projectiles/BetrayalSecretPoliceDagger"),
        SpectreSpiderMortar => NamedProjectile(skills, "Metadata/Projectiles/AzmeriSpiderBloodMortar", lobbed: true),
        9992 or 9994 => NamedProjectile(skills, "Metadata/Projectiles/AtlasExileBasiliskShoulderSnakeMortar", lobbed: true),
        9427 or 9428 => NamedProjectile(skills, "Metadata/Projectiles/SummonPhantasmFadingProjectile"),
        _ => null,
    };

    static SkillCatalog.MonsterProjectileInfo? NamedProjectile(SkillCatalog skills, string metadata, bool lobbed = false, int count = 1) =>
        skills.Projectile(metadata) is { } p
            ? new(p.Id, p.Speed, lobbed, skills.ProjectileContactCells(p.Id) ?? 2) { Count = Math.Max(1, count) }
            : null;

    static double GolemSkillRadius(GolemState.Golem golem, int effect, string id, MonsterModEffects mods,
        Func<uint, int> raw, int extraIncreasedArea = 0)
    {
        bool dominanceSunder = AscendedDominanceSunder(effect);
        double radius = raw(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (effect == NavalGeyserImpact) radius += 10;
        if (radius <= 0) radius = SpectreChargeRoar(golem, effect) is not null ? 60
            : effect == SpectreTemporalChains ? 22 : effect == SpectreBlight ? 26
            : effect == SpectreDelayedBlast ? 14
            : effect == SpectreThicketSlam ? GroundSlamWave.GenericAreaRadius : effect == SpectreBladeVortex ? 14
            : effect == 1074 ? ShockNovaRadius : effect == SpectreLightningWarp ? 16
            : effect == SpectreCausticTrap ? 16 : effect == NavalCannonImpact ? 20
            : effect == ZarokhNovaCentre ? ZarokhCentreRadius : effect == ZarokhNovaRing ? ZarokhRingOuter
            : dominanceSunder || id.Contains("Slam", StringComparison.Ordinal) ? 15 : 10;
        if (dominanceSunder)
            radius = Math.Max(0, radius + mods[Stat.ActiveSkillBaseRadiusPlus] + raw(Stat.ActiveSkillBaseRadiusPlus));
        double areaIncrease = (double)mods[Stat.BaseSkillAreaOfEffectPlusPct] + raw(Stat.BaseSkillAreaOfEffectPlusPct) + extraIncreasedArea;
        radius *= Math.Max(0, 1 + raw(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d)
            * Math.Sqrt(Math.Max(0, 1 + areaIncrease / 100d))
            * SkillArea.RadiusMultiplier(raw(Stat.ActiveSkillAreaOfEffectPlusPctFinal));
        if (raw(Stat.IsAreaDamage) != 0)
            radius *= SkillArea.RadiusMultiplier(mods[Stat.SupportConcentratedEffectSkillAreaOfEffectPlusPctFinal]);
        return radius;
    }

    public static IReadOnlyList<GrantedSkill> GolemNativeSkills(Player player, byte level, IReadOnlyList<GolemState.Ability> abilities)
    {
        var result = new List<GrantedSkill>();
        foreach (var ability in abilities)
        {
            var row = GolemData.Skill(SkillsFor(player), ability.Effect, level);
            var stats = new Dictionary<uint, int>(ability.Stats);
            foreach (var (key, value) in ability.Attack.InPlaceSkillStats()) stats[key] = value;
            if (SpectreIncaLaser(ability.Effect)) stats[Stat.SkillRepeatCount] = 0;
            foreach (var (type, range) in ability.Attack.Damage.Components)
            {
                string kind = ability.Attack.Spell ? "spell" : "attack", slug = type.ToString().ToLowerInvariant();
                if (Stats.Key($"{kind}_minimum_base_{slug}_damage") is uint min) stats[min] = (int)range.Min;
                if (Stats.Key($"{kind}_maximum_base_{slug}_damage") is uint max) stats[max] = (int)range.Max;
            }
            IReadOnlyList<(uint, int)> published = [.. stats.Select(p => (p.Key, p.Value))];
            if (ability.Effect is EldritchEyeChannel or EldritchEyeBeam)
                published = WithBehaviourVariation(player, ability.Effect, published);
            else if (ability.Attack.Projectile is { SpellMortarRow: > 0 } spellMortar
                && published.All(p => p.Item1 != Stat.SkillBehaviourVariation))
                published = [.. published, (Stat.SkillBehaviourVariation, spellMortar.SpellMortarRow)];
            if (SkillsFor(player).FindByRow(ability.Skill, ability.Effect, row.Level, published) is { } skill)
                result.Add(skill);
        }
        return result;
    }

    static int MinionPhysicalFromHelmet(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int percent = stats.GetValueOrDefault(Stat.YourMinionsGainAddedPhysicalDamageEqualToPctOfEnergyShieldOnHelmet);
        if (percent == 0 || ActiveHand(player, PlayerInventories.Helmet) is not { } helmet) return 0;
        int energyShield = FactsOf(helmet.Item, ItemsFor(player)).EnergyShield;
        return ActorScale.Saturate((long)energyShield * percent / 100);
    }

    static void RefreshGolemLocked(Player player, GolemState.Golem golem, IReadOnlyDictionary<uint, int> playerStats, double? at = null,
        (bool Zombie, bool Skeleton, bool Spectre)? loyalFew = null)
    {
        double now = at ?? AreaTime(player);
        var area = player.Area;
        var mBody = golem.Monster;
        long statVersion = PlayerStatVersion(player, playerStats);
        var statIndex = GetMinionStatIndex();
        int peerCount = player.Instance?.PlayersSnapshot.Length ?? 1;
        var fast = GolemRefreshFastCaches.GetOrCreateValue(golem);
        if (!ReferenceEquals(fast.Area, area) || fast.OwnerBuffRows is null || fast.OwnerBuffRows.Detached
            || fast.MinionBuffRows is null || fast.MinionBuffRows.Detached)
        {
            fast.Area = area;
            fast.OwnerBuffRows = area.Buffs.ObserveRows(player.Id);
            fast.MinionBuffRows = area.Buffs.ObserveRows(golem.Id);
            fast.Frame = -1;
        }
        bool canCheckFast = peerCount == 1 && golem.Equipment.Count == 0
            && golem.InputHash != 0 && fast.InputHash == golem.InputHash
            && fast.Frame == area.Frame
            && SameDouble(fast.Now, now)
            && fast.StatVersion == statVersion
            && statVersion >= 0 && ReferenceEquals(fast.PlayerStatsRef, playerStats)
            && fast.MonstersVersion == area.MonstersVersion
            && fast.MotionRevision == area.MonsterMotionRevision;
        ulong ownerAurasHash = 0;
        ulong sharedAurasHash = 0;
        void ComputeAuraHashes()
        {
            if (player.Auras.Count > 0)
            {
                ulong xor = 0, sum = 0;
                foreach (var aura in player.Auras.Values)
                {
                    var h = new HashCode();
                    h.Add(aura.SkillId); h.Add(aura.Effect); h.Add(aura.Buff); h.Add(aura.BuffRow);
                    h.Add(aura.SourceBuff); h.Add(aura.EffectId); h.Add(aura.Level); h.Add(aura.Quality);
                    h.Add(aura.AffectsSelf); h.Add(aura.SelfOnly); h.Add(aura.Stance); h.Add(aura.StanceOwner);
                    h.Add(aura.SupportEffectPct); h.Add(aura.ExternalEffectPct); h.Add(aura.PerAuraEffectPct);
                    h.Add(aura.GrantedDamagePct); h.Add(aura.MoreEffectPct); h.Add(aura.SecondaryMoreEffectPct);
                    h.Add(aura.AllyAuraAttackCastSpeedPct);
                    h.Add(aura.CommanderElementalResistancePct); h.Add(aura.CommanderDamagePct); h.Add(aura.CommanderAttackCastSpeedPct);
                    h.Add(aura.FixedManaReservation); h.Add(aura.FixedLifeReservation);
                    h.Add(aura.SkillStats is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(aura.SkillStats));
                    ulong z = MixStatPair((uint)h.ToHashCode(), aura.SkillId);
                    xor ^= z;
                    sum += z;
                }
                ownerAurasHash = xor ^ (sum * 0x9e3779b97f4a7c15UL) ^ (ulong)player.Auras.Count;
            }
            if (player.SharedAuras.Count > 0)
            {
                ulong xor = 0, sum = 0;
                foreach (var sa in player.SharedAuras)
                {
                    var aura = sa.Aura;
                    var h = new HashCode();
                    h.Add(sa.Radius); h.Add(sa.Effect);
                    h.Add(aura.SkillId); h.Add(aura.Effect); h.Add(aura.Buff); h.Add(aura.BuffRow);
                    h.Add(aura.SourceBuff); h.Add(aura.EffectId); h.Add(aura.Level); h.Add(aura.Quality);
                    h.Add(aura.AffectsSelf); h.Add(aura.SelfOnly); h.Add(aura.Stance); h.Add(aura.StanceOwner);
                    h.Add(aura.SupportEffectPct); h.Add(aura.ExternalEffectPct); h.Add(aura.PerAuraEffectPct);
                    h.Add(aura.GrantedDamagePct); h.Add(aura.MoreEffectPct); h.Add(aura.SecondaryMoreEffectPct);
                    h.Add(aura.AllyAuraAttackCastSpeedPct);
                    h.Add(aura.CommanderElementalResistancePct); h.Add(aura.CommanderDamagePct); h.Add(aura.CommanderAttackCastSpeedPct);
                    h.Add(aura.FixedManaReservation); h.Add(aura.FixedLifeReservation);
                    h.Add(aura.SkillStats is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(aura.SkillStats));
                    ulong z = MixStatPair((uint)h.ToHashCode(), aura.SkillId);
                    xor ^= z;
                    sum += z;
                }
                sharedAurasHash = xor ^ (sum * 0x9e3779b97f4a7c15UL) ^ (ulong)player.SharedAuras.Count;
            }
        }
        int statBuffsRevision = MinionStatBuffSets.TryGetValue(golem, out var cachedBuffs) ? cachedBuffs.Revision : -1;
        int cEnd = golem.CombatCharges?.Held(ChargeType.Endurance) ?? 0;
        int cFrz = golem.CombatCharges?.Held(ChargeType.Frenzy) ?? 0;
        int cPwr = golem.CombatCharges?.Held(ChargeType.Power) ?? 0;
        var ownerCell = player.Walk.Position(now);
        var minionCell = mBody.Walk.Position(now);
        bool minionMoving = mBody.Walk.Moving(now);
        bool inTownNow = InTown(player);
        long ownerBuffVersion = fast.OwnerBuffRows!.Version;
        long minionBuffVersion = fast.MinionBuffRows!.Version;
        // Bypass the fast cache in co-op (peer positions/life/SharedAuras can change independently) or when
        // the minion carries animated equipment (item references can swap without changing EquipCount).
        if (canCheckFast)
        {
            ComputeAuraHashes();
            if (fast.OwnerBuffVersion == ownerBuffVersion
                && fast.MinionBuffVersion == minionBuffVersion
                && fast.OwnerAurasCount == player.Auras.Count
                && fast.OwnerAurasHash == ownerAurasHash
                && fast.SharedAurasCount == player.SharedAuras.Count
                && fast.SharedAurasHash == sharedAurasHash
                && fast.PeerCount == peerCount
                && fast.StatBuffsRevision == statBuffsRevision
                && fast.Life == mBody.Life && fast.MaxLife == mBody.MaxLife
                && fast.Shield == golem.Shield && fast.Dead == mBody.Dead
                && fast.Level == mBody.Level
                && fast.OwnerLife == player.PlayerLife && fast.InTown == inTownNow
                && fast.MinionMoving == minionMoving
                && fast.ChargesFollowOwner == golem.ChargesFollowOwner
                && fast.Endurance == cEnd && fast.Frenzy == cFrz && fast.Power == cPwr
                && SameDouble(fast.BlockedAt, golem.BlockedAt)
                && SameDouble(fast.SuppressedAt, golem.SuppressedAt)
                && SameDouble(fast.LastDevouredCorpseAt, golem.LastDevouredCorpseAt)
                && SameDouble(fast.RaisedAdrenalineUntil, golem.RaisedAdrenalineUntil)
                && SameDouble(fast.UnholyMightUntil, golem.UnholyMightUntil)
                && SameDouble(fast.SummonedAt, golem.SummonedAt)
                && SameDouble(fast.FreshMeatUntil, golem.FreshMeatUntil)
                && SameDouble(fast.LastShockedEnemyAt, golem.LastShockedEnemyAt)
                && ReferenceEquals(fast.OwnRef, golem.Own) && fast.OwnCount == golem.Own.Count
                && ReferenceEquals(fast.GearRef, golem.Gear) && fast.GearCount == golem.Gear.Count
                && ReferenceEquals(fast.UtilityRef, golem.Utility) && fast.UtilityCount == golem.Utility.Count
                && ReferenceEquals(fast.AurasRef, golem.Auras)
                && ReferenceEquals(fast.RetainedRef, golem.RetainedSkillStats)
                && ReferenceEquals(fast.SkeletonWeaponRef, golem.SkeletonWeapon)
                && ReferenceEquals(fast.VarietyRef, mBody.Variety)
                && ReferenceEquals(fast.ModsRef, mBody.Mods)
                && ReferenceEquals(fast.EffectsRef, mBody.Effects)
                && ReferenceEquals(fast.InheritedModsRef, golem.InheritedMods)
                && ReferenceEquals(fast.DefinitionRef, golem.Definition)
                && fast.EquipCount == golem.Equipment.Count
                && fast.OwnerCell == ownerCell && fast.MinionCell == minionCell
                && fast.LoyalFew == loyalFew)
                return;
        }
        else
        {
            ComputeAuraHashes();
        }

        if (golem.Definition.Kind is "AnimatedGuardian" or "Clone" && golem.Equipment.Count != 0)
            RefreshAnimatedGear(player, golem, minionCell, now, areaLocked: true);
        CopySkeletonWeapon(player, golem, mBody.Variety!);
        SyncInheritedMinionChargesLocked(player, golem, playerStats, now);
        golem.Auras = MinionAuraStats(player, golem);
        var hash = new HashCode();
        hash.Add(CombatLifetime);
        if (MinionStatBuffSets.TryGetValue(golem, out var statBuffs)) hash.Add(statBuffs.Revision);
        if (HasAllyBrine(golem.Monster)) hash.Add(BrineAllyBuff);
        hash.Add(GolemSummonedInPastEightSeconds(golem, now));
        hash.Add(HasRecentCreationEffects(playerStats) && MinionCreatedRecently(golem, now));
        hash.Add(OwnerUsedMinionSkillRecently(player, playerStats, now));
        hash.Add(PlaguebringerArea(player, playerStats, now));
        hash.Add(MinionPhysicalFromHelmet(player, playerStats));
        hash.Add(MinionHeraldCount(player, playerStats));
        hash.Add(PresentMinionDevouredSoulsLocked(player, golem, now));
        hash.Add(MinionSoulEaterAuraActiveLocked(golem, now));
        hash.Add(FreshMeatActive(golem, now));
        hash.Add(now < golem.RaisedAdrenalineUntil);
        hash.Add(MatchingGolemImpale(player, golem, playerStats));
        if (golem.Definition.Kind is "Skeleton" or "VaalSkeleton" or "HolyRelic")
        {
            hash.Add(GolemStat(playerStats, Stat.SkeletonsAndHolyRelicsPlusPctEffectOfNonDamagingAilments));
            hash.Add(GolemStat(playerStats, Stat.SkeletonsAndHolyRelicsConvertPctPhysicalDamageToARandomElement));
        }
        hash.Add(DeathWishMinionSpeeds(player, golem.Id));
        hash.Add(ExemplarAttackCriticals(player, golem, now));
        hash.Add(MinionHasOnslaught(player, golem, playerStats, now));
        if (GolemStat(golem.Gear, Stat.MaximumAddedFireDamageIfBlockedRecently) != 0)
            hash.Add(MinionBlockRecent(golem.BlockedAt, now));
        hash.Add(now < golem.UnholyMightUntil);
        hash.Add(HearsWhispers(golem, now));
        hash.Add(now - golem.LastDevouredCorpseAt < 4);
        if (GolemStat(golem.Own, Stat.DamagePlusPctWhileEsLeeching) != 0) hash.Add(MinionShieldLeeching(golem, now));
        EndMinionUtilityFlasksLocked(player, golem, now);
        ReconcileLinkedMinionModifiersLocked(player, golem, now);
        foreach (var flaskSource in MinionUtilityFlaskSources(player, golem, now)) hash.Add(flaskSource);
        var surge = AllyArcaneSurgeAt(player, golem.Monster, golem.Id, now);
        hash.Add(surge.CastSpeed);
        hash.Add(surge.ManaRegen);
        hash.Add(MinionLinkOffenceAt(player, golem, playerStats, now));
        hash.Add(MapModsOf(player));
        hash.Add(SkeletonShieldChaos(player, golem, playerStats));
        hash.Add(golem.SkeletonWeapon is { } weapon ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(weapon) : 0);
        hash.Add(NecromanticShield(player, playerStats));
        var shieldConditions = GearConditions(NecromanticShieldStats(player, playerStats));
        var gearConditions = GearConditions(golem);
        if (shieldConditions is { Effects.Length: > 0 })
            shieldConditions.AddToHash(ref hash, player, golem, now, gearConditions);
        hash.Add(SharedGuardianDefences(player, golem, playerStats));
        hash.Add(MinionOwnerAttackCritical(player, playerStats));
        hash.Add(SharedMinionStrength(playerStats));
        hash.Add(GuardianAnimatedWeaponDamage(player, golem, playerStats, now));
        if (!golem.Definition.IsGolem) hash.Add(SummonFamilyStats(golem.Definition.Kind, playerStats));
        if (golem.AnimatedLingeringBlade)
            hash.Add(GolemStat(playerStats, Stat.AnimatedEtherealBladesHaveAdditionalCriticalStrikeChance));
        if (golem.Definition.Kind == "HolyRelic")
        {
            hash.Add(GolemStat(playerStats, Stat.HolyRelicCooldownRecoveryPlusPct));
            hash.Add(GolemStat(playerStats, Stat.HolyRelicBuffEffectPlusPct));
        }
        if (golem.Definition.Kind is "SkitterCold" or "SkitterLightning" or "SkitterFire")
            hash.Add(GolemStat(playerStats, Stat.SummonedSkitterbotsNonDamagingAilmentEffectPlusPct));
        if (golem.Definition.Kind == "RagingSpirit")
            hash.Add(GolemStat(playerStats, Stat.RagingSpiritsAlwaysIgnite));
        if (golem.Definition.Kind == "Spectre")
        {
            hash.Add(GolemStat(playerStats, Stat.SpectresCriticalStrikeChancePlusPct));
            hash.Add(GolemStat(playerStats, Stat.SpectresAdditionalBaseCriticalStrikeChance));
            hash.Add(GolemStat(playerStats, Stat.SpectresBaseMaximumAllResistancesPct));
            hash.Add(GolemStat(playerStats, Stat.SpectresBaseSkillAreaOfEffectPlusPct));
            hash.Add(GolemStat(playerStats, Stat.SpectresNumberOfAdditionalProjectiles));
        }
        hash.Add(LivingZombieCorpse(golem, playerStats));
        if (golem.Definition.Kind == "Zombie")
            hash.Add(GolemStat(playerStats, Stat.ZombieSlamDamagePlusPct));
        if (golem.Definition.Kind == "RagingSpirit") hash.Add(GolemStat(playerStats, Stat.SummonRagingSpiritMeleeSplashFireDamageOnly));
        if (golem.Definition.Kind is "Skeleton" or "VaalSkeleton")
        {
            hash.Add(GolemStat(playerStats, Stat.SummonedSkeletonPctPhysicalToChaos));
            hash.Add(GolemStat(playerStats, Stat.SummonedSkeletonPctChanceToWitherFor2Seconds));
        }
        // The active-minion counts are published numbers, not inputs of a minion's abilities: counting them would rebuild
        // every minion's abilities each time a minion appears or dies.
        ulong minionPlayerStatsHash = HashMinionPlayerStats(player, playerStats, statVersion, statIndex);
        hash.Add(minionPlayerStatsHash);
        if (Stat.Dexterity is var dexKey) hash.Add((dexKey, playerStats.GetValueOrDefault(dexKey)));
        if (GolemStat(golem.Gear, Stat.DamagePlusPctIfYouHaveShockedRecently) != 0)
            hash.Add(MinionShockedRecently(golem, now));
        if (gearConditions is { Effects.Length: > 0 })
            gearConditions.AddToHash(ref hash, player, golem, now, shieldConditions);
        bool scalesFromEvasion = GolemStat(golem.Gear, Stat.MovementVelocityPlus1PctPerXEvasionRating) != 0
            || GolemStat(golem.Gear, Stat.AttackDamagePlusPctPer450Evasion) != 0
            || golem.InheritedMods.Effects[Stat.AttackDamagePlusPctPer450Evasion] != 0;
        if (GolemStat(golem.Gear, Stat.EvasionRatingPlusWhenOnFullLife) != 0
            || GolemStat(golem.Gear, Stat.MovementVelocityPlusPctWhenOnFullLife) != 0
            || GolemStat(golem.Gear, Stat.AttackSpeedPlusPctWhenOnFullLife) != 0
            || GolemStat(golem.Gear, Stat.CastSpeedPlusPctWhenOnFullLife) != 0
            || scalesFromEvasion)
            hash.Add(golem.Monster is { } full && MonsterOnFullLife(full));
        if (scalesFromEvasion && golem.Monster is { } evader
            && (evader.Effects[Stat.EvasionRatingPlusPctWhileMoving] != 0
                || evader.Effects[Stat.EvasionRatingPlusPctWhileStationary] != 0
                || GolemStat(golem.Gear, Stat.EvasionRatingPlusPctWhileMoving) != 0
                || GolemStat(golem.Gear, Stat.EvasionRatingPlusPctWhileStationary) != 0))
            hash.Add(evader.Walk.Moving(now));
        if (GolemStat(golem.Gear, Stat.DamagePlusPctWhenOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.AttackSpeedPlusPctWhenOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.AccuracyRatingPlusPctWhenOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.ElementalResistancePctWhenOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.CannotBeStunnedWhenOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.EnergyShieldRegenerationRatePerMinutePctWhileOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.CastSpeedPlusPctWhenOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.ClawDamagePlusPctWhileOnLowLife) != 0
            || GolemStat(golem.Gear, Stat.PhysicalClawDamagePlusPctWhenOnLowLife) != 0
            || scalesFromEvasion
            || GolemStat(playerStats, Stat.MinionDamagePlusPctFinalWhileOnLowLifeFromCatarinaBloodline) != 0)
            hash.Add(golem.Monster is { } lowLifeSelf && MonsterOnLowLife(lowLifeSelf));
        if (MinionAliveBonus(golem, playerStats, now) is var alive && alive != (0, 0)) hash.Add(alive);
        hash.Add(GolemStat(playerStats, Stat.ReclaimedMalevolenceNotableAbyssGhastly) != 0);
        if (GolemStat(playerStats, Stat.KeystoneAbyssGhastly) != 0)
            hash.Add(loyalFew ?? LoyalFewPresenceFor(player, now));
        static bool NeedsEmptyShield(IReadOnlyDictionary<uint, int>? stats) =>
            stats is not null && (stats.GetValueOrDefault(Stat.UnholyMightWhileYouHaveNoEnergyShield) > 0
                || stats.GetValueOrDefault(Stat.DamagePlusPctWhenCurrentlyHasNoEnergyShield) != 0);
        bool watchEmptyShield = NeedsEmptyShield(golem.Gear) || NeedsEmptyShield(NecromanticShieldStats(player, playerStats));
        bool shieldWasEmpty = golem.Shield == 0;
        if (watchEmptyShield) hash.Add(shieldWasEmpty);
        hash.Add(OwnerMaximumPowerCharges(playerStats));
        if (golem.ChargesFollowOwner || GolemStat(playerStats, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0)
            foreach (var (stat, value) in ChargeMaxima.Compute(key => GolemStat(playerStats, key))) hash.Add((stat, value));
        if (golem.CombatCharges is { } charges)
        {
            hash.Add(charges.Held(ChargeType.Endurance));
            hash.Add(charges.Held(ChargeType.Frenzy));
            hash.Add(charges.Held(ChargeType.Power));
        }
        int inheritedCoefficient = GolemStat(playerStats, Stat.MinionsGainXPercentOfYourResistances);
        GolemOwnerResistances? ownerResistances = inheritedCoefficient == 0 ? null : GolemOwnerResistancesFor(player);
        if (ownerResistances is { } resistanceHash) hash.Add(resistanceHash);
        hash.Add(HashStatMap(golem.Own));
        hash.Add(HashStatMap(golem.Auras));
        hash.Add(HashStatMap(golem.Utility));
        if (HasAttributeEquipment(golem)
            && GolemStat(golem.Gear, Stat.MeleePhysicalDamagePlusPctPer10StrengthWhileFortified) != 0)
            hash.Add(GuardianFortified(player, golem, now));
        hash.Add(HashStatMap(golem.Gear));
        int input = hash.ToHashCode();
        void StoreFastCache()
        {
            fast.Frame = area.Frame;
            fast.Now = now;
            fast.InputHash = golem.InputHash;
            fast.StatVersion = statVersion;
            fast.PlayerStatsRef = playerStats;
            fast.MonstersVersion = area.MonstersVersion;
            fast.MotionRevision = area.MonsterMotionRevision;
            fast.OwnerBuffVersion = fast.OwnerBuffRows!.Version;
            fast.MinionBuffVersion = fast.MinionBuffRows!.Version;
            fast.OwnerAurasCount = player.Auras.Count;
            fast.OwnerAurasHash = ownerAurasHash;
            fast.SharedAurasCount = player.SharedAuras.Count;
            fast.SharedAurasHash = sharedAurasHash;
            fast.PeerCount = peerCount;
            fast.StatBuffsRevision = MinionStatBuffSets.TryGetValue(golem, out var sbAfter) ? sbAfter.Revision : -1;
            fast.Life = mBody.Life; fast.MaxLife = mBody.MaxLife;
            fast.Shield = golem.Shield; fast.Dead = mBody.Dead; fast.Level = mBody.Level;
            fast.OwnerLife = player.PlayerLife; fast.InTown = inTownNow;
            fast.MinionMoving = minionMoving;
            fast.ChargesFollowOwner = golem.ChargesFollowOwner;
            fast.Endurance = golem.CombatCharges?.Held(ChargeType.Endurance) ?? 0;
            fast.Frenzy = golem.CombatCharges?.Held(ChargeType.Frenzy) ?? 0;
            fast.Power = golem.CombatCharges?.Held(ChargeType.Power) ?? 0;
            fast.BlockedAt = golem.BlockedAt;
            fast.SuppressedAt = golem.SuppressedAt;
            fast.LastDevouredCorpseAt = golem.LastDevouredCorpseAt;
            fast.RaisedAdrenalineUntil = golem.RaisedAdrenalineUntil;
            fast.UnholyMightUntil = golem.UnholyMightUntil;
            fast.SummonedAt = golem.SummonedAt;
            fast.FreshMeatUntil = golem.FreshMeatUntil;
            fast.LastShockedEnemyAt = golem.LastShockedEnemyAt;
            fast.OwnRef = golem.Own; fast.OwnCount = golem.Own.Count;
            fast.GearRef = golem.Gear; fast.GearCount = golem.Gear.Count;
            fast.UtilityRef = golem.Utility; fast.UtilityCount = golem.Utility.Count;
            fast.AurasRef = golem.Auras;
            fast.RetainedRef = golem.RetainedSkillStats;
            fast.SkeletonWeaponRef = golem.SkeletonWeapon;
            fast.VarietyRef = mBody.Variety;
            fast.ModsRef = mBody.Mods;
            fast.EffectsRef = mBody.Effects;
            fast.InheritedModsRef = golem.InheritedMods;
            fast.DefinitionRef = golem.Definition;
            fast.EquipCount = golem.Equipment.Count;
            fast.OwnerCell = ownerCell; fast.MinionCell = minionCell;
            fast.LoyalFew = loyalFew;
        }
        if (input == golem.InputHash)
        {
            StoreFastCache();
            return;
        }
        golem.InputHash = input;
        golem.Player = new(playerStats);
        var m = golem.Monster;
        int previousCorpse = m.Effects[Stat.IsUsableAsCorpseWhenAlive];
        int previousStrength = m.Effects[Stat.Strength];
        int previousScale = m.Effects.ActorScalePct;
        var mods = GolemModifiers(player, golem, playerStats, now, ownerResistances);
        m.Mods = mods;
        if (previousCorpse != mods.Effects[Stat.IsUsableAsCorpseWhenAlive])
            SetStats(player, golem.Id, [(Stat.IsUsableAsCorpseWhenAlive, mods.Effects[Stat.IsUsableAsCorpseWhenAlive])]);
        if (previousStrength != mods.Effects[Stat.Strength])
            SetStats(player, golem.Id, [(Stat.Strength, mods.Effects[Stat.Strength])]);
        int currentScale = mods.Effects.ActorScalePct;
        if (previousScale != currentScale)
        {
            SetStats(player, golem.Id, [(Stat.ActorScalePlusPct, currentScale)]);
            if (player.MinionOrigins.TryGetValue(golem.Id, out var scaleOrigin))
                player.MinionOrigins[golem.Id] = scaleOrigin with
                {
                    Object = SyncOriginStat(scaleOrigin.Object, Stat.ActorScalePlusPct, currentScale, keep: currentScale != 0),
                };
        }
        var pools = GolemPools.Calculate(Monsters, m.Variety!, m.Level, golem, playerStats, mods.Effects);
        if (pools.Fatal)
        {
            m.MaxLife = 1; m.Life = 1;
            golem.ShieldPool.SetMaximum(0);
            golem.ShieldPool.Empty();
            golem.Abilities = []; golem.Skills = [];
            golem.OwnerBuff.Clear();
            foreach (var hazard in golem.Hazards)
                if (hazard.Object is uint art) player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(art), null, WorldId: art, RemovesObject: true));
            golem.Hazards.Clear(); golem.Pulses.Clear();
            PublishEnergyShieldLocked(player, golem);
            SetStats(player, golem.Id, [(Stat.MaximumLife, 1)]);
            GolemDieLocked(player, golem, now, canReform: false);
            if (player.MinionOrigins.TryGetValue(golem.Id, out var fatalOrigin))
                player.MinionOrigins[golem.Id] = fatalOrigin with
                {
                    Object = SyncLifeMaximum(fatalOrigin.Object, m, 1) with { Skills = [] },
                };
            return;
        }

        uint maximum = pools.MaximumLife;
        uint nextLife = (uint)Math.Clamp(m.Life, 1, maximum);
        bool maximumChanged = maximum != m.MaxLife;
        bool lifeChanged = nextLife != m.Life;
        m.MaxLife = maximum; m.Life = nextLife;
        if (maximumChanged)
            SetStats(player, golem.Id, [(Stat.MaximumLife, (int)maximum)]);
        if (maximumChanged || lifeChanged)
            player.Minions.OutputQueue.Add(new([], "golem life", golem.Id, m, PlayerMinions.OutputKind.Life));
        if (player.MinionOrigins.TryGetValue(golem.Id, out var origin))
            player.MinionOrigins[golem.Id] = origin with { Object = SyncLifeMaximum(origin.Object, m, maximum) };
        golem.ShieldPool.SetMaximum(NativeEnergyShield(pools.MaximumEnergyShield));
        if (watchEmptyShield && shieldWasEmpty != (golem.Shield == 0))
            m.Mods = GolemModifiers(player, golem, playerStats, now, ownerResistances);
        PublishEnergyShieldLocked(player, golem);
        if (!golem.Definition.Kind.StartsWith("Skitter", StringComparison.Ordinal))
        {
            golem.Abilities = GolemAbilities(player, m.Variety!, m.Level, golem, playerStats, now, ownerResistances);
            golem.Skills = GolemNativeSkills(player, m.Level, golem.Abilities);
            PublishedMinionSkillSignatures.Remove(golem);
            player.Minions.OutputQueue.Add(new(InstanceEntities.PlayerSkillsChange(golem.Id, golem.Skills, []), "golem abilities updated", golem.Id, m, WorldId: golem.Id));
        }
        int publishedMovement = m.Mods.Effects.MovementPct;
        if (GolemActionClocks.TryGetValue(golem, out var activeClock) && activeClock.Charge is { } activeCharge)
            publishedMovement += GolemStat(activeCharge.Ability.Stats, MonsterSkills.ChargeStat);
        if (!m.MaimedMovementShown || m.Mods.Effects[Stat.ActiveSkillMinionMovementVelocityPlusPctFinal] == 0)
            SetStats(player, golem.Id, [(Stat.MovementVelocityPlusPct,
                MonsterClientMovementPct(m.Mods.Effects, publishedMovement))]);
        if (player.MinionOrigins.TryGetValue(golem.Id, out origin))
            player.MinionOrigins[golem.Id] = origin with { Object = origin.Object with { Skills = golem.Skills } };
        StoreFastCache();
    }

    static MonsterObject SyncLifeMaximum(MonsterObject origin, SpawnedMonster monster, uint maximum)
    {
        int baseLife = monster.Variety is { } variety ? Monsters.BaseLife(variety, monster.Level) ?? 100 : 100;
        return SyncOriginStat(origin, Stat.MaximumLife, (int)maximum, keep: maximum != baseLife) with { Life = maximum };
    }

    static MonsterObject SyncOriginStat(MonsterObject origin, uint statKey, int value, bool keep)
    {
        IReadOnlyList<(uint Key, int Value)>? stats = origin.Stats;
        if (keep)
            stats = [.. (stats ?? []).Where(stat => stat.Key != statKey), (statKey, value)];
        else if (stats is not null)
        {
            var rebuilt = stats.Where(stat => stat.Key != statKey).ToList();
            stats = rebuilt.Count == 0 ? null : rebuilt;
        }
        return origin with { Stats = stats };
    }
}

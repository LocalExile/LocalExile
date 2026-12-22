using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static void RecoverOnReachingLowLifeLocked(Player player, uint previousLife, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.ChancePctToReturnToFullLifeOnReachingLowLife);
        if (chance <= 0 || player.PlayerLife == 0 || player.PlayerLife >= previousLife) return;
        int threshold = LowLifeThresholdPct(stats);
        if (LowLife.Is(previousLife, player.PlayerMaxLife, threshold)
            || !LowLife.Is(player.PlayerLife, player.PlayerMaxLife, threshold)
            || LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)
            || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return;
        double carry = 0;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, player.PlayerMaxLife, ref carry,
            ceilingPct: PetrifiedBlood.RecoveryCeilingPct(stats.GetValueOrDefault));
        TrimLeechLocked(player);
    }

    // source: the monster that dealt the hit back (reflect, thorns, impale); null for the player's own self-damage.
    internal static void ApplySelfHitLocked(Player player, DamagePacket hit, double now, bool reflectedPhysical = false,
        bool reflectedElemental = false, SpawnedMonster? source = null)
    {
        var stats = PlayerStatValues(player);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        if (player.Immune || Get(Stat.BaseCannotBeDamaged) != 0) return;
        if (reflectedElemental && (Get(Stat.ImmuneToReflectedDamage) != 0
            || Get(Stat.CannotTakeReflectedElementalDamage) != 0
            || Get(Stat.VirtualCannotTakeReflectedElementalDamage) != 0
            || Get(Stat.MapPlayersCannotTakeReflectedDamage) != 0
            || (MapModsOf(player)?.Get(Stat.MapPlayersCannotTakeReflectedDamage) ?? 0) != 0))
            return;

        if (reflectedPhysical && (Get(Stat.ImmuneToReflectedDamage) != 0
            || Get(Stat.CannotTakeReflectedPhysicalDamage) != 0
            || Get(Stat.VirtualCannotTakeReflectedPhysicalDamage) != 0
            || Get(Stat.MapPlayersCannotTakeReflectedDamage) != 0
            || (MapModsOf(player)?.Get(Stat.MapPlayersCannotTakeReflectedDamage) ?? 0) != 0))
            return;
        using var defenceTime = FortificationOf(player).Capture(now);
        var shifted = PlayerDamageTaken.Shift(hit, Get);
        var immune = PlayerImmunities(player, stats);
        bool ArmourRelevant(DamageType type, DamageRange range) =>
            range.Min > 0 && !immune.Contains(type) && PlayerHitMitigation.ArmourPercent(player.Pools, type, Get) > 0;
        bool nonPhysicalArmour = shifted.Components.Any(c => c.Type != DamageType.Physical && ArmourRelevant(c.Type, c.Range));
        bool usesArmour = nonPhysicalArmour || ArmourRelevant(DamageType.Physical, shifted[DamageType.Physical]);
        var armour = IncomingArmourLocked(player, usesArmour, player.RecentEnemyHits.Count(now), stats,
            nonPhysicalRelevant: nonPhysicalArmour);
        bool reflected = reflectedPhysical || reflectedElemental;
        long reflectedCommon = reflected ? (long)Get(Stat.ReflectDamageTakenPlusPct)
            + Get(Stat.ReflectDamageTakenAndMinionReflectDamageTakenPlusPct) : 0;
        long reflectedPhys = reflected ? (long)Get(Stat.PhysicalReflectDamageTakenPlusPct)
            + Get(Stat.PhysicalReflectDamageTakenAndMinionPhysicalReflectDamageTakenPlusPct) : 0;
        long reflectedElem = reflected ? (long)Get(Stat.ElementalReflectDamageTakenPlusPct)
            + Get(Stat.ElementalReflectDamageTakenAndMinionElementalReflectDamageTakenPlusPct) : 0;
        double hitMore = InfusedChannellingHitFactor(player, now)
            * (Get(Stat.KeystoneAbyssSearching) != 0 ? 1.15 : 1);
        var taken = shifted.Select((type, range) =>
        {
            int resisted = type == DamageType.Physical
                || type == DamageType.Lightning && Get(Stat.LightningResistanceDoesNotApplyToLightingDamage) != 0
                ? (int)range.Min
                : DamageModel.Mitigate((int)range.Min,
                    type == DamageType.Chaos && Get(Stat.ZeroChaosResistance) != 0 ? 0 : Resistance(player, type),
                    MaxResistance(player, type));
            int reflectedTaken = ActorScale.Saturate(reflectedCommon + (type == DamageType.Physical
                ? reflectedPhys : DamageTypes.IsElemental(type) ? reflectedElem : 0));
            int damage = immune.Contains(type) ? 0 : FortificationDamageTaken(player,
                TakenAfterResistance(player, type, resisted, armour.ArmourFor(type), stats,
                    attack: false, ranged: false, spell: false, additionalIncreased: reflectedTaken,
                    hitMore: hitMore * ReservationTypedHitTakenFactor(player, type, now)));

            return new(damage, damage);
        });
        taken = ReplaceElementalDamageWithHealing(player, taken, Get);
        RecoupHitLocked(player, taken, now, stats);
        double preventedPhysical = shifted[DamageType.Physical].Min - taken[DamageType.Physical].Min;
        PreventedDamageOf(player).Add(now, preventedPhysical);
        RecordDivineShieldPreventedLocked(player, now, preventedPhysical, stats);
        if (!reflected) ConsumeGhostShroudOnHitLocked(player, now, stats);
        long lifeBefore = player.PlayerLife;
        int toLife = DamagePlayerHitFrom(player, (int)taken[DamageType.Physical].Min,
            ActorScale.Saturate((long)(taken.MaxTotal - taken[DamageType.Physical].Min - taken[DamageType.Chaos].Min)),
            (int)taken[DamageType.Chaos].Min, now, stats, taken, attacker: 0, enemyHit: false,
            reportHit: lifeBefore > 0 && GameEvents.SelfHitTaken.Any, out var report);
        player.PlayerLife = (uint)Math.Max(0, lifeBefore - toLife);
        TrimLeechLocked(player);
        if (taken.MaxTotal > 0 && player.PlayerLife > 0)
            LeechOnHitTakenLocked(player, (int)Math.Min(int.MaxValue, Math.Round(taken.MaxTotal)), now, stats);
        RecordIncomingHitLocked(player, stats, now, spell: false, blocked: false, suppressed: false,
            lifeDamage: toLife, damaged: taken.MaxTotal > 0, enemy: false, fireDamage: (int)taken[DamageType.Fire].Min);
        if (taken.MaxTotal > 0) LoseGaleForceOnHitLocked(player, now, stats);
        RecentHitLifeLossOnHitLocked(player, now);
        UnhingedHitRecoveryLocked(player, now, stats);
        RecoverOnReachingLowLifeLocked(player, (uint)lifeBefore, stats);
        if (report.Taken is { } hitTaken)
            GameEvents.RunSelfHitTaken(new(player, source, shifted, hitTaken, report.Damage, reflected, now));
        if (player.PlayerLife == 0) { ClearIncomingHitTriggers(player); player.InvalidateIncomingHits(); ClearWardBreakOnDeath(player); }
        RecordHardcoreDeath(player);
    }

    const int MaxImmediateSelfHitDepth = 16;
    [ThreadStatic] static int ImmediateSelfHitDepth;

    static void ApplyImmediateSelfHitLocked(Player player, DamagePacket hit, double now, string deathReason,
        bool reflectedPhysical = false, bool reflectedElemental = false, SpawnedMonster? source = null)
    {
        if (player.PlayerLife == 0 || hit.MaxTotal <= 0 || ImmediateSelfHitDepth >= MaxImmediateSelfHitDepth) return;
        using var mutation = ProjectileMutation(player, advance: false);
        if (player.PlayerLife == 0) return;
        ImmediateSelfHitDepth++;
        try
        {
            uint lifeBefore = player.PlayerLife;
            ApplySelfHitLocked(player, hit, now, reflectedPhysical, reflectedElemental, source);
            if (!CurrentGameWork) return;
            var session = ProjectilesFor(player);
            if (lifeBefore > 0 && player.PlayerLife == 0)
            {
                int deathEpoch = player.IncomingHitEpoch;
                session.Enqueue(() => PlayerDiedAtEpoch(player, deathReason, deathEpoch));
                return;
            }
            player.Frames.Area?.Life.Changed(player);
            if (player.Frames.Area is null)
                session.World(player.Id, PlayerLifeUpdate(player), deathReason);
            ReleaseDamageTakenTriggers(player, session);
        }
        finally { ImmediateSelfHitDepth--; }
    }

    // The converted part is recovery of Life. It does not pass through Guard, Ward, Energy Shield or recoup.
    static DamagePacket ReplaceElementalDamageWithHealing(Player player, DamagePacket incoming, Func<uint, int> stat)
    {
        if (stat(Stat.BaseElementalDamageHeals) == 0) return incoming;
        int healing = ActorScale.Saturate((long)(incoming[DamageType.Fire].Min
            + incoming[DamageType.Cold].Min + incoming[DamageType.Lightning].Min));
        RecoverElementalDamageAsLife(player, healing, stat);
        return incoming.Select((type, damage) => DamageTypes.IsElemental(type) ? default : damage);
    }

    static bool ConvertsElementalDamageToHealing(DamageType type, Func<uint, int> stat) =>
        DamageTypes.IsElemental(type) && stat(Stat.BaseElementalDamageHeals) != 0;

    static bool RecoverElementalDamageAsLife(Player player, int amount, Func<uint, int> stat)
    {
        if (amount <= 0 || player.PlayerLife == 0 || player.Immune || stat(Stat.BaseCannotBeDamaged) != 0
            || LifeRecovery.NonLeechBlocked(stat)) return false;
        uint before = player.PlayerLife;
        double carry = 0;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, amount, ref carry, minimum: 1,
            ceilingPct: PetrifiedBlood.RecoveryCeilingPct(stat));
        return player.PlayerLife > before;
    }

    static double LifeFlaskOverTimeTakenFactor(int pct) => Math.Max(0, 1 + pct / 100d);

    static double PlayerLifeFlaskOverTimeTakenFactor(Player player, Func<uint, int> stat)
    {
        int pct = stat(Stat.DamageTakenOverTimePlusPctFinalDuringLifeFlaskEffect);
        return pct != 0 && player.FlaskEffects.CategoriesAt(AreaTime(player)).Life ? LifeFlaskOverTimeTakenFactor(pct) : 1;
    }

    internal static double PlayerFinalOverTimeTakenFactor(Player player, Func<uint, int> stat, bool lifeFlaskActive) =>
        IncomingResourceDefences.FinalOverTimeTakenFactor(player.Pools, stat) * (lifeFlaskActive
            ? LifeFlaskOverTimeTakenFactor(stat(Stat.DamageTakenOverTimePlusPctFinalDuringLifeFlaskEffect)) : 1);

    static int PlayerTakenOverTime(Player player, double damage, Func<uint, int> stat, ref double carry,
        int lessPct = 0, int typedIncreasedPct = 0, int reductionPct = 0, int finalTakenPct = 0)
    {
        if (damage > 0) damage *= PlayerLifeFlaskOverTimeTakenFactor(player, stat);
        return IncomingResourceDefences.TakenOverTime(damage, stat, ref carry, lessPct, typedIncreasedPct,
            reductionPct, finalTakenPct);
    }

    internal static int DamagePlayerNonChaosOverTime(Player player, DamageType type, int damage, double now, Func<uint, int> stat) =>
        DamagePlayerNonChaosOverTime(player, type, damage, now, stat, ref player.NonChaosDotBypassCarry);

    static int DamagePlayerNonChaosOverTime(Player player, DamageType type, int damage, double now, Func<uint, int> stat,
        ref double bypassCarry, double[]? observationWeights = null, DotShares observation = DotShares.ShiftedPhysical,
        bool reportDamage = true)
    {
        if (damage <= 0 || player.Immune) return 0;
        if (!ConvertsElementalDamageToHealing(type, stat))
        {
            RecordLunarisAspectDamageOverTime(player, type, now);
            if (reportDamage)
            {
                if (observationWeights is null) GameEvents.RunPlayerDamageOverTime(player, type, damage, now);
                else ReportShiftedDot(player, observation, observationWeights, type, damage, now);
            }
            int bypass = stat(Stat.KeystoneDivineFlesh) != 0
                ? 100 : ActorScale.Saturate((long)stat(IncomingResourceDefences.BypassStat)
                + (type == DamageType.Physical ? stat(Stat.PctPhysicalDamageBypassesEnergyShield) : 0));
            bool protectsMana = stat(Stat.KeystoneDivineFlesh) == 0
                && (stat(Stat.VirtualEnergyShieldProtectsMana) != 0 || stat(Stat.KeystoneEldritchBattery) != 0);
            player.EnergyShield.ProtectsMana = protectsMana;
            uint shieldBefore = player.EnergyShield.Current, manaBefore = player.PlayerMana;
            int remaining = IncomingResourceDefences.DamageOverTime(player.EnergyShield, damage,
                protectsMana ? 100 : bypass, now, ref bypassCarry);
            int lifeLost = DamageManaBeforeLifeOverTime(player, type, remaining, now, stat, protectsMana,
                ref player.NonChaosDotManaCarry, shieldBypassPct: Math.Clamp(bypass, 0, 100));
            if (player.EnergyShield.Current < shieldBefore)
                player.Frames.Area?.Life.ChangedEnergyShield(player, InstanceProtocol.LifeReasonDegen);
            if (player.PlayerMana < manaBefore)
                player.Frames.Area?.Life.ChangedMana(player, InstanceProtocol.LifeReasonDegen);
            if (lifeLost > 0)
                player.Frames.Area?.Life.LosingLife(player, InstanceProtocol.LifeReasonDegen);
            if (!protectsMana && lifeLost > 0) player.EnergyShield.Interrupt(now);
            return lifeLost;
        }
        RecoverElementalDamageAsLife(player, damage, stat);
        return 0;
    }

    public static bool ChaosDamageBypassesEnergyShield(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        return Get(Stat.ChaosDamageDoesNotBypassEnergyShield) == 0
            && Get(Stat.VirtualChaosDamageDoesNotBypassEnergyShield) == 0
            && Get(Stat.BaseChaosDamageDamagesEnergyShieldPct) + Get(Stat.ChaosDamageDamagesEnergyShieldPct) < 100
            && !(Get(Stat.ChaosDamageDoesNotBypassEnergyShieldWhileNotLowLife) != 0
                && (ulong)player.PlayerLife * 100 > (ulong)player.PlayerMaxLife * (uint)LowLifeThresholdPct(stats))
            && !(Get(Stat.ChaosDamageDoesNotBypassEnergyShieldWhileNotLowMana) != 0
                && (player.Pools.Mana == 0 || (ulong)player.PlayerMana * 2 > player.Pools.Mana));
    }

    /// <summary>Percentage of Chaos damage that bypasses Energy Shield (0..100). Full non-bypass stats return 0;
    /// partial EnergyShield5 Mastery (<c>base_chaos_damage_damages_energy_shield_% = 30</c>) returns 70.</summary>
    public static int ChaosEnergyShieldBypassPct(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        if (!ChaosDamageBypassesEnergyShield(player, stats)) return 0;
        int protectedPct = Math.Max(0, stats.GetValueOrDefault(Stat.BaseChaosDamageDamagesEnergyShieldPct)
            + stats.GetValueOrDefault(Stat.ChaosDamageDamagesEnergyShieldPct));
        return Math.Clamp(100 - protectedPct, 0, 100);
    }

    // Accepted, mitigated hit components: Ward once, typed ES, then defensive Mana (PlayerDamageTaken). types: the hit's
    // damage by type (only its proportions count).
    public static int DamagePlayerHitTyped(Player player, int physical, int other, int chaos, double at,
        IReadOnlyDictionary<uint, int> playerStats, GameServer.Core.World.DamagePacket types) =>
        DamagePlayerHitFrom(player, physical, other, chaos, at, playerStats, types, attacker: 0, enemyHit: false,
            reportHit: false, out _);

    static int DamagePlayerHitFrom(Player player, int physical, int other, int chaos, double at,
        IReadOnlyDictionary<uint, int> playerStats, DamagePacket types, uint attacker, bool enemyHit, bool reportHit,
        out (DamagePacket? Taken, int Damage, double LifeLeech, int PhysicalBeforeResources) report, bool lifeAndShieldRecoup = false,
        bool recoupSuppressed = false, bool blocked = false, bool recoupCritical = false)
    {
        report = (reportHit ? DamagePacket.Empty : null, 0, 0, 0);
        uint lifeBefore = player.PlayerLife;
        if (player.Immune) return 0;
        // "You cannot be Damaged or Killed": base_cannot_be_damaged (BuffDefinitions 261 shrine_godmode, the Divine
        // shrine's 20 s). It is the buff's own stat rather than a shrine-specific flag, so anything else that grants it
        // protects the player the same way.
        if (Stat.BaseCannotBeDamaged is var cannotBeDamaged
            && playerStats.GetValueOrDefault(cannotBeDamaged) > 0) return 0;
        var state = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, state) || player.LeavingArea)
        {
            report = default; // The hit is dropped, not taken: there is nothing to report.
            return 0;
        }
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        int less = IncomingResourceDefences.LessTakenPct(player.Pools, Get);
        physical = IncomingResourceDefences.Taken(physical, Get, less);
        other = IncomingResourceDefences.Taken(other, Get, less);
        chaos = IncomingResourceDefences.Taken(chaos, Get, less);
        // Doppelgänger Guise's sane conditional final is component-specific and follows ordinary increased Damage Taken.
        // Apply it before every resource pool so it is not repeated between mitigation and allocation.
        physical = ApplyUnhingedTaken(physical, DamageType.Physical, Get);
        if (physical > 0 && player.EnergyShield.Full
            && Get(Stat.PassiveMasteryPhysicalDamageTakenPlusPctFinalWhileOnFullEnergyShield) is int fullShield and not 0)
            physical = ActorScale.Saturate((long)Math.Round(physical * Math.Max(0, 100d + fullShield) / 100d));
        chaos = ApplyUnhingedTaken(chaos, DamageType.Chaos, Get);
        if (Get(Stat.AlternateAscendancyDamageTakenWhenHitPlusPctFinal) is int hitFinal and not 0)
        {
            double factor = Math.Max(0, 1 + hitFinal / 100d);
            physical = (int)Math.Min(int.MaxValue, physical * factor);
            other = (int)Math.Min(int.MaxValue, other * factor);
            chaos = (int)Math.Min(int.MaxValue, chaos * factor);
        }
        (physical, other) = ApplyLunarisAspectMitigation(player, physical, other, at);
        (physical, other, chaos) = MitigateTriggeredGuardHit(player, physical, other, chaos, at);
        (physical, other, chaos) = VaalArcticArmourHit(player, physical, other, chaos, at);
        if (reportHit)
        {
            var taken = RemainingNonChaosDamageTypes(types, physical, other);
            report.Taken = chaos > 0 ? taken.Add(DamageType.Chaos, new(chaos, chaos)) : taken;
        }
        // Redirect the mitigated non-chaos and chaos hit before Aegis, Guard absorption, Ward, ES and Life, retaining
        // the physical share.
        int nonChaos = (int)Math.Min(int.MaxValue, (long)physical + other);
        var kept = TotemsTakeHitLocked(player, nonChaos, chaos, at, playerStats);
        physical = nonChaos == 0 ? 0 : (int)((long)physical * kept.NonChaos / nonChaos);
        other = kept.NonChaos - physical;
        chaos = kept.Chaos;
        // Spectre diversion precedes Aegis and guard absorption.
        int beforeSpectres = (int)Math.Min(int.MaxValue, (long)physical + other + chaos);
        int spectreShare = SpectresTakeOwnerHitLocked(player, beforeSpectres, at, playerStats);
        if (spectreShare > 0)
        {
            long remaining = beforeSpectres - spectreShare;
            int keptNonChaos = (int)(((long)physical + other) * remaining / beforeSpectres);
            physical = (int)(physical * remaining / beforeSpectres);
            other = keptNonChaos - physical;
            chaos = (int)remaining - keptNonChaos;
        }
        if (lifeAndShieldRecoup)
        {
            var recoup = RemainingNonChaosDamageTypes(types, physical, other);
            if (chaos > 0) recoup = recoup.Add(DamageType.Chaos, new(chaos, chaos));
            RecoupHitLocked(player, recoup, at, playerStats, recoupSuppressed, recoupCritical);
        }
        if (enemyHit && physical > 0) RecoverShieldOnPhysicalHitLocked(player, Get, at);
        // Recoup counts the mitigated hit damage before Aegis, guard absorption, Ward and Energy Shield absorb any of it.
        int recoupable = beforeSpectres - spectreShare;
        // Physical, item Elemental, & Primal Aegis follow mitigation and totem redirection. Path of Exile's damage
        // order puts an Aegis before Ward; only the Aegis overflow reaches Ward, ES, Mana and Life.
        physical = PhysicalAegisDamage(player, physical, at);
        other = ElementalItemAegisDamage(player, other, ref types, at);
        other = PrimalAegisDamage(player, other, at);
        (physical, other, chaos) = AbsorbTriggeredGuardHit(player, physical, other, chaos, at);
        int total = (int)Math.Min(int.MaxValue, (long)physical + other + chaos);
        int diverted = enemyHit ? DarkEffigyTakeOwnerHitLocked(player, total, at) : 0;
        diverted += MinionsTakeOwnerHitLocked(player, total - diverted, at, playerStats);
        diverted += RadiantSentinelTakeOwnerHitLocked(player, total - diverted, at, playerStats);
        if (diverted > 0)
        {
            long keptTotal = total - diverted;
            int keptNonChaos = (int)(((long)physical + other) * keptTotal / total);
            physical = (int)(physical * keptTotal / total);
            other = keptNonChaos - physical;
            chaos = (int)keptTotal - keptNonChaos;
        }
        recoupable -= diverted;
        TriggerGlimpseOfEternityWhenHitLocked(player, at, attacker);
        RecordIncomingHitTriggers(player, (int)Math.Min(int.MaxValue, (long)physical + other + chaos), at, stunned: false, attacker: attacker);
        (physical, other, chaos) = AbsorbPlayerWard(player, physical, other, chaos, at, playerStats, attacker);
        if (Get(Stat.DamageRemovedFromMarkedTargetBeforeLifeOrEsPct) is > 0 and var markPct)
        {
            long pending = (long)physical + other + chaos;
            int markShare = (int)Math.Min(int.MaxValue, pending * Math.Min(100, markPct) / 100);
            int shared = ShareHitWithMarkedTargetLocked(player, markShare, at);
            if (shared > 0)
            {
                int physicalShare = (int)((long)physical * shared / pending);
                int nonChaosShare = (int)(((long)physical + other) * shared / pending);
                physical -= physicalShare;
                other -= nonChaosShare - physicalShare;
                chaos -= shared - nonChaosShare;
                recoupable = Math.Max(0, recoupable - shared);
            }
        }
        (physical, other, chaos) = InterceptSoulLinkHit(player, physical, other, chaos, at);
        report.PhysicalBeforeResources = physical;
        CrabPhysicalHitLocked(player, physical, at, playerStats);
        if (HasSacrificeOfBlood(Get)) AbsorbBloodBarrier(player, ref physical, ref other, ref chaos);
        bool divineFlesh = Get(Stat.KeystoneDivineFlesh) != 0;
        bool protectsMana = !divineFlesh
            && (Get(Stat.VirtualEnergyShieldProtectsMana) != 0 || Get(Stat.KeystoneEldritchBattery) != 0);
        player.EnergyShield.ProtectsMana = protectsMana;
        int? forcedBypass = divineFlesh ? 100
            : Get(Stat.DamageFromHitsAlwaysAndOnlyBypassesEnergyShieldWhenNotBlocked) != 0 ? (blocked ? 0 : 100)
            : null;
        int suppressedBypass = recoupSuppressed ? Get(Stat.SuppressedSpellDamageBypassEnergyShieldPct) : 0;
        int bypass = forcedBypass ?? BypassWithSuppression(Get(IncomingResourceDefences.BypassStat));
        int physicalBypass = forcedBypass ?? BypassWithSuppression(
            (long)Get(IncomingResourceDefences.BypassStat) + Get(Stat.PctPhysicalDamageBypassesEnergyShield));
        // Chaos bypasses Energy Shield by default, even when the shield protects Mana.
        int chaosBypass = forcedBypass ?? BypassWithSuppression(ChaosEnergyShieldBypassPct(player, playerStats));
        int BypassWithSuppression(long ordinary) => (int)Math.Clamp(ordinary + suppressedBypass, 0, 100);

        uint shieldBefore = player.EnergyShield.Current;
        int ThroughLifeShield(int damage, int share) => protectsMana ? damage : share == 100
            ? player.EnergyShield.Damage(damage, true, at)
            : IncomingResourceDefences.Damage(player.EnergyShield, damage, share, at);
        int physicalLife = ThroughLifeShield(physical, physicalBypass);
        int otherLife = ThroughLifeShield(other, bypass);
        int nonChaosLife = (int)Math.Min(int.MaxValue, (long)physicalLife + otherLife);
        int chaosLife = ThroughLifeShield(chaos, chaosBypass);
        var manaTypes = RemainingNonChaosDamageTypes(types, physicalLife, otherLife);
        int fromMana = PlayerDamageTaken.FromMana(nonChaosLife, chaosLife, manaTypes,
            protectsMana ? int.MaxValue : (int)player.PlayerMana, Get);
        int toMana = fromMana;
        if (protectsMana)
        {
            // The part that bypasses ES can only use Mana. Reserve its share before paying the shieldable share.
            int bypassPhysical = Bypassing(physicalLife, physicalBypass);
            int bypassOther = Bypassing(otherLife, bypass);
            var bypassTypes = RemainingNonChaosDamageTypes(types, bypassPhysical, bypassOther);
            int bypassShare = Math.Min(fromMana, PlayerDamageTaken.FromMana(
                (int)Math.Min(int.MaxValue, (long)bypassPhysical + bypassOther),
                Bypassing(chaosLife, chaosBypass), bypassTypes, int.MaxValue, Get));
            int bypassMana = Math.Min(bypassShare, (int)player.PlayerMana);
            if (bypassMana > 0) player.EnergyShield.Interrupt(at);
            int manaLeft = (int)player.PlayerMana - bypassMana;
            int shieldable = Math.Min(fromMana - bypassShare,
                (int)Math.Min(int.MaxValue, (long)manaLeft + player.EnergyShield.Current));
            toMana = bypassMana + player.EnergyShield.Damage(shieldable, false, at);
            fromMana = bypassMana + shieldable;
        }
        static int Bypassing(int damage, int percent) => (int)((long)damage * percent / 100);
        player.PlayerMana -= (uint)Math.Min(toMana, player.PlayerMana);
        var hitOrder = HitOrder(player, attacker == 0 ? player.Id : attacker);
        var order = new WorldOrder(hitOrder.Key, hitOrder.Life);
        if (player.EnergyShield.Current < shieldBefore)
            player.Frames.Area?.Life.ChangedEnergyShield(player, InstanceProtocol.LifeReasonHit, order);
        if (toMana > 0)
            player.Frames.Area?.Life.ChangedMana(player, InstanceProtocol.LifeReasonHit, order);
        if (ResourceEffectsCurrent(player, state))
        {
            int warcryRecoup = Get(Stat.WarcryDamageTakenGoesToManaPct);
            int manaRecoup = ActorScale.Saturate((long)Get(Stat.DamageTakenGoesToManaPct)
                + Get(Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct));
            if (warcryRecoup != 0 && player.RecentEvents.Happened(StatConditions.UsedWarcry, at))
                manaRecoup = ActorScale.Saturate((long)manaRecoup + warcryRecoup);
            state.Mana.Hit(at, recoupable, manaRecoup, ManaRecoupSeconds(Get), ManaRecoupRate(Get) * RecoupRecoveryFactor(Get));
            int delayedPct = Get(Stat.FourSecondsAfterBeingHitLoseLifeEqualToXPctOfHit);
            long delayed = recoupable * (long)delayedPct / 100;
            if (delayed > 0) state.DelayedHitLifeLoss.Enqueue((uint)Math.Min(uint.MaxValue, delayed), at + 4);
        }
        // Petrified Blood sees the life loss after Ward, Energy Shield and Mana: it protects Life, not the other pools.
        // Vaal Immortal Call's "you cannot die" holds that Life at 1 (wiki); the hit and its effects still land.
        int lifeDamage = PetrifiedBlood.PreventHitLifeLoss(player,
            (int)Math.Min(int.MaxValue, (long)nonChaosLife + chaosLife - fromMana), at,
            Get(Stat.LifeLossPctToPreventToLoseOverTime));
        lifeDamage = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, lifeDamage, at, playerStats);
        lifeDamage = VaalImmortalCallHitLife(player, lifeDamage, at);
        if (reportHit)
            report.Damage = ActorScale.Saturate(Math.Min((long)lifeBefore, lifeDamage)
                + Math.Max(0L, (long)shieldBefore - player.EnergyShield.Current));
        if (enemyHit && Get(Stat.LifeLeechOnDamageTakenPctPermyriad) is > 0 and var hitLeech)
        {
            long actual = Math.Min((long)lifeBefore, lifeDamage) + fromMana
                + Math.Max(0L, (long)shieldBefore - player.EnergyShield.Current)
                - (protectsMana ? fromMana - toMana : 0);
            report.LifeLeech = actual * (hitLeech / 10_000d);
        }
        if (lifeDamage > 0)
            player.Frames.Area?.Life.LosingLife(player, InstanceProtocol.LifeReasonHit, order);
        RecordRechargeLifeDamage(player, lifeDamage, at, playerStats);
        if (shieldBefore > 0 && player.EnergyShield.Current == 0 && lifeDamage < lifeBefore)
            GameEvents.RunPlayerHitEnergyShieldDepleted(player, at);
        // These modifiers require damage of the matching type, including damage absorbed by ES.
        // Resolve them after allocating this hit so its own Exposure cannot change its mitigation.
        if (lifeDamage < lifeBefore && (other > 0 || chaos > 0))
            DebuffsFromDamageTaken(player, playerStats, types, other, chaos);
        return lifeDamage;
    }

    static readonly uint[] ExposureWhenHitStats =
    [
        Stat.InflictedWithFireExposureOnTakingDamageFromFireDamageHitChancePct,
        Stat.InflictedWithColdExposureOnTakingDamageFromColdDamageHitChancePct,
        Stat.InflictedWithLightningExposureOnTakingDamageFromLightningDamageHitChancePct,
    ];

    static void DebuffsFromDamageTaken(Player player, IReadOnlyDictionary<uint, int> stats, DamagePacket types,
        int elemental, int chaos)
    {
        bool Roll(uint key) => stats.GetValueOrDefault(key) is > 0 and var chance
            && RandomRolls.Chance(chance, 100, player.IncomingHitRandom);
        var area = player.Area;
        int epoch = player.ProjectileEpoch;
        void QueueDebuff(ushort row, Dictionary<uint, int> debuffStats, double seconds)
        {
            if (player.Frames.Running)
            {
                _ = AreaFrames.Start(() => CurrentGameWork && !player.Closed && !player.LeavingArea
                    && player.PlayerLife > 0 && ReferenceEquals(player.Area, area) && player.ProjectileEpoch == epoch
                    ? AddPlayerDebuff(player, row, player.Id, debuffStats, seconds, endsOnDeath: true)
                    : Task.CompletedTask);
                return;
            }
            _ = AddPlayerDebuff(player, row, player.Id, debuffStats, seconds, endsOnDeath: true);
        }

        if (elemental > 0
            && (types[DamageType.Fire].Min > 0 || types[DamageType.Cold].Min > 0 || types[DamageType.Lightning].Min > 0))
        {
            int random = Roll(Stat.InflictedWithRandomExposureOnTakingDamageFromElementalHitChancePct)
                ? player.IncomingHitRandom.Next(ExposureTypes.Length) : -1;
            for (int i = 0; i < ExposureTypes.Length; i++)
            {
                if (i != random && (types[ExposureTypes[i]].Min <= 0 || !Roll(ExposureWhenHitStats[i]))) continue;
                uint resistance = i switch
                {
                    0 => Stat.BaseFireDamageResistancePct,
                    1 => Stat.BaseColdDamageResistancePct,
                    _ => Stat.BaseLightningDamageResistancePct,
                };
                QueueDebuff(ExposureBuffRows[i],
                    new Dictionary<uint, int> { [resistance] = DefaultExposure }, ExposureSeconds);
            }
        }
        if (chaos > 0 && Roll(Stat.InflictedWithWitherFor2SecondsOnTakingChaosDamageFromHitChancePct))
            QueueDebuff(WitheredBuffRow,
                new Dictionary<uint, int> { [Stat.ChaosDamageTakenPlusPct] = 6 }, 2);
    }

    static int ShareHitWithMarkedTargetLocked(Player player, int damage, double now)
    {
        if (damage <= 0 || ActiveMarkTarget(player, now) is not { Invulnerable: false } marked
            || marked.Effects[Stat.BaseCannotBeDamaged] > 0) return 0;
        uint before = marked.Life;
        bool stageStarts;
        using (new FloorDamageScope(FloorDamageSource.Direct(player)))
            (marked.Life, stageStarts) = TakeOwnerDamageLocked(player, marked, damage);
        if (marked.Kit.Count > 0) BossKits.TakeDamage(marked, (long)before - marked.Life);
        if (stageStarts) CommitBossStage(player, marked.ObjectId, marked, now);
        if (marked.Life == 0)
        {
            marked.LastHitBy = player;
            marked.Aggro = false;
            marked.Dead = true;
            CleanupDeadMonsterLocked(player.Area, marked.ObjectId, marked);
            CollectVaalSoulAtDeathLocked(player, marked);
            CommitAcceptedKillLocked(player, marked.ObjectId, marked, now, playerKill: true);
        }
        ReportMonsterHitLocked(player, marked.ObjectId, marked, damage, 0, 0, before, 0,
            critical: false, directPlayerHit: true, reflected: false, now);
        return (int)Math.Min(damage, Math.Max(0, (long)before - marked.Life));
    }

    /// <summary>Takes already-mitigated Chaos damage over time through Energy Shield (when not bypassed) and then from
    /// Mana before Life (<c>chaos_damage_%_taken_from_mana_before_life</c> and shared Mana-before-Life), returning
    /// the remaining Life loss.</summary>
    public static int DamagePlayerChaosOverTime(Player player, int chaosDamage, double at, IReadOnlyDictionary<uint, int> playerStats) =>
        DamagePlayerChaosOverTime(player, chaosDamage, at, playerStats, null);

    static int DamagePlayerChaosOverTime(Player player, int chaosDamage, double at, IReadOnlyDictionary<uint, int> playerStats,
        double[]? observationWeights, bool reportDamage = true, bool allowHealing = true)
    {
        if (chaosDamage <= 0) return 0;
        if (allowHealing && PlayerDamageTaken.TryHealChaosOverTime(player, chaosDamage, at, playerStats)) return 0;
        if (reportDamage)
        {
            if (observationWeights is null) GameEvents.RunPlayerDamageOverTime(player, DamageType.Chaos, chaosDamage, at);
            else ReportShiftedDot(player, DotShares.ShiftedChaos, observationWeights, DamageType.Chaos, chaosDamage, at);
        }
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        bool divineFlesh = Get(Stat.KeystoneDivineFlesh) != 0;
        bool protectsMana = !divineFlesh
            && (Get(Stat.VirtualEnergyShieldProtectsMana) != 0 || Get(Stat.KeystoneEldritchBattery) != 0);
        player.EnergyShield.ProtectsMana = protectsMana;
        int chaosBypass = divineFlesh ? 100 : ChaosEnergyShieldBypassPct(player, playerStats);
        uint shieldBefore = player.EnergyShield.Current, manaBefore = player.PlayerMana;
        int remaining = IncomingResourceDefences.DamageOverTime(player.EnergyShield, chaosDamage,
            protectsMana ? 100 : chaosBypass, at, ref player.ChaosDotBypassCarry);
        int lifeLost = DamageManaBeforeLifeOverTime(player, DamageType.Chaos, remaining, at, Get,
            protectsMana, ref player.ChaosDotManaCarry, shieldBypassPct: chaosBypass);
        if (player.EnergyShield.Current < shieldBefore)
            player.Frames.Area?.Life.ChangedEnergyShield(player, InstanceProtocol.LifeReasonDegen);
        if (player.PlayerMana < manaBefore)
            player.Frames.Area?.Life.ChangedMana(player, InstanceProtocol.LifeReasonDegen);
        if (lifeLost > 0)
            player.Frames.Area?.Life.LosingLife(player, InstanceProtocol.LifeReasonDegen);
        if (!protectsMana && lifeLost > 0) player.EnergyShield.Interrupt(at);
        return lifeLost;
    }

    static int DamageManaBeforeLifeOverTime(Player player, DamageType type, int remaining, double at,
        Func<uint, int> get, bool shieldProtectsMana, ref double carry, int shieldBypassPct = 0)
    {
        if (remaining <= 0) return 0;
        int manaPct = PlayerDamageTaken.ManaBeforeLifePct(type, get);
        if (manaPct <= 0)
        {
            carry = 0;
            return remaining;
        }
        int bypass = Math.Clamp(shieldBypassPct, 0, 100);
        bool esActive = shieldProtectsMana && bypass < 100;
        int manaPool = esActive
            ? (int)Math.Min(int.MaxValue, (long)player.PlayerMana + player.EnergyShield.Current)
            : (int)player.PlayerMana;
        int fromMana;
        if (manaPct >= 100)
        {
            carry = 0;
            fromMana = Math.Min(manaPool, remaining);
        }
        else
        {
            double share = remaining * (manaPct / 100.0) + carry;
            int desired = (int)Math.Floor(share + 1e-9);
            carry = share - desired;
            fromMana = Math.Clamp(desired, 0, manaPool);
        }
        if (fromMana > 0)
        {
            if (esActive && bypass == 0)
            {
                int toMana = player.EnergyShield.Damage(fromMana, false, at);
                player.PlayerMana -= (uint)Math.Min(toMana, player.PlayerMana);
            }
            else if (esActive)
            {
                int desiredEs = (int)Math.Floor(fromMana * (100 - bypass) / 100.0);
                int esRemainder = desiredEs > 0 ? player.EnergyShield.Damage(desiredEs, false, at) : 0;
                int toMana = (fromMana - desiredEs) + esRemainder;
                int manaSpent = (int)Math.Min(toMana, player.PlayerMana);
                player.PlayerMana -= (uint)manaSpent;
                // Partial bypass may cap mana spending if player has less Mana than the bypassed share.
                fromMana -= toMana - manaSpent;
                if (toMana > 0) player.EnergyShield.Interrupt(at);
            }
            else
            {
                if (player.EnergyShield.ProtectsMana)
                    player.EnergyShield.Interrupt(at);
                player.PlayerMana -= (uint)Math.Min(fromMana, player.PlayerMana);
            }
        }
        return remaining - fromMana;
    }

    static DamagePacket RemainingNonChaosDamageTypes(DamagePacket original, int physical, int elemental)
    {
        var result = GameServer.Core.World.DamagePacket.Empty;
        if (physical > 0)
            result = result.Add(GameServer.Core.World.DamageType.Physical,
                new GameServer.Core.World.DamageRange(physical, physical));
        if (elemental <= 0) return result;
        var components = original.Components.Where(c => c.Type is not (GameServer.Core.World.DamageType.Physical
            or GameServer.Core.World.DamageType.Chaos) && c.Range.Min > 0).ToArray();
        double total = components.Sum(c => c.Range.Min);
        if (total <= 0) return result;
        foreach (var (type, range) in components)
        {
            double amount = range.Min * elemental / total;
            result = result.Add(type, new GameServer.Core.World.DamageRange(amount, amount));
        }
        return result;
    }

    public static (int Physical, int Other, int Chaos) AbsorbPlayerWard(Player player,
        int physical, int other, int chaos, double now, IReadOnlyDictionary<uint, int> stats, uint attacker = 0)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int nonChaos = (int)Math.Min(int.MaxValue, (long)physical + other);
        int total = (int)Math.Min(int.MaxValue, (long)nonChaos + chaos);
        AdvanceWardLocked(player, now);
        int bypassBelowPct = Math.Clamp(Get(Stat.DamageTakenBypassesWardIfHitsDealLessThanPctOfWard), 0, 100);
        if (!player.Ward.Broken && player.Ward.Maximum > 0 && bypassBelowPct > 0
            && (long)total * 100 < (long)player.Ward.Maximum * bypassBelowPct)
            return (physical, other, chaos);
        bool wasBroken = player.Ward.Broken;
        uint wardBefore = player.Ward.Current;
        int WardStat(uint key)
        {
            int value = Get(key);
            if (key != Stat.WardDoesNotBreak || value != 0) return value;
            long chance = Get(Stat.WardPctChanceToNotBreak) + (Get(Stat.KeystoneMedvedsExchange) != 0 ? 60L : 0);
            return chance > 0 && RandomRolls.Chance((int)Math.Min(100, chance), 100, player.IncomingHitRandom) ? 1 : 0;
        }
        int remaining = player.Ward.Damage(total, now, WardStat);
        int absorbed = total - remaining;
        // Ordered absorption keeps chaos bypassing ES. The supported shared Ward bypass is applied per component.
        int bypass = Math.Clamp(Get(Stat.BaseDamageBypassWardPct), 0, 100);
        int nonChaosEligible = nonChaos - (int)((long)nonChaos * bypass / 100);
        int nonChaosAbsorbed = Math.Min(nonChaosEligible, absorbed);
        int physicalEligible = physical - (int)((long)physical * bypass / 100);
        int physicalAbsorbed = Math.Min(physicalEligible, nonChaosAbsorbed);
        if (!wasBroken && player.Ward.Broken)
            OnPlayerWardBrokenLocked(player, wardBefore, now, stats, attacker);
        return (physical - physicalAbsorbed, Math.Max(0, other - (nonChaosAbsorbed - physicalAbsorbed)),
            Math.Max(0, chaos - (absorbed - nonChaosAbsorbed)));
    }

    // Ghost Dance (BuffDefinitions[1277] ghost_dance_stacks): every 2 s gain 1 Ghost Shroud up to 3; when Hit, lose
    // 1 Ghost Shroud to recover Energy Shield equal to 3% of Evasion Rating (capped at Evasion Rating).
    public const ushort GhostShroudBuffRow = 1277;
    public const double GhostShroudIntervalSeconds = 2.0;
    public const int GhostShroudBaseMaxStacks = 3;
    public const int GhostShroudBaseRestoreEvasionPct = 3;

    sealed class GhostDanceState
    {
        public int Stacks;
        public int SentStacks;
        public double NextGainAt = double.PositiveInfinity;
    }

    static readonly Store<Player, GhostDanceState> GhostDanceStates = new();

    /// <summary>Current Ghost Shroud stack count on the player.</summary>
    public static int GhostShroudCount(Player player) =>
        GhostDanceStates.TryGetValue(player, out var state) ? state.Stacks : 0;

    static void SyncGhostShroudBuff(Player player, GhostDanceState state)
    {
        if (state.Stacks == state.SentStacks) return;
        state.SentStacks = state.Stacks;
        if (state.Stacks > 0)
            player.Area.Buffs.Set(player.Id, new(GhostShroudBuffRow, player.Id, Stacks: (ushort)state.Stacks));
        else
            player.Area.Buffs.Clear(player.Id, GhostShroudBuffRow, player.Id);
    }

    public static void AdvanceGhostDanceLocked(Player player, double now, Func<uint, int> get)
    {
        if (get(Stat.KeystoneGhostDance) == 0)
        {
            ClearGhostDance(player);
            return;
        }
        int maxStacks = Math.Max(0, GhostShroudBaseMaxStacks + get(Stat.GhostDanceMaxStacks));
        var state = GhostDanceStates.GetValue(player, static _ => new());
        if (state.Stacks > maxStacks) state.Stacks = maxStacks;
        if (state.Stacks < maxStacks)
        {
            if (!double.IsFinite(state.NextGainAt)) state.NextGainAt = now + GhostShroudIntervalSeconds;
            while (state.Stacks < maxStacks && now >= state.NextGainAt)
            {
                state.Stacks++;
                state.NextGainAt = state.Stacks < maxStacks ? state.NextGainAt + GhostShroudIntervalSeconds : double.PositiveInfinity;
            }
        }
        else
        {
            state.NextGainAt = double.PositiveInfinity;
        }
        SyncGhostShroudBuff(player, state);
    }

    /// <summary>Consumes 1 Ghost Shroud when Hit and recovers Energy Shield equal to 3% of Evasion Rating,
    /// never exceeding the Ghost Dance / Divine Shield recovery ceiling.</summary>
    public static double ConsumeGhostShroudOnHitLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.KeystoneGhostDance) == 0 || player.PlayerLife == 0) return 0;
        AdvanceGhostDanceLocked(player, now, Get);
        if (!GhostDanceStates.TryGetValue(player, out var state) || state.Stacks <= 0) return 0;
        int maxStacks = Math.Max(0, GhostShroudBaseMaxStacks + Get(Stat.GhostDanceMaxStacks));
        bool wasAtMax = state.Stacks >= maxStacks;
        state.Stacks--;
        if (wasAtMax || !double.IsFinite(state.NextGainAt))
            state.NextGainAt = now + GhostShroudIntervalSeconds;
        SyncGhostShroudBuff(player, state);
        if (ShieldRecoupBlocked(Get)) return 0;
        int evasion = PlayerEvasion(player, stats);
        int restorePct = Math.Max(0, GhostShroudBaseRestoreEvasionPct + Get(Stat.GhostDanceRestorePctEvasionAsEnergyShieldWhenHit));
        double amount = Math.Max(0, evasion) * (restorePct / 100.0)
            * Math.Max(0, 1 + Get(Stat.EnergyShieldRecoveryRatePlusPct) / 100.0)
            * PanelStats.MapRecoveryMultiplier(Get);
        if (amount <= 0) return 0;
        uint ceiling = EnergyShieldCapForKeystones(player,
            EnergyShieldRecoveryCeiling(player, PetrifiedBlood.RecoveryCeilingPct(Get)), stats);
        player.EnergyShield.Gain(amount, ceiling);
        return amount;
    }

    public static void ClearGhostDance(Player player)
    {
        if (!GhostDanceStates.TryGetValue(player, out var state)) return;
        state.Stacks = 0;
        state.NextGainAt = double.PositiveInfinity;
        SyncGhostShroudBuff(player, state);
        GhostDanceStates.Remove(player);
    }

    static void DiscardGhostDanceLoading(Player player, double now)
    {
        if (GhostDanceStates.TryGetValue(player, out var state) && double.IsFinite(state.NextGainAt))
            state.NextGainAt = Math.Max(state.NextGainAt, now + GhostShroudIntervalSeconds);
    }

    /// <summary>Applies Ghost Dance ("Cannot Recover Energy Shield to above Evasion Rating") and Divine Shield
    /// ("Cannot Recover Energy Shield to above Armour") recovery ceilings.</summary>
    public static uint EnergyShieldCapForKeystones(Player player, uint baseCeiling, IReadOnlyDictionary<uint, int> stats)
    {
        uint ceiling = baseCeiling;
        if (stats.GetValueOrDefault(Stat.KeystoneGhostDance) != 0)
            ceiling = Math.Min(ceiling, (uint)Math.Max(0, PlayerEvasion(player, stats)));
        if (stats.GetValueOrDefault(Stat.KeystoneDivineShield) != 0)
            ceiling = Math.Min(ceiling, (uint)Math.Max(0, player.Pools.ArmourAt(player.Walk.Moving(ResourceEffectsTime(player)))));
        return ceiling;
    }

    /// <summary>Energy Shield's recovery ceiling: the maximum, a "cannot recover above X%" ceiling, and Ghost Dance's /
    /// Divine Shield's, the lowest of them (the one the recovery tick uses).</summary>
    public static uint EnergyShieldRecoveryCeiling(Player player, IReadOnlyDictionary<uint, int> stats) =>
        EnergyShieldCapForKeystones(player,
            EnergyShieldRecoveryCeiling(player, PetrifiedBlood.RecoveryCeilingPct(stats)), stats);

    /// <summary>The ceiling for an instant gain outside the recovery tick (leech, on kill, on hit, flasks): the recovery
    /// ceiling, or the current amount while Energy Shield cannot be recovered at all ("Cannot gain Energy Shield").</summary>
    public static uint EnergyShieldGainCeiling(Player player, IReadOnlyDictionary<uint, int>? stats = null)
    {
        stats ??= CharacterPlayerStats(player);
        if (stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) != 0 || stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) != 0)
            return player.EnergyShield.Current;
        return EnergyShieldRecoveryCeiling(player, stats);
    }

    /// <summary>Energy Shield is at, above, or within a short prediction margin of a recovery ceiling below the maximum
    /// (Ghost Dance, Divine Shield, "cannot recover above X%"). The client's recovery step only clamps to the maximum
    /// pool, so the recovery rate it predicts from goes out as 0 then (as Petrified Blood's Low Life boundary does for Life).</summary>
    public static bool EnergyShieldRecoveryCapped(Player player, IReadOnlyDictionary<uint, int> stats, double perMinute)
    {
        // Read once, without a delegate: this runs on every Energy Shield send and stats publish.
        int pct = PetrifiedBlood.RecoveryCeilingPct(stats);
        if (pct >= 100 && stats.GetValueOrDefault(Stat.KeystoneGhostDance) == 0
            && stats.GetValueOrDefault(Stat.KeystoneDivineShield) == 0) return false;
        uint ceiling = EnergyShieldCapForKeystones(player, EnergyShieldRecoveryCeiling(player, pct), stats);
        return ceiling < player.EnergyShield.Maximum
            && (long)player.EnergyShield.Current + PetrifiedBlood.RecoveryMargin(perMinute / 60) >= ceiling;
    }

    /// <summary>The energy_shield_recovery_per_minute value to send (0 when <see cref="EnergyShieldRecoveryCapped"/>). Every
    /// sender goes through here, so the pool is sent again once when the rate turns 0: a globe the old rate had already
    /// carried past the ceiling comes back down.</summary>
    public static int EnergyShieldRecoveryRateToSend(Player player, IReadOnlyDictionary<uint, int> stats, int rate)
    {
        bool capped = rate > 0 && EnergyShieldRecoveryCapped(player, stats, rate);
        if (capped && !player.EnergyShield.SentRecoveryCapped) player.Frames.Area?.Life.ResendPools(player);
        player.EnergyShield.SentRecoveryCapped = capped;
        return capped ? 0 : rate;
    }

    // Divine Shield and Bound by Destiny both regenerate Energy Shield from recently prevented physical damage.
    // Share the prevented-physical calculation of Untiring (PreventedDamage.cs) over a 4 s window.
    public const double DivineShieldWindowSeconds = 4.0;
    public const double DivineShieldRatePerSecond = 0.03;

    sealed class DivineShieldRecovery
    {
        readonly Queue<(double At, double Amount)> hits = new();

        public void Add(double now, double amount)
        {
            if (amount > 0) hits.Enqueue((now, amount));
        }

        public double Take(double from, double now, double perSecond)
        {
            double total = 0;
            foreach (var (at, amount) in hits)
                total += amount * Math.Max(0, Math.Min(now, at + DivineShieldWindowSeconds) - Math.Max(from, at));
            while (hits.TryPeek(out var oldest) && oldest.At + DivineShieldWindowSeconds <= now) hits.Dequeue();
            return total * perSecond;
        }

        public void Prune(double now)
        {
            while (hits.TryPeek(out var oldest) && oldest.At + DivineShieldWindowSeconds <= now) hits.Dequeue();
        }

        public void Clear() => hits.Clear();
    }

    static readonly Store<Player, DivineShieldRecovery> DivineShieldStates = new();

    public static void RecordDivineShieldPreventedLocked(Player player, double now, double amount,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (amount <= 0 || (stats.GetValueOrDefault(Stat.KeystoneDivineShield) == 0
            && stats.GetValueOrDefault(Stat.GainPermilliageTotalPhysDamagePreventedRecentlyAsEsRegenPerSec) <= 0)) return;
        DivineShieldStates.GetValue(player, static _ => new()).Add(now, amount);
    }

    public static double TakeDivineShieldPreventedLocked(Player player, double from, double now, Func<uint, int> get)
    {
        if (!DivineShieldStates.TryGetValue(player, out var state)) return 0;
        double perSecond = (get(Stat.KeystoneDivineShield) != 0 ? DivineShieldRatePerSecond : 0)
            + Math.Max(0, get(Stat.GainPermilliageTotalPhysDamagePreventedRecentlyAsEsRegenPerSec)) / 1000d;
        if (perSecond <= 0) { state.Clear(); return 0; }
        return state.Take(from, now, perSecond * EnergyShield.RegenerationMultiplier(get));
    }

    public static void ClearDivineShield(Player player)
    {
        if (DivineShieldStates.TryGetValue(player, out var state)) state.Clear();
    }

    static void DiscardDivineShieldLoading(Player player, double now)
    {
        if (DivineShieldStates.TryGetValue(player, out var state)) state.Prune(now);
    }

}

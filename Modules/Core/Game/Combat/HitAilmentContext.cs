using GameServer.Core.World;

public static partial class Game
{
    // Per-sweep precomputed gates for optional on-hit effects: when a gate is false, none of the stats (or
    // captured inputs) that could carry out that effect are present for this player and skill, so the subsystem
    // would do no work and draw no random numbers. Built once per sweep snapshot. A null context (single hits
    // and other call paths) keeps the original per-hit path unchanged.
    sealed class HitAilmentContext
    {
        public bool HitEventsNeeded { get; init; }
        public bool InflictEventsNeeded { get; init; }
        public bool HitRulesListening { get; init; }
        public bool InflictRulesListening { get; init; }
        public bool MonsterWhenHitRulesPossible { get; init; }
        public bool OnslaughtOnHitPossible { get; init; }
        public bool ArcaneSurgeOnHitPossible { get; init; }
        public bool ArcaneSurgeOnSpellHitPossible { get; init; }
        public bool ArcaneSurgeOnCritPossible { get; init; }
        public bool SapPossible { get; init; }
        public bool FrozenShockPossible { get; init; }
        public bool PrismaticPossible { get; init; }
        public bool FullLifeMarkPossible { get; init; }
        public bool StealChargesPossible { get; init; }
        public bool RemoveChargesPossible { get; init; }
        public bool ChillCagePossible { get; init; }
        public bool CurseOnHit { get; init; }
        public SocketedHitHex[] SocketedHitHexes { get; init; } = [];
        public bool BlindPossible { get; init; }
        public bool ExposurePossible { get; init; }
        public bool WitherPossible { get; init; }
        public bool HitDebuffsPossible { get; init; }
        public bool AlternateAilmentsPossible { get; init; }
        public bool KnockbackPossible { get; init; }
        public bool UnboundFuryPossible { get; init; }
        public bool HitSummonsPossible { get; init; }
        public bool LivingLightningPossible { get; init; }
        public bool FleePossible { get; init; }
        public bool PlayerDirectReflectPossible { get; init; }
        public bool PlayerFilterReflectPossible { get; init; }
        public bool RareAshPossible { get; init; }
        public bool ItemMarksPossible { get; init; }
        public bool UniqueEffectsPossible { get; init; }
        public bool ExtinguishPossible { get; init; }
        public bool SkillDecayPossible { get; init; }
        public bool TauntPossible { get; init; }
        public bool RetaliationDebilitatePossible { get; init; }
        public bool GraspingVinesPossible { get; init; }
        public bool AllDamageCanPoison { get; init; }
        public bool FireDamageCanPoison { get; init; }
        public bool ColdDamageCanPoison { get; init; }
        public bool LightningDamageCanPoison { get; init; }
        public MonsterElementalAilments.HitRules HitRules { get; init; }
        public int ChillSpread { get; init; }
        public int FreezeSpread { get; init; }
        public int ShockSpread { get; init; }
        public bool PlainElementalAilments { get; init; }
        public int PlainFreezeChance { get; init; }
        public int PlainShockChance { get; init; }
        public long ShockVsCursedPct { get; init; }
        public long LightningVsChilledPct { get; init; }
        public long ColdVsShockedPct { get; init; }
        public int StormriderPct { get; init; }
        public bool SharedSuffering { get; init; }
        public bool ChillsCauseShattering { get; init; }
        public bool CorruptingFeverPossible { get; init; }
        public bool RecoverOnNewChillPossible { get; init; }
        public int GalvanicChance { get; init; }
        public int GalvanicDuration { get; init; }
        public int PolaricFrostSeconds { get; init; }
        public int ChilledGroundOnFreezePct { get; init; }
        public int IgnitedOrChilledResistanceValue { get; init; }
        public int ShockedOrFrozenElementalTakenValue { get; init; }
        public AilmentHitCalculator? Calculator { get; init; }
        public GameEvents.PlayerHitMonsterCache? PlayerHitMonsterCache;
        public bool ColdTakenFromChill { get; init; }
        public long CriticalAilmentEffectValue { get; init; }
        public bool ElementalOverload { get; init; }
        public bool CriticalOnHitPossible { get; init; }
        public int CloseRangeCritFrenzyChance { get; init; }
        public int FreezeDamageTakenPctPerSecond { get; init; }
    }

    static readonly Dictionary<uint, int> NoSkillStats = [];

    static readonly uint[] BlindHitChilledStats =
        [Stat.BlindChilledEnemiesOnHitPct];

    static readonly uint[] CritAilmentEffectStats =
    [
        Stat.ChanceToGainUnholyMightOnCritFor4SecondsPct,
        Stat.ChanceToGainChaoticMightOnCritFor4SecondsPct,
        Stat.TriggerLevel20SummonSpectralWolfOnCrit,
        Stat.LocalDisplayTriggerLevelXSummonSpectralTigerOnCrit,
        Stat.LosePctOfEsOnCrit,
        Stat.LosePctOfLifeOnCrit,
    ];

    static readonly uint[] CurseOnHitStats =
    [
        Stat.RandomCurseOnHitPctAgainstUncursedEnemies,
        Stat.CurseOnHitPctTemporalChains,
        Stat.CurseWithEnfeebleOnHitPctAgainstUncursedEnemies,
        Stat.CurseOnHitLevelAssassinsMark,
        Stat.CurseOnMeleeStrikeHitLevelFlammabilityIgnoringCurseLimit,
        Stat.ApplyLinkedCursesOnHitPct,
    ];

    static readonly uint[] ExposureHitStats =
    [
        Stat.BaseInflictFireExposureOnHitPctChance, Stat.BaseInflictColdExposureOnHitPctChance,
        Stat.BaseInflictLightningExposureOnHitPctChance,
        Stat.ChanceToInflictFireExposureOnHitWithFireDamagePct, Stat.ChanceToInflictColdExposureOnHitWithColdDamagePct,
        Stat.ChanceToInflictLightningExposureOnHitWithLightningDamagePct,
        Stat.InflictAllExposureOnHit,
        Stat.FireExposureOnHitMagnitude, Stat.ColdExposureOnHitMagnitude, Stat.LightningExposureOnHitMagnitude,
        Stat.PurgeExposeResistPctMatchingHighestElementDamage,
        Stat.KeystoneElementalEquilibrium,
        Stat.FireExposureOnHitMagnitudeVsMaxStacksResentmentDebuff,
        Stat.FireSkillChanceToInflictFireExposurePct, Stat.ColdSkillChanceToInflictColdExposurePct,
        Stat.LightningSkillChanceToInflictLightningExposurePct,
    ];

    static readonly uint[] WitherHitStats =
    [
        Stat.WitheredOnHitFor2SecondsPctChance, Stat.WitheredOnHitChancePct,
        Stat.WitheredOnHitChancePctVsCursedEnemies,
        Stat.WitheredOnHitFor2SecondsIfEnemyHas5OrLessWitheredChancePct,
        Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons,
        Stat.ApplyMaximumWitherForXsOnChaosSkillHit,
    ];

    static readonly uint[] HitDebuffHitStats =
    [
        Stat.PermanentlyIntimidateEnemiesYouHitOnFullLife,
        Stat.CrushOnHitMsVsFullLifeEnemies,
        Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy,
        Stat.ChanceToIntimidateOnHitPct, Stat.AttacksIntimidateOnHitPct, Stat.LocalChanceToIntimidateOnHitPct,
        Stat.ChanceToUnnerveOnHitPct, Stat.ChanceToUnnerveOnHitWithSpellsPct,
        Stat.SpellsInflictIntimidateOnCrit, Stat.AttacksInflictUnnerveOnCrit,
        Stat.ChanceToCrushOnHitPct,
        Stat.GlobalMaimOnHit, Stat.LocalMaimOnHit, Stat.CauseMaimOnCriticalStrikeAttack,
        Stat.MaimOnHitPct, Stat.LocalMaimOnHitPct, Stat.MinionMaimOnHitPct,
        Stat.MaimOnCritPctWithAttacks, Stat.MaimOnHitPctVsPoisonedEnemies,
        Stat.AttackChanceToMaimOnHitPctVsBlindedEnemies,
        Stat.SupportMaimedEnemiesPhysicalDamageTakenPlusPct, Stat.EnemiesYouMaimHaveDamageTakenOverTimePlusPct,
        Stat.SpellsChanceToHinderOnHitPct, Stat.ChaosSkillChanceToHinderOnHitPct,
        Stat.AddXGraspingVinesOnHit,
        Stat.CoverInAshOnHitPct, Stat.CoverInAshOnHitPctWhileYouAreBurning,
        Stat.CoverInFrostOnHit, Stat.CoverInFrostOnHitPct,
    ];

    static readonly uint[] KnockbackHitStats =
    [
        KnockbackChanceStat, Stat.SpellsChanceToKnockbackOnHitPct, Stat.AreaSkillKnockbackChancePct,
        Stat.GlobalKnockback, Stat.LeapSlamAlwaysKnockbackWithinRange,
        Stat.KnockbackOnCritWithProjectileDamage,
        Stat.KnockbackWithBow, Stat.KnockbackWithStaff, Stat.KnockbackWithWand,
        Stat.KnockbackOnCritWithBow, Stat.KnockbackOnCritWithStaff, Stat.KnockbackOnCritWithWand,
        Stat.GlobalKnockbackOnCrit, Stat.VirtualGlobalKnockbackOnCrit,
        Stat.MeleeKnockback, Stat.StrikeSkillsKnockbackOnMeleeHit,
        Stat.CriticalStrikesAlwaysKnockbackShockedEnemies,
        Stat.KeystoneBarbedTips,
    ];

    static readonly uint[] HitSummonStats =
    [
        Stat.BaseMaxNumberOfAbsolutionSentinels,
        Stat.BaseMaxNumberOfDominatedNormalMonsters,
    ];

    static readonly uint[] SapHitStats =
    [
        Stat.ChanceToSapPctVsEnemiesInChillingAreas, Stat.CreepingFrostColdSnapChanceToSapPctVsEnemiesInChillingAreas,
        Stat.CreepingFrostColdSnapAllDamageCanSap,
    ];

    static readonly uint[] PrismaticHitStats =
    [
        Stat.PrismaticSkillsAlwaysInflictSapped, Stat.PrismaticSkillsAlwaysScorch,
        Stat.PrismaticSkillsAlwaysInflictFrostburn,
    ];

    static readonly uint[] FleeHitStats =
    [
        Stat.GlobalHitCausesMonsterFleePct,
        Stat.MainHandHitCausesMonsterFleePct,
        Stat.PctChanceToCauseBleedingEnemiesToFleeOnHit,
    ];

    static readonly uint[] DirectReflectHitStats =
        [Stat.ElementalAilmentsReflectedToSelf, Stat.NonDamagingAilmentsReflectedToSelf];

    static readonly uint[] FilterReflectHitStats =
    [
        Stat.ElementalAilmentsReflectedToSelf, Stat.NonDamagingAilmentsReflectedToSelf,
        Stat.ChillReflectedToSelf, Stat.FreezeReflectedToSelf,
        Stat.ShocksReflectedToSelf, Stat.VirtualShocksReflectedToSelf,
    ];

    static bool AnyStatNonZero(IReadOnlyDictionary<uint, int> a, IReadOnlyDictionary<uint, int>? b,
        IReadOnlyDictionary<uint, int>? c, uint[] stats)
    {
        for (int i = 0; i < stats.Length; i++)
        {
            uint stat = stats[i];
            if (a.GetValueOrDefault(stat) != 0 || (b is not null && b.GetValueOrDefault(stat) != 0)
                || (c is not null && c.GetValueOrDefault(stat) != 0)) return true;
        }
        return false;
    }

    static HitAilmentContext BuildHitAilmentContext(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, IReadOnlyDictionary<uint, int>? ailmentSkillStats,
        BlindHitInput blind, int weaponWitherChance, bool spell, int sourceSkill, double ailmentArea,
        bool weaponAllDamageChills, int extraShockChance, string? effectId = null)
    {
        bool hitRulesListens = EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Hit);
        bool inflictRulesListens = EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Inflict);
        bool hitEvents = GameEvents.Combat.Any || hitRulesListens;
        bool inflictEvents = GameEvents.Combat.Any || inflictRulesListens;

        var active = CurrentActiveSkills(player);
        var hexes = active is null ? CaptureSocketedHitHexes(player, null)
            : (active.HitHexes ??= CaptureSocketedHitHexes(player, active));

        bool curses = hexes.Length != 0
            || AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, CurseOnHitStats)
            || AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, ItemCurseOnHitStatIds)
            || HasAnyUniqueCurseOnHitPct(playerStats)
            || (skillStats is not null && HasAnyUniqueCurseOnHitPct(skillStats))
            || (ailmentSkillStats is not null && HasAnyUniqueCurseOnHitPct(ailmentSkillStats))
            || (sourceSkill != 0 && AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.ApplyLinkedCursesOnHitPct]))
            || !spell; // a non-spell hit may trigger a socketed Mark on Hit for rare/unique targets

        bool blindPossible = blind.GlobalChance > 0 || blind.AttackChance > 0 || blind.SpellChance > 0
            || blind.CriticalChance > 0 || blind.GlobalVsBleedingChance > 0 || blind.AttackVsBleedingChance > 0
            || AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, BlindHitChilledStats);

        bool alternatePossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.KeystoneSecretsOfSuffering, Stat.ChanceToInflictScorchBrittleSapPct, Stat.ApplyScorchInsteadOfIgnite])
            || AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, PrismaticHitStats)
            || HasAlternateAilmentSource(playerStats, skillStats, ailmentSkillStats);

        bool witherPossible = weaponWitherChance != 0
            || AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, WitherHitStats);

        bool hitDebuffsPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, HitDebuffHitStats);
        var calculator = new AilmentHitCalculator(playerStats, ailmentSkillStats, null,
            PanelStats.CombinedWithSkill(playerStats, ailmentSkillStats ?? NoSkillStats));
        calculator.Owner = player;
        calculator.Spell = spell;
        calculator.PlayerAilmentOwned = true;
        calculator.TinctureWeapon = !spell && playerStats.GetValueOrDefault(Stat.TinctureApplied) != 0;
        calculator.WeaponAllDamageChills = weaponAllDamageChills;
        calculator.ExtraShockChance = extraShockChance;
        var galvanic = player.ProjectileRuntime?.GalvanicShockBonus() ?? default;
        calculator.GalvanicChance = galvanic.Chance;
        calculator.GalvanicDuration = galvanic.Duration;
        bool plainAilments = extraShockChance == 0 && galvanic.Chance == 0 && galvanic.Duration == 0
            && MonsterElementalAilments.PlainHitPossible(calculator.AttackerGet);
        bool coldTakenFromChill = playerStats.GetValueOrDefault(Stat.KeystoneColdPurist) != 0
            || calculator.AttackerGet(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        long criticalAilmentEffect = (long)playerStats.GetValueOrDefault(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes)
            + (ailmentSkillStats?.GetValueOrDefault(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) ?? 0);
        bool criticalOnHit = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, CritAilmentEffectStats)
            || effectId is not null && (effectId.Contains("Cleave", StringComparison.Ordinal)
                || effectId.Contains("Reave", StringComparison.Ordinal));
        int plainFreezeChance = plainAilments ? calculator.AttackerGet(Stat.ChanceToFreezePct) : 0;
        int plainShockChance = plainAilments ? calculator.AttackerGet(Stat.ChanceToShockPct) : 0;
        long EffectCtx(uint key) => (long)playerStats.GetValueOrDefault(key)
            + (ailmentSkillStats?.GetValueOrDefault(key) ?? 0);
        var built = new HitAilmentContext
        {
            HitEventsNeeded = hitEvents,
            InflictEventsNeeded = inflictEvents,
            HitRulesListening = hitRulesListens,
            InflictRulesListening = inflictRulesListens,
            MonsterWhenHitRulesPossible = MonsterWhenHitRulesPossible(player),
            OnslaughtOnHitPossible = (KillOnslaughts.TryGetValue(player, out var onslaughtState) && onslaughtState.HitMs != 0)
                || playerStats.GetValueOrDefault(Stat.OnslaughtOnCritDurationMs) != 0,
            ArcaneSurgeOnHitPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.GainArcaneSurgeOnHitPctChance]),
            ArcaneSurgeOnSpellHitPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.GainArcaneSurgeOnSpellHitByYouOrYourTotems]),
            ArcaneSurgeOnCritPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.GainArcaneSurgeOnCritPctChance]),
            SapPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, SapHitStats),
            FrozenShockPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.SpellChanceToShockFrozenEnemiesPct]),
            PrismaticPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, PrismaticHitStats),
            FullLifeMarkPossible = hitDebuffsPossible || hitRulesListens,
            StealChargesPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct]),
            RemoveChargesPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.RemoveChargesOnHitPct]),
            ChillCagePossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.PermanentDamagePlusPctPerSecondOfChill]),
            CurseOnHit = curses,
            SocketedHitHexes = hexes,
            BlindPossible = blindPossible,
            ExposurePossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, ExposureHitStats),
            WitherPossible = witherPossible,
            HitDebuffsPossible = hitDebuffsPossible,
            AlternateAilmentsPossible = alternatePossible,
            KnockbackPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, KnockbackHitStats),
            UnboundFuryPossible = HasAilmentBearerGrant(player),
            HitSummonsPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, HitSummonStats),
            LivingLightningPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.SummonLivingLightningOnLightningHit]),
            FleePossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, FleeHitStats),
            PlayerDirectReflectPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, DirectReflectHitStats),
            PlayerFilterReflectPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, FilterReflectHitStats),
            RareAshPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy]),
            ItemMarksPossible = ItemMarksOnHitPossible(player),
            UniqueEffectsPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.SpellsCorrosionOnHitPct, Stat.AttacksCorrosionOnHitPct, Stat.InflictMalignantMadnessOnCriticalStrikePct]),
            ExtinguishPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, [Stat.ExtinguishOnHitPctChance]),
            SkillDecayPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, [DecayOnHit]),
            TauntPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.ChanceToTauntOnHitPct, Stat.AttacksChanceToTauntOnHitPct, Stat.TauntOnProjectileHitChancePct]),
            RetaliationDebilitatePossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.RetaliationSkillsDebilitateOnHitMs]),
            GraspingVinesPossible = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats,
                [Stat.GraspingVinesOnHitWhileLifeFlaskActiveUpToX]),
            AllDamageCanPoison = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, [Stat.AllDamageCanPoison]),
            FireDamageCanPoison = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, [Stat.BaseFireDamageCanPoison]),
            ColdDamageCanPoison = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, [Stat.BaseColdDamageCanPoison]),
            LightningDamageCanPoison = AnyStatNonZero(playerStats, skillStats, ailmentSkillStats, [Stat.BaseLightningDamageCanPoison]),
            HitRules = MonsterHitAilmentRules(calculator.AttackerGet),
            ChillSpread = MonsterElementalAilments.SpreadRadius(MonsterElementalAilments.Kind.Chill, calculator.AttackerGet, ailmentArea),
            FreezeSpread = MonsterElementalAilments.SpreadRadius(MonsterElementalAilments.Kind.Freeze, calculator.AttackerGet, ailmentArea),
            ShockSpread = MonsterElementalAilments.SpreadRadius(MonsterElementalAilments.Kind.Shock, calculator.AttackerGet, ailmentArea),
            PlainElementalAilments = plainAilments,
            PlainFreezeChance = plainFreezeChance,
            PlainShockChance = plainShockChance,
            ShockVsCursedPct = EffectCtx(Stat.ShockEffectAgainstCursedEnemiesPlusPct),
            LightningVsChilledPct = EffectCtx(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies),
            ColdVsShockedPct = EffectCtx(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies),
            StormriderPct = playerStats.GetValueOrDefault(Stat.ChanceToGrantPowerChargeOnShockingChilledEnemyPct),
            SharedSuffering = playerStats.GetValueOrDefault(Stat.KeystoneSharedSuffering) != 0,
            ChillsCauseShattering = playerStats.GetValueOrDefault(Stat.ChillsFromYourHitsCauseShattering) != 0,
            CorruptingFeverPossible = CorruptingFevers.TryGetValue(player, out var corruptingFever) && corruptingFever.Active,
            RecoverOnNewChillPossible = playerStats.GetValueOrDefault(Stat.RecoverPctLifeWhenYouChillANonChilledEnemy) > 0,
            GalvanicChance = galvanic.Chance,
            GalvanicDuration = galvanic.Duration,
            PolaricFrostSeconds = PolaricFrostSecondsOnFreeze(player, playerStats),
            ChilledGroundOnFreezePct = playerStats.GetValueOrDefault(Stat.ChilledGroundOnFreezePctChanceFor3Seconds),
            IgnitedOrChilledResistanceValue = playerStats.GetValueOrDefault(Stat.IgnitesAndChillApplyElementalResistancePlus),
            ShockedOrFrozenElementalTakenValue = playerStats.GetValueOrDefault(Stat.ShockAndFreezeApplyElementalDamageTakenPlusPct),
            Calculator = calculator,
            ColdTakenFromChill = coldTakenFromChill,
            CriticalAilmentEffectValue = criticalAilmentEffect,
            ElementalOverload = playerStats.GetValueOrDefault(Stat.KeystoneElementalOverload) != 0,
            CriticalOnHitPossible = criticalOnHit,
            CloseRangeCritFrenzyChance = playerStats.GetValueOrDefault(Stat.GainFrenzyChargeOnCriticalStrikeAtCloseRangePct),
            FreezeDamageTakenPctPerSecond = playerStats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfFreeze),
        };
        return built;
    }

    static readonly uint[] ItemCurseOnHitStatIds =
    [
        Stat.CurseOnHitLevelDespair, Stat.CurseOnHitLevelElementalWeakness,
        Stat.CurseOnHitLevelFlammability, Stat.CurseOnHitLevelFrostbite,
        Stat.CurseOnHitLevelConductivity, Stat.CurseOnHitLevelVulnerability,
    ];

    static bool HasAlternateAilmentSource(IReadOnlyDictionary<uint, int> a, IReadOnlyDictionary<uint, int>? b,
        IReadOnlyDictionary<uint, int>? c)
    {
        if (AnyStatNonZero(a, b, c, PrismaticHitStats)) return true;
        foreach (var ailment in AlternateAilments)
            if (a.GetValueOrDefault(ailment.Always) != 0 || a.GetValueOrDefault(ailment.OnCritical) != 0
                || a.GetValueOrDefault(ailment.Chance) != 0
                || (b is not null && (b.GetValueOrDefault(ailment.Always) != 0 || b.GetValueOrDefault(ailment.OnCritical) != 0
                    || b.GetValueOrDefault(ailment.Chance) != 0))
                || (c is not null && (c.GetValueOrDefault(ailment.Always) != 0 || c.GetValueOrDefault(ailment.OnCritical) != 0
                    || c.GetValueOrDefault(ailment.Chance) != 0)))
                return true;
        return false;
    }
}

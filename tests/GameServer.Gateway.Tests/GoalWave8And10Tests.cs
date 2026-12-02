using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave8And10Tests
{
    static void EnsureFormulasLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Wave10_zero_alloc_hot_paths_and_200_plus_table_formulas()
    {
        EnsureFormulasLoaded();

        // Warmup JIT & thread-static buffers.
        for (int i = 0; i < 10; i++)
        {
            _ = DamageModel.MitigatePhysical(1000, 15_000, 12);
            _ = MonsterModEffects.ComputeArmour(2000, 500, 40);
            _ = RampageState.ComputeDamagePercent(420);
            _ = PlayerElementalAilments.ComputeActionFactor(0, 25, reversed: true, statReduction: 0, floorVal: 0, ceilingVal: double.PositiveInfinity);
            _ = Game.ComputeOmniscienceTotal(100, 50, 300, 400, 350);
            _ = Game.ComputeHallowingFlameAddedFirePct(60);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = DamageModel.MitigatePhysical(1000, 15_000, 12);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = MonsterModEffects.ComputeArmour(2000, 500, 40);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = RampageState.ComputeDamagePercent(420);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = PlayerElementalAilments.ComputeActionFactor(0, 25, reversed: true, statReduction: 0, floorVal: 0, ceilingVal: double.PositiveInfinity);
        long b4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeOmniscienceTotal(100, 50, 300, 400, 350);
        long b5 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeHallowingFlameAddedFirePct(60);
        long b6 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L, 0L), (b1 - b0, b2 - b1, b3 - b2, b4 - b3, b5 - b4, b6 - b5));

        // Key Wave 10 formula spot-checks.
        Assert.Equal(250.0, DamageModel.Mitigate(1000.0, 75, 75), 9);
        Assert.Equal(42, RampageState.ComputeDamagePercent(425));
        Assert.Equal(21, RampageState.ComputeMovementPercent(425));
        Assert.Equal(1.25, PlayerElementalAilments.ComputeActionFactor(0, 25, reversed: true, statReduction: 0, floorVal: 0, ceilingVal: double.PositiveInfinity), 12);
        Assert.Equal(1200, Game.ComputeOmniscienceTotal(100, 50, 300, 400, 350));
        Assert.Equal(80, Game.ComputeOmniscienceStepBonus(1200, 1));
        Assert.Equal(40.0, Game.ComputeHallowingFlameAddedFirePct(60), 10);
    }

    [Fact]
    public void Wave8_omniscience_plume_reach_xoph_combat_focus_and_arkhons_tools_work()
    {
        EnsureFormulasLoaded();

        // Crystallised Omniscience: converts attributes -> +1% All Ele Res & +1% Ele Pen per 15 Omniscience.
        var omniStats = new Dictionary<uint, int>
        {
            [Stat.ModifiersToAttributesInsteadApplyToAscendance] = 1,
            [Stat.BaseAscendance] = 150,
            [Stat.Ascendance] = 75,
            [Stat.ElementalResistancePlusPctPer15Ascendance] = 1,
            [Stat.PenetrateElementalResistancePctPer15Ascendance] = 1,
        };
        var (omni, res, pen) = Game.ComputeOmniscienceBonuses(omniStats, baseStr: 300, baseDex: 450, baseInt: 225);
        Assert.Equal((1200, 80, 80), (omni, res, pen));

        // Plume of Pursuit: never crit except final repeat (always crit), non-crits scaled by multiplier.
        var plumeStats = new Dictionary<uint, int>
        {
            [Stat.SpellSkillsAlwaysCritOnFinalRepeat] = 1,
            [Stat.SpellSkillsNeverCritExceptOnFinalRepeat] = 1,
            [Stat.NonCriticalDamageMultiplierPlusPct] = -80,
        };
        var plumeNonFinal = Game.PlumeOfPursuitSpellCritRule(plumeStats, isSpell: true, isFinalRepeat: false);
        Assert.Equal((false, true), (plumeNonFinal.ForceCrit, plumeNonFinal.ForceNoCrit));
        Assert.Equal(0.2, plumeNonFinal.NonCritDamageFactor, 12);
        var plumeFinal = Game.PlumeOfPursuitSpellCritRule(plumeStats, isSpell: true, isFinalRepeat: true);
        Assert.Equal((true, false), (plumeFinal.ForceCrit, plumeFinal.ForceNoCrit));
        Assert.Equal(0.2, plumeFinal.NonCritDamageFactor, 12);

        // Reach of the Council + Selective Precision: firing points 0..3 & first/final barrage return.
        var reachStats = new Dictionary<uint, int>
        {
            [Stat.ArrowsFromFirstFiringPointAlwaysPierce] = 1,
            [Stat.ArrowsFromSecondFiringPointFork] = 1,
            [Stat.ArrowsFromThirdFiringPointReturn] = 1,
            [Stat.ArrowsFromFourthFiringPointAdditionalChains] = 2,
            [Stat.FirstAndFinalBarrageProjectilesReturn] = 1,
        };
        Assert.Equal((true, false, true, 0), Game.Wave8ArrowFiringPointModifiers(reachStats, 0, totalBarrageProjectiles: 5));
        Assert.Equal((false, true, false, 0), Game.Wave8ArrowFiringPointModifiers(reachStats, 1, totalBarrageProjectiles: 5));
        Assert.Equal((false, false, true, 0), Game.Wave8ArrowFiringPointModifiers(reachStats, 2, totalBarrageProjectiles: 5));
        Assert.Equal((false, false, false, 2), Game.Wave8ArrowFiringPointModifiers(reachStats, 3, totalBarrageProjectiles: 5));
        Assert.Equal((false, false, true, 0), Game.Wave8ArrowFiringPointModifiers(reachStats, 4, totalBarrageProjectiles: 5));

        // Xoph's Inception: always pierce burning enemies + added fire damage per pierce.
        var enemy = new SpawnedMonster("burning", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        enemy.Ignites.Add(1.0, 100.0, 4.0);
        var xophStats = new Dictionary<uint, int>
        {
            [Stat.AlwaysPierceBurningEnemies] = 1,
            [Stat.MinimumArrowFireDamageAddedForEachPierce] = 20,
            [Stat.MaximumArrowFireDamageAddedForEachPierce] = 35,
        };
        Assert.Equal((true, 60, 105), Game.XophsInceptionArrowBonuses(xophStats, enemy, pierceCount: 3, now: 2.0));

        // Combat Focus & The Arkhon's Tools & Sign of the Sin Eater & Soulbound.
        var miscStats = new Dictionary<uint, int>
        {
            [Stat.LocalUniqueJewelElementalHit50PctLessColdDamagePer40StrAndInt] = 1,
            [Stat.LocalUniqueJewelElementalHit50PctLessFireDamagePer40IntAndDex] = 1,
            [Stat.SummonFireSkitterbot] = 1,
            [Stat.SummonedSkitterbotsAurasAlsoAffectYou] = 1,
            [Stat.SummonedSkitterbotsNonDamagingAilmentEffectPlusPct] = 65,
            [Stat.RedirectElementalAilmentsToAuraOwner] = 1,
            [Stat.LinkSkillLinkTargetCannotDieForXSeconds] = 2,
            [Stat.LinkSkillLoseNoExperienceOnLinkTargetDeath] = 1,
        };
        Assert.Equal((true, true, false), Game.CombatFocusBlockedElements(miscStats));
        Assert.Equal((true, true, 65), Game.ArkhonsToolsSkitterbotState(miscStats));
        Assert.True(Game.RedirectAllyElementalAilmentToOwner(miscStats));
        Assert.Equal((2, true), Game.Wave8LinkProtection(miscStats));
    }

    [Fact]
    public void Wave8_chains_coiling_shackles_garb_goddess_block_grounds_and_replica_bloom_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Pools = new(60, 2000, 500, 500, 0);
        player.PlayerLife = 2000;
        player.Walk.Place(100, 100, 10.0);
        var enemy = new SpawnedMonster("foe", new(105, 100, 0), 0, 0, 2000) { Hostile = true, Rarity = MonsterRarity.Rare };

        // Chains of Emancipation: taking hit inflicts Temporal Chains; expiring grants max Rage; >=25 Rage gives curse immunity.
        var chainsStats = new Dictionary<uint, int>
        {
            [Stat.EnemiesThatHitYouInflictTemporalChains] = 1,
            [Stat.GainMaxRageOnLosingTemporalChainsDebuff] = 1,
            [Stat.ImmuneToCursesWhileAtLeastXRage] = 25,
            [Stat.CurrentRage] = 0,
        };
        Assert.False(Game.ChainsOfEmancipationCurseImmune(chainsStats));
        Game.OnWave8PlayerHitLocked(player, enemy, 200, isCrit: false, chainsStats, 10.0);
        Game.AdvanceWave8EffectsLocked(player, 10.0, 15.5, chainsStats);
        int rageAfter = player.Rage.Read(15.5, new()).Current;
        Assert.True(rageAfter >= 30);
        chainsStats[Stat.CurrentRage] = rageAfter;
        Assert.True(Game.ChainsOfEmancipationCurseImmune(chainsStats));

        // Coiling Whisper: targets unaffected by hexes + expiring past 90% grants a Soul Eater soul.
        var coilStats = new Dictionary<uint, int>
        {
            [Stat.TargetsAreUnaffectedByYourHexes] = 1,
            [Stat.EatSoulAfterHex90PctCurseExpire] = 1,
        };
        Assert.True(Game.CoilingWhisperHexesDoNothing(coilStats));
        var hex = new MonsterCurses.Curse(player.Id, "Enfeeble", 1, 100, 1, 0.0, 10.0, Aura: false, Mark: false, new Dictionary<uint, int>());
        Assert.False(Game.TryCoilingWhisperEatSoulOnHexEndLocked(player, hex, coilStats, 5.0));
        Assert.True(Game.TryCoilingWhisperEatSoulOnHexEndLocked(player, hex, coilStats, 9.2));
        Assert.Equal(1, player.SoulEater.Stacks(9.2));

        // Shackles of the Wretched: first ailment applies & opens prevention window; repeat inside window is prevented.
        var shacklesStats = new Dictionary<uint, int>
        {
            [Stat.ChillPreventionMsWhenChilled] = 3000,
            [Stat.FreezePreventionMsWhenFrozen] = 3000,
            [Stat.IgnitePreventionMsWhenIgnited] = 3000,
            [Stat.ShockPreventionMsWhenShocked] = 3000,
        };
        Assert.False(Game.RecordOrPreventShacklesAilment(player, PlayerElementalAilments.Kind.Shock, shacklesStats, 10.0));
        Assert.True(Game.RecordOrPreventShacklesAilment(player, PlayerElementalAilments.Kind.Shock, shacklesStats, 11.5));
        Assert.False(Game.RecordOrPreventShacklesAilment(player, PlayerElementalAilments.Kind.Shock, shacklesStats, 13.5));

        // Garb of the Ephemeral (Divine Charges -> Divinity) & The Goddess Unleashed (Her Blessing on ignite) & The Sands of Time.
        var hitStats = new Dictionary<uint, int>
        {
            [Stat.GainDivineChargeOnHitPct] = 100,
            [Stat.MaximumDivineCharges] = 2,
            [Stat.GainDivinityMsWhenReachingMaximumDivineCharges] = 10_000,
            [Stat.GainHerBlessingFor3SecondsOnIgnitePct] = 100,
            [Stat.CreateSandMirageOnContactForDamagingNonChannelSpells] = 1,
            [Stat.FireExposureOnHitMagnitudeVsMaxStacksResentmentDebuff] = -25,
        };
        Game.OnWave8PlayerHitMonsterLocked(player, enemy, hitStats, isAttack: true, isSpell: true, isChannelled: false, isVaalSkill: false, inflictedIgnite: false, 20.0);
        Assert.False(Game.HasDivinity(player, 20.0));
        Game.OnWave8PlayerHitMonsterLocked(player, enemy, hitStats, isAttack: true, isSpell: false, isChannelled: false, isVaalSkill: false, inflictedIgnite: true, 20.5);
        Assert.True(Game.HasDivinity(player, 21.0));
        Assert.True(Game.HasHerBlessing(player, 21.0));

        // Lightbane Raiment (Desecrated Ground on block) + Zahndethus' Cassock (Consecrated Ground on block).
        var blockStats = new Dictionary<uint, int>
        {
            [Stat.ConsecrateOnBlockBaseRadius] = 24,
            [Stat.ConsecrateOnBlockDurationMs] = 4000,
            [Stat.ConsecrateOnBlockPctLifeRegenPerMinute] = 360,
            [Stat.DesecrateOnBlockPctChanceToCreate] = 100,
            [Stat.DesecrateOnBlockBaseRadius] = 24,
            [Stat.DesecrateOnBlockDurationMs] = 4000,
            [Stat.DesecrateOnBlockBaseChaosDamageToDealPerMinute] = 6000,
        };
        Game.OnWave8PlayerBlockLocked(player, blockStats, 30.0);
        Assert.True(Game.MonsterOnDesecratedGround(player, enemy, 31.0));

        // Tidebreaker (Brine Charge) + Replica Fragile Bloom (max Fragile Regrowth on hit).
        var brineStats = new Dictionary<uint, int> { [Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge] = 100 };
        Assert.True(Game.TryGainBrineChargeInsteadOfEndurance(player, brineStats, 32.0));
        Assert.Equal(1, Game.ActiveBrineCharges(player, 33.0));
        var bloomStats = new Dictionary<uint, int>
        {
            [Stat.BaseMaximumFragileRegrowth] = 10,
            [Stat.GainUpToMaximumFragileRegrowthWhenHit] = 1,
            [Stat.LifeRegenerationRatePerMinutePctPerFragileRegrowth] = 60,
        };
        Game.AddFragileRegrowthStats(player, bloomStats);
        Assert.Equal(0, bloomStats[Stat.CurrentFragileRegrowth]);
        Game.ResetFragileRegrowthOnHitLocked(player, 35.0);
        Game.AddFragileRegrowthStats(player, bloomStats);
        Assert.Equal(10, bloomStats[Stat.CurrentFragileRegrowth]);
    }

    [Fact]
    public void Wave8_keystones_ascendancies_and_notables_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Pools = new(60, 2000, 500, 500, 0) { BlockChance = 50 };
        player.Walk.Place(100, 100, 10.0);

        // Instruments of Zeal (Inquisitor): 4 Fanatic charges -> 4s Fanaticism.
        var zealStats = new Dictionary<uint, int>
        {
            [Stat.MaximumFanaticismCharges] = 4,
            [Stat.GainXFanaticChargesEverySecondIfHaveAttackedInPastSecond] = 1,
            [Stat.LoseAllFanaticChargesOnReachingMaximumFanaticCharges] = 1,
            [Stat.GainFanaticismFor4SecondsOnReachingMaximumFanaticCharges] = 1,
        };
        Assert.False(Game.AdvanceFanaticismLocked(player, zealStats, 10.0, attackedNow: true));
        Assert.False(Game.AdvanceFanaticismLocked(player, zealStats, 11.0, attackedNow: true));
        Assert.False(Game.AdvanceFanaticismLocked(player, zealStats, 12.0, attackedNow: true));
        Assert.True(Game.AdvanceFanaticismLocked(player, zealStats, 13.0, attackedNow: true));
        Assert.True(Game.HasFanaticism(player, 15.0));
        Assert.False(Game.HasFanaticism(player, 17.5));

        // Unhallowed Rite: Spirit Infusion while channelling spells.
        var riteStats = new Dictionary<uint, int>
        {
            [Stat.GainSpiritInfusionEveryXMsWhileChannellingSpells] = 1000,
        };
        Assert.Equal(1, Game.AdvanceSpiritInfusionWhileChannelling(player, riteStats, channellingSpell: true, 20.0));
        Assert.Equal(2, Game.AdvanceSpiritInfusionWhileChannelling(player, riteStats, channellingSpell: true, 21.0));

        // Occupying Force, Cowards' Wail, Fiery Aegis, Marshal of Divinity, Disciples, Marionettes, Greatwolf's Call.
        var passiveStats = new Dictionary<uint, int>
        {
            [Stat.AdditionalMaxMirageArchers] = 2,
            [Stat.MirageArchersDoNotAttach] = 1,
            [Stat.CannotSummonMirageArcherIfNearMirageArcherRadius] = 35,
            [Stat.NumberOfGhostTotemsAllowed] = 3,
            [Stat.BaseGhostTotemDuration] = 8000,
            [Stat.GhostTotemSkillDamagePlusPctFinal] = -40,
            [Stat.HallowingFlameMagnitudePlusPctPer2PctAttackBlockChance] = 2,
            [Stat.NumberOfAdditionalHallowingFlameAllowed] = 1,
            [Stat.PhysicalDamagePctToAddAsLightningDamagePerHallowingFlameConsumedByAllyUpTo80Pct] = 20,
            [Stat.SentinelMinionCooldownSpeedPlusPct] = 40,
            [Stat.DefencesFromAnimatedGuardiansItemsApplyToAnimatedWeapon] = 1,
            [Stat.GuardianNearbyAlliesShareCharges] = 1,
        };
        Assert.Equal((3, true, 35), Game.Wave8MirageArcherRules(passiveStats));
        Assert.Equal((3, 8.0, 0.6), Game.Wave8GhostTotemRules(passiveStats));
        Assert.Equal(50, Game.Wave8HallowingFlameBonusMagnitudePct(player, passiveStats));
        Assert.Equal(2, Game.Wave8MaxHallowingFlames(passiveStats));
        Assert.Equal(1.4, Game.Wave8SentinelCooldownFactor(passiveStats), 10);
        Assert.True(Game.AnimatedGuardianDefencesApplyToAnimatedWeapon(passiveStats));
        Assert.True(Game.GuardianSharesChargesWithAllies(passiveStats));
    }
}

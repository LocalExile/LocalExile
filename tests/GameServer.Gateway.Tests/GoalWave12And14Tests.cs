using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave12And14Tests
{
    static void EnsureFormulasLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Wave14_zero_alloc_hot_paths_and_420_table_formulas()
    {
        EnsureFormulasLoaded();

        // Warmup JIT & thread-static formula buffers.
        for (int i = 0; i < 10; i++)
        {
            _ = Game.ComputeRangedArmourEffective(12000, 150);
            _ = Game.ComputeArmourEvasionRegenLife(5000, 3000, 10);
            _ = Game.ComputePhysHitEsRecovery(800, 10);
            _ = Game.ComputeChaosSkillSelfLoss(4000, 5);
            _ = Game.ComputeFreezePermanentDamagePct(5, 4);
            _ = Game.ComputeFortifyExpireLifeRecovery(100, 15);
            _ = Game.ComputeMineAuraDamageTakenPct(2, 6);
            _ = Game.ComputeMineAuraEnemyDamagePct(-2, 6);
            _ = Game.ComputeStunAdrenalineSeconds(500, 1000);
            _ = Game.ComputeWarcryRageFromPower(25, 3);
            _ = IceNovaRing.Reach(12, 24, 3);
            _ = BladefallVolleys.FrequencyMs(700, 2, 600);
            _ = GrandSpectrum.ComputeTotalBonus(10, 5, 3);
            _ = ImpaleState.ComputeReflectedAmount(120.5, 5, true);
            _ = MonsterPoisons.ComputeRemainingDamage(250, 12.0, 10.0, 1.25);
            _ = PlayerElementalAilments.ComputeIgniteDps(500, true, 20, 15);
            _ = EnergyShield.ComputeResizedCurrent(600, 1500, 1000);
            _ = CharacterStats.ComputeWardTerm(250m, 80, 20);
            _ = LifeReservation.ComputeClampedLife(1200, 900);
            _ = IncomingDamagingAilments.ComputeEffectiveSeconds(4.0, 0.8, 1.2, false);
            _ = SpellCastTiming.ComputeDurationMs(350.5m);
            _ = ManaRecoveryRules.ComputeInspirationScaled(40m, -30);
            _ = ManaRecoupState.ComputeRecoupTotal(1000, 12, 1.2);
            _ = SkillArea.ComputeChargeMoreArea(15, 4);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeRangedArmourEffective(12000, 150);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = PlayerElementalAilments.ComputeIgniteDps(500, true, 20, 15);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = EnergyShield.ComputeResizedCurrent(600, 1500, 1000);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = CharacterStats.ComputeWardTerm(250m, 80, 20);
        long b4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = SpellCastTiming.ComputeDurationMs(350.5m);
        long b5 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = ManaRecoveryRules.ComputeInspirationScaled(40m, -30);
        long b6 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = SkillArea.ComputeChargeMoreArea(15, 4);
        long b7 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L, 0L, 0L),
            (b1 - b0, b2 - b1, b3 - b2, b4 - b3, b5 - b4, b6 - b5, b7 - b6));

        // Verify Wave 14 table-driven formulas are loaded and active in world.db.
        Assert.True(Quantities.Active("wave12_ranged_armour_effective"));
        Assert.True(Quantities.Active("wave12_warcry_rage_from_power"));
        Assert.True(Quantities.Active("player_ailment_ignite_dps"));
        Assert.True(Quantities.Active("es_resized_current"));
        Assert.True(Quantities.Active("char_ward_term"));
        Assert.True(Quantities.Active("spell_cast_adjusted_ms"));
        Assert.True(Quantities.Active("mana_recoup_total"));
        Assert.True(Quantities.Active("skill_area_charge_more"));

        // Spot-check key Wave 14 table-driven formulas.
        Assert.Equal(18000.0, Game.ComputeRangedArmourEffective(12000, 150), 12);
        Assert.Equal(800.0, Game.ComputeArmourEvasionRegenLife(5000, 3000, 10), 12);
        Assert.Equal(80.0, Game.ComputePhysHitEsRecovery(800, 10), 12);
        Assert.Equal(200, Game.ComputeChaosSkillSelfLoss(4000, 5));
        Assert.Equal(20, Game.ComputeFreezePermanentDamagePct(5, 4));
        Assert.Equal(1500, Game.ComputeFortifyExpireLifeRecovery(100, 15));
        Assert.Equal(10, Game.ComputeMineAuraDamageTakenPct(2, 6));
        Assert.Equal(-10, Game.ComputeMineAuraEnemyDamagePct(-2, 6));
        Assert.Equal(5.0, Game.ComputeStunAdrenalineSeconds(500, 1000), 12);
        Assert.Equal(15, Game.ComputeWarcryRageFromPower(25, 3));
        Assert.Equal(0.25, IceNovaRing.Seconds(3), 12);
        Assert.Equal(0.125, IceNovaRing.Reach(12, 24, 3), 12);
        Assert.Equal(625, BladefallVolleys.FrequencyMs(700, 2, 600));
        Assert.Equal(2073, BladefallVolleys.ManaPerMinute(300, 691));
        Assert.Equal(25, GrandSpectrum.ComputeTotalBonus(10, 5, 3));
        Assert.Equal(602.5, ImpaleState.ComputeReflectedAmount(120.5, 5, true), 12);
        Assert.Equal(4, ImpaleState.ComputeRemainingHits(5));
        Assert.Equal(625.0, MonsterPoisons.ComputeRemainingDamage(250, 12.0, 10.0, 1.25), 12);
        Assert.Equal(900u, EnergyShield.ComputeResizedCurrent(600, 1500, 1000));
        Assert.Equal(500m, CharacterStats.ComputeWardTerm(250m, 80, 20));
        Assert.Equal(900u, LifeReservation.ComputeClampedLife(1200, 900));
        Assert.Equal(3.84, IncomingDamagingAilments.ComputeEffectiveSeconds(4.0, 0.8, 1.2, false), 12);
        Assert.Equal(350, SpellCastTiming.ComputeDurationMs(350.5m));
        Assert.Equal(28m, ManaRecoveryRules.ComputeInspirationScaled(40m, -30));
        Assert.Equal(144m, ManaRecoupState.ComputeRecoupTotal(1000, 12, 1.2));
        Assert.Equal(1.6, SkillArea.ComputeChargeMoreArea(15, 4), 12);
    }

    [Fact]
    public void Wave12_masteries_and_passives_behave_accurately()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;

        var stats = new Dictionary<uint, int>
        {
            [Stat.DefendWithPctArmourAgainstRangedAttacks] = 200,
            [Stat.Every4SecondsRegeneratePctOfArmourAndEvasionAsLifeOver1Second] = 10,
            [Stat.ArmourPlusPctIfYouHaventBeenHitRecently] = 100,
            [Stat.ImmuneToPoisonIfHelmetGrantsHigherEvasionThanArmour] = 1,
            [Stat.ImmuneToBleedingIfHelmetGrantsHigherArmourThanEvasion] = 1,
            [Stat.RecoverPctEnergyShieldOver1SecondWhenYouTakePhysicalDamageFromEnemyHits] = 5,
            [Stat.EvasionRatingPlusPctWhileYouHaveEnergyShield] = 30,
            [Stat.EvasionRatingPlusPctIfEnergyShieldRechargeStartedInPast2Seconds] = 50,
            [Stat.MaximumLifePlusPctIfNoLifeTagsOnBodyArmour] = 15,
            [Stat.RemoveDamagingAilmentsOnSwappingStance] = 1,
            [Stat.StanceSwapCooldownModifierMs] = -500,
            [Stat.SpellSuppressionChancePctPerEquippedDagger] = 8,
            [Stat.HitsFromMacesAndSceptresCrushEnemies] = 1,
            [Stat.ChanceToDealDoubleAttackDamagePctIfAttackTimeLongerThan1Second] = 20,
            [Stat.OffHandAccuracyEqualToMainHandAccuracyWhileWieldingSword] = 1,
            [Stat.GainPowerChargeForEachSecondChannelingSpell] = 1,
            [Stat.LosePctOfLifeAndEnergyShieldWhenYouUseAChaosSkill] = 5,
            [Stat.PermanentDamagePlusPctPerSecondOfFreeze] = 5,
            [Stat.RecoverXLifeWhenFortificationExpiresPerFortificationLost] = 50,
            [Stat.DamageOverTimeTakenPlusPctWhileYouHaveAtLeast20Fortification] = -15,
            [Stat.SabotuerMinesApplyDamageTakenPlusPctToNearbyEnemiesUpTo10Pct] = 2,
            [Stat.SabotuerMinesApplyDamagePlusPctToNearbyEnemiesUpToMinus10Pct] = -2,
            [Stat.MinesInvulnerable] = 1,
            [Stat.Recover1LifePerXLifeRegenerationPerMinuteEvery4Seconds] = 60,
            [Stat.GainAdrenalineForXMsPer100MsStunDurationOnYou] = 1000,
            [Stat.SpellSuppressionChancePctPerHitSuppressedRecently] = 2,
            [Stat.SpellDamagePctSuppressedPerHitSuppressedRecently] = 1,
            [Stat.ArmourPlusPctPerRetaliationUsedInPast10Seconds] = 25,
            [Stat.WarcryGrantXRagePer5Power] = 2,
            [Stat.DamageTakenPlusPctFinalIfYouHaveAnActiveTotemFromAbyssBloodline] = -8,
            [Stat.LocalDisplayTriggerBrineTorrent] = 1,
            [Stat.GrantsACrabArm] = 1,
        };

        Assert.Equal(20000.0, Game.EffectiveArmourAgainstRangedAttack(stats, 10000, rangedAttack: true), 9);
        Assert.Equal(10000.0, Game.EffectiveArmourAgainstRangedAttack(stats, 10000, rangedAttack: false), 9);

        Assert.Equal(800.0, Game.StepArmourEvasionLifeRegenPulseLocked(player, stats, 5000, 3000, 10.0), 9);
        Assert.Equal(0.0, Game.StepArmourEvasionLifeRegenPulseLocked(player, stats, 5000, 3000, 12.0), 9);
        Assert.Equal(800.0, Game.StepArmourEvasionLifeRegenPulseLocked(player, stats, 5000, 3000, 14.0), 9);

        Assert.Equal(100, Game.ArmourBonusIfNotHitRecentlyPct(stats, hitRecently: false));
        Assert.Equal((true, false), Game.HelmetArmourEvasionImmunities(stats, helmetArmour: 100, helmetEvasion: 300));
        Assert.Equal((false, true), Game.HelmetArmourEvasionImmunities(stats, helmetArmour: 300, helmetEvasion: 100));
        Assert.Equal(50.0, Game.EnergyShieldRecoveryFromPhysicalHit(stats, 1000), 9);
        Assert.Equal(30, Game.EvasionWhileHavingEnergyShieldPct(stats, 100));

        Game.NoteEsRechargeStartedLocked(player, 20.0);
        Assert.Equal(50, Game.EvasionIfEsRechargeStartedRecentlyPct(player, stats, 21.5));
        Assert.Equal(0, Game.EvasionIfEsRechargeStartedRecentlyPct(player, stats, 23.0));

        Assert.Equal(15, Game.MaximumLifeIfNoLifeTagsOnBodyArmourPct(stats, bodyArmourHasLifeMod: false));
        Assert.Equal((true, -500), Game.StanceSwapMasteryParams(stats));
        Assert.Equal(16, Game.DaggerSuppressionChancePct(stats, 2));
        Assert.True(Game.MaceAndSceptreHitsCrush(stats, true));
        Assert.Equal(20, Game.DoubleAttackDamageChanceSlowWeaponPct(stats, 1.2));
        Assert.Equal(3500, Game.SwordOffHandAccuracy(stats, true, 3500, 1200));

        Assert.Equal(0, Game.StepChannelingPowerChargeMasteryLocked(player, stats, true, 30.0));
        Assert.Equal(2, Game.StepChannelingPowerChargeMasteryLocked(player, stats, true, 32.3));
        Assert.Equal(0, Game.StepChannelingPowerChargeMasteryLocked(player, stats, false, 33.0));

        Assert.Equal((200, 50), Game.ChaosSkillSelfResourceLoss(stats, true, 4000, 1000));
        Assert.Equal(15, Game.PermanentDamageTakenPerSecondFrozenPct(stats, 3));
        Assert.Equal(1000, Game.FortificationExpireLifeRecovery(stats, 20));
        Assert.Equal(-15, Game.Fortify20DotTakenDeltaPct(stats, 20));
        Assert.Equal((10, -10, true), Game.MineMasteryAuraEffects(stats, 8));

        Assert.Equal(10, Game.StepLifeRegenPulseEvery4SecondsLocked(player, stats, 600, 40.0));
        Assert.Equal(0, Game.StepLifeRegenPulseEvery4SecondsLocked(player, stats, 600, 42.0));

        Assert.Equal(3.5, Game.ApplyStunAdrenalineLocked(player, stats, 350, 50.0), 9);
        Assert.True(Game.HasWave12StunAdrenaline(player, 52.0));
        Assert.False(Game.HasWave12StunAdrenaline(player, 54.0));

        Game.NoteSuppressedHitLocked(player, 60.0);
        Game.NoteSuppressedHitLocked(player, 61.0);
        Assert.Equal((4, 2), Game.RecentSuppressedHitMasteryDeltas(player, stats, 62.0));

        Game.NoteRetaliationUsedLocked(player, 70.0);
        Game.NoteRetaliationUsedLocked(player, 75.0);
        Assert.Equal(50, Game.ArmourPerRetaliationPast10sPct(player, stats, 78.0));

        Assert.Equal(10, Game.WarcryRageGainedFromPower(stats, 25));
        Assert.Equal((-8, false), Game.AbyssalBloodlineEffects(stats, hasActiveAbyssTotem: true));
        Assert.Equal((true, true, false, false), Game.BrinerotBloodlineFlags(stats));

        // Verify CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments mastery in PlayerElementalAilments.
        var ailments = new PlayerElementalAilments();
        var hit = DamagePacket.Of(DamageType.Fire, 1000, 1000);
        int NoCritAilments(uint s) => s == Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments ? 1 : 0;
        ailments.Apply(hit, hit, critical: true, maxLife: 2000, now: 1.0, NoCritAilments, new Random(1));
        Assert.False(ailments.Snapshot(1.0).Ignite);

        ailments.Apply(hit, hit, critical: true, maxLife: 2000, now: 2.0, _ => 0, new Random(1));
        Assert.True(ailments.Snapshot(2.0).Ignite);
    }
}

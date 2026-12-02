using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave11And13Tests
{
    static void EnsureFormulasLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Wave13_zero_alloc_hot_paths_and_360_plus_table_formulas()
    {
        EnsureFormulasLoaded();

        // Warmup JIT & thread-static formula buffers.
        for (int i = 0; i < 10; i++)
        {
            _ = Tinctures.ComputeEffectMultiplier(135);
            _ = Tinctures.ComputeDebuffInterval(0.7, 25, 20, 0);
            _ = UtilityFlasks.ComputeDurationSeconds(6.0, 35, 20, 20, -25);
            _ = Flasks.ComputeGainedCharges(12, 50, 7);
            _ = ItemModStats.Scale(42, 25);
            _ = MonsterElementalAilments.ComputeEffectModifier(60, 0, 25);
            _ = MonsterIgnites.ComputeEffectiveSeconds(4.0, 1.35, 0.7);
            _ = MonsterContagion.ComputeSegmentDamage(450, 0.2, 0.75);
            _ = MonsterEssenceDrain.ComputeSegmentLeech(300, 50);
            _ = TotemState.ComputeRedirectShare(1000, 20, 800);
            _ = Charges.ComputeMinimumClamped(1, 1, 3);
            _ = RecoupRecovery.ComputeSegmentGain(10.5, 14.0, 10.0, 25.0);
            _ = PlayerHitDamage.ComputeSpellScaleFactor(150, 1.4, 1.12);
            _ = LeechLimits.ComputeMaxPerInstance(5000, 1200);
            _ = LeechRecoveryState.ComputeAccruedRecovery(0.05, 100, 1.5, 1000, 1.2);
            _ = Game.ComputeDamageVsCursedPerCurse(15, 2);
            _ = Game.ComputeAbyssJewelScaledStat(35, 50);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Tinctures.ComputeDebuffInterval(0.7, 25, 20, 0);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = UtilityFlasks.ComputeDurationSeconds(6.0, 35, 20, 20, -25);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = ItemModStats.Scale(42, 25);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = MonsterElementalAilments.ComputeEffectModifier(60, 0, 25);
        long b4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = PlayerHitDamage.ComputeSpellScaleFactor(150, 1.4, 1.12);
        long b5 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = LeechRecoveryState.ComputeAccruedRecovery(0.05, 100, 1.5, 1000, 1.2);
        long b6 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeAbyssJewelScaledStat(35, 50);
        long b7 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L, 0L, 0L),
            (b1 - b0, b2 - b1, b3 - b2, b4 - b3, b5 - b4, b6 - b5, b7 - b6));

        // Spot-check key Wave 13 table-driven formulas.
        Assert.Equal(1.35, Tinctures.ComputeEffectMultiplier(135), 12);
        Assert.Equal(100.0, Tinctures.BurnPerSecond(5, 2000, 0), 12);
        Assert.Equal(60.0, Tinctures.BurnPerSecond(5, 2000, 2), 12);
        Assert.Equal(19, Flasks.ComputeGainedCharges(12, 50, 7));
        Assert.Equal(50, Flasks.ComputeGainedCharges(48, 50, 7));
        Assert.Equal(52, ItemModStats.Scale(42, 25));
        Assert.Equal(36, ItemModStats.ComputeShieldBlock(false, 25, 5, 20));
        Assert.Equal(0, ItemModStats.ComputeShieldBlock(true, 25, 5, 20));
        Assert.Equal(64, ItemModStats.ComputeModLevelRequirement(80));
        Assert.Equal(40, MonsterElementalAilments.ComputeChillCap(40));
        Assert.Equal(30, MonsterElementalAilments.ComputeChillCap(0));
        Assert.Equal(105, MonsterElementalAilments.ComputeShockCap(true, 15));
        Assert.Equal(200, TotemState.ComputeRedirectShare(1000, 20, 800));
        Assert.Equal(150, TotemState.ComputeRedirectShare(1000, 20, 150));
        Assert.Equal(600.0, LeechLimits.ComputeMaxPerInstance(5000, 1200), 12);
        Assert.Equal(30, Game.ComputeDamageVsCursedPerCurse(15, 2));
        Assert.Equal(52, Game.ComputeAbyssJewelScaledStat(35, 50));
        Assert.Equal(250, Game.ComputeLose10PctMaxMana(2500));
    }

    [Fact]
    public void Wave11_jewels_abyss_synth_flask_and_rare_combat_mods_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var area = player.Area;
        player.Pools = new(60, 4000, 1200, 1000, 0);
        player.PlayerMana = 500;
        player.Walk.Place(100, 100, 10.0);

        // 1. Jewel + Synthesised Implicits: Vaal damage transfer + spell/attack typed damage + non-channelling mana cost
        var chaosStats = new Dictionary<uint, int>
        {
            [Stat.VaalSkillDamagePlusPct] = 60,
            [Stat.AdditiveVaalSkillDamageModifiersApplyToAllSkills] = 1,
            [Stat.PhysicalDamageWithAttackSkillsPlusPct] = 25,
            [Stat.FireDamageWithSpellSkillsPlusPct] = 30,
            [Stat.ChaosDamageWithSpellSkillsPlusPct] = 40,
            [Stat.BaseManaCostPlusWithNonChannellingSkills] = -7,
        };
        int Get(uint s) => chaosStats.GetValueOrDefault(s);
        Assert.Equal(60, DamageStats.GlobalDamageIncrease(Get));
        Assert.Equal(85, DamageStats.AttackIncrease(Get, DamageType.Physical, melee: false));

        var rawFireSpell = DamagePacket.Of(DamageType.Fire, 100, 100);
        var spellPacket = PlayerHitDamage.Resolve(rawFireSpell, Get, new DamageConversion(), spell: true);
        // Global (+60 from Vaal transfer) + FireDamageWithSpellSkillsPlusPct (+30) = +90% -> 190
        Assert.Equal(190.0, spellPacket[DamageType.Fire].Min, 6);

        var rawChaosSpell = DamagePacket.Of(DamageType.Chaos, 100, 100);
        var chaosPacket = PlayerHitDamage.Resolve(rawChaosSpell, Get, new DamageConversion(), spell: true);
        // Global (+60) + ChaosDamageWithSpellSkillsPlusPct (+40) = +100% -> 200
        Assert.Equal(200.0, chaosPacket[DamageType.Chaos].Min, 6);

        Assert.Equal(-7, ManaRecoveryRules.FlatManaCost(Get, channelled: false));
        Assert.Equal(0, ManaRecoveryRules.FlatManaCost(Get, channelled: true));

        // 3. Abyss Jewel mods: vs Abyssal monsters + Enemies you Wither have -X% all resistances
        var abyssEnemy = new SpawnedMonster("Metadata/Monsters/LeagueAbyss/AbyssLich", new(115, 100, 0), 0, 0, 5000) { Hostile = true };
        var normalEnemy = new SpawnedMonster("Metadata/Monsters/Skeletons/Skeleton", new(120, 100, 0), 0, 0, 5000) { Hostile = true };
        var abyssStats = new Dictionary<uint, int>
        {
            [Stat.DamagePlusPctVsAbyssalMonsters] = 20,
            [Stat.MinionDamagePlusPctVsAbyssalMonsters] = 25,
            [Stat.AdditionalPhysicalDamageReductionPctVsAbyssalMonsters] = 8,
            [Stat.EnemiesYouWitherHaveAllResistancesPct] = -6,
        };
        Assert.Equal(20, Game.AbyssalDamageIncrease(abyssStats, abyssEnemy));
        Assert.Equal(0, Game.AbyssalDamageIncrease(abyssStats, normalEnemy));
        Assert.Equal(25, Game.AbyssalMinionDamageIncrease(abyssStats, abyssEnemy));
        Assert.Equal(8, Game.AbyssalPhysicalReductionPct(abyssStats, abyssEnemy));
        Assert.Equal(0, Game.WitherEnemyAllResistancesDelta(abyssStats, abyssEnemy, 10.0));
        Game.ApplyWitherStacksLocked(abyssEnemy, 1, 2.0, _ => 0, 10.0, null, new Random(1));
        Assert.Equal(-6, Game.WitherEnemyAllResistancesDelta(abyssStats, abyssEnemy, 10.5));

        // 4. Flask mods: Hinder nearby on use if not full mana + Recharge on take crit (100ms CD) + legacy leech
        area.Monsters[1] = abyssEnemy;
        area.Grid.Set(new(1), (115, 100));
        var flaskStats = new Dictionary<uint, int>
        {
            [Stat.LocalFlaskHinderNearbyEnemiesPctFor4SecondsIfNotOnFullMana] = 100,
            [Stat.LocalRechargeOnTakeCrit] = 1,
            [Stat.OldDoNotUseLocalFlaskLifeLeechPctWhileHealing] = 3,
        };
        Assert.Equal(1, Game.TryFlaskHinderNearbyLocked(player, area, flaskStats, 10.0, new Random(1)));
        Assert.True(abyssEnemy.HinderedUntil >= 14.0);
        player.PlayerMana = player.Pools.Mana;
        Assert.Equal(0, Game.TryFlaskHinderNearbyLocked(player, area, flaskStats, 10.0, new Random(1)));

        Assert.True(Game.TryFlaskRechargeOnTakeCritLocked(player, flaskStats, 10.0));
        Assert.False(Game.TryFlaskRechargeOnTakeCritLocked(player, flaskStats, 10.05));
        Assert.True(Game.TryFlaskRechargeOnTakeCritLocked(player, flaskStats, 10.12));
        Assert.Equal(3, Game.LegacyFlaskLifeLeechWhileHealingPct(flaskStats));

        // 5. Rare Essence / Influence / Abyssal Socket / Kalandra mods
        var rareStats = new Dictionary<uint, int>
        {
            [Stat.LocalItemDropsOnDeathIfEquippedByAnimateArmour] = 1,
            [Stat.LocalChanceForPoisonDamagePlus100PctFinalInflictedWithThisWeapon] = 100,
            [Stat.LocalChanceForBleedingDamagePlus100PctFinalInflictedWithThisWeapon] = 100,
            [Stat.LocalDisplayFireBurstOnHitPct] = 100,
            [Stat.EssenceBuffElementalDamageTakenPlusPct] = -15,
            [Stat.EssenceBuffGroundFireDamageToDealPerSecond] = 500,
            [Stat.EssenceBuffGroundFireDurationMs] = 3000,
            [Stat.MovementSpeedPlusPctWhileOnBurningChilledShockedGround] = 12,
            [Stat.ProjectilesChainAnyNumberOfAdditionalTimesAtCloseRange] = 1,
            [Stat.LocalLeftRingSlotSupportAnticipationRapidFireCount] = 2,
            [Stat.MagicFlaskEffectPlusPctIfNoFlasksAdjacent] = 20,
            [Stat.SpellCriticalStrikeChancePlusPctIfRemovedMaximumNumberOfSeals] = 50,
            [Stat.FireResistanceCannotBePenetrated] = 1,
            [Stat.HierophantGainArcaneSurgeOnManaUseThreshold] = 200,
            [Stat.Local1PctOfPhysicalToAddAsFireDamagePerXPctLifeReserved] = 5,
            [Stat.LocalSocketedRareSearchingJewelEffectPlusPct] = 75,
            [Stat.LifeDegenerationPctPerMinuteNotInGrace] = 120,
            [Stat.EnergyShieldDegenerationPctPerMinuteNotInGrace] = 60,
            [Stat.EnemyPhysicalDamagePctAsExtraFireVsYou] = 25,
            [Stat.FromSelfMinimumAddedColdDamageTakenPerFrenzyCharge] = 10,
            [Stat.FromSelfMaximumAddedColdDamageTakenPerFrenzyCharge] = 20,
            [Stat.Lose10PctOfMaximumManaOnSkillUsePctChance] = 100,
            [Stat.EnemyLifeLeechFromPhysicalDamagePermyriad] = 100,
            [Stat.EnemyLifeLeechFromChaosDamagePermyriad] = 200,
        };
        Assert.True(Game.AnimateGuardianDropsItemOnDeath(rareStats));
        Assert.Equal(2.0, Game.RollWeaponDoublePoisonFactor(rareStats, new Random(1)), 12);
        Assert.Equal(2.0, Game.RollWeaponDoubleBleedingFactor(rareStats, new Random(1)), 12);
        Assert.Equal(100, Game.EssenceFireBurstOnHitChance(rareStats));
        Assert.Equal((-15, 500, 3.0), Game.EssenceBuffParams(rareStats));
        Assert.Equal(12, Game.MovementSpeedOnElementalGroundPct(rareStats, onElementalGround: true));
        Assert.Equal(0, Game.MovementSpeedOnElementalGroundPct(rareStats, onElementalGround: false));
        Assert.True(Game.HasCloseRangeInfiniteChain(rareStats, distanceCells: 10.0));
        Assert.False(Game.HasCloseRangeInfiniteChain(rareStats, distanceCells: 60.0));
        Assert.Equal(2, Game.LeftRingAnticipationRapidFireCount(rareStats));
        Assert.Equal(20, Game.MagicFlaskEffectNoAdjacentBonusPct(rareStats, hasAdjacentFlask: false));
        Assert.Equal(0, Game.MagicFlaskEffectNoAdjacentBonusPct(rareStats, hasAdjacentFlask: true));
        Assert.Equal(50, Game.UnleashMaxSealsCritChancePct(rareStats, removedMaxSeals: true));
        Assert.True(Game.PlayerResistanceCannotBePenetrated(rareStats, DamageType.Fire));
        Assert.False(Game.PlayerResistanceCannotBePenetrated(rareStats, DamageType.Cold));

        Assert.False(Game.StepHierophantArcaneSurgeManaSpendLocked(player, rareStats, 120, 10.0));
        Assert.True(Game.StepHierophantArcaneSurgeManaSpendLocked(player, rareStats, 100, 10.5));
        Assert.True(Game.HasHierophantManaSpendArcaneSurge(player, 14.0));
        Assert.False(Game.HasHierophantManaSpendArcaneSurge(player, 15.0));

        Assert.Equal(10, Game.LocalPhysAsExtraFirePerLifeReservedPct(rareStats, reservedLifePct: 52));
        Assert.Equal(75, Game.SocketedAbyssJewelEffectBonusPct(rareStats, isRare: true, Game.AbyssJewelKind.Searching));
        Assert.Equal(0, Game.SocketedAbyssJewelEffectBonusPct(rareStats, isRare: false, Game.AbyssJewelKind.Searching));

        // Kalandra negative mods
        Assert.Equal(0.0, Game.PlayerLifeDegenPerSecondNotInGrace(rareStats, 4000, inGrace: true), 12);
        Assert.Equal(80.0, Game.PlayerLifeDegenPerSecondNotInGrace(rareStats, 4000, inGrace: false), 12);
        Assert.Equal(10.0, Game.PlayerEsDegenPerSecondNotInGrace(rareStats, 1000, inGrace: false), 12);
        Assert.Equal(25, Game.EnemyPhysicalAsExtraFireVsSelfPct(rareStats));
        var coldPerFrenzy = Game.SelfAddedColdDamageTakenPerFrenzy(rareStats, currentFrenzyCharges: 4);
        Assert.Equal(40.0, coldPerFrenzy.Min, 12);
        Assert.Equal(80.0, coldPerFrenzy.Max, 12);
        Assert.Equal(120, Game.RollLose10PctMaxManaOnSkillUse(rareStats, 1200, new Random(1)));
        Assert.Equal(14.0, Game.EnemyPhysChaosLeechFromPlayerHit(1000, 200, rareStats), 12);
    }
}

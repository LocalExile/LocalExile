using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave10And12Tests
{
    static void EnsureFormulasLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Wave12_zero_alloc_hot_paths_and_300_plus_table_formulas()
    {
        EnsureFormulasLoaded();

        // Warmup JIT & thread-static formula buffers.
        for (int i = 0; i < 10; i++)
        {
            _ = TargetAccuracy.AgainstTarget(2400, 40, 50, true, true, 15);
            _ = Progression.ComputeMonsterExperience(1200, 100, 3.5, 0.9, 1.0, 1.0);
            _ = HitResistances.ComputeFinalValue(75, true, 15);
            _ = EnergyShield.ComputeAbsorbed(800, 500, false);
            _ = PlayerHitRecovery.ComputeStunThreshold(4000, 1000, 60, 20);
            _ = FlaskRecovery.ComputeOverTime(1200, 50, 25);
            _ = ItemDrops.EffectivePlayerIiq(100);
            _ = ItemDrops.GoldBaseForLevel(83);
            _ = WardState.ComputeAbsorbed(1200, 900, 100);
            _ = AilmentPanelStats.ComputeDotMultiplier(false, 180, 45);
            _ = Game.ComputeCorpseMasteryLifeRecovery(4000, 5);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = TargetAccuracy.AgainstTarget(2400, 40, 50, true, true, 15);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Progression.ComputeMonsterExperience(1200, 100, 3.5, 0.9, 1.0, 1.0);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = EnergyShield.ComputeAbsorbed(800, 500, false);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = PlayerHitRecovery.ComputeStunThreshold(4000, 1000, 60, 20);
        long b4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = ItemDrops.EffectivePlayerIiq(100);
        long b5 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = AilmentPanelStats.ComputeDotMultiplier(false, 180, 45);
        long b6 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeCorpseMasteryLifeRecovery(4000, 5);
        long b7 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L, 0L, 0L),
            (b1 - b0, b2 - b1, b3 - b2, b4 - b3, b5 - b4, b6 - b5, b7 - b6));

        // Spot-check key Wave 12 formulas.
        Assert.Equal(5796, TargetAccuracy.AgainstTarget(2400, 40, 50, true, true, 15));
        Assert.Equal(3780u, Progression.ComputeMonsterExperience(1200, 100, 3.5, 0.9, 1.0, 1.0));
        Assert.Equal(99, Progression.PassivePoints(100, 1));
        Assert.Equal(-90.0, HitResistances.ComputeFinalValue(75, true, 15), 12);
        Assert.Equal(500u, EnergyShield.ComputeAbsorbed(800, 500, false));
        Assert.Equal(0u, EnergyShield.ComputeAbsorbed(800, 500, true));
        Assert.Equal(5520.0, PlayerHitRecovery.ComputeStunThreshold(4000, 1000, 60, 20), 10);
        Assert.Equal(750.0, FlaskRecovery.ComputeOverTime(1200, 50, 25), 10);
        Assert.Equal(100.0 / 150.0, ItemDrops.EffectivePlayerIiq(100), 12);
        Assert.Equal(80.0, ItemDrops.EffectivePlayerIir(100), 12);
        Assert.Equal(200, Game.ComputeCorpseMasteryLifeRecovery(4000, 5));
        Assert.Equal(30, Game.ComputeAilmentTypesDoubleDamageChance(10, 3));
        Assert.Equal(0.75, Game.ComputeExtinguishedDamageFactor(true), 12);
        Assert.Equal(1.0, Game.ComputeExtinguishedDamageFactor(false), 12);
        Assert.Equal(0.5, Game.ComputeNearbyEnemyRegenFactor(-50), 12);
    }

    [Fact]
    public void Wave10_masteries_charges_regen_flask_link_corpse_and_unholy_might_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var area = player.Area;
        player.Pools = new(60, 2000, 500, 500, 0);
        player.PlayerLife = 1000;
        player.Walk.Place(100, 100, 10.0);
        var nearEnemy = new SpawnedMonster("near", new(120, 100, 0), 0, 0, 2000) { Hostile = true };
        var farEnemy = new SpawnedMonster("far", new(300, 100, 0), 0, 0, 2000) { Hostile = true };

        // Link Masteries: beam blocks elemental ailments + additional link targets.
        var linkStats = new Dictionary<uint, int>
        {
            [Stat.LinkSkillsEnemiesInBeamAoeCannotInflictElementalAilments] = 1,
            [Stat.LinkToXAdditionalRandomAllies] = 2,
        };
        Assert.True(Game.LinkBeamBlocksElementalAilment(linkStats, enemyInLinkBeam: true));
        Assert.False(Game.LinkBeamBlocksElementalAilment(linkStats, enemyInLinkBeam: false));
        Assert.Equal(2, Game.AdditionalLinkTargets(linkStats));
        Game.SetLinkBeamActive(player, true);
        Assert.True(Game.HasActiveLinkBeam(player));
        Game.SetLinkBeamActive(player, false);
        Assert.False(Game.HasActiveLinkBeam(player));

        // Recovery Mastery: consume nearby corpse every 3s for 5% max life (100 life).
        var corpseStats = new Dictionary<uint, int>
        {
            [Stat.ConsumeNearbyCorpseEvery3SecondsToRecoverPctMaximumLife] = 5,
        };
        Assert.Equal(0, Game.StepCorpseRecoveryMasteryLocked(player, corpseStats, 10.0, corpseNearby: false));
        Assert.Equal(100, Game.StepCorpseRecoveryMasteryLocked(player, corpseStats, 10.0, corpseNearby: true));
        Assert.Equal(1100u, player.PlayerLife);
        Assert.Equal(0, Game.StepCorpseRecoveryMasteryLocked(player, corpseStats, 12.0, corpseNearby: true));
        Assert.Equal(100, Game.StepCorpseRecoveryMasteryLocked(player, corpseStats, 13.0, corpseNearby: true));
        Assert.Equal(1200u, player.PlayerLife);

        // Staff Mastery: Unholy Might on Block (3s default or ms duration).
        var blockStats = new Dictionary<uint, int>
        {
            [Stat.ChanceToGainUnholyMightOnBlockPct] = 100,
            [Stat.ChanceToGainUnholyMightOnBlockMs] = 4000,
        };
        Assert.True(Game.TryGainUnholyMightOnBlockLocked(player, blockStats, 20.0, new Random(1)));
        Assert.True(Game.HasUnholyMightFromBlock(player, 23.5));
        Assert.False(Game.HasUnholyMightFromBlock(player, 24.5));

        // Nearby checks (no mastery active yet -> false / 1.0x).
        Assert.False(Game.NearbyPlayerBlocksMonsterChargesLocked(area, nearEnemy, 10.0));
        Assert.Equal(1.0, Game.NearbyPlayerEnemyRegenFactorLocked(area, nearEnemy, 10.0), 12);
        Assert.Equal(1.0, Game.NearbyPlayerEnemyRegenFactorLocked(area, farEnemy, 10.0), 12);
    }

    [Fact]
    public void Wave10_eldritch_implicits_and_rare_essence_kalandra_combat_mods_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var enemy = new SpawnedMonster("foe", new(110, 100, 0), 0, 0, 5000) { Hostile = true };

        // Eater of Worlds implicit: Extinguish on Hit (25% less damage for 4s).
        var eldritchStats = new Dictionary<uint, int>
        {
            [Stat.ExtinguishOnHitPctChance] = 100,
            [Stat.GloveImplicitGainRageOnAttackHitCooldownMs] = 1200,
        };
        Assert.Equal(1.0, Game.MonsterExtinguishedDamageFactor(enemy, 10.0), 12);
        Assert.True(Game.TryExtinguishOnHitLocked(player, enemy, eldritchStats, 10.0, new Random(1)));
        Assert.True(Game.IsMonsterExtinguished(enemy, 13.5));
        Assert.Equal(0.75, Game.MonsterExtinguishedDamageFactor(enemy, 13.5), 12);
        Assert.False(Game.IsMonsterExtinguished(enemy, 14.5));
        Assert.Equal(1.0, Game.MonsterExtinguishedDamageFactor(enemy, 14.5), 12);

        // Eldritch glove implicit: Gain 1 Rage on Attack Hit with cooldown in ms.
        Assert.Equal(1, Game.TryGloveImplicitRageOnAttackHitLocked(player, eldritchStats, 10.0));
        Assert.Equal(0, Game.TryGloveImplicitRageOnAttackHitLocked(player, eldritchStats, 10.8));
        Assert.Equal(1, Game.TryGloveImplicitRageOnAttackHitLocked(player, eldritchStats, 11.2));

        // Essence Quiver pierce bonuses (+1 and +2).
        var rareStats = new Dictionary<uint, int>
        {
            [Stat.QuiverProjectilesPierce1AdditionalTarget] = 1,
            [Stat.QuiverProjectilesPierce2AdditionalTargets] = 1,
            [Stat.AilmentTypesApplyEnemyChanceToDealDoubleDamagePctAgainstSelf] = 8,
            [Stat.FromSelfMinimumAddedAttackFireDamageTaken] = 10,
            [Stat.FromSelfMaximumAddedAttackFireDamageTaken] = 25,
            [Stat.FromSelfMinimumAddedAttackPhysicalDamageTaken] = 5,
            [Stat.FromSelfMaximumAddedAttackPhysicalDamageTaken] = 15,
            [Stat.EnemyLifeLeechFromFireDamagePermyriad] = 200,
            [Stat.EnemyLifeLeechFromColdDamagePermyriad] = 150,
            [Stat.EnemyLifeLeechFromLightningDamagePermyriad] = 100,
            [Stat.ManaDegenerationPerMinuteNotInGrace] = 600,
            [Stat.ChaosDamageWithAttackSkillsPlusPct] = 42,
            [Stat.DamageOverTimeMultiplierPlusWithAttacks] = 18,
        };
        Assert.Equal(3, Game.QuiverBonusPierceTargets(rareStats));

        // Essence mod: Double damage chance per distinct ailment type on enemy.
        enemy.Ignites.Add(10.0, 50.0, 4.0);
        enemy.Bleeds.Add(10.0, 40.0, 5.0);
        enemy.Poisons.Add(10.0, 30.0, 2.0);
        Assert.Equal(24, Game.AilmentTypesDoubleDamageChanceOnTarget(rareStats, enemy, 10.5));

        // Kalandra negative mods: flat added attack damage taken, enemy ele leech, mana degen.
        var addedTaken = Game.SelfAddedAttackDamageTaken(rareStats);
        Assert.Equal(new DamageRange(10, 25), addedTaken[DamageType.Fire]);
        Assert.Equal(new DamageRange(5, 15), addedTaken[DamageType.Physical]);
        Assert.Equal(45.0, Game.EnemyElementalLeechFromPlayerHit(1000, 1000, 1000, rareStats), 10);
        Assert.Equal(10.0, Game.PlayerManaDegenPerSecond(rareStats, inGrace: false), 10);
        Assert.Equal(0.0, Game.PlayerManaDegenPerSecond(rareStats, inGrace: true), 10);

        // Chaos damage with attack skills wired directly in DamageStats.AttackIncrease.
        Assert.Equal(42.0, DamageStats.AttackIncrease(k => rareStats.GetValueOrDefault(k), DamageType.Chaos, melee: false), 10);
    }
}

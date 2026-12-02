using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave7And9Tests
{
    static void EnsureFormulasLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Zero_alloc_quantities_and_monster_blocks_hot_paths()
    {
        EnsureFormulasLoaded();
        var blocker = new SpawnedMonster("blocker", new(100, 100, 0), 0, 0, 1000)
        {
            Mods = new([], [], new(new Dictionary<uint, int>
            {
                [Stat.MonsterBaseBlockPct] = 75,
                [Stat.BaseSpellBlockPct] = 50,
            })),
        };
        var rng = new Random(7);
        var skill = new Dictionary<uint, int> { [Stat.SupportReduceEnemyBlockAndSpellBlockPct] = 20 };
        var attacker = new Dictionary<uint, int> { [Stat.GlobalReduceEnemyBlockPct] = 10 };

        // Warmup JIT & thread-static formula buffers.
        for (int i = 0; i < 10; i++)
        {
            _ = Game.MonsterBlocks(blocker, rng, spell: false, now: 1.0, skill, attacker);
            _ = DamageModel.EffectiveBlockChance(50, lucky: true, unlucky: false);
            _ = DamageModel.Mitigate(1000, 75, 75);
            _ = PetrifiedBlood.SplitHitLoss(500, 2000, 400, 40, 80);
            _ = VaalSoulCost.ComputeRequired(50, -20, 0, noSouls: false, shepherd: true);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.MonsterBlocks(blocker, rng, spell: false, now: 1.0, skill, attacker);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = DamageModel.EffectiveBlockChance(50, lucky: true, unlucky: false);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = DamageModel.Mitigate(1000, 75, 75);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = PetrifiedBlood.SplitHitLoss(500, 2000, 400, 40, 80);
        long b4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = VaalSoulCost.ComputeRequired(50, -20, 0, noSouls: false, shepherd: true);
        long b5 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L), (b1 - b0, b2 - b1, b3 - b2, b4 - b3, b5 - b4));
    }

    [Fact]
    public void Wave7_dissolution_bitter_instinct_blood_price_and_corrosion_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Pools = new(60, 2000, 500, 500, 0);
        player.PlayerLife = 2000;
        var stats = new Dictionary<uint, int>
        {
            [Stat.ReserveLifeInsteadOfLossFromDamageForXMs] = 2000,
            [Stat.RetaliationSkillsBecomeUsableEveryXMs] = 4000,
            [Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct] = 8,
            [Stat.AttacksCorrosionOnHitPct] = 100,
            [Stat.AddXGraspingVinesOnHit] = 3,
            [Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines] = 3,
        };

        // Bitter Instinct: opens periodic retaliation window every 4s.
        Assert.True(Game.BitterInstinctRetaliationUsable(player, stats, 10.0));
        Assert.False(Game.BitterInstinctRetaliationUsable(player, stats, 12.5));
        Assert.True(Game.BitterInstinctRetaliationUsable(player, stats, 14.0));

        // Dissolution of the Flesh / Dissolution ascendancy: reserves life instead of losing it, then releases after 2s.
        Assert.True(Game.TryDissolutionReserveDamageLocked(player, 600, stats, 10.0));
        Assert.Equal(600u, Game.DissolutionReservedLife(player, 11.0));
        Assert.Equal(1400u, player.PlayerLife);
        Game.AdvanceWave7EffectsLocked(player, 11.0, 12.1, stats);
        Assert.Equal(0u, Game.DissolutionReservedLife(player, 12.1));

        // Blood Price / Enervating Presence: reserves 8% of nearby enemy's life.
        var enemy = new SpawnedMonster("target", new(105, 100, 0), 0, 0, 1000) { Hostile = true, Rarity = MonsterRarity.Rare };
        player.Walk.Place(100, 100, 10.0);
        Assert.Equal(920u, Game.ApplyNearbyEnemyLifeReservation(player, enemy, stats, 10.0));

        // Ceaseless Feast (Corrosion) + Roots of the Grove (Grasping Vines -> all damage poisons at >= 3 vines).
        Game.OnWave7PlayerHitMonsterLocked(player, enemy, stats, isAttack: true, isChaosSkill: false,
            isCrit: false, isShieldAttackFirstTarget: false, inflictedElementalAilment: false, 10.0);
        Assert.Equal((5000, 1000), Game.MonsterCorrosionPenalties(enemy, 10.5));
        Assert.Equal(3, Game.Wave7MonsterGraspingVines(enemy, 10.5));
        Assert.True(Game.AllDamagePoisonsMonsterByVines(enemy, stats, 10.5));
    }

    [Fact]
    public void Wave7_curses_fated_end_felbog_fang_chalice_and_last_rites_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var enemy = new SpawnedMonster("cursed", new(105, 100, 0), 0, 0, 2000) { Hostile = true };
        var stats = new Dictionary<uint, int>
        {
            [Stat.NonAuraHexesGain20PctEffectPerSecond] = 1,
            [Stat.HexesExpireOnReaching200PctEffect] = 1,
            [Stat.WhileCurseIs25PctExpiredHinderEnemyPct] = 30,
            [Stat.WhileCurseIs75PctExpiredEnemyDamageTakenPlusPct] = 35,
            [Stat.DealChaosDamagePerSecondFor8SecondsOnCurse] = 700,
            [Stat.MarkedEnemyAccuracyRatingPlusPct] = -25,
            [Stat.CursedEnemiesAreExorcisedOnKill] = 1,
        };

        var hex = new MonsterCurses.Curse(player.Id, "Vulnerability", 1, 100, 1, 0.0, 10.0, Aura: false, Mark: false, new Dictionary<uint, int>());
        enemy.Curses.Put(hex, 2);

        // Fated End: +20%/sec up to 200% and expires at 10s.
        Assert.Equal((100, false), Game.FatedEndCurseScaling(hex, stats, 5.0));
        Assert.Equal((200, true), Game.FatedEndCurseScaling(hex, stats, 10.0));

        // The Felbog Fang: >=25% expired -> Hinder 30%, >=75% expired -> 35% increased damage taken.
        Assert.Equal((0, 0), Game.FelbogFangCurseBonuses(enemy, stats, 2.0));
        Assert.Equal((30, 0), Game.FelbogFangCurseBonuses(enemy, stats, 3.0));
        Assert.Equal((30, 35), Game.FelbogFangCurseBonuses(enemy, stats, 8.0));

        // Mark the Prey: -25% accuracy for marked enemies.
        var mark = new MonsterCurses.Curse(player.Id, "AssassinsMark", 2, 101, 2, 0.0, 20.0, Aura: false, Mark: true, new Dictionary<uint, int>());
        enemy.Curses.Put(mark, 2);
        Assert.Equal(-25, Game.MarkedEnemyAccuracyModifierPct(enemy, stats, 5.0));

        // Chalice of Horrors: applying curse inflicts 700 chaos DPS for 8s.
        Game.OnWave7CurseAppliedLocked(enemy, stats, 1.0);
        // Last Rites: killing cursed enemy exorcises corpse.
        Game.OnWave7KillLocked(player, enemy, 5.0, stats);
        Assert.True(Game.IsMonsterCorpseExorcised(enemy));
    }

    [Fact]
    public void Wave7_notables_shepherd_of_souls_slivertongue_and_skin_of_the_lords_work()
    {
        EnsureFormulasLoaded();

        // Shepherd of Souls (Yaomac's Accord / Forbidden Secrets): 80% less Vaal soul cost.
        Assert.Equal(50, VaalSoulCost.Required(50, _ => 0));
        Assert.Equal(10, VaalSoulCost.Required(50, k => k == Stat.KeystoneShepherdOfSouls ? 1 : 0));

        // Slivertongue + Arcing Shot projectile scaling.
        var projStats = new Dictionary<uint, int>
        {
            [Stat.CriticalStrikeChancePlusPctForForkingArrows] = 200,
            [Stat.CriticalStrikeMultiplierForArrowsThatPiercePlus] = 50,
            [Stat.ArrowDamagePlusPctMaxAsDistanceTravelledIncreases] = 50,
            [Stat.ArrowCriticalStrikeChancePlusPctMaxAsDistanceTravelledIncreases] = 100,
            [Stat.TrapDamagePenetratesPctElementalResistance] = 10,
            [Stat.AreaOfEffectPlusPctWithBowSkills] = 25,
            [Stat.PassiveSkillIgnitesFromStunningMeleeHitsDealDamagePlusPctFinal] = 50,
            [Stat.PassiveSkillHitsStunAsIfDealingMeleeFireDamagePlusPctFinal] = 100,
            [Stat.ImpaleEffectPlusPctForImpalesPast1000Millisecond] = 20,
            [Stat.CannotBeStunnedWhileUsingChaosSkill] = 1,
            [Stat.ChilledGroundEffectPlusPct] = 50,
        };
        var bonuses = Game.Wave7ArrowProjectileBonuses(projStats, isArrow: true, hasForked: true, hasPierced: true, distanceTravelled: 70.0);
        Assert.Equal((300, 50, 50), bonuses);
        Assert.Equal(10, Game.Wave7TrapElementalPenetration(projStats, isTrap: true));
        Assert.Equal(25, Game.Wave7BowAreaOfEffectPct(projStats, isBowSkill: true));
        Assert.Equal(50, Game.Wave7ConcussiveForceIgniteMorePct(projStats, meleeStunned: true));
        Assert.Equal(100, Game.Wave7ConcussiveForceFireStunMorePct(projStats, meleeFire: true));
        Assert.Equal(20, Game.Wave7DeliberateBrutalityImpaleEffectPct(projStats, impaleAgeSeconds: 1.5));
        Assert.True(Game.Wave7UnwaveringlyEvilStunImmune(projStats, usingChaosSkill: true));
        Assert.Equal(15, Game.Wave7ChilledGroundEffect(10, projStats));

        // Storm Weaver & Snowforged monster elemental multipliers.
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var enemy = new SpawnedMonster("elem", new(102, 100, 0), 0, 0, 1000) { Hostile = true };
        enemy.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4.0, 1.0, _ => 0, _ => 0);
        enemy.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4.0, 1.0, _ => 0, _ => 0);
        var elemStats = new Dictionary<uint, int>
        {
            [Stat.ShockAndFreezeApplyElementalDamageTakenPlusPct] = 10,
            [Stat.IgnitesAndChillApplyElementalResistancePlus] = -10,
        };
        Assert.Equal(10, Game.Wave7MonsterElementalDamageTakenPct(enemy, elemStats, 2.0));
        Assert.Equal(-10, Game.Wave7MonsterElementalResistanceMod(enemy, player, elemStats, 2.0));
    }

    [Fact]
    public void Wave7_the_vigil_threshold_jewel_parses_to_ally_fortify_stat()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var mods = Program.Items.Mods;
        var vigilMod = mods.ById("VigilantStrikeThresholdJewel__1");
        Assert.NotNull(vigilMod);
        var baseJewel = Program.Items.ById("Metadata/Items/Jewels/JewelStr");
        Assert.NotNull(baseJewel);
        var jewel = ItemCatalog.Create(baseJewel) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = [new ItemMod(ModSection.Explicit, vigilMod.Hash, [8])],
        };
        var (_, effects) = ThresholdJewels.Read(jewel, mods);
        Assert.Single(effects);
        Assert.Equal(Stat.VigilantStrikeAppliesToNearbyAlliesForXSeconds, effects[0].Key);
        Assert.Equal(40, effects[0].Required);
        Assert.Equal(8, effects[0].Value);
    }

    [Fact]
    public void Wave9_table_formulas_match_code_on_key_edge_cases()
    {
        EnsureFormulasLoaded();
        Assert.Equal(55, LowLife.Threshold(55, 35));
        Assert.Equal(35, LowLife.Threshold(0, 35));
        Assert.Equal(50, LowLife.Threshold(0, 0));
        Assert.Equal(1100u, PetrifiedBlood.LowLifeMaximum(2000, 55));
        Assert.Equal(16, PetrifiedBlood.ComputeLifeCost(40, 40));
        Assert.Equal(2000, PanelStats.ComputeProjectileArmour(1000, 100, 200));
        Assert.Equal(90, PanelStats.ComputePhysicalReductionEstimate(75, 25, disabled: false));
        Assert.Equal(0, PanelStats.ComputePhysicalReductionEstimate(75, 25, disabled: true));
        Assert.Equal(250, DamageModel.Mitigate(1000, 75, 75));
        Assert.Equal(1.3416407864998738, MonsterModEffects.ComputeAreaScaleFactor(80), 10);
        Assert.Equal(6, SoulEaterState.ComputeDecayLost(3.2, 0.5));
        Assert.Equal(750, SkillAttackTiming.BaseMilliseconds(500, 250));
    }
}

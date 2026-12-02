using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave9And11Tests
{
    static void EnsureFormulasLoaded()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void Wave11_zero_alloc_hot_paths_and_250_plus_table_formulas()
    {
        EnsureFormulasLoaded();

        // Warmup JIT & thread-static formula buffers.
        for (int i = 0; i < 10; i++)
        {
            _ = AttributeModifiers.ComputeFinal(350, 24);
            _ = CharacterStats.ComputeSuppressionChance(85, converted: false);
            _ = AuraCatalog.ComputeGeneralStatValue(40, 50, 0);
            _ = PlayerHitDamage.ComputeSpellDamageMore(15, 40, 0, 10, true, true, false, 0, true, 21);
            _ = SpellDamage.ComputeDisplayPerSecond(200.0, 400.0, 1.5, 3.2);
            _ = Game.ComputeBloodPhylacteryMax(4000, 25);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = AttributeModifiers.ComputeFinal(350, 24);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = CharacterStats.ComputeSuppressionChance(85, converted: false);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = AuraCatalog.ComputeGeneralStatValue(40, 50, 0);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = PlayerHitDamage.ComputeSpellDamageMore(15, 40, 0, 10, true, true, false, 0, true, 21);
        long b4 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = SpellDamage.ComputeDisplayPerSecond(200.0, 400.0, 1.5, 3.2);
        long b5 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) _ = Game.ComputeBloodPhylacteryMax(4000, 25);
        long b6 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0L, 0L, 0L, 0L, 0L, 0L), (b1 - b0, b2 - b1, b3 - b2, b4 - b3, b5 - b4, b6 - b5));

        // Spot-check key Wave 11 formulas.
        Assert.Equal(434, AttributeModifiers.ComputeFinal(350, 24));
        Assert.Equal(100, CharacterStats.ComputeSuppressionChance(120, converted: false));
        Assert.Equal(0, CharacterStats.ComputeSuppressionChance(120, converted: true));
        Assert.Equal(60, CharacterStats.ComputeSpellDodgeChance(0, 120, converted: true));
        Assert.Equal(60, AuraCatalog.ComputeGeneralStatValue(40, 50, 0));
        Assert.Equal(1000, Game.ComputeBloodPhylacteryMax(4000, 25));
        Assert.Equal(60, Game.ComputeBloodPhylacteryGain(125, 10));
        Assert.Equal(45, Game.ComputeFarewellHeraldMorePct(45, 1));
        Assert.Equal(75, Game.ComputeUnlightSilhouetteAddedChaos(300, 25));
    }

    [Fact]
    public void Wave9_retaliation_bound_flesh_volatile_runes_and_thrill_of_the_kill_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Pools = new(60, 2000, 500, 500, 0);
        player.PlayerLife = 1000;
        player.Walk.Place(100, 100, 10.0);
        var enemy = new SpawnedMonster("foe", new(105, 100, 0), 0, 0, 2000) { Hostile = true };

        // Retaliation wheel: Cruel Retort (every 4th crit), Prepared Response (100% extra window), Crushing Reply, Flow of Battle.
        var retalStats = new Dictionary<uint, int>
        {
            [Stat.EveryFourthRetaliationUsedIsACriticalStrike] = 1,
            [Stat.GainRandomRetaliationRequirementOnRetaliationUsedChancePct] = 100,
            [Stat.RetaliationSkillsFortifyOnMeleeHit] = 1,
            [Stat.RetaliationSkillsGainXRagePerEnemyHit] = 5,
        };
        Assert.Equal((false, true), Game.OnWave9RetaliationUsedLocked(player, retalStats, 10.0));
        Assert.True(Game.HasPreparedRetaliationWindow(player, 11.0));
        Assert.Equal((false, true), Game.OnWave9RetaliationUsedLocked(player, retalStats, 10.5));
        Assert.Equal((false, true), Game.OnWave9RetaliationUsedLocked(player, retalStats, 11.0));
        Assert.Equal((true, true), Game.OnWave9RetaliationUsedLocked(player, retalStats, 11.5));

        Game.OnWave9PlayerHitMonsterLocked(player, enemy, retalStats, isRetaliation: true, isMelee: true, 12.0);
        Assert.True(player.Rage.Read(12.0, new()).Current >= 5);

        // Bound Flesh: spend life on spell -> store Blood Phylactery -> Savage Hit recovers it!
        var phylStats = new Dictionary<uint, int>
        {
            [Stat.MaximumBloodPhylacteryPctOfLife] = 25,
            [Stat.GainXBloodPhylacteryPer20LifeSpentOnUpfrontCostOfSpells] = 20,
            [Stat.RecoverFromBloodPhylacteryOnSavageHitTaken] = 1,
            [Stat.TrackWardBrokenInThePast2Seconds] = 1,
            [Stat.HasTriggerWhenWardBreaks] = 1,
        };
        Assert.Equal(200, Game.RecordBloodPhylacterySpellLifeSpent(player, 200, phylStats));
        Assert.Equal(200, Game.ActiveBloodPhylactery(player));
        Game.OnWave9PlayerHitLocked(player, 400, wardBroken: true, phylStats, 15.0);
        Assert.Equal(0, Game.ActiveBloodPhylactery(player));
        Assert.Equal(1200u, player.PlayerLife);
        Assert.True(Game.WardBrokenInPast2Seconds(player, 16.5));
        Assert.False(Game.WardBrokenInPast2Seconds(player, 17.5));
        Assert.Equal(1, Game.VolatileRunesWardShatterCount(player));

        // Thrill of the Kill + Foul Pact (Penance Mark phantasm kill while burning).
        enemy.Ignites.Add(18.0, 100.0, 4.0);
        var killStats = new Dictionary<uint, int>
        {
            [Stat.LifeEsAndManaRecoveryPlusPctFor4SecondsOnKillingEnemiesAffectedByYourDegen] = 50,
            [Stat.PenanceMarkPhantasmsGrantPctIncreasedFlaskCharges] = 100,
            [Stat.PenanceMarkPhantasmsChanceToGrantVaalSoulOnDeathPct] = 100,
        };
        var (flaskBonus, grantedSoul) = Game.OnWave9KillLocked(player, enemy, 19.0, killStats, isPenancePhantasm: true);
        Assert.Equal((100, true), (flaskBonus, grantedSoul));
        Assert.True(Game.HasThrillOfTheKill(player, 21.0));
        Assert.False(Game.HasThrillOfTheKill(player, 23.5));
    }

    [Fact]
    public void Wave9_cryogenesis_afarud_prolonged_heresy_radiant_crusade_and_acquired_tolerance_work()
    {
        EnsureFormulasLoaded();

        // Cryogenesis: Int highest -> Lightning, Dex highest -> Cold, Elemental Hit -> null.
        var cryoStats = new Dictionary<uint, int>
        {
            [Stat.AllAddedDamageTreatedAsAddedLightningDamageIfIntHigherThanDexAndStrength] = 1,
            [Stat.AllAddedDamageTreatedAsAddedColdDamageIfDexHigherThanIntAndStrength] = 1,
            [Stat.DisplayAddedDamageTypeReplacementNoElementalHit] = 1,
        };
        Assert.Equal(DamageType.Lightning, Game.Wave9CryogenesisAddedDamageType(cryoStats, 100, 150, 300));
        Assert.Equal(DamageType.Cold, Game.Wave9CryogenesisAddedDamageType(cryoStats, 100, 350, 200));
        Assert.Null(Game.Wave9CryogenesisAddedDamageType(cryoStats, 100, 350, 200, isElementalHit: true));

        // Afarud Ritual, Prolonged Servitude, Bitter Heresy, Machinist's Guarantee, Death Offering, Bitter Lash, Pride of the Arena, Primal Owl, Radiant Crusade, Insanity.
        var notableStats = new Dictionary<uint, int>
        {
            [Stat.MinionsHaveDamagePlusPctPerSecondTheyHaveBeenAlive] = 10,
            [Stat.MinionsHaveDamageTakenPlusPctPerSecondTheyHaveBeenAlive] = 5,
            [Stat.MinionsCannotBeKilledButDieXSecondsAfterReaching1Life] = 4,
            [Stat.MinionDamagePlusPctFinalWhileOnLowLifeFromCatarinaBloodline] = 30,
            [Stat.ProfaneGroundYouCreateInflictsMaledictionOnEnemies] = 1,
            [Stat.YourProfaneGroundAlsoAffectsAlliesGrantingChaoticMight] = 1,
            [Stat.TrapsInvulnerableForDurationMs] = 2000,
            [Stat.OfferingsKillAffectedDamagableTargetsWhenOfferingDurationExpires] = 1,
            [Stat.SareshBloodlineMainHandSupportedByCruelty] = 1,
            [Stat.BerserkerGainRageOnAttackHitCooldownMs] = 250,
            [Stat.AlternateAscendancyRapidFireSupportUseDamagePlusPctFinalPerReoccurance] = 12,
            [Stat.GuardianWithNearbyAllyDamagePlusPctFinalForYouAndAllies] = 10,
            [Stat.GuardianWith5NearbyAlliesYouAndAlliesHaveOnslaught] = 1,
            [Stat.SocketedNonClusterJewelsHaveNoEffect] = 1,
            [Stat.UniqueInsanityDoWeirdThings] = 1,
            [Stat.LocalDisplayGrantsLevelXMistyReflection] = 20,
        };
        Assert.Equal((70, 35), Game.Wave9AfarudRitualMinionScaling(notableStats, 7.6));
        Assert.Equal((4, 30), Game.Wave9ProlongedServitudeRules(notableStats, minionOnLowLife: true));
        Assert.Equal((true, true), Game.Wave9BitterHeresyProfaneGround(notableStats));
        Assert.Equal(2.0, Game.Wave9TrapInvulnerableSeconds(notableStats), 12);
        Assert.True(Game.Wave9DeathOfferingKillsOnExpire(notableStats));
        Assert.True(Game.Wave9MainHandSupportedByCruelty(notableStats));
        Assert.Equal(0.25, Game.Wave9BerserkerRageCooldownSeconds(notableStats), 12);
        Assert.Equal(1.36, Game.Wave9PrimalOwlRapidFireMoreFactor(notableStats, 3), 12);
        Assert.Equal((10, false), Game.Wave9RadiantCrusadeBonuses(notableStats, nearbyAllies: 2));
        Assert.Equal((10, true), Game.Wave9RadiantCrusadeBonuses(notableStats, nearbyAllies: 5));
        Assert.Equal((true, true, 20), Game.Wave9InsanityBloodlineRules(notableStats));

        // Acquired Tolerance: base_physical_damage_over_time_taken_+% scales incoming bleed damage.
        var ailments = new IncomingDamagingAilments();
        ailments.ApplyBleed(0.0, 100.0, 5.0);
        var pools = new CharacterStats.Pools(60, 2000, 500, 500, 0);
        double c1 = 0, c2 = 0, c3 = 0, c4 = 0;
        int plain = ailments.Advance(0.0, 1.0, pools, new EnergyShield(), _ => 0,
            0, 75, 0, 75, false, false, false, (_, _) => 0, ref c1, ref c2);
        var ailments2 = new IncomingDamagingAilments();
        ailments2.ApplyBleed(0.0, 100.0, 5.0);
        int reduced = ailments2.Advance(0.0, 1.0, pools, new EnergyShield(),
            k => k == Stat.BasePhysicalDamageOverTimeTakenPlusPct ? -20 : 0,
            0, 75, 0, 75, false, false, false, (_, _) => 0, ref c3, ref c4);
        Assert.Equal(100, plain);
        Assert.Equal(80, reduced);
    }
}

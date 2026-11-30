using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatEngineL1TargetStateTests
{
    static readonly (string Name, Action<SpawnedMonster, double> Apply)[] ElementalAilments =
    [
        ("Ignited", (m, now) => m.Ignites.TryApply(new MonsterIgnites.Settings(100, 40, 40, 40, 40, 4), false, now, 0, false, new Random(1), out _)),
        ("Chilled", (m, now) => m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4, now, _ => 0, _ => 0, 1)),
        ("Frozen", (m, now) => m.Ailments.Inflict(DamagePacket.Of(DamageType.Cold, 500, 500), true, 100, now, s => s == Stat.ChanceToFreezePct ? 100 : 0, _ => 0, new Random(2), 1)),
        ("Shocked", (m, now) => m.Ailments.Inflict(DamagePacket.Of(DamageType.Lightning, 500, 500), true, 100, now, s => s == Stat.ChanceToShockPct ? 100 : 0, _ => 0, new Random(3), 1)),
        ("Scorched", (m, now) => m.RuleAilments.Add((int)Game.AlternateKind.Scorch, now, 4, 15)),
        ("Brittle", (m, now) => m.RuleAilments.Add((int)Game.AlternateKind.Brittle, now, 4, 200)),
        ("Sapped", (m, now) => m.RuleAilments.Add((int)Game.AlternateKind.Sap, now, 4, 10)),
    ];

    static SpawnedMonster NewMonster(MonsterCatalog catalog, string name = "target",
        MonsterRarity rarity = MonsterRarity.Normal, uint life = 1000, uint maxLife = 1000) =>
        new(name, new(110, 100, 0), 0, 0, maxLife)
        {
            ObjectId = 42,
            Hostile = true,
            Life = life,
            Variety = catalog.Find("Metadata/Monsters/Zombies/Zombie"),
            Level = 70,
            Rarity = rarity,
        };

    [Fact]
    public void TargetStateModifiers_and_live_combat_work_end_to_end_with_zero_hot_path_allocation()
    {
        AssertTargetStateModifiersBatch6AndZeroAlloc();
        AssertTargetStateCombatEndToEnd();
    }

    static void AssertTargetStateModifiersBatch6AndZeroAlloc()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var catalog = Game.Monsters ??= new MonsterCatalog();
        const double now = 100.0;

        // 1. Table-driven Taming progression across 0..7 distinct enemy elemental ailments
        var tamingMonster = NewMonster(catalog, "taming");
        var tamingStats = new Dictionary<uint, int>
        {
            [Stat.ElementalDamagePlusPctPerDifferentEnemyElementalAilment] = 20,
        };
        Assert.True(TargetStateModifiers.HasAnyHitModifier(k => tamingStats.GetValueOrDefault(k)));

        var expectedCounts = new (int Step, int DistinctCount, int ExpectedElementalInc)[]
        {
            (0, 0, 0),
            (1, 1, 20),
            (2, 2, 40),
            (3, 3, 60),
            (4, 4, 80),
            (5, 5, 100),
            (6, 6, 120),
            (7, 7, 140),
        };
        foreach (var row in expectedCounts)
        {
            if (row.Step > 0) ElementalAilments[row.Step - 1].Apply(tamingMonster, now);
            var snap = TargetStateSnapshot.From(tamingMonster, now, f.Player.Id);
            Assert.Equal(row.DistinctCount, snap.ElementalAilmentCount);
            var fx = TargetStateModifiers.Evaluate(in snap, new TargetStateContext(Spell: false, Melee: true), tamingStats);
            Assert.Equal(row.ExpectedElementalInc, fx.ElementalIncreased);
            Assert.Equal(row.ExpectedElementalInc, fx.AilmentIncreases.Elemental);
        }

        // 2. Table-driven Batch 6 offensive, crit, added-damage, gating, accuracy, pen, overwhelm & double-damage checks
        var stateMonster = NewMonster(catalog, "rich-target", MonsterRarity.Unique, life: 400, maxLife: 1000);
        f.Player.Area.Monsters[stateMonster.ObjectId] = stateMonster;
        ElementalAilments[0].Apply(stateMonster, now); // Ignited
        ElementalAilments[1].Apply(stateMonster, now); // Chilled
        ElementalAilments[2].Apply(stateMonster, now); // Frozen
        ElementalAilments[3].Apply(stateMonster, now); // Shocked
        stateMonster.Bleeds.TryApply(new MonsterIgnites.Settings(100, 30, 30, 30, 30, 5, Stacks: 1), false, now, 0, false, new Random(4), out _);
        for (int i = 0; i < 5; i++)
            stateMonster.Poisons.TryApply(new MonsterPoisons.Settings(100, 20, 20, 20, 20, 4), false, now, 0, false, new Random(10 + i));
        stateMonster.Curses.Put(new MonsterCurses.Curse(f.Player.Id, "SniperMark", 1, 1, 1, now, now + 10, false, true, new Dictionary<uint, int>()), 1);
        stateMonster.MaimedUntil = now + 5;
        stateMonster.UnnervedUntil = now + 5;
        stateMonster.TauntedUntil = now + 5;
        stateMonster.FlinchUntil = now + 5;
        stateMonster.ExcommunicatedUntil = now + 5;
        Game.ExposureOnHitLocked(stateMonster, k => k == Stat.PurgeExposeResistPctMatchingHighestElementDamage ? -10 : 0,
            DamagePacket.Of(DamageType.Lightning, 100, 100), now, new Random(1));
        Assert.True(Game.MonsterExposure(stateMonster, DamageType.Lightning, now) < 0);
        Game.SyncMonsterMaxEnergyShieldLocked(f.Player.Area, stateMonster.ObjectId, stateMonster, 500);

        var playerStats = new Dictionary<uint, int>
        {
            [Stat.AttackDamageVsBleedingEnemiesPlusPct] = 45,
            [Stat.MeleeDamageVsBleedingEnemiesPlusPct] = 35,
            [Stat.MeleePhysicalDamagePlusPctVsIgnitedEnemies] = 50,
            [Stat.HitAndAilmentDamagePlusPctVsChilledEnemies] = 30,
            [Stat.HitAndAilmentDamagePlusPctVsUniqueEnemies] = 25,
            [Stat.FlameSurgeDamagePlusPctVsBurningEnemies] = 40,
            [Stat.ArrowDamagePlus50PctVsPiercedTargets] = 1,
            [Stat.ProjectileDamagePlusPctVsNearbyEnemies] = 30,
            [Stat.ProjectileDamagePlusPctVsChainedEnemy] = 22,
            [Stat.PassiveMasteryChaosDamagePlusPctFinalAgainstEnemiesWithEnergyShield] = 30,
            [Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct] = 15,
            [Stat.ColdDamagePctToAddAsFireVsFrozenEnemies] = 30, // Heatshiver
            [Stat.LightningDamagePctToAddAsColdVsChilledEnemies] = 8, // Snowstorm
            [Stat.MinimumAddedColdDamageVsChilledEnemies] = 10,
            [Stat.MaximumAddedColdDamageVsChilledEnemies] = 20,
            [Stat.GlobalMinimumAddedColdDamageVsChilledOrFrozenEnemies] = 5,
            [Stat.GlobalMaximumAddedColdDamageVsChilledOrFrozenEnemies] = 15,
            [Stat.MinimumAddedFireDamageVsIgnitedEnemies] = 12,
            [Stat.MaximumAddedFireDamageVsIgnitedEnemies] = 18,
            [Stat.GlobalMinimumAddedFireDamageVsIgnitedEnemies] = 8,
            [Stat.GlobalMaximumAddedFireDamageVsIgnitedEnemies] = 12,
            [Stat.GlobalMinimumAddedLightningDamageVsIgnitedEnemies] = 7,
            [Stat.GlobalMaximumAddedLightningDamageVsIgnitedEnemies] = 13,
            [Stat.GlobalMinimumAddedLightningDamageVsShockedEnemies] = 9,
            [Stat.GlobalMaximumAddedLightningDamageVsShockedEnemies] = 21,
            [Stat.MinimumAddedPhysicalDamageVsBleedingEnemies] = 6,
            [Stat.MaximumAddedPhysicalDamageVsBleedingEnemies] = 14,
            [Stat.GlobalCriticalStrikeChancePlusPctVsChilledEnemies] = 60, // Cospri's Malice
            [Stat.CriticalStrikeChancePlusPctVsEnemiesWithLightningExposure] = 35,
            [Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies] = 40,
            [Stat.CriticalStrikeChancePlusPctVsTauntedEnemies] = 25,
            [Stat.CriticalStrikeChanceAgainstCursedEnemiesPlusPct] = 50,
            [Stat.CriticalStrikeChancePlusPctAgainstEnemiesOnConsecratedGroundWhileAffectedByZealotry] = 30,
            [Stat.EnemiesYouUnnerveHaveEnemySpellCriticalStrikeChancePlusPctAgainstSelf] = 45,
            [Stat.MeleeAttackCriticalStrikeChanceAgainstEnemiesThatAreExcommunicatedPct] = 2,
            [Stat.AssassinatePassiveCriticalStrikeChanceVsEnemiesOnLowLifePlusPctFinal] = 50,
            [Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies] = 35,
            [Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesOnLowLife] = 40,
            [Stat.ReduceEnemyFireResistancePctVsBlindedEnemies] = 18,
            [Stat.HitsCannotBeEvadedVsBlindedEnemies] = 1,
            [Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromMastery] = 40,
            [Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies] = 25,
            [Stat.EnemyPhysReductionPctPenaltyVsHit] = 35,
            [Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed] = 1,
        };
        var weaponLocal = new Dictionary<uint, int>
        {
            [Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons] = 30,
            [Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons] = 50,
            [Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies] = 15,
            [Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies] = 25,
        };

        var richSnap = TargetStateSnapshot.From(stateMonster, now, f.Player.Id,
            blinded: true, burning: true, nearby: true, onConsecratedGround: true, marked: true, presenceSeconds: 4);

        var modeCases = new (string Label, TargetStateContext Context, int ExpectedHitInc, int ExpectedPhysInc,
            int ExpectedAddedPhysMin, int ExpectedAddedChaosMin, int ExpectedHitOnlyFireMin, long ExpectedCritInc,
            long ExpectedBaseCritPermyriad)[]
        {
            ("MeleeAttack",
                new TargetStateContext(Spell: false, Melee: true, HasWeapon: true),
                45 + 35 + 30 + 25 + 40, 50, 6, 30, 15,
                60 + 35 + 25 + 50 + 30, 200),
            ("BowPiercedChainedNearby",
                new TargetStateContext(Spell: false, Melee: false, Projectile: true, Bow: true, HasWeapon: true, PiercingTarget: true, ChainedFromTarget: true),
                45 + 30 + 25 + 40 + 50 + 30 + 22, 0, 6, 30, 15,
                60 + 35 + 25 + 50 + 30, 0),
            ("SpellGated",
                new TargetStateContext(Spell: true, Melee: false, Projectile: true, HasWeapon: false),
                30 + 25 + 40 + 30, 0, 6, 0, 0,
                60 + 35 + 25 + 50 + 30 + 45, 0),
        };

        foreach (var tc in modeCases)
        {
            var fx = TargetStateModifiers.Evaluate(in richSnap, tc.Context, playerStats, null, weaponLocal);
            Assert.Equal(tc.ExpectedHitInc, fx.HitIncreased);
            Assert.Equal(tc.ExpectedPhysInc, fx.PhysicalIncreased);
            Assert.Equal(tc.ExpectedAddedPhysMin, fx.AddedBasePhysical.Min);
            Assert.Equal(tc.ExpectedAddedChaosMin, fx.AddedBaseChaos.Min);
            Assert.Equal(tc.ExpectedHitOnlyFireMin, fx.AddedHitFire.Min);
            Assert.Equal(tc.ExpectedCritInc, fx.CritChanceIncreased);
            Assert.Equal(tc.ExpectedBaseCritPermyriad, fx.BaseCritPermyriad);
            Assert.Equal(1.5, fx.CritChanceMoreFactor, 5);
            Assert.Equal(75, fx.CritMultiplierPlus);
            Assert.Equal(60, fx.GeneralMorePct);
            Assert.Equal(0, fx.ChaosMorePct);
            Assert.Equal(0, fx.ColdAsExtraFirePct);
            Assert.Equal(8, fx.LightningAsExtraColdPct);
            Assert.Equal(18, fx.FirePenetration);
            Assert.True(fx.CannotBeEvaded);
            Assert.Equal(40, fx.AccuracyMorePct);
            Assert.Equal(25, fx.DoubleDamageChance);
            Assert.Equal(35, fx.OverwhelmPhysicalPct);
            Assert.True(fx.CannotBeBlockedOrSuppressed);
        }

        // Verify HitIncreases + conversion gain + single-counted TargetDamage + penetration + accuracy + hit-roll modifiers compose cleanly
        var attackFx = TargetStateModifiers.Evaluate(in richSnap, modeCases[0].Context, playerStats, null, weaponLocal);
        var contact = Game.ContactDamage(f.Player, stateMonster, now, playerStats, weaponLocal);
        Assert.Equal(30, contact.ChaosMore);
        Assert.Equal(30, contact.ColdAsFire);
        var blindCrit = Game.CriticalChanceOn(f.Player, stateMonster.ObjectId, 1000,
            Game.AttackCriticalChanceVsBlinded(f.Player, new Dictionary<uint, int>(playerStats)),
            Game.AttackCriticalChanceVsGround(f.Player, new Dictionary<uint, int>(playerStats)));
        Assert.True(blindCrit >= 1000);
        var raw = attackFx.AddHitOnlyTo(attackFx.AddBaseTo(DamagePacket.Of(DamageType.Cold, 100, 100), 1.0), 1.0);
        var conversion = attackFx.ApplyConversionGain(new DamageConversion().WithAdditionalGain(DamageType.Cold, DamageType.Fire, contact.ColdAsFire));
        var resolved = PlayerHitDamage.Resolve(raw, k => playerStats.GetValueOrDefault(k), conversion,
            spell: false, melee: true, additionalIncreased: attackFx.HitIncreased,
            additional: attackFx.CombineIncreases(default));
        resolved = contact.ApplyTypedMore(resolved);
        Assert.True(resolved[DamageType.Fire].Min > 0);
        Assert.Equal(18, new Penetration.PerType(0, 0, 0, 0) { FireVsBlinded = attackFx.FirePenetration }.ResolveTarget(blinded: true).Fire);
        Assert.Equal(100, new AttackAccuracyProfile(500) { MoreVsMarked = attackFx.AccuracyMorePct, CannotBeEvadedVsBlinded = attackFx.CannotBeEvaded }
            .Chance(1000, unique: true, close: true, marked: true, blinded: true));
        Assert.Equal(25, HitRollModifiers.From(k => playerStats.GetValueOrDefault(k))
            .Against(stateMonster, now).DoubleDamageChance);

        // Verify LeechSources target-state bucket wiring (0-alloc Amounts)
        var leechStats = new Dictionary<uint, int>
        {
            [Stat.BaseLifeLeechPermyriadVsShockedEnemies] = 100,
            [Stat.BaseLifeLeechFromAttackDamagePermyriadVsChilledEnemies] = 50,
            [Stat.EnergyShieldLeechPermyriadVsFrozenEnemies] = 40,
            [Stat.LifeLeechFromAttackDamagePermyriadVsMaimedEnemies] = 60,
            [Stat.LifeLeechPermyriadVsCursedEnemies] = 80,
            [Stat.ManaLeechFromAttackDamagePermyriadVsPoisonedEnemies] = 30,
        };
        var leech = LeechSources.From(k => leechStats.GetValueOrDefault(k), attack: true);
        var takenPacket = DamagePacket.Of(DamageType.Physical, 1000, 1000);
        var amounts = leech.Amounts(takenPacket, 1000, extraLife: 290, extraMana: 30, extraEnergyShield: 40);
        Assert.Equal(29.0, amounts.Life, 3);
        Assert.Equal(3.0, amounts.Mana, 3);
        Assert.Equal(4.0, amounts.EnergyShield, 3);

        // 3. Zero hot-path allocation proof across 500 evaluations
        var meleeContext = modeCases[0].Context;
        var pen = new Penetration.PerType(0, 0, 0, 0) { FireVsBlinded = 18 };
        var acc = new AttackAccuracyProfile(500) { MoreVsMarked = 40, CannotBeEvadedVsBlinded = true };
        var hitMods = HitRollModifiers.From(k => playerStats.GetValueOrDefault(k));
        long sink = 0;

        // Warmup
        for (int i = 0; i < 4; i++)
        {
            var s = TargetStateSnapshot.From(stateMonster, now, f.Player.Id, blinded: true, burning: true, nearby: true, onConsecratedGround: true);
            var e = TargetStateModifiers.Evaluate(in s, meleeContext, playerStats, null, weaponLocal);
            sink += TargetStateModifiers.CriticalChance(1000, 50, in e)
                + pen.ResolveTarget(s.Blinded).Fire
                + acc.Chance(1000, s.RareOrUnique, false, s.Marked, s.Blinded)
                + hitMods.Against(stateMonster, now).DoubleDamageChance
                + (long)leech.Amounts(takenPacket, 1000, 290, 30, 40).Life;
        }

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++)
        {
            var s = TargetStateSnapshot.From(stateMonster, now, f.Player.Id, blinded: true, burning: true, nearby: true, onConsecratedGround: true);
            var e = TargetStateModifiers.Evaluate(in s, meleeContext, playerStats, null, weaponLocal);
            sink += TargetStateModifiers.CriticalChance(1000, 50, in e)
                + pen.ResolveTarget(s.Blinded).Fire
                + acc.Chance(1000, s.RareOrUnique, false, s.Marked, s.Blinded)
                + hitMods.Against(stateMonster, now).DoubleDamageChance
                + (long)leech.Amounts(takenPacket, 1000, 290, 30, 40).Life;
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, allocAfter - allocBefore);
        Assert.True(sink > 0);
    }

    static void AssertTargetStateCombatEndToEnd()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var catalog = Game.Monsters ??= new MonsterCatalog();
        const double now = 100.0;
        f.Player.ProjectileRuntime = f.Session;

        // 1. Live combat crit, block bypass, suppression bypass & overwhelm against Marked/Chilled/Full-Life/Stunned target
        var boss = NewMonster(catalog, "marked-boss", MonsterRarity.Unique, life: 1000, maxLife: 1000);
        boss.EncounterStats = new Dictionary<uint, int>
        {
            [Stat.MonsterBaseBlockPct] = 100,
            [Stat.BaseSpellBlockPct] = 100,
            [Stat.BaseSpellSuppressionChancePct] = 100,
            [Stat.BaseAdditionalPhysicalDamageReductionPct] = 50,
        };
        boss.Curses.Put(new MonsterCurses.Curse(f.Player.Id, "AssassinsMark", 1, 1, 1, now, now + 10, false, true, new Dictionary<uint, int>()), 1);
        ElementalAilments[1].Apply(boss, now); // Chilled
        boss.FlinchUntil = now + 2; // Stunned

        var combatStats = new Dictionary<uint, int>
        {
            [Stat.GlobalCriticalStrikeChancePlusPctVsChilledEnemies] = 100, // Cospri's Malice
            [Stat.AmbushPassiveCriticalStrikeChanceVsEnemiesOnFullLifePlusPctFinal] = 100,
            [Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies] = 50,
            [Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed] = 1,
            [Stat.EnemyPhysReductionPctPenaltyVsHit] = 50,
            [Stat.CrushOnHitMsVsFullLifeEnemies] = 4000,
            [Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy] = 100,
            [Stat.MaimOnHitPctVsPoisonedEnemies] = 100,
            [Stat.CanOnlyInflictWitherAgainstFullLifeEnemies] = 1,
            [Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons] = 3,
            [Stat.CurseWithEnfeebleOnHitPctAgainstUncursedEnemies] = 100,
            [Stat.ShatterOnKillVsBleedingEnemies] = 1,
            [Stat.GainArcaneSurgeOnHitVsUniqueEnemyPctChance] = 100,
            [Stat.LocalGainXSoulEaterStacksOnKillVsRareOrUniqueWithThisWeapon] = 4,
            [Stat.FlasksGainXChargesOnHitOncePerSecondVsNonUnique] = 3,
        };

        Assert.False(Game.MonsterBlocks(boss, new Random(1), spell: true, now: now, skill: null, attacker: combatStats, playerId: f.Player.Id));
        int critChance = Game.TargetStateCriticalChance(f.Player, boss, 1000, combatStats, null, spell: true, includeFullLifeIncrease: true, at: now);
        Assert.Equal(4000, critChance); // 1000 * (100+100)/100 * 2.0 (Ambush) = 4000
        Assert.Equal(200, Game.TargetStateCriticalMultiplier(boss, 150, combatStats, null, now));

        var (mitigatedPhys, _, _, _) = Game.ResolveMonsterHit(boss, DamagePacket.Of(DamageType.Physical, 1000, 1000),
            critical: false, attack: false, now: now, default, default, random: new Random(2),
            overwhelmPhysicalReduction: TargetStateModifiers.OverwhelmPhysicalPct(combatStats), cannotSuppress: true);
        Assert.Equal(1000, mitigatedPhys);

        // 2. Hit debuffs (Crush on full life, Ash vs unique, Maim vs poisoned, Local Wither >=3 poisons, Full-Life Wither gate)
        for (int i = 0; i < 3; i++)
            boss.Poisons.TryApply(new MonsterPoisons.Settings(100, 10, 10, 10, 10, 4), false, now, 0, false, new Random(20 + i));
        Game.HitDebuffsOnHitLocked(boss, k => combatStats.GetValueOrDefault(k), spell: false, critical: false, now: now, new Random(3), targetWasFullLife: true);
        Game.WitherOnHitLocked(boss, k => combatStats.GetValueOrDefault(k), now: now, new Random(3));
        Assert.True(boss.CrushedUntil > now);
        Assert.True(boss.CoveredInAshUntil > now);
        Assert.True(boss.MaimedUntil > now);
        Assert.Single(boss.Withered);

        boss.Life = 500;
        int witherCountBefore = boss.Withered.Count;
        Game.HitDebuffsOnHitLocked(boss, k => combatStats.GetValueOrDefault(k), spell: false, critical: false, now: now + 0.1, new Random(4), targetWasFullLife: false);
        Game.WitherOnHitLocked(boss, k => combatStats.GetValueOrDefault(k), now: now + 0.1, new Random(4));
        Assert.Equal(witherCountBefore, boss.Withered.Count); // Blocked when not full life

        // 3. Enfeeble on uncursed enemy + cursed poison interaction
        var uncursed = NewMonster(catalog, "normal-mob", MonsterRarity.Normal, life: 500, maxLife: 500);
        Game.ItemCursesOnHitLocked(f.Player, uncursed, combatStats, now, mayTriggerMark: false, random: new Random(5));
        Assert.Contains(uncursed.Curses.All.Values, c => c.Effect == "Enfeeble");

        var ailmentStats = new Dictionary<uint, int>
        {
            [Stat.ChanceToPoisonPctVsCursedEnemies] = 50,
            [Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies] = 50,
            [Stat.IgniteDamageAgainstCursedEnemiesPlusPct] = 100,
            [Stat.AttacksCauseBleedingVsCursedEnemies] = 1,
            [Stat.BleedingDamagePlusPctVsMaimedEnemies] = 100,
            [Stat.BleedDamagePlusPctVsMaimedEnemiesFinal] = 50,
            [Stat.ShatterOnKillVsBleedingEnemies] = 1,
            [Stat.GainArcaneSurgeOnHitVsUniqueEnemyPctChance] = 100,
        };
        var poisonOk = Game.TryPoisonOnHitLocked(f.Player, uncursed, DamagePacket.Of(DamageType.Physical, 100, 100),
            spell: false, critical: false, ailmentStats, null,
            new MonsterPoisons.Settings(Chance: 0, Min: 20, Max: 20, CriticalMin: 20, CriticalMax: 20, Seconds: 2),
            now, new Random(6), default, out _, out _, cursedBeforeHit: true);
        Assert.True(poisonOk);

        // 4. Shatter on kill vs bleeding, Arcane Surge vs Unique, Soul Taker weapon stacks on Rare/Unique kill, & 1s non-unique flask cooldown
        Game.SoulEaterWeaponKill(f.Player, boss, combatStats, now);
        Assert.Equal(4, f.Player.SoulEater.Stacks(now));

        var bleedVictim = NewMonster(catalog, "bleed-kill", MonsterRarity.Normal, life: 0, maxLife: 500);
        bleedVictim.Dead = true;
        bleedVictim.Bleeds.TryApply(new MonsterIgnites.Settings(100, 30, 30, 30, 30, 5, Stacks: 1), false, now, 0, false, new Random(7), out _);
        Game.AilmentsOnHitLocked(f.Player, 99, bleedVictim, DamagePacket.Of(DamageType.Physical, 100, 100),
            spell: false, critical: false, criticalMultiplier: 150, ailmentStats, null, now, new Random(8), default(Game.AttackAilmentGains));
        Assert.True(f.Player.RecentEvents.Happened(StatConditions.ShatteredEnemy, now));

        Game.AilmentsOnHitLocked(f.Player, 42, boss, DamagePacket.Of(DamageType.Physical, 100, 100),
            spell: false, critical: false, criticalMultiplier: 150, ailmentStats, null, now, new Random(9), default(Game.AttackAilmentGains));
        Assert.True(Game.ArcaneSurgeActive(f.Player, now));

        f.Player.Area.Monsters[77] = uncursed;
        Assert.Equal(double.NegativeInfinity, f.Player.NonUniqueFlaskChargeReadyAt);
        Game.ApplyMonsterHitLocked(f.Player, uncursed, 10, null, combatStats, null, default(Game.Cull), null);
        Assert.True(f.Player.NonUniqueFlaskChargeReadyAt > 0);
    }
}

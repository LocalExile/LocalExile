using GameServer.Core.Projectiles;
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
    public async Task TargetStateModifiers_and_live_combat_work_end_to_end_with_zero_hot_path_allocation()
    {
        AssertTargetStateModifiersBatch6AndZeroAlloc();
        await AssertTargetStateCombatEndToEnd();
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
            [Stat.DoubleSlashMinimumAddedPhysicalDamageVsBleedingEnemies] = 18,
            [Stat.DoubleSlashMaximumAddedPhysicalDamageVsBleedingEnemies] = 28,
            [Stat.DoubleStrikeChanceToDealDoubleDamagePctVsBleedingEnemies] = 15,
            [Stat.GlobalCriticalStrikeChancePlusPctVsChilledEnemies] = 60, // Cospri's Malice
            [Stat.CriticalStrikeChancePlusPctVsEnemiesWithLightningExposure] = 35,
            [Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies] = 40,
            [Stat.CriticalStrikeChancePlusPctVsTauntedEnemies] = 25,
            [Stat.CriticalStrikeChanceAgainstCursedEnemiesPlusPct] = 50,
            [Stat.CriticalStrikeChancePlusPctAgainstEnemiesOnConsecratedGroundWhileAffectedByZealotry] = 30,
            [Stat.EnemiesYouUnnerveHaveEnemySpellCriticalStrikeChancePlusPctAgainstSelf] = 45,
            // Real mod values for Excommunicated crit are [80..160] permyriad (+0.80%..+1.60% base crit).
            [Stat.MeleeAttackCriticalStrikeChanceAgainstEnemiesThatAreExcommunicatedPct] = 120,
            [Stat.AssassinatePassiveCriticalStrikeChanceVsEnemiesOnLowLifePlusPctFinal] = 50,
            // Abyssal Gaze with needed == 0 must NOT trigger on 0 >= 0.
            [Stat.AbyssalGazeMaimYouApplyCausesEnemyCriticalStrikeChancePlusPctFinalAgainstSelfIfEnoughRangedAbyssJewels] = 50,
            [Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies] = 35,
            [Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesOnLowLife] = 40,
            [Stat.ReduceEnemyFireResistancePctVsBlindedEnemies] = 18,
            [Stat.HitsCannotBeEvadedVsBlindedEnemies] = 1,
            [Stat.AccuracyRatingAgainstMarkedEnemiesPlusPctFinalFromMastery] = 40,
            [Stat.ChanceToDealDoubleDamagePctVsBleedingEnemies] = 25,
            [Stat.EnemyPhysReductionPctPenaltyVsHit] = 35,
            [Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed] = 1,
            [Stat.BleedingDamagePlusPctVsMaimedEnemies] = 60,
            [Stat.BleedingDamagePlusPctVsPoisonedEnemies] = 40,
            [Stat.BleedDamagePlusPctVsMaimedEnemiesFinal] = 25,
            [Stat.BleedingDotMultiplierPlusVsPoisonedEnemies] = 20,
            [Stat.IgniteDamageAgainstCursedEnemiesPlusPct] = 50,
        };
        // Real weapon item carrying IsLocal=0, IsWeaponLocal=1 conditional added damage mods (Wasp Nest / Effigon style)
        var poisonMod = Program.Items.Mods.All.First(m =>
            m.Stats.Any(s => s.Id == Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons)
            && m.Stats.Any(s => s.Id == Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons));
        var blindFireMod = Program.Items.Mods.All.First(m =>
            m.Stats.Any(s => s.Id == Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies)
            && m.Stats.Any(s => s.Id == Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies));
        static ItemMod BuildItemMod(ModCatalog.Mod mod, params (uint StatId, int Value)[] entries)
        {
            int[] vals = new int[mod.Stats.Count];
            for (int i = 0; i < mod.Stats.Count; i++)
                for (int j = 0; j < entries.Length; j++)
                    if (mod.Stats[i].Id == entries[j].StatId) { vals[i] = entries[j].Value; break; }
            return new(ModSection.Explicit, mod.Hash, vals);
        }
        var realWeapon = ItemCatalog.Create(Program.Items.Find("Throat Stabber")!) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods =
            [
                BuildItemMod(poisonMod,
                    (Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons, 80),
                    (Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons, 120)),
                BuildItemMod(blindFireMod,
                    (Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies, 145),
                    (Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies, 196)),
            ],
        };
        var weaponLocal = SupportedAttackDamage.WeaponSources(realWeapon, Program.Items.Mods);
        Assert.Equal(80, weaponLocal.GetValueOrDefault(Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons));
        Assert.Equal(120, weaponLocal.GetValueOrDefault(Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons));
        Assert.Equal(145, weaponLocal.GetValueOrDefault(Stat.MinimumAddedFireDamageToHitsVsBlindedEnemies));
        Assert.Equal(196, weaponLocal.GetValueOrDefault(Stat.MaximumAddedFireDamageToHitsVsBlindedEnemies));

        var richSnap = TargetStateSnapshot.From(stateMonster, now, f.Player.Id,
            blinded: true, burning: true, nearby: true, onConsecratedGround: true, marked: true, presenceSeconds: 4);

        var modeCases = new (string Label, TargetStateContext Context, int ExpectedHitInc, int ExpectedPhysInc,
            int ExpectedAddedPhysMin, int ExpectedAddedChaosMin, int ExpectedHitOnlyFireMin, long ExpectedCritInc,
            long ExpectedBaseCritPermyriad, int ExpectedDoubleDamage)[]
        {
            ("MeleeAttack",
                new TargetStateContext(Spell: false, Melee: true, HasWeapon: true, EffectId: "HeavyStrike"),
                45 + 35 + 30 + 25, 50, 6, 80, 145,
                60 + 35 + 25 + 50 + 30, 120, 25),
            ("LacerateEnchant",
                new TargetStateContext(Spell: false, Melee: true, HasWeapon: true, EffectId: "Lacerate"),
                45 + 35 + 30 + 25, 50, 6 + 18, 80, 145,
                60 + 35 + 25 + 50 + 30, 120, 25),
            ("DoubleStrikeEnchant",
                new TargetStateContext(Spell: false, Melee: true, HasWeapon: true, EffectId: "DoubleStrike"),
                45 + 35 + 30 + 25, 50, 6, 80, 145,
                60 + 35 + 25 + 50 + 30, 120, 25 + 15),
            ("BowPiercedChainedNearby",
                new TargetStateContext(Spell: false, Melee: false, Projectile: true, Bow: true, HasWeapon: true, PiercingTarget: true, ChainedFromTarget: true, EffectId: "SplitArrow"),
                45 + 30 + 25 + 50 + 30 + 22, 0, 6, 80, 145,
                60 + 35 + 25 + 50 + 30, 0, 25),
            ("SpellGated",
                new TargetStateContext(Spell: true, Melee: false, Projectile: true, HasWeapon: false, EffectId: "Fireball"),
                30 + 25 + 30, 0, 6, 0, 0,
                60 + 35 + 25 + 50 + 30 + 45, 0, 25),
            ("FlameSurgeEnchant",
                new TargetStateContext(Spell: true, Melee: false, Projectile: false, HasWeapon: false, EffectId: "FlameSurge"),
                30 + 25 + 40, 0, 6, 0, 0,
                60 + 35 + 25 + 50 + 30 + 45, 0, 25),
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
            Assert.Equal(1.5, fx.CritChanceMoreFactor, 5); // Assassinate 1.5x only; Abyssal Gaze gated out
            Assert.Equal(75, fx.CritMultiplierPlus);
            Assert.Equal(60, fx.GeneralMorePct);
            Assert.Equal(0, fx.ChaosMorePct);
            Assert.Equal(0, fx.ColdAsExtraFirePct);
            Assert.Equal(8, fx.LightningAsExtraColdPct);
            Assert.Equal(18, fx.FirePenetration);
            Assert.True(fx.CannotBeEvaded);
            Assert.Equal(40, fx.AccuracyMorePct);
            Assert.Equal(tc.ExpectedDoubleDamage, fx.DoubleDamageChance);
            Assert.Equal(35, fx.OverwhelmPhysicalPct);
            Assert.True(fx.CannotBeBlockedOrSuppressed);
            Assert.Equal(100, fx.BleedIncreased);
            Assert.Equal(25, fx.BleedMorePct);
            Assert.Equal(20, fx.BleedDotMultiplierPlus);
            Assert.Equal(50, fx.IgniteIncreased);
        }

        // Verify Double Strike helmet enchant is gated to Double Strike in HitRollModifiers.ForSkill
        var baseRolls = HitRollModifiers.From(k => playerStats.GetValueOrDefault(k));
        Assert.Equal(25, baseRolls.ForSkill(_ => 0, spell: false, effectId: "HeavyStrike").Against(stateMonster, now).DoubleDamageChance);
        Assert.Equal(40, baseRolls.ForSkill(_ => 0, spell: false, effectId: "DoubleStrike").Against(stateMonster, now).DoubleDamageChance);

        // Verify Flame Wall AddedFire contributes to Ignite (raw, not hitRaw) and Secondary blocks conditional flat added damage
        var fwSource = new SpiderDamageSource(
            DamagePacket.Empty, new DamageConversion(),
            new Dictionary<uint, int> { [Stat.BaseChanceToIgnitePct] = 100 },
            new Dictionary<uint, int>(), Attack: true, Melee: false, Area: false, Projectile: true,
            [], new HashSet<int>(), Effectiveness: 1.0, WieldingWand: false)
        {
            AddedDamageEffectiveness = 1.0,
            Owner = f.Player,
        };
        var fwProfile = Game.SpiderDamageProfile(fwSource, webs: 0, blinded: false, ignited: false, bleeding: false,
            lowLife: false, maimed: false, contact: new Game.TargetContact { AddedFire = new(100, 100) });
        Assert.True(fwProfile.Ignite.Max > 0);
        var secSource = fwSource with { Attack = false, Secondary = true, Raw = DamagePacket.Of(DamageType.Cold, 50, 50) };
        var secFx = TargetStateModifiers.Evaluate(in richSnap, new TargetStateContext(Secondary: true), playerStats, null, weaponLocal);
        var secProfile = Game.SpiderDamageProfile(secSource, webs: 0, blinded: false, ignited: false, bleeding: false,
            lowLife: false, maimed: false, evaluatedEffects: secFx);
        Assert.Equal(0, secProfile.Hit[DamageType.Physical].Max);
        Assert.Equal(0, secProfile.Hit[DamageType.Fire].Max);

        var stormfireStats = new Dictionary<uint, int>
        {
            [Stat.GlobalMinimumAddedLightningDamageVsIgnitedEnemies] = 7,
            [Stat.GlobalMaximumAddedLightningDamageVsIgnitedEnemies] = 13,
        };
        var stormfire = fwSource with { Stats = stormfireStats };
        var ignited = default(TargetStateSnapshot) with { Ignited = true };
        var stormfireEffects = TargetStateModifiers.Evaluate(in ignited, new TargetStateContext(), stormfireStats, null, null);
        var evaluatedHit = Game.SpiderDamageProfile(stormfire, 0, false, true, false, false, false,
            evaluatedEffects: stormfireEffects).Hit;
        var capturedHit = Game.SpiderDamageProfile(stormfire, 0, false, true, false, false).Hit;
        Assert.Equal(new DamageRange(7, 13), evaluatedHit[DamageType.Lightning]);
        Assert.Equal(evaluatedHit[DamageType.Lightning], capturedHit[DamageType.Lightning]);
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
            [Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy] = 20,
        };
        var leech = LeechSources.From(k => leechStats.GetValueOrDefault(k), attack: true);
        var spellLeech = LeechSources.From(k => leechStats.GetValueOrDefault(k), attack: false, secondary: false);
        var secondaryLeech = LeechSources.From(k => leechStats.GetValueOrDefault(k), attack: false, secondary: true);
        Assert.Equal(20, spellLeech.EnergyShieldLeechFromSpellPerCurse);
        Assert.Equal(0, leech.EnergyShieldLeechFromSpellPerCurse);
        Assert.Equal(0, secondaryLeech.EnergyShieldLeechFromSpellPerCurse);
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

    static async Task AssertTargetStateCombatEndToEnd()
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
        combatStats[Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesNotOnLowLife] = 40;
        int sourceMultiplier = Game.StunnedTargetCriticalMultiplier(boss, 150, combatStats, null, now);
        Assert.Equal(200, sourceMultiplier);
        Assert.Equal(240, Game.CriticalMultiplierOn(boss, sourceMultiplier, combatStats));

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

        // 5. Area-scoped NonUniqueFlaskChargeReadyAt (RuleTable scoped by GameArea; resets across zones)
        f.Player.Area.Monsters[77] = uncursed;
        Assert.Equal(double.NegativeInfinity, Game.NonUniqueFlaskChargeReadyAtFor(f.Player));
        Game.ApplyMonsterHitLocked(f.Player, uncursed, 10, null, combatStats, null, default(Game.Cull), null);
        Assert.True(Game.NonUniqueFlaskChargeReadyAtFor(f.Player) > 0);
        var debuffClock = new FixedTestClock { At = 10.0 };
        using var f2 = new TriggeredSummonTests.Fixture(debuffClock);
        f2.Player.ProjectileRuntime = f2.Session;
        Game.AreaUpdateContext.Value = new(f2.Lifetime, debuffClock);
        try
        {
            Assert.Equal(double.NegativeInfinity, Game.NonUniqueFlaskChargeReadyAtFor(f2.Player));
            f2.Player.Area.Monsters[77] = uncursed;
            Game.ApplyMonsterHitLocked(f2.Player, uncursed, 10, null, combatStats, null, default(Game.Cull), null);
            Assert.True(Game.NonUniqueFlaskChargeReadyAtFor(f2.Player) > 0);

            // 6. War of Attrition PresenceZone teardown on respec while alive (through EnemyDebuffsTick) and on player leave
            ushort warOfAttritionNode = 0;
            for (ushort id = 1; id < ushort.MaxValue; id++)
                if (Program.Passives.Find(id) is { IsMastery: false, Stats: { } s }
                    && s.Any(kv => kv.Key is Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct
                        or Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPer2SecondsInYourPresenceUpTo50Pct))
                {
                    warOfAttritionNode = id;
                    break;
                }
            Assert.NotEqual(0, warOfAttritionNode);
            var playerPos = f2.Player.Walk.Position(10.0);
            var rareMob = new SpawnedMonster("presence-rare", new(playerPos.X + 10, playerPos.Y, 0), 0, 0, 1000)
            {
                ObjectId = 88,
                Hostile = true,
                Life = 1000,
                Variety = catalog.Find("Metadata/Monsters/Zombies/Zombie"),
                Level = 70,
                Rarity = MonsterRarity.Rare,
            };
            f2.Player.Area.Monsters[88] = rareMob;
            f2.Player.Area.Grid.Set(new(f2.Player.Id), playerPos);
            f2.Player.Area.Grid.Set(new(88), (playerPos.X + 10, playerPos.Y));
            f2.Player.Area.Zones.Update(moved: true);
            f2.Player.Character.Passives = [warOfAttritionNode];
            f2.Player.Pools = Game.PoolsFor(f2.Player, 80);
            f2.Player.PlayerLife = f2.Player.PlayerMaxLife;
            await Game.EnemyDebuffsTick(f2.Player, 10.0);
            f2.Player.Area.Zones.Update(moved: true);
            await Game.EnemyDebuffsTick(f2.Player, 10.0);
            Assert.Equal(3, rareMob.PresenceSecondsAt(f2.Player.Id, 13.0));
            // Respec War of Attrition while alive: EnemyDebuffsTick must close open presence timer cleanly
            debuffClock.At = 13.0;
            f2.Player.Character.Passives = [];
            f2.Player.Pools = Game.PoolsFor(f2.Player, 80);
            await Game.EnemyDebuffsTick(f2.Player, 13.0);
            Assert.Equal(3, rareMob.PresenceSecondsAt(f2.Player.Id, 20.0));
            // Leaving area removes player's presence timer entry cleanly
            Game.ForgetSourceValues(f2.Player);
            Assert.Equal(0, rareMob.PresenceSecondsAt(f2.Player.Id, 20.0));

            // 7. Chained-from projectile damage (ProjectileDamagePlusPctVsChainedEnemy):
            // first target (ChainsRemaining == 1) gets +100% increased damage; final chained-to target (ChainsRemaining == 0) does not.
            var chainOrigin = new ProjectileVector(playerPos.X, playerPos.Y);
            var chainA = new SpawnedMonster("chain-from", new(playerPos.X + 12, playerPos.Y, 0), 0, 0, 10_000)
            {
                ObjectId = 201, Hostile = true, Life = 10_000, Variety = rareMob.Variety, Level = 70,
            };
            var chainB = new SpawnedMonster("chain-to", new(playerPos.X + 24, playerPos.Y, 0), 0, 0, 10_000)
            {
                ObjectId = 202, Hostile = true, Life = 10_000, Variety = rareMob.Variety, Level = 70,
            };
            f2.Player.Area.Monsters.Clear();
            f2.Player.Area.Monsters[201] = chainA;
            f2.Player.Area.Monsters[202] = chainB;
            f2.Player.Area.Grid.Set(new(201), (playerPos.X + 12, playerPos.Y));
            f2.Player.Area.Grid.Set(new(202), (playerPos.X + 24, playerPos.Y));
            var chainStats = new Dictionary<uint, int> { [Stat.ProjectileDamagePlusPctVsChainedEnemy] = 100 };
            var chainSpider = new SpiderDamageSource(
                DamagePacket.Of(DamageType.Fire, 100, 100), new DamageConversion(),
                chainStats, new Dictionary<uint, int>(), Attack: false, Melee: false, Area: false, Projectile: true,
                [], new HashSet<int>(), Effectiveness: 1.0, WieldingWand: false)
            {
                HasTargetConditions = true, AddedDamageEffectiveness = 1.0, Owner = f2.Player,
            };
            var chainOffense = new ProjectileOffense(
                DamagePacket.Of(DamageType.Fire, 100, 100), Spell: true, Accuracy: 1000, CriticalChance: 0,
                CriticalMultiplier: 150, Label: "chain-from-test")
            {
                Effect = -1,
                SkillStats = chainStats,
                Spider = chainSpider,
                ActualCaster = chainStats,
            };
            var chainProfile = new ProjectileProfile("chain-from-test")
            {
                Speed = 120, Range = 80, Radius = 4, Lifetime = ProjectileRuntime.Time(2), Chain = 1, ChainRange = 40,
            };
            f2.Session.AdvanceTo(ProjectileRuntime.Time(debuffClock.At));
            f2.Session.Runtime.Release(new ProjectileUse(chainProfile, new(f2.Player.Id), new(f2.Player.Id),
                Team: 1, chainOrigin, new ProjectileVector(playerPos.X + 12, playerPos.Y))
            {
                Seed = 1,
                Payload = chainOffense,
            });
            for (int step = 0; step < 50 && (chainA.Life == 10_000 || chainB.Life == 10_000); step++)
            {
                debuffClock.At += 0.02;
                f2.Session.AdvanceTo(ProjectileRuntime.Time(debuffClock.At));
            }
            uint dmgFrom = 10_000 - chainA.Life;
            uint dmgTo = 10_000 - chainB.Life;
            Assert.True(dmgFrom > 0 && dmgTo > 0, $"Expected both chain targets hit (from={dmgFrom}, to={dmgTo})");
            Assert.Equal(dmgTo * 2, dmgFrom);
        }
        finally
        {
            Game.AreaUpdateContext.Value = null;
        }
    }

    sealed class FixedTestClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}

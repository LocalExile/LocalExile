using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class EldritchCombatImplicitsTests
{
    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    sealed class FixedRollRandom(int fixedInt, double fixedDouble) : Random
    {
        public override int Next(int maxValue) => Math.Clamp(fixedInt, 0, Math.Max(0, maxValue - 1));
        public override int Next(int minValue, int maxValue) => Math.Clamp(fixedInt, minValue, Math.Max(minValue, maxValue - 1));
        public override double NextDouble() => fixedDouble;
    }

    [Fact]
    public void Extinguish_glove_rage_unholy_might_on_kill_and_max_life_retaliation_fire_apply_in_combat()
    {
        var clock = new TestClock { At = 10.0 };
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
        player.Walk.Teleport(100, 100, clock.At);
        player.Area.Grid.Set(new(player.Id), (100, 100));
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);

        try
        {
            var passRng = new FixedRollRandom(0, 0.0);
            var failRng = new FixedRollRandom(99, 0.99);
            var target = new SpawnedMonster("extinguish-target", new(110, 100, 0), 0, 0, 10_000)
            {
                Hostile = true, ObjectId = 901, Rarity = MonsterRarity.Unique,
            };
            player.Area.Monsters[901] = target;
            player.Area.Grid.Set(new(901), (110, 100));

            var stats = new Dictionary<uint, int>
            {
                [Stat.ExtinguishOnHitPctChance] = 25,
                [Stat.ChanceToGainUnholyMightOnKillFor3SecondsPct] = 15,
                [Stat.BasePctMaximumLifeInflictedAsAoeFireDamageWhenHit] = 10,
                [Stat.GloveImplicitGainRageOnAttackHitCooldownMs] = 1000,
            };

            // 1. Extinguish: 4s debuff blocks all Elemental Ailments via ApplyPlayerAilmentsLocked (no -25% Fire penalty),
            //    syncs a single monsterId-keyed buff row 2055 across co-op refreshes, and clears via CleanupDeadMonsterLocked.
            Assert.False(Game.TryApplyExtinguishOnHitLocked(player, target, stats, clock.At, failRng));
            Assert.False(Game.IsMonsterExtinguished(target, clock.At));
            Assert.True(Game.TryApplyExtinguishOnHitLocked(player, target, stats, clock.At, passRng));
            Assert.True(Game.IsMonsterExtinguished(target, clock.At));

            Game.StepExtinguishedBuffLocked(player.Area, 901, target, clock.At);
            // Co-op refresh extends duration under the same stable monsterId buff key.
            Assert.True(Game.TryApplyExtinguishOnHitLocked(player, target, stats, clock.At + 1.0, passRng));
            Game.StepExtinguishedBuffLocked(player.Area, 901, target, clock.At + 1.0);

            // Extinguished monster cannot inflict Ignite, Chill, Freeze, or Shock even on a critical hit.
            var critEle = DamagePacket.Of(DamageType.Fire, 200, 200)
                .Add(DamageType.Cold, new(200, 200))
                .Add(DamageType.Lightning, new(200, 200));
            var critSettings = new PlayerElementalAilments.HitSettings(100, 100, 100, 0, 0, 0);
            Game.ApplyPlayerAilmentsLocked(player, critEle, critEle, critical: true, blocked: false,
                clock.At + 1.0, new Dictionary<uint, int>(), critSettings, source: 901);
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At + 1.0));
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, clock.At + 1.0));
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, clock.At + 1.0));
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, clock.At + 1.0));

            Assert.False(Game.IsMonsterExtinguished(target, clock.At + 1.0 + Game.ExtinguishedDurationSeconds));
            Game.StepExtinguishedBuffLocked(player.Area, 901, target, clock.At + 1.0 + Game.ExtinguishedDurationSeconds);

            // Re-apply Extinguish and verify CleanupDeadMonsterLocked immediately clears state & buff row 2055.
            Assert.True(Game.TryApplyExtinguishOnHitLocked(player, target, stats, clock.At, passRng));
            Game.StepExtinguishedBuffLocked(player.Area, 901, target, clock.At);
            target.Life = 0;
            target.Dead = true;
            Game.CleanupDeadMonsterLocked(player.Area, 901, target);
            Assert.False(Game.IsMonsterExtinguished(target, clock.At));
            target.Dead = false;
            target.Life = 10_000;

            // 2. Unholy Might 3s on kill.
            Assert.False(Game.TryGrantUnholyMight3SecondsOnKillLocked(player, stats, clock.At, failRng));
            Assert.True(Game.TryGrantUnholyMight3SecondsOnKillLocked(player, stats, clock.At, passRng));

            // 3. Max-life AoE Fire retaliation when hit.
            uint lifeBefore = target.Life;
            Assert.Equal(1, Game.TriggerMaxLifeAoeFireWhenHitLocked(player, stats, clock.At));
            Assert.True(target.Life < lifeBefore);

            // 4. Glove implicit Rage folds into RageState.Hit: obeys shared 0.5s on-hit cooldown and ignores spells.
            Assert.False(Game.RageOnHitLocked(player, attack: false, melee: false, critical: false,
                random: passRng, playerStats: stats));
            Assert.True(Game.RageOnHitLocked(player, attack: true, melee: true, critical: false,
                random: passRng, playerStats: stats));
            var rageInputs = RageStats.Inputs(player, key => stats.GetValueOrDefault(key));
            Assert.Equal(1, player.Rage.Read(clock.At, rageInputs).Effective);
            // Same-timestamp second hit is blocked by RageState's shared 0.5s hitGainAt cooldown.
            Assert.False(Game.RageOnHitLocked(player, attack: true, melee: true, critical: false,
                random: passRng, playerStats: stats));
            clock.At += 0.55;
            Assert.True(Game.RageOnHitLocked(player, attack: true, melee: true, critical: false,
                random: passRng, playerStats: stats));
            Assert.Equal(2, player.Rage.Read(clock.At, rageInputs).Effective);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    static Item ModItem(string baseName, params (string ModId, int[] Values)[] mods)
    {
        var item = ItemCatalog.Create(Program.Items.Find(baseName)!);
        var built = new List<ItemMod>(item.Mods);
        foreach (var (modId, values) in mods)
        {
            var def = Assert.IsType<ModCatalog.Mod>(Program.Items.Mods.ById(modId));
            built.Add(new(ModSection.Explicit, def.Hash, values));
        }
        return item with { Rarity = ItemRarity.Rare, Identified = true, Mods = built };
    }

    [Fact]
    public void Eldritch_source_scaling_tempest_shield_effect_and_global_accuracy_multiplier_apply_in_stats()
    {
        var clock = new TestClock { At = 20.0 };
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        using var waived = TestRequirements.Waive(player);

        try
        {
            var inv = PlayerInventories.For(player.Character.Name!, Program.Items);
            var baselineStats = Game.CharacterPlayerStats(player);
            var baselinePools = Game.PoolsFor(player, 85);
            int baseAreaStat = baselineStats.GetValueOrDefault(Stat.AreaDamagePlusPct);
            int baseEsDelay = baselineStats.GetValueOrDefault(Stat.EnergyShieldDelayMinusPct);
            int baseStunRed = baselineStats.GetValueOrDefault(Stat.BaseStunThresholdReductionPlusPct);

            // 1. Real equipped item carrying attribute-scaled and during-flask mods through live stats/pools pipeline.
            var eldritchGloves = ModItem("Titan Gauntlets",
                ("NecropolisCraftingAccuracyPer2Dexterity", [2]),
                ("AreaDamagePerStrengthUber1", [1]),
                ("EnergyShieldDelayDuringFlaskEffect__1", [-50]),
                ("ReducedStunThresholdWhileUsingFlaskUniqueBelt9d", [25]));
            inv.Add(PlayerInventories.Gloves, 0, 0, eldritchGloves);

            var noFlaskStats = Game.CharacterPlayerStats(player);
            var noFlaskPools = Game.PoolsFor(player, 85);
            Assert.Equal(baselinePools.Accuracy + 2 * (baselinePools.Dexterity / 2), noFlaskPools.Accuracy);
            Assert.Equal(baseAreaStat + 1 * (baselinePools.Strength / 12), noFlaskStats.GetValueOrDefault(Stat.AreaDamagePlusPct));
            Assert.Equal(baseEsDelay, noFlaskStats.GetValueOrDefault(Stat.EnergyShieldDelayMinusPct));
            Assert.Equal(baseStunRed, noFlaskStats.GetValueOrDefault(Stat.BaseStunThresholdReductionPlusPct));

            player.FlaskEffects.Start(new(0, 1, 1, 50, 0, clock.At, clock.At + 4));
            var withFlaskStats = Game.CharacterPlayerStats(player);
            Assert.Equal(baseEsDelay - 50, withFlaskStats.GetValueOrDefault(Stat.EnergyShieldDelayMinusPct));
            Assert.Equal(baseStunRed + 25, withFlaskStats.GetValueOrDefault(Stat.BaseStunThresholdReductionPlusPct));

            // 2. Global Accuracy 50% more multiplier (AccuracyRatingIsDoubled) carried through Pools & PlayerAccuracyModifiers.
            var poolsBeforeDouble = Game.PoolsFor(player, 85);
            var accuracyRing = ModItem("Iron Ring", ("AccuracyRatingIsDoubledUber1", [1]));
            inv.Add(PlayerInventories.Ring1, 0, 0, accuracyRing);
            var poolsAfterDouble = Game.PoolsFor(player, 85);
            Assert.Equal(50, poolsAfterDouble.AccuracyGlobalMorePct);
            Assert.Equal(PlayerAccuracyModifiers.Calculate(poolsBeforeDouble.AccuracyBase, poolsBeforeDouble.AccuracyPct,
                0, 0, poolsBeforeDouble.AccuracyAreaMorePct, poolsBeforeDouble.AccuracyWeaponMorePct,
                poolsBeforeDouble.AccuracyChargeMorePct, globalMorePct: 50), poolsAfterDouble.Accuracy);
            // Blinded (Unselected) and off-hand/skill-modified (Selected) paths preserve the 50% more multiplier.
            int blindedBefore = PlayerAccuracyModifiers.Unselected(poolsBeforeDouble, 0, blindLess: 20);
            int blindedAfter = PlayerAccuracyModifiers.Unselected(poolsAfterDouble, 0, blindLess: 20);
            Assert.Equal(PlayerAccuracyModifiers.Calculate(poolsBeforeDouble.AccuracyBase, poolsBeforeDouble.AccuracyPct,
                0, 20, 0, 0, 0, globalMorePct: 50), blindedAfter);
            Assert.True(blindedAfter > blindedBefore);
            int selectedAfter = PlayerAccuracyModifiers.Selected(poolsAfterDouble, default, _ => 0, 0, localDifference: 100, blindLess: 0);
            Assert.Equal(PlayerAccuracyModifiers.Calculate(poolsBeforeDouble.AccuracyBase + 100, poolsBeforeDouble.AccuracyPct,
                0, 0, 0, 0, 0, globalMorePct: 50), selectedAfter);

            // 3. Tempest Shield buff effect floors scaled Spell Block % and threshold/conditional edge checks.
            var extraStats = new Dictionary<uint, int>
            {
                [Stat.TempestShieldBuffEffectPlusPct] = 30,
                [Stat.AccuracyRatingPlusPer2Dexterity] = 4,
                [Stat.AreaDamagePlusPctPer12Strength] = 3,
                [Stat.AreaOfEffectPlusPctWith500OrMoreStrength] = 20,
                [Stat.ArmourAndEvasionRatingPlusWhileFortified] = 250,
                [Stat.EnergyShieldDelayDuringFlaskEffectMinusPct] = 40,
                [Stat.StunThresholdReductionPlusPctWhileUsingFlask] = 25,
            };
            Assert.Equal(32, Game.ScaledTempestShieldSpellBlockPct(25, extraStats));
            Assert.Equal(0, Game.ScaledTempestShieldSpellBlockPct(25,
                new Dictionary<uint, int> { [Stat.TempestShieldBuffEffectPlusPct] = -120 }));

            var flags = new Dictionary<string, bool>
            {
                ["_while_fortified"] = true,
                [StatConditions.DuringAnyFlaskEffect] = true,
            };
            var mutableSources = new Dictionary<uint, int>(extraStats);
            Game.ApplyEldritchCombatSourceBonuses(mutableSources, strength: 504, dexterity: 101, flags);
            Assert.Equal(200, mutableSources[Stat.AccuracyRating]);
            Assert.Equal(126, mutableSources[Stat.AreaDamagePlusPct]);
            Assert.Equal(20, mutableSources[Stat.BaseSkillAreaOfEffectPlusPct]);
            Assert.Equal(250, mutableSources[Stat.BasePhysicalDamageReductionRating]);
            Assert.Equal(250, mutableSources[Stat.BaseEvasionRating]);
            Assert.Equal(40, mutableSources[Stat.EnergyShieldDelayMinusPct]);
            Assert.Equal(25, mutableSources[Stat.BaseStunThresholdReductionPlusPct]);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }
}

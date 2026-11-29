using GameServer.Core.Projectiles;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class NecromancerMinionTests
{
    static readonly ushort EssenceGluttonNode = Program.Passives.FindById("AscendancyNecromancer11")!.GraphId;
    static readonly ushort PlaguebringerNode = Program.Passives.FindById("AscendancyNecromancer14")!.GraphId;
    static readonly ushort CorpsePactNode = Program.Passives.FindById("AscendancyNecromancer16")!.GraphId;
    static readonly ushort SpiritualCommandNode = Program.Passives.FindById("player_and_minion_notable2237")!.GraphId;
    static readonly ushort RavenousHordeNode = Program.Passives.FindById("minion_damage_notable2621")!.GraphId;
    static readonly ushort EnduringBondNode = Program.Passives.FindById("minion_duration_notable2626")!.GraphId;
    static readonly ushort LifeFromDeathNode = Program.Passives.FindById("affliction_notable_life_from_death")!.GraphId;
    static readonly ushort BodyguardsNode = Program.Passives.FindById("affliction_notable_bodyguards")!.GraphId;

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 10;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Necromancer_ascendancy_corpse_auras_and_minion_masteries_work()
    {
        await AssertEssenceGluttonPlaguebringerAndCorpsePactAsync();
        await AssertMinionMasteriesAndScalingAsync();
    }

    static async Task AssertEssenceGluttonPlaguebringerAndCorpsePactAsync()
    {
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var outer = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            player.ProjectileRuntimeState = f.Session;
            player.Walk.Teleport(100, 100, clock.At);
            player.Connection.LockstepClient = false;
            player.Connection.PlayerObjectCreated = true;
            player.Character.Passives = [EssenceGluttonNode, PlaguebringerNode, CorpsePactNode];
            player.Pools = Game.PoolsFor(player, 80);
            player.PlayerLife = player.PlayerMaxLife;

            // 1. Cast Desecrate with 0 active minions: Corpse Pact chills (10% base) & shocks (15% base) within 60 units (6m).
            f.Equip(("Desecrate", 20));
            ushort desecrateId = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "Desecrate").Id;

            var enemy = new SpawnedMonster("plague-witness", new(150, 100, 0), 100, 3, 100_000)
                { ObjectId = 950, Hostile = true, NoRewards = true };
            player.Area.Monsters[950] = enemy;
            player.Area.Grid.Set(new(950), (150, 100));

            Assert.Empty(player.Summons.Fighters);
            Assert.True(await Game.CastGemSkill(player, desecrateId, (100, 100), (110, 100)));
            Assert.NotEmpty(player.Summons.Corpses);

            await Game.SummonsTick(player, clock.At);
            Assert.Equal(10, enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, clock.At));
            Assert.Equal(15, enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, clock.At));

            // 2. Nearby corpses trigger Essence Glutton player mana/ES regen + Plaguebringer 10% more (player only, not double-counted on minions)
            //    and reduce nearby enemy damage dealt by 10% on both player & minion incoming hits.
            var playerStats = Game.CharacterPlayerStats(player);
            Assert.Equal(10, playerStats[Stat.DamagePlusPctFinalFromNecromancerAura]);
            Assert.True(playerStats[Stat.BaseManaRegenerationRatePerMinute] >= 1500);
            Assert.True(playerStats[Stat.BaseEnergyShieldRegenerationRatePerMinutePct] >= 60);

            var skillHit = new SkillDamageContext(SkillHitKind.Spell, playerStats).Hit(DamagePacket.Of(DamageType.Fire, 100, 100));
            Assert.Equal(110, skillHit[DamageType.Fire].Min, 4);

            // Minion HitRollModifiers.From must NOT read DamagePlusPctFinalFromNecromancerAura (prevents double-count with MinionNecromancerCorpseDamage).
            Assert.Equal(0, HitRollModifiers.From(k => playerStats.GetValueOrDefault(k)).NecromancerAuraMorePct);

            // Enemy hit reduction factor is 0.90 within 60 units when corpses are nearby.
            Assert.Equal(0.90, Game.PlaguebringerEnemyDamageFactorLocked(player, enemy, clock.At), 6);

            // 3. Consume corpse (Bone Offering / NoteCorpseConsumedLocked): Essence Glutton 2s burst adds 4%*30=120% mana regen and 8%*30=240% ES regen.
            int baseManaPctBefore = playerStats.GetValueOrDefault(Stat.ManaRegenerationRatePerMinutePct);
            int baseEsPctBefore = playerStats.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinutePct);
            uint corpseId = player.Summons.Corpses.Peek();
            var corpse = player.Area.Monsters[corpseId];
            using (Game.ProjectileMutation(player, advance: false))
                Game.NoteCorpseConsumedLocked(player, corpse);
            var burstStats = Game.CharacterPlayerStats(player);
            Assert.Equal(baseManaPctBefore + 120, burstStats.GetValueOrDefault(Stat.ManaRegenerationRatePerMinutePct));
            Assert.Equal(baseEsPctBefore + 240, burstStats.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinutePct));

            // Burst expires cleanly after 2 seconds.
            clock.At += 2.1;
            var afterBurst = Game.CharacterPlayerStats(player);
            Assert.Equal(baseManaPctBefore, afterBurst.GetValueOrDefault(Stat.ManaRegenerationRatePerMinutePct));
            Assert.Equal(baseEsPctBefore, afterBurst.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinutePct));

            // Corpse Pact aura refreshes cleanly across ticks while corpses remain within 4s, and clears immediately when corpses are consumed.
            await Game.SummonsTick(player, clock.At);
            Assert.Equal(10, enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, clock.At));
            Assert.Equal(15, enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, clock.At));
            foreach (uint id in player.Summons.Corpses)
                if (player.Area.Monsters.TryGetValue(id, out var c)) c.CorpseConsumed = true;
            await Game.SummonsTick(player, clock.At + 0.05);
            Assert.Equal(0, enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, clock.At + 0.05));
            Assert.Equal(0, enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, clock.At + 0.05));

            // Idle SummonsTick after cleanup allocates almost nothing.
            long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
            await Game.SummonsTick(player, clock.At + 0.1);
            long afterAlloc = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(afterAlloc - beforeAlloc < 512, $"Unexpected idle SummonsTick allocation: {afterAlloc - beforeAlloc} bytes");
        }
        finally { Game.AreaUpdateContext.Value = outer; }
    }

    static async Task AssertMinionMasteriesAndScalingAsync()
    {
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var outer = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            player.ProjectileRuntimeState = f.Session;
            player.Walk.Teleport(100, 100, clock.At);
            player.Character.Passives = [SpiritualCommandNode, RavenousHordeNode, EnduringBondNode, LifeFromDeathNode, BodyguardsNode];
            var overrides = new Dictionary<uint, int>
            {
                [Stat.MinionSummonedRecentlyCannotBeDamaged] = 1,
                [Stat.AdditiveModifiersToMinionCastSpeedAlsoAffectYou] = 1,
                [Stat.MinionChanceToGainUnholyMightOnKillFor4SecondsPct] = 100,
                [Stat.MinionChanceToGainOnslaughtOnKillFor4SecondsPct] = 100,
                [Stat.MinionAttackHitsKnockbackChancePct] = 100,
                [Stat.MinionsAccuracyIsEqualToYours] = 1,
                [Stat.AccuracyRating] = 50_000,
            };
            using var sub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
            {
                if (!ReferenceEquals(p, player)) return s;
                var d = new Dictionary<uint, int>(s);
                foreach (var (k, v) in overrides) d[k] = d.GetValueOrDefault(k) + v;
                return d;
            });
            player.Pools = Game.PoolsFor(player, 80);
            player.PlayerLife = player.PlayerMaxLife;

            // 1. Minion cast speed sharing: Spiritual Command (+8% minion cast speed) folds into BaseCastSpeedPlusPct.
            var pStats = Game.CharacterPlayerStats(player);
            Assert.True(pStats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) >= 8);

            // 2. UsedMinionSkill + Blessed Rebirth (4s immunity) + Bodyguards knockback + Unholy Might on kill.
            f.Equip(("Summon Skeletons", 20));
            ushort skelSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "SummonSkeletons").Id;
            // Record minion skill use via CastGemSkill path.
            Assert.True(await Game.CastGemSkill(player, skelSkill, (100, 100), (105, 100)));
            Assert.True(player.RecentEvents.Happened(StatConditions.UsedMinionSkill, clock.At));
            var fighter = Assert.IsType<GolemState.Golem>(player.Summons.Fighters.Values.First());
            Assert.True(fighter.Monster.Effects[Stat.DamagePlusPct] >= 30); // Enduring Bond 30% increased minion damage

            var attacker = new SpawnedMonster("hitter", new(108, 100, 0), 1, 3, 10)
                { ObjectId = 960, Hostile = true, NoRewards = true };
            player.Area.Monsters[960] = attacker;
            uint minionLifeBefore = fighter.Monster.Life;
            var hit = new MonsterAttack(1, 1, 10, DamagePacket.Of(DamageType.Physical, 500, 500))
                { Spell = true, Secondary = true };
            Assert.False(Game.GolemTakeHitLocked(player, fighter, 960, attacker, hit, clock.At + 1.0));
            Assert.Equal(minionLifeBefore, fighter.Monster.Life);
            fighter.Monster.Ignites.Add(clock.At + 0.5, 500, 4.0);
            Game.GolemDotsLocked(player, fighter, clock.At + 0.5, clock.At + 1.0);
            Assert.Equal(minionLifeBefore, fighter.Monster.Life);

            // Bodyguards knockback + Unholy Might on kill (4s): execute a real minion hit killing attacker.
            var melee = fighter.Abilities.First(a => !a.Attack.Spell);
            var startPos = attacker.Walk.Position(clock.At + 1.0);
            attacker.Life = 100_000; attacker.MaxLife = 100_000;
            Assert.True(Game.GolemHitLocked(player, fighter, melee, 960, attacker, clock.At + 1.0));
            if (!attacker.Dead)
                Assert.NotEqual(startPos, attacker.Walk.Position(clock.At + 1.0));
            attacker.Life = 1;
            Assert.True(Game.GolemHitLocked(player, fighter, melee, 960, attacker, clock.At + 1.1));
            Assert.True(attacker.Dead);
            Assert.True(clock.At + 1.1 < fighter.UnholyMightUntil);
            Assert.True(clock.At + 1.1 < fighter.OnslaughtUntil);

            // Refresh fighter via SummonsTick after kill: Unholy Might grants 100% phys-to-chaos + 25% wither chance.
            clock.At += 2.0;
            await Game.SummonsTick(player, clock.At);
            Assert.True(fighter.Monster.Mods.Effects[Stat.Of("physical_damage_%_to_convert_to_chaos")] >= 100);
            Assert.True(fighter.Monster.Mods.Effects[Stat.WitheredOnHitFor2SecondsPctChance] >= 25);

            // 3. Life from Death: when minion dies after 4s immunity ends, player gains 120%/min life regen.
            int lifeRegenBefore = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct);
            clock.At += 5.0;
            Game.GolemDieLocked(player, fighter, clock.At);
            int lifeRegenAfter = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct);
            Assert.Equal(lifeRegenBefore + 120, lifeRegenAfter);
        }
        finally { Game.AreaUpdateContext.Value = outer; }
    }
}

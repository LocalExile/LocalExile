using GameServer.Core.Projectiles;

namespace GameServer.Gateway.Tests;

public sealed class KillingBlowImpaleTests
{
    [Fact]
    public async Task Either_Impaling_contact_can_reflect_damage_from_its_kill()
    {
        int first = await Strike("Double Strike of Impaling", life: 40, expectedContacts: 1);
        int second = await Strike("Double Strike of Impaling", life: 75, expectedContacts: 2);
        int ordinary = await Strike("Double Strike", life: 40, expectedContacts: 1);
        Assert.Equal(40, first);
        Assert.Equal(40, second);
        Assert.Equal(0, ordinary);
    }

    static async Task<int> Strike(string gem, uint life, int expectedContacts)
    {
        using var scene = new Encounter(gem);
        var primary = scene.Spawn(901, 108, life);
        primary.EncounterStats = new Dictionary<uint, int> { [Stat.AvoidImpalePct] = 100 };
        Assert.True(primary.Impale.Apply(400, scene.Clock.At));
        var nearby = scene.Spawn(902, 131);
        Assert.True(nearby.Impale.Apply(300, scene.Clock.At));
        var outside = scene.Spawn(903, 132);
        var lifeSamples = new List<uint>();
        scene.Clock.BeforeAdvance = () => lifeSamples.Add(primary.Life);

        Assert.True(await Game.CastGemSkill(scene.Player, scene.Skill, (100, 100), (108, 100), targetId: 901));

        Assert.Equal(0u, primary.Life);
        Assert.Equal(expectedContacts, lifeSamples.Where(value => value > 0).Distinct().Count());
        Assert.Equal(outside.MaxLife, outside.Life);
        Assert.Equal(1, primary.Impale.Stacks);
        Assert.Equal(1, nearby.Impale.Stacks);
        return (int)(nearby.MaxLife - nearby.Life);
    }

    [Fact]
    public async Task Skewers_impales_with_the_killing_secondary_hit_and_reflects_its_damage()
    {
        using var scene = new Encounter("Bear Trap of Skewers");
        var nearby = scene.Spawn(902, 131);
        Assert.True(await Game.CastGemSkill(scene.Player, scene.Skill, (100, 100), (108, 100)));
        var trap = Assert.Single(scene.Player.Placed.All.Values);
        var primary = scene.Spawn(901, trap.At.X, life: 1, y: trap.At.Y);

        scene.Clock.At = trap.Armed + .01;
        scene.Session.AdvanceTo(ProjectileRuntime.Time(scene.Clock.At));
        await Game.PlayerMinionsTick(scene.Player, scene.Clock.At);

        Assert.Empty(scene.Player.Placed.All);
        Assert.Equal(0u, primary.Life);
        Assert.Equal(1, primary.Impale.Stacks);
        Assert.InRange(primary.Impale.Bonus, 1.6, 2.2);
        uint reflected = (uint)Game.MonsterImpaleDamage(nearby, primary.Impale.Bonus, scene.Clock.At);
        Assert.InRange(reflected, 1u, 2u);
        Assert.Equal(reflected, nearby.MaxLife - nearby.Life);
        Assert.Equal(0, nearby.Impale.Stacks);
    }

    [Fact]
    public async Task Impale_masteries_per_recipient_non_impaled_bonus_per_stack_pdr_and_debuff_work()
    {
        var sword2H = new SkillCatalog.Unarmed(700, 100, 100, 15)
            { ItemClass = "Two Hand Sword", LocalSources = new Dictionary<uint, int>() };
        var catalog = new StatCatalog();
        var stats = new Dictionary<uint, int>
        {
            [Stat.AttacksImpaleOnHitPctChance] = 100,
            [Stat.ImpaleInflictedByTwoHandedWeaponsDebuffEffectPlusPct] = 30,
            [Stat.ImpaleEffectPlusPctForImpalesInflictedOnNonImpaledEnemies] = 20,
            [Stat.ImpaleEffectPlusPctForImpalesInflictedByTwoHandedWeaponsOnNonImpaledEnemies] = 50,
            [Stat.ChanceToInflictAdditionalImpalePct] = 100,
            [Stat.ImpalesDoNotConsumeHitOnMeleeHitPctChance] = 100,
            [Stat.ConsumeAllImpalesRemainingHitsOnHitPctChance] = 0,
            [Stat.ImpaleHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance] = 100,
        };
        var meleeRules = Game.WeaponImpaleRules(stats, catalog, attack: true, null, sword2H, melee: true);
        Assert.Equal(30, meleeRules.Base.EffectPercent);
        Assert.Equal(70, meleeRules.NonImpaledEffectPercent);
        Assert.Equal(100, meleeRules.DoNotConsumeHitChance);
        Assert.Equal(100, meleeRules.AdditionalImpaleChance);
        Assert.Equal(100, meleeRules.IgnorePhysReductionChance);

        var nonMelee = Game.WeaponImpaleRules(stats, catalog, attack: true, null, sword2H, melee: false);
        Assert.Equal(0, nonMelee.DoNotConsumeHitChance);

        using (var projectileScene = new Encounter("Fireball", values =>
        {
            values[Stat.SpellsImpaleOnHitPctChance] = 12;
            values[Stat.SpellImpaleOnCritPctChance] = 53;
            values[Stat.ImpaleEffectPlusPctForImpalesInflictedOnNonImpaledEnemies] = 300;
            values[Stat.ConsumeAllImpalesRemainingHitsOnHitPctChance] = 11;
            values[Stat.ImpalesDoNotConsumeHitOnHitPctChance] = 22;
            values[Stat.ChanceToInflictAdditionalImpalePct] = 33;
            values[Stat.ImpaleHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance] = 44;
            values[Stat.ImpalePhysReductionPctPenalty] = 55;
        }))
        {
            var gem = Game.GemSkillEffects(projectileScene.Player).Single(g => g.Id == projectileScene.Skill);
            var use = Game.CaptureGemProjectile(projectileScene.Player, projectileScene.Session, gem.Id, gem, (150, 100), new(0));
            var shot = Assert.IsType<ProjectileOffense>(use.Payload);
            var normal = shot.ImpaleFor(critical: false);
            Assert.Equal(12, normal.Base.Chance);
            Assert.Equal(new Game.ImpaleRules(normal.Base, 300, 11, 22, 33, 44, 55), normal);
            Assert.Equal(normal with { Base = normal.Base with { Chance = 65 } }, shot.ImpaleFor(critical: true));

            var custom = new ImpaleStats.Settings(84, 7, 9, 2.5) { Applications = 3, ReapplicationDelay = .75 };
            var edited = shot with { ImpaleSettings = custom, CriticalImpaleSettings = null, ImpaleChance = 9 };
            Assert.Null(edited.CriticalImpaleSettings);
            Assert.Equal(normal with { Base = custom }, edited.ImpaleFor(critical: true));
            Assert.Equal(new ImpaleStats.Settings(9), (edited with { ImpaleSettings = null }).ImpaleFor(critical: false).Base);
        }

        // 1. Per-recipient non-Impaled bonus with The Impaler: 100 phys + 20% mastery -> two fresh enemies each store 72.
        using (var impalerScene = new Encounter("Double Strike", values =>
        {
            values[Stat.AttacksImpaleOnHitPctChance] = 100;
            values[Stat.ImpaleEffectPlusPctForImpalesInflictedOnNonImpaledEnemies] = 20;
            values[Stat.KeystoneImpale] = 1;
        }))
        {
            impalerScene.Player.Pools = impalerScene.Player.Pools with { ImpalesNearbyEnemies = true };
            var primaryFresh = impalerScene.Spawn(910, 108, life: 50_000);
            var nearbyFresh = impalerScene.Spawn(911, 115, life: 50_000);
            var nearbyImpaled = impalerScene.Spawn(912, 118, life: 50_000);
            Assert.True(nearbyImpaled.Impale.Apply(10, impalerScene.Clock.At)); // 1 pre-existing stack (Bonus = 1)
            impalerScene.Player.Area.Grid.Set(new(910), (108, 100));
            impalerScene.Player.Area.Grid.Set(new(911), (115, 100));
            impalerScene.Player.Area.Grid.Set(new(912), (118, 100));

            var rules = Game.WeaponImpaleRules(Game.PlayerStatValues(impalerScene.Player), catalog, attack: true, null, null);
            var phys100 = GameServer.Core.World.DamagePacket.Of(GameServer.Core.World.DamageType.Physical, 100, 100);
            Game.WithImpaleHitLocked(impalerScene.Player, primaryFresh, 100, phys100, false, 150, rules);

            Assert.Equal(6, primaryFresh.Impale.Stacks);
            Assert.Equal(72, primaryFresh.Impale.Bonus, 6);
            Assert.Equal(6, nearbyFresh.Impale.Stacks);
            Assert.Equal(72, nearbyFresh.Impale.Bonus, 6);
            // Already-impaled neighbor gets 6 stacks of 10 (60) without non-impaled bonus -> 61 total.
            Assert.Equal(7, nearbyImpaled.Impale.Stacks);
            Assert.Equal(61, nearbyImpaled.Impale.Bonus, 6);

            // Re-applying after all hits wait 5s (ReapplicationDelay), even with ConsumeAllChance removes remaining hits cleanly.
            var consumeAllRules = rules with { Base = rules.Base with { Chance = 0 }, ConsumeAllChance = 100 };
            var (afterConsume, _, _) = Game.WithImpaleHitLocked(impalerScene.Player, primaryFresh, 0, phys100, false, 150, consumeAllRules);
            Assert.Equal(72 * 5, afterConsume);
            Assert.Equal(0, primaryFresh.Impale.Stacks);
        }

        // 2. Inflicter's PDR modifiers stay bound to the stack regardless of who lands the triggering hit (against 50% PDR: 10 vs 5).
        using (var scene = new Encounter("Double Strike"))
        {
            var monster = scene.Spawn(901, 110, life: 5000);
            monster.EncounterStats = new Dictionary<uint, int> { [Stat.BaseAdditionalPhysicalDamageReductionPct] = 50 };
            var rolled = GameServer.Core.World.DamagePacket.Of(GameServer.Core.World.DamageType.Physical, 100, 100);
            var ignoreCreator = new Game.ImpaleRules(new ImpaleStats.Settings(Chance: 100), IgnorePhysReductionChance: 100);
            var plainTrigger = new Game.ImpaleRules(new ImpaleStats.Settings(Chance: 0), IgnorePhysReductionChance: 0);

            Game.WithImpaleHitLocked(scene.Player, monster, 0, rolled, false, 150, ignoreCreator);
            scene.Clock.At += 0.1;
            var (reflectedIgnored, _, _) = Game.WithImpaleHitLocked(scene.Player, monster, 0, rolled, false, 150, plainTrigger);
            Assert.Equal(10, reflectedIgnored);

            monster.Impale.Clear();
            var plainCreator = new Game.ImpaleRules(new ImpaleStats.Settings(Chance: 100), IgnorePhysReductionChance: 0);
            var ignoreTrigger = new Game.ImpaleRules(new ImpaleStats.Settings(Chance: 0), IgnorePhysReductionChance: 100);
            Game.WithImpaleHitLocked(scene.Player, monster, 0, rolled, false, 150, plainCreator);
            scene.Clock.At += 0.1;
            var (reflectedMitigated, _, _) = Game.WithImpaleHitLocked(scene.Player, monster, 0, rolled, false, 150, ignoreTrigger);
            Assert.Equal(5, reflectedMitigated);

            // The two stored 10s trigger one hit of 20. Against 100 armour its reduction is 50%.
            var armoured = scene.Spawn(902, 115);
            armoured.EncounterStats = new Dictionary<uint, int> { [Stat.BasePhysicalDamageReductionRating] = 100 };
            foreach (var (secondCreator, expectedDamage) in new[]
            {
                (plainCreator, 10), (ignoreCreator, 15), (plainCreator with { OverwhelmPhysReductionPct = 20 }, 12),
            })
            {
                armoured.Impale.Clear();
                Game.WithImpaleHitLocked(scene.Player, armoured, 0, rolled, false, 150, plainCreator);
                Game.WithImpaleHitLocked(scene.Player, armoured, 0, rolled, false, 150, secondCreator);
                Assert.Equal(expectedDamage, Game.WithImpaleHitLocked(scene.Player, armoured, 0, rolled, false, 150, plainTrigger).Damage);
            }

            // Debuff presentation + corpse stack preservation + live CastGemSkill 2H dispatch.
            monster.Impale.Clear();
            var settings = new ImpaleStats.Settings(Chance: 100);
            Game.WithImpaleHitLocked(scene.Player, monster, 100, rolled, false, 150, settings);
            scene.Clock.At += 0.1;
            Game.WithImpaleHitLocked(scene.Player, monster, 100, rolled, false, 150, settings);
            await Game.EnemyDebuffsTick(scene.Player, scene.Clock.At);
            scene.Player.Area.Buffs.Publish();
            Assert.True(scene.Player.Area.Buffs.Has(901, Game.ImpaledBuffRow, 901));
            Assert.Equal(2, monster.ImpaleShownStacks);

            scene.Clock.At += 0.1;
            monster.Life = 0;
            monster.Dead = true;
            Game.MonsterDebuffsChanged(scene.Player, 901);
            await Game.EnemyDebuffsTick(scene.Player, scene.Clock.At);
            Assert.False(scene.Player.Area.Buffs.HasRow(901, Game.ImpaledBuffRow));
            Assert.Equal(2, monster.Impale.Stacks);
        }

        // Live CastGemSkill 2H dispatch with panel virtual debuff stat.
        using (var liveScene = new Encounter("Double Strike", values =>
        {
            values[Stat.AttacksImpaleOnHitPctChance] = 100;
            values[Stat.ImpaleInflictedByTwoHandedWeaponsDebuffEffectPlusPct] = 50;
            values[Stat.ChanceToInflictAdditionalImpalePct] = 100;
            values[Stat.ImpalesDoNotConsumeHitOnMeleeHitPctChance] = 100;
            values[Stat.ImpaleHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance] = 100;
        }))
        {
            var swordItem = ItemCatalog.Create(Program.Items.Find("Corroded Blade")!);
            Game.ItemsOf(liveScene.Player).Add(PlayerInventories.Weapon1, 0, 0, swordItem);
            var target = liveScene.Spawn(905, 108, life: 50_000);
            target.EncounterStats = new Dictionary<uint, int> { [Stat.BaseAdditionalPhysicalDamageReductionPct] = 50 };

            Assert.True(await Game.CastGemSkill(liveScene.Player, liveScene.Skill, (100, 100), (108, 100), targetId: 905));
            await Game.EnemyDebuffsTick(liveScene.Player, liveScene.Clock.At);
            liveScene.Player.Area.Buffs.Publish();

            Assert.True(target.Impale.Stacks >= 2);
            Assert.True(liveScene.Player.Area.Buffs.Has(905, Game.ImpaledBuffRow, 905));
        }
    }

    sealed class Encounter : IDisposable
    {
        internal readonly Clock Clock = new();
        readonly TriggeredSummonTests.Fixture fixture;
        readonly PlayerUpdatesState? previous;
        readonly IDisposable sources;
        internal readonly ushort Skill;
        internal Player Player => fixture.Player;
        internal Game.ProjectileSession Session => fixture.Session;

        internal Encounter(string gem, Action<Dictionary<uint, int>>? extraStats = null)
        {
            fixture = new(Clock);
            Player.Use(new(1, "killing-impale-test", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
            Player.Walk.Teleport(100, 100, Clock.At);
            Player.Connection.LockstepClient = false;
            Player.Connection.PlayerObjectCreated = true;
            Player.ProjectileRuntimeState = fixture.Session;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(Clock.At));
            sources = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (!ReferenceEquals(owner, Player)) return values;
                values[Stat.GlobalAlwaysHit] = 1;
                values[Stat.GlobalCannotCrit] = 1;
                values[Stat.ImpaleEffectPlusPctForImpalesInfictedBySpells] = 10000;
                extraStats?.Invoke(values);
                return values;
            });
            Skill = Assert.Single(fixture.Equip((gem, 1)));
            previous = Game.AreaUpdateContext.Value;
            Game.AreaUpdateContext.Value = new(fixture.Lifetime, Clock);
        }

        internal SpawnedMonster Spawn(uint id, int x, uint life = 1000, int y = 100)
        {
            var monster = new SpawnedMonster("impale witness", new(x, y, 0), 0, 0, 1000)
                { ObjectId = id, Hostile = true, NoRewards = true, Life = life };
            Player.Area.Monsters[id] = monster;
            Player.Area.Grid.Set(new(id), (x, y));
            return monster;
        }

        public void Dispose()
        {
            Game.AreaUpdateContext.Value = previous;
            sources.Dispose();
            fixture.Dispose();
        }
    }

    sealed class Clock : IPlayerUpdateSchedule
    {
        public double At = 3;
        public Action? BeforeAdvance;
        public double Now(Player player) => At;
        public async Task Wait(int milliseconds, CancellationToken stopping)
        {
            BeforeAdvance?.Invoke();
            await Task.Yield();
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
        }
    }
}

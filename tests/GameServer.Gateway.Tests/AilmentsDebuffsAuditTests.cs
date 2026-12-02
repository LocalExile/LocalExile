using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class AilmentsDebuffsAuditTests
{
    sealed class ZeroRandom : Random
    {
        public override int Next(int maxValue) => 0;
        public override double NextDouble() => 0;
    }

    [Fact]
    public async Task Tempest_Rising_counts_elementally_afflicted_wearer_and_enemies_in_presence_as_moving()
    {
        var clock = new VineClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Walk.Teleport(100, 100, clock.At);
        var boots = Assert.IsType<Item>(Game.UniquesFor(player).Create("The Tempest Rising", new Random(1)));
        Game.ItemsOf(player).Add(PlayerInventories.Boots, 0, 0, boots with { Identified = true });
        var stats = Game.CharacterPlayerStats(player);
        Assert.NotEqual(0, stats.GetValueOrDefault(Stat.EnemiesInPresenceAndYouCountAsMovingWhenAffectedByElementalAilments));
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            SpawnedMonster Enemy(uint id, int x, bool affected, bool aggravated = false, int stacks = 1,
                double chillSeconds = 3, Player? source = null)
            {
                var enemy = new SpawnedMonster("bleed target", new(x, 100, 0), 0, 0, 1000)
                    { ObjectId = id, Hostile = true };
                player.Area.Monsters[id] = enemy;
                Game.BleedOnHitLocked(source ?? player, id, enemy,
                    new(100, 10, 10, 10, 10, 5, 100, Stacks: stacks, Aggravated: aggravated), false, clock.At);
                if (affected)
                    Assert.NotNull(enemy.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, chillSeconds, clock.At,
                        _ => 0, _ => 0, stated: 15));
                Assert.False(enemy.Walk.Moving(clock.At));
                return enemy;
            }

            var near = Enemy(101, 175, affected: true);
            var far = Enemy(102, 185, affected: true);
            var clean = Enemy(103, 175, affected: false);
            var aggravated = Enemy(104, 175, affected: true, aggravated: true);
            var crimsonDance = Enemy(105, 175, affected: true, stacks: Game.CrimsonDanceStacks);
            var chillExpires = Enemy(106, 175, affected: true, chillSeconds: .5);
            var scorchExpires = Enemy(107, 175, affected: false);
            Assert.NotNull(scorchExpires.RuleAilments.Add((int)Game.AlternateKind.Scorch, clock.At, .5, 20));
            var igniteExpires = Enemy(108, 175, affected: false);
            Game.IgniteOnHitLocked(player, 108, igniteExpires, new(100, 4, 4, 4, 4, .5, 100), false, clock.At);

            var peer = new Player(new(1, "animate", 1000, 1000, 100, 100, null, []), 2, 1)
                { Instance = player.Instance, Connection = { PlayerSent = true }, PlayerLife = 1000 };
            player.Instance.AddPlayer(player);
            var peerBleed = Enemy(109, 175, affected: true, source: peer);
            peer.LeavingArea = true;

            clock.At++;
            await Game.BurnIgnited(player);
            await Game.BleedMonsters(player);
            Assert.Equal(970u, near.Life);
            Assert.Equal(990u, far.Life);
            Assert.Equal(990u, clean.Life);
            Assert.Equal(970u, aggravated.Life);
            Assert.Equal(990u, crimsonDance.Life);
            Assert.Equal(980u, chillExpires.Life);
            Assert.Equal(980u, scorchExpires.Life);
            Assert.Equal(978u, igniteExpires.Life);
            Assert.Equal(970u, peerBleed.Life);

            player.Walk.Teleport(90, 100, clock.At);
            clock.At++;
            await Game.BleedMonsters(player);
            Assert.Equal(960u, near.Life);
            Assert.Equal(940u, aggravated.Life);

            double start = clock.At;
            player.EnergyShield.Empty();
            Assert.True(player.IncomingAilments.ApplyBleed(start, 100, 5));
            player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, 15, .5, start, _ => 0, new ZeroRandom());
            uint life = player.PlayerLife;
            Game.AdvancePlayerAilmentsLocked(player, start, start + 1, stats);
            Assert.Equal(life - 200, player.PlayerLife);
            Game.AdvancePlayerAilmentsLocked(player, start + 1, start + 2, stats);
            Assert.Equal(life - 300, player.PlayerLife);
        }
        finally
        {
            player.Instance.RemovePlayer(player.Id);
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public async Task Vinespike_Cordial_slows_enemies_on_hits_only_during_paid_life_flask_recovery()
    {
        var clock = new VineClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var items = Game.ItemsOf(player);
            var utility = items.Add(PlayerInventories.Flask, 0, 0,
                ItemCatalog.Create(Program.Items.Find("Quicksilver Flask")!) with { Charges = 60, Identified = true });
            var life = items.Add(PlayerInventories.Flask, 1, 0,
                ItemCatalog.Create(Program.Items.Find("Small Life Flask")!) with { Charges = 21, Identified = true });
            const double baseSpeed = 10;
            var target = Enemy(101);
            var expired = Enemy(102);
            SpawnedMonster Enemy(uint id)
            {
                var enemy = new SpawnedMonster("vine target", new(105, 100, 0), 0, 0, 10000)
                    { ObjectId = id, Hostile = true };
                enemy.Walk.SetSpeed(baseSpeed, clock.At);
                player.Area.Monsters[id] = enemy;
                return enemy;
            }

            var stats = new Dictionary<uint, int> { [Stat.GraspingVinesOnHitWhileLifeFlaskActiveUpToX] = 8 };
            var physical = DamagePacket.Of(DamageType.Physical, 10, 10);
            void Hit(SpawnedMonster enemy, bool owned = true)
            {
                Game.AilmentsOnHitLocked(player, enemy.ObjectId, enemy, physical, spell: true, critical: false,
                    criticalMultiplier: 100, stats, null, clock.At, new ZeroRandom(), playerHit: owned);
                Game.MonsterAilmentChangesLocked(player, clock.At);
            }

            Hit(target);
            Assert.Equal(baseSpeed, target.Walk.Speed, 6);
            await Game.UseFlask(player, 0);
            Assert.NotNull(player.UtilityFlaskEffects.Of(utility.Id));
            Hit(target);
            Assert.Equal(baseSpeed, target.Walk.Speed, 6);

            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.PlayerMaxLife / 2;
            await Game.UseFlask(player, 1);
            Assert.True(player.FlaskEffects.AnyLife);
            Assert.True(items.Items(PlayerInventories.Flask).Single(item => item.Id == life.Id).Item.Charges < life.Item.Charges);
            Hit(target, owned: false);
            Assert.Equal(baseSpeed, target.Walk.Speed, 6);
            for (int n = 1; n <= 10; n++)
            {
                Hit(target);
                Assert.Equal(baseSpeed * (1 - .05 * Math.Min(n, 8)), target.Walk.Speed, 6);
            }
            Game.AddMonsterGraspingVineLocked(target, clock.At); // A lower-cap source cannot remove existing vines.
            Game.MonsterAilmentChangesLocked(player, clock.At);
            Assert.Equal(6, target.Walk.Speed, 6);

            double start = clock.At;
            target.Walk.Order(130, 100, clock.At);
            clock.At += .25;
            Game.MonsterAilmentChangesLocked(player, clock.At);
            Assert.Equal(6.5, target.Walk.Speed, 6);
            clock.At = start + 30;
            Game.AdvanceFlaskRecovery(player, start, clock.At);
            Assert.False(player.FlaskEffects.AnyLife);
            Hit(expired);
            Assert.Equal(baseSpeed, expired.Walk.Speed, 6);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    sealed class VineClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    [Fact]
    public void Aggravated_bleeding_single_strongest_rule_stun_mastery_and_zero_phys_aggravate()
    {
        // 1. Single-bleed rule in MonsterIgnites.Dealing: an aggravated bleed scales by (1 + extra) and competes as one
        //    instance rather than adding on top of a stronger non-aggravated bleed.
        {
            var bleeds = new MonsterIgnites();
            bleeds.Add(0, 200, 2, aggravated: false);
            bleeds.Add(0, 50, 5, aggravated: true);
            // Stationary (extra = 2): [0, 2] uses max(200, 50*3) = 200 DPS (400 dmg), not 200 + 2*50 = 300 DPS.
            Assert.Equal(400, bleeds.Advance(2, factor: 1, aggravatedExtra: 2));
            // [2, 5]: 200 DPS expired, 50 DPS aggravated remains -> 50*3 = 150 DPS (450 dmg).
            Assert.Equal(450, bleeds.Advance(5, factor: 1, aggravatedExtra: 2));

            // When the weaker aggravated bleed beats the stronger non-aggravated one (50*3 = 150 > 100), deal 150, not 200.
            var competing = new MonsterIgnites();
            competing.Add(0, 100, 5, aggravated: false);
            competing.Add(0, 50, 2, aggravated: true);
            Assert.Equal(300, competing.Advance(2, factor: 1, aggravatedExtra: 2));
            Assert.Equal(300, competing.Advance(5, factor: 1, aggravatedExtra: 2));

            // Moving / ensnared (factor includes 3x, aggravatedExtra = 0): strongest base bleed (200) * 3 = 600 DPS.
            var moving = new MonsterIgnites();
            moving.Add(0, 200, 2, aggravated: false);
            moving.Add(0, 50, 2, aggravated: true);
            Assert.Equal(1200, moving.Advance(2, factor: 3, aggravatedExtra: 0));

            // Crimson Dance (Stacks = 8, aggravatedExtra = 0): sums up to 8 strongest bleeds.
            var dance = new MonsterIgnites { Stacks = Game.CrimsonDanceStacks };
            for (int i = 0; i < 10; i++) dance.Add(0, 10 + i, 1);
            Assert.Equal(15 + 16 + 17 + 18 + 19 + 12 + 13 + 14, dance.Advance(1, factor: 1, aggravatedExtra: 0));
        }

        // 2. Bleeding Mastery (aggravate_bleeding_on_attack_stun_chance_%) and 0-phys attack hit aggravation.
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        var player = runtime.PlayerOf(new(), wire);
        player.Clock.Stop();

        var physHit = DamagePacket.Of(DamageType.Physical, 500, 500);
        var stunStats = new Dictionary<uint, int> { [Stat.AggravateBleedingOnAttackStunChancePct] = 100 };

        // Pre-existing bleed is settled at 1x before the stun, then aggravated to 3x after the stun.
        var target = new SpawnedMonster("stun-aggravate", new(105, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            HitAnimations = [new(0, 2)],
        };
        target.Bleeds.Add(0, 100, 5, aggravated: false);
        var attackStun = Game.OwnerStun(player, target, 500, physHit, melee: true, spell: false, critical: false, stunStats, null);
        // Simulate a same-hit bleed inflicted after OwnerStun captured pre-existing bleeds: must NOT be aggravated by this stun.
        target.Bleeds.Add(2, 120, 5, aggravated: false);
        Assert.True(HitReaction.TryFlinch(target, attackStun, now: 2, new ZeroRandom()));
        // [0, 2] was settled at 100 DPS = 200; [2, 5] has bleed #1 aggravated (100*3 = 300) beating bleed #2 (120) -> 900.
        Assert.Equal(1100, target.Bleeds.Advance(5, factor: 1, aggravatedExtra: 2));
        // [5, 7]: only same-hit bleed #2 remains; since it was NOT aggravated by the stun, it deals 120 DPS (240 dmg).
        Assert.Equal(240, target.Bleeds.Advance(7, factor: 1, aggravatedExtra: 2));

        // Spell stuns do not aggravate bleeding.
        var spellTarget = new SpawnedMonster("spell-stun", new(105, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            HitAnimations = [new(0, 2)],
        };
        spellTarget.Bleeds.Add(0, 100, 5, aggravated: false);
        var spellStun = Game.OwnerStun(player, spellTarget, 500, physHit, melee: false, spell: true, critical: false, stunStats, null);
        Assert.Equal(0, spellStun.AggravateBleedChance);
        Assert.True(HitReaction.TryFlinch(spellTarget, spellStun, now: 1, new ZeroRandom()));
        Assert.Equal(500, spellTarget.Bleeds.Advance(5, factor: 1, aggravatedExtra: 2));

        // Crimson Dance disables stun aggravation.
        var danceTarget = new SpawnedMonster("dance-stun", new(105, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            HitAnimations = [new(0, 2)],
        };
        danceTarget.Bleeds.Add(0, 100, 5, aggravated: false);
        var danceStats = new Dictionary<uint, int>
        {
            [Stat.AggravateBleedingOnAttackStunChancePct] = 100,
            [Stat.KeystoneCrimsonDance] = 1,
        };
        var danceStun = Game.OwnerStun(player, danceTarget, 500, physHit, melee: true, spell: false, critical: false, danceStats, null);
        Assert.Equal(0, danceStun.AggravateBleedChance);

        // 0-phys / cannot-cause-bleeding attack hit with Bloodletting still aggravates an existing bleed without inflicting a new one.
        var zeroPhysTarget = new SpawnedMonster("zero-phys-aggravate", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        zeroPhysTarget.Bleeds.Add(0, 100, 5, aggravated: false);
        var zeroPhysSettings = Game.BleedSettings([], "main_hand",
            key => key switch
            {
                Stat.CannotCauseBleeding => 1,
                Stat.BaseAggravateBleedingOnAttackHitChancePct => 100,
                _ => 0,
            }, local: null, melee: true, bow: false);
        Assert.Equal(100, zeroPhysSettings.Aggravate);
        Assert.Equal(0, zeroPhysSettings.Max);
        Assert.Null(Game.BleedOnHitLocked(player, 1, zeroPhysTarget, zeroPhysSettings, critical: false, now: 1));
        // [0, 1] settled at 100 DPS (100), [1, 5] aggravated at 300 DPS (1200) -> 1300 total.
        Assert.Equal(1300, zeroPhysTarget.Bleeds.Advance(5, factor: 1, aggravatedExtra: 2));

        // A non-bleeding / CannotCauseBleeding hit must not clobber Crimson Dance's active stack limit (8).
        var danceZeroPhys = new SpawnedMonster("dance-zero-phys", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        danceZeroPhys.Bleeds.Stacks = Game.CrimsonDanceStacks;
        for (int i = 0; i < 8; i++) danceZeroPhys.Bleeds.Add(0, 10, 5);
        var danceNoBleed = Game.BleedSettings([], "main_hand",
            key => key switch
            {
                Stat.CannotCauseBleeding => 1,
                Stat.KeystoneCrimsonDance => 1,
                _ => 0,
            }, local: null, melee: true, bow: false);
        Assert.Null(Game.BleedOnHitLocked(player, 2, danceZeroPhys, danceNoBleed, critical: false, now: 1));
        Assert.Equal(Game.CrimsonDanceStacks, danceZeroPhys.Bleeds.Stacks);
        Assert.Equal(400, danceZeroPhys.Bleeds.Advance(5, factor: 1, aggravatedExtra: 0));
    }

    [Fact]
    public async Task Rage_mastery_intimidates_nearby_enemies_while_having_rage_and_maim_on_attack_crit()
    {
        // 1. Rage Mastery: Nearby Enemies are Intimidated while you have Rage (60-cell / 6m radius).
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        var player = runtime.PlayerOf(new(), wire);
        player.Clock.Stop();
        player.Walk.Teleport(100, 100, 0);

        using var stats = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
            ReferenceEquals(owner, player)
                ? new Dictionary<uint, int>(sources) { [Stat.NearbyEnemiesAreIntimidatedWhileYouHaveRage] = 1 }
                : sources);

        const uint nearId = 20, farId = 21;
        var near = new SpawnedMonster("rage-near", new(150, 100, 0), 0, 0, 1000) { Hostile = true }; // 50 cells <= 60
        var far = new SpawnedMonster("rage-far", new(165, 100, 0), 0, 0, 1000) { Hostile = true };   // 65 cells > 60
        player.Area.Monsters[nearId] = near;
        player.Area.Monsters[farId] = far;
        player.Area.Grid.Set(new(player.Id), (100, 100));
        player.Area.Grid.Set(new(nearId), (150, 100));
        player.Area.Grid.Set(new(farId), (165, 100));

        double now = Game.AreaTime(player);
        // 0 Rage: neither monster is Intimidated.
        await Game.EnemyDebuffsTick(player, now);
        player.Area.Zones.Update(moved: true);
        await Game.EnemyDebuffsTick(player, now);
        Assert.Equal(0, Game.HitDebuffTaken(near, spell: false, now));
        Assert.Equal(0, Game.HitDebuffTaken(far, spell: false, now));

        // With Rage > 0: near (<= 60 cells) is Intimidated (+10% attack damage taken, 0% spell); far (> 60 cells) is not.
        Assert.True(player.Rage.Gain(5, now, new RageState.Inputs(NoInherentLoss: true)));
        await Game.EnemyDebuffsTick(player, now);
        player.Area.Zones.Update(moved: true);
        await Game.EnemyDebuffsTick(player, now);
        Assert.True(near.PlayerAuras.ContainsKey((player.Id, Game.IntimidatedBuffRow)));
        Assert.Equal(10, Game.HitDebuffTaken(near, spell: false, now));
        Assert.Equal(0, Game.HitDebuffTaken(near, spell: true, now));
        Assert.Equal(0, Game.HitDebuffTaken(far, spell: false, now));

        // Losing all Rage removes the Intimidate aura.
        player.Rage.Clear();
        await Game.EnemyDebuffsTick(player, now);
        player.Area.Zones.Update(moved: true);
        await Game.EnemyDebuffsTick(player, now);
        Assert.False(near.PlayerAuras.ContainsKey((player.Id, Game.IntimidatedBuffRow)));
        Assert.Equal(0, Game.HitDebuffTaken(near, spell: false, now));

        // 2. Dismembering: maim_on_crit_%_with_attacks applies plain Maim (4s) on attack crits only.
        Func<uint, int> dismembering = key => key == Stat.MaimOnCritPctWithAttacks ? 100 : 0;

        var attackNonCrit = new SpawnedMonster("attack-noncrit", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        Game.HitDebuffsOnHitLocked(attackNonCrit, dismembering, spell: false, critical: false, now: 10, new ZeroRandom());
        Assert.True(attackNonCrit.MaimedUntil <= 10);

        var spellCrit = new SpawnedMonster("spell-crit", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        Game.HitDebuffsOnHitLocked(spellCrit, dismembering, spell: true, critical: true, now: 10, new ZeroRandom());
        Assert.True(spellCrit.MaimedUntil <= 10);

        var attackCrit = new SpawnedMonster("attack-crit", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        Game.HitDebuffsOnHitLocked(attackCrit, dismembering, spell: false, critical: true, now: 10, new ZeroRandom());
        Assert.Equal(10 + Game.MaimSeconds, attackCrit.MaimedUntil);
        Assert.Equal(0, Game.MaimedPhysicalTaken(attackCrit, 11));
        Assert.True(Game.TimedWalkDebuff(11, attackCrit));
    }
}

using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// Fire Fury's Firestorm (GrantedEffects 1463 FemaleCannibalBossFireStorm, stat set 1474) and the measured monster
// launch frames (SkillCatalog.LaunchFrames). A test never waits on real time: these read the decision, not a clock.
public sealed class MonsterStormsLaunchTests
{
    [Fact]
    public async Task A_hostile_storm_orb_pulses_on_the_player_who_enters_its_circle()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        using var casterWire = new SpellTotemExecutionTests.Wire();
        using var entrantWire = new SpellTotemExecutionTests.Wire();
        const string map = "MapWorldsGorge";
        var layout = new AreaLayout(AreaTransitionCatalog.HashOf(map)!.Value, map, 512, 512, 100, 100,
            (x, y) => x >= 0 && x < 512 && y >= 0 && y < 512, []);
        var instance = new InstanceState();
        var casterTarget = AddPlayer(casterWire, 1);
        var entrant = AddPlayer(entrantWire, 2);
        var frames = instance.World.Frames;
        Game.ProjectileSession? session = null;
        try
        {
            await frames.Join("first Skycaller target", casterWire.Stream, casterWire.Ciphers, casterTarget);
            await frames.Join("entering Skycaller target", entrantWire.Stream, entrantWire.Ciphers, entrant);
            Assert.Equal(2, frames.Players().Length);
            Assert.NotEqual(casterTarget.Id, entrant.Id);

            const uint monsterId = 0xB100;
            var variety = Game.Monsters.Find("Metadata/Monsters/Goatman/GoatmanShamanLightningChampion")!;
            Assert.Equal(295, variety.Row);
            var attack = Assert.Single(MonsterKits.TemplateFor(casterTarget, variety, 71).BaseKit,
                skill => skill.Effect == 5387).Attack;
            var monster = new SpawnedMonster("Skycaller", casterTarget.NewMonsterWalk(monsterId, 92, 100, 0, 0, unique: false),
                0, 0, 10000) { Hostile = true, Level = 71, Variety = variety };

            await frames.Run(() =>
            {
                casterTarget.Area.Monsters[monsterId] = monster;
                casterTarget.Walk.Teleport(100, 100, frames.Time);
                entrant.Walk.Teleport(200, 100, frames.Time);
                session = new Game.ProjectileSession(casterTarget);
                session.ReleaseHostileStormOrb(monsterId, monster, attack, (100, 100));
                session.AdvanceTo(ProjectileRuntime.Time(1.03));
            });
            await Drain();
            Assert.True(casterTarget.PlayerLife < 10000);
            Assert.Equal(10000u, entrant.PlayerLife);
            uint firstLife = casterTarget.PlayerLife;

            await frames.Run(() =>
            {
                casterTarget.Walk.Teleport(200, 100, frames.Time);
                entrant.Walk.Teleport(100, 100, frames.Time);
                session!.AdvanceTo(ProjectileRuntime.Time(2.06));
            });
            await Drain();
            Assert.Equal(firstLife, casterTarget.PlayerLife);
            Assert.True(entrant.PlayerLife < 10000, "The second pulse must hit the other player inside the same orb.");
        }
        finally
        {
            session?.Invalidate();
            if (session is not null) await session.OutputCompleted.WaitAsync(TimeSpan.FromSeconds(10));
            foreach (var player in new[] { casterTarget, entrant })
            {
                player.Closed = true;
                instance.RemovePlayer(player.Id);
                frames.Detach(player);
                PlayerInventories.Forget(player.Character.Name!);
            }
        }

        Task Drain()
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session!.Enqueue(() => { done.TrySetResult(); return Task.CompletedTask; });
            return done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Player AddPlayer(SpellTotemExecutionTests.Wire wire, uint ticket)
        {
            var player = new Player(layout, ticket, 144842)
            {
                Character = { Name = "Skycaller" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
                Instance = instance,
                Connection = { PlayerSent = true, Session = new("Skycaller", wire.Stream, wire.Ciphers) },
                LeagueModule = new(new League("skycaller-test", "Standard", false, false), new HashSet<string>(["Game"])),
                Pools = new(100, 10000, 10000, 0, 0),
                PlayerLife = 10000,
                PlayerMana = 10000,
            };
            instance.AddPlayer(player);
            return player;
        }
    }

    // 3000 / 100 from the skill's stat set, one fall each 0.1 s, each inside the skill's 10-cell drop area scaled by its
    // -74% storm area (10 x sqrt(0.26) = 5.1 cells). The fall's hit is the skill's own 3-4 fire damage.
    [Fact]
    public void A_monster_firestorm_schedules_one_fall_per_interval_for_its_duration()
    {
        var skills = new SkillCatalog();
        var storm = skills.MonsterStorm(1463, 1);
        Assert.NotNull(storm);
        Assert.Equal(3000, storm.DurationMs);
        Assert.Equal(100, storm.DelayMs);
        Assert.Equal(30, storm.Falls);
        Assert.Equal(0.1, storm.IntervalSeconds, 9);
        Assert.Equal(10 * Math.Sqrt(.26), storm.Radius, 6);
        Assert.Equal(10 * Math.Sqrt(.26), storm.ImpactRadius, 6);
        Assert.Equal(3, storm.Damage[DamageType.Fire].Min, 6);
        Assert.Equal(4, storm.Damage[DamageType.Fire].Max, 6);
        var falls = Game.StormFalls(storm, 5, (100, 100), owner: 0x3001, sequence: Game.MonsterActionSequence);
        Assert.Equal(30, falls.Length);
        for (int i = 0; i < falls.Length; i++)
        {
            Assert.Equal(5 + i * .1, falls[i].At, 9);
            double dx = falls[i].Cell.X - 100, dy = falls[i].Cell.Y - 100;
            // A cell rounding moves the centre at most half a cell diagonally past the drawn radius.
            Assert.True(Math.Sqrt(dx * dx + dy * dy) <= storm.Radius + .71, $"fall {i} at {falls[i].Cell}");
        }
        Assert.True(falls.Select(f => f.Cell).Distinct().Count() > 20);
        // Multi-level monster storm resolves by MonsterEffectLevel (Act 3 Gravicius level 28 -> gem level 1, not level 3)
        // and keeps its individual fireball blast radius (10) separate from its +600% drop zone radius.
        var gravicius = skills.MonsterStorm(1457, 28);
        Assert.NotNull(gravicius);
        Assert.Equal(128, gravicius.Damage[DamageType.Fire].Min, 6);
        Assert.Equal(192, gravicius.Damage[DamageType.Fire].Max, 6);
        Assert.Equal(10 * Math.Sqrt(7), gravicius.Radius, 6);
        Assert.Equal(10, gravicius.ImpactRadius, 6);
        // EnchantmentMeteor is not a monster storm.
        Assert.Null(skills.MonsterStorm(5442, 60));
        // The ice and chaos storms use the same scheduling rule with their own typed damage and delays.
        Assert.Equal("CannibalIcestorm", skills.EffectId(1383));
        var ice = skills.MonsterStorm(1383, 1);
        Assert.NotNull(ice);
        Assert.Equal(25, ice.Falls);
        Assert.True(ice.Damage[DamageType.Cold].Max > 0);
        Assert.Equal(0, ice.Damage[DamageType.Fire].Max);
        Assert.Equal("DarkExileChaosstorm", skills.EffectId(1390));
        var chaos = skills.MonsterStorm(1390, 1);
        Assert.NotNull(chaos);
        Assert.Equal(40, chaos.Falls);
        Assert.True(chaos.Damage[DamageType.Chaos].Max > 0);
        Assert.Equal(0, chaos.Damage[DamageType.Fire].Max);

        foreach (int effect in new[] { 6160, 6162, 6164 })
            CheckDirectedStorm(effect, 190);
        CheckDirectedStorm(6166, 270);
    }

    static void CheckDirectedStorm(int effect, int delay)
    {
        var storm = Game.MonsterStormOf(new SkillCatalog(), effect, 70);
        Assert.NotNull(storm);
        Assert.Equal(10, storm.CascadeCount);
        Assert.Equal(10, storm.Falls);
        Assert.Equal(delay, storm.DelayMs);
    }

    // A skill with a measured row releases at its row x 33 ms from the start of its action (scaled by runtime action
    // speed and clamped inside the action duration); a skill without a row keeps the clip contact's fraction.
    [Fact]
    public void A_measured_skill_releases_at_its_launch_frame()
    {
        var skills = new SkillCatalog();
        Assert.Equal(14, skills.LaunchFrames("MonsterSpark"));
        Assert.Equal(5, skills.LaunchFrames("HeraldOfAgonyMinionTailSpike"));
        Assert.Equal(0, skills.LaunchFrames("MonsterSplitArrow"));
        Assert.Null(skills.LaunchFrames("Firestorm"));
        Assert.Null(skills.LaunchFrames(null));
        var attack = new MonsterAttack(0, 1.0, 10, DamagePacket.Of(DamageType.Physical, 10, 20))
        {
            Ranged = true,
            LaunchFrames = skills.LaunchFrames("MonsterSpark"),
        };
        Assert.Equal(14 * 0.033, Game.MonsterLaunchDelay(attack, 0.375, 1.0), 10);
        // Runtime action-speed slow (e.g. 50% slower from chill) stretches the launch frame proportionally.
        Assert.Equal(14 * 0.033 * 1.5, Game.MonsterLaunchDelay(attack, 0.375, 1.5), 10);
        // Accelerated cast/attack shorter than the raw measured frame clamps strictly before the action ends.
        var fast = attack with { Seconds = 0.40 };
        Assert.Equal(0.40 - 0.033, Game.MonsterLaunchDelay(fast, 0.375, 0.40), 10);
        // Frame 0 releases immediately on the action start.
        Assert.Equal(0, Game.MonsterLaunchDelay(attack with { LaunchFrames = 0 }, 0.375, 1.0), 10);
        // A skill without a row keeps the contact path.
        Assert.Equal(0.375, Game.MonsterLaunchDelay(attack with { LaunchFrames = null }, 0.375, 1.0), 10);
    }
}

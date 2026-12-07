using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>Per-player lifecycle of the Act 6-8 side-boss encounter: a departed player loses the magma exposure key.</summary>
[Trait("contract", "authored-content")]
public sealed class Act6To8SideBossPolishTests
{
    [Fact]
    public async Task Leaving_removes_the_players_magma_exposure()
    {
        var area = new GameArea(1);
        var context = new EncounterContext
        {
            Area = area,
            Instance = new InstanceState(),
            Rng = new(new Random(1)),
            Output = new(),
            Formulas = new(),
            Combat = new(),
        };
        var encounter = new Act6To8SideBossPolish(context, Act6To8SideBossPolish.SolarisConcourse);
        var player = new Player(new AreaLayout(1, "side-boss", 100, 100, 10, 10, (_, _) => true, []), 1, 1);

        var exposure = encounter.ExposureFor(player);
        exposure.Last = 12;

        await encounter.Leaving(player);

        Assert.False(encounter.TryExposure(player, out _));
        Assert.True(double.IsNaN(exposure.Last));

        // A second Leaving (a re-entry that leaves again) must not throw or recreate the key.
        await encounter.Leaving(player);
        Assert.False(encounter.TryExposure(player, out _));
    }

    [Fact]
    public async Task Sequential_kills_spawn_from_the_event_that_saw_every_aberration_dead()
    {
        using var harness = ToxicConduitsHarness();
        var player = harness.Player;
        player.Connection.PlayerSent = false; // The host still creates the live object; Step does not run authored work.
        var encounter = await LiveEncounter(player);

        var aberrations = new SpawnedMonster[5];
        for (int i = 0; i < aberrations.Length; i++)
            aberrations[i] = AddAberration(player, (uint)(0x2000 + i), 10 + i, 20 + i, alive: i == aberrations.Length - 1);

        // The first report still sees the last aberration alive: it must not become the trigger.
        await Act6To8SideBossPolish.OnMonsterKilled(Kill(player, aberrations[0], 100, 100));
        Assert.False(encounter.TryTakeGiantDeathTrigger(out _, out _));

        // The last death is the event base spawned from; a later report must not replace its position.
        aberrations[^1].Life = 0;
        aberrations[^1].Dead = true;
        await Act6To8SideBossPolish.OnMonsterKilled(Kill(player, aberrations[^1], 555, 666));
        await Act6To8SideBossPolish.OnMonsterKilled(Kill(player, aberrations[0], 777, 888));

        Assert.True(encounter.TryTakeGiantDeathTrigger(out var at, out byte level));
        Assert.Equal((555, 666), at);
        Assert.Equal((byte)68, level);
        Assert.False(encounter.TryTakeGiantDeathTrigger(out _, out _));
    }

    [Fact]
    public async Task Aoe_kills_spawn_from_the_first_event_that_saw_every_aberration_dead()
    {
        using var harness = ToxicConduitsHarness();
        var player = harness.Player;
        player.Connection.PlayerSent = false;
        var encounter = await LiveEncounter(player);

        var aberrations = new SpawnedMonster[5];
        for (int i = 0; i < aberrations.Length; i++)
            aberrations[i] = AddAberration(player, (uint)(0x3000 + i), 30 + i, 40 + i, alive: false);

        // AoE: every victim is dead before the handlers run, so the first report already sees all dead.
        await Act6To8SideBossPolish.OnMonsterKilled(Kill(player, aberrations[0], 111, 222));
        await Act6To8SideBossPolish.OnMonsterKilled(Kill(player, aberrations[1], 333, 444));

        Assert.True(encounter.TryTakeGiantDeathTrigger(out var at, out byte level));
        Assert.Equal((111, 222), at);
        Assert.Equal((byte)68, level);
    }

    static MonsterAiHarness ToxicConduitsHarness() => new(layout: new AreaLayout(1,
        Act6To8SideBossPolish.ToxicConduits, 100, 100, 10, 10, (_, _) => true, []));

    static async Task<Act6To8SideBossPolish> LiveEncounter(Player player)
    {
        var row = new EncounterRegistration(Act6To8SideBossPolish.ToxicConduits, nameof(Act6To8SideBossPolish),
            context => new Act6To8SideBossPolish(context, Act6To8SideBossPolish.ToxicConduits));
        await Game.StepRows(player.Area, player, [row]);
        Assert.True(Game.TryGetLiveEncounter(player.Area, nameof(Act6To8SideBossPolish), out var live));
        return Assert.IsType<Act6To8SideBossPolish>(live);
    }

    static SpawnedMonster AddAberration(Player player, uint id, int x, int y, bool alive)
    {
        var monster = new SpawnedMonster($"aberration-{id:x}", new PlayerWalk(x, y, speed: 0), 0, 0, maxLife: 100)
        {
            ObjectId = id,
            Variety = new MonsterCatalog.Variety(1176, Act6To8SideBossPolish.LingeringAberration,
                "Lingering Aberration", "Monster", null, []),
            Level = 68,
            Dead = !alive,
            Life = alive ? 100u : 0u,
        };
        player.Area.Monsters[id] = monster;
        return monster;
    }

    static MonsterKill Kill(Player player, SpawnedMonster monster, int x, int y) =>
        new(player, new MonsterInfo(monster.Variety!.Id, monster.Variety.Name, monster.Level, MonsterRarity.Normal, x, y)
        {
            ObjectId = monster.ObjectId,
        });
}

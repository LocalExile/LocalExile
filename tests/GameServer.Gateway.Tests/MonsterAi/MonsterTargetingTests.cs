using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MonsterTargetingTests
{
    static AreaLayout Layout(bool closedSight = false) =>
        new(1, "targeting", 300, 300, 100, 100, (_, _) => true, [])
        {
            Sight = (x, y) => closedSight && x == 105 && y == 100 ? 0 : 1,
        };

    static Player PlayerAt(AreaLayout layout, int x, int y, string name)
    {
        var player = new Player(layout, 1, 1)
        {
            PlayerLife = 500,
            Connection = { PlayerSent = true },
            Character = { Name = name },
        };
        player.Walk.Teleport(x, y, 0);
        return player;
    }

    [Fact]
    public void Perception_sees_a_live_player_in_reach()
    {
        var layout = Layout();
        var observer = PlayerAt(layout, 100, 100, "observer");
        var candidate = PlayerAt(layout, 110, 100, "candidate");

        Assert.True(MonsterPerception.CanSee(observer, candidate, (100, 100), 0, 60));
        Assert.False(MonsterPerception.CanSee(observer, candidate, (100, 100), 0, 5));
    }

    [Fact]
    public void Perception_respects_the_layout_sight_line()
    {
        var layout = Layout(closedSight: true);
        var observer = PlayerAt(layout, 100, 100, "observer");
        var candidate = PlayerAt(layout, 110, 100, "candidate");

        Assert.False(MonsterPerception.CanSee(observer, candidate, (100, 100), 0, 60));
    }

    [Fact]
    public void Perception_nearest_living_ignores_dead_and_out_of_range_players()
    {
        var layout = Layout();
        var runner = PlayerAt(layout, 100, 100, "runner");
        var near = PlayerAt(layout, 110, 100, "near");
        var far = PlayerAt(layout, 130, 100, "far");
        var dead = PlayerAt(layout, 105, 100, "dead");
        dead.PlayerLife = 0;

        var chosen = MonsterPerception.NearestLiving(runner, [dead, near, far], (100, 100), 0, maxRange: 15);

        Assert.Same(near, chosen);
        Assert.Null(MonsterPerception.NearestLiving(runner, [far], (100, 100), 0, maxRange: 5));
    }

    [Fact]
    public void Nearest_selector_takes_a_player_in_reach()
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "player");
        var monster = new SpawnedMonster("nearest", new PlayerWalk(100, 100, 8), 60, 2, 100) { Aggro = true };

        var taken = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(player, 1, monster, (100, 100), 10, 0));

        Assert.Equal(TargetDecision.Accept, taken);
        Assert.Same(player, monster.Target);
    }

    [Fact]
    public void Nearest_selector_rejects_a_player_out_of_reach()
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "player");
        var monster = new SpawnedMonster("nearest", new PlayerWalk(100, 100, 8), 60, 2, 100) { Aggro = true };

        var taken = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(player, 1, monster, (100, 100), 200, 0));

        Assert.Equal(TargetDecision.Pass, taken);
        Assert.Null(monster.Target);
    }

    [Fact]
    public void Taunt_selector_takes_the_taunter_even_out_of_reach()
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "player");
        var monster = new SpawnedMonster("taunted", new PlayerWalk(100, 100, 8), 60, 2, 100)
        {
            Aggro = true,
            TauntedUntil = 10,
            TauntingPlayerId = player.Id,
        };

        var taken = Game.TauntTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(player, 1, monster, (100, 100), 100, 0));

        Assert.Equal(TargetDecision.Accept, taken);
        Assert.Same(player, monster.Target);
    }

    [Fact]
    public void Decoy_selector_rejects_a_monster_without_a_decoy()
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "player");
        var monster = new SpawnedMonster("plain", new PlayerWalk(100, 100, 8), 60, 2, 100) { Aggro = true };

        var taken = Game.DecoyTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(player, 1, monster, (100, 100), 10, 0));

        Assert.Equal(TargetDecision.Pass, taken);
    }

    [Fact]
    public void Nearest_selector_changes_target_once_and_bumps_the_generation()
    {
        var layout = Layout();
        var incumbent = PlayerAt(layout, 130, 100, "incumbent");
        var candidate = PlayerAt(layout, 100, 100, "candidate");
        var monster = new SpawnedMonster("nearest", new PlayerWalk(100, 100, 8), 60, 2, 100)
        {
            Aggro = true,
            Target = incumbent,
            ActionGeneration = 5,
        };

        var taken = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(candidate, 1, monster, (100, 100), 10, 0));

        Assert.Equal(TargetDecision.Accept, taken);
        Assert.Same(candidate, monster.Target);
        Assert.Equal(6, monster.ActionGeneration);
    }

    [Fact]
    public void Nearest_selector_does_not_flip_within_the_target_margin()
    {
        var layout = Layout();
        var incumbent = PlayerAt(layout, 120, 100, "incumbent");
        var candidate = PlayerAt(layout, 100, 100, "candidate");
        var monster = new SpawnedMonster("nearest", new PlayerWalk(100, 100, 8), 60, 2, 100)
        {
            Aggro = true,
            Target = incumbent,
        };

        var taken = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(candidate, 1, monster, (100, 100), 10, 0));

        Assert.Equal(TargetDecision.Pass, taken);
        Assert.Same(incumbent, monster.Target);
    }

    [Fact]
    public void Nearest_selector_keeps_the_incumbent_past_its_reach_for_the_leash_phase()
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "incumbent");
        var monster = new SpawnedMonster("leashed", new PlayerWalk(100, 100, 8), 20, 2, 100)
        {
            Aggro = true,
            Target = player,
        };

        var decision = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(player, 1, monster, (100, 100), 200, 0));

        Assert.Equal(TargetDecision.Accept, decision);
        Assert.Same(player, monster.Target);
    }

    [Fact]
    public void Composite_stops_at_a_reject()
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "player");
        var monster = new SpawnedMonster("plain", new PlayerWalk(100, 100, 8), 60, 2, 100);
        var rejecting = new FixedSelector(TargetDecision.Reject);
        var after = new FixedSelector(TargetDecision.Accept);
        var composite = new Game.CompositeTargetSelector(rejecting, after);

        var decision = composite.Evaluate(new MonsterTargetContext(player, 1, monster, (100, 100), 10, 0));

        Assert.Equal(TargetDecision.Reject, decision);
        Assert.Equal(1, rejecting.Calls);
        Assert.Equal(0, after.Calls);
    }

    sealed class FixedSelector(TargetDecision decision) : ITargetSelector
    {
        public int Calls { get; private set; }

        public TargetDecision Evaluate(in MonsterTargetContext context)
        {
            Calls++;
            return decision;
        }
    }
}

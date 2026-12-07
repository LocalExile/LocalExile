using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Trait("contract", "runtime")]
public sealed class MonsterTargetingTests
{
    static AreaLayout Layout(bool closedSight = false) =>
        new(1, "targeting", 300, 300, 100, 100, (_, _) => true, [])
        {
            Sight = (x, y) => closedSight && x == 105 && y == 100 ? 0 : 1,
        };

    static Player PlayerAt(AreaLayout layout, int x, int y, string name, uint id = 1,
        InstanceState? instance = null)
    {
        var player = new Player(layout, 1, 1)
        {
            Id = id,
            PlayerLife = 500,
            Connection = { PlayerSent = true },
            Character = { Name = name },
            Instance = instance!,
        };
        if (instance is not null) instance.AddPlayer(player);
        player.Walk.Teleport(x, y, 0);
        return player;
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

    [Theory]
    [InlineData(100, true)]
    [InlineData(120, true)]
    [InlineData(121, false)]
    public void Nearest_selector_uses_twice_the_aggro_range_for_a_row_without_min_agro_range(double distance, bool accepted)
    {
        var layout = Layout();
        var player = PlayerAt(layout, 100, 100, "player", 0x200);
        var monster = new SpawnedMonster("chasing", new PlayerWalk(100, 100, 8), 60, 2, 100) { Aggro = true };

        var decision = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(player, 1, monster, (100, 100), distance, 0));

        Assert.Equal(accepted, decision == TargetDecision.Accept);
    }

    [Fact]
    public void Nearest_selector_uses_the_base_notice_and_leash_ranges_for_a_real_min_agro_range()
    {
        var layout = Layout();
        var variety = new MonsterCatalog.Variety(1, "min-max", "min-max", "", null, null, AggroRange: 200)
        {
            MinAgroRange = 100,
        };
        var incumbent = PlayerAt(layout, 250, 100, "incumbent");
        var candidate = PlayerAt(layout, 100, 100, "candidate");

        // A non-aggro monster gives up past MonsterNoticeRange (100), not AggroRange (200).
        var idle = new SpawnedMonster("idle", new PlayerWalk(100, 100, 8), 200, 2, 100)
        {
            Aggro = false,
            Target = incumbent,
            Variety = variety,
        };
        var giveUp = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(incumbent, 1, idle, (100, 100), 150, 0));

        Assert.Equal(TargetDecision.Accept, giveUp);
        Assert.Null(idle.Target);

        // A chase without a live incumbent reaches MonsterLeashRange (AggroRange 200 here), not twice it.
        var chasing = new SpawnedMonster("chasing", new PlayerWalk(100, 100, 8), 200, 2, 100)
        {
            Aggro = true,
            Variety = variety,
        };
        var far = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(candidate, 1, chasing, (100, 100), 201, 0));
        Assert.Equal(TargetDecision.Pass, far);

        var near = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(candidate, 1, chasing, (100, 100), 200, 0));
        Assert.Equal(TargetDecision.Accept, near);
        Assert.Same(candidate, chasing.Target);
    }

    [Fact]
    public void Decoy_selector_rejects_another_players_decoy()
    {
        var layout = Layout();
        var owner = PlayerAt(layout, 100, 100, "owner", 0x101);
        var other = PlayerAt(layout, 100, 100, "other", 0x102);
        var monster = new SpawnedMonster("decoy", new PlayerWalk(100, 100, 8), 60, 2, 100);
        var totem = new TotemState.Totem(1, 1, (100, 100), 100, 10, null);
        monster.DecoyTaunt = (owner, totem, 10);

        var decision = Game.DecoyTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(other, 1, monster, (100, 100), 10, 0));

        Assert.Equal(TargetDecision.Reject, decision);
        Assert.Null(monster.Target);
    }

    [Fact]
    public void Taunt_selector_rejects_another_players_taunt()
    {
        using var harness = new MonsterAiHarness();
        var layout = Layout();
        var instance = new InstanceState();
        var owner = PlayerAt(layout, 100, 100, "owner", 0x101, instance);
        var other = PlayerAt(layout, 100, 100, "other", 0x102, instance);
        var monster = new SpawnedMonster("taunted", new PlayerWalk(100, 100, 8), 60, 2, 100)
        {
            Aggro = true,
            TauntedUntil = 10,
            TauntingPlayerId = owner.Id,
        };

        var decision = Game.TauntTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(other, 1, monster, (100, 100), 100, 0));

        Assert.Equal(TargetDecision.Reject, decision);
        Assert.Null(monster.Target);
    }

    [Fact]
    public void Taunt_selector_passes_when_the_taunter_is_in_grace()
    {
        using var harness = new MonsterAiHarness();
        var layout = Layout();
        var instance = new InstanceState();
        var owner = PlayerAt(layout, 100, 100, "owner", 0x101, instance);
        var other = PlayerAt(layout, 100, 100, "other", 0x102, instance);
        double now = Game.AreaTime(owner);
        owner.EntryProtection.Start(now + 1000, owner.Walk.Position(now), GracePeriod.BuffRow,
            town: false, hideout: false);
        var monster = new SpawnedMonster("taunted", new PlayerWalk(100, 100, 8), 60, 2, 100)
        {
            Aggro = true,
            TauntedUntil = now + 10,
            TauntingPlayerId = owner.Id,
        };
        var context = new MonsterTargetContext(other, 1, monster, (100, 100), 10, now);

        var taunt = Game.TauntTargetSelector.Instance.Evaluate(context);

        Assert.Equal(TargetDecision.Pass, taunt);
        Assert.Null(monster.Target);

        // The pass reaches the nearest rule instead of stopping at the foreign-owner reject.
        var chain = Game.DefaultTargetSelector.Evaluate(context);
        Assert.Equal(TargetDecision.Accept, chain);
        Assert.Same(other, monster.Target);
    }

    [Fact]
    public void Stealth_priority_still_scores_a_companion()
    {
        var layout = Layout();
        var owner = PlayerAt(layout, 100, 100, "owner", 0x101);
        var monster = new SpawnedMonster("stealth", new PlayerWalk(100, 100, 8), 60, 2, 100)
        {
            Aggro = false,
            Attack = MonsterAiHarness.Melee(),
        };
        var companion = new SpawnedMonster("companion", new PlayerWalk(110, 100, 8), 60, 2, 100);
        owner.Area.Monsters[0x500] = companion;
        owner.Companion = new ActiveCompanion(0x500, companion, false);

        // The player is outside the stealth-reduced notice range, but the companion is not: the monster acts.
        var decision = Game.NearestTargetSelector.Instance.Evaluate(
            new MonsterTargetContext(owner, 1, monster, (100, 100), 100, 0, NoticeFactor: 0.1));

        Assert.Equal(TargetDecision.Accept, decision);
        Assert.Same(owner, monster.Target);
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

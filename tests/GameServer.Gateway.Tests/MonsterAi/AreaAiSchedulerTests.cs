using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 7 scheduler core: one plan per due brain, cadence, death unregister, and stale entries after a
/// re-register.</summary>
[Trait("contract", "runtime")]
public sealed class AreaAiSchedulerTests
{
    [Fact]
    public void Scheduler_plans_each_brain_once_per_due_time()
    {
        var scheduler = new AreaAiScheduler();
        var first = new MonsterBrain();
        var second = new MonsterBrain();
        scheduler.Register(first, 0);
        scheduler.Register(second, 0);

        int planned = 0;
        scheduler.Tick(0, (brain, now) =>
        {
            planned++;
            brain.NextThinkAt = now + 1;
        });

        Assert.Equal(2, planned);
        Assert.Equal(2, scheduler.Count);
    }

    [Fact]
    public void Scheduler_respects_next_think_at()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        scheduler.Register(brain, 0);

        int planned = 0;
        void Plan(MonsterBrain b, double now)
        {
            planned++;
            b.NextThinkAt = now + 1;
        }

        scheduler.Tick(0, Plan);
        Assert.Equal(1, planned);
        scheduler.Tick(0.5, Plan);
        Assert.Equal(1, planned);
        scheduler.Tick(1, Plan);
        Assert.Equal(2, planned);
    }

    [Fact]
    public void Scheduler_unregisters_a_dead_brain()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        scheduler.Register(brain, 0);

        scheduler.Tick(0, (b, now) => b.ForceState(MonsterState.Dead, now));

        Assert.Equal(0, scheduler.Count);
        int planned = 0;
        scheduler.Tick(10, (_, _) => planned++);
        Assert.Equal(0, planned);
    }

    [Fact]
    public void Scheduler_ignores_a_stale_entry_after_reregister()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        scheduler.Register(brain, 0);
        scheduler.Unregister(brain);
        scheduler.Register(brain, 0);

        int planned = 0;
        scheduler.Tick(0, (b, now) =>
        {
            planned++;
            b.NextThinkAt = now + 1;
        });

        Assert.Equal(1, planned);
    }

    [Fact]
    public void Scheduler_synthetic_soak_keeps_cadence_and_one_entry_per_brain()
    {
        var scheduler = new AreaAiScheduler();
        var brains = new MonsterBrain[100];
        for (int i = 0; i < brains.Length; i++)
        {
            brains[i] = new MonsterBrain();
            scheduler.Register(brains[i], 0);
        }

        long planned = 0;
        double now = 0;
        double step = MonsterAiCadence.StepSeconds;
        for (int tick = 0; tick < 3600; tick++)
        {
            scheduler.Tick(now, (brain, at) =>
            {
                planned++;
                brain.NextThinkAt = at + step;
            });
            now += step;
        }

        Assert.Equal(100L * 3600, planned);
        Assert.Equal(100, scheduler.Count);
    }

    [Fact]
    public void Scheduler_drops_a_body_removed_from_the_area()
    {
        var area = new GameArea(1);
        var scheduler = new AreaAiScheduler(area);
        var brain = new MonsterBrain();
        var monster = new SpawnedMonster("removed", new PlayerWalk(0, 0, 8), 60, 2, 100);
        area.Monsters[7] = monster;
        scheduler.Register(brain, monster, 7, 0);

        int planned = 0;
        void Plan(MonsterBrain b, double now)
        {
            planned++;
            b.NextThinkAt = now + 1;
        }

        scheduler.Tick(0, Plan);
        area.Monsters.Remove(7);
        scheduler.Tick(1, Plan);

        Assert.Equal(1, planned);
        Assert.Equal(0, scheduler.Count);
    }

    [Fact]
    public void Scheduler_marks_the_frame_due_set_for_the_pass()
    {
        var scheduler = new AreaAiScheduler();
        var scheduled = new MonsterBrain();
        var future = new MonsterBrain { NextThinkAt = 10 };
        scheduler.Register(scheduled, 0);

        scheduler.Tick(0, (brain, now) => brain.NextThinkAt = now + 1);

        Assert.True(scheduler.IsDue(scheduled, 0));
        Assert.False(scheduler.IsDue(future, 0));
        Assert.True(scheduler.IsDue(future, 10));
    }

    [Fact]
    public void Area_pass_thinks_for_an_unregistered_or_due_brain_and_waits_for_a_future_one()
    {
        var area = new GameArea(1);
        var monster = new SpawnedMonster("think", new PlayerWalk(0, 0, 8), 60, 2, 100);
        area.Monsters[1] = monster;

        Assert.True(Game.ThinkNow(area, monster, 0));

        var brain = MonsterBrains.Of(monster);
        Game.SchedulerFor(area).Register(brain, monster, 1, 0);
        brain.NextThinkAt = 10;

        Assert.False(Game.ThinkNow(area, monster, 0));
        Assert.True(Game.ThinkNow(area, monster, 10));
    }

    [Fact]
    public void Lod_engaged_keeps_the_step_cadence()
    {
        var brain = new MonsterBrain { Aggro = true };
        Assert.Equal(MonsterAiCadence.StepSeconds, MonsterAiThink.Interval(brain, 500, AiTimingOptions.Budgeted));

        brain.Aggro = false;
        brain.ForceState(MonsterState.Chase, 0);
        Assert.Equal(MonsterAiCadence.StepSeconds, MonsterAiThink.Interval(brain, 500, AiTimingOptions.Budgeted));
    }

    [Fact]
    public void Lod_idle_thinks_slower_with_distance()
    {
        var brain = new MonsterBrain();
        Assert.Equal(MonsterAiCadence.StepSeconds, MonsterAiThink.Interval(brain, 10, AiTimingOptions.Budgeted));
        Assert.Equal(MonsterAiThink.MidSeconds, MonsterAiThink.Interval(brain, MonsterAiThink.NearCells, AiTimingOptions.Budgeted));
        Assert.Equal(MonsterAiThink.MidSeconds, MonsterAiThink.Interval(brain, MonsterAiThink.MidCells, AiTimingOptions.Budgeted));
        Assert.Equal(MonsterAiThink.FarSeconds, MonsterAiThink.Interval(brain, MonsterAiThink.MidCells + 1, AiTimingOptions.Budgeted));
        Assert.Equal(MonsterAiThink.FarSeconds, MonsterAiThink.Interval(brain, double.PositiveInfinity, AiTimingOptions.Budgeted));
    }

    [Fact]
    public void Base_timing_thinks_every_step_at_every_distance()
    {
        var brain = new MonsterBrain();
        double[] distances = [0, 10, MonsterAiThink.NearCells, MonsterAiThink.MidCells, MonsterAiThink.MidCells + 1, double.PositiveInfinity];
        foreach (double cells in distances)
            Assert.Equal(MonsterAiCadence.StepSeconds, MonsterAiThink.Interval(brain, cells, AiTimingOptions.Base));

        brain.Aggro = true;
        Assert.Equal(MonsterAiCadence.StepSeconds, MonsterAiThink.Interval(brain, 500, AiTimingOptions.Base));

        brain.Aggro = false;
        brain.ForceState(MonsterState.Chase, 0);
        Assert.Equal(MonsterAiCadence.StepSeconds, MonsterAiThink.Interval(brain, 500, AiTimingOptions.Base));
    }

    [Fact]
    public void Base_timing_leaves_the_plan_and_path_budgets_unlimited()
    {
        Assert.False(AiTimingOptions.Base.LevelOfDetail);
        Assert.True(double.IsPositiveInfinity(AiTimingOptions.Base.TickMilliseconds));
        Assert.Equal(int.MaxValue, AiTimingOptions.Base.PathsPerFrame);
        Assert.True(AiTimingOptions.Budgeted.LevelOfDetail);
        Assert.Equal(4.0, AiTimingOptions.Budgeted.TickMilliseconds);
        Assert.Equal(32, AiTimingOptions.Budgeted.PathsPerFrame);

        var budget = new AiTickBudget { Milliseconds = AiTimingOptions.Base.TickMilliseconds };
        budget.Begin();
        for (int i = 0; i < 100; i++) Assert.True(budget.Allow());
        budget.End();
        Assert.Equal(0, budget.Overruns);

        var paths = new PathRequestQueue { PerFrame = AiTimingOptions.Base.PathsPerFrame };
        paths.Begin();
        for (int i = 0; i < 100; i++) Assert.True(paths.TryTake());
        paths.End();
        Assert.Equal(0, paths.Deferred);
    }

    [Fact]
    public void Cadence_takes_its_path_cap_from_the_timing_it_is_created_with()
    {
        // The parameterless constructor keeps the budgeted default the existing tests exercise; only an area's runtime
        // takes the module's mode.
        Assert.Equal(AiTimingOptions.BudgetedPathsPerFrame, new MonsterAiCadence().Paths.PerFrame);
        Assert.Equal(AiTimingOptions.BudgetedPathsPerFrame, new MonsterAiCadence(AiTimingOptions.Budgeted).Paths.PerFrame);
        Assert.Equal(int.MaxValue, new MonsterAiCadence(AiTimingOptions.Base).Paths.PerFrame);
    }

    [Fact]
    public void Lod_wake_pulls_a_deadline_forward_but_never_back()
    {
        var monster = new SpawnedMonster("wake", new PlayerWalk(0, 0, 8), 60, 2, 100);
        var brain = MonsterBrains.Of(monster);

        brain.NextThinkAt = 10;
        MonsterBrains.Wake(monster, 2);
        Assert.Equal(2, brain.NextThinkAt);

        MonsterBrains.Wake(monster, 20);
        Assert.Equal(2, brain.NextThinkAt);
    }

    [Fact]
    public void Budget_allows_the_first_monster_and_defers_the_rest()
    {
        var budget = new AiTickBudget { Milliseconds = 0 };
        budget.Begin();
        Assert.True(budget.Allow());
        Assert.False(budget.Allow());

        budget.End();
        Assert.Equal(1, budget.Overruns);

        budget.Begin();
        Assert.True(budget.Allow());
        Assert.False(budget.Allow());
        budget.End();
        Assert.Equal(2, budget.Overruns);
    }

    [Fact]
    public void Path_budget_defers_over_the_cap_and_resumes_next_frame()
    {
        var paths = new PathRequestQueue { PerFrame = 1 };
        paths.Begin();
        Assert.True(paths.TryTake());
        Assert.False(paths.TryTake());
        paths.End();
        Assert.Equal(1, paths.Deferred);

        paths.Begin();
        Assert.True(paths.TryTake());
        paths.End();
        Assert.Equal(1, paths.LastServed);
    }

    [Fact]
    public void Busy_pass_defers_the_due_brain_to_the_next_frame()
    {
        var area = new GameArea(1);
        var monster = new SpawnedMonster("busy", new PlayerWalk(0, 0, 8), 60, 2, 100);
        area.Monsters[1] = monster;
        var brain = MonsterBrains.Of(monster);
        var scheduler = Game.SchedulerFor(area);
        scheduler.Register(brain, monster, 1, 0);
        scheduler.Tick(0, (b, now) => b.NextThinkAt = now + 10);
        var runtime = Game.RuntimeFor(area);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.Pass = gate.Task;

        Assert.True(Game.DeferAreaPass(area, runtime));
        Assert.True(brain.NextThinkAt <= area.Time);
        Assert.True(scheduler.IsDue(brain, area.Time));

        gate.SetResult();
        Assert.False(Game.DeferAreaPass(area, runtime));
    }

    [Fact]
    public void Budget_denial_defers_the_brain_instead_of_spending_its_lod_interval()
    {
        var scheduler = new AreaAiScheduler();
        var monster = new SpawnedMonster("budget", new PlayerWalk(0, 0, 8), 60, 2, 100);
        var brain = MonsterBrains.Of(monster);
        scheduler.Register(brain, monster, 0);
        scheduler.Tick(0, (b, now) => b.NextThinkAt = now + 10);
        var budget = new AiTickBudget { Milliseconds = 0 };
        budget.Begin();

        Assert.True(Game.AiThinkAllowed(budget, scheduler, monster, 0));
        Assert.False(Game.AiThinkAllowed(budget, scheduler, monster, 0));
        Assert.True(brain.NextThinkAt <= 0);

        budget.End();
        Assert.Equal(1, budget.Overruns);
    }

    [Fact]
    public void Chase_retry_deadline_is_not_spent_when_the_path_budget_denies_the_repath()
    {
        var cadence = new MonsterAiCadence();
        cadence.Paths.Begin();
        for (int i = 0; i < cadence.Paths.PerFrame; i++)
        {
            var filler = new SpawnedMonster($"filler-{i}", new PlayerWalk(0, 0, 8), 60, 2, 100);
            Assert.True(cadence.TryChase(filler, (10, 10), 0));
        }
        var monster = new SpawnedMonster("retry", new PlayerWalk(0, 0, 8), 60, 2, 100)
        {
            LastTarget = (10, 10),
            NextChaseRetryAt = double.NegativeInfinity,
        };

        Assert.False(cadence.TryChase(monster, (10, 10), 0, retryAfterArrival: true));
        Assert.Equal(1, cadence.Paths.Deferred);
        Assert.Equal(double.NegativeInfinity, monster.NextChaseRetryAt);

        // The next frame serves the retry and only then spends the retry deadline.
        cadence.Paths.End();
        cadence.Paths.Begin();
        Assert.True(cadence.TryChase(monster, (10, 10), 0.5, retryAfterArrival: true));
        Assert.Equal(0.5 + MonsterAiCadence.RetrySeconds, monster.NextChaseRetryAt);
        cadence.Paths.End();
    }

    [Fact]
    public void Scheduler_drops_a_dead_body_before_planning()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        var dead = new SpawnedMonster("dead", new PlayerWalk(0, 0, 8), 60, 2, 100) { Dead = true };
        scheduler.Register(brain, dead, 0);

        int planned = 0;
        scheduler.Tick(0, (_, _) => planned++);

        Assert.Equal(0, planned);
        Assert.Equal(0, scheduler.Count);
    }

    [Fact]
    public void Scheduler_plans_a_living_body()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        var living = new SpawnedMonster("living", new PlayerWalk(0, 0, 8), 60, 2, 100);
        scheduler.Register(brain, living, 0);

        int planned = 0;
        scheduler.Tick(0, (b, now) =>
        {
            planned++;
            b.NextThinkAt = now + 1;
        });

        Assert.Equal(1, planned);
        Assert.Equal(1, scheduler.Count);
    }

    [Fact]
    public void Scheduler_defer_keeps_a_brain_due_next_frame()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        scheduler.Register(brain, 0);

        scheduler.Tick(0, (b, now) => b.NextThinkAt = now + 10);
        scheduler.Tick(0.05, (_, _) => { });
        Assert.False(scheduler.IsDue(brain, 0.05));

        scheduler.Defer(brain, 0.05);

        Assert.True(scheduler.IsDue(brain, 0.05));
        Assert.True(brain.NextThinkAt <= 0.05);
    }

    [Fact]
    public void Defer_due_returns_the_whole_frame_to_the_next_one()
    {
        var scheduler = new AreaAiScheduler();
        var first = new MonsterBrain();
        var second = new MonsterBrain();
        scheduler.Register(first, 0);
        scheduler.Register(second, 0);

        scheduler.Tick(0, (brain, now) => brain.NextThinkAt = now + 10);
        scheduler.DeferDue(0.05);

        Assert.True(first.NextThinkAt <= 0.05);
        Assert.True(second.NextThinkAt <= 0.05);

        int planned = 0;
        scheduler.Tick(0.05, (brain, now) =>
        {
            planned++;
            brain.NextThinkAt = now + 1;
        });
        Assert.Equal(2, planned);
    }

    [Fact]
    public void Chase_spends_one_path_slot_when_the_target_changes()
    {
        var cadence = new MonsterAiCadence();
        var monster = new SpawnedMonster("repath", new PlayerWalk(0, 0, 8), 60, 2, 100);

        cadence.Paths.Begin();
        Assert.True(cadence.TryChase(monster, (10, 10), 0));
        cadence.Paths.End();

        Assert.Equal(1, cadence.Paths.LastServed);
        Assert.Equal(0, cadence.Paths.Deferred);
    }

    [Fact]
    public void Chase_does_not_spend_a_path_slot_when_the_target_is_unchanged()
    {
        var cadence = new MonsterAiCadence();
        var monster = new SpawnedMonster("no-repath", new PlayerWalk(0, 0, 8), 60, 2, 100)
        {
            LastTarget = (10, 10),
        };

        cadence.Paths.Begin();
        Assert.False(cadence.TryChase(monster, (10, 10), 0, walking: false));
        cadence.Paths.End();

        Assert.Equal(0, cadence.Paths.LastServed);
        Assert.Equal(0, cadence.Paths.Deferred);
    }

    [Fact]
    public void Scheduler_does_not_spin_when_a_plan_leaves_the_deadline_in_the_past()
    {
        var scheduler = new AreaAiScheduler();
        var brain = new MonsterBrain();
        scheduler.Register(brain, 0);

        int planned = 0;
        void Plan(MonsterBrain b, double now)
        {
            planned++;
            b.NextThinkAt = now;
        }

        scheduler.Tick(0, Plan);
        scheduler.Tick(MonsterAiCadence.StepSeconds, Plan);
        Assert.Equal(2, planned);
    }
}

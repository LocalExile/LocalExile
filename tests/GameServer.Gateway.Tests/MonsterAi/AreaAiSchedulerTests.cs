namespace GameServer.Gateway.Tests;

/// <summary>Stage 7 scheduler core: one plan per due brain, cadence, death unregister, and stale entries after a
/// re-register.</summary>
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

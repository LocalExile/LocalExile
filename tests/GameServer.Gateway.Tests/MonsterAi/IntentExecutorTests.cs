namespace GameServer.Gateway.Tests;

/// <summary>Stage 7 executor ownership: one active action, contact once, cancel once, and no contact after cancel.</summary>
public sealed class IntentExecutorTests
{
    static bool Begin(IntentExecutor executor, uint id, MonsterBrain brain, double now = 0) =>
        executor.TryBegin(id, brain, 1234, 1, now, seconds: 1, contactFraction: 0.5, out _, out _);

    [Fact]
    public void Executor_allows_one_active_action_per_monster()
    {
        var executor = new IntentExecutor();
        var brain = new MonsterBrain();

        Assert.True(Begin(executor, 1, brain));
        Assert.False(Begin(executor, 1, brain, now: 0.1));
        Assert.Equal(1, executor.ActiveCount);
        Assert.True(executor.IsActive(1));
    }

    [Fact]
    public void Executor_accepts_contact_once()
    {
        var executor = new IntentExecutor();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, 1, brain));

        Assert.True(executor.TryContact(1, brain, out var contact));
        Assert.Equal(MonsterActionPhase.Contact, contact!.Phase);
        Assert.False(executor.TryContact(1, brain, out _));
    }

    [Fact]
    public void Executor_cancel_is_once_and_prevents_contact()
    {
        var executor = new IntentExecutor();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, 1, brain));

        Assert.True(executor.TryCancel(1, brain, now: 0.2));
        Assert.False(executor.TryCancel(1, brain, now: 0.2));
        Assert.False(executor.TryContact(1, brain, out _));
        Assert.Equal(0, executor.ActiveCount);
    }

    [Fact]
    public void Executor_complete_releases_the_slot()
    {
        var executor = new IntentExecutor();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, 1, brain));

        Assert.True(executor.TryComplete(1, brain, now: 1.0));
        Assert.False(executor.IsActive(1));
        Assert.True(Begin(executor, 1, brain, now: 1.0));
    }

    [Fact]
    public void Executor_rejects_a_stale_contact_after_a_new_action_reuses_the_monster()
    {
        var executor = new IntentExecutor();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, 1, brain));
        Assert.True(executor.TryCancel(1, brain, 0.2));
        Assert.True(Begin(executor, 1, brain, now: 0.3));

        // The old action id is gone from the brain; the executor's current action is the only one that may contact.
        Assert.True(executor.TryContact(1, brain, out var contact));
        Assert.Equal(2, contact!.Id);
    }
}

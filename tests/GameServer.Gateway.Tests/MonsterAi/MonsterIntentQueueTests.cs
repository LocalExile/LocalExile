using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 7 queue: per-monster ordering, independent monsters, and no ghost entries after take/clear.</summary>
public sealed class MonsterIntentQueueTests
{
    static SpawnedMonster Monster() => new("queue", new PlayerWalk(0, 0, 8), 60, 2, 100);

    static MonsterOrderIntent Order(uint id, MonsterOrderKind kind = MonsterOrderKind.Move) =>
        new(id, Monster(), 1, kind, (0, 0), (1, 1));

    static MonsterActionIntent Action(uint id) =>
        new(MonsterActionIntentKind.BossBar, id, Monster());

    [Fact]
    public void Queue_preserves_order_per_monster()
    {
        var queue = new MonsterIntentQueue();
        queue.Enqueue(1, [new(Order: Order(1)), new(Action: Action(1)), new(Order: Order(1, MonsterOrderKind.Chase))]);

        Assert.Equal(3, queue.CountFor(1));
        Assert.True(queue.TryDequeue(1, out var first));
        Assert.Equal(MonsterOrderKind.Move, first.Order!.Kind);
        Assert.True(queue.TryDequeue(1, out var second));
        Assert.Equal(MonsterActionIntentKind.BossBar, second.Action!.Kind);
        Assert.True(queue.TryDequeue(1, out var third));
        Assert.Equal(MonsterOrderKind.Chase, third.Order!.Kind);
        Assert.False(queue.TryDequeue(1, out _));
    }

    [Fact]
    public void Queue_keeps_monsters_independent()
    {
        var queue = new MonsterIntentQueue();
        queue.Enqueue(1, [new(Order: Order(1))]);
        queue.Enqueue(2, [new(Order: Order(2)), new(Order: Order(2))]);

        Assert.Equal(1, queue.CountFor(1));
        Assert.Equal(2, queue.CountFor(2));
        Assert.True(queue.TryDequeue(2, out var first));
        Assert.Equal(2u, first.Order!.Id);
        Assert.Equal(1, queue.CountFor(2));
        Assert.Equal(1, queue.CountFor(1));
    }

    [Fact]
    public void Queue_take_removes_the_batch()
    {
        var queue = new MonsterIntentQueue();
        queue.Enqueue(1, [new(Order: Order(1)), new(Action: Action(1))]);

        var batch = queue.Take(1);

        Assert.Equal(2, batch.Count);
        Assert.Equal(0, queue.CountFor(1));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public async Task Queue_drain_executes_in_order_and_empties()
    {
        var queue = new MonsterIntentQueue();
        queue.Enqueue(1, [new(Order: Order(1)), new(Action: Action(1))]);
        queue.Enqueue(2, [new(Order: Order(2))]);
        var player = new Player(new(1, "queue", 100, 100, 10, 10, null, []), 1, 1);
        List<string> seen = [];

        await queue.Drain(player, 1.5, (_, intent, now) =>
        {
            Assert.Equal(1.5, now);
            seen.Add($"{intent.Id}:{intent.Action?.Kind.ToString() ?? intent.Order?.Kind.ToString()}");
            return Task.CompletedTask;
        });

        Assert.Equal(["1:Move", "1:BossBar", "2:Move"], seen);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Queue_clear_drops_only_the_named_monster()
    {
        var queue = new MonsterIntentQueue();
        queue.Enqueue(1, [new(Order: Order(1))]);
        queue.Enqueue(2, [new(Order: Order(2))]);

        queue.Clear(1);

        Assert.Equal(0, queue.CountFor(1));
        Assert.Equal(1, queue.Count);
        Assert.True(queue.TryDequeue(2, out _));
    }
}

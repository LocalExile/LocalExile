/// <summary>A queued order or action. The executor drains a monster's queue in order; the union keeps the existing
/// intent records without forcing the queue to know their fields.</summary>
sealed record MonsterIntent(MonsterOrderIntent? Order = null, MonsterActionIntent? Action = null)
{
    public uint Id => Order?.Id ?? Action?.Id ?? 0;
}

/// <summary>Per-monster intent queues. Planning enqueues; the executor drains on the area's frame. One monster's
/// queue never mixes with another's, so ordering within a monster is preserved.</summary>
sealed class MonsterIntentQueue
{
    readonly Dictionary<uint, Queue<MonsterIntent>> pending = [];

    public int Count
    {
        get
        {
            int count = 0;
            foreach (var queue in pending.Values) count += queue.Count;
            return count;
        }
    }

    public int CountFor(uint monsterId) =>
        pending.TryGetValue(monsterId, out var queue) ? queue.Count : 0;

    public void Enqueue(uint monsterId, IReadOnlyList<MonsterIntent> intents)
    {
        if (intents.Count == 0) return;
        if (!pending.TryGetValue(monsterId, out var queue))
            pending[monsterId] = queue = new Queue<MonsterIntent>();
        for (int i = 0; i < intents.Count; i++) queue.Enqueue(intents[i]);
    }

    public bool TryDequeue(uint monsterId, out MonsterIntent intent)
    {
        intent = null!;
        if (!pending.TryGetValue(monsterId, out var queue) || queue.Count == 0) return false;
        intent = queue.Dequeue();
        if (queue.Count == 0) pending.Remove(monsterId);
        return true;
    }

    /// <summary>Removes and returns every queued intent for one monster, for an executor that drains a batch.</summary>
    public IReadOnlyList<MonsterIntent> Take(uint monsterId)
    {
        if (!pending.Remove(monsterId, out var queue)) return [];
        return [.. queue];
    }

    public void Clear(uint monsterId) => pending.Remove(monsterId);

    /// <summary>Drains every queued monster in insertion order. The callback is the executor seam: this queue never
    /// sends a packet or mutates a monster itself.</summary>
    public async Task Drain(Player player, double now, Func<Player, MonsterIntent, double, Task> execute)
    {
        if (pending.Count == 0) return;
        uint[] monsters = [.. pending.Keys];
        foreach (uint monsterId in monsters)
            foreach (var intent in Take(monsterId))
                await execute(player, intent, now);
    }
}

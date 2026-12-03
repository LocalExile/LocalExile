using System.Collections.Generic;

/// <summary>One area's think schedule. Brains are due at their own <see cref="MonsterBrain.NextThinkAt"/>; the queue
/// keeps a version per brain so an unregistered or re-registered entry cannot plan twice. The scheduler only decides
/// who thinks, never what the monster does: the caller's plan action produces intents for the executor.</summary>
sealed class AreaAiScheduler
{
    readonly PriorityQueue<Entry, double> due = new();
    readonly Dictionary<MonsterBrain, long> versions = [];
    readonly Dictionary<MonsterBrain, SpawnedMonster> bodies = [];
    long nextVersion;

    public int Count => versions.Count;

    public void Register(MonsterBrain brain, double now) => Register(brain, null, now);

    /// <summary>Registers a brain with its body so a death or removal drops it before the next plan. The body may be
    /// null for a synthetic scheduler test.</summary>
    public void Register(MonsterBrain brain, SpawnedMonster? monster, double now)
    {
        if (monster is not null) bodies[brain] = monster;
        Schedule(brain, now);
    }

    public void Unregister(MonsterBrain brain)
    {
        versions.Remove(brain);
        bodies.Remove(brain);
    }

    /// <summary>Plans every brain whose deadline has arrived, then schedules it again at the deadline the plan chose.
    /// A dead brain is removed without planning again.</summary>
    public void Tick(double now, Action<MonsterBrain, double> plan)
    {
        while (due.TryPeek(out var entry, out double at) && MonsterAiCadence.Due(now, at))
        {
            due.Dequeue();
            if (!versions.TryGetValue(entry.Brain, out long version) || version != entry.Version) continue;
            if (entry.Brain.State == MonsterState.Dead
                || bodies.TryGetValue(entry.Brain, out var body) && (body.Dead || body.Life == 0))
            {
                Unregister(entry.Brain);
                continue;
            }

            plan(entry.Brain, now);

            if (entry.Brain.State == MonsterState.Dead
                || bodies.TryGetValue(entry.Brain, out body) && (body.Dead || body.Life == 0))
            {
                Unregister(entry.Brain);
                continue;
            }

            double next = entry.Brain.NextThinkAt;
            if (next <= now) next = now + Math.Max(0.001, MonsterAiCadence.StepSeconds);
            Schedule(entry.Brain, next);
        }
    }

    void Schedule(MonsterBrain brain, double at)
    {
        long version = ++nextVersion;
        versions[brain] = version;
        due.Enqueue(new Entry(brain, version), at);
    }

    readonly record struct Entry(MonsterBrain Brain, long Version);
}

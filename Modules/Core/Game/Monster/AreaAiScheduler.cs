using System.Collections.Generic;

/// <summary>One area's think schedule. Brains are due at their own <see cref="MonsterBrain.NextThinkAt"/>; the queue
/// keeps a version per brain so an unregistered or re-registered entry cannot plan twice. The scheduler only decides
/// who thinks, never what the monster does: the caller's plan action produces intents for the executor.</summary>
sealed class AreaAiScheduler(GameArea? area = null)
{
    readonly PriorityQueue<Entry, double> due = new();
    readonly Dictionary<MonsterBrain, long> versions = [];
    readonly Dictionary<MonsterBrain, (SpawnedMonster Body, uint Id)> bodies = [];
    long nextVersion;

    public int Count => versions.Count;

    public void Register(MonsterBrain brain, double now) => Register(brain, null, 0, now);

    /// <summary>Registers a brain with its body so a death or removal drops it before the next plan. The body may be
    /// null for a synthetic scheduler test.</summary>
    public void Register(MonsterBrain brain, SpawnedMonster? monster, double now) =>
        Register(brain, monster, 0, now);

    /// <summary>Registers a body under the area's object id; the area then answers whether the body is still present.
    /// </summary>
    public void Register(MonsterBrain brain, SpawnedMonster? monster, uint id, double now)
    {
        if (monster is not null) bodies[brain] = (monster, id);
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
            if (Gone(entry.Brain))
            {
                Unregister(entry.Brain);
                continue;
            }

            plan(entry.Brain, now);

            if (Gone(entry.Brain))
            {
                Unregister(entry.Brain);
                continue;
            }

            double next = entry.Brain.NextThinkAt;
            if (next <= now) next = now + Math.Max(0.001, MonsterAiCadence.StepSeconds);
            Schedule(entry.Brain, next);
        }
    }

    bool Gone(MonsterBrain brain)
    {
        if (brain.State == MonsterState.Dead) return true;
        if (!bodies.TryGetValue(brain, out var body)) return false;
        if (body.Body.Dead || body.Body.Life == 0) return true;
        // A body removed from the area (a form swap, a consumed corpse) must not keep a ghost tick.
        return area is not null && body.Id != 0
            && !ReferenceEquals(area.Monsters.GetValueOrDefault(body.Id), body.Body);
    }

    void Schedule(MonsterBrain brain, double at)
    {
        long version = ++nextVersion;
        versions[brain] = version;
        due.Enqueue(new Entry(brain, version), at);
    }

    readonly record struct Entry(MonsterBrain Brain, long Version);
}

using System.Collections.Generic;

/// <summary>One area's think schedule. Brains are due at their own <see cref="MonsterBrain.NextThinkAt"/>; the queue
/// keeps a version per brain so an unregistered or re-registered entry cannot plan twice. The scheduler only decides
/// who thinks, never what the monster does: the caller's plan action produces intents for the executor.</summary>
sealed class AreaAiScheduler(GameArea? area = null)
{
    readonly PriorityQueue<Entry, double> due = new();
    readonly Dictionary<MonsterBrain, long> versions = [];
    readonly Dictionary<MonsterBrain, (SpawnedMonster Body, uint Id)> bodies = [];
    readonly HashSet<MonsterBrain> dueNow = [];
    readonly HashSet<MonsterBrain> parked = [];
    int checkedVersion = -1;
    long nextVersion;

    public int Count => versions.Count;

    /// <summary>How many brains the scheduler has planned since it was created (the live LOD count).</summary>
    public long Planned { get; private set; }

    /// <summary>The body a registered brain plans for, for the interval policy's distance. False for a synthetic brain.</summary>
    public bool TryBody(MonsterBrain brain, out SpawnedMonster body)
    {
        if (bodies.TryGetValue(brain, out var entry))
        {
            body = entry.Body;
            return true;
        }
        body = null!;
        return false;
    }

    /// <summary>Whether this brain thinks in the frame the last <see cref="Tick"/> opened. A brain registered after the
    /// tick (a spawn this frame) is still due at its own deadline, so it does not wait a whole step.</summary>
    public bool IsDue(MonsterBrain brain, double now)
    {
        if (parked.Count != 0 && parked.Contains(brain))
        {
            if (bodies[brain].Body.Asleep) return false;
            Resume(brain, now);
        }
        return dueNow.Contains(brain) || brain.NextThinkAt <= now;
    }

    // Sleep is the client's wake-zone decision. A hit can advance a deadline, but cannot
    // issue an order to an actor that the client still has asleep.
    public void Resume(MonsterBrain brain, double now)
    {
        if (!parked.Remove(brain)) return;
        brain.NextThinkAt = now;
        Schedule(brain, now);
    }

    public void PruneParked()
    {
        if (area is null || parked.Count == 0) return;
        // IsDue resumes the actor when it re-enters the planner's query. Only removal
        // needs a sweep, including a death that leaves a corpse in the table.
        if (checkedVersion == area.MonstersVersion && area.Frame % 15 != 1) return;
        checkedVersion = area.MonstersVersion;
        foreach (var brain in parked)
            if (Gone(brain)) Unregister(brain);
    }

    bool OutsidePlanningRange(MonsterBrain brain, Player[]? players, double now)
    {
        if (area is null || !bodies.TryGetValue(brain, out var body)) return false;
        if (body.Body.Asleep) return true;
        if (players is not { Length: > 0 } || brain.Aggro || brain.State != MonsterState.Idle
            || !area.Grid.TryGet(new(body.Id), out var cell, out int radius)) return false;
        // An idle actor can be awake between wake-zone passes. Park it only when no
        // player's planner can see it. Its own aggro range remains a planner decision.
        foreach (var player in players)
            if (Game.InPlanningRange(player.Walk.Position(now), cell, radius)) return false;
        return true;
    }

    /// <summary>Puts a brain back at <paramref name="now"/> so the next frame sees it due instead of losing its whole LOD
    /// interval. The old priority-queue entry becomes stale through its version.</summary>
    internal void Defer(MonsterBrain brain, double now)
    {
        if (!versions.ContainsKey(brain)) return;
        brain.NextThinkAt = now;   // the pass reads IsDue; the stale queue entry is ignored by version
        Schedule(brain, now);
    }

    /// <summary>Defers every brain the last <see cref="Tick"/> opened, for a frame whose pass cannot run.</summary>
    internal void DeferDue(double now)
    {
        foreach (var brain in dueNow) Defer(brain, now);
    }

    public void Register(MonsterBrain brain, double now) => Register(brain, null, 0, now);

    /// <summary>Registers a brain with its body so a death or removal drops it before the next plan. The body may be
    /// null for a synthetic scheduler test.</summary>
    public void Register(MonsterBrain brain, SpawnedMonster? monster, double now) =>
        Register(brain, monster, 0, now);

    /// <summary>Registers a body under the area's object id; the area then answers whether the body is still present.
    /// </summary>
    public void Register(MonsterBrain brain, SpawnedMonster? monster, uint id, double now)
    {
        parked.Remove(brain);
        if (monster is not null) bodies[brain] = (monster, id);
        if (monster is { Asleep: true } && area is not null)
        {
            versions[brain] = ++nextVersion;
            parked.Add(brain);
            return;
        }
        Schedule(brain, now);
    }

    public void Unregister(MonsterBrain brain)
    {
        parked.Remove(brain);
        versions.Remove(brain);
        bodies.Remove(brain);
        dueNow.Remove(brain);
    }

    /// <summary>Whether any queued entry is due at <paramref name="now"/> (fast check before allocating a frame's player
    /// snapshot).</summary>
    public bool HasDue(double now) => due.TryPeek(out _, out double at) && MonsterAiCadence.Due(now, at);

    /// <summary>Clears the previous frame's due set when no brain is due on this frame.</summary>
    public void ClearDue() => dueNow.Clear();

    /// <summary>Plans every brain whose deadline has arrived, then schedules it again at the deadline the plan chose.
    /// A dead brain is removed without planning again. The brains it planned are the frame's due set
    /// (<see cref="IsDue"/>), so the pass thinks about exactly those.</summary>
    public void Tick(double now, Action<MonsterBrain, double> plan, Player[]? players = null)
    {
        dueNow.Clear();
        while (due.TryPeek(out var entry, out double at) && MonsterAiCadence.Due(now, at))
        {
            due.Dequeue();
            if (!versions.TryGetValue(entry.Brain, out long version) || version != entry.Version) continue;
            if (Gone(entry.Brain))
            {
                Unregister(entry.Brain);
                continue;
            }

            if (OutsidePlanningRange(entry.Brain, players, now))
            {
                parked.Add(entry.Brain);
                continue;
            }

            dueNow.Add(entry.Brain);
            Planned++;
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
            && (body.Body.Binding is not { } binding || binding.Id != body.Id || !ReferenceEquals(area, binding.Area));
    }

    void Schedule(MonsterBrain brain, double at)
    {
        long version = ++nextVersion;
        versions[brain] = version;
        due.Enqueue(new Entry(brain, version), at);
    }

    readonly record struct Entry(MonsterBrain Brain, long Version);
}

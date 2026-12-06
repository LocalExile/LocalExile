using GameServer.Core.Diagnostics;

/// <summary>Owns the one active action per monster body. The brain decides and validates a brain action; the packet
/// path can also register its action generation. A cancelled action can never contact because contact is forwarded
/// through the brain's action id. Keying by the body, not the id, keeps two areas with the same object id from sharing
/// an action. The send tasks complete on their own threads, so the bookkeeping is guarded; the area frame is the only
/// caller that starts plans, but a completion can land beside it.</summary>
sealed class IntentExecutor
{
    readonly object gate = new();
    readonly Dictionary<SpawnedMonster, Owned> active = [];
    readonly Dictionary<SpawnedMonster, Pending> pending = [];

    readonly record struct Owned(MonsterAction? BrainAction, int? Generation);
    sealed class Pending(SpawnedMonster monster, int generation)
    {
        public SpawnedMonster Monster { get; } = monster;
        public int Generation { get; } = generation;
        public Task Task { get; set; } = Task.CompletedTask;
    }

    public int ActiveCount { get { lock (gate) return active.Count; } }
    public int PendingCount { get { lock (gate) return pending.Count; } }
    public long Started { get; private set; }
    public long Completed { get; private set; }
    public long Rejected { get; private set; }
    public long Cancelled { get; private set; }

    public bool IsActive(SpawnedMonster monster) { lock (gate) return active.ContainsKey(monster); }

    /// <summary>Starts an executor-owned task. The AI code never fire-and-forgets it: the executor keeps the task and
    /// releases the generation only when it ends. A task that completes synchronously is handled by the entry identity,
    /// not by a stale dictionary write.</summary>
    public bool Start(SpawnedMonster monster, int generation, Func<Task> work)
    {
        Pending entry;
        lock (gate)
        {
            if (!TryBeginGenerationLocked(monster, generation, out _))
            {
                Rejected++;
                return false;
            }
            Started++;
            entry = new Pending(monster, generation);
            pending[monster] = entry;
        }

        // The work runs outside the lock: it may take other locks (the area's monsters, a send gate), and holding
        // this one would make the lock order depend on the caller and could block CancelOwned/Stop behind it.
        Task task = Run(entry, work);

        lock (gate)
        {
            // A synchronous completion already removed the entry; never resurrect it or overwrite a newer action.
            if (pending.TryGetValue(monster, out var current) && ReferenceEquals(current, entry))
                entry.Task = task;
        }
        return true;
    }

    /// <summary>Waits for the currently tracked tasks; used by tests and a future scheduler-owned drain.</summary>
    public Task PendingTasks()
    {
        Task[] tasks;
        lock (gate)
        {
            if (pending.Count == 0) return Task.CompletedTask;
            tasks = new Task[pending.Count];
            int i = 0;
            foreach (var entry in pending.Values) tasks[i++] = entry.Task;
        }
        return Task.WhenAll(tasks);
    }

    async Task Run(Pending entry, Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex)
        {
            // Nothing awaits this task in production: observe it here or the fault is lost.
            Console.WriteLine($"[gateway] intent action failed: {ServerLog.Describe(ex)}");
        }
        finally
        {
            lock (gate)
            {
                if (pending.TryGetValue(entry.Monster, out var current) && ReferenceEquals(current, entry))
                    pending.Remove(entry.Monster);
                TryCompleteGenerationLocked(entry.Monster, entry.Generation);
            }
        }
    }

    public bool TryBegin(SpawnedMonster monster, MonsterBrain brain, int effect, ushort sequence, double now,
        double seconds, double contactFraction, out MonsterAction? action, out string? reason)
    {
        lock (gate)
        {
            if (active.ContainsKey(monster))
            {
                action = null;
                reason = "another action is active";
                return false;
            }
            if (!brain.TryBeginAction(effect, sequence, now, seconds, contactFraction, out action, out reason))
                return false;
            active[monster] = new(action, null);
            return true;
        }
    }

    /// <summary>Accepts the contact for the owned action exactly once. A missing, cancelled, or superseded action is
    /// rejected.</summary>
    public bool TryContact(SpawnedMonster monster, MonsterBrain brain, out MonsterAction? contact)
    {
        lock (gate)
        {
            contact = null;
            if (!active.TryGetValue(monster, out var owned) || owned.BrainAction is not { } brainAction) return false;
            if (!brain.TryContact(brainAction.Id, out contact))
            {
                active.Remove(monster);
                return false;
            }
            active[monster] = new(contact, null);
            return true;
        }
    }

    public bool TryComplete(SpawnedMonster monster, MonsterBrain brain, double now)
    {
        lock (gate)
        {
            if (!active.TryGetValue(monster, out var owned) || owned.BrainAction is not { } brainAction) return false;
            if (!brain.TryComplete(brainAction.Id, now, out _)) return false;
            active.Remove(monster);
            return true;
        }
    }

    /// <summary>Cancels the owned action. The second cancel of the same action returns false, which is the
    /// cancel-once rule a target change relies on.</summary>
    public bool TryCancel(SpawnedMonster monster, MonsterBrain brain, double now)
    {
        lock (gate)
        {
            if (!active.TryGetValue(monster, out var owned) || owned.BrainAction is not { } brainAction) return false;
            if (!brain.TryCancel(brainAction.Id, now, out _)) return false;
            active.Remove(monster);
            return true;
        }
    }

    /// <summary>Registers the packet action generation that currently owns the body. This is the bridge used while the
    /// planner still names actions by <c>Monster.ActionGeneration</c>.</summary>
    public bool TryBeginGeneration(SpawnedMonster monster, int generation, out string? reason)
    {
        lock (gate) return TryBeginGenerationLocked(monster, generation, out reason);
    }

    bool TryBeginGenerationLocked(SpawnedMonster monster, int generation, out string? reason)
    {
        if (active.ContainsKey(monster))
        {
            reason = "another action is active";
            return false;
        }
        active[monster] = new(null, generation);
        reason = null;
        return true;
    }

    /// <summary>Releases the generation slot only when the completing generation is the owner, so a stale task cannot
    /// free a newer action.</summary>
    public bool TryCompleteGeneration(SpawnedMonster monster, int generation)
    {
        lock (gate) return TryCompleteGenerationLocked(monster, generation);
    }

    bool TryCompleteGenerationLocked(SpawnedMonster monster, int generation)
    {
        if (!active.TryGetValue(monster, out var owned) || owned.Generation != generation) return false;
        active.Remove(monster);
        Completed++;
        return true;
    }

    /// <summary>Drops the owned generation. Returns true only for the call that actually owned it, which is the
    /// cancel-once result a target change records. The running task may finish, but its completion can no longer release
    /// a newer generation.</summary>
    public bool CancelOwned(SpawnedMonster monster)
    {
        lock (gate)
        {
            pending.Remove(monster);
            bool had = active.Remove(monster);
            if (had) Cancelled++;
            return had;
        }
    }

    /// <summary>Drops a body that left the area without another action lifecycle step.</summary>
    public void Forget(SpawnedMonster monster) => CancelOwned(monster);
}

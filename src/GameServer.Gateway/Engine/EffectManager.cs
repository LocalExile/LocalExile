using System.Diagnostics;

/// <summary>
/// A timed effect or active behavior managed by <see cref="EffectManager"/> (mirrors PoE <c>0x141ee61a0</c> on both
/// <c>World + 0x90</c> and <c>Entity + 0x58</c>).
/// </summary>
public interface ITimedEffect
{
    /// <summary>Whether the effect is currently active (native flag bit 1 / <c>0x02</c>).</summary>
    bool Active { get; }

    /// <summary>Whether the effect has finished and should be removed (native flag bit 0 / <c>0x01</c>).</summary>
    bool Dead { get; }

    /// <summary>Optional module/owner token for bulk unload cleanup.</summary>
    object? Source { get; }

    /// <summary>Optional diagnostic label for slow-effect attribution.</summary>
    string? Label => null;

    /// <summary>Advances the effect by <paramref name="dt"/> seconds.</summary>
    void Update(float dt);

    /// <summary>Called when the effect is removed or cancelled.</summary>
    void OnRemove() { }
}

/// <summary>
/// Contiguous timed-effect manager mirroring PoE <c>0x141ee61a0</c> (used on both <see cref="World"/> and
/// <see cref="Entity"/>): iterates active effects safely during re-entrant mutations and compacts dead entries in place
/// at the end of <see cref="Update(float)"/> with zero steady-state allocations.
/// </summary>
public sealed class EffectManager
{
    readonly List<ITimedEffect> effects = [];
    readonly List<ITimedEffect> activeScratch = [];
    bool iterating;

    public int Count => effects.Count;

    public void Add(ITimedEffect effect) => effects.Add(effect);

    public void Update(float dt)
    {
        if (effects.Count == 0) return;

        activeScratch.Clear();
        for (int i = 0; i < effects.Count; i++)
        {
            var e = effects[i];
            if (e.Active && !e.Dead) activeScratch.Add(e);
        }

        iterating = true;
        try
        {
            for (int i = 0; i < activeScratch.Count; i++)
            {
                var e = activeScratch[i];
                if (e.Dead) continue;
                long t0 = Stopwatch.GetTimestamp();
                e.Update(dt);
                double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                if (GameServer.Core.Diagnostics.ServerTrace.Budget && ms >= 25)
                    Console.WriteLine($"[effects] {e.Label ?? e.GetType().Name} took {ms:0} ms");
            }
        }
        finally
        {
            iterating = false;
            activeScratch.Clear();
        }

        CompactDead();
    }

    public void Drop(object source)
    {
        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var e = effects[i];
            if (!ReferenceEquals(e.Source, source)) continue;
            e.OnRemove();
            effects.RemoveAt(i);
        }
    }

    public void Clear()
    {
        for (int i = 0; i < effects.Count; i++)
            effects[i].OnRemove();
        effects.Clear();
    }

    void CompactDead()
    {
        if (iterating) return;
        int write = 0;
        int count = effects.Count;
        for (int i = 0; i < count; i++)
        {
            var e = effects[i];
            if (e.Dead)
            {
                e.OnRemove();
                continue;
            }
            if (write != i) effects[write] = e;
            write++;
        }
        if (write < count) effects.RemoveRange(write, count - write);
    }
}

/// <summary>
/// A scheduled callback handle in <see cref="DelayedCallbackQueue"/> (mirrors PoE <c>World + 0xf8/+0x100</c>,
/// <c>0x141ecbc30</c>, extended with optional periodic interval, entity ownership, and module source cleanup).
/// </summary>
public sealed class ScheduledCallback
{
    Action<ScheduledCallback>? onTick;
    Action<ScheduledCallback>? onEnd;
    Action? onCancel;
    object? source;

    public long StartFrame { get; internal set; }
    public long EndFrame { get; set; } = long.MaxValue;
    public int Interval { get; init; }
    public Action<ScheduledCallback>? OnTick { get => onTick; init => onTick = value; }
    public Action<ScheduledCallback>? OnEnd { get => onEnd; init => onEnd = value; }
    public Action? OnCancel { get => onCancel; init => onCancel = value; }
    public EntityId? Owner { get; init; }
    public object? Source { get => source; init => source = value; }
    public string? Label { get; init; }
    public bool Cancelled { get; private set; }
    public long Ticks { get; private set; }

    internal long NextDueFrame;
    internal bool Completed;

    public void Cancel()
    {
        if (Cancelled) return;
        Cancelled = true;
        Completed = true;
        var cancel = onCancel;
        onTick = null;
        onEnd = null;
        onCancel = null;
        source = null;
        cancel?.Invoke();
    }

    public long FramesLeft(long frame) => Math.Max(0, EndFrame - frame);

    internal long ComputeNextDue()
    {
        if (Interval <= 0) return EndFrame;
        long tick = StartFrame + (Ticks + 1) * Interval;
        return Math.Min(tick, EndFrame);
    }

    internal void MarkTicked() => Ticks++;
}

/// <summary>
/// Native PoE <c>World</c> delayed-callback vector (<c>0x141ecbc30</c>): stores active callbacks in a contiguous array
/// with O(1) minimum-due tracking and in-place compaction on expiry, eliminating priority-queue ghost-entry bloat and
/// per-frame heap churn.
/// </summary>
public sealed class DelayedCallbackQueue(EntityManager entities)
{
    readonly List<ScheduledCallback> entries = [];
    readonly List<ScheduledCallback> pendingAdd = [];
    long earliestDue = long.MaxValue;
    bool stepping;

    public int Count => entries.Count + pendingAdd.Count;

    public ScheduledCallback Add(ScheduledCallback callback, long frame)
    {
        callback.StartFrame = frame;
        callback.NextDueFrame = callback.ComputeNextDue();
        if (stepping)
            pendingAdd.Add(callback);
        else
            entries.Add(callback);
        if (callback.NextDueFrame < earliestDue)
            earliestDue = callback.NextDueFrame;
        return callback;
    }

    public ScheduledCallback After(long frame, long frames, Action<ScheduledCallback> onEnd, EntityId? owner = null, object? source = null) =>
        Add(new ScheduledCallback { EndFrame = frame + frames, OnEnd = onEnd, Owner = owner, Source = source }, frame);

    public ScheduledCallback Every(long frame, int interval, Action<ScheduledCallback> onTick, long frames = long.MaxValue,
        Action<ScheduledCallback>? onEnd = null, EntityId? owner = null, object? source = null) =>
        Add(new ScheduledCallback
        {
            Interval = Math.Max(1, interval),
            EndFrame = frames == long.MaxValue ? long.MaxValue : frame + frames,
            OnTick = onTick,
            OnEnd = onEnd,
            Owner = owner,
            Source = source,
        }, frame);

    /// <summary>
    /// Steps all due callbacks at <paramref name="frame"/> in registration order and compacts completed/cancelled entries
    /// in place (mirrors <c>0x141ecbc30</c>).
    /// </summary>
    public void Update(long frame)
    {
        if (entries.Count == 0 && pendingAdd.Count == 0) return;

        if (pendingAdd.Count > 0)
        {
            for (int i = 0; i < pendingAdd.Count; i++) entries.Add(pendingAdd[i]);
            pendingAdd.Clear();
        }

        // Fast skip: if no callback is due yet and no dynamic EndFrame could have shortened below earliestDue.
        bool anyDirtyOrDue = frame >= earliestDue;
        if (!anyDirtyOrDue)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var cb = entries[i];
                if (cb.Cancelled || cb.Completed || cb.ComputeNextDue() <= frame)
                {
                    anyDirtyOrDue = true;
                    break;
                }
            }
            if (!anyDirtyOrDue) return;
        }

        stepping = true;
        long nextEarliest = long.MaxValue;
        try
        {
            int count = entries.Count;
            for (int i = 0; i < count; i++)
            {
                var cb = entries[i];
                if (cb.Cancelled || cb.Completed) continue;
                if (cb.Owner is { } owner && !entities.Exists(owner.Value))
                {
                    cb.Cancel();
                    continue;
                }

                long due = cb.ComputeNextDue();
                cb.NextDueFrame = due;
                if (due > frame)
                {
                    if (due < nextEarliest) nextEarliest = due;
                    continue;
                }

                if (due >= cb.EndFrame)
                {
                    cb.Completed = true;
                    long t0 = Stopwatch.GetTimestamp();
                    cb.OnEnd?.Invoke(cb);
                    double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (GameServer.Core.Diagnostics.ServerTrace.Budget && ms >= 25)
                        Console.WriteLine($"[callbacks] {cb.Label ?? cb.OnEnd?.Method.Name ?? "end"} (owner 0x{cb.Owner?.Value ?? 0:x}) took {ms:0} ms");
                    continue;
                }

                cb.MarkTicked();
                {
                    long t0 = Stopwatch.GetTimestamp();
                    cb.OnTick?.Invoke(cb);
                    double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (ms >= 25)
                        Console.WriteLine($"[callbacks] {cb.Label ?? cb.OnTick?.Method.Name ?? "tick"} (owner 0x{cb.Owner?.Value ?? 0:x}) took {ms:0} ms");
                }
                if (!cb.Cancelled && !cb.Completed)
                {
                    long next = cb.ComputeNextDue();
                    cb.NextDueFrame = next;
                    if (next < nextEarliest) nextEarliest = next;
                }
            }
        }
        finally
        {
            stepping = false;
        }

        // Compact completed/cancelled entries in place (mirrors 0x141ecbc30 loop).
        int write = 0;
        int total = entries.Count;
        for (int i = 0; i < total; i++)
        {
            var cb = entries[i];
            if (cb.Cancelled || cb.Completed) continue;
            if (write != i) entries[write] = cb;
            write++;
        }
        if (write < total) entries.RemoveRange(write, total - write);

        if (pendingAdd.Count > 0)
        {
            for (int i = 0; i < pendingAdd.Count; i++)
            {
                var cb = pendingAdd[i];
                if (cb.Cancelled || cb.Completed) continue;
                entries.Add(cb);
                if (cb.NextDueFrame < nextEarliest) nextEarliest = cb.NextDueFrame;
            }
            pendingAdd.Clear();
        }

        earliestDue = nextEarliest;
    }

    public void DropOwner(EntityId owner)
    {
        for (int i = 0; i < entries.Count; i++)
            if (!entries[i].Cancelled && entries[i].Owner == owner) entries[i].Cancel();
        for (int i = 0; i < pendingAdd.Count; i++)
            if (!pendingAdd[i].Cancelled && pendingAdd[i].Owner == owner) pendingAdd[i].Cancel();
    }

    public void Drop(object source)
    {
        for (int i = 0; i < entries.Count; i++)
            if (!entries[i].Cancelled && ReferenceEquals(entries[i].Source, source)) entries[i].Cancel();
        for (int i = 0; i < pendingAdd.Count; i++)
            if (!pendingAdd[i].Cancelled && ReferenceEquals(pendingAdd[i].Source, source)) pendingAdd[i].Cancel();
    }
}

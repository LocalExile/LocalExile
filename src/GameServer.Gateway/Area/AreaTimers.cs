/// <summary>
/// Something that ends at a frame, and may tick every <see cref="Interval"/> frames until then: a buff's duration, a
/// cooldown, a "recently" window, a burn's damage ticks. Frames, not seconds: an area's frames stop while it is paused or
/// empty, and so do its timers. <see cref="EndFrame"/> long.MaxValue is a timer that only ticks until cancelled.
/// </summary>
public sealed class AreaTimer
{
    Action<AreaTimer>? onTick, onEnd;
    Action? onCancel;
    object? source;
    public long StartFrame { get; internal set; }
    public long EndFrame
    {
        get;
        set
        {
            field = value;
            if (Queued && value < Due) Scheduler?.BringForward(this);
        }
    } = long.MaxValue;
    /// <summary>0: no ticks, only the end. Otherwise OnTick runs every Interval frames after the start, before the end.</summary>
    public int Interval { get; init; }
    public Action<AreaTimer>? OnTick { get => onTick; init => onTick = value; }
    public Action<AreaTimer>? OnEnd { get => onEnd; init => onEnd = value; }
    /// <summary>Runs once when the timer is cancelled (explicitly, by <see cref="AreaTimers.DropOwner"/>, or on module unload).</summary>
    public Action? OnCancel { get => onCancel; init => onCancel = value; }
    /// <summary>The entity it belongs to: when that entity is gone the timer lapses without running.</summary>
    public EntityId? Owner { get; init; }
    /// <summary>What made it (a module): dropped with it (AreaTimers.Drop).</summary>
    public object? Source { get => source; init => source = value; }
    public bool Cancelled { get; private set; }
    /// <summary>The ticks run so far.</summary>
    public long Ticks { get; private set; }

    internal long Due, Order;
    internal bool Queued;
    internal AreaTimers? Scheduler;
    public void Cancel()
    {
        if (Cancelled) return;
        Cancelled = true;
        Scheduler?.Retire(this);
        var cancel = onCancel;
        onTick = null;
        onEnd = null;
        onCancel = null;
        source = null;
        cancel?.Invoke();
    }
    public long FramesLeft(long frame) => Math.Max(0, EndFrame - frame);

    internal long NextDue()
    {
        if (Interval <= 0) return EndFrame;
        long tick = Deadline(StartFrame, (Ticks + 1) * Interval);
        return Math.Min(tick, EndFrame);
    }

    internal static long Deadline(long start, long delay) =>
        delay > 0 && start > long.MaxValue - delay ? long.MaxValue : start + delay;

    internal void Ticked() => Ticks++;
}

/// <summary>
/// An area's timers: one collection, ordered by when each is next due, and one update a frame that runs only the ones due
/// (a timer that is not due costs nothing). A callback may add, cancel or change timers; one added for this frame or before
/// runs in the next frame's update.
/// </summary>
public sealed class AreaTimers
{
    readonly Entities entities;
    readonly HashSet<AreaTimer> active = [];
    readonly List<AreaTimer> added = [];
    bool updating;

    public AreaTimers(Entities entities)
    {
        this.entities = entities;
        entities.Removed += DropOwner;
    }
    readonly PriorityQueue<AreaTimer, (long Due, long Order)> queue = new();
    long order;

    public int Count => active.Count;

    /// <summary>Starts <paramref name="timer"/> at <paramref name="frame"/>.</summary>
    public AreaTimer Add(AreaTimer timer, long frame)
    {
        if (timer.Cancelled || timer.Scheduler is not null) return timer;
        timer.StartFrame = frame;
        timer.Scheduler = this;
        timer.Order = order++;
        active.Add(timer);
        if (updating) added.Add(timer);
        else Enqueue(timer);
        return timer;
    }

    /// <summary>A timer that ends in <paramref name="frames"/> frames.</summary>
    public AreaTimer After(long frame, long frames, Action<AreaTimer> onEnd, EntityId? owner = null, object? source = null) =>
        Add(new AreaTimer { EndFrame = AreaTimer.Deadline(frame, frames), OnEnd = onEnd, Owner = owner, Source = source }, frame);

    /// <summary>A timer that ticks every <paramref name="interval"/> frames, for <paramref name="frames"/> frames (or until
    /// cancelled).</summary>
    public AreaTimer Every(long frame, int interval, Action<AreaTimer> onTick, long frames = long.MaxValue, Action<AreaTimer>? onEnd = null,
        EntityId? owner = null, object? source = null) =>
        Add(new AreaTimer { Interval = Math.Max(1, interval), EndFrame = AreaTimer.Deadline(frame, frames),
            OnTick = onTick, OnEnd = onEnd, Owner = owner, Source = source }, frame);

    void Enqueue(AreaTimer timer)
    {
        timer.Due = timer.NextDue();
        timer.Queued = true;
        queue.Enqueue(timer, (timer.Due, timer.Order));
    }

    // Later deadlines are reconciled when the old deadline comes up. Earlier ones must move now.
    internal void BringForward(AreaTimer timer)
    {
        if (queue.Remove(timer, out _, out _)) Enqueue(timer);
    }

    internal void Retire(AreaTimer timer)
    {
        if (timer.Queued) queue.Remove(timer, out _, out _);
        timer.Queued = false;
        timer.Scheduler = null;
        active.Remove(timer);
    }

    /// <summary>Runs every timer due at or before <paramref name="frame"/>, in due order (then in the order they were added).</summary>
    public void Update(long frame)
    {
        if (updating) return;
        updating = true;
        try
        {
            while (queue.TryPeek(out var timer, out var at) && at.Due <= frame)
            {
                queue.Dequeue();
                timer.Queued = false;
                if (timer.Owner is { } owner && !entities.Exists(owner)) { Retire(timer); continue; }
                if (timer.NextDue() != timer.Due) { Enqueue(timer); continue; }
                if (timer.Due >= timer.EndFrame)
                {
                    Retire(timer);
                    timer.OnEnd?.Invoke(timer);
                    continue;
                }
                timer.Ticked();
                try { timer.OnTick?.Invoke(timer); }
                catch { Retire(timer); throw; }
                if (!timer.Cancelled) Enqueue(timer);
            }
        }
        finally
        {
            updating = false;
            foreach (var timer in added)
                if (!timer.Cancelled) Enqueue(timer);
            added.Clear();
        }
    }

    /// <summary>Cancels every timer owned by <paramref name="owner"/> and releases its callbacks immediately.</summary>
    public void DropOwner(EntityId owner)
    {
        List<AreaTimer>? dropped = null;
        foreach (var timer in active)
            if (timer.Owner == owner) (dropped ??= []).Add(timer);
        if (dropped is not null)
            foreach (var timer in dropped) timer.Cancel();
    }

    /// <summary>Cancels every timer <paramref name="source"/> made (a module unloading).</summary>
    public void Drop(object source)
    {
        List<AreaTimer>? dropped = null;
        foreach (var timer in active)
            if (ReferenceEquals(timer.Source, source)) (dropped ??= []).Add(timer);
        if (dropped is not null)
            foreach (var timer in dropped) timer.Cancel();
    }
}

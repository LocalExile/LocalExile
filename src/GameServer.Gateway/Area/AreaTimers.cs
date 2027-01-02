/// <summary>
/// Something that ends at a frame, and may tick every <see cref="Interval"/> frames until then: a buff's duration, a
/// cooldown, a "recently" window, a burn's damage ticks. Frames, not seconds: an area's frames stop while it is paused or
/// empty, and so do its timers. <see cref="EndFrame"/> long.MaxValue is a timer that only ticks until cancelled.
/// </summary>
public sealed class AreaTimer
{
    const int StateActive = 0, StateCompleted = 1, StateCancelled = 2;

    Action<AreaTimer>? onTick, onEnd;
    Action? onCancel;
    object? source;
    long endFrame = long.MaxValue;
    int state;
    AreaTimers? scheduler;

    public long StartFrame { get; internal set; }
    public long EndFrame
    {
        get => Volatile.Read(ref endFrame);
        set
        {
            Volatile.Write(ref endFrame, value);
            Volatile.Read(ref scheduler)?.OnEndFrameChanged(this);
        }
    }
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
    public bool Cancelled => Volatile.Read(ref state) == StateCancelled;
    internal bool Done => Volatile.Read(ref state) != StateActive;
    /// <summary>The ticks run so far.</summary>
    public long Ticks { get; private set; }

    // A registered server-driven player can run without a framed entity.
    internal Player.AreaRegistration? UnframedOwner;
    internal long Due, Order;
    internal bool Queued;
    internal AreaTimers? Scheduler
    {
        get => Volatile.Read(ref scheduler);
        set => Volatile.Write(ref scheduler, value);
    }

    public void Cancel() => TakeCancellation()?.Invoke();

    internal Action? TakeCancellation()
    {
        if (Interlocked.CompareExchange(ref state, StateCancelled, StateActive) != StateActive) return null;
        Volatile.Read(ref scheduler)?.Retire(this);
        var cancel = onCancel;
        ClearCallbacks();
        return cancel;
    }

    internal Action<AreaTimer>? TryComplete()
    {
        if (Interlocked.CompareExchange(ref state, StateCompleted, StateActive) != StateActive) return null;
        var end = onEnd;
        ClearCallbacks();
        return end;
    }

    void ClearCallbacks()
    {
        onTick = null;
        onEnd = null;
        onCancel = null;
        source = null;
    }

    public long FramesLeft(long frame) => Math.Max(0, EndFrame - frame);

    internal long NextDue()
    {
        long end = EndFrame;
        if (Interval <= 0) return end;
        long tick = Deadline(StartFrame, (Ticks + 1) * Interval);
        return Math.Min(tick, end);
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
    readonly Lock gate;
    readonly Action<EntityId>? retired;
    readonly Entities entities;
    readonly HashSet<AreaTimer> active = [];
    readonly List<AreaTimer> added = [];
    bool updating;

    public AreaTimers(Entities entities) : this(entities, new(), null) { }

    internal AreaTimers(Entities entities, Lock gate, Action<EntityId>? retired)
    {
        this.gate = gate;
        this.retired = retired;
        this.entities = entities;
        entities.Removed += DropOwner;
    }
    readonly PriorityQueue<AreaTimer, (long Due, long Order)> queue = new();
    long order;

    public int Count
    {
        get { lock (gate) return active.Count; }
    }

    /// <summary>Starts <paramref name="timer"/> at <paramref name="frame"/>.</summary>
    public AreaTimer Add(AreaTimer timer, long frame)
    {
        lock (gate)
        {
            if (timer.Done || timer.Scheduler is not null) return timer;
            timer.StartFrame = frame;
            timer.Scheduler = this;
            Interlocked.MemoryBarrier();
            if (timer.Done)
            {
                timer.Scheduler = null;
                return timer;
            }
            timer.Order = order++;
            active.Add(timer);
            if (updating) added.Add(timer);
            else EnqueueLocked(timer);
        }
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

    void EnqueueLocked(AreaTimer timer)
    {
        timer.Due = timer.NextDue();
        timer.Queued = true;
        queue.Enqueue(timer, (timer.Due, timer.Order));
    }

    // Later deadlines are reconciled when the old deadline comes up. Earlier ones must move now.
    internal void OnEndFrameChanged(AreaTimer timer)
    {
        lock (gate)
            if (ReferenceEquals(timer.Scheduler, this) && timer.Queued && timer.EndFrame < timer.Due
                && queue.Remove(timer, out _, out _))
                EnqueueLocked(timer);
    }

    internal void Retire(AreaTimer timer)
    {
        lock (gate) RetireLocked(timer);
    }

    void RetireLocked(AreaTimer timer, bool notify = true)
    {
        if (!ReferenceEquals(timer.Scheduler, this)) return;
        if (timer.Queued) queue.Remove(timer, out _, out _);
        timer.Queued = false;
        timer.Scheduler = null;
        active.Remove(timer);
        if (notify && timer.Owner is { } owner) retired?.Invoke(owner);
    }

    /// <summary>Runs every timer due at or before <paramref name="frame"/>, in due order (then in the order they were added).</summary>
    public void Update(long frame)
    {
        lock (gate)
        {
            if (updating) return;
            updating = true;
        }
        try
        {
            while (true)
            {
                AreaTimer timer;
                Action<AreaTimer>? onEnd = null;
                Action<AreaTimer>? onTick = null;
                bool ended = false, missingOwner;
                lock (gate)
                {
                    if (!queue.TryPeek(out timer!, out var at) || at.Due > frame) break;
                    queue.Dequeue();
                    timer.Queued = false;
                    if (timer.Done) { RetireLocked(timer); continue; }
                    missingOwner = timer.Owner is { } owner && !entities.Exists(owner)
                        && !(timer.UnframedOwner?.EntityOwner is { Closed: false } player
                            && (timer.EndFrame != long.MaxValue || player.CanPublishToArea || player.LeavingArea));
                    if (missingOwner) RetireLocked(timer);
                    else if (timer.NextDue() != timer.Due) { EnqueueLocked(timer); continue; }
                    else if (timer.Due >= timer.EndFrame)
                    {
                        // The end callback can renew an effect even during a roster gap.
                        // Reconsider an absent owner only after its successor timer is installed.
                        RetireLocked(timer, notify: false);
                        onEnd = timer.TryComplete();
                        ended = true;
                    }
                    else
                    {
                        timer.Ticked();
                        onTick = timer.OnTick;
                    }
                }
                // A deferred addition can miss the owner's removal notification.
                if (missingOwner) { timer.Cancel(); continue; }
                if (ended)
                {
                    try { onEnd?.Invoke(timer); }
                    finally { if (timer.Owner is { } id) retired?.Invoke(id); }
                    continue;
                }
                if (onTick is not null)
                {
                    try { onTick(timer); }
                    catch
                    {
                        lock (gate) RetireLocked(timer);
                        throw;
                    }
                }
                lock (gate)
                {
                    if (!timer.Done && ReferenceEquals(timer.Scheduler, this)) EnqueueLocked(timer);
                }
            }
        }
        finally
        {
            lock (gate)
            {
                updating = false;
                foreach (var timer in added)
                    if (!timer.Done && ReferenceEquals(timer.Scheduler, this)) EnqueueLocked(timer);
                added.Clear();
            }
        }
    }

    /// <summary>Cancels every timer owned by <paramref name="owner"/> and releases its callbacks immediately.</summary>
    public void DropOwner(EntityId owner) => AreaCleanup.Run(DetachOwner(owner));

    internal bool HasOwner(EntityId owner)
    {
        lock (gate)
            foreach (var timer in active)
                if (timer.Owner == owner) return true;
        return false;
    }

    // Mark cancelled before reusing an id, but invoke the callbacks outside the roster
    // and component locks. TakeCancellation removes the timer from active.
    internal Action? DetachOwner(EntityId owner)
    {
        List<AreaTimer>? dropped = null;
        Action? callbacks = null;
        lock (gate)
        {
            foreach (var timer in active)
                if (timer.Owner == owner) (dropped ??= []).Add(timer);
            if (dropped is not null)
                foreach (var timer in dropped) callbacks += timer.TakeCancellation();
        }
        return callbacks;
    }

    /// <summary>Cancels every timer <paramref name="source"/> made (a module unloading).</summary>
    public void Drop(object source)
    {
        List<(AreaTimer Timer, long Due)>? dropped = null;
        lock (gate)
        {
            foreach (var timer in active)
                if (ReferenceEquals(timer.Source, source))
                    (dropped ??= []).Add((timer, timer.Queued ? timer.Due : timer.NextDue()));
            dropped?.Sort(static (a, b) => a.Due != b.Due ? a.Due.CompareTo(b.Due) : a.Timer.Order.CompareTo(b.Timer.Order));
        }
        if (dropped is not null)
            foreach (var (timer, _) in dropped) AreaCleanup.Run(timer.TakeCancellation());
    }
}

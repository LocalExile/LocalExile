using System.Buffers.Binary;

/// <summary>The native common header's scheduling fields, independent of its update target.</summary>
public readonly record struct WorldOrder(uint Key, ushort Checkpoint = 0) : IComparable<WorldOrder>
{
    public static readonly WorldOrder First = new(0), Last = new(uint.MaxValue);
    // 142183ce0 consumes the first and last phases without comparing checkpoints; 142184680 compares them unsigned.
    public int CompareTo(WorldOrder other)
    {
        int key = Key.CompareTo(other.Key);
        return key != 0 || Key is 0 or uint.MaxValue ? key : Checkpoint.CompareTo(other.Checkpoint);
    }
}

/// <summary>One object's incarnation, never resolved again by numeric ID. The producer retires it with the object.</summary>
public sealed class WorldObject
{
    public enum BirthState { Reserved, Admitted, Ready, Retired }
    static long nextSequence;
    internal static long LatestSequence => Volatile.Read(ref nextSequence);
    internal static long NextSequence() => Interlocked.Increment(ref nextSequence);
    internal readonly long Sequence = NextSequence();
    internal Player.ProjectileRegistration? Registration;
    // Nonzero for a private copy, including a reconstruction that borrows a shared sequence.
    long viewerSequence;
    internal long ViewerSequence
    {
        get => Volatile.Read(ref viewerSequence);
        set => Volatile.Write(ref viewerSequence, value);
    }
    // Shared and direct births can both own replay before their first frame reaches the viewer.
    long areaSequence;
    internal long? AreaSequence
    {
        get => Volatile.Read(ref areaSequence) is > 0 and var value ? value : null;
        set => Volatile.Write(ref areaSequence, value ?? 0);
    }
    public readonly WorldOutput Owner;
    public BirthState State;
    public bool RemovalRequested;
    /// <summary>Whether this object's create was admitted/written through this connection's own output rather than only
    /// admitted through the shared area delta.</summary>
    public bool Direct;
    public readonly TaskCompletionSource<bool> Invalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource<bool> Removal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource<bool> Birth = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public WorldObject(WorldOutput owner, uint id, bool ready, bool placeholder = false)
    {
        Owner = owner; Id = id; State = ready ? BirthState.Ready : BirthState.Reserved; Placeholder = placeholder;
        if (ready) Birth.SetResult(true);
    }
    public uint Id { get; }
    /// <summary>Inserted by a record that named an ID before this connection saw its create; the real create retires it.</summary>
    public bool Placeholder { get; }
    public long? CreationFrame { get; set; }
    public bool IsReady => Owner.IsReady(this);
    /// <summary>Cancel an unadmitted reservation. Published/admitted objects require an explicit Remove record.</summary>
    public void Retire() => Owner.Retire(this);
    /// <summary>Successful removal delimiter. Await outside gameplay gates before reusing this numeric ID.</summary>
    public Task<bool> Removed => Removal.Task;
}

/// <summary>One explicitly framed record. Construction owns a copy; transmission never mutates the producer's bytes.</summary>
public sealed class OutputRecord
{
    public enum RecordKind { Immediate, World, Create, AfterBirth, Remove }
    public RecordKind Kind { get; }
    public WorldObject? Object { get; }
    public WorldOrder Order { get; }
    public string? Log { get; }
    public bool SharedView { get; }
    internal int FinalUpdateCount { get; private init; }
    readonly byte[] bytes;
    OutputRecord(RecordKind kind, byte[] bytes, string? log, WorldObject? target = null, WorldOrder order = default, bool sharedView = false)
    {
        Kind = kind; this.bytes = bytes.ToArray(); Log = log; Object = target; Order = order; SharedView = sharedView;
        if (kind == RecordKind.Immediate) return;
        // Only a declared SINGLE record is checked. This is not a parser or a classifier for opaque Send(byte[]).
        if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != target!.Id
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)) != order.Key
            || BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)) != order.Checkpoint)
            throw new ArgumentException("The single World record does not match its declared target/order.", nameof(bytes));
        if ((BinaryPrimitives.ReadUInt16BigEndian(bytes) == 0x2bb) != (kind == RecordKind.Create))
            throw new ArgumentException("Creates require an explicit birth record.", nameof(bytes));
        if ((BinaryPrimitives.ReadUInt16BigEndian(bytes) == 0x2bd) != (kind == RecordKind.Remove))
            throw new ArgumentException("Removals require an explicit lifecycle record.", nameof(bytes));
    }
    public byte[] CopyBytes() => bytes.ToArray();
    internal byte[] Bytes => bytes;
    internal static void ValidateWorld(WorldObject target, WorldOrder order, byte[] bytes)
    {
        if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != target.Id
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)) != order.Key
            || BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)) != order.Checkpoint)
            throw new ArgumentException("The single World record does not match its declared target/order.", nameof(bytes));
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        if (id == 0x2bb) throw new ArgumentException("Creates require an explicit birth record.", nameof(bytes));
        if (id == 0x2bd) throw new ArgumentException("Removals require an explicit lifecycle record.", nameof(bytes));
    }
    /// <summary>The life this record gives its object's life pool (S→C 0x1b1 with pool 0); null for any other record.
    /// 0 is the object's death on a client whose copy lived.</summary>
    public uint? LifeWritten => Kind is RecordKind.World or RecordKind.AfterBirth && bytes.Length >= 21
        && BinaryPrimitives.ReadUInt16BigEndian(bytes) == 0x1b1 && bytes[20] == 0
        ? BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)) : null;
    public OutputRecord AsSharedView() =>
        new(Kind, bytes, Log, Object, Order, sharedView: true) { FinalUpdateCount = FinalUpdateCount };
    public static OutputRecord Immediate(byte[] bytes, string? log = null) => new(RecordKind.Immediate, bytes, log);
    public static OutputRecord World(WorldObject target, WorldOrder order, byte[] bytes, string? log = null) =>
        new(RecordKind.World, bytes, log, target, order);
    public static OutputRecord Create(WorldObject target, byte[] bytes, string? log = null) =>
        Create(target, WorldOrder.Last, bytes, log);
    // Bootstrap/predictive retain their producer's actual header; active lockstep validates the native tail phase.
    public static OutputRecord Create(WorldObject target, WorldOrder order, byte[] bytes, string? log = null) =>
        new(RecordKind.Create, bytes, log, target, order);
    /// <summary>Already committed presentation only: no action/position factory may run early and use this as a delay.</summary>
    public static OutputRecord AfterBirth(WorldObject target, WorldOrder order, byte[] bytes, string? log = null) =>
        new(RecordKind.AfterBirth, bytes, log, target, order);
    /// <summary>Invalidate future action factories now; preserve admitted output and publish removal after birth.</summary>
    public static OutputRecord Remove(WorldObject target, WorldOrder order, byte[] bytes, string? log = null) =>
        new(RecordKind.Remove, bytes, log, target, order);

    /// <summary>The immediately preceding presentation belongs only to this removal, even after batching.</summary>
    public static OutputRecord RemoveAfterUpdate(WorldObject target, WorldOrder order, byte[] bytes, string? log) =>
        RemoveAfterUpdate(target, order, bytes, log, 1);
    public static OutputRecord RemoveAfterUpdate(WorldObject target, WorldOrder order, byte[] bytes, string? log, int count) =>
        new(RecordKind.Remove, bytes, log, target, order) { FinalUpdateCount = count };
}

public sealed class OutputBatch
{
    public IReadOnlyList<OutputRecord> Records { get; }
    /// <summary>Write unframed records together and publish their lifetimes only after that write succeeds.</summary>
    public bool CombineDirect { get; init; }

    public OutputBatch(params OutputRecord[] records)
    {
        // Validate before admission can retire a handle or queue part of a terminal batch.
        Records = Array.AsReadOnly(records.ToArray());
        for (int i = 0; i < Records.Count; i++)
        {
            int count = Records[i].FinalUpdateCount;
            if (count < 0 || count > i) throw new ArgumentException("Invalid terminal presentation count.");
            for (int j = i - count; j < i; j++)
                if (!ReferenceEquals(Records[j].Object, Records[i].Object)
                    || Records[j].Kind is not (OutputRecord.RecordKind.World or OutputRecord.RecordKind.AfterBirth))
                    throw new ArgumentException("A terminal presentation must precede its own removal.");
        }
    }

    public static readonly OutputBatch Empty = new();
}

/// <summary>Synchronous admission scope. Tracks even dynamic birth reservations if its factory fails or is suppressed.</summary>
public sealed class WorldAdmission
{
    readonly WorldOutput owner;
    List<WorldObject>? births;
    bool finished;
    public WorldAdmission(WorldOutput owner, IReadOnlyList<WorldObject> creates)
    {
        this.owner = owner;
        if (creates.Count > 0) births = [.. creates];
    }
    public WorldObject NewObject(uint id)
    {
        if (finished) throw new InvalidOperationException("World admission has ended.");
        var result = owner.NewObject(id); (births ??= []).Add(result); return result;
    }
    // A synchronous nested producer owns only its new reservations until it returns an accepted batch.
    // Suppressing it cancels those reservations without cancelling earlier work in the outer transaction.
    public OutputBatch? Capture(Func<WorldAdmission, OutputBatch?> atGate)
    {
        if (finished) throw new InvalidOperationException("World admission has ended.");
        var child = new WorldAdmission(owner, []);
        bool accepted = false;
        try
        {
            if (atGate(child) is not { } batch) return null;
            if (child.births is { Count: > 0 } childBirths) (births ??= []).AddRange(childBirths);
            child.Finish(true); accepted = true;
            return batch;
        }
        finally { if (!accepted) child.Finish(false); }
    }
    public IReadOnlyList<WorldObject> Births => births ?? (IReadOnlyList<WorldObject>)Array.Empty<WorldObject>();
    public void Finish(bool accepted)
    {
        finished = true;
        if (!accepted && births is not null) foreach (var birth in births) owner.CancelReservation(birth);
    }
}

/// <summary>Connection-owned output and birth lifetimes. Queued state contains bytes/metadata, never module delegates.</summary>
public sealed class WorldOutput
{
    public sealed record Packet(byte[] Bytes, string? Log, WorldOrder Order, WorldObject? Creates = null, WorldObject? Removes = null, bool IsWorld = true, bool SharedView = false)
    {
        internal WorldObject? Target { get; init; }
    }
    public sealed record Frame(IReadOnlyList<Packet> Packets, IReadOnlyList<WorldObject> Births, IReadOnlyList<WorldObject> Removals);
    readonly Player? viewer;
    public WorldOutput() { }
    internal WorldOutput(Player viewer) => this.viewer = viewer;

    readonly object sync = new();
    readonly Dictionary<uint, WorldObject> objects = [];
    readonly TaskCompletionSource<bool> closedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<Packet> frame = [];
    readonly List<OutputRecord> prepared = [];
    volatile bool closed;
    volatile bool started;
    int preparedCount;
    long number;
    public bool Started => started;
    public bool Closed { get { lock (sync) return closed; } }
    public Task ClosedTask => closedSignal.Task;

    public WorldObject NewObject(uint id)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (objects.TryGetValue(id, out var existing))
            {
                // A record for an unseen ID may have inserted a placeholder before this create was queued. It never
                // reached the client, so the create replaces it instead of failing the connection.
                if (!existing.Placeholder)
                    throw new InvalidOperationException("World object ID is still reserved or published; await its removal before replacement.");
                Retire(existing);
            }
            var birth = new WorldObject(this, id, false); objects.Add(id, birth); return birth;
        }
    }
    /// <summary>Explicit bootstrap/previously established object; never use this to bypass a pending creation.</summary>
    public WorldObject ExistingObject(uint id)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (objects.ContainsKey(id)) throw new InvalidOperationException("World object ID already has an incarnation.");
            var established = new WorldObject(this, id, true) { Direct = true }; objects.Add(id, established); return established;
        }
    }
    /// <summary>Whether the id has an incarnation in this output: a create reserved, admitted or published. One without
    /// is not known to have been created yet: <see cref="PublishedObject"/> would take it as established, and a create
    /// still to come (a kill's queued drop) would then fail.</summary>
    public bool Has(uint id)
    {
        lock (sync) return objects.ContainsKey(id);
    }

    /// <summary>Look up a live or pending create without inventing a placeholder for a retired object.</summary>
    public WorldObject? ActiveObject(uint id) => ActiveObject(id, allowUntracked: false);

    /// <summary>For an unframed predictive create, pin a placeholder that a later create will retire.</summary>
    public WorldObject? ActiveObject(uint id, bool allowUntracked)
    {
        lock (sync)
        {
            if (closed) return null;
            var target = allowUntracked ? PublishedObject(id) : objects.GetValueOrDefault(id);
            if (target is null || (!allowUntracked && target.Placeholder)) return null;
            return target.State != WorldObject.BirthState.Retired && !target.RemovalRequested ? target : null;
        }
    }

    /// <summary>Whether <paramref name="id"/> has a real (non-placeholder) ready incarnation that has not been queued for removal.</summary>
    public bool IsPublished(uint id)
    {
        lock (sync) return !closed && objects.TryGetValue(id, out var target)
            && !target.Placeholder && target.State == WorldObject.BirthState.Ready && !target.RemovalRequested;
    }

    /// <summary>Whether this connection's own output has admitted or written a create for <paramref name="id"/>.</summary>
    public bool HasDirect(uint id)
    {
        lock (sync) return objects.TryGetValue(id, out var target) && target.Direct;
    }

    // The caller identifies an already published object. A pending birth is returned as pending, never bypassed.
    public WorldObject PublishedObject(uint id)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (objects.TryGetValue(id, out var value)) return value;
            // A record may name an ID whose create is still queued behind it (a pickup racing a drop). Keep a
            // placeholder that the real create retires, so the record can still be admitted without blocking that create.
            var placeholder = new WorldObject(this, id, true, placeholder: true);
            if (Program.ReplayableEntity(id) && viewer?.Connection.AreaCopyOf(id) is { } copy)
            {
                placeholder.AreaSequence = copy.Sequence;
                placeholder.ViewerSequence = copy.Viewer;
            }
            objects.Add(id, placeholder); return placeholder;
        }
    }

    internal long? CreationOf(uint id)
    {
        lock (sync) return objects.GetValueOrDefault(id)?.AreaSequence;
    }

    // A lockstep entrant can owe the shared birth in its first local frame.
    internal bool HasEntryCopy(uint id, long sequence)
    {
        lock (sync)
        {
            if (objects.GetValueOrDefault(id) is { Direct: true, State: WorldObject.BirthState.Admitted } pending)
                return pending.ViewerSequence == 0 && pending.AreaSequence == sequence;
            return viewer?.Connection.AreaCopyOf(id) is { Viewer: 0 } visible && visible.Sequence == sequence;
        }
    }

    internal Player.ProjectileRegistration? PendingRegistration(uint id)
    {
        lock (sync)
        {
            if (objects.GetValueOrDefault(id) is not { State: WorldObject.BirthState.Reserved
                or WorldObject.BirthState.Admitted } target) return null;
            return target.Registration ??= new(id, null);
        }
    }

    public bool IsReady(WorldObject target)
    {
        lock (sync) return Published(target) && !target.RemovalRequested;
    }
    bool Published(WorldObject target) => !closed && ReferenceEquals(target.Owner, this)
        && target.State == WorldObject.BirthState.Ready;

    bool InvalidBirths(IReadOnlyList<WorldObject> targets)
    {
        lock (sync)
        {
            if (closed) return true;
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                if (target.State == WorldObject.BirthState.Retired || target.RemovalRequested) return true;
            }
            return false;
        }
    }

    bool AllReady(IReadOnlyList<WorldObject> targets)
    {
        for (int i = 0; i < targets.Count; i++)
            if (!IsReady(targets[i])) return false;
        return true;
    }

    public Task<bool> AwaitBirths(IReadOnlyList<WorldObject> targets)
    {
        if (targets.Count == 0) return Task.FromResult(true);
        if (InvalidBirths(targets)) return Task.FromResult(false);
        for (int i = 0; i < targets.Count; i++)
            if (!targets[i].Birth.Task.IsCompleted) return AwaitBirthsSlow(targets);
        return Task.FromResult(AllReady(targets));
    }

    async Task<bool> AwaitBirthsSlow(IReadOnlyList<WorldObject> targets)
    {
        var pending = targets.Select(t => t.Birth.Task).Where(t => !t.IsCompleted).Distinct().ToList();
        if (pending.Count == 0) return AllReady(targets);
        // A later prerequisite's retirement must cancel this wait even if the first birth never completes.
        Task invalidated = Task.WhenAny(targets.Select(t => (Task)t.Invalidated.Task).Append(closedSignal.Task));
        while (pending.Count > 0)
        {
            await Task.WhenAny(pending.Cast<Task>().Append(invalidated));
            if (InvalidBirths(targets)) return false;
            foreach (var ready in pending.Where(t => t.IsCompleted).ToArray())
            {
                if (!await ready) return false;
                pending.Remove(ready);
            }
        }
        return AllReady(targets);
    }
    public void CheckOwner(WorldObject target)
    {
        if (!ReferenceEquals(target.Owner, this)) throw new ArgumentException("A World incarnation belongs to another connection.");
    }
    public void CancelReservation(WorldObject target)
    {
        lock (sync)
        {
            CheckOwner(target);
            if (target.State == WorldObject.BirthState.Reserved) Retire(target);
        }
    }
    public void Retire(WorldObject target)
    {
        lock (sync)
        {
            CheckOwner(target);
            if (!target.Placeholder && target.State is WorldObject.BirthState.Admitted or WorldObject.BirthState.Ready)
                throw new InvalidOperationException("An admitted object needs an explicit Remove record; accepted creation/presentation cannot be cancelled.");
            target.State = WorldObject.BirthState.Retired;
            if (objects.GetValueOrDefault(target.Id) == target) objects.Remove(target.Id);
            target.Invalidated.TrySetResult(false);
            target.Birth.TrySetResult(false);
            target.Removal.TrySetResult(false);
        }
    }
    public void Close()
    {
        lock (sync)
        {
            if (closed) return;
            closed = true;
            foreach (var target in objects.Values)
            {
                target.State = WorldObject.BirthState.Retired; target.Birth.TrySetResult(false);
                target.Invalidated.TrySetResult(false); target.Removal.TrySetResult(false);
            }
            closedSignal.TrySetResult(false);
            objects.Clear(); frame.Clear(); prepared.Clear(); Volatile.Write(ref preparedCount, 0);
        }
    }
    public void Begin(long frameNumber)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (started) throw new InvalidOperationException("World frames already started.");
            number = frameNumber; started = true;
        }
    }

    /// <summary>A batch that goes to the area's frame (AreaDelta) instead of this output: its births and removals are
    /// done here at once (the area writes them to every connection in order), so nothing waits on them.</summary>
    public void Shared(OutputBatch batch, WorldAdmission admission)
    {
        if (!TryShared(batch, admission, out _)) throw new ObjectDisposedException(nameof(WorldOutput));
    }

    // Called under sync. Only explicit terminal batches can lose a presentation when the removal is redundant.
    static void SkipRemoval(IReadOnlyList<OutputRecord> source, int index, ref List<OutputRecord>? filtered)
    {
        if (filtered is null)
        {
            filtered = new(source.Count);
            for (int i = 0; i < index; i++) filtered.Add(source[i]);
        }
        int count = source[index].FinalUpdateCount;
        if (count > 0) filtered.RemoveRange(filtered.Count - count, count);
    }

    internal bool TryShared(OutputBatch batch, WorldAdmission admission, out IReadOnlyList<OutputRecord> records,
        bool waitForFrame = false)
    {
        records = batch.Records;
        lock (sync)
        {
            if (closed) return false;
            foreach (var birth in admission.Births)
                if (birth.State == WorldObject.BirthState.Retired) return false;
            foreach (var birth in admission.Births)
            {
                if (waitForFrame) birth.AreaSequence = WorldObject.NextSequence();
                birth.State = waitForFrame && Program.ReplayableEntity(birth.Id)
                    ? WorldObject.BirthState.Admitted : WorldObject.BirthState.Ready;
            }
            List<OutputRecord>? filtered = null;
            for (int i = 0; i < batch.Records.Count; i++)
            {
                var record = batch.Records[i];
                if (record.Kind == OutputRecord.RecordKind.Remove && record.Object is { } target && ReferenceEquals(target.Owner, this))
                {
                    if (target.State == WorldObject.BirthState.Retired || target.RemovalRequested)
                    {
                        SkipRemoval(records, i, ref filtered);
                        continue;
                    }
                    // The connection already owes its own queued create and presentations.
                    // Keep the sender's terminal records behind those, even when the shared
                    // removal is taken before this connection is due.
                    if (target.Direct && target.State == WorldObject.BirthState.Admitted)
                    {
                        target.RemovalRequested = true;
                        for (int j = i - record.FinalUpdateCount; j <= i; j++) prepared.Add(records[j]);
                        Volatile.Write(ref preparedCount, prepared.Count);
                        filtered?.Add(record);
                        continue;
                    }
                    target.State = WorldObject.BirthState.Retired;
                    if (objects.GetValueOrDefault(target.Id) == target) objects.Remove(target.Id);
                }
                filtered?.Add(record);
            }
            if (filtered is not null) records = filtered;
        }
        foreach (var birth in admission.Births)
            if (birth.State == WorldObject.BirthState.Ready) birth.Birth.TrySetResult(true);
        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (record.Kind == OutputRecord.RecordKind.Remove && record.Object is { } target && ReferenceEquals(target.Owner, this))
            {
                target.Invalidated.TrySetResult(false);
                if (target.State == WorldObject.BirthState.Retired)
                {
                    target.Birth.TrySetResult(false);
                    target.Removal.TrySetResult(true);
                }
            }
        }
        return true;
    }

    public IReadOnlyList<Packet> Admit(OutputBatch batch, WorldAdmission admission, bool framed) =>
        TryAdmit(batch, admission, framed, out _) ?? throw new ObjectDisposedException(nameof(WorldOutput));

    /// <summary>Admission of one World record for an already-published incarnation (no births or removals), under the
    /// same state lock and checks as <see cref="TryAdmit"/>: false means the connection closed or the object is not ready.</summary>
    internal bool TryAdmitSingle(WorldObject target)
    {
        lock (sync) return !closed && Published(target) && !target.RemovalRequested;
    }

    // Called under SendGate. Refuse a retired connection atomically with admission under the state lock.
    internal IReadOnlyList<Packet>? TryAdmit(OutputBatch batch, WorldAdmission admission, bool framed,
        out IReadOnlyList<OutputRecord> records)
    {
        records = batch.Records;
        lock (sync)
        {
            if (closed) return null;
            var births = admission.Births;
            for (int i = 0; i < births.Count; i++)
            {
                var birth = births[i];
                for (int j = 0; j < i; j++)
                    if (ReferenceEquals(birth, births[j])) throw new ArgumentException("Duplicate birth declaration.");
                CheckOwner(birth);
                if (birth.State == WorldObject.BirthState.Retired) return null;
                int creates = 0;
                for (int j = 0; j < batch.Records.Count; j++)
                    if (batch.Records[j].Kind == OutputRecord.RecordKind.Create && ReferenceEquals(batch.Records[j].Object, birth))
                        creates++;
                if (birth.State != WorldObject.BirthState.Reserved || creates != 1)
                    throw new ArgumentException("Every reserved birth needs exactly one create in its admitted batch.");
            }
            // Two producers can each notice one object leave (its taker, and a view's synchronisation of what is left).
            // A Remove of an incarnation whose removal is already admitted or written repeats that removal and adds
            // nothing; the rest of its batch is admitted. Any other record for a leaving incarnation is still refused.
            HashSet<WorldObject>? repeated = null;
            List<OutputRecord>? filtered = null;
            var sourceRecords = batch.Records;
            for (int i = 0; i < sourceRecords.Count; i++)
            {
                var record = sourceRecords[i];
                bool skip = false;
                if (record.Kind == OutputRecord.RecordKind.Remove && record.Object is { } leaving)
                {
                    if (leaving.State == WorldObject.BirthState.Retired || leaving.RemovalRequested) skip = true;
                    else if (!(repeated ??= new()).Add(leaving)) skip = true;
                }
                if (skip)
                {
                    SkipRemoval(sourceRecords, i, ref filtered);
                    continue;
                }
                filtered?.Add(record);
            }
            records = filtered ?? sourceRecords;
            HashSet<WorldObject>? precedingCreates = null;
            HashSet<WorldObject>? removing = null;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record.Object is not { } target) continue;
                CheckOwner(target);
                if (target.State == WorldObject.BirthState.Retired || target.RemovalRequested
                    || removing is not null && removing.Contains(target))
                    throw new ArgumentException("Retired or removing World incarnation.");
                if (record.Kind == OutputRecord.RecordKind.Create)
                {
                    bool declared = false;
                    for (int j = 0; j < births.Count; j++)
                        if (ReferenceEquals(births[j], target)) { declared = true; break; }
                    if (!declared) throw new ArgumentException("Undeclared World birth.");
                    if (framed && record.Order != WorldOrder.Last)
                        throw new ArgumentException("An active lockstep create must carry ffffffff/0000; output never rekeys bytes.");
                    (precedingCreates ??= new()).Add(target);
                }
                else if (record.Kind == OutputRecord.RecordKind.World && !IsReady(target))
                    throw new ArgumentException("A stateful World update must await its birth before admission.");
                else if (record.Kind is OutputRecord.RecordKind.AfterBirth or OutputRecord.RecordKind.Remove)
                {
                    if (!Published(target) && precedingCreates?.Contains(target) != true && target.State != WorldObject.BirthState.Admitted)
                        throw new ArgumentException("Prepared output needs an admitted or preceding birth.");
                    if (record.Kind == OutputRecord.RecordKind.Remove)
                    {
                        // 142183ce0's tail follows object ticks. All 5,153 coastw1/ret2 removals use it;
                        // checkpoints include 0, 4 and 8, which this whole phase ignores.
                        if (framed && record.Order.Key != uint.MaxValue)
                            throw new ArgumentException("An active lockstep removal must carry key ffffffff; output never rekeys bytes.");
                        (removing ??= new()).Add(target);
                    }
                }
            }
            foreach (var birth in births) { birth.State = WorldObject.BirthState.Admitted; birth.Direct = true; birth.CreationFrame = framed ? number : null; }
            if (removing is not null)
                foreach (var target in removing) { target.RemovalRequested = true; target.Invalidated.TrySetResult(false); }
            List<Packet> immediate = [];
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (framed && (record.Kind is OutputRecord.RecordKind.AfterBirth or OutputRecord.RecordKind.Remove)
                    && !Published(record.Object!))
                { prepared.Add(record); Volatile.Write(ref preparedCount, prepared.Count); continue; }
                var packet = PacketOf(record);
                if (framed && record.Kind != OutputRecord.RecordKind.Immediate) frame.Add(packet);
                else immediate.Add(packet);
            }
            return immediate;
        }
    }
    static Packet PacketOf(OutputRecord record) => new(record.Bytes, record.Log, record.Order,
        record.Kind == OutputRecord.RecordKind.Create ? record.Object : null,
        record.Kind == OutputRecord.RecordKind.Remove ? record.Object : null,
        record.Kind != OutputRecord.RecordKind.Immediate, record.SharedView) { Target = record.Object };

    static readonly Frame EmptyFrame = new(Array.Empty<Packet>(), Array.Empty<WorldObject>(), Array.Empty<WorldObject>());

    internal void CollectPendingCreateIds(ref List<uint>? into)
    {
        lock (sync)
        {
            for (int i = 0; i < frame.Count; i++)
                if (frame[i].Creates is { } obj)
                    (into ??= []).Add(obj.Id);
        }
    }

    public Frame TakeFrame()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            int count = frame.Count;
            if (count == 0) return EmptyFrame;
            var packets = new Packet[count];
            frame.CopyTo(packets);
            frame.Clear();
            SortPacketsStable(packets);
            int birthCount = 0, removalCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (packets[i].Creates is not null) birthCount++;
                if (packets[i].Removes is not null) removalCount++;
            }
            WorldObject[] births = birthCount == 0 ? Array.Empty<WorldObject>() : new WorldObject[birthCount];
            WorldObject[] removals = removalCount == 0 ? Array.Empty<WorldObject>() : new WorldObject[removalCount];
            int bi = 0, ri = 0;
            for (int i = 0; i < count; i++)
            {
                if (packets[i].Creates is { } b) births[bi++] = b;
                if (packets[i].Removes is { } r) removals[ri++] = r;
            }
            return new(packets, births, removals);
        }
    }

    // Stable sort preserving admission order within identical WorldOrder keys (matching LINQ OrderBy).
    static void SortPacketsStable(Packet[] packets)
    {
        int n = packets.Length;
        if (n <= 1) return;
        bool sorted = true;
        for (int i = 1; i < n; i++)
            if (packets[i - 1].Order.CompareTo(packets[i].Order) > 0) { sorted = false; break; }
        if (sorted) return;
        if (n <= 32)
        {
            InsertionSort(packets.AsSpan());
            return;
        }
        var scratch = System.Buffers.ArrayPool<Packet>.Shared.Rent(n);
        try
        {
            const int Run = 16;
            var span = packets.AsSpan();
            for (int start = 0; start < n; start += Run)
                InsertionSort(span.Slice(start, Math.Min(Run, n - start)));
            var src = span;
            var dst = scratch.AsSpan(0, n);
            bool swapped = false;
            for (int width = Run; width < n; width <<= 1)
            {
                for (int left = 0; left < n; left += width << 1)
                {
                    int mid = Math.Min(left + width, n);
                    int right = Math.Min(left + (width << 1), n);
                    int i = left, j = mid, k = left;
                    while (i < mid && j < right)
                        dst[k++] = src[i].Order.CompareTo(src[j].Order) <= 0 ? src[i++] : src[j++];
                    if (i < mid) src.Slice(i, mid - i).CopyTo(dst.Slice(k));
                    else if (j < right) src.Slice(j, right - j).CopyTo(dst.Slice(k));
                }
                var tmp = src; src = dst; dst = tmp;
                swapped = !swapped;
            }
            if (swapped) src.CopyTo(span);
        }
        finally
        {
            Array.Clear(scratch, 0, n);
            System.Buffers.ArrayPool<Packet>.Shared.Return(scratch);
        }
    }

    static void InsertionSort(Span<Packet> span)
    {
        for (int i = 1; i < span.Length; i++)
        {
            var current = span[i];
            int j = i - 1;
            while (j >= 0 && span[j].Order.CompareTo(current.Order) > 0)
            {
                span[j + 1] = span[j];
                j--;
            }
            span[j + 1] = current;
        }
    }
    /// <summary>Gets an existing ready published incarnation (including an already-created placeholder, which is
    /// admissible like <see cref="PublishedObject"/> would return) without creating one. Used by the hot single-record
    /// batch path; false falls back to <see cref="PublishedObject"/> so absence/closed semantics match.</summary>
    internal bool TryGetDirectPublished(uint id, out WorldObject target)
    {
        lock (sync)
        {
            if (!closed && objects.TryGetValue(id, out var found) && ReferenceEquals(found.Owner, this)
                && found.State == WorldObject.BirthState.Ready && !found.RemovalRequested
                && found.Birth.Task.IsCompletedSuccessfully)
            {
                target = found;
                return true;
            }
            target = null!;
            return false;
        }
    }

    /// <summary>Whether <paramref name="target"/> is a real (non-placeholder) ready incarnation that has not been
    /// queued for removal and whose birth presentation has completed.</summary>
    public bool IsPresented(WorldObject target)
    {
        lock (sync)
            return Published(target) && !target.Placeholder && !target.RemovalRequested && target.Birth.Task.IsCompletedSuccessfully;
    }

    // Departure owns the send gate. A create still in the queue never reached the client, so
    // cancel it and its presentations together. An already written object needs a real removal.
    internal bool PrepareDeparture(Player.DepartureObject item, HashSet<WorldObject> discard, out WorldObject? target)
    {
        lock (sync)
        {
            if (!objects.TryGetValue(item.Id, out target)) return true;
            if (target.Sequence > item.Through && !target.Placeholder || target.RemovalRequested) return false;
            discard.Add(target);
            if (target.State is WorldObject.BirthState.Reserved or WorldObject.BirthState.Admitted)
            {
                objects.Remove(item.Id);
                target.State = WorldObject.BirthState.Retired;
                target.Invalidated.TrySetResult(false);
                target.Birth.TrySetResult(false);
                target.Removal.TrySetResult(false);
                return false;
            }
            target.RemovalRequested = true;
            target.Invalidated.TrySetResult(false);
            return true;
        }
    }

    internal void DiscardRecords(HashSet<WorldObject> discard)
    {
        if (discard.Count == 0) return;
        lock (sync)
        {
            frame.RemoveAll(packet => packet.Target is { } target && discard.Contains(target));
            prepared.RemoveAll(record => record.Object is { } target && discard.Contains(target));
            Volatile.Write(ref preparedCount, prepared.Count);
        }
    }

    // A shared birth is admissible to the area immediately. Other producers wait
    // until this viewer actually receives it. A replacement also ends any older handle.
    internal void PrepareAreaCreate(AreaDelta.Record record, ref List<WorldObject>? births,
        ref List<WorldObject>? removals)
    {
        uint id = record.Entity;
        long sequence = record.CreateSequence;
        lock (sync)
        {
            if (!objects.TryGetValue(id, out var target)) return;
            if (target.Placeholder)
            {
                target.AreaSequence ??= sequence;
                target.ViewerSequence = record.ViewerSequence;
            }
            if (target.AreaSequence == sequence)
            {
                if (target.State == WorldObject.BirthState.Admitted && target.ViewerSequence == record.ViewerSequence)
                    (births ??= []).Add(target);
            }
            else if (target.AreaSequence < sequence && !target.RemovalRequested)
            {
                target.RemovalRequested = true;
                target.Invalidated.TrySetResult(false);
                (removals ??= []).Add(target);
            }
        }
    }

    // An owned frame can reserve a different handle while a predictive write awaits I/O.
    internal WorldObject? DirectPredecessor(uint id)
    {
        lock (sync)
            return objects.GetValueOrDefault(id) is { State: not WorldObject.BirthState.Reserved } prior ? prior : null;
    }

    // A newer direct copy suppressed this admitted area birth before it reached the wire.
    // Retire only that exact incarnation and complete its birth unsuccessfully.
    internal bool RetireSkippedAreaCreate(uint id, long areaSequence, long viewerSequence)
    {
        lock (sync)
        {
            if (closed || !objects.TryGetValue(id, out var target)) return false;
            if (target.State != WorldObject.BirthState.Admitted || target.Direct || target.Placeholder)
                return false;
            if (target.AreaSequence != areaSequence || target.ViewerSequence != viewerSequence) return false;
            target.RemovalRequested = true;
            target.Invalidated.TrySetResult(false);
            if (frame.Count != 0 || prepared.Count != 0) DiscardRecords([target]);
            Written([], [target], frameEnded: false);
            return true;
        }
    }

    // A predictive write can finish a shared incarnation without another frame for its sender.
    internal void RemovedDirect(uint id, long sequence, WorldObject expected)
    {
        lock (sync)
        {
            if (!objects.TryGetValue(id, out var target) || target.State == WorldObject.BirthState.Reserved
                || target != expected
                || target.RemovalRequested || !target.Placeholder && target.AreaSequence != sequence) return;
            target.RemovalRequested = true;
            target.Invalidated.TrySetResult(false);
            if (frame.Count != 0 || prepared.Count != 0) DiscardRecords([target]);
            Written([], [target], frameEnded: false);
        }
    }

    // Called under the send gate after TakeFrame. A shared removal can meet a connection-local
    // create in this very write. Its removal joins the prepared records behind that create.
    internal bool PrepareAreaRemoval(AreaDelta.Record record, long? seen, ref List<WorldObject>? removals,
        out bool beforeLocalCreate)
    {
        beforeLocalCreate = false;
        if (seen > record.RemovalThrough) return false;
        lock (sync)
        {
            objects.TryGetValue(record.Entity, out var target);
            if (record.LocalRemoval is { } local && target is { Placeholder: false } && target.Sequence > local.Through)
            {
                // Only the wire copy precedes this viewer's removal. Leave a new
                // reconstruction of the same shared object admitted for its birth.
                beforeLocalCreate = target.Direct && target.State == WorldObject.BirthState.Admitted;
                return seen == record.DirectRemoval;
            }
            // The broadcast may have been taken when only the peers were due.
            // End the producer's admitted handle without removing an unseen object.
            if (target is { Direct: false, State: WorldObject.BirthState.Admitted }
                && target.AreaSequence == record.DirectRemoval && seen != record.DirectRemoval)
            {
                target.RemovalRequested = true;
                target.Invalidated.TrySetResult(false);
                (removals ??= []).Add(target);
                return false;
            }
            if (record.PublishedOnly && !seen.HasValue) return false;
            var pending = target is { Direct: true, State: WorldObject.BirthState.Admitted } ? target : null;
            if (record.DirectRemoval is { } original && seen != original && pending?.AreaSequence != original)
                return false;
            if (target is null) return true;
            // The wire can still hold A while the output has reserved or queued B. Retire
            // only A, before B's packet if both are due in this write.
            if (!target.Placeholder && (target.AreaSequence ?? target.Sequence) > record.RemovalThrough)
            {
                beforeLocalCreate = pending is not null;
                return seen.HasValue;
            }
            if (target.State == WorldObject.BirthState.Reserved || target.RemovalRequested) return false;
            target.RemovalRequested = true;
            target.Invalidated.TrySetResult(false);
            if (target.State == WorldObject.BirthState.Admitted)
            {
                var bytes = record.Bytes.ToArray();
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), 0);
                if (record.FinalUpdates is { } updates)
                    foreach (var update in updates)
                        prepared.Add(OutputRecord.AfterBirth(target, update.Order, update.Bytes, update.Log));
                prepared.Add(OutputRecord.Remove(target, WorldOrder.Last, bytes, record.Log));
                Volatile.Write(ref preparedCount, prepared.Count);
                return false;
            }
            (removals ??= []).Add(target);
            return true;
        }
    }

    public void Written(IReadOnlyList<WorldObject> births, IReadOnlyList<WorldObject> removals, bool frameEnded)
    {
        if (!frameEnded && births.Count == 0 && removals.Count == 0 && !closed && Volatile.Read(ref preparedCount) == 0)
            return;
        lock (sync)
        {
            if (closed) return;
            if (frameEnded) number++;
            foreach (var birth in births)
                if (birth.State == WorldObject.BirthState.Admitted)
                    birth.State = WorldObject.BirthState.Ready;
            foreach (var target in removals)
            {
                target.State = WorldObject.BirthState.Retired;
                if (objects.GetValueOrDefault(target.Id) == target) objects.Remove(target.Id);
            }
            // Accepted presentations survive logical retirement and precede the removal in N+1.
            for (int i = 0; i < prepared.Count; i++)
            {
                var record = prepared[i];
                if (Published(record.Object!)) frame.Add(PacketOf(record));
            }
            for (int i = prepared.Count - 1; i >= 0; i--)
            {
                var record = prepared[i];
                if (Published(record.Object!) || record.Object!.State == WorldObject.BirthState.Retired)
                    prepared.RemoveAt(i);
            }
            if (preparedCount != prepared.Count) Volatile.Write(ref preparedCount, prepared.Count);
            // Populate the next queue before any continuation can admit an action or a same-ID replacement.
            foreach (var birth in births) birth.Birth.TrySetResult(true);
            foreach (var target in removals)
            {
                target.Birth.TrySetResult(false);
                target.Removal.TrySetResult(true);
            }
        }
    }
}

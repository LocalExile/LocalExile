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
    public readonly WorldOutput Owner;
    public BirthState State;
    public bool RemovalRequested;
    /// <summary>Whether this object's create was admitted/written through this connection's own output rather than only
    /// marked ready via shared AreaDelta (which may drain before a newly-joining client receives its first frame).</summary>
    public bool Direct;
    // Lazy completion signals: 99%+ of spawned projectiles, monsters, and effects are never awaited via TCS,
    // so storing completion bits avoids allocating 3 TaskCompletionSource objects per spawned WorldObject.
    // Bits: 0=birthSet, 1=birthVal, 2=invSet, 3=invVal, 4=remSet, 5=remVal.
    int signalBits;
    TaskCompletionSource<bool>? birthTcs, invalidatedTcs, removalTcs;

    static TaskCompletionSource<bool> MaterializeTcs(ref TaskCompletionSource<bool>? slot, ref int bits, int setBit, int valBit)
    {
        var existing = Volatile.Read(ref slot);
        if (existing is not null) return existing;
        var fresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int snap = Volatile.Read(ref bits);
        if ((snap & setBit) != 0) fresh.TrySetResult((snap & valBit) != 0);
        var raced = Interlocked.CompareExchange(ref slot, fresh, null);
        if (raced is not null) return raced;
        snap = Volatile.Read(ref bits);
        if ((snap & setBit) != 0) fresh.TrySetResult((snap & valBit) != 0);
        return fresh;
    }

    static void CompleteSignal(ref TaskCompletionSource<bool>? slot, ref int bits, int setBit, int valBit, bool result)
    {
        int prev;
        do
        {
            prev = Volatile.Read(ref bits);
            if ((prev & setBit) != 0) return;
        }
        while (Interlocked.CompareExchange(ref bits, prev | setBit | (result ? valBit : 0), prev) != prev);
        Volatile.Read(ref slot)?.TrySetResult(result);
    }

    public TaskCompletionSource<bool> Invalidated => MaterializeTcs(ref invalidatedTcs, ref signalBits, 4, 8);
    public TaskCompletionSource<bool> Removal => MaterializeTcs(ref removalTcs, ref signalBits, 16, 32);
    public TaskCompletionSource<bool> Birth => MaterializeTcs(ref birthTcs, ref signalBits, 1, 2);

    internal bool BirthCompleted => (Volatile.Read(ref signalBits) & 1) != 0;
    internal void CompleteBirth(bool result) => CompleteSignal(ref birthTcs, ref signalBits, 1, 2, result);
    internal void CompleteInvalidated(bool result) => CompleteSignal(ref invalidatedTcs, ref signalBits, 4, 8, result);
    internal void CompleteRemoval(bool result) => CompleteSignal(ref removalTcs, ref signalBits, 16, 32, result);

    public WorldObject(WorldOutput owner, uint id, bool ready, bool placeholder = false)
    {
        Owner = owner; Id = id; State = ready ? BirthState.Ready : BirthState.Reserved; Placeholder = placeholder;
        if (ready) signalBits = 1 | 2;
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
    /// <summary>The life this record gives its object's life pool (S→C 0x1b1 with pool 0); null for any other record.
    /// 0 is the object's death on a client whose copy lived.</summary>
    public uint? LifeWritten => Kind is RecordKind.World or RecordKind.AfterBirth && bytes.Length >= 21
        && BinaryPrimitives.ReadUInt16BigEndian(bytes) == 0x1b1 && bytes[20] == 0
        ? BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)) : null;
    public OutputRecord AsSharedView() => new(Kind, bytes, Log, Object, Order, sharedView: true);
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
}

public sealed class OutputBatch(params OutputRecord[] records)
{
    public IReadOnlyList<OutputRecord> Records { get; } = Array.AsReadOnly(records.ToArray());
    public static readonly OutputBatch Empty = new();
}

/// <summary>Synchronous admission scope. Tracks even dynamic birth reservations if its factory fails or is suppressed.</summary>
public sealed class WorldAdmission
{
    readonly WorldOutput owner;
    readonly List<WorldObject> births;
    bool finished;
    public WorldAdmission(WorldOutput owner, IReadOnlyList<WorldObject> creates)
    {
        this.owner = owner; births = [.. creates];
    }
    public WorldObject NewObject(uint id)
    {
        if (finished) throw new InvalidOperationException("World admission has ended.");
        var result = owner.NewObject(id); births.Add(result); return result;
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
            births.AddRange(child.births);
            child.Finish(true); accepted = true;
            return batch;
        }
        finally { if (!accepted) child.Finish(false); }
    }
    public IReadOnlyList<WorldObject> Births => births;
    public void Finish(bool accepted)
    {
        finished = true;
        if (!accepted) foreach (var birth in births) owner.CancelReservation(birth);
    }
}

/// <summary>Connection-owned output and birth lifetimes. Queued state contains bytes/metadata, never module delegates.</summary>
public sealed class WorldOutput
{
    public sealed record Packet(byte[] Bytes, string? Log, WorldOrder Order, WorldObject? Creates = null, WorldObject? Removes = null, bool IsWorld = true, bool SharedView = false);
    public sealed record Frame(IReadOnlyList<Packet> Packets, IReadOnlyList<WorldObject> Births, IReadOnlyList<WorldObject> Removals);
    readonly Lock sync = new();
    readonly Dictionary<uint, WorldObject> objects = [];
    readonly TaskCompletionSource<bool> closedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<Packet> frame = [];
    readonly List<OutputRecord> prepared = [];
    volatile bool closed, started;
    long number;
    public bool Started => started;
    public bool Closed => closed;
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
            objects.Add(id, placeholder); return placeholder;
        }
    }

    public bool IsReady(WorldObject target)
    {
        lock (sync) return Published(target) && !target.RemovalRequested;
    }
    bool Published(WorldObject target) => !closed && ReferenceEquals(target.Owner, this)
        && target.State == WorldObject.BirthState.Ready;

    public async Task<bool> AwaitBirths(IReadOnlyList<WorldObject> targets)
    {
        if (targets.Count == 0) return !closed;
        List<Task<bool>>? pending = null;
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (!t.BirthCompleted)
            {
                var task = t.Birth.Task;
                if (!task.IsCompleted)
                {
                    pending ??= [];
                    if (!pending.Contains(task)) pending.Add(task);
                }
            }
        }
        bool Invalid()
        {
            lock (sync)
            {
                if (closed) return true;
                for (int i = 0; i < targets.Count; i++)
                    if (targets[i].State == WorldObject.BirthState.Retired || targets[i].RemovalRequested) return true;
                return false;
            }
        }
        if (Invalid()) return false;
        if (pending is null)
        {
            for (int i = 0; i < targets.Count; i++) if (!IsReady(targets[i])) return false;
            return true;
        }
        // A later prerequisite's retirement must cancel this wait even if the first birth never completes.
        Task invalidated = Task.WhenAny(targets.Select(t => (Task)t.Invalidated.Task).Append(closedSignal.Task));
        while (pending.Count > 0)
        {
            await Task.WhenAny(pending.Cast<Task>().Append(invalidated));
            if (Invalid()) return false;
            foreach (var ready in pending.Where(t => t.IsCompleted).ToArray())
            {
                if (!await ready) return false;
                pending.Remove(ready);
            }
        }
        for (int i = 0; i < targets.Count; i++) if (!IsReady(targets[i])) return false;
        return true;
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
            target.CompleteInvalidated(false);
            target.CompleteBirth(false);
            target.CompleteRemoval(false);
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
                target.State = WorldObject.BirthState.Retired;
                target.CompleteBirth(false);
                target.CompleteInvalidated(false);
                target.CompleteRemoval(false);
            }
            closedSignal.TrySetResult(false);
            objects.Clear(); frame.Clear(); prepared.Clear();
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
        if (!TryShared(batch, admission)) throw new ObjectDisposedException(nameof(WorldOutput));
    }

    internal bool TryShared(OutputBatch batch, WorldAdmission admission)
    {
        List<WorldObject>? born = null;
        List<WorldObject>? removed = null;
        lock (sync)
        {
            if (closed) return false;
            var births = admission.Births;
            for (int i = 0; i < births.Count; i++)
            {
                var birth = births[i];
                birth.State = WorldObject.BirthState.Ready;
                (born ??= []).Add(birth);
            }
            var recs = batch.Records;
            for (int i = 0; i < recs.Count; i++)
            {
                var record = recs[i];
                if (record.Kind == OutputRecord.RecordKind.Remove && record.Object is { } target && ReferenceEquals(target.Owner, this))
                {
                    target.State = WorldObject.BirthState.Retired;
                    if (objects.GetValueOrDefault(target.Id) == target) objects.Remove(target.Id);
                    (removed ??= []).Add(target);
                }
            }
        }
        if (born is not null)
            for (int i = 0; i < born.Count; i++) born[i].CompleteBirth(true);
        if (removed is not null)
            for (int i = 0; i < removed.Count; i++)
            {
                removed[i].CompleteInvalidated(false);
                removed[i].CompleteRemoval(true);
            }
        return true;
    }

    public IReadOnlyList<Packet> Admit(OutputBatch batch, WorldAdmission admission, bool framed) =>
        TryAdmit(batch, admission, framed) ?? throw new ObjectDisposedException(nameof(WorldOutput));

    // Called under SendGate. Refuse a retired connection atomically with admission under the state lock.
    internal IReadOnlyList<Packet>? TryAdmit(OutputBatch batch, WorldAdmission admission, bool framed)
    {
        lock (sync)
        {
            if (closed) return null;
            var births = admission.Births;
            HashSet<WorldObject>? declared = births.Count == 0 ? null : new(births.Count);
            for (int i = 0; i < births.Count; i++)
            {
                var birth = births[i];
                CheckOwner(birth);
                if (!declared!.Add(birth)) throw new ArgumentException("Duplicate birth declaration.");
                if (birth.State != WorldObject.BirthState.Reserved)
                    throw new ArgumentException("Every reserved birth needs exactly one create in its admitted batch.");
            }
            // Validate in wire order. Allocate a filtered batch only if removals repeat.
            HashSet<WorldObject>? removing = null;
            HashSet<WorldObject>? precedingCreates = null;
            List<OutputRecord>? filtered = null;
            var records = batch.Records;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record.Kind == OutputRecord.RecordKind.Remove && record.Object is { } leaving
                    && (leaving.State == WorldObject.BirthState.Retired || leaving.RemovalRequested || removing?.Contains(leaving) == true))
                {
                    if (filtered is null)
                    {
                        filtered = new(records.Count - 1);
                        for (int j = 0; j < i; j++) filtered.Add(records[j]);
                    }
                    continue;
                }
                filtered?.Add(record);
                if (record.Object is not { } target) continue;
                CheckOwner(target);
                if (target.State == WorldObject.BirthState.Retired || target.RemovalRequested || removing?.Contains(target) == true)
                    throw new ArgumentException("Retired or removing World incarnation.");
                if (record.Kind == OutputRecord.RecordKind.Create)
                {
                    if (declared?.Contains(target) != true) throw new ArgumentException("Undeclared World birth.");
                    if (framed && record.Order != WorldOrder.Last)
                        throw new ArgumentException("An active lockstep create must carry ffffffff/0000; output never rekeys bytes.");
                    if (!(precedingCreates ??= new()).Add(target))
                        throw new ArgumentException("Every reserved birth needs exactly one create in its admitted batch.");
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
            if ((precedingCreates?.Count ?? 0) != births.Count)
                throw new ArgumentException("Every reserved birth needs exactly one create in its admitted batch.");
            if (filtered is not null) records = filtered;
            foreach (var birth in births) { birth.State = WorldObject.BirthState.Admitted; birth.Direct = true; birth.CreationFrame = framed ? number : null; }
            if (removing is not null) foreach (var target in removing) { target.RemovalRequested = true; target.Invalidated.TrySetResult(false); }
            List<Packet> immediate = [];
            foreach (var record in records)
            {
                if (framed && (record.Kind is OutputRecord.RecordKind.AfterBirth or OutputRecord.RecordKind.Remove)
                    && !Published(record.Object!))
                { prepared.Add(record); continue; }
                var packet = PacketOf(record);
                if (framed && record.Kind != OutputRecord.RecordKind.Immediate) frame.Add(packet);
                else immediate.Add(packet);
            }
            return immediate;
        }
    }
    static Packet PacketOf(OutputRecord record) => new(record.CopyBytes(), record.Log, record.Order,
        record.Kind == OutputRecord.RecordKind.Create ? record.Object : null,
        record.Kind == OutputRecord.RecordKind.Remove ? record.Object : null,
        record.Kind != OutputRecord.RecordKind.Immediate, record.SharedView);

    internal void CollectPendingCreateIds(ref List<uint>? into)
    {
        lock (sync)
        {
            for (int i = 0; i < frame.Count; i++)
                if (frame[i].Creates is { } obj)
                    (into ??= []).Add(obj.Id);
        }
    }

    static readonly Frame EmptyFrame = new(Array.Empty<Packet>(), Array.Empty<WorldObject>(), Array.Empty<WorldObject>());

    public Frame TakeFrame()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (frame.Count == 0) return EmptyFrame;
            int n = frame.Count;
            var packets = new Packet[n];
            frame.CopyTo(packets);
            frame.Clear();
            bool sorted = true;
            for (int i = 1; i < n; i++)
                if (packets[i - 1].Order.CompareTo(packets[i].Order) > 0) { sorted = false; break; }
            if (!sorted)
            {
                if (n <= 64)
                {
                    for (int i = 1; i < n; i++)
                    {
                        var key = packets[i];
                        int j = i - 1;
                        while (j >= 0 && packets[j].Order.CompareTo(key.Order) > 0) { packets[j + 1] = packets[j]; j--; }
                        packets[j + 1] = key;
                    }
                }
                else packets = packets.OrderBy(p => p.Order).ToArray();
            }
            int birthCount = 0, removeCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (packets[i].Creates is not null) birthCount++;
                if (packets[i].Removes is not null) removeCount++;
            }
            WorldObject[] births = birthCount == 0 ? Array.Empty<WorldObject>() : new WorldObject[birthCount];
            WorldObject[] removes = removeCount == 0 ? Array.Empty<WorldObject>() : new WorldObject[removeCount];
            int bi = 0, ri = 0;
            for (int i = 0; i < n; i++)
            {
                if (packets[i].Creates is { } b) births[bi++] = b;
                if (packets[i].Removes is { } r) removes[ri++] = r;
            }
            return new(packets, births, removes);
        }
    }
    public void Written(IReadOnlyList<WorldObject> births, IReadOnlyList<WorldObject> removals, bool frameEnded)
    {
        lock (sync)
        {
            if (closed) return;
            if (frameEnded) number++;
            for (int i = 0; i < births.Count; i++)
            {
                var birth = births[i];
                if (birth.State == WorldObject.BirthState.Admitted)
                    birth.State = WorldObject.BirthState.Ready;
            }
            for (int i = 0; i < removals.Count; i++)
            {
                var target = removals[i];
                target.State = WorldObject.BirthState.Retired;
                if (objects.GetValueOrDefault(target.Id) == target) objects.Remove(target.Id);
            }
            // Accepted presentations survive logical retirement and precede the removal in N+1.
            if (prepared.Count > 0)
            {
                for (int i = 0; i < prepared.Count; i++)
                {
                    var record = prepared[i];
                    if (Published(record.Object!)) frame.Add(PacketOf(record));
                }
                prepared.RemoveAll(r => Published(r.Object!) || r.Object!.State == WorldObject.BirthState.Retired);
            }
            // Populate the next queue before any continuation can admit an action or a same-ID replacement.
            for (int i = 0; i < births.Count; i++) births[i].CompleteBirth(true);
            for (int i = 0; i < removals.Count; i++) removals[i].CompleteRemoval(true);
        }
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

public partial class Program
{
    // Birth waits precede gameplay/send gates. Projection runs once at the existing gate; only neutral records wait
    // for a frame. The existing module lifetime check is retained, without introducing a new reload contract.
    public static Task<bool> SendRecords(Player player, IReadOnlyList<WorldObject> requires,
        Func<WorldAdmission, OutputBatch?> atGate, Func<bool>? still = null, IReadOnlyList<WorldObject>? creates = null,
        IWorldAdmissionRules? rules = null, bool quest = false)
    {
        var output = player.Connection.WorldOutput;
        WorldObject[] dependencies = [.. requires], reservations = creates is null ? [] : [.. creates];
        for (int i = 0; i < dependencies.Length; i++) output.CheckOwner(dependencies[i]);
        for (int i = 0; i < reservations.Length; i++) output.CheckOwner(reservations[i]);
        if (!quest && player.Area.Owned && output.Started)
            return ShareInFrame(player, dependencies, reservations, atGate, still, rules) ? Admitted : NotAdmitted;
        return SendRecordsAsync(player, dependencies, reservations, atGate, still, rules, quest);
    }

    static async Task<bool> SendRecordsAsync(Player player, WorldObject[] dependencies, WorldObject[] reservations,
        Func<WorldAdmission, OutputBatch?> atGate, Func<bool>? still, IWorldAdmissionRules? rules, bool quest)
    {
        var output = player.Connection.WorldOutput;
        var admission = new WorldAdmission(output, reservations);
        bool admitted = false;
        var view = ViewOf.Value;
        try
        {
            for (int i = 0; i < dependencies.Length; i++)
                for (int j = 0; j < reservations.Length; j++)
                    if (ReferenceEquals(dependencies[i], reservations[j]))
                        throw new ArgumentException("An output batch cannot wait on its own unadmitted birth.");
            var wire = player.Connection.Session;
            var births = output.AwaitBirths(dependencies);
            if (!births.IsCompleted && CurrentWireBatch.Value is { } pendingBatch
                && pendingBatch.IsActiveFor(wire.Ciphers, wire.Stream))
                await pendingBatch.PauseAsync().ConfigureAwait(false);
            if (!await births.ConfigureAwait(false)) return false;
            var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
            // A framed lockstep batch enters WorldOutput's frame queue; its birth cannot become ready until the
            // frame end takes the send gate, so release the wire batch before admitting framed records.
            if (output.Started && player.Connection.LockstepClient
                && CurrentWireBatch.Value is { } framedBatch && framedBatch.IsActiveFor(wire.Ciphers, wire.Stream))
                await framedBatch.PauseAsync().ConfigureAwait(false);
            if (quest) await player.Character.QuestGate.WaitAsync();
            try
            {
                var activeBatch = CurrentWireBatch.Value;
                bool useBatch = activeBatch is not null && activeBatch.IsActiveFor(wire.Ciphers, wire.Stream);
                bool holdsGate = false;
                if (!useBatch)
                {
                    await gate.WaitAsync().ConfigureAwait(false);
                    holdsGate = true;
                }
                try
                {
                    if (player.Closed || player.LeavingArea || output.Closed) return false;
                    for (int i = 0; i < dependencies.Length; i++)
                        if (!output.IsReady(dependencies[i])) return false;
                    if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
                    if (ProjectileOutputGuard.Value is { } guard && !guard()) return false;
                    if (still is not null && !still()) return false;
                    // A server-driven observer can unsubscribe in its first callback. The builder
                    // commits one baseline for the whole batch, so finish it with that observer.
                    var observer = player.HasClient ? null : Outgoing;
                    if (atGate(admission) is not { } batch) return false;
                    if (output.TryAdmit(batch, admission, output.Started && player.Connection.LockstepClient) is not { } immediate)
                        return false;
                    admitted = true;
                    admission.Finish(true);
                    if (!quest && view is null)
                        RecordDirectAreaObjects(player, batch);
                    // No module callback is retained in the frame queue or invoked while flushing it.
                    atGate = null!; still = null; rules = null;
                    foreach (var packet in immediate)
                        await WritePacketCore(wire.Remote, wire.Stream, wire.Ciphers, packet.Bytes, packet.Log, packet,
                            ownedBytes: false, observer).ConfigureAwait(false);
                    List<WorldObject>? created = null, removed = null;
                    for (int i = 0; i < immediate.Count; i++)
                    {
                        var packet = immediate[i];
                        if (packet.Creates is { } create) (created ??= []).Add(create);
                        if (packet.Removes is { } remove) (removed ??= []).Add(remove);
                    }
                    output.Written(created is null ? Array.Empty<WorldObject>() : [.. created],
                        removed is null ? Array.Empty<WorldObject>() : [.. removed], frameEnded: false);
                    return true;
                }
                catch { if (admitted) FailWorldOutput(player); throw; }
                finally { if (holdsGate) gate.Release(); }
            }
            finally { if (quest) player.Character.QuestGate.Release(); }
        }
        finally { if (!admitted) admission.Finish(false); }
    }

    static void RecordDirectAreaObjects(Player player, OutputBatch batch)
    {
        for (int i = 0; i < batch.Records.Count; i++) RecordDirectAreaObject(player, batch.Records[i]);
    }

    static void RecordDirectAreaObject(Player player, OutputRecord record)
    {
        if (record.Kind == OutputRecord.RecordKind.Immediate || record.Object is not { } target) return;
        var delta = player.Area.Delta;
        if (delta.ViewerOf(target.Id, player) is not null) return;
        var kind = record.Kind switch
        {
            OutputRecord.RecordKind.Create => AreaDelta.Kind.Create,
            OutputRecord.RecordKind.Remove => AreaDelta.Kind.Remove,
            _ => AreaDelta.Kind.World,
        };
        player.Area.Objects.RecordDirect(target.Id, record.Bytes, kind, player, record.Log);
    }

    static void RecordDirectAreaObject(Player player, uint entity, byte[] bytes, string? log)
    {
        // Shared monsters and players never have private viewers; skip the delta and object-record locks for hits.
        if ((entity & 0xF8000000) == 0x08000000 || (entity & 0xF0000000) == 0x20000000) return;
        var delta = player.Area.Delta;
        if (delta.ViewerOf(entity, player) is not null) return;
        player.Area.Objects.RecordDirect(entity, bytes, AreaDelta.Kind.World, player, log);
    }

    /// <summary>Single-record world send for a published object with no creates, still guard or atGate callback:
    /// the same ordered gate, readiness, projection, direct-area recording and write as SendRecordsAsync, without the
    /// batch/admission/list machinery every hit otherwise allocated.</summary>
    public static Task<bool> SendSingleWorldRecord(Player player, WorldObject target, byte[] bytes, string? log) =>
        SendSingleWorldRecord(player, target, bytes, log, owned: false);

    public static Task<bool> SendSingleWorldRecord(Player player, WorldObject target, byte[] bytes, string? log, bool owned)
    {
        var output = player.Connection.WorldOutput;
        if (!ReferenceEquals(target.Owner, output)) throw new ArgumentException("A World incarnation belongs to another connection.");
        if (GameLogicOrNull is IWorldAdmissionRules rules && !rules.WorldAdmissionActive) return NotAdmitted;
        if (!output.IsReady(target) || (!target.Placeholder && !output.IsPresented(target)))
            return SendSingleWorldRecordAfterBirthAsync(player, target, bytes, log, owned);
        var wire = player.Connection.Session;
        var wireBatch = CurrentWireBatch.Value;
        if (wireBatch is not null && wireBatch.IsActiveFor(wire.Ciphers, wire.Stream)
            && !(CurrentSendBatch.Value is { } sendBatch && ReferenceEquals(sendBatch.Ciphers, wire.Ciphers)))
            return SendSingleWorldRecordBatched(wireBatch, player, target, bytes, log, owned, output, wire);
        var gate = SendGates.GetValue(wire.Ciphers, static _ => new(1, 1));
        if (!gate.Wait(0)) return SendSingleWorldRecordAsync(player, target, bytes, log, owned, wire, gate);
        bool transferGate = false;
        try
        {
            if (player.Closed || player.LeavingArea) return NotAdmitted;
            if (ProjectileOutputGuard.Value is { } guard && !guard()) return NotAdmitted;
            var order = new WorldOrder(
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
            OutputRecord? record = null;
            if (owned) OutputRecord.ValidateWorld(target, order, bytes);
            else record = OutputRecord.World(target, order, bytes, log);
            if (!output.TryAdmitSingle(target)) return NotAdmitted;
            if (ViewOf.Value is null)
            {
                if (record is not null) RecordDirectAreaObject(player, record);
                else RecordDirectAreaObject(player, target.Id, bytes, log);
            }
            Task write = owned
                ? WritePacketOwned(wire.Remote, wire.Stream, wire.Ciphers, record?.Bytes ?? bytes, log)
                : WritePacket(wire.Remote, wire.Stream, wire.Ciphers, record?.Bytes ?? bytes, log);
            if (!write.IsCompletedSuccessfully)
            {
                transferGate = true;
                return FinishSingleWorldRecordAsync(write, output, gate);
            }
            output.Written(Array.Empty<WorldObject>(), Array.Empty<WorldObject>(), frameEnded: false);
            return Admitted;
        }
        finally { if (!transferGate) gate.Release(); }
    }

    static async Task<bool> SendSingleWorldRecordAfterBirthAsync(Player player, WorldObject target, byte[] bytes,
        string? log, bool owned)
    {
        var output = player.Connection.WorldOutput;
        var wire = player.Connection.Session;
        var births = output.AwaitBirths([target]);
        if (!births.IsCompleted && CurrentWireBatch.Value is { } batch && batch.IsActiveFor(wire.Ciphers, wire.Stream))
            await batch.PauseAsync().ConfigureAwait(false);
        if (!await births.ConfigureAwait(false)) return false;
        return await SendSingleWorldRecord(player, target, bytes, log, owned).ConfigureAwait(false);
    }

    // The unframed sweep/run already holds its send gate in the wire batch; queue the record into the batch's single write
    // after the same readiness, projection, direct-area record and write side effects as the ordinary path.
    static Task<bool> SendSingleWorldRecordBatched(WireBatch batch, Player player, WorldObject target, byte[] bytes,
        string? log, bool owned, WorldOutput output, Session wire)
    {
        if (player.Closed || player.LeavingArea) return NotAdmitted;
        if (ProjectileOutputGuard.Value is { } guard && !guard()) return NotAdmitted;
        if (CurrentSendBatch.Value is { } sendBatch && ReferenceEquals(sendBatch.Ciphers, wire.Ciphers))
            return SendSingleWorldRecord(player, target, bytes, log, owned);
        var order = new WorldOrder(
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
        OutputRecord? record = null;
        if (owned) OutputRecord.ValidateWorld(target, order, bytes);
        else record = OutputRecord.World(target, order, bytes, log);
        if (!output.TryAdmitSingle(target)) return NotAdmitted;
        if (ViewOf.Value is null)
        {
            if (record is not null) RecordDirectAreaObject(player, record);
            else RecordDirectAreaObject(player, target.Id, bytes, log);
        }
        var payload = record?.Bytes ?? bytes;
        if (batch.TryQueue(wire.Remote, payload, log))
        {
            RecordBatchedSend(wire.Ciphers, payload);
            output.Written(Array.Empty<WorldObject>(), Array.Empty<WorldObject>(), frameEnded: false);
            return Admitted;
        }
        return FallbackBatchedSingleWorldRecordAsync(wire, payload, log, owned, output);
    }

    static async Task<bool> FallbackBatchedSingleWorldRecordAsync(Session wire, byte[] bytes, string? log, bool owned,
        WorldOutput output)
    {
        var gate = SendGates.GetValue(wire.Ciphers, static _ => new(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Task write = WritePacketDirect(wire.Remote, wire.Stream, wire.Ciphers, bytes, log, record: null, ownedBytes: owned);
            await write.ConfigureAwait(false);
            RecordBatchedSend(wire.Ciphers, bytes);
            output.Written(Array.Empty<WorldObject>(), Array.Empty<WorldObject>(), frameEnded: false);
            return true;
        }
        finally { gate.Release(); }
    }

    static async Task<bool> SendSingleWorldRecordAsync(Player player, WorldObject target, byte[] bytes, string? log,
        bool owned, Session wire, SemaphoreSlim gate)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (player.Closed || player.LeavingArea) return false;
            if (ProjectileOutputGuard.Value is { } guard && !guard()) return false;
            var order = new WorldOrder(
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
            OutputRecord? record = null;
            if (owned) OutputRecord.ValidateWorld(target, order, bytes);
            else record = OutputRecord.World(target, order, bytes, log);
            var output = player.Connection.WorldOutput;
            if (!output.TryAdmitSingle(target)) return false;
            if (ViewOf.Value is null)
            {
                if (record is not null) RecordDirectAreaObject(player, record);
                else RecordDirectAreaObject(player, target.Id, bytes, log);
            }
            await WritePacket(wire.Remote, wire.Stream, wire.Ciphers, record?.Bytes ?? bytes, log).ConfigureAwait(false);
            output.Written(Array.Empty<WorldObject>(), Array.Empty<WorldObject>(), frameEnded: false);
            return true;
        }
        finally { gate.Release(); }
    }

    static async Task<bool> FinishSingleWorldRecordAsync(Task write, WorldOutput output, SemaphoreSlim gate, bool releaseGate = true)
    {
        try
        {
            await write.ConfigureAwait(false);
            output.Written(Array.Empty<WorldObject>(), Array.Empty<WorldObject>(), frameEnded: false);
            return true;
        }
        finally { if (releaseGate) gate.Release(); }
    }

    static readonly Task<bool> Admitted = Task.FromResult(true), NotAdmitted = Task.FromResult(false);

    /// <summary>In the area's frame, before a connection's first frame ends: the game puts in the area's frame what that
    /// client is missing of the area (AreaDelta.Record.Only) and its player for the others (Except). A framework
    /// hand-over; the game sets it.</summary>
    public static Action<Player>? Joining;

    // In the area's frame a connection's world records are the area's: they go to its frame (AreaDelta), which every
    // connection in the area is written at the frame's end, in the client's frame order. Nothing waits and no socket is
    // shared. A message in the batch that is not about one object (S→C 0x20) goes first in that frame.
    /// <summary>A player's own view of the area is being made (their quest objects, NPCs and blockers): what is created now is
    /// written to them alone, and so is every later record about it (AreaDelta's private entities).</summary>
    public static readonly AsyncLocal<Player?> ViewOf = new();

    static bool ShareInFrame(Player player, WorldObject[] dependencies, WorldObject[] reservations,
        Func<WorldAdmission, OutputBatch?> atGate, Func<bool>? still, IWorldAdmissionRules? rules)
    {
        var output = player.Connection.WorldOutput;
        var admission = new WorldAdmission(output, reservations);
        bool admitted = false;
        try
        {
            if (player.Closed || player.LeavingArea || output.Closed) return false;
            foreach (var target in dependencies)
                if (target.State == WorldObject.BirthState.Retired || target.RemovalRequested) return false;
            if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
            if (ProjectileOutputGuard.Value is { } guard && !guard()) return false;
            if (still is not null && !still()) return false;
            if (atGate(admission) is not { } batch) return false;
            if (!output.TryShared(batch, admission, out var records)) return false;
            var delta = player.Area.Delta;
            // A message that is not about an object (a death screen, a window) is the sender's own; what a player's view
            // makes (ViewOf) is that player's alone.
            var view = ViewOf.Value;
            foreach (var record in records)
                delta.Add(new(record.Object?.Id ?? 0, record.Bytes, record.Log,
                    record.Kind == OutputRecord.RecordKind.Immediate ? WorldOrder.First : record.Order, record.Kind switch
                    {
                        OutputRecord.RecordKind.Immediate => AreaDelta.Kind.Message,
                        OutputRecord.RecordKind.Create => AreaDelta.Kind.Create,
                        OutputRecord.RecordKind.Remove => AreaDelta.Kind.Remove,
                        _ => AreaDelta.Kind.World,
                    }, Only: record.Kind == OutputRecord.RecordKind.Immediate ? player
                        : view ?? (record.Object is { } target ? delta.ViewerOf(target.Id, player) : null)));
            admitted = true;
            admission.Finish(true);
            return true;
        }
        catch { if (admitted) FailWorldOutput(player); throw; }
        finally { if (!admitted) admission.Finish(false); }
    }

    public static Task<bool> SendRecords(Player player, OutputBatch batch, Func<bool>? still = null) =>
        SendRecords(player, batch.Records.Where(r => r.Kind == OutputRecord.RecordKind.World).Select(r => r.Object!).Distinct().ToArray(),
            _ => batch, still, batch.Records.Where(r => r.Kind == OutputRecord.RecordKind.Create).Select(r => r.Object!).ToArray());

    /// <summary>One of the area's records (GameArea.Output) for this connection's player: a record about an object goes, on a
    /// lockstep client, into the frame once the client has the object (as SendWorld); anything else goes out at once.</summary>
    public static async Task SendAreaRecord(Player player, AreaOutput.Record record)
    {
        var wire = player.Connection.Session;
        if (record.Object is uint id && player.Connection.LockstepClient && record.Bytes.Length >= 12)
        {
            var order = new WorldOrder(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(record.Bytes.AsSpan(6)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(record.Bytes.AsSpan(10)));
            await SendWorld(player, player.Connection.WorldOutput.PublishedObject(id), order, () => record.Bytes, record.Log);
        }
        else await Send(wire.Remote, wire.Stream, wire.Ciphers, record.Bytes, record.Log);
    }

    public static Task<bool> SendWorld(Player player, WorldObject target, WorldOrder order,
        Func<byte[]?> atGate, string? log = null, Func<bool>? still = null) =>
        SendRecords(player, [target], _ => atGate() is { } bytes ? new(OutputRecord.World(target, order, bytes, log)) : null, still);

    // Differs from GGG: it never sends 0x2b8 (14 236 frames) and relies on the client's default, which is not traced; ours
    // says the length it paces by. Every connection runs these frames: the client alone picks its Network Mode, and a
    // predictive one ignores 0x2b7 (07 §6). The area's driver (AreaFrames) ends them for every connection in the area at
    // once. What the game does at a frame end is asked of the rules loaded then, so after a game module reload the new
    // rules take over at the next frame. It runs in the frame, without the caller's async-local values (the game module's).
    public static void StartWorldFrames(Player player)
    {
        var (remote, stream, ciphers) = player.Connection.Session;
        if (ExecutionContext.IsFlowSuppressed())
        {
            _ = AreaFrames.Start(() => player.Frames.Join(remote, stream, ciphers, player));
            return;
        }
        using (ExecutionContext.SuppressFlow())
            _ = AreaFrames.Start(() => player.Frames.Join(remote, stream, ciphers, player));
    }

    public static async Task<double> BeginWorldFrames(Player player, double frameSeconds)
    {
        var gate = SendGates.GetValue(player.Connection.Session.Ciphers, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(player.Closed || player.Connection.WorldOutput.Closed, player.Connection.WorldOutput);
            // Frames start on the instance clock's own grid (whole frame lengths), so every connection of an instance
            // ends its frames at the same instants, as the clients of one stepped world do: what one of them is sent
            // in a frame can then reach the others exactly one frame later (Player.FrameFrom).
            double first = Math.Ceiling(player.Clock.Elapsed.TotalSeconds / frameSeconds) * frameSeconds;
            player.Connection.WorldOutput.Begin(player.Connection.ServerFrame);
            if (player.Connection.LockstepClient) player.Connection.LockstepFrame = (first, first + frameSeconds);
            return first;
        }
        finally { gate.Release(); }
    }

    /// <summary>Ends the connection's frame: its own records, the area's delta (AreaDelta: the records about what is awake on
    /// its client, in their world order with its own), then S→C 0x2b7, in one write.</summary>
    public static Task<bool> EndWorldFrame(Player player, (double Start, double End) next, IReadOnlyList<AreaDelta.Record>? delta = null) =>
        EndWorldFrame(player, next, delta, monsterCreates: null);

    internal static async Task<bool> EndWorldFrame(Player player, (double Start, double End) next,
        IReadOnlyList<AreaDelta.Record>? delta, IReadOnlySet<uint>? monsterCreates)
    {
        var wire = player.Connection.Session;
        var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
        await gate.WaitAsync();
        bool committed = false;
        try
        {
            WorldOutput.Frame frame;
            if (OutputEnded(player) || player.Paused) return false;
            frame = player.Connection.WorldOutput.TakeFrame();
            player.Connection.ServerFrame++;
            player.Connection.Performance.Frame(player.Connection.ServerFrame);
            if (player.Connection.LockstepClient) player.Connection.LockstepFrame = next;
            committed = true;
            long writing = Stopwatch.GetTimestamp();
            int bytes = 0;
            // The frame's records and its end in one write. Prepend S→C 0x0023 for any unseen non-monster object types
            // introduced mid-instance (matching retail's preload-before-create and accumulating them for re-entry v1).
            var records = FrameRecords(player, frame, delta);
            var packets = new List<(byte[], string?, WorldOutput.Packet?)>(records.Count + 2);
            AppendUnseenObjectPreloads(player, records, packets, ref bytes, monsterCreates);
            foreach (var packet in records)
            {
                bytes += packet.Bytes.Length;
                packets.Add((packet.Bytes, packet.Log, packet));
            }
            byte[]? probe = TakePendingLockstepProbe(player);
            if (probe is not null)
            {
                bytes += probe.Length;
                packets.Add((probe, null, null));
            }
            packets.Add((InstanceProtocol.FrameEnd(), null, null));
            // Frame-synced Pong (0x001c) rides immediately after 0x02b7 in the same write with real serverDelay (0..FrameMs)
            // and coalesced ackIndex (N - 1), computed atomically with HNC under WireGates to guarantee strict FIFO order.
            long slowTickReadAt = 0;
            DeferredPong? trailingPong = null;
            // Measure the reported server delay after the frame's records are built, as late as the pong's own write
            // path allows: the client subtracts serverDelay from its tick RTT, so an earlier stamp under-reports it.
            long pongAt = Stopwatch.GetTimestamp();
            if (player.Connection.Inbox is { } inbox && wire.Hnc is { } hnc
                && inbox.TryTakeFramePongCount(pongAt, FrameMs, out ushort serverDelayMs, out int tickCount, out long tickReadAt))
            {
                trailingPong = new DeferredPong(hnc, inbox, serverDelayMs, tickCount);
                bytes += PongPacketLength;
                slowTickReadAt = tickReadAt;
            }
            // Arm probe matching when the frame takes the probe into its WritePackets call, before the socket write
            // completes (a later answer from the client is still after this timestamp).
            if (probe is not null) Volatile.Write(ref player.Connection.LockstepProbeSentAt, Stopwatch.GetTimestamp());
            await WritePackets(wire.Remote, wire.Stream, wire.Ciphers, packets, trailingPong);
            if (slowTickReadAt != 0)
            {
                var waited = Stopwatch.GetElapsedTime(slowTickReadAt);
                player.Connection.Performance.RecordMilliseconds(LatencyPhase.PongWait, waited.TotalMilliseconds);
                if (waited > ClientInbox.SlowAfter)
                    Console.WriteLine($"[gateway] {wire.Remote} slow frame tick: 0x001c sent {waited.TotalMilliseconds:0} ms after 0x001b was read");
            }
            player.Connection.WorldOutput.Written(frame.Births, frame.Removals, frameEnded: true);
            player.Frames.Wrote(records.Count, bytes, Stopwatch.GetElapsedTime(writing).TotalMilliseconds);
            return true;
        }
        catch { if (committed) FailWorldOutput(player); throw; }
        finally { gate.Release(); }
    }

    /// <summary>Whether no record is written to this player's connection any more: nothing is sent through it, too.</summary>
    public static bool OutputEnded(Player player) => player.Closed || player.Connection.WorldOutput.Closed;

    // The connection's own records and the area's frame (the same records for every connection: what is for this one), in
    // the client's frame order.
    static IReadOnlyList<WorldOutput.Packet> FrameRecords(Player player, WorldOutput.Frame frame, IReadOnlyList<AreaDelta.Record>? delta)
    {
        var own = FilterOwnTalks(player, frame.Packets);
        if (delta is not { Count: > 0 }) return own;
        var shared = new List<WorldOutput.Packet>(delta.Count);
        for (int i = 0; i < delta.Count; i++)
        {
            var record = delta[i];
            if (player.Connection.TakeAreaRecord(record) && player.Connection.TakeHitRecord(record, shared))
                shared.Add(new(record.Bytes, record.Log, record.Order, IsWorld: record.Kind != AreaDelta.Kind.Message, SharedView: true));
        }
        if (shared.Count == 0) return own;
        StableSortByOrder(shared);
        if (own.Count == 0) return shared;
        var merged = new List<WorldOutput.Packet>(own.Count + shared.Count);
        int fi = 0, si = 0;
        while (fi < own.Count && si < shared.Count)
        {
            if (own[fi].Order.CompareTo(shared[si].Order) <= 0)
                merged.Add(own[fi++]);
            else
                merged.Add(shared[si++]);
        }
        while (fi < own.Count) merged.Add(own[fi++]);
        while (si < shared.Count) merged.Add(shared[si++]);
        return merged;
    }

    static IReadOnlyList<WorldOutput.Packet> FilterOwnTalks(Player player, IReadOnlyList<WorldOutput.Packet> packets)
    {
        List<WorldOutput.Packet>? filtered = null;
        for (int i = 0; i < packets.Count; i++)
        {
            var packet = packets[i];
            if (!packet.SharedView && PlayerWorldMessage(packet.Bytes) is true && !player.Connection.TakeTalk(packet.Bytes))
            {
                filtered ??= [.. packets.Take(i)];
                continue;
            }
            filtered?.Add(packet);
        }
        return filtered ?? packets;
    }

    static void StableSortByOrder(List<WorldOutput.Packet> list)
    {
        int n = list.Count;
        if (n <= 1) return;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);
        bool sorted = true;
        for (int i = 1; i < n; i++)
            if (span[i - 1].Order.CompareTo(span[i].Order) > 0) { sorted = false; break; }
        if (sorted) return;
        if (n <= 32)
        {
            InsertionSortByOrder(span);
            return;
        }
        var scratch = System.Buffers.ArrayPool<WorldOutput.Packet>.Shared.Rent(n);
        try
        {
            const int Run = 16;
            for (int start = 0; start < n; start += Run)
                InsertionSortByOrder(span.Slice(start, Math.Min(Run, n - start)));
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
            System.Buffers.ArrayPool<WorldOutput.Packet>.Shared.Return(scratch);
        }
    }

    static void InsertionSortByOrder(Span<WorldOutput.Packet> span)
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

    /// <summary>While paused, what the server sends the player (a passive point's stats, an item's) still reaches a lockstep
    /// client, which applies world records only in the frames it runs: they go out in a frame of 0 ms (S→C 0x2b8 0, the
    /// records, 0x2b7, then 0x2b8 back to the frame length). The client runs a frame its time already covers at once, and
    /// a 0 ms frame is covered by no time at all (0x14218a2a0), so its records apply and the world does not move. Not on
    /// the frame timeline: it ends no frame of the clock's. <paramref name="delta"/>: the area's records (AreaFrames).</summary>
    public static Task EndPausedFrame(Player player, IReadOnlyList<AreaDelta.Record>? delta = null) =>
        EndPausedFrame(player, delta, monsterCreates: null);

    internal static async Task EndPausedFrame(Player player, IReadOnlyList<AreaDelta.Record>? delta,
        IReadOnlySet<uint>? monsterCreates)
    {
        var wire = player.Connection.Session;
        var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
        await gate.WaitAsync();
        bool committed = false;
        try
        {
            WorldOutput.Frame frame;
            if (player.Closed || player.Connection.WorldOutput.Closed || !player.Paused || !player.Connection.WorldOutput.Started) return;
            frame = player.Connection.WorldOutput.TakeFrame();
            var records = FrameRecords(player, frame, delta);
            long tickReadAt = 0;
            DeferredPong? pendingPong = player.Connection.Inbox is { } inbox && wire.Hnc is { } hnc
                && inbox.TryTakeFramePongCount(Stopwatch.GetTimestamp(), FrameMs, out ushort delayMs, out int tickCount, out tickReadAt)
                ? new DeferredPong(hnc, inbox, delayMs, tickCount)
                : null;
            byte[]? probe = TakePendingLockstepProbe(player);
            if (records.Count == 0 && probe is null)
            {
                if (pendingPong is { } p)
                {
                    committed = true;
                    await SendPong(wire.Stream, wire.Ciphers, p.Hnc, p.Inbox, p.ServerDelayMs, p.TickCount);
                    if (tickReadAt != 0) player.Connection.Performance.Elapsed(LatencyPhase.PongWait, tickReadAt);
                }
                return;
            }
            committed = true;
            var packets = new List<(byte[], string?, WorldOutput.Packet?)>(records.Count + 5);
            int pausedPreloadBytes = 0;
            AppendUnseenObjectPreloads(player, records, packets, ref pausedPreloadBytes, monsterCreates);
            packets.Add((InstanceProtocol.FrameLength(0), "0x02b8 frame length 0 ms (paused)", null));
            foreach (var packet in records) packets.Add((packet.Bytes, packet.Log, packet));
            if (probe is not null)
                packets.Add((probe, null, null));
            packets.Add((InstanceProtocol.FrameEnd(), null, null));
            packets.Add((InstanceProtocol.FrameLength(FrameMs), null, null));
            // As in EndWorldFrame: the probe is armed when this paused frame takes it into its WritePackets call.
            if (probe is not null) Volatile.Write(ref player.Connection.LockstepProbeSentAt, Stopwatch.GetTimestamp());
            await WritePackets(wire.Remote, wire.Stream, wire.Ciphers, packets, pendingPong);
            if (tickReadAt != 0) player.Connection.Performance.Elapsed(LatencyPhase.PongWait, tickReadAt);
            player.Connection.WorldOutput.Written(frame.Births, frame.Removals, frameEnded: true);
        }
        catch { if (committed) FailWorldOutput(player); throw; }
        finally { gate.Release(); }
    }

    static void AppendUnseenObjectPreloads(Player player, IReadOnlyList<WorldOutput.Packet> records,
        List<(byte[], string?, WorldOutput.Packet?)> packets, ref int bytes, IReadOnlySet<uint>? monsterCreates)
    {
        for (int i = 0; i < records.Count; i++)
        {
            var packet = records[i];
            if (packet.Bytes.Length < 16
                || BinaryPrimitives.ReadUInt16BigEndian(packet.Bytes) != InstanceEntities.CreateObjectId)
                continue;
            uint entityId = BinaryPrimitives.ReadUInt32BigEndian(packet.Bytes.AsSpan(2));
            uint typeHash = BinaryPrimitives.ReadUInt32BigEndian(packet.Bytes.AsSpan(12));
            bool isMonster = (entityId & 0xF8000000) == 0x08000000
                || (monsterCreates is not null && monsterCreates.Contains(entityId));
            if (!isMonster && typeHash != 0 && player.Connection.PreloadedObjectTypes.TryAdd(typeHash, 0))
            {
                player.Area.PreloadedObjectTypes.TryAdd(typeHash, 0);
                var preload = InstanceProtocol.PreloadObjectType(typeHash);
                bytes += preload.Length;
                packets.Add((preload, $"0x0023 preload object type 0x{typeHash:x8}", null));
            }
        }
    }

    /// <summary>Sends a world-group control packet (such as S→C 0x01d3 pause state) so a lockstep client executes it
    /// immediately inside a 0 ms frame rather than holding it in its frame queue until the clock resumes.</summary>
    public static async Task SendPausedWorldPacket(Player player, byte[] bytes, string? log)
    {
        var wire = player.Connection.Session;
        var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
        await gate.WaitAsync();
        bool committed = false;
        try
        {
            if (player.Closed || player.Connection.WorldOutput.Closed) return;
            committed = true;
            if (player.Connection.LockstepClient && player.Connection.WorldOutput.Started)
            {
                List<(byte[], string?, WorldOutput.Packet?)> packets =
                [
                    (InstanceProtocol.FrameLength(0), null, null),
                    (bytes, log, null),
                    (InstanceProtocol.FrameEnd(), null, null),
                    (InstanceProtocol.FrameLength(FrameMs), null, null),
                ];
                await WritePackets(wire.Remote, wire.Stream, wire.Ciphers, packets);
            }
            else
            {
                await WritePacket(wire.Remote, wire.Stream, wire.Ciphers, bytes, log);
            }
        }
        catch { if (committed) FailWorldOutput(player); throw; }
        finally { gate.Release(); }
    }

    static void FailWorldOutput(Player player)
    {
        player.Connection.CloseReason ??= "World output failed; its cipher stream cannot be retried";
        player.Closed = true;
        player.Connection.Disconnect();
    }
}

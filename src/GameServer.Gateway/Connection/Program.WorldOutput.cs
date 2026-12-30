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
        foreach (var birth in reservations)
        {
            output.CheckOwner(birth);
            birth.Registration ??= player.ProjectileRegistrationFor(birth.Id);
        }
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
        var area = player.Area;
        try
        {
            for (int i = 0; i < dependencies.Length; i++)
                for (int j = 0; j < reservations.Length; j++)
                    if (ReferenceEquals(dependencies[i], reservations[j]))
                        throw new ArgumentException("An output batch cannot wait on its own unadmitted birth.");
            var wire = player.Connection.Session;
            if (!wire.Connected || InSendCallback(wire.Ciphers)) return false;
            var births = output.AwaitBirths(dependencies);
            // The frame that resolves a birth or removal also needs the gate. Leave the wire batch
            // paused in that case until its owner explicitly resumes it.
            bool resume = births.IsCompleted && !(output.Started && player.Connection.LockstepClient);
            using var pause = await PauseForDirectSend(wire.Ciphers, wire.Stream, resume).ConfigureAwait(false);
            if (!await births.ConfigureAwait(false)) return false;
            var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
            if (quest) await player.Character.QuestGate.WaitAsync();
            try
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (player.Closed || player.LeavingArea || output.Closed
                        || !ReferenceEquals(player.Connection.Session, wire) || !ReferenceEquals(player.Area, area)) return false;
                    for (int i = 0; i < dependencies.Length; i++)
                        if (!output.IsReady(dependencies[i])) return false;
                    if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
                    Action<Player, byte[]>? observer;
                    OutputBatch? batch;
                    using (new SendCallback(wire.Ciphers))
                    {
                        if (ProjectileOutputGuard.Value is { } guard && !guard()) return false;
                        if (still is not null && !still()) return false;
                        observer = player.HasClient ? null : Outgoing;
                        batch = atGate(admission);
                    }
                    if (batch is null || player.Closed || player.LeavingArea || output.Closed
                        || !ReferenceEquals(player.Connection.Session, wire) || !ReferenceEquals(player.Area, area)) return false;
                    for (int i = 0; i < dependencies.Length; i++)
                        if (!output.IsReady(dependencies[i])) return false;
                    if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
                    bool framed = output.Started && player.Connection.LockstepClient;
                    if (output.TryAdmit(batch, admission, framed, out var accepted) is not { } immediate)
                        return false;
                    admitted = true;
                    admission.Finish(true);
                    // No module callback is retained in the frame queue or invoked while flushing it.
                    atGate = null!; still = null; rules = null;
                    // Unframed packets correspond one-for-one to accepted records. A later write
                    // can fail after a prefix has already reached this viewer and retired replay.
                    bool privateView = quest || view is not null;
                    if (privateView)
                        foreach (var birth in admission.Births)
                            birth.AreaSequence = area.Objects.CreationOf(birth.Id) ?? birth.Sequence;
                    var terminals = TerminalUpdates(accepted);
                    void Record(int i, long? started = null)
                    {
                        if (terminals?.TryGetValue(i, out var prefix) == true && prefix is null) return;
                        var record = accepted[i];
                        bool initial = record.Kind == OutputRecord.RecordKind.AfterBirth
                            && admission.Births.Contains(record.Object!);
                        RecordDirectAreaObject(player, record, privateView, framed,
                            terminals?.GetValueOrDefault(i), started, initial);
                    }
                    long? BeginWrite(WorldOutput.Packet packet) =>
                        packet.Creates is { } birth && !privateView && ReplayableEntity(birth.Id)
                            && area.Delta.ViewerOf(birth.Id, player) is null
                            && output.PendingRegistration(birth.Id) is { } registration
                            ? area.Objects.BeginCreate(player, registration) : null;

                    if (batch.CombineDirect && !framed && immediate.Count > 1)
                    {
                        // All the births in this write are pending together. Publish none
                        // of them on failure, including when a later record is rejected.
                        var packets = new (byte[], string?, WorldOutput.Packet?)[immediate.Count];
                        var started = new long?[packets.Length];
                        try
                        {
                            for (int i = 0; i < packets.Length; i++)
                            {
                                var packet = immediate[i];
                                started[i] = BeginWrite(packet);
                                packets[i] = (packet.Bytes, packet.Log, packet);
                            }
                            await WritePackets(wire.Remote, wire.Stream, wire.Ciphers, packets, trailingPong: null, observer: observer).ConfigureAwait(false);
                            for (int i = 0; i < packets.Length; i++) Record(i, started[i]);
                        }
                        finally
                        {
                            for (int i = 0; i < packets.Length; i++)
                                if (started[i] is { } sequence) area.Objects.EndCreate(player, immediate[i].Creates!.Id, sequence);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < immediate.Count; i++)
                        {
                            var packet = immediate[i];
                            long? started = BeginWrite(packet);
                            try
                            {
                                await WritePacketDirect(wire.Remote, wire.Stream, wire.Ciphers, packet.Bytes, packet.Log, packet,
                                    ownedBytes: false, observer).ConfigureAwait(false);
                                if (!framed) Record(i, started);
                            }
                            finally
                            {
                                if (started.HasValue) area.Objects.EndCreate(player, packet.Creates!.Id, started.Value);
                            }
                        }
                    }
                    List<WorldObject>? created = null, removed = null;
                    foreach (var packet in immediate)
                    {
                        if (packet.Creates is { } create) (created ??= []).Add(create);
                        if (packet.Removes is { } remove) (removed ??= []).Add(remove);
                    }
                    if (framed)
                        for (int i = 0; i < accepted.Count; i++) Record(i);
                    // Finish already admitted presentations before a retirement
                    // that arrived during this write. A batch may include its own removal.
                    if (created is not null)
                        foreach (var birth in created)
                            if (birth.Registration is { UnframedRemoval: { } removal, PublishedThrough: { } original }
                                && birth.AreaSequence == original && removed?.Contains(birth) != true)
                            {
                                await WritePacketDirect(wire.Remote, wire.Stream, wire.Ciphers, removal, null, null,
                                    ownedBytes: false, observer).ConfigureAwait(false);
                                player.Connection.ForgetAreaCreate(birth.Id, original, exact: true);
                                (removed ??= []).Add(birth);
                            }
                    output.Written(created is null ? Array.Empty<WorldObject>() : [.. created],
                        removed is null ? Array.Empty<WorldObject>() : [.. removed], frameEnded: false);
                    return true;
                }
                catch { if (admitted) FailWorldOutput(player); throw; }
                finally
                {
                    gate.Release();
                    if (admitted && admission.Births.Count != 0) area.Objects.FinishInitialization(admission.Births);
                }
            }
            finally { if (quest) player.Character.QuestGate.Release(); }
        }
        finally { if (!admitted) admission.Finish(false); }
    }

    static void RecordDirectAreaObject(Player player, OutputRecord record, bool privateView, bool framed,
        WorldOutput.Packet[]? updates, long? started, bool initial)
    {
        if (record.Kind == OutputRecord.RecordKind.Immediate || record.Object is not { } target) return;
        var privateSequence = player.Area.Delta.PrivateCreationOf(target.Id, player);
        privateView |= privateSequence.HasValue;
        if (privateView && record.Kind != OutputRecord.RecordKind.Remove)
        {
            if (record.Kind == OutputRecord.RecordKind.Create)
            {
                long sequence = target.AreaSequence ??= target.Sequence;
                target.ViewerSequence = target.Sequence;
                if (sequence == target.Sequence)
                {
                    player.Area.Delta.RegisterPrivate(target.Id, player, sequence, target.ViewerSequence);
                    if (!framed) player.Connection.NoteAreaCreate(target.Id, sequence, target.ViewerSequence);
                }
                else
                {
                    if (!framed) player.Connection.NoteAreaCreate(target.Id, sequence, target.ViewerSequence);
                    player.Area.Objects.RecordReconstruction(target.Id, player, sequence);
                }
            }
            return;
        }
        var kind = record.Kind switch
        {
            OutputRecord.RecordKind.Create => AreaDelta.Kind.Create,
            OutputRecord.RecordKind.Remove => AreaDelta.Kind.Remove,
            _ => AreaDelta.Kind.World,
        };
        if (kind == AreaDelta.Kind.Remove)
        {
            var seen = player.Connection.AreaCreateOf(target.Id);
            var through = target.AreaSequence ?? seen ?? (privateView ? privateSequence : player.Area.Objects.CreationOf(target.Id));
            if (framed && target.Placeholder && !seen.HasValue && through is { } unseen)
            {
                // A join or broadcast may be queued for this viewer without a local handle.
                // Withdrawing it also cancels the local removal and its terminal presentation.
                player.Connection.WithdrawAreaCreate(target.Id, unseen, target.ViewerSequence);
                target.Owner.DiscardRecords([target]);
                target.Owner.Written([], [target], frameEnded: false);
            }
            else if (!framed) player.Connection.ForgetAreaCreate(target.Id);
            else target.AreaSequence ??= through;
            if (!privateView)
                player.Area.Objects.RetireWithUpdates(target.Id, player, player.Area.DriverGeneration, record.Log, through, updates);
            else if (through is { } original) player.Area.Delta.RetirePrivate(target.Id, player, original);
        }
        else
            player.Area.Objects.RecordDirect(target.Id, record.Bytes, kind, player, record.Log, target.Registration,
                target, started, initial: initial);
    }

    static void RecordDirectAreaObject(Player player, uint entity, byte[] bytes, string? log)
    {
        // Shared monsters and players never have private viewers; skip the delta and object-record locks for hits.
        if (!ReplayableEntity(entity)) return;
        var delta = player.Area.Delta;
        if (delta.ViewerOf(entity, player) is not null) return;
        player.Area.Objects.RecordDirect(entity, bytes, AreaDelta.Kind.World, player, log);
    }

    /// <summary>Single-record world send for a published object with no creates, still guard or atGate callback:
    /// the same ordered gate, readiness, projection, direct-area recording and write as SendRecordsAsync, without the
    /// batch/admission/list machinery every hit otherwise allocated.</summary>
    public static Task<bool> SendSingleWorldRecord(Player player, WorldObject target, byte[] bytes, string? log) =>
        SendSingleWorldRecord(player, target, bytes, log, owned: false);

    public static async Task<bool> SendSingleWorldRecord(Player player, WorldObject target, byte[] bytes, string? log, bool owned)
    {
        var output = player.Connection.WorldOutput;
        output.CheckOwner(target);
        var wire = player.Connection.Session;
        var rules = GameLogicOrNull as IWorldAdmissionRules;
        if (!wire.Connected || InSendCallback(wire.Ciphers) || rules is { WorldAdmissionActive: false }) return false;
        bool ready = target.Placeholder ? output.IsReady(target) : output.IsPresented(target);
        if (ready && CurrentWireBatch.Value is { } batch && batch.IsActiveFor(wire.Ciphers, wire.Stream)
            && QueueWorldRecord(batch, player, target, bytes, log, rules) is { } queued) return queued;

        using var pause = await PauseForDirectSend(wire.Ciphers, wire.Stream).ConfigureAwait(false);
        if (!ready && !await output.AwaitBirths([target]).ConfigureAwait(false)) return false;
        var gate = SendGates.GetValue(wire.Ciphers, static _ => new(1, 1));
        if (!gate.Wait(0)) await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Connection.Session, wire)) return false;
            if (ProjectileOutputGuard.Value is { } guard)
            {
                using var callback = new SendCallback(wire.Ciphers);
                if (!guard() || player.Closed || player.LeavingArea || !ReferenceEquals(player.Connection.Session, wire))
                    return false;
            }
            if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
            var order = new WorldOrder(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
            OutputRecord.ValidateWorld(target, order, bytes);
            if (!output.TryAdmitSingle(target)) return false;
            bool replay = ViewOf.Value is null && ReplayableEntity(target.Id);
            // The owned writer can encrypt its input in place. Preserve plaintext for retained objects.
            await WritePacketDirect(wire.Remote, wire.Stream, wire.Ciphers, bytes, log, null,
                ownedBytes: owned && !replay).ConfigureAwait(false);
            if (replay) RecordDirectAreaObject(player, target.Id, bytes, log);
            output.Written([], [], frameEnded: false);
            return true;
        }
        finally { gate.Release(); }
    }

    // Only plaintext and the original lifetime are retained until a successful write. Never
    // invoke a producer from the flush, or resolve its target again after releasing the send gate.
    internal sealed class DirectReplay(Player player, GameArea area, uint id, long? sequence, string? log, long? removal,
        bool privateView, long? observedCopy)
    {
        public byte[][] Records = [];
        public bool CreatesObject;
        public (long Sequence, AreaDelta.ViewerRemoval? Local)? Replaces;
        public WorldOutput.Packet[]? FinalUpdates;
        public Player.ProjectileRegistration? Registration;

        long started;
        WorldObject? predecessor;
        public void BeginCreate()
        {
            predecessor = player.Connection.WorldOutput.DirectPredecessor(id);
            if (privateView)
            {
                started = WorldObject.NextSequence();
                sequence = area.Objects.CreationOf(id);
                return;
            }
            started = area.Objects.BeginCreate(player, Registration ??= new(id, null));
        }

        public void EndCreate()
        {
            if (!privateView && started != 0) area.Objects.EndCreate(player, id, started);
        }

        static bool MatchesPredecessor(Connection.Copy copy, WorldObject expected) =>
            copy.Viewer == expected.ViewerSequence
            && (expected.AreaSequence is not { } sequence || copy.Sequence == sequence);

        long? EmittedViewer(long original) =>
            player.Connection.AreaCopyOf(id) is { } seen && seen.Sequence == original
                ? seen.Viewer : predecessor?.ViewerSequence ?? observedCopy;

        public void RemovedAfterWrite(long original)
        {
            player.Connection.ForgetAreaCreate(id, original, exact: true, 0, EmittedViewer(original));
            if (predecessor is not null) player.Connection.WorldOutput.RemovedDirect(id, original, predecessor);
        }

        public static DirectReplay? Capture(Player player, uint id, string? log, bool remove = false)
        {
            bool local = ViewOf.Value is not null;
            if (!local && !ReplayableEntity(id)) return null;
            var area = player.Area;
            local |= area.Delta.ViewerOf(id, player) is not null;
            var copy = player.Connection.AreaCopyOf(id);
            var sequence = (remove ? player.Connection.WorldOutput.CreationOf(id) : null)
                ?? copy?.Sequence ?? (local ? area.Delta.PrivateCreationOf(id, player) : area.Objects.CreationOf(id));
            var replay = new DirectReplay(player, area, id, sequence, log, remove ? area.DriverGeneration : null,
                local, copy?.Viewer);
            // Bind the intended handle now; a newer admission during the gate wait
            // must not become this removal's target.
            if (remove) replay.predecessor = player.Connection.WorldOutput.DirectPredecessor(id);
            return replay;
        }

        public static DirectReplay? Update(Player player, uint id, byte[] bytes, string? log)
        {
            var replay = Capture(player, id, log);
            if (replay is not null) replay.Records = [bytes.ToArray()];
            return replay;
        }

        // A first create may still be waiting for this gate. Bind once, before projection.
        // An existing viewer stays pinned even if a different peer has replaced the area's copy.
        public bool Current()
        {
            if (CreatesObject) return true;
            if (!ReferenceEquals(player.Area, area)) return false;
            var copy = player.Connection.AreaCopyOf(id);
            if (removal.HasValue)
            {
                if (predecessor is not null)
                {
                    if (!ReferenceEquals(player.Connection.WorldOutput.DirectPredecessor(id), predecessor))
                        return false;
                    // A private/scoped successor incarnation is not this predecessor;
                    // WithdrawUnpublished retires only that unpublished handle before any write.
                    // A shared lifetime's removal reaches every viewer reconstruction on the wire.
                    if ((privateView || predecessor.ViewerSequence != 0)
                        && copy is { } emitted && !MatchesPredecessor(emitted, predecessor))
                        return true;
                }
                else if (observedCopy is { } viewer)
                {
                    if (copy is not { } seen || seen.Viewer != viewer
                        || sequence is { } expected && seen.Sequence != expected) return false;
                }
                else if (copy is { } visible && (visible.Viewer != 0
                    || sequence is { } expected && visible.Sequence != expected)) return false;
            }
            var current = predecessor?.AreaSequence ?? copy?.Sequence
                ?? (privateView ? area.Delta.PrivateCreationOf(id, player) : area.Objects.CreationOf(id));
            sequence ??= current;
            if (removal.HasValue && !privateView && predecessor is not null && predecessor.ViewerSequence == 0)
                // A shared lifetime's removal reaches newer viewer reconstructions of the same sequence;
                // a different lifetime still withdraws as unpublished through observedCopy.
                return sequence == current && (copy is { } currentCopy && currentCopy.Sequence == sequence
                    || observedCopy is null || observedCopy == copy?.Viewer);
            return sequence == current && (observedCopy is null || observedCopy == copy?.Viewer);
        }

        // A predictive owner may withdraw its shared create before the first frame writes.
        // Cancel only that sender's unseen copy. Peers still receive the regular fenced removal.
        public bool WithdrawUnpublished()
        {
            if (removal is not { } generation || sequence is not { } original) return false;
            var copy = player.Connection.AreaCopyOf(id);
            bool scoped = privateView || predecessor is not null && predecessor.ViewerSequence != 0;
            bool published = copy is { } seen && seen.Sequence == original
                && (predecessor is not null ? !scoped || MatchesPredecessor(seen, predecessor)
                    : observedCopy is null || seen.Viewer == observedCopy);
            if (published) return false;
            player.Connection.WithdrawAreaCreate(id, original,
                Math.Max(predecessor?.ViewerSequence ?? 0, observedCopy ?? 0));
            Retire(original, generation);
            return true;
        }

        void Retire(long original, long generation)
        {
            if (predecessor is not null) player.Connection.WorldOutput.RemovedDirect(id, original, predecessor);
            if (privateView) area.Delta.RetirePrivate(id, player, original);
            else area.Objects.RetireWithUpdates(id, player, generation, log, original, FinalUpdates);
        }

        public void Commit()
        {
            if (CreatesObject)
            {
                if (Replaces?.Local is { } local) local.Consumed = true;
                if (predecessor is not null && (Replaces?.Sequence ?? predecessor.AreaSequence
                    ?? player.Connection.AreaCreateOf(id)) is { } prior)
                    player.Connection.WorldOutput.RemovedDirect(id, prior, predecessor);
                if (privateView)
                {
                    long created = sequence ?? started;
                    if (sequence.HasValue)
                    {
                        player.Connection.NoteAreaCreate(id, created, started);
                        area.Objects.RecordReconstruction(id, player, created);
                    }
                    else
                    {
                        area.Delta.RegisterPrivate(id, player, created, started);
                        player.Connection.NoteAreaCreate(id, created, started);
                    }
                    return;
                }
                area.Objects.RecordDirect(id, Records[0], AreaDelta.Kind.Create, player, log,
                    Registration, null, started, Records);
            }
            else if (sequence is { } original)
            {
                if (removal is { } generation)
                {
                    long? viewer = EmittedViewer(original);
                    player.Connection.ForgetAreaCreate(id, original, false,
                        Math.Max(viewer ?? 0, observedCopy ?? 0), viewer ?? 0);
                    Retire(original, generation);
                }
                else if (!privateView)
                    foreach (var record in Records) area.Objects.RecordUpdate(id, original, record, player, log);
            }
        }
    }

    static AreaDelta.Record? PendingRemoval(Player player, uint id) =>
        player.Connection.FrameCreateOf(id) is { } seen ? PendingRemoval(player, id, seen) : null;

    static AreaDelta.Record? PendingRemoval(Player player, uint id, long sequence) =>
        (player.Area.PendingRemoval(sequence, player, player.Connection.FrameViewerOf(id))
            ?? player.Connection.EntryRemoval(sequence)) is { } record
            && record.For(player)
            && (record.Only is null || record.ViewerSequence == player.Connection.FrameViewerOf(id)) ? record : null;

    // The first record is the create, followed by any wake and initial updates. Keep the
    // original registration even if departure captures it while the write is in progress.
    public static Task<bool> TrySendDirectCreate(Player player, uint id, Func<byte[][]?> project,
        string? log, Func<bool>? still)
    {
        var wire = player.Connection.Session;
        if (!wire.Connected || wire.Stream is null && !HasNoWire(wire.Ciphers) || InSendCallback(wire.Ciphers))
            return NotAdmitted;
        var area = player.Area;
        var replay = DirectReplay.Capture(player, id, log);
        if (replay is not null)
        {
            replay.CreatesObject = true;
            replay.Registration = player.ProjectileRegistrationFor(id);
        }
        bool Current() => ReferenceEquals(wire, player.Connection.Session) && !player.Closed
            && !player.Connection.WorldOutput.Closed && ReferenceEquals(area, player.Area);
        return SendAsync(wire.Remote, wire.Stream!, wire.Ciphers, [], log, still, () =>
        {
            if (project() is not { Length: > 0 } records || records[0].Length == 0) return null;
            if (replay is not null) replay.Records = records;
            if (replay is not null && (player.Connection.AreaCreateOf(id) ?? player.Connection.WorldOutput.CreationOf(id)) is { } seen
                && PendingRemoval(player, id, seen) is { } old)
            {
                replay.Replaces = (seen, old.LocalRemoval);
                if (player.Connection.IsAreaObjectPublished(id))
                    records = old.FinalUpdates is { } updates
                        ? [.. updates.Select(p => p.Bytes), old.Bytes, .. records] : [old.Bytes, .. records];
            }
            if (records.Length == 1) return records[0];
            int length = 0;
            foreach (var record in records) length = checked(length + record.Length);
            var packet = new byte[length];
            int offset = 0;
            foreach (var record in records)
            {
                record.CopyTo(packet, offset);
                offset += record.Length;
            }
            return packet;
        }, null, Current, replay);
    }

    /// <summary>Predictive updates preserve their record boundaries through either kind of send batch.</summary>
    public static Task SendDirectUpdates(Player player, uint id, Func<byte[][]?> project, string? log,
        Func<bool>? still, string? sync)
    {
        var wire = player.Connection.Session;
        if (!wire.Connected) return Task.CompletedTask;
        var replay = DirectReplay.Capture(player, id, log);
        return SendCore(wire.Remote, wire.Stream, wire.Ciphers, [], log, still, () =>
        {
            if (project() is not { Length: > 0 } packets) return null;
            if (replay is not null) replay.Records = [.. packets.Select(p => p.ToArray())];
            return packets.Length == 1 ? packets[0] : [.. packets.SelectMany(p => p)];
        }, sync, replay);
    }

    /// <summary>Direct write acknowledgement for updates. Terminal cleanup also runs for an explicitly
    /// server-driven player, whose simulated output is ordered but has no physical write to acknowledge.</summary>
    public static Task<bool> TrySendDirectUpdate(Player player, uint id, Func<byte[]?> project, string? log,
        Func<bool>? still = null, bool remove = false) =>
        SendDirectRecord(player, id, _ => project(), log, still, remove);

    /// <summary>Preserve terminal record boundaries for peers while writing one predictive packet.</summary>
    public static Task<bool> TrySendDirectRemoval(Player player, uint id, Func<byte[][]?> project, string? log,
        Func<bool>? still = null) =>
        SendDirectRecord(player, id, replay =>
        {
            if (project() is not { Length: > 0 } records || records[^1].Length == 0) return null;
            if (records.Length == 1) return records[0];
            if (replay is not null)
            {
                replay.FinalUpdates = new WorldOutput.Packet[records.Length - 1];
                for (int i = 0; i < replay.FinalUpdates.Length; i++)
                {
                    var bytes = records[i];
                    var order = new WorldOrder(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                        BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
                    replay.FinalUpdates[i] = new(bytes.ToArray(), null, order, SharedView: true);
                }
            }
            return [.. records.SelectMany(record => record)];
        }, log, still, remove: true);

    static Task<bool> SendDirectRecord(Player player, uint id, Func<DirectReplay?, byte[]?> project, string? log,
        Func<bool>? still, bool remove)
    {
        var wire = player.Connection.Session;
        if (!wire.Connected || wire.Stream is null && !HasNoWire(wire.Ciphers)
            || InSendCallback(wire.Ciphers)) return NotAdmitted;
        var area = player.Area;
        var replay = DirectReplay.Capture(player, id, log, remove);
        bool Current() => ReferenceEquals(wire, player.Connection.Session) && !player.Closed && !player.LeavingArea
            && !player.Connection.WorldOutput.Closed && ReferenceEquals(area, player.Area);
        return SendAsync(wire.Remote, wire.Stream!, wire.Ciphers, [], log, still, () =>
        {
            var bytes = project(replay);
            // Gameplay mutations also run for server-driven sessions. Only terminal cleanup
            // completes without a physical write.
            if (wire.Stream is null && !remove) return null;
            if (!remove && replay is not null && bytes is not null) replay.Records = [bytes];
            return bytes;
        }, null, Current, replay);
    }

    internal static bool ReplayableEntity(uint entity) =>
        (entity & 0xF8000000) != 0x08000000 && (entity & 0xF0000000) != 0x20000000;

    static bool? QueueWorldRecord(WireBatch batch, Player player, WorldObject target, byte[] bytes, string? log,
        IWorldAdmissionRules? rules)
    {
        long? version = ProjectileOutputGuard.Value is null ? null : batch.Version;
        var wire = player.Connection.Session;
        if (InSendCallback(wire.Ciphers)) return false;
        if (!batch.IsActiveFor(wire.Ciphers, wire.Stream)) return null;
        using (ProjectileOutputGuard.Value is not null ? new SendCallback(wire.Ciphers) : null)
        {
            if (ProjectileOutputGuard.Value is { } guard && !guard()) return false;
        }
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Connection.Session, wire)) return false;
        if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
        var order = new WorldOrder(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
            BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
        OutputRecord.ValidateWorld(target, order, bytes);
        if (!target.Owner.TryAdmitSingle(target)) return false;
        if (!batch.TryQueue(wire.Remote, bytes, log, version, DirectReplay.Update(player, target.Id, bytes, log)))
            return version is null ? null : false;
        RecordBatchedSend(wire.Ciphers, bytes);
        target.Owner.Written([], [], frameEnded: false);
        return true;
    }

    sealed class Departure(Departure? parent)
    {
        internal readonly Departure? Parent = parent;
        internal readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Func<Task>? Resolve;
    }

    static readonly AsyncLocal<Departure?> Departing = new();

    /// <summary>Run the ticket claimant after cleanup. A leaving handler cannot await its own
    /// dispatch, so the departure itself awaits that handler's resolution instead.</summary>
    public static async Task AfterAreaDeparture(Player player, Func<Task> resolve)
    {
        var barrier = player.DepartureCompleted;
        for (var current = Departing.Value; current is not null; current = current.Parent)
        {
            if (current.Completed.Task != barrier) continue;
            lock (current)
            {
                if (barrier.IsCompleted) break;
                current.Resolve = resolve;
                return;
            }
        }
        await barrier;
        await resolve();
    }

    /// <summary>Leave exactly once before any departure write can close the connection.</summary>
    public static async Task<bool> BeginAreaDeparture(Player player, PendingTransfer transfer)
    {
        var area = player.Area;
        long generation = area.DriverGeneration;
        var departure = new Departure(Departing.Value);
        try
        {
            if (!player.TryBeginAreaDeparture(transfer, departure.Completed.Task, out var objects)) return false;
            Departing.Value = departure;
            await SendDepartureRemovals(player, area, generation, objects, notifyLeaving: true);
            return true;
        }
        finally
        {
            Departing.Value = departure.Parent;
            Func<Task>? resolve;
            lock (departure)
            {
                departure.Completed.TrySetResult();
                resolve = departure.Resolve;
                departure.Resolve = null;
            }
            if (resolve is not null) await resolve();
        }
    }

    /// <summary>Remove the departing connection's captured objects before the area change.
    /// Its peers receive the same lifetime's removal through the old area's driver.</summary>
    public static Task SendDepartureRemovals(Player player, GameArea area, long generation,
        IReadOnlyList<Player.DepartureObject> objects) =>
        SendDepartureRemovals(player, area, generation, objects, notifyLeaving: false);

    static async Task SendDepartureRemovals(Player player, GameArea area, long generation,
        IReadOnlyList<Player.DepartureObject> objects, bool notifyLeaving)
    {
        // Take responsibility before the first fallible write. An in-flight create will
        // discharge this same retirement when it publishes under the send gate.
        foreach (var item in objects)
            item.Registration?.TryRetire(area, generation, "departed object", except: player);
        try
        {
            if (notifyLeaving) await GameEvents.RunPlayerLeaving(player, "left the area");
        }
        finally
        {
            await CancelActionHits(player).ConfigureAwait(false);
            if (objects.Count != 0) await RemoveCapturedObjects(player, area, objects).ConfigureAwait(false);
        }
    }

    static async Task RemoveCapturedObjects(Player player, GameArea area,
        IReadOnlyList<Player.DepartureObject> objects)
    {
        var connection = player.Connection;
        var output = connection.WorldOutput;
        var wire = connection.Session;
        using var pause = await PauseForDirectSend(wire.Ciphers, wire.Stream).ConfigureAwait(false);
        var gate = wire.Connected ? SendGates.GetValue(wire.Ciphers, static _ => new(1, 1)) : null;
        if (gate is not null) await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<WorldObject> removed = [];
            HashSet<WorldObject> discard = [];
            List<byte> bytes = [];
            foreach (var item in objects)
            {
                var seen = connection.AreaCreateOf(item.Id);
                if (player.Closed || output.Closed || !ReferenceEquals(player.Area, area)
                    || !ReferenceEquals(connection.Session, wire) || seen > item.Through
                    || player.ProjectileRegistrationFor(item.Id) is not null) continue;
                bool written = output.PrepareDeparture(item, discard, out var target);
                if (!written && target is not { State: WorldObject.BirthState.Retired }) continue;
                bool published = connection.IsAreaObjectPublished(item.Id);
                // A shared create or a held presentation may still be waiting for the next frame.
                // Cancel its tail even for a published create if the transfer later fails.
                if (target is { Direct: false, Placeholder: false } || published)
                    connection.CancelAreaCreate(item.Id, item.Through);
                connection.ForgetAreaCreate(item.Id, item.Through);
                if (!written) continue;
                if (target is not null) removed.Add(target);
                // A direct object with no area record is private. A hidden shared copy was already removed.
                if (published || seen is null && target is { Direct: true })
                {
                    if (item.Registration?.FinalUpdate is { } update) bytes.AddRange(update);
                    bytes.AddRange(InstanceProtocol.RemoveObject(item.Id, uint.MaxValue, 0));
                }
            }
            output.DiscardRecords(discard);
            if (bytes.Count != 0 && wire.Connected)
                await WritePacketDirect(wire.Remote, wire.Stream, wire.Ciphers, [.. bytes],
                    "0x02bd remove departing objects", null, ownedBytes: true).ConfigureAwait(false);
            output.Written([], removed, frameEnded: false);
        }
        catch { FailWorldOutput(player); throw; }
        finally { gate?.Release(); }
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

    // A final position and destroy belong to their removal. Keep the whole prefix
    // on the retirement, including when a successor consumes it ahead of the delta.
    static Dictionary<int, WorldOutput.Packet[]?>? TerminalUpdates(IReadOnlyList<OutputRecord> records)
    {
        Dictionary<int, WorldOutput.Packet[]?>? result = null;
        for (int i = 0; i < records.Count; i++)
        {
            int count = records[i].FinalUpdateCount;
            if (count == 0) continue;
            var updates = new WorldOutput.Packet[count];
            for (int j = 0; j < count; j++)
            {
                int index = i - count + j;
                var update = records[index];
                updates[j] = new(update.Bytes, update.Log, update.Order, SharedView: true);
                (result ??= [])[index] = null;
            }
            result![i] = updates;
        }
        return result;
    }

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
            if (player.Closed || player.LeavingArea || output.Closed) return false;
            if (rules is not null && (!ReferenceEquals(GameLogicOrNull, rules) || !rules.WorldAdmissionActive)) return false;
            if (!output.TryShared(batch, admission, out var records, waitForFrame: true)) return false;
            var delta = player.Area.Delta;
            // A message that is not about an object (a death screen, a window) is the sender's own; what a player's view
            // makes (ViewOf) is that player's alone.
            var view = ViewOf.Value;
            var terminals = TerminalUpdates(records);
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (terminals?.TryGetValue(i, out var prefix) == true && prefix is null) continue;
                var target = record.Object;
                var only = record.Kind == OutputRecord.RecordKind.Immediate ? player
                    : view ?? (target is null ? null : delta.ViewerOf(target.Id, player));
                long? sequence = target is not null && ReplayableEntity(target.Id)
                    ? target.AreaSequence ?? player.Connection.AreaCreateOf(target.Id) : null;
                if (record.Kind == OutputRecord.RecordKind.Create && target is not null)
                {
                    if (only is not null)
                    {
                        target.ViewerSequence = target.Sequence;
                        if (player.Area.Objects.CreationOf(target.Id) is { } shared) target.AreaSequence = shared;
                    }
                    sequence = target.AreaSequence;
                }
                delta.Add(new(target?.Id ?? 0, record.Bytes, record.Log,
                    record.Kind == OutputRecord.RecordKind.Immediate ? WorldOrder.First : record.Order, record.Kind switch
                    {
                        OutputRecord.RecordKind.Immediate => AreaDelta.Kind.Message,
                        OutputRecord.RecordKind.Create => AreaDelta.Kind.Create,
                        OutputRecord.RecordKind.Remove => AreaDelta.Kind.Remove,
                        _ => AreaDelta.Kind.World,
                    }, Only: only)
                {
                    CreateSequence = sequence ?? 0,
                    ViewerSequence = only is null ? 0 : target?.ViewerSequence ?? 0,
                    DirectRemoval = record.Kind == OutputRecord.RecordKind.Remove ? sequence : null,
                    LocalRemoval = record.Kind == OutputRecord.RecordKind.Remove
                        && only is not null && target is not null
                        ? new(only, target.Sequence) : null,
                    FinalUpdates = terminals?.GetValueOrDefault(i),
                    Extra = record.Kind == OutputRecord.RecordKind.AfterBirth
                        ? AreaDelta.InitialPresentationMark : null,
                });
                if (record.Kind == OutputRecord.RecordKind.Create && target is not null && sequence.HasValue)
                {
                    if (only is null && ReplayableEntity(target.Id))
                        player.Area.Objects.RecordOwner(target.Id, player, sequence.Value);
                    target.Registration?.Published(sequence.Value);
                }
            }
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
    static readonly byte[] FrameEndPacket = InstanceProtocol.FrameEnd();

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
            var records = FrameRecords(player, ref frame, delta);
            var packets = player.Connection.FramePacketsScratch
                ??= new List<(byte[], string?, WorldOutput.Packet?)>(records.Count + 2);
            packets.Clear();
            if (packets.Capacity < records.Count + 2) packets.Capacity = records.Count + 2;
            AppendUnseenObjectPreloads(player, records, packets, ref bytes, monsterCreates);
            for (int i = 0; i < records.Count; i++)
            {
                var packet = records[i];
                bytes += packet.Bytes.Length;
                packets.Add((packet.Bytes, packet.Log, packet));
            }
            byte[]? probe = TakePendingLockstepProbe(player);
            if (probe is not null)
            {
                bytes += probe.Length;
                packets.Add((probe, null, null));
            }
            packets.Add((FrameEndPacket, null, null));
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
            FrameWritten(player.Connection, frame);
            player.Frames.Wrote(records.Count, bytes, Stopwatch.GetElapsedTime(writing).TotalMilliseconds);
            return true;
        }
        catch { if (committed) FailWorldOutput(player); throw; }
        finally
        {
            player.Connection.FramePacketsScratch?.Clear();
            player.Connection.FrameSharedScratch?.Clear();
            gate.Release();
        }
    }

    static void FrameWritten(Connection connection, WorldOutput.Frame frame, bool frameEnded = true)
    {
        foreach (var target in frame.Removals)
            connection.ForgetAreaCreate(target.Id, target.AreaSequence ?? long.MaxValue, exact: target.AreaSequence.HasValue);
        connection.PublishFrameViews();
        if (connection.ServerFrame == 1) connection.Player.Area.Objects.FinishEntry(connection.Player);
        foreach (var birth in frame.Births)
            if (birth.Direct && birth.AreaSequence is { } sequence)
                connection.NoteAreaCreate(birth.Id, sequence, birth.ViewerSequence);
        connection.WorldOutput.Written(frame.Births, frame.Removals, frameEnded);
    }

    /// <summary>Whether no record is written to this player's connection any more: nothing is sent through it, too.</summary>
    public static bool OutputEnded(Player player) => player.Closed || player.Connection.WorldOutput.Closed;

    // The connection's own records and the area's frame (the same records for every connection: what is for this one), in
    // the client's frame order.
    static IReadOnlyList<WorldOutput.Packet> FrameRecords(Player player, ref WorldOutput.Frame frame, IReadOnlyList<AreaDelta.Record>? delta)
    {
        var connection = player.Connection;
        if (connection.ServerFrame <= 1) delta = connection.IncludeEntryRemovals(delta);
        var own = FilterOwnTalks(player, frame.Packets);
        var delayed = connection.DeferredAreaRecords;
        connection.DeferredAreaRecords = null;
        if (delta is not { Count: > 0 } && frame.Births.Count == 0 && delayed is null) return own;
        delta ??= [];
        var shared = connection.FrameSharedScratch ??= new List<WorldOutput.Packet>(delta.Count);
        shared.Clear();
        if (shared.Capacity < delta.Count) shared.Capacity = delta.Count;
        List<WorldObject>? births = null, removals = null;
        Dictionary<uint, List<WorldOutput.Packet>>? beforeCreate = null;
        Dictionary<uint, long>? fenced = null;
        // A local create can beat the area's next step to this gate. Consume only
        // this viewer's copy. The deferred broadcast still serves the other viewers.
        foreach (var birth in frame.Births)
        {
            if (birth.AreaSequence is not { } sequence) continue;
            if (delta.Count != 0 || delayed is not null) (fenced ??= [])[birth.Id] = sequence;
            if (PendingRemoval(player, birth.Id) is { } prior
                && (prior.DirectRemoval != sequence || prior.LocalRemoval?.Through < birth.Sequence))
                Deliver(prior);
        }
        int earlier = delayed?.Count ?? 0;
        for (int i = 0; i < earlier + delta.Count; i++)
        {
            var record = i < earlier ? delayed![i] : delta[i - earlier];
            if (!record.For(player)) continue;
            uint id = record.Entity;
            if (record.Catchup is not null && !connection.CatchupCurrent(id, ref record)) continue;
            if (record.InitialPresentation && connection.InitialPresented(id, record.CreateSequence)) continue;
            // An unsent snapshot cannot overwrite a newer direct birth. Its held
            // presentations carry its sequence and are filtered by TakeAreaRecord.
            if (record.Kind == AreaDelta.Kind.Create && connection.SkipAreaCreate(record))
            {
                // An equal predictive copy can satisfy a birth admitted during its write.
                if (connection.FrameCreateOf(id) == record.CreateSequence
                    && connection.FrameViewerOf(id) == record.ViewerSequence)
                    connection.WorldOutput.PrepareAreaCreate(record, ref births, ref removals);
                else
                    connection.WorldOutput.RetireSkippedAreaCreate(id, record.CreateSequence, record.ViewerSequence);
                continue;
            }
            bool afterLocalCreate = false;
            if (fenced is not null && fenced.TryGetValue(id, out long birth))
            {
                if (record.Kind == AreaDelta.Kind.Create && record.CreateSequence <= birth) continue;
                // A successor delayed behind a local create needs its own birth fence too.
                if (record.Kind is AreaDelta.Kind.Create or AreaDelta.Kind.Hide
                    || record.Kind == AreaDelta.Kind.World
                        && (record.CreateSequence > birth || record.Order.CompareTo(WorldOrder.Last) < 0)
                    || record.Kind == AreaDelta.Kind.Remove && (record.DirectRemoval > birth
                        || record.DirectRemoval == birth && connection.FrameCreateOf(id) == birth))
                {
                    (connection.DeferredAreaRecords ??= []).Add(record);
                    continue;
                }
                // End-phase ties follow our create in this same write. Make the
                // identity available to this record without publishing it early.
                afterLocalCreate = record.Kind == AreaDelta.Kind.World && record.CreateSequence == birth;
            }
            Deliver(record, afterLocalCreate);
            if (i < earlier && record.Kind == AreaDelta.Kind.Create)
                (fenced ??= [])[id] = record.CreateSequence;
        }

        void Deliver(AreaDelta.Record record, bool afterLocalCreate = false)
        {
            if (record.Kind == AreaDelta.Kind.Create
                && PendingRemoval(player, record.Entity) is { } old && old.DirectRemoval != record.CreateSequence)
                Deliver(old);
            if (record.LocalRemoval is not null && record.ViewerSequence != connection.FrameViewerOf(record.Entity))
                return;
            bool beforeLocalCreate = false;
            if (record.Kind == AreaDelta.Kind.Remove
                && !connection.WorldOutput.PrepareAreaRemoval(record, connection.FrameCreateOf(record.Entity),
                    ref removals, out beforeLocalCreate)) return;
            bool visible = connection.TakeAreaRecord(record, afterLocalCreate);
            if (record.LocalRemoval is { } local) local.Consumed = true;
            if (!visible || !connection.TakeHitRecord(record, shared)) return;
            if (record.Kind == AreaDelta.Kind.Create)
                connection.WorldOutput.PrepareAreaCreate(record, ref births, ref removals);
            // Local packets win equal-order ties in the merge below. Splice the entire
            // end phase of the old lifetime ahead of its local successor, including destroy.
            var end = shared;
            if (beforeLocalCreate)
            {
                end = [];
                (beforeCreate ??= [])[record.Entity] = end;
            }
            if (record.FinalUpdates is { } updates)
                foreach (var update in updates)
                    (update.Order.Key == WorldOrder.Last.Key ? end : shared).Add(update);
            end.Add(new(record.Bytes, record.Log, record.Order,
                IsWorld: record.Kind != AreaDelta.Kind.Message, SharedView: true));
        }
        if (births is not null)
            frame = frame with { Births = [.. frame.Births, .. births] };
        if (removals is not null)
            frame = frame with { Removals = [.. frame.Removals, .. removals] };
        if (beforeCreate is not null)
        {
            var ordered = new List<WorldOutput.Packet>(own.Count + beforeCreate.Count);
            foreach (var packet in own)
            {
                if (packet.Creates is { } birth && beforeCreate.TryGetValue(birth.Id, out var terminal))
                    ordered.AddRange(terminal);
                ordered.Add(packet);
            }
            own = ordered;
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
            var records = FrameRecords(player, ref frame, delta);
            long tickReadAt = 0;
            DeferredPong? pendingPong = player.Connection.Inbox is { } inbox && wire.Hnc is { } hnc
                && inbox.TryTakeFramePongCount(Stopwatch.GetTimestamp(), FrameMs, out ushort delayMs, out int tickCount, out tickReadAt)
                ? new DeferredPong(hnc, inbox, delayMs, tickCount)
                : null;
            byte[]? probe = TakePendingLockstepProbe(player);
            if (records.Count == 0 && probe is null)
            {
                // A hidden object needs no second wire removal, but its lifetime still ends.
                FrameWritten(player.Connection, frame, frameEnded: false);
                if (pendingPong is { } p)
                {
                    committed = true;
                    await SendPong(wire.Stream, wire.Ciphers, p.Hnc, p.Inbox, p.ServerDelayMs, p.TickCount);
                    if (tickReadAt != 0) player.Connection.Performance.Elapsed(LatencyPhase.PongWait, tickReadAt);
                }
                return;
            }
            committed = true;
            var packets = player.Connection.FramePacketsScratch
                ??= new List<(byte[], string?, WorldOutput.Packet?)>(records.Count + 5);
            packets.Clear();
            if (packets.Capacity < records.Count + 5) packets.Capacity = records.Count + 5;
            int pausedPreloadBytes = 0;
            AppendUnseenObjectPreloads(player, records, packets, ref pausedPreloadBytes, monsterCreates);
            packets.Add((InstanceProtocol.FrameLength(0), "0x02b8 frame length 0 ms (paused)", null));
            for (int i = 0; i < records.Count; i++)
            {
                var packet = records[i];
                packets.Add((packet.Bytes, packet.Log, packet));
            }
            if (probe is not null)
                packets.Add((probe, null, null));
            packets.Add((FrameEndPacket, null, null));
            packets.Add((InstanceProtocol.FrameLength(FrameMs), null, null));
            // As in EndWorldFrame: the probe is armed when this paused frame takes it into its WritePackets call.
            if (probe is not null) Volatile.Write(ref player.Connection.LockstepProbeSentAt, Stopwatch.GetTimestamp());
            await WritePackets(wire.Remote, wire.Stream, wire.Ciphers, packets, pendingPong);
            if (tickReadAt != 0) player.Connection.Performance.Elapsed(LatencyPhase.PongWait, tickReadAt);
            FrameWritten(player.Connection, frame);
        }
        catch { if (committed) FailWorldOutput(player); throw; }
        finally
        {
            player.Connection.FramePacketsScratch?.Clear();
            player.Connection.FrameSharedScratch?.Clear();
            gate.Release();
        }
    }

    // Predictive clients do not use Lockstep 0x02b8/0x02b7 framing: send paused stat/skill/buff/life records directly.
    internal static async Task SendPausedDelta(Player player, IReadOnlyList<AreaDelta.Record>? delta,
        IReadOnlySet<uint>? monsterCreates)
    {
        var wire = player.Connection.Session;
        var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
        await gate.WaitAsync();
        bool committed = false;
        try
        {
            if (player.Closed || player.Connection.WorldOutput.Closed
                || !player.Paused || !player.Connection.WorldOutput.Started) return;
            var frame = player.Connection.WorldOutput.TakeFrame();
            var records = FrameRecords(player, ref frame, delta);
            if (records.Count == 0)
            {
                FrameWritten(player.Connection, frame, frameEnded: false);
                return;
            }
            committed = true;
            var packets = new List<(byte[], string?, WorldOutput.Packet?)>(records.Count + 2);
            int pausedPreloadBytes = 0;
            AppendUnseenObjectPreloads(player, records, packets, ref pausedPreloadBytes, monsterCreates);
            foreach (var packet in records) packets.Add((packet.Bytes, packet.Log, packet));
            await WritePackets(wire.Remote, wire.Stream, wire.Ciphers, packets);
            FrameWritten(player.Connection, frame, frameEnded: false);
        }
        catch { if (committed) FailWorldOutput(player); throw; }
        finally
        {
            player.Connection.FramePacketsScratch?.Clear();
            player.Connection.FrameSharedScratch?.Clear();
            gate.Release();
        }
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
        finally
        {
            player.Connection.FramePacketsScratch?.Clear();
            player.Connection.FrameSharedScratch?.Clear();
            gate.Release();
        }
    }

    static void FailWorldOutput(Player player)
    {
        player.Connection.CloseReason ??= "World output failed; its cipher stream cannot be retried";
        player.Closed = true;
        player.Connection.Disconnect();
    }
}

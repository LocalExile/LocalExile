using System.Buffers.Binary;
using System.Net.Sockets;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Producers retain packet boundaries while committing a multi-object projection at the send gate.
    // Presentation is already committed data; stateful actions must await the target before entering this scope.
    internal sealed class WorldRecordBuilder(Player player, WorldAdmission? admission)
    {
        readonly List<OutputRecord> records = [];
        bool UsesWorld => admission is not null && (player.Connection.LockstepClient || InAreaFrame(player));
        public int Count => records.Count;
        public byte[] Bytes() => [.. records.SelectMany(r => r.CopyBytes())];
        public void Add(OutputBatch? batch) { if (batch is not null) records.AddRange(batch.Records); }
        public void Immediate(byte[] bytes, string? log = null)
        {
            if (bytes.Length > 0) records.Add(OutputRecord.Immediate(bytes, log));
        }
        public void World(uint id, byte[] bytes, string? log = null)
        {
            if (bytes.Length == 0) return;
            if (!UsesWorld) { Immediate(bytes, log); return; }
            var target = player.Connection.WorldOutput.PublishedObject(id);
            records.Add(OutputRecord.World(target, RecordOrder(bytes, id), bytes, log));
        }
        public void Presentation(uint id, byte[] bytes, string? log = null)
        {
            if (bytes.Length == 0) return;
            if (!UsesWorld) { Immediate(bytes, log); return; }
            var target = player.Connection.WorldOutput.PublishedObject(id);
            records.Add(target.IsReady ? OutputRecord.World(target, RecordOrder(bytes, id), bytes, log)
                : OutputRecord.AfterBirth(target, RecordOrder(bytes, id), bytes, log));
        }
        public void Create(uint id, byte[] bytes, string? log = null)
        {
            if (!UsesWorld) { Immediate(bytes, log); return; }
            var target = admission!.NewObject(id);
            bytes = bytes.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), 0);
            records.Add(OutputRecord.Create(target, bytes, log));
        }
        public void Remove(uint id, string? log = null)
        {
            var bytes = InstanceProtocol.RemoveObject(id);
            if (!UsesWorld) { Immediate(bytes, log); return; }
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
            records.Add(OutputRecord.Remove(player.Connection.WorldOutput.PublishedObject(id), WorldOrder.Last, bytes, log));
        }
        public OutputBatch Build() => records.Count == 0 ? OutputBatch.Empty : UsesWorld ? new([.. records])
            : new(OutputRecord.Immediate([.. records.SelectMany(r => r.CopyBytes())]));
    }

    public static Task<bool> SendWorldCreate(IPlayer player, uint id, byte[] bytes, string? log = null) =>
        SendWorldCreate(PlayerOf(player), id, () => bytes, log);

    public static Task SendWorldRecord(IPlayer modPlayer, uint id, byte[] bytes, string? log = null)
    {
        var player = PlayerOf(modPlayer);
        return SendWorldRecord(player, id, bytes, log);
    }

    /// <summary>Sends a private world-group record about <paramref name="player"/> (such as <c>0x02bc</c> player
    /// experience or guard cooldown) into the area's frame delta strictly for <paramref name="player"/> when frames are
    /// running, falling back to a direct send otherwise. Keeps party peers isolated while avoiding mid-frame writes.</summary>
    public static Task SendOwnWorldRecord(Player player, byte[] bytes, string? log, Func<byte[]?>? atGate = null)
    {
        if (InAreaFrame(player))
        {
            if (atGate is not null) bytes = atGate() ?? [];
            if (bytes.Length == 0) return Task.CompletedTask;
            Program.ToArea(player, bytes, log, only: player);
            return Task.CompletedTask;
        }
        return Send(player, bytes, log, atGate: atGate);
    }

    /// <summary>S→C 0x2c8 to the player's client (InstanceProtocol.ActionData) as a world record of the object: data for the
    /// action the object runs, matched by its action type, skill id, sequence and sub-id.</summary>
    public static Task SendActionData(Player player, uint id, ushort actionType, ushort skillId, ushort sequence, byte subId,
        ReadOnlySpan<byte> payload, string? log = null) =>
        SendWorldRecord(player, id, InstanceProtocol.ActionData(id, actionType, skillId, sequence, subId, payload), log);

    /// <summary>S→C 0x2bc to the object's Actor (InstanceEntities.ActorCurrentAction) as a world record: the action it runs
    /// now, replacing the client's current one. <paramref name="actorIndex"/> is the Actor's index in the object's components.</summary>
    public static Task SendCurrentAction(Player player, uint id, byte actorIndex, ActorAction action, string? log = null) =>
        SendWorldRecord(player, id, InstanceEntities.ActorCurrentAction(id, actorIndex, action), log);

    public static Task SendWorldRemoval(IPlayer modPlayer, uint id, string? log = null)
    {
        var player = PlayerOf(modPlayer);
        return SendWorldRemoval(player, id, log);
    }

    public static async Task SendWorldReceipt(Player player, PlayerMinions.Output output)
    {
        if (output.CreatesObject)
            await SendWorldCreate(player, output.WorldId!.Value, output.Packet, output.Log);
        else if (output.RemovesObject)
            await SendWorldRemoval(player, output.WorldId!.Value, output.Log);
        else if (output.WorldId is { } id)
            await SendWorldRecord(player, id, output.Packet, output.Log);
        else await Send(player, output.Packet, output.Log);
    }

    // In the area's frame, with the connection's frames begun: a world record is the area's (Program.SendRecords puts it in
    // the frame every client of the area is written), whatever the client's network mode.
    static bool InAreaFrame(Player player) => player.Area.Owned && player.Connection.WorldOutput.Started;

    /// <summary>Runs a shared world send across <paramref name="members"/> without duplicating records in framed areas:
    /// when <see cref="Program.ViewOf"/> is null, framed members (<see cref="InAreaFrame"/>) share one <c>Only: null</c>
    /// delta entry via the first live framed member, while unframed members each receive their own send.</summary>
    public static async Task SendToAreaMembers(IEnumerable<Player> members, Func<Player, Task> send)
    {
        bool framedSent = false;
        bool scoped = Program.ViewOf.Value is not null;
        foreach (var member in members)
        {
            if (member.Closed || member.LeavingArea) continue;
            if (!scoped && InAreaFrame(member))
            {
                if (framedSent) continue;
                framedSent = true;
            }
            await send(member);
        }
    }

    /// <summary>Returns <paramref name="preferred"/> if still live in <paramref name="instance"/>, else any other live
    /// player in <paramref name="instance"/>, or null if the instance is empty. Prevents delayed shared world removals
    /// or resets from leaking when the initiating player leaves while guests remain.</summary>
    public static Player? LiveAreaPlayer(Player preferred, InstanceState instance)
    {
        if (!preferred.Closed && !preferred.LeavingArea && ReferenceEquals(preferred.Instance, instance))
            return preferred;
        foreach (var peer in instance.PlayersExcept(0))
            if (!peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance))
                return peer;
        return null;
    }

    // A declared single create; its common header is not inferred from an opaque concatenated send.
    // `awaitBirth` holds the producer until the create is written. A presentation object that no later action depends
    // on (a projectile, an effect) does not need that hold: a lockstep create is written at the next frame end, so each
    // held create stalled its producer's queue for up to a frame.
    public static async Task<bool> SendWorldCreate(Player player, uint id, Func<byte[]?> create,
        string? log = null, Func<bool>? still = null, bool wake = false,  bool awaitBirth = true,
        // Records for the object that may be written with its create and read after it (a monster's wake and its rarity
        // glow): each waits for the birth otherwise, which on a lockstep client is a frame per object. An area's rare and
        // magic monsters alone held the entry's population for 3.2 s that way (live 2026-11-17).
        Func<IReadOnlyList<byte[]>?>? afterCreation = null)
    {
        if (!player.Connection.LockstepClient && !InAreaFrame(player))
        {
            bool sent = false;
            var viewer = Program.ViewOf.Value;
            await SendImmediate(player, [], log, still, atGate: () =>
            {
                if (create() is not { } bytes) return null;
                sent = true;
                // A copy: the writer encrypts its buffer in place, and a producer that hands in the same array again would
                // send ciphertext as a header (live 2026-11-17: a monster created twice sent 244 bytes of noise whose id
                // read as 0xed68, and the client crashed).
                var created = bytes.ToArray();
                bool wakeInBlob = wake && created.Length >= 19
                    && BinaryPrimitives.ReadUInt16BigEndian(created) == InstanceEntities.CreateObjectId
                    && BinaryPrimitives.ReadUInt16BigEndian(created.AsSpan(16)) > 0;
                if (wakeInBlob) created[18] |= 0x02;
                byte[]? wakeBytes = wake && !wakeInBlob ? InstanceProtocol.EnterWakeZone(id) : null;
                var after = afterCreation?.Invoke();
                if (viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                {
                    player.Area.Objects.RecordDirect(id, created, AreaDelta.Kind.Create, player, log);
                    if (wakeBytes is not null) player.Area.Objects.RecordDirect(id, wakeBytes, AreaDelta.Kind.World, player);
                    if (after is not null)
                        for (int i = 0; i < after.Count; i++)
                            if (after[i] is { Length: > 0 } record)
                                player.Area.Objects.RecordDirect(id, record, AreaDelta.Kind.World, player);
                }
                // The common flight has a create and a glide. Size the wire buffer once without
                // enumerating every byte through SelectMany or changing the retained records.
                int length = created.Length + (wakeBytes?.Length ?? 0);
                if (after is not null)
                    for (int i = 0; i < after.Count; i++) length = checked(length + after[i].Length);
                if (length == created.Length) return created;
                var packet = new byte[length];
                created.CopyTo(packet, 0);
                wakeBytes?.CopyTo(packet, created.Length);
                int offset = created.Length + (wakeBytes?.Length ?? 0);
                if (after is not null)
                    for (int i = 0; i < after.Count; i++)
                    {
                        var record = after[i];
                        record.CopyTo(packet, offset);
                        offset += record.Length;
                    }
                return packet;
            });
            return sent;
        }
        // Reserve before any mutation exposes the actor to concurrent action producers.
        WorldObject? birth = QuestKillCommitOutput is null ? player.Connection.WorldOutput.NewObject(id) : null;
        WorldObject[] reservations = birth is null ? [] : [birth];
        bool admitted = await SendWorldBatch(player, [], admission =>
        {
            if (create() is not { } bytes) return null;
            if (bytes.Length < 18 || BinaryPrimitives.ReadUInt16BigEndian(bytes) != InstanceEntities.CreateObjectId
                || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != id)
                throw new ArgumentException("Expected one create for the declared object.");
            bytes = bytes.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), 0);
            bool wakeInBlob = wake && bytes.Length >= 19 && BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(16)) > 0;
            if (wakeInBlob) bytes[18] |= 0x02;
            birth ??= admission.NewObject(id);
            List<OutputRecord> batch = [OutputRecord.Create(birth, bytes, log)];
            if (wake && !wakeInBlob) batch.Add(OutputRecord.AfterBirth(birth, WorldOrder.First, InstanceProtocol.EnterWakeZone(id)));
            if (afterCreation?.Invoke() is { Count: > 0 } after)
                for (int i = 0; i < after.Count; i++)
                    if (after[i] is { Length: > 0 } record)
                        batch.Add(OutputRecord.AfterBirth(birth, RecordOrder(record, id), record));
            return new([.. batch]);
        }, still, creates: reservations);
        // A producer may only start an action after the create's delimiter. No gameplay lock is held here.
        return admitted && (!awaitBirth || QuestKillCommitOutput is not null || await player.Connection.WorldOutput.AwaitBirths([birth!]));
    }

    public static Task<bool> SendWorldCreate(Player player, uint id, byte[] bytes, string? log = null, Func<bool>? still = null) =>
        SendWorldCreate(player, id, () => bytes, log, still);

    // World output already batches at the frame boundary. Preserve the tick's projection order when it mixes
    // World and immediate records; predictive retains its existing one-write send batch.
    static Task<bool> SendPlayerTickBatch(Player player, Func<Task<bool>> body) => player.Connection.LockstepClient ? body()
            : Program.SendBatched(player, body);

    // The caller declares one complete World record and its target. Opaque sends retain their original path.
    public static Task SendWorldRecord(Player player, uint id, byte[] bytes, string? log, Func<bool>? still = null,
        Func<byte[]?>? atGate = null, string? sync = null) =>
        SendWorldRecord(player, id, bytes, log, still, atGate, sync, owned: false);

    // For a freshly allocated packet buffer the caller will not reuse or retain: the single-record path can hand it
    // to the wire and history without the defensive copy public callers get.
    internal static Task SendFreshWorldRecord(Player player, uint id, byte[] bytes, string? log, Func<bool>? still = null,
        Func<byte[]?>? atGate = null, string? sync = null) =>
        SendWorldRecord(player, id, bytes, log, still, atGate, sync, owned: true);

    static Task SendWorldRecord(Player player, uint id, byte[] bytes, string? log, Func<bool>? still,
        Func<byte[]?>? atGate, string? sync, bool owned)
    {
        if (!player.Connection.LockstepClient && !InAreaFrame(player))
        {
            if (atGate is null && still is null && sync is null
                && Program.TrySendDirectWorldInBatch(player, id, bytes, log) is { } directBatched)
                return directBatched;
            var viewer = Program.ViewOf.Value;
            return Send(player, bytes, log, still, atGate: () =>
            {
                var current = atGate is null ? bytes : atGate();
                if (current is { Length: > 0 } && viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                    player.Area.Objects.RecordDirect(id, current, AreaDelta.Kind.World, player, log);
                return current;
            }, sync);
        }
        if (sync is not null && !player.Connection.Performance.SyncDue(sync, SyncPublishMilliseconds)) return Task.CompletedTask;
        bool inAreaFrame = InAreaFrame(player);
        if (atGate is null && still is null && sync is null && QuestKillCommitOutput is null && PresentVerifyTag.Value is null)
        {
            if (inAreaFrame)
            {
                if (bytes.Length == 0) return Task.CompletedTask;
                ushort opcode = bytes.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : (ushort)0;
                bool isLifePoolUpdate = opcode == InstanceProtocol.LifeUpdateId && bytes.Length >= 21 && bytes[20] == AreaLife.LifePool;
                if (opcode is not (InstanceEntities.CreateObjectId or InstanceProtocol.RemoveObjectId) && !isLifePoolUpdate)
                {
                    var output = player.Connection.WorldOutput;
                    if (player.Closed || player.LeavingArea || output.Closed) return Task.CompletedTask;
                    if (Program.GameLogicOrNull is IWorldAdmissionRules rules && !rules.WorldAdmissionActive) return Task.CompletedTask;
                    if (Program.ProjectileOutputGuard.Value is { } guard && !guard()) return Task.CompletedTask;
                    var framedTarget = output.PublishedObject(id);
                    if (framedTarget.State == WorldObject.BirthState.Retired || framedTarget.RemovalRequested) return Task.CompletedTask;
                    var order = RecordOrder(bytes, id);
                    var delta = player.Area.Delta;
                    var payload = owned ? bytes : (byte[])bytes.Clone();
                    delta.Add(new(id, payload, log, order, AreaDelta.Kind.World,
                        Only: Program.ViewOf.Value ?? delta.ViewerOf(id, player)));
                    return Task.CompletedTask;
                }
            }
            else if ((player.Connection.LockstepFrame is null || bytes.Length < 21
                || (bytes[0] << 8 | bytes[1]) != InstanceProtocol.LifeUpdateId || bytes[20] != AreaLife.LifePool))
            {
                if (Program.TrySendLockstepWorldInBatch(player, id, bytes, log, owned) is { } batched)
                    return batched;
                var readyTarget = player.Connection.WorldOutput.PublishedObject(id);
                if (player.Connection.WorldOutput.IsReady(readyTarget))
                    return Program.SendSingleWorldRecord(player, readyTarget, bytes, log, owned);
            }
        }
        var target = player.Connection.WorldOutput.PublishedObject(id);
        return SendWorldBatch(player, QuestKillCommitOutput is not null && atGate is null ? [] : [target], _ =>
        {
            var current = atGate is null ? bytes : atGate();
            if (current is null || current.Length == 0) return null;
            return new(PresentedRecord(target, current, log));
        }, still);
    }

    public static Task SendWorldRecords(Player player, uint id, Func<byte[][]?> records, string? log = null,
        Func<bool>? still = null, string? sync = null) =>
        SendWorldRecordsResult(player, id, records, log, still, sync);

    /// <remarks>Do not call inside <see cref="Program.SendBatched"/> when not Lockstep or InAreaFrame: deferred batch
    /// callbacks execute after <c>Send</c> returns, so the returned bool reflects only synchronous gate
    /// execution.</remarks>
    internal static Task<bool> SendWorldRecordsResult(Player player, uint id, Func<byte[][]?> records,
        string? log = null, Func<bool>? still = null, string? sync = null) =>
        SendWorldRecordsResult(player, id, records, log, null, still, sync);

    static async Task<bool> SendWorldRecordsResult(Player player, uint id, Func<byte[][]?> records,
        string? log, WorldObject? incarnation, Func<bool>? still, string? sync)
    {
        if (!player.Connection.LockstepClient && !InAreaFrame(player))
        {
            var viewer = Program.ViewOf.Value;
            bool admitted = false;
            await Send(player, [], log, still, atGate: () =>
            {
                if (records() is not { } batch) return null;
                admitted = true;
                if (viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                    foreach (var p in batch)
                        if (p.Length > 0) player.Area.Objects.RecordDirect(id, p, AreaDelta.Kind.World, player, log);
                return [.. batch.SelectMany(p => p)];
            }, sync: sync);
            return admitted;
        }
        if (sync is not null && !player.Connection.Performance.SyncDue(sync, SyncPublishMilliseconds)) return false;
        var target = incarnation ?? player.Connection.WorldOutput.PublishedObject(id);
        return await SendWorldBatch(player, QuestKillCommitOutput is not null ? [] : [target], _ =>
            records() is { } batch
            ? new(batch.Where(p => p.Length > 0).Select(p => PresentedRecord(target, p, log)).ToArray()) : null,
            still);
    }

    // A terminal projection can carry the projectile's final position immediately before its removal.
    // Keep those records separate when the area will publish them to its viewers at the frame boundary,
    // and precede RemoveObject with mid-frame DestroyObject (0x01a8) so client OnDestroy cleanup runs while awake.
    // True when the removal was admitted.
    static Task<bool> SendWorldRecordsEndingInRemoval(Player player, uint id, Func<byte[][]?> records, string? log)
    {
        if (!player.Connection.LockstepClient && !InAreaFrame(player)) return Predictive();

        async Task<bool> Predictive()
        {
            bool sent = false;
            var viewer = Program.ViewOf.Value;
            await Send(player, [], log, atGate: () =>
            {
                if (records() is not { Length: > 0 } batch) return null;
                sent = true;
                var destroy = InstanceProtocol.DestroyObject(id, InstanceProtocol.WorldOrderKey(id), 0x2000);
                if (viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                {
                    foreach (var update in batch[..^1])
                        if (update.Length > 0) player.Area.Objects.RecordDirect(id, update, AreaDelta.Kind.World, player, log);
                    player.Area.Objects.RecordDirect(id, destroy, AreaDelta.Kind.World, player, null);
                    player.Area.Objects.RecordDirect(id, batch[^1], AreaDelta.Kind.Remove, player, log);
                }
                return [.. batch[..^1].SelectMany(record => record), .. destroy, .. batch[^1]];
            });
            return sent;
        }

        var target = player.Connection.WorldOutput.PublishedObject(id);
        return SendWorldBatch(player, [target], _ =>
        {
            if (records() is not { Length: > 0 } batch) return null;
            List<OutputRecord> output = [];
            foreach (var update in batch[..^1])
                if (update.Length > 0) output.Add(PresentedRecord(target, update, log));
            var destroy = InstanceProtocol.DestroyObject(id, InstanceProtocol.WorldOrderKey(id), 0x2000);
            output.Add(PresentedRecord(target, destroy, null));
            var removal = batch[^1].ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(removal.AsSpan(6), uint.MaxValue);
            output.Add(OutputRecord.Remove(target, WorldOrder.Last, removal, log));
            return new([.. output]);
        });
    }

    /// <summary>Emits an in-world destruction pair matching retail: mid-frame <c>0x01a8 DestroyObject</c> (running the
    /// client's <c>OnDestroy</c> cleanup while the object is still awake) followed by end-of-frame <c>0x02bd RemoveObject</c>
    /// at <see cref="InstanceProtocol.WorldOrderEnd"/> in the same frame.</summary>
    public static Task<bool> SendWorldDestroy(Player player, uint id, string? log = null, Func<bool>? still = null,
        ushort checkpoint = 0x2000) =>
        SendWorldDestroy(player, id, log, still, checkpoint, InstanceProtocol.WorldOrderKey(id));

    /// <summary>Destruction pair with an explicit destroy order key: mid-frame <c>0x01a8 DestroyObject</c> followed by
    /// end-of-frame <c>0x02bd RemoveObject</c> in the same frame.</summary>
    public static async Task<bool> SendWorldDestroy(Player player, uint id, string? log, Func<bool>? still,
        ushort checkpoint, uint orderKey)
    {
        byte[] destroy = InstanceProtocol.DestroyObject(id, orderKey, checkpoint);
        byte[] remove = InstanceProtocol.RemoveObject(id, InstanceProtocol.WorldOrderEnd, 0);
        if (!player.Connection.LockstepClient && !InAreaFrame(player))
        {
            bool sent = false;
            var viewer = Program.ViewOf.Value;
            await SendImmediate(player, [], log, still, atGate: () =>
            {
                sent = true;
                if (viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                {
                    player.Area.Objects.RecordDirect(id, destroy, AreaDelta.Kind.World, player, null);
                    player.Area.Objects.RecordDirect(id, remove, AreaDelta.Kind.Remove, player, log);
                }
                return [.. destroy, .. remove];
            });
            return sent;
        }
        var target = player.Connection.WorldOutput.PublishedObject(id);
        bool admitted = await SendWorldBatch(player, QuestKillCommitOutput is not null ? [] : [target], _ =>
            new([
                PresentedRecord(target, destroy, null),
                OutputRecord.Remove(target, WorldOrder.Last, remove, log),
            ]), still);
        if (!admitted) return false;
        if (QuestKillCommitOutput is not null) return true;
        await target.Removed;
        return true;
    }

    public static Task SendWorldRemoval(Player player, uint id, string? log = null, Func<bool>? still = null, Func<byte[]?>? atGate = null) =>
        TrySendWorldRemoval(player, id, log, still, atGate);

    public static Task<bool> TrySendWorldRemoval(Player player, uint id, string? log = null, Func<bool>? still = null, Func<byte[]?>? atGate = null) =>
        RemoveWorldObject(player, id, log, still, atGate, finalUpdate: null);

    static async Task<bool> RemoveWorldObject(Player player, uint id, string? log, Func<bool>? still,
        Func<byte[]?>? atGate, byte[]? finalUpdate, WorldObject? incarnation = null)
    {
        bool admitted;
        if (!player.Connection.LockstepClient && !InAreaFrame(player))
        {
            bool sent = false;
            var viewer = Program.ViewOf.Value;
            await SendImmediate(player, InstanceProtocol.RemoveObject(id), log, still, atGate: () =>
            {
                var current = atGate is null ? InstanceProtocol.RemoveObject(id) : atGate();
                if (current is { Length: > 0 })
                {
                    sent = true;
                    if (viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                        player.Area.Objects.RecordDirect(id, current, AreaDelta.Kind.Remove, player, log);
                    if (finalUpdate is not null) return [.. finalUpdate, .. current];
                }
                return current;
            });
            admitted = sent;
        }
        else
        {
            var target = incarnation ?? player.Connection.WorldOutput.PublishedObject(id);
            admitted = await SendWorldBatch(player, QuestKillCommitOutput is not null ? [] : [target], _ =>
            {
                var bytes = atGate is null ? InstanceProtocol.RemoveObject(id) : atGate();
                if (bytes is null) return null;
                // TryAdmit filters duplicate removals, but cannot infer that an icon belongs to one.
                if (finalUpdate is not null && (target.RemovalRequested || target.State == WorldObject.BirthState.Retired
                    || (incarnation is null && QuestKillCommitOutput?.Removing(target) == true))) return null;
                bytes = bytes.ToArray();
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
                var removal = OutputRecord.Remove(target, WorldOrder.Last, bytes, log);
                return finalUpdate is null ? new(removal) : new(PresentedRecord(target, finalUpdate, null), removal);
            }, still);
            if (admitted && QuestKillCommitOutput is null) await target.Removed;
        }
        // A monster can leave the area without dying here (a minion's body, a wisp, a scripted encounter's removal; the
        // golem and minion queues send theirs through this same call): the map overlay's "X monsters remain" (S→C 0x1a0)
        // counts the living ones again. A corpse that is consumed changes nothing, and the count is only sent when it
        // really differs (MonsterRemaining.cs).
        await SendRemainingMonsters(player);
        return admitted;
    }

    static OutputRecord PresentedRecord(WorldObject target, byte[] bytes, string? log = null) =>
        QuestKillCommitOutput is not null && !target.IsReady
            ? OutputRecord.AfterBirth(target, RecordOrder(bytes, target.Id), bytes, log)
            : OutputRecord.World(target, RecordOrder(bytes, target.Id), bytes, log);

    static WorldOrder RecordOrder(byte[] bytes, uint id)
    {
        if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != id)
            throw new ArgumentException("Expected one record for the declared object.");
        return new(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
            BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
    }

    // Explicit convenience used by producers that already own their connection's transport.
    public static Task<bool> SendWorldRecord(Player player, uint id, Func<byte[]?> record,
        string? log = null, Func<bool>? still = null)
    {
        if (!player.Connection.LockstepClient && !InAreaFrame(player)) return Predictive();
        var target = player.Connection.WorldOutput.PublishedObject(id);
        return SendWorldBatch(player, [target], _ =>
        {
            if (record() is not { } bytes) return null;
            if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != id)
                throw new ArgumentException("Expected one record for the declared object.");
            var order = new WorldOrder(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
                BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
            return new(PresentedRecord(target, bytes, log));
        }, still);
        async Task<bool> Predictive()
        {
            bool sent = false;
            var viewer = Program.ViewOf.Value;
            await SendImmediate(player, [], log, still, atGate: () =>
            {
                var bytes = record();
                sent = bytes is not null;
                if (bytes is { Length: > 0 } && viewer is null && player.Area.Delta.ViewerOf(id, player) is null)
                    player.Area.Objects.RecordDirect(id, bytes, AreaDelta.Kind.World, player, log);
                return bytes;
            });
            return sent;
        }
    }
}

using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;

// The client indexes its queued packages by actor and the complete eight-byte key (0x141e974d0).
// The receipt identity also distinguishes an old callback after a sequence wrap or an object id reuse.
public sealed class QueuedActionHit(GameArea area, uint actor, ushort sequence, byte actionByte, byte index, uint target, WorldOrder order)
{
    internal readonly record struct Key(uint Actor, ushort Sequence, byte ActionByte, byte Index, uint Target);
    internal Key Identity { get; } = new(actor, sequence, actionByte, index, target);
    internal WorldOrder Order => order;
    int state;
    volatile bool deferred;
    ushort queuedFlags;
    byte queuedCode;

    public bool Matches(ushort flags, byte code) => queuedFlags == flags && queuedCode == code;

    public void Queue(ushort flags, byte code, byte angle)
    {
        if ((flags & (InstanceProtocol.ActionHitStun | InstanceProtocol.ActionHitKillingBlow)) != 0)
            throw new ArgumentException("A provisional hit cannot declare stun or death.", nameof(flags));
        if (Interlocked.CompareExchange(ref state, -1, 0) != 0) return;
        queuedFlags = flags;
        queuedCode = code;
        deferred = !area.Owned && area.Driven;
        Post(InstanceProtocol.ActionHit(actor, sequence, target, actionByte, index, flags, kind: 2,
            code: code, angle: angle, orderKey: order.Key, checkpoint: order.Checkpoint));
        Volatile.Write(ref state, 1);
    }

    internal byte[] Result(bool landed) => InstanceProtocol.ActionResultFlag(actor, sequence, target, landed,
        actionByte, index, order.Key, order.Checkpoint);

    public void Resolve(bool landed)
    {
        if (Interlocked.CompareExchange(ref state, 2, 1) == 1) Post(Result(landed));
    }

    void Post(byte[] bytes)
    {
        var record = new AreaDelta.Record(actor, bytes, null, order, AreaDelta.Kind.World) { Hit = this };
        // If release ran off the area thread, its result must not overtake the queued package.
        if (deferred || !area.Owned && area.Driven) Defer(record);
        else area.Delta.Add(record);
    }

    void Defer(AreaDelta.Record record) => area.Defer(world =>
    {
        world.Delta.Add(record);
        deferred = false;
    });
}

public sealed partial class Connection
{
    // Accessed under this connection's send gate. A late joiner never receives a result without its package.
    readonly Dictionary<QueuedActionHit.Key, QueuedActionHit> queuedHits = [];
    readonly Dictionary<uint, HashSet<QueuedActionHit>> hitsByEntity = [];

    void IndexHit(uint entity, QueuedActionHit hit)
    {
        if (!hitsByEntity.TryGetValue(entity, out var hits)) hitsByEntity[entity] = hits = [];
        hits.Add(hit);
    }

    void ForgetHit(QueuedActionHit hit)
    {
        var key = hit.Identity;
        queuedHits.Remove(key);
        Unlink(key.Actor);
        if (key.Target != key.Actor) Unlink(key.Target);

        void Unlink(uint entity)
        {
            if (hitsByEntity.TryGetValue(entity, out var hits) && hits.Remove(hit) && hits.Count == 0)
                hitsByEntity.Remove(entity);
        }
    }

    internal bool TakeHitRecord(AreaDelta.Record record, List<WorldOutput.Packet> packets)
    {
        if (record.Hit is { } hit)
        {
            var key = hit.Identity;
            if (BinaryPrimitives.ReadUInt16BigEndian(record.Bytes) == InstanceProtocol.ActionHitId)
            {
                if (player.LeavingArea || hiddenObjects?.Contains(key.Target) == true) return false;
                if (queuedHits.TryGetValue(key, out var old)) Cancel(old, packets);
                queuedHits.Add(key, hit);
                IndexHit(key.Actor, hit);
                if (key.Actor != key.Target) IndexHit(key.Target, hit);
                return true;
            }
            if (queuedHits.GetValueOrDefault(key) != hit) return false;
            ForgetHit(hit);
            return true;
        }
        if (hitsByEntity.Count != 0 && (record.Kind is AreaDelta.Kind.Hide or AreaDelta.Kind.Remove
            || record.Bytes.Length == 24 && BinaryPrimitives.ReadUInt16BigEndian(record.Bytes) == InstanceProtocol.LifeUpdateId && record.Bytes[20] == AreaLife.LifePool
                && BinaryPrimitives.ReadUInt32BigEndian(record.Bytes.AsSpan(12)) == 0))
        {
            if (hitsByEntity.Remove(record.Entity, out var pending))
                foreach (var receipt in pending) Cancel(receipt, packets);
        }
        return true;
    }

    void Cancel(QueuedActionHit hit, List<WorldOutput.Packet> packets)
    {
        ForgetHit(hit);
        packets.Add(new(hit.Result(false), null, hit.Order));
    }

    internal IEnumerable<QueuedActionHit>? OutstandingHits => queuedHits.Values;
    internal void ClearHits()
    {
        queuedHits.Clear();
        hitsByEntity.Clear();
    }
}

public partial class Program
{
    // Transfer can stop the old area's frame driver. Flush the old view while its wire is still available.
    public static async Task CancelActionHits(Player player)
    {
        var connection = player.Connection;
        var wire = connection.Session;
        if (!wire.Connected) { connection.ClearHits(); return; }
        using var pause = await PauseForDirectSend(wire.Ciphers, wire.Stream, resume: false);
        var gate = SendGates.GetValue(wire.Ciphers, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            if (connection.OutstandingHits is { } outstanding)
                foreach (var hit in outstanding)
                    await WritePacket(wire.Remote, wire.Stream, wire.Ciphers, hit.Result(false), null);
        }
        finally
        {
            connection.ClearHits();
            gate.Release();
        }
    }
}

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
    Dictionary<QueuedActionHit.Key, QueuedActionHit>? queuedHits;

    internal bool TakeHitRecord(AreaDelta.Record record, List<WorldOutput.Packet> packets)
    {
        if (record.Hit is { } hit)
        {
            var key = hit.Identity;
            if (BinaryPrimitives.ReadUInt16BigEndian(record.Bytes) == InstanceProtocol.ActionHitId)
            {
                if (player.LeavingArea || hiddenObjects?.Contains(key.Target) == true) return false;
                queuedHits ??= [];
                if (queuedHits.TryGetValue(key, out var old)) Cancel(old, packets);
                queuedHits.Add(key, hit);
                return true;
            }
            return queuedHits?.GetValueOrDefault(key) == hit && queuedHits.Remove(key);
        }
        if (queuedHits is { Count: > 0 } && (record.Kind is AreaDelta.Kind.Hide or AreaDelta.Kind.Remove
            || record.Bytes.Length == 24 && BinaryPrimitives.ReadUInt16BigEndian(record.Bytes) == InstanceProtocol.LifeUpdateId && record.Bytes[20] == AreaLife.LifePool
                && BinaryPrimitives.ReadUInt32BigEndian(record.Bytes.AsSpan(12)) == 0))
        {
            List<QueuedActionHit>? toCancel = null;
            foreach (var (key, pending) in queuedHits)
                if (key.Actor == record.Entity || key.Target == record.Entity)
                    (toCancel ??= []).Add(pending);
            if (toCancel is not null)
                for (int i = 0; i < toCancel.Count; i++) Cancel(toCancel[i], packets);
        }
        return true;
    }

    void Cancel(QueuedActionHit hit, List<WorldOutput.Packet> packets)
    {
        queuedHits!.Remove(hit.Identity);
        packets.Add(new(hit.Result(false), null, hit.Order));
    }

    internal IEnumerable<QueuedActionHit>? OutstandingHits => queuedHits?.Values;
    internal void ClearHits() => queuedHits?.Clear();
}

public partial class Program
{
    // Transfer can stop the old area's frame driver. Flush the old view while its wire is still available.
    public static async Task CancelActionHits(Player player)
    {
        var connection = player.Connection;
        var wire = connection.Session;
        if (!wire.Connected) { connection.ClearHits(); return; }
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

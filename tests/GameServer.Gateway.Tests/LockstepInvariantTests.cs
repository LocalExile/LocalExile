using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Xunit;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class LockstepInvariantTests
{
    static byte[] WorldPacket(ushort id, uint entity, uint key = 0, ushort checkpoint = 0, int extra = 4)
    {
        var bytes = new byte[12 + extra];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0), id);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2), entity);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), key);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), checkpoint);
        return bytes;
    }

    [Fact]
    public void AreaDelta_joiner_create_does_not_delay_existing_party_member_and_Take_preserves_undue_only_records()
    {
        var layout = new AreaLayout(AreaLayouts.LioneyesWatch, "1_1_town", 64, 64, 32, 32, (_, _) => true, []);
        var m1 = new Player(layout, 1, 1);
        var m2 = new Player(layout, 2, 1);
        var area = new GameArea(1);
        var prev = GameArea.Own(area);
        try
        {
            const uint monsterId = 0x08000042;
            var create = WorldPacket(InstanceEntities.CreateObjectId, monsterId, uint.MaxValue, 0, extra: 8);
            var move = WorldPacket(InstanceProtocol.ActionStartedId, monsterId, 0, 0, extra: 8);
            var privateForM2 = WorldPacket(InstanceProtocol.ActionStartedId, 0x08000099, 0, 0, extra: 8);

            // Joiner m2 receives a replay create for an already-live monster; broadcast move arrives in the same frame.
            area.Delta.Add(monsterId, create, kind: AreaDelta.Kind.Create, only: m2);
            area.Delta.Add(monsterId, move, kind: AreaDelta.Kind.World);
            area.Delta.Add(0x08000099, privateForM2, kind: AreaDelta.Kind.World, only: m2);

            // Only m1 is due on this boundary: m1 MUST receive the move immediately (not held behind m2's create),
            // and m2's Only records MUST be preserved for the next frame when m2 is due.
            var frame1 = area.Delta.Take([m1]);
            Assert.Contains(frame1, r => r.Entity == monsterId && r.Kind == AreaDelta.Kind.World && r.For(m1) && !r.For(m2));
            Assert.DoesNotContain(frame1, r => r.Entity == 0x08000099);

            // Next frame: m2 is due and receives its create + private record, and then its held move.
            var frame2 = area.Delta.Take([m1, m2]);
            Assert.Contains(frame2, r => r.Entity == monsterId && r.Kind == AreaDelta.Kind.Create && r.For(m2));
            Assert.Contains(frame2, r => r.Entity == 0x08000099 && r.For(m2));

            // Departed viewer: RemoveViewer must purge m2's pending Only records and createdFor so later frames neither
            // retain m2 nor keep holding broadcast updates behind an undeliverable create.
            const uint otherMonster = 0x08000043;
            area.Delta.Add(otherMonster, WorldPacket(InstanceEntities.CreateObjectId, otherMonster, uint.MaxValue, 0, extra: 8),
                kind: AreaDelta.Kind.Create, only: m2);
            area.Delta.Add(otherMonster, WorldPacket(InstanceProtocol.ActionStartedId, otherMonster, 0, 0, extra: 8),
                kind: AreaDelta.Kind.World);
            area.Delta.RemoveViewer(m2);
            var afterLeave1 = area.Delta.Take([m1]);
            Assert.DoesNotContain(afterLeave1, r => ReferenceEquals(r.Only, m2));
            Assert.Contains(afterLeave1, r => r.Entity == otherMonster && r.Kind == AreaDelta.Kind.World && r.For(m1));
            var afterLeave2 = area.Delta.Take([m1]);
            Assert.Empty(afterLeave2);
        }
        finally
        {
            GameArea.Own(prev);
        }
    }

    [Fact]
    public async Task ClientInbox_DeferTick_preserves_order_and_waits_for_prior_batches()
    {
        var inbox = new ClientInbox();
        var order = new List<int>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Post a gameplay batch, then defer two ticks behind it.
        inbox.Post([(0x018e, new byte[15])], []);
        inbox.DeferTick(() => { order.Add(1); return Task.CompletedTask; });
        inbox.DeferTick(() =>
        {
            order.Add(2);
            done.TrySetResult();
            return Task.CompletedTask;
        });

        Assert.Empty(order);
        Assert.Equal(ClientInbox.ClearQueue, inbox.NextAckIndex());
        Assert.Equal((ushort)0, inbox.NextAckIndex());

        Assert.True(inbox.TryTake(out _));
        inbox.Handled();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal([1, 2], order);
    }

    [Fact]
    public void ConnectionPerformance_SyncReady_does_not_consume_window_until_SyncPublished()
    {
        var perf = new ConnectionPerformance();
        Assert.True(perf.SyncReady("test-sync", 100));
        // Empty atGate() return -> SyncPublished not called -> still ready immediately.
        Assert.True(perf.SyncReady("test-sync", 100));
        perf.SyncPublished("test-sync");
        Assert.False(perf.SyncReady("test-sync", 100));
    }

    [Fact]
    public void LockstepLatency_window_expires_stale_minimum_and_ignores_lone_lost_probe()
    {
        var latency = new LockstepLatency();
        // A lone lost probe in a partial window must not poison Lowest to 1000 ms.
        latency.Add(LockstepLatency.Lost);
        Assert.True(double.IsNaN(latency.Lowest));

        // Fill window with 20 ms samples, then shift to 80 ms: after 6 samples the old 20 ms minimum expires.
        for (int i = 0; i < 6; i++) latency.Add(20);
        Assert.Equal(20, latency.Lowest, 6);
        for (int i = 0; i < 6; i++) latency.Add(80);
        Assert.Equal(80, latency.Lowest, 6);
    }

    [Fact]
    public void PlayerWalk_StopAt_frame_boundary_does_not_rewind_and_Steps_overload_matches()
    {
        var walk = new PlayerWalk(100, 100, speed: 37, width: 512, height: 512);
        walk.Order(150, 100, 0);

        // Zero-alloc overload must match allocating Steps(from, to) exactly.
        var alloc = walk.Steps(0, 0.200);
        var scratch = new List<(double At, (int X, int Y) Cell)>();
        walk.Steps(0, 0.200, scratch);
        Assert.Equal(alloc, scratch);

        // StopAt at a mid-step timestamp (< 0.5 fractional progress into next step) must never rewind position.
        double midStep = alloc[2].At + 0.005;
        var posBefore = walk.Position(midStep);
        walk.StopAt(midStep);
        Assert.Equal(posBefore, walk.Position(midStep));
        Assert.Equal(posBefore, walk.Position(midStep + 1.0));
    }
}

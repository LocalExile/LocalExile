using System.Buffers.Binary;
using System.Diagnostics;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class GatewayAreaHardeningTests
{
    [Fact]
    public void Area_lifecycle_hardening_guards_coop_pause_replays_snapshots_and_cleans_entity_indices()
    {
        // 1. AreaBuffs per-entity index, ClearTag binary-compat API, RowChanges.Revision notifications, and AreaStats removal.
        var area = new GameArea(1);
        const uint entity = 0x04000077;
        area.Step(1, 1.0);
        var observer = area.Buffs.ObserveRows(entity);
        long rev0 = observer.Revision;

        area.Buffs.Set(entity, new Buff(Lifetap.BuffRow, entity, U68: Buff.Seconds(4.0), Tag: 42));
        area.Buffs.Publish();
        Assert.True(area.Buffs.HasRow(entity, Lifetap.BuffRow));
        long revAfterSet = observer.Revision;
        Assert.True(revAfterSet > rev0);

        area.Buffs.ClearTag(entity, 42);
        area.Buffs.Publish();
        Assert.False(area.Buffs.HasRow(entity, Lifetap.BuffRow));
        Assert.True(observer.Revision > revAfterSet);

        area.Buffs.Set(entity, new Buff(Lifetap.BuffRow, entity, U68: Buff.Seconds(4.0)));
        area.Buffs.Publish();
        area.Stats.Set(entity, Stat.BaseMaximumLife, 250);
        area.Stats.Publish();
        Assert.True(area.Stats.HasWritten(entity));
        Assert.Equal(250, area.Stats.WrittenValue(entity, Stat.BaseMaximumLife));

        area.Buffs.Removed(entity);
        area.Stats.Removed(entity);
        Assert.False(area.Buffs.HasRow(entity, Lifetap.BuffRow));
        Assert.False(area.Stats.HasWritten(entity));
        Assert.Equal(0, area.Stats.WrittenValue(entity, Stat.BaseMaximumLife));

        // 2. Co-op pause guard: 1 of 2 framed members paused must not pause the area; both paused does.
        var frames = new AreaFrames(() => Stopwatch.StartNew());
        var p1 = new Player(new(1, "coop-pause-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000101 };
        var p2 = new Player(new(1, "coop-pause-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000102 };
        frames.AddFramedMemberForTest(p1);
        frames.AddFramedMemberForTest(p2);

        p1.Clock.Stop();
        p2.Clock.Start();
        Assert.True(p1.Paused);
        Assert.False(p2.Paused);
        Assert.False(frames.IsPaused());

        p2.Clock.Stop();
        Assert.True(frames.IsPaused());

        p1.Clock.Start();
        Assert.False(frames.IsPaused());

        // 3. Late-joiner object snapshot replay (Create + Life + direct Buff + direct Stats).
        var replayArea = new GameArea(1);
        var host = new Player(new(1, "replay-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000201 };
        var lateJoiner = new Player(new(1, "replay-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000202 };
        const uint objId = 0x04000099;
        var createBytes = InstanceEntities.CreateObject(objId, 77, [0, 0]);
        var lifeBytes = InstanceProtocol.LifeUpdate(objId, current: 321, pool: 0);
        var buffBytes = InstanceEntities.AddBuff(objId, 9, Lifetap.BuffRow, objId, u68: Buff.Seconds(5));
        var statsBytes = InstanceEntities.StatsUpdate(objId, [(Stat.BaseMaximumLife, 777)]);

        replayArea.Objects.RecordDirect(objId, createBytes, AreaDelta.Kind.Create, host);
        replayArea.Objects.RecordDirect(objId, lifeBytes, AreaDelta.Kind.World, host);
        replayArea.Objects.RecordDirect(objId, buffBytes, AreaDelta.Kind.World, host);
        replayArea.Objects.RecordDirect(objId, statsBytes, AreaDelta.Kind.World, host);

        replayArea.Objects.Join(host);
        Assert.Empty(replayArea.Delta.Take());

        replayArea.Objects.Join(lateJoiner);
        var replayed = replayArea.Delta.Take().Concat(replayArea.Delta.Take()).ToArray();
        Assert.All(replayed, r => Assert.Same(lateJoiner, r.Only));
        Assert.Contains(replayed, r => r.Kind == AreaDelta.Kind.Create);
        Assert.Contains(replayed, r => BinaryPrimitives.ReadUInt16BigEndian(r.Bytes) == InstanceProtocol.LifeUpdateId);
        Assert.Contains(replayed, r => BinaryPrimitives.ReadUInt16BigEndian(r.Bytes) == InstanceEntities.AddBuffId);
        Assert.Contains(replayed, r => BinaryPrimitives.ReadUInt16BigEndian(r.Bytes) == InstanceEntities.StatsUpdateId);
    }
}

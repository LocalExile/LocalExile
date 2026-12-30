using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>Focused unit tests for Core Perf Wave 2 idle-retention release and hot-path helpers.</summary>
public sealed class Wave2PerfRetentionAndHotpathTests
{
    static Player CreateTestPlayer(uint ticket)
    {
        var layout = new AreaLayout(0x235c, "TestArea", 64, 64, 10, 10, static (_, _) => true, []);
        return new Player(layout, ticket, 1u);
    }

    [Fact]
    public void AreaDeltaAndObjectRecords_ReleasePlayerAndTrimIdle_PreserveSharedObjects()
    {
        var area = new GameArea(1ul);
        var player = CreateTestPlayer(1);
        byte[] sharedCreate = new byte[18];
        BinaryPrimitives.WriteUInt16BigEndian(sharedCreate.AsSpan(0, 2), InstanceEntities.CreateObjectId);
        BinaryPrimitives.WriteUInt32BigEndian(sharedCreate.AsSpan(12, 4), 0x12345678u);
        BinaryPrimitives.WriteUInt16BigEndian(sharedCreate.AsSpan(16, 2), 0);

        area.Objects.RecordDirect(0x1002, sharedCreate, AreaDelta.Kind.Create, player);
        area.Objects.RecordOwner(0x1002, player, 1);

        area.Objects.ReleasePlayer(player);
        area.Delta.ReleasePlayer(player);
        area.TrimIdle();

        // Shared object replay must remain intact for a newly entering player after idle trim.
        var creates = area.Objects.SnapshotCreates();
        Assert.Contains(creates, c => c.Id == 0x1002u && c.TypeHash == 0x12345678u);
    }

    [Fact]
    public void RuleAilments_IdleReflectsActiveAndShownCountsWithoutLock()
    {
        var ailments = new RuleAilments();
        Assert.True(ailments.Idle);

        var changes = ailments.Present(1.0);
        Assert.Empty(changes);
        Assert.True(ailments.Idle);
    }
}

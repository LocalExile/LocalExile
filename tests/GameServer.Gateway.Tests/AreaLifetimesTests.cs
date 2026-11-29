using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class AreaLifetimesTests
{
    [Fact]
    public void A_stationary_zone_tracks_walkers_added_and_removed_between_movement_passes()
    {
        var grid = new AreaGrid();
        var zones = new AreaZones(grid);
        var entered = new List<EntityId>();
        var left = new List<EntityId>();
        var id = new EntityId(42);
        var zone = zones.Add(new Zone
        {
            At = (100, 100), Radius = () => 10, Reach = _ => 0,
            Entered = entered.Add, Left = left.Add,
        });
        zones.Update(moved: false);
        Assert.Empty(zone.Inside);

        // MonsterTable registers a new walker before the movement pass sees it at the same position.
        Assert.True(grid.Set(id, (104, 100)));
        Assert.False(grid.Set(id, (104, 100)));
        Assert.False(grid.EndPass());
        zones.Update(moved: false);
        Assert.True(zone.Contains(id));
        Assert.Equal(id, Assert.Single(entered));

        zones.Update(moved: false);
        Assert.Single(entered);
        Assert.Empty(left);

        Assert.True(grid.Remove(id));
        Assert.False(grid.EndPass());
        zones.Update(moved: false);
        Assert.Empty(zone.Inside);
        Assert.Equal(id, Assert.Single(left));
    }

    [Fact]
    public void Timed_buff_refresh_preserves_remaining_time_and_expiry_removes_only_its_current_instance()
    {
        var area = new GameArea(1);
        var viewer = new Player(new(1, "buff-test", 100, 100, 0, 0, null, []), 1, 1);
        const uint entity = 420;
        const ushort timedRow = 336, untimedRow = 337;
        var first = new Buff(timedRow, U68: Buff.Seconds(2), F6c: 2);
        var refreshed = first with { U68 = Buff.Seconds(4) };

        area.Step(1, 0);
        ushort original = area.Buffs.Next;
        area.Buffs.Set(entity, first);
        area.Buffs.Set(entity, new(untimedRow));
        area.Buffs.Publish();
        Assert.Equal(2, area.Delta.Take().Count);

        area.Step(2, .5);
        ushort replacement = area.Buffs.Next;
        area.Buffs.Set(entity, refreshed);
        area.Buffs.Publish();
        var changes = area.Delta.Take();
        Assert.Equal(InstanceEntities.RemoveBuff(entity, original), changes[0].Bytes);
        Assert.Equal(refreshed.Add(entity, replacement), changes[1].Bytes);

        area.Step(3, 1.5);
        area.Buffs.Publish();
        Assert.Empty(area.Delta.Take());
        Assert.NotNull(area.Buffs.Find(entity, replacement));

        area.Buffs.Join(viewer);
        var remaining = refreshed with { U68 = Buff.Seconds(2) };
        Assert.Contains(area.Delta.Take(), record => ReferenceEquals(record.Only, viewer)
            && record.Bytes.SequenceEqual(remaining.Add(entity, replacement)));

        area.Step(4, 2.5);
        area.Buffs.Publish();
        Assert.Equal(InstanceEntities.RemoveBuff(entity, replacement), Assert.Single(area.Delta.Take()).Bytes);
        Assert.False(area.Buffs.Has(entity, timedRow));
        Assert.True(area.Buffs.Has(entity, untimedRow));

        area.Step(5, 3);
        area.Buffs.Publish();
        Assert.Empty(area.Delta.Take());
    }

    [Fact]
    public void Same_duration_timed_buff_refresh_replaces_instance_and_extends_expiry()
    {
        var area = new GameArea(1);
        const uint entity = 420;
        var lifetap = new Buff(Lifetap.BuffRow, entity, U68: Buff.Seconds(4));

        area.Step(1, 0);
        ushort first = area.Buffs.Next;
        area.Buffs.Set(entity, lifetap);
        area.Buffs.Publish();
        Assert.Equal(lifetap.Add(entity, first), Assert.Single(area.Delta.Take()).Bytes);

        // Refreshing with the same 4.0 s duration must replace the instance and extend the expiry deadline.
        area.Step(2, 2.5);
        ushort second = area.Buffs.Next;
        area.Buffs.Set(entity, lifetap);
        area.Buffs.Publish();
        var refreshed = area.Delta.Take();
        Assert.Equal(2, refreshed.Count);
        Assert.Equal(InstanceEntities.RemoveBuff(entity, first), refreshed[0].Bytes);
        Assert.Equal(lifetap.Add(entity, second), refreshed[1].Bytes);

        // Original 4.0 s deadline must NOT remove the refreshed buff.
        area.Step(3, 4.5);
        area.Buffs.Publish();
        Assert.Empty(area.Delta.Take());
        Assert.True(area.Buffs.Has(entity, Lifetap.BuffRow, entity));

        // Extended deadline (2.5 + 4.0 = 6.5 s) removes only the refreshed instance cleanly.
        area.Step(4, 6.6);
        area.Buffs.Publish();
        Assert.Equal(InstanceEntities.RemoveBuff(entity, second), Assert.Single(area.Delta.Take()).Bytes);
        Assert.False(area.Buffs.Has(entity, Lifetap.BuffRow, entity));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_shared_pet_replays_its_latest_components_until_removed(bool direct)
    {
        var area = new GameArea(1);
        var firstViewer = new Player(new(1, "hideout-test", 100, 100, 0, 0, null, []), 1, 1);
        var rejoiningViewer = new Player(new(1, "hideout-test", 100, 100, 0, 0, null, []), 1, 1);
        const uint id = 0x04000001;
        void Write(byte[] bytes, AreaDelta.Kind kind)
        {
            if (direct) area.Objects.RecordDirect(id, bytes, kind, firstViewer);
            else
            {
                area.Delta.Add(id, bytes, kind: kind);
                area.Delta.Take();
            }
        }

        Write(InstanceEntities.CreateObject(id, 42, [0, 0]), AreaDelta.Kind.Create);
        Write(InstanceEntities.ComponentUpdate(id, 3, [1]), AreaDelta.Kind.World);
        var other = InstanceEntities.ComponentUpdate(id, 5, [2]);
        var latest = InstanceEntities.ComponentUpdate(id, 3, [4]);
        Write(other, AreaDelta.Kind.World);
        Write(latest, AreaDelta.Kind.World);

        area.Objects.Join(rejoiningViewer);
        var replay = area.Delta.Take().Concat(area.Delta.Take()).ToArray();
        Assert.All(replay, record => Assert.Same(rejoiningViewer, record.Only));
        Assert.Single(replay, record => record.Kind == AreaDelta.Kind.Create);
        Assert.Equal(new[] { latest, other }, replay.Where(r => r.Kind == AreaDelta.Kind.World).Select(r => r.Bytes));

        area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id));
        var moved = Assert.Single(area.Delta.Take());
        Assert.Null(moved.Only);
        Assert.True(moved.For(firstViewer));
        Assert.True(moved.For(rejoiningViewer));

        var removed = InstanceProtocol.RemoveObject(id);
        area.Delta.RemoveSharedObject(id, removed);
        var record = Assert.Single(area.Delta.Take());
        Assert.Equal(AreaDelta.Kind.Remove, record.Kind);
        Assert.True(record.For(firstViewer));
        Assert.True(record.For(rejoiningViewer));
        Assert.False(area.Objects.Has(id));

        area.Objects.Join(rejoiningViewer);
        Assert.Empty(area.Delta.Take());
    }

    [Fact]
    public void AreaDelta_normalizes_create_and_remove_wire_order_and_discards_stale_departure_delta()
    {
        var area = new GameArea(1);
        var departing = new Player(new(1, "hideout-test", 100, 100, 0, 0, null, []), 1, 1);
        var returning = new Player(new(1, "hideout-test", 100, 100, 0, 0, null, []), 2, 1);
        const uint stashId = 0x04000010, npcId = 0x04000011, petId = 0x04000012;

        // Caller creates with default headerU32=0: AreaDelta stamps 0xffffffff/0000 on its copy without mutating caller bytes.
        var rawStashCreate = InstanceEntities.CreateObject(stashId, 100, [0, 0]);
        area.Delta.Add(stashId, rawStashCreate, kind: AreaDelta.Kind.Create);
        area.Delta.Add(stashId, InstanceProtocol.EnterWakeZone(stashId));
        Assert.Equal(0u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(rawStashCreate.AsSpan(6)));

        // Drain the two frames (create in frame 1, held wake in frame 2).
        var frame1 = area.Delta.Take();
        var stashCreate = Assert.Single(frame1);
        Assert.Equal(WorldOrder.Last, stashCreate.Order);
        Assert.Equal(uint.MaxValue, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(stashCreate.Bytes.AsSpan(6)));
        Assert.Single(area.Delta.Take());

        // Private NPC owned by departing player, plus shared pet.
        area.Delta.Add(npcId, InstanceEntities.CreateObject(npcId, 101, [0, 0]), kind: AreaDelta.Kind.Create, only: departing);
        area.Delta.Add(petId, InstanceEntities.CreateObject(petId, 102, [0, 0]), kind: AreaDelta.Kind.Create);
        Assert.Same(departing, area.Delta.ViewerOf(npcId, departing));
        area.Delta.Take();

        // Departing solo player leaves: departure removals queue into Area.Delta (remove gets 0xffffffff key) and Area.Objects drops the pet.
        area.Delta.Add(departing.Id, InstanceProtocol.RemoveObject(departing.Id), kind: AreaDelta.Kind.Remove, except: departing);
        area.Delta.RemoveSharedObject(petId, InstanceProtocol.RemoveObject(petId));
        Assert.False(area.Objects.Has(petId));
        Assert.True(area.Objects.Has(stashId));

        // When the last player leaves and the area driver stops, stale departure records are discarded and departed viewers pruned.
        area.Delta.DiscardPending();
        area.Delta.RemoveViewer(departing);
        Assert.Null(area.Delta.ViewerOf(npcId, departing));
        Assert.Empty(area.Delta.Take());

        // Returning player joins the still-live hideout: receives only durable hideout objects (stash), no stale departure removes.
        area.Objects.Join(returning);
        var replay = area.Delta.Take().Concat(area.Delta.Take()).ToArray();
        Assert.All(replay, r =>
        {
            Assert.Same(returning, r.Only);
            Assert.Equal(stashId, r.Entity);
        });
        Assert.Contains(replay, r => r.Kind == AreaDelta.Kind.Create && r.Order == WorldOrder.Last);
    }
}

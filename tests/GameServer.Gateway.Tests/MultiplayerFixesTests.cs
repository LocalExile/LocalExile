using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using Xunit;
using MonsterRarity = GameServer.Core.Protocol.Instance.MonsterRarity;

namespace GameServer.Gateway.Tests;

public sealed class MultiplayerFixesTests
{
    [Fact]
    public void AreaTransitionCatalog_falls_back_unregistered_AreaTransitionMapMarker_types()
    {
        AreaTransitionCatalog.LoadGameData();
        List<string> notes = [];
        ushort springs = AreaTransitionCatalog.HashOf("MapWorldsSprings")!.Value;
        var transitions = AreaTransitionCatalog.For(springs, "MapWorldsSprings", 576769217u, notes);

        Assert.NotEmpty(transitions);
        Assert.DoesNotContain(transitions, t =>
            t.Transition.Type.StartsWith("Metadata/MiscellaneousObjects/AreaTransitionMapMarker", StringComparison.Ordinal));

        notes.Clear();
        var connections = new List<AreaTransitionCatalog.AtlasConnection>
        {
            new(0, "1_1_town", 0x235c),
        };
        var exits = new List<PlacedExit>
        {
            new(new PlacedTileObject("Metadata/MiscellaneousObjects/AreaTransitionMapMarker", "marker.ao", 10, 20, 0, 0),
                ExitKind.Entrance, 0, true, null, null, null, "test"),
            new(new PlacedTileObject("Metadata/MiscellaneousObjects/AreaTransitionMapMarkerSmall", "small.ao", 30, 40, 0, 0),
                ExitKind.Teleport, 1, true, "%areaname%", (50, 60), null, "test"),
        };

        var built = AreaTransitionCatalog.FromExits("test_area", 0x1234, connections, exits, notes);
        Assert.Equal(2, built.Count);
        Assert.All(built, t => Assert.Equal(AreaTransitionObject.MetadataPath, t.Type));
        Assert.Equal(2, notes.Count(n => n.Contains("layout marker not registered by the client", StringComparison.Ordinal)));
    }

    [Fact]
    public void Peer_PlanMonsterAi_skips_owners_allied_minions()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        using var ownerWire = new PartyFollowerTests.Wire();
        using var peerWire = new PartyFollowerTests.Wire();
        var instance = new InstanceState();
        var owner = runtime.PlayerOf(instance, ownerWire, "Owner", peer: 0x20000010);
        var peer = runtime.PlayerOf(instance, peerWire, "Peer", peer: 0x20000011);

        owner.AiEnabled = true;
        peer.AiEnabled = true;

        // Owner's Elemental Relic-style minion (AlliedMinion + OwnerId = owner.Id, not an OwnedFighter).
        const uint relicId = 0x3051;
        var relic = new SpawnedMonster("ElementalRelic", owner.NewMonsterWalk(relicId, 104, 100, 38, 1, false), 150, 2, 1000)
        {
            Hostile = false,
            Aggro = true,
            AlliedMinion = true,
            OwnerId = owner.Id,
            Attack = new MonsterAttack(0x0102, 0.5, 4, DamagePacket.Of(DamageType.Fire, 10, 10)),
        };
        owner.Area.Monsters[relicId] = relic;
        owner.Minions.Add(new(relicId, relic, "SummonElementalRelic", "Fire") { Fights = true, Until = double.PositiveInfinity });

        // Without enemies, peer still must not drive owner's minion.
        var peerPlan = Game.PlanMonsterAi(peer, new MonsterAiCadence(), 1.0);
        Assert.DoesNotContain(peerPlan.Moves, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan.MoveLegs, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan.Chases, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan.MinionSwings, s => s.Id == relicId);

        // With a hostile monster near the relic, owner plans minion swing while peer still skips it completely.
        const uint enemyId = 0x3052;
        var enemy = new SpawnedMonster("Enemy", owner.NewMonsterWalk(enemyId, 106, 100, 20, 1, false), 60, 2, 1000)
        {
            Hostile = true,
            Aggro = true,
        };
        owner.Area.Monsters[enemyId] = enemy;

        var ownerPlan = Game.PlanMonsterAi(owner, new MonsterAiCadence(), 1.5);
        Assert.Contains(ownerPlan.MinionSwings, s => s.Id == relicId);

        var peerPlan2 = Game.PlanMonsterAi(peer, new MonsterAiCadence(), 1.6);
        Assert.DoesNotContain(peerPlan2.Moves, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan2.MoveLegs, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan2.Chases, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan2.MinionSwings, s => s.Id == relicId);
    }

    [Fact]
    public async Task Minion_swing_and_convocation_teleport_record_world_ids_for_peers()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var owner = fixture.Player;

        const uint minionId = 0x3061, enemyId = 0x3062;
        var minion = new SpawnedMonster("Minion", owner.NewMonsterWalk(minionId, 102, 100, 38, 1, false), 100, 2, 500)
        {
            Hostile = false,
            Aggro = true,
            AlliedMinion = true,
            OwnerId = owner.Id,
            Attack = new MonsterAttack(0x0102, 1.0, 5, DamagePacket.Of(DamageType.Physical, 10, 10)),
        };
        var enemy = new SpawnedMonster("Target", owner.NewMonsterWalk(enemyId, 105, 100, 20, 1, false), 60, 2, 500)
        {
            Hostile = true,
            Aggro = true,
        };
        owner.Area.Monsters[minionId] = minion;
        owner.Area.Monsters[enemyId] = enemy;
        owner.Minions.Add(new(minionId, minion, "RaiseZombie", "Zombie") { Fights = true, Until = double.PositiveInfinity });

        // Convocation teleport output must carry WorldId so PublishMinionOutcomes routes via SendWorldRecord.
        Game.RecallMinionsLocked(owner, new Game.SupportedGem(0, 1, 0, [], new Dictionary<uint, int>()), 1.0);
        var recallTeleport = Assert.Single(owner.Minions.OutputQueue, o => o.Log == "Convocation recall");
        Assert.Equal(minionId, recallTeleport.WorldId);
        owner.Minions.OutputQueue.Clear();

        // Real summon path must assign OwnerId = owner.Id so peers' PlanMonsterAi skips it and JoinArea finds MinionOrigins.
        ushort relicSource = fixture.Equip(("Summon Holy Relic", 20)).Single();
        uint relicId = await Game.SummonFighter(owner, relicSource, Game.SummonData.Find("SummonHolyRelic")!, (104, 100));
        Assert.NotEqual(0u, relicId);
        Assert.Equal(owner.Id, owner.Area.Monsters[relicId].OwnerId);
        Assert.True(owner.MinionOrigins.ContainsKey(relicId));

        // MinionSwing sends 0x01ab ActionStartedNow via SendWorldRecord (attack becomes Started).
        owner.Connection.LockstepClient = false;
        var attack = new PlayerMinions.Attack(minionId, minion, (102, 100), enemyId, enemy, (105, 100), 0.0);
        owner.Minions.Attacks[minionId] = attack;
        await Game.MinionSwing(owner, attack);

        Assert.True(attack.Started);
    }

    [Fact]
    public async Task RemoveMapPortals_clears_only_target_visitors_view_without_broadcasting_to_area_objects()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        using var ownerWire = new PartyFollowerTests.Wire();
        using var visitorWire = new PartyFollowerTests.Wire();
        var instance = new InstanceState();
        var owner = runtime.PlayerOf(instance, ownerWire, "HideoutOwner", peer: 0x20000030);
        var visitor = runtime.PlayerOf(instance, visitorWire, "HideoutVisitor", peer: 0x20000031);

        var visitorPackets = new List<byte[]>();
        visitor.Connection.Outbox = (bytes, _) => { visitorPackets.Add(bytes); return Task.CompletedTask; };

        const uint ownerPortalId = 0x5001, visitorPortalId = 0x5002;
        owner.MapPortals[ownerPortalId] = (100, 100, 0);
        visitor.MapPortals[visitorPortalId] = (100, 100, 0);

        await PortalsRules.RemoveMapPortals(owner);

        Assert.Empty(owner.MapPortals);
        Assert.Single(visitor.MapPortals);
        Assert.False(instance.World.Area.Objects.Has(ownerPortalId));
        Assert.Null(Program.ViewOf.Value);
        Assert.Empty(visitorPackets);
    }
}

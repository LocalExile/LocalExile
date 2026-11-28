using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using Xunit;

namespace GameServer.Gateway.Tests;

public sealed class MapMechanicsBatchTests
{
    static uint LabelHash(string key)
    {
        var row = ClientTables.Table("ClientStrings").First(r => r.Text("Id") == key);
        return (uint)row.Long("HASH32");
    }

    static RoomDef MakeRoom(string path, string tag, int w, int h, params NamedPoint[] points) =>
        new(path, tag, new GameServer.Data.Terrain.Generation.TileKey { Width = (byte)w, Height = (byte)h },
            new GameServer.Data.Terrain.Generation.RoomSlot[0, 0])
        {
            Points = points,
        };

    static Player CreateConnectedPlayer(MinionUtilityTests.Fixture fixture, AreaLayout layout, InstanceState instance,
        int x, int y, string suffix)
    {
        var player = new Player(layout, 1u, 1u)
        {
            Character = { Name = fixture.Player.Character.Name + suffix },
            Instance = instance,
            LeagueModule = fixture.Player.LeagueModule,
            PlayerLife = 5000,
            PlayerMana = 1000,
            Connection =
            {
                PlayerSent = true,
                Session = new("map-mech-" + suffix, fixture.Stream, fixture.Ciphers),
            },
        };
        player.Clock.Start();
        player.Walk.Teleport(x, y, 0);
        return player;
    }

    [Fact]
    public async Task Vault_core_and_arena_checkpoints_work()
    {
        await VerifyVaultMechanisms();
        await VerifyCoreAndArenaCheckpoints();
    }

    static async Task VerifyVaultMechanisms()
    {
        MapVaultMechanism.LoadGameData();
        using var fixture = new MinionUtilityTests.Fixture();
        var instance = new InstanceState();

        var roomObjects = new List<PlacedTileObject>
        {
            new(MapVaultMechanism.PuzzleSwitch, "Metadata/Terrain/Doodads/Labyrinth/lever_v01_02.ao", 30, 30, 0, float.NaN),
            new(MapVaultMechanism.PuzzleCounter, "", 35, 30, 0, float.NaN),
            new(MapVaultMechanism.PuzzleDoor, "Metadata/Terrain/Doodads/LabyrinthFenceKits/doorbar_ruinedtemple.ao", 40, 30, 0, float.NaN),
            new(MapVaultMechanism.Switch1, "Metadata/Terrain/Doodads/Labyrinth/lever_v01_04.ao", 50, 50, 0, float.NaN),
            new(MapVaultMechanism.Gear1, "Metadata/Terrain/Doodads/Labyrinth/Wall_Cogs04_Quiet.ao", 55, 50, 0, float.NaN),
            new(MapVaultMechanism.Switch2, "Metadata/Terrain/Doodads/Labyrinth/lever_v01_04.ao", 80, 50, 0, float.NaN),
            new(MapVaultMechanism.Gear2, "Metadata/Terrain/Doodads/Labyrinth/Wall_Cogs04_Quiet.ao", 85, 50, 0, float.NaN),
            new(MapVaultMechanism.Switch3, "Metadata/Terrain/Doodads/Labyrinth/lever_v01_04.ao", 110, 50, 0, float.NaN),
            new(MapVaultMechanism.Gear3, "Metadata/Terrain/Doodads/Labyrinth/Wall_Cogs04_Quiet.ao", 115, 50, 0, float.NaN),
            new(MapVaultMechanism.SwitchCounter, "Metadata/Terrain/Doodads/Labyrinth/lever_v01_03.ao", 140, 50, 0, float.NaN),
            new(MapVaultMechanism.VaultTreasurePile, "", 200, 200, 0, float.NaN),
        };
        var roomLinks = new List<PlacedLink>
        {
            new(0, 1, "counter"),
            new(1, 2, "transition1"),
        };
        var tileQuests = new List<PlacedTileObject>
        {
            new(MapVaultMechanism.VaultDoor, "Metadata/Terrain/Doodads/IvoryTemple/vault_door.ao", 150, 50, 0, float.NaN),
        };

        var level = new ServerLevels.Level(300, 300, [], [], [], [], [], [], [])
        {
            RoomObjects = roomObjects,
            RoomLinks = roomLinks,
            TileQuestObjects = tileQuests,
        };
        ushort vaultHash = AreaTransitionCatalog.HashOf(MapVaultMechanism.MapWorldsVault) ?? 57839;
        var layout = new AreaLayout(vaultHash, MapVaultMechanism.MapWorldsVault, 300, 300, 20, 20, (_, _) => true, [])
        {
            Level = level,
        };
        var player = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "vault");

        var golemVariety = Game.Monsters.Find("Metadata/Monsters/RockGolem/TreasureGolemMapBoss")!;
        var boss = new SpawnedMonster("Guardian of the Vault", player.NewMonsterWalk(1, 200, 195, 0, 0, unique: true),
            60, 10, 1000)
        {
            ObjectId = 0x5001u,
            Variety = golemVariety,
            Rarity = MonsterRarity.Unique,
            Hostile = true,
            Level = 76,
        };
        player.Area.Monsters[boss.ObjectId] = boss;
        player.MonstersPlaced = true;

        // Plan allocates sequential IDs starting immediately after baseId:
        // +1 PuzzleSwitch, +2 PuzzleCounter, +3 PuzzleDoor, +4 Switch1, +5 Gear1,
        // +6 Switch2, +7 Gear2, +8 Switch3, +9 Gear3, +10 SwitchCounter, +11 VaultTreasurePile, +12 VaultDoor.
        uint baseId = instance.World.TakeObjectId();
        await MapVaultMechanism.OnPlayerEntered(player);

        Assert.True(player.DoorBarriers.Count >= 2);
        Assert.False(instance.Transitioned(MapVaultMechanism.PuzzleDoor, 40, 30));
        Assert.False(instance.Transitioned(MapVaultMechanism.VaultDoor, 150, 50));

        async Task ClickAt(int x, int y, uint objectId)
        {
            double now = Game.AreaTime(player);
            player.Walk.Teleport(x, y, now);
            bool handled = await MapVaultMechanism.Use(player, new InstanceTransfer.UseSkillOnObject(objectId, 0x0266, 1, 0) { Started = true }, now);
            Assert.True(handled);
        }

        await ClickAt(30, 30, baseId + 1);
        Assert.True(instance.Transitioned(MapVaultMechanism.PuzzleDoor, 40, 30));

        await ClickAt(50, 50, baseId + 4);
        await ClickAt(80, 50, baseId + 6);
        Assert.True(instance.Transitioned(MapVaultMechanism.Gear1, 55, 50));
        Assert.True(instance.Transitioned(MapVaultMechanism.Gear2, 85, 50));
        Assert.False(instance.Transitioned(MapVaultMechanism.VaultDoor, 150, 50));

        await ClickAt(110, 50, baseId + 8);
        Assert.True(instance.Transitioned(MapVaultMechanism.Gear3, 115, 50));
        Assert.True(instance.Transitioned(MapVaultMechanism.SwitchCounter, 140, 50));
        Assert.True(instance.Transitioned(MapVaultMechanism.VaultDoor, 150, 50));
        Assert.DoesNotContain(baseId + 3, player.DoorBarriers.Keys);
        Assert.DoesNotContain(baseId + 12, player.DoorBarriers.Keys);

        await ClickAt(200, 200, baseId + 11);
        Assert.False(instance.ChestOpened(200, 200));

        (boss.Dead, boss.Life) = (true, 0);
        await MapVaultMechanism.OnMonsterKilled(new(player, Game.ModMonster(boss, (200, 195))));
        await ClickAt(200, 200, baseId + 11);
        Assert.True(instance.ChestOpened(200, 200));
    }

    static async Task VerifyCoreAndArenaCheckpoints()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        MalachaiEncounter.LoadGameData();

        // 1. AreaObjects.Entrance skips boss / pietycircle rooms even when placed before entrance_01.arm.
        var shrineBossRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/Temple/Rooms_BloodWalkway/Unique/map_pietyfight_2_1.arm", "pietycircle", 4, 4,
                new NamedPoint(40, 40, 0, "default"), new NamedPoint(50, 50, 0, "mapboss2")),
            1, 1, 4, 4, []);
        var sanctuaryBossRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapSanctuary/Rooms/Unique/boss_01.arm", "boss", 4, 4,
                new NamedPoint(30, 30, 0, "default"), new NamedPoint(45, 45, 0, "mapboss")),
            6, 1, 4, 4, []);
        var entranceRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapSanctuary/Rooms/Unique/entrance_01.arm", "entrance", 4, 4,
                new NamedPoint(12, 18, 1.5f, "default")),
            12, 1, 4, 4, ["default"]);
        var gen = new GenerationResult(new TileGrid(20, 20), new LevelRandom(1), new TopologyInfo("test", [0]), [],
            [new DoodadRecord(0, 0, 20, 20, new(), "", [shrineBossRoom, sanctuaryBossRoom, entranceRoom])]);
        var chosenEntrance = AreaObjects.Entrance(gen);
        Assert.NotNull(chosenEntrance);
        Assert.Equal((12 * 23 + 12, 1 * 23 + 18), (chosenEntrance!.Value.X, chosenEntrance.Value.Y));

        // 2. MapWorldsShrine ("Portal" into pietycircle) & MapWorldsSanctuary boss-room checkpoint stays outside arena.
        var pietyOuter = new PlacedRoom(
            MakeRoom("Metadata/Terrain/Temple/Rooms_BloodWalkway/Unique/map_pietyfight_1.arm", "piety", 6, 6,
                new NamedPoint(50, 50, 0, "mapboss1")),
            1, 1, 6, 6, ["teleport1-Portal", "telepad2"]);
        var pietyInner = new PlacedRoom(shrineBossRoom.Room, 10, 1, 6, 6, ["teleport2-Portal", "telepad1"]);
        var shrineLevel = new ServerLevels.Level(500, 500, [], [], [], [], [], [], [])
        {
            Records = [new DoodadRecord(0, 0, 22, 22, new(), "", [pietyOuter, pietyInner])],
        };
        ushort shrineHash = AreaTransitionCatalog.HashOf("MapWorldsShrine") ?? 0x3333;
        var portalHash = LabelHash("Portal");
        var shrineLayout = new AreaLayout(shrineHash, "MapWorldsShrine", 500, 500, 40, 40, (_, _) => true, [])
        {
            Level = shrineLevel,
        };
        var shrineInstance = new InstanceState();
        var shrinePlayer = CreateConnectedPlayer(fixture, shrineLayout, shrineInstance, 40, 40, "shrine");
        var portalIn = new AreaTransitionObject(80, 80, shrineHash, null)
            { TeleportTo = (10 * 23 + 20, 1 * 23 + 20), Kind = 1, Label = portalHash };
        var portalOut = new AreaTransitionObject(10 * 23 + 20, 1 * 23 + 20, shrineHash, null)
            { TeleportTo = (80, 80), Kind = 1, Label = portalHash };
        Game.RememberLocalGateCheckpoint(shrinePlayer, portalIn, (78, 80), (10 * 23 + 20, 1 * 23 + 20));
        Assert.Equal((78, 80), Game.LocalGateCheckpointOf(shrinePlayer));
        Game.RememberLocalGateCheckpoint(shrinePlayer, portalOut, (10 * 23 + 20, 1 * 23 + 20), (82, 80));
        Assert.Equal((82, 80), Game.LocalGateCheckpointOf(shrinePlayer));

        // 3. MapWorldsCore: 3 organ unlock -> CoreTransition, P1 MalachaiMapBoss not permanently invulnerable,
        //    retires at 70% HP -> unlocks MalachaiArenaName2 and spawns MalachaiMapBoss2 in boss_2.arm.
        var coreEntryRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapCore/Rooms/Unique/map_core_entrance.arm", "core", 4, 4),
            1, 1, 4, 4, ["teleport7-MalachaiArenaName1"]);
        var organRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapCore/Rooms/Unique/organ_1.arm", "organ1", 4, 4,
                new NamedPoint(30, 30, 0, MalachaiEncounter.DoedreOrgan)),
            6, 1, 4, 4, ["organ1"]);
        var boss1Room = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapCore/Rooms/Unique/map_boss_1.arm", "boss1", 6, 6,
                new NamedPoint(40, 40, 0, MalachaiEncounter.MapPietyAlly),
                new NamedPoint(60, 60, 0, "mapboss1")),
            12, 1, 6, 6, ["teleport9-MalachaiArenaName2"]);
        var boss2Room = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapCore/Rooms/Unique/boss_2.arm", "boss2", 6, 6,
                new NamedPoint(50, 50, 0, "mapboss2")),
            20, 1, 6, 6, ["teleport10-MalachaiArenaName1"]);
        var coreLevel = new ServerLevels.Level(800, 800, [], [], [], [], [], [], [])
        {
            Records = [new DoodadRecord(0, 0, 30, 30, new(), "", [coreEntryRoom, organRoom, boss1Room, boss2Room])],
        };
        ushort coreHash = AreaTransitionCatalog.HashOf(MalachaiEncounter.MapWorldsCore) ?? 0x4444;
        var coreToBoss1 = new AreaTransitionObject(1 * 23 + 20, 1 * 23 + 20, coreHash, null)
        {
            TeleportTo = (12 * 23 + 20, 1 * 23 + 20),
            Kind = 1,
            SourceType = MalachaiEncounter.CoreTransitionType,
            Label = LabelHash("MalachaiArenaName1"),
        };
        var boss1ToBoss2 = new AreaTransitionObject(12 * 23 + 20, 1 * 23 + 20, coreHash, null)
        {
            TeleportTo = (20 * 23 + 20, 1 * 23 + 20),
            Kind = 1,
            Label = LabelHash("MalachaiArenaName2"),
        };
        var boss2Return = new AreaTransitionObject(20 * 23 + 20, 1 * 23 + 20, coreHash, null)
        {
            TeleportTo = (12 * 23 + 20, 1 * 23 + 20),
            Kind = 1,
            Label = LabelHash("MalachaiArenaName1"),
        };
        var coreLayout = new AreaLayout(coreHash, MalachaiEncounter.MapWorldsCore, 800, 800, 30, 30, (_, _) => true,
            [(0x3001u, coreToBoss1), (0x3002u, boss1ToBoss2), (0x3003u, boss2Return)])
        {
            Level = coreLevel,
        };
        var coreInstance = new InstanceState();
        var corePlayer = CreateConnectedPlayer(fixture, coreLayout, coreInstance, 12 * 23 + 50, 1 * 23 + 50, "core");

        await MalachaiEncounter.OnPlayerEntered(corePlayer);
        Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, coreToBoss1));
        Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
        Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, boss2Return));

        var doedre = corePlayer.Area.Monsters.Values.Single(m => m.Variety?.Id == MalachaiEncounter.DoedreOrgan);
        (doedre.Dead, doedre.Life) = (true, 0);
        await MalachaiEncounter.OnMonsterKilled(new(corePlayer, Game.ModMonster(doedre, (6 * 23 + 30, 1 * 23 + 30))));
        Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, coreToBoss1));
        Assert.True(MalachaiEncounter.AllowCoreGate(corePlayer, coreToBoss1));
        Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));

        var p1Variety = Game.Monsters.Find(MalachaiEncounter.MalachaiMapP1)!;
        var p1Boss = new SpawnedMonster("Eater of Souls", corePlayer.NewMonsterWalk(1, 12 * 23 + 60, 1 * 23 + 60, 0, 0, unique: true),
            60, 10, 1000)
        {
            ObjectId = 0x5101u,
            Variety = p1Variety,
            Rarity = MonsterRarity.Unique,
            Hostile = true,
            Level = 78,
        };
        corePlayer.Area.Monsters[p1Boss.ObjectId] = p1Boss;
        await MalachaiEncounter.Tick(corePlayer);

        Assert.Equal(0, p1Boss.Effects[Stat.BaseCannotBeDamaged]);
        Assert.Contains(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MapPietyAlly && !m.Hostile);

        p1Boss.Life = Math.Max(1u, p1Boss.MaxLife * 65 / 100);
        await MalachaiEncounter.Tick(corePlayer);

        Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
        var p2Boss = Assert.Single(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MalachaiMapP2);
        Assert.Equal((20 * 23 + 50, 1 * 23 + 50), p2Boss.Walk.Position(Game.AreaTime(corePlayer)));
    }

    [Fact]
    public async Task Transition_marker_fallback_and_per_visitor_map_portals()
    {
        VerifyAreaTransitionMapMarkerFallback();
        await VerifyPerVisitorMapPortalCleanup();
    }

    static void VerifyAreaTransitionMapMarkerFallback()
    {
        AreaTransitionCatalog.LoadGameData();
        List<string> notes = [];
        if (File.Exists(Path.Combine(TestEnvironment.Repository, "data", "game-files.zip")))
        {
            ushort springs = AreaTransitionCatalog.HashOf("MapWorldsSprings")!.Value;
            var transitions = AreaTransitionCatalog.For(springs, "MapWorldsSprings", 576769217u, notes);

            Assert.NotEmpty(transitions);
            Assert.DoesNotContain(transitions, t =>
                t.Transition.Type.StartsWith("Metadata/MiscellaneousObjects/AreaTransitionMapMarker", StringComparison.Ordinal));
        }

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

    static async Task VerifyPerVisitorMapPortalCleanup()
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

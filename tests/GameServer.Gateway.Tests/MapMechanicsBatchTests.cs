using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Data.Terrain;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using Xunit;

namespace GameServer.Gateway.Tests;

public sealed class MapMechanicsBatchTests
{
    static uint LabelHash(string key) => AreaTransitionCatalog.LabelHash(key)
        ?? (uint)ClientTables.Table("ClientStrings").First(r => r.Text("Id") == key).Long("HASH32");

    static RoomDef MakeRoom(string path, string tag, int w, int h, params NamedPoint[] points) =>
        new(path, tag, new GameServer.Data.Terrain.Generation.TileKey { Width = (byte)w, Height = (byte)h },
            new GameServer.Data.Terrain.Generation.RoomSlot[0, 0])
        {
            Points = points,
        };

    static Player CreateConnectedPlayer(MinionUtilityTests.Fixture fixture, AreaLayout layout, InstanceState instance,
        int x, int y, string suffix, uint id = 1u, bool lockstep = false, CaptureWire? wire = null, ulong instanceNumber = 1u)
    {
        var player = new Player(layout, id, 1u)
        {
            Character = { Name = fixture.Player.Character.Name + suffix },
            Instance = instance,
            InstanceNumber = instanceNumber,
            LeagueModule = fixture.Player.LeagueModule,
            PlayerLife = 5000,
            PlayerMana = 1000,
            Connection =
            {
                LockstepClient = lockstep,
                PlayerSent = true,
                Session = wire is null
                    ? new("map-mech-" + suffix, fixture.Stream, fixture.Ciphers)
                    : new("map-mech-" + suffix, wire.Stream, wire.Ciphers),
            },
        };
        player.Clock.Start();
        player.Walk.Teleport(x, y, 0);
        return player;
    }

    static ServerLevels.Level CreateVaultLevel()
    {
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
        return new ServerLevels.Level(300, 300, [], [], [], [], [], [], [])
        {
            RoomObjects = roomObjects,
            RoomLinks = roomLinks,
            TileQuestObjects = tileQuests,
        };
    }

    static AreaLayout CreateVaultLayout()
    {
        ushort vaultHash = AreaTransitionCatalog.HashOf(MapVaultMechanism.MapWorldsVault) ?? 57839;
        return new AreaLayout(vaultHash, MapVaultMechanism.MapWorldsVault, 300, 300, 20, 20, (_, _) => true, [])
        {
            Level = CreateVaultLevel(),
        };
    }

    static SpawnedMonster MakeMonster(Player player, uint id, string varietyId, string name, int x, int y, byte level = 76) =>
        new(name, player.NewMonsterWalk(1, x, y, 0, 0, unique: true), 60, 10, 1000)
        {
            ObjectId = id,
            Variety = Game.Monsters.Find(varietyId)!,
            Rarity = MonsterRarity.Unique,
            Hostile = true,
            Level = level,
        };

    [Fact]
    public async Task Vault_core_and_arena_checkpoints_work()
    {
        await VerifyVaultMechanisms();
        await VerifyVaultBossTrackerScarabAndTwinned();
        await VerifyVaultPartyIsolationAndReload();
        await VerifyCoreAndArenaCheckpoints();
        VerifyAreaTransitionMapMarkerFallback();
        await VerifyPerVisitorMapPortalCleanup();
    }

    static async Task VerifyVaultMechanisms()
    {
        MapVaultMechanism.LoadGameData();
        using var fixture = new MinionUtilityTests.Fixture();
        var instance = new InstanceState();
        var layout = CreateVaultLayout();
        var player = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "vault");

        var boss = MakeMonster(player, 0x5001u, "Metadata/Monsters/RockGolem/TreasureGolemMapBoss", "Guardian of the Vault", 200, 195);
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

    static async Task VerifyVaultBossTrackerScarabAndTwinned()
    {
        MapVaultMechanism.LoadGameData();
        using var fixture = new MinionUtilityTests.Fixture();

        async Task RunScenario(bool withMapDevice)
        {
            var layout = CreateVaultLayout();
            var instance = new InstanceState();
            string suffix = withMapDevice ? "vault-mapdev" : "vault-standalone";
            ulong instanceNumber = withMapDevice ? (ulong)(980000 + Random.Shared.Next(1, 10000)) : 1u;
            var player = CreateConnectedPlayer(fixture, layout, instance, 200, 200, suffix, instanceNumber: instanceNumber);

            if (withMapDevice)
            {
                var mapArea = new MapDevice.MapArea(layout.Hash, MapVaultMechanism.MapWorldsVault, "Vault", 9);
                var run = MapDevice.Activate(player.Character.Name!, mapArea, entrance: new(0x1234, 1, 10, 10));
                MapDevice.Entered(run, instanceNumber);
            }

            var boss1 = MakeMonster(player, 0x5201u, "Metadata/Monsters/RockGolem/TreasureGolemMapBoss", "Guardian of the Vault", 200, 195);
            var boss2 = MakeMonster(player, 0x5202u, "Metadata/Monsters/RockGolem/TreasureGolemMapBoss", "Guardian of the Vault", 205, 195);
            var scarabStandalone = MakeMonster(player, 0x5203u, "Metadata/Monsters/RockGolem/TreasureGolemMapBossStandalone", "Scarab Guardian", 190, 195);
            player.Area.Monsters[boss1.ObjectId] = boss1;
            player.Area.Monsters[boss2.ObjectId] = boss2;
            player.Area.Monsters[scarabStandalone.ObjectId] = scarabStandalone;
            player.MonstersPlaced = true;

            uint baseId = instance.World.TakeObjectId();
            uint pileId = baseId + 11;
            await MapVaultMechanism.OnPlayerEntered(player);

            async Task TryOpenPile()
            {
                double now = Game.AreaTime(player);
                await MapVaultMechanism.Use(player, new InstanceTransfer.UseSkillOnObject(pileId, 0x0266, 1, 0) { Started = true }, now);
            }

            // 1. Killing standalone scarab Guardian first keeps treasure piles locked.
            (scarabStandalone.Dead, scarabStandalone.Life) = (true, 0);
            await MapVaultMechanism.OnMonsterKilled(new(player, Game.ModMonster(scarabStandalone, (190, 195))));
            await MapVaultMechanism.Tick(player);
            await TryOpenPile();
            Assert.False(instance.ChestOpened(200, 200));

            // Bring standalone scarab Guardian back alive (or keep a live one) while killing actual twinned bosses.
            (scarabStandalone.Dead, scarabStandalone.Life) = (false, scarabStandalone.MaxLife);

            // 2. Killing 1st twinned actual Vault boss keeps piles locked while 2nd actual boss lives.
            (boss1.Dead, boss1.Life) = (true, 0);
            await MapVaultMechanism.OnMonsterKilled(new(player, Game.ModMonster(boss1, (200, 195))));
            await MapVaultMechanism.Tick(player);
            await TryOpenPile();
            Assert.False(instance.ChestOpened(200, 200));

            // 3. Killing 2nd actual Vault boss unlocks piles even while standalone scarab Guardian is still alive.
            (boss2.Dead, boss2.Life) = (true, 0);
            await MapVaultMechanism.OnMonsterKilled(new(player, Game.ModMonster(boss2, (205, 195))));
            await MapVaultMechanism.Tick(player);
            await TryOpenPile();
            Assert.True(instance.ChestOpened(200, 200));
        }

        await RunScenario(withMapDevice: false);
        await RunScenario(withMapDevice: true);
    }

    static async Task VerifyVaultPartyIsolationAndReload()
    {
        MapVaultMechanism.LoadGameData();
        using var fixture = new MinionUtilityTests.Fixture();

        // 1. Predictive & Lockstep party entry create isolation (0 duplicate 0x02bb creates to P1 or re-entering P2).
        foreach (bool lockstep in new[] { false, true })
        {
            var layout = CreateVaultLayout();
            var instance = new InstanceState();
            await using var wire1 = new CaptureWire();
            await using var wire2 = new CaptureWire();
            var p1 = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "party1", id: 0x20000101u, lockstep: lockstep, wire: wire1);
            var p2 = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "party2", id: 0x20000102u, lockstep: lockstep, wire: wire2);
            Program.InGame.TryAdd(p1, 0);
            Program.InGame.TryAdd(p2, 0);
            try
            {
                uint baseId = instance.World.TakeObjectId();
                await MapVaultMechanism.OnAreaGenerated(p1);
                await MapVaultMechanism.OnPlayerEntered(p1);
                // Re-entering same player must not duplicate creates, and joining p2 must not send creates to p1.
                await MapVaultMechanism.OnPlayerEntered(p2);
                await MapVaultMechanism.OnPlayerEntered(p2);

                // Mechanism updates (puzzle switch -> puzzle door open) still reach both p1 and p2.
                bool used = await MapVaultMechanism.Use(p1,
                    new InstanceTransfer.UseSkillOnObject(baseId + 1, 0x0266, 1, 0) { Started = true }, Game.AreaTime(p1));
                Assert.True(used);

                Assert.False(instance.World.Area.Objects.Has(baseId + 1));
                Assert.Null(Program.ViewOf.Value);

                p1.Closed = true;
                p2.Closed = true;
                wire1.CloseWriter();
                wire2.CloseWriter();

                var p1Packets = ParsePackets(await wire1.ReadAllAsync());
                var p2Packets = ParsePackets(await wire2.ReadAllAsync());
                var p1Creates = p1Packets.Where(p => p.Id == InstanceEntities.CreateObjectId).ToArray();
                var p2Creates = p2Packets.Where(p => p.Id == InstanceEntities.CreateObjectId).ToArray();

                Assert.Equal(12, p1Creates.Length);
                Assert.Equal(12, p1Creates.Select(p => p.EntityId).Distinct().Count());
                Assert.Equal(12, p2Creates.Length);
                Assert.Equal(12, p2Creates.Select(p => p.EntityId).Distinct().Count());
                Assert.Contains(p1Packets, p => p.Id == InstanceEntities.ComponentUpdateId && p.EntityId == baseId + 3);
                Assert.Contains(p2Packets, p => p.Id == InstanceEntities.ComponentUpdateId && p.EntityId == baseId + 3);
            }
            finally
            {
                MapVaultMechanism.Leave(p1);
                MapVaultMechanism.Leave(p2);
                Program.InGame.TryRemove(p1, out _);
                Program.InGame.TryRemove(p2, out _);
            }
        }

        // 2. Lockstep InAreaFrame (Area.Owned + WorldOutput.Started): AreaDelta isolates Only = joining visitor.
        {
            var layout = CreateVaultLayout();
            var instance = new InstanceState();
            var p1 = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "frame1", id: 0x20000103u, lockstep: true);
            var p2 = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "frame2", id: 0x20000104u, lockstep: true);
            p1.Connection.WorldOutput.Begin(1);
            p2.Connection.WorldOutput.Begin(1);
            var previousOwner = GameArea.Own(instance.World.Area);
            try
            {
                await MapVaultMechanism.OnPlayerEntered(p1);
                var frame1Create = instance.World.Area.Delta.Take();
                var frame1Wake = instance.World.Area.Delta.Take();
                Assert.Equal(12, frame1Create.Count(r => r.Kind == AreaDelta.Kind.Create && ReferenceEquals(r.Only, p1)));
                Assert.DoesNotContain(frame1Create, r => r.Only is null || ReferenceEquals(r.Only, p2));
                Assert.Equal(12, frame1Wake.Count(r => r.Kind == AreaDelta.Kind.World && ReferenceEquals(r.Only, p1)));
                Assert.DoesNotContain(frame1Wake, r => r.Only is null || ReferenceEquals(r.Only, p2));

                await MapVaultMechanism.OnPlayerEntered(p2);
                var frame2Create = instance.World.Area.Delta.Take();
                var frame2Wake = instance.World.Area.Delta.Take();
                Assert.Equal(12, frame2Create.Count(r => r.Kind == AreaDelta.Kind.Create && ReferenceEquals(r.Only, p2)));
                Assert.DoesNotContain(frame2Create, r => r.Only is null || ReferenceEquals(r.Only, p1));
                Assert.Equal(12, frame2Wake.Count(r => r.Kind == AreaDelta.Kind.World && ReferenceEquals(r.Only, p2)));
                Assert.DoesNotContain(frame2Wake, r => r.Only is null || ReferenceEquals(r.Only, p1));
            }
            finally
            {
                GameArea.Own(previousOwner);
                MapVaultMechanism.Leave(p1);
                MapVaultMechanism.Leave(p2);
            }
        }

        // 3. Stale door collision cleared on module unload while doors are closed; reload + open lets both pass.
        {
            var layout = CreateVaultLayout();
            var instance = new InstanceState();
            var p1 = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "reload1", id: 0x20000105u);
            var p2 = CreateConnectedPlayer(fixture, layout, instance, 30, 30, "reload2", id: 0x20000106u);
            Program.InGame.TryAdd(p1, 0);
            Program.InGame.TryAdd(p2, 0);
            try
            {
                await MapVaultMechanism.OnPlayerEntered(p1);
                await MapVaultMechanism.OnPlayerEntered(p2);

                Assert.True(p1.DoorBarriers.Count >= 2);
                Assert.True(p2.DoorBarriers.Count >= 2);
                Assert.Contains((40, 30), p1.Barrier);
                Assert.Contains((40, 30), p2.Barrier);

                // Simulate Game module unload while doors are still closed.
                MapVaultMechanism.CleanupOnUnload().Dispose();
                Assert.Empty(p1.DoorBarriers);
                Assert.Empty(p2.DoorBarriers);
                Assert.DoesNotContain((40, 30), p1.Barrier);
                Assert.DoesNotContain((40, 30), p2.Barrier);

                // Simulate Game module reload: Tick re-presents replacement objects & barriers, then replacement switch opens door.
                MapVaultMechanism.LoadGameData();
                uint reloadBaseId = instance.World.TakeObjectId();
                await MapVaultMechanism.Tick(p1);
                await MapVaultMechanism.Tick(p2);

                Assert.Contains((40, 30), p1.Barrier);
                Assert.Contains((40, 30), p2.Barrier);

                bool opened = await MapVaultMechanism.Use(p1,
                    new InstanceTransfer.UseSkillOnObject(reloadBaseId + 1, 0x0266, 1, 0) { Started = true }, Game.AreaTime(p1));
                Assert.True(opened);
                Assert.DoesNotContain((40, 30), p1.Barrier);
                Assert.DoesNotContain((40, 30), p2.Barrier);
                Assert.DoesNotContain(reloadBaseId + 3, p1.DoorBarriers.Keys);
                Assert.DoesNotContain(reloadBaseId + 3, p2.DoorBarriers.Keys);
            }
            finally
            {
                MapVaultMechanism.Leave(p1);
                MapVaultMechanism.Leave(p2);
                Program.InGame.TryRemove(p1, out _);
                Program.InGame.TryRemove(p2, out _);
            }
        }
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

        // Ancestor folder names containing "boss"/"arena" (e.g. MapAtlasExiles_Boss5) must not demote entrance rooms.
        var bossFolderBoss = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapAtlasExiles_Boss5/Rooms/Unique/boss_01.arm", "boss", 4, 4,
                new NamedPoint(10, 10, 0, "default")),
            1, 1, 4, 4, []);
        var bossFolderEntrance = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapAtlasExiles_Boss5/Rooms/Unique/entrance_01.arm", "entrance", 4, 4,
                new NamedPoint(14, 16, 0, "default")),
            8, 1, 4, 4, ["default"]);
        var bossFolderGen = new GenerationResult(new TileGrid(16, 16), new LevelRandom(2), new TopologyInfo("test", [0]), [],
            [new DoodadRecord(0, 0, 16, 16, new(), "", [bossFolderBoss, bossFolderEntrance])]);
        var bossFolderChosen = AreaObjects.Entrance(bossFolderGen);
        Assert.NotNull(bossFolderChosen);
        Assert.Equal((8 * 23 + 14, 1 * 23 + 16), (bossFolderChosen!.Value.X, bossFolderChosen.Value.Y));

        // 1b. boss_entry.arm must NOT bypass boss filtering over entrance1.arm, and Elder/Primordial arena + filler keeps arena spawn.
        var bossEntry = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapCourtyardUnique/Rooms/Unique/boss_entry.arm", "boss", 4, 4,
                new NamedPoint(10, 10, 0, "default")),
            1, 1, 4, 4, []);
        var numberedEntrance = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapCourtyardUnique/Rooms/Unique/entrance1.arm", "generic", 4, 4,
                new NamedPoint(15, 17, 0, "default")),
            9, 1, 4, 4, ["default"]);
        var vinktarGen = new GenerationResult(new TileGrid(16, 16), new LevelRandom(3), new TopologyInfo("test", [0]), [],
            [new DoodadRecord(0, 0, 16, 16, new(), "", [bossEntry, numberedEntrance])]);
        var vinktarChosen = AreaObjects.Entrance(vinktarGen);
        Assert.NotNull(vinktarChosen);
        Assert.Equal((9 * 23 + 15, 1 * 23 + 17), (vinktarChosen!.Value.X, vinktarChosen.Value.Y));

        var elderArena = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapElder/Rooms/Unique/arena_1_1.arm", "arena", 6, 6,
                new NamedPoint(22, 24, 0, "default")),
            2, 2, 6, 6, []);
        var outerFill = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/MapElder/Rooms/Unique/outer_fill.arm", "fill", 4, 4),
            10, 2, 4, 4, []);
        var elderGen = new GenerationResult(new TileGrid(16, 16), new LevelRandom(4), new TopologyInfo("test", [0]), [],
            [new DoodadRecord(0, 0, 16, 16, new(), "", [outerFill, elderArena])]);
        var elderChosen = AreaObjects.Entrance(elderGen);
        Assert.NotNull(elderChosen);
        Assert.Equal((2 * 23 + 22, 2 * 23 + 24), (elderChosen!.Value.X, elderChosen.Value.Y));

        // 2. MapWorldsShrine ("Portal" into pietycircle) & MapWorldsSanctuary (boss_01.arm) keep checkpoint outside arena.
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
        var shrinePlayer = CreateConnectedPlayer(fixture, shrineLayout, new InstanceState(), 40, 40, "shrine");
        var portalIn = new AreaTransitionObject(80, 80, shrineHash, null)
            { TeleportTo = (10 * 23 + 20, 1 * 23 + 20), Kind = 1, Label = portalHash };
        var portalOut = new AreaTransitionObject(10 * 23 + 20, 1 * 23 + 20, shrineHash, null)
            { TeleportTo = (80, 80), Kind = 1, Label = portalHash };
        Game.RememberLocalGateCheckpoint(shrinePlayer, portalIn, (78, 80), (10 * 23 + 20, 1 * 23 + 20));
        Assert.Equal((78, 80), Game.LocalGateCheckpointOf(shrinePlayer));
        Game.RememberLocalGateCheckpoint(shrinePlayer, portalOut, (10 * 23 + 20, 1 * 23 + 20), (82, 80));
        Assert.Equal((82, 80), Game.LocalGateCheckpointOf(shrinePlayer));

        var sanctOuter = new PlacedRoom(entranceRoom.Room, 1, 1, 4, 4, []);
        var sanctBoss = new PlacedRoom(sanctuaryBossRoom.Room, 6, 1, 4, 4, []);
        var sanctLayout = new AreaLayout(0x3334, "MapWorldsSanctuary", 400, 400, 30, 30, (_, _) => true, [])
        {
            Level = new ServerLevels.Level(400, 400, [], [], [], [], [], [], [])
            {
                Records = [new DoodadRecord(0, 0, 16, 16, new(), "", [sanctOuter, sanctBoss])],
            },
        };
        var sanctPlayer = CreateConnectedPlayer(fixture, sanctLayout, new InstanceState(), 30, 30, "sanctuary");
        var sanctIn = new AreaTransitionObject(3 * 23, 2 * 23, sanctLayout.Hash, null)
            { TeleportTo = (6 * 23 + 20, 1 * 23 + 20), Kind = 1, Label = portalHash };
        Game.RememberLocalGateCheckpoint(sanctPlayer, sanctIn, (3 * 23 - 2, 2 * 23), (6 * 23 + 20, 1 * 23 + 20));
        Assert.Equal((3 * 23 - 2, 2 * 23), Game.LocalGateCheckpointOf(sanctPlayer));

        // 2b. Act 9 Black Core (2_9_10_2) hub uses boss_2.arm: main gate & all 3 organ returns set hub checkpoint.
        var coreHubRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/Act9/TheRottingCore/Rooms/Unique/boss_2.arm", "hub", 8, 8),
            65, 45, 8, 8, []);
        var act9GauntletRoom = new PlacedRoom(
            MakeRoom("Metadata/Terrain/EndGame/Act9/TheRottingCore/Rooms/Unique/gauntlet_telepad.arm", "gauntlet", 4, 4),
            10, 10, 4, 4, []);
        var act9Layout = new AreaLayout(AreaTransitionCatalog.HashOf(DepravedTrinity.Area) ?? 0x9102, DepravedTrinity.Area,
            2000, 2000, 100, 100, (_, _) => true, [])
        {
            Level = new ServerLevels.Level(2000, 2000, [], [], [], [], [], [], [])
            {
                Records = [new DoodadRecord(0, 0, 80, 80, new(), "", [act9GauntletRoom, coreHubRoom])],
            },
        };
        var act9Player = CreateConnectedPlayer(fixture, act9Layout, new InstanceState(), 100, 100, "act9hub");
        var act9MainGate = new AreaTransitionObject(300, 300, act9Layout.Hash, null)
            { TeleportTo = (1608, 1166), Kind = 1, Label = LabelHash("MalachaiArenaName1") };
        Game.RememberLocalGateCheckpoint(act9Player, act9MainGate, (298, 300), (1608, 1166));
        Assert.Equal((1608, 1166), Game.LocalGateCheckpointOf(act9Player));
        for (int organ = 0; organ < 3; organ++)
        {
            var hubLanding = (1580 + organ * 10, 1180 + organ * 6);
            var organReturn = new AreaTransitionObject(250 + organ * 20, 250, act9Layout.Hash, null)
            {
                TeleportTo = hubLanding,
                Kind = 1,
                Label = LabelHash("MalachaiArenaName1"),
                SourceType = "Metadata/MiscellaneousObjects/PortalToggleable",
            };
            Game.RememberLocalGateCheckpoint(act9Player, organReturn, (248 + organ * 20, 250), hubLanding, allowUnpaired: true);
            Assert.Equal(hubLanding, Game.LocalGateCheckpointOf(act9Player));
        }

        // 3. MapWorldsCore helpers for Core Malachai scenarios.
        (AreaLayout Layout, AreaTransitionObject CoreToBoss1, AreaTransitionObject Boss1ToBoss2, AreaTransitionObject Boss2Return) MakeCoreSetup()
        {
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
            var layout = new AreaLayout(coreHash, MalachaiEncounter.MapWorldsCore, 800, 800, 30, 30, (_, _) => true,
                [(0x3001u, coreToBoss1), (0x3002u, boss1ToBoss2), (0x3003u, boss2Return)])
            {
                Level = coreLevel,
            };
            return (layout, coreToBoss1, boss1ToBoss2, boss2Return);
        }

        var p1Variety = Game.Monsters.Find(MalachaiEncounter.MalachaiMapP1)!;

        // 3a. Organs -> P1 threshold (100% -> 65%) -> P2 in boss_2.arm.
        {
            var (coreLayout, coreToBoss1, boss1ToBoss2, boss2Return) = MakeCoreSetup();
            var corePlayer = CreateConnectedPlayer(fixture, coreLayout, new InstanceState(), 12 * 23 + 50, 1 * 23 + 50, "core65");
            await MalachaiEncounter.OnPlayerEntered(corePlayer);
            Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, coreToBoss1));
            Assert.False(Game.TransitionShown(corePlayer, 0x3001u, coreToBoss1));
            Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
            Assert.False(Game.TransitionShown(corePlayer, 0x3002u, boss1ToBoss2));
            Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, boss2Return));
            Assert.True(Game.TransitionShown(corePlayer, 0x3003u, boss2Return));

            var doedre = corePlayer.Area.Monsters.Values.Single(m => m.Variety?.Id == MalachaiEncounter.DoedreOrgan);
            (doedre.Dead, doedre.Life) = (true, 0);
            await MalachaiEncounter.OnMonsterKilled(new(corePlayer, Game.ModMonster(doedre, (6 * 23 + 30, 1 * 23 + 30))));
            Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, coreToBoss1));
            Assert.True(Game.TransitionShown(corePlayer, 0x3001u, coreToBoss1));
            Assert.True(MalachaiEncounter.AllowCoreGate(corePlayer, coreToBoss1));
            Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
            Assert.False(Game.TransitionShown(corePlayer, 0x3002u, boss1ToBoss2));

            uint p1Id = await Game.SpawnMonster(corePlayer, p1Variety, 78, MonsterRarity.Unique, 12 * 23 + 60, 1 * 23 + 60, unrisen: false);
            var p1Boss = corePlayer.Area.Monsters[p1Id];
            await MalachaiEncounter.Tick(corePlayer);

            Assert.Equal(0, p1Boss.Effects[Stat.BaseCannotBeDamaged]);
            Assert.Contains(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MapPietyAlly && !m.Hostile);

            // 100% -> 65% hit goes through TakeDamageLocked + QuestThreshold (same threshold path as Act 4).
            int hit35Pct = (int)Math.Max(1u, p1Boss.MaxLife * 35 / 100);
            p1Boss.Life = Game.TakeDamageLocked(p1Boss, hit35Pct).Life;
            Assert.True(p1Boss.Life > 0);
            Assert.True(p1Boss.ThresholdReached);
            await Game.QuestThreshold(corePlayer, p1Id, p1Boss);
            await MalachaiEncounter.Tick(corePlayer);

            Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
            Assert.True(Game.TransitionShown(corePlayer, 0x3002u, boss1ToBoss2));
            Assert.False(corePlayer.Area.Objects.Has(0x3001u));
            Assert.False(corePlayer.Area.Objects.Has(0x3002u));
            var p2Boss = Assert.Single(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MalachaiMapP2);
            Assert.Equal((20 * 23 + 50, 1 * 23 + 50), p2Boss.Walk.Position(Game.AreaTime(corePlayer)));
        }

        // 3b. Opening lethal first hit BEFORE any Tick still clamps P1 at 70%, unlocks gate, and spawns 1 P2.
        {
            var (coreLayout, _, boss1ToBoss2, _) = MakeCoreSetup();
            var corePlayer = CreateConnectedPlayer(fixture, coreLayout, new InstanceState(), 12 * 23 + 50, 1 * 23 + 50, "core-pretick-lethal");
            await MalachaiEncounter.OnPlayerEntered(corePlayer);

            uint p1Id = await Game.SpawnMonster(corePlayer, p1Variety, 78, MonsterRarity.Unique, 12 * 23 + 60, 1 * 23 + 60, unrisen: false);
            var p1Boss = corePlayer.Area.Monsters[p1Id];
            var hit = Game.TakeDamageLocked(p1Boss, 999_999_999);
            p1Boss.Life = hit.Life;
            Assert.True(p1Boss.Life > 0);
            Assert.True(p1Boss.ThresholdReached);
            await Game.QuestThreshold(corePlayer, p1Id, p1Boss);
            await MalachaiEncounter.Tick(corePlayer);

            Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
            var p2Boss = Assert.Single(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MalachaiMapP2);
            Assert.Equal((20 * 23 + 50, 1 * 23 + 50), p2Boss.Walk.Position(Game.AreaTime(corePlayer)));
        }

        // 3c. Post-Tick lethal hit & Twinned P1: first twin retiring keeps gate locked + 0 P2; second spawns 1 P2.
        {
            var (coreLayout, _, boss1ToBoss2, _) = MakeCoreSetup();
            var corePlayer = CreateConnectedPlayer(fixture, coreLayout, new InstanceState(), 12 * 23 + 50, 1 * 23 + 50, "core-twinned");
            await MalachaiEncounter.OnPlayerEntered(corePlayer);

            uint p1IdA = await Game.SpawnMonster(corePlayer, p1Variety, 78, MonsterRarity.Unique, 12 * 23 + 60, 1 * 23 + 60, unrisen: false);
            uint p1IdB = await Game.SpawnMonster(corePlayer, p1Variety, 78, MonsterRarity.Unique, 12 * 23 + 65, 1 * 23 + 60, unrisen: false);
            var p1A = corePlayer.Area.Monsters[p1IdA];
            var p1B = corePlayer.Area.Monsters[p1IdB];
            await MalachaiEncounter.Tick(corePlayer);

            p1A.Life = Game.TakeDamageLocked(p1A, 999_999_999).Life;
            Assert.True(p1A.Life > 0);
            Assert.True(p1A.ThresholdReached);
            await Game.QuestThreshold(corePlayer, p1IdA, p1A);
            await MalachaiEncounter.Tick(corePlayer);

            Assert.True(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
            Assert.DoesNotContain(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MalachaiMapP2);

            p1B.Life = Game.TakeDamageLocked(p1B, 999_999_999).Life;
            Assert.True(p1B.Life > 0);
            Assert.True(p1B.ThresholdReached);
            await Game.QuestThreshold(corePlayer, p1IdB, p1B);
            await MalachaiEncounter.Tick(corePlayer);

            Assert.False(MalachaiEncounter.IsGateLocked(corePlayer, boss1ToBoss2));
            var p2Boss = Assert.Single(corePlayer.Area.Monsters.Values, m => m.Variety?.Id == MalachaiEncounter.MalachaiMapP2);
            Assert.Equal((20 * 23 + 50, 1 * 23 + 50), p2Boss.Walk.Position(Game.AreaTime(corePlayer)));
        }

        // 3d. Idle Core polling with 300 monsters away from Malachai allocates 0 recurring bytes and deduplicates party scans.
        {
            var (coreLayout, _, _, _) = MakeCoreSetup();
            var coreInstance = new InstanceState();
            var runner = CreateConnectedPlayer(fixture, coreLayout, coreInstance, 1 * 23 + 20, 1 * 23 + 20, "core-perf1", id: 0x20000201u);
            var member2 = CreateConnectedPlayer(fixture, coreLayout, coreInstance, 1 * 23 + 22, 1 * 23 + 20, "core-perf2", id: 0x20000202u);
            var member3 = CreateConnectedPlayer(fixture, coreLayout, coreInstance, 1 * 23 + 24, 1 * 23 + 20, "core-perf3", id: 0x20000203u);

            Program.InGame.TryAdd(runner, 0);
            Program.InGame.TryAdd(member2, 0);
            Program.InGame.TryAdd(member3, 0);
            try
            {
                await MalachaiEncounter.OnPlayerEntered(runner);
                await Game.SpawnMonster(runner, p1Variety, 78, MonsterRarity.Unique, 12 * 23 + 60, 1 * 23 + 60, unrisen: false);

                var fillerVariety = Game.Monsters.Find("Metadata/Monsters/RaisedZombie/RaisedZombieStandard")!;
                for (int i = 0; i < 300; i++)
                {
                    uint mid = 0x5500u + (uint)i;
                    coreInstance.World.Area.Monsters[mid] = new SpawnedMonster("Trash",
                        runner.NewMonsterWalk(1, 2 * 23 + (i % 20), 2 * 23 + (i / 20), 0, 0, unique: false),
                        40, 10, 100)
                    {
                        ObjectId = mid,
                        Variety = fillerVariety,
                        Hostile = true,
                        Level = 78,
                    };
                }

                Game.ClaimMonsterHost(runner);
                await MalachaiEncounter.OnPlayerEntered(member2);
                await MalachaiEncounter.OnPlayerEntered(member3);
                Assert.True(Game.IsMonsterRunner(runner));
                Assert.False(Game.IsMonsterRunner(member2));
                Assert.False(Game.IsMonsterRunner(member3));
                // Warm up initial Piety ally placement + boss scan stamp before measuring steady-state idle ticks.
                await MalachaiEncounter.Tick(runner);
                await MalachaiEncounter.Tick(runner);
                await MalachaiEncounter.Tick(member2);
                await MalachaiEncounter.Tick(member3);

                long beforeRunner = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 50; i++)
                    await MalachaiEncounter.Tick(runner);
                long runnerAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeRunner;

                long beforePeers = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 50; i++)
                {
                    await MalachaiEncounter.Tick(member2);
                    await MalachaiEncounter.Tick(member3);
                }
                long peersAlloc = GC.GetAllocatedBytesForCurrentThread() - beforePeers;

                Assert.Equal(0L, runnerAlloc);
                Assert.Equal(0L, peersAlloc);
            }
            finally
            {
                await MalachaiEncounter.Leaving(member3);
                await MalachaiEncounter.Leaving(member2);
                await MalachaiEncounter.Leaving(runner);
                Program.InGame.TryRemove(member3, out _);
                Program.InGame.TryRemove(member2, out _);
                Program.InGame.TryRemove(runner, out _);
            }
        }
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

    [GameFilesFact]
    public void Act9_black_core_seed1_hub_and_organ_checkpoints_work()
    {
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf(DepravedTrinity.Area)!.Value, 1);
        Assert.NotNull(layout.Level);
        var player = new Player(layout, 1, 1)
        {
            Instance = new InstanceState(),
            Character = { Name = "Act9Seed1HubTester" },
        };
        DepravedTrinity.ConfigureRoutes(player);

        // Main gate into The Black Core (boss_2.arm) sets checkpoint to (1608, 1166) on seed 1.
        uint hubLabel = LabelHash("MalachaiArenaName1");
        var coreEntry = Assert.Single(player.Layout.AreaTransitions, p =>
            p.Transition.Label == hubLabel
            && p.Transition.Model?.EndsWith("/BellyGroundhole_area_transition.ao", StringComparison.Ordinal) == true).Transition;
        var hubArrival = Game.GateArrival(player.Layout, coreEntry);
        Game.RememberLocalGateCheckpoint(player, coreEntry, (coreEntry.GridX, coreEntry.GridY), hubArrival);
        Assert.Equal((1608, 1166, "the last local gate"), Game.ResolveCheckpoint(player, inTown: false));

        // Returning through each of the 3 organ gates updates checkpoint to that gate's hub-side arrival in boss_2.arm.
        var organReturns = player.Layout.AreaTransitions
            .Where(p => p.Transition.Label == hubLabel
                && p.Transition.SourceType == "Metadata/MiscellaneousObjects/PortalToggleable")
            .Select(p => p.Transition)
            .ToArray();
        Assert.Equal(3, organReturns.Length);
        foreach (var back in organReturns)
        {
            var arrival = Game.GateArrival(player.Layout, back);
            Game.RememberLocalGateCheckpoint(player, back, (back.GridX, back.GridY), arrival, allowUnpaired: true);
            Assert.Equal(arrival, Game.LocalGateCheckpointOf(player));
            Assert.Equal((arrival.X, arrival.Y, "the last local gate"), Game.ResolveCheckpoint(player, inTown: false));
        }

        // AreaLayouts.For prefers generated entrance over legacy LoadPoints when both are available (e.g. MapWorldsPalace).
        var palaceHash = AreaTransitionCatalog.HashOf("MapWorldsPalace") ?? 0x3335;
        var palaceLayout = AreaLayouts.For(palaceHash, 1);
        Assert.NotNull(palaceLayout.Level?.Entrance);
        Assert.Equal((palaceLayout.Level!.Entrance!.Value.X, palaceLayout.Level.Entrance.Value.Y),
            (palaceLayout.SpawnX, palaceLayout.SpawnY));
        Assert.True(palaceLayout.Walkable!(palaceLayout.SpawnX, palaceLayout.SpawnY));
    }

    readonly record struct CapturedPacket(ushort Id, uint EntityId);

    static List<CapturedPacket> ParsePackets(byte[] raw)
    {
        var list = new List<CapturedPacket>();
        int p = 0;
        while (p < raw.Length)
        {
            ushort id = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(p));
            p += 2;
            switch (id)
            {
                case InstanceProtocol.MonstersRemainingId:
                    p += 1;
                    list.Add(new(id, 0));
                    break;
                case 0x01ac:
                {
                    uint entity = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(p));
                    p += 10;
                    list.Add(new(id, entity));
                    break;
                }
                case InstanceEntities.BlockageUpdateId:
                {
                    uint entity = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(p));
                    byte blocked = raw[p + 10];
                    p += 11 + (blocked != 0 ? 1 + raw[p + 11] : 0);
                    list.Add(new(id, entity));
                    break;
                }
                case InstanceProtocol.EnterWakeZoneId:
                case InstanceProtocol.RemoveObjectId:
                {
                    uint entity = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(p));
                    p += 10;
                    list.Add(new(id, entity));
                    break;
                }
                case InstanceEntities.ComponentUpdateId:
                {
                    uint entity = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(p));
                    int len = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(p + 10));
                    p += 12 + len;
                    list.Add(new(id, entity));
                    break;
                }
                case InstanceEntities.CreateObjectId:
                {
                    uint entity = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(p));
                    int len = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(p + 14));
                    p += 16 + len;
                    list.Add(new(id, entity));
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unexpected S->C packet 0x{id:x4} at offset {p - 2}");
            }
        }
        return list;
    }

    sealed class CaptureWire : IAsyncDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        readonly TcpClient _writer = new();
        readonly TcpClient _reader;
        readonly Task<byte[]> _readTask;
        public ConnectionCiphers Ciphers { get; }
        public NetworkStream Stream => _writer.GetStream();

        public CaptureWire()
        {
            byte[] key = new byte[64];
            Ciphers = new(key, isClient: false);
            var clientCipher = new ConnectionCiphers(key, isClient: true);
            _listener.Start();
            var accept = _listener.AcceptTcpClientAsync();
            _writer.Connect(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port);
            _reader = accept.GetAwaiter().GetResult();
            _readTask = Task.Run(async () =>
            {
                var stream = _reader.GetStream();
                using var ms = new MemoryStream();
                byte[] buf = new byte[4096];
                int n;
                while ((n = await stream.ReadAsync(buf)) > 0)
                {
                    clientCipher.Receive.Process(buf.AsSpan(0, n));
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            });
        }

        public void CloseWriter()
        {
            try { _writer.Client.Shutdown(SocketShutdown.Send); } catch { }
        }

        public Task<byte[]> ReadAllAsync() => _readTask;

        public async ValueTask DisposeAsync()
        {
            CloseWriter();
            try { await _readTask; } catch { }
            _reader.Dispose();
            _writer.Dispose();
            _listener.Stop();
        }
    }
}

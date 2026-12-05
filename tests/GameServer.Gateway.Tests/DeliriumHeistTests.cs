using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Modules.Delirium;
using Xunit;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public class DeliriumHeistTests
{
    [Fact]
    public void Delirium_scarab_inputs_and_generated_maps_keep_provenance_and_prepare_once()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        DeliriumModule.LoadData();
        MapScarabContent.LoadGameData();
        var runs = MapRunCatalog.Load("data");
        var beach = AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value;
        var area = new MapDevice.MapArea(beach, "MapWorldsBeach", "Beach", 3);
        for (int n = 1; n <= 5; n++)
        {
            var type = Program.Items.Find($"Metadata/Items/Scarabs/ScarabDelirium{n}")!;
            var slot = new MapDevice.Slot(type.Hash, type.Class, type.Name, type.Row, [], 0) { BaseId = type.Id };
            var request = new MapOpening(fixture.Player, [slot], false, new(area, runs.Of([slot], Program.Items.Mods)), "");
            MapScarabContent.Describe(request);
            Assert.Contains(type.Id, Assert.Single(request.UnhandledContent));
            DeliriumScarabs.Opening(request);
            Assert.Empty(request.UnhandledContent);
            Assert.NotNull(request.Opening);
        }
        Assert.True(DeliriumScarabs.Eligible(beach, new Dictionary<uint, int> { [Stat.MapDisableLeagues] = 1 }));
        Assert.False(DeliriumScarabs.Eligible(beach, new Dictionary<uint, int> { [Stat.MapDisableLeagues] = 1 << LeagueChances.Delirium }));
        Assert.Equal(60, DeliriumScarabs.MonsterDepth(40, 50));
        Assert.Equal(100, DeliriumScarabs.MonsterDepth(80, 50));
        var normal = new DeliriumMirrorEncounter.MirrorState { Stage = DeliriumMirrorEncounter.MirrorStage.Active, Rewards = [0] };
        var mania = new DeliriumMirrorEncounter.MirrorState { Stage = DeliriumMirrorEncounter.MirrorStage.Active, Rewards = [0] };
        normal.RecordKill(MonsterRarity.Rare, 0);
        mania.RecordKill(MonsterRarity.Rare, 0, 100);
        Assert.Equal(2 * normal.KillPoints, mania.KillPoints);

        var map = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Maps/MapKeyTier3")!);
        var rng = new Random(505);
        for (int i = 0; i < 25; i++)
        {
            var enchanted = DeliriumScarabs.Enchant(map, Program.Items, 100, rng);
            var layers = Assert.Single(enchanted.Mods, m => Program.Items.Mods.ByHash(m.Hash)?.Id == "AfflictionMapDeliriumStacks");
            Assert.InRange(layers.Values[0], 20, 100);
            Assert.Equal(0, layers.Values[0] % 20);
            Assert.Equal(layers.Values[0] / 20 + 1, enchanted.Mods.Count);
            Assert.All(enchanted.Mods, m => Assert.Single(m.Values));
            Assert.Same(enchanted, DeliriumScarabs.Enchant(enchanted, Program.Items, 100, rng));
            Assert.NotEmpty(enchanted.Payload());
        }
        Assert.Same(map, DeliriumScarabs.Enchant(map, Program.Items, 0, rng));
        var unique = map with { Rarity = ItemRarity.Unique };
        Assert.Same(unique, DeliriumScarabs.Enchant(unique, Program.Items, 100, rng));
        int calls = 0;
        using var hook = GameEvents.GroundItemPreparing.Add("Game", (_, item) =>
        {
            calls++;
            return DeliriumScarabs.Enchant(item, Program.Items, 100, rng);
        });
        var ground = new WorldItemObject(1, 1, map);
        var store = fixture.Player.Instance.Ground;
        uint id = store.Add(ground, fixture.Player);
        Assert.Same(ground, store.Get(id));
        Assert.NotEmpty(ground.Item.Mods);
        store.Take(id);
        store.Add(ground, fixture.Player);
        var copy = new WorldItemObject(4, 1, map);
        store.Add(copy, fixture.Player);
        Assert.Same(ground.Item, copy.Item);
        var dropped = new WorldItemObject(2, 1, map) { PlayerDropped = true };
        store.Add(dropped, fixture.Player);
        var restored = new WorldItemObject(3, 1, map);
        store.Restore(123, restored, fixture.Player, true);
        Assert.Same(map, dropped.Item);
        Assert.Same(map, restored.Item);
        Assert.Equal(1, calls);
        var value = new WorldItemObject(9, 9, map);
        var equivalent = value with { };
        int hash = value.GetHashCode(), attempts = 0;
        Parallel.For(0, 32, _ => value.Prepare(item => { Interlocked.Increment(ref attempts); return item; }));
        Assert.Equal(1, attempts);
        Assert.Equal(equivalent, value);
        Assert.Equal(hash, value.GetHashCode());
    }

    [Fact]
    public void Delirium_mirror_ruleset_encoding_progress_and_fog_math()
    {
        AfflictionRuleset.LoadGameData();
        Assert.Equal((byte)102, AfflictionRuleset.EncounterRow);
        Assert.Equal((byte)52, AfflictionRuleset.PreloadGroup);
        Assert.Equal((byte)103, AfflictionRuleset.Row);
        Assert.Equal(Convert.FromHexString("00DF0104A90040000000"), AfflictionRuleset.FogEnvironment(true));
        Assert.Equal(Convert.FromHexString("00DF0104A900C0000000"), AfflictionRuleset.FogEnvironment(false));

        var beach = new AreaStatsRequest("Exile", "Standard", AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value, null)
        {
            Seed = 314159,
            AreaStats = new Dictionary<uint, int> { [Stat.MapAfflictionLeague] = 1 },
        };
        var terrain = Assert.Single(DeliriumMirrorEncounter.PlanTerrain(beach)!);
        Assert.Equal(2161, terrain.Plugin);
        Assert.Equal(new byte[] { 0 }, terrain.State);
        Assert.True(GameServer.Data.Terrain.Generation.LevelGenerator.SupportsPluginState(terrain.Plugin, terrain.State, null, null));
        Assert.False(GameServer.Data.Terrain.Generation.LevelGenerator.SupportsPluginState(terrain.Plugin, [1], null, null));
        Assert.Null(DeliriumMirrorEncounter.PlanTerrain(beach with
            { AreaStats = new Dictionary<uint, int> { [Stat.MapDisableDeliriumFromChance] = 1 } }));
        Assert.Null(DeliriumMirrorEncounter.PlanTerrain(beach with
            { AreaStats = new Dictionary<uint, int> { [Stat.MapAfflictionLeague] = 1, [Stat.MapDisableLeagues] = 1 << LeagueChances.Delirium } }));

        var islands = new AreaLayout(beach.Area, "MapWorldsBeach", 138, 69, 20, 24,
            (x, y) => x >= 0 && x < 138 && y >= 0 && y < 69 && (x < 30 || x > 75), []);
        var regions = MirrorFogRegions.Build(islands, 20, 24);
        Assert.Equal(2, regions.Length);
        Assert.Equal((20, 24, 0f), (regions[0].OriginX, regions[0].OriginY, regions[0].DistanceOffset));
        Assert.True(regions[0].MaxX < regions[1].MinX && regions[1].DistanceOffset > 0);

        var encounter = new DeliriumMirrorEncounter();
        var player = new Player(islands, 1, beach.Seed) { Instance = new() };
        Assert.Empty(encounter.BeforeEnterMessages(player));
        Assert.Null(encounter.EntryObject(player));
        player.Instance.TerrainPluginStates(() => [terrain]);
        player.Instance.AreaStats(() => beach.AreaStats!);
        var entry = Assert.Single(encounter.BeforeEnterMessages(player));
        var mirror = encounter.For(player);
        Assert.NotEqual(0u, mirror.EntityId);
        var birth = encounter.EntryObject(player)!.Value;
        Assert.Equal((mirror.EntityId, DeliriumMirrorEncounter.MirrorPath), (birth.Id, birth.Type));
        Assert.Equal(2, birth.Object.Blob()[0]);
        Assert.Empty(birth.Object.StateMachine!.Overridden);
        Assert.Equal(AfflictionRuleset.EncounterSnapshot(false, false, -1.8f, -1.8f, float.PositiveInfinity,
            0, false, mirror.MirrorX, mirror.MirrorY, mirror.EntityId, mirror.Regions!, []), entry.Message);
        var peer = new Player(islands, 2, beach.Seed) { Instance = player.Instance };
        Assert.Equal(entry.Message, Assert.Single(encounter.BeforeEnterMessages(peer)).Message);
        Assert.Equal(birth.Id, encounter.EntryObject(peer)!.Value.Id);
        var reloaded = new DeliriumMirrorEncounter();
        Assert.Equal(entry.Message, Assert.Single(reloaded.BeforeEnterMessages(peer)).Message);
        Assert.Equal(birth.Id, reloaded.EntryObject(peer)!.Value.Id);

        var saved = System.Text.Json.Nodes.JsonNode.Parse(player.Instance.ContentState["Delirium.Mirror"])!;
        saved["Stage"] = (int)DeliriumMirrorEncounter.MirrorStage.Active;
        saved["OuterElapsed"] = 27f;
        saved["InnerElapsed"] = 2f;
        saved["InnerWaveSent"] = true; // Maps saved by the previous implementation.
        player.Instance.ContentState["Delirium.Mirror"] = saved.ToJsonString();
        var resumed = Assert.Single(new DeliriumMirrorEncounter().BeforeEnterMessages(peer)).Message;
        Assert.Equal(27f, BinaryPrimitives.ReadSingleLittleEndian(resumed.AsSpan(7)));
        Assert.Equal(float.PositiveInfinity, BinaryPrimitives.ReadSingleLittleEndian(resumed.AsSpan(15)));

        var region = new AfflictionRuleset.FogRegion(0, 0, 200, 200, 50, 60, 0f);
        var tile = new AfflictionRuleset.RewardTile(Type: 0, Current: 12, Max: 18, Count: 2);
        byte[] snap = AfflictionRuleset.EncounterSnapshot(
            active: true, ended: false, outerElapsed: 3.5f, innerElapsed: 0f,
            innerDelay: float.PositiveInfinity, pauseTimer: 0f, paused: false,
            mirrorX: 50, mirrorY: 60, mirrorEntityId: 0x42, [region], [tile])!;

        // S->C 0x02c9 header: u16 BE 0x02c9, u8 row (102), compact-uint payload length (75 = 33 + 28 + 1 + 13).
        Assert.Equal(InstanceRulesets.DataId, BinaryPrimitives.ReadUInt16BigEndian(snap.AsSpan(0, 2)));
        Assert.Equal(102, snap[2]);
        Assert.Equal(75, snap[3]);
        Assert.Equal(0, snap[4]); // mode 0
        Assert.Equal(1, snap[5]); // active
        Assert.Equal(0, snap[6]); // ended
        Assert.Equal(3.5f, BinaryPrimitives.ReadSingleLittleEndian(snap.AsSpan(7, 4)));
        Assert.Equal(float.PositiveInfinity, BinaryPrimitives.ReadSingleLittleEndian(snap.AsSpan(15, 4)));
        Assert.Equal(50, BinaryPrimitives.ReadInt32LittleEndian(snap.AsSpan(24, 4)));
        Assert.Equal(60, BinaryPrimitives.ReadInt32LittleEndian(snap.AsSpan(28, 4)));
        Assert.Equal(0x42u, BinaryPrimitives.ReadUInt32LittleEndian(snap.AsSpan(32, 4)));
        Assert.Equal(1, snap[36]); // 1 region
        Assert.Equal(1, snap[65]); // 1 reward tile
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(snap.AsSpan(75, 4))); // count

        byte[] pause = AfflictionRuleset.EncounterPause(4.5f, paused: true)!;
        Assert.Equal(102, pause[2]);
        Assert.Equal(6, pause[3]);
        Assert.Equal(2, pause[4]); // mode 2
        Assert.Equal(4.5f, BinaryPrimitives.ReadSingleLittleEndian(pause.AsSpan(5, 4)));
        Assert.Equal(1, pause[9]);

        // MirrorState kill progression, reward tier cycling, tile unlock, and fog containment.
        var state = new DeliriumMirrorEncounter.MirrorState
        {
            Stage = DeliriumMirrorEncounter.MirrorStage.Active,
            MirrorX = 50,
            MirrorY = 60,
            OuterElapsed = 5f,
            Wave = MirrorFogWave.For(68, new Dictionary<uint, int>()),
            DepthPercent = 40,
            Rewards = [0],
        };
        Assert.True(state.IsCellInFog(70, 60));
        Assert.False(state.IsCellInFog(800, 800));
        Assert.Equal(679f, state.Wave.OuterRadius(7), 3);
        Assert.Equal(1559f, state.Wave.OuterRadius(27), 3);
        Assert.Equal(16.31f, state.Wave.InnerRadius(27), 3);
        state.OuterElapsed = 27;
        Assert.True(state.IsCellInFog(400, 400));
        Assert.False(state.IsCellInFog(55, 60));
        var delayed = MirrorFogWave.For(68, new Dictionary<uint, int>
            { [Stat.MapAfflictionSecondaryWaveDelayMsPlus] = 2000, [Stat.MapAfflictionSecondaryWaveAccelerationPlusPct] = 100 });
        Assert.Equal(14.5f, delayed.InnerRadius(27), 3);
        Assert.Equal(0f, MirrorFogWave.For(68, new Dictionary<uint, int> { [Stat.MapDeliriumFogNeverDissipates] = 1 }).InnerRadius(120));
        for (int i = 0; i < 20; i++) state.RecordKill(MonsterRarity.Rare, progressBonusPct: 0);
        Assert.True(state.RewardCounts[0] >= 3);
        Assert.True(state.Rewards.Length >= 2);
        Assert.True(state.Splinters > 0);

        // Tile 25 (Delirium) includes Cluster Jewels plus active Kalguuran (Perandus) and Challenging (Metamorphosis)
        // Delirium Orbs, and excludes retired Harbinger/Prophecies/HardMode orbs.
        var noGems = new HashSet<int>();
        Assert.Contains(Program.Items.All, t => t.Cluster is not null && DeliriumModule.Eligible(25, t, noGems));
        Assert.True(DeliriumModule.Eligible(25, Program.Items.Find("Metadata/Items/Currency/CurrencyAfflictionOrbPerandus")!, noGems));
        Assert.True(DeliriumModule.Eligible(25, Program.Items.Find("Metadata/Items/Currency/CurrencyAfflictionOrbMetamorphosis")!, noGems));
        Assert.False(DeliriumModule.Eligible(25, Program.Items.Find("Metadata/Items/Currency/CurrencyAfflictionOrbHarbinger")!, noGems));
        CheckMirrorKillProgress();
    }

    static void CheckMirrorKillProgress()
    {
        DeliriumMirrorEncounter.MirrorState State(bool delirious = false) => new()
        {
            Stage = DeliriumMirrorEncounter.MirrorStage.Active,
            DepthPercent = 40,
            InitialRewards = 1,
            IsDeliriousMap = delirious,
            Rewards = [0],
            RewardPoints = [0],
            RewardCounts = [0],
        };
        var near = State();
        var far = State();
        var delirious = State(delirious: true);
        near.RecordKill(MonsterRarity.Unique, 0, 0, (16, 0));
        far.RecordKill(MonsterRarity.Unique, 0, 0, (320, 0));
        delirious.RecordKill(MonsterRarity.Unique, 0, 0, (320, 0));
        Assert.Equal(14, near.KillPoints);
        Assert.Equal(21, far.KillPoints);
        Assert.Equal(16, delirious.KillPoints);

        var progress = State();
        progress.RewardCounts[0] = 2;
        progress.RewardPoints[0] = progress.GoalForTile(0) - 1;
        progress.RecordKill(MonsterRarity.Normal, 0, 0, (16, 0));
        Assert.Equal([3, 1], progress.RewardCounts);
        Assert.Equal(0, progress.RewardPoints[1]);
        var completion = State();
        completion.UnlockRewardTiles(2);
        Assert.Equal([0, 0], completion.RewardCounts);
    }

    [Fact]
    public async Task Heist_module_registers_planning_packets_and_cleans_up_on_unload()
    {
        string moduleDir = Path.GetFullPath("Modules/Core/Content/Heist");
        Assert.True(File.Exists(Path.Combine(moduleDir, "bin", "heist.dll")), $"Expected built Heist module in {moduleDir}");

        // Load Heist (+ its Game dependency) via ModHost and verify its packet subscriptions register cleanly.
        using (var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Heist"]) })
        {
            host.Start(watch: false);
            Assert.True(host.IsLoaded("Heist"));
            Assert.True(GameEvents.WantsPacket(InstanceHeist.SignContractId));
            Assert.True(GameEvents.WantsPacket(InstanceHeist.RevealBlueprintId));
            Assert.True(GameEvents.WantsPacket(InstanceHeist.ConfirmBlueprintId));
            Assert.True(GameEvents.WantsPacket(InstanceHeist.SetBlueprintCrewId));

            using var fixture = new TriggeredSummonTests.Fixture();
            var player = fixture.Player;
            player.Use(player.Layout with { Id = "HeistHub" });
            player.LeagueModule = new(new GameServer.Core.Accounts.League("heist-review", "Standard", false, false), new HashSet<string>(["Game", "Heist"]));
            var items = Game.ItemsOf(player);
            const byte planningRow = 55;
            var blueprint = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Heist/HeistBlueprintMines")!) with
            {
                HeistBlueprint = new(1, 68, 0, false, [new HeistWing(true, [], [], [])])
            };
            var planned = items.Add(planningRow, 0, 0, blueprint);
            var markers = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Heist/HeistCoin")!) with { StackSize = 2000 };
            var coins = items.Add(PlayerInventories.MainInventory, 1, 0, markers);
            Assert.True(await GameEvents.AnyPacket(player, InstanceHeist.ConfirmBlueprintId, [0x02, 0x7e]));
            Assert.Equal(planned, Assert.Single(items.Items(planningRow)));
            Assert.Equal(coins, Assert.Single(items.Items(PlayerInventories.MainInventory), i => i.Id == coins.Id));
        }
        Assert.False(GameEvents.WantsPacket(InstanceHeist.SignContractId));
        Assert.False(GameEvents.WantsPacket(InstanceHeist.RevealBlueprintId));
        Assert.False(GameEvents.WantsPacket(InstanceHeist.ConfirmBlueprintId));
        Assert.False(GameEvents.WantsPacket(InstanceHeist.SetBlueprintCrewId));

        // Verify client.db Heist tables match the protocol and Stat.* assumptions.
        var npcs = ClientTables.Table("HeistNPCs").Take(InstanceHeist.RogueCount).ToArray();
        Assert.Equal(InstanceHeist.RogueCount, npcs.Length);
        Assert.All(npcs, r => Assert.False(string.IsNullOrEmpty(r.Text("AOFile"))));
        Assert.Equal(3, ClientTables.Table("HeistRevealingNPCs").Count);
        var jobs = ClientTables.Table("HeistJobs");
        Assert.Equal(9, jobs.Count);
        for (int j = 0; j < 9; j++)
            Assert.Equal((int)(Stat.HeistJobLockpickingLevelPlus + j) - 1, jobs[j].IntOrNull("Level_StatsKey"));
    }

    [Fact]
    public async Task Heist_locker_0x00fc_quick_moves_and_0x002a_enforces_layout_regions()
    {
        Assert.Equal(8, ClientPackets.Find(InstanceHeist.LockerMoveId)?.FixedLength);
        var decoded = InstanceHeist.ReadLockerMove([0x00, 0xfc, 0x00, 0x00, 0x00, 0x2a, 0x01, 0x01]);
        Assert.Equal(new InstanceItems.LeagueWindowMove(42u, FromExpanded: true, Into: true), decoded);

        using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Heist"]) };
        host.Start(watch: false);
        Assert.True(GameEvents.WantsPacket(InstanceHeist.LockerMoveId));

        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.LeagueModule = new(new League("heist-locker", "Standard", false, false), new HashSet<string>(["Game", "Heist"]));
        var sent = new List<byte[]>();
        player.Connection.Outbox = (bytes, _) => { sent.Add(bytes); return Task.CompletedTask; };
        var items = Game.ItemsOf(player);
        const byte lockerRow = 56;
        uint lockerInvId = PlayerInventories.InventoryId(lockerRow);

        var bpItem = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Heist/HeistBlueprintMines")!);
        var bp = items.Add(PlayerInventories.MainInventory, 0, 0, bpItem);
        byte[] IntoPkt(uint id, bool expanded = false, bool into = true)
        {
            byte[] p = [0x00, 0xfc, 0, 0, 0, 0, (byte)(expanded ? 1 : 0), (byte)(into ? 1 : 0)];
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(2, 4), id);
            return p;
        }

        // Closed locker refuses 0x00fc without moving.
        Assert.True(await GameEvents.AnyPacket(player, InstanceHeist.LockerMoveId, IntoPkt(bp.Id)));
        Assert.Single(items.Items(PlayerInventories.MainInventory), i => i.Id == bp.Id);
        Assert.Empty(items.Items(lockerRow));
        Assert.Empty(sent);

        // Open locker: BlueprintMines lands in its HeistStorageLayout region (11, 6, 11, 6) and emits a 0x00bf pair.
        player.ModuleWindow = "heist";
        Assert.True(await GameEvents.AnyPacket(player, InstanceHeist.LockerMoveId, IntoPkt(bp.Id)));
        Assert.DoesNotContain(items.Items(PlayerInventories.MainInventory), i => i.Id == bp.Id);
        var storedBp = Assert.Single(items.Items(lockerRow));
        Assert.Equal((bp.Id, (byte)11, (byte)6), (storedBp.Id, storedBp.X, storedBp.Y));
        Assert.Equal(2, sent.Count);
        Assert.All(sent, pkt => Assert.Equal(InstanceItems.InventoryChangeId, BinaryPrimitives.ReadUInt16BigEndian(pkt)));
        sent.Clear();

        // Rogue's Markers stack onto an existing stack inside region (99, 0, 7, 3) first.
        var coinType = Program.Items.Find("Metadata/Items/Heist/HeistCoin")!;
        var existingCoins = items.Add(lockerRow, 99, 0, ItemCatalog.Create(coinType) with { StackSize = 50 });
        var bagCoins = items.Add(PlayerInventories.MainInventory, 0, 0, ItemCatalog.Create(coinType) with { StackSize = 25 });
        Assert.True(await GameEvents.AnyPacket(player, InstanceHeist.LockerMoveId, IntoPkt(bagCoins.Id)));
        Assert.DoesNotContain(items.Items(PlayerInventories.MainInventory), i => i.Id == bagCoins.Id);
        var merged = Assert.Single(items.Items(lockerRow), i => i.Id == existingCoins.Id);
        Assert.Equal((ushort)75, merged.Item.StackSize);
        Assert.Equal(2, sent.Count);

        // Ctrl+click out of the locker returns the blueprint to MainInventory.
        Assert.True(await GameEvents.AnyPacket(player, InstanceHeist.LockerMoveId, IntoPkt(storedBp.Id, into: false)));
        Assert.Single(items.Items(PlayerInventories.MainInventory), i => i.Id == bp.Id);
        Assert.DoesNotContain(items.Items(lockerRow), i => i.Id == bp.Id);

        // Manual 0x002a drops enforce HeistStorageLayout regions, guard uint overflow, and reject non-Heist items.
        items.Add(PlayerInventories.Cursor, 0, 0, bpItem);
        Assert.True(await GameEvents.AnyInventoryPlace(player, new InstanceItems.PlaceItem(lockerInvId, 0, 0, 0, 0, 0, 0)));
        Assert.True(await GameEvents.AnyInventoryPlace(player, new InstanceItems.PlaceItem(lockerInvId, 22, 6, 0, 0, 0, 0)));
        Assert.True(await GameEvents.AnyInventoryPlace(player, new InstanceItems.PlaceItem(lockerInvId, int.MaxValue, 6, 0, 0, 0, 0)));
        Assert.True(await GameEvents.AnyInventoryPlace(player, new InstanceItems.PlaceItem(lockerInvId, uint.MaxValue, 6, 0, 0, 0, 0)));
        Assert.False(await GameEvents.AnyInventoryPlace(player, new InstanceItems.PlaceItem(lockerInvId, 11, 6, 0, 0, 0, 0)));
        Assert.Null(GameEvents.FirstInventoryRefusal(player, lockerRow, bpItem));

        var scroll = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyIdentification")!);
        var questContract = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Heist/QuestContracts/HeistContractTutorial")!);
        Assert.NotNull(GameEvents.FirstInventoryRefusal(player, lockerRow, scroll));
        Assert.NotNull(GameEvents.FirstInventoryRefusal(player, lockerRow, questContract));
    }

    [Fact]
    public async Task Delirium_mirror_coop_broadcasts_encrypt_independently_per_peer_and_keep_last_tiles_plaintext()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        using var context = new MirrorTestContext();
        AfflictionRuleset.LoadGameData();
        var encounter = new DeliriumMirrorEncounter();
        encounter.Attach(context);

        var beachHash = AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value;
        var beachStats = new AreaStatsRequest("Exile", "Standard", beachHash, null)
        {
            Seed = 314159,
            AreaStats = new Dictionary<uint, int>
            {
                [Stat.MapAfflictionLeague] = 1, [Stat.MapAfflictionEncounterRewardTypesPlus] = 2,
                [Stat.MapAfflictionContainsBosses] = 1,
                [Stat.MapAfflictionPctChanceAdditionalRewardOnAfflictionUniqueMonsterKilled] = 100,
                [Stat.MapDeliriumMonsterClusterJewelDropChancePermyriad] = 500,
            },
        };
        var terrain = Assert.Single(DeliriumMirrorEncounter.PlanTerrain(beachStats)!);
        var layout = new AreaLayout(beachHash, "MapWorldsBeach", 138, 69, 20, 24, (_, _) => true, []);
        var instance = new InstanceState();
        instance.TerrainPluginStates(() => [terrain]);
        instance.AreaStats(() => beachStats.AreaStats!);
        var league = new LeagueRuntime(new League("delirium-coop", "Standard", false, false),
            new HashSet<string>(["Game", "Delirium"]));

        static async Task<(Player Player, TcpListener Listener, TcpClient Writer, TcpClient Reader, MemoryStream Capture, Task Drain)>
            OpenPeer(uint id, string name, byte keyFill, AreaLayout area, InstanceState inst, LeagueRuntime lr)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var accept = listener.AcceptTcpClientAsync();
            var writer = new TcpClient();
            await writer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var reader = await accept;
            var capture = new MemoryStream();
            var drain = reader.GetStream().CopyToAsync(capture);
            var key = Enumerable.Repeat(keyFill, 64).ToArray();
            var player = new Player(area, id, 314159)
            {
                Instance = inst,
                PlayerLife = 1000,
                LeagueModule = lr,
                Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
                Pools = new(90, 1000, 1000, 2, 0),
                Connection =
                {
                    LockstepClient = false,
                    PlayerSent = true,
                    Session = new(name, writer.GetStream(), new ConnectionCiphers(key, false)),
                },
            };
            player.Connection.Outbox = (bytes, log) => Program.Send(player, bytes, log);
            player.Clock.Start();
            inst.AddPlayer(player);
            Program.InGame[player] = 0;
            return (player, listener, writer, reader, capture, drain);
        }

        var peer1 = await OpenPeer(1, "DeliriumCoop1-" + Guid.NewGuid().ToString("N"), 0x11, layout, instance, league);
        var peer2 = await OpenPeer(2, "DeliriumCoop2-" + Guid.NewGuid().ToString("N"), 0x22, layout, instance, league);
        try
        {
            Assert.NotEmpty(encounter.BeforeEnterMessages(peer1.Player));
            Assert.NotEmpty(encounter.BeforeEnterMessages(peer2.Player));
            Assert.Equal(["IsMapOwner"], encounter.QuestFlags(peer1.Player));
            Assert.Contains(2020, Game.PlayerQuestFlags(peer1.Player));
            var fragmentRewards = DeliriumModule.RollMirrorRewards(peer1.Player, 84,
                Enumerable.Repeat(13, 80).ToArray(), Enumerable.Repeat(1, 80).ToArray(), 0);
            Assert.NotEmpty(fragmentRewards);
            Assert.All(fragmentRewards, item => Assert.True(Program.Items.Stash.Holds(StashRules.Fragment, item.TypeHash)));
            var state = encounter.For(peer1.Player);

            // Walk peer1 onto the mirror so OnTick activates it and broadcasts fog, ruleset snapshot, and animation.
            peer1.Player.Walk.Place(state.MirrorX, state.MirrorY, Game.AreaTime(peer1.Player));
            peer2.Player.Walk.Place(state.MirrorX, state.MirrorY, Game.AreaTime(peer2.Player));
            await encounter.OnTick(peer1.Player, 0.1);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);
            Assert.Equal(3, state.Rewards.Length);
            Assert.Equal(2, state.Bosses.Count);
            // Two batches overlap while the first waits at a real connection's send gate.
            var concurrent = new DeliriumMirrorEncounter.MirrorState { Stage = DeliriumMirrorEncounter.MirrorStage.Active, Level = 70 };
            var spawn = typeof(DeliriumMirrorEncounter).GetMethod("SpawnPack", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var sendGate = Program.SendGates.GetValue(peer1.Player.Connection.Session.Ciphers, _ => new SemaphoreSlim(1, 1));
            await sendGate.WaitAsync();
            Task batch1, batch2;
            try
            {
                batch1 = (Task)spawn.Invoke(encounter, [peer1.Player, concurrent])!;
                Assert.False(batch1.IsCompleted);
                batch2 = (Task)spawn.Invoke(encounter, [peer1.Player, concurrent])!;
            }
            finally { sendGate.Release(); }
            await Task.WhenAll(batch1, batch2);
            Assert.Equal(5, concurrent.Spawned);
            Assert.Equal(new[] { SimulacrumRules.Kosis, SimulacrumRules.Omniphobia }.Order(), concurrent.Bosses.Values.Order());
            foreach (uint id in concurrent.Monsters)
            {
                peer1.Player.Area.Monsters.Remove(id);
                instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            var mirrorMonster = state.Monsters.Where(id => !state.Bosses.ContainsKey(id))
                .Select(id => peer1.Player.Area.Monsters[id]).First();
            // A killing skill can consume the body before loot is rolled.
            Assert.True(peer1.Player.Area.Monsters.Remove(mirrorMonster.ObjectId));
            try
            {
                Assert.Empty(RollMirrorClusters(500));
                Assert.NotNull(Program.Items.Find(Assert.Single(RollMirrorClusters(499)))?.Cluster);
            }
            finally { peer1.Player.Area.Monsters[mirrorMonster.ObjectId] = mirrorMonster; }

            string[] RollMirrorClusters(int permyriad)
            {
                DropRoll? observed = null;
                using var hook = GameEvents.Drops.Add("Game", (DropRoll drop) =>
                {
                    observed = drop;
                    encounter.OnDrop(drop, new MirrorClusterRoll(permyriad));
                });
                var at = mirrorMonster.Walk.Position(Game.AreaTime(peer1.Player));
                Game.RollKillLoot(peer1.Player, mirrorMonster, at, new Random(47));
                Assert.NotNull(observed);
                Assert.Same(mirrorMonster, observed.SourceMonster);
                return observed.RolledItems.ToArray();
            }

            foreach (uint id in state.Bosses.Keys)
            {
                var boss = peer1.Player.Area.Monsters[id];
                Assert.Equal(MonsterRarity.Unique, boss.Rarity);
                // Solo reentry restores a surviving body under a different world id.
                peer1.Player.Area.Monsters.Remove(id);
                instance.World.MonsterOrigins.TryRemove(id, out _);
                uint rebound = await Game.RestoreMonster(peer1.Player, boss.Variety!,
                    new(boss.Variety!.Row, boss.Level, boss.Rarity, true, layout.SpawnX + 10, layout.SpawnY + 10, boss.Life) { Mods = boss.Mods });
                Assert.NotEqual(id, rebound);
                var kill = new KillContext(peer1.Player, peer1.Player.Area.Monsters[rebound], state.Bosses[id], (layout.SpawnX, layout.SpawnY));
                encounter.OnKill(kill);
                int after = state.KillPoints;
                encounter.OnKill(kill);
                Assert.Equal(after, state.KillPoints);
            }
            Assert.Equal(5, state.Rewards.Length);
            Assert.Equal(5, state.Rewards.Distinct().Count());
            var resumedEncounter = new DeliriumMirrorEncounter();
            resumedEncounter.Attach(context);
            Assert.NotEmpty(resumedEncounter.BeforeEnterMessages(peer2.Player));
            Assert.Equal(2, resumedEncounter.For(peer2.Player).RewardedBosses.Count);
            Assert.Equal(2, resumedEncounter.For(peer2.Player).RewardedBossVarieties.Count);
            Assert.Equal(2, resumedEncounter.For(peer2.Player).SpawnedBosses.Count);

            // An active league encounter pauses the fog timer and marks FogPaused while engaged.
            bool pausedLeague = true;
            using (Game.RegisterDeliriumPauseSource(_ => pausedLeague))
            {
                float pausedElapsed = state.OuterElapsed;
                await encounter.OnTick(peer1.Player, 2.0);
                Assert.Equal(pausedElapsed, state.OuterElapsed);
                Assert.True(state.FogPaused);
                pausedLeague = false;
                await encounter.OnTick(peer1.Player, 1.0);
                Assert.True(state.OuterElapsed > pausedElapsed);
                Assert.False(state.FogPaused);
            }

            // Dirty reward tiles past 3 and push OuterElapsed past trailing clear so both peers leave fog and receive 0x02c9 + 0x0163.
            for (int i = 0; i < 80; i++) state.RecordKill(MonsterRarity.Unique, progressBonusPct: 0);
            Assert.True(state.Rewards.Length >= 5);
            state.OuterElapsed = 200f;
            await encounter.OnTick(peer1.Player, 0.25);

            // End encounter via skip request so EndEncounter broadcasts hide-timer, fog-out, and ended snapshot.
            await encounter.OnEndRequested(peer1.Player);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Ended, state.Stage);

            peer1.Player.Closed = true;
            peer2.Player.Closed = true;
            peer1.Writer.Dispose();
            peer2.Writer.Dispose();
            await peer1.Drain;
            await peer2.Drain;

            byte[] wire1 = peer1.Capture.ToArray();
            byte[] wire2 = peer2.Capture.ToArray();
            new ConnectionCiphers(Enumerable.Repeat((byte)0x11, 64).ToArray(), true).Receive.Process(wire1);
            new ConnectionCiphers(Enumerable.Repeat((byte)0x22, 64).ToArray(), true).Receive.Process(wire2);

            Assert.NotNull(state.LastTiles);
            Assert.Equal(InstanceRulesets.DataId, BinaryPrimitives.ReadUInt16BigEndian(state.LastTiles.AsSpan(0, 2)));
            Assert.Equal(AfflictionRuleset.EncounterRow!.Value, state.LastTiles[2]);

            byte[] fogIn = AfflictionRuleset.FogEnvironment(true)!;
            byte[] fogOut = AfflictionRuleset.FogEnvironment(false)!;
            byte[] countdown = InstanceTimers.MissionTimer(InstanceTimers.MissionTimerType.Affliction, 5);
            byte[] hideTimer = InstanceTimers.HideMissionTimer(InstanceTimers.MissionTimerType.Affliction);
            foreach (byte[] wire in new[] { wire1, wire2 })
            {
                Assert.True(wire.AsSpan().IndexOf(fogIn) >= 0);
                Assert.True(wire.AsSpan().IndexOf(state.LastTiles) >= 0);
                Assert.True(wire.AsSpan().IndexOf(countdown) >= 0);
                Assert.True(wire.AsSpan().IndexOf(hideTimer) >= 0);
                Assert.True(wire.AsSpan().IndexOf(fogOut) >= 0);
            }
        }
        finally
        {
            Program.InGame.TryRemove(peer1.Player, out _);
            Program.InGame.TryRemove(peer2.Player, out _);
            peer1.Player.Closed = true;
            peer2.Player.Closed = true;
            peer1.Writer.Dispose();
            peer2.Writer.Dispose();
            peer1.Reader.Dispose();
            peer2.Reader.Dispose();
            peer1.Listener.Stop();
            peer2.Listener.Stop();
        }
    }

    static async Task<(DeliriumMirrorEncounter Encounter, InstanceState Instance, Player Player, TcpListener Listener, TcpClient Writer, TcpClient Reader, MemoryStream Capture, Task Drain, byte[] Key, MirrorTestContext Context)>
        OpenDeliriumPlayer(string namePrefix, uint seed, byte keyFill, uint life, Dictionary<uint, int>? areaStatsOverride = null)
    {
        AfflictionRuleset.LoadGameData();
        var context = new MirrorTestContext();
        var encounter = new DeliriumMirrorEncounter();
        encounter.Attach(context);

        var beachHash = AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value;
        var areaStats = areaStatsOverride ?? new Dictionary<uint, int> { [Stat.MapAfflictionLeague] = 1 };
        var beachStats = new AreaStatsRequest("Exile", "Standard", beachHash, null)
        {
            Seed = seed,
            AreaStats = areaStats,
        };
        var terrain = Assert.Single(DeliriumMirrorEncounter.PlanTerrain(beachStats)!);
        var layout = new AreaLayout(beachHash, "MapWorldsBeach", 138, 69, 20, 24, (_, _) => true, []);
        var instance = new InstanceState();
        instance.TerrainPluginStates(() => [terrain]);
        instance.AreaStats(() => beachStats.AreaStats!);
        var league = new LeagueRuntime(new League(namePrefix, "Standard", false, false),
            new HashSet<string>(["Game", "Delirium"]));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = listener.AcceptTcpClientAsync();
        var writer = new TcpClient();
        await writer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var reader = await accept;
        var capture = new MemoryStream();
        var drain = reader.GetStream().CopyToAsync(capture);
        var key = Enumerable.Repeat(keyFill, 64).ToArray();
        var player = new Player(layout, 1, seed)
        {
            Instance = instance,
            PlayerLife = life,
            LeagueModule = league,
            Character = { Name = $"{namePrefix}-{Guid.NewGuid():N}", Experience = CharacterStats.ExperienceFor(90) },
            Pools = new(90, life, life, 2, 0),
            Connection =
            {
                LockstepClient = false,
                PlayerSent = true,
                Session = new(namePrefix, writer.GetStream(), new ConnectionCiphers(key, false)),
            },
        };
        player.Connection.Outbox = (bytes, log) => Program.Send(player, bytes, log);
        player.Clock.Start();
        instance.AddPlayer(player);
        Program.InGame[player] = 0;
        return (encounter, instance, player, listener, writer, reader, capture, drain, key, context);
    }

    [Fact]
    public async Task Delirium_environments_pause_and_volatile_pods_work_together()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var peer = await OpenDeliriumPlayer("DeliriumEnv", 424242, 0x33, 2000);
        using var context = peer.Context;
        var (encounter, instance, player, listener, writer, reader, capture, drain, key, _) = peer;

        try
        {
            Assert.NotEmpty(encounter.BeforeEnterMessages(player));
            var state = encounter.For(player);
            player.Walk.Place(state.MirrorX, state.MirrorY, Game.AreaTime(player));
            await encounter.OnTick(player, 0.1);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);

            ushort fogRow = AfflictionRuleset.FogEnvironmentRow!.Value;
            const ushort breachRow = 1187;
            const ushort ritualRow = 1279;

            // Breach opening/closing and Ritual starting/ending must never drop Delirium's 1193 layer.
            await AreaEnvironments.Set(player, "breach", breachRow, 2f);
            Assert.Equal(InstanceEnvironments.Data((fogRow, 2f), (breachRow, 2f)), AreaEnvironments.BuildPacket(player));

            await AreaEnvironments.Clear(player, "breach");
            Assert.Equal(InstanceEnvironments.Data((fogRow, 2f)), AreaEnvironments.BuildPacket(player));

            await AreaEnvironments.Set(player, "ritual", ritualRow, 0f);
            Assert.Equal(InstanceEnvironments.Data((fogRow, 2f), (ritualRow, 0f)), AreaEnvironments.BuildPacket(player));

            await AreaEnvironments.Clear(player, "ritual", -1e-7f);
            Assert.Equal(InstanceEnvironments.Data((fogRow, 2f)), AreaEnvironments.BuildPacket(player));

            // Fallback rows still transmit a fade-out if a layer was cleared by a hot-reload.
            await AreaEnvironments.Clear(player, "ritual", -1e-7f, fallbackRows: [ritualRow]);
            Assert.Equal(InstanceEnvironments.Data((fogRow, 2f)), AreaEnvironments.BuildPacket(player));

            // Escape-menu pause emits EncounterPause(true) then EncounterPause(false) and keeps OuterElapsed frozen.
            float elapsedBeforePause = state.OuterElapsed;
            player.Clock.Stop();
            await encounter.OnTick(player, 0.5);
            Assert.True(state.FogPaused);
            Assert.Equal(elapsedBeforePause, state.OuterElapsed);
            player.Clock.Start();
            await encounter.OnTick(player, 0.2);
            Assert.False(state.FogPaused);
            Assert.True(state.OuterElapsed > elapsedBeforePause);

            // >255 fog regions compact without dropping a large distant corridor.
            var manyRegions = new List<AfflictionRuleset.FogRegion>
            {
                new(0, 0, 20, 20, 10, 10, 0f),
            };
            for (int i = 1; i <= 270; i++)
                manyRegions.Add(new(i * 4, 0, i * 4 + 1, 1, i * 4, 0, i));
            manyRegions.Add(new(900, 900, 1200, 1200, 1000, 1000, 999f));
            var compacted = AfflictionRuleset.CompactRegions(manyRegions);
            Assert.Equal(byte.MaxValue, compacted.Count);
            Assert.Contains(compacted, r => r.DistanceOffset == 999f);

            // Volatile pod spawns visible, pops on proximity into chasing AfflictionVolatile cores, and detonates cleanly.
            int podX = Math.Clamp(state.MirrorX + 4, 4, player.Layout.GridW - 5);
            int podY = Math.Clamp(state.MirrorY, 4, player.Layout.GridH - 5);
            double t0 = Game.AreaTime(player);
            uint podId = await DeliriumVolatiles.SpawnPodAt(player, state, DeliriumVolatiles.BloodBagPodPaths[1], podX, podY, 68, t0);
            Assert.NotEqual(0u, podId);
            var sm = instance.World.MonsterOrigins[podId].Object.StateMachine!;
            Assert.Equal(1, sm.SharedStates[sm.IndexOf("visible")]);

            player.Walk.Place(podX + 1, podY, t0);
            await DeliriumVolatiles.Tick(player, state, t0 + 0.05, 0.05f, activeLifetime: true);
            var pod = Assert.Single(state.Volatiles.Pods);
            Assert.True(pod.Popped);
            Assert.NotEmpty(state.Volatiles.Cores);
            var core = state.Volatiles.Cores[0];
            Assert.Equal(24.0, core.Speed);
            Assert.True(player.Area.Monsters.ContainsKey(core.Id));

            uint lifeBefore = player.PlayerLife;
            double detonateTime = t0 + DeliriumVolatiles.PodRemoveDelaySeconds + 0.1;
            await DeliriumVolatiles.Tick(player, state, detonateTime, 0.1f, activeLifetime: true);
            Assert.Empty(state.Volatiles.Cores);
            Assert.Empty(state.Volatiles.Pods);
            Assert.False(player.Area.Monsters.ContainsKey(core.Id));
            Assert.False(instance.World.MonsterOrigins.ContainsKey(core.Id));
            Assert.False(player.Area.Monsters.ContainsKey(podId));
            Assert.True(player.PlayerLife < lifeBefore, $"Expected AfflictionVolatile detonation to damage player (before={lifeBefore}, after={player.PlayerLife})");

            player.Closed = true;
            writer.Dispose();
            await drain;

            byte[] wire = capture.ToArray();
            new ConnectionCiphers(key, true).Receive.Process(wire);
            byte[] emptyEnv = InstanceEnvironments.Data();
            Assert.True(wire.AsSpan().IndexOf(emptyEnv) < 0, "0x00df must never clear Delirium fog while active");
            Assert.True(wire.AsSpan().IndexOf(InstanceEnvironments.Data((fogRow, 2f), (ritualRow, -1e-7f))) >= 0);
            Assert.True(wire.AsSpan().IndexOf(AfflictionRuleset.EncounterPause(0f, paused: true)!) >= 0);
            Assert.True(wire.AsSpan().IndexOf(AfflictionRuleset.EncounterPause(0f, paused: false)!) >= 0);
        }
        finally
        {
            Program.InGame.TryRemove(player, out _);
            player.Closed = true;
            writer.Dispose();
            reader.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task Delirious_maps_pack_pods_ambient_doodads_and_reentry_replay()
    {
        await VerifyDeliriousEnchantedMapAndReentryReplay();
        await VerifyDeliriumPackPodsAndAmbientDoodads();
    }

    static async Task VerifyDeliriousEnchantedMapAndReentryReplay()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        DeliriumModule.LoadData();

        var noGems = new HashSet<int>();
        var stackableIncubator = Program.Items.Find("Metadata/Items/Currency/CurrencyIncubationEssenceStackable")!;
        Assert.Equal("IncubatorStackable", stackableIncubator.Class);
        Assert.True(DeliriumModule.Eligible(22, stackableIncubator, noGems));
        Assert.DoesNotContain(Program.Items.All, t => t.Class == "Incubator" && DeliriumModule.Eligible(22, t, noGems));

        var beachHash = AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value;
        var deliriousStats = new Dictionary<uint, int>
        {
            [Stat.MapEndgameFogDepth] = 80,
            [Stat.MapEndgameAfflictionReward1] = 1,  // 1-based -> 0 (Currency)
            [Stat.MapEndgameAfflictionReward2] = 23, // 1-based -> 22 (Legion/Incubators)
            [Stat.MapDisableDeliriumFromChance] = 1,
        };
        var req = new AreaStatsRequest("Exile", "Standard", beachHash, null) { Seed = 777111, AreaStats = deliriousStats };
        Assert.Single(DeliriumMirrorEncounter.PlanTerrain(req)!);
        Assert.Null(DeliriumMirrorEncounter.PlanTerrain(req with
        {
            AreaStats = new Dictionary<uint, int>(deliriousStats) { [Stat.MapDisableLeagues] = 1 << LeagueChances.Delirium },
        }));

        var peer = await OpenDeliriumPlayer("DeliriousMap", 777111, 0x44, 2000, deliriousStats);
        using var context = peer.Context;
        var (encounter, instance, player, listener, writer, reader, capture, drain, key, _) = peer;

        var listener2 = new TcpListener(IPAddress.Loopback, 0);
        listener2.Start();
        TcpClient? writer2 = null, reader2 = null;
        Player? reenter = null;
        try
        {
            Assert.Empty(encounter.BeforeEnterMessages(player));
            Assert.Empty(encounter.QuestFlags(player));
            var state = encounter.For(player);
            Assert.True(state.IsDeliriousMap);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);
            Assert.Equal(80, state.DepthPercent);
            Assert.Equal(0u, state.EntityId);
            Assert.Null(encounter.EntryObject(player));
            Assert.True(state.Wave.NeverDissipates);
            Assert.True(state.IsCellInFog(999, 999));
            Assert.Equal([0, 22], state.Rewards);

            await encounter.OnPlayerEntered(player);
            ushort fogRow = AfflictionRuleset.FogEnvironmentRow!.Value;
            Assert.Equal(InstanceEnvironments.Data((fogRow, 2f)), AreaEnvironments.BuildPacket(player));
            var singleSplinter = Assert.Single(DeliriumModule.RollMirrorRewards(player, 80, [], [], 1));
            Assert.Equal("Metadata/Items/Currency/CurrencyAfflictionShard", Program.Items.ByHash(singleSplinter.TypeHash)?.Id);
            Assert.Equal((ushort)1, singleSplinter.StackSize);
            var pStats = encounter.PlayerStats(player, []);
            Assert.Equal(1, pStats[Stat.AffectedByDelirium]);
            Assert.Equal(1, pStats[Stat.IsInAfflictionFog]);

            await encounter.OnTick(player, 0.25);
            Assert.Equal(0, state.LastTimerSeconds);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);
            Assert.True(await encounter.OnEndRequested(player));
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);

            var dummy = new SpawnedMonster("Test", player.NewMonsterWalk(1, 20, 24, 10, 2, false), 60, 2, 100)
            {
                ObjectId = 90001,
                Rarity = MonsterRarity.Rare,
            };
            for (int i = 0; i < 10 && state.RewardCounts[0] == 0; i++)
            {
                var kill = new KillContext(player, dummy, "Metadata/Monsters/LeagueAffliction/AfflictionMinion1", (20, 24));
                encounter.OnKill(kill);
                foreach (var later in kill.Afterwards) await later();
            }
            Assert.True(state.RewardCounts[0] > 0);
            Assert.NotEmpty(instance.Ground.All());

            // Simulate death + re-entry with cleared cached regions on a fresh connection.
            state.Regions = null;
            var accept2 = listener2.AcceptTcpClientAsync();
            writer2 = new TcpClient();
            await writer2.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener2.LocalEndpoint).Port);
            reader2 = await accept2;
            var capture2 = new MemoryStream();
            var drain2 = reader2.GetStream().CopyToAsync(capture2);
            var key2 = Enumerable.Repeat((byte)0x55, 64).ToArray();
            reenter = new Player(player.Layout, 2, player.Seed)
            {
                Instance = instance,
                PlayerLife = 2000,
                LeagueModule = player.LeagueModule,
                Character = { Name = "DeliriousReenter-" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(90) },
                Pools = new(90, 2000, 2000, 2, 0),
                Connection = { LockstepClient = false, PlayerSent = true, Session = new("reenter", writer2.GetStream(), new ConnectionCiphers(key2, false)) },
            };
            reenter.Connection.Outbox = (bytes, log) => Program.Send(reenter, bytes, log);
            reenter.Clock.Start();
            instance.AddPlayer(reenter);
            Program.InGame[reenter] = 0;

            Assert.Empty(encounter.BeforeEnterMessages(reenter));

            await encounter.OnPlayerEntered(reenter);
            reenter.Closed = true;
            writer2.Dispose();
            await drain2;
            byte[] wire2 = capture2.ToArray();
            new ConnectionCiphers(key2, true).Receive.Process(wire2);
            byte[] expectedTiles = AfflictionRuleset.RewardTiles(
            [
                new(0, (uint)state.RewardPoints[0], (uint)state.GoalForTile(0), (uint)state.RewardCounts[0]),
                new(checked((byte)state.Rewards[1]), (uint)state.RewardPoints[1], (uint)state.GoalForTile(1), (uint)state.RewardCounts[1]),
            ])!;
            Assert.True(wire2.AsSpan().IndexOf(AfflictionRuleset.FogEnvironment(true)!) >= 0);
            Assert.True(wire2.AsSpan().IndexOf(expectedTiles) >= 0);

            encounter.OnPauseChanged(player, paused: true);
            encounter.OnPauseChanged(player, paused: false);

            player.Closed = true;
            writer.Dispose();
            await drain;
            byte[] wire1 = capture.ToArray();
            new ConnectionCiphers(key, true).Receive.Process(wire1);
            Assert.True(wire1.AsSpan().IndexOf(AfflictionRuleset.EncounterPause(0f, true)!) < 0);
            Assert.True(wire1.AsSpan().IndexOf(AfflictionRuleset.EncounterPause(0f, false)!) < 0);
        }
        finally
        {
            if (reenter is not null)
            {
                Program.InGame.TryRemove(reenter, out _);
                reenter.Closed = true;
            }
            writer2?.Dispose();
            reader2?.Dispose();
            listener2.Stop();
            Program.InGame.TryRemove(player, out _);
            player.Closed = true;
            writer.Dispose();
            reader.Dispose();
            listener.Stop();
        }
    }

    static async Task VerifyDeliriumPackPodsAndAmbientDoodads()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        foreach (string path in DeliriumVolatiles.PackPodPaths
            .Concat(DeliriumVolatiles.BloodBagPodPaths)
            .Concat(DeliriumVolatiles.AmbientDoodadPaths))
        {
            Assert.True(Game.Monsters.Find(path) is { Supported: true }, $"Expected supported Delirium doodad variety: {path}");
        }

        var peer = await OpenDeliriumPlayer("DeliriumPods", 515151, 0x66, 2000);
        using var context = peer.Context;
        var (encounter, instance, player, listener, writer, reader, capture, drain, key, _) = peer;

        try
        {
            Assert.NotEmpty(encounter.BeforeEnterMessages(player));
            var state = encounter.For(player);
            player.Walk.Place(state.MirrorX, state.MirrorY, Game.AreaTime(player));
            await encounter.OnTick(player, 0.1);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);

            // Advance fog past activation delay so IsCellInFog is true and OnTick pre-populates doodad clusters.
            state.OuterElapsed = 5f;
            await encounter.OnTick(player, 0.1);
            Assert.NotEmpty(state.Volatiles.Pods);
            Assert.NotEmpty(state.Volatiles.AmbientIds);

            foreach (var p in state.Volatiles.Pods)
            {
                Assert.True(player.Area.Monsters.TryGetValue(p.Id, out var pm) && !pm.Dead && pm.Life > 0);
                Assert.False(pm.Hostile);
                var sm = instance.World.MonsterOrigins[p.Id].Object.StateMachine!;
                Assert.Equal(1, sm.SharedStates[sm.IndexOf("visible")]);
                Assert.Equal(0, sm.SharedStates[sm.IndexOf("blocking")]);
                Assert.False(instance.World.MonsterOrigins[p.Id].Object.Blocking);
            }
            foreach (uint aid in state.Volatiles.AmbientIds)
            {
                Assert.True(player.Area.Monsters.TryGetValue(aid, out var am) && !am.Dead && am.Life > 0);
                Assert.False(am.Hostile);
                var sm = instance.World.MonsterOrigins[aid].Object.StateMachine!;
                Assert.Equal(1, sm.SharedStates[sm.IndexOf("visible")]);
                Assert.Equal(0, sm.SharedStates[sm.IndexOf("blocking")]);
                Assert.False(instance.World.MonsterOrigins[aid].Object.Blocking);
            }
            // Scenery pods and ambient doodads must be excluded from /remaining (only actual hostile wave monsters count).
            Assert.Equal(state.Monsters.Count, Game.LivingMonstersLocked(player));

            // Re-entry preserves unpopped pods and ambient doodads in Area.Monsters and MonsterOrigins.
            Assert.NotEmpty(encounter.BeforeEnterMessages(player));
            await encounter.OnPlayerEntered(player);
            Assert.All(state.Volatiles.Pods, p => Assert.True(player.Area.Monsters.ContainsKey(p.Id) && instance.World.MonsterOrigins.ContainsKey(p.Id)));
            Assert.All(state.Volatiles.AmbientIds, id => Assert.True(player.Area.Monsters.ContainsKey(id) && instance.World.MonsterOrigins.ContainsKey(id)));

            // Stepping on a pack pod uses its granted skill stats (GlobSpawnPackRare -> 2 Rare monsters) even when periodic caps are full.
            var rarePodPath = DeliriumVolatiles.PackPodPaths[^1];
            var rareSpecs = DeliriumVolatiles.PodSummonSpecs(Game.SkillsFor(player), rarePodPath, 68);
            Assert.NotEmpty(rareSpecs);
            Assert.All(rareSpecs, s => { Assert.Equal(2, s.Count); Assert.Equal(MonsterRarity.Rare, s.Rarity); });

            int podX = Math.Clamp(state.MirrorX + 6, 4, player.Layout.GridW - 5);
            int podY = Math.Clamp(state.MirrorY + 2, 4, player.Layout.GridH - 5);
            double t0 = Game.AreaTime(player);
            uint packPodId = await DeliriumVolatiles.SpawnPodAt(player, state, rarePodPath, podX, podY, 68, t0);
            Assert.NotEqual(0u, packPodId);

            state.Spawning = true;
            state.Spawned = 160;
            foreach (var p in state.Volatiles.Pods)
                if (p.Id != packPodId) { p.Popped = true; p.RemoveAt = t0 + 99; }
            for (uint dummyId = 80000; dummyId < 80030; dummyId++) state.Monsters.Add(dummyId);
            int podSpawnedBefore = state.PodSpawned;
            int rareBefore = player.Area.Monsters.Values.Count(m => m.Rarity == MonsterRarity.Rare);

            player.Walk.Place(podX + 1, podY, t0);
            await DeliriumVolatiles.Tick(player, state, t0 + 0.05, 0.05f, activeLifetime: true,
                (px, py, path) => encounter.SpawnPodPack(player, state, (px, py), path));

            var triggered = Assert.Single(state.Volatiles.Pods, p => p.Id == packPodId);
            Assert.True(triggered.Popped);
            Assert.Equal(2, state.PodSpawned - podSpawnedBefore);
            Assert.Equal(2, player.Area.Monsters.Values.Count(m => m.Rarity == MonsterRarity.Rare) - rareBefore);
            Assert.Equal(160, state.Spawned);

            // Faridun pack pods & proximity-vanishing hallucination doodads resolve and vanish when approached.
            foreach (string podPath in DeliriumVolatiles.PackPodPaths)
                Assert.True(Game.Monsters.Find(podPath)?.Supported == true, podPath);
            foreach (string vanishPath in DeliriumVolatiles.VanishDoodadPaths)
                Assert.True(Game.Monsters.Find(vanishPath)?.Supported == true, vanishPath);

            int vx = Math.Clamp(state.MirrorX + 10, 4, player.Layout.GridW - 5);
            int vy = Math.Clamp(state.MirrorY + 2, 4, player.Layout.GridH - 5);
            double tv = t0 + 5.0;
            uint vanishId = await DeliriumVolatiles.SpawnVanishDoodadAt(player, state, DeliriumVolatiles.VanishDoodadPaths[0], vx, vy, 68);
            Assert.NotEqual(0u, vanishId);
            player.Walk.Place(vx + 2, vy, tv);
            await DeliriumVolatiles.Tick(player, state, tv + 0.05, 0.05f, activeLifetime: true);
            var vanish = Assert.Single(state.Volatiles.Vanishes, v => v.Id == vanishId);
            Assert.True(vanish.Vanished);
            var vanishSm = player.Area.Monsters[vanishId].States!;
            Assert.Equal(0, vanishSm.SharedStates[vanishSm.IndexOf("visible")]);
            await DeliriumVolatiles.Tick(player, state, tv + DeliriumVolatiles.PodRemoveDelaySeconds + 0.1, 0.1f, activeLifetime: true);
            Assert.DoesNotContain(state.Volatiles.Vanishes, v => v.Id == vanishId);
            Assert.False(player.Area.Monsters.ContainsKey(vanishId));
            VerifyUniqueMapsNeverSpawnDeliriumMirrors();
        }
        finally
        {
            Program.InGame.TryRemove(player, out _);
            player.Closed = true;
            writer.Dispose();
            reader.Dispose();
            listener.Stop();
        }
    }

    sealed class MirrorClusterRoll(int permyriad) : Random
    {
        public override double NextDouble() => 0.9999;
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue) => maxValue == 10_000 ? permyriad : minValue;
    }

    sealed class MirrorTestContext : IModuleContext, IDisposable
    {
        readonly ModuleLifetime lifetime = new("Delirium");
        public ModManifest Manifest => new("Delirium", "1.0.0", ModKind.Feature, ["Game"], "delirium.dll");
        public IModuleLifetime Lifetime => lifetime;
        public string Folder => "";
        public void Log(string message) { }
        public T Settings<T>() => throw new NotSupportedException();
        public void SaveSettings<T>(T settings) => throw new NotSupportedException();
        public void ProvideLeagueRules(Func<LeagueRules> rules) { }
        public void Dispose() => lifetime.Stop(e => throw e);
    }

    static void VerifyUniqueMapsNeverSpawnDeliriumMirrors()
    {
        DeliriumModule.LoadData();
        ushort vaultsHash = AreaTransitionCatalog.HashOf("MapWorldsVaalPyramidUnique")!.Value;
        ushort pitUniqueHash = AreaTransitionCatalog.HashOf("MapWorldsPitUnique")!.Value;
        ushort strandHash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;

        Assert.True(Game.MapDevices.IsMapArea(vaultsHash));
        Assert.True(Game.MapDevices.IsUniqueMapArea(vaultsHash));
        Assert.True(Game.MapDevices.IsUniqueMapArea(pitUniqueHash));
        Assert.False(Game.MapDevices.IsUniqueMapArea(strandHash));

        var forcedStats = new Dictionary<uint, int>
        {
            [Stat.MapSpawnAfflictionMirror] = 1,
            [Stat.MapAfflictionEncounterAdditionalChancePct] = 100,
        };
        Assert.False(DeliriumScarabs.Eligible(vaultsHash, forcedStats));
        Assert.False(DeliriumScarabs.Eligible(pitUniqueHash, forcedStats));
        Assert.True(DeliriumScarabs.Eligible(strandHash, forcedStats));
        Assert.False(DeliriumScarabs.Eligible(strandHash, new Dictionary<uint, int> { [Stat.MapRarity] = (int)ItemRarity.Unique }));

        Assert.Null(DeliriumMirrorEncounter.PlanTerrain(new AreaStatsRequest("Test", "Standard", vaultsHash, null) { Seed = 123u, AreaStats = forcedStats }));
        Assert.Null(DeliriumMirrorEncounter.PlanTerrain(new AreaStatsRequest("Test", "Standard", pitUniqueHash, null) { Seed = 123u, AreaStats = forcedStats }));
        Assert.NotNull(DeliriumMirrorEncounter.PlanTerrain(new AreaStatsRequest("Test", "Standard", strandHash, null) { Seed = 123u, AreaStats = forcedStats }));
    }
}

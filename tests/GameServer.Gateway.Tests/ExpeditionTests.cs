using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using GameServer.Modules.Expedition;

namespace GameServer.Gateway.Tests;

public sealed class ExpeditionTests
{
    // The level files (data/game-files.zip) generate the room: the official MapWorldsForbiddenWoods seed 1304805886 creates
    // its detonator at cell (839, 631) turned 3π/2: the room's own server object line, generated here with the plugin state,
    // and no such line without it. Then the encounter's lifecycle on that area: its owner, the plan made once, and every
    // player who enters, the later one too, replayed what stands.
    [GameFilesFact]
    public async Task Expedition_plugin_state_places_the_encounter_room_at_the_official_detonator()
    {
        ExpeditionModule.LoadData();
        byte[] kept = [0x04, 0x00];
        const string area = "MapWorldsForbiddenWoods";
        uint seed = ServerLevels.PlayableSeed(area, 1304805886, 0, null, LeagueCategory.None, [((ushort)0x086a, kept)]);
        Assert.Equal(1304805886u, seed);
        ushort hash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == area).Int("HASH16");
        var room = ExpeditionEncounter.RoomDetonator(AreaLayouts.For(hash, seed));
        Assert.NotNull(room);
        Assert.Equal((839, 631), room.Value.Cell);
        Assert.Equal(3 * Math.PI / 2, room.Value.Rotation, 4);
        uint plain = ServerLevels.PlayableSeed(area, 1304805887, 0, null, LeagueCategory.None, null);
        Assert.Null(ExpeditionEncounter.RoomDetonator(AreaLayouts.For(hash, plain)));
        await Encounter_is_the_instances_and_every_entering_player_is_replayed_it();
    }

    // What the plugin state, the roll and the monster pools are: no level file is read.
    static void The_roll_the_state_and_the_pools()
    {
        ExpeditionModule.LoadData();
        Assert.Equal((ushort)0x086a, ExpeditionTables.PluginId);
        Assert.Equal((byte)116, ExpeditionTables.RulesetRow);
        Assert.Equal("ExpeditionPlugin", AreaTerrainPlugins.NameOf(0x086a));
        Assert.Equal("ExpeditionEncounter", LevelGenerator.LeaguePluginFeature("ExpeditionPlugin", [0x04, 0x00]));
        Assert.Null(LevelGenerator.LeaguePluginFeature("ExpeditionPlugin", [0x06, 0x00]));
        Assert.Null(LevelGenerator.LeaguePluginFeature("UltimatumPlugin", [0x00]));

        // The roll: never in The Coast (no chance), about 8 in 100 maps; the state names one of the four factions.
        var rng = new Random(1);
        Assert.All(Enumerable.Range(0, 200), _ => Assert.Null(ExpeditionEncounter.PluginStates("1_1_2", rng)));
        var rolled = Enumerable.Range(0, 1000).Select(_ => ExpeditionEncounter.PluginStates("MapWorldsForbiddenWoods", rng))
            .Where(s => s is not null).Select(s => Assert.Single(s!)).ToList();
        Assert.InRange(rolled.Count, 50, 120);
        Assert.All(rolled, s => Assert.Equal((ushort)0x086a, s.Plugin));
        Assert.Equal(4, rolled.Select(s => ExpeditionTables.FactionOf(s.State)).Distinct().Count());
        Assert.Equal(1, ExpeditionTables.FactionOf([0x04, 0x00]));
        // A map's switches: the league's own bit of MapDisableLeagues (not any bit), nothing-more maps, the keystone, Blighted
        // maps and the league's disable stat each stop the roll; a test's forced chance reaches no area without a chance.
        var forest = ExpeditionEncounter.PluginStates("MapWorldsForbiddenWoods", new Random(2), AreaStatsOf((Stat.MapExtraContentHasNoBaseChanceToSpawn, 1),
            (Stat.MapLeagueContentAdditionalChancePct, 100)));
        Assert.NotNull(forest);
        Assert.NotNull(ExpeditionEncounter.PluginStates("MapWorldsForbiddenWoods", rng, AreaStatsOf(
            (Stat.MapExtraContentHasNoBaseChanceToSpawn, 1), (Stat.MapExpeditionLeague, 1))));
        Assert.NotNull(ExpeditionEncounter.PluginStates("MapWorldsForbiddenWoods", rng, AreaStatsOf(
            (Stat.MapExtraContentHasNoBaseChanceToSpawn, 1), (Stat.MapExpeditionEncounterAdditionalChancePct, 50),
            (Stat.MapExpeditionEncounterChancePlusPct, 100))));
        foreach (var (stat, value) in new (uint, int)[] { (Stat.MapDisableLeagues, 1 << LeagueChances.Expedition), (Stat.MapNukeEverything, 1),
                     (Stat.AtlasKeystoneNoExtraContent, 1), (Stat.IsBlightedMap, 1), (Stat.MapDisableExpeditionFromChance, 1) })
            Assert.Null(ExpeditionEncounter.PluginStates("MapWorldsForbiddenWoods", new Random(2), AreaStatsOf((Stat.MapLeagueContentAdditionalChancePct, 100), (stat, value))));
        Assert.NotNull(ExpeditionEncounter.PluginStates("MapWorldsForbiddenWoods", new Random(2), AreaStatsOf((Stat.MapLeagueContentAdditionalChancePct, 100),
            (Stat.MapDisableLeagues, 1 << LeagueChances.Breach))));

        // Every GGG-like league lists the module; its state is kept by the composition, one the generator does not port
        // is dropped.
        var leagues = LeagueCatalog.FromFolder("Leagues");
        var standard = leagues.Find("Standard")!;
        Assert.All(leagues.All.Where(l => l.Modules.Contains("Core/Content/Anarchy")), l => Assert.Contains("Core/Content/Expedition", l.Modules));
        var request = new AreaStatsRequest("Exile", "Standard", 0x7ad2, null);
        ushort mapHash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == "MapWorldsForbiddenWoods").Int("HASH16");
        var areaStats = Game.ComposeMapAreaStats(MapMods.None, 1,
            AreaStatsOf((Stat.MapLeagueContentAdditionalChancePct, 100)), new HashSet<string>(), -1);
        var mapRequest = request with { Area = mapHash, AreaStats = areaStats };
        Assert.NotNull(ExpeditionModule.PlanTerrain(mapRequest));
        areaStats[Stat.AtlasKeystoneNoExtraContent] = 1;
        Assert.Null(ExpeditionModule.PlanTerrain(mapRequest));
        var runtime = new LeagueRuntime(standard, ServerLeagues.ModulesOf(standard));
        byte[] kept = [0x04, 0x00];
        using (InstanceEvents.TerrainPluginStates.Add("Expedition", _ => [((ushort)0x086a, kept)]))
            Assert.Equal(kept, Assert.Single(InstanceEvents.ComposeTerrainPluginStates(runtime, request)).State);
        using (InstanceEvents.TerrainPluginStates.Add("Expedition", _ => [((ushort)0x086a, [0x06, 0x00])]))
            Assert.Empty(InstanceEvents.ComposeTerrainPluginStates(runtime, request));


        // The monster pools come from the faction's MonsterPacks rows, never from names: five regular packs, two elite packs
        // per faction, and none of the 173 pinnacle bosses, daemons, totems, spectres or Kalandra monsters.
        Assert.Equal(5, ExpeditionTables.RegularPacks.Count);
        Assert.All(ExpeditionTables.FactionIds, f => Assert.Equal(2, ExpeditionTables.ElitePacks(f).Count));
        Assert.NotEmpty(ExpeditionTables.VarietiesOf("Faction2"));
        Assert.All(ExpeditionTables.VarietiesOf("Faction2"), v =>
            Assert.DoesNotMatch("Boss|Daemon|Totem|Spectre|LeagueLake|Orb", ClientTables.Table("MonsterVarieties").First(r => r.Index == v).Text("Id")));
    }

    // The encounter belongs to the instance: its owner has the client's IsMapOwner in the area (not the character's saved
    // flag), the plan is made once at the area's generation, and every player who enters, the one that came later too, is sent
    // the monster types and the ruleset's messages as the encounter stands.
    static async Task Encounter_is_the_instances_and_every_entering_player_is_replayed_it()
    {
        ExpeditionModule.LoadData();
        const string area = "MapWorldsForbiddenWoods";
        byte[] kept = [0x04, 0x00];
        uint seed = ServerLevels.PlayableSeed(area, 1304805886, 0, null, LeagueCategory.None, [((ushort)0x086a, kept)]);
        ushort hash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == area).Int("HASH16");
        var layout = AreaLayouts.For(hash, seed);
        var instance = new InstanceState();
        await using var first = await Wire.Open(layout, seed, instance, "ExpeditionOwner");
        await using var second = await Wire.Open(layout, seed, instance, "ExpeditionGuest");
        using var encounter = new ExpeditionEncounter();

        Assert.Equal(["IsMapOwner"], encounter.QuestFlags(first.Player));
        Assert.Empty(encounter.QuestFlags(second.Player));
        // The check the combat code runs for every quest flag it reads (GameEvents.HasAreaQuestFlag).
        using (GameEvents.AreaQuestFlags.Add("Expedition", encounter.QuestFlags))
        {
            Assert.True(GameEvents.HasAreaQuestFlag(first.Player, "IsMapOwner"));
            Assert.False(GameEvents.HasAreaQuestFlag(second.Player, "IsMapOwner"));
            Assert.False(GameEvents.HasAreaQuestFlag(first.Player, "SomeOtherFlag"));
        }
        Assert.Equal(ExpeditionTables.RulesetRow, encounter.HeaderRuleset(second.Player)?.Row);

        // The entry list goes out before the area entry (0x21), as the official sends the first four row-116 records to the
        // entering player; the 0x0020 monster types and the faction leader go out after, in OnPlayerEntered.
        foreach (var (log, m) in encounter.EntryRecords(first.Player)) await Program.Send(first.Player, m, log);
        foreach (var (log, m) in encounter.EntryRecords(second.Player)) await Program.Send(second.Player, m, log);
        Assert.NotEmpty(encounter.EntryRecords(first.Player));
        // The clock waits for the detonator's id: a reveal before it would create object 0.
        var (site, _) = ExpeditionEncounter.RoomDetonator(layout)!.Value;
        first.Player.Walk.Teleport(site.X, site.Y, 0);
        Program.InGame[first.Player] = 0;
        try { await encounter.TickFor(first.Player)!(first.Player, 0.1); }
        finally { Program.InGame.TryRemove(first.Player, out _); }
        Assert.False(first.Player.Area.Objects.Has(0));

        await encounter.OnAreaGenerated(_ => { }, first.Player);
        await encounter.OnPlayerEntered(_ => { }, first.Player);
        await encounter.OnPlayerEntered(_ => { }, second.Player);
        byte[] one = await first.Finish(), two = await second.Finish();
        foreach (var wire in new[] { one, two })
        {
            Assert.True(Contains(wire, [0x00, 0x20]), "0x0020 monster types");
            Assert.True(Contains(wire, [0x02, 0xc9, 116]), "0x02c9 ruleset data");
        }
        // The same messages, so the late player sees what the first does.
        Assert.Equal(one.Length, two.Length);
    }

    static Dictionary<uint, int> AreaStatsOf(params (uint Stat, int Value)[] stats) => stats.ToDictionary(s => s.Stat, s => s.Value);

    static bool Contains(byte[] bytes, byte[] pattern) => bytes.AsSpan().IndexOf(pattern) >= 0;

    sealed class Wire(System.Net.Sockets.TcpClient writer, System.Net.Sockets.TcpClient reader, Player player, MemoryStream captured, Task drain)
        : IAsyncDisposable
    {
        public Player Player => player;

        public static async Task<Wire> Open(AreaLayout layout, uint seed, InstanceState instance, string name)
        {
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var accepting = listener.AcceptTcpClientAsync();
            var writer = new System.Net.Sockets.TcpClient();
            await writer.ConnectAsync(System.Net.IPAddress.Loopback, ((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
            var reader = await accepting;
            var captured = new MemoryStream();
            var clientCiphers = new ConnectionCiphers(new byte[64], true);
            var player = new Player(layout, 1, seed)
            {
                Character = { Name = name, Account = name, League = "Standard" }, Instance = instance, PlayerLife = 5000,
                Connection = { PlayerSent = true, Session = new("expedition-test", writer.GetStream(), new ConnectionCiphers(new byte[64], false)) },
            };
            var drain = Task.Run(async () =>
            {
                byte[] buf = new byte[4096];
                try
                {
                    int n;
                    while ((n = await reader.GetStream().ReadAsync(buf)) > 0)
                    {
                        clientCiphers.Receive.Process(buf.AsSpan(0, n));
                        lock (captured) captured.Write(buf, 0, n);
                    }
                }
                catch { }
            });
            return new(writer, reader, player, captured, drain);
        }

        public async Task<byte[]> Finish()
        {
            try { writer.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send); } catch { }
            await drain;
            lock (captured) return captured.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            player.Closed = true;
            writer.Dispose();
            await drain;
            reader.Dispose();
        }
    }

    // The bodies and messages are the official captures': the detonator (cell (1023, 1229) in the level-73 capture), a
    // marker and an elite marker (their model in Animated, the elite's 1.5 scale), the dug chest LeagueFaction2Low
    // (eid 0x910, 43 bytes at level 73), the fuse eid 0x8e6 (pole 0x8e4 to explosive 0x8e0) and the summary after one
    // covered remnant (600 → 15 and 14364 → 80, 1 of 7). The rotation f32 is left out where the official's is the room's
    // own angle or the marker's.
    [Fact]
    public void Expedition_creates_and_messages_carry_the_official_bytes()
    {
        ExpeditionModule.LoadData();
        The_roll_the_state_and_the_pools();
        byte[] official = Convert.FromHexString("0000ff030000cd040000c8cb964000000000400103000000000000000000");
        byte[]? detonator = ExpeditionWire.Object(ExpeditionEncounter.DetonatorType, (1023, 1229), 3 * Math.PI / 2,
            animated: 0x40, interaction: 0x01);
        Assert.NotNull(detonator);
        Assert.Equal(0x02, detonator[0]); // the create wakes it (the official's 0x00 is the wake zone's)
        Assert.Equal(Convert.ToHexString(official[1..10]), Convert.ToHexString(detonator[1..10]));
        Assert.Equal(Convert.ToHexString(official[14..]), Convert.ToHexString(detonator[14..]));

        const string ao = "Metadata/Terrain/Doodads/Leagues/Expedition/monstermarker_02.ao";
        byte[]? marker = ExpeditionWire.Object("Metadata/MiscellaneousObjects/Expedition/ExpeditionMarker", (966, 1132), 5.1990, ao: ao);
        Assert.NotNull(marker);
        Assert.Equal(2 + 16 + 1 + 4 + ao.Length * 2 + 1 + 1, marker.Length);
        Assert.Equal(0x00, marker[16]);
        Assert.Equal(0x01, marker[18]);
        Assert.Equal(ao, System.Text.Encoding.Unicode.GetString(marker, 23, ao.Length * 2));
        byte[]? elite = ExpeditionWire.Object("Metadata/MiscellaneousObjects/Expedition/ExpeditionMarker", (1005, 1133), 5.5743,
            ao: ao, scale: ExpeditionTables.EliteMarkerScale);
        Assert.NotNull(elite);
        Assert.Equal(0x20, elite[16]);
        Assert.Equal(1.5f, BinaryPrimitives.ReadSingleLittleEndian(elite.AsSpan(18)));
        Assert.Equal(0x01, elite[30]);

        string chestPath = ExpeditionTables.ChestPath("Faction2", ExpeditionTables.ChestTier.Low);
        Assert.Equal("Metadata/Chests/LeaguesExpedition/LeagueFaction2Low", chestPath);
        Assert.Equal(0x99aeb430u, InstanceEntities.ObjectTypeHash(chestPath));
        official = Convert.FromHexString("020022040000ac040000d58bd33c0000000000004900000000000000004040010800000000000100010000");
        byte[]? chest = ExpeditionWire.Object(chestPath, (1058, 1196), 0, level: 73, stateValues: [1]);
        Assert.NotNull(chest);
        Assert.Equal(Convert.ToHexString(official[..10]), Convert.ToHexString(chest[..10]));
        Assert.Equal(Convert.ToHexString(official[14..]), Convert.ToHexString(chest[14..]));

        official = Convert.FromHexString(
            "020014040000bf040000000000000000000000c801b70c000b653146d36f4e46e4080000090000004e4333467a3f4d46e0080000060000000100000000");
        byte[]? fuse = ExpeditionWire.Object("Metadata/MiscellaneousObjects/Expedition/ExpeditionExplosiveFuse", (1044, 1215), 0,
            beam: new ExpeditionWire.Beam(new ExpeditionWire.BeamEnd(0x8e4, (1044, 1215)), ExpeditionWire.BeamPole,
                new ExpeditionWire.BeamEnd(0x8e0, (1055, 1208)), ExpeditionWire.BeamExplosive));
        Assert.Equal(Convert.ToHexString(official), Convert.ToHexString(fuse!));
        // A chest's StateMachine goes on as the full layout (state count, timer count, compact value, flags), never one byte.
        byte[]? ready = ExpeditionWire.StateUpdate(0x910, chestPath, [2], true);
        Assert.Equal("01000202", Convert.ToHexString(ready![^4..]));
        Assert.Equal("01000302", Convert.ToHexString(ExpeditionWire.StateUpdate(0x910, chestPath, [3], true)![^4..]));
        Assert.Null(ExpeditionWire.StateUpdate(0x910, chestPath, [3, 3], true));
        // The blast's effect names its .ao as the official create does, and the lattice never wraps below 0.
        byte[]? blast = ExpeditionWire.Object(ExpeditionTables.EffectType, (1055, 1208), 0, ao: ExpeditionTables.BlastAo, baseData: ExpeditionTables.EffectBaseData);
        Assert.True(blast.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes(ExpeditionTables.BlastAo)) > 0);
        Assert.Equal(0, ExpeditionWire.Dirt([(-3, 400, 1)])[3]);
        Assert.Null(ExpeditionWire.Object("Metadata/MiscellaneousObjects/Expedition/ExpeditionExplosiveFuse", (1044, 1215), 0));

        Assert.Equal("02C9740D" + "030282580FB81C805001000700",
            Convert.ToHexString(InstanceRulesets.Data(116, ExpeditionWire.Summary([(600, 15), (14364, 80)], 1, 7))));
        // A placement (C→S 0x2ca, type 00, the cell and the explosives left).
        byte[] placement = [0x02, 0xca, 116, 10, 0x00, .. BitConverter.GetBytes(1055), .. BitConverter.GetBytes(1208), 4];
        var (row, payload) = InstanceRulesets.ReadAction(placement);
        Assert.Equal((byte)116, row);
        Assert.Equal((1055, 1208), ExpeditionWire.ReadPlacement(payload));
    }

    [GameFilesFact]
    public async Task Extreme_archaeology_chest_rewards_and_logbook_area_level()
    {
        VerifyArtifactBalances();
        await VerifyExtremeArchaeologyKeystoneAndPlacement();
        await VerifyUnearthedChestRewardsAndLogbookAreaLevel();
    }

    static void VerifyArtifactBalances()
    {
        static Player Character(string name, string account, string league) =>
            new(new(1, "Expedition", 100, 100, 100, 100, null, []), 1, 1) { Character = { Name = name, Account = account, League = league } };

        var owner = Character("Excavator", "ExpeditionBalance", "Standard");
        var alt = Character("Collector", "ExpeditionBalance", "Standard");
        var otherLeague = Character("ExcavatorHC", "ExpeditionBalance", "Hardcore");
        var otherAccount = Character("Neighbor", "OtherExpeditionBalance", "Standard");
        uint lesser = Program.Items.ById("Metadata/Items/Expedition/ExpeditionVendorCurrencyFaction2_1")!.Hash;
        uint greater = Program.Items.ById("Metadata/Items/Expedition/ExpeditionVendorCurrencyFaction2_2")!.Hash;
        var amounts = new Dictionary<uint, int> { [lesser] = 5, [greater] = 2 };
        var path = Path.Combine(Path.GetTempPath(), $"expedition-artifacts-{Guid.NewGuid():N}.db");
        Saves.Open(path);
        try
        {
            Saves.PinSession("Excavator", "ExpeditionBalance", "Standard");
            try
            {
                Parallel.For(0, 16, i => ExpeditionArtifacts.Credit(i % 2 == 0 ? owner : alt, amounts));
                Assert.Equal(80L, ExpeditionArtifacts.Balance(alt, lesser));
            }
            finally { Saves.UnpinAndFlushSession("Excavator", "ExpeditionBalance", "Standard"); }

            AccountStash.Forget(AccountStash.Key("ExpeditionBalance", "Standard"));
            Saves.Open(path);
            Assert.Equal(80L, ExpeditionArtifacts.Balance(alt, lesser));
            Assert.Equal(32L, ExpeditionArtifacts.Balance(alt, greater));
            Assert.Equal(0L, ExpeditionArtifacts.Balance(otherLeague, lesser));
            Assert.Equal(0L, ExpeditionArtifacts.Balance(otherAccount, lesser));
        }
        finally
        {
            foreach (var player in new[] { owner, otherLeague, otherAccount })
                AccountStash.Forget(AccountStash.Key(player.Character.Account!, player.Character.League));
            TestEnvironment.ReleaseSaves(path);
        }
    }

    static async Task VerifyExtremeArchaeologyKeystoneAndPlacement()
    {
        ExpeditionModule.LoadData();
        const string area = "MapWorldsForbiddenWoods";
        byte[] kept = [0x04, 0x00];
        uint seed = ServerLevels.PlayableSeed(area, 1304805886, 0, null, LeagueCategory.None, [((ushort)0x086a, kept)]);
        ushort hash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == area).Int("HASH16");
        var layout = AreaLayouts.For(hash, seed);
        var instance = new InstanceState();
        var mapArea = new MapDevice.MapArea(hash, area, "Forbidden Woods", 13) { Level = 80 };
        var stats = AreaStatsOf(
            (Stat.AtlasKeystoneExtremeArchaeology, 1),
            (Stat.MapExpeditionExplosionRadiusPlusPct, 100),
            (Stat.MapExpeditionMaximumPlacementDistancePlusPct, 50),
            (Stat.MapExpeditionEpicChestMarkerCountPlus, 2),
            (Stat.MapExpeditionRelicsPlus, 2));
        instance.OpenedWith(new MapDevice.Run("ExpeditionOwner", mapArea, new MapMods(stats)));
        await using var wire = await Wire.Open(layout, seed, instance, "ExpeditionOwner");
        var plan = ExpeditionEncounter.MakePlan(wire.Player, 80);
        Assert.NotNull(plan);
        Assert.Equal(1, plan.Explosives);
        Assert.Equal((byte)120, plan.Radius);
        Assert.Equal(ExpeditionTables.PlaceRange * 2.5, plan.PlaceRange, 4);
        Assert.Equal(1.0, plan.FuseBurnScale, 4);
        Assert.Contains(plan.Markers, m => m.Kind == ExpeditionTables.MarkerKind.Chest && m.Tier == ExpeditionTables.ChestTier.High
            && m.ChestType == "Metadata/Chests/LeaguesExpedition/LeagueFaction2High");

        // Clamped byte radius when stacked past 255 (OpenedWith only sets the first run on an instance).
        var clampInstance = new InstanceState();
        clampInstance.OpenedWith(new MapDevice.Run("ExpeditionOwner", mapArea,
            new MapMods(AreaStatsOf((Stat.AtlasKeystoneExtremeArchaeology, 1), (Stat.MapExpeditionExplosionRadiusPlusPct, 900)))));
        await using var clampWire = await Wire.Open(layout, seed, clampInstance, "ExpeditionOwner");
        Assert.Equal((byte)255, ExpeditionEncounter.MakePlan(clampWire.Player, 80)!.Radius);

        // Placement honors extended PlaceRange and consumes the single explosive cleanly.
        instance.OpenedWith(new MapDevice.Run("ExpeditionOwner", mapArea, new MapMods(stats)));
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
        using var encounter = new ExpeditionEncounter();
        using var questScope = GameEvents.AreaQuestFlags.Add("Expedition", encounter.QuestFlags);
        Program.InGame.TryAdd(wire.Player, 0);
        try
        {
            await encounter.OnAreaGenerated(_ => { }, wire.Player);
            await encounter.OnPlayerEntered(_ => { }, wire.Player);
            wire.Player.PlayerLife = 5000;
            wire.Player.Walk.Teleport(plan.Detonator.X, plan.Detonator.Y, 0);
            var tick = encounter.TickFor(wire.Player)!;
            await tick(wire.Player, 0.1);
            var monsterMarker = plan.Markers.First(m => m.Kind != ExpeditionTables.MarkerKind.Chest);
            var target = layout.Near(monsterMarker.Cell);
            byte[] placePacket = [0x02, 0xca, ExpeditionTables.RulesetRow!.Value, 9, 0x00,
                .. BitConverter.GetBytes(target.X), .. BitConverter.GetBytes(target.Y)];
            Assert.True(await encounter.RulesetAction(wire.Player, placePacket));
            uint detonatorId;
            using (var saved = System.Text.Json.JsonDocument.Parse(instance.ContentState["Expedition.encounter.v1"]))
            {
                Assert.Equal(1, saved.RootElement.GetProperty("Explosives").GetArrayLength());
                Assert.Equal(0, saved.RootElement.GetProperty("Left").GetInt32());
                detonatorId = saved.RootElement.GetProperty("Detonator").GetUInt32();
            }
            Assert.True(await encounter.OnUse(wire.Player, new(detonatorId, 0x266, 1, 0) { Started = true }, 0));
            await tick(wire.Player, 5.0);
            await tick(wire.Player, 5.0);
            var dugMonsters = wire.Player.Area.Monsters.Values.Where(m => m.Hostile).ToArray();
            Assert.NotEmpty(dugMonsters);
            Assert.All(dugMonsters, m => Assert.True(m.Life < m.MaxLife, $"Expected Extreme Archaeology monster to spawn with missing life, got {m.Life}/{m.MaxLife}"));
        }
        finally
        {
            Program.InGame.TryRemove(wire.Player, out _);
            lifetime.Stop(_ => { });
            Game.CombatLifetime = previousLifetime;
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
        }
    }

    static async Task VerifyUnearthedChestRewardsAndLogbookAreaLevel()
    {
        ExpeditionModule.LoadData();
        const string area = "MapWorldsForbiddenWoods";
        byte[] kept = [0x04, 0x00];
        uint seed = ServerLevels.PlayableSeed(area, 1304805886, 0, null, LeagueCategory.None, [((ushort)0x086a, kept)]);
        ushort hash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == area).Int("HASH16");
        var layout = AreaLayouts.For(hash, seed);
        var instance = new InstanceState();
        var mapArea = new MapDevice.MapArea(hash, area, "Forbidden Woods", 13) { Level = 80 };
        instance.OpenedWith(new MapDevice.Run("ExpeditionOwner", mapArea, MapMods.None));
        await using var wire = await Wire.Open(layout, seed, instance, "ExpeditionOwner");

        // 1. Logbook Prepare initializes ExpeditionSaga with non-zero AreaLevel even without the 4-implicit stat, and Create clamps level >= 1.
        var logbookType = Program.Items.Find(ExpeditionLogbooks.Type)!;
        var bareLogbook = ItemCatalog.Create(logbookType);
        Assert.Null(bareLogbook.ExpeditionSaga);
        var prepared = ExpeditionLogbooks.Prepare(wire.Player, bareLogbook);
        Assert.NotNull(prepared.ExpeditionSaga);
        Assert.Equal((byte)80, prepared.ExpeditionSaga!.AreaLevel);
        Assert.NotEmpty(prepared.ExpeditionSaga.Areas);
        Assert.Equal((byte)1, ExpeditionLogbooks.Create(0, new Random(1), false)!.ExpeditionSaga!.AreaLevel);

        // Each rewarded faction contributes one artifact denomination. The rest of the chest contains physical items.
        var rewardMods = new (uint Stat, int Value)[]
        {
            (Stat.ExpeditionChestPctToDropVendorcurrencyfaction2, 100),
            (Stat.ExpeditionChestLogbookChancePct, 100),
            (Stat.ExpeditionChestPctToDropIncubators, 100),
            (Stat.ExpeditionChestPctToDropStackeddecks, 100),
            (Stat.ExpeditionChestPctToDropInfluencedItem, 100),
            (Stat.ExpeditionChestPctToDropFracturedItem, 100),
        };
        var artifactTypes = ExpeditionTables.RewardsFor(Program.Items).Artifacts.SelectMany(t => t).Select(t => t!.Hash).ToHashSet();
        Assert.Equal(16, artifactTypes.Count);
        long Balance(Player player) => artifactTypes.Sum(t => ExpeditionArtifacts.Balance(player, t));
        var rolled = ExpeditionEncounter.RollChestRewards(wire.Player, "Faction2", ExpeditionTables.ChestTier.High, rewardMods, 80, new Random(7), out var grants);
        Assert.InRange(grants.Count, 1, 2);
        Assert.All(grants, grant => Assert.StartsWith("Metadata/Items/Expedition/ExpeditionVendorCurrencyFaction2_", Program.Items.ByHash(grant.Key)!.Id));
        Assert.InRange(grants.Values.Sum(), 15, 120);
        Assert.DoesNotContain(rolled, i => artifactTypes.Contains(i.TypeHash));
        Assert.Contains(rolled, i => Program.Items.ByHash(i.TypeHash)?.Id == ExpeditionLogbooks.Type && i.ExpeditionSaga is { AreaLevel: 80 });
        Assert.Contains(rolled, i => Program.Items.ByHash(i.TypeHash)?.Class == "IncubatorStackable");
        Assert.DoesNotContain(rolled, i => Program.Items.ByHash(i.TypeHash)?.Class == "Incubator");
        Assert.Contains(rolled, i => Program.Items.ByHash(i.TypeHash)?.Id == "Metadata/Items/DivinationCards/DivinationCardDeck");
        Assert.Contains(rolled, i => i.Influences != ItemInfluence.None && i.Mods.Any(m => m.Section == ModSection.Explicit));
        Assert.Contains(rolled, i => i.FracturedCount > 0 && i.Mods.Any(m => m.Section == ModSection.Explicit));

        var convertInstance = new InstanceState();
        var monsterBonuses = AreaStatsOf((Stat.MapExpeditionVendorRerollCurrencyQuantityPlusPct, 100));
        convertInstance.OpenedWith(new MapDevice.Run("ExpeditionOwner", mapArea, new MapMods(monsterBonuses)));
        await using var convertWire = await Wire.Open(layout, seed, convertInstance, "ExpeditionOwner");
        uint refreshType = Program.Items.ById("Metadata/Items/Currency/CurrencyRefreshBarter")!.Hash;
        int[] RefreshCounts(Player player) => Enumerable.Range(1, 64)
            .Select(s => ExpeditionEncounter.RollChestRewards(player, "Faction2", ExpeditionTables.ChestTier.High, [], 80, new Random(s))
                .Where(i => i.TypeHash == refreshType).Sum(i => (int)i.StackSize)).ToArray();
        var baseline = RefreshCounts(wire.Player);
        Assert.True(baseline.Sum() > 0);
        Assert.Equal(baseline, RefreshCounts(convertWire.Player));
        monsterBonuses[Stat.MapExpeditionVendorCurrencyDropAsLogbook] = 100;
        monsterBonuses[Stat.MapExpeditionVendorRerollCurrencyQuantityPlusPct] = 1000;
        monsterBonuses[Stat.MapExpeditionArtifactQuantityPlusPct] = 100;
        Assert.Equal(baseline, RefreshCounts(convertWire.Player));

        var twoFactions = new[] { (Stat.ExpeditionChestPctToDropVendorcurrencyfaction4, 100) };
        ExpeditionEncounter.RollChestRewards(wire.Player, "Faction2", ExpeditionTables.ChestTier.High, twoFactions, 80, new Random(7), out var single);
        Assert.Contains(single.Keys, h => Program.Items.ByHash(h)!.Id.StartsWith("Metadata/Items/Expedition/ExpeditionVendorCurrencyFaction2_", StringComparison.Ordinal));
        Assert.Contains(single.Keys, h => Program.Items.ByHash(h)!.Id.StartsWith("Metadata/Items/Expedition/ExpeditionVendorCurrencyFaction4_", StringComparison.Ordinal));
        monsterBonuses[Stat.MapExpeditionChestDoubleDropsChancePct] = 100;
        ExpeditionEncounter.RollChestRewards(convertWire.Player, "Faction2", ExpeditionTables.ChestTier.High, twoFactions, 80, new Random(7), out var doubled);
        Assert.Equal(single.Count, doubled.Count);
        Assert.All(single, entry => Assert.Equal(entry.Value * 2, doubled[entry.Key]));
        ExpeditionEncounter.RollChestRewards(convertWire.Player, "Faction2", ExpeditionTables.ChestTier.High,
            [(Stat.ExpeditionChestCurrencyDropQuantityPlusPct, -100)], 80, new Random(7), out var zero);
        Assert.Empty(zero);

        // Open the unearthed chest at six cells with a full backpack.
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
        using var encounter = new ExpeditionEncounter();
        using var questScope = GameEvents.AreaQuestFlags.Add("Expedition", encounter.QuestFlags);
        Program.InGame.TryAdd(wire.Player, 0);
        try
        {
            await encounter.OnAreaGenerated(_ => { }, wire.Player);
            await encounter.OnPlayerEntered(_ => { }, wire.Player);
            var plan = ExpeditionEncounter.MakePlan(wire.Player, 80)!;
            var chestMarker = plan.Markers
                .Where(m => m.Kind == ExpeditionTables.MarkerKind.Chest)
                .OrderBy(m => (long)(m.Cell.X - plan.Detonator.X) * (m.Cell.X - plan.Detonator.X)
                              + (long)(m.Cell.Y - plan.Detonator.Y) * (m.Cell.Y - plan.Detonator.Y))
                .First();
            var blastAt = layout.Near(chestMarker.Cell);
            wire.Player.PlayerLife = 5000;
            wire.Player.Walk.Teleport(plan.Detonator.X, plan.Detonator.Y, 0);
            var tick = encounter.TickFor(wire.Player)!;
            await tick(wire.Player, 0.1);
            byte[] placePacket = [0x02, 0xca, ExpeditionTables.RulesetRow!.Value, 9, 0x00,
                .. BitConverter.GetBytes(blastAt.X), .. BitConverter.GetBytes(blastAt.Y)];
            Assert.True(await encounter.RulesetAction(wire.Player, placePacket));
            uint detonatorId;
            using (var saved = System.Text.Json.JsonDocument.Parse(instance.ContentState["Expedition.encounter.v1"]))
                detonatorId = saved.RootElement.GetProperty("Detonator").GetUInt32();
            Assert.True(await encounter.OnUse(wire.Player, new(detonatorId, 0x266, 1, 0) { Started = true }, 0));
            await tick(wire.Player, 5.0);
            await tick(wire.Player, 5.0);

            uint chestId = 0;
            (int X, int Y) chestCell = default;
            using (var saved = System.Text.Json.JsonDocument.Parse(instance.ContentState["Expedition.encounter.v1"]))
            {
                foreach (var entry in saved.RootElement.GetProperty("Chests").EnumerateObject())
                {
                    chestId = uint.Parse(entry.Name);
                    var cell = entry.Value.GetProperty("Cell");
                    chestCell = (cell.GetProperty("Item1").GetInt32(), cell.GetProperty("Item2").GetInt32());
                    Assert.True(entry.Value.GetProperty("Ready").GetBoolean());
                    break;
                }
            }
            Assert.NotEqual(0u, chestId);
            var stand = layout.Near((chestCell.X + 6, chestCell.Y));
            wire.Player.Walk.Teleport(stand.X, stand.Y, 0);
            var pack = Game.ItemsOf(wire.Player);
            var scroll = ItemCatalog.Create(Program.Items.ById("Metadata/Items/Currency/CurrencyIdentification")!);
            while (pack.FreeCell(PlayerInventories.MainInventory, 1, 1, Game.ShapeOf) is { } cell)
                pack.Add(PlayerInventories.MainInventory, cell.X, cell.Y, scroll);
            var fullPack = pack.Items(PlayerInventories.MainInventory).ToArray();
            long before = Balance(wire.Player);
            Assert.True(await encounter.OnUse(wire.Player, new(chestId, 0x266, 2, 0) { Started = true }, 0));
            using (var saved = System.Text.Json.JsonDocument.Parse(instance.ContentState["Expedition.encounter.v1"]))
                Assert.True(saved.RootElement.GetProperty("Chests").GetProperty(chestId.ToString()).GetProperty("Opened").GetBoolean());
            Assert.NotEmpty(instance.Ground.All());
            Assert.DoesNotContain(instance.Ground.All(), g => artifactTypes.Contains(g.Item.Item.TypeHash));
            Assert.Equal(fullPack, pack.Items(PlayerInventories.MainInventory).ToArray());
            long paid = Balance(wire.Player);
            Assert.InRange(paid - before, 4, 80);
            await encounter.OpenNear(wire.Player, chestCell, 0);
            Assert.Equal(paid, Balance(wire.Player));
            Assert.Equal((byte)1, ExpeditionWire.Object(chestMarker.ChestType, chestCell, 0, level: 80, opened: true)![19]);

            using var convertEncounter = new ExpeditionEncounter();
            using var convertQuestScope = GameEvents.AreaQuestFlags.Add("ExpeditionConvert", convertEncounter.QuestFlags);
            Program.InGame.TryAdd(convertWire.Player, 0);
            try
            {
                await convertEncounter.OnAreaGenerated(_ => { }, convertWire.Player);
                await convertEncounter.OnPlayerEntered(_ => { }, convertWire.Player);
                var cPlan = ExpeditionEncounter.MakePlan(convertWire.Player, 80)!;
                var cEliteMarker = cPlan.Markers.First(m => m.Kind == ExpeditionTables.MarkerKind.Elite);
                var cBlastAt = layout.Near(cEliteMarker.Cell);
                convertWire.Player.PlayerLife = 5000;
                convertWire.Player.Walk.Teleport(cPlan.Detonator.X, cPlan.Detonator.Y, 0);
                var cTick = convertEncounter.TickFor(convertWire.Player)!;
                await cTick(convertWire.Player, 0.1);
                byte[] cPlace = [0x02, 0xca, ExpeditionTables.RulesetRow!.Value, 9, 0x00,
                    .. BitConverter.GetBytes(cBlastAt.X), .. BitConverter.GetBytes(cBlastAt.Y)];
                Assert.True(await convertEncounter.RulesetAction(convertWire.Player, cPlace));
                uint cDetId;
                using (var saved = System.Text.Json.JsonDocument.Parse(convertInstance.ContentState["Expedition.encounter.v1"]))
                    cDetId = saved.RootElement.GetProperty("Detonator").GetUInt32();
                Assert.True(await convertEncounter.OnUse(convertWire.Player, new(cDetId, 0x266, 1, 0) { Started = true }, 0));
                await cTick(convertWire.Player, 5.0);
                await cTick(convertWire.Player, 5.0);
                using var dug = System.Text.Json.JsonDocument.Parse(convertInstance.ContentState["Expedition.encounter.v1"]);
                uint eliteId = dug.RootElement.GetProperty("Bodies").EnumerateArray().First(b => b.GetProperty("Reward").GetProperty("Runic").GetBoolean()).GetProperty("Id").GetUInt32();
                var elite = convertWire.Player.Area.Monsters[eliteId];
                elite.SetTemporaryStats("Artifact remnant", AreaStatsOf((Stat.ExpeditionElitePctToDropVendorcurrencyfaction4, 100)));
                long DannigBalance() => ExpeditionTables.RewardsFor(Program.Items).Artifacts[3].Sum(t => ExpeditionArtifacts.Balance(convertWire.Player, t!.Hash));
                long starting = DannigBalance();
                var at = elite.Walk.Position(0);
                var dropRoll = new DropRoll(convertWire.Player, Game.ModMonster(elite, at));
                convertEncounter.Drops(dropRoll);
                Assert.Contains(dropRoll.Made, i => Program.Items.ByHash(i.TypeHash)?.Id == ExpeditionLogbooks.Type);
                Assert.DoesNotContain(dropRoll.Made, i => Program.Items.ByHash(i.TypeHash)?.Id.StartsWith("Metadata/Items/Currency/CurrencyRefresh", StringComparison.Ordinal) == true);
                Assert.DoesNotContain(dropRoll.Made, i => artifactTypes.Contains(i.TypeHash));
                Assert.Equal(starting, DannigBalance());
                dropRoll.Award();
                long awarded = DannigBalance();
                Assert.InRange(awarded - starting, 4, 60);
                dropRoll.Award();
                Assert.Equal(awarded, DannigBalance());

                using var dropScope = GameEvents.Drops.Add("Expedition", convertEncounter.Drops);
                Game.RollKillLoot(convertWire.Player, elite, at, new Random(7));
                Assert.Equal(awarded, DannigBalance());
                using (GameEvents.LootAllowed.Add("Expedition", _ => false))
                    await Game.DropLoot(convertWire.Player, elite, at);
                Assert.Equal(awarded, DannigBalance());
                await Game.DropLoot(convertWire.Player, elite, at);
                Assert.InRange(DannigBalance() - awarded, 4, 60);
                Assert.DoesNotContain(convertInstance.Ground.All(), g => artifactTypes.Contains(g.Item.Item.TypeHash));
            }
            finally
            {
                Program.InGame.TryRemove(convertWire.Player, out _);
            }
        }
        finally
        {
            Program.InGame.TryRemove(wire.Player, out _);
            lifetime.Stop(_ => { });
            Game.CombatLifetime = previousLifetime;
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
        }
    }

    [Fact]
    public async Task Expedition_chest_open_component_update_and_reward_rolls_produce_artifacts_and_rerolls()
    {
        ExpeditionModule.LoadData();
        const byte level = 73;
        string chestPath = ExpeditionTables.ChestPath("Faction2", ExpeditionTables.ChestTier.Low);
        int chestIndex = ExpeditionTables.ObjectType(chestPath).Components.ToList().IndexOf("Chest");
        Assert.True(chestIndex >= 0);

        byte[]? packet = ExpeditionWire.ComponentUpdate(0x910, chestPath, "Chest", 0x01, level, 0x00);
        Assert.NotNull(packet);
        Assert.Equal(InstanceEntities.ComponentUpdate(0x910, (byte)chestIndex, [0x01, level, 0x00]), packet);

        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var items = ExpeditionEncounter.RollChestRewards(player, "Faction2", ExpeditionTables.ChestTier.High,
            [(Stat.ExpeditionChestCurrencyDropQuantityPlusPct, 300)], 80, new Random(7), out var artifacts);
        Assert.NotEmpty(artifacts);
        Assert.All(artifacts.Values, count => Assert.True(count > 0));
        uint expectedReroll = ExpeditionTables.RewardsFor(Program.Items).Rerolls[1]!.Hash;
        Assert.Contains(items, i => i.TypeHash == expectedReroll && i.StackSize > 0);

        // Verify native artifact credit emits S→C 0x028a (balance array) + S→C 0x028b (auto-loot popup), with zero 0x0017 chat spam.
        var packets = new List<byte[]>();
        var previousOutgoing = Program.Outgoing;
        Program.Outgoing = (owner, bytes) => { if (ReferenceEquals(owner, player)) lock (packets) packets.Add(bytes); };
        try
        {
            await ExpeditionLocker.AwardArtifactsAsync(player, artifacts, (321, 654));

            var balancesPkt = Assert.Single(packets, b => b.Length == 34 && b[0] == 0x02 && b[1] == 0x8a);
            foreach (var (hash, count) in artifacts)
            {
                var meta = ExpeditionLocker.CurrencyOf(hash);
                Assert.NotNull(meta);
                Assert.Equal((ushort)ExpeditionArtifacts.Balance(player, hash),
                    BinaryPrimitives.ReadUInt16LittleEndian(balancesPkt.AsSpan(2 + meta.Value.BalanceSlot * 2)));
                Assert.True(ExpeditionArtifacts.Balance(player, hash) >= count);
            }

            var popupPkt = Assert.Single(packets, b => b.Length >= 12 && b[0] == 0x02 && b[1] == 0x8b);
            ushort entryCount = BinaryPrimitives.ReadUInt16BigEndian(popupPkt.AsSpan(2));
            Assert.Equal(artifacts.Count, entryCount);
            Assert.Equal(12 + entryCount * 4, popupPkt.Length);
            Assert.Equal(321, BinaryPrimitives.ReadInt32BigEndian(popupPkt.AsSpan(4 + entryCount * 4)));
            Assert.Equal(654, BinaryPrimitives.ReadInt32BigEndian(popupPkt.AsSpan(8 + entryCount * 4)));
            for (int i = 0; i < entryCount; i++)
            {
                byte row = popupPkt[4 + i * 4];
                ushort qty = BinaryPrimitives.ReadUInt16LittleEndian(popupPkt.AsSpan(6 + i * 4));
                var matched = ExpeditionLocker.CurrenciesByHash.Values.FirstOrDefault(m => m.CurrencyRow == row);
                Assert.True(matched.TypeHash != 0);
                Assert.Equal((ushort)artifacts[matched.TypeHash], qty);
            }

            Assert.DoesNotContain(packets, b => b.Length >= 2 && b[0] == 0x00 && b[1] == 0x17);
        }
        finally { Program.Outgoing = previousOutgoing; }

        // Verify MonsterArtifactIiqScale folds MapMods.QuantityFactor (including implicit map IIQ), BaseItemFoundQuantityPlusPct,
        // and remnant FromLeagueItemQuantityPlusPctPermyriad multiplicatively with the 0.25 floor.
        var implicitMap = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapItemDropQuantityPlusPct] = 60,
            [Stat.MapImplicitItemDropQuantityPlusPct] = 40,
        });
        int RemnantStats(uint s) => s switch
        {
            Stat.BaseItemFoundQuantityPlusPct => 50,
            Stat.FromLeagueItemQuantityPlusPctPermyriad => 4000, // +40% monster quantity remnant
            _ => 0,
        };
        Assert.Equal(2.0 * 1.9, ExpeditionEncounter.MonsterArtifactIiqScale(implicitMap, RemnantStats), 6);
        Assert.Equal(0.25, ExpeditionEncounter.MonsterArtifactIiqScale(MapMods.None, s => s == Stat.FromLeagueItemQuantityPlusPctPermyriad ? -9500 : 0), 6);
    }
}

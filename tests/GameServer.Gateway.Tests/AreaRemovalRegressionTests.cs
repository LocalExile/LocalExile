using System.Reflection;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

/// <summary>Removals that must reach the players still in an area, and monster, loot and skill rules of the Game
/// module, reached by reflection as the module is loaded at run time.</summary>
[Collection("Gateway")]
public sealed partial class AreaRemovalRegressionTests
    : IClassFixture<AreaRemovalRegressionTests.Fixture>
{
    public sealed class Fixture : IDisposable
    {
        public readonly string DbPath = Path.Combine(Path.GetTempPath(), $"localexile-removals-{Guid.NewGuid():N}.db");
        public readonly ModHost Host;

        public Fixture()
        {
            SqlUpdater.Update(ClientTables.DefaultPath, "client", log: _ => { });
            GameData.Open(DbPath);
            ClientTables.LoadAll();
            if (Program.Stats is { Names.Count: 0 }) Program.Stats = new();
            WorldLoader.Load();
            Host = new ModHost("Modules", _ => { }, modules: true)
            {
                Wanted = () => new HashSet<string>(
                    ["Game", "Social", "Shrines", "Blight", "Atlas", "QuestObjects", "Mercenary"])
            };
            Host.Start(watch: false);
            Assert.All(Host.Mods().Where(m => m.Id is "Game" or "Social" or "Shrines" or "Blight" or "Atlas"
                    or "QuestObjects" or "Mercenary"),
                status => Assert.True(status.Error is null, $"{status.Id} module failed to load: {status.Error}"));
        }

        public void Dispose()
        {
            try { Host.Dispose(); }
            finally
            {
                GameData.Close();
                foreach (string suffix in new[] { "", "-wal", "-shm" }) File.Delete(DbPath + suffix);
            }
        }
    }

    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
        | BindingFlags.Instance;

    // The last loaded assembly that has the type: an earlier fixture's module assemblies stay in the domain.
    static Type ModuleType(string name) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(name, throwOnError: false)).Last(t => t is not null)!;

    static MethodInfo Method(string type, string name) => ModuleType(type).GetMethod(name, Any)
        ?? throw new InvalidOperationException($"{type}.{name} not found");

    // Two clients of one instance, each on a socket of its own, and one object both have been shown.
    sealed class Scene : IDisposable
    {
        public readonly InstanceState Instance;
        public readonly CaptureWire FirstWire = new(), SecondWire = new();
        public readonly Player First, Second;
        public const uint ObjectId = 0x04000100;
        readonly string layout;

        // beforeWrite runs ahead of every write to the first player's socket.
        public Scene(bool second = true, string layout = "RemovalCheck", MapDevice.Run? map = null,
            Func<Task>? beforeWrite = null)
        {
            this.layout = layout;
            Instance = new();
            Instance.OpenedWith(map);
            First = NewPlayer("first", 1, FirstWire, beforeWrite);
            Second = NewPlayer("second", 2, SecondWire);
            Instance.AddPlayer(First);
            if (second) Instance.AddPlayer(Second);
        }

        // Each client is sent the object's create, so that a later removal is one it has to be sent too.
        public async Task<Scene> Show()
        {
            var send = ModuleType("Game").GetMethod("SendWorldCreate", Any, [typeof(Player), typeof(uint),
                typeof(byte[]), typeof(string), typeof(Func<bool>)])!;
            byte[] create = InstanceEntities.CreateObject(ObjectId, 1, new byte[4]);
            foreach (var viewer in Instance.PlayersExcept(0))
                await (Task)send.Invoke(null, [viewer, ObjectId, create, "test create", null])!;
            Assert.True(First.Area.Objects.Has(ObjectId));
            return this;
        }

        Player NewPlayer(string name, uint ticket, CaptureWire wire, Func<Task>? beforeWrite = null) =>
            new(new(1, layout, 1000, 1000, 100, 100, null, []), ticket, 1)
            {
                Instance = Instance,
                Connection =
                {
                    Session = new(name, beforeWrite is null ? wire.Stream : wire.Hooked(beforeWrite),
                        wire.ServerCiphers),
                    LockstepClient = false, PlayerSent = true,
                },
            };

        public void Dispose() { FirstWire.Dispose(); SecondWire.Dispose(); }
    }

    // The removal's header and object id, without the trailing fields.
    static bool Removes(byte[] sent, uint id) =>
        sent.AsSpan().IndexOf(InstanceProtocol.RemoveObject(id).AsSpan(0, 6)) >= 0;

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "timed out");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Corpse_removal_passes_to_the_next_player_when_the_killers_send_fails(bool destroy)
    {
        using var scene = await new Scene().Show();
        scene.First.Connection.Session.Stream.Dispose();

        Method("Game", "RemoveCorpsePastDeparture")
            .Invoke(null, [scene.First, Scene.ObjectId, "test corpse", destroy]);

        await Until(() => !scene.First.Area.Objects.Has(Scene.ObjectId));
        await Task.Delay(100); // the count that follows the removal
        Assert.True(Removes(scene.SecondWire.FinishAndDecrypt(), Scene.ObjectId));
    }

    [Fact]
    public async Task Corpse_removal_with_no_player_left_to_send_it_drops_the_object_from_the_replay()
    {
        using var scene = await new Scene(second: false).Show();
        scene.First.Connection.Session.Stream.Dispose();

        Method("Game", "RemoveCorpsePastDeparture")
            .Invoke(null, [scene.First, Scene.ObjectId, "test corpse", false]);

        await Until(() => !scene.First.Area.Objects.Has(Scene.ObjectId));
    }

    [Fact]
    public async Task Shattered_corpse_is_removed_through_the_next_player_when_the_killers_send_fails()
    {
        using var scene = await new Scene().Show();
        scene.First.Connection.Session.Stream.Dispose();
        var monster = new SpawnedMonster("zombie@1", new PlayerWalk(100, 100, 1), 40, 10, 500)
        { ObjectId = Scene.ObjectId };
        var shatter = ModuleType("Game").GetMethod("SendShatter", Any,
            [typeof(Player), typeof(uint), typeof(SpawnedMonster), typeof((int, int))])!;

        await (Task)shatter.Invoke(null, [scene.First, Scene.ObjectId, monster, (100, 100)])!;

        Assert.False(scene.First.Area.Objects.Has(Scene.ObjectId));
        Assert.True(Removes(scene.SecondWire.FinishAndDecrypt(), Scene.ObjectId));
    }

    [Fact]
    public async Task Sculptor_pedestal_stone_removal_is_sent_to_a_viewer_outside_the_area_frame()
    {
        using var scene = await new Scene(second: false).Show();
        var statues = ModuleType("AncientSculptorStatues");
        var statue = ((Array)statues.GetField("Statues", Any)!.GetValue(null)!).GetValue(0)!;
        var spawner = (string)statue.GetType().GetField("Item4")!.GetValue(statue)!;
        var watch = Activator.CreateInstance(statues.GetNestedType("Watch", Any)!, nonPublic: true)!;
        byte closed = (byte)LabyrinthTrials.Closed;
        scene.Instance.World.SceneObjects[spawner] =
            (Scene.ObjectId, spawner, new(100, 100, [], 0, null, TransitionState: closed));
        // The monster already stands: what is left is to open the spawner and take the stone away.
        scene.Instance.Transition(spawner, 100, 100);
        Assert.False(scene.First.Area.Owned);

        await (Task)statues.GetMethod("Step", Any)!.Invoke(null, [scene.First, watch, statue, "68"])!;

        Assert.False(scene.First.Area.Objects.Has(Scene.ObjectId));
        Assert.True(Removes(scene.FirstWire.FinishAndDecrypt(), Scene.ObjectId));
    }

    [Fact]
    public void Shield_charge_lowers_the_stun_threshold_by_the_distance_charged()
    {
        var reduction = Method("MonsterSkills", "ChargeStunReduction");
        IReadOnlyDictionary<uint, int> stats = new Dictionary<uint, int>
        {
            [Stat.ShieldChargeScalingStunThresholdReductionPlusPctAtMaximumRange] = 40,
        };
        int full = (int)ModuleType("MonsterSkills").GetField("ChargeDistance", Any)!.GetRawConstantValue()!;
        int At(int cells) => (int)reduction.Invoke(null, [stats, (0, 0), (cells, 0)])!;

        Assert.Equal(0, At(0));
        Assert.Equal(20, At((full + 1) / 2));
        Assert.Equal(40, At(full));
        Assert.Equal(40, At(full * 3));
    }

    [Theory]
    [InlineData("MaelstromCellSummonClockworkGolems")]
    [InlineData("MaelstromCellSummonClockworkGolems2")]
    [InlineData("MaelstromCellSummonClockworkGolems3")]
    public void Maelstrom_cell_boss_golem_skill_summons_its_constructs(string effectId)
    {
        using var scene = new Scene(second: false);
        var catalog = (SkillCatalog)Method("Game", "SkillsFor").Invoke(null, [scene.First])!;
        int effect = catalog.EffectRow(effectId);
        Assert.True(effect >= 0, effectId);

        var summon = (SkillCatalog.MonsterSummonInfo?)Method("Game", "MonsterSummonOf")
            .Invoke(null, [catalog, effect, (byte)1]);

        Assert.NotNull(summon);
        Assert.True(summon.AtCaster);
    }

    [Fact]
    public void Brine_kings_domain_areas_keep_their_room_shrines()
    {
        var shrinesOnly = Method("GameServer.Modules.Shrines.ShrineManager", "RoomShrinesOnly");
        var encounters = Enumerable.Range(0, ushort.MaxValue + 1).Select(i => (ushort)i)
            .Where(hash => AreaTerrainPlugins.Of(hash)?.Name == "DeepwaterPlugin").ToArray();

        Assert.NotEmpty(encounters);
        Assert.All(encounters, hash => Assert.True((bool)shrinesOnly.Invoke(null, [hash])!));
    }

    [Fact]
    public void Blight_tower_visual_caches_follow_a_change_of_the_client_tables()
    {
        var beams = ModuleType("GameServer.Modules.Blight.BlightTowerVisuals").GetProperty("Beams", Any)!;
        var table = ClientTables.Table("MiscBeams");
        object first, again, reloaded;
        using (ClientTables.Use(table))
        {
            first = beams.GetValue(null)!;
            again = beams.GetValue(null)!;
        }
        using (ClientTables.Use(table)) reloaded = beams.GetValue(null)!;

        Assert.Same(first, again);
        Assert.NotSame(first, reloaded);
    }

    [Fact]
    public void Immortal_card_area_source_is_named_as_the_client_names_the_area()
    {
        var sources = DropDataProvider.Default.Current.CardSources.Values
            .Where(r => r.SourceKind == "area").Select(r => r.SourceId).ToHashSet();

        Assert.Contains("The Hall of Grandmasters", sources);
        Assert.DoesNotContain("Hall of Grandmasters", sources);
        Assert.Contains(ClientTables.Table("WorldAreas"),
            row => row.TextOrNull("Name") == "The Hall of Grandmasters");
    }

    [Fact]
    public void Area_card_source_keeps_its_least_map_tier()
    {
        using var scene = new Scene(second: false);
        var drops = (ItemDrops)Method("Game", "DropsFor").Invoke(null, [scene.First])!;
        var data = DropDataProvider.Default.Current;
        object index = typeof(ItemDrops).GetMethod("GetCardAreaIndex", Any)!.Invoke(drops, [data])!;
        var areas = (Dictionary<string, List<(string CardId, int MinMapTier)>>)index.GetType()
            .GetProperty("MapByAreaKey")!.GetValue(index)!;
        var tiered = data.CardSources.Values.Where(r => r.SourceKind == "area" && r.MinMapTier > 1).ToList();

        Assert.NotEmpty(tiered);
        Assert.All(tiered, row => Assert.Contains((row.CardId, row.MinMapTier!.Value), areas[row.SourceId]));
    }

    [Fact]
    public void Redacted_report_hides_an_ipv6_address_that_ends_a_sentence() =>
        Assert.DoesNotContain("fe80", BugReportRedactor.Redact("Connected to fe80::1ff:fe23:4567:890a."));
}

using System.Text.Json;
using League = GameServer.Core.Accounts.League;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Atlas;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class UniqueMapCompletionTests
{
    static Player MakeUniqueMapPlayer(ushort areaHash, string areaId, uint seed)
    {
        var layout = new AreaLayout(areaHash, areaId, 60, 60, 10, 10,
            (x, y) => x is >= 2 and < 58 && y is >= 2 and < 58, []);
        var player = new Player(layout, 1, seed)
        {
            Instance = new InstanceState(),
            PlayerLife = 1000,
            LeagueModule = new(new League("unique-map-test", "Standard", false, false),
                new HashSet<string>(["Game", "Atlas"])),
            Character = { Account = "UniqueMapAcc", Name = "UniqueMapTester", League = "Standard" },
        };
        Program.DriveByServer(player, player.Character.Name);
        return player;
    }

    [Fact]
    public async Task Bossless_unique_maps_spawn_fixed_objective_chests_and_complete_once_per_instance()
    {
        StrongboxCatalog.LoadGameData();
        AtlasModule.LoadData();

        Assert.NotNull(StrongboxCatalog.FindUnique(StrongboxCatalog.AtziriVessel));
        foreach (string id in StrongboxCatalog.ObaChests)
            Assert.NotNull(StrongboxCatalog.FindUnique(id));
        foreach (string id in StrongboxCatalog.GrandmasterCaches)
            Assert.NotNull(StrongboxCatalog.FindUnique(id));

        // Retired Ambush unique PerandusBank and boss-room Chateau must not be mapped as fixed unique map chests.
        Assert.False(StrongboxCatalog.HasFixedUniqueMapChests("MapWorldsChateauUnique"));
        Assert.False(StrongboxCatalog.IsFixedUniqueMapChest("PerandusBank"));
        Assert.False(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsChateauUnique", "PerandusBank"));

        // Random unique strongbox rolls must exclude weight-0 fixed unique map chests.
        Assert.DoesNotContain(StrongboxCatalog.Uniques, u => StrongboxCatalog.IsFixedUniqueMapChest(u.Id));
        var rng = new Random(42);
        for (int i = 0; i < 64; i++)
        {
            var rolled = StrongboxCatalog.RollUnique(83, rng);
            if (rolled is not null)
                Assert.False(StrongboxCatalog.IsFixedUniqueMapChest(rolled.Value.Unique.Id));
        }

        // Objective matching covers the three bossless unique maps and rejects mismatches.
        Assert.True(StrongboxCatalog.HasFixedUniqueMapChests("MapWorldsVaalPyramidUnique"));
        Assert.True(StrongboxCatalog.HasFixedUniqueMapChests("MapWorldsTortureChamberUnique"));
        Assert.True(StrongboxCatalog.HasFixedUniqueMapChests("MapWorldsPromenadeUnique"));
        Assert.False(StrongboxCatalog.HasFixedUniqueMapChests("MapWorldsStrand"));

        Assert.True(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsVaalPyramidUnique", StrongboxCatalog.AtziriVessel));
        Assert.True(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsTortureChamberUnique", StrongboxCatalog.ObaChests[0]));
        Assert.True(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsTortureChamberUnique", StrongboxCatalog.ObaChests[2]));
        Assert.True(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsPromenadeUnique", StrongboxCatalog.GrandmasterCaches[0]));
        Assert.False(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsTortureChamberUnique", StrongboxCatalog.AtziriVessel));
        Assert.False(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsStrand", StrongboxCatalog.ObaChests[0]));
        Assert.False(StrongboxCatalog.IsUniqueMapObjectiveChest("MapWorldsPromenadeUnique", null));

        var atziriNode = AtlasProgress.OfArea("MapWorldsVaalPyramidUnique");
        var obaNode = AtlasProgress.OfArea("MapWorldsTortureChamberUnique");
        var grandmasterNode = AtlasProgress.OfArea("MapWorldsPromenadeUnique");
        Assert.True(atziriNode?.IsUniqueMap);
        Assert.True(obaNode?.IsUniqueMap);
        Assert.True(grandmasterNode?.IsUniqueMap);

        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        int mapCompletedCount = 0;
        using var containerHook = GameEvents.ContainerOpened.Add("Atlas", AtlasModule.CompleteMapOnContainerOpened);
        using var completedHook = GameEvents.MapCompleted.Add("Atlas", _ =>
        {
            mapCompletedCount++;
            return Task.CompletedTask;
        });
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            (ushort Hash, string AreaId, int ExpectedCount)[] cases =
            [
                (obaNode!.Hash16, "MapWorldsTortureChamberUnique", StrongboxCatalog.ObaChests.Length),
                (grandmasterNode!.Hash16, "MapWorldsPromenadeUnique", 2),
            ];
            foreach (var (hash, areaId, expectedCount) in cases)
            {
                var player = MakeUniqueMapPlayer(hash, areaId, seed: 42);
                try
                {
                    Assert.False(Game.AllowsRandomLeagueEncounters(player));

                    await MapStrongboxes.Enter(player);
                    Assert.True(player.Instance.ContentState.TryGetValue("Ambush/boxes", out string? json));
                    var boxes = JsonSerializer.Deserialize<List<MapStrongboxes.Box>>(json!)!;
                    Assert.Equal(expectedCount, boxes.Count);
                    Assert.All(boxes, b => Assert.True(StrongboxCatalog.IsUniqueMapObjectiveChest(areaId, b.Unique)));
                    Assert.Equal(expectedCount, boxes.Select(b => b.Unique).Distinct(StringComparer.Ordinal).Count());
                    Assert.Equal(expectedCount, boxes.Select(b => (b.X, b.Y)).Distinct().Count());

                    // Re-entering must not duplicate fixed objective chests.
                    await MapStrongboxes.Enter(player);
                    var boxesAfterReenter = JsonSerializer.Deserialize<List<MapStrongboxes.Box>>(
                        player.Instance.ContentState["Ambush/boxes"])!;
                    Assert.Equal(expectedCount, boxesAfterReenter.Count);

                    // Opening chest #1 triggers Atlas completion; opening chest #2 in the same instance must not re-trigger it.
                    mapCompletedCount = 0;
                    await MapStrongboxes.OpenNear(player, (boxes[0].X, boxes[0].Y), 1);
                    Assert.Equal(1, mapCompletedCount);

                    await MapStrongboxes.OpenNear(player, (boxes[1].X, boxes[1].Y), 1);
                    Assert.Equal(1, mapCompletedCount);
                    var boxesAfterOpen = JsonSerializer.Deserialize<List<MapStrongboxes.Box>>(
                        player.Instance.ContentState["Ambush/boxes"])!;
                    Assert.Equal(2, boxesAfterOpen[0].Phase);
                    Assert.Equal(2, boxesAfterOpen[1].Phase);
                }
                finally
                {
                    player.Closed = true;
                    MapStrongboxes.Leave(player);
                }
            }
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        }

        // Intra-area TeleportTo transition reachability (Hall of Grandmasters pattern) & tight corridor distinct fallback.
        const ushort testHash = 0x1234;
        bool WalkIslands(int x, int y) =>
            (x is >= 5 and <= 20 && y is >= 5 and <= 20)
            || (x is >= 40 and <= 55 && y is >= 5 and <= 20);
        var transition = new AreaTransitionObject(18, 10, testHash) { TeleportTo = (42, 10) };
        var multiIsland = new AreaLayout(testHash, "MapWorldsPromenadeUnique", 60, 30, 10, 10,
            WalkIslands, [(1u, transition)]);

        var islandSpots = MapStrongboxes.FarthestReachableSpots(multiIsland, WalkIslands, 3);
        Assert.Equal(3, islandSpots.Count);
        Assert.All(islandSpots, p => Assert.True(p.X >= 40, $"Expected terminal island X >= 40, got ({p.X}, {p.Y})"));
        Assert.Equal(3, islandSpots.Distinct().Count());

        bool WalkCorridor(int x, int y) => x is >= 2 and <= 15 && y is >= 5 and <= 7;
        var corridor = new AreaLayout(testHash, "MapWorldsTortureChamberUnique", 20, 15, 3, 6, WalkCorridor, []);

        var corridorSpots = MapStrongboxes.FarthestReachableSpots(corridor, WalkCorridor, 3);
        Assert.Equal(3, corridorSpots.Count);
        Assert.Equal(3, corridorSpots.Distinct().Count());
        Assert.All(corridorSpots, p => Assert.True(WalkCorridor(p.X, p.Y)));
    }

    [Fact]
    public void Strongbox_and_torment_pools_exclude_uncreatable_vaal_gems_and_undroppable_flasks()
    {
        var previousLogic = Program.GameLogicOrNull;
        try
        {
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
            StrongboxCatalog.LoadGameData();

            var catalog = Program.Items;
            var player = MakeUniqueMapPlayer(0, "MapWorldsStrand", seed: 7);
            var box = StrongboxCatalog.All[0];
            var drops = StrongboxLoot.Roll(
                player,
                box,
                stat => stat switch
                {
                    "chest_no_regular_drops" => 1,
                    "chest_drops_additional_utility_flasks" => 40,
                    "chest_drops_extra_vaal_gems" => 40,
                    _ => 0,
                },
                level: 83,
                new MapMods(new Dictionary<uint, int>()),
                new Random(42));

            var flasks = drops.Where(d => d.Type.Class == "UtilityFlask").ToArray();
            var vaalGems = drops.Where(d => d.Type.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal)).ToArray();

            Assert.Equal(40, flasks.Length);
            Assert.All(flasks, d =>
            {
                Assert.True(d.Type.Supported);
                Assert.True(ItemDrops.Droppable(d.Type), $"Non-droppable utility flask leaked into strongbox pool: {d.Type.Id}");
            });

            Assert.Equal(40, vaalGems.Length);
            Assert.All(vaalGems, d =>
            {
                Assert.True(d.Type.Supported);
                Assert.True(d.Item.Corrupted);
                var gem = catalog.Gem(d.Type);
                Assert.NotNull(gem);
                Assert.True(gem!.Variant(0).Creatable, $"Non-creatable Vaal gem leaked into strongbox pool: {d.Type.Id}");
            });

            // Exercise MapTorment.VaalItem directly so the production Torment pool selects only creatable Vaal skill gems.
            var tormentRng = new Random(42);
            for (int i = 0; i < 40; i++)
            {
                var tormentDrop = MapTorment.VaalItem(player, 83, tormentRng);
                Assert.NotNull(tormentDrop);
                Assert.True(tormentDrop!.Type.Supported);
                Assert.Contains("/SkillGemVaal", tormentDrop.Type.Id, StringComparison.Ordinal);
                var gem = catalog.Gem(tormentDrop.Type);
                Assert.NotNull(gem);
                Assert.True(gem!.Variant(0).Creatable, $"Non-creatable Vaal gem leaked into torment pool: {tormentDrop.Type.Id}");
            }
        }
        finally
        {
            Program.SetGameLogic(previousLogic!);
        }
    }
}

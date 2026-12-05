using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using GameServer.Modules.Incursion;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class IncursionPastRoomTests
{
    [Fact]
    public async Task Alva_encounter_uses_isolated_past_rooms_and_returns_to_map()
    {
        // Alva / Incursion: IncursionPastPlugin states (32669, 6-byte LE) are ported, preserved in multi-entry 0x1d
        // plugin lists, and generate isolated past room sub-areas beside the map so entering Alva's portal teleports
        // the player and spawns room monsters inside the past sub-area rather than on the original map around Alva.
        IncursionModule.LoadData();
        Assert.Equal(IncursionPastGeneration.PluginCode, IncursionTables.PluginId);
        Assert.Equal(IncursionPastGeneration.PluginId, AreaTerrainPlugins.NameOf(IncursionPastGeneration.PluginCode));
        byte[] samplePastState = IncursionPastGeneration.EncodeState(0x7206, 4);
        Assert.Equal(6, samplePastState.Length);
        Assert.True(LevelGenerator.PortsLeaguePlugin(IncursionPastGeneration.PluginId, samplePastState));
        Assert.False(LevelGenerator.PortsLeaguePlugin(IncursionPastGeneration.PluginId, [0, 0, 0, 0, 0, 0]));
        Assert.False(LevelGenerator.PortsLeaguePlugin(IncursionPastGeneration.PluginId, [0x06, 0x72, 13, 0, 0, 0]));
        Assert.Equal((0x7206, 4), IncursionPastGeneration.DecodeState(samplePastState));

        if (File.Exists(Path.Combine(TestEnvironment.Repository, "data", "game-files.zip")))
        {
            const string mapArea = "MapWorldsStrand";
            ushort mapHash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == mapArea).Int("HASH16");
            var planStats = new Dictionary<uint, int> { [Stat.MapIncursionLeague] = 1 };
            var planned = IncursionEncounter.PlanTerrain(new AreaStatsRequest("AlvaTester", "Standard", mapHash, null)
            {
                Seed = 777123u,
                AreaStats = planStats,
            });
            Assert.NotNull(planned);
            Assert.Equal(IncursionTables.SpotsPerArea, planned!.Count);
            Assert.All(planned, p =>
            {
                Assert.Equal(IncursionPastGeneration.PluginCode, p.Plugin);
                Assert.True(IncursionPastGeneration.IsSupportedState(p.State));
            });

            uint mapSeed = ServerLevels.PlayableSeed(mapArea, 777123u, 68, null, LeagueCategory.None, planned);
            var mapLayout = AreaLayouts.For(mapHash, mapSeed);
            Assert.NotNull(mapLayout.Level);
            var pastRecords = mapLayout.Level!.Records.Where(r => r.FeatureRow == IncursionPastGeneration.FeatureRow).ToList();
            Assert.Equal(planned.Count, pastRecords.Count);
            Assert.All(pastRecords, r => Assert.True(r.FeatureWorldArea >= 0));

            // Every past room's telepad is walkable, inside its own FeatureArea, and disconnected from the main map spawn.
            var mainReach = AreaPopulation.Reachable(mapLayout.GridW, mapLayout.GridH, mapLayout.Walkable!, (mapLayout.SpawnX, mapLayout.SpawnY));
            Assert.NotNull(mainReach);
            var primary = mapLayout.Level.Records[0];
            for (int i = 0; i < pastRecords.Count; i++)
            {
                var rec = pastRecords[i];
                var (roomHash, _) = IncursionPastGeneration.DecodeState(planned[i].State);
                var tableRoom = IncursionTables.RoomByHash16(roomHash);
                Assert.NotNull(tableRoom);
                var geom = IncursionRoom.Read(tableRoom!.PastArm);
                Assert.NotNull(geom);
                var placed = rec.Rooms.FirstOrDefault(r => string.Equals(r.Room.Path, tableRoom.PastArm, StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(placed);
                var centre = (X: placed!.X * IncursionRoom.TileCells + placed.Room.Width * IncursionRoom.TileCells / 2,
                              Y: placed.Y * IncursionRoom.TileCells + placed.Room.Height * IncursionRoom.TileCells / 2);
                var telepad = IncursionRoom.At(centre, geom!.Telepad!.Value);
                Assert.True(mapLayout.WalkableFor(telepad.X, telepad.Y, 0));
                Assert.False(mainReach![telepad.Y * mapLayout.GridW + telepad.X]);
                // Past sub-area sits outside the primary map rectangle.
                Assert.True(rec.X >= primary.X + primary.W || rec.Y >= primary.Y + primary.H);
            }
            // AreaExits must never hijack IncursionPortal2 or link main-map transitions into IncursionPast sub-areas.
            Assert.DoesNotContain(mapLayout.Level.Exits, e => e.Object.Type.Contains("IncursionPortal", StringComparison.OrdinalIgnoreCase));

            // Also verify a .dgr map generates cleanly with IncursionPastPlugin sub-areas.
            const string dgrMap = "MapWorldsCage";
            ushort dgrHash = (ushort)ClientTables.Table("WorldAreas").First(r => r.TextOrNull("Id") == dgrMap).Int("HASH16");
            uint dgrSeed = ServerLevels.PlayableSeed(dgrMap, 777124u, 68, null, LeagueCategory.None, planned);
            var dgrLayout = AreaLayouts.For(dgrHash, dgrSeed);
            Assert.NotNull(dgrLayout.Level);
            Assert.Equal(planned.Count, dgrLayout.Level!.Records.Count(r => r.FeatureRow == IncursionPastGeneration.FeatureRow));

            // End-to-end IncursionEncounter flow: reveal portal + Alva on the original map, talk to open portal,
            // click portal -> player teleports into pastRecords[0] and all spawned Incursion monsters stand inside
            // pastRecords[0] (never on the original map around Alva).
            var instance = new InstanceState();
            await using var wire = await ScarabEncounterTests.Wire.Open(instance, mapLayout, mapSeed, "AlvaTester");
            var alvaPlayer = wire.Player;
            alvaPlayer.Clock.Start();
            alvaPlayer.Connection.PlayerSent = true;
            var previousLogic = Program.GameLogicOrNull;
            var previousLifetime = Game.CombatLifetime;
            var lifetime = new ModuleLifetime("Game");
            TestEnvironment.OpenOwnSaves("incursion-past-room");
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
            Program.InGame[alvaPlayer] = 0;
            try
            {
                var encounter = new IncursionEncounter();
                await encounter.Populated(new AreaPopulated(alvaPlayer, 68, AreaPopulation.PopulationSeed(mapHash, mapSeed), []));
                Assert.True(encounter.Has(alvaPlayer));

                static System.Text.Json.JsonElement SavedIncursion(InstanceState inst) =>
                    System.Text.Json.JsonDocument.Parse(inst.ContentState["Incursion.encounter.v1"]).RootElement;

                var firstSpot = SavedIncursion(instance).GetProperty("Run").GetProperty("Spots")[0];
                var alvaSpot = (X: firstSpot.GetProperty("Item1").GetInt32(), Y: firstSpot.GetProperty("Item2").GetInt32());
                // Move player beside Alva on the original map and advance to reveal portal & Alva.
                alvaPlayer.Walk.Place(alvaSpot.X, alvaSpot.Y, Game.AreaTime(alvaPlayer));
                await encounter.Advance(alvaPlayer, 0.1);
                await encounter.Advance(alvaPlayer, 0.1);
                Assert.NotEqual(0u, encounter.AlvaOf(alvaPlayer));
                Assert.True(await encounter.Talk(alvaPlayer));

                var savedOpen = SavedIncursion(instance);
                uint portalId = savedOpen.GetProperty("Portal").GetUInt32();
                var portalCellEl = savedOpen.GetProperty("PortalCell");
                var portalCell = (X: portalCellEl.GetProperty("Item1").GetInt32(), Y: portalCellEl.GetProperty("Item2").GetInt32());
                Assert.NotEqual(0u, portalId);

                // Walk to IncursionPortal1 and click it -> player teleports into the isolated past sub-area.
                alvaPlayer.Walk.Place(portalCell.X, portalCell.Y, Game.AreaTime(alvaPlayer));
                Assert.True(await encounter.OnUse(alvaPlayer, new InstanceTransfer.UseSkillOnObject(portalId, 0x2909, 1, 0), Game.AreaTime(alvaPlayer)));
                Assert.True(encounter.IsActivePause(alvaPlayer));

                var sub0 = pastRecords[0];
                int sx0 = sub0.X * IncursionRoom.TileCells, sy0 = sub0.Y * IncursionRoom.TileCells;
                int sx1 = (sub0.X + sub0.W) * IncursionRoom.TileCells, sy1 = (sub0.Y + sub0.H) * IncursionRoom.TileCells;
                var landed = alvaPlayer.Walk.Position(Game.AreaTime(alvaPlayer));
                Assert.InRange(landed.X, sx0, sx1 - 1);
                Assert.InRange(landed.Y, sy0, sy1 - 1);
                Assert.False(mainReach![landed.Y * mapLayout.GridW + landed.X]);

                var savedInside = SavedIncursion(instance);
                var spawnedIds = savedInside.GetProperty("Run").GetProperty("Monsters").EnumerateArray().Select(e => e.GetUInt32()).ToList();
                Assert.NotEmpty(spawnedIds);
                foreach (uint monsterId in spawnedIds)
                {
                    Assert.True(alvaPlayer.Area.Monsters.TryGetValue(monsterId, out var mon));
                    var mp = mon!.Walk.Position(Game.AreaTime(alvaPlayer));
                    Assert.InRange(mp.X, sx0, sx1 - 1);
                    Assert.InRange(mp.Y, sy0, sy1 - 1);
                }
                foreach (var prop in savedInside.GetProperty("Treasures").EnumerateObject())
                {
                    var cell = prop.Value.GetProperty("Cell");
                    Assert.InRange(cell.GetProperty("Item1").GetInt32(), sx0, sx1 - 1);
                    Assert.InRange(cell.GetProperty("Item2").GetInt32(), sy0, sy1 - 1);
                }

                // When the incursion timer expires, the player returns beside Alva on the original map and room monsters clear.
                await encounter.Advance(alvaPlayer, 1.5);
                await encounter.Advance(alvaPlayer, 30.0);
                Assert.False(encounter.IsActivePause(alvaPlayer));
                var returned = alvaPlayer.Walk.Position(Game.AreaTime(alvaPlayer));
                Assert.True(mainReach![returned.Y * mapLayout.GridW + returned.X]);
                Assert.True(double.Hypot(returned.X - alvaSpot.X, returned.Y - alvaSpot.Y) <= 15);
            }
            finally
            {
                alvaPlayer.Closed = true;
                Program.InGame.TryRemove(alvaPlayer, out _);
                lifetime.Stop(_ => { });
                Program.SetGameLogic(previousLogic!);
                Game.CombatLifetime = previousLifetime;
                TestEnvironment.ReleaseOwnSaves();
            }
        }
    }
}

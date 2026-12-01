using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Modules.Sanctum;
using Xunit;

namespace GameServer.Gateway.Tests;

/// <summary>
/// The Sanctum room run (LD-2112): the world setting gates it, and the dev commands run a floor — its 8 rooms from
/// SanctumRooms, Resolve 300 from the Python server's spec, the Sanctum's own monsters in the fought rooms with the
/// client's object type for them, and a granted boon's own SanctumPersistentEffects stat on the character. The run is
/// driven through its own Start / Next / Grant, which is what /sanctum_start, /sanctum_room and /sanctum_grant call.
/// A spawn's 0x20 announce and its 0x2bb create go out on the direct-write path (SpawnMonster's Send /
/// SendWorldCreate), so they are caught on Program.Outgoing (MercenaryTests' shape).
/// </summary>
public class SanctumTests
{
    /// <summary>
    /// With the setting ON, a run on the Cellar has the floor's 8 room tiles and full Resolve, its fought rooms place
    /// Sanctum monsters (LeagueSanctum varieties, created with the client's own object type for the variety and the
    /// level) and a granted boon's stat reaches the character's stat sources as the client's key (the
    /// SanctumPersistentEffects row's Stats value + 1) with the row's own StatValues.
    /// </summary>
    [Fact]
    public async Task Sanctum_run_with_the_setting_on_walks_the_floor_and_places_its_monsters()
    {
        var before = SystemSettings.Default.Values;
        // The switches are read once, while the connection loads the game data (SanctumTables.ReadSwitch), so they
        // must be in place BEFORE Connect() -- set afterwards, the flip is dead and an assert on it is a tautology.
        SystemSettings.Default.Replace(new Dictionary<string, double>(before, StringComparer.OrdinalIgnoreCase)
            { ["sanctum_content"] = 1 });
        var (conn, cleanup) = Connect();
        try
        {
            var direct = new List<byte[]>();
            var (_, _, ciphers) = conn.Connection.Session;
            var previous = Program.Outgoing;
            Program.Outgoing = (c, bytes) =>
            {
                previous?.Invoke(c, bytes);
                if (TestWire.Is(c, ciphers)) lock (direct) direct.Add((byte[])bytes.Clone());
            };
            try
            {
                conn.Walk.Teleport(300, 300, conn.Clock.Elapsed.TotalSeconds);
                var encounter = new SanctumEncounter();
                var player = Program.PlayerOf(conn);
                var said = new List<string>();
                await encounter.Start(player, said.Add, "Cellar");
                var state = encounter.For(player);

                Assert.True(state.Running);
                Assert.Equal("Cellar", state.FloorId);
                // The floor's own tiles: 8 of the Cellar's 20 SanctumRooms rows, each one of them, none twice.
                Assert.Equal(SanctumTables.RoomsPerFloor, state.Rooms.Count);
                Assert.Equal(state.Rooms.Count, state.Rooms.Select(r => r.Row).Distinct().Count());
                Assert.All(state.Rooms, r => Assert.Equal(0, r.Floor));
                // Resolve: the spec's 300, full at the start.
                Assert.Equal(SanctumTables.MaxResolve, state.MaxResolve);
                Assert.Equal(SanctumTables.MaxResolve, state.Resolve);

                // A boon's own row on the character: Hare Foot grants Stats row 5871 (map_players_movement_speed_+%)
                // at 60, so the client's key 5872 carries 60 while the run is on.
                var boon = SanctumTables.FindEffect("BoonMovementSpeed");
                Assert.NotNull(boon);
                await encounter.Grant(player, state, boon!, said.Add);
                var sources = encounter.PlayerStatSources(player, []);
                for (int i = 0; i < boon!.Stats.Count; i++)
                    Assert.Equal(boon.Values[i], sources[(uint)(boon.Stats[i] + 1)]);

                // Walk the whole floor, keeping what the fought rooms spawned.
                var spawned = new List<SpawnedMonster>();
                for (int i = 0; i < SanctumTables.RoomsPerFloor; i++)
                {
                    
                        foreach (uint id in state.Monsters)
                            if (conn.Area.Monsters.TryGetValue(id, out var monster)) spawned.Add(monster);
                    await encounter.Next(player, said.Add);
                }
                Assert.False(state.Running);

                // The Sanctum's own monsters, created with the client's object type for the variety and the level.
                Assert.NotEmpty(spawned);
                Assert.All(spawned, m => Assert.StartsWith("Metadata/Monsters/LeagueSanctum/", m.Variety!.Id));
                List<byte[]> creates;
                lock (direct) creates = [.. direct.Where(m => BinaryPrimitives.ReadUInt16BigEndian(m) == 0x2bb)];
                Assert.Equal(spawned.Count, creates.Count);
                foreach (var monster in spawned)
                {
                    uint type = InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(monster.Variety!.Id, state.Level));
                    Assert.Contains(creates, c => BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(12)) == type);
                    Assert.True(monster.Walk.Position(conn.Clock.Elapsed.TotalSeconds) is { X: >= 0 and < 600, Y: >= 0 and < 600 },
                        "the monster stands inside the map");
                }

                // And only while it is on: the floor's last room ended the run, so the boon it granted is off the
                // character again, although the run's own report still counts it (LD-2420: the effects used to stay
                // on for the rest of the area, and across the next run that started in it).
                Assert.NotEmpty(state.Granted);
                Assert.Empty(encounter.PlayerStatSources(player, []));

                // The Aegis takes at most half of a hit's Resolve loss, which is the client's own stat text (Stats
                // row 18796 sanctum_damage_aegis_max_absorption, "Up to 50% of Resolve loss from Enemy Hits is
                // removed from the Aegis"): the user's decision of 2026-11-16 (sanctum_aegis_share), against the
                // Python server's 65 this carried before. The scaling is unchanged — the log curve still reaches the
                // cap at about 160k maximum Energy Shield and takes less below it — and a hit with no Evasion is
                // never avoided, so the split is exact.
                Assert.Equal(50, SanctumTables.AegisCap);
                Assert.Equal(SanctumTables.AegisCap, SanctumResolve.Aegis(SanctumTables.AegisAt), precision: 6);
                Assert.InRange(SanctumResolve.Aegis(SanctumTables.AegisAt / 10), 1, 49);
                var hit = SanctumResolve.Lose(100, 0, 0, SanctumTables.AegisAt, new Random(1));
                Assert.False(hit.Avoided);
                Assert.Equal(100, hit.AfterMitigation);
                Assert.Equal(50, hit.FromAegis);
                Assert.Equal(50, hit.FromResolve);
            }
            finally
            {
                Program.Outgoing = previous;
            }
        }
        finally
        {
            SystemSettings.Default.Replace(before);
            cleanup();
        }
    }
    /// <summary>
    /// With sanctum_content AND sanctum_deferred_rewards on (LD-2730), a floor's end grants one deferred
    /// reward: the picked SanctumDeferredRewards row is an End-of-Floor row (DeferralCategory 6), and the
    /// granted world item is the row's category's BaseItemTypes row in the row's Count -- the real values of
    /// whichever row the floor's deterministic draw picks, resolved end to end. The drop is one 0x2bb
    /// world-item create through player.Send (BestiaryCrafting's shape), caught on conn.Outbox.
    /// </summary>
    [Fact]
    public async Task Sanctum_floor_end_with_deferred_rewards_on_grants_the_rows_item_and_count()
    {
        var before = SystemSettings.Default.Values;
        // Before Connect(), for the same reason as the run test: the switches are read during the game-data load.
        SystemSettings.Default.Replace(new Dictionary<string, double>(before, StringComparer.OrdinalIgnoreCase)
            { ["sanctum_content"] = 1, ["sanctum_deferred_rewards"] = 1 });
        var (conn, cleanup) = Connect();
        try
        {
            var sent = new List<byte[]>();
            conn.Connection.Outbox = (message, _) =>
            {
                lock (sent) sent.Add((byte[])message.Clone());
                return Task.CompletedTask;
            };
            var (_, _, ciphers) = conn.Connection.Session;
            var previous = Program.Outgoing;
            Program.Outgoing = (c, bytes) =>
            {
                previous?.Invoke(c, bytes);
                if (TestWire.Is(c, ciphers)) lock (sent) sent.Add((byte[])bytes.Clone());
            };
            try
            {
                conn.Walk.Teleport(300, 300, conn.Clock.Elapsed.TotalSeconds);
                var encounter = new SanctumEncounter();
                var player = Program.PlayerOf(conn);
                var said = new List<string>();
                await encounter.Start(player, said.Add, "Cellar");
                var state = encounter.For(player);
                Assert.True(state.Running);
                Assert.True(SanctumTables.OfferDeferredRewards);
                Assert.Equal(243, SanctumTables.DeferredRewards.Count);
                Assert.Equal(37, SanctumTables.DeferredRewardCategories.Count);
                Assert.Equal(114, SanctumTables.FloorRewards.Count);
                for (int i = 0; i < SanctumTables.RoomsPerFloor; i++)
                    await encounter.Next(player, said.Add);
                Assert.False(state.Running);

                // The floor's end grants one End-of-Floor row, resolved end to end: the row -> its category
                // -> the BaseItemTypes row that category names -> the row's Count.
                var row = state.FloorReward;
                Assert.NotNull(row);
                Assert.Equal(6, row!.DeferralCategory);
                var category = SanctumTables.CategoryOf(row);
                Assert.NotNull(category);
                var catalog = global::Game.ItemsFor(conn);
                var type = catalog.Row(category!.Item);
                Assert.NotNull(type);
                Assert.True(type!.Supported);
                var granted = Assert.Single(state.FloorRewardItems);
                Assert.Equal(type.Hash, granted.TypeHash);
                Assert.Equal(type.Id, catalog.ByHash(granted.TypeHash)?.Id);
                Assert.Equal((ushort)Math.Min(type.MaxStack, row.Count), granted.StackSize);
                // The item drops at the player's feet: one 0x2bb world-item create through player.Send.
                List<byte[]> creates;
                lock (sent) creates = sent.Where(m => BinaryPrimitives.ReadUInt16BigEndian(m) == 0x2bb).ToList();
                uint itemType = InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath);
                Assert.Single(creates, c => BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(12)) == itemType);
                Assert.Contains(said, s => s.Contains("deferred reward"));
            }
            finally
            {
                Program.Outgoing = previous;
            }
        }
        finally
        {
            SystemSettings.Default.Replace(before);
            cleanup();
        }
    }

// The Sanctum's own hub (WorldAreas SanctumFoyer_Fellshrine, where the Act 7 Reverie Device leads and the World
    // panel pin points), flat and walkable, as MercenaryTests' connection is.
    static (Player Conn, Action Cleanup) Connect(string area = "SanctumFoyer_Fellshrine", uint seed = 1u, int size = 600)
    {
        SanctumTables.LoadGameData();
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        Game.CombatLifetime = new ModuleLifetime("Game");
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var layout = new AreaLayout(0x1234, area, size, size, size / 2, size / 2, (_, _) => true, []);
        var conn = new Player(layout, 1, seed)
        {
            // Not lockstep: a lockstep connection holds the world's records until the frame boundary, and the run's
            // own sends are what this test captures.
            Connection = { LockstepClient = false }, Instance = new(),
        };
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var writer = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var reader = accepting.Result;
        var ciphers = new ConnectionCiphers(new byte[64], isClient: false);
        conn.Connection.Session = new("sanctum", writer.GetStream(), ciphers);
        return (conn, () =>
        {
            conn.Closed = true;
            writer.Dispose();
            reader.Dispose();
            listener.Stop();
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        });
    }
}
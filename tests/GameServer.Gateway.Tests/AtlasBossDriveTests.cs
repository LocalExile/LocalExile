using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// A spawned Shaper or Elder stood next to the player and did nothing at all (live 2026-11-10, area 1_1_2; the same
// spawn in MapWorldsShapersRealm looked like it worked, but its swings still never reached the player). The controller
// is driven in both places: it reaches Act and orders its first swing. One guard between the controller and the client
// then swallows every ordered swing while the player still has entry protection: Game.InGracePeriod in
// Monsters.MonsterSwing (Monsters.cs:1426), which the ordinary monsters' AI passes through as well. These tests
// drive Bind/Step with a hand-set clock and a real socket, so the halves are told apart.
[Trait("contract", "runtime")]
[Trait("kind", "integration")]
public sealed class AtlasBossDriveTests
{
    const uint BossId = 0x80000d4;
    const string Shaper = "Metadata/Monsters/AtlasBosses/TheShaperBoss";

    [Fact]
    public async Task A_shaper_in_melee_range_puts_its_first_swing_on_the_wire()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await accepting;

        var serverCiphers = new ConnectionCiphers(new byte[64], isClient: false);
        var clientCiphers = new ConnectionCiphers(new byte[64], isClient: true);
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            var (player, boss) = MeleeSetup(server.GetStream(), serverCiphers);
            var fight = new ShaperFight(BossId, boss, player);
            await fight.Bind(player);

            // The hand-set clock: Step's own `now` is what the rotation reads, so one step well past 0 is enough for
            // the melee branch (the variety's AttackRange is 12 and the player stands 5 cells away).
            await fight.Step(player, 5.0);
            Assert.True(boss.ActionGeneration > 0, "the controller ordered no action at all");

            // The wire carries it: the 0x1ab the client needs, decrypted back to the frame the client would read.
            var header = await ReadFrame(client.GetStream(), clientCiphers, 2);
            Assert.Equal(0x01ab, (ushort)(header[0] << 8 | header[1]));
            // MonsterSwing's own order (Monsters.MonsterSwingOrderLocked) is what stamps these.
            Assert.True(boss.SwingGeneration > 0, "the swing never went through the send gate");
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        }
    }

    // The creator is already in the fight's player list when the fight is built, so the old constructor added it to
    // `bound` too and the first Bind returned early: the creator never received the one bar the other viewers get.
    // This drives the first host Bind with a real socket and checks the 0x02bc state-machine record itself.
    [Fact]
    public async Task The_creator_gets_the_boss_bar_on_the_first_bind()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await accepting;

        var serverCiphers = new ConnectionCiphers(new byte[64], isClient: false);
        var clientCiphers = new ConnectionCiphers(new byte[64], isClient: true);
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            var (player, boss) = MeleeSetup(server.GetStream(), serverCiphers);
            boss.States = new StateMachineData([0, 0], 0, ["boss_life_bar", "aggro"]);
            var fight = new ShaperFight(BossId, boss, player);

            await fight.Bind(player);

            var header = await ReadFrame(client.GetStream(), clientCiphers, 2);
            Assert.Equal(0x02bc, (ushort)(header[0] << 8 | header[1]));
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        }
    }

    [Fact]
    public async Task Entry_protection_leaves_the_ordered_swing_off_the_wire()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await accepting;

        var serverCiphers = new ConnectionCiphers(new byte[64], isClient: false);
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            var (player, boss) = MeleeSetup(server.GetStream(), serverCiphers);
            // Exactly what PlayerEnteredArea starts: Monsters.MonsterSwing returns before it orders anything while this
            // is up, so the live windows (every one of them inside a fresh ~60 s window) saw no swing at all.
            player.EntryProtection.Start(0, (100, 100), GracePeriod.BuffRow, town: false, hideout: false);
            Assert.True(Game.InGracePeriod(player));
            var fight = new ShaperFight(BossId, boss, player);
            await fight.Bind(player);

            // The controller still drives: the same step that put 0x1ab on the wire above orders its swing here too
            // (the fight's own trace prints "swing 481 returned after 0 ms"). Only the wire is silent.
            await fight.Step(player, 5.0);
            Assert.True(boss.ActionGeneration > 0, "the controller ordered no action at all");

            // MonsterSwing returns at its entry-protection check before its first await, so nothing is pending here:
            // no wait on real time is needed to see that nothing was written.
            Assert.Equal(0, client.Available);
            // The swing never reached the send gate, which is what stamps this.
            Assert.Null(boss.SwingGeneration);
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        }
    }

    [Fact]
    public async Task Maven_memory_game_intermission_does_not_emit_native_memory_game_action()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await accepting;

        var serverCiphers = new ConnectionCiphers(new byte[64], isClient: false);
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            var player = new Player(new(1, "MavenBoss", 100, 100, 100, 100, null, []), 1, 1)
            {
                Instance = new(),
                PlayerLife = 1000,
                Connection = { PlayerSent = true },
                Character = { Name = "MavenDrive" }
            };
            player.Connection.Session = new("127.0.0.1:1", server.GetStream(), serverCiphers);
            player.Walk.Teleport(100, 100, 0);

            var variety = new MonsterCatalog().Find(AtlasBosses.Maven);
            Assert.NotNull(variety);
            Assert.True(AtlasBosses.IsBoss(variety));
            var boss = new SpawnedMonster("The Maven@84", new PlayerWalk(100, 95, 40, null, size: 2), 60, 6, maxLife: 1000)
            {
                Variety = variety, Level = 84, Life = 750, MaxLife = 1000, LifePhases = new([75, 50, 25]),
            };
            player.Area.Monsters[BossId] = boss;

            var fight = new MavenFight(BossId, boss, player);
            await fight.Bind(player);
            await fight.Step(player, 5.0);

            Assert.True(boss.LifePhases!.Active, "Memory Game intermission should start at 75% life");
            Assert.Equal(0, boss.ActionGeneration);
            Assert.Null(boss.SwingGeneration);
            Assert.DoesNotContain(11736, AtlasBosses.MavenEffects);
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        }
    }

    // A connection whose player stands five cells from a spawned Shaper, in a real socket: the boss monster
    // SpawnMonster builds for /spawn_mob Metadata/Monsters/AtlasBosses/TheShaperBoss@83 unique (the variety's row, its
    // life, its three life thresholds), placed in the connection's own monster table under the id the live run used.
    static (Player Player, SpawnedMonster Boss) MeleeSetup(NetworkStream toClient, ConnectionCiphers serverCiphers)
    {
        var player = new Player(new(1, "boss-drive", 100, 100, 100, 100, null, []), 1, 1)
        {
            PlayerLife = 1000,
            Connection = { PlayerSent = true },
            Character = { Name = "BossDrive" }
        };
        player.Connection.Session = new("127.0.0.1:1", toClient, serverCiphers);
        player.Walk.Teleport(100, 100, 0);
        var variety = new MonsterCatalog().Find(Shaper);
        Assert.NotNull(variety);
        Assert.True(AtlasBosses.IsBoss(variety));
        var boss = new SpawnedMonster("The Shaper@83", new PlayerWalk(100, 95, 20, null, size: 2), 60, 6, maxLife: 3129484)
        {
            Variety = variety, Level = 83, Life = 3129484, MaxLife = 3129484, LifePhases = new([75, 50, 25]),
        };
        player.Area.Monsters[BossId] = boss;
        return (player, boss);
    }

    // Two viewers bind on the fight's first pass. ShowBossLifeBar is a world record: an unscoped send is published
    // once per Bind into AreaDelta, so every viewer received both copies (live 2026-12-06: two identical 0x02bc
    // lines per connection). Bind owns the per-viewer bar, so each call must be viewer-scoped; a late joiner gets
    // only its own record and the existing viewers get nothing more.
    [Fact]
    public async Task Each_viewer_gets_one_viewer_scoped_boss_bar()
    {
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            var instance = new InstanceState();
            var layout = new AreaLayout(1, "atlas-bar", 300, 300, 100, 100, (_, _) => true, []);
            Player Viewer(uint id)
            {
                var viewer = new Player(layout, id, 1)
                {
                    Instance = instance,
                    PlayerLife = 1000,
                    Connection = { PlayerSent = true },
                    Character = { Name = $"AtlasBar{id}" },
                };
                viewer.Connection.WorldOutput.Begin(1);
                viewer.Walk.Teleport(100, 100, 0);
                instance.AddPlayer(viewer);
                return viewer;
            }
            var first = Viewer(1);
            var second = Viewer(2);
            var variety = new MonsterCatalog().Find(Shaper);
            Assert.NotNull(variety);
            var boss = new SpawnedMonster("The Shaper@83", new PlayerWalk(100, 95, 20, null, size: 2), 60, 6, maxLife: 3129484)
            {
                Variety = variety, Level = 83, Life = 3129484, MaxLife = 3129484, LifePhases = new([75, 50, 25]),
                States = new StateMachineData([0, 0], 0, ["boss_life_bar", "aggro"]),
            };
            first.Area.Monsters[BossId] = boss;
            var area = first.Area;
            var previousOwner = GameArea.Own(area);
            try
            {
                var fight = new ShaperFight(BossId, boss, first);
                await fight.Bind(first);
                await fight.Bind(second);

                var bars = BossBars(area.Delta.Take());
                Assert.Equal(2, bars.Length);
                Assert.Contains(bars, record => ReferenceEquals(record.Only, first));
                Assert.Contains(bars, record => ReferenceEquals(record.Only, second));
                Assert.DoesNotContain(bars, record => record.Only is null);

                // The host binds every viewer every frame: a repeated Bind for an already-bound viewer adds nothing.
                await fight.Bind(first);
                Assert.Empty(BossBars(area.Delta.Take()));

                var late = Viewer(3);
                await fight.Bind(late);
                Assert.Same(late, Assert.Single(BossBars(area.Delta.Take())).Only);

                // Leaving releases the bind: coming back must show the bar to this viewer again, and only to it.
                fight.Unbind(first);
                await fight.Bind(first);
                Assert.Same(first, Assert.Single(BossBars(area.Delta.Take())).Only);
            }
            finally { GameArea.Own(previousOwner); }
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
        }
    }

    static AreaDelta.Record[] BossBars(IReadOnlyList<AreaDelta.Record> records) =>
        [.. records.Where(record => record.Entity == BossId && record.Bytes.Length >= 2
            && BinaryPrimitives.ReadUInt16BigEndian(record.Bytes) == 0x02bc)];

    static async Task<byte[]> ReadFrame(NetworkStream stream, ConnectionCiphers ciphers, int length)
    {
        var bytes = new byte[length];
        int read = 0;
        while (read < length)
        {
            int n = await stream.ReadAsync(bytes.AsMemory(read)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        ciphers.Receive.Process(bytes);
        return bytes;
    }
}

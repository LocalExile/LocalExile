using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using League = GameServer.Core.Accounts.League;


// The Gateway's repeatable in-process measurements (Agents/docs/dev/performance.md), run from the repository root:
//   dotnet run -c Release --project scripts/perf/PerfBench -- <catalogue|area|busy|boss|planner|single|idle|sweep|statflips|poolflips|fight|lockstep|killburst|juiced>
// The first-player catalogue loads, an area instance's creation (server level generation, layout, monster population),
// a busy instance's monster AI with its swings and projectiles, a pinnacle boss's area host pass and controller, the AI
// planner alone, one player's memory through the town, a combat area and a boss area, and one idle player's per-connection
// loops, one player's stat builds while poison and movement flip, a many-skill character's Smite fight, and server-side
// lockstep request->frame latency, plus dense projectile contacts and shatters (killburst) and a T16 Standard map (juiced,
// build GameServer.slnx -c Release first). One scenario per process
// (catalogues load once per process). Results go to stdout and as JSON lines to artifacts/perf/bench.jsonl
// (Game_PERF_LABEL names the run). The level generation needs the client in Client/ (either layout) and Node (Tools/ooz), as the
// Gateway's own. Not a test: it waits on real time and measures this machine.
static class PerfBenchMain
{
    // Not top-level statements: their class would be named Program, beside the Gateway's own.
    static async Task<int> Main(string[] args)
    {
        // ConnectionPerformance reads the lag switch once, at type initialization.
        if (args.FirstOrDefault() is "killburst" or "juiced")
        {
            var trace = Environment.GetEnvironmentVariable("Game_TRACE");
            Environment.SetEnvironmentVariable("Game_TRACE", string.IsNullOrEmpty(trace) ? "lag" : trace + ",lag");
        }
        if (args.FirstOrDefault() == "juiced") { await PerfBench.Juiced(); return 0; }
        // The game data built before anything reads it, as the Gateway does before it listens (the tests' TestEnvironment);
        // catalogue and single measure those loads themselves.
        if (args.FirstOrDefault() is not ("catalogue" or "single")) PerfBench.LoadWorld();
        // The game module, as the Gateway loads it: it gives the framework its game logic (the loops ask for it).
        var lifetime = new ModuleLifetime("Game");
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        // Its systems in each area's world (stats, AI, ailments, movement) and its stat hand-over, as its Load gives them.
        if (args.FirstOrDefault() is not ("catalogue" or "single"))
        {
            var context = new PerfModuleContext(lifetime);
            AreaSetup.Load(context);
            Game.LoadStats(context);
        }
        try
        {
            switch (args.FirstOrDefault() ?? "")
            {
                case "catalogue": PerfBench.Catalogue_loads(); break;
                case "area": await PerfBench.Area_instance_creation(); break;
                case "busy": await PerfBench.Busy_instance_ticks(); break;
                case "boss": await PerfBench.Pinnacle_boss_ticks(); break;
                case "planner": await PerfBench.Monster_planner(); break;
                case "kits": await PerfBench.Multi_skill_kits(); break;
                case "single": await PerfBench.Single_player_memory(); break;
                case "idle": await PerfBench.Idle_player_cpu(); break;
                case "sweep": await PerfBench.Area_sweep(); break;
                case "stats": PerfBench.Player_stat_builds(); break;
                case "statflips": PerfBench.Statflips_stat_builds(); break;
                case "poolflips": PerfBench.Poolflips_stat_builds(); break;
                case "skills": PerfBench.Player_skill_builds(); break;
                case "fight": await PerfBench.Many_skill_fight(); break;
                case "killburst": await PerfBench.Killburst(); break;
                case "lockstep": await PerfBench.Lockstep_responsiveness(); break;
                case "pause": await PerfBench.Pause_and_resume(); break;
                case "rf": await PerfBench.Righteous_fire_toggles(); break;
                case "charges": ChargeRollsBench.Run(PerfBench.Record); break;
                default: Console.Error.WriteLine("usage: PerfBench catalogue|area|busy|boss|planner|kits|single|idle|sweep|stats|statflips|poolflips|skills|fight|lockstep|killburst|juiced|pause|rf|charges"); return 2;
            }
        }
        // The run's save database (EnsureSaves), deleted here: a ProcessExit handler ran too late to let go of it.
        finally { lifetime.Stop(ex => Console.Error.WriteLine(ex)); PerfBench.DeleteSaves(); }
        return 0;
    }
}

static class PerfBench
{
    static readonly string Label = Environment.GetEnvironmentVariable("Game_PERF_LABEL") ?? "run";

    // The results go to the real stdout: the scenarios' own logging goes to a file (ConsoleLog).
    static readonly TextWriter Out = Console.Out;

    internal static void Record(string scenario, string metric, double value, string unit)
    {
        Out.WriteLine($"{scenario,-24} {metric,-48} {value,12:0.###} {unit}");
        Directory.CreateDirectory(Path.Combine("artifacts", "perf"));
        File.AppendAllText(Path.Combine("artifacts", "perf", "bench.jsonl"), JsonSerializer.Serialize(new
        {
            label = Label, scenario, metric, value = Math.Round(value, 3), unit,
            at = DateTimeOffset.Now.ToString("O"),
        }) + "\n");
    }

    sealed class Wire : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        public readonly TcpClient Writer = new(), Reader;
        public readonly ConnectionCiphers Ciphers = new(new byte[64], isClient: false);
        readonly CancellationTokenSource stop = new();
        readonly Task draining;
        public long Received;

        public Wire()
        {
            listener.Start();
            var accepting = listener.AcceptTcpClientAsync();
            Writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            Reader = accepting.GetAwaiter().GetResult();
            // The client side reads everything, as a client does, so the server's sends never block on a full buffer.
            draining = Task.Run(async () =>
            {
                byte[] buffer = new byte[64 * 1024];
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        int n = await Reader.GetStream().ReadAsync(buffer, stop.Token);
                        if (n == 0) break;
                        Interlocked.Add(ref Received, n);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            });
        }

        public NetworkStream Stream => Writer.GetStream();

        public void Dispose()
        {
            stop.Cancel();
            Writer.Dispose(); Reader.Dispose(); listener.Stop();
            try { draining.Wait(2000); } catch (AggregateException) { }
        }
    }

    // The Gateway's log as a server writes it (live.ps1 redirects stdout to a file; ServerLog stamps every line), so the
    // logging a scenario does costs what it costs in a server. Once per test process (perf runs only).
    static readonly Lazy<string> ConsoleLog = new(() =>
    {
        string path = Path.GetFullPath(Path.Combine("artifacts", "perf", $"console-{Environment.ProcessId}.log"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Console.SetOut(new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
        GameServer.Core.Diagnostics.ServerLog.Install("gateway");
        return path;
    });

    static long LogLines()
    {
        using var reader = new StreamReader(new FileStream(ConsoleLog.Value, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        long lines = 0;
        while (reader.ReadLine() is not null) lines++;
        return lines;
    }

    static Player Player(AreaLayout layout, uint seed, Wire wire)
    {
        EnsureSaves();
        // Game_PERF_CHARACTER (with Game_PERF_SAVES, a copy of a characters.db): that saved character, its class, level,
        // passives and gear, loaded as a login does (Game.LoadProgress), in its league.
        var saved = SavedCharacter();
        var player = new Player(layout, 1, seed)
        {
            Character = { Name = saved?.Name ?? "PerfBench" + Guid.NewGuid().ToString("N"), ClassRow = saved?.ClassRow ?? 1, League = saved?.League },
            Connection = { PlayerSent = true, Session = new("perf", wire.Stream, wire.Ciphers) },
            Instance = new()
        };
        Program.ConnectionMetrics.Add(wire.Ciphers, player.Connection.Performance);
        if (saved is { } character)
        {
            Game.LoadProgress(player, character.Level);
            player.PlayerLife = player.Pools.Life;
            player.PlayerMana = player.Pools.Mana;
            return player;
        }
        // Nothing the monsters do ends the measurement: a large life pool, and no death screen.
        player.Pools = Game.PoolsFor(player, 40) with { Life = 100_000_000, Mana = 1000 };
        player.PlayerLife = player.Pools.Life;
        player.PlayerMana = 1000;
        return player;
    }

    static (string Name, int ClassRow, int Level, string League)? SavedCharacter()
    {
        if (Environment.GetEnvironmentVariable("Game_PERF_CHARACTER") is not { Length: > 0 } name) return null;
        return Saves.Db.Read(() =>
        {
            using var cmd = Saves.Db.Command("select class, level, league from account_characters where name = @n", ("@n", name));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException($"no character {name} in the save copy");
            return (name, Program.Skills.RowOfClass(r.GetInt32(0)), r.GetInt32(1), r.GetString(2));
        });
    }

    static Task PopulateArea(Wire wire, Player player) => Game.PopulateArea(player);

    static string? _world;

    // A copy of world.db (or built from sql/ on a clean checkout), then the client tables and the catalogues.
    public static void LoadWorld(bool loadGame = true)
    {
        GameServer.Storage.SqlUpdater.Update(GameServer.Core.ClientTables.DefaultPath, "client", log: _ => { });
        _world = Path.Combine(Path.GetTempPath(), $"localexile-perf-world-{Guid.NewGuid():N}.db");
        if (File.Exists(GameData.DefaultPath)) File.Copy(GameData.DefaultPath, _world);
        GameData.Open(_world);
        GameServer.Core.ClientTables.LoadAll();
        WorldLoader.Load();
        if (loadGame) GameServer.Modules.Game.GameModule.LoadData();
    }

    // What the area-generated message (0x7d) starts: the world frames (the area's driver, its systems and the monster AI)
    // and the player's updates. The returned task ends a little after the player closes.
    static async Task StartArea(Player player)
    {
        Game.ActivateResourceEffects(player, Game.ProjectileWorldTime(player));
        Program.StartWorldFrames(player);
        Program.ActivatePlayerUpdates(player);
        while (!player.Closed) await Task.Delay(100);
        await Task.Delay(500);
    }

    // A save database of its own for the run (the characters the scenarios create); Main deletes it.
    static string? _saves;
    static void EnsureSaves()
    {
        if (_saves != null) return;
        _saves = Path.Combine(Path.GetTempPath(), $"localexile-perf-{Guid.NewGuid():N}.db");
        // A copy of a real save database (Game_PERF_SAVES): the run writes to its own copy of the copy.
        if (Environment.GetEnvironmentVariable("Game_PERF_SAVES") is { Length: > 0 } from) File.Copy(from, _saves);
        Saves.Open(_saves);
    }

    public static void DeleteSaves()
    {
        if (_saves != null)
        {
            Saves.Db.Dispose();
            foreach (string f in new[] { _saves, _saves + "-wal", _saves + "-shm" })
                try { File.Delete(f); }
                catch (IOException e) { Console.Error.WriteLine($"perfbench: {f} not deleted: {e.Message}"); }
            _saves = null;
        }
        if (_world != null)
        {
            try { GameData.Close(); } catch { }
            foreach (string f in new[] { _world, _world + "-wal", _world + "-shm" })
                try { File.Delete(f); }
                catch (IOException e) { Console.Error.WriteLine($"perfbench: {f} not deleted: {e.Message}"); }
            _world = null;
        }
    }

    static long Allocated() => GC.GetTotalAllocatedBytes(precise: false);

    static double PrivateMegabytes()
    {
        using var self = Process.GetCurrentProcess();
        return self.PrivateMemorySize64 / 1048576.0;
    }

    // What the first player in a fresh Gateway loads: the catalogues behind an item, a skill, a stat key, a monster
    // and an area (each is loaded once per process, so the order matters and is fixed).
    public static void Catalogue_loads()
    {
        var steps = new (string Name, Action Load)[]
        {
            ("Program statics", () => _ = Program.Items),
            ("Stats", () => Program.Stats.Key("base_maximum_life")),
            ("Items (BaseItemTypes)", () => Program.Items.Find("Iron Ring")),
            ("Items.Mods (Mods.json)", () => _ = Program.Items.Mods.All.Count),
            ("Skills", () => Program.Skills.RowOfClass(1)),
            // The ActiveSkillType sets (instant, attack, aura Ã¢â‚¬Â¦) a player's and the monsters' skills ask for.
            ("Skill type sets", () =>
            {
                var skills = new SkillCatalog();
                _ = skills.IsInstant(0) | skills.IsMovement(0) | skills.IsRangedAttack(0) | skills.IsSpell(0) | skills.IsWarcry(0)
                    | skills.IsAura(0, [0]) | skills.IsBrand(0);
            }),
            ("Monsters", () => Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBiteRaise")),
            ("Packs", () => Game.Packs.For("1_1_2")),
            ("Area transitions", () => AreaTransitionCatalog.HashOf("1_1_2")),
            ("Waypoints", () => _ = WaypointCatalog.Areas),
            ("Passive tree", () => Program.Passives.Find(0)),
        };
        double total = 0;
        foreach (var (name, load) in steps)
        {
            long live = GC.GetTotalMemory(forceFullCollection: true);
            long before = Allocated();
            var clock = Stopwatch.StartNew();
            load();
            total += clock.Elapsed.TotalMilliseconds;
            Record("catalogue", $"{name} ms", clock.Elapsed.TotalMilliseconds, "ms");
            Record("catalogue", $"{name} allocated MB", (Allocated() - before) / 1048576.0, "MB");
            Record("catalogue", $"{name} retained MB", (GC.GetTotalMemory(forceFullCollection: true) - live) / 1048576.0, "MB");
        }
        Record("catalogue", "total ms", total, "ms");
        if (typeof(Program).Assembly.GetType("GameTables") is { } tables
            && tables.GetProperty("Counts")?.GetValue(null) is ValueTuple<long, long> counts)
        {
            Record("catalogue", "shared table parses", counts.Item1, "");
            Record("catalogue", "shared table reuses", counts.Item2, "");
        }
        // A per-gem question the skill panel and every hit ask (three type sets per call).
        {
            const int Calls = 1_000_000;
            bool any = false;
            long before = Allocated();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < Calls; i++) any |= Program.Skills.IsRangedAttack(i & 0x3ff);
            Record("catalogue", "IsRangedAttack ns per call", clock.Elapsed.TotalMilliseconds * 1e6 / Calls, "ns");
            Record("catalogue", "IsRangedAttack bytes per call", (Allocated() - before) / (double)Calls, "B");
            GC.KeepAlive(any);
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        Record("catalogue", "live heap after full GC MB", GC.GetTotalMemory(false) / 1048576.0, "MB");
        Record("catalogue", "process private MB", PrivateMegabytes(), "MB");
    }

    // What a single-player Gateway keeps: the startup loads (GameData.Open, as Program does), then a player's first
    // loads, the town and one area with its monsters; after the loads' buffers are released and a full collection, the
    // heap, its large-object part (where ArrayPool keeps parse buffers) and the process's private bytes.
    public static async Task Single_player_memory()
    {
        _ = ConsoleLog.Value;
        string db = Path.Combine(Path.GetTempPath(), $"localexile-perf-{Guid.NewGuid():N}.db");
        File.Copy(Path.Combine("data", "validation-characters.db"), db);
        File.Copy(Path.Combine("data", "validation-characters-auth.db"), GameServer.Storage.SaveDatabase.AuthPathFor(db));
        try
        {
            void Snapshot(string phase)
            {
                if (typeof(Program).Assembly.GetType("GameTables")?.GetMethod("Release") is { } release) release.Invoke(null, null);
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                var info = GC.GetGCMemoryInfo();
                Record("single", $"{phase}: heap MB", info.HeapSizeBytes / 1048576.0, "MB");
                Record("single", $"{phase}: large-object heap MB", info.GenerationInfo[3].SizeAfterBytes / 1048576.0, "MB");
                Record("single", $"{phase}: GC committed MB", info.TotalCommittedBytes / 1048576.0, "MB");
                Record("single", $"{phase}: process private MB", PrivateMegabytes(), "MB");
            }
            var open = typeof(Program).Assembly.GetType("GameTables")?.GetMethod("Isolated", [typeof(Action)]);
            Action startup = () => GameData.Open(db);
            if (open is not null) open.Invoke(null, [startup]); else startup();
            Snapshot("startup");
            _ = Program.Stats.Key("base_maximum_life"); _ = Program.Skills.RowOfClass(1); _ = Program.Skills.IsRangedAttack(0);
            _ = Program.Passives.Find(0); _ = WaypointCatalog.Areas;
            // One player's way: the town, a combat area with its monsters, then a boss area (Hillock on The Twilight
            // Strand), each entered as a connection does (layout, then the area's packs); every layout stays held, as a
            // connection holds its own.
            var held = new List<AreaLayout>();
            foreach (var (name, hash, seed) in new[] { ("town", AreaLayouts.LioneyesWatch, 1u), ("combat area 1_1_2", AreaLayouts.TheCoast, 1u),
                ("boss area 1_1_1", AreaTransitionCatalog.HashOf("1_1_1")!.Value, 1u) })
            {
                var layout = AreaLayouts.For(hash, seed);
                held.Add(layout);
                using var wire = new Wire();
                var player = Player(layout, seed, wire);
                await PopulateArea(wire, player);
                Record("single", $"{name}: monsters", player.Area.Monsters.Count, "");
                Snapshot(name);
                player.Closed = true;
            }
            if (typeof(ServerLevels).GetField("_fs", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is { } fs)
                foreach (string field in new[] { "_cacheBytes", "_chunkBytes" })
                    if (fs.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance) is { } f)
                        Record("single", $"game files {field} MB", (long)f.GetValue(fs)! / 1048576.0, "MB");
            await Hold("single");
            GC.KeepAlive(held);
        }
        finally
        {
            GameData.Close();
            foreach (string f in new[] { db, db + "-wal", db + "-shm" }) try { File.Delete(f); } catch (IOException) { }
        }
    }

    // One player standing in town: the per-connection loops the game module starts once the area is generated (as its
    // Messages does on 0x7d: monster regeneration, the server frames, the monster AI, living collisions, the player tick,
    // continuous recovery, charges, fortification, rage, flask charges; the feature modules' own loops are not started),
    // over a loopback connection whose client side reads everything. The measure is the process CPU per second after a
    // warm-up, and what the loops allocate.
    public static async Task Idle_player_cpu()
    {
        _ = ConsoleLog.Value;
        var town = AreaLayouts.For(AreaLayouts.LioneyesWatch, 1);
        using var wire = new Wire();
        var player = Player(town, 1, wire);
        var area = StartArea(player);
        await Task.Delay(TimeSpan.FromSeconds(5));
        using var self = Process.GetCurrentProcess();
        self.Refresh();
        var cpuBefore = self.TotalProcessorTime;
        long allocated = Allocated();
        long received = Interlocked.Read(ref wire.Received);
        var clock = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(20));
        self.Refresh();
        double seconds = clock.Elapsed.TotalSeconds;
        Record("idle player", "process CPU ms per second", (self.TotalProcessorTime - cpuBefore).TotalMilliseconds / seconds, "ms/s");
        Record("idle player", "allocated KB per second", (Allocated() - allocated) / 1024.0 / seconds, "KB/s");
        Record("idle player", "bytes sent per second", (Interlocked.Read(ref wire.Received) - received) / seconds, "B/s");
        player.Closed = true;
        await area;
    }

    // An area instance as a player's entry creates it: the layout (generated by the server for a supported area, at a
    // seed nobody asked for before), then the area's monster packs placed and created over a connection.
    public static async Task Area_instance_creation()
    {
        _ = ConsoleLog.Value;
        string[] areas = ["1_1_2", "1_1_3", "1_1_4_1", "1_1_5", "1_1_7_1", "1_2_1"];
        // Game_PERF_MORE_AREAS=N: then the layouts of N more supported areas (no monsters), as a long session visits
        // them, for what the caches grow to.
        int more = int.TryParse(Environment.GetEnvironmentVariable("Game_PERF_MORE_AREAS"), out int n) ? n : 0;
        if (more > 0)
            areas = [.. areas, .. ServerLevels.Supported.Except(areas).Order(StringComparer.Ordinal)
                .Where(a => AreaTransitionCatalog.HashOf(a) is not null).Take(more)];
        bool first = true;
        AreaLayout? held = null;   // as a connection holds its layout while the others are generated
        foreach (string id in areas)
        {
            if (AreaTransitionCatalog.HashOf(id) is not ushort hash || !ServerLevels.IsSupported(id)) continue;
            if (Array.IndexOf(areas, id) >= 6)
            {
                var timer = Stopwatch.StartNew();
                AreaLayouts.For(hash, (uint)(1000 + Array.IndexOf(areas, id)));
                Record("area", "more: layout ms", timer.Elapsed.TotalMilliseconds, "ms");
                continue;
            }
            // A seed per area and run that no earlier generation cached.
            uint seed = (uint)(1000 + Array.IndexOf(areas, id));
            long live = GC.GetTotalMemory(forceFullCollection: true);
            long before = Allocated();
            var clock = Stopwatch.StartNew();
            var layout = AreaLayouts.For(hash, seed);
            double layoutMs = clock.Elapsed.TotalMilliseconds;
            held ??= layout;
            Record("area", $"{id} layout{(first ? " (first: opens the game files)" : "")} ms", layoutMs, "ms");
            Record("area", $"{id} layout allocated MB", (Allocated() - before) / 1048576.0, "MB");
            Record("area", $"{id} layout retained MB", (GC.GetTotalMemory(forceFullCollection: true) - live) / 1048576.0, "MB");
            first = false;
            using var wire = new Wire();
            var player = Player(layout, seed, wire);
            before = Allocated();
            clock.Restart();
            await PopulateArea(wire, player);
            Record("area", $"{id} populate ms", clock.Elapsed.TotalMilliseconds, "ms");
            Record("area", $"{id} populate allocated MB", (Allocated() - before) / 1048576.0, "MB");
            Record("area", $"{id} monsters", player.Area.Monsters.Count, "");
            player.Closed = true;
        }
        // What the Gateway keeps afterwards: the generated levels (ServerLevels keeps the last few), the game files'
        // caches and the catalogues.
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        Record("area", "live heap after full GC MB", GC.GetTotalMemory(false) / 1048576.0, "MB");
        Record("area", "process private MB", PrivateMegabytes(), "MB");
        if (typeof(ServerLevels).GetField("_fs", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is { } fs)
        {
            foreach (string field in new[] { "_cacheBytes", "_chunkBytes" })
                if (fs.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance) is { } f)
                    Record("area", $"game files {field} MB", (long)f.GetValue(fs)! / 1048576.0, "MB");
            if (fs.GetType().GetField("_bundleReads", BindingFlags.NonPublic | BindingFlags.Instance) is { } reads)
                Record("area", "game files bundle reads", (long)reads.GetValue(fs)!, "");
        }
        // The first layout's level, held all along: still there, not generated again (1 = the same level).
        if (held?.Level is { } level)
        {
            var timer = Stopwatch.StartNew();
            bool same = ReferenceEquals(ServerLevels.For(held.Id, 1000u), level);
            Record("area", "held level kept", same ? 1 : 0, "");
            Record("area", "held level lookup ms", timer.Elapsed.TotalMilliseconds, "ms");
            // What a projectile step's grid and height lookups pay per call (ProjectileGrid, TerrainHeights).
            const int Calls = 1_000_000;
            timer.Restart();
            for (int i = 0; i < Calls; i++) ProjectileGrid.Blocks(held.Id, 1000u, i & 0xff, 100);
            Record("area", "ProjectileGrid.Blocks ns per call (generated level)", timer.Elapsed.TotalMilliseconds * 1e6 / Calls, "ns");
            timer.Restart();
            for (int i = 0; i < Calls; i++) TerrainHeights.At(held.Id, 1000u, i & 0xff, 100);
            Record("area", "TerrainHeights.At ns per call (generated level)", timer.Elapsed.TotalMilliseconds * 1e6 / Calls, "ns");
        }
        // The generated levels ServerLevels keeps for the next entry (their grids; the doodad lists are small beside them).
        if (typeof(ServerLevels).GetField("Generated", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null)
            is System.Collections.IDictionary kept)
        {
            long bytes = kept.Values.Cast<object>().Select(v => v.GetType().GetField("Level")?.GetValue(v)).OfType<ServerLevels.Level>()
                .Sum(l => (long)l.Walk.Length + l.Heights.Length * 2L + l.Projectile.Length);
            Record("area", "kept levels", kept.Count, "");
            Record("area", "kept levels' grids MB", bytes / 1048576.0, "MB");
        }
        if (typeof(Program).Assembly.GetType("GameTables") is { } tables
            && tables.GetProperty("Counts")?.GetValue(null) is ValueTuple<long, long> counts)
        {
            Record("area", "shared table parses", counts.Item1, "");
            Record("area", "shared table reuses", counts.Item2, "");
        }
        await Hold("area");
    }

    // Game_PERF_HOLD=1: the test waits (up to 2 minutes) with its state alive until artifacts/perf/<name>.release
    // exists, after writing its process id to artifacts/perf/<name>.pid, for `dotnet-gcdump collect -p <pid>`.
    static async Task Hold(string name)
    {
        if (Environment.GetEnvironmentVariable("Game_PERF_HOLD") != "1") return;
        string folder = Path.Combine("artifacts", "perf"), release = Path.Combine(folder, name + ".release");
        File.Delete(release);
        File.WriteAllText(Path.Combine(folder, name + ".pid"), Environment.ProcessId.ToString());
        for (var clock = Stopwatch.StartNew(); !File.Exists(release) && clock.Elapsed < TimeSpan.FromMinutes(2);) await Task.Delay(200);
    }

    // A busy instance, the same in every run: the kinds of the area's scattered packs (and a Sand Spitter, for
    // projectiles), Crowd of them around a player who keeps walking, so they chase, surround, swing and shoot, and Idle
    // more farther away, as the rest of an area's population. (PopulateArea is not used: its placement is seeded with
    // the process's randomized HashCode.)
    static async Task<(Wire Wire, Player Player, (int X, int Y)[] Path)> BusyInstance()
    {
        _ = ConsoleLog.Value;
        var wire = new Wire();
        const string id = "1_1_2";
        const int Crowd = 60;
        // Game_PERF_IDLE / Game_PERF_IDLE_MIN / Game_PERF_IDLE_SPREAD: the LOD measurement's idle crowd (defaults keep
        // the historical 140 idle, at least 150 cells away and up to 400). A smaller minimum with a tighter spread
        // makes them awake but idle, which is what simulation LOD targets.
        int Idle = int.TryParse(Environment.GetEnvironmentVariable("Game_PERF_IDLE"), out int idle) ? idle : 140;
        int idleMin = int.TryParse(Environment.GetEnvironmentVariable("Game_PERF_IDLE_MIN"), out int min) ? min : 150;
        int idleSpread = int.TryParse(Environment.GetEnvironmentVariable("Game_PERF_IDLE_SPREAD"), out int spreadMax) ? spreadMax : 400;
        ushort hash = AreaTransitionCatalog.HashOf(id)!.Value;
        var layout = AreaLayouts.For(hash, 1);
        var player = Player(layout, 1, wire);
        var kinds = Game.Packs.For(id)!.Scattered.SelectMany(p => p.Pack.Entries).Select(e => Game.Monsters.Find(e.Variety.ToString()))
            .OfType<MonsterCatalog.Variety>().Where(v => v.Supported).DistinctBy(v => v.Row)
            // Monsters that wait buried rise on a wall-clock watch (MonsterEmerge): left out, so every run is the same.
            .Where(v => Game.Emerges.Kind(v, MonsterRarity.Normal) == EmergeKind.None).ToList();
        if (Game.Monsters.Find("Metadata/Monsters/SandSpitters/SandSpitterUntainted") is { Supported: true } spitter
            && Game.Emerges.Kind(spitter, MonsterRarity.Normal) == EmergeKind.None) kinds.Add(spitter);
        if (kinds.Count == 0) throw new InvalidOperationException("no monster kinds for the busy instance");
        var random = new Random(7);
        var (px, py) = (layout.SpawnX, layout.SpawnY);
        int placed = 0;
        for (int attempt = 0; placed < Crowd + Idle && attempt < (Crowd + Idle) * 50; attempt++)
        {
            int spread = placed < Crowd ? 40 : idleSpread;
            int x = px + random.Next(-spread, spread + 1), y = py + random.Next(-spread, spread + 1);
            if (placed >= Crowd && Math.Max(Math.Abs(x - px), Math.Abs(y - py)) < idleMin) continue;
            if (!layout.WalkableFor(x, y, 2)) continue;
            await Game.SpawnMonster(player, kinds[placed % kinds.Count], 5,
                MonsterRarity.Normal, x, y, log: false);
            placed++;
        }
        Record("busy", "monsters", player.Area.Monsters.Count, "");
        Record("busy", "kinds", kinds.Count, "");

        // The player walks between points around the spawn, as a player kiting the crowd.
        var path = new[] { (px + 12, py), (px, py + 12), (px - 12, py), (px, py - 12) }
            .Where(p => layout.WalkableFor(p.Item1, p.Item2, 0)).DefaultIfEmpty((px, py)).ToArray();
        return (wire, player, path);
    }

    // The real AI loop runs over the busy instance (RunMonsterAi, its swings, contacts and projectiles, every packet
    // encrypted and sent); the measure is the process CPU it costs per second of game time.
    public static async Task Busy_instance_ticks()
    {
        const double Seconds = 10;
        var (wire, player, path) = await BusyInstance();
        using var _ = wire;
        using var stop = new CancellationTokenSource();
        var walking = Task.Run(async () =>
        {
            for (int i = 0; !stop.IsCancellationRequested; i++)
            {
                var (x, y) = path[i % path.Length];
                player.Walk.Order(x, y, player.Clock.Elapsed.TotalSeconds);
                await Task.Delay(700);
            }
        });
        using var self = Process.GetCurrentProcess();
        var ai = StartArea(player);
        // A warm-up first (Game_PERF_WARMUP seconds, default 5): the JIT's tier-1 recompilation of the hot methods is a
        // one-time cost of a fresh process, not of a running server's instance.
        await Task.Delay(TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_WARMUP"), out var w) ? w : 5));
        self.Refresh();
        var cpuBefore = self.TotalProcessorTime;
        long allocatedBefore = Allocated();
        int gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        // Game_PERF_ALLOC=1: the runtime's allocation samples (one per ~100 KB) by type over the measured window.
        using var allocations = Environment.GetEnvironmentVariable("Game_PERF_ALLOC") == "1" ? new AllocationSampler() : null;
        long workBefore = ThreadPool.CompletedWorkItemCount;
        long sentBefore = Interlocked.Read(ref wire.Received);
        long linesBefore = LogLines();
        long thinksBefore = Game.SchedulerFor(player.Area).Planned;
        var clock = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(Seconds));
        double elapsed = clock.Elapsed.TotalSeconds;
        self.Refresh();
        double cpuMs = (self.TotalProcessorTime - cpuBefore).TotalMilliseconds;
        player.Closed = true;
        stop.Cancel();
        await ai;
        await walking;
        Record("busy", "process CPU ms per game second", cpuMs / elapsed, "ms/s");
        Record("busy", "allocated MB per game second", (Allocated() - allocatedBefore) / 1048576.0 / elapsed, "MB/s");
        Record("busy", "gen0 GCs per game second", (GC.CollectionCount(0) - gen0) / elapsed, "/s");
        Record("busy", "gen2 GCs", GC.CollectionCount(2) - gen2, "");
        if (allocations is not null)
            foreach (var (type, kb) in allocations.Top(25)) Record("busy alloc", type, kb / elapsed, "KB/s");
        Record("busy", "GC pause ms per game second", (GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds / elapsed, "ms/s");
        Record("busy", "thread-pool work items per game second", (ThreadPool.CompletedWorkItemCount - workBefore) / elapsed, "/s");
        Record("busy", "bytes sent per game second", (Interlocked.Read(ref wire.Received) - sentBefore) / elapsed, "B/s");
        Record("busy", "aggro monsters", player.Area.Monsters.Values.Count(m => m.Aggro), "");
        Record("busy", "AI thinks per game second", (Game.SchedulerFor(player.Area).Planned - thinksBefore) / elapsed, "/s");
        Record("busy", "log lines per game second", (LogLines() - linesBefore) / elapsed, "/s");
    }

    // A deterministic pinnacle-boss scene: one pinnacle boss in its own generated arena with a fixed ring of adds. The
    // first life threshold warms the authored intermission up; the measured window opens the second threshold, so the
    // phase transition is in the window without a fresh process's JIT in it. The area host pass, the boss controller step
    // and the executor all run. The measure is the process CPU per game second plus the host pass's own average/peak
    // against the 4 ms per-area-frame budget. Everything the scene creates is fixed (area, seed, spawn, add ring, boss and
    // thresholds); only the window waits on real time, as the busy scene's does.
    public static async Task Pinnacle_boss_ticks()
    {
        _ = ConsoleLog.Value;
        // The Gateway's GameModule.Load registers the Atlas area encounter; this process loads only the systems its
        // scenarios ask for, so register the one row this scene steps. Registering twice is a replace at the same index.
        Game.RegisterEncounter(new(EncounterRegistration.AllAreas, nameof(AtlasEncounters),
            ctx => new AtlasEncounters(ctx), CanRun: static area => area.Monsters.Count > 0));

        const string id = "MapWorldsShapersRealm";   // The Shaper's arena
        if (AreaTransitionCatalog.HashOf(id) is not ushort hash) throw new InvalidOperationException($"no area {id}");
        var layout = AreaLayouts.For(hash, 1);
        using var wire = new Wire();
        var player = Player(layout, 1, wire);
        // The live recipe's `/god immune`: the player watches the fight instead of dying to the arena (the game recomputes
        // a level-1 character's pools when its updates start, so the 100M test pool alone does not keep it up).
        player.God = true;
        player.Immune = true;

        const byte Level = 84;
        var bossVariety = Game.Monsters.Find(AtlasBosses.Shaper)
            ?? throw new InvalidOperationException("The Shaper is not in the monster catalogue");
        if (!bossVariety.Supported) throw new InvalidOperationException("The Shaper is not a supported variety");
        var (px, py) = (layout.SpawnX, layout.SpawnY);
        // 30 cells from the arrival: the first rotation chases or blinks instead of starting in melee.
        var bossAt = layout.Near((px + 30, py));
        uint bossId = await Game.SpawnMonster(player, bossVariety, Level, MonsterRarity.Unique, bossAt.X, bossAt.Y,
            unrisen: false, log: false);
        if (bossId == 0) throw new InvalidOperationException("The Shaper did not spawn");

        // The arena's own pack kinds where it has any, else an ordinary kind: the fixed ring of adds. Buried kinds rise on a
        // wall-clock watch, so they are left out (the busy scene's rule).
        var fodder = (Game.Packs.For(id)?.Scattered.SelectMany(p => p.Pack.Entries)
                .Select(e => Game.Monsters.Find(e.Variety.ToString())).OfType<MonsterCatalog.Variety>()
                .Where(v => v.Supported && Game.Emerges.Kind(v, MonsterRarity.Normal) == EmergeKind.None)
                .DistinctBy(v => v.Row) ?? [])
            .FirstOrDefault()
            ?? (Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite") is { Supported: true } zombie ? zombie : null);
        const int Adds = 12;
        int placed = 0;
        if (fodder is not null)
        {
            var random = new Random(7);
            for (int attempt = 0; placed < Adds && attempt < Adds * 50; attempt++)
            {
                const int spread = 18;
                int x = px + random.Next(-spread, spread + 1), y = py + random.Next(-spread, spread + 1);
                // Keep the player's own cell and the boss's approach clear.
                if (Math.Max(Math.Abs(x - px), Math.Abs(y - py)) < 10) continue;
                if (!layout.WalkableFor(x, y, 2)) continue;
                if (await Game.SpawnMonster(player, fodder, Level, MonsterRarity.Normal, x, y, unrisen: false, log: false) == 0)
                    continue;
                placed++;
            }
        }
        Record("boss", "monsters", player.Area.Monsters.Count, "");
        Record("boss", "adds", placed, "");

        var area = StartArea(player);
        // The pass, the controller step and the executor run from the first frame.
        await Task.Delay(300);
        if (!player.Area.Monsters.TryGetValue(bossId, out var boss) || boss.LifePhases is null)
            throw new InvalidOperationException("the boss left the area or has no life phases");
        // Engaged from the start, as a fight's first step marks it: the bar and the controller do not require it, but the
        // scene's state then reads like a live boss.
        boss.Aggro = true;
        // Warm up on the first named threshold (75%): its intermission, effects and the transition paths are a one-time
        // JIT/allocation cost of a fresh process, not a running fight's frame. The measured window then opens the second
        // threshold (50%), whose transition is the same authored code, warm.
        boss.Life = Math.Max(1u, (uint)((ulong)boss.MaxLife * 70 / 100));
        await Task.Delay(TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_WARMUP"), out var warmup) ? warmup : 8));

        var host = Game.EncounterPassFor(player.Area);
        host.ResetTimings();
        long passesBefore = host.Passes, skippedBefore = host.Skipped;
        var executor = Game.ExecutorFor(player.Area);
        long startedBefore = executor.Started, completedBefore = executor.Completed,
            rejectedBefore = executor.Rejected, cancelledBefore = executor.Cancelled;

        using var self = Process.GetCurrentProcess();
        self.Refresh();
        var cpuBefore = self.TotalProcessorTime;
        long allocatedBefore = Allocated();
        int gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        long sentBefore = Interlocked.Read(ref wire.Received);
        long linesBefore = LogLines();
        long thinksBefore = Game.SchedulerFor(player.Area).Planned;
        long framesBefore = player.Frames.Frame;
        // The slowest area systems: AreaSystems keeps only each system's last run, so sample while the window runs.
        var slowest = new Dictionary<string, double>(StringComparer.Ordinal);
        using var probeStop = new CancellationTokenSource();
        var probe = Task.Run(async () =>
        {
            while (!probeStop.IsCancellationRequested)
            {
                foreach (var system in player.Area.Systems.All)
                    if (system.LastMs > slowest.GetValueOrDefault(system.Name)) slowest[system.Name] = system.LastMs;
                await Task.Delay(2);
            }
        });
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_SECONDS"), out var s) ? s : 10;
        // The second threshold (50%): the next host pass enters the authored intermission (the shield, the blink and the
        // bullet-hell waves). Set here rather than rolled, so the phase transition always lands in the measured window.
        boss.Life = Math.Max(1u, (uint)((ulong)boss.MaxLife * 45 / 100));
        var clock = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        double elapsed = clock.Elapsed.TotalSeconds;
        self.Refresh();
        double cpuMs = (self.TotalProcessorTime - cpuBefore).TotalMilliseconds;
        // These are read before the close: the driver still runs, but each pass's timing is written once at its end.
        double hostPasses = host.Passes - passesBefore;
        double hostPeak = host.PeakMs;
        double hostTotal = host.TotalMs;
        // The executor's counters are process-long: the window's activity is their delta, the ownership invariant is
        // checked on the long values (a completion can land for an action that started before the window).
        long execStartedInWindow = executor.Started - startedBefore, execCompletedInWindow = executor.Completed - completedBefore,
            execRejectedInWindow = executor.Rejected - rejectedBefore, execCancelledInWindow = executor.Cancelled - cancelledBefore;
        long execStarted = executor.Started, execCompleted = executor.Completed, execRejected = executor.Rejected,
            execCancelled = executor.Cancelled;
        int execActive = executor.ActiveCount;
        var budget = player.Frames.Budget();
        probeStop.Cancel();
        await probe;

        Record("boss", "process CPU ms per game second", cpuMs / elapsed, "ms/s");
        Record("boss", "allocated MB per game second", (Allocated() - allocatedBefore) / 1048576.0 / elapsed, "MB/s");
        Record("boss", "gen0 GCs per game second", (GC.CollectionCount(0) - gen0) / elapsed, "/s");
        Record("boss", "gen2 GCs", GC.CollectionCount(2) - gen2, "");
        Record("boss", "GC pause ms per game second", (GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds / elapsed, "ms/s");
        Record("boss", "bytes sent per game second", (Interlocked.Read(ref wire.Received) - sentBefore) / elapsed, "B/s");
        Record("boss", "aggro monsters", player.Area.Monsters.Values.Count(m => m.Aggro), "");
        Record("boss", "monsters still alive", player.Area.Monsters.Values.Count(m => !m.Dead && m.Life > 0), "");
        Record("boss", "boss phases completed", boss.LifePhases?.Completed ?? 0, "");
        Record("boss", "boss life percent", boss.MaxLife == 0 ? 0 : boss.Life * 100.0 / boss.MaxLife, "%");
        Record("boss", "boss aggro", boss.Aggro ? 1 : 0, "");
        Record("boss", "AI thinks per game second", (Game.SchedulerFor(player.Area).Planned - thinksBefore) / elapsed, "/s");
        Record("boss", "log lines per game second", (LogLines() - linesBefore) / elapsed, "/s");
        Record("boss", "area frames per game second", (player.Frames.Frame - framesBefore) / elapsed, "/s");
        if (budget.Length > 0)
        {
            Record("boss", "area frame step ms average", budget.Average(b => b.StepMs), "ms");
            Record("boss", "area frame step ms peak", budget.Max(b => b.StepMs), "ms");
            Record("boss", "area frame total ms average", budget.Average(b => b.TotalMs), "ms");
            Record("boss", "area frame total ms peak", budget.Max(b => b.TotalMs), "ms");
        }
        Record("boss", "host passes", hostPasses, "");
        Record("boss", "host skipped passes", host.Skipped - skippedBefore, "");
        Record("boss", "host pass ms average", hostTotal / Math.Max(1, hostPasses), "ms");
        Record("boss", "host pass ms peak", hostPeak, "ms");
        Record("boss", "executor started in window", execStartedInWindow, "");
        Record("boss", "executor completed in window", execCompletedInWindow, "");
        Record("boss", "executor cancelled in window", execCancelledInWindow, "");
        Record("boss", "executor rejected in window", execRejectedInWindow, "");
        Record("boss", "executor started", execStarted, "");
        Record("boss", "executor completed", execCompleted, "");
        Record("boss", "executor cancelled", execCancelled, "");
        Record("boss", "executor rejected", execRejected, "");
        Record("boss", "executor active", execActive, "");
        Record("boss", "executor invariant", execStarted == execCompleted + execCancelled + execActive ? 1 : 0, "");
        foreach (var (name, ms) in slowest.OrderByDescending(p => p.Value).Take(8))
            Record("boss slow", name, ms, "ms");

        player.Closed = true;
        await area;
    }

    // The busy instance paused (the Escape menu, Game.SetPaused) for 10 s and resumed: the area's frames a second before
    // and after. A frame driver that replays the paused time runs far more than 30 a second after the resume.
    // Righteous Fire turned on and off in the busy instance, a second apart, as a player toggles it: the longest wait for
    // a frame around each toggle (the first is the area's first use of the skill).
    public static async Task Righteous_fire_toggles()
    {
        var (wire, player, _) = await BusyInstance();
        using var __ = wire;
        // Level 90 for the gem's level requirement; god mode for its attributes and for life the crowd cannot take. A saved
        // character (Game_PERF_CHARACTER) keeps its level and gear, with its own Righteous Fire.
        player.God = true;
        if (Environment.GetEnvironmentVariable("Game_PERF_CHARACTER") is not { Length: > 0 })
        {
            player.Character.Experience = CharacterStats.ExperienceFor(90);
            WearRighteousFire(player);
        }
        var jitStart = System.Runtime.JitInfo.GetCompilationTime();
        long methodsStart = System.Runtime.JitInfo.GetCompiledMethodCount();
        var area = StartArea(player);
        await Task.Delay(TimeSpan.FromSeconds(4));
        Record("rf", "JIT time in the area's first 4 s", (System.Runtime.JitInfo.GetCompilationTime() - jitStart).TotalMilliseconds, "ms");
        Record("rf", "methods compiled in the area's first 4 s", System.Runtime.JitInfo.GetCompiledMethodCount() - methodsStart, "");
        await Task.Delay(TimeSpan.FromSeconds(1));
        var rf = Game.GemSkillEffects(player).First(g => g.Name.Contains("Righteous Fire"));
        double LongestGap(Func<Task> toggle)
        {
            double longest = 0, lastAt = 0;
            long last = player.Frames.Frame;
            var clock = Stopwatch.StartNew();
            // In the area's frame, as the player's message is handled.
            var running = player.Frames.Run(toggle);
            while (clock.Elapsed.TotalSeconds < 1)
            {
                Thread.Sleep(2);
                long frame = player.Frames.Frame;
                double at = clock.Elapsed.TotalMilliseconds;
                if (frame != last) { longest = Math.Max(longest, at - lastAt); (last, lastAt) = (frame, at); }
            }
            running.GetAwaiter().GetResult();
            return Math.Max(longest, clock.Elapsed.TotalMilliseconds - lastAt);
        }
        for (int i = 1; i <= 4; i++)
        {
            var jitBefore = System.Runtime.JitInfo.GetCompilationTime();
            long methodsBefore = System.Runtime.JitInfo.GetCompiledMethodCount();
            double activation = 0;
            Record("rf", $"longest frame gap, turned on ({i})", LongestGap(async () =>
            {
                long started = Stopwatch.GetTimestamp();
                await Game.UseInstantSkill(player, rf.Id, player.Id, player.Walk.Position(Game.AreaTime(player)));
                activation = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }), "ms");
            Record("rf", $"its activation call ({i})", activation, "ms");
            Record("rf", $"JIT time in that second ({i})", (System.Runtime.JitInfo.GetCompilationTime() - jitBefore).TotalMilliseconds, "ms");
            Record("rf", $"methods compiled in that second ({i})", System.Runtime.JitInfo.GetCompiledMethodCount() - methodsBefore, "");
            if (player.RighteousFire is null) throw new InvalidOperationException("Righteous Fire did not turn on");
            Record("rf", $"longest frame gap, turned off ({i})", LongestGap(() => Game.EndRighteousFire(player, "perf")), "ms");
        }
        // The cast alone, warm, many times: the use message's work in the area's frame (UseInstantSkill), each turned
        // on and off, a frame apart.
        var casts = new List<double>();
        for (int i = 0; i < 40; i++)
        {
            double took = 0;
            await player.Frames.Run(async () =>
            {
                long started = Stopwatch.GetTimestamp();
                await Game.UseInstantSkill(player, rf.Id, player.Id, player.Walk.Position(Game.AreaTime(player)));
                took = Stopwatch.GetElapsedTime(started).TotalMilliseconds * 1000;
            });
            await Task.Delay(Program.FrameMs * 2);
            await player.Frames.Run(() => Game.EndRighteousFire(player, "perf"));
            await Task.Delay(Program.FrameMs * 2);
            casts.Add(took);
        }
        casts.Sort();
        Record("rf", "cast, median of 40", casts[casts.Count / 2], "us");
        Record("rf", "cast, 90th percentile of 40", casts[casts.Count * 9 / 10], "us");
        Record("rf", "cast, best of 40", casts[0], "us");
        // Back to back in one frame (Game_PERF_CASTS, default 0): the cast's own work, for a profiler.
        if (int.TryParse(Environment.GetEnvironmentVariable("Game_PERF_CASTS"), out int loops) && loops > 0)
        {
            double total = 0;
            await player.Frames.Run(async () =>
            {
                for (int i = 0; i < loops; i++)
                {
                    long started = Stopwatch.GetTimestamp();
                    await Game.UseInstantSkill(player, rf.Id, player.Id, player.Walk.Position(Game.AreaTime(player)));
                    total += Stopwatch.GetElapsedTime(started).TotalMilliseconds * 1000;
                    await Game.EndRighteousFire(player, "perf");
                }
            });
            Record("rf", $"cast, mean of {loops} back to back", total / loops, "us");
        }
        player.Closed = true;
        await area;
    }

    // A robe with a level 1 Righteous Fire gem worn; the character does not meet the gem's requirements, so it is exempt,
    // as one of the modules the player's league lists (only those are asked).
    static void WearRighteousFire(Player player)
    {
        var items = Game.ItemsFor(player);
        var (gemType, variant) = items.FindGem("Righteous Fire") ?? throw new InvalidOperationException("no Righteous Fire gem");
        var created = ItemCatalog.Create(gemType) with { GemExperience = items.Gem(gemType)!.ExperienceFor(1), GemVariant = variant.Index };
        var inventories = Game.ItemsOf(player);
        uint robe = inventories.NewItemId();
        inventories.Put(PlayerInventories.BodyArmour, new InventoryItem(robe, 0, 0,
            ItemCatalog.Create(items.Find("Simple Robe")!) with { Sockets = [new ItemSocket(SocketColour.Red, created)] }));
        GameEvents.RequirementExemptions.Add(Program.ModulesFor(player).First(), c => ReferenceEquals(c, player) ? [robe] : []);
    }

    public static async Task Pause_and_resume()
    {
        var (wire, player, _) = await BusyInstance();
        using var __ = wire;
        // 10,000 more life: the crowd kills the character in about 15 s, and a death's frame is not the resume's.
        player.God = true;
        // A robe with a Righteous Fire gem worn (Game_PERF_RF=0: none). The skill itself is not turned on here.
        if (Environment.GetEnvironmentVariable("Game_PERF_RF") != "0") WearRighteousFire(player);
        var area = StartArea(player);
        await Task.Delay(TimeSpan.FromSeconds(5));
        long FramesIn(double seconds)
        {
            long from = player.Frames.Frame;
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            return player.Frames.Frame - from;
        }
        Record("pause", "frames in the second before", FramesIn(1), "");
        await Game.SetPaused(player, true);
        Record("pause", "frames in 10 s paused", FramesIn(10), "");
        await Game.SetPaused(player, false);
        // The longest wait for the next frame in the 3 s after the resume (the client sees nothing meanwhile).
        double longest = 0;
        var clock = Stopwatch.StartNew();
        long last = player.Frames.Frame;
        double lastAt = 0;
        while (clock.Elapsed.TotalSeconds < 3)
        {
            Thread.Sleep(2);
            long frame = player.Frames.Frame;
            double at = clock.Elapsed.TotalMilliseconds;
            if (frame != last) { longest = Math.Max(longest, at - lastAt); (last, lastAt) = (frame, at); }
        }
        longest = Math.Max(longest, clock.Elapsed.TotalMilliseconds - lastAt);
        Record("pause", "longest gap between frames after the resume", longest, "ms");
        Record("pause", "frames a second after the resume", FramesIn(1), "");
        player.Closed = true;
        await area;
    }

    // A lockstep client's requests under the real area-frame driver: (a) an idle player in an otherwise empty Coast and
    // (b) the many-skill, frequent-stat-change character of Many_skill_fight (gear, Smite/Unholy Trinity and a stat
    // source flipping every 37 frames) under the same requests. The injector sends real C2S lockstep packets on the
    // 33 ms frame grid at fixed, varied offsets across frame boundaries: 0x18e move and ground skill (Incinerate
    // channel), 0x192 held target/aim updates at the client's ~72 ms cadence, 0x195 releases, 0x18f object use
    // (interaction 0x0266 and a default attack on a far target), a queued Move (extra u8 3) while the attack swings,
    // and 0x1b ticks every 3 frames. Program.Outgoing fires from Written when a packet is recorded into the frame
    // buffer, before encryption and the socket write, so the latencies below are request read to record assembly
    // (server input wait, handler and frame-end work), excluding client transport and socket write completion.
    // Game_PERF_SECONDS (default 8) sets the frames per phase (rounded to 60-frame periods, ~1.98 s) and Game_PERF_WARMUP
    // (default 2) the quiet warm-up before requests; Game_PERF_LOCKSTEP_PROBE=1 prints the slowest area systems to stderr.
    // Counts follow the fixed 60-frame script, so a missing response is visible as a leftover request count. The active
    // window's clock, trace recording and frame denominator stop together at the last injected request; the post-active
    // sampling, probe stop and pending-response drain are timed from that boundary and reported as drain ms.
    public static async Task Lockstep_responsiveness()
    {
        _ = ConsoleLog.Value;
        HncSender.UseMaskForTests(new byte[64]);
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_SECONDS"), out var s) ? s : 8;
        double warmup = double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_WARMUP"), out var w) ? w : 2;
        int periods = Math.Max(1, (int)Math.Round(seconds * 1000 / Program.FrameMs / 60));
        int frames = periods * 60;
        foreach (bool fight in new[] { false, true })
        {
            using var phase = new LockstepPhase(fight ? "fight" : "idle", fight);
            await phase.Run(frames, warmup);
        }
    }

    // One pack per player, so both bursts start with no charges, ready triggers and a clean area.
    // Warm the kill and non-kill paths on throwaway players before recording the same frame script.
    public static async Task Killburst()
    {
        _ = ConsoleLog.Value;
        HncSender.UseMaskForTests(new byte[64]);
        if (!ConnectionPerformance.LagProbe) throw new InvalidOperationException("killburst needs Game_TRACE=lag");
        using var reservations = GameEvents.Kill.Add("Game", Game.ReservationKill);
        // DelveModule's non-mine branch in Standard. Presence alone used to force a full list on stat changes.
        using var delve = GameEvents.GrantedSkills.Add("Delve", _ => []);
        foreach (bool warm in new[] { true, false })
            foreach (bool kill in new[] { false, true })
                await KillburstPhase(kill, warm);
    }

    // PlayerSingleUseCooldowns has a network-order envelope and a little-endian Actor payload.
    static bool ObserveCooldowns(ReadOnlySpan<byte> packet, uint player, HashSet<ushort> children, ushort frozen, ushort bolt,
        HashSet<ushort> received)
    {
        if (packet.Length < 23 || BinaryPrimitives.ReadUInt32BigEndian(packet[2..]) != player
            || packet[14] != PlayerObject.ActorComponentIndex || packet[15] is not (0x40 or 0xc0)
            || packet[16] != 0 || packet[17] != 0 || packet[18] != 0) return false;
        bool boltSpent = false;
        int count = BinaryPrimitives.ReadInt32LittleEndian(packet[19..]);
        var entries = packet[23..];
        for (int i = 0; i < count; i++)
        {
            ushort skill = BinaryPrimitives.ReadUInt16LittleEndian(entries);
            int spent = BinaryPrimitives.ReadInt32LittleEndian(entries[2..]);
            if (skill == bolt && spent > 0) boltSpent = true;
            if (children.Contains(skill) && spent == 1 && BinaryPrimitives.ReadSingleLittleEndian(entries[6..]) > 0
                && BinaryPrimitives.ReadSingleLittleEndian(entries[10..]) > 0
                && (skill == frozen ? BinaryPrimitives.ReadSingleLittleEndian(entries[14..]) == 0
                    : BinaryPrimitives.ReadSingleLittleEndian(entries[14..]) > 0)
                && BinaryPrimitives.ReadUInt32LittleEndian(entries[18..]) == uint.MaxValue)
                received.Add(skill);
            entries = entries[(6 + 16 * spent)..];
        }
        return boltSpent;
    }

    sealed class BurstCounters(Player p)
    {
        public bool Measuring;
        public HashSet<SpawnedMonster>? Targets;
        public int Calls, Rebuilds, Full, Incremental, Hits, Herald, Shatters, Deaths, TotalHits;
        Game.StatSourcesResult? previous;

        // CharacterStatSources runs this hook once after EquipmentStatSources has checked its cache.
        public Dictionary<uint, int> Sources(Player player, Dictionary<uint, int> stats)
        {
            if (player != p) return stats;
            if (Measuring)
            {
                Calls++;
                if (!ReferenceEquals(previous, p.StatSourcesCache)) Rebuilds++;
                previous = p.StatSourcesCache;
            }
            if (p.AiEnabled)
            {
                stats[Stat.BaseCannotBeStunned] = 1;
                stats[Stat.ImmuneToFreeze] = 1;
            }
            stats[Stat.GlobalAlwaysHit] = 1;
            stats[Stat.BaseManaReservationEfficiencyPlusPct] = 200;
            stats[Stat.BaseMaximumMana] = 10000;
            return stats;
        }

        // Both build paths call FinalPlayerStatsFrom before replacing records. Observe the previous publication
        // here and the last one at window end. A full build swaps the container, an incremental one its contents.
        static readonly Func<Player, IReadOnlyList<GrantedSkill>?> CurrentSkills = typeof(Game)
            .GetMethod("CurrentPlayerSkills", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<Player, IReadOnlyList<GrantedSkill>?>>();
        IReadOnlyList<GrantedSkill>? container, records;
        public void ObserveSkills()
        {
            var next = CurrentSkills(p);
            if (next is null) return;
            if (Measuring && !ReferenceEquals(next, records))
            {
                if (ReferenceEquals(container, p.PlayerSkillsCache)) Incremental++;
                else Full++;
            }
            (container, records) = (p.PlayerSkillsCache, next);
        }

        public void Start()
        {
            previous = p.StatSourcesCache;
            ObserveSkills();
            Measuring = true;
        }

        public void Stop()
        {
            ObserveSkills();
            Measuring = false;
        }

        // Keep Lightning Bolt damaging but nonlethal. Only the pierced line and Herald can kill.
        public DamagePacket Damage(Player player, IReadOnlyDictionary<uint, int> stats, SpawnedMonster target, DamagePacket rolled)
        {
            if (player != p) return rolled;
            // A Delirium monster can arrive between consecutive Herald explosions. Keep the benchmark's
            // lethal damage override on the scripted pack, including when the server catches up after a stall.
            if (Targets is not null && !Targets.Contains(target)) return DamagePacket.Empty;
            TotalHits++;
            if (p.Reservations.Secondary) { Herald++; return DamagePacket.Of(DamageType.Cold, 50000, 50000); }
            if (rolled[DamageType.Physical].Min > 0) { Hits++; return rolled; }
            return DamagePacket.Of(DamageType.Lightning, 10, 10);
        }

        public void Kill(KillContext k)
        {
            if (k.Player != p) return;
            Deaths++;
            if (k.Monster.Ailments.Shattered) Shatters++;
        }

        public long Counter(string field) => (long)typeof(ConnectionPerformance)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(p.Connection.Performance)!;
    }

    static IDisposable EquipBurst(Player p)
    {
        var items = Game.ItemsOf(p);
        ItemSocket Socket(string name)
        {
            var gem = Program.Items.FindGem(name) ?? throw new InvalidOperationException("no gem " + name);
            return new(SocketColour.White, ItemCatalog.Create(gem.Type, random: new Random(478)) with
                { GemVariant = gem.Variant.Index, GemExperience = Program.Items.Gem(gem.Type)!.ExperienceFor(19) });
        }
        void Wear(byte slot, string name, bool linked, params string[] gems) =>
            items.Add(slot, 0, 0, ItemCatalog.Create(Program.Items.Find(name) ?? throw new InvalidOperationException("no " + name),
                random: new Random(340 + slot)) with
            {
                Sockets = [.. gems.Select(Socket)],
                Links = linked ? [(byte)gems.Length] : [.. Enumerable.Repeat((byte)1, gems.Length)],
            });
        Wear(PlayerInventories.Weapon1, "Rusted Sword", true, "Automation", "Withering Step", "Phase Run");
        Wear(PlayerInventories.BodyArmour, "Plate Vest", true, "Lightning Strike", "Power Charge On Critical Support",
            "Multistrike Support", "Elemental Damage with Attacks Support", "Added Lightning Damage Support", "Pierce Support");
        Wear(PlayerInventories.Helmet, "Iron Hat", false, "Herald of Ice", "Clarity", "Precision", "Haste");
        Wear(PlayerInventories.Boots, "Iron Greaves", false, "Wrath", "Flame Dash", "Frostblink", "Dash");
        Wear(PlayerInventories.Gloves, "Iron Gauntlets", false, "Vaal Grace", "Vaal Arc", "Vaal Molten Shell", "Vaal Haste");
        items.Add(PlayerInventories.Amulet, 0, 0, Game.UniquesFor(p).Create("Choir of the Storm", new Random(49))
            ?? throw new InvalidOperationException("no Choir of the Storm"));
        var exempt = items.EquipmentSnapshot().Select(e => e.Item.Id).ToHashSet();
        return GameEvents.RequirementExemptions.Add("Game", player => player == p ? exempt : []);
    }

    static async Task ActivateBurst(Player p, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] effects, ushort automation)
    {
        foreach (string name in new[] { "Herald of Ice", "Clarity", "Precision", "Haste", "Wrath" })
        {
            var g = effects.Single(g => g.Name == name);
            if (Game.SupportedReservationCost(p, g.Id) is not { } cost
                || !await Game.ToggleAura(p, g.Id, g.Effect, g.Name, cost, g.Level, g.Quality))
                throw new InvalidOperationException("could not activate " + name);
        }
        // Use the same controller toggle as the cast pipeline, without admitting an action or paying a cooldown.
        var toggle = typeof(Game).GetMethod("ToggleCooldownTrigger", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<Player, ushort, Func<bool>, Task<(bool Accepted, bool Activated)>>>();
        if (!(await toggle(p, automation, () => true)).Activated)
            throw new InvalidOperationException("could not activate Automation");
    }

    static ProjectileUse BurstShot(Player p, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) attack, int direct, int x, int y)
    {
        var supported = Game.SupportedSkill(p, attack.Id);
        if (!supported.RequirementsMet || supported.Stats.GetValueOrDefault(Stat.AddPowerChargeOnCriticalStrikePct) <= 0)
            throw new InvalidOperationException("Lightning Strike missing Power Charge On Critical");
        var shot = new ProjectileOffense(DamagePacket.Of(DamageType.Physical, 50000, 50000), false, 10000, 10000, 150, attack.Name)
        {
            WeaponAttack = true, OwnerAttackProjectile = true, DirectAttackContact = true, AlwaysHits = true,
            SourceSkill = attack.Id, Effect = attack.Effect, Level = attack.Level, Gem = attack.Gem,
            SkillStats = supported.Stats, CriticalRoll = new SkillCriticalRoll(0),
        };
        return new ProjectileUse(new("LightningStrike") { Speed = 600, Pierce = direct, Range = 20 },
            new(p.Id), new(p.Id), 1, new(x, y), new(x + 20, y)) { Payload = shot };
    }

    // A full area needs Standard's content callbacks as well as Game. Use the assemblies from the solution build
    // in PerfBench's load context so that the scenario and every module share the same Game types and hooks.
    static LeagueRuntime LoadStandard(Stack<ModuleLifetime> lifetimes)
    {
        var league = GameServer.Core.Accounts.LeagueCatalog.FromFolder("Leagues").Find("Standard")
            ?? throw new InvalidOperationException("missing Standard league");
        var pending = league.Modules.Select(path =>
        {
            string folder = Path.Combine("Modules", path);
            return (folder, manifest: ModHost.ReadManifest(Path.GetFileName(path),
                File.ReadAllText(Path.Combine(folder, ModHost.ModuleManifestFile))));
        }).ToList();
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            int index = pending.FindIndex(m => m.manifest.Depends.All(loaded.Contains));
            if (index < 0) throw new InvalidOperationException("unresolved Standard module dependencies");
            var (folder, manifest) = pending[index];
            pending.RemoveAt(index);
            string path = Path.Combine(folder, manifest.Assembly);
            if (!File.Exists(path)) throw new FileNotFoundException("Build GameServer.slnx -c Release before juiced", path);
            var entry = Assembly.LoadFrom(path).GetExportedTypes().Single(t => !t.IsAbstract && typeof(IModule).IsAssignableFrom(t));
            var module = (IModule)Activator.CreateInstance(entry)!;
            var lifetime = new ModuleLifetime(manifest.Id);
            lifetimes.Push(lifetime);
            if (module is IDisposable disposable) lifetime.Own(disposable);
            module.Load(new PerfModuleContext(lifetime, manifest, folder));
            loaded.Add(manifest.Id);
        }
        return new(league, loaded);
    }

    public static async Task Juiced()
    {
        const string owner = "PerfJuiced", id = "MapWorldsDunes";
        const uint seed = 4981;
        HncSender.UseMaskForTests(new byte[64]);
        _ = ConsoleLog.Value;
        var lifetimes = new Stack<ModuleLifetime>();
        try
        {
            LoadWorld(loadGame: false);
            EnsureSaves();
            var league = LoadStandard(lifetimes);
            var stats = new Dictionary<uint, int>
            {
                [Stat.MapPackSizePlusPct] = 45, [Stat.MapItemDropQuantityPlusPct] = 110, [Stat.MapItemDropRarityPlusPct] = 60,
                [Stat.MapEndgameFogDepth] = 60, [Stat.MapContainsAdditionalUnstableBreaches] = 1, [Stat.MapSpawnAbysses] = 1,
                [Stat.MapAreaContainsRituals] = 1, [Stat.MapLegionLeague] = 1, [Stat.MapLegionLeagueExtraSpawns] = 1,
                // Guarantee a portal per kill and keep the boss from interrupting either reaction chain.
                [Stat.MapBeyondRules] = 1, [Stat.MapBeyondPortalChancePlusPct] = 600, [Stat.MapBeyondBossesCannotSpawn] = 1,
                [Stat.MapHarbingerSummonedMinionCountPlusPct] = 100, [Stat.MapSpawnHarbingers] = 1,
                [Stat.MapNumExtraHarbingers] = 2, [Stat.MapSpawnTormentedSpirits] = 1,
                [Stat.MapBlightLeague] = 1, [Stat.MapExpeditionLeague] = 1, [Stat.MapUltimatumLeague] = 1, [Stat.MapHarvestLeague] = 1,
                [Stat.MapHasMonoliths] = 1, [Stat.MapExtraMonoliths] = 2, [Stat.MapAllowShrines] = 1, [Stat.MapNumExtraShrines] = 2,
                [Stat.MapNumExtraStrongboxes] = 2, [Stat.MapGroundEffectPatchesPer100Tiles] = 15,
                [Stat.MapGroundEffectRadius] = 10, [Stat.MapGroundIce] = 1,
            };
            var hash = AreaTransitionCatalog.HashOf(id)!.Value;
            var mods = new MapMods(stats, 20) { MapRarity = ItemRarity.Rare };
            var map = MapDevice.Activate(owner, new(hash, id, "Dunes", 16) { Level = 83 }, mods);
            var request = new AreaStatsRequest(owner, league.Name, hash, MapDevice.Run.Of(owner, map)) { Seed = seed, AreaStats = stats };
            var plugins = InstanceEvents.ComposeTerrainPluginStates(league, request);
            int category = InstanceEvents.ComposeLeagueCategory(league, request);
            if (AreaLayouts.PlayableSeed(hash, seed, 83, stats, category, plugins) != seed)
                throw new InvalidOperationException("Dunes seed unavailable");
            var layout = AreaLayouts.For(hash, seed);
            if (layout.Walkable is null) throw new InvalidOperationException("missing Dunes terrain");
            using var wire = new Wire();
            var p = new Player(layout, 1, seed)
            {
                Character = { Name = owner, League = league.Name, ClassRow = 1, Experience = CharacterStats.ExperienceFor(94) },
                Connection = { PlayerSent = true, LockstepClient = true, Session = new("perf", wire.Stream, wire.Ciphers) { Hnc = new HncSender(new byte[64]) } },
                Instance = new(), InstanceNumber = 1, LeagueModule = league, Immune = true, AiEnabled = true,
                Pools = new(94, 10000, 10000, 2, 0, Strength: 1000, Intelligence: 1000, Dexterity: 1000),
                PlayerLife = 10000, PlayerMana = 10000, CriticalRandom = new(42), IncomingHitRandom = new(43),
                IgniteRandom = new(44), AttackAccuracyRandom = new(45),
            };
            Program.ConnectionMetrics.Add(wire.Ciphers, p.Connection.Performance);
            MapDevice.Entered(map, p.InstanceNumber);
            MapDevice.Admit(p.Instance, 1, hash, p.InstanceNumber);
            p.Instance.AreaStats(() => stats);
            p.Instance.TerrainPluginStates(() => plugins);
            p.Walk.Teleport(layout.SpawnX, layout.SpawnY, 0);
            Program.InGame[p] = 0;
            try { await JuicedFrames(p, mods); }
            finally { Program.InGame.TryRemove(p, out _); }
        }
        finally
        {
            MapDevice.Close(owner);
            foreach (var lifetime in lifetimes) lifetime.Stop(ex => Console.Error.WriteLine(ex));
            DeleteSaves();
        }
    }

    static async Task<SpawnedMonster[]> PopulateJuiced(Player p)
    {
        foreach (var before in GameEvents.BeforeEnterMessages.For(p)) _ = before(p).ToArray();
        var skeleton = Game.Monsters.Find("Metadata/Monsters/Skeletons/SkeletonMelee")!;
        var spitter = Game.Monsters.Find("Metadata/Monsters/SandSpitters/SandSpitterUntainted")!;
        var buried = Game.Monsters.All.First(v => v.Supported && Game.Emerges.Kind(v) == EmergeKind.Buried);
        var random = new Random(791);
        var layout = p.Layout;
        (int X, int Y) Spot(bool near)
        {
            int spread = near ? 45 : 360;
            for (int i = 0; i < 3000; i++)
            {
                int dx = random.Next(-spread, spread + 1), dy = random.Next(-spread, spread + 1);
                if (!near && Math.Max(Math.Abs(dx), Math.Abs(dy)) < 125) continue;
                int x = layout.SpawnX + dx, y = layout.SpawnY + dy;
                if (layout.WalkableFor(x, y, 2)) return (x, y);
            }
            throw new InvalidOperationException("no walkable spawn");
        }
        var victims = new List<SpawnedMonster>();
        for (int i = 0; i < 1000; i++)
        {
            var (x, y) = Spot(i < 65);
            var rarity = i % 25 == 1 ? MonsterRarity.Rare : i % 10 < 3 ? MonsterRarity.Magic : MonsterRarity.Normal;
            var kind = i % 6 == 4 ? spitter : skeleton;
            uint id = await Game.SpawnMonster(p, kind, 83, rarity, x, y, log: false, unrisen: false, alone: false);
            if (i >= 65 && kind == skeleton && rarity == MonsterRarity.Normal && victims.Count < 96)
                victims.Add(p.Area.Monsters[id]);
        }
        for (int i = 0; i < 64; i++)
        {
            var (x, y) = Spot(false);
            await Game.SpawnMonster(p, buried, 83, MonsterRarity.Normal, x, y, log: false, unrisen: true, alone: false);
        }
        var boss = Game.Monsters.Find(Game.CompletionBosses(layout.Id).First().ToString())!;
        var at = Spot(false);
        await Game.SpawnMonster(p, boss, 83, MonsterRarity.Unique, at.X, at.Y, log: false, unrisen: false);
        if (MapDevice.ForInstance(p) is null || Game.CurrentMapBossesKilled(p, true) || p.Area.DormantMonsters.Count == 0
            || victims.Count != 96 || victims.Any(Game.MonsterGivesNoItems))
            throw new InvalidOperationException($"invalid Dunes roster: {victims.Count} victims, {p.Area.DormantMonsters.Count} dormant");
        await GameEvents.RunAreaPopulated(new AreaPopulated(p, 83, (int)p.Seed, []));
        await GameEvents.RunAreaGenerated(p);
        await GameEvents.RunPlayerEntered(p);
        return [.. victims];
    }

    static async Task JuicedFrames(Player p, MapMods mods)
    {
        const int frames = 240, first = 50, repeat = 130, legion = 176, timeoutSeconds = 180;
        using var reading = new CancellationTokenSource();
        var inbox = p.Connection.Inbox = new ClientInbox(p.Connection.Performance);
        using var exemptions = EquipBurst(p);
        var counters = new BurstCounters(p);
        using var sources = GameEvents.PlayerStatSources.Add("Game", counters.Sources);
        using var skills = GameEvents.FinalStatsBuilding.Add("Game", (player, _) => { if (player == p) counters.ObserveSkills(); });
        using var damage = GameEvents.OutgoingDamage.Add("Game", counters.Damage);
        using var kills = GameEvents.Kill.Add("Game", counters.Kill);
        var effects = Game.GemSkillEffects(p).ToArray();
        var attack = effects.Single(g => g.Name == "Lightning Strike");
        var automation = effects.Single(g => g.Name == "Automation");
        var initial = Game.PlayerSkills(p);
        Game.RecordPlayerSkills(p, initial);
        p.ClientSkillIds = [.. initial.Select(s => s.Id)];
        var victims = await PopulateJuiced(p);
        counters.Targets = [.. victims];
        // Read the encounter snapshots once outside the sample. The content assemblies aren't project references.
        JsonElement State(string key) => JsonSerializer.Deserialize<JsonElement>(p.Instance.ContentState[key]);
        var breach = State("Breach.Encounter").GetProperty("Breaches")[0];
        var monolith = State("Legion")[0];
        var harbinger = State("Harbinger/encounters")[0];
        var abyss = State("Abyss.Pits")[0].GetProperty("Plan").GetProperty("Arms")[0].GetProperty("Cells").EnumerateArray().Last();
        var layout = p.Layout;
        int px = layout.SpawnX, py = layout.SpawnY;
        void Go(int x, int y)
        {
            (px, py) = (x, y);
            p.Walk.Teleport(x, y, Game.AreaTime(p));
        }
        void Visit(JsonElement site) => Go(site.GetProperty("X").GetInt32(), site.GetProperty("Y").GetInt32());

        // Keep unrelated AI out of the two projectile paths. Each volley gets a fresh pack of actual map
        // monsters, 36 in the pierced line and 12 just off it for Herald. Set up before releasing the shot.
        (int X, int Y) Lane(int start)
        {
            for (int y = layout.SpawnY; y < layout.GridH; y++)
                for (int x = start; x < start + 100; x++)
                    if (layout.WalkableFor(x + 10, y + 8, 3) && Enumerable.Range(x, 21).All(c => layout.WalkableFor(c, y, 3)))
                        return (x, y);
            throw new InvalidOperationException("no open projectile path");
        }
        var lane1 = Lane(900);
        var lane2 = Lane(1200);
        // Keep the guards' placement search clear of the moving pack at the entrance.
        var box = layout.Near((830, 675));
        await MapStrongboxes.SpawnAt(p, [new(box.X, box.Y, null, 83, mods)], new Random(791));
        uint initiator = breach.GetProperty("Initiator").GetUInt32();
        int breachSpawns = 0;
        // A wave can consume a variable number of area rolls. Start each measured action on its own stream.
        var setRandom = typeof(AreaFrames).GetProperty(nameof(AreaFrames.Rng))!.SetMethod!.CreateDelegate<Action<AreaFrames, Random>>();
        void ResetRolls(int frame) => setRandom(p.Frames, new AreaSeededRandom(p.Seed + (uint)frame));
        void Shoot((int X, int Y) lane, int offset)
        {
            Go(lane.X, lane.Y);
            double now = Game.AreaTime(p);
            for (int i = 0; i < 48; i++)
            {
                var m = victims[offset + i];
                m.Life = 250;
                m.Asleep = false;
                var at = (X: px + 9 + i % 4, Y: i < 36 ? py : py + 8);
                m.Walk.Teleport(at.X, at.Y, now);
                // Herald queries the spatial grid before the next movement pass.
                p.Area.Grid.Set(new(m.ObjectId), at, m.StopRange);
                m.Ailments.Freeze(5, now, _ => 0, _ => 0);
            }
            var use = BurstShot(p, attack, 50, px, py);
            using (Game.ProjectileMutation(p)) Game.ProjectilesFor(p).Release(use);
        }

        var world = p.Area;
        long timerStart = 0;
        double[] timers = new double[frames], stats = new double[frames], ai = new double[frames], steps = new double[frames];
        Task? area = null;
        try
        {
            p.Frames.Attach(p, inbox, reading);
            area = StartArea(p);
            await p.Frames.Run(async () =>
            {
                Task WaitFrame() => p.Frames.Wait(p, PlayerUpdateRole.Tour, Program.FrameMs, reading.Token);
                while (p.Frames.WaitingFirstFrame(p) || p.Frames.Frame < 3) await WaitFrame();
                await ActivateBurst(p, effects, automation.Id);
                for (int i = 0; i < 46; i++) await WaitFrame();
                if (p.Auras.Count != 5 || Game.ElusiveOf(p).Effect(Game.AreaTime(p)) <= 0)
                    throw new InvalidOperationException("missing reservations or Elusive");
                long startFrame = p.Frames.Frame + 1;
                world.Systems.Add("bench before timers", AreaPhase.Input, _ => timerStart = Stopwatch.GetTimestamp(), int.MaxValue);
                world.Systems.Add("bench after timers", AreaPhase.Timers, _ =>
                {
                    if (counters.Measuring) timers[p.Frames.Frame - startFrame] = Stopwatch.GetElapsedTime(timerStart).TotalMilliseconds;
                }, int.MinValue);
                var systems = world.Systems.All.Where(s => s.Phase is AreaPhase.Ai or AreaPhase.Stats).ToArray();
                // MaybeLog resets the lag counters every ten seconds, including during a slow 240-frame run.
                typeof(ConnectionPerformance).GetField("reportedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(p.Connection.Performance, Stopwatch.GetTimestamp() + timeoutSeconds * Stopwatch.Frequency);
                int firstKills = 0, firstDrops = 0, repeatKills = 0, repeatDrops = 0;
                bool activated = false;
                long builds = counters.Counter("statBuilds"), ticks = counters.Counter("statBuildTicks");
                int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
                var pauses = GC.GetTotalPauseDuration();
                long bytes = GC.GetTotalAllocatedBytes(true), start = Stopwatch.GetTimestamp();
                counters.Start();
                for (int i = 0; i < frames; i++)
                {
                    await WaitFrame();
                    steps[i] = world.LastStepMs;
                    foreach (var system in systems)
                    {
                        if (world.Frame % system.Every != 0) continue;
                        if (system.Phase == AreaPhase.Ai) ai[i] += system.LastMs;
                        else stats[i] += system.LastMs;
                    }
                    if (i % 14 == 0)
                    {
                        var dest = layout.Near((px + (i % 28 == 0 ? 16 : -16), py + (i % 42 == 0 ? 10 : -10)));
                        p.Walk.Order(dest.X, dest.Y, Game.AreaTime(p));
                    }
                    switch (i)
                    {
                        case first: ResetRolls(first); Shoot(lane1, 0); break;
                        case first + 3:
                            firstKills = counters.Deaths;
                            firstDrops = p.Instance.Ground.All().Count;
                            break;
                        case 81:
                            Go(box.X, box.Y);
                            await MapStrongboxes.OpenNear(p, (px, py), 30);
                            break;
                        case 94: Visit(harbinger); break;
                        case 103: Visit(breach); break;
                        case repeat:
                            // Breach saves on state changes. The initial wave is live long before the next save.
                            breachSpawns = world.Monsters.Values.Count(m => m.SummonerId == initiator);
                            ResetRolls(repeat);
                            Shoot(lane2, 48);
                            break;
                        case repeat + 3:
                            repeatKills = counters.Deaths - firstKills;
                            repeatDrops = p.Instance.Ground.All().Count - firstDrops;
                            break;
                        case 146: Go(abyss.GetProperty("Item1").GetInt32(), abyss.GetProperty("Item2").GetInt32()); break;
                        case legion - 1: Visit(monolith); break;
                        case legion:
                            ResetRolls(legion);
                            var use = new InstanceTransfer.UseSkillOnObject(monolith.GetProperty("Id").GetUInt32(), 0, 1, 0);
                            foreach (var (owner, work) in GameEvents.ObjectUse.Subscribers(p))
                                if (owner == "Legion" && await work(p, use, Game.AreaTime(p))) { activated = true; break; }
                            break;
                    }
                }
                counters.Stop();
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes = GC.GetTotalAllocatedBytes(true) - bytes;
                pauses = GC.GetTotalPauseDuration() - pauses;
                gen0 = GC.CollectionCount(0) - gen0;
                gen1 = GC.CollectionCount(1) - gen1;
                gen2 = GC.CollectionCount(2) - gen2;
                builds = counters.Counter("statBuilds") - builds;
                ticks = counters.Counter("statBuildTicks") - ticks;
                int drops = p.Instance.Ground.All().Count;
                await WaitFrame();
                var budgets = p.Frames.Budget().Where(b => b.Frame >= startFrame && b.Frame < startFrame + frames).ToArray();
                var encounters = new Dictionary<string, int>
                {
                    ["Legion army"] = State("Legion")[0].GetProperty("Army") is { ValueKind: JsonValueKind.Array } army ? army.GetArrayLength() : 0,
                    ["Breach first wave"] = breachSpawns,
                    ["Abyss spawns"] = State("Abyss.Pits")[0].GetProperty("ArmMonsters").GetArrayLength(),
                    ["Harbinger minions"] = State("Harbinger/encounters")[0].GetProperty("Minions").GetArrayLength(),
                    ["Strongbox guards"] = State("Ambush/boxes").EnumerateArray().Sum(b => b.GetProperty("Guards").GetArrayLength()),
                    ["Beyond packs"] = State("Beyond/state").GetProperty("PacksSpawned").GetInt32(),
                    ["Delirium kills"] = State("Delirium.Mirror").GetProperty("Kills").GetInt32(),
                };
                if (budgets.Length != frames || timers.Any(ms => ms <= 0) || !activated || Game.CurrentMapBossesKilled(p)
                    || firstKills != 48 || repeatKills != 48 || counters.Hits != 72 || counters.Herald != 24
                    || counters.Shatters != 96 || firstDrops <= 0 || repeatDrops <= 0 || encounters.Values.Any(n => n <= 0))
                    throw new InvalidOperationException($"juiced: {budgets.Length} frames, {firstKills}/{repeatKills} kills, " +
                        $"{counters.Hits} contacts, {counters.Herald} Herald hits, {counters.Shatters} shatters, " +
                        $"{firstDrops}/{repeatDrops} drops, {string.Join(", ", encounters)}");
                void Report(string name, double value, string unit = "") => Record("juiced", name, value, unit);
                void Series(string name, double[] values, bool median = false)
                {
                    var sorted = values.Order().ToArray();
                    if (median) Report(name + " p50", LockstepTrace.Percentile(sorted, .50), "ms");
                    Report(name + " p95", LockstepTrace.Percentile(sorted, .95), "ms");
                    if (name == "frame") Report(name + " p99", LockstepTrace.Percentile(sorted, .99), "ms");
                    Report(name + " max", sorted[^1], "ms");
                }
                var total = budgets.Select(b => b.TotalMs).ToArray();
                Report("modules", Program.ModulesFor(p).Count);
                Report("frames", frames);
                Series("frame", total, true);
                Report("frames > 33 ms", total.Count(ms => ms > 33));
                Report("allocated", bytes / 1e6, "MB");
                Report("GC Gen0", gen0);
                Report("GC Gen1", gen1);
                Report("GC Gen2", gen2);
                Report("GC pause", pauses.TotalMilliseconds, "ms");
                Series("timers", timers);
                Series("stats", stats);
                Series("AI", ai);
                // Step includes GameArea.Step and the driver continuations. WriteMs is the budget's world output.
                Report("continuations max", budgets.Select((b, i) => b.StepMs - steps[i]).Max(), "ms");
                Report("world max", budgets.Max(b => b.WriteMs), "ms");
                Series("walking", total[..first], true);
                Report("first kill burst max", total[first..(first + 3)].Max(), "ms");
                Report("repeat kill burst max", total[repeat..(repeat + 3)].Max(), "ms");
                Report("Legion activation max", total[legion], "ms");
                Report("total hits", counters.TotalHits);
                Report("projectile hits", counters.Hits);
                Report("kills", counters.Deaths);
                Report("first kills", firstKills);
                Report("repeat kills", repeatKills);
                Report("shatters", counters.Shatters);
                Report("Herald hits", counters.Herald);
                Report("ground drops", drops);
                Report("first drops", firstDrops);
                Report("repeat drops", repeatDrops);
                Report("PlayerSkills full", counters.Full);
                Report("PlayerSkills incremental", counters.Incremental);
                Report("stat-builds", builds);
                double buildMs = ticks * 1000d / Stopwatch.Frequency;
                Report("stat-builds time", buildMs, "ms");
                Report("stat-builds CPU", 100 * buildMs / elapsed, "%");
                Report("CharacterStatSources calls", counters.Calls);
                foreach (var (name, count) in encounters) Report(name, count);
            }).WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        }
        finally
        {
            reading.Cancel();
            p.Closed = true;
            inbox.Complete();
            inbox.DiscardPending();
            p.Frames.Detach(p);
            if (area is not null) await area;
        }
    }

    static async Task KillburstPhase(bool kill, bool warm)
    {
        const int Frames = 24;
        string phase = kill ? "shatter" : "survive";
        using var wire = new Wire();
        using var reading = new CancellationTokenSource();
        var p = Player(new(1, "PerfBurst", 1000, 1000, 100, 100, null, []), 4981, wire);
        p.LeagueModule = new(new League("perfburst", "Standard", false, false), new HashSet<string>(["Game", "Delve"]));
        p.Connection.LockstepClient = true;
        p.Connection.Session.Hnc = new HncSender(new byte[64]);
        var inbox = p.Connection.Inbox = new ClientInbox(p.Connection.Performance);
        p.Immune = true;
        p.AiEnabled = false;
        p.Character.Experience = CharacterStats.ExperienceFor(94);
        p.Pools = new(94, 10000, 10000, 2, 0, Strength: 1000, Intelligence: 1000, Dexterity: 1000);
        p.PlayerLife = p.PlayerMana = 10000;
        p.Walk.Teleport(100, 100, 0);
        using var exemptions = EquipBurst(p);
        var items = Game.ItemsOf(p);

        var counters = new BurstCounters(p);
        using var sources = GameEvents.PlayerStatSources.Add("Game", counters.Sources);
        using var skills = GameEvents.FinalStatsBuilding.Add("Game", (player, _) => { if (player == p) counters.ObserveSkills(); });
        using var damage = GameEvents.OutgoingDamage.Add("Game", counters.Damage);
        using var kills = GameEvents.Kill.Add("Game", counters.Kill);
        var effects = Game.GemSkillEffects(p).ToArray();
        var attack = effects.Single(g => g.Name == "Lightning Strike");
        var bolt = effects.Single(g => Program.Skills.EffectId(g.Effect) == Game.LightningBoltEffect);
        var automation = effects.Single(g => g.Name == "Automation");
        var children = effects.Where(g => g.Name is "Withering Step" or "Phase Run").Select(g => g.Id).ToHashSet();
        var first = Game.PlayerSkills(p);
        Game.RecordPlayerSkills(p, first);
        p.ClientSkillIds = [.. first.Select(s => s.Id)];
        // Withering Step holds recovery at zero until the buff ends. Phase Run starts recovering immediately.
        ushort frozen = effects.Single(g => g.Name == "Withering Step").Id;
        var cooldowns = new HashSet<ushort>();
        bool strict = Environment.GetEnvironmentVariable("Game_PERF_STRICT") == "1";
        int delimiter = 0, lastBolt = -1, boltCooldowns = 0;
        bool preSpent = false;
        int bolts = 0, automationActions = 0;
        var kind = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite") ?? throw new InvalidOperationException("no ZombieBite");
        int direct = kill ? 40 : 120;
        int count = kill ? 56 : direct;
        var monsters = new List<SpawnedMonster>(count);
        for (int i = 0; i < count; i++)
        {
            uint id = 0x8000100u + (uint)i;
            var m = new SpawnedMonster("burst" + i, new(111 + i % 4, i < direct ? 100 : 112, 0), 0, 0,
                kill ? 10000u : 1_000_000_000u) { ObjectId = id, Variety = kind, Level = 83 };
            p.Area.Monsters.Add(id, m);
            monsters.Add(m);
        }
        long GemXp() => items.EquipmentSnapshot().Sum(e => e.Item.Item.Sockets.Sum(s => (long)(s.Gem?.GemExperience ?? 0)));
        long xp = GemXp();
        Task? area = null;
        try
        {
            Program.Outgoing = (player, packet) =>
            {
                if (player != p || packet.Length < 2) return;
                ushort message = BinaryPrimitives.ReadUInt16BigEndian(packet);
                if (message == InstanceProtocol.FrameEndId) delimiter++;
                if (message == InstanceEntities.ComponentUpdateId
                    && ObserveCooldowns(packet, p.Id, children, frozen, bolt.Id, cooldowns))
                {
                    preSpent |= lastBolt < 0 || delimiter <= lastBolt;
                    boltCooldowns = bolts;
                }
                if (message != InstanceProtocol.InstantActionId || packet.Length < 14) return;
                ushort id = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(12));
                if (id == bolt.Id) { bolts++; lastBolt = delimiter; }
                if (children.Contains(id)) automationActions++;
            };
            p.Frames.Attach(p, inbox, reading);
            area = StartArea(p);
            await p.Frames.Run(async () =>
            {
                Task WaitFrame() => p.Frames.Wait(p, PlayerUpdateRole.Tour, Program.FrameMs, reading.Token);
                while (p.Frames.WaitingFirstFrame(p) || p.Frames.Frame < 3) await WaitFrame();
                await ActivateBurst(p, effects, automation.Id);
                for (int i = 0; i < 12; i++) await WaitFrame();
                // Both self-buffs commit a native cooldown. Lockstep publishes their progress without a 0x1ce.
                int automated = effects.Count(g => children.Contains(g.Id)
                    && Game.SingleUseState(p, g.Effect, g.Id) is { UseVersion: 1 } state && state.NativeSkillId == g.Id);
                var use = BurstShot(p, attack, direct, 100, 100);
                if (kill)
                    foreach (var monster in monsters)
                        monster.Ailments.Freeze(5, Game.AreaTime(p), _ => 0, _ => 0);

                var world = p.Area;
                var stats = world.Systems.All.Single(s => s.Name == "stats");
                // Read the graph once, outside the sample. Check the marks before Stats can consume them.
                object frames = typeof(Game).GetField("FrameStatsOf", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                object?[] found = [p, null];
                if (!(bool)frames.GetType().GetMethod("TryGetValue")!.Invoke(frames, found)!)
                    throw new InvalidOperationException("no frame stats");
                var graph = (StatGraph)found[1]!.GetType().GetField("Graph")!.GetValue(found[1])!;
                int burstCalls = 0, burstHits = 0;
                bool pending = false;
                long timerStart = 0, systemStart = 0, burstMarks = 0;
                double[] timers = new double[Frames], systems = new double[Frames], statMs = new double[Frames];
                long firstFrame = p.Frames.Frame + 1;
                // Bracket GameArea.Step's timer and system passes without parsing its rounded slow-frame log.
                world.Systems.Add("bench before timers", AreaPhase.Input, _ =>
                {
                    if (p.Frames.Frame == firstFrame)
                    {
                        burstMarks = p.SkillDynamicRevision;
                        burstCalls = counters.Calls;
                    }
                    timerStart = Stopwatch.GetTimestamp();
                }, int.MaxValue);
                world.Systems.Add("bench after timers", AreaPhase.Timers, _ =>
                {
                    systemStart = Stopwatch.GetTimestamp();
                    if (!counters.Measuring) return;
                    timers[p.Frames.Frame - firstFrame] = Stopwatch.GetElapsedTime(timerStart, systemStart).TotalMilliseconds;
                    if (p.Frames.Frame == firstFrame)
                    {
                        burstMarks = p.SkillDynamicRevision - burstMarks;
                        burstCalls = counters.Calls - burstCalls;
                        burstHits = counters.Hits;
                        pending = graph.RulePending((int)PlayerStatStep.Sources);
                    }
                }, int.MinValue);
                world.Systems.Add("bench after systems", AreaPhase.Bookkeeping, _ =>
                {
                    if (!counters.Measuring) return;
                    int index = (int)(p.Frames.Frame - firstFrame);
                    systems[index] = Stopwatch.GetElapsedTime(systemStart).TotalMilliseconds;
                    statMs[index] = stats.LastMs;
                }, int.MaxValue);

                // The next frame's timer pass advances this flight through the whole line before Stats runs.
                using (Game.ProjectileMutation(p)) Game.ProjectilesFor(p).Release(use);
                long builds = counters.Counter("statBuilds"), ticks = counters.Counter("statBuildTicks");
                int sourceSteps = Game.PlayerStatStepRuns(p, PlayerStatStep.Sources);
                long revision = p.SkillDynamicRevision;
                long bytes = GC.GetTotalAllocatedBytes(true), start = Stopwatch.GetTimestamp();
                counters.Start();
                for (int i = 0; i < Frames; i++) await WaitFrame();
                counters.Stop();
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes = GC.GetTotalAllocatedBytes(true) - bytes;
                builds = counters.Counter("statBuilds") - builds;
                ticks = counters.Counter("statBuildTicks") - ticks;
                sourceSteps = Game.PlayerStatStepRuns(p, PlayerStatStep.Sources) - sourceSteps;
                long dynamicChanges = p.SkillDynamicRevision - revision;
                long gemGain = GemXp() - xp;
                int deaths = monsters.Count(m => m.Dead || m.Life == 0);
                int power = Game.StandardChargeCount(p, ChargeType.Power);
                await WaitFrame(); // BeginBudget has now closed the final measured frame.
                var budgets = p.Frames.Budget().Where(b => b.Frame >= firstFrame && b.Frame < firstFrame + Frames).ToArray();
                if (budgets.Length != Frames || timers.Any(ms => ms <= 0) || systems.Any(ms => ms <= 0)
                    || burstHits != direct || counters.Hits != direct || deaths != (kill ? count : 0) || bolts != 1
                    || automated != 2 || (automationActions == 0 ? cooldowns.Count != 2 : strict || automationActions != 2)
                    || power != 3 || p.Auras.Count != 5 || burstMarks == 0
                    || kill && (counters.Shatters != count || counters.Herald != count - direct || gemGain <= 0))
                    throw new InvalidOperationException($"killburst {phase}: {budgets.Length} frames, {burstHits}/{counters.Hits} contacts, {deaths} dead, " +
                        $"{counters.Shatters} shattered, {counters.Herald} herald hits, {gemGain} gem XP, {bolts} bolts, " +
                        $"{automated} automated, {automationActions} Automation actions, {cooldowns.Count} cooldowns, " +
                        $"{power} power charges, {p.Auras.Count} auras, {burstMarks} burst dynamic marks");
                // Check a second admission outside the timed window. Older baselines pre-spent the first use.
                if (strict && warm && !kill)
                {
                    if (boltCooldowns != 1) throw new InvalidOperationException("missing first Choir cooldown");
                    Game.TriggerItemElementalOnHitLocked(p, monsters[0], true, true, Game.AreaTime(p), false);
                    for (int i = 0; i < 6; i++) await WaitFrame();
                    if (bolts != 2) throw new InvalidOperationException("missing repeated Choir action");
                }
                if (strict && (preSpent || boltCooldowns != bolts))
                    throw new InvalidOperationException($"Choir ordering: {bolts} actions, {boltCooldowns} refreshed, pre-spent={preSpent}");
                if (warm) return;

                void Report(string name, double value, string unit = "") => Record("killburst", phase + " " + name, value, unit);
                void Series(string name, double[] values)
                {
                    Array.Sort(values);
                    Report(name + " p50", LockstepTrace.Percentile(values, .5), "ms");
                    Report(name + " p95", LockstepTrace.Percentile(values, .95), "ms");
                    Report(name + " max", values[^1], "ms");
                }
                Report("frames", Frames);
                Report("projectile hits", counters.Hits);
                Report("Lightning Bolts", bolts);
                Report("power charges", power);
                Report("shatters", counters.Shatters);
                Report("Herald hits", counters.Herald);
                Report("gem XP across sockets", gemGain);
                Report("dynamic marks", dynamicChanges);
                Report("Automation casts during setup", automated);
                Report("Automation instant actions", automationActions);
                Report("Automation cooldowns observed", cooldowns.Count);
                Report("Choir cooldown after delimiter", !preSpent && boltCooldowns == bolts ? 1 : 0);
                Report("burst dynamic marks", burstMarks);
                Report("burst Sources pending", pending ? 1 : 0);
                Report("burst CharacterStatSources calls", burstCalls);
                Series("timers", timers);
                Series("systems", systems);
                Series("stats", statMs);
                Report("total frame max", budgets.Max(b => b.TotalMs), "ms");
                Report("allocated", bytes, "B");
                Report("elapsed", elapsed, "ms");
                Report("stat-builds", builds);
                double buildMs = ticks * 1000d / Stopwatch.Frequency;
                Report("stat-builds time", buildMs, "ms");
                // Same elapsed-time estimate as ConnectionPerformance's [latency-totals] %cpu.
                Report("stat-builds CPU", 100 * buildMs / elapsed, "%");
                Report("Sources step runs", sourceSteps);
                Report("CharacterStatSources calls", counters.Calls);
                Report("CharacterStatSources cache rebuilds", counters.Rebuilds);
                Report("PlayerSkills full", counters.Full);
                Report("PlayerSkills incremental", counters.Incremental);
            }).WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally
        {
            Program.Outgoing = null;
            reading.Cancel();
            p.Closed = true;
            inbox.Complete();
            inbox.DiscardPending();
            p.Frames.Detach(p);
            if (area is not null) await area;
        }
    }

    enum LockstepKind { MoveClick, FreshClick, MoveHeld, QueuedMove, GroundSkill, ObjectUse, AttackUse, ChannelAim, ChannelEnd, Release, Tick, Count }

    sealed class LockstepSeries
    {
        public readonly List<double> Response = new(512);
        public readonly List<double> FrameEnd = new(512);
        public readonly List<double> ResponseFrameEnd = new(512);
    }

    sealed class LockstepTrace
    {
        public readonly object Gate = new();
        public bool Active;
        bool framesRecording;
        readonly Player player;
        readonly ushort channelSkillId;
        readonly LockstepSeries[] series = Enumerable.Range(0, (int)LockstepKind.Count).Select(_ => new LockstepSeries()).ToArray();
        readonly Queue<long>[] pendingResponse = Enumerable.Range(0, (int)LockstepKind.Count).Select(_ => new Queue<long>()).ToArray();
        readonly Queue<(long ReadAt, LockstepKind Kind)> pendingMoves = new();
        readonly Queue<(long ReadAt, LockstepKind Kind)> pendingFrameEnd = new();
        readonly Queue<(long ReadAt, LockstepKind Kind)> pendingResponseFrameEnd = new();
        readonly Queue<long> pendingResponseWrites = new();
        readonly Queue<long> pendingTicks = new();
        readonly long[] requestedByKind = new long[(int)LockstepKind.Count];
        readonly long[] respondedByKind = new long[(int)LockstepKind.Count];
        readonly long[] unmatchedByKind = new long[(int)LockstepKind.Count];
        public readonly List<double> MoveHeldEchoTicks = new(512);
        public readonly List<double> FrameIntervals = new(512);
        public readonly List<double> FrameMsgs = new(512);
        public readonly List<double> FrameBytes = new(512);
        public readonly List<double> ServerDelays = new(512);
        public readonly List<double> PongFrameEnd = new(512);
        public readonly List<double> AllRequestFrameEnd = new(512);
        public readonly List<double> ResponseToFrameEnd = new(512);
        public readonly List<double> Teleport = new(512);
        public long FrameEnds, TickSends, TickPongs, CoalescedPongs, UnmatchedResponses, SupersededRequests,
            InitialChannelAims, MoveReissues, TeleportCount, OtherTeleportCount;
        long lastFrameEndTicks, lastRequestTicks, frameMsgs, frameBytes;
        long activeFirstFrame = -1, activeLastFrame = -1;
        bool moveHeldActive;

        public LockstepTrace(Player player, ushort channelSkillId) { this.player = player; this.channelSkillId = channelSkillId; }

        // Toggles active recording and captures the frame counter under the same gate so the trace window and the
        // frame-budget/active-frame denominator share one boundary.
        public long StartActiveWindow()
        {
            lock (Gate)
            {
                Active = true;
                framesRecording = true;
                activeFirstFrame = activeLastFrame = -1;
                return player.Frames.Frame;
            }
        }

        // Freezes frame/budget metrics at the active-window end while OnOutgoing keeps matching pending responses for
        // the drain. Response latencies still complete, so request/response counts stay valid; frame counts and frame
        // load stop at the active cutoff.
        public long EndActiveWindow()
        {
            lock (Gate)
            {
                framesRecording = false;
                return player.Frames.Frame;
            }
        }

        public void Reset()
        {
            lock (Gate)
            {
                Active = false;
                framesRecording = false;
                foreach (var s in series) { s.Response.Clear(); s.FrameEnd.Clear(); s.ResponseFrameEnd.Clear(); }
                foreach (var q in pendingResponse) q.Clear();
                pendingMoves.Clear(); pendingResponseWrites.Clear();
                pendingFrameEnd.Clear(); pendingResponseFrameEnd.Clear(); pendingTicks.Clear();
                Array.Clear(requestedByKind); Array.Clear(respondedByKind); Array.Clear(unmatchedByKind);
                MoveHeldEchoTicks.Clear();
                FrameIntervals.Clear(); FrameMsgs.Clear(); FrameBytes.Clear();
                ServerDelays.Clear(); PongFrameEnd.Clear();
                AllRequestFrameEnd.Clear(); ResponseToFrameEnd.Clear(); Teleport.Clear();
                FrameEnds = TickSends = TickPongs = CoalescedPongs = UnmatchedResponses = SupersededRequests = InitialChannelAims = MoveReissues = TeleportCount = OtherTeleportCount = 0;
                lastFrameEndTicks = lastRequestTicks = frameMsgs = frameBytes = 0;
                activeFirstFrame = activeLastFrame = -1;
                moveHeldActive = false;
            }
        }

        public bool HasPending
        {
            get
            {
                lock (Gate)
                    return pendingFrameEnd.Count > 0 || pendingResponseFrameEnd.Count > 0 || pendingTicks.Count > 0
                        || pendingResponseWrites.Count > 0 || pendingMoves.Count > 0 || pendingResponse.Any(q => q.Count > 0);
            }
        }

        public int Leftover(LockstepKind kind)
        {
            lock (Gate)
            {
                if (kind is LockstepKind.MoveClick or LockstepKind.FreshClick or LockstepKind.MoveHeld or LockstepKind.QueuedMove)
                    return pendingMoves.Count(p => p.Kind == kind);
                return pendingResponse[(int)kind].Count;
            }
        }

        public void RequestSent(LockstepKind kind, long readAt)
        {
            lock (Gate)
            {
                lastRequestTicks = readAt;
                requestedByKind[(int)kind]++;
                moveHeldActive = kind == LockstepKind.MoveHeld;
                pendingFrameEnd.Enqueue((readAt, kind));
                if (kind is LockstepKind.MoveClick or LockstepKind.FreshClick or LockstepKind.MoveHeld or LockstepKind.QueuedMove)
                    pendingMoves.Enqueue((readAt, kind));
                else if (kind != LockstepKind.Release) pendingResponse[(int)kind].Enqueue(readAt);
            }
        }

        public void TickSent(long readAt)
        {
            lock (Gate) { TickSends++; pendingTicks.Enqueue(readAt); }
        }

        public void OnOutgoing(Player sender, byte[] bytes)
        {
            if (!ReferenceEquals(sender, player) || bytes.Length < 2) return;
            long now = Stopwatch.GetTimestamp();
            ushort id = (ushort)(bytes[0] << 8 | bytes[1]);
            lock (Gate)
            {
                if (!Active) return;
                if (id != InstanceProtocol.FrameEndId && framesRecording)
                {
                    frameMsgs++;
                    frameBytes += bytes.Length;
                }
                switch (id)
                {
                    case InstanceProtocol.ActionStartedId:
                        if (bytes.Length < 18 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != player.Id) break;
                        {
                            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(12));
                            ushort skill = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(bytes.Length - 4));
                            if (skill == 0x2909) MatchLatestMove(now);
                            else if (skill == channelSkillId) MatchLatest(LockstepKind.GroundSkill, now);
                            else if (skill == 0x0266 && (flags & 0x80) != 0) MatchLatest(LockstepKind.ObjectUse, now);
                            else if (skill == SkillCatalog.FirstSkillId && (flags & 0x80) != 0)
                                MatchLatest(LockstepKind.AttackUse, now);
                        }
                        break;
                    case InstanceProtocol.ActionTargetId:
                        if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != player.Id) break;
                        MatchLatest(LockstepKind.ChannelAim, now);
                        break;
                    case 0x01ae:
                        if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != player.Id) break;
                        MatchLatest(LockstepKind.ChannelEnd, now);
                        break;
                    case InstanceProtocol.TeleportId:
                        if (bytes.Length < 6) break;
                        TeleportCount++;
                        if (BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) == player.Id)
                        {
                            if (lastRequestTicks != 0) Teleport.Add(Ms(lastRequestTicks, now));
                        }
                        else OtherTeleportCount++;
                        break;
                    case 0x001c:
                        TickPongs++;
                        if (framesRecording)
                        {
                            if (bytes.Length >= 4) ServerDelays.Add(BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2)));
                            if (lastFrameEndTicks != 0) PongFrameEnd.Add(Ms(lastFrameEndTicks, now));
                        }
                        if (pendingTicks.Count > 1) CoalescedPongs++;
                        while (pendingTicks.TryDequeue(out long tickAt))
                            series[(int)LockstepKind.Tick].Response.Add(Ms(tickAt, now));
                        break;
                    case InstanceProtocol.FrameEndId:
                        if (framesRecording)
                        {
                            long frameNumber = player.Frames.Frame;
                            if (activeFirstFrame < 0) activeFirstFrame = frameNumber;
                            activeLastFrame = frameNumber;
                            if (lastFrameEndTicks != 0) FrameIntervals.Add(Ms(lastFrameEndTicks, now));
                            lastFrameEndTicks = now;
                            FrameMsgs.Add(frameMsgs);
                            FrameBytes.Add(frameBytes);
                            frameMsgs = frameBytes = 0;
                            FrameEnds++;
                            while (pendingFrameEnd.TryDequeue(out var fe))
                            {
                                double ms = Ms(fe.ReadAt, now);
                                series[(int)fe.Kind].FrameEnd.Add(ms);
                                AllRequestFrameEnd.Add(ms);
                            }
                            while (pendingResponseFrameEnd.TryDequeue(out var rf))
                                series[(int)rf.Kind].ResponseFrameEnd.Add(Ms(rf.ReadAt, now));
                            while (pendingResponseWrites.TryDequeue(out long writeAt))
                                ResponseToFrameEnd.Add(Ms(writeAt, now));
                        }
                        else
                        {
                            // Drain tail: clear frame-end waits without adding drain frames to active-window metrics.
                            while (pendingFrameEnd.TryDequeue(out _)) { }
                            pendingResponseFrameEnd.Clear();
                            pendingResponseWrites.Clear();
                        }
                        break;
                }
            }
        }

        // A frame starts only the newest held target/click; older requests arriving in the same frame are superseded.
        // Matching a response to the newest pending request keeps a coalesced stall from charging an old request's wait
        // to the action the client actually got.
        void MatchLatest(LockstepKind kind, long now)
        {
            var q = pendingResponse[(int)kind];
            if (q.Count == 0)
            {
                // A channel sends its initial aim from its start, without a client 0x192 (SkillCastPipeline).
                if (kind == LockstepKind.ChannelAim) InitialChannelAims++;
                else { UnmatchedResponses++; unmatchedByKind[(int)kind]++; }
                return;
            }
            long latest = 0;
            int n = q.Count;
            while (q.TryDequeue(out long at)) latest = at;
            SupersededRequests += n - 1;
            respondedByKind[(int)kind]++;
            series[(int)kind].Response.Add(Ms(latest, now));
            if (framesRecording)
            {
                pendingResponseFrameEnd.Enqueue((latest, kind));
                pendingResponseWrites.Enqueue(now);
            }
        }

        void MatchLatestMove(long now)
        {
            // The server's own continuation/reissue of a held walk (GGG sends those too).
            if (pendingMoves.Count == 0)
            {
                MoveReissues++;
                if (moveHeldActive) MoveHeldEchoTicks.Add(now);
                return;
            }
            (long ReadAt, LockstepKind Kind) latest = default;
            int n = pendingMoves.Count;
            while (pendingMoves.TryDequeue(out var at)) latest = at;
            SupersededRequests += n - 1;
            respondedByKind[(int)latest.Kind]++;
            series[(int)latest.Kind].Response.Add(Ms(latest.ReadAt, now));
            if (latest.Kind == LockstepKind.MoveHeld) MoveHeldEchoTicks.Add(now);
            if (framesRecording)
            {
                pendingResponseFrameEnd.Enqueue((latest.ReadAt, latest.Kind));
                pendingResponseWrites.Enqueue(now);
            }
        }

        // Frame-budget coordinates of the active trace window: OnOutgoing sees the frame end before BeginStep
        // increments AreaFrames.Frame, and BeginBudget records that frame's budget entry one number later.
        public (long First, long Last) ActiveBudgetFrameSpan()
        {
            lock (Gate) return (activeFirstFrame < 0 ? -1 : activeFirstFrame + 1,
                activeLastFrame < 0 ? -1 : activeLastFrame + 1);
        }

        public (long[] Requested, long[] Responded, long[] Unmatched) KindCounts()
        {
            lock (Gate) return ([.. requestedByKind], [.. respondedByKind], [.. unmatchedByKind]);
        }

        static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

        public (double[] Response, double[] FrameEnd, double[] ResponseFrameEnd) Snapshot(LockstepKind kind)
        {
            lock (Gate)
            {
                var s = series[(int)kind];
                return ([.. s.Response], [.. s.FrameEnd], [.. s.ResponseFrameEnd]);
            }
        }

        public (double[] Intervals, double[] AllFrameEnd, double[] Teleport, long FrameEnds, long TickSends, long TickPongs,
            long CoalescedPongs, long Unmatched, double TickPongP50) SnapshotAll()
        {
            lock (Gate)
            {
                var tick = series[(int)LockstepKind.Tick].Response;
                double p50 = 0;
                if (tick.Count > 0) { var sorted = tick.Order().ToArray(); p50 = Percentile(sorted, .5); }
                return ([.. FrameIntervals], [.. AllRequestFrameEnd], [.. Teleport], FrameEnds, TickSends, TickPongs,
                    CoalescedPongs, UnmatchedResponses, p50);
            }
        }

        public double[] TickLatencies()
        {
            lock (Gate) return [.. series[(int)LockstepKind.Tick].Response];
        }

        public (double[] Msgs, double[] Bytes) FrameLoad()
        {
            lock (Gate) return ([.. FrameMsgs], [.. FrameBytes]);
        }

        public (double[] Delays, double[] PongFrameEnd) PongFields()
        {
            lock (Gate) return ([.. ServerDelays], [.. PongFrameEnd]);
        }

        public static double Percentile(double[] sorted, double p)
        {
            if (sorted.Length == 0) return 0;
            int at = (int)Math.Ceiling(p * sorted.Length) - 1;
            return sorted[Math.Clamp(at, 0, sorted.Length - 1)];
        }
    }

    sealed class LockstepPhase : IDisposable
    {
        readonly string phase;
        readonly bool fightLoad;
        readonly Wire wire;
        readonly AreaLayout layout;
        readonly Player player;
        readonly ClientInbox inbox;
        readonly CancellationTokenSource reading = new();
        readonly CancellationTokenSource loadStop = new();
        readonly LockstepTrace trace;
        readonly List<IDisposable> subscriptions = [];
        readonly ushort channelSkillId;
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) smite;
        uint farTargetId, nearTargetId, attackTargetId;
        bool flipped;
        DamageType element = DamageType.Physical;
        double entryReadyMs, entryPeakTotalMs, entryPeakStepMs;

        public LockstepPhase(string phase, bool fightLoad)
        {
            this.phase = phase;
            this.fightLoad = fightLoad;
            wire = new Wire();
            layout = AreaLayouts.For(AreaTransitionCatalog.HashOf("1_1_2")!.Value, 1);
            player = Player(layout, 1, wire);
            player.Connection.LockstepClient = true;
            player.Connection.Session.Hnc = new HncSender(new byte[64]);
            inbox = new ClientInbox(player.Connection.Performance);
            player.Connection.Inbox = inbox;
            player.Immune = true;
            player.AiEnabled = false;
            player.LeagueModule = new(new League("perflockstep", "Standard", false, false), new HashSet<string>(["Game"]));
            player.Character.Experience = CharacterStats.ExperienceFor(94);
            player.Pools = new(94, 100_000_000, 10000, 2, 0, Strength: 1000, Intelligence: 1000, Dexterity: 1000);
            player.PlayerLife = player.Pools.Life;
            player.PlayerMana = player.Pools.Mana;
            if (fightLoad) SetupManySkillGear(); else SetupIdleGear();
            var effects = Game.GemSkillEffects(player);
            // A stationary channel: Incinerate pulses without moving or chasing a target, so the idle phase stays idle
            // while 0x192 still exercises the S->C 0x1ad channel-aim answer.
            var channel = effects.FirstOrDefault(g => (Program.Skills.EffectId(g.Effect) ?? g.Name ?? "").Contains("Incinerate", StringComparison.OrdinalIgnoreCase));
            if (channel.Name is null) throw new InvalidOperationException("the lockstep character has no Incinerate skill");
            channelSkillId = channel.Id;
            if (fightLoad)
            {
                smite = effects.Single(g => Program.Skills.EffectId(g.Effect) == "Smite");
                var skills = Game.PlayerSkills(player);
                if (skills.Count < 20) throw new InvalidOperationException($"the lockstep fight character has {skills.Count} skills");
                Game.RecordPlayerSkills(player, skills);
                player.ClientSkillIds = [.. skills.Select(s => s.Id)];
            }
            trace = new LockstepTrace(player, channelSkillId);
        }

        void SetupIdleGear()
        {
            var items = Game.ItemsFor(player);
            var found = items.FindGem("Incinerate") ?? throw new InvalidOperationException("no Incinerate gem");
            var gem = items.Gem(found.Type)!;
            var created = ItemCatalog.Create(found.Type) with { GemVariant = found.Variant.Index, GemExperience = gem.ExperienceFor(20) };
            var robe = items.Find("Simple Robe") ?? throw new InvalidOperationException("no Simple Robe");
            var inventories = Game.ItemsOf(player);
            uint robeId = inventories.NewItemId();
            inventories.Put(PlayerInventories.BodyArmour, new InventoryItem(robeId, 0, 0,
                ItemCatalog.Create(robe) with { Sockets = [new ItemSocket(SocketColour.White, created)] }));
            subscriptions.Add(GameEvents.RequirementExemptions.Add("Game", p => ReferenceEquals(p, player) ? [robeId] : []));
        }

        void SetupManySkillGear()
        {
            var inventories = Game.ItemsOf(player);
            subscriptions.Add(GameEvents.RequirementExemptions.Add("Game", p =>
                ReferenceEquals(p, player) ? [.. inventories.EquipmentSnapshot().Select(e => e.Item.Id)] : []));
            subscriptions.Add(GameEvents.PlayerStatSources.Add("Game", (p, before) =>
            {
                if (!ReferenceEquals(p, player)) return before;
                var result = new Dictionary<uint, int>(before) { [Stat.GlobalAlwaysHit] = 1, [Stat.GlobalCannotCrit] = 1 };
                if (flipped) result[Stat.GainAFrenzyChargeEveryXSecondsWhileMoving] = 3;
                return result;
            }));
            subscriptions.Add(GameEvents.OutgoingDamage.Add("Game", (owner, _, _, rolled) =>
                ReferenceEquals(owner, player) ? DamagePacket.Of(element, 100, 100) : rolled));
            ItemSocket Socket(string gemName)
            {
                var gem = Program.Items.FindGem(gemName) ?? throw new InvalidOperationException("no gem " + gemName);
                return new(SocketColour.White, ItemCatalog.Create(gem.Type, random: new Random(478)) with
                    { GemVariant = gem.Variant.Index, GemExperience = Program.Items.Gem(gem.Type)!.ExperienceFor(20) });
            }
            foreach (var (slot, item, linked, gems) in new (byte, string, bool, string[])[]
            {
                (PlayerInventories.Weapon1, "Rusted Sword", true, ["Leap Slam", "Faster Attacks Support", "Lifetap Support"]),
                (PlayerInventories.Offhand1, "Rusted Sword", false, ["Vaal Grace", "Determination", "Anger"]),
                (PlayerInventories.BodyArmour, "Plate Vest", true, ["Smite", "Unholy Trinity Support", "Multistrike Support",
                    "Elemental Damage with Attacks Support", "Added Lightning Damage Support", "Fortify Support"]),
                (PlayerInventories.Helmet, "Iron Hat", false, ["Vaal Haste", "Vaal Arc", "Vaal Fireball", "Vitality", "Incinerate"]),
                (PlayerInventories.Gloves, "Iron Gauntlets", false, ["Vaal Molten Shell", "Flame Dash", "Frostblink", "Dash"]),
                (PlayerInventories.Boots, "Iron Greaves", false, ["Vaal Cold Snap", "Clarity", "Herald of Thunder", "Purity of Elements"]),
            })
                inventories.Add(slot, 0, 0, ItemCatalog.Create(Program.Items.Find(item) ?? throw new InvalidOperationException("no " + item),
                    random: new Random(340 + slot)) with
                {
                    Sockets = [.. gems.Select(Socket)],
                    Links = linked ? [(byte)gems.Length] : [.. Enumerable.Repeat((byte)1, gems.Length)],
                });
        }

        public async Task Run(int frameCount, double warmupSeconds)
        {
            Task? area = null;
            try
            {
                var monsterKind = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite")
                    ?? Game.Packs.For("1_1_2")!.Scattered.SelectMany(p => p.Pack.Entries)
                        .Select(e => Game.Monsters.Find(e.Variety.ToString())).OfType<MonsterCatalog.Variety>()
                        .First(v => v.Supported && Game.Emerges.Kind(v, MonsterRarity.Normal) == EmergeKind.None);
                var (px, py) = (layout.SpawnX, layout.SpawnY);
                (int X, int Y)? far = null;
                foreach (int r in Enumerable.Range(55, 26).Concat(Enumerable.Range(36, 15)))
                {
                    if (far is not null) break;
                    foreach (var (dx, dy) in new[] { (-r, 0), (0, -r), (r, 0), (0, r), (-r, -r), (r, r), (r, -r), (-r, r) })
                    {
                        int x = px + dx, y = py + dy;
                        if (layout.WalkableFor(x, y, 2) && layout.WalkableFor(x, y, 0)) { far = (x, y); break; }
                    }
                }
                if (far is null) throw new InvalidOperationException("no far walkable cell for the lockstep object-use target");
                farTargetId = await Game.SpawnMonster(player, monsterKind, 5, MonsterRarity.Normal, far.Value.X, far.Value.Y,
                    friendly: true, log: false, ownedMaximumLife: 1_000_000_000);
                if (farTargetId == 0) throw new InvalidOperationException("the far lockstep target did not spawn");
                // A hostile target far outside Incinerate's 76-cell reach: an in-place default attack on it gives the
                // queued-move request a swing to wait behind without ever landing a hit or adding combat load.
                (int X, int Y)? ranged = null;
                foreach (int r in Enumerable.Range(85, 60))
                {
                    if (ranged is not null) break;
                    foreach (var (dx, dy) in new[] { (-r, 0), (r, 0), (0, -r), (0, r) })
                    {
                        int x = px + dx, y = py + dy;
                        if (layout.WalkableFor(x, y, 2)) { ranged = (x, y); break; }
                    }
                }
                if (ranged is null) throw new InvalidOperationException("no far walkable cell for the lockstep queued-attack target");
                attackTargetId = await Game.SpawnMonster(player, monsterKind, 5, MonsterRarity.Normal, ranged.Value.X, ranged.Value.Y,
                    log: false, ownedMaximumLife: 1_000_000_000);
                if (attackTargetId == 0) throw new InvalidOperationException("the lockstep queued-attack target did not spawn");
                if (fightLoad)
                {
                    (int X, int Y)? near = null;
                    for (int r = 2; r <= 8 && near is null; r++)
                        foreach (var (dx, dy) in new[] { (-r, 0), (0, -r), (r, 0), (0, r) })
                        {
                            int x = px + dx, y = py + dy;
                            if (layout.WalkableFor(x, y, 2)) { near = (x, y); break; }
                        }
                    if (near is null) throw new InvalidOperationException("no near walkable cell for the lockstep Smite target");
                    nearTargetId = await Game.SpawnMonster(player, monsterKind, 5, MonsterRarity.Normal, near.Value.X, near.Value.Y,
                        log: false, ownedMaximumLife: 1_000_000_000);
                    if (nearTargetId == 0) throw new InvalidOperationException("the near lockstep Smite target did not spawn");
                }

                var entryClock = Stopwatch.StartNew();
                player.Frames.Attach(player, inbox, reading);
                area = StartArea(player);
                var wait = Stopwatch.StartNew();
                while (!player.Frames.Running || player.Frames.WaitingFirstFrame(player) || player.Frames.Frame < 2)
                {
                    if (wait.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("the lockstep area frames did not start");
                    await Task.Delay(5);
                }
                entryReadyMs = entryClock.Elapsed.TotalMilliseconds;
                var entryBudgets = player.Frames.Budget().Where(b => b.Frame <= 2).ToArray();
                if (entryBudgets.Length > 0)
                {
                    entryPeakTotalMs = entryBudgets.Max(b => b.TotalMs);
                    entryPeakStepMs = entryBudgets.Max(b => b.StepMs);
                }
                if (fightLoad)
                {
                    await player.Frames.Run(() =>
                    {
                        var session = Game.ProjectilesFor(player);
                        _ = RunFightLoad(session);
                        return Task.CompletedTask;
                    });
                }
                if (warmupSeconds > 0)
                {
                    int warmFrames = Math.Max(60, ((int)Math.Round(warmupSeconds * 1000 / Program.FrameMs) / 60) * 60);
                    trace.Reset();
                    await Task.Run(() => Inject(warmFrames));
                    await Task.Delay(150);
                    trace.Reset();
                }
                player.Connection.Performance.Reset();

                Program.Outgoing = trace.OnOutgoing;
                long allocatedBefore = Allocated();
                int gen0Before = GC.CollectionCount(0), gen2Before = GC.CollectionCount(2);
                using var self = Process.GetCurrentProcess();
                self.Refresh();
                var cpuBefore = self.TotalProcessorTime;
                player.Frames.BeginBudgetRecording();
                long frameBefore;
                Stopwatch clock;
                lock (trace.Gate)
                {
                    frameBefore = trace.StartActiveWindow();
                    clock = Stopwatch.StartNew();
                }
                Dictionary<string, double>? systemMax = null;
                string systemParts = "";
                using var probeStop = new CancellationTokenSource();
                var probeTask = Environment.GetEnvironmentVariable("Game_PERF_LOCKSTEP_PROBE") == "1"
                    ? Task.Run(async () =>
                    {
                        systemMax = new();
                        while (!probeStop.IsCancellationRequested)
                        {
                            if (player.Frames.Area is { } a)
                            {
                                foreach (var s in a.Systems.All)
                                    if (s.LastMs > systemMax.GetValueOrDefault(s.Name)) systemMax[s.Name] = s.LastMs;
                                if (a.LastStepMs >= systemMax.GetValueOrDefault("_step")) { systemMax["_step"] = a.LastStepMs; systemParts = a.LastStepParts; }
                            }
                            await Task.Delay(5);
                        }
                    })
                    : null;
                await Task.Run(() => Inject(frameCount));
                // Snapshot the end counters before stopping the active clock/window so CPU/allocation/GC numerators
                // cover the same active interval as elapsed, never the post-active drain gap.
                int gen0End = GC.CollectionCount(0), gen2End = GC.CollectionCount(2);
                self.Refresh();
                double cpuMs = (self.TotalProcessorTime - cpuBefore).TotalMilliseconds;
                long allocated = Allocated() - allocatedBefore;
                // The measured active window ends with the last injected request, before waiting for the final
                // responses to drain. The clock, trace recording and frame counters stop at the same gate boundary.
                double elapsed;
                long frameActiveEnd, activeEndTicks;
                lock (trace.Gate)
                {
                    elapsed = clock.Elapsed.TotalSeconds;
                    frameActiveEnd = trace.EndActiveWindow();
                    activeEndTicks = Stopwatch.GetTimestamp();
                }
                int gen0Delta = gen0End - gen0Before, gen2Delta = gen2End - gen2Before;
                // Drain (stopping/printing the probe and pending responses) is accounted from the active window's end,
                // so no interval between windows is dropped.
                probeStop.Cancel();
                var probeDrain = Stopwatch.StartNew();
                if (probeTask is not null)
                {
                    await probeTask;
                    var max = systemMax!;
                    Console.Error.WriteLine($"[lockstep-probe] {phase} step={max.GetValueOrDefault("_step"):0.00} parts={systemParts}");
                    foreach (var (name, ms) in max.OrderByDescending(p => p.Value).Take(12))
                        Console.Error.WriteLine($"[lockstep-probe] {phase} {name}={ms:0.00} ms");
                }
                double probeDrainMs = probeDrain.Elapsed.TotalMilliseconds;
                while (trace.HasPending && Stopwatch.GetElapsedTime(activeEndTicks).TotalMilliseconds < 1000) await Task.Delay(2);
                // The last active frame end's budget entry is finalized on the next area step; keep drain timing
                // bounded while waiting for that entry so the budget count matches the trace's active frames.
                var (firstBudgetFrame, lastBudgetFrame) = trace.ActiveBudgetFrameSpan();
                if (lastBudgetFrame >= 0)
                {
                    var budgetWait = Stopwatch.StartNew();
                    while (!player.Frames.BudgetRecordedThrough(lastBudgetFrame) && budgetWait.ElapsedMilliseconds < 250)
                        await Task.Delay(1);
                }
                double drainMs = Stopwatch.GetElapsedTime(activeEndTicks).TotalMilliseconds;
                lock (trace.Gate) trace.Active = false;
                Program.Outgoing = null;
                loadStop.Cancel();
                var measuredBudgets = player.Frames.EndBudgetRecording();

                Report(frameBefore, frameActiveEnd, elapsed, cpuMs, allocated, gen0Delta, gen2Delta, drainMs, probeDrainMs, measuredBudgets);
            }
            finally
            {
                Program.Outgoing = null;
                loadStop.Cancel();
                reading.Cancel();
                player.Closed = true;
                inbox.Complete();
                inbox.DiscardPending();
                player.Frames.EndBudgetRecording();
                player.Frames.Detach(player);
                if (area is not null) await area;
            }
        }

        async Task RunFightLoad(Game.ProjectileSession session)
        {
            var stop = loadStop.Token;
            int frame = 0;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await player.Frames.Wait(player, PlayerUpdateRole.Tour, 33, stop);
                    frame++;
                    if (frame % 37 == 30)
                    {
                        flipped = !flipped;
                        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                    }
                    if (frame % 100 is 3 or 19)
                    {
                        element = frame % 100 == 3 ? DamageType.Physical : DamageType.Lightning;
                        double now = Game.AreaTime(player);
                        using (Game.ProjectileMutation(player, advance: false))
                            session.AdvanceTo(ProjectileRuntime.Time(now));
                        var at = player.Walk.Position(now);
                        var target = player.Area.Monsters.GetValueOrDefault(nearTargetId);
                        var aim = target?.Walk.Position(now) ?? at;
                        Game.ReleaseSmite(player, session, smite.Id, smite, at, aim, nearTargetId,
                            new SkillCriticalRoll(0), 0, 0, default);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { Console.WriteLine($"[perfbench] lockstep fight load failed: {ex}"); }
        }

        // Sends the fixed 60-frame script at offsets from the 33 ms frame grid. A request sent after boundary i is handled
        // at boundary i+1, so its response normally rides that frame's 0x2b7; offsets from 2.5 to 31 ms sample the wait.
        void Inject(int frameCount)
        {
            double[] offsets = [2.5, 7.0, 12.0, 17.5, 23.0, 28.0, 31.0];
            double frameSeconds = Program.FrameMs / 1000d;
            double clock = player.Clock.Elapsed.TotalSeconds;
            long baseFrame = (long)Math.Ceiling((clock + 0.05) / frameSeconds);
            byte[][] moveClicks = new[] { (8, 0), (-8, 0), (0, 8), (0, -8) }
                .Select(d => new LoginWriter().U16(0x018e).U32((uint)d.Item1).U32((uint)d.Item2)
                    .U16(0x2909).U16(0x0400).U8(0).ToArray()).ToArray();
            byte[][] moveUpdates = new[] { (8, 0), (-8, 0), (0, 8), (0, -8) }
                .Select(d => new LoginWriter().U16(0x0192).U32((uint)d.Item1).U32((uint)d.Item2).ToArray()).ToArray();
            byte[][] aimUpdates = new[] { (12, 3), (14, 5), (10, 7), (16, 2), (8, 6) }
                .Select(d => new LoginWriter().U16(0x0192).U32((uint)d.Item1).U32((uint)d.Item2).ToArray()).ToArray();
            byte[] ground = new LoginWriter().U16(0x018e).U32(12).U32(3).U16(channelSkillId).U16(0x0401).U8(0).ToArray();
            byte[] release = [0x01, 0x95];
            // Interaction skill 0x266 on an existing friendly far object: the frame pass answers 0x1ab immediately
            // without a walk-up or combat, keeping the request mix free of damage/stat side effects in the idle phase.
            byte[] objectUse = new LoginWriter().U16(0x018f).U32(farTargetId).U16(0x0266).U16(0x0400).U8(0).ToArray();
            // Attack in place on a far hostile target (no hit), then a client-queued Move (extra u8=3, no 0x400 press bit)
            // sent later in the swing: the queued Move's 0x1ab waits for the swing's cut-in (LockstepPlayerFree).
            byte[] attackUse = new LoginWriter().U16(0x018f).U32(attackTargetId).U16(SkillCatalog.FirstSkillId).U16(0x0401).U8(0).ToArray();
            byte[] queuedMove = new LoginWriter().U16(0x018e).U32(8).U32(0).U16(0x2909).U16(0x0008).U8(3).ToArray();
            byte[] tick = [0x00, 0x1b, 0, 0, 0, 0, 0];
            for (int i = 0; i < frameCount; i++)
            {
                double boundary = (baseFrame + i) * frameSeconds;
                int m = i % 60;
                int reqKind = -1;
                byte[]? packet = null;
                ushort packetId = 0;
                switch (m)
                {
                    case 0: reqKind = (int)LockstepKind.GroundSkill; packetId = 0x018e; packet = ground; break;
                    case 4: case 6:
                        reqKind = (int)LockstepKind.ChannelAim; packetId = 0x0192; packet = aimUpdates[(m / 2 - 2) % aimUpdates.Length]; break;
                    case 8: reqKind = (int)LockstepKind.ChannelEnd; packetId = 0x0195; packet = release; break;
                    case 9: reqKind = (int)LockstepKind.MoveClick; packetId = 0x018e; packet = moveClicks[(i / 60 + 0) % moveClicks.Length]; break;
                    // A held Move at the real client's ~72 ms cadence: 72 ms = 2 frames + 6 ms, wrapping at m=22
                    // (offset 28 -> next 1 ms) so the phase crosses frame boundaries as a real client's does.
                    case 11: case 13: case 15: case 17: case 19: case 22:
                        reqKind = (int)LockstepKind.MoveHeld; packetId = 0x0192; packet = moveUpdates[(i / 60 + m) % moveUpdates.Length]; break;
                    case 24: reqKind = (int)LockstepKind.Release; packetId = 0x0195; packet = release; break;
                    case 25: reqKind = (int)LockstepKind.ObjectUse; packetId = 0x018f; packet = objectUse; break;
                    case 26: reqKind = (int)LockstepKind.MoveClick; packetId = 0x018e; packet = moveClicks[(i / 60 + 1) % moveClicks.Length]; break;
                    // A fresh click one frame after the Move at m=26 started: it must bypass the 2-frame held-Move tick.
                    case 27: reqKind = (int)LockstepKind.FreshClick; packetId = 0x018e; packet = moveClicks[(i / 60 + 3) % moveClicks.Length]; break;
                    case 28: reqKind = (int)LockstepKind.ObjectUse; packetId = 0x018f; packet = objectUse; break;
                    case 29: reqKind = (int)LockstepKind.MoveClick; packetId = 0x018e; packet = moveClicks[(i / 60 + 2) % moveClicks.Length]; break;
                    case 30: reqKind = (int)LockstepKind.Release; packetId = 0x0195; packet = release; break;
                    case 31: reqKind = (int)LockstepKind.ObjectUse; packetId = 0x018f; packet = objectUse; break;
                    case 32: reqKind = (int)LockstepKind.AttackUse; packetId = 0x018f; packet = attackUse; break;
                    case 43: reqKind = (int)LockstepKind.QueuedMove; packetId = 0x018e; packet = queuedMove; break;
                    case 45: reqKind = (int)LockstepKind.Release; packetId = 0x0195; packet = release; break;
                }
                double reqOffset = offsets[(i * 5 + m) % offsets.Length] / 1000.0;
                if (m is 11 or 13 or 15 or 17 or 19) reqOffset = (4 + ((m - 11) / 2) * 6) / 1000.0;
                else if (m == 22) reqOffset = 0.001;
                else if (m is 24 or 30 or 45) reqOffset = 0.007;
                bool tickNow = i % 3 == 0;
                double tickOffset = offsets[(i * 3 + 2) % offsets.Length] / 1000.0;
                if (tickNow && Math.Abs(tickOffset - reqOffset) < 0.0005) tickOffset = Math.Min(0.032, reqOffset + 0.0015);
                bool tickFirst = tickNow && tickOffset < reqOffset;
                if (tickNow && tickFirst) { SendTick(boundary + tickOffset, tick); tickNow = false; }
                if (packet is not null)
                {
                    WaitUntil(boundary + reqOffset);
                    long readAt = Stopwatch.GetTimestamp();
                    trace.RequestSent((LockstepKind)reqKind, readAt);
                    player.Connection.Session.Packets.Received(packetId, packet);
                    player.Connection.NotePacket(player.Connection.Remote, packetId);
                    inbox.Post([(packetId, packet)], [], readAt);
                }
                if (tickNow) SendTick(boundary + tickOffset, tick);
            }
        }

        void SendTick(double target, byte[] tick)
        {
            WaitUntil(target);
            long readAt = Stopwatch.GetTimestamp();
            trace.TickSent(readAt);
            var ticks = inbox.Post([(0x001b, tick)], [], readAt);
            foreach (var _ in ticks)
                if (player.Connection.WorldOutput.Started && !player.Paused && player.Connection.LockstepClient)
                    inbox.QueueFrameTick(readAt);
        }

        void WaitUntil(double target)
        {
            while (true)
            {
                double remaining = target - player.Clock.Elapsed.TotalSeconds;
                if (remaining <= 0) return;
                if (remaining > 0.002) Thread.Sleep(1);
                else Thread.SpinWait(64);
            }
        }

        void Report(long frameBefore, long frameActiveEnd, double elapsed, double cpuMs, long allocated, int gen0Delta, int gen2Delta,
            double drainMs, double probeDrainMs, AreaFrames.FrameBudget[] measuredBudgets)
        {
            string prefix = phase;
            Record("lockstep", $"{prefix} entry ready ms", entryReadyMs, "ms");
            Record("lockstep", $"{prefix} entry first frames peak total ms", entryPeakTotalMs, "ms");
            Record("lockstep", $"{prefix} entry first frames peak step ms", entryPeakStepMs, "ms");
            var (intervals, allFrameEnd, teleport, frameEnds, tickSends, tickPongs, coalesced, unmatched, _) = trace.SnapshotAll();
            Record("lockstep", $"{prefix} frames ended", frameEnds, "");
            if (intervals.Length > 0)
            {
                var sorted = intervals.Order().ToArray();
                double span = sorted.Sum() / 1000.0;
                Record("lockstep", $"{prefix} frames per second", sorted.Length / Math.Max(1e-9, span), "/s");
                RecordDistribution(prefix, "frame interval", sorted);
                Record("lockstep", $"{prefix} frames over 40 ms", sorted.Count(v => v > 40), "");
                Record("lockstep", $"{prefix} frames over 66 ms", sorted.Count(v => v > 66), "");
            }
            var (frameMsgs, frameBytes) = trace.FrameLoad();
            if (frameMsgs.Length > 0)
            {
                Record("lockstep", $"{prefix} frame msgs per frame mean", frameMsgs.Average(), "");
                RecordDistribution(prefix, "frame msgs", frameMsgs.Order().ToArray(), "");
                Record("lockstep", $"{prefix} frame bytes per frame mean", frameBytes.Average(), "B");
                RecordDistribution(prefix, "frame bytes", frameBytes.Order().ToArray(), "B");
            }
            foreach (LockstepKind kind in Enum.GetValues<LockstepKind>())
            {
                if (kind == LockstepKind.Count) continue;
                var (response, frameEnd, responseFrameEnd) = trace.Snapshot(kind);
                string name = kind switch
                {
                    LockstepKind.MoveClick => "0x18e move click -> 0x1ab",
                    LockstepKind.FreshClick => "0x18e fresh click -> 0x1ab",
                    LockstepKind.MoveHeld => "0x192 held move -> 0x1ab",
                    LockstepKind.QueuedMove => "0x18e queued move -> 0x1ab",
                    LockstepKind.GroundSkill => "0x18e ground skill -> 0x1ab",
                    LockstepKind.ObjectUse => "0x18f object use -> 0x1ab",
                    LockstepKind.AttackUse => "0x18f attack use -> 0x1ab",
                    LockstepKind.ChannelAim => "0x192 held skill/aim -> 0x1ad",
                    LockstepKind.ChannelEnd => "0x195 channel release -> 0x1ae",
                    LockstepKind.Release => "0x195 release",
                    _ => null!,
                };
                if (kind == LockstepKind.Tick) continue;
                if (name is not null)
                {
                    Record("lockstep", $"{prefix} {name} count", response.Length, "");
                    if (response.Length > 0) RecordDistribution(prefix, name, response.Order().ToArray());
                    if (responseFrameEnd.Length > 0) RecordDistribution(prefix, name + " frame end", responseFrameEnd.Order().ToArray());
                }
                if (kind != LockstepKind.Release)
                {
                    int left = trace.Leftover(kind);
                    if (left > 0) Record("lockstep", $"{prefix} {kind} pending responses", left, "");
                }
                if (frameEnd.Length > 0 && kind != LockstepKind.Release)
                    RecordDistribution(prefix, $"{kind} request -> next frame end", frameEnd.Order().ToArray());
            }
            var tickLatencies = trace.TickLatencies();
            Record("lockstep", $"{prefix} 0x1b ticks sent", tickSends, "");
            Record("lockstep", $"{prefix} 0x1c pongs", tickPongs, "");
            Record("lockstep", $"{prefix} coalesced 0x1c pongs", coalesced, "");
            if (tickLatencies.Length > 0) RecordDistribution(prefix, "0x1b tick -> 0x1c", tickLatencies.Order().ToArray());
            var (serverDelays, pongFrameEnd) = trace.PongFields();
            if (serverDelays.Length > 0)
            {
                RecordDistribution(prefix, "0x1c serverDelay", serverDelays.Order().ToArray());
                var pongSame = pongFrameEnd.Order().ToArray();
                Record("lockstep", $"{prefix} 0x1c pong with frame end <=1 ms", pongSame.Count(v => v <= 1.0) * 100.0 / pongSame.Length, "%");
                RecordDistribution(prefix, "0x1c pong -> frame end", pongSame);
            }
            lock (trace.Gate)
            {
                var held = trace.MoveHeldEchoTicks;
                if (held.Count > 1)
                {
                    var gaps = new List<double>(held.Count);
                    for (int i = 1; i < held.Count; i++)
                    {
                        double gap = (held[i] - held[i - 1]) * 1000.0 / Stopwatch.Frequency;
                        if (gap is > 20 and < 200) gaps.Add(gap);   // within one hold, not across periods
                    }
                    if (gaps.Count > 0)
                    {
                        var sortedGaps = gaps.Order().ToArray();
                        Record("lockstep", $"{prefix} held move echo interval count", sortedGaps.Length, "");
                        RecordDist("lockstep", prefix, "held move echo interval", sortedGaps, "ms");
                    }
                }
            }
            Record("lockstep", $"{prefix} initial channel aims", trace.InitialChannelAims, "");
            Record("lockstep", $"{prefix} held move reissues", trace.MoveReissues, "");
            Record("lockstep", $"{prefix} 0x1b7 teleports observed", teleport.Length, "");
            if (teleport.Length > 0) RecordDistribution(prefix, "0x1b7 after request", teleport.Order().ToArray());
            if (allFrameEnd.Length > 0) RecordDistribution(prefix, "all requests -> next frame end", allFrameEnd.Order().ToArray());
            if (unmatched > 0) Record("lockstep", $"{prefix} unmatched S2C responses", unmatched, "");
            var (requestedCounts, respondedCounts, unmatchedCounts) = trace.KindCounts();
            for (LockstepKind kind = 0; kind < LockstepKind.Count; kind++)
            {
                if (requestedCounts[(int)kind] == 0 && respondedCounts[(int)kind] == 0 && unmatchedCounts[(int)kind] == 0) continue;
                Record("lockstep", $"{prefix} {kind} requests sent", requestedCounts[(int)kind], "");
                Record("lockstep", $"{prefix} {kind} responses matched", respondedCounts[(int)kind], "");
                if (unmatchedCounts[(int)kind] > 0)
                    Record("lockstep", $"{prefix} {kind} responses without request", unmatchedCounts[(int)kind], "");
            }
            lock (trace.Gate)
            {
                if (trace.ResponseToFrameEnd.Count > 0)
                {
                    var same = trace.ResponseToFrameEnd.Order().ToArray();
                    Record("lockstep", $"{prefix} echo recorded with frame end <=1 ms", same.Count(v => v <= 1.0) * 100.0 / same.Length, "%");
                    RecordDist("lockstep", prefix, "echo record -> frame end", same, "ms");
                }
            }
            Record("lockstep", $"{prefix} superseded lockstep requests", trace.SupersededRequests, "");

            var input = player.Connection.Performance.Read(LatencyPhase.InputQueue);
            var handler = player.Connection.Performance.Read(LatencyPhase.Handler);
            Record("lockstep", $"{prefix} input queue max ms", input.MaximumMilliseconds, "ms");
            Record("lockstep", $"{prefix} input queue avg ms", input.Count == 0 ? 0 : input.TotalMilliseconds / input.Count, "ms");
            Record("lockstep", $"{prefix} handler max ms", handler.MaximumMilliseconds, "ms");
            Record("lockstep", $"{prefix} handler avg ms", handler.Count == 0 ? 0 : handler.TotalMilliseconds / handler.Count, "ms");
            Record("lockstep", $"{prefix} handled batches", handler.Count, "");
            Record("lockstep", $"{prefix} attack cut-in ms",
                Game.LockstepAttackCutIn(player, SkillCatalog.FirstSkillId, 0) * 1000.0, "ms");
            var lockstepResponse = player.Connection.Performance.Read(LatencyPhase.LockstepResponse);
            if (lockstepResponse.Count > 0)
            {
                Record("lockstep", $"{prefix} LockstepResponse telemetry count", lockstepResponse.Count, "");
                Record("lockstep", $"{prefix} LockstepResponse telemetry avg ms", lockstepResponse.TotalMilliseconds / lockstepResponse.Count, "ms");
                Record("lockstep", $"{prefix} LockstepResponse telemetry max ms", lockstepResponse.MaximumMilliseconds, "ms");
            }
            var (firstBudgetFrame, lastBudgetFrame) = trace.ActiveBudgetFrameSpan();
            long activeFrames = firstBudgetFrame >= 0
                ? Math.Max(0, lastBudgetFrame - firstBudgetFrame + 1)
                : Math.Max(0, frameActiveEnd - frameBefore);
            Record("lockstep", $"{prefix} active window seconds", elapsed, "s");
            Record("lockstep", $"{prefix} active window frames", activeFrames, "");
            Record("lockstep", $"{prefix} drain ms", drainMs, "ms");
            Record("lockstep", $"{prefix} drain probe/log ms", probeDrainMs, "ms");
            Record("lockstep", $"{prefix} allocated KB per frame", allocated / 1024.0 / Math.Max(1, activeFrames), "KB");
            Record("lockstep", $"{prefix} allocated MB per second", allocated / 1048576.0 / Math.Max(1e-9, elapsed), "MB/s");
            Record("lockstep", $"{prefix} process CPU ms per second", cpuMs / Math.Max(1e-9, elapsed), "ms/s");
            Record("lockstep", $"{prefix} gen0 GCs", gen0Delta, "");
            Record("lockstep", $"{prefix} gen2 GCs", gen2Delta, "");

            var budgets = measuredBudgets.Where(b => firstBudgetFrame >= 0
                ? b.Frame >= firstBudgetFrame && b.Frame <= lastBudgetFrame
                : b.Frame > frameBefore && b.Frame <= frameActiveEnd).ToArray();
            if (budgets.Length > 0)
            {
                Record("lockstep", $"{prefix} frame budget frames", budgets.Length, "");
                RecordDist("lockstep", prefix, "frame total", budgets.Select(b => b.TotalMs).Order().ToArray(), "ms");
                RecordDist("lockstep", prefix, "frame step", budgets.Select(b => b.StepMs).Order().ToArray(), "ms");
                RecordDist("lockstep", prefix, "frame input", budgets.Select(b => b.InputMs).Order().ToArray(), "ms");
                RecordDist("lockstep", prefix, "frame write", budgets.Select(b => b.WriteMs).Order().ToArray(), "ms");
                RecordDist("lockstep", prefix, "frame settle", budgets.Select(b => b.SettleMs).Order().ToArray(), "ms");
                Record("lockstep", $"{prefix} frames with spilled pump work", budgets.Count(b => b.Spilled > 0), "");
                Record("lockstep", $"{prefix} frames with unsettled loops", budgets.Count(b => b.Unsettled > 0), "");
                for (int r = 0; r < Enum.GetValues<PlayerUpdateRole>().Length; r++)
                {
                    int role = r;
                    double avg = budgets.Average(b => b.RoleMs[role]);
                    double peak = budgets.Max(b => b.RoleMs[role]);
                    if (peak <= 0) continue;
                    Record("lockstep", $"{prefix} loop {(PlayerUpdateRole)role} ms avg", avg, "ms");
                    Record("lockstep", $"{prefix} loop {(PlayerUpdateRole)role} ms peak", peak, "ms");
                }
            }
        }

        void RecordDistribution(string prefix, string name, double[] sorted, string unit = "ms")
        {
            if (sorted.Length == 0) return;
            RecordDist("lockstep", prefix, name, sorted, unit);
        }

        static void RecordDist(string scenario, string prefix, string name, double[] sorted, string unit)
        {
            if (sorted.Length == 0) return;
            Record(scenario, $"{prefix} {name} p50", LockstepTrace.Percentile(sorted, .50), unit);
            Record(scenario, $"{prefix} {name} p90", LockstepTrace.Percentile(sorted, .90), unit);
            Record(scenario, $"{prefix} {name} p95", LockstepTrace.Percentile(sorted, .95), unit);
            Record(scenario, $"{prefix} {name} p99", LockstepTrace.Percentile(sorted, .99), unit);
            Record(scenario, $"{prefix} {name} p99.9", LockstepTrace.Percentile(sorted, .999), unit);
            Record(scenario, $"{prefix} {name} max", sorted[^1], unit);
        }

        public void Dispose()
        {
            Program.Outgoing = null;
            foreach (var sub in subscriptions) sub.Dispose();
            reading.Dispose();
            loadStop.Dispose();
            wire.Dispose();
        }
    }

    // The planner alone, single-threaded, over the same crowd: one decision pass per AI step (no sends).
    public static async Task Monster_planner()
    {
        var (wire, player, path) = await BusyInstance();
        using var _ = wire;
        var clock = new Stopwatch();
        var cadence = new MonsterAiCadence();
        const int Steps = 2000;
        double now = player.Clock.Elapsed.TotalSeconds;
        for (int i = 0; i < 50; i++) Game.PlanMonsterAi(player, cadence, now += 0.05);   // warm-up
        var surroundBefore = player.Connection.Performance.Read(LatencyPhase.Surround);
        var blockersBefore = player.Connection.Performance.Read(LatencyPhase.BlockerBuild);
        long planAllocated = GC.GetAllocatedBytesForCurrentThread();
        using var self = Process.GetCurrentProcess();
        var cpuBefore = self.TotalProcessorTime;
        clock.Restart();
        int moves = 0;
        for (int i = 0; i < Steps; i++)
        {
            if (i % 14 == 0) { var (x, y) = path[i / 14 % path.Length]; player.Walk.Order(x, y, now); }
            var plan = Game.PlanMonsterAi(player, cadence, now += 0.05);
            moves += plan.Moves.Count;
            // Swings complete at once here: the planner keeps reserving them.
            foreach (var (_, m, action) in plan.Swings) cadence.CompleteSwing(m, action);
        }
        Record("planner", "PlanMonsterAi Ã‚Âµs per step", clock.Elapsed.TotalMilliseconds * 1000 / Steps, "Ã‚Âµs");
        self.Refresh();
        // Less disturbed by other processes on a shared machine than the wall clock.
        Record("planner", "PlanMonsterAi process CPU Ã‚Âµs per step", (self.TotalProcessorTime - cpuBefore).TotalMilliseconds * 1000 / Steps, "Ã‚Âµs");
        Record("planner", "PlanMonsterAi allocated KB per step", (GC.GetAllocatedBytesForCurrentThread() - planAllocated) / 1024.0 / Steps, "KB");
        Record("planner", "PlanMonsterAi moves per step", moves / (double)Steps, "");
        // The planner's phases (ConnectionPerformance): the surround's slot search and the blocker snapshot.
        Record("planner", "MonsterSurround.Assign Ã‚Âµs per step",
            (player.Connection.Performance.Read(LatencyPhase.Surround).TotalMilliseconds - surroundBefore.TotalMilliseconds) * 1000 / Steps, "Ã‚Âµs");
        Record("planner", "blocker frame Ã‚Âµs per step",
            (player.Connection.Performance.Read(LatencyPhase.BlockerBuild).TotalMilliseconds - blockersBefore.TotalMilliseconds) * 1000 / Steps, "Ã‚Âµs");
        player.Closed = true;
    }

    // S4 multi-skill kit benchmark: 60 chasing + 140 idle ordinary >5-skill varieties, measuring both spawn cost
    // (H4 cached GrantedSkill templates) and PlanMonsterAi hot-path CPU/allocations (H1-H3).
    public static async Task Multi_skill_kits()
    {
        _ = ConsoleLog.Value;
        using var wire = new Wire();
        const string id = "1_1_2";
        const int Crowd = 60, Idle = 140, Steps = 2000;
        ushort hash = AreaTransitionCatalog.HashOf(id)!.Value;
        var layout = AreaLayouts.For(hash, 1);
        var player = Player(layout, 1, wire);

        // Deterministically pick up to 16 supported non-boss, non-emerge ordinary varieties whose uncapped kit has > 5 skills.
        var kinds = new List<MonsterCatalog.Variety>();
        foreach (var v in Game.Monsters.All)
        {
            if (!v.Supported || v.BossHealthBar || BossKits.IsCampaignBoss(v) || MonsterControllers.For(v) is not null) continue;
            if (v.GrantedEffects is not { Count: > 5 }) continue;
            if (Game.Emerges.Kind(v, MonsterRarity.Normal) != EmergeKind.None) continue;
            var tpl = MonsterKits.TemplateFor(player, v, 70);
            if (tpl.BaseKit.Count <= 5) continue;
            kinds.Add(v);
            if (kinds.Count >= 16) break;
        }
        if (kinds.Count == 0) throw new InvalidOperationException("no >5-skill ordinary monster kinds found for kits bench");

        var random = new Random(7);
        var (px, py) = (layout.SpawnX, layout.SpawnY);
        var spawnPoints = new List<(int X, int Y)>(Crowd + Idle);
        for (int attempt = 0; spawnPoints.Count < Crowd + Idle && attempt < (Crowd + Idle) * 50; attempt++)
        {
            int spread = spawnPoints.Count < Crowd ? 40 : 400;
            int x = px + random.Next(-spread, spread + 1), y = py + random.Next(-spread, spread + 1);
            if (spawnPoints.Count >= Crowd && Math.Max(Math.Abs(x - px), Math.Abs(y - py)) < 150) continue;
            if (!layout.WalkableFor(x, y, 2)) continue;
            spawnPoints.Add((x, y));
        }

        // Measure spawning 200 uncapped multi-skill monsters (templates already warmed above).
        long spawnAllocBefore = Allocated();
        var spawnClock = Stopwatch.StartNew();
        for (int i = 0; i < spawnPoints.Count; i++)
        {
            var (x, y) = spawnPoints[i];
            await Game.SpawnMonster(player, kinds[i % kinds.Count], 70, MonsterRarity.Normal, x, y, log: false);
        }
        double spawnMs = spawnClock.Elapsed.TotalMilliseconds;
        double spawnMb = (Allocated() - spawnAllocBefore) / 1048576.0;

        int totalKitSkills = 0, maxKitSkills = 0;
        foreach (var m in player.Area.Monsters.Values)
        {
            totalKitSkills += m.Kit.Count;
            if (m.Kit.Count > maxKitSkills) maxKitSkills = m.Kit.Count;
        }
        Record("kits", "monsters", player.Area.Monsters.Count, "");
        Record("kits", "kinds", kinds.Count, "");
        Record("kits", "avg kit skills", player.Area.Monsters.Count > 0 ? totalKitSkills / (double)player.Area.Monsters.Count : 0, "");
        Record("kits", "max kit skills", maxKitSkills, "");
        Record("kits", "spawn 200 monsters ms", spawnMs, "ms");
        Record("kits", "spawn 200 monsters MB", spawnMb, "MB");

        var path = new[] { (px + 12, py), (px, py + 12), (px - 12, py), (px, py - 12) }
            .Where(p => layout.WalkableFor(p.Item1, p.Item2, 0)).DefaultIfEmpty((px, py)).ToArray();

        var cadence = new MonsterAiCadence();
        double now = player.Clock.Elapsed.TotalSeconds;
        for (int i = 0; i < 50; i++) Game.PlanMonsterAi(player, cadence, now += 0.05);
        long planAllocated = GC.GetAllocatedBytesForCurrentThread();
        using var self = Process.GetCurrentProcess();
        var cpuBefore = self.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < Steps; i++)
        {
            if (i % 14 == 0) { var (x, y) = path[i / 14 % path.Length]; player.Walk.Order(x, y, now); }
            var plan = Game.PlanMonsterAi(player, cadence, now += 0.05);
            foreach (var (_, m, action) in plan.Swings) cadence.CompleteSwing(m, action);
        }
        Record("kits", "PlanMonsterAi us per step", clock.Elapsed.TotalMilliseconds * 1000 / Steps, "us");
        self.Refresh();
        Record("kits", "PlanMonsterAi process CPU us per step", (self.TotalProcessorTime - cpuBefore).TotalMilliseconds * 1000 / Steps, "us");
        Record("kits", "PlanMonsterAi allocated KB per step", (GC.GetAllocatedBytesForCurrentThread() - planAllocated) / 1024.0 / Steps, "KB");
        Record("kits", "aggro monsters", player.Area.Monsters.Values.Count(m => m.Aggro), "");
        player.Closed = true;
    }

    // One Ice Nova (level 20, in a body armour socket) on N monsters inside its radius: the real AreaSkillHit with every
    // packet encrypted and sent, at 100, 300 and 500 monsters, and the per-call cost of the inputs its loop reads.
    // The monsters keep a huge life pool, so the sweeps measure hits (no deaths, loot or experience).
    // One player's full stat build (CharacterPlayerStats) in a loop for Game_PERF_SECONDS (default 20), after a warm-up:
    // its cost per call and allocation, steady enough to sample with dotnet-stack while it runs.
    public static void Player_stat_builds()
    {
        _ = ConsoleLog.Value;
        using var wire = new Wire();
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf("1_1_2")!.Value, 1);
        var player = Player(layout, 1, wire);
        for (int i = 0; i < 300; i++) Game.CharacterPlayerStats(player);
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_SECONDS"), out var s) ? s : 20;
        Out.WriteLine($"stats: looping, pid {Environment.ProcessId}");
        long a0 = Allocated();
        int calls = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds) { Game.CharacterPlayerStats(player); calls++; }
        Record("stats", "CharacterPlayerStats us per call", clock.Elapsed.TotalMilliseconds * 1000 / calls, "us");
        Record("stats", "CharacterPlayerStats KB per call", (Allocated() - a0) / 1024.0 / calls, "KB");
        player.Closed = true;
    }

    // One player's skill list (PlayerSkills: every gem's record, as the stats phase asks for it after a change) in two
    // stages of Game_PERF_SECONDS (default 10) each, after a warm-up: "rebuild" drops the list before every call (a full
    // build: what a changed stat costs), "life" moves the current life by one Life point between calls at three
    // quarters of the maximum (what a degeneration, regeneration or leech tick does without crossing full or low life). Each reports the time and allocation per call and the share of calls
    // that built the list again (a kept list is the cache's hit). Game_PERF_CHARACTER's build is the point: a plain
    // character has few skills.
    public static void Player_skill_builds()
    {
        _ = ConsoleLog.Value;
        using var wire = new Wire();
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf("1_1_2")!.Value, 1);
        var player = Player(layout, 1, wire);
        for (int i = 0; i < 20; i++) { player.PlayerSkillsCache = null; Game.PlayerSkills(player); }
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_SECONDS"), out var s) ? s : 10;
        Out.WriteLine($"skills: {Game.PlayerSkills(player).Count} skills, looping, pid {Environment.ProcessId}");
        uint top = Math.Max(2, player.PlayerLife);
        // Three quarters of the life: clear of low life (50%) and of a full-life threshold mastery (90%).
        uint below = Math.Max(1, top / 2 + top / 4);
        foreach (string stage in new[] { "rebuild", "life" })
        {
            long a0 = Allocated();
            int calls = 0, builds = 0;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                if (stage == "rebuild") player.PlayerSkillsCache = null;
                else player.PlayerLife = calls % 2 == 0 ? below - 1 : below;
                var before = player.PlayerSkillsCache;
                Game.PlayerSkills(player);
                if (!ReferenceEquals(before, player.PlayerSkillsCache)) builds++;
                calls++;
            }
            Record("skills", $"{stage}: PlayerSkills us per call", clock.Elapsed.TotalMilliseconds * 1000 / calls, "us");
            Record("skills", $"{stage}: PlayerSkills KB per call", (Allocated() - a0) / 1024.0 / calls, "KB");
            Record("skills", $"{stage}: calls that built the list again", builds * 100.0 / calls, "%");
        }
        player.PlayerLife = top;
        player.Closed = true;
    }

    // The area's clock for Many_skill_fight: the scenario sets each frame's time, so every run is the same fight.
    sealed class FixedClock : IPlayerUpdateSchedule
    {
        public double Time = 1;
        public double Now(Player player) => Time;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.Delay(Timeout.Infinite, stopping);
    }

    // A character with over 20 skills (a six-linked Smite with Unholy Trinity, auras, Vaal and movement gems, all level 20) in
    // 400 frames of a fight on a fixed clock: Smite hits twice every 100 frames, physical then lightning, so the support's
    // resonance stats change in most frames, and a stat source flips every 37. Each frame's Stats phase (StepPlayerStats)
    // is timed and its publish awaited, so the counts repeat exactly: how often the skill list was built again, and the
    // skill messages sent (0x1b4 a skill's changed stats, 0x2bc a whole list). Then the list alone, built 200 times.
    public static async Task Many_skill_fight()
    {
        _ = ConsoleLog.Value;
        const int Frames = 400, Warm = 10;
        var clock = new FixedClock();
        using var wire = new Wire();
        var p = Player(new(1, "PerfFight", 1000, 1000, 100, 100, null, []), 4981, wire);
        p.Character.Experience = CharacterStats.ExperienceFor(94);
        p.LeagueModule = new(new League("perffight", "Standard", false, false), new HashSet<string>(["Game"]));
        p.PlayerLife = p.PlayerMana = 10000;
        p.Pools = new(94, 10000, 10000, 2, 0, Strength: 1000, Intelligence: 1000, Dexterity: 1000);
        p.Clock.Start();
        p.Walk.Teleport(100, 100, clock.Time);
        var inventories = Game.ItemsOf(p);
        bool flipped = false;
        // The gems' requirements waived, every hit lands for the same damage, and one source that flips.
        using var exemptions = GameEvents.RequirementExemptions.Add("Game", player =>
            ReferenceEquals(player, p) ? [.. inventories.EquipmentSnapshot().Select(e => e.Item.Id)] : []);
        using var sources = GameEvents.PlayerStatSources.Add("Game", (player, before) =>
        {
            if (!ReferenceEquals(p, player)) return before;
            var result = new Dictionary<uint, int>(before) { [Stat.GlobalAlwaysHit] = 1, [Stat.GlobalCannotCrit] = 1 };
            if (flipped) result[Stat.GainAFrenzyChargeEveryXSecondsWhileMoving] = 3;
            return result;
        });
        var element = DamageType.Physical;
        using var damage = GameEvents.OutgoingDamage.Add("Game", (owner, _, _, rolled) =>
            ReferenceEquals(owner, p) ? DamagePacket.Of(element, 100, 100) : rolled);
        ItemSocket Socket(string name)
        {
            var gem = Program.Items.FindGem(name) ?? throw new InvalidOperationException("no gem " + name);
            return new(SocketColour.White, ItemCatalog.Create(gem.Type, random: new Random(478)) with
                { GemVariant = gem.Variant.Index, GemExperience = Program.Items.Gem(gem.Type)!.ExperienceFor(20) });
        }
        foreach (var (slot, item, linked, gems) in new (byte, string, bool, string[])[]
        {
            (PlayerInventories.Weapon1, "Rusted Sword", true, ["Leap Slam", "Faster Attacks Support", "Lifetap Support"]),
            (PlayerInventories.Offhand1, "Rusted Sword", false, ["Vaal Grace", "Determination", "Anger"]),
            (PlayerInventories.BodyArmour, "Plate Vest", true, ["Smite", "Unholy Trinity Support", "Multistrike Support",
                "Elemental Damage with Attacks Support", "Added Lightning Damage Support", "Fortify Support"]),
            (PlayerInventories.Helmet, "Iron Hat", false, ["Vaal Haste", "Vaal Arc", "Vaal Fireball", "Vitality"]),
            (PlayerInventories.Gloves, "Iron Gauntlets", false, ["Vaal Molten Shell", "Flame Dash", "Frostblink", "Dash"]),
            (PlayerInventories.Boots, "Iron Greaves", false, ["Vaal Cold Snap", "Clarity", "Herald of Thunder", "Purity of Elements"]),
        })
            inventories.Add(slot, 0, 0, ItemCatalog.Create(Program.Items.Find(item) ?? throw new InvalidOperationException("no " + item),
                random: new Random(340 + slot)) with
            {
                Sockets = [.. gems.Select(Socket)],
                Links = linked ? [(byte)gems.Length] : [.. Enumerable.Repeat((byte)1, gems.Length)],
            });
        var updates = new PlayerUpdatesState(Game.CombatLifetime!, clock);
        p.PlayerUpdatesState = updates;
        if (!p.PlayerUpdatesWorker.TryStart(p, updates.Rules, null, updates, out updates.Generation))
            throw new InvalidOperationException("the player's updates did not start");
        Game.AreaUpdateContext.Value = updates;
        var session = new Game.ProjectileSession(p);
        p.ProjectileRuntimeState = session;
        session.AdvanceTo(ProjectileRuntime.Time(clock.Time));
        for (uint i = 0; i < 28; i++)
            p.Area.Monsters.Add(0x8000100 + i, new SpawnedMonster("fight" + i, new(104 + (int)i % 4, 100 + (int)i / 4, 0), 0, 0, 10_000_000));
        var smite = Game.GemSkillEffects(p).Single(g => Program.Skills.EffectId(g.Effect) == "Smite");
        var first = Game.PlayerSkills(p);
        if (first.Count < 20 || Game.SupportedSkill(p, smite.Id).Stats.GetValueOrDefault(Stat.GainUnholyResonanceOfMajorityDamageOnHitFor2Seconds) <= 0)
            throw new InvalidOperationException($"the fight's character has {first.Count} skills, or Smite without Unholy Trinity");
        Game.RecordPlayerSkills(p, first);
        p.ClientSkillIds = [.. first.Select(s => s.Id)];
        Out.WriteLine($"fight: {first.Count} skills, pid {Environment.ProcessId}");

        // The frame's publish runs as the player's and the next frame skips its own while one is in flight: awaited, so
        // every frame publishes. No accessor exists for it outside the module.
        var flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        object table = typeof(Game).GetField("FrameStatsOf", flags)!.GetValue(null)!;
        object?[] found = [p, null];
        FieldInfo? publishing = null;
        int lists = 0, deltas = 0, resonant = 0, builds = 0;
        long sent = 0;
        Program.Outgoing = (player, packet) =>
        {
            if (!ReferenceEquals(p, player) || packet.Length < 2) return;
            int op = packet[0] * 256 + packet[1];
            if (op == 0x2bc) Interlocked.Increment(ref lists);
            else if (op == 0x1b4) Interlocked.Increment(ref deltas);
            else return;
            Interlocked.Add(ref sent, packet.Length);
        };
        try
        {
            double ms = 0;
            long allocated = 0;
            for (int frame = 0; frame < Frames; frame++)
            {
                clock.Time = 1 + (frame + 1) * .033;
                using (Game.ProjectileMutation(p, advance: false)) session.AdvanceTo(ProjectileRuntime.Time(clock.Time));
                if (frame % 100 is 3 or 19)
                {
                    element = frame % 100 == 3 ? DamageType.Physical : DamageType.Lightning;
                    using (Game.ProjectileMutation(p, advance: false))
                        Game.ReleaseSmite(p, session, smite.Id, smite, (100, 100), (104, 100), 0x8000100, new SkillCriticalRoll(0), 0, 0, default);
                    // The hit's sends (its aura asks for the stats' publication) reach this frame's Stats phase, not a later one.
                    var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    session.Enqueue(() => { drained.SetResult(); return Task.CompletedTask; });
                    await drained.Task;
                }
                if (frame % 37 == 30)
                {
                    flipped = !flipped;
                    Game.MarkPlayerStats(p, PlayerStatStep.Sources);
                }
                p.Area.Step(frame + 1, clock.Time);
                var before = p.PlayerSkillsCache;
                long a0 = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp();
                Game.StepPlayerStats(p);
                double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - a0;
                if (publishing is null)
                {
                    if (!(bool)table.GetType().GetMethod("TryGetValue")!.Invoke(table, found)!) throw new InvalidOperationException("no frame stats");
                    publishing = found[1]!.GetType().GetField("Publishing", flags)!;
                }
                await (Task)publishing.GetValue(found[1])!;
                var values = Game.PlayerStatValues(p);
                if (values.GetValueOrDefault(Stat.PhysicalUnholyResonance) + values.GetValueOrDefault(Stat.LightningUnholyResonance) != 0) resonant++;
                if (frame < Warm) continue;
                if (!ReferenceEquals(before, p.PlayerSkillsCache)) builds++;
                ms += took;
                allocated += bytes;
            }
            if (resonant == 0) throw new InvalidOperationException("Smite's hits built no resonance");
            int measured = Frames - Warm;
            Record("fight", "Stats phase us per frame", ms * 1000 / measured, "us");
            Record("fight", "Stats phase KB per frame", allocated / 1024.0 / measured, "KB");
            Record("fight", $"skill list builds in {measured} frames", builds, "");
            Record("fight", $"whole skill lists sent in {Frames} frames", lists, "");
            Record("fight", $"skill stat updates sent in {Frames} frames", deltas, "");
            Record("fight", $"skill messages KB in {Frames} frames", sent / 1024.0, "KB");

            const int Calls = 200;
            for (int i = 0; i < 20; i++) { p.PlayerSkillsCache = null; Game.PlayerSkills(p); }
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            var listClock = Stopwatch.StartNew();
            for (int i = 0; i < Calls; i++) { p.PlayerSkillsCache = null; Game.PlayerSkills(p); }
            Record("fight", "its skill list: PlayerSkills us per call", listClock.Elapsed.TotalMilliseconds * 1000 / Calls, "us");
            Record("fight", "its skill list: PlayerSkills KB per call", (GC.GetAllocatedBytesForCurrentThread() - b0) / 1024.0 / Calls, "KB");
        }
        finally
        {
            Program.Outgoing = null;
            p.Closed = true;
            session.Invalidate();
            await session.OutputCompleted;
            p.PlayerUpdatesWorker.Complete(updates.Rules, null, updates, updates.Generation);
            p.RetirePlayerUpdates();
            Game.AreaUpdateContext.Value = null;
        }
    }

    // One player's stat builds (CharacterPlayerStats) for Game_PERF_SECONDS (default 10) per stage while the maximum pools
    // move by one between calls, as a post-cache buff (charges, fortification, a tincture) or the previous rebuild's own
    // result moves them: "steady" keeps them, "pools" flips life, mana and energy shield, "attributes" flips strength,
    // dexterity and intelligence. Plain gear (a Simple Robe) reads none of them, so every rebuild past the first is
    // wasted (#1959). Reports the time per call and the share of calls that rebuilt the sources sum.
    public static void Poolflips_stat_builds()
    {
        _ = ConsoleLog.Value;
        using var wire = new Wire();
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf("1_1_2")!.Value, 1);
        var player = Player(layout, 1, wire);
        var items = Game.ItemsFor(player);
        var robe = items.Find("Simple Robe") ?? throw new InvalidOperationException("no Simple Robe");
        var inventories = Game.ItemsOf(player);
        inventories.Put(PlayerInventories.BodyArmour, new InventoryItem(inventories.NewItemId(), 0, 0, ItemCatalog.Create(robe)));
        for (int i = 0; i < 300; i++) Game.CharacterPlayerStats(player);
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("Game_PERF_SECONDS"), out var s) ? s : 10;
        Out.WriteLine($"poolflips: looping, pid {Environment.ProcessId}");
        foreach (string stage in new[] { "steady", "pools", "attributes" })
        {
            int calls = 0, builds = 0;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                var p = player.Pools;
                int d = calls % 2 == 0 ? 1 : -1;
                if (stage == "pools") player.Pools = p with { Life = (uint)(p.Life + d), Mana = (uint)(p.Mana + d), EnergyShield = (uint)(p.EnergyShield + d) };
                else if (stage == "attributes") player.Pools = p with { Strength = p.Strength + d, Dexterity = p.Dexterity + d, Intelligence = p.Intelligence + d };
                var before = player.StatSourcesCache;
                Game.CharacterPlayerStats(player);
                if (!ReferenceEquals(before, player.StatSourcesCache)) builds++;
                calls++;
            }
            Record("poolflips", $"{stage}: CharacterPlayerStats us per call", clock.Elapsed.TotalMilliseconds * 1000 / calls, "us");
            Record("poolflips", $"{stage}: calls that rebuilt the sources", builds * 100.0 / calls, "%");
        }
        player.Closed = true;
    }

    // One player's stat builds while one input flips at a time: poison stacks on and off in the
    // poison stage (never moving), and moving on and off in the moving stage (never poisoned).
    // Splitting the two apart is the point: the old shape flipped both together, so a fix for one
    // input could not show -- its misses hid behind the other's. One CharacterPlayerStats call per
    // build, as a frame's Sources step would run it: StepPlayerStats cannot be driven per call from
    // here (it needs the area's frames, which would take the graph over and stop
    // CharacterPlayerStats rebuilding). The sources sum's cache is what is measured: a rebuild
    // replaces StatSourcesCache, a hit keeps it, so its identity counts the rebuilds (no counter
    // for them exists in the materials). Run before and after the fixes: the misses should fall
    // from one per flip to near zero in the stage the fix covers. Plain gear only (this robe, or
    // Game_PERF_CHARACTER's): no conditional stat may read either input, or the flip must rebuild
    // by design. The key's own view of both inputs is read back on every rebuild, so a flip that
    // never reached the key shows up in the counts instead of silently measuring nothing.
    // Game_PERF_STATFLIPS_STAGE picks the stages: poison, moving, or both (default).
    public static void Statflips_stat_builds()
    {
        _ = ConsoleLog.Value;
        using var wire = new Wire();
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf("1_1_2")!.Value, 1);
        var player = Player(layout, 1, wire);
        if (Environment.GetEnvironmentVariable("Game_PERF_CHARACTER") is not { Length: > 0 })
        {
            // One plain item, so the sources sum has something to fold and a miss costs more than a hit;
            // a bare robe carries no conditional stat, so neither flipped input is read by the build.
            var items = Game.ItemsFor(player);
            var robe = items.Find("Simple Robe") ?? throw new InvalidOperationException("no Simple Robe");
            var inventories = Game.ItemsOf(player);
            inventories.Put(PlayerInventories.BodyArmour, new InventoryItem(inventories.NewItemId(), 0, 0,
                ItemCatalog.Create(robe)));
        }
        for (int i = 0; i < 300; i++) Game.CharacterPlayerStats(player);
        int cycles = int.TryParse(Environment.GetEnvironmentVariable("Game_PERF_CYCLES"), out int c) ? c : 10;
        cycles = Math.Max(cycles, 1);
        string stage = Environment.GetEnvironmentVariable("Game_PERF_STATFLIPS_STAGE") ?? "both";
        const int BuildsPerPhase = 200;
        const double PoisonSeconds = 1.0;
        Out.WriteLine($"statflips: looping, pid {Environment.ProcessId}");
        using var self = Process.GetCurrentProcess();

        bool WaitUntil(Func<bool> done)
        {
            var deadline = Stopwatch.StartNew();
            while (!done())
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(10)) return false;
                Thread.Sleep(10);
            }
            return true;
        }

        // One stage: one input flips, the other stays put for the whole stage. The live inputs
        // before the stage's first measured build, so it is not counted as a flip. The miss
        // reasons are counted per stage (the Difference of the two keys on a rebuild), so each
        // stage names the input its own misses come from.
        void RunStage(string name, bool poisonStage)
        {
            long allocatedBefore = Allocated();
            var cpuBefore = self.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            long builds = 0, misses = 0, flipBuilds = 0, flipMisses = 0, steadyMisses = 0;
            var missReasons = new Dictionary<string, int>();
            double flipMs = 0, steadyMs = 0;
            long poisonedBuilds = 0, movingBuilds = 0, stillBuilds = 0;
            long noMovingFlagBuilds = 0, keyPoisonDisagrees = 0, keyMovingDisagrees = 0;
            long poisonAppliesFailed = 0, poisonExpiriesMissed = 0, movingStopsMissed = 0;
            int lastPoison = player.IncomingAilments.PoisonStacks(Game.AreaTime(player));
            bool lastWalking = player.Walk.Moving(Game.AreaTime(player));

            // One build: the snapshot, and whether the sources sum was rebuilt for it.
            void Build()
            {
                double now = Game.AreaTime(player);
                int poison = player.IncomingAilments.PoisonStacks(now);
                bool walking = player.Walk.Moving(now);
                bool flip = poison != lastPoison || walking != lastWalking;
                (lastPoison, lastWalking) = (poison, walking);
                var before = player.StatSourcesCache;
                long started = Stopwatch.GetTimestamp();
                Game.CharacterPlayerStats(player);
                double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var cached = player.StatSourcesCache;
                bool miss = !ReferenceEquals(before, cached);
                builds++;
                if (flip)
                {
                    flipBuilds++;
                    flipMs += took;
                    if (miss) flipMisses++;
                }
                else
                {
                    steadyMs += took;
                    if (miss) steadyMisses++;
                }
                if (miss) misses++;
                if (miss && before is not null && cached is not null)
                {
                    string why = (flip ? "flip: " : "steady: ") + before.Key.Difference(cached.Key);
                    missReasons[why] = missReasons.GetValueOrDefault(why) + 1;
                }
                if (poison > 0) poisonedBuilds++;
                if (walking) movingBuilds++; else stillBuilds++;
                // On a rebuild the stored key is fresh: check it saw the same inputs this build did.
                // On a hit it is the old build's key, stale by design, so there is nothing to check.
                if (miss && cached is not null)
                {
                    if (cached.Key.PoisonStacks != poison) keyPoisonDisagrees++;
                    if (cached.Key.Flags is null) noMovingFlagBuilds++;
                    else if (!(cached.Key.Flags is Game.ReadFlags kept ? kept.TryGetValueUnrecorded("_while_moving", out bool keyMoving) : cached.Key.Flags.TryGetValue("_while_moving", out keyMoving))) noMovingFlagBuilds++;
                    else if (keyMoving != walking) keyMovingDisagrees++;
                }
            }

            // The walk targets, as the busy instance's path: 12 away from the spawn, walkable ones only.
            var (px, py) = (layout.SpawnX, layout.SpawnY);
            var steps = new[] { (px + 12, py), (px, py + 12), (px - 12, py), (px, py - 12) }
                .Where(p => layout.WalkableFor(p.Item1, p.Item2, 0)).DefaultIfEmpty((px, py)).ToArray();
            for (int cycle = 0; cycle < cycles; cycle++)
            {
                double now = Game.AreaTime(player);
                if (poisonStage)
                {
                    // Poison on, standing still: one poison that expires, and no walk order.
                    if (!player.IncomingAilments.ApplyPoison(now, 200.0, PoisonSeconds)) poisonAppliesFailed++;
                    for (int i = 0; i < BuildsPerPhase; i++) Build();
                    // Poison off: wait for the poison to expire, then build.
                    if (!WaitUntil(() => player.IncomingAilments.PoisonStacks(Game.AreaTime(player)) == 0)) poisonExpiriesMissed++;
                    for (int i = 0; i < BuildsPerPhase; i++) Build();
                }
                else
                {
                    // Moving on, never poisoned: a walk to the cycle's point.
                    var (tx, ty) = steps[cycle % steps.Length];
                    player.Walk.Order(tx, ty, now);
                    for (int i = 0; i < BuildsPerPhase; i++) Build();
                    // Moving off: wait for the walk to arrive, then build.
                    if (!WaitUntil(() => !player.Walk.Moving(Game.AreaTime(player)))) movingStopsMissed++;
                    for (int i = 0; i < BuildsPerPhase; i++) Build();
                }
            }
            double seconds = clock.Elapsed.TotalSeconds;
            self.Refresh();
            string scenario = "statflips-" + name;
            Record(scenario, "builds", builds, "");
            Record(scenario, "builds per second", builds / seconds, "/s");
            foreach (var (why, n) in missReasons.OrderByDescending(p => p.Value))
                Record(scenario, "miss reason " + why, n, "");
            Record(scenario, "cache misses", misses, "");
            Record(scenario, "cache misses per 1000 builds", misses * 1000.0 / builds, "");
            Record(scenario, "flip builds", flipBuilds, "");
            Record(scenario, "misses on flip builds", flipMisses, "");
            Record(scenario, "misses on steady builds", steadyMisses, "");
            Record(scenario, "CharacterPlayerStats us per call", (flipMs + steadyMs) * 1000 / builds, "us");
            Record(scenario, "us per call on flip builds", flipBuilds == 0 ? 0 : flipMs * 1000 / flipBuilds, "us");
            Record(scenario, "us per call on steady builds", builds - flipBuilds == 0 ? 0 : steadyMs * 1000 / (builds - flipBuilds), "us");
            Record(scenario, "allocated KB per call", (Allocated() - allocatedBefore) / 1024.0 / builds, "KB");
            Record(scenario, "scenario CPU ms", (self.TotalProcessorTime - cpuBefore).TotalMilliseconds, "ms");
            Record(scenario, "scenario allocated MB", (Allocated() - allocatedBefore) / 1048576.0, "MB");
            Record(scenario, "builds with poison", poisonedBuilds, "");
            Record(scenario, "builds moving", movingBuilds, "");
            Record(scenario, "builds standing still", stillBuilds, "");
            Record(scenario, "rebuilds with no _while_moving flag in the key", noMovingFlagBuilds, "");
            Record(scenario, "rebuilds where the key poison disagrees with the live poison", keyPoisonDisagrees, "");
            Record(scenario, "rebuilds where the key moving disagrees with the live moving", keyMovingDisagrees, "");
            Record(scenario, "poison applies failed", poisonAppliesFailed, "");
            Record(scenario, "poison expiries missed (10 s deadline)", poisonExpiriesMissed, "");
            Record(scenario, "moving stops missed (10 s deadline)", movingStopsMissed, "");
        }

        if (stage is "both" or "poison") RunStage("poison", poisonStage: true);
        if (stage is "both" or "moving") RunStage("moving", poisonStage: false);
        player.Closed = true;
    }

    public static async Task Area_sweep()
    {
        _ = ConsoleLog.Value;
        using var wire = new Wire();
        const string id = "1_1_2";
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf(id)!.Value, 1);
        var player = Player(layout, 1, wire);
        var items = Game.ItemsFor(player);
        var (gemType, variant) = items.FindGem("Ice Nova") ?? throw new InvalidOperationException("no Ice Nova gem");
        var gem = Game.ItemsFor(player).Gem(gemType)!;
        var created = ItemCatalog.Create(gemType) with { GemExperience = gem.ExperienceFor(20), GemVariant = variant.Index };
        var robe = items.Find("Simple Robe") ?? throw new InvalidOperationException("no Simple Robe");
        var inventories = Game.ItemsOf(player);
        inventories.Put(PlayerInventories.BodyArmour, new InventoryItem(inventories.NewItemId(), 0, 0,
            ItemCatalog.Create(robe) with { Sockets = [new ItemSocket(SocketColour.Blue, created)] }));
        // Meet level 20 Ice Nova's requirements natively so CharacterPlayerStats / SupportedSkill / SupportedHit stay on normal gameplay paths.
        var (reqLevel, _, _, reqInt) = Game.SocketedGemRequirements(player, created, Game.AttributeRequirementsPct(player));
        var passives = Game.PassivesFor(player);
        int needInt = reqInt - player.Pools.Intelligence;
        foreach (string nodeId in (string[])["savant878", "savant903", "savant937", "savant954", "intelligence879", "intelligence880", "intelligence881"])
        {
            if (needInt <= 0) break;
            if (passives.FindById(nodeId) is { } node && !player.Character.Passives.Contains(node.GraphId))
            {
                player.Character.Passives.Add(node.GraphId);
                needInt -= node.Stats.Where(s => s.Key == Stat.BaseIntelligence).Sum(s => s.Value);
            }
        }
        player.Pools = Game.PoolsFor(player, Math.Max(player.Pools.Level, reqLevel)) with { Life = 100_000_000, Mana = 1000 };
        player.PlayerLife = player.Pools.Life;
        player.PlayerMana = 1000;
        var nova = Game.GemSkillEffects(player).First(g => g.Name.Contains("Ice Nova"));
        var supported = Game.SupportedSkill(player, nova.Id);
        if (supported.Effect != nova.Effect || !supported.RequirementsMet)
            throw new InvalidOperationException($"Area_sweep: Ice Nova inactive before sweep (effect={supported.Effect}, expected={nova.Effect}, requirementsMet={supported.RequirementsMet})");
        if (Game.SupportedHit(player, nova.Id).IsZero)
            throw new InvalidOperationException("Area_sweep: SupportedHit produced zero damage before sweep");
        int radius = Game.SkillRadius(player, supported.Stats, spell: true, nova.Effect);
        int spread = Math.Min(15, (int)Math.Floor(radius / Math.Sqrt(2)));
        if (spread <= 0)
            throw new InvalidOperationException($"Area_sweep: Ice Nova resolved radius {radius} is too small");
        var kind = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite") ?? Game.Packs.For(id)!.Scattered
            .SelectMany(p => p.Pack.Entries).Select(e => Game.Monsters.Find(e.Variety.ToString()))
            .OfType<MonsterCatalog.Variety>().First(v => v.Supported && Game.Emerges.Kind(v, MonsterRarity.Normal) == EmergeKind.None);
        var (px, py) = (layout.SpawnX, layout.SpawnY);
        var random = new Random(7);
        const uint MonsterLife = 1_000_000_000;
        foreach (int crowd in (int[])[100, 300, 500])
        {
            while (player.Area.Monsters.Count < crowd)
            {
                // Inside the nova's radius (the aimed point is the player): spawning may push a monster a little out.
                int x = px + random.Next(-12, 13), y = py + random.Next(-12, 13);
                await Game.SpawnMonster(player, kind, 5, MonsterRarity.Normal, x, y, log: false);
            }
            // Crowded spawns push each other apart: put every monster back inside the radius (overlapping is fine here).
            double now0 = player.Clock.Elapsed.TotalSeconds;
            foreach (var m in player.Area.Monsters.Values)
                m.Walk.Teleport(px + random.Next(-spread, spread + 1), py + random.Next(-spread, spread + 1), now0);
            const int Sweeps = 6;
            var times = new List<double>();
            long allocated = 0, sent = 0;
            for (int i = 0; i < Sweeps; i++)
            {
                foreach (var m in player.Area.Monsters.Values) { m.Life = MonsterLife; m.FlinchUntil = 0; }
                long a0 = Allocated(), s0 = Interlocked.Read(ref wire.Received);
                var clock = Stopwatch.StartNew();
                await Game.AreaSkillHit(player, nova.Id, nova, (px, py), (px, py), immediate: true);
                times.Add(clock.Elapsed.TotalMilliseconds);
                if (i > 0) { allocated += Allocated() - a0; sent += Interlocked.Read(ref wire.Received) - s0; }
                int damaged = 0, dead = 0;
                foreach (var m in player.Area.Monsters.Values)
                {
                    if (m.Dead || m.Life == 0) dead++;
                    else if (m.Life < MonsterLife) damaged++;
                }
                if (dead > 0)
                    throw new InvalidOperationException($"Area_sweep: killed {dead}/{crowd} monsters on sweep {i}");
                if (damaged != crowd)
                    throw new InvalidOperationException($"Area_sweep: damaged {damaged}/{crowd} monsters on sweep {i} (radius={radius})");
            }
            // The first sweep is a fresh process's JIT; the median of the others.
            var warm = times.Skip(1).Order().ToList();
            Record("sweep", $"{crowd} monsters: first sweep ms", times[0], "ms");
            Record("sweep", $"{crowd} monsters: sweep ms (median)", warm[warm.Count / 2], "ms");
            Record("sweep", $"{crowd} monsters: allocated MB per sweep", allocated / 1048576.0 / (Sweeps - 1), "MB");
        }
        // The loop's inputs, one call each, as the sweep reads them per victim or per sweep.
        void Time(string name, Action call, int n = 2000)
        {
            for (int i = 0; i < 50; i++) call();
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < n; i++) call();
            Record("sweep", $"{name} µs per call", clock.Elapsed.TotalMilliseconds * 1000 / n, "µs");
            Record("sweep", $"{name} KB per call", (GC.GetAllocatedBytesForCurrentThread() - a0) / 1024.0 / n, "KB");
        }
        var first = player.Area.Monsters.First();
        var playerStats = Game.CharacterPlayerStats(player);
        supported = Game.SupportedSkill(player, nova.Id);
        if (supported.Effect != nova.Effect || !supported.RequirementsMet)
            throw new InvalidOperationException($"Area_sweep: Ice Nova inactive after sweeps (effect={supported.Effect}, expected={nova.Effect}, requirementsMet={supported.RequirementsMet})");
        var skillStats = supported.Stats;
        var hit = Game.SupportedHit(player, nova.Id);
        if (hit.IsZero)
            throw new InvalidOperationException("Area_sweep: SupportedHit produced zero damage after sweeps");
        var pen = Penetration.Of(playerStats, Program.Stats, attack: false, skillStats, null);
        var mods = Game.HitResistMods(playerStats, skillStats);
        Time("CharacterPlayerStats", () => Game.CharacterPlayerStats(player), 200);
        Time("SupportedHit", () => Game.SupportedHit(player, nova.Id), 200);
        Time("SupportedCriticalChance", () => Game.SupportedCriticalChance(player, nova.Id), 200);
        Time("SupportedCriticalMultiplier", () => Game.SupportedCriticalMultiplier(player, nova.Id), 200);
        Time("roll + mitigation (MonsterDamage)", () => Game.MonsterDamage(first.Value,
            hit.Roll(Random.Shared), false, attack: false, mods, pen, out _, false));
        Time("LifeUpdate packet", () => InstanceProtocol.LifeUpdate(first.Key, 5));
        Time("ChargesOnHit", () => Game.ChargesOnHit(player, first.Value, false, true, nova.Effect, nova.Level, nova.Quality), 200);
        var leech = Game.HitLeechSources(playerStats, false, skillStats, null);
        var rolledHit = hit.Roll(Random.Shared);
        Time("LeechOnHitLocked", () => Game.LeechOnHitLocked(player, first.Value, rolledHit, 10, leech), 200);
        Time("ApplyMonsterHitLocked", () => Game.ApplyMonsterHitLocked(player, first.Value, 1, null, null), 200);
        Time("HitRollsFor + WithOutgoingDamage", () => GameEvents.WithOutgoingDamage(player, playerStats, first.Value,
            (Game.HitRollsFor(playerStats) with { DamageMorePct = 0 }).RollOutgoingHit(hit, Random.Shared)), 200);
        Time("NotifyMonsterHit (sends)", () => Game.NotifyMonsterHit(player, first.Key, first.Value,
            new(1_000_000, false), 1, "bench", log: true).GetAwaiter().GetResult(), 200);
        player.Closed = true;
    }
}

// The runtime's GC AllocationTick events (about one per 100 KB allocated), summed by type: where a scenario's allocation goes.
sealed class AllocationSampler : System.Diagnostics.Tracing.EventListener
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> bytes = new();

    protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)0x1);
    }

    protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
    {
        if (e.EventName is not "GCAllocationTick_V4" and not "GCAllocationTick_V3" || e.Payload is null) return;
        int type = e.PayloadNames!.IndexOf("TypeName"), amount = e.PayloadNames.IndexOf("AllocationAmount64"),
            kind = e.PayloadNames.IndexOf("AllocationKind");
        if (type < 0 || amount < 0) return;
        // A large object (85 KB and more) is collected only with generation 2: the full collections that pause everything.
        string name = (kind >= 0 && Convert.ToInt32(e.Payload[kind]) == 1 ? "LARGE " : "") + (string)e.Payload[type]!;
        bytes.AddOrUpdate(name, Convert.ToInt64(e.Payload[amount]), (_, v) => v + Convert.ToInt64(e.Payload[amount]));
    }

    public IEnumerable<(string Type, double Kb)> Top(int n) =>
        bytes.OrderByDescending(p => p.Value).Take(n).Select(p => (p.Key.Length > 46 ? p.Key[^46..] : p.Key, p.Value / 1024.0));
}

// The Game module's context as the Gateway's module host gives it (ModHost.Context), for the parts of its Load PerfBench runs.
sealed class PerfModuleContext(IModuleLifetime lifetime, ModManifest? manifest = null, string folder = "Modules/Core/Game") : IModuleContext
{
    public ModManifest Manifest { get; } = manifest ?? new("Game", "1.0.0", ModKind.Feature, [], "bin/game.dll");
    public IModuleLifetime Lifetime => lifetime;
    public string Folder => folder;
    public void Log(string message) => Console.WriteLine($"[modules] {Manifest.Id}: {message}");
    public void ProvideLeagueRules(Func<LeagueRules> rules) { }
    public T Settings<T>() => JsonSerializer.Deserialize<T>("{}")!;
    public void SaveSettings<T>(T settings) => throw new NotSupportedException();
}


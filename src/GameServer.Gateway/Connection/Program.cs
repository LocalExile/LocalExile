using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using WalkEstimator = GameServer.Core.World.WalkEstimator;
using PlayerWalk = GameServer.Core.World.PlayerWalk;
using ClientPathfinder = GameServer.Core.World.ClientPathfinder;
using Progression = GameServer.Core.World.Progression;
using DamageModel = GameServer.Core.World.DamageModel;
using DamageType = GameServer.Core.World.DamageType;
using SaveFiles = GameServer.Core.Saves.SaveFiles;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageRange = GameServer.Core.World.DamageRange;
using DamageOverTime = GameServer.Core.World.DamageOverTime;
using GameServer.Core.Diagnostics;
using GameServer.Core;

// GameServer.Gateway — the instance (game) server the client connects to after login 0x14, or after 0x27 on an area
// change (Agents/docs/protocol/02, 09).
// Reads the plaintext opening (0x0F ticket + 0x0E hello), asks GameServer.Auth which area/instance the ticket belongs to
// (InstanceControl "resolve"), answers 0x11 so both directions switch to Salsa20 keyed by the ticket's instance key,
// sends the area (0x1d), answers the client's 0x7d with the player and the area's area transitions, and handles ticks,
// movement and area transition clicks (0x24: change area, or with Ctrl the instance chooser; Agents/docs/protocol/09-area-change.md).
// Port: Game_GATEWAY_PORT (default 6112). Instance keys: data/instance-secret.bin (Game_INSTANCE_SECRET), shared with
// GameServer.Auth. Auth control: 127.0.0.1:Game_AUTH_CONTROL_PORT (20495); without it every ticket gets Lioneye's Watch.

// The client tables (ClientTables) are in data/client.db, built and brought up to date from sql/ before anything reads
// them (Agents/docs/dev/databases.md). Its lines go to the server log; for the commands below, which print JSON on
// standard output, to standard error. A server run's standard error holds only failures (live.ps1 stops on any line).
Action<string> sqlLog = args.Length == 0 ? Console.WriteLine : Console.Error.WriteLine;
try
{
    // With the mods' new areas (mod.json "areas") after the game's own rows.
    var modAreas = GameServer.Core.Accounts.ModAreas.On;
    GameServer.Storage.ModAreaRows.Update(ClientTables.DefaultPath, modAreas, sqlLog);
    // The level generator's WorldAreas (the game files with the same areas) is read now: an area it cannot make, or
    // makes at another row, stops the start instead of the first time the area is generated.
    if (modAreas.Count > 0)
    {
        var rows = GameServer.Storage.ModAreaRows.RowsOf(ClientTables.DefaultPath);
        if (File.Exists(GameServer.Data.Ggpk.GamePack.DefaultFile))
            GameServer.Data.Dat.DatAppend.CheckRows(rows, GameServer.Data.Ggpk.GamePack.Default.Read("Data/WorldAreas.datc64"));
        LeceHandshake.Configure(modAreas, GameServer.Core.Accounts.ModAreaDigest.Compute(modAreas, rows));
    }
}
catch (Exception e) when (e is GameServer.Storage.SqlUpdateException or IOException or InvalidDataException
    or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException or GameServer.Data.Dat.DatFormatException)
{
    Console.Error.WriteLine($"[gateway] {ClientTables.DefaultPath} can't be built: {e.Message}");
    return 1;
}

// `commands`: one JSON line per chat command ({"name", "usage", "args"}) for tools such as the desktop launcher, then
// exit; nothing starts. `values <kind>`: what an argument of that kind can be ({"value", "detail"}), from the Gateway's
// own catalogs. `crafter`: the item crafter's bases, mods and stat descriptions (ItemCrafter.Catalog,
// Agents/docs/dev/item-crafter.md). Before ServerLog, whose timestamps would break the JSON lines.
if (args is ["crafter"])
{
    try
    {
        foreach (string line in Program.CrafterCatalog(GameData.DefaultPath)) Console.WriteLine(line);
        return 0;
    }
    catch (Exception e) when (e is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or GameServer.Storage.SqlUpdateException)
    {
        Console.Error.WriteLine($"[gateway] {GameData.DefaultPath} can't be opened: {e.Message}");
        return 1;
    }
    finally
    {
        GameData.Close();
    }
}
// `labyrinth [yyyy-mm-dd | seed]`: the day's four Labyrinths, rooms with their map positions, connections and secrets
// (LabyrinthDay.Listing; today's by default, Game_LAB_SEED's when set). /lab_layout's date came with it.
if (args is ["labyrinth"] or ["labyrinth", _])
{
    bool dated = true;
    uint seed;
    if (args.Length == 1) { seed = LabyrinthDay.Seed; dated = !uint.TryParse(Environment.GetEnvironmentVariable("Game_LAB_SEED"), out _); }
    else if (DateOnly.TryParseExact(args[1], "yyyy-MM-dd", out var date)) seed = LabyrinthDay.SeedOf(date);
    else if (uint.TryParse(args[1], out seed)) dated = false;
    else { Console.Error.WriteLine($"[gateway] labyrinth: {args[1]} is neither a yyyy-mm-dd date nor a seed"); return 1; }
    var stdout = Console.Out;
    Console.SetOut(TextWriter.Null);
    var lines = LabyrinthDay.Listing(seed, dated).Select(l => l.ToJsonString()).ToList();
    Console.SetOut(stdout);
    foreach (string line in lines) Console.WriteLine(line);
    return 0;
}
if (args is ["commands"] or ["values", _])
{
    // The modules give the commands and the values: their load lines would break the JSON.
    var stdout = Console.Out;
    Console.SetOut(TextWriter.Null);
    try
    {
        // The modules build their game data in their load, from world.db and the Gateway's catalogs (WorldLoader).
        Program.LoadClientTables();
        GameTables.Isolated(() => GameData.Open(GameData.DefaultPath));
        WorldLoader.Load();
        StartMods();
    }
    finally
    {
        Console.SetOut(stdout);
    }
}
if (args is ["commands"])
{
    try
    {
        foreach (var (name, usage, arguments) in CommandUsages()) Console.WriteLine(JsonSerializer.Serialize(new { name, usage, args = arguments }));
        return 0;
    }
    finally
    {
        GameData.Close();
    }
}
if (args is ["values", var kind])
{
    try
    {
        if (GameLogicOrNull?.CompletionValues(kind) is not { } values) { Console.Error.WriteLine($"[gateway] no values of kind {kind}"); return 1; }
        foreach (var (value, detail) in values) Console.WriteLine(JsonSerializer.Serialize(new { value, detail }));
        return 0;
    }
    finally
    {
        GameData.Close();
    }
}

ServerLog.Install("gateway");

// Every client table into memory before anything reads one, then the database closes: no game action reads SQLite
// (ClientTables; Agents/docs/dev/performance.md, "Game data in memory").
try
{
    var loaded = Program.LoadClientTables();
    Console.WriteLine($"[gateway] client tables: {loaded.Tables} tables, {loaded.Rows:N0} rows in memory in {loaded.Elapsed.TotalMilliseconds:0} ms");
}
catch (InvalidDataException e)
{
    Console.Error.WriteLine($"[gateway] merged client content at {ServerConfig.MergedCache} can't be loaded: {e.Message}");
    return 1;
}
catch (Exception e) when (e is IOException or AggregateException or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine($"[gateway] {ClientTables.DefaultPath} can't be read: {e.Message}");
    return 1;
}

int port = GatewayEndpoint.Port;
var keyring = InstanceKeyring.LoadOrCreate(Environment.GetEnvironmentVariable("Game_INSTANCE_SECRET") ?? Path.Combine("data", "instance-secret.bin"));

// The HNC side channel needs a 64-byte table from the client: extracted to data/, not shipped.
if (!GameServer.Data.Ggpk.ClientConstants.HasMask)
{
    Console.Error.WriteLine($"[gateway] {GameServer.Data.Ggpk.ClientConstants.DefaultFile} not found; run .\\scripts\\dev\\extract-data.ps1");
    return 1;
}
HncSender.UseMask(GameServer.Data.Ggpk.ClientConstants.Load().HncMaskBytes);
if (GameDataFiles.Warning() is { } missingData) Console.WriteLine(missingData);
if (GameDataFiles.OutdatedWarning() is { } outdatedData) Console.WriteLine(outdatedData);

// Characters and stashes: the save database (Saves). Saves from before it (data/saves, data/stashes) go into it once; one
// that can't be read stops the Gateway, so no character starts over.
try
{
    Saves.Open(Saves.DefaultPath);
    Saves.ImportJson(Saves.Db, "data", CharacterSaves.Opts);
    SaveRows.Migrate(Saves.Db);
    // The short-lived parsing thread releases its pooled buffers after startup.
    GameTables.Isolated(() => GameData.Open(GameData.DefaultPath));
    Console.WriteLine($"[gateway] saves: {Saves.Db.Path} (accounts: {Saves.Db.AuthPath})");
}
catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or GameServer.Storage.SqlUpdateException)
{
    Console.Error.WriteLine($"[gateway] the databases can't be opened: {e.Message}");
    return 1;
}

// The game data, built once in a fixed order before the modules load and the first player connects (WorldLoader).
WorldLoader.Load(Console.WriteLine);

// Every item sent carries its level requirement (13-items.md §2d): the client shows and checks the byte it receives.
// Gems have their own (GrantedEffectsPerLevel), which the client reads from the SkillGem component instead. Maps have
// none, as in the game: their drop level is where they drop, not who may run them.
Item.LevelRequirementOf = item => !item.Components.Contains("SkillGem") && Items.ByHash(item.TypeHash) is { Class: not (MapDevice.MapClass or MapDevice.MapKeyClass) } t
    ? ItemModStats.LevelRequirement(item, t.DropLevel, Items.Mods) : 0;

// Local play only by default; Game_BIND=0.0.0.0 to accept other machines (then also set Game_GATEWAY_HOST).
var bind = ServerConfig.GatewayBind;
var listener = new TcpListener(bind, port);
// Before any client connects: Auth forgets the players of this Gateway's last run, which may have stopped without
// sending "leave" for them (their instances would never expire).
var started = await InstanceControl.CallAsync(new ControlRequest { Op = "gateway_started" });
if (!started.Ok) Console.WriteLine($"[gateway] Auth did not take gateway_started: {started.Error}");
// The mods (Mods/Binaries/<id>, Program.Mods.cs), before the first player can use one.
StartMods();
// Loading the tables above leaves free GC memory committed; give it back
// before serving, since several stacks often run side by side (Agents/docs/dev/performance.md).
GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
using var cts = new CancellationTokenSource();
var stopSignal = GatewayControl.ListenForStopAsync(cts);
listener.Start();
Console.WriteLine($"[gateway] listening on {bind}:{port}");

Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
// Periodically prune expired idle instances so InstanceEvents.InstanceClosing fires even when no new player enters.
using var instancePruner = Program.Instances.StartIdlePruning(cancellationToken: cts.Token);
// Keep a persistent reverse control link to Auth so Auth can notify Gateway mods on character creation.
_ = GatewayControl.RunAsync(cts.Token);
// Periodically checkpoint dirty pinned character and stash saves to SQLite in the background so a crash loses at most
// one checkpoint interval instead of the whole map; clean sessions perform zero SQLite writes.
_ = Program.RunPeriodicSaveCheckpointsAsync(Program.SaveCheckpointInterval, cts.Token);
AppDomain.CurrentDomain.ProcessExit += (_, _) => SaveUnsavedProgressNow("the Gateway stops");

while (!cts.IsCancellationRequested)
{
    TcpClient client;
    try
    {
        client = await listener.AcceptTcpClientAsync(cts.Token);
    }
    catch (OperationCanceledException)
    {
        break;
    }

    _ = HandleAsync(client, keyring);
}

listener.Stop();
await stopSignal;
SaveUnsavedProgressNow("the Gateway stopped");
GameServer.Core.Diagnostics.ServerLog.DrainDiagnostics(TimeSpan.FromSeconds(2));
Console.WriteLine("[gateway] stopped");
return 0;

public sealed partial class Program
{
    internal static ClientTables.LoadResult LoadClientTables()
    {
        var loaded = ClientTables.LoadAll();
        if (MergedContentLoader.Load(areas: GameServer.Core.Accounts.ModAreas.On) is { } snapshot)
        {
            if (snapshot.HasGameplayContent && string.IsNullOrWhiteSpace(snapshot.Map.Digest)
                && string.IsNullOrWhiteSpace(snapshot.Map.GameplayDigest))
                throw new InvalidDataException("No gameplay or content digest. Rebuild the LECE merged cache before starting Gateway.");
            snapshot.Apply();
            Console.WriteLine($"[content] {LeceHandshake.Summary()}");
        }
        return loaded;
    }

    // The server's tick: 30 per second. Nothing the server times (an attack) is shorter than one tick.
    public const int TickRate = 30;
    public const double TickSeconds = 1.0 / TickRate;
    // Destination tickets of waypoint travel: that connection's player arrives next to the area's waypoint.
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, byte> WaypointArrivals = new();

    /// <summary>Destination tickets of every move the server sends a client on (Travel's 0x27), with expiry ticks:
    /// a connection whose ticket is not here came from the login (<see cref="Player.LoggedIn"/>).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, long> TransferTickets = new();

    /// <summary>Tickets whose connection arrives at a given cell (back through a town portal).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (int X, int Y)> SpotArrivals = new();
    /// <summary>Tickets whose connection asks <see cref="GameEvents.ArrivalSpot"/> for its arrival cell (value-type kind
    /// and expiry tick, never a module delegate).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (byte Kind, long ExpiresTick)> ArrivalKinds = new();

    const long ArrivalKindTtlMs = 120_000;

    /// <summary>Records a value-type arrival kind for <paramref name="ticket"/> with bounded TTL eviction.</summary>
    public static void RecordArrivalKind(uint ticket, byte kind)
    {
        long now = Environment.TickCount64;
        if (ArrivalKinds.Count >= 64)
            foreach (var entry in ArrivalKinds)
                if (entry.Value.ExpiresTick <= now) ArrivalKinds.TryRemove(entry.Key, out _);
        ArrivalKinds[ticket] = (kind, now + ArrivalKindTtlMs);
    }

    internal static byte? TakeArrivalKind(uint ticket) =>
        ArrivalKinds.TryRemove(ticket, out var entry) && entry.ExpiresTick > Environment.TickCount64 ? entry.Kind : null;

    /// <summary>Records a move destination <paramref name="ticket"/> with bounded TTL eviction.</summary>
    public static void RecordTransferTicket(uint ticket)
    {
        long now = Environment.TickCount64;
        if (TransferTickets.Count >= 64)
            foreach (var entry in TransferTickets)
                if (entry.Value <= now) TransferTickets.TryRemove(entry);
        TransferTickets[ticket] = now + ArrivalKindTtlMs;
    }

    internal static bool TakeTransferTicket(uint ticket) =>
        TransferTickets.TryRemove(ticket, out long expiresTick) && expiresTick > Environment.TickCount64;
    // The game data the rules read, built at startup by WorldLoader before the Gateway listens.
    // The skills granted to players (the default attack).
    public static SkillCatalog Skills = null!;
    // Stat names ↔ client keys (Stats.dat row + 1).
    public static StatCatalog Stats = null!;
    // Item types (BaseItemTypes + data/item-types.json).
    public static ItemCatalog Items = null!;
    // Magic and rare items (ItemRolls.cs).
    public static ItemRolls Rolls = null!;
    public static BenchCrafting Bench = null!;

    /// <summary>Opens world.db so system settings (socket capacities) and mod range overrides are loaded, then builds
    /// the crafter catalog JSON lines with stdout muted so load messages do not break the JSON stream.</summary>
    public static List<string> CrafterCatalog(string worldPath)
    {
        var stdout = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            if (!WorldLoader.Loaded) Program.LoadClientTables();
            GameTables.Isolated(() => GameData.Open(worldPath));
            WorldLoader.Load();
            StartMods();
            return [.. ItemCrafter.Catalog(Items, Rolls, Bench, StatDescriptions.Load(), new UniqueCatalog(Items, "data", Rolls))
                .Concat(GemCrafting.Lines(Items, Skills)).Select(l => l.ToJsonString())];
        }
        finally
        {
            Console.SetOut(stdout);
        }
    }
    // Each live area instance's ground items, across connections (InstanceStore.cs). The lifetime is Auth's
    // InstanceRegistry.Lifetime: the Gateway wipes an instance when Auth would.
    public static readonly InstanceStore Instances = new(TimeProvider.System, new GameServer.Core.World.InstanceRegistry().Lifetime);
    // The passive tree's nodes (PassiveSkills.dat by PassiveSkillGraphId).
    public static PassiveTree Passives = null!;

    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectionCiphers, SemaphoreSlim> SendGates = new();

    // The client's walking speed in grid cells per second at 100% (measured live: ~37 = Character.ot Pathfinding
    // base_speed). Game_WALK_SPEED overrides it.
    public static readonly double WalkSpeed =
        double.TryParse(Environment.GetEnvironmentVariable("Game_WALK_SPEED"), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 37;

    // Game_TRACE=move (or the older Game_MOVE_TRACE=1) logs "[move-trace] qpc=…" for the client's 0x24/0x25/0x191 as read
    // and the server's 0x1ab/0x1b7/0x1ba as written, on the machine's QPC clock (scripts/re/frida/trace-movement.js uses
    // the same clock).
    public static readonly bool MoveTrace = ServerTrace.Move;

    // The server frame length (ms, S→C 0x2b8): a lockstep client's world advances by these frames. Game_FRAME_MS overrides.
    public static readonly byte FrameMs =
        byte.TryParse(Environment.GetEnvironmentVariable("Game_FRAME_MS"), out var fm) && fm > 0 ? fm : (byte)33;

    // Background dirty-save checkpoint cadence in seconds (0 disables periodic checkpoints; default 45 s).
    public static readonly TimeSpan SaveCheckpointInterval =
        int.TryParse(Environment.GetEnvironmentVariable("Game_SAVE_CHECKPOINT_SECONDS"), out int checkpointSeconds) && checkpointSeconds >= 0
            ? TimeSpan.FromSeconds(checkpointSeconds)
            : TimeSpan.FromSeconds(45);
}

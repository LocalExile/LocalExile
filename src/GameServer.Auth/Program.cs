using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol;
using GameServer.Core.Protocol.Login;
using GameServer.Storage;
using GameServer.Core;

// GameServer.Auth — the login server the official client talks to (custom TCP, see Agents/docs/re/007 and 008).
//   keygen <Game.exe> [keys.json]          new signing + static keys over the client's own DSA domain
//   build  <Game.exe>                      say which allowed client build the executable is (ClientBuilds)
//   verify-patch <out.exe> [keys.json]     read-only check that the patched copy trusts this server's keys
//   patch  <Game.exe> <out.exe> [keys.json] write a copy of the client that trusts those keys; in a Steam install's
//                                          folder the copy also reads the loose game files (LooseFilesPatch)
//   passwd <account> <password>            set a dev account's password (any length; restart Auth afterwards)
//   accounts                               print how many accounts there are
//   register <account>                     create an account; its password is the first line of standard input
//   migrate-saves [saves.db]               split a database from before the split (data/saves.db) into data/auth.db and
//                                          data/characters.db, after a copy (Agents/docs/dev/databases.md)
//   [serve] [keys.json]                    accept logins: 0x0002 key exchange, then answer account login 0x03 with 0x04
//                                          and log every decoded message (Agents/docs/re/009)
// Port: Game_LOGIN_PORT (default 20493). Keys default to data/login-keys.json. Accounts: data/auth.db (Game_AUTH_DB) with the
// login character list in data/characters.db (Game_CHARACTERS_DB), shared with GameServer.Host and the Gateway, with an
// older data/accounts.json (Game_DEV_DB) imported once. Instance keys: data/instance-secret.bin (Game_INSTANCE_SECRET),
// shared with GameServer.Gateway. Instance control for the Gateway: 127.0.0.1:Game_AUTH_CONTROL_PORT (20495). Play sends
// the client to the Gateway at Game_GATEWAY_HOST:Game_GATEWAY_PORT (127.0.0.1:6112, GatewayEndpoint).

const string DefaultKeys = "data/login-keys.json";
string cmd = args.Length > 0 ? args[0] : "serve";

try
{
switch (cmd)
{
    case "passwd" when args.Length >= 3:
    {
        var service = new AccountService(SqliteAccountStore.Open());
        var r = service.SetPassword(args[1], args[2]);
        Console.WriteLine(r.Ok ? $"[auth] password of {args[1]} changed; restart Auth (live.ps1 -Only Auth) to use it"
            : $"[auth] {args[1]}: {r.Error}");
        return r.Ok ? 0 : 1;
    }
    case "accounts":
        Console.WriteLine(SqliteAccountStore.Open().Accounts().Count);
        return 0;
    case "register" when args.Length >= 2:
    {
        var r = new AccountService(SqliteAccountStore.Open()).Register(args[1], Console.ReadLine() ?? "");
        Console.WriteLine(r.Ok ? $"[auth] account {args[1]} created" : $"[auth] {args[1]}: {r.Error}");
        return r.Ok ? 0 : 1;
    }
    case "migrate-saves":
    {
        var result = SavesMigration.Migrate(args.Length > 1 ? args[1] : SaveDatabase.LegacyPath, SaveDatabase.DefaultPath, SaveDatabase.DefaultAuthPath);
        Console.WriteLine($"[auth] migrated; the copy made first is {result.Backup}");
        return 0;
    }
    case "keygen" when args.Length >= 2:
    {
        string outPath = args.Length > 2 ? args[2] : DefaultKeys;
        if (File.Exists(outPath)) { Console.Error.WriteLine($"[auth] {outPath} exists; delete it to regenerate."); return 1; }
        byte[] executable = File.ReadAllBytes(args[1]);
        Console.WriteLine($"[auth] {ClientBuilds.SupportNote(ClientBuilds.Require(executable))}");
        var keys = LoginServerKeys.Generate(new ClientImage(executable));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllText(outPath, keys.ToJson());
        Console.WriteLine($"[auth] wrote {outPath}");
        return 0;
    }
    case "build" when args.Length >= 2:
    {
        // For live.ps1: which allowed build the executable is, and the versions LocalExile supports.
        Console.WriteLine(ClientBuilds.SupportNote(ClientBuilds.Require(File.ReadAllBytes(args[1]))));
        return 0;
    }
    case "verify-patch" when args.Length >= 2:
    {
        var keys = LoginServerKeys.FromJson(File.ReadAllText(args.Length > 2 ? args[2] : DefaultKeys));
        var image = new ClientImage(File.ReadAllBytes(args[1]));
        var verify = image.ReadVerifyKey();
        var signing = keys.Signing;
        bool matches = verify.P == signing.P && verify.Q == signing.Q && verify.G == signing.G && verify.Y == signing.Y
            && image.ReadServerStaticPublic() == keys.ServerStaticPublic
            && LoginGroups.Static.PublicFor(image.ReadClientStaticPrivate()) == keys.ClientStaticPublic;
        if (!matches)
            Console.Error.WriteLine("[auth] patched client login keys do not match this server; regenerate the patched copy with GameServer.Auth patch before starting the client.");
        else
            Console.WriteLine("[auth] patched client login keys match this server");
        return matches ? 0 : 1;
    }
    case "patch" when args.Length >= 3:
    {
        if (Path.GetFullPath(args[1]).Equals(Path.GetFullPath(args[2]), StringComparison.OrdinalIgnoreCase))
        { Console.Error.WriteLine("[auth] refusing to overwrite the input; give a different output path."); return 1; }
        var keys = LoginServerKeys.FromJson(File.ReadAllText(args.Length > 3 ? args[3] : DefaultKeys));
        byte[] original = File.ReadAllBytes(args[1]);
        Console.WriteLine($"[auth] {ClientBuilds.SupportNote(ClientBuilds.Require(original))}");
        var image = new ClientImage(original);
        Console.WriteLine($"[auth] login key blobs at file offset 0x{image.Offset:x}");
        image.Patch(keys);
        string folder = Path.GetDirectoryName(Path.GetFullPath(args[2]))!;
        if (GameServer.Data.Ggpk.ClientFiles.Resolve(folder)?.Layout == GameServer.Data.Ggpk.ClientLayout.Steam)
        {
            LooseFilesPatch.Apply(image.Bytes);
            Console.WriteLine("[auth] Steam install: the copy reads the loose game files instead of Content.ggpk");
        }
        File.WriteAllBytes(args[2], image.Bytes);
        Console.WriteLine($"[auth] wrote {args[2]}");
        return 0;
    }
    case "serve":
        await Serve(LoginServerKeys.FromJson(File.ReadAllText(args.Length > 1 ? args[1] : DefaultKeys)));
        return 0;
    default:
        Console.Error.WriteLine("usage: GameServer.Auth keygen <Game.exe> [keys.json] | patch <Game.exe> <out.exe> [keys.json] | verify-patch <out.exe> [keys.json] | serve [keys.json]");
        return 2;
}
}
catch (UnknownClientBuildException ex)
{
    Console.Error.WriteLine($"[auth] {ex.Message}. Give the unpatched PathOfExile.exe (copied to Client/Game.exe).");
    return 1;
}
catch (FormatException ex)
{
    Console.Error.WriteLine($"[auth] {ex.Message}: the file is not the {ClientBuilds.Versions} client executable (PathOfExile.exe copied to Client/Game.exe).");
    return 1;
}
catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
{
    Console.Error.WriteLine($"[auth] file not found: {ex.Message} (run from the repository root; see Agents/GettingStarted.md)");
    return 1;
}
catch (Exception ex) when (ex is SqlUpdateException or IOException or InvalidDataException or System.Text.Json.JsonException
    or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine($"[auth] {ex.Message}");
    return 1;
}

static async Task Serve(LoginServerKeys keys)
{
    var accounts = new AccountService(SqliteAccountStore.Open());
    Console.OutputEncoding = System.Text.Encoding.UTF8; // decoded wide strings
    GameServer.Core.Diagnostics.ServerLog.Install("auth");   // after the encoding: it wraps the console writer as it is
    // localexile.conf Login.Port / Login.BindAddress (Game_LOGIN_PORT, Game_BIND): local play only by default;
    // 0.0.0.0 accepts other machines.
    int port = ServerConfig.LoginPort;
    var bind = ServerConfig.LoginBind;
    var listener = new TcpListener(bind, port);
    listener.Start();
    var keyring = InstanceKeyring.LoadOrCreate(Environment.GetEnvironmentVariable("Game_INSTANCE_SECRET") ?? Path.Combine("data", "instance-secret.bin"));
    // WorldAreas comes from data/client.db (ClientTables): built and updated from sql/ first. The Gateway may be building
    // it at the same time; the updater applies each file once.
    // With the mods' new areas (mod.json "areas") after the game's own rows.
    ModAreaRows.Update(ClientTables.DefaultPath, ModAreas.On);
    // Every town of the game data (one shared instance each, seed 1); only Lioneye's Watch without the WorldAreas table.
    // A new instance of an area the Gateway generates itself (world.db's server_level_areas, generated = 1) gets a random
    // seed; every other area keeps seed 1, the seed its captures were dumped at, or the seed the client can build when it
    // cannot build seed 1 (server_level_areas.seed_in_place_of_one). Game_RANDOM_SEEDS=0 (or Game_SERVER_LEVELS=0, which turns the Gateway's
    // generation off) pins supported/captured areas that way; uncaptured maps still need random seeds.
    // Hideouts have a fixed layout: always 1 (GameServer.Core.World.AreaSeeds).
    var worldAreas = ClientTables.TableOrNull("WorldAreas");
    // world.db is the Gateway's too: the updater applies each file once, whichever server opens it first.
    IReadOnlyList<GameDataStore.ServerLevelAreaRow> levelAreas;
    using (var world = new GameDataStore(GameDataStore.DefaultPath)) levelAreas = world.LoadServerLevelAreas();
    // Game_SEED=<n> (dev) gives every new non-hideout instance that seed instead, for generation traces of one seed.
    uint? fixedSeed = uint.TryParse(Environment.GetEnvironmentVariable("Game_SEED"), out var s) ? s : null;
    // The WorldAreas loads run on a thread of their own: the buffers ArrayPool keeps for a thread go with it, then one
    // collection gives their memory back (performance.md).
    var (towns, hideouts, hideoutAreas, randomAreas, inPlaceOfOne, mapAreas) = Isolated(() =>
    {
        var towns = GameServer.Core.World.WorldAreaTowns.Load(worldAreas);
        var hideouts = GameServer.Core.World.WorldAreaHideouts.Load(worldAreas);
        var hideoutAreas = GameServer.Core.World.WorldAreaHideouts.LoadAreas(worldAreas);
        var randomAreas = Environment.GetEnvironmentVariable("Game_RANDOM_SEEDS") == "0" || Environment.GetEnvironmentVariable("Game_SERVER_LEVELS") == "0"
            ? new HashSet<ushort>()
            : GameServer.Core.World.ServerLevelAreas.Hashes(worldAreas,
                levelAreas.Where(r => r.Generated).Select(r => r.AreaId).ToHashSet(StringComparer.Ordinal));
        var inPlaceOfOne = GameServer.Core.World.ServerLevelAreas.ByHash(worldAreas,
            levelAreas.Where(r => r.SeedInPlaceOfOne is not null).ToDictionary(r => r.AreaId, r => r.SeedInPlaceOfOne!.Value, StringComparer.Ordinal));
        // The areas a map item opens: a map nobody captured is played at a random seed (WorldAreaMaps, AreaSeeds).
        var mapAreas = GameServer.Core.World.WorldAreaMaps.Load(worldAreas, ClientTables.TableOrNull("Maps"));
        return (towns, hideouts, hideoutAreas, randomAreas, inPlaceOfOne, mapAreas);
    });
    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    Console.WriteLine($"[auth] random seeds for {randomAreas.Count} server-generated area(s) and {mapAreas.Count} map area(s) " +
        $"with no capture; {inPlaceOfOne.Count} area(s) the client cannot build at seed 1 get another seed in its place");
    var seeds = new GameServer.Core.World.AreaSeeds
    {
        Hideouts = hideouts,
        Random = randomAreas,
        InPlaceOfOne = inPlaceOfOne,
        Maps = mapAreas,
        Fixed = fixedSeed,
    };
    using var progress = new SaveDatabase(SaveDatabase.DefaultPath);
    var characterListClass = new CharacterListClass(progress);
    var registry = new GameServer.Core.World.InstanceRegistry
    {
        SeedFor = seeds.For,
        Towns = towns.Select(t => t.Hash16).ToHashSet(),
        PersonalAreas = hideouts,
    };
    Console.WriteLine($"[auth] towns: {towns.Count} ({string.Join(", ", towns.Select(t => t.Id))})");
    // The character's own home, and only one of the hideout areas the client data knows: a character that has not
    // reached a town has no such column (AccountHideout.EnteredWorld requires a waypoint, and AssignStart also refuses
    // loginHideout before a town), so it keeps its starting area instead of spawning in a hideout with no way out.
    var directory = new InstanceDirectory(registry, accounts, towns, character =>
        CharacterHome.SelectedHideout(progress, character) is { } area && hideoutAreas.TryGetValue(area, out ushort hash) ? hash : null);
    _ = directory.ServeControlAsync(InstanceControl.Port);
    Console.WriteLine($"[auth] login server on tcp/{port}");
    // Game_LEAGUES: comma-separated base leagues (default Standard and those the league modules declare), each with its variants.
    Console.WriteLine($"[auth] leagues: {string.Join(", ", LeagueCatalog.Startup.All.Select(l => l.Name))}");
    while (true)
    {
        var tcp = await listener.AcceptTcpClientAsync();
        _ = Task.Run(() => HandleConnection(tcp, keys, accounts, keyring, directory, characterListClass));
    }
}

// A load on a thread of its own (the Gateway's GameTables.Isolated); on the calling thread when none can start.
static T Isolated<T>(Func<T> load)
{
    T result = default!;
    System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
    Thread thread;
    try
    {
        thread = new Thread(() =>
        {
            try { result = load(); }
            catch (Exception ex) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
        }) { Name = "game data load", IsBackground = true };
        thread.Start();
    }
    catch (Exception ex) when (ex is OutOfMemoryException or ThreadStartException)
    {
        return load();
    }
    thread.Join();
    failure?.Throw();
    return result;
}

static async Task HandleConnection(TcpClient tcp, LoginServerKeys keys, AccountService accounts, InstanceKeyring keyring, InstanceDirectory directory, CharacterListClass characterListClass)
{
    string peer = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
    Console.WriteLine($"[auth] {peer} connected");
    try
    {
        using (tcp)
        {
            var stream = tcp.GetStream();
            byte[] buf = new byte[64 * 1024];
            int have = 0;
            KeyExchange? hello;
            int used;
            using (var handshakeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                while (!KeyExchange.TryDecode(buf.AsSpan(0, have), out hello, out used))
                {
                    if (have == buf.Length)
                    {
                        Console.WriteLine($"[auth] {peer} key exchange exceeded {buf.Length} bytes; closing");
                        return;
                    }
                    int n = await stream.ReadAsync(buf.AsMemory(have), handshakeTimeout.Token);
                    if (n == 0) { Console.WriteLine($"[auth] {peer} closed before key exchange"); return; }
                    have += n;
                }
            }
            Console.WriteLine($"[auth] {peer} 0x0002 client key {hello!.Key.Length} bytes, sig {hello.Signature.Length} bytes");

            var (reply, ciphers) = new ServerHandshake(keys).Respond(hello);
            await stream.WriteAsync(reply);
            Console.WriteLine($"[auth] {peer} key exchange answered; traffic is now Salsa20");

            // Anything the client sent after its 0x0002 is already ciphertext.
            var incoming = new LoginMessageStream(LoginDirection.ClientToServer);
            InstanceDirectory.LoginLink? link = null;
            LoginServerSession? session = null;
            session = new LoginServerSession(accounts)
            {
                CharacterListClass = characterListClass.For,
                InstanceHost = GatewayEndpoint.Host,
                InstancePort = GatewayEndpoint.Port,
                Keyring = keyring,
                Leagues = LeagueCatalog.Startup,
                CharacterDeleted = SetSaveAside,
                IsCharacterActive = directory.IsCharacterActive,
                CharacterRenamed = RenameLegacySave,
                CharacterMigrated = (name, from, to) => Console.WriteLine($"[auth] {name} migrated from {from} to {to}"),
                IsValidStartingArea = directory.IsKnownTown,
                CharacterCreatedAsync = (character, league, options) =>
                    directory.NotifyCharacterCreatedAsync(session?.Account?.Name ?? "", character, league, options),
                Assign = s => directory.AssignStart(s, link!),
            };
            link = new InstanceDirectory.LoginLink(stream, ciphers, session, peer, () => tcp.Close());
            byte[] rest = buf[used..have];
            try
            {
                if (rest.Length > 0) await Reply(link, Receive(peer, ciphers, incoming, rest));
                while (!session.Failed && !incoming.Desynced)
                {
                    int n = await stream.ReadAsync(buf);
                    if (n == 0) break;
                    await Reply(link, Receive(peer, ciphers, incoming, buf[..n]));
                }
            }
            finally { directory.Forget(link); }
            if (session.Failed) Console.WriteLine($"[auth] {peer} login failed; closing so the client can retry");
            if (incoming.Desynced) Console.WriteLine($"[auth] {peer} login stream desynced; closing");
            if (incoming.Undecoded.Count > 0 && !incoming.Desynced)
                Console.WriteLine($"[auth] {peer} closed with {incoming.Undecoded.Count} bytes of an incomplete message");
        }
    }
    catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidDataException or System.Security.Cryptography.CryptographicException)
    {
        Console.WriteLine($"[auth] {peer} error: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}");
    }
    Console.WriteLine($"[auth] {peer} disconnected");
}

// Decrypts a chunk and logs each complete message. After an unknown id the stream can't be resynchronized (no length
// prefix), so the rest is hex-dumped as it arrives.
static List<ILoginMessage> Receive(string peer, ConnectionCiphers ciphers, LoginMessageStream incoming, byte[] data)
{
    ciphers.Receive.Process(data);
    bool wasDesynced = incoming.Desynced;
    var messages = incoming.Push(data);
    foreach (var m in messages)
        Console.WriteLine($"[auth] {peer} <= {LoginMessageFormat.Describe(Redact(m))}");
    if (!incoming.Desynced) return messages;
    if (!wasDesynced)
    {
        Console.WriteLine($"[auth] {peer} cannot decode further: {incoming.Error}");
        Dump([.. incoming.Undecoded]);
    }
    else Dump(data);
    return messages;
}

// Password digests, saved-login tokens/tickets and machine ids stay out of logs: a client with saved login details
// sends a token for the real account it remembers.
static ILoginMessage Redact(ILoginMessage m) => m switch
{
    AccountLogin l => l with { PasswordDigest = [], MachineIdA = [], MachineIdB = [] },
    TokenLogin t => t with { Token = [], MachineIdA = [], MachineIdB = [] },
    TicketLogin t => t with { Ticket = "<redacted>", MachineIdA = [], MachineIdB = [] },
    EpicLogin e => e with { Token = [] },
    TwoDigests d => d with { DigestA = [], DigestB = [] },
    CreateCharacter r => r with { PasswordDigest = [] },
    _ => m,
};

// A deleted character's save in the database is set aside with the deletion itself (character_saves.deleted_utc,
// SqliteAccountStore). A
// save from before the database (data/saves/<name>.json, the Gateway hasn't imported it yet) moves to data/saves/deleted/,
// so a new character with that name starts with its class's kit and the old one can still be recovered by hand.
static void SetSaveAside(string character)
{
    Console.WriteLine($"[auth] {character} deleted; its save, if it had one, is set aside in {SaveDatabase.DefaultPath} (character_saves.deleted_utc)");
    string folder = Path.Combine("data", "saves");
    string safe = string.Concat(character.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
    string path = Path.Combine(folder, safe + ".json");
    if (!File.Exists(path)) return;
    string deleted = Path.Combine(folder, "deleted");
    Directory.CreateDirectory(deleted);
    string to = Path.Combine(deleted, $"{safe}-{DateTime.UtcNow:yyyyMMddHHmmss}.json");
    File.Move(path, to);
    Console.WriteLine($"[auth] {character} deleted; save moved to {to}");
}

static void RenameLegacySave(string oldName, string newName)
{
    string folder = Path.Combine("data", "saves");
    static string Safe(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
    string from = Path.Combine(folder, Safe(oldName) + ".json");
    if (!File.Exists(from)) return;
    string to = Path.Combine(folder, Safe(newName) + ".json");
    if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
    if (File.Exists(to))
    {
        Console.WriteLine($"[auth] {oldName} -> {newName}: legacy save {to} already exists; leaving {from} untouched");
        return;
    }
    try
    {
        File.Move(from, to);
        Console.WriteLine($"[auth] {oldName} renamed to {newName}; legacy save moved to {to}");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"[auth] {oldName} -> {newName}: could not move legacy save: {ex.Message}");
    }
}

static async Task Reply(InstanceDirectory.LoginLink link, List<ILoginMessage> received)
{
    foreach (var m in received)
        foreach (var reply in await link.Session.HandleAsync(m))
            await link.SendAsync(reply);
}

static void Dump(byte[] data)
{
    const int MaxDumpBytes = 256;
    int shown = Math.Min(data.Length, MaxDumpBytes);
    for (int i = 0; i < shown; i += 16)
    {
        var row = data.AsSpan(i, Math.Min(16, shown - i));
        string ascii = new(row.ToArray().Select(b => b is >= 0x20 and < 0x7f ? (char)b : '.').ToArray());
        Console.WriteLine($"        {i:x4}  {Convert.ToHexString(row).ToLowerInvariant(),-32}  {ascii}");
    }
    if (data.Length > shown)
        Console.WriteLine($"        ... ({data.Length - shown} more bytes truncated)");
}

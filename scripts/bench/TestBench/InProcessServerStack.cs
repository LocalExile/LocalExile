using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Modules.Atlas;
using GameServer.Modules.Game;
using GameServer.Modules.M_portals;
using GameServer.Modules.M_questobjects;
using GameServer.Modules.M_vendors;
using GameServer.Modules.Shrines;
using GameServer.Modules.Social;
using GameServer.Storage;
using League = GameServer.Core.Accounts.League;

namespace LocalExile.TestBench;

/// <summary>
/// Full in-process Auth + Auth Control + Gateway TCP loopback stack for the maintainer testbench.
/// Speaks the real binary PoE 3.29.3c/d protocol over real loopback TCP sockets: DH2+DSA+Salsa20 login,
/// JSON-line InstanceControl, and <see cref="Program.HandleAsync"/> with real Salsa20 encryption, HNC side-channel,
/// <see cref="AreaFrames"/>, core modules, and isolated SQLite saves.
/// </summary>
internal sealed class InProcessServerStack : IDisposable
{
    static readonly byte[] BenchHncMask = Enumerable.Range(0, 64).Select(i => (byte)(0x5A ^ (i * 7))).ToArray();
    static bool _worldInitialized;
    static string? _scratchWorldPath;

    readonly string _savePath;
    readonly string? _previousControlPort;
    readonly string? _previousGatewayEnter;
    readonly IGameLogic? _previousLogic;
    readonly IModuleLifetime? _previousLifetime;
    readonly Action<Player, byte[]>? _previousOutgoing;
    readonly List<BenchModuleContext> _modules = [];

    readonly TcpListener _authListener = new(IPAddress.Loopback, 0);
    readonly TcpListener _controlListener = new(IPAddress.Loopback, 0);
    readonly TcpListener _gatewayListener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _cts = new();

    readonly ConcurrentDictionary<uint, TicketRecord> _tickets = new();
    readonly ConcurrentDictionary<string, List<OutgoingPacket>> _outgoingByChar = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, List<Action<OutgoingPacket>>> _waiters = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentBag<Task> _clientTasks = [];
    readonly ConcurrentQueue<string> _moduleErrors = new();

    readonly Task _authAcceptLoop = Task.CompletedTask;
    readonly Task _controlAcceptLoop = Task.CompletedTask;
    readonly Task _gatewayAcceptLoop = Task.CompletedTask;
    bool _disposed;

    public sealed record OutgoingPacket(ushort Id, byte[] Bytes);

    sealed record TicketRecord(
        uint Ticket,
        string Account,
        string Character,
        Guid CharacterId,
        CharacterClass Class,
        int Level,
        League League,
        ushort AreaHash,
        ulong InstanceId,
        uint Seed,
        long CreatedUnixMs,
        string? InstanceOwner,
        ushort LastTown,
        bool IsTown);

    public LoginServerKeys LoginKeys { get; }
    public BigInteger ClientStaticPrivate { get; }
    public DsaKey ClientVerifyKey { get; }
    public InstanceKeyring Keyring { get; }
    public AccountService Accounts { get; }
    public InstanceRegistry Instances { get; }
    public int AuthPort { get; }
    public int ControlPort { get; }
    public int GatewayPort { get; }
    public string SavePath => _savePath;
    public ushort DefaultStartAreaHash { get; set; } = 0x235c; // 1_1_town (Lioneye's Watch)
    public IReadOnlyList<string> ModuleErrors => [.. _moduleErrors];

    public static void EnsureWorldLoaded()
    {
        if (_worldInitialized) return;
        SqlUpdater.Update(ClientTables.DefaultPath, "client", log: _ => { });
        _scratchWorldPath = Path.Combine(Path.GetTempPath(), $"localexile-bench-world-{Environment.ProcessId}-{Guid.NewGuid():N}.db");
        if (File.Exists(GameData.DefaultPath)) File.Copy(GameData.DefaultPath, _scratchWorldPath);
        GameData.Open(_scratchWorldPath);
        ClientTables.LoadAll();
        WorldLoader.Load();
        GameModule.LoadData();
        VendorsModule.LoadData();
        VendorStock.Provide("Vendors", KiracStock.Kind, new KiracStock());
        SocialModule.LoadData();
        AtlasModule.LoadData();
        PortalsModule.LoadData();
        HncSender.UseMaskForTests(BenchHncMask);
        _worldInitialized = true;
    }

    public static void CleanupWorld()
    {
        if (_scratchWorldPath is null) return;
        try { GameData.Close(); } catch { }
        foreach (string f in new[] { _scratchWorldPath, _scratchWorldPath + "-wal", _scratchWorldPath + "-shm" })
            try { File.Delete(f); } catch { }
        _scratchWorldPath = null;
        _worldInitialized = false;
    }

    public InProcessServerStack(string name = "bench")
    {
        EnsureWorldLoaded();

        _savePath = Path.Combine(Path.GetTempPath(), $"localexile-bench-{name}-{Guid.NewGuid():N}.db");
        _previousControlPort = Environment.GetEnvironmentVariable("Game_AUTH_CONTROL_PORT");
        _previousGatewayEnter = Environment.GetEnvironmentVariable("Game_GATEWAY_ENTER");
        _previousLogic = Program.GameLogicOrNull;
        _previousLifetime = Game.CombatLifetime;
        _previousOutgoing = Program.Outgoing;

        try
        {
            Saves.Open(_savePath);
            Accounts = new AccountService(new SqliteAccountStore(Saves.Db));

            using var dsa = DSA.Create(1024);
            var prm = dsa.ExportParameters(includePrivateParameters: true);
            static BigInteger B(byte[] b) => new(b, isUnsigned: true, isBigEndian: true);
            var signing = new DsaKey(B(prm.P!), B(prm.Q!), B(prm.G!), B(prm.Y!), B(prm.X!));
            ClientStaticPrivate = LoginGroups.Static.RandomExponent();
            LoginKeys = new LoginServerKeys(signing, LoginGroups.Static.RandomExponent(),
                LoginGroups.Static.PublicFor(ClientStaticPrivate));
            ClientVerifyKey = signing with { X = null };

            Keyring = new InstanceKeyring(RandomNumberGenerator.GetBytes(64));
            HncSender.UseMaskForTests(BenchHncMask);

            var worldAreas = ClientTables.TableOrNull("WorldAreas");
            var towns = WorldAreaTowns.Load(worldAreas);
            var hideouts = WorldAreaHideouts.Load(worldAreas);
            Instances = new InstanceRegistry
            {
                Towns = towns.Select(t => t.Hash16).ToHashSet(),
                PersonalAreas = hideouts,
                SeedFor = _ => 1u,
            };

            var gameCtx = new BenchModuleContext("Game", _moduleErrors);
            _modules.Add(gameCtx);
            Game.CombatLifetime = gameCtx.Lifetime;
            AreaSetup.Load(gameCtx);
            Game.LoadStats(gameCtx);
            Program.SetGameLogic(new GameLogic(gameCtx.Lifetime));

            LoadModule("QuestObjects", new QuestObjectsModule());
            LoadModule("Social", new SocialModule());
            LoadModule("Vendors", new VendorsModule());
            LoadModule("Portals", new PortalsModule());
            LoadModule("Atlas", new AtlasModule());
            LoadModule("Shrines", new ShrinesModule());

            Program.Outgoing = (player, bytes) =>
            {
                _previousOutgoing?.Invoke(player, bytes);
                if (bytes.Length < 2) return;
                string charName = Program.CharacterName(player);
                ushort id = (ushort)(bytes[0] << 8 | bytes[1]);
                var packet = new OutgoingPacket(id, bytes.ToArray());
                var list = _outgoingByChar.GetOrAdd(charName, _ => []);
                lock (list) list.Add(packet);
                if (_waiters.TryGetValue(charName, out var listeners))
                {
                    Action<OutgoingPacket>[] snap;
                    lock (listeners) snap = [.. listeners];
                    foreach (var cb in snap) cb(packet);
                }
            };

            _authListener.Start();
            _controlListener.Start();
            _gatewayListener.Start();

            AuthPort = ((IPEndPoint)_authListener.LocalEndpoint).Port;
            ControlPort = ((IPEndPoint)_controlListener.LocalEndpoint).Port;
            GatewayPort = ((IPEndPoint)_gatewayListener.LocalEndpoint).Port;

            Environment.SetEnvironmentVariable("Game_AUTH_CONTROL_PORT", ControlPort.ToString());
            Environment.SetEnvironmentVariable("Game_GATEWAY_ENTER", "1");

            _authAcceptLoop = AcceptLoopAsync(_authListener, HandleAuthClientAsync);
            _controlAcceptLoop = AcceptLoopAsync(_controlListener, HandleControlClientAsync);
            _gatewayAcceptLoop = AcceptLoopAsync(_gatewayListener, HandleGatewayClientAsync);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void LoadModule(string id, IModule module)
    {
        var ctx = new BenchModuleContext(id, _moduleErrors);
        _modules.Add(ctx);
        module.Load(ctx);
    }

    public SimulatedPoEClient CreateClient() => new(this);

    public IReadOnlyList<OutgoingPacket> OutgoingFor(string characterName)
    {
        if (!_outgoingByChar.TryGetValue(characterName, out var list)) return [];
        lock (list) return [.. list];
    }

    public void ClearOutgoing(string characterName)
    {
        if (_outgoingByChar.TryGetValue(characterName, out var list))
            lock (list) list.Clear();
    }

    public async Task<OutgoingPacket> WaitForOutgoingAsync(string characterName, Func<OutgoingPacket, bool> predicate, TimeSpan? timeout = null)
    {
        foreach (var p in OutgoingFor(characterName))
            if (predicate(p)) return p;

        var tcs = new TaskCompletionSource<OutgoingPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPacket(OutgoingPacket p)
        {
            if (predicate(p)) tcs.TrySetResult(p);
        }
        var waiters = _waiters.GetOrAdd(characterName, _ => []);
        lock (waiters) waiters.Add(OnPacket);
        try
        {
            foreach (var p in OutgoingFor(characterName))
                if (predicate(p)) return p;

            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
            using var reg = cts.Token.Register(() =>
            {
                var recent = string.Join(", ", OutgoingFor(characterName).TakeLast(20).Select(p => $"0x{p.Id:x4}"));
                var p = Program.InGame.Keys.FirstOrDefault(x => string.Equals(Program.CharacterName(x), characterName, StringComparison.OrdinalIgnoreCase));
                tcs.TrySetException(new TimeoutException(
                    $"Timed out waiting for outgoing packet for {characterName}. closed={p?.Closed} reason={p?.Connection.CloseReason ?? "<none>"} recent=[{recent}]"));
            });
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (waiters) waiters.Remove(OnPacket);
        }
    }

    public Player? LivePlayer(string characterName) =>
        Program.InGame.Keys.FirstOrDefault(p => !p.Closed
            && string.Equals(Program.CharacterName(p), characterName, StringComparison.OrdinalIgnoreCase));

    public async Task<Player> WaitForLivePlayerAsync(string characterName, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (LivePlayer(characterName) is { } live) return live;
            await Task.Delay(15).ConfigureAwait(false);
        }
        throw new TimeoutException($"Live player '{characterName}' did not appear in Program.InGame.");
    }

    async Task AcceptLoopAsync(TcpListener listener, Func<TcpClient, Task> handler)
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }

            var task = Task.Run(async () =>
            {
                try { await handler(tcp).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
            });
            _clientTasks.Add(task);
        }
    }

    async Task HandleAuthClientAsync(TcpClient tcp)
    {
        using (tcp)
        {
            tcp.NoDelay = true;
            using var stream = tcp.GetStream();
            byte[] buf = new byte[64 * 1024];
            int have = 0;
            KeyExchange? hello;
            int used;
            while (!KeyExchange.TryDecode(buf.AsSpan(0, have), out hello, out used))
            {
                int n = await stream.ReadAsync(buf.AsMemory(have), _cts.Token).ConfigureAwait(false);
                if (n == 0) return;
                have += n;
            }
            var (reply, ciphers) = new ServerHandshake(LoginKeys).Respond(hello!);
            await stream.WriteAsync(reply, _cts.Token).ConfigureAwait(false);

            var incoming = new LoginMessageStream(LoginDirection.ClientToServer);
            var session = new LoginServerSession(Accounts)
            {
                InstanceHost = "127.0.0.1",
                InstancePort = checked((ushort)GatewayPort),
                Keyring = Keyring,
                Leagues = LeagueCatalog.Startup,
                Assign = AssignStart,
            };

            async Task ProcessBytesAsync(byte[] chunk)
            {
                ciphers.Receive.Process(chunk);
                foreach (var msg in incoming.Push(chunk))
                {
                    foreach (var outMsg in await session.HandleAsync(msg).ConfigureAwait(false))
                    {
                        byte[] wire = LoginMessage.Encode(outMsg);
                        ciphers.Send.Process(wire);
                        await stream.WriteAsync(wire, _cts.Token).ConfigureAwait(false);
                    }
                }
            }

            if (have > used) await ProcessBytesAsync(buf[used..have]).ConfigureAwait(false);
            while (!session.Failed && !incoming.Desynced && !_cts.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buf, _cts.Token).ConfigureAwait(false);
                if (n == 0) break;
                await ProcessBytesAsync(buf[..n]).ConfigureAwait(false);
            }
        }
    }

    (ushort Area, uint Ticket) AssignStart(LoginServerSession session)
    {
        string charName = session.CharacterName ?? "Exile";
        string account = session.Account?.Name ?? "";
        var league = session.CharacterLeague ?? LeagueCatalog.Startup.All[0];
        ushort area = DefaultStartAreaHash;
        if (!string.IsNullOrEmpty(session.CharacterLastTown)
            && AreaTransitionCatalog.HashOf(session.CharacterLastTown) is ushort townHash)
            area = townHash;
        var inst = Instances.Enter(area, charName, league.Name, solo: league.Ssf, soloIdentity: session.CharacterId?.ToString("N"));
        uint ticket = Keyring.NewTicket();
        _tickets[ticket] = new TicketRecord(
            Ticket: ticket,
            Account: account,
            Character: charName,
            CharacterId: session.CharacterId ?? Guid.Empty,
            Class: session.CharacterClass,
            Level: session.CharacterLevel,
            League: league,
            AreaHash: area,
            InstanceId: inst.Id,
            Seed: inst.Seed,
            CreatedUnixMs: inst.Created.ToUnixTimeMilliseconds(),
            InstanceOwner: inst.Owner,
            LastTown: Instances.IsTown(area) ? area : (ushort)0x235c,
            IsTown: Instances.IsTown(area));
        return (area, ticket);
    }

    async Task HandleControlClientAsync(TcpClient tcp)
    {
        using (tcp)
        using (var stream = tcp.GetStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            string? line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line)) return;
            var req = JsonSerializer.Deserialize<ControlRequest>(line, InstanceControl.Json);
            ControlResponse resp = req is null
                ? new ControlResponse { Ok = false, Error = "invalid request" }
                : DispatchControl(req);
            byte[] reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(resp, InstanceControl.Json) + "\n");
            await stream.WriteAsync(reply, _cts.Token).ConfigureAwait(false);
        }
    }

    ControlResponse DispatchControl(ControlRequest req) => req.Op switch
    {
        "resolve" => ResolveTicket(req.Ticket),
        "transfer" => TransferTicket(req),
        "list" => ListInstances(req),
        "leave" => LeaveTicket(req.Ticket),
        "logout" => new ControlResponse { Ok = true },
        "gateway_started" => new ControlResponse { Ok = true },
        "set_level" => new ControlResponse { Ok = true },
        "set_portrait" => new ControlResponse { Ok = true },
        "set_portrait_frame" => new ControlResponse { Ok = true },
        _ => new ControlResponse { Ok = false, Error = $"unsupported op: {req.Op}" },
    };

    ControlResponse ResolveTicket(uint ticket)
    {
        if (!_tickets.TryGetValue(ticket, out var info))
            return new ControlResponse { Ok = false, Error = $"unknown ticket 0x{ticket:x8}" };
        return new ControlResponse
        {
            Ok = true,
            Area = info.AreaHash,
            Seed = info.Seed,
            Instance = info.InstanceId,
            Created = info.CreatedUnixMs,
            InstanceOwner = info.InstanceOwner,
            Ticket = info.Ticket,
            IsTown = info.IsTown,
            Character = info.Character,
            CharacterId = info.CharacterId == Guid.Empty ? null : info.CharacterId,
            Account = info.Account,
            League = info.League.Name,
            Hardcore = info.League.Hardcore,
            Ssf = info.League.Ssf,
            LeagueForm = info.League.Form,
            Class = (int)info.Class,
            Level = info.Level,
            LastTown = info.LastTown,
        };
    }

    ControlResponse TransferTicket(ControlRequest req)
    {
        if (!_tickets.TryGetValue(req.Ticket, out var prev))
            return new ControlResponse { Ok = false, Error = $"unknown ticket 0x{req.Ticket:x8}" };
        string? soloId = prev.CharacterId == Guid.Empty ? null : prev.CharacterId.ToString("N");
        AreaInstanceState inst = req.New
            ? Instances.EnterNew(req.Area, prev.Character, prev.League.Name, prev.League.Ssf, soloId, req.Seed)
            : req.Instance != 0 && Instances.EnterExisting(req.Instance, prev.Character, prev.League.Name, prev.League.Ssf, req.Area, soloId) is { } existing
                ? existing
                : Instances.Enter(req.Area, prev.Character, prev.League.Name, prev.League.Ssf, soloId);
        uint nextTicket = Keyring.NewTicket();
        bool isTown = Instances.IsTown(req.Area);
        _tickets[nextTicket] = prev with
        {
            Ticket = nextTicket,
            AreaHash = req.Area,
            InstanceId = inst.Id,
            Seed = inst.Seed,
            CreatedUnixMs = inst.Created.ToUnixTimeMilliseconds(),
            InstanceOwner = inst.Owner,
            LastTown = isTown ? req.Area : prev.LastTown,
            IsTown = isTown,
        };
        return new ControlResponse
        {
            Ok = true,
            Area = req.Area,
            Seed = inst.Seed,
            Instance = inst.Id,
            Created = inst.Created.ToUnixTimeMilliseconds(),
            InstanceOwner = inst.Owner,
            Ticket = nextTicket,
            IsTown = isTown,
        };
    }

    ControlResponse ListInstances(ControlRequest req)
    {
        if (!_tickets.TryGetValue(req.Ticket, out var info))
            return new ControlResponse { Ok = false, Error = "unknown ticket" };
        var list = Instances.List(req.Area, info.League.Name, info.League.Ssf ? info.CharacterId.ToString("N") : null)
            .Select(i => new ControlInstance(i.Id, i.Created.ToUnixTimeSeconds(), (int)Math.Max(0, Instances.Lifetime.TotalSeconds), [.. i.Players]))
            .ToList();
        return new ControlResponse { Ok = true, Instances = list };
    }

    ControlResponse LeaveTicket(uint ticket)
    {
        if (_tickets.TryGetValue(ticket, out var info))
            Instances.Leave(info.InstanceId, info.Character);
        return new ControlResponse { Ok = true };
    }

    Task HandleGatewayClientAsync(TcpClient tcp) => Program.HandleAsync(tcp, Keyring);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _authListener.Stop(); } catch { }
        try { _controlListener.Stop(); } catch { }
        try { _gatewayListener.Stop(); } catch { }

        foreach (var p in Program.InGame.Keys.ToArray())
            p.Closed = true;

        try { Task.WhenAll(_clientTasks.Concat([_authAcceptLoop, _controlAcceptLoop, _gatewayAcceptLoop])).Wait(TimeSpan.FromSeconds(5)); }
        catch { }

        Program.Outgoing = _previousOutgoing;
        Environment.SetEnvironmentVariable("Game_AUTH_CONTROL_PORT", _previousControlPort);
        Environment.SetEnvironmentVariable("Game_GATEWAY_ENTER", _previousGatewayEnter);

        for (int i = _modules.Count - 1; i >= 0; i--)
        {
            var m = _modules[i];
            GameEventOwners.Release(m.Manifest.Id, GameEventOwners.ModuleRank);
            m.Dispose();
        }

        Game.CombatLifetime = _previousLifetime;
        Program.SetGameLogic(_previousLogic!);
        foreach (var charName in _outgoingByChar.Keys)
            PlayerInventories.Forget(charName);
        if (Saves.IsOpen)
        {
            try { Saves.FlushAll(); } catch { }
            try { Saves.Db.Dispose(); } catch { }
        }
        foreach (string basePath in new[] { _savePath, SaveDatabase.AuthPathFor(_savePath) })
            foreach (string suffix in new[] { "", "-wal", "-shm" })
                try { File.Delete(basePath + suffix); } catch { }
        _cts.Dispose();
    }

    sealed class BenchModuleContext(string id, ConcurrentQueue<string> errors) : IModuleContext, IDisposable
    {
        readonly ModuleLifetime _lifetime = new(id);
        public ModManifest Manifest => new(id, "1.0.0", ModKind.Feature, id == "Game" ? [] : ["Game"], $"{id.ToLowerInvariant()}.dll");
        public IModuleLifetime Lifetime => _lifetime;
        public string Folder => "";
        public void Log(string message) { }
        public T Settings<T>() => JsonSerializer.Deserialize<T>("{}")!;
        public void SaveSettings<T>(T settings) { }
        public void ProvideLeagueRules(Func<LeagueRules> rules) { }
        public void Dispose() => _lifetime.Stop(ex => errors.Enqueue($"{id}: {ex.GetType().Name}: {ex.Message}"));
    }
}

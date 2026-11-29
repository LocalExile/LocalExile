using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// Auth's side of area instances: which instance each ticket belongs to, the live login connection of each in-game
/// character (its session issues the tickets), and the localhost control server the Gateway calls
/// (<see cref="InstanceControl"/>). Docs: Agents/docs/protocol/09-area-change.md.
/// </summary>
sealed class InstanceDirectory(InstanceRegistry registry, AccountService? accounts = null,
    IReadOnlyList<(string Id, ushort Hash16)>? towns = null, Func<string, ushort?>? loginHideout = null,
    TimeProvider? clock = null)
{
    private readonly IReadOnlyList<(string Id, ushort Hash16)> _towns = towns ?? WorldAreaTowns.Default;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public InstanceRegistry Registry => registry;

    /// <summary>Maximum time an issued ticket may wait unredeemed before <c>resolve</c> refuses it.</summary>
    public TimeSpan TicketLifetime { get; init; } = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<uint, TicketInfo> _tickets = new();
    // Each character's latest ticket: a connection closing after its character re-entered the same instance (Instance
    // Manager) must not take it out of that instance.
    private readonly ConcurrentDictionary<string, uint> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LoginLink> _links = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lifecycle = new();
    private GatewayChannel? _gateway;

    /// <summary>True when <paramref name="areaId"/> is a known login town in this Auth instance.</summary>
    public bool IsKnownTown(string areaId) =>
        !string.IsNullOrEmpty(areaId) && _towns.Any(t => string.Equals(t.Id, areaId, StringComparison.Ordinal));

    /// <summary>Persistent reverse NDJSON control link from Gateway to Auth on <see cref="InstanceControl.Port"/>.</summary>
    sealed class GatewayChannel(TcpClient tcp, NetworkStream stream, StreamReader reader) : IDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int _disposed;

        public Task Closed => _closed.Task;

        public async Task<ControlResponse?> CallAsync(ControlRequest request, TimeSpan timeout, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0) return null;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            bool acquired = false;
            try
            {
                await _gate.WaitAsync(linked.Token);
                acquired = true;
                if (Volatile.Read(ref _disposed) != 0) return null;
                byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, InstanceControl.Json) + "\n");
                await stream.WriteAsync(line, linked.Token);
                await stream.FlushAsync(linked.Token);
                string? reply = await reader.ReadLineAsync(linked.Token);
                if (reply is null) { Dispose(); return null; }
                return JsonSerializer.Deserialize<ControlResponse>(reply, InstanceControl.Json);
            }
            catch (OperationCanceledException) when (!acquired)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or JsonException)
            {
                Dispose();
                return null;
            }
            finally
            {
                if (acquired)
                {
                    if (Volatile.Read(ref _disposed) == 0) _gate.Release();
                    else try { _gate.Release(); } catch (ObjectDisposedException) { }
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _closed.TrySetResult();
            try { tcp.Close(); } catch { }
            try { reader.Dispose(); } catch { }
        }
    }

    /// <summary>Notifies the attached Gateway that a new character was created so mods can inspect options and override
    /// starting town, level, or start kit before S→C 0x15 / 0x13 are sent.</summary>
    public async Task<LoginServerSession.CharacterCreatedEffects?> NotifyCharacterCreatedAsync(
        string account, Character character, League league, IReadOnlyDictionary<string, string> options,
        CancellationToken ct = default)
    {
        var channel = Volatile.Read(ref _gateway);
        if (channel is null) return null;
        var request = new ControlRequest
        {
            Op = "character_created",
            Account = account,
            CharacterId = character.Id,
            Character = character.Name,
            Class = (int)character.Class,
            League = league.Name,
            Hardcore = league.Hardcore,
            Ssf = league.Ssf,
            LeagueForm = league.Form,
            CreationOptions = options.Count > 0 ? new Dictionary<string, string>(options, StringComparer.OrdinalIgnoreCase) : null,
        };
        var reply = await channel.CallAsync(request, TimeSpan.FromSeconds(5), ct);
        if (reply is null)
        {
            Interlocked.CompareExchange(ref _gateway, null, channel);
            Console.WriteLine($"[auth] character_created handoff for {character.Name}: gateway channel unavailable; using defaults");
            return null;
        }
        if (!reply.Ok)
        {
            Console.WriteLine($"[auth] character_created handoff for {character.Name} failed: {reply.Error ?? "unknown error"}");
            return null;
        }
        return new LoginServerSession.CharacterCreatedEffects(reply.StartingAreaId, reply.StartingLevel, reply.SuppressStartKit);
    }

    /// <summary>True when <paramref name="character"/> currently has an active login link or live instance presence.</summary>
    public bool IsCharacterActive(string character)
    {
        lock (_lifecycle)
        {
            if (_links.ContainsKey(character)) return true;
            if (_latest.TryGetValue(character, out uint ticket)
                && _tickets.TryGetValue(ticket, out var info)
                && registry.Get(info.Instance) is { } inst
                && inst.Players.Contains(character))
                return true;
            return false;
        }
    }

    public sealed record TicketInfo(string Character, ulong Instance, ushort Area, League? League, CharacterClass Class,
        int Level, Guid? CharacterId, ushort PortraitFrame = 0, DateTimeOffset IssuedUtc = default, bool Redeemed = false);

    /// <summary>A logged-in client's login connection. Writes go through <see cref="SendAsync"/> (the reply loop and the
    /// control server both write).</summary>
    public sealed class LoginLink(NetworkStream stream, ConnectionCiphers ciphers, LoginServerSession session, string peer, Action? close = null)
    {
        private readonly SemaphoreSlim _lock = new(1, 1);
        public LoginServerSession Session => session;
        public string Peer => peer;

        public void Close()
        {
            try { close?.Invoke(); } catch { }
            try { stream.Close(); } catch { }
        }

        public async Task SendAsync(ILoginMessage message)
        {
            await _lock.WaitAsync();
            try
            {
                var logged = message is LoginResult result ? result with { Digest = [], Data = [] } : message;
                Console.WriteLine($"[auth] {peer} => {LoginMessageFormat.Describe(logged)}");
                byte[] wire = LoginMessage.Encode(message);
                ciphers.Send.Process(wire);
                await stream.WriteAsync(wire);
            }
            finally { _lock.Release(); }
        }
    }

    /// <summary>Play (login 0x0e): enter the chosen home, or last town if none; record the ticket and login link.</summary>
    public (ushort Area, uint Ticket) AssignStart(LoginServerSession session, LoginLink link)
    {
        string character = session.CharacterName ?? "?";
        // Explicitly selected homes take precedence; characters without a choice retain town progression.
        var inst = registry.Enter(loginHideout?.Invoke(character) ?? WorldAreaTowns.LoginArea(session.CharacterLastTown, _towns),
            character, session.CharacterLeague?.Name, session.CharacterLeague?.Ssf ?? false, session.CharacterId?.ToString("N"));
        return (inst.AreaHash, NewTicket(session, character, inst, link));
    }

    private uint NewTicket(LoginServerSession session, string character, AreaInstanceState inst, LoginLink? registerLink = null)
    {
        if (accounts is not null)
        {
            var canonical = accounts.FindCharacter(character);
            if (canonical is null ||
                !HardcoreDeathRules.TicketMatches(canonical, session.CharacterId, session.CharacterLeague?.Name))
                throw new InvalidOperationException("The character's league changed; return to character selection");
        }
        uint ticket = session.Keyring.NewTicket();
        var now = _clock.GetUtcNow();
        List<(ulong Instance, string Character)> expiredLeaves = [];
        List<(string Character, LoginLink Link)> clearedLinks = [];
        lock (_lifecycle)
        {
            PruneExpiredUnredeemedLocked(now, expiredLeaves, clearedLinks);
            // Replacing an unredeemed ticket revokes the previous one so abandoned Play attempts cannot leak or replay.
            if (_latest.TryGetValue(character, out uint prevTicket)
                && _tickets.TryGetValue(prevTicket, out var prevInfo)
                && !prevInfo.Redeemed)
            {
                _tickets.TryRemove(prevTicket, out _);
                if (prevInfo.Instance != inst.Id)
                    expiredLeaves.Add((prevInfo.Instance, prevInfo.Character));
            }
            if (registerLink is not null) _links[character] = registerLink;
            _tickets[ticket] = new TicketInfo(character, inst.Id, inst.AreaHash, session.CharacterLeague, session.CharacterClass,
                session.CharacterLevel, session.CharacterId, session.CharacterPortraitFrame, IssuedUtc: now, Redeemed: false);
            _latest[character] = ticket;
        }
        foreach (var (clearedChar, clearedLink) in clearedLinks)
            clearedLink.Session.ClearActiveCharacter(clearedChar);
        foreach (var (instanceId, expiredChar) in expiredLeaves)
            registry.Leave(instanceId, expiredChar);
        Console.WriteLine($"[auth] ticket 0x{ticket:x8}: {character} → instance {inst.Id} (area 0x{inst.AreaHash:x4}, seed {inst.Seed}, {inst.Players.Count} player(s))");
        return ticket;
    }

    private void PruneExpiredUnredeemedLocked(DateTimeOffset now, List<(ulong Instance, string Character)> leaves,
        List<(string Character, LoginLink Link)> clearedLinks)
    {
        foreach (var (id, info) in _tickets.ToArray())
        {
            if (info.Redeemed || now - info.IssuedUtc <= TicketLifetime) continue;
            if (!_tickets.TryRemove(id, out _)) continue;
            if (_latest.TryGetValue(info.Character, out uint latest) && latest == id)
            {
                _latest.TryRemove(info.Character, out _);
                if (_links.TryRemove(info.Character, out var staleLink))
                    clearedLinks.Add((info.Character, staleLink));
                leaves.Add((info.Instance, info.Character));
            }
        }
    }

    public void Forget(LoginLink link)
    {
        List<(ulong Instance, string Character)> unredeemedLeaves = [];
        lock (_lifecycle)
        {
            foreach (var kv in _links.Where(kv => kv.Value == link).ToList())
            {
                _links.TryRemove(kv.Key, out _);
                if (_latest.TryGetValue(kv.Key, out uint ticket)
                    && _tickets.TryGetValue(ticket, out var info)
                    && !info.Redeemed)
                {
                    _latest.TryRemove(kv.Key, out _);
                    _tickets.TryRemove(ticket, out _);
                    unredeemedLeaves.Add((info.Instance, info.Character));
                }
            }
        }
        foreach (var (instanceId, character) in unredeemedLeaves)
            registry.Leave(instanceId, character);
    }

    /// <summary>Serves <see cref="InstanceControl"/> requests on 127.0.0.1.</summary>
    public async Task ServeControlAsync(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Console.WriteLine($"[auth] instance control on 127.0.0.1:{port}");
        while (true)
        {
            var tcp = await listener.AcceptTcpClientAsync();
            _ = Task.Run(async () =>
            {
                bool keepOpen = false;
                try
                {
                    var stream = tcp.GetStream();
                    var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                    string? line = await reader.ReadLineAsync();
                    if (line is null) { reader.Dispose(); return; }
                    ControlRequest? parsed = null;
                    ControlResponse reply;
                    try
                    {
                        parsed = JsonSerializer.Deserialize<ControlRequest>(line, InstanceControl.Json);
                        if (parsed?.Op == "gateway_attach")
                        {
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new ControlResponse { Ok = true }, InstanceControl.Json) + "\n"));
                            await stream.FlushAsync();
                            var channel = new GatewayChannel(tcp, stream, reader);
                            var previous = Interlocked.Exchange(ref _gateway, channel);
                            previous?.Dispose();
                            Console.WriteLine("[auth] gateway control channel attached");
                            keepOpen = true;
                            await channel.Closed;
                            Interlocked.CompareExchange(ref _gateway, null, channel);
                            return;
                        }
                        reply = Handle(parsed!);
                    }
                    catch (Exception ex) { reply = new ControlResponse { Ok = false, Error = ex.Message }; }
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, InstanceControl.Json) + "\n"));
                    reader.Dispose();
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
                finally
                {
                    if (!keepOpen) tcp.Dispose();
                }
            });
        }
    }

    internal ControlResponse Handle(ControlRequest req)
    {
        // A Gateway starting has no connections: whoever its last run had in an instance is gone, and a run that stopped
        // without closing them never sent "leave" (no ticket needed).
        if (req.Op == "gateway_started")
        {
            List<(string Character, LoginLink Link)> clearedLinks;
            lock (_lifecycle)
            {
                clearedLinks = [.. _links.Select(kv => (kv.Key, kv.Value))];
                _links.Clear();
                _latest.Clear();
                _tickets.Clear();
            }
            foreach (var (character, link) in clearedLinks)
                link.Session.ClearActiveCharacter(character);
            int removed = registry.LeaveAll();
            Console.WriteLine($"[auth] gateway started: {removed} player(s) left their instances");
            return new ControlResponse { Ok = true };
        }
        if (!_tickets.TryGetValue(req.Ticket, out var info))
            return new ControlResponse { Ok = false, Error = $"unknown ticket 0x{req.Ticket:x8}" };
        // Dead/migrated characters retain old ticket records only so disconnect cleanup can leave the old instance.
        // Resolve and transfer must use the current committed account record, never a cached login or ticket snapshot.
        if (req.Op is not ("leave" or "logout") && accounts is not null)
        {
            var canonical = accounts.FindCharacter(info.Character);
            if (canonical is null || !HardcoreDeathRules.TicketMatches(canonical, info.CharacterId, info.League?.Name))
                return new ControlResponse { Ok = false, Error = "character is dead or its league has changed" };
        }
        switch (req.Op)
        {
            case "resolve":
            {
                AreaInstanceState? inst;
                string? reject = null;
                LoginLink? expiredLink = null;
                bool leaveExpired = false;
                lock (_lifecycle)
                {
                    if (!_tickets.TryGetValue(req.Ticket, out var current))
                    {
                        reject = $"unknown ticket 0x{req.Ticket:x8}";
                        inst = null;
                    }
                    else if (current.Redeemed)
                    {
                        reject = "ticket already redeemed";
                        inst = null;
                    }
                    else if (!_latest.TryGetValue(current.Character, out uint latest) || latest != req.Ticket)
                    {
                        _tickets.TryRemove(req.Ticket, out _);
                        reject = "ticket is no longer active";
                        inst = null;
                    }
                    else if (_clock.GetUtcNow() - current.IssuedUtc > TicketLifetime)
                    {
                        _tickets.TryRemove(req.Ticket, out _);
                        _latest.TryRemove(current.Character, out _);
                        _links.TryRemove(current.Character, out expiredLink);
                        leaveExpired = true;
                        reject = "ticket expired";
                        inst = null;
                    }
                    else
                    {
                        inst = registry.Get(current.Instance);
                        if (inst is null)
                        {
                            _tickets.TryRemove(req.Ticket, out _);
                            _latest.TryRemove(current.Character, out _);
                            _links.TryRemove(current.Character, out expiredLink);
                            reject = "instance expired";
                        }
                        else
                        {
                            info = current with { Redeemed = true };
                            _tickets[req.Ticket] = info;
                        }
                    }
                }
                if (reject is not null)
                {
                    expiredLink?.Session.ClearActiveCharacter(info.Character);
                    if (leaveExpired) registry.Leave(info.Instance, info.Character);
                    return new ControlResponse { Ok = false, Error = reject };
                }
                // The Gateway resolves a ticket once the client connects to its instance: a town is entered, so it is
                // where the character's next login starts.
                if (inst is { IsTown: true } && _towns.FirstOrDefault(t => t.Hash16 == inst.AreaHash) is { Id: { } town }
                    && accounts?.SetLastTown(info.Character, town) is { Ok: true })
                    Console.WriteLine($"[auth] {info.Character}: last town {town}");
                return new ControlResponse
                {
                    Ok = true, Area = info.Area,
                    Seed = inst!.Seed, Instance = info.Instance, Created = inst.Created.ToUnixTimeMilliseconds(), IsTown = inst.IsTown, Character = info.Character,
                    CharacterId = info.CharacterId,
                    InstanceOwner = inst.Owner,
                    Account = accounts?.FindCharacter(info.Character) is { } owner ? accounts.GetAccount(owner.AccountId)?.Name : null,
                    League = info.League?.Name, Hardcore = info.League?.Hardcore ?? false,
                    Ssf = info.League?.Ssf ?? false, LeagueForm = info.League?.Form,
                    Class = (int)info.Class, Level = info.Level, PortraitFrame = info.PortraitFrame,
                    LastTown = accounts?.FindCharacter(info.Character)?.LastTown is { } last
                        && _towns.FirstOrDefault(t => t.Id == last) is { Id: not null } known ? known.Hash16 : (ushort)0,
                };
            }
            case "list":
            {
                var list = registry.List(req.Area, info.Character, info.League?.Name, info.League?.Ssf ?? false,
                        info.CharacterId?.ToString("N"))
                    .Select(i => new ControlInstance(i.Id, i.Created.ToUnixTimeSeconds(), (int)registry.TimeLeft(i).TotalSeconds, [.. i.Players]))
                    .ToList();
                return new ControlResponse { Ok = true, Area = req.Area, IsTown = registry.IsTown(req.Area), Instances = list };
            }
            case "transfer":
            {
                if (!_links.TryGetValue(info.Character, out var link))
                    return new ControlResponse { Ok = false, Error = $"{info.Character} has no login connection" };
                AreaInstanceState? inst = req.Instance != 0
                    ? registry.EnterExisting(req.Instance, info.Character, info.League?.Name, info.League?.Ssf ?? false,
                        req.Area, info.CharacterId?.ToString("N"))
                    : !string.IsNullOrWhiteSpace(req.Owner)
                        && !string.Equals(req.Owner, info.Character, StringComparison.OrdinalIgnoreCase)
                        ? registry.EnterPersonal(req.Area, info.Character, req.Owner, info.League?.Name, info.League?.Ssf ?? false,
                            info.CharacterId?.ToString("N"))
                    : req.New ? registry.EnterNew(req.Area, info.Character, info.League?.Name, info.League?.Ssf ?? false,
                        info.CharacterId?.ToString("N"), req.Seed)
                    : registry.Enter(req.Area, info.Character, info.League?.Name, info.League?.Ssf ?? false,
                        info.CharacterId?.ToString("N"));
                if (inst is null) return new ControlResponse { Ok = false, Error = $"instance {req.Instance} unavailable in this league" };
                // The Gateway hands the ticket to the client in 0x27: in game the client ignores login 0x14.
                uint ticket = NewTicket(link.Session, info.Character, inst);
                return new ControlResponse
                {
                    Ok = true, Area = inst.AreaHash, Instance = inst.Id, Created = inst.Created.ToUnixTimeMilliseconds(),
                    Seed = inst.Seed, IsTown = inst.IsTown, Ticket = ticket,
                };
            }
            case "set_level":
            {
                if (accounts is null) return new ControlResponse { Ok = false, Error = "no account store" };
                var r = accounts.SetLevel(info.Character, req.Level);
                if (!r.Ok) return new ControlResponse { Ok = false, Error = r.Error.ToString() };
                // This ticket and the next ones (area changes) carry the new level.
                lock (_lifecycle)
                {
                    if (_tickets.TryGetValue(req.Ticket, out var current))
                        _tickets[req.Ticket] = current with { Level = req.Level };
                    if (_links.TryGetValue(info.Character, out var link)) link.Session.CharacterLevel = req.Level;
                }
                Console.WriteLine($"[auth] {info.Character} set to level {req.Level}");
                return new ControlResponse { Ok = true, Character = info.Character, Level = req.Level };
            }
            case "set_portrait":
            {
                if (accounts is null) return new ControlResponse { Ok = false, Error = "no account store" };
                var r = accounts.SetPortrait(info.Character, req.Portrait);
                if (!r.Ok) return new ControlResponse { Ok = false, Error = r.Error.ToString() };
                Console.WriteLine($"[auth] {info.Character}: portrait {req.Portrait}");
                return new ControlResponse { Ok = true, Character = info.Character };
            }
            case "set_portrait_frame":
            {
                if (accounts is null) return new ControlResponse { Ok = false, Error = "no account store" };
                // The login session keeps the old frame: as the pick's message says, it applies after logging in again.
                var r = accounts.SetPortraitFrame(info.Character, req.PortraitFrame);
                if (!r.Ok) return new ControlResponse { Ok = false, Error = r.Error.ToString() };
                Console.WriteLine($"[auth] {info.Character}: portrait frame {req.PortraitFrame}");
                return new ControlResponse { Ok = true, Character = info.Character };
            }
            case "leave":
            {
                LoginLink? leftLink = null;
                bool skipRegistryLeave = false;
                lock (_lifecycle)
                {
                    _tickets.TryRemove(req.Ticket, out _);
                    if (_latest.TryGetValue(info.Character, out uint latest) && latest != req.Ticket)
                    {
                        if (_tickets.TryGetValue(latest, out var now) && now.Instance == info.Instance)
                            skipRegistryLeave = true;
                    }
                    else
                    {
                        _latest.TryRemove(info.Character, out _);
                        _links.TryRemove(info.Character, out leftLink);
                    }
                }
                if (skipRegistryLeave) return new ControlResponse { Ok = true };
                leftLink?.Session.ClearActiveCharacter(info.Character);
                registry.Leave(info.Instance, info.Character);
                return new ControlResponse { Ok = true };
            }
            case "logout":
            {
                LoginLink? logoutLink;
                (ulong Instance, string Character)? unredeemed = null;
                lock (_lifecycle)
                {
                    if (_latest.TryRemove(info.Character, out uint latest)
                        && latest != req.Ticket
                        && _tickets.TryGetValue(latest, out var latestInfo)
                        && !latestInfo.Redeemed)
                    {
                        _tickets.TryRemove(latest, out _);
                        unredeemed = (latestInfo.Instance, latestInfo.Character);
                    }
                    _links.TryRemove(info.Character, out logoutLink);
                }
                if (unredeemed is { } u) registry.Leave(u.Instance, u.Character);
                if (logoutLink is not null)
                {
                    logoutLink.Session.ClearActiveCharacter(info.Character);
                    Console.WriteLine($"[auth] {info.Character}: logout requested by instance; closing login connection {logoutLink.Peer}");
                    logoutLink.Close();
                }
                return new ControlResponse { Ok = true };
            }
            default:
                return new ControlResponse { Ok = false, Error = $"unknown op {req.Op}" };
        }
    }
}

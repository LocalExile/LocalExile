using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests.Harness;

/// <summary>
/// Headless simulated binary PoE client speaking the real TCP protocol against Auth (<see cref="LoginServerSession"/>)
/// and Gateway (<see cref="Program.HandleAsync"/>): DH2+DSA+Salsa20 login, SipHash-2-4 opening digest, 0x0f/0x0e -> 0x11
/// Salsa20 switch, 0x1d area instance, 0x7d area generated, 0x1b/0x1c ticks with HNC side-channel decryption,
/// 0x2b7 lockstep frames, movement, skills, gems, items, NPCs, stash, Pantheon, party co-op, and clean disconnect.
/// </summary>
internal sealed class SimulatedPoEClient(InProcessServerStack stack) : IAsyncDisposable
{
    TcpClient? _authTcp;
    NetworkStream? _authStream;
    ConnectionCiphers? _authCiphers;
    readonly LoginMessageStream _authIncoming = new(LoginDirection.ServerToClient);

    TcpClient? _gwTcp;
    NetworkStream? _gwStream;
    ConnectionCiphers? _gwCiphers;
    ConnectionCiphers? _hncCiphers;
    CancellationTokenSource? _gwReadCts;
    Task? _gwReadLoop;

    readonly MemoryStream _decryptedWire = new();
    readonly Lock _wireLock = new();
    readonly List<Action> _wireWaiters = [];
    long _decryptedWireBytes;

    public string? AccountName { get; private set; }
    public string? CharacterName { get; private set; }
    public InstanceInfo? LastAssignment { get; private set; }
    public DecodedAreaInstance? CurrentArea { get; private set; }
    public long DecryptedWireBytes => Volatile.Read(ref _decryptedWireBytes);

    public sealed record DecodedAreaInstance(uint InstanceId, ushort AreaHash, string LeagueText, uint Seed, byte Level);

    public byte[] SnapshotDecryptedWire()
    {
        lock (_wireLock) return _decryptedWire.ToArray();
    }

    // ---- Auth phase (real TCP + DH2 + DSA + Salsa20) ----

    public async Task<LoginResult> LoginAsync(string account, string password, bool autoRegister = true)
    {
        if (autoRegister && stack.Accounts.Register(account, password) is { Ok: false, Error: var err }
            && err != GameServer.Core.Accounts.AuthError.NameTaken)
            throw new InvalidOperationException($"Account registration failed: {err}");

        _authTcp = new TcpClient { NoDelay = true };
        await _authTcp.ConnectAsync(IPAddress.Loopback, stack.AuthPort).ConfigureAwait(false);
        _authStream = _authTcp.GetStream();

        var handshake = new ClientHandshake(stack.ClientStaticPrivate, stack.LoginKeys.ServerStaticPublic, stack.ClientVerifyKey);
        await _authStream.WriteAsync(handshake.Hello()).ConfigureAwait(false);

        byte[] buf = new byte[64 * 1024];
        int have = 0;
        KeyExchange? serverHello;
        int used;
        while (!KeyExchange.TryDecode(buf.AsSpan(0, have), out serverHello, out used))
        {
            int n = await _authStream.ReadAsync(buf.AsMemory(have)).ConfigureAwait(false);
            if (n == 0) throw new IOException("Auth closed during 0x0002 key exchange");
            have += n;
        }
        _authCiphers = handshake.Complete(serverHello!);
        if (have > used)
        {
            byte[] rest = buf[used..have];
            _authCiphers.Receive.Process(rest);
            _authIncoming.Push(rest);
        }

        byte[] pwHash = SHA256.HashData(Encoding.Unicode.GetBytes(password));
        var login = new AccountLogin(2, account, new byte[32], pwHash, new byte[32], false, false, 0x40, 0);
        await SendAuthAsync(login).ConfigureAwait(false);

        var result = await ReadAuthMessageAsync<LoginResult>().ConfigureAwait(false);
        if (result.Result == LoginServerSession.ResultOk) AccountName = result.AccountName;
        return result;
    }

    public async Task<CreateCharacterResult> CreateCharacterAsync(string name, string league = "Standard", string startState = "DexDefault")
    {
        await SendAuthAsync(new CreateCharacter(name, league, 0, 0, startState, new byte[32])).ConfigureAwait(false);
        return await ReadAuthMessageAsync<CreateCharacterResult>().ConfigureAwait(false);
    }

    public async Task<InstanceInfo> PlayAsync(string characterName)
    {
        // Request character list (0x18), locate the character's index, then send Play (0x0e).
        await SendAuthAsync(new EmptyMessage(0x18)).ConfigureAwait(false);
        var list = await ReadAuthMessageAsync<List15>().ConfigureAwait(false);
        int idx = -1;
        for (int i = 0; i < list.Entries.Count; i++)
            if (string.Equals(list.Entries[i].Name, characterName, StringComparison.OrdinalIgnoreCase))
            { idx = i; break; }
        if (idx < 0)
            throw new InvalidOperationException($"Character '{characterName}' not found in S->C 0x15 character list.");

        CharacterName = list.Entries[idx].Name;
        await SendAuthAsync(new U8U32(0x40, (uint)idx)).ConfigureAwait(false);
        var info = await ReadAuthMessageAsync<InstanceInfo>().ConfigureAwait(false);
        LastAssignment = info;
        return info;
    }

    async Task SendAuthAsync(ILoginMessage message)
    {
        byte[] wire = LoginMessage.Encode(message);
        _authCiphers!.Send.Process(wire);
        await _authStream!.WriteAsync(wire).ConfigureAwait(false);
    }

    readonly Queue<ILoginMessage> _authQueue = new();

    async Task<T> ReadAuthMessageAsync<T>(TimeSpan? timeout = null) where T : class, ILoginMessage
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        byte[] buf = new byte[16 * 1024];
        while (true)
        {
            while (_authQueue.Count > 0)
                if (_authQueue.Dequeue() is T matched) return matched;
            int n = await _authStream!.ReadAsync(buf, cts.Token).ConfigureAwait(false);
            if (n == 0) throw new IOException($"Auth closed while waiting for {typeof(T).Name}");
            byte[] chunk = buf[..n];
            _authCiphers!.Receive.Process(chunk);
            foreach (var m in _authIncoming.Push(chunk)) _authQueue.Enqueue(m);
        }
    }

    // ---- Gateway phase (real TCP + 0x0f/0x0e + 0x11 Salsa20 + HNC + AreaFrames) ----

    public async Task<DecodedAreaInstance> ConnectGatewayAsync(InstanceInfo info, TimeSpan? timeout = null)
    {
        await DisconnectGatewayAsync().ConfigureAwait(false);
        LastAssignment = info;

        _gwTcp = new TcpClient { NoDelay = true };
        await _gwTcp.ConnectAsync(IPAddress.Loopback, info.U16_30).ConfigureAwait(false);
        _gwStream = _gwTcp.GetStream();

        // Plaintext opening: 0x000F ticket (6 bytes) + 0x000E hello with SipHash-2-4 digest (24 bytes) = 30 bytes.
        uint nowUnix = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        byte[] digest = InstanceProtocol.ComputeOpeningDigest(info.Data8, nowUnix);
        byte[] opening = new LoginWriter()
            .U16(InstanceProtocol.TicketId).U32(info.U32_38)
            .U16(InstanceProtocol.HelloId).Fixed(digest, 12).U32(info.U32_34).U32(0).U8(0x40).U8(0)
            .ToArray();
        if (opening.Length != InstanceProtocol.OpeningLength)
            throw new InvalidOperationException($"Unexpected opening length {opening.Length}");
        await _gwStream.WriteAsync(opening).ConfigureAwait(false);

        // Read plaintext S->C 0x0011 (StartEncryption).
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        byte[] startEnc = new byte[2];
        await ReadExactAsync(_gwStream, startEnc, cts.Token).ConfigureAwait(false);
        ushort encId = BinaryPrimitives.ReadUInt16BigEndian(startEnc);
        if (encId != InstanceProtocol.StartEncryptionId)
            throw new InvalidDataException($"Expected 0x0011 StartEncryption, got 0x{encId:x4}");

        // Switch both directions to real Salsa20 keyed by the 64-byte instance key from Auth 0x14.
        _gwCiphers = new ConnectionCiphers(info.Key64, isClient: true);
        _hncCiphers = HncSender.Pair(info.Key64, isClient: true);

        // Start background decrypted reader loop for the live Gateway socket.
        _gwReadCts = new CancellationTokenSource();
        _gwReadLoop = Task.Run(() => ReadGatewayLoopAsync(_gwStream, _gwCiphers, _gwReadCts.Token));

        // Wait for the real S->C 0x001D AreaInstance packet on the wire and verify exact header decode.
        var areaPacket = await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.AreaInstanceId, timeout)
            .ConfigureAwait(false);
        // Wait until at least the 0x1d bytes have arrived & been decrypted on the real TCP socket.
        await WaitForDecryptedWireBytesAsync(areaPacket.Bytes.Length, timeout).ConfigureAwait(false);
        byte[] wireHead = SnapshotDecryptedWire();
        if (!wireHead.AsSpan(0, areaPacket.Bytes.Length).SequenceEqual(areaPacket.Bytes))
            throw new InvalidDataException("Decrypted TCP 0x001D bytes did not match Gateway plaintext — Salsa20 stream mismatch!");

        var reader = new LoginReader(wireHead.AsSpan(2));
        uint instanceId = reader.U32();
        ushort areaHash = reader.U16();
        string leagueText = reader.WStr();
        uint seed = reader.U32();
        reader.U8(); reader.U8(); reader.U8(); reader.U8(); // B1e, B20, B1f, B24
        reader.U8(); reader.U8(); reader.U8();              // 3 flag bytes
        byte level = reader.U8();
        CurrentArea = new DecodedAreaInstance(instanceId, areaHash, leagueText, seed, level);
        return CurrentArea;
    }

    async Task ReadGatewayLoopAsync(NetworkStream stream, ConnectionCiphers ciphers, CancellationToken ct)
    {
        byte[] buf = new byte[64 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n == 0) break;
                ciphers.Receive.Process(buf.AsSpan(0, n));
                Action[] notify;
                lock (_wireLock)
                {
                    _decryptedWire.Write(buf, 0, n);
                    notify = [.. _wireWaiters];
                }
                Interlocked.Add(ref _decryptedWireBytes, n);
                foreach (var cb in notify) cb();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException) { }
    }

    public async Task WaitForDecryptedWireBytesAsync(long minBytes, TimeSpan? timeout = null)
    {
        if (DecryptedWireBytes >= minBytes) return;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (DecryptedWireBytes >= minBytes) tcs.TrySetResult();
        }
        lock (_wireLock)
        {
            if (DecryptedWireBytes >= minBytes) return;
            _wireWaiters.Add(Check);
        }
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
            using var reg = cts.Token.Register(() => tcs.TrySetException(
                new TimeoutException($"Expected >= {minBytes} decrypted wire bytes, received {DecryptedWireBytes}.")));
            await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_wireLock) _wireWaiters.Remove(Check);
        }
    }

    /// <summary>Waits for a real S->C 0x001C Pong packet on the decrypted TCP stream starting at <paramref name="fromOffset"/>
    /// and verifies that its 4-byte HNC carrier decrypts to idle zero bytes.</summary>
    public async Task WaitForPongWithValidHncAsync(long fromOffset, TimeSpan? timeout = null)
    {
        // Peek the next expected 4-byte idle HNC carrier without advancing _hncCiphers until matched.
        byte[] expectedHnc = new byte[4];
        bool TryFindPong()
        {
            byte[] wire = SnapshotDecryptedWire();
            int start = (int)Math.Min(fromOffset, wire.Length);
            for (int i = start; i + 10 <= wire.Length; i++)
            {
                if (wire[i] != 0x00 || wire[i + 1] != 0x1c) continue;
                uint carrier = BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(i + 6, 4));
                byte[] hncBytes = HncSender.CarrierBytes(carrier);
                // Compare against a fresh peek using the keystream of _hncCiphers.
                var probe = HncSender.Pair(LastAssignment!.Key64, isClient: true);
                byte[] skip = new byte[4];
                for (int k = 0; k < _hncPongCount; k++)
                {
                    Array.Clear(skip);
                    probe.Receive.Process(skip);
                }
                probe.Receive.Process(hncBytes);
                if (hncBytes[0] == 0 && hncBytes[1] == 0 && hncBytes[2] == 0 && hncBytes[3] == 0)
                {
                    // Advance the persistent client HNC decryptor in lockstep.
                    expectedHnc.AsSpan().Clear();
                    _hncCiphers!.Receive.Process(expectedHnc);
                    _hncPongCount++;
                    return true;
                }
            }
            return false;
        }

        if (TryFindPong()) return;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (TryFindPong()) tcs.TrySetResult();
        }
        lock (_wireLock)
        {
            if (TryFindPong()) return;
            _wireWaiters.Add(Check);
        }
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
            using var reg = cts.Token.Register(() => tcs.TrySetException(
                new TimeoutException("Timed out waiting for S->C 0x001C Pong with valid HNC idle carrier on decrypted TCP wire.")));
            await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_wireLock) _wireWaiters.Remove(Check);
        }
    }

    int _hncPongCount;

    // ---- Encrypted C->S packet senders ----

    public async Task SendEncryptedAsync(byte[] plaintext)
    {
        byte[] copy = plaintext.ToArray();
        _gwCiphers!.Send.Process(copy);
        await _gwStream!.WriteAsync(copy).ConfigureAwait(false);
    }

    public Task SendAreaGeneratedAsync(uint tileHash = 0x11223344, uint doodadHash = 0x55667788) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.AreaGeneratedId).U32(tileHash).U32(doodadHash).ToArray());

    public Task SendTickAsync(byte counter) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.TickId).U8(counter).U32(0).ToArray());

    public Task SendLockstepMoveStartAsync(int dx, int dy, ushort skillId = 0x2909, ushort flags = 0x0400, byte extra = 0) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepMoveStartId).U32(unchecked((uint)dx)).U32(unchecked((uint)dy)).U16(skillId).U16(flags).U8(extra).ToArray());

    public Task SendLockstepMoveUpdateAsync(int dx, int dy) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepMoveUpdateId).U32(unchecked((uint)dx)).U32(unchecked((uint)dy)).ToArray());

    public Task SendLockstepMoveStopAsync() =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepMoveStopId).ToArray());

    public Task SendBindSkillAsync(byte slot, ushort skillId) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.BindSkillId).U8(slot).U16(skillId).ToArray());

    public Task SendUseFlaskAsync(uint slot) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceItems.UseFlaskId).U32(slot).ToArray());

    public Task SendRequestStashTabAsync(ushort tabIndex, byte kind = 0) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceStash.RequestTabId).U16(tabIndex).U8(kind).ToArray());

    public Task SendChoosePantheonAsync(byte godWire) =>
        SendEncryptedAsync(InstancePantheon.ChooseGod(godWire));

    public Task SendPartyInviteAsync(string targetCharacter) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceSocial.PartyInviteId).WStr(targetCharacter).ToArray());

    public Task SendPartyAcceptAsync(uint partyId) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceSocial.PartyAcceptId).U32(partyId).ToArray());

    public async Task ExitToCharacterSelectAsync(TimeSpan? timeout = null)
    {
        await SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.ExitToCharacterSelectId).ToArray()).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceTransfer.ChangeAreaId, timeout).ConfigureAwait(false);
        await SendEncryptedAsync(new LoginWriter().U16(InstanceTransfer.LeaveAreaAckId).U16(0).ToArray()).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.DisconnectId, timeout).ConfigureAwait(false);
    }

    /// <summary>Completes initial area entry: sends 0x7d AreaGenerated and 0x1b Tick, then waits for 0x21 EnterArea,
    /// 0x1c Pong (verifying HNC idle decryption directly off the decrypted TCP wire), and at least one 0x2b7 lockstep frame.</summary>
    public async Task EnterAreaAndVerifyFramesAsync(TimeSpan? timeout = null)
    {
        await SendAreaGeneratedAsync().ConfigureAwait(false);
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.EnterAreaId, timeout).ConfigureAwait(false);

        long beforeTickOffset = DecryptedWireBytes;
        await SendTickAsync(1).ConfigureAwait(false);
        await WaitForPongWithValidHncAsync(beforeTickOffset, timeout).ConfigureAwait(false);

        // Lockstep client receives AreaFrames 0x2b7 frame-end packets on the wire.
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.FrameEndId, timeout).ConfigureAwait(false);
    }

    static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) throw new IOException("Socket closed before expected bytes arrived.");
            read += n;
        }
    }

    public async Task DisconnectGatewayAsync()
    {
        if (_gwReadCts is not null)
        {
            await _gwReadCts.CancelAsync().ConfigureAwait(false);
            _gwReadCts.Dispose();
            _gwReadCts = null;
        }
        try { _gwStream?.Dispose(); } catch { }
        try { _gwTcp?.Dispose(); } catch { }
        _gwStream = null;
        _gwTcp = null;
        if (_gwReadLoop is not null)
        {
            try { await _gwReadLoop.ConfigureAwait(false); } catch { }
            _gwReadLoop = null;
        }
        lock (_wireLock) _decryptedWire.SetLength(0);
        Volatile.Write(ref _decryptedWireBytes, 0);
        _hncPongCount = 0;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectGatewayAsync().ConfigureAwait(false);
        try { _authStream?.Dispose(); } catch { }
        try { _authTcp?.Dispose(); } catch { }
        _authStream = null;
        _authTcp = null;
    }
}

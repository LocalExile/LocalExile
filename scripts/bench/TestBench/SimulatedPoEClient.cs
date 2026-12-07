using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace LocalExile.TestBench;

/// <summary>
/// Headless binary PoE 3.29.3c/d client speaking the real encrypted TCP protocol against
/// <see cref="InProcessServerStack"/> in both Lockstep and Predictive modes.
/// </summary>
internal sealed class SimulatedPoEClient(InProcessServerStack stack) : IAsyncDisposable
{
    TcpClient? _authTcp;
    NetworkStream? _authStream;
    ConnectionCiphers? _authCiphers;
    readonly LoginMessageStream _authIncoming = new(LoginDirection.ServerToClient);
    readonly Queue<ILoginMessage> _authQueue = new();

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
    int _hncPongCount;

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

    public async Task<DecodedAreaInstance> ConnectGatewayAsync(InstanceInfo info, TimeSpan? timeout = null)
    {
        await DisconnectGatewayAsync().ConfigureAwait(false);
        LastAssignment = info;
        if (!string.IsNullOrEmpty(CharacterName))
            stack.ClearOutgoing(CharacterName);

        _gwTcp = new TcpClient { NoDelay = true };
        await _gwTcp.ConnectAsync(IPAddress.Loopback, info.U16_30).ConfigureAwait(false);
        _gwStream = _gwTcp.GetStream();

        uint nowUnix = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        byte[] digest = InstanceProtocol.ComputeOpeningDigest(info.Data8, nowUnix);
        byte[] opening = new LoginWriter()
            .U16(InstanceProtocol.TicketId).U32(info.U32_38)
            .U16(InstanceProtocol.HelloId).Fixed(digest, 12).U32(info.U32_34).U32(0).U8(0x40).U8(0)
            .ToArray();
        await _gwStream.WriteAsync(opening).ConfigureAwait(false);

        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        byte[] startEnc = new byte[2];
        await ReadExactAsync(_gwStream, startEnc, cts.Token).ConfigureAwait(false);
        ushort encId = BinaryPrimitives.ReadUInt16BigEndian(startEnc);
        if (encId != InstanceProtocol.StartEncryptionId)
            throw new InvalidDataException($"Expected 0x0011 StartEncryption, got 0x{encId:x4}");

        _gwCiphers = new ConnectionCiphers(info.Key64, isClient: true);
        _hncCiphers = HncSender.Pair(info.Key64, isClient: true);

        _gwReadCts = new CancellationTokenSource();
        _gwReadLoop = Task.Run(() => ReadGatewayLoopAsync(_gwStream, _gwCiphers, _gwReadCts.Token));

        var areaPacket = await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.AreaInstanceId, timeout)
            .ConfigureAwait(false);
        await WaitForDecryptedWireBytesAsync(areaPacket.Bytes.Length, timeout).ConfigureAwait(false);
        byte[] wireHead = SnapshotDecryptedWire();
        if (!wireHead.AsSpan(0, areaPacket.Bytes.Length).SequenceEqual(areaPacket.Bytes))
            throw new InvalidDataException("Decrypted TCP 0x001D bytes did not match Gateway plaintext (Salsa20 mismatch).");

        var reader = new LoginReader(wireHead.AsSpan(2));
        uint instanceId = reader.U32();
        ushort areaHash = reader.U16();
        string leagueText = reader.WStr();
        uint seed = reader.U32();
        reader.U8(); reader.U8(); reader.U8(); reader.U8();
        reader.U8(); reader.U8(); reader.U8();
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

    public async Task WaitForPongWithValidHncAsync(long fromOffset, TimeSpan? timeout = null)
    {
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
                new TimeoutException("Timed out waiting for S->C 0x001C Pong with valid HNC idle carrier.")));
            await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_wireLock) _wireWaiters.Remove(Check);
        }
    }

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

    // Lockstep packets (sets connection to Lockstep mode)
    public Task SendLockstepMoveStartAsync(int dx, int dy, ushort skillId = 0x2909, ushort flags = 0x0400, byte extra = 0) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepMoveStartId)
            .U32(unchecked((uint)dx)).U32(unchecked((uint)dy)).U16(skillId).U16(flags).U8(extra).ToArray());

    public Task SendLockstepMoveUpdateAsync(int dx, int dy) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepMoveUpdateId)
            .U32(unchecked((uint)dx)).U32(unchecked((uint)dy)).ToArray());

    public Task SendLockstepMoveStopAsync() =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepMoveStopId).ToArray());

    public Task SendLockstepUseOnObjectAsync(uint objectId, ushort skillId = 0x0266, ushort flags = 0x0400, byte extra = 0) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.LockstepUseOnObjectId)
            .U32(objectId).U16(skillId).U16(flags).U8(extra).ToArray());

    // Predictive packets (sets connection to Predictive mode)
    public Task SendPredictiveSkillAtLocationAsync(int x, int y, ushort skillId = 0x2909, ushort sequence = 1, ushort flags = 0x0400) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.UseSkillAtLocationId)
            .U32(unchecked((uint)x)).U32(unchecked((uint)y)).U16(skillId).U16(sequence).U16(flags).ToArray());

    public Task SendPredictiveUseOnObjectAsync(uint objectId, ushort skillId = 0x0266, ushort sequence = 1, ushort flags = 0x0400) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceTransfer.UseSkillOnObjectId)
            .U32(objectId).U16(skillId).U16(sequence).U16(flags).ToArray());

    // Shared gameplay packets
    public Task SendBindSkillAsync(byte slot, ushort skillId) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.BindSkillId).U8(slot).U16(skillId).ToArray());

    public Task SendSwapWeaponsAsync(byte desiredSet) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.SwapWeaponsId).U8(desiredSet).ToArray());

    public Task SendPickUpItemAsync(uint inventoryId, uint itemId) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceItems.PickUpItemId)
            .U32(inventoryId).U32(itemId).U8(0).U8(0).U8(0).ToArray());

    public Task SendPlaceItemAsync(uint inventoryId, uint x, uint y) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceItems.PlaceItemId)
            .U32(inventoryId).U32(x).U32(y).U8(0).U8(0).U8(0).U8(0).ToArray());

    public Task SendSocketGemAsync(uint inventoryId, uint itemId, uint socket) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceItems.SocketGemId)
            .U32(inventoryId).U32(itemId).U32(socket).U8(0).U8(0).ToArray());

    public Task SendUnsocketGemAsync(uint inventoryId, uint itemId, uint socket) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceItems.UnsocketGemId)
            .U32(inventoryId).U32(itemId).U32(socket).U8(0).U8(0).U8(0).ToArray());

    public Task SendUseFlaskAsync(uint slot) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceItems.UseFlaskId).U32(slot).ToArray());

    public Task SendRequestStashTabAsync(ushort tabIndex, byte kind = 0) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceStash.RequestTabId).U16(tabIndex).U8(kind).ToArray());

    public Task SendNpcDialogueCloseAsync() =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceNpcs.DialogueClosedId).ToArray());

    public Task SendChoosePantheonAsync(byte godWire) =>
        SendEncryptedAsync(InstancePantheon.ChooseGod(godWire));

    public Task SendPartyInviteAsync(string targetCharacter) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceSocial.PartyInviteId).WStr(targetCharacter).ToArray());

    public Task SendPartyAcceptAsync(uint partyId) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceSocial.PartyAcceptId).U32(partyId).ToArray());

    public Task SendPartyLeaveAsync() =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceSocial.PartyLeaveId).ToArray());

    public Task SendWaypointTravelAsync(ushort areaHash, bool newInstance = false) =>
        SendEncryptedAsync(new LoginWriter().U16(InstanceWaypoints.TravelId).U16(areaHash).U8((byte)(newInstance ? 1 : 0)).ToArray());

    public async Task ExitToCharacterSelectAsync(TimeSpan? timeout = null)
    {
        await SendEncryptedAsync(new LoginWriter().U16(InstanceProtocol.ExitToCharacterSelectId).ToArray()).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceTransfer.ChangeAreaId, timeout).ConfigureAwait(false);
        await SendEncryptedAsync(new LoginWriter().U16(InstanceTransfer.LeaveAreaAckId).U16(0).ToArray()).ConfigureAwait(false);
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.DisconnectId, timeout).ConfigureAwait(false);
    }

    public async Task EnterAreaAndVerifyFramesAsync(TimeSpan? timeout = null, bool expectLockstepFrames = true)
    {
        await SendAreaGeneratedAsync().ConfigureAwait(false);
        await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.EnterAreaId, timeout).ConfigureAwait(false);

        long beforeTickOffset = DecryptedWireBytes;
        await SendTickAsync(1).ConfigureAwait(false);
        await WaitForPongWithValidHncAsync(beforeTickOffset, timeout).ConfigureAwait(false);

        if (expectLockstepFrames)
            await stack.WaitForOutgoingAsync(CharacterName!, p => p.Id == InstanceProtocol.FrameEndId, timeout).ConfigureAwait(false);
    }

    /// <summary>Abruptly kills the Gateway TCP socket without sending 0x0054 exit (simulates crash / network drop).</summary>
    public async Task DropGatewayAbruptlyAsync()
    {
        try { _gwTcp?.Client.LingerState = new LingerOption(true, 0); } catch { }
        await DisconnectGatewayAsync().ConfigureAwait(false);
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

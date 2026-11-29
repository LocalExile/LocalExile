using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Core.Tests;

public sealed class AuthTicketAndStreamTests
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now.UtcTicks;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    static AccountLogin LoginRequest(string name, string password) =>
        new(2, name, new byte[32], AccountService.ClientPasswordDigest(password), new byte[32], false, false, 0x40, 0);

    [Fact]
    public async Task Auth_tickets_are_single_use_evicted_on_leave_expire_and_reset_on_gateway_start()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"auth-tickets-{Guid.NewGuid():N}");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var peer = await listener.AcceptTcpClientAsync();
        var db = new SaveDatabase(Path.Combine(folder, "saves.db"));
        try
        {
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
            var registry = new InstanceRegistry();
            var store = new SqliteAccountStore(db);
            var accounts = new AccountService(store);
            var account = accounts.Register("ticketuser", "pw1234").Value!;
            accounts.CreateCharacter(account.Id, "TicketHero", CharacterClass.Witch, "Standard");
            var directory = new InstanceDirectory(registry, accounts, clock: clock);

            InstanceDirectory.LoginLink? link = null;
            var session = new LoginServerSession(accounts)
            {
                IsCharacterActive = directory.IsCharacterActive,
                Assign = s => directory.AssignStart(s, link!),
            };
            link = new InstanceDirectory.LoginLink(peer.GetStream(), session.Keyring.Ciphers(1), session, "test-1");
            session.Handle(LoginRequest(account.Name, "pw1234"));

            // 1. Single-use ticket redemption: first resolve succeeds, immediate replay is refused.
            var play1 = Assert.IsType<InstanceInfo>(Assert.Single(session.Handle(new U8U32(0, 0))));
            var res1 = directory.Handle(new() { Op = "resolve", Ticket = play1.U32_38 });
            Assert.True(res1.Ok);
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = play1.U32_38 }).Ok);

            // 2. Nearest legitimate flow: area transfer issues a fresh ticket, old ticket is evicted on leave,
            //    and re-entering the same instance keeps the player in that instance.
            var xfer = directory.Handle(new() { Op = "transfer", Ticket = play1.U32_38, Area = 0x2222 });
            Assert.True(xfer.Ok);
            Assert.NotEqual(play1.U32_38, xfer.Ticket);
            Assert.True(directory.Handle(new() { Op = "resolve", Ticket = xfer.Ticket }).Ok);
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = xfer.Ticket }).Ok);
            Assert.True(directory.Handle(new() { Op = "leave", Ticket = play1.U32_38 }).Ok);
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = play1.U32_38 }).Ok);
            Assert.True(directory.IsCharacterActive("TicketHero"));

            var sameInst = directory.Handle(new() { Op = "transfer", Ticket = xfer.Ticket, Area = 0x2222, Instance = xfer.Instance });
            Assert.True(sameInst.Ok);
            Assert.True(directory.Handle(new() { Op = "resolve", Ticket = sameInst.Ticket }).Ok);
            Assert.True(directory.Handle(new() { Op = "leave", Ticket = xfer.Ticket }).Ok);
            Assert.Contains("TicketHero", registry.Get(xfer.Instance)!.Players);

            // 3. Logout + leave invalidates the ticket permanently (no post-logout replay / active-delete bypass).
            Assert.True(directory.Handle(new() { Op = "logout", Ticket = sameInst.Ticket }).Ok);
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = sameInst.Ticket }).Ok);
            Assert.True(directory.Handle(new() { Op = "leave", Ticket = sameInst.Ticket }).Ok);
            Assert.False(directory.IsCharacterActive("TicketHero"));
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = sameInst.Ticket }).Ok);

            // 4. Closing the login link before redemption revokes the unredeemed ticket and clears active state.
            var play2 = Assert.IsType<InstanceInfo>(Assert.Single(session.Handle(new U8U32(0, 0))));
            Assert.True(directory.IsCharacterActive("TicketHero"));
            directory.Forget(link);
            Assert.False(directory.IsCharacterActive("TicketHero"));
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = play2.U32_38 }).Ok);

            // 5. Unredeemed tickets expire after TicketLifetime.
            var play3 = Assert.IsType<InstanceInfo>(Assert.Single(session.Handle(new U8U32(0, 0))));
            clock.Advance(directory.TicketLifetime + TimeSpan.FromSeconds(1));
            var expired = directory.Handle(new() { Op = "resolve", Ticket = play3.U32_38 });
            Assert.False(expired.Ok);
            Assert.False(directory.IsCharacterActive("TicketHero"));

            // Retrying Play after a timeout keeps the new town membership and can transfer normally.
            var olderPlay = Assert.IsType<InstanceInfo>(Assert.Single(session.Handle(new U8U32(0, 0))));
            Assert.True(directory.Handle(new() { Op = "resolve", Ticket = olderPlay.U32_38 }).Ok);
            session.Handle(new U8U32(0, 0));
            clock.Advance(directory.TicketLifetime + TimeSpan.FromSeconds(1));
            var play4 = Assert.IsType<InstanceInfo>(Assert.Single(session.Handle(new U8U32(0, 0))));
            Assert.True(directory.Handle(new() { Op = "logout", Ticket = olderPlay.U32_38 }).Ok);
            var retry = directory.Handle(new() { Op = "resolve", Ticket = play4.U32_38 });
            Assert.True(retry.Ok);
            Assert.Contains("TicketHero", registry.Get(retry.Instance)!.Players);
            Assert.Equal(retry.CharacterId, session.CharacterId);
            Assert.True(directory.Handle(new() { Op = "transfer", Ticket = play4.U32_38, Area = 0x2222 }).Ok);
            // 6. gateway_started clears stale links/tickets/latest so characters are not stuck active after restart.
            Assert.True(directory.IsCharacterActive("TicketHero"));
            Assert.True(directory.Handle(new() { Op = "gateway_started" }).Ok);
            Assert.False(directory.IsCharacterActive("TicketHero"));
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = play4.U32_38 }).Ok);

            // Delete now succeeds cleanly on the same login session once gateway_started cleared active state.
            var deleted = session.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "TicketHero", 0));
            Assert.Equal(2, deleted.Count);
            Assert.Equal(new U16Message(LoginServerSession.DeleteCharacterResultId, LoginServerSession.ResultOk), deleted[1]);
        }
        finally
        {
            db.Dispose();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void LoginMessageStream_bounds_pending_and_desynced_buffers_while_decoding_valid_chunks()
    {
        // Nearest legitimate behavior: valid messages decode across 1-byte chunks with no desync or leftover bytes.
        var login = LoginRequest("streamuser", "pw1234");
        var play = new U8U32(0, 0);
        byte[] validWire = [.. LoginMessage.Encode(login), .. LoginMessage.Encode(play)];
        var validStream = new LoginMessageStream(LoginDirection.ClientToServer);
        var decoded = new List<ILoginMessage>();
        for (int i = 0; i < validWire.Length; i++)
            decoded.AddRange(validStream.Push(validWire.AsSpan(i, 1)));
        Assert.False(validStream.Desynced);
        Assert.Empty(validStream.Undecoded);
        Assert.Equal(2, decoded.Count);
        Assert.Equal("streamuser", Assert.IsType<AccountLogin>(decoded[0]).Account);
        Assert.Equal(play, Assert.IsType<U8U32>(decoded[1]));

        // Post-desync flood cannot grow Undecoded beyond MaxDesyncedBytes.
        var desynced = new LoginMessageStream(LoginDirection.ClientToServer);
        desynced.Push([0xFF, 0xFF, 0x01, 0x02]);
        Assert.True(desynced.Desynced);
        byte[] flood = new byte[16 * 1024];
        for (int i = 0; i < 16; i++) desynced.Push(flood);
        Assert.Equal(LoginMessageStream.MaxDesyncedBytes, desynced.Undecoded.Count);

        // Oversized incomplete message exceeding MaxPendingBytes triggers desync and caps retained bytes.
        var hugeWire = LoginMessage.Encode(new TwoWStringsBool(new string('\u0100', 65535), new string('\u0100', 65535), false));
        Assert.True(hugeWire.Length > LoginMessageStream.MaxPendingBytes);
        var oversized = new LoginMessageStream(LoginDirection.ClientToServer);
        for (int offset = 0; offset < hugeWire.Length; offset += 32 * 1024)
            oversized.Push(hugeWire.AsSpan(offset, Math.Min(32 * 1024, hugeWire.Length - offset)));
        Assert.True(oversized.Desynced);
        Assert.Contains(LoginMessageStream.MaxPendingBytes.ToString(), oversized.Error);
        Assert.True(oversized.Undecoded.Count <= LoginMessageStream.MaxDesyncedBytes);
    }
}

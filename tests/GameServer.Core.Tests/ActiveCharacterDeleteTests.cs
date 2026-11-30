using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Core.Tests;

public sealed class ActiveCharacterDeleteTests
{
    static AccountLogin LoginRequest(string name, string password) =>
        new(2, name, new byte[32], AccountService.ClientPasswordDigest(password), new byte[32], false, false, 0x40, 0);

    public enum SessionEnd { Leave, LogoutAfterTransfer, LoginClosed, TicketExpired, GatewayRestartAfterRetry }

    private sealed class TicketClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
    }

    [Theory]
    [InlineData(SessionEnd.Leave)]
    [InlineData(SessionEnd.LogoutAfterTransfer)]
    [InlineData(SessionEnd.LoginClosed)]
    [InlineData(SessionEnd.TicketExpired)]
    [InlineData(SessionEnd.GatewayRestartAfterRetry)]
    public async Task Delete_character_is_refused_across_sessions_until_its_active_ticket_is_released(SessionEnd end)
    {
        string folder = Path.Combine(Path.GetTempPath(), $"active-delete-{Guid.NewGuid():N}");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client1 = new TcpClient();
        await client1.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var peer1 = await listener.AcceptTcpClientAsync();
        var db = new SaveDatabase(Path.Combine(folder, "saves.db"));
        try
        {
            var store = new SqliteAccountStore(db);
            var accounts = new AccountService(store);
            var account = accounts.Register("deluser", "pw1234").Value!;
            accounts.CreateCharacter(account.Id, "ActiveHero", CharacterClass.Witch, "Standard");
            accounts.CreateCharacter(account.Id, "IdleAlt", CharacterClass.Ranger, "Standard");

            var clock = new TicketClock();
            var directory = new InstanceDirectory(new InstanceRegistry(), accounts, clock: clock);
            InstanceDirectory.LoginLink? link1 = null;
            var session1 = new LoginServerSession(accounts)
            {
                IsCharacterActive = directory.IsCharacterActive,
                Assign = s => directory.AssignStart(s, link1!),
            };
            link1 = new InstanceDirectory.LoginLink(peer1.GetStream(), session1.Keyring.Ciphers(1), session1, "test-1");
            session1.Handle(LoginRequest(account.Name, "pw1234"));

            var session2 = new LoginServerSession(accounts)
            {
                IsCharacterActive = directory.IsCharacterActive,
            };
            session2.Handle(LoginRequest(account.Name, "pw1234"));

            // Session 1 enters the game with ActiveHero.
            var assigned = Assert.IsType<InstanceInfo>(Assert.Single(session1.Handle(new U8U32(0, 0))));
            Assert.True(directory.IsCharacterActive("ActiveHero"));

            // Both the active session and a second login session on the same account must refuse deleting ActiveHero.
            var sameSessionRefused = Assert.IsType<U16Message>(Assert.Single(
                session1.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "ActiveHero", 0))));
            Assert.Equal((LoginServerSession.DeleteCharacterResultId, LoginServerSession.ResultCharacterNameInvalid),
                (sameSessionRefused.MessageId, sameSessionRefused.Value));
            Assert.NotNull(accounts.FindCharacter("ActiveHero"));

            var otherSessionRefused = Assert.IsType<U16Message>(Assert.Single(
                session2.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "ActiveHero", 0))));
            Assert.Equal((LoginServerSession.DeleteCharacterResultId, LoginServerSession.ResultCharacterNameInvalid),
                (otherSessionRefused.MessageId, otherSessionRefused.Value));
            Assert.NotNull(accounts.FindCharacter("ActiveHero"));

            // The other character is available to delete throughout the active session.
            var idleDeleted = session2.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "IdleAlt", 0));
            Assert.Equal(2, idleDeleted.Count);
            Assert.Equal(new U16Message(LoginServerSession.DeleteCharacterResultId, LoginServerSession.ResultOk), idleDeleted[1]);
            Assert.Null(accounts.FindCharacter("IdleAlt"));

            uint ticket = assigned.U32_38;
            switch (end)
            {
                case SessionEnd.Leave:
                    Assert.True(directory.Handle(new() { Op = "leave", Ticket = ticket }).Ok);
                    break;
                case SessionEnd.LogoutAfterTransfer:
                    clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
                    TransferAndLogOut(directory, ticket);
                    break;
                case SessionEnd.LoginClosed:
                    directory.Forget(link1);
                    break;
                case SessionEnd.TicketExpired:
                    clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
                    Assert.False(directory.Handle(new() { Op = "resolve", Ticket = ticket }).Ok);
                    break;
                case SessionEnd.GatewayRestartAfterRetry:
                    RetryAndRestart(directory, clock, session1, ticket);
                    break;
            }
            Assert.False(directory.IsCharacterActive("ActiveHero"));
            Assert.False(directory.Handle(new() { Op = "resolve", Ticket = ticket }).Ok);

            var openSession = end is SessionEnd.LoginClosed or SessionEnd.LogoutAfterTransfer ? session2 : session1;
            var afterLeave = openSession.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "ActiveHero", 0));
            Assert.Equal(2, afterLeave.Count);
            Assert.Equal(new U16Message(LoginServerSession.DeleteCharacterResultId, LoginServerSession.ResultOk), afterLeave[1]);
            Assert.Null(accounts.FindCharacter("ActiveHero"));
        }
        finally
        {
            db.Dispose();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private static void TransferAndLogOut(InstanceDirectory directory, uint ticket)
    {
        Assert.True(directory.Handle(new() { Op = "resolve", Ticket = ticket }).Ok);
        Assert.False(directory.Handle(new() { Op = "resolve", Ticket = ticket }).Ok);
        var next = directory.Handle(new() { Op = "transfer", Ticket = ticket, Area = 0x2222 });
        Assert.True(next.Ok);
        Assert.NotEqual(ticket, next.Ticket);
        Assert.True(directory.Handle(new() { Op = "resolve", Ticket = next.Ticket }).Ok);
        Assert.False(directory.Handle(new() { Op = "resolve", Ticket = next.Ticket }).Ok);
        Assert.True(directory.Handle(new() { Op = "leave", Ticket = ticket }).Ok);
        Assert.True(directory.IsCharacterActive("ActiveHero"));

        var same = directory.Handle(new() { Op = "transfer", Ticket = next.Ticket, Area = 0x2222, Instance = next.Instance });
        Assert.True(same.Ok);
        Assert.True(directory.Handle(new() { Op = "resolve", Ticket = same.Ticket }).Ok);
        Assert.True(directory.Handle(new() { Op = "leave", Ticket = next.Ticket }).Ok);
        Assert.Contains("ActiveHero", directory.Registry.Get(next.Instance)!.Players);
        Assert.True(directory.Handle(new() { Op = "logout", Ticket = same.Ticket }).Ok);
        Assert.False(directory.Handle(new() { Op = "resolve", Ticket = same.Ticket }).Ok);
        Assert.True(directory.Handle(new() { Op = "leave", Ticket = same.Ticket }).Ok);
        Assert.False(directory.Handle(new() { Op = "resolve", Ticket = same.Ticket }).Ok);
    }

    private static void RetryAndRestart(InstanceDirectory directory, TicketClock clock, LoginServerSession session, uint first)
    {
        uint Play() => Assert.IsType<InstanceInfo>(Assert.Single(session.Handle(new U8U32(0, 0)))).U32_38;

        Assert.True(directory.Handle(new() { Op = "resolve", Ticket = first }).Ok);
        Play();
        clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        uint retry = Play();
        Assert.True(directory.Handle(new() { Op = "logout", Ticket = first }).Ok);
        var joined = directory.Handle(new() { Op = "resolve", Ticket = retry });
        Assert.True(joined.Ok);
        Assert.Contains("ActiveHero", directory.Registry.Get(joined.Instance)!.Players);
        Assert.Equal(joined.CharacterId, session.CharacterId);
        var transfer = directory.Handle(new() { Op = "transfer", Ticket = retry, Area = 0x2222 });
        Assert.True(transfer.Ok);
        Assert.True(directory.IsCharacterActive("ActiveHero"));

        Assert.True(directory.Handle(new() { Op = "gateway_started" }).Ok);
        Assert.False(directory.Handle(new() { Op = "resolve", Ticket = retry }).Ok);
        Assert.False(directory.Handle(new() { Op = "resolve", Ticket = transfer.Ticket }).Ok);
    }
}

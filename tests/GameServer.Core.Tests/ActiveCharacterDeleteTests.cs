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

    [Fact]
    public async Task Delete_character_is_refused_while_active_across_sessions_and_allowed_after_leave()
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

            var directory = new InstanceDirectory(new InstanceRegistry(), accounts);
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

            // Nearest legitimate behavior: deleting an inactive character succeeds; after ActiveHero leaves the instance,
            // deleting ActiveHero from the same login session also succeeds.
            var idleDeleted = session2.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "IdleAlt", 0));
            Assert.Equal(2, idleDeleted.Count);
            Assert.Equal(new U16Message(LoginServerSession.DeleteCharacterResultId, LoginServerSession.ResultOk), idleDeleted[1]);
            Assert.Null(accounts.FindCharacter("IdleAlt"));

            Assert.True(directory.Handle(new() { Op = "leave", Ticket = assigned.U32_38 }).Ok);
            Assert.False(directory.IsCharacterActive("ActiveHero"));

            var afterLeave = session1.Handle(new WStringU8Message(LoginServerSession.DeleteCharacterId, "ActiveHero", 0));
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
}

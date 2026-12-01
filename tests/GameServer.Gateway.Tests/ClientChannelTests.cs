using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public sealed class ClientChannelTests
{
    static byte[] RulesetAction(byte row, ReadOnlySpan<byte> payload)
    {
        var w = new LoginWriter().U16(InstanceRulesets.ActionId).U8(row);
        InstanceProtocol.CompactUInt(w, (uint)payload.Length);
        foreach (byte b in payload) w.U8(b);
        return w.ToArray();
    }

    static byte[] ChatPacket(string text) =>
        new LoginWriter().U16(InstanceChat.ChatId).WStr(text).U8(0).ToArray();

    [Fact]
    public async Task Client_for_player_sends_ruleset_packet_and_chat_and_dispatches_inbound_with_owner_cleanup()
    {
        const string owner = "test-client-channel-owner";
        using var runtime = new PartyFollowerTests.Runtime();
        var layout = new AreaLayout(1, "1_1_1", 100, 100, 50, 50, (_, _) => true, []);
        var player = new Player(layout, 1, 1)
        {
            Instance = new(),
            Character = { Name = "Chan" + Guid.NewGuid().ToString("N") },
            LeagueModule = new(new League("chan-test", "Standard", false, false), new HashSet<string>([owner])),
        };
        player.Connection.Session = new("127.0.0.1:41234", null!, new ConnectionCiphers(new byte[64], false));
        player.Connection.PlayerSent = true;

        List<byte[]> outbox = [];
        List<string> replies = [];
        player.Connection.Outbox = (bytes, _) => { outbox.Add(bytes); return Task.CompletedTask; };
        player.Commands = new ChatCommands
        {
            Send = (bytes, _) => { outbox.Add(bytes); return Task.CompletedTask; },
            Reply = text => { replies.Add(text); return Task.CompletedTask; },
        };

        var channel = Client.For(player);
        Assert.Same(channel, Client.For(Program.PlayerOf(player)));
        Assert.Equal($"{player.Connection.Remote}#{player.Id}", channel.ConnectionId);
        Assert.True(channel.Connected);

        byte[] payload = [0x01, 0x02, 0xAA, 0xBB];
        await channel.SendRuleset(Client.DefaultRulesetId, payload);
        Assert.Single(outbox);
        Assert.Equal(InstanceRulesets.DataId, BinaryPrimitives.ReadUInt16BigEndian(outbox[0]));
        Assert.Equal(Client.DefaultRulesetId, outbox[0][2]);
        Assert.Equal(payload, outbox[0].AsSpan(4).ToArray());

        outbox.Clear();
        await channel.SendPacket(0x02F0, payload);
        Assert.Single(outbox);
        Assert.Equal(0x02F0, BinaryPrimitives.ReadUInt16BigEndian(outbox[0]));
        Assert.Equal(payload, outbox[0].AsSpan(2).ToArray());

        await channel.SendChat("line1\nline2");
        Assert.Equal(["line1\nline2"], replies);

        outbox.Clear();
        player.Commands = null;
        await channel.SendChat("alpha\n\nbeta");
        Assert.Equal(3, outbox.Count);
        Assert.All(outbox, p => Assert.Equal(InstanceChat.ChatLineId, BinaryPrimitives.ReadUInt16BigEndian(p)));

        List<(byte Row, byte[] Bytes)> rulesets = [];
        List<string> commands = [];
        using var rulesetSub = Client.OnRuleset(owner, Client.DefaultRulesetId, (ch, bytes) =>
        {
            Assert.Same(channel, ch);
            rulesets.Add((Client.DefaultRulesetId, bytes.ToArray()));
            return Task.FromResult(true);
        });
        using var commandSub = Client.OnCommand(owner, (ch, line) =>
        {
            Assert.Same(channel, ch);
            commands.Add(line);
            return Task.FromResult(true);
        });

        try
        {
            Assert.True(Client.IsCommand("/nm"));
            Assert.True(Client.IsCommand("/nm env test"));
            Assert.False(Client.IsCommand("/nmother"));
            Assert.False(Client.IsCommand("/other"));

            await Game.OnClientMessages([(InstanceRulesets.ActionId, RulesetAction(Client.DefaultRulesetId, payload))], [], player);
            Assert.Single(rulesets);
            Assert.Equal(payload, rulesets[0].Bytes);
            Assert.False(await Client.DispatchRulesetAsync(player, RulesetAction(0xA1, payload)));

            replies.Clear();
            await Game.OnClientMessages([(InstanceChat.ChatId, ChatPacket("/nm env test"))], [], player);
            Assert.Equal(["/nm env test"], commands);
            Assert.Empty(replies);
            Assert.False(await Client.DispatchCommandAsync(player, "/other"));

            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            Assert.False(await Client.DispatchRulesetAsync(player, RulesetAction(Client.DefaultRulesetId, payload)));
            Assert.False(await Client.DispatchCommandAsync(player, "/nm env test"));
        }
        finally
        {
            player.Closed = true;
            Client.Release(player);
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
        }
    }

    [Fact]
    public async Task Client_release_on_disconnect_clears_per_player_handlers_and_marks_channel_disconnected()
    {
        var layout = new AreaLayout(1, "1_1_1", 100, 100, 50, 50, (_, _) => true, []);
        var player = new Player(layout, 1, 1)
        {
            Instance = new(),
            Character = { Name = "Rel" + Guid.NewGuid().ToString("N") },
        };
        player.Connection.Session = new("127.0.0.1:41235", null!, new ConnectionCiphers(new byte[64], false));

        List<byte[]> outbox = [];
        List<string> replies = [];
        player.Connection.Outbox = (bytes, _) => { outbox.Add(bytes); return Task.CompletedTask; };
        player.Commands = new ChatCommands
        {
            Send = (bytes, _) => { outbox.Add(bytes); return Task.CompletedTask; },
            Reply = text => { replies.Add(text); return Task.CompletedTask; },
        };

        var channel = Client.For(player);
        int rulesetHits = 0;
        int commandHits = 0;
        using var rulesetSub = channel.OnRuleset(Client.DefaultRulesetId, _ => { rulesetHits++; return Task.FromResult(true); });
        using var commandSub = channel.OnCommand(_ => { commandHits++; return Task.FromResult(true); });

        Assert.True(await Client.DispatchRulesetAsync(player, RulesetAction(Client.DefaultRulesetId, [0x09])));
        Assert.True(await Client.DispatchCommandAsync(player, "/nm ping"));
        Assert.Equal(1, rulesetHits);
        Assert.Equal(1, commandHits);

        player.Closed = true;
        Client.Release(player);

        Assert.False(channel.Connected);
        await channel.SendRuleset(Client.DefaultRulesetId, new byte[] { 0x09 });
        await channel.SendPacket(0x02F0, new byte[] { 0x09 });
        await channel.SendChat("ignored");
        Assert.Empty(outbox);
        Assert.Empty(replies);

        Assert.False(await Client.DispatchRulesetAsync(player, RulesetAction(Client.DefaultRulesetId, [0x09])));
        Assert.False(await Client.DispatchCommandAsync(player, "/nm ping"));
        Assert.Equal(1, rulesetHits);
        Assert.Equal(1, commandHits);
    }

    [Fact]
    public async Task Client_SendPacket_enforces_payload_cap_and_per_channel_handlers_release_on_mod_unload()
    {
        const string ownerA = "test-channel-owner-a";
        const string ownerB = "test-channel-owner-b";
        var layout = new AreaLayout(1, "1_1_1", 100, 100, 50, 50, (_, _) => true, []);
        var player = new Player(layout, 1, 1)
        {
            Instance = new(),
            Character = { Name = "CapOwn" + Guid.NewGuid().ToString("N") },
        };
        player.Connection.Session = new("127.0.0.1:41236", null!, new ConnectionCiphers(new byte[64], false));

        List<byte[]> outbox = [];
        player.Connection.Outbox = (bytes, _) => { outbox.Add(bytes); return Task.CompletedTask; };

        var channel = Client.For(player);
        int hitsA = 0, cmdA = 0, hitsB = 0, cmdB = 0;
        var subRulesetA = channel.OnRuleset(ownerA, Client.DefaultRulesetId, _ => { hitsA++; return Task.FromResult(true); });
        var subCmdA = channel.OnCommand(ownerA, _ => { cmdA++; return Task.FromResult(true); });
        var subRulesetB = channel.OnRuleset(ownerB, 0xA2, _ => { hitsB++; return Task.FromResult(true); });
        var subCmdB = channel.OnCommand(ownerB, line => { if (line == "/nm b") { cmdB++; return Task.FromResult(true); } return Task.FromResult(false); });

        try
        {
            // Payload at exact cap succeeds; 1 byte over throws ArgumentOutOfRangeException without writing.
            byte[] atCap = new byte[Client.MaxPacketPayloadLength];
            await channel.SendPacket(0x02F0, atCap);
            Assert.Single(outbox);
            Assert.Equal(2 + Client.MaxPacketPayloadLength, outbox[0].Length);

            byte[] overCap = new byte[Client.MaxPacketPayloadLength + 1];
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => channel.SendPacket(0x02F0, overCap));
            Assert.Single(outbox);

            // Owner-tracked per-channel subscriptions are counted by GameEventOwners.
            Assert.Equal(2, GameEventOwners.Count(ownerA));
            Assert.Equal(2, GameEventOwners.Count(ownerB));

            Assert.True(await Client.DispatchRulesetAsync(player, RulesetAction(Client.DefaultRulesetId, [0x01])));
            Assert.True(await Client.DispatchCommandAsync(player, "/nm a"));
            Assert.Equal(1, hitsA);
            Assert.Equal(1, cmdA);

            // Unloading ownerA removes ownerA's per-channel handlers while player stays connected, leaving ownerB intact.
            GameEventOwners.Release(ownerA, GameEventOwners.ModuleRank);
            Assert.Equal(0, GameEventOwners.Count(ownerA));
            Assert.Equal(2, GameEventOwners.Count(ownerB));
            Assert.True(channel.Connected);

            Assert.False(await Client.DispatchRulesetAsync(player, RulesetAction(Client.DefaultRulesetId, [0x02])));
            Assert.False(await Client.DispatchCommandAsync(player, "/nm a"));
            Assert.Equal(1, hitsA);
            Assert.Equal(1, cmdA);

            // ownerB still receives its handlers; double-disposing ownerA handles is a safe no-op.
            subRulesetA.Dispose();
            subRulesetA.Dispose();
            subCmdA.Dispose();
            Assert.True(await Client.DispatchRulesetAsync(player, RulesetAction(0xA2, [0x03])));
            Assert.True(await Client.DispatchCommandAsync(player, "/nm b"));
            Assert.Equal(1, hitsB);
            Assert.Equal(1, cmdB);

            // Disconnect releases ownerB cleanly and drops its GameEventOwners count to 0.
            player.Closed = true;
            Client.Release(player);
            Assert.Equal(0, GameEventOwners.Count(ownerB));
            subRulesetB.Dispose();
            subCmdB.Dispose();
        }
        finally
        {
            player.Closed = true;
            Client.Release(player);
            GameEventOwners.Release(ownerA, GameEventOwners.ModuleRank);
            GameEventOwners.Release(ownerB, GameEventOwners.ModuleRank);
        }
    }
}

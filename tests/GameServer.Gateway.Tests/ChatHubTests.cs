using System.Net;
using System.Net.Sockets;
using GameServer.Core.Chat;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Modules.Chat;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public class ChatHubTests
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    static (ChatMember Member, List<ChatFrame> Heard) Enter(ChatHub hub, string name)
    {
        var heard = new List<ChatFrame>();
        return (hub.Enter(name, heard.Add)!, heard);
    }

    [Fact]
    public void Lines_reach_their_channel_and_whispers_their_character()
    {
        var hub = new ChatHub();
        var (ann, annHeard) = Enter(hub, "Ann");
        var (bob, bobHeard) = Enter(hub, "Bob");
        var (cid, cidHeard) = Enter(hub, "Cid");
        var (twin, twinHeard) = Enter(hub, "ANN");
        Assert.Equal("ANN_1", twin.Name);
        Assert.Equal("Ann_2", hub.Enter("Ann", _ => { })!.Name);
        Assert.Null(hub.Enter("#Dan", _ => { }));
        Assert.Null(hub.Enter("Dan[1]", _ => { }));
        hub.Handle(bob, new ChatFrame(ChatFrame.Whisper, "Ann_1", Text: "which?"));
        Assert.Equal([new ChatFrame(ChatFrame.Whisper, "Bob", Text: "which?")], twinHeard);
        bobHeard.Clear();
        hub.Handle(ann, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 1));
        hub.Handle(bob, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 1));
        hub.Handle(cid, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 2));

        hub.Handle(ann, new ChatFrame(ChatFrame.Say, Kind: ChatChannelKind.Global, Text: "hi\u0007"));
        var line = new ChatFrame(ChatFrame.Line, "Ann", ChatChannelKind.Global, Text: "hi");
        Assert.Equal([line], annHeard);
        Assert.Equal([line], bobHeard);
        Assert.Empty(cidHeard);

        // A new channel of the kind replaces the old one, and a member's channels end with it.
        hub.Handle(bob, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 2));
        hub.Leave(cid);
        hub.Handle(bob, new ChatFrame(ChatFrame.Say, Kind: ChatChannelKind.Global, Text: "there"));
        Assert.Single(annHeard);

        // One number in two languages is two channels.
        hub.Handle(bob, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 1, Language: 2));
        hub.Handle(bob, new ChatFrame(ChatFrame.Say, Kind: ChatChannelKind.Global, Text: "privet"));
        Assert.Single(annHeard);
        Assert.Empty(cidHeard);

        annHeard.Clear();
        bobHeard.Clear();
        hub.Handle(ann, new ChatFrame(ChatFrame.Whisper, "bob", Text: "psst"));
        hub.Handle(ann, new ChatFrame(ChatFrame.Whisper, "Cid", Text: "gone?"));
        Assert.Equal([new ChatFrame(ChatFrame.Whisper, "Ann", Text: "psst")], bobHeard);
        Assert.Equal([new ChatFrame(ChatFrame.Whispered, "Bob", Text: "psst"), new ChatFrame(ChatFrame.Offline, "Cid")], annHeard);
    }

    [Fact]
    public async Task A_flood_is_held_back_and_a_frame_over_the_limit_is_refused()
    {
        var clock = new Clock();
        var hub = new ChatHub(clock);
        var (ann, heard) = Enter(hub, "Ann");
        hub.Handle(ann, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Trade, Channel: 1));
        var say = new ChatFrame(ChatFrame.Say, Kind: ChatChannelKind.Trade, Text: "wts");

        for (int i = 0; i <= ChatHub.Burst; i++) hub.Handle(ann, say);
        Assert.Equal(ChatHub.Burst, heard.Count(f => f.Type == ChatFrame.Line));
        Assert.Equal(ChatFrame.TooFast, heard[^1].Type);
        clock.Now += TimeSpan.FromSeconds(1);
        hub.Handle(ann, say);
        Assert.Equal(ChatFrame.Line, heard[^1].Type);

        using var wire = new MemoryStream();
        await ChatWire.WriteAsync(wire, say, default);
        wire.Position = 0;
        Assert.Equal(say, await ChatWire.ReadAsync(wire, default));
        Assert.Null(await ChatWire.ReadAsync(wire, default));
        using var tooLong = new MemoryStream([0xff, 0xff]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatWire.ReadAsync(tooLong, default));
    }

    [Fact]
    public void A_linked_item_is_framed_and_reaches_the_line()
    {
        // As captured live 2026-11-07: the link, then "#_" with the mark's place, then a tick.
        byte[] link = Convert.FromHexString("001200000000070000001700");
        byte[] typed = new LoginWriter().U16(InstanceChat.ChatId).WStr("#_").U8(1).U32(1).ToArray();
        var messages = InstanceProtocol.SplitClientMessages([.. link, .. typed, .. Convert.FromHexString("020A01")], out _, out byte[] unknown);
        Assert.Empty(unknown);
        Assert.Equal(new ushort[] { InstanceChat.LinkItemId, InstanceChat.ChatId, 0x020a }, messages.Select(m => m.Id));
        Assert.Equal(new InstanceChat.LinkItem(0, 7, 0x17), InstanceChat.ReadLinkItem(messages[0].Bytes));
        Assert.Equal([1u], InstanceChat.ReadChat(messages[1].Bytes).Links);

        Assert.EndsWith("00" + "01" + "00000002" + "AABB", Convert.ToHexString(InstanceChat.ChatLine("a _", items: [new ChatLineItem(2, [0xaa, 0xbb])])));

        // A chat server passes on the items that stand on a mark, in the text's order, and gives up on those too long for a frame.
        var hub = new ChatHub();
        var (ann, heard) = Enter(hub, "Ann");
        hub.Handle(ann, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 1));
        hub.Handle(ann, new ChatFrame(ChatFrame.Say, Kind: ChatChannelKind.Global, Text: "_ a _",
            Items: [new ChatFrameItem(4, "second"), new ChatFrameItem(2, "off the mark"), new ChatFrameItem(0, "first"), new ChatFrameItem(9, "past the end")]));
        Assert.Equal(["first", "second"], heard[^1].Items!.Select(i => i.Item));
        hub.Handle(ann, new ChatFrame(ChatFrame.Say, Kind: ChatChannelKind.Global, Text: "_", Items: [new ChatFrameItem(0, new string('x', ChatWire.MaxFrame))]));
        Assert.Equal("_", heard[^1].Text);
        Assert.Null(heard[^1].Items);
    }

    [Fact]
    public async Task Cleaning_chat_frames_keeps_links_on_their_original_marks()
    {
        var hub = new ChatHub();
        var (ann, annHeard) = Enter(hub, "Ann");
        var (bob, bobHeard) = Enter(hub, "Bob");
        foreach (var member in new[] { ann, bob })
            hub.Handle(member, new ChatFrame(ChatFrame.Join, Kind: ChatChannelKind.Global, Channel: 1));

        ChatFrame input = new(ChatFrame.Say, Kind: ChatChannelKind.Global, Text: "_\n__\t_", Items:
            [new(5, "last"), new(1, "not a mark"), new(2, "second"), new(0, "first"),
             new(3, "third"), new(2, "duplicate"), new(4, "also not a mark"), new(-1, "negative"), new(6, "past the end")]);
        ChatFrameItem[] expected = [new(0, "first"), new(1, "second"), new(2, "third"), new(3, "last")];
        hub.Handle(ann, input);
        Assert.Equal(ChatFrame.Line, bobHeard[0].Type);
        Assert.Equal("Ann", bobHeard[0].Name);
        Assert.Equal("____", bobHeard[0].Text);
        Assert.Equal(expected, bobHeard[0].Items);
        Assert.Equal(expected, annHeard[0].Items);

        hub.Handle(ann, input with { Type = ChatFrame.Whisper, Name = "Bob" });
        Assert.Equal(ChatFrame.Whisper, bobHeard[1].Type);
        Assert.Equal(ChatFrame.Whispered, annHeard[1].Type);
        Assert.Equal("____", bobHeard[1].Text);
        Assert.Equal("____", annHeard[1].Text);
        Assert.Equal(expected, bobHeard[1].Items);
        Assert.Equal(expected, annHeard[1].Items);

        // A received frame is cleaned again at the Gateway; its serialized offsets stay unchanged.
        using var wire = new MemoryStream();
        await ChatWire.WriteAsync(wire, bobHeard[1], default);
        wire.Position = 0;
        var received = ChatWire.CleanLine((await ChatWire.ReadAsync(wire, default))!);
        Assert.Equal("____", received.Text);
        Assert.Equal(expected, received.Items);
        Assert.Equal(5, input.Items![0].At);
        Assert.Equal("_\n__\t_", input.Text);
    }

    [Fact]
    public void Chat_frame_cleanup_validates_original_positions_before_truncating()
    {
        var boundary = ChatWire.CleanLine(new ChatFrame(ChatFrame.Line,
            Text: new string('x', ChatWire.MaxText - 1) + "\n__", Items:
            [new(ChatWire.MaxText, "kept"), new(ChatWire.MaxText - 1, "not a mark"), new(ChatWire.MaxText + 1, "truncated")]));
        Assert.Equal(new string('x', ChatWire.MaxText - 1) + "_", boundary.Text);
        Assert.Equal(new ChatFrameItem[] { new(ChatWire.MaxText - 1, "kept") }, boundary.Items);

        var limited = ChatWire.CleanLine(new ChatFrame(ChatFrame.Line, Text: "\t______",
            Items: [new(6, "sixth"), new(5, "fifth"), new(4, "fourth"), new(3, "third"), new(2, "second"), new(1, "first")]));
        Assert.Equal("______", limited.Text);
        Assert.Equal(new ChatFrameItem[] { new(0, "first"), new(1, "second"), new(2, "third"), new(3, "fourth"), new(4, "fifth") }, limited.Items);

        var unchanged = ChatWire.CleanLine(new ChatFrame(ChatFrame.Line, Text: "\u00e9\U0001f600 _", Items: [new(4, "item")]));
        Assert.Equal("\u00e9\U0001f600 _", unchanged.Text);
        Assert.Equal(new ChatFrameItem[] { new(4, "item") }, unchanged.Items);
        foreach (string? text in new string?[] { null, "", "\r\n\t", "plain" })
        {
            var clean = ChatWire.CleanLine(new ChatFrame(ChatFrame.Line, Text: text, Items: [new(0, "not a mark")]));
            Assert.Equal(text == "plain" ? "plain" : "", clean.Text);
            Assert.Null(clean.Items);
        }
    }

    [Fact]
    public void A_linked_item_from_a_chat_server_is_built_from_the_game_data()
    {
        var catalog = new ItemCatalog("data");
        var item = ItemCatalog.Create(catalog.Find("Metadata/Items/Armours/BodyArmours/BodyDexInt1")!);
        string written = ChatItems.Write(item, catalog);
        Assert.Equal(item.Wire(), ChatItems.Wire(written, catalog));

        var saved = CharacterSaves.ToSaved(item, catalog.Mods);
        string Forged(CharacterSaves.SavedItem forged) => System.Text.Json.JsonSerializer.Serialize(forged, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Null(ChatItems.Wire("not an item", catalog));
        Assert.Null(ChatItems.Wire(Forged(saved with { Type = 0xdeadbeef }), catalog));
        Assert.Null(ChatItems.Wire(Forged(saved with { Mods = [new("NoSuchMod", ModSection.Explicit, [1])] }), catalog));
        Assert.Null(ChatItems.Wire(Forged(saved with { Sockets = [.. Enumerable.Repeat(new CharacterSaves.SavedSocket(SocketColour.Red), 7)] }), catalog));
        Assert.Null(ChatItems.Wire(Forged(saved with { Sockets = [new(SocketColour.Red)], Links = [2] }), catalog));
        Assert.Equal(item.Wire(), ChatItems.Wire(Forged(saved with { Visual = 0xffff, Name = [0xdeadbeef], AlternateQualityType = 200, GemVariant = 99 }), catalog));
    }

    sealed class TestModuleContext(string id, Action<string>? log = null) : IModuleContext, IDisposable
    {
        readonly ModuleLifetime _lifetime = new(id);
        public ModManifest Manifest => new(id, "1.0.0", ModKind.Feature, ["Game"], $"{id.ToLowerInvariant()}.dll");
        public IModuleLifetime Lifetime => _lifetime;
        public string Folder => "";
        public void Log(string message) => log?.Invoke(message);
        public T Settings<T>() => throw new NotSupportedException();
        public void SaveSettings<T>(T settings) => throw new NotSupportedException();
        public void ProvideLeagueRules(Func<LeagueRules> rules) { }
        public void Dispose() => _lifetime.Stop(ex => throw ex);
    }

    sealed class ChatWireProbe : IAsyncDisposable
    {

        public static async Task<ChatWireProbe> Open(AreaLayout layout, string name, string leagueOwner)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var accepting = listener.AcceptTcpClientAsync();
            var writer = new TcpClient();
            await writer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var reader = await accepting;
            var captured = new MemoryStream();
            var clientCiphers = new ConnectionCiphers(new byte[64], true);
            var player = new Player(layout, 1, 1)
            {
                Instance = new(),
                Character = { Name = name, Account = name, League = "Standard" },
                LeagueModule = new(new League("chat-test", "Standard", false, false), new HashSet<string>([leagueOwner])),
                Connection = { PlayerSent = true, Session = new("chat-test", writer.GetStream(), new ConnectionCiphers(new byte[64], false)) },
            };
            player.Connection.Outbox = (bytes, log) => Program.Send(player, bytes, log);
            var waiters = new List<(byte[] Needle, TaskCompletionSource Tcs)>();
            var drain = Task.Run(async () =>
            {
                byte[] buf = new byte[4096];
                try
                {
                    int n;
                    while ((n = await reader.GetStream().ReadAsync(buf)) > 0)
                    {
                        clientCiphers.Receive.Process(buf.AsSpan(0, n));
                        lock (captured)
                        {
                            captured.Write(buf, 0, n);
                            if (waiters.Count > 0 && captured.TryGetBuffer(out var seg))
                            {
                                var span = seg.AsSpan();
                                for (int i = waiters.Count - 1; i >= 0; i--)
                                {
                                    if (span.IndexOf(waiters[i].Needle) >= 0)
                                    {
                                        waiters[i].Tcs.TrySetResult();
                                        waiters.RemoveAt(i);
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            });
            return new(writer, reader, player, captured, waiters, drain);
        }

        readonly List<(byte[] Needle, TaskCompletionSource Tcs)> _waiters;

        ChatWireProbe(TcpClient writer, TcpClient reader, Player player, MemoryStream captured,
            List<(byte[] Needle, TaskCompletionSource Tcs)> waiters, Task drain)
        {
            _writer = writer;
            _reader = reader;
            _player = player;
            _captured = captured;
            _waiters = waiters;
            _drain = drain;
        }

        readonly TcpClient _writer, _reader;
        readonly Player _player;
        readonly MemoryStream _captured;
        readonly Task _drain;

        public Player Player => _player;

        public Task WaitForAsync(byte[] needle, TimeSpan timeout)
        {
            TaskCompletionSource tcs;
            lock (_captured)
            {
                if (_captured.TryGetBuffer(out var seg) && seg.AsSpan().IndexOf(needle) >= 0)
                    return Task.CompletedTask;
                tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((needle, tcs));
            }
            return tcs.Task.WaitAsync(timeout);
        }

        public async Task<byte[]> Finish()
        {
            try { _writer.Client.Shutdown(SocketShutdown.Send); } catch { }
            await _drain;
            lock (_captured) return _captured.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            _player.Closed = true;
            _writer.Dispose();
            await _drain;
            _reader.Dispose();
        }
    }

    [Fact]
    public async Task Entered_establishes_and_rebinds_chat_session_when_no_channels_joined()
    {
        const string chatOwner = "Chat";
        using var remote = new ChatServer(IPAddress.Loopback, 0);
        remote.Start();
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string charName = "NoChan" + Guid.NewGuid().ToString("N")[..8];
        using var chatContext = new TestModuleContext(chatOwner, msg =>
        {
            if (msg.Contains($"{charName}: on chat server 127.0.0.1:{remote.Port}", StringComparison.Ordinal))
                connected.TrySetResult();
        });
        var layout = new AreaLayout(1, "1_1_1", 100, 100, 50, 50, (_, _) => true, []);
        ChatWireProbe? first = null, second = null;
        IDisposable? route = null;
        try
        {
            route = ChatRoutes.Use(chatOwner, "127.0.0.1", remote.Port);
            new ChatModule().Load(chatContext);
            first = await ChatWireProbe.Open(layout, charName, chatOwner);
            await GameEvents.RunPlayerEntered(first.Player);
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));

            byte[] expectedOnline = InstanceChat.ChatLine("Connected to the online chat server.");
            await first.WaitForAsync(expectedOnline, TimeSpan.FromSeconds(5));
            byte[] firstBytes = await first.Finish();
            Assert.True(firstBytes.AsSpan().IndexOf(expectedOnline) >= 0);
            Assert.True(firstBytes.AsSpan().IndexOf([(byte)(InstanceChat.ChannelJoinedId >> 8), (byte)(InstanceChat.ChannelJoinedId & 0xff)]) < 0);

            // Re-entering a new area with still 0 joined channels must update Session.Player to the new Player.
            first.Player.LeavingArea = true;
            first.Player.Closed = true;
            await GameEvents.RunPlayerLeaving(first.Player, "area change");
            second = await ChatWireProbe.Open(layout, charName, chatOwner);
            await GameEvents.RunPlayerEntered(second.Player);

            route.Dispose();
            route = null;
            byte[] expectedLocal = InstanceChat.ChatLine("Connected to the local chat server.");
            await second.WaitForAsync(expectedLocal, TimeSpan.FromSeconds(5));
            byte[] secondBytes = await second.Finish();
            Assert.True(secondBytes.AsSpan().IndexOf(expectedLocal) >= 0);
        }
        finally
        {
            route?.Dispose();
            if (first is not null) await first.DisposeAsync();
            if (second is not null) await second.DisposeAsync();
            GameEventOwners.Release(chatOwner, GameEventOwners.ModuleRank);
        }
    }

    [Fact]
    public async Task Local_whisper_delivers_directly_with_remote_route_separate_buffers_and_dnd_autoreply()
    {
        const string chatOwner = "Chat";
        using var remote = new ChatServer(IPAddress.Loopback, 0);
        remote.Start();
        using var route = ChatRoutes.Use(chatOwner, "127.0.0.1", remote.Port);
        using var chatContext = new TestModuleContext(chatOwner);
        var layout = new AreaLayout(1, "1_1_1", 100, 100, 50, 50, (_, _) => true, []);
        ChatWireProbe? alpha = null, beta = null;
        IDisposable? dndScope = null;
        try
        {
            new ChatModule().Load(chatContext);
            string alphaName = "WhisperA" + Guid.NewGuid().ToString("N")[..6];
            string betaName = "WhisperB" + Guid.NewGuid().ToString("N")[..6];
            alpha = await ChatWireProbe.Open(layout, alphaName, chatOwner);
            beta = await ChatWireProbe.Open(layout, betaName, chatOwner);
            Program.InGame.TryAdd(alpha.Player, 0);
            Program.InGame.TryAdd(beta.Player, 0);

            byte[] whisperPacket = new LoginWriter().U16(InstanceChat.ChatId).WStr($"@{betaName} hi there").U8(0).ToArray();
            await Game.OnClientMessages([(InstanceChat.ChatId, whisperPacket)], [], alpha.Player);

            // Enable DND on beta and send a second whisper; beta must not receive it and alpha must get an autoreply.
            bool betaDnd = true;
            dndScope = GameEvents.ChatAvailabilityQuery.Add(chatOwner, p =>
                ReferenceEquals(p, beta.Player) && betaDnd ? new ChatAvailability(false, "", true, "In a boss fight") : null);
            byte[] dndPacket = new LoginWriter().U16(InstanceChat.ChatId).WStr($"@{betaName} while dnd").U8(0).ToArray();
            await Game.OnClientMessages([(InstanceChat.ChatId, dndPacket)], [], alpha.Player);

            byte[] alphaBytes = await alpha.Finish();
            byte[] betaBytes = await beta.Finish();

            Assert.True(alphaBytes.AsSpan().IndexOf(InstanceChat.ChatLine("hi there", "@" + betaName, InstanceChat.WhisperSentFlag)) >= 0);
            Assert.True(betaBytes.AsSpan().IndexOf(InstanceChat.ChatLine("hi there", "@" + alphaName)) >= 0);
            Assert.True(alphaBytes.AsSpan().IndexOf(InstanceChat.ChatLine("In a boss fight", "@" + betaName, InstanceChat.AutoReplyFlag)) >= 0);
            Assert.True(betaBytes.AsSpan().IndexOf(InstanceChat.ChatLine("while dnd", "@" + alphaName)) < 0);
        }
        finally
        {
            dndScope?.Dispose();
            if (alpha is not null)
            {
                Program.InGame.TryRemove(alpha.Player, out _);
                await alpha.DisposeAsync();
            }
            if (beta is not null)
            {
                Program.InGame.TryRemove(beta.Player, out _);
                await beta.DisposeAsync();
            }
            GameEventOwners.Release(chatOwner, GameEventOwners.ModuleRank);
        }
    }
}

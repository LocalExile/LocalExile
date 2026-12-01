using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public class RetailPolishParityTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public async Task Stash_deposits_exclude_new_items_from_0xc0_and_bind_0xc8_for_preloaded_tabs()
    {
        var catalog = new ItemCatalog("data");
        TestEnvironment.OpenOwnSaves("polishstash");
        string account = "PolishStash" + Guid.NewGuid().ToString("N");
        var stash = AccountStash.For(account, catalog);
        var items = PlayerInventories.For(account, catalog);
        var orb = catalog.All.First(t => t.Id == "Metadata/Items/Currency/CurrencyIdentification");
        var player = new Player(new(ushort.MaxValue, "PolishStashTest", 128, 128, 32, 32, null, []), 0, 1)
            { Character = { Account = account, Name = account, League = "Standard" }, StashOpen = true };
        using var wire = new Wire();
        player.Connection.Session = new("polish-stash", wire.Stream, wire.Ciphers);
        try
        {
            // 1. Deposit into an unopened tab: 0x00c0 must omit the newly added item so 0x00bf runs AddItem -> PlayItemDropSound.
            var placed0 = stash.Place(0, 0, 0, new InventoryItem(1, 0, 0, ItemCatalog.Create(orb) with { StackSize = 1 }),
                i => catalog.ByHash(i.TypeHash) is { } t ? new(t.Width, t.Height, t.Class, t.MaxStack) : null, out _);
            Assert.NotNull(placed0);
            uint inv0 = stash.InventoryOf(0);
            await Game.SendTabChange(player, stash, 0, [], [placed0.Value.Placed], "deposit into unopened tab");
            wire.Expect(InstanceInventories.AddInventory(inv0, stash.Inventory(0).Slot, 0, []));
            wire.Expect(InstanceStash.TabLoaded(0, inv0));
            wire.Expect(InstanceItems.InventoryChange(inv0, 1, [], [placed0.Value.Placed]));
            Assert.DoesNotContain(0, player.Connection.StashTabsPreloadedOnly);

            // 2. Deposit into an area-entry currency-preloaded tab (0x00c0 sent without 0x00c8): must send 0x00c8 before 0x00bf.
            player.Connection.StashTabsSent.Add(1);
            player.Connection.StashTabsPreloadedOnly.Add(1);
            var placed1 = stash.Place(1, 0, 0, new InventoryItem(2, 0, 0, ItemCatalog.Create(orb) with { StackSize = 1 }),
                i => catalog.ByHash(i.TypeHash) is { } t ? new(t.Width, t.Height, t.Class, t.MaxStack) : null, out _);
            Assert.NotNull(placed1);
            uint inv1 = stash.InventoryOf(1);
            await Game.SendTabChange(player, stash, 1, [], [placed1.Value.Placed], "deposit into preloaded tab");
            wire.Expect(InstanceStash.TabLoaded(1, inv1));
            wire.Expect(InstanceItems.InventoryChange(inv1, 1, [], [placed1.Value.Placed]));
            Assert.DoesNotContain(1, player.Connection.StashTabsPreloadedOnly);
        }
        finally
        {
            PlayerInventories.Forget(account);
            AccountStash.Forget(account);
        }
    }

    [Fact]
    public async Task Npc_talk_follows_private_flags_and_a_close_supersedes_older_pages()
    {
        var layout = new AreaLayout(ushort.MaxValue, "PolishTalkOrder", 128, 128, 32, 32, null, []);
        var player = new Player(layout, 1, 1);
        var peer = new Player(layout, 1, 2);
        using var wire = new Wire();
        player.Connection.Session = new("polish-talk", wire.Stream, wire.Ciphers);
        player.Connection.WorldOutput.Begin(1);

        byte[] flags = InstanceEntities.PlayerLeagueQuestFlagsUpdate(player.Id, [1841]);
        byte[] talk = InstanceNpcs.Talk(0x04000010);
        byte[] closeTalk = InstanceNpcs.Talk(0);

        var previous = GameArea.Own(player.Area);
        try
        {
            player.Area.Delta.Add(player.Id, flags, "0x02bc league flags", AreaDelta.Kind.World, only: player);
            await Program.Send(player, talk, "0x0084 npc options refresh");
            var records = player.Area.Delta.Take();
            Assert.All(records, r => Assert.False(r.For(peer)));
            Assert.True(await Program.EndWorldFrame(player, (0, 0.033), records));
            wire.Expect(flags);
            wire.Expect(talk);
            wire.Expect(InstanceProtocol.FrameEnd());

            await Program.Send(player, talk, "npc options refresh before close");
            records = player.Area.Delta.Take();
            await Program.Send(player, closeTalk, "close dialogue");
            byte[] panel = InstanceWaypoints.OpenUi(InstanceWaypoints.AtlasUi, 1);
            await Program.Send(player, panel, "open replacement panel");
            // A fresh interaction with this NPC can already be waiting for the following frame.
            await Program.Send(player, talk, "open the same NPC again");
            Assert.True(await Program.EndWorldFrame(player, (0.033, 0.066), records));
            wire.Expect(closeTalk);
            wire.Expect(panel);
            wire.Expect(InstanceProtocol.FrameEnd());

            Assert.True(await Program.EndWorldFrame(player, (0.066, 0.099), player.Area.Delta.Take()));
            wire.Expect(talk);
            wire.Expect(InstanceProtocol.FrameEnd());
        }
        finally
        {
            GameArea.Own(previous);
        }
    }

    sealed class Wire : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly TcpClient writer = new();
        readonly TcpClient reader;
        readonly ConnectionCiphers decrypt = new(new byte[64], true);
        public readonly ConnectionCiphers Ciphers = new(new byte[64], false);
        public NetworkStream Stream => writer.GetStream();

        public Wire()
        {
            listener.Start();
            var accepting = listener.AcceptTcpClientAsync();
            writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            reader = accepting.GetAwaiter().GetResult();
            reader.ReceiveTimeout = 5000;
        }

        public void Expect(byte[] message)
        {
            var bytes = new byte[message.Length];
            reader.GetStream().ReadExactly(bytes);
            decrypt.Receive.Process(bytes);
            Assert.Equal(Convert.ToHexString(message), Convert.ToHexString(bytes));
        }

        public void Dispose() { reader.Dispose(); writer.Dispose(); listener.Stop(); }
    }
}

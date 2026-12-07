using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public class HinekoraLockGatewayTests
{
    const byte Main = PlayerInventories.MainInventory;

    sealed record Preview(ushort Key, ushort Status, ulong Count, byte[] Payload);

    [Fact]
    public async Task Gateway_lock_preview_commit_and_refusals()
    {
        await WithSession(async (player, items, stash, send, _, _) =>
        {
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.HinekorasLock)!) with { StackSize = 2 }, 0);
            var target = Put(items, stash, false, FourModWand(), 4);

            await send(Request(currency, target));

            var after = Current(items, target.Id);
            Assert.True(after.Item.Foreseeing);
            Assert.NotEqual(0u, after.Item.ForeseeSeed);
            Assert.Equal(1, Current(items, currency.Id).Item.StackSize);

            PlayerInventories.Forget(player.Character.Name!);
            var reloaded = PlayerInventories.For(player.Character.Name!, Program.Items);
            var saved = reloaded.Items(Main).Single(i => i.Id == target.Id).Item;
            Assert.True(saved.Foreseeing);
            Assert.Equal(after.Item.ForeseeSeed, saved.ForeseeSeed);
        });

        await WithSession(async (player, items, stash, send, _, _) =>
        {
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.HinekorasLock)!) with { StackSize = 2 }, 0);
            var target = Put(items, stash, false, FourModWand(), 4);

            await send(Request(currency, target));
            var first = Current(items, target.Id);
            await send(Request(currency, target));

            Assert.Equal(first, Current(items, target.Id));
            Assert.Equal(1, Current(items, currency.Id).Item.StackSize);
        });

        await WithSession(async (player, items, stash, send, _, _) =>
        {
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.HinekorasLock)!) with { StackSize = 2 }, 0);
            var gem = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemFireball")!), 4);
            var corrupted = Put(items, stash, false, FourModWand() with { Corrupted = true }, 5);
            var mirrored = Put(items, stash, false, FourModWand() with { Mirrored = true }, 6);
            var map = Put(items, stash, false, Rare(Program.Items.Find("Metadata/Items/Maps/MapWorldsSanctuary")!,
                Explicit("LocalIncreasedPhysicalDamagePercent1"), Explicit("IncreasedManaWeapon1"),
                Explicit("LocalIncreasedAttackSpeed1"), Explicit("Intelligence1")), 7);

            foreach (var target in new[] { gem, corrupted, mirrored, map })
            {
                await send(Request(currency, target));
                Assert.Equal(target, Current(items, target.Id));
                Assert.Equal(2, Current(items, currency.Id).Item.StackSize);
            }
        });

        await WithSession(async (player, items, stash, send, sendRaw, readPreview) =>
        {
            var target = Put(items, stash, false, LockedWand(), 4);
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.ChaosOrb)!) with { StackSize = 2 }, 0);

            await sendRaw(PreviewRequest(7, currency, target));

            var preview = await readPreview();
            Assert.Equal(7, preview.Key);
            Assert.Equal((ushort)0, preview.Status);
            Assert.Equal(1ul, preview.Count);
            Assert.Equal(target.Item.TypeHash, BitConverter.ToUInt32(preview.Payload, 0));
            Assert.True(Current(items, target.Id).Item.Foreseeing);
            Assert.Equal(2, Current(items, currency.Id).Item.StackSize);
        });

        await WithSession(async (player, items, stash, send, sendRaw, readPreview) =>
        {
            var target = Put(items, stash, false, LockedWand(), 4);
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.ChaosOrb)!) with { StackSize = 2 }, 0);

            await sendRaw(PreviewRequest(9, currency, target));
            var preview = await readPreview();
            await send(Request(currency, target));

            var after = Current(items, target.Id).Item;
            Assert.False(after.Foreseeing);
            Assert.Equal(0u, after.ForeseeSeed);
            Assert.Equal(preview.Payload, after.Payload());
            Assert.Equal(1, Current(items, currency.Id).Item.StackSize);

            PlayerInventories.Forget(player.Character.Name!);
            var saved = PlayerInventories.For(player.Character.Name!, Program.Items).Items(Main).Single(i => i.Id == target.Id).Item;
            Assert.False(saved.Foreseeing);
            Assert.Equal(preview.Payload, saved.Payload());
        });

        await WithSession(async (player, items, stash, send, sendRaw, readPreview) =>
        {
            var locked = new ItemRolls(Program.Items).ApplyLock(FourModWand() with { ItemLevel = 30 }, new Random(11))!;
            var target = Put(items, stash, false, locked, 4);
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.BlacksmithsWhetstone)!) with { StackSize = 2 }, 0);

            await sendRaw(PreviewRequest(10, currency, target));
            var preview = await readPreview();
            await sendRaw(PreviewRequest(11, currency, target));
            var repeated = await readPreview();
            Assert.Equal((ushort)0, preview.Status);
            Assert.Equal(preview.Payload, repeated.Payload);
            Assert.True(Current(items, target.Id).Item.Foreseeing);
            Assert.Equal(2, Current(items, currency.Id).Item.StackSize);

            await send(Request(currency, target));
            var after = Current(items, target.Id).Item;
            Assert.InRange(after.Quality, (byte)10, (byte)11);
            Assert.Equal(preview.Payload, after.Payload());
            Assert.False(after.Foreseeing);
            Assert.Equal(0u, after.ForeseeSeed);
            Assert.Equal(1, Current(items, currency.Id).Item.StackSize);
        });

        await WithSession(async (player, items, stash, send, sendRaw, readPreview) =>
        {
            var target = Put(items, stash, false, LockedWand(), 4);
            var currency = Put(items, stash, false,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.OrbOfTransmutation)!) with { StackSize = 2 }, 0);
            var before = Current(items, target.Id).Item;

            await sendRaw(PreviewRequest(3, currency, target));
            var preview = await readPreview();
            Assert.NotEqual((ushort)0, preview.Status);
            Assert.Equal(0ul, preview.Count);

            await send(Request(currency, target));

            Assert.Equal(before, Current(items, target.Id).Item);
            Assert.Equal(2, Current(items, currency.Id).Item.StackSize);
        });

        // The preview and its commit with the currency and the target in a stash tab (the same tab: one 0xbf for both).
        await WithSession(async (player, items, sessionStash, send, sendRaw, readPreview) =>
        {
            // The stash the server uses for this player: its key depends on the league catalog other tests may load.
            var stash = global::Game.StashOf(player);
            InventoryItem InTab(Item item, byte x) => stash.Place(0, x, 0, new InventoryItem(stash.NewItemId(), 0, 0, item), Shape, out _)!.Value.Placed;
            var target = InTab(LockedWand(), 4);
            var currency = InTab(ItemCatalog.Create(Program.Items.Find(CurrencyEffects.ChaosOrb)!) with { StackSize = 2 }, 0);
            uint tab = stash.InventoryOf(0);
            int publicTab = stash.Records(null, new HashSet<int>()).First(t => t.Type == 1 && !t.Hidden && t.HiddenKey == 0).Index;
            Assert.True(stash.SetPublic(publicTab, true));
            var pubCurrency = stash.Place(publicTab, 0, 0, new InventoryItem(stash.NewItemId(), 0, 0,
                ItemCatalog.Create(Program.Items.Find(CurrencyEffects.ChaosOrb)!) with { StackSize = 2 }), Shape, out _)!.Value.Placed;
            await sendRaw(new LoginWriter().U16(0x29d).U16(13).U32(stash.InventoryOf(publicTab)).U32(pubCurrency.Id).U32(tab).U32(target.Id).ToArray());
            var pubPreview = await readPreview();
            Assert.NotEqual((ushort)0, pubPreview.Status);
            Assert.Equal(0ul, pubPreview.Count);

            await sendRaw(new LoginWriter().U16(0x29d).U16(12).U32(tab).U32(currency.Id).U32(tab).U32(target.Id).ToArray());
            var preview = await readPreview();
            Assert.Equal((ushort)0, preview.Status);
            await send(new LoginWriter().U16(0x71).U32(tab).U32(currency.Id).U32(tab).U32(target.Id).ToArray());

            var after = stash.Inventory(0).Items.Single(i => i.Id == target.Id).Item;
            Assert.False(after.Foreseeing);
            Assert.Equal(preview.Payload, after.Payload());
            Assert.Equal(1, stash.Inventory(0).Items.Single(i => i.Id == currency.Id).Item.StackSize);
        });
    }

    static Item LockedWand() => new ItemRolls(Program.Items).ApplyLock(FourModWand(), new Random(11))!;

    static readonly ItemCatalog.BaseType Wand = Program.Items.Find("Driftwood Wand")!;

    static ModCatalog.Mod Mod(string id) => Program.Items.Mods.All.Single(m => m.Id == id);

    static ItemMod Explicit(string id) => Mod(id).Roll(ModSection.Explicit, new Random(1));

    static Item Rare(ItemCatalog.BaseType type, params ItemMod[] mods) =>
        ItemCatalog.Create(type) with
        {
            Rarity = ItemRarity.Rare,
            NameWords = [111u, 222u],
            Mods = [.. ItemCatalog.Create(type).Mods.Where(m => m.Section != ModSection.Explicit), .. mods],
        };

    static Item FourModWand() => Rare(Wand,
        Explicit("LocalIncreasedPhysicalDamagePercent1"), Explicit("IncreasedManaWeapon1"),
        Explicit("LocalIncreasedAttackSpeed1"), Explicit("Intelligence1")) with { ItemLevel = 1 };

    static async Task WithSession(Func<Player, PlayerInventories, AccountStash, Func<byte[], Task>,
        Func<byte[], Task>, Func<Task<Preview>>, Task> action)
    {
        using var save = new SaveFixture();
        string name = "Hinekora" + Guid.NewGuid().ToString("N");
        var player = new Player(new(ushort.MaxValue, "HinekoraTest", 128, 128, 32, 32, null, []), 0, 1)
        { Character = { Name = name, Account = name, League = "Standard" } };
        // These sessions use stash tabs, and stash items are only reachable with the panel open (Game.StashItemsUsable).
        player.StashOpen = true;
        var items = PlayerInventories.For(name, Program.Items);
        var stash = AccountStash.For(name, Program.Items);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var writer = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        await writer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var reader = await accepting;
        var ciphers = new ConnectionCiphers(new byte[64], isClient: false);
        var clientCiphers = new ConnectionCiphers(new byte[64], isClient: true);
        player.Connection.Session = new("hinekora-test", writer.GetStream(), ciphers);
        try
        {
            Task Send(byte[] packet) => global::Game.OnClientMessages([((ushort)(packet[0] << 8 | packet[1]), packet)], [], player).WaitAsync(TimeSpan.FromSeconds(5));
            Task SendRaw(byte[] packet)
            {
                var framed = InstanceProtocol.SplitClientMessages(packet, out var partial, out var unknown);
                Assert.Empty(partial);
                Assert.Empty(unknown);
                Assert.Equal(0, ClientInbox.UnframedRun(0, framed.Count, unknown.Length));
                return global::Game.OnClientMessages(framed, unknown, player).WaitAsync(TimeSpan.FromSeconds(5));
            }
            async Task<Preview> ReadPreview()
            {
                var header = new byte[14];
                await ReadExactly(reader.GetStream(), header);
                clientCiphers.Receive.Process(header);
                Assert.Equal(0x02a0, (ushort)(header[0] << 8 | header[1]));
                ushort key = (ushort)(header[2] << 8 | header[3]);
                ushort status = (ushort)(header[4] | header[5] << 8);
                ulong count = BitConverter.ToUInt64(header, 6);
                if (count == 0) return new(key, status, 0, []);
                var lengthBytes = new byte[2];
                await ReadExactly(reader.GetStream(), lengthBytes);
                clientCiphers.Receive.Process(lengthBytes);
                int length = lengthBytes[0] << 8 | lengthBytes[1];
                var payload = new byte[length];
                await ReadExactly(reader.GetStream(), payload);
                clientCiphers.Receive.Process(payload);
                return new(key, status, count, payload);
            }
            await action(player, items, stash, Send, SendRaw, ReadPreview);
        }
        finally
        {
            PlayerInventories.Forget(name);
            AccountStash.Forget(name);
        }
    }

    static async Task ReadExactly(NetworkStream stream, byte[] buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
    }

    static InventoryItem Put(PlayerInventories items, AccountStash stash, bool inStash, Item item, byte x) =>
        inStash ? stash.Place(0, x, 0, new InventoryItem(1, 0, 0, item), Shape, out _)!.Value.Placed
            : items.Add(Main, x, 0, item);

    static PlayerInventories.Shape? Shape(Item item) => Program.Items.ByHash(item.TypeHash) is { } t
        ? new(t.Width, t.Height, t.Class, t.MaxStack) : null;

    static InventoryItem Current(PlayerInventories items, uint id) =>
        items.Items(Main).Single(i => i.Id == id);

    static byte[] Request(InventoryItem currency, InventoryItem target) =>
        new LoginWriter().U16(0x71).U32(PlayerInventories.InventoryId(Main))
            .U32(currency.Id).U32(PlayerInventories.InventoryId(Main)).U32(target.Id).ToArray();

    static byte[] PreviewRequest(ushort key, InventoryItem currency, InventoryItem target) =>
        new LoginWriter().U16(0x29d).U16(key).U32(PlayerInventories.InventoryId(Main))
            .U32(currency.Id).U32(PlayerInventories.InventoryId(Main)).U32(target.Id).ToArray();

    sealed class SaveFixture : IDisposable
    {
        readonly string _path = Path.Combine(Path.GetTempPath(), $"localexile-hinekora-{Guid.NewGuid():N}.db");
        public SaveFixture() => Saves.Open(_path);
        public void Dispose()
        {
            GameServer.Gateway.Tests.TestEnvironment.ReleaseSaves(_path);
        }
    }
}

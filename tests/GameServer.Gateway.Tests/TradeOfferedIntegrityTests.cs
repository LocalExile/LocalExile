using System.Buffers.Binary;
using System.Reflection;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Modules.Deepwater;
using GameServer.Modules.Social;

namespace GameServer.Gateway.Tests;

public sealed class TradeOfferedIntegrityTests
{
    public class TestModuleContext : DispatchProxy
    {
        public IModuleLifetime Lifetime = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_Lifetime" => Lifetime,
            "get_Manifest" => new ModManifest(Lifetime.Id, "0", ModKind.Feature, [], Lifetime.Id + ".dll"),
            "Log" => Log(args),
            _ => throw new NotSupportedException(method.Name),
        };
        static object? Log(object?[]? args) { if (args is [var msg, ..]) Console.WriteLine(msg); return null; }
    }

    static IModuleContext Context(IModuleLifetime lifetime)
    {
        var context = DispatchProxy.Create<IModuleContext, TestModuleContext>();
        ((TestModuleContext)(object)context).Lifetime = lifetime;
        return context;
    }

    static byte[] LockerMovePacket(uint itemId, bool into = true, bool fromExpanded = false)
    {
        var bytes = new byte[InstanceItems.LeagueWindowMoveLength];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, InstanceItems.LockerMoveId);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2), itemId);
        bytes[6] = fromExpanded ? (byte)1 : (byte)0;
        bytes[7] = into ? (byte)1 : (byte)0;
        return bytes;
    }

    static PlayerInventories.Shape? ShapeOf(Item item) => Program.Items.ByHash(item.TypeHash) is { } t
        ? new(t.Width, t.Height, t.Class, t.MaxStack,
            FullStack: t.FullStackRow >= 0 && Program.Items.Row(t.FullStackRow) is { } becomes ? () => ItemCatalog.Create(becomes) : null,
            IsFossil: t.IsFossil)
        : null;

    [Fact]
    public async Task Offered_items_block_locker_duplication_mutation_and_simultaneous_npc_sale_scam()
    {
        await AssertLockerMutationAndMercenaryOfferGuards();
        await AssertSimultaneousTradeNpcSaleAndRollbackGuards();
    }

    static async Task AssertLockerMutationAndMercenaryOfferGuards()
    {
        TestEnvironment.OpenOwnSaves("trade-offered-integrity");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string ch = "OffChar" + suffix;
        const byte lockerRow = 112;
        var previousLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var lifetime = new ModuleLifetime("Deepwater");
        try
        {
            DeepwaterModule.LoadData();
            new DeepwaterModule().Load(Context(lifetime));
            var layout = new AreaLayout(0x235c, "1_1_town", 300, 300, 100, 100, null, []);
            var instance = new InstanceState();
            var player = new Player(layout, 1, 1)
            {
                Instance = instance,
                Character = { Account = "Acc" + ch, Name = ch, League = "Allflame" },
                PlayerLife = 100,
                ModuleWindow = "deepwater-locker",
            };
            player.Connection.Outbox = (_, _) => Task.CompletedTask;

            var inv = PlayerInventories.For(ch, Program.Items);
            inv.ClearRow(PlayerInventories.MainInventory);

            var sulphurType = Program.Items.Find("Metadata/Items/Currency/CurrencyDeepwater")!;
            var wisdomType = Program.Items.Find("Metadata/Items/Currency/CurrencyIdentification")!;
            var ringType = Program.Items.Find("Metadata/Items/Rings/Ring1")!;
            var seedSulphur = inv.Add(PlayerInventories.MainInventory, 0, 0, ItemCatalog.Create(sulphurType) with { StackSize = 5 });
            var offeredSulphur = inv.Add(PlayerInventories.MainInventory, 1, 0, ItemCatalog.Create(sulphurType) with { StackSize = 10 });
            var unidRing = inv.Add(PlayerInventories.MainInventory, 2, 0, ItemCatalog.Create(ringType) with { Identified = false });
            var wisdom = inv.Add(PlayerInventories.MainInventory, 3, 0, ItemCatalog.Create(wisdomType) with { StackSize = 2 });
            var mercRing = inv.Add(PlayerInventories.Mercenary1, 9, 0, ItemCatalog.Create(ringType));

            // Legitimately store the first 5-stack in the locker so a partial destination stack exists.
            Assert.True(await GameEvents.AnyPacket(player, InstanceItems.LockerMoveId, LockerMovePacket(seedSulphur.Id)));
            Assert.Equal(5, inv.Items(lockerRow).Sum(i => i.Item.StackSize));

            // Offer the 10-stack of Dead Man's Sulphur and the unidentified ring.
            Assert.NotNull(inv.Offer(PlayerInventories.MainInventory, offeredSulphur.Id, 0, 0, ShapeOf));
            Assert.NotNull(inv.Offer(PlayerInventories.MainInventory, unidRing.Id, 1, 0, ShapeOf));

            // 1. Locker QuickMove (Store) must not merge an offered stack into the locker and leave the source intact (duplication).
            await GameEvents.AnyPacket(player, InstanceItems.LockerMoveId, LockerMovePacket(offeredSulphur.Id));
            Assert.Equal(5, inv.Items(lockerRow).Sum(i => i.Item.StackSize));
            Assert.Equal(10, inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == offeredSulphur.Id).Item.StackSize);

            // 2. Unlocked mercenary gear cannot be offered directly from Mercenary1..3.
            Assert.Null(inv.Offer(PlayerInventories.Mercenary1, mercRing.Id, 2, 0, ShapeOf));

            // 3. SetStackSize, StackInto (AddStacked), ClearRow, Change, SetItemNote, IdentifyAll, and ItemMoves.Use
            // must not mutate/erase offered items or consume currency targeting them.
            Assert.Null(inv.SetStackSize(PlayerInventories.MainInventory, offeredSulphur.Id, 5));
            Assert.Equal(10, inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == offeredSulphur.Id).Item.StackSize);

            Assert.Null(inv.Change(PlayerInventories.MainInventory, unidRing.Id, i => i with { Identified = true }));
            Assert.Null(inv.SetItemNote(PlayerInventories.MainInventory, unidRing.Id, "~price 1 mirror"));
            Assert.Empty(inv.IdentifyAll(PlayerInventories.MainInventory));
            var stash = AccountStash.For("Acc" + ch, Program.Items);
            Assert.Null(ItemMoves.Use(inv, stash,
                new(null, PlayerInventories.MainInventory, wisdom.Id),
                new(null, PlayerInventories.MainInventory, unidRing.Id),
                unidRing.Item with { Identified = true }, null));
            Assert.False(inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == unidRing.Id).Item.Identified);
            Assert.Equal(2, inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == wisdom.Id).Item.StackSize);

            var incoming = inv.AddStacked(PlayerInventories.MainInventory, ItemCatalog.Create(sulphurType) with { StackSize = 5 }, ShapeOf);
            Assert.Equal(0, incoming.Left);
            Assert.Equal(10, inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == offeredSulphur.Id).Item.StackSize);
            Assert.Equal(15, inv.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == sulphurType.Hash).Sum(i => i.Item.StackSize));

            Assert.Empty(inv.ClearRow(PlayerInventories.MainInventory));
            Assert.Contains(inv.Items(PlayerInventories.MainInventory), i => i.Id == offeredSulphur.Id);

            // 4. Nearest legitimate behavior: after CancelOffers(), QuickMove stores cleanly in the locker and survives reload.
            Assert.Equal(2, inv.CancelOffers().Count);
            await GameEvents.AnyPacket(player, InstanceItems.LockerMoveId, LockerMovePacket(offeredSulphur.Id));
            Assert.Equal(15, inv.Items(lockerRow).Sum(i => i.Item.StackSize));
            Assert.Equal(5, inv.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == sulphurType.Hash).Sum(i => i.Item.StackSize));

            PlayerInventories.Forget(ch);
            inv = PlayerInventories.For(ch, Program.Items);
            Assert.Equal(15, inv.Items(lockerRow).Sum(i => i.Item.StackSize));
            Assert.Equal(5, inv.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == sulphurType.Hash).Sum(i => i.Item.StackSize));
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            GameEventOwners.Release("Deepwater", GameEventOwners.ModuleRank);
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
            else Program.SetGameLogic(null!);
            PlayerInventories.Forget(ch);
            AccountStash.Forget("Acc" + ch);
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    static async Task AssertSimultaneousTradeNpcSaleAndRollbackGuards()
    {
        TestEnvironment.OpenOwnSaves("trade-npc-scam");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string charA = "TradeA" + suffix;
        string charB = "TradeB" + suffix;
        Player? a = null, b = null;
        try
        {
            var layout = new AreaLayout(0x235c, "1_1_town", 300, 300, 100, 100, null, []);
            var instance = new InstanceState();
            a = new Player(layout, 1, 1) { Instance = instance, Character = { Account = "Acc" + charA, Name = charA, League = "Standard" }, PlayerLife = 100 };
            b = new Player(layout, 2, 1) { Instance = instance, Character = { Account = "Acc" + charB, Name = charB, League = "Standard" }, PlayerLife = 100 };
            a.Connection.Outbox = (_, _) => Task.CompletedTask;
            b.Connection.Outbox = (_, _) => Task.CompletedTask;
            a.Connection.PlayerSent = b.Connection.PlayerSent = true;
            instance.AddPlayer(a);
            instance.AddPlayer(b);

            var invA = PlayerInventories.For(charA, Program.Items);
            var invB = PlayerInventories.For(charB, Program.Items);
            invA.ClearRow(PlayerInventories.MainInventory);
            invB.ClearRow(PlayerInventories.MainInventory);

            var wisdomType = Program.Items.Find("Metadata/Items/Currency/CurrencyIdentification")!;
            var ringType = Program.Items.Find("Metadata/Items/Rings/Ring1")!;
            var aWisdom = invA.Add(PlayerInventories.MainInventory, 0, 0, ItemCatalog.Create(wisdomType) with { StackSize = 10 });
            var bRing = invB.Add(PlayerInventories.MainInventory, 0, 0, ItemCatalog.Create(ringType));

            // 1. Open Player Trade; A offers 10 Scrolls of Wisdom, B offers Iron Ring and clicks Accept.
            await SocialFeature.RequestTrade(a, b.Id);
            await SocialFeature.AcceptTradeRequest(b, a.Id);
            var trade = Assert.IsType<PlayerTrade>(a.Trade);

            await SocialFeature.PlayerTradeOffer(a, trade, PlayerInventories.InventoryId(PlayerInventories.MainInventory), aWisdom.Id, 0, 0);
            await SocialFeature.PlayerTradeOffer(b, trade, PlayerInventories.InventoryId(PlayerInventories.MainInventory), bRing.Id, 0, 0);
            await SocialFeature.PlayerTradeAccept(b, trade, trade.Revisions[b].Theirs);

            // 2. Exploit attempt: A opens an NPC Sell Items window while the trade is open (previously wiped A's _offered!).
            var nessa = new SpawnedNpc(new NpcCatalog.Npc(1, "Metadata/NPC/Act1/Nessa", "Nessa", null, null, 0), 100, 100);
            await VendorsFeature.OpenNpcSale(a, nessa);
            Assert.Null(a.Sale);
            Assert.Single(invA.Offered());

            // 3. Nearest legitimate behavior: A accepts the trade -> BOTH sides receive the promised items and persist across reload.
            await SocialFeature.PlayerTradeAccept(a, trade, trade.Revisions[a].Theirs);
            Assert.True(trade.Over);
            Assert.Null(a.Trade);
            Assert.Null(b.Trade);
            Assert.Equal(0, invA.Count(PlayerInventories.MainInventory, wisdomType.Hash));
            Assert.Contains(invA.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ringType.Hash);
            Assert.Equal(10, invB.Count(PlayerInventories.MainInventory, wisdomType.Hash));
            Assert.DoesNotContain(invB.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ringType.Hash);

            PlayerInventories.Forget(charA);
            PlayerInventories.Forget(charB);
            invA = PlayerInventories.For(charA, Program.Items);
            invB = PlayerInventories.For(charB, Program.Items);
            Assert.Contains(invA.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ringType.Hash);
            Assert.Equal(10, invB.Count(PlayerInventories.MainInventory, wisdomType.Hash));

            // 4. Reverse guard: while an NPC sale is open, trade requests involving that player are refused; quest items
            // cannot be offered for sale to NPC vendors; and offering into an already-closed trade must not leave an
            // orphaned _offered lock.
            await VendorsFeature.OpenNpcSale(a, nessa);
            Assert.NotNull(a.Sale);
            var questType = Program.Items.Find("Metadata/Items/QuestItems/Act5/KitavaKey")!;
            var questItem = invA.Add(PlayerInventories.MainInventory, 4, 0, ItemCatalog.Create(questType));
            Assert.True(VendorsFeature.IsQuestItem(a, questItem.Item));
            await VendorsFeature.OfferFromInventory(a, a.Sale!, PlayerInventories.InventoryId(PlayerInventories.MainInventory), questItem.Id);
            await VendorsFeature.OfferForSale(a, a.Sale!, PlayerInventories.InventoryId(PlayerInventories.MainInventory), questItem.Id, 0, 0);
            Assert.Empty(invA.Offered());
            Assert.Contains(invA.Items(PlayerInventories.MainInventory), i => i.Id == questItem.Id);
            await SocialFeature.RequestTrade(a, b.Id);
            Assert.Equal(0u, a.TradeRequestTo);
            await SocialFeature.RequestTrade(b, a.Id);
            Assert.Equal(0u, b.TradeRequestTo);
            await VendorsFeature.CloseSale(a, accepted: false);
            Assert.Null(a.Sale);

            var leftover = invA.Items(PlayerInventories.MainInventory).Single(i => i.Id != questItem.Id);
            await SocialFeature.PlayerTradeOffer(a, trade, PlayerInventories.InventoryId(PlayerInventories.MainInventory), leftover.Id, 0, 0);
            Assert.Empty(invA.Offered());
        }
        finally
        {
            if (a is not null) a.Instance.RemovePlayer(a.Id);
            if (b is not null) b.Instance.RemovePlayer(b.Id);
            PlayerInventories.Forget(charA);
            PlayerInventories.Forget(charB);
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}

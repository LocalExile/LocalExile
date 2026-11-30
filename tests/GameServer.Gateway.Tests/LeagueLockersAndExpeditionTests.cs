using System.Net;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modules.Breach;
using GameServer.Modules.Expedition;

namespace GameServer.Gateway.Tests;

public sealed class LeagueLockersAndExpeditionTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public async Task Locker_affinities_persist_across_reload_and_route_ctrl_clicks_to_special_lockers()
    {
        var catalog = new ItemCatalog("data");
        ExpeditionModule.LoadData();
        LeagueLockers.LoadGameData();
        BreachLocker.LoadGameData();
        TestEnvironment.OpenOwnSaves("lockeraff");
        string account = "LockerAff" + Guid.NewGuid().ToString("N");
        string personalKey = AccountStash.Key(account, "Standard");
        var standard = LeagueCatalog.FromFolder("Leagues").Find("Standard")!;
        var player = new Player(new(ushort.MaxValue, "LockerAffTest", 128, 128, 32, 32, null, []), 0, 1)
            { Character = { Account = account, Name = account, League = "Standard" }, StashOpen = true, PlayerLife = 100, LeagueModule = new LeagueRuntime(standard, ServerLeagues.ModulesOf(standard)) };
        using var wire = new Wire();
        player.Connection.Session = new("locker-aff-test", wire.Stream, wire.Ciphers);
        using var expHook = GameEvents.LockerAffinityStore.Add("Expedition", ExpeditionLocker.StoreFromAffinityAsync);
        using var leagueHook = GameEvents.LockerAffinityStore.Add("Game", LeagueLockers.StoreFromAffinityAsync);
        using var breachHook = GameEvents.LockerAffinityStore.Add("Breach", BreachLocker.StoreFromAffinityAsync);
        try
        {
            var stash = Game.PersonalStashOf(player);
            var items = Game.ItemsOf(player);

            // Toggle Expedition (23), Sentinel (24), and Wombgift (27) locker affinities on tab 0xffff.
            await Game.SetTabAffinities(player, new(InstanceStash.LockerTabIndex, InstanceStash.Personal,
                [(InstanceStash.ExpeditionLockerAffinity, true),
                 (InstanceStash.SentinelLockerAffinity, true),
                 (InstanceStash.BrequelLockerAffinity, true)]));
            wire.Drain();

            uint expectedMask = (1u << InstanceStash.ExpeditionLockerAffinity)
                | (1u << InstanceStash.SentinelLockerAffinity)
                | (1u << InstanceStash.BrequelLockerAffinity);
            Assert.Equal(expectedMask, stash.LockerAffinities);

            // Persists across reload.
            AccountStash.Forget(personalKey);
            Assert.Equal(expectedMask, Game.PersonalStashOf(player).LockerAffinities);

            // Ctrl+click an Expedition Artifact from Main Inventory while Stash is open -> ExpeditionStorage1 (row 69).
            var artifactType = ExpeditionTables.RewardsFor(catalog).Artifacts[1][0]!;
            var artInInv = items.Add(PlayerInventories.MainInventory, 0, 0, ItemCatalog.Create(artifactType) with { StackSize = 15 })!;
            await Game.MoveToAffinityTab(player, new(artInInv.Id, 0, 0, 0, [(InstanceStash.LockerTabIndex, InstanceStash.ExpeditionLockerAffinity)]), "");
            wire.Drain();
            Assert.DoesNotContain(items.Items(PlayerInventories.MainInventory), i => i.Id == artInInv.Id);
            Assert.Equal(15, items.Items(ExpeditionLocker.LockerRow).Where(i => i.Item.TypeHash == artifactType.Hash).Sum(i => (int)i.Item.StackSize));

            // Ctrl+Right-Click (MoveAllOfType) moves all stacks of that artifact into Expedition Locker (row 69).
            var art2 = items.Add(PlayerInventories.MainInventory, 0, 0, ItemCatalog.Create(artifactType) with { StackSize = 10 })!;
            var art3 = items.Add(PlayerInventories.MainInventory, 0, 1, ItemCatalog.Create(artifactType) with { StackSize = 5 })!;
            await Game.MoveToAffinityTab(player, new(art2.Id, InstanceStash.MoveAllOfType, 0, 0, [(InstanceStash.LockerTabIndex, InstanceStash.ExpeditionLockerAffinity)]), "");
            wire.Drain();
            Assert.DoesNotContain(items.Items(PlayerInventories.MainInventory), i => i.Id == art2.Id || i.Id == art3.Id);
            Assert.Equal(30, items.Items(ExpeditionLocker.LockerRow).Where(i => i.Item.TypeHash == artifactType.Hash).Sum(i => (int)i.Item.StackSize));

            // Ctrl+click a Sentinel Drone -> SentinelStorage1 (row 73) in its matching layout region.
            var sentinelType = catalog.All.First(t => t.Class == "SentinelDrone" && t.Id.Contains("SentinelA", StringComparison.OrdinalIgnoreCase));
            var sentInInv = items.Add(PlayerInventories.MainInventory, 1, 0, ItemCatalog.Create(sentinelType))!;
            await Game.MoveToAffinityTab(player, new(sentInInv.Id, 0, 0, 0, [(InstanceStash.LockerTabIndex, InstanceStash.SentinelLockerAffinity)]), "");
            wire.Drain();
            Assert.DoesNotContain(items.Items(PlayerInventories.MainInventory), i => i.Id == sentInInv.Id);
            var storedSent = Assert.Single(items.Items(LeagueLockers.SentinelRow));
            Assert.Equal(sentinelType.Hash, storedSent.Item.TypeHash);

            // Ctrl+click a Wombgift -> BrequelStorage1 (row 101).
            var wombgiftType = catalog.All.FirstOrDefault(t => t.Class == BreachLocker.WombgiftItemClass);
            if (wombgiftType is not null)
            {
                var giftInInv = items.Add(PlayerInventories.MainInventory, 2, 0, ItemCatalog.Create(wombgiftType))!;
                await Game.MoveToAffinityTab(player, new(giftInInv.Id, 0, 0, 0, [(InstanceStash.LockerTabIndex, InstanceStash.BrequelLockerAffinity)]), "");
                wire.Drain();
                Assert.DoesNotContain(items.Items(PlayerInventories.MainInventory), i => i.Id == giftInInv.Id);
                Assert.Contains(items.Items(BreachLocker.LockerRow), i => i.Item.TypeHash == wombgiftType.Hash);
            }
        }
        finally
        {
            PlayerInventories.Forget(account);
            AccountStash.Forget(personalKey);
        }
    }

    [Fact]
    public async Task Expedition_locker_and_vendor_credit_spend_purchase_and_refresh_from_row_69()
    {
        var catalog = new ItemCatalog("data");
        ExpeditionModule.LoadData();
        TestEnvironment.OpenOwnSaves("expvendor");
        string account = "ExpVendor" + Guid.NewGuid().ToString("N");
        string personalKey = AccountStash.Key(account, "Standard");
        var player = new Player(new(ushort.MaxValue, "ExpVendorTest", 128, 128, 32, 32, null, []), 0, 1)
            { Character = { Account = account, Name = account, League = "Standard" } };
        using var wire = new Wire();
        player.Connection.Session = new("exp-vendor-test", wire.Stream, wire.Ciphers);
        try
        {
            var pools = ExpeditionTables.RewardsFor(catalog);

            // Credit all 4 Tujen (Faction2, index 1) artifact tiers + Exotic Coinage directly to row 69.
            var grants = new Dictionary<uint, int>();
            foreach (var art in pools.Artifacts[1])
                if (art is not null) grants[art.Hash] = 5000;
            if (pools.Rerolls[1] is { } coinage)
                grants[coinage.Hash] = 3;

            await ExpeditionLocker.CreditArtifactsToLockerAsync(player, grants);
            wire.Drain();

            foreach (var (hash, count) in grants)
                Assert.Equal(count, ExpeditionLocker.AvailableCurrency(player, hash));

            // Open Tujen's Haggle shop.
            var tujenNpc = Game.Npcs.Find("Metadata/NPC/League/Expedition/HagglerHideout")
                ?? Game.Npcs.Find("Metadata/NPC/League/Expedition/Haggler")!;
            var spawned = new SpawnedNpc(tujenNpc, 10, 10);
            await ExpeditionVendor.OpenAsync(player, 9001, spawned, ExpeditionVendor.VendorKind.Tujen);
            wire.Drain();
            Assert.True(ExpeditionVendor.HasActiveShop(player));

            // Refresh stock using 1 Exotic Coinage from row 69.
            if (pools.Rerolls[1] is { } reroll)
            {
                bool refreshed = await ExpeditionVendor.RefreshActiveShopAsync(player);
                wire.Drain();
                Assert.True(refreshed);
                Assert.Equal(2, ExpeditionLocker.AvailableCurrency(player, reroll.Hash));
            }

            // Spend 100 Lesser Black Scythe Artifacts directly from row 69.
            if (pools.Artifacts[1][0] is { } lesser)
            {
                bool spent = await ExpeditionLocker.TrySpendCurrencyAsync(player, lesser.Hash, 100);
                wire.Drain();
                Assert.True(spent);
                Assert.Equal(4900, ExpeditionLocker.AvailableCurrency(player, lesser.Hash));
            }

            // Logbook refusal checks on row 69 and row 41.
            var logbookType = catalog.All.FirstOrDefault(t => t.Class == "ExpeditionLogbook");
            if (logbookType is not null)
            {
                var logbook = ItemCatalog.Create(logbookType);
                Assert.Null(ExpeditionLocker.Refusal(player, ExpeditionLocker.LockerRow, logbook));
                Assert.Null(ExpeditionLocker.Refusal(player, ExpeditionLocker.MapMissionRow, logbook));
            }
            var nonExp = catalog.All.First(t => t.Class == "Amulet" && t.Supported);
            Assert.NotNull(ExpeditionLocker.Refusal(player, ExpeditionLocker.LockerRow, ItemCatalog.Create(nonExp)));
        }
        finally
        {
            ExpeditionVendor.Clear(player);
            PlayerInventories.Forget(account);
            AccountStash.Forget(personalKey);
        }
    }

    [Fact]
    public void Hideout_invite_targets_and_persistence_work_for_tujen_and_all_league_npcs()
    {
        var catalog = new ItemCatalog("data");
        TestEnvironment.OpenOwnSaves("hideoutinvite");
        string account = "HideoutInvite" + Guid.NewGuid().ToString("N");
        string personalKey = AccountStash.Key(account, "Standard");
        try
        {
            // All four Expedition NPCs plus league masters map to their Hideout placements.
            Assert.Equal("Metadata/NPC/League/Expedition/HagglerHideout",
                NpcCatalog.HideoutInviteTarget("Metadata/NPC/League/Expedition/Haggler")?.HideoutNpcId);
            Assert.Equal("Metadata/NPC/League/Expedition/GamblerHideout",
                NpcCatalog.HideoutInviteTarget("Metadata/NPC/League/Expedition/Gambler")?.HideoutNpcId);
            Assert.Equal("Metadata/NPC/League/Expedition/DealerHideout",
                NpcCatalog.HideoutInviteTarget("Metadata/NPC/League/Expedition/Dealer")?.HideoutNpcId);
            Assert.Equal("Metadata/NPC/League/Expedition/SagaHideout",
                NpcCatalog.HideoutInviteTarget("Metadata/NPC/League/Expedition/Saga")?.HideoutNpcId);
            Assert.Equal("Metadata/NPC/League/Incursion/TreasureHunterHideout",
                NpcCatalog.HideoutInviteTarget("Metadata/NPC/League/Incursion/TreasureHunter")?.HideoutNpcId);

            var stash = AccountStash.For(personalKey, catalog);
            Assert.False(stash.IsHideoutNpcInvited("Metadata/NPC/League/Expedition/HagglerHideout"));
            Assert.True(stash.InviteHideoutNpc("Metadata/NPC/League/Expedition/HagglerHideout"));
            Assert.False(stash.InviteHideoutNpc("Metadata/NPC/League/Expedition/HagglerHideout"));
            Assert.True(stash.IsHideoutNpcInvited("Metadata/NPC/League/Expedition/HagglerHideout"));

            // Persists across reload.
            AccountStash.Forget(personalKey);
            Assert.True(AccountStash.For(personalKey, catalog).IsHideoutNpcInvited("Metadata/NPC/League/Expedition/HagglerHideout"));
        }
        finally
        {
            AccountStash.Forget(personalKey);
        }
    }

    [Fact]
    public void Sentinel_and_necropolis_locker_refusal_guards_accept_only_their_league_items()
    {
        var catalog = new ItemCatalog("data");
        LeagueLockers.LoadGameData();
        var player = new Player(new(ushort.MaxValue, "RefusalTest", 128, 128, 32, 32, null, []), 0, 1)
            { Character = { Account = "RefusalAcc", Name = "RefusalAcc", League = "Standard" } };

        var sentinel = catalog.All.First(t => t.Class == "SentinelDrone");
        var amulet = catalog.All.First(t => t.Class == "Amulet" && t.Supported);
        Assert.Null(LeagueLockers.Refusal(player, LeagueLockers.SentinelRow, ItemCatalog.Create(sentinel)));
        Assert.NotNull(LeagueLockers.Refusal(player, LeagueLockers.SentinelRow, ItemCatalog.Create(amulet)));

        var necro = catalog.All.FirstOrDefault(t => t.Class is "NecropolisPack" or "ItemisedCorpse");
        if (necro is not null)
            Assert.Null(LeagueLockers.Refusal(player, LeagueLockers.NecropolisRow, ItemCatalog.Create(necro)));
        Assert.NotNull(LeagueLockers.Refusal(player, LeagueLockers.NecropolisRow, ItemCatalog.Create(amulet)));
    }

    sealed class Wire : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly TcpClient writer = new();
        readonly TcpClient reader;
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

        public void Drain()
        {
            var stream = reader.GetStream();
            var buf = new byte[4096];
            while (stream.DataAvailable)
                _ = stream.Read(buf, 0, buf.Length);
        }

        public void Dispose() { reader.Dispose(); writer.Dispose(); listener.Stop(); }
    }
}

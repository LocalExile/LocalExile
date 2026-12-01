using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public sealed class SavesAtomicityHardcoreTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Hardcore_death_and_cross_entity_transactions_flush_atomically_to_disk_while_pinned()
    {
        TestEnvironment.OpenOwnSaves("saves-atomicity-hc");
        var catalog = new ItemCatalog("data");
        var scrollType = catalog.Find("Scroll of Wisdom")!;
        var scrollItem = ItemCatalog.Create(scrollType);
        var savedScroll = CharacterSaves.ToSaved(scrollItem, catalog.Mods);

        // A personal stash deposit before death has to survive the same checkpoint as the death marker.
        foreach (bool diskFailure in new[] { false, true })
        {
            string name = diskFailure ? "HcRetry" : "HcCrashVictim";
            string owner = name + "Account";
            var accounts = new AccountService(new SqliteAccountStore(Saves.Db));
            var account = accounts.Register(owner, "test123").Value!;
            var character = accounts.CreateCharacter(account.Id, name, CharacterClass.Witch, "Hardcore").Value!;
            var deposit = new CharacterSaves.SavedPlacement(1, 0, 0, savedScroll);
            string stash = AccountStash.Key(owner, character.League);
            CharacterSaves.Write(name, new(new() { [PlayerInventories.MainInventory] = [deposit] }));
            Saves.PutStash(stash, new([new("1", 0, 0, 0, 0, [])], 0, 100, 0));
            Saves.PutStashTab(stash, 0, []);
            Saves.PinSession(name, owner, character.League);
            try
            {
                Saves.Atomically(() =>
                {
                    Saves.PutCharacterInventories(name, [], null, null);
                    Saves.PutStashTab(stash, 0, [deposit]);
                });
                CharacterSaves.AddExperience(name, 0, _ => 123);
                var layout = new AreaLayout(0x1111, "1_1_2", 64, 64, 32, 32, (_, _) => true, []);
                var player = new Player(layout, 1, 100)
                {
                    Character = { Name = name, Id = character.Id, Account = owner, League = character.League, Hardcore = true },
                    PlayerLife = 0,
                };

                if (diskFailure)
                {
                    using (var block = Saves.Db.Command("CREATE TEMP TRIGGER block_death BEFORE INSERT ON character_module_data BEGIN SELECT RAISE(ABORT, 'disk unavailable'); END"))
                        block.ExecuteNonQuery();
                    try { Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => Game.RecordHardcoreDeath(player)); }
                    finally
                    {
                        using var drop = Saves.Db.Command("DROP TRIGGER temp.block_death");
                        drop.ExecuteNonQuery();
                    }
                    Assert.True(player.Character.HardcoreDeathRecorded);
                    Assert.Equal("1", CharacterSaves.ModuleData(name, Game.HardcoreDeathMark));
                    Game.CommitHardcoreDeath(player);
                }
                else
                {
                    Game.RecordHardcoreDeath(player);
                    PlayerInventories.Forget(name);
                    CharacterSaves.ForgetExperience(name);
                    Saves.Open(Saves.Db.Path); // discard all session caches before recovery
                    Assert.Equal("1", SaveRows.LoadCharacter(Saves.Db, name)!.ModuleData![Game.HardcoreDeathMark]);
                    Assert.Single(SaveRows.LoadStashTab(Saves.Db, stash, 0)!);
                    player.Character.HardcoreDeathRecorded = false;
                    Assert.Throws<InvalidOperationException>(() => Game.RefuseInterruptedHardcoreDeath(player));
                }
                var disk = SaveRows.LoadCharacter(Saves.Db, name)!;
                Assert.Empty(disk.Inventories.GetValueOrDefault(PlayerInventories.MainInventory) ?? []);
                Assert.Equal(123u, disk.Experience);
                Assert.Single(SaveRows.LoadStashTab(Saves.Db, stash, 0)!);
                Assert.Equal("Standard", new SqliteAccountStore(Saves.Db).GetCharacter(character.Id)!.League);
            }
            finally
            {
                PlayerInventories.Forget(name);
                CharacterSaves.ForgetExperience(name);
                Saves.UnpinAndFlushSession(name, owner, character.League);
            }
        }

        // 2. Shared guild stash ("guild:g:42", unpinned) + pinned character must flush atomically in one transaction.
        string alice = "GuildAlice";
        string aliceAcc = "GuildAccA";
        string guildKey = "guild:g:42";
        CharacterSaves.Write(alice, new(new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
        {
            [PlayerInventories.MainInventory] = [new(10, 0, 0, savedScroll)],
        }));
        Saves.PutStash(guildKey, new([new("Guild 1", 1, 0, 0, 0, [])], 0, 100, 0));
        Saves.PutStashTab(guildKey, 0, []);
        Saves.PinSession(alice, aliceAcc, "Standard");
        try
        {
            Saves.Atomically(() =>
            {
                Saves.PutCharacterInventories(alice, new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
                {
                    [PlayerInventories.MainInventory] = [],
                }, null, null);
                Saves.PutStashTab(guildKey, 0, [new(100, 0, 0, savedScroll)]);
            });

            // Simulate crash right after transaction commit: SQLite must show item ONLY in guild stash, NOT duplicated in Alice's inventory.
            var diskAlice = SaveRows.LoadCharacter(Saves.Db, alice)!;
            var diskGuildTab = SaveRows.LoadStashTab(Saves.Db, guildKey, 0)!;
            Assert.Single(diskGuildTab);
            Assert.Empty(diskAlice.Inventories.GetValueOrDefault(PlayerInventories.MainInventory) ?? []);
        }
        finally
        {
            Saves.UnpinAndFlushSession(alice, aliceAcc, "Standard");
        }

        // 3. Player-to-player trade (two distinct pinned characters) must flush both sides atomically.
        string bob = "TradeBob";
        string bobAcc = "TradeAccB";
        CharacterSaves.Write(alice, new(new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
        {
            [PlayerInventories.MainInventory] = [new(20, 0, 0, savedScroll)],
        }));
        CharacterSaves.Write(bob, new(new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
        {
            [PlayerInventories.MainInventory] = [],
        }));
        Saves.PinSession(alice, aliceAcc, "Standard");
        Saves.PinSession(bob, bobAcc, "Standard");
        try
        {
            Saves.Atomically(() =>
            {
                Saves.PutCharacterInventories(alice, new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
                {
                    [PlayerInventories.MainInventory] = [],
                }, null, null);
                Saves.PutCharacterInventories(bob, new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
                {
                    [PlayerInventories.MainInventory] = [new(20, 0, 0, savedScroll)],
                }, null, null);
            });

            // Even if only Bob logs out and Alice crashes, disk must already show both sides atomically committed.
            var diskAlice = SaveRows.LoadCharacter(Saves.Db, alice)!;
            var diskBob = SaveRows.LoadCharacter(Saves.Db, bob)!;
            Assert.Empty(diskAlice.Inventories.GetValueOrDefault(PlayerInventories.MainInventory) ?? []);
            Assert.Single(diskBob.Inventories[PlayerInventories.MainInventory]);

            // 4. Public trade shop ("trade:*") listing + cross-account online async trade must flush atomically with pinned characters.
            string bobTrade = "trade:" + bobAcc;
            Saves.PutStash(bobTrade, new([new("Merchant 1", 2, 0, 0, 0, [])], 0, 200, 0));
            Saves.PutStashTab(bobTrade, 0, []);

            // Step 4a: Bob moves item from pinned inventory into his public trade shop -> both must commit atomically immediately
            // so a crash after Alice buys it cannot duplicate the item back into Bob's inventory.
            Saves.Atomically(() =>
            {
                Saves.PutCharacterInventories(bob, new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
                {
                    [PlayerInventories.MainInventory] = [],
                }, null, null);
                Saves.PutStashTab(bobTrade, 0, [new(200, 0, 0, savedScroll)]);
            });
            Assert.Empty(SaveRows.LoadCharacter(Saves.Db, bob)!.Inventories.GetValueOrDefault(PlayerInventories.MainInventory) ?? []);
            Assert.Single(SaveRows.LoadStashTab(Saves.Db, bobTrade, 0)!);

            // Step 4b: Alice buys from Bob's trade shop -> both Alice and bobTrade commit atomically.
            Saves.Atomically(() =>
            {
                Saves.PutCharacterInventories(alice, new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
                {
                    [PlayerInventories.MainInventory] = [new(200, 0, 0, savedScroll)],
                }, null, null);
                Saves.PutStashTab(bobTrade, 0, []);
            });
            Assert.Single(SaveRows.LoadCharacter(Saves.Db, alice)!.Inventories[PlayerInventories.MainInventory]);
            Assert.Empty(SaveRows.LoadStashTab(Saves.Db, bobTrade, 0)!);

            // 4c. Direct Saves.Db.Atomically SQLite writes (e.g. Settlers VillageStore / meta) mixed with pinned stash must flush atomically.
            Saves.PutStash(aliceAcc, new([new("1", 0, 0, 0, 0, [])], 0, 250, 500));
            Saves.Db.Atomically(() =>
            {
                Saves.PutStash(aliceAcc, new([new("1", 0, 0, 0, 0, [])], 0, 250, 300));
                Saves.Db.SetMeta("test_direct_table_write", "200");
            });
            Assert.Equal(300u, SaveRows.LoadStash(Saves.Db, aliceAcc)!.Gold);
            Assert.Equal("200", Saves.Db.GetMeta("test_direct_table_write"));
        }
        finally
        {
            Saves.UnpinAndFlushSession(alice, aliceAcc, "Standard");
            Saves.UnpinAndFlushSession(bob, bobAcc, "Standard");
        }

        // 5. Legitimate solo pinned gameplay (same account character + own personal stash) must still stay in RAM with zero SQLite writes.
        string solo = "SoloHero";
        string soloAcc = "SoloAcc";
        CharacterSaves.Write(solo, new(new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
        {
            [PlayerInventories.MainInventory] = [new(30, 0, 0, savedScroll)],
        }));
        Saves.PutStash(soloAcc, new([new("1", 0, 0, 0, 0, [])], 0, 300, 0));
        Saves.PutStashTab(soloAcc, 0, []);
        Saves.PinSession("Bystander", "OtherAccount", "Standard");
        Saves.PinSession(solo, soloAcc, "Standard");
        try
        {
            Saves.Atomically(() =>
            {
                Saves.PutCharacterInventories(solo, new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
                {
                    [PlayerInventories.MainInventory] = [],
                }, null, null);
                Saves.PutStashTab(soloAcc, 0, [new(300, 0, 0, savedScroll)]);
            });
            // Still buffered in RAM until FlushSession/UnpinAndFlushSession.
            Assert.Single(SaveRows.LoadCharacter(Saves.Db, solo)!.Inventories[PlayerInventories.MainInventory]);
            Assert.Empty(SaveRows.LoadStashTab(Saves.Db, soloAcc, 0)!);

            Saves.PutCharacter("Bystander", new([], Experience: 50));
            Saves.Atomically(() =>
            {
                Saves.PutCharacterExperience(solo, 60);
                Saves.Db.SetMeta("solo_checkpoint", "1");
            });
            Assert.Single(SaveRows.LoadStashTab(Saves.Db, soloAcc, 0)!);
            Assert.Null(SaveRows.LoadCharacter(Saves.Db, "Bystander"));
        }
        finally
        {
            Saves.UnpinAndFlushSession(solo, soloAcc, "Standard");
            Saves.UnpinAndFlushSession("Bystander", "OtherAccount", "Standard");
        }
        Assert.Empty(SaveRows.LoadCharacter(Saves.Db, solo)!.Inventories.GetValueOrDefault(PlayerInventories.MainInventory) ?? []);
        Assert.Single(SaveRows.LoadStashTab(Saves.Db, soloAcc, 0)!);
    }

    [Fact]
    public void Saves_cache_is_case_insensitive_and_recovers_cleanly_after_failed_flush_unpin()
    {
        TestEnvironment.OpenOwnSaves("saves-case-retry");

        // SQLite NOCASE treats ASCII case variants as one name.
        string charName = "CaseHero";
        string accName = "CaseAcc";
        CharacterSaves.Write(charName, new([], Experience: 100));
        Saves.PutStash(accName, new([new("1", 0, 0, 0, 0, [])], 0, 100, 10));
        Saves.PinSession(charName, accName, "Standard");
        try
        {
            Saves.PutCharacterExperience(charName, 250);
            Assert.Equal(250u, Saves.LoadCharacter("casehero")!.Experience);
            Assert.Equal(250u, Saves.CharacterExperience("CASEHERO").Experience);

            Saves.PutCharacterExperience("CASEHERO", 300);
            Assert.Equal(300u, Saves.LoadCharacter(charName)!.Experience);

            Saves.PutStash("caseacc", new([new("1", 0, 0, 0, 0, [])], 0, 100, 99));
            Assert.Equal(99u, Saves.LoadStash(accName)!.Gold);
        }
        finally
        {
            Saves.UnpinAndFlushSession("casehero", "caseacc", "Standard");
        }
        Assert.Equal(300u, SaveRows.LoadCharacter(Saves.Db, charName)!.Experience);
        Assert.Equal(99u, SaveRows.LoadStash(Saves.Db, accName)!.Gold);

        // SQLite allows these two Unicode names to own separate characters and stashes.
        Saves.PinSession("Éva", "ÉvaAcc", "Standard");
        Saves.PinSession("éva", "évaAcc", "Standard");
        try
        {
            var header = SaveRows.LoadStash(Saves.Db, accName)!;
            Saves.Atomically(() =>
            {
                Saves.PutCharacter("Éva", new([], Experience: 40));
                Saves.PutCharacter("éva", new([], Experience: 70));
                Saves.PutStash("ÉvaAcc", header with { Gold = 4 });
                Saves.PutStash("évaAcc", header with { Gold = 7 });
            });
            Assert.Equal(40u, Saves.LoadCharacter("ÉVA")!.Experience);
            Assert.Equal(70u, Saves.LoadCharacter("éVA")!.Experience);
            Assert.Equal(40u, SaveRows.LoadCharacter(Saves.Db, "Éva")!.Experience);
            Assert.Equal(70u, SaveRows.LoadCharacter(Saves.Db, "éva")!.Experience);
            Assert.Equal(4u, SaveRows.LoadStash(Saves.Db, "ÉvaAcc")!.Gold);
            Assert.Equal(7u, SaveRows.LoadStash(Saves.Db, "évaAcc")!.Gold);
        }
        finally
        {
            Saves.UnpinAndFlushSession("Éva", "ÉvaAcc", "Standard");
            Saves.UnpinAndFlushSession("éva", "évaAcc", "Standard");
        }

        // 2. Failed FlushSession inside UnpinAndFlushSession must not leave an orphaned stale cache entry.
        string retry = "RetryHero";
        string retryAcc = "RetryAcc";
        CharacterSaves.Write(retry, new([], Experience: 100));
        Saves.PinSession(retry, retryAcc, "Standard");
        Saves.PutCharacterExperience(retry, 500);
        Saves.PutStash(retryAcc, new([], 0, 100, 25));

        using (var block = Saves.Db.Command("CREATE TEMP TRIGGER block_retry_xp BEFORE UPDATE ON character_saves WHEN NEW.name = 'RetryHero' BEGIN SELECT RAISE(ABORT, 'disk full'); END"))
            block.ExecuteNonQuery();
        try
        {
            Assert.ThrowsAny<Exception>(() => Saves.UnpinAndFlushSession(retry, retryAcc, "Standard"));
        }
        finally
        {
            using var drop = Saves.Db.Command("DROP TRIGGER IF EXISTS temp.block_retry_xp");
            drop.ExecuteNonQuery();
        }

        // Unpinned after failed flush: LoadCharacter must still see preserved 500 XP (not stale SQLite 100 XP).
        Assert.Equal(500u, Saves.LoadCharacter(retry)!.Experience);

        // Subsequent unpinned write succeeds to SQLite and clears/replaces the dirty cache entry so FlushAll cannot clobber it.
        Assert.True(Saves.PutCharacterExperience(retry, 650));
        Assert.Equal(650u, SaveRows.LoadCharacter(Saves.Db, retry)!.Experience);
        Assert.Equal(25u, SaveRows.LoadStash(Saves.Db, retryAcc)!.Gold);
        Saves.FlushAll();
        Assert.Equal(650u, SaveRows.LoadCharacter(Saves.Db, retry)!.Experience);
        Assert.Equal(650u, Saves.LoadCharacter(retry)!.Experience);
    }
}

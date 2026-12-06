using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class DropDataTests
{
    [Fact]
    public void Drop_tables_come_from_world_db()
    {
        var store = GameData.Store!;
        var counts = store.DropCounts();
        Assert.Equal(36, counts.CurrencyWeights);
        Assert.Equal(659, counts.Bosses);
        Assert.Equal(317, counts.BossItems);
        Assert.Equal(788, counts.CardAreas);
        Assert.Equal(844, counts.ItemWeights);

        var provider = new DropDataProvider();
        Assert.False(provider.HasTable);
        GameDataDrops.Reload(store, provider);
        var drops = provider.Current;
        Assert.True(provider.HasTable);
        // The compiled weight with the client's DropLevel.
        Assert.Equal(15, drops.CurrencyWeights["Metadata/Items/Currency/CurrencyRerollImplicit"].Weight);
        Assert.Equal(35, drops.CurrencyWeights["Metadata/Items/Currency/CurrencyRerollImplicit"].DropLevel);
        // A boss from WorldAreas, categorised by the area's own flags.
        Assert.Equal("campaign", drops.Bosses["Metadata/Monsters/seawitchillusion/BossMerveil"].Category);
        Assert.Equal(0.35, drops.BossItems[("Metadata/Monsters/LeagueAzmeri/VoodooKingBoss/VoodooKingBoss", "Pragmatism")].Chance);
        Assert.Null(drops.BossItems[("Metadata/Monsters/Atziri/Atziri", "The Vertex")].Chance);
        // The Sacred Blossom the Harvest module rolls on a Tier 4 grove boss.
        Assert.Equal(0.12, drops.BossItems[("Metadata/Monsters/LeagueHarvest/Red/HarvestBearBoss", "Metadata/Items/MapFragments/CurrencyHarvestBossKey")].Chance);
        // Oshabi's guaranteed unique: Forbidden Shako's share of the one pick.
        Assert.Equal(0.50, drops.BossItems[("Metadata/Monsters/LeagueHarvest/Oshabi/OshabiBoss", "Forbidden Shako")].Chance);
        // The Incarnation of Fear's guaranteed unique: Servant of Decay's share (AtlasBosses.Drops).
        Assert.Equal(0.50, drops.BossItems[("Metadata/Monsters/AtlasMemory/AngerBoss", "Servant of Decay")].Chance);
        Assert.Equal("3.29.3", drops.ItemWeights[("card", "Metadata/Items/DivinationCards/DivinationCardRainOfChaos")].Patch);

        Assert.Equal(3, LootConstants.Get("boss_first_kill.act.rares", -1, provider));
        Assert.Equal(2, LootConstants.Get("boss_first_kill.act.currency", -1, provider));
        Assert.Equal(2, LootConstants.Get("boss_first_kill.quest.rares", -1, provider));
        Assert.Equal(1, new LootConstant("boss_first_kill.quest.currency", -1, provider).Value);
        Assert.Equal(7.5, LootConstants.Get("no.such.key", 7.5, provider));

        CheckDisabledCardOverlays();
        CheckBadRowsFailTheLoad();
    }

    // A bad row fails the load with a message naming the table, and a reload keeps the previous snapshot.
    static void CheckBadRowsFailTheLoad()
    {
        string folder = Path.Combine(Path.GetTempPath(), "localexile-bad-drop-rows-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "world.db");
            using var store = new GameServer.Storage.GameDataStore(path);
            var provider = new DropDataProvider();
            GameDataDrops.Reload(store, provider);
            var before = provider.Current;

            (string Insert, string Delete, string Table, string Value)[] bad =
            [
                ("INSERT INTO drop_item_weights VALUES ('card', 'BadCard', 9e999, 1, 't', 'estimated', 'p', 's', NULL)",
                    "DELETE FROM drop_item_weights WHERE item_id = 'BadCard'", "drop_item_weights", "BadCard"),
                ("INSERT INTO drop_item_weights VALUES ('card', 'BadCard', -1, 1, 't', 'estimated', 'p', 's', NULL)",
                    "DELETE FROM drop_item_weights WHERE item_id = 'BadCard'", "drop_item_weights", "-1"),
                ("INSERT INTO drop_item_weights VALUES ('card', 'BadCard', 1, 1, 't', 'sure', 'p', 's', NULL)",
                    "DELETE FROM drop_item_weights WHERE item_id = 'BadCard'", "drop_item_weights", "sure"),
                ("INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes) VALUES ('BadBoss', 'BadItem', 'other', 1.5, 'estimated', 't', NULL)",
                    "DELETE FROM drop_boss_items WHERE boss_id = 'BadBoss'", "drop_boss_items", "1.5"),
                ("INSERT INTO drop_currency_weights VALUES ('BadCurrency', 1, 101, 1, 't', 'estimated', NULL)",
                    "DELETE FROM drop_currency_weights WHERE currency_id = 'BadCurrency'", "drop_currency_weights", "101"),
            ];
            foreach (var (insert, delete, table, value) in bad)
            {
                Execute(path, "PRAGMA ignore_check_constraints = ON; " + insert);
                var error = Assert.Throws<InvalidOperationException>(() => GameDataDrops.Reload(store, provider));
                Assert.Contains(table, error.Message);
                Assert.Contains(value, error.Message);
                Assert.Same(before, provider.Current);
                Execute(path, delete);
            }
            Execute(path, "PRAGMA ignore_check_constraints = ON; INSERT INTO unique_weights (name, weight, ruthless_weight) VALUES ('Bad Unique', 1.5, 1)");
            Assert.Contains("unique_weights", Assert.Throws<InvalidOperationException>(() => GameDataWeights.Reload(store, new UniqueWeightProvider())).Message);
            Execute(path, "DELETE FROM unique_weights WHERE name = 'Bad Unique'");
            GameDataDrops.Reload(store, provider); // the clean rows load again
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }

        static void Execute(string path, string sql)
        {
            using var db = GameServer.Storage.SqlUpdater.Open(path);
            using var command = db.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    static void CheckDisabledCardOverlays()
    {
        const string prefix = "Metadata/Items/DivinationCards/DivinationCard";
        string[] disabled = [prefix + "BrokenPromises", prefix + "ParasiticPassengers", prefix + "MagnumOpus"];
        string enabled = prefix + "RainOfChaos";
        var provider = new DropDataProvider();
        GameDataDrops.Reload(GameData.Store!, provider);
        using var overlay = provider.RegisterOverlays(nameof(CheckDisabledCardOverlays),
            disabled.Select(id => new DropPoolEntry(DropPoolCategory.DivinationCard, id, 100)
            {
                Sources = DropSourceMask.MonsterKill | DropSourceMask.Strongbox,
            }));
        var drops = new ItemDrops(Program.Items, dropData: provider);
        var weights = new DropWeights();
        foreach (var item in Program.Items.All.Where(item => item.Class == "DivinationCard"))
            weights.Items[item.Id] = 0;
        foreach (string id in disabled) weights.Items[id] = 1;

        var random = new Random(1);
        Assert.Null(drops.Card(random, 83, weights, DropContext.MonsterKill(MonsterRarity.Normal)));
        Assert.Null(drops.Card(random, 83, weights, DropContext.Strongbox()));

        weights.Items[enabled] = 1;
        Assert.Equal(enabled, drops.Card(random, 83, weights, DropContext.Strongbox())?.Type.Id);
    }

    static void CheckBossExclusiveCards()
    {
        const string card = "Metadata/Items/DivinationCards/DivinationCardTheAspirant";
        const string ordinary = "Metadata/Items/DivinationCards/DivinationCardRainOfChaos";
        const string boss = "Metadata/Monsters/LeagueHarvest/Oshabi/OshabiBoss";
        var provider = new DropDataProvider();
        GameDataDrops.Reload(GameData.Store!, provider);
        var drops = new ItemDrops(Program.Items, dropData: provider);
        var weights = new DropWeights();
        foreach (var item in Program.Items.All.Where(item => item.Class == "DivinationCard"))
            weights.Items[item.Id] = 0;
        weights.Items[card] = 1;

        var random = new Random(1);
        Assert.Null(drops.Card(random, 83, weights));
        Assert.Null(drops.Card(random, 83, weights, DropContext.Strongbox()));

        weights.Items[ordinary] = 1;
        Assert.Equal(ordinary, drops.Card(random, 83, weights)?.Type.Id);
        Assert.Contains(drops.BossDrops(boss, 83, new LowestRoll()), drop => drop.Type.Id == card);
    }

    sealed class LowestRoll : Random
    {
        public override double NextDouble() => 0;
    }

    [Fact]
    public void HardMode_drops_include_atlas_maps()
    {
        var ruthless = new League("Ruthless", "Standard", false, false) { DataSet = "HardMode" };
        var conn = new Player(new(1, "ruthless-drops-test", 100, 100, 10, 10, null, []), 1, 1)
        {
            Character = { League = ruthless.Name },
            LeagueModule = new(ruthless, new HashSet<string>(["Game"])),
        };
        var drops = Game.DropsFor(conn);
        var rng = new Random(1);
        // Force a successful chance roll to isolate base eligibility and the selected tier.
        Assert.Null(drops.Map(1, MonsterRarity.Normal, 0, rng, chanceFactor: 1000));
        var first = drops.Map(58, MonsterRarity.Normal, 0, rng, chanceFactor: 1000);
        Assert.NotNull(first);
        Assert.Equal(1, Game.HardModeAtlas.TierOf(first.Item.TypeHash));
        var map = drops.Map(72, MonsterRarity.Unique, 5, rng, chanceFactor: 1000);
        Assert.NotNull(map);
        Assert.True(map.Type.Supported);
        Assert.Equal(5, Game.HardModeAtlas.TierOf(map.Item.TypeHash));
    }

    [Fact]
    public void Boss_drops_roll_fragments_crests_echoes_currency_and_unique_pools_from_world_db()
    {
        var provider = new DropDataProvider();
        GameDataDrops.Reload(GameData.Store!, provider);
        var drops = new ItemDrops(Program.Items, uniques: new UniqueCatalog(Program.Items), dropData: provider);
        var rng = new Random(42);

        // Guaranteed Shaper Guardian fragment, Elder Guardian fragment, Conqueror crest, and Memory echo.
        var phoenix = drops.BossDrops("Metadata/Monsters/AtlasBosses/PhoenixBoss", 83, rng, provider.Current);
        Assert.Contains(phoenix, d => d.Type.Id == "Metadata/Items/MapFragments/CurrencyShaperFragment1");

        var enslaver = drops.BossDrops("Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1", 83, rng, provider.Current);
        Assert.Contains(enslaver, d => d.Type.Id == "Metadata/Items/MapFragments/CurrencyElderFragment1");

        var baran = drops.BossDrops("Metadata/Monsters/AtlasExiles/AtlasExile1Apparition", 83, rng, provider.Current);
        Assert.Contains(baran, d => d.Type.Id == "Metadata/Items/MapFragments/CurrencySirusFragment2");

        var fragFear = drops.BossDrops("Metadata/Monsters/AtlasMemory/FragmentOfAnger", 83, rng, provider.Current);
        Assert.Contains(fragFear, d => d.Type.Id == "Metadata/Items/MapFragments/AtlasMemory/CurrencyFearKey");

        // Pinnacle bosses roll 1 guaranteed unique from their NULL-chance retail unique pool (including Maven Nucleus).
        var exarch = drops.BossDrops("Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss", 84, rng, provider.Current);
        Assert.Contains(exarch, d => d.Item.Rarity == ItemRarity.Unique && !d.Item.Identified);

        // The Incarnations' uniques have shares (AtlasBosses.Drops picks them); the boss roll keeps the guaranteed Astrolabe.
        var dread = drops.BossDrops("Metadata/Monsters/AtlasMemory/BenevolenceBoss", 83, rng, provider.Current);
        Assert.Single(dread, d => d.Type.Id.StartsWith("Metadata/Items/Currency/Astrolabe", StringComparison.Ordinal));
        Assert.DoesNotContain(dread, d => d.Item.Rarity == ItemRarity.Unique);

        var nucleus = drops.BossDrops("Metadata/Monsters/MavenBoss/MavenBrainBoss", 84, rng, provider.Current);
        Assert.Contains(nucleus, d => d.Item.Rarity == ItemRarity.Unique && !d.Item.Identified);

        // Incarnation of Fear guarantees 1 Astrolabe in BossDrops while leaving explicit-chance uniques to AtlasBosses.Drops.
        for (int i = 0; i < 20; i++)
        {
            var fear = drops.BossDrops("Metadata/Monsters/AtlasMemory/AngerBoss", 84, rng, provider.Current);
            Assert.Single(fear, d => d.Type.Id.StartsWith("Metadata/Items/Currency/Astrolabe", StringComparison.Ordinal));
            Assert.DoesNotContain(fear, d => d.Item.Rarity == ItemRarity.Unique);
        }

        // Mutually-exclusive fragment sets (Shaper, Elder, T17 Nightmare) guarantee exactly 1 fragment on every kill.
        var t17Seen = new HashSet<string>(StringComparer.Ordinal);
        var shaperSeen = new HashSet<string>(StringComparer.Ordinal);
        var elderSeen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 40; i++)
        {
            var t17 = drops.BossDrops("Metadata/Monsters/UnholyTrio/UnholyTrioMapUber", 84, rng, provider.Current)
                .Where(d => d.Type.Id.StartsWith("Metadata/Items/MapFragments/CurrencyUberBossKey", StringComparison.Ordinal)).ToList();
            Assert.Single(t17);
            t17Seen.Add(t17[0].Type.Id);

            var shaperFrags = drops.BossDrops("Metadata/Monsters/AtlasBosses/TheShaperBoss", 84, rng, provider.Current)
                .Where(d => d.Type.Id.StartsWith("Metadata/Items/MapFragments/CurrencyUberElderFragment", StringComparison.Ordinal)).ToList();
            Assert.Single(shaperFrags);
            shaperSeen.Add(shaperFrags[0].Type.Id);

            var elderFrags = drops.BossDrops("Metadata/Monsters/AtlasBosses/TheElder/TheElder", 83, rng, provider.Current)
                .Where(d => d.Type.Id.StartsWith("Metadata/Items/MapFragments/CurrencyUberElderFragment", StringComparison.Ordinal)).ToList();
            Assert.Single(elderFrags);
            elderSeen.Add(elderFrags[0].Type.Id);
        }
        Assert.Contains("Metadata/Items/MapFragments/CurrencyUberBossKeySirus", t17Seen);
        Assert.Contains("Metadata/Items/MapFragments/CurrencyUberBossKeyMaven", t17Seen);
        Assert.Contains("Metadata/Items/MapFragments/CurrencyUberElderFragment3", shaperSeen);
        Assert.Contains("Metadata/Items/MapFragments/CurrencyUberElderFragment4", shaperSeen);
        Assert.Contains("Metadata/Items/MapFragments/CurrencyUberElderFragment1", elderSeen);
        Assert.Contains("Metadata/Items/MapFragments/CurrencyUberElderFragment2", elderSeen);

        // MavenBrainBoss is the sole drop carrier for The Maven encounter (TheMaven rows were deduplicated).
        Assert.Empty(drops.BossDrops("Metadata/Monsters/MavenBoss/TheMaven", 84, rng, provider.Current));
        Assert.DoesNotContain(provider.Current.BossItems.Keys, k => k.BossId == "Metadata/Monsters/MavenBoss/TheMaven");

        // MavenBrainBoss's pool resolves Doppelgänger Guise with its exact umlaut spelling.
        Assert.True(provider.Current.BossItems.ContainsKey(("Metadata/Monsters/MavenBoss/MavenBrainBoss", "Doppelgänger Guise")));

        CheckBossExclusiveCards();
    }
}

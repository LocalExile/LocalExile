using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Delirium;
using GameServer.Modules.Legion;
using GameServer.Modules.Ritual;
using Xunit.Abstractions;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public sealed class LootSystemParityTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Core_loot_modifiers_unique_tiers_currency_cards_maps_and_boss_pools_match_retail_parity()
    {
        TestEnvironment.OpenOwnSaves("loot-parity-core");
        var drops = Game.Drops;
        var catalog = Program.Items;
        var uniques = Game.Uniques;
        var data = DropDataProvider.Default.Current;
        var rng = new Random(3290101);

        // 1. Verify world.db future-proof tables loaded cleanly with zero invalid IDs.
        Assert.True(data.CurrencySources.Count >= 250, $"Expected >= 250 drop_currency_sources rows, got {data.CurrencySources.Count}");
        Assert.True(data.CardSources.Count >= 15, $"Expected >= 15 drop_card_sources rows, got {data.CardSources.Count}");
        Assert.True(data.BossPoolsOrEmpty.Count >= 18, $"Expected >= 18 boss pools, got {data.BossPoolsOrEmpty.Count}");
        Assert.True(data.RewardPoolsOrEmpty.ContainsKey("legion_reward_icons"));
        Assert.True(data.RewardPoolsOrEmpty.ContainsKey("ritual_unique_tier_price"));
        Assert.True(data.UniqueDropLevelsOrEmpty.Count >= 1300);

        // 2. Verify 4-bucket LootModifiers stacking, diminishing returns, and isolation.
        var mfOnly = new LootModifiers(
            RawPlayerIiqPct: 100, RawPlayerIirPct: 300, SkillKillIiqPct: 20, SkillKillIirPct: 40,
            AreaIiqPct: 0, AreaIirPct: 0, MapDroppedMapsRarityPct: 0,
            PartyQuantityFactor: 1.69, MonsterIiqFactor: 1.0, MonsterIirFactor: 1.0, OverlevelPenalty: 0.75);
        // Player IIQ +100% + Skill +20% = +120% folded before DR -> 1 + 120 / (100 + 0.8 * 120) = 1.6122x; never affects maps or containers.
        Assert.InRange(mfOnly.PlayerQuantityFactor, 1.60, 1.62);
        Assert.InRange(1.0 + ItemDrops.EffectivePlayerIiq(50), 1.35, 1.37);
        Assert.InRange(1.0 + ItemDrops.EffectivePlayerIiq(200), 1.76, 1.78);
        Assert.Equal(1.0, mfOnly.MapDropQuantityFactor, precision: 6);
        Assert.Equal(0, mfOnly.MapDropIncreasedRarityPct);
        Assert.Equal(1.0, mfOnly.ContainerQuantityFactor(), precision: 6);
        Assert.Equal(0, mfOnly.ContainerIncreasedRarityPct());
        Assert.Equal(0.75, mfOnly.CurrencyAndCardPenalty, precision: 6);
        // Player IIR +300% + Skill +40% = +340% folded before DR -> 340 / (1 + 0.0025 * 340) = 183.78%.
        Assert.InRange(mfOnly.EffectivePlayerIirPct, 183.5, 184.2);

        // Verify BaseItemTypes.IgnoreQuantBonus is parsed for Cartographer's Chisel & Orb of Horizons.
        Assert.True(catalog.ById("Metadata/Items/Currency/CurrencyMapQuality")!.IgnoreQuantBonus);
        Assert.True(catalog.ById("Metadata/Items/Currency/CurrencyRerollMapType")!.IgnoreQuantBonus);
        Assert.False(catalog.ById("Metadata/Items/Currency/CurrencyRerollRare")!.IgnoreQuantBonus);

        // Verify Map rarity tier offsets: Normal max +0, Magic/Rare max +1, Unique Boss max +2.
        var normalT12 = drops.Map(79, MonsterRarity.Normal, 12, new Random(1), voidstones: 0, chanceFactor: 1000, tierUpgradePermillage: 2000)!;
        var rareT12 = drops.Map(79, MonsterRarity.Rare, 12, new Random(1), voidstones: 0, chanceFactor: 1000, tierUpgradePermillage: 2000)!;
        var bossT12 = drops.Map(79, MonsterRarity.Unique, 12, new Random(1), voidstones: 0, chanceFactor: 1000, tierUpgradePermillage: 2000)!;
        Assert.Equal("Metadata/Items/Maps/MapKeyTier12", normalT12.Type.Id);
        Assert.Equal("Metadata/Items/Maps/MapKeyTier13", rareT12.Type.Id);
        Assert.Equal("Metadata/Items/Maps/MapKeyTier14", bossT12.Type.Id);

        // Verify MapAreaStats does not scale Stats.IsScalable=0 explicit map mods (e.g. map_spawn_two_bosses).
        var unscalableExplicit = new MapMods(new Dictionary<uint, int> { [Stat.MapSpawnTwoBosses] = 1, [Stat.MapItemDropQuantityPlusPct] = 50 })
        {
            ExplicitMods = [new Dictionary<uint, int> { [Stat.MapSpawnTwoBosses] = 1, [Stat.MapItemDropQuantityPlusPct] = 50 }],
        };
        var highEffectAtlas = new Dictionary<uint, int> { [Stat.MapModEffectPlusPctForNonUniqueMaps] = 100 };
        var composedStats = Game.ComposeMapAreaStats(unscalableExplicit, 16, highEffectAtlas, new HashSet<string>(), 0);
        Assert.Equal(1, composedStats[Stat.MapSpawnTwoBosses]);
        Assert.Equal(100, composedStats[Stat.MapItemDropQuantityPlusPct]);

        var juicedMap = new LootModifiers(
            RawPlayerIiqPct: 50, RawPlayerIirPct: 100, SkillKillIiqPct: 0, SkillKillIirPct: 0,
            AreaIiqPct: 120, AreaIirPct: 80, MapDroppedMapsRarityPct: 100,
            PartyQuantityFactor: 1.46, MonsterIiqFactor: 1.5, MonsterIirFactor: 2.0, OverlevelPenalty: 1.0);
        // Area IIQ +120% -> linear 2.20x (no DR), applies to maps and containers; Player IIQ never leaks into them.
        Assert.Equal(2.20, juicedMap.MapDropQuantityFactor, precision: 6);
        Assert.Equal(100, juicedMap.MapDropIncreasedRarityPct);
        Assert.Equal(2.20 * 1.50, juicedMap.ContainerQuantityFactor(50), precision: 6);
        Assert.Equal(170, juicedMap.ContainerIncreasedRarityPct(50)); // 1.8 * 1.5 - 1 = 170%
        // Multiplicative across buckets for monster kills: Player(1.40) * Area(2.20) * Monster(1.50) * Party(1.46).
        Assert.Equal(juicedMap.PlayerQuantityFactor * 2.20 * 1.50 * 1.46, juicedMap.MonsterQuantityWithPartyFactor, precision: 6);

        // 3. Verify live RollMapDropForKill strictly isolates Player IIQ/IIR and Party IIQ from Map drops.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var area = new MapDevice.MapArea(f.Player.Layout.Hash, "MapWorldsStrand", "Strand", 16) { Level = 83 };
            f.Player.Instance.OpenedWith(new MapDevice.Run(f.Player.Character.Name ?? "map-iso", area,
                new MapMods(new Dictionary<uint, int> { [Stat.MapItemDropQuantityPlusPct] = 0 })));
            f.Player.PartySize = 6; // 6-player party (+115% monster qty) MUST NOT boost map drops.
            int soloPartyMaps = 0, highAreaMaps = 0;
            const int trials = 20_000;
            for (int i = 0; i < trials; i++)
                if (Game.RollMapDropForKill(f.Player, 83, MonsterRarity.Rare, 16, rng, 1.0) is not null)
                    soloPartyMaps++;
            // Base rare map drop chance is 5% * SystemSettings map multiplier (~1000 expected in 20k trials, NOT 2150).
            double expectedBase = trials * 0.05 * SystemSettings.Default.DropMultiplier("maps");
            Assert.InRange(soloPartyMaps, expectedBase * 0.80, expectedBase * 1.20);

            // Now test a fresh instance with +100% Area IIQ -> map drops double (~2000 expected).
            using (var fHigh = new TriggeredSummonTests.Fixture())
            {
                var areaHigh = new MapDevice.MapArea(fHigh.Player.Layout.Hash, "MapWorldsStrand", "Strand", 16) { Level = 83 };
                fHigh.Player.Instance.OpenedWith(new MapDevice.Run(fHigh.Player.Character.Name ?? "map-iso-hi", areaHigh,
                    new MapMods(new Dictionary<uint, int> { [Stat.MapItemDropQuantityPlusPct] = 100 })));
                for (int i = 0; i < trials; i++)
                    if (Game.RollMapDropForKill(fHigh.Player, 83, MonsterRarity.Rare, 16, rng, 1.0) is not null)
                        highAreaMaps++;
            }
            Assert.InRange(highAreaMaps, expectedBase * 1.75, expectedBase * 2.25);
            output.WriteLine($"[Map Isolation] 6p 0% AreaIIQ={soloPartyMaps}/{trials} ({100.0 * soloPartyMaps / trials:0.00}%), 100% AreaIIQ={highAreaMaps}/{trials} ({100.0 * highAreaMaps / trials:0.00}%)");

            // Verify PartyQuantityFactor: Standard +23%/player, Ruthless +53%/player.
            f.Player.PartySize = 4;
            Assert.Equal(1.69, Game.PartyQuantityFactor(f.Player), precision: 6);
            f.Player.LeagueModule = ServerLeagues.Resolve(null, "Ruthless", GameServer.Core.Accounts.LeagueCatalog.Startup);
            Assert.True(f.Player.LeagueModule.HardMode);
            Assert.Equal(2.59, Game.PartyQuantityFactor(f.Player), precision: 6);
        }

        // 3b. End-to-End Monster Kill Monte Carlo across Campaign, T1, T16 Alch&Go, T16 Juiced, MF, and Over-levelled Penalty.
        (int Cur, int Eq, int Uniq, int Cards, int Scarabs) SimScenario(string label, int level, int mapTier, string areaId,
            double iiq, int iir, int charLevel, int areaLevel)
        {
            const int nNormal = 6_000, nMagic = 1_200, nRare = 400, nBoss = 80;
            int totalItems = 0, cur = 0, eq = 0, eqRare = 0, eqUnique = 0, cards = 0, scarabs = 0;
            void Run(MonsterRarity r, int n)
            {
                for (int i = 0; i < n; i++)
                {
                    foreach (var d in drops.Roll(level, r, rng, increasedRarity: iir, quantityMultiplier: iiq, rarityMultiplier: 1.0,
                        mapTier: mapTier, mods: null, areaId: areaId, scarabQuantity: 1.0, characterLevel: charLevel, areaLevel: areaLevel))
                    {
                        totalItems++;
                        if (d.Type.Class == "StackableCurrency") cur++;
                        else if (d.Type.Class == "DivinationCard") cards++;
                        else if (d.Type.Class == "MapFragment" && d.Type.Id.Contains("/Scarabs/")) scarabs++;
                        else if (ItemDrops.EquipmentClasses.Contains(d.Type.Class))
                        {
                            eq++;
                            if (d.Item.Rarity == ItemRarity.Rare) eqRare++;
                            else if (d.Item.Rarity == ItemRarity.Unique) eqUnique++;
                        }
                    }
                }
            }
            Run(MonsterRarity.Normal, nNormal);
            Run(MonsterRarity.Magic, nMagic);
            Run(MonsterRarity.Rare, nRare);
            Run(MonsterRarity.Unique, nBoss);
            output.WriteLine($"[Sim {label}] items={totalItems}, cur={cur}, eq={eq} (rare={eqRare} {100.0 * eqRare / Math.Max(1, eq):0.0}%, uniq={eqUnique} {100.0 * eqUnique / Math.Max(1, eq):0.00}%), cards={cards}, scarabs={scarabs}");
            return (cur, eq, eqUnique, cards, scarabs);
        }
        var onLevel = SimScenario("Act4-Aqueduct-L33-OnLevel", 33, 0, "1_4_1", 1.0, 0, 33, 33);
        var penalized = SimScenario("Act4-Aqueduct-L33-CharL68-Penalty", 33, 0, "1_4_1", 1.0, 0, 68, 33);
        // Over-levelled penalty crushes currency & divination cards (~0.175x) while leaving equipment untouched (~1.0x).
        Assert.True(penalized.Cur < onLevel.Cur * 0.25, $"Expected currency penalty: onLevel={onLevel.Cur}, penalized={penalized.Cur}");
        Assert.True(penalized.Cards < onLevel.Cards * 0.35, $"Expected card penalty: onLevel={onLevel.Cards}, penalized={penalized.Cards}");
        Assert.InRange((double)penalized.Eq / onLevel.Eq, 0.88, 1.12);
        var t1 = SimScenario("T1-White-L68", 68, 1, "MapWorldsStrand", 1.0, 0, 75, 68);
        var t16Juiced = SimScenario("T16-Juiced-200IIQ-120IIR", 83, 16, "MapWorldsStrand", 3.0, 120, 95, 83);
        Assert.True(t16Juiced.Cur > t1.Cur * 2.5 && t16Juiced.Eq > t1.Eq * 2.5 && t16Juiced.Uniq > t1.Uniq * 3.0);

        // 3c. Atlas map modifiers: full-stack currency, max-quality flasks, and Voidstone T16 -> T17 Nightmare Map conversion.
        var fullStackMods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapCurrencyDropsFullStackPermillageChance] = 1000,
            [Stat.MapFlasksDropWithMaxQualityChancePct] = 100,
            [Stat.MapWeaponsDrop20PctQualityPctChance] = 100,
        });
        bool sawFullStackCurrency = false, sawMaxQualityFlask = false, sawMaxQualityWeapon = false;
        for (int i = 0; i < 400 && !(sawFullStackCurrency && sawMaxQualityFlask && sawMaxQualityWeapon); i++)
        {
            foreach (var d in drops.Roll(83, MonsterRarity.Unique, rng, increasedRarity: 0, quantityMultiplier: 1.0,
                rarityMultiplier: 1.0, mapTier: 16, mods: fullStackMods, areaId: "MapWorldsStrand"))
            {
                if (d.Type.Class == "StackableCurrency" && d.Type.MaxStack > 1 && d.Item.StackSize == d.Type.MaxStack)
                    sawFullStackCurrency = true;
                if (d.Type.Class.EndsWith("Flask", StringComparison.Ordinal) && d.Item.Quality == 20)
                    sawMaxQualityFlask = true;
                if (d.Type.Components.Contains("Weapon") && d.Item.Quality == 20)
                    sawMaxQualityWeapon = true;
            }
        }
        Assert.True(sawFullStackCurrency, "MapCurrencyDropsFullStackPermillageChance=1000 must drop full currency stacks");
        Assert.True(sawMaxQualityFlask, "MapFlasksDropWithMaxQualityChancePct=100 must drop 20% quality flasks");
        Assert.True(sawMaxQualityWeapon, "MapWeaponsDrop20PctQualityPctChance=100 must drop 20% quality weapons");
        var nightmare = drops.Map(83, MonsterRarity.Unique, 16, rng, voidstones: 4, chanceFactor: 100, nightmareChancePermyriad: 10000);
        Assert.NotNull(nightmare);
        Assert.Equal("Metadata/Items/Maps/MapKeyNightmareBoss", nightmare.Type.Id);

        // 4. Monte Carlo Unique Tier & Zero-Leak Simulation (300,000 rolls at L83 + 50,000 at L50).
        var encounterOnlyNames = uniques.All.Where(u => u.EncounterOnly).Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Original Sin", encounterOnlyNames);
        Assert.Contains("Hateforge", encounterOnlyNames);
        Assert.Contains("Brutal Restraint", encounterOnlyNames);
        Assert.Contains("Eyes of the Greatwolf", encounterOnlyNames);
        Assert.Contains("Reefbane", encounterOnlyNames);
        Assert.Contains("Doppelgänger Guise", encounterOnlyNames);
        Assert.Contains("Paradoxica", encounterOnlyNames);
        Assert.Contains("Shroud of the Lightless", encounterOnlyNames);
        Assert.Contains("The Dark Monarch", encounterOnlyNames);

        // L50 campaign unique drops: ZERO T0s with min_drop_level >= 60 (Mageblood, Headhunter, Defiance, Squire, Kalandra's Touch).
        var lowLeaks = new HashSet<string>();
        for (int i = 0; i < 40_000; i++)
        {
            var u = drops.UniqueDrop(50, rng, out string name, inMap: false);
            Assert.NotNull(u);
            if (encounterOnlyNames.Contains(name)) lowLeaks.Add($"enc:{name}");
            if (name is "Mageblood" or "Headhunter" or "Defiance of Destiny" or "The Squire" or "Rakiata's Dance" or "Kalandra's Touch")
                lowLeaks.Add($"t0@{name}");
        }
        Assert.Empty(lowLeaks);

        // L83 T16 unique tier distribution (100,000 rolls).
        var tierHits = new Dictionary<string, int>(StringComparer.Ordinal) { ["T5"] = 0, ["T4"] = 0, ["T3"] = 0, ["T2"] = 0, ["T1"] = 0, ["T0"] = 0 };
        int magebloods = 0, headhunters = 0, squires = 0, tabulas = 0;
        const int uniqueTrials = 100_000;
        for (int i = 0; i < uniqueTrials; i++)
        {
            var u = drops.UniqueDrop(83, rng, out string name, inMap: true);
            Assert.NotNull(u);
            Assert.DoesNotContain(name, encounterOnlyNames);
            string tier = drops.UniqueTierOf(name);
            tierHits[tier] = tierHits.GetValueOrDefault(tier) + 1;
            if (name == "Mageblood") magebloods++;
            else if (name == "Headhunter") headhunters++;
            else if (name == "The Squire") squires++;
            else if (name == "Tabula Rasa") tabulas++;
        }
        output.WriteLine($"[Unique Tiers L83 n={uniqueTrials}] " + string.Join(", ",
            new[] { "T5", "T4", "T3", "T2", "T1", "T0" }.Select(t => $"{t}={tierHits[t]} ({100.0 * tierHits[t] / uniqueTrials:0.000}%)")));
        output.WriteLine($"[Unique Parity L83] Mageblood={magebloods}, Headhunter={headhunters}, Squire={squires}, Tabula={tabulas}");
        Assert.True(tierHits["T5"] > tierHits["T4"]);
        Assert.True(tierHits["T4"] > tierHits["T3"]);
        Assert.True(tierHits["T3"] > tierHits["T2"]);
        Assert.True(tierHits["T2"] > tierHits["T1"]);
        Assert.True(tierHits["T1"] > tierHits["T0"]);
        Assert.InRange(100.0 * tierHits["T0"] / uniqueTrials, 0.003, 0.040);
        Assert.InRange(100.0 * tierHits["T1"] / uniqueTrials, 0.020, 0.14);
        Assert.True(tabulas > 15, $"Tabula Rasa should no longer be crushed 100x at L83 (got {tabulas})");
        // Verify Mageblood/Headhunter/Squire have identical theoretical weight (no 100x belt drop-level decay crush!),
        // and verify Ruthless (HardMode) monotonicity: every droppable unique has ruthless_weight <= standard weight,
        // and T0/T1 chase uniques are strictly rarer in share AND per-kill in Ruthless than Standard.
        Assert.Equal(drops.UniqueWeight("Mageblood"), drops.UniqueWeight("The Squire"), precision: 6);
        Assert.Equal(drops.UniqueWeight("Mageblood"), drops.UniqueWeight("Headhunter"), precision: 6);
        var hardDrops = new ItemDrops(Game.HardModeItems, Game.HardModeRolls, hardMode: true,
            maps: Game.HardModeAtlas, uniques: Game.HardModeUniques);
        double stdSum = 0, ruthSum = 0;
        foreach (var u in uniques.All)
        {
            if (u.EncounterOnly) continue;
            double sw = drops.UniqueWeight(u.Name);
            double rw = hardDrops.UniqueWeight(u.Name);
            if (sw <= 0) continue;
            stdSum += sw;
            ruthSum += rw;
            Assert.True(rw <= sw + 1e-6, $"Ruthless weight inversion on {u.Name}: std={sw}, ruth={rw}");
        }
        foreach (string chase in new[] { "Mageblood", "Headhunter", "The Squire", "Yoke of Suffering", "Ralakesh's Impatience" })
        {
            double stdShare = drops.UniqueWeight(chase) / stdSum;
            double ruthShare = hardDrops.UniqueWeight(chase) / ruthSum;
            Assert.True(ruthShare < stdShare, $"Expected Ruthless share < Standard share for {chase}: std={stdShare}, ruth={ruthShare}");
        }
        // Verify 100% active Scarabs are weighted (including Harbinger, Trarthan, Sekhema, Beyond Corruption, etc.).
        Assert.Equal(130, drops.ActiveScarabs.Count);
        Assert.All(drops.ActiveScarabs, s => Assert.True(drops.PublishedCategoryWeight("scarab", s.Id) > 0, $"Unweighted active scarab: {s.Id}"));
        // Verify future-proof drop_reward_pools roll cleanly (Oils, Resonators, Omens, Tainted Currency).
        Assert.NotNull(drops.RewardPoolDrop("blight_oils", 83, rng));
        Assert.NotNull(drops.RewardPoolDrop("delve_resonators", 83, rng));
        Assert.NotNull(drops.RewardPoolDrop("ritual_omens", 83, rng));
        Assert.NotNull(drops.RewardPoolDrop("beyond_tainted_currency", 83, rng));

        // 5. Monte Carlo Currency Distribution & Level Gate (60,000 rolls at L83 + 15,000 at L10).
        var curL83 = new Dictionary<string, int>(StringComparer.Ordinal);
        const int curTrials = 60_000;
        for (int i = 0; i < curTrials; i++)
        {
            var c = drops.CurrencyDrop(83, rng)!;
            curL83[c.Type.Name] = curL83.GetValueOrDefault(c.Type.Name) + 1;
        }
        for (int i = 0; i < 15_000; i++)
        {
            var c = drops.CurrencyDrop(10, rng, excludeScrolls: true)!;
            Assert.NotEqual("Scroll of Wisdom", c.Type.Name);
            Assert.NotEqual("Portal Scroll", c.Type.Name);
            Assert.NotEqual("Mirror of Kalandra", c.Type.Name);
            Assert.NotEqual("Divine Orb", c.Type.Name);
            Assert.NotEqual("Exalted Orb", c.Type.Name);
        }
        output.WriteLine($"[Currency L83 n={curTrials}] Wisdom={curL83.GetValueOrDefault("Scroll of Wisdom")}, Chaos={curL83.GetValueOrDefault("Chaos Orb")}, Exalt={curL83.GetValueOrDefault("Exalted Orb")}, Divine={curL83.GetValueOrDefault("Divine Orb")}, Mirror={curL83.GetValueOrDefault("Mirror of Kalandra")}");
        Assert.True(curL83.GetValueOrDefault("Scroll of Wisdom") > curL83.GetValueOrDefault("Chaos Orb"));
        Assert.True(curL83.GetValueOrDefault("Chaos Orb") > curL83.GetValueOrDefault("Divine Orb"));

        // 6. Divination Card & Scarab Hygiene (30,000 rolls): ZERO disabled cards, ZERO boss-only cards, ZERO retired scarabs.
        var disabledCardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Metadata/Items/DivinationCards/DivinationCardBrokenPromises",
            "Metadata/Items/DivinationCards/DivinationCardMagnumOpus",
            "Metadata/Items/DivinationCards/DivinationCardParasiticPassengers",
            "Metadata/Items/DivinationCards/DivinationCardTheCartographer",
            "Metadata/Items/DivinationCards/DivinationCardTheCheater",
            "Metadata/Items/DivinationCards/DivinationCardTheEmptiness",
            "Metadata/Items/DivinationCards/DivinationCardTheLanding",
            "Metadata/Items/DivinationCards/DivinationCardTheObscured",
        };
        var bossOnlyCardNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "The Admirer", "The Endless Darkness", "The Aspirant", "The Awakened",
            "The Eldritch Decay", "The Destination", "The Sword King's Salute", "Dying Light",
        };
        for (int i = 0; i < 15_000; i++)
        {
            var unscoped = drops.Card(rng, 83)!;
            Assert.DoesNotContain(unscoped.Type.Id, disabledCardIds);
            Assert.DoesNotContain(unscoped.Type.Name, bossOnlyCardNames);
            var mapped = drops.Card(rng, 83, "MapWorldsStrand", 16)!;
            Assert.DoesNotContain(mapped.Type.Id, disabledCardIds);
            Assert.DoesNotContain(mapped.Type.Name, bossOnlyCardNames);
            var scarab = drops.Scarab(rng, 83)!;
            string firstWord = scarab.Type.Name.Split(' ')[0];
            Assert.True(firstWord is not ("Rusted" or "Polished" or "Gilded" or "Winged"), $"Retired scarab leaked: {scarab.Type.Name}");
        }

        // 7. Data-Driven Pinnacle Boss Drop Pools (5,000 kills each across Normal & Uber bosses).
        const int bossKills = 5_000;
        int shaperTouch = 0, shaperDyingSun = 0, shaperStarforgeNormal = 0, shaperStarforgeUber = 0;
        int elderWatcher = 0, sirusAwakener = 0, mavenProgenesisNormal = 0, mavenProgenesisUber = 0;
        int exarchOmniNormal = 0, exarchOmniUber = 0, eaterAshesUber = 0;
        for (int i = 0; i < bossKills; i++)
        {
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasBosses/TheShaperBoss", 84, rng, isUber: false))
            {
                if (d.Type.Id == catalog.Find(uniques.Find("Shaper's Touch")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) shaperTouch++;
                if (d.Type.Id == catalog.Find(uniques.Find("Dying Sun")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) shaperDyingSun++;
                if (d.Type.Id == catalog.Find(uniques.Find("Starforge")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) shaperStarforgeNormal++;
            }
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasBosses/TheShaperBoss", 85, rng, isUber: true))
                if (d.Type.Id == catalog.Find(uniques.Find("Starforge")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) shaperStarforgeUber++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasBosses/TheElder/TheElder", 84, rng, isUber: false))
                if (d.Type.Id == catalog.Find(uniques.Find("Watcher's Eye")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) elderWatcher++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasExiles/AtlasExile5", 84, rng, isUber: false))
                if (d.Type.Name == "Awakener's Orb") sirusAwakener++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/MavenBoss/MavenBrainBoss", 84, rng, isUber: false))
                if (d.Type.Id == catalog.Find(uniques.Find("Progenesis")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) mavenProgenesisNormal++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/MavenBoss/MavenBrainBoss", 85, rng, isUber: true))
                if (d.Type.Id == catalog.Find(uniques.Find("Progenesis")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) mavenProgenesisUber++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss", 84, rng, isUber: false))
                if (d.Type.Id == catalog.Find(uniques.Find("Crystallised Omniscience")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) exarchOmniNormal++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss", 85, rng, isUber: true))
                if (d.Type.Id == catalog.Find(uniques.Find("Crystallised Omniscience")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) exarchOmniUber++;
            foreach (var d in drops.BossDrops("Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss", 85, rng, isUber: true))
                if (d.Type.Id == catalog.Find(uniques.Find("Ashes of the Stars")!.BaseTypeId)!.Id && d.Item.Rarity == ItemRarity.Unique) eaterAshesUber++;
        }
        output.WriteLine($"[Bosses n={bossKills}] ShaperTouch={100.0 * shaperTouch / bossKills:0.0}%, DyingSun={100.0 * shaperDyingSun / bossKills:0.0}%, UberStarforge={100.0 * shaperStarforgeUber / bossKills:0.0}%, ElderWatchersEye={100.0 * elderWatcher / bossKills:0.0}%, SirusAwakener={100.0 * sirusAwakener / bossKills:0.0}%, UberProgenesis={100.0 * mavenProgenesisUber / bossKills:0.0}%, UberOmni={100.0 * exarchOmniUber / bossKills:0.0}%, UberAshes={100.0 * eaterAshesUber / bossKills:0.0}%");
        Assert.InRange(100.0 * shaperTouch / bossKills, 51.0, 61.0);
        Assert.InRange(100.0 * shaperDyingSun / bossKills, 1.8, 4.5);
        Assert.Equal(0, shaperStarforgeNormal);
        Assert.InRange(100.0 * shaperStarforgeUber / bossKills, 3.5, 6.8);
        Assert.InRange(100.0 * elderWatcher / bossKills, 21.0, 29.0);
        Assert.InRange(100.0 * sirusAwakener / bossKills, 16.5, 23.5);
        Assert.Equal(0, mavenProgenesisNormal);
        Assert.InRange(100.0 * mavenProgenesisUber / bossKills, 1.8, 4.5);
        Assert.Equal(0, exarchOmniNormal);
        Assert.InRange(100.0 * exarchOmniUber / bossKills, 4.2, 8.0);
        Assert.InRange(100.0 * eaterAshesUber / bossKills, 4.2, 8.0);
    }

    [Fact]
    public void Legion_strongboxes_ritual_simulacrum_and_league_content_match_retail_drop_parity()
    {
        TestEnvironment.OpenOwnSaves("loot-parity-content");
        var legionData = LegionData.Current;
        var rng = new Random(3290202);

        // 1. Legion Monte Carlo: Baseline vs Juiced (War Supplies, Force Hoard, Extra Sergeants, Both Generals, Extra Rewards).
        const int legionRuns = 2_000;
        var emptyStats = new Dictionary<uint, int>();
        var juicedStats = new Dictionary<uint, int>
        {
            [Stat.MapLegionArmyAdditionalWarChest] = 1,
            [Stat.MapLegionLeagueForceWarChest] = 1,
            [Stat.MapLegionLeagueForceGeneral] = 1,
            [Stat.MapLegionGeneralsSpawnBothGenerals] = 1,
            [Stat.MapLegionAdditionalNumberOfSergeants] = 2,
            [Stat.MapLegionSergeantsRewardAdditionalChancePct] = 50,
            [Stat.MapLegionChestsContainsAnAdditionalReward] = 1,
            [Stat.MapLegionMonstersWithRewardsHavePctChanceToGainAdditionalReward] = 50,
        };
        int baseChests = 0, baseHoards = 0, juicedChests = 0, juicedHoards = 0, juicedGenerals = 0;
        var iconCounts = new Dictionary<int, int>();
        for (int i = 0; i < legionRuns; i++)
        {
            var basePlan = LegionArmy.Plan(legionData, 83, "MapWorldsDunes", emptyStats, rng);
            foreach (var f in basePlan.Factions)
            {
                // Normal War Chests are NEVER erased when a War Hoard spawns.
                int normals = f.Chests.Count(c => !c.WarHoard);
                int hoards = f.Chests.Count(c => c.WarHoard);
                Assert.True(normals >= 1, "War Hoard must not erase normal War Chests");
                baseChests += f.Chests.Length;
                baseHoards += hoards;
                foreach (var c in f.Chests)
                    foreach (int row in c.Rewards ?? [])
                        iconCounts[row] = iconCounts.GetValueOrDefault(row) + 1;
            }
            var jPlan = LegionArmy.Plan(legionData, 83, "MapWorldsDunes", juicedStats, rng);
            int runGenerals = 0;
            foreach (var f in jPlan.Factions)
            {
                int hoards = f.Chests.Count(c => c.WarHoard);
                Assert.True(hoards >= 1, "War Supplies + ForceWarChest must guarantee at least 1 War Hoard per army");
                juicedChests += f.Chests.Length;
                juicedHoards += hoards;
                runGenerals += f.Squads.Where(q => q.Tier == 3).Sum(q => q.Count);
                Assert.All(f.Chests, c => Assert.True(c.Rewards!.Length >= (c.WarHoard ? 3 : 2)));
            }
            Assert.Equal(2, runGenerals);
            juicedGenerals += runGenerals;
        }
        output.WriteLine($"[Legion n={legionRuns}] Base chests/enc={(double)baseChests / legionRuns:0.00} (hoards={(double)baseHoards / legionRuns:0.00}) | Juiced chests/enc={(double)juicedChests / legionRuns:0.00} (hoards={(double)juicedHoards / legionRuns:0.00}, generals={(double)juicedGenerals / legionRuns:0.00})");
        output.WriteLine($"[Legion Icons] Armour(5)={iconCounts.GetValueOrDefault(5)}, Weapons(6)={iconCounts.GetValueOrDefault(6)}, Currency(0)={iconCounts.GetValueOrDefault(0)}, Scarabs(13)={iconCounts.GetValueOrDefault(13)}, Harbinger(8)={iconCounts.GetValueOrDefault(8)}, Abyss(7)={iconCounts.GetValueOrDefault(7)}");
        Assert.True((double)juicedChests / legionRuns > (double)baseChests / legionRuns + 1.5);
        Assert.True((double)juicedHoards / legionRuns >= 2.1);
        // Weighted icon distribution: Armour/Weapons must significantly outnumber Abyss/Harbinger (not 1/16 uniform).
        Assert.True(iconCounts.GetValueOrDefault(5) > iconCounts.GetValueOrDefault(7) * 2.5);
        Assert.True(iconCounts.GetValueOrDefault(0) > iconCounts.GetValueOrDefault(8) * 2.0);

        // Verify narrow-map LegionFormation guaranteed placement never drops chests or generals.
        var narrowLayout = new AreaLayout(0x1e9, "NarrowCorridor", 140, 140, 70, 70, (x, y) => Math.Abs(x - 70) <= 18 && y >= 20 && y <= 120, []);
        var narrowPlayer = new Player(narrowLayout, 1, 1) { Instance = new InstanceState() };
        var narrowPlan = LegionArmy.Plan(legionData, 83, "MapWorldsDunes", juicedStats, new Random(77));
        for (int i = 0; i < narrowPlan.Factions.Length; i++)
        {
            var formation = new LegionFormation(narrowPlayer, new Random(77 + i), 70, 70, 0.0, i, narrowPlan.Factions[i], _ => 4);
            foreach (var c in narrowPlan.Factions[i].Chests)
                Assert.NotNull(formation.Place(c.FromPct, c.ToPct, 4, centred: false, guaranteed: true));
        }

        // 2. Strongbox Area IIQ & Party Isolation Simulation (500 boxes each).
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var arcanist = StrongboxCatalog.All.First(b => b.Kind == StrongboxCatalog.Contents.Currency);
            var diviner = StrongboxCatalog.All.First(b => b.Kind == StrongboxCatalog.Contents.Card);
            var cartographer = StrongboxCatalog.All.First(b => b.Kind == StrongboxCatalog.Contents.Map);
            var armourer = StrongboxCatalog.All.First(b => b.Kind == StrongboxCatalog.Contents.Armour);
            var plainMap = new MapMods(new Dictionary<uint, int>());
            var highAreaMap = new MapMods(new Dictionary<uint, int> { [Stat.MapItemDropQuantityPlusPct] = 100 });

            int plainArc = 0, areaArc = 0, partyArc = 0, soloDiv = 0, partyDiv = 0, soloCarto = 0, partyCarto = 0;
            const int boxTrials = 500;
            f.Player.PartySize = 1;
            for (int i = 0; i < boxTrials; i++)
            {
                plainArc += StrongboxLoot.Roll(f.Player, arcanist, _ => 0, 83, plainMap, rng).Count;
                areaArc += StrongboxLoot.Roll(f.Player, arcanist, _ => 0, 83, highAreaMap, rng).Count;
                soloDiv += StrongboxLoot.Roll(f.Player, diviner, _ => 0, 83, plainMap, rng).Count;
                soloCarto += StrongboxLoot.Roll(f.Player, cartographer, _ => 0, 83, plainMap, rng).Count;
            }
            f.Player.PartySize = 5; // +92% party qty: applies to Arcanist's, NEVER to Diviner's or Cartographer's!
            for (int i = 0; i < boxTrials; i++)
            {
                partyArc += StrongboxLoot.Roll(f.Player, arcanist, _ => 0, 83, plainMap, rng).Count;
                partyDiv += StrongboxLoot.Roll(f.Player, diviner, _ => 0, 83, plainMap, rng).Count;
                partyCarto += StrongboxLoot.Roll(f.Player, cartographer, _ => 0, 83, plainMap, rng).Count;
            }
            output.WriteLine($"[Strongboxes n={boxTrials}] Arcanist: 1p/0%={plainArc}, 1p/100%MapIIQ={areaArc}, 5p/0%={partyArc} | Diviner: 1p={soloDiv}, 5p={partyDiv} | Carto: 1p={soloCarto}, 5p={partyCarto}");
            Assert.True(areaArc > plainArc * 1.75, "Map IIQ must scale Strongbox quantity");
            Assert.True(partyArc > plainArc * 1.65, "Party IIQ must scale Arcanist's Strongbox");
            Assert.InRange((double)partyDiv / soloDiv, 0.85, 1.15);
            Assert.InRange((double)partyCarto / soloCarto, 0.85, 1.15);

            // Armourer's Strongbox with additional unique mod must drop ONLY armour uniques; Mirrored Strongbox keeps
            // originals unmirrored and marks only copies Mirrored; Jeweller's Strongbox includes Belts; Legion Essences
            // at L83 retire Whispering..Wailing; ModStacks drops MaxStack==1 Timeless Emblems cleanly.
            var armourClasses = new HashSet<string> { "Body Armour", "Helmet", "Gloves", "Boots", "Shield" };
            var armourBox = StrongboxLoot.Roll(f.Player, armourer, s => s == "chest_drop_additional_number_of_uniques_of_drop_pool_types" ? 5 : 0, 83, plainMap, rng);
            var rolledUniques = armourBox.Where(d => d.Item.Rarity == ItemRarity.Unique).ToList();
            Assert.True(rolledUniques.Count >= 5);
            Assert.All(rolledUniques, d => Assert.Contains(d.Type.Class, armourClasses));
            var mirroredBox = StrongboxLoot.Roll(f.Player, armourer, s => s == "dropped_items_are_duplicated" ? 1 : 0, 83, plainMap, rng);
            Assert.True(mirroredBox.Count >= 2 && mirroredBox.Any(d => !d.Item.Mirrored) && mirroredBox.Any(d => d.Item.Mirrored));
            var jeweller = StrongboxCatalog.All.First(b => b.Kind == StrongboxCatalog.Contents.Jewellery);
            var jewellerDrops = Enumerable.Range(0, 60).SelectMany(_ => StrongboxLoot.Roll(f.Player, jeweller, _ => 0, 83, plainMap, rng)).ToList();
            Assert.Contains(jewellerDrops, d => d.Type.Class == "Belt");
            var t16Essences = LegionRewards.Pool(Program.Items, 10, 83)!;
            Assert.NotEmpty(t16Essences);
            Assert.DoesNotContain(t16Essences, e => e.Name.StartsWith("Whispering ", StringComparison.Ordinal)
                || e.Name.StartsWith("Muttering ", StringComparison.Ordinal)
                || e.Name.StartsWith("Weeping ", StringComparison.Ordinal)
                || e.Name.StartsWith("Wailing ", StringComparison.Ordinal));
            var emblemRoll = new DropRoll(f.Player, new("Legion", "Legion", 83, MonsterRarity.Rare, 0, 0));
            emblemRoll.Stacks.Add(("Metadata/Items/MapFragments/CurrencyLegionFragmentKarui", 2));
            Assert.Equal(2, Game.ModStacks(f.Player, emblemRoll).Count());

            // 3. Simulacrum Mirror Rewards parity: Map rewards (kind=3) drop reliably, no retired Incubators on Legion (kind=22), no multi-stack Divine/Mirror.
            var simMaps = DeliriumModule.RollMirrorRewards(f.Player, 83, [3], [50], 0);
            Assert.True(simMaps.Count >= 45, $"Simulacrum Map rewards should drop reliably, got {simMaps.Count}/50");
            var simLegion = DeliriumModule.RollMirrorRewards(f.Player, 83, [22], [100], 0);
            Assert.All(simLegion, item => Assert.NotEqual("Incubator", Program.Items.ByHash(item.TypeHash)!.Class));
            var simCur = DeliriumModule.RollMirrorRewards(f.Player, 83, [0], [400], 0);
            foreach (var c in simCur)
            {
                var bt = Program.Items.ByHash(c.TypeHash)!;
                Assert.NotEqual("Scroll of Wisdom", bt.Name);
                Assert.NotEqual("Portal Scroll", bt.Name);
                if (bt.Name is "Divine Orb" or "Exalted Orb" or "Mirror of Kalandra")
                    Assert.Equal((ushort)1, c.StackSize);
            }

            // 4. Ritual Favours parity: Stacked Decks actually resolve, tier-scaled unique pricing, zero disabled cards or retired scarabs.
            var ritualState = new RitualEncounter.State { Level = 83, Completed = 4, AllRewardsRevealed = true };
            bool sawStackedDeck = false;
            int ritualOffers = 0;
            var retiredPrefixes = new HashSet<string> { "Rusted", "Polished", "Gilded", "Winged" };
            for (int page = 0; page < 80; page++)
            {
                var offers = RitualFavours.GeneratePage(f.Player, ritualState, isReroll: false, rng: rng);
                foreach (var offer in offers)
                {
                    ritualOffers++;
                    var bt = Program.Items.ByHash(offer.RealItem.TypeHash)!;
                    if (bt.Id == "Metadata/Items/DivinationCards/DivinationCardDeck") sawStackedDeck = true;
                    if (bt.Class == "MapFragment" && bt.Id.Contains("/Scarabs/"))
                        Assert.DoesNotContain(bt.Name.Split(' ')[0], retiredPrefixes);
                }
            }
            output.WriteLine($"[Ritual 80 pages] Total offers={ritualOffers}, SawStackedDeck={sawStackedDeck}");
            Assert.True(sawStackedDeck, "Ritual favours must generate real Stacked Decks (DivinationCardDeck)");
        }
    }
}

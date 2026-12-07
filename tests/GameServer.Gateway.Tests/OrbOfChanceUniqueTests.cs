using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class OrbOfChanceUniqueTests
{
    sealed class DeterministicChanceRandom : Random
    {
        readonly Queue<double> _doubles;
        readonly Queue<int> _next100;
        readonly Random _fallback;

        public int NextDoubleCalls { get; private set; }

        public DeterministicChanceRandom(
            IEnumerable<double>? doubles = null,
            IEnumerable<int>? nextMax100 = null,
            int fallbackSeed = 42)
        {
            _doubles = new Queue<double>(doubles ?? []);
            _next100 = new Queue<int>(nextMax100 ?? []);
            _fallback = new Random(fallbackSeed);
        }

        public override int Next(int maxValue)
        {
            if (maxValue == 100 && _next100.Count > 0)
                return Math.Clamp(_next100.Dequeue(), 0, maxValue - 1);
            return _fallback.Next(maxValue);
        }

        public override int Next(int minValue, int maxValue) =>
            _fallback.Next(minValue, maxValue);

        public override double NextDouble()
        {
            NextDoubleCalls++;
            if (_doubles.Count > 0)
                return _doubles.Dequeue();
            return _fallback.NextDouble();
        }
    }

    [Fact]
    public void Orb_of_chance_upgrades_eligible_normal_bases_to_uniques_preserving_state_and_exclusions()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var player = fixture.Player;
        var items = Game.ItemsFor(player);
        var uniques = Game.UniquesFor(player);
        var drops = Game.DropsFor(player);
        uint chanceHash = items.Find(CurrencyEffects.OrbOfChance)!.Hash;

        // 1. Wool Shoes -> Wanderlust through Game.CurrencyResult: preserves ilvl, quality, defence roll, influence, sockets, links.
        var woolShoes = items.Find("Metadata/Items/Armours/Boots/BootsInt1")!;
        var pool = OrbOfChanceUnique.CandidatesFor(items, uniques, drops, woolShoes.Id);
        Assert.NotNull(pool);
        Assert.Single(pool.Candidates);
        Assert.Equal("Wanderlust", pool.Candidates[0].Definition.Name);
        Assert.True(pool.EffectiveUniqueChance > 0);

        var normalBoots = ItemCatalog.Create(woolShoes,
            [new(SocketColour.Red), new(SocketColour.Green), new(SocketColour.Blue)], [2, 1]) with
        {
            ItemLevel = 63,
            Quality = 17,
            DefenceBaseRoll = 21,
            Influences = ItemInfluence.Shaper,
            Identified = true,
        };
        var chanced = Assert.IsType<Item>(Game.CurrencyResult(player, normalBoots, chanceHash,
            new DeterministicChanceRandom(doubles: [0.0])));
        Assert.Equal(ItemRarity.Unique, chanced.Rarity);
        Assert.True(chanced.Identified);
        Assert.Equal(woolShoes.Hash, chanced.TypeHash);
        Assert.Contains(uniques.NameWord(pool.Candidates[0].Definition)!.Value, chanced.NameWords);
        Assert.Equal((byte)63, chanced.ItemLevel);
        Assert.Equal((byte)17, chanced.Quality);
        Assert.Equal((byte)21, chanced.DefenceBaseRoll);
        Assert.Equal(ItemInfluence.Shaper, chanced.Influences);
        Assert.Equal([SocketColour.Red, SocketColour.Green, SocketColour.Blue],
            chanced.Sockets.Select(s => s.Colour).ToArray());
        Assert.Equal([2, 1], chanced.Links);

        // 2. Mandatory fixed-socket unique (Kaom's Heart: LocalHasNoSockets) strips empty sockets cleanly.
        var gloriousPlate = items.Find("Metadata/Items/Armours/BodyArmours/BodyStr17")!;
        var gloriousPool = OrbOfChanceUnique.CandidatesFor(items, uniques, drops, gloriousPlate.Id);
        Assert.NotNull(gloriousPool);
        Assert.Contains(gloriousPool.Candidates, c => c.Definition.Name == "Kaom's Heart");

        var normalPlate = ItemCatalog.Create(gloriousPlate,
            [new(SocketColour.Red), new(SocketColour.Red), new(SocketColour.Red), new(SocketColour.Red)], [4]) with
        {
            ItemLevel = 82,
            Quality = 20,
            Influences = ItemInfluence.Elder,
        };
        double kaomPick = 0, acc = 0;
        foreach (var c in gloriousPool.Candidates)
        {
            if (c.Definition.Name == "Kaom's Heart") { kaomPick = (acc + c.Weight * 0.5) / gloriousPool.TotalWeight; break; }
            acc += c.Weight;
        }
        var kaom = Assert.IsType<Item>(Game.CurrencyResult(player, normalPlate, chanceHash,
            new DeterministicChanceRandom(doubles: [0.0, kaomPick])));
        Assert.Equal(ItemRarity.Unique, kaom.Rarity);
        Assert.Empty(kaom.Sockets);
        Assert.Null(kaom.Links);
        Assert.Equal((byte)82, kaom.ItemLevel);
        Assert.Equal((byte)20, kaom.Quality);
        Assert.Equal(ItemInfluence.Elder, kaom.Influences);

        // 3. Encounter-only bases (Sacrificial Garb) have no chanceable uniques and roll Rare/Magic without wasting NextDouble.
        var sacrificialGarb = items.Find("Metadata/Items/Armours/BodyArmours/BodyStrDexInt1")!;
        Assert.Null(OrbOfChanceUnique.CandidatesFor(items, uniques, drops, sacrificialGarb.Id));
        var garbRng = new DeterministicChanceRandom(doubles: [0.0], nextMax100: [10]);
        var garbResult = Assert.IsType<Item>(Game.CurrencyResult(player,
            ItemCatalog.Create(sacrificialGarb) with { ItemLevel = 84 }, chanceHash, garbRng));
        Assert.Equal(ItemRarity.Rare, garbResult.Rarity);
        Assert.Equal(0, garbRng.NextDoubleCalls);

        // 4. Leather Belt includes chanceable uniques and excludes EncounterOnly/Replica ones.
        var leatherBelt = items.Find("Metadata/Items/Belts/Belt3")!;
        var beltPool = OrbOfChanceUnique.CandidatesFor(items, uniques, drops, leatherBelt.Id);
        Assert.NotNull(beltPool);
        Assert.Contains(beltPool.Candidates, c => c.Definition.Name == "Wurm's Molt");
        Assert.Contains(beltPool.Candidates, c => c.Definition.Name == "Headhunter");
        Assert.DoesNotContain(beltPool.Candidates, c => c.Definition.Name == "Cyclopean Coil");
        Assert.DoesNotContain(beltPool.Candidates, c => c.Definition.Name == "Replica Headhunter");

        // 5. Direct eligibility guard checks for every excluded category.
        var validDef = new UniqueCatalog.Definition("Wanderlust", "Metadata/Items/Armours/Boots/BootsInt1", []);
        Assert.True(OrbOfChanceUnique.IsChanceable(validDef, items, uniques, _ => 0.5, out double w));
        Assert.Equal(0.5, w);
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { EncounterOnly = true }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { Corrupted = true }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { RollCorruptedImplicit = true }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { Mirrored = true }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { Name = "Replica Wanderlust" }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { Name = "Foulborn Wanderlust" }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { BaseTypeId = "Metadata/Items/DoesNotExist" }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef with { Name = "UncreatableNoWordUniqueXYZ" }, items, uniques, _ => 0.5, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef, items, uniques, _ => 0.0, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef, items, uniques, _ => -1.0, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(validDef, items, uniques, _ => double.NaN, out _));
        Assert.False(OrbOfChanceUnique.IsChanceable(
            new UniqueCatalog.Definition("Forbidden Taste", "Metadata/Items/Flasks/FlaskLife1", []), items, uniques, _ => 1.0, out _));
    }

    [Fact]
    public void Orb_of_chance_fallback_rates_weighted_selection_refusals_and_cache_behave_cleanly()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var player = fixture.Player;
        var items = Game.ItemsFor(player);
        var rolls = Game.RollsFor(player);
        var uniques = Game.UniquesFor(player);
        var drops = Game.DropsFor(player);
        uint chanceHash = items.Find(CurrencyEffects.OrbOfChance)!.Hash;

        // 1. Modifiable equipment base with no chanceable uniques falls back to Rare/Magic with 0 NextDouble calls.
        ItemCatalog.BaseType? noUniqueBase = null;
        foreach (var candidate in items.All)
        {
            if (!candidate.Supported || candidate.Unmodifiable || !candidate.Components.Contains("Mods")
                || candidate.Components.Contains("Flask") || candidate.Components.Contains("Tincture")
                || !ItemDrops.EquipmentClasses.Contains(candidate.Class)
                || OrbOfChanceUnique.CandidatesFor(items, uniques, drops, candidate.Id) is not null)
                continue;
            if (rolls.Pool(candidate, ItemCatalog.Create(candidate) with { ItemLevel = 75 }).Count > 0)
            {
                noUniqueBase = candidate;
                break;
            }
        }
        Assert.NotNull(noUniqueBase);
        var normalNoUnique = ItemCatalog.Create(noUniqueBase) with { ItemLevel = 75 };

        var rareRng = new DeterministicChanceRandom(doubles: [0.0], nextMax100: [12]);
        var rare = Assert.IsType<Item>(Game.CurrencyResult(player, normalNoUnique, chanceHash, rareRng));
        Assert.Equal(ItemRarity.Rare, rare.Rarity);
        Assert.True(rare.Identified);
        Assert.NotEmpty(rare.NameWords);
        Assert.InRange(rare.Mods.Count(m => m.Section == ModSection.Explicit), 4, 6);
        Assert.Equal(0, rareRng.NextDoubleCalls);

        var magicRng = new DeterministicChanceRandom(doubles: [0.0], nextMax100: [65]);
        var magic = Assert.IsType<Item>(Game.CurrencyResult(player, normalNoUnique, chanceHash, magicRng));
        Assert.Equal(ItemRarity.Magic, magic.Rarity);
        Assert.True(magic.Identified);
        Assert.InRange(magic.Mods.Count(m => m.Section == ModSection.Explicit), 2, 4);
        Assert.Equal(0, magicRng.NextDoubleCalls);

        // 2. When unique roll misses on a chanceable base, Magic/Rare follows the 30%/70% split.
        var woolShoes = items.Find("Metadata/Items/Armours/Boots/BootsInt1")!;
        var normalBoots = ItemCatalog.Create(woolShoes) with { ItemLevel = 68 };
        Assert.Equal(ItemRarity.Rare, Assert.IsType<Item>(Game.CurrencyResult(player, normalBoots, chanceHash,
            new DeterministicChanceRandom(doubles: [0.999], nextMax100: [0]))).Rarity);
        Assert.Equal(ItemRarity.Magic, Assert.IsType<Item>(Game.CurrencyResult(player, normalBoots, chanceHash,
            new DeterministicChanceRandom(doubles: [0.999], nextMax100: [30]))).Rarity);

        // 3. Deterministic 1,000-trial distribution on a non-unique base matches 30% Rare / 70% Magic.
        var garb = ItemCatalog.Create(items.Find("Metadata/Items/Armours/BodyArmours/BodyStrDexInt1")!) with { ItemLevel = 75 };
        var mcRng = new Random(12345);
        int rareCount = 0, magicCount = 0;
        const int trials = 1000;
        for (int i = 0; i < trials; i++)
        {
            var rolled = Assert.IsType<Item>(Game.CurrencyResult(player, garb, chanceHash, mcRng));
            if (rolled.Rarity == ItemRarity.Rare) rareCount++;
            else if (rolled.Rarity == ItemRarity.Magic) magicCount++;
            else Assert.Fail($"Unexpected rarity {rolled.Rarity} on base with no chanceable uniques.");
        }
        Assert.InRange((double)rareCount / trials, 0.24, 0.36);
        Assert.InRange((double)magicCount / trials, 0.64, 0.76);

        // 4. Weighted unique selection on Leather Belt favors common Wurm's Molt heavily over T0 Headhunter.
        var beltPool = OrbOfChanceUnique.CandidatesFor(items, uniques, drops, items.Find("Metadata/Items/Belts/Belt3")!.Id)!;
        var pickRng = new Random(54321);
        int wurmsCount = 0, headhunterCount = 0;
        for (int i = 0; i < 2000; i++)
        {
            string name = OrbOfChanceUnique.PickCandidate(beltPool, pickRng).Definition.Name;
            if (name == "Wurm's Molt") wurmsCount++;
            else if (name == "Headhunter") headhunterCount++;
        }
        Assert.True(wurmsCount > 50);
        Assert.True(wurmsCount > headhunterCount * 10);

        // 5. Refusals (non-normal, corrupted, mirrored, vestigial, flask) and zero-allocation cache reuse.
        var refusalRng = new DeterministicChanceRandom(doubles: [0.0], nextMax100: [10]);
        Assert.Null(Game.CurrencyResult(player, normalBoots with { Rarity = ItemRarity.Magic }, chanceHash, refusalRng));
        Assert.Null(Game.CurrencyResult(player, normalBoots with { Rarity = ItemRarity.Rare }, chanceHash, refusalRng));
        Assert.Null(Game.CurrencyResult(player, normalBoots with { Rarity = ItemRarity.Unique }, chanceHash, refusalRng));
        Assert.Null(Game.CurrencyResult(player, normalBoots with { Corrupted = true }, chanceHash, refusalRng));
        Assert.Null(Game.CurrencyResult(player, normalBoots with { Mirrored = true }, chanceHash, refusalRng));
        Assert.Null(Game.CurrencyResult(player, normalBoots with { Vestigial = true }, chanceHash, refusalRng));
        Assert.Null(Game.CurrencyResult(player,
            ItemCatalog.Create(items.Find("Metadata/Items/Flasks/FlaskLife1")!) with { ItemLevel = 20 }, chanceHash, refusalRng));

        var first = OrbOfChanceUnique.CandidatesFor(items, uniques, drops, woolShoes.Id);
        var second = OrbOfChanceUnique.CandidatesFor(items, uniques, drops, woolShoes.Id);
        Assert.NotNull(first);
        Assert.Same(first, second);
    }
}

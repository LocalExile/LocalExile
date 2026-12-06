namespace GameServer.Gateway.Tests;

public class AreaPopulationTests
{
    static readonly PackCatalog.Pack Pack = new(0, "test-pack", 4, 4, 0, 0, [], [(5, 1)], new Dictionary<int, int>());

    static PackCatalog.AreaPacks Area() => new("test", 1, [(Pack, 100)], new Dictionary<string, PackCatalog.Pack>(), []);

    // A scattered pack whose centre the arrival cannot walk to is a monster the area keeps and nobody can reach or
    // kill (the follow-up to issue #668).
    [Fact]
    public void Scattered_packs_stand_only_where_the_arrival_walks()
    {
        // A field whose right part is walled off from the arrival: walkable, but not reachable from (50, 50).
        bool Walk(int x, int y)
        {
            if (x is <= 5 or >= 595 || y is <= 5 or >= 595) return false;
            return x is < 280 or > 330;
        }
        var notes = new List<string>();
        var spawns = AreaPopulation.Plan(Area(), 600, 600, Walk, (50, 50), [], [],
            AreaPopulation.PopulationSeed(0x7ad2, 1), _ => true, notes);
        Assert.NotEmpty(spawns);
        Assert.All(spawns, s => Assert.False(s.X >= 280, $"a pack stands beyond the wall at ({s.X}, {s.Y})"));
        Assert.Contains(notes, n => n.Contains("cannot walk", StringComparison.Ordinal));

        var gated = AreaPopulation.Plan(Area(), 600, 600, Walk, (50, 50), [], [], 1, _ => true, [],
            localTransitions: [((200, 100), (400, 100))]);
        Assert.Contains(gated, s => s.X > 330);
        Assert.All(gated, s => Assert.True(Walk(s.X, s.Y)));
        var reverse = AreaPopulation.Plan(Area(), 600, 600, Walk, (50, 50), [], [], 1, _ => true, [],
            localTransitions: [((400, 100), (200, 100)), ((-1, 100), (400, 100))]);
        Assert.All(reverse, s => Assert.True(s.X < 280));

        // Pack members can scatter nine cells from the centre. A thin wall must constrain them too.
        bool ThinWall(int x, int y) => x is > 5 and < 595 && y is > 5 and < 595 && x != 280;
        for (int seed = 1; seed <= 8; seed++)
        {
            var thin = AreaPopulation.Plan(Area(), 600, 600, ThinWall, (50, 50), [], [], seed, _ => true, []);
            Assert.NotEmpty(thin);
            Assert.All(thin, s => Assert.True(s.X < 280));
        }

        // Room packs may exceed the ordinary density budget, but cannot consume explicit extra map packs.
        bool Field(int x, int y) => x is > 5 and < 595 && y is > 5 and < 595;
        AreaPopulation.RoomPoint[] rooms = [new("normal", 100, 100), new("normal", 200, 100),
            new("normal", 300, 100), new("normal", 400, 100)];
        var extras = AreaPopulation.Plan(Area() with { Density = 0 }, 600, 600, Field, (50, 50), [], [],
            23, _ => true, [], scale: new(ExtraNormal: 3), roomPacks: rooms);
        Assert.True(extras.Count > rooms.Length * Pack.MaxCount, "The three extra packs were absorbed by the room budget.");
    }

    [Fact]
    public void High_pack_size_scales_members_linearly_and_keeps_member_spacing()
    {
        bool Field(int x, int y) => x is > 5 and < 595 && y is > 5 and < 595;
        var baseline = AreaPopulation.Plan(Area(), 600, 600, Field, (50, 50), [], [], 42, _ => true, []);
        var scaled = AreaPopulation.Plan(Area(), 600, 600, Field, (50, 50), [], [], 42, _ => true, [],
            scale: new(Size: 12));

        Assert.NotEmpty(baseline);
        // Size multiplies members per pack (linear ~12x), not pack count x members (quadratic ~144x).
        Assert.InRange(scaled.Count, baseline.Count * 10, baseline.Count * 13);

        // Every placed monster stays walkable and at least MemberSpacing (3) cells apart on at least one axis.
        var placed = new HashSet<(int, int)>();
        foreach (var s in scaled)
        {
            Assert.True(Field(s.X, s.Y));
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    Assert.DoesNotContain((s.X + dx, s.Y + dy), placed);
            placed.Add((s.X, s.Y));
        }
    }

    // A league encounter never stands in a sub-area an ExtraTerrainFeatures row adds (the Sacred Grove beside a map, a
    // Harvest grove's room): that room holds its own mechanic, and the map's content belongs to the main layout only.
    [Fact]
    public void Encounter_spots_stay_out_of_feature_areas()
    {
        const int w = 240, h = 240;
        bool Walk(int x, int y) => x is > 6 and < w - 7 && y is > 6 and < h - 7;
        var room = new List<(int X0, int Y0, int X1, int Y1)> { (w / 2, h / 2, w, h) };
        static bool InRoom((int X, int Y) p, int half) => p.X >= half && p.Y >= half;
        int unguardedInside = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            var free = AreaPopulation.EncounterSpot(w, h, Walk, (10, 10), [], [], new Random(seed));
            if (free is { } f && InRoom(f, w / 2)) unguardedInside++;
            var guarded = AreaPopulation.EncounterSpot(w, h, Walk, (10, 10), [], [], new Random(seed), featureAreas: room);
            Assert.NotNull(guarded);
            Assert.False(InRoom(guarded!.Value, w / 2), $"seed {seed}: an encounter stood inside the feature area");
        }
        Assert.True(unguardedInside > 0, "the chooser never reached the room, so the check proves nothing");
    }

    [Fact]
    public void Map_packs_use_map_rarity_floor_and_promote_without_demoting_rares()
    {
        var saved = SystemSettings.Default.Values;
        Assert.Equal(20.0, SystemSettings.Default.MapPackMagicChancePct);
        Assert.Equal(30.0, SystemSettings.Default.MapPackRareChancePct);
        foreach (string key in new[] { "map_pack_magic_chance_pct", "map_pack_rare_chance_pct" })
        {
            Assert.True(SystemSettings.Validate(key, 0, saved, out _));
            Assert.True(SystemSettings.Validate(key, 100, saved, out _));
            Assert.False(SystemSettings.Validate(key, -1, saved, out _));
            Assert.False(SystemSettings.Validate(key, 101, saved, out _));
            Assert.False(SystemSettings.Validate(key, double.NaN, saved, out _));
        }

        Assert.True(ServerLevels.IsMapArea("MapWorldsBeach"));
        Assert.False(ServerLevels.IsMapArea("1_1_2"));

        bool Field(int x, int y) => x is > 5 and < 595 && y is > 5 and < 595;
        static PackCatalog.AreaPacks AreaOf(string id, double density = 1) =>
            new(id, 1, [(Pack, 100)], new Dictionary<string, PackCatalog.Pack>(), []) { Density = density };
        static (int Total, int Rare, int Magic) PackCounts(List<AreaPopulation.Spawn> spawns)
        {
            int total = 0, rare = 0, magic = 0;
            foreach (var group in spawns.GroupBy(s => s.PackId))
            {
                total++;
                if (group.Any(s => s.Rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Rare)) rare++;
                else if (group.Any(s => s.Rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Magic)) magic++;
            }
            return (total, rare, magic);
        }

        var mapBase = AreaPopulation.Plan(AreaOf("MapWorldsBeach"), 600, 600, Field, (50, 50), [], [], 77, _ => true, []);
        Assert.Equal(mapBase, AreaPopulation.Plan(AreaOf("MapWorldsBeach"), 600, 600, Field, (50, 50), [], [], 77, _ => true, []));
        var baseCounts = PackCounts(mapBase);
        Assert.True(baseCounts.Total >= 20, $"expected at least 20 packs, got {baseCounts.Total}");
        Assert.True(baseCounts.Rare >= baseCounts.Total / 4);

        // Huge magic increase must never demote rare packs to magic, and saturates cleanly without overflow.
        var magicFlood = PackCounts(AreaPopulation.Plan(AreaOf("MapWorldsBeach"), 600, 600, Field, (50, 50), [], [], 77, _ => true, [],
            scale: new(MagicIncrease: int.MaxValue)));
        Assert.Equal(baseCounts.Rare, magicFlood.Rare);
        Assert.Equal(baseCounts.Total - baseCounts.Rare, magicFlood.Magic);

        // Huge rare increase saturates cleanly to all rare without 32-bit overflow.
        var rareFlood = PackCounts(AreaPopulation.Plan(AreaOf("MapWorldsBeach"), 600, 600, Field, (50, 50), [], [], 77, _ => true, [],
            scale: new(RareIncrease: int.MaxValue)));
        Assert.Equal(baseCounts.Total, rareFlood.Rare);

        // Negative RareIncrease does not cancel ExtraRare or throw; 0-pack density does not throw.
        var negativeIncrease = PackCounts(AreaPopulation.Plan(AreaOf("MapWorldsBeach"), 600, 600, Field, (50, 50), [], [], 77, _ => true, [],
            scale: new(ExtraRare: 2, RareIncrease: -200)));
        Assert.True(negativeIncrease.Rare >= baseCounts.Rare);
        Assert.Empty(AreaPopulation.Plan(AreaOf("MapWorldsBeach", density: 0), 600, 600, Field, (50, 50), [], [], 77, _ => true, [],
            scale: new(RareIncrease: 100, MagicIncrease: 100)));

        // Even with 0% rolled rare chance, maps enforce the 25% rare floor while campaign areas keep only MinRares.
        try
        {
            var custom = new Dictionary<string, double>(saved, StringComparer.OrdinalIgnoreCase)
            {
                ["map_pack_rare_chance_pct"] = 0,
                ["map_pack_magic_chance_pct"] = 20,
                ["campaign_pack_rare_chance_pct"] = 0,
                ["campaign_pack_magic_chance_pct"] = 12,
            };
            SystemSettings.Default.Replace(custom);
            var mapFloor = PackCounts(AreaPopulation.Plan(AreaOf("MapWorldsBeach"), 600, 600, Field, (50, 50), [], [], 77, _ => true, []));
            var campaignFloor = PackCounts(AreaPopulation.Plan(AreaOf("1_1_2"), 600, 600, Field, (50, 50), [], [], 77, _ => true, []));
            Assert.Equal(mapFloor.Total / 4, mapFloor.Rare);
            Assert.Equal(AreaPopulation.MinRares, campaignFloor.Rare);
            Assert.True(mapFloor.Magic > 0, "rare floor should raise normal packs before overwriting magic packs");
        }
        finally
        {
            SystemSettings.Default.Replace(saved);
        }
    }

    // Issue #1175: MonsterPacks.MinCount..MaxCount is the variable range only; the unflagged (fixed) members come on top.
    // Act8-ThugTorch (row 519): 2-4 Cruel Arsonists, 1 Spiteful Smuggler (Flag 0, Weight 1, __col1 = 1) and the
    // Twisted Firestarter boss at 100%, so 4-6 members in all.
    [Fact]
    public void Fixed_pack_members_are_added_to_the_rolled_range()
    {
        const int arsonist = 1, smuggler = 2, firestarter = 3;
        var thugTorch = new PackCatalog.Pack(519, "Act8-ThugTorch", 2, 4, 100, 1, [firestarter],
            [(arsonist, 100), (smuggler, 1)], new Dictionary<int, int>())
        { FixedEntries = [(smuggler, 1)], RandomEntries = [(arsonist, 100)], FixedCount = 1 };
        var sizes = new HashSet<int>();
        for (int seed = 0; seed < 200; seed++)
        {
            var spawns = AreaPopulation.AtPacks([(thugTorch, 100, 100, GameServer.Core.Protocol.Instance.MonsterRarity.Normal)], (x, y) => x is > 0 and < 200 && y is > 0 and < 200,
                _ => true, seed);
            Assert.Equal(1, spawns.Count(s => s.Variety == smuggler));
            Assert.Equal(1, spawns.Count(s => s.Variety == firestarter));
            Assert.InRange(spawns.Count(s => s.Variety == arsonist), 2, 4);
            sizes.Add(spawns.Count);
        }
        Assert.Equal([4, 5, 6], sizes.Order());
    }
}

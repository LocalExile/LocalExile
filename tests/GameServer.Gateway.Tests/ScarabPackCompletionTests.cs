using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class ScarabPackCompletionTests
{
    [GameFilesFact]
    public async Task Paid_population_and_empowerment_retain_identity_across_spawn_and_restore()
    {
        await VerifyAdversaries();
        await ScarabEmpowermentAssertions.Verify();
    }

    [GameFilesFact]
    public async Task Typed_scarab_contacts_and_routing_preserve_lifecycle_and_unsupported_diagnostics()
    {
        VerifyMiscRouting();
        await ScarabTempestAssertions.Verify();
    }

    static async Task VerifyAdversaries()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        MapScarabContent.LoadGameData(); MapScarabPacks.LoadGameData();
        var type = Program.Items.Find("Metadata/Items/Scarabs/ScarabMisc2")!;
        var slot = new MapDevice.Slot(type.Hash, type.Class, type.Name, type.Row, [], 0) { BaseId = type.Id };
        var hash = AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value;
        var mods = MapRunCatalog.Load("data").Of([slot, slot], Program.Items.Mods);
        var request = new MapOpening(fixture.Player, [slot, slot], false,
            new(new MapDevice.MapArea(hash, "MapWorldsBeach", "Beach", 16), mods), "");
        MapScarabContent.Describe(request);
        Assert.Equal(2, request.UnhandledContent.Count());
        MapScarabPacks.Opening(request, new Random(505));
        Assert.Empty(request.UnhandledContent);
        Assert.Equal(8, request.Opening!.Mods.Get(MapScarabPacks.AdversariesCountStat));
        var area = Game.InstancePacks("MapWorldsBeach", hash, 505)!;
        // Multifarious (map_additional_number_of_packs_to_choose) widens the pool draw by its value.
        Assert.Equal(area.Scattered.Count + 3, Game.InstancePacks("MapWorldsBeach", hash, 505, 3)!.Scattered.Count);
        var additional = Assert.Single(MapScarabPacks.Requests(request.Opening.Mods, area));
        Assert.True(additional.MirrorRare); Assert.Equal(8, additional.Count);
        Assert.NotEmpty(additional.Packs);
        Assert.All(additional.Packs, pack => Assert.Empty(pack.BossVarieties));
        bool Floor(int x, int y) => x is > 5 and < 595 && y is > 5 and < 595;
        var notes = new List<string>();
        var population = AreaPopulation.Plan(area, 600, 600, Floor, (50, 50), [], [], 505,
            row => Game.Monsters.Find(row.ToString()) is { Supported: true }, notes,
            additionalPacks: [additional], ordinaryPacks: false);
        Assert.Equal(population, AreaPopulation.Plan(area, 600, 600, Floor, (50, 50), [], [], 505,
            row => Game.Monsters.Find(row.ToString()) is { Supported: true }, [],
            additionalPacks: [additional], ordinaryPacks: false));
        var groups = population.Where(s => s.AdditionalSource is not null).GroupBy(s => s.PackId).ToArray();
        Assert.Equal(8, groups.Length);
        var inhabitants = request.Opening.Mods.WithFragmentStat(Stat.Of("map_packs_are_skeletons"), 1);
        var ordinary = groups[0].First(s => s.MirroredRare) with { PackId = 999, AdditionalSource = null, MirroredRare = false };
        var populated = MapStatMonsters.Apply([.. population, ordinary], inhabitants, 505, (50, 50), Floor);
        Assert.Equal(16, populated.Count(s => s.MirroredRare));
        Assert.Contains(populated, s => s.PackId == 999 && s.Pack != ordinary.Pack);
        Assert.All(groups, group =>
        {
            var rares = group.Where(s => s.Rarity == MonsterRarity.Rare).ToArray();
            Assert.Equal(2, rares.Length); Assert.Equal(rares[0].Variety, rares[1].Variety);
            Assert.All(rares, s => Assert.True(s.MirroredRare));
            Assert.All(group, s => Assert.Equal(Program.Stats.Name(MapScarabPacks.AdversariesCountStat), s.AdditionalSource));
        });
        Assert.Equal(population.Count, population.Select(s => (s.X, s.Y)).Distinct().Count());
        var rolled = MapScarabPacks.MirroredMods(fixture.Player, population, 83)!;
        var tag = Game.MonsterModRolls.Mods.ById("MonsterTagMirrored")!;
        foreach (var group in groups)
        {
            var pair = group.Where(s => s.MirroredRare).ToArray();
            Assert.Same(rolled[pair[0]], rolled[pair[1]]);
            Assert.Single(rolled[pair[0]].Mods, mod => mod.Hash == tag.Hash);
            Assert.NotEmpty(rolled[pair[0]].Affixes);
            Assert.False(await MapEssences.Imprison(fixture.Player, pair[0]));
        }
        // Held-back members carry the already shared roll, rather than rolling independently on reveal.
        var first = population.First(s => s.MirroredRare);
        var saved = new SavedMonster(first.Variety, 83, first.Rarity, true, first.X, first.Y, uint.MaxValue)
            { Planned = true, PackId = first.PackId, Mods = rolled[first] };
        var roundTrip = JsonSerializer.Deserialize<SavedMonster>(JsonSerializer.Serialize(saved))!;
        Assert.Equal(saved.PackId, roundTrip.PackId);
        Assert.Equal(JsonSerializer.Serialize(saved.Mods.Mods), JsonSerializer.Serialize(roundTrip.Mods.Mods));
        Assert.Equal(saved.Mods.NameWords, roundTrip.Mods.NameWords);
        Assert.DoesNotContain(AreaPopulation.Plan(area, 60, 60, (x, y) => x == 30 && y == 30,
            (30, 30), [], [], 505, _ => true, [], additionalPacks: [additional], ordinaryPacks: false),
            s => s.AdditionalSource is not null);
    }

    static void VerifyMiscRouting()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        MapScarabContent.LoadGameData(); MapScarabPacks.LoadGameData();
        MapWisps.LoadGameData(); MapTempests.LoadGameData();
        var catalog = MapRunCatalog.Load("data");
        var area = new MapDevice.MapArea(AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value, "MapWorldsBeach", "Beach", 16);
        foreach (var (leaf, content) in new[] { ("ScarabMisc4", "HuntedTraitors"), ("ScarabMisc8", "WildwoodWisps"),
            ("ScarabMisc11", "RadiantTempests") })
        {
            var type = Program.Items.Find("Metadata/Items/Scarabs/" + leaf)!;
            var slot = new MapDevice.Slot(type.Hash, type.Class, type.Name, type.Row, [], 0) { BaseId = type.Id };
            var request = new MapOpening(fixture.Player, [slot], false, new(area, catalog.Of([slot], Program.Items.Mods)), "");
            MapScarabContent.Describe(request); MapScarabPacks.Opening(request);
            MapWisps.Opening(request); MapTempests.Opening(request);
            if (content == "HuntedTraitors")
            {
                var warning = Assert.Single(request.UnhandledContent);
                Assert.Contains("content=" + content, warning); Assert.Contains(type.Id, warning);
                Assert.Contains("no enabled provider", warning);
            }
            else
            {
                Assert.Contains(content, request.HandledContent);
                Assert.DoesNotContain(request.UnhandledContent, warning => warning.Contains("no enabled provider"));
            }
        }
    }
}

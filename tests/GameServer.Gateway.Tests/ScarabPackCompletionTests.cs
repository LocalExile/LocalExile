using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class ScarabPackCompletionTests
{
    [GameFilesFact]
    public async Task Adversaries_use_paid_counts_and_keep_paired_rare_identity_through_population_and_restore()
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

    [Fact]
    public void Unsupported_misc_encounters_are_named_in_opening_diagnostics()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        MapScarabContent.LoadGameData(); MapScarabPacks.LoadGameData();
        var catalog = MapRunCatalog.Load("data");
        var area = new MapDevice.MapArea(AreaTransitionCatalog.HashOf("MapWorldsBeach")!.Value, "MapWorldsBeach", "Beach", 16);
        foreach (var (leaf, content) in new[] { ("ScarabMisc4", "HuntedTraitors"), ("ScarabMisc8", "WildwoodWisps"),
            ("ScarabMisc11", "RadiantTempests") })
        {
            var type = Program.Items.Find("Metadata/Items/Scarabs/" + leaf)!;
            var slot = new MapDevice.Slot(type.Hash, type.Class, type.Name, type.Row, [], 0) { BaseId = type.Id };
            var request = new MapOpening(fixture.Player, [slot], false, new(area, catalog.Of([slot], Program.Items.Mods)), "");
            MapScarabContent.Describe(request); MapScarabPacks.Opening(request);
            var warning = Assert.Single(request.UnhandledContent);
            Assert.Contains("content=" + content, warning);
            Assert.Contains(type.Id, warning);
            Assert.Contains("no enabled provider", warning);
        }
    }
}

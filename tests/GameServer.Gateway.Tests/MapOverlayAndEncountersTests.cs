using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class MapOverlayAndEncountersTests
{
    [Fact]
    public void Map_display_stats_compose_with_atlas_scaling_and_encode_in_second_list()
    {
        uint qtyKey = Program.Stats.Key("map_item_drop_quantity_+%")!.Value;
        uint explicitPackKey = Program.Stats.Key("map_pack_size_+%")!.Value;
        uint atlasEffectKey = Program.Stats.Key("map_mod_effect_+%_for_non_unique_maps")!.Value;
        uint rawAtlasOnlyKey = Program.Stats.Key("map_strongbox_close_after_opening_chance_%")!.Value;

        var atlas = new Dictionary<uint, int>
        {
            [atlasEffectKey] = 50,
            [rawAtlasOnlyKey] = 25,
        };
        var mods = new MapMods(new Dictionary<uint, int>())
        {
            ExplicitMods =
            [
                new Dictionary<uint, int>
                {
                    [qtyKey] = 40,
                    [explicitPackKey] = 20,
                }
            ],
            Implicit = new Dictionary<uint, int> { [qtyKey] = 10 },
            Fragments = new Dictionary<uint, int> { [qtyKey] = 5 },
            MapRarity = ItemRarity.Rare,
            FragmentCount = 1,
        };

        var display = Game.ComposeMapDisplayStats(mods, atlas);
        // Explicit 40 scaled by +50% Atlas effect = 60, plus 10 implicit + 5 fragment = 75.
        Assert.Equal(75, display[qtyKey]);
        Assert.Equal(30, display[explicitPackKey]);
        Assert.False(display.ContainsKey(rawAtlasOnlyKey));
        Assert.False(display.ContainsKey(atlasEffectKey));

        byte[] plain = new AreaInstance(1, 0x235c, 7, 2).Encode();
        byte[] withDisplay = new AreaInstance(1, 0x235c, 7, 2, DisplayStats: display).Encode();
        Assert.NotEqual(plain.Length, withDisplay.Length);
        // Header flag bit 0x40 enables the three area-stat lists at bytes [18..20].
        Assert.Equal(0x40, withDisplay[18] & 0x40);

        // White/Normal map with Atlas IIQ/IIR/PackSize, implicit + unscaled stats, and quality -> rarity.
        var fullAtlas = new Dictionary<uint, int>
        {
            [Stat.MapModEffectPlusPctForNonUniqueMaps] = 50,
            [Stat.MapItemDropQuantityPlusPct] = 12,
            [Stat.MapItemDropRarityPlusPct] = 18,
            [Stat.MapPackSizePlusPct] = 6,
            [Stat.MapUnscaledItemDropQuantityPlusPct] = 5,
            [Stat.MapUnscaledItemDropRarityPlusPct] = 7,
            [Stat.MapUnscaledPackSizePlusPct] = 3,
            [Stat.MapItemDropQualityAlsoAppliesToMapItemDropRarity] = 1,
            [Stat.MapStrongboxCloseAfterOpeningChancePct] = 30,
        };
        var whiteMods = new MapMods(new Dictionary<uint, int>(), quality: 20)
        {
            MapRarity = ItemRarity.Normal,
            Implicit = new Dictionary<uint, int>
            {
                [Stat.MapImplicitItemDropQuantityPlusPct] = 8,
                [Stat.MapImplicitItemDropRarityPlusPct] = 10,
                [Stat.MapImplicitPackSizePlusPct] = 4,
            },
        };
        var whiteArea = Game.ComposeMapAreaStats(whiteMods, 5, fullAtlas, new HashSet<string>(), 0);
        var whiteDisplay = Game.ComposeMapDisplayStats(whiteMods, fullAtlas);
        Assert.Equal(25, whiteArea[Stat.MapItemDropQuantityPlusPct]); // 12 atlas + 5 unscaled + 8 implicit
        Assert.Equal(55, whiteArea[Stat.MapItemDropRarityPlusPct]); // 18 atlas + 7 unscaled + 10 implicit + 20 quality
        Assert.Equal(13, whiteArea[Stat.MapPackSizePlusPct]); // 6 atlas + 3 unscaled + 4 implicit
        Assert.Equal(whiteArea[Stat.MapItemDropQuantityPlusPct], whiteDisplay[Stat.MapItemDropQuantityPlusPct]);
        Assert.Equal(whiteArea[Stat.MapItemDropRarityPlusPct], whiteDisplay[Stat.MapItemDropRarityPlusPct]);
        Assert.Equal(whiteArea[Stat.MapPackSizePlusPct], whiteDisplay[Stat.MapPackSizePlusPct]);
        Assert.False(whiteDisplay.ContainsKey(Stat.MapStrongboxCloseAfterOpeningChancePct));
        Assert.False(whiteDisplay.ContainsKey(Stat.MapImplicitItemDropQuantityPlusPct));
        Assert.False(whiteDisplay.ContainsKey(Stat.MapUnscaledItemDropQuantityPlusPct));

        // Unique map: non-unique mod effect does not scale explicit mods, while Atlas IIQ/IIR/PackSize still appear.
        var uniqueMods = new MapMods(new Dictionary<uint, int>())
        {
            MapRarity = ItemRarity.Unique,
            ExplicitMods = [new Dictionary<uint, int> { [Stat.MapItemDropRarityPlusPct] = 50 }],
        };
        var uniqueDisplay = Game.ComposeMapDisplayStats(uniqueMods, fullAtlas);
        Assert.Equal(17, uniqueDisplay[Stat.MapItemDropQuantityPlusPct]);
        Assert.Equal(75, uniqueDisplay[Stat.MapItemDropRarityPlusPct]);
        Assert.Equal(9, uniqueDisplay[Stat.MapPackSizePlusPct]);

        // Meticulous Appraiser converts all effective IIQ (explicit + implicit + unscaled + atlas) to 3x IIR consistently.
        var appraiserAtlas = new Dictionary<uint, int>
        {
            [Stat.MapModEffectPlusPctForNonUniqueMaps] = 50,
            [Stat.MapItemDropQuantityPlusPct] = 10,
            [Stat.MapUnscaledItemDropQuantityPlusPct] = 5,
            [Stat.MapPackSizePlusPct] = 5,
            [Stat.MapItemDropQuantityInsteadAppliesToMapItemDropRarityAt3TimesValue] = 1,
        };
        var appraiserMods = new MapMods(new Dictionary<uint, int>())
        {
            MapRarity = ItemRarity.Rare,
            ExplicitMods = [new Dictionary<uint, int> { [Stat.MapItemDropQuantityPlusPct] = 40 }],
            Implicit = new Dictionary<uint, int> { [Stat.MapImplicitItemDropQuantityPlusPct] = 10 },
        };
        var appraiserArea = Game.ComposeMapAreaStats(appraiserMods, 10, appraiserAtlas, new HashSet<string>(), 0);
        var appraiserDisplay = Game.ComposeMapDisplayStats(appraiserMods, appraiserAtlas);
        // Quantity = 60 (40 * 1.5) + 10 (implicit) + 10 (atlas) + 5 (unscaled) = 85 -> 255% rarity.
        Assert.Equal(0, appraiserArea[Stat.MapItemDropQuantityPlusPct]);
        Assert.Equal(255, appraiserArea[Stat.MapItemDropRarityPlusPct]);
        Assert.Equal(5, appraiserArea[Stat.MapPackSizePlusPct]);
        Assert.False(appraiserDisplay.ContainsKey(Stat.MapItemDropQuantityPlusPct));
        Assert.Equal(255, appraiserDisplay[Stat.MapItemDropRarityPlusPct]);
        Assert.Equal(5, appraiserDisplay[Stat.MapPackSizePlusPct]);
        CheckNightmareMapAdditions();
    }

    static void CheckNightmareMapAdditions()
    {
        const int seed = 3421;
        var pack = new AreaPopulation.Spawn(301, 100, 100, MonsterRarity.Magic, "ordinary-pack") { PackId = 2 };
        var replaced = new AreaPopulation.Spawn(302, 130, 130, MonsterRarity.Rare, "Inhabitants/replaced-pack") { PackId = 4 };
        var scarab = new AreaPopulation.Spawn(303, 160, 160, MonsterRarity.Normal, "Scarab/encounter") { PackId = 5 };
        var boss = new AreaPopulation.Spawn(8780, 190, 190, MonsterRarity.Unique, "mapboss") { PackId = 6 };
        var linked = new List<AreaPopulation.Spawn> { pack, replaced, scarab, boss };
        var mods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapPacksHaveUberTentacleFiends] = 1,
            [Stat.MapUberMapAdditionalSynthesisBoss] = 1,
        });

        MapStatMonsters.AddUnstableTentacleFiends(linked, mods, seed, (_, _) => true);
        var fiends = linked.Where(unit => unit.Pack == "MapStatMonster/UnstableTentacleFiend").OrderBy(unit => unit.PackId).ToArray();
        Assert.Equal(new[] { pack.PackId, replaced.PackId }, fiends.Select(unit => unit.PackId));
        Assert.All(fiends, unit =>
        {
            Assert.Equal(6258, unit.Variety);
            Assert.Equal(MonsterRarity.Normal, unit.Rarity);
        });

        MapStatMonsters.AddSynthesisBoss(linked, [boss.Variety], mods, seed,
            (x, y, _) => Math.Max(Math.Abs(x - boss.X), Math.Abs(y - boss.Y)) <= 9);
        var guardian = Assert.Single(linked, unit => unit.Pack == "MapStatMonster/SynthesisBoss");
        Assert.Contains(guardian.Variety, new[] { 7583, 7587, 7591, 7595 });
        Assert.Equal(MonsterRarity.Unique, guardian.Rarity);
        Assert.True(guardian.PackId > boss.PackId);
        Assert.InRange(Math.Max(Math.Abs(guardian.X - boss.X), Math.Abs(guardian.Y - boss.Y)), 1, 9);
        Assert.Contains(boss, linked);
    }

    [Fact]
    public void PortalRotation_computes_radial_atan2_facing_around_device()
    {
        // North of device (dx=0, dy=-10): atan2(0, 10) = 0
        Assert.Equal(0f, MapDevice.PortalRotation(100, 100, 100, 90, 0), 4);
        // East of device (dx=10, dy=0): atan2(10, 0) = +pi/2
        Assert.Equal(MathF.PI / 2f, MapDevice.PortalRotation(100, 100, 110, 100, 1), 4);
        // South of device (dx=0, dy=10): atan2(0, -10) = +pi
        Assert.Equal(MathF.PI, MapDevice.PortalRotation(100, 100, 100, 110, 2), 4);
        // West of device (dx=-10, dy=0): atan2(-10, 0) = -pi/2
        Assert.Equal(-MathF.PI / 2f, MapDevice.PortalRotation(100, 100, 90, 100, 3), 4);
    }
}

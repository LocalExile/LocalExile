using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly string[] PantheonTouches =
    [
        "MonsterModLunarisTouched", "MonsterModSolarisTouched", "MonsterModArakaaliTouched",
        "MonsterModBrineKingTouched", "MonsterModTukohamaTouched", "MonsterModAbberathTouched",
        "MonsterModShakariTouched", "MonsterModInnocenceTouched", "MonsterModKitavaTouched",
    ];

    internal static ModCatalog.Mod[] PantheonTouchPool() =>
        PantheonTouches.Select(MonsterModRolls.Mods.ById).OfType<ModCatalog.Mod>().ToArray();

    internal static MonsterModSet RollRareWithForced(Player player, MonsterCatalog.Variety variety, byte level,
        Random random, ModCatalog.Mod forced, int extraRareMods = 0) =>
        RollRareWithForced(player, variety, level, random, forced, spawnTag: null, extraRareMods);

    internal static MonsterModSet RollRareWithForced(Player player, MonsterCatalog.Variety variety, byte level,
        Random random, ModCatalog.Mod forced, string? spawnTag, int extraRareMods = 0)
    {
        int rareExtra = Math.Max(0, extraRareMods + (MapModsOf(player)?.Get(Stat.MapRareMonsterNumAdditionalModifiers) ?? 0));
        int? affixCount = rareExtra > 0 ? MonsterModCatalog.AffixCount(MonsterRarity.Rare, level, random) + rareExtra : null;
        return MonsterModRolls.Roll(variety, level, MonsterRarity.Rare, random, alone: false, affixCount, [forced],
            spawnTag ?? MonsterSpawnTag(player, variety));
    }

    static Dictionary<AreaPopulation.Spawn, MonsterModSet>? MapPantheonMods(Player player,
        IReadOnlyList<AreaPopulation.Spawn> population, byte level)
    {
        int count = MapModsOf(player)?.Get(Stat.MapRareMonstersPantheonTouchedNum) ?? 0;
        if (count <= 0) return null;
        var touches = PantheonTouchPool();
        if (touches.Length == 0) return null;
        var rares = population.Where(spawn => spawn.Rarity == MonsterRarity.Rare && spawn.AdditionalSource is null
            && !MapScarabPacks.Packs.Any(pack => pack.Id == spawn.Pack)).ToArray();
        var random = new Random(unchecked((int)(player.Seed ^ 0x50414E54)));
        random.Shuffle(rares);
        var assigned = new Dictionary<AreaPopulation.Spawn, MonsterModSet>();
        foreach (var spawn in rares.Take(count))
        {
            var variety = Monsters.Find(spawn.Variety.ToString())!;
            assigned[spawn] = RollRareWithForced(player, variety,
                UniqueMapFloors.LevelAt(player, level, spawn.X), random, touches[random.Next(touches.Length)]);
        }
        return assigned;
    }
}

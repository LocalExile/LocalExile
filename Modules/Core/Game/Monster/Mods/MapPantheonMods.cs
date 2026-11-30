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

    static Dictionary<AreaPopulation.Spawn, MonsterModSet>? MapPantheonMods(Player player,
        IReadOnlyList<AreaPopulation.Spawn> population, byte level)
    {
        int count = MapModsOf(player)?.Get(Stat.MapRareMonstersPantheonTouchedNum) ?? 0;
        if (count <= 0) return null;
        var catalog = MonsterModRolls;
        var touches = PantheonTouchPool();
        if (touches.Length == 0) return null;
        var rares = population.Where(spawn => spawn.Rarity == MonsterRarity.Rare
            && !MapScarabPacks.Packs.Any(pack => pack.Id == spawn.Pack)).ToArray();
        var random = new Random(unchecked((int)(player.Seed ^ 0x50414E54)));
        random.Shuffle(rares);
        var assigned = new Dictionary<AreaPopulation.Spawn, MonsterModSet>();
        foreach (var spawn in rares.Take(count))
        {
            var variety = Monsters.Find(spawn.Variety.ToString())!;
            assigned[spawn] = catalog.Roll(variety, level, MonsterRarity.Rare, random,
                forced: [touches[random.Next(touches.Length)]]);
        }
        return assigned;
    }
}

public static partial class Game
{
    const int CalderaArchers = 5142, CalderaSkulls = 5143;
    const string KaomSpawnerDirectory = "Metadata/Terrain/Mountain/Plateau/Objects/";
    static readonly string[] SkullSpawners = ["KaomBossSkullSpawnerLow", "KaomBossSkullSpawnerMedium", "KaomBossSkullSpawnerHigh"];

    internal static bool CalderaSupport(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 4274 && effect is CalderaArchers or CalderaSkulls;

    static async Task TriggerCalderaSupport(Player player, uint owner, SpawnedMonster king, int effect)
    {
        if (player.Layout.Id is not ("MapWorldsCaldera" or "MapAtlasCaldera")) return;
        var placements = CampaignBossHelpers.AreaPlacements(player);
        bool archers = effect == CalderaArchers;
        string variety = archers ? DaressoKaomEncounters.KaomArcher : DaressoKaomEncounters.KaomSkull;
        IEnumerable<string> types = archers ? ["KaomBossArcherSpawner"] : SkullSpawners;
        var spots = types.SelectMany(type => placements.Of(KaomSpawnerDirectory + type))
            .Select(spot => (spot.X, spot.Y)).Distinct().ToArray();
        var alive = player.Area.Monsters.Values.Where(monster => monster.SummonerId == owner
            && monster.Variety?.Id == variety && !monster.Dead && monster.Life > 0).ToArray();
        int count = Math.Min(archers ? 2 : 3, (archers ? 4 : 6) - alive.Length);
        if (count <= 0 || spots.Length == 0) return;

        bool Current() => MonsterPresent(player, owner, king);
        var rng = AreaRng(player);
        double now = AreaTime(player);
        foreach (var at in spots.OrderBy(_ => rng.Next()))
        {
            if (alive.Any(body => Dist(body.Walk.Position(now), at) < 5)) continue;
            if (await CampaignBossHelpers.SpawnAdd(player, variety, king.Level, at, owner, ownedCurrent: Current) == 0)
                continue;
            if (--count == 0 || !Current()) break;
        }
    }
}

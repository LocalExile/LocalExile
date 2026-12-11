using GameServer.Core;

/// <summary>Which map tiers Kirac offers and what his refresh costs: the client's <c>KiracLevels</c> rows read against the
/// completed areas in <see cref="KiracProgress"/>.</summary>
public static class KiracTiers
{
    /// <summary>Fills this type's game data when the module loads.</summary>
    public static void LoadGameData()
    {
        Levels = LoadLevels();
    }

    public sealed record Level(int MapAreaLevelOffered, int MapCompletion, int ShopRerollCost)
    {
        public int Tier => Math.Clamp(MapAreaLevelOffered - 67,1,16);
    }
    static Level[] Levels = default!;

    static Level[] LoadLevels() =>
        [.. ClientTables.Table("KiracLevels")
        .Select(r => new Level(r.Int("MapAreaLevelOffered"), r.Int("MapCompletion"), r.Int("ShopRerollCost")))];
    public static Level For(AccountStash? account)
    {
        int count = KiracProgress.Completed(account).Count;
        return Levels.Where(r => r.MapCompletion <= count).OrderByDescending(r => r.MapCompletion).First();
    }
}

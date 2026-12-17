namespace GameServer.Modules.Abyss;

public sealed partial class AbyssEncounter
{
    /// <summary>The lowest area level whose Abyss can open the Abyssal Depths without a scarab (wiki: "area level 78+", T11+ maps).</summary>
    const int NaturalDepthsMinLevel = 78;
    static readonly LootConstant NaturalDepthsChance = new("abyss.natural_depths.chance_pct", 10);

    /// <summary>Whether the final pit opens the Abyssal Depths: the scarab's stat, or the natural roll of a level 78+ area. The roll is
    /// made once (from the encounter's seed) and kept on the state; the Depths area itself (<c>state.DepthArea</c>) matches the
    /// encounter's monster family for Ulaman and Amanamu. Blackblooded pits draw one of those two Depths.</summary>
    static bool OpensDepths(Player player, State state)
    {
        if (!state.Final) return false;
        var stats = AreaLeagueStats(player);
        // Mirage (3.30): the area cannot hold the Depths, even with a scarab's map_contains_abyss_depths.
        if (stats.GetValueOrDefault(Stat.MapCannotContainAbyssDepths) > 0) return false;
        if (stats.GetValueOrDefault(Stat.MapContainsAbyssDepths) > 0) return true;
        if (state.NaturalDepths == 0)
        {
            state.NaturalDepths = 1;
            var rng = new Random(state.Seed ^ 0x44657074);
            double chance = NaturalDepthsChance.Value * (1 + stats.GetValueOrDefault(Stat.MapAbyssDepthsChancePlusPct) / 100.0);
            if (state.Level >= NaturalDepthsMinLevel && rng.Next(10000) < chance * 100
                && ServerLevels.IsSupported(state.DepthArea) && AreaTransitionCatalog.HashOf(state.DepthArea) is not null)
                state.NaturalDepths = 2;
        }
        return state.NaturalDepths == 2;
    }
}

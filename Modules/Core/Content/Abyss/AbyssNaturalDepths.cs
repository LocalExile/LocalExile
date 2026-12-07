namespace GameServer.Modules.Abyss;

public sealed partial class AbyssEncounter
{
    /// <summary>The lowest area level whose Abyss can open the Abyssal Depths without a scarab (wiki: "area level 78+", T11+ maps).</summary>
    const int NaturalDepthsMinLevel = 78;
    static readonly LootConstant NaturalDepthsChance = new("abyss.natural_depths.chance_pct", 10);

    /// <summary>Whether the final pit opens the Abyssal Depths: the scarab's stat, or the natural roll of a level 78+ area. The roll is
    /// made once (from the encounter's seed), kept on the state, and takes the Consort (Ulaman) or Crystal Spire (Amanamu) path of the encounter's monster family.</summary>
    static bool OpensDepths(Player player, State state)
    {
        if (!state.Final) return false;
        if (AreaLeagueStats(player).GetValueOrDefault(Stat.MapContainsAbyssDepths) > 0) return true;
        if (state.NaturalDepths == 0)
        {
            state.NaturalDepths = 1;
            var rng = new Random(state.Seed ^ 0x44657074);
            if (state.Level >= NaturalDepthsMinLevel && rng.Next(100) < NaturalDepthsChance.Value
                && ServerLevels.IsSupported(state.DepthArea) && AreaTransitionCatalog.HashOf(state.DepthArea) is not null)
            {
                state.NaturalDepths = 2;
                if (state.DepthArea == "AbyssLeagueBoss2") state.Spire = true; else state.Consort = true;
            }
        }
        return state.NaturalDepths == 2;
    }
}

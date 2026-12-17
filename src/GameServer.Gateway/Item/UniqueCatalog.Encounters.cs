using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueCatalog
{
    /// <summary>A pool the item draws <paramref name="Count"/> different rows from, each by its weight (null or a missing
    /// entry: 1).</summary>
    public sealed record RollGroup(int Count, string[] Options, int? HighLevel = null, int? HighLevelCount = null,
        int[]? Weights = null)
    {
        // A property, not a positional parameter, so the constructor and Deconstruct compiled mods call stay as they
        // were.
        public ModSection Section { get; init; } = ModSection.Explicit;

        /// <summary>The variant that draws this group (its name), or null when every variant draws it.</summary>
        public string? Variant { get; init; }
    }

    public sealed partial record Definition
    {
        public int? EncounterItemLevelBonus { get; init; }
    }

    bool RollEncounterModifiers(Definition definition, Random random, List<ItemMod> mods)
    {
        if (definition.RollGroups is not { Length: > 0 }) return true;
        foreach (var pool in RollGroupPools(definition))
        {
            // A row the item already has is not drawn again: pools may overlap (Precursor's Emblem's Two-Stone rings
            // draw one mod of each charge and a third of either).
            var options = pool.Options
                .Where(o => !mods.Any(mod => mod.Hash == o.Mod.Hash))
                .Select(o => (o.Mod, o.Weight))
                .ToList();
            if (pool.Count < 0 || options.Count < pool.Count) return false;
            for (int i = 0; i < pool.Count; i++)
            {
                // Weighted, without replacement: Voices' 1-passive row has weight 5 of 1000 (poedb).
                int weightOf((ModCatalog.Mod Mod, double Weight) option) => (int)option.Weight;
                int roll = random.Next(options.Sum(weightOf)), pick = 0;
                while (roll >= weightOf(options[pick])) roll -= weightOf(options[pick++]);
                var chosen = options[pick];
                options.RemoveAt(pick);
                mods.Add(RollOwn(chosen.Mod, pool.Section, random, stat =>
                    RollOf(definition, chosen.Mod, pool.Section, stat)));
            }
        }
        return true;
    }
}

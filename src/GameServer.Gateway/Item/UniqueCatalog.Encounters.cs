using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueCatalog
{
    /// <summary>A pool the item draws <paramref name="Count"/> rows from, each by its weight (null or a missing entry: 1);
    /// <see cref="RollPool.Repeats"/> tells whether one row can come twice.</summary>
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
        int own = mods.Count;
        bool hooked = RollWeightHook is not null;
        if (RollGroupModifiers(definition, random, mods, stockWeights: false)) return true;
        if (!hooked) return false;
        mods.RemoveRange(own, mods.Count - own);
        if (!RollGroupModifiers(definition, random, mods, stockWeights: true)) return false;
        GameServer.Core.Diagnostics.HookFailures.Report("UniqueCatalog.RollWeightHook", definition.Name, "its weights leave too few options");
        return true;
    }

    bool RollGroupModifiers(Definition definition, Random random, List<ItemMod> mods, bool stockWeights)
    {
        foreach (var pool in RollGroupPools(definition, stockWeights))
        {
            // A row the item already has is drawn again only from a pool that repeats.
            var options = pool.Options
                .Where(o => !mods.Any(mod => pool.Repeats
                    ? items.Mods.ByHash(mod.Hash) is { } own && o.Excludes.Contains(own.Id)
                    : mod.Hash == o.Mod.Hash))
                .ToList();
            if (pool.Count < 0 || options.Count < (pool.Repeats ? 1 : pool.Count)) return false;
            for (int i = 0; i < pool.Count; i++)
            {
                if (options.Count == 0) return false;
                // Weighted: Voices' 1-passive row has weight 5 of 1000 (poedb).
                int weightOf(RollOption option) => (int)option.Weight;
                // A mod's weights (RollWeightHook) can add up past an int.
                long total = options.Sum(o => (long)weightOf(o));
                long roll = total <= int.MaxValue ? random.Next((int)total) : random.NextInt64(total);
                int pick = 0;
                while (roll >= weightOf(options[pick])) roll -= weightOf(options[pick++]);
                var chosen = options[pick];
                if (pool.Repeats) options.RemoveAll(o => o.Excludes.Contains(chosen.Mod.Id));
                else options.RemoveAt(pick);
                mods.Add(RollOwn(chosen.Mod, pool.Section, random, stat =>
                    RollOf(definition, chosen.Mod, pool.Section, stat)));
            }
        }
        return true;
    }
}

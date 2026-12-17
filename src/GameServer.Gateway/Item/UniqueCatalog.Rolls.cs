using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueCatalog
{
    /// <summary>One option of a random modifier pool: the mod, its draw weight (a real number: the Forbidden jewel
    /// pools share each class's weight equally among its notables) and, when the mod's wording cannot name the choice,
    /// a label (a passive's or keystone's name). <paramref name="Values"/> pins the option's values when one mod stands
    /// for many choices (Forbidden jewels, Impossible Escape).</summary>
    public sealed record RollOption(ModCatalog.Mod Mod, double Weight = 1, string? Label = null, int[]? Values = null)
    {
        /// <summary>In a pool that <see cref="RollPool.Repeats"/>: the ids of the mods this option cannot join on the item
        /// (its own for an option drawn once).</summary>
        public IReadOnlyList<string> Excludes { get; init; } = [];
    }

    /// <summary>A random modifier pool a unique draws <paramref name="Count"/> distinct entries from, optionally
    /// keeping entries apart by <paramref name="Distinct"/> ("family" or "stats"). <see cref="ExcludeExisting"/> means
    /// options already on the item (fixed mods and earlier pools' draws) cannot be drawn again.</summary>
    public sealed record RollPool(ModSection Section, int Count, IReadOnlyList<RollOption> Options, string? Distinct = null)
    {
        internal RollSource Source { get; init; }
        public bool ExcludeExisting { get; init; }

        /// <summary>The same option can be drawn again, also after an earlier pool drew it, unless an option's
        /// <see cref="RollOption.Excludes"/> forbids it.</summary>
        public bool Repeats { get; init; }
    }

    internal enum RollSource { RollGroup, ThatWhichWasTaken, RationalDoctrine, MilitantFaith, CorruptedImplicit, Forbidden, Impossible }

    /// <summary>The random modifier pools of <paramref name="definition"/>, in the order <see cref="Create(Definition, Random)"/>
    /// draws them. Empty when the unique's modifiers are all fixed (named <c>Variants</c> are separate lines). Pools draw
    /// <see cref="RollPool.Count"/> distinct options without replacement; <see cref="RollPool.ExcludeExisting"/> skips
    /// options already on the item (fixed mods and earlier pools' draws).</summary>
    public IReadOnlyList<RollPool> RollPools(Definition definition)
    {
        definition = ResolveVariant(definition);
        var pools = new List<RollPool>();
        if (definition.Name == "Impossible Escape")
        {
            if (ImpossibleEscapeCatalogue.All is { Count: > 0 } keystones
                && ImpossibleEscapeCatalogue.KeystoneModRow(items) is { } mod)
            {
                var options = keystones.Select(keystone => new RollOption(mod, Label: keystone.Name,
                    Values: ImpossibleEscapeCatalogue.KeystoneValues(mod, keystone))).ToArray();
                pools.Add(new RollPool(ModSection.Explicit, 1, options) { Source = RollSource.Impossible });
            }
            return pools;
        }
        if (definition.BaseTypeId == TimelessJewelCatalog.BaseId)
        {
            if (definition.Name == "Militant Faith")
            {
                var pool = TimelessJewelCatalog.DevotionModifiers(items.Mods);
                if (pool.Length >= 2)
                    pools.Add(new RollPool(ModSection.Explicit, 2, [.. pool.Select(mod => new RollOption(mod))])
                        { Source = RollSource.MilitantFaith });
            }
            return pools;
        }
        if (definition.Name.Equals("That Which Was Taken", StringComparison.Ordinal))
        {
            var candidates = ThatWhichWasTakenPool(definition);
            if (candidates.Count > 0)
                pools.Add(new RollPool(ModSection.Explicit, 4, [.. candidates.Select(mod => new RollOption(mod))], Distinct: "family")
                    { Source = RollSource.ThatWhichWasTaken });
            return pools;
        }
        if (items.Find(definition.BaseTypeId) is not { } type) return pools;
        if (definition.RollCorruptedImplicit)
        {
            var corrupted = implicitRolls.CorruptedImplicitPool(type, definition.ItemLevel, null, null);
            if (corrupted.Count > 0)
                pools.Add(new RollPool(ModSection.Implicit, 1,
                    [.. corrupted.Select(entry => new RollOption(entry.Mod, entry.Weight))])
                    { Source = RollSource.CorruptedImplicit });
        }
        foreach (var pool in RollGroupPools(definition))
            pools.Add(pool);
        if (ForbiddenJewels.Is(definition.Name))
        {
            string? variant = definition.CreationVariant;
            if (definition.Mods.Select(id => items.Mods.ById(id)).FirstOrDefault(mod => mod is { Stats.Count: > 0 }
                    && mod.Stats[0].Id is Stat.UniqueJewelGrantsNotableHashPart1 or Stat.UniqueJewelGrantsNotableHashPart2) is { } mod)
            {
                var options = ForbiddenJewels.RollOptions(variant)
                    .Select(option => new RollOption(mod, option.Weight, Label: option.Name, Values: [option.Graph])).ToArray();
                if (options.Length > 0)
                    pools.Add(new RollPool(ModSection.Explicit, 1, options) { Source = RollSource.Forbidden });
            }
        }
        if (definition.Name == "Rational Doctrine")
        {
            var pool = RationalDoctrinePool(definition);
            if (pool.Count > 0)
                pools.Add(new RollPool(ModSection.Implicit, 3, [.. pool.Select(mod => new RollOption(mod))], Distinct: "stats")
                    { Source = RollSource.RationalDoctrine });
        }
        return pools;
    }

    /// <summary>What the mods of Precursor's Emblem, which can repeat, cannot join. From players' research (official forum
    /// thread 2663201): a ring can have the same mod three times, but one +1 to maximum Endurance Charges, and not with
    /// Intimidate. That the other two maximums are drawn once as well is an assumption.</summary>
    static readonly Dictionary<string, string[]> PrecursorExclusions = new(StringComparer.Ordinal)
    {
        ["ChargeBonusMaximumEnduranceCharges"] = ["ChargeBonusMaximumEnduranceCharges", "ChargeBonusIntimidateOnHitEnduranceCharges"],
        ["ChargeBonusIntimidateOnHitEnduranceCharges"] = ["ChargeBonusMaximumEnduranceCharges"],
        ["ChargeBonusMaximumFrenzyCharges"] = ["ChargeBonusMaximumFrenzyCharges"],
        ["ChargeBonusMaximumPowerCharges"] = ["ChargeBonusMaximumPowerCharges"],
    };

    IEnumerable<RollPool> RollGroupPools(Definition definition)
    {
        bool repeats = definition.Name == "Precursor's Emblem";
        foreach (var group in definition.RollGroups ?? [])
        {
            if (group.Variant is not null && group.Variant != definition.CreationVariant) continue;
            int count = group.HighLevel is int level && definition.ItemLevel >= level
                ? group.HighLevelCount ?? group.Count : group.Count;
            var options = new List<RollOption>();
            for (int i = 0; i < group.Options.Length; i++)
            {
                int weight = group.Weights is { } weights && i < weights.Length ? weights[i] : 1;
                if (weight <= 0) continue;
                if (items.Mods.ById(group.Options[i]) is { } mod)
                    options.Add(new RollOption(mod, weight) { Excludes = repeats ? PrecursorExclusions.GetValueOrDefault(mod.Id, []) : [] });
            }
            yield return new RollPool(group.Section, count, options)
                { Source = RollSource.RollGroup, ExcludeExisting = !repeats, Repeats = repeats };
        }
    }

    IReadOnlyList<ModCatalog.Mod> ThatWhichWasTakenPool(Definition definition) =>
        [.. items.Mods.All.Where(m => m.Domain == 35 && m.Level <= definition.ItemLevel && m.Stats.Count > 0)];

    IReadOnlyList<ModCatalog.Mod> RationalDoctrinePool(Definition definition) =>
        [.. items.Mods.All.Where(m => m.Id.StartsWith("SynthesisImplicit", StringComparison.Ordinal)
            && m.Id.Contains("Jewel", StringComparison.Ordinal) && !m.Id.Contains("AbyssJewel", StringComparison.Ordinal)
            && m.Level <= definition.ItemLevel && m.Stats.Count > 0)];
}

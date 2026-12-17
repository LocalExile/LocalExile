using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueCatalog
{
    /// <summary>One option of a random modifier pool: the mod, its draw weight and, when the mod's wording cannot name
    /// the choice, a label (a passive's or keystone's name). <paramref name="Values"/> pins the option's values when
    /// one mod stands for many choices (Forbidden jewels, Impossible Escape).</summary>
    public sealed record RollOption(ModCatalog.Mod Mod, int Weight = 1, string? Label = null, int[]? Values = null);

    /// <summary>A random modifier pool a unique draws <paramref name="Count"/> distinct entries from, optionally
    /// keeping entries apart by <paramref name="Distinct"/> ("family" or "stats").</summary>
    public sealed record RollPool(ModSection Section, int Count, IReadOnlyList<RollOption> Options, string? Distinct = null)
    {
        internal RollSource Source { get; init; }
    }

    internal enum RollSource { RollGroup, GrandSpectrum, ThatWhichWasTaken, RationalDoctrine, MilitantFaith, CorruptedImplicit, Forbidden, Impossible }

    /// <summary>The random modifier pools of <paramref name="definition"/>, in the order <see cref="Create(Definition, Random)"/>
    /// draws them. Empty when the unique's modifiers are all fixed (named <c>Variants</c> are separate lines).</summary>
    public IReadOnlyList<RollPool> RollPools(Definition definition)
    {
        definition = ResolveNamedVariant(definition);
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
        if (definition.Name == "Grand Spectrum" && GrandSpectrum.VariantsFor(type.Name) is { Count: > 0 } spectrum)
        {
            var options = spectrum.Select(id => items.Mods.ById(id)).OfType<ModCatalog.Mod>()
                .Select(mod => new RollOption(mod)).ToArray();
            if (options.Length > 0)
                pools.Add(new RollPool(ModSection.Explicit, 1, options) { Source = RollSource.GrandSpectrum });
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
                    .Select(option => new RollOption(mod, Label: option.Name, Values: [option.Graph])).ToArray();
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

    Definition ResolveNamedVariant(Definition definition)
    {
        if (definition.Variants is not { Length: > 0 } variants || definition.CreationVariant is not { } wanted) return definition;
        if (variants.FirstOrDefault(v => v.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is not { } selected) return definition;
        var variantMods = variants.SelectMany(v => v.Mods).ToHashSet(StringComparer.Ordinal);
        return definition with { BaseTypeId = selected.BaseTypeId ?? definition.BaseTypeId,
            Mods = [.. definition.Mods.Where(id => !variantMods.Contains(id)), .. selected.Mods] };
    }

    IEnumerable<RollPool> RollGroupPools(Definition definition)
    {
        foreach (var group in definition.RollGroups ?? [])
        {
            int count = group.HighLevel is int level && definition.ItemLevel >= level
                ? group.HighLevelCount ?? group.Count : group.Count;
            var options = new List<RollOption>();
            for (int i = 0; i < group.Options.Length; i++)
            {
                int weight = group.Weights is { } weights && i < weights.Length ? weights[i] : 1;
                if (weight <= 0) continue;
                if (items.Mods.ById(group.Options[i]) is { } mod)
                    options.Add(new RollOption(mod, weight));
            }
            yield return new RollPool(group.Section, count, options) { Source = RollSource.RollGroup };
        }
    }

    IReadOnlyList<ModCatalog.Mod> ThatWhichWasTakenPool(Definition definition) =>
        [.. items.Mods.All.Where(m => m.Domain == 35 && m.Level <= definition.ItemLevel && m.Stats.Count > 0)];

    IReadOnlyList<ModCatalog.Mod> RationalDoctrinePool(Definition definition) =>
        [.. items.Mods.All.Where(m => m.Id.StartsWith("SynthesisImplicit", StringComparison.Ordinal)
            && m.Id.Contains("Jewel", StringComparison.Ordinal) && !m.Id.Contains("AbyssJewel", StringComparison.Ordinal)
            && m.Level <= definition.ItemLevel && m.Stats.Count > 0)];
}

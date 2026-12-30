using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// The item crafter of tools such as the desktop launcher (Agents/docs/dev/item-crafter.md): <see cref="Catalog"/> is what
/// the Gateway's `crafter` mode prints (the bases, the mods each can have, their stat descriptions, the rare name words),
/// and <see cref="Build"/> turns the item a tool composed into an <see cref="Item"/> for /item_give.
/// </summary>
public static class ItemCrafter
{
    /// <summary>The influences a tool may switch, by their /item_state names.</summary>
    static readonly ItemInfluence[] Influences =
        [ItemInfluence.Shaper, ItemInfluence.Elder, ItemInfluence.Crusader, ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord];

    /// <summary>Mods.dat GenerationType of corruption implicits (Vaal Orb).</summary>
    const int CorruptedImplicit = 5;

    /// <summary>The extra crafting-source categories the catalog exposes besides the normal base pools. Existing pools
    /// (prefixes, suffixes, bench, influence, corruption, Eldritch, cluster) stay as they were.</summary>
    static readonly (string Id, string Name)[] ExtraSources =
    [
        ("beastcraft", "Beastcrafted"),
        ("essence", "Essence"),
        ("incursion", "Incursion (Temple)"),
        ("veiled", "Veiled"),
        ("delve", "Delve"),
        ("synthesis", "Synthesis"),
        ("elevated", "Elevated influence"),
        ("recombinator", "Recombinator"),
        ("enchantment", "Enchantments"),
        ("map", "Map fragments"),
        ("special", "Special modifiers"),
        ("area", "Map, Heist and league modifiers"),
        ("necropolis", "Necropolis (Haunted)"),
        ("legacy", "Legacy / unreferenced"),
    ];

    /// <summary>The Presence flag stats of Eldritch mods and the ClientStrings Id of the text that wraps their other
    /// lines.</summary>
    static readonly (string Stat, string Key)[] PresenceWrappers =
    [
        ("local_influence_mod_requires_unique_monster_presence", "InfluenceStatConditionPresenceUniqueMonster"),
        ("local_influence_mod_requires_celestial_boss_presence", "InfluenceStatConditionPresenceCelestialBoss"),
    ];

    /// <summary>Bases a tool can craft: modifiable items with mods (equipment, flasks, jewels, maps …), no gems, stacks or
    /// placeholder rows.</summary>
    public static bool Craftable(ItemCatalog items, ItemCatalog.BaseType t) =>
        t.Supported && t.Components.Contains("Mods") && !t.Unmodifiable && t.CanBeFractured && !t.Stackable
        && !t.Name.StartsWith('[') && t.Name.Length > 0 && items.Gem(t) is null;

    /// <summary>
    /// One JSON object per line: "class" (ItemClasses Id and name), "pool" (mod Ids), "mod" (every mod a pool or base
    /// names), "base" (with its pools: affixes, per influence, crafted, corruption and Eldritch implicits; a cluster
    /// jewel also with its enchantments and its themes, <see cref="Cluster"/>), "quality" (the quality types of
    /// catalysts and chisels), "desc" (the stat descriptions of those
    /// mods' stats and of what the themes grant) and "word" (rare name words, lists 1 and 2). Affix pools are
    /// <see cref="ItemRolls.Pool(ItemCatalog.BaseType, int, ItemInfluence)"/> at item level 100: a tool hides what
    /// needs a higher item level by each mod's "level".
    /// </summary>
    public static IEnumerable<JsonObject> Catalog(ItemCatalog items, ItemRolls rolls, BenchCrafting bench, StatDescriptions descriptions,
        string folder = "data") => Catalog(items, rolls, bench, descriptions, null, folder);

    /// <summary>The catalog with the selectable uniques added (the "unique" lines). Passing no UniqueCatalog keeps the
    /// older output's lines (additive mod fields, such as unscalable and scalable, still appear).</summary>
    public static IEnumerable<JsonObject> Catalog(ItemCatalog items, ItemRolls rolls, BenchCrafting bench, StatDescriptions descriptions,
        UniqueCatalog? uniques, string folder = "data")
    {
        var classNames = LoadClassNames(folder);
        var bases = items.All.Where(t => Craftable(items, t)).ToList();
        var pools = new Dictionary<string, int>(StringComparer.Ordinal);
        var poolLines = new List<JsonObject>();
        var mods = new Dictionary<string, ModCatalog.Mod>(StringComparer.Ordinal);
        int Pool(IEnumerable<ModCatalog.Mod> list)
        {
            var ids = list.Select(m => { mods.TryAdd(m.Id, m); return m.Id; }).Distinct().ToList();
            string key = string.Join('\n', ids);
            if (pools.TryGetValue(key, out int id)) return id;
            pools[key] = id = pools.Count;
            poolLines.Add(new JsonObject { ["type"] = "pool", ["id"] = id, ["mods"] = new JsonArray([.. ids.Select(i => JsonValue.Create(i))]) });
            return id;
        }

        var passives = new SortedDictionary<ushort, IReadOnlyList<string>>();
        var enchantingByBase = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonArray Enchanting(Item item, ItemCatalog.BaseType type)
        {
            var list = new JsonArray();
            foreach (var method in ItemEnchantings.For(items, item, type))
            {
                var entry = new JsonObject { ["name"] = method.Name, ["pool"] = Pool(method.Mods) };
                if (method.Maximum > 1) entry["max"] = method.Maximum;
                if (method.Passives is { } allocated)
                {
                    entry["passives"] = true;
                    foreach (var (graphId, oils) in allocated) passives.TryAdd(graphId, oils);
                }
                list.Add((JsonNode)entry);
            }
            return list;
        }

        var crafted = bench.All.Where(r => r.Mod is { Domain: 9 }).ToList();
        var implicitMods = items.Mods.All.Where(m => m.GenerationType is CorruptedImplicit or ItemRolls.ExarchImplicit or ItemRolls.EaterImplicit).ToList();
        // Stats no mod has but a tool words too: what a cluster jewel's themes and the anointed passives grant.
        var themeStats = new List<string>();
        var veiled = SourcePools.Veiled(items);
        var delve = SourcePools.Delve(items);
        var recombinator = SourcePools.Recombinator(items);
        var elevatedFrom = SourcePools.ElevatedFrom(items);
        var modSources = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var legacyMods = new HashSet<string>(StringComparer.Ordinal);
        // Craftable base domains plus crafting-system domains: 9 bench, 16 Delve fossils, 26/28 Veiled/Unveiled,
        // 41 Mercenary infamous, 42 Deepwater / Pantheon aspects.
        var itemDomains = bases.Select(t => t.ModDomain).Concat([9, 16, 26, 28, 41, 42]).ToHashSet();
        // Tag system-referenced modifiers once before the base loop; FinalizeModSources runs after the base loop so
        // its fallback steps see every modifier the pools added.
        CollectSystemSources(items, itemDomains, mods, modSources, legacyMods);
        List<ModCatalog.Mod> Tagged(string source) =>
            [.. items.Mods.All.Where(m => modSources.GetValueOrDefault(m.Id)?.Contains(source) == true)];
        var beastcraftTagged = Tagged("beastcraft").Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var beastcraft = BestiaryCrafts.Mods(items).Where(c => beastcraftTagged.Contains(c.Mod.Id)).ToList();
        var incursion = Tagged("incursion");
        // Bases with the same domain, class and tags have the same pools; the incursion pool also depends on whether
        // the base drops, because the Temple drops its modifiers on droppable bases only.
        var byShape = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var affixesByShape = new Dictionary<string, List<ModCatalog.Mod>>(StringComparer.Ordinal);
        var incursionByShape = new Dictionary<(string, bool), int>();
        var baseLines = new List<JsonObject>();
        foreach (var t in bases)
        {
            string shape = $"{t.ModDomain}/{t.ClassRow}/{string.Join(',', t.Tags.Order(StringComparer.Ordinal))}";
            if (!byShape.TryGetValue(shape, out var shared))
            {
                var affixes = rolls.Pool(t, 100).Select(p => p.Mod).ToList();
                var influence = new JsonObject();
                var influenced = new HashSet<string>(StringComparer.Ordinal);
                foreach (var i in Influences)
                {
                    var more = rolls.Pool(t, 100, i).Select(p => p.Mod).Except(affixes).ToList();
                    foreach (var m in more) influenced.Add(m.Id);
                    if (more.Count > 0) influence[i.ToString().ToLowerInvariant()] = Pool(more);
                }
                var affixIds = affixes.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
                shared = new JsonObject
                {
                    ["pool"] = Pool(affixes),
                    ["influence"] = influence,
                    ["crafted"] = Pool(crafted.Where(r => r.Classes.Contains(t.ClassRow)).Select(r => r.Mod!)),
                    ["corrupted"] = Pool(implicitMods.Where(m => m.GenerationType == CorruptedImplicit && m.Domain == t.ModDomain && m.WeightFor(t.Tags) > 0)),
                    ["eldritch"] = Pool(implicitMods.Where(m => m.GenerationType != CorruptedImplicit && m.Domain == t.ModDomain && m.WeightFor(t.Tags) > 0)),
                    ["essence"] = Pool(EssenceClasses.For(items, t.Class)),
                    ["veiled"] = Pool(SourcePools.VeiledFor(veiled, t.Tags)),
                    ["delve"] = Pool(SourcePools.VeiledFor(delve, t.Tags)),
                    ["beastcraft"] = Pool(SourcePools.BeastcraftFor(beastcraft, t.Class)),
                    ["recombinator"] = Pool(SourcePools.RecombinatorFor(recombinator, t.Tags)),
                    ["elevated"] = Pool(items.Mods.All.Where(m => elevatedFrom.TryGetValue(m.Id, out var from)
                        && (from.Overlaps(influenced) || from.Overlaps(affixIds)))),
                    ["synthesis"] = Pool(UniqueCatalog.SynthesisImplicitsFor(items.Mods, t.Class, int.MaxValue)),
                };
                // A base whose own affix pool is empty (a dev base) takes nothing from the source pools this
                // catalog adds; crafted, corrupted, eldritch and influence stay as they always were.
                if (affixes.Count == 0)
                    foreach (var key in new[] { "essence", "veiled", "delve", "recombinator", "beastcraft", "elevated",
                                 "synthesis" })
                        shared[key] = JsonValue.Create(Pool([]));
                byShape[shape] = shared;
                affixesByShape[shape] = affixes;
            }
            bool droppable = ItemDrops.Droppable(t);
            if (!incursionByShape.TryGetValue((shape, droppable), out int incursionPool))
            {
                var affixes = affixesByShape[shape];
                incursionByShape[(shape, droppable)] = incursionPool =
                    Pool(affixes.Count == 0 ? [] : SourcePools.IncursionFor(incursion, t, affixes));
            }
            var created = ItemCatalog.Create(t);
            var (str, dex, @int) = items.Requirements(t);
            var line = new JsonObject
            {
                ["type"] = "base",
                ["id"] = t.Id,
                ["name"] = t.Name,
                ["class"] = t.Class,
                ["width"] = t.Width,
                ["height"] = t.Height,
                ["dropLevel"] = t.DropLevel,
                ["requirements"] = new JsonArray(str, dex, @int),
                ["sockets"] = CurrencyEffects.SocketCapacity(created, t),
                ["quality"] = t.Components.Contains("Quality"),
                ["implicits"] = new JsonArray([.. (t.Implicits ?? []).Select(m => { mods.TryAdd(m.Id, m); return JsonValue.Create(m.Id); })]),
            };
            foreach (var (key, value) in shared) line[key] = value?.DeepClone();
            line["incursion"] = incursionPool;
            if (AlternateQuality.Of(t).Select(k => (JsonNode)k.Id).ToArray() is { Length: > 0 } qualities) line["qualityTypes"] = new JsonArray(qualities);
            if (ItemRolls.CanReflect(t)) line["reflect"] = true;
            var withImplicits = created with { Mods = [.. (t.Implicits ?? []).Select(m => m.Roll(ModSection.Implicit, new Random(0)))] };
            var enchanting = Enchanting(withImplicits, t);
            if (enchanting.Count > 0) line["enchanting"] = enchanting;
            enchantingByBase[t.Id] = enchanting.ToJsonString();
            if (t.Cluster is { } cluster)
            {
                foreach (var mod in cluster.Sockets.Values.Prepend(cluster.Passives)) mods.TryAdd(mod.Id, mod);
                themeStats.AddRange(cluster.Offered.SelectMany(theme => theme.Stats).Select(s => s.Id));
                (line["enchants"], line["cluster"]) = Cluster(cluster, theme => Pool(rolls.Pool(t, 100, ItemInfluence.None, theme.Tag).Select(p => p.Mod)));
            }
            baseLines.Add(line);
        }

        FinalizeModSources(items, itemDomains, mods, modSources);
        // A modifier of a verified source with per-base pools that no pool of any base lists (a master's veiled
        // modifier, a zero-weight placeholder, an essence-only modifier no essence lists, a Delve sell-price
        // modifier) could not be picked anywhere: it is marked legacy, so a tool still offers it with
        // "Legacy / other".
        var inAnyPool = poolLines.SelectMany(p => p["mods"]!.AsArray().Select(n => n!.GetValue<string>()))
            .ToHashSet(StringComparer.Ordinal);
        string[] poolSources =
            ["essence", "veiled", "delve", "recombinator", "elevated", "synthesis", "beastcraft", "incursion"];
        string[] inferredSources = ["incursion"];
        string[] strictSources =
            ["essence", "veiled", "delve", "recombinator", "elevated", "synthesis", "beastcraft"];
        // A beastcraft modifier of a domain no base uses (the Deepwater and Pantheon aspects, domain 42) is a current
        // craft that is no base's: it keeps its source and is not legacy unless another strict source also claims it.
        var baseDomains = bases.Select(t => t.ModDomain).ToHashSet();
        foreach (var (id, set) in modSources)
        {
            if (inAnyPool.Contains(id) || !poolSources.Any(set.Contains)) continue;
            // The incursion pool is partly inferred and unverified: a modifier no incursion pool lists is not proven
            // unreachable, so it keeps its source. An Inverted row is in no pool, so it is legacy (new for the 7
            // *EnhancedLevel50Mod*Inverted incursion rows, which kept their source before). The beastcraft pool
            // follows the Blood Altar's own rules, so a beastcraft modifier no pool lists is legacy, as for the other
            // verified sources.
            if (set.Overlaps(inferredSources) && !set.Overlaps(strictSources)
                && !id.Contains("Inverted", StringComparison.Ordinal)) continue;
            if (set.Contains("beastcraft") && !set.Any(s => s != "beastcraft" && strictSources.Contains(s))
                && items.Mods.ById(id) is { } craft && !baseDomains.Contains(craft.Domain))
                continue;
            if (set.Add("legacy")) legacyMods.Add(id);
        }

        var uniqueLines = new List<JsonObject>();
        if (uniques is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in uniques.All)
            {
                foreach (var (selectable, resolved) in uniques.Selectable(definition))
                {
                    // Without a variant it would be one of the named entries again.
                    if (resolved.CreationVariant is null && resolved.Variants is { Length: > 0 }) continue;
                    var templateRandom = new Random(0);
                    var resolvedForTemplate = uniques.ResolveVariant(resolved, templateRandom);
                    var template = uniques.Create(resolvedForTemplate, templateRandom);
                    if (template is null || items.ByHash(template.TypeHash) is not { } type) continue;
                    if (!seen.Add(selectable + "\u0000" + type.Id)) continue;
                    var roll = uniques.RollsOf(template);
                    var foulbornBySlot = MutatedUniqueCatalog.FoulbornSlots(template, resolvedForTemplate.Name, items.Mods).ToDictionary(s => s.Index);
                    var rollPools = uniques.RollPools(resolvedForTemplate);
                    var rollLines = new JsonArray();
                    foreach (var pool in rollPools)
                    {
                        var options = new JsonArray();
                        foreach (var option in pool.Options)
                        {
                            var optionMod = option.Mod;
                            mods.TryAdd(optionMod.Id, optionMod);
                            var optionRanges = new JsonArray();
                            var optionValues = new JsonArray();
                            for (int i = 0; i < (option.Values?.Length ?? optionMod.Stats.Count); i++)
                            {
                                int min, max;
                                if (option.Values is { } fixedValues)
                                    min = max = fixedValues[i];
                                else
                                {
                                    (min, max) = UniqueCatalog.RollOf(resolved, optionMod, pool.Section, i)
                                        ?? optionMod.RangeAt(i);
                                    if (min > max) (min, max) = (max, min);
                                }
                                optionRanges.Add((JsonNode)new JsonArray(min, max));
                                optionValues.Add(JsonValue.Create(max));
                            }
                            var optionLine = new JsonObject
                            {
                                ["id"] = optionMod.Id,
                                ["values"] = optionValues,
                                ["ranges"] = optionRanges,
                            };
                            if (option.Weight != 1) optionLine["weight"] = option.Weight;
                            if (option.Label is not null) optionLine["label"] = option.Label;
                            if (option.Excludes.Count > 0)
                                optionLine["excludes"] = new JsonArray([.. option.Excludes.Select(id => JsonValue.Create(id))]);
                            options.Add(optionLine);
                        }
                        var rollLine = new JsonObject
                        {
                            ["section"] = pool.Section.ToString().ToLowerInvariant(),
                            // The count at the template's item level, as readers have always had it.
                            ["count"] = pool.Count,
                        };
                        // A pool that rises also exports its lower count, so highLevel/highLevelCount mean the same at any item level.
                        if (pool.BaseCount is int baseCount) rollLine["baseCount"] = baseCount;
                        if (pool.Distinct is not null) rollLine["distinct"] = pool.Distinct;
                        if (pool.ExcludeExisting) rollLine["exclude_existing"] = true;
                        if (pool.Repeats) rollLine["repeats"] = true;
                        if (pool.HighLevel is int highLevel && pool.HighLevelCount is int highCount)
                        {
                            rollLine["highLevel"] = highLevel;
                            rollLine["highLevelCount"] = highCount;
                        }
                        rollLine["options"] = options;
                        rollLines.Add(rollLine);
                    }
                    var drawnRolls = DrawnRolls(template, rollPools, items);
                    var uniqueMods = new JsonArray();
                    for (int modIndex = 0; modIndex < template.Mods.Count; modIndex++)
                    {
                        var m = template.Mods[modIndex];
                        if (items.Mods.ByHash(m.Hash) is not { } mod) continue;
                        mods.TryAdd(mod.Id, mod);
                        var ranges = new JsonArray();
                        for (int i = 0; i < mod.Stats.Count; i++)
                        {
                            var (min, max) = roll?.Invoke(mod, m.Section, i) ?? mod.RangeAt(i);
                            if (min > max) (min, max) = (max, min);
                            if (i < m.Values.Count && (m.Values[i] < min || m.Values[i] > max)) (min, max) = (m.Values[i], m.Values[i]);
                            ranges.Add((JsonNode)new JsonArray(min, max));
                        }
                        var entry = new JsonObject
                        {
                            ["id"] = mod.Id,
                            ["section"] = m.Section.ToString().ToLowerInvariant(),
                            ["values"] = new JsonArray([.. m.Values.Select(v => JsonValue.Create(v))]),
                            ["ranges"] = ranges,
                        };
                        if (foulbornBySlot.TryGetValue(modIndex, out var slot))
                        {
                            var options = new JsonArray();
                            foreach (var option in slot.Options.DistinctBy(o => o.Id))
                            {
                                mods.TryAdd(option.Id, option);
                                var optionRanges = new JsonArray();
                                var optionValues = new JsonArray();
                                for (int i = 0; i < option.Stats.Count; i++)
                                {
                                    var (min, max) = MutatedUniqueCatalog.RangeFor(resolved.Name, option, i) ?? option.RangeAt(i);
                                    if (min > max) (min, max) = (max, min);
                                    optionRanges.Add((JsonNode)new JsonArray(min, max));
                                    optionValues.Add(JsonValue.Create(max));
                                }
                                options.Add(new JsonObject
                                {
                                    ["id"] = option.Id,
                                    ["values"] = optionValues,
                                    ["ranges"] = optionRanges,
                                });
                            }
                            if (options.Count > 0) entry["foulborn"] = options;
                        }
                        if (drawnRolls.TryGetValue(modIndex, out int rollIndex)) entry["roll"] = rollIndex;
                        uniqueMods.Add(entry);
                    }
                    var states = new JsonArray();
                    if (template.Corrupted) states.Add(JsonValue.Create("corrupted"));
                    if (template.Mirrored) states.Add(JsonValue.Create("mirrored"));
                    if (template.Synthesised) states.Add(JsonValue.Create("synthesised"));
                    if (template.Split) states.Add(JsonValue.Create("split"));
                    foreach (var influence in Influences)
                        if ((template.Influences & influence) != 0) states.Add(JsonValue.Create(influence.ToString().ToLowerInvariant()));
                    var uniqueLine = new JsonObject
                    {
                        ["type"] = "unique",
                        ["name"] = selectable,
                        ["base"] = type.Id,
                        ["class"] = type.Class,
                        ["itemLevel"] = template.ItemLevel,
                        ["states"] = states,
                        ["fractured"] = template.FracturedCount,
                        ["volatile"] = GameEvents.ResolveItemVolatileCorruptionAccepted(items, template) ?? false,
                        ["mods"] = uniqueMods,
                    };
                    if (rollLines.Count > 0) uniqueLine["rolls"] = rollLines;
                    var uniqueEnchanting = Enchanting(template, type);
                    if (uniqueEnchanting.ToJsonString() != enchantingByBase.GetValueOrDefault(type.Id, "[]")) uniqueLine["enchanting"] = uniqueEnchanting;
                    int maximumQuality = CurrencyEffects.MaximumQualityOf(template, items.Mods);
                    if (maximumQuality != CurrencyEffects.MaximumQuality) uniqueLine["maxQuality"] = maximumQuality;
                    uniqueLines.Add(uniqueLine);
                }
            }
        }

        foreach (var c in bases.Select(t => t.Class).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            yield return new JsonObject { ["type"] = "class", ["id"] = c, ["name"] = classNames.GetValueOrDefault(c, c) };
        foreach (var p in poolLines) yield return p;
        foreach (var (id, name) in ExtraSources)
            if (modSources.Values.Any(set => set.Contains(id)))
                yield return new JsonObject { ["type"] = "source", ["id"] = id, ["name"] = name };
        // The Inverted row of a mod is listed too (a tool shows what Reflecting Mist makes of the mod); no pool has it.
        foreach (var m in mods.Values.ToList())
            if (rolls.InvertedModId(m.Id) is { } invertedId && items.Mods.ById(invertedId) is { } invertedMod)
                mods.TryAdd(invertedMod.Id, invertedMod);
        foreach (var m in mods.Values.OrderBy(m => m.Row))
        {
            var modLine = new JsonObject
            {
                ["type"] = "mod",
                ["id"] = m.Id,
                ["name"] = m.Name,
                ["generation"] = m.GenerationType,
                ["domain"] = m.Domain,
                ["level"] = m.Level,
                ["families"] = new JsonArray([.. m.Families.Select(f => JsonValue.Create(f))]),
                ["tags"] = new JsonArray([.. m.Tags.Order(StringComparer.Ordinal).Select(g => JsonValue.Create(g))]),
                ["sources"] = new JsonArray([.. (modSources.GetValueOrDefault(m.Id) ?? []).Order(StringComparer.Ordinal).Select(s => JsonValue.Create(s))]),
                ["legacy"] = legacyMods.Contains(m.Id),
                ["unscalable"] = m.Unscalable,
                ["stats"] = new JsonArray([.. m.Stats.Select((s, i) => (JsonNode)new JsonObject
                {
                    ["id"] = s.Name, ["min"] = m.RangeAt(i).Min, ["max"] = m.RangeAt(i).Max, ["scalable"] = s.Scalable,
                })]),
            };
            if (rolls.InvertedModId(m.Id) is { } inverted) modLine["inverted"] = inverted;
            yield return modLine;
        }
        foreach (var kind in AlternateQuality.All)
        {
            var quality = new JsonObject { ["type"] = "quality", ["id"] = kind.Id, ["name"] = kind.Name };
            if (kind.ItemRow is int row && items.Row(row) is { } currency) quality["item"] = currency.Name;
            if (kind.Rule is { } rule)
            {
                quality["tags"] = new JsonArray([.. rule.Tags.Select(tag => JsonValue.Create(tag))]);
                quality["raises"] = new JsonArray([.. new[] { (rule.Implicit, "implicit"), (rule.Prefix, "prefix"), (rule.Suffix, "suffix"),
                    (rule.OtherExplicit, "explicit"), (rule.Enchant, "enchant") }.Where(r => r.Item1).Select(r => JsonValue.Create(r.Item2))]);
            }
            yield return quality;
        }
        if (passives.Count > 0)
        {
            var tree = new PassiveTree(folder);
            var statNames = new StatCatalog().Names;
            foreach (var (graphId, oils) in passives)
            {
                if (tree.Find(graphId) is not { } node) continue;
                var granted = node.BaseStats.Where(s => s.Key > 0 && s.Key <= statNames.Count).Select(s => (Id: statNames[(int)s.Key - 1], s.Value)).ToList();
                themeStats.AddRange(granted.Select(s => s.Id));
                yield return new JsonObject
                {
                    ["type"] = "passive",
                    ["value"] = graphId,
                    ["name"] = node.Name,
                    ["oils"] = new JsonArray([.. oils.Select(o => JsonValue.Create(o))]),
                    ["stats"] = new JsonArray([.. granted.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["value"] = s.Value })]),
                };
            }
        }
        foreach (var b in baseLines) yield return b;
        foreach (var u in uniqueLines) yield return u;
        var described = new HashSet<StatDescriptions.Description>(ReferenceEqualityComparer.Instance);
        foreach (var stat in mods.Values.SelectMany(m => m.Stats).Select(s => s.Name).Concat(themeStats).Distinct(StringComparer.Ordinal))
            if (descriptions.For(stat) is { } d && described.Add(d))
                yield return new JsonObject
                {
                    ["type"] = "desc",
                    ["stats"] = new JsonArray([.. d.Stats.Select(s => JsonValue.Create(s))]),
                    ["variants"] = new JsonArray([.. d.Variants.Select(v => (JsonNode)new JsonObject
                    {
                        ["when"] = new JsonArray([.. v.Conditions.Select(c => JsonValue.Create(c))]),
                        ["text"] = v.Text,
                        ["handlers"] = new JsonArray([.. v.Handlers.Select(h => (JsonNode)new JsonArray(h.Name, h.Stat))]),
                    })]),
                };
        // A mod gated on a boss in your Presence has a flag stat the client words with no stat description: it wraps
        // the mod's other lines in a ClientStrings text ("While a Pinnacle Atlas Boss is in your Presence, {0}").
        var wrapperKeys = PresenceWrappers.Select(w => w.Key).ToHashSet(StringComparer.Ordinal);
        var wrappers = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var row in ClientTables.TableOrEmpty("ClientStrings"))
            if (row.Text("Id") is { } id && wrapperKeys.Contains(id)) wrappers.TryAdd(id, row.Text("Text"));
        var presenceStats = mods.Values.SelectMany(m => m.Stats).Select(s => s.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (stat, key) in PresenceWrappers)
            if (presenceStats.Contains(stat)
                && wrappers.GetValueOrDefault(key) is { Length: > 0 } wrap)
                yield return new JsonObject
                {
                    ["type"] = "desc",
                    ["stats"] = new JsonArray(JsonValue.Create(stat)),
                    ["variants"] = new JsonArray(),
                    ["wrap"] = wrap,
                };
        foreach (var w in rolls.Words.Where(w => w.List is 1 or 2))
            yield return new JsonObject { ["type"] = "word", ["list"] = w.List, ["key"] = w.Key, ["text"] = w.Text };
    }

    /// <summary>
    /// Adds every mod reachable from a 3.29 crafting system to the catalog, with the source(s) that reference it. Normal
    /// pools keep their own base lines; these sources are global lists the tool filters by name. Zero-weight prefix/suffix
    /// rows no system references are kept as legacy (hidden by default in tools).
    /// </summary>
    static bool IsRoyale(ModCatalog.Mod mod) => mod.Id.Contains("Royale", StringComparison.OrdinalIgnoreCase);

    static void TagSource(Dictionary<string, ModCatalog.Mod> mods,
        Dictionary<string, HashSet<string>> modSources, ModCatalog.Mod mod, string source)
    {
        mods.TryAdd(mod.Id, mod);
        if (!modSources.TryGetValue(mod.Id, out var set))
            modSources[mod.Id] = set = new HashSet<string>(StringComparer.Ordinal);
        set.Add(source);
    }

    static void CollectSystemSources(ItemCatalog items, HashSet<int> itemDomains,
        Dictionary<string, ModCatalog.Mod> mods, Dictionary<string, HashSet<string>> modSources,
        HashSet<string> legacyMods)
    {
        void Tag(ModCatalog.Mod mod, string source, bool legacy = false)
        {
            TagSource(mods, modSources, mod, source);
            if (legacy) legacyMods.Add(mod.Id);
        }

        void TagRow(long row, string source, Func<ModCatalog.Mod, bool>? filter = null, bool allowAnyDomain = false)
        {
            if (row is < 0 or > int.MaxValue) return;
            if (items.Mods.Row((int)row) is not { } mod || IsRoyale(mod)) return;
            if ((!allowAnyDomain && !itemDomains.Contains(mod.Domain)) || (filter is not null && !filter(mod))) return;
            Tag(mod, source);
        }

        void TableRefs(string tableName, string source, Func<string, bool> column, Func<ModCatalog.Mod, bool>? filter = null,
            bool allowAnyDomain = false)
        {
            if (!ClientTables.Has(tableName)) return;
            var table = ClientTables.Table(tableName);
            var columns = table.Columns.Where(column).ToList();
            if (columns.Count == 0) return;
            foreach (var row in table)
                foreach (string name in columns)
                {
                    var value = row.Get(name);
                    if (value is long l) TagRow(l, source, filter, allowAnyDomain);
                    else if (value is int i) TagRow(i, source, filter, allowAnyDomain);
                    else if (value is object[] list)
                        foreach (var entry in list)
                            if (entry is long el) TagRow(el, source, filter, allowAnyDomain);
                            else if (entry is int ei) TagRow(ei, source, filter, allowAnyDomain);
                }
        }

        TableRefs("Essences", "essence",
            c => c.Contains("ModsKey", StringComparison.OrdinalIgnoreCase) && !c.Contains("Monster", StringComparison.OrdinalIgnoreCase));
        TableRefs("DelveCraftingModifiers", "delve", c => c is "AddedModsKeys" or "ForcedAddModsKeys" or "SellPrice_ModsKeys");
        TableRefs("BestiaryFamilies", "beastcraft", c => c == "ModsKeys", m => m.GenerationType is 1 or 2);
        TableRefs("BestiaryRecipes", "beastcraft", c => c == "FlaskMod", m => m.GenerationType is 1 or 2);
        TableRefs("BlightCraftingResults", "enchantment", c => c == "Mod");
        TableRefs("CraftingBenchOptions", "enchantment", c => c == "AddEnchantment");
        TableRefs("CraftingBenchOptions", "bench", c => c == "AddMod");
        TableRefs("InfluenceModUpgrades", "elevated", c => c == "UpgradedMod");
        TableRefs("MapFragmentMods", "map", c => c == "ModsKeys", m => m.Domain == 14, allowAnyDomain: true);
        TableRefs("EclipseMods", "special", c => c == "ModsKey");
        TableRefs("AfflictionEndgameWaveMods", "special", c => c == "ModsKey");
        TableRefs("AfflictionRewardMapMods", "special", c => c == "ModsKey");
        TableRefs("AtlasMods", "special", c => c == "ModsKey", m => m.Domain == 11, allowAnyDomain: true);

        var beastNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "of Farrul", "of Saqawal", "of Fenumus", "of Craiceann" };
        string[] incursionArchitects = ["Guatelitzi", "Topotante", "Xopec", "Matatl", "Tacati", "Citaqualotl", "Puhuarte"];
        foreach (var mod in items.Mods.All)
        {
            if (!itemDomains.Contains(mod.Domain) || IsRoyale(mod)) continue;
            if (mod.Domain == 9) { Tag(mod, "bench"); continue; }
            if (mod.Domain == 16) { Tag(mod, "delve"); continue; }
            if (mod.Domain is 26 or 28) { Tag(mod, "veiled"); continue; }
            if (mod.Domain == 41) { Tag(mod, "special"); continue; }
            if (mod.Domain == 42)
            {
                if (mod.Id.Contains("AspectCrafted", StringComparison.OrdinalIgnoreCase)) Tag(mod, "beastcraft");
                else if (mod.GenerationType == 3 && mod.Id.StartsWith("DeepwaterTattooEnchant", StringComparison.Ordinal)) Tag(mod, "enchantment");
                else Tag(mod, "special");
                continue;
            }
            if (mod.Domain == 1 && mod.GenerationType == 3)
            {
                if (mod.Id.StartsWith("SynthesisImplicit", StringComparison.Ordinal)) { Tag(mod, "synthesis"); continue; }
                if (mod.Id.StartsWith("WeaponEnchantmentHeist", StringComparison.Ordinal)
                    || mod.Id.StartsWith("ArmourEnchantmentHeist", StringComparison.Ordinal)
                    || mod.Id.StartsWith("HarvestAlternate", StringComparison.Ordinal)
                    || mod.Id.StartsWith("TalismanEnchant", StringComparison.Ordinal)
                    || mod.Id.StartsWith("Village", StringComparison.Ordinal))
                { Tag(mod, "enchantment"); continue; }
            }
            if (mod.GenerationType is 1 or 2)
            {
                if (mod.EssenceOnly) Tag(mod, "essence");
                if (mod.Id.Contains("Delve", StringComparison.OrdinalIgnoreCase) || mod.Name is "Subterranean" or "of the Underground")
                    Tag(mod, "delve");
                if (mod.Id.Contains("Recombinator", StringComparison.OrdinalIgnoreCase))
                    Tag(mod, "recombinator");
                if (beastNames.Contains(mod.Name) || mod.Id.Contains("AspectCrafted", StringComparison.OrdinalIgnoreCase))
                    Tag(mod, "beastcraft");
                if (mod.Id.Contains("EnhancedMod", StringComparison.OrdinalIgnoreCase)
                    || incursionArchitects.Any(a => mod.Name.Equals(a + "'s", StringComparison.OrdinalIgnoreCase)
                        || mod.Name.Equals("of " + a, StringComparison.OrdinalIgnoreCase)))
                    Tag(mod, "incursion");
                if (mod.Domain == 1 && (mod.Id.StartsWith("BreachBody", StringComparison.Ordinal)
                    || mod.Id.StartsWith("DeepwaterSword", StringComparison.Ordinal)))
                    Tag(mod, "special");
                if (!mod.SpawnWeights.Any(w => w.Weight > 0) && !modSources.ContainsKey(mod.Id))
                    Tag(mod, "legacy", legacy: true);
            }
            else if (mod.GenerationType is 10 or 19 or 21 or 22)
                Tag(mod, "enchantment");
            else if (mod.GenerationType == 5)
                Tag(mod, "corrupted");
            else if (mod.GenerationType is 28 or 29)
                Tag(mod, "eldritch");
        }
    }

    static void FinalizeModSources(ItemCatalog items, HashSet<int> itemDomains,
        Dictionary<string, ModCatalog.Mod> mods, Dictionary<string, HashSet<string>> modSources)
    {
        void Tag(ModCatalog.Mod mod, string source) => TagSource(mods, modSources, mod, source);

        // What no base's pool and no system above reaches, but the game has: the modifiers of maps, Heist contracts and
        // trinkets, watchstones, Expedition and map relics, Sentinels, Crucible maps and Deepwater charts (what a base
        // does not roll; a tool lists them by source), Graft modifiers, and the Necropolis crafting modifiers.
        foreach (var mod in items.Mods.All)
        {
            if (IsRoyale(mod) || mods.ContainsKey(mod.Id)
                || mod.GenerationType is not (1 or 2 or CorruptedImplicit)) continue;
            string? source = mod.Id.StartsWith("NecropolisCrafting", StringComparison.Ordinal) ? "necropolis"
                : mod.Domain is 5 or 22 or 24 or 25 or 27 or 30 or 33 or 37 or 39 ? "area"
                : mod.Domain == 38 || itemDomains.Contains(mod.Domain) ? "special"
                : null;
            if (source is not null) Tag(mod, source);
        }

        foreach (var mod in mods.Values.ToList())
        {
            if (modSources.ContainsKey(mod.Id)) continue;
            string source = mod.GenerationType switch
            {
                5 => "corrupted",
                28 or 29 => "eldritch",
                10 or 19 or 21 or 22 => "enchantment",
                3 => "implicit",
                _ when mod.Domain == 9 => "bench",
                _ => "normal",
            };
            Tag(mod, source);
        }
    }

    /// <summary>
    /// What a cluster jewel base adds to its line. "enchants": the enchantments a jewel a tool starts has, each with its
    /// mod Id, its values and the range of each value (its first theme, its fewest passives, the size's sockets); a
    /// tool sends them back with "section": "enchant". "cluster": what it can be changed to. "passives" names the mod
    /// whose values are the theme and the count, with the count's range; "sockets" the mod for each socket count;
    /// "themes" each theme a new jewel can have, with the value that names it, its name, what a small passive grants
    /// (the game words it "Added Small Passive Skills grant: …" from the value alone) and the affix pool of a jewel
    /// with that theme, which holds its notables: the base's own "pool" is a jewel's without a theme.
    /// </summary>
    static (JsonArray Enchants, JsonObject Cluster) Cluster(ClusterJewels.Base cluster, Func<ClusterJewels.Theme, int> pool)
    {
        var themes = cluster.Offered.ToList();
        var enchants = new JsonArray();
        foreach (var enchant in cluster.Enchants(themes.FirstOrDefault(), cluster.MinNodes, cluster.DefaultSockets))
        {
            bool passives = enchant.Hash == cluster.Passives.Hash;
            var mod = passives ? cluster.Passives : cluster.Sockets.Values.First(s => s.Hash == enchant.Hash);
            enchants.Add(new JsonObject
            {
                ["id"] = mod.Id,
                ["values"] = new JsonArray([.. enchant.Values.Select(v => JsonValue.Create(v))]),
                ["ranges"] = new JsonArray([.. mod.Stats.Select((s, i) => (JsonNode)(
                    passives && s.Id == ClusterJewels.ThemeStat && themes.Count > 0 ? new JsonArray(themes.Min(t => t.Value), themes.Max(t => t.Value))
                    : passives && s.Id == ClusterJewels.CountStat ? new JsonArray(cluster.MinNodes, cluster.MaxNodes)
                    : new JsonArray(mod.RangeAt(i).Min, mod.RangeAt(i).Max)))]),
            });
        }
        return (enchants, new JsonObject
        {
            ["size"] = cluster.Size,
            ["passives"] = new JsonObject { ["mod"] = cluster.Passives.Id, ["min"] = cluster.MinNodes, ["max"] = cluster.MaxNodes },
            ["sockets"] = new JsonArray([.. cluster.Sockets.OrderBy(s => s.Key).Select(s => (JsonNode)new JsonObject { ["count"] = s.Key, ["mod"] = s.Value.Id })]),
            ["themes"] = new JsonArray([.. themes.Select(theme => (JsonNode)new JsonObject
            {
                ["value"] = theme.Value,
                ["name"] = theme.Name,
                ["tag"] = theme.Tag,
                ["stats"] = new JsonArray([.. theme.Stats.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["value"] = s.Value })]),
                ["pool"] = pool(theme),
            })]),
        });
    }

    static Dictionary<string, string> LoadClassNames(string folder)
    {
        if (!ClientTables.Has("ItemClasses")) return [];
        var d = ClientTables.Table("ItemClasses");
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in d)
            if (r.Text("Id") is { Length: > 0 } id) names.TryAdd(id, r.Text("Name") ?? id);
        return names;
    }

    /// <summary>What a tool sends with /item_give (one JSON object, Agents/docs/dev/item-crafter.md). Unique and
    /// Foulborn are init properties rather than positional parameters to keep the original compiled constructor.</summary>
    public sealed record Spec(string Base, string? Rarity = null, int? ItemLevel = null, int? Quality = null, bool Identified = true,
        IReadOnlyList<string>? States = null, int Fractured = 0, IReadOnlyList<uint>? Name = null, string? Sockets = null,
        IReadOnlyList<SpecMod>? Mods = null)
    {
        /// <summary>Creates an authentic unique instead of a normal item (<see cref="UniqueCatalog.Find"/> name).</summary>
        public string? Unique { get; init; }
        /// <summary>Marks the created unique Foulborn (the unique must have a Foulborn version).</summary>
        public bool? Foulborn { get; init; }
        /// <summary>The AlternateQualityTypes Id of <see cref="Quality"/>; null for ordinary quality.</summary>
        public string? QualityType { get; init; }
        /// <summary>The level, variant and imbued support when <see cref="Base"/> is a gem.</summary>
        public SpecGem? Gem { get; init; }
        /// <summary>Reflecting Mist's multiplier in percent (130-160): the item is the mirrored half the Mist keeps,
        /// each scaled explicit mod at that multiplier and positive unless <see cref="SpecMod.Negative"/>. A rare ring
        /// or amulet that the Mist takes.</summary>
        public int? Reflect { get; init; }
    }

    /// <param name="Variant">The gem's variant (0 the ordinary gem, others transfigured), as the catalog's "gem" lines list it.</param>
    /// <param name="Imbued">The BaseItemTypes Id of the support a skill gem is imbued with.</param>
    public sealed record SpecGem(int Level = 1, int Variant = 0, string? Imbued = null);

    /// <param name="Section">implicit, explicit, enchant, scourge or hidden; the mod's own list when missing.</param>
    public sealed record SpecMod(string Id, string? Section = null, IReadOnlyList<int>? Values = null)
    {
        /// <summary>With <see cref="Spec.Reflect"/>: the mod is the negative one of the Mist's two (its Inverted row,
        /// or its values negated), not the positive one.</summary>
        public bool Negative { get; init; }
    }

    static readonly JsonSerializerOptions SpecJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The item a spec describes, or null with the reason. Mods are taken as given (any mod on any base, values outside
    /// the roll range too): this is a dev tool, as /item_mod is. Missing values are rolled, a rare without a name gets
    /// one, sockets default as for /item ("" for none), and the item level defaults to <paramref name="level"/>.
    /// A cluster jewel whose mods do not say how many passives it adds keeps the enchantments a new one has, since it
    /// is nothing without them.
    /// </summary>
    public static Item? Build(ItemCatalog items, ItemRolls rolls, string json, int level, Random random, out string? error) =>
        Build(items, rolls, null, json, level, random, out error);

    /// <summary>The same build with an existing UniqueCatalog for a spec that names a unique.</summary>
    public static Item? Build(ItemCatalog items, ItemRolls rolls, UniqueCatalog? uniques, string json, int level, Random random, out string? error)
    {
        Spec? spec;
        try { spec = JsonSerializer.Deserialize<Spec>(json, SpecJson); }
        catch (JsonException e) { error = $"not an item: {e.Message}"; return null; }
        if (spec is null || (string.IsNullOrWhiteSpace(spec.Base) && string.IsNullOrWhiteSpace(spec.Unique))) { error = "which base?"; return null; }
        if (spec.Foulborn == true && string.IsNullOrWhiteSpace(spec.Unique)) { error = "foulborn needs a unique"; return null; }
        ItemCatalog.BaseType type;
        Item item;
        List<ItemMod> mods;
        if (!string.IsNullOrWhiteSpace(spec.Unique))
        {
            if (spec.Gem is not null) { error = "gem only applies to a gem base"; return null; }
            if (spec.Rarity is { } uniqueRarityText)
            {
                if (!Enum.TryParse(uniqueRarityText, true, out ItemRarity requestedRarity) || !Enum.IsDefined(requestedRarity))
                { error = $"no rarity {uniqueRarityText}"; return null; }
                if (requestedRarity != ItemRarity.Unique)
                { error = $"\"{spec.Unique}\" is a unique; rarity {uniqueRarityText} does not apply"; return null; }
            }
            uniques ??= new UniqueCatalog(items, "data", rolls);
            var definition = string.IsNullOrWhiteSpace(spec.Base) ? uniques.Find(spec.Unique) : uniques.Find(spec.Unique, spec.Base);
            if (definition is null)
            {
                error = string.IsNullOrWhiteSpace(spec.Base) ? $"No unique \"{spec.Unique}\"" : $"No unique \"{spec.Unique}\" on base \"{spec.Base}\"";
                return null;
            }
            if (spec.Foulborn == true && !MutatedUniqueCatalog.HasFoulborn(definition.Name, items.Mods))
            { error = $"\"{definition.Name}\" has no Foulborn version"; return null; }
            int uniqueLevel = Math.Clamp(spec.ItemLevel ?? definition.ItemLevel, 1, 100);
            int uniqueQuality = Math.Clamp(spec.Quality ?? 0, 0, 100);
            var createdDefinition = definition with { ItemLevel = (byte)uniqueLevel };
            if (uniques.Create(createdDefinition, random, (byte)uniqueQuality) is not { } created || items.ByHash(created.TypeHash) is not { } uniqueType)
            { error = $"{spec.Unique} could not be created"; return null; }
            if (spec.Foulborn == true && spec.Mods is null && MutatedUniqueCatalog.FoulbornSlots(created, definition.Name, items.Mods).Count == 0)
            { error = $"\"{definition.Name}\" has none of the modifiers that its Foulborn ones replace"; return null; }
            type = uniqueType;
            item = created with { Identified = spec.Identified };
            if (spec.Mods is null) mods = [.. item.Mods];
            else if (!TryBuildMods(items, spec.Mods, random, out mods, out error, createdDefinition)) return null;
            item = item with
            {
                Mods = mods,
                FracturedCount = spec.Fractured > 0
                    ? (byte)Math.Clamp(spec.Fractured, 0, mods.Count(m => m.Section == ModSection.Explicit))
                    : item.FracturedCount,
                Foulborn = item.Foulborn || spec.Foulborn == true,
            };
            if (spec.Mods is not null && spec.Sockets is null)
                item = UniqueCatalog.WithUniqueSockets(item, uniqueType, items, random);
        }
        else
        {
            if (items.Find(spec.Base!) is not { } baseType) { error = $"No item type \"{spec.Base}\""; return null; }
            if (items.Gem(baseType) is { } gem)
                return GemCrafting.Build(items, baseType, gem, spec, out error) is { } made ? WithStates(made, spec.States, out error) : null;
            if (spec.Gem is not null) { error = "gem only applies to a gem base"; return null; }
            if (!Craftable(items, baseType)) { error = $"{baseType.Name} is not a craftable item"; return null; }
            type = baseType;
            var rarity = ItemRarity.Normal;
            if (spec.Rarity is { } r && (!Enum.TryParse(r, true, out rarity) || !Enum.IsDefined(rarity))) { error = $"no rarity {r}"; return null; }
            int itemLevel = Math.Clamp(spec.ItemLevel ?? level, 1, 100);
            var (defaultSockets, defaultLinks) = items.DefaultSockets(type, itemLevel, random: random);
            item = ItemCatalog.Create(type, defaultSockets, defaultLinks) with
            {
                ItemLevel = (byte)itemLevel,
                Quality = (byte)Math.Clamp(spec.Quality ?? 0, 0, 100),
                Rarity = rarity,
                Identified = spec.Identified,
            };
            if (!TryBuildMods(items, spec.Mods, random, out mods, out error)) return null;
            if (type.Cluster is { } cluster && !mods.Any(m => m.Hash == cluster.Passives.Hash))
                mods.InsertRange(0, item.Mods.Where(m => m.Section == ModSection.Enchant));
            item = item with
            {
                Mods = mods,
                FracturedCount = (byte)Math.Clamp(spec.Fractured, 0, mods.Count(m => m.Section == ModSection.Explicit)),
                NameWords = rarity != ItemRarity.Rare ? [] : spec.Name is [_, _] name ? name : rolls.RareName(type, random),
            };
        }
        if (!string.IsNullOrWhiteSpace(spec.QualityType))
        {
            if (AlternateQuality.Of(type).FirstOrDefault(k => k.Id.Equals(spec.QualityType, StringComparison.OrdinalIgnoreCase)) is not { } kind)
            { error = $"{type.Name} cannot have the quality type {spec.QualityType}"; return null; }
            // Ixchel's Temptation reaches 200%.
            byte amount = (byte)Math.Clamp(spec.Quality ?? 0, 0, byte.MaxValue);
            item = item with { Quality = amount, AlternateQualityType = amount > 0 ? kind.Row : null };
        }
        if (WithStates(item, spec.States, out error) is not { } stated) return null;
        item = stated;
        if (spec.Sockets is { } layout)
        {
            if (string.IsNullOrWhiteSpace(layout)) item = item with { Sockets = [], Links = null };
            else if (SocketLayout.Parse(layout.Split(' ', StringSplitOptions.RemoveEmptyEntries), out error) is not var (colours, links)
                || SocketLayout.Apply(item, type, colours, links, out error, SocketLayout.CapacityOverride) is not { } socketed) return null;
            else item = socketed;
        }
        // A normal item's "Has # Abyssal Sockets" mod puts those sockets on it, beside the layout it has (given or
        // default).
        if (string.IsNullOrWhiteSpace(spec.Unique)) item = WithAbyssSockets(item, type, items);
        if (spec.Reflect is null)
        {
            if (spec.Mods?.Any(m => m.Negative) == true) { error = "negative needs reflect"; return null; }
        }
        else if (WithReflection(item, spec, spec.Reflect.Value, rolls, out error) is { } reflected) item = reflected;
        else return null;
        error = null;
        return item;
    }

    /// <summary>The item with the abyssal sockets its "Has # Abyssal Sockets" mod gives, as the Hollow Fossil gives
    /// them: the ordinary sockets and links it has stay (the last ones go when they would not fit beside the abyssal
    /// ones), the abyssal ones follow, unlinked. "Cannot have non-abyssal sockets" leaves only the abyssal ones. An
    /// item without the mod, with "Has No Sockets", or on a base that takes no sockets, is returned as it is. The
    /// capacity is the base's, or the dev flag's when set, as for the layout above.</summary>
    static Item WithAbyssSockets(Item item, ItemCatalog.BaseType type, ItemCatalog items)
    {
        var local = ItemModStats.Local(item, items.Mods);
        if (local.GetValueOrDefault(Stat.LocalHasXAbyssSockets) <= 0 || local.ContainsKey(Stat.LocalHasNoSockets))
            return item;
        if (type.Id == AbyssJewels.StygianVise) return AbyssJewels.StygianSockets(item, local);
        int capacity = CurrencyEffects.SocketCapacity(item, type);
        if (capacity == 0) return item;
        if (SocketLayout.CapacityOverride is > 0 and var cap) capacity = Math.Min(cap, SocketLayout.MaximumSockets);
        int wanted = Math.Clamp(local[Stat.LocalHasXAbyssSockets], 0, capacity);
        var ordinary = local.ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets)
            ? []
            : item.Sockets.Where(s => s.Colour != SocketColour.Abyss).Take(Math.Max(0, capacity - wanted)).ToList();
        // The link groups of the ordinary sockets, cut where the sockets end (a layout without links is one socket
        // per group).
        var groups = new List<byte>();
        int left = ordinary.Count;
        foreach (byte group in item.Links ?? [])
        {
            if (left <= 0) break;
            groups.Add((byte)Math.Min(group, left));
            left -= group;
        }
        if (item.Links is null) groups.AddRange(Enumerable.Repeat((byte)1, ordinary.Count));
        groups.AddRange(Enumerable.Repeat((byte)1, wanted));
        return item with
        {
            Sockets = [.. ordinary, .. Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), wanted)],
            Links = groups,
        };
    }

    /// <summary>The item as Reflecting Mist leaves it on the half it keeps (<see cref="ItemRolls.ReflectHalf"/>), the
    /// mods given as the spec lists them: <see cref="SpecMod.Negative"/> says which scaled ones are negative. Refused
    /// when the Mist would refuse the item, or the multiplier is not one it rolls.</summary>
    static Item? WithReflection(Item item, Spec spec, int percent, ItemRolls rolls, out string? error)
    {
        error = null;
        if (percent is < 130 or > 160)
        {
            error = $"reflect is the Mist's multiplier, 130 to 160, not {percent}";
            return null;
        }
        if (rolls.ReflectRefusal(item) is not null)
        {
            error = "Reflecting Mist does not take this item: it needs an identified, modifiable rare ring or amulet "
                + "that is not mirrored, synthesised or influenced, not corrupted unless it can still be modified "
                + "while corrupted, with no veiled mod and no sockets";
            return null;
        }
        var scaled = rolls.ReflectScaled(item);
        var negative = new HashSet<int>();
        for (int i = 0; i < (spec.Mods?.Count ?? 0); i++)
        {
            if (!spec.Mods![i].Negative) continue;
            if (!scaled.Contains(i))
            {
                error = $"mod \"{spec.Mods[i].Id}\" is not scaled by Reflecting Mist, so it cannot be negative";
                return null;
            }
            negative.Add(i);
        }
        return rolls.ReflectHalf(item, percent, scaled.Where(i => !negative.Contains(i)).ToHashSet(), keptHalf: true);
    }

    /// <summary>Maps the template item's mod indexes to the index of the random pool that drew them. Fixed modifiers
    /// are skipped by position (a fixed mod that also occurs in a pool is not drawn) and a trailing radius modifier is
    /// not a draw; corrupted implicits are drawn before the fixed explicit mods.</summary>
    static Dictionary<int, int> DrawnRolls(Item template, IReadOnlyList<UniqueCatalog.RollPool> pools, ItemCatalog items)
    {
        var result = new Dictionary<int, int>();
        if (pools.Count == 0) return result;
        var templateMods = template.Mods;
        var used = new HashSet<int>();
        bool Matches(UniqueCatalog.RollPool pool, ItemMod itemMod)
        {
            if (items.Mods.ByHash(itemMod.Hash) is not { } mod) return false;
            foreach (var option in pool.Options)
            {
                if (option.Mod.Id != mod.Id) continue;
                if (option.Values is { } values)
                {
                    if (itemMod.Values.Count < values.Length) continue;
                    bool equal = true;
                    for (int i = 0; i < values.Length; i++)
                        if (itemMod.Values[i] != values[i]) { equal = false; break; }
                    if (!equal) continue;
                }
                return true;
            }
            return false;
        }
        for (int poolIndex = 0; poolIndex < pools.Count; poolIndex++)
        {
            var pool = pools[poolIndex];
            if (pool.Source != UniqueCatalog.RollSource.CorruptedImplicit) continue;
            int remaining = pool.Count;
            for (int i = 0; i < templateMods.Count && remaining > 0; i++)
            {
                if (templateMods[i].Section != ModSection.Implicit || used.Contains(i) || !Matches(pool, templateMods[i])) continue;
                result[i] = poolIndex;
                used.Add(i);
                remaining--;
            }
        }
        bool radius = templateMods.Count > 0 && !used.Contains(templateMods.Count - 1)
            && items.Mods.ByHash(templateMods[^1].Hash)?.Id == "JewelEffectBaseRadiusUnique__1";
        int tail = radius ? 1 : 0;
        int total = pools.Where(p => p.Source != UniqueCatalog.RollSource.CorruptedImplicit).Sum(p => p.Count);
        int at = templateMods.Count - tail - total;
        if (at < 0) return result;
        for (int poolIndex = 0; poolIndex < pools.Count; poolIndex++)
        {
            var pool = pools[poolIndex];
            if (pool.Source == UniqueCatalog.RollSource.CorruptedImplicit) continue;
            for (int drawn = 0; drawn < pool.Count && at < templateMods.Count - tail; drawn++, at++)
            {
                if (used.Contains(at) || !Matches(pool, templateMods[at])) continue;
                result[at] = poolIndex;
                used.Add(at);
            }
        }
        return result;
    }

    static bool TryBuildMods(ItemCatalog items, IReadOnlyList<SpecMod>? specs, Random random, out List<ItemMod> mods, out string? error,
        UniqueCatalog.Definition? unique = null)
    {
        mods = [];
        error = null;
        foreach (var m in specs ?? [])
        {
            if (items.Mods.ById(m.Id) is not { } mod) { error = $"No mod \"{m.Id}\" in Mods.dat"; return false; }
            var section = unique is null ? mod.DefaultSection : UniqueCatalog.DefaultSectionOf(unique, mod);
            if (m.Section is { } s && !Enum.TryParse(s, true, out section)) { error = $"no mod list {s}"; return false; }
            mods.Add(unique is null
                ? mod.With(section, m.Values ?? [], random)
                : UniqueCatalog.RollOwn(mod, section, m.Values ?? [], random, stat => UniqueCatalog.RollOf(unique, mod, section, stat)));
        }
        return true;
    }

    static Item? WithStates(Item item, IReadOnlyList<string>? states, out string? error)
    {
        error = null;
        foreach (string state in states ?? [])
            if (On(item, state) is { } changed) item = changed;
            else { error = $"no state {state}"; return null; }
        return item;
    }

    /// <summary>The item with a state of /item_state's on (a state named twice stays on), or null for no such state.</summary>
    static Item? On(Item item, string state) => state.ToLowerInvariant() switch
    {
        "corrupted" => item with { Corrupted = true },
        "mirrored" => item with { Mirrored = true },
        "split" => item with { Split = true },
        "synthesised" or "synthesized" => item with { Synthesised = true },
        _ => Influences.FirstOrDefault(i => i.ToString().Equals(state, StringComparison.OrdinalIgnoreCase)) is var i and not ItemInfluence.None
            ? item with { Influences = item.Influences | i } : null,
    };
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;
using System.Text.Json;

public static partial class Game
{
    /// <summary>
    /// A bundle: a set of stats with a name, each with the range it can roll in. It is what "the effect of this thing"
    /// means once the thing is no longer an item, a mod or a buff of its own: Kaom's Roots as a bundle is its lines'
    /// stats, and anything that can carry stats can be given it (EffectKinds "grant"). A bundle is read from the game's
    /// own tables, so a change to the unique or the mod changes the bundle with it.
    ///
    /// Written as JSON, one or more of these together (their stats add up):
    ///   "unique": a unique item's name: its own lines (and its own implicits, when the unique has ones that differ from
    ///             its base type's). "variant" names one of its variants; without it the first is taken.
    ///   "mod":    a Mods Id, or a list of them.
    ///   "stats":  stat name to a number, to [min, max], or to {"from": "roll", "scale": n}: the rolled value of the
    ///             line that gives the bundle (times the scale, 1 unless said), so "Nearby Enemies have -9% to Fire
    ///             Resistance" gives the -9 its own item rolled.
    ///   "template": one of the game's aura and buff templates (a BuffTemplates Id): the stats its buff grants, the
    ///             buff it shows as and its reach. "line" takes the template of the item line that gives the bundle
    ///             (Mods BuffTemplate1): that is how the game's data itself says what "Nearby Enemies have -9% to Fire
    ///             Resistance" gives, to whom and how far (60 cells). A template stat without a number of its own
    ///             takes the line's.
    ///   "shows":  a BuffDefinitions Id: the buff whoever carries the bundle is shown with (a template brings its own).
    ///   "name":   what to call it in logs and keys (otherwise the unique's or the mod's own name).
    /// A stat that describes the item itself (a local stat: "Has no Sockets", an armour piece's own armour) is left out:
    /// there is no item for it to describe. An unscalable number (ModScaling: "Cannot be Knocked Back" is 1 and stays
    /// 1) is given as it is whatever the bundle's effect; only an effect of 0 gives none of it.
    /// </summary>
    public sealed record StatBundle(string Name, (uint Stat, int Min, int Max, double PerOwn, ModCatalog.Mod? Line, int Index)[] Stats, int LeftOut)
    {
        /// <summary>The BuffDefinitions row its carrier is shown with; null for none.</summary>
        public ushort? Shows { get; init; }
        /// <summary>Its own reach in cells, when a template says one (0: none said).</summary>
        public int Radius { get; init; }
        /// <summary>"template": "line": read from the giving line when the rule starts (<see cref="LineBundle"/>).</summary>
        public bool OfLine { get; init; }
        /// <summary>The unique item name this bundle was projected from, if any.</summary>
        public string? SourceUnique { get; init; }
        /// <summary>The mod IDs this bundle was projected from, if any.</summary>
        public string[]? SourceMods { get; init; }
        /// <summary>Whether runtime <c>fx_rules</c> matching this bundle should project onto the carrier (<c>include_rules</c>, default true).</summary>
        public bool IncludeRules { get; init; } = true;

        /// <summary>How a list of live rules shows it.</summary>
        public override string ToString() => $"\"{Name}\" ({Stats.Length} stat(s))";

        /// <summary>The bundle's stats at one roll: <paramref name="roll"/> percent of the way through each range (0 the
        /// lowest, 100 the highest), or <paramref name="own"/> (the giving line's rolled value) times the stat's scale
        /// for a stat that takes it; then <paramref name="effect"/> percent of that. A stat that comes to 0 is dropped.</summary>
        public Dictionary<uint, int> At(double roll, double effect, double own = 0)
        {
            double t = Math.Clamp(roll, 0, 100) / 100, scale = effect / 100;
            var result = new Dictionary<uint, int>();
            foreach (var (stat, min, max, perOwn, line, index) in Stats)
            {
                // Asked now, not when the bundle was read: a mod may have opened the number up since (ModScaling.Override).
                bool unscalable = line is null ? ModScaling.Unscalable(stat) : ModScaling.Unscalable(line, index);
                double part = unscalable ? (scale == 0 ? 0 : 1) : scale;
                long value = (long)Math.Round((perOwn != 0 ? own * perOwn : min + (max - min) * t) * part, MidpointRounding.AwayFromZero);
                if (value != 0) result[stat] = ActorScale.Saturate(result.GetValueOrDefault(stat) + value);
            }
            return result;
        }
    }

    /// <summary>Reads a bundle (see <see cref="StatBundle"/>). Throws FormatException for a name the data does not have.</summary>
    public static StatBundle BundleOf(JsonElement written)
    {
        if (written.ValueKind != JsonValueKind.Object) throw new FormatException("a bundle is an object: \"unique\", \"mod\" or \"stats\"");
        var stats = new List<(uint, int, int, double, ModCatalog.Mod?, int)>();
        string? name = null;
        string? sourceUnique = null;
        var sourceMods = new List<string>();
        int leftOut = 0, radius = 0;
        ushort? shows = null;
        bool ofLine = false;
        bool includeRules = true;
        HashSet<uint>? excluded = null;
        if (written.TryGetProperty("exclude_stats", out var exProp) && exProp.ValueKind == JsonValueKind.Array)
        {
            excluded = [];
            foreach (var item in exProp.EnumerateArray())
                if (item.GetString() is { Length: > 0 } exName && Program.Stats.Key(exName) is uint exKey)
                    excluded.Add(exKey);
        }
        void Mod(string id, UniqueCatalog.Definition? of, bool isImplicit)
        {
            var mod = Program.Items.Mods.ById(id) ?? throw new FormatException($"a bundle names the mod \"{id}\", which Mods does not have");
            sourceMods.Add(id);
            for (int i = 0; i < mod.Stats.Count; i++)
            {
                if (mod.Stats[i].Local) { leftOut++; continue; }
                if (excluded is not null && excluded.Contains(mod.Stats[i].Id)) { leftOut++; continue; }
                // The unique's own range for the stat where it has one, as the item itself would roll.
                var (min, max) = !mod.RangeOverridden(i) && of?.Ranges?.FirstOrDefault(r => r.Mod == mod.Id && r.Stat == i && r.Implicit == isImplicit) is { } own
                    ? (own.Min, own.Max) : mod.RangeAt(i);
                stats.Add((mod.Stats[i].Id, Math.Min(min, max), Math.Max(min, max), 0, mod, i));
            }
        }
        foreach (var part in written.EnumerateObject())
            switch (part.Name)
            {
                case "name": name = part.Value.GetString(); break;
                case "shows":
                {
                    string wanted = part.Value.GetString() ?? "";
                    shows = (ushort)(ClientRowById("BuffDefinitions", wanted)?.Index
                        ?? throw new FormatException($"a bundle shows as the buff \"{wanted}\", which BuffDefinitions does not have"));
                    break;
                }
                case "template" when part.Value.GetString() == "line": ofLine = true; name ??= "the line's own"; break;
                case "template":
                {
                    string wanted = part.Value.GetString() ?? "";
                    var template = ClientRowById("BuffTemplates", wanted)
                        ?? throw new FormatException($"a bundle names the template \"{wanted}\", which BuffTemplates does not have");
                    var read = TemplateBundle(template, null, null);
                    stats.AddRange(read.Stats);
                    (name, shows, radius) = (name ?? read.Name, shows ?? read.Shows, read.Radius);
                    break;
                }
                case "variant": break;
                case "values": break;
                case "exclude_stats": break;
                case "include_rules": includeRules = part.Value.GetBoolean(); break;
                case "buff":
                {
                    string wanted = part.Value.GetString() ?? "";
                    name ??= wanted;
                    if (written.TryGetProperty("values", out var vals) && vals.ValueKind == JsonValueKind.Array)
                    {
                        var def = ClientRowById("BuffDefinitions", wanted)
                            ?? throw new FormatException($"a bundle names the buff \"{wanted}\", which BuffDefinitions does not have");
                        int[] statRows = def.Ints("GrantedStats");
                        if (vals.GetArrayLength() != statRows.Length)
                            throw new FormatException($"the buff \"{wanted}\" has {statRows.Length} stat(s), and {vals.GetArrayLength()} value(s) were given");
                        var statTable = ClientTables.Table("Stats");
                        for (int i = 0; i < statRows.Length; i++)
                        {
                            if (statTable.Row(statRows[i])?.Text("Id") is not { } statName || Program.Stats.Key(statName) is not uint sid) continue;
                            var v = vals[i];
                            if (v.ValueKind == JsonValueKind.Object)
                            {
                                double perOwn = v.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1;
                                stats.Add((sid, 0, 0, perOwn, null, 0));
                            }
                            else if (v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 2)
                                stats.Add((sid, Math.Min(v[0].GetInt32(), v[1].GetInt32()), Math.Max(v[0].GetInt32(), v[1].GetInt32()), 0, null, 0));
                            else if (v.GetInt32() is int fixedVal and not 0)
                                stats.Add((sid, fixedVal, fixedVal, 0, null, 0));
                        }
                        shows ??= (ushort)def.Index;
                    }
                    else
                    {
                        var built = NamedBuffBundleStats(wanted)
                            ?? throw new FormatException($"a bundle names the buff \"{wanted}\" without \"values\" (use \"values\" or a known named buff such as onslaught, adrenaline, unholy_might, tailwind)");
                        foreach (var (sid, val) in built.Stats) stats.Add((sid, val, val, 0, null, 0));
                        shows ??= built.Shows;
                    }
                    break;
                }
                case "unique":
                {
                    string wanted = part.Value.GetString() ?? "";
                    string key = UniqueCatalog.NameKey(wanted);
                    var unique = GameDataCatalog.Uniques.FirstOrDefault(d => UniqueCatalog.NameKey(d.Name).Equals(key, StringComparison.OrdinalIgnoreCase))
                        ?? throw new FormatException($"a bundle names the unique \"{wanted}\", which the unique items do not have");
                    name ??= unique.Name;
                    sourceUnique = unique.Name;
                    IEnumerable<string> mods = unique.Mods;
                    if (unique.Variants is { Length: > 0 } variants)
                    {
                        string? asked = written.TryGetProperty("variant", out var v) ? v.GetString() : null;
                        var variant = asked is null ? variants[0]
                            : variants.FirstOrDefault(x => x.Name.Equals(asked, StringComparison.OrdinalIgnoreCase))
                              ?? throw new FormatException($"\"{unique.Name}\" has no variant \"{asked}\"");
                        var ofVariants = variants.SelectMany(x => x.Mods).ToHashSet(StringComparer.Ordinal);
                        mods = [.. unique.Mods.Where(id => !ofVariants.Contains(id)), .. variant.Mods];
                    }
                    foreach (string id in unique.Implicits ?? []) Mod(id, unique, true);
                    foreach (string id in mods) Mod(id, unique, false);
                    break;
                }
                case "mod" or "mods":
                    foreach (string id in part.Value.ValueKind == JsonValueKind.Array
                        ? part.Value.EnumerateArray().Select(e => e.GetString() ?? "") : [part.Value.GetString() ?? ""])
                    {
                        name ??= id;
                        Mod(id, null, false);
                    }
                    break;
                case "stats":
                    if (part.Value.ValueKind != JsonValueKind.Object) throw new FormatException("a bundle's \"stats\" is stat name to a number or to [min, max]");
                    foreach (var stat in part.Value.EnumerateObject())
                    {
                        uint id = Program.Stats.Key(stat.Name) ?? throw new FormatException($"unknown stat \"{stat.Name}\"");
                        if (stat.Value.ValueKind == JsonValueKind.Object)
                        {
                            // The giving line's own rolled value: {"from": "roll"} with an optional "scale".
                            if (!stat.Value.TryGetProperty("from", out var from) || from.GetString() is not ("roll" or "stat")
                                || stat.Value.EnumerateObject().Any(p => p.Name is not ("from" or "scale")))
                                throw new FormatException($"the stat \"{stat.Name}\" of a bundle takes {{\"from\": \"roll\"}} with an optional \"scale\"");
                            double perOwn = stat.Value.TryGetProperty("scale", out var scaled) ? scaled.GetDouble() : 1;
                            if (perOwn == 0) throw new FormatException($"the stat \"{stat.Name}\" of a bundle has a scale of 0");
                            stats.Add((id, 0, 0, perOwn, null, 0));
                            continue;
                        }
                        var (min, max) = stat.Value.ValueKind == JsonValueKind.Array && stat.Value.GetArrayLength() == 2
                            ? (stat.Value[0].GetInt32(), stat.Value[1].GetInt32())
                            : stat.Value.ValueKind == JsonValueKind.Number ? (stat.Value.GetInt32(), stat.Value.GetInt32())
                            : throw new FormatException($"the stat \"{stat.Name}\" of a bundle needs a number, [min, max] or {{\"from\": \"roll\"}}");
                        stats.Add((id, Math.Min(min, max), Math.Max(min, max), 0, null, 0));
                    }
                    break;
                default: throw new FormatException($"a bundle has no \"{part.Name}\"");
            }
        if (stats.Count == 0 && !ofLine) throw new FormatException("the bundle has no stats to give" + (leftOut > 0 ? $" ({leftOut} describe the item itself)" : ""));
        return new(name ?? "stats", [.. stats], leftOut)
        {
            Shows = shows,
            Radius = radius,
            OfLine = ofLine,
            SourceUnique = sourceUnique,
            SourceMods = sourceMods.Count > 0 ? [.. sourceMods] : null,
            IncludeRules = includeRules,
        };
    }

    /// <summary>Builds a <see cref="StatBundle"/> directly from a unique item's name (e.g. "Kaom's Roots") with optional variant, exclusions, and buff icon.</summary>
    public static StatBundle UniqueBundleOf(string uniqueName, string? variant = null,
        IReadOnlyCollection<string>? excludeStats = null, string? shows = null) =>
        UniqueBundleOf(uniqueName, variant, excludeStats, shows, includeRules: true);

    /// <summary>Builds a <see cref="StatBundle"/> directly from a unique item's name with explicit rule projection toggle.</summary>
    public static StatBundle UniqueBundleOf(string uniqueName, string? variant,
        IReadOnlyCollection<string>? excludeStats, string? shows, bool includeRules)
    {
        var obj = new System.Text.Json.Nodes.JsonObject
        {
            ["unique"] = uniqueName,
        };
        if (!string.IsNullOrWhiteSpace(variant)) obj["variant"] = variant;
        if (!string.IsNullOrWhiteSpace(shows)) obj["shows"] = shows;
        if (!includeRules) obj["include_rules"] = false;
        if (excludeStats is { Count: > 0 })
        {
            var arr = new System.Text.Json.Nodes.JsonArray();
            foreach (var s in excludeStats) arr.Add(s);
            obj["exclude_stats"] = arr;
        }
        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return BundleOf(doc.RootElement);
    }

    /// <summary>Builds a <see cref="StatBundle"/> from one or more <c>Mods</c> IDs and optional explicit stats.</summary>
    public static StatBundle ModBundleOf(IEnumerable<string> modIds, IReadOnlyDictionary<string, int>? extraStats = null,
        IReadOnlyCollection<string>? excludeStats = null, string? shows = null, string? name = null) =>
        ModBundleOf(modIds, extraStats, excludeStats, shows, name, includeRules: true);

    /// <summary>Builds a <see cref="StatBundle"/> from one or more <c>Mods</c> IDs with explicit rule projection toggle.</summary>
    public static StatBundle ModBundleOf(IEnumerable<string> modIds, IReadOnlyDictionary<string, int>? extraStats,
        IReadOnlyCollection<string>? excludeStats, string? shows, string? name, bool includeRules)
    {
        var obj = new System.Text.Json.Nodes.JsonObject();
        var modArr = new System.Text.Json.Nodes.JsonArray();
        foreach (var id in modIds) modArr.Add(id);
        if (modArr.Count > 0) obj["mod"] = modArr;
        if (extraStats is { Count: > 0 })
        {
            var statsObj = new System.Text.Json.Nodes.JsonObject();
            foreach (var (k, v) in extraStats) statsObj[k] = v;
            obj["stats"] = statsObj;
        }
        if (!string.IsNullOrWhiteSpace(shows)) obj["shows"] = shows;
        if (!string.IsNullOrWhiteSpace(name)) obj["name"] = name;
        if (!includeRules) obj["include_rules"] = false;
        if (excludeStats is { Count: > 0 })
        {
            var arr = new System.Text.Json.Nodes.JsonArray();
            foreach (var s in excludeStats) arr.Add(s);
            obj["exclude_stats"] = arr;
        }
        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return BundleOf(doc.RootElement);
    }

    /// <summary>Resolves enabled <c>fx_rules</c> whose sources match <paramref name="bundle"/> (<c>stat</c>, <c>unique</c>, or <c>mod</c>), deduplicated by rule id.</summary>
    public static IReadOnlyList<GameDataStore.FxRuleRow> ResolveBundleRules(StatBundle bundle) =>
        ResolveBundleRules(bundle, null);

    /// <summary>Resolves enabled <c>fx_rules</c> for <paramref name="league"/> whose sources match <paramref name="bundle"/>.</summary>
    public static IReadOnlyList<GameDataStore.FxRuleRow> ResolveBundleRules(StatBundle bundle, LeagueRuntime? league)
    {
        if (!bundle.IncludeRules) return [];
        var raw = EffectRules.RawRulesFor(league);
        if (raw.Count == 0) return [];

        HashSet<string>? statNames = null;
        if (bundle.Stats.Length > 0)
        {
            statNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (statId, _, _, _, _, _) in bundle.Stats)
                if (Program.Stats.Name(statId) is { Length: > 0 } statName)
                    statNames.Add(statName);
        }
        string? uniqueName = bundle.SourceUnique;
        string? uniqueKey = uniqueName is { Length: > 0 } ? UniqueCatalog.NameKey(uniqueName) : null;
        HashSet<string>? modIds = bundle.SourceMods is { Length: > 0 }
            ? new HashSet<string>(bundle.SourceMods, StringComparer.OrdinalIgnoreCase)
            : null;

        if ((statNames is null || statNames.Count == 0) && uniqueName is null && modIds is null) return [];

        var claimed = EffectRules.FastFor(league).ClaimedRuleIds;
        var matched = new List<GameDataStore.FxRuleRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in raw)
        {
            if (row.Status == "not built" || seen.Contains(row.Id) || claimed.Contains(row.Id) || FxRules.IsMonsterRuleRow(row)) continue;
            bool hit = false;
            foreach (var (kind, key) in row.Sources)
            {
                if (kind == "stat" && statNames is not null && statNames.Contains(key)) { hit = true; break; }
                if (kind == "unique" && uniqueName is not null && (key.Equals(uniqueName, StringComparison.OrdinalIgnoreCase) || UniqueCatalog.NameKey(key).Equals(uniqueKey, StringComparison.OrdinalIgnoreCase))) { hit = true; break; }
                if (kind == "mod" && modIds is not null && modIds.Contains(key)) { hit = true; break; }
            }
            if (hit)
            {
                seen.Add(row.Id);
                matched.Add(row);
            }
        }
        return matched;
    }

    static ClientRow? ClientRowById(string table, string id)
    {
        foreach (var row in ClientTables.Table(table))
            if (row.Text("Id") == id) return row;
        return null;
    }

    static ((uint Stat, int Value)[] Stats, ushort? Shows)? NamedBuffBundleStats(string buff)
    {
        ushort? RowOf(string id) => ClientRowById("BuffDefinitions", id) is { } r ? (ushort)r.Index : null;
        return buff.ToLowerInvariant() switch
        {
            "onslaught" => ([(Stat.AttackSpeedPlusPct, 20), (Stat.BaseCastSpeedPlusPct, 20), (Stat.BaseMovementVelocityPlusPct, 20)], RowOf("onslaught")),
            "unholy_might" => ([(Stat.PhysicalDamagePctToConvertToChaos, 100), (Stat.WitheredOnHitFor2SecondsPctChance, 25), (Stat.HasUnholyMight, 1)], RowOf("unholy_might")),
            "adrenaline" => ([(Stat.DamagePlusPct, 100), (Stat.AttackSpeedPlusPct, 25), (Stat.BaseCastSpeedPlusPct, 25), (Stat.BaseMovementVelocityPlusPct, 25), (Stat.BaseAdditionalPhysicalDamageReductionPct, 10), (Stat.HasAdrenaline, 1)], RowOf("adrenaline")),
            "tailwind" => ([(Stat.ActionSpeedMinusPct, -8), (Stat.HasTailwind, 1)], RowOf("tailwind")),
            _ => null,
        };
    }

    // One of the game's templates as a bundle: its buff's granted stats, each with the template's own number, or the
    // line's rolled number for that stat when the template leaves it to the line (0), or the giving line's own roll.
    static StatBundle TemplateBundle(ClientRow template, ModCatalog.Mod? line, IReadOnlyList<int>? rolled)
    {
        string id = template.Text("Id") ?? "";
        var definition = ClientTables.Table("BuffDefinitions").Row((int)template.Long("BuffDefinitionsKey"))
            ?? throw new FormatException($"the template \"{id}\" names no buff");
        int[] granted = definition.Ints("GrantedStats"), values = template.Ints("Buff_StatValues");
        var names = ClientTables.Table("Stats");
        var stats = new List<(uint, int, int, double, ModCatalog.Mod?, int)>();
        for (int i = 0; i < granted.Length; i++)
        {
            if (names.Row(granted[i])?.Text("Id") is not { } stat || Program.Stats.Key(stat) is not uint key) continue;
            int value = i < values.Length ? values[i] : 0;
            int at = -1;
            if (line is not null)
                for (int n = 0; n < line.Stats.Count; n++)
                    if (line.Stats[n].Id == key) { at = n; break; }
            if (value == 0 && at >= 0 && rolled is not null && at < rolled.Count) value = rolled[at];
            // No number anywhere: the giving line's own roll.
            stats.Add(value != 0 ? (key, value, value, 0, at >= 0 ? line : null, Math.Max(0, at)) : (key, 0, 0, 1, null, 0));
        }
        return new(id, [.. stats], 0) { Shows = (ushort)definition.Index, Radius = template.Int("AuraRadius") };
    }

    /// <summary>The bundle of a worn line's own template ("template": "line"): the line of <paramref name="item"/> that
    /// has <paramref name="stat"/> and a template. Null when the item has no such line.</summary>
    public static StatBundle? LineBundle(Item item, uint stat, ModCatalog mods)
    {
        var templates = ClientTables.Table("BuffTemplates");
        foreach (var mod in item.Mods)
            if (mods.ByHash(mod.Hash) is { BuffTemplate: int row } line && line.Stats.Any(s => s.Id == stat)
                && templates.Row(row) is { } template)
                return TemplateBundle(template, line, mod.Values);
        return null;
    }
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string AreaCarrier = "area";
    public const string PassiveCarrier = "passive";
    public const string BuffCarrier = "buff";

    static void EnsureGiverCarriers()
    {
        EffectRules.RegisterCarrier(AreaCarrier);
        EffectRules.RegisterCarrier(PassiveCarrier);
        EffectRules.RegisterCarrier(BuffCarrier);
    }

    // ---- PassiveSkills lookup (for kind = 'passive') -----------------------------------------------------------------

    sealed record PassiveMapCache(Dictionary<string, string> ByKey, Dictionary<ushort, string> ByGraphId);
    static readonly PassiveMapCache EmptyPassiveMaps = new(new(StringComparer.OrdinalIgnoreCase), []);
    static readonly RuleTable<IReadOnlyList<ClientRow>, PassiveMapCache> PassiveMapCacheTable = new();

    static PassiveMapCache PassiveMaps() =>
        !ClientTables.Has("PassiveSkills") ? EmptyPassiveMaps
        : PassiveMapCacheTable.GetValue(ClientTables.Table("PassiveSkills"), static rows =>
        {
            var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byGraphId = new Dictionary<ushort, string>();
            foreach (var row in rows)
            {
                string? id = row.Text("Id");
                if (string.IsNullOrEmpty(id)) continue;
                int graphId = row.Int("PassiveSkillGraphId");
                byKey[id] = id;
                if (graphId is > 0 and <= ushort.MaxValue)
                {
                    byGraphId[(ushort)graphId] = id;
                    byKey[graphId.ToString(System.Globalization.CultureInfo.InvariantCulture)] = id;
                }
            }
            return new PassiveMapCache(byKey, byGraphId);
        });

    /// <summary>Resolves a passive source key (PassiveSkills Id or numeric PassiveSkillGraphId) to its canonical Id,
    /// or null if unknown.</summary>
    public static string? ResolvePassiveSourceKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return PassiveMaps().ByKey.TryGetValue(key.Trim(), out string? id) ? id : null;
    }

    // ---- BuffDefinitions lookup (for kind = 'buff') ------------------------------------------------------------------

    sealed record BuffMapCache(HashSet<string> KnownIds, Dictionary<ushort, string> ByRow, Dictionary<string, ushort> ById);
    static readonly BuffMapCache BaseBuffMaps = new(
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "onslaught", "phasing", "arcane_surge", "fortify" },
        [],
        new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase));
    static readonly RuleTable<IReadOnlyList<ClientRow>, BuffMapCache> BuffMapCacheTable = new();

    static BuffMapCache BuffMaps() =>
        !ClientTables.Has("BuffDefinitions") ? BaseBuffMaps
        : BuffMapCacheTable.GetValue(ClientTables.Table("BuffDefinitions"), static rows =>
        {
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "onslaught", "phasing", "arcane_surge", "fortify",
            };
            var byRow = new Dictionary<ushort, string>();
            var byId = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                string? id = row.Text("Id");
                if (string.IsNullOrEmpty(id)) continue;
                known.Add(id);
                if (row.Index is >= 0 and <= ushort.MaxValue)
                {
                    byRow[(ushort)row.Index] = id;
                    byId.TryAdd(id, (ushort)row.Index);
                }
            }
            return new BuffMapCache(known, byRow, byId);
        });

    /// <summary>Eagerly builds the passive and buff lookup maps from <c>ClientTables</c> inside <c>LoadData</c>.</summary>
    internal static void LoadGiversData()
    {
        _ = PassiveMaps();
        _ = BuffMaps();
    }

    public static bool IsKnownBuffId(string key) =>
        !string.IsNullOrWhiteSpace(key) && BuffMaps().KnownIds.Contains(key.Trim());

    // ---- Gathering extra carrier sources for EffectRules.Configure ---------------------------------------------------

    static List<EffectRules.Source>? AppendExtraRuleSources(Player player, IReadOnlyList<EffectRules.Source> baseSources, List<EffectRules.Source>? existing)
    {
        var all = existing;
        int areaLevel = ServerLevels.AreaLevel(player.Layout.Id);

        // 1. Area carrier: map mods, scarabs, fragments, and Atlas passives (MapModsOf + KeptAreaStats).
        if (EffectRules.HasCarrierRules(player, AreaCarrier))
        {
            var mods = MapModsOf(player);
            if (mods is not null)
            {
                int Get(uint key) => mods.Get(key);
                if (EffectRules.CarrierRuleFor(player, AreaCarrier, Get))
                {
                    var data = new Dictionary<string, double>
                    {
                        ["area_level"] = areaLevel,
                        ["quality"] = mods.Quality,
                        ["explicit_mods"] = mods.ExplicitMods.Count,
                    };
                    (all ??= [.. baseSources]).Add(new(AreaCarrier, ("area", mods), Get, data, mods, "area modifiers"));
                }
            }
            else if (player.Instance?.KeptAreaStats is { Count: > 0 } kept)
            {
                var byId = new Dictionary<uint, int>();
                foreach (var (key, value) in kept)
                    if (key >= 1 && key <= Stats.Names.Count) byId[key] = byId.GetValueOrDefault(key) + value;
                int Get(uint key) => byId.GetValueOrDefault(key);
                if (EffectRules.CarrierRuleFor(player, AreaCarrier, Get))
                {
                    var data = new Dictionary<string, double> { ["area_level"] = areaLevel };
                    (all ??= [.. baseSources]).Add(new(AreaCarrier, ("area-kept", kept), Get, data, kept, "area stats"));
                }
            }
        }

        // 2. Passive carrier: only materialize Sources for passives that actually match a rule (eliminating ~120
        // Source objects and boxed keys on every stat flip when only a few passives have carrier rules).
        if (EffectRules.HasCarrierRules(player, PassiveCarrier))
        {
            var (_, byGraphId) = PassiveMaps();
            var passiveFilter = EffectRules.SourceKeyFilterFor(player, PassiveCarrier);
            var c = player.Character;
            HashSet<ushort>? seen = null;
            void AddNode(ushort graphId)
            {
                if (!byGraphId.TryGetValue(graphId, out string? id)) return;
                if (passiveFilter is not null && !passiveFilter.Contains(id)) return;
                if (!(seen ??= []).Add(graphId)) return;
                (all ??= [.. baseSources]).Add(new(PassiveCarrier, ("passive", graphId), _ => 0, NoSourceData, id, $"passive {id}") { Name = id });
            }
            foreach (ushort id in c.Passives) AddNode(id);
            foreach (ushort id in c.MainAscendancy.Allocated) AddNode(id);
            foreach (ushort id in c.DescendancyNodes) AddNode(id);
            foreach (ushort id in AnointPassives.GrantedFor(player)) AddNode(id);
            foreach (ushort id in ForbiddenPassives.GrantedArrayFor(player)) AddNode(id);
            foreach (ushort id in AllocatedClusterNotableGraphIds(player)) AddNode(id);
        }

        // 3. Buff carrier: active timed buffs, core player buffs (onslaught, phasing, arcane_surge, fortify), and AreaBuffs.
        if (EffectRules.HasCarrierRules(player, BuffCarrier))
        {
            double now = AreaTime(player);
            var buffFilter = EffectRules.SourceKeyFilterFor(player, BuffCarrier);
            HashSet<string>? seen = null;
            void AddBuff(string id, Func<uint, int> get, IReadOnlyDictionary<string, double> data)
            {
                if (buffFilter is not null && !buffFilter.Contains(id)) return;
                if (!(seen ??= new(StringComparer.OrdinalIgnoreCase)).Add(id)) return;
                (all ??= [.. baseSources]).Add(new(BuffCarrier, ("buff", id), get, data, id, $"buff {id}") { Name = id });
            }

            foreach (var (id, stats, effect, remaining) in ActiveTimedBuffs(player, now))
            {
                if (buffFilter is not null && !buffFilter.Contains(id)) continue;
                var map = new Dictionary<uint, int>(stats.Length);
                foreach (var (key, value) in stats)
                {
                    int scaled = effect == 1 ? value
                        : (int)Math.Round(value * (ModScaling.Unscalable(key) ? (effect == 0 ? 0 : 1) : effect), MidpointRounding.AwayFromZero);
                    if (scaled != 0) map[key] = ActorScale.Saturate((long)map.GetValueOrDefault(key) + scaled);
                }
                AddBuff(id, k => map.GetValueOrDefault(k), new Dictionary<string, double> { ["effect"] = effect * 100, ["remaining"] = remaining });
            }
            if ((buffFilter is null || buffFilter.Contains("onslaught")) && HasOnslaught(player))
                AddBuff("onslaught", _ => 0, NoSourceData);
            if ((buffFilter is null || buffFilter.Contains("phasing")) && player.IsPhasingAt(now))
                AddBuff("phasing", _ => 0, NoSourceData);
            if ((buffFilter is null || buffFilter.Contains("arcane_surge")) && ArcaneSurgeActive(player, now))
                AddBuff("arcane_surge", _ => 0, NoSourceData);
            if (buffFilter is null || buffFilter.Contains("fortify"))
            {
                var fort = FortificationOf(player);
                fort.Read(now);
                if (fort.Value.Uncapped is long stacks and > 0)
                    AddBuff("fortify", _ => 0, new Dictionary<string, double> { ["stacks"] = stacks });
            }

            var byRow = BuffMaps().ByRow;
            var activeRows = new HashSet<ushort>();
            player.Area.Buffs.CopyActiveRows(player.Id, activeRows);
            foreach (ushort row in activeRows)
                if (byRow.TryGetValue(row, out string? id)) AddBuff(id, _ => 0, NoSourceData);
        }
        return all;
    }
}

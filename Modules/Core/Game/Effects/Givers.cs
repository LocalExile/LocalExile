using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string AreaCarrier = "area";
    public const string PassiveCarrier = "passive";
    public const string BuffCarrier = "buff";
    public const string CurrencyCarrier = "currency";

    static void EnsureGiverCarriers()
    {
        EffectRules.RegisterCarrier(AreaCarrier);
        EffectRules.RegisterCarrier(PassiveCarrier);
        EffectRules.RegisterCarrier(BuffCarrier);
        EffectRules.RegisterCarrier(CurrencyCarrier);
    }

    // ---- PassiveSkills lookup (for kind = 'passive') -----------------------------------------------------------------

    static (Dictionary<string, string> ByKey, Dictionary<ushort, string> ByGraphId)? _passiveMaps;

    static (Dictionary<string, string> ByKey, Dictionary<ushort, string> ByGraphId) PassiveMaps()
    {
        if (_passiveMaps is { } cached) return cached;
        var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byGraphId = new Dictionary<ushort, string>();
        if (ClientTables.Has("PassiveSkills"))
        {
            foreach (var row in ClientTables.Table("PassiveSkills"))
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
        }
        var built = (byKey, byGraphId);
        _passiveMaps = built;
        return built;
    }

    /// <summary>Resolves a passive source key (PassiveSkills Id or numeric PassiveSkillGraphId) to its canonical Id,
    /// or null if unknown.</summary>
    public static string? ResolvePassiveSourceKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return PassiveMaps().ByKey.TryGetValue(key.Trim(), out string? id) ? id : null;
    }

    // ---- BuffDefinitions lookup (for kind = 'buff') ------------------------------------------------------------------

    static (HashSet<string> KnownIds, Dictionary<ushort, string> ByRow)? _buffMaps;

    static (HashSet<string> KnownIds, Dictionary<ushort, string> ByRow) BuffMaps()
    {
        if (_buffMaps is { } cached) return cached;
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "onslaught", "phasing", "arcane_surge", "fortify",
        };
        var byRow = new Dictionary<ushort, string>();
        if (ClientTables.Has("BuffDefinitions"))
        {
            foreach (var row in ClientTables.Table("BuffDefinitions"))
            {
                string? id = row.Text("Id");
                if (string.IsNullOrEmpty(id)) continue;
                known.Add(id);
                if (row.Index is >= 0 and <= ushort.MaxValue) byRow[(ushort)row.Index] = id;
            }
        }
        var built = (known, byRow);
        _buffMaps = built;
        return built;
    }

    public static bool IsKnownBuffId(string key) =>
        !string.IsNullOrWhiteSpace(key) && BuffMaps().KnownIds.Contains(key.Trim());

    // ---- Currency matching (for kind = 'currency') -------------------------------------------------------------------

    public static bool MatchesCurrency(ItemUseEvent used, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return false;
        if (!string.IsNullOrEmpty(used.UsedCurrency)
            && used.UsedCurrency.Equals(expected, StringComparison.OrdinalIgnoreCase))
            return true;
        if (used.UsedItem is { } item && Program.Items.ByHash(item.TypeHash) is { } baseType)
        {
            if (baseType.Name.Equals(expected, StringComparison.OrdinalIgnoreCase)
                || baseType.Id.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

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

        // 2. Passive carrier: all allocated tree, ascendancy, descendancy, anointed, and cluster notable passives.
        if (EffectRules.HasCarrierRules(player, PassiveCarrier))
        {
            var (_, byGraphId) = PassiveMaps();
            var c = player.Character;
            var seen = new HashSet<ushort>();
            void AddNode(ushort graphId)
            {
                if (!seen.Add(graphId) || !byGraphId.TryGetValue(graphId, out string? id)) return;
                (all ??= [.. baseSources]).Add(new(PassiveCarrier, ("passive", graphId), _ => 0, NoSourceData, id, $"passive {id}") { Name = id });
            }
            foreach (ushort id in c.Passives) AddNode(id);
            foreach (ushort id in c.MainAscendancy.Allocated) AddNode(id);
            foreach (ushort id in c.DescendancyNodes) AddNode(id);
            foreach (ushort id in AnointPassives.GrantedFor(player)) AddNode(id);
            foreach (ushort id in AllocatedClusterNotableGraphIds(player)) AddNode(id);
        }

        // 3. Buff carrier: active timed buffs, core player buffs (onslaught, phasing, arcane_surge, fortify), and AreaBuffs.
        if (EffectRules.HasCarrierRules(player, BuffCarrier))
        {
            double now = AreaTime(player);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddBuff(string id, Func<uint, int> get, IReadOnlyDictionary<string, double> data)
            {
                if (!seen.Add(id)) return;
                (all ??= [.. baseSources]).Add(new(BuffCarrier, ("buff", id), get, data, id, $"buff {id}") { Name = id });
            }

            foreach (var (id, stats, effect, remaining) in ActiveTimedBuffs(player, now))
            {
                var map = stats.ToDictionary(s => s.Key, s => s.Value);
                AddBuff(id, k => map.GetValueOrDefault(k), new Dictionary<string, double> { ["effect"] = effect * 100, ["remaining"] = remaining });
            }
            if (KillOnslaughtOf(player).Until > now || player.UtilityFlaskEffects.ShowsOnslaught)
                AddBuff("onslaught", _ => 0, NoSourceData);
            if (player.Phasing || now < player.PhasingUntil || player.Reservations.CatPhasing)
                AddBuff("phasing", _ => 0, NoSourceData);
            if (player.SupportGems.ArcaneSurgeActiveAt(now))
                AddBuff("arcane_surge", _ => 0, NoSourceData);
            var fort = FortificationOf(player);
            fort.Read(now);
            if (fort.Value.Uncapped is long stacks and > 0)
                AddBuff("fortify", _ => 0, new Dictionary<string, double> { ["stacks"] = stacks });

            var (_, byRow) = BuffMaps();
            foreach (ushort row in player.Area.Buffs.ActiveRows(player.Id))
                if (byRow.TryGetValue(row, out string? id)) AddBuff(id, _ => 0, NoSourceData);
        }
        return all;
    }
}

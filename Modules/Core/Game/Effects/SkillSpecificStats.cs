using GameServer.Core;

public static partial class Game
{
    // Skill-specific stats (fx_skill_stats): a character stat that acts as a general stat for one skill ("40% increased
    // Fireball Damage"). Where a skill's own stats are assembled (GemSupports.Rules and PassiveGrantedSkills.Rules) the
    // character's value is added to the skill's own stat so any downstream consumer reads it uniformly.
    sealed record SkillStatTable(object Rows, object ClientKey, StatCatalog? Stats, Dictionary<int, (uint Stat, uint Gives, double Scale)[]> ByEffect);
    static readonly SkillStatTable EmptySkillStats = new(new object(), new object(), null, []);
    static SkillStatTable _skillStats = EmptySkillStats;
    static readonly RuleTable<LeagueRuntime, SkillStatTable> _leagueSkillStats = new();

    /// <summary>Warms the <c>fx_skill_stats</c> cache during module load and logs the resolved count once.</summary>
    internal static void LoadSkillSpecificStatsData() => BuildSkillStats(league: null, logSummary: true);

    static Dictionary<int, (uint Stat, uint Gives, double Scale)[]> SkillStatsByEffect(LeagueRuntime? league) =>
        BuildSkillStats(league, logSummary: false);

    static Dictionary<int, (uint Stat, uint Gives, double Scale)[]> BuildSkillStats(LeagueRuntime? league, bool logSummary)
    {
        var rows = GameData.FxSkillStatsFor(league);
        var stats = Program.Stats;
        if (rows.Count == 0 || stats is null || stats.Names.Count == 0 || !ClientTables.Has("GrantedEffects") || !ClientTables.Has("ActiveSkills"))
            return EmptySkillStats.ByEffect;
        var clientKey = ClientTables.CacheKey;
        bool perLeague = GameData.HasFxOverlays && league is not null;
        var cached = perLeague && _leagueSkillStats.TryGetValue(league!, out var lCached) ? lCached : Volatile.Read(ref _skillStats);
        if (ReferenceEquals(cached.Rows, rows) && ReferenceEquals(cached.ClientKey, clientKey) && ReferenceEquals(cached.Stats, stats))
            return cached.ByEffect;

        var active = ClientTables.Table("ActiveSkills");
        var granted = ClientTables.Table("GrantedEffects");
        int[] transfigure = [.. active.Select(r => r.IntOrNull("TransfigureBase") ?? -1)];
        string[] activeIds = [.. active.Select(r => (r.Text("Id") ?? "").ToLowerInvariant())];

        var byActiveId = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var byRegular = new Dictionary<int, List<int>>();

        static void AddEffect(Dictionary<string, List<int>> dict, string? name, int effectRow)
        {
            if (name is not { Length: > 0 }) return;
            if (!dict.TryGetValue(name, out var list)) dict[name] = list = [];
            if (!list.Contains(effectRow)) list.Add(effectRow);
        }

        foreach (var effect in granted)
        {
            AddEffect(byName, SnakeCaseSkillName(effect.Text("Id") ?? ""), effect.Index);
            if (effect.IntOrNull("RegularVariant") is int regular && regular >= 0)
            {
                if (!byRegular.TryGetValue(regular, out var variants)) byRegular[regular] = variants = [];
                if (!variants.Contains(effect.Index)) variants.Add(effect.Index);
            }
            if (effect.IntOrNull("ActiveSkill") is int key && key >= 0 && key < activeIds.Length)
            {
                string activeId = activeIds[key];
                AddEffect(byActiveId, activeId, effect.Index);
                AddEffect(byName, activeId, effect.Index);

                // Match Vaal and Transfigured variants under their canonical base active skill name.
                if (transfigure[key] is int baseIdx && baseIdx >= 0 && baseIdx < activeIds.Length)
                    AddEffect(byName, activeIds[baseIdx], effect.Index);
                if (activeId.StartsWith("vaal_", StringComparison.Ordinal))
                    AddEffect(byName, activeId[5..], effect.Index);
            }
        }

        var statsTable = ClientTables.TableOrNull("Stats");
        bool hasBelongs = statsTable?.HasColumn("BelongsActiveSkillsKey") == true;
        var byEffect = new Dictionary<int, List<(uint, uint, double)>>();
        var matchedEffects = new HashSet<int>();
        int valid = 0, unknown = 0;

        foreach (var row in rows)
        {
            if (!double.IsFinite(row.Scale) || stats.Key(row.Stat) is not uint stat || stats.Key(row.Gives) is not uint gives)
            {
                unknown++;
                continue;
            }

            matchedEffects.Clear();
            bool nativeFamily = false;
            if (hasBelongs && stat is >= 1 and <= int.MaxValue && statsTable!.Row((int)(stat - 1)) is { } statRow)
            {
                foreach (string activeId in statRow.Texts("BelongsActiveSkillsKey"))
                    if (byActiveId.TryGetValue(activeId, out var belongsEffects))
                    {
                        nativeFamily |= activeId.Equals(row.Skill, StringComparison.OrdinalIgnoreCase);
                        foreach (int e in belongsEffects) matchedEffects.Add(e);
                    }
            }
            // The client lists eligible variants individually. A shared name alone would also grant
            // Fire Trap and Glacial Hammer modifiers to Vaal skills that omit those inputs.
            if (!nativeFamily && byName.TryGetValue(row.Skill, out var namedEffects))
                foreach (int e in namedEffects) matchedEffects.Add(e);

            if (matchedEffects.Count == 0)
            {
                unknown++;
                continue;
            }

            if (!nativeFamily && byRegular.Count > 0)
            {
                int[] seeds = [.. matchedEffects];
                foreach (int seed in seeds)
                    if (byRegular.TryGetValue(seed, out var regularVariants))
                        foreach (int variant in regularVariants) matchedEffects.Add(variant);
            }

            valid++;
            foreach (int effect in matchedEffects)
            {
                // CasterCurseEffect already adds the caster's named modifier on application, including for
                // curses without a gem. Folding it into the gem's generic curse effect would count it twice.
                if (gives == Stat.CurseEffectPlusPct && row.Scale == 1 && granted.Row(effect)?.Text("Id") is { } id)
                {
                    string family = ItemEffectRules.MarkFamily(id) ?? CurseCatalog.Family(id);
                    if (CurseCatalog.All.ContainsKey(family) && stat == NamedCurseEffect(family)) continue;
                }
                if (!byEffect.TryGetValue(effect, out var list)) byEffect[effect] = list = [];
                list.Add((stat, gives, row.Scale));
            }
        }

        if (logSummary && rows.Count > 0)
            Console.WriteLine($"[rules] {valid} skill-specific stat(s) for {byEffect.Count} skill(s) from the fx tables"
                + (unknown > 0 ? $"; {unknown} left out (unknown stat or skill)" : ""));

        var worked = new SkillStatTable(rows, clientKey, stats, byEffect.ToDictionary(p => p.Key, p => p.Value.ToArray()));
        if (perLeague) _leagueSkillStats.AddOrUpdate(league!, worked);
        else Volatile.Write(ref _skillStats, worked);
        return worked.ByEffect;
    }

    static string SnakeCaseSkillName(string id)
    {
        var text = new System.Text.StringBuilder(id.Length + 8);
        for (int i = 0; i < id.Length; i++)
        {
            if (i > 0 && char.IsUpper(id[i])) text.Append('_');
            text.Append(char.ToLowerInvariant(id[i]));
        }
        return text.ToString();
    }

    internal static void ApplySkillSpecificStats(Player player, int effect, Dictionary<uint, int> own)
    {
        if (!EffectRules.Enabled || !SkillStatsByEffect(LeagueFor(player)).TryGetValue(effect, out var rows)) return;
        var raw = RawGemStats(player);
        foreach (var (stat, gives, scale) in rows)
            if (raw.GetValueOrDefault(stat) is int value and not 0)
                own[gives] = ActorScale.Saturate((long)own.GetValueOrDefault(gives)
                    + (scale == 1 ? value : (long)Math.Round(value * scale, MidpointRounding.AwayFromZero)));
    }

    /// <summary>Adds character skill-specific stats (<c>fx_skill_stats</c>) onto a supported skill's own stat dictionary.</summary>
    public static void ApplySkillSpecificStats(Player player, int effect, Dictionary<uint, int> own, Func<uint, int> character)
    {
        if (!EffectRules.Enabled || !SkillStatsByEffect(LeagueFor(player)).TryGetValue(effect, out var rows)) return;
        foreach (var (stat, gives, scale) in rows)
            if (character(stat) is int value and not 0)
                own[gives] = ActorScale.Saturate((long)own.GetValueOrDefault(gives)
                    + (scale == 1 ? value : (long)Math.Round(value * scale, MidpointRounding.AwayFromZero)));
    }
}

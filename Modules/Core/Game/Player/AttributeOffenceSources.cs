/// <summary>Qualified global coefficients use complete groups of final owner attributes.</summary>
public static class AttributeOffenceSources
{
    static readonly (uint Input, uint Output, int Attribute, int Group)[] Rules =
    [
        (Stat.AreaOfEffectPlusPctPer20Int, Stat.BaseSkillAreaOfEffectPlusPct, 2, 20),
        (Stat.AreaOfEffectPlusPctPer50Strength, Stat.BaseSkillAreaOfEffectPlusPct, 0, 50),
        (Stat.AttackSpeedPlusPctPer10Dex, Stat.AttackSpeedPlusPct, 1, 10),
        (Stat.AttackSpeedPlusPctPer25Dex, Stat.AttackSpeedPlusPct, 1, 25),
        (Stat.CriticalStrikeChancePlusPctPer10Strength, Stat.CriticalStrikeChancePlusPct, 0, 10),
        (Stat.CriticalStrikeChancePlusPctPer25Intelligence, Stat.CriticalStrikeChancePlusPct, 2, 25),
        (Stat.DamagePlusPctPer10Dex, Stat.DamagePlusPct, 1, 10),
        (Stat.MaximumSpellBlockChancePer50Strength, Stat.BaseMaximumSpellBlockPct, 0, 50),
        (Stat.DamagePlusPctPer15Strength, Stat.DamagePlusPct, 0, 15),
        (Stat.DamagePlusPctPer15Dex, Stat.DamagePlusPct, 1, 15),
        (Stat.DamagePlusPctPer15Int, Stat.DamagePlusPct, 2, 15),
        (Stat.DamagePlusPctPer100Strength, Stat.DamagePlusPct, 0, 100),
        (Stat.DamagePlusPctPer100Dexterity, Stat.DamagePlusPct, 1, 100),
        (Stat.DamagePlusPctPer100Intelligence, Stat.DamagePlusPct, 2, 100),
        (Stat.ElementalDamagePlusPctPer10Dexterity, Stat.ElementalDamagePlusPct, 1, 10),
        (Stat.FireDamagePlusPctPer20Strength, Stat.FireDamagePlusPct, 0, 20),
        (Stat.LightningDamagePlusPctPer10Intelligence, Stat.LightningDamagePlusPct, 2, 10),
        (Stat.SpellDamagePlusPctPer10Strength, Stat.SpellDamagePlusPct, 0, 10),
        (Stat.SpellDamagePlusPctPer10Int, Stat.SpellDamagePlusPct, 2, 10),
        (Stat.SpellDamagePlusPctPer16Strength, Stat.SpellDamagePlusPct, 0, 16),
        (Stat.SpellDamagePlusPctPer16Dex, Stat.SpellDamagePlusPct, 1, 16),
        (Stat.SpellDamagePlusPctPer16Int, Stat.SpellDamagePlusPct, 2, 16),
        (Stat.XAccuracyPer2Intelligence, Stat.AccuracyRating, 2, 2),
        (Stat.BleedDurationPer12IntelligencePlusPct, Stat.BleedDurationPlusPct, 2, 12),
        (Stat.PhysicalDamageOverTimePer10DexterityPlusPct, Stat.PhysicalDamageOverTimePlusPct, 1, 10),
        (Stat.ProjectileDamagePlusPctPer16Dexterity, Stat.ProjectileDamagePlusPct, 1, 16),
    ];

    sealed record Table(object Rows, StatCatalog? Stats, (uint Input, uint Output, int Attribute, int Group, double Scale)[] Rules);
    static Table _table = new(new object(), null, []);
    static readonly RuleTable<LeagueRuntime, Table> _leagueTables = new();

    static (uint Input, uint Output, int Attribute, int Group, double Scale)[] FromTable(LeagueRuntime? league)
    {
        var rows = GameData.FxPerAttributeFor(league);
        var stats = Program.Stats;
        if (rows.Count == 0 || stats is null || stats.Names.Count == 0) return [];
        bool perLeague = GameData.HasFxOverlays && league is not null;
        var cached = perLeague && _leagueTables.TryGetValue(league!, out var lCached) ? lCached : Volatile.Read(ref _table);
        if (ReferenceEquals(cached.Rows, rows) && ReferenceEquals(cached.Stats, stats)) return cached.Rules;
        var rules = new List<(uint, uint, int, int, double)>();
        int unknown = 0;
        foreach (var row in rows)
        {
            int attribute = row.Attribute switch { "strength" => 0, "dexterity" => 1, "intelligence" => 2, _ => -1 };
            if (attribute >= 0 && row.Every > 0 && double.IsFinite(row.Scale) && stats.Key(row.Stat) is uint input && stats.Key(row.CountsAs) is uint output)
                rules.Add((input, output, attribute, row.Every, row.Scale));
            else unknown++;
        }
        if (!perLeague && rows.Count > 0)
            Console.WriteLine($"[rules] {rules.Count} per-attribute stat(s) from the fx tables" +
                (unknown > 0 ? $"; {unknown} left out" : ""));
        var built = new Table(rows, stats, [.. rules]);
        if (perLeague) _leagueTables.AddOrUpdate(league!, built);
        else Volatile.Write(ref _table, built);
        return built.Rules;
    }

    // Companions bypass the player's skill steps. Read only their equipment coefficients.
    public static void ApplyCompanionThresholds(Dictionary<uint, int> sources, IReadOnlyDictionary<uint, int> gear,
        int strength, int dexterity, int intelligence)
    {
        void Add(uint input, uint output, int count = 1)
        {
            if (count > 0 && gear.GetValueOrDefault(input) is int value and not 0)
                sources[output] = (int)Math.Clamp((long)sources.GetValueOrDefault(output) + (long)value * count,
                    int.MinValue, int.MaxValue);
        }
        if (strength >= 200) Add(Stat.ResistAllElementsPctWith200OrMoreStrength, Stat.BaseResistAllElementsPct);
        if (dexterity >= 200) Add(Stat.ProjectileAttackDamagePlusPctWithAtLeast200Dex, Stat.ProjectileAttackDamagePlusPct);
        if (intelligence >= 200) Add(Stat.CriticalStrikeChancePlusPctWithAtLeast200Int, Stat.CriticalStrikeChancePlusPct);
        if (dexterity > intelligence)
            Add(Stat.CriticalStrikeMultiplierPlusIfDexterityHigherThanIntelligence, Stat.BaseCriticalStrikeMultiplierPlus);
        Add(Stat.DamagePlusPctPer5OfYourLowestAttribute, Stat.DamagePlusPct,
            Math.Min(strength, Math.Min(dexterity, intelligence)) / 5);
    }

    // Apply once to a fresh qualified source sum, before pools, skill snapshots and panels consume it.
    public static void Apply(Dictionary<uint, int> sources, StatCatalog stats,
        int strength, int dexterity, int intelligence) =>
        Apply(sources, stats, strength, dexterity, intelligence, GameData.CurrentLeague());

    internal static void Apply(Dictionary<uint, int> sources, StatCatalog stats,
        int strength, int dexterity, int intelligence, LeagueRuntime? league) =>
        ApplyFrom(sources, sources, strength, dexterity, intelligence, league, fortified: true);

    // Player gear has already passed its item conditions. A guardian keeps the same equipment
    // through changes to Fortification, so its coefficient is qualified when the actor is rebuilt.
    internal static void ApplyFrom(Dictionary<uint, int> sources, IReadOnlyDictionary<uint, int> coefficients,
        int strength, int dexterity, int intelligence, LeagueRuntime? league, bool fortified)
    {
        int[] attributes = [Math.Max(0, strength), Math.Max(0, dexterity), Math.Max(0, intelligence)];
        Dictionary<uint, long> added = [];
        foreach (var (input, output, attribute, group) in Rules)
            if (input is var coefficient && coefficients.TryGetValue(coefficient, out int value)
                && value != 0 && output is var target)
                added[target] = added.GetValueOrDefault(target) + (long)value * (attributes[attribute] / group);
        foreach (var (input, output, attribute, group, scale) in FromTable(league))
            if (coefficients.TryGetValue(input, out int value) && value != 0
                && (fortified || input != Stat.MeleePhysicalDamagePlusPctPer10StrengthWhileFortified))
            {
                int groups = attributes[attribute] / group;
                if (groups == 0) continue;
                added[output] = added.GetValueOrDefault(output) + (scale == 1
                    ? (long)value * groups
                    : (long)Math.Round(value * scale * groups, MidpointRounding.AwayFromZero));
            }
        foreach (var (key, value) in added)
            sources[key] = (int)Math.Clamp((long)sources.GetValueOrDefault(key) + value, int.MinValue, int.MaxValue);
    }
}

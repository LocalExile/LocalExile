using System.Text.Json;
using GameServer.Core;

/// <summary>Immutable identities from the installed client's tables; levels and quality stay with SkillCatalog.</summary>
public sealed class GolemCatalog
{
    readonly string folder;

    public GolemCatalog(string folder = "data")
    {
        this.folder = folder;
        definitions = Load(folder);
        scaling = new(folder);
    }

    public sealed record Definition(int Effect, string Id, string Kind, string Variety, ushort Buff,
        IReadOnlyList<(uint Source, uint Target)> BuffStats, bool Hordes, bool Special, bool IsGolem = true);

    readonly IReadOnlyDictionary<string, Definition> definitions;
    readonly Scaling scaling;
    public IReadOnlyCollection<Definition> All => definitions.Values.ToArray();

    /// <summary>Nothing left to build: the constructor reads the definitions and the level scaling. Kept for the game
    /// module's startup warm-up.</summary>
    public void Warm() { }
    public Definition? Find(string? id) => id is not null ? definitions.GetValueOrDefault(id) : null;

    public (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) Skill(SkillCatalog skills, int effect, int actorLevel)
        => scaling.Skill(skills, effect, actorLevel);

    /// <summary>Native level-scaled skill stats when the tables and stat-set rows exist; false otherwise.</summary>
    public bool TrySkill(SkillCatalog skills, int effect, int actorLevel,
        out (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) result)
    {
        if (scaling.Available)
            return scaling.TrySkill(skills, effect, actorLevel, out result);
        result = default;
        return false;
    }

    sealed class Scaling
    {
        readonly ClientTable? effects, sets;
        readonly Dictionary<int, ClientRow[]> rows = [];
        readonly double basis, increment;
        public bool Available => effects is not null && sets is not null;

        public Scaling(string folder)
        {
            if (!ClientTables.Has("GrantedEffects") || !ClientTables.Has("GrantedEffectStatSets")
                || !ClientTables.Has("GrantedEffectStatSetsPerLevel") || !ClientTables.Has("GameConstants")) return;
            effects = ClientTables.Table("GrantedEffects");
            sets = ClientTables.Table("GrantedEffectStatSets");
            var levels = ClientTables.Table("GrantedEffectStatSetsPerLevel");
            rows = levels.GroupBy(r => r.Int("StatSet"))
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Int("PlayerLevelReq")).ToArray());
            double Constant(string id) { var r = ClientTables.Table("GameConstants").First(r => r.Text("Id") == id);
                return r.Real("Value") / r.Real("Divisor"); }
            basis = Constant("SkillDamageBaseEffectiveness"); increment = Constant("SkillDamageIncrementalEffectiveness");
        }

        public bool TrySkill(SkillCatalog skills, int effect, int actorLevel,
            out (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) result)
        {
            if (effects is null || sets is null || effect < 0 || effect >= effects.Count)
            {
                result = default;
                return false;
            }
            int set = effects[effect].IntOrNull("StatSet1") ?? -1;
            if (set < 0 || set >= sets.Count || !rows.TryGetValue(set, out var candidates) || candidates.Length == 0)
            {
                result = default;
                return false;
            }
            result = Compute(skills, effect, actorLevel, set, candidates);
            return true;
        }

        public (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) Skill(SkillCatalog skills, int effect, int actorLevel)
        {
            int set = effects![effect].Int("StatSet1");
            return Compute(skills, effect, actorLevel, set, rows[set]);
        }

        (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) Compute(SkillCatalog skills, int effect,
            int actorLevel, int set, ClientRow[] candidates)
        {
            int at = Math.Max(0, Array.FindLastIndex(candidates, r => r.Int("PlayerLevelReq") <= actorLevel));
            var row = candidates[at];
            int level = row.Int("GemLevel");
            var stats = skills.EffectStats(effect, level).ToDictionary(p => p.Item1, p => p.Item2);
            var definition = sets![set];
            double effectiveness = (basis + increment * (actorLevel - 1)) * definition.Real("BaseEffectiveness")
                * Math.Pow(1 + definition.Real("IncrementalEffectiveness"), actorLevel - 1);
            var keys = row.Ints("FloatStats"); var interpolation = row.Ints("StatInterpolations");
            var values = row.Reals("FloatStatsValues"); var bases = row.Ints("InterpolationBases");
            for (int i = 0; i < keys.Length; i++)
                if (interpolation[i] == 3)
                    stats[(uint)keys[i] + 1] = ActorScale.Saturate((long)Math.Round(effectiveness * values[i]
                        * (bases[i] == 1 ? 1000.0 / 60 : 1), MidpointRounding.AwayFromZero));
            if (at + 1 < candidates.Length && Array.IndexOf(interpolation, 2, keys.Length) >= 0)
                GrowEvenly(stats, row, candidates[at + 1], keys.Length, actorLevel);
            return (level, stats, 1 + row.Real("BaseMultiplier") / 10000,
                Math.Max(row.Int("SpellCritChance"), row.Int("AttackCritChance")));
        }

        /// <summary>StatInterpolations 2 (its entries follow those of the FloatStats): the stat grows evenly with the actor's
        /// level from this row's value to the next row's. Kaom's fire beam totems have two rows, totem level 1 at level 1
        /// and 83 at level 83.</summary>
        static void GrowEvenly(Dictionary<uint, int> stats, ClientRow row, ClientRow next, int floats, int actorLevel)
        {
            int from = row.Int("PlayerLevelReq"), to = next.Int("PlayerLevelReq");
            if (actorLevel <= from || to <= from) return;
            var interpolation = row.Ints("StatInterpolations");
            int[] keys = row.Ints("AdditionalStats"), values = row.Ints("AdditionalStatsValues"),
                nextKeys = next.Ints("AdditionalStats"), nextValues = next.Ints("AdditionalStatsValues");
            for (int i = 0; i < keys.Length; i++)
            {
                if (interpolation[floats + i] != 2 || Array.IndexOf(nextKeys, keys[i]) is not (>= 0 and var other)) continue;
                double grown = ((double)nextValues[other] - values[i]) * (actorLevel - from) / (to - from);
                uint key = (uint)keys[i] + 1;
                stats[key] = ActorScale.Saturate(stats.GetValueOrDefault(key)
                    + (long)Math.Round(grown, MidpointRounding.AwayFromZero));
            }
        }
    }

    static IReadOnlyDictionary<string, Definition> Load(string folder)
    {
        var effects = ClientTables.Table("GrantedEffects");
        var active = ClientTables.Table("ActiveSkills");
        var rows = ClientTables.Table("BuffDefinitions").Select((r, i) => (Id: r.Text("Id")!, Row: (ushort)i))
            .ToDictionary(r => r.Id, r => r.Row, StringComparer.Ordinal);
        var species = new (string Kind, string Variety, string Buff, (uint, uint)[] Stats)[]
        {
            ("Chaos", "Metadata/Monsters/ChaosElemental/ChaosElementalSummoned", "chaos_elemental_buff",
                [(Stat.ChaosGolemGrantsDotMultiplierPlus, Stat.DotMultiplierPlus), (Stat.ChaosGolemGrantsChaosResistancePct, Stat.BaseChaosDamageResistancePct)]),
            ("Ice", "Metadata/Monsters/IceElemental/IceElementalSummoned", "ice_elemental_buff",
                [(Stat.IceGolemGrantsAccuracyRatingPlus, Stat.AccuracyRating), (Stat.IceGolemGrantsCriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPct)]),
            ("Flame", "Metadata/Monsters/FireElemental/FireElementalSummoned", "fire_elemental_buff",
                [(Stat.FireGolemGrantsDamagePlusPct, Stat.DamagePlusPct), (Stat.FireGolemGrantsAreaOfEffectPlusPct, Stat.BaseSkillAreaOfEffectPlusPct)]),
            ("Stone", "Metadata/Monsters/RockGolem/RockGolemSummoned", "rock_golem_buff",
                [(Stat.StoneGolemGrantsBaseLifeRegenerationRatePerMinute, Stat.BaseLifeRegenerationRatePerMinute), (Stat.StoneGolemGrantsDefencesPlusPct, Stat.GlobalDefencesPlusPct)]),
            ("Lightning", "Metadata/Monsters/LightningGolem/LightningGolemSummoned", "lightning_elemental_buff",
                [(Stat.LightningGolemGrantsAttackAndCastSpeedPlusPct, Stat.AttackAndCastSpeedPlusPct), (Stat.LightningGolemGrantsBaseManaRegenerationRatePerMinute, Stat.BaseManaRegenerationRatePerMinute)]),
            ("Carrion", "Metadata/Monsters/BoneGolem/BoneGolem", "bone_golem_buff",
                [(Stat.BoneGolemGrantsMinionMinimumAddedPhysicalDamage, Stat.NonGolemMinionGlobalMinimumAddedPhysicalDamage), (Stat.BoneGolemGrantsMinionMaximumAddedPhysicalDamage, Stat.NonGolemMinionGlobalMaximumAddedPhysicalDamage)]),
        };
        var result = new Dictionary<string, Definition>(StringComparer.Ordinal);
        int index = 0;
        foreach (var effect in effects)
        {
            int row = index++;
            string id = effect.Text("Id")!;
            foreach (var kind in species)
            {
                string stem = "Summon" + kind.Kind + "Golem";
                if (id != stem && id != stem + "AltX" && id != stem + "AltY") continue;
                var skill = active[effect.Int("ActiveSkill")];
                if ((skill.Text("DisplayedName") ?? "").StartsWith("[DNT]", StringComparison.Ordinal)) continue;
                bool special = id.EndsWith("AltY", StringComparison.Ordinal), hordes = id.EndsWith("AltX", StringComparison.Ordinal);
                var stats = special && kind.Kind == "Stone"
                    ? new (uint, uint)[] { (Stat.StoneGolemGrantsMeleeDamageRemovedFromStoneGolemBeforeLifeOrEsPct, Stat.MeleeDamageRemovedFromStoneGolemBeforeLifeOrEsPct) }
                    : kind.Stats;
                ushort buff = hordes || special && kind.Kind != "Stone" ? (ushort)0
                    : rows[special ? "rock_golem_alt_buff" : kind.Buff];
                result.Add(id, new(row, id, kind.Kind, kind.Variety, buff, stats, hordes, special));
                break;
            }
        }
        return result;
    }

    static readonly string[] LimitInputs = ["skill_base", "base_allowed", "allowed", "primordial_count", "primordial_bonus", "doubled"],
        BuffEffectInputs = ["player_effect", "own_effect", "family_effect", "per_golem", "count", "is_elemental", "elemental_effect"];

    public static int Limit(int skillBase, Func<uint, int> player)
    {
        int baseAllowed = player(Stat.BaseNumberOfGolemsAllowed), allowed = player(Stat.NumberOfGolemsAllowed),
            primordialCount = player(Stat.PrimordialJewelCount), primordialBonus = player(Stat.NumberOfGolemsAllowedWith3PrimordialJewels),
            doubled = player(Stat.DoubleGolemLimit) != 0 ? 1 : 0;
        long value = Math.Max(1, skillBase) + (long)baseAllowed + allowed;
        if (primordialCount >= 3) value += primordialBonus;
        if (doubled != 0) value *= 2;
        int code = (int)Math.Clamp(value, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("golem_limit", code, LimitInputs, [skillBase, baseAllowed, allowed, primordialCount, primordialBonus, doubled]), 0, 100);
    }

    public static int BuffEffect(Definition definition, Func<uint, int> player, Func<uint, int> own, int count)
    {
        string family = definition.Kind switch { "Flame" => "fire", "Carrion" => "bone", _ => definition.Kind.ToLowerInvariant() };
        int playerEffect = player(Stat.GolemBuffEffectPlusPct), ownEffect = own(Stat.GolemBuffEffectPlusPct),
            familyEffect = player(Stat.Of("base_" + family + "_golem_granted_buff_effect_+%")),
            perGolem = player(Stat.GolemBuffEffectPlusPctPerSummonedGolem),
            isElemental = definition.Kind is "Flame" or "Ice" or "Lightning" ? 1 : 0,
            elementalEffect = isElemental != 0 ? player(Stat.ElementalGolemGrantedBuffEffectPlusPct) : 0;
        long effect = (long)playerEffect + ownEffect + familyEffect + (long)perGolem * count + elementalEffect;
        int code = (int)Math.Clamp(effect, -100, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("golem_buff_effect_pct", code, BuffEffectInputs,
                [playerEffect, ownEffect, familyEffect, perGolem, count, isElemental, elementalEffect]), -100, int.MaxValue);
    }
}

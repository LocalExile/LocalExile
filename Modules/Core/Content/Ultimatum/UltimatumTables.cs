using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public static partial class UltimatumTables
{
    public const string Trialmaster = "Metadata/NPC/League/Ultimatum/UltimatumNPC";
    public const string Boss = "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBoss";
    public const string ItemisedTrial = "Metadata/Items/Ultimatum/ItemisedTrial";
    public const byte BossEncounter = 20;
    public sealed record Encounter(byte Row, ushort Hash, string Id, int Kind, IReadOnlyList<int> ModTypes);
    public sealed record Modifier(int Row, ushort Hash, string Id, IReadOnlyList<int> Mods,
        int? Previous, IReadOnlyList<int> Types, IReadOnlyList<int> FilteredTypes, IReadOnlyList<int> RequiredTypes, int ArenaRadius);

    public static IReadOnlyList<Encounter> Encounters { get; private set; } = [];
    public static IReadOnlyList<Modifier> Modifiers { get; private set; } = [];
    public static IReadOnlyList<Modifier> MonsterChoices { get; private set; } = [];
    public sealed record PlayerBuff(ushort Row, IReadOnlyDictionary<uint, int> Stats);
    static readonly Dictionary<ushort, PlayerBuff[]> playerBuffs = [];
    public static IReadOnlyList<PlayerBuff> PlayerBuffs(ushort hash) => playerBuffs.GetValueOrDefault(hash) ?? [];
    public static IReadOnlyList<Modifier> Choices { get; private set; } = [];
    public sealed record RuneConfig(MonsterCatalog.Variety Variety, int Count);
    static readonly Dictionary<ushort, RuneConfig> lightningRunes = [];
    public static RuneConfig? LightningRune(ushort hash) => lightningRunes.GetValueOrDefault(hash);
    public static IReadOnlyList<MonsterCatalog.Variety> Monsters { get; private set; } = [];
    /// <summary>Elemental Golem population for UltimatumEncounters row 12 (TimedSurvivalWavesGolems):
    /// GolemFire, GolemCold and GolemLightning_ from MonsterVarieties.</summary>
    public static IReadOnlyList<MonsterCatalog.Variety> GolemMonsters { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> RuinGuards { get; private set; } = [];
    static readonly Dictionary<ushort, (int Types, int Multiplier)> ruinTiers = [];
    static readonly HashSet<int> ruinStrikes = [];
    static int potentialRuin;
    internal static bool IsRuinStrike(int? effect) => effect is int row && ruinStrikes.Contains(row);

    internal static (int Types, int Multiplier) RuinTier(IReadOnlyList<ushort> active)
    {
        for (int i = 0; i < active.Count; i++)
            if (ruinTiers.TryGetValue(active[i], out var tier)) return tier;
        return (0, 1);
    }

    public sealed record TrialmasterAudioLine(string Id, int Variant, int StreakMin, int StreakMax,
        ushort NpcRow, ushort TextAudioRow, int RoundsMin, int RoundsMax);
    public static IReadOnlyList<TrialmasterAudioLine> TrialmasterAudio { get; private set; } = [];
    static readonly Dictionary<UltimatumObjective.Kind, (ushort NpcRow, ushort AudioRow)> roundStartAudio = [];
    public static (ushort NpcRow, ushort AudioRow)? WithdrawalAudio { get; private set; }
    public static (ushort NpcRow, ushort AudioRow)? RoundStartAudio(UltimatumObjective.Kind kind) =>
        roundStartAudio.TryGetValue(kind, out var line) ? line : null;

    public static (ushort NpcRow, ushort AudioRow)? PickTrialmasterAudio(string id, int streak = 0, int lastRounds = 0)
    {
        TrialmasterAudioLine? mood = null;
        foreach (var line in TrialmasterAudio)
        {
            if (line.Id != id || streak < line.StreakMin || streak > line.StreakMax) continue;
            if (id == "ApproachShout" && line.RoundsMin > 0)
            {
                if (lastRounds >= line.RoundsMin && lastRounds <= line.RoundsMax)
                    return (line.NpcRow, line.TextAudioRow);
            }
            else mood = line;
        }
        return mood is null ? null : (mood.NpcRow, mood.TextAudioRow);
    }

    internal static bool UsesGuards(Encounter encounter) =>
        encounter.Id is "BasicWavesVaal" or "TimedSurvivalWavesVaal" or "DefenseVaal" or "CaptureVaal";

    /// <summary>Row 12 (TimedSurvivalWavesGolems) has its own elemental Golem population; never mix it with Guards.</summary>
    internal static bool UsesGolems(Encounter encounter) => encounter.Id == "TimedSurvivalWavesGolems";

    internal static bool Supported(Encounter encounter) => UsesGuards(encounter) || UsesGolems(encounter) && GolemMonsters.Count > 0;

    /// <summary>Monsters spawned by the encounter's wave: the Vaal Guard pool or row 12's elemental Golems.</summary>
    public static IReadOnlyList<MonsterCatalog.Variety> MonstersFor(byte encounter)
    {
        var row = Encounters.FirstOrDefault(e => e.Row == encounter);
        return row is not null && UsesGolems(row) ? GolemMonsters : Monsters;
    }

    /// <summary>Every monster the encounter's waves can hold, including the guards of a Ruin modifier.</summary>
    public static IEnumerable<MonsterCatalog.Variety> AllMonstersFor(byte encounter) =>
        Encounters.FirstOrDefault(e => e.Row == encounter) is { } row && UsesGuards(row)
            ? Monsters.Concat(RuinGuards) : MonstersFor(encounter);

    /// <summary>Supported Vaal Guard and Golem encounter rows use their own populations.
    /// Ruinous Wager excludes row 12 (TimedSurvivalWavesGolems) until elemental Ruin Golems are supported.</summary>
    public static Encounter? PickEncounter(Random rng, Func<string, int> stat)
    {
        string[] names = ["exterminate", "survival", "defense", "conquer"];
        bool wager = stat("map_ultimatum_always_ruin_monsters") > 0;
        var pool = Encounters.Where(e => Supported(e) && (!wager || !UsesGolems(e)))
            .Select(e => (Encounter: e, Weight: Math.Clamp(100L + stat($"map_ultimatum_{names[e.Kind]}_encounter_chance_+%"), 0, int.MaxValue))).ToArray();
        long total = pool.Sum(e => e.Weight);
        if (total == 0) return null;
        long roll = rng.NextInt64(total);
        foreach (var e in pool) if ((roll -= e.Weight) < 0) return e.Encounter;
        return null;
    }

    public static void LoadData()
    {
        Encounters = [.. ClientTables.TableOrEmpty("UltimatumEncounters")
            .Where(r => r.Index <= byte.MaxValue)
            .Select(r => new Encounter((byte)r.Index, (ushort)r.Int("HASH16"), r.Text("Id") ?? "", r.Int("Type"), r.Ints("ModTypes")))];
        Modifiers = [.. ClientTables.TableOrEmpty("UltimatumModifiers")
            .Select(r => new Modifier(r.Index, (ushort)r.Int("HASH16"), r.Text("Id") ?? "", r.Ints("ExtraMods"),
                r.IntOrNull("PreviousTier"), r.Ints("Types"), r.Ints("TypesFiltered"), r.Ints("TypesExtra"), r.Int("Radius")))];
        // Only choices with a complete executor enter the offered pool.
        MonsterChoices = [.. Modifiers.Where(m => m.Id.StartsWith("Monster", StringComparison.Ordinal)
            && m.Mods.Count > 0 && m.Mods.All(row => Items.Mods.Row(row) is { } mod
                && mod.Stats.All(s => MonsterModCatalog.Modelled.Contains(s.Id) || s.Id == Stat.Of("resist_all_%"))))];
        string[] excluded = ["Spectre", "AllFlame", "Weak", "Clone"];
        bool Eligible(string id)
        {
            if (!id.StartsWith("Metadata/Monsters/LeagueUltimatum/Guard/", StringComparison.Ordinal)) return false;
            foreach (string variant in excluded)
                if (id.Contains(variant, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        var guards = new List<MonsterCatalog.Variety>();
        var ruin = new List<MonsterCatalog.Variety>();
        foreach (var row in ClientTables.TableOrEmpty("MonsterVarieties"))
            if (row.TextOrNull("Id") is { } id && Eligible(id) && global::Game.Monsters.Find(id) is { Supported: true } guard)
                (id.Contains("Ruin", StringComparison.Ordinal) ? ruin : guards).Add(guard);
        Monsters = guards;
        RuinGuards = ruin;
        GolemMonsters = [.. new[]
        {
            "Metadata/Monsters/LeagueUltimatum/Golem/GolemFire",
            "Metadata/Monsters/LeagueUltimatum/Golem/GolemCold",
            "Metadata/Monsters/LeagueUltimatum/Golem/GolemLightning_",
        }.Select(id => global::Game.Monsters.Find(id)).OfType<MonsterCatalog.Variety>().Where(v => v.Supported)];
        ruinStrikes.Clear();
        foreach (var guard in ruin.Where(g => g.Id.EndsWith("/GuardDaggersRuin", StringComparison.Ordinal)))
            foreach (int effect in guard.GrantedEffects ?? [])
                if (ClientTables.Table("GrantedEffects")[effect].Text("Id") is
                    "GADaggerGuardCloneStrikeLeftRuin" or "GADaggerGuardCloneStrikeRightRuin")
                    ruinStrikes.Add(effect);
        potentialRuin = ClientTables.Table("UltimatumModifierTypes").Single(r => r.Text("Id") == "PotentialRuinMonsters").Index;
        int families = ruin.Select(g => g.MonsterType).Distinct().Count();
        ruinTiers.Clear();
        foreach (var choice in Modifiers.Where(m => m.RequiredTypes.Contains(potentialRuin)))
        {
            var data = ClientTables.Table("UltimatumModifiers")[choice.Row];
            // The four descriptions agree with __col16: normal, double, double, quadruple.
            int types = data.Int("MonsterTypesApplyingRuin"), multiplier = data.Int("__col16");
            if (types > 0 && types <= families && multiplier > 0)
                ruinTiers[choice.Hash] = (types, multiplier);
        }
        playerBuffs.Clear();
        string[] supported = ["PlayerDebuffRecoveryReduction1", "PlayerDebuffRecoveryReduction2",
            "PlayerDebuffAreaAndProjectileSpeed", "PlayerDebuffBuffsExpireFaster", "PlayerDebuffCooldownSpeed",
            "PlayerDebuffExtraCriticalRolls", "PlayerDebuffCancelFlaskEffectOnFlaskUse",
            "PlayerDebuffMinusMaxElementalResistances", "PlayerDebuffReducedNonCurseAuraEffect", "PlayerDebuffCannotBlock",
            "PlayerDebuffIncreasingVulnerability", "PlayerDebuffHinderedMsOnFlaskUse",
            "PlayerDebuffCursesandNonDamagingAilmentsReflectedToSelf",
            "PlayerDebuffSelfLightningDamageOnSkillUseManaSpentOnCostHigh", "PlayerDebuffRandomProjectileDirection",
            "PlayerDebuffAurasAffectAllies", "PlayerDebuffUltimatumDealNoDamageFor2SecondEvery8Seconds",
            "PlayerDebuffUltimatumLoseChargesEverySecond"];
        foreach (var choice in Modifiers.Where(m => supported.Contains(m.Id)))
        {
            var resolved = new List<PlayerBuff>();
            foreach (int row in ClientTables.Table("UltimatumModifiers")[choice.Row].Ints("BuffTemplates"))
            {
                var template = ClientTables.Table("BuffTemplates")[row];
                var definition = ClientTables.Table("BuffDefinitions")[template.Int("BuffDefinitionsKey")];
                var keys = definition.Ints("GrantedStats"); var values = template.Ints("Buff_StatValues");
                if (keys.Length != values.Length) throw new InvalidDataException($"Ultimatum buff template {row} shape changed");
                resolved.Add(new((ushort)definition.Index, keys.Zip(values).ToDictionary(x => (uint)(x.First + 1), x => x.Second)));
            }
            if (resolved.Count > 0) playerBuffs[choice.Hash] = [.. resolved];
        }
        lightningRunes.Clear();
        foreach (var choice in Modifiers.Where(m => m.Id is "LightningRuneDaemon1" or "LightningRuneDaemon2"
            or "LightningRuneDaemon3" or "LightningRuneDaemon4"))
        {
            int daemon = ClientTables.Table("UltimatumModifiers")[choice.Row].Int("DaemonSpawningData");
            var data = ClientTables.Table("DaemonSpawningData")[daemon];
            var ids = data.Ints("MonsterVarieties");
            if (ids.Length != 1) continue;
            string id = ClientTables.Table("MonsterVarieties")[ids[0]].Text("Id") ?? "";
            if (global::Game.Monsters.Find(id) is { Supported: true, GrantedEffects.Count: 1 } variety)
                lightningRunes[choice.Hash] = new(variety, Math.Clamp(data.Int("__col2"), 1, 5));
        }
        LoadTotemData();
        LoadDaemonData();
        Choices = [.. Modifiers.Where(m => MonsterChoices.Contains(m) || playerBuffs.ContainsKey(m.Hash) || lightningRunes.ContainsKey(m.Hash)
            || totems.ContainsKey(m.Hash) || daemons.ContainsKey(m.Hash) || ruinTiers.ContainsKey(m.Hash)
            || m is { Id: "Radius1", ArenaRadius: > 0 })];
        LoadTrialmasterAudio();
    }

    static void LoadTrialmasterAudio()
    {
        var textAudio = ClientTables.TableOrEmpty("NPCTextAudio");
        var lines = new List<TrialmasterAudioLine>();
        foreach (var r in ClientTables.TableOrEmpty("UltimatumTrialMasterAudio"))
        {
            if (r.TextOrNull("Id") is not { Length: > 0 } id
                || r.IntOrNull("TextAudio") is not int audioRow || audioRow is < 0 or > ushort.MaxValue
                || textAudio.Row(audioRow) is not { } audio)
                continue;
            int[] npcs = audio.Has("NPCs") && !audio.IsNull("NPCs") ? audio.Ints("NPCs") : [];
            if (npcs.Length == 0 || npcs[0] is < 0 or > ushort.MaxValue) continue;
            lines.Add(new TrialmasterAudioLine(
                id,
                r.IntOrNull("Variant") ?? 0,
                r.IntOrNull("__col2") ?? -256,
                r.IntOrNull("__col3") ?? 256,
                (ushort)npcs[0],
                (ushort)audioRow,
                r.IntOrNull("RoundsMin") ?? 0,
                r.IntOrNull("RoundsMax") ?? 0));
        }
        TrialmasterAudio = lines;

        roundStartAudio.Clear();
        WithdrawalAudio = null;
        foreach (var r in textAudio)
        {
            string? id = r.TextOrNull("Id");
            UltimatumObjective.Kind? kind = id switch
            {
                "TrialmasterChoiceMadeKillChallengeRandom" => UltimatumObjective.Kind.Exterminate,
                "TrialmasterChoiceMadeProtectChallengeRandom" => UltimatumObjective.Kind.Defense,
                "TrialmasterChoiceMadeSurviveChallengeRandom" => UltimatumObjective.Kind.Survival,
                "TrialmasterChoiceMadeConquerChallengeRandom" => UltimatumObjective.Kind.Conquer,
                _ => null,
            };
            if ((kind is null && id != "TrialmasterPlayerTookRewardRandom") || r.Index is < 0 or > ushort.MaxValue) continue;
            int[] npcs = r.Has("NPCs") && !r.IsNull("NPCs") ? r.Ints("NPCs") : [];
            if (npcs.Length == 0 || npcs[0] is < 0 or > ushort.MaxValue) continue;
            var line = ((ushort)npcs[0], (ushort)r.Index);
            if (kind is { } objective) roundStartAudio[objective] = line;
            else WithdrawalAudio = line;
        }
    }

    public static Modifier? Find(ushort hash) => Modifiers.FirstOrDefault(m => m.Hash == hash);

    /// <summary>Retained state uses stable hashes; the native message addresses zero-based table rows.</summary>
    public static IReadOnlyList<ushort> WireRows(IReadOnlyList<ushort> hashes) =>
        [.. hashes.Select(hash => checked((ushort)(Find(hash)?.Row ?? throw new InvalidOperationException("Unknown Ultimatum modifier"))))];

    public static IReadOnlyList<int> WaveMods(int wave) =>
        Modifiers.FirstOrDefault(m => m.Id == $"UltimatumWave{wave}MonsterDamageLife")?.Mods ?? [];

    public static IEnumerable<Modifier> EligibleChoices(byte encounter, bool faridun, IReadOnlyList<ushort>? active = null)
    {
        if (Encounters.FirstOrDefault(e => e.Row == encounter) is not { } row) return [];
        var types = row.ModTypes.ToHashSet();
        if (UsesGuards(row)) types.Add(potentialRuin); // Golem row 12 has no Ruin modifier types.
        if (faridun && Modifiers.FirstOrDefault(m => m.Id == "EnableFaridunModifiers") is { } enabled)
            types.UnionWith(enabled.Types);
        var requiredTypes = types.ToHashSet();
        if (active is not null)
            foreach (ushort hash in active)
                if (Find(hash) is { } chosen) requiredTypes.UnionWith(chosen.Types);
        return Choices.Where(m => !m.FilteredTypes.Any(types.Contains) && m.RequiredTypes.All(requiredTypes.Contains));
    }

    public readonly record struct OfferRules(bool Faridun, bool HigherTier = false, bool ChosenForYou = false);

    public static IReadOnlyList<ushort> Offers(IReadOnlyList<ushort> active, int seed, int wave, byte encounter, OfferRules rules)
    {
        var used = new HashSet<int>();
        var activeTypes = new HashSet<int>();
        foreach (ushort hash in active)
        {
            var tier = Find(hash);
            if (tier is not null) activeTypes.UnionWith(tier.Types);
            while (tier is not null && used.Add(tier.Row))
                tier = tier.Previous is int previous ? Modifiers[previous] : null;
        }
        var rng = new Random(unchecked(seed ^ wave * 0x554c5449));
        var eligible = EligibleChoices(encounter, rules.Faridun, active).Where(m => !m.FilteredTypes.Any(activeTypes.Contains)).ToArray();
        // Only a new chain starts higher. Never bypass an encounter filter or skip an upgrade on an active chain.
        var options = eligible.Where(m => !used.Contains(m.Row) && (m.Previous is null || used.Contains(m.Previous.Value)));
        if (rules.HigherTier)
            options = options.Select(m => m.Previous is null ? eligible.FirstOrDefault(next => next.Previous == m.Row) ?? m : m);
        // A single seeded offer still lets each player continue or withdraw and survives re-entry by index.
        return [.. options.OrderBy(_ => rng.Next()).Take(rules.ChosenForYou ? 1 : 3).Select(m => m.Hash)];
    }
}

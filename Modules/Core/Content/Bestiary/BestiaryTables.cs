using GameServer.Core;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// The client tables a Bestiary mission reads, loaded once with the module (<see cref="LoadGameData"/>) and looked up by Id,
/// never by a row number.
/// </summary>
public static partial class BestiaryTables
{
    /// <summary>One EinharMissions row: <c>__col1</c>/<c>__col2</c> are the area level bounds (tiling 10..100),
    /// <c>__col3</c>/<c>__col4</c> the yellow beast count bounds (3..4 / 3..5 / 3..6), <c>__col5</c> the base red beast
    /// chance (100% on all 12 rows, so campaign Acts 2–10 and maps alike roll 1 baseline red beast), and <c>__col7</c>
    /// the map guaranteed red beast count (0 in campaign, 1 in maps).</summary>
    public sealed record Mission(string Id, int Lo, int Hi, int YellowMin, int YellowMax, int Red)
    {
        public int BaseRedChance { get; init; }
    }

    /// <summary>A red beast kind: its variety and the minions of its pack (BestiaryEncounters.MonsterPacksKey →
    /// MonsterPackEntries rows whose Flag is 1; the Flag 0 row is the beast itself).</summary>
    public sealed record RedKind(string Id, ushort Row, IReadOnlyList<(ushort Row, int Weight)> Minions)
    {
        public string Family { get; init; } = "";
        public int CapturableRow { get; init; } = -1;
        public bool Unique { get; init; }
        public int MinLevel { get; init; }
        internal bool Harvest { get; init; }
        internal int SpawnWeight { get; init; } = 100;
    }

    /// <summary>What an area's mission holds: the EinharMissions row, the red beast kinds drawn, and the yellow beasts' count
    /// with the varieties they are drawn from.</summary>
    public sealed record Plan(Mission Mission, IReadOnlyList<RedKind> Reds, int Yellow, IReadOnlyList<(ushort Row, int Weight)> YellowPool);

    static IReadOnlyList<Mission> missions = [];
    static int leagueRow = -1;
    const int MinHarvestLevel = 81;
    static IReadOnlyList<RedKind> redPool = [];
    static HashSet<ushort> capturable = [];
    static Dictionary<uint, string> modDaemons = [];
    static Dictionary<uint, IReadOnlyList<string>> modDaemonLists = [];
    static IReadOnlyList<(ushort Row, int Weight)> fallback = [];

    /// <summary>Wild Einhar's NPCs row (<c>Metadata/Monsters/Masters/Einhar</c>, row 173), resolved by Id.</summary>
    public static ushort EinharNpcRow { get; private set; }
    /// <summary>1-based <c>QuestFlags.dat</c> and <c>ClientStrings.dat</c> rows for <c>S→C 0x015f</c> Einhar HUD tracking.</summary>
    public static ushort EinharReceivedFlagRow1Based { get; private set; }
    public static ushort EinharCompleteFlagRow1Based { get; private set; }
    public static ushort EinharFailedFlagRow1Based { get; private set; }
    public static ushort KillBeastsStringRow1Based { get; private set; }
    public static ushort KillBeastsScoreStringRow1Based { get; private set; }
    public static ushort MissionCompleteStringRow1Based { get; private set; }
    public static ushort MissionFailedStringRow1Based { get; private set; }
    /// <summary>Einhar's <c>NPCTextAudio</c> rows for arrival, beast capture, red-beast capture, and mission completion.</summary>
    public static IReadOnlyList<ushort> EinharArriveVoices { get; private set; } = [];
    public static IReadOnlyList<ushort> EinharCaptureVoices { get; private set; } = [];
    public static IReadOnlyList<ushort> EinharRedCaptureVoices { get; private set; } = [];
    public static IReadOnlyList<ushort> EinharMissionEndVoices { get; private set; } = [];
    public static ushort? EinharFirstMissionCompleteVoice { get; private set; }
    /// <summary>The tag whose EinharPackFallback row is the maps' own (3.29.3c Tags: einharmaps; its packs are the
    /// chaos-goatmen ones).</summary>
    public const string FallbackTag = "einharmaps";

    /// <summary>The CoreLeagues row of the Bestiary, looked up by its Id (a bit of MapDisableLeagues).</summary>
    public static int LeagueRow => leagueRow;

    internal static string CapacityNotice { get; private set; } = "The Menagerie is full. A stored beast was removed to make room.";

    /// <summary>Reads the module's tables; called from the module's <c>Load</c>.</summary>
    public static void LoadGameData()
    {
        CapacityNotice = ClientTables.TableOrEmpty("ClientStrings")
            .Where(r => r.TextOrNull("Id") == "BestiaryUpdateMonsterDeleted")
            .Select(r => r.TextOrNull("Text")).FirstOrDefault()
            ?? CapacityNotice;
        leagueRow = ClientTables.TableOrEmpty("CoreLeagues").FirstOrDefault(r => r.TextOrNull("Id") == "Bestiary").Index;
        missions = [.. ClientTables.TableOrEmpty("EinharMissions").Select(r => new Mission(
            r.TextOrNull("Id") ?? "", r.IntOrNull("__col1") ?? 0, r.IntOrNull("__col2") ?? 0,
            r.IntOrNull("__col3") ?? 0, r.IntOrNull("__col4") ?? 0, r.IntOrNull("__col7") ?? 0)
        {
            BaseRedChance = r.IntOrNull("__col5") ?? 0,
        })];
        var packMinLevel = new Dictionary<int, int>();
        foreach (var p in ClientTables.TableOrEmpty("MonsterPacks"))
            packMinLevel[p.Index] = p.IntOrNull("MinLevel") ?? 0;
        var all = Monsters.All;
        bool Writable(int? key) => key is >= 0 && key < all.Count && all[key.Value] is { Supported: true };
        var entries = new Dictionary<int, List<(int Flag, ushort Row, int Weight)>>();
        foreach (var e in ClientTables.TableOrEmpty("MonsterPackEntries"))
            if (e.IntOrNull("MonsterPacksKey") is int pack && e.IntOrNull("MonsterVarietiesKey") is int variety && Writable(variety))
            {
                if (!entries.TryGetValue(pack, out var list)) entries[pack] = list = [];
                list.Add((e.IntOrNull("Flag") ?? 0, (ushort)variety, e.IntOrNull("Weight") ?? 0));
            }
        capturable = [.. ClientTables.TableOrEmpty("BestiaryCapturableMonsters")
            .Where(r => (r.IntOrNull("IsDisabled") ?? 0) == 0 && Writable(r.IntOrNull("MonsterVarietiesKey")))
            .Select(r => (ushort)r.Int("MonsterVarietiesKey"))];
        // The red beast is one of the Menagerie's own capturable beasts: BestiaryEncounters also lists the four spirit
        // bosses, Harvest beasts, Azmeri gull, and uncapturable leftovers (e.g. PurgeHound), none of which a mission
        // spawns. The table has no weights, so each is as likely.
        static bool HarvestAtlas(ClientRow row) =>
            row.TextOrNull("Id")?.StartsWith("HarvestBeastAtlas", StringComparison.Ordinal) == true;
        redPool = [.. ClientTables.TableOrEmpty("BestiaryEncounters")
            .Where(r => (HarvestAtlas(r) || (r.TextOrNull("MonsterSpawnerId") ?? "").StartsWith("Metadata/Monsters/LeagueBestiary/MenagerieSpawners/", StringComparison.Ordinal))
                && !(r.TextOrNull("Id") ?? "").EndsWith("SpiritBoss", StringComparison.Ordinal)
                && Writable(r.IntOrNull("MonsterVarietiesKey"))
                && capturable.Contains((ushort)r.Int("MonsterVarietiesKey")))
            .Select(r => new RedKind(all[r.Int("MonsterVarietiesKey")].Id, (ushort)r.Int("MonsterVarietiesKey"),
                r.IntOrNull("MonsterPacksKey") is int pack && entries.TryGetValue(pack, out var members)
                    ? [.. members.Where(m => m.Flag == 1 && m.Weight > 0).Select(m => (m.Row, m.Weight))] : [])
            {
                MinLevel = HarvestAtlas(r) ? MinHarvestLevel
                    : r.IntOrNull("MonsterPacksKey") is int pk ? packMinLevel.GetValueOrDefault(pk) : 0,
                Harvest = HarvestAtlas(r),
                // ESTIMATED: Harvest weights reflect relative rarity until current ordinary-encounter rates are measured.
                SpawnWeight = !HarvestAtlas(r) ? 100 : r.TextOrNull("Id") == "HarvestBeastAtlasParasiteGreen" ? 1 : 3,
            })
            .DistinctBy(k => k.Row)];
        // EinharPackFallback: per Tags row the MonsterPacks Einhar uses when an area's own packs hold no beast. Which tag an
        // area takes is not in the tables; every map area takes the maps' own row [ESTIMATE].
        var tags = ClientTables.TableOrEmpty("Tags");
        var rows = ClientTables.TableOrEmpty("EinharPackFallback").Where(r => r.IntOrNull("Tags") is int tag && tag >= 0
            && tag < tags.Count && tags[tag].TextOrNull("Id") == FallbackTag);
        fallback = [.. rows.SelectMany(r => r.Ints("MonsterPack"))
            .SelectMany(pack => entries.GetValueOrDefault(pack) ?? [])
            .Where(m => m.Flag == 1 && m.Weight > 0 && capturable.Contains(m.Row))
            .GroupBy(m => m.Row).Select(g => (g.Key, g.Sum(m => m.Weight)))];
        modDaemons = [];
        modDaemonLists = [];
        foreach (var r in ClientTables.TableOrEmpty("Mods"))
        {
            if (r.TextOrNull("MonsterMetadata") is not { Length: > 0 } daemon) continue;
            if (r.IntOrNull("HASH16") is int hash16 and >= 0 and <= ushort.MaxValue)
                modDaemons.TryAdd((uint)hash16, daemon);
            if (r.LongOrNull("HASH32") is long hash32 and > ushort.MaxValue and <= uint.MaxValue)
                modDaemons.TryAdd((uint)hash32, daemon);

            string modId = r.TextOrNull("Id") ?? "";
            if (!modId.StartsWith("BestiaryMod", StringComparison.Ordinal)) continue;
            if (Monsters.Find(daemon) is not { Supported: true } primary) continue;
            IReadOnlyList<string> list = [primary.Id];
            if (r.IntOrNull("HASH16") is int h16 and >= 0 and <= ushort.MaxValue)
                modDaemonLists.TryAdd((uint)h16, list);
            if (r.LongOrNull("HASH32") is long h32 and > ushort.MaxValue and <= uint.MaxValue)
                modDaemonLists.TryAdd((uint)h32, list);
        }
        LoadVoices();
        LoadScarabData();
    }

    static void LoadVoices()
    {
        EinharNpcRow = 0;
        foreach (var r in ClientTables.TableOrEmpty("NPCs"))
            if (r.TextOrNull("Id") == BestiaryEncounter.EinharType && r.Index is >= 0 and <= ushort.MaxValue)
            {
                EinharNpcRow = (ushort)r.Index;
                break;
            }
        var audioById = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
            if (r.TextOrNull("Id") is { Length: > 0 } aid && r.Index is >= 0 and <= ushort.MaxValue)
                audioById.TryAdd(aid, (ushort)r.Index);
        ushort[] Pick(params string[] ids) => [.. ids.Where(audioById.ContainsKey).Select(i => audioById[i])];
        EinharArriveVoices = Pick("EinharArrives", "EinharArrives2", "EinharArrives3", "EinharArrives4");
        EinharCaptureVoices = Pick(
            "EinharBeastCapture1", "EinharBeastCapture2", "EinharBeastCapture3",
            "BetrayalEinharOnCapture1", "BetrayalEinharOnCapture2", "BetrayalEinharOnCapture3", "BetrayalEinharOnCapture4");
        EinharRedCaptureVoices = Pick(
            "EinharSpecialBeastCapture1", "EinharSpecialBeastCapture2", "EinharSpecialBeastCapture3",
            "BetrayalEinharOnCaptureSpecial");
        EinharMissionEndVoices = Pick(
            "BetrayalEinharMissionEndsOne", "BetrayalEinharMissionEndsTwo",
            "BetrayalEinharMissionEndsThree", "BetrayalEinharMissionEndsFour");
        EinharFirstMissionCompleteVoice = audioById.TryGetValue("EinharFirstMissionComplete", out ushort first) ? first : null;
        LoadTrackerRows();
    }

    static void LoadTrackerRows()
    {
        EinharReceivedFlagRow1Based = EinharCompleteFlagRow1Based = EinharFailedFlagRow1Based = 0;
        KillBeastsStringRow1Based = KillBeastsScoreStringRow1Based = MissionCompleteStringRow1Based = MissionFailedStringRow1Based = 0;
        foreach (var r in ClientTables.TableOrEmpty("QuestFlags"))
        {
            if (r.Index is < 0 or >= ushort.MaxValue) continue;
            switch (r.TextOrNull("Id"))
            {
                case BestiaryEncounter.ReceivedFlag: EinharReceivedFlagRow1Based = (ushort)(r.Index + 1); break;
                case BestiaryEncounter.CompleteFlag: EinharCompleteFlagRow1Based = (ushort)(r.Index + 1); break;
                case BestiaryEncounter.FailedFlag: EinharFailedFlagRow1Based = (ushort)(r.Index + 1); break;
            }
        }
        foreach (var r in ClientTables.TableOrEmpty("ClientStrings"))
        {
            if (r.Index is < 0 or >= ushort.MaxValue) continue;
            switch (r.TextOrNull("Id"))
            {
                case "BeastCatcherMissionKillBeasts": KillBeastsStringRow1Based = (ushort)(r.Index + 1); break;
                case "BeastCatcherMissionKillBeastsScore": KillBeastsScoreStringRow1Based = (ushort)(r.Index + 1); break;
                case "BeastCatcherMissionComplete": MissionCompleteStringRow1Based = (ushort)(r.Index + 1); break;
                case "MissionTrackDexIntFailedTargetDead": MissionFailedStringRow1Based = (ushort)(r.Index + 1); break;
            }
        }
    }

    /// <summary>The EinharMissions row whose level range holds the area level, or null.</summary>
    public static Mission? MissionFor(int level) => missions.FirstOrDefault(m => m.Lo <= level && level <= m.Hi);

    /// <summary>The red beast kinds the server can write.</summary>
    public static IReadOnlyList<RedKind> RedKinds => redPool;

    /// <summary>The red beast kind for a MonsterVarieties row, or null.</summary>
    public static RedKind? RedKindFor(ushort varietyRow) => redPool.FirstOrDefault(k => k.Row == varietyRow);

    /// <summary>The daemon MonsterVarieties path a Bestiary modifier's MonsterMetadata names, or null.</summary>
    public static string? DaemonMetadata(uint modHash) => modDaemons.GetValueOrDefault(modHash);

    /// <summary>All supported 3.29 companion daemon MonsterVarieties paths for a Bestiary modifier hash.</summary>
    public static IReadOnlyList<string> DaemonsForMod(uint modHash) =>
        modDaemonLists.TryGetValue(modHash, out var list) ? list : [];

    /// <summary>Distinct supported 3.29 Bestiary mod daemon MonsterVarieties paths for <paramref name="beast"/>.
    /// </summary>
    public static IReadOnlyList<string> DaemonsForBeast(SpawnedMonster beast)
    {
        List<string>? result = null;
        foreach (var mod in beast.Mods.Mods)
        {
            var daemons = DaemonsForMod(mod.Hash);
            for (int i = 0; i < daemons.Count; i++)
            {
                result ??= new List<string>(4);
                if (!result.Contains(daemons[i], StringComparer.Ordinal))
                    result.Add(daemons[i]);
            }
        }
        return result ?? (IReadOnlyList<string>)[];
    }

    /// <summary>Whether a variety row is in BestiaryCapturableMonsters (and not disabled).</summary>
    public static bool IsCapturable(ushort variety) => capturable.Contains(variety);

    /// <summary>The yellow beasts an area can hold: the capturable varieties of its own monster packs (each pack's area weight
    /// times its entry's weight), or, when it has none, the fallback packs' (<see cref="FallbackTag"/>), so every area can
    /// complete.</summary>
    public static IReadOnlyList<(ushort Row, int Weight)> YellowPool(string areaId)
    {
        var own = (Packs.For(areaId)?.Scattered ?? [])
            .SelectMany(s => s.Pack.Entries.Where(e => e.Weight > 0 && e.Variety is >= 0 and <= ushort.MaxValue && capturable.Contains((ushort)e.Variety))
                .Select(e => ((ushort)e.Variety, Weight: s.Weight * e.Weight)))
            .GroupBy(e => e.Item1).Select(g => (g.Key, g.Sum(e => e.Weight))).ToList();
        return own.Count > 0 ? own : fallback;
    }

    /// <summary>One entry of a weighted list, by the roll.</summary>
    public static ushort Draw(IReadOnlyList<(ushort Row, int Weight)> pool, Random rng)
    {
        int roll = rng.Next(Math.Max(1, pool.Sum(p => p.Weight)));
        foreach (var (row, weight) in pool) if ((roll -= weight) < 0) return row;
        return pool[^1].Row;
    }

    public static RedKind DrawRed(IReadOnlyList<RedKind> pool, Random rng, IReadOnlyDictionary<uint, int>? stats)
    {
        stats ??= new Dictionary<uint, int>();
        // The client has no encounter weights. Natural Selection gives each Bestiary group equal
        // weight before applying family bonuses, favouring the less represented groups [ESTIMATE].
        bool natural = stats.GetValueOrDefault(Stat.MapRareBeastsMoreCommon) > 0;
        long Weight(RedKind kind) => kind.SpawnWeight * (natural && CaptureOf(kind.Row) is { } capture
            ? 1000 / groupSizes.GetValueOrDefault(capture.Group, 1) : 1) * Math.Max(0, 100L + stats.GetValueOrDefault(kind.Family switch
        {
            "SeaCreatures" => Stat.MapRedBeastFromDeepChancePlusPct,
            "Mammals" => Stat.MapRedBeastFromWildsChancePlusPct,
            "InsectsAndArachnids" => Stat.MapRedBeastFromCavernsChancePlusPct,
            "BirdsAndReptiles" => Stat.MapRedBeastFromSandsChancePlusPct,
            _ => 0u,
        }));
        var weights = pool.Select(Weight).ToArray();
        if (weights.All(w => w == weights[0])) return pool[rng.Next(pool.Count)];
        long pick = rng.NextInt64(weights.Sum());
        for (int i = 0; i < pool.Count; i++)
            if ((pick -= weights[i]) < 0) return pool[i];
        return pool[^1];
    }

    /// <summary>The mission of an area at a level: the row, the red beast kinds drawn (filtered by
    /// <see cref="RedKind.MinLevel"/>) and the yellow count with its pool. Null when the level has no row or nothing
    /// can be placed.</summary>
    public static Plan? PlanFor(string areaId, int level, Random rng) => PlanForOrdinary(areaId, level, rng, null);

    static Plan? PlanForOrdinary(string areaId, int level, Random rng, IReadOnlyDictionary<uint, int>? stats)
    {
        if (MissionFor(level) is not { } mission) return null;
        int baseRed = mission.BaseRedChance >= 100 || (mission.BaseRedChance > 0 && rng.Next(100) < mission.BaseRedChance) ? 1 : 0;
        int redCount = Math.Max(mission.Red, baseRed);
        var eligible = redPool.Where(k => k.MinLevel <= level).ToList();
        if (eligible.Count == 0) eligible = [.. redPool.Where(k => !k.Harvest)];
        var reds = new List<RedKind>();
        for (int i = 0; i < redCount && eligible.Count > 0; i++) reds.Add(DrawRed(eligible, rng, stats));
        var pool = YellowPool(areaId);
        // Natural Selection says "Beasts", including mission yellows. [ESTIMATE] Flatten the area's
        // pack weights so a less common eligible variety is as likely as a common one.
        if (stats?.GetValueOrDefault(Stat.MapRareBeastsMoreCommon) > 0)
            pool = [.. pool.Select(entry => (entry.Row, 1))];
        int yellow = pool.Count == 0 ? 0 : rng.Next(mission.YellowMin, Math.Max(mission.YellowMin, mission.YellowMax) + 1);
        return reds.Count + yellow == 0 && stats?.GetValueOrDefault(Stat.MapAdditionalRedBeasts) is not > 0
            ? null : new(mission, reds, yellow, pool);
    }
}

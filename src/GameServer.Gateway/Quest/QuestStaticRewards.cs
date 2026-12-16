using System.Text.Json;
using GameServer.Core;

/// <summary>
/// QuestStaticRewards.dat (Agents/docs/protocol/12-quests.md §5): what a quest flag gives for good. Column 1 is passive skill
/// points (a1q6/a1q7/a1q9-UsedRewardBook: 1, a10q3: 2), column 5 ascendancy points (LabyrinthComplete1–3: 2), column 7 refund
/// points (a1q8-UsedRewardBook, the Book of Regrets: 2), and StatsKeys/StatValues permanent stats (a2q1: 8% movement
/// speed, a2q2: 15% to all resistances, a2q3: 40 life; Kitava's −30% are mirrored by Game.ResistancePenalty).
/// <para>Passive and ascendancy points are derived from the flags every time (a cleared flag takes its point away again);
/// the client counts quest passive points in the 0x33 tree's <c>extra_skill_points</c> (its check knows only
/// points_from_level, skill_points_from_passives and extra_skill_points, 15-progression.md §2), so the server sends them
/// there. Refund points are spent, so a flag credits its refund points once (the save's QuestRefundsCredited).</para>
/// </summary>
public sealed class QuestStaticRewards
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Default = Load();
    }

    public sealed record Reward(string Flag, int PassivePoints, int AscendancyPoints, int RefundPoints, IReadOnlyList<(uint Stat, int Value)> Stats)
    {
        /// <summary>The ClientStrings row the flag announces (ClientStringsKey; Kitava's KitavaWeaken1 and
        /// KitavaWeaken2), null for none. Not a constructor parameter, so compiled mods keep the 5-value one.</summary>
        public ushort? Message { get; init; }
    }

    readonly Dictionary<string, Reward> byFlag = new(StringComparer.Ordinal);
    public IReadOnlyCollection<Reward> Rewards => byFlag.Values;
    public Reward? Find(string flag) => byFlag.GetValueOrDefault(flag);

    /// <summary>Passive skill points the flags give.</summary>
    public int PassivePoints(IEnumerable<string> flags) => flags.Distinct().Sum(f => BookPoints(Find(f)?.PassivePoints ?? 0));

    static Func<int, int>? _bookPointsHook;

    /// <summary>The passive skill points a Book of Skill gives, from the points the game gives for it (a quest's reward
    /// book, its flag's column 1; a plain Book of Skill, 1): a mod sets it when it loads and puts null back when it unloads.
    /// Points are derived every time, so a change counts for every book already used.</summary>
    public static Func<int, int>? BookPointsHook
    {
        get => Volatile.Read(ref _bookPointsHook);
        set => Volatile.Write(ref _bookPointsHook, value);
    }

    /// <summary>The points a book worth <paramref name="points"/> gives, as <see cref="BookPointsHook"/> changes them.</summary>
    public static int BookPoints(int points)
    {
        if (points <= 0 || Volatile.Read(ref _bookPointsHook) is not { } hook) return points;
        try { return Math.Clamp(hook(points), 0, 10_000); }
        catch (Exception ex)
        {
            Console.WriteLine($"[events] QuestStaticRewards.BookPointsHook failed: {ex.Message}");
            return points;
        }
    }

    /// <summary>Ascendancy points the flags give.</summary>
    public int AscendancyPoints(IEnumerable<string> flags) => flags.Distinct().Sum(f => Find(f)?.AscendancyPoints ?? 0);

    /// <summary>Refund points the flags give that <paramref name="credited"/> has not had yet, and the flags to add to it.</summary>
    public (int Points, List<string> Flags) NewRefunds(IEnumerable<string> flags, IReadOnlyCollection<string> credited)
    {
        var due = flags.Distinct().Where(f => !credited.Contains(f) && Find(f)?.RefundPoints is > 0).ToList();
        return (due.Sum(f => Find(f)!.RefundPoints), due);
    }

    /// <summary>The permanent stats the flags give, summed per stat. Flags every character has (Quests.EveryCharacter, e.g.
    /// EndGameAvailable, whose row is Kitava's Act 10 penalty) are not quest progress and give nothing here.</summary>
    public Dictionary<uint, int> Stats(IEnumerable<string> flags)
    {
        var sum = new Dictionary<uint, int>();
        foreach (var f in flags.Distinct().Where(f => !Quests.EveryCharacter.Contains(f)))
            foreach (var (stat, value) in Find(f)?.Stats ?? [])
                sum[stat] = sum.GetValueOrDefault(stat) + value;
        return sum;
    }

    public static QuestStaticRewards Default = default!;

    public static QuestStaticRewards Load(string folder = "data")
    {
        var result = new QuestStaticRewards();
        if (!ClientTables.Has("QuestStaticRewards") || !ClientTables.Has("QuestFlags")) return result;
        string[] flags, stats = [];
        flags = [.. ClientTables.Table("QuestFlags").Select(f => f.Text("Id") ?? "")];
        if (ClientTables.Has("Stats"))
        {
            stats = [.. ClientTables.Table("Stats").Select(s => s.Text("Id") ?? "")];
        }
        int messageCount = ClientTables.Has("ClientStrings") ? ClientTables.Table("ClientStrings").Count : 0;
        foreach (var r in ClientTables.Table("QuestStaticRewards"))
        {
            if (r.IntOrNull("QuestFlag") is not int fv || fv is not (>= 0 and var f) || f >= flags.Length) continue;
            int Int(string name) => (r.IntOrNull(name) ?? 0);
            var keys = r.Ints("StatsKeys");
            var values = r.Ints("StatValues");
            var statList = keys.Zip(values).Where(p => p.First >= 0 && p.First < stats.Length).Select(p => ((uint)p.First + 1, p.Second)).ToList();
            ushort? message = r.LongOrNull("ClientStringsKey") is long m and >= 0 and < 0x7fff && m < messageCount
                ? (ushort)m : null;
            result.byFlag[flags[f]] = new(flags[f], Int("__col1"), Int("__col5"), Int("__col7"), statList) { Message = message };
        }
        return result;
    }
}

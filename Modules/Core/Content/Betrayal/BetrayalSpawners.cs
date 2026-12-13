using GameServer.Core;

namespace GameServer.Modules.Betrayal;

/// <summary>The Syndicate spawner's level brackets, monster weights and placement groups.</summary>
internal static class BetrayalSpawners
{
    const string Prefix = "Metadata/Monsters/LeagueBetrayal/";

    // The unnamed columns are inferred from the repeating portal, cart and single-use
    // grave rows. __col3 and __col6..7 are in milliseconds. __col18 caps the active
    // cohort, while __col33..34 give the total as for Deepwater's spawners.
    internal sealed record Row(int Level, int[] Varieties, int[] Weights, double Delay,
        int MinInterval, int MaxInterval, int Limit, int Min, int Max)
    {
        readonly int total = Weights.Length == Varieties.Length ? Weights.Sum() : 0;

        public int Pick(Random random)
        {
            if (total <= 0) return Varieties[random.Next(Varieties.Length)];
            int roll = random.Next(total);
            for (int i = 0; i < Weights.Length; i++)
                if ((roll -= Weights[i]) < 0) return Varieties[i];
            return Varieties[^1];
        }

        public int Count(Random random) => random.Next(Min, Max + 1);
        public double Interval(Random random) => random.Next(MinInterval, MaxInterval + 1) / 1000d;
    }

    internal sealed record Group(int Level, int Count, int Near, int Far);
    static Dictionary<string, Row[]> rows = [];
    static Dictionary<string, Group[]> groups = [];

    internal static void Load()
    {
        var data = ClientTables.TableOrEmpty("TableMonsterSpawners")
            .Where(r => r.Text("Metadata") is { } path && path.StartsWith(Prefix, StringComparison.Ordinal));
        rows = data.GroupBy(r => r.Text("Metadata")!).ToDictionary(g => g.Key, g => g.Select(r =>
            new Row(r.Int("AreaLevel"), [.. r.Ints("SpawnsMonsters")], [.. r.Ints("__col28")], r.Int("__col3") / 1000d,
                r.Int("__col6"), r.Int("__col7"), r.Int("__col18"), r.Int("__col33"), r.Int("__col34")))
            .Where(r => r.Varieties.Length > 0 && r.Min > 0 && r.Max >= r.Min && r.MaxInterval >= r.MinInterval)
            .OrderByDescending(r => r.Level).ToArray(), StringComparer.Ordinal);
        var names = ClientTables.TableOrEmpty("MonsterSpawnerGroups")
            .Where(r => r.Text("Id") is { } name && rows.ContainsKey(name)).ToDictionary(r => r.Index, r => r.Text("Id")!);
        groups = ClientTables.TableOrEmpty("MonsterSpawnerGroupsPerLevel")
            .Where(r => names.ContainsKey(r.Int("MonsterSpawnerGroupsKey")))
            .GroupBy(r => names[r.Int("MonsterSpawnerGroupsKey")]).ToDictionary(g => g.Key, g => g.Select(r =>
                new Group(r.Int("MinLevel"), r.Int("__col2"), r.Int("__col3"), r.Int("__col4")))
                .OrderByDescending(r => r.Level).ToArray(), StringComparer.Ordinal);
    }

    internal static Row? For(string metadata, int level)
    {
        if (rows.TryGetValue(metadata, out var list))
            foreach (var row in list)
                if (row.Level <= level) return row;
        return null;
    }

    internal static Group? Placement(string metadata, int level) =>
        groups.GetValueOrDefault(metadata)?.FirstOrDefault(g => g.Level <= level);
}

// The bandit lords' table, apart from BanditChoices' game code and free of its `using static Game` / `using static
// Program`: the act tables (Modules/Core/World/QuestObjects/Acts/Act2.cs) name it, and the offline exit audit
// (scripts/re/exits) compiles the act tables and this file without the module. One source of truth for both.
public static partial class BanditChoices
{
    public sealed record Bandit(string Area, string Variety, string Name, string Amulet, string Kind, int Quest, byte VoteType, int HandInIndex)
    {
        public string Killed { get; } = $"a2b-Killed{Kind}Bandit";
        public string Ally { get; } = $"a2b-{Kind}Ally";
        public string Started { get; } = $"a2q{Quest}-ReceivedQuest";
        public string Reward { get; } = $"a2q{Quest}-QuestRewardTaken";
    }

    public static readonly Bandit Kraityn = new("1_2_4", "Metadata/Monsters/BanditLeaderDexInt/BanditLeaderKraityn", "Kraityn", "DexAmulet", "Dex", 1, 2, 0);
    public static readonly Bandit Alira = new("1_2_9", "Metadata/Monsters/BanditLeaderInt/BanditLeaderAlira", "Alira", "IntAmulet", "Int", 2, 0, 2);
    public static readonly Bandit Oak = new("1_2_12", "Metadata/Monsters/BanditLeaderStrDex/BanditLeaderOak", "Oak", "StrAmulet", "Str", 3, 1, 2);

    public static readonly IReadOnlyList<Bandit> All = [Kraityn, Alira, Oak];

    const string AmuletPath = "Metadata/Items/QuestItems/BanditAmulets/";

    public static string AmuletId(Bandit bandit) => AmuletPath + bandit.Amulet;
}

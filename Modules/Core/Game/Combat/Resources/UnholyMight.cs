using GameServer.Core.World;

public static partial class Game
{
    const ushort UnholyMightRow = 297;
    const double MaliciousIntentSeconds = 4;

    sealed class UnholyMightWindow(GameArea area)
    {
        public readonly GameArea Area = area;
        public int Refresh;
    }

    static readonly RuleTable<Player, UnholyMightWindow> UnholyMightWindows = new();
    static readonly IReadOnlyDictionary<uint, int> UnholyMightStats = new Dictionary<uint, int>
    {
        [Stat.HasUnholyMight] = 1,
        [Stat.BasePhysicalDamagePctToConvertToChaos] = 100,
        [Stat.WitheredOnHitFor2SecondsPctChance] = 25,
    };

    static void UnholyMightOnMeleeKill(Player player, SpawnedMonster killed, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnMeleeKillPct);
        if (chance <= 0 || !killed.Hostile || player.PlayerLife == 0 || !RandomRolls.Chance(chance, 100, AreaRng(player)))
            return;

        var area = player.Area;
        var window = UnholyMightWindows.GetValue(player, _ => new(area));
        if (!ReferenceEquals(window.Area, area))
        {
            ClearUnholyMight(player);
            UnholyMightWindows.AddOrUpdate(player, window = new(area));
        }
        int refresh = ++window.Refresh;
        area.SetStatBuff(new EntityId(player.Id), window, UnholyMightStats);
        area.Buffs.Set(player.Id, BuffRows.Spec(UnholyMightRow, player.Id, UnholyMightStats, MaliciousIntentSeconds));
        AfterSeconds(player, MaliciousIntentSeconds, () =>
        {
            if (UnholyMightWindows.TryGetValue(player, out var current) && ReferenceEquals(current, window)
                && window.Refresh == refresh) ClearUnholyMight(player);
        });
    }

    static void ClearUnholyMight(Player player)
    {
        if (!UnholyMightWindows.TryGetValue(player, out var window)) return;
        UnholyMightWindows.Remove(player);
        window.Area.RemoveStatBuff(new EntityId(player.Id), window);
        window.Area.Buffs.Clear(player.Id, UnholyMightRow, player.Id);
    }
}

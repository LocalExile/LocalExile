public static partial class Game
{
    const ushort ViperUnholyMightBuff = 297;
    sealed record ViperUnholyMight(GameArea Area, int Epoch, double Until);
    static readonly RuleTable<Player, ViperUnholyMight> ViperUnholyMights = new();

    static bool IsViperStrike(string? effect) =>
        effect is "ViperStrike" or "ViperStrikeAltX" or "ViperStrikeAltY" or "ViperStrikeRoyale";

    static void GrantViperUnholyMightLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        const double seconds = 4;
        ViperUnholyMights.AddOrUpdate(player, new(player.Area, player.ProjectileEpoch, now + seconds));
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(ViperUnholyMightBuff, player.Id,
            new Dictionary<uint, int> { [Stat.HasUnholyMight] = 1 }, seconds, tag: 1));
        MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        PresentIn(player, seconds);
    }

    static bool ViperUnholyMightActive(Player player, double now)
    {
        if (!ViperUnholyMights.TryGetValue(player, out var effect)) return false;
        if (ReferenceEquals(effect.Area, player.Area) && player.ProjectileEpoch == effect.Epoch
            && player.PlayerLife > 0 && now < effect.Until)
        {
            StatsChangeIn(effect.Until - now);
            return true;
        }
        EndViperUnholyMightLocked(player);
        return false;
    }

    static void EndViperUnholyMightLocked(Player player)
    {
        if (!ViperUnholyMights.TryGetValue(player, out var effect) || !ViperUnholyMights.Remove(player)) return;
        if (ReferenceEquals(effect.Area, player.Area)) player.Area.Buffs.Clear(player.Id, ViperUnholyMightBuff, player.Id, tag: 1);
    }
}

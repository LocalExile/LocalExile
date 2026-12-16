public static partial class Game
{
    const ushort TimedUnholyMightBuff = 297;
    sealed record TimedUnholyMight(GameArea Area, int Epoch, double Until);
    static readonly RuleTable<Player, TimedUnholyMight> TimedUnholyMights = new();

    static bool IsViperStrike(string? effect) =>
        effect is "ViperStrike" or "ViperStrikeAltX" or "ViperStrikeAltY" or "ViperStrikeRoyale";

    static void GrantTimedUnholyMightLocked(Player player, double now, double seconds)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        seconds /= RecipientEffectTime.Rate(1, PlayerStatValues(player).GetValueOrDefault);
        if (TimedUnholyMights.TryGetValue(player, out var old) && ReferenceEquals(old.Area, player.Area)
            && old.Epoch == player.ProjectileEpoch && old.Until >= now + seconds) return;
        TimedUnholyMights.AddOrUpdate(player, new(player.Area, player.ProjectileEpoch, now + seconds));
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(TimedUnholyMightBuff, player.Id,
            new Dictionary<uint, int> { [Stat.HasUnholyMight] = 1 }, seconds, tag: 1));
        MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        PresentIn(player, seconds);
    }

    static bool TimedUnholyMightActive(Player player, double now)
    {
        if (!TimedUnholyMights.TryGetValue(player, out var effect)) return false;
        if (ReferenceEquals(effect.Area, player.Area) && player.ProjectileEpoch == effect.Epoch
            && player.PlayerLife > 0 && now < effect.Until)
        {
            StatsChangeIn(effect.Until - now);
            return true;
        }
        EndTimedUnholyMightLocked(player);
        return false;
    }

    static void EndTimedUnholyMightLocked(Player player)
    {
        if (!TimedUnholyMights.TryGetValue(player, out var effect) || !TimedUnholyMights.Remove(player)) return;
        if (ReferenceEquals(effect.Area, player.Area)) player.Area.Buffs.Clear(player.Id, TimedUnholyMightBuff, player.Id, tag: 1);
    }
}

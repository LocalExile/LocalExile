using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort HerBlessingBuffRow = 512;
    const double HerBlessingSeconds = 3;
    const int HerBlessingFirePerMinute = 1980;
    static readonly RuleTable<Player, HerBlessingWindow> HerBlessings = new();
    static readonly Dictionary<uint, int> HerBlessingBuffStats = new()
    {
        [Stat.HaveHerBlessing] = 1,
        [Stat.BaseFireDamagePctOfMaximumLifePlusMaximumESTakenPerMinute] = HerBlessingFirePerMinute,
    };

    sealed class HerBlessingWindow
    {
        public double At, Until, TakenCarry, BypassCarry;
    }

    static void HerBlessingOnIgniteLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || !CurrentGameWork) return;
        var sources = StatSourceValues(player);
        if (!RandomRolls.Chance(sources.GetValueOrDefault(Stat.GainHerBlessingFor3SecondsOnIgnitePct), 100, AreaRng(player)))
            return;

        var state = HerBlessings.GetOrCreateValue(player);
        if (now >= state.Until)
        {
            AdvanceHerBlessingDamageLocked(player, now, PlayerStatValues(player));
            if (player.PlayerLife == 0) return;
            state = HerBlessings.GetOrCreateValue(player);
            state.At = now;
        }
        state.Until = now + HerBlessingSeconds;
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(HerBlessingBuffRow, player.Id, HerBlessingBuffStats, HerBlessingSeconds));
        MarkPlayerStats(player, PlayerStatStep.PanelDefaults);
        ResourceEffectsOf(player);

        int blind = sources.GetValueOrDefault(Stat.BlindNearbyEnemiesWhenGainingHerBlessingPct);
        if (!RandomRolls.Chance(blind, 100, AreaRng(player))) return;
        const int radius = 30;
        var at = player.Walk.Position(now);
        var input = (100, sources.GetValueOrDefault(Stat.BlindEffectPlusPct), BlindSeconds(sources.GetValueOrDefault));
        foreach (var (id, enemy) in player.Area.MonstersNear(at, radius))
            if (Dist(enemy.Walk.Position(now), at) <= radius) InflictMonsterBlind(player, id, enemy, now, input);
    }

    static void ApplyHerBlessingStats(Player player, StatMap stats)
    {
        if (player.PlayerLife == 0 || !HerBlessings.TryGetValue(player, out var state)
            || ProjectileWorldTime(player) >= state.Until) return;

        StatsChangeAt(state.Until, () => ProjectileWorldTime(player));
        stats[Stat.HaveHerBlessing] = 1;
        int avoid = stats.GetValueOrDefault(Stat.AvoidFreezeChillIgnitePctWithHerBlessing);
        AddTo(stats, Stat.BaseAvoidFreezePct, avoid);
        AddTo(stats, Stat.BaseAvoidChillPct, avoid);
        AddTo(stats, Stat.BaseAvoidIgnitePct, avoid);
        int speed = stats.GetValueOrDefault(Stat.AttackAndMovementSpeedPlusPctWithHerBlessing);
        AddTo(stats, Stat.AttackSpeedPlusPct, speed);
        AddTo(stats, Stat.BaseMovementVelocityPlusPct, speed);
    }

    static void AdvanceHerBlessingDamageLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (!HerBlessings.TryGetValue(player, out var state)) return;
        double until = Math.Min(now, state.Until);
        if (until > state.At)
        {
            double seconds = FireDamageTime(player, stats.GetValueOrDefault, GuardDamageOverTime(player, DamageType.Fire)).Seconds(state.At, until);
            state.At = until;
            double raw = PercentageDegenerationPerMinute(HerBlessingBuffStats, DamageType.Fire,
                player.PlayerMaxLife, player.Pools.EnergyShield) * seconds / 60;
            ApplyUniqueSelfFireDamageLocked(player, now, stats, raw, ref state.TakenCarry, ref state.BypassCarry);
        }
        if (now >= state.Until) ClearHerBlessing(player);
    }

    static void ClearHerBlessing(Player player)
    {
        if (!HerBlessings.TryGetValue(player, out _)) return;
        HerBlessings.Remove(player);
        player.Area.Buffs.Clear(player.Id, HerBlessingBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.PanelDefaults);
    }
}

internal sealed class LastBreathRecovery
{
    internal const ushort BuffRow = 212;
    const double Duration = 4;
    readonly List<(double At, double Until, double PerSecond)> uses = [];
    bool visible;
    public bool Any => uses.Count != 0;

    public void Add(Player player, double now, uint paidMana, int percent)
    {
        uses.Add((now, now + Duration, paidMana * (double)percent / 100));
        player.Area.Buffs.Set(player.Id, new(BuffRow, player.Id, Values: [(uint)percent], U68: Buff.Seconds(Duration)));
        visible = true;
    }

    public double Take(Player player, double from, double now)
    {
        double amount = 0;
        foreach (var (start, end, rate) in uses)
            amount += rate * Math.Max(0, Math.Min(now, end) - Math.Max(from, start));
        uses.RemoveAll(use => use.Until <= now);
        if (uses.Count == 0) Clear(player);
        return amount;
    }

    public void Interrupt(Player player, double now)
    {
        for (int i = 0; i < uses.Count; i++)
        {
            var use = uses[i];
            if (use.Until > now) uses[i] = (use.At, now, use.PerSecond);
        }
        RemoveBuff(player);
    }

    public void Clear(Player player)
    {
        uses.Clear();
        RemoveBuff(player);
    }

    void RemoveBuff(Player player)
    {
        if (!visible) return;
        player.Area.Buffs.Clear(player.Id, BuffRow, player.Id);
        visible = false;
    }
}

public static partial class Game
{
    static void ApplyLastBreathForPaidManaLocked(Player player, ResourceEffectsState state, uint paid, double now)
    {
        int percent = player.RecoveryFlaskStats.HighestActiveValue(player.FlaskEffects, Stat.LocalFlaskLifeGainOnSkillUsePctManaCost, now);
        if (percent > 0) (state.LastBreath ??= new()).Add(player, now, paid, percent);
    }

    internal static double TakeLastBreathLocked(Player player, double from, double now, Func<uint, int> get)
    {
        if (player.ResourceEffectsState is not ResourceEffectsState { LastBreath: { } lastBreath } state
            || !ResourceEffectsCurrent(player, state)) return 0;
        double life = lastBreath.Take(player, from, now);
        if (!lastBreath.Any) state.LastBreath = null;
        return life <= 0 || LifeRecovery.NonLeechBlocked(get) ? 0
            : life * Math.Max(0, 1 + get(Stat.LifeRecoveryRatePlusPct) / 100d)
                * PanelStats.MapRecoveryMultiplier(get)
                * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.LifeRecoverySpeedPlusPctFinalFromMap);
    }
}

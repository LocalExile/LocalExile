using GameServer.Core.World;

public static partial class Game
{
    sealed class BurningProtection
    {
        public int Epoch;
        public bool TakingFireDamage;
        public double StoppedAt = double.NegativeInfinity;
    }

    const uint KaomsBurningProtection = Stat.TakeNoFireDamageOverTimeIfStoppedTakingFireDamageOverTimeRecently;
    static readonly RuleTable<Player, BurningProtection> BurningProtectionOf = new();

    internal static void ObserveBurningProtection(Player player, double now, bool hasBurning, Func<uint, int> stat)
    {
        if (stat(KaomsBurningProtection) == 0 || player.PlayerLife == 0)
        {
            BurningProtectionOf.Remove(player);
            return;
        }
        var state = BurningProtectionOf.GetOrCreateValue(player);
        if (state.Epoch != player.IncomingHitEpoch)
        {
            state.Epoch = player.IncomingHitEpoch;
            state.TakingFireDamage = false;
            state.StoppedAt = double.NegativeInfinity;
        }
        if (now < state.StoppedAt + RecentEvents.WindowSeconds) return;
        if (state.TakingFireDamage && !hasBurning) state.StoppedAt = now;
        state.TakingFireDamage = hasBurning;
    }

    internal static DamageTakenWindow FireDamageTime(Player player, Func<uint, int> stat,
        DamageTakenWindow guard = default)
    {
        return stat(KaomsBurningProtection) == 0 ? guard : BurningProtectionWindow(player, guard);
    }

    static DamageTakenWindow BurningProtectionWindow(Player player, DamageTakenWindow guard = default)
    {
        if (!BurningProtectionOf.TryGetValue(player, out var state)
            || state.Epoch != player.IncomingHitEpoch || !double.IsFinite(state.StoppedAt)) return guard;
        return guard with { BlockedFrom = state.StoppedAt, BlockedUntil = state.StoppedAt + RecentEvents.WindowSeconds };
    }

    static bool IsTakingBurningDamage(Player player, double now, double righteousFire, Func<uint, int> stat)
    {
        if (InGracePeriod(player) || player.Immune || stat(Stat.BaseCannotBeDamaged) > 0
            || ConvertsElementalDamageToHealing(DamageType.Fire, stat)) return false;
        Span<double> typed = stackalloc double[5];
        player.Degens.GetTypedRates(typed);
        return righteousFire > 0 || typed[(int)DamageType.Fire] > 0
            || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now) > 0
                && (!DamageImmunities.From(stat).Contains(DamageType.Fire) || HasOverTimeShift(DamageType.Fire, stat, out _))
            || SelfBurning(player, now);
    }

    static bool SelfBurning(Player player, double now) =>
        HerEmbraces.TryGetValue(player, out var embrace) && now < embrace.Until && embrace.PerSecond > 0
        || HerBlessings.TryGetValue(player, out var blessing) && now < blessing.Until
        || FlameTouchedActive(player)
        || ChargeSessions.TryGetValue(player, out var session) && session.Degeneration is { Active: true } charge
            && charge.PerMinute[0] > 0 && now < charge.HitUntil && !session.Converted(ChargeType.Endurance)
            && session.Effective(ChargeType.Endurance) > 0;
}

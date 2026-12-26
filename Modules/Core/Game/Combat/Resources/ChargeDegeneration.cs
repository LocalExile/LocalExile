using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// The coefficients belong to qualified physical sources; the charge session owns their time intervals.
public sealed class ChargeDegeneration
{
    public const uint Cold = Stat.ColdDamageTakenPerMinutePerFrenzyChargeWhileMoving;
    public const uint Fire = Stat.FireDamageTakenPerMinutePerEnduranceChargeIfYouHaveBeenHitRecently;
    public const uint Lightning = Stat.LightningDamageTakenPerMinutePerPowerChargeIfHaveCritRecently;
    public static readonly uint[] Coefficients = [Fire, Cold, Lightning];
    public static readonly DamageType[] Types = [DamageType.Fire, DamageType.Cold, DamageType.Lightning];
    public double At = double.NaN, HitUntil, CritUntil;
    // Keep the first three slots compatible with carried sessions. Fire can also add
    // physical damage, and every element can be taken as chaos.
    internal static readonly DamageType[] Destinations = [.. Types, DamageType.Physical, DamageType.Chaos];
    public readonly double[] Pending = new double[5], TakenCarry = new double[5], BypassCarry = new double[5];
    public int[] PerMinute = new int[3];
    public object? Rules;
    public int Epoch;
    public uint[] Hosts = [];
    public Item[] Items = [];
    public bool Active;

    internal readonly Lock Gate = new();
    internal long Lifetime { get; private set; }

    public void Clear(double at)
    {
        lock (Gate)
        {
            Lifetime++;
            At = at; HitUntil = CritUntil = 0; Active = false;
            Array.Clear(Pending); Array.Clear(TakenCarry); Array.Clear(BypassCarry);
            Array.Clear(PerMinute); Hosts = []; Items = [];
        }
    }

    public void Advance(double now, ChargeSession session, Func<double, double, double> moving) =>
        Advance(now, session, moving, null);

    internal void Advance(double now, ChargeSession session, Func<double, double, double> moving,
        Func<DamageType, DamageTakenWindow>? taken, Func<uint, int>? stats = null)
    {
        if (!double.IsFinite(now)) return;
        Span<double> accrued = stackalloc double[5];
        Span<int> rates = stackalloc int[3];
        double start, hit, crit;
        long? generation = null;
        while (true)
        {
            lock (Gate)
            {
                if (double.IsNaN(At)) { At = now; return; }
                generation ??= Lifetime;
                if (generation != Lifetime || now <= At) return;
                if (PerMinute[0] <= 0 && PerMinute[1] <= 0 && PerMinute[2] <= 0) { At = now; return; }
                start = At;
                hit = HitUntil;
                crit = CritUntil;
                PerMinute.AsSpan(0, 3).CopyTo(rates);
            }
            // Movement, guards and stats can re-enter settlement or wait on another player.
            // Only commit a complete interval. If another caller won, price just the remaining tail.
            accrued.Clear();
            Accrue(start, now, hit, crit, rates, session, moving, taken, stats, accrued);
            lock (Gate)
            {
                if (generation != Lifetime || now <= At) return;
                if (At != start || !hit.Equals(HitUntil) || !crit.Equals(CritUntil)
                    || !rates.SequenceEqual(PerMinute.AsSpan(0, 3))) continue;
                for (int i = 0; i < accrued.Length; i++) Pending[i] += accrued[i];
                At = now;
                return;
            }
        }
    }

    static void Accrue(double start, double now, double hit, double crit, ReadOnlySpan<int> rates,
        ChargeSession session, Func<double, double, double> moving, Func<DamageType, DamageTakenWindow>? taken,
        Func<uint, int>? stats, Span<double> accrued)
    {
        for (int i = 0; i < 3; i++)
        {
            var type = i == 0 ? ChargeType.Endurance : i == 1 ? ChargeType.Frenzy : ChargeType.Power;
            if (rates[i] <= 0) continue;
            var (minimum, count, expiry) = session.DegenerationSource(type);
            double end = Math.Min(now, i == 0 ? hit : i == 2 ? crit : double.PositiveInfinity);
            if (end <= start || count <= 0 && minimum <= 0) continue;
            // Only the original frenzy component requires movement. The final damage
            // type determines the guard window, resistance and resource routing.
            var packet = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(Types[i], rates[i], rates[i]),
                stats ?? session.ObservedStat);
            for (int slot = 0; slot < Destinations.Length; slot++)
            {
                var target = Destinations[slot];
                double rate = packet[target].Min;
                if (rate <= 0) continue;
                var damageTime = taken?.Invoke(target) ?? default;
                double Seconds(double until) => i == 1
                    ? damageTime.MovingSeconds(start, until, moving) : damageTime.Seconds(start, until);
                double seconds = minimum * Seconds(end)
                    + Math.Max(0, count - minimum) * Seconds(Math.Min(end, expiry));
                accrued[slot] += seconds * rate / 60d;
            }
        }
    }

    internal void Drain(Span<double> amounts)
    {
        lock (Gate)
        {
            Pending.CopyTo(amounts);
            Array.Clear(Pending);
        }
    }
}

public static partial class Game
{
    public sealed record CarriedChargeDegeneration(uint[] Hosts, double HitSeconds, double CritSeconds,
        double[] Pending, double[] TakenCarry, double[] BypassCarry);

    static void ConfigureChargeDegeneration(Player player, IReadOnlyList<ItemModStats.Worn> worn, HashSet<uint> inactive)
    {
        var session = ChargesOf(player); var state = session.Degeneration;
        double now = ResourceEffectsTime(player);
        var active = worn.Where(w => !inactive.Contains(w.Id)).ToArray();
        var items = active.Select(w => w.Item).ToArray();
        bool current = CurrentGameWork;
        Item[] previous;
        long generation;
        lock (state.Gate)
        {
            if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch
                || !current || player.Closed || player.RageRetired || player.PlayerLife == 0)
            {
                state.Clear(now);
                state.Rules = CombatLifetime;
                state.Epoch = player.ProjectileEpoch;
            }
            previous = state.Items;
            generation = state.Lifetime;
        }
        if (player.LeavingArea || !current || player.Closed || player.RageRetired || player.PlayerLife == 0)
            return;
        session.SettleDegeneration(now);
        if (items.Length != previous.Length || items.Where((item, i) => !ReferenceEquals(item, previous[i])).Any())
        {
            var raw = ItemModStats.Sum(items, ItemsFor(player).Mods);
            var rates = ChargeDegeneration.Coefficients.Select(n => Math.Max(0, raw.GetValueOrDefault(n))).ToArray();
            var hosts = active.Where(w => ItemModStats.Sum([w.Item], ItemsFor(player).Mods)
                .Any(s => ChargeDegeneration.Coefficients.Contains(s.Key) && s.Value > 0))
                .Select(w => w.Id).Order().ToArray();
            if (!CurrentGameWork) return;
            lock (state.Gate)
            {
                if (generation != state.Lifetime || !ReferenceEquals(previous, state.Items)
                    || player.PlayerLife == 0 || player.LeavingArea
                    || state.Epoch != player.ProjectileEpoch || player.Closed || player.RageRetired) return;
                state.PerMinute = rates;
                state.Items = items;
                state.Hosts = hosts;
                state.Active = hosts.Length > 0;
            }
        }
        else
        {
            lock (state.Gate) state.Active = state.Hosts.Length > 0;
        }
        if (state.Active) ResourceEffectsOf(player);
    }

    static bool ChargeFireDegenerationActive(Player player, double now)
    {
        var session = ChargesOf(player); var state = session.Degeneration;
        return state.Active && state.PerMinute[0] > 0 && now < state.HitUntil && !session.Converted(ChargeType.Endurance)
            && session.Effective(ChargeType.Endurance) > 0;
    }

    public static bool ChargeDegenerationActive(Player player)
    {
        var session = ChargesOf(player); var state = session.Degeneration; double now = ResourceEffectsTime(player);
        return state.Active && (ChargeFireDegenerationActive(player, now)
            || state.PerMinute[1] > 0 && player.Walk.Moving(now) && !session.Converted(ChargeType.Frenzy) && session.Effective(ChargeType.Frenzy) > 0
            || state.PerMinute[2] > 0 && now < state.CritUntil && !session.Converted(ChargeType.Power) && session.Effective(ChargeType.Power) > 0);
    }

    // The source owns elapsed time and the guard window. The final type owns the
    // resistance, damage multipliers and the resource from which the amount is paid.
    static int TakeSelfDotComponent(Player player, DamageType type, double raw, double now,
        IReadOnlyDictionary<uint, int> stats, Func<uint, int> Get, (int Physical, int Elemental) reduction,
        ref double takenCarry, ref double bypassCarry)
    {
        double resistance = type == DamageType.Physical ? 0
            : Math.Clamp((long)DamageTakenResistance(player, type) + (type == DamageType.Chaos
                ? Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0), -200, MaxResistance(player, type));
        int damage = PlayerTakenOverTime(player, raw * (1 - resistance / 100d) * TypedDotFinalFactor(type, Get),
            Get, ref takenCarry, IncomingResourceDefences.LessTakenPct(player.Pools, Get),
            typedIncreasedPct: TypedDotIncreasedPct(type, Get, player.InCausticCloud)
                + (type == DamageType.Physical && player.Walk.Moving(now) ? Get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving) : 0),
            reductionPct: type == DamageType.Physical ? Math.Clamp(reduction.Physical, 0, DamageModel.DamageReductionCap)
                : type == DamageType.Chaos ? 0 : Math.Clamp(reduction.Elemental, 0, DamageModel.DamageReductionCap),
            finalTakenPct: DamageTypes.IsElemental(type) ? 0 : Get(IncomingResourceDefences.UnhingedSaneDamageFinal));
        return type == DamageType.Chaos ? DamagePlayerChaosOverTime(player, damage, now, stats)
            : DamagePlayerNonChaosOverTime(player, type, damage, now, Get, ref bypassCarry);
    }

    public static int AdvanceChargeDegenerationLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        var session = ChargesOf(player); var state = session.Degeneration;
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch
            || player.Closed || player.LeavingArea || player.RageRetired || !CurrentGameWork)
        { state.Clear(now); return 0; }
        lock (state.Gate)
            if (!state.Active && !state.Pending.Any(p => p > 0)) return 0;
        int Get(uint name) => GolemStat(stats, name);
        state.Advance(now, session, player.Walk.MovingSeconds, session.DegenerationDamageTime, Get);
        var immune = PlayerImmunities(player, stats);
        var reduction = PlayerDamageReduction(player, stats, hit: false);
        // Only the owner applies damage. Peers may accrue the next interval during application.
        Span<double> amounts = stackalloc double[5];
        state.Drain(amounts);
        int total = 0;
        for (int i = 0; i < ChargeDegeneration.Destinations.Length; i++)
        {
            double raw = amounts[i];
            var type = ChargeDegeneration.Destinations[i];
            if (raw <= 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea || !CurrentGameWork
                || InGracePeriod(player) || InTown(player) || player.Immune || Get(Stat.BaseCannotBeDamaged) != 0 || HardcoreProgressBlocked(player)
                || immune.Contains(type)) continue;
            int life = TakeSelfDotComponent(player, type, raw, now, stats, Get, reduction,
                ref state.TakenCarry[i], ref state.BypassCarry[i]);
            life = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, life, now, Get);
            player.PlayerLife = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - life), now);
            total = ActorScale.Saturate((long)total + life);
        }
        if (player.PlayerLife == 0) { state.Clear(now); player.InvalidateIncomingHits(); RecordHardcoreDeath(player); }
        return total;
    }

    public static CarriedChargeDegeneration CaptureChargeDegeneration(Player player, double at)
    {
        var session = ChargesOf(player); session.SettleDegeneration(at); var state = session.Degeneration;
        lock (state.Gate)
        {
            return new([.. state.Hosts], Math.Max(0, state.HitUntil - at), Math.Max(0, state.CritUntil - at),
                [.. state.Pending], [.. state.TakenCarry], [.. state.BypassCarry]);
        }
    }
    public static void RestoreChargeDegeneration(Player player, CarriedChargeDegeneration value, double at)
    {
        var state = ChargesOf(player).Degeneration;
        lock (state.Gate)
        {
            state.Clear(at);
            state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch; state.Hosts = [.. value.Hosts];
            state.HitUntil = at + value.HitSeconds; state.CritUntil = at + value.CritSeconds;
            value.Pending.CopyTo(state.Pending, 0);
            value.TakenCarry.CopyTo(state.TakenCarry, 0);
            value.BypassCarry.CopyTo(state.BypassCarry, 0);
        }
    }
}

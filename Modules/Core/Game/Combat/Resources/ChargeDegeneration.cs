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

    public void Clear(double at)
    {
        At = at; HitUntil = CritUntil = 0; Active = false;
        Array.Clear(Pending); Array.Clear(TakenCarry); Array.Clear(BypassCarry);
        Array.Clear(PerMinute); Hosts = []; Items = [];
    }

    public void Advance(double now, ChargeSession session, Func<double, double, double> moving) =>
        Advance(now, session, moving, null);

    internal void Advance(double now, ChargeSession session, Func<double, double, double> moving, Func<DamageType, DamageTakenWindow>? taken, Func<uint, int>? stats = null)
    {
        if (double.IsNaN(At)) { At = now; return; }
        if (now <= At) return;
        for (int i = 0; i < 3; i++)
        {
            var type = i == 0 ? ChargeType.Endurance : i == 1 ? ChargeType.Frenzy : ChargeType.Power;
            if (PerMinute[i] <= 0 || session.Converted(type)) continue;
            var limits = session.Limits(type);
            int minimum = limits.Minimum, count = session.Effective(type);
            double end = Math.Min(now, i == 0 ? HitUntil : i == 2 ? CritUntil : double.PositiveInfinity);
            if (end <= At || count <= 0 && minimum <= 0) continue;
            // Only the original frenzy component requires movement. The final damage
            // type determines the guard window, resistance and resource routing.
            var packet = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(Types[i], PerMinute[i], PerMinute[i]),
                stats ?? session.ObservedStat);
            for (int slot = 0; slot < Destinations.Length; slot++)
            {
                var target = Destinations[slot];
                double rate = packet[target].Min;
                if (rate <= 0) continue;
                var damageTime = taken?.Invoke(target) ?? default;
                double Seconds(double until) => i == 1 ? damageTime.MovingSeconds(At, until, moving) : damageTime.Seconds(At, until);
                double seconds = minimum * Seconds(end)
                    + Math.Max(0, count - minimum) * Seconds(Math.Min(end, session.State.ExpiresAt(type)));
                Pending[slot] += seconds * rate / 60d;
            }
        }
        At = now;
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
        if (!ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch
            || !CurrentGameWork || player.Closed || player.RageRetired || player.PlayerLife == 0)
        {
            state.Clear(now); state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch;
            state.Items = []; state.Hosts = []; Array.Clear(state.PerMinute);
        }
        if (player.LeavingArea || !CurrentGameWork || player.Closed || player.RageRetired || player.PlayerLife == 0) return;
        session.SettleDegeneration(now);
        if (items.Length != state.Items.Length || items.Where((item, i) => !ReferenceEquals(item, state.Items[i])).Any())
        {
            var raw = ItemModStats.Sum(items, ItemsFor(player).Mods);
            state.PerMinute = ChargeDegeneration.Coefficients.Select(n => Math.Max(0, raw.GetValueOrDefault(n))).ToArray();
            state.Items = items;
            state.Hosts = active.Where(w => ItemModStats.Sum([w.Item], ItemsFor(player).Mods)
                .Any(s => ChargeDegeneration.Coefficients.Contains(s.Key) && s.Value > 0)).Select(w => w.Id).Order().ToArray();
        }
        state.Active = state.Hosts.Length > 0;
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
        if (!state.Active && !state.Pending.Any(p => p > 0)) return 0;
        int Get(uint name) => GolemStat(stats, name);
        state.Advance(now, session, player.Walk.MovingSeconds, session.DegenerationDamageTime, Get);
        var immune = PlayerImmunities(player, stats);
        var reduction = PlayerDamageReduction(player, stats, hit: false);
        int total = 0;
        for (int i = 0; i < ChargeDegeneration.Destinations.Length; i++)
        {
            double raw = state.Pending[i]; state.Pending[i] = 0;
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
        return new([.. state.Hosts], Math.Max(0, state.HitUntil - at), Math.Max(0, state.CritUntil - at),
            [.. state.Pending], [.. state.TakenCarry], [.. state.BypassCarry]);
    }
    public static void RestoreChargeDegeneration(Player player, CarriedChargeDegeneration value, double at)
    {
        var state = ChargesOf(player).Degeneration; state.Clear(at);
        state.Rules = CombatLifetime; state.Epoch = player.ProjectileEpoch; state.Hosts = [.. value.Hosts];
        state.HitUntil = at + value.HitSeconds; state.CritUntil = at + value.CritSeconds;
        value.Pending.CopyTo(state.Pending, 0); value.TakenCarry.CopyTo(state.TakenCarry, 0); value.BypassCarry.CopyTo(state.BypassCarry, 0);
    }
}

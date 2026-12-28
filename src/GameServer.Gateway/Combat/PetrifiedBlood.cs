/// <summary>Petrified Blood's active buff and the life loss it defers. The buff reserves mana and, while it runs,
/// prevents a share of the life loss a hit would deal below half Life, then loses part of that prevented amount over
/// four seconds. The state keeps each hit's deferred loss as its own four-second segment, so overlapping hits add their
/// rates instead of refreshing one shared pool.</summary>
public sealed class PetrifiedBloodState
{
    public bool Active { get; private set; }
    public ushort SkillId { get; private set; }
    public int Effect { get; private set; }
    public ushort Buff { get; private set; }
    public int PreventPct { get; private set; } = 40;
    public int LoseOverTimePct { get; private set; } = 100;
    public int LifeCostPct { get; private set; } = 40;
    /// <summary>The Low Life boundary in percent of maximum Life (50 by default, changed by the threshold stats).</summary>
    public int LowLifeThresholdPct { get; private set; } = LowLife.DefaultThresholdPct;
    /// <summary>The recovery-rate value last sent for the client's own pool prediction, or null when it must be sent
    /// again. The client steps Life from <c>life_recovery_per_minute</c> and only knows the maximum pool, so while the
    /// buff blocks non-flask recovery that rate goes as 0 and returns when Life is back on Low Life.</summary>
    public bool? SentRecoveryBlocked { get; set; }
    /// <summary>The buff instance this connection actually sent for the deferred life loss; 0 while none is shown.</summary>
    public ushort PresentedLossBuff { get; set; }
    /// <summary>The deferred-loss rate and last segment end carried by the shown buff, for change detection.</summary>
    public int SentLossPerMinute { get; set; }
    public double SentLossExpiry { get; set; }
    /// <summary>The skill's mana reservation in permyriad (3500 = 35%).</summary>
    public int ManaPercent { get; private set; }
    public bool ReservesLife { get; private set; }
    public int ReservationEfficiencyPct { get; private set; }

    readonly List<Debt> debts = [];
    double last;
    double carry;

    readonly record struct Debt(double Rate, double Start, double End);

    public void Activate(ushort skillId, int effect, int loseOverTimePct, int preventPct, int lifeCostPct, int manaPercent,
        int lowLifeThresholdPct, ushort buff, double now, bool reservesLife = false, int reservationEfficiencyPct = 0)
    {
        Active = true;
        SkillId = skillId;
        Effect = effect;
        LoseOverTimePct = Math.Clamp(loseOverTimePct, 0, 100);
        PreventPct = Math.Clamp(preventPct, 0, 100);
        LifeCostPct = Math.Max(0, lifeCostPct);
        ManaPercent = Math.Max(0, manaPercent);
        ReservesLife = reservesLife;
        ReservationEfficiencyPct = reservationEfficiencyPct;
        LowLifeThresholdPct = Math.Clamp(lowLifeThresholdPct, 0, 100);
        SentRecoveryBlocked = null;
        Buff = buff;
        last = now;
    }

    /// <summary>Re-reads the gem's values after a level, quality or support change without disturbing the running
    /// buff, its instance or the life loss already owed.</summary>
    public void Refresh(int effect, int loseOverTimePct, int preventPct, int lifeCostPct, int manaPercent,
        int lowLifeThresholdPct, bool reservesLife = false, int reservationEfficiencyPct = 0)
    {
        if (!Active) return;
        Effect = effect;
        LoseOverTimePct = Math.Clamp(loseOverTimePct, 0, 100);
        PreventPct = Math.Clamp(preventPct, 0, 100);
        LifeCostPct = Math.Max(0, lifeCostPct);
        ManaPercent = Math.Max(0, manaPercent);
        ReservesLife = reservesLife;
        ReservationEfficiencyPct = reservationEfficiencyPct;
        LowLifeThresholdPct = Math.Clamp(lowLifeThresholdPct, 0, 100);
    }

    /// <summary>Re-reads only the Low Life boundary after a passive or item changes the threshold stats.</summary>
    public void RefreshThreshold(int lowLifeThresholdPct)
    {
        if (Active) LowLifeThresholdPct = Math.Clamp(lowLifeThresholdPct, 0, 100);
    }

    /// <summary>Ends the buff and its reservation but keeps the life loss already owed; deactivating Petrified Blood
    /// does not forgive the deferred damage.</summary>
    public void Suspend()
    {
        Active = false;
        SkillId = 0;
        Effect = 0;
        ManaPercent = 0;
        ReservesLife = false;
        ReservationEfficiencyPct = 0;
        SentRecoveryBlocked = null;
        Buff = 0;
    }

    /// <summary>Death (or a fresh character) drops the buff, its reservation and every unpaid segment.</summary>
    public void Clear()
    {
        Suspend();
        bool had = debts.Count > 0;
        debts.Clear();
        carry = 0;
        if (had) Changed?.Invoke();
    }

    /// <summary>A deferred segment was added or dropped (the orb's loss overlay follows).</summary>
    public Action? Changed;

    /// <summary>When the next deferred segment ends (the shown rate drops); null without one.</summary>
    public double? NextEnd(double now)
    {
        double next = double.PositiveInfinity;
        foreach (var debt in debts) if (debt.End > now) next = Math.Min(next, debt.End);
        return double.IsFinite(next) ? next : null;
    }

    public void AddDeferred(double now, double amount)
    {
        if (amount <= 0) return;
        if (debts.Count == 0) last = now;
        debts.Add(new(amount / PetrifiedBlood.DeferSeconds, now, now + PetrifiedBlood.DeferSeconds));
        Changed?.Invoke();
    }

    /// <summary>The whole life points owed since the previous call. Fractions stay in the state; the caller applies
    /// them to the life pool in whole points, as the other recovery loops do.</summary>
    public double Take(double now)
    {
        if (now < last) now = last;
        if (debts.Count == 0) { last = now; return 0; }
        double amount = 0;
        foreach (var debt in debts)
            amount += debt.Rate * Math.Max(0, Math.Min(now, debt.End) - Math.Max(last, debt.Start));
        debts.RemoveAll(debt => debt.End <= now);
        last = now;
        carry += amount;
        double whole = Math.Truncate(carry);
        carry -= whole;
        return whole;
    }

    /// <summary>The current deferred-loss rate and the last segment's end, for the client's orb loss overlay. This
    /// does not consume or settle the debt; <see cref="Take"/> owns the actual life loss.</summary>
    public (int PerMinute, double Expiry) Display(double now)
    {
        if (now < last) now = last;
        double rate = 0, expiry = now;
        foreach (var debt in debts)
        {
            if (debt.End <= now || debt.Start > now) continue;
            rate += debt.Rate;
            expiry = Math.Max(expiry, debt.End);
        }
        return ((int)Math.Clamp(Math.Round(rate * 60), 0, int.MaxValue), expiry);
    }
}

/// <summary>Petrified Blood (`PetrifiedBlood` GrantedEffects row, BuffDefinitions 1819): the data and the pure
/// calculations. The effect prevents 40% of the life loss a hit deals below half Life; the gem's level decides how
/// much of that prevented amount is lost over four seconds (100% at level 1, 81% at level 20, less with quality). The
/// rest is permanent mitigation. Hits only: damage over time and life loss already owed are not protected.</summary>
public static class PetrifiedBlood
{
    public const string EffectId = "PetrifiedBlood";

    /// <summary>BuffDefinitions row <c>petrified_blood</c> (the table's 1819th row).</summary>
    public const ushort BuffRow = 1819;

    /// <summary>BuffDefinitions row <c>slow_life_loss_from_hit_damage</c> (1796): the orb's deferred-loss overlay.</summary>
    public const ushort SlowLossBuffRow = 1796;

    public const double DeferSeconds = 4;

    /// <summary>How far before the Low Life boundary the client's prediction rate is withheld. The server still
    /// recovers to the boundary; the margin stops the client's own Life step from crossing it before the next rate
    /// update. A local prediction allowance, not an official-server measurement.</summary>
    public const double RecoveryPredictionMarginSeconds = .25;

    public static uint RecoveryMargin(double lifePerSecond) =>
        (uint)Math.Max(1, Math.Ceiling(Math.Max(0, lifePerSecond) * RecoveryPredictionMarginSeconds));

    public const uint PreventSource = Stat.PetrifiedBloodPctLifeLossBelowHalfFromHitToPrevent,
        LoseOverTimeSource = Stat.PetrifiedBloodPctPreventedLifeLossToLoseOverTime,
        LifeCostSource = Stat.SkillGrantsLifeCostPctManaCostWhileNotOnLowLife;

    /// <summary>Low Life uses the shared threshold: 50% by default, changed by the low-life threshold stats.</summary>
    public static bool OnLowLife(Player player) =>
        LowLife.Is(player.PlayerLife, player.PlayerMaxLife, player.PetrifiedBlood.LowLifeThresholdPct);

    static readonly string[] LowLifeMaxInputs = ["max_life", "threshold_pct"];
    static readonly string[] ImmediateLossInputs = ["life", "max_life", "life_loss", "prevent_pct"];
    static readonly string[] DeferredLossInputs = ["life", "max_life", "life_loss", "prevent_pct", "lose_over_time_pct", "immediate"];
    static readonly string[] CeilingLifeInputs = ["max_life", "ceiling_pct"];
    static readonly string[] LifeCostInputs = ["mana_cost", "life_cost_pct"];
    static readonly string[] ReservedTotalInputs = ["maximum", "efficiency_pct", "percent", "additional_efficiency"];

    /// <summary>The largest whole Life total that is still Low Life under the buff's threshold.</summary>
    public static uint LowLifeMaximum(Player player)
    {
        uint code = (uint)((long)player.PlayerMaxLife * player.PetrifiedBlood.LowLifeThresholdPct / 100);
        return !Quantities.HasOverrides ? code
            : (uint)Math.Clamp(Quantities.Of("low_life_maximum", code, LowLifeMaxInputs, [player.PlayerMaxLife, player.PetrifiedBlood.LowLifeThresholdPct]), 0, uint.MaxValue);
    }

    /// <summary>Whether the buff currently stops non-flask recovery: it runs and Life is at or above Low Life.</summary>
    public static bool BlocksRecovery(Player player) =>
        player.PetrifiedBlood.Active && player.PlayerLife > 0 && player.PlayerLife >= LowLifeMaximum(player);

    /// <summary>
    /// Splits a hit's post-Energy-Shield Life loss into the part taken at once and the part Petrified Blood defers.
    /// Only the loss below half Life is protected, so a hit that leaves the player above Low Life is unchanged.
    /// The immediate part is rounded to a whole point (the life pool's precision); the deferred part keeps its
    /// fraction inside the state.
    /// </summary>
    public static (int Immediate, double Deferred) SplitHitLoss(long life, uint maxLife, int lifeLoss,
        int preventPct, int loseOverTimePct)
    {
        if (lifeLoss <= 0) return (lifeLoss, 0);
        long half = maxLife / 2;
        long aboveHalf = Math.Min(lifeLoss, Math.Max(0, life - half));
        long belowHalf = lifeLoss - aboveHalf;
        if (belowHalf <= 0 && !Quantities.HasOverrides) return (lifeLoss, 0);
        double prevented = belowHalf * preventPct / 100.0;
        int immediate = (int)Math.Round(lifeLoss - prevented, MidpointRounding.AwayFromZero);
        if (Quantities.HasOverrides)
            immediate = (int)Math.Clamp(Quantities.OfDouble("petrified_blood_immediate_loss", immediate, ImmediateLossInputs, [life, maxLife, lifeLoss, preventPct]), 0, int.MaxValue);
        // The integer immediate part can move the split by less than one point; never defer more than the hit still
        // has left to lose, or a level-1 Petrified Blood could take more Life than the hit dealt.
        double deferred = Math.Min(prevented * loseOverTimePct / 100.0, Math.Max(0, lifeLoss - immediate));
        if (Quantities.HasOverrides)
            deferred = Math.Max(0, Quantities.OfDouble("petrified_blood_deferred_loss", deferred, DeferredLossInputs, [life, maxLife, lifeLoss, preventPct, loseOverTimePct, immediate]));
        return (immediate, deferred);
    }

    /// <summary>Applies the buff and/or flask deferral (Progenesis) to a hit's life loss and records the deferred
    /// amount. Returns the life loss the caller takes at once.</summary>
    public static int PreventHitLifeLoss(Player player, int lifeLoss, double now) =>
        PreventHitLifeLoss(player, lifeLoss, now, flaskPreventPct: 0);

    public static int PreventHitLifeLoss(Player player, int lifeLoss, double now, int flaskPreventPct)
    {
        var state = player.PetrifiedBlood;
        if (lifeLoss <= 0) return lifeLoss;
        int remaining = lifeLoss;
        double totalDeferred = 0;
        int clampedFlaskPct = Math.Clamp(flaskPreventPct, 0, 100);
        if (clampedFlaskPct > 0)
        {
            double prevented = remaining * clampedFlaskPct / 100.0;
            int immediate = (int)Math.Round(remaining - prevented, MidpointRounding.AwayFromZero);
            totalDeferred += Math.Max(0, remaining - immediate);
            remaining = immediate;
        }
        if (state.Active && remaining > 0)
        {
            var (immediate, deferred) = SplitHitLoss(player.PlayerLife, player.PlayerMaxLife, remaining,
                state.PreventPct, state.LoseOverTimePct);
            remaining = immediate;
            totalDeferred += deferred;
        }
        if (totalDeferred > 0) state.AddDeferred(now, totalDeferred);
        return remaining;
    }

    /// <summary>The lowest active life/ES recovery ceiling percentage (1..100), or 100 when no recovery ceiling applies.
    /// Reads <c>cannot_recover_life_or_energy_shield_above_%</c>, Executioner's Presence's
    /// <c>archnemesis_cannot_recover_life_or_energy_shield_above_%</c> and, while <c>is_in_ritual</c> is active,
    /// <c>map_ritual_cannot_recover_life_or_energy_shield_above_X_%</c> and
    /// <c>cannot_recover_life_or_energy_shield_above_%_while_in_ritual</c>.</summary>
    public static int RecoveryCeilingPct(Func<uint, int> get) =>
        RecoveryCeilingPct(get(Stat.CannotRecoverLifeOrEnergyShieldAbovePct),
            get(Stat.ArchnemesisCannotRecoverLifeOrEnergyShieldAbovePct), get(Stat.IsInRitual) > 0,
            get(Stat.MapRitualCannotRecoverLifeOrEnergyShieldAboveXPct), get(Stat.CannotRecoverLifeOrEnergyShieldAbovePctWhileInRitual));

    /// <summary><see cref="RecoveryCeilingPct(Func{uint, int})"/> read straight from a stats dictionary, without a delegate
    /// (the per-tick and per-hit callers).</summary>
    public static int RecoveryCeilingPct(IReadOnlyDictionary<uint, int> stats) =>
        RecoveryCeilingPct(stats.GetValueOrDefault(Stat.CannotRecoverLifeOrEnergyShieldAbovePct),
            stats.GetValueOrDefault(Stat.ArchnemesisCannotRecoverLifeOrEnergyShieldAbovePct), stats.GetValueOrDefault(Stat.IsInRitual) > 0,
            stats.GetValueOrDefault(Stat.MapRitualCannotRecoverLifeOrEnergyShieldAboveXPct),
            stats.GetValueOrDefault(Stat.CannotRecoverLifeOrEnergyShieldAbovePctWhileInRitual));

    static int RecoveryCeilingPct(int general, int archnemesis, bool inRitual, int ritual, int ritualOwn)
    {
        int cap = 100;
        if (general is > 0 and < 100) cap = Math.Min(cap, general);
        if (archnemesis is > 0 and < 100) cap = Math.Min(cap, archnemesis);
        if (inRitual)
        {
            if (ritual is > 0 and < 100) cap = Math.Min(cap, ritual);
            if (ritualOwn is > 0 and < 100) cap = Math.Min(cap, ritualOwn);
        }
        return cap;
    }

    /// <summary>The player's <see cref="RecoveryCeilingPct"/> from their current stats, for a <see cref="RecoverLife"/>
    /// caller that passes no ceiling (leech, on kill, on block, charges, banners, warcries...). Set by the rules that
    /// build player stats; without them no ceiling applies.</summary>
    public static Func<Player, int>? CeilingPctOf;

    /// <summary>The whole Life a "cannot recover above X%" ceiling allows, or null without one below the maximum.</summary>
    public static uint? LifeCeiling(Player player, int ceilingPct)
    {
        if (ceilingPct is not (> 0 and < 100)) return null;
        uint code = (uint)((long)player.PlayerMaxLife * ceilingPct / 100);
        return !Quantities.HasOverrides ? code
            : (uint)Math.Clamp(Quantities.Of("petrified_blood_recovery_ceiling_life", code, CeilingLifeInputs, [player.PlayerMaxLife, ceilingPct]), 0, uint.MaxValue);
    }

    /// <summary>Life is at, above, or within <paramref name="margin"/> of a "cannot recover above X%" ceiling: the
    /// client's own Life step only clamps to the maximum pool, so its recovery rate goes out as 0 (as Petrified Blood's
    /// Low Life boundary does).</summary>
    public static bool LifeCeilingReached(Player player, uint life, int ceilingPct, uint margin) =>
        life > 0 && LifeCeiling(player, ceilingPct) is uint ceiling && (long)life + margin >= ceiling;

    /// <summary>
    /// Life recovery other than flasks, including life leech, cannot raise Life above Low Life while Petrified Blood
    /// runs, nor above a "cannot recover above X%" ceiling (<paramref name="ceilingPct"/>, or the player's own through
    /// <see cref="CeilingPctOf"/> when 0 or less; 100 is none). A pool already above gains nothing; below, the recovery stops at the
    /// boundary. Damage (a negative amount) keeps the ordinary full maximum. Leech instances themselves are not cleared
    /// there: their own cap is maximum unreserved Life, but the recovery they apply here is capped like regeneration.
    /// </summary>
    public static uint RecoverLife(Player player, uint current, double amount, ref double carry, uint minimum = 0, int ceilingPct = 0)
        => RecoverLife(player, current, amount, ref carry, minimum, ceilingPct,
            report: RecoverySourceScope.Current != RecoverySourceScope.Suppressed);

    /// <summary>The same recovery; <paramref name="report"/> false leaves the report to the caller (a tick that reports
    /// several
    /// sources of one change together, <see cref="RecoveryReport.Split"/>).</summary>
    public static uint RecoverLife(Player player, uint current, double amount, ref double carry, uint minimum,
        int ceilingPct, bool report)
    {
        uint maximum = amount > 0 ? RecoveryMaximum(player, current, ceilingPct) : player.PlayerUnreservedLife;
        uint after = RecoveryPool.Advance(current, maximum, amount, ref carry, minimum);
        if (amount <= 0) return after;
        // Commit before publishing (callers assign the same value right after), so a listener that spends Life changes
        // the
        // new value and the caller keeps it: the returned value is the pool as the listeners left it. A waste-only
        // report
        // (nothing gained) leaves the pool alone, and a listener's change to it is kept the same way.
        bool observed = report && GameEvents.PlayerRecovered.Any && player.PlayerLife == current;
        if (observed && after != current) player.PlayerLife = after;
        if (report) RecoveryReport.Pool(player, "life", RecoverySourceScope.Current, current, after, amount, maximum);
        return observed ? player.PlayerLife : after;
    }

    /// <summary>The highest Life a recovery of <paramref name="current"/> Life can reach: the unreserved maximum, held
    /// at Low Life
    /// while Petrified Blood runs and at a "cannot recover above X%" ceiling (<paramref name="ceilingPct"/>, or the
    /// player's own
    /// when 0 or less). A pool already above one of them keeps its value. This is the ceiling to report waste
    /// against.</summary>
    public static uint RecoveryMaximum(Player player, uint current, int ceilingPct = 0)
    {
        uint maximum = player.PlayerUnreservedLife;
        int pct = ceilingPct > 0 ? ceilingPct : CeilingPctOf?.Invoke(player) ?? 100;
        if (player.PetrifiedBlood.Active)
        {
            uint half = LowLifeMaximum(player);
            maximum = Math.Min(maximum, current >= half ? current : half);
        }
        if (LifeCeiling(player, pct) is uint ceil)
            maximum = Math.Min(maximum, current >= ceil ? current : ceil);
        return maximum;
    }

    /// <summary>The life cost a skill adds while the buff runs and the player is not on Low Life: the buff's share of
    /// the base mana cost, rounded to a whole point.</summary>
    public static int LifeCost(Player player, int manaCost)
    {
        var state = player.PetrifiedBlood;
        if (!state.Active || manaCost <= 0 || OnLowLife(player)) return 0;
        int code = (int)Math.Round(manaCost * (double)state.LifeCostPct / 100.0, MidpointRounding.AwayFromZero);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("petrified_blood_life_cost", code, LifeCostInputs, [manaCost, state.LifeCostPct]), 0, int.MaxValue);
    }

    /// <summary>The mana the buff reserves, using the same efficiency and per-skill percent rounding as
    /// <see cref="AuraCatalog.RequiredMana"/>.</summary>
    public static int RequiredMana(CharacterStats.Pools pools, PetrifiedBloodState state) =>
        state.Active && !state.ReservesLife ? Required(pools.Mana, pools.ManaReservationEfficiencyPct,
            state.ManaPercent, state.ReservationEfficiencyPct) : 0;

    public static int RequiredLife(CharacterStats.Pools pools, PetrifiedBloodState state) =>
        state.Active && state.ReservesLife ? Required(pools.Life, pools.LifeReservationEfficiencyPct,
            state.ManaPercent, state.ReservationEfficiencyPct) : 0;

    public static int RequiredMana(CharacterStats.Pools pools, int manaPercent)
        => Required(pools.Mana, pools.ManaReservationEfficiencyPct, manaPercent, 0);

    public static int Required(uint maximum, int efficiencyPct, int percent, int additionalEfficiency)
    {
        if (percent <= 0) return 0;
        double efficiency = Math.Max(-99L, (long)efficiencyPct + additionalEfficiency) / 100.0 + 1;
        double reservedPercent = Math.Round(percent / 100.0 / efficiency, 2, MidpointRounding.AwayFromZero);
        int code = (int)Math.Clamp(Math.Ceiling(maximum * reservedPercent / 100.0), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("petrified_blood_reserved_total", code, ReservedTotalInputs, [maximum, efficiencyPct, percent, additionalEfficiency]), 0, int.MaxValue);
    }
}

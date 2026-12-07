/// <summary>Ordinary ES: non-chaos damage is absorbed first; damage restarts the two-second recharge delay.
/// Character.ot supplies 2000%/minute recharge (one third of maximum per second). Caller supplies game time.</summary>
public sealed class EnergyShield
{
    static readonly FinalStatMultipliers RechargeMultipliers = new();

    /// <summary>Registers a stat that applies a final multiplier to the recharge rate.</summary>
    public static IDisposable HandOverRechargeMoreStat(uint stat) => RechargeMultipliers.Register(stat);

    public readonly record struct Snapshot(uint Current, double Fraction, double? InterruptedSecondsAgo);

    public uint Current { get => current; private set { bool was = Full; if (current != value) { current = value; Changed?.Invoke(); } if (Full != was) ConditionsChanged?.Invoke(); } }
    public uint Maximum { get => maximum; private set { bool was = Full; maximum = value; if (Full != was) ConditionsChanged?.Invoke(); } }
    public bool Full => Maximum > 0 && Current >= Maximum;
    public bool Recharging { get => recharging; private set { if (recharging == value) return; recharging = value; ConditionsChanged?.Invoke(); } }
    uint current, maximum;
    bool recharging;
    /// <summary>Full or Recharging changed (what stat conditions read).</summary>
    public Action? ConditionsChanged;
    /// <summary>Energy Shield recharge transitioned from inactive to active at the supplied game time.</summary>
    public Action<double>? RechargeStarted;
    /// <summary>Current changed (the Life component writes it: AreaLife).</summary>
    public Action? Changed;
    double interruptedAt = double.NegativeInfinity, fraction;
    double rechargeStartedAt = double.NegativeInfinity, rechargeProtection;

    public void SetRechargeProtection(double seconds) => rechargeProtection = Math.Max(0, seconds);

    void StopRecharge()
    {
        rechargeStartedAt = double.NegativeInfinity;
        Recharging = false;
    }

    public void SetMaximum(uint maximum, bool refill = false)
    {
        uint previous = Maximum;
        Maximum = maximum;
        // A change between two non-zero maximums keeps the same percentage of maximum energy shield.
        Current = refill ? maximum : ComputeResizedCurrent(Current, maximum, previous);
        if (Current == Maximum) { fraction = 0; StopRecharge(); }
    }
    public void Interrupt(double now)
    {
        if (!double.IsFinite(now) || Recharging && now >= rechargeStartedAt && now - rechargeStartedAt < rechargeProtection) return;
        interruptedAt = Math.Max(interruptedAt, now);
        StopRecharge();
    }
    /// <summary>Start the recharge timer at an accepted use or block.</summary>
    public void StartRecharge(double now, Func<uint, int> get)
    {
        if (!double.IsFinite(now) || Current >= Maximum || Recharging || RechargePerMinute(Maximum, get) <= 0
            || get(Stat.CannotRecoverEnergyShield) != 0 || get(Stat.NoEnergyShieldRecovery) != 0) return;
        interruptedAt = double.NegativeInfinity;
        rechargeStartedAt = now;
        Recharging = true;
        RechargeStarted?.Invoke(now);
    }

    public static Func<uint, int, bool, uint, uint>? AbsorbedFormula;
    public static Func<int, int, uint, uint>? MaxFormula;
    public static Func<bool, int, int, double, double, double>? RegenMultiplierFormula;
    public static Func<double, double, bool, double, double>? PredictionFormula;
    public static Func<double, double, double, double, double, double, double>? AdvanceChangeFormula;
    public static Func<uint, uint, uint, uint, uint>? ResizedCurrentFormula;
    public static Func<uint, uint, uint, uint, uint>? RecoveredClampedFormula;
    public static Func<uint, uint, uint, uint, uint>? GainCapFormula;

    public static uint ComputeResizedCurrent(uint current, uint maximum, uint previous)
    {
        uint code = previous > 0 && maximum > 0 && maximum != previous
            ? (uint)Math.Min(maximum, Math.Round((double)current * maximum / previous))
            : Math.Min(current, maximum);
        return ResizedCurrentFormula is { } f ? f(current, maximum, previous, code) : code;
    }

    public static uint ComputeRecoveredClamped(uint current, uint amount, uint maximum)
    {
        uint code = (uint)Math.Min(maximum, (long)current + amount);
        return RecoveredClampedFormula is { } f ? f(current, amount, maximum, code) : code;
    }

    public static uint ComputeGainCap(uint current, uint ceiling, uint maximum)
    {
        uint code = Math.Min(maximum, Math.Max(current, ceiling));
        return GainCapFormula is { } f ? f(current, ceiling, maximum, code) : code;
    }

    public static uint ComputeAbsorbed(uint current, int amount, bool bypass)
    {
        uint code = bypass || amount <= 0 ? 0 : Math.Min(current, (uint)amount);
        return AbsorbedFormula is { } f ? f(current, amount, bypass, code) : code;
    }

    public int Damage(int amount, bool bypass, double now)
    {
        if (amount <= 0) return 0;
        Interrupt(now);
        uint absorbed = ComputeAbsorbed(Current, amount, bypass);
        Current -= absorbed;
        return amount - (int)absorbed;
    }
    public void Empty() { Current = 0; fraction = 0; StopRecharge(); }
    /// <summary>A cost paid from Energy Shield (a skill's cost): unlike damage, it does not restart the recharge delay.
    /// False, and nothing spent, when there is not that much.</summary>
    public bool Spend(uint amount)
    {
        if (amount > Current) return false;
        Current -= amount;
        return true;
    }
    /// <summary>Instant recovery (Kiloava's Leadership on block), up to the maximum.</summary>
    public void Recover(uint amount)
    {
        Current = ComputeRecoveredClamped(Current, amount, Maximum);
        if (Current == Maximum) { fraction = 0; StopRecharge(); }
    }
    // Leech/gain does not start recharge or reset its interruption timer.
    public void Gain(double amount) => Gain(amount, Maximum);

    public void Gain(double amount, uint ceiling)
    {
        if (!double.IsFinite(amount) || amount <= 0) return;
        uint cap = ComputeGainCap(Current, ceiling, Maximum);
        Current = RecoveryPool.Advance(Current, cap, amount, ref fraction);
        if (Current >= cap) StopRecharge();
    }
    /// <summary>Loss of a pool, independent of incoming damage and its recharge interruption.</summary>
    public void Lose(double amount, ref double carry)
    {
        Current = RecoveryPool.Advance(Current, Maximum, -amount, ref carry);
        if (Current == 0) fraction = 0;
    }

    public Snapshot Capture(double now)
    {
        double? interruptedSecondsAgo = !double.IsFinite(interruptedAt) ? null
            : double.IsFinite(now) && double.IsFinite(now - interruptedAt) ? now - interruptedAt : 0;
        double carry = Current < Maximum && double.IsFinite(fraction) && fraction is >= 0 and < 1 ? fraction : 0;
        return new(Current, carry, interruptedSecondsAgo);
    }
    public void Restore(Snapshot snapshot, double now)
    {
        Current = Math.Min(snapshot.Current, Maximum);
        fraction = Current < Maximum && double.IsFinite(snapshot.Fraction) && snapshot.Fraction is >= 0 and < 1
            ? snapshot.Fraction : 0;
        StopRecharge();
        if (snapshot.InterruptedSecondsAgo is not double secondsAgo)
        {
            interruptedAt = double.NegativeInfinity;
            return;
        }
        if (!double.IsFinite(secondsAgo) || !double.IsFinite(now) || !double.IsFinite(now - secondsAgo))
        {
            interruptedAt = double.IsFinite(now) ? now : 0;
            return;
        }
        interruptedAt = now - secondsAgo;
    }
    /// <summary>Whether recharge would run now, full or not: no damage within the delay and a positive rate.</summary>
    public bool RechargeReady(double now, Func<uint, int> get) =>
        Maximum > 0 && (NotDelayed(get) || now >= interruptedAt + Delay(get)) && RechargePerMinute(Maximum, get) > 0;
    /// <summary>"Energy Shield Recharge is not delayed by Damage" (Vaal Discipline): while it holds, damage taken does not
    /// hold back recharge, and a delay already running is dropped.</summary>
    public static bool NotDelayed(Func<uint, int> get) => get(Stat.EnergyShieldRechargeNotDelayedByDamage) != 0;
    public static uint Max(int flat, int increased)
    {
        uint code = (uint)Math.Clamp(((long)Math.Max(0, flat) * Math.Max(0L, 100L + increased) + 50) / 100, 0, int.MaxValue);
        return MaxFormula is { } f ? f(flat, increased, code) : code;
    }
    public static Func<int, double, double>? DelayFormula;
    public static Func<uint, int, double, bool, bool, double, double>? BaseRechargeFormula;
    public static Func<double, int, double, bool, double, double>? RechargeFormula;
    public static Func<uint, int, int, int, double, double, double>? RegenFormula;

    public static double Delay(Func<uint, int> get)
    {
        int fasterStart = get(Stat.EnergyShieldDelayMinusPct);
        double code = 2 / Math.Max(0.01, 1 + fasterStart / 100.0);
        return DelayFormula is { } f ? f(fasterStart, code) : code;
    }
    public static double RechargePerMinute(uint max, Func<uint, int> get)
    {
        bool blocked = get(Stat.CannotRechargeEnergyShield) != 0 || get(Stat.NoEnergyShieldRechargeOrRegeneration) != 0
            || get(Stat.KeystoneGhostReaver) != 0;
        double baseRate = blocked ? 0 : BaseRechargePerMinute(max, get);
        int recoveryInc = blocked ? 0 : get(Stat.EnergyShieldRecoveryRatePlusPct);
        double mapMult = blocked ? 1
            : PanelStats.MapRecoveryMultiplier(get) * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);
        double code = blocked ? 0 : baseRate * Math.Max(0, 1 + recoveryInc / 100.0) * mapMult;
        return RechargeFormula is { } f ? f(baseRate, recoveryInc, mapMult, blocked, code) : code;
    }

    public static double BaseRechargePerMinute(uint max, Func<uint, int> get)
    {
        int rateInc = get(Stat.EnergyShieldRechargeRatePlusPct);
        double more = RechargeMultipliers.Factor(get);
        bool wickedWard = get(Stat.KeystoneWickedWard) != 0;
        bool eldritchBattery = get(Stat.KeystoneEldritchBattery) != 0;
        double code = max * 20.0 * Math.Max(0, 1 + rateInc / 100.0)
            * more
            // Wicked Ward: "40% less Energy Shield Recharge Rate".
            * (wickedWard ? 0.6 : 1)
            // Eldritch Battery: "50% less Energy Shield Recharge Rate".
            * (eldritchBattery ? 0.5 : 1);
        return BaseRechargeFormula is { } f ? f(max, rateInc, more, wickedWard, eldritchBattery, code) : code;
    }
    /// <summary>Whether Energy Shield regeneration (native, Zealot's Oath, or Pious Path) is blocked.</summary>
    public static bool RegenerationBlocked(Func<uint, int> get) =>
        get(Stat.MapPlayersNoRegenerationIncludingEs) != 0
        || get(Stat.NoEnergyShieldRechargeOrRegeneration) != 0
        || get(Stat.CannotRegenerateEnergyShield) != 0
        || get(Stat.CannotRecoverEnergyShield) != 0
        || get(Stat.NoEnergyShieldRecovery) != 0;

    /// <summary>Combined multiplier for Energy Shield regeneration (and Zealot's Oath converted life regeneration).</summary>
    public static double ComputeRegenerationMultiplier(bool blocked, int regenInc, int recoveryInc, double mapMult)
    {
        double code = blocked ? 0 : Math.Max(0, 1 + regenInc / 100.0) * Math.Max(0, 1 + recoveryInc / 100.0) * mapMult;
        return RegenMultiplierFormula is { } f ? f(blocked, regenInc, recoveryInc, mapMult, code) : code;
    }

    public static double RegenerationMultiplier(Func<uint, int> get) =>
        ComputeRegenerationMultiplier(RegenerationBlocked(get), get(Stat.EnergyShieldRegenerationRatePlusPct),
            get(Stat.EnergyShieldRecoveryRatePlusPct),
            PanelStats.MapRecoveryMultiplier(get) * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap));

    public static double RegenPerMinute(uint max, Func<uint, int> get)
    {
        int flatPerMin = get(Stat.BaseEnergyShieldRegenerationRatePerMinute);
        int flatPerSec = get(Stat.EnergyShieldRegenerationRatePerSecond);
        int pctPerMin = get(Stat.BaseEnergyShieldRegenerationRatePerMinutePct);
        double mult = RegenerationMultiplier(get);
        double code = Math.Max(0, flatPerMin + 60d * flatPerSec + max * pctPerMin / 100.0) * mult;
        return RegenFormula is { } f ? f(max, flatPerMin, flatPerSec, pctPerMin, mult, code) : code;
    }

    /// <summary>Whether life regeneration converted or mirrored to Energy Shield (Zealot's Oath / Pious Path) may run.</summary>
    public static bool ConversionAllowed(Func<uint, int> get) => !RegenerationBlocked(get);
    // The ordinary 0x1b3 virtual recharge-active stat does not start the client's recharge predictor. Feed its
    // verified native recovery input during the recharge phase instead; keep the recharge-rate stat for the panel.
    public static double ComputePredictionPerMinute(double regen, double recharge, bool recharging)
    {
        double code = regen + (recharging ? recharge : 0);
        return PredictionFormula is { } f ? f(regen, recharge, recharging, code) : code;
    }

    public static double ComputeAdvanceChange(double carry, double regen, double elapsed, double recharge, double rechargeSeconds)
    {
        double code = carry + regen * elapsed / 60 + recharge * rechargeSeconds / 60;
        return AdvanceChangeFormula is { } f ? f(carry, regen, elapsed, recharge, rechargeSeconds, code) : code;
    }

    public static double PredictionPerMinute(uint max, Func<uint, int> get, bool recharging) =>
        ComputePredictionPerMinute(RegenPerMinute(max, get), RechargePerMinute(max, get), recharging);
    public void Advance(double from, double to, Func<uint, int> get, bool alive)
    {
        if (!alive) { Empty(); return; }
        if (NotDelayed(get)) interruptedAt = double.NegativeInfinity;
        if (to <= from) return;
        int ceilingPct = PetrifiedBlood.RecoveryCeilingPct(get);
        uint ceiling = ceilingPct < 100 ? (uint)((long)Maximum * ceilingPct / 100) : Maximum;
        if (Current >= Maximum || Current >= ceiling) { StopRecharge(); return; }
        double start = Recharging ? rechargeStartedAt : interruptedAt + Delay(get);
        double recharge = RechargePerMinute(Maximum, get);
        if (to >= start && recharge > 0)
        {
            bool started = !Recharging;
            if (started) rechargeStartedAt = Math.Max(from, start);
            Recharging = true;
            if (started) RechargeStarted?.Invoke(rechargeStartedAt);
        }
        else StopRecharge();
        double rechargeSeconds = Math.Max(0, to - Math.Max(from, start));
        double change = ComputeAdvanceChange(fraction, RegenPerMinute(Maximum, get), to - from, recharge, rechargeSeconds);
        uint whole = (uint)Math.Min(uint.MaxValue, Math.Floor(change));
        Current = (uint)Math.Min(ceiling, (long)Current + whole);
        fraction = Current >= ceiling ? 0 : change - whole;
        if (Current >= ceiling) StopRecharge();
    }
}

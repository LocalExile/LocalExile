/// <summary>Ordinary ES: non-chaos damage is absorbed first; damage restarts the two-second recharge delay.
/// Character.ot supplies 2000%/minute recharge (one third of maximum per second). Caller supplies game time.</summary>
public sealed class EnergyShield
{
    static readonly FinalStatMultipliers RechargeMultipliers = new();

    /// <summary>Registers a stat that applies a final multiplier to the recharge rate.</summary>
    public static IDisposable HandOverRechargeMoreStat(uint stat) => RechargeMultipliers.Register(stat);

    public readonly record struct Snapshot(uint Current, double Fraction, double? InterruptedSecondsAgo);

    public uint Current
    {
        get => current;
        private set
        {
            if (current == value) return;
            bool wasFull = Full;
            bool wasEmpty = current == 0;
            current = value;
            Changed?.Invoke();
            if (Full != wasFull || (current == 0) != wasEmpty) ConditionsChanged?.Invoke();
        }
    }
    public uint Maximum { get => maximum; private set { bool was = Full; maximum = value; if (Full != was) ConditionsChanged?.Invoke(); } }
    public bool Full => Maximum > 0 && Current >= Maximum;
    public bool Recharging { get => recharging; private set { if (recharging == value) return; recharging = value; ConditionsChanged?.Invoke(); } }
    uint current, maximum;
    bool recharging;
    /// <summary>The last recovery rate sent was 0 for a recovery ceiling below the maximum (Ghost Dance, Divine Shield).</summary>
    public bool SentRecoveryCapped { get; set; }
    /// <summary>True while Energy Shield protects Mana instead of Life (Eldritch Battery without Divine Flesh).
    /// Damage bypassing ES straight to Life does not interrupt ES recharge while ES protects Mana.</summary>
    public bool ProtectsMana { get; set; }
    /// <summary>Full or Recharging changed (what stat conditions read).</summary>
    public Action? ConditionsChanged;
    /// <summary>Energy Shield recharge transitioned from inactive to active at the supplied game time.</summary>
    public Action<double>? RechargeStarted;
    /// <summary>Current changed (the Life component writes it: AreaLife).</summary>
    public Action? Changed;
    double interruptedAt = double.NegativeInfinity, fraction;
    double rechargeStartedAt = double.NegativeInfinity, rechargeProtection;
    public double LastRechargeStartedAt { get; private set; } = double.NegativeInfinity;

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
        Current = refill ? maximum
            : previous > 0 && maximum > 0 && maximum != previous
                ? (uint)Math.Min(maximum, Math.Round((double)Current * maximum / previous))
                : Math.Min(Current, maximum);
        if (Current == Maximum) { fraction = 0; StopRecharge(); }
        // Gaining energy shield from a maximum of 0 starts its recharge at once, without waiting out a delay from a
        // recent hit (the wiki's Energy shield page, Mechanics).
        else if (previous == 0 && maximum > 0) interruptedAt = double.NegativeInfinity;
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
        if (!double.IsFinite(now) || Current >= Maximum || Recharging || ShieldRechargePerMinute(Maximum, get) <= 0) return;
        // Already at a "cannot recover above X%" ceiling: nothing to recharge (Advance would stop it at once).
        if (PetrifiedBlood.RecoveryCeilingPct(get) is int pct and < 100 && Current >= (uint)((long)Maximum * pct / 100)) return;
        interruptedAt = double.NegativeInfinity;
        LastRechargeStartedAt = rechargeStartedAt = now;
        Recharging = true;
        RechargeStarted?.Invoke(now);
    }

    public int Damage(int amount, bool bypass, double now)
    {
        if (amount <= 0) return 0;
        // Recharge is interrupted by damage to ES or the pool ES protects (Life normally; Mana under Eldritch Battery).
        if (!bypass || !ProtectsMana) Interrupt(now);
        if (bypass) return amount;
        uint absorbed = Math.Min(Current, (uint)amount);
        Current -= absorbed;
        return amount - (int)absorbed;
    }
    public void Empty()
    {
        Current = 0;
        fraction = 0;
        LastRechargeStartedAt = double.NegativeInfinity;
        StopRecharge();
    }
    /// <summary>A cost paid from Energy Shield (a skill's cost): unlike damage, it does not restart the recharge delay.
    /// False, and nothing spent, when there is not that much.</summary>
    public bool Spend(uint amount)
    {
        if (amount > Current) return false;
        Current -= amount;
        return true;
    }
    /// <summary>Instant recovery (Kiloava's Leadership on block), up to the maximum.</summary>
    public void Recover(uint amount) => Recover(amount, Maximum);

    /// <summary>Instant recovery up to a ceiling below the maximum (Ghost Dance, Divine Shield); never lowers Current.</summary>
    public void Recover(uint amount, uint ceiling)
    {
        uint cap = Math.Min(Maximum, Math.Max(Current, ceiling));
        Current = (uint)Math.Min(cap, (long)Current + amount);
        if (Current == Maximum) fraction = 0;
        if (Current >= cap) StopRecharge();
    }
    // Leech/gain does not start recharge or reset its interruption timer.
    public void Gain(double amount) => Gain(amount, Maximum);

    public void Gain(double amount, uint ceiling)
    {
        if (!double.IsFinite(amount) || amount <= 0) return;
        uint cap = Math.Min(Maximum, Math.Max(Current, ceiling));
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
        Maximum > 0 && (NotDelayed(get) || now >= interruptedAt + Delay(get)) && ShieldRechargePerMinute(Maximum, get) > 0;
    /// <summary>"Energy Shield Recharge is not delayed by Damage" (Vaal Discipline): while it holds, damage taken does not
    /// hold back recharge, and a delay already running is dropped.</summary>
    public static bool NotDelayed(Func<uint, int> get) => get(Stat.EnergyShieldRechargeNotDelayedByDamage) != 0;
    public static uint Max(int flat, int increased) =>
        (uint)Math.Clamp(((long)Math.Max(0, flat) * Math.Max(0L, 100L + increased) + 50) / 100, 0, int.MaxValue);
    public static double Delay(Func<uint, int> get) => 2 / Math.Max(0.01, 1 + get(Stat.EnergyShieldDelayMinusPct) / 100.0);
    public static double RechargePerMinute(uint max, Func<uint, int> get) =>
        get(Stat.CannotRechargeEnergyShield) != 0 || get(Stat.NoEnergyShieldRechargeOrRegeneration) != 0
            || get(Stat.KeystoneGhostReaver) != 0 ? 0 :
        BaseRechargePerMinute(max, get) * Math.Max(0, 1 + get(Stat.EnergyShieldRecoveryRatePlusPct) / 100.0)
        * PanelStats.MapRecoveryMultiplier(get)
        * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);

    public static double BaseRechargePerMinute(uint max, Func<uint, int> get) =>
        max * 20.0 * Math.Max(0, 1 + get(Stat.EnergyShieldRechargeRatePlusPct) / 100.0)
        * RechargeMultipliers.Factor(get)
        // Wicked Ward: "40% less Energy Shield Recharge Rate".
        * (get(Stat.KeystoneWickedWard) != 0 ? 0.6 : 1)
        // Eldritch Battery: "50% less Energy Shield Recharge Rate".
        * (get(Stat.KeystoneEldritchBattery) != 0 ? 0.5 : 1);
    /// <summary>Whether Energy Shield regeneration (native, Zealot's Oath, or Pious Path) is blocked.</summary>
    public static bool RegenerationBlocked(Func<uint, int> get) =>
        get(Stat.MapPlayersNoRegenerationIncludingEs) != 0
        || get(Stat.NoEnergyShieldRechargeOrRegeneration) != 0
        || get(Stat.CannotRegenerateEnergyShield) != 0
        || get(Stat.CannotRecoverEnergyShield) != 0
        || get(Stat.NoEnergyShieldRecovery) != 0;

    /// <summary>Combined multiplier for Energy Shield regeneration (and Zealot's Oath converted life regeneration).</summary>
    public static double RegenerationMultiplier(Func<uint, int> get) =>
        RegenerationBlocked(get) ? 0 :
        Math.Max(0, 1 + get(Stat.EnergyShieldRegenerationRatePlusPct) / 100.0)
        * Math.Max(0, 1 + get(Stat.EnergyShieldRecoveryRatePlusPct) / 100.0) * PanelStats.MapRecoveryMultiplier(get)
        * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);

    public static double RegenPerMinute(uint max, Func<uint, int> get) =>
        Math.Max(0, get(Stat.BaseEnergyShieldRegenerationRatePerMinute)
            + 60d * get(Stat.EnergyShieldRegenerationRatePerSecond)
            + max * get(Stat.BaseEnergyShieldRegenerationRatePerMinutePct) / 100.0)
        * RegenerationMultiplier(get);

    /// <summary>Whether life regeneration converted or mirrored to Energy Shield (Zealot's Oath / Pious Path) may run.</summary>
    public static bool ConversionAllowed(Func<uint, int> get) => !RegenerationBlocked(get);
    // The ordinary 0x1b3 virtual recharge-active stat does not start the client's recharge predictor. Feed its
    // verified native recovery input during the recharge phase instead; keep the recharge-rate stat for the panel.
    public static double PredictionPerMinute(uint max, Func<uint, int> get, bool recharging) =>
        RegenPerMinute(max,get) + (recharging ? ShieldRechargePerMinute(max,get) : 0);

    /// <summary>Energy Shield's own recharge: <see cref="RechargePerMinute"/> (shared with Mana recharge), or 0 while Energy
    /// Shield cannot be recovered ("Cannot Recover Energy Shield", "Cannot gain Energy Shield") or the area stops recharge.</summary>
    public static double ShieldRechargePerMinute(uint max, Func<uint, int> get) =>
        get(Stat.CannotRecoverEnergyShield) != 0 || get(Stat.NoEnergyShieldRecovery) != 0
            || get(Stat.MapPlayerCannotRechargeEnergyShield) != 0 ? 0 : RechargePerMinute(max, get);
    /// <summary>Recharge and regeneration from <paramref name="from"/> to <paramref name="to"/>. They stop at the maximum,
    /// Petrified Blood's ceiling and <paramref name="recoveryCeiling"/> (Ghost Dance / Divine Shield): recharge ends there
    /// as it does at the maximum, so the client is not told a recharge runs.</summary>
    public void Advance(double from, double to, Func<uint, int> get, bool alive) => Advance(from, to, get, alive, uint.MaxValue);

    public void Advance(double from, double to, Func<uint, int> get, bool alive, uint recoveryCeiling)
    {
        if (!alive) { Empty(); return; }
        ProtectsMana = get(Stat.KeystoneDivineFlesh) == 0
            && (get(Stat.VirtualEnergyShieldProtectsMana) != 0 || get(Stat.KeystoneEldritchBattery) != 0);
        if (NotDelayed(get)) interruptedAt = double.NegativeInfinity;
        if (to <= from) return;
        int ceilingPct = PetrifiedBlood.RecoveryCeilingPct(get);
        uint ceiling = Math.Min(recoveryCeiling, ceilingPct < 100 ? (uint)((long)Maximum * ceilingPct / 100) : Maximum);
        if (Current >= Maximum || Current >= ceiling) { StopRecharge(); return; }
        double start = Recharging ? rechargeStartedAt : interruptedAt + Delay(get);
        double recharge = ShieldRechargePerMinute(Maximum, get);
        if (to >= start && recharge > 0)
        {
            bool started = !Recharging;
            if (started) LastRechargeStartedAt = rechargeStartedAt = Math.Max(from, start);
            Recharging = true;
            if (started) RechargeStarted?.Invoke(rechargeStartedAt);
        }
        else StopRecharge();
        double rechargeSeconds = Math.Max(0, to - Math.Max(from, start));
        double change = fraction + RegenPerMinute(Maximum, get) * (to - from) / 60 + recharge * rechargeSeconds / 60;
        uint whole = (uint)Math.Min(uint.MaxValue, Math.Floor(change));
        Current = (uint)Math.Min(ceiling, (long)Current + whole);
        fraction = Current >= ceiling ? 0 : change - whole;
        if (Current >= ceiling) StopRecharge();
    }
}

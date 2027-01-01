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
    /// <summary>The player whose shield this is; recovery is reported to mods for it only (monster shields stay
    /// silent).</summary>
    public Player? Owner { get; init; }
    /// <summary>Full or Recharging changed (what stat conditions read).</summary>
    public Action? ConditionsChanged;
    /// <summary>Energy Shield recharge transitioned from inactive to active at the supplied game time.</summary>
    public Action<double>? RechargeStarted;
    /// <summary>Current changed (the Life component writes it: AreaLife).</summary>
    public Action? Changed;
    /// <summary>Positive recovery filled the pool.</summary>
    public Action? RecoveryReachedFull;
    double interruptedAt = double.NegativeInfinity, fraction;
    double rechargeStartedAt = double.NegativeInfinity, rechargeProtection;
    public double LastRechargeStartedAt { get; private set; } = double.NegativeInfinity;

    public void SetRechargeProtection(double seconds) => rechargeProtection = Math.Max(0, seconds);

    void StopRecharge()
    {
        rechargeStartedAt = double.NegativeInfinity;
        Recharging = false;
    }

    static readonly string[] ResizedInputs = ["current", "maximum", "previous"];
    static readonly string[] AbsorbedInputs = ["current", "amount", "bypass"];
    static readonly string[] GainCapInputs = ["current", "ceiling", "maximum"];
    static readonly string[] RecoveredInputs = ["current", "amount", "maximum"];
    static readonly string[] MaxInputs = ["flat", "increased"];
    static readonly string[] DelayInputs = ["faster_start"];
    static readonly string[] RechargePerMinInputs = ["base_rate", "recovery_increased", "map_multiplier", "blocked"];
    static readonly string[] BaseRechargeInputs = ["maximum", "rate_increased", "more_factor", "wicked_ward", "eldritch_battery"];
    static readonly string[] RegenMultInputs = ["blocked", "regen_inc", "recovery_inc", "map_mult"];
    static readonly string[] RegenPerMinInputs = ["maximum", "flat_per_minute", "flat_per_second", "percent_per_minute", "multiplier"];
    static readonly string[] PredictionInputs = ["regen", "recharge", "recharging"];
    static readonly string[] AdvanceInputs = ["carry", "regen", "elapsed", "recharge", "recharge_seconds"];

    public void SetMaximum(uint maximum, bool refill = false)
    {
        uint previous = Maximum;
        Maximum = maximum;
        // A change between two non-zero maximums keeps the same percentage of maximum energy shield.
        uint resized = previous > 0 && maximum > 0 && maximum != previous
            ? (uint)Math.Min(maximum, Math.Round((double)Current * maximum / previous))
            : Math.Min(Current, maximum);
        if (Quantities.HasOverrides)
            resized = (uint)Math.Clamp(Quantities.OfDouble("es_resized_current", resized, ResizedInputs, [Current, maximum, previous]), 0, maximum);
        Current = refill ? maximum : resized;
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
        if (bypass && !Quantities.HasOverrides) return amount;
        uint absorbed = bypass ? 0 : Math.Min(Current, (uint)amount);
        if (Quantities.HasOverrides)
            absorbed = (uint)Math.Clamp(Quantities.Of("es_absorbed_hit", absorbed, AbsorbedInputs, [Current, amount, bypass ? 1 : 0]), 0, Math.Min(Current, (uint)amount));
        if (bypass && ProtectsMana && absorbed > 0) Interrupt(now);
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
        uint maxAllowed = Math.Max(Current, Maximum);
        bool wasFull = Full;
        uint cap = Math.Min(Maximum, Math.Max(Current, ceiling));
        if (Quantities.HasOverrides)
            cap = (uint)Math.Clamp(Quantities.Of("es_gain_cap", cap, GainCapInputs, [Current, ceiling, Maximum]), 0, maxAllowed);
        uint target = (uint)Math.Min(cap, (long)Current + amount);
        if (Quantities.HasOverrides)
            target = (uint)Math.Clamp(Quantities.Of("es_recovered_clamped", target, RecoveredInputs, [Current, amount, cap]), 0, maxAllowed);
        uint before = Current;
        Current = target;
        if (Current == Maximum) fraction = 0;
        if (Current >= cap) StopRecharge();
        if (!wasFull && Full) RecoveryReachedFull?.Invoke();
        // Published once the pool is committed: a listener that spends from it changes the new value.
        if (Owner is not null) RecoveryReport.Pool(Owner, "energyShield", RecoverySourceScope.Current, before, target,
            amount, cap);
    }
    // Leech/gain does not start recharge or reset its interruption timer.
    public void Gain(double amount) => Gain(amount, Maximum);

    public void Gain(double amount, uint ceiling) => Gain([(RecoverySourceScope.Current, amount)], ceiling);

    /// <summary>One gain made of several recovery sources (leech, regeneration, a flask's recovery copied to the
    /// shield) applied together, each reported to mods as its own source
    /// (<see cref="RecoveryReport.Split"/>).</summary>
    public void Gain(ReadOnlySpan<(string Source, double Amount)> parts, uint ceiling)
    {
        double amount = 0;
        foreach (var (_, part) in parts)
            if (double.IsFinite(part) && part > 0) amount += part;
        if (!double.IsFinite(amount) || amount <= 0) return;
        bool wasFull = Full;
        uint cap = Math.Min(Maximum, Math.Max(Current, ceiling));
        if (Quantities.HasOverrides)
            cap = (uint)Math.Clamp(Quantities.Of("es_gain_cap", cap, GainCapInputs, [Current, ceiling, Maximum]), 0, Math.Max(Current, Maximum));
        uint before = Current;
        double fractionBefore = fraction;
        Current = RecoveryPool.Advance(Current, cap, amount, ref fraction);
        uint after = Current;
        if (Current >= cap) StopRecharge();
        if (!wasFull && Full) RecoveryReachedFull?.Invoke();
        if (Owner is null) return;
        if (parts.Length == 1) RecoveryReport.Pool(Owner, "energyShield", parts[0].Source, before, after, amount, cap);
        else RecoveryReport.Split(Owner, "energyShield", before, after, cap, 0, parts, fractionBefore, fraction);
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
    public static uint Max(int flat, int increased)
    {
        uint code = (uint)Math.Clamp(((long)Math.Max(0, flat) * Math.Max(0L, 100L + increased) + 50) / 100, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (uint)Math.Clamp(Quantities.Of("energy_shield_max_from_flat", code, MaxInputs, [flat, increased]), 0, int.MaxValue);
    }

    public static double Delay(Func<uint, int> get)
    {
        int faster = get(Stat.EnergyShieldDelayMinusPct);
        double code = 2 / Math.Max(0.01, 1 + faster / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("energy_shield_recharge_delay_seconds", code, DelayInputs, [faster]);
    }

    public static double RechargePerMinute(uint max, Func<uint, int> get)
    {
        int blocked = get(Stat.CannotRechargeEnergyShield) != 0 || get(Stat.NoEnergyShieldRechargeOrRegeneration) != 0
            || get(Stat.KeystoneGhostReaver) != 0 ? 1 : 0;
        if (blocked != 0 && !Quantities.HasOverrides) return 0;
        double baseRate = BaseRechargePerMinute(max, get);
        int recoveryInc = get(Stat.EnergyShieldRecoveryRatePlusPct);
        double mapMult = PanelStats.MapRecoveryMultiplier(get)
            * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);
        double code = blocked != 0 ? 0 : baseRate * Math.Max(0, 1 + recoveryInc / 100.0) * mapMult;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("energy_shield_recharge_per_minute", code, RechargePerMinInputs, [baseRate, recoveryInc, mapMult, blocked]);
    }

    public static double BaseRechargePerMinute(uint max, Func<uint, int> get)
    {
        int rateInc = get(Stat.EnergyShieldRechargeRatePlusPct);
        double more = RechargeMultipliers.Factor(get);
        int wicked = get(Stat.KeystoneWickedWard) != 0 ? 1 : 0;
        int eldritch = get(Stat.KeystoneEldritchBattery) != 0 ? 1 : 0;
        double code = max * 20.0 * Math.Max(0, 1 + rateInc / 100.0) * more * (wicked != 0 ? 0.6 : 1) * (eldritch != 0 ? 0.5 : 1);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("energy_shield_recharge_base_per_minute", code, BaseRechargeInputs, [max, rateInc, more, wicked, eldritch]);
    }
    /// <summary>Whether Energy Shield regeneration (native, Zealot's Oath, or Pious Path) is blocked.</summary>
    public static bool RegenerationBlocked(Func<uint, int> get) =>
        get(Stat.MapPlayersNoRegenerationIncludingEs) != 0
        || get(Stat.NoEnergyShieldRechargeOrRegeneration) != 0
        || get(Stat.CannotRegenerateEnergyShield) != 0
        || get(Stat.CannotRecoverEnergyShield) != 0
        || get(Stat.NoEnergyShieldRecovery) != 0;

    /// <summary>Combined multiplier for Energy Shield regeneration (and Zealot's Oath converted life regeneration).</summary>
    public static double RegenerationMultiplier(Func<uint, int> get)
    {
        int blocked = RegenerationBlocked(get) ? 1 : 0;
        if (blocked != 0 && !Quantities.HasOverrides) return 0;
        int regenInc = get(Stat.EnergyShieldRegenerationRatePlusPct);
        int recoveryInc = get(Stat.EnergyShieldRecoveryRatePlusPct);
        double mapMult = PanelStats.MapRecoveryMultiplier(get)
            * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap);
        double code = blocked != 0 ? 0 : Math.Max(0, 1 + regenInc / 100.0) * Math.Max(0, 1 + recoveryInc / 100.0) * mapMult;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("energy_shield_regen_multiplier", code, RegenMultInputs, [blocked, regenInc, recoveryInc, mapMult]);
    }

    public static double RegenPerMinute(uint max, Func<uint, int> get)
    {
        int flatMin = get(Stat.BaseEnergyShieldRegenerationRatePerMinute);
        int flatSec = get(Stat.EnergyShieldRegenerationRatePerSecond);
        int pctMin = get(Stat.BaseEnergyShieldRegenerationRatePerMinutePct);
        double mult = RegenerationMultiplier(get);
        double code = Math.Max(0, flatMin + 60d * flatSec + max * pctMin / 100.0) * mult;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("energy_shield_regeneration_per_minute", code, RegenPerMinInputs, [max, flatMin, flatSec, pctMin, mult]);
    }

    /// <summary>Whether life regeneration converted or mirrored to Energy Shield (Zealot's Oath / Pious Path) may run.</summary>
    public static bool ConversionAllowed(Func<uint, int> get) => !RegenerationBlocked(get);
    // The ordinary 0x1b3 virtual recharge-active stat does not start the client's recharge predictor. Feed its
    // verified native recovery input during the recharge phase instead; keep the recharge-rate stat for the panel.
    public static double PredictionPerMinute(uint max, Func<uint, int> get, bool recharging)
    {
        double regen = RegenPerMinute(max, get);
        double recharge = recharging || Quantities.HasOverrides ? ShieldRechargePerMinute(max, get) : 0;
        double code = regen + (recharging ? recharge : 0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("energy_shield_prediction_per_minute", code, PredictionInputs, [regen, recharge, recharging ? 1 : 0]);
    }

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
        double regen = RegenPerMinute(Maximum, get), elapsed = to - from;
        double regenPoints = regen * elapsed / 60, rechargePoints = recharge * rechargeSeconds / 60;
        double fractionBefore = fraction;
        double change = fraction + regenPoints + rechargePoints;
        if (Quantities.HasOverrides)
            change = Math.Max(0, Quantities.OfDouble("energy_shield_advance_change", change, AdvanceInputs, [fraction, regen, elapsed, recharge, rechargeSeconds]));
        change = RecoveryPool.SnapWholePoint(change);
        uint whole = (uint)Math.Clamp(Math.Floor(change), 0, uint.MaxValue);
        uint before = Current;
        Current = (uint)Math.Min(ceiling, (long)Current + whole);
        fraction = Current >= ceiling ? 0 : Math.Max(0, change - whole);
        if (Current >= ceiling) StopRecharge();
        if (Full) RecoveryReachedFull?.Invoke();
        // Regeneration and recharge are told apart: only the part that ran contributes, with the pool's own change
        // shared out.
        if (Owner is not null)
            RecoveryReport.Split(Owner, "energyShield", before, Current, ceiling, 0, [("regen", regenPoints),
                ("esRecharge", rechargePoints)], fractionBefore, fraction);
    }
}

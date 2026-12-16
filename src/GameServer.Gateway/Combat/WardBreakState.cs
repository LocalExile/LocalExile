/// <summary>Connection-owned, pausable combat state. No wall-clock or character-name global lifetime.</summary>
public sealed class WardBreakState
{
    public double TimedAdrenalineUntil { get; private set; } = double.NegativeInfinity;
    public uint TimedAdrenalineSource { get; private set; }
    public bool SustainedAdrenaline { get; private set; }
    public double AdrenalineUntil => SustainedAdrenaline ? double.PositiveInfinity : TimedAdrenalineUntil;
    public bool Adrenaline(double now) => now < AdrenalineUntil;
    double recoveryStarted, recoveryAt, recoveryUntil, recoveryPerSecond, pendingRecovery;
    public double RecoveryPerSecond(double now) => now >= recoveryStarted && now < recoveryUntil ? recoveryPerSecond : 0;
    public double RecoveryUntil(double now) => RecoveryPerSecond(now) > 0 ? recoveryUntil : double.NegativeInfinity;

    /// <summary>Adrenaline or the stun recovery started or was taken away (the stat steps that read it run again).</summary>
    public Action? Changed;

    double energyShieldRecoveryPerSecond, pendingEnergyShieldRecovery;

    public void Observe(double now, bool adrenalineSource, bool recoverySource, bool alive) =>
        Observe(now, adrenalineSource, recoverySource, alive, energyShieldRecoverySource: false);

    public void Observe(double now, bool adrenalineSource, bool recoverySource, bool alive,
        bool energyShieldRecoverySource)
    {
        Integrate(now);
        if (!alive) { Clear(); return; }
        bool changed = !adrenalineSource && now < TimedAdrenalineUntil
            || !recoverySource && RecoveryPerSecond(now) > 0
            || !energyShieldRecoverySource && now < recoveryUntil && energyShieldRecoveryPerSecond > 0;
        if (!energyShieldRecoverySource) energyShieldRecoveryPerSecond = 0;
        if (!adrenalineSource)
        {
            TimedAdrenalineUntil = double.NegativeInfinity;
            TimedAdrenalineSource = 0;
        }
        if (!recoverySource) recoveryPerSecond = 0;
        if (changed) Changed?.Invoke();
    }

    // Adrenaline cannot be gained while already active; repeated Ward breaks never extend it.
    public bool GrantAdrenaline(double now, int milliseconds) => GrantAdrenaline(now, (double)milliseconds, 0);

    public bool GrantAdrenaline(double now, int milliseconds, uint source) =>
        GrantAdrenaline(now, (double)milliseconds, source);

    public bool GrantAdrenaline(double now, double milliseconds, uint source)
    {
        if (!(milliseconds > 0) || Adrenaline(now)) return false;
        TimedAdrenalineUntil = now + milliseconds / 1000d;
        TimedAdrenalineSource = source;
        Changed?.Invoke();
        return true;
    }

    public void SustainAdrenaline(double now)
    {
        if (Adrenaline(now)) return;
        SustainedAdrenaline = true;
        Changed?.Invoke();
    }

    public void EndSustainedAdrenaline(bool removeTimed = false)
    {
        if (!SustainedAdrenaline && (!removeTimed || double.IsNegativeInfinity(TimedAdrenalineUntil))) return;
        SustainedAdrenaline = false;
        if (removeTimed)
        {
            TimedAdrenalineUntil = double.NegativeInfinity;
            TimedAdrenalineSource = 0;
        }
        Changed?.Invoke();
    }

    static readonly string[] StunRecoveryRateInputs = ["max_life", "percent"];
    static readonly string[] IntegratedRecoveryInputs = ["now", "until", "last_at", "rate"];

    // LocalExile v1: another accepted stun refreshes this one-second recovery, without stacking rates.
    public void Stunned(double now, uint maximumLife, int percent) =>
        Stunned(now, maximumLife, percent, maximumEnergyShield: 0, energyShieldPercent: 0);

    public void Stunned(double now, uint maximumLife, int percent, uint maximumEnergyShield, int energyShieldPercent)
    {
        Integrate(now);
        recoveryStarted = recoveryAt = now; recoveryUntil = now + 1;
        double rate = maximumLife * Math.Max(0d, percent) / 100;
        if (Quantities.HasOverrides) rate = Quantities.OfDouble("ward_break_stun_recovery_per_second", rate, StunRecoveryRateInputs, [maximumLife, percent]);
        recoveryPerSecond = rate;
        energyShieldRecoveryPerSecond = maximumEnergyShield * Math.Max(0d, energyShieldPercent) / 100;
        Changed?.Invoke();
    }

    void Integrate(double now)
    {
        double gained = Math.Max(0, Math.Min(now, recoveryUntil) - recoveryAt) * recoveryPerSecond;
        if (Quantities.HasOverrides) gained = Quantities.OfDouble("ward_break_integrated_recovery", gained, IntegratedRecoveryInputs, [now, recoveryUntil, recoveryAt, recoveryPerSecond]);
        pendingRecovery += gained;
        pendingEnergyShieldRecovery += Math.Max(0, Math.Min(now, recoveryUntil) - recoveryAt) * energyShieldRecoveryPerSecond;
        recoveryAt = Math.Max(recoveryAt, now);
    }

    /// <summary>Consumes only accrued life recovery.</summary>
    public double TakeRecovery(double now)
    {
        Integrate(now);
        double result = pendingRecovery;
        pendingRecovery = 0;
        return result;
    }

    public (double Life, double EnergyShield) TakeLifeAndEnergyShieldRecovery(double now)
    {
        Integrate(now);
        var result = (pendingRecovery, pendingEnergyShieldRecovery);
        pendingRecovery = pendingEnergyShieldRecovery = 0;
        return result;
    }

    public void Clear()
    {
        bool had = SustainedAdrenaline || double.IsFinite(TimedAdrenalineUntil)
            || recoveryPerSecond != 0 || energyShieldRecoveryPerSecond != 0;
        TimedAdrenalineUntil = double.NegativeInfinity;
        TimedAdrenalineSource = 0;
        SustainedAdrenaline = false;
        recoveryStarted = recoveryAt = recoveryUntil = recoveryPerSecond = pendingRecovery = 0;
        energyShieldRecoveryPerSecond = pendingEnergyShieldRecovery = 0;
        if (had) Changed?.Invoke();
    }

    public readonly record struct Carried(double AdrenalineSeconds, double RecoverySeconds,
        double RecoveryPerSecond, double PendingRecovery)
    {
        public uint AdrenalineSource { get; init; }
        public double EnergyShieldRecoveryPerSecond { get; init; }
        public double PendingEnergyShieldRecovery { get; init; }
    }
    public Carried Carry(double now)
    {
        Integrate(now);
        return new(Math.Max(0, TimedAdrenalineUntil - now), Math.Max(0, recoveryUntil - now),
            recoveryPerSecond, pendingRecovery)
        {
            AdrenalineSource = TimedAdrenalineSource,
            EnergyShieldRecoveryPerSecond = energyShieldRecoveryPerSecond,
            PendingEnergyShieldRecovery = pendingEnergyShieldRecovery
        };
    }
    public void Restore(Carried state, double now)
    {
        Clear(); TimedAdrenalineUntil = now + state.AdrenalineSeconds;
        TimedAdrenalineSource = state.AdrenalineSource;
        recoveryStarted = recoveryAt = now; recoveryUntil = now + state.RecoverySeconds;
        recoveryPerSecond = state.RecoveryPerSecond; pendingRecovery = state.PendingRecovery;
        energyShieldRecoveryPerSecond = state.EnergyShieldRecoveryPerSecond;
        pendingEnergyShieldRecovery = state.PendingEnergyShieldRecovery;
        Changed?.Invoke();
    }
}

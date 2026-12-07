/// <summary>Arcane Surge Support's buff and per-skill mana-spent counters, Inspiration's charges, Cruelty's buff values
/// and Overheat's per-use ailment more. Owned by the area's frame.</summary>
public sealed class SupportGemState
{
    public readonly record struct ArcaneSurgeInstance(int CastSpeedPct, int ManaRegenPct, double Until);

    readonly Dictionary<(int CastSpeedPct, int ManaRegenPct), double> arcaneSurges = [];
    double arcaneSurgeExpiryRate = 1;
    ArcaneSurgeInstance effectiveArcaneSurge;

    public double ArcaneSurgeUntil => effectiveArcaneSurge.Until;
    public int ArcaneSurgeCastSpeedPct => effectiveArcaneSurge.CastSpeedPct;
    public int ArcaneSurgeManaRegenPct => effectiveArcaneSurge.ManaRegenPct;

    /// <summary>The deadline the client's Arcane Surge buff was last shown with.</summary>
    public double ArcaneSurgeShownUntil;

    /// <summary>Mana spent on each supported spell since its last Arcane Surge trigger.</summary>
    public readonly Dictionary<ushort, long> ArcaneSurgeSpent = [];

    /// <summary>Inspiration charges held (0-5), when they expire, and the shared mana counter towards the support's
    /// reset threshold.</summary>
    public int InspirationCharges;
    public double InspirationUntil;
    public long InspirationSpent;

    /// <summary>The running Cruelty instances: each strength (1-40 percent more damage over time) and when it ends
    /// (Clock seconds). Only the strongest running one applies; a weaker one takes over when it ends.</summary>
    public readonly Dictionary<int, double> CrueltyInstances = [];

    /// <summary>The one Cruelty buff instance shown to the client, the value and deadline it was last shown with, and
    /// whether the last gain or refresh changed something the client must be told about.</summary>
    public ushort CrueltyBuff, PresentedCruelty;
    public int PresentedCrueltyPct;
    public double CrueltyShownUntil;
    public bool CrueltyRefresh;

    /// <summary>Each skill's more ailment damage from Overheat's last use (1 when its use consumed no Fortification).</summary>
    public readonly Dictionary<ushort, double> OverheatMore = [];

    /// <summary>Client instances for the two buffs and the counts last shown for Inspiration.</summary>
    public ushort ArcaneSurgeBuff, PresentedArcaneSurge, InspirationBuff, PresentedInspiration;
    public int PresentedInspirationCharges;
    public bool ArcaneSurgeRefresh, PresentedArcaneSurgeFromFlask, InspirationRefresh, PendingStats;

    public ArcaneSurgeInstance ArcaneSurgeAt(double now)
    {
        ArcaneSurgeInstance best = default;
        foreach (var (strength, until) in arcaneSurges)
            if (until > now && (best.Until == 0 || strength.ManaRegenPct > best.ManaRegenPct
                || strength.ManaRegenPct == best.ManaRegenPct && strength.CastSpeedPct > best.CastSpeedPct))
                best = new(strength.CastSpeedPct, strength.ManaRegenPct, until);
        return best;
    }

    public bool ArcaneSurgeActiveAt(double now) => ArcaneSurgeAt(now).Until > now;

    public bool GainArcaneSurge(double now, int durationMs, int castSpeedPct, int manaRegenPct)
    {
        var strength = (castSpeedPct, manaRegenPct);
        double until = now + durationMs / (1000.0 * arcaneSurgeExpiryRate);
        if (until <= now || arcaneSurges.GetValueOrDefault(strength) >= until) return false;
        arcaneSurges[strength] = until;
        return true;
    }

    public bool SetArcaneSurgeExpiryRate(double now, double rate)
    {
        if (arcaneSurgeExpiryRate == rate) return false;
        foreach (var (strength, deadline) in arcaneSurges.ToArray())
            arcaneSurges[strength] = RecipientEffectTime.RetimedDeadline(deadline, now, arcaneSurgeExpiryRate, rate);
        arcaneSurgeExpiryRate = rate;
        return RefreshArcaneSurge(now);
    }

    public bool RefreshArcaneSurge(double now)
    {
        foreach (var (strength, deadline) in arcaneSurges)
            if (deadline <= now) arcaneSurges.Remove(strength);
        var previous = effectiveArcaneSurge;
        effectiveArcaneSurge = ArcaneSurgeAt(now);
        if (previous.CastSpeedPct != ArcaneSurgeCastSpeedPct || previous.ManaRegenPct != ArcaneSurgeManaRegenPct
            || (previous.Until == 0) != (ArcaneSurgeUntil == 0))
        {
            PendingStats = true;
            ArcaneSurgeRefresh = true;
        }
        return previous != effectiveArcaneSurge;
    }

    public void ClearArcaneSurge()
    {
        arcaneSurges.Clear();
        effectiveArcaneSurge = default;
        ArcaneSurgeShownUntil = 0;
    }

    /// <summary>The strongest running Cruelty instance and when it ends; (0, 0) when none is running.</summary>
    public (int Pct, double Until) CrueltyActiveAt(double now)
    {
        (int Pct, double Until) best = (0, 0);
        foreach (var (pct, until) in CrueltyInstances)
            if (until > now && pct > best.Pct) best = (pct, until);
        return best;
    }
}

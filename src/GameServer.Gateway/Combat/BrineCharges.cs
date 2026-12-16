/// <summary>
/// The Brine Charges a character holds: what "#% chance to gain a Brine Charge instead of an Endurance Charge"
/// (Tidebreaker) turns a gained Endurance Charge into. They are a charge of their own, held beside the Endurance Charges,
/// not a fourth <see cref="ChargeType"/>: what counts, shares, consumes or grants the three standard types does not
/// touch them. The maximum is the maximum Endurance Charges (ReminderText 445), the minimum Endurance Charges do not count
/// for them (poewiki, Tidebreaker), and as with every charge a gain starts the duration of all of them again.
/// Not thread-safe, as <see cref="Charges.State"/>, which holds it.
/// </summary>
public sealed class BrineCharges
{
    /// <summary>What one charge adds: 4% of Physical Damage as extra Cold and 4% as extra Lightning Damage
    /// (<c>PanelStatDefaults</c>), by the per-charge stat and the stat it becomes.</summary>
    public static readonly (uint PerCharge, uint Total)[] Gains =
    [
        (Stat.PhysicalDamagePctToAddAsColdPerBrineCharge, Stat.PhysicalDamagePctToAddAsCold),
        (Stat.PhysicalDamagePctToAddAsLightningPerBrineCharge, Stat.PhysicalDamagePctToAddAsLightning),
    ];

    public int Held { get; private set; }

    /// <summary>When they all expire (game clock seconds); −∞ when none are held.</summary>
    public double ExpiresAt { get; private set; } = double.NegativeInfinity;

    /// <summary>The buff the client has.</summary>
    public Charges.Shown Presented { get; private set; }

    /// <summary>Whether the client's buff has another count or deadline than the charges held.</summary>
    public bool PresentationPending => Presented.Count != Held || Held > 0 && Presented.ExpiresAt != ExpiresAt;

    public void Present() => Presented = new(Held, ExpiresAt, (ushort)(Held > 0 ? 1 : 0));

    public void ForgetPresented() => Presented = default;

    /// <summary>Gains charges up to the maximum; their duration starts again, at the maximum too.</summary>
    public void Gain(int count, double expiresAt, int maximum)
    {
        if (count <= 0 || maximum <= 0) return;
        Held = (int)Math.Min(maximum, (long)Held + count);
        ExpiresAt = expiresAt;
    }

    /// <summary>All of them go when their duration has run out. Returns whether they did.</summary>
    public bool Expire(double now) => Held > 0 && now >= ExpiresAt && Clear();

    /// <summary>Those above a maximum that went down are lost. Returns whether any were.</summary>
    public bool Clamp(int maximum)
    {
        if (Held <= maximum) return false;
        if (maximum <= 0) return Clear();
        Held = maximum;
        return true;
    }

    public bool Clear()
    {
        bool any = Held > 0;
        Held = 0;
        ExpiresAt = double.NegativeInfinity;
        return any;
    }

    internal void Retime(double now, double previousRate, double rate)
    {
        if (previousRate == rate || Held == 0) return;
        ExpiresAt = RecipientEffectTime.RetimedDeadline(ExpiresAt, now, previousRate, rate);
    }

    internal void Restore(int held, double expiresAt) => (Held, ExpiresAt) = (held, expiresAt);
}

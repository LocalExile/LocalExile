

/// <summary>
/// The attack timer every attack shares (the default attack and the attack gem skills). While a button is held the client
/// keeps aiming the attack, so a use may only start a swing once the previous attack is over; the client's jitter lets
/// one arrive up to a quarter of an attack early, and the schedule stays on its cadence
/// (Agents/docs/protocol/11-skills.md §5).
/// </summary>
public static class AttackTiming
{
    static readonly string[] WindowInputs = ["now", "next", "seconds"],
        ContactInputs = ["seconds", "contact", "offset", "early"];

    /// <summary>How early a use may arrive, as a fraction of the attack time.</summary>
    public const double EarlyAllowance = 0.25;

    /// <summary>Whether a use at <paramref name="now"/> may start an attack whose previous one was at <paramref name="next"/>.</summary>
    public static bool Ready(double now, double next, double seconds)
    {
        bool code = now >= next - seconds * EarlyAllowance;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("attack_timing_early_ready", code ? 1 : 0, WindowInputs, [now, next, seconds]) != 0;
    }

    /// <summary>When the attack after this one may start: one attack time after the later of now and the previous one.</summary>
    public static double After(double now, double next, double seconds)
    {
        double code = Math.Max(now, next) + seconds;
        return !Quantities.HasOverrides ? code
            : Math.Max(now, Quantities.OfDouble("attack_timing_after", code, WindowInputs, [now, next, seconds]));
    }

    /// <summary>How long before the next use may arrive a pending hit has landed at the latest (seconds): the next use
    /// starts a new action, which cancels a hit still waiting.</summary>
    public const double LandMargin = 0.05;

    /// <summary>When an attack's hit lands after its swing starts (seconds): <paramref name="contact"/> (the animation's
    /// contact keyframe, a fraction of the attack) of the attack time plus <paramref name="offset"/>, never below 0 and
    /// never after the next use may arrive (a quarter of an attack early, less <see cref="LandMargin"/>; without
    /// <paramref name="early"/> uses, as on a lockstep client whose repeats the server paces, the attack time).</summary>
    public static double ContactDelay(double seconds, double contact, double offset, bool early = true)
    {
        double latest = Math.Max(0, seconds * (early ? 1 - EarlyAllowance : 1) - LandMargin);
        double delay = seconds * contact + offset;
        double code = double.IsFinite(delay) ? Math.Clamp(delay, 0, latest) : Math.Min(seconds / 2, latest);
        return !Quantities.HasOverrides ? code
            : Math.Clamp(Quantities.OfDouble("attack_timing_contact_delay", code, ContactInputs, [seconds, contact, offset, early ? 1 : 0]), 0, latest);
    }
}

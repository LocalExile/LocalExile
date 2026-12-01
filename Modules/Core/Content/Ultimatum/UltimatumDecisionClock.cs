namespace GameServer.Modules.Ultimatum;

/// <summary>The party's decision uses elapsed real time; the combat clock remains frozen.</summary>
public sealed class UltimatumDecisionClock(double remaining = 30)
{
    // The client tables expose no party deadline; thirty seconds is server calibration.
    public const double Duration = 30;
    public double Remaining { get; private set; } = Math.Clamp(remaining, 0, Duration);
    public bool Expired => Remaining <= 0;
    public void Reset() => Remaining = Duration;
    public void Advance(double seconds, bool everyonePresent)
    {
        if (everyonePresent && double.IsFinite(seconds) && seconds > 0)
            Remaining = Math.Max(0, Remaining - seconds);
    }
}

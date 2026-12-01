namespace GameServer.Modules.Sanctum;

/// <summary>
/// Resolve and its three defences. The wiki gives the anchors (40% Mitigation at about 3M Armour, 40% Avoidance at
/// about 3M Evasion, the Aegis at its cap at about 160k maximum Energy Shield) and says all three scale
/// "approximately logarithmically"; the curve itself and the order the three apply in are estimated, and the base
/// Resolve a hit takes has not been measured, so every loss here starts from a base the caller gives.
/// <para>
/// What the client's own stats say about the three (client.db SanctumDefenceIcons, whose Stat column names Stats
/// rows 18794 / 18795 / 18796): Mitigation is
/// <c>sanctum_damage_taken_+%_final_from_armour</c> ("Mitigation prevents a portion of Resolve loss and scales with
/// your Armour"), Avoidance is <c>chance_to_avoid_sanctum_damage_%</c> -- a CHANCE to avoid the loss, not a share of
/// it, so <see cref="Lose"/> rolls it instead of multiplying by it -- and the Aegis is
/// <c>sanctum_damage_aegis_max_absorption</c>, whose "Up to 50% of Resolve loss from Enemy Hits" is the share
/// <see cref="SanctumTables.AegisCap"/> caps.
/// </para>
/// </summary>
public static class SanctumResolve
{
    /// <summary>What one hit did: what it would have taken, what the Aegis took, what Resolve lost, and whether
    /// Avoidance avoided the whole loss.</summary>
    public readonly record struct Hit(int Base, int AfterMitigation, int FromAegis, int FromResolve, bool Avoided);

    /// <summary>A defence's #% at a value: a log model anchored so that
    /// <paramref name="value"/> == <paramref name="at"/> gives <paramref name="cap"/>. The shape is estimated;
    /// only the anchor is the wiki's.</summary>
    public static double Pct(double value, double at, double cap)
    {
        double v = Math.Max(0, value);
        return v <= 0 ? 0 : Math.Min(cap, cap * Math.Log(1 + v) / Math.Log(1 + at));
    }

    public static double Mitigation(double armour) => Pct(armour, SanctumTables.MitigationAt, SanctumTables.MitigationCap);

    public static double Avoidance(double evasion) => Pct(evasion, SanctumTables.AvoidanceAt, SanctumTables.AvoidanceCap);

    public static double Aegis(double energyShield) => Pct(energyShield, SanctumTables.AegisAt, SanctumTables.AegisCap);

    /// <summary>
    /// One hit's Resolve loss from a base loss the caller gives: Mitigation takes its percent off, Avoidance is rolled
    /// and takes all of it when it hits, and the Aegis takes its percent of what is left -- at most
    /// <see cref="SanctumTables.AegisCap"/> of it -- before Resolve does. The order is estimated; the base is the
    /// caller's because no capture carries one.
    /// </summary>
    public static Hit Lose(int baseLoss, double armour, double evasion, double energyShield, Random rng)
    {
        int start = Math.Max(0, baseLoss);
        int afterMitigation = (int)Math.Round(start * (1 - Mitigation(armour) / 100), MidpointRounding.AwayFromZero);
        if (rng.NextDouble() * 100 < Avoidance(evasion))
            return new Hit(start, afterMitigation, 0, 0, true);
        int fromAegis = (int)Math.Round(afterMitigation * (Aegis(energyShield) / 100), MidpointRounding.AwayFromZero);
        return new Hit(start, afterMitigation, fromAegis, Math.Max(0, afterMitigation - fromAegis), false);
    }
}

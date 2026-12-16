public sealed partial class ChargeSession
{
    int appliedBrine;

    /// <summary>The Brine Charges the character has now.</summary>
    public int Brine => Math.Min(State.Brine.Held, Math.Max(0, limits[(int)ChargeType.Endurance].Maximum));

    // "#% chance to gain a Brine Charge instead of an Endurance Charge": every Endurance Charge of a gain rolls for
    // itself, and the gain keeps those that stay Endurance Charges. A gain "up to maximum" is the charges missing to it,
    // at least one. A Brine Charge lasts as long as the Endurance Charge it replaces. Brutal Charges are no Endurance
    // Charges, so nothing turns into Brine Charges under that conversion (poewiki, Arn's Anguish).
    ChargeGains.Gain TakeBrine(ChargeGains.Gain gain, double now, Random rng, List<string> log)
    {
        int chance = gain is { Type: ChargeType.Endurance, Count: > 0 } && !Converted(ChargeType.Endurance)
            ? Observed(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge) : 0;
        if (chance <= 0) return gain;
        var limit = limits[(int)ChargeType.Endurance];
        int count = gain.ToMaximum ? Math.Max(1, limit.Maximum - State.Effective(ChargeType.Endurance, limit)) : gain.Count;
        int brine = 0;
        for (int i = 0; i < count; i++)
            if (ChargeGains.Rolls(chance, rng)) brine++;
        if (brine == 0) return gain;
        if (State.Brine.Expire(now)) log.Add("brine charges expired");
        int before = State.Brine.Held;
        State.Brine.Gain(brine, now + limit.DurationMs / 1000.0 / State.ExpiryRate, limit.Maximum);
        log.Add($"{gain.Source}: brine charges {before} -> {State.Brine.Held}/{limit.Maximum}, {limit.DurationMs / 1000.0:0.###} s");
        return gain with { Count = count - brine, ToMaximum = false };
    }

    // The end of a step: expiry, a lower maximum, and whether the count changed. The damage the charges add is in the
    // character's sources, which no other input of theirs tells about a Brine Charge.
    bool SettleBrine(double now, List<string> log)
    {
        if (State.Brine.Expire(now)) log.Add("brine charges expired");
        int maximum = Math.Max(0, limits[(int)ChargeType.Endurance].Maximum);
        if (State.Brine.Clamp(maximum)) log.Add($"brine charges down to the maximum {maximum}");
        if (State.Brine.Held == appliedBrine) return false;
        appliedBrine = State.Brine.Held;
        if (Owner is { } player) Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }
}

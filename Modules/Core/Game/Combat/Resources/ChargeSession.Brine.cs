public sealed partial class ChargeSession
{
    int appliedBrine;

    /// <summary>The Brine Charges the character has now.</summary>
    public int Brine
    {
        get
        {
            lock (observationGate)
                return Math.Min(State.Brine.Held, Math.Max(0, limits[(int)ChargeType.Endurance].Maximum));
        }
    }

    internal bool BrineChanged
    {
        get { lock (observationGate) return Brine != appliedBrine || State.Brine.Held != appliedBrine; }
    }

    // "#% chance to gain a Brine Charge instead of an Endurance Charge": rolls once per Endurance Charge gain, so a
    // multi-charge gain (Enduring Cry, Replica Farrul's Fur, Unflinching) grants either all Brine Charges or all
    // Endurance Charges, never a mix (poewiki, Tidebreaker / Brine Charge). A gain "up to maximum" grants the Endurance
    // Charges missing to maximum, at least one when already at maximum. A Brine Charge lasts as long as the Endurance
    // Charge it replaces. Brutal Charges are not Endurance Charges (Arn's Anguish), so nothing converts under them.
    bool TakeBrine(ChargeGains.Gain gain, GainInputs inputs, bool toMaximum, double now, Random rng,
        ref List<string>? log, long generation)
    {
        if (gain.Count <= 0 || inputs.Converted || inputs.BrineChance <= 0) return false;
        var limit = inputs.Limit;
        int durationMs = gain.DurationMs ?? limit.DurationMs;
        if (limit.Maximum <= 0 || durationMs <= 0 || !ChargeGains.Rolls(inputs.BrineChance, rng)) return false;

        lock (observationGate)
        {
            if (!Current(generation)) return true;
            limit = CommitLimitLocked(ChargeType.Endurance, inputs, brine: true);
            durationMs = gain.DurationMs ?? limit.DurationMs;
            if (limit.Maximum <= 0 || durationMs <= 0) return true;
            int count = toMaximum
                ? Math.Max(1, limit.Maximum - State.Effective(ChargeType.Endurance, limit))
                : gain.Count;
            log ??= [];
            if (State.Brine.Expire(now)) log.Add("brine charges expired");
            int before = State.Brine.Held;
            State.Brine.Gain(count, now + durationMs / 1000.0 / State.ExpiryRate, limit.Maximum);
            log.Add($"{gain.Source}: brine charges {before} -> {State.Brine.Held}/{limit.Maximum}, " +
                $"{durationMs / 1000.0:0.###} s");
        }
        return true;
    }

    // The end of a step: expiry, a lower maximum, and whether the count changed. The damage the charges add is in the
    // character's sources, which no other input of theirs tells about a Brine Charge.
    bool SettleBrine(double now, List<string> log)
    {
        if (State.Brine.Expire(now)) log.Add("brine charges expired");
        int maximum = Math.Max(0, Limits(ChargeType.Endurance).Maximum);
        if (State.Brine.Clamp(maximum)) log.Add($"brine charges down to the maximum {maximum}");
        if (State.Brine.Held == appliedBrine) return false;
        appliedBrine = State.Brine.Held;
        return true;
    }
}

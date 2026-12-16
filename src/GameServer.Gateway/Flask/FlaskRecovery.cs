using GameServer.Core.Protocol.Instance;

/// <summary>
/// One use of a life or mana flask with its quality, its mods and the character's flask stats (Agents/docs/protocol/
/// 13-items.md §8): what it recovers instantly and over how long, as Path of Building's Item.lua and CalcPerform
/// calcFlaskRecovery and poewiki (Flask, "Recovery from flasks") compute it.
/// </summary>
public static class FlaskRecovery
{
    /// <summary>A use: life and mana recovered over <paramref name="Seconds"/> and instantly, what it takes from the other
    /// pool on use, the mana that comes all at once at the end instead (0: none), whether the effect stays on a full pool, the extra
    /// life a life flask's suffix recovers over 10 s when used below full life, and whether it does not queue (Enduring:
    /// "Effect is not removed when Unreserved Mana is Filled / Effect does not Queue").</summary>
    public sealed record Use(double Life, double Mana, double Seconds, double InstantLife, double InstantMana,
        double RemovesLife, double RemovesMana, double ManaAtEnd, bool LifeStaysAtFull, bool ManaStaysAtFull, double ExtraLife,
        bool NoQueue = false, double? LifeSeconds = null, double? ManaSeconds = null);

    /// <summary>The extra life's duration: "Recover an additional #% of Life over 10 seconds if used while not on Full
    /// Life" (local_flask_additional_x%_life_recovery_per_second_over_10_seconds_if_not_on_full_life).</summary>
    public const double ExtraLifeSeconds = 10;

    static readonly string[] InstantLifeInputs = ["life", "instant_life", "removes_life", "max_life", "life_cap"];
    static readonly string[] InstantManaInputs = ["mana", "instant_mana", "removes_mana", "mana_cap"];
    static readonly string[] LowLifeMoreInputs = ["low_life", "pct"];
    static readonly string[] AmountInputs = ["base_amount", "quality", "local_increased", "character_increased", "effect", "low_life_more"];
    static readonly string[] CommonRateInputs = ["local_speed", "char_speed"];
    static readonly string[] SecondsInputs = ["base_seconds", "local_duration", "character_duration", "common_rate", "typed_rate", "instant"];
    static readonly string[] OverTimeInputs = ["base_total", "instant_pct", "duration_inc"];
    static readonly string[] InstantPortionInputs = ["base_total", "instant_pct"];
    static readonly string[] CrossRemovalInputs = ["pool_total", "remove_pct"];
    static readonly string[] ExtraLifeInputs = ["life", "max_life", "life_total", "extra_pct"];

    /// <summary>A use's instant part and what it takes from the other pool, applied to <paramref name="life"/> and
    /// <paramref name="mana"/> (life never below 1, mana up to <paramref name="manaCap"/>): the new pools, or null when the
    /// player is dead (life 0) — a flask must not bring a dead player back to 1 life.</summary>
    public static (uint Life, uint Mana)? Instant(Use r, uint life, uint mana, uint maxLife, uint lifeCap, int manaCap)
    {
        if (life == 0) return null;
        uint nextLife = (uint)Math.Clamp(Math.Floor(life + r.InstantLife - r.RemovesLife), 1, Math.Max(1u, Math.Min(maxLife, lifeCap)));
        uint nextMana = (uint)Math.Clamp(Math.Floor(mana + r.InstantMana - r.RemovesMana), 0, Math.Max(0, manaCap));
        if (Quantities.HasOverrides)
        {
            nextLife = (uint)Math.Clamp(Quantities.OfDouble("flask_instant_life_pool", nextLife, InstantLifeInputs, [life, r.InstantLife, r.RemovesLife, maxLife, lifeCap]), 1, uint.MaxValue);
            nextMana = (uint)Math.Clamp(Quantities.OfDouble("flask_instant_mana_pool", nextMana, InstantManaInputs, [mana, r.InstantMana, r.RemovesMana, manaCap]), 0, uint.MaxValue);
        }
        return (nextLife, nextMana);
    }

    /// <summary>Low life is half of maximum life or less (Path of Building Data.lua LowPoolThreshold 0.5).</summary>
    public static bool LowLife(uint life, uint maxLife) => global::LowLife.Is(life, maxLife, global::LowLife.DefaultThresholdPct);

    /// <summary>The use of <paramref name="type"/> (Flasks.dat) as <paramref name="flask"/>, with its local mods
    /// (<paramref name="local"/>, by Stats.dat Id) and the character's stats (<paramref name="character"/>).</summary>
    /// <remarks>
    /// Amount: base × (1 + quality) × (1 + increased amount recovered) × (1 + the character's increased life / mana
    /// recovery from flasks) × (1 + increased flask effect duration, which lengthens the recovery at the same rate) ×
    /// (increased flask effect + the low-life more multiplier − 1: the low-life part is not scaled by flask effect).
    /// Instant part: the partial-instant mods (50%), all of it
    /// with "Instant Recovery" or, on low life, "Instant Recovery when on Low Life". Time: base × (1 + increased duration)
    /// / (1 + increased recovery rate), the character's flask recovery rate dividing it again.
    /// </remarks>
    public static Use For(Flasks.Flask type, Item flask, IReadOnlyDictionary<uint, int> local, Func<uint, int> character,
        uint life, uint maxLife, int playerLevel = 1, double finalMultiplier = 1) =>
        For(type, flask, local, character, life, maxLife, playerLevel, finalMultiplier, lifeAmountMultiplier: 1);

    public static Use For(Flasks.Flask type, Item flask, IReadOnlyDictionary<uint, int> local, Func<uint, int> character,
        uint life, uint maxLife, int playerLevel, double finalMultiplier, double lifeAmountMultiplier) =>
        For(type, flask, local, character, life, maxLife, playerLevel, finalMultiplier, lifeAmountMultiplier,
            mana: 0, maxMana: 0, countsAsLowLife: false);

    public static Use For(Flasks.Flask type, Item flask, IReadOnlyDictionary<uint, int> local, Func<uint, int> character,
        uint life, uint maxLife, int playerLevel, double finalMultiplier, double lifeAmountMultiplier,
        uint mana, uint maxMana, bool countsAsLowLife = false)
    {
        int L(uint name) => local.GetValueOrDefault(name);
        int lowLifeThreshold = global::LowLife.Threshold(
            character(Stat.LowLifeThresholdPctOverride), character(Stat.LowLifeThresholdPct));
        bool lowLife = global::LowLife.Is(life, maxLife, lowLifeThreshold, countsAsLowLife);
        bool lowMana = maxMana > 0 && (long)mana * 2 <= maxMana;
        double quality = 1 + flask.Quality / 100.0;
        int lowLifePct = L(Stat.LocalFlaskAmountToRecoverPlusPctWhenOnLowLife);
        double lowLifeMore = lowLife ? 1 + lowLifePct / 100.0 : 1;
        if (Quantities.HasOverrides) lowLifeMore = Quantities.OfDouble("flask_low_life_more", lowLifeMore, LowLifeMoreInputs, [lowLife ? 1 : 0, lowLifePct]);
        int baseInstant = character(Stat.FlaskRecoveryIsInstant) != 0 || L(Stat.LocalFlaskRecoversInstantly) > 0
            || lowLife && L(Stat.LocalFlaskRecoverInstantlyWhenOnLowLife) > 0
            ? 100 : Math.Clamp(L(Stat.LocalFlaskRecoveryAmountPctToRecoverInstantly), 0, 100);
        int lifeInstant = type.LifePerUse > 0 && lowLife && character(Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife) != 0
            ? 100 : baseInstant;
        int manaInstant = type.ManaPerUse > 0 && lowMana && character(Stat.ManaFlaskRecoveryIsInstantWhileOnLowMana) != 0
            ? 100 : baseInstant;
        double durationInc = PanelStats.FlaskDurationIncrease(character, playerLevel);
        double effect = FlaskEffectScaling.Multiplier(character, playerLevel, L(Stat.LocalFlaskEffectPlusPct), finalMultiplier: finalMultiplier);
        // The low-life more multiplier is not scaled by flask effect (Path of Building CalcPerform: "More life recovery
        // while on low life is not affected by flask effect (verified ingame)"): × (effect + more − 1), not × more × effect.
        double Amount(int baseAmount, uint localSpecific, uint characterSpecific, int extraCharacterPct = 0)
        {
            long localInc = (long)L(Stat.LocalFlaskAmountToRecoverPlusPct) + L(localSpecific);
            long charInc = (long)character(characterSpecific) + character(Stat.FlaskLifeAndManaToRecoverPlusPct) + extraCharacterPct;
            double code = baseAmount * quality * Math.Max(0, 100 + localInc) / 100.0
                * Math.Max(0, 100 + charInc) / 100.0 * Math.Max(0, effect + lowLifeMore - 1);
            return !Quantities.HasOverrides ? code : Quantities.OfDouble("flask_recovery_amount", code, AmountInputs, [baseAmount, flask.Quality, localInc, charInc, effect, lowLifeMore]);
        }
        double life0 = Amount(type.LifePerUse, Stat.LocalFlaskLifeToRecoverPlusPct, Stat.FlaskLifeToRecoverPlusPct,
            lowLife ? character(Stat.LifeRecoveryPlusPctFromFlasksWhileOnLowLife) : 0)
            * lifeAmountMultiplier
            * Math.Max(0, 100L + character(Stat.PathfinderFlaskLifeToRecoverPlusPctFinal)) / 100.0;
        double mana0 = Amount(type.ManaPerUse, Stat.LocalFlaskManaToRecoverPlusPct, Stat.FlaskManaToRecoverPlusPct);
        int localSpeed = L(Stat.LocalFlaskRecoverySpeedPlusPct), charSpeed = character(Stat.FlaskRecoverySpeedPlusPct);
        double commonRate = Math.Max(0, 100.0 + localSpeed) / 100.0 * Math.Max(0, 100.0 + charSpeed) / 100.0;
        if (Quantities.HasOverrides) commonRate = Quantities.OfDouble("flask_common_recovery_rate", commonRate, CommonRateInputs, [localSpeed, charSpeed]);
        // Pinned PoB CalcPerform calculates each resource independently: generic rate × that pool's rate.
        // A hybrid's faster Mana recovery must not accelerate its Life recovery or shorten its remaining Life effect.
        double Seconds(uint typedRate, int poolInstant)
        {
            int localDur = L(Stat.LocalFlaskDurationPlusPct), typed = character(typedRate);
            double code = poolInstant >= 100 ? 0
                : type.Seconds * Math.Max(0, 100.0 + localDur) / 100.0 * Math.Max(0, 100.0 + durationInc) / 100.0
                    * Math.Max(0, 100.0 + L(Stat.LocalFlaskDurationPlusPctFinal)) / 100.0
                    / Math.Max(0.01, commonRate * Math.Max(0, 100.0 + typed) / 100.0);
            return !Quantities.HasOverrides ? code : Quantities.OfDouble("flask_recovery_seconds", code, SecondsInputs, [type.Seconds, localDur, durationInc, commonRate, typed, poolInstant]);
        }
        double lifeSeconds = type.LifePerUse > 0 ? Seconds(Stat.FlaskLifeRecoveryRatePlusPct, lifeInstant) : 0;
        double manaSeconds = type.ManaPerUse > 0 ? Seconds(Stat.FlaskManaRecoveryRatePlusPct, manaInstant) : 0;
        double seconds = Math.Max(lifeSeconds, manaSeconds);
        // Increased flask effect duration recovers for longer at the same rate: more in all (not for the instant part).
        double longer = Math.Max(0, 100 + durationInc) / 100.0;
        double lifeOverTime = life0 * (1 - lifeInstant / 100.0) * longer;
        double manaOverTime = mana0 * (1 - manaInstant / 100.0) * longer;
        double lifeInstantAmount = life0 * lifeInstant / 100.0;
        double manaInstantAmount = mana0 * manaInstant / 100.0;
        if (Quantities.HasOverrides)
        {
            lifeOverTime = Quantities.OfDouble("flask_life_over_time", lifeOverTime, OverTimeInputs, [life0, lifeInstant, durationInc]);
            manaOverTime = Quantities.OfDouble("flask_life_over_time", manaOverTime, OverTimeInputs, [mana0, manaInstant, durationInc]);
            lifeInstantAmount = Quantities.OfDouble("flask_instant_portion", lifeInstantAmount, InstantPortionInputs, [life0, lifeInstant]);
            manaInstantAmount = Quantities.OfDouble("flask_instant_portion", manaInstantAmount, InstantPortionInputs, [mana0, manaInstant]);
        }
        double lifeTotal = lifeOverTime + lifeInstantAmount, manaTotal = manaOverTime + manaInstantAmount;
        int removeLifePct = L(Stat.LocalFlaskRemovesPctOfManaRecoveryFromLifeOnUse);
        int removeManaPct = L(Stat.LocalFlaskRemovesPctOfLifeRecoveryFromManaOnUse);
        int extraPct = L(Stat.LocalFlaskAdditionalXPctLifeRecoveryPerSecondOver10SecondsIfNotOnFullLife);
        double removesLife = manaTotal * removeLifePct / 100.0;
        double removesMana = lifeTotal * removeManaPct / 100.0;
        double extraLife = extraPct > 0 && !FullLife.Is(life, maxLife, character) ? lifeTotal * extraPct / 100.0 : 0;
        if (Quantities.HasOverrides)
        {
            removesLife = Quantities.OfDouble("flask_cross_pool_removal", removesLife, CrossRemovalInputs, [manaTotal, removeLifePct]);
            removesMana = Quantities.OfDouble("flask_cross_pool_removal", removesMana, CrossRemovalInputs, [lifeTotal, removeManaPct]);
            extraLife = Quantities.OfDouble("flask_extra_life_over_10s", extraLife, ExtraLifeInputs, [life, maxLife, lifeTotal, extraPct]);
        }
        bool manaAtEnd = L(Stat.LocalFlaskManaRecoveryOccursInstantlyAtEndOfFlaskEffect) > 0 && manaSeconds > 0;
        return new Use(
            Life: lifeOverTime, Mana: manaAtEnd ? 0 : manaOverTime, Seconds: seconds,
            InstantLife: lifeInstantAmount, InstantMana: manaInstantAmount,
            RemovesLife: removesLife, RemovesMana: removesMana,
            ManaAtEnd: manaAtEnd ? manaOverTime : 0,
            LifeStaysAtFull: character(Stat.LifeFlaskEffectsAreNotRemovedAtFullLife) > 0,
            ManaStaysAtFull: L(Stat.LocalFlaskEffectNotRemovedAtFullMana) > 0 || character(Stat.ManaFlaskEffectsAreNotRemovedAtFullMana) > 0,
            // "Recover an additional #% of Flask's Life Recovery Amount over 10 seconds if used while not on Full Life".
            ExtraLife: extraLife,
            // "Effect does not Queue": Enduring, and the character's "Life / Mana Flask Effects are not removed when … is
            // Filled / … do not Queue" on that kind of flask.
            NoQueue: manaOverTime > 0 && L(Stat.LocalFlaskEffectNotRemovedAtFullMana) > 0
                || lifeOverTime > 0 && character(Stat.LifeFlaskEffectsAreNotRemovedAtFullLife) > 0
                || manaOverTime > 0 && character(Stat.ManaFlaskEffectsAreNotRemovedAtFullMana) > 0,
            LifeSeconds: lifeSeconds, ManaSeconds: manaSeconds);
    }
}

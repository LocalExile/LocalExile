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

    public static Func<uint, double, double, uint, uint, uint, uint>? InstantLifeFormula;
    public static Func<uint, double, double, int, uint, uint>? InstantManaFormula;
    public static Func<bool, int, double, double>? LowLifeMoreFormula;
    public static Func<double, int, double, double, double>? OverTimeFormula;
    public static Func<double, int, double, double>? InstantPortionFormula;
    public static Func<int, int, double, double>? CommonRateFormula;
    public static Func<double, int, double, double>? CrossPoolRemovalFormula;
    public static Func<uint, uint, double, int, double, double>? ExtraLifeFormula;

    public static uint ComputeInstantLife(uint life, double instantLife, double removesLife, uint maxLife, uint lifeCap)
    {
        uint code = (uint)Math.Clamp(Math.Floor(life + instantLife - removesLife), 1, Math.Min(maxLife, lifeCap));
        return InstantLifeFormula is { } f ? f(life, instantLife, removesLife, maxLife, lifeCap, code) : code;
    }

    public static uint ComputeInstantMana(uint mana, double instantMana, double removesMana, int manaCap)
    {
        uint code = (uint)Math.Clamp(Math.Floor(mana + instantMana - removesMana), 0, Math.Max(0, manaCap));
        return InstantManaFormula is { } f ? f(mana, instantMana, removesMana, manaCap, code) : code;
    }

    public static double ComputeLowLifeMore(bool lowLife, int lowLifeMorePct)
    {
        double code = lowLife ? 1 + lowLifeMorePct / 100.0 : 1;
        return LowLifeMoreFormula is { } f ? f(lowLife, lowLifeMorePct, code) : code;
    }

    public static double ComputeOverTime(double baseTotal, int instantPct, double durationInc)
    {
        double code = baseTotal * (1 - instantPct / 100.0) * ((100 + durationInc) / 100.0);
        return OverTimeFormula is { } f ? f(baseTotal, instantPct, durationInc, code) : code;
    }

    public static double ComputeInstantPortion(double baseTotal, int instantPct)
    {
        double code = baseTotal * instantPct / 100.0;
        return InstantPortionFormula is { } f ? f(baseTotal, instantPct, code) : code;
    }

    public static double ComputeCommonRate(int localSpeed, int charSpeed)
    {
        double code = (100.0 + localSpeed) / 100.0 * (100.0 + charSpeed) / 100.0;
        return CommonRateFormula is { } f ? f(localSpeed, charSpeed, code) : code;
    }

    public static double ComputeCrossPoolRemoval(double poolTotal, int removePct)
    {
        double code = poolTotal * removePct / 100.0;
        return CrossPoolRemovalFormula is { } f ? f(poolTotal, removePct, code) : code;
    }

    public static double ComputeExtraLife(uint life, uint maxLife, double lifeTotal, int extraPct)
    {
        double code = life < maxLife ? lifeTotal * extraPct / 100.0 : 0;
        return ExtraLifeFormula is { } f ? f(life, maxLife, lifeTotal, extraPct, code) : code;
    }

    /// <summary>A use's instant part and what it takes from the other pool, applied to <paramref name="life"/> and
    /// <paramref name="mana"/> (life never below 1, mana up to <paramref name="manaCap"/>): the new pools, or null when the
    /// player is dead (life 0) — a flask must not bring a dead player back to 1 life.</summary>
    public static (uint Life, uint Mana)? Instant(Use r, uint life, uint mana, uint maxLife, uint lifeCap, int manaCap) =>
        life == 0 ? null
            : (ComputeInstantLife(life, r.InstantLife, r.RemovesLife, maxLife, lifeCap),
               ComputeInstantMana(mana, r.InstantMana, r.RemovesMana, manaCap));

    /// <summary>Low life is half of maximum life or less (Path of Building Data.lua LowPoolThreshold 0.5).</summary>
    public static bool LowLife(uint life, uint maxLife) => life * 2 <= maxLife;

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

    public static Func<int, int, int, int, double, double, double, double>? AmountFormula;
    public static Func<double, int, double, double, int, int, double, double>? SecondsFormula;

    public static Use For(Flasks.Flask type, Item flask, IReadOnlyDictionary<uint, int> local, Func<uint, int> character,
        uint life, uint maxLife, int playerLevel, double finalMultiplier, double lifeAmountMultiplier)
    {
        int L(uint name) => local.GetValueOrDefault(name);
        bool lowLife = LowLife(life, maxLife);
        double quality = 1 + flask.Quality / 100.0;
        double lowLifeMore = ComputeLowLifeMore(lowLife, L(Stat.LocalFlaskAmountToRecoverPlusPctWhenOnLowLife));
        int baseInstant = Math.Min(100, L(Stat.LocalFlaskRecoveryAmountPctToRecoverInstantly)
            + (L(Stat.LocalFlaskRecoversInstantly) > 0 ? 100 : 0)
            + (lowLife && L(Stat.LocalFlaskRecoverInstantlyWhenOnLowLife) > 0 ? 100 : 0));
        int lifeInstant = Math.Min(100, baseInstant
            + (type.LifePerUse > 0 && lowLife && character(Stat.LifeFlaskRecoveryIsInstantWhileOnLowLife) > 0 ? 100 : 0));
        int manaInstant = Math.Min(100, baseInstant
            + (type.ManaPerUse > 0 && character(Stat.ManaFlaskRecoveryIsInstantWhileOnLowMana) > 0 ? 100 : 0));
        double durationInc = PanelStats.FlaskDurationIncrease(character, playerLevel);
        double effect = FlaskEffectScaling.Multiplier(character, playerLevel, L(Stat.LocalFlaskEffectPlusPct), finalMultiplier: finalMultiplier);
        // The low-life more multiplier is not scaled by flask effect (Path of Building CalcPerform: "More life recovery
        // while on low life is not affected by flask effect (verified ingame)"): × (effect + more − 1), not × more × effect.
        double Amount(int baseAmount, uint localSpecific, uint characterSpecific, int extraCharacterPct = 0)
        {
            int localInc = L(Stat.LocalFlaskAmountToRecoverPlusPct) + L(localSpecific);
            int charInc = character(characterSpecific) + character(Stat.FlaskLifeAndManaToRecoverPlusPct) + extraCharacterPct;
            double code = baseAmount * quality * (100 + localInc) / 100.0 * (100 + charInc) / 100.0 * (effect + lowLifeMore - 1);
            return AmountFormula is { } f ? f(baseAmount, flask.Quality, localInc, charInc, effect, lowLifeMore, code) : code;
        }
        double life0 = Amount(type.LifePerUse, Stat.LocalFlaskLifeToRecoverPlusPct, Stat.FlaskLifeToRecoverPlusPct,
            lowLife ? character(Stat.LifeRecoveryPlusPctFromFlasksWhileOnLowLife) : 0)
            * lifeAmountMultiplier
            * Math.Max(0, 100 + character(Stat.PathfinderFlaskLifeToRecoverPlusPctFinal)) / 100.0;
        double mana0 = Amount(type.ManaPerUse, Stat.LocalFlaskManaToRecoverPlusPct, Stat.FlaskManaToRecoverPlusPct);
        double commonRate = ComputeCommonRate(L(Stat.LocalFlaskRecoverySpeedPlusPct), character(Stat.FlaskRecoverySpeedPlusPct));
        // Pinned PoB CalcPerform calculates each resource independently: generic rate × that pool's rate.
        // A hybrid's faster Mana recovery must not accelerate its Life recovery or shorten its remaining Life effect.
        int localDur = L(Stat.LocalFlaskDurationPlusPct);
        double Seconds(uint typedRate, int instantPct)
        {
            int typed = character(typedRate);
            double code = instantPct >= 100 ? 0
                : type.Seconds * (100.0 + localDur) / 100.0 * (100.0 + durationInc) / 100.0
                    / Math.Max(0.01, commonRate * (100.0 + typed) / 100.0);
            return SecondsFormula is { } f ? f(type.Seconds, localDur, durationInc, commonRate, typed, instantPct, code) : code;
        }
        double lifeSeconds = type.LifePerUse > 0 ? Seconds(Stat.FlaskLifeRecoveryRatePlusPct, lifeInstant) : 0;
        double manaSeconds = type.ManaPerUse > 0 ? Seconds(Stat.FlaskManaRecoveryRatePlusPct, manaInstant) : 0;
        double seconds = Math.Max(lifeSeconds, manaSeconds);
        // Increased flask effect duration recovers for longer at the same rate: more in all (not for the instant part).
        double lifeOverTime = ComputeOverTime(life0, lifeInstant, durationInc), manaOverTime = ComputeOverTime(mana0, manaInstant, durationInc);
        double instantLife = ComputeInstantPortion(life0, lifeInstant), instantMana = ComputeInstantPortion(mana0, manaInstant);
        double lifeTotal = lifeOverTime + instantLife, manaTotal = manaOverTime + instantMana;
        bool manaAtEnd = L(Stat.LocalFlaskManaRecoveryOccursInstantlyAtEndOfFlaskEffect) > 0 && manaSeconds > 0;
        return new Use(
            Life: lifeOverTime, Mana: manaAtEnd ? 0 : manaOverTime, Seconds: seconds,
            InstantLife: instantLife, InstantMana: instantMana,
            RemovesLife: ComputeCrossPoolRemoval(manaTotal, L(Stat.LocalFlaskRemovesPctOfManaRecoveryFromLifeOnUse)),
            RemovesMana: ComputeCrossPoolRemoval(lifeTotal, L(Stat.LocalFlaskRemovesPctOfLifeRecoveryFromManaOnUse)),
            ManaAtEnd: manaAtEnd ? manaOverTime : 0,
            LifeStaysAtFull: character(Stat.LifeFlaskEffectsAreNotRemovedAtFullLife) > 0,
            ManaStaysAtFull: L(Stat.LocalFlaskEffectNotRemovedAtFullMana) > 0 || character(Stat.ManaFlaskEffectsAreNotRemovedAtFullMana) > 0,
            // "Recover an additional #% of Flask's Life Recovery Amount over 10 seconds if used while not on Full Life".
            ExtraLife: ComputeExtraLife(life, maxLife, lifeTotal, L(Stat.LocalFlaskAdditionalXPctLifeRecoveryPerSecondOver10SecondsIfNotOnFullLife)),
            // "Effect does not Queue": Enduring, and the character's "Life / Mana Flask Effects are not removed when … is
            // Filled / … do not Queue" on that kind of flask.
            NoQueue: L(Stat.LocalFlaskEffectNotRemovedAtFullMana) > 0
                || type.LifePerUse > 0 && character(Stat.LifeFlaskEffectsAreNotRemovedAtFullLife) > 0
                || type.ManaPerUse > 0 && character(Stat.ManaFlaskEffectsAreNotRemovedAtFullMana) > 0,
            LifeSeconds: lifeSeconds, ManaSeconds: manaSeconds);
    }
}

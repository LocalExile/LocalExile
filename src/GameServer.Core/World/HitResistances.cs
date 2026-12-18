namespace GameServer.Core.World;

/// <summary>
/// The resistance one type of a player's outgoing hit faces, once the hit's critical-strike elemental rules are
/// applied (Path of Building's CalcOffence.lua, pinned 16de4b8: <c>useThisResist</c> at 494..509 with the hit's
/// effMult branch at 3581..3594). The critical strike is the hit's own already-rolled boolean, decided before
/// mitigation: an elemental hit that critically strikes with <c>critical_strikes_ignore_elemental_resistances</c>
/// (Stats row 3625, key 3626) mitigates with an effective resistance of zero, so even a negative resistance no
/// longer amplifies the hit, and it overrides penetration; <c>attack_critical_strikes_ignore_elemental_resistances</c>
/// (row 12971, key 12972) is the attack-only form. A non-critical elemental hit keeps its capped resistance, and
/// <c>non_critical_strikes_penetrate_elemental_resistances_%</c> (row 3884, key 3885, Inevitable Judgement's 10)
/// stacks with the hit's general penetration (a target's <see cref="DamageModel.ResistanceValue.Penetration"/>,
/// such as the unconditional pen stats) and the pass subtracts the sum after the cap, as PoB's <c>resist − pen</c>
/// without another floor. <c>cannot_penetrate_or_ignore_elemental_resistances</c> (row 12051, key 12052) suppresses
/// both the ignore and every elemental penetration (PoB's <c>CannotElePenIgnore</c>). Physical and chaos are not
/// elemental; chaos can have its own explicit ignore or penetration, independently of that prohibition. A DoT is not a strike: it
/// can neither critically strike nor penetrate. A target's own "resistance cannot be penetrated" is a penetration
/// guard only; nothing here treats it as ignore protection.
///
/// Inevitable Judgement (AscendancyInquisitor8, graph node 48214) grants the generic critical ignore (row 3625,
/// key 3626) and the 10% non-critical penetration (row 3884, key 3885); ModParser.lua 2909/2910/3581: the ignore
/// flag carries the CriticalStrike condition (the attack-only one also SkillType Attack), the penetration a
/// negated CriticalStrike.
/// </summary>
public static class HitResistances
{
    public enum ResistanceSelection { Default, Lowest, Highest }

    /// <summary>The hit's resistance stats as a stats dictionary holds them: 1 for the flags, a percentage for the
    /// penetration. <see cref="Mods.UnconditionalIgnoreElemental"/> is an explicit hit fact for sources that ignore
    /// elemental resistance without requiring a critical strike; it is kept separate from the critical flags.</summary>
    public readonly record struct Mods(int CriticalIgnoreElemental, int AttackCriticalIgnoreElemental,
        int NonCriticalPenetration, int CannotPenetrateOrIgnore, bool UnconditionalIgnoreElemental = false,
        bool IgnoreFire = false, bool IgnoreChaos = false, int IgnorePhysicalReductionChance = 0,
        bool IgnoreLightning = false, bool IgnorePhysicalReduction = false)
    {
        public int TincturedWeaponIgnorePhysicalReductionChance { get; init; }
        public bool IgnoreCold { get; init; }
        public bool InvertChaosOnAttack { get; init; }
        public ResistanceSelection ChaosSelection { get; init; }
        public bool ElementalUsesLowestResistance { get; init; }
        public bool PreventsFirePenetration { get; init; }
        public bool PreventsColdPenetration { get; init; }
        public bool PreventsLightningPenetration { get; init; }

        /// <summary>Additional elemental resistance penetration applied only to a critical strike.</summary>
        public int CriticalPenetration { get; init; }

        /// <summary>The four source stats by name, through the caller's name → key lookup (the client's stat key is the
        /// Stats.dat row + 1). A stat the source does not carry reads 0.</summary>
        public static Mods From(IReadOnlyDictionary<uint, int> stats, Func<string, uint?> key) => new(
            Get(stats, key("critical_strikes_ignore_elemental_resistances")),
            Get(stats, key("attack_critical_strikes_ignore_elemental_resistances")),
            Get(stats, key("non_critical_strikes_penetrate_elemental_resistances_%")),
            Get(stats, key("cannot_penetrate_or_ignore_elemental_resistances")),
            UnconditionalIgnoreElemental: false);

        private static int Get(IReadOnlyDictionary<uint, int> stats, uint? key) => key is uint k ? stats.GetValueOrDefault(k) : 0;
    }

    /// <summary>The already-decided facts the resistance needs: whether the hit critically strikes, whether it is
    /// an attack (rather than a spell), and whether it is a damage-over-time tick (a hit pass is never one; the
    /// default covers that case for the callers that only build strikes).</summary>
    public readonly record struct Strike(bool Critical, bool Attack, bool OverTime = false);

    /// <summary>Whether the hit's ignore flags apply: an explicit unconditional elemental hit, a critical strike
    /// with the generic stat, or an attack with the attack-only one. A damage-over-time tick can meet none.</summary>
    private static bool Ignored(DamageType type, in Strike strike, in Mods mods) => !strike.OverTime &&
        (type == DamageType.Chaos && mods.IgnoreChaos || DamageTypes.IsElemental(type) &&
            (type == DamageType.Fire && mods.IgnoreFire || type == DamageType.Lightning && mods.IgnoreLightning
                || type == DamageType.Cold && mods.IgnoreCold
                || mods.UnconditionalIgnoreElemental
                || strike.Critical && (mods.CriticalIgnoreElemental != 0 ||
                    (strike.Attack && mods.AttackCriticalIgnoreElemental != 0))));

    public static bool Ignores(DamageType type, in Strike strike, in Mods mods) =>
        (!DamageTypes.IsElemental(type) || mods.CannotPenetrateOrIgnore == 0) && Ignored(type, strike, mods);

    static readonly string[] FinalValueInputs = ["capped", "invert", "penetration"];
    static readonly string[] EffectivePenInputs = ["base_pen", "crit_pen", "non_crit_pen", "is_crit", "cannot_pen"];

    /// <summary>
    /// The resistance one type of the hit mitigates with, resolved for the pass that applies cap-then-pen
    /// (<see cref="DamageModel.Mitigate(DamagePacket, Func{DamageType, DamageModel.ResistanceValue})"/>: the value
    /// is capped and the penetration subtracted once, no second clamp). The ignore returns a zero resistance with
    /// no penetration — the effective resistance is zero, negative included, and nothing is left to penetrate.
    /// The suppressor zeroes the penetration (the target's and the conditional one) and keeps the plain capped
    /// value. Otherwise the critical or non-critical hit's conditional penetration stacks with its general penetration.
    /// Physical, unignored chaos and damage-over-time parts pass the target through untouched.
    /// </summary>
    public static double FinalValue(DamageType type, DamageModel.ResistanceValue target,
        in Strike strike, in Mods mods, bool invertElemental = false)
    {
        var effective = Effective(type, target, strike, mods);
        double resistance = DamageModel.Capped(effective.Value, effective.Maximum);
        bool inverted = !strike.OverTime && (invertElemental && DamageTypes.IsElemental(type)
                || type == DamageType.Chaos && strike.Attack && mods.InvertChaosOnAttack)
            && !(mods.CannotPenetrateOrIgnore == 0 && Ignored(type, strike, mods));
        double code = (inverted ? -resistance : resistance) - effective.Penetration;
        return !CoreQuantities.HasOverrides ? code
            : CoreQuantities.OfDouble("hit_resistance_final_value", code, FinalValueInputs, [resistance, inverted ? 1 : 0, effective.Penetration]);
    }

    public static DamageModel.ResistanceValue Effective(DamageType type, DamageModel.ResistanceValue target,
        in Strike strike, in Mods mods)
    {
        if (strike.OverTime) return target;
        bool elemental = DamageTypes.IsElemental(type);
        if (elemental && mods.CannotPenetrateOrIgnore != 0) return target with { Penetration = 0 };
        if (Ignored(type, strike, mods)) return new(0);
        if (!elemental) return target;
        if (Prevents(type, mods)) return target with { Penetration = 0 };
        int pen = target.Penetration + StrikePenetration(strike, mods);
        if (CoreQuantities.HasOverrides)
            pen = (int)Math.Clamp(CoreQuantities.Of("hit_resistance_effective_pen", pen, EffectivePenInputs,
                [target.Penetration, mods.CriticalPenetration, mods.NonCriticalPenetration, strike.Critical ? 1 : 0, mods.CannotPenetrateOrIgnore]), int.MinValue, int.MaxValue);
        return target with { Penetration = pen };
    }

    /// <summary>What the rules did to one type, for the hit's log line: "fire 40 ignored", "cold 30→20 (pen 10)",
    /// or "fire 40 (cannot penetrate or ignore)" when the suppressor held a rule back; null when the type mitigated
    /// plainly (a rule that would not have changed the resistance names nothing).</summary>
    public static string? Describe(DamageType type, DamageModel.ResistanceValue target, in Strike strike, in Mods mods)
    {
        if (strike.OverTime) return null;
        int capped = DamageModel.Capped(target.Value, target.Maximum);
        if (DamageTypes.IsElemental(type) && mods.CannotPenetrateOrIgnore != 0)
        {
            bool ignored = Ignored(type, strike, mods), held = StrikePenetration(strike, mods) != 0;
            return ignored || held ? $"{NameOf(type)} {capped} (cannot penetrate or ignore)" : null;
        }
        if (Ignored(type, strike, mods)) return $"{NameOf(type)} {capped} ignored";
        if (!DamageTypes.IsElemental(type)) return null;
        if (Prevents(type, mods))
        {
            bool held = target.Penetration != 0 || StrikePenetration(strike, mods) != 0;
            return held ? $"{NameOf(type)} {capped} (cannot be penetrated)" : null;
        }
        int pen = target.Penetration + StrikePenetration(strike, mods);
        return pen != 0 ? $"{NameOf(type)} {capped}→{capped - pen} (pen {pen})" : null;
    }

    static bool Prevents(DamageType type, in Mods mods) => type switch
    {
        DamageType.Fire => mods.PreventsFirePenetration,
        DamageType.Cold => mods.PreventsColdPenetration,
        DamageType.Lightning => mods.PreventsLightningPenetration,
        _ => false,
    };

    static string NameOf(DamageType type) => type switch
    {
        DamageType.Physical => "physical", DamageType.Fire => "fire", DamageType.Cold => "cold",
        DamageType.Lightning => "lightning", DamageType.Chaos => "chaos",
        _ => DamageTypes.Name(type).ToLowerInvariant(),
    };

    static int StrikePenetration(in Strike strike, in Mods mods) =>
        strike.Critical ? mods.CriticalPenetration : mods.NonCriticalPenetration;
}

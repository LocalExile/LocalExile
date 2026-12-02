

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

/// <summary>Native spell actions apply cast speed to the base milliseconds themselves. Only server waits and
/// displayed casts per second use the adjusted duration.</summary>
public readonly record struct SpellCastTiming(int BaseMilliseconds, int? DurationMilliseconds, int HundredTimesCastsPerSecond,
    double? DurationSeconds)
{
    static readonly ConditionalWeakTable<SkillCatalog, ConcurrentDictionary<int, bool>> UnmodifiedCastTime = new();

    /// <summary>Whether <paramref name="effect"/> carries <c>spell_cast_time_cannot_be_modified</c> (Dash, Temporal Rift).</summary>
    public static bool IsCastTimeUnmodified(SkillCatalog skills, int effect) =>
        effect >= 0 && UnmodifiedCastTime.GetOrCreateValue(skills).GetOrAdd(effect, row =>
        {
            foreach (var (stat, value) in skills.EffectStats(row, 1))
                if (stat == Stat.SpellCastTimeCannotBeModified && value != 0)
                    return true;
            return false;
        });

    public void ApplyTo(IDictionary<uint, int> stats, StatCatalog catalog)
    {
        foreach (var (name, value) in new[]
        {
            (Stat.BaseSpellCastTimeMs, BaseMilliseconds),
            (Stat.VirtualBaseSpellCastTimeMs, BaseMilliseconds),
            (Stat.HundredTimesCastsPerSecond, HundredTimesCastsPerSecond),
        })
            if (name is var key) stats[key] = value;
    }

    public static SpellCastTiming? ForSkill(SkillCatalog skills, int effect, int increasedCastSpeed, bool unmodified = false) =>
        skills.IsSpell(effect) && !skills.IsAttack(effect)
            ? Calculate(skills.CastMs(effect), increasedCastSpeed, skills.IsInstant(effect),
                unmodified || IsCastTimeUnmodified(skills, effect)) : null;

    static readonly string[] AdjustedMsInputs = ["base_ms", "cast_speed"], DurationMsInputs = ["adjusted"], HundredCpsInputs = ["duration_ms"];
    static int _formulaVersion = -1;
    static Formula? _adjustedMsFormula, _durationMsFormula, _hundredCpsFormula;

    static void RefreshFormulas()
    {
        int version = Quantities.Version;
        if (version == _formulaVersion) return;
        _adjustedMsFormula = Quantities.For("spell_cast_adjusted_ms", AdjustedMsInputs);
        _durationMsFormula = Quantities.For("spell_cast_duration_ms", DurationMsInputs);
        _hundredCpsFormula = Quantities.For("spell_cast_hundred_cps", HundredCpsInputs, inDoubles: true);
        _formulaVersion = version;
    }

    public static decimal ComputeAdjustedMs(int baseMilliseconds, int increasedCastSpeed)
    {
        RefreshFormulas();
        decimal code = baseMilliseconds * 100m / (100L + increasedCastSpeed);
        return _adjustedMsFormula is { } f ? Quantities.Run(f, code, [baseMilliseconds, increasedCastSpeed]) : code;
    }

    public static int ComputeDurationMs(decimal adjusted)
    {
        RefreshFormulas();
        int code = Math.Max(1, (int)decimal.Round(adjusted));
        return _durationMsFormula is { } f ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [adjusted]), MidpointRounding.AwayFromZero), 1, int.MaxValue) : code;
    }

    public static int ComputeHundredCps(int duration)
    {
        RefreshFormulas();
        int code = (int)Math.Round(100_000.0 / duration);
        return _hundredCpsFormula is { } f ? (int)Math.Clamp(Math.Round(Quantities.RunDouble(f, code, [duration])), int.MinValue, int.MaxValue) : code;
    }

    public static SpellCastTiming Calculate(int baseMilliseconds, int increasedCastSpeed, bool instant = false,
        bool unmodified = false)
    {
        if (instant || baseMilliseconds == 0) return new(baseMilliseconds, 0, 0, 0);
        if (unmodified) increasedCastSpeed = 0;
        long factor = 100L + increasedCastSpeed;
        if (baseMilliseconds < 0 || factor <= 0) return new(baseMilliseconds, null, 0, null);
        decimal adjusted = ComputeAdjustedMs(baseMilliseconds, increasedCastSpeed);
        // Numeric bounds for the existing integer-ms server timers, not an official cast-speed cap.
        if (adjusted > int.MaxValue) return new(baseMilliseconds, null, 0, null);
        int duration = ComputeDurationMs(adjusted);
        return new(baseMilliseconds, duration, ComputeHundredCps(duration), (double)adjusted / 1000);
    }
}

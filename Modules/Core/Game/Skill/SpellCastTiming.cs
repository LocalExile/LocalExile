

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

/// <summary>Native spell actions apply cast speed to the base milliseconds themselves. Only server waits and
/// displayed casts per second use the adjusted duration.</summary>
public readonly record struct SpellCastTiming(int BaseMilliseconds, int? DurationMilliseconds, int HundredTimesCastsPerSecond,
    double? DurationSeconds)
{
    static readonly ConditionalWeakTable<SkillCatalog, ConcurrentDictionary<int, bool>> UnmodifiedCastTime = new();
    static readonly string[] AdjustedInputs = ["base_ms", "cast_speed"],
        DurationInputs = ["adjusted"],
        HundredCpsInputs = ["duration_ms"];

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

    internal void ApplyTo(Game.SkillStatMap stats, StatCatalog catalog)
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

    public static SpellCastTiming Calculate(int baseMilliseconds, int increasedCastSpeed, bool instant = false,
        bool unmodified = false)
    {
        if (instant || baseMilliseconds == 0) return new(baseMilliseconds, 0, 0, 0);
        if (unmodified) increasedCastSpeed = 0;
        long factor = 100L + increasedCastSpeed;
        if (baseMilliseconds < 0 || factor <= 0) return new(baseMilliseconds, null, 0, null);
        decimal adjusted = baseMilliseconds * 100m / factor;
        if (Quantities.HasOverrides)
            adjusted = Quantities.Of("spell_cast_adjusted_ms", adjusted, AdjustedInputs, [baseMilliseconds, increasedCastSpeed]);
        // Numeric bounds for the existing integer-ms server timers, not an official cast-speed cap.
        if (adjusted > int.MaxValue) return new(baseMilliseconds, null, 0, null);
        int duration = Math.Max(1, (int)decimal.Round(adjusted));
        if (Quantities.HasOverrides)
            duration = (int)Math.Clamp(Quantities.Of("spell_cast_duration_ms", duration, DurationInputs, [adjusted]), 1, int.MaxValue);
        int cps = (int)Math.Round(100_000.0 / duration);
        if (Quantities.HasOverrides)
            cps = (int)Math.Clamp(Quantities.OfDouble("spell_cast_hundred_cps", cps, HundredCpsInputs, [duration]), 0, int.MaxValue);
        return new(baseMilliseconds, duration, cps, (double)adjusted / 1000);
    }
}

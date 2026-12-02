/// <summary>Unconditional impale inputs, kept separate from final panel aliases and target mitigation.</summary>
public static class ImpaleStats
{
    public static bool IsDisplay(uint stat) => stat is Stat.VirtualTotalMainHandImpaleOnHitPctChance
        or Stat.VirtualTotalOffHandImpaleOnHitPctChance or Stat.VirtualTotalSpellImpaleOnHitPctChance;

    public readonly record struct Settings(int Chance, int EffectPercent = 0,
        int Hits = ImpaleState.DefaultHitsPerStack, double Duration = ImpaleState.DefaultBaseDuration)
    {
        public int Applications { get; init; } = 1;
        public double ReapplicationDelay { get; init; }
    }

    public static Settings From(IReadOnlyDictionary<uint, int> character, StatCatalog catalog, bool attack,
        IReadOnlyDictionary<uint, int>? own = null, IReadOnlyDictionary<uint, int>? weaponLocal = null,
        bool critical = false) => From(character, catalog, attack, own, weaponLocal, critical, additionalAttackChance: 0);

    public static Settings From(IReadOnlyDictionary<uint, int> character, StatCatalog catalog, bool attack,
        IReadOnlyDictionary<uint, int>? own, IReadOnlyDictionary<uint, int>? weaponLocal, bool critical, long additionalAttackChance) =>
        FromDamageKind(character, own, weaponLocal, attack, spell: !attack, critical, additionalAttackChance);

    public static Settings FromSecondaryHit(IReadOnlyDictionary<uint, int> character, IReadOnlyDictionary<uint, int> own) =>
        FromDamageKind(character, own, null, attack: false, spell: false, critical: false, additionalAttackChance: 0);

    public static Func<long, int, int>? ChanceFormula;
    public static Func<int, long, int, int>? HitsFormula;
    public static Func<double, long, double, double>? DurationFormula;
    public static Func<int, int, int, int>? ReflectedTotalFormula;

    public static int ComputeChance(long rawChance)
    {
        int code = (int)Math.Clamp(rawChance, 0, 100);
        return ChanceFormula is { } f ? f(rawChance, code) : code;
    }

    public static int ComputeHits(int baseHits, long extraHits)
    {
        int code = (int)Math.Clamp(baseHits + extraHits, 0, int.MaxValue);
        return HitsFormula is { } f ? f(baseHits, extraHits, code) : code;
    }

    public static double ComputeDuration(double baseDuration, long incPct)
    {
        double code = baseDuration * Math.Max(0, 1 + incPct / 100.0);
        return DurationFormula is { } f ? f(baseDuration, incPct, code) : code;
    }

    static Settings FromDamageKind(IReadOnlyDictionary<uint, int> character, IReadOnlyDictionary<uint, int>? own,
        IReadOnlyDictionary<uint, int>? weaponLocal, bool attack, bool spell, bool critical, long additionalAttackChance)
    {
        long Get(uint key) => (long)character.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        long chance = Get(Stat.ImpaleOnHitPctChance);
        if (attack)
            chance += Get(Stat.AttacksImpaleOnHitPctChance) + (weaponLocal?.GetValueOrDefault(Stat.LocalAttacksImpaleOnHitPctChance) ?? 0)
                + additionalAttackChance;
        if (spell)
            chance += Get(Stat.SpellsImpaleOnHitPctChance) + (critical ? Get(Stat.SpellImpaleOnCritPctChance) : 0);
        long effect = Get(Stat.ImpaleDebuffEffectPlusPct) + (spell ? Get(Stat.ImpaleEffectPlusPctForImpalesInfictedBySpells) : 0);
        return new(ComputeChance(chance), (int)Math.Clamp(effect, int.MinValue, int.MaxValue),
            ComputeHits(ImpaleState.HitsPerStack, Get(Stat.ImpaledDebuffNumberOfReflectedHits)),
            ComputeDuration(ImpaleState.BaseDuration, Get(Stat.ImpaledDebuffDurationPlusPct)));
    }

    public static int AddReflected(int direct, int reflected)
    {
        int code = (int)Math.Clamp((long)direct + reflected, 0, int.MaxValue);
        return ReflectedTotalFormula is { } f ? f(direct, reflected, code) : code;
    }
}

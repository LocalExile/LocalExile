/// <summary>Unconditional impale inputs, kept separate from final panel aliases and target mitigation.</summary>
public static class ImpaleStats
{
    public static bool IsDisplay(uint stat) => stat is Stat.VirtualTotalMainHandImpaleOnHitPctChance
        or Stat.VirtualTotalOffHandImpaleOnHitPctChance or Stat.VirtualTotalSpellImpaleOnHitPctChance;

    public readonly record struct Settings(int Chance, int EffectPercent = 0,
        int Hits = ImpaleState.HitsPerStack, double Duration = ImpaleState.BaseDuration)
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

    static readonly string[] ChanceInputs = ["raw_chance"];
    static readonly string[] HitsInputs = ["base_hits", "extra_hits"];
    static readonly string[] DurationInputs = ["base_dur", "inc_pct"];
    static readonly string[] ReflectedInputs = ["direct", "reflected"];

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
        long extraHits = Get(Stat.ImpaledDebuffNumberOfReflectedHits);
        long durPct = Get(Stat.ImpaledDebuffDurationPlusPct);
        int chanceCapped = (int)Math.Clamp(chance, 0, 100);
        bool hasOverrides = Quantities.HasOverrides;
        int baseHits = !hasOverrides ? ImpaleState.HitsPerStack : (int)Math.Clamp(Quantities.Constant("impale_hits_per_stack", ImpaleState.HitsPerStack), 0, int.MaxValue);
        double baseDur = !hasOverrides ? ImpaleState.BaseDuration : Quantities.Constant("impale_duration_seconds", ImpaleState.BaseDuration);
        int hitsTotal = (int)Math.Clamp(baseHits + extraHits, 0, int.MaxValue);
        double duration = baseDur * Math.Max(0, 1 + durPct / 100.0);
        if (hasOverrides)
        {
            chanceCapped = (int)Math.Clamp(Quantities.Of("impale_chance_capped", chanceCapped, ChanceInputs, [chance]), 0, 100);
            hitsTotal = (int)Math.Clamp(Quantities.Of("impale_hits_total", hitsTotal, HitsInputs, [baseHits, extraHits]), 0, int.MaxValue);
            duration = Quantities.OfDouble("impale_duration_scaled", duration, DurationInputs, [baseDur, durPct]);
        }
        return new(chanceCapped, (int)Math.Clamp(effect, int.MinValue, int.MaxValue), hitsTotal, duration);
    }

    public static int AddReflected(int direct, int reflected)
    {
        int code = (int)Math.Clamp((long)direct + reflected, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("impale_reflected_total", code, ReflectedInputs, [direct, reflected]), 0, int.MaxValue);
    }
}

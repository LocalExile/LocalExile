/// <summary>Modern Arcane Might grants. Consumes resolved spell INC/RED; does not produce spell modifiers.</summary>
public static class ArcaneMight
{
    public const uint Basic = Stat.AdditiveSpellDamageModifiersApplyToAttackDamage;
    public const uint Ratio = Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue;
    public const uint Fixed150 = Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue;
    public const uint Wand = Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValueWhileWieldingWand;
    public const uint Retaliation = Stat.AdditiveSpellDamageModifiersApplyToRetaliationAttackDamageAtPctValue;
    public const uint Skill = Stat.ActiveSkillAdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue;

    static readonly string[] s_arcaneMightRatioPctInputs = ["basic", "fixed150", "ratio", "skill", "wand", "wielding_wand", "retal", "retaliation"];
    static readonly string[] s_arcaneMightAttackIncreaseInputs = ["ratio", "spell_inc", "str_bonus", "include_iw", "strong_casting"];

    public static int RatioPercent(Func<uint, int> get, bool wieldingWand = false, bool retaliation = false)
    {
        int wand = wieldingWand ? get(Wand) : 0;
        int retal = retaliation ? get(Retaliation) : 0;
        int basic = get(Basic), fixed150 = get(Fixed150), r = get(Ratio), s = get(Skill);
        int ratio = Math.Max(basic != 0 ? 100 : 0, fixed150 != 0 ? 150 : 0);
        ratio = Math.Max(ratio, Math.Max(r, s));
        if (wieldingWand) ratio = Math.Max(ratio, wand);
        if (retaliation) ratio = Math.Max(ratio, retal);
        return !Quantities.HasOverrides ? ratio
            : (int)Math.Clamp(Math.Round(Quantities.OfDouble("arcane_might_ratio_pct", ratio, s_arcaneMightRatioPctInputs,
                [basic, fixed150, r, s, wand, wieldingWand ? 1 : 0, retal, retaliation ? 1 : 0])), int.MinValue, int.MaxValue);
    }

    public static double Increase(Func<uint, int> get, bool wieldingWand = false, bool retaliation = false) =>
        Increase(get, wieldingWand, retaliation, includeIronWill: true);

    public static double Increase(Func<uint, int> get, bool wieldingWand, bool retaliation, bool includeIronWill)
    {
        int ratio = RatioPercent(get, wieldingWand, retaliation);
        if (ratio == 0) return 0;
        // Choose the ratio before multiplying: reductions must use the strongest grant too.
        // Iron Will (StrongCasting): Strength's damage bonus is a Spell Damage increase, so Arcane Might transfers it
        // to eligible attacks unless Strength's inherent bonus already applies directly to that damage portion.
        int spell = get(Stat.SpellDamagePlusPct);
        int strongCasting = includeIronWill ? get(Stat.StrongCasting) : 0;
        double strBonus = includeIronWill && strongCasting != 0 ? DamageStats.StrengthDamageBonus(get) : 0;
        double code = (spell + strBonus) * (ratio / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("arcane_might_attack_increase", code, s_arcaneMightAttackIncreaseInputs,
                [ratio, spell, strBonus, includeIronWill ? 1 : 0, strongCasting]);
    }

    public static double Increase(IReadOnlyDictionary<uint, int>? stats, bool wieldingWand = false, bool retaliation = false) =>
        Increase(stats, wieldingWand, retaliation, includeIronWill: true);

    public static double Increase(IReadOnlyDictionary<uint, int>? stats, bool wieldingWand, bool retaliation, bool includeIronWill) =>
        Increase(name => stats?.GetValueOrDefault(name) ?? 0, wieldingWand, retaliation, includeIronWill);

    public static bool IsGrant(uint key) => key is Stat.AdditiveSpellDamageModifiersApplyToAttackDamage
        or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue
        or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAtPctValueWhileWieldingWand or Stat.AdditiveSpellDamageModifiersApplyToRetaliationAttackDamageAtPctValue
        or Stat.ActiveSkillAdditiveSpellDamageModifiersApplyToAttackDamageAtPctValue;

    // Only independent grants use this merge. A skill's own base + quality still adds in EffectStats.
    public static int Combine(uint key, int a, int b) => key switch
    {
        Stat.AdditiveSpellDamageModifiersApplyToAttackDamage or Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue
            => a != 0 || b != 0 ? 1 : 0,
        _ => IsGrant(key) ? Math.Max(a, b) : ActorScale.Add(key, a, b),
    };
}

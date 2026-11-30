using GameServer.Core.World;


public enum SkillHitKind { Unsupported, Attack, Spell, Secondary }

/// <summary>Routes the supported area hit by the catalog's actual skill types, never by a trial damage roll.
/// A spell without extracted hit damage has no supported hit here; auras, beams and other DoTs do not borrow a weapon.
/// <see cref="SpellBaseWith"/> adds the damage from held charges and Intelligence when the spell uses them.</summary>
public sealed record SkillHitPlan(SkillHitKind Kind, DamagePacket SpellBase,
    IReadOnlyList<(ChargeType Type, DamagePacket PerCharge)>? ChargeBase = null)
{
    (int Minimum, int Maximum) IcestormDamagePer10Intelligence { get; init; }
    public bool CanHit => Kind == SkillHitKind.Attack
        || (Kind is SkillHitKind.Spell or SkillHitKind.Secondary) && (!SpellBase.IsZero || IcestormDamagePer10Intelligence != default || SpendsCharges);

    /// <summary>The spell deals its damage per removable charge (Discharge): it spends them when used.</summary>
    public bool SpendsCharges => ChargeBase is { Count: > 0 };

    /// <summary>The spell's base hit with the relevant caster stats from <paramref name="get"/>.</summary>
    public DamagePacket SpellBaseWith(Func<uint, int> get)
    {
        var hit = SpellBase;
        var (minimum, maximum) = IcestormDamagePer10Intelligence;
        if (minimum != 0 || maximum != 0)
        {
            int tens = Math.Max(0, get(Stat.Intelligence)) / 10;
            hit = hit.Add(DamageType.Cold, new((double)minimum * tens, (double)maximum * tens));
        }
        if (ChargeBase is { } perCharge)
            foreach (var (type, range) in perCharge)
                if (get(Stat.Of($"current_removable_{Charges.Name(type)}_charges")) is int held and > 0) hit = hit.Add(range.Scale((double)held));
        return hit;
    }

    public static SkillHitPlan ForSkill(SkillCatalog skills, int effect, int level, int quality = 0)
    {
        var plan = Create(skills.IsAttack(effect), skills.IsSpell(effect), skills.HitDamage(effect, level, quality));
        if (plan.Kind == SkillHitKind.Spell && plan.SpellBase.IsZero && skills.EffectId(effect) == Game.IcestormEffect)
        {
            int min = 0, max = 0;
            foreach (var (key, value) in skills.EffectStats(effect, level, quality))
            {
                if (key == Stat.SpellMinimumBaseColdDamagePlusPer10Intelligence) min = value;
                if (key == Stat.SpellMaximumBaseColdDamagePlusPer10Intelligence) max = value;
            }
            return plan with { IcestormDamagePer10Intelligence = (min, max) };
        }
        if (!plan.CanHit && !skills.IsAttack(effect) && skills.SecondaryHitDamage(effect, level, quality) is { IsZero: false } secondary)
            return new(SkillHitKind.Secondary, secondary);
        // Only a spell without a base of its own can deal its damage per charge; the others skip the lookups.
        if (plan.Kind != SkillHitKind.Spell || !plan.SpellBase.IsZero) return plan;
        var perCharge = Charges.Types.Select(t => (Type: t, PerCharge: skills.HitDamagePerCharge(effect, level, t, quality)))
            .Where(c => !c.PerCharge.IsZero).ToList();
        return perCharge.Count > 0 ? plan with { ChargeBase = perCharge } : plan;
    }

    public static SkillHitPlan Create(bool attack, bool spell, DamagePacket spellBase) => attack
        ? new(SkillHitKind.Attack, DamagePacket.Empty)
        : spell ? new(SkillHitKind.Spell, spellBase) : new(SkillHitKind.Unsupported, DamagePacket.Empty);

    public DamagePacket BuildHit(Func<DamagePacket> attack, Func<DamagePacket, DamagePacket> spell) =>
        !CanHit ? DamagePacket.Empty : Kind == SkillHitKind.Attack ? attack() : spell(SpellBase);

    public int CriticalChance(int attackChance, Func<int> spellChance) =>
        !CanHit ? 0 : Kind == SkillHitKind.Attack ? attackChance : spellChance();
}

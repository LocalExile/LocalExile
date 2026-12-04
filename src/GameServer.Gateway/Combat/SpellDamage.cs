using GameServer.Core.World;

/// <summary>
/// A spell's hit before crits and the target's mitigation (Agents/docs/protocol/11-skills.md §9): per damage type, the
/// skill's spell_minimum/maximum_base_{type}_damage scaled by 1 + the summed increases that apply: damage_+%,
/// spell_damage_+%, elemental_damage_+% (fire, cold, lightning), the type's own {type}_damage_+%, and
/// projectile_damage_+% for projectile skills (base_is_projectile). The skill's stats include the player's (passives,
/// items, auras), so item mods count. Added spell damage uses damage effectiveness; Wrath and Zealotry supply
/// their more multipliers. Packet resolves conversion with visited-type history; Hit is its unconverted scalar view.
/// </summary>
public static class SpellDamage
{
    /// <summary>The summed minimum and maximum hit, unrounded (the tooltip averages these; a real hit rolls between them
    /// and drops the fraction, <see cref="Roll"/>); (0, 0) for a skill with no base spell damage.</summary>
    public static (double Min, double Max) Hit(Func<uint, int> get, double addedEffectiveness = 1)
    {
        var raw = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            string slug = type.ToString().ToLowerInvariant();
            raw = raw.Add(type, new(get(Stat.Of($"spell_minimum_base_{slug}_damage")), get(Stat.Of($"spell_maximum_base_{slug}_damage"))));
        }
        var packet = Packet(raw, get, addedEffectiveness);
        return (packet.MinTotal, packet.MaxTotal);
    }

    /// <summary>Resolve raw spell base/added damage with visited-type modifiers, retaining fractions for mitigation.</summary>
    public static GameServer.Core.World.DamagePacket Packet(GameServer.Core.World.DamagePacket hit, Func<uint, int> get,
        double addedEffectiveness = 1, GameServer.Core.World.DamageConversion? conversion = null) =>
        PlayerHitDamage.Resolve(DamageStats.RawAdded(hit, get, spell: true, addedEffectiveness), get,
            conversion ?? new(), spell: true, area: get(Stat.IsAreaDamage) != 0, projectile: get(Stat.BaseIsProjectile) != 0);

    /// <summary>
    /// An attack's hit scaled by the skill's resolved damage effectiveness in permyriad:
    /// Flicker Strike's "Deals 177.3% of base Attack Damage" at level 1 is 17730. The weapon's hit already
    /// holds the increases, which multiply the base the same way, so scaling the total is the same as scaling the base
    /// first. 0 leaves the hit alone (the default attack has no effectiveness) and so does 10000. A spell's own base
    /// damage is already final: its effectiveness only multiplies added damage in Packet/Hit.
    /// </summary>
    public static Func<int, double, double>? EffectivenessFactorFormula;
    public static Func<double, double, double, int, int>? DisplayPerUseFormula;
    public static Func<double, double, double, double, int, int>? DisplayPerSecondFormula;

    public static double ComputeEffectivenessFactor(int permyriad)
    {
        double code = permyriad is > 0 and not 10_000 ? permyriad / 10_000.0 : 1.0;
        return EffectivenessFactorFormula is { } f ? f(permyriad, code) : code;
    }

    public static int ComputeDisplayPerUse(double min, double max, double damageFactor)
    {
        double average = (min + max) / 2.0 * Math.Max(0, damageFactor);
        double value = 100 * average;
        int code = double.IsNaN(value) || value <= 0 ? 0 : (int)Math.Min(int.MaxValue, Math.Round(value));
        return DisplayPerUseFormula is { } f ? f(min, max, damageFactor, code) : code;
    }

    public static int ComputeDisplayPerSecond(double min, double max, double damageFactor, double usesPerSecond)
    {
        double average = (min + max) / 2.0 * Math.Max(0, damageFactor);
        double value = 100 * average * Math.Max(0, usesPerSecond);
        int code = double.IsNaN(value) || value <= 0 ? 0 : (int)Math.Min(int.MaxValue, Math.Round(value));
        return DisplayPerSecondFormula is { } f ? f(min, max, damageFactor, usesPerSecond, code) : code;
    }

    public static GameServer.Core.World.DamagePacket WithEffectiveness(GameServer.Core.World.DamagePacket hit, int permyriad)
    {
        double factor = ComputeEffectivenessFactor(permyriad);
        return factor != 1.0 ? hit.Scale(factor) : hit;
    }

    /// <summary>One hit: uniform between the minimum and the maximum, fraction dropped.</summary>
    public static int Roll((double Min, double Max) hit, Random rng) => (int)Math.Floor(hit.Min + rng.NextDouble() * (hit.Max - hit.Min));

    /// <summary>Damage per Use and DPS (both × 100), retaining packet fractions and the exact action rate.
    /// The optional factor weights critical hits; ranges remain the noncritical packet. Saturate native integers.</summary>
    public static (int PerUse, int PerSecond) Display((double Min, double Max) hit, double usesPerSecond,
        double damageFactor = 1) =>
        (ComputeDisplayPerUse(hit.Min, hit.Max, damageFactor),
         ComputeDisplayPerSecond(hit.Min, hit.Max, damageFactor, usesPerSecond));
}

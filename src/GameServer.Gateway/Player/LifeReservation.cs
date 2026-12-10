/// <summary>
/// The shared owner of reserved Life. Full maximum Life remains <see cref="CharacterStats.Pools.Life"/>; this class
/// derives the reservation from current equipment and active skills, and exposes the usable Life cap. Item reservation
/// (<c>life_reserved_by_stat_%</c>) is permanent while its item qualifies; life reservation efficiency applies only to
/// skill reservations, per skill before summation. Current Life is clamped by callers when sources change and is never
/// refilled when a reservation ends.
/// </summary>
public static class LifeReservation
{
    public const uint ItemPercentStat = Stat.LifeReservedByStatPct;
    public const uint EnergyShieldPerReservedStat = Stat.MaximumEnergyShieldPlusPer100LifeReserved;

    public readonly record struct Value(int Maximum, int ItemReserved, int SkillRequired, int Reserved, int Unreserved)
    {
        /// <summary>The unclamped amount demanded by current items and skills.</summary>
        public int Required => (int)Math.Min(int.MaxValue, (long)ItemReserved + SkillRequired);
    }

    static readonly string[] ItemAmountInputs = ["maximum", "item_pct"];
    static readonly string[] RequiredTotalInputs = ["item_reserved", "skill_required"];
    static readonly string[] UnreservedInputs = ["maximum", "item_reserved", "skill_required"];
    static readonly string[] SkillTotalInputs = ["aura_life", "additional"];
    static readonly string[] EsBonusInputs = ["reserved", "per_hundred"];
    static readonly string[] ClampedLifeInputs = ["current", "unreserved"];

    public static Value Of(CharacterStats.Pools pools, int itemPercent, IEnumerable<AuraCatalog.Aura> auras,
        int additionalSkillReserved = 0)
    {
        int maximum = (int)Math.Min(int.MaxValue, pools.Life);
        int itemReserved = (int)Math.Clamp(Math.Floor(maximum * (long)Math.Max(0, itemPercent) / 100.0),
            0, maximum);
        if (Quantities.HasOverrides)
            itemReserved = (int)Math.Clamp(Quantities.OfDouble("life_reservation_item_amount", itemReserved, ItemAmountInputs, [maximum, itemPercent]), 0, maximum);
        int skillRequired = RequiredSkillLife(pools, auras, additionalSkillReserved);
        int required = (int)Math.Min(int.MaxValue, (long)itemReserved + skillRequired);
        if (Quantities.HasOverrides)
            required = (int)Math.Clamp(Quantities.Of("life_res_required_total", required, RequiredTotalInputs, [itemReserved, skillRequired]), 0, int.MaxValue);
        int reserved = Math.Min(maximum, required);
        int unreserved = Math.Max(0, maximum - reserved);
        if (Quantities.HasOverrides)
            unreserved = (int)Math.Clamp(Quantities.Of("life_reservation_unreserved", unreserved, UnreservedInputs, [maximum, itemReserved, skillRequired]), 0, int.MaxValue);
        return new(maximum, itemReserved, skillRequired, reserved, unreserved);
    }

    public static Value FromInputs(int maximumLife, int itemPercent, int lifeReservationEfficiencyPct,
        IEnumerable<AuraCatalog.Aura> auras, int additionalSkillReserved = 0)
    {
        int maximum = Math.Max(0, maximumLife);
        int itemReserved = (int)Math.Clamp(Math.Floor(maximum * (long)Math.Max(0, itemPercent) / 100.0),
            0, maximum);
        if (Quantities.HasOverrides)
            itemReserved = (int)Math.Clamp(Quantities.OfDouble("life_reservation_item_amount", itemReserved, ItemAmountInputs, [maximum, itemPercent]), 0, maximum);
        var pools = new CharacterStats.Pools(1, (uint)maximum, 0, 0, 0,
            LifeReservationEfficiencyPct: lifeReservationEfficiencyPct);
        int skillRequired = RequiredSkillLife(pools, auras, additionalSkillReserved);
        int required = (int)Math.Min(int.MaxValue, (long)itemReserved + skillRequired);
        if (Quantities.HasOverrides)
            required = (int)Math.Clamp(Quantities.Of("life_res_required_total", required, RequiredTotalInputs, [itemReserved, skillRequired]), 0, int.MaxValue);
        int reserved = Math.Min(maximum, required);
        int unreserved = Math.Max(0, maximum - reserved);
        if (Quantities.HasOverrides)
            unreserved = (int)Math.Clamp(Quantities.Of("life_reservation_unreserved", unreserved, UnreservedInputs, [maximum, itemReserved, skillRequired]), 0, int.MaxValue);
        return new(maximum, itemReserved, skillRequired, reserved, unreserved);
    }

    /// <summary>Skill Life reservation, already transferred from Mana by Arrogance/Blood Magic and repriced by the
    /// current supports, reduced by Life reservation efficiency. The rounding matches the existing Mana owner: each
    /// flat amount and each skill's percent is independent before their sums.</summary>
    public static int RequiredSkillLife(CharacterStats.Pools pools, IEnumerable<AuraCatalog.Aura> auras,
        int additionalSkillReserved = 0)
    {
        int auraLife = AuraCatalog.RequiredLife(pools, auras);
        int code = (int)Math.Clamp((long)auraLife + additionalSkillReserved, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("life_res_skill_total", code, SkillTotalInputs, [auraLife, additionalSkillReserved]), 0, int.MaxValue);
    }

    public static int EnergyShield(int reserved, int perHundred)
    {
        int code = perHundred == 0 ? 0 : (int)Math.Clamp((long)(reserved / 100) * perHundred, int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("life_reservation_es_bonus", code, EsBonusInputs, [reserved, perHundred]), int.MinValue, int.MaxValue);
    }

    public static uint Clamp(uint current, Value value)
    {
        uint code = current == 0 ? 0 : Math.Min(current, (uint)Math.Max(0, value.Unreserved));
        return !Quantities.HasOverrides ? code : (uint)Math.Clamp(Quantities.Of("life_res_clamped_life", code, ClampedLifeInputs, [current, value.Unreserved]), 0, uint.MaxValue);
    }
}

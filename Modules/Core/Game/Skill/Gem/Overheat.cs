// Overheat Support (poedb): "Supported Skills consume all Fortification on use, dealing (6-8)% more Damage with
// Ailments per 3 Fortification consumed" (support_overheat_ailment_damage_+%_final_per_3_fortification_consumed).
// Fortification is consumed once per use, before its hit lands, and the more applies to the ailments of that use
// (including the projectiles a melee skill such as Molten Strike releases). It is stored per skill, so the next use
// without Fortification replaces it with no bonus.
public static partial class Game
{
    /// <summary>Consumes all Fortification for a supported skill's use and stores this use's more ailment damage: the
    /// support's per-3 value times the whole groups of three consumed (Fortification's 20-stack base maximum caps it at
    /// 36% at level 1 and 48% at level 3, the exceptional gem's top level). A skill without the support stores nothing.
    /// In the area's frame.</summary>
    public static void OverheatConsumeLocked(Player player, ushort skillId, Func<uint, int> skill, double now)
    {
        double more = ConsumeOverheatAilmentMore(player, skill, now);
        if (more == 1) player.SupportGems.OverheatMore.Remove(skillId);
        else player.SupportGems.OverheatMore[skillId] = more;
    }

    static double ConsumeOverheatAilmentMore(Player player, Func<uint, int> skill, double now)
    {
        int perThree = skill(Stat.SupportOverheatAilmentDamagePlusPctFinalPer3FortificationConsumed);
        if (perThree <= 0) return 1;
        int consumed = FortificationOf(player).ConsumeAll(now);
        return Math.Max(0, 1 + (double)perThree * (consumed / 3) / 100.0);
    }

    /// <summary>This skill's last use's Overheat more ailment damage (1 when it consumed fewer than three stacks).</summary>
    public static double OverheatAilmentMore(Player player, ushort skillId) =>
        player.SupportGems.OverheatMore.GetValueOrDefault(skillId, 1);

    // Kept for compiled mods: the three-parameter entry points before retained release inputs.
    public static MonsterIgnites.Settings WithOverheat(Player player, ushort skillId, MonsterIgnites.Settings settings) =>
        WithOverheat(player, skillId, settings, inputs: null);

    public static MonsterPoisons.Settings WithOverheat(Player player, ushort skillId, MonsterPoisons.Settings settings) =>
        WithOverheat(player, skillId, settings, inputs: null);

    public static MonsterIgnites.Settings WithOverheat(Player player, ushort skillId, MonsterIgnites.Settings settings,
        SupportedHitInputs? inputs = null)
    {
        double more = inputs?.ReleaseAilmentMore ?? OverheatAilmentMore(player, skillId);
        return more == 1 ? settings : settings.ScaleDamage(more);
    }

    public static MonsterPoisons.Settings WithOverheat(Player player, ushort skillId, MonsterPoisons.Settings settings,
        SupportedHitInputs? inputs = null)
    {
        double more = inputs?.ReleaseAilmentMore ?? OverheatAilmentMore(player, skillId);
        return more == 1 ? settings : settings.ScaleDamage(more);
    }

    static MonsterIgnites.Settings WithOverheat(double more, MonsterIgnites.Settings settings) =>
        more == 1 ? settings : settings.ScaleDamage(more);
    static MonsterPoisons.Settings WithOverheat(double more, MonsterPoisons.Settings settings) =>
        more == 1 ? settings : settings.ScaleDamage(more);
}

/// <summary>The Temple's rare rewards (IncursionRares): each Architect family's choices of an item class and the
/// EnhancedMod it is given. The server drops them on any droppable base of the class, and the crafter's catalogue lists
/// them on those bases, so both agree.</summary>
public static class IncursionItems
{
    /// <summary>One family: the room whose reward it is (null for none), the map stat that gives its boss drop chance
    /// (0 for none) and its choices.</summary>
    public sealed record Family(string? Room, uint BossChance, IReadOnlyList<(string Class, string Mod)> Choices);

    // [ESTIMATE] Mods declares the architect and affix but not the reward base or its weight.
    // Use compatible item classes, equal family weights, and the usual level weighting within a class.
    public static readonly IReadOnlyList<Family> Families =
    [
        new("BossFire", Stat.MapIncursionBossChanceToDropFireItemPct,
        [
            ("Gloves", "FireResistEnhancedModAilments"),
            ("Gloves", "ColdResistEnhancedModAilments__"),
            ("Gloves", "LightningResistEnhancedModAilments"),
        ]),
        new("BossLightning", Stat.MapIncursionBossChanceToDropLightningItemPct,
        [
            ("Ring", "IncreasedManaEnhancedModCost"),
            ("Amulet", "IncreasedManaEnhancedModRegen"),
        ]),
        new("BossMinion", Stat.MapIncursionBossChanceToDropMinionItemPct,
        [
            ("Wand", "MinionDamageOnWeaponEnhancedMod__"),
            ("Helmet", "LocalIncreaseSocketedMinionGemLevelEnhancedMod"),
        ]),
        new("Healing", Stat.MapIncursionBossChanceToDropHealingItemPct,
        [
            ("Body Armour", "IncreasedLifeEnhancedBodyMod___"),
            ("Amulet", "IncreasedLifeEnhancedMod"),
        ]),
        new("Trap", 0,
        [
            ("Boots", "MovementVelocityEnhancedModSpeed"),
            ("Boots", "MovementVelocityEnhancedModDodge_"),
            ("Boots", "MovementVelocityEnhancedModSpellDodge_"),
        ]),
        new("Poison", 0,
        [
            ("Wand", "SpellDamageOnWeaponEnhancedMod"),
            ("Staff", "SpellDamageOnTwoHandWeaponEnhancedMod"),
        ]),
        new(null, 0,
        [
            ("Ring", "AddedFireDamageEnhancedMod"),
            ("Ring", "AddedColdDamageEnhancedMod"),
            ("Ring", "AddedLightningDamageEnhancedMod"),
        ]),
    ];

    /// <summary>The EnhancedMod Ids the Temple drops on a base of this class (when the base is droppable).</summary>
    public static IEnumerable<string> ModsFor(string itemClass) =>
        Families.SelectMany(f => f.Choices).Where(c => c.Class == itemClass).Select(c => c.Mod);
}

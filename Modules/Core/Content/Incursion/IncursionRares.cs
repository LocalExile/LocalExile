using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Incursion;

/// <summary>EnhancedMod affixes have zero natural spawn weight. Force one on an eligible base, then use
/// the normal rare generator so its prefix/suffix counts and exclusions include the Temple mod.</summary>
static class IncursionRares
{
    // [ESTIMATE] Mods declares the architect and affix but not the reward base or its weight.
    // Use compatible item classes, equal family weights, and the usual level weighting within a class.
    sealed record Family(string? Room, uint BossChance, (string Class, string Mod)[] Choices);
    static readonly Family[] Families =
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
        new("Poison", 0, [("Wand", "SpellDamageOnWeaponEnhancedMod"), ("Staff", "SpellDamageOnTwoHandWeaponEnhancedMod")]),
        new(null, 0, [("Ring", "AddedFireDamageEnhancedMod"), ("Ring", "AddedColdDamageEnhancedMod"), ("Ring", "AddedLightningDamageEnhancedMod")]),
    ];

    public static void Architect(DropRoll roll, int level)
    {
        if (MapModsOf(roll.Player) is not { } mods) return;
        int count = mods.Get(Stat.MapIncursionArchitectsDropXIncursionRares);
        int chance = mods.Get(Stat.MapIncursionArchitectsDropIncursionRareChancePct);
        if (count <= 0 && chance <= 0) return;
        var rng = AreaRng(roll.Player);
        if (chance > 0 && rng.Next(100) < chance) count++;
        for (int i = 0; i < count; i++) Add(roll, level, Families[rng.Next(Families.Length)], rng);
    }

    public static void Omnitect(DropRoll roll, MapDevice.Run run)
    {
        var rng = AreaRng(roll.Player);
        foreach (var family in Families)
            if (family.BossChance != 0 && run.Mods.Get(family.BossChance) is int chance and > 0 && rng.Next(100) < chance)
                Add(roll, run.Area.Level, family, rng);
    }

    public static ItemDrops.Drop? Cache(ItemCatalog catalog, ItemRolls rolls, string kind, int level, Random rng)
    {
        var choices = Families.SelectMany(f => f.Choices).Where(c => kind switch
        {
            "Trinkets" => c.Class is "Ring" or "Amulet",
            "Weapon" => c.Class is "Wand" or "Staff",
            _ => c.Class is "Boots" or "Body Armour" or "Gloves" or "Helmet",
        }).ToArray();
        rng.Shuffle(choices);
        foreach (var (itemClass, id) in choices)
            if (Create(catalog, rolls, itemClass, id, level, rng) is { } rare && catalog.ByHash(rare.TypeHash) is { } type)
                return new(rare, type);
        return null;
    }

    // 3.10.0 added two or three rare items to the existing unique-or-magic slot.
    // Both the magic item and the rares carry the room architect's signature.
    public static IEnumerable<Item> Room(Player player, string kind, bool includeMagic, int level, Random rng)
    {
        var choices = Families.First(f => f.Room == kind).Choices;
        int rares = rng.Next(2, 4);
        for (int i = includeMagic ? 0 : 1; i <= rares; i++)
        {
            var (itemClass, id) = choices[rng.Next(choices.Length)];
            var rarity = i == 0 ? ItemRarity.Magic : ItemRarity.Rare;
            if (Create(ItemsFor(player), RollsFor(player), itemClass, id, level, rng, rarity) is { } item)
                yield return item;
        }
    }

    static void Add(DropRoll roll, int level, Family family, Random rng)
    {
        var (itemClass, id) = family.Choices[rng.Next(family.Choices.Length)];
        if (Create(ItemsFor(roll.Player), RollsFor(roll.Player), itemClass, id, level, rng) is { } rare)
            roll.Made.Add(rare);
    }

    static Item? Create(ItemCatalog items, ItemRolls rolls, string itemClass, string id, int level, Random rng,
        ItemRarity rarity = ItemRarity.Rare)
    {
        int itemLevel = Math.Min(100, level + 2);
        if (items.Mods.ById(id) is not { } mod || itemLevel < mod.Level || itemLevel > mod.MaxLevel) return null;
        var pool = items.All.Where(t => t.Class == itemClass && t.DropLevel <= level && ItemDrops.Droppable(t)).ToArray();
        if (pool.Length == 0) return null;
        var type = ItemDrops.PickLevelWeighted(pool, level, rng);
        var (sockets, links) = items.DropSockets(type, itemLevel, rng);
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)itemLevel };
        return rolls.Roll(item, rarity, rng, guaranteed: mod) with { Identified = false };
    }
}

using GameServer.Core.Protocol.Instance;

/// <summary>
/// Drops that come fractured (re/fracturing-mirror-mechanics.md "Fractured drops"): each eligible item a kill drops gets
/// one random explicit mod fractured (<see cref="ItemRolls.FractureDropped"/>) when
/// <list type="bullet">
/// <item>the monster has <c>dropped_items_are_fractured</c> (an Archnemesis reward mod: every item), or
/// <c>dropped_items_are_fractured_per_item_chance_%</c>;</item>
/// <item>the area has <c>map_weapon_and_shields_drop_fractured_%_chance</c> (weapons and shields only) or
/// <c>map_magic_items_chance_to_drop_with_fractured_mod_permillage</c> (magic items only), which only past-league mods
/// grant in 3.29.</item>
/// </list>
/// Each source rolls on its own; <c>map_disallow_fractured_item_drops</c> turns them all off. Content with its own
/// fractured rewards rolls in its module: Rogue Exiles, Deepwater charts (<c>map_dropped_items_are_fractured_chance_%</c>,
/// per cell), Expedition and the Genesis Tree.
/// </summary>
public static class FracturedDrops
{
    public static void Drops(DropRoll roll)
    {
        var effects = roll.Monster.ObjectId != 0 && roll.Player.Area.Monsters.TryGetValue(roll.Monster.ObjectId, out var monster)
            ? monster.Effects : null;
        bool every = effects is not null && effects[Stat.DroppedItemsAreFractured] > 0;
        int perItem = effects is null ? 0 : effects[Stat.DroppedItemsAreFracturedPerItemChancePct];
        var mods = Game.MapModsOf(roll.Player);
        int weapons = mods?.Get(Stat.MapWeaponAndShieldsDropFracturedPctChance) ?? 0;
        int magicPermille = mods?.Get(Stat.MapMagicItemsChanceToDropWithFracturedModPermillage) ?? 0;
        // Most kills have none of these: nothing more is done or allocated for them.
        if (!every && perItem <= 0 && weapons <= 0 && magicPermille <= 0 || mods?.Get(Stat.MapDisallowFracturedItemDrops) > 0)
            return;
        roll.Changes.Add(Fracture(every, perItem, weapons, magicPermille));
    }

    // A method of its own so that its closure is allocated only for the kills that can fracture.
    static Func<ItemDrops.Drop, Random, IEnumerable<ItemDrops.Drop>> Fracture(bool every, int perItem, int weapons, int magicPermille) =>
        (drop, rng) =>
        {
            bool fracture = every || Chance(perItem, rng)
                || weapons > 0 && (drop.Type.Tags.Contains("weapon") || drop.Type.Tags.Contains("shield")) && Chance(weapons, rng)
                || magicPermille > 0 && drop.Item.Rarity == ItemRarity.Magic && rng.Next(1000) < magicPermille;
            return [fracture && ItemRolls.FractureDropped(drop.Item, drop.Type, rng) is { } fractured ? drop with { Item = fractured } : drop];
        };

    static bool Chance(int percent, Random rng) => percent > 0 && (percent >= 100 || rng.Next(100) < percent);
}

using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public static Dictionary<string, int> EquipmentConditionValues(
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, ItemCatalog catalog,
        IReadOnlyCollection<Item>? active = null)
    {
        var qualified = equipment.Where(e => active is null
            || active.Any(item => ReferenceEquals(item, e.Item.Item))).ToArray();
        var result = new Dictionary<string, int>();
        result["equipped_total"] = qualified.Length;
        // Check the reflected slot before conditional stats are folded to their plain names.
        var reflected = RingReflections(qualified, static _ => true, catalog.Mods).FirstOrDefault();
        foreach (var influence in Enum.GetValues<ItemInfluence>().Where(i => i != ItemInfluence.None))
            result["equipped_" + influence.ToString().ToLowerInvariant()] =
                qualified.Count(e => e.Item.Item.Influences.HasFlag(influence))
                + (reflected?.Influences.HasFlag(influence) == true ? 1 : 0);
        foreach (var rarity in new[] { ItemRarity.Normal, ItemRarity.Magic, ItemRarity.Rare, ItemRarity.Unique })
            result["equipped_" + rarity.ToString().ToLowerInvariant()] = qualified.Count(e => e.Item.Item.Rarity == rarity);
        result["magic_ring_equipped"] = qualified.Count(e => e.Row is 6 or 7 && e.Item.Item.Rarity == ItemRarity.Magic);
        result["equipped_corrupted"] = qualified.Count(e => e.Item.Item.Corrupted);
        result["equipped_uncorrupted"] = qualified.Length - result["equipped_corrupted"];
        result["equipped_one_handed_sword"] = qualified.Count(e => catalog.ByHash(e.Item.Item.TypeHash)?.Class
            is "One Hand Sword" or "Thrusting One Hand Sword");
        // "for each Dagger you're Wielding" (the Dagger Mastery's suppression): the active set's two hands, including
        // Varunastra ("Counts as all One Handed Melee Weapon Types").
        result["equipped_dagger"] = qualified.Count(e => e.Row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1
            && (catalog.ByHash(e.Item.Item.TypeHash)?.Class is "Dagger" or "Rune Dagger"
                || WeaponIdentity.AllOneHandMelee(e.Item.Item, catalog.Mods)));
        result["equipped_unique_influence_amoung_equipped_non_amulet"] = Enum.GetValues<ItemInfluence>()
            .Count(i => i != ItemInfluence.None && qualified.Any(e => catalog.ByHash(e.Item.Item.TypeHash)?.Class != "Amulet"
                && e.Item.Item.Influences.HasFlag(i)));
        var shield = qualified.FirstOrDefault(e => e.Row == PlayerInventories.Offhand1
            && catalog.ByHash(e.Item.Item.TypeHash)?.Class == "Shield");
        result["shield_block_chance"] = shield.Item is null ? 0
            : Math.Max(0, ItemModStats.ShieldBlock(catalog, shield.Item.Item, catalog.ByHash(shield.Item.Item.TypeHash)!));
        return result;
    }
}

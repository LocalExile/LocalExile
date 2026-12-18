using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>A crafting method that can enchant an item, for the item crafter's catalog.</summary>
/// <param name="Name">The method, as a tool shows it.</param>
/// <param name="Mods">The enchantments it can give at any item level; with <paramref name="Passives"/>, the mod for the
/// first, second … passive.</param>
/// <param name="Maximum">How many of them the item can have at once.</param>
/// <param name="Passives">The passives an anointment can allocate, each with the oils that give it.</param>
public sealed record ItemEnchanting(string Name, IReadOnlyList<ModCatalog.Mod> Mods, int Maximum = 1,
    IReadOnlyList<(ushort GraphId, IReadOnlyList<string> Oils)>? Passives = null);

/// <summary>Every method that can enchant an item: the Gateway's own, then the loaded modules'.</summary>
public static class ItemEnchantings
{
    static readonly ConditionalWeakTable<ModCatalog, IReadOnlyList<ModCatalog.Mod>> Runesmithing = new();

    public static IReadOnlyList<ItemEnchanting> For(ItemCatalog items, Item item, ItemCatalog.BaseType type)
    {
        var found = new List<ItemEnchanting>();
        foreach (string orb in new[] { FlaskEnchantments.Instilling, FlaskEnchantments.Enkindling })
            found.Add(new(items.Find(orb)?.Name ?? orb,
                [.. FlaskEnchantments.Pool(type, items.Mods, orb == FlaskEnchantments.Instilling).Select(o => o.Mod)]));
        // The client's data has no spawn weight or class for these, so nothing says which weapon a mod is for.
        if (type.Components.Contains("Weapon") && type.Class != "FishingRod")
            found.Add(new("Runesmithing", Runesmithing.GetValue(items.Mods,
                mods => [.. mods.All.Where(m => m.GenerationType == 3 && m.Tags.Contains("village_runesmithing_enchant"))])));
        found.AddRange(GameEvents.ResolveItemEnchantings(items, item));
        return [.. found.Where(e => e.Mods.Count > 0)];
    }
}

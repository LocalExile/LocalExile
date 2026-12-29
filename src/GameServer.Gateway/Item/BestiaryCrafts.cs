using GameServer.Core;

/// <summary>The Blood Altar's rules for the crafts that add a modifier to an item by class: the flask suffixes of the
/// AddModToLifeOrManaFlask and AddModToUtilityFlask recipes (BestiaryRecipes.FlaskMod) and the Aspect skills of the
/// CraftAspectSkill ones. The altar (BestiaryOutcomes) refuses by these rules and the crafter's catalogue lists by
/// them, so both agree.</summary>
public static class BestiaryCrafts
{
    /// <summary>Whether a recipe of this BestiaryRecipeCategories Id can add its modifier to an item of this class
    /// (ItemClasses Id): Life, Mana and Hybrid flasks, utility flasks, or the gear
    /// <see cref="ItemDrops.EquipmentClasses"/> names for the Aspect skills. Any other category adds no modifier by
    /// class.</summary>
    public static bool Fits(string category, string itemClass) => category switch
    {
        "AddModToLifeOrManaFlask" => itemClass is "LifeFlask" or "ManaFlask" or "HybridFlask",
        "AddModToUtilityFlask" => itemClass is "UtilityFlask" or "UtilityFlaskCritical",
        "CraftAspectSkill" => ItemDrops.EquipmentClasses.Contains(itemClass),
        _ => false,
    };

    /// <summary>The Mods Id of the Aspect a CraftAspectSkill recipe's description names ("Level 30 Aspect of the Avian
    /// skill" → GrantsBirdAspectCrafted30); null for an unknown beast.</summary>
    public static string? AspectModId(string description)
    {
        bool Has(string word) => description.Contains(word, StringComparison.OrdinalIgnoreCase);
        string beast = Has("Cat") ? "Cat" : Has("Avian") ? "Bird" : Has("Spider") ? "Spider"
            : Has("Crab") ? "Crab" : "";
        return beast.Length == 0 ? null : $"Grants{beast}AspectCrafted" + (Has("Level 30") ? "30" : "");
    }

    /// <summary>Every modifier a Blood Altar recipe adds by class, with the recipe's category: each flask recipe's
    /// FlaskMod and each Aspect recipe's Aspect, both game modes (they add the same modifiers).</summary>
    public static IReadOnlyList<(ModCatalog.Mod Mod, string Category)> Mods(ItemCatalog items)
    {
        var categories = ClientTables.TableOrEmpty("BestiaryRecipeCategories")
            .ToDictionary(r => r.Index, r => r.TextOrNull("Id") ?? "");
        var result = new List<(ModCatalog.Mod, string)>();
        foreach (var recipe in ClientTables.TableOrEmpty("BestiaryRecipes"))
        {
            string category = recipe.IntOrNull("Category") is int c ? categories.GetValueOrDefault(c, "") : "";
            var mod = category switch
            {
                "AddModToLifeOrManaFlask" or "AddModToUtilityFlask" when recipe.IntOrNull("FlaskMod") is int row =>
                    items.Mods.Row(row),
                "CraftAspectSkill" when AspectModId(recipe.TextOrNull("Description") ?? "") is { } id =>
                    items.Mods.ById(id),
                _ => null,
            };
            if (mod is not null && !result.Contains((mod, category))) result.Add((mod, category));
        }
        return result;
    }
}

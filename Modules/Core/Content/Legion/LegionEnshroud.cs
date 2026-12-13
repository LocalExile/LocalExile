using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Legion;

/// <summary>
/// Enshrouding Crystals (<c>Metadata/Items/Currency/LegionCocoon*</c>, CurrencyItems action <c>legion_cocoon_unique</c>,
/// 3.29): used on a unique of the crystal's item class, they turn it into an Enshrouded item
/// (<c>Metadata/Items/Legion/Cocooned*</c>) whose CocoonedItem component names the original unique. Corrupted, Foulborn
/// and Vestigial uniques are refused (poewiki "Enshrouding Crystal"). The Domain handles the subsequent permutation.
/// </summary>
static class LegionEnshroud
{
    /// <summary>Crystal → (target item class, Enshrouded item type). The faction pairs are in LegionRewards.</summary>
    static readonly Dictionary<string, (string Class, string Enshrouded)> Crystals = new(StringComparer.Ordinal)
    {
        ["Metadata/Items/Currency/LegionCocoonGloves"] = ("Gloves", "Metadata/Items/Legion/CocoonedGloves"),
        ["Metadata/Items/Currency/LegionCocoonBoots"] = ("Boots", "Metadata/Items/Legion/CocoonedBoots"),
        ["Metadata/Items/Currency/LegionCocoonHelmet"] = ("Helmet", "Metadata/Items/Legion/CocoonedHelmet"),
        ["Metadata/Items/Currency/LegionCocoonShield"] = ("Shield", "Metadata/Items/Legion/CocoonedShield"),
        ["Metadata/Items/Currency/LegionCocoonBodyArmour"] = ("Body Armour", "Metadata/Items/Legion/CocoonedBodyArmour"),
    };

    internal static string? ClassOf(string? id)
    {
        foreach (var rule in Crystals.Values)
            if (rule.Enshrouded == id) return rule.Class;
        return null;
    }

    // ClientStrings rows + 1: 2426 ItemErrorTargetNotUnique ("Target is not Unique."), 1229 ItemErrorSocketsNotEmpty
    // ("Item's Sockets are not empty."), 4560 ItemErrorCannotApplyToVestigialItem, 4561 ItemErrorCannotApplyToMutatedItem
    // ("Cannot apply to Foulborn Items.").
    const ushort ItemErrorTargetNotUnique = 2426 + 1, ItemErrorSocketsNotEmpty = 1229 + 1,
        ItemErrorCannotApplyToVestigialItem = 4560 + 1, ItemErrorCannotApplyToFoulbornItem = 4561 + 1;

    public static void Register(string owner) => GameEvents.CurrencyUse.Add(owner, Use);

    static Task Use(CurrencyUseContext context)
    {
        var player = context.Player;
        var items = ItemsFor(player);
        if (items.ByHash(context.Currency.TypeHash) is not { } crystal || !Crystals.TryGetValue(crystal.Id, out var rule))
            return Task.CompletedTask;
        var target = context.Target;
        string name = crystal.Name;
        if (target.Rarity != ItemRarity.Unique || UniquesFor(player).DefinitionOf(target) is not { } definition)
            (context.Refusal, context.ErrorCode) = ($"{name} needs a unique item", ItemErrorTargetNotUnique);
        else if (items.ByHash(target.TypeHash)?.Class != rule.Class)
            context.Refusal = $"{name} needs a unique {rule.Class}";
        else if (target.Corrupted)
            (context.Refusal, context.ErrorCode) = ($"{name} cannot enshroud a corrupted item", InstanceItems.ItemErrorTargetCorrupted);
        else if (target.Foulborn)
            (context.Refusal, context.ErrorCode) = ($"{name} cannot enshroud a Foulborn item", ItemErrorCannotApplyToFoulbornItem);
        // OUR choice (the wiki does not say what happens to socketed gems): the Enshrouded item is a new item without the
        // unique's sockets, so a unique that still holds a gem is refused rather than losing it.
        else if (target.Sockets.Any(s => s.Gem is not null))
            (context.Refusal, context.ErrorCode) = ($"{name} needs a unique with empty sockets", ItemErrorSocketsNotEmpty);
        else if (target.Vestigial)
            (context.Refusal, context.ErrorCode) = ($"{name} cannot enshroud a Vestigial item", ItemErrorCannotApplyToVestigialItem);
        else if (target.Mirrored || !EnshroudedItems.Implicits(items, definition.Name).Any())
            context.Refusal = $"{name} cannot enshroud this unique";
        else if (items.ById(rule.Enshrouded) is not { Supported: true } enshrouded)
            context.Refusal = $"{rule.Enshrouded} is not in the item catalog";
        else context.Result = EnshroudedItems.Create(enshrouded, target, definition.Name);
        return Task.CompletedTask;
    }
}

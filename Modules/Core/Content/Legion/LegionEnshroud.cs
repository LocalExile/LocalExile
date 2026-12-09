using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Legion;

/// <summary>
/// Enshrouding Crystals (<c>Metadata/Items/Currency/LegionCocoon*</c>, CurrencyItems action <c>legion_cocoon_unique</c>,
/// 3.29): used on a unique of the crystal's item class, they turn it into an Enshrouded item
/// (<c>Metadata/Items/Legion/Cocooned*</c>) whose CocoonedItem component names the original unique. Corrupted, Foulborn
/// and Vestigial uniques are refused (poewiki "Enshrouding Crystal"). The Crystal of Permutation in the Domain that
/// transforms an Enshrouded item is not built.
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

    /// <summary><see cref="Item.ContentData"/> key keeping the original unique's name for the Crystal of Permutation.</summary>
    public const string OriginalKey = "Legion.EnshroudedOriginal";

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
        else if (items.ById(rule.Enshrouded) is not { } enshrouded)
            context.Refusal = $"{rule.Enshrouded} is not in the item catalog";
        else
        {
            uint word = target.NameWords.Count > 0 ? target.NameWords[0] : 0;
            var data = new Dictionary<string, string>(target.ContentData ?? new Dictionary<string, string>())
            {
                [Item.CocoonedItemContentKey] = Convert.ToHexString(Component(word, target.VisualIdentity)),
                [OriginalKey] = definition.Name,
            };
            context.Result = ItemCatalog.Create(enshrouded) with
            {
                ItemLevel = target.ItemLevel, Identified = true, ContentData = data,
            };
        }
        return Task.CompletedTask;
    }

    /// <summary>Variants Tested needed per Variant Rarity. ESTIMATED: neither the client data nor the wiki gives it.</summary>
    const uint VariantsNeeded = 100;

    /// <summary>The CocoonedItem component (13-items.md, the fields read off the tooltip): u8 +0x18 (not shown), u8 +0x19
    /// the Variant Rarity (of 3), u32 +0x1c the Variants Tested needed, u32 +0x20 the Variants Tested in hundredths, the
    /// original unique's Words HASH32, u32 +0x24 (not shown), its ItemVisualIdentity HASH16. A fresh item: nothing tested.</summary>
    internal static byte[] Component(uint word, ushort visual)
    {
        var bytes = new byte[Item.CocoonedItemEmptySize];
        BitConverter.TryWriteBytes(bytes.AsSpan(2), VariantsNeeded);
        BitConverter.TryWriteBytes(bytes.AsSpan(10), word);
        BitConverter.TryWriteBytes(bytes.AsSpan(18), visual);
        return bytes;
    }
}

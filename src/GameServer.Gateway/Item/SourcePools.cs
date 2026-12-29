using GameServer.Core;

/// <summary>Which item classes the modifiers of a crafting source can be on, for the sources whose tables say so: the
/// veiled and Delve modifiers carry spawn weights of their own, the Recombinator ones are listed by the tags their item
/// needs, an elevated modifier replaces a normal influence modifier, so an item can have it when it can have the
/// one it replaces, and the Beastcraft and Incursion ones follow the server's own crafts and drops.</summary>
public static class SourcePools
{
    /// <summary>The veiled prefixes and suffixes (the modifiers an Aisling unveils), whatever item they are on.
    /// </summary>
    public static IReadOnlyList<ModCatalog.Mod> Veiled(ItemCatalog items) =>
        [.. items.Mods.All.Where(m => m.Domain is 26 or 28 && m.GenerationType is 1 or 2 && m.Stats.Count > 0)];

    /// <summary>The modifiers Delve fossils and the sulphite crafting add (domain 16), whatever item they are on; each
    /// has spawn weights per item tag, like the veiled ones.</summary>
    public static IReadOnlyList<ModCatalog.Mod> Delve(ItemCatalog items) =>
        [.. items.Mods.All.Where(m => m.Domain == 16 && m.GenerationType is 1 or 2 && m.Stats.Count > 0)];

    /// <summary>The Recombinator-only modifiers. They have no spawn weights; the item each goes on is the
    /// Recombinator's own rule (poedb lists it per modifier), so it is kept here as the tags the item needs.</summary>
    public static IReadOnlyList<ModCatalog.Mod> Recombinator(ItemCatalog items) =>
        [.. items.Mods.All.Where(m => m.Id.StartsWith("RecombinatorSpecial", StringComparison.Ordinal))];

    /// <summary>The Recombinator modifiers an item with these tags can have.</summary>
    public static IEnumerable<ModCatalog.Mod> RecombinatorFor(
        IReadOnlyList<ModCatalog.Mod> mods, IReadOnlySet<string> tags) =>
        mods.Where(m => RecombinatorTags(m.Id) is { } need && need.All(tags.Contains));

    static string[]? RecombinatorTags(string id)
    {
        string name = id["RecombinatorSpecial".Length..];
        if (name.StartsWith("Keystone", StringComparison.Ordinal)) return ["body_armour"];
        return name switch
        {
            "AllColdDamageCanIgnite" => ["helmet", "str_armour"],
            "AllFireDamageCanShock" => ["helmet", "dex_armour"],
            "AllLightningDamageCanFreeze" => ["helmet", "int_armour"],
            "FireDamageToAttacksPerStrength" => ["boots", "str_armour"],
            "ColdDamageToAttacksPerDexterity" => ["boots", "dex_armour"],
            "LightningDamageToAttacksPerIntelligence" => ["boots", "int_armour"],
            "SupportedByLevelFourEmpower" => ["gloves", "str_armour"],
            "SupportedByLevelFourEnhance" => ["gloves", "dex_armour"],
            "SupportedByLevelFourEnlighten" => ["gloves", "int_armour"],
            "AuraEffect" => ["amulet"],
            "MagicUtilityFlaskEffect" => ["belt"],
            "MarkEffect" => ["quiver"],
            "TriggerSkillsDoubleDamage" => ["shield"],
            "MaximumEnduranceCharge" or "MaximumFrenzyCharge" or "MaximumPowerCharge" => ["ring"],
            _ when name.EndsWith("1H", StringComparison.Ordinal) => ["one_hand_weapon"],
            _ when name.EndsWith("2H", StringComparison.Ordinal) => ["two_hand_weapon"],
            _ => null,
        };
    }

    /// <summary>The Beastcrafting modifiers an item of this class can get, by the Blood Altar's own rules
    /// (<see cref="BestiaryCrafts"/>, which the altar refuses by): each flask recipe's suffix on the flasks of its
    /// category (Immunity on Life, Mana and Hybrid flasks, DuringEffect on utility flasks), the Aspect skills on the
    /// classes of <see cref="ItemDrops.EquipmentClasses"/>. That list includes Jewel (not AbyssJewel), so the Aspect
    /// skills show on jewels: a known server quirk (its altar refuses with "weapon, armour or jewellery") that the
    /// crafter mirrors.</summary>
    public static IEnumerable<ModCatalog.Mod> BeastcraftFor(
        IReadOnlyList<(ModCatalog.Mod Mod, string Category)> crafts, string itemClass) =>
        crafts.Where(c => BestiaryCrafts.Fits(c.Category, itemClass)).Select(c => c.Mod).Distinct();

    /// <summary>The Incursion (Temple) modifiers an item can have: what the Temple drops on a droppable base of its
    /// class (<see cref="IncursionItems"/>), and by an inferred rule the rest. Each is the "enhanced" copy of a normal
    /// modifier of the same domain: an item can have it when one modifier of its own pool has a family and a stat of
    /// it (a local weapon stat is not a ring's global one). The variants named for two-handed weapons, body armour or
    /// ranged weapons (bows and wands, the "ranged" tag; each with a plain sibling) go only on those; Reflecting
    /// Mist's Inverted rows are no pool's. The inferred part is not verified against a game source.</summary>
    public static IEnumerable<ModCatalog.Mod> IncursionFor(IReadOnlyList<ModCatalog.Mod> tagged,
        ItemCatalog.BaseType type, IReadOnlyList<ModCatalog.Mod> pool)
    {
        var dropped = ItemDrops.Droppable(type)
            ? IncursionItems.ModsFor(type.Class).ToHashSet(StringComparer.Ordinal) : [];
        var byFamily = pool.SelectMany(p => p.Families.Select(f => (f, p))).ToLookup(x => x.f, x => x.p);
        var tags = type.Tags;
        (string Word, string Tag)[] variants =
            [("TwoHand", "two_hand_weapon"), ("Body", "body_armour"), ("Ranged", "ranged")];
        static string Plain(string id, string word) =>
            id.Replace("TwoHanded", "", StringComparison.Ordinal)
                .Replace(word, "", StringComparison.Ordinal).Trim('_');
        var variantPlains = variants.Select(v => tagged
            .Where(o => o.Id.Contains(v.Word, StringComparison.Ordinal))
            .Select(o => Plain(o.Id, v.Word))
            .ToHashSet(StringComparer.Ordinal)).ToArray();
        foreach (var mod in tagged)
        {
            if (dropped.Contains(mod.Id)) { yield return mod; continue; }
            if (mod.Domain != type.ModDomain || mod.Id.Contains("Inverted", StringComparison.Ordinal)) continue;
            if (!mod.Families.Any(f => byFamily[f].Any(p => p.Stats.Any(s => mod.Stats.Any(m => m.Id == s.Id)))))
                continue;
            bool allowed = true;
            for (int i = 0; i < variants.Length; i++)
            {
                var (word, tag) = variants[i];
                bool named = mod.Id.Contains(word, StringComparison.Ordinal);
                // When !named, mod.Id lacks word, so any entry in variantPlains[i] came from a distinct mod id.
                bool plainWithSibling = !named && variantPlains[i].Contains(Plain(mod.Id, word));
                if (!(named ? tags.Contains(tag) : !plainWithSibling || !tags.Contains(tag)))
                {
                    allowed = false;
                    break;
                }
            }
            if (allowed) yield return mod;
        }
    }

    /// <summary>The veiled modifiers an item with these tags can have.</summary>
    public static IEnumerable<ModCatalog.Mod> VeiledFor(
        IReadOnlyList<ModCatalog.Mod> veiled, IReadOnlySet<string> tags) =>
        veiled.Where(m => m.WeightFor(tags) > 0);

    /// <summary>For each elevated modifier, the ids of the modifiers it can replace (InfluenceModUpgrades).</summary>
    public static IReadOnlyDictionary<string, HashSet<string>> ElevatedFrom(ItemCatalog items)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (!ClientTables.Has("InfluenceModUpgrades")) return result;
        foreach (var row in ClientTables.Table("InfluenceModUpgrades"))
        {
            if (Row(row.Get("InfluenceMod")) is not { } from || Row(row.Get("UpgradedMod")) is not { } to) continue;
            if (items.Mods.Row(from) is not { } plain || items.Mods.Row(to) is not { } upgraded) continue;
            if (!result.TryGetValue(upgraded.Id, out var set))
                result[upgraded.Id] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(plain.Id);
        }
        return result;
    }

    static int? Row(object? value) =>
        value switch { long l and >= 0 and <= int.MaxValue => (int)l, int i and >= 0 => i, _ => null };
}

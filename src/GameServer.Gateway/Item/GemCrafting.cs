using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;

/// <summary>The item crafter's gems (Agents/docs/dev/item-crafter.md): the catalog's "gem" lines, and the gem a spec of
/// /item_give describes.</summary>
public static class GemCrafting
{
    /// <summary>A one-level row with the name of the real Lightning Tendrils, for the Elder's version of the skill.</summary>
    const string ChannelledTendrils = "Metadata/Items/Gems/SkillGemLightningTendrilsChannelled";

    /// <summary>One line per gem a player can have in 3.29: what can drop or be bought, with its transfigured and Trarthan
    /// variants, the Vaal and exceptional gems, and the Awakened supports the data keeps but normal play does not give.
    /// </summary>
    public static IEnumerable<JsonObject> Lines(ItemCatalog items, SkillCatalog skills)
    {
        var obtainable = GemSources.DropPool(items);
        var imbued = GemSources.ImbuedSupports(items);
        foreach (var type in items.All)
        {
            if (!type.Supported || items.Gem(type) is not { } gem
                || !type.Id.StartsWith("Metadata/Items/Gems/", StringComparison.Ordinal)
                || type.Id.Contains("Royale", StringComparison.Ordinal) || type.Name.Contains("Playtest", StringComparison.Ordinal)
                || ItemCatalog.IsLegacyGemTwin(type.Id) || type.Id == ChannelledTendrils
                || !(gem.IsVaal ? type.Name.StartsWith("Vaal ", StringComparison.Ordinal) : gem.IsAwakened || gem.IsExceptional || obtainable.Contains(type.Row))) continue;
            foreach (var variant in gem.Variants)
            {
                if (variant.Effect < 0 || !(variant.Creatable || gem.IsAwakened)) continue;
                int corruptedLevel = Math.Max(gem.MaxLevel, Math.Min(gem.MaxLevel + 1, skills.MaxLevelAt(variant.Effect, int.MaxValue)));
                var line = new JsonObject
                {
                    ["type"] = "gem",
                    ["id"] = type.Id,
                    ["variant"] = variant.Index,
                    ["name"] = variant.Name,
                    ["kind"] = gem.IsVaal ? "vaal" : gem.IsAwakened ? "awakened" : gem.IsExceptional ? "exceptional"
                        : variant.IsTrarthan ? "trarthan" : variant.Index > 0 ? "transfigured" : "ordinary",
                    ["support"] = gem.IsSupport,
                    ["colour"] = gem.Colour switch { 1 => "red", 2 => "green", 3 => "blue", _ => "white" },
                    ["maxLevel"] = gem.MaxLevel,
                    ["corruptedLevel"] = corruptedLevel,
                    ["requirements"] = new JsonArray([.. Enumerable.Range(1, corruptedLevel).Select(level =>
                    {
                        int required = skills.PlayerLevelReq(variant.Effect, level);
                        int Attribute(int percent) => SkillCatalog.GemAttributeRequirement(percent, required, gem.IsSupport);
                        return (JsonNode)new JsonArray(required, Attribute(gem.StrengthPercent), Attribute(gem.DexterityPercent), Attribute(gem.IntelligencePercent));
                    })]),
                };
                if (imbued.ContainsKey(type.Id)) line["imbues"] = true;
                yield return line;
            }
        }
    }

    /// <summary>The gem a spec describes, or null with the reason. A level above the gem's maximum only exists corrupted.</summary>
    internal static Item? Build(ItemCatalog items, ItemCatalog.BaseType type, ItemCatalog.GemType gem, ItemCrafter.Spec spec, out string? error)
    {
        var asked = spec.Gem ?? new();
        error = !type.Supported || gem.MaxLevel == 0 ? $"{type.Name} cannot be made"
            : asked.Variant < 0 || asked.Variant >= gem.Variants.Count ? $"{type.Name} has no variant {asked.Variant}"
            : asked.Level < 1 || asked.Level > gem.MaxLevel + 1 ? $"{type.Name} has levels 1 to {gem.MaxLevel}, {gem.MaxLevel + 1} corrupted"
            : null;
        if (error is not null) return null;
        int support = 0;
        if (!string.IsNullOrWhiteSpace(asked.Imbued))
        {
            if (gem.IsSupport) { error = "only a skill gem can be imbued"; return null; }
            if (!GemSources.ImbuedSupports(items).TryGetValue(asked.Imbued, out support)) { error = $"{asked.Imbued} cannot be imbued"; return null; }
        }
        return ItemCatalog.Create(type) with
        {
            GemVariant = asked.Variant,
            GemExperience = asked.Level > gem.MaxLevel ? -1 : gem.ExperienceFor(asked.Level),
            Corrupted = asked.Level > gem.MaxLevel,
            Quality = (byte)Math.Clamp(spec.Quality ?? 0, 0, 100),
            SupportGemIndex = (ushort)support,
        };
    }
}

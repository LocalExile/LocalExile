using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;

/// <summary>The item crafter's gems (Agents/docs/dev/item-crafter.md): the catalog's "gem" lines, and the gem a spec of
/// /item_give describes.</summary>
public static class GemCrafting
{
    /// <summary>A one-level row with the name of the real Lightning Tendrils, for the Elder's version of the skill.</summary>
    const string ChannelledTendrils = "Metadata/Items/Gems/SkillGemLightningTendrilsChannelled";
    const int MaxGemQuality = 23;

    static bool CanCreateVariant(ItemCatalog.GemType gem, ItemCatalog.GemVariant variant) =>
        variant.Effect >= 0 && (variant.Creatable || gem.IsAwakened);

    static int CorruptedLevelOf(ItemCatalog.GemType gem, ItemCatalog.GemVariant variant, SkillCatalog? skills) =>
        skills is null ? gem.MaxLevel + 1
            : Math.Max(gem.MaxLevel, Math.Min(gem.MaxLevel + 1, skills.MaxLevelAt(variant.Effect, int.MaxValue)));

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
                if (!CanCreateVariant(gem, variant)) continue;
                int corruptedLevel = CorruptedLevelOf(gem, variant, skills);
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
                        // Corrupted levels above MaxLevel keep MaxLevel's attribute requirements (Skills.cs).
                        int attrReq = level > gem.MaxLevel ? skills.PlayerLevelReq(variant.Effect, gem.MaxLevel) : required;
                        int Attribute(int percent) => SkillCatalog.GemAttributeRequirement(percent, attrReq, gem.IsSupport);
                        return (JsonNode)new JsonArray(required, Attribute(gem.StrengthPercent), Attribute(gem.DexterityPercent), Attribute(gem.IntelligencePercent));
                    })]),
                };
                if (imbued.ContainsKey(type.Id)) line["imbues"] = true;
                yield return line;
            }
        }
    }

    /// <summary>The gem a spec describes, or null with the reason. Levels above MaxLevel and quality above 20% only exist corrupted.</summary>
    internal static Item? Build(ItemCatalog items, ItemCatalog.BaseType type, ItemCatalog.GemType gem, ItemCrafter.Spec spec, out string? error, SkillCatalog? skills = null)
    {
        if (!string.IsNullOrWhiteSpace(spec.QualityType)) { error = $"{type.Name} cannot have the quality type {spec.QualityType}"; return null; }
        if (spec.Mods is { Count: > 0 }) { error = "a gem cannot have mods"; return null; }
        if (spec.Sockets is not null) { error = "a gem cannot have sockets"; return null; }
        if (spec.Reflect is not null) { error = "a gem cannot be reflected"; return null; }
        if (!string.IsNullOrWhiteSpace(spec.Rarity)) { error = "a gem cannot have a rarity"; return null; }
        if (spec.ItemLevel is not null) { error = "a gem cannot have an item level"; return null; }
        if (spec.Fractured > 0) { error = "a gem cannot be fractured"; return null; }
        if (spec.Name is { Count: > 0 }) { error = "a gem cannot have a rare name"; return null; }
        if (!spec.Identified) { error = "a gem cannot be unidentified"; return null; }

        var asked = spec.Gem ?? new();
        if (!type.Supported || gem.MaxLevel == 0) { error = $"{type.Name} cannot be made"; return null; }
        if (asked.Variant < 0 || asked.Variant >= gem.Variants.Count || !CanCreateVariant(gem, gem.Variants[asked.Variant]))
        { error = $"{type.Name} has no variant {asked.Variant}"; return null; }
        var variant = gem.Variants[asked.Variant];
        int maxCorrupted = CorruptedLevelOf(gem, variant, skills ?? Program.Skills);
        if (asked.Level < 1 || asked.Level > maxCorrupted)
        {
            error = maxCorrupted > gem.MaxLevel
                ? $"{type.Name} has levels 1 to {gem.MaxLevel}, {maxCorrupted} corrupted"
                : $"{type.Name} has levels 1 to {gem.MaxLevel}";
            return null;
        }
        int quality = spec.Quality ?? 0;
        if (quality < 0 || quality > MaxGemQuality)
        { error = $"{type.Name} has quality 0 to {MaxGemQuality}"; return null; }
        int support = 0;
        if (!string.IsNullOrWhiteSpace(asked.Imbued))
        {
            if (gem.IsSupport) { error = "only a skill gem can be imbued"; return null; }
            if (!GemSources.ImbuedSupports(items).TryGetValue(asked.Imbued, out support)) { error = $"{asked.Imbued} cannot be imbued"; return null; }
        }
        error = null;
        return ItemCatalog.Create(type) with
        {
            GemVariant = asked.Variant,
            GemExperience = asked.Level > gem.MaxLevel ? -1 : gem.ExperienceFor(asked.Level),
            Corrupted = asked.Level > gem.MaxLevel || quality > 20,
            Quality = (byte)quality,
            SupportGemIndex = (ushort)support,
        };
    }
}

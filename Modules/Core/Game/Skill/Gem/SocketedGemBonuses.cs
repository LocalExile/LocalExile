using GameServer.Core.Protocol.Instance;


/// <summary>Local level and quality bonuses belong to actual gems in the source item, not to the character
/// or to virtual supports granted by its mods. GemTags identifies the native gem families.</summary>
public static class SocketedGemBonuses
{
    internal static int ColourQuality(SocketColour socket, Item gem, ItemCatalog items,
        IReadOnlyDictionary<uint, int> local)
    {
        if (!SocketColours.IsColoured(socket)) return 0;
        int colour = items.ByHash(gem.TypeHash) is { } type ? items.Gem(type)?.Colour ?? 0 : 0;
        return (int)socket == colour || local.GetValueOrDefault(Stat.LocalCanSocketGemsIgnoringColour) != 0 ? 10 : 0;
    }

    public static (int Level, int Quality) For(Item host, int socket, Item gem, ItemCatalog items,
        SkillCatalog skills, IReadOnlyDictionary<uint, int> local, int playerLevel)
    {
        if (items.ByHash(gem.TypeHash) is not { } type || items.Gem(type) is not { Variants.Count: > 0 } info) return default;
        int variant = info.Variant(gem.GemVariant).Index;
        int Get(uint stat) => local.GetValueOrDefault(stat);
        int level = Game.ResolveLocalSocketedGemLevelBonus(host, socket, gem, items, skills, local, playerLevel);
        int quality = Get(Stat.LocalSocketedGemQualityPlus)
            + Get(info.IsSupport ? Stat.LocalSocketedSupportGemQualityPlus : Stat.LocalSocketedActiveSkillGemQualityPlus);
        bool InFamily(uint stat) => skills.FamilyStatRaises(stat, type.Row, variant)
            || stat == Stat.LocalSocketedTrapAndMineGemLevelPlus
                && (skills.GemHasTag(type.Row, variant, "trap") || skills.GemHasTag(type.Row, variant, "mine"))
            || stat == Stat.LocalSocketedElementalGemLevelPlus
                && (skills.GemHasTag(type.Row, variant, "fire") || skills.GemHasTag(type.Row, variant, "cold")
                    || skills.GemHasTag(type.Row, variant, "lightning"));
        foreach (var (stat, value) in local)
            if (stat is not (Stat.LocalSocketedGemLevelPlus or Stat.LocalSocketedGemQualityPlus
                or Stat.LocalSocketedSupportGemLevelPlus or Stat.LocalSocketedSupportGemQualityPlus
                or Stat.LocalSocketedActiveSkillGemLevelPlus or Stat.LocalSocketedActiveSkillGemQualityPlus)
                && Stats.Name(stat).StartsWith("local_socketed_", StringComparison.Ordinal) && InFamily(stat)
                && Stats.Name(stat).EndsWith("_gem_quality_+", StringComparison.Ordinal))
                quality += value;
        if (socket >= 0 && socket < host.Sockets.Count
            && host.Sockets[socket].Colour == SocketColour.Green)
            quality += Get(Stat.LocalSocketedGemsInGreenSocketsGetQualityPct);
        return (level, quality);
    }
}

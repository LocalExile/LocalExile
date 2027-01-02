using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Delirium;

/// <summary>Refracting Fog (CurrencyItems Action reroll_cluster_type_enchant_mod_action, a Delirium currency), offered
/// through <see cref="GameEvents.ItemCurrencyEffect"/>: the jewel's small-passive theme ("Added Small Passive Skills
/// grant: ...") is rerolled among its size's themes, equally likely as each, the current one included (in 3.28 a Fog
/// can leave the theme as it was). The passive count, the sockets and every affix stay, even a notable the new theme's
/// tag would not roll (the layout reads the notables and the count, not the theme). A non-cluster item, a corrupted or
/// mirrored jewel, or a size with no theme is refused (null), so no orb is spent.</summary>
static class RefractingFog
{
    const string Action = "reroll_cluster_type_enchant_mod_action";

    public static Func<Item, Random, Item?>? Effect(Player player, ItemCatalog.BaseType currency)
    {
        var catalog = global::Game.ItemsFor(player);
        if (catalog.CurrencyAction(currency) != Action) return null;
        return (target, random) => catalog.ByHash(target.TypeHash) is { } type ? Reroll(target, type, catalog.Mods, random) : null;
    }

    static Item? Reroll(Item item, ItemCatalog.BaseType type, ModCatalog mods, Random random)
    {
        if (type.Cluster is not { } cluster || item.Rarity == ItemRarity.Unique || type.Unmodifiable
            || ItemModStats.IsLockedByCorruption(item, mods) || item.Mirrored) return null;
        int at = item.Mods.ToList().FindIndex(m => m.Section == ModSection.Enchant && m.Hash == cluster.Passives.Hash);
        int slot = cluster.Passives.Stats.ToList().FindIndex(s => s.Id == ClusterJewels.ThemeStat);
        if (at < 0 || slot < 0 || slot >= item.Mods[at].Values.Count) return null;
        var themes = (AtlasClusterPassives.IsAtlasTheme(ClusterJewels.ThemeOf(type, item), item) ? cluster.OfferedAtlas : cluster.Offered).ToList();
        if (themes.Count == 0) return null;
        var values = item.Mods[at].Values.ToArray();
        values[slot] = themes[random.Next(themes.Count)].Value;
        var list = item.Mods.ToList();
        list[at] = list[at] with { Values = values };
        return item with { Mods = list };
    }
}

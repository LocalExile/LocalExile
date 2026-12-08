using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>The map catalogue Nessa's development shop sells, independent of ambiguous display-name lookup: one
/// generic "Map (Tier N)" key for every tier 1-16, the tier-17 Nightmare Map, the Originator-influenced entries and
/// the unique map identities.</summary>
public static class NessaMapStock
{
    public sealed record Entry(ItemCatalog.BaseType Type, Item Item, string Name, int Tier)
    {
        /// <summary>An Originator-influenced copy of a map key (the MapZanaInfluenced implicit).</summary>
        public bool Originator { get; init; }
        public bool UniqueDropEnabled { get; init; }
    }

    // UniqueMaps[16] names Words[810]; the fixed mod is on the item rather than WorldAreas[1149].
    internal const uint HallowedGroundWord = 3164199765;

    internal static ModCatalog.Mod? FixedMod(uint nameWord, ModCatalog catalog) =>
        nameWord == HallowedGroundWord ? catalog.ById("HallowedGroundExperienceQuantity") : null;

    /// <summary>Built once by the item catalog (<see cref="ItemCatalog.MapStock"/>), when it is made.</summary>
    internal static List<Entry> Build(ItemCatalog items)
    {
        if (!ClientTables.Has("Maps")) return [];
        var byUniqueArea = ClientTables.Table("Maps").By("Unique_WorldAreasKey");
        // The generic map keys name their tier themselves (MapKey component); the client reads the tier from the base.
        var result = new List<Entry>();
        for (int tier = 1; tier <= 16; tier++)
            if (items.Find($"Metadata/Items/Maps/MapKeyTier{tier}") is { Supported: true } type)
                result.Add(new(type, ItemCatalog.Create(type), type.Name, tier));
        // 3.29's tier-17 map is the Nightmare Map key; the old area-named MapWorlds tier-17 items are not used.
        if (items.Find("Metadata/Items/Maps/MapKeyNightmareBoss") is { Supported: true } nightmare)
            result.Add(new(nightmare, ItemCatalog.Create(nightmare), nightmare.Name, 17));
        // Originator influence is the MapZanaInfluenced implicit (map_zana_influence: "Area is Influenced by the
        // Originator's Memories"). Show it on a tier-16 map and on the Nightmare Map.
        if (items.Mods.ById("MapZanaInfluenced") is { } originator)
        {
            AddInfluenced("Metadata/Items/Maps/MapKeyTier16", 16, "Originator Influenced Map (Tier 16)");
            AddInfluenced("Metadata/Items/Maps/MapKeyNightmareBoss", 17, "Originator Influenced Nightmare Map");

            void AddInfluenced(string id, int tier, string name)
            {
                if (items.Find(id) is not { Supported: true } type) return;
                var item = ItemCatalog.Create(type);
                result.Add(new(type, item with
                {
                    Mods = [.. item.Mods, originator.With(ModSection.Implicit, [1, 5], Random.Shared)],
                }, name, tier) { Originator = true });
            }
        }
        if (!ClientTables.Has("UniqueMaps") || !ClientTables.Has("Words") || !ClientTables.Has("ItemVisualIdentity")) return result;
        var uniques = ClientTables.Table("UniqueMaps");
        var words = ClientTables.Table("Words");
        var visuals = ClientTables.Table("ItemVisualIdentity");
        // MapStashUniqueMapInfo names each legendary map's 3.29 base: the tier-1 map key for all but The Beachhead's
        // (MapWorldsHarbinger*) and The Tower of Ordeals (MapWorldsTrialmaster). The legacy MapWorlds bases named by
        // Maps.Unique_WorldAreasKey are the ordinary area-named maps ("Maze Map"), which the 3.29 device refuses. The
        // client finds the unique's area itself from the Base visual identity (UniqueMaps.ItemVisualIdentityKey).
        var baseOf = new Dictionary<int, int>();
        if (ClientTables.Has("MapStashUniqueMapInfo"))
            foreach (var info in ClientTables.Table("MapStashUniqueMapInfo"))
                if (info.IntOrNull("UniqueMap") is int um && info.IntOrNull("BaseItem") is int bi) baseOf.TryAdd(um, bi);
        foreach (var unique in uniques.GroupBy(r => r.Text("Name"))
            .Select(g => g.First()).OrderBy(r => r.Text("Name")))
        {
            int area = unique.Int("WorldAreasKey");
            string name = unique.Text("Name")!;
            var type = baseOf.TryGetValue(unique.Index, out int baseRow) ? items.Row(baseRow)
                : items.Find("Metadata/Items/Maps/MapKeyTier1");
            if (type is not { Supported: true }) continue;
            int tier = byUniqueArea[area].Select(r => r.Int("Tier")).DefaultIfEmpty(16).Max();
            uint word = words[unique.Int("WordsKey")].UInt("HASH32");
            var item = ItemCatalog.Create(type) with
            {
                Rarity = ItemRarity.Unique, NameWords = [word],
                VisualIdentity = (ushort)visuals[unique.Int("ItemVisualIdentityKey")].Int("HASH16")
            };
            if (FixedMod(word, items.Mods) is { } fixedMod)
                item = item with { Mods = [.. item.Mods, fixedMod.Roll(ModSection.Explicit, Random.Shared)] };
            result.Add(new(type, item, name, tier)
                { UniqueDropEnabled = !unique.Bool("IsDropDisabled") });
        }
        return result;
    }
}

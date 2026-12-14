using GameServer.Core;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // LabyrinthIzaroChests selects the object once. Use the saved type on re-entry, including Fortune and
    // hard-mode variants. The client gives explicit bonuses for some rows but no base reward distribution.
    static List<ItemDrops.Drop> RollIzaroTreasure(Player player, string type, int level, Random rng)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var (stats, maps, jewellery) = IzaroChestBonuses(catalog, type, rng);
        int S(uint key) => stats.GetValueOrDefault(key);
        int rarity = S(Stat.ChestItemRarityPlusPct) + S(Stat.ChestHiddenItemRarityPlusPct);
        int bonus = S(Stat.ChestDroppedItemLevelPlus);
        int itemLevel = Math.Clamp(level + bonus, 1, 100);
        var rolled = new List<ItemDrops.Drop>();
        void Add(ItemDrops.Drop? drop)
        {
            if (drop != null) rolled.Add(drop);
        }

        // ESTIMATE: retain two base rolls, specialising only pools named by the chest's own mods.
        for (int i = 0; i < 2; i++)
        {
            if (S(Stat.ChestGemsDropWithExperience) != 0)
            {
                if (drops.GemDrop(level, rng, context: context) is not { } drop || catalog.Gem(drop.Type) is not { } gem) continue;
                var item = drop.Item with { Quality = (byte)S(Stat.ChestDroppedItemsHaveQualityPct) };
                if (gem.MaxLevel > 1)
                    item = item with { GemExperience = gem.ExperienceFor(rng.Next(2, Math.Min(20, gem.MaxLevel) + 1)) };
                Add(drop with { Item = item });
            }
            else if (maps)
            {
                var map = drops.MapAtTier(Math.Clamp(level - 67, 1, 16), level, MonsterRarity.Normal, rng, rarity, false);
                if (map != null) Add(map with { Item = map.Item with { ItemLevel = (byte)itemLevel } });
            }
            else
            {
                rolled.AddRange(drops.Roll(level, MonsterRarity.Rare, rng, rarity, 1, 1, mapTier: 0, mods: null,
                    areaId: player.Layout.Id, scarabQuantity: 1, characterLevel: player.Pools.Level, areaLevel: level,
                    weights: null, context: context, equipmentLevelBonus: bonus));
            }
        }

        for (int i = 0; i < S(Stat.ChestDropAdditionalUnqiueItems); i++)
            Add(drops.UniqueDrop(level, rng, inMap: false, context: context));
        for (int i = 0; i < S(Stat.ChestDropAdditionalUniqueMaps); i++)
            Add(drops.UniqueMapDrop(level, rng, itemLevel, context));
        for (int i = 0; jewellery && i < S(Stat.ChestDropAdditionalNumberOfUniquesOfDropPoolTypes); i++)
            Add(drops.UniqueDrop(level, rng, t => t.Class is "Ring" or "Amulet" or "Belt", inMap: false, context: context));
        for (int i = 0; i < S(Stat.ChestDropsExtraVaalFragments); i++)
        {
            var fragment = catalog.Find($"Metadata/Items/MapFragments/CurrencyVaalFragment1_{rng.Next(1, 5)}");
            if (fragment is { Supported: true }) Add(new(ItemCatalog.Create(fragment), fragment));
        }

        int magic = S(Stat.ChestDropAdditionalMagicItemsUpTo);
        if (magic > 0)
        {
            var rolls = RollsFor(player);
            var pool = catalog.All.Where(t => t.DropLevel <= level && ItemDrops.EquipmentClasses.Contains(t.Class)
                && !t.Tags.Contains("atlas_base_type") && ItemDrops.Droppable(t)).ToArray();
            for (int i = 0; i < magic && pool.Length > 0; i++)
            {
                var basis = ItemDrops.PickLevelWeighted(pool, level, rng);
                var (sockets, links) = catalog.DropSockets(basis, itemLevel, rng);
                var item = ItemCatalog.Create(basis, sockets, links, random: rng) with { ItemLevel = (byte)itemLevel };
                Add(new(rolls.Roll(item, ItemRarity.Magic, rng), basis));
            }
        }

        int extra = S(Stat.DroppedItemsHaveAdditionalSockets);
        bool linked = S(Stat.DroppedItemsAreFullyLinked) != 0;
        bool identify = S(Stat.ChestItemsDropIdentified) != 0;
        bool corrupt = S(Stat.DroppedItemsAreCorrupted) != 0;
        if (!identify && !corrupt && !linked && extra == 0) return rolled;
        for (int i = 0; i < rolled.Count; i++)
        {
            var drop = rolled[i];
            var item = drop.Item;
            if (identify) item = item with { Identified = true };
            if (corrupt && drop.Type.Components.Contains("Mods"))
                item = item with { Corrupted = true };
            if (extra > 0 && item.Sockets.Count > 0 && !drop.Type.HasOneSocket && item.Rarity != ItemRarity.Unique)
            {
                int count = Math.Min(item.Sockets.Count + extra, SystemSettings.Default.SocketMax(drop.Type.Class));
                if (count > item.Sockets.Count)
                {
                    var sockets = item.Sockets.ToList();
                    while (sockets.Count < count)
                        sockets.Add(new(SocketColours.Roll(catalog.Requirements(drop.Type), item.ItemLevel, item.Quality, rng)));
                    item = item with { Sockets = sockets, Links = ItemCatalog.RollSocketLinks(count, rng) };
                }
            }
            if (linked && item.Sockets.Count > 1)
                item = item with { Links = [(byte)item.Sockets.Count] };
            rolled[i] = drop with { Item = item };
        }
        return rolled;
    }

    static (Dictionary<uint, int> Stats, bool Maps, bool Jewellery) IzaroChestBonuses(ItemCatalog catalog, string type, Random rng)
    {
        var stats = new Dictionary<uint, int>();
        bool maps = false, jewellery = false;
        if (ClientTables.Table("Chests").First("Id", type) is { } chest)
        {
            foreach (int key in chest.Ints("ModsKeys"))
            {
                if (catalog.Mods.Row(key) is not { } mod) continue;
                maps |= mod.Id == "ChestItemLevelIzaroImplicitMaps";
                jewellery |= mod.Id == "ChestDropJeweleryUniqueIzaro";
                for (int i = 0; i < mod.Stats.Count; i++)
                {
                    var (min, max) = mod.RangeAt(i);
                    uint stat = mod.Stats[i].Id;
                    stats[stat] = stats.GetValueOrDefault(stat) + (min == max ? min : rng.Next(min, max + 1));
                }
            }
        }
        return (stats, maps, jewellery);
    }
}

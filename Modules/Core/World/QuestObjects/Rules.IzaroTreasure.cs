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
            if (type == SilverPrefix + "SkillGems")
                Add(drops.GemDrop(level, rng, context: context));
            else if (type == SilverPrefix + "Unique1")
                Add(drops.UniqueDrop(level, rng, itemLevel: itemLevel, inMap: false, context: context));
            else if (type == SilverPrefix + "CorruptedVaal")
            {
                if (drops.GemDrop(level, rng, context: context) is { } gemDrop)
                    Add(gemDrop with { Item = gemDrop.Item with { Corrupted = true } });
            }
            else if (S(Stat.ChestGemsDropWithExperience) != 0)
            {
                if (drops.GemDrop(level, rng, context: context) is not { } drop) continue;
                var item = drop.Item;
                if (catalog.Gem(drop.Type) is { MaxLevel: > 1, Thresholds.Count: > 0 } gem)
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
            Add(drops.UniqueDrop(level, rng, itemLevel: itemLevel, inMap: false, context: context));
        for (int i = 0; i < S(Stat.ChestDropAdditionalUniqueMaps); i++)
            Add(drops.UniqueMapDrop(level, rng, itemLevel, context));
        for (int i = 0; jewellery && i < S(Stat.ChestDropAdditionalNumberOfUniquesOfDropPoolTypes); i++)
            Add(drops.UniqueDrop(level, rng, t => t.Class is "Ring" or "Amulet" or "Belt", itemLevel: itemLevel, inMap: false, context: context));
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
                Add(new(rolls.Roll(item, ItemRarity.Magic, rng) with { Identified = false }, basis));
            }
        }

        int quality = Math.Clamp(S(Stat.ChestDroppedItemsHaveQualityPct), 0, 20);
        int extra = S(Stat.DroppedItemsHaveAdditionalSockets);
        bool linked = S(Stat.DroppedItemsAreFullyLinked) != 0;
        bool identify = S(Stat.ChestItemsDropIdentified) != 0;
        bool corrupt = S(Stat.DroppedItemsAreCorrupted) != 0;
        if (identify || quality > 0 || extra > 0 || linked)
        {
            for (int i = 0; i < rolled.Count; i++)
            {
                var drop = rolled[i];
                var item = drop.Item;
                bool equipment = ItemDrops.EquipmentClasses.Contains(drop.Type.Class);
                if (identify && !item.Identified) item = item with { Identified = true };
                if (quality > item.Quality
                    && (equipment || catalog.Gem(drop.Type) is not null || drop.Type.Class.EndsWith("Flask", StringComparison.Ordinal)))
                    item = item with { Quality = (byte)quality };
                if (extra > 0 && CanAddIzaroChestSockets(catalog, item, drop.Type, out bool noWhite, out bool allLinked))
                {
                    int capacity = CurrencyEffects.LocalSocketCapacity(item, drop.Type, catalog.Mods);
                    int count = Math.Min(item.Sockets.Count + extra, capacity);
                    if (count > item.Sockets.Count)
                    {
                        var sockets = item.Sockets.ToList();
                        while (sockets.Count < count)
                            sockets.Add(new(SocketColours.Roll(catalog.Requirements(drop.Type), item.ItemLevel, item.Quality, rng, noWhite: noWhite)));
                        IReadOnlyList<byte> links = allLinked ? [(byte)count] : ItemCatalog.RollSocketLinks(count, rng);
                        item = item with { Sockets = sockets, Links = links };
                    }
                }
                if (linked && equipment && drop.Type.Components.Contains("Sockets") && item.Sockets.Count > 1
                    && drop.Type.Id != AbyssJewels.StygianVise && ItemCatalog.ResonatorSockets(drop.Type) == 0)
                {
                    int ordinary = item.Sockets.Count(s => s.Colour != SocketColour.Abyss);
                    int abyss = item.Sockets.Count - ordinary;
                    if (ordinary > 1)
                    {
                        var links = new List<byte>(1 + abyss) { (byte)ordinary };
                        for (int a = 0; a < abyss; a++) links.Add(1);
                        item = item with { Links = links };
                    }
                }
                rolled[i] = drop with { Item = item };
            }
        }
        if (corrupt) CorruptDrops(player, rolled, 100, rng);
        return rolled;
    }

    static bool CanAddIzaroChestSockets(ItemCatalog catalog, Item item, ItemCatalog.BaseType type, out bool noWhite, out bool allLinked)
    {
        noWhite = false;
        allLinked = false;
        if (item.Sockets.Count == 0 || !type.Components.Contains("Sockets")
            || !ItemDrops.EquipmentClasses.Contains(type.Class)
            || type.HasOneSocket || type.Id == AbyssJewels.StygianVise
            || ItemCatalog.ResonatorSockets(type) > 0)
            return false;
        if (item.Rarity == ItemRarity.Unique && type.Id == "Metadata/Items/Armours/BodyArmours/BodyInt1"
            && !item.Mods.Any(m => m.Section == ModSection.Explicit))
            return false;
        var local = ItemModStats.Local(item, catalog.Mods);
        if (local.ContainsKey(Stat.LocalHasNoSockets) || local.ContainsKey(Stat.LocalHasXSockets)
            || local.ContainsKey(Stat.LocalHasXAbyssSockets) || local.ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets)
            || local.ContainsKey(Stat.LocalOneSocketEachColourOnly) || local.ContainsKey(Stat.LocalSixLinkedWhiteSockets)
            || local.ContainsKey(Stat.LocalSixLinkedRandomSockets) || local.ContainsKey(Stat.LocalAllSocketsAreWhite))
            return false;
        noWhite = local.ContainsKey(Stat.LocalSocketsCannotBeWhite);
        allLinked = local.ContainsKey(Stat.LocalAllSocketsLinked);
        return true;
    }

    static (Dictionary<uint, int> Stats, bool Maps, bool Jewellery) IzaroChestBonuses(ItemCatalog catalog, string type, Random rng)
    {
        var stats = new Dictionary<uint, int>();
        bool maps = false, jewellery = false;
        if (ClientTables.TableOrEmpty("Chests").First("Id", type) is { } chest)
        {
            foreach (int key in chest.Ints("ModsKeys"))
            {
                if (catalog.Mods.Row(key) is not { } mod) continue;
                maps |= mod.Id is "ChestItemLevelIzaroImplicitMaps" or "ChestDropMapsUniqueIzaro";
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

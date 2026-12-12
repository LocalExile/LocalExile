using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

static class HeistRewards
{
    public static ItemCatalog.BaseType? Objective(Player p, HeistContractPlan plan) =>
        plan.Blueprint ? null : ItemsFor(p).Row(ClientTables.Table("HeistObjectives")[plan.Objective].Int("BaseItemType"));

    public static Item ContractTarget(Player p, HeistContractPlan plan)
    {
        var type = Objective(p, plan)!;
        var target = ItemCatalog.Create(type) with { ItemLevel = plan.AreaLevel };
        if (plan.Quest is { Index: not 0 } || !type.Components.Contains("HeistObjective")) return target;
        float scale = (float)ClientTables.Table("HeistConstants")[5].Real("Value");
        float value = (float)ClientTables.Table("HeistObjectives")[plan.Objective].Real("ValueMulti");
        float baseValue = (float)ClientTables.Table("HeistBalancePerLevel")[plan.AreaLevel - 1].Real("__col18");
        int quantity = (int)((1 + (plan.Wing.Jobs[0].Level - 1) * scale) * value * baseValue
            * (100 + HeistCrew.Bonus(p, plan, Stat.MapHeistContractPrimaryTargetValuePlusPctFinal)) / 100f);
        Span<byte> payload = stackalloc byte[3];
        payload[0] = plan.AreaLevel;
        BinaryPrimitives.WriteInt16LittleEndian(payload[1..], (short)Math.Clamp(quantity, 1, short.MaxValue));
        return target with { ContentData = new Dictionary<string, string> { [Item.HeistObjectiveContentKey] = Convert.ToHexString(payload) } };
    }

    public static async Task Sold(Player p, IReadOnlyList<InventoryItem> offered, IReadOnlyList<Item> rewards)
    {
        const int escapedTrial = 738, soldUrn = 798;
        if (!p.Character.LeagueQuestFlags.Contains(escapedTrial) || p.Character.LeagueQuestFlags.Contains(soldUrn)
            || !rewards.Any(i => ItemsFor(p).ByHash(i.TypeHash)?.Id == HeistTables.HeistCoinPath)) return;
        var urn = ClientTables.Table("HeistObjectives")[0].Int("BaseItemType");
        if (offered.Any(i => i.Item.ContentData?.ContainsKey(Item.HeistObjectiveContentKey) == true
            && ItemsFor(p).ByHash(i.Item.TypeHash)?.Row == urn))
            await SetLeagueQuestFlags(p, [soldUrn]);
    }

    public static void SellObjective(VendorRecipeContext sale)
    {
        foreach (var entry in sale.Offered)
        {
            if (entry.Item.ContentData?.GetValueOrDefault(Item.HeistObjectiveContentKey) is not { Length: 6 } value
                || !entry.Item.Components.Contains("HeistObjective") || !value.All(char.IsAsciiHexDigit)
                || sale.Catalog.Find(HeistTables.HeistCoinPath) is not { } markers) continue;
            var bytes = Convert.FromHexString(value);
            int count = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(1));
            if (bytes[0] != entry.Item.ItemLevel || count < 1 || !sale.TryConsume(entry.Id)) continue;
            while (count > 0)
            {
                ushort stack = (ushort)Math.Min(count, Math.Max(1, (int)markers.MaxStack));
                sale.AddReward(ItemCatalog.Create(markers) with { StackSize = stack }, "Heist objective");
                count -= stack;
            }
        }
    }

    // Blueprint enchantments constrain one display. Within a family, use the registered
    // item and unique pools. The server's relative weights between families are unknown.
    static readonly (uint Stat, string Kind)[] Themes =
    [
        (Stat.HeistBlueprintRewardAlwaysUnique, "Replica"),
        (Stat.HeistBlueprintRewardAlwaysExperimented, "Experimented"),
        (Stat.HeistBlueprintRewardAlwaysEnchantedEquipment, "Enchanted"),
        (Stat.HeistBlueprintRewardAlwaysCurrencyOrScarab, "CurrencyOrScarab"),
        (Stat.HeistBlueprintRewardAlwaysTrinket, "Trinket"),
    ];

    public static Item Curio(Player p, HeistContractPlan plan, int display, Random rng)
    {
        string? theme = display == 0 ? Themes.FirstOrDefault(k => HeistCrew.Bonus(p, plan, k.Stat) > 0).Kind : null;
        string kind = theme ?? Themes[rng.Next(Themes.Length)].Kind;
        return Roll(p, plan.AreaLevel, kind, rng) ?? Currency(p, plan.AreaLevel, rng);
    }

    static Item Currency(Player p, int level, Random rng) =>
        DropsFor(p).CurrencyDrop(level, rng, excludeScrolls: true)?.Item
            ?? ItemCatalog.Create(ItemsFor(p).Find("Metadata/Items/Currency/CurrencyUpgradeToRare")!);

    static Item? Unique(Player p, int level, Random rng, bool replica)
    {
        var uniques = UniquesFor(p);
        var drops = DropsFor(p);
        var catalog = ItemsFor(p);
        var pool = uniques.All.Where(u => (replica ? u.Name.StartsWith("Replica ", StringComparison.Ordinal)
            : !u.EncounterOnly && drops.IsDropEligibleUnique(u, level))
            && catalog.Find(u.BaseTypeId) is { Supported: true } type && type.DropLevel <= level).ToArray();
        for (int i = 0; pool.Length > 0 && i < 10; i++)
        {
            var selected = replica ? pool[rng.Next(pool.Length)] : drops.PickUnique(pool, rng);
            if (selected is not null && uniques.Create(selected, rng) is { } unique)
                return unique with { ItemLevel = (byte)level };
        }
        return null;
    }

    static Item? Roll(Player p, int level, string kind, Random rng)
    {
        var catalog = ItemsFor(p);
        var drops = DropsFor(p);
        var rolls = RollsFor(p);
        if (kind == "Replica") return Unique(p, level, rng, true) ?? Unique(p, level, rng, false);
        if (kind == "Uniques") return Unique(p, level, rng, false);
        if (kind == "DivinationCards") return drops.Card(rng, level)?.Item;
        if (kind == "CurrencyOrScarab")
        {
            if (rng.Next(2) == 0 && drops.Scarab(rng, level) is { } scarab) return scarab.Item;
            if (rng.Next(4) == 0 && catalog.Find("Metadata/Items/Currency/CurrencyHeist"
                + (rng.Next(2) == 0 ? "Armour" : "Weapon") + "Enchant") is { Supported: true } orb)
                return ItemCatalog.Create(orb);
            return Currency(p, level, rng);
        }
        if (kind is "Currency" or "Generic") return Currency(p, level, rng);
        if (kind is "Jewellery" or "Trinkets") kind = "Jewellery";
        if (kind == "Weapons") kind = "Weapon";
        string map = $"Metadata/Items/Maps/MapKeyTier{Math.Clamp(level - 67, 1, 16)}";
        // Retired reward types can still occur on an existing item. Avoid spawning
        // non-functional prophecies, retired coins or legacy itemised organs.
        bool Eligible(ItemCatalog.BaseType t) => t.Supported && t.DropLevel <= level && kind switch
        {
            "Experimented" => t.Tags.Contains("experimental_base"),
            "Enchanted" => (t.Components.Contains("Weapon") || t.Class == "Body Armour") && ItemDrops.Droppable(t),
            "Trinket" => t.Id == "Metadata/Items/Trinkets/Trinket1",
            "Gems" => t.Id.StartsWith("Metadata/Items/Gems/SkillGem", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            "Maps" => t.Id == map,
            "Gold" or "Perandus" => t.Id == "Metadata/Items/Currency/GoldCoin",
            "Jewellery" => t.Class is "Amulet" or "Belt" or "Ring" && ItemDrops.Droppable(t),
            "Jewels" => t.Class == "Jewel" && ItemDrops.Droppable(t),
            "Abyss" => t.Class == "AbyssJewel",
            "Weapon" => t.Components.Contains("Weapon") && ItemDrops.Droppable(t),
            "Armour" => t.Id.StartsWith("Metadata/Items/Armours/", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            "Essences" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal),
            "Fragments" => t.Id.StartsWith("Metadata/Items/MapFragments/CurrencyVaalFragment1_", StringComparison.Ordinal),
            "Blight" => t.Id.StartsWith("Metadata/Items/Currency/Mushrune", StringComparison.Ordinal),
            "Fossils" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyDelveCrafting", StringComparison.Ordinal),
            "Talismans" => t.Id.StartsWith("Metadata/Items/Amulets/Talisman", StringComparison.Ordinal),
            "Harbinger" => t.Id is "Metadata/Items/Currency/CurrencyUpgradeMapTier" or "Metadata/Items/Currency/CurrencyRerollUnique",
            "Legion" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyLegion", StringComparison.Ordinal)
                && t.Id.EndsWith("Shard", StringComparison.Ordinal),
            "Metamorphosis" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyJewelleryQuality", StringComparison.Ordinal),
            "Prophecies" or "StackedDecks" => t.Id == "Metadata/Items/DivinationCards/DivinationCardDeck",
            "Corrupted" => t.Id == "Metadata/Items/Currency/CurrencyCorrupt",
            "QualityCurrency" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyUpgradeQuality", StringComparison.Ordinal),
            "Delirium" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyAfflictionOrb", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            _ => false,
        };
        var types = catalog.All.Where(Eligible).ToArray();
        for (int i = 0; i < 6 && types.Length != 0; i++)
        {
            var type = types[rng.Next(types.Length)];
            var item = ItemCatalog.Create(type) with { ItemLevel = (byte)level };
            if (kind is "Gold" or "Perandus")
                return item with { StackSize = (ushort)Math.Clamp(level, 1, (int)type.MaxStack) };
            if (kind is "Armour" or "Weapon" or "Jewellery" or "Jewels" or "Abyss" or "Talismans"
                or "Enchanted" or "Experimented" or "Trinket")
            {
                item = rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = true };
                if (kind == "Enchanted")
                {
                    if (HeistEnchantments.Roll(catalog, type, item, rng) is { } enchanted) return enchanted;
                    continue;
                }
                if (kind is "Talismans" or "Trinket") item = item with { Corrupted = true };
            }
            return item;
        }
        return null;
    }

    public static async Task Chest(Player p, HeistContractPlan plan, string kind, int x, int y)
    {
        if (kind.StartsWith("HardMode", StringComparison.Ordinal)) kind = kind["HardMode".Length..];
        var rng = AreaRng(p);
        int Get(uint stat) => HeistCrew.Bonus(p, plan, stat);
        if (rng.Next(100) < Get(Stat.MapHeistContractChestNoRewardsPctChance)) return;
        var item = Roll(p, plan.AreaLevel, kind, rng) ?? Currency(p, plan.AreaLevel, rng);
        uint doubleStat = kind switch
        {
            "Currency" or "QualityCurrency" => Stat.HeistChestsDoubleCurrencyPct,
            "Maps" => Stat.HeistChestsDoubleMapsPct,
            "Uniques" => Stat.HeistChestsDoubleUniquesPct,
            "Essences" => Stat.HeistChestsDoubleEssencesPct,
            "DivinationCards" or "StackedDecks" => Stat.HeistChestsDoubleDivinationCardsPct,
            "Fragments" => Stat.HeistChestsDoubleMapFragmentsPct,
            "Jewels" or "Abyss" => Stat.HeistChestsDoubleJewelsPct,
            _ => 0,
        };
        int count = rng.Next(100) < Get(Stat.ChanceForDoubleItemsFromHeistChestsPct) ? 2 : 1;
        if (doubleStat != 0 && rng.Next(100) < Get(doubleStat)) count *= 2;
        for (int i = 0; i < count; i++)
        {
            var ground = new WorldItemObject(x, y, item);
            var id = p.Instance.Ground.Add(ground, p);
            await SendGroundItem(p, id, ground, $"Heist {kind} chest drops {ItemsFor(p).ByHash(item.TypeHash)?.Name}", justDropped: true);
        }
    }
}

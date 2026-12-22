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
        float job = 1 + (plan.Wing.Jobs[0].Level - 1) * scale;
        int increased = HeistCrew.Bonus(p, plan, Stat.HeistContractPrimaryTargetValuePlusPct);
        int more = HeistCrew.Bonus(p, plan, Stat.MapHeistContractPrimaryTargetValuePlusPctFinal);
        return Price(target, job * value, increased, more);
    }

    static Item Price(Item target, float multiplier, int increased = 0, int more = 0)
    {
        float price = multiplier * (float)ClientTables.Table("HeistBalancePerLevel")[target.ItemLevel - 1].Real("__col18");
        if (increased != 0) price *= Math.Max(0, 100 + increased) / 100f;
        int quantity = (int)(price * (100 + more) / 100f);
        Span<byte> payload = stackalloc byte[3];
        payload[0] = target.ItemLevel;
        BinaryPrimitives.WriteInt16LittleEndian(payload[1..], (short)Math.Clamp(quantity, 1, short.MaxValue));
        return target with { ContentData = new Dictionary<string, string> { [Item.HeistObjectiveContentKey] = Convert.ToHexString(payload) } };
    }

    // Tullina's perk names secret reward rooms. A bonus chest in that room cannot
    // roll a second target. The six unnamed clients are the only sellable targets
    // outside the regular contract pool. Their equal weights are inferred.
    static Item? SecondaryTarget(Player p, HeistContractPlan plan, int room, Random rng)
    {
        int chance = HeistCrew.Bonus(p, plan, Stat.HeistContractGenerateSecondaryObjectivesChancePct);
        if (chance <= 0 || !p.Instance.SetState($"Heist.secondary.{plan.WingIndex}.{room}")
            || !RandomRolls.Chance(chance, 100, rng)) return null;
        var pool = ClientTables.Table("HeistObjectives").Where(row =>
            row.Real("ValueMulti") > 0 && string.IsNullOrEmpty(row.TextOrNull("Client"))).ToArray();
        if (pool.Length == 0) return null;
        var row = pool[rng.Next(pool.Length)];
        if (ItemsFor(p).Row(row.Int("BaseItemType")) is not { Supported: true } type
            || !type.Components.Contains("HeistObjective")) return null;
        return Price(ItemCatalog.Create(type) with { ItemLevel = plan.AreaLevel }, (float)row.Real("ValueMulti"));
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

    // 3.29 blueprint enchantments apply to every target. The world table is
    // keyed by display name, with weights measured across 29,287 observations.
    static readonly (uint Stat, string Kind)[] Themes =
    [
        (Stat.HeistBlueprintRewardAlwaysUnique, "Replica"),
        (Stat.HeistBlueprintRewardAlwaysExperimented, "Experimented"),
        (Stat.HeistBlueprintRewardAlwaysEnchantedEquipment, "Enchanted"),
        (Stat.HeistBlueprintRewardAlwaysCurrencyOrScarab, "CurrencyOrScarab"),
        (Stat.HeistBlueprintRewardAlwaysTrinket, "Trinket"),
    ];

    static string? Theme(string? category) => category switch
    {
        "Replica Unique" => "Replica",
        "Curio Replacement" => "Unique",
        "Experimented Base - Weapon" or "Experimented Base - Shield" or "Experimented Base - Jewellery" => "Experimented",
        "Enchant" => "Enchanted",
        "Trinket" => "Trinket",
        "Rare currency" or "Common currency stack" or "Heist exclusive currency" or "Scarab (stack of 1)" => "CurrencyOrScarab",
        _ => null,
    };

    // The blueprint names its reward family in HeistAreas.Reward (RewardHardmode
    // in Ruthless): ClientStrings such as "Thieves' Trinkets or Currency". The
    // themes are read from the words of that text.
    static string[] AreaThemes(Player p, HeistContractPlan plan)
    {
        var area = ClientTables.Table("HeistAreas")[plan.Biome];
        string text = ClientTables.Table("ClientStrings")[area.Int(LeagueFor(p).HardMode ? "RewardHardmode" : "Reward")].Text("Text") ?? "";
        return new (string Word, string Kind)[]
        {
            ("Enchanted", "Enchanted"), ("Trinket", "Trinket"), ("Currency", "CurrencyOrScarab"),
            ("Replica", "Replica"), ("Experimented", "Experimented"),
        }.Where(k => text.Contains(k.Word, StringComparison.OrdinalIgnoreCase)).Select(k => k.Kind).ToArray();
    }

    public static Item Curio(Player p, HeistContractPlan plan, int display, Random rng) =>
        RollCurioOffer(p, plan, display, rng).Item;

    /// <summary>Rolls a Grand Heist Blueprint curio offer along with its catalog base type, category, and label.</summary>
    public static HeistCurioOffer RollCurioOffer(Player p, HeistContractPlan plan, int display, Random rng)
    {
        var catalog = ItemsFor(p);
        string? theme = Themes.FirstOrDefault(k => HeistCrew.Bonus(p, plan, k.Stat) > 0).Kind;
        // Estimated: a blueprint implicit outside the area's family still wins
        // (no client rule found). Heist uniques ("Curio Replacement") replace
        // the display in any family.
        string[] themes = theme != null ? [theme] : AreaThemes(p, plan);
        if (LootConstants.RewardPool("heist_curios") is { } pool)
        {
            var choices = pool.Where(r => themes.Length == 0 || Theme(r.Notes) is { } t
                && (themes.Contains(t) || theme == null && t == "Unique")).ToList();
            while (choices.Count > 0)
            {
                double pick = rng.NextDouble() * choices.Sum(c => c.Weight);
                int i = 0;
                while (i + 1 < choices.Count && (pick -= choices[i].Weight) >= 0) i++;
                var row = choices[i];
                if (Recorded(p, plan.AreaLevel, row.EntryId, row.Notes, rng) is { } item)
                {
                    var bt = catalog.ByHash(item.TypeHash);
                    string category = row.Notes switch
                    {
                        "Curio Replacement" => "Heist Unique",
                        { Length: > 0 } s => s,
                        _ => Theme(row.Notes) ?? "Curio",
                    };
                    string label = Theme(row.Notes) is "Replica" or "Unique"
                        ? (row.Notes == "Replica Unique" ? "Replica " + row.EntryId : row.EntryId)
                        : bt?.Name ?? row.EntryId;
                    return new HeistCurioOffer(item, bt, category, label);
                }
                choices.RemoveAt(i);
            }
        }
        string fallbackKind = themes.Length > 0 ? themes[rng.Next(themes.Length)] : Themes[rng.Next(Themes.Length)].Kind;
        var rolled = Roll(p, plan.AreaLevel, fallbackKind, rng);
        if (rolled is not null)
        {
            var bt = catalog.ByHash(rolled.TypeHash);
            string category = fallbackKind switch
            {
                "Replica" => "Replica Unique",
                "Uniques" => "Heist Unique",
                "CurrencyOrScarab" => bt?.Id.StartsWith("Metadata/Items/Currency/", StringComparison.Ordinal) == true
                    ? "Rare currency" : "Scarab (stack of 1)",
                _ => fallbackKind,
            };
            return new HeistCurioOffer(rolled, bt, category, bt?.Name ?? fallbackKind);
        }
        var currency = Currency(p, plan.AreaLevel, rng);
        var currencyType = catalog.ByHash(currency.TypeHash);
        return new HeistCurioOffer(currency, currencyType, "Rare currency", currencyType?.Name ?? "Currency");
    }

    static Item? Recorded(Player p, byte level, string name, string? category, Random rng)
    {
        var catalog = ItemsFor(p);
        switch (Theme(category))
        {
            case "Replica":
            case "Unique":
                string unique = category == "Replica Unique" ? "Replica " + name : name;
                var uniques = UniquesFor(p);
                return uniques.Find(unique) is { } selected && UniqueCatalog.NameKey(selected.Name) == UniqueCatalog.NameKey(unique)
                    && catalog.Find(selected.BaseTypeId) is { Supported: true } type && type.DropLevel <= level
                    && uniques.Create(selected, rng) is { } item
                    ? item with { ItemLevel = level, Identified = true } : null;
            case "Experimented":
                var experiment = catalog.All.FirstOrDefault(t => t.Supported && t.Name == name
                    && t.DropLevel <= level && t.Tags.Contains("experimental_base"));
                return experiment == null ? null : Gear(p, experiment, level, rng);
            case "Enchanted":
                return Roll(p, level, name == "Enchant Weapon" ? "EnchantWeapon"
                    : name == "Enchant Armor - Multimod" ? "EnchantMulti" : "EnchantBody", rng);
            case "Trinket":
                return Roll(p, level, "Trinket", rng);
            case "CurrencyOrScarab":
                if (name == "Scarab") return DropsFor(p).Scarab(rng, level)?.Item;
                var currency = catalog.All.FirstOrDefault(t => t.Name == name && t.Supported && t.DropLevel <= level
                    && t.Id.StartsWith("Metadata/Items/Currency/", StringComparison.Ordinal));
                if (currency is null || currency.Id == CurrencyEffects.CartographersChisel) return null;
                // The records count stacks but do not list their sizes.
                int count = category == "Common currency stack" ? Math.Min(currency.MaxStack, rng.Next(2, 6)) : 1;
                return ItemCatalog.Create(currency) with { StackSize = (ushort)Math.Max(1, count) };
            default:
                return null;
        }
    }

    static Item? Gear(Player p, ItemCatalog.BaseType type, byte level, Random rng)
    {
        // Roll the sockets before any Heist enchant changes their count, colours or links.
        var (sockets, links) = ItemsFor(p).DropSockets(type, level, rng);
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = level };
        var rare = RollsFor(p).Roll(item, ItemRarity.Rare, rng);
        return rare.Rarity == ItemRarity.Rare && rare.Mods.Any(m => m.Section == ModSection.Explicit)
            ? rare with { Identified = true } : null;
    }

    static Item Currency(Player p, int level, Random rng) =>
        DropsFor(p).CurrencyDrop(level, rng, excludeScrolls: true)?.Item
            ?? ItemCatalog.Create(ItemsFor(p).Find("Metadata/Items/Currency/CurrencyUpgradeToRare")!);

    static Item? Unique(Player p, int level, Random rng, bool replica, bool valuable = false)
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
            // "More valuable" has no client tier threshold. Use the rarer of
            // two eligible rolls, measured by the existing unique weights.
            if (valuable && selected is not null && drops.PickUnique(pool, rng) is { } alternate
                && drops.UniqueWeight(alternate.Name) < drops.UniqueWeight(selected.Name)) selected = alternate;
            if (selected is not null && uniques.Create(selected, rng) is { } unique)
                return unique with { ItemLevel = (byte)level };
        }
        return null;
    }

    static Item? Roll(Player p, int level, string kind, Random rng)
    {
        var catalog = ItemsFor(p);
        var drops = DropsFor(p);
        if (kind == "Replica") return Unique(p, level, rng, true) ?? Unique(p, level, rng, false);
        if (kind == "Uniques") return Unique(p, level, rng, false);
        if (kind == "DivinationCards") return drops.Card(rng, level)?.Item;
        // A gem chest uses the league drop pool. The SkillGem prefix includes boss-only and retired skills.
        if (kind == "Gems") return drops.GemDrop(level, rng, context: DropContext.Container(p.Layout.Id))?.Item;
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
        bool Eligible(ItemCatalog.BaseType t) => t.Supported && t.DropLevel <= level
            && !t.Id.EndsWith("Gamble", StringComparison.Ordinal) && kind switch
        {
            "Experimented" => t.Tags.Contains("experimental_base"),
            "EnchantBody" or "EnchantMulti" => t.Class == "Body Armour" && ItemDrops.Droppable(t),
            "EnchantWeapon" => t.Components.Contains("Weapon") && ItemDrops.Droppable(t),
            "Enchanted" => (t.Components.Contains("Weapon") || t.Class == "Body Armour") && ItemDrops.Droppable(t),
            "Trinket" => t.Id == "Metadata/Items/Trinkets/Trinket1",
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
            "Fossils" or "Delve" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyDelveCrafting", StringComparison.Ordinal),
            "Talismans" => t.Id.StartsWith("Metadata/Items/Amulets/Talisman", StringComparison.Ordinal),
            "Harbinger" => t.Id is "Metadata/Items/Currency/CurrencyUpgradeMapTier" or "Metadata/Items/Currency/CurrencyRerollUnique",
            "Legion" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyLegion", StringComparison.Ordinal)
                && t.Id.EndsWith("Shard", StringComparison.Ordinal),
            "Metamorphosis" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyJewelleryQuality", StringComparison.Ordinal),
            "Prophecies" or "StackedDecks" => t.Id == "Metadata/Items/DivinationCards/DivinationCardDeck",
            "Corrupted" => t.Id == "Metadata/Items/Currency/CurrencyCorrupt",
            "QualityCurrency" => t.Id is "Metadata/Items/Currency/CurrencyWeaponQuality"
                or "Metadata/Items/Currency/CurrencyArmourQuality" or "Metadata/Items/Currency/CurrencyGemQuality"
                or "Metadata/Items/Currency/CurrencyFlaskQuality",
            "Delirium" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyAfflictionOrb", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            _ => false,
        };
        var types = catalog.All.Where(Eligible).ToArray();
        // Scarabs have class MapFragment. HeistChestRewardTypes has a Fragments
        // room but no separate scarab room. Infer one slot in the fragment pool
        // for the weighted scarab draw, replacing the fragment on success.
        if (kind == "Fragments" && level >= 68 && rng.Next(types.Length + 1) == 0
            && drops.Scarab(rng, level, null, null, DropContext.Container(p.Layout.Id)) is { } rolled)
            return rolled.Item with { ItemLevel = (byte)level };
        for (int i = 0; i < 6 && types.Length != 0; i++)
        {
            var type = types[rng.Next(types.Length)];
            var item = ItemCatalog.Create(type) with { ItemLevel = (byte)level };
            // Estimated: no client or retail source; the gold stack size is the area level.
            if (kind is "Gold" or "Perandus")
                return item with { StackSize = (ushort)Math.Clamp(level, 1, (int)type.MaxStack) };
            if (kind is "Armour" or "Weapon" or "Jewellery" or "Jewels" or "Abyss" or "Talismans"
                or "Enchanted" or "EnchantBody" or "EnchantMulti" or "EnchantWeapon" or "Experimented" or "Trinket")
            {
                if (Gear(p, type, (byte)level, rng) is not { } rare) continue;
                item = rare;
                if (kind.StartsWith("Enchant", StringComparison.Ordinal))
                {
                    bool? multiple = kind switch { "EnchantBody" => false, "EnchantMulti" => true, _ => null };
                    if (HeistEnchantments.Roll(catalog, type, item, rng, multiple) is { } enchanted) return enchanted;
                    continue;
                }
                if (kind is "Talismans" or "Trinket") item = item with { Corrupted = true };
            }
            return item;
        }
        return null;
    }

    // The currency's drop level and rogue gear weights are data. The rate per kill and the Marker stack curve are
    // estimates, kept in loot_constants. Retail drops Markers from monsters in map areas excluding Heist areas only
    // while the map has a Smuggler's Cache (the Heist encounter enables Marker drops in that map); campaign monsters
    // and maps without the encounter do not drop them. Check map blocking before adding the stack, so trinkets can
    // only duplicate real drops.
    const string SmugglersCacheContent = "smugglers-cache";
    static readonly LootConstant MapMarkerRate = new("heist.marker.map_monster.rate", 0.03),
        MapMarkerStackMin = new("heist.marker.map_monster.stack_min", 5),
        MapMarkerStackMax = new("heist.marker.map_monster.stack_max", 10),
        MapMarkerStackPerLevel = new("heist.marker.map_monster.stack_per_level_divisor", 3);
    const int MaxMapMarkerStack = 1_000_000;

    static int BoundedMarkerSetting(double value)
    {
        if (!double.IsFinite(value) || value <= 0) return 0;
        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return rounded >= MaxMapMarkerStack ? MaxMapMarkerStack : (int)rounded;
    }

    public static void MonsterLoot(DropRoll roll)
    {
        var p = roll.Player;
        var monster = roll.Monster;
        if (roll.Cancel || roll.Quantity <= 0) return;
        if (HeistTables.MissionAreaHashes.Contains(p.Layout.Hash))
        {
            if (HeistTrip.WingAt(p, (monster.X, monster.Y)) is not { } plan) return;
            int Bonus(uint stat) => HeistCrew.Bonus(p, plan, stat);
            roll.Quantity *= Math.Max(0, 1 + Bonus(Stat.HeistItemQuantityPlusPct) / 100d);
            roll.Rarity *= Math.Max(0, 1 + Bonus(Stat.HeistItemRarityPlusPct) / 100d);
            if (Bonus(Stat.MapHeistContractNpcItemsCannotDrop) != 0) return;
            var random = AreaRng(p);
            // Estimated: no published rogue gear drop rate; 5% of the currency rate.
            double chance = CurrencyDropExpected(monster.Rarity) * roll.Quantity * 0.05
                * (1 + HeistTrinket.Bonus(p, Stat.HeistItemQuantityPlusPct) / 100d);
            if (random.NextDouble() < chance && DropsFor(p).RewardPoolDrop("heist_rogue_gear", plan.AreaLevel, random,
                t => t.Components.Contains("HeistEquipment")) is { } drop)
            {
                double rarity = roll.Rarity * (1 + HeistTrinket.Bonus(p, Stat.HeistItemRarityPlusPct) / 100d);
                var chances = ItemDrops.WithIncreasedRarity(ItemDrops.RarityChances(monster.Rarity), 0, rarity);
                var quality = random.NextDouble() < chances.Rare ? ItemRarity.Rare
                    : random.NextDouble() < chances.Magic ? ItemRarity.Magic : ItemRarity.Normal;
                roll.Made.Add(quality == ItemRarity.Normal ? drop.Item : RollsFor(p).Roll(drop.Item, quality, random));
            }
            return;
        }

        if (monster.Level < 48 || !MapDevices.IsMapArea(p.Layout.Hash)
            || !GameEvents.AreaHasContent(p, SmugglersCacheContent)) return;
        var rng = AreaRng(p);
        if (rng.NextDouble() >= CurrencyDropExpected(monster.Rarity) * roll.Quantity * MapMarkerRate.Value
            * ItemDrops.DropPenaltyMultiplier(p.Pools.Level, monster.Level)) return;
        var stats = p.Instance.AreaStats(() => AreaLeagueStats(p));
        if (stats.GetValueOrDefault(Stat.MapDisableHeistCoinContractBlueprintDrops) != 0
            || ItemsFor(p).Find(HeistTables.HeistCoinPath) is not { Supported: true } coin || coin.DropLevel > monster.Level) return;
        int min = BoundedMarkerSetting(MapMarkerStackMin.Value);
        int max = Math.Max(min, BoundedMarkerSetting(MapMarkerStackMax.Value));
        int perLevel = Math.Max(1, BoundedMarkerSetting(MapMarkerStackPerLevel.Value));
        long baseCount = min + rng.NextInt64((long)max - min + 1);
        long extra = Math.Max(0L, (long)(monster.Level - coin.DropLevel) / perLevel);
        long percent = Math.Max(0L, 100L + stats.GetValueOrDefault(Stat.HeistCoinsFromMonstersPlusPct));
        long scaled = (baseCount + extra) * percent / 100L;
        int count = (int)Math.Clamp(scaled, 0, MaxMapMarkerStack);
        if (count > 0) roll.Stacks.Add((coin.Id, count));
    }

    // Estimated from retail samples (15 chests opened on 3.29, 2026-12): the client has no
    // count column. A side chest gave 1-7 items of its kind; an essence or blight room
    // 4-5 of its kind plus 1-4 unidentified gear; an equipment room 8 unidentified gear;
    // a unique room 3+ uniques; a question-mark (Generic) room about 21 mixed drops.
    // Hard-mode chests keep one roll (no samples).
    static (int Themed, int Gear) ChestRolls(string kind, int? rewardRoom, bool hard, Random rng)
    {
        if (hard) return (1, 0);
        if (rewardRoom is null) return (rng.Next(1, 8), 0);
        return kind switch
        {
            "Generic" => (rng.Next(18, 25), 0),
            "Armour" or "Weapon" or "Weapons" => (rng.Next(6, 10), 0),
            _ => (rng.Next(3, 6), rng.Next(1, 5)),
        };
    }

    static int Scaled(int rolls, int quantity, Random rng)
    {
        long scaled = (long)rolls * quantity;
        return (int)(scaled / 100) + (rng.Next(100) < scaled % 100 ? 1 : 0);
    }

    static List<Item> ChestLoot(Player p, HeistContractPlan plan, string kind, int? rewardRoom, Random rng)
    {
        bool hard = kind.StartsWith("HardMode", StringComparison.Ordinal);
        if (hard) kind = kind["HardMode".Length..];
        int Get(uint stat) => HeistCrew.Bonus(p, plan, stat);
        int Combined(uint stat) => Get(stat) + HeistTrinket.Bonus(p, stat);
        if (rng.Next(100) < Get(Stat.MapHeistContractChestNoRewardsPctChance)) return [];

        var map = MapRunOf(p)?.Mods ?? MapMods.None;
        int quantity = Math.Max(0, 100 + map.Quantity + Combined(Stat.HeistItemQuantityPlusPct));
        int rarity = map.Rarity + Combined(Stat.HeistItemRarityPlusPct);
        var (themed, gear) = ChestRolls(kind, rewardRoom, hard, rng);
        int count = Scaled(themed, quantity, rng);
        var loot = new List<Item>();
        if (kind == "Generic" && rewardRoom.HasValue && !hard)
        {
            // The question-mark room rolls like any container, and its client implicit
            // (DelveChestTwoAdditionalRareImplicit) adds up to two rare items.
            foreach (var drop in DropsFor(p).Container(plan.AreaLevel, count, rarity, rng)) Keep(drop.Item);
            const int extra = 2; // chest_drop_additional_rare_items_up_to, Mods row 8744
            for (int i = rng.Next(extra + 1); i > 0; i--) Add(rng.Next(2) == 0 ? "Armour" : "Weapon");
        }
        else for (int i = 0; i < count; i++) Add(kind);
        for (int i = Scaled(gear, quantity, rng); i > 0; i--) Add(rng.Next(2) == 0 ? "Armour" : "Weapon");
        if (rewardRoom.HasValue)
            foreach (string extra in HeistTrinket.ExtraRewards(p, rng)) Add(extra);
        if (rng.Next(100) < Get(Stat.ChanceForDoubleItemsFromHeistChestsPct)) loot.AddRange(loot);
        if (rewardRoom is int room && SecondaryTarget(p, plan, room, rng) is { } target) loot.Add(target);
        return loot;

        void Add(string category)
        {
            byte level = plan.AreaLevel;
            var drops = DropsFor(p);
            Item? selected = category switch
            {
                "Uniques" => Unique(p, level, rng, false, rng.Next(100) < Combined(Stat.HeistChestsUniqueRarityPct)),
                "Generic" => drops.Container(level, 1, rarity, rng).FirstOrDefault()?.Item,
                _ => Roll(p, level, category, rng),
            };
            Keep(selected ?? Currency(p, level, rng));
        }

        void Keep(Item selected)
        {
            byte level = plan.AreaLevel;
            var drops = DropsFor(p);
            if (selected.Rarity == ItemRarity.Rare && !selected.Corrupted
                && rng.NextDouble() < ItemDrops.WithIncreasedRarity(ItemDrops.RarityChances(MonsterRarity.Rare), rarity).Unique
                && ItemsFor(p).ByHash(selected.TypeHash) is { } type)
                selected = drops.TryUnique(type, level, level, rng) ?? selected;
            // These modifiers describe the contained item, including generic
            // chests, fallback drops and extra rewards rolled by the trinket.
            int chance = ItemsFor(p).ByHash(selected.TypeHash) switch
            {
                { Class: "Map" or "MapKey" } => Get(Stat.HeistChestsDoubleMapsPct),
                { Class: "DivinationCard" } => Get(Stat.HeistChestsDoubleDivinationCardsPct),
                { Class: "MapFragment" } fragment => Get(fragment.Tags.Contains("scarab")
                    ? Stat.HeistChestsDoubleScarabsPct : Stat.HeistChestsDoubleMapFragmentsPct),
                { Class: "Jewel" or "AbyssJewel" } => Get(Stat.HeistChestsDoubleJewelsPct),
                { } t when HeistTrinket.BasicCurrency(t) => Combined(Stat.HeistChestsDoubleCurrencyPct),
                { } t when t.Tags.Contains("essence") => Get(Stat.HeistChestsDoubleEssencesPct),
                { } t when t.Tags.Contains("affliction_orb") => Get(Stat.HeistChestsDoubleDeliriumOrbsAndSplintersPct),
                { } t when t.Tags.Contains("mushrune") => Get(Stat.HeistChestsDoubleOilsPct),
                { } t when t.Tags.Contains("legion_splinter") => Get(Stat.HeistChestsDoubleLegionSplintersPct),
                { } t when t.Tags.Contains("breachstone_splinter") => Get(Stat.HeistChestsDoubleBreachSplintersPct),
                { } t when t.Tags.Contains("catalyst") => Get(Stat.HeistChestsDoubleCatalystsPct)
                    + Get(Stat.HeistChestsDoubleBlightedMapsAndCatalystsPct),
                _ => 0,
            };
            if (selected.Rarity == ItemRarity.Unique) chance += Get(Stat.HeistChestsDoubleUniquesPct);
            selected = AsRetail(selected);
            bool duplicate = rng.Next(100) < chance;
            foreach (var item in HeistTrinket.Chest(p, selected, rng))
            {
                loot.Add(item);
                if (duplicate) loot.Add(item);
            }
        }

        // Estimated from retail samples: chest gear (Contraband) drops unidentified,
        // gems at level 1 with 1-20% quality, essences in stacks of 1-2 and oils of 1-3.
        Item AsRetail(Item item)
        {
            var type = ItemsFor(p).ByHash(item.TypeHash);
            if (item.Rarity != ItemRarity.Normal && type is { Stackable: false } && ItemsFor(p).Gem(type) is null)
                return item with { Identified = false };
            if (type is not null && ItemsFor(p).Gem(type) is not null)
                return item with { Quality = (byte)rng.Next(1, 21) };
            if (type?.Tags.Contains("essence") == true || type?.Tags.Contains("mushrune") == true)
            {
                int most = type.Tags.Contains("essence") ? 2 : 3;
                return item with { StackSize = (ushort)Math.Clamp(rng.Next(1, most + 1), 1, Math.Max(1, (int)type.MaxStack)) };
            }
            return item;
        }
    }

    public static List<(uint Id, WorldItemObject Item, string Log)> PlaceChest(Player p, HeistContractPlan plan,
        string kind, int x, int y, int? rewardRoom, string? chestType = null)
    {
        if (!GameEvents.AllowsLoot(p) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return [];
        // Stage the complete roll before publishing. Disconnecting after the
        // first item cannot leave a consumed chest with only part of its loot.
        var instance = p.Instance;
        var loot = ChestLoot(p, plan, kind, rewardRoom, AreaRng(p));
        // The chest's loot goes through GameEvents.ChestDrops (kind "chest", the chest's type id), as other containers' does.
        if (chestType is { Length: > 0 })
        {
            var catalog = ItemsFor(p);
            var drops = loot.Where(item => catalog.ByHash(item.TypeHash) is not null)
                .Select(item => new ItemDrops.Drop(item, catalog.ByHash(item.TypeHash)!)).ToList();
            GameEvents.RunChestDrops(p, "chest", chestType, drops);
            loot = [.. drops.Select(drop => drop.Item), .. loot.Where(item => catalog.ByHash(item.TypeHash) is null)];
        }
        var pending = new List<(uint Id, WorldItemObject Item, string Log)>(loot.Count);
        foreach (var item in loot)
        {
            var ground = new WorldItemObject(x, y, item);
            uint id = instance.Ground.Add(ground, p);
            pending.Add((id, ground, $"Heist {kind} chest drops {ItemsFor(p).ByHash(ground.Item.TypeHash)?.Name}"));
        }
        return pending;
    }
}

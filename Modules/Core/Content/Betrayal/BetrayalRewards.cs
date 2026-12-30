using GameServer.Core.Protocol.Instance;
using GameServer.Core;
using static GameServer.Modules.Betrayal.BetrayalTables;
using Placed = (uint Id, GameServer.Core.Protocol.Instance.WorldItemObject Ground, string Log);

namespace GameServer.Modules.Betrayal;

internal static class BetrayalRewards
{
    // Some veils use a member's old name. Match the mod, including its side, rather than inventing a prefix.
    internal static Item? Veiled(ItemCatalog items, ItemRolls rolls, Member member, int level, bool fractured, Random rng)
    {
        string name = member.Id switch
        {
            "Guff" => "Brinerot", "Korell" => "Keema", "ItThatFled" => "It", "Aisling" => "Aislin", _ => member.Id,
        };
        var veil = items.Mods.All.FirstOrDefault(m => m.Domain == VeiledOrbs.VeiledDomain
            && m.Id.StartsWith(name + "Veiled", StringComparison.Ordinal));
        if (veil == null) return null;
        var crafts = Unveiling.MemberCrafts(items, veil);
        var bases = items.All.Where(t => t.CanHaveVeiledMods && t.DropLevel <= level && ItemDrops.Droppable(t)
            && (!fractured || t.CanBeFractured) && !t.Unmodifiable
            && (crafts.Count == 0 || crafts.Values.Any(classes => classes.Contains(t.ClassRow)))).ToArray();
        if (bases.Length == 0) return null;
        for (int i = 0; i < 8; i++)
        {
            var type = bases[rng.Next(bases.Length)];
            var (sockets, links) = items.DropSockets(type, level, rng);
            var item = ItemCatalog.Create(type, sockets, links, rng) with { ItemLevel = (byte)level };
            if (rolls.Pool(type, item).Count == 0) continue;
            item = rolls.Roll(item, ItemRarity.Rare, rng, guaranteed: veil) with { Identified = true };
            // ItemRolls sorts prefixes before suffixes. A guaranteed suffix can follow several prefixes.
            var mods = item.Mods.ToList();
            int at = mods.FindIndex(m => m.Section == ModSection.Explicit && m.Hash == veil.Hash);
            if (at < 0) continue;
            if (!fractured) return item;
            // FracturedCount counts from the first explicit, so only fractured drops need the veil moved forward.
            int first = mods.FindIndex(m => m.Section == ModSection.Explicit);
            var veiled = mods[at];
            mods.RemoveAt(at);
            mods.Insert(first, veiled);
            return item with { Mods = mods, FracturedCount = 1 };
        }
        return null;
    }

    // BetrayalTraitorRewards names these scarab families for the corresponding division and member.
    internal static string? Scarab(Member member) => (member.Job, member.Id) switch
    {
        (Job.Fortification, "Haku") => "Domination",
        (Job.Fortification, "Janus") => "Settlers",
        (Job.Transportation, "Vagan") => "Mercenaries",
        (Job.Transportation, "Jorgin") => "SulphiteNew",
        (Job.Transportation, "Korell") => "Anarchy",
        (Job.Transportation, "Leo") => "Incursion",
        (Job.Transportation, "Cameria") => "AbyssNew",
        (Job.Intervention, var id) => id switch
        {
            "Haku" => "StrongboxNew", "Elreon" => "Beyond", "Tora" => "Ritual", "Vagan" => "LegionNew",
            "Vorici" => "Harvest", "Hillock" => "InfluenceNew", "Leo" => "Ultimatum", "Guff" => "BlightNew",
            "Janus" => "Expedition", "ItThatFled" => "BreachNew", "Gravicius" => "DivinationCardsNew",
            "Jorgin" => "BeastsNew", "Korell" => "Essence", "Rin" => "MapsNew", "Cameria" => "Delirium",
            "Aisling" => "TormentNew", "Riker" => "UniquesNew", _ => null,
        },
        _ => null,
    };

    // Restrict the normal weighted scarab roll to this member's family. Scarabs.Items contains
    // the active bases (including non-consecutive suffixes), not the old rusted/winged series.
    internal static Item? FamilyScarab(ItemDrops drops, Random rng, int level, string family)
    {
        string prefix = "Metadata/Items/Scarabs/Scarab" + family;
        bool Match(ItemCatalog.BaseType type) => type.Id.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(type.Id.AsSpan(prefix.Length), out _);
        if (drops.ScarabByFilter(rng, level, Match) is { } eligible) return eligible.Item;
        // In Ruthless Elreon's promised Titanic family has only one enabled base, level 78.
        // Preserve the guaranteed family in the level 73 safehouse without enabling disabled scarabs.
        return drops.ScarabByFilter(rng, 0, Match) is { } guaranteed
            ? guaranteed.Item with { ItemLevel = (byte)level } : null;
    }

    internal const string Key = "Metadata/Items/MapFragments/CurrencyMastermindsLair";

    // Verified against world.db unique_item_roll_groups / client.db Mods:
    // leader uniques (excluding The Crimson Storm, which has 0 veiled roll groups and 6 fixed explicit mods)
    // and Mastermind uniques drop with unveilable veiled slots rather than pre-rolled JunMasterVeiled* crafts,
    // while preserving non-veiled roll groups (e.g. Cinderswallow Urn group 1).
    // All 5 Mastermind uniques use CatarinaVeiledPrefix so client.db's 31 Domain-28 catarina_veiled_prefix mods
    // (including the 6 body-armour offering/corpse mods for The Queen's Hunger) can roll in Unveiling.OfferFor.
    internal static readonly IReadOnlyDictionary<string, string[]> VeiledUniqueSlots =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Hyperboreus"] = ["VeiledSuffix"],
            ["Paradoxica"] = ["VeiledPrefix", "VeiledSuffix"],
            ["Vivinsect"] = ["VeiledSuffix"],
            ["The Devouring Diadem"] = ["CatarinaVeiledPrefix"],
            ["Bitterbind Point"] = ["CatarinaVeiledPrefix"],
            ["Cinderswallow Urn"] = ["CatarinaVeiledPrefix"],
            ["The Queen's Hunger"] = ["CatarinaVeiledPrefix", "VeiledSuffix"],
            ["Cane of Kulemak"] = ["CatarinaVeiledPrefix", "VeiledSuffix", "VeiledSuffix"],
        };

    internal static readonly IReadOnlySet<string> MastermindVeiledUniques =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "The Devouring Diadem", "Bitterbind Point", "Cinderswallow Urn", "The Queen's Hunger", "Cane of Kulemak",
        };

    internal static Item? CreateVeiledUnique(UniqueCatalog uniques, UniqueCatalog.Definition basis, byte itemLevel,
        Random rng)
    {
        if (!VeiledUniqueSlots.TryGetValue(basis.Name, out var slots)) return null;
        var keptGroups = basis.RollGroups?
            .Where(g => g.Options.All(o => !o.StartsWith("JunMasterVeiled", StringComparison.Ordinal)))
            .ToArray();
        var veiled = basis with
        {
            ItemLevel = itemLevel,
            RollGroups = keptGroups is { Length: > 0 } ? keptGroups : null,
            Mods = [.. basis.Mods, .. slots],
        };
        return uniques.Create(veiled, rng) is { } unique ? unique with { Identified = false } : null;
    }

    // The unique leader grants +2 item levels. The Medallion base requires 80 (area 78).
    // Rates are local estimates: rank 3 roughly 50% Veiled Chaos and 5% division unique,
    // and 15% Medallion after the 3.27 increase. 3.29 removed leader Allflame Embers.
    internal static IEnumerable<Item> LeaderLoot(ItemCatalog items, UniqueCatalog uniques, Member leader, int level, Random rng)
    {
        byte itemLevel = (byte)Math.Clamp(level + 2, 1, 100);
        int rank = Math.Clamp(leader.Rank, 1, 3);
        if (items.ById(Key) is { Supported: true } key && itemLevel >= key.DropLevel && rng.Next(20) < rank)
            yield return ItemCatalog.Create(key) with { ItemLevel = itemLevel };
        if (items.ById("Metadata/Items/Currency/CurrencyRerollRareVeiledChaos") is { Supported: true } orb
            && itemLevel >= orb.DropLevel && rng.Next(6) < rank)
            yield return ItemCatalog.Create(orb) with { ItemLevel = itemLevel };
        if (level < 78 || rng.Next(60) >= rank) yield break;
        string? name = leader.Job switch
        {
            Job.Transportation => "Hyperboreus",
            Job.Intervention => "Paradoxica",
            Job.Fortification => "The Crimson Storm",
            Job.Research => "Vivinsect",
            _ => null,
        };
        if (name == null || uniques.Find(name) is not { } basis) yield break;
        Item? unique = VeiledUniqueSlots.ContainsKey(basis.Name)
            ? CreateVeiledUnique(uniques, basis, itemLevel, rng)
            : uniques.Create(basis with { ItemLevel = itemLevel }, rng) is { } plain ? plain with { Identified = false }
                : null;
        if (unique is not null) yield return unique;
    }

    internal static Task DropLeader(Player player, BetrayalRun run)
    {
        if (run.ExecutedAt == null || run.Failed || run.Plan.Raid is not { } raid || raid.Leader != run.Plan.Member.Row
            || !GameEvents.AllowsLoot(player)
            || !player.Instance.SetState("Betrayal.leaderLoot")) return Task.CompletedTask;
        var cell = run.ChoiceCell ?? run.Plan.MemberCell;
        var rng = AreaRng(player);
        var items = ItemsFor(player);
        List<Placed> placed = [];
        foreach (var item in LeaderLoot(items, UniquesFor(player), run.Plan.Member, run.Level, rng))
            placed.Add(PlaceItem(player, run.Plan.Member.Id, items, item, cell, rng));
        return Present(player, placed);
    }

    internal static QuestObjectTypes.Info? Chest(Member member, bool hardMode = false)
    {
        string? station = BetrayalEncounter.CraftFor(member, hardMode) != null ? "BYOI"
            : BetrayalEncounter.TimedFor(member, hardMode) is { } timed ? timed.Spree == null ? "Steal" : "Spree" : null;
        if (station != null)
            return QuestObjectTypes.Find($"Metadata/MiscellaneousObjects/Betrayal/Betrayal{station}Object");
        string theme = hardMode ? RuthlessRewards.Theme(member) : Scarab(member) switch
        {
            "Mercenaries" => "MercenaryScarabs", "LegionNew" => "LegionScarabs",
            string family => "Scarab" + family.Replace("New", ""),
            _ => (member.Job, member.Id) switch
            {
                (Job.Transportation, "Gravicius") => "DivinationStack",
                (Job.Transportation, "Elreon") => "Fragments",
                (Job.Transportation, "Aisling") => "VeiledRareMasterMods",
                (Job.Fortification, "Rin") => "UniqueMap",
                (Job.Fortification, "Guff") => "WellRolledRares",
                (Job.Research, "Guff" or "Jorgin") => "Jewellery",
                (_, "Gravicius") => "DivinationCard", (_, "Tora") => "QualityGems", (_, "Vorici") => "SocketCurrency",
                (_, "Korell") => "Essence", (_, "Cameria") => "Jewels", (_, "Guff") => "RegularCurrency", _ => "Generic",
            },
        };
        string prefix = "Metadata/Chests/BetrayalChests/" + (hardMode ? "HardMode" : "BetrayalChest");
        string rank = Math.Clamp(member.Rank, 1, 3).ToString();
        var chests = ClientTables.TableOrEmpty("Chests");
        foreach (string wanted in new[] { prefix + theme + rank, prefix + "Generic" + rank })
            foreach (var row in chests)
                if (row.Text("Id") == wanted && row.Text("InheritsFrom") is { } parent
                    && QuestObjectTypes.Find(parent) is { } basis && QuestObject.CanSerialize(basis.Components)
                    && row.Texts("AOFiles").FirstOrDefault() is { } model)
                    return basis with { Type = wanted, Model = model };
        return null;
    }

    internal static Item? Reward(ItemCatalog items, ItemRolls rolls, ItemDrops drops, EssenceCrafting essences,
        Member member, int level, Random rng)
    {
        Item? ById(string id) => items.ById(id) is { Supported: true } type ? ItemCatalog.Create(type) : null;
        Item? Currency(string suffix) => ById("Metadata/Items/Currency/" + suffix);
        if (Scarab(member) is { } family) return FamilyScarab(drops, rng, level, family);
        int rank = Math.Clamp(member.Rank, 1, 3);
        var job = member.Job;
        var id = member.Id;
        // Consumable crafting rewards use the same item and currency handlers as ordinary drops.
        if (job == Job.Research)
        {
            switch (id)
            {
                case "Aisling": return Currency("CurrencyRerollRareVeiledChaos");
                case "Leo": return Currency("CurrencyMoreCorrupt");
                case "Haku": return rng.Next(100) < rank ? ById(CurrencyEffects.HinekorasLock)
                    : Currency("AncestralTattooHinekora" + rng.Next(1, 6));
                case "Tora": return Currency("CurrencyRerollGem");
                case "Vorici": return ById(CurrencyEffects.OrbOfChance);
                case "Riker": return ById(CurrencyEffects.AncientOrb);
                case "Rin": return drops.Scarab(rng, level)?.Item;
                case "Korell":
                    var pool = essences.All.Where(e => e.Tier == rank + 4).ToArray();
                    return pool.Length == 0 ? null : ById(pool[rng.Next(pool.Length)].Id);
                case "Hillock": return Currency((rng.Next(2) == 0 ? "CurrencyEldritchEmber" : "CurrencyEldritchIchor") + rank);
                case "Elreon": return ById(CurrencyEffects.TaintedIds.ElementAt(rng.Next(CurrencyEffects.TaintedIds.Count)));
                case "ItThatFled": return ById(rank switch
                {
                    1 => CurrencyEffects.TaintedChromaticOrb, 2 => CurrencyEffects.TaintedJewellersOrb, _ => CurrencyEffects.TaintedOrbOfFusing,
                });
            }
        }
        if (job == Job.Fortification)
        {
            if (id == "Aisling") return Currency("CurrencyRerollRareVeiled");
            if (id == "Vagan")
            {
                for (int i = 0; i < 8; i++)
                    if (drops.UniqueDrop(level, rng, out string name,
                        t => t.Class is "Gloves" or "Boots" or "Helmet" or "Shield" or "Body Armour") is { } original
                        && !original.Item.Corrupted && !original.Item.Vestigial && !original.Item.Foulborn
                        && EnshroudedItems.Implicits(items, name).Any()
                        && items.ById("Metadata/Items/Legion/Cocooned" + original.Type.Class.Replace(" ", "")) is { Supported: true } type)
                        return EnshroudedItems.Create(type, original.Item, name);
                return null;
            }
            if (id == "Vorici") return ById(rank switch
            {
                1 => CurrencyEffects.JewellersOrb, 2 => CurrencyEffects.ChromaticOrb, _ => CurrencyEffects.OrbOfFusing,
            });
            if (id == "Rin") return drops.UniqueMapDrop(level, rng)?.Item;
            if (id == "ItThatFled") return ById(CurrencyEffects.TaintedIds.ElementAt(rng.Next(CurrencyEffects.TaintedIds.Count)));
        }
        if (job == Job.Transportation)
        {
            if (id == "Rin" && ById("Metadata/Items/Maps/MapKeyTier" + Math.Clamp(level - 67, 1, 16)) is { } map
                && items.Mods.ById("MapZanaInfluenced") is { } originator)
                return map with { ItemLevel = (byte)level, Mods = [.. map.Mods, originator.Roll(ModSection.Implicit, rng)] };
            if (id == "Elreon") return ById("Metadata/Items/MapFragments/CurrencyVaalFragment1_" + rng.Next(1, 5));
            if (id == "Janus" && Currency("GoldCoin") is { } gold) return gold with { StackSize = (ushort)(level * 10) };
            if (id == "Aisling") return Veiled(items, rolls, member, level, false, rng);
            if (id == "Vorici") return ById(rng.Next(4) switch
            {
                0 => CurrencyEffects.AncientOrb, 1 => CurrencyEffects.OrbOfScouring,
                2 => CurrencyEffects.TaintedMythicOrb, _ => CurrencyEffects.OrbOfChance,
            });
            if (id == "Guff") return drops.CurrencyDrop(level, rng, excludeScrolls: true)?.Item;
            if (id == "Gravicius" && drops.Card(rng, level) is { } set)
                return set.Item with { StackSize = set.Type.MaxStack };
        }
        if (id == "Tora" && drops.GemDrop(level, rng) is { } gem) return gem.Item with { Quality = (byte)(5 + rank * 5) };
        if (id == "Gravicius") return drops.Card(rng, level)?.Item;
        if (id is "Leo" or "ItThatFled" && job != Job.Research
            && drops.UniqueDrop(level, rng, t => t.CanBeCorrupted && !t.Unmodifiable) is { } unique)
        {
            // These stashes promise a unique even if the corruption would brick it into a rare.
            var result = CorruptOneDrop(items, rolls, Uniques, MapDevices, drops.UniqueWeight, unique, rng).Item;
            return result is { Rarity: ItemRarity.Unique, Corrupted: true } ? result : unique.Item with { Corrupted = true };
        }
        if (id == "Riker" && job != Job.Research) return drops.UniqueDrop(level, rng)?.Item;
        if (id is "Cameria" or "Jorgin" or "Guff" || job == Job.Fortification && id is "Elreon" or "Korell"
            || id == "Hillock" || job == Job.Research && id == "Vagan")
        {
            var pool = items.All.Where(t => t.Supported && t.DropLevel <= level && !t.Unmodifiable
                && ((id, job) switch
                {
                    ("Jorgin", Job.Research) => TalismanBases.Obtainable(t.Id),
                    ("Jorgin", Job.Fortification) => ItemDrops.Droppable(t) && (t.Class == "Amulet"
                        || t.Tags.Contains("one_hand_weapon") || t.Tags.Contains("two_hand_weapon")),
                    ("Guff", Job.Research) => t.Class is "Ring" or "Amulet" && t.CanBeMirrored && ItemDrops.Droppable(t),
                    ("Cameria", _) => t.Class == "Jewel" && ItemDrops.Droppable(t),
                    _ => t.CanHaveVeiledMods && t.CanBeFractured && ItemDrops.Droppable(t),
                })).ToArray();
            if (pool.Length == 0) return null;
            var type = pool[rng.Next(pool.Length)];
            var (sockets, links) = items.DropSockets(type, level, rng);
            var blank = ItemCatalog.Create(type, sockets, links, rng) with { ItemLevel = (byte)level, Identified = true };
            if (id == "Hillock") blank = blank with { Influences = rng.Next(2) == 0 ? ItemInfluence.Shaper : ItemInfluence.Elder };
            if (id == "Korell")
                foreach (var e in essences.All.Where(e => e.Tier == rank + 4).OrderBy(_ => rng.Next()))
                    if (essences.Apply(e.Hash, blank, rng) is { } crafted) return crafted;
            if (rolls.Pool(type, blank).Count == 0) return null;
            if (id == "Jorgin" && job == Job.Fortification)
            {
                var mod = DelvePrefix(items, type, rng);
                return mod == null || mod.Level > level ? null : rolls.Roll(blank, ItemRarity.Rare, rng, guaranteed: mod);
            }
            if (id == "Guff" && job == Job.Fortification)
                return WellRolled(rolls, type, blank, rank, rng) with { Identified = true };
            var item = rolls.Roll(blank, ItemRarity.Rare, rng) with { Identified = true };
            if (id == "Guff" && job == Job.Research && rolls.ReflectRefusal(item) == null) return rolls.Reflect(item, rng).Kept;
            return id switch
            {
                "Hillock" => InfluencedItems.WithInfluencedAffix(rolls, type, item, rng),
                "Vagan" => ItemRolls.FractureDropped(item, type, rng),
                "Elreon" => CorruptOneDrop(items, rolls, Uniques, MapDevices, drops.UniqueWeight, new(item, type), rng).Item,
                _ => item,
            };
        }
        return null;
    }

    // Delve-only prefixes have zero natural weight. Use the named amulet mods and the
    // matching one/two-handed versions of the local and spell weapon hybrids. Which
    // eligible base and element Jorgin supplies is a local roll.
    static ModCatalog.Mod? DelvePrefix(ItemCatalog items, ItemCatalog.BaseType type, Random rng)
    {
        if (type.Class == "Amulet")
            return items.Mods.ById(rng.Next(2) == 0 ? "MaximumMinionCountAmuletZombieDelve" : "MaximumMinionCountAmuletSkeletonDelve__");
        bool spell = type.Class is "Wand" or "Sceptre" or "Rune Dagger" or "Staff";
        string element = rng.Next(spell ? 5 : 4) switch
        {
            0 => "Fire", 1 => "Cold", 2 => "Lightning", 3 => "Chaos", _ => "Physical",
        };
        string hand = type.Tags.Contains("two_hand_weapon") ? "TwoHand" : "";
        string name = (spell ? "SpellAdded" : "Local") + element + "DamageHybrid" + hand + "Delve";
        return items.Mods.ById(name == "SpellAddedColdDamageHybridDelve" ? name + "_" : name);
    }

    // BetrayalChestWellRolledRares. Group tiers as for gambling, keeping the usual
    // weights among survivors. Skipping one low tier per rank is local balance.
    static Item WellRolled(ItemRolls rolls, ItemCatalog.BaseType type, Item blank, int rank, Random rng)
    {
        HashSet<ushort> excluded = [];
        foreach (var group in rolls.Pool(type, blank).Select(p => p.Mod)
            .GroupBy(m => (m.GenerationType, m.ModType, m.Families.FirstOrDefault())))
        {
            var levels = group.Select(m => m.Level).Distinct().Order().ToArray();
            int minimum = levels[Math.Min(rank, levels.Length - 1)];
            foreach (var mod in group)
                if (mod.Level < minimum) excluded.Add(mod.Hash);
        }
        return rolls.Roll(blank, ItemRarity.Rare, rng, mod => !excluded.Contains(mod.Hash));
    }

    // Since 3.26 Riker's rank 3 Transportation chest is the only source of this unique, as an extra item.
    internal static Item? RikerCloak(ItemCatalog items, UniqueCatalog uniques, int level, Random rng)
    {
        if (uniques.Find("Cloak of Tawm'r Isley") is not { } definition
            || uniques.Create(definition with { ItemLevel = (byte)Math.Clamp(level, 1, 100) }, rng) is not { } item
            || items.ByHash(item.TypeHash) is not { } type) return null;
        return UniqueCatalog.WithUniqueSockets(item, type, items, rng, naturalDropSockets: true) with { Identified = false };
    }

    internal static Item? Bargain(ItemDrops drops, BetrayalRun.Due reward, int level, Random rng) => reward switch
    {
        BetrayalRun.Due.Unique => drops.UniqueDrop(level, rng)?.Item,
        BetrayalRun.Due.Currency => drops.CurrencyDrop(level, rng, excludeScrolls: true)?.Item,
        BetrayalRun.Due.Map => drops.MapAtTier(Math.Clamp(level - 67, 1, 16), level, MonsterRarity.Unique, rng, 0, false)?.Item,
        BetrayalRun.Due.Scarabs when level >= 68 => drops.Scarab(rng, level)?.Item,
        _ => null,
    };

    public static Task Drop(Player player, BetrayalRun run, int count, BetrayalRun.Due reward = BetrayalRun.Due.Reward) =>
        Present(player, Place(player, run, count, fromChest: false, reward));

    internal static List<Placed> Place(Player player, BetrayalRun run, int count, bool fromChest,
        BetrayalRun.Due reward = BetrayalRun.Due.Reward)
    {
        List<Placed> placed = [];
        if (!GameEvents.AllowsLoot(player)) return placed;
        List<Item> rolled = [];
        var rng = AreaRng(player);
        var cell = (fromChest ? run.Plan.RewardCell : run.ChoiceCell) ?? run.Plan.MemberCell;
        int chance = MapModsOf(player)?.Get(Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod) ?? 0;
        var items = ItemsFor(player);
        bool ruthlessRaid = run.Plan.Raid != null && LeagueFor(player).HardMode;
        for (int i = 0; i < count; i++)
        {
            var item = ruthlessRaid
                ? RuthlessRewards.Roll(items, RollsFor(player), DropsFor(player), run.Plan.Member, run.Level, rng)
                : run.Plan.Raid != null
                    ? Reward(items, RollsFor(player), DropsFor(player), EssencesFor(player), run.Plan.Member, run.Level, rng)
                    : Bargain(DropsFor(player), reward, run.Level, rng);
            if (ruthlessRaid) item ??= DropsFor(player).CurrencyDrop(run.Level, rng, excludeScrolls: true)?.Item;
            else item ??= Veiled(items, RollsFor(player), run.Plan.Member, run.Level, rng.Next(100) < chance, rng);
            if (item == null)
            {
                Console.WriteLine($"[betrayal] no eligible reward for {run.Plan.Member.Id} at level {run.Level}");
                continue;
            }
            rolled.Add(item);
        }
        // GGG has not published the chance: 5% is a local estimate, like the division uniques in LeaderLoot.
        if (fromChest && run.Plan.Member is { Job: Job.Transportation, Id: "Riker", Rank: >= 3 } && rng.Next(20) == 0
            && RikerCloak(items, UniquesFor(player), run.Level, rng) is { } cloak)
            rolled.Add(cloak);
        // A raid's reward chest's loot goes through GameEvents.ChestDrops (kind "chest", the chest's type id), as other
        // containers' does.
        if (fromChest && Chest(run.Plan.Member, LeagueFor(player).HardMode) is { } chest)
        {
            var drops = rolled.Where(item => items.ByHash(item.TypeHash) is not null)
                .Select(item => new ItemDrops.Drop(item, items.ByHash(item.TypeHash)!)).ToList();
            GameEvents.RunChestDrops(player, "chest", chest.Type, drops);
            rolled = [.. drops.Select(drop => drop.Item), .. rolled.Where(item => items.ByHash(item.TypeHash) is null)];
        }
        foreach (var item in rolled)
            placed.Add(PlaceItem(player, run.Plan.Member.Id, items, item, cell, rng));
        return placed;
    }

    /// <summary>A bargain redeemed at Jun after its map was lost: roll items first without mutating ground.</summary>
    internal static List<Item> RollRecovered(Player player, Member member, int level, int count, BetrayalRun.Due reward, int fractured)
    {
        var rng = AreaRng(player);
        var items = ItemsFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);
        int chance = Math.Clamp(fractured, 0, 100);
        int safeLevel = Math.Clamp(level, 1, 100);
        List<Item> rolled = [];
        for (int i = 0; i < count; i++)
        {
            var item = Bargain(drops, reward, safeLevel, rng)
                ?? Veiled(items, rolls, member, safeLevel, rng.Next(100) < chance, rng);
            if (item == null)
            {
                Console.WriteLine($"[betrayal] no eligible reward for {member.Id} at level {safeLevel}");
                continue;
            }
            rolled.Add(item);
        }
        return rolled;
    }

    /// <summary>Place already-rolled recovered bargain items privately at the redeemer's feet (never shared in hubs).</summary>
    internal static List<Placed> PlaceRecovered(Player player, Member member, List<Item> rolled)
    {
        var rng = AreaRng(player);
        var items = ItemsFor(player);
        var cell = player.Walk.Position(AreaTime(player));
        List<Placed> placed = [];
        foreach (var item in rolled)
            placed.Add(PlaceItem(player, member.Id, items, item, cell, rng, shared: false));
        return placed;
    }

    static Placed PlaceItem(Player player, string member, ItemCatalog items, Item item, (int X, int Y) cell, Random rng, bool shared = true)
    {
        var at = ScatterDropPosition(player, cell, rng);
        if (player.Barrier.Contains(at)) at = cell;
        var ground = new WorldItemObject(at.X, at.Y, GameEvents.PrepareGroundItem(player, item));
        uint id = player.Instance.Ground.Add(ground, player, shared: shared);
        string label = $"{member} rewards {items.ByHash(ground.Item.TypeHash)?.Name} 0x{id:x} at ({at.X}, {at.Y})";
        Console.WriteLine($"[betrayal] {label}");
        return (id, ground, $"0x02bb {label}");
    }

    internal static Task Present(Player viewer, List<Placed> placed) => PresentDrops(viewer, placed);
}

using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;
using GameServer.Core.World;


/// <summary>One sale quote: ingredients are consumed once, outputs are rolled once and retained until acceptance.</summary>
sealed partial class VendorRecipes
{
    readonly ItemCatalog _catalog;
    readonly SkillGemFamilies _gemFamilies;
    readonly ItemRolls _rolls;
    readonly UniqueCatalog _uniques;
    readonly ItemDrops _scarabDrops;
    readonly HashSet<int> _scarabRows;
    readonly Dictionary<ushort, int[]> _sellTypes = [];
    readonly Dictionary<ushort, string> _sellFamilies = [];
    // Sell types >= 9 (other than 34) that no table settles: the item sells without a special reward, and each such
    // type is logged once per gateway process (the vendor table is one shared instance), instead of refusing the sale.
    readonly HashSet<int> _loggedUnpricedTypes = [];
    readonly Dictionary<uint, int> _upgradeCosts = [];
    readonly Dictionary<uint, uint> _upgrades = [];
    readonly HashSet<uint> _genericMapUpgrades = [];
    readonly ItemCatalog.BaseType[] _catalysts;
    readonly List<ItemCatalog.BaseType> _types;
    readonly Dictionary<string, ItemCatalog.BaseType> _byId;
    readonly Dictionary<string, ItemCatalog.BaseType> _byName;
    readonly Dictionary<int, (ItemCatalog.BaseType Type, int Variant, ItemCatalog.GemType Gem)> _hungryLoopGems = [];
    readonly ItemCatalog.BaseType? _hiddenItem;
    readonly ushort _randomScarabText;
    readonly ushort _randomCatalystText;
    readonly ushort[] _randomTattooTexts;

    /// <summary>ContentData key of a "A random Scarab" offer placeholder: the scarab ids it cannot become ('|'-joined, the
    /// three-scarab recipe's inputs). The scarab is drawn when the sale is accepted (<see cref="Reveal"/>).</summary>
    internal const string RandomScarabKey = "Vendors/RandomScarab";
    /// <summary>ContentData key of a "A random Catalyst" placeholder: the type hash (decimal) of the three catalysts sold,
    /// which it cannot become.</summary>
    internal const string RandomCatalystKey = "Vendors/RandomCatalyst";
    /// <summary>ContentData key of a "A random &lt;tribe&gt; Tattoo" placeholder: the tribe (0 Ngamahu .. 9 Valako).</summary>
    internal const string RandomTattooKey = "Vendors/RandomTattoo";
    // ClientStrings HiddenItemTattoo<tribe>, in the tribe order of PassiveSkillTattoos.Tribe (TattooCatalogue.VendorPools).
    static readonly string[] TattooTribes = ["Ngamahu", "Kitava", "Tukohama", "Rongokurai", "Tasalio", "Arohongui", "Ramako", "Hinekora", "Tawhoa", "Valako"];

    /// <summary>A random recipe output shown as a placeholder ("A random Scarab / Catalyst / &lt;tribe&gt; Tattoo").</summary>
    internal static bool IsPlaceholder(Item item) => item.ContentData is { } data
        && (data.ContainsKey(RandomScarabKey) || data.ContainsKey(RandomCatalystKey) || data.ContainsKey(RandomTattooKey));

    public VendorRecipes(ItemCatalog catalog, string folder = "data") : this(catalog, folder, null, null) { }

    internal VendorRecipes(ItemCatalog catalog, string folder, UniqueCatalog? uniques, ItemDrops? scarabDrops)
    {
        _catalog = catalog;
        _gemFamilies = new(folder);
        _rolls = new(catalog, folder);
        _uniques = uniques ?? new UniqueCatalog(catalog, folder);
        _scarabDrops = scarabDrops ?? new ItemDrops(catalog, _rolls, folder, uniques: _uniques);
        _scarabRows = Read("Scarabs").SelectMany(r => r.Ints("Items")).ToHashSet();
        _types = [];
        _byId = new(StringComparer.Ordinal);
        _byName = new(StringComparer.Ordinal);
        for (int row = 0; row < 20000; row++)
        {
            if (catalog.Row(row) is not { } t) break;
            _types.Add(t);
            _byId.TryAdd(t.Id, t);
            _byName.TryAdd(t.Name, t);
            if (catalog.Gem(t) is { IsSupport: true } supportGem)
                for (int v = 0; v < supportGem.Variants.Count; v++)
                    if (supportGem.Variants[v].ConsumedModRow is int consumedRow)
                        _hungryLoopGems.TryAdd(consumedRow, (t, v, supportGem));
        }
        _catalysts = _types.Where(t => t.Stackable && catalog.CurrencyAction(t) == "add_jewellery_quality").ToArray();
        var modTypes = Read("ModType");
        if (modTypes.Count == 0) throw new InvalidOperationException("Vendor pricing data is missing: run scripts/dev/extract-data.ps1 and restart Gateway.");
        var sellTypesByModType = new int[modTypes.Count][];
        var namesByModType = new string[modTypes.Count];
        for (int i = 0; i < modTypes.Count; i++)
        {
            sellTypesByModType[i] = modTypes[i].Ints("ModSellPriceTypesKeys").ToArray();
            namesByModType[i] = modTypes[i].Text("Name")!;
        }
        foreach (var mod in Read("Mods"))
            if (mod.IntOrNull("ModTypeKey") is int key && (uint)key < (uint)modTypes.Count)
            {
                ushort hash = (ushort)mod.Int("HASH16");
                _sellTypes.TryAdd(hash, sellTypesByModType[key]);
                _sellFamilies.TryAdd(hash, namesByModType[key]);
            }
        var essences = Read("Essences");
        var essenceBaseByTypeLevel = new Dictionary<(int Type, int Level), int>(essences.Count);
        foreach (var essence in essences)
            essenceBaseByTypeLevel.TryAdd((essence.Int("EssenceTypeKey"), essence.Int("Level")), essence.Int("BaseItemTypesKey"));
        foreach (var essence in essences)
            if (essenceBaseByTypeLevel.TryGetValue((essence.Int("EssenceTypeKey"), essence.Int("Level") + 1), out int nextBaseKey)
                && catalog.Row(essence.Int("BaseItemTypesKey")) is { } from
                && catalog.Row(nextBaseKey) is { } to)
                _upgrades[from.Hash] = to.Hash;
        // The table contains legacy map series too; only expose upgrades belonging to that exact base row.
        foreach (var map in Read("Maps"))
            if (map.IntOrNull("MapUpgrade_BaseItemTypesKey") is int next
                && catalog.Row(map.Int("BaseItemTypesKey")) is { Supported: true } from
                && catalog.Row(next) is { Supported: true } to)
                _upgrades.TryAdd(from.Hash, to.Hash);
        var atlas = new AtlasCatalog(catalog, folder);
        for (int tier = 1; tier < 16; tier++)
            if (atlas.KeyOfTier(tier) is uint from && !atlas.IsSpecialKey(from)
                && atlas.KeyOfTier(tier + 1) is uint to && !atlas.IsSpecialKey(to)
                && catalog.ByHash(from) is { Supported: true } && catalog.ByHash(to) is { Supported: true })
            {
                _upgrades.TryAdd(from, to);
                _genericMapUpgrades.Add(from);
            }
        string[] oils = ["Clear", "Sepia", "Amber", "Verdant", "Teal", "Azure", "Indigo", "Violet", "Crimson", "Black", "Opalescent", "Silver", "Golden"];
        foreach (var (a, b) in oils.Zip(oils.Skip(1)))
            if (Exact(a + " Oil") is { } from && Exact(b + " Oil") is { } to) _upgrades.TryAdd(from.Hash, to.Hash);

        for (int i = 1; i < 10; i++)
            if (Exact($"Metadata/Items/Currency/KalguuranRune{i}") is { } from && Exact($"Metadata/Items/Currency/KalguuranRune{i + 1}") is { } to)
            { _upgrades[from.Hash] = to.Hash; _upgradeCosts[from.Hash] = 5; }

        // The vendor window shows a random scarab as the client's "Hidden Item" with the text "A random Scarab".
        _hiddenItem = Exact("Metadata/Items/MicrotransactionCurrency/HiddenItem1x1");
        // The Imprint sends the row + 1 (0 = no text): the row itself showed the one before it, "A random Map" (live).
        _randomScarabText = HiddenText("HiddenItemScarab");
        _randomCatalystText = HiddenText("HiddenItemCatalyst");
        _randomTattooTexts = [.. TattooTribes.Select(tribe => HiddenText("HiddenItemTattoo" + tribe))];

        IReadOnlyList<ClientRow> Read(string name) => ClientTables.TableOrNull(name) ?? (IReadOnlyList<ClientRow>)[];
        static ushort HiddenText(string id) =>
            ClientTables.TableOrNull("ClientStrings")?.First("Id", id) is { } text ? (ushort)(text.Index + 1) : (ushort)0;
    }

    ScarabPool ScarabsFor(Player? player) => player is null
        ? new(_scarabDrops, null) : new(Game.DropsFor(player), LeagueFor(player).Id);

    void ScarabRecipes(List<Ingredient> pool, List<Item> rewards, List<string> recipes, Random rng, ScarabPool scarabs)
    {
        var entries = pool.Where(i => i.Left > 0 && _scarabRows.Contains(i.Type.Row)).ToArray();
        int count = entries.Sum(i => i.Left) / 3;
        if (count == 0) return;

        int cursor = 0;
        bool anyConverted = false;
        for (int group = 0; group < count; group++)
        {
            int remaining = 3;
            int probe = cursor;
            var excluded = new DropWeights();
            var taken = new List<(Ingredient Entry, int Used)>(3);
            while (remaining > 0)
            {
                var entry = entries[probe];
                int used = Math.Min(remaining, entry.Left);
                excluded.Items[entry.Type.Id] = 0;
                taken.Add((entry, used));
                remaining -= used;
                if (entry.Left == used) probe++;
            }
            if (scarabs.Draw(rng, excluded) is not { } scarab)
                break;
            foreach (var (entry, used) in taken) entry.Left -= used;
            cursor = probe;
            anyConverted = true;
            rewards.Add(RandomScarab(scarab, excluded.Items.Keys));
            recipes.Add("three scarabs for a different scarab");
        }
        if (!anyConverted) return;
        foreach (var entry in entries.Skip(cursor))
        {
            if (entry.Left == 0) continue;
            rewards.Add(entry.Item with { StackSize = (ushort)entry.Left });
            entry.Left = 0;
        }
    }

    /// <summary>The offer shows a random scarab, not the one drawn for the quote (poewiki, 3.13.0: recipe outputs stay hidden
    /// until the trade is complete); <paramref name="drawn"/> only when the client data has no placeholder.</summary>
    Item RandomScarab(Item drawn, IEnumerable<string> excluded) =>
        Hidden(_randomScarabText, RandomScarabKey, string.Join('|', excluded)) ?? drawn;

    /// <summary>The client's Hidden Item with a ClientStrings text ("A random Catalyst"), its draw recorded under
    /// <paramref name="key"/>; null when the client data has no placeholder or text (the drawn output is shown then).</summary>
    Item? Hidden(ushort text, string key, string value) =>
        _hiddenItem is null || text == 0 ? null : ItemCatalog.Create(_hiddenItem) with
        {
            ImprintText = text,
            ContentData = new Dictionary<string, string> { [key] = value },
        };

    /// <summary>The rewards paid at acceptance: each random placeholder (scarab, catalyst, tattoo) becomes an item drawn
    /// now from its recipe's pool (scarabs from the seller's league drops, as the quote), stacked by type. Throws when
    /// the pool gives none (it gave one for the quote).</summary>
    public IReadOnlyList<Item> Reveal(IReadOnlyList<Item> rewards, Random rng, Player? player = null)
    {
        var scarabs = ScarabsFor(player);
        var scarabCatalog = player is null ? _catalog : Game.ItemsFor(player); // the catalog those drops are built over
        var paid = new List<Item>(rewards.Count);
        var drawn = new Dictionary<(uint Hash, bool Scarab), int>();
        foreach (var reward in rewards)
        {
            if (Draw(reward, rng, scarabs) is not uint hash) { paid.Add(reward); continue; }
            var key = (hash, reward.ContentData?.ContainsKey(RandomScarabKey) == true);
            drawn[key] = drawn.GetValueOrDefault(key) + 1;
        }
        foreach (var ((hash, scarab), count) in drawn.OrderBy(p => p.Key))
        {
            // Each type from the catalog it was drawn from: a scarab from the league's (one it lacks is no league item,
            // the sale is refused), catalysts and tattoos from the vendor's own, as their pools and the quote.
            var type = (scarab ? scarabCatalog : _catalog).ByHash(hash)
                ?? throw new InvalidOperationException(string.Format(Gone, "such item"));
            for (int left = count; left > 0;)
            {
                int n = Math.Min(left, Math.Max(1, (int)type.MaxStack)); left -= n;
                paid.Add(ItemCatalog.Create(type) with { StackSize = (ushort)n });
            }
        }
        return paid;
    }

    const string Gone = "The vendor has no {0} to give. Review the vendor's offer again.";

    /// <summary>The type a placeholder becomes, drawn now as its recipe draws it; null for an item that is no placeholder.</summary>
    uint? Draw(Item reward, Random rng, ScarabPool scarabs)
    {
        if (reward.ContentData is not { } data) return null;
        if (data.GetValueOrDefault(RandomScarabKey) is { } ids)
        {
            var excluded = new DropWeights();
            foreach (string id in ids.Split('|', StringSplitOptions.RemoveEmptyEntries)) excluded.Items[id] = 0;
            return (scarabs.Draw(rng, excluded)
                ?? throw new InvalidOperationException(string.Format(Gone, "scarab"))).TypeHash;
        }
        if (data.GetValueOrDefault(RandomCatalystKey) is { } sold)
        {
            var outputs = CatalystOutputs(uint.Parse(sold, System.Globalization.CultureInfo.InvariantCulture));
            return outputs.Length > 0 ? outputs[rng.Next(outputs.Length)].Hash : throw new InvalidOperationException(string.Format(Gone, "catalyst"));
        }
        if (data.GetValueOrDefault(RandomTattooKey) is { } tribe)
            return TattooCatalogue.VendorTattoo(int.Parse(tribe, System.Globalization.CultureInfo.InvariantCulture), rng) is { } name
                && TattooCatalogue.Create(_catalog, name) is { } tattoo
                ? tattoo.TypeHash : throw new InvalidOperationException(string.Format(Gone, "tattoo"));
        return null;
    }

    /// <summary>The catalysts three of <paramref name="sold"/> can become: any other one except Sinistral and Dextral
    /// (poewiki Catalyst vendor recipe; Tainted is no quality catalyst here, so never in <see cref="_catalysts"/>).</summary>
    ItemCatalog.BaseType[] CatalystOutputs(uint sold) =>
        [.. _catalysts.Where(t => t.Hash != sold && !t.Id.EndsWith("QualityPrefix", StringComparison.Ordinal)
            && !t.Id.EndsWith("QualitySuffix", StringComparison.Ordinal))];

    ItemCatalog.BaseType? Exact(string idOrName) =>
        _byId.TryGetValue(idOrName, out var byId) ? byId : _byName.GetValueOrDefault(idOrName);
    ItemCatalog.BaseType Type(Item item) => _catalog.ByHash(item.TypeHash)
        ?? throw new InvalidOperationException($"Unknown vendor item 0x{item.TypeHash:x8}");
    public sealed record Quote(IReadOnlyList<Item> Rewards, IReadOnlyList<string> Recipes);
    sealed class Ingredient(InventoryItem placement, ItemCatalog.BaseType type)
    {
        public uint Id => placement.Id;
        public Item Item => placement.Item;
        public ItemCatalog.BaseType Type => type;
        public int Left = placement.Item.StackSize;
    }

    // Recipe subscribers pay per offered item (Faustus: one Rogue's Marker payout per curio). Like the built-in
    // currency payout, the offer shows each stackable reward as full stacks of its type instead of one per source.
    // Placeholders stay apart: each one is a separate draw at acceptance.
    List<Item> MergeStacks(IReadOnlyList<Item> rewards)
    {
        var merged = new List<Item>(rewards.Count);
        foreach (var item in rewards)
        {
            int max = _catalog.ByHash(item.TypeHash)?.MaxStack ?? 1, left = item.StackSize;
            if (max > 1 && !IsPlaceholder(item))
                for (int i = 0; i < merged.Count && left > 0; i++)
                {
                    var s = merged[i];
                    // The inventory's own merge rule, so the offer shows what accepting would stack anyway.
                    if (s.StackSize >= max || IsPlaceholder(s) || !PlayerInventories.CanStackTogether(s, item)) continue;
                    int take = Math.Min(left, max - s.StackSize);
                    merged[i] = s with { StackSize = (ushort)(s.StackSize + take) };
                    left -= take;
                }
            if (left > 0) merged.Add(left == item.StackSize ? item : item with { StackSize = (ushort)left });
        }
        return merged;
    }

    public Quote Evaluate(IEnumerable<InventoryItem> offered, Random random, double? basicSaleMultiplier = null, Player? player = null)
    {
        var ordered = offered.OrderBy(x => x.Id).ToList();
        if (ordered.Select(i => i.Id).Distinct().Count() != ordered.Count) throw new ArgumentException("Duplicate vendor ingredient id");

        List<Item>? customRewards = null;
        List<string>? customRecipes = null;
        HashSet<uint>? customUsedCurrency = null;
        if (player is not null && GameEvents.VendorRecipe.Any)
        {
            var context = new VendorRecipeContext(player, ordered, _catalog, random);
            GameEvents.RunVendorRecipes(context);
            if (context.Rewards.Count > 0 || context.Recipes.Count > 0)
            {
                customRewards = MergeStacks(context.Rewards);
                customRecipes = [.. context.Recipes];
            }
            var remaining = new List<InventoryItem>(ordered.Count);
            foreach (var entry in ordered)
            {
                int left = context.Remaining(entry.Id);
                if (left <= 0) continue;
                if (left < entry.Item.StackSize && _catalog.ByHash(entry.Item.TypeHash)?.Class == "StackableCurrency")
                    (customUsedCurrency ??= []).Add(entry.Item.TypeHash);
                remaining.Add(left == entry.Item.StackSize ? entry : entry with { Item = entry.Item with { StackSize = (ushort)left } });
            }
            ordered = remaining;
        }

        if (basicSaleMultiplier is { } multiplier)
        {
            if (customUsedCurrency is not null)
            {
                var forBasic = new List<InventoryItem>(ordered.Count);
                foreach (var entry in ordered)
                {
                    if (customUsedCurrency.Contains(entry.Item.TypeHash))
                        (customRewards ??= []).Add(entry.Item);
                    else
                        forBasic.Add(entry);
                }
                ordered = forBasic;
            }
            var basic = BasicSale(ordered, multiplier);
            if (customRewards is null && customRecipes is null) return basic;
            return new([.. (customRewards ?? []), .. basic.Rewards], [.. (customRecipes ?? []), .. basic.Recipes]);
        }
        var rng = random;
        var pool = ordered.Select(i => new Ingredient(i, Type(i.Item))).ToList();
        // An item with a special sell type (other than 34) takes part in no recipe: it is only sold, at its ordinary
        // price plus any Gilded Fossil payout, by the final pass below (poewiki "Gilded Fossil": the payout takes
        // priority over the vendor recipes).
        var unpriced = pool.Where(i => SpecialTypes(i.Item).Any(t => t != 34)).ToList();
        pool.RemoveAll(unpriced.Contains);
        var rewards = customRewards ?? new List<Item>();
        var recipes = customRecipes ?? new List<string>();
        var currency = new Dictionary<uint, int>();
        var usedCurrency = customUsedCurrency ?? new HashSet<uint>();
        void Money(string name, int count = 1)
        {
            var type = Exact(name) ?? throw new InvalidOperationException($"Vendor reward missing: {name}");
            currency[type.Hash] = checked(currency.GetValueOrDefault(type.Hash) + count);
        }
        void Use(string recipe, params Ingredient[] ingredients)
        {
            foreach (var item in ingredients) item.Left--;
            recipes.Add(recipe);
        }
        Ingredient? Find(Func<Ingredient, bool> predicate) => pool.FirstOrDefault(i => i.Left > 0 && predicate(i));
        bool Spend(string name, int count) => SpendStacks(pool.Where(i => i.Left > 0 && i.Type.Name == name).ToList(), count);
        bool SpendStacks(List<Ingredient> stacks, int count)
        {
            if (stacks.Sum(i => i.Left) < count) return false;
            foreach (var stack in stacks)
            {
                int n = Math.Min(count, stack.Left);
                if (n > 0) usedCurrency.Add(stack.Item.TypeHash);
                stack.Left -= n; count -= n;
            }
            return true;
        }
        bool Has(string name, int count = 1) => pool.Where(i => i.Type.Name == name).Sum(i => i.Left) >= count;
        Item Fresh(Ingredient item, ItemCatalog.BaseType? type = null, ItemRarity? rarity = null) =>
            _rolls.Roll(ItemCatalog.Create(type ?? item.Type) with { ItemLevel = item.Item.ItemLevel }, rarity ?? item.Item.Rarity, rng);

        RecipeUniques(pool, rewards, rng, Has, Spend, Use);
        GraspingMailRecipe(pool, rewards, rng, Use);

        // The Hungry Loop: vendoring the ring returns every consumed support gem at max level (0% quality) and consumes the ring.
        foreach (var ring in pool.Where(i => i.Left > 0 && i.Item.Rarity == ItemRarity.Unique && i.Item.Identified).ToList())
        {
            List<Item>? gems = null;
            foreach (var mod in ring.Item.Mods)
            {
                if (_catalog.Mods.ByHash(mod.Hash) is not { } def
                    || !def.Stats.Any(stat => stat.Id == Stat.LocalUniqueHungryLoopHasConsumedGem)) continue;
                if (_hungryLoopGems.TryGetValue(def.Row, out var match))
                {
                    gems ??= [];
                    gems.Add(ItemCatalog.Create(match.Type) with
                    {
                        GemVariant = match.Variant,
                        GemExperience = match.Gem.ExperienceFor(match.Gem.MaxLevel),
                        Quality = 0,
                    });
                }
            }
            if (gems is not { Count: > 0 }) continue;
            Use("The Hungry Loop consumed support gems", ring);
            rewards.AddRange(gems);
        }

        // Gem transformations must run before currency downgrades or quality recipes.
        foreach (var gem in pool.Where(i => i.Type.Components.Contains("SkillGem")))
        {
            if (gem.Left == 0 || gem.Item.Corrupted || gem.Item.Mirrored || _catalog.Gem(gem.Type) is not { } info) continue;
            if (info.IsVaal) continue;
            int level = info.Level(gem.Item.GemExperience);
            int target = level;
            bool quality = false;
            if (level > 1 && Has("Orb of Scouring")) { Spend("Orb of Scouring", 1); target--; }
            else if (level > 1 && Has("Orb of Regret")) { Spend("Orb of Regret", 1); target = 1; }
            else if (level == 20 && info.IsSupport && !info.IsVaalOrAwakened && Has("Gemcutter's Prism"))
            { Spend("Gemcutter's Prism", 1); target = 1; quality = true; }
            else continue;
            Use(quality ? "support gem quality" : "gem level", gem);
            rewards.Add(gem.Item with { GemExperience = info.ExperienceFor(target), Quality = quality ? (byte)20 : gem.Item.Quality,
                GemFlags = 0, Price = [] });
        }

        foreach (var gem in pool.Where(i => i.Left > 0 && !i.Item.Corrupted && !i.Item.Mirrored
                     && i.Type.Name is "Blink Arrow" or "Mirror Arrow").ToList())
        {
            if (!Has("Orb of Alteration")) continue;
            var target = Exact(gem.Type.Name == "Blink Arrow" ? "Mirror Arrow" : "Blink Arrow")!;
            var from = _catalog.Gem(gem.Type)!;
            var to = _catalog.Gem(target)!;
            string oldName = from.Variant(gem.Item.GemVariant).Name;
            string newName = oldName.Replace(gem.Type.Name, target.Name);
            int variant = to.Variants.ToList().FindIndex(v => v.Name == newName);
            if (variant < 0) continue;
            rewards.Add(ItemCatalog.Create(target) with { Quality = gem.Item.Quality, GemExperience = gem.Item.GemExperience, GemVariant = variant });
            Spend("Orb of Alteration", 1); Use("arrow gem exchange", gem);
        }
        while (Has("Orb of Fusing") && Has("Chromatic Orb"))
        { Spend("Orb of Fusing", 1); Spend("Chromatic Orb", 1); Money("Jeweller's Orb"); recipes.Add("socket currency downgrade"); }

        // Act 2 Bandit Respec: 20 Orbs of Regret + Amber/Jade/Lapis/Onyx Amulet -> Book of Reform (Oak/Kraityn/Alira/Eramir).
        // Runs before CraftEquipment so Onyx/hybrid amulet recipes do not consume the amulet first.
        (string AmuletId, string BookId)[] banditBooks =
        [
            ("Metadata/Items/Amulets/Amulet3", "Metadata/Items/QuestItems/SkillBooks/BanditRespecOak"),
            ("Metadata/Items/Amulets/Amulet4", "Metadata/Items/QuestItems/SkillBooks/BanditRespecKraityn"),
            ("Metadata/Items/Amulets/Amulet5", "Metadata/Items/QuestItems/SkillBooks/BanditRespecAlira"),
            ("Metadata/Items/Amulets/Amulet7", "Metadata/Items/QuestItems/SkillBooks/BanditRespecEramir"),
        ];
        foreach (var (amuletId, bookId) in banditBooks)
        {
            if (Exact(bookId) is not { Supported: true } bookType) continue;
            while (Has("Orb of Regret", 20) && Find(i => i.Type.Id == amuletId) is { } amulet)
            {
                Spend("Orb of Regret", 20);
                Use("book of reform", amulet);
                rewards.Add(ItemCatalog.Create(bookType));
            }
        }

        CraftEquipment(pool, rewards, recipes, rng, Has, Spend);

        // Seven Vaal gems and one Sacrifice fragment (never Mortal fragments).
        while (true)
        {
            var gems = pool.Where(i => i.Left > 0 && _catalog.Gem(i.Type) is { IsVaal: true }).Take(7).ToArray();
            var fragment = Find(i => i.Type.Id.Contains("VaalFragment") && !i.Type.Id.Contains("VaalFragment2"));
            if (gems.Length != 7 || fragment is null) break;
            Use("Vaal Orb", [.. gems, fragment]); Money("Vaal Orb");
        }

        // Six-link/socket salvage is a single-item recipe and must not disappear into a rare set.
        foreach (var item in pool.Where(i => i.Left > 0 && i.Item.Sockets.Count == 6
                     && i.Item.Sockets.All(s => s.Colour is >= SocketColour.Red and <= SocketColour.White)))
        {
            Money(item.Item.Links?.Contains((byte)6) == true ? "Orb of Fusing" : "Jeweller's Orb",
                (item.Item.Links?.Contains((byte)6) == true ? 20 : 7) * item.Left);
            item.Left = 0; recipes.Add("six-link/socket salvage");
        }
        RareSets(pool, Money, Use);

        // Reroll three identical unique variants; explicit identities, not just the shared base type, must match.
        // Foulborn uniques are not rerolled (3.27.0c disabled the 3-to-1 recipe for them).
        foreach (var group in pool.Where(i => i.Left > 0 && i.Item.Rarity == ItemRarity.Unique && !i.Item.Corrupted && !i.Item.Mirrored
                     && !i.Item.Foulborn && Empty(i.Item))
                     .GroupBy(i => (i.Item.TypeHash, Mods: string.Join(',', i.Item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => m.Hash).Order()),
                         Name: string.Join(',', i.Item.NameWords))))
        {
            var list = group.ToList();
            while (list.Count >= 3)
            {
                var used = list.Take(3).ToArray();
                var source = used.OrderBy(i => i.Item.ItemLevel).First();
                // Only the explicit mods are rerolled; the unique's own implicit, enchant and hidden mods stay (a unique's
                // implicit is not the base type's, so the base's must not be put back).
                var mods = source.Item.Mods
                    .Select(m => m.Section == ModSection.Explicit && _catalog.Mods.ByHash(m.Hash) is { } definition ? definition.Roll(m.Section, rng) : m)
                    .ToList();
                var rerolled = source.Item with { Mods = mods, Quality = 0, Sockets = [], Links = null, Identified = false, Price = [] };
                rewards.Add(UniqueCatalog.WithUniqueSockets(rerolled, source.Type, _catalog, rng, fixedOnly: false));
                Use("three identical uniques", used); list.RemoveRange(0, 3);
            }
        }

        // Identical rare names: words, not just identical base types.
        foreach (var group in pool.Where(i => i.Left > 0 && i.Item.Rarity == ItemRarity.Rare && i.Item.Identified && i.Item.NameWords.Count == 2)
                     .GroupBy(i => string.Join(',', i.Item.NameWords)))
        {
            var available = group.OrderByDescending(i => i.Item.Quality).ToList();
            while (available.Count >= 2)
            {
                int count = available.Count >= 3 ? 3 : 2;
                var used = available.Take(count).ToArray();
                bool quality = used.All(i => i.Item.Quality >= 20);
                Money(count == 3 ? quality ? "Regal Orb" : "Orb of Alchemy" : quality ? "Orb of Alchemy" : "Orb of Chance");
                Use("matching rare names", used); available.RemoveRange(0, count);
            }
        }

        // Same base type in different rarities.
        // Maps of the generic tiers skip this: three of a tier in any rarity mix are a map upgrade below.
        foreach (var group in pool.Where(i => i.Left > 0 && i.Type.Components.Contains("Mods")
                         && !_genericMapUpgrades.Contains(i.Item.TypeHash)).GroupBy(i => i.Item.TypeHash))
            while (true)
            {
                var set = new[] { ItemRarity.Normal, ItemRarity.Magic, ItemRarity.Rare }
                    .Select(r => group.Where(i => i.Left > 0 && i.Item.Rarity == r).OrderByDescending(i => i.Item.Quality).FirstOrDefault()).ToArray();
                if (set.Any(i => i is null)) break;
                if (group.FirstOrDefault(i => i.Left > 0 && i.Item.Rarity == ItemRarity.Unique) is { } unique)
                { Use("four rarities", [.. set.Select(i => i!), unique]); Money("Orb of Chance", 5); }
                else
                {
                    var used = set.Select(i => i!).ToArray();
                    Money(used.All(i => i.Item.Quality >= 20) ? "Orb of Alchemy" : "Orb of Augmentation",
                        used.Where(i => i.Item.Rarity != ItemRarity.Normal).All(i => !i.Item.Identified) ? 2 : 1);
                    Use("three rarities", used);
                }
            }

        // Five matching magic/rare bases (maps: only corrupted ones, never Valdo's); neither socketed contents nor special components may disappear.
        foreach (var group in pool.Where(i => i.Left > 0 && i.Type.Components.Contains("Mods") && Empty(i.Item)
                         && i.Item.Rarity is ItemRarity.Magic or ItemRarity.Rare
                         && (!i.Item.Corrupted || i.Type.Name is "Breach Ring" or "Thief's Trinket" || i.Type.Id.Contains("Talisman") || CurrencyEffects.IsMap(i.Item, i.Type))
                         && (!CurrencyEffects.IsMap(i.Item, i.Type) || (i.Item.Corrupted && i.Type.Id != "Metadata/Items/Maps/MapKeyReliquary")))
                     .GroupBy(i => (i.Item.TypeHash, i.Item.Rarity)))
        {
            var list = group.ToList();
            while (list.Count >= 5)
            {
                var used = list.Take(5).ToArray();
                var output = Fresh(used.OrderBy(i => i.Item.ItemLevel).First()) with { Identified = false };
                if (used[0].Type.Name is "Breach Ring" or "Thief's Trinket") output = output with { Corrupted = true };
                rewards.Add(output); Use("five matching bases", used); list.RemoveRange(0, 5);
            }
        }

        // Three matching essences or maps. Currency remainders are returned, not silently sold.
        foreach (var group in pool.Where(i => i.Left > 0 && _upgrades.ContainsKey(i.Item.TypeHash)
            && (i.Item.Rarity != ItemRarity.Unique || !_genericMapUpgrades.Contains(i.Item.TypeHash))).GroupBy(i => i.Item.TypeHash))
        {
            var entries = group.ToList();
            int cost = _upgradeCosts.GetValueOrDefault(group.Key, 3);
            int count = entries.Sum(i => i.Left) / cost;
            if (count == 0) continue;
            int consumed = count * cost;
            foreach (var i in entries) { int take = Math.Min(consumed, i.Left); i.Left -= take; consumed -= take; }
            var target = _catalog.ByHash(_upgrades[group.Key])!;
            if (target.Stackable) currency[target.Hash] = currency.GetValueOrDefault(target.Hash) + count;
            else for (int n = 0; n < count; n++) rewards.Add(ItemCatalog.Create(target) with { ItemLevel = entries.Min(i => i.Item.ItemLevel) });
            recipes.Add($"{cost}-to-one upgrade");
            if (entries[0].Type.Stackable)
                foreach (var i in entries.Where(i => i.Left > 0)) { rewards.Add(i.Item with { StackSize = (ushort)i.Left }); i.Left = 0; }
        }

        if (_catalysts.Length > 1)
            foreach (var catalyst in _catalysts)
            {
                var stacks = pool.Where(i => i.Left > 0 && i.Item.TypeHash == catalyst.Hash).ToList();
                int exchanges = stacks.Sum(i => i.Left) / 3;
                var outputs = CatalystOutputs(catalyst.Hash);
                if (exchanges == 0 || outputs.Length == 0) continue;
                SpendStacks(stacks, exchanges * 3);
                for (int n = 0; n < exchanges; n++)
                {
                    // Shown as "A random Catalyst" and drawn on accept (Reveal), as the scarab recipes.
                    if (Hidden(_randomCatalystText, RandomCatalystKey, catalyst.Hash.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } hidden)
                    { rewards.Add(hidden); continue; }
                    var output = outputs[rng.Next(outputs.Length)];
                    currency[output.Hash] = currency.GetValueOrDefault(output.Hash) + 1;
                }
                recipes.Add("three matching catalysts");
            }

        // Three tattoos of one tribe vendor into one random tattoo of that tribe (tattoos.md, "Vendor"; the weights
        // live in TattooCatalogue.VendorPool because the client tables carry the tribe but not the recipe weights).
        // Loyalty, Makanga and event-only tattoos count as tattoos of their tribe on the input side.
        // By base type id: TattooCatalogue.Find also matches part of a name, which takes an Awl for a Brawler tattoo.
        static int TattooTribe(string id) => TattooCatalogue.All.FirstOrDefault(entry => entry.Id == id)?.Tribe ?? -1;
        foreach (var group in pool.Where(i => i.Left > 0 && TattooTribe(i.Type.Id) is >= 0 and <= 9)
                     .GroupBy(i => TattooTribe(i.Type.Id)).ToList())
        {
            var entries = group.ToList();
            int count = entries.Sum(i => i.Left) / 3;
            if (count == 0) continue;
            int consumed = count * 3;
            foreach (var entry in entries) { int take = Math.Min(consumed, entry.Left); entry.Left -= take; consumed -= take; }
            for (int n = 0; n < count; n++)
            {
                recipes.Add("three tattoos of one tribe");
                if (TattooCatalogue.VendorTattoo(group.Key, rng) is { } name
                    && TattooCatalogue.Create(_catalog, name) is { } tattoo)
                    // Shown as "A random <tribe> Tattoo" and drawn again on accept (Reveal).
                    rewards.Add(Hidden(_randomTattooTexts[group.Key], RandomTattooKey,
                        group.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)) ?? tattoo);
            }
            // Currency remainders are returned, not silently sold (like the essence block above).
            foreach (var entry in entries.Where(i => i.Left > 0))
            {
                rewards.Add(entry.Item with { StackSize = (ushort)entry.Left });
                entry.Left = 0;
            }
        }

        foreach (var entry in pool.Where(i => i.Left > 0
            && (i.Type.Id.StartsWith("Metadata/Items/MapFragments/CurrencyBreachFragment", StringComparison.Ordinal)
                || i.Type.Id.StartsWith("Metadata/Items/MapFragments/BreachFragment", StringComparison.Ordinal))))
        {
            Money("Metadata/Items/MapFragments/CurrencyBrequelBossKey", entry.Left);
            entry.Left = 0;
            recipes.Add("legacy breachstone for a hivebrain gland");
        }

        // Veiled Scarab (poewiki: "became a random scarab when right-clicked or vendored"): each one sold is one random
        // scarab of the seller's league drop pool, as its right-click reveal (Game.DrawStacked with Game.DropsFor),
        // drawn when the sale is accepted.
        var scarabs = ScarabsFor(player);
        bool veiledSold = false;
        foreach (var veiled in pool.Where(i => i.Left > 0 && i.Type.Id == Game.VeiledScarab))
            for (; veiled.Left > 0 && scarabs.Draw(rng) is { } scarab; veiled.Left--, veiledSold = true)
                rewards.Add(RandomScarab(scarab, []));
        if (veiledSold) recipes.Add("Veiled Scarabs for random scarabs"); // none drawn: the generic price applies

        ScarabRecipes(pool, rewards, recipes, rng, scarabs);
        FlaskRecipes(pool, rewards, recipes, rng, Has, Spend);

        // 40 quality must be covered by disjoint item subsets, not floor(total / 40).
        foreach (var group in pool.Where(i => i.Left > 0 && i.Item.Quality > 0 && QualityCurrency(i) is not null).GroupBy(QualityCurrency))
        {
            var singles = group.Where(i => i.Item.Rarity == ItemRarity.Normal && i.Item.Quality >= 20 && !LinkedRgb(i.Item)).ToArray();
            foreach (var single in singles) { Money(group.Key!); Use("20 quality", single); }
            var remaining = group.Where(i => i.Left > 0).OrderByDescending(i => i.Item.Quality).ToList();
            foreach (var used in QualityGroups(remaining))
            { Money(group.Key!); Use("40 total quality", used.ToArray()); }
        }

        foreach (var remainder in pool.Where(i => i.Left > 0 && usedCurrency.Contains(i.Item.TypeHash)))
        { rewards.Add(remainder.Item with { StackSize = (ushort)remainder.Left }); remainder.Left = 0; }

        pool.AddRange(unpriced);
        foreach (var i in pool.Where(i => i.Left > 0))
        {
            foreach (int type in UnpricedSpecialTypes(i.Item).Order()) LogUnpricedOnce(type);
            int amount = i.Left;
            i.Left = 0;
            foreach (int type in SpecialTypes(i.Item).Order())
                if (FossilSellPayouts.TryGetValue(type, out var payout)) Money(payout.Currency, payout.Count * amount);
            if (i.Item.Sockets.Count == 6 && i.Item.Links?.Contains((byte)6) == true)
                Money("Orb of Fusing", 20 * amount);
            else if (i.Item.Sockets.Count == 6 && i.Item.Sockets.All(s => s.Colour is >= SocketColour.Red and <= SocketColour.White))
                Money("Jeweller's Orb", 7 * amount);
            else if (LinkedRgb(i.Item)) Money("Chromatic Orb", amount);
            else if (i.Type.Name == "Mirror of Kalandra")
            { Money("Exalted Orb", 2 * amount); Money("Regal Orb", 5 * amount); Money("Divine Orb", amount); }
            else if (i.Type.Name is "Portal Scroll" or "Armourer's Scrap" or "Blacksmith's Whetstone" or "Orb of Transmutation" or "Orb of Alteration")
                Money("Scroll of Wisdom", amount * (i.Type.Name == "Portal Scroll" ? 1 : i.Type.Name == "Armourer's Scrap" ? 2 : 4));
            else if (!i.Item.Identified && i.Item.Rarity != ItemRarity.Normal)
            {
                Money("Transmutation Shard", amount * (i.Item.Rarity == ItemRarity.Magic ? 2 : 5));
            }
            else if (i.Item.Rarity == ItemRarity.Rare && i.Item.Mods.Count(m => m.Section == ModSection.Explicit) is var affixes && affixes is 2 or 6)
                Money(affixes == 2 ? "Orb of Scouring" : "Orb of Augmentation", amount);
            else
            {
                var special = i.Item.Mods.SelectMany(m => _sellTypes.GetValueOrDefault(m.Hash) ?? []).Where(t => t >= 9).ToHashSet();
                if (special.Contains(34)) { Money("Scroll Fragment", amount); continue; }
                // No table settles these types, so the item sells at its ordinary price (ModPrice below)
                // instead of refusing the whole sale; each type is logged once.
                var price = ModPrice(i.Item);
                if (price.Alteration == 0 && price.Alchemy == 0) Money("Scroll Fragment", amount);
                else { if (price.Alteration > 0) Money("Alteration Shard", price.Alteration * amount); if (price.Alchemy > 0) Money("Alchemy Shard", price.Alchemy * amount); }
            }
        }

        // Normalize the quote's shards before sending the offer (inventory stacking also handles existing remainders).
        foreach (var hash in currency.Keys.ToList())
            if (_catalog.ByHash(hash) is { BecomesWhenFull: true } type && _catalog.Row(type.FullStackRow) is { } full)
            { int count = currency[hash] / type.MaxStack; currency[hash] %= type.MaxStack; currency[full.Hash] = currency.GetValueOrDefault(full.Hash) + count; }
        foreach (var (hash, count) in currency.OrderBy(p => p.Key))
            for (int left = count; left > 0;)
            {
                var type = _catalog.ByHash(hash)!;
                int n = Math.Min(left, type.MaxStack); left -= n;
                rewards.Add(ItemCatalog.Create(type) with { StackSize = (ushort)n });
            }
        return new(rewards, recipes);
    }

    // A league with a basic-sale multiplier deliberately excludes the regular deterministic recipes. Basic selling remains useful, with the
    // LocalExile configurable reward multiplier applied after combining like shards, before full-stack normalization.
    Quote BasicSale(IEnumerable<InventoryItem> offered, double multiplier)
    {
        var money = new Dictionary<string, long>();
        void Add(string name, long count) => money[name] = checked(money.GetValueOrDefault(name) + count);
        var placements = offered.ToArray();
        if (placements.Select(i => i.Id).Distinct().Count() != placements.Length)
            throw new ArgumentException("Duplicate vendor ingredient id");
        var returned = new List<Item>();
        foreach (var placement in placements)
        {
            var item = placement.Item;
            var type = Type(item);
            int count = item.StackSize;
            foreach (int sellType in UnpricedSpecialTypes(item).Order()) LogUnpricedOnce(sellType);
            foreach (int sellType in SpecialTypes(item).Order())
                if (FossilSellPayouts.TryGetValue(sellType, out var payout)) Add(payout.Currency, (long)payout.Count * count);
            if (type.Class == "StackableCurrency")
            {
                // No client table prices any other currency's basic sale (CurrencyItems carries no price
                // column), so refuse just this stack -- return it in the offer and log it -- instead of
                // throwing and refusing the whole trade.
                int? wisdoms = type.Name switch
                {
                    "Portal Scroll" => 1, "Armourer's Scrap" => 2,
                    "Blacksmith's Whetstone" or "Orb of Transmutation" or "Orb of Alteration" => 4,
                    _ => null,
                };
                if (wisdoms is null)
                {
                    returned.Add(item);
                    System.Console.WriteLine($"[gateway] vendor: basic sale refused {type.Name} x{count}: no table price; item returned");
                }
                else Add("Scroll of Wisdom", (long)wisdoms.Value * count);
            }
            else if (!item.Identified && item.Rarity != ItemRarity.Normal)
            {
                Add("Transmutation Shard", (item.Rarity == ItemRarity.Magic ? 2L : 5L) * count);
            }
            else
            {
                var modPrice = ModPrice(item);
                if (modPrice.Alteration == 0 && modPrice.Alchemy == 0) Add("Scroll Fragment", count);
                else
                {
                    Add("Alteration Shard", (long)modPrice.Alteration * count);
                    Add("Alchemy Shard", (long)modPrice.Alchemy * count);
                }
            }
        }
        multiplier = double.IsFinite(multiplier) ? Math.Clamp(multiplier, 0, 1) : 0;
        var totals = new Dictionary<uint, long>();
        foreach (var (name, count) in money)
        {
            var type = Exact(name) ?? throw new InvalidOperationException($"Vendor reward missing: {name}");
            totals[type.Hash] = checked(totals.GetValueOrDefault(type.Hash) + (long)Math.Floor(count * multiplier));
        }
        foreach (var hash in totals.Keys.ToArray())
            if (_catalog.ByHash(hash) is { BecomesWhenFull: true } type && _catalog.Row(type.FullStackRow) is { } full)
            {
                totals[full.Hash] = checked(totals.GetValueOrDefault(full.Hash) + totals[hash] / type.MaxStack);
                totals[hash] %= type.MaxStack;
            }
        var rewards = new List<Item>();
        foreach (var (hash, count) in totals.OrderBy(x => x.Key))
            for (long left = count; left > 0;)
            {
                var type = _catalog.ByHash(hash)!;
                int amount = (int)Math.Min(left, type.MaxStack);
                rewards.Add(ItemCatalog.Create(type) with { StackSize = (ushort)amount });
                left -= amount;
            }
        rewards.AddRange(returned);
        return new(rewards, placements.Length == 0 ? [] : ["basic sale"]);
    }

    void RecipeUniques(List<Ingredient> pool, List<Item> rewards, Random rng, Func<string, int, bool> has,
        Func<string, int, bool> spend, Action<string, Ingredient[]> use)
    {
        var offered = pool.Where(i => i.Item.Rarity == ItemRarity.Unique && !i.Item.Mirrored && Empty(i.Item)).ToArray();
        var uniques = _uniques;
        Ingredient? FindNamed(string name, bool allowCorrupted = true)
        {
            if (uniques.Find(name) is not { } definition || definition.Name != name
                || uniques.NameWord(definition) is not uint word || Exact(definition.BaseTypeId) is not { } type)
                return null;
            // A Foulborn unique never stands in for its regular version in a recipe (poewiki "Foulborn unique item").
            return offered.FirstOrDefault(i => i.Left > 0 && !i.Item.Foulborn && (allowCorrupted || !i.Item.Corrupted) && i.Type.Hash == type.Hash && i.Item.NameWords.Contains(word));
        }

        // The base type picks one of several uniques of one name (Combat Focus is on three jewel bases).
        bool Award(string name, Ingredient[] materials, string? baseType = null)
        {
            if ((baseType is null ? uniques.Find(name) : uniques.Find(name, baseType)) is not { } definition || definition.Name != name) return false;
            // The reward cannot be below the unique's own minimum level: its base's drop level, the definition's floor and
            // the drop table's row (UniqueCatalog.Reforge applies the same three against an Ancient Orb).
            int minimum = Math.Max(Exact(definition.BaseTypeId)?.DropLevel ?? 0, definition.MinDropLevel ?? 0);
            if (DropDataProvider.Default.Current.UniqueDropLevelsOrEmpty.TryGetValue(definition.Name, out var dropLevel))
                minimum = Math.Max(minimum, dropLevel.MinDropLevel);
            // A gem's own item level does not count (as the Iron Ring recipe, which keeps the ring's).
            byte itemLevel = (byte)Math.Max(materials.Where(i => _catalog.Gem(i.Type) is null).Select(i => i.Item.ItemLevel).DefaultIfEmpty().Min(), minimum);
            if (uniques.Create(definition with { ItemLevel = itemLevel }, rng) is not { } reward) return false;
            var influence = materials[0].Item.Influences;
            if (influence is ItemInfluence.Shaper or ItemInfluence.Elder
                && materials.All(i => i.Item.Influences == influence))
                reward = reward with { Influences = influence };
            rewards.Add(reward);
            use(name, materials);
            return true;
        }

        // Combat Focus (3.20.0, poewiki and poedb): an uncorrupted gem with the Prismatic tag (GemTags
        // "random_element", by the gem's own variant, the support gem included) at 20% quality and two different rings
        // of Ruby, Sapphire and Topaz, of any rarity; the jewel blocks the element of the ring left out. Estimated: it
        // comes before the other recipes, rare sets included; 20% is a minimum and the gem's level does not matter; a
        // mirrored gem or ring does not count, any other ring does, corrupted, unidentified, split, influenced,
        // fractured or Foulborn too; each gem and pair gives one jewel, as often as the offer allows; the jewel's item
        // level is the lowest ring's, not below the unique's minimum; each jewel takes the least valuable gem (lowest
        // level, then experience, then quality, then item id), the two ring types with the most rings left, ties going
        // to the type with the cheapest ring, and the cheapest ring of each (lowest rarity, then identified, then
        // lowest item id).
        static (ItemRarity, bool, uint) Cost(Ingredient i) => (i.Item.Rarity, !i.Item.Identified, i.Id);
        bool FocusRing(Ingredient i) => i.Left > 0 && !i.Item.Mirrored
            && i.Type.Name is "Ruby Ring" or "Sapphire Ring" or "Topaz Ring";
        var prismatics = pool.Where(i => i.Left > 0 && i.Item.Quality >= 20 && !i.Item.Corrupted && !i.Item.Mirrored)
            .Select(i => (Item: i, Gem: _catalog.Gem(i.Type)))
            .Where(p => p.Gem is { } gem && _gemFamilies.HasTag(p.Item.Type.Row, gem.Variant(p.Item.Item.GemVariant).Index, "random_element"))
            .OrderBy(p => p.Gem!.Level(p.Item.Item.GemExperience)).ThenBy(p => p.Item.Item.GemExperience)
            .ThenBy(p => p.Item.Item.Quality).Select(p => p.Item);
        foreach (var prismatic in prismatics)
        {
            var pair = pool.Where(FocusRing)
                .GroupBy(i => i.Type.Name, (type, rings) => (Type: type, Count: rings.Count(), Ring: rings.MinBy(Cost)!))
                .OrderByDescending(g => g.Count).ThenBy(g => Cost(g.Ring)).Take(2).ToArray();
            if (pair is not [var a, var b] || !Award("Combat Focus", [a.Ring, b.Ring, prismatic], (a.Type, b.Type) switch
                {
                    ("Ruby Ring", "Topaz Ring") or ("Topaz Ring", "Ruby Ring") => "Metadata/Items/Jewels/JewelStr", // Crimson Jewel
                    ("Sapphire Ring", "Topaz Ring") or ("Topaz Ring", "Sapphire Ring") => "Metadata/Items/Jewels/JewelInt", // Cobalt Jewel
                    _ => "Metadata/Items/Jewels/JewelDex", // Viridian Jewel
                }))
                break;
        }

        if (offered.Length < 2) return;
        var rings = offered.Where(i => i.Left > 0 && i.Type.Class == "Ring").Take(60).ToArray();
        if (rings.Length == 60) Award("Loreweave", rings);

        while (has("Orb of Fusing", 1)
            && FindNamed("Soul Taker", allowCorrupted: false) is { } axe && FindNamed("Heartbreaker", allowCorrupted: false) is { } dagger
            && Award("Kingmaker", [axe, dagger]))
            spend("Orb of Fusing", 1);

        while (has("Orb of Fusing", 1)
            && FindNamed("Feastbind", allowCorrupted: false) is { } feast
            && FindNamed("Faminebind", allowCorrupted: false) is { } famine
            && Award("The Retch", [feast, famine]))
            spend("Orb of Fusing", 1);

        while (FindNamed("Berek's Grip") is { } grip && FindNamed("Berek's Pass") is { } pass
            && FindNamed("Berek's Respite") is { } respite && Award("The Taming", [grip, pass, respite]))
        {
        }
    }

    static bool Empty(Item i) => i.Sockets.All(s => s.Gem is null);
    static bool Weapon(ItemCatalog.BaseType t) => t.Components.Contains("Weapon") && t.Class != "FishingRod";
    static bool TwoHanded(ItemCatalog.BaseType t) => t.Class is "Bow" or "Staff" or "Warstaff" || t.Class.StartsWith("Two Hand");
    static bool Armour(ItemCatalog.BaseType t) => t.Class is "Helmet" or "Body Armour" or "Gloves" or "Boots" or "Shield";
    static string? QualityCurrency(Ingredient i) => i.Type.Components.Contains("SkillGem") ? "Gemcutter's Prism"
        : Weapon(i.Type) ? "Blacksmith's Whetstone" : Armour(i.Type) ? "Armourer's Scrap"
        : i.Type.Class.Contains("Flask") ? "Glassblower's Bauble" : null;

    static IEnumerable<List<Ingredient>> QualityGroups(List<Ingredient> entries)
    {
        int total = entries.Sum(i => i.Item.Quality);
        var groups = new List<List<Ingredient>>();
        // For small offers, try to reach the theoretical maximum by choosing groups together. Bound the search;
        // larger offers and unsolved partitions have a deterministic least-overfill fallback.
        int budget = 32768;
        if (entries.Count <= 16 && total >= 80 && Partition((1 << entries.Count) - 1, total, total / 40))
            return groups;
        groups.Clear();
        while (QualitySubset(entries) is { Count: > 0 } group)
        {
            groups.Add(group);
            foreach (var entry in group) entries.Remove(entry);
        }
        return groups;

        bool Partition(int available, int quality, int needed)
        {
            if (needed == 0) return true;
            if (quality < 40 * needed || budget <= 0) return false;
            return Choose(0, 0, 0);

            bool Choose(int next, int mask, int sum)
            {
                if (budget-- <= 0) return false;
                if (sum >= 40)
                {
                    if (!Partition(available ^ mask, quality - sum, needed - 1)) return false;
                    groups.Add(entries.Where((_, index) => (mask & (1 << index)) != 0).ToList());
                    return true;
                }
                int previous = -1;
                for (int i = next; i < entries.Count && budget > 0; i++)
                {
                    int value = entries[i].Item.Quality;
                    if ((available & (1 << i)) == 0 || value == previous) continue;
                    previous = value;
                    if (sum + value <= quality - (needed - 1) * 40 && Choose(i + 1, mask | (1 << i), sum + value))
                        return true;
                }
                return false;
            }
        }
    }

    static List<Ingredient>? QualitySubset(List<Ingredient> entries)
    {
        var sums = new Dictionary<int, List<Ingredient>> { [0] = [] };
        foreach (var i in entries)
            foreach (var (sum, list) in sums.ToArray())
            {
                if (sum >= 40) continue;
                int next = sum + i.Item.Quality;
                if (!sums.TryGetValue(next, out var before) || before.Count > list.Count + 1) sums[next] = [.. list, i];
            }
        return sums.Where(p => p.Key >= 40).OrderBy(p => p.Key).ThenBy(p => p.Value.Count).Select(p => p.Value).FirstOrDefault();
    }

    public static bool LinkedRgb(Item item)
    {
        int offset = 0;
        foreach (int size in item.Links ?? [])
        {
            var colours = item.Sockets.Skip(offset).Take(size).Select(s => s.Colour).ToHashSet(); offset += size;
            if (colours.Contains(SocketColour.Red) && colours.Contains(SocketColour.Green) && colours.Contains(SocketColour.Blue)) return true;
        }
        return false;
    }

    void RareSets(List<Ingredient> pool, Action<string, int> money, Action<string, Ingredient[]> use)
    {
        bool Quality(Ingredient i) => i.Type.Class is "Ring" or "Amulet" or "Belt" || i.Item.Quality >= 20;
        var rares = pool.Where(i => i.Left > 0 && i.Item.Rarity == ItemRarity.Rare && Empty(i.Item))
            .OrderBy(i => i.Item.ItemLevel).ToList();
        var influences = Enum.GetValues<ItemInfluence>().Where(influence => influence != ItemInfluence.None);
        foreach (bool unidentified in new[] { true, false })
            foreach (var influence in influences)
                while (TakeRareSet(rares.Where(i => i.Left > 0 && i.Item.Influences == influence
                    && (!unidentified || !i.Item.Identified)).ToList()) is { } influencedSet)
                {
                    // Since 3.28.0: 1 Exalted Orb, 2 when every item is unidentified (was 2 or 4 Exalted Shards).
                    money("Exalted Orb", unidentified ? 2 : 1);
                    use("full influenced rare set", influencedSet);
                }

        foreach (int mode in new[] { 3, 1, 2, 0 })
            foreach (int floor in new[] { 75, 60, 1 })
                while (TakeRareSet(rares.Where(i => i.Left > 0 && i.Item.ItemLevel >= floor
                    && ((mode & 1) == 0 || !i.Item.Identified) && ((mode & 2) == 0 || Quality(i))).ToList()) is { } set)
                {
                    int level = set.Min(i => i.Item.ItemLevel);
                    money(level >= 75 ? "Regal Orb" : level >= 60 ? "Chaos Orb" : "Orb of Chance",
                        1 + (set.All(i => !i.Item.Identified) ? 1 : 0) + (set.All(Quality) ? 1 : 0));
                    use("full rare set", set);
                }
    }

    // Gilded Fossil's "Item sells for much more to vendors" implicits (Mods DoubleModSellPrice1-9, sell types
    // DelveFossilSellPrice1-9 = ModSellPriceTypes rows 20-28) each add one fixed payout to the item's price. No client
    // table holds the payouts: these are poewiki "Gilded Fossil"'s outcomes (sampled in 3.27; 3.28 changed some, so
    // they are a best reading). The client shows the payout as a hidden item; this offer shows the real currency.
    static readonly Dictionary<int, (string Currency, int Count)> FossilSellPayouts = new()
    {
        [20] = ("Chaos Orb", 3), [21] = ("Divine Orb", 1), [22] = ("Orb of Alchemy", 5),
        [23] = ("Stacked Deck", 3), [24] = ("Orb of Alteration", 20), [25] = ("Albino Rhoa Feather", 5),
        [26] = ("Vaal Orb", 5), [27] = ("Mirror Shard", 2), [28] = ("Vaal Orb", 10),
    };

    // The special sell types (>= 9) on one item's mods: these keep the item out of the recipes.
    HashSet<int> SpecialTypes(Item item) => item.Mods
        .SelectMany(m => _sellTypes.GetValueOrDefault(m.Hash) ?? [])
        .Where(t => t >= 9).ToHashSet();

    // The special sell types no table settles (not 34, not a Gilded Fossil payout), for one item. These sell at the
    // item's ordinary price (ModPrice) instead of refusing the whole sale; each type is logged once per gateway process.
    HashSet<int> UnpricedSpecialTypes(Item item)
    {
        var types = SpecialTypes(item);
        types.RemoveWhere(t => t == 34 || FossilSellPayouts.ContainsKey(t));
        return types;
    }

    void LogUnpricedOnce(int type)
    {
        // Quotes run on several players' connections at once; the set is shared by the one vendor table.
        lock (_loggedUnpricedTypes)
            if (!_loggedUnpricedTypes.Add(type)) return;
        System.Console.WriteLine($"[gateway] vendor: special sell type {type} has no table price; the item sells without a special reward");
    }

    static Ingredient[]? TakeRareSet(List<Ingredient> eligible)
    {
        var set = new List<Ingredient>();
        foreach (string slot in new[] { "Helmet", "Body Armour", "Gloves", "Boots", "Belt", "Amulet", "Ring", "Ring" })
            if (eligible.FirstOrDefault(i => i.Type.Class == slot && !set.Contains(i)) is { } item) set.Add(item);
        if (set.Count != 8) return null;
        if (eligible.FirstOrDefault(i => Weapon(i.Type) && TwoHanded(i.Type)) is { } two)
            return [.. set, two];
        var weapons = eligible.Where(i => Weapon(i.Type) && !TwoHanded(i.Type)).Take(2).ToList();
        if (weapons.Count == 0) return null;
        var offhand = eligible.FirstOrDefault(i => i.Type.Class == "Shield") ?? weapons.Skip(1).FirstOrDefault();
        return offhand is not null ? [.. set, weapons[0], offhand] : null;
    }

    public (int Alteration, int Alchemy) ModPrice(Item item)
    {
        if (item.Rarity == ItemRarity.Normal || !item.Identified) return (0, 0);
        int alteration = 0, alchemy = 0;
        var fractured = item.FracturedIndexes();
        foreach (var (entry, index) in item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit))
        {
            if (_catalog.Mods.ByHash(entry.Hash) is not { } mod) continue;
            bool max = Enumerable.Range(0, mod.Stats.Count).Any(i => { var range = mod.RangeAt(i); return range.Min < range.Max; })
                && Enumerable.Range(0, mod.Stats.Count).All(i => i < entry.Values.Count && entry.Values[i] >= mod.RangeAt(i).Max);
            int multiplier = fractured.Contains(index) ? 4 : 1;
            string family = _sellFamilies.GetValueOrDefault(entry.Hash, "");
            if (family is "Strength" or "Dexterity" or "Intelligence") { alteration += 2 * multiplier; continue; }
            if (family == "IncreasedLife") { alteration += (mod.Id == "IncreasedLife1" ? 2 : 4) * multiplier; continue; }
            if (family == "AllAttributes") { alteration += (max ? 4 : 3) * multiplier; continue; }
            if (family == "AllResistances") { alteration += (max ? 6 : 3) * multiplier; continue; }
            if (family == "LocalEnergyShield" || family == "LocalIncreasedPhysicalDamagePercentAndAccuracyRating")
            { alteration += 3 * multiplier; continue; }
            if (family == "MovementVelocity") { alteration += 4 * multiplier; continue; }
            foreach (int price in _sellTypes.GetValueOrDefault(entry.Hash) ?? [])
                switch (price)
                {
                    case 0: alteration += (max ? 2 : 1) * multiplier; break;
                    case 1: alteration += 2 * multiplier; break;
                    case 2: alteration += (max ? 8 : 4) * multiplier; break;
                    case 3: alteration += 8 * multiplier; break;
                    case 4: alchemy += (max ? 3 : 1) * multiplier; break;
                    case 5: alchemy += (max ? 7 : 2) * multiplier; break;
                    case 6: alchemy += 4 * multiplier; break;
                    case 7: alchemy += 4 * multiplier; break;
                    case 8: alchemy += 8 * multiplier; break;
                }
        }
        bool doubled = item.Mods.Any(m => _catalog.Mods.ByHash(m.Hash)?.Stats.Select((s, n) =>
            s.Id == Stat.LocalItemSellPriceDoubled && n < m.Values.Count && m.Values[n] != 0).Any(x => x) == true);
        return doubled ? (alteration * 2, alchemy * 2) : (alteration, alchemy);
    }
}

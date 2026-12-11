using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>The ordinary bench's live client recipes, costs, class filters and guaranteed modifiers.</summary>
public sealed class BenchCrafting
{
    readonly ItemCatalog catalog;
    readonly ItemRolls rolls;
    readonly string folder;

    public BenchCrafting(ItemCatalog catalog, ItemRolls rolls, string folder = "data")
    {
        this.catalog = catalog;
        this.rolls = rolls;
        this.folder = folder;
        _all = Load(catalog, folder);
        _recipeUnlocks = LoadRecipeUnlocks();
        _unlockObjects = LoadUnlockObjects(_recipeUnlocks);
    }

    public sealed record Recipe(int Row, string Name, ModCatalog.Mod? Mod, ModCatalog.Mod? Enchant,
        int Action, int Sockets, int Links, string Colours, IReadOnlySet<int> Classes,
        IReadOnlyList<(uint Currency, int Amount)> Costs, IReadOnlyList<int> Unlocks);
    public sealed record Result(Item Item, IReadOnlyList<(uint Currency, int Amount)> Costs);
    public sealed record RecipeUnlock(int Row, int RecipeId, string Description, int? UnlockAreaRow, string? UnlockAreaId);
    public sealed record RecipeUnlockObject(int Row, int WorldAreaRow, string AreaId, string ObjectType, int RecipeId, string Description);
    readonly IReadOnlyList<Recipe> _all;
    readonly IReadOnlyList<RecipeUnlock> _recipeUnlocks;
    readonly IReadOnlyList<RecipeUnlockObject> _unlockObjects;
    public IReadOnlyList<Recipe> All => _all;
    public IReadOnlyList<RecipeUnlock> RecipeUnlocks => _recipeUnlocks;
    public IReadOnlyList<RecipeUnlockObject> UnlockObjects => _unlockObjects;
    public IEnumerable<int> UnlockFlags => All.SelectMany(r => r.Unlocks).Where(i => i > 0).Distinct();
    public IReadOnlyList<RecipeUnlockObject> UnlockObjectsForArea(string areaId) =>
        [.. UnlockObjects.Where(u => u.RecipeId > 0 && string.Equals(u.AreaId, areaId, StringComparison.OrdinalIgnoreCase))];
    public IReadOnlyList<int> UnlocksForArea(string areaId) =>
        [.. UnlockObjectsForArea(areaId).Select(u => u.RecipeId)
            .Concat(RecipeUnlocks.Where(u => u.RecipeId > 0 && string.Equals(u.UnlockAreaId, areaId, StringComparison.OrdinalIgnoreCase)).Select(u => u.RecipeId))
            .Distinct()];
    public RecipeUnlock? UnlockByRecipeId(int recipeId) => RecipeUnlocks.FirstOrDefault(u => u.RecipeId == recipeId);
    public Recipe? Find(int row) => All.FirstOrDefault(r => r.Row == row);
    public bool IsCrafted(ItemMod mod) => mod.Section == ModSection.Explicit && catalog.Mods.ByHash(mod.Hash)?.Domain == 9;

    // A chromatic socket roll that never lands on a colour the item bans (it may stay white).
    SocketColour RollColour(Item item, (int Str, int Dex, int Int) requirements, Random rng) =>
        CurrencyEffects.RollAllowed(item, catalog.Mods, requirements, rng);

    public Result? Apply(int row, Item item, Random rng) => Apply(row, item, rng, chanceUnique: null);

    public Result? Apply(int row, Item item, Random rng, Func<Item, Random, Item?>? chanceUnique)
    {
        if (Find(row) is not { } recipe || catalog.ByHash(item.TypeHash) is not { } type ||
            !recipe.Classes.Contains(type.ClassRow) || item.Mirrored || item.Vestigial || !item.Components.Contains("Mods") ||
            // A base the client marks Unmodifiable (BaseItemTypes.Unmodifiable: Valdo Maps, the pinnacle maps, the Sanctum
            // research items) takes no currency change at all (ItemRolls.TryModifiable).
            type.Unmodifiable) return null;
        bool socketCraft = recipe.Sockets > 0 || recipe.Links > 0 || recipe.Colours.Length > 0;
        bool lockedByCorruption = ItemModStats.IsLockedByCorruption(item, catalog.Mods);
        if (lockedByCorruption && !socketCraft) return null;
        // Client FUN_141d54f70:193-195 rejects unidentified items unconditionally before socket crafts.
        if (!item.Identified) return null;
        var costs = recipe.Costs.ToList();
        Item? result = null;
        if (socketCraft)
        {
            // Client rejects socketed gems on Sockets (FUN_141d51ba0), Links (FUN_141d54f70) and Colours (FUN_141d51d50).
            if (item.Sockets.Any(s => s.Gem is not null)) return null;
            int capacity = CurrencyEffects.LocalSocketCapacity(item, type, catalog.Mods);
            bool allLinked = ItemModStats.LocalValue(item, catalog.Mods, Stat.LocalAllSocketsLinked) != 0;
            var requirements = catalog.Requirements(type);
            var localStats = ItemModStats.Local(item, catalog.Mods);
            bool HasLocal(uint stat) => localStats.GetValueOrDefault(stat) > 0;
            int abyssCount = item.Sockets.Count(s => s.Colour == SocketColour.Abyss);
            if (recipe.Sockets > 0)
            {
                if (HasLocal(Stat.LocalHasNoSockets) || HasLocal(Stat.LocalOneSocketEachColourOnly)
                    || HasLocal(Stat.LocalSixLinkedWhiteSockets) || HasLocal(Stat.LocalHasXSockets)
                    || HasLocal(Stat.LocalSixLinkedSockets) || HasLocal(Stat.LocalSixLinkedRandomSockets)
                    || HasLocal(Stat.LocalCannotHaveNonAbyssalSockets))
                    return null;
                int count = recipe.Sockets;
                if (count > capacity || count < abyssCount || count == item.Sockets.Count) return null;
                int wantedOrdinary = count - abyssCount;
                var ordinary = item.Sockets.Where(s => s.Colour != SocketColour.Abyss).Take(wantedOrdinary).ToList();
                // 3.29: sockets the bench adds are white (unless LocalSocketsCannotBeWhite); retained sockets keep their colours.
                while (ordinary.Count < wantedOrdinary) ordinary.Add(new(CurrencyEffects.NewSocketColour(item, catalog, type, rng)));
                var sockets = new List<ItemSocket>(count);
                sockets.AddRange(ordinary);
                sockets.AddRange(item.Sockets.Where(s => s.Colour == SocketColour.Abyss));
                // Preserve links between retained ordinary sockets; added and abyssal sockets begin unlinked.
                var links = new List<byte>();
                int left = wantedOrdinary;
                foreach (int group in item.Links ?? Enumerable.Repeat((byte)1, item.Sockets.Count).ToArray())
                { if (left == 0) break; int take = Math.Min(group, left); links.Add((byte)take); left -= take; }
                while (left-- > 0) links.Add(1);
                for (int a = 0; a < abyssCount; a++) links.Add(1);
                if (allLinked)
                {
                    // "All Sockets Linked" keeps every ordinary socket in one group; abyssal sockets stay single.
                    links = [.. wantedOrdinary > 0 ? [(byte)wantedOrdinary] : Array.Empty<byte>(),
                        .. Enumerable.Repeat((byte)1, abyssCount)];
                }
                result = item with { Sockets = sockets, Links = links };
            }
            else if (recipe.Links > 0)
            {
                if (HasLocal(Stat.LocalHasNoSockets) || HasLocal(Stat.LocalAllSocketsLinked)
                    || HasLocal(Stat.LocalSixLinkedWhiteSockets) || HasLocal(Stat.LocalSixLinkedSockets)
                    || HasLocal(Stat.LocalSixLinkedRandomSockets))
                    return null;
                int count = item.Sockets.Count, link = recipe.Links;
                int linkable = count - abyssCount;
                if (linkable < link || count > capacity) return null;
                var links = new byte[] { (byte)link }.Concat(Enumerable.Repeat((byte)1, count - link)).ToArray();
                if ((item.Links ?? Enumerable.Repeat((byte)1, count).ToArray()).SequenceEqual(links)) return null;
                result = item with { Links = links };
            }
            else
            {
                if (HasLocal(Stat.LocalHasNoSockets) || HasLocal(Stat.LocalAllSocketsAreWhite)
                    || HasLocal(Stat.LocalOneSocketEachColourOnly) || HasLocal(Stat.LocalSixLinkedWhiteSockets)
                    || HasLocal(Stat.LocalSixLinkedRandomSockets) || HasLocal(Stat.LocalAllSocketsAreRed)
                    || HasLocal(Stat.LocalAllSocketsAreGreen) || HasLocal(Stat.LocalAllSocketsAreBlue)
                    || HasLocal(Stat.LocalCannotHaveNonAbyssalSockets))
                    return null;
                if ((recipe.Colours.Contains('R') && HasLocal(Stat.LocalCannotHaveRedSockets))
                    || (recipe.Colours.Contains('G') && HasLocal(Stat.LocalCannotHaveGreenSockets))
                    || (recipe.Colours.Contains('B') && HasLocal(Stat.LocalCannotHaveBlueSockets))
                    || (recipe.Colours.Contains('W') && HasLocal(Stat.LocalSocketsCannotBeWhite)))
                    return null;
                // 3.29 replaced the single-colour crafts with "At Least N Non-White Sockets" ("NN"/"NNN"/"NNNN" in
                // CraftingBenchOptions SocketColours): the colours are rerolled and the result keeps at least N coloured.
                int need = recipe.Colours.Length;
                int fixedWhite = Math.Max(0, localStats.GetValueOrDefault(Stat.LocalHasXWhiteSockets));
                bool CanRecolour(ItemSocket socket) => socket.Colour == SocketColour.White || SocketColours.IsColoured(socket.Colour);
                var ordinary = Enumerable.Range(0, item.Sockets.Count).Where(i => CanRecolour(item.Sockets[i])).ToArray();
                if (need == 0 || ordinary.Length - fixedWhite < need || capacity == 0) return null;
                int pinnedCount = Math.Min(fixedWhite, ordinary.Length);
                var pinned = new HashSet<int>();
                foreach (int i in ordinary)
                    if (pinned.Count < pinnedCount && item.Sockets[i].Colour == SocketColour.White) pinned.Add(i);
                foreach (int i in ordinary)
                    if (pinned.Count < pinnedCount) pinned.Add(i);
                var rollable = ordinary.Where(i => !pinned.Contains(i)).ToArray();
                var sockets = item.Sockets.ToArray();
                foreach (int i in pinned) sockets[i] = sockets[i] with { Colour = SocketColour.White };
                for (int attempt = 0; attempt < 25 && (attempt == 0 || sockets.Count(s => SocketColours.IsColoured(s.Colour)) < need); attempt++)
                    foreach (int i in rollable)
                        sockets[i] = sockets[i] with
                        {
                            Colour = RollColour(item, requirements, rng),
                        };
                foreach (int i in rollable)
                {
                    if (sockets.Count(s => SocketColours.IsColoured(s.Colour)) >= need) break;
                    if (sockets[i].Colour == SocketColour.White)
                        sockets[i] = sockets[i] with { Colour = CurrencyEffects.AllowedColour(item, catalog.Mods, requirements, rng) };
                }
                result = item with { Sockets = sockets };
            }
            if (lockedByCorruption)
            {
                if (catalog.Find(CurrencyEffects.VaalOrb) is not { } vaal) return null;
                costs.Add((vaal.Hash, recipe.Costs.Sum(c => c.Amount)));
            }
        }
        else if (recipe.Mod is { } mod)
        {
            if (item.Rarity == ItemRarity.Unique || type.ModDomain is not (1 or 2)) return null;
            var mods = item.Mods.ToList();
            var crafted = mods.Where(IsCrafted).ToList();
            int limit = 1;
            foreach (var existing in mods)
                if (catalog.Mods.ByHash(existing.Hash) is { } definition)
                    for (int i = 0; i < definition.Stats.Count && i < existing.Values.Count; i++)
                    {
                        uint stat = definition.Stats[i].Id;
                        if (stat == Stat.ItemGenerationCanHaveMultipleCraftedMods && existing.Values[i] > 0) limit = Math.Max(limit, 3);
                        else if (stat == Stat.LocalCanHaveAdditionalCraftedMods) limit += existing.Values[i];
                    }
            if (Enumerable.Range(0, mod.Stats.Count).Any(i =>
                mod.Stats[i].Id == Stat.ItemGenerationCanHaveMultipleCraftedMods && mod.RangeAt(i).Min > 0))
                limit = Math.Max(limit, 3);
            bool conflict(ItemMod m) => catalog.Mods.ByHash(m.Hash) is { } other &&
                (other.Hash == mod.Hash || other.Families.Intersect(mod.Families).Any());
            var remove = crafted.Where(conflict).ToList();
            if (crafted.Count >= limit && remove.Count == 0)
            { if (crafted.Count != 1) return null; remove = crafted; }
            // The client relabels Craft to "Replace" (CraftingModReplace) and sends the ordinary request; one crafted
            // mod is swapped for the recipe's price alone ("You cannot replace multiple crafted modifiers").
            if (remove.Count > 0)
            {
                if (remove.Count > 1 || remove.Any(m => item.FracturedIndexes().Any(i => ReferenceEquals(item.Mods[i], m)))) return null;
                mods.RemoveAll(remove.Contains);
            }
            var explicits = mods.Where(m => m.Section == ModSection.Explicit).ToList();
            // A rare item's own caps (settings, and the Simplex bases' implicit adjustment); a magic item may hold one.
            var (maxPrefix, maxSuffix) = item.Rarity == ItemRarity.Rare ? rolls.RareMaxAffixes(item) : (1, 1);
            int maxEach = mod.GenerationType == ItemRolls.Prefix ? maxPrefix : maxSuffix;
            if (explicits.Any(conflict) || explicits.Count(m => catalog.Mods.ByHash(m.Hash)?.GenerationType == mod.GenerationType) >= maxEach) return null;
            mods.Add(mod.Roll(ModSection.Explicit, rng));
            result = item with { Mods = mods, Rarity = item.Rarity == ItemRarity.Normal ? ItemRarity.Magic : item.Rarity, Identified = true };
        }
        else if (recipe.Enchant is { } enchant)
            result = item with { Mods = [.. item.Mods.Where(m => m.Section != ModSection.Enchant), enchant.Roll(ModSection.Enchant, rng)] };
        else if (recipe.Action is 0 or 1)
        {
            bool Remove(ItemMod m) => recipe.Action == 0 ? IsCrafted(m) : m.Section == ModSection.Enchant;
            if (!item.Mods.Any(Remove) || item.Mods.Where((m, i) => item.FracturedIndexes().Contains(i)).Any(Remove)) return null;
            result = item with { Mods = [.. item.Mods.Where(m => !Remove(m))] };
        }
        else if (recipe.Action == 7)
        {
            // Client FUN_141d50e60:83-140 refuses uniques, socketed gems, synthesised, fractured, Eldritch implicits,
            // and Runesmithing enchants (Tags "village_runesmithing_enchant").
            if (item.Rarity == ItemRarity.Unique
                || item.Sockets.Any(s => s.Gem is not null)
                || item.Synthesised
                || item.FracturedCount > 0
                || rolls.HasEldritchImplicit(item)
                || HasRunesmithingEnchant(item))
                return null;
            if (chanceUnique?.Invoke(item, rng) is { } chancedUnique)
            {
                result = chancedUnique;
            }
            else
            {
                var rarity = (ItemRarity)rng.Next(3);
                // Flasks and tinctures are magic-only (ItemRolls.IsMagicOnly): the reroll can never make one rare.
                if (rarity == ItemRarity.Rare && (item.Components.Contains("Flask") || item.Components.Contains("Tincture")))
                    rarity = ItemRarity.Magic;
                result = rolls.Roll(item, rarity, rng) with { Identified = true };
            }
        }
        else if (recipe.Action is 8 or 9)
        {
            if (item.Rarity != ItemRarity.Rare) return null;
            int count = recipe.Action == 8 ? 3 : 1;
            result = RerollAffixes(item, type, count, rng);
        }
        if (result is null) return null;
        return new(ItemRolls.ClearForesee(result), costs.GroupBy(c => c.Currency).Select(g => (g.Key, g.Sum(c => c.Amount))).ToList());
    }

    bool HasRunesmithingEnchant(Item item) =>
        item.Mods.Any(m => m.Section == ModSection.Enchant
            && catalog.Mods.ByHash(m.Hash)?.Tags.Contains("village_runesmithing_enchant") == true);

    Item? RerollAffixes(Item item, ItemCatalog.BaseType type, int count, Random rng)
    {
        var rules = new MetacraftRules(item, catalog.Mods);
        var candidates = item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !rules.Protected(p.i))
            .Where(p => catalog.Mods.ByHash(p.m.Hash) is not null).OrderBy(_ => rng.Next()).Select(p => p.i).ToList();
        if (candidates.Count < count) return null;
        var removed = candidates.Take(count).ToHashSet();
        var mods = item.Mods.Where((_, i) => !removed.Contains(i)).ToList();
        var present = mods.Where(m => m.Section == ModSection.Explicit).Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        var (maxPrefix, maxSuffix) = rolls.RareMaxAffixes(item);
        for (int n = 0; n < count; n++)
        {
            var pool = rolls.Pool(type, item).Where(p =>
                rules.Allows(p.Mod) &&
                present.Count(m => m.GenerationType == p.Mod.GenerationType)
                    < (p.Mod.GenerationType == ItemRolls.Prefix ? maxPrefix : maxSuffix) &&
                !present.Any(m => m.Hash == p.Mod.Hash || m.Families.Intersect(p.Mod.Families).Any())).ToList();
            if (pool.Count == 0) return null;
            long value = rng.NextInt64(pool.Sum(p => (long)p.Weight));
            var selected = pool[^1].Mod;
            foreach (var candidate in pool)
            { if (value < candidate.Weight) { selected = candidate.Mod; break; } value -= candidate.Weight; }
            present.Add(selected);
            mods.Add(selected.Roll(ModSection.Explicit, rng));
        }
        return item with { Mods = mods };
    }

    static IReadOnlyList<Recipe> Load(ItemCatalog catalog, string folder)
    {
        if (!ClientTables.Has("CraftingBenchOptions") || !ClientTables.Has("CraftingItemClassCategories")) return [];
        var cats = ClientTables.Table("CraftingItemClassCategories");
        ModCatalog.Mod? Mod(ClientRow r, string key) => r.IntOrNull(key) is int mod ? catalog.Mods.Row(mod) : null;
        var result = new List<Recipe>();
        foreach (var r in ClientTables.Table("CraftingBenchOptions"))
        {
            int row = r.Index;
            if (r.Bool("IsDisabled") || r.Bool("IsAreaOption") || r.Bool("MapDevice")) continue;
            var classes = r.Ints("ItemClasses").ToHashSet();
            if (classes.Count == 0)
                foreach (int category in r.Ints("CraftingItemClassCategories"))
                    classes.UnionWith(cats[category].Ints("ItemClasses"));
            var costs = r.Ints("Cost_BaseItemTypes").Zip(r.Ints("Cost_Values"),
                (b, n) => (catalog.Row(b)!.Hash, n)).ToList();
            result.Add(new(row, r.Text("Name")!, Mod(r, "AddMod"), Mod(r, "AddEnchantment"),
                r.Int("CraftingBenchCustomAction"), r.Int("Sockets"),
                r.Int("Links"), r.Text("SocketColours")!, classes, costs,
                r.Ints("RecipeIds").ToList()));
        }
        return result;
    }

    static IReadOnlyList<RecipeUnlock> LoadRecipeUnlocks()
    {
        if (!ClientTables.Has("RecipeUnlockDisplay")) return [];
        var areas = ClientTables.Has("WorldAreas") ? ClientTables.Table("WorldAreas") : null;
        var result = new List<RecipeUnlock>();
        foreach (var r in ClientTables.Table("RecipeUnlockDisplay"))
        {
            int recipeId = r.Int("RecipeId");
            if (recipeId <= 0) continue;
            int? areaRow = r.IntOrNull("UnlockArea");
            string? areaId = areaRow is >= 0 and int row && areas is not null && row < areas.Count ? areas[row].Text("Id") : null;
            result.Add(new(r.Index, recipeId, r.Text("Description") ?? "", areaRow, areaId));
        }
        return result;
    }

    static IReadOnlyList<RecipeUnlockObject> LoadUnlockObjects(IReadOnlyList<RecipeUnlock> displays)
    {
        if (!ClientTables.Has("RecipeUnlockObjects") || !ClientTables.Has("WorldAreas")) return [];
        var areas = ClientTables.Table("WorldAreas");
        var descById = displays.GroupBy(d => d.RecipeId).ToDictionary(g => g.Key, g => g.First().Description);
        var result = new List<RecipeUnlockObject>();
        foreach (var r in ClientTables.Table("RecipeUnlockObjects"))
        {
            int recipeId = r.Int("RecipeId");
            int? areaRow = r.IntOrNull("WorldAreasKey");
            string? objectType = r.TextOrNull("InheritsFrom");
            if (recipeId <= 0 || areaRow is not (>= 0 and int row) || row >= areas.Count
                || string.IsNullOrEmpty(objectType))
                continue;
            if (areas[row].TextOrNull("Id") is not { Length: > 0 } areaId) continue;
            result.Add(new(r.Index, row, areaId, objectType, recipeId, descById.GetValueOrDefault(recipeId, "")));
        }
        return result;
    }
}

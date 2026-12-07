using System.Collections.Immutable;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Persistent generated offers; local generation assumptions are documented in protocol/17-npcs.md.</summary>
public static class VendorStock
{
    public sealed record Cost(uint Currency, uint Amount);
    public sealed record Entry(Guid Token, int RefreshAt, CharacterSaves.SavedItem Item, bool Sold = false,
        List<Cost>? Price = null);
    public sealed record State(int Level, List<Entry> Entries, int OfferedTier = 0);
    /// <summary>A buy window. With a <paramref name="Key"/> its tabs are the native ones the client labels itself, unless
    /// <paramref name="Labelled"/>: development tabs added after them need their names sent.</summary>
    public sealed record Window(List<NpcShops.ShopTab> Tabs, string Key, Dictionary<uint, Guid> Finite, bool Labelled = false);

    /// <summary>Builds the stock of a vendor profile kind in place of the generic equipment stock; a module registers one per
    /// kind (<see cref="Providers"/>). Its stock is kept per account and league, not per character, and its entries stay until the
    /// provider's <see cref="Stamp"/> rises.</summary>
    public interface IProvider
    {
        int Slots { get; }
        /// <summary>The account's progress stamp; the stock is rebuilt when it rises above the saved one.</summary>
        int Stamp(AccountStash account);
        Item? Generate(int slot, int stamp, GenerateContext context);
        /// <summary>Goods always on offer next to the generated slots (not finite).</summary>
        IEnumerable<Item> Offers(ItemCatalog items, VendorPrices price, LeagueRules rules);
        /// <summary>Sort key of a good in the window.</summary>
        int Order(Item item, ItemCatalog items);
    }
    public sealed record GenerateContext(ItemCatalog Items, ItemRolls Rolls, VendorPrices Price, Random Random);
    static ImmutableDictionary<string, IProvider> _providers = ImmutableDictionary<string, IProvider>.Empty.WithComparers(StringComparer.Ordinal);
    /// <summary>The providers by <see cref="VendorProfile"/> kind.</summary>
    public static IReadOnlyDictionary<string, IProvider> Providers => _providers;

    /// <summary>Registers the provider of a vendor profile kind (replacing one of the same kind), removed when disposed or when
    /// <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable Provide(string owner, string kind, IProvider provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(provider);
        ImmutableInterlocked.Update(ref _providers, d => d.SetItem(kind, provider));
        return GameEventOwners.Own(owner, new Undo(() =>
            ImmutableInterlocked.Update(ref _providers, d => d.TryGetValue(kind, out var p) && ReferenceEquals(p, provider) ? d.Remove(kind) : d)));
    }
    sealed class Undo(Action undo) : IDisposable { public void Dispose() => undo(); }

    public static string Key(string npc, string league) => "vendors.stock." + league + "." +
        (VendorCatalog.Default.Find(npc) is { } p && Providers.ContainsKey(p.Kind) ? p.Kind : npc);

    static bool IsAccountKey(string key) => Providers.Keys.Any(k => key.EndsWith("." + k, StringComparison.Ordinal));

    /// <summary>Rolls an item's mods, sockets and links on a base, then prices it: the tail every generated offer shares.</summary>
    public static Item? Finish(GenerateContext ctx, ItemCatalog.BaseType? type, ItemRarity rarity, int itemLevel) =>
        Build(ctx, type, rarity, itemLevel) is { } built ? ctx.Price.Price(built) : null;

    /// <summary>The rolled item of <see cref="Finish"/> before it is priced, for a provider that sets its own price.</summary>
    public static Item? Build(GenerateContext ctx, ItemCatalog.BaseType? type, ItemRarity rarity, int itemLevel,
        ItemInfluence influences = ItemInfluence.None)
    {
        var (items, rolls, random) = (ctx.Items, ctx.Rolls, ctx.Random);
        if (type is not { Supported: true }) return null;
        var item = ItemCatalog.Create(type, random: random) with { ItemLevel = (byte)itemLevel,
            Influences = influences,
            Quality = type.Components.Contains("Quality") && random.Next(10) == 0 ? (byte)random.Next(1,21) : (byte)0 };
        item = rolls.Roll(item, rarity, random);
        int max = CurrencyEffects.MaximumSockets(item, type);
        if (max > 0)
        {
            int capacity = CurrencyEffects.SocketCapacity(item, type);
            var choices = (capacity == 4
                ? new[] { (Count: 1, Weight: 100), (Count: 2, Weight: 90), (Count: 3, Weight: 80), (Count: 4, Weight: 30) }
                : new[] { (Count: 1, Weight: 50), (Count: 2, Weight: 120), (Count: 3, Weight: 100),
                    (Count: 4, Weight: 30), (Count: 5, Weight: 5), (Count: 6, Weight: 1) }).Where(c => c.Count <= max).ToArray();
            int draw = random.Next(choices.Sum(c => c.Weight)), sockets = 1;
            foreach (var c in choices) { draw -= c.Weight; if (draw < 0) { sockets = c.Count; break; } }
            var links = ItemCatalog.RollSocketLinks(sockets, random);
            item = item with { Sockets = [.. Enumerable.Range(0, sockets).Select(_ => new ItemSocket(
                SocketColours.Roll(items.Requirements(type), itemLevel, item.Quality, random)))], Links = links };
        }
        // Rare stock was unidentified in the capture; keep its rolled affixes in the saved server item.
        if (rarity == ItemRarity.Rare) item = item with { Identified = false };
        return item;
    }

    public static bool Consume(string character, string key, Guid token, AccountStash? account = null) => Saves.Atomically(() =>
    {
        bool shared = IsAccountKey(key) && account is not null;
        var json = shared ? account!.ModuleData(key) : CharacterSaves.ModuleData(character, key);
        if (json is null) return false;
        var state = JsonSerializer.Deserialize<State>(json)!;
        int i = state.Entries.FindIndex(e => e.Token == token && !e.Sold);
        if (i < 0) return false;
        state.Entries[i] = state.Entries[i] with { Sold = true };
        if (shared) account!.ChangeModuleData(key,_ => JsonSerializer.Serialize(state));
        else CharacterSaves.ChangeModuleData(character, key, _ => JsonSerializer.Serialize(state));
        return true;
    });

    public static Window Open(string character, string league, string npc, int level, ItemCatalog items,
        ItemRolls rolls, SkillCatalog skills, IReadOnlyCollection<int> gems, Func<uint> nextId, LeagueRules rules,
        bool hardMode, List<string> notes, bool refreshKirac = false, Random? random = null, AccountStash? account = null)
    {
        random ??= Random.Shared;
        if (npc.Equals(WhakanoNpcId, StringComparison.OrdinalIgnoreCase))
            return OpenWhakano(character, league, npc, level, items, rules, hardMode, notes, nextId, random);
        var profile = VendorCatalog.Default.Find(npc);
        if (profile is null) return new(NpcShops.Tabs(npc, items, nextId, notes, hardMode: hardMode, rules: rules), "", []);
        var price = VendorPrices.For(items, hardMode);
        string key = Key(npc, league);
        Providers.TryGetValue(profile.Kind, out var provider);
        bool shared = provider is not null && account is not null;
        int offeredTier = shared ? provider!.Stamp(account!) : 1;
        int count = provider?.Slots ?? profile.Kind switch { "Weapons" => 60, "Magic" => 40, _ => 0 };
        bool Eligible(ItemCatalog.BaseType t) => t.Supported && t.DropLevel > 0
            && t.Components.Contains("Mods") && !rules.ShopExcludedClasses.Contains(t.Class)
            && !t.Name.StartsWith('[') && !t.Id.Contains("Royale") && t.ModDomain == 1;
        var classes = profile.Kind == "Weapons"
            ? new[] { "One Hand Sword", "Two Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "Two Hand Axe",
                "One Hand Mace", "Two Hand Mace", "Dagger", "Rune Dagger", "Claw", "Bow", "Staff", "Warstaff",
                "Sceptre", "Shield", "Body Armour", "Helmet", "Gloves", "Boots", "Quiver" }
            : new[] { "Wand", "Ring", "Amulet", "Belt", "LifeFlask", "ManaFlask", "HybridFlask", "UtilityFlask", "UtilityFlaskCritical", "Tincture" };
        var pool = new Lazy<List<ItemCatalog.BaseType>>(() =>
        {
            var selected = items.All.Where(t => Eligible(t) && classes.Contains(t.Class)).ToList();
            // Flasks have their own ModDomain.
            if (profile.Kind == "Magic") selected.AddRange(items.All.Where(t => t.Supported && t.DropLevel > 0
                && !t.Id.Contains("Royale") && t.Components.Contains("Flask") && !rules.ShopExcludedClasses.Contains(t.Class)));
            return selected.DistinctBy(t => t.Row).ToList();
        });
        var candidatesByRarity = new Dictionary<ItemRarity,ItemCatalog.BaseType[][]>();
        Item? Generate(int slot)
        {
            if (provider is not null) return provider.Generate(slot, offeredTier, new(items, rolls, price, random));
            int roll = random.Next(100);
            var rarity = roll < 2 ? ItemRarity.Rare : roll < 32 ? ItemRarity.Magic : ItemRarity.Normal;
            ItemCatalog.BaseType? type;
            int itemLevel;
            {
                itemLevel = Math.Max(1, Math.Min(level, profile.TownLevel) + 2 - (int)rarity);
                if (!candidatesByRarity.TryGetValue(rarity,out var candidates))
                {
                    candidates = pool.Value.Where(t => t.DropLevel <= itemLevel
                        && price.Price(new Item(t.Hash,t.Components,t.VisualIdentity)
                            { ItemLevel=(byte)itemLevel, Rarity=rarity }) is not null)
                        .GroupBy(t => t.Class).OrderBy(g => g.Key,StringComparer.Ordinal)
                        .Select(g => { int top = g.Max(t => t.DropLevel); return g.Where(t => t.DropLevel >= top-15).ToArray(); })
                        .ToArray();
                    candidatesByRarity[rarity] = candidates;
                }
                if (candidates.Length == 0) return null;
                var bases = candidates[slot % candidates.Length];
                type = bases[random.Next(bases.Length)];
                if (type.Components.Contains("Flask") && rarity == ItemRarity.Rare) rarity = ItemRarity.Magic;
                itemLevel = Math.Max(1, Math.Min(level, profile.TownLevel) + 2 - (int)rarity);
            }
            return Finish(new(items, rolls, price, random), type, rarity, itemLevel);
        }

        var state = Saves.Atomically(() =>
        {
            var json = shared ? account!.ModuleData(key) : CharacterSaves.ModuleData(character, key);
            var old = json is null ? null : JsonSerializer.Deserialize<State>(json);
            refreshKirac |= provider is not null && old is not null && offeredTier > old.OfferedTier;
            var entries = old is null || refreshKirac ? new List<Entry>() : new List<Entry>(old.Entries);
            bool changed = old is null || refreshKirac;
            int refreshLevels = SystemSettings.Default.VendorRefreshLevels;
            for (int i = 0; i < count; i++)
            {
                if (i < entries.Count && (provider is not null || entries[i].RefreshAt > level)) continue;
                if (Generate(i) is not { } item) { notes.Add($"No priced generated offer for {npc} slot {i}"); continue; }
                int next = refreshLevels <= 1
                    ? level + 1
                    : (i < entries.Count ? entries[i].RefreshAt + ((level - entries[i].RefreshAt) / refreshLevels + 1) * refreshLevels
                        : level + i % refreshLevels + 1);
                var entry = new Entry(Guid.NewGuid(), next, CharacterSaves.ToSaved(item, items.Mods),
                    Price:[.. item.Price.Select(p => new Cost(p.TypeHash,p.Amount))]);
                if (i < entries.Count) entries[i] = entry; else entries.Add(entry);
                changed = true;
            }
            var current = new State(Math.Max(level, old?.Level ?? level), entries,offeredTier);
            if (changed)
            {
                if (shared) account!.ChangeModuleData(key,_ => JsonSerializer.Serialize(current));
                else CharacterSaves.ChangeModuleData(character,key,_ => JsonSerializer.Serialize(current));
            }
            return current;
        });
        var goods = new List<(Item Item, Guid? Token)>();
        foreach (var entry in state.Entries.Where(e => !e.Sold))
            if (price.Price(CharacterSaves.FromSaved(entry.Item, items) with {
                Price = entry.Price is null ? [] : [.. entry.Price.Select(p => (p.Currency,p.Amount))] }) is { } item) goods.Add((item, entry.Token));
        void Supply(string name)
        {
            if (items.Find(name) is not { Supported: true } type || rules.ShopExcludedClasses.Contains(type.Class)) return;
            var item = ItemCatalog.Create(type);
            if (price.Price(item) is { } priced) goods.Add((priced, null));
        }
        if (!hardMode)
        {
            if (profile.Kind == "Weapons") { Supply("Armourer's Scrap"); if (profile.Act >= 2) Supply("Blacksmith's Whetstone"); }
            if (profile.Kind == "Magic")
            {
                foreach (string name in profile.Act == 1 ? new[] { "Orb of Transmutation", "Orb of Alteration", "Orb of Augmentation", "Portal Scroll" }
                    : profile.Act == 2 ? new[] { "Orb of Regret", "Orb of Scouring", "Portal Scroll", "Orb of Fusing", "Jeweller's Orb", "Chromatic Orb" }
                    : new[] { "Orb of Alchemy", "Orb of Chance", "Orb of Regret", "Orb of Transmutation", "Orb of Alteration", "Orb of Scouring", "Orb of Augmentation", "Portal Scroll", "Orb of Fusing", "Jeweller's Orb", "Chromatic Orb", "Glassblower's Bauble" }) Supply(name);
            }
        }
        if (provider is not null)
            foreach (var offer in provider.Offers(items, price, rules)) goods.Add((offer, null));
        var tabs = new List<NpcShops.ShopTab>();
        var finite = new Dictionary<uint, Guid>();
        void Pack(string name, IEnumerable<(Item Item, Guid? Token)> source, bool columns = false)
        {
            var page = new List<InventoryItem>(); bool[,] occupied = new bool[12,11]; int number = 1;
            void Flush() { tabs.Add(new(number == 1 ? name : $"{name} {number}", page)); page = []; occupied = new bool[12,11]; number++; }
            foreach (var (item, token) in source)
            {
                var type = items.ByHash(item.TypeHash)!;
                (byte X, byte Y)? Free()
                {
                    for (byte outer = 0; outer < (columns ? 12 : 11); outer++)
                    for (byte inner = 0; inner < (columns ? 11 : 12); inner++)
                    {
                        byte x = columns ? outer : inner, y = columns ? inner : outer;
                        if (x + type.Width > 12 || y + type.Height > 11) continue;
                        if (!Enumerable.Range(x,type.Width).Any(xx => Enumerable.Range(y,type.Height).Any(yy => occupied[xx,yy]))) return (x,y);
                    }
                    return null;
                }
                var cell = Free(); if (cell is null) { Flush(); cell = Free(); }
                if (cell is not { } at) continue;
                uint id = nextId(); page.Add(new(id,at.X,at.Y,item)); if (token is Guid t) finite[id] = t;
                for (int x=at.X; x<at.X+type.Width; x++) for(int y=at.Y; y<at.Y+type.Height;y++) occupied[x,y]=true;
            }
            if (page.Count > 0) Flush();
        }
        if (provider is not null)
            Pack("Goods", goods.OrderBy(g => provider.Order(g.Item, items)), columns:true);
        else
            Pack("Goods", goods.OrderBy(g => g.Token is null ? 1 : 0)
                .ThenByDescending(g => items.ByHash(g.Item.TypeHash)!.Width)
                .ThenByDescending(g => items.ByHash(g.Item.TypeHash)!.Height)
                .ThenBy(g => g.Token is null ? 0 : items.ByHash(g.Item.TypeHash)!.Row), columns:true);
        var remaining = gems.Select(items.Row).OfType<ItemCatalog.BaseType>().ToDictionary(t => t.Id);
        void GemSection(IEnumerable<IEnumerable<string>> groups)
        {
            var page = new List<InventoryItem>();
            byte x = 0, y = 0;
            void Flush()
            {
                if (page.Count > 0) tabs.Add(new("Gems",page));
                page = []; x = y = 0;
            }
            foreach (var group in groups)
            {
                bool placed = false;
                foreach (string id in group)
                {
                    if (!remaining.Remove(id,out var type) || items.Gem(type) is not { } gem) continue;
                    int gemLevel = profile.Act <= 9 && profile.Kind != "Gems" && !hardMode
                        ? Math.Min(gem.MaxLevel, skills.MaxLevelAt(gem.Variant(0).Effect, Math.Min(level,52))) : 1;
                    var item = ItemCatalog.Create(type) with { GemExperience = gem.ExperienceFor(gemLevel) };
                    if (price.Price(item) is not { } priced) { notes.Add($"No price for vendor gem {id}"); continue; }
                    if (y == 11) Flush();
                    page.Add(new(nextId(),x,y,priced)); placed = true;
                    if (++x == 12) { x = 0; y++; }
                }
                // Empty locked groups consume no space; the next available group begins on a fresh row.
                if (placed && x != 0) { x = 0; y++; }
            }
            Flush();
        }
        foreach (var section in VendorCatalog.Default.GemLayout(npc)) GemSection(section);
        // Uncaptured class-specific gems remain available; group them by level after the observed sections.
        var extra = remaining.Values.OrderBy(t => skills.PlayerLevelReq(items.Gem(t)!.Variant(0).Effect,1))
            .ThenBy(t => t.Row).GroupBy(t => skills.PlayerLevelReq(items.Gem(t)!.Variant(0).Effect,1))
            .Select(g => g.Select(t => t.Id).ToArray()).ToArray();
        GemSection(extra);
        if (tabs.Count == 0) tabs.Add(new("Goods", []));
        return new(tabs,key,finite);
    }

    const string WhakanoNpcId = "Metadata/NPC/League/Heist/Barber";

    static readonly string[] BlueprintRewardImplicits =
    [
        "HeistBlueprintRewardAlwaysUnique", "HeistBlueprintRewardAlwaysExperimented",
        "HeistBlueprintRewardAlwaysEnchanted", "HeistBlueprintRewardAlwaysCurrencyScarab",
        "HeistBlueprintRewardAlwaysTrinket",
    ];

    // Whakano, the Barber (Rogue Harbour; NPCShop row 31) sells finite, level-scaled Heist Blueprints with valid
    // HeistBlueprintState wings/jobs/rooms (HeistContract items are not yet writable by InstanceItems.Supported).
    static Window OpenWhakano(string character, string league, string npc, int level, ItemCatalog items,
        LeagueRules rules, bool hardMode, List<string> notes, Func<uint> nextId, Random random)
    {
        string key = Key(npc, league);
        byte bpLevel = (byte)Math.Clamp(Math.Max(level, 50), 50, 83);
        const int count = 6;
        ItemCatalog.BaseType? currency = hardMode
            ? items.Find(bpLevel >= 61 ? "Orb of Chance" : "Orb of Transmutation") ?? items.Find(NpcShops.Currency)
            : items.Find(bpLevel >= 61 ? "Orb of Alchemy" : "Orb of Chance") ?? items.Find(NpcShops.Currency);
        IReadOnlyList<(uint TypeHash, uint Amount)> fallbackPrice = currency is not null ? [(currency.Hash, 1u)] : [];

        var areaRows = ClientTables.Has("HeistAreas") && ClientTables.Has("HeistChestRewardTypes")
            ? ClientTables.Table("HeistAreas")
                .Select(r => (BaseRow: r.IntOrNull("Blueprint_BaseItemTypesKey") ?? -1,
                    Jobs: r.Ints("HeistJobsKeys").Where(j => j is >= 0 and < 255).ToArray()))
                .Where(a => a.BaseRow >= 0 && a.Jobs.Length > 0
                    && items.Row(a.BaseRow) is { Supported: true } t
                    && !rules.ShopExcludedClasses.Contains(t.Class))
                .DistinctBy(a => a.BaseRow)
                .ToArray()
            : [];
        int escape = -1;
        var rewardRooms = new List<(int Row, int Min, int Max, int Weight, HashSet<int> Jobs)>();
        if (areaRows.Length > 0)
        {
            var rewards = ClientTables.Table("HeistChestRewardTypes");
            for (int row = 0; row < rewards.Count; row++)
            {
                var r = rewards[row];
                string rid = r.Text("Id") ?? "";
                if (rid == "EscapeRoom") { escape = row; continue; }
                if (!hardMode && rid.StartsWith("HardMode", StringComparison.OrdinalIgnoreCase)) continue;
                int weight = r.IntOrNull("Weight") ?? 0;
                if (weight <= 0 || row >= 128) continue;
                rewardRooms.Add((row, r.IntOrNull("MinLevel") ?? 0, r.IntOrNull("MaxLevel") ?? 100,
                    weight, r.Ints("HeistJobsKey").ToHashSet()));
            }
        }
        var implicitPool = BlueprintRewardImplicits.Select(items.Mods.ById).OfType<ModCatalog.Mod>().ToArray();

        Item? GenerateBlueprint(int slot)
        {
            if (areaRows.Length == 0 || escape is < 0 or >= 128 || fallbackPrice.Count == 0) return null;
            var picked = areaRows[(slot + random.Next(areaRows.Length)) % areaRows.Length];
            if (items.Row(picked.BaseRow) is not { Supported: true } type) return null;
            int maxJobLevel = Math.Clamp((bpLevel - 40) / 10 + 1, 1, 5);
            int wingCount = random.Next(3, 5);
            var wings = new List<HeistWing>(wingCount);
            for (int w = 0; w < wingCount; w++)
            {
                bool revealed = w == 0;
                int jobCount = Math.Min(picked.Jobs.Length, random.Next(2, 4));
                var pickedJobs = picked.Jobs.OrderBy(_ => random.Next()).Take(jobCount).ToArray();
                var allowed = rewardRooms.Where(r => r.Min <= bpLevel && r.Max >= bpLevel && r.Jobs.Overlaps(pickedJobs)).ToArray();
                if (allowed.Length == 0) allowed = rewardRooms.Where(r => r.Min <= bpLevel && r.Max >= bpLevel).ToArray();
                if (allowed.Length == 0) return null;
                int totalWeight = allowed.Sum(r => r.Weight);
                int roomCount = random.Next(3, 7);
                var wingRooms = new List<HeistRoom>(roomCount + 2);
                for (int r = 0; r < roomCount; r++)
                {
                    int draw = random.Next(totalWeight);
                    var selected = allowed[^1];
                    foreach (var candidate in allowed)
                        if ((draw -= candidate.Weight) < 0) { selected = candidate; break; }
                    wingRooms.Add(new((byte)selected.Row, revealed && r < 2));
                }
                wingRooms.Add(new((byte)escape, revealed));
                wingRooms.Add(new((byte)escape, false));
                wings.Add(new(
                    revealed,
                    [.. pickedJobs.Select(j => new HeistJob((byte)j, (byte)random.Next(1, maxJobLevel + 1)))],
                    [.. Enumerable.Repeat((byte)0xff, jobCount)],
                    wingRooms));
            }
            uint seed = (uint)random.NextInt64(1, (long)uint.MaxValue + 1);
            var bp = ItemCatalog.Create(type) with
            {
                ItemLevel = bpLevel,
                HeistBlueprint = new HeistBlueprintState(seed, bpLevel, 1, false, wings),
                Price = fallbackPrice,
            };
            if (implicitPool.Length > 0)
                bp = bp with { Mods = [.. bp.Mods, implicitPool[random.Next(implicitPool.Length)].Roll(ModSection.Implicit, random)] };
            return bp;
        }

        var state = Saves.Atomically(() =>
        {
            var json = CharacterSaves.ModuleData(character, key);
            var old = json is null ? null : JsonSerializer.Deserialize<State>(json);
            var entries = old is null ? new List<Entry>() : new List<Entry>(old.Entries);
            bool changed = old is null;
            int refreshLevels = SystemSettings.Default.VendorRefreshLevels;
            for (int i = 0; i < count; i++)
            {
                bool validSaved = i < entries.Count && entries[i].RefreshAt > level
                    && entries[i].Item.HeistBlueprint is { Wings.Count: > 0 };
                if (validSaved) continue;
                if (GenerateBlueprint(i) is not { } bp)
                {
                    notes.Add($"No blueprint generated for {npc} slot {i}");
                    continue;
                }
                int next = refreshLevels <= 1
                    ? level + 1
                    : (i < entries.Count && entries[i].RefreshAt > 0
                        ? entries[i].RefreshAt + ((level - entries[i].RefreshAt) / refreshLevels + 1) * refreshLevels
                        : level + i % refreshLevels + 1);
                var entry = new Entry(Guid.NewGuid(), next, CharacterSaves.ToSaved(bp, items.Mods),
                    Price: [.. bp.Price.Select(p => new Cost(p.TypeHash, p.Amount))]);
                if (i < entries.Count) entries[i] = entry; else entries.Add(entry);
                changed = true;
            }
            var current = new State(Math.Max(level, old?.Level ?? level), entries);
            if (changed)
                CharacterSaves.ChangeModuleData(character, key, _ => JsonSerializer.Serialize(current));
            return current;
        });

        var page = new List<InventoryItem>();
        var finite = new Dictionary<uint, Guid>();
        byte x = 0, y = 0;
        foreach (var entry in state.Entries.Where(e => !e.Sold))
        {
            var item = CharacterSaves.FromSaved(entry.Item, items);
            if (item.HeistBlueprint is not { Wings.Count: > 0 }) continue;
            IReadOnlyList<(uint TypeHash, uint Amount)> itemPrice = entry.Price is { Count: > 0 }
                ? [.. entry.Price.Select(p => (p.Currency, p.Amount))]
                : fallbackPrice;
            if (itemPrice.Count == 0) continue;
            item = item with { Price = itemPrice };
            if (items.ByHash(item.TypeHash) is not { } type) continue;
            if (x + type.Width > 12) { x = 0; y++; }
            if (y + type.Height > 11) break;
            uint id = nextId();
            page.Add(new(id, x, y, item));
            finite[id] = entry.Token;
            x += type.Width;
        }
        return new([new("Blueprints", page)], key, finite, Labelled: true);
    }
}

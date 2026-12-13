using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>Finite, per-character Rogue Harbour stock. Each NPC has its own saved offers and purchase tokens.</summary>
static class HeistStock
{
    public const string Whakano = "Metadata/NPC/League/Heist/Barber";
    public const string Adiyah = "Metadata/NPC/League/Heist/Driver";
    const int SlotCount = 6;

    static readonly string[] BlueprintRewardImplicits =
    [
        "HeistBlueprintRewardAlwaysUnique", "HeistBlueprintRewardAlwaysExperimented",
        "HeistBlueprintRewardAlwaysEnchanted", "HeistBlueprintRewardAlwaysCurrencyScarab",
        "HeistBlueprintRewardAlwaysTrinket",
    ];

    public static VendorStock.Window Open(VendorStock.NpcWindowContext ctx)
    {
        var (character, league, npc, level, items, rules, hardMode, notes, nextId, random) =
            (ctx.Character, ctx.League, ctx.Npc, ctx.Level, ctx.Items, ctx.Rules, ctx.HardMode, ctx.Notes, ctx.NextId, ctx.Random);
        string key = VendorStock.Key(npc, league);
        bool contracts = npc == Adiyah;
        byte stockLevel = (byte)Math.Clamp(level, contracts ? 48 : 50, 83);
        ItemCatalog.BaseType? currency = hardMode
            ? items.Find(stockLevel >= 61 ? "Orb of Chance" : "Orb of Transmutation") ?? items.Find(NpcShops.Currency)
            : items.Find(stockLevel >= 61 ? "Orb of Alchemy" : "Orb of Chance") ?? items.Find(NpcShops.Currency);
        IReadOnlyList<(uint TypeHash, uint Amount)> fallbackPrice = currency is not null ? [(currency.Hash, 1u)] : [];

        HeistContractDrops? pool = null;
        Item? GenerateContract()
        {
            if (fallbackPrice.Count == 0 || rules.ShopExcludedClasses.Contains("HeistContract")) return null;
            pool ??= new HeistContractDrops(items, stockLevel, atlas: null);
            return pool.Roll(random) is { } drop ? drop.Item with { Price = fallbackPrice } : null;
        }

        bool Valid(Item item) => contracts
            ? items.ByHash(item.TypeHash) is { Class: "HeistContract" } type && HeistContractPlan.CanSign(item, type.Row)
            : item.HeistBlueprint is { Wings.Count: > 0 };

        // Lazily filter the cached Heist tables only when at least one slot actually needs generating.
        HeistTables.BlueprintAreaInfo[]? areaRows = null;
        Dictionary<int, int[]>? tiers = null;
        HeistTables.BlueprintRewardRoomInfo[]? rewardRooms = null;
        ModCatalog.Mod[]? implicitPool = null;

        Item? GenerateBlueprint(int slot)
        {
            int escape = HeistTables.EscapeRoomRow;
            if (escape is < 0 or >= 128 || fallbackPrice.Count == 0) return null;
            tiers ??= HeistJobTiers.At(stockLevel);
            areaRows ??= HeistTables.BlueprintAreas
                .Select(a => a with { Jobs = [.. a.Jobs.Where(tiers.ContainsKey)] })
                .Where(a => a.Jobs.Length > 0 && items.Row(a.BaseRow) is { Supported: true } t && !rules.ShopExcludedClasses.Contains(t.Class))
                .ToArray();
            if (areaRows.Length == 0) return null;
            rewardRooms ??= HeistTables.BlueprintRewardRooms
                .Where(r => r.HardModeOnly == hardMode && r.MinLevel <= stockLevel && r.MaxLevel >= stockLevel)
                .ToArray();
            if (rewardRooms.Length == 0) return null;
            implicitPool ??= BlueprintRewardImplicits.Select(items.Mods.ById).OfType<ModCatalog.Mod>().ToArray();

            var picked = areaRows[(slot + random.Next(areaRows.Length)) % areaRows.Length];
            if (items.Row(picked.BaseRow) is not { Supported: true } type) return null;
            int wingCount = random.Next(3, 5);
            var wings = new List<HeistWing>(wingCount);
            for (int w = 0; w < wingCount; w++)
            {
                bool revealed = w == 0;
                int jobCount = Math.Min(picked.Jobs.Length, random.Next(2, 4));
                var pickedJobs = picked.Jobs.OrderBy(_ => random.Next()).Take(jobCount).ToArray();
                var requirements = HeistJobTiers.RollWing(pickedJobs, tiers, random);
                if (requirements is null) return null;
                var allowed = rewardRooms.Where(r => r.Jobs.Overlaps(pickedJobs)).ToArray();
                if (allowed.Length == 0) allowed = rewardRooms;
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
                    requirements,
                    [.. Enumerable.Repeat((byte)0xff, jobCount)],
                    wingRooms));
            }
            uint seed = (uint)random.NextInt64(1, (long)uint.MaxValue + 1);
            var bp = ItemCatalog.Create(type) with
            {
                ItemLevel = stockLevel,
                HeistBlueprint = new HeistBlueprintState(seed, stockLevel, 1, false, wings),
                Price = fallbackPrice,
            };
            if (implicitPool.Length > 0)
                bp = bp with { Mods = [.. bp.Mods, implicitPool[random.Next(implicitPool.Length)].Roll(ModSection.Implicit, random)] };
            return bp;
        }

        var state = Saves.Atomically(() =>
        {
            var json = CharacterSaves.ModuleData(character, key);
            var old = json is null ? null : JsonSerializer.Deserialize<VendorStock.State>(json);
            var entries = old is null ? new List<VendorStock.Entry>() : new List<VendorStock.Entry>(old.Entries);
            bool changed = old is null;
            int refreshLevels = contracts ? 1 : SystemSettings.Default.VendorRefreshLevels;
            for (int i = 0; i < SlotCount; i++)
            {
                bool validSaved = i < entries.Count && entries[i].RefreshAt > level
                    && Valid(CharacterSaves.FromSaved(entries[i].Item, items));
                if (validSaved) continue;
                if ((contracts ? GenerateContract() : GenerateBlueprint(i)) is not { } offer)
                {
                    notes.Add($"No offer generated for {npc} slot {i}");
                    continue;
                }
                int next = refreshLevels <= 1
                    ? level + 1
                    : (i < entries.Count && entries[i].RefreshAt > 0
                        ? entries[i].RefreshAt + ((level - entries[i].RefreshAt) / refreshLevels + 1) * refreshLevels
                        : level + i % refreshLevels + 1);
                var entry = new VendorStock.Entry(Guid.NewGuid(), next, CharacterSaves.ToSaved(offer, items.Mods),
                    Price: [.. offer.Price.Select(p => new VendorStock.Cost(p.TypeHash, p.Amount))]);
                if (i < entries.Count) entries[i] = entry; else entries.Add(entry);
                changed = true;
            }
            var current = new VendorStock.State(Math.Max(level, old?.Level ?? level), entries);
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
            if (!Valid(item)) continue;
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
        return new([new(contracts ? "Contracts" : "Blueprints", page)], key, finite, Labelled: true);
    }
}

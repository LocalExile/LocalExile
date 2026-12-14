using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>Finite, per-character Rogue Harbour stock. Each NPC has its own saved offers and purchase tokens.</summary>
static class HeistStock
{
    public const string Whakano = "Metadata/NPC/League/Heist/Barber";
    public const string Adiyah = "Metadata/NPC/League/Heist/Driver";
    const int AdiyahContracts = 6;
    // Retail 3.29 (the user's observation and screenshot of his Purchase window): ten contracts and nothing else, one
    // under the other in the first column, at the character's level up to 83 (a level 97 character saw level 83).
    // The floor of 48 is the lowest regular contract's drop level (BaseItemTypes DropLevel of Bunker and Underbelly).
    const int WhakanoContracts = 10;

    public static VendorStock.Window Open(VendorStock.NpcWindowContext ctx)
    {
        var (character, league, npc, level, items, rules, hardMode, notes, nextId, random) =
            (ctx.Character, ctx.League, ctx.Npc, ctx.Level, ctx.Items, ctx.Rules, ctx.HardMode, ctx.Notes, ctx.NextId, ctx.Random);
        string key = VendorStock.Key(npc, league);
        bool column = npc == Whakano;
        int slots = column ? WhakanoContracts : AdiyahContracts;
        byte stockLevel = (byte)Math.Clamp(level, 48, 83);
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

        bool Valid(Item item) =>
            items.ByHash(item.TypeHash) is { Class: "HeistContract" } type && HeistContractPlan.CanSign(item, type.Row);

        var state = Saves.Atomically(() =>
        {
            var json = CharacterSaves.ModuleData(character, key);
            var old = json is null ? null : JsonSerializer.Deserialize<VendorStock.State>(json);
            var entries = old is null ? new List<VendorStock.Entry>() : new List<VendorStock.Entry>(old.Entries);
            bool changed = old is null;
            for (int i = 0; i < slots; i++)
            {
                bool validSaved = i < entries.Count && entries[i].RefreshAt > level
                    && Valid(CharacterSaves.FromSaved(entries[i].Item, items));
                if (validSaved) continue;
                if (GenerateContract() is not { } offer)
                {
                    notes.Add($"No offer generated for {npc} slot {i}");
                    break;
                }
                int next = level + 1;
                var entry = new VendorStock.Entry(Guid.NewGuid(), next, CharacterSaves.ToSaved(offer, items.Mods),
                    Price: [.. offer.Price.Select(p => new VendorStock.Cost(p.TypeHash, p.Amount))]);
                if (i < entries.Count) entries[i] = entry; else entries.Add(entry);
                changed = true;
            }
            // Stock saved with more slots (Whakano's earlier blueprints) keeps only this shop's.
            if (entries.Count > slots) { entries.RemoveRange(slots, entries.Count - slots); changed = true; }
            var current = new VendorStock.State(Math.Max(level, old?.Level ?? level), entries);
            if (changed)
                CharacterSaves.ChangeModuleData(character, key, _ => JsonSerializer.Serialize(current));
            return current;
        });

        var page = new List<InventoryItem>();
        var finite = new Dictionary<uint, Guid>();
        byte x = 0, y = 0;
        for (int slot = 0; slot < state.Entries.Count; slot++)
        {
            var entry = state.Entries[slot];
            if (entry.Sold) continue;
            var item = CharacterSaves.FromSaved(entry.Item, items);
            if (!Valid(item)) continue;
            IReadOnlyList<(uint TypeHash, uint Amount)> itemPrice = entry.Price is { Count: > 0 }
                ? [.. entry.Price.Select(p => (p.Currency, p.Amount))]
                : fallbackPrice;
            if (itemPrice.Count == 0) continue;
            item = item with { Price = itemPrice };
            if (items.ByHash(item.TypeHash) is not { } type) continue;
            if (column) { if (x > 0) { x = 0; y++; } }
            else if (x + type.Width > 12) { x = 0; y++; }
            if (y + type.Height > 11) break;
            uint id = nextId();
            page.Add(new(id, x, y, item));
            finite[id] = entry.Token;
            x += type.Width;
        }
        // Whakano's tab is the client's own numbered one ("-1-" in retail, the user's screenshot): the same 12 × 11
        // grid, sent without a name.
        return new([new("Contracts", page)], key, finite, Labelled: !column);
    }
}

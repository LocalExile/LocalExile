using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>
/// Adiyah's "Buy Contracts" (NPCTalk category <c>EndlessHeistContracts</c>, NPCShop row 37): a buy window of rolled
/// Heist contracts priced in Rogue's Markers. The offers are saved like the town vendors' generated stock
/// (<see cref="VendorStock.State"/>), so the shared purchase code sells each one once and pays from the inventory and
/// the currency stash. [estimate] the offer count, the level spread, the rarities, the prices and the restock (a new
/// character level, or every offer sold); retail publishes none of them.
/// </summary>
static class HeistContractShop
{
    const int Offers = 12;

    static string Key(Player player) => "vendors.stock." + (player.Character.League ?? "Standard") + ".HeistContracts";

    public static async Task Open(Player player)
    {
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(player.TalkingTo);
        if (npc is null || player.Sale is not null) return;
        var catalog = ItemsFor(player);
        if (catalog.Find(HeistTables.HeistCoinPath) is not { Supported: true } coin) return;
        var contracts = catalog.All.Where(t => HeistContracts.IsRandomContract(t) && t.Supported).ToArray();
        if (contracts.Length == 0) return;

        string character = CharacterName(player), key = Key(player);
        int level = player.Pools.Level;
        var rolls = RollsFor(player);
        var state = Saves.Atomically(() =>
        {
            var json = CharacterSaves.ModuleData(character, key);
            var old = json is null ? null : JsonSerializer.Deserialize<VendorStock.State>(json);
            if (old is not null && old.Level >= level && old.Entries.Any(e => !e.Sold)) return old;
            var rng = new Random();
            var entries = new List<VendorStock.Entry>(Offers);
            for (int i = 0; i < Offers; i++)
            {
                int areaLevel = Math.Clamp(level - rng.Next(0, 11), 48, HeistContracts.MaxAreaLevel);
                var eligible = contracts.Where(t => t.DropLevel <= areaLevel).ToArray();
                if (eligible.Length == 0) continue;
                var type = eligible[rng.Next(eligible.Length)];
                var item = HeistContracts.Create(type, areaLevel, rng);
                int roll = rng.Next(100);
                var rarity = roll < 10 ? ItemRarity.Rare : roll < 40 ? ItemRarity.Magic : ItemRarity.Normal;
                if (rarity != ItemRarity.Normal) item = rolls.Roll(item, rarity, rng);
                int price = (50 + item.ItemLevel * 4) * (rarity == ItemRarity.Rare ? 3 : rarity == ItemRarity.Magic ? 2 : 1);
                entries.Add(new(Guid.NewGuid(), level + 1, CharacterSaves.ToSaved(item, catalog.Mods), Price: [new(coin.Hash, (uint)price)]));
            }
            var current = new VendorStock.State(level, entries);
            CharacterSaves.ChangeModuleData(character, key, _ => JsonSerializer.Serialize(current));
            return current;
        });

        var page = new List<InventoryItem>();
        var finite = new Dictionary<uint, Guid>();
        bool[,] used = new bool[NpcShops.Tab.Width, NpcShops.Tab.Height];
        foreach (var entry in state.Entries.Where(e => !e.Sold))
        {
            var item = CharacterSaves.FromSaved(entry.Item, catalog) with
            {
                Price = entry.Price is null ? [] : [.. entry.Price.Select(p => (p.Currency, p.Amount))],
            };
            if (catalog.ByHash(item.TypeHash) is not { } type || Free(used, type.Width, type.Height) is not { } at) continue;
            uint id = ItemsOf(player).NewItemId();
            page.Add(new(id, at.X, at.Y, item));
            finite[id] = entry.Token;
        }

        const uint tab = NpcShops.FirstTabId;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        lock (player.Npcs)
            player.Shop = new OpenShop(npc, page.ToDictionary(i => i.Id, i => (tab, i))) { StockKey = key, Finite = finite };
        await PlayerOf(player).Send(InstanceInventories.AddInventory(tab, NpcShops.Tab, NpcShops.Manager, page),
            $"0x00c0 Adiyah's contract shop tab {tab}: {page.Count} contract(s)");
        player.InNpcTalk = false;
        await PlayerOf(player).Send(InstanceNpcs.Dialogue(player.TalkingTo, 0, false, [tab], [new InstanceNpcs.Choice(0, "Contracts")]),
            "0x008c open Adiyah's contract shop");
    }

    static (byte X, byte Y)? Free(bool[,] used, int width, int height)
    {
        int w = used.GetLength(0), h = used.GetLength(1);
        for (int y = 0; y + height <= h; y++)
            for (int x = 0; x + width <= w; x++)
            {
                bool clear = true;
                for (int xx = x; xx < x + width && clear; xx++)
                    for (int yy = y; yy < y + height && clear; yy++)
                        clear = !used[xx, yy];
                if (!clear) continue;
                for (int xx = x; xx < x + width; xx++)
                    for (int yy = y; yy < y + height; yy++)
                        used[xx, yy] = true;
                return ((byte)x, (byte)y);
            }
        return null;
    }
}

using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

// Janus's Research room uses the CadiroLow/Medium/High NPCShopSets. Keep the stock in the
// raid and the temporary purchase ids in the current window, as with the Atlas dealers.
internal static class Cadiro
{
    const string Key = "Betrayal.Cadiro";
    const uint Tab = NpcShops.FirstTabId + 0x31;
    internal sealed record Deal(string Npc, int X, int Y, uint Price, CharacterSaves.SavedItem[] Items);
    // Buy and CtrlBuy name the displayed inventory id. Retain its index into this
    // raid's immutable stock while the panel stays open across a module reload.
    sealed record Window(uint Npc, uint[] Ids, uint Revision);
    static string OpenKey(Player player) => Key + ".window." + player.Id;

    static bool Owner(Player player) => MapRunOf(player) is { } map
        && string.Equals(map.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    internal static string? Npc(int rank)
    {
        var set = rank switch { 3 => "CadiroHigh", 2 => "CadiroMedium", 1 => "CadiroLow", _ => null };
        if (set == null || ClientTables.Table("NPCShopSets").First("Id", set) is not { } shop)
            return null;
        return ClientTables.Table("NPCs").Where(r => r.IntOrNull("ShopSet") == shop.Index).Select(r => r.Text("Id")).FirstOrDefault();
    }

    internal static Deal? Roll(ItemCatalog items, ItemDrops drops, int rank, int level, int x, int y, Random rng)
    {
        if (Npc(rank) is not { } npc || ClientTables.Table("GoldPriceFromItemLevel").Row(level - 1) is not { } curve
            || curve.Int("ItemLevel") != level) return null;
        var stock = new List<CharacterSaves.SavedItem>();
        var shown = new HashSet<uint>();
        for (int i = 0; i < 24 && stock.Count < rank + 1; i++)
            if (drops.UniqueDrop(level, rng) is { } drop && shown.Add(drop.Item.TypeHash))
                stock.Add(CharacterSaves.ToSaved(drop.Item with { Identified = true }, items.Mods));
        // NPCShopSets identifies the tiers but contains no Cadiro prices. Scale the shared item-level
        // gold curve by rank as server tuning. Freeze the quote with the stock across re-entry.
        uint price = (uint)Math.Max(1, curve.Int("__col1") * rank);
        return stock.Count == 0 ? null : new(npc, x, y, price, [.. stock]);
    }

    public static void Register(string id)
    {
        GameEvents.AreaQuestFlags.Add(id, player => player.Layout.Id == "BetrayalSafeHouseLaboratory" && Owner(player)
            ? ["IsMapOwner"] : []);
        GameEvents.PlayerEntered.Add(id, Enter);
        GameEvents.NpcOptionPicked.Add(id, OpenDealer);
        GameEvents.NpcDialogueClosing.Add(id, Close);
        GameEvents.PlayerLeaving.Add(id, (player, _) => Close(player));
        GameEvents.PlayerDied.Add(id, (player, _) => Close(player));
        GameEvents.Packet(InstanceNpcs.BuyId).Add(id, (player, bytes) =>
            InstanceNpcs.BuyLength(bytes) is null ? Task.FromResult(false) : Buy(player, InstanceNpcs.ReadBuy(bytes).ItemId));
        GameEvents.Packet(InstanceNpcs.CtrlBuyId).Add(id, (player, bytes) =>
            InstanceNpcs.CtrlBuyLength(bytes) is null ? Task.FromResult(false) : Buy(player, InstanceNpcs.ReadCtrlBuy(bytes).ItemId));
    }

    static Task Close(Player player)
    {
        lock (player.Npcs) player.Instance?.ContentState.TryRemove(OpenKey(player), out _);
        return Task.CompletedTask;
    }

    public static async Task<bool> Create(Player player, BetrayalRun run, (int X, int Y) cell)
    {
        if (run.Plan.Member is not { Id: "Janus", Job: Job.Research } janus || LeagueFor(player).HardMode
            || !GameEvents.AllowsLoot(player) || ItemsFor(player).ById(ItemDrops.GoldId) is null
            || Roll(ItemsFor(player), DropsFor(player), janus.Rank, run.Level, cell.X, cell.Y, AreaRng(player)) is not { } deal
            || Npcs.Find(deal.Npc) is not { Supported: true })
            return false;
        if (player.Instance.ContentState.TryAdd(Key, JsonSerializer.Serialize(deal))) await Enter(player);
        return true;
    }

    static async Task Enter(Player player)
    {
        if (!player.Instance.ContentState.TryGetValue(Key, out string? stock) || !Owner(player)
            || JsonSerializer.Deserialize<Deal>(stock) is not { } deal || Npcs.Find(deal.Npc) is not { Supported: true } npc)
            return;
        lock (player.Npcs)
            if (player.Npcs.Values.Any(n => n.Npc.Id == deal.Npc)) return;
        await SpawnNpc(player, npc, deal.X, deal.Y, 0f);
    }

    // Handle before generic NPCTalk sets CadiroOfferSeen. Opening and closing without buying
    // must preserve the same offer, and taking it must only consume it in this raid.
    static async Task<bool> OpenDealer(Player player, NpcCatalog.Talk talk)
    {
        if (talk.Row is not (3754 or 3764 or 3774) || Safehouses.Current(player)?.Job != Job.Research) return true;
        var guard = GameEvents.NpcOptionGuard(player);
        uint npc, revision;
        lock (player.Npcs) (npc, revision) = (player.TalkingTo, player.NpcDialogueRevision);
        if (!Owner(player) || !GameEvents.AllowsLoot(player) || npc == 0 || player.Instance is not { } instance) return false;
        if (!instance.ContentState.TryGetValue(Key, out string? stock))
        {
            await PlayerOf(player).Tell("Cadiro has no more offers.");
            return false;
        }
        if (JsonSerializer.Deserialize<Deal>(stock) is not { } deal || ItemsFor(player).ById(ItemDrops.GoldId) is not { } gold)
            return false;
        var items = ItemsOf(player);
        var arranged = QuestRewardCatalog.Arrange(deal.Items.Select(saved =>
            (items.NewItemId(), CharacterSaves.FromSaved(saved, ItemsFor(player)) with { Price = [(gold.Hash, deal.Price)] })), ItemsFor(player));
        string key = OpenKey(player);
        string window = JsonSerializer.Serialize(new Window(npc, [.. arranged.Select(i => i.Id)], revision));
        bool Talking() => player.Instance == instance && player.TalkingTo == npc && player.NpcDialogueRevision == revision
            && player.Npcs.GetValueOrDefault(npc)?.Npc.Id == deal.Npc && player.Sale is null && (guard is null || guard());
        lock (player.Npcs)
        {
            if (!Talking() || instance.ContentState.GetValueOrDefault(Key) != stock) return false;
            instance.ContentState[key] = window;
            player.Shop = null;
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
        }
        bool Current()
        {
            lock (player.Npcs)
                return Talking() && player.Shop is null && player.NpcWindowOpen
                    && instance.ContentState.GetValueOrDefault(key) == window && instance.ContentState.ContainsKey(Key);
        }
        await Send(player, InstanceInventories.AddInventory(Tab, NpcShops.Tab, NpcShops.Manager, arranged),
            $"0x00c0 Cadiro: {arranged.Count} offers at {deal.Price} gold", still: Current);
        await Send(player, InstanceNpcs.Dialogue(npc, 0, false, [Tab], [new InstanceNpcs.Choice(0, talk.Option)]),
            "0x008c Cadiro's Offer", still: Current);
        if (Current()) await PlayerOf(player).Tell("You may purchase one of Cadiro's items.");
        return false;
    }

    static async Task<bool> Buy(Player player, uint id)
    {
        lock (player.Npcs)
            if (player.TalkingTo == 0 || player.Shop != null) return false;
        if (player.ModuleWindow != null || player.StashOpen || Volatile.Read(ref player.BenchOpen)
            || player.Instance is not { } instance || !instance.ContentState.TryGetValue(OpenKey(player), out var data)
            || JsonSerializer.Deserialize<Window>(data) is not { } window || player.TalkingTo != window.Npc) return false;
        int index = Array.IndexOf(window.Ids, id);
        if (index < 0) return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !Owner(player) || !GameEvents.AllowsLoot(player)
            || !instance.ContentState.TryGetValue(Key, out var stock) || JsonSerializer.Deserialize<Deal>(stock) is not { } deal
            || deal.Items.Length != window.Ids.Length || ItemsFor(player).ById(ItemDrops.GoldId) is not { } currency) return true;
        bool Current()
        {
            lock (player.Npcs)
                return player.Instance == instance && player.TalkingTo == window.Npc && player.NpcDialogueRevision == window.Revision
                    && player.Npcs.GetValueOrDefault(window.Npc)?.Npc.Id == deal.Npc && player.Shop is null && player.Sale is null
                    && player.NpcWindowOpen && instance.ContentState.GetValueOrDefault(OpenKey(player)) == data;
        }
        var offer = CharacterSaves.FromSaved(deal.Items[index], ItemsFor(player)) with { Price = [(currency.Hash, deal.Price)] };
        var items = ItemsOf(player);
        var gold = PersonalStashOf(player);
        ItemMoves.VendorPurchase? bought;
        lock (player.Npcs)
        {
            if (!Current()) return true;
            bought = ItemMoves.PurchaseVendor(items, null, gold, offer, ItemsFor(player), ShapeOf,
                () => instance.ContentState.TryRemove(new KeyValuePair<string, string>(Key, stock)));
        }
        if (bought == null)
        {
            await PlayerOf(player).Tell("You need enough gold and space in your inventory.");
            return true;
        }
        const byte row = PlayerInventories.MainInventory;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], bought.Bought),
            "0x00bf Cadiro purchase");
        await Send(player, InstanceEntities.Gold(gold.Gold), "0x02aa Cadiro gold balance");
        await Send(player, InstanceItems.InventoryChange(Tab, 1, window.Ids, [], NpcShops.Manager),
            "0x00bf consume Cadiro offer", still: Current);
        uint? closed = null;
        lock (player.Npcs)
        {
            if (Current())
            {
                ClearNpcDialogueState(player);
                closed = player.NpcDialogueRevision;
            }
            instance.ContentState.TryRemove(new KeyValuePair<string, string>(OpenKey(player), data));
        }
        if (closed.HasValue)
            await Send(player, InstanceNpcs.Talk(0), "0x0084 close Cadiro", still: () =>
            {
                lock (player.Npcs) return player.NpcDialogueRevision == closed && player.TalkingTo == 0;
            });
        // NPCTalk _trade_complete_ transitions this dealer only after a successful purchase.
        // The NPC's .ot disables targeting in the transitioned state.
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(window.Npc);
        if (npc != null && player.Instance == instance)
        {
            await SetQuestFlags(player, ["CadiroOfferSeen", "CadiroOfferAccepted"]);
            var complete = Npcs.TalksOf(npc.Npc).FirstOrDefault(t => t.Option == "_trade_complete_");
            if (complete?.TextAudio is { Count: > 0 } lines)
                await Send(player, InstanceNpcs.TextAudio(window.Npc, (ushort)npc.Npc.Row,
                    (ushort)lines[AreaRng(player).Next(lines.Count)]), "0x01c7 Cadiro trade complete");
            await StepNpcTransition(player, window.Npc, npc, "Cadiro trade complete");
        }
        return true;
    }
}

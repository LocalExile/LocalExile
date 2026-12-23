using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Atlas;

public static partial class AtlasAnomalies
{
    // 3.29.3d 0x140c20ea3 looks up RandomAtlasContentMiscRules (173) when binding the UI.
    const byte PerandusRules = 173;
    const uint PerandusTab = NpcShops.FirstTabId + 0x32;
    const string PerandusPanel = "atlas.perandus";
    sealed record PerandusDeals(uint Price, CharacterSaves.SavedItem[] Remaining);
    sealed class PerandusWindow(InstanceState instance, uint npc)
    {
        public readonly InstanceState Instance = instance;
        public readonly uint Npc = npc;
        public uint Revision;
        public uint ItemId;
        public string Saved = "";
    }
    static readonly Store<Player, PerandusWindow> PerandusWindows = new();

    static void RegisterPerandus(string owner)
    {
        GameEvents.AreaRuleset.Add(owner, p => p.Layout.Id == PerandusArea ? (PerandusRules, null) : null);
        GameEvents.NpcOptionPicked.Add(owner, PerandusTalk);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(owner, PerandusAction);
        GameEvents.PlayerLeaving.Add(owner, (p, _) =>
        {
            PerandusWindows.Remove(p);
            return Task.CompletedTask;
        });
    }

    static bool PerandusOwner(Player player) => MapDevice.ForInstance(player) is { ContentData: { } data } run
        && string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)
        && data.TryGetValue("atlas.anomalyLqf", out string? raw) && int.TryParse(raw, out int flag)
        && player.Character.LeagueQuestFlags.Contains(flag);

    // Cadiro is a private NPC. A party member entering first must not consume the owner's spawn.
    static async Task EnterPerandus(Player player, EncounterState state)
    {
        if (!PerandusOwner(player) || state.Cleared || Npcs.Find(CadiroPath) is not { Supported: true } npc) return;
        state.AnomalyLqf = ResolveInstanceAnomalyLqf(player);
        var (x, y) = player.Layout.Near((player.Layout.SpawnX + 18, player.Layout.SpawnY));
        await SpawnNpc(player, npc, x, y, 0f);
    }

    // Use the anomaly dealer's unique pool. The number of skips and item-level price curve
    // are server tuning. Persist both the remaining choices and their quoted price on the Atlas.
    static string? PerandusStock(Player player, int flag)
    {
        var stash = PersonalStashOf(player);
        string key = OfferKey(flag);
        string? previous = stash.ModuleData(key);
        if (previous is { Length: > 0 })
        {
            // Replace legacy or unreadable offers only while this exact queue is still current.
            try
            {
                if (JsonSerializer.Deserialize<PerandusDeals>(previous, OfferJson) is { Price: > 0, Remaining.Length: > 0 } deals
                    && deals.Remaining.All(i => i is not null && ItemsFor(player).ByHash(i.Type) is { Supported: true }))
                    return previous;
            }
            catch (JsonException) { }
        }
        var offers = RollOffer(player, false, AreaRng(player), count: 3);
        if (offers.Count == 0 || ClientTables.Table("GoldPriceFromItemLevel").Row(OfferLevel - 1) is not { } curve
            || curve.Int("ItemLevel") != OfferLevel || curve.IntOrNull("__col1") is not int price || price <= 0) return null;
        var stock = new PerandusDeals((uint)price, [.. offers.Select(i => CharacterSaves.ToSaved(i, ItemsFor(player).Mods))]);
        string saved = JsonSerializer.Serialize(stock, OfferJson);
        stash.ChangeModuleData(key, old => old == previous && stash.LeagueQuestFlags.Contains(flag) ? saved : null);
        return stash.ModuleData(key);
    }

    // NPCTalk 3784 sets CadiroOfferSeen on an ordinary click. Intercept it before the generic
    // handler so walking away without buying or declining the final deal preserves access.
    static async Task<bool> PerandusTalk(Player player, NpcCatalog.Talk talk)
    {
        if (talk.Row != 3784 || player.Layout.Id != PerandusArea) return true;
        uint npc = player.TalkingTo;
        if (npc == 0 || !Instances.TryGetValue(player.Instance, out var state) || state.Cleared
            || !PerandusOwner(player) || !GameEvents.AllowsLoot(player)) return false;
        lock (player.Npcs)
            if (player.Npcs.GetValueOrDefault(npc)?.Npc.Id != CadiroPath) return false;
        if (PerandusStock(player, state.AnomalyLqf) is not { Length: > 0 } saved) return false;
        await WorldOf(player).NpcClose("0x0084 open Cadiro's offer");
        player.ModuleWindow = PerandusPanel;
        var at = player.Walk.Position(AreaTime(player));
        player.ModuleWindowAnchor = (PerandusPanel, at.X, at.Y);
        var window = PerandusWindows.GetValue(player, _ => new(player.Instance, npc));
        await ShowPerandus(player, window, saved);
        return false;
    }

    // 0x14216ba38 → 0x140c20fb0 binds the NPC, manager-1 inventory (+0xca10), skips (+0x30c)
    // and gold price (+0x308). The client compares the last field with its own gold at 0x140c21587.
    static async Task ShowPerandus(Player player, PerandusWindow window, string saved)
    {
        var deals = JsonSerializer.Deserialize<PerandusDeals>(saved, OfferJson)!;
        var offer = new InventoryItem(ItemsOf(player).NewItemId(), 0, 0,
            CharacterSaves.FromSaved(deals.Remaining[0], ItemsFor(player)));
        var inventory = window.ItemId == 0
            ? InstanceInventories.AddInventory(PerandusTab, new(83, 0x0f, 2, 4), NpcShops.Manager, [offer], flags: 0x60)
            : InstanceItems.InventoryChange(PerandusTab, ++window.Revision, [window.ItemId], [offer], NpcShops.Manager);
        window.ItemId = offer.Id;
        window.Saved = saved;
        await Send(player, inventory, $"Cadiro offer 0x{offer.Id:x}");
        uint skips = (uint)deals.Remaining.Length - 1;
        await Send(player, InstanceWaypoints.OpenUi(0x6c, window.Npc, PerandusTab, skips, deals.Price),
            $"0x007b Cadiro offer: {deals.Price} gold, {skips} skips");
    }

    // The client sends just one byte (buy 0 at 0x14169afd0 or reject 1 at 0x14169bb60).
    // Bind that action to the exact saved offer. Payment, delivery and Atlas consumption
    // share one save transaction. Only the final rejection ends the encounter without an item.
    static async Task<bool> PerandusAction(Player player, byte[] bytes)
    {
        if (bytes is not [_, _, PerandusRules, 1, 0 or 1] || player.Layout.Id != PerandusArea) return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.ModuleWindow != PerandusPanel
            || !PerandusWindows.TryGetValue(player, out var window) || player.Instance != window.Instance
            || !Instances.TryGetValue(player.Instance, out var state) || state.Cleared
            || !GameEvents.AllowsLoot(player) || !PerandusOwner(player)) return true;
        var stash = PersonalStashOf(player);
        var catalog = ItemsFor(player);
        int flag = state.AnomalyLqf;
        string key = OfferKey(flag);
        var deals = JsonSerializer.Deserialize<PerandusDeals>(window.Saved, OfferJson)!;
        string next = bytes[4] == 1 && deals.Remaining.Length > 1
            ? JsonSerializer.Serialize(deals with { Remaining = deals.Remaining[1..] }, OfferJson) : "";
        bool Commit()
        {
            if (!stash.LeagueQuestFlags.Contains(flag) || !stash.ChangeModuleData(key, old => old == window.Saved ? next : null))
                return false;
            if (next.Length == 0) stash.ChangeLeagueQuestFlags([flag], false);
            return true;
        }
        if (bytes[4] == 0)
        {
            if (catalog.ById(ItemDrops.GoldId) is not { } gold) return true;
            var item = CharacterSaves.FromSaved(deals.Remaining[0], catalog) with { Price = [(gold.Hash, deals.Price)] };
            var items = ItemsOf(player);
            if (ItemMoves.PurchaseVendor(items, null, stash, item, catalog, ShapeOf, Commit) is not { } purchase)
            {
                await Send(player, InstanceChat.ChatLine("You need enough gold and inventory space for Cadiro's offer."),
                    "Cadiro purchase refused");
                return true;
            }
            const byte main = PlayerInventories.MainInventory;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(main), items.NextRevision(main), [], purchase.Bought),
                "0x00bf Cadiro purchase");
            await Send(player, InstanceEntities.Gold(stash.Gold), "Cadiro gold balance");
        }
        else if (!Saves.Atomically(Commit)) return true;
        if (next.Length > 0)
        {
            await ShowPerandus(player, window, next);
            return true;
        }
        state.Cleared = true;
        PerandusWindows.Remove(player);
        player.ModuleWindow = null;
        player.ModuleWindowAnchor = null;
        await global::Game.SetLeagueQuestFlags(player, [flag], on: false);
        await Send(player, InstanceInventories.RemoveInventory(PerandusTab, NpcShops.Manager), "0x00c1 end Cadiro offer");
        await SetQuestFlags(player, bytes[4] == 0 ? ["CadiroOfferSeen", "CadiroOfferAccepted"] : ["CadiroOfferSeen"]);
        await TransitionAnomalyDealerAsync(player, CadiroPath);
        await ClearInstanceAnomaly(player, state);
        return true;
    }
}

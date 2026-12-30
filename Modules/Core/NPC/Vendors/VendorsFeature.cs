using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using static Program;

static class VendorsFeature
{
    // NPCTalk 950 finishes league flag 1163; the Purchase Items row 952 requires it on the client.
    internal const int LillyGemShopLeagueFlag = 1163;
    internal static bool CampaignLilly(string id) => id is "Metadata/NPC/Act6/Lilly" or "Metadata/NPC/Act10/Lilly"
        or "Metadata/NPC/Epilogue/Lilly" or "Metadata/NPC/Epilogue/Lilly2";

    static readonly InstanceInventories.Slot AsyncTradeTab = new(83, 0x0f, 12, 12);
    static readonly ConditionalWeakTable<OpenShop, AsyncTradeShop> AsyncTradeShops = new();
    static readonly ConditionalWeakTable<Player, AsyncTradeTarget> AsyncTradeTargets = new();
    static readonly Regex AsyncPricePattern = new(@"^\s*~(?:b/o|price|exact)\s+(\d+)\s+(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex AsyncTagLinePattern = new(@"^\s*~(?:b/o|price|exact|skip)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly object NoteCodeGate = new();
    static object? _noteCodeRevision;
    static Dictionary<string, int> _noteCodes = new(StringComparer.OrdinalIgnoreCase);
    static object? _soundRevision;
    static ushort? _marketplacePurchaseSound;

    static ushort? MarketplacePurchaseSound()
    {
        lock (NoteCodeGate)
        {
            if (Equals(_soundRevision, ClientTables.CacheKey)) return _marketplacePurchaseSound;
            _marketplacePurchaseSound = ClientTables.TableOrEmpty("SoundEffects")
                .Where(r => r.TextOrNull("Id") == "MarketplacePurchaseItem")
                .Select(r => checked((ushort?)r.Index))
                .FirstOrDefault();
            _soundRevision = ClientTables.CacheKey;
            return _marketplacePurchaseSound;
        }
    }

    sealed record AsyncTradeListing(int StashTab, uint StashItemId, uint CurrencyHash, uint CurrencyAmount, bool IsGold, string ExpectedItemJson);
    sealed record AsyncTradeTarget(string OwnerAccount, string League, AsyncTradeListing Listing);
    sealed record AsyncTradeShop(string OwnerAccount, string League)
    {
        public System.Collections.Concurrent.ConcurrentDictionary<(int TabOrdinal, uint OfferId), (InventoryItem Item, AsyncTradeListing Listing)> Listings { get; } = [];
    }

    static string CanonicalAsyncTradeItem(Item item, ModCatalog mods) =>
        JsonSerializer.Serialize(
            CharacterSaves.ToSaved(item with { Note = StripTradePriceNote(item.Note), Price = [] }, mods),
            CharacterSaves.Opts);

    static Dictionary<string, int> ItemNoteCodes()
    {
        lock (NoteCodeGate)
        {
            if (Equals(_noteCodeRevision, ClientTables.CacheKey)) return _noteCodes;
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (ClientTables.Has("ItemNoteCode") && ClientTables.Has("CurrencyItems"))
            {
                var currencies = ClientTables.Table("CurrencyItems");
                foreach (var r in ClientTables.Table("ItemNoteCode"))
                {
                    string? code = r.TextOrNull("Code");
                    int? currRow = r.IntOrNull("CurrencyItem");
                    if (string.IsNullOrWhiteSpace(code) || currRow is not (>= 0 and int c) || c >= currencies.Count) continue;
                    if (currencies[c].IntOrNull("BaseItemTypesKey") is int baseRow and >= 0)
                        map.TryAdd(code.Trim(), baseRow);
                }
            }
            _noteCodes = map;
            _noteCodeRevision = ClientTables.CacheKey;
            return _noteCodes;
        }
    }

    static (uint CurrencyHash, uint Amount, bool IsGold)? TryParseAsyncTradePrice(string? note, ItemCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        foreach (string rawLine in note.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("~skip", StringComparison.OrdinalIgnoreCase)) return null;
            var m = AsyncPricePattern.Match(line);
            if (!m.Success) continue;
            if (!uint.TryParse(m.Groups[1].Value, out uint amount) || amount == 0) continue;
            string code = m.Groups[2].Value.Trim();
            if (code.Equals("gold", StringComparison.OrdinalIgnoreCase))
            {
                if (catalog.Find(ItemDrops.GoldId) is { } goldType)
                    return (goldType.Hash, amount, true);
                continue;
            }
            string canonical = code.ToLowerInvariant() switch
            {
                "c" => "chaos",
                "div" => "divine",
                "ex" or "exa" => "exalted",
                "fuse" => "fusing",
                "jew" or "jeweller" => "jewellers",
                "chrom" => "chrome",
                "alc" => "alch",
                "trans" => "transmute",
                "chanc" => "chance",
                "wis" => "wisdom",
                _ => code,
            };
            var codes = ItemNoteCodes();
            if (codes.TryGetValue(canonical, out int baseRow) && catalog.Row(baseRow) is { Supported: true } byCode)
                return (byCode.Hash, amount, false);
            if (catalog.Find(code) is { Supported: true } byName
                && byName.Name.Equals(code, StringComparison.OrdinalIgnoreCase)
                && (byName.Class is "StackableCurrency" or "MapFragment" || byName.Id == ItemDrops.GoldId))
                return (byName.Hash, amount, byName.Id == ItemDrops.GoldId);
        }
        return null;
    }

    static bool HasSkipNote(string? note) =>
        !string.IsNullOrWhiteSpace(note) && note.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(l => l.TrimStart().StartsWith("~skip", StringComparison.OrdinalIgnoreCase));

    static bool MatchesListing(AsyncTradeListing listing, string tabName, InventoryItem current, ItemCatalog catalog)
    {
        if (HasSkipNote(current.Item.Note)) return false;
        var price = TryParseAsyncTradePrice(current.Item.Note, catalog) ?? TryParseAsyncTradePrice(tabName, catalog);
        return price is { } p && p.CurrencyHash == listing.CurrencyHash && p.Amount == listing.CurrencyAmount
            && CanonicalAsyncTradeItem(current.Item, catalog.Mods) == listing.ExpectedItemJson;
    }

    // The local hideout transfer grants the visit. A shop is valid only for that visitor, owner and league.
    static string? MerchantOwner(Player player)
    {
        if (player.Character.Ssf || player.PendingTransfer is not null || player.InstanceOwner is null
            || HideoutCatalog.ByArea(player.Layout.Hash) is null || IsGuildHideoutInstance(player) || OwnHideout(player))
            return null;
        string? account = HideoutOwnerAccount(player);
        if (string.IsNullOrEmpty(account) || string.Equals(account, player.Character.Account ?? CharacterName(player),
            StringComparison.OrdinalIgnoreCase)) return null;
        var owner = InGame.Keys.FirstOrDefault(p => p.Listed && !p.Closed && !p.LeavingArea
            && string.Equals(CharacterName(p), player.InstanceOwner, StringComparison.OrdinalIgnoreCase));
        if (owner is not null && (owner.Character.Ssf || owner.Character.Hardcore != player.Character.Hardcore
            || owner.Character.LeagueForm != player.Character.LeagueForm
            || !string.Equals(owner.Character.League, player.Character.League, StringComparison.OrdinalIgnoreCase)
            || !GameEvents.CanVisitHideout(player, owner))) return null;
        return account;
    }

    static bool CurrentMerchant(Player player, OpenShop shop, AsyncTradeShop merchant)
    {
        lock (player.Npcs)
            if (!CurrentShop(player, shop, player.TalkingTo)) return false;
        return merchant.League == (player.Character.League ?? "Standard")
            && string.Equals(merchant.OwnerAccount, MerchantOwner(player), StringComparison.OrdinalIgnoreCase);
    }

    static string? StripTradePriceNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var kept = note.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !AsyncTagLinePattern.IsMatch(l))
            .ToArray();
        return kept.Length == 0 ? null : string.Join('\n', kept);
    }

    static async Task NotifyAsyncTradeOwnerSale(AsyncTradeShop asyncShop, AsyncTradeListing listing, ItemCatalog buyerCatalog)
    {
        var ownerTrade = AccountStash.ForTrade(asyncShop.OwnerAccount, buyerCatalog, asyncShop.League, solo: false);
        uint tabInv = ownerTrade.InventoryOf(listing.StashTab);
        uint tabRev = ownerTrade.NextRevision(listing.StashTab);
        var earnings = ownerTrade.TradeEarnings();
        foreach (var peer in Program.InGame.Keys)
        {
            if (peer.Closed || peer.LeavingArea || peer.Character.Ssf) continue;
            string peerAccount = peer.Character.Account ?? CharacterName(peer);
            if (!string.Equals(peerAccount, asyncShop.OwnerAccount, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(peer.Character.League ?? "Standard", asyncShop.League, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (HasTabSent(peer, ownerTrade, listing.StashTab))
                    await Send(peer, InstanceItems.InventoryChange(tabInv, tabRev, [listing.StashItemId], []),
                        $"0x00bf async-trade tab {listing.StashTab}: sold item {listing.StashItemId}");
                if (peer.TradeStashOpen)
                    await Send(peer, InstanceAsyncTrade.EncodeEarnings(earnings),
                        "0x02ae async-trade earnings updated after sale");
                if (listing.IsGold)
                {
                    uint ownerGold = AccountStash.For(AccountStash.Key(asyncShop.OwnerAccount, asyncShop.League), ItemsFor(peer)).Gold;
                    await Send(peer, InstanceEntities.Gold(ownerGold), "0x02aa gold updated after async-trade sale");
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                peer.Connection.CloseReason ??= $"async-trade sale notification failed: {ex.Message}";
                peer.Closed = true;
                peer.Connection.Disconnect();
            }
        }
    }

    internal static async Task<bool> BeginLillyGemIntroduction(Player player, uint id, SpawnedNpc npc)
    {
        if (!CampaignLilly(npc.Npc.Id) || LeagueFor(player).HardMode || player.Character.LeagueQuestFlags.Contains(LillyGemShopLeagueFlag)) return false;
        var flags = player.Character.QuestFlagsSnapshot();
        // Epilogue Lilly (NPC row 313/314) has no Virtue Gems NPCTalk intro row (row 1503 Purchase Items still requires
        // LQF 1163), and characters that already hold UnlockedLillyGemShop need LQF 1163 synced immediately.
        if (npc.Npc.Row is 313 or 314
            || npc.Npc.Id is "Metadata/NPC/Epilogue/Lilly" or "Metadata/NPC/Epilogue/Lilly2"
            || flags.Contains(GemVendorStock.LillyUnlock))
        {
            await SetLeagueQuestFlags(player, [LillyGemShopLeagueFlag]);
            return false;
        }
        // These rows have an account context, so the generic automatic-conversation selector leaves them to a module.
        var talk = Npcs.TalksOf(npc.Npc).FirstOrDefault(t => t.Introduction
            && t.StartFlag == GemVendorStock.LillyUnlock && t.Available(flags));
        if (talk is null) return false;
        await global::Game.ExecuteQuestConversation(player, id, npc, talk);
        return player.InNpcTalk;
    }

    internal static async Task FinishLillyGemIntroduction(Player player)
    {
        lock (player.Npcs)
            if (!player.InNpcTalk || player.NpcFinishFlag != GemVendorStock.LillyUnlock
                || player.Npcs.GetValueOrDefault(player.TalkingTo) is not { } npc || !CampaignLilly(npc.Npc.Id)) return;
        if (player.Character.LeagueQuestFlags.Contains(LillyGemShopLeagueFlag)) return;
        await SetLeagueQuestFlags(player, [LillyGemShopLeagueFlag]);
    }

    internal static IReadOnlySet<string> VendorQuestFlags(Player player)
    {
        var flags = player.Character.QuestFlagsSnapshot();
        if (player.Character.LeagueQuestFlags.Contains(LillyGemShopLeagueFlag)) flags.Add(GemVendorStock.LillyUnlock);
        return flags;
    }

    internal static async Task BuyFromShop(Player player, InstanceNpcs.Buy buy)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (ActiveNpcReward(player) is not null)
        {
            if (PlayerInventories.Row(buy.InventoryId) is byte rewardRow)
                await ClaimNpcReward(player, buy.ItemId, rewardRow, buy.X, buy.Y);
            else if (IsGoldNpcReward(player, buy.ItemId))
                await ClaimNpcReward(player, buy.ItemId);
            return;
        }
        if (PlayerInventories.Row(buy.InventoryId) is byte row)
            await Purchase(player,buy.ItemId,buy.U8,row,buy.X,buy.Y);
    }

    internal static async Task BuyAndSocketFromShop(Player player, InstanceNpcs.BuyAndSocket buy)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (ActiveNpcReward(player) is not null)
        {
            await ClaimNpcRewardIntoSocket(player, buy);
            return;
        }
        await PurchaseAndSocket(player, buy);
    }

    internal static async Task CtrlBuyFromShop(Player player, InstanceNpcs.CtrlBuy buy)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (ActiveNpcReward(player) is not null) { await ClaimNpcReward(player,buy.ItemId); return; }
        await Purchase(player,buy.ItemId,buy.U8);
    }

    static async Task Purchase(Player player,
        uint id, byte tabOrdinal, byte? row = null, byte x = 0, byte y = 0)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var shop = ActiveNpcShop(player);
        if (shop is null) return;
        (uint Tab, InventoryItem Item) offer;
        AsyncTradeShops.TryGetValue(shop, out var asyncShop);
        bool isAsyncTrade = asyncShop is not null;
        AsyncTradeListing? asyncListing = null;
        if (asyncShop is not null)
        {
            if (!CurrentMerchant(player, shop, asyncShop)
                || !asyncShop.Listings.TryGetValue((tabOrdinal, id), out var selected))
            {
                if (player.Commands is { } cmds) await cmds.Reply("That item is no longer available.");
                return;
            }
            offer = (NpcShops.FirstTabId + tabOrdinal, selected.Item);
            asyncListing = selected.Listing;
        }
        else
        {
            lock (player.Npcs)
                if (player.Shop != shop || !shop.Items.TryGetValue(id, out offer)) return;
        }
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        var catalog = ItemsFor(player);
        bool expandedAllowed = ExpandedInventoryGranted(player);
        bool ring3Allowed = Ring3Enabled(player);
        IReadOnlyList<InventoryItem> before = [], after = [];
        bool finite = isAsyncTrade || shop.Finite.TryGetValue(id, out _);
        shop.Finite.TryGetValue(id, out var token);
        bool Consume()
        {
            if (shop.PayResource is { } pay) return pay(player, id);
            if (asyncShop is not null)
            {
                var ownerTrade = AccountStash.ForTrade(asyncShop.OwnerAccount, catalog, asyncShop.League, solo: false);
                if (asyncListing is null || ownerTrade.TabType(asyncListing.StashTab) != StashRules.Trade) return false;
                var taken = ownerTrade.TakeMatching(asyncListing.StashTab, asyncListing.StashItemId,
                    (tabName, current) => MatchesListing(asyncListing, tabName, current, catalog), requirePublic: true);
                if (taken is null) return false;
                if (asyncListing.IsGold)
                    AccountStash.For(AccountStash.Key(asyncShop.OwnerAccount, asyncShop.League), catalog)
                        .AddGold(asyncListing.CurrencyAmount);
                else
                    ownerTrade.AddTradeEarnings(asyncListing.CurrencyHash, asyncListing.CurrencyAmount);
                var recorded = taken.Item with { Note = StripTradePriceNote(taken.Item.Note), Price = [] };
                ownerTrade.RecordTradeSale(
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    asyncListing.CurrencyHash, asyncListing.CurrencyAmount, sold: true, recorded);
                return true;
            }
            return !finite || shop.StockKey is { } key && VendorStock.Consume(CharacterName(player),key,token,PersonalStashOf(player));
        }
        var bought = offer.Item.Item;
        var gamble = isAsyncTrade ? null : Gambling.OfferOf(shop, id);
        if (gamble is not null)
        {
            // A gamble: a new item of the offer's kind at its price. It need not have the shown item's size, so it goes to the
            // cell asked for when it fits there and to the inventory's first free cell otherwise; never straight onto equipment.
            if (gamble.Roll(AreaRng(player)) is not { } rolled) { await player.Commands!.Reply("Nothing to gamble for at your level."); return; }
            bought = rolled with { Price = bought.Price };
            if (row is byte asked && asked != PlayerInventories.MainInventory && asked != PlayerInventories.ExpandedInventory && asked != PlayerInventories.Cursor) row = null;
        }
        // A gamble window opened before a module reload lost its offers (Gambling.Open): never sell the "Random …" item itself.
        else if (catalog.ByHash(bought.TypeHash)?.Class == "HiddenItem")
        { await player.Commands!.Reply("Talk to the gambler again to gamble."); return; }
        if (row is byte requested)
        {
            if (LevelTooLow(player, requested, bought) is { } low) { await player.Commands!.Reply(low); return; }
            bool isEquipDest = requested is >= 1 and <= 11 or 14 or 15 || (requested == PlayerInventories.Ring3 && ring3Allowed);
            var displacedPreview = requested == PlayerInventories.Cursor ? null
                : items.PreviewPurchase(requested, x, y, bought with { Price = [] }, ShapeOf, expandedAllowed, allowDisplace: isEquipDest)?.Displaced;
            if (GameEvents.FirstInventoryRefusal(player, requested, bought, displacedPreview, x, y) is { } objection)
            {
                Console.WriteLine($"[gateway] 0x0088 vendor purchase {id}: refused ({objection})");
                return;
            }
        }
        var payStash = isAsyncTrade ? PersonalStashOf(player)
            : shop.Npc.Npc.Id.EndsWith("/Siosa",StringComparison.Ordinal) ? null : stash;
        ItemMoves.VendorPurchase? purchase;
        bool Checkout(out ItemMoves.VendorPurchase? result)
        {
            lock (player.Npcs)
            {
                result = null;
                if (ActiveNpcShop(player) != shop) return false;
                before = items.Items(PlayerInventories.MainInventory);
                result = ItemMoves.PurchaseVendor(items, payStash, stash,
                    bought, catalog, ShapeOf, Consume, row, x, y, expandedAllowed, ring3Allowed, shop.PayResource is not null);
                if (result is null && row is not null && gamble is not null)
                {
                    row = null;
                    result = ItemMoves.PurchaseVendor(items, payStash, stash, bought, catalog, ShapeOf, Consume);
                }
                if (result is not null) after = items.Items(PlayerInventories.MainInventory);
                return true;
            }
        }
        if (row is byte eqRow && ItemModStats.EquipmentRows.Contains(eqRow))
        {
            using (ProjectileMutation(player, advance: false, phase: "vendor equipment purchase"))
            using (new PlayerStatScope(player, fresh: true))
            {
                var sourcesBefore = CaptureGemSourceRowsLocked(player);
                if (!Checkout(out purchase)) return;
                if (purchase?.Equipped is not null)
                {
                    RecomputePoolsAndSpeed(player);
                    ReconcileBeastCompanionsLocked(player);
                    ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                }
            }
        }
        else if (!Checkout(out purchase)) return;
        if (purchase is null)
        {
            if (asyncShop is not null && asyncListing is not null)
                AsyncTradeTargets.AddOrUpdate(player, new(asyncShop.OwnerAccount, asyncShop.League, asyncListing));
            await player.Commands!.Reply("Unable to buy: check the price, inventory space and available stock.");
            return;
        }
        if (asyncShop is not null)
        {
            asyncShop.Listings.TryRemove((tabOrdinal, id), out _);
            AsyncTradeTargets.Remove(player);
            if (MarketplacePurchaseSound() is { } sound)
                await Send(player, InstanceProtocol.PlaySoundEffect(0, sound), "0x01c9 MarketplacePurchaseItem");
            await Send(player, InstanceEntities.Gold(stash.Gold), "0x02aa merchant purchase gold balance");
            await Send(player, InstanceVendors.VendorDialogue(InstanceVendors.DialogueEvent.AsyncBuyItem),
                "0x02d7 merchant purchase dialogue", still: () => ActiveNpcShop(player) == shop);
        }
        else
        {
            if (finite) lock (player.Npcs) shop.Items.Remove(id);
            if (shop.RefreshBalance is { } refresh) await refresh(player);
            await SendPayments();
            if (gamble is not null && purchase.Bought is [var prize, ..])
            {
                uint inventory = PlayerInventories.InventoryId(purchase.Placed?.Row ?? row ?? PlayerInventories.MainInventory);
                await Send(player, InstanceEntities.Gold(stash.Gold), "0x02aa Black Market gold balance");
                await Send(player, InstanceItems.ItemUseResult(inventory, prize.Id, result: 0), "0x0174 Black Market shimmer");
                await Send(player, InstanceVendors.GambleReveal(inventory, prize.Id), "0x02ab Black Market reveal");
            }
        }
        if (gamble is null || row is null or PlayerInventories.MainInventory)
            await SendPurchaseChanges(player, before, after, "0x00bf vendor payment and purchase");
        if (isAsyncTrade) await SendPayments();
        if (purchase.Equipped is { } equipped)
        {
            if (equipped.Row == PlayerInventories.Flask)
                equipped = equipped with { Placed = EmptyIfEquippedInHostileArea(player, items, equipped.Placed) };
            await SendInventoryDelta(player, equipped.Row, equipped.Displaced is { } old ? [old.Id] : [],
                [equipped.Placed], "0x00bf vendor item equipped");
            if (equipped.Displaced is { } displaced)
                await SendInventoryDelta(player, PlayerInventories.Cursor, [], [displaced], "0x00bf replaced equipment to cursor");
            await SendEquipment(player,items);
            if (equipped.Row == PlayerInventories.Flask)
            {
                await ReconcileTincturesAfterFlaskBarChange(player);
                await RefreshMagebloodFlasks(player);
            }
            await GameEvents.RunInventoryChanged(player, equipped.Row);
        }
        else if (purchase.Placed is { } placed)
        {
            if (placed.Row != PlayerInventories.MainInventory)
            {
                uint[] removed = placed.Merged ? [placed.Placed.Id]
                    : placed.Displaced is { } old ? [old.Id] : [];
                await SendInventoryDelta(player, placed.Row, removed, [placed.Placed], "0x00bf vendor item placed");
            }
            if (placed.Displaced is { } displaced)
                await SendInventoryDelta(player, PlayerInventories.Cursor, [], [displaced], "0x00bf replaced item to cursor");
            else if (placed.Rest is { } rest)
                await SendInventoryDelta(player, PlayerInventories.Cursor, [], [rest], "0x00bf vendor stack overflow to cursor");
            await GameEvents.RunInventoryChanged(player, placed.Row);
        }
        else if (row is byte destination && destination != PlayerInventories.MainInventory)
            await SendInventoryDelta(player, destination, [], purchase.Bought, "0x00bf vendor item to cursor");
        if (gamble is null)
        {
            await Send(player,InstanceItems.InventoryChange(offer.Tab,shop.NextRevision(offer.Tab),[id],
                finite ? [] : [offer.Item],NpcShops.Manager),"0x00bf vendor offer updated",
                still: () => ActiveNpcShop(player) == shop);
            if (!isAsyncTrade) await Send(player,InstanceEntities.Gold(stash.Gold),"0x02aa vendor gold balance");
        }
        if (asyncShop is not null && asyncListing is not null)
            await NotifyAsyncTradeOwnerSale(asyncShop, asyncListing, catalog);
        Console.WriteLine($"[gateway] vendor purchased {id} from {shop.Npc.Npc.Name}; finite={finite}; asyncTrade={isAsyncTrade}");

        async Task SendPayments()
        {
            foreach (var payment in purchase.Payments) await SendStashPayment(player, stash, payment.Stash);
        }
    }

    // A purchase can spend, merge and create stacks at once. Leave unrelated cells alone,
    // particularly hidden offers if a trade opened while payment notifications were sending.
    static Task SendPurchaseChanges(Player player, IReadOnlyList<InventoryItem> before,
        IReadOnlyList<InventoryItem> after, string log)
    {
        var old = before.ToDictionary(i => i.Id);
        var current = after.ToDictionary(i => i.Id);
        return SendInventoryDelta(player, PlayerInventories.MainInventory,
            [.. before.Where(i => current.GetValueOrDefault(i.Id) != i).Select(i => i.Id)],
            [.. after.Where(i => old.GetValueOrDefault(i.Id) != i)], log);
    }

    static async Task PurchaseAndSocket(Player player, InstanceNpcs.BuyAndSocket buy)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        OpenShop? shop;
        (uint Tab, InventoryItem Item) offer;
        lock (player.Npcs)
        {
            shop = ActiveNpcShop(player);
            if (shop is null || !shop.Items.TryGetValue(buy.OfferItemId, out offer)) return;
        }
        if (PlayerInventories.Row(buy.InventoryId) is not byte targetRow)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0089 vendor socket {buy}: refused (unknown inventory)");
            return;
        }
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        var catalog = ItemsFor(player);
        if (AsyncTradeShops.TryGetValue(shop, out _) || Gambling.OfferOf(shop, buy.OfferItemId) is not null || catalog.ByHash(offer.Item.Item.TypeHash)?.Class == "HiddenItem")
        {
            await player.Commands!.Reply("Unable to socket this vendor item directly.");
            return;
        }
        IReadOnlyList<InventoryItem> before = [], after = [];
        bool finite = shop.Finite.TryGetValue(buy.OfferItemId, out var token);
        bool Consume() => !finite || shop.StockKey is { } key && VendorStock.Consume(CharacterName(player), key, token, PersonalStashOf(player));
        bool equipped = ItemModStats.EquipmentRows.Contains(targetRow);
        ItemMoves.VendorSocketPurchase? purchase = null;
        string why = "";
        string? missing = null;
        using (ProjectileMutation(player, advance: false, phase: "vendor gem socket"))
        {
            IReadOnlyList<PlayerSkillSource> displacedSources = [];
            var host = items.Items(targetRow).FirstOrDefault(i => i.Id == buy.TargetItemId);
            if (equipped && host is not null
                && buy.Socket < host.Item.Sockets.Count && host.Item.Sockets[(int)buy.Socket].Gem is { } oldGem)
                displacedSources = GemSourceRowsLocked(player, host.Id, (int)buy.Socket, oldGem);
            // The client checks a gem's requirements only for a worn host (0x141d6a850); a backpack or weapon-set-II
            // target takes any gem.
            if (Worn(new ItemMoves.Spot(null, targetRow, buy.TargetItemId))
                && GemRequirementsUnmetAt(player, offer.Item.Item, null, targetItemId: buy.TargetItemId,
                    targetSocket: GemTargetSocket(host, buy.Socket)) is { } unmet)
                missing = unmet;
            else
            {
                lock (player.Npcs)
                {
                    if (ActiveNpcShop(player) != shop) return;
                    before = items.Items(PlayerInventories.MainInventory);
                    purchase = ItemMoves.PurchaseAndSocketVendor(items,
                        shop.Npc.Npc.Id.EndsWith("/Siosa", StringComparison.Ordinal) ? null : stash, stash,
                        offer.Item.Item, catalog, targetRow, buy.TargetItemId, (int)buy.Socket, ShapeOf, Consume, out why);
                    if (purchase is not null) after = items.Items(PlayerInventories.MainInventory);
                }
                if (purchase is not null && equipped)
                {
                    if (purchase.Displaced is { } displaced)
                    {
                        RetireDirectMinionSourcesLocked(player, displacedSources);
                        ForgetGemActivation(player, displaced.Item);
                    }
                    RecomputePoolsAndSpeed(player);
                    ReconcileBeastCompanionsLocked(player);
                }
            }
        }
        if (missing is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0089 vendor socket {buy}: refused ({missing})");
            return;
        }
        if (purchase is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0089 vendor socket {buy}: refused ({why})");
            await player.Commands!.Reply("Unable to buy and socket: check the price, socket compatibility and available stock.");
            return;
        }
        if (finite) lock (player.Npcs) shop.Items.Remove(buy.OfferItemId);
        foreach (var payment in purchase.Payments) await SendStashPayment(player, stash, payment.Stash);
        await SendPurchaseChanges(player, before, after, "0x00bf vendor payment for direct socket");
        if (targetRow != PlayerInventories.MainInventory)
            await SendInventoryDelta(player, targetRow, [purchase.Host.Id], [purchase.Host],
                $"0x00bf inventory {buy.InventoryId}: item {purchase.Host.Id} with vendor gem in socket {buy.Socket}");
        if (purchase.Displaced is { } displacedGem)
            await SendInventoryDelta(player, PlayerInventories.Cursor, [], [displacedGem],
                $"0x00bf cursor: hold displaced gem {displacedGem.Id} from socket {buy.Socket}");
        if (equipped) await SendEquipment(player, items);
        await Send(player, InstanceItems.InventoryChange(offer.Tab, shop.NextRevision(offer.Tab), [buy.OfferItemId],
            finite ? [] : [offer.Item], NpcShops.Manager), "0x00bf vendor offer updated",
            still: () => ActiveNpcShop(player) == shop);
        await Send(player, InstanceEntities.Gold(PersonalStashOf(player).Gold), "0x02aa vendor gold balance");
        Console.WriteLine($"[gateway] {player.Connection.Remote} vendor purchased and socketed {buy.OfferItemId} into item {buy.TargetItemId} socket {buy.Socket} from {shop.Npc.Npc.Name}; finite={finite}");
    }

    internal static bool IsQuestItem(Player player, Item item) =>
        item.Components.Contains("Quest") || ItemsFor(player).Stash.IsQuestItem(item.TypeHash);

    static InventoryItem TradeLocked(InventoryItem it) =>
        it with { Item = it.Item with { HeaderFlags = (ushort)(it.Item.HeaderFlags | Item.TradeLockedHeaderFlag) } };

    sealed record SaleQuoteState(List<uint> Before, List<InventoryItem> Reward, bool Full, bool NoRoom,
        bool VendorAccepted, bool WasVendorAccepted, string? RefusalReply, IReadOnlyList<string> Recipes)
    {
        public bool Current(Player player, NpcSale sale)
        {
            lock (player.Npcs) return player.Sale == sale && sale.Reward == Reward;
        }
    }

    // An item goes into the sell offer (C→S 0xb2, or 0x2a on the offer inventory) from the inventory it is in (the cursor, or
    // the main inventory on a Ctrl-click); the NPC answers with its quote in its own offer. The durable item stays visible and
    // locked (headerFlags = 0x0001) in its waiting inventory cell until the sale ends (PlayerInventories.Offer), matching retail.
    internal static async Task OfferForSale(Player player, NpcSale sale,
        uint fromInventory, uint itemId, byte x, byte y, bool sendReward = true)
    {
        var items = ItemsOf(player);
        if (PlayerInventories.Row(fromInventory) is not byte row)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer: item {itemId} is not in inventory {fromInventory} (or no cell to wait in)");
            return;
        }
        var candidate = items.Items(row).FirstOrDefault(i => i.Id == itemId);
        // A socketed passive jewel leaves only through the pick-up or a swap (Items.cs: PickUpItem, HeldOntoItem,
        // PlaceItem), which check the tree it holds up.
        if (candidate is null) return;
        if (row == PlayerInventories.PassiveJewels)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer refused: item {itemId} is socketed in the passive tree");
            return;
        }
        if (GameEvents.HoldsItems(player, row))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer refused: row {row} keeps item {itemId}");
            return;
        }
        if (IsQuestItem(player, candidate.Item))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer refused: item {itemId} is a quest item");
            return;
        }
        byte waits;
        InventoryItem offered;
        await player.SaleWindowGate.WaitAsync();
        try
        {
            if (ActiveNpcSale(player) != sale || !items.Items(row).Contains(candidate)
                || items.Offer(row, itemId, x, y, ShapeOf) is not { } placement) return;
            (waits, offered) = placement;
        }
        finally { player.SaleWindowGate.Release(); }
        bool Current() => ActiveNpcSale(player) == sale && items.IsOffered(itemId);
        // Retail sends 0xb8 before the 0xbf inventory updates so the client updates offer acceptance/status ahead of the
        // grid callbacks (0x140c37e00 -> 0x140c372c0).
        SaleQuoteState? quote = sendReward ? EvaluateSaleReward(player, sale) : null;
        if (quote is not null) await SendSaleWindowUpdate(player, sale, quote);
        if (row != PlayerInventories.Cursor && !Current()) return;
        // A cursor placement permanently moved the item to its waiting cell. Cancellation
        // restores that cell but cannot put the item back on the cursor.
        var locked = TradeLocked(offered);
        if (row == PlayerInventories.Cursor)
        {
            await Send(player, InstanceItems.InventoryChange(fromInventory, items.NextRevision(row), [offered.Id], []),
                $"0x00bf cursor: clear offered item {offered.Id}",
                still: () => !items.Items(row).Any(i => i.Id == offered.Id));
            if (!Current()) return;
            uint waitsInv = PlayerInventories.InventoryId(waits);
            await Send(player, InstanceItems.InventoryChange(waitsInv, items.NextRevision(waits), [], [locked]),
                $"0x00bf inventory {waitsInv}: lock offered item {offered.Id} at ({locked.X}, {locked.Y})", still: Current);
        }
        else
        {
            await Send(player, InstanceItems.InventoryChange(fromInventory, items.NextRevision(row), [offered.Id], [locked]),
                $"0x00bf inventory {fromInventory}: lock offered item {offered.Id}", still: Current);
        }
        if (row == PlayerInventories.Flask) await ReconcileTincturesAfterFlaskBarChange(player);
        if (quote is not null) await SendSaleRewardItems(player, sale, quote);
        var inOffer = offered with { X = x, Y = y };
        await Send(player, InstanceItems.InventoryChange(sale.Mine, Interlocked.Increment(ref sale.MineRevision), [], [inOffer], NpcShops.Manager),
            $"0x00bf sell offer: item {inOffer.Id} at ({x}, {y})", still: Current);
    }

    // Taking an offered item back unlocks its inventory entry in place and removes its offer entry.
    internal static async Task TakeFromSale(Player player, NpcSale sale, uint itemId, bool sendReward = true)
    {
        var items = ItemsOf(player);
        byte row;
        InventoryItem back;
        await player.SaleWindowGate.WaitAsync();
        try
        {
            if (ActiveNpcSale(player) != sale || items.TakeBack(itemId) is not { } returned) return;
            (row, back) = returned;
        }
        finally { player.SaleWindowGate.Release(); }
        var promoted = PromoteReturnedOffhand(player, row, back);
        SaleQuoteState? quote = sendReward ? EvaluateSaleReward(player, sale) : null;
        if (quote is not null) await SendSaleWindowUpdate(player, sale, quote);
        await Send(player, InstanceItems.InventoryChange(sale.Mine, Interlocked.Increment(ref sale.MineRevision), [itemId], [], NpcShops.Manager),
            $"0x00bf sell offer: remove item {itemId} (back in inventory {PlayerInventories.InventoryId(row)} at ({back.X}, {back.Y}))",
            still: () => ActiveNpcSale(player) == sale);
        if (promoted is not null) await SendOffhandPromotion(player, row, promoted);
        else
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [back.Id], [back]),
                $"0x00bf unlock item {back.Id} in inventory {PlayerInventories.InventoryId(row)}",
                still: () => !items.IsOffered(back.Id) && items.Items(row).Contains(back));
        if (quote is not null) await SendSaleRewardItems(player, sale, quote);
    }

    // Quote once on each offer change. The same immutable outputs are displayed and paid at acceptance.
    internal static async Task SendSaleReward(Player player, NpcSale sale)
    {
        if (EvaluateSaleReward(player, sale) is not { } quote) return;
        await SendSaleWindowUpdate(player, sale, quote);
        await SendSaleRewardItems(player, sale, quote);
    }

    static SaleQuoteState? EvaluateSaleReward(Player player, NpcSale sale)
    {
        if (ActiveNpcSale(player) != sale) return null;
        var items = ItemsOf(player);
        var offered = items.Offered().OrderBy(i => i.Id).ToList();
        string? quoteError = null;
        VendorRecipes.Quote quote;
        try { quote = VendorSales.Evaluate(offered, Game.AreaRng(player),
            basicSaleMultiplier: LeagueFor(player).Rules.VendorRewardMultiplier, player: player); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            quoteError = ex.Message;
            quote = new([], []);
            Console.WriteLine($"[gateway] {player.Connection.Remote} vendor quote refused: {ex.Message}");
        }
        var reward = new List<InventoryItem>();
        bool full = false;
        bool[,] occupied = new bool[NpcShops.Offer.Width, NpcShops.Offer.Height];
        foreach (var item in quote.Rewards)
        {
            var shape = ShapeOf(item) ?? new PlayerInventories.Shape(1, 1, "");
            (byte X, byte Y)? spot = null;
            for (byte x = 0; x + shape.Width <= NpcShops.Offer.Width && spot is null; x++)
                for (byte y = 0; y + shape.Height <= NpcShops.Offer.Height && spot is null; y++)
                    if (!Enumerable.Range(x, shape.Width).Any(cx => Enumerable.Range(y, shape.Height).Any(cy => occupied[cx, cy]))) spot = (x, y);
            // Retail 3.30 (capture-20261209-215736): over 60 entries the window keeps the first 60, Accept disabled.
            // Ours does the same for any reward that does not fit (large items too; not retail-checked).
            if (spot is not { } cell) { full = true; quoteError = "The vendor reward does not fit in the offer window. Sell fewer items at once."; break; }
            for (int x = cell.X; x < cell.X + shape.Width; x++)
                for (int y = cell.Y; y < cell.Y + shape.Height; y++) occupied[x, y] = true;
            // Random recipe outputs are hidden until acceptance, matching the native vendor UI behavior since 3.13.
            // Vendor offer items carry headerFlags = 0x0001 on the wire (retail 3.30 capture).
            var preview = item.Rarity != ItemRarity.Normal ? item with { Identified = false } : item;
            reward.Add(TradeLocked(new(items.NewItemId(), cell.X, cell.Y, preview)));
        }
        string? refusalReply = full ? null : quoteError;
        if (refusalReply is not null) reward.Clear();
        // Retail 3.30 (capture-20261209-215736 part 2): an offer that does not fit the inventory clears 0xb8's 0x10
        // ("Not enough space to accept this trade", Accept disabled) while keeping vendor-accepted 0x08 (0x09 vs 0x19).
        bool noRoom = quoteError is null && !items.CanExchange(WorstCase(quote.Rewards), ShapeOf);
        bool vendorAccepted = offered.Count > 0 && quoteError is null && !full;
        List<uint> before;
        bool wasVendorAccepted;
        lock (player.Npcs)
        {
            if (player.Sale != sale || !offered.SequenceEqual(items.Offered().OrderBy(i => i.Id))) return null;
            wasVendorAccepted = sale.QuotedItems.Count > 0 && sale.Reward.Count > 0;
            before = [.. sale.Reward.Select(r => r.Id)];
            sale.QuoteError = quoteError;
            sale.Reward = reward;
            sale.QuotedItems = offered;
            sale.QuotedRewards = quote.Rewards;
        }
        return new(before, reward, full, noRoom, vendorAccepted, wasVendorAccepted, refusalReply, quote.Recipes);
    }

    static async Task SendSaleWindowUpdate(Player player, NpcSale sale, SaleQuoteState quote)
    {
        bool Current() => quote.Current(player, sale);
        if (!Current()) return;
        if (quote.RefusalReply is { } err) await player.Commands!.Reply(err);
        // Retail clears vendor-accepted (0x11) then re-sets it (0x19) whenever an already-quoted offer changes.
        if (quote.WasVendorAccepted) await SendSaleWindow(player, sale, quote.Full, quote.NoRoom, vendorAccepted: false, still: Current);
        if (quote.VendorAccepted || !quote.WasVendorAccepted)
            await SendSaleWindow(player, sale, quote.Full, quote.NoRoom, vendorAccepted: quote.VendorAccepted, still: Current);
    }

    static Task SendSaleRewardItems(Player player, NpcSale sale, SaleQuoteState quote) =>
        Send(player, InstanceItems.InventoryChange(sale.Theirs, Interlocked.Increment(ref sale.TheirsRevision), quote.Before, quote.Reward, NpcShops.Manager),
            $"0x00bf {sale.Npc.Npc.Name}'s offer: {quote.Reward.Count} reward stack(s); {string.Join(", ", quote.Recipes)}",
            still: () => quote.Current(player, sale));

    // Placeholders ("A random Scarab / Catalyst / Tattoo") go last as 1x1 stacks: worst-case room before the draw.
    static Item[] WorstCase(IReadOnlyList<Item> rewards) =>
        [.. rewards.Where(i => !VendorRecipes.IsPlaceholder(i)), .. rewards.Where(VendorRecipes.IsPlaceholder)];

    static Task SendSaleWindow(Player player, NpcSale sale, bool full = false, bool noRoom = false,
        bool vendorAccepted = false, bool playerAccepted = false, bool immediate = false, Func<bool>? still = null)
    {
        int visualsRow = CharacterPlayerStats(player).GetValueOrDefault(Stat.MtxKrampusArmourAlternateTradeWindowVisuals) > 0 ? 1 : -1;
        byte flags = InstanceNpcs.TradeActive;
        lock (player.Npcs)
            if (!full && !noRoom && sale.QuoteError is null) flags |= InstanceNpcs.TradeHasRoom;
        if (vendorAccepted) flags |= InstanceNpcs.TradeOtherAccepted;
        if (playerAccepted) flags |= InstanceNpcs.TradePlayerAccepted;
        ushort error = full ? InstanceProtocol.BackendErrorId.NotEnoughRoomForItem : (ushort)0;
        var packet = InstanceNpcs.TradeOpen(0, sale.Mine, sale.Theirs, flags, "", sale.Npc.Npc.Row, visualsRow, error);
        string log = $"0x00b8 sell window with {sale.Npc.Npc.Name} (offers {sale.Mine}, {sale.Theirs}, visuals {visualsRow}, flags 0x{flags:x2}, error {error})";
        return immediate ? SendImmediate(player, packet, log, still: still)
            : Send(player, packet, log, still: still ?? (() => ActiveNpcSale(player) == sale));
    }

    // C→S 0xb1: Cancel (u8 0). The offered items go back to the inventory and S→C 0xb9 closes the window.
    internal static async Task AnswerSale(Player player, (uint Other, byte Answer) a, NpcSale? expected = null)
    {
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00b1 trade answer {a.Answer} (trade {a.Other})");
        await CloseSale(player, accepted: a.Answer != 0, toList: a.Answer == 0, expected: expected);
    }

    // An item Shift-clicked in an inventory while the sell window is open goes into a free cell of the offer.
    internal static async Task OfferFromInventory(Player player, NpcSale sale, uint inventory, uint itemId, bool sendReward = true)
    {
        var items = ItemsOf(player);
        byte? row = PlayerInventories.Row(inventory);
        var it = row is byte r ? items.Items(r).FirstOrDefault(i => i.Id == itemId) : null;
        if (it is null || ShapeOf(it.Item) is not { } shape) { Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer: item {itemId} not in inventory {inventory}"); return; }
        if (IsQuestItem(player, it.Item)) { Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer refused: item {itemId} is a quest item"); return; }
        List<(InventoryItem Item, PlayerInventories.Shape? Shape)> offered = [.. items.Offered().Select(o => (o, ShapeOf(o.Item)))];
        (byte X, byte Y)? cell = null;
        for (int x = 0; x + shape.Width <= NpcShops.Offer.Width && cell is null; x++)
            for (int y = 0; y + shape.Height <= NpcShops.Offer.Height && cell is null; y++)
                if (!offered.Any(o => o.Shape is { } s && o.Item.X < x + shape.Width && x < o.Item.X + s.Width && o.Item.Y < y + shape.Height && y < o.Item.Y + s.Height))
                    cell = ((byte)x, (byte)y);
        if (cell is not { } c) { Console.WriteLine($"[gateway] {player.Connection.Remote} sell offer: no room for item {itemId}"); return; }
        await OfferForSale(player, sale, inventory, itemId, c.X, c.Y, sendReward);
    }

    // The caller holds the offer gate through settlement, both removals and the inventory changes.
    // Queued tick batches can outlive that gate, so deliver these packets immediately.
    static async Task CloseSaleWindow(Player player, NpcSale sale, bool accepted)
    {
        lock (player.Npcs) player.Sale = null;
        if (accepted)
        {
            // Retail sends both-accepted, then cleared, before TradeAccepted and TradeClose.
            await SendSaleWindow(player, sale, vendorAccepted: true, playerAccepted: true, immediate: true);
            await SendSaleWindow(player, sale, immediate: true);
            if (!player.Closed && !player.LeavingArea)
                await SendImmediate(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                    InstanceProtocol.BackendErrorId.TradeAccepted), "0x0018 vendor trade accepted");
        }
        await SendImmediate(player, InstanceNpcs.TradeClose(0, accepted),
            accepted ? "0x00b9 sell window closed (accepted)" : "0x00b9 sell window closed (cancelled)");
        await SendImmediate(player, InstanceInventories.RemoveInventory(sale.Mine, NpcShops.Manager),
            $"0x00c1 remove sell offer {sale.Mine} (manager {NpcShops.Manager})");
        await SendImmediate(player, InstanceInventories.RemoveInventory(sale.Theirs, NpcShops.Manager),
            $"0x00c1 remove {sale.Npc.Npc.Name}'s offer {sale.Theirs} (manager {NpcShops.Manager})");
    }

    // Ends the sale. Accepted: the offered items are gone and the NPC's offer goes into the inventory, in one save; random
    // outputs shown as placeholders verify worst-case room before drawing so a full inventory cannot probe or re-roll the
    // draw, then stack normally onto existing inventory stacks when paid. When it doesn't fit nothing changes and the
    // window stays open. Cancelled: every offered item is in its cell again (it kept it). Then S→C 0xb9 closes the window.
    internal static async Task CloseSale(Player player, bool accepted, bool toList = false, NpcSale? expected = null,
        NpcDialogue? continuing = null)
    {
        NpcSale? sale;
        uint talkingId, revision;
        lock (player.Npcs)
        {
            sale = player.Sale;
            if (expected is not null && expected != sale) return;
            talkingId = player.TalkingTo;
            revision = player.NpcDialogueRevision;
            toList = toList && sale is not null && NpcWindowHasList(player);
        }
        if (sale is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} trade: no sale open");
            return;
        }
        var items = ItemsOf(player);
        List<InventoryItem> offered = [];
        IReadOnlyList<Item> paid = [];
        bool modelChanged = false, committed = false;
        await player.SaleWindowGate.WaitAsync();
        try
        {
            lock (player.Npcs)
                if (player.Sale != sale || continuing is not null && !continuing.Current()) return;
            if (accepted)
            {
                offered = items.Offered().OrderBy(i => i.Id).ToList();
                accepted = offered.Count != 0;
            }
            if (accepted)
            {
                bool sameQuote;
                string? refused;
                lock (player.Npcs)
                {
                    if (player.Sale != sale) return;
                    sameQuote = sale.QuotedItems.Select(i => (i.Id, i.Item)).SequenceEqual(offered.Select(i => (i.Id, i.Item)));
                    refused = sale.QuoteError;
                    paid = sale.QuotedRewards;
                }
                PlayerInventories.Stacking? added = null;
                refused ??= (offered.Any(o => IsQuestItem(player, o.Item)) ? "Quest items cannot be sold to vendors." : null)
                    ?? (!sameQuote ? "The offer has changed. Review the vendor's new offer before accepting." : null);
                // Random outputs shown as placeholders ("A random Scarab / Catalyst / Tattoo") require worst-case 1x1 room
                // before revealing so repeated Accept or cancel/re-offer attempts on a full inventory cannot fish for a matching
                // partial stack.
                if (refused is null && paid.Any(VendorRecipes.IsPlaceholder))
                {
                    if (!items.CanExchange(WorstCase(paid), ShapeOf))
                        refused = "Not enough room in your inventory for the complete vendor reward.";
                }
                if (refused is null)
                    try { paid = VendorSales.Reveal(paid, Game.AreaRng(player), player); }
                    catch (InvalidOperationException ex) { refused = ex.Message; }
                var offeredInPlace = refused is null ? items.OfferedInPlace() : [];
                if (refused is null)
                {
                    lock (player.Npcs)
                    {
                        if (player.Sale != sale || player.NpcDialogueRevision != revision || !player.NpcWindowOpen
                            || player.TalkingTo != talkingId || player.Npcs.GetValueOrDefault(talkingId) != sale.Npc) return;
                        if ((added = items.Sell(paid, ShapeOf)) is null)
                            refused = "Not enough room in your inventory for the complete vendor reward.";
                    }
                }
                if (refused is not null)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} sale refused: {refused}");
                    await player.Commands!.Reply(refused);
                    return;
                }
                committed = true;
                Console.WriteLine($"[gateway] {player.Connection.Remote} sale accepted: {offered.Count} item(s), {paid.Count} reward stack(s): "
                    + string.Join(", ", paid.Select(i => $"{ItemsFor(player).ByHash(i.TypeHash)?.Name ?? $"0x{i.TypeHash:x8}"} x{i.StackSize}")));
                await CloseSaleWindow(player, sale, accepted: true);
                var mainOfferedIds = offeredInPlace.Where(o => o.Row == PlayerInventories.MainInventory).Select(o => o.Item.Id).ToList();
                List<uint> removedMain = added is { Any: true } ? [.. mainOfferedIds, .. added.RemovedIds] : mainOfferedIds;
                IReadOnlyList<InventoryItem> addedMain = added is { Any: true } ? added.AddedItems : [];
                if (removedMain.Count > 0 || addedMain.Count > 0)
                    await SendInventoryDelta(player, PlayerInventories.MainInventory, removedMain, addedMain,
                        $"0x00bf inventory 1: {mainOfferedIds.Count} sold item(s) out, {added?.Changed.Count ?? 0} stack(s) grown, {added?.Added.Count ?? 0} new (the NPC's offer)");

                foreach (var group in offeredInPlace.Where(o => o.Row != PlayerInventories.MainInventory).GroupBy(o => o.Row))
                {
                    uint invId = PlayerInventories.InventoryId(group.Key);
                    await SendImmediate(player, InstanceItems.InventoryChange(invId, items.NextRevision(group.Key),
                        [.. group.Select(o => o.Item.Id)], []),
                        $"0x00bf inventory {invId}: {group.Count()} sold item(s) out");
                    if (PlayerInventories.ShowsOnModel(group.Key)) modelChanged = true;
                }
            }
            else
            {
                try
                {
                    await CloseSaleWindow(player, sale, accepted: false);
                    if (!player.Closed && !player.LeavingArea)
                        await SendImmediate(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                            InstanceProtocol.BackendErrorId.TradeCancelled), "0x0018 vendor trade cancelled");
                    // A refused transfer keeps this inventory, including every locked imprint.
                    if (!player.Closed) await RestoreOfferView(player);
                }
                finally { await ReleaseOffers(player); }
            }
        }
        finally
        {
            player.SaleWindowGate.Release();
            if (committed) await GameEvents.RunVendorSaleCompleted(player, offered, paid);
        }
        if (modelChanged) await SendEquipment(player, items);
        // An option switching away from Sell keeps its own dialogue. Never close and then
        // recreate its speaker, which may already belong to a different interaction.
        if (continuing is not null) return;
        // The client is still talking to the NPC (session +0xd7c0 = 2, +0xd7c4 = the NPC, live 2026-10-19) and the player cannot
        // move until 0x84 with object 0 ends the talk (which also plays the NPC's NPCAudios2 farewell, FUN_142150700).
        // Neither Cancel nor Accept sends 0x85 for it, so end it here; the player's own Cancel goes back to the options.
        NpcDialogue end;
        lock (player.Npcs)
        {
            if (player.TalkingTo != talkingId || player.NpcDialogueRevision != revision
                || player.Sale is not null || player.Shop is not null
                || player.NpcRewardOffer is not null || player.InNpcTalk) return;
            toList = toList && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;
            end = toList ? new(player, talkingId, revision) : NpcDialogue.Close(player);
            if (!toList) sale.ClosedDialogueRevision = end.Revision;
        }
        if (toList) ReturnToNpcListAfterSale(end);
        else await end.SendClose("0x0084 object 0: npc dialogue closed (sale over)");
    }

    // Sell Items: two empty offer inventories (manager 1: the player's offer, the NPC's), then S→C 0xb8 with no other party
    // (an NPC sale) opens the sell window. Being tested.
    internal static async Task OpenNpcSale(Player player, SpawnedNpc npc)
    {
        if (player.PendingTrade is not null || player.Trade is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} sell items with {npc.Npc.Name}: refused (player trade is open)");
            return;
        }
        var dialogue = NpcDialogue.ForOption(player);
        NpcSale? previous;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            previous = player.Sale;
        }
        if (previous is not null) await CloseSale(player, accepted: false, expected: previous, continuing: dialogue);
        const uint mine = PlayerTradeMine, theirs = PlayerTradeTheirs;
        var sale = new NpcSale(npc, mine, theirs);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Npcs.GetValueOrDefault(dialogue.Id) != npc
                || player.Sale is not null || player.PendingTrade is not null || player.Trade is not null) return;
            player.Shop = null;
            player.Sale = sale;
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
        }
        // Reserve the window before waiting so the old cancellation cannot end this dialogue.
        bool Current()
        {
            lock (player.Npcs) return player.Sale == sale && dialogue.Current();
        }
        // A shortcut can lose its action while waiting for either gate. Only the final
        // TradeOpen admits the sale. Retire a partial opening before another user of these ids.
        bool sentMine = false, sentTheirs = false, opened = false;
        await player.SaleWindowGate.WaitAsync();
        try
        {
            await SendImmediate(player, InstanceInventories.AddInventory(mine, NpcShops.Offer, NpcShops.Manager),
                $"0x00c0 sell offer {mine} (manager {NpcShops.Manager})", still: () => sentMine = Current());
            if (!sentMine) return;
            await SendImmediate(player, InstanceInventories.AddInventory(theirs, NpcShops.Offer, NpcShops.Manager),
                $"0x00c0 {npc.Npc.Name}'s offer {theirs} (manager {NpcShops.Manager})", still: () => sentTheirs = Current());
            if (sentTheirs) await SendSaleWindow(player, sale, immediate: true, still: () => opened = Current());
        }
        finally
        {
            try
            {
                if (!opened)
                {
                    lock (player.Npcs)
                    {
                        if (player.Sale == sale)
                        {
                            player.Sale = null;
                            RetireInterruptedWindow(dialogue);
                        }
                    }
                    if (sentMine) await SendImmediate(player, InstanceInventories.RemoveInventory(mine, NpcShops.Manager),
                        "0x00c1 remove interrupted sell offer");
                    if (sentTheirs) await SendImmediate(player, InstanceInventories.RemoveInventory(theirs, NpcShops.Manager),
                        "0x00c1 remove interrupted vendor offer");
                }
            }
            finally { player.SaleWindowGate.Release(); }
        }
    }

    // Purchase Items: the NPC's stock as one shop tab (S→C 0xc0, inventory manager 1), then S→C 0x8c opens the buy window on it.
    // Gamble for Items: the gamble window's tabs (Gambling.Window), opened as the black market (window kind 10).
    internal static async Task OpenGamble(Player player, uint npcObject, SpawnedNpc npc)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (Items.Error is not null) { await OpenNpcShop(player, npcObject, npc); return; }
        var notes = new List<string>();
        var (window, offers) = Gambling.Window(player, npc.Npc.Id, ItemsOf(player).NewItemId, notes);
        foreach (var n in notes) Console.WriteLine($"[gateway] {player.Connection.Remote} gamble {npc.Npc.Name}: {n}");
        await OpenNpcShop(player, npcObject, npc, window, Gambling.WindowKind, gambleOffers: offers);
    }

    internal static async Task OpenAsyncTradeShop(Player player, uint npcObject, SpawnedNpc npc)
    {
        var dialogue = NpcDialogue.ForOption(player);
        if (dialogue.Id != npcObject || !await PrepareShop(player, dialogue)) return;
        if (Items.Error is { } error) { Console.WriteLine($"[gateway] async-trade shop: {error}"); return; }
        if (MerchantOwner(player) is not { } ownerAccount)
        {
            NpcDialogue closed;
            lock (player.Npcs)
            {
                if (player.Sale is not null || dialogue.TryClose() is not { } closing) return;
                closed = closing;
            }
            if (player.Character.Ssf && player.Commands is { } cmds)
                await cmds.Reply("Async-trade merchant shops are unavailable in Solo Self-Found.");
            await closed.SendClose("0x0084 close dialogue (no merchant visit)");
            return;
        }
        var catalog = ItemsFor(player);
        var league = player.Character.League ?? "Standard";
        var merchant = new AsyncTradeShop(ownerAccount, league);
        var ownerTrade = AccountStash.ForTrade(ownerAccount, catalog, league, solo: false);
        var records = ownerTrade.Records(null);
        var tabs = new List<NpcShops.ShopTab>();
        for (int t = 0; t < ownerTrade.Count && tabs.Count <= byte.MaxValue; t++)
        {
            if (!ownerTrade.IsShownTab(t) || ownerTrade.TabType(t) != StashRules.Trade || !ownerTrade.IsPublic(t)) continue;
            string tabName = ownerTrade.NameOf(t);
            var tabPrice = TryParseAsyncTradePrice(tabName, catalog);
            uint tabColour = t < records.Count
                ? 0xFF000000u | ((uint)records[t].R << 16) | ((uint)records[t].G << 8) | records[t].B
                : 0u;
            var (_, stashItems) = ownerTrade.Inventory(t);
            var tabItems = new List<InventoryItem>();
            foreach (var invItem in stashItems)
            {
                if (HasSkipNote(invItem.Item.Note)) continue;
                var price = TryParseAsyncTradePrice(invItem.Item.Note, catalog) ?? tabPrice;
                if (price is not { } p) continue;
                var pricedItem = invItem.Item with { Note = null, Price = [(p.CurrencyHash, p.Amount)] };
                var offer = new InventoryItem(ItemsOf(player).NewItemId(), invItem.X, invItem.Y, pricedItem);
                tabItems.Add(offer);
                merchant.Listings.TryAdd((tabs.Count, offer.Id), (offer, new(t, invItem.Id, p.CurrencyHash, p.Amount, p.IsGold,
                    CanonicalAsyncTradeItem(invItem.Item, catalog.Mods))));
            }
            if (tabItems.Count > 0) tabs.Add(new(tabName, tabItems, tabColour));
        }
        if (tabs.Count == 0) tabs.Add(new("Merchant", []));
        var ids = tabs.Select((_, i) => NpcShops.FirstTabId + (uint)i).ToList();
        // Merchant sales must never fall back to an ordinary vendor purchase, even after a module reload.
        var openShop = new OpenShop(npc, []);
        AsyncTradeShops.Add(openShop, merchant);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Sale is not null || player.Trade is not null
                || !ReferenceEquals(player.Npcs.GetValueOrDefault(npcObject), npc)) return;
            player.Shop = openShop;
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
        }
        bool Current() => OpeningShop(dialogue, openShop);
        for (int i = 0; i < tabs.Count && Current(); i++)
            await Send(player, InstanceInventories.AddInventory(ids[i], AsyncTradeTab, NpcShops.Manager, tabs[i].Items),
                $"0x00c0 async-trade shop tab {ids[i]} (manager {NpcShops.Manager}): {tabs[i].Items.Count} item(s)", still: Current);
        if (!Current() || !CurrentMerchant(player, openShop, merchant)) return;
        if (MerchantHighlight(player, merchant, ownerTrade, catalog) is { } highlight)
            await Send(player, highlight, "0x008e merchant listing highlight", still: Current);
        await Send(player, InstanceNpcs.Dialogue(npcObject, 0, flag: true, ids,
            [.. tabs.Select(t => new InstanceNpcs.Choice(unchecked((int)t.TabColour), t.Name))]),
            $"0x008c open async-trade merchant window with {tabs.Count} tab(s), {merchant.Listings.Count} listing(s)", still: Current);
    }

    static byte[]? MerchantHighlight(Player player, AsyncTradeShop merchant, AccountStash stash, ItemCatalog catalog)
    {
        // Local hideout visits carry no search result. Only a sole listing or the buyer's own retry is unambiguous.
        AsyncTradeTargets.Remove(player, out var pending);
        bool matchesPending = pending is not null
            && string.Equals(pending.OwnerAccount, merchant.OwnerAccount, StringComparison.OrdinalIgnoreCase)
            && string.Equals(pending.League, merchant.League, StringComparison.OrdinalIgnoreCase);
        if (!matchesPending && merchant.Listings.Count != 1) return null;
        foreach (var (key, (item, listing)) in merchant.Listings)
        {
            if (matchesPending && listing != pending!.Listing) continue;
            int tab = listing.StashTab;
            if (!stash.IsShownTab(tab) || !stash.IsPublic(tab) || stash.TabType(tab) != StashRules.Trade
                || stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == listing.StashItemId) is not { } current
                || !MatchesListing(listing, stash.NameOf(tab), current, catalog)
                || catalog.ByHash(item.Item.TypeHash) is not { ClassRow: >= 0 } type) return null;
            return InstanceAsyncTrade.TargetHighlight(NpcShops.FirstTabId + (uint)key.TabOrdinal, item, type.ClassRow);
        }
        return null;
    }

    // The window is reserved before the first tab. A short walk can interrupt a shortcut
    // without leaving interaction range, so the movement handler may never close that reservation.
    static bool OpeningShop(NpcDialogue dialogue, OpenShop shop)
    {
        var player = dialogue.Player;
        lock (player.Npcs)
        {
            if (player.Shop != shop) return false;
            if (dialogue.Current() && player.Trade is null) return true;
            player.Shop = null;
            RetireInterruptedWindow(dialogue);
            return false;
        }
    }

    static void RetireInterruptedWindow(NpcDialogue dialogue)
    {
        var player = dialogue.Player;
        if (player.NpcDialogueRevision != dialogue.Revision || player.TalkingTo != dialogue.Id
            || player.Shop is not null || player.Sale is not null || player.InNpcTalk || player.NpcRewardOffer is not null) return;
        if (player.NpcOptionPicked) player.NpcWindowOpen = false;
        else ClearNpcDialogueState(player);
    }

    static async Task<bool> PrepareShop(Player player, NpcDialogue dialogue)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        NpcSale? previous;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return false;
            previous = player.Sale;
        }
        if (previous is not null) await CloseSale(player, accepted: false, expected: previous, continuing: dialogue);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Sale is not null || player.Trade is not null) return false;
        }
        long closeGen = await CloseBenchStateOnSendGate(player);
        await RefreshBenchBalance(player, clear: true,
            still: () => dialogue.Current() && NoBenchOpenSince(player, closeGen));
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        await CloseBenchStateOnSendGate(player);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Sale is not null || player.Trade is not null
                || Volatile.Read(ref player.BenchOpen)) return false;
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
            return true;
        }
    }

    internal static async Task OpenNpcShop(Player player, uint npcObject, SpawnedNpc npc, VendorStock.Window? prepared = null,
        ushort windowKind = 0, OpenShop? refreshing = null, Dictionary<uint, GambleOffer>? gambleOffers = null)
    {
        var dialogue = NpcDialogue.ForOption(player);
        if (dialogue.Id != npcObject || !dialogue.Current()) return;
        if (refreshing is null && !await PrepareShop(player, dialogue)) return;
        if (Items.Error is { } error) { Console.WriteLine($"[gateway] {player.Connection.Remote} shop: {error}"); return; }
        var notes = new List<string>();
        var window = prepared ?? BuildWindow(player,npc,notes);
        var tabs = window.Tabs;
        bool nativeTabs = window.Key.Length > 0 && !window.Labelled;
        foreach (var n in notes) Console.WriteLine($"[gateway] {player.Connection.Remote} shop {npc.Npc.Name}: {n}");
        // One manager-1 inventory per tab (S→C 0xc0), then 0x8c lists them with their names.
        var ids = tabs.Select((_, i) => NpcShops.FirstTabId + (uint)i).ToList();
        var next = new OpenShop(npc, tabs.SelectMany((t, i) => t.Items.Select(item => (Tab: ids[i], Item: item)))
            .ToDictionary(p => p.Item.Id)) { StockKey = window.Key, Finite = window.Finite, PayResource = window.PayResource, RefreshBalance = window.RefreshBalance };
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.Sale is not null || player.Trade is not null
                || refreshing is not null && !CurrentShop(player, refreshing, npcObject)) return;
            if (gambleOffers is not null) Gambling.Remember(next, gambleOffers);
            player.Shop = next;
            player.InNpcTalk = false;
            player.NpcWindowOpen = true;
        }
        bool Current() => OpeningShop(dialogue, next);
        for (int i = 0; i < tabs.Count && Current(); i++)
            await Send(player, InstanceInventories.AddInventory(ids[i], nativeTabs ? NpcShops.NativeTab : NpcShops.Tab,
                NpcShops.Manager, tabs[i].Items, nativeTabs ? (byte)0x60 : null),
                $"0x00c0 shop tab {ids[i]} \"{tabs[i].Name}\" (manager {NpcShops.Manager}) of {npc.Npc.Name}: {tabs[i].Items.Count} items", still: Current);
        if (!Current()) return;
        // 0x8c's u16 is the window kind (0x140740840, +0x5f0: 0 buy, 1-4 haggle/deal/exchange/expedition, 9 Azmeri, 10 black
        // market, 11 unset), its u8 the async trade mode ("Merchant" title, +78 height, 0x14073ef50). The NPC's DialogueStyle
        // picks the window, not the u8 (0x140dca580). A tab's compact value is its colour (0x14073ef50: ARGB, 0 the default).
        await Send(player, InstanceNpcs.Dialogue(npcObject, windowKind, false, ids,
            nativeTabs ? [] : [.. tabs.Select(t => new InstanceNpcs.Choice(unchecked((int)t.TabColour), t.Name))]),
            $"0x008c open the buy window of {npc.Npc.Name} with tabs {string.Join(", ", tabs.Select(t => t.Name))}", still: Current);
    }

    static VendorStock.Window BuildWindow(Player player, SpawnedNpc npc, List<string> notes, bool refresh = false)
    {
        var catalog = ItemsFor(player);
        var league = LeagueFor(player);
        var gems = GemVendorStock.Sells(npc.Npc.Id)
            ? GemVendorStock.For(catalog,Npcs,SkillsFor(player),league.HardMode,league.Rules.SupportGemRewards) : null;
        var stock = gems is not null
            ? gems.Stock(npc.Npc.Id,player.Character.ClassRow,VendorQuestFlags(player),league.HardMode,player.Pools.Level,league.Rules) : [];
        if (league.Rules.FullGemStock && npc.Npc.Id == "Metadata/NPC/Act1/Nessa")
        {
            var tabs = NpcShops.Tabs(npc.Npc.Id,catalog,ItemsOf(player).NewItemId,notes,gemStock:stock,
                gemPrice:gems!.Price,fullGemStock:true,hardMode:league.HardMode,rules:league.Rules);
            RollNightmareMaps(player, tabs);
            return new(tabs,"",[]);
        }
        var window = VendorStock.Open(CharacterName(player),player.Character.League ?? "Standard",npc.Npc.Id,player.Pools.Level,
            catalog,RollsFor(player),SkillsFor(player),stock,ItemsOf(player).NewItemId,league.Rules,league.HardMode,notes,refresh,account:PersonalStashOf(player));
        if (!league.Rules.DevelopmentShopTabs || npc.Npc.Id != "Metadata/NPC/Act1/Nessa") return window;
        var development = NpcShops.Tabs(npc.Npc.Id,catalog,ItemsOf(player).NewItemId,notes,gemPrice:gems is null ? null : gems.Price,
            hardMode:league.HardMode,rules:league.Rules,developmentOnly:true);
        RollNightmareMaps(player, development);
        return window with { Tabs = [.. window.Tabs, .. development], Labelled = true };
    }

    // Nightmare Maps cannot take Alchemy. Match the rare drop's minimum level so Chaos can reroll
    // the displayed item. Roll the shop copy to keep its price and any Originator implicit.
    static void RollNightmareMaps(Player player, List<NpcShops.ShopTab> tabs)
    {
        if (ItemsFor(player).ById("Metadata/Items/Maps/MapKeyNightmareBoss") is not { } nightmare) return;
        var rolls = RollsFor(player);
        foreach (var tab in tabs)
        for (int i = 0; i < tab.Items.Count; i++)
        {
            var offer = tab.Items[i];
            var item = offer.Item;
            if (item.TypeHash != nightmare.Hash || item.Rarity != ItemRarity.Normal) continue;
            var rare = rolls.Roll(item with { ItemLevel = 84 }, ItemRarity.Rare, Random.Shared);
            tab.Items[i] = offer with { Item = rare with { Identified = true } };
        }
    }

    static bool CurrentShop(Player player, OpenShop shop, uint npcObject) =>
        player.TalkingTo == npcObject && ActiveNpcShop(player) == shop
        && InstancePresence.IsInGame(player) && !player.Paused && player.InteractionClosing == 0
        && Dist(player.Walk.Position(AreaTime(player)), (shop.Npc.X, shop.Npc.Y)) <= InteractionCloseRange(NpcInteractionSize(shop.Npc));

    static readonly ConditionalWeakTable<OpenShop, object> Refreshing = new();

    internal static async Task RefreshKirac(Player player, bool command)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        uint npcObject;
        OpenShop? shop;
        lock (player.Npcs)
        {
            shop = player.Shop;
            npcObject = player.TalkingTo;
        }
        if (shop is null || npcObject == 0 || Items.Error is not null
            || VendorCatalog.Default.Find(shop.Npc.Npc.Id)?.Kind != KiracStock.Kind
            || shop.StockKey != VendorStock.Key(shop.Npc.Npc.Id, player.Character.League ?? "Standard"))
        {
            if (command && player.Commands is { } commands) await commands.Reply("Open Kirac's shop first.");
            return;
        }

        // The packet and command can race on the same window. Admit at most one paid replacement.
        if (!Refreshing.TryAdd(shop, new object())) return;
        try
        {
            var account = PersonalStashOf(player);
            int cost = 0;
            VendorStock.Window? window;
            lock (player.Npcs)
            {
                window = Saves.Atomically(() =>
                {
                    if (!CurrentShop(player, shop, npcObject)) return null;
                    cost = KiracTiers.For(account).ShopRerollCost;
                    return account.TrySpendGold(cost) is null ? null : BuildWindow(player, shop.Npc, [], refresh: true);
                });
            }
            if (!ReferenceEquals(ActiveNpcShop(player), shop)) return;
            await Send(player, InstanceEntities.Gold(account.Gold), "0x02aa Kirac refresh balance");
            if (window is not null) await OpenNpcShop(player, npcObject, shop.Npc, window, refreshing: shop);
            else if (cost > 0 && command && player.Commands is { } commands)
                await commands.Reply($"Kirac's refresh costs {cost} Gold.");
        }
        finally { Refreshing.Remove(shop); }
    }
}

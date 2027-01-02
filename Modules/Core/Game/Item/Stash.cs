using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The account's stash (AccountStash): every character of the account shares it. Without an account (an old Auth) the
    // character's name stands in.
    public static AccountStash StashOf(Player player) =>
        player.TradeStashOpen && !player.Character.Ssf ? TradeStashOf(player)
            : player.GuildStashOpen && !player.Character.Ssf ? GuildStashOf(player)
            : PersonalStashOf(player);

    // The personal stash (and the account's gold, kept with it), whichever stash panel is open: the account's in the
    // character's league (AccountStash.Key).
    public static AccountStash PersonalStashOf(Player player) => AccountStash.For(AccountStash.Key(player.Character.Account ?? CharacterName(player), player.Character.League), ItemsFor(player));

    // The guild stash: shared by members of the same guild when in a guild, else per-account fallback. SSF refuses it.
    public static AccountStash GuildStashOf(Player player) =>
        AccountStash.ForGuild(GameEvents.ResolveGuildStorageKey(player) ?? player.Character.Account ?? CharacterName(player),
            ItemsFor(player), player.Character.League, player.Character.Ssf);

    // The async-trade merchant stash (kind 2, S→C 0x7b kind 0x63). SSF refuses it.
    public static AccountStash TradeStashOf(Player player) =>
        AccountStash.ForTrade(player.Character.Account ?? CharacterName(player),
            ItemsFor(player), player.Character.League, player.Character.Ssf);

    // Resolves a stash by its wire kind (0 personal, 1 guild, 2 async-trade); null when unsupported or SSF-blocked.
    public static AccountStash? StashByKind(Player player, byte kind) => kind switch
    {
        InstanceStash.Personal => PersonalStashOf(player),
        InstanceStash.Guild when !player.Character.Ssf => GuildStashOf(player),
        InstanceStash.Trade when !player.Character.Ssf => TradeStashOf(player),
        _ => null,
    };

    // The currently open stash panel, or null when no stash panel is open (SSF refuses guild and trade stashes).
    internal static AccountStash? OpenStashOrNull(Player player) =>
        player.TradeStashOpen && !player.Character.Ssf ? TradeStashOf(player)
            : player.GuildStashOpen && !player.Character.Ssf ? GuildStashOf(player)
            : player.StashOpen ? PersonalStashOf(player)
            : null;

    // The stash matching wire kind (0 personal, 1 guild, 2 trade) only when that panel is open (and non-SSF for guild/trade).
    internal static AccountStash? OpenStashByKind(Player player, byte kind) => kind switch
    {
        InstanceStash.Personal when player.StashOpen => PersonalStashOf(player),
        InstanceStash.Guild when !player.Character.Ssf && player.GuildStashOpen => GuildStashOf(player),
        InstanceStash.Trade when !player.Character.Ssf && player.TradeStashOpen => TradeStashOf(player),
        _ => null,
    };

    // Whether the player may manage tab metadata (reorder/rename/colour/public/folder/affinities) for this stash kind.
    public static bool CanManageStashKind(Player player, byte kind) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && kind switch
        {
            InstanceStash.Personal => player.StashOpen,
            InstanceStash.Guild => !player.Character.Ssf && player.GuildStashOpen && GameEvents.CanManageGuildStash(player),
            InstanceStash.Trade => !player.Character.Ssf && player.TradeStashOpen,
            _ => false,
        };

    // The tabs of that stash whose contents this connection has (0x00c0 AddInventory sent).
    public static HashSet<int> TabsSentOf(Player player, AccountStash stash) =>
        stash.IsGuild ? player.Connection.GuildStashTabsSent
            : stash.IsTrade ? player.Connection.TradeStashTabsSent
            : player.Connection.StashTabsSent;

    public static bool HasTabSent(Player player, AccountStash stash, int tab)
    {
        var sent = TabsSentOf(player, stash);
        lock (sent) return sent.Contains(tab);
    }

    public static bool MarkTabSent(Player player, AccountStash stash, int tab)
    {
        var sent = TabsSentOf(player, stash);
        lock (sent) return sent.Add(tab);
    }

    public static bool UnmarkTabSent(Player player, AccountStash stash, int tab)
    {
        var sent = TabsSentOf(player, stash);
        lock (sent) return sent.Remove(tab);
    }

    public static HashSet<int> SnapshotTabsSent(Player player, AccountStash stash)
    {
        var sent = TabsSentOf(player, stash);
        lock (sent) return [.. sent];
    }

    // Each town room's own Stash and GuildStash lines, through the room's placement in TownNpcs (Room.Cell, Room.Angle):
    // code 3 (R270) is (y, w - 1 - x) and a quarter turn less, code 0 adds the origin.
    static (StashCatalog.Placement Personal, StashCatalog.Placement Guild)? AdditionalTownStashes(Player player) => player.Layout.Id switch
    {
        // forest_town.arm (391 x 483, code 3 at (0, 92)): Stash (186, 191) 1.13009, GuildStash (180, 206) 2.296.
        "1_2_town" => (new(191, 296, 1.13009f + 3 * MathF.PI / 2), new(206, 302, 2.296f + 3 * MathF.PI / 2 - 2 * MathF.PI)),
        // Act 4's town.arm (759 x 943, code 3): Stash (238, 201) 0.225264, GuildStash (274, 217) -0.772305.
        "1_4_town" => (new(201, 520, 0.225264f + 3 * MathF.PI / 2), new(217, 484, -0.772305f + 3 * MathF.PI / 2)),
        // Act 9's town.arm (759 x 943, code 3): Stash (237, 199) 0.359542, GuildStash as Act 4's.
        "2_9_town" => (new(199, 521, 0.359542f + 3 * MathF.PI / 2), new(217, 484, -0.772305f + 3 * MathF.PI / 2)),
        // town_01.arm (code 0 at (138, 138)): Stash (200, 199) -1.10249, GuildStash (198, 209) -1.5231.
        "1_5_town" => (new(338, 337, 2 * MathF.PI - 1.10249f), new(336, 347, 2 * MathF.PI - 1.5231f)),
        // broken_bridge_town.arm (code 0 at (437, 207)): Stash (164, 425) -0.446008, GuildStash (173, 415) -0.982503.
        "2_7_town" => (new(601, 632, 2 * MathF.PI - 0.446008f), new(610, 622, 2 * MathF.PI - 0.982503f)),
        // Act 8's city_town.arm (code 0 at (69, 69)): Stash (225, 353) 0.398396, GuildStash (234, 359) 0.749202.
        "2_8_town" => (new(294, 422, 0.398396f), new(303, 428, 0.749202f)),
        _ => null,
    };

    // The town's Stash object (Agents/docs/protocol/18-stash.md §1) where it has one.
    public static async Task SpawnTownStash(Player player)
    {
        var scene = HideoutFurniture(player);
        var additional = AdditionalTownStashes(player);
        var town = additional?.Personal ?? StashCatalog.In(player.Layout.Hash);
        var at = scene is { } furnished ? new StashCatalog.Placement(furnished.Stash.X, furnished.Stash.Y, furnished.Stash.Rotation)
            : town is not null && StashCatalog.FromArrival(player.Layout.Hash)
                ? town with { X = player.Layout.SpawnX + town.X, Y = player.Layout.SpawnY + town.Y } : town;
        if (at is null || Environment.GetEnvironmentVariable("Game_STASH") == "0") return;
        await SpawnStash(player, at.X, at.Y, at.Rotation, guild: false, hideout: scene is not null);
        // The supplied towns and hideouts also get a guild stash, except in SSF.
        if (additional is null && HideoutCatalog.ByArea(player.Layout.Hash) is null
            && player.Layout.Hash is not (StashCatalog.DelveHub or StashCatalog.SanctumHub or StashCatalog.Kingsmarch or StashCatalog.HeistHub or StashCatalog.ChayulaHub or StashCatalog.DeepwaterHub or AreaLayouts.LioneyesWatch
                or StashCatalog.SarnEncampment or StashCatalog.LioneyesWatchAct6 or StashCatalog.OriathDocks
                or StashCatalog.Oriath or StashCatalog.KaruiShores)) return;
        var townGuild = scene is null ? additional?.Guild ?? StashCatalog.GuildIn(player.Layout.Hash) : null;
        if (townGuild is { } offset && StashCatalog.FromArrival(player.Layout.Hash))
            townGuild = offset with { X = player.Layout.SpawnX + offset.X, Y = player.Layout.SpawnY + offset.Y };
        var (gx, gy) = scene?.Guild ?? (townGuild is { } tg ? (tg.X, tg.Y) : player.Layout.Near((at.X, at.Y)));
        float guildRotation = SavedHideoutPlacements(player)?.GetValueOrDefault("guild-stash")?.Rotation ?? townGuild?.Rotation ?? at.Rotation;
        if (!player.Character.Ssf && (scene is null || GameEvents.ResolveGuildStorageKey(player) is not null))
            await SpawnStash(player, gx, gy, guildRotation, guild: true, hideout: scene is not null);
        // The stations of the modules this league uses. One taken away is simply not placed: its spot stays free.
        player.CurrentHideoutScene = scene;
        if (scene is not null) await GameEvents.RunHideoutReady(player);
    }

    // Shared by generation and the last skin's removal. A restored chest gets one area id for every viewer.
    public static async Task SpawnStash(Player player, int x, int y, float rotation, bool guild, bool hideout)
    {
        string type = guild ? StashObject.GuildMetadataPath : StashObject.MetadataPath;
        string key = guild ? "guild-stash" : "stash";
        uint id = player.TakeObjectId();
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(type), new StashObject(x, y, rotation).Blob()),
            $"0x02bb create {key} 0x{id:x} at ({x}, {y})", wake: guild, awaitBirth: !guild)) return;
        if (!guild) await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), "wake personal stash");
        if (guild)
        {
            (player.GuildStashObject, player.GuildStashAt) = (id, (x, y));
            SetAreaGuildStash(player, id, (x, y));
        }
        else
        {
            (player.StashObject, player.StashAt) = (id, (x, y));
            SetAreaStash(player, id, (x, y));
        }
        await RegisterStationaryCollision(player, id, type, x, y, rotation, hideout ? key : null);
    }

    // A click on the Stash (C→S 0x24): walk there, then S→C 0x7b kind 1 opens the stash panel. Its affinity argument selects
    // the tab carrying that affinity bit in the tab list, which only the account's last tab does (AccountStash.Records).
    public static async Task OpenStash(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.StashObject == 0 || player.StashObject != use.TargetId) return;
        var at = player.StashAt;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, Player.StashBlockerSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 stash ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        var area = player.Area;
        var instance = player.Instance;
        if (arrive > now) await AreaDelay(player, arrive - now);
        bool Current() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && PlayerActionCurrent(player, action) && player.StashObject == use.TargetId
            && player.StashAt == at
            && GameServer.Core.World.PlayerWalk.InWalkUpRange(stop, at, Player.StashBlockerSize);
        NpcDialogue request;
        lock (player.Npcs)
        {
            if (!Current()) return;
            request = new(player, player.TalkingTo, player.NpcDialogueRevision, action);
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        long closeGen = await CloseBenchStateOnSendGate(player);
        if (!Current()) return;
        if (await CloseNpcForOtherPanel(player, "0x0084 close NPC dialogue before opening stash",
            action, request) is not { } closed) return;
        await RefreshBenchBalance(player, clear: true,
            still: () => closed.Current() && Current() && NoBenchOpenSince(player, closeGen));
        lock (player.Npcs)
        {
            // Choosing another NPC option during cancellation need not start a new walk.
            if (!closed.Current() || !Current() || HasActiveNpcPanel(player)) return;
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
        }
        var stash = PersonalStashOf(player);
        // Only the first admitted open selects the account's last tab. A second 0x7b
        // while the panel is open would close it (0x140dc2640 toggles).
        if (!player.StashOpened)
        {
            int tab = stash.LastTab;
            await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenStashUi, use.TargetId, StashSelectAffinity),
                $"0x007b open the stash on tab {tab} \"{stash.NameOf(tab)}\" (affinity {StashSelectAffinity})",
                still: () => closed.TryOpenPanel(Current, () =>
                {
                    player.StashOpened = true;
                    player.StashForcedTab = tab;
                    player.StashForcedUntil = AreaTime(player) + StashForcedWindow;
                    player.StashOpen = true;
                }));
            // Clear the temporary selection affinity once the first open has selected the account's last tab.
            var tabs = stash.Records(null, SnapshotTabsSent(player, stash), ItemsFor(player));
            await Send(player, InstanceStash.TabList(tabs, stash.StashKind),
                "0x0136 stash tab list without the last tab's select bit",
                still: () => closed.Current() && player.StashOpen);
        }
        else
        {
            var sentSnapshot = SnapshotTabsSent(player, stash);
            if (sentSnapshot.Count > 0)
            {
                var tabs = stash.Records(null, sentSnapshot, ItemsFor(player));
                if (tabs.Any(t => !t.Loaded && sentSnapshot.Contains(t.Index)))
                    await Send(player, InstanceStash.TabList(tabs), "0x0136 stash pages before reopen",
                        still: () => closed.TryOpenPanel(Current));
            }
            await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenStashUi, use.TargetId,
                InstanceStash.NoAffinity),
                "0x007b open the stash on the panel's own tab",
                still: () => closed.TryOpenPanel(Current, () => player.StashOpen = true));
        }
    }

    // Opens the async-trade merchant stash panel (Faustus "Manage Shop", NPCTalk SendOpenScreen(AsyncTradeStashWindow)):
    // sends S→C 0x136 kind 2, S→C 0x02ae earnings balances, and S→C 0x7b kind 0x63. Refused in SSF.
    public static async Task OpenAsyncTradeStash(Player player)
    {
        var dialogue = NpcDialogue.ForOption(player);
        NpcDialogue closed;
        int action = player.ActionCount;
        lock (player.Npcs)
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Sale is not null
                || dialogue.TryClose() is not { } closing) return;
            closed = closing;
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        long closeGen = await CloseBenchStateOnSendGate(player);
        bool Current() => closed.Current() && player.PlayerLife > 0 && PlayerActionCurrent(player, action)
            && !player.StashOpen && !player.GuildStashOpen && !Volatile.Read(ref player.BenchOpen)
            && player.ModuleWindow is null;
        await closed.SendClose("0x0084 close NPC dialogue for async-trade stash");
        if (player.Character.Ssf)
        {
            await Send(player, InstanceChat.ChatLine("Merchant shop is unavailable in Solo Self-Found."),
                "0x0017 async-trade refused (SSF)", still: Current);
            return;
        }
        await RefreshBenchBalance(player, clear: true,
            still: () => Current() && NoBenchOpenSince(player, closeGen));
        if (!Current()) return;
        bool Admit()
        {
            lock (player.Npcs)
            {
                if (!Current()) return false;
                player.TradeStashOpen = true;
                player.TradeStashAt = player.Walk.Position(AreaTime(player));
                return true;
            }
        }
        var trade = TradeStashOf(player);
        var tabs = trade.Records(null, SnapshotTabsSent(player, trade), ItemsFor(player));
        await Send(player, InstanceStash.TabList(tabs, InstanceStash.Trade),
            $"0x0136 async-trade stash tab list: {tabs.Count} tab(s)", still: Current);
        await Send(player, InstanceAsyncTrade.EncodeEarnings(trade.TradeEarnings()),
            "0x02ae async-trade earnings balances", still: Current);
        await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenAsyncTradeStashUi),
            "0x007b open async-trade stash window (0x63)", still: Admit);
    }

    // C→S 0x02ac: sends the full async-trade sale history snapshot (S→C 0x02ad, trailing isIncremental = 0).
    public static async Task SendAsyncTradeHistory(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        if (player.Character.Ssf)
        {
            await Send(player, InstanceAsyncTrade.EncodeHistory([], isIncremental: false),
                "0x02ad async-trade history (SSF empty)");
            return;
        }
        var trade = TradeStashOf(player);
        var catalog = ItemsFor(player);
        var entries = new List<InstanceAsyncTrade.SaleEntry>();
        foreach (var saved in trade.TradeSaleHistory())
        {
            try
            {
                var item = CharacterSaves.FromSaved(saved.Item, catalog);
                entries.Add(new(saved.Timestamp, saved.CurrencyTypeHash, saved.CurrencyAmount, saved.Sold, item.Payload()));
            }
            catch (UnknownSavedItemException) { }
        }
        await Send(player, InstanceAsyncTrade.EncodeHistory(entries, isIncremental: false),
            $"0x02ad async-trade history: {entries.Count} entry(ies)");
    }

    // C→S 0x02b0: withdraw earned currency from async-trade earnings into the player's main inventory.
    public static async Task TakeAsyncTradeEarnings(Player player, InstanceAsyncTrade.TakeEarningsRequest req)
    {
        if (player.Closed || player.LeavingArea || player.Character.Ssf || !player.TradeStashOpen || player.PlayerLife == 0) return;
        var trade = TradeStashOf(player);
        if (req.Amount == 0 || ItemsFor(player).ByHash(req.CurrencyTypeHash) is not { Supported: true } currencyType)
        {
            await Send(player, InstanceAsyncTrade.EncodeEarnings(trade.TradeEarnings()),
                $"0x02ae async-trade earnings unchanged (req 0x{req.CurrencyTypeHash:x8} x{req.Amount})");
            return;
        }
        var items = ItemsOf(player);
        bool hadBalance = false;
        int placed = 0;
        IReadOnlyList<PlayerInventories.Stacking> stacks = [];
        IReadOnlyList<InstanceAsyncTrade.EarningBalance> after = [];
        // Stack-limit subscribers run before the transaction; the same resolved limit applies to every chunk.
        var currencyItem = ItemCatalog.Create(currencyType);
        var currencyLimits = PlayerInventories.ResolveStackLimits(currencyItem, ShapeOf);
        // Compute available balance, stack into inventory, and debit earnings inside one atomic DB transaction so
        // concurrent 0x02b0 packets serialize cleanly without TOCTOU overdraw or partial mutation.
        Saves.Atomically(() =>
        {
            var balance = trade.TradeEarnings().FirstOrDefault(b => b.CurrencyTypeHash == req.CurrencyTypeHash);
            uint take = Math.Min(req.Amount, balance.Amount);
            if (take > 0)
            {
                hadBalance = true;
                int capped = (int)Math.Min(take, int.MaxValue);
                (placed, stacks) = ItemMoves.ReceiveCurrency(items, currencyItem, capped, ShapeOf,
                    amount => amount > 0 && trade.TryDebitTradeEarnings(req.CurrencyTypeHash, (uint)amount, out _), currencyLimits);
            }
            after = trade.TradeEarnings();
        });
        if (placed > 0)
        {
            foreach (var stack in stacks)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    items.NextRevision(PlayerInventories.MainInventory), stack.RemovedIds, stack.AddedItems),
                    $"0x00bf async-trade earnings withdrawn: {placed} {currencyType.Name}");
        }
        else if (hadBalance)
        {
            await Send(player, InstanceItems.InventoryFull(), "0x0117 inventory full taking async-trade earnings");
        }
        await Send(player, InstanceAsyncTrade.EncodeEarnings(after),
            $"0x02ae async-trade earnings after taking {placed} {currencyType.Name}");
    }

    // C→S 0xc7: the panel shows a tab whose contents it does not have (or it just opened on it). The first time per
    // connection the tab's inventory goes out (S→C 0xc0, manager 0, row 26), then S→C 0xc8 marks the tab loaded and the panel
    // builds its page. The tab asked for is the one on screen: the stash opens on it next time.
    public static Task SendStashTab(Player player, ushort tab, byte kind) =>
        SendStashTab(player, tab, kind, allowWhenPanelClosed: false, rememberTab: true);

    public static async Task SendStashTab(Player player, ushort tab, byte kind, bool allowWhenPanelClosed, bool rememberTab = true)
    {
        var stash = OpenStashByKind(player, kind);
        if (stash is null && allowWhenPanelClosed && kind == InstanceStash.Personal) stash = PersonalStashOf(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || stash is null || tab >= stash.Count)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00c7 stash {kind} tab {tab}: refused (closed or no such tab)");
            return;
        }
        if (stash.UniqueParent(tab) != tab)
        {
            await SendUniqueChild(player, stash, tab);
            return;
        }
        // The panel asks for the tab it shows: as it opens (its tab before the selection) and when a tab without contents
        // is picked. The client sends its queue newest first, so during the first open the forced tab's request comes before
        // the panel's old one; that one is answered but not taken as the player's choice.
        bool forcedOpen = !stash.IsGuild && !stash.IsTrade && player.StashForcedTab >= 0 && AreaTime(player) < player.StashForcedUntil;
        bool chosen = !forcedOpen || tab == player.StashForcedTab;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00c7 stash {kind} tab {tab} \"{stash.NameOf(tab)}\" ({stash.TypeOf(tab)})" +
            (chosen ? "" : $" (the panel's tab before it opened on {player.StashForcedTab}: not kept as the last tab)"));
        if (chosen && rememberTab) stash.SetLastTab(tab);
        uint inventory = stash.InventoryOf(tab);
        byte manager = stash.IsGuild ? InstanceStash.GuildManager : (byte)0;
        if (MarkTabSent(player, stash, tab))
        {
            var (slot, items) = stash.Inventory(tab);
            await Send(player, InstanceInventories.AddInventory(inventory, slot, manager, items,
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount), subTabKey: SubTabKeyOf(stash, tab)),
                $"0x00c0 stash tab {tab} inventory {inventory} ({slot.Width} x {slot.Height}): {items.Count} item(s)");
        }
        if (!stash.IsGuild && !stash.IsTrade) player.Connection.StashTabsPreloadedOnly.Remove(tab);
        await Send(player, InstanceStash.TabLoaded(tab, inventory, stash.StashKind), $"0x00c8 stash {kind} tab {tab} loaded");
        foreach (int child in stash.UniqueChildren(tab)) await SendUniqueChild(player, stash, child);
    }

    public static Task SendPersonalStashTabId(Player player, ushort tab, string id) =>
        Send(player, InstanceStash.EncodePersonalStashTabId(tab, id), $"0x00d6 personal stash tab {tab} id \"{id}\"");

    // Hidden child pages (Map, Unique, Breach) tell the client their sub-stash key in 0xc0 (flag bit 3). Without it
    // the client's page listener sees key 0 (the visible parent tab) on an item add and switches away from the page.
    static ulong? SubTabKeyOf(AccountStash stash, int tab) => stash.SubTabKey(tab) is var key and not 0 ? key : null;

    static async Task SendUniqueChild(Player player, AccountStash stash, int tab)
    {
        byte manager = stash.IsGuild ? InstanceStash.GuildManager : (byte)0;
        if (MarkTabSent(player, stash, tab))
        {
            var (slot, items) = stash.Inventory(tab);
            await Send(player, InstanceInventories.AddInventory(stash.InventoryOf(tab), slot, manager, items,
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount), subTabKey: SubTabKeyOf(stash, tab)),
                $"Unique category {stash.NameOf(tab)}: {items.Count} items");
        }
        if (!stash.IsGuild && !stash.IsTrade) player.Connection.StashTabsPreloadedOnly.Remove(tab);
        await Send(player, InstanceStash.TabLoaded((ushort)tab, stash.InventoryOf(tab), stash.StashKind), null);
    }

    public static async Task RefreshUniqueCollection(Player player, AccountStash stash, int parent)
    {
        byte kind = stash.StashKind;
        // Advertise hidden category records before the loaded notifications that bind the native collection pages.
        await Send(player, InstanceStash.TabList(stash.Records(null, SnapshotTabsSent(player, stash)), kind), "Unique collection category list");
        foreach (int child in stash.UniqueChildren(parent))
        {
            if (UnmarkTabSent(player, stash, child))
            {
                if (!stash.IsGuild && !stash.IsTrade) player.Connection.StashTabsPreloadedOnly.Remove(child);
                await Send(player, InstanceInventories.RemoveInventory(stash.InventoryOf(child),
                    stash.IsGuild ? InstanceStash.GuildManager : (byte)0), null);
            }
            await SendUniqueChild(player, stash, child);
        }
    }

    /// <summary>Registers a stash tab's inventory (0xc0 + 0xc8) before a 0xbf when this connection has not sent it yet
    /// (for example an affinity Ctrl+click or a Map/Unique parent drop routed into an unopened child). Newly deposited
    /// items (<paramref name="now"/> whose ids are absent from <paramref name="gone"/>) are omitted from the 0xc0
    /// snapshot so the subsequent 0xbf runs <c>Inventory::AddItem → InventoryView::OnItemAdded → PlayItemDropSound</c>
    /// instead of deduplicating at 0x1421fbc55. Tabs preloaded on area entry (0xc0 without 0xc8) still receive 0xc8 so
    /// the client binds an <c>InventoryView</c> listener before 0xbf arrives.</summary>
    static async Task EnsureTabLoaded(Player player, AccountStash stash, int tab,
        IReadOnlyList<uint>? gone = null, IReadOnlyList<InventoryItem>? now = null)
    {
        if (MarkTabSent(player, stash, tab))
        {
            var (slot, items) = stash.Inventory(tab);
            if (now is { Count: > 0 })
            {
                HashSet<uint>? excludeNew = null;
                foreach (var item in now)
                {
                    if (gone is not null && gone.Contains(item.Id)) continue;
                    (excludeNew ??= []).Add(item.Id);
                }
                if (excludeNew is { Count: > 0 })
                    items = [.. items.Where(i => !excludeNew.Contains(i.Id))];
            }
            byte manager = stash.IsGuild ? InstanceStash.GuildManager : (byte)0;
            await Send(player, InstanceInventories.AddInventory(stash.InventoryOf(tab), slot, manager, items,
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount), subTabKey: SubTabKeyOf(stash, tab)),
                $"0x00c0 stash tab {tab} inventory {stash.InventoryOf(tab)} (registered before change)");
            if (!stash.IsGuild && !stash.IsTrade) player.Connection.StashTabsPreloadedOnly.Remove(tab);
            await Send(player, InstanceStash.TabLoaded((ushort)tab, stash.InventoryOf(tab), stash.StashKind), $"0x00c8 stash tab {tab} loaded");
            return;
        }
        if (!stash.IsGuild && !stash.IsTrade && now is { Count: > 0 } && player.Connection.StashTabsPreloadedOnly.Remove(tab))
        {
            await Send(player, InstanceStash.TabLoaded((ushort)tab, stash.InventoryOf(tab), stash.StashKind),
                $"0x00c8 stash tab {tab} view bound before change");
        }
    }

    /// <summary>A change to a stash tab's items (S→C 0xbf). Every one goes out through here: an unopened tab is registered
    /// first (EnsureTabLoaded), and the message names the server's inventory id for the tab, not one the client sent.
    /// Guild stash changes also broadcast to the guildmates who currently have that tab (in the player's area or in
    /// another instance: <see cref="GuildStashPeers"/>).</summary>
    public static async Task SendTabChange(Player player, AccountStash stash, int tab,
        IReadOnlyList<uint> gone, IReadOnlyList<InventoryItem> now, string? label)
    {
        await EnsureTabLoaded(player, stash, tab, gone, now);
        uint revision = stash.NextRevision(tab);
        byte[] packet = InstanceItems.InventoryChange(stash.InventoryOf(tab), revision, gone, now,
            stash.IsGuild ? InstanceStash.GuildManager : (byte)0);
        await Send(player, packet, label);
        if (stash.IsGuild)
        {
            string? guildKey = GameEvents.ResolveGuildStorageKey(player);
            if (guildKey is not null)
            {
                foreach (var other in GuildStashPeers(player))
                {
                    if (other.Closed || other.LeavingArea || other.Character.Ssf) continue;
                    if (!string.Equals(GameEvents.ResolveGuildStorageKey(other), guildKey, StringComparison.Ordinal)) continue;
                    if (!HasTabSent(other, stash, tab)) continue;
                    await SendGuildStashPeer(other, packet, label is null ? null : $"{label} (guild peer)");
                }
            }
        }
    }

    // The guildmates a guild stash change goes to: everyone else in the player's area, plus the online guild peers in
    // other instances (GameEvents.GuildPeers, as the guild tab order broadcast in Messages.cs uses), each once. The guild
    // stash is shared across instances, so an area-only list left a guildmate elsewhere looking at stale tabs.
    static IEnumerable<Player> GuildStashPeers(Player player)
    {
        var seen = new HashSet<uint>();
        Player[] here = player.Instance is { } instance ? instance.Presence.PlayersExcept(player.Id) : [];
        foreach (var other in here)
            if (seen.Add(other.Id)) yield return other;
        foreach (var other in GameEvents.ResolveGuildPeers(player))
            if (other.Id != player.Id && seen.Add(other.Id)) yield return other;
    }

    // C→S 0x28 on a stash tab: the item leaves the tab for the (empty) cursor, keeping its id; both saves in one transaction
    // (ItemMoves).
    public static Task PickUpFromStash(Player player, int tab, InstanceItems.PickUpItem pick)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || OpenStashOrNull(player) is not { } stash)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0028 pick up {pick} from stash tab {tab}: refused (stash closed)");
            return Task.CompletedTask;
        }
        return PickUpFromStashFor(player, stash, tab, pick.ItemId, $"0x0028 pick up {pick}");
    }

    static async Task PickUpFromStashFor(Player player, AccountStash stash, int tab, uint itemId, string label)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {label} from stash tab {tab}: refused (closed or dead)");
            return;
        }
        var items = ItemsOf(player);
        if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId) is { } source
            && ShapeOf(source.Item) is { } shape)
        {
            int stackLimit = stash.StackLimit(tab, source.Item, shape);
            if (source.Item.StackSize > stackLimit)
            {
                await SplitStack(player, new(stash.InventoryOf(tab), itemId, (uint)stackLimit, 0), "");
                return;
            }
        }
        if (ItemMoves.StashToCursor(stash, items, tab, itemId) is not { } held)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {label} from stash tab {tab}: refused");
            return;
        }
        // The tab the click names, not the id the client sent: that id can be one it just unloaded (live 2026-11-06, #605).
        await SendTabChange(player, stash, tab, [held.Id], [], $"0x00bf stash tab {tab}: remove item {held.Id}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [], [held]), $"0x00bf cursor: add item {held.Id} (from the stash)");
    }

    // C→S 0x2a on a stash tab: the held item goes into the tab (with a stash id, AccountStash.Place) or onto a stack of its
    // type there; the one item it was dropped on comes onto the cursor. One transaction (ItemMoves.HeldToStash).
    public static Task PlaceInStash(Player player, int tab, InstanceItems.PlaceItem place)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || OpenStashOrNull(player) is not { } stash)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002a place {place} in stash tab {tab}: refused (stash closed)");
            return Task.CompletedTask;
        }
        return PlaceInStashFor(player, stash, tab, (int)place.X, (int)place.Y, place.A != 0, $"0x002a place {place}");
    }

    static async Task PlaceInStashFor(Player player, AccountStash stash, int tab, int x, int y, bool one, string label)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {label} in stash tab {tab}: refused (closed or dead)");
            return;
        }
        var items = ItemsOf(player);
        string why = "";
        uint[] consumed = [];
        var prefetch = ItemMoves.PrefetchHeldToStash(stash, items, tab, x, y, ShapeOf);
        var done = Saves.Atomically(() =>
        {
            if (items.Items(PlayerInventories.Cursor) is [var held]
                && (held.Item.StackSize != 1 || x is < 0 or > byte.MaxValue || y is < 0 or > byte.MaxValue)
                && AssemblyFragment(player, held.Item) is not null)
            {
                why = "invalid fragment placement";
                return null;
            }
            var move = ItemMoves.HeldToStash(stash, items, tab, x, y, one, ShapeOf, out why, prefetch);
            if (move is null || move.Merged || move.One) return move;
            var added = AssembleFragments(player, items, move.InTab, out consumed, stash: stash, tab: move.Tab);
            return ReferenceEquals(added, move.InTab) ? move : move with { InTab = added };
        });
        if (done is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {label} in stash tab {tab}: refused ({why})");
            return;
        }
        tab = done.Tab;
        var (inTab, before) = (done.InTab, done.HeldBefore);
        if (done.Merged)
            await SendTabChange(player, stash, tab, [inTab.Id], [inTab], $"0x00bf stash tab {tab}: stack {inTab.Id} now {inTab.Item.StackSize}");
        else
        {
            uint[] removed = done.Displaced is null ? consumed : [done.Displaced.Id, .. consumed];
            await SendTabChange(player, stash, tab, removed, [inTab],
                $"0x00bf stash tab {tab}: add item {inTab.Id} at ({inTab.X}, {inTab.Y})"
                + (removed.Length == 0 ? "" : $", remove {string.Join(", ", removed)}"));
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [before.Id], done.Held is null ? [] : [done.Held]),
            "0x00bf cursor: " + (done.Held is null ? $"remove item {before.Id}" : done.Displaced is null ? $"stack {before.Id} now {done.Held.Item.StackSize}" : $"remove item {before.Id}, hold item {done.Held.Id}"));
        await FoldFullStacksInTab(player, stash, tab);
    }

    static AccountStash? OpenStashForKind(Player player, byte kind) => kind switch
    {
        InstanceStash.Personal when player.StashOpen => PersonalStashOf(player),
        InstanceStash.Guild when !player.Character.Ssf && player.GuildStashOpen => GuildStashOf(player),
        _ => null,
    };

    // C→S 0x00e2: cursor quick-place into a specialty/Unique/Map stash tab.
    public static async Task QuickPlaceInStash(Player player, InstanceStash.QuickPlaceInTab request)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (OpenStashForKind(player, request.Kind) is not { } stash)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e2 quick-place item {request.ItemId} in stash kind {request.Kind} tab {request.Tab}: refused (stash closed)");
            return;
        }
        var items = ItemsOf(player);
        var moved = ItemMoves.HeldQuickToStash(stash, items, request.Tab, request.ItemId, ShapeOf, out string why);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e2 quick-place cursor item {request.ItemId} into stash kind {request.Kind} tab {request.Tab}" + (moved is null ? $": refused ({why})" : $" -> tab {moved.Tab}"));
        if (moved is not null) await SendTransfer(player, items, stash, moved, tabFirst: false);
    }

    // C→S 0x002b: click cell (x, y) on a specialty sub-tab (Map page or Unique category). Places the cursor item if one
    // is held, otherwise picks up the item covering (x, y) onto the cursor.
    public static async Task SubTabClickInStash(Player player, InstanceStash.SubTabClick request)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (OpenStashForKind(player, request.Kind) is not { } stash)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002b sub-tab click kind {request.Kind} tab {request.Tab}: refused (stash closed)");
            return;
        }
        if (stash.FindSubTab(request.Tab, request.SubTabKey) is not int targetTab)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002b sub-tab click tab {request.Tab} key 0x{request.SubTabKey:x}: refused (unknown sub-tab)");
            return;
        }
        var items = ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).Count > 0)
        {
            await PlaceInStashFor(player, stash, targetTab, (int)request.X, (int)request.Y, one: false,
                $"0x002b sub-tab place ({request.X}, {request.Y})");
            return;
        }
        var (_, tabItems) = stash.Inventory(targetTab);
        var clicked = tabItems.FirstOrDefault(i =>
            i.X == request.X && i.Y == request.Y
            || ShapeOf(i.Item) is { } s && request.X >= i.X && request.X < i.X + s.Width && request.Y >= i.Y && request.Y < i.Y + s.Height);
        if (clicked is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x002b sub-tab pick up at ({request.X}, {request.Y}) in tab {targetTab}: empty cell");
            return;
        }
        await PickUpFromStashFor(player, stash, targetTab, clicked.Id, $"0x002b sub-tab pick up item {clicked.Id}");
    }

    // C→S 0x0114: Ctrl + click an item in special inventory row 114 (DeepwaterCollectionInventory1) directly into the open personal stash.
    public static async Task<bool> MoveCollectionToStash(Player player, InstanceStash.CollectionToStash request)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !player.StashOpen)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0114 collection item {request.ItemId} to stash tab {request.Tab}: refused (personal stash closed)");
            return false;
        }
        var items = ItemsOf(player);
        if (items.RowOf(request.ItemId) != PlayerInventories.DeepwaterCollection)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0114 item {request.ItemId} to stash tab {request.Tab}: refused (not in collection row 114)");
            return false;
        }
        var stash = PersonalStashOf(player);
        int targetTab = request.SubTabKey != 0 ? (stash.FindSubTab(request.Tab, request.SubTabKey) ?? request.Tab) : request.Tab;
        var moved = ItemMoves.InventoryToStash(stash, items, targetTab, request.ItemId, ShapeOf, out string refused);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0114 collection item {request.ItemId} to stash tab {targetTab}" + (moved is null ? $": refused ({refused})" : ""));
        if (moved is null) return false;
        await SendTransfer(player, items, stash, moved, tabFirst: false);
        return true;
    }

    // C→S 0xe0: Ctrl + click on an inventory item while a stash tab is shown: into that tab (ItemMoves.InventoryToStash: a
    // stack onto the tab's stacks, a special tab only its own items, a slotted tab into the item's slot), one transaction.
    public static async Task MoveToStash(Player player, InstanceStash.MoveToTab move)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var stash = OpenStashByKind(player, move.Kind);
        if (stash is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e0 move item {move.ItemId} to stash tab {move.Tab} ({move}): refused (stash closed)");
            return;
        }
        await CtrlClickToStash(player, stash, move.Tab, move.ItemId, move.Flags, $"0x00e0 ({move})");
    }

    // C→S 0x1a2: Ctrl + click on an inventory item while the Merchant window is open; the client asked for the price first.
    // Moves the item from MainInventory or ExpandedInventory (0x54) into the merchant tab with its price note in one
    // transaction; on refusal or partial stack remainder the inventory item keeps the note it had.
    public static async Task ListInMerchantTab(Player player, InstanceItems.ListWithPrice request)
    {
        string what = $"0x01a2 item {request.ItemId} to merchant inventory 0x{request.InventoryId:x}";
        if (!player.TradeStashOpen || player.Character.Ssf || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            Console.WriteLine($"[gateway] {what}: refused (merchant window closed)");
            return;
        }
        var trade = TradeStashOf(player);
        if (trade.TabOf(request.InventoryId) is not int tab || !trade.IsShownTab(tab) || trade.TabType(tab) != StashRules.Trade)
        {
            Console.WriteLine($"[gateway] {what}: refused (no merchant tab)");
            return;
        }
        byte sourceRow = request.Expanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory;
        var items = ItemsOf(player);
        var moved = ItemMoves.ListInMerchantTab(trade, items, tab, sourceRow, request.ItemId, request.Note, ShapeOf, out string refused);
        Console.WriteLine($"[gateway] {what}: move item {request.ItemId} from row {sourceRow} to merchant tab {tab}"
            + (moved is null ? $": refused ({refused})" : ""));
        if (moved is null) return;
        await Send(player, InstanceVendors.VendorDialogue(InstanceVendors.DialogueEvent.AsyncListForSale),
            "0x02d7 merchant listing dialogue");
        await SendTransfer(player, items, trade, moved, tabFirst: false);
    }

    // C→S 0xe1: Ctrl + click on an inventory item that has an affinity tab (currency …): into the first matching tab
    // the client picked for it (StashTabAffinities) with room, emitting S→C 0x00d5 on both success and refusal.
    public static async Task MoveToAffinityTab(Player player, InstanceStash.MoveToAffinityTab move, string hex)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || OpenStashOrNull(player) is not { IsTrade: false } stash) return;
        if (move.Tabs.Count == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e1 move item {move.ItemId} to its affinity tab: refused (no tab named): {hex}");
            return;
        }
        byte kind = stash.IsGuild ? InstanceStash.Guild : InstanceStash.Personal;
        var items = ItemsOf(player);
        uint[] ids = (move.Flags & InstanceStash.MoveAllOfType) != 0 && items.RowOf(move.ItemId) is byte row
            && items.Items(row).FirstOrDefault(i => i.Id == move.ItemId) is { } clicked
            ? [clicked.Id, .. items.Items(row).Where(i => i.Item.TypeHash == clicked.Item.TypeHash && i.Id != clicked.Id).Select(i => i.Id)]
            : [move.ItemId];
        bool anyMoved = false;
        foreach (uint id in ids)
        {
            // A mod's tabs for the item (GameEvents.StashDepositTabs) come before the ones the client named.
            var tabs = GameEvents.StashDepositTabs.Any && ItemOf(items, id) is { } depositing
                && GameEvents.DepositTabsFor(player, stash, depositing) is { Count: > 0 } first
                ? [.. first.Where(t => t.Tab >= 0 && (t.Tab == InstanceStash.LockerTabIndex || stash.IsShownTab(t.Tab)))
                    .Select(t => ((ushort)t.Tab, t.Affinity)), .. move.Tabs]
                : move.Tabs;
            foreach (var (tab, affinity) in tabs)
            {
                if (tab == InstanceStash.LockerTabIndex)
                {
                    if (!player.StashOpen || !InstanceStash.IsLockerAffinity(affinity)
                        || (PersonalStashOf(player).LockerAffinities & (1u << affinity)) == 0)
                        continue;
                    // Retail omits S→C 0x00d5 on 0xffff League Locker deposits (3.30 capture: only 0x00bf inv=1 + locker).
                    var lockerResult = await GameEvents.TryStoreLockerAffinity(player, affinity, id);
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e1 (locker affinity {affinity}): move item {id} to league locker"
                        + (lockerResult is { Stored: true } ? $" at x={lockerResult.Value.CellX}" : ": refused"));
                    if (lockerResult is { Stored: true })
                    {
                        anyMoved = true;
                        break;
                    }
                    continue;
                }
                string why = ids.Length > 1
                    ? $"0x00e1 (affinity {affinity}) Ctrl + right click, all {ids.Length} stacks"
                    : $"0x00e1 (affinity {affinity})";
                if (await TryCtrlClickToStash(player, stash, tab, id, why, affinityNotify: (affinity, kind)) is not null)
                {
                    anyMoved = true;
                    break;
                }
            }
        }
        if (!anyMoved)
        {
            (ushort Tab, byte Affinity)? fallback = null;
            foreach (var entry in move.Tabs)
                if (entry.Tab != InstanceStash.LockerTabIndex) { fallback = entry; break; }
            if (fallback is var (refusalTab, refusalAffinity))
                await Send(player, InstanceStash.EncodeAffinityMoveResult(false, refusalTab, 0, refusalAffinity, kind),
                    $"0x00d5 affinity move refused: tab {refusalTab} affinity={refusalAffinity} kind={kind}");
        }
    }

    // Ctrl + right click (both messages' flag): every stack of that type in the same inventory goes, the clicked one first; each
    // stack is one Ctrl + click (its own transaction), so a full slot stops only what doesn't fit.
    static async Task CtrlClickToStash(Player player, AccountStash stash, int tab, uint itemId, byte flags, string why)
    {
        var items = ItemsOf(player);
        if ((flags & InstanceStash.MoveAllOfType) != 0 && items.RowOf(itemId) is byte row
            && items.Items(row).FirstOrDefault(i => i.Id == itemId) is { } clicked)
        {
            uint[] ids = [clicked.Id, .. items.Items(row).Where(i => i.Item.TypeHash == clicked.Item.TypeHash && i.Id != clicked.Id).Select(i => i.Id)];
            foreach (uint id in ids)
                await TryShownTabDeposit(player, stash, tab, id, $"{why} Ctrl + right click, all {ids.Length} stacks");
            return;
        }
        await TryShownTabDeposit(player, stash, tab, itemId, why);
    }

    // A Ctrl + click into the tab shown (0xe0): a mod's tabs for the item (GameEvents.StashDepositTabs) come first.
    static async Task<ItemMoves.Transfer?> TryShownTabDeposit(Player player, AccountStash stash, int tab, uint itemId, string why)
    {
        if (GameEvents.StashDepositTabs.Any && ItemOf(ItemsOf(player), itemId) is { } depositing)
            foreach (var (first, _) in GameEvents.DepositTabsFor(player, stash, depositing))
                if (first >= 0 && first != tab && stash.IsShownTab(first)
                    && await TryCtrlClickToStash(player, stash, first, itemId, $"{why} (a mod's tab for it, not {tab})",
                        allowCraftingSlot: false) is { } rerouted)
                    return rerouted;
        return await TryCtrlClickToStash(player, stash, tab, itemId, why, allowCraftingSlot: true);
    }

    public static Task CtrlClickToStash(Player player, int tab, uint itemId, string why) =>
        TryCtrlClickToStash(player, StashOf(player), tab, itemId, why, allowCraftingSlot: true);

    static async Task<ItemMoves.Transfer?> TryCtrlClickToStash(Player player, AccountStash stash, int tab, uint itemId, string why,
        bool allowCraftingSlot = false, (byte Affinity, byte Kind)? affinityNotify = null)
    {
        var items = ItemsOf(player);
        // A row whose items stay where the server put them (GameEvents.RowHoldsItems) keeps them.
        if (items.RowOf(itemId) is byte held && GameEvents.HoldsItems(player, held))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {why}: move item {itemId} to stash tab {tab}: refused (row {held} keeps its items)");
            return null;
        }
        var moved = ItemMoves.InventoryToStash(stash, items, tab, itemId, ShapeOf, out string refused, allowCraftingSlot);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= {why}: move item {itemId} to stash tab {tab}" + (moved is null ? $": refused ({refused})" : ""));
        if (moved is not null)
        {
            if (affinityNotify is var (affinity, kind))
            {
                // Retail sends 0xc0 + 0xc8 (if tab not yet loaded), then 0xd5 AffinityMoveResult BEFORE the 0xbf pair
                // (3.30 capture: 00c6 -> 00ce -> 00db -> 00c5 inv=1 -> 00c5 tab).
                List<uint> tabGone = [.. moved.TabChanged.Select(i => i.Id)];
                List<InventoryItem> tabNow = [.. moved.TabChanged, .. moved.TabAdded];
                if (moved.TabItemId != 0) { tabGone.Add(moved.TabItemId); if (moved.LeftInTab is { } l) tabNow.Add(l); }
                if (tabGone.Count + tabNow.Count > 0) await EnsureTabLoaded(player, stash, moved.Tab, tabGone, tabNow);
                byte cellX = moved.TabAdded.Count > 0 ? moved.TabAdded[0].X
                    : moved.TabChanged.Count > 0 ? moved.TabChanged[0].X : (byte)0;
                await Send(player, InstanceStash.EncodeAffinityMoveResult(true, (ushort)moved.Tab, cellX, affinity, kind),
                    $"0x00d5 affinity move succeeded: tab {moved.Tab} x={cellX} affinity={affinity} kind={kind}");
            }
            await SendTransfer(player, items, stash, moved, tabFirst: false);
        }
        return moved;
    }

    static Item? ItemOf(PlayerInventories items, uint itemId) =>
        items.RowOf(itemId) is byte row ? items.Items(row).FirstOrDefault(i => i.Id == itemId)?.Item : null;

    // An item out of a stash tab into the main inventory, then the granted expanded backpack when the main one has no
    // room (C→S 0xe3 / 0xf5 / 0xf9): a stack fills the main inventory completely before using the expanded row, one
    // transaction (ItemMoves.StashToInventory).
    public static async Task TakeFromStash(Player player, int tab, uint itemId, bool all, byte? kind = null)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var stash = kind is byte k ? OpenStashByKind(player, k) : OpenStashOrNull(player);
        if (stash is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} stash tab {tab} item {itemId}: refused (stash closed)");
            return;
        }
        var items = ItemsOf(player);
        if (ItemMoves.StashToInventory(stash, items, tab, itemId, ShapeOf, all, ExpandedInventoryGranted(player)) is not { } moved)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} stash tab {tab} item {itemId}: refused (not there, unknown type or no room in the main or expanded inventory)");
            return;
        }
        await SendTransfer(player, items, stash, moved, tabFirst: true);
        // Quick-moves publish each inventory row they changed, once the client has its updates. A send can let the
        // connection close or enter a transition, so do not notify listeners for a player who is no longer current.
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        await GameEvents.RunInventoryChanged(player, moved.Row);
        foreach (var extra in moved.ExtraInventory)
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
            await GameEvents.RunInventoryChanged(player, extra.Row);
        }
    }

    // Ctrl + click on an oil in the blight tab (C→S 0xf5; panelState is 1 either way): with an item in the anoint cell one
    // oil goes to the first free input cell, and nothing happens when they are full; otherwise into the inventory
    // (retail, 2026-11-24).
    public static async Task TakeBlightOil(Player player, int tab, uint itemId, byte kind)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var stash = OpenStashByKind(player, kind);
        if (stash is null) return;
        if (ItemMoves.StashToAnointInput(stash, tab, itemId, ShapeOf, out bool full) is { } moved)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} 0x00f5 oil {itemId} -> anoint input cell {moved.TabAdded[0].X}");
            await SendTransfer(player, ItemsOf(player), stash, moved, tabFirst: true);
            return;
        }
        if (full)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} 0x00f5 oil {itemId}: the anoint input cells are full, nothing moves");
            return;
        }
        await TakeFromStash(player, tab, itemId, all: false, kind);
    }

    // What a Ctrl + click moved (ItemMoves.Transfer), to the client: one 0xbf per changed inventory row, one for the tab
    // (SendTabChange).
    public static async Task SendTransfer(Player player, PlayerInventories items,
        AccountStash stash, ItemMoves.Transfer t, bool tabFirst)
    {
        List<uint> tabGone = [.. t.TabChanged.Select(i => i.Id)];
        List<InventoryItem> tabNow = [.. t.TabChanged, .. t.TabAdded];
        if (t.TabItemId != 0) { tabGone.Add(t.TabItemId); if (t.LeftInTab is { } l) tabNow.Add(l); }
        async Task SendInventoryRow(byte row, IReadOnlyList<uint> gone, IReadOnlyList<InventoryItem> now)
        {
            if (gone.Count + now.Count == 0) return;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), gone, now),
                $"0x00bf inventory {PlayerInventories.InventoryId(row)}: remove [{string.Join(", ", gone)}], add [{string.Join(", ", now.Select(i => $"{i.Id} at ({i.X}, {i.Y}) x{i.Item.StackSize}"))}]");
        }
        async Task Inventory()
        {
            if (t.InventoryStacking is { } stacking)
            {
                await SendInventoryRow(t.Row, stacking.RemovedIds, stacking.AddedItems);
                foreach (var extra in t.ExtraInventory)
                    await SendInventoryRow(extra.Row, extra.Stacking.RemovedIds, extra.Stacking.AddedItems);
                return;
            }
            List<uint> gone = [.. t.InventoryGone, .. t.InventoryChanged.Select(i => i.Id)];
            List<InventoryItem> now = [.. t.InventoryChanged, .. t.InventoryAdded];
            if (t.InventoryItemId != 0) { gone.Add(t.InventoryItemId); if (t.LeftInInventory is { } l) now.Add(l); }
            await SendInventoryRow(t.Row, gone, now);
        }
        async Task Tab()
        {
            if (tabGone.Count + tabNow.Count == 0) return;
            // The tab may have been unloaded by a tab switch while the panel still shows it: it is loaded again instead of
            // skipping the update, which left the moved item's icon in place until the panel asked again (#605).
            await SendTabChange(player, stash, t.Tab, tabGone, tabNow,
                $"0x00bf stash tab {t.Tab}: remove [{string.Join(", ", tabGone)}], add [{string.Join(", ", tabNow.Select(i => $"{i.Id} at ({i.X}, {i.Y}) x{i.Item.StackSize}"))}]");
        }
        if (tabFirst) { await Tab(); await Inventory(); }
        else { await Inventory(); await Tab(); }
        if (t.InventoryItemId != 0 && ItemModStats.EquipmentRows.Contains(t.Row)) await SendEquipment(player, items);
        if (t.TabChanged.Count + t.TabAdded.Count > 0) await FoldFullStacksInTab(player, stash, t.Tab);
    }

    /// <summary>
    /// In a currency tab, whose slots hold far more than an item's own stack, a shard or fragment stack never fills the
    /// way it does in the inventory (CurrencyItems FullStack_BaseItemTypesKey: 20 shards → their orb, 5 Scroll Fragments →
    /// a Scroll of Wisdom). After a deposit each whole stack's worth there becomes one of its item, put into the tab like a
    /// Ctrl + click (its own slot first); the rest stays. What does not fit stays as shards.
    /// </summary>
    static async Task FoldFullStacksInTab(Player player, AccountStash stash, int tab)
    {
        if (stash.TabType(tab) != StashRules.Currency) return;
        var gone = new List<uint>();
        var now = new Dictionary<uint, InventoryItem>();
        var existed = stash.Inventory(tab).Items.Select(i => i.Id).ToHashSet();
        Saves.Atomically(() =>
        {
            foreach (var it in stash.Inventory(tab).Items.ToArray())
            {
                if (ShapeOf(it.Item) is not { FullStack: { } full, MaxStack: > 1 } shape || it.Item.StackSize < shape.MaxStack) continue;
                int whole = it.Item.StackSize / shape.MaxStack;
                var made = full();
                if (stash.AddStacked(tab, made with { StackSize = (ushort)whole }, ShapeOf, out _) is not { } put) continue;
                int folded = whole - put.Left;
                if (folded <= 0) continue;
                foreach (var c in put.Changed.Concat(put.Added)) now[c.Id] = c;
                int used = folded * shape.MaxStack;
                if (used >= it.Item.StackSize)
                {
                    if (stash.Take(tab, it.Id) is not null) { gone.Add(it.Id); now.Remove(it.Id); }
                }
                else if (stash.Shrink(tab, it.Id, used) is { } rest) now[rest.Id] = rest;
            }
        });
        if (gone.Count + now.Count == 0) return;
        List<uint> removed = [.. gone, .. now.Keys.Where(existed.Contains)];
        await SendTabChange(player, stash, tab, removed, [.. now.Values],
            $"0x00bf stash tab {tab}: full shard stacks folded: remove [{string.Join(", ", gone)}], now [{string.Join(", ", now.Values.Select(i => $"{i.Id} x{i.Item.StackSize}"))}]");
    }

    // After the tab settings change a tab (0xcd, 0xce, 0xcf, 0xd1, 0xd2, 0xd3): the tab list again (S→C 0x136); after
    // a rename or colour the settings window waits for it before it closes.
    public static async Task SendTabListAgain(Player player, byte kind)
    {
        if (StashByKind(player, kind) is not { } stash) return;
        var tabs = stash.Records(null, SnapshotTabsSent(player, stash));
        await Send(player, InstanceStash.TabList(tabs, stash.StashKind),
            $"0x0136 stash {kind} tab list again ({tabs.Count} tabs, after the tab settings)");
        if (stash.IsGuild)
        {
            string? guildKey = GameEvents.ResolveGuildStorageKey(player);
            if (guildKey is not null)
            {
                foreach (var other in GuildStashPeers(player))
                {
                    if (other.Closed || other.LeavingArea || other.Character.Ssf || !other.GuildStashOpen) continue;
                    if (!string.Equals(GameEvents.ResolveGuildStorageKey(other), guildKey, StringComparison.Ordinal)) continue;
                    var peerTabs = stash.Records(null, SnapshotTabsSent(other, stash));
                    await SendGuildStashPeer(other, InstanceStash.TabList(peerTabs, stash.StashKind),
                        "0x0136 guild stash tab list again (guild peer)");
                }
            }
        }
    }

    // A failed write invalidates that viewer's cipher stream. Other viewers still receive the saved change.
    static async Task SendGuildStashPeer(Player viewer, byte[] packet, string? label)
    {
        try { await Send(viewer, packet, label); }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            viewer.Connection.CloseReason ??= $"guild stash update failed: {ex.Message}";
            viewer.Closed = true;
            viewer.Connection.Disconnect();
        }
    }

    // The stash is the one the message's kind names, not the open panel's: with the guild panel open, a kind 1 change was
    // refused and the guild tabs went out as the personal list.
    public static async Task SetTabAffinities(Player player, InstanceStash.SetAffinities set)
    {
        // A league locker's affinity is ticked in the locker's own window (the Sovereign's Chart Storage), with the stash
        // panel closed: requiring the stash open dropped it silently, so Ctrl + click never routed charts to the locker.
        bool locker = set.Tab == InstanceStash.LockerTabIndex && set.Kind == InstanceStash.Personal;
        if (set.Kind > InstanceStash.Guild || !(locker ? !player.Closed && !player.LeavingArea : CanManageStashKind(player, set.Kind)))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00d3 stash {set.Kind} tab {set.Tab} affinities: refused (that stash is not open)");
            return;
        }
        var stash = set.Kind == InstanceStash.Guild ? GuildStashOf(player) : PersonalStashOf(player);
        if (locker)
        {
            uint lockerBits = stash.SetLockerAffinities(set.Changes);
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00d3 league locker affinities [{string.Join(", ", set.Changes.Select(c => $"{c.Affinity}={(c.On ? "on" : "off")}"))}]: now 0x{lockerBits:x}");
            await Send(player, set.Encode(), "0x00d3 league locker affinities echoed");
            return;
        }
        uint? now = stash.SetAffinities(set.Tab, set.Changes);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00d3 stash {set.Kind} tab {set.Tab} affinities [{string.Join(", ", set.Changes.Select(c => $"{c.Affinity}={(c.On ? "on" : "off")}"))}]" +
            (now is uint bits ? $": now 0x{bits:x}" : ": refused (no such tab)"));
        // The settings window closes on the change echoed as S→C 0xd3; on 0x136 alone it stays open (live 2026-11-24).
        if (now is not null)
            await Send(player, set.Encode(), $"0x00d3 stash {set.Kind} tab {set.Tab} affinities echoed");
        await SendTabListAgain(player, set.Kind);
    }

    // C→S 0x002d: controller quick-move between carried inventory and Heist NPC equipment (rows 45..53, kind 0x22).
    public static Task QuickMoveHeistNpcEquipment(Player player, InstanceItems.InventoryRequest request) =>
        QuickMoveHeistNpcEquipmentCore(player, request.Slot, request.ItemId, request.IntoTarget, fromExpanded: false, "0x002d");

    // C→S 0x00fd: keyboard/mouse Ctrl + click quick-move between carried inventory and Heist NPC equipment (rows 45..53).
    public static Task QuickMoveHeistNpcEquipment(Player player, InstanceItems.InventoryQuickMove request) =>
        QuickMoveHeistNpcEquipmentCore(player, request.Slot, request.ItemId, request.IntoTarget, request.FromExpanded, "0x00fd");

    static async Task QuickMoveHeistNpcEquipmentCore(Player player, byte slot, uint itemId, bool intoTarget, bool fromExpanded, string opcode)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.PlayerLife == 0)
            return;
        var items = ItemsOf(player);
        string? objection = null;
        if (ItemMoves.MoveHeistNpcEquipment(items, slot, itemId, intoTarget, fromExpanded, ShapeOf, out var why,
            refusal: (row, item, x, y) => objection = GameEvents.FirstInventoryRefusal(player, row, item, null, x, y),
            expandedAllowed: ExpandedInventoryGranted(player),
            sourceHeld: row => GameEvents.HoldsItems(player, row)) is not { } moved)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {opcode} Heist NPC slot {slot} item {itemId} ({(intoTarget ? "into" : "out")}): refused ({why})");
            // No room plays the InvFull voice line, as a ground pickup does; a placement guard's objection goes to chat, as
            // a refused gem level-up's does (no ClientStrings row carries these texts).
            if (why == ItemMoves.NoRoom)
                await Send(player, InstanceItems.InventoryFull(), $"0x0117 inventory full ({opcode} Heist NPC slot {slot})");
            else if (objection is not null && player.Commands is { } chat) await chat.Reply(objection);
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
            items.NextRevision(moved.From), [itemId], []),
            $"{opcode} Heist NPC quick-move: item {itemId} leaves row {moved.From}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
            items.NextRevision(moved.To), [], [moved.Placed]),
            $"{opcode} Heist NPC quick-move: item {itemId} into row {moved.To} at ({moved.Placed.X}, {moved.Placed.Y})");
        await GameEvents.RunInventoryChanged(player, moved.From);
        await GameEvents.RunInventoryChanged(player, moved.To);
    }
}

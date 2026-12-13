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

    // A hideout Stash Skin replaces the default Stash (retail: the skin IS the stash). True when this account's saved
    // decorations for the current hideout include a personal StashSkin doodad (guild skins don't replace the stash).
    public static bool HideoutHasPersonalStashSkin(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        foreach (var d in AccountHideoutDecorations(player))
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _)
                && type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.OrdinalIgnoreCase)
                && !type.Contains("GuildStash", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Creates the default personal Stash object, registers it and points the player at it. Split from SpawnTownStash so
    // reclaiming the last Stash Skin can bring the default chest back without a full area entry.
    public static async Task SpawnPersonalStash(Player player)
    {
        if (player.StashObject != 0) return;
        var scene = HideoutFurniture(player);
        var town = StashCatalog.In(player.Layout.Hash);
        var at = scene is { } furnished ? new StashCatalog.Placement(furnished.Stash.X, furnished.Stash.Y, furnished.Stash.Rotation)
            : town is not null && StashCatalog.FromArrival(player.Layout.Hash)
                ? town with { X = player.Layout.SpawnX + town.X, Y = player.Layout.SpawnY + town.Y } : town;
        if (at is null || Environment.GetEnvironmentVariable("Game_STASH") == "0") return;
        uint id = player.TakeObjectId();
        var stash = new StashObject(at.X, at.Y, at.Rotation);
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(StashObject.MetadataPath), stash.Blob()),
            $"0x02bb create stash 0x{id:x} at ({at.X}, {at.Y})");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), $"0x01a9 stash 0x{id:x} enters wake zone");
        player.StashObject = id;
        player.StashAt = (at.X, at.Y);
        SetAreaStash(player, id, (at.X, at.Y));
        await RegisterStationaryCollision(player, id, StashObject.MetadataPath, at.X, at.Y, at.Rotation,
            scene is not null ? "stash" : null);
    }

    // A hideout Waypoint Skin replaces the hideout's default Waypoint (retail: the skin IS the waypoint).
    public static bool HideoutHasWaypointSkin(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        foreach (var d in AccountHideoutDecorations(player))
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _)
                && type.StartsWith("Metadata/MiscellaneousObjects/Waypoints/", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Recreates the hideout's default Waypoint object (fixed WaypointCatalog.ObjectId) after the last Waypoint Skin is
    // reclaimed. Mirrors the object the enter-area messages create from the layout's waypoint.
    public static async Task SpawnDefaultWaypoint(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        var waypoint = InstanceEvents.RunAreaWaypoint(player, player.Layout.Waypoint);
        if (waypoint is null) return;
        await SendWorldCreate(player, WaypointCatalog.ObjectId,
            InstanceEntities.CreateObject(WaypointCatalog.ObjectId, InstanceEntities.ObjectTypeHash(WaypointObject.MetadataPath), waypoint.Blob()),
            $"0x02bb restore default waypoint 0x{WaypointCatalog.ObjectId:x} at ({waypoint.GridX}, {waypoint.GridY})");
        await SendWorldRecord(player, WaypointCatalog.ObjectId, InstanceProtocol.EnterWakeZone(WaypointCatalog.ObjectId),
            $"0x01a9 default waypoint 0x{WaypointCatalog.ObjectId:x} enters wake zone");
        player.HideoutEditor.Register(WaypointCatalog.ObjectId, "waypoint", waypoint.GridX, waypoint.GridY, waypoint.Rotation, -1);
    }

    // A hideout Crafting Bench Skin replaces the default Crafting Bench (retail: the skin IS the bench).
    // Bench skins derive from the default bench type (Demonic, Arcane, Kalguuran, Vaal, Deepwater, ...) or are
    // the Mektul Salvage Bench. HideoutDoodads marks them with IsCraftingBench=1; their InheritsFrom types share
    // these prefixes, so the same test works for both a placed hash and a doodad's resolved type.
    public static bool IsCraftingBenchSkinType(string? type) =>
        type is { Length: > 0 }
        && (type.StartsWith("Metadata/Terrain/Missions/Hideouts/Objects/HideoutCraftingBench", StringComparison.OrdinalIgnoreCase)
            || type.StartsWith("Metadata/Terrain/HideoutDecorations/Microtransactions/MektulSalvageBench/", StringComparison.OrdinalIgnoreCase));

    public static bool HideoutHasCraftingBenchSkin(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        foreach (var d in AccountHideoutDecorations(player))
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _) && IsCraftingBenchSkinType(type)) return true;
        return false;
    }

    // Recreates the default Crafting Bench after the last Crafting Bench Skin is reclaimed. Binds the bench to a new
    // object id (and its area fixture) exactly as BenchFeature.SpawnBench does when the hideout is first generated.
    public static async Task SpawnDefaultBench(Player player)
    {
        if (!LeagueFor(player).Rules.CraftingBench || player.CraftingBenchObject != 0) return;
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        if (HideoutFurniture(player)?.Bench is not { } bench) return;
        if (HideoutCatalog.TypeOf(bench.Type!) is not var (components, states) || !HideoutObject.CanSerialize(components)) return;
        uint id = player.TakeObjectId();
        var obj = new HideoutObject(bench.X, bench.Y, bench.Rotation, components,
            new HideoutDoodad(bench.Hash, (byte)bench.Variation), [.. states.Select(_ => 0)])
        { SharedTimers = HideoutCatalog.SharedTimers(bench.Type!) };
        await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(bench.Type!), obj.Blob()),
            $"0x02bb restore default crafting bench 0x{id:x} at ({bench.X}, {bench.Y})", wake: true, awaitBirth: false);
        player.CraftingBenchObject = id;
        player.CraftingBenchAt = (bench.X, bench.Y);
        SetAreaBench(player, id, (bench.X, bench.Y));
        await RegisterStationaryCollision(player, id, bench.Type!, bench.X, bench.Y, bench.Rotation, "bench", bench.Model);
    }

    // A hideout Guild Stash Skin replaces the default Guild Stash (retail: the skin IS the guild chest).
    public static bool HideoutHasGuildStashSkin(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        foreach (var d in AccountHideoutDecorations(player))
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _)
                && type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.OrdinalIgnoreCase)
                && type.Contains("GuildStash", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Recreates the default Guild Stash in the hideout after the last Guild Stash Skin is reclaimed.
    public static async Task SpawnGuildStash(Player player)
    {
        if (player.GuildStashObject != 0 || player.Character.Ssf) return;
        var scene = HideoutFurniture(player);
        if (scene is null) return;
        var (gx, gy) = scene.Guild;
        float guildRotation = SavedHideoutPlacements(player)?.GetValueOrDefault("guild-stash")?.Rotation
            ?? new StashCatalog.Placement(scene.Stash.X, scene.Stash.Y, scene.Stash.Rotation).Rotation;
        uint guild = player.TakeObjectId();
        await SendWorldCreate(player, guild, () => InstanceEntities.CreateObject(guild, InstanceEntities.ObjectTypeHash(StashObject.GuildMetadataPath),
            new StashObject(gx, gy, guildRotation).Blob()),
            $"0x02bb create guild stash 0x{guild:x} at ({gx}, {gy})", wake: true, awaitBirth: false);
        player.GuildStashObject = guild;
        player.GuildStashAt = (gx, gy);
        SetAreaGuildStash(player, guild, (gx, gy));
        await RegisterStationaryCollision(player, guild, StashObject.GuildMetadataPath, gx, gy, guildRotation, "guild-stash");
    }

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
        // In a hideout with a personal Stash Skin the skin replaces the default chest: skip it entirely, as retail does.
        bool skinReplaces = HideoutHasPersonalStashSkin(player);
        uint id = 0;
        if (!skinReplaces)
        {
            id = player.TakeObjectId();
            var stash = new StashObject(at.X, at.Y, at.Rotation);
            await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(StashObject.MetadataPath), stash.Blob()),
                $"0x02bb create stash 0x{id:x} at ({at.X}, {at.Y})");
            await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), $"0x01a9 stash 0x{id:x} enters wake zone");
            player.StashObject = id;
            player.StashAt = (at.X, at.Y);
            SetAreaStash(player, id, (at.X, at.Y));
            await RegisterStationaryCollision(player, id, StashObject.MetadataPath, at.X, at.Y, at.Rotation,
                scene is not null ? "stash" : null);
        }
        else Console.WriteLine($"[gateway] hideout stash hidden: a personal Stash Skin replaces the default Stash");
        // The supplied towns and hideouts also get a guild stash, except in SSF.
        if (additional is null && HideoutCatalog.ByArea(player.Layout.Hash) is null
            && player.Layout.Hash is not (StashCatalog.DelveHub or StashCatalog.MenagerieHub or StashCatalog.SanctumHub or StashCatalog.Kingsmarch or StashCatalog.HeistHub or StashCatalog.ChayulaHub or StashCatalog.DeepwaterHub or AreaLayouts.LioneyesWatch
                or StashCatalog.SarnEncampment or StashCatalog.LioneyesWatchAct6 or StashCatalog.OriathDocks
                or StashCatalog.Oriath or StashCatalog.KaruiShores)) return;
        var townGuild = scene is null ? additional?.Guild ?? StashCatalog.GuildIn(player.Layout.Hash) : null;
        if (townGuild is { } offset && StashCatalog.FromArrival(player.Layout.Hash))
            townGuild = offset with { X = player.Layout.SpawnX + offset.X, Y = player.Layout.SpawnY + offset.Y };
        var (gx, gy) = scene?.Guild ?? (townGuild is { } tg ? (tg.X, tg.Y) : player.Layout.Near((at.X, at.Y)));
        float guildRotation = SavedHideoutPlacements(player)?.GetValueOrDefault("guild-stash")?.Rotation ?? townGuild?.Rotation ?? at.Rotation;
        // A Guild Stash Skin replaces the default Guild Stash in the hideout, as retail does.
        bool guildSkinReplaces = scene is not null && HideoutHasGuildStashSkin(player);
        if (!player.Character.Ssf && !guildSkinReplaces && (scene is null || GameEvents.ResolveGuildStorageKey(player) is not null))
        {
            uint guild = player.TakeObjectId();
            await SendWorldCreate(player, guild, () => InstanceEntities.CreateObject(guild, InstanceEntities.ObjectTypeHash(StashObject.GuildMetadataPath),
                new StashObject(gx, gy, guildRotation).Blob()),
                    $"0x02bb create guild stash 0x{guild:x} at ({gx}, {gy})", wake: true, awaitBirth: false);
            player.GuildStashObject = guild;
            player.GuildStashAt = (gx, gy);
            SetAreaGuildStash(player, guild, (gx, gy));
            await RegisterStationaryCollision(player, guild, StashObject.GuildMetadataPath, gx, gy, guildRotation,
                scene is not null ? "guild-stash" : null);
        }
        else if (guildSkinReplaces)
            Console.WriteLine($"[gateway] hideout guild stash hidden: a Guild Stash Skin replaces the default Guild Stash");
        // The stations of the modules this league uses. One taken away is simply not placed: its spot stays free.
        player.CurrentHideoutScene = scene;
        if (scene is not null) await GameEvents.RunHideoutReady(player);
    }

    // A click on the Stash (C→S 0x24): walk there, then S→C 0x7b kind 1 opens the stash panel. Its affinity argument selects
    // the tab carrying that affinity bit in the tab list, which only the account's last tab does (AccountStash.Records).
    // anchor/walkTo are set when the click was on a hideout Stash Skin doodad: the panel is bound to that chest and the
    // character walks there, as on retail where the skin replaces the default Stash. Null keeps the default behaviour.
    public static async Task OpenStash(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt,
        uint? anchor = null, (int X, int Y)? walkTo = null)
    {
        await RefreshBenchBalance(player, clear: true);
        player.Shop = null;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        player.ModuleWindowAnchor = null;
        uint stashObject = anchor ?? player.StashObject;
        if (stashObject == 0) return;
        var at = walkTo ?? player.StashAt;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, Player.StashBlockerSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 stash ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        player.Shop = null;
        // A skin click walks to and anchors the panel on the doodad, not the default Stash. InteractionClose checks
        // StashAt on every frame; without this the panel is closed as soon as it opens and later tab requests are refused.
        player.StashAt = at;
        player.StashOpen = true;
        player.GuildStashOpen = false;
        player.TradeStashOpen = false;
        var stash = StashOf(player);
        // The panel keeps its tab while this connection lasts; only its first open here is moved to the account's last tab.
        // A second 0x7b while it is open would close it (0x140dc2640 toggles), so the choice is made now.
        if (!player.StashOpened)
        {
            player.StashOpened = true;
            player.StashForcedTab = stash.LastTab;
            player.StashForcedUntil = AreaTime(player) + StashForcedWindow;
            await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenStashUi, stashObject, StashSelectAffinity),
                $"0x007b open the stash on tab {stash.LastTab} \"{stash.NameOf(stash.LastTab)}\" (affinity {StashSelectAffinity})",
                still: () => PlayerActionCurrent(player, action));
        }
        else
        {
            var sentSnapshot = SnapshotTabsSent(player, stash);
            if (sentSnapshot.Count > 0)
            {
                var tabs = stash.Records(null, sentSnapshot, ItemsFor(player));
                if (tabs.Any(t => !t.Loaded && sentSnapshot.Contains(t.Index)))
                    await Send(player, InstanceStash.TabList(tabs), "0x0136 stash pages before reopen");
            }
            await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenStashUi, stashObject, InstanceStash.NoAffinity),
                "0x007b open the stash on the panel's own tab", still: () => PlayerActionCurrent(player, action));
        }
    }

    // Opens the async-trade merchant stash panel (Faustus "Manage Shop", NPCTalk SendOpenScreen(AsyncTradeStashWindow)):
    // sends S→C 0x136 kind 2, S→C 0x02ae earnings balances, and S→C 0x7b kind 0x63. Refused in SSF.
    public static async Task OpenAsyncTradeStash(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        player.TalkingTo = 0;
        player.InNpcTalk = false;
        player.NpcFinishFlag = null;
        player.NpcFinishLeagueFlag = null;
        player.NpcTalkScript = null;
        player.NpcRewardOffer = null;
        await Send(player, InstanceNpcs.Talk(0), "0x0084 close NPC dialogue for async-trade stash");
        if (player.Character.Ssf)
        {
            await Send(player, InstanceChat.ChatLine("Merchant shop is unavailable in Solo Self-Found."),
                "0x0017 async-trade refused (SSF)");
            return;
        }
        await RefreshBenchBalance(player, clear: true);
        player.Shop = null;
        player.StashOpen = false;
        player.GuildStashOpen = false;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        player.ModuleWindowAnchor = null;
        player.TradeStashOpen = true;
        player.TradeStashAt = player.Walk.Position(AreaTime(player));
        var trade = TradeStashOf(player);
        var tabs = trade.Records(null, SnapshotTabsSent(player, trade), ItemsFor(player));
        await Send(player, InstanceStash.TabList(tabs, InstanceStash.Trade),
            $"0x0136 async-trade stash tab list: {tabs.Count} tab(s)");
        await Send(player, InstanceAsyncTrade.EncodeEarnings(trade.TradeEarnings()),
            "0x02ae async-trade earnings balances");
        await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenAsyncTradeStashUi),
            "0x007b open async-trade stash window (0x63)");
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
                (placed, stacks) = ItemMoves.ReceiveCurrency(items, ItemCatalog.Create(currencyType), capped, ShapeOf,
                    amount => amount > 0 && trade.TryDebitTradeEarnings(req.CurrencyTypeHash, (uint)amount, out _));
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
    public static async Task SendStashTab(Player player, ushort tab, byte kind)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0
            || OpenStashByKind(player, kind) is not { } stash || tab >= stash.Count)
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
        if (chosen) stash.SetLastTab(tab);
        uint inventory = stash.InventoryOf(tab);
        byte manager = stash.IsGuild ? InstanceStash.GuildManager : (byte)0;
        if (MarkTabSent(player, stash, tab))
        {
            var (slot, items) = stash.Inventory(tab);
            await Send(player, InstanceInventories.AddInventory(inventory, slot, manager, items,
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount)),
                $"0x00c0 stash tab {tab} inventory {inventory} ({slot.Width} x {slot.Height}): {items.Count} item(s)");
        }
        if (!stash.IsGuild && !stash.IsTrade) player.Connection.StashTabsPreloadedOnly.Remove(tab);
        await Send(player, InstanceStash.TabLoaded(tab, inventory, stash.StashKind), $"0x00c8 stash {kind} tab {tab} loaded");
        foreach (int child in stash.UniqueChildren(tab)) await SendUniqueChild(player, stash, child);
    }

    public static Task SendPersonalStashTabId(Player player, ushort tab, string id) =>
        Send(player, InstanceStash.EncodePersonalStashTabId(tab, id), $"0x00d6 personal stash tab {tab} id \"{id}\"");

    static async Task SendUniqueChild(Player player, AccountStash stash, int tab)
    {
        byte manager = stash.IsGuild ? InstanceStash.GuildManager : (byte)0;
        if (MarkTabSent(player, stash, tab))
        {
            var (slot, items) = stash.Inventory(tab);
            await Send(player, InstanceInventories.AddInventory(stash.InventoryOf(tab), slot, manager, items,
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount)),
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
                    flags: (byte)(slot.Flags | InstanceInventories.FlagAccount)),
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
            && ShapeOf(source.Item) is { } shape && source.Item.StackSize > Math.Max(1, (int)shape.MaxStack))
        {
            await SplitStack(player,
                new(stash.InventoryOf(tab), itemId, (uint)Math.Max(1, (int)shape.MaxStack), 0), "");
            return;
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
        if (ItemMoves.HeldToStash(stash, items, tab, x, y, one, ShapeOf, out string why) is not { } done)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {label} in stash tab {tab}: refused ({why})");
            return;
        }
        tab = done.Tab;
        var (inTab, before) = (done.InTab, done.HeldBefore);
        if (done.Merged)
            await SendTabChange(player, stash, tab, [inTab.Id], [inTab], $"0x00bf stash tab {tab}: stack {inTab.Id} now {inTab.Item.StackSize}");
        else
            await SendTabChange(player, stash, tab, done.Displaced is null ? [] : [done.Displaced.Id], [inTab],
                $"0x00bf stash tab {tab}: add item {inTab.Id} at ({inTab.X}, {inTab.Y})" + (done.Displaced is null ? "" : $", remove item {done.Displaced.Id}"));
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [before.Id], done.Held is null ? [] : [done.Held]),
            "0x00bf cursor: " + (done.Held is null ? $"remove item {before.Id}" : done.Displaced is null ? $"stack {before.Id} now {done.Held.Item.StackSize}" : $"remove item {before.Id}, hold item {done.Held.Id}"));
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
        string what = $"0x01a2 item {request.ItemId} \"{request.Note}\" to merchant inventory 0x{request.InventoryId:x}";
        if (!player.TradeStashOpen || player.Character.Ssf || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {what}: refused (merchant window closed)");
            return;
        }
        var trade = TradeStashOf(player);
        if (trade.TabOf(request.InventoryId) is not int tab || !trade.IsShownTab(tab) || trade.TabType(tab) != StashRules.Trade)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {what}: refused (no merchant tab)");
            return;
        }
        byte sourceRow = request.Expanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory;
        var items = ItemsOf(player);
        var moved = ItemMoves.ListInMerchantTab(trade, items, tab, sourceRow, request.ItemId, request.Note, ShapeOf, out string refused);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= {what}: move item {request.ItemId} from row {sourceRow} to merchant tab {tab}"
            + (moved is null ? $": refused ({refused})" : ""));
        if (moved is not null) await SendTransfer(player, items, trade, moved, tabFirst: false);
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
            foreach (var (tab, affinity) in move.Tabs)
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
                await TryCtrlClickToStash(player, stash, tab, id, $"{why} Ctrl + right click, all {ids.Length} stacks", allowCraftingSlot: true);
            return;
        }
        await TryCtrlClickToStash(player, stash, tab, itemId, why, allowCraftingSlot: true);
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

    // An item out of a stash tab into the main inventory (C→S 0xe3 / 0xf5 / 0xf9), a stack onto the inventory's stacks first
    // (ItemMoves.StashToInventory), one transaction.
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
        if (ItemMoves.StashToInventory(stash, items, tab, itemId, ShapeOf, all) is not { } moved)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} stash tab {tab} item {itemId}: refused (not there, unknown type or no room in the inventory)");
            return;
        }
        await SendTransfer(player, items, stash, moved, tabFirst: true);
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

    // What a Ctrl + click moved (ItemMoves.Transfer), to the client: one 0xbf for the inventory row, one for the tab
    // (SendTabChange).
    public static async Task SendTransfer(Player player, PlayerInventories items,
        AccountStash stash, ItemMoves.Transfer t, bool tabFirst)
    {
        List<uint> invGone = [.. t.InventoryGone, .. t.InventoryChanged.Select(i => i.Id)], tabGone = [.. t.TabChanged.Select(i => i.Id)];
        List<InventoryItem> invNow = [.. t.InventoryChanged, .. t.InventoryAdded], tabNow = [.. t.TabChanged, .. t.TabAdded];
        if (t.InventoryItemId != 0) { invGone.Add(t.InventoryItemId); if (t.LeftInInventory is { } l) invNow.Add(l); }
        if (t.TabItemId != 0) { tabGone.Add(t.TabItemId); if (t.LeftInTab is { } l) tabNow.Add(l); }
        async Task Inventory()
        {
            if (invGone.Count + invNow.Count == 0) return;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(t.Row), items.NextRevision(t.Row), invGone, invNow),
                $"0x00bf inventory {PlayerInventories.InventoryId(t.Row)}: remove [{string.Join(", ", invGone)}], add [{string.Join(", ", invNow.Select(i => $"{i.Id} at ({i.X}, {i.Y}) x{i.Item.StackSize}"))}]");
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
        if (set.Kind > InstanceStash.Guild || !CanManageStashKind(player, set.Kind)) return;
        var stash = set.Kind == InstanceStash.Guild ? GuildStashOf(player) : PersonalStashOf(player);
        if (set.Tab == InstanceStash.LockerTabIndex && set.Kind == InstanceStash.Personal)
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
        var items = ItemsOf(player);
        if (ItemMoves.MoveHeistNpcEquipment(items, slot, itemId, intoTarget, fromExpanded, ShapeOf) is not { } moved)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= {opcode} Heist NPC slot {slot} item {itemId} ({(intoTarget ? "into" : "out")}): refused");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
            items.NextRevision(moved.From), [itemId], []),
            $"{opcode} Heist NPC quick-move: item {itemId} leaves row {moved.From}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
            items.NextRevision(moved.To), [], [moved.Placed]),
            $"{opcode} Heist NPC quick-move: item {itemId} into row {moved.To} at ({moved.Placed.X}, {moved.Placed.Y})");
    }
}

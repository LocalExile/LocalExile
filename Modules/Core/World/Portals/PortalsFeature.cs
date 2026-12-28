using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

static class PortalsFeature
{
    static async Task NotifyReplaced(Player player, IReadOnlyList<MapDevice.OpenMap> prior)
    {
        foreach (var map in prior) await GameEvents.NotifyMapClosed(player, map);
    }

    internal static int MapDeviceSlotLimit(Player player) =>
        player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked6thMapDeviceSlot) ? 6
        : player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked5thMapDeviceSlot) ? 5
        : 4;

    /// <summary>Sentinel <see cref="MapOpening.Target"/> value indicating a C→S 0x0297 Memory Line Map Device activation.</summary>
    internal const ushort MemoryLineActivateTarget = 0xFFFF;

    internal static void RegisterDeviceOpener(CancellationToken stopping)
    {
        var visit = global::Game.PartyDeviceVisit = new(VisitDevice);
        stopping.Register(() => Interlocked.CompareExchange(ref global::Game.PartyDeviceVisit, null, visit));
        var opener = MapDevice.OpenPortalsFromDevice = new(OpenDeviceArea);
        stopping.Register(() => Interlocked.CompareExchange(ref MapDevice.OpenPortalsFromDevice, null, opener));
    }

    // An accepted transfer to the source town may connect on another Player. Carry just that visit,
    // never the map itself. A stale ticket, a replacement run or a party change cannot grant access.
    // The transfer callback and the arrival can run in different module generations.
    // Keep only primitive ticket data so neither generation pins the previous assembly.
    static readonly ConcurrentDictionary<uint, (string Visitor, string Owner, Guid Run, uint Party, long Until)> Visits = PendingVisits();

    static ConcurrentDictionary<uint, (string, string, Guid, uint, long)> PendingVisits()
    {
        const string key = "LocalExile.Portals.PendingVisits";
        if (AppContext.GetData(key) is ConcurrentDictionary<uint, (string, string, Guid, uint, long)> visits) return visits;
        var pending = new ConcurrentDictionary<uint, (string, string, Guid, uint, long)>();
        AppContext.SetData(key, pending);
        return pending;
    }

    internal static async Task<PendingTransfer> VisitDevice(Player player, Player member, PendingTransfer destination)
    {
        var run = member.Layout.Id == MapDevice.EndgameTownArea
            ? MapDevice.OpenOf(CharacterName(member)) : MapDevice.ForInstance(member);
        if (run is not { Entrance: { Personal: true } at } || at.Instance == 0 || player.PartyId == 0
            || at.Area != destination.Area || at.Instance != destination.Instance
            || !string.Equals(run.Owner, CharacterName(member), StringComparison.OrdinalIgnoreCase)
            || MapDevice.OpenOf(run.Owner) is not { PortalsLeft: > 0 } live || live.Run != run.Run)
            return destination;
        if (at.Area == player.Layout.Hash && at.Instance == player.InstanceNumber)
        {
            if (!CanViewRun(player, live, visiting: true)) return destination;
            if (player.MapPortalRun is { } previous && previous.Run != run.Run)
                await PortalsRules.RemoveMapPortals(player, previous);
            await RestoreMapPortals(player, live);
            return destination;
        }
        string visitor = CharacterName(player);
        uint party = player.PartyId;
        return destination with { Done = Arriving };

        void Arriving(ControlResponse response)
        {
            destination.Done?.Invoke(response);
            if (!response.Ok || response.Ticket == 0 || response.Area != at.Area || response.Instance != at.Instance) return;
            long now = Environment.TickCount64;
            if (Visits.Count >= 64)
                foreach (var pair in Visits)
                    if (pair.Value.Until <= now) Visits.TryRemove(pair);
            Visits[response.Ticket] = (visitor, run.Owner, run.Run, party, now + 120_000);
        }
    }

    internal static MapDevice.OpenMap? TownRun(Player player)
    {
        var own = MapDevice.OpenOf(CharacterName(player));
        return Visits.TryRemove(player.Ticket, out var visit) && visit.Until > Environment.TickCount64
            && visit.Visitor == CharacterName(player) && MapDevice.OpenOf(visit.Owner) is { } run
            && run.Run == visit.Run && CanViewRun(player, run, visiting: true, visit.Party) ? run : own;
    }

    /// <summary>The MapDevices.dat row for the clicked/placed device doodad (1 for the template device or a town device).</summary>
    internal static int MapDeviceTypeOf(Player player, uint deviceId)
    {
        lock (player.HideoutDoodads)
            return player.HideoutDoodads.TryGetValue(deviceId, out var d)
                ? HideoutCatalog.MapDeviceType(d.Hash, d.Variation) : 1;
    }

    /// <summary>Opens a map device portal ring directly around the player's current Map Device (used by modules for
    /// Eagon boss quests, Memory Vaults, etc.). Returns the opened run, or null when no Map Device is present.</summary>
    internal static async Task<MapDevice.OpenMap?> OpenDeviceArea(Player player, MapDevice.MapArea area,
        MapMods? mods = null, IReadOnlyDictionary<string, string>? contentData = null, int portalCount = MapDevice.PortalCount)
    {
        var device = MapDeviceHere(player);
        if (device is null) return null;
        bool endgameTown = player.Layout.Id == MapDevice.EndgameTownArea;
        if (!device.Value.Campaign && !endgameTown && !OwnHideout(player)) return null;
        var entrance = global::Game.HideoutDeviceArrivalCell(player, device.Value.Id, device.Value.X, device.Value.Y);
        var activation = MapDevice.ActivateTracked(CharacterName(player), area,
            mods ?? MapMods.None, itemRow: 0,
            returnTo: device.Value.Campaign || endgameTown ? new(player.Layout.Hash, player.InstanceNumber, entrance.X, entrance.Y) : null,
            entrance: new(player.Layout.Hash, player.InstanceNumber, entrance.X, entrance.Y) { Personal = endgameTown },
            bossOption: 0, pantheonSoul: null, portalCount: portalCount, portalVariation: 0, contentData: contentData);
        var open = MapDevice.SetMapDeviceType(CharacterName(player), activation.Map, MapDeviceTypeOf(player, device.Value.Id));
        await NotifyReplaced(player, activation.Closed);
        await ShowActivatedMap(player, open);
        await global::MtxStatisticTracking.ResetMapForOpen(player);
        return open;
    }
    // What the chat says when a run can no longer be entered and its portals are closed with it: the client's own
    // BackendErrors texts (InstanceDoesNotExist, FailedToConnectToInstance).
    const string MapInstanceGone = "The instance does not exist.";
    const string MapNotEntered = "Failed to connect to instance";

    static bool IsCampaignVaalSideArea(Player player, MapDevice.Origin? origin) =>
        AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)
        && (origin is null || !MapDevices.IsMapArea(origin.Area));

    static MapDevice.Origin? MapReturnOrigin(Player player)
    {
        var map = MapDevice.ForInstance(player);
        var origin = map?.ReturnTo ?? map?.Entrance;
        // A map opened from inside another map can have its own run without owning the hideout
        // device. Route its existing return portal to the parent, including the expiry fallback.
        // A direct admission has an exit but no device. Its source may be a town or campaign area.
        if (origin == null && global::Game.MapRunOf(player) is { ReturnTo: { } parent } run
            && (run.DirectEntry || MapDevices.IsMapArea(player.Layout.Hash) && MapDevices.IsMapArea(parent.Area)))
            origin = parent;
        return IsCampaignVaalSideArea(player, origin) ? null : origin;
    }

    // Use the same hideout owner in the portal label and transfer. The scroll's creator
    // still owns the object, its cosmetic effect and the right to replace it.
    static string? ReturnOwner(Player player, MapDevice.Origin? origin) =>
        origin is not null && !player.Character.Ssf && HideoutCatalog.ByArea(origin.Area) is not null
            ? global::Game.MapOwnerOf(player) : null;

    // A click on a portal back: at its cell by the device, in the instance the portal was opened from while that instance
    // is live, else in a new one of the area when it is gone (a hideout is always seed 1, so the cell is the same, and the
    // run's portals follow to its device: FollowDeviceToThisInstance; any other area is generated anew, so the recorded
    // device cell is not where anything stands now and the player arrives at the area's own arrival point). A transfer to an
    // instance Auth no longer has is refused ("instance N unavailable in this league") and leaves the player in the map
    // with a portal that does nothing (live 2026-11-18: the Simulacrum, six minutes after its hideout stood empty).
    internal static PendingTransfer ReturnTransfer(MapDevice.Origin origin, bool instanceGone, string? instanceOwner = null) =>
        instanceGone && !AreaInstances.RecreatedOnEntry(origin.Area)
            ? new(origin.Area, 0, false)
            : new(origin.Area, instanceGone ? 0 : origin.Instance, false, ArriveAt: (origin.X, origin.Y)) { InstanceOwner = instanceOwner };

    const string SirusExitKey = "Portals.SirusExit";
    sealed record Exit(uint Id, int X, int Y);

    internal static void SirusKilled(KillContext kill)
    {
        var player = kill.Player;
        if (player.Layout.Id != "AtlasExilesBoss5" || kill.VarietyId != "Metadata/Monsters/AtlasExiles/AtlasExile5"
            || player.Instance is not { } instance || instance.ContentState.ContainsKey(SirusExitKey)) return;

        var (x, y) = player.Layout.Near(kill.At);
        var exit = new Exit(player.TakeObjectId(), x, y);
        if (!instance.ContentState.TryAdd(SirusExitKey, System.Text.Json.JsonSerializer.Serialize(exit))) return;

        // Allocate the deferred work only for the boss, never for ordinary kills.
        PublishExit(kill, instance);

        static void PublishExit(KillContext death, InstanceState area) =>
            death.Later(() => Task.WhenAll(area.PlayersExcept(0).Select(PublishTo)));

        static async Task PublishTo(Player member)
        {
            // Failure of one private exit must not interrupt the rest of the kill.
            try { await ShowSirusExit(member); }
            catch (Exception ex) when (ex is OutputWriteFailedException or SocketException or ObjectDisposedException
                || OutputEnded(member) && ex is OperationCanceledException or InvalidOperationException) { }
        }
    }

    internal static async Task ShowSirusExit(Player player)
    {
        if (player.Layout.Id != "AtlasExilesBoss5" || player.Closed || player.LeavingArea
            || !player.Connection.PlayerSent || player.Instance is not { } instance
            || !instance.ContentState.TryGetValue(SirusExitKey, out var text)
            || System.Text.Json.JsonSerializer.Deserialize<Exit>(text) is not { } exit) return;

        // A shared exit uses the peer return path, including its walk and 0x8f relists.
        // No character owns it, so replacing a scroll portal cannot retire it.
        lock (player.PeerPortals)
            if (!player.PeerPortals.TryAdd(exit.Id, ("", exit.X, exit.Y, 0))) return;
        bool created = false;
        try
        {
            await global::Game.Private(player, async () =>
            {
                created = await CreateMapReturn(player, MapReturnOrigin(player), exit.Id,
                    (exit.X, exit.Y), "Sirus exit");
            });
        }
        finally
        {
            if (!created)
                lock (player.PeerPortals) player.PeerPortals.Remove(exit.Id);
        }
    }

    // In a map's area (one a map item opens): a portal back to the hideout next to the arrival point, listed in 0x8f without
    // a device once the world is active (21-hideouts.md §5). It is not used up.
    internal static async Task SpawnMapReturnPortal(Player player)
    {
        if (AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)) return;
        var origin = MapReturnOrigin(player);
        // A recipe destination may also host a separate encounter with its own extraction portal.
        // RandomContentBlueprintWing shares HeistMansion9 with Adiyah's contracts, for example.
        if (origin is null && (!MapDevices.IsMapArea(player.Layout.Hash) || GameEvents.IsPortalBlocked(player))) return;
        // Another player's or own town portal in this map instance stands instead (SpawnTownPortals): don't place an extra one at start.
        if (ActiveMapPortal(player.Layout.Hash, player.InstanceNumber) is not null) return;
        // Returning from a side area changes the player's arrival point. The default
        // portal stays at the map entrance, clear of the gate back into the side area.
        var (x, y) = player.Layout.Near(player.Layout.Anchor);
        uint id = player.TakeObjectId();
        if (!await CreateMapReturn(player, origin, id, (x, y), "the return portal")) return;
        player.ReturnPortal = (id, x, y);
        player.ReturnPortalTo = 0;
    }

    static async Task<bool> CreateMapReturn(Player player, MapDevice.Origin? origin, uint id, (int X, int Y) cell,
        string label)
    {
        ushort fallbackTown = player.Character.LastTown != 0 ? player.Character.LastTown : AreaLayouts.LioneyesWatch;
        ushort destination = origin?.Area ?? HomeHideout(player)?.AreaHash16 ?? fallbackTown;
        var (x, y) = cell;
        ushort? variation = global::Game.MapRunOf(player) is { PortalVariation: not 0 } run ? run.PortalVariation : null;
        string? owner = ReturnOwner(player, origin);
        await global::Game.ListStandingPortal(player, id, destination, label, owner, variation);
        if (!await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
            new MapPortalObject(x, y, -1, MapPortalType, Open: 1, Rotation: player.PortalRotationRadians).Blob()),
            $"0x02bb create {label} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false)) return false;
        global::Game.ListPortal(player, id, destination, label, MapPortalEntryMs, owner: owner, variation: variation);
        return true;
    }

    internal static async Task ExpireMapPortals(MapDevice.OpenMap run, bool onDeath = false)
    {
        if (MapDevice.ExpirePortals(run, Environment.TickCount64, onDeath) is not { } expired) return;
        foreach (int index in expired.Expired) await RetireMapPortal(expired.Map, index);
    }

    // The device can stand empty while this map runs. Use the map's shared deadline independently of either area's frames.
    internal static async Task RunMapPortalTimer(MapDevice.OpenMap run, IModuleContext module)
    {
        try
        {
            while (module.Lifetime.IsActive && MapDevice.OpenOf(run.Owner) is { PortalsLeft: > 0 } current
                && current.Run == run.Run)
            {
                long delay = current.NextPortalExpiry - Environment.TickCount64;
                if (delay > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(delay), module.Lifetime.Stopping).ConfigureAwait(false);
                if (!module.Lifetime.IsActive) return;
                await ExpireMapPortals(current).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (module.Lifetime.Stopping.IsCancellationRequested) { }
        catch (Exception ex) { module.Log($"Map portal timer for {run.Run} failed: {ex.Message}"); }
    }

    // A click on a map portal (C→S 0x24): walk there, then enter the map, creating it for the first entrant.
    internal static async Task UseMapPortal(Player player,
        InstanceTransfer.UseSkillOnObject use, (int X, int Y, int Index) at, double requestedAt)
    {
        var run = player.MapPortalRun;
        if (run is null || !CanViewRun(player, run, visiting: true)) return;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, AreaTransitionObjectSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 map portal 0x{use.TargetId:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.PendingTransfer is not null) return;
        if (!PlayerWalk.InWalkUpRange(stop, (at.X, at.Y), AreaTransitionObjectSize))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} map portal 0x{use.TargetId:x} out of reach from ({stop.X}, {stop.Y})");
            return;
        }
        lock (player.MapPortals)
            if (!player.MapPortals.ContainsKey(use.TargetId) || player.MapPortalRun?.Run != run.Run) return;
        string character = run.Owner;
        // The map's instance is gone (it expired while the hideout stood empty): the run ends here, before a portal is
        // spent on a transfer that cannot arrive and the rest are left behind (live 2026-11-18). It asks for the open map's
        // instance, not the run this connection's portals were placed with (still 0 for a guest who saw them before the
        // first portal was taken).
        if (MapDevice.OpenOf(character) is not { } open || open.Run != run.Run) return;
        bool expired = await AreaInstances.Gone(player, open.Area.Hash16, open.Instance);
        if (!PlayerActionCurrent(player, action) || player.PendingTransfer is not null || !CanViewRun(player, run, visiting: true)) return;
        lock (player.MapPortals)
            if (!player.MapPortals.ContainsKey(use.TargetId) || player.MapPortalRun?.Run != run.Run) return;
        if (expired)
        {
            await ExpireMapRun(player, open, notify: true);
            return;
        }
        foreach (var check in GameHooks.MapPortalRefusal.For(player))
            if (check(player, open) is { } refusal)
            {
                await PlayerOf(player).Tell(refusal);
                return;
            }
        bool preserve = RandomRolls.Chance(run.Mods.Get(Stat.MapPctChanceToNotConsumePortalOnEntry), 100, global::Game.AreaRng(player));
        if (run.PortalExpirySeconds > 0)
        {
            await ExpireMapPortals(run);
            if (!PlayerActionCurrent(player, action) || player.PendingTransfer is not null) return;
        }

        bool spendOnEntry = !run.PortalsCloseOnDeath;
        bool reserve = run.Mods.Get(Stat.MapSoloMode) > 0 || (!spendOnEntry && open.Instance == 0);
        MapDevice.OpenMap map;
        int portalsLeft;
        if (reserve)
        {
            if (MapDevice.ReservePortal(character, at.Index, run.Run, player) is not { } reserved) return;
            map = reserved;
            portalsLeft = reserved.PortalsLeft;
        }
        else if (!spendOnEntry)
        {
            if (MapDevice.OpenOf(character) is not { } current || current.Run != run.Run
                || current.Instance == 0 || !current.Left.Contains(at.Index)) return;
            map = current;
            portalsLeft = current.PortalsLeft;
        }
        else
        {
            if (MapDevice.TakePortal(character, at.Index, run.Run, preserve) is not var (taken, left)) return;
            map = taken;
            portalsLeft = left;
            if (!preserve) await RetireMapPortal(run, at.Index);
        }

        try
        {
            var spot = MapEntrySpot(CharacterName(player), map);
            Console.WriteLine($"[gateway] {player.Connection.Remote} map portal at place {at.Index} {(reserve ? "reserved" : spendOnEntry ? "taken" : "reused")}: {portalsLeft} left, into {(map.Instance == 0 ? "a new instance" : $"instance {map.Instance}")} of {map.Area.Name}"
                + (spot is { } own ? $", at the player's own portal ({own.X}, {own.Y})" : ""));
            await ChangeArea(player, new PendingTransfer(map.Area.Hash16, map.Instance, map.Instance == 0, ArriveAt: spot)
            {
                TransitionType = InstanceTransfer.TransitionMapPortal,
                Map = MapDevice.Run.Of(character, map),
                Done = r =>
                {
                    if (reserve)
                    {
                        var finished = MapDevice.FinishReservedPortal(map, at.Index, r.Ok ? r.Instance : 0, spendOnEntry && !preserve);
                        if (!r.Ok) return;
                        MapDevice.Entered(finished ?? map, r.Instance);
                        if (spendOnEntry && !preserve && finished is not null) _ = RetireMapPortal(run, at.Index);
                    }
                    else if (r.Ok) MapDevice.Entered(map, r.Instance);
                    // An ordinary run which failed to enter should not keep portals that lead nowhere.
                    else if (spendOnEntry) _ = EndMapRun(player, run, MapNotEntered);
                },
            }, $"map portal to {map.Area.Name}");
        }
        catch
        {
            if (reserve) MapDevice.FinishReservedPortal(map, at.Index, instance: 0);
            throw;
        }
    }

    static OpenPortal? ActiveMapPortal(ushort area, ulong instance)
    {
        if (instance == 0) return null;
        if (MapDevice.InInstance(area, instance)?.Owner is { } owner
            && MapTownPortals.TryGetValue(owner, out var ownersPortal)
            && ownersPortal.Area == area && ownersPortal.Instance == instance)
            return ownersPortal;
        return MapTownPortals.Values.FirstOrDefault(p => p.Area == area && p.Instance == instance);
    }

    // Where an entry through the map device's portals arrives in an entered map: at the character's own town portal in
    // that instance, or the map's shared active portal in that instance, else at the map's start.
    internal static (int X, int Y)? MapEntrySpot(string character, MapDevice.OpenMap map)
    {
        if (map.Instance == 0) return null;
        if (MapTownPortals.TryGetValue(character, out var own)
            && own.Area == map.Area.Hash16 && own.Instance == map.Instance)
            return (own.X, own.Y);
        return ActiveMapPortal(map.Area.Hash16, map.Instance) is { } shared ? (shared.X, shared.Y) : null;
    }

    // C→S 0x00d8, the map device window's Activate (21-hideouts.md §5): one map (its affixes and the scarabs/fragments)
    // or a MapDeviceRecipes set with no map. Then one item from each slot's stack is consumed, the area opens (the first
    // portal taken makes its instance) and its portals appear around the device, replacing any open before. Otherwise the chat says why.
    internal static Task ActivateMapDevice(Player player, (ushort Target, byte Index) activate) =>
        ActivateDeviceSlots(player, PlayerInventories.MapDevice, ItemsOf(player).Items(PlayerInventories.MapDevice),
            activate.Target, activate.Index, $"0x00d8 activate the map device (target 0x{activate.Target:x4}, index {activate.Index})",
            allowCampaign: true);

    /// <summary>Returns a short label (e.g. <c>"Open: Incandescent Invitation"</c>) when the player is at a Map Device
    /// and has a standalone non-Atlas invitation, boss key, Reliquary Key, or fragment set sitting in its slots (including
    /// the scarab/fragment slots); null otherwise.</summary>
    internal static string? OpenableNonAtlasLabel(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return null;
        if (MapDeviceHere(player) is null) return null;
        var all = ItemsOf(player).Items(PlayerInventories.MapDevice);
        if (all.Count == 0) return null;
        if (StandaloneRecipe(all) is not { } nonMapNonScarab) return null;
        if (nonMapNonScarab.Count == 1)
            return $"Open: {nonMapNonScarab[0].Type.Name}";
        var slots = nonMapNonScarab.Select(e => new MapDevice.Slot(e.Item.Item.TypeHash, e.Type.Class, e.Type.Name,
            e.Type.Row, e.Item.Item.Mods, e.Item.Item.Quality)
        {
            AlternateQualityType = e.Item.Item.AlternateQualityType,
            Components = e.Type.Components,
            Rarity = e.Item.Item.Rarity,
            Corrupted = e.Item.Item.Corrupted,
            Identified = e.Item.Item.Identified,
            BaseId = e.Type.Id,
            NameWords = e.Item.Item.NameWords,
            SourceItem = e.Item.Item,
        }).ToArray();
        if (MapDevices.Check(slots, CharacterName(player), Items.Mods, out _, campaign: false, player: player) is { } opening)
            return $"Open: {opening.Area.Name}";
        return null;
    }

    static List<(InventoryItem Item, ItemCatalog.BaseType Type)>? StandaloneRecipe(IReadOnlyList<InventoryItem> all)
    {
        List<(InventoryItem Item, ItemCatalog.BaseType Type)> candidates = [];
        foreach (var item in all)
        {
            if (Items.ByHash(item.Item.TypeHash) is not { } type) return null;
            if (type.Class is MapDevice.MapClass or MapDevice.MapKeyClass
                || type.Components.Contains("Map") || type.Components.Contains("MapKey")
                || MapDevice.IsScarab(item.Item.TypeHash)) continue;
            candidates.Add((item, type));
        }
        return candidates.Count > 0 && MapDevices.OpensWithoutMap([.. candidates.Select(c => c.Type.Row)])
            ? candidates : null;
    }

    /// <summary>Activates items currently in the Map Device slots (including standalone non-Atlas invitations, boss tokens,
    /// Reliquary Keys, or fragment sets in scarab/fragment slots), or a named recipe item from the Map Device or inventory.</summary>
    internal static async Task ActivateMapDeviceCommand(Player player, string[] args)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        Task Tell(string text) => Send(player, InstanceChat.ChatLine(text), $"0x0017 chat line \"{text}\"");
        if (MapDeviceHere(player) is null)
        {
            await Tell("There is no Map Device here. Go to your Hideout or Karui Shores first.");
            return;
        }
        var items = ItemsOf(player);
        string query = string.Join(' ', args).Trim();
        bool wantsDevice = query.Length == 0
            || string.Equals(query, "map", StringComparison.OrdinalIgnoreCase)
            || string.Equals(query, "device", StringComparison.OrdinalIgnoreCase);

        if (!wantsDevice)
        {
            InventoryItem? FindNamed(byte row)
            {
                foreach (var it in items.Items(row))
                {
                    if (Items.ByHash(it.Item.TypeHash) is not { } t) continue;
                    if (!MapDevice.AcceptsItem(it.Item.TypeHash, t.Class, player) && !MapDevices.OpensWithoutMap([t.Row])) continue;
                    if (string.Equals(t.Name, query, StringComparison.OrdinalIgnoreCase))
                        return it;
                }
                return null;
            }

            if (FindNamed(PlayerInventories.MapDevice) is { } inDevice)
            {
                await ActivateDeviceSlots(player, PlayerInventories.MapDevice, [inDevice],
                    target: 0, bossOptionInput: 0, $"/open \"{query}\" (from Map Device)", allowCampaign: true);
                return;
            }
            if (FindNamed(PlayerInventories.MainInventory) is { } inInv)
            {
                await ActivateDeviceSlots(player, PlayerInventories.MainInventory, [inInv],
                    target: 0, bossOptionInput: 0, $"/open \"{query}\" (from inventory)", allowCampaign: false);
                return;
            }
            await Tell($"No Map Device item matching \"{query}\" was found in your Map Device or inventory.");
            return;
        }

        var all = items.Items(PlayerInventories.MapDevice);
        if (all.Count == 0)
        {
            await Tell("Put an invitation, boss key, fragment set, or map in your Map Device (top or scarab slots) first.");
            return;
        }

        // Open standalone non-Atlas recipes without consuming leftover maps or scarabs sitting in other slots.
        if (StandaloneRecipe(all) is { } recipe && recipe.Count < all.Count)
        {
            await ActivateDeviceSlots(player, PlayerInventories.MapDevice, [.. recipe.Select(c => c.Item)],
                target: 0, bossOptionInput: 0, "standalone Map Device recipe", allowCampaign: false);
            return;
        }
        await ActivateDeviceSlots(player, PlayerInventories.MapDevice, all,
            target: 0, bossOptionInput: 0, "/open map (Map Device)", allowCampaign: true);
    }

    // C→S 0x0297, the map receptacle's Memory Line Activate (mode 0x5e, inventory row 94 MemoryLineMaps1).
    internal static Task ActivateMemoryLine(Player player, byte bossOption) =>
        ActivateDeviceSlots(player, PlayerInventories.MemoryLineMaps, ItemsOf(player).Items(PlayerInventories.MemoryLineMaps),
            target: MemoryLineActivateTarget, bossOption, $"0x0297 activate memory line (index {bossOption})", allowCampaign: false);

    sealed class ActivationConsumeAbortedException : Exception;

    // C→S 0x0298, the map receptacle's Maven Invitation Activate (mode 0x56, inventory row 86 MavenInvitations, slot 0..10).
    internal static async Task ActivateMavenInvitation(Player player, byte invitationIndex)
    {
        if (invitationIndex > 10)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0298 activate Maven invitation slot {invitationIndex}: out of range");
            await Send(player, InstanceChat.ChatLine("Invalid Maven invitation slot."),
                "0x0017 chat line \"Invalid Maven invitation slot.\"");
            return;
        }
        var all = ItemsOf(player).Items(PlayerInventories.MavenInvitations);
        var chosen = all.Where(i => i.X == invitationIndex).ToList();
        if (chosen.Count == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0298 activate Maven invitation slot {invitationIndex}: empty");
            await Send(player, InstanceChat.ChatLine("No Maven invitation is placed in that slot."),
                "0x0017 chat line \"No Maven invitation is placed in that slot.\"");
            return;
        }
        if (chosen.Count != 1 || !MapDevice.IsMavenInvitation(chosen[0].Item.TypeHash))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0298 activate Maven invitation slot {invitationIndex}: not a Maven invitation");
            await Send(player, InstanceChat.ChatLine("Only a Maven invitation can be activated in that slot."),
                "0x0017 chat line \"Only a Maven invitation can be activated in that slot.\"");
            return;
        }
        await ActivateDeviceSlots(player, PlayerInventories.MavenInvitations, chosen,
            target: 0, bossOptionInput: 0, $"0x0298 activate Maven invitation slot {invitationIndex}", allowCampaign: false);
    }

    static async Task ActivateDeviceSlots(Player player,
        byte inventoryRow, IReadOnlyList<InventoryItem> slots, ushort target, byte bossOptionInput, string logHeader, bool allowCampaign)
    {
        ClearMapDeviceWindow(player);
        var device = MapDeviceHere(player);
        var items = ItemsOf(player);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= {logHeader}: " +
            $"{string.Join(", ", slots.Select(i =>
            {
                string name = Items.ByHash(i.Item.TypeHash)?.Name ?? $"0x{i.Item.TypeHash:x8}";
                return i.Item.StackSize > 1 ? $"{name} ×{i.Item.StackSize}" : name;
            }).DefaultIfEmpty("empty"))}");
        Task Tell(string text) => Send(player, InstanceChat.ChatLine(text), $"0x0017 chat line \"{text}\"");
        if (device is null) { await Tell("There is no Map Device here."); return; }
        bool campaign = allowCampaign && device.Value.Campaign;
        bool endgameTown = player.Layout.Id == MapDevice.EndgameTownArea;
        if (!device.Value.Campaign && !endgameTown && !OwnHideout(player)) { await Tell("Only the hideout owner can activate this Map Device."); return; }
        if (!allowCampaign && device.Value.Campaign) { await Tell("This Map Device cannot activate that mode."); return; }
        if (inventoryRow == PlayerInventories.MapDevice && !campaign && slots.Count > MapDeviceSlotLimit(player))
        {
            await Tell("You have not unlocked that many Map Device slots.");
            return;
        }
        MapDevice.Slot[] checkedSlots = [.. slots.Select(i => Items.ByHash(i.Item.TypeHash) is { } t
            ? new MapDevice.Slot(i.Item.TypeHash, t.Class, t.Name, t.Row, i.Item.Mods, i.Item.Quality)
            {
                AlternateQualityType = i.Item.AlternateQualityType, Components = t.Components,
                Rarity = i.Item.Rarity, Corrupted = i.Item.Corrupted, Identified = i.Item.Identified, BaseId = t.Id, NameWords = i.Item.NameWords,
                SourceItem = i.Item, OwnArea = GameEvents.ResolveMapItemArea(player, i.Item),
            }
            : new MapDevice.Slot(i.Item.TypeHash, "", $"Item 0x{i.Item.TypeHash:x8}", -1, [], 0) { SourceItem = i.Item })];
        byte bossOption = !campaign && bossOptionInput is >= 1 and <= 3 ? bossOptionInput : (byte)0;
        var opening = MapDevices.Check(checkedSlots, CharacterName(player), Items.Mods, out string why, campaign: campaign, player: player);
        if (opening is not null && !campaign)
        {
            // Unwavering Vision (map_device_cannot_augment_maps_with_fragments): refuse maps augmented by scarabs/fragments.
            if (opening.Mods.FragmentCount > 0 && global::Game.AtlasStats(player).GetValueOrDefault(Stat.MapDeviceCannotAugmentMapsWithFragments) > 0)
            {
                opening = null;
                why = "Unwavering Vision prevents augmenting Maps with Scarabs or Fragments.";
            }
            else if (opening.Mods.Get(Stat.MapNumberOfAdditionalMods) is int extraMods and > 0
                && checkedSlots.FirstOrDefault(s => s.IsMap) is { } mapSlot
                && Items.ByHash(mapSlot.TypeHash) is { } mapType)
            {
                // Cartography Scarab of Risk: roll X additional random map explicit modifiers onto the opened map.
                var extraExplicit = opening.Mods.ExplicitMods.ToList();
                var extraKinds = opening.Mods.ExplicitModKinds.ToList();
                var sum = opening.Mods.Stats.ToDictionary();
                var rolls = RollsFor(player);
                var rng = AreaRng(player);
                var probe = ItemCatalog.Create(mapType) with { ItemLevel = (byte)Math.Clamp(opening.Area.Level, 1, 100), Rarity = ItemRarity.Rare };
                var rolledExtra = rolls.Roll(probe, ItemRarity.Rare, rng, shape: (extraMods, Math.Max(1, (extraMods + 1) / 2)));
                foreach (var mod in rolledExtra.Mods.Where(m => m.Section == ModSection.Explicit).Take(extraMods))
                {
                    if (Items.Mods.ByHash(mod.Hash) is not { } def) continue;
                    var own = new Dictionary<uint, int>();
                    for (int s = 0; s < def.Stats.Count && s < mod.Values.Count; s++)
                        if (mod.Values[s] != 0)
                        {
                            uint st = def.Stats[s].Id;
                            own[st] = own.GetValueOrDefault(st) + mod.Values[s];
                            sum[st] = sum.GetValueOrDefault(st) + mod.Values[s];
                        }
                    if (own.Count > 0)
                    {
                        extraExplicit.Add(own);
                        extraKinds.Add(def.GenerationType);
                    }
                }
                opening = opening with
                {
                    Mods = new MapMods(sum, opening.Mods.Quality)
                    {
                        ExplicitMods = extraExplicit, ExplicitModKinds = extraKinds,
                        Implicit = opening.Mods.Implicit, Fragments = opening.Mods.Fragments,
                        FragmentCount = opening.Mods.FragmentCount, ScarabCount = opening.Mods.ScarabCount,
                        ScarabKinds = opening.Mods.ScarabKinds, MapRarity = opening.Mods.MapRarity,
                        Corrupted = opening.Mods.Corrupted, AtlasFamilies = opening.Mods.AtlasFamilies,
                        ContentFlags = opening.Mods.ContentFlags,
                    },
                };
            }
        }
        if (opening is not null && bossOption != 0)
            opening = opening with { BossOption = global::Game.EligibleBossOption(player, opening, bossOption) };
        var request = new MapOpening(player, checkedSlots, campaign, opening, why) { Target = target };
        // Horned Scarab of Preservation (chance_to_not_consume_other_scarabs_%): preserve other scarabs in the device.
        if (opening is not null && !campaign && opening.Mods.Get(Stat.ChanceToNotConsumeOtherScarabsPct) is int preservePct and > 0
            && (preservePct >= 100 || AreaRng(player).Next(100) < preservePct))
        {
            var keepConsume = new List<int>(checkedSlots.Length);
            for (int i = 0; i < checkedSlots.Length; i++)
            {
                bool isOtherScarab = checkedSlots[i].BaseId.Contains("/Scarabs/", StringComparison.Ordinal)
                    && !(MapDevices.Runs.FragmentOf(checkedSlots[i].BaseRow) is { } frag
                        && frag.ModRows.Any(mr => Items.Mods.Row(mr)?.Stats.Any(st => st.Id == Stat.ChanceToNotConsumeOtherScarabsPct) == true));
                if (!isOtherScarab) keepConsume.Add(i);
            }
            request.ConsumeSlots = keepConsume;
        }
        GameEvents.ResolveMapOpening(request);
        opening = request.Opening;
        why = request.Reason;
        int[] consumedIndices = request.ConsumeSlots?.ToArray() ?? Enumerable.Range(0, slots.Count).ToArray();
        bool explicitZeroConsume = request.ConsumeSlots is { Count: 0 };
        // Only an opening the check and the handlers allowed can have bad inputs; a refusal keeps its own reason.
        if (opening is not null && ((!explicitZeroConsume && consumedIndices.Length == 0)
            || consumedIndices.Distinct().Count() != consumedIndices.Length
            || consumedIndices.Any(i => i < 0 || i >= slots.Count)))
        { opening = null; why = "The selected recipe has no valid inputs."; }
        // Only a map the opening consumes counts: a map left in the device does not make the opened area unidentified.
        if (opening is not null)
            opening = global::Game.ApplyUnidentifiedMap(opening, [.. consumedIndices.Select(i => checkedSlots[i])]);
        if (opening is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} map device not activated: {why}");
            await Tell(why);
            return;
        }
        var area = opening.Area;
        byte resolvedBossOption = !campaign
            ? global::Game.EligibleBossOption(player, opening, opening.BossOption != 0 ? opening.BossOption : bossOption)
            : (byte)0;
        // One from each slot's stack, in one transaction: leftover stacks stay in the device (a shop scarab stack is 20).
        if (consumedIndices.Length > 0)
        {
            (List<uint> gone, List<InventoryItem> left) consumed;
            try
            {
                consumed = Saves.Atomically(() =>
                {
                    var current = items.Items(inventoryRow);
                    foreach (int index in consumedIndices)
                        if (!current.Any(i => i.Id == slots[index].Id))
                            throw new ActivationConsumeAbortedException();
                    var gone = new List<uint>();
                    var left = new List<InventoryItem>();
                    foreach (int index in consumedIndices)
                    {
                        var slot = slots[index];
                        if (items.ConsumeOne(inventoryRow, slot.Id) is not { } take)
                            throw new ActivationConsumeAbortedException();
                        gone.Add(slot.Id);
                        if (take.Left is { } remain) left.Add(remain);
                    }
                    return (gone, left);
                });
            }
            catch (ActivationConsumeAbortedException)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} map device activation aborted: input slot(s) changed before consumption");
                await Tell("The items in the Map Device changed; activation cancelled.");
                return;
            }
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(inventoryRow),
                items.NextRevision(inventoryRow), consumed.gone, consumed.left),
                $"0x00bf inventory {PlayerInventories.InventoryId(inventoryRow)}: the map device consumed {consumed.gone.Count} slot(s)"
                + (consumed.left.Count == 0 ? "" : $", {consumed.left.Count} stack(s) left"));
        }
        var entrance = global::Game.HideoutDeviceArrivalCell(player, device.Value.Id, device.Value.X, device.Value.Y);
        int portalLimit = opening.Mods.Get(Stat.MapPortalLimit);
        MapDevice.OpenMap open;
        lock (OpeningLock)
        {
            var counter = MapDeviceOpeningPlayers.GetValue(player, _ => new OpeningCounter());
            counter.Count++;
        }
        try
        {
            await global::Game.SendPlayerQuestFlags(player, "0x02bc MapDeviceOpening on");
            var activation = MapDevice.ActivateTracked(CharacterName(player), area,
                opening.Mods, opening.ItemRow,
                // Back next to the device, never on it: its own cell is inside its collision hull and the player could not move.
                campaign || endgameTown || request.ReturnToSource ? new(player.Layout.Hash, player.InstanceNumber, entrance.X, entrance.Y) : null,
                entrance: new(player.Layout.Hash, player.InstanceNumber, entrance.X, entrance.Y) { Personal = endgameTown },
                bossOption: resolvedBossOption,
                pantheonSoul: opening.PantheonSoul, portalCount: portalLimit > 0 ? portalLimit : MapDevice.PortalCount,
                portalVariation: opening.PortalVariation, contentData: opening.ContentData);
            open = MapDevice.SetMapDeviceType(CharacterName(player), activation.Map, MapDeviceTypeOf(player, device.Value.Id));
            await NotifyReplaced(player, activation.Closed);
            foreach (var activated in request.OnActivated) await activated(player, open);
        }
        finally
        {
            bool zero;
            lock (OpeningLock)
            {
                if (MapDeviceOpeningPlayers.TryGetValue(player, out var counter))
                {
                    counter.Count = Math.Max(0, counter.Count - 1);
                    zero = counter.Count == 0;
                    if (zero) MapDeviceOpeningPlayers.Remove(player);
                }
                else zero = true;
            }
            if (zero && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                try { await global::Game.SendPlayerQuestFlags(player, "0x02bc MapDeviceOpening off"); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
            }
        }
        if (campaign)
            await SetQuestFlags(player, ["a7q2-DeliveredItem"]);
        else
        {
            if (!ClientHasQuestFlag(player, "MapDeviceActive"))
                await SetQuestFlags(player, ["MapDeviceActive"]);
            if (!player.Character.LeagueQuestFlags.Contains(Quests.League.UsedMapDevice))
                await SetLeagueQuestFlags(player, [Quests.League.UsedMapDevice]);
        }
        if (area.Id == "MavenHub" && player.Connection.PlayerSent)
            await global::Game.SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerQuestFlagsUpdate(player.Id, global::Game.PlayerQuestFlags(player)),
                "0x02bc Maven Crucible portal quest flags");
        string extra = opening.Mods.ExtraMagicPacks > 0 || opening.Mods.PacksDropCards > 0
            ? $", +{opening.Mods.ExtraMagicPacks} magic packs, {opening.Mods.PacksDropCards} pack(s) drop cards"
            : "";
        string bossLabel = resolvedBossOption switch { 1 => ", boss Maven", 2 => ", boss Eater of Worlds", 3 => ", boss Searing Exarch", _ => "" };
        Console.WriteLine($"[gateway] {player.Connection.Remote} map device opened {area.Name} ({area.Id}, 0x{area.Hash16:x4}, tier {area.Tier}, {opening.Mods}{extra}{bossLabel}, device type {open.MapDeviceType}): {open.PortalsLeft} portals");
        await ShowActivatedMap(player, open);
        await global::MtxStatisticTracking.ResetMapForOpen(player);
    }

    // A click on the portal back (C→S 0x24, the map's own or a Portal Scroll's): walk there, then to the hideout next to its
    // waypoint, or to the town the scroll's portal leads to (ReturnPortalTo), at its spawn.
    internal static async Task UseMapReturnPortal(Player player,
        InstanceTransfer.UseSkillOnObject use, (int X, int Y) at, double requestedAt, ushort? returnToTown = null,
        Func<bool>? portalStillOpen = null)
    {
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, AreaTransitionObjectSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 portal back 0x{use.TargetId:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || portalStillOpen is not null && !portalStillOpen()) return;
        // A portal is used from where the walk ended, as an exit is (Travel.OnUseObject): one the walk could not reach
        // (a portal placed off the floor, or across a gap) must not carry the player through.
        if (!PlayerWalk.InWalkUpRange(stop, (at.X, at.Y), AreaTransitionObjectSize))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} portal back 0x{use.TargetId:x} out of reach from ({stop.X}, {stop.Y})");
            return;
        }
        ushort town = returnToTown ?? player.ReturnPortalTo;
        if (MapReturnOrigin(player) is { } origin)
        {
            // Any origin's instance expires while the player is in the map (six minutes after it stood empty), and Auth
            // refuses a transfer to an instance it no longer has: the portal would then do nothing. A town or a hideout is
            // made again at the same cells; an expired map parent redirects to the player's hideout/town (never creating a
            // free new map instance); any other area is generated anew at its arrival point.
            bool gone = origin.Instance != 0 && await AreaInstances.Gone(player, origin.Area, origin.Instance);
            if (!PlayerActionCurrent(player, action)) return;   // the instance list took a moment
            if (gone && MapDevices.IsMapArea(origin.Area))
            {
                await ChangeArea(player, global::Game.ExpiredMapFallbackTransfer(player) with { TransitionType = InstanceTransfer.TransitionMapPortal },
                    "return from side area: parent map expired");
                return;
            }
            // A guest goes back to the run owner's hideout, not to one of its own: once that instance is gone Auth keys a
            // personal area on InstanceOwner (EnterPersonal), and without it the guest got a hideout of its own.
            string? owner = ReturnOwner(player, origin);
            await ChangeArea(player, ReturnTransfer(origin, gone, owner) with { TransitionType = InstanceTransfer.TransitionMapPortal },
                gone ? "return to the map device: its instance is gone, a new one" : "return to the map device");
        }
        else if (town != 0)
        {
            // Area -> Town never consumes a campaign town portal; it stays open in town until the owner returns through it.
            // The player arrives on the cell of the town portal (retail 0x02cb create = the portal's cell in every captured
            // town); AtSpawn only when the town has no portal spot.
            await ChangeArea(player, new PendingTransfer(town, 0, false, AtSpawn: true)
            {
                ArrivalKind = InstanceTransfer.TransitionTownPortal,
                TransitionType = InstanceTransfer.TransitionTownPortal,
            }, "portal to town");
        }
        else if (HasPersonalHideout(player))
            await WarpToHideout(player, "map portal back", InstanceTransfer.TransitionMapPortal);
        else
            await ChangeArea(player, new PendingTransfer(player.Character.LastTown != 0 ? player.Character.LastTown : AreaLayouts.LioneyesWatch, 0, false, AtSpawn: true)
                { TransitionType = InstanceTransfer.TransitionMapPortal }, "map portal back to town");
    }

    sealed record MapDeviceWindow(GameArea? Area, uint DeviceId, ulong Instance);
    sealed class OpeningCounter { public int Count; }

    static readonly Lock OpeningLock = new();
    static readonly ConditionalWeakTable<Player, MapDeviceWindow> MapDeviceWindows = new();

    const string MapDeviceWindowOwner = "map-device";

    static void NoteMapDeviceWindow(Player player, uint deviceId, int x, int y)
    {
        player.StashOpen = false;
        player.GuildStashOpen = false;
        player.TradeStashOpen = false;
        global::Game.CloseBenchState(player);
        player.ModuleWindow = MapDeviceWindowOwner;
        player.ModuleWindowAnchor = (MapDeviceWindowOwner, x, y);
        MapDeviceWindows.AddOrUpdate(player, new MapDeviceWindow(player.Area, deviceId, player.InstanceNumber));
        SendMapDeviceFlagsSafe(player, "0x02bc MapDeviceCurrentlyInteractedWith on");
    }

    internal static void ClearMapDeviceWindow(Player player)
    {
        bool had = MapDeviceWindows.Remove(player);
        if (player.ModuleWindow == MapDeviceWindowOwner)
        {
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        if (had && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            SendMapDeviceFlagsSafe(player, "0x02bc MapDeviceCurrentlyInteractedWith off");
    }

    internal static void ClearMapDeviceTransientState()
    {
        MapDeviceWindows.Clear();
        lock (OpeningLock) MapDeviceOpeningPlayers.Clear();
    }

    static void SendMapDeviceFlagsSafe(Player player, string log)
    {
        _ = global::Game.SendPlayerQuestFlags(player, log).ContinueWith(t =>
        {
            if (t.Exception is not null)
                foreach (var ex in t.Exception.Flatten().InnerExceptions)
                    if (ex is not (IOException or ObjectDisposedException or SocketException))
                        Console.WriteLine($"[gateway] {player.Connection.Remote} {log} failed: {ex.Message}");
        }, TaskContinuationOptions.OnlyOnFaulted);
    }

    static readonly ConditionalWeakTable<Player, OpeningCounter> MapDeviceOpeningPlayers = new();

    internal static IReadOnlyList<string> TransientMapDeviceFlags(Player player)
    {
        List<string>? flags = null;
        if (player.ModuleWindow == MapDeviceWindowOwner
            && MapDeviceWindows.TryGetValue(player, out var state)
            && ReferenceEquals(state.Area, player.Area)
            && state.Instance == player.InstanceNumber)
            (flags ??= []).Add("MapDeviceCurrentlyInteractedWith");
        if (MapDeviceOpeningPlayers.TryGetValue(player, out var opening) && Volatile.Read(ref opening.Count) > 0)
            (flags ??= []).Add("MapDeviceOpening");
        return flags is null ? [] : flags;
    }

    // C→S 0x00e6: the map device window's selection (u16 BE area HASH16, u8 slot/option, u8 mode 0x0d). Client-side
    // selection only; validate against the currently admitted map device window in this area and never persist or open a run.
    // Note: HideoutMapDeviceUi closes locally on Escape without a C→S close packet (unlike Crafting Bench 0x02b1), so the
    // server clears this window on activation, walk-away, device replacement, opening another window, death or area exit.
    internal static Task SelectMapDeviceOption(Player player, InstanceMapDevice.SelectOption selection)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return Task.CompletedTask;
        var here = player.Walk.Position(AreaTime(player));
        int closeRange = InteractionCloseRange(0);
        bool open = player.ModuleWindow == MapDeviceWindowOwner
            && MapDeviceWindows.TryGetValue(player, out var state)
            && ReferenceEquals(state.Area, player.Area)
            && state.Instance == player.InstanceNumber
            && MapDeviceHere(player) is { } device && device.Id == state.DeviceId
            && (long)(here.X - device.X) * (here.X - device.X) + (long)(here.Y - device.Y) * (here.Y - device.Y)
                <= (long)closeRange * closeRange;
        if (!open)
        {
            ClearMapDeviceWindow(player);
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e6 map device selection ignored: no open map device window");
            return Task.CompletedTask;
        }
        if (selection.Mode != 0x0d)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e6 map device selection ignored: unknown mode 0x{selection.Mode:x2}");
            return Task.CompletedTask;
        }
        bool knownArea = selection.Area == 0
            || MapDevices.Atlas?.ByHash16(selection.Area) is not null
            || MapDevices.IsMapArea(selection.Area)
            || ClientTables.TableOrNull("WorldAreas")?.Any(r => r.IntOrNull("HASH16") == selection.Area) == true;
        if (!knownArea)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e6 map device selection ignored: unknown area 0x{selection.Area:x4}");
            return Task.CompletedTask;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e6 map device selection: area 0x{selection.Area:x4}, slot/option 0x{selection.Slot:x2}, mode 0x{selection.Mode:x2}");
        return Task.CompletedTask;
    }

    internal static async Task UseEndgameTownMapDevice(Player player,
        InstanceTransfer.UseSkillOnObject use, (int X, int Y) at, double requestedAt)
    {
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, StashReach, out var objectWalk, centreRange: true)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 Karui Shores Map Device ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        await global::Game.DeliverCapturedSouls(player, CharacterName(player));
        await GameEvents.RunMapDeviceOpened(player);
        bool opened = false;
        byte[] openPacket = InstanceWaypoints.OpenUi(InstanceWaypoints.HideoutMapDeviceUi, use.TargetId);
        await Send(player, openPacket, "0x007b open the Karui Shores map device window",
            still: () => PlayerActionCurrent(player, action),
            atGate: () => { opened = true; return openPacket; });
        if (opened) NoteMapDeviceWindow(player, use.TargetId, at.X, at.Y);
    }

    // A click on the map device (C→S 0x24): walk there, then S→C 0x7b kind 5 opens the map device window (21-hideouts.md §4).
    // Its slots and the activation are not served yet.
    internal static async Task UseMapDevice(Player player,
        InstanceTransfer.UseSkillOnObject use, HideoutCatalog.Doodad device, double requestedAt)
    {
        if (!TryBeginObjectWalk(player, requestedAt, device.X, device.Y, StashReach, out var objectWalk, centreRange: true)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 {device.Name} ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        await global::Game.DeliverCapturedSouls(player, CharacterName(player));
        await GameEvents.RunMapDeviceOpened(player);
        bool opened = false;
        byte[] openPacket = InstanceWaypoints.OpenUi(InstanceWaypoints.HideoutMapDeviceUi, use.TargetId);
        await Send(player, openPacket, "0x007b open the map device window",
            still: () => PlayerActionCurrent(player, action),
            atGate: () => { opened = true; return openPacket; });
        if (opened) NoteMapDeviceWindow(player, use.TargetId, device.X, device.Y);
    }

    // C→S 0xe8: Ctrl + click with the Atlas map device open. A map/fragment in the inventory goes into Map1's first
    // free cell; an item already in the slots goes back to the inventory. The client only sends this after the window's
    // +0x10b8 check (0x14030e970 → 0x14216e750).
    internal static async Task MoveToMapDevice(Player player,
        InstanceMapDevice.Move request)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var items = ItemsOf(player);
        // As a drag does.
        if (items.Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Id == request.ItemId) is { } entering
            && GameEvents.FirstInventoryRefusal(player, PlayerInventories.MapDevice, entering.Item) is { } refusal)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e8 Ctrl + click item {request.ItemId} "
                + $"on the map device: refused ({refusal})");
            await Send(player, InstanceChat.ChatLine(refusal), $"0x0017 chat line \"{refusal}\"");
            return;
        }
        if (ItemMoves.MoveToMapDevice(items, request.ItemId, ShapeOf, player) is not { } move)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e8 Ctrl + click item {request.ItemId} on the map device: refused (not there, wrong class or no room) ({request})");
            return;
        }
        await SendDeviceMove(player, items, request.ItemId, move, "0x00e8 Ctrl + click");
        // As a drag does (PortalsModule ejects scarabs beside a mapless set; Blight keys a Blighted map).
        if (move.To == PlayerInventories.MapDevice || move.From == PlayerInventories.MapDevice)
            await GameEvents.RunInventoryChanged(player, PlayerInventories.MapDevice);
    }

    static async Task SendDeviceMove(Player player, PlayerInventories items, uint itemId, ItemMoves.BenchMove move, string why)
    {
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(move.From),
            items.NextRevision(move.From), [itemId], []),
            $"{why}: item {itemId} leaves row {move.From}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(move.To),
            items.NextRevision(move.To), [], [move.Placed]),
            $"{why}: item {itemId} into row {move.To} at ({move.Placed.X}, {move.Placed.Y})");
    }

    // As in 3.29, a set that opens its area without a map (a boss fragment set, an invitation) hides the scarab slots:
    // scarabs already in the device go back to the inventory instead of blocking Activate.
    internal static async Task EjectScarabsBesideMaplessSet(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var items = ItemsOf(player);
        var inside = items.Items(PlayerInventories.MapDevice).ToList();
        var scarabs = inside.Where(i => MapDevice.IsScarab(i.Item.TypeHash)).ToList();
        var rest = inside.Where(i => !MapDevice.IsScarab(i.Item.TypeHash)).ToList();
        if (scarabs.Count == 0 || rest.Count == 0) return;
        var types = rest.Select(i => Items.ByHash(i.Item.TypeHash)).ToList();
        if (types.Any(t => t is null || t.Class is MapDevice.MapClass or MapDevice.MapKeyClass)) return;
        if (!MapDevices.OpensWithoutMap([.. types.Select(t => t!.Row)])) return;
        int stuck = 0;
        foreach (var scarab in scarabs)
        {
            if (ItemMoves.MoveToMapDevice(items, scarab.Id, ShapeOf, player) is { } move)
                await SendDeviceMove(player, items, scarab.Id, move, "map device: scarab beside a mapless set");
            else stuck++;
        }
        string text = stuck == 0
            ? "Scarabs need a map: they were moved to your inventory."
            : "Scarabs need a map: there is no room in your inventory to take them out.";
        await Send(player, InstanceChat.ChatLine(text), $"0x0017 chat line \"{text}\"");
    }

    // Drops the owner's town portal whose source instance Auth no longer has: the area it leads to then gets no
    // portal back to an instance that is gone.
    internal static Task<bool> ExpireTownPortal(Player player, OpenPortal portal) =>
        ExpireTownPortal(player, CharacterName(player), portal);

    internal static async Task<bool> ExpireTownPortal(Player player, string owner, OpenPortal portal)
    {
        if (!await AreaInstances.Gone(player, portal.Area, portal.Instance)) return false;
        OpenPortals.TryRemove(new KeyValuePair<string, OpenPortal>(owner, portal));
        return true;
    }

    // Auth's existence check includes solo ownership. A visitor cannot establish that another solo run expired.
    internal static async Task RestoreMapPortals(Player player, MapDevice.OpenMap open, CancellationToken stopping = default)
    {
        if (stopping.IsCancellationRequested || player.Closed || player.LeavingArea || !CanViewRun(player, open, visiting: true)
            || (open.Entrance ?? open.ReturnTo) is not { } entrance
            || entrance.Area != player.Layout.Hash || entrance.Instance != player.InstanceNumber) return;

        bool expired = await AreaInstances.Gone(player, open.Area.Hash16, open.Instance);

        if (stopping.IsCancellationRequested || player.Closed || player.LeavingArea
            || !CanViewRun(player, open, visiting: true)
            || player.Layout.Hash != entrance.Area || player.InstanceNumber != entrance.Instance
            || MapDevice.OpenOf(open.Owner) is not { PortalsLeft: > 0 } current || current.Run != open.Run
            || (current.Entrance ?? current.ReturnTo) != entrance) return;

        if (expired && current.Instance == open.Instance)
            await ExpireMapRun(player, current, notify: false);
        else
            await SpawnMapPortals(player, current, firstAfterMs: MapPortalEntryMs, standing: true, stopping: stopping);
    }

    static Task ExpireMapRun(Player player, MapDevice.OpenMap run, bool notify)
    {
        // A refused transfer alone does not prove that the instance's scroll portals have expired.
        foreach (var entry in MapTownPortals)
            if (entry.Value.Area == run.Area.Hash16 && entry.Value.Instance == run.Instance)
                MapTownPortals.TryRemove(entry);
        return EndMapRun(player, run, MapInstanceGone, notify);
    }

    // A run that can no longer be entered ends: the map closes, the portals left go from every visitor, and the player
    // who clicked is told why, instead of dead portals that do nothing when clicked staying until the next Activate
    // (live 2026-11-18: a failed transfer removed the run while the client kept its three portals).
    internal static async Task EndMapRun(Player player, MapDevice.OpenMap run, string why, bool notify = true)
    {
        MapDevice.Close(run.Owner, run.Run);
        await NotifyReplaced(player, [run]);
        Console.WriteLine($"[gateway] {player.Connection.Remote} map run {run.Run} of {run.Area.Id} ends: {why}");
        // The observer may be a guest. Include every view of this run, even during a transfer that may be refused.
        foreach (var visitor in InGame.Keys.Where(c => c.MapPortalRun?.Run == run.Run).Prepend(player).Distinct())
        {
            if (visitor.Closed) continue;
            try
            {
                await PortalsRules.RemoveMapPortals(visitor, run);
                if (notify && visitor == player) await Send(visitor, InstanceChat.ChatLine(why), $"0x0017 chat line \"{why}\"");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { } // Another visitor disconnected.
        }
    }

    // The character's open town portal (OpenPortals) on entering an area: in the area it stands in (the same instance), the
    // portal again at its cell; in the town or hideout it leads to, a portal back (in a town on its portal spot), which brings the player
    // to that cell (SpotArrivals).
    internal static async Task SpawnTownPortals(Player player)
    {
        string self = CharacterName(player);
        // A map's own portal stands again in its instance; it has no portal back beside the hideout's device.
        if (MapTownPortals.TryGetValue(self, out var inMap) && inMap.Area == player.Layout.Hash
            && inMap.Instance == player.InstanceNumber)
        {
            await OpenTownPortal(player, inMap.X, inMap.Y, "town portal again", replace: false);
        }
        else if (OpenPortals.TryGetValue(self, out var open))
        {
            if (open.Area == player.Layout.Hash && open.Instance == player.InstanceNumber)
            {
                await OpenTownPortal(player, open.X, open.Y, "town portal again", replace: false);
            }
            else if (open.LeadsTo == player.Layout.Hash && !await ExpireTownPortal(player, open) && !player.Closed && !player.LeavingArea
                && OpenPortals.TryGetValue(self, out var current) && current == open)
            {
                var (x, y) = TownPortalPosition(player);
                uint id = player.TakeObjectId();
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    await global::Game.ListStandingPortal(player, id, open.Area, "the portal back", variation: open.Variation);
                    if (!await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                        new MapPortalObject(x, y, -1, MapPortalType, Open: 1).Blob()), $"0x02bb create the portal back 0x{id:x} at ({x}, {y}) to 0x{open.Area:x4}",
                        wake: true, awaitBirth: false)) return;
                }
                finally { Program.ViewOf.Value = previousView; }
                player.BackPortal = (id, x, y);
                global::Game.ListPortal(player, id, open.Area, "the portal back", global::Game.MapPortalEntryMs,
                    global::Game.MapPortalRelistMs, variation: open.Variation);
                // The portal back is shared only with non-SSF party members in this town.
                if (!player.Character.Ssf && player.Instance is { } town)
                    foreach (var other in GameEvents.ResolvePartyMembers(player))
                    {
                        if (ReferenceEquals(other, player) || other.Character.Ssf
                            || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                            || !ReferenceEquals(other.Instance, town) || other.Layout.Hash != player.Layout.Hash) continue;
                        try { await ShowPeerPortal(other, self, open, toHideout: false, replace: true, backAt: (x, y)); }
                        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
                    }
            }
        }
        foreach (var peer in PeerOpenPortalsInArea(player.Layout.Hash, player.InstanceNumber, self))
            await ShowPeerPortal(player, peer.Owner, peer.Portal, peer.ToHideout, replace: false);
        // Party members' open town portals leading to this town stand here (whether or not the owner has entered town).
        if (!player.Character.Ssf && WaypointCatalog.Areas.IsTown(player.Layout.Hash))
            foreach (var other in GameEvents.ResolvePartyMembers(player))
            {
                if (ReferenceEquals(other, player) || other.Character.Ssf || other.Closed) continue;
                string ownerName = CharacterName(other);
                if (!OpenPortals.TryGetValue(ownerName, out var theirs) || theirs.LeadsTo != player.Layout.Hash) continue;
                if (await ExpireTownPortal(player, ownerName, theirs)) continue;
                if (player.Closed || player.LeavingArea) return;
                if (!OpenPortals.TryGetValue(ownerName, out var current) || current != theirs) continue;
                var backAt = ReferenceEquals(other.Instance, player.Instance) && other.BackPortal is { } back
                    ? (back.X, back.Y)
                    : TownPortalPosition(player, besideOwn: true);
                try { await ShowPeerPortal(player, ownerName, theirs, toHideout: false, replace: false, backAt: backAt); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
    }

    // The player's spawn follows its latest entrance or waypoint arrival; the standing portal does not.
    // Without portal spots (a hideout) the portal stands beside the anchor.
    // besideOwn: a party member's portal shown to this player, kept off the player's own portal spot.
    internal static (int X, int Y) TownPortalPosition(Player player, bool besideOwn = false) =>
        TownPortalSpot(player, besideOwn) ?? player.Layout.Near((player.Layout.Anchor.X + 4, player.Layout.Anchor.Y));

    // A town's rooms mark its portal spots (TownPortal lines in the .arm). Retail (capture-20261209-141649) creates a
    // player coming through a town portal on the first spot in all ten captured towns; Oriath (2_11_town) is ESTIMATED
    // the same. A player who came through their portal stands on its spot. Otherwise the first spot no party member in
    // this instance holds (their portal back, or the spot they arrived on before it opens). ESTIMATED: no party capture;
    // a stranger's spot never counts (retail put the player on a cell another, non-party player stood on).
    internal static (int X, int Y)? TownPortalSpot(Player player, bool besideOwn = false)
    {
        var spots = player.Layout.Level?.RoomObjects.Where(o => o.Type == TownPortalSpotType).ToList();
        if (spots is not { Count: > 0 }) return null;
        // The cell itself even where the walk map says unwalkable: retail creates the player on Overseer's Tower's
        // (363, 275), which ours marks unwalkable.
        var spot = spots.Select(s => (s.X, s.Y)).ToList();
        // Before the portal back opens, the spot arrived on while the portal is still open to this town.
        (int X, int Y)? Held(Player p) => p.BackPortal is { } back ? (back.X, back.Y)
            : p.ArriveAt is { } at && spot.Contains(at) && OpenPortals.TryGetValue(CharacterName(p), out var open)
                && open.LeadsTo == p.Layout.Hash ? at : null;
        if (!besideOwn && Held(player) is { } own) return own;
        var taken = (player.Character.Ssf ? [] : GameEvents.ResolvePartyMembers(player))
            .Where(p => !ReferenceEquals(p, player) && !p.Character.Ssf && ReferenceEquals(p.Instance, player.Instance))
            .Concat(besideOwn ? [player] : [])
            .Select(Held).OfType<(int X, int Y)>().ToHashSet();
        return spot.FirstOrDefault(s => !taken.Contains(s), spot[0]);
    }
    const string TownPortalSpotType = "Metadata/MiscellaneousObjects/TownPortal";

    // A Portal Scroll used (C→S 0x58) outside towns and hideouts: one scroll is spent and a portal opens where the player
    // stands, replacing the one there was (the scroll's earlier one, or a map's own portal back). From a map it leads to the
    // hideout (the player came through its map device), anywhere else to the character's last town. In a town or a hideout
    // nothing happens and nothing is spent.
    internal static async Task UsePortalScroll(Player player, byte row, InventoryItem item,
        ItemCatalog.BaseType type)
    {
        // A dead player uses nothing: the scroll must not be spent on a portal that opens at the corpse (the death screen
        // owns the client; a 0x58 that arrives meanwhile is dropped, not queued).
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (!PortalAllowed(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0058 use {type.Name}: in a town or hideout, or {player.Layout.Id} forbids portals: nothing happens");
            return;
        }
        var items = ItemsOf(player);
        if (items.ConsumeOne(row, item.Id) is not { } taken) return;
        uint inventoryId = PlayerInventories.InventoryId(row);
        await Send(player, InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [item.Id], taken.Left is { } left ? [left] : []),
            $"0x00bf inventory {inventoryId}: {type.Name} used" + (taken.Left is { } now ? $", {now.Item.StackSize} left" : ", stack empty"));
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id),
            $"0x0263 {type.Name} used");
        var (px, py) = player.Walk.Position(AreaTime(player));
        await OpenTownPortal(player, px, py, type.Name);
    }

    // Whether a town portal can open here: not in a town, hideout, or non-combat safe foyer, not in Sanctum/Heist
    // areas, not where the area's own mods or a module forbid portals, and not inside a Labyrinth run.
    internal static bool PortalAllowed(Player player) =>
        !WaypointCatalog.Areas.IsTown(player.Layout.Hash) && HideoutCatalog.Hideouts.All(h => h.AreaHash16 != player.Layout.Hash)
        && !global::Game.IsNonCombatHub(player)
        && !player.Layout.Id.StartsWith("Sanctum", StringComparison.OrdinalIgnoreCase)
        && !player.Layout.Id.StartsWith("Heist", StringComparison.OrdinalIgnoreCase)
        && !AreaMods.DisablesPortals(player.Layout.Id) && LabyrinthDay.DifficultyOf(player.Layout.Id) is null
        && !GameEvents.IsPortalBlocked(player);

    // A town portal (Portal Scroll, the Portal skill) beside (px, py): from a map to the hideout, anywhere else to the
    // area's parent town (or the character's last town). It replaces the one there was, and the town gets a portal back
    // to it (OpenPortals, SpawnTownPortals), which brings the player back to this cell of this instance.
    internal static async Task OpenTownPortal(Player player, int px, int py, string why,
        bool replace = true)
    {
        ushort here = player.Layout.Hash;
        var home = HomeHideout(player);
        var mapOrigin = MapReturnOrigin(player);
        bool toHideout = mapOrigin is not null || MapDevices.IsMapArea(here) && home is not null;
        ushort town = WaypointCatalog.Areas.ParentTown(here)
            ?? (player.Character.LastTown != 0 ? player.Character.LastTown : AreaLayouts.LioneyesWatch);
        // Beside the player, so the click that opens it is not on the player (a reopened portal stands where it stood).
        var (x, y) = !replace || player.Layout.Walkable is not { } walkable || !walkable(px + 3, py) ? (px, py) : (px + 3, py);
        uint id = player.TakeObjectId();
        ushort variation = global::Game.PortalVariation(player, id);
        ushort leadsTo = toHideout ? mapOrigin?.Area ?? home!.AreaHash16 : town;
        string? destinationOwner = ReturnOwner(player, mapOrigin);
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            // One portal per player: the old one closes (0x8f with area 0) and goes after its close VFX plays.
            if (player.ReturnPortal is { } old)
            {
                await Send(player, InstanceMapDevice.Portals(0, [new(old.Id, 0)]), null);
                global::Game.RemoveAfterDelay(player, old.Id, 0.5, $"0x{InstanceProtocol.RemoveObjectId:x4} remove the old portal 0x{old.Id:x}");
                player.ReturnPortal = null;
                player.ReturnPortalTo = 0;
            }
            // Standing again on entry (not replace): listed before its create, so it shows idle rather than opening.
            if (!replace) await global::Game.ListStandingPortal(player, id, leadsTo, "the town portal", destinationOwner, variation);
            if (!await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                new MapPortalObject(x, y, -1, MapPortalType, Open: 1).Blob()), $"0x02bb create the Portal Scroll's portal 0x{id:x} at ({x}, {y})",
                wake: true, awaitBirth: false)) return;
        }
        finally { Program.ViewOf.Value = previousView; }
        player.ReturnPortal = (id, x, y);
        player.ReturnPortalTo = toHideout ? (ushort)0 : town;
        string owner = CharacterName(player);
        // Remove the owner's stale peer portal from viewers still in the previous (area, instance) and destination town
        // before replacing it.
        IReadOnlyList<Player> partyMembers = replace && !toHideout && !player.Character.Ssf
            ? GameEvents.ResolvePartyMembers(player)
            : [];
        if (replace)
        {
            List<(ushort Area, ulong Instance)> staleAreas = [];
            HashSet<ushort> staleTowns = [];
            void CollectPrevious(OpenPortal? prev, bool isTownPortal)
            {
                if (prev is not { } p) return;
                if ((p.Area != here || p.Instance != player.InstanceNumber) && !staleAreas.Contains((p.Area, p.Instance)))
                    staleAreas.Add((p.Area, p.Instance));
                if (isTownPortal && p.LeadsTo != 0)
                    staleTowns.Add(p.LeadsTo);
            }
            if (MapTownPortals.TryGetValue(owner, out var prevMap)) CollectPrevious(prevMap, isTownPortal: false);
            if (OpenPortals.TryGetValue(owner, out var prevOpen)) CollectPrevious(prevOpen, isTownPortal: true);
            foreach (var (oldArea, oldInstance) in staleAreas)
                foreach (var other in InGame.Keys)
                {
                    if (ReferenceEquals(other, player) || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                        || other.Layout.Hash != oldArea || other.InstanceNumber != oldInstance) continue;
                    try { await RemovePeerPortal(other, owner); }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
                }
            foreach (ushort oldTown in staleTowns)
                foreach (var other in InGame.Keys)
                {
                    if (ReferenceEquals(other, player) || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                        || other.Layout.Hash != oldTown) continue;
                    // Party members standing in the new destination town will have their peer portal replaced below.
                    if (!toHideout && oldTown == leadsTo && !other.Character.Ssf
                        && partyMembers.Any(m => ReferenceEquals(m, other))) continue;
                    try { await RemovePeerPortal(other, owner); }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
                }
        }
        // Map return portals never create an extra entrance beside the device: re-entry spends its shared six portals, and
        // arrives at this portal (MapEntrySpot).
        var portal = new OpenPortal(here, player.InstanceNumber, x, y, leadsTo, variation);
        if (toHideout) { OpenPortals.TryRemove(owner, out _); MapTownPortals[owner] = portal; }
        else { MapTownPortals.TryRemove(owner, out _); OpenPortals[owner] = portal; }
        Console.WriteLine($"[gateway] {player.Connection.Remote} {why}: town portal at ({x}, {y}) of 0x{here:x4} instance {player.InstanceNumber} → 0x{leadsTo:x4}");
        // 0x8f only reaches a portal the client has finished creating (Game.ListPortal). On area entry (!replace),
        // wait MapPortalEntryMs so slower town/area loads build the portal entity before 0x8f arrives.
        global::Game.ListPortal(player, id, leadsTo,
            $"the Portal Scroll's portal, to {(toHideout ? "the hideout" : "the last town")}",
            replace ? global::Game.PortalScrollListMs : global::Game.MapPortalEntryMs,
            replace ? global::Game.PortalScrollRelistMs : global::Game.MapPortalRelistMs,
            destinationOwner, variation);
        if (replace && player.Instance is { } instance)
        {
            foreach (var other in instance.Presence.PlayersExcept(player.Id))
            {
                if (other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                    || !ReferenceEquals(other.Instance, instance)
                    || other.Layout.Hash != here || other.InstanceNumber != player.InstanceNumber) continue;
                try { await ShowPeerPortal(other, owner, portal, toHideout, replace: true); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
        // Notify same-party members currently standing in the destination town so they see the portal immediately.
        if (replace && !toHideout && !player.Character.Ssf)
        {
            foreach (var other in partyMembers)
            {
                if (ReferenceEquals(other, player) || other.Character.Ssf
                    || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                    || other.Layout.Hash != leadsTo) continue;
                try { await ShowPeerPortal(other, owner, portal, toHideout: false, replace: true, backAt: TownPortalPosition(other)); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
    }

    static List<(string Owner, OpenPortal Portal, bool ToHideout)> PeerOpenPortalsInArea(ushort area, ulong instance, string exclude)
    {
        if (instance == 0) return [];
        var list = new List<(string Owner, OpenPortal Portal, bool ToHideout)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { exclude };
        foreach (var kv in MapTownPortals)
            if (kv.Value.Area == area && kv.Value.Instance == instance && seen.Add(kv.Key))
                list.Add((kv.Key, kv.Value, true));
        foreach (var kv in OpenPortals)
            if (kv.Value.Area == area && kv.Value.Instance == instance && seen.Add(kv.Key))
                list.Add((kv.Key, kv.Value, false));
        return list;
    }

    // The character is at rest (logged out, or gone from the game for good): its portals go with it. An entry that stayed
    // would keep a portal standing in a live instance for an offline character, which anyone there could click (and be
    // sent to that character's town), would let the character re-enter the area through it for as long as the process
    // runs, and in a map instance would keep suppressing the map's own portal back.
    internal static async Task ForgetPortals(Player player)
    {
        string owner = CharacterName(player);
        var stale = new List<(ushort Area, ulong Instance)>();
        ushort staleTown = 0;
        if (OpenPortals.TryRemove(owner, out var open))
        {
            stale.Add((open.Area, open.Instance));
            staleTown = open.LeadsTo;
        }
        if (MapTownPortals.TryRemove(owner, out var map)) stale.Add((map.Area, map.Instance));
        foreach (var (area, instance) in stale)
            foreach (var other in InGame.Keys)
            {
                if (ReferenceEquals(other, player) || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                    || other.Layout.Hash != area || other.InstanceNumber != instance) continue;
                try { await RemovePeerPortal(other, owner); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        if (staleTown != 0)
            foreach (var other in InGame.Keys)
            {
                if (ReferenceEquals(other, player) || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                    || other.Layout.Hash != staleTown) continue;
                try { await RemovePeerPortal(other, owner); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        if (stale.Count > 0)
            Console.WriteLine($"[gateway] {owner}: at rest; {stale.Count} portal entr{(stale.Count == 1 ? "y" : "ies")} dropped");
    }

    static async Task RemovePeerPortal(Player viewer, string owner)
    {
        if (viewer.Closed || viewer.LeavingArea) return;
        uint? staleId = null;
        lock (viewer.PeerPortals)
        {
            foreach (var kv in viewer.PeerPortals)
            {
                if (!string.Equals(kv.Value.Owner, owner, StringComparison.OrdinalIgnoreCase)) continue;
                staleId = kv.Key;
                viewer.PeerPortals.Remove(kv.Key);
                viewer.PeerBackPortals.Remove(kv.Key);
                break;
            }
        }
        if (staleId is not uint stale) return;
        await ClosePortalObject(viewer, stale);
    }

    // The client closes a portal (0x8f with area 0) and its object goes after the close VFX has played.
    static async Task ClosePortalObject(Player viewer, uint id)
    {
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = viewer;
        try
        {
            await Send(viewer, InstanceMapDevice.Portals(0, [new(id, 0)]), null);
            global::Game.RemoveAfterDelay(viewer, id, 0.5, $"0x{InstanceProtocol.RemoveObjectId:x4} remove old portal 0x{id:x}");
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // A campaign town portal is used up when its owner returns through it from town: the owner's entry goes,
    // so neither the area it stood in nor the town it led to shows it any more. Called once the transfer was accepted.
    internal static void ConsumeTownPortal(string owner, OpenPortal portal)
    {
        if (!OpenPortals.TryRemove(new KeyValuePair<string, OpenPortal>(owner, portal))) return;
        Console.WriteLine($"[gateway] {owner}: the town portal of 0x{portal.Area:x4} instance {portal.Instance} is used up");
        _ = CloseShownTownPortal(owner, portal);
    }

    static async Task CloseShownTownPortal(string owner, OpenPortal portal)
    {
        foreach (var other in InGame.Keys)
        {
            if (other.Closed || !other.Connection.PlayerSent) continue;
            if (!string.Equals(CharacterName(other), owner, StringComparison.OrdinalIgnoreCase))
            {
                if (other.LeavingArea) continue;
                try { await RemovePeerPortal(other, owner); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
                continue;
            }
            // The owner who took it is on its way out: only its bookkeeping is cleared, nothing is sent to a connection
            // that is leaving. An owner who stayed loses the object.
            if (other.Layout.Hash == portal.Area && other.InstanceNumber == portal.Instance && other.ReturnPortal is { } own)
            {
                other.ReturnPortal = null;
                other.ReturnPortalTo = 0;
                if (other.LeavingArea) continue;
                try { await ClosePortalObject(other, own.Id); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
            else if (other.Layout.Hash == portal.LeadsTo && other.BackPortal is { } back)
            {
                other.BackPortal = null;
                if (other.LeavingArea) continue;
                try { await ClosePortalObject(other, back.Id); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
    }

    // A party member takes the portal back that stands in the town the owner's portal leads to: into the area instance it
    // was opened in, at its cell. Only the owner taking their own BackPortal consumes a campaign town portal.
    internal static async Task UsePeerBackPortal(Player player, InstanceTransfer.UseSkillOnObject use,
        (string Owner, int X, int Y, ushort ReturnToTown, ushort BackArea, ulong BackInstance) clicked, double requestedAt)
    {
        if (player.Character.Ssf) return;
        if (!GameEvents.ResolvePartyMembers(player).Any(m => !m.Character.Ssf
            && string.Equals(CharacterName(m), clicked.Owner, StringComparison.OrdinalIgnoreCase)))
        {
            await RemovePeerPortal(player, clicked.Owner);
            return;
        }
        if (!TryBeginObjectWalk(player, requestedAt, clicked.X, clicked.Y, AreaTransitionObjectSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 {clicked.Owner}'s portal back 0x{use.TargetId:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        if (!PlayerWalk.InWalkUpRange(stop, (clicked.X, clicked.Y), AreaTransitionObjectSize))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {clicked.Owner}'s portal back 0x{use.TargetId:x} out of reach from ({stop.X}, {stop.Y})");
            return;
        }
        if (!OpenPortals.TryGetValue(clicked.Owner, out var portal)
            || portal.Area != clicked.BackArea || portal.Instance != clicked.BackInstance) return;   // taken, or replaced
        if (await ExpireTownPortal(player, clicked.Owner, portal))
        {
            if (!player.Closed && !player.LeavingArea) await RemovePeerPortal(player, clicked.Owner);
            return;                                                                                   // its instance is gone
        }
        if (player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)) return;
        if (!OpenPortals.TryGetValue(clicked.Owner, out var current) || current != portal) return;     // owner consumed or replaced it
        await ChangeArea(player, new PendingTransfer(portal.Area, portal.Instance, false, ArriveAt: (portal.X, portal.Y))
        {
            TransitionType = InstanceTransfer.TransitionTownPortal,
        }, $"back through {clicked.Owner}'s town portal");
    }

    // <paramref name="backAt"/>: the portal back in the town <paramref name="portal"/> leads to, standing at the owner's cell
    // there and leading into the area instance it was opened in. Without it, the portal where it stands in its own area.
    static async Task ShowPeerPortal(Player viewer, string owner, OpenPortal portal, bool toHideout, bool replace,
        (int X, int Y)? backAt = null)
    {
        if (viewer.Closed || viewer.LeavingArea) return;
        bool back = backAt is not null;
        var (px, py) = backAt ?? (portal.X, portal.Y);
        ushort leadsTo = back ? portal.Area : portal.LeadsTo;
        uint id;
        uint? oldId = null;
        var entry = (owner, px, py, back || toHideout ? (ushort)0 : portal.LeadsTo);
        lock (viewer.PeerPortals)
        {
            foreach (var kv in viewer.PeerPortals)
            {
                if (!string.Equals(kv.Value.Owner, owner, StringComparison.OrdinalIgnoreCase)) continue;
                if (!replace) return;
                oldId = kv.Key;
                viewer.PeerPortals.Remove(kv.Key);
                viewer.PeerBackPortals.Remove(kv.Key);
                break;
            }
            id = viewer.TakeObjectId();
            viewer.PeerPortals[id] = entry;
            if (back) viewer.PeerBackPortals[id] = (portal.Area, portal.Instance);
        }
        string destinationOwner = !back && toHideout && MapReturnOrigin(viewer) is { } source && source.Area == leadsTo
            ? ReturnOwner(viewer, source) ?? owner : owner;
        ushort variation = global::Game.PortalVariationForOwner(viewer, owner, id);
        bool created = false;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = viewer;
        try
        {
            if (oldId is uint stale) await ClosePortalObject(viewer, stale);
            if (!replace)
                await global::Game.ListStandingPortal(viewer, id, leadsTo, back ? $"{owner}'s portal back" : $"{owner}'s town portal", destinationOwner, variation);
            if (!await global::Game.SendWorldCreate(viewer, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                new MapPortalObject(px, py, -1, MapPortalType, Open: 1).Blob()),
                $"0x02bb create {owner}'s portal 0x{id:x} at ({px}, {py})", wake: true, awaitBirth: false)) return;
            created = true;
        }
        finally
        {
            Program.ViewOf.Value = previousView;
            if (!created)
                lock (viewer.PeerPortals)
                {
                    viewer.PeerPortals.Remove(id);
                    viewer.PeerBackPortals.Remove(id);
                }
        }
        global::Game.ListPortal(viewer, id, leadsTo,
            back ? $"{owner}'s portal back, to the area it was opened in"
                : $"{owner}'s portal, to {(toHideout ? "the hideout" : "the last town")}",
            replace ? global::Game.PortalScrollListMs : global::Game.MapPortalEntryMs,
            replace ? global::Game.PortalScrollRelistMs : global::Game.MapPortalRelistMs,
            destinationOwner, variation);
    }
    // C→S 0x00e7: an Atlas map node picked in the hideout map device (u16 WorldAreas HASH16, u8). The layout becomes
    // what the next generic map key opens; non-layout nodes (e.g. Atlas Anomalies) are remembered in module data.
    internal static async Task SelectAtlasMap(Player player, (ushort Area, byte Mode) picked)
    {
        string? character = CharacterName(player);
        var layout = MapDevices.Atlas?.ByHash16(picked.Area);
        if (layout is not null && character is not null)
        {
            MapDevices.Atlas!.Select(character, layout);
            global::Game.SetSelectedAtlasLayout(player, layout.Id);
            CharacterSaves.SetAtlasLayout(character, layout.Id);
            PersonalStashOf(player).ChangeModuleData("atlas.selectedTarget", _ => "");
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e7 Atlas node 0x{picked.Area:x4} selected: {layout.Name} ({layout.Id}), mode 0x{picked.Mode:x2}");
        }
        else if (picked.Area != 0 && character is not null)
        {
            PersonalStashOf(player).ChangeModuleData("atlas.selectedTarget", _ => picked.Area.ToString());
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e7 Atlas special target 0x{picked.Area:x4} selected, mode 0x{picked.Mode:x2}");
        }
        else Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e7 Atlas node 0x{picked.Area:x4} (mode 0x{picked.Mode:x2}) is not a known layout");
    }
}

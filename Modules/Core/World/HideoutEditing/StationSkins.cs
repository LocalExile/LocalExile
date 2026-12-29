using GameServer.Core.Protocol.Instance;
using static Program;

static partial class HideoutEditingFeature
{
    // Only successfully spawned decorations can replace a station. A stale save or unsupported type must
    // leave the default usable. Several skins may coexist, and each player may click a different one.
    static async Task SyncStations(Player player, bool entering = false)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        var skins = new Dictionary<string, (uint Id, (int X, int Y) At)>();
        lock (player.HideoutDoodads)
            foreach (var (id, d) in player.HideoutDoodads)
                if (global::Game.HideoutStationSkin(d.Type) is { } key)
                    skins.TryAdd(key, (id, (d.X, d.Y)));

        Player[] viewers = entering ? [player] : [.. AreaPlayers(player)];
        foreach (var key in new[] { "stash", "guild-stash", "bench" })
        {
            uint old = Station(player, key).Id;
            var target = skins.GetValueOrDefault(key);
            if (target.Id != 0)
            {
                if (key == "bench" && (!LeagueFor(player).Rules.CraftingBench
                    || !LeagueFor(player).Modules.Contains("Bench"))) continue;
                if (key != "bench" && Environment.GetEnvironmentVariable("Game_STASH") == "0") continue;
                // A shared create/removal belongs to the area exactly once. Only editor and UI state are per viewer.
                bool wasSkin;
                lock (player.HideoutDoodads)
                    wasSkin = player.HideoutDoodads.TryGetValue(old, out var oldDoodad)
                        && global::Game.HideoutStationSkin(oldDoodad.Type) is not null;
                if (!entering && old != 0 && !wasSkin && player.Area.Objects.Has(old))
                {
                    await ForgetDecoration(player, old);
                    await global::Game.SendWorldRemoval(player, old, $"hide default {key} behind skin");
                }
            }
            else
            {
                if (entering || old == 0 || player.HideoutEditor.TryGet(old, out _) || player.Area.Objects.Has(old))
                    continue;
                await RestoreStation(player, key);
                target = Station(player, key);
                if (target.Id == old) target = default;
            }
            if (!entering)
            {
                if (key == "stash") global::Game.SetAreaStash(player, target.Id, target.At);
                else if (key == "guild-stash") global::Game.SetAreaGuildStash(player, target.Id, target.At);
                else global::Game.SetAreaBench(player, target.Id, target.At);
            }
            foreach (var member in viewers)
            {
                uint selected = Station(member, key).Id;
                if (selected != 0 && member.HideoutEditor.TryGet(selected, out var live)
                    && live.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)) continue;
                BindStation(member, key, target.Id, target.At);
            }
        }
        var harvestHidden = HarvestHiddenOf(player);
        if (skins.ContainsKey("harvest"))
        {
            if (!entering && DefaultHarvestObject(player) is uint defaultHarvest and not 0)
            {
                bool wasSkin;
                lock (player.HideoutDoodads)
                    wasSkin = player.HideoutDoodads.TryGetValue(defaultHarvest, out var oldDoodad)
                        && global::Game.HideoutStationSkin(oldDoodad.Type) is not null;
                if (!wasSkin && player.Area.Objects.Has(defaultHarvest))
                {
                    await ForgetDecoration(player, defaultHarvest);
                    await global::Game.SendWorldRemoval(player, defaultHarvest, "hide default harvest behind skin");
                    lock (harvestHidden) harvestHidden[0] = true;
                }
            }
        }
        else if (!entering)
        {
            bool shouldRestore;
            lock (harvestHidden)
            {
                shouldRestore = harvestHidden[0];
                harvestHidden[0] = false;
            }
            if (shouldRestore && DefaultHarvestObject(player) == 0)
                await RestoreStation(player, "harvest");
        }
        foreach (var member in viewers)
            await SyncWaypoint(member, skins.ContainsKey("waypoint"), entering);
    }

    static bool[] HarvestHiddenOf(Player player) =>
        player.Area.Store<bool[]>("hideout.harvest.hidden").GetOrAdd(default, static _ => new bool[1]);

    static uint DefaultHarvestObject(Player player)
    {
        foreach (var (id, entry) in player.HideoutEditor.All())
            if (entry.Key == "harvest")
                return id;
        return 0;
    }

    static (uint Id, (int X, int Y) At) Station(Player player, string key) => key switch
    {
        "stash" => (player.StashObject, player.StashAt),
        "guild-stash" => (player.GuildStashObject, player.GuildStashAt),
        _ => (player.CraftingBenchObject, player.CraftingBenchAt)
    };

    static void BindStation(Player player, string key, uint id, (int X, int Y) at)
    {
        if (key == "stash") (player.StashObject, player.StashAt) = (id, at);
        else if (key == "guild-stash") (player.GuildStashObject, player.GuildStashAt) = (id, at);
        else (player.CraftingBenchObject, player.CraftingBenchAt) = (id, at);
    }

    static async Task ForgetDecoration(Player player, uint id)
    {
        global::Game.ForgetStationaryCollision(player, id);
        List<Player>? benches = null;
        foreach (var member in AreaPlayers(player))
        {
            member.HideoutEditor.Unregister(id);
            member.RemoveBlocker(id);
            if (id == member.StashObject) member.StashOpen = false;
            if (id == member.GuildStashObject) member.GuildStashOpen = false;
            if (id == member.CraftingBenchObject)
                (benches ??= []).Add(member);
            member.SetHideoutDoodad(id, null);
        }
        if (benches is not null)
            foreach (var viewer in benches)
            {
                long closeGen = await global::Game.CloseBenchStateOnSendGate(viewer);
                if (viewer.Closed || viewer.LeavingArea) continue;
                try
                {
                    await RefreshBenchBalance(viewer, clear: true,
                        still: () => global::Game.NoBenchOpenSince(viewer, closeGen));
                }
                catch (Exception ex) when (IsDisconnectError(ex)) { }
            }
    }

    static async Task RestoreStation(Player player, string key)
    {
        player.Furniture = null;
        if (global::Game.HideoutFurniture(player) is not { } scene) return;
        player.CurrentHideoutScene = scene;
        if (key == "bench") await global::Game.SpawnHideoutBench(player);
        else if (key == "stash")
            await global::Game.SpawnStash(player, scene.Stash.X, scene.Stash.Y, scene.Stash.Rotation, false, true);
        else if (key == "harvest")
        {
            bool unlocked;
            lock (player.Character.LeagueQuestFlags)
                unlocked = player.Character.LeagueQuestFlags.Contains(Quests.League.HarvestOshabiIntroduced);
            if (unlocked && LeagueFor(player).Modules.Contains("Harvest"))
                await WorldOf(PlayerOf(player)).SpawnHideoutStation(
                    HideoutSlot.Large, "Metadata/MiscellaneousObjects/Harvest/CraftingSilo_Hideout",
                    "harvest", "Horticrafting Station");
        }
        else if (!player.Character.Ssf && GameEvents.ResolveGuildStorageKey(player) is not null)
        {
            float rotation = global::Game.SavedHideoutPlacements(player)?.GetValueOrDefault(key)?.Rotation
                ?? scene.Stash.Rotation;
            await global::Game.SpawnStash(player, scene.Guild.X, scene.Guild.Y, rotation, true, true);
        }
    }

    // The fixed waypoint is part of each client's entry messages, never a shared area spawn.
    static async Task SyncWaypoint(Player player, bool skinned, bool entering)
    {
        const uint id = WaypointCatalog.ObjectId;
        if (player.Closed || player.LeavingArea || player.Layout.Waypoint is not { } waypoint) return;
        var previous = ViewOf.Value;
        ViewOf.Value = player;
        try
        {
            if (skinned)
            {
                if (player.HideoutEditor.Unregister(id) is null) return;
                player.RemoveBlocker(id);
                await global::Game.SendWorldRemoval(player, id, "hide default waypoint behind skin");
            }
            else if (!entering && !player.HideoutEditor.TryGet(id, out _))
            {
                if (HideoutCatalog.ByArea(player.Layout.Hash) is { } h && HideoutCatalog.Waypoint(h) is { } template)
                    waypoint = template;
                if (global::Game.SavedHideoutPlacements(player)?.GetValueOrDefault("waypoint") is { } pos)
                    waypoint = waypoint with { GridX = pos.X, GridY = pos.Y, Rotation = pos.Rotation };
                waypoint = global::Game.ApplyHideoutWaypointAppearance(player, waypoint);
                player.MoveWaypoint(waypoint);
                if (await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(WaypointObject.MetadataPath), waypoint.Blob()),
                    "restore hideout waypoint", wake: true))
                    player.HideoutEditor.Register(id, "waypoint", waypoint.GridX, waypoint.GridY,
                        waypoint.Rotation, -1);
            }
        }
        catch (Exception ex) when (IsDisconnectError(ex)) { }
        finally { ViewOf.Value = previous; }
    }

    internal static async Task<bool> UseStationSkin(Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        uint id = use.TargetId;
        if (id == WaypointCatalog.ObjectId) return !player.HideoutEditor.TryGet(id, out _);
        HideoutCatalog.Doodad? d;
        lock (player.HideoutDoodads) d = player.HideoutDoodads.GetValueOrDefault(id);
        if (d is null || global::Game.HideoutStationSkin(d.Type) is not { } key
            || key is "bench" or "harvest") return false;
        if (key == "waypoint")
        {
            if (player.Layout.Waypoint is { } wp)
                await global::Game.UseWaypoint(player, use, wp with { GridX = d.X, GridY = d.Y }, at);
        }
        else
        {
            if (Station(player, key).Id == 0) return true;
            if (Station(player, key).Id != id)
            {
                if (key == "stash") player.StashOpen = false;
                else player.GuildStashOpen = false;
                BindStation(player, key, id, (d.X, d.Y));
            }
            if (key == "stash") await global::Game.OpenStash(player, use, at);
            else await global::Game.OpenGuildStash(player, use, at);
        }
        return true;
    }
}

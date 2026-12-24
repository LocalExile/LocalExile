using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    sealed record DelveHubRegion(int X0, int Y0, int X1, int Y1)
    {
        public bool Contains(int x, int y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;
    }

    static readonly ConditionalWeakTable<AreaLayout, DelveHubRegion> DelveHubRegions = new();

    static DelveHubRegion DelveHubRegionOf(AreaLayout layout)
    {
        if (layout.Waypoint is not { } wp)
        {
            foreach (var (_, transition) in layout.AreaTransitions)
                if (transition.Model?.Contains("foothills_DelveEntrance01", StringComparison.OrdinalIgnoreCase) == true)
                    return new(transition.GridX - 700, transition.GridY - 700, transition.GridX + 700, transition.GridY + 700);
            return new(0, 0, -1, -1);
        }
        return DelveHubRegions.GetValue(layout, _ => ComputeDelveHubRegion(layout, wp.GridX, wp.GridY));
    }

    static DelveHubRegion ComputeDelveHubRegion(AreaLayout layout, int waypointX, int waypointY)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        if (layout.Level is { } level)
            foreach (var room in level.Rooms)
            {
                var (w, h) = Orientation.Size(room.Code, room.Width, room.Height);
                if (waypointX < room.X || waypointX >= room.X + w || waypointY < room.Y || waypointY >= room.Y + h) continue;
                minX = Math.Min(minX, room.X); minY = Math.Min(minY, room.Y);
                maxX = Math.Max(maxX, room.X + w); maxY = Math.Max(maxY, room.Y + h);
            }
        if (minX == int.MaxValue)
        {
            minX = waypointX - 700; minY = waypointY - 700;
            maxX = waypointX + 700; maxY = waypointY + 700;
        }
        const int margin = 64;
        return new(minX - margin, minY - margin, maxX + margin, maxY + margin);
    }

    /// <summary>Whether the player is in Delve_Main's embedded Hub sub-area rather than the mine proper.
    /// The Hub room is the placed room around the attached waypoint; Delve_Hub remains handled as its own area.</summary>
    static bool InDelveHubSubArea(Player player, (int X, int Y)? at = null)
    {
        if (player.Layout.Id == HubId) return true;
        if (player.Layout.Id != MineId) return false;
        var pos = at ?? player.Walk.Position(AreaTime(player));
        return DelveHubRegionOf(player.Layout).Contains(pos.X, pos.Y);
    }

    // Private scene objects survive a rules reload on the client. Preserve their handles only
    // for this connection, never for another visit or a different player in the instance.
    static string SceneKey(Player player) => $"delve.scene:{player.VitalsSessionId:N}";
    static readonly JsonSerializerOptions SceneJson = new() { IncludeFields = true };

    sealed record Scene(uint Crawler, byte? Minimap, uint Light, (int X, int Y) Cell, uint[] Parts, uint[] Blockers,
        uint Generator, (int X, int Y) GeneratorCell, uint Viewer, (int X, int Y) ViewerCell, uint Exclamation,
        uint HubNpc, uint MineNpc, Dictionary<uint, (int X, int Y, bool IsNode)> Nodes,
        uint Controller, (int X, int Y) ControllerCell, int ControllerState, uint Node, uint[] Spawners, uint[] Veins,
        (uint Id, int X, int Y, uint Value, bool IsIntro)[] Shards, bool ResetNeeded,
        uint[] DiscardMonsters, uint[] DiscardObjects);

    void KeepScenes()
    {
        foreach (var (modPlayer, state) in _states)
        {
            var player = PlayerOf(modPlayer);
            if (player.Layout.Id is not (HubId or MineId) || !Current(player)) continue;
            // Mine nodes and the rest of the scene outlive a Crawler swap. Only a fully
            // published body transfers its light and attachments to the next generation.
            uint crawler, light;
            uint[] parts;
            lock (state.Attachments)
            {
                crawler = state.Crawler;
                light = crawler == 0 ? 0 : state.CrawlerLight;
                parts = crawler == 0 ? [] : [.. state.Attachments];
            }
            (uint, int, int, uint, bool)[] shards;
            lock (state.AzuriteShards) shards = [.. state.AzuriteShards];
            // The trip itself is cancelled on unload. The next area tick owns the world mutations.
            uint[] tripMonsters = [];
            DelveJourney? tripSnapshot = null;
            if (state.Journey is { Completed: false } trip)
            {
                tripSnapshot = trip;
                lock (trip.EncounterMonsters) tripMonsters = [.. trip.EncounterMonsters];
            }
            var baseScene = new Scene(crawler, state.CrawlerMinimapIndex, light, state.CrawlerCell,
                parts, [.. state.Blockers], state.Generator, state.GeneratorCell, state.HubViewer,
                state.HubViewerCell, state.Exclamation, state.MinerHubNpc, state.MinerMineNpc, state.MineNodes,
                state.AzuriteController, state.AzuriteControllerCell, state.AzuriteState, state.AzuriteNode,
                [.. state.AzuriteSpawners], [.. state.AzuriteVeins], shards,
                false, [], []);
            lock (state.Attachments)
            {
                if (!Current(player)) continue;
                bool stillActive = tripSnapshot is not null
                    && ReferenceEquals(state.Journey, tripSnapshot)
                    && !tripSnapshot.Completed;
                uint[] tripObjects = stillActive
                    ? [.. state.Trail, state.DestinationLight, state.StartTrigger, state.Vault?.Id ?? 0]
                    : [];
                uint[] monsters = [.. state.DiscardMonsters
                    .Concat(state.PendingAbortMonsters)
                    .Concat(stillActive ? tripMonsters : [])
                    .Where(id => id != 0).Distinct()];
                uint[] objects = [.. state.DiscardObjects
                    .Concat(state.PendingAbortObjects)
                    .Concat(tripObjects)
                    .Where(id => id != 0).Distinct()];
                var scene = baseScene with
                {
                    ResetNeeded = state.ResetNeeded || stillActive,
                    DiscardMonsters = monsters,
                    DiscardObjects = objects
                };
                player.Instance.ContentState[SceneKey(player)] = JsonSerializer.Serialize(scene, SceneJson);
            }
        }
    }

    static uint[] Without(uint[] source, uint[] remove)
    {
        if (source.Length == 0 || remove.Length == 0) return source;
        var set = remove.ToHashSet();
        var kept = source.Where(id => !set.Contains(id)).ToArray();
        return kept.Length == source.Length ? source : kept;
    }

    static void PersistDiscards(Player player, InstanceState instance, State state,
        uint[] remMonsters, uint[] remObjects, uint[] pendingMonstersToRemove, uint[] pendingObjectsToRemove,
        bool updateContentState)
    {
        uint[] cleanMonsters = remMonsters.Length == 0 ? [] : [.. remMonsters.Where(id => id != 0).Distinct()];
        uint[] cleanObjects = remObjects.Length == 0 ? [] : [.. remObjects.Where(id => id != 0).Distinct()];
        lock (state.Attachments)
        {
            state.PendingAbortMonsters = Without(state.PendingAbortMonsters, pendingMonstersToRemove);
            state.PendingAbortObjects = Without(state.PendingAbortObjects, pendingObjectsToRemove);
            if (cleanMonsters.Length == 0 && cleanObjects.Length == 0) return;
            if (cleanMonsters.Length != 0)
                state.DiscardMonsters = [.. state.DiscardMonsters.Concat(cleanMonsters).Where(id => id != 0).Distinct()];
            if (cleanObjects.Length != 0)
                state.DiscardObjects = [.. state.DiscardObjects.Concat(cleanObjects).Where(id => id != 0).Distinct()];
            if (!updateContentState) return;
            string key = SceneKey(player);
            while (instance.ContentState.TryGetValue(key, out var text))
            {
                Scene? scene;
                try { scene = JsonSerializer.Deserialize<Scene>(text, SceneJson); }
                catch (JsonException) { return; }
                if (scene is null) return;
                uint[] mergedMonsters = [.. (scene.DiscardMonsters ?? []).Concat(cleanMonsters).Where(id => id != 0).Distinct()];
                uint[] mergedObjects = [.. (scene.DiscardObjects ?? []).Concat(cleanObjects).Where(id => id != 0).Distinct()];
                string updated = JsonSerializer.Serialize(
                    scene with { ResetNeeded = true, DiscardMonsters = mergedMonsters, DiscardObjects = mergedObjects },
                    SceneJson);
                if (instance.ContentState.TryUpdate(key, updated, text)) return;
            }
        }
    }

    static async Task DrainPendingAsync(IModuleContext module, IPlayer modPlayer, Player player,
        GameArea area, InstanceState instance, State state, uint[] monsters, uint[] objects,
        Action? beforeRemove = null)
    {
        bool StillInInstance() => !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance);
        bool Open() => module.Lifetime.IsActive && StillInInstance();
        int mSent = 0, oSent = 0;
        try
        {
            beforeRemove?.Invoke();
            for (; mSent < monsters.Length; mSent++)
            {
                if (!Open()) break;
                await RemoveSceneObject(modPlayer, monsters[mSent]);
            }
            for (; oSent < objects.Length; oSent++)
            {
                if (!Open()) break;
                await RemoveSceneObject(modPlayer, objects[oSent]);
            }
        }
        finally
        {
            if (StillInInstance() && (mSent < monsters.Length || oSent < objects.Length))
            {
                uint[] remMonsters = mSent < monsters.Length ? [.. monsters.Skip(mSent)] : [];
                uint[] remObjects = oSent < objects.Length ? [.. objects.Skip(oSent)] : [];
                PersistDiscards(player, instance, state, remMonsters, remObjects, monsters, objects,
                    updateContentState: !module.Lifetime.IsActive);
            }
            else if (monsters.Length != 0 || objects.Length != 0)
            {
                lock (state.Attachments)
                {
                    state.PendingAbortMonsters = Without(state.PendingAbortMonsters, monsters);
                    state.PendingAbortObjects = Without(state.PendingAbortObjects, objects);
                }
            }
        }
    }

    State StateFor(IPlayer modPlayer) => _states.GetValue(modPlayer, static owner =>
    {
        var player = PlayerOf(owner);
        if (player.Layout.Id is not (HubId or MineId)
            || !player.Instance.ContentState.TryGetValue(SceneKey(player), out var text)) return new();
        Scene? scene;
        try { scene = JsonSerializer.Deserialize<Scene>(text, SceneJson); }
        catch (JsonException) { return new(); }
        if (scene is null) return new();
        var state = new State
        {
            Crawler = scene.Crawler, CrawlerCell = scene.Cell, CrawlerLight = scene.Light,
            CrawlerMinimapIndex = scene.Minimap, Generator = scene.Generator, GeneratorCell = scene.GeneratorCell,
            HubViewer = scene.Viewer, HubViewerCell = scene.ViewerCell, Exclamation = scene.Exclamation,
            MinerHubNpc = scene.HubNpc, MinerMineNpc = scene.MineNpc, AzuriteController = scene.Controller,
            AzuriteControllerCell = scene.ControllerCell, AzuriteState = scene.ControllerState, AzuriteNode = scene.Node,
            GeneratorOpen = player.ModuleWindow == GeneratorWindowOwner,
            ResetNeeded = scene.ResetNeeded,
            DiscardMonsters = [.. (scene.DiscardMonsters ?? []).Where(id => id != 0).Distinct()],
            DiscardObjects = [.. (scene.DiscardObjects ?? []).Where(id => id != 0).Distinct()]
        };
        lock (state.Attachments) state.Attachments.AddRange(scene.Parts);
        state.Blockers.AddRange(scene.Blockers);
        foreach (var (id, node) in scene.Nodes) state.MineNodes[id] = node;
        state.AzuriteSpawners.AddRange(scene.Spawners);
        state.AzuriteVeins.AddRange(scene.Veins);
        state.AzuriteShards.AddRange(scene.Shards);
        return state;
    });

    static uint[] CrawlerObjects(State state)
    {
        lock (state.Attachments)
            return state.Crawler == 0 ? [] : [state.Crawler, .. state.Attachments];
    }

    static void ResetSceneRefs(State state)
    {
        lock (state.Attachments)
        {
            state.Crawler = 0;
            state.CrawlerMinimapIndex = null;
            state.CrawlerLight = 0;
            state.CrawlerLightRadius = 60;
            state.Attachments.Clear();
        }
        state.Blockers.Clear();
        state.Generator = 0;

        state.GeneratorOpen = false;
        state.HubViewer = 0;
        state.Exclamation = 0;
        state.MinerHubNpc = 0;
        state.MinerMineNpc = 0;
        state.MineNodes.Clear();
        state.AzuriteController = 0;
        state.AzuriteNode = 0;
        state.AzuriteSpawners.Clear();
        state.AzuriteVeins.Clear();
        state.AzuriteState = 0;
        Interlocked.Increment(ref state.StartTriggerGen);
        state.StartTrigger = 0;
        state.StartTriggerAt = null;
        state.Vault = null;
        state.Journey = null;
        state.Rail = null;
        state.RailUnavailable = false;
        state.ResetNeeded = false;
    }

    async Task LocalDelveTeleport(IModuleContext module, Player player, (int X, int Y) to, string why, int? actionToken = null, bool freezeActions = false)
    {
        var area = player.Area;
        var instance = player.Instance;
        int expectedAction = actionToken ?? Interlocked.Increment(ref player.ActionCount);
        bool StillValid() => module.Lifetime.IsActive && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
            && player.PlayerLife > 0 && !player.Character.HardcoreDeathRecorded
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && player.ActionCount == expectedAction;
        if (!StillValid()) return;
        bool froze = false;
        try
        {
            while (StillValid() && player.Paused) await AreaDelay(player, 0.016, module.Lifetime.Stopping);
            if (!StillValid()) return;
            if (freezeActions)
            {
                froze = true;
                await PlayerOf(player).Send(InstanceProtocol.FreezeActions(true), $"0x00bb freeze actions for {why}");
                if (!StillValid()) return;
            }
            await PlayerOf(player).Send(InstanceProtocol.FadeMove(player.Id, to.X, to.Y, 0.2f),
                $"0x00cb Delve local fade through {why} to ({to.X}, {to.Y}) fade 0.2f");
            double until = AreaTime(player) + 0.2;
            while (StillValid() && AreaTime(player) < until) await AreaDelay(player, 0.016, module.Lifetime.Stopping);
            if (!StillValid()) return;
            using (global::Game.ProjectileMutation(player))
            {
                if (!StillValid()) return;
                player.Walk.Teleport(to.X, to.Y, global::Game.ProjectileWorldTime(player));
            }
            await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActorAnimation(player.Id, 0.033333f, 7),
                $"0x01d1 Delve through-gate ActorAnimation ({why})", still: StillValid);
            if (await global::Game.SendWorldRecord(player, player.Id,
                () => InstanceProtocol.Teleport(player.Id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 Delve local teleport through {why} to ({to.X}, {to.Y})", still: StillValid))
                await GameEvents.RunLocalGateUsed(player);
        }
        catch (OperationCanceledException) when (module.Lifetime.Stopping.IsCancellationRequested) { }
        finally
        {
            if (froze && !player.Closed && !player.LeavingArea
                && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance))
                try { await PlayerOf(player).Send(InstanceProtocol.FreezeActions(false), $"0x00bb unfreeze actions after {why}"); }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        }
    }


    static (int X, int Y) DelveHubArrival(Player player)
    {
        if (player.Layout.Waypoint is { } wp) return player.Layout.Near((wp.GridX, wp.GridY));
        var viewer = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects
            .FirstOrDefault(o => o.Type == DelveMapViewerObject.MetadataPath);
        return viewer is { } v ? (v.X, v.Y) : (player.Layout.SpawnX, player.Layout.SpawnY);
    }

    static (int X, int Y) DelveMineEntrance(Player player)
    {
        var node = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects
            .FirstOrDefault(o => o.Type is DelveNodeObject.NoEncounterPath or DelveNodeObject.NodePath);
        if (node is { } n) return (n.X, n.Y);
        if (DelveRailRoute.Load(player.Layout.Id, player.Seed) is { Points.Count: > 0 } rail)
            return player.Layout.Near(rail.Points[0]);
        return (player.Layout.SpawnX, player.Layout.SpawnY);
    }

    async Task SpawnHubEntities(IModuleContext module, Player player, State state)
    {
        var objects = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects ?? [];
        if (state.MinerHubNpc == 0 && Npcs.Find("Metadata/NPC/League/Delve/DelveMinerHub") is { Supported: true } niko)
        {
            var o = objects.FirstOrDefault(x => x.Type == "Metadata/NPC/League/Delve/DelveMinerHub");
            var (x, y, rot) = o is { } at ? (at.X, at.Y, at.Rotation) : (342, 410, 4.0f);
            state.MinerHubNpc = await global::Game.SpawnNpc(player, niko, x, y, rot);
        }
        var stash = objects.FirstOrDefault(o => o.Type == "Metadata/MiscellaneousObjects/Stash");
        if (stash is { } s && player.StashObject == 0 && Environment.GetEnvironmentVariable("Game_STASH") != "0")
            await global::Game.SpawnStash(player, s.X, s.Y, s.Rotation, guild: false, hideout: false);
        var guildStash = objects.FirstOrDefault(o => o.Type == "Metadata/MiscellaneousObjects/GuildStash");
        if (guildStash is { } gs && player.GuildStashObject == 0 && !player.Character.Ssf
            && Environment.GetEnvironmentVariable("Game_STASH") != "0")
            await global::Game.SpawnStash(player, gs.X, gs.Y, gs.Rotation, guild: true, hideout: false);
        if (state.HubViewer == 0)
        {
            var viewer = objects.FirstOrDefault(o => o.Type == DelveMapViewerObject.MetadataPath);
            var (x, y, rot) = viewer is { } v ? (v.X, v.Y, v.Rotation) : (379, 310, 0f);
            uint id = player.TakeObjectId();
            var components = new[] { "Positioned", "BaseEvents", "Animated", "Transitionable", "MinimapIcon", "InteractionAction" };
            var obj = new QuestObject(x, y, components, rot, TransitionState: 1) { Awake = true, InteractionFlags = 1 };
            if (!await global::Game.SendWorldCreate(player, id,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(DelveMapViewerObject.MetadataPath), obj.Blob()),
                $"0x02bb create Delve hub map viewer 0x{id:x} at ({x}, {y})")) return;
            state.HubViewer = id;
            state.HubViewerCell = (x, y);
        }
    }

    async Task SyncExclamation(IPlayer modPlayer, State state)
    {
        if (state.Generator == 0) return;
        var player = PlayerOf(modPlayer);
        bool lqf17 = player.Character.LeagueQuestFlags.Contains(Quests.League.NikoFlaresDynamiteTalked);
        bool done = player.Character.LeagueQuestFlags.Contains(Quests.League.DelveCraftedDynamite)
            && player.Character.LeagueQuestFlags.Contains(Quests.League.DelveCraftedFlares);
        bool want = lqf17 && !done;
        if (want && state.Exclamation == 0)
        {
            uint id = player.TakeObjectId();
            var obj = new QuestObject(state.GeneratorCell.X, state.GeneratorCell.Y,
                ["Positioned", "BaseEvents", "Animated"], 0f) { Awake = true };
            await global::Game.SendWorldCreate(player, id,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash("Metadata/Terrain/Leagues/Delve/Objects/DelveCraftingExclamation"), obj.Blob()),
                $"0x02bb DelveCraftingExclamation 0x{id:x} over generator");
            state.Exclamation = id;
        }
        else if (!want && state.Exclamation != 0)
        {
            uint id = state.Exclamation;
            state.Exclamation = 0;
            await RemoveSceneObject(modPlayer, id);
        }
    }

    async Task SyncMinerMine(Player player, State state)
    {
        bool needed = !ClientHasQuestFlag(player, "NikoCrawlerInstructions")
            && !player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete);
        if (!needed)
        {
            if (state.MinerMineNpc != 0)
            {
                uint old = state.MinerMineNpc;
                state.MinerMineNpc = 0;
                SpawnedNpc? spawned;
                lock (player.Npcs) player.Npcs.Remove(old, out spawned);
                var clients = player.Instance is { } inst
                    ? inst.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray()
                    : [player];
                foreach (var client in clients)
                {
                    if (!ReferenceEquals(client, player))
                        lock (client.Npcs) client.Npcs.Remove(old);
                    client.RemoveBlocker(old);
                    if (client.TalkingTo == old)
                    {
                        client.TalkingTo = 0;
                        client.InNpcTalk = false;
                        if (!client.Closed && !client.LeavingArea)
                            await Send(client, InstanceNpcs.Talk(0),
                                $"0x0084 close dialogue for despawning DelveMinerMine 0x{old:x}");
                    }
                }
                if (!player.Closed && !player.LeavingArea)
                {
                    byte? miIdx = null;
                    if (spawned?.Npc.Components is { } comps)
                    {
                        for (int i = 0; i < comps.Count; i++)
                            if (comps[i] == "MinimapIcon") { miIdx = (byte)i; break; }
                    }
                    await global::Game.Private(player, async () =>
                    {
                        if (miIdx is byte mi)
                            await global::Game.SendWorldRecord(player, old, InstanceEntities.HideMinimapIcon(old, mi), null);
                        await global::Game.SendWorldRemoval(player, old, $"0x02bd DelveMinerMine 0x{old:x} leaves entrance");
                    });
                }
            }
            return;
        }
        if (state.MinerMineNpc != 0) return;
        if (Npcs.Find("Metadata/NPC/League/Delve/DelveMinerMine") is not { Supported: true } npc) return;
        var objects = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects ?? [];
        var at = objects.FirstOrDefault(o => o.Type == "Metadata/NPC/League/Delve/DelveMinerMine");
        var cell = at is { } o ? (o.X, o.Y) : DelveMineEntrance(player);
        state.MinerMineNpc = await global::Game.SpawnNpc(player, npc, cell.Item1, cell.Item2, at?.Rotation ?? 0f);
    }


    static bool IsNodeCellCompleted(DelveMine mine, byte[]? terrain, int x, int y)
    {
        if (terrain is null) return false;
        static bool InCell(int px, int py, (int X, int Y) origin) =>
            px >= origin.X && px < origin.X + 25 * 23 && py >= origin.Y && py < origin.Y + 25 * 23;
        // Returning along an opened route leaves its pad complete in the loaded scene.
        // A reload must only suppress the destination of a new encounter.
        if (mine.Pending is { Reward: true } pending
            && DelveTerrain.CellOrigin(terrain, pending.To) is { } pendingOrigin
            && InCell(x, y, pendingOrigin))
            return false;
        foreach (var opened in mine.Opened)
        {
            if (DelveTerrain.CellOrigin(terrain, opened) is { } origin
                && InCell(x, y, origin))
                return true;
        }
        return false;
    }

    async Task SpawnMineNodes(IModuleContext module, Player player, State state)
    {
        var mine = MineOf(PlayerOf(player));
        var terrain = ServerLevels.DelveTerrain(player.Seed);
        var objects = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects ?? [];
        foreach (var o in objects.Where(o => o.Type is DelveNodeObject.NodePath or DelveNodeObject.NoEncounterPath))
        {
            if (state.MineNodes.Values.Any(n => Math.Abs(n.X - o.X) <= 12 && Math.Abs(n.Y - o.Y) <= 12)) continue;
            bool isNode = o.Type == DelveNodeObject.NodePath;
            // Both pad types inherit DelveNodeBase, which enables targeting on encounter_complete.
            byte complete = IsNodeCellCompleted(mine, terrain, o.X, o.Y) ? (byte)1 : (byte)0;
            uint id = player.TakeObjectId();
            var blob = new DelveNodeObject(o.X, o.Y, o.Rotation, NoEncounter: !isNode, EncounterComplete: complete).Blob();
            string type = isNode ? DelveNodeObject.NodePath : DelveNodeObject.NoEncounterPath;
            await global::Game.SendWorldCreate(player, id,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                $"0x02bb create {type.Split('/')[^1]} 0x{id:x} at ({o.X}, {o.Y})");
            state.MineNodes[id] = (o.X, o.Y, isNode);
        }
        if (state.Rail is { Points.Count: >= 2 } rail)
        {
            foreach (var (point, atStart) in new[] { (rail.Points[0], true), (rail.Points[^1], false) })
            {
                if (state.MineNodes.Values.Any(n => Math.Abs(n.X - point.X) <= 80 && Math.Abs(n.Y - point.Y) <= 80)) continue;
                byte feature = 0;
                var target = mine.Pending?.To ?? mine.Current;
                if (!atStart && terrain is not null)
                    feature = DelveTerrain.FeatureAt(terrain, target);
                bool isNode = !atStart && feature != 0 && feature != 1;
                bool completed = isNode
                    ? mine.Pending is not { Reward: true } && mine.Opened.Contains(target)
                    : IsNodeCellCompleted(mine, terrain, point.X, point.Y);
                byte complete = completed ? (byte)1 : (byte)0;
                uint id = player.TakeObjectId();
                string type = isNode ? DelveNodeObject.NodePath : DelveNodeObject.NoEncounterPath;
                var blob = new DelveNodeObject(point.X, point.Y, 0, NoEncounter: !isNode,
                    EncounterComplete: complete).Blob();
                await global::Game.SendWorldCreate(player, id,
                    InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                    $"0x02bb create {type.Split('/')[^1]} 0x{id:x} at rail endpoint ({point.X}, {point.Y})");
                state.MineNodes[id] = (point.X, point.Y, isNode);
            }
        }
    }

    async Task SpawnMineEntities(IModuleContext module, Player player, State state)
    {
        var modPlayer = PlayerOf(player);
        await SpawnCrawler(module, modPlayer);
        await SpawnMineNodes(module, player, state);
    }
}

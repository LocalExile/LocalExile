using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Core;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    // Azurite numbers live in world.db loot_constants (delve.azurite.*); the literals are the logged fallbacks.
    static readonly LootConstant AzuriteBase = new("delve.azurite.base", 30), AzuritePerDepth = new("delve.azurite.per_depth", 10),
        AzuriteNiko = new("delve.azurite.niko_threshold", 30);

    // Two events settle the paused interpolation's previous/target values while leaving its current value for the
    // next UI tick. A third event overwrites current too, suppressing the fill-change event that repositions the label.
    // Each is a loss-side event (previous one above the balance), as DelveSulphite's HUD refresh sends: an equal
    // pair is a gain to the client, which showed "+0 Sulphite" on every arrival in the mine hub. This holds below the
    // u16 maximum 65,535 (the shipped capacity tops out at 65,000); at 65,535 an equal pair is still sent.
    static async Task RefreshGauge(IPlayer player, IPlayerWorld world)
    {
        ushort amount = Sulphite(PlayerOf(player), world);
        ushort previous = amount < ushort.MaxValue ? (ushort)(amount + 1) : amount;
        for (int i = 0; i < 2; i++)
            await player.Send(InstanceDelve.SulphiteChanged(previous, amount), "Synchronize Delve sulphite gauge");
    }

    async Task RequestTrip(IModuleContext module, IPlayer modPlayer, IReadOnlyList<InstanceDelve.RoutePoint> route)
    {
        var player = PlayerOf(modPlayer);
        if (!player.Connection.PlayerSent || player.LeavingArea || player.Closed || player.PlayerLife == 0
            || player.Layout.Hash is not (Hub or InstanceDelve.MineArea)) return;
        var world = WorldOf(modPlayer);
        var mine = Mine(module, modPlayer);
        var plan = mine.Select(route, Price, out string why);
        if (plan is null) { await PublishChart(module, modPlayer); await modPlayer.Tell(why); return; }
        if (mine.Pending?.Id == plan.Id) return;
        if (Sulphite(player, world) < plan.Cost)
        { await PublishChart(module, modPlayer); await modPlayer.Tell($"This trip requires {plan.Cost} sulphite."); return; }

        // Multi-run without reload: if already inside Delve_Main and the chosen route is already connected inside the
        // loaded terrain window, run the next trip in-place without a loading screen (matching retail multi-run delving).
        if (player.Layout.Hash == InstanceDelve.MineArea
            && player.Layout.Walkable is not null
            && _states.TryGetValue(modPlayer, out var currentState)
            && (currentState.Journey is null || currentState.Journey.Completed)
            && currentState.Crawler != 0
            && ServerLevels.DelveTerrain(player.Seed) is { } loadedTerrain
            && DelveTerrain.ContainsConnectedRoute(loadedTerrain, plan.Route)
            && DelveRailRoute.LoadSegment("Delve_Main", player.Seed, loadedTerrain, plan.From, plan.To) is { } inPlaceRail)
        {
            var inPlacePlan = plan with { SceneSeed = player.Seed, Terrain = loadedTerrain };
            var inPlaceAttempt = new Attempt(inPlacePlan, world.AccountData) { Player = modPlayer, Owner = CharacterName(player) };
            _attempts[inPlacePlan.Id] = inPlaceAttempt;
            var inPlaceArea = player.Area;
            var inPlaceInstance = player.Instance;
            bool startedChange;
            try
            {
                startedChange = DelveMine.Change(world.AccountData, m => m.Pending is null && m.Current == inPlacePlan.From
                    ? m with { Pending = inPlacePlan } : null);
            }
            catch { _attempts.TryRemove(inPlacePlan.Id, out _); throw; }
            if (!startedChange)
            { _attempts.TryRemove(inPlacePlan.Id, out _); await PublishChart(module, modPlayer); return; }
            bool InPlaceValid() => module.Lifetime.IsActive && player.Area.Owned && player.Frames.Running
                && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
                && player.PlayerLife > 0 && !player.Character.HardcoreDeathRecorded
                && ReferenceEquals(player.Area, inPlaceArea) && ReferenceEquals(player.Instance, inPlaceInstance)
                && !inPlaceAttempt.Cancelled;
            bool SameOpenInstance() => module.Lifetime.IsActive && player.Area.Owned && player.Frames.Running
                && !player.Closed && !player.LeavingArea
                && ReferenceEquals(player.Area, inPlaceArea) && ReferenceEquals(player.Instance, inPlaceInstance);
            try
            {
                if (!InPlaceValid())
                {
                    await AbortTrip(module, modPlayer, inPlaceAttempt,
                        !module.Lifetime.IsActive ? "module stopped before in-place start" : "in-place trip invalidated before start",
                        tearDownScene: SameOpenInstance());
                    return;
                }
                player.Instance.ClearState(DestinationFlag(modPlayer));
                currentState.ResetNeeded = true;
                currentState.Journey = null;
                currentState.Rail = inPlaceRail;
                uint oldLight;
                lock (currentState.Attachments)
                {
                    oldLight = currentState.DestinationLight;
                    if (oldLight != 0)
                    {
                        currentState.DestinationLight = 0;
                        currentState.Trail.Remove(oldLight);
                        currentState.PendingAbortObjects = [.. currentState.PendingAbortObjects.Append(oldLight).Distinct()];
                    }
                }
                if (oldLight != 0)
                {
                    await DrainPendingAsync(module, modPlayer, player, inPlaceArea, inPlaceInstance, currentState,
                        [], [oldLight],
                        () =>
                        {
                            lock (currentState.LightLock) currentState.TrailLights.Remove(oldLight);
                            ClearLightSourceAuras(player, oldLight);
                        });
                    if (!InPlaceValid())
                    {
                        await AbortTrip(module, modPlayer, inPlaceAttempt,
                            !module.Lifetime.IsActive ? "module stopped before in-place start" : "in-place trip invalidated before start",
                            tearDownScene: SameOpenInstance());
                        return;
                    }
                }
                if (currentState.CompletionEffect != 0)
                {
                    uint oldEffect = currentState.CompletionEffect;
                    currentState.CompletionEffect = 0;
                    await RemoveSceneObject(modPlayer, oldEffect);
                    if (!InPlaceValid())
                    {
                        await AbortTrip(module, modPlayer, inPlaceAttempt,
                            !module.Lifetime.IsActive ? "module stopped before in-place start" : "in-place trip invalidated before start",
                            tearDownScene: SameOpenInstance());
                        return;
                    }
                }
                var startAt = inPlaceRail.Points[0];
                await CreateCrawlerBody(module, modPlayer, currentState, startAt.X, startAt.Y,
                    new DelveJourney(inPlaceRail.Points, 0).Heading(0), robot: true);
                if (!InPlaceValid() || currentState.Crawler == 0)
                {
                    await AbortTrip(module, modPlayer, inPlaceAttempt,
                        !module.Lifetime.IsActive ? "module stopped before in-place start" : "in-place trip invalidated before start",
                        tearDownScene: SameOpenInstance());
                    return;
                }
                await StartTrip(module, modPlayer, inPlaceAttempt, inPlaceRail, inPlace: true, holdsTravelLock: true);
            }
            catch
            {
                try
                {
                    await AbortTrip(module, modPlayer, inPlaceAttempt, "in-place route could not start",
                        tearDownScene: SameOpenInstance());
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    module.Log($"Delve in-place abort cleanup failed: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}");
                }
                throw;
            }
            return;
        }

        // Validate the generated layout and rails before transferring, including the first trip.
        IEnumerable<string> previousShapes = mine.SeenRoutes ?? [];
        if (mine.LastScene is { SceneSeed: > 0 } last && last.RailShape?.StartsWith("v1:", StringComparison.Ordinal) != true
            && DelveRailRoute.Load("Delve_Main", last.SceneSeed) is { } previousRail)
            previousShapes = previousShapes.Append(previousRail.Shape());
        var shapes = previousShapes.ToArray();
        var seenTerrain = mine.SeenTerrain ?? [];
        var rng = new Random(AreaRng(player).Next());
        var entryArea = player.Area;
        var entryInstance = player.Instance;
        byte tripLevel = DelveMine.MonsterLevel(plan.Depth);
        var (prepared, preparedRails, error) = await Task.Run(() =>
        {
            for (int retry = 0; retry < 12; retry++)
            {
                DelveMine.Plan candidate;
                try { candidate = DelveTerrain.Procedural(mine, plan, rng); }
                catch (ArgumentException ex) { return ((DelveMine.Plan?)null, (DelveRailRoute?)null, (string?)ex.Message); }
                if (ServerLevels.PrepareDelve(candidate.SceneSeed, tripLevel, candidate.Terrain!) is not { } scene) continue;
                var rails = DelveRailRoute.Load("Delve_Main", candidate.SceneSeed);
                if (rails is null || seenTerrain.Contains(scene.TileHash)
                    || IsAzuriteVault(candidate.DestinationFeature) && VaultSite(scene, rails.Points[^1]) is null)
                { ServerLevels.ForgetDelve(candidate.SceneSeed); continue; }
                string shape = rails.Shape();
                if (shapes.Any(old => DelveRailRoute.Similar(old, shape))) { ServerLevels.ForgetDelve(candidate.SceneSeed); continue; }
                return (candidate with { TerrainHash = scene.TileHash, RailShape = shape }, rails, null);
            }
            return ((DelveMine.Plan?)null, (DelveRailRoute?)null, (string?)null);
        });
        if (!player.Area.Owned || !module.Lifetime.IsActive || !player.Frames.Running || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
            || !ReferenceEquals(player.Area, entryArea) || !ReferenceEquals(player.Instance, entryInstance))
        {
            if (prepared is { SceneSeed: > 0 }) ServerLevels.ForgetDelve(prepared.SceneSeed);
            return;
        }
        if (error is not null) { await PublishChart(module, modPlayer); await modPlayer.Tell(error); return; }
        if (prepared is null) { await PublishChart(module, modPlayer); await modPlayer.Tell("A new connected mine route could not be generated. No sulphite was spent."); return; }
        plan = prepared;
        var attempt = new Attempt(plan, world.AccountData) { Player = modPlayer, Owner = CharacterName(player), StartCell = preparedRails?.Points[0] };
        _attempts[plan.Id] = attempt;
        if (!DelveMine.Change(world.AccountData, m => m.Pending is null && m.Current == plan.From
            ? m with { Pending = plan, SceneSeeds = plan.SceneSeed == 0 ? m.SceneSeeds : [.. (m.SceneSeeds ?? []).Append(plan.SceneSeed)] } : null))
        {
            _attempts.TryRemove(plan.Id, out _);
            if (plan.SceneSeed > 0) ServerLevels.ForgetDelve(plan.SceneSeed);
            await PublishChart(module, modPlayer);
            return;
        }
        try { await TransferChunk(module, modPlayer, attempt); }
        catch { await AbortTrip(module, modPlayer, attempt, "departure failed"); throw; }
    }

    async Task StartPendingTrip(IModuleContext module, IPlayer player)
    {
        if (player.AreaId != "Delve_Main") return;
        var mine = Mine(module, player);
        var real = PlayerOf(player);
        if (!TryActivePending(mine, real, out var plan, out var attempt)) return;
        if (ServerLevels.DelveTerrain(real.Seed) is not { } loaded || !DelveTerrain.ContainsConnectedRoute(loaded, plan.Route))
        {
            await AbortTrip(module, player, attempt, "loaded terrain does not contain pending route");
            await player.Tell("The mine geometry is unavailable. The trip was reset; no additional sulphite was spent.");
            return;
        }
        attempt.Player = player;
        try { await StartTrip(module, player, attempt); }
        catch { await AbortTrip(module, player, attempt, "route could not start"); throw; }
    }

    async Task StartTrip(IModuleContext module, IPlayer modPlayer, Attempt attempt,
        DelveRailRoute? segmentRail = null, bool inPlace = false, bool holdsTravelLock = false)
    {
        var player = PlayerOf(modPlayer);
        var world = WorldOf(modPlayer);
        var state = StateFor(modPlayer);
        var rail = segmentRail ?? (state.Rail ??= DelveRailRoute.Load(player.Layout.Id, player.Seed));
        if (state.Journey is not null)
        {
            await AbortTrip(module, modPlayer, attempt, "another Delve trip is already active", tearDownScene: false);
            return;
        }
        if (state.Crawler == 0 || player.Layout.Walkable is null || rail is null)
        {
            await AbortTrip(module, modPlayer, attempt, "native rail geometry unavailable");
            await modPlayer.Tell("The mine geometry is unavailable. The trip was reset; no additional sulphite was spent.");
            if (player.Seed != 1 && player.Area.Owned && state.Journey is null && module.Lifetime.IsActive && player.Frames.Running
                && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
                && player.PlayerLife > 0 && !player.Character.HardcoreDeathRecorded)
            {
                bool acquired = !holdsTravelLock && Interlocked.CompareExchange(ref state.TravelInFlight, 1, 0) == 0;
                if (holdsTravelLock || acquired)
                {
                    try
                    {
                        var currentMine = Mine(module, modPlayer);
                        var initial = DelveTerrain.InitialWindow(currentMine);
                        byte fallbackLevel = DelveMine.MonsterLevel(currentMine.Current.Depth);
                        var area = player.Area;
                        var instance = player.Instance;
                        int action = player.ActionCount;
                        bool ready = await Task.Run(() => ServerLevels.PrepareOrReuseDelve(1, fallbackLevel, initial));
                        if (!player.Area.Owned || !module.Lifetime.IsActive || !player.Frames.Running || player.Closed || player.LeavingArea
                            || player.PendingTransfer is not null || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                            || state.Journey is not null || player.ActionCount != action
                            || !ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance))
                            return;
                        if (!ready)
                        {
                            await modPlayer.Tell("The Mine Encampment could not be prepared right now.");
                            return;
                        }
                        await ChangeArea(player, new PendingTransfer(InstanceDelve.MineArea, 0, false, AtWaypoint: true)
                            { Seed = 1, TransitionType = InstanceTransfer.TransitionWaypoint }, "Return to camp: mine rails unavailable");
                    }
                    finally
                    {
                        if (acquired) Volatile.Write(ref state.TravelInFlight, 0);
                    }
                }
            }
            return;
        }
        int depth = attempt.Plan.Depth, cost = attempt.Plan.Cost;
        var depthScale = DelveMine.Scaling(depth);
        byte level = depthScale.Level;
        var trip = new DelveJourney(rail.Points, cost, depth, started: inPlace,
            validateTrigger: at => ValidateTriggerCell(player.Layout, at));
        if (!module.Lifetime.IsActive || attempt.Cancelled || player.LeavingArea || player.Closed || player.PlayerLife == 0)
        {
            if (!attempt.Cancelled)
                await AbortTrip(module, modPlayer, attempt, "trip interrupted before start",
                    tearDownScene: player.PlayerLife == 0 && module.Lifetime.IsActive && !player.LeavingArea && !player.Closed);
            return;
        }
        state.Journey = trip;
        if (!attempt.RouteConfirmed)
        {
            attempt.RouteConfirmed = true;
            await modPlayer.Send(InstanceDelve.RouteConfirmed([.. attempt.Plan.Route.Select(p => p.Wire)]),
                $"0x0242 Delve route confirmed on start ({attempt.Plan.Route.Count} point(s), depth {depth})");
        }
        if (!ClientHasQuestFlag(player, DelveInProgressFlag))
            await SetQuestFlags(player, [DelveInProgressFlag]);
        await ResetScene(module, modPlayer, state, forceStart: true, skipTeleportIfNear: true);
        if (!module.Lifetime.IsActive || attempt.Cancelled || player.LeavingArea || player.Closed
            || player.PlayerLife == 0 || !ReferenceEquals(state.Journey, trip))
        {
            if (!attempt.Cancelled)
                await AbortTrip(module, modPlayer, attempt, "trip interrupted during scene reset",
                    tearDownScene: ReferenceEquals(state.Journey, trip));
            return;
        }
        state.ResetNeeded = false;
        if (inPlace)
            await RemoveStartBoundary(modPlayer, state, immediate: true);
        else
            await ShowStartBoundary(modPlayer, state, trip.TriggerAt,
                () => module.Lifetime.IsActive && !attempt.Cancelled && ReferenceEquals(state.Journey, trip));
        // Moving blockers are removed before departure. The authored Crawler type itself is nonblocking.
        foreach (uint blocker in state.Blockers)
        {
            world.RemoveBlocker(blocker);
            await global::Game.SendWorldRemoval(player, blocker, null);
        }
        state.Blockers.Clear();
        var start = trip.At(0).At;
        state.CrawlerCell = start;
        foreach (uint id in CrawlerObjects(state))
            await global::Game.SendWorldRecord(player, id, InstanceProtocol.Teleport(id, start.X, start.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ), "Place Crawler at rail start");
        await global::Game.SendWorldRecord(player, state.Crawler, InstanceProtocol.Orientation(state.Crawler, trip.Heading(0), locked: false), null);
        Console.WriteLine($"[gateway] {player.Connection.Remote} Delve trip armed (smooth motion + trail): {rail.Points.Count} rail points, {trip.Length:0.0} cells, cost {cost}, monster level {level}, inPlace={inPlace}");
        _ = RunTrip(module, modPlayer, state, trip, depthScale, rail, attempt);
    }

    // Leaving the wake radius does not defeat a defender.
    static bool DefenderAlive(GameArea area, uint id) =>
        (area.Monsters.TryGetValue(id, out var monster) || area.DormantRoster.TryGetValue(id, out monster))
        && monster.OriginallyHostile && !monster.Dead && monster.Life > 0;

    static void RetireEncounterMonster(GameArea area, InstanceState instance, uint id)
    {
        if (area.Monsters.Remove(id, out var monster) || area.DormantRoster.Remove(id, out monster))
        {
            monster.Life = 0;
            monster.Dead = true;
            monster.ActionGeneration++;
        }
        instance.World.MonsterOrigins.TryRemove(id, out _);
    }

    // Cancellation takes its snapshot under the same lock. A late spawn either belongs to that
    // snapshot or is retired here, even if the actor has already gone dormant.
    static async Task<bool> TrackTripMonster(IPlayer modPlayer, GameArea area, InstanceState instance,
        DelveJourney trip, uint id, bool destination, Func<bool> valid)
    {
        if (id == 0) return false;
        var player = PlayerOf(modPlayer);
        lock (trip.EncounterMonsters)
        {
            if (valid() && player.PlayerLife > 0 && ReferenceEquals(instance, player.Instance))
            {
                trip.EncounterMonsters.Add(id);
                if (destination) trip.DestinationMonsters.Add(id);
                return true;
            }
        }
        RetireEncounterMonster(area, instance, id);
        if (Current(player) && ReferenceEquals(instance, player.Instance))
            await RemoveSceneObject(modPlayer, id);
        return false;
    }

    async Task RunTrip(IModuleContext module, IPlayer modPlayer, State state, DelveJourney trip,
        DelveMine.DepthScale depthScale, DelveRailRoute rail, Attempt attempt)
    {
        byte level = depthScale.Level;
        var player = PlayerOf(modPlayer);
        var sulphite = SulphiteAccount(player, WorldOf(modPlayer));
        var area = player.Area;
        var instance = player.Instance;
        int epoch = player.ProjectileEpoch;
        var spawned = new HashSet<int>();
        bool vaultDestination = IsAzuriteVault(attempt.Plan.DestinationFeature);
        bool introAzurite = !player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete)
            && attempt.Plan.DestinationFeature == 7
            && ServerLevels.DelveTerrain(player.Seed) is { } activeTerrain
            && DelveTerrain.FeatureAt(activeTerrain, attempt.Plan.To) == 7;
        var encounters = rail.Encounters;
        var nativeWaves = attempt.Plan.DestinationFeature is >= 14 and <= 20
            ? AzuriteWaves(ServerLevels.For(player.Layout.Id, player.Seed), rail.DestinationRoom, trip.Depth) : [];
        // Ordinary tier-one Azurite rooms leave their spawn names empty. Reuse the native Mines quest-room Weta/Spider pool there.
        var questPacks = encounters.Select(e => e.Pack).Where(n => n.Length > 0).Distinct()
            .Select(Packs.Find).OfType<PackCatalog.Pack>()
            .Where(p => p.Entries.Any(e => Monsters.Find(e.Variety.ToString()) is { Supported: true })).ToArray();
        if (questPacks.Length == 0)
            questPacks = new[] { "delve-azurite-weta-pack", "delve-azurite-spider-pack" }
                .Select(Packs.Find).OfType<PackCatalog.Pack>()
                .Where(p => p.Entries.Any(e => Monsters.Find(e.Variety.ToString()) is { Supported: true })).ToArray();
        double previous = AreaTime(player);
        bool moving = false;
        bool startedImmediately = trip.Started;
        bool departureAnnounced = false;
        double nextLamp = 30;
        double lastLampAt = -1;
        uint previousLamp = 0;
        Task spawnWork = Task.CompletedTask;
        Task finalWaveWork = Task.CompletedTask;
        var spawnQueue = new Queue<DelveRailRoute.Encounter>();
        float heading = float.NaN;
        bool completed = false;
        bool valid() => module.Lifetime.IsActive && !attempt.Cancelled && !player.Closed && !player.LeavingArea && player.ProjectileEpoch == epoch && ReferenceEquals(state.Journey, trip);
        async Task PlaceLamp(double along)
        {
            var at = trip.At(along).At;
            uint lamp = player.TakeObjectId();
            bool isFinal = along >= trip.Length - .001;
            lock (state.Attachments)
            {
                if (!valid()) return;
                state.Trail.Add(lamp);
            }
            bool created = await global::Game.SendWorldCreate(player, lamp, InstanceEntities.CreateObject(lamp,
                InstanceEntities.ObjectTypeHash(DelveTrailLightObject.MetadataPath),
                new DelveTrailLightObject(at.X, at.Y, previousLamp).Blob()), $"Delve trail lamp {lamp} at {at}, link {previousLamp}", valid);
            if (!created || !valid()) return;
            if (isFinal)
                lock (state.Attachments)
                {
                    if (!valid()) return;
                    state.DestinationLight = lamp;
                }
            await global::Game.SendWorldRecord(player, lamp, InstanceProtocol.EnterWakeZone(lamp), null, valid);
            if (!valid()) return;
            bool keep = false;
            try
            {
                RegisterTrailLight(player, state, lamp, at);
                keep = valid();
            }
            finally
            {
                if (!keep)
                {
                    lock (state.LightLock) state.TrailLights.Remove(lamp);
                    ClearLightSourceAuras(player, lamp);
                }
            }
            if (!keep) return;
            previousLamp = lamp; lastLampAt = along;
        }
        try
        {
            await PlaceLamp(0);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            while (await timer.WaitForNextTickAsync(module.Lifetime.Stopping))
            {
                double now = AreaTime(player);
                double seconds = Math.Clamp(now - previous, 0, .25); previous = now;

                if (!valid() || player.PlayerLife == 0) return;
                if (player.Paused || seconds <= 0) continue;
                double departed = trip.Travelled;
                var position = player.Walk.Position(now);
                if (!trip.Started)
                {
                    if (!trip.TryStart(position)) continue;
                    await RemoveStartBoundary(modPlayer, state, immediate: false);
                    if (!valid() || player.PlayerLife == 0) return;
                }
                if (!departureAnnounced)
                {
                    departureAnnounced = true;
                    await modPlayer.Send(InstanceDelve.TripSulphiteCost((uint)trip.Cost),
                        $"0x022d Delve trip sulphite cost: {trip.Cost}");
                    if (!valid() || player.PlayerLife == 0) return;
                    module.Log(startedImmediately
                        ? "Delve trip started immediately (in-place route)"
                        : $"Delve trip started: player entered DelveRobotTrigger near {trip.TriggerAt}");
                    if (!ClientHasQuestFlag(player, DelveInProgressFlag))
                        await SetQuestFlags(player, [DelveInProgressFlag]);
                    if (!valid() || player.PlayerLife == 0) return;
                }
                double step = trip.EscortStep(position, seconds, moving);
                bool advance = step > .001;
                if (moving != advance)
                {
                    moving = advance;
                    if (!advance)
                        await global::Game.SendWorldRecord(player, state.Crawler,
                            InstanceProtocol.StopMovement(state.Crawler, stop: true, InstanceProtocol.WorldOrderKey(state.Crawler), 0x2000),
                            "0x01bb Delve Crawler paused", valid);
                    await global::Game.SendWorldRecord(player, state.Crawler, InstanceProtocol.AnimationUpdate(state.Crawler, 0, advance ? 1u : 0u, 1), null, valid);
                }
                if (!advance) continue;
                ushort before = 0, after = 0;
                bool paid;
                if (!valid() || player.PlayerLife == 0) return;
                if (player.Paused) continue;
                paid = trip.Advance(step, amount => sulphite.Change(SulphiteKey, text =>
                {
                    if (!ushort.TryParse(text, out ushort balance) || balance < amount) return null;
                    before = balance; after = (ushort)(before - amount);
                    return after.ToString();
                }));
                state.CrawlerCell = trip.At(trip.Travelled).At;
                if (!paid) { await AbortTrip(module, modPlayer, attempt, "insufficient sulphite"); return; }
                var target = state.CrawlerCell;
                if (before != after)
                    await Send(player, InstanceDelve.SulphiteChanged(before, after),
                        $"Delve sulphite {before}->{after}; route {trip.Travelled:0.0}/{trip.Length:0.0}; Crawler {target}", valid);
                float nextHeading = trip.Heading(trip.Travelled);
                if (!float.IsFinite(heading) || MathF.Abs(nextHeading - heading) > .005f)
                {
                    // Retail streams unlocked 0x01b9 SetOrientation updates smoothly along the rail tangent.
                    await global::Game.SendWorldRecord(player, state.Crawler, InstanceProtocol.Orientation(state.Crawler, nextHeading, locked: false), null, valid);
                    heading = nextHeading;
                }
                // Bone-attached parts follow the body; separate MoveTo packets can fight their attachment transform.
                await global::Game.SendWorldRecord(player, state.Crawler, InstanceProtocol.MoveTo(state.Crawler, target.X, target.Y, (float)seconds, 0x7fffffff), null, valid);
                while (nextLamp <= trip.Travelled)
                {
                    await PlaceLamp(nextLamp); nextLamp += 30;
                }
                // Reveal authored room spawn points as the Crawler lights them, once per journey.
                for (int encounterIndex = 0; encounterIndex < encounters.Count; encounterIndex++)
                {
                    var encounter = encounters[encounterIndex];
                    if ((vaultDestination || nativeWaves.Length > 0) && encounter.Destination || spawned.Contains(encounterIndex)
                        || DelveRailRoute.Distance(target, (encounter.X, encounter.Y)) > 60) continue;
                    spawned.Add(encounterIndex);
                    spawnQueue.Enqueue(encounter);
                }
                // A whole pack can take several ticks to create. Keep it out of the motion clock, in one ordered worker.
                if (spawnWork.IsCompleted)
                {
                    await spawnWork; // observe failures rather than silently losing the encounter worker
                    var pending = spawnQueue.ToArray(); spawnQueue.Clear();
                    spawnWork = AreaFrames.Start(() => SpawnEncounters(pending));
                }
                async Task<int> SpawnEncounters(IEnumerable<DelveRailRoute.Encounter> pending)
                {
                    int created = 0;
                    foreach (var encounter in pending)
                    {
                        PackCatalog.Pack? pack = encounter.Pack.Length > 0 ? Packs.Find(encounter.Pack) : null;
                        if (encounter.Pack.Length == 0 && questPacks.Length > 0) pack = questPacks[AreaRng(player).Next(questPacks.Length)];
                        if (pack is not null)
                            for (int i = 0, count = (int)Math.Min(100, Math.Ceiling(AreaRng(player).Next(pack.MinCount, Math.Max(pack.MinCount, pack.MaxCount) + 1) * DelveMine.PackMultiplier(trip.Depth))); i < count; i++)
                                if (valid() && Monsters.Find(pack.PickVariety(AreaRng(player)).ToString()) is { Supported: true } variety)
                                {
                                    var spawn = player.Layout.Near((encounter.X, encounter.Y));
                                    if (await TrackEncounterSpawn(variety, spawn, encounter.Destination)) created++;
                                    if (!valid()) return created;
                                }
                    }
                    return created;
                }
                async Task<bool> TrackEncounterSpawn(MonsterCatalog.Variety variety, (int X, int Y) cell, bool destination,
                    float rotation = 0, MonsterRarity rarity = MonsterRarity.Normal)
                {
                    if (!valid() || player.PlayerLife == 0) return false;
                    uint monster = await SpawnMonster(player, variety, level, rarity, cell.X, cell.Y,
                        rotation: rotation, extraMods: depthScale.EncounterMods);
                    return await TrackTripMonster(modPlayer, area, instance, trip, monster, destination, valid);
                }
                if (trip.Finished)
                {
                    if (lastLampAt < trip.Length - .001) await PlaceLamp(trip.Length);
                    await spawnWork;
                    if (spawnQueue.Count > 0)
                    {
                        var remainingEncounters = spawnQueue.ToArray();
                        spawnQueue.Clear();
                        await SpawnEncounters(remainingEncounters);
                    }
                    await global::Game.SendWorldRecord(player, state.Crawler,
                        InstanceProtocol.StopMovement(state.Crawler, stop: true, InstanceProtocol.WorldOrderKey(state.Crawler), 0x2000),
                        "0x01bb Delve Crawler arrived", valid);
                    await global::Game.SendWorldRecord(player, state.Crawler, InstanceProtocol.AnimationUpdate(state.Crawler, 0, 0, 1), "Delve Crawler arrived", valid);
                    Console.WriteLine($"[gateway] {player.Connection.Remote} Delve trip finished at {target}, sulphite {trip.Charged}/{trip.Cost}");
                    await BlockCrawler(module, modPlayer, state, target.X, target.Y, heading);
                    if (introAzurite)
                    {
                        if (ClientHasQuestFlag(player, DelveInProgressFlag))
                            await SetQuestFlags(player, [DelveInProgressFlag], on: false);
                        if (!ClientHasQuestFlag(player, DelvePathCompleteFlag))
                            await SetQuestFlags(player, [DelvePathCompleteFlag]);
                        completed = await RunAzuriteOneQ(module, modPlayer, state, rail, trip, attempt, valid);
                        return;
                    }
                    if (questPacks.Length == 0 && nativeWaves.Length == 0) throw new InvalidOperationException("The Delve route has no supported encounter packs for its final waves.");
                    if (ClientHasQuestFlag(player, DelveInProgressFlag))
                        await SetQuestFlags(player, [DelveInProgressFlag], on: false);
                    if (!ClientHasQuestFlag(player, DelvePathCompleteFlag))
                        await SetQuestFlags(player, [DelvePathCompleteFlag]);
                    if (vaultDestination)
                    {
                        var vault = await OpenVaultEncounter(modPlayer, state, target, valid);
                        while (valid() && player.PlayerLife > 0 && !vault.Started.Task.IsCompleted)
                            await AreaDelay(player, .1, module.Lifetime.Stopping);
                        if (!valid() || player.PlayerLife == 0) return;
                        await SetVaultState(player, vault, 3, valid);
                    }
                    int queuedWaves = 0;
                    previous = AreaTime(player);
                    // All three waves must finish spawning before any
                    // last-kill check can commit; a gap between waves must never look like a completed encounter.
                    while (valid() && player.PlayerLife > 0)
                    {
                        now = AreaTime(player);
                        seconds = Math.Clamp(now - previous, 0, .25); previous = now;
                        if (!player.Paused) queuedWaves += trip.AdvanceFinale(seconds);
                        if (finalWaveWork.IsCompleted)
                        {
                            await finalWaveWork;
                            if (queuedWaves > 0 && !player.Paused)
                            {
                                queuedWaves--;
                                finalWaveWork = SpawnWave();
                                async Task SpawnWave()
                                {
                                    int created = 0;
                                    if (nativeWaves.Length > 0)
                                    {
                                        foreach (var marker in nativeWaves[trip.WavesSpawned])
                                            if (valid() && await TrackEncounterSpawn(marker.Variety, (marker.Site.X, marker.Site.Y),
                                                true, marker.Site.Rotation, marker.Boss ? MonsterRarity.Unique : MonsterRarity.Normal))
                                                created++;
                                    }
                                    else
                                    {
                                        var pack = questPacks[AreaRng(player).Next(questPacks.Length)];
                                        var at = player.Walk.Position(now);
                                        var waveAt = player.Layout.Near((at.X + AreaRng(player).Next(-25, 26), at.Y + AreaRng(player).Next(-25, 26)));
                                        created = await SpawnEncounters([new DelveRailRoute.Encounter(pack.Id, waveAt.X, waveAt.Y, Destination: true)]);
                                    }
                                    if (!valid()) return;
                                    if (created == 0) throw new InvalidOperationException("A Delve final wave spawned no monsters; the checkpoint cannot be saved.");
                                    trip.WaveSpawned();
                                    module.Log($"Delve final wave {trip.WavesSpawned}/{DelveJourney.FinaleWaveCount}, depth {trip.Depth}, level {level}");
                                    if (trip.WavesSpawned == 1 && !ClientHasQuestFlag(player, DelveEncounterStartedFlag))
                                        await SetQuestFlags(player, [DelveEncounterStartedFlag]);
                                }
                            }
                        }
                        bool alive = !trip.DestinationCleared(id => DefenderAlive(area, id));
                        // A menu may pause combat after the last kill. Committing an already won encounter must
                        // still refresh the chart while it is open; no movement or combat advances here.
                        if (!alive)
                        {
                            await CompleteTrip(module, modPlayer, state, trip, level, valid, attempt);
                            if (trip.Completed) { completed = true; _attempts.TryRemove(attempt.Plan.Id, out _); break; }
                        }
                        await AreaDelay(player, 0.2, module.Lifetime.Stopping);
                    }
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Delve trip stopped: {ex.Message}");
        }
        finally
        {
            try { await Task.WhenAll(spawnWork, finalWaveWork); }
            catch (Exception ex) { module.Log($"Delve encounter worker stopped: {ex.Message}"); }
            if (!completed && !trip.Completed && !player.LeavingArea)
                await AbortTrip(module, modPlayer, attempt, player.PlayerLife == 0 ? "player died" : "journey interrupted");
            if (!player.Closed && !player.LeavingArea)
                try { await global::Game.SendWorldRecord(player, state.Crawler, InstanceProtocol.AnimationUpdate(state.Crawler, 0, 0, 1), null); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        }
    }

    async Task CompleteTrip(IModuleContext module, IPlayer modPlayer, State state, DelveJourney trip, byte level, Func<bool> valid, Attempt attempt)
    {
        var player = PlayerOf(modPlayer);
        var reward = attempt.Plan.Reward ? DelveRewards.Current().Roll(trip.Depth, AreaRng(player)) : (Count: 0, Rarity: 0, QuantityPercent: 0d);
        int delveCount = reward.Count > 0 ? Math.Max(1, (int)Math.Round(reward.Count * Math.Max(0, LeagueFor(player).Rules.ItemDropMultiplier))) : 0;
        var drops = Environment.GetEnvironmentVariable("Game_DROPS") == "0" || delveCount <= 0 ? []
            : DropsFor(player).Container(level, delveCount, reward.Rarity, AreaRng(player));
        var groundItems = new List<(uint Id, WorldItemObject Ground)>();
        if (!valid() || player.PlayerLife == 0 || trip.Completed || !trip.Finished
            || !trip.DestinationCleared(id => DefenderAlive(player.Area, id))) return;
        if (!DelveMine.Change(attempt.Account, m => m.Pending?.Id == attempt.Plan.Id ? m.Finish(attempt.Plan.Id) : null)) return;
        RecordDeepestDepth(WorldOf(modPlayer), trip.Depth, CharacterName(player), player.Character.League);
        if (!trip.TryComplete(false)) return;
            // shortcut: exact tier factors are unpublished, replace these estimates when measured.
            double chamberFactor = attempt.Plan.DestinationFeature switch
            {
                >= 14 and <= 17 => 1.5,
                >= 18 and <= 20 => 2.0,
                _ => 1.0,
            };
        uint totalAzurite = attempt.Plan.Reward
            ? (uint)Math.Round((AzuriteBase.Value + Math.Max(0, trip.Depth - 1) * AzuritePerDepth.Value) * chamberFactor)
            : 0u;
        player.Instance.SetState(DestinationFlag(modPlayer));
        var at = state.CrawlerCell;
        for (int i = 0; i < drops.Count; i++)
        {
            double angle = i * 2.399963229728653, radius = 7 + Math.Sqrt(i) * 2;
            var position = player.Layout.Near((at.X + (int)Math.Round(Math.Cos(angle) * radius),
                at.Y + (int)Math.Round(Math.Sin(angle) * radius)));
            var ground = new WorldItemObject(position.X, position.Y, drops[i].Item);
            groundItems.Add((player.Instance.Ground.Add(ground, player), ground));
        }
        // Settle the committed reward before any cosmetic or chart send can fail.
        if (totalAzurite > 0)
            await SpawnAzuriteShards(modPlayer, state, at, totalAzurite, valid);
        await EnsureDestinationLight(modPlayer, state, state.CrawlerCell);

        await CreateCrawlerBody(module, modPlayer, state, state.CrawlerCell.X, state.CrawlerCell.Y, trip.Heading(trip.Length), robot: true);
        await PlayCompletionEffect(modPlayer, state, state.CrawlerCell);
        if (attempt.Plan.Reward && state.MineNodes.Where(n => n.Value.IsNode)
            .OrderBy(n => DelveRailRoute.Distance(state.CrawlerCell, (n.Value.X, n.Value.Y)))
            .FirstOrDefault() is { Key: not 0 } nearest)
            await global::Game.SendWorldRecord(player, nearest.Key,
                InstanceEntities.StateMachineUpdate(nearest.Key, 8, new StateMachineData([1, 0], 0, ["encounter_complete", "encounter_active"])),
                "0x02bc DelveNode encounter_complete=1", valid);
        if (state.Vault is { } vault) await SetVaultState(player, vault, 4, valid);
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete))
            await SetLeagueQuestFlags(player, [Quests.League.DelveEncounterComplete]);
        List<string>? clearSession = null;
        if (ClientHasQuestFlag(player, DelveInProgressFlag)) (clearSession ??= []).Add(DelveInProgressFlag);
        if (ClientHasQuestFlag(player, DelvePathCompleteFlag)) (clearSession ??= []).Add(DelvePathCompleteFlag);
        if (ClientHasQuestFlag(player, DelveEncounterStartedFlag)) (clearSession ??= []).Add(DelveEncounterStartedFlag);
        if (clearSession is not null) await SetQuestFlags(player, clearSession, on: false);
        await PublishIncrementalChart(module, modPlayer, attempt.Plan.Route);
        await modPlayer.Send(InstanceDelve.ChartDelta([.. attempt.Plan.Route.Select(p => p.Wire)]),
            $"0x022c Delve chart delta ({attempt.Plan.Route.Count} point(s) to depth {trip.Depth})");
        await modPlayer.Send(InstanceDelve.EncounterComplete(), "0x022e Delve encounter complete ack");
        await modPlayer.Send(DelveData(modPlayer, flag: 2), "0x0228 Delve completion resource resync (flag=2)");
        foreach (var (id, ground) in groundItems)
        {
            await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), global::Game.GroundBlob(player, id, ground, justDropped: true)), "Delve completion reward", valid);
            await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null, valid);
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} Delve depth {trip.Depth} completed: {groundItems.Count} items, {totalAzurite} azurite shards, +{reward.QuantityPercent}% quantity, +{reward.Rarity}% rarity");
    }

    static async Task<bool> TryPlaceShard(IPlayer modPlayer, State state, (int X, int Y) spot,
        uint value, bool intro, Func<bool> valid)
    {
        var player = PlayerOf(modPlayer);
        var instance = player.Instance;
        uint id = player.TakeObjectId();
        float rot = (float)(AreaRng(player).NextDouble() * Math.PI * 2);
        if (!await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(DelveAzuriteShardObject.MetadataPath),
            new DelveAzuriteShardObject(spot.X, spot.Y, rot).Blob()),
            $"0x02bb DelveAzuriteShard 0x{id:x} (+{value} azurite) at {spot}", valid)) return false;
        lock (state.AzuriteShards)
        {
            if (valid() && ReferenceEquals(instance, player.Instance))
            {
                state.AzuriteShards.Add((id, spot.X, spot.Y, value, intro));
                return true;
            }
        }
        if (Current(player) && ReferenceEquals(instance, player.Instance))
            await RemoveSceneObject(modPlayer, id);
        return false;
    }

    static async Task SpawnAzuriteShards(IPlayer modPlayer, State state, (int X, int Y) centre, uint totalAzurite, Func<bool> valid)
    {
        var player = PlayerOf(modPlayer);
        var rng = AreaRng(player);
        var instance = player.Instance;
        var account = WorldOf(modPlayer).AccountData;
        // Split total Azurite into retail-like 5..10 Azurite physical shards (capped at 24 shards for deep delves).
        int shardCount = (int)Math.Clamp((totalAzurite + 6) / 7, 1, 24);
        uint baseValue = totalAzurite / (uint)shardCount;
        uint remainder = totalAzurite % (uint)shardCount;
        uint remaining = totalAzurite;
        try
        {
            for (int i = 0; i < shardCount && valid(); i++)
            {
                uint value = baseValue + (i < remainder ? 1u : 0u);
                if (value == 0) continue;
                double angle = i * 2.399963229728653 + rng.NextDouble() * 0.4;
                double radius = 6 + (i % 5) * 3.5;
                var spot = player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * radius),
                    centre.Y + (int)Math.Round(Math.Sin(angle) * radius)));
                if (!await TryPlaceShard(modPlayer, state, spot, value, intro: false, valid)) break;
                remaining -= value;
            }
        }
        finally
        {
            // The trip already committed. Only successfully tracked shards can pay out on pickup or exit.
            if (remaining > 0)
            {
                var (_, _, balance) = CommitAzuriteCredit(account, remaining, null, debitIntro: false);
                if (Current(player) && ReferenceEquals(instance, player.Instance))
                {
                    await modPlayer.Send(InstanceDelve.AzuriteChanged(balance), "Delve unplaced shards");
                    await SyncNikoAzuriteFlag(modPlayer);
                }
            }
        }
    }

    static async Task CollectNearbyAzuriteShards(IPlayer modPlayer, State state)
    {
        var player = PlayerOf(modPlayer);
        double now = AreaTime(player);
        var pos = player.Walk.Position(now);
        const double pickupRange = 30.0;
        const int maxPerTick = 3;

        // Finish any in-flight shards whose pull clip has completed: settle speed to 1.0, then remove.
        List<uint>? finished = null;
        lock (state.AzuriteShards)
        {
            for (int i = state.CollectingAzuriteShards.Count - 1; i >= 0; i--)
            {
                if (now >= state.CollectingAzuriteShards[i].FinishAt)
                {
                    (finished ??= []).Add(state.CollectingAzuriteShards[i].Id);
                    state.CollectingAzuriteShards.RemoveAt(i);
                }
            }
        }
        if (finished is not null)
        {
            foreach (uint shardId in finished)
            {
                await global::Game.SendWorldRecord(player, shardId,
                    InstanceProtocol.AnimationUpdate(shardId, 3, speed: 1f),
                    $"0x01b2 DelveAzuriteShard 0x{shardId:x} collection settle 1.0");
                await RemoveSceneObject(modPlayer, shardId);
            }
        }

        List<(uint Id, uint Value, bool IsIntro, float Speed, double FlightSeconds)> collected = [];
        lock (state.AzuriteShards)
        {
            if (state.AzuriteShards.Count == 0) return;
            for (int i = state.AzuriteShards.Count - 1; i >= 0 && collected.Count < maxPerTick; i--)
            {
                var shard = state.AzuriteShards[i];
                double distance = DelveRailRoute.Distance(pos, (shard.X, shard.Y));
                if (distance <= pickupRange)
                {
                    float speed = (float)Math.Clamp(distance / 4.0, 0.5, 8.0);
                    double flight = Math.Clamp(distance / (speed * 20.0), 0.15, 0.40);
                    collected.Add((shard.Id, shard.Value, shard.IsIntro, speed, flight));
                    state.AzuriteShards.RemoveAt(i);
                }
            }
        }
        if (collected.Count == 0) return;
        uint normalAdded = 0, introRequested = 0;
        foreach (var (_, value, isIntro, _, _) in collected)
        {
            if (isIntro) introRequested += value;
            else normalAdded += value;
        }
        var account = WorldOf(modPlayer).AccountData;
        var (introClaimed, totalAdded, finalBalance) = CommitAzuriteCredit(
            account, normalAdded, maxIntroDebit: introRequested, debitIntro: introRequested > 0);
        uint runningBalance = finalBalance - totalAdded;

        uint introRemaining = introClaimed;
        foreach (var (shardId, value, isIntro, speed, flight) in collected)
        {
            uint credited = isIntro ? Math.Min(value, introRemaining) : value;
            if (isIntro) introRemaining -= credited;
            runningBalance += credited;
            await global::Game.SendWorldRecord(player, shardId,
                InstanceProtocol.AnimationUpdate(shardId, 3, speed: speed),
                $"0x01b2 DelveAzuriteShard 0x{shardId:x} collection speed {speed:0.###}");
            lock (state.AzuriteShards) state.CollectingAzuriteShards.Add((shardId, now + flight));
            if (credited > 0)
                await modPlayer.Send(InstanceDelve.AzuriteChanged(runningBalance),
                    $"0x0227 Delve azurite shard (+{credited}) -> {runningBalance}");
        }
        await SyncNikoAzuriteFlag(modPlayer);
    }
}

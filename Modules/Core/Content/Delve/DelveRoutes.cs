using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Core;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadDelveRoutesData()
    {
        DelveMine.LoadDepthScaling();
        DelveTerrain.LoadFeatures();
        CatchupDepths = ClientTables.Table("DelveCatchupDepths").ToDictionary(row => row.Int("Level"), row => row.Int("Depth"));
    }

    static string DestinationFlag(IPlayer player) => $"Delve.Destination.{CharacterName(PlayerOf(player))}";
    sealed class Attempt(DelveMine.Plan plan, ISavedData account)
    {
        public readonly DelveMine.Plan Plan = plan;
        public readonly ISavedData Account = account;
        IPlayer? _player;
        public IPlayer? Player
        {
            get => _player;
            set
            {
                _player = value;
                if (value is not null) TrackAccountData(Account, PlayerOf(value));
            }
        }
        public string Owner = "";
        public volatile bool Cancelled;
        public bool RouteConfirmed;
        public (int X, int Y)? StartCell;
        public readonly HashSet<Player> Departures = [];
        public uint Seed => Plan.SceneSeed == 0 ? DelveTerrain.Seed(Plan.From, Plan.To) : Plan.SceneSeed;
    }
    readonly ConcurrentDictionary<Guid, Attempt> _attempts = new();
    static Dictionary<int, int> CatchupDepths = [];
    static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _charactersWithoutPendingIntro = new(StringComparer.OrdinalIgnoreCase);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISavedData, string> _savedDataAccountKeys = new();
    static int Price(int depth) => DelveMine.Scaling(depth).SulphiteCost;

    internal static void MarkPendingIntroCheckNeeded(ISavedData account, string? accountKey = null)
    {
        if (string.IsNullOrEmpty(accountKey) && _savedDataAccountKeys.TryGetValue(account, out var mapped))
            accountKey = mapped;
        if (!string.IsNullOrEmpty(accountKey))
        {
            _charactersWithoutPendingIntro.TryRemove(accountKey, out _);
            return;
        }
        // Fallback when an unkeyed ISavedData handle is mutated directly without an explicit account key.
        _charactersWithoutPendingIntro.Clear();
    }

    static ISavedData TrackAccountData(ISavedData account, Player player)
    {
        _savedDataAccountKeys.AddOrUpdate(account, PendingIntroAccountKey(player));
        return account;
    }

    static string PendingIntroAccountKey(Player player) =>
        $"{player.Character.Account ?? CharacterName(player)}|{player.Character.League ?? ""}";

    static string? PendingIntroAccountKey(IPlayer? modPlayer) =>
        modPlayer is null ? null : PendingIntroAccountKey(PlayerOf(modPlayer));

    static bool IsCharacterWithoutPendingIntro(Player player) =>
        _charactersWithoutPendingIntro.TryGetValue(PendingIntroAccountKey(player), out var chars)
        && chars.ContainsKey(CharacterIdentity(player));

    static void MarkCharacterWithoutPendingIntro(Player player)
    {
        var chars = _charactersWithoutPendingIntro.GetOrAdd(PendingIntroAccountKey(player),
            static _ => new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase));
        chars.TryAdd(CharacterIdentity(player), 0);
    }

    static void ReleaseCharacterPendingIntroCache(Player player)
    {
        string accountKey = PendingIntroAccountKey(player);
        if (_charactersWithoutPendingIntro.TryGetValue(accountKey, out var chars))
        {
            chars.TryRemove(CharacterIdentity(player), out _);
            if (chars.IsEmpty)
                _charactersWithoutPendingIntro.TryRemove(new KeyValuePair<string, ConcurrentDictionary<string, byte>>(accountKey, chars));
        }
    }

    static string CharacterIdentity(Player player) =>
        player.Character.Id?.ToString("N") ?? CharacterName(player);

    static void PrepareNikoTunnel(IPlayer player)
    {
        if (!PlayerOf(player).Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete)) return;
        var world = WorldOf(player);
        var mine = DelveMine.Load(world.AccountData);
        if (!mine.CanExtendNikoTunnel) return;
        int highest = Math.Max(player.Level, world.GetLeagueCharacters().Select(character => character.Level).DefaultIfEmpty(0).Max());
        int depth = CatchupDepths.GetValueOrDefault(highest);
        if (depth > mine.Current.Depth)
            DelveMine.Change(world.AccountData, current => current.ExtendNikoTunnel(depth), PendingIntroAccountKey(player));
    }

    bool TryActivePending(DelveMine mine, Player player, out DelveMine.Plan plan) =>
        TryActivePending(mine, player, out plan, out _);

    bool TryActivePending(DelveMine mine, Player player, out DelveMine.Plan plan, out Attempt attempt)
    {
        if (mine.Pending is { } pending && _attempts.TryGetValue(pending.Id, out var found)
            && !found.Cancelled
            && found.Seed == player.Seed
            && string.Equals(found.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
        {
            plan = pending;
            attempt = found;
            return true;
        }
        plan = null!;
        attempt = null!;
        return false;
    }

    // Each native window starts at the current checkpoint; only the initial route contains the camp entrance.
    byte MineLevel(IModuleContext module, IPlayer player)
    {
        var real = PlayerOf(player);
        var mine = Mine(module, player);
        bool valid = TryActivePending(mine, real, out var active)
            && ServerLevels.DelveTerrain(real.Seed) is { } loaded
            && DelveTerrain.ContainsConnectedRoute(loaded, active.Route);
        return DelveMine.MonsterLevel(valid ? active.Depth : mine.Current.Depth);
    }

    AreaHeader MineHeader(IModuleContext module, IPlayer player)
    {
        var real = PlayerOf(player);
        var mine = Mine(module, player);
        DelveMine.Plan? activePending = TryActivePending(mine, real, out var active) ? active : null;
        byte level = DelveMine.MonsterLevel(activePending?.Depth ?? mine.Current.Depth);
        byte[]? registered = ServerLevels.DelveTerrain(player.Seed);
        if (registered is null)
        {
            byte[] terrain = activePending?.Terrain is { } pendingTerrain
                ? DelveTerrain.NormalizeFeatureFlags(pendingTerrain)
                : mine.LastScene is { Terrain: { } saved } scene && scene.SceneSeed == player.Seed
                    ? DelveTerrain.NormalizeFeatureFlags(saved)
                    : player.Seed == 1 ? DelveTerrain.InitialWindow(mine) : DelveTerrain.Data(player.Seed);
            ServerLevels.PrepareDelve(player.Seed, level, terrain);
            registered = ServerLevels.DelveTerrain(player.Seed);
            if (registered is null && player.Seed != 1)
            {
                byte fallbackLevel = DelveMine.MonsterLevel(mine.Current.Depth);
                if (ServerLevels.PrepareDelve(player.Seed, fallbackLevel, DelveTerrain.InitialWindow(mine)) is not null)
                {
                    level = fallbackLevel;
                    activePending = null;
                    real.ArriveAt = null;
                }
                registered = ServerLevels.DelveTerrain(player.Seed);
            }
            if (registered is not null)
                real.Use(AreaLayouts.For(InstanceDelve.MineArea, player.Seed));
        }
        if (registered is null || (activePending is not null && !DelveTerrain.ContainsConnectedRoute(registered, activePending.Route)))
        {
            activePending = null;
            real.ArriveAt = null;
            level = DelveMine.MonsterLevel(mine.Current.Depth);
        }
        byte[] baseTerrain = registered ?? DelveTerrain.InitialWindow(mine);
        byte[] perAccount = DelveTerrain.ForAccount(baseTerrain, mine, activePending);
        return new(perAccount, [2]) { Level = level };
    }

    DelveMine Mine(IModuleContext module, IPlayer player)
    {
        var account = WorldOf(player).AccountData;
        var mine = DelveMine.Load(account);
        if (mine.Pending is { } abandoned && !_attempts.ContainsKey(abandoned.Id))
        {
            DelveMine.Change(account, m => m.Pending?.Id == abandoned.Id ? m with { Pending = null } : null,
                PendingIntroAccountKey(player));
            mine = DelveMine.Load(account);
        }
        return mine;
    }

    void RegisterTrips(IModuleContext module)
    {
        module.Lifetime.Own(GameEvents.TransferResolved.Add(module.Manifest.Id, async (player, _, response) =>
        {
            if (response.Ok) return;
            foreach (var attempt in _attempts.Values.Where(a => ReferenceEquals(a.Player, PlayerOf(player))))
                await AbortTrip(module, PlayerOf(player), attempt, "instance transfer failed");
        }));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (Func<Player, string, Task>)(async (leaving, reason) =>
        {
            if (leaving.Layout.Id is HubId or MineId) leaving.Instance.ContentState.TryRemove(SceneKey(leaving), out _);
            ReleaseCharacterPendingIntroCache(leaving);
            var player = PlayerOf(leaving);
            if (_states.TryGetValue(player, out var leavingState))
            {
                await CreditRemainingAzuriteShards(player, leavingState, notifyClient: false);
                lock (leavingState.ActiveFlares) leavingState.ActiveFlares.Clear();
            }
            else
            {
                await ReconcilePendingIntroAzurite(player, maxCredit: null, notifyClient: false);
            }
            foreach (var attempt in _attempts.Values.Where(a => ReferenceEquals(a.Player, player)))
            {
                lock (attempt.Departures) if (attempt.Departures.Contains(PlayerOf(player))) continue;
                await AbortTrip(module, player, attempt, "left the mine");
            }
        }));
        module.Lifetime.Own(module.Lifetime.Stopping.Register(() =>
        {
            foreach (var attempt in _attempts.Values)
            {
                attempt.Cancelled = true;
                DelveMine.Change(attempt.Account, m => m.Pending?.Id == attempt.Plan.Id ? m with { Pending = null } : null,
                    PendingIntroAccountKey(attempt.Player));
            }
        }));
        GameEvents.AreaTick.Add(module.Manifest.Id, (Func<Player, Func<Player, double, Task>?>)(start => (Func<Player, double, Task>?)(!start.Layout.Id.StartsWith("Delve", StringComparison.Ordinal) ? null : async (player, _) =>
        {
            var modPlayer = PlayerOf(player);
            var ready = player;
            if (ready.Connection.PlayerSent && !ready.Closed && !ready.LeavingArea && modPlayer.AreaId is "Delve_Hub" or "Delve_Main")
            {
                // Without DelveOwner the native 0x7b handler opens only the current terrain's local preview in a mine.
                if (!ready.Character.HasQuestFlag("DelveOwner"))
                {
                    await SetQuestFlags(ready, ["DelveOwner"]);
                }
                await SpawnCrawler(module, modPlayer);
                if (!module.Lifetime.IsActive) return;
            }
            if (modPlayer.AreaId != "Delve_Main") return;
            if (_states.TryGetValue(modPlayer, out var areaState))
            {
                if (Volatile.Read(ref areaState.DiscardMonsters).Length != 0
                    || Volatile.Read(ref areaState.DiscardObjects).Length != 0)
                {
                    uint[] monsters, objects;
                    lock (areaState.Attachments)
                    {
                        if (!module.Lifetime.IsActive) return;
                        monsters = areaState.DiscardMonsters;
                        objects = areaState.DiscardObjects;
                        areaState.DiscardMonsters = [];
                        areaState.DiscardObjects = [];
                    }
                    foreach (uint id in monsters) RetireEncounterMonster(player.Area, player.Instance, id);
                    if (Current(player))
                        foreach (uint id in monsters.Concat(objects).Where(id => id != 0))
                            await RemoveSceneObject(modPlayer, id);
                }
                bool publishingOrLiveShards;
                lock (areaState.AzuriteShards)
                    publishingOrLiveShards = areaState.PublishingIntroAzurite
                        || areaState.AzuriteShards.Count > 0
                        || areaState.CollectingAzuriteShards.Count > 0;
                if (!publishingOrLiveShards)
                {
                    if (!IsCharacterWithoutPendingIntro(player))
                    {
                        var mine = MineOf(modPlayer);
                        bool hasPendingProgression = mine.PendingIntroProgressionDepth > 0;
                        bool hasPendingAzurite = mine.PendingIntroAzurite > 0;
                        if (hasPendingProgression)
                            await ReconcilePendingIntroProgression(modPlayer);
                        if (hasPendingAzurite)
                            await ReconcilePendingIntroAzurite(modPlayer, maxCredit: null, notifyClient: true);
                        var after = hasPendingProgression || hasPendingAzurite ? MineOf(modPlayer) : mine;
                        string currentCharacter = CharacterIdentity(player);
                        bool progressionPendingForThisCharacter = after.PendingIntroProgressionDepth > 0
                            && (after.PendingIntroProgressionCharacter is null
                                || string.Equals(after.PendingIntroProgressionCharacter, currentCharacter, StringComparison.OrdinalIgnoreCase));
                        bool leagueFlagPending = after.PendingIntroProgressionDepth > 0
                            && !player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete);
                        if (!progressionPendingForThisCharacter && !leagueFlagPending && after.PendingIntroAzurite == 0)
                            MarkCharacterWithoutPendingIntro(player);
                    }
                }

                await SyncMinerMine(player, areaState);
                await SyncExclamation(modPlayer, areaState);
            }
            if (_states.TryGetValue(modPlayer, out var deadState) && player.PlayerLife == 0
                && (deadState.Journey?.Completed == true || player.Instance.HasState(DestinationFlag(modPlayer))))
                deadState.ResetNeeded = true;
            if (_states.TryGetValue(modPlayer, out var state) && state.ResetNeeded && state.Crawler != 0
                && player.PlayerLife > 0 && Volatile.Read(ref state.TravelInFlight) == 0)
            {
                await ResetScene(module, modPlayer, state); state.ResetNeeded = false;
            }
            if (_states.TryGetValue(modPlayer, out var shardState) && player.PlayerLife > 0 && player.Connection.PlayerSent)
                await CollectNearbyAzuriteShards(modPlayer, shardState);
            foreach (var attempt in _attempts.Values.Where(a => ReferenceEquals(a.Player, modPlayer)))
                if (player.PlayerLife == 0) await AbortTrip(module, modPlayer, attempt, "player died");
        })));
        GameEvents.Drops.Add(module.Manifest.Id, (Action<DropRoll>)(roll =>
        {
            if (roll.ModPlayer.AreaId != "Delve_Main" || !_states.TryGetValue(roll.ModPlayer, out var state) || state.Journey is not { } journey) return;
            var policy = DelveRewards.Current();
            roll.Quantity *= 1 + (journey.Depth - 1L) * policy.QuantityPerDepth / 100;
            roll.Rarity *= 1 + (journey.Depth - 1L) * policy.RarityPerDepth / 100;
        }));
        module.Lifetime.Own(GameEvents.StateBuilding.Add(module.Manifest.Id, (player, json) =>
        {
            if (player.Layout.Hash is not (Hub or InstanceDelve.MineArea)) return;
            var modPlayer = PlayerOf(player); var mine = Mine(module, modPlayer);
            json["delveMine"] = JsonSerializer.SerializeToNode(mine);
            if (_states.TryGetValue(modPlayer, out var state) && state.Journey is { } journey && state.Rail is { } rail)
            {
                var next = journey.At(Math.Min(journey.Length, journey.Travelled + 40)).At;
                int defenders;
                lock (journey.EncounterMonsters)
                    defenders = journey.DestinationMonsters.Count(id => DefenderAlive(player.Area, id));
                json["delveTrip"] = JsonSerializer.SerializeToNode(new { journey.Depth, journey.Travelled, journey.Length,
                    journey.Cost, journey.Charged, journey.Started, journey.Completed, FinishDefendersAlive = defenders,
                    ZoneMonsterLevel = DelveMine.MonsterLevel(journey.Depth), journey.WavesScheduled, journey.WavesSpawned, journey.FinaleElapsed,
                    Crawler = new[] { state.CrawlerCell.X, state.CrawlerCell.Y },
                    Start = new[] { rail.Points[0].X, rail.Points[0].Y }, End = new[] { rail.Points[^1].X, rail.Points[^1].Y },
                    Next = new[] { next.X, next.Y } });
            }
        }));
    }

    async Task AbortTrip(IModuleContext module, IPlayer modPlayer, Attempt attempt, string reason, bool tearDownScene = true)
    {
        if (!_attempts.TryRemove(attempt.Plan.Id, out _)) return;
        attempt.Cancelled = true;
        try
        {
            DelveMine.Change(attempt.Account, m => m.Pending?.Id == attempt.Plan.Id ? m with { Pending = null } : null,
                PendingIntroAccountKey(modPlayer));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            module.Log($"Delve abort pending-clear failed for {attempt.Plan.Id}: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}");
        }
        if (tearDownScene)
        {
            var player = PlayerOf(modPlayer);
            var area = player.Area;
            var instance = player.Instance;
            bool Open() => module.Lifetime.IsActive && !player.Closed && !player.LeavingArea
                && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance);
            if (_states.TryGetValue(modPlayer, out var state))
            {
                uint[] monsters = [];
                if (state.Journey is { } journey)
                {
                    lock (journey.EncounterMonsters) monsters = [.. journey.EncounterMonsters];
                    foreach (uint id in monsters) RetireEncounterMonster(area, instance, id);
                }
                uint[] allPendingMonsters, allPendingObjects;
                lock (state.Attachments)
                {
                    state.ResetNeeded = true;
                    state.Journey = null;
                    uint[] trail = state.DestinationLight != 0 && !state.Trail.Contains(state.DestinationLight)
                        ? [.. state.Trail, state.DestinationLight]
                        : [.. state.Trail];
                    state.DestinationLight = 0;
                    state.Trail.Clear();
                    var vault = state.Vault;
                    state.Vault = null;
                    uint triggerId = state.StartTrigger;
                    Interlocked.Increment(ref state.StartTriggerGen);
                    state.StartTrigger = 0;
                    state.StartTriggerAt = null;
                    allPendingMonsters = [.. monsters.Where(id => id != 0).Distinct()];
                    allPendingObjects = [.. trail
                        .Concat(vault is not null ? [vault.Id] : [])
                        .Concat(triggerId != 0 ? [triggerId] : [])
                        .Where(id => id != 0).Distinct()];
                    if (allPendingMonsters.Length != 0)
                        state.PendingAbortMonsters = [.. state.PendingAbortMonsters.Concat(allPendingMonsters).Distinct()];
                    if (allPendingObjects.Length != 0)
                        state.PendingAbortObjects = [.. state.PendingAbortObjects.Concat(allPendingObjects).Distinct()];
                }
                await DrainPendingAsync(module, modPlayer, player, area, instance, state,
                    allPendingMonsters, allPendingObjects,
                    () =>
                    {
                        ClearAllTrailLights(player, state);
                        ResetDarknessState(player, state, clearBuffs: Open());
                    });
            }
            if (Open() && player.Connection.PlayerSent)
            {
                List<string>? clearSession = null;
                if (ClientHasQuestFlag(player, DelveInProgressFlag)) (clearSession ??= []).Add(DelveInProgressFlag);
                if (ClientHasQuestFlag(player, DelvePathCompleteFlag)) (clearSession ??= []).Add(DelvePathCompleteFlag);
                if (ClientHasQuestFlag(player, DelveEncounterStartedFlag)) (clearSession ??= []).Add(DelveEncounterStartedFlag);
                if (clearSession is not null) await SetQuestFlags(player, clearSession, on: false);
            }
        }
        module.Log($"Delve attempt {attempt.Plan.Id} reset to saved checkpoint: {reason}");
    }

    static async Task ResetScene(IModuleContext module, IPlayer modPlayer, State state,
        bool forceStart = false, bool skipTeleportIfNear = false)
    {
        var player = PlayerOf(modPlayer);
        var area = player.Area;
        var instance = player.Instance;
        if ((state.Rail ??= DelveRailRoute.Load(modPlayer.AreaId, player.Seed)) is not { } rail) return;
        await RemoveVaultEncounter(modPlayer, state);
        if (state.AzuriteController != 0 && state.AzuriteState is 2 or 3)
        {
            await global::Game.SendWorldRecord(modPlayer, state.AzuriteController,
                InstanceEntities.TransitionableUpdate(state.AzuriteController, 5, 1), "0x02bc Azurite1_Q controller reset to 1");
            foreach (uint spawner in state.AzuriteSpawners)
                await global::Game.SendWorldRecord(modPlayer, spawner, InstanceEntities.TransitionableUpdate(spawner, 3, 1),
                    "0x02bc AzuriteSpawnerEffect reset to 1");
            foreach (uint vein in state.AzuriteVeins)
                await global::Game.SendWorldRecord(modPlayer, vein, InstanceEntities.TransitionableUpdate(vein, 8, 2),
                    "0x02bc DelveAzuriteVein reset to 2");
            state.AzuriteState = 1;
        }
        uint[] trailIds;
        lock (state.Attachments)
        {
            if (state.Trail.Contains(state.DestinationLight)) state.DestinationLight = 0;
            trailIds = [.. state.Trail.Where(id => id != 0).Distinct()];
            state.Trail.Clear();
            if (trailIds.Length != 0)
                state.PendingAbortObjects = [.. state.PendingAbortObjects.Concat(trailIds).Distinct()];
        }
        await DrainPendingAsync(module, modPlayer, player, area, instance, state,
            [], trailIds, () => ClearAllTrailLights(player, state));
        uint[] flareIds;
        lock (state.ActiveFlares) { flareIds = [.. state.ActiveFlares]; state.ActiveFlares.Clear(); }
        foreach (uint id in flareIds)
        {
            UnregisterFlareLight(player, state, id);
            await RemoveSceneObject(modPlayer, id);
        }
        ResetDarknessState(player, state, clearBuffs: true);
        await CreditRemainingAzuriteShards(modPlayer, state, notifyClient: true);
        bool completed = !forceStart && (state.Journey?.Completed == true || player.Instance.HasState(DestinationFlag(modPlayer)));
        var start = completed ? rail.Points[^1] : rail.Points[0];
        if (completed) await EnsureDestinationLight(modPlayer, state, start);
        foreach (uint id in CrawlerObjects(state))
            await global::Game.SendWorldRecord(modPlayer, id, InstanceProtocol.Teleport(id, start.X, start.Y, worldZ: InstanceProtocol.FollowTerrainZ));
        state.CrawlerCell = start;
        var pos = player.Walk.Position(AreaTime(player));
        if (!skipTeleportIfNear || DelveRailRoute.Distance(pos, start) > 45)
        {
            Interlocked.Increment(ref player.ActionCount);
            await global::Game.FadeTeleportPlayer(player, player.Layout.Near((start.X + 10, start.Y)), "Delve scene reset");
        }
        await global::Game.SendWorldRecord(modPlayer, state.Crawler, InstanceProtocol.AnimationUpdate(state.Crawler, 0, 0, 1));
        if (forceStart) return; // StartTrip removes any parked blockers before the Crawler moves.
        var presentation = new DelveJourney(rail.Points, 0);
        await BlockCrawler(module, modPlayer, state, start.X, start.Y, presentation.Heading(completed ? presentation.Length : 0));
    }

    async Task TransferChunk(IModuleContext module, IPlayer modPlayer, Attempt attempt)
    {
        var player = PlayerOf(modPlayer);
        lock (attempt.Departures) attempt.Departures.Add(player);
        await ChangeArea(player,
            new PendingTransfer(InstanceDelve.MineArea, 0, true, AtSpawn: attempt.StartCell is null, ArriveAt: attempt.StartCell)
            { Seed = attempt.Seed, TransitionType = InstanceTransfer.TransitionWaypoint }, "Delve route segment");
        if (!player.LeavingArea) await AbortTrip(module, modPlayer, attempt, "departure refused");
    }

    static async Task CreditRemainingAzuriteShards(IPlayer modPlayer, State state, bool notifyClient)
    {
        (uint Id, int X, int Y, uint Value, bool IsIntro)[] leftover;
        uint[] inFlight;
        lock (state.AzuriteShards)
        {
            leftover = state.AzuriteShards.Count > 0 ? [.. state.AzuriteShards] : [];
            state.AzuriteShards.Clear();
            inFlight = state.CollectingAzuriteShards.Count > 0 ? [.. state.CollectingAzuriteShards.Select(static s => s.Id)] : [];
            state.CollectingAzuriteShards.Clear();
        }
        uint normalAdded = 0;
        foreach (var shard in leftover)
            if (!shard.IsIntro) normalAdded += shard.Value;
        var account = WorldOf(modPlayer).AccountData;
        var (_, effectiveAdded, finalBalance) = CommitAzuriteCredit(account, normalAdded, maxIntroDebit: null,
            accountKey: PendingIntroAccountKey(modPlayer));
        if (leftover.Length == 0 && inFlight.Length == 0 && effectiveAdded == 0) return;
        var player = PlayerOf(modPlayer);
        if (!player.Closed)
        {
            foreach (uint id in inFlight) await RemoveSceneObject(modPlayer, id);
            foreach (var shard in leftover) await RemoveSceneObject(modPlayer, shard.Id);
        }
        if (notifyClient && !player.Closed && !player.LeavingArea && effectiveAdded > 0)
            await modPlayer.Send(InstanceDelve.AzuriteChanged(finalBalance),
                $"0x0227 Delve auto-credited {leftover.Length} remaining azurite shard(s) (+{effectiveAdded}) -> {finalBalance}");
        await SyncNikoAzuriteFlag(modPlayer);
    }

    /// <summary>Atomically debits up to <paramref name="maxIntroDebit"/> from <c>PendingIntroAzurite</c> (when requested)
    /// and credits <paramref name="normalAdded"/> + the debited intro amount to <c>DelveEquipment.Azurite</c> inside one
    /// <see cref="Saves.Atomically{T}"/> transaction so a failed second write can never lose pending Azurite.</summary>
    static (uint IntroClaimed, uint TotalAdded, uint FinalBalance) CommitAzuriteCredit(
        ISavedData account, uint normalAdded, uint? maxIntroDebit, bool debitIntro = true, string? accountKey = null)
    {
        return Saves.Atomically(() =>
        {
            uint introClaimed = 0;
            if (debitIntro && (maxIntroDebit is null || maxIntroDebit.Value > 0))
            {
                DelveMine.Change(account, m =>
                {
                    if (m.PendingIntroAzurite == 0) return null;
                    introClaimed = maxIntroDebit is { } cap
                        ? Math.Min(m.PendingIntroAzurite, cap)
                        : m.PendingIntroAzurite;
                    return introClaimed == 0
                        ? null
                        : m with { PendingIntroAzurite = m.PendingIntroAzurite - introClaimed };
                }, accountKey);
            }
            uint totalAdded = normalAdded + introClaimed;
            uint finalBalance = Equipment(account).Azurite;
            if (totalAdded > 0)
                ChangeEquipment(account, p =>
                {
                    finalBalance = p.Azurite + totalAdded;
                    return p with { Azurite = finalBalance };
                });
            return (introClaimed, totalAdded, finalBalance);
        });
    }

    static async Task ReconcilePendingIntroProgression(IPlayer modPlayer)
    {
        var account = WorldOf(modPlayer).AccountData;
        var mine = DelveMine.Load(account);
        int pendingDepth = mine.PendingIntroProgressionDepth;
        if (pendingDepth <= 0) return;
        var player = PlayerOf(modPlayer);
        if (player.Closed || player.LeavingArea) return;
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete))
            await SetLeagueQuestFlags(player, [Quests.League.DelveEncounterComplete]);
        string currentCharacter = CharacterIdentity(player);
        string? pendingCharacter = mine.PendingIntroProgressionCharacter;
        if (pendingCharacter is not null && !string.Equals(pendingCharacter, currentCharacter, StringComparison.OrdinalIgnoreCase))
            return;
        string accountKey = PendingIntroAccountKey(player);
        int legacyDepth = int.TryParse(WorldOf(modPlayer).AccountData.Get(DepthKey), out _)
            ? 0 : ReadBestLegacyDepth(currentCharacter, player.Character.League);
        Saves.Atomically(() =>
        {
            int depthToApply = 0;
            bool cleared = DelveMine.Change(account, m =>
            {
                if (m.PendingIntroProgressionDepth <= 0) return null;
                if (m.PendingIntroProgressionCharacter is { } owner
                    && !string.Equals(owner, currentCharacter, StringComparison.OrdinalIgnoreCase))
                    return null;
                depthToApply = m.PendingIntroProgressionDepth;
                return m with { PendingIntroProgressionDepth = 0, PendingIntroProgressionCharacter = null };
            }, accountKey);
            if (cleared && depthToApply > 0)
                RecordDeepestDepthWithLegacy(WorldOf(modPlayer), depthToApply, legacyDepth);
            return cleared;
        });

    }

    static async Task ReconcilePendingIntroAzurite(IPlayer modPlayer, uint? maxCredit, bool notifyClient)
    {
        var account = WorldOf(modPlayer).AccountData;
        var (credited, _, finalBalance) = CommitAzuriteCredit(account, normalAdded: 0, maxIntroDebit: maxCredit,
            accountKey: PendingIntroAccountKey(modPlayer));

        if (credited == 0) return;
        var player = PlayerOf(modPlayer);
        if (notifyClient && !player.Closed && !player.LeavingArea)
            await modPlayer.Send(InstanceDelve.AzuriteChanged(finalBalance),
                $"0x0227 Delve reconciled pending intro azurite (+{credited}) -> {finalBalance}");
        await SyncNikoAzuriteFlag(modPlayer);
    }

}

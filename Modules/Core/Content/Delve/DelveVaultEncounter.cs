using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    const string VaultType = "Metadata/Terrain/Leagues/Delve/Objects/EncounterControlObjects/AzuriteEncounterControllerTier2";
    // EncounterControllerBase contributes the first five components. Tier2 adds the four-state Transitionable.
    static readonly string[] VaultComponents = ["Positioned", "BaseEvents", "Animated", "StateMachine", "InteractionAction", "Transitionable"];

    sealed record VaultEncounter(uint Id, (int X, int Y) Cell, byte Transition, Func<bool> Current)
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    static bool IsAzuriteVault(byte feature) => feature is >= 14 and <= 17;

    static PlacedTileObject? VaultSite(ServerLevels.Level? scene, (int X, int Y) end) =>
        scene?.RoomObjects.Where(o => o.Type == VaultType)
            .MinBy(o => DelveRailRoute.Distance(end, (o.X, o.Y)));

    static async Task<VaultEncounter> OpenVaultEncounter(IPlayer modPlayer, State state, (int X, int Y) end, Func<bool> valid)
    {
        var player = PlayerOf(modPlayer);
        var site = VaultSite(ServerLevels.For(player.Layout.Id, player.Seed), end)
            ?? throw new InvalidOperationException("The Azurite Vault has no authored encounter controller.");
        var components = QuestObjectTypes.Find(VaultType)?.Components ?? VaultComponents;
        int transition = QuestObject.TransitionableIndex(components);
        if (transition < 0 || !QuestObject.CanSerialize(components, haveStateMachine: true))
            throw new InvalidOperationException("The Azurite Vault controller layout is unsupported.");

        var vault = new VaultEncounter(player.TakeObjectId(), (site.X, site.Y), (byte)transition,
            () => valid() && player.PlayerLife > 0);
        var controller = new QuestObject(site.X, site.Y, components, site.Rotation,
            float.IsFinite(site.Z) ? site.Z : null, TransitionState: 2)
        {
            InteractionFlags = 1,
            StateMachine = new StateMachineData([], 0),
        };
        state.Vault = vault;
        if (!await global::Game.SendWorldCreate(player, vault.Id, InstanceEntities.CreateObject(vault.Id,
                InstanceEntities.ObjectTypeHash(VaultType), controller.Blob()), "Delve Vault ready", valid))
            throw new InvalidOperationException("The Azurite Vault controller did not enter the instance.");
        await global::Game.SendWorldRecord(player, vault.Id, InstanceProtocol.EnterWakeZone(vault.Id), null, valid);
        return vault;
    }

    static Task SetVaultState(Player player, VaultEncounter vault, byte phase, Func<bool> valid) =>
        global::Game.SendWorldRecord(player, vault.Id, InstanceEntities.TransitionableUpdate(vault.Id, vault.Transition, phase),
            $"Delve Vault state {phase}", valid);

    static async Task RemoveVaultEncounter(IPlayer modPlayer, State state)
    {
        var vault = state.Vault;
        state.Vault = null;
        var player = PlayerOf(modPlayer);
        if (vault is not null && !player.Closed && !player.LeavingArea)
            await RemoveSceneObject(modPlayer, vault.Id);
    }

    const string AzuriteControllerPath = "Metadata/Terrain/Leagues/Delve/Objects/EncounterControlObjects/AzuriteEncounterControllerQuest";
    const string AzuriteSpawnerPath = "Metadata/Terrain/Leagues/Delve/Objects/EncounterSpawners/AzuriteSpawnerEffect";
    const string AzuriteVeinQuestPath = "Metadata/Chests/DelveChests/DelveAzuriteVeinEncounterQuest";
    const string AzuriteVeinNoDropsPath = "Metadata/Chests/DelveChests/DelveAzuriteVeinEncounterNoDrops";
    static readonly string[] AzuriteControllerComponents = ["Positioned", "BaseEvents", "Animated", "StateMachine", "InteractionAction", "Transitionable"];
    static readonly string[] AzuriteSpawnerComponents = ["Positioned", "BaseEvents", "Animated", "Transitionable"];
    static readonly string[] AzuriteVeinComponents = ["Positioned", "BaseEvents", "Animated", "Chest", "Stats", "ObjectMagicProperties", "InteractionAction", "StateMachine", "Transitionable"];

    async Task EnsureAzuriteOneQ(IModuleContext module, IPlayer modPlayer, State state, bool reset)
    {
        if (state.AzuriteController != 0 && !reset) return;
        var player = PlayerOf(modPlayer);
        var objects = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects ?? [];
        var site = objects.FirstOrDefault(o => o.Type == AzuriteControllerPath);
        if (site is null) return;
        if (reset)
        {
            state.AzuriteController = 0;
            state.AzuriteNode = 0;
            state.AzuriteSpawners.Clear();
            state.AzuriteVeins.Clear();
        }
        bool completed = player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete);
        foreach (var o in objects.Where(o => o.Type == AzuriteSpawnerPath))
        {
            uint id = player.TakeObjectId();
            var obj = new QuestObject(o.X, o.Y, AzuriteSpawnerComponents, o.Rotation,
                Model: string.IsNullOrWhiteSpace(o.Model) ? null : o.Model, TransitionState: (byte)(completed ? 3 : 1)) { Awake = true };
            await global::Game.SendWorldCreate(player, id,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(AzuriteSpawnerPath), obj.Blob()),
                $"0x02bb AzuriteSpawnerEffect 0x{id:x} at ({o.X}, {o.Y}) state {(completed ? 3 : 1)}");
            state.AzuriteSpawners.Add(id);
        }
        {
            uint id = player.TakeObjectId();
            var obj = new QuestObject(site.X, site.Y, AzuriteControllerComponents, site.Rotation,
                Model: string.IsNullOrWhiteSpace(site.Model) ? null : site.Model, TransitionState: (byte)(completed ? 4 : 1))
            {
                Awake = true, InteractionFlags = 1, StateMachine = new StateMachineData([], 0),
            };
            await global::Game.SendWorldCreate(player, id,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(AzuriteControllerPath), obj.Blob()),
                $"0x02bb AzuriteEncounterControllerQuest 0x{id:x} at ({site.X}, {site.Y}) state {(completed ? 4 : 1)}");
            state.AzuriteController = id;
            state.AzuriteControllerCell = (site.X, site.Y);
        }
        foreach (var o in objects.Where(o => o.Type is AzuriteVeinQuestPath or AzuriteVeinNoDropsPath))
        {
            uint id = player.TakeObjectId();
            var obj = new QuestObject(o.X, o.Y, AzuriteVeinComponents, o.Rotation,
                Model: string.IsNullOrWhiteSpace(o.Model) ? null : o.Model, TransitionState: (byte)(completed ? 3 : 2))
            {
                Awake = true, StateMachine = new StateMachineData([0], 0, ["delve_chest_open"]),
            };
            await global::Game.SendWorldCreate(player, id,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(o.Type), obj.Blob()),
                $"0x02bb {o.Type.Split('/')[^1]} 0x{id:x} at ({o.X}, {o.Y}) state {(completed ? 3 : 2)}");
            state.AzuriteVeins.Add(id);
        }
        if (state.MineNodes.Count > 0)
        {
            var nearest = state.MineNodes.OrderBy(n => DelveRailRoute.Distance((site.X, site.Y), (n.Value.X, n.Value.Y))).First();
            if (nearest.Value.IsNode)
                state.AzuriteNode = nearest.Key;
        }
        state.AzuriteState = completed ? 4 : 1;
    }

    async Task<bool> RunAzuriteOneQ(IModuleContext module, IPlayer modPlayer, State state, DelveRailRoute rail,
        DelveJourney trip, Attempt attempt, Func<bool> valid)
    {
        var player = PlayerOf(modPlayer);
        if (state.AzuriteController == 0) return false;
        if (state.AzuriteState == 1)
        {
            state.AzuriteState = 2;
            await global::Game.SendWorldRecord(player, state.AzuriteController,
                InstanceEntities.TransitionableUpdate(state.AzuriteController, 5, 2),
                "0x02bc Azurite1_Q controller state 1->2 on Crawler arrival");
            await global::Game.SendWorldRecord(player, state.Crawler,
                InstanceDelve.DelveRobotLightUpdate(state.Crawler, 100f),
                "0x02bc Delve Crawler light radius 60->100");
            state.CrawlerLightRadius = 100;
            if (!ClientHasQuestFlag(player, DelvePathCompleteFlag))
                await SetQuestFlags(player, [DelvePathCompleteFlag]);
        }
        while (valid() && player.PlayerLife > 0 && state.AzuriteState == 2)
            await AreaDelay(player, 0.1);
        if (!valid() || player.PlayerLife == 0 || state.AzuriteState < 3) return false;
        var scene = ServerLevels.For(player.Layout.Id, player.Seed);
        var waves = AzuriteWaves(scene, rail.DestinationRoom, trip.Depth);
        var ids = new List<uint>();
        var level = trip.Depth <= 0 ? (byte)1 : DelveMine.MonsterLevel(trip.Depth);
        var area = player.Area;
        var instance = player.Instance;
        async Task<uint> SpawnWave(MonsterCatalog.Variety variety, MonsterRarity rarity, int x, int y, float rotation)
        {
            if (!valid() || player.PlayerLife == 0) return 0;
            uint id = await global::Game.SpawnMonster(player, variety, level, rarity, x, y,
                rotation: rotation, extraMods: null);
            if (id == 0) return 0;
            if (!valid() || player.PlayerLife == 0)
            {
                if (area.Monsters.Remove(id, out var retired) || area.DormantMonsters.Remove(id, out retired))
                {
                    retired.Life = 0;
                    retired.Dead = true;
                    retired.ActionGeneration++;
                }
                instance.World.MonsterOrigins.TryRemove(id, out _);
                if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance))
                    await RemoveSceneObject(modPlayer, id);
                return 0;
            }
            trip.EncounterMonsters.Add(id);
            trip.DestinationMonsters.Add(id);
            return id;
        }
        for (int w = 0; w < DelveJourney.FinaleWaveCount; w++)
        {
            if (!valid() || player.PlayerLife == 0) return false;
            int waveSpawned = 0;
            if (waves.Length > 0)
            {
                foreach (var marker in waves[w])
                {
                    if (!valid() || player.PlayerLife == 0) return false;
                    if (!marker.Variety.Supported) continue;
                    uint id = await SpawnWave(marker.Variety, marker.Boss ? MonsterRarity.Unique : MonsterRarity.Normal,
                        marker.Site.X, marker.Site.Y, marker.Site.Rotation);
                    if (id == 0 && (!valid() || player.PlayerLife == 0)) return false;
                    if (id != 0) { ids.Add(id); waveSpawned++; }
                }
            }
            else
            {
                string packId = w % 2 == 0 ? "delve-azurite-weta-pack" : "delve-azurite-spider-pack";
                if (Packs.Find(packId) is { } pack)
                    for (int n = 0; n < 3; n++)
                    {
                        if (!valid() || player.PlayerLife == 0) return false;
                        var at = player.Layout.Near((state.AzuriteControllerCell.X + AreaRng(player).Next(-60, 61),
                            state.AzuriteControllerCell.Y + AreaRng(player).Next(-60, 61)));
                        if (Monsters.Find(pack.PickVariety(AreaRng(player)).ToString()) is { Supported: true } variety)
                        {
                            uint id = await SpawnWave(variety, MonsterRarity.Normal, at.X, at.Y, 0f);
                            if (id == 0 && (!valid() || player.PlayerLife == 0)) return false;
                            if (id != 0) { ids.Add(id); waveSpawned++; }
                        }
                    }
            }
            if (!valid() || player.PlayerLife == 0) return false;
            if (waveSpawned == 0 && (waves.Length == 0 || waves[w].Length > 0)) return false;
            if (w < DelveJourney.FinaleWaveCount - 1) await AreaDelay(player, 0.8);
        }

        if (ids.Count == 0) return false;
        while (valid() && player.PlayerLife > 0
            && (ids.Any(id => player.Area.Monsters.TryGetValue(id, out var m) ? (!m.Dead && m.Life > 0) : player.Area.DormantMonsters.ContainsKey(id))
                || trip.DestinationMonsters.Any(id => player.Area.Monsters.TryGetValue(id, out var m) ? (!m.Dead && m.Life > 0) : player.Area.DormantMonsters.ContainsKey(id))))
            await AreaDelay(player, 0.2);
        if (!valid() || player.PlayerLife == 0) return false;
        if (!_attempts.TryGetValue(attempt.Plan.Id, out var active) || !ReferenceEquals(active, attempt)) return false;
        const uint introAzuriteTotal = 15 * 2;
        string earningCharacter = CharacterIdentity(player);
        string accountKey = PendingIntroAccountKey(player);
        if (!DelveMine.Change(attempt.Account, m => m.Pending?.Id == attempt.Plan.Id
            ? m.Finish(attempt.Plan.Id) with
            {
                PendingIntroAzurite = m.PendingIntroAzurite + introAzuriteTotal,
                PendingIntroProgressionDepth = Math.Max(m.PendingIntroProgressionDepth, trip.Depth),
                PendingIntroProgressionCharacter = earningCharacter,
            } : null, accountKey))
        {
            state.Journey = null;
            _attempts.TryRemove(attempt.Plan.Id, out _);
            return false;
        }
        lock (state.AzuriteShards) state.PublishingIntroAzurite = true;
        try
        {
            state.AzuriteState = 4;
            await global::Game.SendWorldRecord(player, state.AzuriteController,
                InstanceEntities.TransitionableUpdate(state.AzuriteController, 5, 4),
                "0x02bc Azurite1_Q controller state 3->4 on clear");
            foreach (uint spawner in state.AzuriteSpawners)
                await global::Game.SendWorldRecord(player, spawner, InstanceEntities.TransitionableUpdate(spawner, 3, 3),
                    "0x02bc AzuriteSpawnerEffect 2->3 on clear");
            foreach (uint vein in state.AzuriteVeins)
            {
                await global::Game.SendWorldRecord(player, vein, InstanceEntities.TransitionableUpdate(vein, 8, 3),
                    "0x02bc DelveAzuriteVein transition 2->3 on clear");
                await global::Game.SendWorldRecord(player, vein,
                    InstanceEntities.StateMachineUpdate(vein, 7, new StateMachineData([1], 0, ["delve_chest_open"])),
                    "0x02bc DelveAzuriteVein delve_chest_open=1 on clear");
            }
            if (state.AzuriteNode != 0)
                await global::Game.SendWorldRecord(player, state.AzuriteNode,
                    InstanceEntities.StateMachineUpdate(state.AzuriteNode, 8,
                        new StateMachineData([1, 0], 0, ["encounter_complete", "encounter_active"])),
                    "0x02bc DelveNode encounter_complete=1");
            await SetLeagueQuestFlags(player, [Quests.League.DelveEncounterComplete]);
            Saves.Atomically(() =>
            {
                WorldOf(modPlayer).CharacterData.Change(DepthKey,
                    text => Math.Max(int.TryParse(text, out int deepest) ? deepest : 0, trip.Depth).ToString());
                DelveMine.Change(attempt.Account, m => m.PendingIntroProgressionDepth > 0
                    && (m.PendingIntroProgressionCharacter is null
                        || string.Equals(m.PendingIntroProgressionCharacter, earningCharacter, StringComparison.OrdinalIgnoreCase))
                    ? m with { PendingIntroProgressionDepth = 0, PendingIntroProgressionCharacter = null } : null, accountKey);
                return true;
            });

            player.Instance.SetState(DestinationFlag(modPlayer));
            List<string>? clear = null;
            if (ClientHasQuestFlag(player, DelveInProgressFlag)) (clear ??= []).Add(DelveInProgressFlag);
            if (ClientHasQuestFlag(player, DelvePathCompleteFlag)) (clear ??= []).Add(DelvePathCompleteFlag);
            if (ClientHasQuestFlag(player, DelveEncounterStartedFlag)) (clear ??= []).Add(DelveEncounterStartedFlag);
            if (clear is not null) await SetQuestFlags(player, clear, on: false);
            await PublishIncrementalChart(module, modPlayer, attempt.Plan.Route);
            await modPlayer.Send(InstanceDelve.ChartDelta([.. attempt.Plan.Route.Select(p => p.Wire)]),
                $"0x022c Delve chart delta ({attempt.Plan.Route.Count} point(s) to depth {trip.Depth})");
            await modPlayer.Send(InstanceDelve.EncounterComplete(), "0x022e Delve encounter complete ack");
            await modPlayer.Send(DelveData(modPlayer, flag: 2), "0x0228 Delve completion resource resync (flag=2)");
            await SpawnAzuriteShardsFixed(modPlayer, state, player.Layout.Near(state.AzuriteControllerCell), 15, 2, valid);
        }
        finally
        {
            lock (state.AzuriteShards) state.PublishingIntroAzurite = false;
        }
        state.Journey = null;
        _attempts.TryRemove(attempt.Plan.Id, out _);
        return true;
    }

    async Task SpawnAzuriteShardsFixed(IPlayer modPlayer, State state, (int X, int Y) centre, int count, uint value, Func<bool> valid)
    {
        var player = PlayerOf(modPlayer);
        var rng = AreaRng(player);
        int spawned = 0;
        for (int i = 0; i < count; i++)
        {
            if (!valid()) break;
            double angle = i * 2.399963229728653 + rng.NextDouble() * 0.4;
            double radius = 8 + (i % 5) * 3.5;
            var spot = player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * radius),
                centre.Y + (int)Math.Round(Math.Sin(angle) * radius)));
            uint shardId = player.TakeObjectId();
            float rot = (float)(rng.NextDouble() * Math.PI * 2);
            await global::Game.SendWorldCreate(player, shardId, InstanceEntities.CreateObject(shardId,
                InstanceEntities.ObjectTypeHash(DelveAzuriteShardObject.MetadataPath),
                new DelveAzuriteShardObject(spot.X, spot.Y, rot).Blob()),
                $"0x02bb DelveAzuriteShard 0x{shardId:x} (+{value} azurite) at {spot}", valid);
            lock (state.AzuriteShards) state.AzuriteShards.Add((shardId, spot.X, spot.Y, value, true));
            spawned++;
        }
        uint remaining = (uint)(count - spawned) * value;
        if (remaining > 0)
            await ReconcilePendingIntroAzurite(modPlayer, remaining, notifyClient: true);
    }
}

using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>
/// Elder Guardian maps (Mods <c>MapElderContainsBoss1..4</c>: <c>map_elder_boss_variation</c> 1 Enslaver, 2 Eradicator,
/// 3 Constrictor, 4 Purifier, the ElderGuardians rows in order). When the map's last boss dies, the Elder comes for it:
/// <list type="bullet">
/// <item>the boss's Elder clone (ElderMapBossOverride, the area's Bosses in the same order; BaseMonsterTypeIndex
/// <c>ElderBossClone</c>: NoAi, cannot be damaged, hidden) stands where the boss fell, its corpse gone;</item>
/// <item><c>ElderAbsorb</c> (MiscObjects 926, the Elder's model) plays <c>entrance</c> at speed 1.3 from its creation
/// (ElderAbsorb.ot <c>on_initial_position_set</c>); its <c>contact</c> event is at 6.45 s, so 4.96 s of area time;</item>
/// <item>the clone steps its Transitionable (ElderBossClone.ot <c>on_transition</c>: affecting_target.epk) and is taken;</item>
/// <item><c>ElderPortal</c> (MiscObjects 930, PortalTransition, 3 states: 1 closed, 2 opening, 3 targetable) opens on the
/// spot and leads to one of the guardian's three arenas (ElderBossArenas rows whose second column is the variation:
/// MapWorldsElder_Sceptre/Tower/Refinery for the Eradicator), with a shared return portal there.</item>
/// </list>
/// The scene is driven by any live player in the map instance (another party member takes over if the trigger leaves),
/// and its state is persisted in <see cref="InstanceState.ContentState"/> so a module reload retries the scene instead
/// of leaving a dead map with a half-created portal.
/// </summary>
public static partial class Game
{
    const string ElderMapSceneDone = "ElderGuardianMap.Scene";
    const string ElderMapSavedKey = "ElderGuardianMap.Run";
    internal const string ElderArenaContentKey = "ElderGuardianArena";
    // The extra Watcher's Eye chance the opening player's atlas map held, carried into the arena run's ContentData.
    internal const string ElderArenaWatchersEyeKey = "ElderGuardianArenaWatchersEyeChance";
    const string ElderAbsorbType = "Metadata/Monsters/ElderBosses/ElderAbsorb";
    const string ElderPortalType = "Metadata/MiscellaneousObjects/ElderPortal";
    const string ElderPortalModel = "Metadata/Effects/Environment/AoW/Elder/Elder_portal/Elder_portal.ao";
    // ElderPortal components: Positioned, BaseEvents, Animated, AreaTransition, Stats, ObjectMagicProperties, MinimapIcon,
    // InteractionAction, Transitionable (the same nine IncursionPortal1 reads: IncursionWire.PortalTransitionable).
    const byte ElderPortalTransitionable = 8;
    // TheElder.ao (ElderAbsorb's model), rig Art/Models/MONSTERS/Elder/rig.amd: entrance 9.666 s with contact at 6.450 s
    // and start_absorb at 8.240 s; absorb (rig clip 0, the .amd's first) 8.166 s. ElderAbsorb.ot plays entrance at 1.3.
    const float ElderSceneSpeed = 1.3f;
    const uint ElderAbsorbClip = 0;
    // How far behind the boss the Elder stands (cells): the boss is in his reach, in front of him (at the same spot the
    // clone stood at his back, by the portal).
    const int ElderReach = 54;
    const double ElderContactSeconds = 6.45 / ElderSceneSpeed, ElderStartAbsorbSeconds = 8.24 / ElderSceneSpeed,
        ElderAbsorbSeconds = 8.166 / ElderSceneSpeed;

    sealed record ElderMapSaved(int X, int Y, int BossRow, uint BossId, byte Level, int Variation, bool Pending);

    sealed class ElderMapRun
    {
        public (int X, int Y) BossAt;
        public int BossRow = -1;
        public uint BossId;
        public byte Level;
        public int Variation;
        public bool Started;
        public bool PortalOpen;
        public bool Pending;
        public bool Loaded;
        public uint CloneId;
        public uint PortalId;
        public long RetryTick;
        public GameArea? Area;
        public readonly HashSet<uint> Objects = [];
    }

    static readonly RuleTable<InstanceState, ElderMapRun> ElderMapRuns = new();
    static volatile bool elderMapsUnloading;

    /// <summary>The map's Elder Guardian, 1..4, or 0 (not an Elder Guardian map, or one of the guardians' own arenas).</summary>
    static int ElderGuardianVariation(Player player) =>
        player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal) || MapRunOf(player) is null ? 0
            : MapModsOf(player)?.Get(Stat.MapElderBossVariation) is int v and >= 1 and <= 4 ? v : 0;

    static ElderMapRun ElderMapRunOf(InstanceState instance)
    {
        var run = ElderMapRuns.GetOrCreateValue(instance);
        lock (run)
        {
            if (run.Loaded) return run;
            run.Loaded = true;
            if (instance.ContentState.TryGetValue(ElderMapSavedKey, out var json))
            {
                try
                {
                    if (JsonSerializer.Deserialize<ElderMapSaved>(json) is { } saved)
                    {
                        run.BossAt = (saved.X, saved.Y);
                        run.BossRow = saved.BossRow;
                        run.BossId = saved.BossId;
                        run.Level = saved.Level;
                        run.Variation = saved.Variation;
                        run.Pending = saved.Pending;
                    }
                }
                catch (JsonException) { }
            }
        }
        return run;
    }

    static void SaveElderMapRun(InstanceState instance, ElderMapRun run)
    {
        var saved = new ElderMapSaved(run.BossAt.X, run.BossAt.Y, run.BossRow, run.BossId, run.Level, run.Variation, run.Pending);
        instance.ContentState[ElderMapSavedKey] = JsonSerializer.Serialize(saved);
    }

    /// <summary>GameEvents.Kill: remembers where the map's boss fell (the last one, when the map has several).</summary>
    internal static void ElderMapKill(KillContext kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || instance.HasState(ElderMapSceneDone)
            || ElderGuardianVariation(player) == 0) return;
        // The non-player/projectile kill paths may emit Kill without a populated Monster.Variety: resolve the variety by id.
        var variety = Monsters.Find(kill.VarietyId) ?? kill.Monster?.Variety;
        if (variety is null || !CompletionBosses(player.Layout.Id).Contains(variety.Row)) return;
        uint id = 0;
        if (kill.Monster is { } killed)
            foreach (var (key, monster) in player.Area.Monsters)
                if (ReferenceEquals(monster, killed)) { id = key; break; }
        var run = ElderMapRunOf(instance);
        lock (run)
        {
            if (run.Started || instance.HasState(ElderMapSceneDone)) return;
            run.BossAt = kill.At;
            run.BossRow = variety.Row;
            run.BossId = id;
            run.Level = kill.Monster?.Level ?? 0;
            run.Variation = ElderGuardianVariation(player);
            SaveElderMapRun(instance, run);
        }
        Console.WriteLine($"[elder-map] {player.Layout.Id}: boss {variety.Id} fell at ({kill.At.X}, {kill.At.Y})");
    }

    /// <summary>GameEvents.AreaTick: once every map boss is dead (the run's completion), the Elder comes.</summary>
    // AreaTickWork asks once, when the player enters: the tick must stand from the entry, before any boss dies.
    internal static Func<Player, double, Task>? ElderMapTick(Player player) =>
        !elderMapsUnloading && player.Instance is { } instance && !instance.HasState(ElderMapSceneDone)
        && ElderGuardianVariation(player) != 0
            ? (p, _) => TickElderMap(p) : null;

    static Task TickElderMap(Player player)
    {
        if (elderMapsUnloading || player.Instance is not { } instance || instance.HasState(ElderMapSceneDone))
            return Task.CompletedTask;
        int variation = ElderGuardianVariation(player);
        if (variation == 0) return Task.CompletedTask;
        var run = ElderMapRunOf(instance);
        lock (run)
        {
            if (run.Started || run.BossRow < 0 || Environment.TickCount64 < run.RetryTick) return Task.CompletedTask;
            if (!run.Pending && !CurrentMapBossesKilled(player)) return Task.CompletedTask;
            if (ElderLivePlayer(instance, player) is null) return Task.CompletedTask;
            run.Started = true;
            run.Pending = true;
            run.Variation = variation;
            SaveElderMapRun(instance, run);
        }
        _ = RunElderScene(instance, run, variation);
        return Task.CompletedTask;
    }

    /// <summary>The guardian's arenas: ElderBossArenas rows whose second column is the variation.</summary>
    static List<(string Id, ushort Hash)> ElderArenas(int variation)
    {
        List<(string, ushort)> arenas = [];
        if (ClientTables.TableOrNull("ElderBossArenas") is not { } table || ClientTables.TableOrNull("WorldAreas") is not { } areas)
            return arenas;
        foreach (var row in table)
        {
            if (row.Int("__col1") != variation) continue;
            if (areas[row.Int("WorldAreasKey")].Text("Id") is { } id && AreaTransitionCatalog.HashOf(id) is ushort hash)
                arenas.Add((id, hash));
        }
        return arenas;
    }

    /// <summary>The boss's Elder clone: ElderMapBossOverride's varieties for the area, in the order of its Bosses.</summary>
    static MonsterCatalog.Variety? ElderCloneOf(string area, int bossRow)
    {
        if (ClientTables.TableOrNull("WorldAreas") is not { } areas || areas.First("Id", area) is not { } areaRow
            || ClientTables.TableOrNull("ElderMapBossOverride") is not { } overrides) return null;
        int[]? clones = null;
        foreach (var r in overrides)
            if (r.Int("WorldAreasKey") == areaRow.Index) { clones = r.Ints("MonsterVarietiesKeys"); break; }
        if (clones is null) return null;
        int index = Array.IndexOf(areaRow.Ints("Bosses_MonsterVarietiesKeys"), bossRow);
        if (index < 0 || index >= clones.Length) return null;
        return Monsters.Find(clones[index].ToString()) is { Supported: true } clone ? clone : null;
    }

    static void CleanupElderMapScene(InstanceState instance, ElderMapRun run)
    {
        GameArea? area;
        uint clone, portalId;
        uint[] ids;
        lock (run)
        {
            area = run.Area;
            clone = run.CloneId;
            portalId = run.PortalId;
            ids = [.. run.Objects];
            run.CloneId = 0;
            run.PortalId = 0;
            run.Objects.Clear();
            run.PortalOpen = false;
            run.Started = false;
        }
        if (portalId != 0) RemoveSharedCustomPortalAt(instance, area, portalId);
        if (area is not null)
            OnElderArea(area, a =>
            {
                foreach (uint id in ids)
                    if (id != portalId) RemoveElderObject(a, id);
                if (clone != 0) CampaignBossHelpers.RetireMonsters(a, instance.World, [clone]);
            });
        instance.ClearState(ElderMapSceneDone);
    }

    static async Task AbandonElderMapScene(InstanceState instance, ElderMapRun run)
    {
        CleanupElderMapScene(instance, run);
        lock (run)
        {
            run.Pending = true;
            SaveElderMapRun(instance, run);
            run.RetryTick = Environment.TickCount64 + 2000;
        }
        await Task.CompletedTask;
    }

    static async Task RunElderScene(InstanceState instance, ElderMapRun run, int variation)
    {
        var player = ElderLivePlayer(instance);
        bool opened = false;
        if (player is null)
        {
            await AbandonElderMapScene(instance, run);
            return;
        }
        // The Elder comes from behind the boss (seen from a live player) and faces it: the clone is in front of him, where
        // entrance's arms close on it; his portal (and the guardian's) opens where he stands. Characters face -Y at 0.
        var at = run.BossAt;
        var seen = player.Walk.Position(AreaTime(player));
        double ox = at.X - seen.X, oy = at.Y - seen.Y, olen = Math.Sqrt(ox * ox + oy * oy);
        if (olen < 1) { ox = 0; oy = 1; olen = 1; }
        (int X, int Y) elderAt = (at.X + (int)Math.Round(ox / olen * ElderReach), at.Y + (int)Math.Round(oy / olen * ElderReach));
        if (player.Layout.Walkable?.Invoke(elderAt.X, elderAt.Y) != true) elderAt = player.Layout.Near(elderAt);
        float elderFacing = MathF.Atan2(at.X - elderAt.X, elderAt.Y - at.Y);
        string tag = $"[elder-map] {player.Layout.Id}";
        try
        {
            lock (run) run.Area ??= player.Area;
            var arenas = ElderArenas(variation);
            if (arenas.Count == 0)
            {
                Console.WriteLine($"{tag}: no arena for Elder Guardian variation {variation}");
                lock (run)
                {
                    run.Started = false;
                    run.RetryTick = Environment.TickCount64 + 5000;
                }
                return;
            }
            // Deterministic per map instance and boss position, not Random.Shared: a reload retries the same arena.
            var arena = arenas[(int)((uint)HashCode.Combine(player.Layout.Hash, player.InstanceNumber, run.BossRow,
                run.BossAt.X, run.BossAt.Y) % (uint)arenas.Count)];
            Console.WriteLine($"{tag}: the Elder comes for the boss (variation {variation}, arena {arena.Id})");

            // The boss corpse goes even if no Elder clone row resolves; the scene continues without one.
            if (run.BossId != 0)
            {
                uint bossId = run.BossId;
                player = await ElderRetire(instance, run.Area, player, bossId);
                lock (run) run.BossId = 0;
                if (player is null) { await AbandonElderMapScene(instance, run); return; }
            }
            uint clone = 0;
            int cloneTransitionable = -1;
            if (ElderCloneOf(player.Layout.Id, run.BossRow) is { } cloneVariety)
            {
                for (int attempt = 0; attempt < 2 && clone == 0; attempt++)
                {
                    player = ElderLivePlayer(instance, player);
                    if (player is null) break;
                    clone = await SpawnMonster(player, cloneVariety, run.Level, MonsterRarity.Unique, at.X, at.Y,
                        friendly: true, scripted: true, instanceOwned: true, owned: (_, m) => m.NoRewards = true);
                }
                if (clone != 0)
                {
                    cloneTransitionable = cloneVariety.ComponentsOrBase.ToList().IndexOf("Transitionable");
                    lock (run) run.CloneId = clone;
                }
                else if (player is null) { await AbandonElderMapScene(instance, run); return; }
                else Console.WriteLine($"{tag}: the Elder clone could not be made");
            }
            else Console.WriteLine($"{tag}: no Elder clone for boss row {run.BossRow}");

            // The Elder: ElderAbsorb plays its entrance on its own from the create.
            uint absorb = 0;
            player = ElderLivePlayer(instance, player);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            if (QuestObjectTypes.Find(ElderAbsorbType) is { } absorbInfo)
            {
                absorb = instance.World.TakeObjectId();
                var states = ClientTables.TableOrNull("object_types")?.First("type", ElderAbsorbType) is { } typeRow
                    ? ObjectTypes.StateMachine(typeRow, ObjectTypes.SharedStates()) : null;
                var obj = new QuestObject(elderAt.X, elderAt.Y, absorbInfo.Components, Rotation: elderFacing, TransitionState: 1)
                {
                    Awake = true,
                    StateMachine = states,
                };
                uint absorbId = absorb;
                lock (run) run.Objects.Add(absorbId);
                player = await ElderSendCreate(instance, player, absorbId,
                    () => InstanceEntities.CreateObject(absorbId, InstanceEntities.ObjectTypeHash(ElderAbsorbType), obj.Blob()),
                    $"0x02bb create {ElderAbsorbType} 0x{absorbId:x} at ({elderAt.X}, {elderAt.Y}), boss at ({at.X}, {at.Y})",
                    wake: true);
                if (player is null) { await AbandonElderMapScene(instance, run); return; }
            }
            // The portal waits closed on the spot until the Elder has gone through it with the boss.
            player = ElderLivePlayer(instance, player);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            uint portal = instance.World.TakeObjectId();
            lock (run) { run.PortalId = portal; run.Objects.Add(portal); }
            var portalObject = new AreaTransitionObject(elderAt.X, elderAt.Y, arena.Hash, ElderPortalModel, Type: ElderPortalType)
            {
                Kind = 2,
                TransitionState = 1,
            };
            player = await ElderSendCreate(instance, player, portal,
                () => InstanceEntities.CreateObject(portal, InstanceEntities.ObjectTypeHash(ElderPortalType), portalObject.Blob()),
                $"0x02bb create {ElderPortalType} 0x{portal:x} at ({elderAt.X}, {elderAt.Y}) -> {arena.Id}", wake: true);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }

            // entrance's contact (6.45 s at 1.3): the Elder seizes the clone (ElderBossClone.ot on_transition).
            player = await ElderDelay(instance, player, ElderContactSeconds);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            if (clone != 0 && cloneTransitionable >= 0)
            {
                player = await ElderSendRecord(instance, player, clone,
                    InstanceEntities.TransitionableUpdate(clone, (byte)cloneTransitionable, 2),
                    $"0x02bc Elder clone 0x{clone:x} is seized");
                if (player is null) { await AbandonElderMapScene(instance, run); return; }
            }

            // entrance's start_absorb (8.24 s at 1.3): the server follows with absorb, the Elder dragging the boss away.
            // Without it the entrance's last frame holds for seconds.
            player = await ElderDelay(instance, player, ElderStartAbsorbSeconds - ElderContactSeconds);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            if (absorb != 0)
            {
                player = await ElderSendRecord(instance, player, absorb,
                    InstanceProtocol.AnimationUpdate(absorb, 0, ElderAbsorbClip, ElderSceneSpeed),
                    $"0x01b2 {ElderAbsorbType} 0x{absorb:x} absorb");
                if (player is null) { await AbandonElderMapScene(instance, run); return; }
            }
            player = await ElderDelay(instance, player, ElderAbsorbSeconds);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            if (clone != 0)
            {
                player = await ElderRetire(instance, run.Area, player, clone);
                lock (run) run.CloneId = 0;
                if (player is null) { await AbandonElderMapScene(instance, run); return; }
            }
            if (absorb != 0)
            {
                player = await ElderSendRemoval(instance, player, absorb, $"0x02bd remove {ElderAbsorbType} 0x{absorb:x} (absorbed)");
                lock (run) run.Objects.Remove(absorb);
                if (player is null) { await AbandonElderMapScene(instance, run); return; }
            }

            player = await ElderSendRecord(instance, player, portal,
                InstanceEntities.TransitionableUpdate(portal, ElderPortalTransitionable, 2),
                $"0x02bc {ElderPortalType} 0x{portal:x} opens");
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            player = await ElderDelay(instance, player, 1.5);
            if (player is null) { await AbandonElderMapScene(instance, run); return; }
            player = await ElderSendRecord(instance, player, portal,
                InstanceEntities.TransitionableUpdate(portal, ElderPortalTransitionable, 3),
                $"0x02bc {ElderPortalType} 0x{portal:x} open");
            if (player is null) { await AbandonElderMapScene(instance, run); return; }

            // Clicks go through TryUseCustomPortal (GameEvents.ObjectUse): a shared portal so every party member enters
            // the same arena instance. The arena is a direct-entry run carrying the parent map's level and modifiers.
            var parentRun = MapRunOf(player);
            string arenaName = ClientTables.TableOrNull("WorldAreas") is { } worldAreas
                && worldAreas.First("Id", arena.Id) is { } arenaRow && arenaRow.Text("Name") is { Length: > 0 } name
                    ? name : arena.Id;
            int arenaLevel = parentRun is { Area.Level: > 0 } ? parentRun.Area.Level : Math.Max(1, (int)run.Level);
            int arenaTier = parentRun?.Area.Tier ?? 1;
            var arenaArea = new MapDevice.MapArea(arena.Hash, arena.Id, arenaName, arenaTier)
            {
                Level = arenaLevel,
                UsesAtlas = false,
                TierStats = true,
            };
            var arenaRun = new MapDevice.Run(
                parentRun?.Owner is { Length: > 0 } owner ? owner : CharacterName(player),
                arenaArea, parentRun?.Mods ?? MapMods.None, parentRun?.ItemRow ?? 0,
                new MapDevice.Origin(player.Layout.Hash, player.InstanceNumber, elderAt.X, elderAt.Y))
            {
                Atlas = false,
                DirectEntry = true,
                // The guardian dies in here, so the Maven watches here when Kirac's option asked her to (1).
                BossOption = parentRun?.BossOption == 1 ? (byte)1 : (byte)0,
                ContentData = new Dictionary<string, string>
                {
                    [ElderArenaContentKey] = "1",
                },
            };
            // The arena is not an atlas run, so its own stats hold no atlas chance; carry the opening player's
            // map's extra Watcher's Eye chance so KillRewards can roll it in the real fight. Only when the opener
            // has composed stats; without them the arena run's own mods value stands (KillRewards).
            if (instance.KeptAreaStats is { } keptAreaStats)
                arenaRun.ContentData[ElderArenaWatchersEyeKey] = keptAreaStats.GetValueOrDefault(
                    Stat.MapElderBossWatchersEyeDropAdditionalChancePct).ToString();
            var portalOptions = new PortalOptions(NewInstance: true, SpawnReturnPortal: true, Owner: arenaRun.Owner);
            RegisterSharedCustomPortal(instance, portal, elderAt.X, elderAt.Y, arena.Hash, portalOptions, arenaRun);
            lock (run)
            {
                run.PortalOpen = true;
                run.Started = false;
                SaveElderMapRun(instance, run);
            }
            instance.SetState(ElderMapSceneDone);
            opened = true;
            Console.WriteLine($"{tag}: Elder portal 0x{portal:x} open at ({elderAt.X}, {elderAt.Y}) -> {arena.Id}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{tag}: Elder scene stopped: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (!opened && !elderMapsUnloading) await AbandonElderMapScene(instance, run);
        }
    }

    internal sealed class ElderMapCleanup : IDisposable
    {
        public void Dispose()
        {
            elderMapsUnloading = true;
            foreach (var (instance, run) in ElderMapRuns.ToArray())
            {
                bool active;
                lock (run) active = run.Started || run.PortalOpen || run.Objects.Count > 0 || run.CloneId != 0;
                if (!active) continue;
                CleanupElderMapScene(instance, run);
                lock (run)
                {
                    // Keep the boss record and mark the scene pending so the reloaded module replays it from the start.
                    run.Pending = true;
                    SaveElderMapRun(instance, run);
                }
                var area = run.Area;
                if (area is not null) CleanupSharedCustomPortalsOnUnload(instance, area);
            }
            CleanupElderArenasOnUnload();
        }
    }
}

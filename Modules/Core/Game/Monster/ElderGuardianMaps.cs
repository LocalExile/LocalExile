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
/// MapWorldsElder_Sceptre/Tower/Refinery for the Eradicator), with a return portal there.</item>
/// </list>
/// The guardian, its arena, its kit (BossKits.IsAtlasGuardianOrConqueror) and its drops (world.db drop_boss_items /
/// drop_boss_pools: the fragment, the cards) belong to the arena area itself.
/// </summary>
public static partial class Game
{
    const string ElderMapSceneDone = "ElderGuardianMap.Scene";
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

    sealed class ElderMapRun
    {
        public (int X, int Y) BossAt;
        public int BossRow = -1;
        public uint BossId;
        public byte Level;
        public bool Started;
    }

    static readonly RuleTable<InstanceState, ElderMapRun> ElderMapRuns = new();
    static volatile bool elderMapsUnloading;

    /// <summary>The map's Elder Guardian, 1..4, or 0 (not an Elder Guardian map, or one of the guardians' own arenas).</summary>
    static int ElderGuardianVariation(Player player) =>
        player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal) || MapRunOf(player) is null ? 0
            : MapModsOf(player)?.Get(Stat.MapElderBossVariation) is int v and >= 1 and <= 4 ? v : 0;

    /// <summary>GameEvents.Kill: remembers where the map's boss fell (the last one, when the map has several).</summary>
    internal static void ElderMapKill(KillContext kill)
    {
        var player = kill.Player;
        if (kill.Monster.Variety is not { } variety || player.Instance is not { } instance
            || instance.HasState(ElderMapSceneDone) || ElderGuardianVariation(player) == 0
            || !CompletionBosses(player.Layout.Id).Contains(variety.Row)) return;
        uint id = 0;
        foreach (var (key, monster) in player.Area.Monsters)
            if (ReferenceEquals(monster, kill.Monster)) { id = key; break; }
        var run = ElderMapRuns.GetOrCreateValue(instance);
        lock (run)
        {
            if (run.Started) return;
            run.BossAt = kill.At;
            run.BossRow = variety.Row;
            run.BossId = id;
            run.Level = kill.Monster.Level;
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
        if (elderMapsUnloading || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Instance is not { } instance || instance.HasState(ElderMapSceneDone)
            || !ElderMapRuns.TryGetValue(instance, out var run) || run.BossRow < 0
            || !CurrentMapBossesKilled(player)) return Task.CompletedTask;
        int variation = ElderGuardianVariation(player);
        if (variation == 0) return Task.CompletedTask;
        lock (run)
        {
            if (run.Started) return Task.CompletedTask;
            run.Started = true;
        }
        player.Instance.SetState(ElderMapSceneDone);
        _ = RunElderScene(player, run, variation);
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

    static async Task RunElderScene(Player player, ElderMapRun run, int variation)
    {
        var at = run.BossAt;
        // The Elder comes from behind the boss (seen from the player) and faces it: the clone is in front of him, where
        // entrance's arms close on it; his portal (and the guardian's) opens where he stands. Characters face -Y at 0.
        var seen = player.Walk.Position(AreaTime(player));
        double ox = at.X - seen.X, oy = at.Y - seen.Y, olen = Math.Sqrt(ox * ox + oy * oy);
        if (olen < 1) { ox = 0; oy = 1; olen = 1; }
        (int X, int Y) elderAt = (at.X + (int)Math.Round(ox / olen * ElderReach), at.Y + (int)Math.Round(oy / olen * ElderReach));
        if (player.Layout.Walkable?.Invoke(elderAt.X, elderAt.Y) != true) elderAt = player.Layout.Near(elderAt);
        float elderFacing = MathF.Atan2(at.X - elderAt.X, elderAt.Y - at.Y);
        string tag = $"[elder-map] {player.Layout.Id}";
        try
        {
            var arenas = ElderArenas(variation);
            if (arenas.Count == 0)
            {
                Console.WriteLine($"{tag}: no arena for Elder Guardian variation {variation}");
                return;
            }
            var arena = arenas[Random.Shared.Next(arenas.Count)];
            Console.WriteLine($"{tag}: the Elder comes for the boss (variation {variation}, arena {arena.Id})");

            // The clone stands where the boss fell; the corpse goes.
            uint clone = 0;
            int cloneTransitionable = -1;
            if (ElderCloneOf(player.Layout.Id, run.BossRow) is { } cloneVariety)
            {
                if (run.BossId != 0) await CampaignBossHelpers.RetireMonsters(player, [run.BossId]);
                clone = await SpawnMonster(player, cloneVariety, run.Level, MonsterRarity.Unique, at.X, at.Y,
                    friendly: true, scripted: true, owned: (_, m) => m.NoRewards = true);
                cloneTransitionable = cloneVariety.ComponentsOrBase.ToList().IndexOf("Transitionable");
            }
            else Console.WriteLine($"{tag}: no Elder clone for boss row {run.BossRow}");

            // The Elder: ElderAbsorb plays its entrance on its own from the create.
            uint absorb = 0;
            if (QuestObjectTypes.Find(ElderAbsorbType) is { } absorbInfo)
            {
                absorb = player.TakeObjectId();
                var states = ClientTables.TableOrNull("object_types")?.First("type", ElderAbsorbType) is { } typeRow
                    ? ObjectTypes.StateMachine(typeRow, ObjectTypes.SharedStates()) : null;
                var obj = new QuestObject(elderAt.X, elderAt.Y, absorbInfo.Components, Rotation: elderFacing, TransitionState: 1)
                {
                    Awake = true,
                    StateMachine = states,
                };
                uint absorbId = absorb;
                if (!await SendWorldCreate(player, absorbId, () => InstanceEntities.CreateObject(absorbId, InstanceEntities.ObjectTypeHash(ElderAbsorbType), obj.Blob()),
                        $"0x02bb create {ElderAbsorbType} 0x{absorbId:x} at ({elderAt.X}, {elderAt.Y}), boss at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
                    absorb = 0;
            }
            // The portal waits closed on the spot until the Elder has gone through it with the boss.
            uint portal = player.TakeObjectId();
            var portalObject = new AreaTransitionObject(elderAt.X, elderAt.Y, arena.Hash, ElderPortalModel, Type: ElderPortalType)
            {
                Kind = 2,
                TransitionState = 1,
            };
            await SendWorldCreate(player, portal, () => InstanceEntities.CreateObject(portal, InstanceEntities.ObjectTypeHash(ElderPortalType), portalObject.Blob()),
                $"0x02bb create {ElderPortalType} 0x{portal:x} at ({elderAt.X}, {elderAt.Y}) -> {arena.Id}", wake: true, awaitBirth: false);

            // entrance's contact (6.45 s at 1.3): the Elder seizes the clone (ElderBossClone.ot on_transition).
            await AreaDelay(player, ElderContactSeconds);
            if (ElderSceneGone(player)) return;
            if (clone != 0 && cloneTransitionable >= 0)
                await SendWorldRecord(player, clone, InstanceEntities.TransitionableUpdate(clone, (byte)cloneTransitionable, 2),
                    $"0x02bc Elder clone 0x{clone:x} is seized");

            // entrance's start_absorb (8.24 s at 1.3): the server follows with absorb, the Elder dragging the boss away.
            // Without it the entrance's last frame holds for seconds.
            await AreaDelay(player, ElderStartAbsorbSeconds - ElderContactSeconds);
            if (ElderSceneGone(player)) return;
            if (absorb != 0)
                await SendWorldRecord(player, absorb, InstanceProtocol.AnimationUpdate(absorb, 0, ElderAbsorbClip, ElderSceneSpeed),
                    $"0x01b2 {ElderAbsorbType} 0x{absorb:x} absorb");
            await AreaDelay(player, ElderAbsorbSeconds);
            if (ElderSceneGone(player)) return;
            if (clone != 0) await CampaignBossHelpers.RetireMonsters(player, [clone]);
            if (absorb != 0) await SendWorldRemoval(player, absorb, $"0x02bd remove {ElderAbsorbType} 0x{absorb:x} (absorbed)");

            await SendWorldRecord(player, portal, InstanceEntities.TransitionableUpdate(portal, ElderPortalTransitionable, 2),
                $"0x02bc {ElderPortalType} 0x{portal:x} opens");
            await AreaDelay(player, 1.5);
            if (ElderSceneGone(player)) return;
            await SendWorldRecord(player, portal, InstanceEntities.TransitionableUpdate(portal, ElderPortalTransitionable, 3),
                $"0x02bc {ElderPortalType} 0x{portal:x} open");
            // Clicks go through TryUseCustomPortal (GameEvents.ObjectUse): a new arena instance, then the same one, with
            // a return portal there.
            CustomPortals.GetOrCreateValue(player)[portal] = new CustomPortal(portal, elderAt.X, elderAt.Y, arena.Hash,
                new PortalOptions(NewInstance: true, SpawnReturnPortal: true));
            Console.WriteLine($"{tag}: Elder portal 0x{portal:x} open at ({elderAt.X}, {elderAt.Y}) -> {arena.Id}");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Console.WriteLine($"{tag}: Elder scene stopped: {ex.Message}");
        }
    }

    static bool ElderSceneGone(Player player) => elderMapsUnloading || player.Closed || player.LeavingArea;

    internal sealed class ElderMapCleanup : IDisposable
    {
        public void Dispose() => elderMapsUnloading = true;
    }
}

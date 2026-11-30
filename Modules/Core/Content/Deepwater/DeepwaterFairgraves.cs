using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>Act 1 Deepwater Fairgraves in The Ship Graveyard (<c>1_1_9</c>, league category 59): spawns
/// <c>SkeletonBossFairgravesDeepwater</c> (<c>MonsterVarieties#551</c>) hidden at <c>Transitionable</c> state 1
/// (<c>SkeletonBossEmergeDeepwater.ot create_state_1</c>: paused Emerge pose, no rendering, untargetable) and reveals him
/// when a player comes near (2: rendering and the transform effect, his Emerge action and his Engage line; 3:
/// collidable; 4: targetable), with the six <c>FairgravesCrewFastSpawnerDeepwater</c> crew corpses around him that his
/// command (<c>EmptyActionFairgravesCommand</c>) raises as <c>Fairgraves' Crewman</c> waves; places <c>FlameBarrier1</c>
/// (<c>Transitionable</c> state 1 blocked → state 2 open on kill), sets <c>LQF 1856</c> on approach, sets <c>QF 47</c>
/// (<c>a1q6-KilledFairgraves</c>) and drops <c>AllFlameLanternDeepwater</c> (<c>BaseItemTypes#1536</c>,
/// <c>QF 3583 HaveDeepwaterAllflame</c>) on defeat. Leaves vanilla <c>a1q6</c> (category 60) completely untouched.</summary>
public static class DeepwaterFairgraves
{
    public const string ShipGraveyard = "1_1_9";
    public const string FairgravesVariety = "Metadata/Monsters/Skeletons/SkeletonBossFairgravesDeepwater";
    public const string FlameBarrierType = "Metadata/Terrain/Leagues/Deepwater/Act1_ShipGraveyard/FlameBarrier1";
    public const string FlameBarrierModel = "Metadata/Effects/Environment/League_Deepwater/FairgravesBarrier/fairgravesBarrier.ao";
    public const string AllflameItemId = "Metadata/Items/QuestItems/AllFlameLanternDeepwater";
    /// <summary><c>MonsterVarieties#827</c> <c>Fairgraves' Crewman</c>, the Deepwater crew his command raises.</summary>
    public const string CrewVariety = "Metadata/Monsters/Skeletons/SkeletonMeleeFairgravesCrewStandardFastDeepwater";
    /// <summary>The crew corpses placed around him in both Deepwater Fairgraves rooms (<c>server_only</c>: a random Brinerot
    /// corpse with a blood pack; <c>spawning = 2</c> fades it as the crewman rises).</summary>
    public const string CrewSpawnerType = "Metadata/Monsters/Skeletons/Skeleton/FairgravesCrewFastSpawnerDeepwater";
    /// <summary><c>GrantedEffects#8078</c> <c>EmptyActionFairgravesCommand</c> (<c>Snipe</c> → <c>spell_aoe_sword_sword</c>).</summary>
    public const int CommandEffect = 8078;

    public static uint AllflameItemHash => InstanceEntities.ObjectTypeHash(AllflameItemId);

    /// <summary>QuestFlags 47 (<c>a1q6-KilledFairgraves</c>): advances Q210 to Order 4 and grants Act 1 <c>a1q6</c> credit.</summary>
    public const string KilledFairgravesFlag = "a1q6-KilledFairgraves";

    /// <summary>QuestFlags 3583 (<c>HaveDeepwaterAllflame</c>): triggered while carrying <see cref="AllflameItemId"/>.</summary>
    public const string HaveAllflameFlag = "HaveDeepwaterAllflame";

    /// <summary>LeagueQuestFlags 1856 (<c>AllflameQuestFairgravesSeen</c>): set when approaching Fairgraves in <c>1_1_9</c>.</summary>
    public const int FairgravesSeenLeagueFlag = 1856;

    /// <summary>LeagueQuestFlags 1859 (<c>DeepwaterValVesperFlameGiven</c>): Q210 complete (Allflame handed to Vesper).</summary>
    public const int FlameGivenLeagueFlag = 1859;

    /// <summary>Transitionable state 4 on <c>SkeletonBossEmergeDeepwater.ot</c> (states 1–3 disable targetable / state 1 hides rendering).</summary>
    public const byte FairgravesActiveTransitionState = 4;
    /// <summary>His hidden state (<c>create_state_1</c>) until a player comes within <see cref="ApproachRange"/>.</summary>
    public const byte FairgravesHiddenTransitionState = 1;

    /// <summary><c>FlameBarrier1</c> Transitionable states: 1 = closed/blocked (<c>PlayAnimationByIndex(1)</c>),
    /// 2 = open/unblocked (<c>PlayAnimationByIndex(0)</c>).</summary>
    public const byte BarrierClosedState = 1, BarrierOpenState = 2;

    // G: approach radius (cells) to set LQF 1856, and server walk-map blocker radius for fairgravesBarrier.ao while closed.
    public const int ApproachRange = 50;
    const int BarrierBlockSize = 4;
    // G: the reveal's beats after his Emerge clip (emerge_sword 0.6 s): collidable, then targetable and fighting.
    const double EmergeFallbackSeconds = 0.6, CollidableToTargetable = 0.4;
    // G: crew waves on the reveal and at 68% / 35% life (as the vanilla Fairgraves' EarlyActBossPolish), two corpses each,
    // at most six crewmen alive; the corpses rise halfway through his command clip.
    const int WavePercent2 = 68, WavePercent3 = 35, CrewPerWave = 2, MaxLivingCrew = 6;
    const double SpawnerSearchRange = 120;

    static StateMachineData? SpawnerStates;
    static (ushort Row, ushort Npc)? EngageLine;

    /// <summary>Resolves the crew corpse's states and his Engage line (<c>NPCTextAudio Fairgraves_Deepwater_Engage</c>) by
    /// Id from <c>client.db</c> (called from <see cref="DeepwaterVelka.LoadGameData"/>).</summary>
    public static void LoadGameData()
    {
        SpawnerStates = DeepwaterLoot.StatesOf(new HashSet<string>(StringComparer.Ordinal) { CrewSpawnerType }).GetValueOrDefault(CrewSpawnerType);
        EngageLine = null;
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            if (r.TextOrNull("Id") != "Fairgraves_Deepwater_Engage" || r.Index is < 0 or > ushort.MaxValue) continue;
            int[] npcs = r.Has("NPCs") ? r.Ints("NPCs") : [];
            if (npcs.Length > 0 && npcs[0] is >= 0 and <= ushort.MaxValue) EngageLine = ((ushort)r.Index, (ushort)npcs[0]);
            break;
        }
    }

    sealed class CrewSpawner
    {
        public required uint Id { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required float Rotation { get; init; }
        public float? Height { get; init; }
        public required int Variant { get; init; }
        public required int Pose { get; init; }
        public int Spawning;
    }

    /// <summary>Deserialized components of <c>flamebarrier1.ot</c> (in exact wire order; fallback because
    /// <c>FlameBarrier1</c> is not in <c>client.db</c>'s <c>object_types</c> table).</summary>
    public static readonly string[] FlameBarrierComponents =
        ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"];

    /// <summary>Components for <see cref="FlameBarrierType"/>: from <see cref="QuestObjectTypes"/> when present, else
    /// <see cref="FlameBarrierComponents"/>.</summary>
    public static IReadOnlyList<string> BarrierComponents() =>
        QuestObjectTypes.Find(FlameBarrierType)?.Components ?? FlameBarrierComponents;

    sealed class FairgravesState
    {
        public readonly object Gate = new();
        public uint FairgravesId;
        public int BossX, BossY;
        public float BossRotation;
        public bool HasBossPoint;
        public uint BarrierId;
        public int BarrierX, BarrierY;
        public float BarrierRotation;
        public float? BarrierZ;
        public float BarrierScale = 1f;
        public string? BarrierModel;
        public bool Open;
        public bool KilledInInstance;
        public bool CreatorAlreadyDone;
        // The reveal: 0 hidden, 1 rising (state 2), 2 collidable (state 3), 3 fighting (state 4); when the next beat is due.
        public int RevealStage;
        public double RevealNextAt;
        // One ticker runs the encounter's async beats at a time (Interlocked).
        public int Stepping;
        public readonly List<CrewSpawner> Spawners = [];
        public readonly List<uint> Crew = [];
        public int Waves;
        public double WaveRaiseAt;
    }

    static readonly ConditionalWeakTable<InstanceState, FairgravesState> States = new();

    /// <summary>Builds the <see cref="QuestObject"/> for <see cref="FlameBarrierType"/> in closed (<c>open = false</c>)
    /// or open (<c>open = true</c>) state (also callable directly in tests).</summary>
    public static QuestObject BuildBarrierObject(int x, int y, float rotation, float? height, string? model, bool open) =>
        BuildBarrierObject(x, y, rotation, height, model, open, scale: 1f);

    /// <summary>Builds the <see cref="QuestObject"/> for <see cref="FlameBarrierType"/> with its room-line scale.</summary>
    public static QuestObject BuildBarrierObject(int x, int y, float rotation, float? height, string? model, bool open, float scale) =>
        new(x, y, BarrierComponents(), rotation, height is float h && !float.IsNaN(h) ? h : null,
            string.IsNullOrEmpty(model) ? FlameBarrierModel : model,
            TransitionState: open ? BarrierOpenState : BarrierClosedState,
            Blocked: !open)
        {
            Scale = scale > 0f && !float.IsNaN(scale) ? scale : 1f,
        };

    /// <summary><c>GameEvents.AreaGenerated</c> handler for <c>1_1_9</c> in Allflame leagues: spawns <c>FlameBarrier1</c>
    /// and <c>SkeletonBossFairgravesDeepwater</c> (unless the entering character already has <c>QF 47</c>), or syncs the
    /// existing instance barrier for late-joining / re-entering players. No-op outside <c>1_1_9</c> or on vanilla
    /// category 60 topologies that lack Deepwater Fairgraves placements.</summary>
    public static async Task Enter(IModuleContext module, Player player)
    {
        if (PlayerOf(player).AreaId != ShipGraveyard || player.Instance is not { } instance) return;

        await DeepwaterProgression.SyncQuestItemFlags(player);

        FairgravesState? state;
        bool created = false;
        bool alreadyDone = false;

        lock (States)
        {
            if (States.TryGetValue(instance, out state))
            {
                created = false;
            }
            else
            {
                var lines = player.Layout.Level?.RoomObjects ?? [];
                var bossAt = lines.FirstOrDefault(o => o.Type == FairgravesVariety);
                var barrierAt = lines.FirstOrDefault(o => o.Type == FlameBarrierType);
                // Only Deepwater category 59 topologies place these; vanilla a1q6 (category 60) exits here untouched.
                if (bossAt is null && barrierAt is null) return;

                // Character-scoped QF 47 only (never league-wide LQF 1859), so 2nd+ characters still get a1q6 & QF 47.
                alreadyDone = ClientHasQuestFlag(player, KilledFairgravesFlag);
                state = new FairgravesState
                {
                    HasBossPoint = bossAt is not null,
                    BossX = bossAt?.X ?? 0,
                    BossY = bossAt?.Y ?? 0,
                    BossRotation = bossAt?.Rotation ?? 0f,
                    BarrierId = barrierAt is not null ? player.TakeObjectId() : 0,
                    BarrierX = barrierAt?.X ?? 0,
                    BarrierY = barrierAt?.Y ?? 0,
                    BarrierRotation = barrierAt?.Rotation ?? 0f,
                    BarrierZ = barrierAt is not null && !float.IsNaN(barrierAt.Z) ? barrierAt.Z : null,
                    BarrierScale = barrierAt is not null && barrierAt.Scale > 0f && !float.IsNaN(barrierAt.Scale) ? barrierAt.Scale : 1f,
                    BarrierModel = barrierAt is not null && !string.IsNullOrEmpty(barrierAt.Model) ? barrierAt.Model : FlameBarrierModel,
                    Open = alreadyDone,
                    KilledInInstance = false,
                    CreatorAlreadyDone = alreadyDone,
                };
                // The crew corpses of his room (both Deepwater Fairgraves rooms place six around him).
                if (bossAt is not null && QuestObjectTypes.Find(CrewSpawnerType) is not null && SpawnerStates is not null)
                {
                    var rng = AreaRng(player);
                    foreach (var o in lines)
                    {
                        if (o.Type != CrewSpawnerType) continue;
                        long dx = o.X - bossAt.X, dy = o.Y - bossAt.Y;
                        if (dx * dx + dy * dy > SpawnerSearchRange * SpawnerSearchRange) continue;
                        state.Spawners.Add(new CrewSpawner
                        {
                            Id = player.TakeObjectId(),
                            X = o.X,
                            Y = o.Y,
                            Rotation = o.Rotation,
                            Height = float.IsNaN(o.Z) ? null : o.Z,
                            // The .ot's set_animated_0..2 corpse and set_pose_0..1 pose (this.RandomNumber / RandomNumberPose).
                            Variant = rng.Next(3),
                            Pose = rng.Next(2),
                        });
                    }
                }
                States.Add(instance, state);
                created = true;
            }
        }

        bool spawnForJoiner = false;
        bool open, killedInInstance, creatorAlreadyDone;
        lock (state.Gate)
        {
            if (!created && state.CreatorAlreadyDone && !state.KilledInInstance && state.HasBossPoint
                && state.FairgravesId == 0 && !ClientHasQuestFlag(player, KilledFairgravesFlag))
            {
                // Instance was created by a character who already had QF 47, and a party member lacking QF 47 just joined.
                state.CreatorAlreadyDone = false;
                state.Open = false;
                spawnForJoiner = true;
            }
            (open, killedInInstance, creatorAlreadyDone) = (state.Open, state.KilledInInstance, state.CreatorAlreadyDone);
        }

        if (state.BarrierId != 0)
            await CreateBarrier(player, state, open);
        await CreateSpawners(player, state);

        if (spawnForJoiner)
        {
            // Close the barrier for any players who were already inside with it open.
            await CloseBarrierForOthers(player, state);
            await SpawnFairgraves(module, player, state);
            return;
        }

        if (!created)
        {
            // Joining or re-entering an instance where Fairgraves already fell: recover Allflame if this player still needs it (G).
            if ((killedInInstance || (creatorAlreadyDone && ClientHasQuestFlag(player, KilledFairgravesFlag)))
                && state.HasBossPoint && NeedsAllflameDrop(player))
                await DropAllflame(module, player, state.BossX, state.BossY, AreaLevel(player));
            return;
        }

        if (alreadyDone)
        {
            // G: if player killed Fairgraves previously (QF 47) but left without looting Allflame (#1536) and has not
            // turned it in (LQF 1859), drop a recovery copy so Q210 Order 4 cannot soft-lock.
            if (state.HasBossPoint && NeedsAllflameDrop(player))
                await DropAllflame(module, player, state.BossX, state.BossY, AreaLevel(player));
            module.Log($"{CharacterName(player)}: 1_1_9 Deepwater Fairgraves already defeated; FlameBarrier1 spawned open");
            return;
        }

        if (!state.HasBossPoint) return;
        await SpawnFairgraves(module, player, state);
    }

    static async Task SpawnFairgraves(IModuleContext module, Player player, FairgravesState state)
    {
        if (Monsters.Find(FairgravesVariety) is not { Supported: true } variety)
        {
            module.Log($"{CharacterName(player)}: {FairgravesVariety} is not supported; opening FlameBarrier1");
            await OpenBarrierForAll(player, state);
            return;
        }

        byte level = AreaLevel(player);
        // SkeletonBossEmergeDeepwater has TransitionStates = 4, which MonsterEmerge does not play (Kind None): he is created
        // hidden at state 1 (create_state_1) and held, untouchable, until a player comes near (Tick → Reveal). His command
        // goes on his actor as a skill only the encounter plays.
        List<MonsterKitSkill>? extra = DeepwaterBossActions.ClipSeconds(FairgravesVariety, "Snipe") is double command
            ? [DeepwaterBossActions.ScriptedEntry(player, variety, level, CommandEffect, command)] : null;
        lock (state.Gate) { state.RevealStage = 0; state.Waves = 0; state.WaveRaiseAt = 0; }
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique,
            state.BossX, state.BossY, unrisen: false, rotation: state.BossRotation, instanceOwned: true, extraKit: extra,
            shape: o => o with { TransitionState = FairgravesHiddenTransitionState });
        if (id != 0 && player.Area.Monsters.TryGetValue(id, out var held)) DeepwaterBossActions.Hold(held);

        if (id == 0)
        {
            module.Log($"{CharacterName(player)}: failed to spawn {FairgravesVariety}; opening FlameBarrier1");
            await OpenBarrierForAll(player, state);
            return;
        }

        lock (state.Gate) state.FairgravesId = id;
        module.Log($"{CharacterName(player)}: spawned Deepwater Captain Fairgraves 0x{id:x} ({variety.Id}, TransitionStates={variety.TransitionStates}) at ({state.BossX}, {state.BossY}) level {level}");
    }

    static async Task CloseBarrierForOthers(Player player, FairgravesState state)
    {
        if (state.BarrierId == 0) return;
        // flamebarrier1.ot has no on_untransition: a 2 → 1 update would leave the faded wall blocking. The members who
        // hold it open get it again, created closed (create_untransitioned plays the closed clip).
        foreach (var member in DeepwaterLoot.Members(player))
        {
            if (ReferenceEquals(member, player)) continue;
            await global::Game.SendWorldRemoval(PlayerOf(member), state.BarrierId,
                $"0x02bd FlameBarrier1 0x{state.BarrierId:x} (re-created closed)");
            await CreateBarrier(member, state, open: false);
        }
    }

    /// <summary><c>GameEvents.AreaTick</c> handler: sets <c>LQF 1856</c> (<c>AllflameQuestFairgravesSeen</c>) when the
    /// player approaches within <see cref="ApproachRange"/> cells of Deepwater Fairgraves in <c>1_1_9</c>. Zero
    /// allocations outside <c>1_1_9</c> or once seen/defeated.</summary>
    public static async Task Tick(IModuleContext module, Player player)
    {
        if (player.Closed || player.LeavingArea || player.Instance is not { } instance || !States.TryGetValue(instance, out var state)) return;

        uint bossId;
        int bx, by, stage;
        lock (state.Gate)
        {
            if (state.KilledInInstance || state.FairgravesId == 0) return;
            bossId = state.FairgravesId;
            bx = state.BossX;
            by = state.BossY;
            stage = state.RevealStage;
        }

        bool seen = HasLeagueFlag(player, FairgravesSeenLeagueFlag);
        // Fighting with no wave due and the flag set: nothing to do (no allocation).
        if (seen && stage == 3 && !WaveDue(player, state, bossId)) return;

        double now = AreaTime(player);
        var playerAt = player.Walk.Position(now);
        if (player.Area.Monsters.TryGetValue(bossId, out var boss) && !boss.Dead)
            (bx, by) = boss.Walk.Position(now);
        long dx = playerAt.X - bx, dy = playerAt.Y - by;
        bool near = player.PlayerLife > 0 && dx * dx + dy * dy <= (long)ApproachRange * ApproachRange;

        if (stage < 3 || WaveDue(player, state, bossId))
            await StepEncounter(module, player, state, bossId, near, now);

        if (seen || !near) return;
        await SetLeagueQuestFlags(player, [FairgravesSeenLeagueFlag]);
        module.Log($"{CharacterName(player)}: approached Deepwater Fairgraves (LQF {FairgravesSeenLeagueFlag} set)");
    }

    /// <summary>Whether a crew wave is owed: one raising now, or his life has passed the next wave's threshold.</summary>
    static bool WaveDue(Player player, FairgravesState state, uint bossId)
    {
        if (state.WaveRaiseAt > 0) return true;
        if (state.Waves >= 3 || !player.Area.Monsters.TryGetValue(bossId, out var boss) || boss.Dead) return false;
        int percent = state.Waves == 1 ? WavePercent2 : WavePercent3;
        return state.Waves == 0 || (ulong)boss.Life * 100 <= (ulong)Math.Max(1u, boss.MaxLife) * (ulong)percent;
    }

    /// <summary>The encounter's beats, run by one ticker at a time: the reveal (hidden → 2 with his Emerge and Engage line
    /// → 3 → 4, then the AI takes him) and the crew waves.</summary>
    static async Task StepEncounter(IModuleContext module, Player player, FairgravesState state, uint bossId, bool near, double now)
    {
        if (Interlocked.CompareExchange(ref state.Stepping, 1, 0) != 0) return;
        try
        {
            if (!player.Area.Monsters.TryGetValue(bossId, out var boss) || boss.Dead) return;
            int stage;
            double nextAt;
            lock (state.Gate) (stage, nextAt) = (state.RevealStage, state.RevealNextAt);
            switch (stage)
            {
                case 0:
                {
                    if (!near) return;
                    var at = boss.Walk.Position(now);
                    // 2: EnableRendering and the transform effect (on_transition_to_2), then his Emerge clip from the paused
                    // pose create_state_1 left; the Engage line with it.
                    await DeepwaterBossActions.Transition(player, bossId, boss, 2, "Deepwater Fairgraves");
                    // SkeletonBossEmergeDeepwater.ot client Function music_start: the boss music parameter 0 and the
                    // DeepwaterFairgraves interlude (his death's 2 is the client's own Life on_death).
                    await DeepwaterClientCalls.CallOnMonster(player, bossId, DeepwaterClientCalls.FairgravesType, "music_start", "Deepwater Fairgraves");
                    double seconds = DeepwaterBossActions.ClipSeconds(FairgravesVariety, "Emerge") ?? EmergeFallbackSeconds;
                    if (global::Game.Emerges?.SkillId is ushort emerge)
                        await DeepwaterBossActions.Play(player, bossId, boss, emerge, at, at, seconds, "Emerge (emerge_sword)");
                    if (EngageLine is { } line)
                        await DeepwaterBossActions.Say(player, bossId, line.Npc, line.Row, "Fairgraves_Deepwater_Engage");
                    lock (state.Gate) (state.RevealStage, state.RevealNextAt) = (1, now + seconds);
                    module.Log($"{CharacterName(player)}: Deepwater Fairgraves 0x{bossId:x} rises (Transitionable 2, Emerge {seconds:0.00} s)");
                    return;
                }
                case 1:
                    if (now < nextAt) return;
                    await DeepwaterBossActions.Transition(player, bossId, boss, 3, "Deepwater Fairgraves");
                    lock (state.Gate) (state.RevealStage, state.RevealNextAt) = (2, now + CollidableToTargetable);
                    return;
                case 2:
                    if (now < nextAt) return;
                    await DeepwaterBossActions.Transition(player, bossId, boss, FairgravesActiveTransitionState, "Deepwater Fairgraves");
                    DeepwaterBossActions.Release(player, boss);
                    // music_fight: the boss music parameter 1 as he starts fighting.
                    await DeepwaterClientCalls.CallOnMonster(player, bossId, DeepwaterClientCalls.FairgravesType, "music_fight", "Deepwater Fairgraves");
                    lock (state.Gate) state.RevealStage = 3;
                    module.Log($"{CharacterName(player)}: Deepwater Fairgraves 0x{bossId:x} fights (Transitionable 4)");
                    return;
                default:
                    await StepWaves(module, player, state, bossId, boss, now);
                    return;
            }
        }
        finally { Volatile.Write(ref state.Stepping, 0); }
    }

    /// <summary>A crew wave: he plays his command (<c>EmptyActionFairgravesCommand</c>) when not mid-swing, and halfway
    /// through it two unused corpses fade (<c>spawning = 2</c>) as a crewman rises at each with the Emerge action. With no
    /// corpse left, the crewmen rise around him.</summary>
    static async Task StepWaves(IModuleContext module, Player player, FairgravesState state, uint bossId, SpawnedMonster boss, double now)
    {
        if (state.WaveRaiseAt > 0)
        {
            if (now < state.WaveRaiseAt) return;
            state.WaveRaiseAt = 0;
            await RaiseCrew(module, player, state, bossId, boss, now);
            return;
        }
        if (boss.BusyUntil > now) return;
        state.Waves++;
        double raiseIn = 0;
        if (DeepwaterBossActions.KitSkill(boss, CommandEffect) is ushort command
            && DeepwaterBossActions.ClipSeconds(FairgravesVariety, "Snipe") is double clip)
        {
            var at = boss.Walk.Position(now);
            if (await DeepwaterBossActions.Play(player, bossId, boss, command, at, at, clip, "command (EmptyActionFairgravesCommand)"))
                raiseIn = clip / 2;
        }
        state.WaveRaiseAt = now + Math.Max(0.05, raiseIn);
        module.Log($"{CharacterName(player)}: Deepwater Fairgraves 0x{bossId:x} commands crew wave {state.Waves}/3");
    }

    static async Task RaiseCrew(IModuleContext module, Player player, FairgravesState state, uint bossId, SpawnedMonster boss, double now)
    {
        if (Monsters.Find(CrewVariety) is not { Supported: true } crew) return;
        state.Crew.RemoveAll(id => !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead);
        int room = Math.Min(CrewPerWave, MaxLivingCrew - state.Crew.Count);
        if (room <= 0) return;
        var rng = AreaRng(player);
        var bossAt = boss.Walk.Position(now);
        byte level = boss.Level > 0 ? (byte)Math.Clamp((int)boss.Level, 1, 100) : AreaLevel(player);
        for (int i = 0; i < room; i++)
        {
            (int X, int Y) spot;
            CrewSpawner? corpse = null;
            foreach (var s in state.Spawners)
                if (s.Spawning == 0 && (corpse is null || rng.Next(2) == 0)) corpse = s;
            if (corpse is not null)
            {
                corpse.Spawning = 2;
                spot = player.Layout.Near((corpse.X, corpse.Y));
                await global::Game.SendToAreaMembers(DeepwaterLoot.Members(player), member => SendSpawnerState(member, corpse));
            }
            else
            {
                double angle = rng.NextDouble() * Math.Tau;
                spot = player.Layout.Near((bossAt.X + (int)Math.Round(Math.Cos(angle) * 14), bossAt.Y + (int)Math.Round(Math.Sin(angle) * 14)));
            }
            uint id = await SpawnMonster(player, crew, level, MonsterRarity.Normal, spot.X, spot.Y, alone: false, unrisen: false,
                instanceOwned: true, rotation: (float)(rng.NextDouble() * Math.Tau));
            if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var m)) continue;
            m.NoRewards = true;
            m.SummonerId = bossId;
            m.Aggro = true;
            state.Crew.Add(id);
            if (global::Game.Emerges?.SkillId is ushort emerge)
                await DeepwaterBossActions.Play(player, id, m, emerge, spot, spot,
                    DeepwaterBossActions.ClipSeconds(CrewVariety, "Emerge") ?? 0.8, "Emerge (crewman rises)");
        }
        module.Log($"{CharacterName(player)}: Deepwater Fairgraves 0x{bossId:x} raised {room} crewm{(room == 1 ? "a" : "e")}n (wave {state.Waves}/3)");
    }

    static QuestObject? SpawnerObject(CrewSpawner s)
    {
        if (QuestObjectTypes.Find(CrewSpawnerType) is not { } info || SpawnerStates is not { } states
            || !QuestObject.CanSerialize(info.Components, true)) return null;
        return new QuestObject(s.X, s.Y, info.Components, s.Rotation, s.Height, null, TransitionState: 1)
        {
            StateMachine = states.Set("spawning", s.Spawning),
            IntVariables = new Dictionary<uint, int>
            {
                [QuestObject.VariableHash("RandomNumber")] = s.Variant,
                [QuestObject.VariableHash("RandomNumberPose")] = s.Pose,
            },
        };
    }

    /// <summary>Creates the crew corpses on <paramref name="player"/>'s client in their current state.</summary>
    static async Task CreateSpawners(Player player, FairgravesState state)
    {
        foreach (var s in state.Spawners)
        {
            if (SpawnerObject(s) is not { } obj) return;
            var modPlayer = PlayerOf(player);
            if (!await global::Game.SendWorldCreate(modPlayer, s.Id,
                InstanceEntities.CreateObject(s.Id, InstanceEntities.ObjectTypeHash(CrewSpawnerType), obj.Blob()),
                $"0x02bb FairgravesCrewFastSpawnerDeepwater 0x{s.Id:x} at ({s.X}, {s.Y}) spawning={s.Spawning}"))
                continue;
            await global::Game.SendWorldRecord(modPlayer, s.Id, InstanceProtocol.EnterWakeZone(s.Id));
        }
    }

    static async Task SendSpawnerState(Player player, CrewSpawner s)
    {
        if (QuestObjectTypes.Find(CrewSpawnerType) is not { } info || SpawnerStates is not { } states) return;
        int index = info.Components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        await global::Game.SendWorldRecord(PlayerOf(player), s.Id, InstanceEntities.StateMachineUpdate(s.Id, (byte)index, states.Set("spawning", s.Spawning)),
            $"0x02bc FairgravesCrewFastSpawnerDeepwater 0x{s.Id:x} spawning={s.Spawning}");
    }

    /// <summary><c>GameEvents.MonsterKilled</c> handler: on Deepwater Fairgraves's death, sets <c>QF 47</c>
    /// (<c>a1q6-KilledFairgraves</c>) and <c>LQF 1856</c>, transitions <c>FlameBarrier1</c> from state 1 → 2 (unblocking
    /// both client <c>TriggerableBlockage</c> and server walk map), and drops <see cref="AllflameItemId"/>
    /// (<c>#1536</c>) for each member who lacks <c>LQF 1859</c> and does not carry it. Zero allocations for every
    /// non-Unique kill or kills outside <c>1_1_9</c>.</summary>
    public static async Task OnMonsterKilled(IModuleContext module, MonsterKill kill)
    {
        if (kill.Monster.Rarity != MonsterRarity.Unique) return;
        if (kill.Player.Instance is not { } instance || !States.TryGetValue(instance, out var state)) return;

        lock (state.Gate)
        {
            if (state.KilledInInstance) return;
            bool match = (state.FairgravesId != 0 && kill.Monster.ObjectId == state.FairgravesId)
                || kill.Monster.VarietyId.Equals(FairgravesVariety, StringComparison.Ordinal);
            if (!match) return;
            state.KilledInInstance = true;
            state.Open = true;
        }

        int transIndex = QuestObject.TransitionableIndex(BarrierComponents());
        byte level = (byte)Math.Clamp(kill.Monster.Level > 0 ? kill.Monster.Level : AreaLevel(kill.Player), 1, 100);

        var members = DeepwaterLoot.Members(kill.Player).ToList();
        foreach (var member in members)
        {
            if (!HasLeagueFlag(member, FairgravesSeenLeagueFlag))
                await SetLeagueQuestFlags(member, [FairgravesSeenLeagueFlag]);
            if (!member.Character.HasQuestFlag(KilledFairgravesFlag))
                await SetQuestFlags(member, [KilledFairgravesFlag]);
            if (state.BarrierId != 0)
                ApplyBarrierBlocking(member, state, blocked: false);
            if (NeedsAllflameDrop(member))
                await DropAllflame(module, member, kill.Monster.X, kill.Monster.Y, level);
        }
        if (state.BarrierId != 0)
            await global::Game.SendToAreaMembers(members, async member =>
            {
                if (transIndex >= 0)
                    await global::Game.SendWorldRecord(PlayerOf(member), state.BarrierId,
                        InstanceEntities.TransitionableUpdate(state.BarrierId, (byte)transIndex, BarrierOpenState),
                        $"0x02bc FlameBarrier1 0x{state.BarrierId:x} opens (state {BarrierOpenState})");
                await global::Game.SendWorldRecord(PlayerOf(member), state.BarrierId,
                    InstanceEntities.BlockageUpdate(state.BarrierId, false),
                    $"0x01c6 FlameBarrier1 0x{state.BarrierId:x} unblocked");
            });

        module.Log($"{CharacterName(kill.Player)}: defeated Deepwater Captain Fairgraves; {KilledFairgravesFlag} set, FlameBarrier1 opened");
    }

    /// <summary>Whether the player currently carries <see cref="AllflameItemId"/> in Main, Expanded, Cursor, or Collection.</summary>
    public static bool CarriesAllflame(Player player) =>
        DeepwaterProgression.CarriesQuestItem(player, AllflameItemHash);

    static bool NeedsAllflameDrop(Player player) =>
        !HasLeagueFlag(player, FlameGivenLeagueFlag)
        && !CarriesAllflame(player)
        && !OnGroundFor(player, AllflameItemHash);

    static bool OnGroundFor(Player player, uint typeHash)
    {
        if (player.Instance is not { } instance) return false;
        var ground = instance.Ground;
        foreach (var (id, item) in ground.All())
        {
            if (item.Item.TypeHash != typeHash) continue;
            var (by, shared) = ground.Origin(id);
            if (shared || ReferenceEquals(by, player)) return true;
            if (by is Player other
                && string.Equals(CharacterName(other), CharacterName(player), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static async Task CreateBarrier(Player player, FairgravesState state, bool open)
    {
        var obj = BuildBarrierObject(state.BarrierX, state.BarrierY, state.BarrierRotation, state.BarrierZ, state.BarrierModel, open, state.BarrierScale);
        var modPlayer = PlayerOf(player);
        if (!await global::Game.SendWorldCreate(modPlayer, state.BarrierId,
            InstanceEntities.CreateObject(state.BarrierId, InstanceEntities.ObjectTypeHash(FlameBarrierType), obj.Blob()),
            $"0x02bb FlameBarrier1 0x{state.BarrierId:x} at ({state.BarrierX}, {state.BarrierY}) ({(open ? "open" : "blocked")})"))
            return;
        await global::Game.SendWorldRecord(modPlayer, state.BarrierId, InstanceProtocol.EnterWakeZone(state.BarrierId));
        ApplyBarrierBlocking(player, state, blocked: !open);
    }

    static async Task OpenBarrierForAll(Player player, FairgravesState state)
    {
        lock (state.Gate) state.Open = true;
        if (state.BarrierId == 0) return;
        int transIndex = QuestObject.TransitionableIndex(BarrierComponents());
        var members = DeepwaterLoot.Members(player).ToList();
        foreach (var member in members)
            ApplyBarrierBlocking(member, state, blocked: false);
        await global::Game.SendToAreaMembers(members, async member =>
        {
            if (transIndex >= 0)
                await global::Game.SendWorldRecord(PlayerOf(member), state.BarrierId,
                    InstanceEntities.TransitionableUpdate(state.BarrierId, (byte)transIndex, BarrierOpenState),
                    $"0x02bc FlameBarrier1 0x{state.BarrierId:x} opens (state {BarrierOpenState})");
            await global::Game.SendWorldRecord(PlayerOf(member), state.BarrierId,
                InstanceEntities.BlockageUpdate(state.BarrierId, false),
                $"0x01c6 FlameBarrier1 0x{state.BarrierId:x} unblocked");
        });
    }

    static void ApplyBarrierBlocking(Player player, FairgravesState state, bool blocked)
    {
        if (!blocked)
        {
            player.RemoveBlocker(state.BarrierId);
            bool removed = player.DoorBarriers.Remove(state.BarrierId);
            removed |= player.SightDoorBarriers.Remove(state.BarrierId);
            if (removed) player.UpdateBarrier();
            return;
        }
        string model = string.IsNullOrEmpty(state.BarrierModel) ? FlameBarrierModel : state.BarrierModel;
        if (File.Exists(GameServer.Data.Ggpk.GamePack.DefaultFile))
        {
            var hull = ServerLevels.ModelWalkCells(model, state.BarrierX, state.BarrierY, state.BarrierRotation, state.BarrierScale);
            if (hull.Count > 0)
            {
                player.RemoveBlocker(state.BarrierId);
                player.DoorBarriers[state.BarrierId] = hull;
                if (ServerLevels.HasModelHull(model))
                    player.SightDoorBarriers[state.BarrierId] = ServerLevels.ModelSightCells(model, state.BarrierX, state.BarrierY, state.BarrierRotation, state.BarrierScale);
                else
                    player.SightDoorBarriers.Remove(state.BarrierId);
                player.UpdateBarrier();
                return;
            }
        }
        player.SetBlocker(state.BarrierId, state.BarrierX, state.BarrierY, BarrierBlockSize);
    }

    static async Task DropAllflame(IModuleContext module, Player player, int x, int y, byte level)
    {
        if (!GameEvents.AllowsLoot(player)) return;
        if (ItemsFor(player).Find(AllflameItemId) is not { Supported: true } type)
        {
            module.Log($"{CharacterName(player)}: {AllflameItemId} is not supported; Fairgraves cannot drop Allflame");
            return;
        }
        var at = player.Layout.Near((x, y));
        var ground = new WorldItemObject(at.X, at.Y, ItemCatalog.Create(type) with { ItemLevel = level });
        // Quest items stay private to each eligible player (SharedGround.cs).
        uint id = player.Instance.Ground.Add(ground, player, shared: false);
        await SendGroundItem(player, id, ground,
            $"Deepwater Fairgraves drops {type.Name}", justDropped: true);
    }

    static bool HasLeagueFlag(Player player, int flag) =>
        player.Character.LeagueQuestFlags.Contains(flag);

    static byte AreaLevel(Player player) =>
        (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
}

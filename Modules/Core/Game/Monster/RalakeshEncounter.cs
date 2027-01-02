using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 7 — The Ashen Fields (<c>2_7_7</c>) Ralakesh possession encounter covering all 4 avatars
/// (<c>Greust[5724]</c>, or spared Act 2 bandit <c>Oak[5731]</c>, <c>Alira[5734]</c>, <c>Kraityn[5737]</c>):
/// <list type="bullet">
/// <item>Greust waits for the Enthralled Dire Wolf and Enraptured Hellion before joining combat.</item>
/// <item>Below 75% life Greust periodically gains Ralakesh's Blessing and throws a barrage.</item>
/// <item>The spared bandits transform at half life, recover life and summon reinforcements.</item>
/// </list>
/// </summary>
internal sealed class RalakeshEncounter : IEncounter
{
    public const string Area = "2_7_7";
    public const string Greust = "Metadata/Monsters/Ralakesh/Greust/Greust";         // MV 5724
    public const string Oak = "Metadata/Monsters/Ralakesh/Oak/Oak";                  // MV 5731
    public const string Alira = "Metadata/Monsters/Ralakesh/Alira/Alira";            // MV 5734
    public const string Kraityn = "Metadata/Monsters/Ralakesh/Kraityn/Kraityn";      // MV 5737

    public const string BearSpirit = "Metadata/Monsters/Bandits/BearBandit2";        // MV 89
    public const string BoarSpirit = "Metadata/Monsters/Bandits/BoarBandit2";        // MV 93
    public const string StagSpirit = "Metadata/Monsters/Bandits/StagBandit2";        // MV 84

    const string GreustArcher = "Metadata/Monsters/Ralakesh/Greust/GreustArcher";             // MV 5729
    const string GreustBandit = "Metadata/Monsters/Ralakesh/Greust/GreustMeleeBandit";        // MV 5730
    const string OakArcher = "Metadata/Monsters/Ralakesh/Oak/OakArcher";
    const string OakBandit = "Metadata/Monsters/Ralakesh/Oak/OakMeleeBandit";
    const string AliraArcher = "Metadata/Monsters/Ralakesh/Alira/AliraArcher_";
    const string AliraBandit = "Metadata/Monsters/Ralakesh/Alira/AliraMeleeBandit";
    const string KraitynArcher = "Metadata/Monsters/Bandits/BanditBowKraitynSpecific";
    const string KraitynBandit = "Metadata/Monsters/Bandits/BanditMeleePunctureKraitynSpecific";

    const string RalakeshSceneType = "Metadata/Monsters/Ralakesh/Ralakesh";
    const string RalakeshSceneKey = "RalakeshScene/Actor";
    const string RalakeshDeadFlag = "boss-phase:Ralakesh:scene-dead";
    const double RalakeshDeathDelay = 7.5;
    const int MaxLivingGreustBandits = 18;
    // 5, 5, 4 before Greust releases
    static readonly (int Archers, int Melee)[] GreustIntroWaves = [(2, 3), (2, 3), (2, 2)];
    // 4th group of 4 during fight
    static readonly (int Archers, int Melee) GreustCombatWave = (2, 2);
    static string GreustWaveFlag(int index) => $"boss-phase:Ralakesh:greust-wave-{index}";
    const ushort DefaultChangeToStance1Skill = 0x16c7; // ActionTypes ChangeToStance1 HASH16 (5831) & 0x3fff
    static ushort ChangeToStance1Skill(Player runner) =>
        Game.SkillsFor(runner).ActionSkillId("ChangeToStance1") ?? DefaultChangeToStance1Skill;

    const string PhaseKey = "Ralakesh";
    const string BeastPhaseKey = "GreustBeasts";
    static readonly string[] Beasts =
    [
        "Metadata/Monsters/Lion/WolfBossGreust",       // MV 334
        "Metadata/Monsters/Hellion/HellionBossGreust", // MV 362
    ];
    static readonly int[] PhaseThresholds = [50];
    // Greust's VollCharge has a 700 ms start and a 533 ms end. At both 20 and 42 cells
    // the native action covers the distance in about 250 ms between those clips.
    const double ChargeWindup = 0.700, ChargeTravel = 0.250, ChargeRecovery = 0.533;
    static readonly IReadOnlyDictionary<uint, int> ChargeMaim = new Dictionary<uint, int> { [Stat.MovementVelocityPlusPct] = -30 };
    const int Blessing = 8450, SpearThrow = 4781;
    const ushort RalakeshBuffRow = 892; // ralakesh_buff
    const string BlessingStatsKey = "ralakesh_blessing_empower";

    static readonly IReadOnlyDictionary<uint, int> BlessingEmpowerStats = new Dictionary<uint, int>
    {
        [Stat.AttackSpeedPlusPct] = 30,
        [Stat.CastSpeedPlusPct] = 30,
        [Stat.BaseMovementVelocityPlusPct] = 20,
        [Stat.PhysicalDamagePlusPct] = 25,
    };

    const string BuffActivateArt = "Metadata/Effects/Spells/monsters_effects/act7/ralakesh_totem/ralakesh_buff_activate.ao";
    const string BuffActiveArt = "Metadata/Effects/Spells/monsters_effects/act7/ralakesh_totem/ralakesh_buff_active.ao";
    const string SpearExplodeArt = "Metadata/Effects/Spells/monsters_effects/act7/ralakesh_totem/greustspearexplode.ao";
    const string VolatileOrbArt = "Metadata/Effects/Spells/monsters_effects/act7/ralakesh_totem/alira_volatile_dead/volatiledead_fireorb.ao";
    const string VolatileAoeArt = "Metadata/Effects/Spells/monsters_effects/act7/ralakesh_totem/alira_volatile_dead/volatiledead_aoe.ao";
    const string DesecrateArt = "Metadata/Effects/Spells/desecrate/center.ao";

    // Per-instance fight and per-player hazard state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    readonly Dictionary<Player, ArenaHazards.Exposure> desecrateExposures = [];
    Fight? fight;
    bool deadSceneBound;

    public RalakeshEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    EncounterRng Rng => context.Rng;
    BossCombat Combat => context.Combat;

    // Bind runs once after victory when re-entering an instance whose Ralakesh scene object needs its state-2 create.
    public bool NeedsBind => !deadSceneBound && context.Instance.HasState(RalakeshDeadFlag);

    public async Task Bind(Player viewer)
    {
        if (deadSceneBound || viewer.Layout.Id != Area || viewer.Paused || viewer.Closed || viewer.LeavingArea
            || !viewer.Connection.PlayerSent || !viewer.Instance.HasState(RalakeshDeadFlag))
            return;
        try
        {
            if (await EnsureDeadRalakeshSceneBound(viewer))
                deadSceneBound = true;
        }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex)) { }
    }

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        if (fight is null)
        {
            if (deadSceneBound) return;
            if (!HasBoss(runner)) return;
            fight = new Fight(this, runner);
        }
        await fight.Step(runner, now);
        if (fight is not null && fight.IsFinished)
        {
            deadSceneBound = true;
            fight = null;
        }
    }

    public Task Leaving(Player player)
    {
        if (desecrateExposures.TryGetValue(player, out var exposure)) exposure.Last = double.NaN;
        desecrateExposures.Remove(player);
        fight?.OnPlayerLeaving(player);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        fight?.StopAndClear();
        fight = null;
        deadSceneBound = false;
        foreach (var exposure in desecrateExposures.Values) exposure.Last = double.NaN;
        desecrateExposures.Clear();
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player)
    {
        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && Alive(m) && IsAvatar(m.Variety?.Id))
                return true;
        return player.Instance.HasState(PhaseFlag(PhaseKey, 1))
            && !player.Instance.HasState(RalakeshDeadFlag);
    }

    static void ReplaceRalakeshAreaCreate(GameArea targetArea, uint id, QuestObject state2Obj)
    {
        var createBytes = InstanceEntities.CreateObject(
            id, InstanceEntities.ObjectTypeHash(RalakeshSceneType), state2Obj.Blob());
        targetArea.Objects.ReplaceCreate(id, createBytes,
            $"0x02bb Ralakesh scene 0x{id:x} replaced create (TransitionState=2)");
    }

    static async Task<bool> EnsureDeadRalakeshSceneBound(Player viewer)
    {
        if (QuestObjectTypes.Find(RalakeshSceneType) is not { } info || !QuestObject.CanSerialize(info.Components))
            return true;
        var area = viewer.Area;
        var world = viewer.Instance.World;
        if (world.SceneObjects.TryGetValue(RalakeshSceneKey, out var existing))
        {
            var updated = existing.Object.TransitionState == 2
                ? existing.Object
                : existing.Object with { TransitionState = 2 };
            if (!area.Objects.Has(existing.Id))
            {
                bool created;
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = null;
                try
                {
                    created = await Game.SendWorldCreate(viewer, existing.Id,
                        () => InstanceEntities.CreateObject(existing.Id,
                            InstanceEntities.ObjectTypeHash(existing.Type), updated.Blob()),
                        "[Ralakesh] dead scene actor", wake: true);
                }
                finally { Program.ViewOf.Value = prevView; }
                if (!created) return false;
                if (!ReferenceEquals(updated, existing.Object))
                    world.SceneObjects[RalakeshSceneKey] = (existing.Id, existing.Type, updated);
                Game.Scenes(viewer).Add(existing.Id);
            }
            else
            {
                if (!ReferenceEquals(updated, existing.Object))
                {
                    int trIdx = QuestObject.TransitionableIndex(info.Components);
                    if (trIdx >= 0)
                    {
                        var bytes = InstanceEntities.TransitionableUpdate(existing.Id, (byte)trIdx, 2);
                        bool sent;
                        var prevView = Program.ViewOf.Value;
                        Program.ViewOf.Value = null;
                        try
                        {
                            sent = await Game.SendWorldRecord(viewer, existing.Id, () => bytes,
                                $"0x02bc Ralakesh scene 0x{existing.Id:x} dead state (Transitionable -> 2)");
                        }
                        finally { Program.ViewOf.Value = prevView; }
                        if (!sent) return false;
                    }
                    world.SceneObjects[RalakeshSceneKey] = (existing.Id, existing.Type, updated);
                }
                ReplaceRalakeshAreaCreate(area, existing.Id, updated);
                Game.Scenes(viewer).Add(existing.Id);
            }
            return true;
        }
        var rp = AreaPlacements(viewer).Of(RalakeshSceneType).FirstOrDefault();
        if (rp is null) return true;
        string? model = info.OwnModel ? null : (string.IsNullOrEmpty(rp.Model) ? info.Model : rp.Model);
        uint id = world.TakeObjectId();
        var obj = new QuestObject(rp.X, rp.Y, info.Components, rp.Rotation, rp.Z, model, TransitionState: 2)
        {
            Flipped = rp.Flipped,
            Scale = rp.Scale > 0 && float.IsFinite(rp.Scale) ? rp.Scale : 1f,
        };
        bool sentCreate;
        var prevNewView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        try
        {
            sentCreate = await Game.SendWorldCreate(viewer, id,
                () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(RalakeshSceneType), obj.Blob()),
                "[Ralakesh] dead scene actor", wake: true);
        }
        finally { Program.ViewOf.Value = prevNewView; }
        if (!sentCreate) return false;
        world.SceneObjects[RalakeshSceneKey] = (id, RalakeshSceneType, obj);
        Game.Scenes(viewer).Add(id);
        return true;
    }

    static bool IsAvatar(string? id) => id is Greust or Oak or Alira or Kraityn;

    ArenaHazards.Exposure ExposureFor(Player player) =>
        desecrateExposures.TryGetValue(player, out var exposure) ? exposure : desecrateExposures[player] = new();

    bool TryExposure(Player player, out ArenaHazards.Exposure exposure) =>
        desecrateExposures.TryGetValue(player, out exposure!);

    void ResetExposures()
    {
        foreach (var exposure in desecrateExposures.Values) exposure.Last = double.NaN;
    }

    sealed record DesecratePatch((int X, int Y) At, double Ends, double Radius);

    sealed class Fight
    {
        readonly RalakeshEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        readonly (int X, int Y)? eliteSpawn;
        readonly GlyphQuest.Placement? ralakeshPlacement;
        readonly List<(int X, int Y)> archerSpawners;
        readonly List<(int X, int Y)> banditSpawners;
        uint[]? beastIds;
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        BossCombat Combat => encounter.Combat;
        readonly List<(int X, int Y)> spawnerSpots;

        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        ScheduledHit? greustCharge;
        int? blessingAction;
        double blessingContact, blessingEnds, nextBlessingAt, nextBarrageAt;
        readonly List<DesecratePatch> desecrates = [];
        readonly HashSet<uint> adds = [];

        uint bossId, ralakeshSceneId, pendingSceneId;
        int ralakeshTrIdx = -1;
        bool initialized, transforming, blessed, cleaned, stopped, bossSeen, ralakeshDead;
        double transformEndsAt, immortalEndsAt, nextChaseAt, nextPrimaryAt, nextSecondaryAt, nextMobilityAt, nextAddAt;
        double beastsWaitEndsAt, nextIntroWaveAt, nextGreustWaveAt;
        double ralakeshDeathAt = double.PositiveInfinity;

        public bool IsFinished =>
            cleaned && ralakeshDead && ralakeshDeathAt == double.PositiveInfinity
            && effects.Count == 0 && hits.Count == 0 && desecrates.Count == 0;

        public Fight(RalakeshEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            var elites = placed.Of("Metadata/Monsters/Ralakesh/EliteSpawnLocator");
            if (elites.FirstOrDefault() is { } elite) eliteSpawn = (elite.X, elite.Y);
            ralakeshPlacement = placed.Of(RalakeshSceneType).FirstOrDefault();
            archerSpawners = [.. placed.Of("Metadata/Monsters/Ralakesh/ArcherSpawnLocator").Select(p => (p.X, p.Y))];
            banditSpawners = [.. placed.Of("Metadata/Monsters/Ralakesh/BanditSpawnLocator").Select(p => (p.X, p.Y))];
            spawnerSpots = [.. banditSpawners.Concat(archerSpawners).Concat(elites.Select(p => (p.X, p.Y)))];
        }

        public void OnPlayerLeaving(Player leaving)
        {
            if (ralakeshDeathAt < double.PositiveInfinity
                && !leaving.Instance.PlayersSnapshot.Any(p => !ReferenceEquals(p, leaving)
                    && ReferenceEquals(p.Instance, leaving.Instance) && !p.Closed && !p.LeavingArea))
            {
                // Last viewer leaving while the post-death transition is pending: replace the retained Area.Objects
                // create with state 2 BEFORE settling RalakeshDeadFlag so re-entrants receive create_transitioned.
                ralakeshDeathAt = double.PositiveInfinity;
                if (world.SceneObjects.TryGetValue(RalakeshSceneKey, out var entry))
                {
                    var updated = entry.Object.TransitionState == 2
                        ? entry.Object
                        : entry.Object with { TransitionState = 2 };
                    world.SceneObjects[RalakeshSceneKey] = (entry.Id, entry.Type, updated);
                    uint sceneId = ralakeshSceneId != 0 ? ralakeshSceneId : entry.Id;
                    if (sceneId != 0)
                        ReplaceRalakeshAreaCreate(area, sceneId, updated);
                }
                ralakeshDead = true;
                leaving.Instance.SetState(RalakeshDeadFlag);
            }
        }

        public void StopAndClear()
        {
            stopped = true;
            ralakeshDeathAt = double.PositiveInfinity;
            uint savedBoss = bossId;
            List<uint> retireMonsters = [.. adds];
            if (beastIds is not null)
                foreach (uint bid in beastIds)
                    if (bid != 0) retireMonsters.Add(bid);
            uint[] effectIds = effects.Count > 0 ? [.. effects.Select(f => f.Id)] : [];

            beastIds = null;
            adds.Clear();
            effects.Clear();
            hits.Clear();
            desecrates.Clear();
            greustCharge = null;

            void Retire(GameArea current)
            {
                if (retireMonsters.Count > 0) RetireMonsters(current, world, retireMonsters);
                if (effectIds.Length > 0) ArenaHazards.RetireObjects(current, effectIds);
                if (savedBoss != 0 && current.Monsters.TryGetValue(savedBoss, out var b))
                {
                    if (b.Variety?.Id == Greust) b.EntranceGrace = false;
                    ClearInvulnerableOnUnload(current, savedBoss, b, CannotBeDamagedBuff);
                    b.RemoveTemporaryStats(BlessingStatsKey);
                    b.RebuildStats();
                    current.Buffs.Clear(savedBoss, RalakeshBuffRow, savedBoss);
                }
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            if (greustCharge is { } charge) StepCharge(charge, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);
            for (int i = desecrates.Count - 1; i >= 0; i--)
                if (now >= desecrates[i].Ends)
                    desecrates.RemoveAt(i);

            bool persistedDead = runner.Instance.HasState(RalakeshDeadFlag)
                || (runner.Instance.HasState(PhaseFlag(PhaseKey, 1))
                    && ralakeshDeathAt == double.PositiveInfinity && !cleaned);
            await EnsureRalakeshScene(runner, dead: persistedDead);
            await StepRalakeshDeathTimer(runner, now);

            // Read the avatar by its remembered id first; scan the area only when that lookup is gone.
            SpawnedMonster? boss = null;
            if (bossId != 0 && runner.Area.Monsters.TryGetValue(bossId, out var cached)
                && cached.Hostile && IsAvatar(cached.Variety?.Id))
            {
                boss = cached;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && IsAvatar(pair.Value.Variety?.Id))
                    {
                        bossId = pair.Key;
                        boss = pair.Value;
                        break;
                    }
                }
            }
            if (boss is null)
            {
                if ((bossSeen || persistedDead) && !cleaned) await Cleanup(runner, null, now);
                return;
            }
            bossSeen = true;

            if (!Alive(boss))
            {
                if (!cleaned) await Cleanup(runner, boss, now);
                return;
            }

            string avatar = boss.Variety!.Id;
            // Only the spared bandits have a life floor and a permanent, saved transformation.
            if (avatar == Greust && boss.LifePhases is { NextPercent: > 0 } or { Completed: > 0 })
                boss.LifePhases = new([]);
            SyncSavedPhases(runner.Instance, boss, PhaseKey, avatar == Greust ? [] : PhaseThresholds);
            if (avatar == Greust) StepBlessing(runner, boss, now);
            var pos = boss.Walk.Position(now);
            // Both sides of the gate share town_entrance.arm. The arena floor is within 95 cells
            // of the Ralakesh scene marker, and the nearest walkable ground outside is 131 cells away.
            var target = MonsterPerception.NearestLiving(runner, runner.Frames.Players(), pos, now, 130,
                p => Game.MonsterShown(p, bossId) && !Game.MonsterAsleep(p, bossId)
                    && (ralakeshPlacement is not { } marker
                        || Distance(p.Walk.Position(now), (marker.X, marker.Y)) <= 110));
            if (target is null) boss.Target = null;
            // Restored fights can already be underway, including saves from before the opening wave.
            if (!initialized && avatar == Greust && boss.Life == boss.MaxLife
                && boss.LifePhases!.Completed == 0 && !IsStarted(runner.Instance, PhaseKey)
                && await WaitingForBeasts(runner, boss, pos, target is not null, now))
                return;

            if (avatar != Greust)
            {
                if (!initialized)
                {
                    // Wait for an arena target before starting a fresh fight and binding skills.
                    if (target is null && boss.Life == boss.MaxLife && boss.LifePhases!.Completed == 0) return;
                    initialized = true;
                    boss.Aggro = true;
                    MarkStarted(runner.Instance, PhaseKey);
                    await BindEffects(runner, bossId, boss, AvatarEffects(avatar));
                    await EnsureBossBar(runner, bossId, boss);
                    if (boss.LifePhases!.Completed > 0)
                        ApplyBlessingEmpower(runner, boss);
                    nextPrimaryAt = now + 3.5;
                    nextSecondaryAt = now + 6.5;
                    nextMobilityAt = now + 5.0;
                    nextAddAt = now + 10.0;
                    Console.WriteLine($"[gateway] Ralakesh controller active for {boss.Variety.Name} (0x{bossId:x}, blessed={blessed})");
                }
                else
                {
                    await EnsureBossBar(runner, bossId, boss);
                }

                await StepDesecrateGround(runner, boss, now);

                // End Oak's brief Immortal Call invulnerability
                if (immortalEndsAt > 0 && now >= immortalEndsAt)
                {
                    immortalEndsAt = 0;
                    if (!transforming)
                        SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
                }

                // Finish 50% RalakeshBlessing[8450] transformation even if the target left range.
                if (transforming)
                {
                    if (now < transformEndsAt) return;
                    transforming = false;
                    SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
                    ApplyBlessingEmpower(runner, boss);
                    uint healTo = (uint)Math.Min((ulong)boss.MaxLife, (ulong)boss.Life + (ulong)Math.Max(1, boss.MaxLife / 4));
                    await HealBoss(runner, bossId, boss, healTo, "[Ralakesh] Blessing heal");
                    await SpawnPossessionWave(runner, boss, avatar, pos);
                    MarkPhaseCompleted(runner.Instance, PhaseKey, 0);
                    boss.LifePhases!.Finish();
                    nextPrimaryAt = now + 1.5;
                    nextSecondaryAt = now + 3.5;
                    Console.WriteLine($"[gateway] Ralakesh: {boss.Variety.Name} possessed — empowered Blessing skills active");
                    return;
                }

                // Trigger or resume 50% HP RalakeshBlessing[8450] (including after hot-reload mid-possession)
                var phases = boss.LifePhases!;
                if (!blessed && phases.Completed < 1 && (phases.Active || phases.Begin(boss.Life, boss.MaxLife)))
                {
                    transforming = true;
                    transformEndsAt = now + 2.0;
                    SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
                    await CastAction(runner, bossId, boss, 8450, pos, 2.0, now, "[Ralakesh] Blessing possession",
                        targetObjectId: BoundRalakeshTargetId(runner));
                    await SpawnTimedEffect(runner, effects, pos, BuffActivateArt, now + 2.4, scale: 1.35f);
                    return;
                }

                if (immortalEndsAt == 0 && boss.Effects[Stat.BaseCannotBeDamaged] != 0)
                    SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
            }

            if (target is null) return;

            if (!initialized)
            {
                initialized = true;
                boss.Aggro = true;
                bool wasStarted = IsStarted(runner.Instance, PhaseKey);
                MarkStarted(runner.Instance, PhaseKey);
                await BindEffects(runner, bossId, boss, AvatarEffects(avatar));
                await EnsureBossBar(runner, bossId, boss);
                // Re-entering an already-active Greust fight ensures BanditLordBase is collidable (state 2).
                if (avatar == Greust && wasStarted
                    && (!runner.Instance.World.MonsterOrigins.TryGetValue(bossId, out var gOrigin)
                        || gOrigin.Object.TransitionState < 2))
                {
                    await SetMonsterTransition(runner, bossId, boss, 2,
                        $"0x02bc Greust 0x{bossId:x} restored active (Transitionable -> 2)");
                }
                nextPrimaryAt = now + 3.5;
                nextSecondaryAt = now + 6.5;
                nextMobilityAt = now + 5.0;
                nextAddAt = now + 10.0;
                nextGreustWaveAt = now + 8.0;
                Console.WriteLine($"[gateway] Ralakesh controller active for {boss.Variety.Name} (0x{bossId:x}, blessed={blessed})");
            }
            else
            {
                if (avatar == Greust) await EnsureBossBar(runner, bossId, boss);
            }
            boss.Target = target;

            if (avatar == Greust)
            {
                if (now >= nextGreustWaveAt && !runner.Instance.HasState(GreustWaveFlag(GreustIntroWaves.Length)))
                {
                    nextGreustWaveAt = now + 6.0;
                    await TrySpawnGreustBanditWave(runner, boss, pos, GreustIntroWaves.Length,
                        GreustCombatWave.Archers, GreustCombatWave.Melee);
                }
                if (CanAct(boss, now)) await StepGreust(runner, boss, target, now);
                return;
            }

            if (!CanAct(boss, now)) return;

            // Periodic reinforcement adds while possessed
            if (blessed && now >= nextAddAt)
            {
                nextAddAt = now + 15.0;
                int living = adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                if (living < 4)
                    await SpawnAvatarBandits(runner, boss, avatar, pos, count: 2);
            }

            switch (avatar)
            {
                case Oak: await StepOak(runner, boss, target, now); break;
                case Alira: await StepAlira(runner, boss, target, now); break;
                case Kraityn: await StepKraityn(runner, boss, target, now); break;
            }
        }

        async Task<bool> WaitingForBeasts(Player runner, SpawnedMonster boss, (int X, int Y) pos, bool awake, double now)
        {
            if (!boss.EntranceGrace)
            {
                boss.EntranceGrace = true;
                boss.Aggro = false;
                boss.Target = null;
                SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
            }

            if (beastIds is null)
            {
                if (!awake) return true;
                beastIds = new uint[Beasts.Length];
                // The Fortress Encampment has one elite locator. Flank it on walkable ground.
                var center = eliteSpawn ?? pos;
                double angle = Math.Atan2(center.Y - pos.Y, center.X - pos.X) + Math.PI / 2;
                for (int i = 0; i < Beasts.Length; i++)
                {
                    if (runner.Instance.HasState(PhaseFlag(BeastPhaseKey, i))) continue;
                    var spot = RingSpot(runner, center, angle + i * Math.PI, 10);
                    beastIds[i] = await SpawnAdd(runner, Beasts[i], boss.Level, spot, bossId, adds,
                        rarity: MonsterRarity.Unique, ownedCurrent: () => !stopped && !cleaned && Alive(boss));
                    if (stopped || cleaned || !Alive(boss)) return true;
                    if (beastIds[i] == 0)
                        Console.WriteLine($"[gateway] Greust could not spawn {Beasts[i]}, skipping missing beast");
                }
                var (wave0Archers, wave0Melee) = GreustIntroWaves[0];
                if (await TrySpawnGreustBanditWave(runner, boss, pos, 0, wave0Archers, wave0Melee))
                    nextIntroWaveAt = now + 4.5;
                else
                    nextIntroWaveAt = now + 1.0;
                if (beastsWaitEndsAt == 0) beastsWaitEndsAt = now + 45.0;
            }

            // Stagger the 3 authored intro bandit waves (5 / 5 / 4) before Greust steps down.
            int nextIntro = NextPendingIntroWave(runner.Instance);
            if (awake && nextIntro < GreustIntroWaves.Length)
            {
                int livingBandits = CountLivingGreustBandits();
                if (now >= nextIntroWaveAt || livingBandits <= 3)
                {
                    var (archers, melee) = GreustIntroWaves[nextIntro];
                    if (await TrySpawnGreustBanditWave(runner, boss, pos, nextIntro, archers, melee))
                        nextIntroWaveAt = now + 4.5;
                    else
                        nextIntroWaveAt = now + 1.5;
                }
            }

            bool living = false;
            for (int i = 0; i < beastIds.Length; i++)
            {
                if (beastIds[i] == 0) continue;
                if (area.Monsters.TryGetValue(beastIds[i], out var beast) && Alive(beast))
                    living = true;
                else
                {
                    MarkPhaseCompleted(runner.Instance, BeastPhaseKey, i);
                    beastIds[i] = 0;
                }
            }
            if (living && beastsWaitEndsAt > 0 && now >= beastsWaitEndsAt)
            {
                // Watchdog for unreachable/stuck beasts: never hold Greust invulnerable forever.
                List<uint> leftover = [];
                for (int i = 0; i < beastIds.Length; i++)
                {
                    if (beastIds[i] == 0) continue;
                    if (area.Monsters.TryGetValue(beastIds[i], out var beast) && Alive(beast)) leftover.Add(beastIds[i]);
                    MarkPhaseCompleted(runner.Instance, BeastPhaseKey, i);
                    beastIds[i] = 0;
                }
                if (leftover.Count > 0) await RetireMonsters(runner, leftover);
                living = false;
                beastsWaitEndsAt = 0;
                Console.WriteLine("[gateway] Greust beast wait timed out; retiring remaining beasts and starting combat");
            }
            if (!living && awake && NextPendingIntroWave(runner.Instance) < GreustIntroWaves.Length)
                nextIntroWaveAt = Math.Min(nextIntroWaveAt, now + 0.4);
            bool waitMoreIntro = beastsWaitEndsAt > 0 && now < beastsWaitEndsAt
                && NextPendingIntroWave(runner.Instance) < GreustIntroWaves.Length;
            if (living || !awake || waitMoreIntro)
                return true;

            if (!await ReleaseGreustFromStance(runner, boss, pos, now))
                return true;
            beastsWaitEndsAt = 0;
            boss.EntranceGrace = false;
            SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
            return false;
        }

        static int NextPendingIntroWave(InstanceState instance)
        {
            for (int i = 0; i < GreustIntroWaves.Length; i++)
                if (!instance.HasState(GreustWaveFlag(i)))
                    return i;
            return GreustIntroWaves.Length;
        }

        int CountLivingGreustBandits()
        {
            adds.RemoveWhere(id => !area.Monsters.TryGetValue(id, out var m) || !Alive(m));
            int count = 0;
            foreach (uint id in adds)
                if (area.Monsters.TryGetValue(id, out var m) && Alive(m)
                    && m.Variety?.Id is GreustArcher or GreustBandit)
                    count++;
            return count;
        }

        async Task<bool> ReleaseGreustFromStance(Player runner, SpawnedMonster boss, (int X, int Y) pos, double now)
        {
            // BanditLordBase.ot: basic_action = "ChangeToStance1", create_untransitioned = RemoveCollidability(),
            // on_transition = MakeCollidable().
            var actor = ActionActor(runner);
            ushort stanceSkill = ChangeToStance1Skill(actor);
            ushort seq = boss.NextSequence();
            int prevGen = boss.ActionGeneration;
            int nextGen = ++boss.ActionGeneration;
            int trIdx = boss.Variety is { } v ? QuestObject.TransitionableIndex(v.ComponentsOrBase) : -1;
            byte[]? trBytes = trIdx >= 0 ? InstanceEntities.TransitionableUpdate(bossId, (byte)trIdx, 2) : null;
            byte[] actStart = InstanceProtocol.ActionStarted(bossId, pos.X, pos.Y, pos.X, pos.Y,
                stanceSkill, seq, actor.MonsterOrderFlags, targetObjectId: bossId);
            byte[] actEnd = InstanceProtocol.ActionEnded(bossId);
            bool sent = await Game.SendWorldRecordsResult(actor, bossId, () =>
                trBytes is not null ? [trBytes, actStart, actEnd] : [actStart, actEnd],
                $"0x01ab Greust 0x{bossId:x} ChangeToStance1 (0x{stanceSkill:x4}, Transitionable -> 2)",
                still: () => !stopped && Alive(boss));
            if (!sent)
            {
                if (boss.ActionGeneration == nextGen) boss.ActionGeneration = prevGen;
                return false;
            }
            boss.BusyUntil = Math.Max(boss.BusyUntil, now + 0.9);
            if (world.MonsterOrigins.TryGetValue(bossId, out var origin))
                world.MonsterOrigins[bossId] = origin with
                {
                    Object = origin.Object with { TransitionState = 2 },
                };
            return true;
        }

        static int[] AvatarEffects(string avatar) => avatar switch
        {
            Greust => [406, 4364, SpearThrow, 5586, Blessing, BossMoves.GreustSpearBarrageEffect],
            Oak => [406, 128, 310, 271, 846, 8853, 8450, 8854],
            Alira => [406, 6026, 8754, 8450, 3265, 8755],
            _ => [406, 319, 1551, 1095, 8450, 5884, 2672],
        };

        void ApplyBlessingEmpower(Player runner, SpawnedMonster boss)
        {
            blessed = true;
            boss.SetTemporaryStats(BlessingStatsKey, BlessingEmpowerStats);
            boss.RebuildStats();
            runner.Area.Buffs.Set(bossId, new(RalakeshBuffRow, bossId));
        }

        async Task<bool> StartCharge(Player runner, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) aim, double now)
        {
            if (boss.Walk.MovementBlocked(now)) return false;
            foreach (var cell in ClientPathfinder.Line(from, aim))
                if (runner.Barrier.Contains(cell) || cell != from && !boss.Walk.Floor(cell.X, cell.Y)) return false;

            // The native action carries the client to the locked cell. A relocation here skips the windup.
            double hold = ChargeWindup + ChargeTravel + ChargeRecovery + runner.LockstepActionTail;
            if (await CastAction(runner, bossId, boss, 4364, aim, hold, now, "[Greust] Charge", useMonsterOrder: true) is not { } gen)
                return false;
            var attack = PhysicalAttack(boss, 1.1, 13) with
            {
                SkillId = SkillIdFor(boss, 4364), Effect = 4364,
                HitDebuffs = [new(Game.MaimedBuffRow, ChargeMaim, Game.MaimSeconds)],
            };
            greustCharge = new(now + ChargeWindup + ChargeTravel, bossId, boss, aim, 13, attack, gen);
            return true;
        }

        void StepCharge(ScheduledHit charge, double now)
        {
            var source = charge.Source;
            var walk = source.Walk;
            if (!Alive(source) || source.WorldHidden || source.ActionGeneration != charge.Generation || Formulas.ActionFactor(source, now) == 0)
            {
                if (walk.Slides && walk.Destination == charge.Spot) walk.StopAt(now);
                greustCharge = null;
                return;
            }
            if (now < charge.At - ChargeTravel) return;
            if (!walk.Slides || walk.Destination != charge.Spot)
                walk.SlideToRoundedCell(walk.Position(now), charge.Spot, ChargeTravel, charge.At - ChargeTravel);
            if (now < charge.At) return;
            greustCharge = null;
            hits.Add(charge);
        }

        void StepBlessing(Player runner, SpawnedMonster boss, double now)
        {
            if (blessingAction is int action && (action != boss.ActionGeneration || now >= blessingContact))
            {
                blessingAction = null;
                if (action != boss.ActionGeneration) return;
                var stats = Game.GolemData.Skill(Game.SkillsFor(runner), Blessing, boss.Level).Stats;
                double duration = stats[Stat.BaseSkillEffectDuration] / 1000d;
                int taken = stats[Stat.BaseDamageTakenPlusPct];
                blessingEnds = now + duration;
                boss.SetTemporaryStats(BlessingStatsKey, new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = taken });
                boss.RebuildStats();
                area.Buffs.Set(bossId, new(RalakeshBuffRow, bossId, Values: [unchecked((uint)taken)], U68: Buff.Seconds(duration)));
            }
            if (blessingEnds > 0 && now >= blessingEnds)
            {
                blessingEnds = 0;
                boss.RemoveTemporaryStats(BlessingStatsKey);
                boss.RebuildStats();
                area.Buffs.Clear(bossId, RalakeshBuffRow, bossId);
            }
        }

        async Task<bool> ThrowSpears(Player runner, SpawnedMonster boss, Player target, (int X, int Y) aim, double now, bool barrage)
        {
            int effect = barrage ? BossMoves.GreustSpearBarrageEffect : SpearThrow;
            var attack = boss.Kit.FirstOrDefault(skill => skill.Effect == effect)?.Attack;
            if (attack?.Projectile is not { } spear) return false;
            var catalog = Game.SkillsFor(runner);
            double seconds = barrage ? catalog.CastTimeMs(effect) / 1000d : attack.Seconds;
            ushort sequence = 0;
            if (await CastAction(runner, bossId, boss, effect, aim, seconds + runner.LockstepActionTail, now,
                barrage ? "[Greust] Spear Barrage" : "[Greust] Spear Throw", useMonsterOrder: true,
                attackInPlace: true, onStarted: seq => sequence = seq) is not { } action) return false;

            // The generic kit resolves Melee for both skills. Greust uses Throw and CastFast instead.
            if (barrage)
            {
                attack = attack with { Release = null };
                foreach (int ms in BossMoves.GreustSpearThrowTimes)
                    Game.ReleaseSharedVolley(target, bossId, boss, attack, spear, action, aim, sequence, now + ms / 1000d);
            }
            else
            {
                var clip = catalog.MonsterContact(Greust, "Throw", sequence);
                double contact = clip?.ContactFraction ?? 599d / 1133;
                attack = attack with { Release = new(clip?.Animation ?? "attack_projectile_01", contact, null, false) };
                Game.ReleaseSharedVolley(target, bossId, boss, attack, spear, action, aim, sequence, now + seconds * contact);
            }
            return true;
        }

        async Task StepGreust(Player runner, SpawnedMonster boss, Player target, double now)
        {
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);
            var catalog = Game.SkillsFor(runner);
            if (dist <= 65 && now >= nextBlessingAt && (ulong)boss.Life * 4 < (ulong)boss.MaxLife * 3)
            {
                double cast = catalog.CastTimeMs(Blessing) / 1000d;
                nextBlessingAt = now + catalog.CooldownMs(Blessing, catalog.MaxLevelAt(Blessing, boss.Level)) / 1000d;
                if (await CastAction(runner, bossId, boss, Blessing, pos, cast + runner.LockstepActionTail,
                    now, "[Greust] Blessing", targetObjectId: BoundRalakeshTargetId(runner),
                    useMonsterOrder: true) is { } action)
                {
                    blessingAction = action;
                    // power_up_01 contacts at 1699 ms in the 2466 ms clip.
                    blessingContact = now + cast * 1699 / 2466;
                    return;
                }
            }
            const int barrage = BossMoves.GreustSpearBarrageEffect;
            if (blessingEnds > now && dist <= 65 && now >= nextBarrageAt
                && now + catalog.CastTimeMs(barrage) / 1000d <= blessingEnds)
            {
                nextBarrageAt = now + catalog.CooldownMs(barrage, catalog.MaxLevelAt(barrage, boss.Level)) / 1000d;
                if (await ThrowSpears(runner, boss, target, aim, now, barrage: true)) return;
            }
            if (now >= nextPrimaryAt && dist <= 65 && blessingEnds == 0)
            {
                nextPrimaryAt = now + 6.5;
                if (await ThrowSpears(runner, boss, target, aim, now, barrage: false)) return;
            }

            // GreustCharge[4364]
            if (now >= nextMobilityAt && dist is >= 14 and <= 55 && await StartCharge(runner, boss, pos, aim, now))
            {
                nextMobilityAt = now + catalog.CooldownMs(4364, catalog.MaxLevelAt(4364, boss.Level)) / 1000d;
                return;
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits);
        }

        async Task StepOak(Player runner, SpawnedMonster boss, Player target, double now)
        {
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // OakSunderBlessing[8854] (or OakSunder[8853])
            if (now >= nextPrimaryAt && dist <= 52)
            {
                nextPrimaryAt = now + (blessed ? 5.0 : 6.8);
                int eff = blessed ? 8854 : 8853;
                if (await CastAction(runner, bossId, boss, eff, aim, 1.3, now, "[Oak] Sunder") is { } gen)
                {
                    double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var atk = PhysicalAttack(boss, blessed ? 1.35 : 1.05, 11);
                    int waves = blessed ? 4 : 3;
                    for (int s = 1; s <= waves; s++)
                    {
                        var burst = WalkableNear(runner, (
                            (int)Math.Round(pos.X + Math.Cos(angle) * (s * 11)),
                            (int)Math.Round(pos.Y + Math.Sin(angle) * (s * 11))));
                        hits.Add(new(now + 0.45 + s * 0.2, bossId, boss, burst, 10.5, atk, gen, SpearExplodeArt, 1.1f));
                    }
                    return;
                }
            }

            // OakLeapSlam[846]
            if (now >= nextMobilityAt && dist is >= 14 and <= 54)
            {
                nextMobilityAt = now + (blessed ? 7.5 : 9.5);
                var landing = WalkableNear(runner, aim);
                if (await CastAction(runner, bossId, boss, 846, landing, 1.2, now, "[Oak] Leap Slam") is { } gen)
                {
                    boss.Walk.Teleport(landing.X, landing.Y, now);
                    await Output.SendWorldRecord(runner, bossId, InstanceProtocol.Teleport(bossId, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
                    hits.Add(new(now + 0.65, bossId, boss, landing, 14, PhysicalAttack(boss, 1.3, 14), gen, BuffActiveArt, 1.15f));
                    return;
                }
            }

            // ImmortalCallOak[310] when blessed
            if (blessed && now >= nextSecondaryAt)
            {
                nextSecondaryAt = now + 14.0;
                if (await CastAction(runner, bossId, boss, 310, pos, 0.7, now, "[Oak] Immortal Call") is not null)
                {
                    immortalEndsAt = now + 2.5;
                    SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
                    await SpawnTimedEffect(runner, effects, pos, BuffActiveArt, now + 2.5, scale: 1.2f);
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: blessed ? 1.2 : 1.05, meleeEffect: 128);
        }

        async Task StepAlira(Player runner, SpawnedMonster boss, Player target, double now)
        {
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // DesecrateAliraBlessing[3265] caustic ground
            if (now >= nextSecondaryAt && dist <= 65)
            {
                nextSecondaryAt = now + (blessed ? 6.5 : 9.0);
                if (await CastAction(runner, bossId, boss, 3265, aim, 1.0, now, "[Alira] Desecrate") is not null)
                {
                    var spot = WalkableNear(runner, aim);
                    await SpawnTimedEffect(runner, effects, spot, DesecrateArt, now + 8.0, scale: 1.2f);
                    desecrates.Add(new(spot, now + 8.0, 11.0));
                    return;
                }
            }

            // AliraVolatileDeadBlessing[8755] / AliraVolatileDead[8754]
            if (now >= nextPrimaryAt && dist <= 70)
            {
                nextPrimaryAt = now + (blessed ? 4.8 : 6.5);
                int eff = blessed ? 8755 : 8754;
                int orbs = blessed ? 4 : 2;
                // Cover the latest orb (1.65s blessed / 1.25s normal) so the next action cannot drop it.
                double castSeconds = 1.05 + (orbs - 1) * 0.2 + 0.05;
                if (await CastAction(runner, bossId, boss, eff, aim, castSeconds, now, "[Alira] Volatile Dead") is { } gen)
                {
                    var rng = Rng;
                    var atk = ElementalSpellAttack(boss, DamageType.Fire, blessed ? 1.15 : 0.95, 10.5);
                    for (int i = 0; i < orbs; i++)
                    {
                        var drop = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, i == 0 ? 0 : 5 + i * 3);
                        await SpawnTimedEffect(runner, effects, drop, VolatileOrbArt, now + 1.1 + i * 0.2, scale: 1.05f);
                        hits.Add(new(now + 1.05 + i * 0.2, bossId, boss, drop, 10, atk, gen, VolatileAoeArt, 1.1f));
                    }
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: 0.95);
        }

        async Task StepKraityn(Player runner, SpawnedMonster boss, Player target, double now)
        {
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // BanditFlickerStrike[1551] teleport strike
            if (now >= nextMobilityAt && dist is >= 10 and <= 58)
            {
                nextMobilityAt = now + (blessed ? 5.0 : 7.5);
                var strikeSpot = RingSpot(runner, aim, Rng.NextDouble() * Math.Tau, 5);
                if (await CastAction(runner, bossId, boss, 1551, strikeSpot, 0.85, now, "[Kraityn] Flicker Strike") is { } gen)
                {
                    boss.Walk.Teleport(strikeSpot.X, strikeSpot.Y, now);
                    await Output.SendWorldRecord(runner, bossId, InstanceProtocol.Teleport(bossId, strikeSpot.X, strikeSpot.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
                    hits.Add(new(now + 0.35, bossId, boss, aim, 12, PhysicalAttack(boss, blessed ? 1.3 : 1.05, 12), gen));
                    return;
                }
            }

            // KraitynReave[2672] / ChargedAttackBanditBoss[5884]
            if (now >= nextPrimaryAt && dist <= 32)
            {
                nextPrimaryAt = now + (blessed ? 4.8 : 6.5);
                int eff = blessed ? 2672 : 5884;
                if (await CastAction(runner, bossId, boss, eff, aim, 1.1, now, "[Kraityn] Reave") is { } gen)
                {
                    await SpawnTimedEffect(runner, effects, aim, BuffActiveArt, now + 0.9, scale: 1.1f);
                    hits.Add(new(now + 0.55, bossId, boss, aim, 15,
                        HybridAttack(boss, DamageType.Lightning, 0.85, 0.55, 15), gen));
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: blessed ? 1.15 : 1.0, meleeEffect: 319);
        }

        async Task SpawnPossessionWave(Player runner, SpawnedMonster boss, string avatar, (int X, int Y) center)
        {
            string[] spirits = [BearSpirit, BoarSpirit, StagSpirit];
            var rng = Rng;
            for (int i = 0; i < spirits.Length; i++)
            {
                var spot = spawnerSpots.Count > 0
                    ? spawnerSpots[rng.Next(spawnerSpots.Count)]
                    : RingSpot(runner, center, i * (Math.Tau / 3.0), 18);
                await SpawnAdd(runner, spirits[i], boss.Level, spot, bossId, adds,
                    rarity: MonsterRarity.Magic, ownedCurrent: () => !stopped && !cleaned && Alive(boss));
            }
            await SpawnAvatarBandits(runner, boss, avatar, center, count: 2);
        }

        async Task SpawnAvatarBandits(Player runner, SpawnedMonster boss, string avatar, (int X, int Y) center, int count)
        {
            (string archer, string melee) = avatar switch
            {
                Oak => (OakArcher, OakBandit),
                Alira => (AliraArcher, AliraBandit),
                _ => (KraitynArcher, KraitynBandit),
            };
            var rng = Rng;
            for (int i = 0; i < count; i++)
            {
                var spot = spawnerSpots.Count > 0
                    ? spawnerSpots[rng.Next(spawnerSpots.Count)]
                    : RingSpot(runner, center, rng.NextDouble() * Math.Tau, 18);
                await SpawnAdd(runner, (i & 1) == 0 ? archer : melee, boss.Level, spot, bossId, adds,
                    ownedCurrent: () => !stopped && !cleaned && Alive(boss));
            }
        }

        async Task StepDesecrateGround(Player runner, SpawnedMonster boss, double now)
        {
            if (desecrates.Count == 0)
            {
                encounter.ResetExposures();
                return;
            }
            var (min, max) = Game.Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (25, 35);
            double dps = (min + max) * 0.4;
            foreach (var p in runner.Frames.Players())
            {
                if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                    || !ReferenceEquals(p.Instance, runner.Instance))
                    continue;
                if (p.PlayerLife == 0 || p.Paused || Formulas.InGracePeriod(p)) continue;
                var exp = encounter.ExposureFor(p);
                try
                {
                    await ArenaHazards.Ground(p, exp, now, (at, isMinion) =>
                    {
                        if (!isMinion && DynamicScalingStats.UnaffectedByDesecratedGround(p))
                            return DamagePacket.Empty;
                        for (int i = 0; i < desecrates.Count; i++)
                            if (Distance(at, desecrates[i].At) <= desecrates[i].Radius)
                                return DamagePacket.Of(DamageType.Chaos, dps, dps);
                        return DamagePacket.Empty;
                    }, () => !stopped && Alive(boss));
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }
        async Task EnsureRalakeshScene(Player runner, bool dead)
        {
            if (ralakeshSceneId != 0 && (!dead || ralakeshDead) && Game.Scenes(runner).Contains(ralakeshSceneId))
                return;
            if (QuestObjectTypes.Find(RalakeshSceneType) is not { } info || !QuestObject.CanSerialize(info.Components))
            {
                if (dead)
                {
                    ralakeshDead = true;
                    runner.Instance.SetState(RalakeshDeadFlag);
                }
                return;
            }
            ralakeshTrIdx = QuestObject.TransitionableIndex(info.Components);
            byte desiredState = (byte)(dead ? 2 : 1);
            var instance = runner.Instance;
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return;

            if (world.SceneObjects.TryGetValue(RalakeshSceneKey, out var existing))
            {
                ralakeshSceneId = existing.Id;
                if (!Game.Scenes(viewer).Contains(existing.Id) && !area.Objects.Has(existing.Id))
                {
                    var desiredObj = dead && existing.Object.TransitionState != 2
                        ? existing.Object with { TransitionState = 2 }
                        : existing.Object;
                    bool created;
                    var prevView = Program.ViewOf.Value;
                    Program.ViewOf.Value = null;
                    try
                    {
                        created = await Game.SendWorldCreate(viewer, existing.Id,
                            () => InstanceEntities.CreateObject(existing.Id,
                                InstanceEntities.ObjectTypeHash(existing.Type), desiredObj.Blob()),
                            "[Ralakesh] scene actor", wake: true);
                    }
                    finally { Program.ViewOf.Value = prevView; }
                    if (!created) return;
                    if (!ReferenceEquals(desiredObj, existing.Object))
                        world.SceneObjects[RalakeshSceneKey] = (existing.Id, existing.Type, desiredObj);
                    Game.Scenes(viewer).Add(existing.Id);
                    if (dead)
                    {
                        ralakeshDead = true;
                        instance.SetState(RalakeshDeadFlag);
                    }
                }
                else
                {
                    Game.Scenes(viewer).Add(existing.Id);
                    if (dead && !ralakeshDead)
                        await TransitionRalakeshDead(viewer);
                }
                return;
            }

            if (ralakeshPlacement is not { } rp)
            {
                if (dead)
                {
                    ralakeshDead = true;
                    instance.SetState(RalakeshDeadFlag);
                }
                return;
            }
            string? model = info.OwnModel ? null : (string.IsNullOrEmpty(rp.Model) ? info.Model : rp.Model);
            uint id = pendingSceneId != 0 ? pendingSceneId : (pendingSceneId = world.TakeObjectId());
            var obj = new QuestObject(rp.X, rp.Y, info.Components, rp.Rotation, rp.Z, model,
                TransitionState: desiredState)
            {
                Flipped = rp.Flipped,
                Scale = rp.Scale > 0 && float.IsFinite(rp.Scale) ? rp.Scale : 1f,
            };
            bool sentCreate;
            var prevNewView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                sentCreate = await Game.SendWorldCreate(viewer, id,
                    () => InstanceEntities.CreateObject(id,
                        InstanceEntities.ObjectTypeHash(RalakeshSceneType), obj.Blob()),
                    "[Ralakesh] scene actor", wake: true);
            }
            finally { Program.ViewOf.Value = prevNewView; }
            if (!sentCreate) return;
            world.SceneObjects[RalakeshSceneKey] = (id, RalakeshSceneType, obj);
            ralakeshSceneId = id;
            pendingSceneId = 0;
            Game.Scenes(viewer).Add(id);
            if (dead)
            {
                ralakeshDead = true;
                instance.SetState(RalakeshDeadFlag);
            }
        }

        uint? BoundRalakeshTargetId(Player runner) =>
            ralakeshSceneId != 0 && Game.Scenes(runner).Contains(ralakeshSceneId)
            && !runner.Area.Delta.HasCreateFor(ralakeshSceneId, runner)
                ? ralakeshSceneId : null;

        async Task StepRalakeshDeathTimer(Player runner, double now)
        {
            if (ralakeshDead || now < ralakeshDeathAt) return;
            if (await TransitionRalakeshDead(runner))
                ralakeshDeathAt = double.PositiveInfinity;
        }

        async Task<bool> TransitionRalakeshDead(Player runner)
        {
            var instance = runner.Instance;
            if (ralakeshSceneId == 0)
            {
                if (ralakeshPlacement is null
                    || QuestObjectTypes.Find(RalakeshSceneType) is not { } info
                    || !QuestObject.CanSerialize(info.Components))
                {
                    ralakeshDead = true;
                    instance.SetState(RalakeshDeadFlag);
                    return true;
                }
                await EnsureRalakeshScene(runner, dead: true);
                return ralakeshDead;
            }
            if (ralakeshTrIdx < 0)
            {
                ralakeshDead = true;
                instance.SetState(RalakeshDeadFlag);
                return true;
            }
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            var bytes = InstanceEntities.TransitionableUpdate(ralakeshSceneId, (byte)ralakeshTrIdx, 2);
            bool sent;
            var prevView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                sent = await Game.SendWorldRecord(viewer, ralakeshSceneId, () => bytes,
                    $"0x02bc Ralakesh scene 0x{ralakeshSceneId:x} death animation (Transitionable -> 2)",
                    still: () => !stopped);
            }
            finally { Program.ViewOf.Value = prevView; }
            if (!sent) return false;
            if (world.SceneObjects.TryGetValue(RalakeshSceneKey, out var entry))
            {
                var updated = entry.Object.TransitionState == 2
                    ? entry.Object
                    : entry.Object with { TransitionState = 2 };
                world.SceneObjects[RalakeshSceneKey] = (entry.Id, entry.Type, updated);
                ReplaceRalakeshAreaCreate(area, ralakeshSceneId, updated);
            }
            ralakeshDead = true;
            instance.SetState(RalakeshDeadFlag);
            return true;
        }

        async Task<bool> TrySpawnGreustBanditWave(Player runner, SpawnedMonster boss, (int X, int Y) center,
            int waveIndex, int archers, int melee)
        {
            string flag = GreustWaveFlag(waveIndex);
            if (runner.Instance.HasState(flag)) return true;
            int needed = archers + melee;
            int livingBandits = CountLivingGreustBandits();
            if (MaxLivingGreustBandits - livingBandits < needed) return false;

            var rng = Rng;
            List<uint> waveSpawned = new(needed);
            bool committed = false;
            try
            {
                for (int i = 0; i < archers; i++)
                {
                    if (stopped || cleaned || !Alive(boss)) return false;
                    var spot = archerSpawners.Count > 0
                        ? archerSpawners[(waveIndex * 3 + i) % archerSpawners.Count]
                        : RingSpot(runner, center, rng.NextDouble() * Math.Tau, 22);
                    uint sid = await SpawnAdd(runner, GreustArcher, boss.Level, spot, bossId, adds,
                        friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: false,
                        onAdmitted: mid => waveSpawned.Add(mid));
                    if (sid == 0) return false;
                }
                for (int i = 0; i < melee; i++)
                {
                    if (stopped || cleaned || !Alive(boss)) return false;
                    var spot = banditSpawners.Count > 0
                        ? banditSpawners[(waveIndex * 3 + i) % banditSpawners.Count]
                        : RingSpot(runner, center, rng.NextDouble() * Math.Tau, 18);
                    uint sid = await SpawnAdd(runner, GreustBandit, boss.Level, spot, bossId, adds,
                        friendly: false, entranceGrace: false, rarity: MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !cleaned && Alive(boss), unrisen: null, scripted: false,
                        onAdmitted: mid => waveSpawned.Add(mid));
                    if (sid == 0) return false;
                }
                if (stopped || cleaned || !Alive(boss)) return false;
                runner.Instance.SetState(flag);
                committed = true;
                return true;
            }
            finally
            {
                if (!committed && waveSpawned.Count > 0)
                    AbortPartialGreustWave(waveSpawned);
            }
        }

        void AbortPartialGreustWave(List<uint> waveSpawned)
        {
            if (waveSpawned.Count == 0) return;
            uint[] toRetire = [.. waveSpawned];
            foreach (uint sid in toRetire) adds.Remove(sid);
            if (area.Driven && !area.Owned) area.Defer(current => RetireMonsters(current, world, toRetire));
            else RetireMonsters(area, world, toRetire);
        }

        async Task Cleanup(Player runner, SpawnedMonster? boss, double now)
        {
            cleaned = true;
            MarkPhaseCompleted(runner.Instance, PhaseKey, 1);
            if (!ralakeshDead)
                ralakeshDeathAt = now + RalakeshDeathDelay;
            if (boss is null && bossId != 0) area.Monsters.TryGetValue(bossId, out boss);
            if (boss is not null)
            {
                if (boss.Variety?.Id == Greust) boss.EntranceGrace = false;
                SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
                boss.RemoveTemporaryStats(BlessingStatsKey);
                boss.RebuildStats();
            }
            runner.Area.Buffs.Clear(bossId, RalakeshBuffRow, bossId);
            greustCharge = null;
            hits.Clear();
            desecrates.Clear();
            encounter.ResetExposures();
            await RetireMonsters(runner, adds);
            adds.Clear();
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Ralakesh avatar defeated; spirits, bandits, and hazards cleared");
        }
    }
}

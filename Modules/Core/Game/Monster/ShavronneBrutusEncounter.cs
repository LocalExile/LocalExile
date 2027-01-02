using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain;
using GameServer.Data.Terrain.Generation;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 6, Shavronne's Tower. Shavronne supports Brutus, takes over the fight,
/// then possesses him. Only the possessed Brutus remains for the final kill.
/// </summary>
internal sealed partial class ShavronneBrutusEncounter : IEncounter
{
    public const string Area = "2_6_7_2";
    public const string Shavronne = "Metadata/Monsters/Shavronne/ShavronneTower";             // MV 5488
    public const string Brutus = "Metadata/Monsters/Brute/BruteTower";                        // MV 5482
    public const string LightningBook = "Metadata/Monsters/Totems/ShavronneTowerLightningBook"; // MV 5492

    const string PhaseKey = "ShavronneBrutus";
    // BruteTower.act uses its second stance for cradle_idle, including the first frame on wake.
    internal const byte CradleStance = 1;
    internal static bool StartsRestrained(Player player, MonsterCatalog.Variety variety) =>
        variety.Id == Brutus && player.Layout.Id == Area && !IsStarted(player.Instance, PhaseKey);

    // Approximate life fractions from the campaign boss bars, independent of the Tower map.
    static readonly int[] PhaseThresholds = [35];
    const int PossessedLifePercent = 75;
    enum Phase { Reassembled, ShavronneActive, Possessing, Possessed }
    static readonly int[] ShavronneEffects = [Bolt, Pulse, Warp, Levitate, Books, Empower, TargetBooks, Barrage, Storm, Melee];
    static readonly int[] BrutusEffects = [492, 493, 6709, 6711, 6367, 6368, 6369];

    const string BubbleArt = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/ShavronneBubbl.ao";
    const string TeleportOutArt = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/teleport/poof.ao";
    const string TeleportInArt = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/teleport/shavteleport_explosion.ao";
    // intro_channel pulses at 0, 0.389 and 1.327 seconds before the loop restarts.
    const double CradleChannelSeconds = 2.033;
    const double BubbleFadeSeconds = 0.958;
    const string LightningGlowArt = "Metadata/Effects/Spells/monsters_effects/act4/shavronne/lightning_touch/lightningtouchglow_shav.ao";
    const string ProjectileExplodeArt = "Metadata/Effects/Spells/monsters_effects/act4/shavronne/projectile_explode.ao";
    const ushort EmpoweredBuff = 853; // brutus_empowered, visual 699

    const string ShavronneSpeakerNpc = "Metadata/NPC/Act4/Shavronne";
    const ushort ShavronneSpeakerRowFallback = 36;
    const ushort ShavronneTwoIntroAudioFallback = 1527;
    const uint ShavronneIntroDelayMs = 1200;

    const string ClawGateType = "Metadata/MiscellaneousObjects/AnimateReversible";
    const string ClawGateModel = "Metadata/Terrain/Doodads/Prison/claw.ao";
    const string LadderTmdPath = "Art/Models/Terrain/PrisonDungeon/prison_ladder_v02_01.tmd";
    const string LadderTransitionModelSuffix = "prison_ladder_v02_01_area_transition.ao";
    const string BlockerGateType = "Metadata/MiscellaneousObjects/GenericBlockerDisable";
    const string CradleType = "Metadata/Monsters/Brute/BruteCradlePart2";
    const string ManifestoType = "Metadata/NPC/Info/ShavronneManifesto";

    static readonly string IntroSpeechFlag = Quests.InstanceFlag($"{PhaseKey}-intro-speech");
    static readonly string ManifestoUnlockedFlag = Quests.InstanceFlag($"{PhaseKey}-manifesto-unlocked");

    sealed record LadderClawOffsets(int TransCellX, int TransCellY, float TransZ,
        int ClawCellX, int ClawCellY, float ClawZ, float ClawAngle, bool ClawMirror, string ClawModel);

    static readonly Lazy<LadderClawOffsets> CachedLadderClaw = new(LoadLadderClawOffsets);

    static LadderClawOffsets LoadLadderClawOffsets()
    {
        var fallback = new LadderClawOffsets(11, 15, 53.873672f, 11, 11, 0f, 0f, false, ClawGateModel);
        if (!File.Exists(GamePack.DefaultFile) || GamePack.Default.TryRead(LadderTmdPath) is not { Length: > 0 } raw)
            return fallback;
        try
        {
            var objects = TileObjectFile.Parse(raw);
            var trans = objects.FirstOrDefault(o => string.Equals(
                o.Type, "Metadata/MiscellaneousObjects/AreaTransition", StringComparison.OrdinalIgnoreCase));
            var claw = objects.FirstOrDefault(o =>
                string.Equals(o.Type, ClawGateType, StringComparison.OrdinalIgnoreCase));
            if (trans is null || claw is null) return fallback;
            string model = string.IsNullOrEmpty(claw.Animation) ? ClawGateModel : claw.Animation;
            return new(trans.CellX, trans.CellY, trans.Z,
                claw.CellX, claw.CellY, claw.Z, claw.Angle, claw.Mirror, model);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { return fallback; }
    }

    static GlyphQuest.Placement? ResolveClawPlacement(Player owner, QuestObjectTypes.AreaPlacements placed)
    {
        if (placed.Of(ClawGateType).FirstOrDefault() is { } direct) return direct;
        var ladder = owner.Layout.Level?.Objects.FirstOrDefault(o =>
            o.Model.EndsWith(LadderTransitionModelSuffix, StringComparison.OrdinalIgnoreCase));
        if (ladder is null) return null;
        var off = CachedLadderClaw.Value;
        var (tx, ty) = Orientation.Map(ladder.Code, off.TransCellX, off.TransCellY,
            TilePlacement.CellsPerTile, TilePlacement.CellsPerTile);
        var (cx, cy) = Orientation.Map(ladder.Code, off.ClawCellX, off.ClawCellY,
            TilePlacement.CellsPerTile, TilePlacement.CellsPerTile);
        int x = ladder.X + (cx - tx);
        int y = ladder.Y + (cy - ty);
        float z = ladder.Z + (off.ClawZ - off.TransZ);
        float rot = TilePlacement.Angle(ladder.Code, off.ClawAngle);
        bool flipped = PlacedTileObject.IsMirrored(ladder.Code, off.ClawMirror);
        return new GlyphQuest.Placement(ClawGateType, off.ClawModel, x, y, rot, z, ladder.Code) { Flipped = flipped };
    }

    // Per-instance fight: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    Fight? fight;

    public ShavronneBrutusEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    EncounterRng Rng => context.Rng;

    public bool NeedsBind => false;

    public async Task Bind(Player viewer)
    {
        if (!Current(viewer)) return;
        fight ??= HasBoss(viewer) ? new Fight(this, viewer) : null;
        if (fight is not null) await fight.Bind(viewer);
    }

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        fight ??= HasBoss(runner) ? new Fight(this, runner) : null;
        if (fight is null) return;
        await fight.Step(runner, now);
    }

    public Task Leaving(Player player)
    {
        fight?.Leaving(player);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        fight?.StopAndClear();
        fight = null;
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player) =>
        player.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id is Shavronne or Brutus);

    sealed record WallHook(double Start, (int X, int Y) Wall, int Generation, MonsterAttack Attack)
    {
        public readonly HashSet<uint> Hit = [];
        public (int X, int Y)? Previous;
    }

    sealed record Levitation(double Start, uint Target, int Generation)
    {
        public (int X, int Y)? Landing;
    }

    sealed partial class Fight
    {
        readonly ShavronneBrutusEncounter encounter;
        readonly GameArea area;
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        readonly (int X, int Y)? cachedMiddle;
        readonly GlyphQuest.Placement? cradle;
        readonly GlyphQuest.Placement? clawPlacement;
        readonly GlyphQuest.Placement? blockerPlacement;
        readonly GlyphQuest.Placement? manifestoPlacement;
        readonly HashSet<Player> boundPlayers = [];
        readonly HashSet<Player> manifestoUnlockedPlayers = [];
        readonly HashSet<Player> gatesPresented = [];
        ArenaGate? clawGate;
        ArenaGate? blockerGate;
        ArenaGate? cradleGate;
        ArenaGate[] activeGates = [];

        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        uint empoweredActor;
        Swing? swing;
        MultiSlam? multi;
        WallHook? hook;
        Levitation? slam;
        readonly HashSet<uint> books = [];

        uint shavId, brutusId, bubbleId;
        (int X, int Y) circleSpot;
        double releaseAt;
        double bubbleGoneAt;
        (int X, int Y) arenaCenter;
        bool openingStaged, initialized, cleaned, stopped, sawShavronne, sawBrutus;
        Phase phase;
        double introEndsAt, possessionEndsAt, beamEndsAt;
        double nextShavChaseAt, nextTeleportAt, nextPulseAt, nextBarrageAt, nextBookAt, nextBookPulseAt, nextEmpowerAt;
        double nextBrutusChaseAt, nextMultiSlamAt, nextHookAt, nextLevSlamAt;

        public Fight(ShavronneBrutusEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            if (owner.Instance.HasState(PhaseFlag(PhaseKey, 2))) phase = Phase.Possessed;
            else if (owner.Instance.HasState(PhaseFlag(PhaseKey, 1))) phase = Phase.Possessing;
            else if (owner.Instance.HasState(PhaseFlag(PhaseKey, 0))) phase = Phase.ShavronneActive;
            var placed = AreaPlacements(owner);
            markerSpots = [.. placed.Of("Metadata/MiscellaneousObjects/TeleportMarker").Select(p => (p.X, p.Y)).Distinct()];
            cradle = placed.Of(CradleType).FirstOrDefault();
            cachedMiddle = placed.Of("Metadata/Monsters/Shavronne/ShavronneArenaMiddle").FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            clawPlacement = ResolveClawPlacement(owner, placed);
            blockerPlacement = placed.Of(BlockerGateType).FirstOrDefault();
            manifestoPlacement = placed.Of(ManifestoType).FirstOrDefault();
        }

        void RefreshActiveGates()
        {
            List<ArenaGate> list = [];
            if (clawGate is not null) list.Add(clawGate);
            if (blockerGate is not null) list.Add(blockerGate);
            if (cradleGate is not null) list.Add(cradleGate);
            activeGates = [.. list];
            gatesPresented.Clear();
        }

        static void ReplaceGateCreate(GameArea area, ArenaGate gate)
        {
            byte state = gate.Locked ? gate.LockedState : gate.UnlockedState;
            var blob = LabyrinthTrials.Blob(
                gate.Components, gate.Model ?? "", gate.X, gate.Y, gate.Rotation, gate.Scale,
                state, gate.Z, blockage: true, blocked: gate.Locked, states: null, flipped: gate.Flipped);
            area.Objects.ReplaceCreate(gate.Id,
                InstanceEntities.CreateObject(gate.Id, InstanceEntities.ObjectTypeHash(gate.Type), blob));
        }

        async Task EnsureGates(Player runner)
        {
            bool started = IsStarted(runner.Instance, PhaseKey);
            bool fightDone = cleaned || runner.Instance.HasState(ManifestoUnlockedFlag);
            bool changed = false;
            if (clawGate is null && clawPlacement is { } cp)
            {
                clawGate = await CreateOrAdoptGate(runner, ClawGateType, cp,
                    startLocked: started && !fightDone, lockedState: 2, unlockedState: 1,
                    fallbackModel: ClawGateModel, oneWay: false, relockAdopted: started && !fightDone);
                if (clawGate is not null)
                {
                    if (!clawGate.Locked) ReplaceGateCreate(area, clawGate);
                    changed = true;
                }
            }
            if (blockerGate is null && blockerPlacement is { } bp)
            {
                bool blockerLocked = !fightDone
                    && phase is Phase.Reassembled or Phase.ShavronneActive or Phase.Possessing;
                blockerGate = await CreateOrAdoptGate(runner, BlockerGateType, bp,
                    startLocked: blockerLocked, lockedState: 1, unlockedState: 2,
                    fallbackModel: BubbleArt, oneWay: true);
                if (blockerGate is not null)
                {
                    if (!blockerGate.Locked) ReplaceGateCreate(area, blockerGate);
                    changed = true;
                }
            }
            if (cradleGate is null && cradle is { } cr)
            {
                // BruteCradlePart2.ot: state 1 = restrained (clip 1), on_transition -> 2 = release (clip 0),
                // create_transitioned (state 2) = clip 0 end.
                cradleGate = await CreateOrAdoptGate(runner, CradleType, cr,
                    startLocked: !started && !fightDone, lockedState: 1, unlockedState: 2, oneWay: true);
                if (cradleGate is not null)
                {
                    if (!cradleGate.Locked) ReplaceGateCreate(area, cradleGate);
                    changed = true;
                }
            }
            if (changed) RefreshActiveGates();
        }

        async Task UnlockBlockerGate(Player runner)
        {
            if (blockerGate is null || !blockerGate.Locked) return;
            if (await TrySetGateLocked(runner, blockerGate, false))
                ReplaceGateCreate(area, blockerGate);
        }

        async Task<bool> SyncManifestoForViewer(Player viewer, bool unlocked)
        {
            bool ViewerInArea() => !stopped && !viewer.Closed && !viewer.LeavingArea
                && viewer.Connection.PlayerSent && ReferenceEquals(viewer.Area, area);
            if (!ViewerInArea()) return false;
            uint existingId = 0;
            SpawnedNpc? existing = null;
            lock (viewer.Npcs)
            {
                foreach (var (id, npc) in viewer.Npcs)
                {
                    if (!string.Equals(npc.Npc.Id, ManifestoType, StringComparison.OrdinalIgnoreCase)) continue;
                    existingId = id;
                    existing = npc;
                    break;
                }
            }
            if (!unlocked)
            {
                if (existing is not null)
                {
                    if (existing.State == 1) return true;
                    bool removed = false;
                    await Game.Private(viewer, async () =>
                    {
                        if (existing.Npc.Components?.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
                        {
                            var hideIcon = InstanceEntities.HideMinimapIcon(existingId, (byte)miIdx);
                            if (!await Game.SendWorldRecord(viewer, existingId, () => hideIcon, null))
                                return;
                            if (!ViewerInArea()) return;
                        }
                        removed = await Game.TrySendWorldRemoval(viewer, existingId,
                            $"0x02bd hide ShavronneManifesto 0x{existingId:x} during boss fight");
                    });
                    if (!removed) return false;
                    lock (viewer.Npcs) viewer.Npcs.Remove(existingId);
                    viewer.RemoveBlocker(existingId);
                    if (!ViewerInArea()) return false;
                    await Game.SpawnNpc(viewer, existing.Npc with { TransitionState = 1 },
                        existing.X, existing.Y, manifestoPlacement?.Rotation ?? 0f);
                    return ViewerInArea();
                }
                if (manifestoPlacement is { } mp && Game.Npcs.Find(ManifestoType) is { Supported: true } baseNpc)
                {
                    var hiddenNpc = baseNpc with
                    {
                        Model = string.IsNullOrEmpty(mp.Model) ? baseNpc.Model : mp.Model,
                        Height = mp.Z ?? baseNpc.Height,
                        TransitionState = 1,
                    };
                    await Game.SpawnNpc(viewer, hiddenNpc, mp.X, mp.Y, mp.Rotation);
                    return ViewerInArea();
                }
                return true;
            }
            if (existing is null || existingId == 0) return true;
            byte last = Game.NpcTransitionStates(existing.Npc);
            lock (viewer.Npcs)
            {
                if (existing.State >= last) return true;
            }
            int ia = existing.Npc.Components?.ToList().IndexOf("InteractionAction") ?? -1;
            int tr = existing.Npc.Components?.ToList().IndexOf("Transitionable") ?? -1;
            bool ok = true;
            await Game.Private(viewer, async () =>
            {
                if (ia >= 0)
                {
                    var iaPacket = InstanceEntities.ComponentUpdate(existingId, (byte)ia, [1]);
                    ok &= await Game.SendWorldRecord(viewer, existingId, () => iaPacket,
                        $"0x02bc ShavronneManifesto 0x{existingId:x} InteractionAction → 1");
                }
                if (ok && tr >= 0 && ViewerInArea())
                {
                    var trPacket = InstanceEntities.TransitionableUpdate(existingId, (byte)tr, last);
                    ok &= await Game.SendWorldRecord(viewer, existingId, () => trPacket,
                        $"0x02bc ShavronneManifesto 0x{existingId:x} unlocked");
                }
                else if (ok && tr >= 0)
                {
                    ok = false;
                }
            });
            if (ok && ViewerInArea())
            {
                lock (viewer.Npcs)
                    if (existing.State < last) existing.State = last;
                return true;
            }
            return false;
        }

        public async Task Bind(Player viewer)
        {
            if (stopped || !Current(viewer)) return;
            await EnsureGates(viewer);
            if (activeGates.Length > 0 && !gatesPresented.Contains(viewer))
            {
                await PresentGatesForPlayer(viewer, activeGates);
                if (!stopped && Current(viewer)) gatesPresented.Add(viewer);
            }
            bool unlocked = cleaned || viewer.Instance.HasState(ManifestoUnlockedFlag);
            if ((!boundPlayers.Contains(viewer) || (unlocked && !manifestoUnlockedPlayers.Contains(viewer)))
                && await SyncManifestoForViewer(viewer, unlocked))
            {
                boundPlayers.Add(viewer);
                if (unlocked) manifestoUnlockedPlayers.Add(viewer);
            }
        }

        public void Leaving(Player player)
        {
            boundPlayers.Remove(player);
            manifestoUnlockedPlayers.Remove(player);
            gatesPresented.Remove(player);
            if (activeGates.Length > 0)
                ReleaseGatesForPlayer(player, activeGates);
        }

        public void StopAndClear()
        {
            stopped = true;
            boundPlayers.Clear();
            manifestoUnlockedPlayers.Clear();
            gatesPresented.Clear();
            RetireShots();
            var gatesSnapshot = activeGates;
            uint empoweredSnapshot = empoweredActor;
            empoweredActor = 0;
            uint[] effectsSnapshot = [.. effects.Select(fx => fx.Id), .. spellEffects.Select(fx => fx.Id)];
            effects.Clear();
            spellEffects.Clear();
            uint beamSnapshot = beamId;
            beamId = 0;
            uint[] booksSnapshot = [.. books];
            books.Clear();
            hits.Clear();
            arcs.Clear();
            bookExpiry.Clear();
            uint brutusSnapshot = brutusId;
            uint shavSnapshot = shavId;
            void Retire(GameArea current)
            {
                if (gatesSnapshot.Length > 0)
                    ReleaseGatesForArea(current, gatesSnapshot);
                if (empoweredSnapshot != 0)
                    current.Buffs.Clear(empoweredSnapshot, EmpoweredBuff, empoweredSnapshot);
                if (effectsSnapshot.Length > 0)
                    ArenaHazards.RetireObjects(current, effectsSnapshot);
                if (beamSnapshot != 0)
                    ArenaHazards.RetireObjects(current, [beamSnapshot]);
                if (booksSnapshot.Length > 0)
                    RetireMonsters(current, world, booksSnapshot);
                if (brutusSnapshot != 0 && current.Monsters.TryGetValue(brutusSnapshot, out var br))
                {
                    ClearInvulnerableOnUnload(current, brutusSnapshot, br, CannotBeDamagedBuff);
                    ClearBossBarProtection(current, brutusSnapshot);
                }
                if (shavSnapshot != 0 && current.Monsters.TryGetValue(shavSnapshot, out var sh))
                {
                    ClearInvulnerableOnUnload(current, shavSnapshot, sh, CannotBeDamagedBuff);
                    ClearBossBarProtection(current, shavSnapshot);
                }
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            await EnsureGates(runner);
            bool manifestoUnlocked = cleaned || runner.Instance.HasState(ManifestoUnlockedFlag);
            foreach (var p in runner.Instance.PlayersSnapshot)
                if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent
                    && ReferenceEquals(p.Instance, runner.Instance)
                    && (!boundPlayers.Contains(p)
                        || (manifestoUnlocked && !manifestoUnlockedPlayers.Contains(p))
                        || (activeGates.Length > 0 && !gatesPresented.Contains(p))))
                {
                    try { await Bind(p); }
                    catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                }
            await ExpireEffects(runner, effects, now);

            var shavEntry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Shavronne);
            var brutusEntry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Brutus);
            shavId = shavEntry.Key;
            brutusId = brutusEntry.Key;
            var shav = shavEntry.Value;
            var brutus = brutusEntry.Value;
            if (shav is not null) sawShavronne = true;
            if (brutus is not null) sawBrutus = true;

            bool shavAlive = Alive(shav);
            bool brutusAlive = Alive(brutus);
            if (!shavAlive && !brutusAlive)
            {
                // Do not conclude the encounter before its actors have actually appeared.
                if ((sawShavronne || sawBrutus) && !cleaned) await Cleanup(runner);
                if (cleaned)
                {
                    if (clawGate is { Locked: true } && await TrySetGateLocked(runner, clawGate, false))
                        ReplaceGateCreate(area, clawGate);
                    if (cradleGate is { Locked: true } && await TrySetGateLocked(runner, cradleGate, false))
                        ReplaceGateCreate(area, cradleGate);
                    await UnlockBlockerGate(runner);
                }
                return;
            }

            // Keep the inactive partner immune even before a player has entered attack range.
            if (brutusAlive && shavAlive)
            {
                brutus!.LifePhases ??= new(PhaseThresholds);
                shav!.LifePhases ??= new(PhaseThresholds);
                if (phase == Phase.Reassembled && !IsStarted(runner.Instance, PhaseKey))
                {
                    Protect(runner, shavId, shav, true);
                    Protect(runner, brutusId, brutus, true);
                    await StepOpening(runner, shav, brutus, now);
                    return;
                }
                if (now < introEndsAt) return;
                if (blockerGate is null && bubbleId == 0 && phase is Phase.Reassembled or Phase.ShavronneActive)
                {
                    // Fallback when boss1.arm's GenericBlockerDisable is absent: spawn a 0.7-scale shield on mapboss1.
                    var guarded = phase == Phase.Reassembled ? shav : brutus;
                    bubbleId = await SpawnTimedEffect(runner, effects, guarded.Walk.Position(now),
                        BubbleArt, double.PositiveInfinity, scale: 0.7f);
                }
                if (phase == Phase.Reassembled &&
                    (brutus.LifePhases.Active || brutus.LifePhases.Begin(brutus.Life, brutus.MaxLife)))
                {
                    Protect(runner, brutusId, brutus, true);
                    // The client completes a launched hook even after a teleport. Hold the life
                    // floor and finish its travel without letting either boss start a new cast.
                    if (hook is not null)
                    {
                        await StepTravel(runner, brutus, now);
                        if (hook is not null) return;
                    }
                    phase = Phase.ShavronneActive;
                    MarkPhaseCompleted(runner.Instance, PhaseKey, 0);
                    brutus.LifePhases.Finish();
                    swing = null;
                    multi = null;
                    ClearEmpowerment();
                    StopAction(brutus, now);
                    StopAction(shav, now);
                    await CancelSpells(runner);
                    nextBarrageAt = now + 5;
                    nextPulseAt = now + 2;
                    nextBookAt = now + 9;
                    hits.Clear();
                    // A queued Teleport cast can replay from the circle after the swap.
                    // Move both on this tick and leave the ordinary cast for subsequent warps.
                    var circle = shav.Walk.Position(now);
                    var dest = RingSpot(runner, arenaCenter, Rng.NextDouble() * Math.Tau, 24);
                    await Reposition(runner, shavId, shav, dest, now, "[Shavronne] Leave circle");
                    shav.BusyUntil = now + 2 + runner.LockstepActionTail;
                    nextTeleportAt = now + 12;
                    if (runner.Layout.WalkableFor(circle.X, circle.Y, Math.Max(1, brutus.Variety!.ObjectSize - 1)) &&
                        (!runner.Barrier.Contains(circle)
                            || (blockerGate is not null && GateBarrierCells(runner, blockerGate).Contains(circle))))
                        await Reposition(runner, brutusId, brutus, circle, now, "[Brutus] Withdraw to circle");
                    else if (bubbleId != 0)
                        await FadeBubble(runner, now); // Rebuild around Brutus if the circle was obstructed.
                    Console.WriteLine("[gateway] Shavronne & Brutus: Phase 2 — Shavronne takes over");
                }
                if (phase == Phase.ShavronneActive && shav.LifePhases.Begin(shav.Life, shav.MaxLife))
                {
                    phase = Phase.Possessing;
                    MarkPhaseCompleted(runner.Instance, PhaseKey, 1);
                    StopAction(shav, now);
                    await CancelSpells(runner);
                    hits.Clear();
                }
                if (phase == Phase.Possessing)
                {
                    Protect(runner, shavId, shav, true);
                    Protect(runner, brutusId, brutus, true);
                    if (bubbleId != 0) await FadeBubble(runner, now);
                    if (now < bubbleGoneAt) return;
                    if (possessionEndsAt == 0)
                        await BeginPossession(runner, shav, brutus, now);
                }
            }

            if (phase == Phase.Possessing && brutusAlive)
            {
                if (now < possessionEndsAt) return;
                // Retire her without a kill. Only Brutus's final death should award credit and spawn Sin.
                if (shavAlive)
                {
                    Protect(runner, shavId, shav!, false);
                    await RetireMonsters(runner, [shavId]);
                    shavAlive = false;
                }
                await RetireMonsters(runner, books);
                books.Clear();
                await HealBoss(runner, brutusId, brutus!, (uint)((ulong)brutus!.MaxLife * PossessedLifePercent / 100),
                    "[Brutus] Possession heal");
                await UnlockBlockerGate(runner);
                phase = Phase.Possessed;
                MarkPhaseCompleted(runner.Instance, PhaseKey, 2);
            }

            bool shavFights = shavAlive && (!brutusAlive || phase == Phase.ShavronneActive);
            if (shavAlive) Protect(runner, shavId, shav!, !shavFights);
            if (brutusAlive) Protect(runner, brutusId, brutus!, shavFights);
            // Missing actors must not leave an unfinishable life floor or a permanently immune survivor.
            if (!brutusAlive || !shavAlive)
            {
                if (bubbleId != 0) await FadeBubble(runner, now);
                await UnlockBlockerGate(runner);
                var survivor = brutusAlive ? brutus! : shav!;
                if (survivor.LifePhases is { Completed: 0 } gate)
                {
                    if (gate.Active) gate.Finish();
                    else AdvancePhases(gate, 1);
                    PublishBossBarProtection(area, brutusAlive ? brutusId : shavId, survivor, false);
                }
            }

            // Changing stance cancels the active clip, so wait for the full release.
            var anchorPos = (shavFights ? shav! : brutus!).Walk.Position(now);
            if (brutusAlive && !initialized) await LeaveCradleStance(runner);
            if (!initialized)
            {
                initialized = true;
                arenaCenter = cachedMiddle ?? anchorPos;
                if (shavAlive) await BindEffects(runner, shavId, shav!, ShavronneEffects);
                if (brutusAlive) await BindEffects(runner, brutusId, brutus!, BrutusEffects);
                nextTeleportAt = now + 7.5;
                nextPulseAt = now + 4.5;
                nextBarrageAt = now + 6.0;
                nextBookAt = now + 3.5;
                nextBookPulseAt = now + 3.5;
                nextEmpowerAt = now + 1.75;
                nextMultiSlamAt = now + 4.5;
                nextHookAt = now + 7.5;
                nextLevSlamAt = now + 10.0;
                Console.WriteLine($"[gateway] Shavronne & Brutus controller active (phase={phase})");
            }
            if (brutusAlive && !shavFights)
                await StepTravel(runner, brutus!, now);
            if (shavAlive) await StepSpells(runner, shav!, brutusAlive, now);
            else if (beamId != 0 || spellEffects.Count != 0 || pending is not null || volley is not null)
                await CancelSpells(runner);
            bool empowered = brutusAlive && !shavFights && (phase == Phase.Possessed || now < beamEndsAt);
            if (empowered && empoweredActor == 0)
            {
                // Use the client aura for presentation only. Damage belongs to the chosen skill.
                empoweredActor = brutusId;
                area.Buffs.Set(brutusId, new(EmpoweredBuff, brutusId, Values: [0, 0]));
            }
            else if (!empowered) ClearEmpowerment();
            await StepBooks(runner, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);

            if (shavAlive && shavFights) await EnsureBossBar(runner, shavId, shav!);
            if (brutusAlive) await EnsureBossBar(runner, brutusId, brutus!);

            var target = NearestLivingTarget(runner, anchorPos, now, maxRange: 130, awakeId: shavFights ? shavId : brutusId);
            if (target is null) return;

            if (shavAlive)
            {
                shav!.Aggro = true;
                await StepShavronne(runner, shav, shavFights ? null : brutus, target, now);
            }
            if (brutusAlive)
            {
                if (shavFights) return;
                brutus!.Aggro = true;
                brutus.Target = target;
                await StepBrutus(runner, brutus, empowered, target, now);
            }
        }

        static void Protect(Player runner, uint id, SpawnedMonster actor, bool immune)
        {
            if (actor.DamageImmune == immune) return;
            SetInvulnerable(runner, id, actor, immune, CannotBeDamagedBuff);
            PublishBossBarProtection(runner.Area, id, actor, immune);
        }

        void StopAction(SpawnedMonster actor, double now)
        {
            actor.ActionGeneration++;
            Game.CancelMonsterAction(area, actor);
            actor.Walk.StopAt(now);
            actor.BusyUntil = now;
            actor.Target = null;
        }

        async Task StepOpening(Player runner, SpawnedMonster shav, SpawnedMonster brutus, double now)
        {
            var foot = brutus.Walk.Position(now);
            if (!openingStaged)
            {
                (int X, int Y) body = cradle is null ? foot : (cradle.X, cradle.Y);
                // mapboss1 marks the empty shield. Shavronne starts beside the table.
                circleSpot = runner.Instance.World.MonsterOrigins.TryGetValue(shavId, out var origin)
                    ? (origin.Object.GridX, origin.Object.GridY) : shav.Walk.Position(now);
                if (blockerGate is null)
                    bubbleId = await SpawnTimedEffect(
                        runner, effects, circleSpot, BubbleArt, double.PositiveInfinity, scale: 0.7f);
                // This stationary pose overlaps the table hull. Snapping to a walkable cell
                // puts her hand pulses out of reach. She warps to the shield before combat.
                var beside = (X: foot.X + (body.X - foot.X) * 2 / 5 + (circleSpot.X - foot.X) / 10,
                              Y: foot.Y + (body.Y - foot.Y) * 2 / 5 + (circleSpot.Y - foot.Y) / 10);
                shav.Walk.Teleport(beside.X, beside.Y, now);
                await Output.SendWorldRecord(runner, shavId,
                    [.. InstanceProtocol.Teleport(shavId, beside.X, beside.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                     .. InstanceProtocol.Orientation(shavId, MathF.Atan2(body.X - beside.X, beside.Y - body.Y))],
                    "[Shavronne] Beside cradle");
                openingStaged = true;
            }
            if (releaseAt == 0)
            {
                // Do not deadlock the opening if the player engages from farther than 90 cells; try both bosses and the
                // arena middle at normal combat range before waiting.
                var shavPos = shav.Walk.Position(now);
                var contact = NearestLivingTarget(runner, foot, now, 130, brutusId)
                    ?? NearestLivingTarget(runner, shavPos, now, 130, shavId)
                    ?? NearestLivingTarget(runner, foot, now, 130)
                    ?? (cachedMiddle is { } mid ? NearestLivingTarget(runner, mid, now, 130) : null);
                if (contact is null) return;
                if (runner.Instance.SetState(IntroSpeechFlag))
                {
                    ushort npcRow = VoiceLines.NpcRow(ShavronneSpeakerNpc) ?? ShavronneSpeakerRowFallback;
                    ushort audioRow = VoiceLines.Row("ShavronneTwoIntro") ?? ShavronneTwoIntroAudioFallback;
                    foreach (var p in ActivePlayers(runner))
                    {
                        var speech = InstanceNpcs.TextAudio(
                            shavId, npcRow, audioRow, ShavronneIntroDelayMs, mode: 2);
                        try
                        {
                            await Send(p, speech,
                                $"0x01c7 ShavronneTwoIntro 0x{shavId:x} (NPCs {npcRow}, NPCTextAudio {audioRow})");
                        }
                        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                    }
                }
                await Output.SendWorldRecord(runner, shavId, InstanceProtocol.AnimationUpdate(shavId, 0, 13),
                    "[Shavronne] Channel by cradle");
                releaseAt = now + CradleChannelSeconds;
                return;
            }
            if (now < releaseAt) return;

            MarkStarted(runner.Instance, PhaseKey);
            if (clawGate is not null && await TrySetGateLocked(runner, clawGate, true))
                ReplaceGateCreate(area, clawGate);
            await SetMonsterTransition(runner, shavId, shav, 2, "[Shavronne] Intro transition");
            await SetMonsterTransition(runner, brutusId, brutus, 2, "[Brutus] Intro transition");
            await Reposition(runner, shavId, shav, circleSpot, now, "[Shavronne] Enter circle");
            // The two cradle_emerge tracks and Shavronne's intro_02 share a six-second timeline.
            if (cradleGate is { Locked: true } && await TrySetGateLocked(runner, cradleGate, false))
                ReplaceGateCreate(area, cradleGate);
            await Output.SendWorldRecord(runner, brutusId, InstanceProtocol.AnimationUpdate(brutusId, 0, 3),
                "[Brutus] Cradle emergence");
            await Output.SendWorldRecord(runner, shavId,
                MonsterNativeCombatCues.StartRigClip(shavId, 12, 1f, circleSpot, cachedMiddle ?? foot),
                "[Shavronne] Cradle introduction");
            introEndsAt = now + 6;
        }

        async Task LeaveCradleStance(Player runner)
        {
            var origins = runner.Instance.World.MonsterOrigins;
            if (!origins.TryGetValue(brutusId, out var origin) || origin.Object.ActorStance != CradleStance) return;
            origins[brutusId] = origin with { Object = origin.Object with { ActorStance = 0 } };
            await Output.SendWorldRecord(runner, brutusId,
                InstanceProtocol.SetStance(brutusId, 0, InstanceProtocol.WorldOrderKey(brutusId), 0xa001),
                "[Brutus] Leave cradle stance");
        }

        async Task FadeBubble(Player runner, double now)
        {
            // The rig's second clip plays the shield collapse before the paired Dance.
            bubbleGoneAt = now + BubbleFadeSeconds;
            await Output.SendWorldRecord(runner, bubbleId, InstanceProtocol.AnimationUpdate(bubbleId, 0, 1),
                "[Shavronne] Shield collapse");
            int index = effects.FindIndex(fx => fx.Id == bubbleId);
            if (index >= 0) effects[index] = effects[index] with { Ends = bubbleGoneAt };
            bubbleId = 0;
        }

        async Task BeginPossession(Player runner, SpawnedMonster shav, SpawnedMonster brutus, double now)
        {
            // The two Dance clips share the hand contact at ~2.25 s. Put her within reach
            // and start them on the same tick, even when the last hook crossed the room.
            var at = brutus.Walk.Position(now);
            var from = shav.Walk.Position(now);
            var beside = RingSpot(runner, at, Math.Atan2(from.Y - at.Y, from.X - at.X), 8);
            await Reposition(runner, shavId, shav, beside, now, "[Shavronne] Join Brutus");
            await PlayPossession(runner, shavId, shav, at, brutusId, now);
            await PlayPossession(runner, brutusId, brutus, beside, shavId, now);
            // Shavronne's rig lasts 8.333 s, Brutus's 6.333 s.
            possessionEndsAt = now + 8.333;
            Console.WriteLine("[gateway] Shavronne & Brutus: Phase 3 — Shavronne possesses Brutus");
        }

        async Task Reposition(Player runner, uint id, SpawnedMonster actor, (int X, int Y) dest, double now, string log)
        {
            // Both one-shot clips start on the swap tick. Let the residual sparks finish.
            await SpawnTimedEffect(runner, effects, actor.Walk.Position(now), TeleportOutArt, now + 1.541);
            actor.Walk.Teleport(dest.X, dest.Y, now);
            await Output.SendWorldRecord(runner, id, InstanceProtocol.Teleport(id, dest.X, dest.Y,
                worldZ: InstanceProtocol.FollowTerrainZ), log);
            await SpawnTimedEffect(runner, effects, dest, TeleportInArt, now + 2.041);
        }

        async Task PlayPossession(Player runner, uint id, SpawnedMonster actor, (int X, int Y) aim, uint partner, double now)
        {
            StopAction(actor, now);
            if (Game.SkillsFor(runner).ActionSkillId("ShavronnePossess") is not ushort skill) return;
            var pos = actor.Walk.Position(now);
            ushort sequence = runner.Connection.LockstepClient ? actor.NextSequence() : runner.NextActionSequence();
            await Output.SendWorldRecord(runner, id, InstanceProtocol.ActionStartedNow(id, pos.X, pos.Y,
                aim.X, aim.Y, skill, sequence, 0x0801, partner), "[Shavronne] ShavronnePossess");
        }

        async Task StepBrutus(Player runner, SpawnedMonster brutus, bool empowered, Player target, double now)
        {
            if (!CanAct(brutus, now)) return;
            var pos = brutus.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            if (phase == Phase.Possessed && now >= nextLevSlamAt && dist <= 52)
            {
                if (await CastAction(runner, brutusId, brutus, 6369, aim, 4 + runner.LockstepActionTail, now,
                    "[Brutus] Levitation Slam", targetObjectId: target.Id, attackInPlace: true) is { } gen)
                {
                    nextLevSlamAt = now + 15;
                    slam = new(now, target.Id, gen);
                    return;
                }
            }

            if (now >= nextHookAt && dist is >= 16 and <= 58 && WallAhead(runner, brutus, pos, aim) is { } wall)
            {
                int effect = empowered ? 6368 : 6367;
                if (await CastAction(runner, brutusId, brutus, effect, wall, 2 + runner.LockstepActionTail, now,
                    empowered ? "[Brutus] Empowered Wall Hook" : "[Brutus] Wall Hook", attackInPlace: true) is { } gen)
                {
                    nextHookAt = now + 10;
                    hook = new(now, wall, gen, BrutusHit(runner, brutus, effect));
                    return;
                }
            }

            if (now >= nextMultiSlamAt && dist is > 1 and <= 32)
            {
                int effect = empowered ? 6711 : 6709;
                // The client plays the complete 3.5s action at authored speed, including its two facing windows.
                var attack = BrutusHit(runner, brutus, effect) with { Seconds = 3.5 };
                if (await CastAction(runner, brutusId, brutus, effect, aim, attack.Seconds + runner.LockstepActionTail,
                    now, empowered ? "[Brutus] Lightning Multi Slam" : "[Brutus] Multi Slam", target.Id,
                    attackInPlace: true) is { } gen)
                {
                    nextMultiSlamAt = now + 10;
                    var stats = Game.GolemData.Skill(Game.SkillsFor(runner), effect, brutus.Level).Stats;
                    double halfAngle = stats.GetValueOrDefault(Stat.GroundSlamConeAngleOverride, 30) / 2d;
                    // No base reach in the table. Use the rooftop's estimated 30 cells before the radius modifier.
                    double reach = 30 * (1 + stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
                    multi = new(now, gen, target, pos, attack, halfAngle, reach) { Aim = aim };
                }
                return;
            }

            double range = brutus.Variety!.AttackRange + 2;
            if (dist > range)
            {
                if (now >= nextBrutusChaseAt)
                {
                    await MoveToward(runner, brutusId, brutus, aim, now, range - 4);
                    nextBrutusChaseAt = now + 0.7;
                }
                return;
            }

            int melee = empowered ? 493 : 492;
            var strike = BrutusHit(runner, brutus, melee) with { Range = range };
            ushort sequence = 0;
            if (await CastAction(runner, brutusId, brutus, melee, aim, strike.Seconds + runner.LockstepActionTail,
                now, empowered ? "[Brutus] Empowered Melee" : "[Brutus] Melee", target.Id,
                attackInPlace: true, onStarted: seq => sequence = seq) is { } action)
            {
                var clip = Game.SkillsFor(runner).MonsterContact(Brutus, "Melee", sequence);
                swing = new(now + strike.Seconds * (clip?.ContactFraction ?? 0.5), target, action, sequence, strike);
            }
        }

        void ClearEmpowerment()
        {
            if (empoweredActor == 0) return;
            area.Buffs.Clear(empoweredActor, EmpoweredBuff, empoweredActor);
            empoweredActor = 0;
        }

        static MonsterAttack BrutusHit(Player runner, SpawnedMonster brutus, int effect)
        {
            var attack = BossKits.TriggeredHit(runner, brutus, brutus.Variety!, effect) with
            {
                SkillId = SkillIdFor(brutus, effect), Scripted = true, Use = null,
            };
            // Empowered melee, hook and landing convert physical damage in TriggeredHit.
            // Lightning Multi Slam keeps all of its physical damage and gains lightning on top.
            if (effect == 6711)
            {
                var stats = Game.GolemData.Skill(Game.SkillsFor(runner), effect, brutus.Level).Stats;
                var gain = stats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsLightning);
                var conversion = new DamageConversion().AddGain(DamageType.Physical, DamageType.Lightning, gain);
                attack = attack with { Damage = MonsterModEffects.ConvertHit(attack.Damage, conversion) };
            }
            return attack;
        }

        sealed record Swing(double At, Player Target, int Generation, ushort Sequence, MonsterAttack Attack);
        sealed record MultiSlam(double Start, int Generation, Player Target, (int X, int Y) Origin,
            MonsterAttack Attack, double HalfAngle, double Reach)
        {
            public (int X, int Y) Aim;
            public int Index;
            public double Reached = -1;
            public readonly HashSet<uint> Hit = [];
        }

        // Clip times in seconds on BruteTower's 3.5s multislam timeline.
        static readonly (double FaceFrom, double FaceUntil, double Contact)[] SlamCues =
            [(0, 0, 1.100), (1.312, 1.585, 1.866), (2.098, 2.355, 2.633)];

        async Task StepMultiSlam(Player runner, SpawnedMonster brutus, MultiSlam cast, double now)
        {
            double elapsed = now - cast.Start;
            var cue = SlamCues[cast.Index];
            if (elapsed >= cue.FaceFrom && elapsed < cue.FaceUntil && cast.Target.Area == area
                && !cast.Target.LeavingArea && !cast.Target.Closed && cast.Target.PlayerLife > 0)
            {
                var aim = cast.Target.Walk.Position(now);
                if (aim != cast.Origin) cast.Aim = aim;
            }
            if (elapsed < cue.Contact) return;

            // The client renders the physical or lightning spines for this action.
            // Sweep once per victim per wave, leaving the sides and the space behind Brutus safe.
            double front = Math.Min(cast.Reach, (elapsed - cue.Contact) * GroundSlamWave.CellsPerSecond);
            var direction = GroundSlamWave.Direction(cast.Origin, cast.Aim);
            bool Inside((int X, int Y) at) => Distance(cast.Origin, at) > cast.Reached
                && GroundSlamWave.Covers(direction, cast.Origin, at, cast.HalfAngle, front)
                && (runner.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(cast.Origin, at, sight, 1));
            foreach (var p in ActivePlayers(runner))
                await ArenaHazards.Hit(p, brutusId, brutus, cast.Attack, Inside,
                    () => !stopped && Alive(brutus) && brutus.ActionGeneration == cast.Generation,
                    minionFactor: 1, actorSource: true, affectsMinions: true, contact: cast.Hit.Add);
            cast.Reached = front;
            if (front < cast.Reach) return;
            cast.Hit.Clear();
            cast.Reached = -1;
            if (++cast.Index == SlamCues.Length) multi = null;
        }

        static (int X, int Y)? WallAhead(Player runner, SpawnedMonster brutus, (int X, int Y) from, (int X, int Y) aim)
        {
            // The chain attaches to terrain beyond the target. Do not cross a blocked tile or exit.
            int clearance = Math.Max(1, brutus.Variety!.ObjectSize - 1);
            double scale = 115 / Distance(from, aim);
            var end = (from.X + (int)Math.Round((aim.X - from.X) * scale),
                       from.Y + (int)Math.Round((aim.Y - from.Y) * scale));
            var last = from;
            foreach (var cell in ClientPathfinder.Line(from, end))
            {
                if (!runner.Layout.WalkableFor(cell.X, cell.Y, clearance) || runner.Barrier.Contains(cell))
                    return Distance(from, last) >= 12 ? last : null;
                last = cell;
            }
            return null;
        }

        async Task StepTravel(Player runner, SpawnedMonster brutus, double now)
        {
            bool Current(int gen) => !stopped && Alive(brutus) && !brutus.WorldHidden &&
                brutus.ActionGeneration == gen && Formulas.ActionFactor(brutus, now) > 0;

            if (swing is { } strike && (now >= strike.At || !Current(strike.Generation)))
            {
                swing = null;
                var victim = strike.Target;
                if (Current(strike.Generation) && victim.Area == area && !victim.Closed && !victim.LeavingArea
                    && !victim.Paused && victim.PlayerLife > 0)
                {
                    await Game.MonsterContact(victim, brutusId, brutus, strike.Generation, strike.Sequence, strike.Attack);
                }
            }
            if (multi is { } cast)
            {
                if (Current(cast.Generation)) await StepMultiSlam(runner, brutus, cast, now);
                else multi = null;
            }

            // BruteTower.act HookOut = pullslam. Only the moving body hits, once per victim.
            if (hook is { } h)
            {
                if (!Current(h.Generation)) { hook = null; return; }
                double start = h.Start + 1.266, end = h.Start + 1.533;
                if (now < start) return;
                if (h.Previous is null)
                {
                    h.Previous = brutus.Walk.Position(start);
                    brutus.Walk.Slide(h.Wall.X, h.Wall.Y, end - start, start);
                }
                var from = h.Previous.Value;
                var to = brutus.Walk.Position(now);
                h.Previous = to;
                double dx = to.X - from.X, dy = to.Y - from.Y;
                bool Touches((int X, int Y) point)
                {
                    double x = point.X - from.X, y = point.Y - from.Y;
                    double t = Math.Clamp((x * dx + y * dy) / Math.Max(1, dx * dx + dy * dy), 0, 1);
                    return Math.Pow(x - dx * t, 2) + Math.Pow(y - dy * t, 2) <= 6.5 * 6.5;
                }
                foreach (var p in ActivePlayers(runner))
                    await ArenaHazards.Hit(p, brutusId, brutus, h.Attack, Touches, () => Current(h.Generation),
                        minionFactor: 1, actorSource: true, affectsMinions: true, contact: h.Hit.Add);
                if (now >= end) hook = null;
            }

            // HookIn = levitationslam. Lock aim halfway through the clip, then land on hit_ground.
            if (slam is not { } s) return;
            if (!Current(s.Generation)) { slam = null; return; }
            if (now < s.Start + 2) return;
            if (s.Landing is null)
            {
                var target = ActivePlayers(runner).FirstOrDefault(p => p.Id == s.Target && p.PlayerLife > 0 &&
                    !p.Paused && !Formulas.InGracePeriod(p));
                if (target is null) { slam = null; return; }
                var spot = WalkableNear(runner, target.Walk.Position(now));
                if (!runner.Layout.WalkableFor(spot.X, spot.Y, Math.Max(1, brutus.Variety!.ObjectSize - 1)) || runner.Barrier.Contains(spot))
                {
                    slam = null;
                    return;
                }
                s.Landing = spot;
                await SpawnTimedEffect(runner, effects, spot, LightningGlowArt, s.Start + 3.172, scale: 1.4f);
            }
            if (now < s.Start + 3.172) return;
            slam = null;
            var at = s.Landing.Value;
            if (!Current(s.Generation) || runner.Barrier.Contains(at)) return;
            brutus.Walk.Teleport(at.X, at.Y, now);
            await Output.SendWorldRecord(runner, brutusId, InstanceProtocol.Teleport(brutusId, at.X, at.Y,
                worldZ: InstanceProtocol.FollowTerrainZ), "[Brutus] Levitation landing");
            // HookIn plays the landing explosion. Apply the hit once, at the locked spot.
            var attack = BrutusHit(runner, brutus, 6369);
            double radius = BossKits.AreaRadius(Game.SkillsFor(runner), 6369, brutus.Level) ?? 18;
            hits.Add(new(now, brutusId, brutus, at, radius, attack, s.Generation));
        }

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            runner.Instance.SetState(ManifestoUnlockedFlag);
            ClearEmpowerment();
            swing = null;
            multi = null;
            await CancelSpells(runner);
            hits.Clear();
            hook = null;
            slam = null;
            await RetireMonsters(runner, books);
            books.Clear();
            await ClearAllEffects(runner, effects);
            if (clawGate is not null && await TrySetGateLocked(runner, clawGate, false))
                ReplaceGateCreate(area, clawGate);
            if (cradleGate is { Locked: true } && await TrySetGateLocked(runner, cradleGate, false))
                ReplaceGateCreate(area, cradleGate);
            await UnlockBlockerGate(runner);
            foreach (var p in ActivePlayers(runner))
            {
                bool synced = false;
                try { synced = await SyncManifestoForViewer(p, unlocked: true); }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                if (synced) manifestoUnlockedPlayers.Add(p);
                else boundPlayers.Remove(p);
            }
            Console.WriteLine("[gateway] Shavronne & Brutus defeated; tomes, arena gates and hazards cleared");
        }
    }
}

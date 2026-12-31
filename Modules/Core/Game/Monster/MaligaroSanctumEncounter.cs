using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 7 — Maligaro's Sanctum (<c>2_7_5_map</c>) 3-phase sub-boss encounter controller:
/// <list type="bullet">
/// <item><b>Phase 1 (100%→75%)</b>: <c>Maligaro2[5692]</c> transitions <c>1 → 2</c> on engage, seals the boss room's
/// <c>AnimateReversible</c> door (<c>state 2</c>), and fights alone with <c>MaligaroTeleportSlam[6412]</c>,
/// <c>MaligaroWhirlingBlades[6434]</c>, <c>MaligaroTelekineticBlades*[6418,6420,6422,6424]</c>, and
/// <c>MaligaroComboAttack[6415]</c>. Any pre-placed Black Death / Fidelitas remain hidden and invulnerable.</item>
/// <item><b>Intermission 1 (75%)</b>: Maligaro casts <c>MaligaroVanish[6426]</c> targeting
/// <c>BlackDeathMaligaro[5698]</c> at her authored position, sequences <c>Emerge</c> + <c>Transitionable → 2</c>
/// before releasing her combat AI, then transitions himself (<c>Transitionable → 3</c>, <c>boss_life_bar = 0</c>,
/// <c>WorldHidden</c>). Black Death keeps normal rewards (her <c>BlackVenom</c> waits for Maligaro's final death,
/// Act7.cs), casting <c>MaligaroBlackDeathMortarBarrage[6335]</c> and caustic pools. Returning transitions Maligaro
/// back to state 2.</item>
/// <item><b>Intermission 2 (50%)</b>: Second <c>MaligaroVanish[6426]</c> targeting <c>FourLeggedDemonMaligaro[5700]</c>
/// sequences <c>Emerge</c> + <c>Transitionable → 2</c> on <b>Fidelitas</b> with server-side
/// <c>MaligaroDemonProximityShield[2848]</c> (<c>SetEncounterProximityShield</c>), <c>RapidSlam[6433]</c>, and
/// <c>AttackVortex[7807]</c>.</item>
/// <item><b>Finale (50%→0%)</b>: Maligaro returns in <c>Transitionable</c> state 4 with accelerated teleport slams and
/// telekinetic blade volleys; final death unlocks the arena door (<c>state 1</c>).</item>
/// </list>
/// </summary>
internal sealed class MaligaroSanctumEncounter : IEncounter
{
    public const string Area = "2_7_5_map";
    public const string Maligaro = "Metadata/Monsters/Maligaro/Maligaro2";                            // MV 5692
    public const string BlackDeath = "Metadata/Monsters/Spiders/BlackDeath/BlackDeathMaligaro";       // MV 5698
    public const string Fidelitas = "Metadata/Monsters/DemonFourLegged/FourLeggedDemonMaligaro";      // MV 5700

    const string PhaseKey = "MaligaroSanctum";
    const string DoorType = "Metadata/MiscellaneousObjects/AnimateReversible";
    static readonly int[] PhaseThresholds = [75, 50];
    static string VanishFlag(int sub) => $"boss-phase:{PhaseKey}:vanish-{sub}";
    static readonly int[] MaligaroEffects = [406, 6415, 6412, 6426, 6434, 6418, 5596, 6420, 6422, 6424];
    static readonly int[] BlackDeathEffects = [420, 6335, 6428, 6427];
    static readonly int[] FidelitasEffects = [420, 6433, 7807, 2848];

    const ushort ProximityShieldAuraBuff = 227; // proximity_shield_aura
    const int FidelitasShieldRadius = 32;

    const string ComboArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/combo_attack/combo_attack.ao";
    const string BladeSummonArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/telekinetic_blade/blade_summon.ao";
    const string BladeProjArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/telekinetic_blade/maligaro_projectile.ao";
    const string DesecrateArt = "Metadata/Effects/Spells/monsters_effects/act4/maligaro/desecrate_ground/ground_01.ao";
    const string BlackDeathMortarArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/blackdeath/purple_lightning_mortar/mortarimpact.ao";
    const string BlackDeathPoofArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/blackdeath/purple_poison/poisonpoof.ao";
    const string FidelitasShieldArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/fourleggeddemon/lightning_shield/lightning_shield.ao";
    const string FidelitasSlamArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/fourleggeddemon/ground_slam/groundslam.ao";
    const string FidelitasStrikeArt = "Metadata/Effects/Spells/monsters_effects/maligaro_act7_e/fourleggeddemon/purple_lightning_strike/lightning_strike.ao";

    // Per-instance fight and per-player hazard state: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    readonly Dictionary<Player, ArenaHazards.Exposure> causticExposures = [];
    Fight? fight;

    public MaligaroSanctumEncounter(EncounterContext context) => this.context = context;

    EncounterOutput Output => context.Output;
    EncounterMath Formulas => context.Formulas;
    EncounterRng Rng => context.Rng;
    BossCombat Combat => context.Combat;

    public bool NeedsBind => fight is { HasGates: true };

    public async Task Bind(Player viewer)
    {
        if (viewer.Paused || fight is null) return;
        try { await PresentGatesForPlayer(viewer, fight.AllGates); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex)) { }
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
        if (causticExposures.TryGetValue(player, out var exposure)) exposure.Last = double.NaN;
        causticExposures.Remove(player);
        if (fight is not null) ReleaseGatesForPlayer(player, fight.AllGates);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        if (fight is not null)
        {
            fight.StopAndClear();
            ReleaseGatesForArea(context.Area, fight.AllGates);
            fight = null;
        }
        foreach (var exposure in causticExposures.Values) exposure.Last = double.NaN;
        causticExposures.Clear();
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player)
    {
        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && m.Variety?.Id is Maligaro or BlackDeath or Fidelitas)
                return true;
        return false;
    }

    ArenaHazards.Exposure ExposureFor(Player player) =>
        causticExposures.TryGetValue(player, out var exposure) ? exposure : causticExposures[player] = new();

    bool TryExposure(Player player, out ArenaHazards.Exposure exposure) =>
        causticExposures.TryGetValue(player, out exposure!);

    void ResetExposures()
    {
        foreach (var exposure in causticExposures.Values) exposure.Last = double.NaN;
    }

    sealed record CausticPool((int X, int Y) At, double Ends, double Radius);

    sealed class Fight
    {
        readonly MaligaroSanctumEncounter encounter;
        readonly GameArea area;
        EncounterOutput Output => encounter.Output;
        EncounterMath Formulas => encounter.Formulas;
        EncounterRng Rng => encounter.Rng;
        BossCombat Combat => encounter.Combat;
        readonly (int X, int Y)? cachedMiddle;
        readonly List<GlyphQuest.Placement> doorPlacements;

        readonly List<ArenaGate> doors = [];
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly List<CausticPool> pools = [];

        public IEnumerable<ArenaGate> AllGates => doors;
        public bool HasGates => doors.Count > 0;

        uint maligaroId, blackDeathId, fidelitasId, pendingVanishTargetId;
        (int X, int Y) arenaCenter;
        bool doorsInit, preFightStateSet, initialized, vanished, subBossReady, cleaned, stopped, doorsUnlocked;
        int activeSubBoss; // 0 = none, 1 = Black Death, 2 = Fidelitas
        double subBossEmergeAt = double.PositiveInfinity;
        double maligaroTransition3At = double.PositiveInfinity;
        double hideAt = double.PositiveInfinity;
        double nextChaseAt, nextTeleportSlamAt, nextWhirlAt, nextBladesAt;
        double nextSubChaseAt, nextMortarAt, nextCausticNovaAt, nextRapidSlamAt, nextVortexAt;

        public Fight(MaligaroSanctumEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            var placed = AreaPlacements(owner);
            cachedMiddle = placed.Of("Metadata/MiscellaneousObjects/ArenaMiddle").FirstOrDefault() is { } m
                ? (m.X, m.Y) : null;
            doorPlacements = placed.Of(DoorType);
        }

        public void StopAndClear()
        {
            stopped = true;
            subBossEmergeAt = double.PositiveInfinity;
            maligaroTransition3At = double.PositiveInfinity;
            hideAt = double.PositiveInfinity;
            subBossReady = false;
            pendingVanishTargetId = 0;
            uint savedMaligaro = maligaroId, savedBlackDeath = blackDeathId, savedFidelitas = fidelitasId;
            uint[] effectIds = effects.Count > 0 ? [.. effects.Select(f => f.Id)] : [];

            effects.Clear();
            hits.Clear();
            pools.Clear();

            void Retire(GameArea current)
            {
                if (savedMaligaro != 0 && current.Monsters.TryGetValue(savedMaligaro, out var m))
                {
                    ClearInvulnerableOnUnload(current, savedMaligaro, m, CannotBeDamagedBuff);
                    Game.SetWorldHiddenField(m, false);
                }
                if (savedBlackDeath != 0 && current.Monsters.TryGetValue(savedBlackDeath, out var bd))
                {
                    ClearInvulnerableOnUnload(current, savedBlackDeath, bd, CannotBeDamagedBuff);
                    Game.SetWorldHiddenField(bd, false);
                }
                if (savedFidelitas != 0 && current.Monsters.TryGetValue(savedFidelitas, out var fid))
                {
                    ClearInvulnerableOnUnload(current, savedFidelitas, fid, CannotBeDamagedBuff);
                    Combat.SetEncounterProximityShield(current, fid, 0);
                    current.Buffs.Clear(savedFidelitas, ProximityShieldAuraBuff, savedFidelitas);
                    Game.SetWorldHiddenField(fid, false);
                }
                if (effectIds.Length > 0) ArenaHazards.RetireObjects(current, effectIds);
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);
            for (int i = pools.Count - 1; i >= 0; i--)
                if (now >= pools[i].Ends)
                    pools.RemoveAt(i);
            if (cleaned && !doorsUnlocked)
                doorsUnlocked = await UnlockDoors(runner);

            // Read the boss by its remembered id first; scan the area only when that lookup is gone.
            SpawnedMonster? maligaro = null;
            if (maligaroId != 0 && runner.Area.Monsters.TryGetValue(maligaroId, out var cached)
                && cached.Hostile && cached.Variety?.Id == Maligaro)
            {
                maligaro = cached;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && pair.Value.Variety?.Id == Maligaro)
                    {
                        maligaroId = pair.Key;
                        maligaro = pair.Value;
                        break;
                    }
                }
            }
            if (maligaro is not null && !Alive(maligaro))
            {
                if (!doorsInit) await EnsureDoorsInit(runner, startLocked: false);
                if (stopped) return;
                if (!cleaned) await Cleanup(runner, maligaro);
                return;
            }

            if (!doorsInit)
            {
                bool started = IsStarted(runner.Instance, PhaseKey);
                bool defeated = runner.Instance.HasState(PhaseFlag(PhaseKey, 2));
                await EnsureDoorsInit(runner, startLocked: started && !defeated);
                if (stopped) return;
            }

            // Read each sub-boss by its remembered id first; scan the area only when that lookup is gone.
            SpawnedMonster? bdHold = null;
            if (blackDeathId != 0 && runner.Area.Monsters.TryGetValue(blackDeathId, out var cachedBd)
                && cachedBd.Hostile && cachedBd.Variety?.Id == BlackDeath)
            {
                bdHold = cachedBd;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && pair.Value.Variety?.Id == BlackDeath)
                    {
                        blackDeathId = pair.Key;
                        bdHold = pair.Value;
                        break;
                    }
                }
            }
            SpawnedMonster? fidHold = null;
            if (fidelitasId != 0 && runner.Area.Monsters.TryGetValue(fidelitasId, out var cachedFid)
                && cachedFid.Hostile && cachedFid.Variety?.Id == Fidelitas)
            {
                fidHold = cachedFid;
            }
            else
            {
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Hostile && pair.Value.Variety?.Id == Fidelitas)
                    {
                        fidelitasId = pair.Key;
                        fidHold = pair.Value;
                        break;
                    }
                }
            }

            LifePhaseGate? phases = null;
            if (maligaro is not null)
            {
                SyncSavedPhases(runner.Instance, maligaro, PhaseKey, PhaseThresholds);
                phases = maligaro.LifePhases!;
                // Restore an in-progress sub-boss intermission after portal re-entry / encounter recreation so
                // Maligaro stays invulnerable & hidden and the active sub-boss is not hidden back away.
                if (!vanished && activeSubBoss == 0 && phases.Completed < 2)
                {
                    int expectedSub = phases.Completed + 1;
                    if (runner.Instance.HasState(VanishFlag(expectedSub)))
                    {
                        vanished = true;
                        activeSubBoss = expectedSub;
                        if (!phases.Active) phases.Begin(0, 1);
                        SetInvulnerable(runner, maligaroId, maligaro, true, CannotBeDamagedBuff);
                        RememberVisibleState(runner, maligaro, 3);
                        await Combat.SetWorldHidden(runner, maligaroId, maligaro, true);

                        // If hot-reloaded during the pre-Emerge state-1 handoff, finish Emerge + Transitionable -> 2
                        // instead of releasing the un-emerged sub-boss directly into combat AI.
                        uint activeId = expectedSub == 1 ? blackDeathId : fidelitasId;
                        var activeActor = expectedSub == 1 ? bdHold : fidHold;
                        bool stillState1 = activeId != 0 && activeActor is not null && Alive(activeActor)
                            && runner.Instance.World.MonsterOrigins.TryGetValue(activeId, out var subOrigin)
                            && subOrigin.Object.TransitionState <= 1;
                        if (stillState1)
                        {
                            await PublishSubBossForVanish(runner, activeId, activeActor!);
                            await BindEffects(runner, activeId, activeActor!,
                                expectedSub == 1 ? BlackDeathEffects : FidelitasEffects);
                            subBossReady = false;
                            subBossEmergeAt = runner.Area.Delta.HasCreateFor(activeId, runner) ? now + 0.05 : now;
                        }
                        else
                        {
                            subBossReady = true;
                            if (activeId != 0 && activeActor is not null && Alive(activeActor))
                                await BindEffects(runner, activeId, activeActor,
                                    expectedSub == 1 ? BlackDeathEffects : FidelitasEffects);
                        }
                    }
                }
            }
            if (activeSubBoss != 1 && bdHold is { } holdBd && Alive(holdBd))
                await HoldSubBoss(runner, blackDeathId, holdBd, hold: true);
            if (activeSubBoss != 2 && fidHold is { } holdFid && Alive(holdFid))
                await HoldSubBoss(runner, fidelitasId, holdFid, hold: true);

            // Emit deferred MaligaroVanish[6426] once the sub-boss's 0x02bb create has landed on every client.
            if (vanished && maligaro is not null && pendingVanishTargetId != 0)
            {
                uint vanishTarget = pendingVanishTargetId;
                (int X, int Y) vanishPos = maligaro.Walk.Position(now);
                if (!runner.Area.Monsters.TryGetValue(vanishTarget, out var subActor) || subActor.WorldHidden)
                    vanishTarget = maligaroId;
                else if (runner.Area.Delta.HasCreateFor(vanishTarget, runner))
                    vanishTarget = 0;
                else
                    vanishPos = subActor.Walk.Position(now);
                if (vanishTarget != 0 && LiveViewer(runner, area) is { } vanishViewer)
                    await EmitMaligaroVanish(vanishViewer, maligaro, vanishTarget, vanishPos, now);
            }

            // Sequence sub-boss Emerge + Transitionable -> 2 (~0.7s after Vanish), then state 3 (~1.0s) and hide.
            if (vanished && !subBossReady && now >= subBossEmergeAt)
            {
                uint subId = activeSubBoss == 1 ? blackDeathId : activeSubBoss == 2 ? fidelitasId : 0;
                var subActor = activeSubBoss == 1 ? bdHold : activeSubBoss == 2 ? fidHold : null;
                if (subId == 0 || subActor is null || !Alive(subActor)
                    || await EmergeSubBoss(runner, subId, subActor, now))
                {
                    subBossEmergeAt = double.PositiveInfinity;
                    subBossReady = true;
                }
            }
            if (vanished && maligaro is not null && now >= maligaroTransition3At)
            {
                if (LiveViewer(runner, area) is { } viewer
                    && await SetMonsterTransition(viewer, maligaroId, maligaro, 3,
                        $"0x02bc Maligaro 0x{maligaroId:x} vanishes (Transitionable -> 3)"))
                {
                    maligaroTransition3At = double.PositiveInfinity;
                    // During the clip a joiner can still get a state-3 create. Keep its bar off too.
                    await Game.SetMonsterStateAsync(viewer, maligaroId, maligaro, "boss_life_bar", 0);
                }
            }
            if (vanished && maligaro is not null && maligaroTransition3At == double.PositiveInfinity
                && now >= hideAt)
            {
                if (LiveViewer(runner, area) is { } viewer)
                {
                    hideAt = double.PositiveInfinity;
                    await Combat.SetWorldHidden(viewer, maligaroId, maligaro, true);
                }
            }

            // Missing Maligaro must not freeze the controller-owned sub-bosses.
            if (maligaro is null)
            {
                if (!subBossReady) return;
                if (activeSubBoss == 1 && bdHold is { } bd && Alive(bd))
                {
                    await EnsureSubBossActiveOnReentry(runner, blackDeathId, bd, now);
                    await EnsureBossBar(runner, blackDeathId, bd);
                    await StepCausticGround(runner, bd, now);
                    var bdTarget = NearestLivingTarget(runner, bd.Walk.Position(now), now, maxRange: 135, awakeId: blackDeathId);
                    if (bdTarget is not null) await StepBlackDeath(runner, blackDeathId, bd, bdTarget, now);
                }
                else if (activeSubBoss == 2 && fidHold is { } fid && Alive(fid))
                {
                    await EnsureSubBossActiveOnReentry(runner, fidelitasId, fid, now);
                    await EnsureBossBar(runner, fidelitasId, fid);
                    await StepCausticGround(runner, fid, now);
                    var fidTarget = NearestLivingTarget(runner, fid.Walk.Position(now), now, maxRange: 135, awakeId: fidelitasId);
                    if (fidTarget is not null) await StepFidelitas(runner, fidelitasId, fid, fidTarget, now);
                }
                else if (!(bdHold is { } anyBd && Alive(anyBd)) && !(fidHold is { } anyFid && Alive(anyFid)))
                {
                    if (!cleaned) await Cleanup(runner, null);
                }
                return;
            }

            var pos = maligaro.Walk.Position(now);
            if (!initialized)
            {
                bool wasStarted = IsStarted(runner.Instance, PhaseKey);
                var preTarget = NearestLivingTarget(runner, pos, now, maxRange: 135, awakeId: maligaroId);
                if (!wasStarted && !vanished && preTarget is null)
                {
                    // maligaro2.ot state 1 = Before Fight; hold doors open until a player engages.
                    if (!preFightStateSet)
                    {
                        if (await SetMonsterTransition(runner, maligaroId, maligaro, 1,
                            $"0x02bc Maligaro 0x{maligaroId:x} pre-fight (Transitionable -> 1)"))
                            preFightStateSet = true;
                    }
                    return;
                }
                initialized = true;
                arenaCenter = cachedMiddle ?? pos;
                maligaro.Aggro = true;
                MarkStarted(runner.Instance, PhaseKey);
                foreach (var g in doors) await SetGateLocked(runner, g, true);
                await BindEffects(runner, maligaroId, maligaro, MaligaroEffects);
                if (!vanished)
                {
                    byte engageState = phases!.Completed >= 2 ? (byte)4 : (byte)2;
                    await SetMonsterTransition(runner, maligaroId, maligaro, engageState,
                        $"0x02bc Maligaro 0x{maligaroId:x} active phase (Transitionable -> {engageState})");
                    RememberVisibleState(runner, maligaro, engageState);
                }
                nextTeleportSlamAt = now + 5.5;
                nextWhirlAt = now + 3.5;
                nextBladesAt = now + 7.5;
                Console.WriteLine($"[gateway] Maligaro Sanctum controller active for 0x{maligaroId:x} (phases done {maligaro.LifePhases!.Completed})");
            }

            if (vanished)
            {
                if (!maligaro.DamageImmune || maligaro.Effects[Stat.BaseCannotBeDamaged] == 0)
                    SetInvulnerable(runner, maligaroId, maligaro, true, CannotBeDamagedBuff);
                if (!subBossReady) return;
                if (activeSubBoss == 1)
                {
                    if (blackDeathId != 0 && runner.Area.Monsters.TryGetValue(blackDeathId, out var bd) && Alive(bd))
                    {
                        await EnsureSubBossActiveOnReentry(runner, blackDeathId, bd, now);
                        await EnsureBossBar(runner, blackDeathId, bd);
                        await StepCausticGround(runner, bd, now);
                        var bdTarget = NearestLivingTarget(runner, bd.Walk.Position(now), now, maxRange: 135, awakeId: blackDeathId);
                        if (bdTarget is not null) await StepBlackDeath(runner, blackDeathId, bd, bdTarget, now);
                        return;
                    }
                    await ReturnFromVanish(runner, maligaro, phases!, now, "Black Death defeated");
                    return;
                }
                if (activeSubBoss == 2)
                {
                    if (fidelitasId != 0 && runner.Area.Monsters.TryGetValue(fidelitasId, out var fid) && Alive(fid))
                    {
                        await EnsureSubBossActiveOnReentry(runner, fidelitasId, fid, now);
                        await EnsureBossBar(runner, fidelitasId, fid);
                        await StepCausticGround(runner, fid, now);
                        var fidTarget = NearestLivingTarget(runner, fid.Walk.Position(now), now, maxRange: 135, awakeId: fidelitasId);
                        if (fidTarget is not null) await StepFidelitas(runner, fidelitasId, fid, fidTarget, now);
                        return;
                    }
                    await ReturnFromVanish(runner, maligaro, phases!, now, "Fidelitas defeated");
                    return;
                }
            }

            // Ensure Maligaro is vulnerable and visible outside intermissions
            if (maligaro.DamageImmune || maligaro.Effects[Stat.BaseCannotBeDamaged] != 0)
                SetInvulnerable(runner, maligaroId, maligaro, false, CannotBeDamagedBuff);
            if (maligaro.WorldHidden)
                await Combat.SetWorldHidden(runner, maligaroId, maligaro, false);

            // Trigger 75% (Black Death) and 50% (Fidelitas) Vanish intermissions
            if (!vanished && phases!.Completed < 2 && (phases.Active || phases.Begin(maligaro.Life, maligaro.MaxLife)))
            {
                int sub = phases.Completed == 0 ? 1 : 2;
                await BeginVanish(runner, maligaro, sub, now);
                return;
            }

            await EnsureBossBar(runner, maligaroId, maligaro);
            await StepCausticGround(runner, maligaro, now);

            if (vanished) return;

            var target = NearestLivingTarget(runner, pos, now, maxRange: 135, awakeId: maligaroId);
            if (target is null) return;
            maligaro.Target = target;

            if (!CanAct(maligaro, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);
            bool finale = phases!.Completed >= 2;

            // MaligaroTeleportSlam[6412]
            if (now >= nextTeleportSlamAt && dist <= 65)
            {
                nextTeleportSlamAt = now + (finale ? 6.5 : 8.5);
                var landing = WalkableNear(runner, aim);
                if (await CastAction(runner, maligaroId, maligaro, 6412, landing, 1.35, now, "[Maligaro] Teleport Slam") is { } gen)
                {
                    maligaro.Walk.Teleport(landing.X, landing.Y, now);
                    await Output.SendWorldRecord(runner, maligaroId, InstanceProtocol.Teleport(maligaroId, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
                    await SpawnTimedEffect(runner, effects, landing, ComboArt, now + 1.2, scale: 1.25f);
                    hits.Add(new(now + 0.85, maligaroId, maligaro, landing, 14,
                        HybridAttack(maligaro, DamageType.Chaos, 0.9, 0.7, 14), gen, DesecrateArt, 1.15f));
                    return;
                }
            }

            // MaligaroTelekineticBlades*[6418/6420/6422/6424]
            if (now >= nextBladesAt && dist <= 65)
            {
                nextBladesAt = now + (finale ? 5.5 : 7.5);
                int[] bladeEffects = [6418, 6420, 6422, 6424];
                int eff = bladeEffects[Rng.Next(bladeEffects.Length)];
                if (await CastAction(runner, maligaroId, maligaro, eff, aim, 1.15, now, "[Maligaro] Telekinetic Blades") is { } gen)
                {
                    double baseAngle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var atk = HybridAttack(maligaro, DamageType.Chaos, 0.65, 0.65, 9, spell: true);
                    for (int i = -1; i <= 1; i++)
                    {
                        double a = baseAngle + i * 0.25;
                        var drop = WalkableNear(runner, (
                            (int)Math.Round(pos.X + Math.Cos(a) * Math.Min(45, dist + 6)),
                            (int)Math.Round(pos.Y + Math.Sin(a) * Math.Min(45, dist + 6))));
                        await SpawnTimedEffect(runner, effects, drop, BladeSummonArt, now + 0.9, scale: 1.0f);
                        hits.Add(new(now + 0.7 + Math.Abs(i) * 0.1, maligaroId, maligaro, drop, 9, atk, gen, BladeProjArt, 1.0f));
                    }
                    return;
                }
            }

            // MaligaroWhirlingBlades[6434]
            if (now >= nextWhirlAt && dist is >= 10 and <= 48)
            {
                nextWhirlAt = now + (finale ? 5.0 : 6.5);
                double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                var dest = WalkableNear(runner, (
                    (int)Math.Round(pos.X + Math.Cos(angle) * Math.Min(34, dist + 8)),
                    (int)Math.Round(pos.Y + Math.Sin(angle) * Math.Min(34, dist + 8))));
                if (await CastAction(runner, maligaroId, maligaro, 6434, dest, 1.0, now, "[Maligaro] Whirling Blades") is { } gen)
                {
                    var mid = ((pos.X + dest.X) / 2, (pos.Y + dest.Y) / 2);
                    maligaro.Walk.Teleport(dest.X, dest.Y, now);
                    await Output.SendWorldRecord(runner, maligaroId, InstanceProtocol.Teleport(maligaroId, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
                    var atk = HybridAttack(maligaro, DamageType.Chaos, 0.8, 0.45, 11);
                    hits.Add(new(now + 0.35, maligaroId, maligaro, mid, 10, atk, gen));
                    hits.Add(new(now + 0.6, maligaroId, maligaro, dest, 11, atk, gen, ComboArt, 1.0f));
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, maligaroId, maligaro, target, now, nextChaseAt, hits, meleeScale: 1.05, meleeEffect: 6415);
        }

        async Task BeginVanish(Player runner, SpawnedMonster maligaro, int sub, double now)
        {
            // Enforce full invulnerability during staging so no hit, projectile, or ailment can damage Maligaro
            // across awaits; keep vanish state unarmed until the sub-boss is staged so an output throw rolls back
            // cleanly and retries on the next tick instead of soft-locking invulnerability and arena doors.
            SetInvulnerable(runner, maligaroId, maligaro, true, CannotBeDamagedBuff);
            var pos = maligaro.Walk.Position(now);
            maligaro.Walk.Cancel(now);
            maligaro.Walk.Teleport(pos.X, pos.Y, now);

            bool armed = false;
            try
            {
                if (sub == 1)
                {
                    // Preserve pre-placed Black Death's authored position; publish in state 1
                    // (portal_emerge_01 paused), invulnerable and immobile until the ~0.7s Emerge handoff completes.
                    var existing = runner.Area.Monsters.FirstOrDefault(
                        p => p.Value.Variety?.Id == BlackDeath && Alive(p.Value));
                    if (existing.Value is { } bd)
                    {
                        blackDeathId = existing.Key;
                        await PublishSubBossForVanish(runner, blackDeathId, bd);
                        if (stopped || cleaned) return;
                    }
                    else if (Game.Monsters.Find(BlackDeath) is { Supported: true, Id: BlackDeath } bdVar)
                    {
                        var spot = WalkableNear(runner, arenaCenter);
                        blackDeathId = await Game.SpawnMonster(runner, bdVar, maligaro.Level, MonsterRarity.Unique,
                            spot.X, spot.Y, instanceOwned: true, shape: o => o with { TransitionState = 1 },
                            owned: (_, m) => { m.Aggro = false; m.EntranceGrace = true; m.NoRewards = false; },
                            ownedCurrent: () => !stopped && !cleaned);
                        if (stopped || cleaned) return;
                        if (blackDeathId != 0 && runner.Area.Monsters.TryGetValue(blackDeathId, out var spawnedBd))
                            SetInvulnerable(runner, blackDeathId, spawnedBd, true, CannotBeDamagedBuff);
                    }
                    if (blackDeathId != 0 && runner.Area.Monsters.TryGetValue(blackDeathId, out var bdActor))
                    {
                        await BindEffects(runner, blackDeathId, bdActor, BlackDeathEffects);
                        if (stopped || cleaned) return;
                    }
                    nextMortarAt = now + 2.5;
                    nextCausticNovaAt = now + 5.0;
                    Console.WriteLine(
                        $"[gateway] Maligaro 0x{maligaroId:x}: Vanished -> Black Death 0x{blackDeathId:x} staged");
                }
                else
                {
                    // Preserve pre-placed Fidelitas's authored position; publish in state 1
                    // (portal_emerge_01 paused), invulnerable and immobile until the ~0.7s Emerge handoff completes.
                    var existing = runner.Area.Monsters.FirstOrDefault(
                        p => p.Value.Variety?.Id == Fidelitas && Alive(p.Value));
                    if (existing.Value is { } fid)
                    {
                        fidelitasId = existing.Key;
                        await PublishSubBossForVanish(runner, fidelitasId, fid);
                        if (stopped || cleaned) return;
                    }
                    else if (Game.Monsters.Find(Fidelitas) is { Supported: true, Id: Fidelitas } fidVar)
                    {
                        var spot = WalkableNear(runner, arenaCenter);
                        fidelitasId = await Game.SpawnMonster(runner, fidVar, maligaro.Level, MonsterRarity.Unique,
                            spot.X, spot.Y, instanceOwned: true, shape: o => o with { TransitionState = 1 },
                            owned: (_, m) => { m.Aggro = false; m.EntranceGrace = true; m.NoRewards = true; },
                            ownedCurrent: () => !stopped && !cleaned);
                        if (stopped || cleaned) return;
                        if (fidelitasId != 0 && runner.Area.Monsters.TryGetValue(fidelitasId, out var spawnedFid))
                            SetInvulnerable(runner, fidelitasId, spawnedFid, true, CannotBeDamagedBuff);
                    }
                    if (fidelitasId != 0 && runner.Area.Monsters.TryGetValue(fidelitasId, out var fidActor))
                    {
                        await BindEffects(runner, fidelitasId, fidActor, FidelitasEffects);
                        if (stopped || cleaned) return;
                    }
                    nextRapidSlamAt = now + 3.0;
                    nextVortexAt = now + 5.5;
                    Console.WriteLine(
                        $"[gateway] Maligaro 0x{maligaroId:x}: Vanished -> Fidelitas 0x{fidelitasId:x} staged");
                }

                // MaligaroVanish[6426] (ActionType 636, tgt=[4]): arm vanish state + pendingVanishTargetId together
                // BEFORE emitting so an output throw in EmitMaligaroVanish retries cleanly on the next Step tick.
                uint subId = sub == 1 ? blackDeathId : fidelitasId;
                SpawnedMonster? subActor = null;
                bool hasSubTarget = subId != 0
                    && runner.Area.Monsters.TryGetValue(subId, out subActor) && !subActor.WorldHidden;
                uint vanishTarget = hasSubTarget ? subId : maligaroId;

                vanished = true;
                activeSubBoss = sub;
                subBossReady = false;
                pendingVanishTargetId = vanishTarget;
                runner.Instance.SetState(VanishFlag(sub));
                armed = true;

                if (!hasSubTarget)
                    await EmitMaligaroVanish(runner, maligaro, maligaroId, pos, now);
                else if (!runner.Area.Delta.HasCreateFor(subId, runner))
                    await EmitMaligaroVanish(runner, maligaro, subId, subActor!.Walk.Position(now), now);
            }
            finally
            {
                if (!armed && !stopped && !cleaned && !vanished)
                    SetInvulnerable(runner, maligaroId, maligaro, false, CannotBeDamagedBuff);
            }
        }

        async Task PublishSubBossForVanish(Player runner, uint id, SpawnedMonster m)
        {
            m.EntranceGrace = true;
            m.Aggro = false;
            SetInvulnerable(runner, id, m, true, CannotBeDamagedBuff);
            var origins = runner.Instance.World.MonsterOrigins;
            if (origins.TryGetValue(id, out var origin) && origin.Object.TransitionState != 1)
                origins[id] = origin with { Object = origin.Object with { TransitionState = 1 } };
            if (m.WorldHidden)
                await Combat.SetWorldHidden(runner, id, m, false);
        }

        async Task<bool> EmergeSubBoss(Player runner, uint id, SpawnedMonster m, double now)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            var at = m.Walk.Position(now);
            double clipSeconds = m.Variety is { } v ? Game.Emerges.Seconds(v) : MonsterEmerge.DefaultSeconds;
            if (m.Variety is { } variety && Game.Emerges.SkillId is ushort emergeSkill)
            {
                int trIdx = QuestObject.TransitionableIndex(variety.ComponentsOrBase);
                ushort seq = m.NextSequence();
                byte[]? transition = trIdx >= 0 ? InstanceEntities.TransitionableUpdate(id, (byte)trIdx, 2) : null;
                byte[]? blocking = variety.PositionedBlocking && !m.NonBlocking
                    ? InstanceProtocol.SetBlocking(id, blocking: true, flag2: false,
                        orderKey: InstanceProtocol.WorldOrderKey(id), checkpoint: 0x7000)
                    : null;
                byte[] emergeStart = InstanceProtocol.ActionStarted(
                    id, at.X, at.Y, at.X, at.Y, emergeSkill, seq, 0x0800, id);
                byte[] emergeEnd = InstanceProtocol.ActionEnded(id);
                List<byte[]> records = [];
                if (transition is not null) records.Add(transition);
                if (blocking is not null) records.Add(blocking);
                records.Add(emergeStart);
                records.Add(emergeEnd);
                byte[][] batch = [.. records];
                var origins = viewer.Instance.World.MonsterOrigins;
                bool sent = await Game.SendWorldRecordsResult(viewer, id, () =>
                {
                    Game.EmergeStartsLocked(viewer, m, clipSeconds);
                    return batch;
                }, $"0x01ab Maligaro sub-boss 0x{id:x} ({m.Label}) emerges (state 2, 0x{emergeSkill:x4})",
                still: () => !stopped && Alive(m));
                if (!sent) return false;
                if (origins.TryGetValue(id, out var origin))
                    origins[id] = origin with { Object = origin.Object with { TransitionState = 2 } };
                m.BusyUntil = Math.Max(m.BusyUntil, now + clipSeconds);
            }
            else if (!await SetMonsterTransition(viewer, id, m, 2,
                $"0x02bc Maligaro sub-boss 0x{id:x} emerges (Transitionable -> 2)"))
            {
                return false;
            }
            m.EntranceGrace = false;
            m.Aggro = true;
            SetInvulnerable(viewer, id, m, false, CannotBeDamagedBuff);
            if (activeSubBoss == 2)
            {
                Combat.SetEncounterProximityShield(area, m, FidelitasShieldRadius);
                area.Buffs.Set(id, new(ProximityShieldAuraBuff, id));
                await SpawnTimedEffect(viewer, effects, at, FidelitasShieldArt, now + 4.0, scale: 1.25f);
            }
            return true;
        }

        async Task EnsureSubBossActiveOnReentry(Player runner, uint id, SpawnedMonster m, double now)
        {
            if (!m.WorldHidden && !m.EntranceGrace && !m.DamageImmune) return;
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return;
            var origins = viewer.Instance.World.MonsterOrigins;
            if (m.WorldHidden)
            {
                if (origins.TryGetValue(id, out var origin) && origin.Object.TransitionState != 2)
                    origins[id] = origin with { Object = origin.Object with { TransitionState = 2 } };
                await Combat.SetWorldHidden(viewer, id, m, false);
                if (m.WorldHidden) return;
            }
            else if (!await SetMonsterTransition(viewer, id, m, 2,
                $"0x02bc Maligaro sub-boss 0x{id:x} restored active (Transitionable -> 2)"))
            {
                return;
            }
            m.EntranceGrace = false;
            m.Aggro = true;
            SetInvulnerable(viewer, id, m, false, CannotBeDamagedBuff);
            await BindEffects(viewer, id, m, activeSubBoss == 1 ? BlackDeathEffects : FidelitasEffects);
            if (activeSubBoss == 2)
            {
                Combat.SetEncounterProximityShield(area, m, FidelitasShieldRadius);
                area.Buffs.Set(id, new(ProximityShieldAuraBuff, id));
                await SpawnTimedEffect(viewer, effects, m.Walk.Position(now), FidelitasShieldArt,
                    now + 4.0, scale: 1.25f);
            }
        }

        async Task EmitMaligaroVanish(Player runner, SpawnedMonster maligaro, uint targetEntityId,
            (int X, int Y) targetPos, double now)
        {
            await CastAction(runner, maligaroId, maligaro, 6426, targetPos, 1.0, now,
                "[Maligaro] Vanish", targetObjectId: targetEntityId);
            if (stopped || cleaned) return;
            // Stage sub-boss Emerge (~0.7s), Maligaro state 3 + boss_life_bar = 0 (~1.0s), then WorldHidden (~1.25s)
            // on the serialized encounter tick (no unlocked background task), clearing pendingVanishTargetId only
            // after the timers are armed so an output throw retries cleanly instead of soft-locking invulnerability.
            double t = Game.AreaTime(runner);
            subBossEmergeAt = t + 0.7;
            maligaroTransition3At = t + 1.0;
            hideAt = t + 1.25;
            pendingVanishTargetId = 0;
        }

        // The bar update is once per area. A new viewer or a recreated actor gets its bar from the create instead.
        void RememberVisibleState(Player runner, SpawnedMonster maligaro, byte? transition = null)
        {
            var origins = runner.Instance.World.MonsterOrigins;
            if (!origins.TryGetValue(maligaroId, out var origin)) return;
            origins[maligaroId] = origin with
            {
                Object = origin.Object with
                {
                    TransitionState = transition ?? origin.Object.TransitionState,
                    StateMachine = maligaro.States ?? origin.Object.StateMachine,
                },
            };
        }

        async Task ReturnFromVanish(Player runner, SpawnedMonster maligaro, LifePhaseGate phases, double now,
            string reason)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return;
            bool enteredState3 = maligaroTransition3At == double.PositiveInfinity;
            byte returnState = phases.Completed == 0 ? (byte)2 : (byte)4;
            maligaro.Walk.Teleport(arenaCenter.X, arenaCenter.Y, now);
            // Update MonsterOrigins BEFORE unhiding so AddMonsterCreate creates Maligaro in returnState (2 or 4)
            // rather than create_state_3 (which executes DisableRendering/RemoveCollidability, while state 4 only
            // runs EnableRendering). If a sub-boss died after state 3 but before the hide elapsed, force
            // remove+recreate for both returnState 2 and returnState 4 so rendering and collidability restore cleanly.
            if (enteredState3 && !maligaro.WorldHidden)
            {
                await Combat.SetWorldHidden(viewer, maligaroId, maligaro, true);
                if (stopped || cleaned || !maligaro.WorldHidden) return;
            }
            viewer = LiveViewer(runner, area);
            if (viewer is null) return;
            bool recreate = maligaro.WorldHidden;
            if (recreate)
            {
                maligaro.States = maligaro.States?.Set("boss_life_bar", 1);
                RememberVisibleState(viewer, maligaro, returnState);
                await Combat.SetWorldHidden(viewer, maligaroId, maligaro, false);
                if (stopped || cleaned || maligaro.WorldHidden) return;
            }
            viewer = LiveViewer(runner, area);
            if (viewer is null) return;
            if (!await Game.SendWorldRecord(viewer, maligaroId,
                () => InstanceProtocol.Teleport(maligaroId, arenaCenter.X, arenaCenter.Y,
                    worldZ: InstanceProtocol.FollowTerrainZ), null))
                return;
            if (stopped || cleaned) return;
            viewer = LiveViewer(runner, area);
            if (viewer is null) return;
            if (!await SetMonsterTransition(viewer, maligaroId, maligaro, returnState,
                $"0x02bc Maligaro 0x{maligaroId:x} returns (Transitionable -> {returnState})"))
                return;
            if (stopped || cleaned) return;
            // A quick Fidelitas kill leaves the existing actor in place. Show its bar after transition 4.
            if (!recreate)
            {
                viewer = LiveViewer(runner, area);
                if (viewer is null) return;
                await Game.SetMonsterStateAsync(viewer, maligaroId, maligaro, "boss_life_bar", 1);
                if (stopped || cleaned) return;
            }
            vanished = false;
            activeSubBoss = 0;
            subBossReady = false;
            pendingVanishTargetId = 0;
            subBossEmergeAt = double.PositiveInfinity;
            maligaroTransition3At = double.PositiveInfinity;
            hideAt = double.PositiveInfinity;
            SetInvulnerable(viewer, maligaroId, maligaro, false, CannotBeDamagedBuff);
            MarkPhaseCompleted(viewer.Instance, PhaseKey, phases.Completed);
            phases.Finish();
            nextTeleportSlamAt = now + 3.0;
            nextBladesAt = now + 4.5;
            Console.WriteLine(
                $"[gateway] Maligaro 0x{maligaroId:x}: {reason}; returns ({phases.Completed}/2 phases complete)");
        }

        async Task HoldSubBoss(Player runner, uint id, SpawnedMonster m, bool hold)
        {
            if (hold)
            {
                if (!m.DamageImmune || m.Effects[Stat.BaseCannotBeDamaged] == 0)
                    SetInvulnerable(runner, id, m, true, CannotBeDamagedBuff);
                var origins = runner.Instance.World.MonsterOrigins;
                if (origins.TryGetValue(id, out var origin) && origin.Object.TransitionState != 1)
                    origins[id] = origin with { Object = origin.Object with { TransitionState = 1 } };
                if (!m.WorldHidden)
                    await Combat.SetWorldHidden(runner, id, m, true);
                m.EntranceGrace = true;
            }
            else
            {
                m.EntranceGrace = false;
                m.Aggro = true;
                SetInvulnerable(runner, id, m, false, CannotBeDamagedBuff);
                await Combat.SetWorldHidden(runner, id, m, false);
            }
        }

        async Task StepBlackDeath(Player runner, uint id, SpawnedMonster bd, Player target, double now)
        {
            bd.Target = target;
            if (!CanAct(bd, now)) return;
            var pos = bd.Walk.Position(now);
            var aim = target.Walk.Position(now);

            // MaligaroBlackDeathMortarBarrage[6335] — caustic mortar barrage
            if (now >= nextMortarAt && Distance(pos, aim) <= 68)
            {
                nextMortarAt = now + 5.5;
                if (await CastAction(runner, id, bd, 6335, aim, 1.35, now, "[Black Death] Caustic Mortar Barrage") is { } gen)
                {
                    var rng = Rng;
                    var atk = ElementalSpellAttack(bd, DamageType.Chaos, 1.0, 10.5);
                    for (int i = 0; i < 4; i++)
                    {
                        var drop = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, i == 0 ? 0 : 6 + i * 4);
                        await SpawnTimedEffect(runner, effects, drop, BlackDeathPoofArt, now + 0.8 + i * 0.2, scale: 1.05f);
                        hits.Add(new(now + 0.75 + i * 0.2, id, bd, drop, 10, atk, gen, BlackDeathMortarArt, 1.1f));
                        pools.Add(new(drop, now + 7.0, 8.5));
                    }
                    return;
                }
            }

            // NovaProjectileSpellBlackDeathCausticGround[6428]
            if (now >= nextCausticNovaAt && Distance(pos, aim) <= 40)
            {
                nextCausticNovaAt = now + 7.5;
                if (await CastAction(runner, id, bd, 6428, aim, 1.1, now, "[Black Death] Caustic Nova") is { } gen)
                {
                    await SpawnTimedEffect(runner, effects, pos, BlackDeathPoofArt, now + 1.3, scale: 1.3f);
                    pools.Add(new(pos, now + 7.5, 13.0));
                    hits.Add(new(now + 0.6, id, bd, pos, 18,
                        ElementalSpellAttack(bd, DamageType.Chaos, 1.05, 18), gen, BlackDeathMortarArt, 1.2f));
                    return;
                }
            }

            nextSubChaseAt = await StepChaseOrMelee(runner, id, bd, target, now, nextSubChaseAt, hits, meleeScale: 1.0, meleeEffect: 420);
        }

        async Task StepFidelitas(Player runner, uint id, SpawnedMonster fid, Player target, double now)
        {
            fid.Target = target;
            if (fid.Effects[Stat.CannotBeDamagedByThingsOutsideRadius] == 0)
            {
                Combat.SetEncounterProximityShield(runner.Area, fid, FidelitasShieldRadius);
                runner.Area.Buffs.Set(id, new(ProximityShieldAuraBuff, id));
            }
            if (!CanAct(fid, now)) return;
            var pos = fid.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // RapidSlam[6433]
            if (now >= nextRapidSlamAt && dist <= 34)
            {
                nextRapidSlamAt = now + 5.5;
                if (await CastAction(runner, id, fid, 6433, aim, 1.4, now, "[Fidelitas] Rapid Slam") is { } gen)
                {
                    var atk = HybridAttack(fid, DamageType.Lightning, 0.8, 0.75, 13);
                    for (int s = 0; s < 3; s++)
                        hits.Add(new(now + 0.4 + s * 0.35, id, fid, aim, 13, atk, gen, FidelitasSlamArt, 1.15f));
                    return;
                }
            }

            // AttackVortex[7807] — sweeping lightning strike vortex
            if (now >= nextVortexAt && dist <= 30)
            {
                nextVortexAt = now + 7.0;
                if (await CastAction(runner, id, fid, 7807, aim, 1.25, now, "[Fidelitas] Attack Vortex") is { } gen)
                {
                    await SpawnTimedEffect(runner, effects, pos, FidelitasStrikeArt, now + 1.3, scale: 1.3f);
                    hits.Add(new(now + 0.75, id, fid, pos, 20,
                        HybridAttack(fid, DamageType.Lightning, 0.85, 0.85, 20), gen, FidelitasStrikeArt, 1.2f));
                    return;
                }
            }

            nextSubChaseAt = await StepChaseOrMelee(runner, id, fid, target, now, nextSubChaseAt, hits, meleeScale: 1.1, meleeEffect: 420);
        }

        async Task StepCausticGround(Player runner, SpawnedMonster source, double now)
        {
            if (pools.Count == 0)
            {
                encounter.ResetExposures();
                return;
            }
            var (min, max) = Game.Monsters.BaseDamage(source.Variety!, source.Level) ?? (25, 35);
            double dps = (min + max) * 0.45;
            foreach (var p in runner.Frames.Players())
            {
                if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                    || !ReferenceEquals(p.Instance, runner.Instance))
                    continue;
                if (p.PlayerLife == 0 || p.Paused || Formulas.InGracePeriod(p)) continue;
                var exp = encounter.ExposureFor(p);
                try
                {
                    await ArenaHazards.Ground(p, exp, now, (at, _) =>
                    {
                        for (int i = 0; i < pools.Count; i++)
                            if (Distance(at, pools[i].At) <= pools[i].Radius)
                                return DamagePacket.Of(DamageType.Chaos, dps, dps);
                        return DamagePacket.Empty;
                    }, () => !stopped);
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }

        async Task EnsureDoorsInit(Player runner, bool startLocked)
        {
            foreach (var dp in doorPlacements)
            {
                if (stopped) return;
                bool tracked = false;
                for (int i = 0; i < doors.Count; i++)
                    if (doors[i].X == dp.X && doors[i].Y == dp.Y) { tracked = true; break; }
                if (tracked) continue;
                var viewer = LiveViewer(runner, area);
                if (viewer is null) return;
                if (await CreateOrAdoptGate(viewer, DoorType, dp,
                    startLocked: startLocked, lockedState: 2, unlockedState: 1) is not { } g)
                    continue;
                if (stopped) return;
                bool exists = false;
                for (int i = 0; i < doors.Count; i++)
                    if (doors[i].Id == g.Id || (doors[i].X == g.X && doors[i].Y == g.Y)) { exists = true; break; }
                if (!exists) doors.Add(g);
            }
            if (doors.Count >= doorPlacements.Count)
                doorsInit = true;
        }

        async Task<bool> UnlockDoors(Player runner)
        {
            var viewer = LiveViewer(runner, area);
            if (viewer is null) return false;
            bool ok = true;
            foreach (var g in doors)
                if (!await TrySetGateLocked(viewer, g, false))
                    ok = false;
            return ok;
        }

        async Task Cleanup(Player runner, SpawnedMonster? maligaro)
        {
            cleaned = true;
            vanished = false;
            subBossReady = false;
            pendingVanishTargetId = 0;
            subBossEmergeAt = double.PositiveInfinity;
            maligaroTransition3At = double.PositiveInfinity;
            hideAt = double.PositiveInfinity;
            MarkPhaseCompleted(runner.Instance, PhaseKey, 2);
            doorsUnlocked = await UnlockDoors(runner);
            if (maligaro is not null) SetInvulnerable(runner, maligaroId, maligaro, false, CannotBeDamagedBuff);
            else if (maligaroId != 0 && runner.Area.Monsters.TryGetValue(maligaroId, out var cached)) SetInvulnerable(runner, maligaroId, cached, false, CannotBeDamagedBuff);
            if (fidelitasId != 0 && runner.Area.Monsters.TryGetValue(fidelitasId, out var fid))
            {
                Combat.SetEncounterProximityShield(runner.Area, fid, 0);
                runner.Area.Buffs.Clear(fidelitasId, ProximityShieldAuraBuff, fidelitasId);
            }
            hits.Clear();
            pools.Clear();
            encounter.ResetExposures();
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Maligaro defeated; Sanctum hazards cleared");
        }
    }
}

using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// The Shaper (MonsterVarieties <c>Metadata/Monsters/AtlasBosses/TheShaperBoss</c>, The Shaper's Realm, level 84; and
/// <c>TheShaperBossUberElder</c> in the Uber Elder arena). His own GrantedEffectsKeys are the kit played here: the melee
/// (481), the Celestial Beam (6093, a three-second degen), the accelerating projectiles (6106), the flicker slam (6091),
/// the retreat (6089) and the bullet hell (6111) that every life threshold opens behind his immunity shield.
/// <para>Damage comes from each effect's own stat set at the area's level (<see cref="AtlasBosses.Attack"/> and
/// <see cref="AtlasBosses.DamageOverTime"/>), so the numbers move with the fight's level instead of being written here.
/// The melee keeps the variety's own attack time and reach (1755 ms, 6-12 units); everything else uses the clip's cast
/// time, which is what keeps the fight paced like the original's.</para>
/// </summary>
sealed class ShaperFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    protected override string Name => "[Shaper]";
    // Solo Shaper (5276) uses BuffDefinitions 764 (shaper_immune); Uber Elder Shaper (5281) uses 1028
    // (uber_shaper_immune_buff), whose own .ot plays immune_shield_off.ao on buff loss so the server does not repeat it.
    protected override ushort ImmunityRow => AtlasBosses.IsShaperUberElder(Variety)
        ? AtlasBosses.ShaperImmunityRow
        : AtlasBosses.ShaperSoloImmunityRow;
    protected override string ShieldArt => AtlasBosses.ShaperShieldArt;
    protected override string ShieldOffArt => AtlasBosses.IsShaperUberElder(Variety) ? "" : AtlasBosses.ShaperShieldOffArt;
    protected override bool HoldsIntermissionWithoutWatchers => banished;
    // The arena's entry point is the middle of the platform the fight happens on: where the Shaper blinks back to for an
    // intermission, away from the player's corner.
    // The blink of an intermission goes to the arena's middle marker, not to the layout's spawn (the map entry, 1050
    // cells away from where he actually stands).
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextVolley, nextFlicker, nextBlink, nextPortal, nextBulletHell, nextChase;
    const int ZanaBubbleRadius = 12;
    // A beam's body action, its contact, and its three-second degeneration are distinct clocks.
    double beamContactAt, beamUntil, beamNextTick, beamHalfWidth;
    (int X, int Y) beamStart, beamEnd;
    DamagePacket beamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> beamExposure = [];
    // A threshold's intermission sends solo Shaper's player to the passageway; when they return, the successful
    // banishment ends the transition directly. Only an unavailable banish (or Uber Elder) uses the centre waves.
    bool intermission, banished;
    int intermissionPhase;
    readonly List<Player> banishedPlayers = [];
    int waves;
    double waveAt;
    // Portal Warp (6090): 25 s lifetime; Bullet Hell immunity lasts for its accepted action duration.
    double portalUntil, portalNextSpawnAt, bubbleOffAt, bulletHellShieldUntil;
    (int X, int Y) portalAt;
    (int X, int Y)? previousPortalLanding;
    int activePortals;
    // Relocation is serialized across ticks: end the old action, move, then start the new cast.
    string? relocationSkill;
    int relocationStep, relocationEffect, bulletHellRemaining;
    bool relocationCalibration;
    double relocationAt;
    (int X, int Y) relocationTo;
    // One ordinary-Shaper phase-three clone. Its accepted skill swing and BusyUntil define its retirement point.
    uint phaseThreeCloneId;
    SpawnedMonster? phaseThreeClone;
    int phaseThreeCloneAction;
    double phaseThreeCloneSpawnedAt, phaseThreeCloneActionEndsAt;
    GameArea? phaseThreeCloneArea;
    InstanceWorld? phaseThreeCloneWorld;
    bool phaseThreeCloneAttempted;
    // TheShaper.ot 13-state Transitionable progression and half-health NoHood stance.
    byte transitionState;
    byte transitionTarget;
    double transitionReadyAt;
    double transitionSentAt = double.NegativeInfinity;
    bool banishReturnPending;
    string stance = "Hooded";
    string? lastSkill;
    // Zana arena presence (MapWorldsShapersRealm / MapAtlasShapersRealm / MapWorldsElderArenaUber): protective bubble
    // during Bullet Hell and Shaper fight dialogue.
    uint zanaId, zanaBubbleFx;
    bool zanaSpawned;
    string? consumedTuneTestId;
    (int X, int Y) zanaBubbleAt;
    bool zanaBubbleActive;
    readonly ShaperAnomaly anomalies = new(id, boss);
    bool anomaliesStopped;

    bool AnomalyCurrent() => !anomaliesStopped && CurrentGameWork && !boss.Dead && boss.Life > 0;

    async Task RefreshFightShield(Player player, double now) =>
        await Shield(player, intermission || portalUntil > now || bulletHellShieldUntil > now);

    async Task PublishBanishLife(GameArea arena, uint life)
    {
        bool Current(Player peer) => CurrentGameWork && !boss.Dead && boss.Life > 0 && boss.Life == life
            && !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0 && ReferenceEquals(peer.Area, arena)
            && arena.Monsters.TryGetValue(id, out var current) && ReferenceEquals(current, boss);
        foreach (var peer in Watchers().Where(p => ReferenceEquals(p.Area, arena)))
            await Send(peer, [.. InstanceProtocol.LifeUpdate(id, life, 0)], null, still: () => Current(peer));
    }

    async Task SpawnPhaseThreeClone(Player player, double now)
    {
        if (phaseThreeCloneAttempted || !AtlasBosses.IsShaperSolo(Variety)
            || (Phases?.Completed ?? 0) < 2 || transitionState < 13 || intermission || banished
            || Watchers().Length == 0) return;
        phaseThreeCloneAttempted = true;

        (int Row, string VarietyId, int Effect)[] candidates =
        [
            (5283, "Metadata/Monsters/AtlasBosses/TheShaperBossBeamOnly", 6094),
            (5284, "Metadata/Monsters/AtlasBosses/TheShaperBossProjectilesOnly", 6107),
        ];
        int start = Random.Shared.Next(candidates.Length);
        for (int offset = 0; offset < candidates.Length; offset++)
        {
            var candidate = candidates[(start + offset) % candidates.Length];
            if (Monsters.Find(candidate.VarietyId) is not { Supported: true } cloneVariety
                || cloneVariety.Row != candidate.Row)
                continue;
            int[] ownedEffects = cloneVariety.GrantedEffects?.Where(effect => effect == candidate.Effect).ToArray() ?? [];
            if (ownedEffects.Length != 1) continue;
            var ownedKit = BossKits.KitFromEffects(player, cloneVariety, boss.Level, ownedEffects);
            if (ownedKit.Count != 1 || ownedKit[0].Effect != candidate.Effect) continue;

            double spawnAt = AreaTime(player);
            var shaperAt = boss.Walk.Position(spawnAt);
            double angle = Random.Shared.NextDouble() * Math.Tau;
            int radius = Random.Shared.Next(8, 13);
            var at = player.Layout.Near((shaperAt.X + (int)Math.Round(Math.Cos(angle) * radius),
                shaperAt.Y + (int)Math.Round(Math.Sin(angle) * radius)));
            phaseThreeCloneSpawnedAt = spawnAt;
            uint cloneId = await SpawnMonster(player, cloneVariety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                ownedCurrent: () => CurrentGameWork && !boss.Dead && boss.Life > 0
                    && AtlasBosses.IsShaperSolo(Variety) && (Phases?.Completed ?? 0) >= 2
                    && transitionState >= 13 && !intermission && !banished,
                owned: (createdId, clone) =>
                {
                    clone.Aggro = true;
                    clone.DamageImmune = true;
                    clone.NoRewards = true;
                    clone.ExcludedFromRemaining = true;
                    phaseThreeCloneId = createdId;
                    phaseThreeClone = clone;
                    phaseThreeCloneArea = player.Area;
                    phaseThreeCloneWorld = player.Instance.World;
                },
                ownedKit: ownedKit);
            if (cloneId == 0)
            {
                RetirePhaseThreeCloneImmediately();
                continue;
            }
            phaseThreeCloneId = cloneId;
            if (phaseThreeClone is not { } spawnedClone || spawnedClone.Kit.Count != 1
                || spawnedClone.Kit[0].Effect != candidate.Effect)
            {
                Console.WriteLine($"[gateway] [Shaper] 0x{id:x} retired P3 clone 0x{cloneId:x}: spawned kit did not match its own effect {candidate.Effect}");
                await RetirePhaseThreeClone(player);
                continue;
            }
            Console.WriteLine($"[gateway] [Shaper] 0x{id:x} spawned one P3 clone 0x{cloneId:x} ({candidate.Row}, effect {candidate.Effect}) at ({at.X},{at.Y})");
            return;
        }
        Console.WriteLine($"[gateway] [Shaper] 0x{id:x} could not spawn a P3 clone: no supported 5283/5284 variety with its own skill kit");
    }

    async Task TickPhaseThreeClone(Player player, double now)
    {
        uint cloneId = phaseThreeCloneId;
        var clone = phaseThreeClone;
        var area = phaseThreeCloneArea;
        if (cloneId == 0 || clone is null || area is null) return;
        if (!area.Monsters.TryGetValue(cloneId, out var current) || !ReferenceEquals(current, clone))
        {
            ClearPhaseThreeCloneTracking();
            return;
        }
        if (clone.Dead || clone.Life == 0)
        {
            await RetirePhaseThreeClone(player);
            return;
        }

        bool acceptedSwing = clone.SwingGeneration == clone.ActionGeneration
            && clone.SwingOrderedAt >= phaseThreeCloneSpawnedAt
            && clone.BusyUntil > phaseThreeCloneSpawnedAt;
        if (phaseThreeCloneAction == 0)
        {
            if (!acceptedSwing) return;
            phaseThreeCloneAction = clone.ActionGeneration;
            phaseThreeCloneActionEndsAt = clone.BusyUntil;
        }
        else if (clone.ActionGeneration != phaseThreeCloneAction || clone.SwingGeneration != phaseThreeCloneAction)
        {
            // A walk, interruption or later order superseded the recorded swing. Wait for a new accepted action.
            phaseThreeCloneAction = 0;
            phaseThreeCloneActionEndsAt = 0;
            return;
        }
        else
        {
            phaseThreeCloneActionEndsAt = Math.Max(phaseThreeCloneActionEndsAt, clone.BusyUntil);
        }

        if (clone.ActionGeneration == phaseThreeCloneAction && clone.SwingGeneration == phaseThreeCloneAction
            && now >= clone.BusyUntil && now >= phaseThreeCloneActionEndsAt)
            await RetirePhaseThreeClone(player);
    }

    void ClearPhaseThreeCloneTracking()
    {
        phaseThreeCloneId = 0;
        phaseThreeClone = null;
        phaseThreeCloneArea = null;
        phaseThreeCloneWorld = null;
        phaseThreeCloneSpawnedAt = 0;
        phaseThreeCloneAction = 0;
        phaseThreeCloneActionEndsAt = 0;
    }

    async Task RetirePhaseThreeClone(Player? runner)
    {
        uint cloneId = phaseThreeCloneId;
        var area = phaseThreeCloneArea;
        var world = phaseThreeCloneWorld;
        if (cloneId == 0 || area is null || world is null)
        {
            ClearPhaseThreeCloneTracking();
            return;
        }

        try
        {
            var viewer = runner is not null && ReferenceEquals(runner.Area, area)
                ? runner : Present().FirstOrDefault(peer => ReferenceEquals(peer.Area, area));
            if (viewer is not null) await CampaignBossHelpers.RetireMonsters(viewer, [cloneId]);
            else CampaignBossHelpers.RetireMonsters(area, world, [cloneId]);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] [Shaper] 0x{id:x} clone 0x{cloneId:x} retirement send failed: {ex}");
            CampaignBossHelpers.RetireMonsters(area, world, [cloneId]);
        }
        finally { ClearPhaseThreeCloneTracking(); }
    }

    void RetirePhaseThreeCloneImmediately()
    {
        uint cloneId = phaseThreeCloneId;
        var area = phaseThreeCloneArea;
        var world = phaseThreeCloneWorld;
        ClearPhaseThreeCloneTracking();
        if (cloneId != 0 && area is not null && world is not null)
            CampaignBossHelpers.RetireMonsters(area, world, [cloneId]);
    }

    static bool HasZanaArena(Player player) => player.Layout.Id is "MapWorldsShapersRealm" or "MapAtlasShapersRealm" or "MapWorldsElderArenaUber";

    async Task AdvanceTransitionTo(Player player, byte targetState, double now)
    {
        if (AtlasBosses.IsShaperUberElder(Variety)) return;
        targetState = Math.Clamp(targetState, (byte)1, (byte)13);
        transitionTarget = Math.Max(transitionTarget, targetState);
        if (transitionState >= transitionTarget || now <= transitionSentAt || now < transitionReadyAt) return;
        int trIdx = Variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
        byte next = ++transitionState;
        transitionSentAt = now;
        transitionReadyAt = now + (next switch
        {
            2 => 12.0, // The client timer waits 7 s, then plays the 5 s phase2_dialogue_hood clip; combat waits for both.
            5 => 5.0,  // ShaperHalfHealthA/removehood.
            7 => 5.0,  // ShaperHalfHealthB/phase2_dialogue.
            10 => 4.0, // ShaperQuarterHealthA/phase3_dialogue1.
            12 => 3.0, // ShaperQuarterHealthB/phase3_dialogue2.
            _ => 0.0,
        });
        if (trIdx >= 0)
            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)trIdx, next),
                $"0x02bc [Shaper] 0x{id:x} Transitionable -> {next}");
        // State 5 plays ShaperHalfHealthA + removehood (5000 ms) and switches the body to the NoHood stance (ordinal 1).
        if (next == 5 && stance != "NoHood")
        {
            stance = "NoHood";
            if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = 1 } };
        }
    }

    async Task EnsureZana(Player player)
    {
        if (zanaSpawned || !HasZanaArena(player)) return;
        zanaSpawned = true;
        bool uberElder = player.Layout.Id == "MapWorldsElderArenaUber";
        string varietyId = uberElder ? AtlasBosses.ZanaUberElderVariety : AtlasBosses.ZanaShaperVariety;
        foreach (var (existingId, existing) in player.Area.Monsters)
            if (existing.Variety?.Id is AtlasBosses.ZanaShaperVariety or AtlasBosses.ZanaElderVariety or AtlasBosses.ZanaUberElderVariety && !existing.Dead)
            { zanaId = existingId; return; }
        if (Monsters.Find(varietyId) is not { Supported: true } zanaV || zanaV.Id != varietyId) return;
        var centre = Stage(player);
        var at = player.Layout.Near((centre.X - 12, centre.Y + 8));
        zanaId = await SpawnMonster(player, zanaV, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, scripted: true, owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
    }

    async Task SetZanaBubble(Player player, bool active, double now)
    {
        if (active == zanaBubbleActive) return;
        zanaBubbleActive = active;
        if (active)
        {
            var centre = Stage(player);
            zanaBubbleAt = player.Layout.Near((centre.X, centre.Y + 12));
            if (zanaId != 0 && player.Area.Monsters.TryGetValue(zanaId, out var zana))
            {
                zana.Walk.Teleport(zanaBubbleAt.X, zanaBubbleAt.Y, now);
                await All(InstanceProtocol.Teleport(zanaId, zanaBubbleAt.X, zanaBubbleAt.Y));
            }
            zanaBubbleFx = await Effect(player, zanaBubbleAt, AtlasBosses.ZanaBubbleArt, 30.0, 1.5f);
            await Voice(1899, 323); // "To me, exile! Quickly!"
            await Announce("Zana raises her protective bubble — stand inside to survive the Bullet Hell!");
        }
        else
        {
            await RemoveEffect(zanaBubbleFx);
            zanaBubbleFx = 0;
            foreach (var peer in Present())
            {
                var st = AtlasBosses.EffectsOf(peer);
                if (st.ZanaBubble)
                {
                    st.ZanaBubble = false;
                    peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
            }
        }
    }

    protected override async Task Ticks(Player player, double now)
    {
        banishedPlayers.RemoveAll(ShaperBanish.Returned);
        await EnsureZana(player);
        await SpawnPhaseThreeClone(player, now);
        await TickPhaseThreeClone(player, now);
        var debug = BossSkillTuning.ShaperDebug;
        await AdvanceRelocation(player, now);
        if (bulletHellShieldUntil > 0 && now >= bulletHellShieldUntil) bulletHellShieldUntil = 0;
        await anomalies.Step(player, now, Watchers(), AnomalyCurrent,
            active: !intermission && !banished,
            allowSpawns: player.AiEnabled && !debug.PauseRotation && debug.PinnedSkill is null);
        // TheShaper.ot starts in state 1 (Pre-battle), steps through 2 (ShaperIntro + 7 s timer) into 3 (Fighting / Banishing).
        // Advance the monotonic target by at most one state per server tick; the next phase may raise that target later.
        await AdvanceTransitionTo(player, 3, now);
        if (bubbleOffAt > 0 && now >= bubbleOffAt && !intermission)
        {
            bubbleOffAt = 0;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
        }
        if (zanaBubbleActive)
        {
            foreach (var peer in Watchers())
            {
                bool inside = Distance(peer.Walk.Position(now), zanaBubbleAt) <= ZanaBubbleRadius;
                var st = AtlasBosses.EffectsOf(peer);
                if (inside != st.ZanaBubble)
                {
                    st.ZanaBubble = inside;
                    if (inside) peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ZanaBubbleBuffRow, zanaId, U68: Buff.Seconds(12)));
                    else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
            }
        }
        // Portal Warp (6090): while the 25 s portal stands, spawn one candidate Shaped* minion every 5 s.
        if (activePortals > 0)
        {
            if (now >= portalUntil)
            {
                activePortals = 0;
                portalUntil = 0;
                portalNextSpawnAt = 0;
            }
            else if (now >= portalNextSpawnAt)
            {
                portalNextSpawnAt = now + 5.0;
                string[] pool = AtlasBosses.ShaperPortalMinions;
                if (pool.Length > 0)
                {
                    string chosen = pool[Random.Shared.Next(pool.Length)];
                    if (Monsters.Find(chosen) is { Supported: true } minionV)
                    {
                        var spot = player.Layout.Near(portalAt);
                        await SpawnMonster(player, minionV, boss.Level, MonsterRarity.Normal, spot.X, spot.Y,
                            owned: (_, m) => { m.NoRewards = true; m.ExcludedFromRemaining = true; });
                    }
                }
            }
        }
        await RefreshFightShield(player, now);
        if (!beamDamage.IsZero && beamUntil > 0)
        {
            if (now >= beamUntil)
            {
                beamDamage = DamagePacket.Empty;
                beamContactAt = beamUntil = beamNextTick = 0;
                beamExposure.Clear();
            }
            else if (now >= beamContactAt && now >= beamNextTick)
            {
                beamNextTick = now + 0.5;
                if (!BossSkillTuning.ShaperDebug.PlayerGod)
                    foreach (var peer in Watchers())
                    {
                        if (!beamExposure.TryGetValue(peer, out var exposure)) beamExposure[peer] = exposure = new();
                        await DamageOverTime(peer, exposure, beamDamage, now, InsideBeam);
                    }
            }
        }
        string stageName = banished ? $"banish-{intermissionPhase + 1}"
            : intermission ? $"intermission-{intermissionPhase + 1}"
            : $"phase-{(Phases?.Completed ?? 0) + 1}";
        BossSkillTuning.PublishShaperState(
            stageName,
            Phases?.Completed ?? 0,
            Phases?.NextPercent ?? 0,
            transitionState,
            stance,
            boss.Life,
            boss.MaxLife,
            IsShielding,
            ImmunityRow,
            zanaBubbleActive,
            banished,
            activePortals,
            lastSkill,
            intermission ? $"waves={waves}/3" : "combat");
    }

    // The client's beam pins its aim cell once (ShaperBeam::FUN_141a25890). The lane width remains a tunable server
    // approximation because neither Projectiles.dat nor the skill stats expose a native width.
    bool InsideBeam((int X, int Y) at) => LineDistance(at, beamStart, beamEnd) <= beamHalfWidth;

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0 || transitionState < 3) return;
        // Portal Warp's 2 s cast remains the action clock; its independent 25 s portal_hold pauses this rotation.
        if (portalUntil > now || relocationSkill is not null) return;
        if (bulletHellRemaining > 0)
        {
            bulletHellRemaining--;
            await StartBulletHellAction(player, relocationEffect, relocationCalibration);
            return;
        }
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);
        var test = BossSkillTuning.PendingTest;
        if (test is not null && test.Id != consumedTuneTestId)
        {
            consumedTuneTestId = test.Id;
            if (test.ForceLifePercent is int pct)
            {
                uint targetLife = Math.Max(1u, (uint)((ulong)boss.MaxLife * (uint)pct / 100));
                boss.Life = targetLife;
                await All(InstanceProtocol.LifeUpdate(id, boss.Life, 0));
            }
            if (test.StepTransitionState is int stepState)
                await AdvanceTransitionTo(player, (byte)stepState, now);
            if (test.ForceIntermission is int forcedPhase && Phases is { } gate)
            {
                while (gate.Completed < forcedPhase - 1 && gate.NextPercent > 0)
                {
                    uint thresholdLife = Math.Max(1u, (uint)((ulong)boss.MaxLife * (uint)gate.NextPercent / 100));
                    if (boss.Life > thresholdLife) boss.Life = thresholdLife;
                    if (gate.Begin(boss.Life, boss.MaxLife)) gate.Finish();
                    else break;
                }
                if (gate.NextPercent > 0)
                {
                    uint thresholdLife = Math.Max(1u, (uint)((ulong)boss.MaxLife * (uint)gate.NextPercent / 100));
                    if (boss.Life > thresholdLife) boss.Life = thresholdLife;
                    await All(InstanceProtocol.LifeUpdate(id, boss.Life, 0));
                    if (gate.Begin(boss.Life, boss.MaxLife))
                    {
                        await Intermission(player, now);
                        return;
                    }
                }
            }
            if (test.Skill is { Length: > 0 } requestedSkill)
            {
                Console.WriteLine($"[boss-tuning] Shaper 0x{id:x} consuming one-shot skill {requestedSkill}");
                await ExecuteNamedSkill(player, target, playerAt, now, requestedSkill, calibrationTest: true);
                return;
            }
        }

        var debug = BossSkillTuning.ShaperDebug;
        if (debug.PinnedSkill is { Length: > 0 } pinned)
        {
            await ExecuteNamedSkill(player, target, playerAt, now, pinned, calibrationTest: false);
            return;
        }
        if (debug.PauseRotation) return;

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.4;
            Melee(player);
            return;
        }
        if ((Phases?.Completed ?? 0) >= 1 && now >= nextBulletHell)
        {
            nextBulletHell = now + 45;
            await BulletHellBurst(player, AtlasBosses.BulletHellEffect, now, calibrationTest: false);
            return;
        }
        if (now >= nextPortal)
        {
            nextPortal = now + 75;
            await PortalWarp(player, playerAt, now, calibrationTest: false);
            return;
        }
        if (now >= nextBeam && distance <= Attack(player, AtlasBosses.CelestialBeamEffect).Range)
        {
            nextBeam = now + 15;
            await Beam(target, playerAt, now);
            return;
        }
        // Lower bound meets the melee reach + 1 so there is no 13-14 cell dead zone.
        if (now >= nextFlicker && distance > Variety.AttackRange + 1 && distance < 70)
        {
            nextFlicker = now + 19;
            await FlickerSlam(player, playerAt, now);
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 8;
            Volley(target, playerAt, now);
            return;
        }
        if (distance <= 10 && now >= nextBlink)
        {
            nextBlink = now + 12;
            if (AtlasBosses.IsShaperUberElder(Variety))
                await UberTeleport(player, playerAt, now, calibrationTest: false);
            else
                await Retreat(player, playerAt, now, calibrationTest: false);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    async Task ExecuteNamedSkill(Player player, Player target, (int X, int Y) playerAt, double now, string skill, bool calibrationTest)
    {
        switch (skill)
        {
            case "melee":
                Melee(player, calibrationTest);
                break;
            case "beam":
                await Beam(target, playerAt, now, calibrationTest);
                break;
            case "volley":
                Volley(target, playerAt, now, calibrationTest);
                break;
            case "flickerSlam":
                await FlickerSlam(player, playerAt, now, calibrationTest);
                break;
            case "retreat":
                await Retreat(player, playerAt, now, calibrationTest);
                break;
            case "uberTeleport":
                await UberTeleport(player, playerAt, now, calibrationTest);
                break;
            case "bulletHell":
                await BulletHellBurst(player, AtlasBosses.BulletHellEffect, now, calibrationTest);
                break;
            case "uberBulletHell":
                int uberEffect = AtlasBosses.IsShaperUberElder(Variety)
                    ? AtlasBosses.BulletHellUberElderEffect
                    : (Phases?.Completed ?? 0) switch
                    {
                        0 => AtlasBosses.BulletHellUberPhase1Effect,
                        1 => AtlasBosses.BulletHellUberPhase2Effect,
                        _ => AtlasBosses.BulletHellUberPhase3Effect,
                    };
                await BulletHellBurst(player, uberEffect, now, calibrationTest);
                break;
            case "anomaly":
                lastSkill = "anomaly";
                await anomalies.Spawn(player, now, watchers: Watchers(), current: AnomalyCurrent);
                busyUntil = now + 2.0;
                break;
            case "portal":
                await PortalWarp(player, playerAt, now, calibrationTest);
                break;
            case "banish":
                await CastBanish(player, now, calibrationTest);
                break;
        }
    }

    void Melee(Player player, bool calibrationTest = false)
    {
        lastSkill = "melee";
        var swing = Attack(player, AtlasBosses.ShaperMeleeEffect);
        if (BossSkillTuning.ShaperDebug.PlayerGod) swing = swing with { Damage = DamagePacket.Empty, NoContact = true };
        SwingWith(player, swing, AtlasBosses.ShaperMeleeEffect, traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "melee", AtlasBosses.ShaperMeleeEffect, swing.SkillId, swing.Seconds, 0,
            AtlasBosses.ContactFraction(player, Variety, AtlasBosses.ShaperMeleeEffect), "default-melee", calibrationTest);
    }

    /// <summary>Celestial Beam 6093: the body aims once and the rig's beam_start contact is its last frame (2500 ms);
    /// the granted stat set independently gives the ensuing typed degeneration a 3000 ms lifetime. The skill itself
    /// supplies the beam effect pack, so the server must not spawn a second rig. Only the damage lane is server-owned.</summary>
    async Task Beam(Player player, (int X, int Y) at, double now, bool calibrationTest = false)
    {
        lastSkill = "beam";
        var tune = BossSkillTuning.Beam;
        const double rigSeconds = 2.5;
        double actionSeconds = tune.ActionSeconds ?? AtlasBosses.ClipSeconds(player, Variety, AtlasBosses.CelestialBeamEffect) ?? rigSeconds;
        double contactFraction = AtlasBosses.ContactFraction(player, Variety, AtlasBosses.CelestialBeamEffect) ?? 1.0;
        var origin = boss.Walk.Position(now);
        beamStart = ((int)Math.Round(origin.X + tune.StartOffsetX), (int)Math.Round(origin.Y + tune.StartOffsetY));
        double dx = at.X + tune.EndOffsetX - beamStart.X;
        double dy = at.Y + tune.EndOffsetY - beamStart.Y;
        double angle = Math.Atan2(dy, dx) + tune.AimAngleOffsetDegrees * Math.PI / 180;
        double distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy) + tune.AimDistanceOffsetCells);
        beamEnd = ((int)Math.Round(beamStart.X + Math.Cos(angle) * distance),
            (int)Math.Round(beamStart.Y + Math.Sin(angle) * distance));
        beamHalfWidth = tune.HitWidthCells;
        var damagePerSecond = AtlasBosses.DamageOverTime(player, AtlasBosses.CelestialBeamEffect, boss.Level);
        beamDamage = DamagePacket.Empty;
        int durationMs = Game.SkillsFor(player).EffectStats(AtlasBosses.CelestialBeamEffect, boss.Level)
            .FirstOrDefault(s => s.Item1 == Stat.BaseSkillEffectDuration).Item2;
        if (durationMs <= 0) durationMs = 3000;
        double effectSeconds = tune.EffectSeconds ?? durationMs / 1000d;

        int animationEffect = BossSkillTuning.AnimationEffect(boss, AtlasBosses.CelestialBeamEffect, tune.AnimationEffect);
        var attack = Attack(player, AtlasBosses.CelestialBeamEffect);
        var visual = animationEffect != AtlasBosses.CelestialBeamEffect ? Attack(player, animationEffect) : attack;
        attack = visual with
        {
            Damage = attack.Damage,
            NoContact = true,
            Seconds = actionSeconds,
            AimCell = beamEnd,
        };
        // Update the action clock in the existing skill record before 0x1ab so beam_start is not stretched to the old
        // 1000 ms table CastTime. The 3000 ms base_skill_effect_duration remains in the referenced stat set.
        SwingWith(player, attack, AtlasBosses.CelestialBeamEffect, updateSkillRecord: true, traceTuning: calibrationTest,
            actionStarted: (startedAt, acceptedSeconds, _, _) =>
            {
                beamExposure.Clear();
                beamDamage = damagePerSecond;
                 beamContactAt = startedAt + acceptedSeconds * contactFraction;
                 beamUntil = beamContactAt + effectSeconds;
                 beamNextTick = beamContactAt;
                 // Rotation must stay blocked through the visible/effect lifetime, not only through the 2.5 s body
                 // action. Otherwise Flicker Slam starts at the action's +0.2 s settle point while the beam is still up.
                 busyUntil = Math.Max(busyUntil, beamUntil + 0.2);
             });
        BossSkillTuning.LogShaperAudit(id, "beam", AtlasBosses.CelestialBeamEffect, attack.SkillId,
            actionSeconds, durationMs, contactFraction,
            $"fixedAim=({beamEnd.X},{beamEnd.Y}) laneHalfWidth={beamHalfWidth:0.##} cells; no duplicate server AO", calibrationTest);
    }

    /// <summary>The body action owns the visible spellcast2/orbs. The Gateway creates only hidden authoritative collision
    /// flights, keyed to the accepted action start and each contact's actual model-space launch point. Contact-frame data
    /// comes from monster_contact_clips when available; the three values below are the extracted rig fallback.</summary>
    void Volley(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "volley";
        const double clipSeconds = 2.133;
        const string clipKey = "SpellProjectileCold";
        var baseAttack = Attack(player, AtlasBosses.AcceleratingProjectilesEffect);
        var tuning = BossSkillTuning.ShaperDebug;
        var shot = baseAttack with
        {
            Seconds = clipSeconds,
            Projectile = AtlasBosses.ShaperAcceleratingShot with
            {
                AccelerationCellsPerSecondSquared = tuning.OrbAccelerationCellsPerSecondSquared,
            },
            Effect = AtlasBosses.AcceleratingProjectilesEffect,
            ReleaseEffect = AtlasBosses.AcceleratingProjectilesEffect,
            NoContact = false,
            Damage = tuning.PlayerGod ? DamagePacket.Empty : baseAttack.Damage,
            AimCell = playerAt,
        };
        // ShaperProjectile is an ActionType that creates the visible projectile on the client. Keep the 0x1ab body
        // action's native Effect and duration; server flights are hidden so they own damage, not duplicate visuals.
        var cast = shot with { Projectile = null, ReleaseEffect = null, NoContact = true };
        SwingWith(player, cast, AtlasBosses.AcceleratingProjectilesEffect,
            updateSkillRecord: true,
            traceTuning: calibrationTest,
            actionStarted: (startedAt, acceptedSeconds, sequence, action) =>
            {
                var catalog = SkillsFor(player);
                var clip = catalog.MonsterContact(Variety.Id, clipKey, sequence);
                var contacts = clip?.Contacts;
                IEnumerable<(int Ms, ContactPoint? Point)> points = contacts is { Count: >= 3 }
                    ? contacts
                    : FallbackSpellcast2Contacts.Select(contact => (contact.Ms, (ContactPoint?)contact.Point));
                int lengthMs = clip is { LengthMs: > 0 } ? clip.LengthMs : 2133;
                int effectLevel = catalog.MonsterEffectLevel(AtlasBosses.AcceleratingProjectilesEffect, boss.Level);
                int extraProjectiles = catalog.EffectStats(AtlasBosses.AcceleratingProjectilesEffect, effectLevel)
                    .FirstOrDefault(s => s.Item1 == Stat.NumberOfAdditionalProjectiles).Item2;
                int perContactCount = Math.Max(1, 1 + extraProjectiles);
                int index = 0;
                foreach (var (atMs, contactPoint) in points.Take(3))
                {
                    ContactPoint point = contactPoint ?? FallbackSpellcast2Contacts[index].Point;
                    index++;
                    double fraction = Math.Clamp(atMs / (double)lengthMs, 0, 1);
                    double delay = acceptedSeconds * fraction;
                    var release = new MonsterRelease(clip?.Animation ?? "spellcast2", fraction, point, FacesAway: false);
                    var releaseAttack = shot with
                    {
                        Release = release,
                        Seconds = acceptedSeconds,
                        Projectile = shot.Projectile! with { Count = perContactCount },
                    };
                    foreach (var peer in Watchers())
                    {
                        double peerReleaseAt = peer.Connection.LockstepClient
                            ? LockstepShotAt(startedAt, delay)
                            : startedAt + delay;
                        LaunchMonsterProjectile(peer, id, boss, releaseAttack, releaseAttack.Projectile!, action,
                            orderedAim: playerAt, releaseAt: peerReleaseAt, sequence: sequence, turn: false, hideVisual: true);
                    }
                    double auditReleaseAt = player.Connection.LockstepClient
                        ? LockstepShotAt(startedAt, delay)
                        : startedAt + delay;
                    BossSkillTuning.LogShaperAudit(id, "volley-release", AtlasBosses.AcceleratingProjectilesEffect,
                        shot.SkillId, acceptedSeconds, 0, release.Fraction,
                        $"contactMs={atMs} point=({point.X:0.###},{point.Y:0.###},{point.Z:0.###})" +
                        $" releaseAt={auditReleaseAt:0.000} aim=({playerAt.X},{playerAt.Y})" +
                        $" v0=0.46cells/s accel={tuning.OrbAccelerationCellsPerSecondSquared:0.#}cells/s2 hiddenCollisionFlight=true",
                        calibrationTest);
                }
            });
        BossSkillTuning.LogShaperAudit(id, "volley-action", AtlasBosses.AcceleratingProjectilesEffect,
            cast.SkillId, clipSeconds, 0, 1,
            $"clip={clipKey}; native action owns visuals; server schedules three hidden flights on accepted 0x1ab", calibrationTest);
    }

    static readonly (int Ms, ContactPoint Point)[] FallbackSpellcast2Contacts =
    [
        (433, new(-11.9009f, -89.007f, -153.239f)),
        (966, new(16.165f, -77.2798f, -153.239f)),
        (1533, new(9.89803f, -101.128f, -153.239f)),
    ];

    /// <summary>The flicker slam (6091): the Shaper vanishes (<c>teleportslam_disappear</c> 1000 ms, contact@566),
    /// reappears beside the player (<c>teleportslam_appear</c> 1500 ms, contact@800) and slams the ground. Damage is
    /// scaled by stat set 6099's <c>active_skill_damage_+%_final</c> in <see cref="AtlasBosses.Attack"/>; the 9-cell
    /// radius is a development value (native extent uses a runtime stat-pair matrix and is not-established statically).</summary>
    async Task FlickerSlam(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "flickerSlam";
        var tune = BossSkillTuning.FlickerSlam;
        var pos = boss.Walk.Position(now);
        await Effect(player, pos, AtlasBosses.FlickerSlamDisappearArt, tune.DisappearSeconds);
        var to = tune.LandingDistanceCells is not null || tune.LandingAngleOffsetDegrees is not null
            ? Landing(player, playerAt, tune.LandingDistanceCells ?? 6, tune.LandingAngleOffsetDegrees ?? 0)
            : Landing(player, playerAt);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.FlickerSlamAppearArt, tune.AppearSeconds);
        var slam = Attack(player, AtlasBosses.FlickerSlamEffect);
        int animationEffect = BossSkillTuning.AnimationEffect(boss, AtlasBosses.FlickerSlamEffect, tune.AnimationEffect);
        var slamVisual = animationEffect != AtlasBosses.FlickerSlamEffect ? Attack(player, animationEffect) : slam;
        double contactFraction = tune.ContactFraction ?? (800.0 / 1500.0);
        slam = slamVisual with
        {
            Damage = BossSkillTuning.ShaperDebug.PlayerGod ? DamagePacket.Empty : slam.Damage,
            NoContact = BossSkillTuning.ShaperDebug.PlayerGod,
            Seconds = tune.ActionSeconds ?? 1.5,
            Release = new MonsterRelease("ShaperFlickerSlam", contactFraction, null, false),
            AimCell = player.Layout.Near(((int)Math.Round(to.X + tune.ImpactOffsetX), (int)Math.Round(to.Y + tune.ImpactOffsetY))),
        };
        var impact = slam.AimCell!.Value;
        await Effect(player, impact, AtlasBosses.FlickerSlamArt, tune.ImpactEffectSeconds);
        SwingWith(player, slam, AtlasBosses.FlickerSlamEffect,
            area: true, radius: tune.ImpactRadius, updateSkillRecord: true,
            traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "flickerSlam", AtlasBosses.FlickerSlamEffect, slam.SkillId, slam.Seconds, 0,
            contactFraction, $"radius={tune.ImpactRadius:0.#} cell=({impact.X},{impact.Y})", calibrationTest);
    }

    /// <summary>The retreat (6089): a short blink away from a player who got too close, the clip played at both ends.</summary>
    async Task Retreat(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "retreat";
        var pos = boss.Walk.Position(now);
        double angle = Math.Atan2(pos.Y - playerAt.Y, pos.X - playerAt.X);
        var to = player.Layout.Near((pos.X + (int)(Math.Cos(angle) * 18), pos.Y + (int)(Math.Sin(angle) * 18)));
        await Effect(player, pos, AtlasBosses.ShaperTeleportArt, 1.2);
        var retreat = Attack(player, AtlasBosses.RetreatEffect) with { NoContact = true };
        SwingWith(player, retreat, AtlasBosses.RetreatEffect, traceTuning: calibrationTest);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.ShaperTeleportArt, 1.2);
        BossSkillTuning.LogShaperAudit(id, "retreat", AtlasBosses.RetreatEffect, retreat.SkillId, retreat.Seconds, 0,
            566.0 / 1166.0, $"to=({to.X},{to.Y})", calibrationTest);
    }

    /// <summary>Uber Elder Shaper's teleport (6802 <c>TeleportShaperUber</c>, 1170 ms): replaces 6089 Retreat on variety 5281.</summary>
    async Task UberTeleport(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "uberTeleport";
        var pos = boss.Walk.Position(now);
        double angle = Math.Atan2(pos.Y - playerAt.Y, pos.X - playerAt.X);
        var to = player.Layout.Near((pos.X + (int)(Math.Cos(angle) * 18), pos.Y + (int)(Math.Sin(angle) * 18)));
        await Effect(player, pos, AtlasBosses.ShaperTeleportArt, 1.2);
        int effect = AtlasBosses.IsShaperUberElder(Variety) ? AtlasBosses.TeleportShaperUberEffect : AtlasBosses.RetreatEffect;
        var tp = Attack(player, effect) with { NoContact = true };
        SwingWith(player, tp, effect, traceTuning: calibrationTest);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.ShaperTeleportArt, 1.2);
        BossSkillTuning.LogShaperAudit(id, "uberTeleport", effect, tp.SkillId, tp.Seconds, 0,
            566.0 / 1166.0, $"to=({to.X},{to.Y})", calibrationTest);
    }

    /// <summary>Monster Portal (6090 <c>AtlasBossPortalWarp</c>): <c>CastTime</c> 2000 ms, <c>base_skill_effect_duration</c>
    /// 25,000 ms, <c>portal_open</c> (1500 ms, contact@833) into <c>portal_hold</c> (533 ms loop). Spawns a server-side
    /// portal visual and feeds the 25 s add timer in <see cref="Ticks"/>.</summary>
    async Task BeginRelocation(Player player, string skill, (int X, int Y) to, double now,
        int effect, bool calibration)
    {
        ExecutorFor(player.Area).CancelOwned(boss);
        boss.ActionGeneration++;
        await All(InstanceProtocol.ActionEnded(id));
        await Effect(player, boss.Walk.Position(now), AtlasBosses.ShaperTeleportArt, 1.2);
        relocationSkill = skill;
        relocationTo = to;
        relocationEffect = effect;
        relocationCalibration = calibration;
        relocationStep = 0;
        relocationAt = now + 0.2;
        busyUntil = Math.Max(busyUntil, now + 1);
    }

    async Task AdvanceRelocation(Player player, double now)
    {
        if (relocationSkill is null || now < relocationAt) return;
        if (banished || banishReturnPending || Watchers().Length == 0)
        {
            relocationSkill = null;
            bulletHellRemaining = 0;
            return;
        }
        if (relocationStep == 0)
        {
            await Teleport(player, relocationTo, now);
            await Effect(player, relocationTo, AtlasBosses.ShaperTeleportArt, 1.2);
            relocationStep = 1;
            relocationAt = now + 0.2;
            return;
        }
        string skill = relocationSkill;
        relocationSkill = null;
        // Reinforce the settled cell before the new action snapshot; never move a running nova.
        await All(InstanceProtocol.MoveTo(id, relocationTo.X, relocationTo.Y, 0.1f, InstanceProtocol.FollowTerrain));
        if (skill == "portal") await OpenMonsterPortal(player, now, relocationCalibration);
        else await CastBulletHellAction(player, relocationEffect, relocationCalibration, skill);
    }

    async Task PortalWarp(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        var from = boss.Walk.Position(now);
        if (PortalLanding(player, from, playerAt, previousPortalLanding) is not { } placement) return;
        var (landing, gate) = placement;
        previousPortalLanding = landing;
        lastSkill = "portal";
        portalAt = gate;
        // Immunity starts before the blink, and is extended from the accepted portal cast below.
        portalUntil = now + 26;
        await RefreshFightShield(player, now);
        await BeginRelocation(player, "portal", landing, now, AtlasBosses.PortalWarpEffect, calibrationTest);
    }

    async Task OpenMonsterPortal(Player player, double now, bool calibrationTest)
    {
        var landing = boss.Walk.Position(now);
        double portalStarted = AreaTime(player);
        portalUntil = portalStarted + 25.0;
        portalNextSpawnAt = portalStarted + 2.0;
        activePortals = 1;
        await RefreshFightShield(player, portalStarted);
        var portalCast = Attack(player, AtlasBosses.PortalWarpEffect) with { NoContact = true, Seconds = 2.0 };
        SwingWith(player, portalCast, AtlasBosses.PortalWarpEffect, traceTuning: calibrationTest,
            actionStarted: (startedAt, _, _, _) =>
            {
                portalUntil = startedAt + 25.0;
                portalNextSpawnAt = startedAt + 2.0;
            });
        await Effect(player, portalAt, AtlasBosses.ShaperPortalArt, 25.0, 1.4f);
        BossSkillTuning.LogShaperAudit(id, "portal", AtlasBosses.PortalWarpEffect, portalCast.SkillId, portalCast.Seconds,
            25000, 833.0 / 1500.0, $"portalAt=({portalAt.X},{portalAt.Y}) shaperAt=({landing.X},{landing.Y})", calibrationTest);
    }

    // Near starts six cells away even on open ground. Prefer the exact cell and bound any fallback snap.
    static (int X, int Y)? WalkableNear(Player player, int x, int y, int clearance = 0)
    {
        if (player.Layout.WalkableFor(x, y, clearance)) return (x, y);
        var at = player.Layout.Near((x, y));
        if (Distance(at, (x, y)) > 3 || !player.Layout.WalkableFor(at.X, at.Y, clearance)) return null;
        return at;
    }

    // The encounter opens the monster gate at the arena side, not beyond the player's current cell.
    // Trace continuous walkable rays from the fixed centre and stop at the first boundary, so a nearby
    // disconnected platform can never become the landing. The eight-cell inset and ten-cell gate gap
    // are development geometry until an authored portal marker is available.
    ((int X, int Y) Landing, (int X, int Y) Gate)? PortalLanding(
        Player player, (int X, int Y) bossAt, (int X, int Y) playerAt, (int X, int Y)? previousLanding)
    {
        var centre = Stage(player);
        int start = Random.Shared.Next(16);
        for (int attempt = 0; attempt < 16; attempt++)
        {
            double angle = Math.Tau * ((start + attempt) % 16) / 16;
            double dx = Math.Cos(angle), dy = Math.Sin(angle);
            int edge = 0;
            for (int radius = 1; radius <= 80; radius++)
            {
                int x = centre.X + (int)Math.Round(dx * radius);
                int y = centre.Y + (int)Math.Round(dy * radius);
                if (!player.Layout.WalkableFor(x, y, 0)) break;
                edge = radius;
            }
            int landingRadius = edge - 8;
            if (landingRadius < 28) continue;
            var landing = WalkableNear(player, centre.X + (int)Math.Round(dx * landingRadius),
                centre.Y + (int)Math.Round(dy * landingRadius));
            var gate = WalkableNear(player, centre.X + (int)Math.Round(dx * (landingRadius - 10)),
                centre.Y + (int)Math.Round(dy * (landingRadius - 10)));
            if (landing is not { } at || gate is not { } portal) continue;
            if (Distance(at, portal) < 8) continue;
            if (previousLanding is { } previous && Distance(at, previous) < 12 && attempt < 15) continue;
            return (at, portal);
        }
        return null;
    }

    const double BulletHellContactFraction = 2866.0 / 3000.0;

    async Task StartBulletHellAction(Player player, int effect, bool calibrationTest, string skillName = "bulletHell")
    {
        lastSkill = skillName;
        // AtlasBulletHell has projectiles_nova and a final virtual projectile count of 12, but no spiral/barrage
        // stats. The native action therefore creates one simultaneous visible nova at the stretched start-clip contact;
        // it does not run a 366 ms CastFast loop or an invented 83 ms server timer.
        //
        // The retail Shaper is not in one fixed place when he fires: he blinks to a new cell and the ring leaves from
        // there. The client only moves an actor between actions — a teleport packet sent while the 5 s BarrageStart
        // action is running is ignored and the visible nova stops (measured live), and the action's aim cell does not
        // move him at all (a 19-cell aim moved nothing on screen) — so the blink has to happen before the action. The
        // blink distance is a development value (<see cref="BossSkillTuning.ShaperDebugControls.BulletHellMoveCells"/>):
        // no client table and no native field carries it.
        var from = boss.Walk.Position(AreaTime(player));
        var to = BarrageMoveCell(player, from);
        bulletHellShieldUntil = Math.Max(bulletHellShieldUntil, AreaTime(player) + 7);
        await RefreshFightShield(player, AreaTime(player));
        await BeginRelocation(player, skillName, to, AreaTime(player), effect, calibrationTest);
        BossSkillTuning.LogShaperAudit(id, skillName + "-blink", effect, 0, 0, 0, 0,
            $"blink from ({from.X},{from.Y}) to ({to.X},{to.Y})", calibrationTest);
    }

    async Task CastBulletHellAction(Player player, int effect, bool calibrationTest, string skillName)
    {
        var to = boss.Walk.Position(AreaTime(player));
        var ring = Attack(player, effect);
        if (BossSkillTuning.ShaperDebug.PlayerGod) ring = ring with { Damage = DamagePacket.Empty };
        var cast = ring with { Projectile = null, ReleaseEffect = null, NoContact = true };
        double shieldStarted = AreaTime(player);
        bulletHellShieldUntil = Math.Max(bulletHellShieldUntil, shieldStarted + ring.Seconds);
        await RefreshFightShield(player, shieldStarted);
        SwingWith(player, cast, effect, updateSkillRecord: true, traceTuning: calibrationTest,
            actionStarted: (startedAt, acceptedSeconds, sequence, action) =>
            {
                bulletHellShieldUntil = startedAt + acceptedSeconds + (bulletHellRemaining > 0 ? 1 : 0);
                busyUntil = startedAt + acceptedSeconds + 0.2;
                if (intermission) waveAt = busyUntil;
                if (bulletHellRemaining == 0 && !intermission) bubbleOffAt = startedAt + acceptedSeconds + 1.5;
                double delay = acceptedSeconds * BulletHellContactFraction;
                var release = ring with
                {
                    Seconds = acceptedSeconds,
                    Release = new MonsterRelease("bullethell_start", BulletHellContactFraction, null, FacesAway: false),
                };
                foreach (var peer in Watchers())
                {
                    double releaseAt = peer.Connection.LockstepClient
                        ? LockstepShotAt(startedAt, delay)
                        : startedAt + delay;
                    LaunchMonsterProjectile(peer, id, boss, release, release.Projectile!, action,
                        orderedAim: null, releaseAt: releaseAt, sequence: sequence, turn: false, hideVisual: true);
                }
                BossSkillTuning.LogShaperAudit(id, $"{skillName}-release", effect, ring.SkillId,
                    acceptedSeconds, 0, BulletHellContactFraction,
                    $"count={release.Projectile?.Count ?? 0} releaseAt={startedAt + delay:0.000} shaperAt=({to.X},{to.Y}) nativeVisual=true hiddenCollisionFlight=true",
                    calibrationTest);
            });
        BossSkillTuning.LogShaperAudit(id, skillName, effect, cast.SkillId, ring.Seconds, 0,
            BulletHellContactFraction,
            $"native 5s BarrageStart; one simultaneous nova at ({to.X},{to.Y}); remaining={bulletHellRemaining}",
            calibrationTest);
    }

    /// <summary>Where the Shaper blinks before a barrage: choose a walkable cell in the configured ring around the
    /// nearest watcher, sufficiently far from both the watcher and the Shaper's previous cell. The radial band
    /// [reach, 1.5 × reach] is a development value; Bilibili footage confirms the Bullet Hell / Zana bubble pairing,
    /// not its native landing geometry.</summary>
    (int X, int Y) BarrageMoveCell(Player player, (int X, int Y) from)
    {
        int configuredReach = BossSkillTuning.ShaperDebug.BulletHellMoveCells;
        if (configuredReach <= 0) return from;
        int reach = Math.Clamp(configuredReach, 10, 40);
        double now = AreaTime(player);
        var target = Watchers()
            .MinBy(peer => Distance(from, peer.Walk.Position(now)));
        if (target is null) return from;

        // BulletHellMoveCells is documented as a distance from the player. The old implementation sampled around
        // Stage(player) instead, so players who were off-centre could get a blink beside them or at an unrelated
        // part of the arena. Enumerate the ring and retain valid cells before choosing one; if the geometry still
        // leaves no candidate, the fallback is logged rather than silently returning the Shaper's old cell.
        var centre = target.Walk.Position(now);
        int minTravel = reach;
        int maxRadius = reach + Math.Max(1, reach / 2);
        int firstDirection = Random.Shared.Next(16);

        HashSet<(int X, int Y)> FindCandidates(double bubbleKeepout, int travelDistance)
        {
            var found = new HashSet<(int X, int Y)>();
            for (int radius = reach; radius <= maxRadius; radius++)
            {
                for (int direction = 0; direction < 16; direction++)
                {
                    double angle = Math.Tau * ((firstDirection + direction) % 16) / 16;
                    int x = centre.X + (int)Math.Round(Math.Cos(angle) * radius);
                    int y = centre.Y + (int)Math.Round(Math.Sin(angle) * radius);
                    if (WalkableNear(player, x, y, clearance: 1) is not { } cell
                        || Distance(cell, centre) < reach
                        || Distance(cell, centre) > maxRadius + 3
                        || Distance(cell, from) < travelDistance
                        || (zanaBubbleActive && Distance(cell, zanaBubbleAt) <= bubbleKeepout))
                        continue;
                    found.Add(cell);
                }
            }
            return found;
        }

        bool relaxedBubble = false;
        bool relaxedTravel = false;
        var candidates = FindCandidates(bubbleKeepout: ZanaBubbleRadius + 1, travelDistance: minTravel);
        if (candidates.Count == 0 && zanaBubbleActive)
        {
            // Relax only the safety margin: never place the nova centre inside the actual 12-cell immunity zone.
            candidates = FindCandidates(bubbleKeepout: ZanaBubbleRadius, travelDistance: minTravel);
            relaxedBubble = candidates.Count > 0;
        }
        if (candidates.Count == 0 && minTravel > 10)
        {
            candidates = FindCandidates(bubbleKeepout: ZanaBubbleRadius, travelDistance: 10);
            relaxedTravel = candidates.Count > 0;
        }
        if (candidates.Count == 0)
        {
            Console.WriteLine($"[gateway] [Shaper] 0x{id:x} has no safe Bullet Hell landing around watcher ({centre.X},{centre.Y}); staying at ({from.X},{from.Y})");
            return from;
        }
        if (relaxedBubble || relaxedTravel)
            Console.WriteLine($"[gateway] [Shaper] 0x{id:x} relaxed Bullet Hell landing constraints: bubble={relaxedBubble}, travel={relaxedTravel}");
        return candidates.ElementAt(Random.Shared.Next(candidates.Count));
    }

    /// <summary>Runs the native ShaperBulletHell action. Its BarrageStart clip is stretched to the skill's 5 s duration;
    /// contact is 2866/3000 of that duration, and the client owns the visible nova. Server flights are hidden and exist
    /// only for authoritative damage.</summary>
    async Task BulletHellBurst(Player player, int effect, double now, bool calibrationTest = false)
    {
        if (HasZanaArena(player))
        {
            await SetZanaBubble(player, true, now);
            bubbleOffAt = 0;
        }
        // The table describes one nova; the encounter repeats it from new positions. Three rounds are a
        // development cadence, separate from the native per-action projectile count and contact clock.
        bulletHellRemaining = 2;
        await StartBulletHellAction(player, effect, calibrationTest,
            effect == AtlasBosses.BulletHellEffect ? "bulletHell" : "uberBulletHell");
    }

    async Task CastBanish(Player player, double now, bool calibrationTest = false)
    {
        lastSkill = "banish";
        await anomalies.Clear(player);
        var banishCast = Attack(player, AtlasBosses.BanishPlayerEffect) with { NoContact = true, Seconds = 1.333 };
        SwingWith(player, banishCast, AtlasBosses.BanishPlayerEffect, traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "banish", AtlasBosses.BanishPlayerEffect, banishCast.SkillId, banishCast.Seconds,
            0, 533.0 / 1333.0, "one-shot-banish", calibrationTest);
        var arena = player.Area;
        int phase = Math.Clamp(Phases?.Completed ?? 0, 0, 1);
        foreach (var peer in Watchers())
            await ShaperBanish.Send(peer, now, boss.Level, phase, boss, life => PublishBanishLife(arena, life));
    }

    // Keep the existing landing recipe when no tuning override is set.
    (int X, int Y) Landing(Player player, (int X, int Y) playerAt)
    {
        for (int radius = 4; radius <= 10; radius += 2)
            for (int step = 0; step < 8; step++)
            {
                double angle = Math.Tau * step / 8;
                int x = playerAt.X + (int)Math.Round(Math.Cos(angle) * radius);
                int y = playerAt.Y + (int)Math.Round(Math.Sin(angle) * radius);
                if (player.Layout.WalkableFor(x, y, 0)) return (x, y);
            }
        return player.Layout.Near((playerAt.X, playerAt.Y));
    }

    (int X, int Y) Landing(Player player, (int X, int Y) playerAt, double distanceCells, double angleOffsetDegrees)
    {
        double now = AreaTime(player);
        var origin = boss.Walk.Position(now);
        double angle = Math.Atan2(origin.Y - playerAt.Y, origin.X - playerAt.X) + angleOffsetDegrees * Math.PI / 180;
        int preferredX = playerAt.X + (int)Math.Round(Math.Cos(angle) * distanceCells);
        int preferredY = playerAt.Y + (int)Math.Round(Math.Sin(angle) * distanceCells);
        var nearPreferred = player.Layout.Near((preferredX, preferredY));
        if (player.Layout.WalkableFor(nearPreferred.X, nearPreferred.Y, 0)) return nearPreferred;
        for (int radius = Math.Max(2, (int)Math.Round(distanceCells) - 2); radius <= distanceCells + 4; radius += 2)
            for (int step = 0; step < 8; step++)
            {
                double candidate = angle + Math.Tau * step / 8;
                int x = playerAt.X + (int)Math.Round(Math.Cos(candidate) * radius);
                int y = playerAt.Y + (int)Math.Round(Math.Sin(candidate) * radius);
                if (player.Layout.WalkableFor(x, y, 0)) return (x, y);
            }
        return player.Layout.Near((playerAt.X, playerAt.Y));
    }

    async Task StartBulletHellWaves(Player player, double now)
    {
        waves = 0;
        await Effect(player, Stage(player), AtlasBosses.BulletHellCastArt, 2.4, 1.8f);
        if (HasZanaArena(player)) await SetZanaBubble(player, true, now);
        waveAt = now + 1;
        busyUntil = now + 1;
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            relocationSkill = null;
            bulletHellRemaining = 0;
            bulletHellShieldUntil = 0;
            await anomalies.Clear(player);
            intermission = true;
            intermissionPhase = Phases?.Completed ?? 0;
            waves = 0;
            await RefreshFightShield(player, now);
            await Teleport(player, Stage(player), now);
            // Solo Shaper (5276) dispatches by Phases.Completed (0 -> 50% banish, 1 -> 25% banish).
            // When no passageway can run (or in Uber Elder arena 5281), centre Bullet Hell is the fallback.
            if (AtlasBosses.IsShaperSolo(Variety))
            {
                await AdvanceTransitionTo(player, intermissionPhase == 0 ? (byte)4 : (byte)9, now);
                var banishCast = Attack(player, AtlasBosses.BanishPlayerEffect) with { NoContact = true, Seconds = 1.333 };
                SwingWith(player, banishCast, AtlasBosses.BanishPlayerEffect);
                lastSkill = "banish";
                BossSkillTuning.LogShaperAudit(id, "banish", AtlasBosses.BanishPlayerEffect, banishCast.SkillId,
                    banishCast.Seconds, 0, 533.0 / 1333.0, $"phase={intermissionPhase + 1}");
                var arena = player.Area;
                banishedPlayers.Clear();
                foreach (var peer in Watchers())
                    if (await ShaperBanish.Send(peer, now, boss.Level, intermissionPhase, boss,
                        life => PublishBanishLife(arena, life)))
                        banishedPlayers.Add(peer);
                if (banishedPlayers.Count > 0)
                {
                    banished = true;
                    busyUntil = now + 1.4;
                    return;
                }
            }
            await StartBulletHellWaves(player, now);
            return;
        }
        if (banished)
        {
            // ShaperBanish owns the passage trip tick, its shared one-second heal and the defeated-boss latch.
            if (banishedPlayers.Count > 0) return;
            banished = false;
            banishedPlayers.Clear();
            banishReturnPending = true;
        }
        if (banishReturnPending)
        {
            byte returnState = intermissionPhase == 0 ? (byte)8 : (byte)13;
            await AdvanceTransitionTo(player, returnState, now);
            if (transitionState < returnState) return;
            banishReturnPending = false;
            intermission = false;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
            await RefreshFightShield(player, now);
            EndIntermission();
            nextVolley = now + 2;
            nextBulletHell = now + 25;
            busyUntil = now + 1;
            return;
        }
        if (now < waveAt) return;
        if (waves == 3)
        {
            intermission = false;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
            await RefreshFightShield(player, now);
            if (AtlasBosses.IsShaperSolo(Variety))
                await AdvanceTransitionTo(player, intermissionPhase == 0 ? (byte)8 : (byte)13, now);
            EndIntermission();
            nextVolley = now + 2;
            nextBulletHell = now + 25;
            busyUntil = now + 1;
            return;
        }
        waves++;
        await StartBulletHellAction(player, AtlasBosses.BulletHellEffect, calibrationTest: false);
        double duration = Attack(player, AtlasBosses.BulletHellEffect).Seconds;
        waveAt = Math.Max(now + duration + 0.2, busyUntil);
        busyUntil = waveAt;
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        relocationSkill = null;
        bulletHellRemaining = 0;
        intermission = false;
        banished = false;
        banishedPlayers.Clear();
        banishReturnPending = false;
        waves = 0;
        if (AtlasBosses.IsShaperSolo(Variety))
            transitionTarget = Math.Max(transitionTarget, intermissionPhase == 0 ? (byte)8 : (byte)13);
        if (zanaBubbleActive) await SetZanaBubble(player, false, AreaTime(player));
    }

    protected override void OnStop()
    {
        relocationSkill = null;
        bulletHellRemaining = 0;
        anomaliesStopped = true;
        anomalies.Stop();
        RetirePhaseThreeCloneImmediately();
    }

    protected override async Task OnCleanup(Player player)
    {
        relocationSkill = null;
        bulletHellRemaining = 0;
        anomaliesStopped = true;
        await RetirePhaseThreeClone(player);
        await anomalies.Clear(player);
        double now = AreaTime(player);
        if (zanaBubbleActive) await SetZanaBubble(player, false, now);
        if (boss.Dead || boss.Life == 0)
        {
            var corpseAt = boss.Walk.Position(now);
            if (AtlasBosses.IsShaperUberElder(Variety))
            {
                // The Uber Elder ACT already owns death_uber and its deathUber.ao. Its Zana type has no solo enable state.
                Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] 0x{id:x} keeps native Uber Elder death_uber");
            }
            else if (zanaId != 0 && HasZanaArena(player)
                && player.Area.Monsters.TryGetValue(zanaId, out var zana)
                && zana.Variety?.Id == AtlasBosses.ZanaShaperVariety)
            {
                // ShaperDefeat is a native LimitedLifespan object. EffectObject writes its Positioned/Animated data;
                // BaseEvents and LimitedLifespan read no payload. The client plays death_ambushed and enables Zana on end.
                uint deathEffect = player.NextObjectId++;
                var deathObject = new EffectObject(corpseAt.X, corpseAt.Y,
                    "Metadata/Monsters/AtlasBosses/TheShaper/TheShaperDeathEffect.ao") { Awake = true };
                await All(InstanceEntities.CreateObject(deathEffect,
                    InstanceEntities.ObjectTypeHash(AtlasBosses.ShaperDeathEffectType), deathObject.Blob()));
                Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] 0x{id:x} spawned solo death performance ({AtlasBosses.ShaperDeathEffectType}) at ({corpseAt.X}, {corpseAt.Y})");
            }
            else
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] 0x{id:x} skipped solo death performance: no compatible Zana in the arena");
            }
        }
        if (zanaId != 0 && HasZanaArena(player)) await Voice(671, 323); // "I'm so sorry father..."
    }
}

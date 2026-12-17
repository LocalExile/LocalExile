using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Game;
using static Program;

public static partial class DominusEncounter
{
    sealed partial class Fight
    {
        // Exact DominusGrab client telegraph duration (3.29.3c 0x141446fe0: 0x3f947ae1 = 1.16 s, radius = 15 cells).
        const double GrabTelegraphSeconds = 1.16;
        const double GrabRadius = 15.0;
        const double GrabMinRange = 28.0;

        // Exact DominusLightningSlam radius (3.29.3c 0x141ccbea0: floor(area_pct * 25 / 100) = 25 cells, wave contact 1666 ms).
        const double SlamBaseRadius = 25.0;
        const double SlamBaseContact = 1666.0 / 2500.0;

        // Exact DominusDemonCleave radius (3.29.3c: floor(area_pct * 35 / 100) = 35 cells, contact 958 / 2416 ms).
        const double CleaveBaseRadius = 35.0;
        const double CleaveContactFraction = 958.0 / 2416.0;

        // Exact Dominusdemon projectile contacts (client.db monster_contact_clips: 541, 958, 1499, 1874, 2416 of 2916 ms).
        static readonly double[] BloodBallContactFractions =
            [541d / 2916, 958d / 2916, 1499d / 2916, 1874d / 2916, 2416d / 2916];

        // Exact Pope channel contacts (client.db monster_contact_clips: 866 ms + 166 ms cadence across 3000 ms).
        const double SoulsFirstContactSeconds = 0.866;
        const double SoulsCadenceSeconds = 0.166;
        const int SoulsBoltCount = 12;

        // Exact DominusDash range (3.29.3c 0x141cca2e0: 60 cells) and DemonCharge speed bonus (+200%).
        const int DominusDashMaxRange = 60;
        const int DemonChargeSpeedPct = 200;
        const int DemonChargeMaxDistance = 58;
        const int LoopAddMeleeSkill = 407;
        const double SuicideDetonateReach = 14.0;
        const double SuicideExplosionRadius = 21.0;

        sealed record PendingGrab(double At, uint BossId, SpawnedMonster Boss, (int X, int Y) Spot, int Generation);
        PendingGrab? pendingGrab;

        sealed record ActiveCharge(uint BossId, SpawnedMonster Boss, int Generation, ushort Sequence,
            (int X, int Y) From, double ArrivesAt, double WalkSpeed, int BaseMovePct, MonsterAttack HitAttack);
        ActiveCharge? activeCharge;

        int p1MoveIndex, p2MoveIndex;

        static readonly int[] P1Rotation = [LightningSlamSkill, LightningSoulsSkill, DominusDashSkill, DominusMarkSkill];
        static readonly int[] P2Rotation = [DemonCleaveSkill, DemonChargeSkill, DemonProjectileSkill, DemonMeleeSkill];

        void CancelPendingAttacks()
        {
            foreach (var session in flights)
                if (session.Active)
                    session.Runtime.Discard(use => use.Payload is HostileProjectileOffense shot
                        && (shot.MonsterId == p1BossId || shot.MonsterId == p2BossId));
            flights.Clear();
            impacts.Clear();
            pendingGrab = null;
            if (activeCharge is { } ch)
            {
                activeCharge = null;
                ch.Boss.Walk.ChargesThrough = false;
                if (ch.WalkSpeed > 0) ch.Boss.Walk.SetSpeed(ch.WalkSpeed, area.Time);
                if (Alive(ch.Boss))
                    area.Stats.Set(ch.BossId, Stat.MovementVelocityPlusPct, ch.BaseMovePct);
            }
        }

        // ---- Phase 1: Balcony staging (States 1 -> 2 -> 3 -> 4 -> 6) & native combat ----

        async Task StepPhase1(Player runner, uint bossId, SpawnedMonster boss,
            bool wave1Alive, bool wave2Alive, bool wave1Engaged, double now)
        {
            p1BossId = bossId;
            p1BossRef = boss;
            boss.NoRewards = true;

            // Step 1: OnFirstLethal triggered -> execute native DominusDeathTeleport + State 6 -> commit death at center.
            if (p1DeathPending || p1DeathTeleportStarted)
            {
                await StepPopeDeathTeleport(runner, bossId, boss, now);
                return;
            }

            // Step 2: Balcony staging before Wave 2 is cleared.
            if (!p1CombatActive)
            {
                await StepPopeBalcony(runner, bossId, boss, wave1Alive, wave2Alive, wave1Engaged, now);
                return;
            }

            // Step 3: Active P1 combat — resolve impacts, beams, marked suicide adds, and native skill rotation.
            await ResolveHits(runner, impacts, effects, now, () => !stopped && !p1Cleaned && Alive(boss));
            await StepChillingBond(runner, bossId, boss, now);
            await StepMarkedAdds(runner, bossId, boss, now);

            var pos = boss.Walk.Position(now);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 240, awakeId: bossId);
            if (target is null) return;

            boss.Aggro = true;
            boss.Target = target;

            if (now >= nextP1AddAt)
                await TrySpawnP1LoopAdd(runner, bossId, boss, pos, now);

            if (!CanAct(boss, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // Chilling Bond (variants 1..4) on its own cadence when no totems are active.
            if (totems.Count == 0 && now >= cooldowns.GetValueOrDefault(FirstChillingBond))
            {
                await CastChillingBond(runner, bossId, boss, aim, now);
                return;
            }

            // Pick next ready P1 native skill.
            int chosen = 0;
            for (int i = 0; i < P1Rotation.Length && chosen == 0; i++)
            {
                int candidate = P1Rotation[p1MoveIndex];
                p1MoveIndex = (p1MoveIndex + 1) % P1Rotation.Length;
                if (now < cooldowns.GetValueOrDefault(candidate)) continue;
                if (candidate == LightningSlamSkill && dist > 26) continue;
                if (candidate == DominusDashSkill && (dist < 18 || dist > DominusDashMaxRange || boss.Walk.MovementBlocked(now))) continue;
                if (candidate == DominusMarkSkill && !HasLivingAdd(p1Adds)) continue;
                chosen = candidate;
            }

            // Cooldown-respecting basic melee fallback. The plain attack slot (effect 406, bound as 0x4009 on P1)
            // has no native cooldown; BusyUntil and its short swing cooldown keep it cadence-bound without bypassing
            // the rotation cooldowns above.
            if (chosen == 0 && dist <= 14 && now >= cooldowns.GetValueOrDefault(DemonMeleeSkill))
                chosen = DemonMeleeSkill;

            if (chosen == 0)
            {
                if (now >= nextChaseAt)
                {
                    await MoveToward(ActionActor(runner), bossId, boss, aim, now, stopRange: 14);
                    nextChaseAt = now + 0.65;
                }
                return;
            }

            await CastP1Skill(runner, bossId, boss, target, chosen, now);
        }

        async Task StepPopeBalcony(Player runner, uint bossId, SpawnedMonster boss,
            bool wave1Alive, bool wave2Alive, bool wave1Engaged, double now)
        {
            if (popeStage == 0)
            {
                if (runner.Instance.HasState(P1DyingFlag))
                {
                    popeStage = 6;
                    p1DeathPending = true;
                    return;
                }
                if (IsStarted(runner.Instance, P1StartedKey))
                {
                    popeStage = 4;
                    // Reload/save-restore landing state: never leave the synthetic jump-down at (0,0).
                    popeLandSpot = boss.Walk.Position(now);
                    jumpDownEndsAt = now;
                    ActivateP1Combat(runner, bossId, boss, now);
                    await SetEnvironment(runner, EnvBossMusic, 1.5f);
                    return;
                }
                popeStage = 1;
                boss.ScriptHeld = true;
                boss.EntranceGrace = true;
                boss.BusyUntil = double.PositiveInfinity;
                SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
                PublishBossBarProtection(area, bossId, boss, true);
            }

            // Waiting for jump_down animation to finish after State 4.
            if (popeStage == 4)
            {
                if (now < jumpDownEndsAt) return;
                boss.Walk.Teleport(popeLandSpot.X, popeLandSpot.Y, now);
                await SendWorldRecord(runner, bossId,
                    InstanceProtocol.Teleport(bossId, popeLandSpot.X, popeLandSpot.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    $"0x01b0 Dominus 0x{bossId:x} lands at {popeLandSpot}");
                MarkStarted(runner.Instance, P1StartedKey);
                ActivateP1Combat(runner, bossId, boss, now);
                Console.WriteLine($"[gateway] Dominus P1 landed and combat active for 0x{bossId:x}");
                return;
            }

            var pos = boss.Walk.Position(now);
            bool playerNear = NearestLivingTarget(runner, pos, now, maxRange: 145, awakeId: bossId) is not null;

            // State 1 -> 2: Player reaches rooftop / engages Wave 1 Legionnaires.
            if (popeStage < 2 && (playerNear || wave1Engaged || wave2Seen))
            {
                popeStage = 2;
                await SetEnvironment(runner, EnvBossMusic, 2.0f);
                await SetMonsterTransition(runner, bossId, boss, 2,
                    $"0x02bc Dominus 0x{bossId:x} -> state 2 (jump_up + DominusIntro1)");
            }

            // State 2 -> 3: Wave 2 Miscreations have spawned -> taunt + shatter glass wheel cages.
            if (popeStage < 3 && wave2Seen)
            {
                popeStage = 3;
                await SetMonsterTransition(runner, bossId, boss, 3,
                    $"0x02bc Dominus 0x{bossId:x} -> state 3 (DominusTaunt)");
                await SetPropsState(runner, loopSpawners, 3, "TowerSpawnerLoop");
            }

            // Guard against 1-tick gap between 3rd Legionnaire dying and On.Forms spawning Wave 2.
            if (wave1Seen && !wave1Alive && !wave2Seen && wave1ClearedAt == 0)
                wave1ClearedAt = now;

            bool readyToDescend = !wave1Alive && !wave2Alive
                && (wave2Seen
                    || (wave1Seen && wave1ClearedAt > 0 && now >= wave1ClearedAt + 2.0)
                    || (!wave1Seen && playerNear));

            if (readyToDescend && popeStage < 4)
            {
                popeStage = 4;
                jumpDownEndsAt = now + PopeJumpDownSeconds;
                await SetEnvironment(runner, EnvBossMusic, 1.5f);
                await SetPropsState(runner, loopSpawners, 3, "TowerSpawnerLoop");
                await SetMonsterTransition(runner, bossId, boss, 4,
                    $"0x02bc Dominus 0x{bossId:x} -> state 4 (DominusFight + EnableTargetable)");
                var center = DeathPortalCell((pos.X, pos.Y - 22));
                double jumpAngle = Math.Atan2(center.Y - pos.Y, center.X - pos.X);
                popeLandSpot = RingSpot(runner, pos, jumpAngle, 22);
                boss.Walk.SlideToRoundedCell(pos, popeLandSpot, PopeJumpDownSeconds, now);
                await SendWorldRecord(runner, bossId,
                    MonsterNativeCombatCues.StartRigClip(bossId, PopeJumpDownClip, 1f, pos, center),
                    $"0x01b2 Dominus 0x{bossId:x} jump_down (clip {PopeJumpDownClip})");
            }
        }

        void ActivateP1Combat(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            p1CombatActive = true;
            boss.ScriptHeld = false;
            boss.EntranceGrace = false;
            boss.BusyUntil = now + 0.25;
            SetInvulnerable(runner, bossId, boss, false, CannotBeDamagedBuff);
            ClearBossBarProtection(area, bossId);
            boss.OnFirstLethal = OnPopeFirstLethal;
            cooldowns.Clear();
            cooldowns[FirstChillingBond] = now + 5.0;
            cooldowns[LightningSlamSkill] = now + 4.0;
            cooldowns[DominusMarkSkill] = now + 7.0;
            nextP1AddAt = now + 4.0;
        }

        // Runs synchronously inside TakeDamageLocked (no awaits, no Gate).
        void OnPopeFirstLethal(SpawnedMonster m)
        {
            p1KillerId = m.LastHitBy is { Closed: false, LeavingArea: false } by && ReferenceEquals(by.Area, area) ? by.Id : 0;
            m.DamageImmune = true;
            m.ScriptHeld = true;
            m.BusyUntil = double.PositiveInfinity;
            m.ActionGeneration++;
            p1DeathPending = true;
        }

        async Task StepPopeDeathTeleport(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            if (!p1DeathTeleportStarted)
            {
                runner.Instance.SetState(P1DyingFlag);
                CancelPendingAttacks();
                if (markedPlayer is { } marked) await ReleaseMark(marked);
                await ClearBondTotemsAndBeams(runner);
                await RetireMonsters(runner, p1Adds);
                p1Adds.Clear();

                SetInvulnerable(runner, bossId, boss, true, CannotBeDamagedBuff);
                PublishBossBarProtection(area, bossId, boss, true);

                var from = boss.Walk.Position(now);
                var dest = WalkableNear(runner, DeathPortalCell(from));
                var actor = ActionActor(runner);
                if (actor.PlayerLife > 0)
                {
                    ushort seq = boss.NextSequence();
                    int gen = ++boss.ActionGeneration;
                    // Native DominusDeathTeleport (2941, target type Self) + authoritative center teleport + State 6 ("This world is an illusion, exile.").
                    bool sent = await SendMonsterAction(actor, bossId, boss, gen, () =>
                        [.. InstanceProtocol.ActionStarted(bossId, from.X, from.Y, dest.X, dest.Y,
                            SkillIdOf(boss, DeathTeleportSkill), seq, actor.MonsterOrderFlags),
                         .. InstanceProtocol.Teleport(bossId, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ)],
                        $"0x01ab Dominus 0x{bossId:x} casts DominusDeathTeleport to {dest}");
                    if (!sent) return;
                }
                else
                {
                    // All party members dead on the lethal tick: still move Pope to the center so P2 transforms cleanly.
                    await SendWorldRecord(runner, bossId,
                        InstanceProtocol.Teleport(bossId, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                        $"0x01b0 Dominus 0x{bossId:x} death teleport fallback to {dest}");
                }

                p1DeathTeleportStarted = true;
                p1DeathPending = false;
                boss.Walk.Teleport(dest.X, dest.Y, now);
                await SetMonsterTransition(runner, bossId, boss, 6,
                    $"0x02bc Dominus 0x{bossId:x} -> state 6 (DominusDeath)");
                p1DeathCommitAt = now + PopeDeathTeleportSeconds;
                return;
            }

            if (now < p1DeathCommitAt) return;
            await CommitPopeDeath(runner, bossId, boss);
        }

        async Task CommitPopeDeath(Player runner, uint bossId, SpawnedMonster boss)
        {
            var killer = runner;
            if (p1KillerId != 0 && p1KillerId != runner.Id)
                foreach (var p in ActivePlayers(runner))
                    if (p.Id == p1KillerId) { killer = p; break; }

            using (ProjectileMutation(killer))
            {
                if (!CurrentGameWork || boss.Dead || area.Monsters.GetValueOrDefault(bossId) != boss) return;
                boss.DamageImmune = false;
                boss.ScriptHeld = false;
                ClearInvulnerableOnUnload(area, bossId, boss, CannotBeDamagedBuff);
                ClearBossBarProtection(area, bossId);
                CaptureLethalStateLocked(killer, boss);
                boss.Life = 0;
                boss.Aggro = false;
                boss.Dead = true;
                boss.ActionGeneration++;
                CleanupDeadMonsterLocked(area, bossId, boss);
                CollectVaalSoulAtDeathLocked(killer, boss);
            }
            SetStats(killer, bossId, [(Stat.HideMiniLifeBar, 1)]);
            // LifeUpdate(0) triggers Pope.ot Life.on_death -> portal_stage_2 + FallToNightmare.ogg;
            // MonsterKilled triggers Act3 On.SecondForm -> Dominusdemon at DeathPortalLocator.
            await SendWorldRecord(killer, bossId, InstanceProtocol.LifeUpdate(bossId, 0),
                $"0x01b1 Dominus 0x{bossId:x} transforms at DeathPortalLocator");
            await MonsterKilled(killer, bossId, boss, byMinion: false, byHit: false, skillStats: null, meleeKill: false);
        }

        async Task CastP1Skill(Player runner, uint bossId, SpawnedMonster boss, Player target, int skill, double now)
        {
            var catalog = SkillsFor(runner);
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            int rank = catalog.MonsterEffectLevel(skill, boss.Level);
            double cd = Math.Max(2.0, catalog.CooldownMs(skill, rank) / 1000d);

            switch (skill)
            {
                case LightningSlamSkill:
                {
                    double duration = SkillDuration(runner, boss, skill, now);
                    if (await CastNative(runner, bossId, boss, skill, aim, duration, now,
                        $"0x01ab Dominus 0x{bossId:x} casts DominusLightningSlam") is not { } cast) return;
                    cooldowns[skill] = now + cd;
                    // Exact 3.29.3c radius: floor(area_pct * 25 / 100) = 25 cells, wave contact at 1666/2500.
                    double radius = SlamBaseRadius * boss.Effects.AreaScaleFactor;
                    var hit = BossKits.TriggeredHit(runner, boss, boss.Variety!, skill) with
                    {
                        SkillId = SkillIdOf(boss, skill),
                        Use = null,
                        AreaHitsAllPlayers = true,
                        AreaRadius = radius,
                    };
                    impacts.Add(new(now + duration * SlamBaseContact, bossId, boss, pos, radius, hit, cast.Gen));
                    break;
                }
                case LightningSoulsSkill:
                {
                    double duration = 3.0;
                    if (await CastNative(runner, bossId, boss, skill, aim, duration, now,
                        $"0x01ab Dominus 0x{bossId:x} casts DominusLightningSouls") is not { } cast) return;
                    cooldowns[skill] = now + 8.5;
                    FireLightningSouls(runner, bossId, boss, pos, aim, cast.Gen, cast.Seq, now);
                    break;
                }
                case DominusDashSkill:
                {
                    var dest = FindDashDestination(runner, boss, pos, aim, DominusDashMaxRange);
                    if (dest is null) return;
                    double duration = 0.9;
                    if (await CastNative(runner, bossId, boss, skill, dest.Value, duration, now,
                        $"0x01ab Dominus 0x{bossId:x} casts DominusDash to {dest.Value}") is not { } cast) return;
                    cooldowns[skill] = now + Math.Max(6.5, cd);
                    boss.Walk.SlideToRoundedCell(pos, dest.Value, 0.35, now + 0.233);
                    await PlaceShockedGroundTrail(runner, bossId, boss, pos, dest.Value);
                    break;
                }
                case DominusMarkSkill:
                {
                    double duration = 1.266;
                    if (await CastNative(runner, bossId, boss, skill, aim, duration, now,
                        $"0x01ab Dominus 0x{bossId:x} casts DominusMark on 0x{target.Id:x}",
                        targetObjectId: target.Id) is null) return;
                    cooldowns[skill] = now + Math.Max(14.0, cd);
                    var stats = GolemData.Skill(catalog, skill, boss.Level).Stats;
                    double markSeconds = Math.Max(3.0, stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 7000) / 1000d);
                    await ApplyDominusMark(runner, bossId, target, markSeconds, now);
                    break;
                }
                default:
                {
                    // Plain melee swing (P1 zero-cooldown basic slot). Respects BusyUntil and a short swing cooldown.
                    double duration = SkillDuration(runner, boss, DemonMeleeSkill, now);
                    if (await CastNative(runner, bossId, boss, DemonMeleeSkill, aim, duration, now,
                        $"0x01ab Dominus 0x{bossId:x} swings Melee") is not { } cast) return;
                    double reach = Math.Max(10, boss.Variety?.AttackRange ?? 8) + 2;
                    cooldowns[DemonMeleeSkill] = now + Math.Max(0.6, duration);
                    var hit = BossKits.TriggeredHit(runner, boss, boss.Variety!, DemonMeleeSkill) with
                    {
                        SkillId = SkillIdOf(boss, DemonMeleeSkill),
                        Use = null,
                        AreaRadius = reach,
                    };
                    impacts.Add(new(now + duration * 0.5, bossId, boss, aim, reach, hit, cast.Gen));
                    break;
                }
            }
        }

        async Task CastChillingBond(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) aim, double now)
        {
            var bond = ChillingBond(SkillsFor(runner), boss.Level, nextBondVariant++ % ChillingBondVariants);
            if (bond.Count < 2 || bond.Seconds <= 0)
            {
                // Invalid data: retry later instead of blocking the P1 rotation every tick.
                cooldowns[FirstChillingBond] = now + 5.0;
                return;
            }

            var pos = boss.Walk.Position(now);
            int gen = ++boss.ActionGeneration;
            boss.SwingGeneration = null;
            boss.Walk.Order(pos.X, pos.Y, now);
            var actor = ActionActor(runner);
            boss.BusyUntil = now + 1.1 + actor.LockstepActionTail;
            bool sent = await SendMonsterAction(actor, bossId, boss, gen,
                () => MonsterNativeCombatCues.StartRigClip(bossId, PopeSpellRaiseClip, 1.75f, pos, aim),
                $"0x01b2 Dominus 0x{bossId:x} casts Chilling Bond (variant {nextBondVariant}, {bond.Count} totems)");
            if (!sent || stopped || p1Cleaned)
            {
                if (!stopped && !p1Cleaned) cooldowns[FirstChillingBond] = now + 2.0;
                return;
            }
            // shortcut: 16 s recast and ring formation are estimated (server .ais not in client assets).
            cooldowns[FirstChillingBond] = now + Math.Max(bond.Seconds + 4.0, 16.0);

            totemsEndAt = now + bond.Seconds;
            beamStats = bond.BeamStats;
            double startAngle = AreaRng(runner).NextDouble() * Math.Tau;
            for (int i = 0; i < bond.Count; i++)
            {
                if (stopped || p1Cleaned) return;
                var spot = RingSpot(runner, aim, startAngle + i * Math.Tau / bond.Count, 14);
                await SpawnBondTotem(runner, boss.Level, spot, bossId, boss);
            }
            if (stopped || p1Cleaned) return;
            // Link on next sample after totems wake so the client binds Beam endpoints cleanly.
            pendingBondReach = bond.Range;
            bondLinkAt = now + ChillingBondLinkDelay;
            Console.WriteLine($"[gateway] Dominus 0x{bossId:x}: Chilling Bond raises {totems.Count}/{bond.Count} totems for {bond.Seconds:0.#} s");
        }

        async Task SpawnBondTotem(Player runner, byte level, (int X, int Y) at, uint summonerId, SpawnedMonster boss)
        {
            if (Monsters.Find(ChillingBondTotem) is not { Supported: true } variety) return;
            var spot = WalkableNear(runner, at);
            // ownedSkills: [] prevents the totem from casting unlinked native DominusChillingBond (crash at 0x1401297ca).
            uint tid = await SpawnMonster(runner, variety, level, MonsterRarity.Normal, spot.X, spot.Y,
                scripted: true, instanceOwned: true, ownedSkills: [],
                owned: (id, m) =>
                {
                    m.NoRewards = true;
                    m.SummonerId = summonerId;
                    totems.Add(id);
                },
                ownedCurrent: () => !stopped && !p1Cleaned && Alive(boss));
            if (tid != 0) totems.Add(tid);
        }

        async Task StepChillingBond(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            if (totems.Count > 0 && now >= totemsEndAt)
                await ClearBondTotemsAndBeams(runner);

            if (pendingBondReach > 0 && now >= bondLinkAt)
            {
                await LinkBondTotems(runner, pendingBondReach, now);
                pendingBondReach = 0;
            }

            // Drop any beam whose endpoint totem died.
            for (int i = bondLinks.Count - 1; i >= 0; i--)
            {
                var link = bondLinks[i];
                if (LivingTotem(link.From) && LivingTotem(link.To)) continue;
                bondLinks.RemoveAt(i);
                await SendWorldRemoval(runner, link.Id, null);
            }

            var listed = ActivePlayers(runner);
            foreach (var p in listed)
            {
                bool hit = false;
                if (p.PlayerLife > 0 && !InGracePeriod(p) && bondLinks.Count > 0)
                {
                    var at = p.Walk.Position(now);
                    for (int i = 0; i < bondLinks.Count; i++)
                        if (DistanceToSegment(at, bondLinks[i].Start, bondLinks[i].End) <= BeamHalfWidth)
                        {
                            hit = true;
                            break;
                        }
                }
                await UpdateColdBeam(p, hit, bossId);
            }
            await ReleaseUnlisted(listed, bossId);
        }

        async Task LinkBondTotems(Player runner, int reach, double now)
        {
            var ids = new List<uint>(totems.Count);
            foreach (uint tid in totems)
                if (LivingTotem(tid)) ids.Add(tid);
            if (ids.Count < 2) return;

            bool anyLinked = false;
            for (int i = 1; i < ids.Count; i++)
                anyLinked |= await CreateBeamLink(runner, ids[i - 1], ids[i], reach, now);
            if (ids.Count > 2)
                anyLinked |= await CreateBeamLink(runner, ids[^1], ids[0], reach, now);

            if (anyLinked && bondLinks.Count > 0)
                await BroadcastMiscAnimated(runner, ChillingBondStartSfx, bondLinks[0].Start);
        }

        async Task<bool> CreateBeamLink(Player runner, uint first, uint second, int reach, double now)
        {
            if (!area.Monsters.TryGetValue(first, out var start) || !area.Monsters.TryGetValue(second, out var end))
                return false;
            var from = start.Walk.Position(now);
            var to = end.Walk.Position(now);
            if (from == to || Distance(from, to) > reach) return false;
            uint beamId = runner.TakeObjectId();
            var beam = new BeamEffectObject(from.X, from.Y, first,
                to.X * BeamEffectObject.WorldPerCell, to.Y * BeamEffectObject.WorldPerCell, second, ChillingBondBeamRow);
            if (!await SendWorldCreate(runner, beamId,
                () => InstanceEntities.CreateObject(beamId, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()),
                "[Dominus] Chilling Bond beam",
                still: () => !stopped && !p1Cleaned && LivingTotem(first) && LivingTotem(second),
                wake: true, awaitBirth: false))
                return false;
            bondLinks.Add(new(beamId, first, second, from, to));
            return true;
        }

        bool LivingTotem(uint id) => area.Monsters.TryGetValue(id, out var t) && Alive(t);

        void FireLightningSouls(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) pos, (int X, int Y) aim,
            int gen, ushort seq, double now)
        {
            var catalog = SkillsFor(runner);
            if (catalog.MonsterProjectile(LightningSoulsSkill) is not { } shot) return;
            var baseAttack = BossKits.TriggeredHit(runner, boss, boss.Variety!, LightningSoulsSkill) with
            {
                SkillId = SkillIdOf(boss, LightningSoulsSkill),
                Projectile = shot,
                Ranged = true,
                Spell = true,
                Use = null,
            };
            double baseAngle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
            var rng = AreaRng(runner);
            for (int i = 0; i < SoulsBoltCount; i++)
            {
                double fireAt = now + SoulsFirstContactSeconds + i * SoulsCadenceSeconds;
                // Slight forward jitter matching client 0x141a40f10 (±0.28 rad fan up to 128 cells).
                double spread = (rng.NextDouble() - 0.5) * 0.56;
                double angle = baseAngle + spread;
                var targetSpot = (pos.X + (int)Math.Round(128 * Math.Cos(angle)),
                    pos.Y + (int)Math.Round(128 * Math.Sin(angle)));
                ReleaseProjectile(runner, bossId, boss, baseAttack, gen, seq, pos, targetSpot, fireAt, range: 128);
            }
        }

        async Task PlaceShockedGroundTrail(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) to)
        {
            if (from == to || GroundKindOf("Lightning") is not { } lightning) return;
            var own = GolemData.Skill(SkillsFor(runner), DominusDashSkill, boss.Level).Stats;
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration, 10000),
                key => boss.Effects[key], key => own.GetValueOrDefault(key));
            if (duration <= 0) return;
            var stats = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = 15 };
            int steps = Math.Max(1, (int)Math.Ceiling(Distance(from, to) / 8.0));
            for (int i = 0; i <= steps; i++)
            {
                if (stopped || p1Cleaned) break;
                double f = (double)i / steps;
                var cell = (from.X + (int)Math.Round((to.X - from.X) * f), from.Y + (int)Math.Round((to.Y - from.Y) * f));
                await PlaceHostileGround(runner, bossId, lightning, stats, cell, 8, duration);
            }
        }

        async Task ApplyDominusMark(Player runner, uint bossId, Player target, double seconds, double now)
        {
            if (markedPlayer is not null && !ReferenceEquals(markedPlayer, target))
                await ReleaseMark(markedPlayer);
            markedPlayer = target;
            markEndsAt = now + seconds;
            await HoldPlayerDebuff(target, markHolder, DominusMarkBuffRow, bossId, EmptyDebuffStats);
            if (stopped)
            {
                markedPlayer = null;
                markEndsAt = 0;
                await ReleasePlayerDebuff(target, markHolder);
                return;
            }
            foreach (uint addId in p1Adds)
            {
                if (!area.Monsters.TryGetValue(addId, out var add) || !Alive(add)) continue;
                add.Target = target;
                add.Aggro = true;
                area.Buffs.Set(addId, new(TowerDemonExplodeBuff, bossId, U68: Buff.Seconds(seconds)));
            }
        }

        async Task StepMarkedAdds(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            if (markedPlayer is null) return;
            if (now >= markEndsAt || markedPlayer.Closed || markedPlayer.LeavingArea || markedPlayer.PlayerLife == 0)
            {
                await ReleaseMark(markedPlayer);
                return;
            }
            var target = markedPlayer;
            var targetPos = target.Walk.Position(now);
            List<uint>? detonated = null;
            foreach (uint addId in p1Adds)
            {
                if (!area.Monsters.TryGetValue(addId, out var add) || !Alive(add)) continue;
                if (Distance(add.Walk.Position(now), targetPos) > SuicideDetonateReach) continue;
                (detonated ??= []).Add(addId);
            }
            if (detonated is null) return;
            var catalog = SkillsFor(runner);
            foreach (uint addId in detonated)
            {
                if (!area.Monsters.TryGetValue(addId, out var add) || !Alive(add)) continue;
                var at = add.Walk.Position(now);
                ushort explodeSkillId = add.SkillIds.FirstOrDefault(s => s.Effect == DemonSuicideExplosionSkill).Id;
                if (explodeSkillId != 0)
                {
                    var actor = ActionActor(runner);
                    int gen = ++add.ActionGeneration;
                    ushort seq = add.NextSequence();
                    await SendMonsterAction(actor, addId, add, gen,
                        () => InstanceProtocol.ActionStarted(addId, at.X, at.Y, targetPos.X, targetPos.Y,
                            explodeSkillId, seq, actor.MonsterOrderFlags),
                        $"0x01ab Miscreation 0x{addId:x} DominusDemonSuicideExplosion");
                }
                var explosion = BossKits.TriggeredHit(runner, add, add.Variety!, DemonSuicideExplosionSkill) with
                {
                    Use = null,
                    AreaHitsAllPlayers = true,
                    AreaRadius = SuicideExplosionRadius,
                };
                if (!explosion.Damage.IsZero)
                {
                    foreach (var p in ActivePlayers(runner))
                    {
                        if (p.PlayerLife == 0 || p.Paused || InGracePeriod(p)) continue;
                        await ArenaHazards.Hit(p, addId, add, explosion,
                            pat => Distance(pat, at) <= SuicideExplosionRadius,
                            () => !stopped && !p1Cleaned);
                    }
                }
                p1Adds.Remove(addId);
                await RetireMonsters(runner, [addId]);
            }
        }

        async Task TrySpawnP1LoopAdd(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) bossPos, double now)
        {
            nextP1AddAt = now + 11.0;
            int living = CountLivingAdds(p1Adds);
            if (living >= 4) return;
            var rng = AreaRng(runner);
            var spot = loopSpawners.Count > 0
                ? loopSpawners[rng.Next(loopSpawners.Count)].At
                : RingSpot(runner, bossPos, rng.NextDouble() * Math.Tau, 22);
            uint id = await SpawnLoopAdd(runner, boss.Level, spot, bossId, boss);
            if (id != 0 && markedPlayer is { } marked && now < markEndsAt && area.Monsters.TryGetValue(id, out var add))
            {
                add.Target = marked;
                area.Buffs.Set(id, new(TowerDemonExplodeBuff, bossId, U68: Buff.Seconds(markEndsAt - now)));
            }
        }

        // ---- Phase 2: Dominus, Ascendant (Dominusdemon) ----

        async Task StepPhase2(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            p2BossId = bossId;
            p2BossRef = boss;
            var pos = boss.Walk.Position(now);

            if (!p2Initialized)
            {
                p2Initialized = true;
                cooldowns.Clear();
                skillBaseSeconds.Clear();
                nextBloodRainAt = now + 10.0;
                nextP2AddAt = now + 8.0;
                p2EntranceGraceUntil = now + 13.0;
                await SetEnvironment(runner, EnvDemon, 2.5f);
                await SetPropsState(runner, portalSpawners, 2, "TowerSpawnerPortals");
                Console.WriteLine($"[gateway] Dominus P2 (Ascendant) client-native controller active for 0x{bossId:x}");
            }

            // Wait for BossForms.Finish emerge animation (10.416 s) before acting, with a watchdog so a
            // reload/restore that leaks EntranceGrace cannot freeze P2 forever.
            if (boss.EntranceGrace)
            {
                if (now < p2EntranceGraceUntil) return;
                boss.EntranceGrace = false;
                CampaignBossHelpers.ClearInvulnerableOnUnload(area, bossId, boss, CannotBeDamagedBuff);
                CampaignBossHelpers.PublishBossBarProtection(area, bossId, boss, false);
                boss.BusyUntil = Math.Min(boss.BusyUntil, now);
                Console.WriteLine($"[gateway] Dominus Ascendant 0x{bossId:x}: cleared stale EntranceGrace");
            }

            await ResolveHits(runner, impacts, effects, now, () => !stopped && !p2Cleaned && Alive(boss));
            await StepActiveCharge(runner, now);

            var target = NearestLivingTarget(runner, pos, now, maxRange: 240, awakeId: bossId);
            if (target is null)
            {
                if (bloodRainActive) await EndBloodRain(runner, bossId);
                return;
            }

            boss.Aggro = true;
            boss.Target = target;

            // Blood Rain lifecycle (native DominusBloodRain + stationary DominusBloodRainShield + EnvDemonRain).
            if (bloodRainActive)
            {
                if (now >= bloodRainEndsAt)
                    await EndBloodRain(runner, bossId);
                else
                    await TickBloodRainDamage(runner, boss, bloodRainCenter, now);
            }
            else
            {
                foreach (var p in ActivePlayers(runner)) ClearBloodRain(p);
                if (now >= nextBloodRainAt && CanAct(boss, now))
                {
                    await StartBloodRain(runner, bossId, boss, pos, now);
                    return;
                }
            }

            // Periodically spawn P2 portal adds from TowerSpawnerPortals.
            if (now >= nextP2AddAt)
                await TrySpawnP2PortalAdd(runner, bossId, boss, pos, now);

            if (!CanAct(boss, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // Blood Grasp pulls distant players (especially outside the stationary Blood Rain shield).
            if (now >= cooldowns.GetValueOrDefault(DominusGrabSkill)
                && (dist >= GrabMinRange || (bloodRainActive && Distance(aim, bloodRainCenter) > SafeBubbleRadius - 2)))
            {
                await CastDominusGrab(runner, bossId, boss, target, aim, now);
                return;
            }

            int chosen = 0;
            for (int i = 0; i < P2Rotation.Length && chosen == 0; i++)
            {
                int candidate = P2Rotation[p2MoveIndex];
                p2MoveIndex = (p2MoveIndex + 1) % P2Rotation.Length;
                if (now < cooldowns.GetValueOrDefault(candidate)) continue;
                if (candidate == DemonCleaveSkill && dist > 30) continue;
                if (candidate == DemonMeleeSkill && dist > 16) continue;
                if (candidate == DemonChargeSkill && (dist < 18 || dist > DemonChargeMaxDistance || boss.Walk.MovementBlocked(now) || bloodRainActive)) continue;
                if (candidate == DemonProjectileSkill && dist < 14) continue;
                chosen = candidate;
            }

            // A basic melee swing is part of P2Rotation (effect 406, 0x4000); if its swing cooldown is still
            // running while the other skills are unavailable, close to melee range and wait for it.
            if (chosen == 0 && dist <= 16 && now >= cooldowns.GetValueOrDefault(DemonMeleeSkill))
                chosen = DemonMeleeSkill;

            if (chosen == 0)
            {
                if (now >= nextChaseAt)
                {
                    // During Blood Rain stay near the stationary shield so players fight inside the bubble.
                    var walkGoal = bloodRainActive && Distance(aim, bloodRainCenter) > SafeBubbleRadius - 6 ? bloodRainCenter : aim;
                    await MoveToward(ActionActor(runner), bossId, boss, walkGoal, now, stopRange: 10);
                    nextChaseAt = now + 0.65;
                }
                return;
            }
            await CastP2Skill(runner, bossId, boss, target, chosen, now);
        }

        async Task StartBloodRain(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) center, double now)
        {
            var catalog = SkillsFor(runner);
            var stats = GolemData.Skill(catalog, BloodRainSkill, boss.Level).Stats;
            double duration = Math.Max(4.0, stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 12000) / 1000d);
            double cd = Math.Max(duration + 12.0,
                catalog.CooldownMs(BloodRainSkill, catalog.MonsterEffectLevel(BloodRainSkill, boss.Level)) / 1000d);

            // Native DominusBloodRain action causes the client to spawn 75 bloodsplash.ao/33 ms in the 34..228 annulus.
            if (await CastNative(runner, bossId, boss, BloodRainSkill, center, 1.25, now,
                $"0x01ab Dominus Ascendant 0x{bossId:x} casts DominusBloodRain at {center}") is null) return;

            bloodRainActive = true;
            bloodRainCenter = center;
            bloodRainEndsAt = now + duration;
            nextBloodRainAt = now + cd;
            int baseDpm = stats.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute, 1062);
            bloodRainPerStackDps = Math.Max(1.0, boss.Mods.Effects.OverTime(baseDpm, DamageType.Physical) / 60.0);
            await SpawnBloodRainShield(runner, center);
            await SetEnvironment(runner, EnvDemonRain, 1.5f);
            Console.WriteLine($"[gateway] Dominus Ascendant 0x{bossId:x}: native Blood Rain begins at {center} ({duration:0.#} s, safe radius {SafeBubbleRadius})");
        }

        async Task SpawnBloodRainShield(Player runner, (int X, int Y) center)
        {
            if (bloodRainShieldId != 0)
            {
                await SendWorldRemoval(runner, bloodRainShieldId, null);
                bloodRainShieldId = 0;
                bloodRainShieldRemoveAt = 0;
            }
            if (QuestObjectTypes.Find(BloodRainShieldType) is not { } info || !QuestObject.CanSerialize(info.Components))
                return;
            bloodRainShieldTrIdx = QuestObject.TransitionableIndex(info.Components);
            uint id = runner.TakeObjectId();
            var obj = new QuestObject(center.X, center.Y, info.Components, TransitionState: 1);
            if (await SendWorldCreate(runner, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BloodRainShieldType), obj.Blob()),
                $"0x02bb DominusBloodRainShield 0x{id:x} at {center}", wake: true, awaitBirth: false))
                bloodRainShieldId = id;
        }

        async Task EndBloodRain(Player runner, uint bossId)
        {
            bloodRainActive = false;
            if (bloodRainShieldId != 0)
            {
                if (bloodRainShieldTrIdx >= 0)
                    await SendWorldRecord(runner, bloodRainShieldId,
                        InstanceEntities.TransitionableUpdate(bloodRainShieldId, (byte)bloodRainShieldTrIdx, 2),
                        $"0x02bc DominusBloodRainShield 0x{bloodRainShieldId:x} -> end");
                bloodRainShieldRemoveAt = AreaTime(runner) + 1.5;
            }
            if (!p2Cleaned && p2BossId == bossId)
                await SetEnvironment(runner, EnvDemon, 2.0f);
            foreach (var p in ActivePlayers(runner))
                ClearBloodRain(p);
        }

        async Task TickBloodRainDamage(Player runner, SpawnedMonster boss, (int X, int Y) shieldPos, double now)
        {
            double perStackDps = bloodRainPerStackDps > 0 ? bloodRainPerStackDps : 17.7;

            foreach (var p in ActivePlayers(runner))
            {
                if (p.PlayerLife == 0 || p.Paused || InGracePeriod(p))
                {
                    ClearBloodRain(p);
                    continue;
                }
                var exp = BloodExposures.GetValue(p, _ => new());
                var stats = CharacterPlayerStats(p);
                bool immune = stats.GetValueOrDefault(Stat.ImmuneToCorruptedBlood) != 0
                    || stats.GetValueOrDefault(Stat.CannotBeInflictedByCorruptedBlood) != 0
                    || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0;
                bool unaffected = stats.GetValueOrDefault(Stat.UnaffectedByCorruptedBlood) != 0
                    || stats.GetValueOrDefault(Stat.UnaffectedByCorruptedBloodWhileLeeching) != 0
                        && stats.GetValueOrDefault(Stat.IsLeeching) != 0;
                bool outsideBubble = Distance(p.Walk.Position(now), shieldPos) > SafeBubbleRadius;
                int activeStacks;
                lock (exp)
                {
                    if (immune || CorruptedBloodProtected(p, now))
                    {
                        ClearBloodRainLocked(p, exp, resetInterval: true);
                        continue;
                    }

                    if (outsideBubble && now >= exp.NextStackAt)
                    {
                        exp.NextStackAt = now + 1.0;
                        int stacks = CorruptedBloodStacks(p, now);
                        bool prevented = stacks >= 5 && stats.GetValueOrDefault(Stat.CannotGainCorruptedBloodWhileYouHaveAtLeast5Stacks) != 0;
                        bool avoided = RandomRolls.Chance(stats.GetValueOrDefault(Stat.AvoidCorruptedBloodPctChance), 100, p.IncomingHitRandom);
                        if (exp.Stacks < 10 && !prevented && !avoided)
                        {
                            if (exp.Stacks == 0) exp.Ground.Last = double.NaN;
                            exp.Stacks++;
                        }
                        if (exp.Stacks > 0)
                        {
                            exp.BuffShown = true;
                            p.Area.Buffs.Set(p.Id, new(CorruptedBloodBuffRow, p.Id, Stacks: (ushort)exp.Stacks, U68: Buff.Seconds(3)));
                        }
                    }
                    else if (!outsideBubble && exp.Stacks > 0)
                    {
                        ClearBloodRainLocked(p, exp, resetInterval: true);
                    }

                    activeStacks = exp.Stacks;
                }

                if (activeStacks > 0 && !unaffected)
                {
                    double dps = perStackDps * activeStacks;
                    await ArenaHazards.Ground(p, exp.Ground, now, (_, _) => DamagePacket.Of(DamageType.Physical, dps, dps),
                        () => !stopped && Alive(boss) && bloodRainActive && BloodRainStacks(p) > 0 && !CorruptedBloodProtected(p, now),
                        affectsMinions: false);
                }
                else if (activeStacks > 0)
                {
                    lock (exp) exp.Ground.Last = now;
                }
            }
        }

        async Task CastDominusGrab(Player runner, uint bossId, SpawnedMonster boss, Player target, (int X, int Y) grabSpot, double now)
        {
            double cd = Math.Max(2.5,
                SkillsFor(runner).CooldownMs(DominusGrabSkill, SkillsFor(runner).MonsterEffectLevel(DominusGrabSkill, boss.Level)) / 1000d);
            if (await CastNative(runner, bossId, boss, DominusGrabSkill, grabSpot, 1.25, now,
                $"0x01ab Dominus Ascendant 0x{bossId:x} casts DominusGrab at {grabSpot}",
                targetObjectId: target.Id) is not { } cast) return;
            cooldowns[DominusGrabSkill] = now + Math.Max(4.5, cd);
            pendingGrab = new(now + GrabTelegraphSeconds, bossId, boss, grabSpot, cast.Gen);
        }

        async Task StepPendingGrab(Player runner, double now)
        {
            if (pendingGrab is not { } grab || now < grab.At) return;
            pendingGrab = null;
            if (!Alive(grab.Boss) || grab.Boss.ActionGeneration != grab.Generation) return;
            var bossPos = grab.Boss.Walk.Position(now);
            foreach (var p in ActivePlayers(runner))
            {
                if (p.PlayerLife == 0 || p.Paused || InGracePeriod(p)) continue;
                var pat = p.Walk.Position(now);
                if (Distance(pat, grab.Spot) > GrabRadius) continue;
                double angle = Math.Atan2(pat.Y - bossPos.Y, pat.X - bossPos.X);
                var pullCell = RingSpot(runner, bossPos, angle, 6);
                bool pulled = false;
                await SendWorldRecord(p, p.Id, [],
                    $"0x01b0 DominusGrab pulls player 0x{p.Id:x} to {pullCell}",
                    atGate: () =>
                    {
                        if (!CurrentGameWork || stopped || p.Closed || p.LeavingArea || p.PendingTransfer is not null
                            || p.RageRetired || p.PlayerLife == 0 || p.Paused || InGracePeriod(p)
                            || !Alive(grab.Boss) || grab.Boss.ActionGeneration != grab.Generation)
                            return null;
                        double at = AreaTime(p);
                        Interlocked.Increment(ref p.ActionCount);
                        if (p.Connection.LockstepClient) p.LockstepSkill.Interrupt();
                        SetChannelSkill(p, 0, at);
                        p.Walk.Teleport(pullCell.X, pullCell.Y, at);
                        pulled = true;
                        return [.. InstanceProtocol.ActionEnded(p.Id),
                                .. InstanceProtocol.Teleport(p.Id, pullCell.X, pullCell.Y, worldZ: InstanceProtocol.FollowTerrainZ)];
                    });
                if (pulled)
                    await BroadcastMiscAnimated(runner, DominusGrabEndSfx, pullCell);
            }
        }

        async Task CastP2Skill(Player runner, uint bossId, SpawnedMonster boss, Player target, int skill, double now)
        {
            var catalog = SkillsFor(runner);
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            int rank = catalog.MonsterEffectLevel(skill, boss.Level);
            double cd = catalog.CooldownMs(skill, rank) / 1000d;

            switch (skill)
            {
                case DemonCleaveSkill:
                {
                    double duration = SkillDuration(runner, boss, skill, now);
                    if (await CastNative(runner, bossId, boss, skill, aim, duration, now,
                        $"0x01ab Dominus Ascendant 0x{bossId:x} casts DominusDemonCleave") is not { } cast) return;
                    cooldowns[skill] = now + Math.Max(3.0, cd);
                    double radius = CleaveBaseRadius * boss.Effects.AreaScaleFactor;
                    double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var center = (pos.X + (int)Math.Round(Math.Cos(angle) * (radius * 0.45)),
                        pos.Y + (int)Math.Round(Math.Sin(angle) * (radius * 0.45)));
                    var hit = BossKits.TriggeredHit(runner, boss, boss.Variety!, skill) with
                    {
                        SkillId = SkillIdOf(boss, skill),
                        Use = null,
                        AreaHitsAllPlayers = true,
                        AreaRadius = radius * 0.72,
                    };
                    impacts.Add(new(now + duration * CleaveContactFraction, bossId, boss, center, radius * 0.72, hit, cast.Gen));
                    break;
                }
                case DemonProjectileSkill:
                {
                    double duration = SkillDuration(runner, boss, skill, now);
                    if (await CastNative(runner, bossId, boss, skill, aim, duration, now,
                        $"0x01ab Dominus Ascendant 0x{bossId:x} casts DominusDemonProjectile") is not { } cast) return;
                    cooldowns[skill] = now + 5.5;
                    FireBloodBalls(runner, bossId, boss, pos, aim, duration, cast.Gen, cast.Seq, now);
                    break;
                }
                case DemonChargeSkill:
                {
                    var dest = FindChargeDestination(runner, boss, pos, aim, DemonChargeMaxDistance);
                    if (dest is null) return;
                    int ownPct = boss.Mods.Effects.MovementPct;
                    double walkSpeed = boss.Walk.Speed;
                    double chargeSpeed = walkSpeed / Math.Max(0.01, 1 + ownPct / 100.0)
                        * Math.Max(0.01, 1 + (ownPct + DemonChargeSpeedPct) / 100.0);
                    double travelSeconds = Math.Max(0.45, Distance(pos, dest.Value) / Math.Max(4.0, chargeSpeed));
                    double arrives = now + travelSeconds;
                    int gen = ++boss.ActionGeneration;
                    ushort seq = boss.NextSequence();
                    boss.SwingGeneration = null;
                    var actor = ActionActor(runner);
                    if (!await SendMonsterAction(actor, bossId, boss, gen, () =>
                    {
                        double at = AreaTime(actor);
                        var here = boss.Walk.Position(at);
                        area.Stats.Set(bossId, Stat.MovementVelocityPlusPct, ownPct + DemonChargeSpeedPct);
                        boss.Walk.SetSpeed(chargeSpeed, at);
                        boss.Walk.Charge(dest.Value.X, dest.Value.Y, DemonChargeMaxDistance, at);
                        boss.Walk.ChargesThrough = true;
                        arrives = Math.Max(boss.Walk.ArrivesAt, at + 0.45);
                        boss.BusyUntil = Math.Max(boss.BusyUntil, arrives + 0.65 + actor.LockstepActionTail);
                        return InstanceProtocol.ActionStarted(bossId, here.X, here.Y, dest.Value.X, dest.Value.Y,
                            SkillIdOf(boss, skill), seq, actor.MonsterOrderFlags);
                    }, $"0x01ab Dominus Ascendant 0x{bossId:x} casts DominusDemonCharge to {dest.Value}")) return;

                    cooldowns[skill] = now + Math.Max(5.0, cd);
                    var hit = BossKits.TriggeredHit(runner, boss, boss.Variety!, skill) with
                    {
                        SkillId = SkillIdOf(boss, skill),
                        Use = null,
                        AreaHitsAllPlayers = true,
                        AreaRadius = 18 * boss.Effects.AreaScaleFactor,
                    };
                    activeCharge = new(bossId, boss, gen, seq, pos, arrives, walkSpeed, ownPct, hit);
                    break;
                }
                default:
                {
                    double duration = SkillDuration(runner, boss, DemonMeleeSkill, now);
                    if (await CastNative(runner, bossId, boss, DemonMeleeSkill, aim, duration, now,
                        $"0x01ab Dominus Ascendant 0x{bossId:x} casts Melee") is not { } cast) return;
                    cooldowns[DemonMeleeSkill] = now + duration;
                    var hit = BossKits.TriggeredHit(runner, boss, boss.Variety!, DemonMeleeSkill) with
                    {
                        SkillId = SkillIdOf(boss, DemonMeleeSkill),
                        Use = null,
                        AreaRadius = 14,
                    };
                    impacts.Add(new(now + duration * 0.6, bossId, boss, aim, 14, hit, cast.Gen));
                    break;
                }
            }
        }

        async Task StepActiveCharge(Player runner, double now)
        {
            if (activeCharge is not { } ch) return;
            if (!Alive(ch.Boss) || ch.Boss.ActionGeneration != ch.Generation)
            {
                RestoreCharge(runner, ch, now);
                return;
            }
            if (now < ch.ArrivesAt) return;
            var impactAt = ch.Boss.Walk.Position(now);
            RestoreCharge(runner, ch, now);
            if (!ch.HitAttack.Damage.IsZero)
            {
                foreach (var p in ActivePlayers(runner))
                {
                    if (p.PlayerLife == 0 || p.Paused || InGracePeriod(p)) continue;
                    await ArenaHazards.Hit(p, ch.BossId, ch.Boss, ch.HitAttack,
                        pat => Distance(pat, impactAt) <= ch.HitAttack.AreaRadius,
                        () => !stopped && !p2Cleaned && Alive(ch.Boss));
                }
            }
        }

        void RestoreCharge(Player runner, ActiveCharge ch, double now)
        {
            activeCharge = null;
            ch.Boss.Walk.ChargesThrough = false;
            if (ch.WalkSpeed > 0) ch.Boss.Walk.SetSpeed(ch.WalkSpeed, now);
            if (Alive(ch.Boss))
                area.Stats.Set(ch.BossId, Stat.MovementVelocityPlusPct, ch.BaseMovePct);
        }

        void FireBloodBalls(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) pos, (int X, int Y) aim,
            double duration, int gen, ushort seq, double now)
        {
            if (SkillsFor(runner).MonsterProjectile(DemonProjectileSkill) is not { } shot) return;
            var attack = BossKits.TriggeredHit(runner, boss, boss.Variety!, DemonProjectileSkill) with
            {
                SkillId = SkillIdOf(boss, DemonProjectileSkill),
                Projectile = shot,
                Ranged = true,
                Use = null,
            };
            var rng = AreaRng(runner);
            for (int i = 0; i < BloodBallContactFractions.Length; i++)
            {
                double fireAt = now + duration * BloodBallContactFractions[i];
                var scatter = i == 0 ? aim : RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 6 + rng.NextDouble() * 14);
                ReleaseProjectile(runner, bossId, boss, attack, gen, seq, pos, scatter, fireAt, range: 100);
            }
        }

        async Task TrySpawnP2PortalAdd(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) bossPos, double now)
        {
            nextP2AddAt = now + 13.0;
            if (CountLivingAdds(p2Adds) >= 4) return;
            var rng = AreaRng(runner);
            var spot = portalSpawners.Count > 0
                ? portalSpawners[rng.Next(portalSpawners.Count)].At
                : RingSpot(runner, bossPos, rng.NextDouble() * Math.Tau, 28);
            string variety = PortalAddVarieties[rng.Next(PortalAddVarieties.Length)];
            await SpawnAdd(runner, variety, boss.Level, spot, bossId, p2Adds,
                ownedCurrent: () => !stopped && !p2Cleaned && Alive(boss));
        }

        // ---- Shared low-allocation cast & projectile helpers ----

        async Task<uint> SpawnLoopAdd(Player runner, byte level, (int X, int Y) at, uint summonerId, SpawnedMonster boss)
        {
            if (Monsters.Find(MiscreationLoop) is not { Supported: true } v
                || !v.Id.Equals(MiscreationLoop, StringComparison.OrdinalIgnoreCase))
                return 0;
            var catalog = SkillsFor(runner);
            ushort meleeId = catalog.ActionHash(LoopAddMeleeSkill) is ushort h ? (ushort)(h & 0x3fff) : SkillCatalog.FirstSkillId;
            ushort explodeId = (ushort)(DefaultAttackSkillId + 1);
            List<GrantedSkill> addSkills = [];
            void AddSkill(int effect, ushort skillId)
            {
                int rank = catalog.MonsterEffectLevel(effect, level);
                var atk = BossKits.AttackFor(runner, v, level, effect, skillId);
                var stats = MonsterActionSkillStats(runner, effect, rank, atk);
                if (catalog.FindByRow(skillId, effect, rank, stats) is { } granted) addSkills.Add(granted);
            }
            AddSkill(LoopAddMeleeSkill, meleeId);
            AddSkill(DemonSuicideExplosionSkill, explodeId);
            var spot = WalkableNear(runner, at);
            return await SpawnMonster(runner, v, level, MonsterRarity.Normal, spot.X, spot.Y,
                instanceOwned: true,
                ownedSkills: addSkills.Count > 0 ? addSkills : null,
                owned: (mid, m) =>
                {
                    m.NoRewards = true;
                    m.SummonerId = summonerId;
                    m.Aggro = true;
                    p1Adds.Add(mid);
                },
                ownedCurrent: () => !stopped && !p1Cleaned && Alive(boss));
        }

        Player ActionActor(Player runner)
        {
            if (runner.PlayerLife > 0 && !runner.Closed && !runner.LeavingArea) return runner;
            foreach (var p in ActivePlayers(runner))
                if (p.PlayerLife > 0) return p;
            return runner;
        }

        double SkillDuration(Player runner, SpawnedMonster boss, int skill, double now)
        {
            if (!skillBaseSeconds.TryGetValue(skill, out double baseSeconds))
            {
                baseSeconds = BossKits.AttackFor(runner, boss.Variety!, boss.Level, skill, SkillIdOf(boss, skill)).Seconds;
                skillBaseSeconds[skill] = baseSeconds;
            }
            return baseSeconds / Math.Max(0.25, MonsterActionFactor(boss, now));
        }

        async Task<(int Gen, ushort Seq)?> CastNative(Player runner, uint bossId, SpawnedMonster boss, int skill,
            (int X, int Y) aim, double duration, double now, string log, uint? targetObjectId = null)
        {
            var actor = ActionActor(runner);
            var pos = boss.Walk.Position(now);
            boss.Walk.Order(pos.X, pos.Y, now);
            int gen = ++boss.ActionGeneration;
            boss.SwingGeneration = null;
            boss.BusyUntil = now + duration + actor.LockstepActionTail;
            ushort seq = boss.NextSequence();
            return await SendMonsterAction(actor, bossId, boss, gen, () =>
            {
                var here = boss.Walk.Position(AreaTime(actor));
                return InstanceProtocol.ActionStarted(bossId, here.X, here.Y, aim.X, aim.Y,
                    SkillIdOf(boss, skill), seq, actor.MonsterOrderFlags, targetObjectId: targetObjectId);
            }, log) ? (gen, seq) : null;
        }

        void ReleaseProjectile(Player runner, uint bossId, SpawnedMonster boss, MonsterAttack attack, int gen, ushort seq,
            (int X, int Y) origin, (int X, int Y) aim, double fireAt, double range)
        {
            flights.RemoveWhere(session => !session.Active);
            var shown = ActionActor(runner);
            foreach (var player in ActivePlayers(runner))
            {
                var session = ProjectilesFor(player);
                using var mutation = ProjectileMutation(player, advance: flights.Add(session));
                session.Schedule(ProjectileRuntime.Time(fireAt),
                    () => !stopped && MonsterActionCurrent(player, bossId, boss, gen) && !InGracePeriod(player),
                    () =>
                    {
                        var use = MonsterProjectileUse(session, bossId, boss, attack, attack.Projectile!, gen,
                            orderedAim: aim, sequence: seq, releasedFrom: origin, hideVisual: player != shown);
                        return use with { Profile = use.Profile with { Range = range } };
                    });
            }
        }

        static (int X, int Y)? FindDashDestination(Player runner, SpawnedMonster boss, (int X, int Y) from,
            (int X, int Y) aim, int maxRange)
        {
            double dist = Distance(from, aim);
            if (dist < 4) return null;
            double travel = Math.Min(maxRange, Math.Max(8, dist - 6));
            double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
            var end = (from.X + (int)Math.Round(Math.Cos(angle) * travel),
                from.Y + (int)Math.Round(Math.Sin(angle) * travel));
            int size = Math.Max(0, LivingCollision.Size(boss));
            var last = from;
            foreach (var cell in ClientPathfinder.Line(from, end))
            {
                if (cell == from) continue;
                if (runner.SightBarrier.Contains(cell)) break;
                if (runner.Layout.Sight is { } sight && ClientPathfinder.LineBelow(from, cell, sight, 1)) break;
                if (runner.Layout.WalkableFor(cell.X, cell.Y, size) && !runner.Barrier.Contains(cell))
                    last = cell;
            }
            return Distance(from, last) >= 6 ? last : null;
        }

        static (int X, int Y)? FindChargeDestination(Player runner, SpawnedMonster boss, (int X, int Y) from,
            (int X, int Y) aim, double maxDistance)
        {
            double dist = Distance(from, aim);
            if (dist < 4) return null;
            double travel = Math.Min(maxDistance, dist + 8);
            double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
            var end = (from.X + (int)Math.Round(Math.Cos(angle) * travel),
                from.Y + (int)Math.Round(Math.Sin(angle) * travel));
            int size = Math.Max(0, LivingCollision.Size(boss));
            var last = from;
            foreach (var cell in ClientPathfinder.Line(from, end))
            {
                if (cell == from) continue;
                if (runner.Barrier.Contains(cell) || !runner.Layout.WalkableFor(cell.X, cell.Y, size)) break;
                last = cell;
            }
            return Distance(from, last) >= 8 ? last : null;
        }

        bool HasLivingAdd(HashSet<uint> ids) => CountLivingAdds(ids) > 0;

        int CountLivingAdds(HashSet<uint> ids)
        {
            int count = 0;
            foreach (uint id in ids)
                if (area.Monsters.TryGetValue(id, out var m) && Alive(m)) count++;
            return count;
        }
    }
}

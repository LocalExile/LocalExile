using GameServer.Core.Diagnostics;

/// <summary>One monster's slot in an AI pass. The planner phases read and write only through this context, so they can
/// be extracted from <c>PlanMonsterAi</c> without passing a dozen locals.</summary>
readonly record struct MonsterPlanStep(
    Player Player,
    uint Id,
    SpawnedMonster Monster,
    Game.MonsterAiPlan Plan,
    MonsterAiCadence Cadence,
    double Now,
    (int X, int Y) At,
    (int X, int Y) PlayerAt);

readonly record struct MonsterTargetPhaseResult(
    bool Skip,
    (Player Owner, TotemState.Totem Source, double Until)? Decoy);

public static partial class Game
{
    const int HomeRadius = 6;

    static void PlanReturnHome(in MonsterPlanStep step)
    {
        var (player, id, m, plan, _, now, at, _) = step;
        var home = m.SpawnAnchor;
        m.LastTarget = home;
        var to = home;
        var from = at;
        if (double.IsNaN(plan.FrameStart))
        {
            var before = m.Walk.Save();
            // The leash is satisfied inside the home radius. A crowded anchor itself may be
            // blocked on just one side. Send a reachable cell in the band as the final Move,
            // leaving at least three cells for Move admission. Only the sent order spends step time.
            double distance = Dist(at, home);
            int size = LivingCollision.Size(m);
            if (!player.Connection.LockstepClient && distance <= LegCells + HomeRadius
                && size >= 0 && !m.Movement.ThroughBodies
                && GameServer.Core.World.ClientPathfinder.ObjectBlocks(player.MonsterBlockers(id),
                    home.X, home.Y, size + 1, size + 4))
            {
                int radius = Math.Min(HomeRadius, (int)distance - 3);
                var path = m.Walk.Approach(home.X, home.Y, radius, now);
                if (m.Walk.ReachedGoal && LockstepTakesMove(path.Here, path.Stop)) to = path.Stop;
                m.Walk.Restore(before);
            }
            from = m.Walk.Order(to.X, to.Y, now);
            to = CutToLeg(m, to, now, before);
        }
        plan.MoveLegs.Add((id, m, NextPlannedAction(m), from, to));
    }

    /// <summary>Leash, target ownership, aggro acquisition, and the brain mirror. Returns <c>Skip</c> when the caller must
    /// continue to the next monster; otherwise <c>Decoy</c> is the decoy the later branches use.</summary>
    static MonsterTargetPhaseResult PlanMonsterTarget(in MonsterPlanStep step, bool runner, double distance, double playerNoticeFactor)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        // Leash return walk back to SpawnAnchor: stepped on the runner even after dropping its player target.
        if (m.ReturningHome && !m.Aggro)
        {
            if (!runner || !CanLeashReturn(player, id, m) || m.Walk.MovementBlocked(now))
            {
                if (runner) MonsterBrains.SetReturningHome(m, false, now);
                return new(true, null);
            }
            double homeDist = Dist((mx, my), m.SpawnAnchor);
            double reaggroAnchorCap = 1.5 * Math.Max(40, m.AggroRange);
            Player? reaggroTarget = null;
            if (homeDist <= reaggroAnchorCap)
            {
                double noticeRange = MonsterNoticeRange(m);
                double bestDist = noticeRange;
                foreach (var peer in player.Frames.Players())
                {
                    if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
                    double pd = Dist((mx, my), peer.Walk.Position(now));
                    if (pd > bestDist) continue;
                    double factor = !m.Hostile ? 1 : ReferenceEquals(peer, player)
                        ? playerNoticeFactor : PlayerNoticeRangeFactor(peer, now);
                    if (pd <= noticeRange * factor) { bestDist = pd; reaggroTarget = peer; }
                }
            }
            if (reaggroTarget is not null)
            {
                MonsterBrains.SetReturningHome(m, false, now);
                MonsterBrains.SetTarget(m, reaggroTarget);
                if (!ReferenceEquals(reaggroTarget, player))
                {
                    MonsterBrains.SetAggro(m, true);
                    MonsterBrains.Wake(m, now);
                    m.LastTarget = null;
                    AlertPackLocked(reaggroTarget, m, (mx, my), now);
                    return new(true, null);
                }
                // Fall through to normal aggro/combat on this player.
            }
            else if (homeDist <= HomeRadius || (m.Walk.Reached && !m.Walk.ReachedGoal && m.LastTarget == m.SpawnAnchor))
            {
                MonsterBrains.SetReturningHome(m, false, now);
                m.LastTarget = null;
                return new(true, null);
            }
            else
            {
                if (m.Busy(now) || cadence.SwingPending(m)) return new(true, null);
                bool onLeg = m.Leg is not null;
                if (LockstepReorderDue(player, plan, m, cadence, now)
                    && cadence.TryChase(m, m.SpawnAnchor, now, player, retryAfterArrival: now >= m.Walk.ArrivesAt && !onLeg, walking: now < m.Walk.ArrivesAt || onLeg))
                {
                    m.SwingGeneration = null;
                    PlanReturnHome(step);
                }
                return new(true, null);
            }
        }
        // One player at a time: the instance's monster acts for whoever it targets, on that one's connection.
        if (m.Hostile && !MonsterTargetsLocked(player, id, m, (mx, my), distance, now, playerNoticeFactor)) return new(true, null);
        if (m.TemporarilyAllied && !TemporaryAllyDriverLocked(player, id, m, (mx, my), now)) return new(true, null);
        if (!MonsterSummonMayAct(player, m, now)) return new(true, null);
        // The five that explode on their target on LOW LIFE (client mod 6591 MonsterExplodesOnItsTargetOnLowLifeText:
        // Undying / Corrupted / Blighted Incinerator, Hazarat). At full life they fight with their own kit; the first
        // pass on which MonsterOnLowLife is true marks them, and from then on their action is the suicide attack until
        // they detonate or die. The blast commit tests the mark (IsChasingSuicideMonster(SpawnedMonster)); Monsters.cs's
        // action pipeline and GolemDamage.cs's ally hits test the swing's own attack with IsSuicideAttack, since a
        // swing that began before the swap is still the old attack.
        // Marked and swapped here, before the golem and companion orders, which end the pass: a monster fighting one of
        // those never reaches the kit choice. Aggro is not asked, as they end the pass before the notice below sets it,
        // and a walk-up swing left over from an order since replaced does not count.
        // Not while a temporary ally (Conversion Trap): an ally's swing (PlanMonsterMinionTarget) has no blast branch, so
        // the blast would land as an ordinary hit, again and again; the mark waits for the monster to be hostile again.
        if (m.Hostile && !m.Dead && LowLifeSuicideEffectFor(m.Variety?.Id) is { } lowLifeSuicide)
        {
            MarkLowLifeSuicideLocked(m, lowLifeSuicide);
            if (MonsterAiCadence.Due(now, m.BusyUntil) && !m.HasUnshownSwing
                && (m.ClientSwingAt is null || m.ClientSwingAction != m.ActionGeneration) && !cadence.SwingPending(m))
                SwapToLowLifeSuicideLocked(player, m);
        }
        var decoy = DecoyTarget(m, now);
        if (m.Hostile && decoy is null && !(m.TauntedUntil > now && m.TauntingPlayerId == player.Id))
        {
            if (GolemEnemyOrderLocked(player, id, m, now, distance)) return new(true, null);
        }
        if (!m.Aggro && (distance <= MonsterNoticeRange(m) * playerNoticeFactor
            || (playerNoticeFactor > 0 && MonsterCanTargetOrdinaryTotem(m) && ClosestLivingTotemDistanceLocked(player, (mx, my), now) <= MonsterNoticeRange(m))))
        {
            MonsterBrains.SetAggro(m, true);
            MonsterBrains.SetReturningHome(m, false, now);
            m.LastTarget = null;
            AlertPackLocked(player, m, (mx, my), now);
        }
        // Stage 1 mirror: the brain records what the existing planner just decided. It never writes to the monster
        // or changes an order; later stages replace it with the authoritative transitions.
        MonsterBrainObservation.Observe(m, now);
        if (MonsterAiTrace.Tracing(player, id))
            MonsterAiTrace.Record(player, id, now, "state",
                $"{MonsterBrains.Of(m).State}{(m.Target is { } target ? $" target=0x{target.Id:x}" : "")}");
        return new(false, decoy);
    }

    /// <summary>Clears a stale client walk-up swing and lets a boss/kit monster choose its next ability.</summary>
    static void PlanMonsterKitChoice(in MonsterPlanStep step, double distance)
    {
        var (player, id, m, _, cadence, now, _, _) = step;
        if (m.ClientSwingAt is not null
            && (!player.Connection.LockstepClient || m.ClientSwingAction != m.ActionGeneration || m.SwingGeneration is not null || !m.Aggro))
            m.ClientSwingAt = null;
        // A boss's or multi-skill monster's kit (BossKits): only evaluated once aggroed (idle monsters skip skill
        // selection completely), and never while a swing or arrived lockstep walk-up swing still runs: the attack an
        // order names must stay the one its hit is applied with, and switching skills must close any open melee walk-up
        // so StepWalkUp never tests a melee chase against a newly chosen ranged reach.
        // Once the low-life mark is on, the suicide attack is the monster's action until it detonates or dies, so the
        // kit must not pick again: its pick would replace the swapped attack on every due pass. A mark whose blast this
        // client's data lacks never swaps (SwapToLowLifeSuicideLocked), so its monster keeps picking from its kit.
        bool lowLifeChase = !m.Dead && m.Attack is not null && LowLifeSuicideEffectFor(m.Variety?.Id) is not null
            && LowLifeSuicideMarks.TryGetValue(m, out var chasing) && !chasing.Exploded
            && SkillsFor(player).EffectRow(chasing.Effect) >= 0;
        if (m.Aggro && m.Kit.Count > 0 && !lowLifeChase && !(m.Variety?.Row == AkoyaSpiritVariety && player.Minions.Fights(id))
            && MonsterAiCadence.Due(now, m.BusyUntil) && !m.HasUnshownSwing
                && m.ClientSwingAt is null && !cadence.SwingPending(m))
        {
            var chosen = MonsterAbilitySelection.Select(
                new(player, id, m, now, distance, CachedAreaLists: true));
            if (chosen?.SkillId != m.Attack?.SkillId) m.ClientChase = null;
            if (chosen is null && m.Attack is not null) m.ActionGeneration++;
            m.Attack = chosen;
        }
    }

    /// <summary>The low-life swap itself: a marked monster that has not detonated takes the mark's suicide attack in
    /// place of its own. The caller (PlanMonsterTarget) has marked it and checked that it is free (no action or swing of
    /// it still running); the generation bump leaves an action of the attack being replaced to finish as its own instead
    /// of landing as the blast.</summary>
    static void SwapToLowLifeSuicideLocked(Player player, SpawnedMonster m)
    {
        // Client data without the blast's effect leaves the monster on its kit; a temporary ally is not swapped.
        if (m.Dead || !m.Hostile || m.Attack is not { } chosenAttack || !LowLifeSuicideMarks.TryGetValue(m, out var mark) || mark.Exploded
            || SkillsFor(player).EffectRow(mark.Effect) is var blastRow && (blastRow < 0 || chosenAttack.Effect == blastRow))
            return;
        m.ActionGeneration++;
        m.ClientChase = null;
        // The action goes out under the blast's own id, which the actor carries from its spawn when the spawn could
        // build that skill (Monsters.cs, after the kit's skills); without an id in the client data it keeps the kit
        // skill's.
        ushort skillId = LowLifeSuicideSkillId(SkillsFor(player), SkillsFor(player).EffectRow(mark.Effect)) ?? chosenAttack.SkillId;
        m.Attack = EssenceInsectAttack(player, m.Level, skillId, m.Mods.Effects, mark.Effect);
    }

    // The id a low-life blast goes out under, as a spawned chaser's default skill (the effect's action hash), or null
    // when the client data has none.
    internal static ushort? LowLifeSuicideSkillId(SkillCatalog skills, int row) =>
        row >= 0 && skills.ActionHash(row) is ushort hash ? (ushort)(hash & 0x3fff) : null;

    // A marked low-life monster whose attack is now its blast (SwapToLowLifeSuicideLocked), not yet exploded.
    static bool OnLowLifeSuicideLocked(Player player, SpawnedMonster m) =>
        LowLifeSuicideMarks.TryGetValue(m, out var mark) && !mark.Exploded && m.Attack is { } attack
        && attack.Effect == SkillsFor(player).EffectRow(mark.Effect);

    // The first plan pass that sees a low-life suicide monster on low life marks it.
    static void MarkLowLifeSuicideLocked(SpawnedMonster m, string lowLifeSuicide)
    {
        if (MonsterOnLowLife(m) && !LowLifeSuicideMarks.TryGetValue(m, out _))
            LowLifeSuicideMarks.AddOrUpdate(m, new LowLifeSuicideMark(lowLifeSuicide));
    }

    /// <summary>Shows the boss bar or breaks pursuit. Returns true when the give-up branch asked the caller to skip the
    /// rest of the monster's pass.</summary>
    static bool PlanMonsterBossBarAndLeash(in MonsterPlanStep step, double distance,
        (Player Owner, TotemState.Totem Source, double Until)? decoy)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        // No boss bar during an encounter's entrance: its script shows the bar as the fight starts. An Atlas boss's
        // bar belongs to its AtlasBossFight: Bind sends one viewer-scoped 0x02bc per viewer, so the generic intent
        // would only duplicate it.
        if (m.Aggro && !m.BossBarShown && !m.EntranceGrace && m.Variety is { BossHealthBar: true }
            && !AtlasBosses.IsBoss(m.Variety) && m.States?.IndexOf("boss_life_bar") >= 0
            // Aggro needs no line of sight, so a boss behind its arena wall (Piety in the Belly of the Beast) noticed the
            // player in the corridor outside: the bar waits until the player can see the boss.
            && MeleeArcSight(player, ((int)player.Walk.Position(now).X, (int)player.Walk.Position(now).Y), ((int)mx, (int)my)))
        {
            m.BossBarShown = true;
            plan.BossBars.Add((id, m));
            // Merveil Form 1's Transitionable 1 -> 2 plays speech_intro ("This is love's true face!"): hold her
            // immediately on this tick and start FinishIntro before any awaited send so a disconnect cannot leak
            // EntranceGrace or CannotBeDamagedBuff.
            if (m.Variety.Id == "Metadata/Monsters/seawitchillusion/BossMerveil")
            {
                BossForms.BeginIntro(player, id, m, BossForms.MerveilIntroSeconds);
                return true;
            }
            return false;
        }
        // A flee walk is not cut short. A minion or temporary ally keeps its own target policy, and so does a
        // friendly fighter (a Heist rogue, Einhar): it pursues no player, and its fight with a monster near its
        // leader must not end every tick it trails the player by more than its aggro range.
        // Retail leash: break pursuit when the player (and any targetable ordinary totem) pulls beyond
        // MonsterLeashRange OR when an ordinary monster is dragged beyond 2 × AggroRange from its SpawnAnchor,
        // then walk back to SpawnAnchor. Bosses keep engaging within an arena-sized leash while recently damaged.
        if (!(decoy is null && m.Hostile && m.Aggro && !m.Fleeing && !player.Minions.Owns(id) && !m.TemporarilyAllied))
            return false;
        double leashDist = MonsterCanTargetOrdinaryTotem(m)
            ? Math.Min(distance, ClosestLivingTotemDistanceLocked(player, (mx, my), now))
            : distance;
        if (!((leashDist > MonsterLeashRange(m) && leashDist > MonsterEngagementLeash(m, now))
            || (CanLeashReturn(player, id, m) && Dist((mx, my), m.SpawnAnchor) > 2.0 * Math.Max(40, m.AggroRange))))
            return false;
        MonsterBrains.SetAggro(m, false);
        MonsterBrains.SetTarget(m, null);
        CancelMonsterAction(player.Area, m, cadence);
        m.LastTarget = null;
        m.ClientChase = null;
        m.ClientChaseAttack = null;
        m.ClientSwingAt = null;
        if (CanLeashReturn(player, id, m) && Dist((mx, my), m.SpawnAnchor) > HomeRadius && !m.Walk.MovementBlocked(now))
        {
            MonsterBrains.SetReturningHome(m, true, now);
            PlanReturnHome(step);
            return true;
        }
        // On a lockstep client it gets no order, as GGG's gets none when a pursuit ends: any order still at the
        // gate is dropped and the estimate goes on with its last order, as the client's monster does (a
        // chase's walk-up after the player, NextPlannedAction), so the wake zone's return (LockstepPlace)
        // finds the client's monster where the estimate is (M0 bench: 69 of 74 still walking 0.5 s after a
        // dropped one-cell give-up Move). GGG's idle orders after it are a difference
        // (Lockstep.Differences.cs).
        if (player.Connection.LockstepClient)
        {
            NextPlannedAction(m);
            Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) gives up at ({mx}, {my}): not sent, its walk goes on to {m.Walk.Destination}");
            return true;
        }
        // GGG ends a predictive chase with S→C 0x1ac before the give-up Move (925 of 1166 live give-ups).
        plan.EndedActions.Add(id);
        // The client refuses a Move within two cells and continues chasing. Use the short backoff
        // away from the player, allowing for a few steps of prediction error. If boxed in,
        // keep the same walk on both sides rather than stopping only the server estimate.
        var bodies = m.Movement.ThroughBodies || LivingCollision.Size(m) < 0 ? null : player.MonsterBlockers(id);
        if (FindBackoffCell(player, m, at, step.PlayerAt, distance, bodies is null ? [6, 4] : [4, 6], bodies) is { } retreat)
            plan.Moves.Add((id, m, NextPlannedAction(m), PlaceMove(plan, m, retreat, now), retreat, "gives up"));
        else NextPlannedAction(m);
        return true;
    }

    const double BossEngagementLeashSeconds = 6.0, BossEngagementLeashCap = 240.0;

    /// <summary>The distance at which pursuit breaks: the ordinary retail leash, extended to an arena radius for a
    /// campaign boss or a boss-like actor hit by a player within the last few seconds. Ordinary monsters keep the
    /// ordinary leash even after a hit.</summary>
    static double MonsterEngagementLeash(SpawnedMonster m, double now)
    {
        double leash = MonsterLeashRange(m);
        bool hitRecently = now - m.PlayerHitAt <= BossEngagementLeashSeconds;
        if (!((hitRecently && (m.Rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Unique || m.Variety is { BossHealthBar: true }))
            || BossKits.IsCampaignBoss(m.Variety)))
            return leash;
        double arena = Math.Min(BossEngagementLeashCap, 2.0 * Math.Max(60, m.AggroRange));
        return Math.Max(leash, arena);
    }

    /// <summary>A life-phase gate holds encounters that own the actor's phase (kneel, channel, vanish, colour
    /// transition). Malachai's four forms stay on ordinary AI during their active Piety and heart phases, so an
    /// active gate alone must not stop their movement and basic attacks.</summary>
    static bool LifePhaseHolds(SpawnedMonster m) =>
        m.LifePhases is { Active: true }
        && m.Variety?.Id is not (MalachaiEncounter.MalachaiP1 or MalachaiEncounter.MalachaiP2
            or MalachaiEncounter.MalachaiMapP1 or MalachaiEncounter.MalachaiMapP2);

    readonly record struct MonsterAbilityPhaseResult(bool Handled, bool InReach, bool BlockedShot);

    /// <summary>Ranged backoff, blocked-shot LOS, stand-then-act, and the swing order. Returns handled when it ordered a
    /// backoff or a swing; otherwise the caller keeps the computed reach and LOS flags for movement.</summary>
    static MonsterAbilityPhaseResult PlanMonsterRangedAndSwing(in MonsterPlanStep step, double distance, double action,
        bool still)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        var (px, py) = step.PlayerAt;
        // A summon is no shot: a summoner whose attack row also flies a projectile still summons, as before.
        // Ranged MinimumAttackDistance backoff: ranged archers/casters kite back when the player steps inside
        // Variety.MinimumAttackDistance (cooldown-gated and walkability-checked to prevent jitter or wall-clipping).
        if (!still && m.Hostile && m.Aggro && !m.Fleeing && !m.ReturningHome
            && m.Variety is { MinimumAttackDistance: > 0 } mv
            && m.Attack is { Ranged: true, Summon: null, Use: null } rangedBackoff
            && rangedBackoff.Range >= mv.MinimumAttackDistance + 6
            && distance < mv.MinimumAttackDistance && now >= m.NextBackoffAt)
        {
            m.NextBackoffAt = now + 3.0;
            if (FindBackoffCell(player, m, (mx, my), (px, py), mv.MinimumAttackDistance, rangedBackoff.Range) is { } back)
            {
                m.LastTarget = back;
                m.SwingGeneration = null;
                var beforeBack = m.Walk.Save();
                var fromBack = PlaceMove(plan, m, back, now);
                plan.MoveLegs.Add((id, m, NextPlannedAction(m), fromBack, double.IsNaN(plan.FrameStart) ? CutToLeg(m, back, now, beforeBack) : back));
                return new(true, false, false);
            }
        }
        // Any non-lobbed ranged attack or spell (with or without a projectile object) requires line of sight.
        bool blockedShot = m.Hostile && m.Attack is { Ranged: true, NoSightRequired: false, Summon: null } shot
            && shot.Projectile?.Lobbed != true && distance <= shot.Range
            && player.Layout.Sight is { } sight && GameServer.Core.World.ClientPathfinder.LineBelow((mx, my), (px, py), sight, 1);
        if (blockedShot && m.Kit.Count > 1 && MonsterAiCadence.Due(now, m.BusyUntil) && !m.HasUnshownSwing
            && m.ClientSwingAt is null && !cadence.SwingPending(m))
        {
            var unblocked = MonsterAbilitySelection.Select(
                new(player, id, m, now, distance, CachedAreaLists: true, RangedBlocked: true));
            if (unblocked is not null && unblocked.SkillId != m.Attack?.SkillId)
            {
                m.ClientChase = null;
                m.Attack = unblocked;
                blockedShot = m.Attack is { Ranged: true, NoSightRequired: false, Summon: null } altShot
                    && altShot.Projectile?.Lobbed != true && distance <= altShot.Range
                    && player.Layout.Sight is { } altSight && GameServer.Core.World.ClientPathfinder.LineBelow((mx, my), (px, py), altSight, 1);
            }
        }
        // Stand, then act: an action played where the monster stands (an in-place skill, a summon) is ordered only
        // once its walk has ended. The client's in-place action leaves a Move's pathing running (07 §6, "A walk under an
        // in-place action"), so a shot ordered mid-walk flew while the monster walked on, and the next order's from cell
        // put it back. A lockstep client takes no Move near its own cell, so nothing can cut the walk short: a monster in
        // reach of such an action gets no new walk and acts when this one ends.
        bool inReach = !blockedShot && m.Hostile && m.Attack is { } r
            && distance <= (r.InPlace || player.Connection.LockstepClient || !player.Walk.Moving(now) ? r.Range : r.Range - MovingReachMargin);
        if (inReach && m.Attack is { } standing && StandsToAct(standing) && m.Walk.Moving(now)) return new(true, inReach, blockedShot);
        if (inReach && m.Attack is { } a && (a.InPlace || a.Summon is not null || still || !player.Connection.LockstepClient)
            && BossKits.Ready(m, a, now)
            && SummonReadyLocked(player, id, m, a, now)
            && (m.Kit.Count > 0 || MonsterAiCadence.Due(now, m.CooldownReadyAt)))
        {
            m.BusyUntil = now + MonsterSwingSeconds(player, m, now) / action + player.LockstepActionTail;
            // A melee swing starts at the end of its walk-up: the estimate's walk ends where the monster stands.
            // An in-place action comes only once the walk has ended (above).
            if (!a.InPlace && m.LastTarget is not null) m.Walk.Order(mx, my, now);
            m.Walk.Face((mx, my), (px, py));
            m.LastTarget = null;
            m.SwingGeneration = ++m.ActionGeneration;
            cadence.BeginSwing(m, m.ActionGeneration);
            // The order names this attack's skill: what it used now goes on cooldown.
            if (a.Effect != MercenaryDivineRetribution) BossKits.Consume(m, a, now);
            plan.Swings.Add((id, m, m.ActionGeneration));
            return new(true, inReach, blockedShot);
        }
        return new(false, inReach, blockedShot);
    }

    /// <summary>Whether this monster takes part in the pass at all: dead/owned/staged/hidden/scripted,
    /// asleep for this client, a boss controller, or entry protection. Returns false when the caller must skip it.</summary>
    static bool MonsterPlanEligible(in MonsterPlanStep step, bool protectedEntry)
    {
        var (player, id, m, plan, _, now, _, _) = step;
        // Out of the wake zone the client's copy stands frozen (07 §3); the server's stands too (KeepWakeZone ended its
        // walk) and gets no order until it is back. A lockstep client's monster takes no order before the frame after the
        // one its hit recovery ends in (TakeHitPacket).
        if (m.Dead || m.Life == 0 || (m.OwnerId is uint ownerId && (ownerId != player.Id || !player.Minions.Owns(id, m)))
            || m.StageRunning || LifePhaseHolds(m) || m.WorldHidden || SolarisLunaris.Held(player, m) || CaerBlaidd.Held(player, m) || m.Scripted || m.Asleep || OwnedFighter(player, id) is not null
            || MonsterArcticArmourActive(m, now)
            || !MonsterAiCadence.Due(double.IsNaN(plan.FrameStart) ? now : plan.FrameStart, m.FlinchUntil)) return false;
        // Asleep for this client (its own wake zone, KeepWakeZone): no order and no boss bar about an object the client
        // has put to sleep; the boss life bar for one crashed the client (live 2026-11-05).
        if (MonsterAsleep(player, id)) return false;
        // The King in the Mists has its own phase controller (KingInMists.cs): one action at a time, all its damage
        // through MonsterSwing/MonsterAreaContact. Its Mystic Fetishes are stationary shrines the controller activates;
        // the ordinary chase would slowly drag them toward the player.
        if (MonsterControllers.For(m.Variety) is not null) return false;
        if (m.Hostile && protectedEntry) return false;
        return true;
    }

    /// <summary>Special targets and the lockstep walk-up swing. Returns true when it handled the monster's pass.</summary>
    static bool PlanMonsterSpecialActions(in MonsterPlanStep step, double distance, double action,
        (Player Owner, TotemState.Totem Source, double Until)? decoy, bool hasRampageWeapons, bool still,
        ref List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)>? decoyChasers)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        if (m.TemporarilyAllied) return true;
        if (m.Hostile && decoy is { } targetDecoy)
        {
            PlanDecoyTarget(player, cadence, plan, id, m, targetDecoy.Source, now, (mx, my), decoyChasers ??= []);
            return true;
        }
        if (m.Hostile && !(m.TauntedUntil > now && m.TauntingPlayerId == player.Id)
            && PlanOrdinaryTotemTarget(player, cadence, plan, id, m, now, (mx, my), distance, still, ref decoyChasers))
            return true;
        if (hasRampageWeapons && PlanRampageWeaponTarget(player, cadence, plan, id, m, now, (mx, my), distance)) return true;
        // A lockstep client's chase walk-up swings by itself, waiting for no 0x1ac (0x141e9afc0), in the frame its goal
        // test finds the player in reach: where the monster stands when the order applies (PlaceLockstepChase), or on the
        // way, every frame and at each waypoint, against the player's cell then (StepFrames). The server takes that swing
        // as its own, from that frame's start, with no order: a second one would only wait behind the swing
        // (0x141e937b0), and GGG's next 0x1ab after its 0x1ac comes 0.96 s later at the median. The hit still asks the
        // reach at the contact.
        if (player.Connection.LockstepClient && m.ClientSwingAt is { } begun)
        {
            m.ClientSwingAt = null;
            if (m.ClientSwingAction == m.ActionGeneration && m.SwingGeneration is null)
            {
                var (px, py) = step.PlayerAt;
                if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) swings from its walk-up at {m.Walk.Position(begun)}: "
                    + $"player ({px}, {py}) {distance:0.0} away now, begun {now - begun:0.000} s ago (t={now:0.000})");
                // The swing is the chase order's skill, whatever the kit chose while the monster walked: it hits as that
                // attack, and that is what the kit records as used.
                if (m.ClientChaseAttack is { } chased) m.Attack = chased;
                if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) walk-up swing is skill 0x{m.Attack?.SkillId ?? 0:x4}");
                m.BusyUntil = begun + MonsterSwingSeconds(player, m, begun) / action + player.LockstepActionTail;
                m.LastTarget = null;
                m.Walk.Face(m.Walk.Position(begun), (px, py));
                m.SwingGeneration = m.ActionGeneration;
                m.SwingOrderedAt = begun;
                cadence.BeginSwing(m, m.ActionGeneration);
                if (m.Attack is { } arrived) BossKits.Consume(m, arrived, begun);
                plan.ArrivedSwings.Add((id, m, m.ActionGeneration, begun));
                return true;
            }
        }
        return false;
    }

    /// <summary>The per-monster surround tail: a negative footprint approaches directly, a body that steps with
    /// others becomes an asker, and everything else does nothing. Returns the asker to add, or null.</summary>
    static MonsterSurround.Asker? PlanMonsterSurroundCandidate(in MonsterPlanStep step, double distance, bool blockedShot)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        var (px, py) = step.PlayerAt;
        if (m.ContentFollows) return null;
        // Bodies take distinct surround slots. A negative footprint does not collide with living actors, but still
        // chases: retain its direct approach without reserving space in the surround.
        if (LivingCollision.Size(m) < 0)
        {
            if (distance <= m.StopRange && !blockedShot) return null;
            double f = blockedShot ? 0 : (m.StopRange - 1) / distance;
            (int X, int Y) to = ((int)Math.Round(px + (mx - px) * f), (int)Math.Round(py + (my - py) * f));
            if (!player.Layout.WalkableFor(to.X, to.Y, 0) || player.Barrier.Contains(to)) to = (px, py);
            if (!LockstepReorderDue(player, plan, m, cadence, now) || !cadence.TryChase(m, to, now, player, walking: now < m.Walk.ArrivesAt || m.Leg is not null)) return null;
            m.LastTarget = to;
            m.SwingGeneration = null;
            var before = m.Walk.Save();
            var from = PlaceMove(plan, m, to, now);
            plan.MoveLegs.Add((id, m, NextPlannedAction(m), from, double.IsNaN(plan.FrameStart) ? CutToLeg(m, to, now, before) : to));
            return null;
        }
        if (!LivingCollision.StepsWithBodies(m)) return null;
        return new(id, mx, my, LivingCollision.Size(m), m.LastTarget,
            m.Attack?.Range ?? double.PositiveInfinity, !blockedShot && m.Attack?.Ranged == true);
    }

    [ThreadStatic] static HashSet<uint>? t_surroundAsking;
    [ThreadStatic] static List<(int X, int Y, int Size)>? t_surroundOccupied;
    [ThreadStatic] static List<MonsterSurround.Asker>? t_surroundAskers;

    /// <summary>After the monster loop: decoy chases, surround slots, and the MoveLeg orders for the askers.</summary>
    static void PlanMonsterSurround(Player player, MonsterAiPlan plan, MonsterAiCadence cadence, double now,
        (int X, int Y) playerAt, Player.MonsterBlockerFrame blockers,
        List<(MonsterSurround.Asker Asker, SpawnedMonster M, double D)>? askers,
        List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)>? decoyChasers)
    {
        if (askers is not { Count: > 0 } && decoyChasers is not { Count: > 0 }) return;
        var (px, py) = playerAt;
        var fixedBlockers = blockers.FixedBlockers;
        bool Standable(int x, int y, int size) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y))
            && !GameServer.Core.World.ClientPathfinder.ObjectBlocks(fixedBlockers, x, y, size + 1, size + 4);
        if (decoyChasers is { Count: > 0 })
            PlanDecoyChasesLocked(player, cadence, plan, now, decoyChasers, blockers.Bodies, (px, py), Standable);
        if (askers is not { Count: > 0 }) return;
        // Every other living body near the player keeps its place: the chasers' cells go around it.
        var asking = t_surroundAsking ??= [];
        asking.Clear();
        var askerList = t_surroundAskers ??= [];
        askerList.Clear();
        for (int i = 0; i < askers.Count; i++)
        {
            var a = askers[i].Asker;
            asking.Add(a.Id);
            askerList.Add(a);
        }
        var occupied = t_surroundOccupied ??= [];
        occupied.Clear();
        var bodies = blockers.Bodies;
        for (int i = 0; i < bodies.Count; i++)
        {
            var b = bodies[i];
            if (!asking.Contains(b.Id) && Math.Max(Math.Abs(b.X - px), Math.Abs(b.Y - py)) < 64)
                occupied.Add((b.X, b.Y, b.Size));
        }
        long surroundAt = System.Diagnostics.Stopwatch.GetTimestamp();
        long allocationAt = GC.GetAllocatedBytesForCurrentThread();
        var slots = MonsterSurround.Assign(askerList, (px, py), occupied, Standable);
        player.Connection.Performance.Elapsed(LatencyPhase.Surround, surroundAt);
        player.Connection.Performance.SurroundAllocation(GC.GetAllocatedBytesForCurrentThread() - allocationAt);
        foreach (var (asker, m, d) in askers)
        {
            // A full surround (every ring taken): aim at the player and queue behind the others, as before.
            (int X, int Y) to = slots.TryGetValue(asker.Id, out var slot) ? slot : (px, py);
            // Standing in its cell already: it waits there for the swing (no order, no new path).
            if ((asker.X, asker.Y) == to) { m.LastTarget = to; continue; }
            // The repath budget and the three-cell change rule apply; the native budget can end a path short of its cell,
            // so the same cell is retried after arrival on the bounded retry cadence, and a walk still under way is
            // ordered again on the chase cadence (MonsterAiCadence.TryChase). A walk at its leg's end is still on its
            // way: ordered on, not retried as an arrival.
            // A leg only continues immediately when the monster actually reached its leg cell (or is still walking).
            // If a body/wall stopped it short of m.Leg, clear m.Leg so it backs off on NextChaseRetryAt instead of
            // restarting the blocked walk clip every 200 ms in place.
            bool walkingNow = now < m.Walk.ArrivesAt;
            bool onLeg = m.Leg is { } legCell && (walkingNow || (asker.X, asker.Y) == legCell);
            if (!onLeg && m.Leg is not null) m.Leg = null;
            if (!LockstepReorderDue(player, plan, m, cadence, now)
                || !cadence.TryChase(m, to, now, player, retryAfterArrival: !walkingNow && !onLeg, walking: walkingNow || onLeg))
                continue;
            m.LastTarget = to;
            m.SwingGeneration = null;
            var before = m.Walk.Save();
            var from = PlaceMove(plan, m, to, now);
            plan.MoveLegs.Add((asker.Id, m, NextPlannedAction(m), from, double.IsNaN(plan.FrameStart) ? CutToLeg(m, to, now, before) : to));
        }
    }

    /// <summary>A player's fighting minion attacks the nearest enemy, or moves toward it. Returns true when it handled the
    /// monster's pass; false when the monster is not a fighting minion or has no target.</summary>
    static bool PlanMonsterMinionTarget(in MonsterPlanStep step, bool still)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        var (px, py) = step.PlayerAt;
        // The player's fighting minions attack his enemies near them; with none they follow him.
        if (!(player.Minions.Fights(id) || m.FightsForPlayers) || m.Attack is null) return false;
        if (MinionTargetLocked(player, id, m, at, (px, py), now, chooseAkoyaSkill: true) is not { } target)
        {
            if (m.AlliedCombatAnchor is null) return false;
            var home = m.SpawnAnchor;
            if (!still && Dist(at, home) > 2
                && (m.LastTarget != home || now >= m.Walk.ArrivesAt && now >= m.NextChaseRetryAt))
            {
                m.NextChaseRetryAt = now + 0.5;
                m.LastTarget = home;
                m.SwingGeneration = null;
                plan.Moves.Add((id, m, NextPlannedAction(m), PlaceMove(plan, m, home, now), home, "minion returns to its tower"));
            }
            return true;
        }
        var ma = m.Attack!;
        // A lockstep client takes no Move within 2 cells (07 §6), so a minion that near its approach cell gets its
        // attack aimed at the target instead. A melee (pathing) attack walks up on the client (0x141e9afc0), as a melee
        // leg that short does (PlaceLockstepLeg), and swings in the frame it gets there (07 §6): the estimate walks the
        // same walk-up and times the swing from its end. An in-place one (skill_is_non_pathing) plays where the minion
        // stands, once its walk has ended.
        bool walkUp = !still && !target.InReach && !double.IsNaN(plan.FrameStart) && !LockstepTakesMove((mx, my), target.Approach);
        // Stand, then act, as a hostile monster does (below): an in-place action waits for the walk's end.
        if ((target.InReach || walkUp) && StandsToAct(ma) && m.Walk.Moving(now)) return true;
        if (target.InReach || walkUp)
        {
            double begins = now;
            if (!ma.InPlace)
            {
                (int X, int Y) stop = walkUp ? target.Approach : (mx, my);
                m.Walk.Order(stop.X, stop.Y, now);
                if (walkUp) begins = Math.Max(now, m.Walk.ArrivesAt);
            }
            if (m.Variety?.Row == AkoyaSpiritVariety && m.Kit.Count > 1) BossKits.Consume(m, ma, begins);
            ma = BeastAttackTiming(player, id, m, ma, now);
            var repeats = BeastMeleeSequence(player, id, m, ma, begins);
            double seconds = repeats?.Seconds ?? (m.AlliedMinion || m.TemporarilyAllied ||
                m.BlightTowerDamageMore is not null && ma.Spell
                ? MonsterBuffedSkillSeconds(m, ma, ma.Seconds) : ma.Seconds);
            m.BusyUntil = begins + seconds;
            m.LastTarget = null;
            // Instance allies rotate their combat kits. Player summons and
            // temporarily allied enemies keep their existing cooldown rules.
            if (m.Variety?.Id == Game.EinharMonsterType || m.Kit.Count > 1 && AllyNpc(player, id, m))
                BossKits.Consume(m, ma, begins);
            var attack = new PlayerMinions.Attack(id, m, (mx, my), target.Id, target.Monster, target.At,
                begins + seconds * (ma.Release?.Fraction ?? .5))
                { TemporaryAllyUntil = m.TemporarilyAllied ? m.TemporaryAllyUntil : null, Repeats = repeats, AcceptedAttack = ma };
            player.Minions.Attacks[id] = attack;
            plan.MinionSwings.Add(attack);
        }
        // A new path when the target moved, else again after arriving short, at most twice a second.
        else if (!still && (m.LastTarget is not { } last || Math.Abs(last.X - target.Approach.X) + Math.Abs(last.Y - target.Approach.Y) >= 3
            || now >= m.Walk.ArrivesAt && now >= m.NextChaseRetryAt))
        {
            m.NextChaseRetryAt = now + 0.5;
            m.LastTarget = target.Approach;
            m.SwingGeneration = null;
            plan.Moves.Add((id, m, NextPlannedAction(m), PlaceMove(plan, m, target.Approach, now),
                target.Approach, $"minion chases monster 0x{target.Id:x}"));
        }
        return true;
    }

    /// <summary>A melee monster's chase: steady-walker reorder, far-off leg, or the attack aimed at the player. Returns
    /// true when it handled the monster; false when the monster is not a melee chaser and the caller should try the
    /// negative-footprint/surround path.</summary>
    static bool PlanMonsterMeleeChase(in MonsterPlanStep step, double distance, bool inReach, bool crowdedPack,
        bool playerMoving)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        var (px, py) = step.PlayerAt;
        if (m.Hostile && m.Attack is { InPlace: false } melee)
        {
            // Standing in reach of a melee skill that is still on cooldown must wait (or let BossKits switch) rather
            // than queueing a lockstep walk-up chase that would swing on arrival regardless of cooldown.
            if (inReach && (!BossKits.Ready(m, melee, now) || !SummonReadyLocked(player, id, m, melee, now)
                || (m.Kit.Count == 0 && !MonsterAiCadence.Due(now, m.CooldownReadyAt))))
                return true;
            // A steady walker (MonsterMovement.ReorderSeconds): while it is on its way it is ordered again at most this
            // often, as an order restarts its walk clip (live, Izaro: every 200 ms he walked in steps).
            bool steady = m.Movement.ReorderSeconds is not null;
            if (m.Movement.ReorderSeconds is double every && now < m.Walk.ArrivesAt && !cadence.ChaseOverdue(m, now, every - MonsterAiCadence.AttackChaseSeconds, player))
            {
                // Between orders the client's walk-up follows the player by itself: so does the estimate, or an order's
                // from cell would put it back (live; a lockstep client's estimate has StepWalkUp).
                if (!player.Connection.LockstepClient && m.LastTarget is { } aimed && Math.Abs(aimed.X - px) + Math.Abs(aimed.Y - py) >= MonsterAiCadence.TargetChangeCells)
                {
                    var followed = m.Walk.Approach(px, py, melee.Range - 1, now, LivingCollision.PlayerSize);
                    m.LastTarget = (px, py);
                    if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) follows from {followed.Here} to {followed.Stop}, arrives in {followed.At - now:0.000} s, speed {m.Walk.Speed:0.#}, player ({px}, {py}) (t={now:0.000})");
                }
                return true;
            }
            // A blocked melee chase (TakeLockstepChase / WalkUpEnds failed to reach) backs off on NextChaseRetryAt
            // while the player stands still — in normal packs as well as crowded packs — so blocked monsters do not
            // restart their walk clip in place every 200 ms.
            if (!playerMoving && m.Walk.Reached && !m.Walk.ReachedGoal
                && (m.LastTarget is null || (!player.Connection.LockstepClient && m.LastTarget == step.PlayerAt))
                && !MonsterAiCadence.Due(now, m.NextChaseRetryAt)) return true;
            double chaseStagger = crowdedPack ? (id % 6) * MonsterAiCadence.StepSeconds : 0;
            if (!LockstepReorderDue(player, plan, m, cadence, now) || !cadence.TryAttackChase(m, now, player, chaseStagger)) return true;
            // Keep distant chases short for the client's shared search budget (07 §5).
            // For a stationary player in a crowded Predictive area, switch to the
            // actor's chase before a leg can enter the nearby resync radius. A Move
            // into that pack can stall only on the client, changing a charge into a bash.
            // The attack still checks its actual reach. Lockstep places each leg at its gate.
            double chaseRange = melee.Range - 1;
            if (crowdedPack && !playerMoving && !player.Connection.LockstepClient)
                chaseRange = Math.Max(chaseRange, ResyncRadius);
            ((int X, int Y) Here, (int X, int Y) Stop, double At)? approach = null;
            if (!steady && distance > chaseRange + LegCells)
            {
                (int X, int Y) leg = (px, py), start = at;
                bool placed = !double.IsNaN(plan.FrameStart);
                if (!placed)
                {
                    approach = m.Walk.Approach(px, py, melee.Range - 1, now, LivingCollision.PlayerSize);
                    leg = m.Walk.Ahead(now, LegCells / m.Walk.Speed);
                    // As in PlaceLockstepLeg, keep the attack walk-up when the client would refuse the Move.
                    placed = LockstepTakesMove(start, leg);
                    if (placed) start = m.Walk.Order(leg.X, leg.Y, now);
                }
                if (placed)
                {
                    if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) chase leg from {start} to {leg}: player ({px}, {py}) {distance:0.0} away (t={now:0.000})");
                    m.LastTarget = null;
                    m.SwingGeneration = null;
                    plan.Legs.Add((id, m, NextPlannedAction(m), start, leg));
                    return true;
                }
            }
            (int X, int Y) here;
            if (double.IsNaN(plan.FrameStart))
            {
                // If the path yielded no separate leg, the walk-up is already installed.
                var walk = approach ?? m.Walk.Approach(px, py, melee.Range - 1, now, LivingCollision.PlayerSize);
                here = walk.Here;
                // A failed Predictive search keeps LastTarget. Rate-limit only retries of that same
                // stationary goal, never the first attempt at a changed target or a partial leg.
                if (!playerMoving && !player.Connection.LockstepClient && m.Walk.Reached && !m.Walk.ReachedGoal)
                    m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) chase walk from {walk.Here} to {walk.Stop}, arrives in {walk.At - now:0.000} s, speed {m.Walk.Speed:0.#}, "
                    + $"reached goal {m.Walk.ReachedGoal}, player ({px}, {py}) {distance:0.0} away (t={now:0.000})");
            }
            else
            {
                // A lockstep client's walk is placed when the order goes out (LockstepOrderFrom).
                here = at;
                if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) chase from {here}, placed at the gate: player ({px}, {py}) {distance:0.0} away (t={now:0.000})");
            }
            m.LastTarget = (px, py);
            m.SwingGeneration = null;
            plan.Chases.Add((id, m, NextPlannedAction(m), here, (px, py)));
            return true;
        }
        // A boss with an in-place ranged or spell attack selected out of its reach walks toward the player with a
        // Move (never a chase attack: its skill does not path, so the client would not close the distance). Stop inside
        // its reach, with room for Move admission (within 2 cells is refused in both modes).
        if (m.Hostile && !m.ContentFollows && m.Attack is { InPlace: true } inPlace && (inPlace.Ranged || inPlace.Spell)
            && !inReach && distance > inPlace.Range && BossKits.IsBossLike(m)
            && m.Variety is not { MovementSpeed: 0 } and not { Immobile: true })
        {
            double stopRange = Math.Max(0, inPlace.Range - 4.0);
            double f = distance > 0 ? stopRange / distance : 0;
            (int X, int Y) to = ((int)Math.Round(px + (mx - px) * f), (int)Math.Round(py + (my - py) * f));
            int size = LivingCollision.Size(m);
            if (!LockstepTakesMove((mx, my), to)
                || !player.Layout.WalkableFor(to.X, to.Y, Math.Max(0, size))
                || player.Barrier.Contains(to)
                || (size >= 0 && !m.Movement.ThroughBodies
                    && GameServer.Core.World.ClientPathfinder.ObjectBlocks(player.MonsterBlockers(id), to.X, to.Y, size + 1, size + 4)))
                to = (px, py);
            bool walkingNow = now < m.Walk.ArrivesAt;
            bool onLeg = m.Leg is { } legCell && (walkingNow || (mx, my) == legCell);
            if (!onLeg && m.Leg is not null) m.Leg = null;
            if (!LockstepReorderDue(player, plan, m, cadence, now)
                || !cadence.TryChase(m, to, now, player, retryAfterArrival: !walkingNow && !onLeg, walking: walkingNow || onLeg))
                return true;
            m.LastTarget = to;
            m.SwingGeneration = null;
            var before = m.Walk.Save();
            var from = PlaceMove(plan, m, to, now);
            plan.MoveLegs.Add((id, m, NextPlannedAction(m), from,
                double.IsNaN(plan.FrameStart) ? CutToLeg(m, to, now, before) : to));
            return true;
        }
        return false;
    }

    const ushort TricksterModHash = 14869; // Mods[33232]: MonsterModFleeing
    const int TricksterFrostWall = 1029;
    static readonly Store<SpawnedMonster, TricksterCycle> TricksterCycles = new();
    static readonly IReadOnlyDictionary<uint, int> TricksterFleeStats = new Dictionary<uint, int>
    {
        [Stat.BaseMovementVelocityPlusPct] = 200,
        [Stat.EvasionRatingPlusPct] = 1000,
        [Stat.AvoidDamagePct] = 75,
    };
    sealed class TricksterCycle { public double NextFlee, FleeUntil, NextWall; }

    static void PlanTricksterFlee(in MonsterPlanStep step)
    {
        var (player, id, m, plan, cadence, now, at, target) = step;
        var mods = m.Mods.Mods;
        int index = 0;
        while (index < mods.Count && mods[index].Hash != TricksterModHash) index++;
        if (index == mods.Count) return;
        var cycle = TricksterCycles.GetValue(m, _ => new());
        if (!m.Hostile || !m.Aggro)
        {
            // A converted monster drops the flight's stats at once.
            if (cycle.FleeUntil > 0 && !m.Hostile) EndTricksterFlight(m, cycle, now);
            return;
        }
        bool FleeFromPlayer()
        {
            int size = Math.Max(0, LivingCollision.Size(m));
            m.FleeTo = MonsterFlee.Point(at, target,
                (x, y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y)), AreaRng(player));
            return m.Fleeing = m.FleeTo is not null;
        }
        if (now >= cycle.NextFlee && !m.Busy(now) && !cadence.SwingPending(m)
            && !MonsterImmobile(m) && !m.Walk.MovementBlocked(now) && FleeFromPlayer())
        {
            cycle.NextFlee = now + 8;
            cycle.FleeUntil = now + 4;
            cycle.NextWall = now;
            m.SetTemporaryStats(MapStatMonsters.TricksterSource, TricksterFleeStats);
        }
        if (cycle.FleeUntil <= 0) return;
        if (now >= cycle.NextWall)
        {
            cycle.NextWall = now + 1.5;
            (plan.TricksterWalls ??= []).Add((id, m, at, target));
        }
        if (m.FleeTo is null && now >= m.Walk.ArrivesAt) FleeFromPlayer();
    }

    // An interrupted leap can be above a gap. Follow the remaining line to its first legal landing.
    internal static (int X, int Y) GroundedMonsterCell(SpawnedMonster m, (int X, int Y) at,
        (int X, int Y)? landing = null)
    {
        if (!landing.HasValue && !m.Walk.Slides || m.Walk.Floor(at.X, at.Y)) return at;
        foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(at, landing ?? m.Walk.Destination))
            if (m.Walk.Floor(cell.X, cell.Y)) return cell;
        // A barrier can close on the landing during flight. Search back toward takeoff as a fallback.
        foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(at, m.Walk.Position(0)))
            if (m.Walk.Floor(cell.X, cell.Y)) return cell;
        return at;
    }

    internal static void InterruptMonsterWalk(SpawnedMonster m, double now, bool stopImmediately = false)
    {
        var walk = m.Walk;
        void Stop()
        {
            if (stopImmediately) walk.StopAt(now);
            else walk.Cancel(now);
        }
        if (!walk.Slides && walk.DisplacementAction is null) { Stop(); return; }
        InterruptMonsterTravel(m, now, Stop);
    }

    // Death also commits the corpse clock when it stops the walk. Keep the original landing
    // until the stop frame's last step has been checked, even if the frame began on the bank.
    static void InterruptMonsterTravel(SpawnedMonster m, double now, Action stop)
    {
        var walk = m.Walk;
        int? action = walk.DisplacementAction;
        if (walk.Slides)
        {
            var here = walk.Position(now);
            var landing = walk.Destination;
            var ground = GroundedMonsterCell(m, here);
            stop();
            bool overGap = ground != here;
            if (!overGap) ground = GroundedMonsterCell(m, walk.Destination, landing);
            if (overGap || ground != walk.Destination)
            {
                walk.Teleport(ground.X, ground.Y, now);
                if (action is int leap) MonsterSkills.TravelStopped(m, leap, now, placed: true);
                if (m.Binding is { } binding)
                    binding.Area.Delta.Add(binding.Id, MonsterPositionCorrection(binding.Id, m, ground));
                return;
            }
        }
        else stop();
        if (action is int owner) MonsterSkills.TravelStopped(m, owner, now);
    }

    internal static bool HasLockstepViewer(Player player) =>
        player.Connection.LockstepClient || player.Frames.Players().Any(p => p.Connection.LockstepClient);

    // All viewers share this stop. A Lockstep client rejects a Move onto its own cell (07 §6).
    static void StopHeldMonster(in MonsterPlanStep step, string reason)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var ground = GroundedMonsterCell(m, at);
        int action = NextPlannedAction(m);
        if (ground != at || HasLockstepViewer(player))
        {
            m.Walk.Teleport(ground.X, ground.Y, now);
            m.KnockbackPending = ground;
        }
        else plan.Moves.Add((id, m, action, PlaceMove(plan, m, ground, now), ground, reason));
        CancelMonsterAction(player.Area, m, cadence);
    }

    static void EndTricksterFlight(SpawnedMonster m, TricksterCycle cycle, double now)
    {
        cycle.FleeUntil = 0;
        m.RemoveTemporaryStats(MapStatMonsters.TricksterSource);
        m.FleeTo = null;
        MonsterBrains.SetFleeing(m, false, now);
    }

    /// <summary>Ends a flight whose time is up, or one whose monster is no longer Hostile (converted). Asked before the
    /// targeting gate, which skips a monster that lost its target and stands outside its notice range.</summary>
    static void EndExpiredTricksterFlight(SpawnedMonster m, double now)
    {
        if (TricksterCycles.TryGetValue(m, out var cycle) && cycle.FleeUntil > 0
            && (!m.Hostile || now >= cycle.FleeUntil))
            EndTricksterFlight(m, cycle, now);
    }

    /// <summary>The state-only gate of a planning pass: frozen/pinned, held by a Bear Trap, or fleeing. Returns true when
    /// the caller must skip the rest of this monster's pass. <paramref name="action"/> is the action factor the later
    /// phases also read.</summary>
    static bool PlanMonsterStateOnly(in MonsterPlanStep step, out double action)
    {
        var (player, id, m, plan, cadence, now, at, _) = step;
        var (mx, my) = at;
        action = Pinned(m, now) ? 0 : MonsterActionFactor(m, now);
        if (action == 0)
        {
            if (now < m.Walk.ArrivesAt || m.LastTarget is not null)
                StopHeldMonster(step, "is frozen");
            else if (m.SwingGeneration == m.ActionGeneration && m.Attack is { InPlace: true })
            {
                // No walk to stop. Invalidate the pending contacts even if the monster thaws before the next cue.
                NextPlannedAction(m);
                CancelMonsterAction(player.Area, m, cadence);
            }
            m.ClientSwingAt = null;
            m.LastTarget = null;
            return true;
        }
        // Held by a Bear Trap: its walk or chase stops, once; it may still attack where it stands. A predictive client
        // stops on a Move onto its own cell, as a freeze's; a lockstep client takes none, so it gets a knockback's
        // teleport onto that cell (live 2026-11-19: without one it walked its whole leg at the slowed speed).
        if (BearTrapHoldStarts(m, now))
        {
            bool walking = now < m.Walk.ArrivesAt || m.LastTarget is not null;
            Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) held by a Bear Trap at ({mx}, {my})"
                + (walking ? $", its walk to {m.Walk.Destination} stopped" : ""));
            if (walking) StopHeldMonster(step, "is held by a Bear Trap");
            m.ClientSwingAt = null;
            m.LastTarget = null;
            return true;
        }
        PlanTricksterFlee(step);
        // Fleeing (MonsterFlee): once a started swing ends, it walks to its flee point and does nothing else until that
        // walk ends, there or short of it; then it chases again.
        if (m.Fleeing)
        {
            if (m.Busy(now) || cadence.SwingPending(m)) return true;
            if (m.FleeTo is { } flee)
            {
                m.FleeTo = m.LastTarget = null;
                m.SwingGeneration = null;
                m.ClientSwingAt = null;
                plan.Moves.Add((id, m, NextPlannedAction(m), PlaceMove(plan, m, flee, now), flee, "flees"));
                return true;
            }
            if (now < m.Walk.ArrivesAt) return true;
            MonsterBrains.SetFleeing(m, false, now);
        }
        return false;
    }
}

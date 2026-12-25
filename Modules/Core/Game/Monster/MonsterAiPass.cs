/// <summary>One player's AI pass over the monsters near them. It owns the per-pass setup and the ordered phase calls;
/// <c>PlanMonsterAi</c> is a thin facade over it.</summary>
public static partial class Game
{
    internal static bool InPlanningRange((int X, int Y) player, (int X, int Y) cell, int body)
    {
        long dx = cell.X - player.X, dy = cell.Y - player.Y, reach = WakeZoneCorner + 16 + GameArea.WalkSlack + body;
        return dx * dx + dy * dy <= reach * reach;
    }

    internal static class MonsterAiPass
    {
        public static MonsterAiPlan Run(Player player, MonsterAiCadence cadence, double now) =>
            Run(player, cadence, now, clocked: true, think: null);

        /// <summary>The pass's clock and filter. The legacy path clocks itself with <see cref="MonsterAiCadence"/>;
        /// the area-owned path lets the scheduler name the brains that think this frame and reads the player's active
        /// state directly.</summary>
        internal static MonsterAiPlan Run(Player player, MonsterAiCadence cadence, double now, bool clocked,
            Func<uint, SpawnedMonster, bool>? think)
        {
            var plan = new MonsterAiPlan();
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null) return plan;
            // The instance's ailments and walks are stepped once, by the connection that runs them (SharedMonsters.cs);
            // each monster's AI runs on its target player's connection (MonsterTargetsLocked).
            bool runner = IsMonsterRunner(player);
            // In an instance the area presents them, to every player (MonsterAilmentSystem.cs).
            if (!player.Paused && runner && !AreaRunsGame(player))
            {
                if (CollectAreaAilmentChangesLocked(player, now, plan) is { } ailments) plan.Ailments.AddRange(ailments);
            }
            bool active = player.AiEnabled && !player.Paused && player.PlayerLife > 0;
            if (clocked)
            {
                if (!cadence.TryBeginStep(now, active)) return plan;
            }
            else if (!active) return plan;
            // Before any order replaces a walk: its steps since the last pass would go unchecked.
            if (runner) StepWalkers(player, now);
            var sample = player.Area.Driven && player.Instance is { } instance
                && AreaWalks.TryGetValue(instance.World, out var walks) && walks.Sample.Frame == player.Area.Frame
                && walks.Sample.Version == player.Area.MonstersVersion
                && walks.Sample.MotionRevision == player.Area.MonsterMotionRevision
                && walks.Sample.DeadRevision == player.Area.DeadMonstersRevision ? walks.Sample : null;
            using var blockers = player.BeginPlanningBlockers(now, sample?.Revision, sample?.Changing);
            if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } sending) plan.FrameStart = Math.Min(now, sending.Start);
            var (px, py) = player.Walk.Position(now);
            // Entry protection: hostile monsters neither chase nor swing while the player stands protected on the arrival cell.
            bool protectedEntry = InGracePeriod(player);
            bool hasRampageWeapons = CurrentRampageWork && player.StandingRampageWorld is { Actors.Count: > 0 };
            var activity = Activities.GetOrCreateValue(player.Area);
            if (activity.Frame != player.Area.Frame || activity.Version != player.Area.MonstersVersion || !player.Area.Driven)
                activity.Refresh(player, now);
            bool crowdedPack = player.Area.Driven && activity.Living > 16;
            bool playerMoving = player.Walk.Moving(now);
            var bandit = BanditChoices.In(player);
            bool banditHeld = bandit is not null && BanditChoices.Held(player, bandit);
            // Camp guards and the bandit leader wait until the kill/help decision; both are evaluated before the think
            // filter so Budgeted LOD cannot leave either unheld on a skipped frame. Once decided, release held guards.
            (int X, int Y)? banditLeaderAnchor = null;
            if (bandit is not null)
            {
                if (banditHeld)
                {
                    foreach (var bm in player.Area.Monsters.Values)
                        if (bm.Hostile && bm.Variety?.Id == bandit.Variety)
                        {
                            banditLeaderAnchor = bm.SpawnAnchor;
                            break;
                        }
                }
                else if (HeldBanditGuards.TryGetValue(player.Area, out var heldGuards) && heldGuards.Count > 0)
                {
                    foreach (var guard in heldGuards) guard.EntranceGrace = false;
                    heldGuards.Clear();
                }
            }
            var frame = new Frame(player, plan, cadence, now, runner, protectedEntry, hasRampageWeapons, crowdedPack,
                playerMoving, (px, py));
            // Only the monsters in the grid cells around the player: one beyond the wake zone sleeps on this client and
            // gets no order, and one that targets another player acts on that player's pass. The query is a Euclid
            // radius, so it must reach the square's corner (WakeZoneCorner), not just its half-side.
            var candidates = bandit is not null
                ? player.Area.MonstersNear((px, py), WakeZoneCorner + 16).Select(pair => (pair.Key, pair.Value)).ToList()
                : activity.Awake;
            foreach (var (id, m) in candidates)
            {
                if (bandit is null)
                {
                    if (!player.Area.Grid.TryGet(new(id), out var cell, out int body)) continue;
                    if (!InPlanningRange((px, py), cell, body)) continue;
                }
                if (bandit is not null && m.Hostile)
                {
                    if (m.Variety?.Id == bandit.Variety)
                    {
                        m.EntranceGrace = banditHeld
                            && player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) && origin.Object.HasDialogue;
                        if (m.EntranceGrace)
                        {
                            MonsterBrains.SetAggro(m, false);
                            continue;
                        }
                    }
                    else if (banditHeld && banditLeaderAnchor is { } campCenter
                        && IsBanditCampGuard(bandit, m, campCenter))
                    {
                        m.EntranceGrace = true;
                        MonsterBrains.SetAggro(m, false);
                        HeldBanditGuards.GetOrCreateValue(player.Area).Add(m);
                        continue;
                    }
                }
                if (m.Asleep || think is not null && !think(id, m)) continue;
                frame.PlanOne(id, m);
            }
            PlanMonsterSurround(player, plan, cadence, now, (px, py), blockers, frame.Askers, frame.DecoyChasers);
            return plan;
        }

        /// <summary>One player's pass state and the per-monster phase chain. It is a ref struct so a frame allocates
        /// nothing; the phases read and write the world only through it and <see cref="MonsterPlanStep"/>.</summary>
        ref struct Frame
        {
            readonly Player player;
            readonly MonsterAiPlan plan;
            readonly MonsterAiCadence cadence;
            readonly double now;
            readonly bool runner;
            readonly bool traitors;
            readonly bool protectedEntry;
            readonly bool hasRampageWeapons;
            readonly bool crowdedPack;
            readonly bool playerMoving;
            readonly (int X, int Y) playerAt;
            double noticeFactor;
            public List<(MonsterSurround.Asker Asker, SpawnedMonster M, double D)>? Askers;
            public List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)>? DecoyChasers;
            List<EntityId>? rivalNear;

            // The acting player's stealth-reduced notice range, one stat lookup for the whole pass (as before).
            public double NoticeFactor() =>
                double.IsNaN(noticeFactor) ? noticeFactor = PlayerNoticeRangeFactor(player, now) : noticeFactor;

            public Frame(Player player, MonsterAiPlan plan, MonsterAiCadence cadence, double now, bool runner,
                bool protectedEntry, bool hasRampageWeapons, bool crowdedPack, bool playerMoving,
                (int X, int Y) playerAt)
            {
                this.player = player;
                traitors = MapModsOf(player)?.Get(Stat.MapContainsXAdditionalPacksOnTheirOwnTeam) > 0;
                this.plan = plan;
                this.cadence = cadence;
                this.now = now;
                this.runner = runner;
                this.protectedEntry = protectedEntry;
                this.hasRampageWeapons = hasRampageWeapons;
                this.crowdedPack = crowdedPack;
                this.playerMoving = playerMoving;
                this.playerAt = playerAt;
                noticeFactor = double.NaN;
                Askers = null;
                DecoyChasers = null;
                rivalNear = null;
            }

            bool AttackRival(uint id, SpawnedMonster m, (int X, int Y) at, double distance)
            {
                if (!m.Hostile || m.Attack is not { } attack || attack.Damage.IsZero || attack.Summon is not null) return false;
                bool traitor = MapScarabPacks.IsTraitor(m.Variety);
                double best = Math.Min(distance, Math.Max(4, attack.Range) + 2);
                SpawnedMonster? rival = null;
                uint target = 0;
                var area = player.Area;
                double atNow = now;
                var sight = player.Layout.Sight;
                if (area.Driven)
                {
                    rivalNear ??= [];
                    rivalNear.Clear();
                    area.Grid.Near(at, (int)Math.Ceiling(best) + GameArea.WalkSlack, rivalNear);
                    for (int i = 0; i < rivalNear.Count; i++)
                    {
                        uint otherId = rivalNear[i].Value;
                        if (otherId == id || !area.Monsters.TryGetValue(otherId, out var other)) continue;
                        CheckCandidate(otherId, other);
                    }
                }
                else
                {
                    foreach (var (otherId, other) in area.Monsters)
                        if (otherId != id) CheckCandidate(otherId, other);
                }

                void CheckCandidate(uint otherId, SpawnedMonster other)
                {
                    if (other.WorldHidden || !MinionMayTarget(other) || !MonsterAttackCanReach(other, attack)
                        || traitor == MapScarabPacks.IsTraitor(other.Variety)) return;
                    var cell = other.Walk.Position(atNow);
                    double reach = Dist(at, cell);
                    if (reach >= best || sight is not null && !GameServer.Core.World.ClientPathfinder.LineBelow(at, cell, sight, 1)) return;
                    best = reach;
                    rival = other;
                    target = otherId;
                }
                if (rival is null) return false;
                var aim = rival.Walk.Position(now);
                m.BusyUntil = now + Math.Max(.1, MonsterBuffedSkillSeconds(m, attack, attack.Seconds));
                player.Minions.OutputQueue.Add(new(GameServer.Core.Protocol.Instance.InstanceProtocol.ActionStarted(
                    id, at.X, at.Y, aim.X, aim.Y, attack.SkillId, m.NextSequence(), player.MonsterOrderFlags,
                    targetObjectId: target), null, id, m, WorldId: id));
                ScriptedAllyHitLocked(player, id, m, target, rival, attack, now, AreaRng(player), projectile: attack.Projectile is not null);
                return true;
            }

            public void PlanOne(uint id, SpawnedMonster m)
            {
                EndExpiredTricksterFlight(m, now);
                if (!MonsterPlanEligible(new(player, id, m, plan, cadence, now, (0, 0), playerAt), protectedEntry)) return;
                var (mx, my) = m.Walk.Position(now);
                if ((m.Target is null ? runner : ReferenceEquals(m.Target, player))
                    && MonsterSkills.SampleArcticTrail(m, (mx, my), now) is > 0 and var trailSeconds)
                    (plan.ArcticTrails ??= []).Add((id, (mx, my), trailSeconds));
                double d = Math.Sqrt((double)(mx - playerAt.X) * (mx - playerAt.X) + (double)(my - playerAt.Y) * (my - playerAt.Y));
                // The stealth-reduced notice range is needed only for a hostile monster that has not noticed the
                // player yet and is inside the raw notice range. An aggroed crowd must not pay for a stat build every
                // pass (PerfBench planner: 262 KB/step against upstream's 80 KB when it did).
                // A closed door hides the player entirely (factor 0) until it opens, whichever side of it either stands on.
                double playerNoticeFactor = m.Hostile && !m.Aggro && d <= MonsterNoticeRange(m)
                    ? DoorSides.Separated(player, playerAt, (mx, my)) ? 0 : NoticeFactor() : 1;
                // Leash, target ownership, aggro, and the brain mirror.
                var step = new MonsterPlanStep(player, id, m, plan, cadence, now, (mx, my), playerAt);
                var targetPhase = PlanMonsterTarget(step, runner, d, playerNoticeFactor);
                if (targetPhase.Skip) return;
                // Engaged: a slow idle LOD deadline must not delay the next decision. The scheduler reschedules it.
                if (m.Aggro) MonsterBrains.Wake(m, now);
                var decoy = targetPhase.Decoy;
                PlanMonsterKitChoice(step, d);
                if (PlanMonsterBossBarAndLeash(step, d, decoy)) return;
                if (PlanMonsterStateOnly(step, out double action)) return;
                // A swing that has only just been ordered: the client's monster has not begun it while the player is out of
                // reach, it walks after the player until it can (07 §5), so the chase goes on and the swing is off.
                // A lockstep client needs no 0x1ac to begin, so it can't be called off: it would stand through the swing.
                // Nor is a swing at a Decoy or ordinary totem: the player's distance says nothing about it.
                if (decoy is null && !HasActiveOrdinaryTotemSwing(m) && !player.Connection.LockstepClient && m.Attack is { InPlace: false } ordered && m.SwingGeneration == m.ActionGeneration
                    && now - m.SwingOrderedAt < SwingOrderSeconds && d > ordered.Range)
                {
                    m.BusyUntil = now;
                    m.ActionGeneration++;
                    CancelMonsterAction(player.Area, m, cadence);
                }
                if (player.Minions.Attacks.TryGetValue(id, out var pendingMinion))
                {
                    if (ReferenceEquals(pendingMinion.Monster, m) && (player.Minions.Fights(id) || m.FightsForPlayers)
                        && TemporaryAllyAttackCurrent(pendingMinion, now))
                    { plan.MinionSwings.Add(pendingMinion); return; }
                    player.Minions.Attacks.Remove(id);
                }
                if (!m.Aggro || (!MonsterAiCadence.Due(now, m.BusyUntil) || m.HasUnshownSwing)
                    || cadence.SwingPending(m)) return;
                if (m.Variety?.Row == 4760 && d <= m.AggroRange && MapVaultMechanism.HideDue(player, id, now)) return;
                // Totems, statues, vines and the like (MovementSpeed 0) never walk: the estimate's minimum speed must not
                // move them, so they get no chase. Neither does a type the client never walks (Pathfinding immobile),
                // whatever its speed column says: the client would only hop it to each order's from cell.
                bool still = MonsterImmobile(m) || m.Walk.MovementBlocked(now);
                if (traitors && AttackRival(id, m, (mx, my), d)) return;
                if (PlanMonsterMinionTarget(step, still)) return;
                var decoyChasers = DecoyChasers;
                if (PlanMonsterSpecialActions(step, d, action, decoy,
                    hasRampageWeapons, still, ref decoyChasers))
                {
                    DecoyChasers = decoyChasers;
                    return;
                }
                DecoyChasers = decoyChasers;
                // Ranged backoff, LOS, stand-then-act, and the swing order.
                var abilityPhase = PlanMonsterRangedAndSwing(step, d, action, still);
                if (abilityPhase.Handled) return;
                bool inReach = abilityPhase.InReach;
                bool blockedShot = abilityPhase.BlockedShot;
                if (still) return;
                if (PlanMonsterMeleeChase(step, d, inReach, crowdedPack, playerMoving)) return;
                if (PlanMonsterSurroundCandidate(step, d, blockedShot) is { } asker)
                    (Askers ??= []).Add((asker, m, d));
            }
        }
    }
}

/// <summary>One monster's slot in an AI pass. The planner phases read and write only through this context, so they can
/// be extracted from <c>PlanMonsterAi</c> without passing a dozen locals.</summary>
readonly record struct MonsterPlanStep(
    Player Player,
    uint Id,
    SpawnedMonster Monster,
    Game.MonsterAiPlan Plan,
    MonsterAiCadence Cadence,
    double Now,
    (int X, int Y) At);

readonly record struct MonsterTargetPhaseResult(
    bool Skip,
    (Player Owner, TotemState.Totem Source, double Until)? Decoy);

public static partial class Game
{
    /// <summary>Leash, target ownership, aggro acquisition, and the brain mirror. Returns <c>Skip</c> when the caller must
    /// continue to the next monster; otherwise <c>Decoy</c> is the decoy the later branches use.</summary>
    static MonsterTargetPhaseResult PlanMonsterTarget(in MonsterPlanStep step, bool runner, double distance)
    {
        var (player, id, m, plan, cadence, now, at) = step;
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
                double bestDist = MonsterNoticeRange(m);
                foreach (var peer in player.Frames.Players())
                {
                    if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
                    double pd = Dist((mx, my), peer.Walk.Position(now));
                    if (pd <= bestDist) { bestDist = pd; reaggroTarget = peer; }
                }
            }
            if (reaggroTarget is not null)
            {
                MonsterBrains.SetReturningHome(m, false, now);
                MonsterBrains.SetTarget(m, reaggroTarget);
                if (!ReferenceEquals(reaggroTarget, player))
                {
                    MonsterBrains.SetAggro(m, true);
                    m.LastTarget = null;
                    AlertPackLocked(reaggroTarget, m, (mx, my), now);
                    return new(true, null);
                }
                // Fall through to normal aggro/combat on this player.
            }
            else if (homeDist <= 6 || (m.Walk.Reached && !m.Walk.ReachedGoal && m.LastTarget == m.SpawnAnchor))
            {
                MonsterBrains.SetReturningHome(m, false, now);
                m.LastTarget = null;
                return new(true, null);
            }
            else
            {
                if (now < m.BusyUntil || cadence.SwingPending(m)) return new(true, null);
                bool onLeg = m.Leg is not null;
                if (LockstepReorderDue(player, plan, m, cadence, now)
                    && cadence.TryChase(m, m.SpawnAnchor, now, retryAfterArrival: now >= m.Walk.ArrivesAt && !onLeg, walking: now < m.Walk.ArrivesAt || onLeg))
                {
                    m.LastTarget = m.SpawnAnchor;
                    m.SwingGeneration = null;
                    var beforeHome = m.Walk.Save();
                    var fromHome = PlaceMove(plan, m, m.SpawnAnchor, now);
                    plan.MoveLegs.Add((id, m, NextPlannedAction(m), fromHome, double.IsNaN(plan.FrameStart) ? CutToLeg(m, m.SpawnAnchor, now, beforeHome) : m.SpawnAnchor));
                }
                return new(true, null);
            }
        }
        // One player at a time: the instance's monster acts for whoever it targets, on that one's connection.
        if (m.Hostile && !MonsterTargetsLocked(player, id, m, (mx, my), distance, now)) return new(true, null);
        if (m.TemporarilyAllied && !TemporaryAllyDriverLocked(player, id, m, (mx, my), now)) return new(true, null);
        if (!MonsterSummonMayAct(player, m, now)) return new(true, null);
        var decoy = DecoyTarget(m, now);
        if (m.Hostile && decoy is null && !(m.TauntedUntil > now && m.TauntingPlayerId == player.Id)
            && GolemEnemyOrderLocked(player, id, m, now, distance)) return new(true, null);
        if (!m.Aggro && distance <= MonsterNoticeRange(m))
        {
            MonsterBrains.SetAggro(m, true);
            MonsterBrains.SetReturningHome(m, false, now);
            m.LastTarget = null;
            AlertPackLocked(player, m, (mx, my), now);
        }
        // Stage 1 mirror: the new brain records what the existing planner just decided. It never writes to the monster
        // or changes an order; later stages replace it with the authoritative transitions.
        if (MonsterAiNextEnabled) MonsterBrainObservation.Observe(m, now);
        return new(false, decoy);
    }

    /// <summary>The state-only gate of a planning pass: frozen/pinned, held by a Bear Trap, or fleeing. Returns true when
    /// the caller must skip the rest of this monster's pass. <paramref name="action"/> is the action factor the later
    /// phases also read.</summary>
    static bool PlanMonsterStateOnly(in MonsterPlanStep step, out double action)
    {
        var (player, id, m, plan, cadence, now, at) = step;
        var (mx, my) = at;
        action = Pinned(m, now) ? 0 : MonsterActionFactor(m, now);
        if (action == 0)
        {
            if (now < m.Walk.ArrivesAt || m.LastTarget is not null)
            {
                // A lockstep client takes no Move onto the walker's own cell (07 §6), so nothing stops it: no stop is
                // sent, any order still at the gate is dropped, and the estimate keeps its walk as the client's monster
                // does, a chase's walk-up with its goal test (no is_frozen stop for the player, 07 §5; a monster's
                // freeze is not traced).
                if (player.Connection.LockstepClient) NextPlannedAction(m);
                else plan.Moves.Add((id, m, NextPlannedAction(m), PlaceMove(plan, m, (mx, my), now), (mx, my), "is frozen"));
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
            if (walking)
            {
                if (!player.Connection.LockstepClient)
                    plan.Moves.Add((id, m, NextPlannedAction(m), PlaceMove(plan, m, (mx, my), now), (mx, my), "is held by a Bear Trap"));
                else
                {
                    NextPlannedAction(m);
                    m.Walk.Teleport(mx, my, now);
                    m.KnockbackPending = (mx, my);
                }
            }
            m.ClientSwingAt = null;
            m.LastTarget = null;
            return true;
        }
        // Fleeing (MonsterFlee): once a started swing ends, it walks to its flee point and does nothing else until that
        // walk ends, there or short of it; then it chases again.
        if (m.Fleeing)
        {
            if (now < m.BusyUntil || cadence.SwingPending(m)) return true;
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

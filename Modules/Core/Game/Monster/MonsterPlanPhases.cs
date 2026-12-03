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

public static partial class Game
{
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

/// <summary>Everything a target selector needs for one acting player. It is a value so selectors stay cheap on the AI
/// hot path.</summary>
readonly record struct MonsterTargetContext(
    Player Player,
    uint MonsterId,
    SpawnedMonster Monster,
    (int X, int Y) At,
    double Distance,
    double Now);

/// <summary>Whether the acting player owns this monster for the current AI pass. The legacy implementation reproduces
/// <c>MonsterTargetsLocked</c> exactly; later selectors replace parts of it behind <c>Game_AI_NEXT</c>.</summary>
interface ITargetSelector
{
    bool ShouldActFor(in MonsterTargetContext context);
}

public static partial class Game
{
    /// <summary>The current target-ownership rule, extracted verbatim so the behavior can be frozen and compared while
    /// the new perception/target-selector path is built.</summary>
    /// <summary>A minimal nearest-player selector. It keeps the incumbent target unless the candidate is closer by
    /// <see cref="TargetMargin"/>, so two players standing side by side do not make the monster flip.</summary>
    internal sealed class NearestTargetSelector : ITargetSelector
    {
        public static readonly NearestTargetSelector Instance = new();

        public bool ShouldActFor(in MonsterTargetContext context)
        {
            if (context.Player.Closed || context.Player.LeavingArea || context.Player.PlayerLife == 0) return false;
            double reach = context.Monster.Aggro ? context.Monster.AggroRange : MonsterNoticeRange(context.Monster);
            if (context.Distance > reach) return false;
            if (context.Monster.Target is { } incumbent && !ReferenceEquals(incumbent, context.Player)
                && context.Distance + TargetMargin >= Dist(context.At, incumbent.Walk.Position(context.Now)))
                return false;
            context.Monster.Target = context.Player;
            return true;
        }
    }

    internal sealed class LegacyTargetSelector : ITargetSelector
    {
        public static readonly LegacyTargetSelector Instance = new();

        public bool ShouldActFor(in MonsterTargetContext context)
        {
            var (player, id, m, at, d, now) = context;

            (double Distance, bool Taunted) TargetPriority(Player owner, double distance)
            {
                if (m.Attack is null || InTown(owner) || InGracePeriod(owner)) return (distance, false);
                var minion = GolemTargetLocked(owner, id, m, at, now, distance);
                double best = minion.G is null ? distance : Math.Min(distance, minion.Distance);
                bool taunted = minion.G is not null && minion.G.Taunts.GetValueOrDefault(id) > now;
                if (owner.Companion is { } comp && CompanionAliveInArea(owner, comp)
                    && !comp.Monster.Invulnerable && comp.Monster.Effects[Stat.BaseCannotBeDamaged] == 0)
                {
                    double compDist = Dist(at, comp.Monster.Walk.Position(now));
                    if (compDist <= m.AggroRange)
                    {
                        if (compDist < best) best = compDist;
                        if (IsTauntedByPlayerCompanion(owner, m, now)) taunted = true;
                    }
                }
                return (best, taunted);
            }
            var forcedOwner = DecoyTarget(m, now)?.Owner;
            if (forcedOwner is null && m.TauntedUntil > now && m.TauntingPlayerId is uint source)
            {
                var taunter = source == player.Id ? player : player.Instance.Player(source);
                if (taunter is not null && TargetLive(taunter, player) && ReferenceEquals(taunter.Area, player.Area)
                    && !InGracePeriod(taunter)) forcedOwner = taunter;
            }
            if (forcedOwner is not null)
            {
                if (!ReferenceEquals(player, forcedOwner)) return false;
                if (!ReferenceEquals(m.Target, player))
                {
                    (m.LastTarget, m.SwingGeneration) = (null, null);
                    m.ActionGeneration++;
                    if (double.IsPositiveInfinity(m.BusyUntil) && !(m.ScriptHeld && m.EntranceGrace)) (m.BusyUntil, m.ScriptHeld) = (now, false);
                    m.Target = player;
                }
                return true;
            }
            var candidate = TargetPriority(player, d);
            var t = m.Target;
            bool live = TargetLive(t, player);
            if (live && ReferenceEquals(t, player))
            {
                if (!m.Aggro && candidate.Distance > MonsterNoticeRange(m)) m.Target = null; // gave up: free for whoever comes
                return true;
            }
            // In its reach, or still chasing (the AI gives up beyond its leash range).
            double reach = Math.Max(1, !m.Aggro ? MonsterNoticeRange(m) : live ? m.AggroRange : MonsterLeashRange(m));
            if (player.PlayerLife == 0 || candidate.Distance > reach) return false;
            if (live)
            {
                var there = t!.Walk.Position(now);
                double dt = Math.Sqrt((double)(at.X - there.X) * (at.X - there.X) + (double)(at.Y - there.Y) * (at.Y - there.Y));
                var incumbent = TargetPriority(t, dt);
                if (incumbent.Taunted || (!candidate.Taunted && candidate.Distance + TargetMargin >= incumbent.Distance)) return false;
            }
            // From another player: what it did for that one ends (its next pass orders after this one).
            if (t is not null)
            {
                (m.LastTarget, m.SwingGeneration) = (null, null);
                m.ActionGeneration++;
                if (double.IsPositiveInfinity(m.BusyUntil) && !(m.ScriptHeld && m.EntranceGrace)) (m.BusyUntil, m.ScriptHeld) = (now, false);
            }
            m.Target = player;
            return true;
        }
    }
}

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
    /// <summary>The effective distance and taunt state of a candidate, including a golem/summon or a player companion
    /// that is closer than the player. Extracted from the legacy rule so every selector scores the same way.</summary>
    static class MonsterTargetPriority
    {
        public static (double Distance, bool Taunted) Of(in MonsterTargetContext context)
        {
            var (owner, id, m, at, distance, now) = context;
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
    }

    /// <summary>Changes the acting player exactly as the legacy rule did: clears the old walk-up, bumps the action
    /// generation once, and drops an infinite script hold unless entrance grace owns it.</summary>
    static void ChangeTarget(SpawnedMonster m, Player player, double now, bool forceReset = false, uint id = 0)
    {
        if (ReferenceEquals(m.Target, player)) return;
        // The legacy rule reset the generation only when it was replacing a target, except in the forced
        // decoy/taunt branch, which also reset a monster that had none.
        if (forceReset || m.Target is not null)
        {
            (m.LastTarget, m.SwingGeneration) = (null, null);
            m.ActionGeneration++;
            if (MonsterAiNextEnabled) ExecutorFor(player.Area).CancelOwned(m);
            if (double.IsPositiveInfinity(m.BusyUntil) && !(m.ScriptHeld && m.EntranceGrace))
                (m.BusyUntil, m.ScriptHeld) = (now, false);
        }
        m.Target = player;
        MonsterAiTrace.Record(player, id, now, "target",
            forceReset ? $"0x{player.Id:x} forced" : $"0x{player.Id:x}");
    }

    /// <summary>Forces the acting player when a decoy totem owns the monster. It mirrors the first branch of the legacy
    /// rule; the legacy selector stays in charge until the composite is wired.</summary>
    internal sealed class DecoyTargetSelector : ITargetSelector
    {
        public static readonly DecoyTargetSelector Instance = new();

        public bool ShouldActFor(in MonsterTargetContext context)
        {
            if (DecoyTarget(context.Monster, context.Now) is not { } decoy
                || !ReferenceEquals(decoy.Owner, context.Player)) return false;
            ChangeTarget(context.Monster, context.Player, context.Now, forceReset: true, context.MonsterId);
            return true;
        }
    }

    /// <summary>Forces the acting player when a taunt names them, even out of reach. It keeps the legacy liveness,
    /// area, and grace checks.</summary>
    internal sealed class TauntTargetSelector : ITargetSelector
    {
        public static readonly TauntTargetSelector Instance = new();

        public bool ShouldActFor(in MonsterTargetContext context)
        {
            if (context.Monster.TauntedUntil <= context.Now || context.Monster.TauntingPlayerId is not uint source)
                return false;
            var taunter = source == context.Player.Id ? context.Player : context.Player.Instance.Player(source);
            if (taunter is null || !ReferenceEquals(taunter, context.Player)) return false;
            if (!TargetLive(taunter, context.Player) || !ReferenceEquals(taunter.Area, context.Player.Area)
                || InGracePeriod(taunter)) return false;
            ChangeTarget(context.Monster, context.Player, context.Now, forceReset: true, context.MonsterId);
            return true;
        }
    }

    /// <summary>Runs selectors in priority order; the first that accepts owns the pass.</summary>
    internal sealed class CompositeTargetSelector(params ITargetSelector[] selectors) : ITargetSelector
    {
        public bool ShouldActFor(in MonsterTargetContext context)
        {
            foreach (var selector in selectors)
                if (selector.ShouldActFor(context)) return true;
            return false;
        }
    }

    /// <summary>The new path's selector order: decoy, taunt, then the priority-aware nearest rule.</summary>
    internal static readonly ITargetSelector DefaultTargetSelector = new CompositeTargetSelector(
        DecoyTargetSelector.Instance, TauntTargetSelector.Instance, NearestTargetSelector.Instance);

    /// <summary>A minimal nearest-player selector. It keeps the incumbent target unless the candidate is closer by
    /// <see cref="TargetMargin"/>, so two players standing side by side do not make the monster flip.</summary>
    internal sealed class NearestTargetSelector : ITargetSelector
    {
        public static readonly NearestTargetSelector Instance = new();

        public bool ShouldActFor(in MonsterTargetContext context)
        {
            if (context.Player.Closed || context.Player.LeavingArea || context.Player.PlayerLife == 0) return false;
            var candidate = MonsterTargetPriority.Of(context);
            var incumbentTarget = context.Monster.Target;
            bool live = TargetLive(incumbentTarget, context.Player);
            double reach = Math.Max(1, !context.Monster.Aggro
                ? MonsterNoticeRange(context.Monster)
                : live ? context.Monster.AggroRange : MonsterLeashRange(context.Monster));
            if (candidate.Distance > reach) return false;
            if (live && ReferenceEquals(incumbentTarget, context.Player))
            {
                if (!context.Monster.Aggro && candidate.Distance > MonsterNoticeRange(context.Monster))
                    context.Monster.Target = null; // gave up: free for whoever comes
                return true;
            }
            if (live && incumbentTarget is { } incumbent)
            {
                double dt = Dist(context.At, incumbent.Walk.Position(context.Now));
                var prior = MonsterTargetPriority.Of(context with { Player = incumbent, Distance = dt });
                if (prior.Taunted || (!candidate.Taunted && candidate.Distance + TargetMargin >= prior.Distance))
                    return false;
            }
            ChangeTarget(context.Monster, context.Player, context.Now, id: context.MonsterId);
            return true;
        }
    }

    internal sealed class LegacyTargetSelector : ITargetSelector
    {
        public static readonly LegacyTargetSelector Instance = new();

        public bool ShouldActFor(in MonsterTargetContext context)
        {
            var (player, id, m, at, d, now) = context;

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
                ChangeTarget(m, player, now, forceReset: true, id);
                return true;
            }
            var candidate = MonsterTargetPriority.Of(context);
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
                var incumbent = MonsterTargetPriority.Of(context with { Player = t!, Distance = dt });
                if (incumbent.Taunted || (!candidate.Taunted && candidate.Distance + TargetMargin >= incumbent.Distance)) return false;
            }
            // From another player: what it did for that one ends (its next pass orders after this one).
            ChangeTarget(m, player, now, id: id);
            return true;
        }
    }
}

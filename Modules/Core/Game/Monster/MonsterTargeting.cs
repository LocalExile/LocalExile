/// <summary>Everything a target selector needs for one acting player. It is a value so selectors stay cheap on the AI
/// hot path.</summary>
readonly record struct MonsterTargetContext(
    Player Player,
    uint MonsterId,
    SpawnedMonster Monster,
    (int X, int Y) At,
    double Distance,
    double Now,
    double NoticeFactor = 1);

/// <summary>The result of one selector: <c>Accept</c> owns the pass, <c>Reject</c> stops the chain (another player
/// owns the taunt/decoy), and <c>Pass</c> tries the next selector.</summary>
internal enum TargetDecision { Pass, Reject, Accept }

/// <summary>Whether the acting player owns this monster for the current AI pass. The selectors are ordered by priority:
/// decoy, taunt, then the priority-aware nearest rule.</summary>
interface ITargetSelector
{
    TargetDecision Evaluate(in MonsterTargetContext context);
}

public static partial class Game
{
    /// <summary>The effective distance and taunt state of a candidate, including a golem/summon or a player companion
    /// that is closer than the player. Extracted from the legacy rule so every selector scores the same way.</summary>
    static class MonsterTargetPriority
    {
        public static (double Distance, bool Taunted) Of(in MonsterTargetContext context)
        {
            var (owner, id, m, at, distance, now, noticeFactor) = context;
            double noticeRange = Math.Max(1, MonsterNoticeRange(m));
            // Stealth hides the player from the notice, not their golem or companion: keep scoring those.
            double playerDistance = !m.Aggro && noticeFactor != 1 && distance > noticeRange * noticeFactor
                ? double.PositiveInfinity
                : distance;
            if (m.Attack is null || InTown(owner) || InGracePeriod(owner)) return (playerDistance, false);
            var minion = GolemTargetLocked(owner, id, m, at, now, distance);
            double best = minion.G is null ? playerDistance : Math.Min(playerDistance, minion.Distance);
            bool taunted = minion.G is not null && minion.G.Taunts.GetValueOrDefault(id) > now;
            // A low-life monster on its blast leaves a companion and an observed ally alone (GolemEnemyOrderLocked), so
            // neither their distance nor a companion's taunt brings it to their owner.
            bool onBlast = OnLowLifeSuicideLocked(owner, m);
            if (!onBlast && owner.Companion is { } comp && CompanionAliveInArea(owner, comp)
                && !comp.Monster.Invulnerable && comp.Monster.Effects[Stat.BaseCannotBeDamaged] == 0)
            {
                double compDist = Dist(at, comp.Monster.Walk.Position(now));
                if (compDist <= m.AggroRange && EnemyCanReachAlly(owner, id, m, comp.Monster, compDist, now))
                {
                    if (compDist < best) best = compDist;
                    if (IsTauntedByPlayerCompanion(owner, m, now)) taunted = true;
                }
            }
            if (!onBlast && !taunted) ClosestObservedAlly(owner, id, m, at, now, ref best);
            if (MonsterCanTargetOrdinaryTotem(m))
            {
                double totemDist = ClosestLivingTotemDistanceLocked(owner, at, now);
                if (double.IsFinite(totemDist) && totemDist <= (m.Aggro ? MonsterEngagementLeash(m, now) : noticeRange))
                    best = Math.Min(best, totemDist);
            }
            return (best, taunted);
        }
    }

    /// <summary>A change of target replaces the chase. An in-place swing already playing keeps its
    /// contact and aim, even if the other player steps closer during the wind-up.</summary>
    static void ChangeTarget(SpawnedMonster m, Player player, double now, bool forceReset = false, uint id = 0)
    {
        if (ReferenceEquals(m.Target, player)) return;
        // The legacy rule reset the generation only when it was replacing a target, except in the forced
        // decoy/taunt branch, which also reset a monster that had none.
        if (forceReset || m.Target is not null)
        {
            m.LastTarget = null;
            // AI runs before the contact wait. A Predictive charge can change targets
            // on the very frame its recovery expires, with its landing still pending.
            if (m.SwingGeneration != m.ActionGeneration || m.Attack is not { InPlace: true }
                || !double.IsFinite(m.BusyUntil) || now >= m.BusyUntil && (forceReset || !MonsterSkills.TravelPending(m)))
            {
                m.ActionGeneration++;
                CancelMonsterAction(player.Area, m);
            }
            if (m.BusyUntil is double.PositiveInfinity or AllySwingHold && !(m.ScriptHeld && (m.EntranceGrace || DistantMemory.IsShielded(m))))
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

        public TargetDecision Evaluate(in MonsterTargetContext context)
        {
            if (DecoyTarget(context.Monster, context.Now) is not { } decoy) return TargetDecision.Pass;
            // Another player's decoy owns the monster: do not fall through to taunt or nearest.
            if (!ReferenceEquals(decoy.Owner, context.Player)) return TargetDecision.Reject;
            ChangeTarget(context.Monster, context.Player, context.Now, forceReset: true, context.MonsterId);
            return TargetDecision.Accept;
        }
    }

    /// <summary>Forces the acting player when a taunt names them, even out of reach. It keeps the legacy liveness,
    /// area, and grace checks.</summary>
    internal sealed class TauntTargetSelector : ITargetSelector
    {
        public static readonly TauntTargetSelector Instance = new();

        public TargetDecision Evaluate(in MonsterTargetContext context)
        {
            if (context.Monster.TauntedUntil <= context.Now || context.Monster.TauntingPlayerId is not uint source)
                return TargetDecision.Pass;
            var taunter = source == context.Player.Id ? context.Player : context.Player.Instance.Player(source);
            if (taunter is null || !TargetLive(taunter, context.Player) || !ReferenceEquals(taunter.Area, context.Player.Area))
                return TargetDecision.Pass;
            // A taunter in entry grace is ignored as the base rule did: its claim does not own the monster, so another
            // player's pass may still reach the nearest rule. Check this before the foreign-owner reject.
            if (InGracePeriod(taunter)) return TargetDecision.Pass;
            // Another live player's taunt owns the monster: do not fall through to the nearest rule.
            if (!ReferenceEquals(taunter, context.Player)) return TargetDecision.Reject;
            ChangeTarget(context.Monster, context.Player, context.Now, forceReset: true, context.MonsterId);
            return TargetDecision.Accept;
        }
    }

    /// <summary>Runs selectors in priority order; the first that accepts owns the pass.</summary>
    internal sealed class CompositeTargetSelector(params ITargetSelector[] selectors) : ITargetSelector
    {
        public TargetDecision Evaluate(in MonsterTargetContext context)
        {
            foreach (var selector in selectors)
            {
                var decision = selector.Evaluate(context);
                if (decision != TargetDecision.Pass) return decision;
            }
            return TargetDecision.Pass;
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

        public TargetDecision Evaluate(in MonsterTargetContext context)
        {
            if (context.Player.Closed || context.Player.LeavingArea || context.Player.PlayerLife == 0)
                return TargetDecision.Pass;
            var candidate = MonsterTargetPriority.Of(context);
            var incumbentTarget = context.Monster.Target;
            bool live = TargetLive(incumbentTarget, context.Player);
            // The incumbent keeps the pass even past its reach: the leash phase needs it to give up and walk home.
            if (live && ReferenceEquals(incumbentTarget, context.Player))
            {
                if (!context.Monster.Aggro && candidate.Distance > MonsterNoticeRange(context.Monster))
                {
                    context.Monster.Target = null; // gave up: free for whoever comes
                    if (MonsterBrains.Find(context.Monster) is { } brain) brain.Target = null;
                }
                return TargetDecision.Accept;
            }
            // The base rule's reach: a non-aggro monster notices at MinAgroRange; a chase reaches AggroRange while its
            // target lives and MonsterLeashRange (AggroRange with a real MinAgroRange, else twice it) once it does not.
            double reach = !context.Monster.Aggro ? Math.Max(1, MonsterNoticeRange(context.Monster))
                : Math.Max(1, live ? context.Monster.AggroRange : MonsterEngagementLeash(context.Monster, context.Now));
            if (candidate.Distance > reach) return TargetDecision.Pass;
            if (live && incumbentTarget is { } incumbent)
            {
                double noticeRange = Math.Max(1, MonsterNoticeRange(context.Monster));
                double dt = Dist(context.At, incumbent.Walk.Position(context.Now));
                double incumbentFactor = context.Monster.Aggro || dt > noticeRange
                    ? 1 : PlayerNoticeRangeFactor(incumbent, context.Now);
                var prior = MonsterTargetPriority.Of(context with
                {
                    Player = incumbent,
                    Distance = dt,
                    NoticeFactor = incumbentFactor,
                });
                if (prior.Taunted || (!candidate.Taunted && candidate.Distance + TargetMargin >= prior.Distance))
                    return TargetDecision.Pass;
            }
            ChangeTarget(context.Monster, context.Player, context.Now, id: context.MonsterId);
            return TargetDecision.Accept;
        }
    }
}

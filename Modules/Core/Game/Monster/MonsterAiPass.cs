/// <summary>One player's AI pass over the monsters near them. It owns the per-pass setup and the ordered phase calls;
/// <c>PlanMonsterAi</c> is a thin facade over it.</summary>
public static partial class Game
{
    static class MonsterAiPass
    {
        public static MonsterAiPlan Run(Player player, MonsterAiCadence cadence, double now)
        {
            var plan = new MonsterAiPlan();
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null) return plan;
            // The instance's ailments and walks are stepped once, by the connection that runs them (SharedMonsters.cs);
            // each monster's AI runs on its target player's connection (MonsterTargetsLocked).
            bool runner = IsMonsterRunner(player);
            // In an instance the area presents them, to every player (MonsterAilmentSystem.cs).
            if (!player.Paused && runner && !AreaRunsGame(player))
            {
                var ailments = AreaAilmentChangesReadOnlyLocked(player, now);
                if (ailments.Count > 0) plan.Ailments.AddRange(ailments);
            }
            if (!cadence.TryBeginStep(now, player.AiEnabled && !player.Paused && player.PlayerLife > 0)) return plan;
            // Before any order replaces a walk: its steps since the last pass would go unchecked.
            if (runner) StepWalkers(player, now);
            using var blockers = player.BeginMonsterBlockerFrame(now);
            if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } sending) plan.FrameStart = Math.Min(now, sending.Start);
            var (px, py) = player.Walk.Position(now);
            // Entry protection: hostile monsters neither chase nor swing while the player stands protected on the arrival cell.
            bool protectedEntry = InGracePeriod(player);
            bool hasRampageWeapons = CurrentRampageWork && player.StandingRampageWorld is { Actors.Count: > 0 };
            List<(MonsterSurround.Asker Asker, SpawnedMonster M, double D)>? askers = null;
            var living = player.Area.SyncLivingMonsters();
            bool crowdedPack = player.Area.Driven && living.Count > 16;
            bool playerMoving = player.Walk.Moving(now);
            List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)>? decoyChasers = null;
            var bandit = BanditChoices.In(player);
            bool banditHeld = bandit is not null && BanditChoices.Held(player, bandit);
            // Only the monsters in the grid cells around the player: one beyond the wake zone sleeps on this client and
            // gets no order, and one that targets another player acts on that player's pass. The query is a Euclid
            // radius, so it must reach the square's corner (WakeZoneCorner), not just its half-side.
            foreach (var (id, m) in player.Area.MonstersNear((px, py), WakeZoneCorner + 16))
            {
                if (!MonsterPlanEligible(new(player, id, m, plan, cadence, now, (0, 0)), bandit, banditHeld, protectedEntry)) continue;
                var (mx, my) = m.Walk.Position(now);
                double d = Math.Sqrt((double)(mx - px) * (mx - px) + (double)(my - py) * (my - py));
                // Leash, target ownership, aggro, and the brain mirror.
                var targetPhase = PlanMonsterTarget(new(player, id, m, plan, cadence, now, (mx, my)), runner, d);
                if (targetPhase.Skip) continue;
                var decoy = targetPhase.Decoy;
                PlanMonsterKitChoice(new(player, id, m, plan, cadence, now, (mx, my)), d);
                if (PlanMonsterBossBarAndLeash(new(player, id, m, plan, cadence, now, (mx, my)), d, decoy)) continue;
                if (PlanMonsterStateOnly(new(player, id, m, plan, cadence, now, (mx, my)), out double action)) continue;
                // A swing that has only just been ordered: the client's monster has not begun it while the player is out of
                // reach, it walks after the player until it can (07 §5), so the chase goes on and the swing is off.
                // A lockstep client needs no 0x1ac to begin, so it can't be called off: it would stand through the swing.
                // Nor is a swing at a Decoy Totem: the player's distance says nothing about it.
                if (decoy is null && !player.Connection.LockstepClient && m.Attack is { InPlace: false } ordered && m.SwingGeneration == m.ActionGeneration
                    && now - m.SwingOrderedAt < SwingOrderSeconds && d > ordered.Range)
                {
                    m.BusyUntil = now;
                    m.SwingGeneration = null;
                    m.ActionGeneration++;
                }
                if (player.Minions.Attacks.TryGetValue(id, out var pendingMinion))
                {
                    if (ReferenceEquals(pendingMinion.Monster, m) && (player.Minions.Fights(id) || m.FightsForPlayers)
                        && TemporaryAllyAttackCurrent(pendingMinion, now))
                    { plan.MinionSwings.Add(pendingMinion); continue; }
                    player.Minions.Attacks.Remove(id);
                }
                if (!m.Aggro || !MonsterAiCadence.Due(now, m.BusyUntil) || cadence.SwingPending(m)) continue;
                // Totems, statues, vines and the like (MovementSpeed 0) never walk: the estimate's minimum speed must not
                // move them, so they get no chase. Neither does a type the client never walks (Pathfinding immobile),
                // whatever its speed column says: the client would only hop it to each order's from cell.
                bool still = MonsterImmobile(m) || m.Walk.MovementBlocked(now);
                if (PlanMonsterMinionTarget(new(player, id, m, plan, cadence, now, (mx, my)), still)) continue;
                if (PlanMonsterSpecialActions(new(player, id, m, plan, cadence, now, (mx, my)), d, action, decoy,
                    hasRampageWeapons, ref decoyChasers)) continue;
                // Ranged backoff, LOS, stand-then-act, and the swing order.
                var abilityPhase = PlanMonsterRangedAndSwing(new(player, id, m, plan, cadence, now, (mx, my)), d, action, still);
                if (abilityPhase.Handled) continue;
                bool inReach = abilityPhase.InReach;
                bool blockedShot = abilityPhase.BlockedShot;
                if (still) continue;
                if (PlanMonsterMeleeChase(new(player, id, m, plan, cadence, now, (mx, my)), d, inReach, crowdedPack, playerMoving)) continue;
                if (PlanMonsterSurroundCandidate(new(player, id, m, plan, cadence, now, (mx, my)), d, blockedShot) is { } asker)
                    (askers ??= []).Add((asker, m, d));
            }
            PlanMonsterSurround(player, plan, cadence, now, (px, py), blockers, askers, decoyChasers);
            return plan;
        }
    }
}

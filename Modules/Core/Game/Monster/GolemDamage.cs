using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static bool HasGolemIncomingHit(List<GolemState.Incoming> hits, uint enemyId, int generation)
    {
        for (int i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            if (h.Enemy == enemyId && h.Generation == generation) return true;
        }
        return false;
    }

    static readonly Func<MonsterAttack, bool> AllyAttackExecutable = static attack =>
        attack.Use is null && attack.Summon is null
        && (attack.Projectile is not null || attack.AreaRadius <= 0 || MonsterStormOrb(attack.Effect));

    static bool AllyNonMeleeAttackExecutable(MonsterAttack attack) =>
        AllyAttackExecutable(attack) && (!MonsterAttackIsMelee(attack) || attack.AreaRadius > 0);

    static bool HasLiveClientSwing(Player player, SpawnedMonster enemy) =>
        enemy.ClientSwingAt is not null
        && player.Connection.LockstepClient
        && ReferenceEquals(enemy.Target, player)
        && enemy.ClientSwingAction == enemy.ActionGeneration
        && enemy.SwingGeneration is null
        && enemy.Aggro;

    static bool EnemyCanReachAlly(Player player, uint id, SpawnedMonster enemy, SpawnedMonster target,
        double distance, double now, bool lowLifeSuicide = false)
    {
        bool meleeReachable = MonsterFlight.IsMeleeReachable(target);
        if (lowLifeSuicide)
            return enemy.Attack is { } blast && (meleeReachable || MonsterAttackCanReach(target, blast));
        Func<MonsterAttack, bool> usable = meleeReachable ? AllyAttackExecutable : AllyNonMeleeAttackExecutable;
        if (enemy.Kit.Count == 0
            || (enemy.Variety?.Row == AkoyaSpiritVariety && player.Minions.Fights(id))
            || HasLiveClientSwing(player, enemy))
            return enemy.Attack is { } current && usable(current);
        if (StagedAttack.HeldGeneral(enemy)) return false;
        double readyAt = AllyOrderReadyAt(player, now);
        var context = new MonsterAbilityContext(player, id, enemy, readyAt, distance,
            Usable: usable, CachedAreaLists: true);
        var slots = enemy.KitReadyAtSlot;
        bool useSlots = slots is not null && slots.Length == enemy.Kit.Count;
        var cdGroups = enemy.KitCooldownGroupReadyAt;
        for (int i = 0; i < enemy.Kit.Count; i++)
        {
            var entry = enemy.Kit[i];
            if (entry.ContinuationOnly) continue;
            if (entry.TriggerThreshold > 0)
            {
                if (enemy.KitDamageTaken.GetValueOrDefault(entry.Effect) < entry.TriggerThreshold
                    || entry.Attack.Range < distance)
                    continue;
                if (entry.CooldownSeconds > 0)
                {
                    double used = useSlots ? slots![i] : enemy.KitReadyAt.GetValueOrDefault(entry.Effect);
                    if (used > readyAt
                        || (entry.CooldownGroup > 0 && cdGroups is not null
                            && cdGroups.GetValueOrDefault(entry.CooldownGroup) > readyAt))
                        continue;
                }
            }
            if (!MonsterAbilityPolicies.Allows(enemy, entry.Effect)) continue;
            if (entry.MinRange > 0 && distance < entry.MinRange) continue;
            if (BossKits.SkillUsable(context, entry.Attack)) return true;
        }
        return false;
    }

    static double AllyOrderReadyAt(Player player, double now) =>
        player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame
            ? Math.Min(now, frame.Start)
            : now;

    static bool TryChooseAllyAttackLocked(Player player, uint id, SpawnedMonster enemy, SpawnedMonster target,
        double distance, double now, bool lowLifeSuicide, out MonsterAttack attack)
    {
        attack = enemy.Attack!;
        if (enemy.ClientSwingAt is not null && !HasLiveClientSwing(player, enemy))
            enemy.ClientSwingAt = null;
        if (enemy.Kit.Count > 0 && !lowLifeSuicide
            && !(enemy.Variety?.Row == AkoyaSpiritVariety && player.Minions.Fights(id))
            && enemy.ClientSwingAt is null)
        {
            var usable = MonsterFlight.IsMeleeReachable(target) ? AllyAttackExecutable : AllyNonMeleeAttackExecutable;
            double readyAt = AllyOrderReadyAt(player, now);
            if (MonsterAbilitySelection.Select(
                new(player, id, enemy, readyAt, distance, Usable: usable, CachedAreaLists: true)) is not { } chosen)
                return false;
            attack = chosen;
            return true;
        }
        return (lowLifeSuicide || AllyAttackExecutable(attack)) && MonsterAttackCanReach(target, attack);
    }

    static void CommitAllyOrderLocked(Player player, SpawnedMonster enemy, (int X, int Y) here, double now,
        MonsterAttack attack)
    {
        if (!enemy.Aggro)
        {
            MonsterBrains.SetAggro(enemy, true);
            MonsterBrains.SetReturningHome(enemy, false, now);
            AlertPackLocked(player, enemy, here, now);
        }
        if (enemy.Attack?.SkillId != attack.SkillId) enemy.ClientChase = null;
        enemy.Attack = attack;
    }

    static bool GolemEnemyOrderLocked(Player player, uint id, SpawnedMonster enemy, double now, double ownerDistance)
    {
        if (!enemy.Hostile || enemy.Attack is null || InTown(player) || InGracePeriod(player)) return false;
        if (HasGolemIncomingHit(player.Golems.IncomingHits, id, enemy.ActionGeneration)
            || HasCompanionIncomingHit(player, id, enemy.ActionGeneration)) return true;
        if (enemy.Busy(now) || MonsterActionFactor(enemy, now) == 0) return false;
        var here = enemy.Walk.Position(now);
        var golem = GolemTargetLocked(player, id, enemy, here, now, ownerDistance);
        bool golemTaunted = golem.G is not null && golem.G.Taunts.GetValueOrDefault(id) > now;
        double bestOtherDistance = golem.G is not null ? Math.Min(ownerDistance, golem.Distance) : ownerDistance;
        // A low-life monster on its blast leaves a companion alone: the companion's hit has no blast branch, so the blast
        // would land on it as an ordinary hit, again and again, and never explode. It goes for a golem or the player.
        bool lowLifeSuicide = OnLowLifeSuicideLocked(player, enemy);
        if (!lowLifeSuicide
            && CompanionEnemyOrderLocked(player, id, enemy, here, now, bestOtherDistance, golemTaunted)) return true;
        if (golem.G is null) return false;
        if (!TryChooseAllyAttackLocked(player, id, enemy, golem.G.Monster, golem.Distance, now, lowLifeSuicide,
            out var attack))
            return false;
        var to = golem.G.Monster.Walk.Position(now);
        double reach = attack.Range + LivingCollision.Size(golem.G.Monster);
        if (golem.Distance > reach)
        {
            if (MonsterImmobile(enemy)) return false;
            double factor = golem.Distance > 0 ? Math.Max(1, attack.Range - 1) / golem.Distance : 0;
            var aim = ((int)Math.Round(to.X + (here.X - to.X) * factor), (int)Math.Round(to.Y + (here.Y - to.Y) * factor));
            if (enemy.LastTarget is { } old && (Dist(old, to) < 5 || Dist(old, aim) < 5) && now < enemy.Walk.ArrivesAt)
            {
                CommitAllyOrderLocked(player, enemy, here, now, attack);
                return true;
            }
            if (now >= enemy.Walk.ArrivesAt && now < enemy.NextChaseRetryAt)
            {
                if (!golemTaunted) return false;
                CommitAllyOrderLocked(player, enemy, here, now, attack);
                return true;
            }
            if (player.Connection.LockstepClient)
            {
                if (!LockstepTakesMove(here, aim)) aim = to;
                if (!LockstepTakesMove(here, aim))
                {
                    if (golem.Distance <= reach + 2) goto SwingAtGolem;
                    enemy.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                    if (!golemTaunted) return false;
                    CommitAllyOrderLocked(player, enemy, here, now, attack);
                    return true;
                }
                if (InAreaFrame(player))
                {
                    CommitAllyOrderLocked(player, enemy, here, now, attack);
                    int gen = ++enemy.ActionGeneration;
                    enemy.LastTarget = to;
                    enemy.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                    player.Minions.OutputQueue.Add(new([], null, id, enemy, Action: gen, At: aim, WorldId: id));
                    return true;
                }
            }
            int generation = ++enemy.ActionGeneration; enemy.LastTarget = to;
            enemy.Walk.Order(aim.Item1, aim.Item2, now);
            if (enemy.Walk.Destination == here)
            {
                enemy.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                if (!golemTaunted) return false;
                CommitAllyOrderLocked(player, enemy, here, now, attack);
                return true;
            }
            CommitAllyOrderLocked(player, enemy, here, now, attack);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(id, here.X, here.Y, aim.Item1, aim.Item2,
                0x2909, NextMonsterMoveSequence(player, enemy), player.MonsterOrderFlags), null, id, enemy, Action: generation, WorldId: id));
            return true;
        }
    SwingAtGolem:
        if (enemy.Kit.Count > 0 && !BossKits.Ready(enemy, attack, AllyOrderReadyAt(player, now)))
        {
            if (!golemTaunted) return false;
            CommitAllyOrderLocked(player, enemy, here, now, attack);
            return true;
        }
        CommitAllyOrderLocked(player, enemy, here, now, attack);
        int action = ++enemy.ActionGeneration;
        enemy.LastTarget = null;
        var incoming = new GolemState.Incoming(id, enemy, golem.G, attack, action);
        player.Golems.IncomingHits.Add(incoming);
        HoldForGolemSwing(player, incoming);
        player.Minions.OutputQueue.Add(new([], null, id, enemy, PlayerMinions.OutputKind.GolemIncoming, Action: action));
        return true;
    }

    sealed class LivingTargetableMinionsCache
    {
        public GameArea? Area;
        public long Frame = -1;
        public int MonstersVersion = -1;
        public long MotionRevision = -1;
        public double Now = double.NaN;
        public int GolemCount, ReservationCount, SummonCount;
        public readonly List<(GolemState.Golem Golem, int X, int Y)> Entries = [];
    }
    static readonly RuleTable<Player, LivingTargetableMinionsCache> LivingTargetableMinions = new();

    // The monsters given an UnshownSwing, whose delegate is this module's code on a server object.
    static readonly RuleTable<SpawnedMonster, object> UnshownSwingHolders = new();

    // A hot reload unloads on its own thread while area ticks still run this module's code: the gate keeps a tick from
    // writing a delegate after the release went past its monster.
    static readonly object UnshownSwingGate = new();
    static bool unshownSwingsUnloaded;

    static void SetUnshownSwing(SpawnedMonster monster, Func<bool> holds)
    {
        lock (UnshownSwingGate)
        {
            if (unshownSwingsUnloaded) return;
            UnshownSwingHolders.AddOrUpdate(monster, monster);
            monster.UnshownSwing = holds;
        }
    }

    internal static void ReleaseUnshownSwingsOnUnload()
    {
        lock (UnshownSwingGate)
        {
            unshownSwingsUnloaded = true;
            foreach (var (monster, _) in UnshownSwingHolders) monster.UnshownSwing = null;
            UnshownSwingHolders.Clear();
        }
    }

    // A method of its own so that the order path allocates a closure only when it orders a swing.
    static void HoldForGolemSwing(Player player, GolemState.Incoming hit)
    {
        var area = player.Area;
        SetUnshownSwing(hit.Monster, () => !hit.Started
            && UnshownSwingStands(player, area, hit.Enemy, hit.Monster, hit.Generation)
            && HoldsIncomingSwing(player.Golems.IncomingHits, hit)
            && GolemCurrent(player, hit.Target) && !hit.Target.Monster.Dead);
    }

    // By reference (Incoming is a record) and without a lambda: the predicate is asked wherever the monster's Busy is.
    static bool HoldsIncomingSwing(List<GolemState.Incoming> hits, GolemState.Incoming hit)
    {
        for (int i = 0; i < hits.Count; i++)
            if (ReferenceEquals(hits[i], hit)) return true;
        return false;
    }

    // The orderer may have moved on: the old area's tick then asks, and must not read the new area's monsters. The
    // callers test the orderer's hits and targets only after this.
    static bool UnshownSwingStands(Player player, GameArea area, uint id, SpawnedMonster enemy, int generation) =>
        enemy.ActionGeneration == generation && !enemy.Dead
            && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && area.Monsters.GetValueOrDefault(id) == enemy;

    static (GolemState.Golem? G, double Distance) GolemTargetLocked(
        Player player, uint id, SpawnedMonster enemy, (int X, int Y) here, double now, double ownerDistance)
    {
        var golems = player.Golems.All;
        var reservations = player.Reservations.Fighters;
        var summons = player.Summons.Fighters;
        if (golems.Count + reservations.Count + summons.Count == 0) return default;
        var area = player.Area;
        var cache = LivingTargetableMinions.GetOrCreateValue(player);
        if (!ReferenceEquals(cache.Area, area)
            || cache.Frame != area.Frame
            || cache.MonstersVersion != area.MonstersVersion
            || cache.MotionRevision != area.MonsterMotionRevision
            || !SameDouble(cache.Now, now)
            || cache.GolemCount != golems.Count
            || cache.ReservationCount != reservations.Count
            || cache.SummonCount != summons.Count)
        {
            cache.Area = area;
            cache.Frame = area.Frame;
            cache.MonstersVersion = area.MonstersVersion;
            cache.MotionRevision = area.MonsterMotionRevision;
            cache.Now = now;
            cache.GolemCount = golems.Count;
            cache.ReservationCount = reservations.Count;
            cache.SummonCount = summons.Count;
            var entries = cache.Entries;
            entries.Clear();
            var summonDefs = player.Summons.Definitions;
            void Collect(Dictionary<uint, GolemState.Golem> source)
            {
                if (source.Count == 0) return;
                foreach (var g in source.Values)
                {
                    if (g.Monster.Dead || g.Monster.Life == 0) continue;
                    if (!g.Definition.IsGolem && g.Definition.Kind != "Purity"
                        && (!summonDefs.TryGetValue(g.Id, out var def) || !def.Targetable)) continue;
                    var pos = g.Monster.Walk.Position(now);
                    entries.Add((g, pos.X, pos.Y));
                }
            }
            Collect(golems);
            Collect(reservations);
            Collect(summons);
        }
        var list = cache.Entries;
        if (list.Count == 0) return default;
        GolemState.Golem? bestG = null;
        bool bestTaunted = false;
        long bestDistSq = long.MaxValue;
        double aggroRange = enemy.AggroRange;
        if (aggroRange < 0) return default;
        bool lowLifeSuicide = OnLowLifeSuicideLocked(player, enemy);
        bool nanOwnerDistance = double.IsNaN(ownerDistance);
        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            var g = entry.Golem;
            if (g.Monster.Dead || g.Monster.Life == 0) continue;
            long dx = (long)here.X - entry.X, dy = (long)here.Y - entry.Y;
            long distSq = dx * dx + dy * dy;
            double d = Math.Sqrt(distSq);
            if (d > aggroRange
                || !EnemyCanReachAlly(player, id, enemy, g.Monster, d, now, lowLifeSuicide))
                continue;
            bool taunted = g.Taunts.Count > 0 && g.Taunts.GetValueOrDefault(id) > now;
            if (!nanOwnerDistance && !taunted && (ownerDistance <= 0 || d >= ownerDistance)) continue;
            // Prevent untaunted melee Sentinels of Purity from locking 100% permanent aggro on uniques/bosses.
            if (!taunted && g.Definition.Kind == "Purity" && enemy.Rarity == MonsterRarity.Unique
                && double.IsFinite(now) && now >= 0 && now / 2.0 <= long.MaxValue
                && (((long)(now / 2.0) % 3) + (id % 3)) % 3 == 0)
                continue;
            if (bestG is null || (taunted && !bestTaunted) || (taunted == bestTaunted && distSq < bestDistSq))
            {
                bestG = g;
                bestTaunted = taunted;
                bestDistSq = distSq;
            }
        }
        return bestG is null ? default : (bestG, Math.Sqrt(bestDistSq));
    }

    static byte[]? GolemIncomingPresentation(Player player, PlayerMinions.Output output)
    {
        if (InGracePeriod(player)) return null;
        var hit = player.Golems.IncomingHits.FirstOrDefault(h => h.Enemy == output.TargetId && h.Generation == output.Action);
        if (hit is null) return CompanionIncomingPresentation(player, output);
        if (hit.Started || hit.Monster.Dead || hit.Monster.ActionGeneration != hit.Generation || hit.Target.Monster.Dead) return null;
        double now = LockstepOrderStart(player, AreaTime(player));
        if (!MonsterSummonMayAct(player, hit.Monster, now)) return null;
        if (hit.Monster.Kit.Count > 0 && !BossKits.Ready(hit.Monster, hit.Attack, now))
        {
            hit.Monster.ActionGeneration++;
            return null;
        }
        var from = hit.Monster.Walk.Position(now); var to = hit.Target.Monster.Walk.Position(now);
        hit.Started = true;
        ushort sequence = hit.Monster.NextSequence();
        GolemIncomingSequences.AddOrUpdate(hit, new AllyIncomingSequence(sequence));
        double seconds = MonsterBuffedSkillSeconds(hit.Monster, hit.Attack, hit.Attack.Seconds);
        hit.ContactAt = now + seconds
            * (hit.Attack.Release?.Fraction ?? (IsSuicideAttack(player, hit.Monster, hit.Attack) ? 1 : .5));
        hit.Monster.BusyUntil = now + seconds;
        hit.Monster.Walk.Order(from.X, from.Y, now);
        if (hit.Monster.Kit.Count > 0) BossKits.Consume(hit.Monster, hit.Attack, now);
        return InstanceProtocol.ActionStartedNow(hit.Enemy, from.X, from.Y, to.X, to.Y, hit.Attack.SkillId,
            sequence, player.MonsterOrderFlags, hit.Target.Id);
    }

    // Pending hits against allies are built from the attacker's kit template, so effects whose native skill selects its
    // element or converts on release must resolve the action's recipe before the damage roll and its follow-up.
    static MonsterAttack MonsterAttackForAllyHit(Player player, SpawnedMonster monster, MonsterAttack attack, ushort sequence, double now)
    {
        if (attack.Effect == MercenaryGlacialHammer)
            attack = MercenaryGlacialHammerContact(player, monster, attack, now);
        return attack.Effect is VaalGargantuanWildStrike or MercenaryWildStrikeEffect or VaalFallenElementalHit
            ? MonsterAttackForSequence(player, monster, attack, sequence) : attack;
    }

    sealed class AllyIncomingSequence(ushort value)
    {
        public readonly ushort Value = value;
    }

    static readonly RuleTable<GolemState.Incoming, AllyIncomingSequence> GolemIncomingSequences = new();

    static void GolemIncomingContactsLocked(Player player, double now)
    {
        foreach (var hit in player.Golems.IncomingHits.ToArray())
        {
            if (InGracePeriod(player)
                || player.Area.Monsters.GetValueOrDefault(hit.Enemy) != hit.Monster || hit.Monster.Dead || hit.Monster.ActionGeneration != hit.Generation
                || !GolemCurrent(player, hit.Target) || hit.Target.Monster.Dead
                || !MonsterSummonMayAct(player, hit.Monster, now))
            {
                player.Golems.IncomingHits.Remove(hit);
                continue;
            }
            if (!hit.Started || now < hit.ContactAt) continue;
            player.Golems.IncomingHits.Remove(hit);
            if (MonsterActionFactor(hit.Monster, now) == 0) continue;
            ushort sequence = GolemIncomingSequences.TryGetValue(hit, out var stored) ? stored.Value : MonsterActionSequence;
            // The blast only when the swing that started is the suicide attack: a low-life monster's own swing that
            // began before its attack swap lands as that swing, even with the mark set before the contact.
            if (IsSuicideAttack(player, hit.Monster, hit.Attack))
            {
                QueueEssenceInsectContactLocked(player, hit.Enemy, hit.Monster, hit.Attack, hit.Generation, hit.Target.Id);
                continue;
            }
            var attack = MonsterAttackForAllyHit(player, hit.Monster, hit.Attack, sequence, now);
            if (attack.Projectile is { } projectile)
            {
                var session = ProjectilesFor(player);
                session.Schedule(session.Runtime.Now, () => CurrentGameWork && !player.Closed && !player.LeavingArea,
                    () => MonsterProjectileUse(session, hit.Enemy, hit.Monster, attack, projectile, hit.Generation,
                        hit.Target.Id, sequence: sequence));
                continue;
            }
            if (Dist(hit.Monster.Walk.Position(now), hit.Target.Monster.Walk.Position(now))
                > attack.Range + LivingCollision.Size(hit.Target.Monster) + 2) continue;
            if (ReleaseStormOrbAtAlly(player, hit.Enemy, hit.Monster, hit.Target.Monster, attack,
                hit.Target.Monster.Walk.Position(now), now)) continue;
            var splash = MonsterSplashStrike(player, hit.Enemy, hit.Monster, attack,
                hit.Target.Monster.Walk.Position(now),
                hit.Target.Id, sequence);
            bool landed = GolemTakeHitLocked(player, hit.Target, hit.Enemy, hit.Monster, attack, now,
                area: false, reflectedPhysical: false, sequence: sequence,
                onBlocked: splash is null ? null : splash.MarkBlocked);
                if (attack.Effect == MercenaryFireLightningStrike)
                    ReleaseMercenaryFireLightningStrike(player, hit.Enemy, hit.Monster, attack, hit.Target.Id, hit.Target.Monster.Walk.Position(now), now, sequence, landed);
                if (landed) GainStaticEnergy(player, hit.Enemy, hit.Monster, attack);
            if (landed && splash is { Blocked: false }) QueueMonsterMeleeSplash(player, splash);
        }
    }

    public static bool GolemTakeHitLocked(Player player, GolemState.Golem g, uint attacker, SpawnedMonster source, MonsterAttack attack, double now, bool area = false,
        bool actorSource = true, bool projectileContact = false) =>
        GolemTakeHitLocked(player, g, attacker, source, attack, now, area, reflectedPhysical: false, actorSource, projectileContact, MonsterActionSequence);

    static readonly RuleTable<SpawnedMonster, TimedBlind> GolemBlind = new();

    static bool GolemBlindImmune(SpawnedMonster minion) => minion.Effects[Stat.CannotBeBlinded] != 0
        || minion.Effects[Stat.VirtualCannotBeBlinded] != 0 || minion.Effects[Stat.UnaffectedByBlind] != 0;

    sealed class GolemBlockHistory
    {
        public double Attack = double.NegativeInfinity, Spell = double.NegativeInfinity;
    }
    static readonly RuleTable<GolemState.Golem, GolemBlockHistory> GolemBlocks = new();
    static readonly RuleTable<GolemState.Golem, RecentEvents> GolemFireHits = new();
    const string FireHitDamage = "fire_hit_damage_taken";
    static readonly string[] RandomWhenHitHexes = [.. CurseCatalog.All
        .Where(pair => !pair.Value.Mark && pair.Value.Family is null).Select(pair => pair.Key)];

    static bool MinionBlockRecent(double at, double now) =>
        now >= at && now < at + RecentEvents.WindowSeconds && now - at < RecentEvents.WindowSeconds;

    static bool GolemTracksBlockTypes(MonsterModEffects effects) =>
        effects[Stat.SpellBlockPctIfBlockedAnAttackRecently] != 0 || effects[Stat.AttackBlockPctIfBlockedASpellRecently] != 0
        || effects[Stat.SpellBlockPctIfBlockedASpellRecently] != 0;

    // A hit on an ally must not run charge theft against the player.
    static void EnemyHitAllyLocked(Player player, uint attacker, SpawnedMonster source, MonsterAttack attack,
        MonsterModEffects defender, long damage, double physical, long chaos, double now)
    {
        if (!GolemBlockAttackerCurrent(player, attacker, source)) return;
        GainMonsterHitChargesLocked(player.Area, attacker, source, now, player.IncomingHitRandom, attack.Spell && !attack.Secondary, attack.EnduranceChargeOnHitPct);
        if (attack.GrantsFrenzyOnHit || attack.FrenzyChargeOnHitPct > 0 && RandomRolls.Chance(attack.FrenzyChargeOnHitPct, 100, player.IncomingHitRandom)) GrantMonsterChargeLocked(player.Area, attacker, source, ChargeType.Frenzy, now);
        if (damage <= 0 || defender[Stat.CannotHaveLifeLeechedFrom] != 0) return;
        double elemental = Math.Max(0, damage - chaos - physical);
        LeechFromMonsterHit(source, now, damage, !attack.Spell && !attack.Secondary ? (long)physical : 0,
            physical, elemental, resistance: defender[Stat.ResistLifeLeechPct]);
    }

    static void AllyReturnOnBlockLocked(Player player, uint attacker, SpawnedMonster source,
        MonsterModEffects effects, double now, Random random)
    {
        if (Math.Max(effects[Stat.MinimumPhysicalDamageToReturnOnBlock],
                effects[Stat.MaximumPhysicalDamageToReturnOnBlock]) is > 0 and var maxReturn
            && GolemBlockAttackerCurrent(player, attacker, source)
            && source.Effects[Stat.BaseCannotBeDamaged] == 0 && source.Effects[Stat.ImmuneToReflectedDamage] == 0)
        {
            int minReturn = Math.Clamp(effects[Stat.MinimumPhysicalDamageToReturnOnBlock], 0, maxReturn);
            int amount = minReturn == maxReturn ? minReturn : (int)random.NextInt64(minReturn, (long)maxReturn + 1);
            if (amount > 0)
                ApplyMeleeThornsDamageLocked(player, attacker, source,
                    DamagePacket.Of(DamageType.Physical, amount, amount), now, byMinion: true);
        }
    }

    static void AllyMeleeThornsLocked(Player player, uint attacker, SpawnedMonster source, MonsterModEffects effects,
        double now, double physicalTaken)
    {
        if (!GolemBlockAttackerCurrent(player, attacker, source)) return;
        int reflectPct = Math.Max(0, effects[Stat.MeleePhysicalDamageTakenPctToDealToAttacker]);
        int reflected = ActorScale.Saturate((long)physicalTaken * reflectPct / 100);
        ApplyMeleeThornsToMonsterLocked(player, attacker, source, effects.Stats, now, byMinion: true, reflectedPhysical: reflected);
    }

    static bool GolemBlockAttackerCurrent(Player player, uint attacker, SpawnedMonster source) =>
        source is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Invulnerable: false }
        && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(attacker), source);

    static int GolemBlockChance(Player player, GolemState.Golem golem, bool spell, bool protective, double now, bool projectileContact = false, SpawnedMonster? attacker = null)
    {
        var effects = golem.Monster.Effects;
        if (effects[Stat.NeverBlock] != 0 || effects[spell ? Stat.CannotBlockSpells : Stat.CannotBlockAttacks] != 0
            || golem.Shield == 0 && effects[Stat.CannotBlockWhileNoEnergyShield] != 0) return 0;
        if (protective && !spell)
        {
            int maximum = Math.Clamp(player.Pools.BlockChanceMax, 0, DamageModel.BlockChanceCap);
            return player.Pools.AttackBlockAtMaximum ? maximum : Math.Clamp(player.Pools.BlockChance, 0, maximum);
        }
        bool versatile = effects[Stat.KeystoneVersatileCombatant] != 0;
        int Cap(int extra) => Math.Max(0, Math.Min(DamageModel.BlockChanceCap,
            DamageModel.DefaultMaxBlockChance + extra) - (versatile ? 10 : 0));
        int attackCap = Cap(effects[Stat.MaximumBlockPct]);
        int spellCap = Cap(effects[Stat.BaseMaximumSpellBlockPct]);
        var weapons = golem.Weapon is not null || golem.Equipment.Count > 0 ? MinionWeaponProfile(player, golem) : default;
        var block = EquipmentBlockChances(effects.Stats, weapons);
        bool recent = MinionBlockRecent(golem.BlockedAt, now);
        double factor = Math.Max(0, 1 + effects[Stat.BlockChancePlusPct] / 100d)
            * Math.Max(0, 1 + effects[Stat.BlockChancePlusPctFinal] / 100d)
            * (effects[Stat.KeystoneGlancingBlows] != 0 ? 2 : 1);
        long Raw(bool forSpell, long flatGain = 0, bool readForSpellConversion = false)
        {
            long chance = forSpell
                ? (long)GolemStat(golem.Player, Stat.MinionAdditionalSpellBlockPct) + block.Spell
                    + (MonsterOnLowLife(golem.Monster) ? effects[Stat.SpellBlockPctWhileOnLowLife] : 0)
                + NearbyBastionBlock(player, golem.Monster.Walk.Position(now), now, spell: true, includeOwner: true)
                : (long)GolemStat(golem.Player, Stat.MinionBlockPct) + block.Attack
                    + ProjectileBlockBonus(projectileContact, readForSpellConversion,
                        effects[Stat.AdditionalBlockChanceAgainstProjectilesPct])
                    + (attacker?.Curses.HasActive(now) == true ? effects[Stat.BlockChancePctVsCursedEnemies] : 0)
                    + (Math.Max(0, effects[Stat.Strength]) / 50) * effects[Stat.BlockChancePctPer50Strength]
                + NearbyBastionBlock(player, golem.Monster.Walk.Position(now), now, spell: false, includeOwner: true);
            if (GolemBlocks.TryGetValue(golem, out var history)
                && MinionBlockRecent(forSpell ? history.Attack : history.Spell, now))
                chance += effects[forSpell ? Stat.SpellBlockPctIfBlockedAnAttackRecently : Stat.AttackBlockPctIfBlockedASpellRecently];
            if (forSpell && history is not null && MinionBlockRecent(history.Spell, now))
                chance += effects[Stat.SpellBlockPctIfBlockedASpellRecently];
            int per200 = effects[Stat.AttackBlockPctPer200FireHitDamageTakenRecently];
            if (!forSpell && per200 != 0 && GolemFireHits.TryGetValue(golem, out var fireHits))
                chance += Math.Min(int.MaxValue, fireHits.Amount(FireHitDamage, now) / 200) * per200;
            return BlockRound(Math.Max(0, chance + flatGain) * factor);
        }

        int CappedAttack(long raw) => !recent && effects[Stat.MaxChanceToBlockAttacksIfNotBlockedRecently] > 0
            ? attackCap : (int)Math.Min(raw, attackCap);
        if (!spell) return CappedAttack(Raw(false));
        if (!recent && effects[Stat.SpellBlockIsMaximumIfNotBlockedRecently] > 0) return spellCap;
        // Flat gains from attack block join the spell base before the block multipliers, as for the player.
        int perFive = effects[Stat.SpellBlockPctPer5AttackBlock];
        long flatGain = 0;
        if ((versatile || perFive != 0) && effects[Stat.CannotBlockAttacks] == 0)
        {
            long rawAttack = protective ? 0 : Raw(false, readForSpellConversion: true);
            int attack = protective ? GolemBlockChance(player, golem, false, true, now) : CappedAttack(rawAttack);
            flatGain = SpellBlockFlatGain(attack, perFive,
                versatile && !protective ? Math.Max(0, rawAttack - attackCap) : 0);
        }
        long spellChance = Raw(true, flatGain);
        return (int)Math.Clamp(spellChance, 0, spellCap);
    }

    sealed class SpectreShell(GolemState.Ability ability, double until, double threshold)
    {
        public GolemState.Ability Ability { get; } = ability;
        public double Until { get; } = until;
        public double Remaining = threshold;
    }
    static readonly RuleTable<GolemState.Golem, SpectreShell> SpectreShells = new();

    static bool TryReserveSpectreMoltenShell(Player player, GolemState.Golem fighter, (int X, int Y) here, double now)
    {
        if (LiveSpectreShell(player, fighter, now) is not null
            || fighter.Abilities.FirstOrDefault(a => a.Effect == SpectreMoltenShell && GolemReady(fighter, a, now)) is not { } shell
            || !player.Area.MonstersNear(here, 35).Any(p => p.Value is { Hostile: true, Dead: false, Invulnerable: false }))
            return false;
        GolemReserveLocked(player, fighter, shell, 0, null, here, now);
        return true;
    }

    static void StartSpectreMoltenShell(Player player, GolemState.Golem fighter, GolemState.Ability ability, double now)
    {
        const ushort buffRow = 113;
        int Own(uint key) => GolemStat(ability.Stats, key);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => fighter.Monster.Effects[key], Own);
        int threshold = Own(Stat.FireShieldDamageThreshold);
        int armour = Own(Stat.BasePhysicalDamageReductionRating);
        if (seconds <= 0 || threshold <= 0 || armour <= 0) return;
        if (SpectreShells.TryGetValue(fighter, out var previous)) RemoveMinionStatBuffs(player, fighter, previous);
        var shell = new SpectreShell(ability, now + seconds, threshold);
        SpectreShells.AddOrUpdate(fighter, shell);
        AddMinionStatBuff(player, fighter, shell, buffRow, fighter.Id,
            new Dictionary<uint, int> { [Stat.BasePhysicalDamageReductionRating] = armour }, seconds);
    }

    static SpectreShell? LiveSpectreShell(Player player, GolemState.Golem fighter, double now)
    {
        if (!SpectreShells.TryGetValue(fighter, out var shell)) return null;
        if (now < shell.Until) return shell;
        SpectreShells.Remove(fighter);
        RemoveMinionStatBuffs(player, fighter, shell);
        return null;
    }

    static void ChargeSpectreMoltenShell(Player player, GolemState.Golem fighter, SpectreShell? shell, double prevented, double now)
    {
        if (shell is null || prevented <= 0 || (shell.Remaining -= prevented) > 0) return;
        SpectreShells.Remove(fighter);
        RemoveMinionStatBuffs(player, fighter, shell);
        var centre = fighter.Monster.Walk.Position(now);
        foreach (var (id, target) in player.Area.MonstersNear(centre, shell.Ability.Radius + 8).ToArray())
            if (Dist(centre, target.Walk.Position(now)) <= shell.Ability.Radius + LivingCollision.Size(target))
                ResolveGolemHitLocked(player, fighter, shell.Ability, id, target, now, 1, projectile: false);
    }

    static void PlaceGuardianBlockDesecrationLocked(Player player, GolemState.Golem guardian, double now)
    {
        var effects = guardian.Monster.Effects;
        double seconds = effects[Stat.DesecrateOnBlockDurationMs] / 1000d;
        double radius = MinionFireRadius(guardian, effects[Stat.DesecrateOnBlockBaseRadius]);
        double basis = effects[Stat.DesecrateOnBlockBaseChaosDamageToDealPerMinute] / 60d;
        var (dps, _, _) = MinionHazardDamage(player, guardian, now, basis, area: true);
        if (seconds <= 0 || radius <= 0 || dps <= 0 || DamageStats.ProhibitedOverTime(DamageType.Chaos, stat => effects[stat])) return;
        var at = guardian.Monster.Walk.Position(now);
        const int effect = (int)Stat.DesecrateOnBlockPctChanceToCreate;
        if (guardian.Hazards.FirstOrDefault(h => h.Effect == effect && h.At == at && h.Radius == radius) is { } existing)
        {
            if (existing.Object is uint previous)
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(previous), null, WorldId: previous, RemovesObject: true));
            guardian.Hazards.Remove(existing);
        }
        uint? objectId = null;
        if (GroundKindOf("Desecration") is { } kind)
        {
            uint id = player.TakeObjectId();
            objectId = id;
            float scale = kind.ArtCells > 0 ? (float)(radius / kind.ArtCells) : 1;
            var ground = new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 0 };
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                ground.Blob()), null, WorldId: id, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
        }
        guardian.Hazards.Add(new(effect, at, now + seconds, radius, dps, DamageType.Chaos) { LastAt = now, Object = objectId });
    }

    static void AllyContactDebuffsLocked(Player player, uint id, SpawnedMonster m, SpawnedMonster source,
        MonsterAttack attack, PlayerElementalAilments.HitSettings settings, DamagePacket mitigated, bool spellHit, bool critical, double now,
        bool targetWasFullLife, bool blocksAilments, bool suppressedRecently)
    {
        var effects = m.Effects;
        var random = player.IncomingHitRandom;
        // Some native attacks carry the same chance on the action and its skill stat reader.
        int Source(uint key)
        {
            int value = settings.SourceStat(key);
            int native = key switch
            {
                Stat.GlobalChanceToBlindOnHitPct => attack.BlindChance,
                Stat.MaimOnHitPct => attack.MaimChance,
                Stat.BaseInflictFireExposureOnHitPctChance => attack.FireExposureChance,
                _ => 0,
            };
            return native != 0 && (settings.SourceStats?.Invoke(key) ?? 0) == 0
                ? ActorScale.Saturate((long)value + native) : value;
        }
        if (!GolemBlindImmune(m) && BlindRoll(Source, spellHit, critical, random)
            && !RandomRolls.Chance(effects[Stat.AvoidBlindPct], 100, random))
        {
            double seconds = BlindSeconds(Source);
            if (GolemBlind.GetOrCreateValue(m).Inflict(now, seconds, Source(Stat.BlindEffectPlusPct), immune: false))
                player.Area.Buffs.Set(id, new(179, id, U68: Buff.Seconds(seconds)));
        }
        // Native skill modifiers and the monster's permanent stats both contribute.
        ApplyContactDebuffsLocked(m, Source, spellHit, critical, now, random,
            targetWasFullLife: targetWasFullLife, hostileSource: source.Hostile);
        ExposureOnHitLocked(m, Source, mitigated, now, random, null, recordPlayerEvent: false);
        // Both Wither checks normally see post-hit life. Use the same pre-hit snapshot as Crush.
        if (targetWasFullLife || Source(Stat.CanOnlyInflictWitherAgainstFullLifeEnemies) == 0)
            WitherOnHitLocked(m, key => key == Stat.CanOnlyInflictWitherAgainstFullLifeEnemies ? 0 : Source(key),
                now, random, source.ObjectId);
        if (!blocksAilments)
            AllyAlternateAilmentsLocked(player, m, Source, mitigated, critical, now, spellHit, suppressedRecently);
    }

    static void AllyAlternateAilmentsLocked(Player player, SpawnedMonster m, Func<uint, int> source, DamagePacket mitigated,
        bool critical, double now, bool spellHit, bool suppressedRecently)
    {
        if (m.EntranceGrace || source(Stat.NeverAnyAilment) != 0) return;
        var effects = m.Effects;
        int Defender(uint key) => key == Stat.AvoidAllElementalStatusPct
            ? ActorScale.Saturate((long)effects[key] + MinionShockAvoidance(effects)
                + MinionSuppressionAvoidance(effects, suppressedRecently))
            : effects[key];
        AlternateAilmentsOnHit(m.RuleAilments, mitigated, critical, AilmentThresholdOf(m), now,
            stat => PanelStats.Of(stat, source), Defender, player.IncomingHitRandom, attack: !spellHit);
    }

    static double AllyHitDebuffIncrease(SpawnedMonster m, DamageType type, double now) => type switch
    {
        DamageType.Physical => MaimedPhysicalTaken(m, now) + (double)FortifyPhysicalTakenPct(m),
        DamageType.Fire => CoveredInAshFireTaken(m, now),
        DamageType.Cold => (m.CoveredInFrostUntil > now ? CoveredInFrostColdTakenPct : 0)
            + m.Ailments.ColdDamageTakenFromChillPct(now),
        DamageType.Lightning => ChillingAreaLightningTaken(m, now),
        _ => WitheredTaken(m, now) + Math.Max(VaalBlightChaosTaken(m, now), HinderChaosDamageTakenPct(m, now)),
    };

    static int AllySuppressionEffect(MonsterModEffects effects, bool recent) =>
        (int)Math.Clamp((long)DamageModel.SpellSuppressionEffect + effects[Stat.BaseSpellDamagePctSuppressed]
            + (recent ? 0 : effects[Stat.SpellDamagePctSuppressedIfNotSuppressedSpellRecently]), 0, 100);

    static void AllySuppressedSpellLocked(Player player, uint ally, uint attacker, SpawnedMonster source,
        MonsterModEffects effects, double now)
    {
        if (!GolemBlockAttackerCurrent(player, attacker, source)) return;
        if (effects[Stat.DebilitateEnemiesForXMillisecondsWhenSuppressingTheirSpell] is > 0 and var duration)
            ApplyDebilitateLocked(player, attacker, source, now, duration / 1000d, ally);
        SuppressionExposure(source, effects.Stats, now, recordPlayerEvent: false);
    }

    static bool AllyBlocksElementalAilments(SpawnedMonster source, MonsterModEffects target, bool suppressed, double now) =>
        !CanInflictAilmentFromSpellHit(suppressed, target.Stats)
        || BlockedByCursedEnemyAilmentImmunity(source, target.Stats, now)
        || IsMonsterExtinguished(source, now);

    static void AllyHitAilmentsLocked(Player player, uint id, SpawnedMonster m, SpawnedMonster source,
        MonsterAttack attack, DamagePacket mitigated, bool critical, bool suppressedRecently, bool lowLifeBefore, double now,
        GolemState.Golem? minion = null)
    {
        var effects = m.Effects;
        var sourceEffects = source.Effects;
        var settings = MergeMonsterModAilments(attack.Ailments, source);
        long shockChance = settings.ShockChance;
        if (lowLifeBefore && settings.SourceStat(Stat.AlwaysShockLowLifeEnemies) != 0)
            shockChance = 100;
        else if (attack.Spell && !attack.Secondary && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0)
            shockChance += settings.SourceStat(Stat.SpellChanceToShockFrozenEnemiesPct);
        long extra = effects[Stat.ChanceToBeFrozenShockedIgnitedPct];
        if (m.HasCurses && m.Curses.HasActive(now))
            extra += sourceEffects[Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies];
        // Snapshot the conditions before Inflict can chill the target with this same hit.
        bool cursed = m.HasCurses && m.Curses.HasActive(now);
        bool chilled = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0;
        bool shocked = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0;
        int criticalEffect = critical && settings.SourceStat(Stat.KeystoneElementalOverload) == 0
            ? settings.SourceStat(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) : 0;
        int Raw(uint stat) => stat switch
        {
            Stat.FreezeDurationPlusPct => ActorScale.Saturate((long)settings.FreezeDurationPlusPct + (settings.SourceStats?.Invoke(stat) ?? 0)),
            Stat.ChillDurationPlusPct => ActorScale.Saturate((long)settings.ChillDurationPlusPct + (settings.SourceStats?.Invoke(stat) ?? 0)),
            Stat.ShockDurationPlusPct => ActorScale.Saturate((long)settings.ShockDurationPlusPct + (settings.SourceStats?.Invoke(stat) ?? 0)),
            Stat.ChillEffectPlusPct => ActorScale.Saturate((long)settings.ChillEffectPlusPct + (settings.SourceStats?.Invoke(stat) ?? 0)),
            Stat.ShockEffectPlusPct => ActorScale.Saturate((long)settings.ShockEffectPlusPct + (settings.SourceStats?.Invoke(stat) ?? 0)),
            _ => settings.SourceStat(stat),
        };
        int Attacker(uint stat) => stat switch
        {
            Stat.VirtualChillDurationPlusPct or Stat.VirtualShockDurationPlusPct => PanelStats.Of(stat, Raw),
            Stat.VirtualFreezeDurationPlusPct => ActorScale.Saturate((long)PanelStats.Of(stat, Raw)
                + (cursed ? Raw(Stat.FreezeDurationAgainstCursedEnemiesPlusPct) : 0)),
            Stat.VirtualChillEffectPlusPct => ActorScale.Saturate((long)PanelStats.Of(stat, Raw) + criticalEffect
                + (shocked ? Raw(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies) : 0)),
            Stat.VirtualShockEffectPlusPct => ActorScale.Saturate((long)PanelStats.Of(stat, Raw) + criticalEffect
                + (chilled ? Raw(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies) : 0)
                + (cursed ? Raw(Stat.ShockEffectAgainstCursedEnemiesPlusPct) : 0)),
            Stat.NeverChill when settings.NeverChill => 1,
            Stat.NeverFreeze when settings.NeverFreeze => 1,
            Stat.NeverShock when settings.NeverShock => 1,
            Stat.ChanceToFreezePct => ActorScale.Saturate(settings.FreezeChance + extra),
            Stat.ChanceToShockPct => ActorScale.Saturate(shockChance + extra),
            Stat.AllDamageCanChill when settings.AllDamageCanChill || effects[Stat.AllDamageTakenCanChill] != 0 => 1,
            Stat.PhysicalDamageCanChill when settings.PhysicalDamageCanChill => 1,
            Stat.AllDamageCanFreeze when settings.AllDamageCanFreeze => 1,
            Stat.AllDamageCanShock when settings.AllDamageCanShock => 1,
            _ => settings.SourceStat(stat),
        };
        var ailments = m.Ailments.Inflict(mitigated, critical, AilmentThresholdOf(m), now, Attacker,
            AllyAilmentDefence(m, suppressedRecently, now), player.IncomingHitRandom);
        if (ailments.Count > 0)
        {
            RecentEvents? events = null;
            if (minion is null) CompanionEvents.TryGetValue(m, out events);
            else if (WatchesItemEvent(minion, GearCondition.BeenFrozen | GearCondition.BeenShocked))
                events = MinionItemEvents.GetOrCreateValue(minion);
            if (events is not null)
                foreach (var ailment in ailments)
                {
                    if (ailment.Kind == MonsterElementalAilments.Kind.Freeze) events.Record(StatConditions.BeenFrozen, now);
                    if (ailment.Kind == MonsterElementalAilments.Kind.Shock) events.Record(StatConditions.BeenShocked, now);
                }
        }
        int reflectRadius = effects[Stat.ReflectShocksToEnemiesInRadius];
        if (reflectRadius > 0 && ailments.FirstOrDefault(e => e.Kind == MonsterElementalAilments.Kind.Shock) is { } reflectedShock)
        {
            var at = m.Walk.Position(now);
            foreach (var (_, enemy) in player.Area.MonstersNear(at, reflectRadius))
                if (MinionMayTarget(enemy) && !enemy.WorldHidden && Dist(at, enemy.Walk.Position(now)) <= reflectRadius)
                    enemy.Ailments.ApplyAura(MonsterElementalAilments.Kind.Shock, id, reflectedShock.Until - now,
                        now, _ => 0, key => enemy.Effects[key], (int)Math.Round(reflectedShock.Magnitude));
        }
    }

    // What the minion or Mercenary has against chill, freeze and shock now.
    static Func<uint, int> AllyAilmentDefence(SpawnedMonster m, bool suppressedRecently, double now)
    {
        var effects = m.Effects;
        bool coldImmune = effects[Stat.ImmuneToFreezeAndChillWhileIgnited] != 0 && m.Ignites.Until > now
            || effects[Stat.CannotBeChilledOrFrozenWhileMoving] != 0 && m.Walk.Moving(now);
        bool shockImmune = effects[Stat.CannotBeShockedOrIgnitedWhileMoving] != 0 && m.Walk.Moving(now)
            || effects[Stat.CannotBeShockedWhileFrozen] != 0 && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0
            || effects[Stat.CannotBeShockedWithIntHigherThanStrength] != 0 && effects[Stat.Intelligence] > effects[Stat.Strength];
        return stat => stat switch
        {
            Stat.ImmuneToChill when coldImmune || effects[Stat.CannotBeChilledWhileBurning] != 0 && m.Ignites.BurningAt(now) => 1,
            Stat.ImmuneToFreeze when coldImmune || effects[Stat.CannotBeFrozenWithDexHigherThanInt] != 0
                && effects[Stat.Dexterity] > effects[Stat.Intelligence] => 1,
            Stat.ImmuneToShock when shockImmune => 1,
            Stat.AvoidAllElementalStatusPct => ActorScale.Saturate((long)effects[stat] + MinionSuppressionAvoidance(effects, suppressedRecently)),
            Stat.AvoidChillPct or Stat.AvoidFreezePct => ActorScale.Saturate((long)effects[stat] + MinionShockAvoidance(effects)),
            _ => effects[stat],
        };
    }

    static bool GolemTakeHitLocked(Player player, GolemState.Golem g, uint attacker, SpawnedMonster source,
        MonsterAttack attack, double now, bool area, bool reflectedPhysical, bool actorSource = true, bool projectileContact = false,
        ushort sequence = MonsterActionSequence, Action? onBlocked = null) =>
        GolemTakeHitLocked(player, g, attacker, source, attack, now, area, reflectedPhysical, actorSource, projectileContact,
            sequence, out _, onBlocked);

    // hitRolled: the minion passed every refusal that comes before its avoidance and hit rolls.
    static bool GolemTakeHitLocked(Player player, GolemState.Golem g, uint attacker, SpawnedMonster source,
        MonsterAttack attack, double now, bool area, bool reflectedPhysical, bool actorSource, bool projectileContact,
        ushort sequence, out bool hitRolled, Action? onBlocked = null)
    {
        hitRolled = false;
        if (InGracePeriod(player) || !GolemCurrent(player, g) || g.Monster.Dead || g.Monster.Life == 0) return false;
        if (!reflectedPhysical && !projectileContact && !MonsterAttackCanReach(g.Monster, attack)) return false;
        if (GolemIgnoresDots(g) || MinionRecentlySummonedImmune(g, now)
            || !reflectedPhysical && FriendlyCastShieldBlocksLocked(player, source, g.Monster.Walk.Position(now), now)) return false;
        using var scope = new PlayerStatScope(player, fresh: true);
        var currentPlayer = CharacterPlayerStats(player);
        var moltenShell = reflectedPhysical ? null : LiveSpectreShell(player, g, now);
        ExpireMinionChargesLocked(player, g, now);
        RefreshGolemLocked(player, g, currentPlayer, now);
        if (g.Monster.Dead || g.Monster.Life == 0 || g.Monster.Effects[Stat.BaseCannotBeDamaged] != 0) return false;
        var m = g.Monster; var effects = m.Effects;
        if (actorSource && !reflectedPhysical && MercenaryChainHookContact(player, attacker, source, attack, m.Walk.Position(now), now)) return false;
        hitRolled = true;
        var random = player.IncomingHitRandom;
        int Player(uint name) => GolemStat(g.Player, name);
        bool stunImmuneWhileBleeding = effects[Stat.CannotBeStunnedWhileBleeding] != 0 && m.Bleeds.BurningAt(now);
        int hitChance = 100;
        bool unwavering = effects[Stat.KeystoneUnwaveringStance] != 0;
        bool meleeThornsContact = !reflectedPhysical && MonsterAttackIsMelee(attack);
        int Evasion()
        {
            int evasion = GolemEvasion(m.Level, m, key => effects[key], now);
            if (GolemBlind.TryGetValue(m, out var blind)) evasion = blind.Apply(evasion, now, GolemBlindImmune(m));
            return evasion;
        }
        if (!attack.Spell && !attack.Secondary && !attack.CannotBeEvaded)
        {
            if (effects[Stat.AttacksNeverHitYou] != 0) return false;
            if (!attack.GuaranteedAccuracy && !MonsterAttackCannotBeEvaded(source.Effects, effects.Stats))
            {
                int accuracy = MonsterBlindRating(player, attacker, source,
                    source.Effects.Accuracy(Monsters.BaseAccuracy(source.Level) ?? 0), now, currentPlayer);
                hitChance = MonsterAdditionalEvasion(m, DamageModel.AccuracyHitChance(Evasion(), accuracy));
                if (random.Next(100) >= hitChance) return false;
            }
        }
        bool spellHit = attack.Spell && !attack.Secondary;
        bool acrobatics = effects[Stat.KeystoneAcrobatics] != 0;
        bool suppressedRecently = MinionBlockRecent(g.SuppressedAt, now);
        long suppressionChance = spellHit ? MinionSuppressionChance(effects, suppressedRecently) : 0;
        if (spellHit && Player(Stat.MinionsGainYourSpellSuppressionChance) != 0)
            suppressionChance += SpellDefences(player, currentPlayer, now).Suppression;
        if (spellHit && !attack.CannotBeBlockedDodgedOrSuppressed)
        {
            long dodge = effects[Stat.ChanceToDodgeSpellsPct] + (acrobatics ? Math.Max(0, suppressionChance) / 2 : 0);
            if (RandomRolls.Chance((int)Math.Clamp(dodge, 0, DamageModel.SpellDodgeChanceCap), 100, random)) return false;
        }
        if (projectileContact && MonsterAvoidsProjectile(m, random)) return false;
        var link = ActiveMinionLink(player, g, now);
        bool protective = link?.EffectId == "ProtectiveLink";
        bool bypassByBlock = effects[Stat.DamageFromHitsAlwaysAndOnlyBypassesEnergyShieldWhenNotBlocked] != 0;
        bool partialBlock = effects[Stat.KeystoneGlancingBlows] != 0 || effects[Stat.BaseBlockPctDamageTaken] > 0
            || effects[Stat.BlockPctDamageTakenFromElemental] > 0;
        uint shieldBeforeBlock = g.Shield;
        bool blockedRecently = MinionBlockRecent(g.BlockedAt, now);
        long blockLuck = PlayerHitMitigation.BlockLuck(effects.Stats.GetValueOrDefault, attack.Spell, blockedRecently);
        bool blocked = !attack.Secondary && !attack.CannotBeBlockedDodgedOrSuppressed
            && DamageModel.Blocks(GolemBlockChance(player, g, attack.Spell, protective, now, projectileContact, source),
                blockLuck == 0 ? random.Next(100) : random.NextDouble() * 100, blockLuck > 0, blockLuck < 0,
                stable: effects[Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting] != 0);
        if (blocked)
        {
            g.BlockedAt = now;
            onBlocked?.Invoke();
            if (!partialBlock && !reflectedPhysical)
                RecordMinionItemDefence(g, now, spellHit, true, false, 0);
            if (HasMinionItemStats(g) || effects[Stat.LoseAllPowerChargesOnBlock] != 0)
                ApplyMinionItemCharges(player, g, new ChargeEvent.Block(spellHit), default, now, random);
            if (effects[Stat.PermanentlyIntimidateEnemyOnBlock] != 0
                && source is { Hostile: true, Dead: false, Life: > 0 }
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(attacker), source))
                ApplyIntimidateLocked(source, now, double.PositiveInfinity, effects[Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct], key => effects[key]);
            if (!reflectedPhysical && g.Definition.Kind == "AnimatedGuardian"
                && RandomRolls.Chance(effects[Stat.DesecrateOnBlockPctChanceToCreate], 100, random))
                PlaceGuardianBlockDesecrationLocked(player, g, now);
            if (!reflectedPhysical && g.Definition.Kind == "AnimatedGuardian"
                && RandomRolls.Chance(effects[Stat.ConsecrateOnBlockPctChanceToCreate], 100, random))
            {
                int radius = effects[Stat.ConsecrateOnBlockBaseRadius] is > 0 and var r ? r : 18;
                double seconds = effects[Stat.ConsecrateOnBlockDurationMs] is > 0 and var ms ? ms / 1000d : 8.0;
                int regen = effects[Stat.ConsecrateOnBlockPctLifeRegenPerMinute];
                var ground = CreateOwnConsecratedGroundLocked(player, m.Walk.Position(now), radius, now + seconds, effects.Stats);
                if (regen > 0) ground = ground with { LifeRegenerationPerMinutePct = regen };
                player.FlaskGrounds.Add(ground);
                PresentNearby(player);
            }
            int chillOnBlock = effects[Stat.ChillAttackersFor4SecondsOnBlockPctChance];
            int shockOnBlock = effects[Stat.ShockAttackersFor4SecondsOnBlockPctChance];
            if (actorSource && !reflectedPhysical && (chillOnBlock > 0 || shockOnBlock > 0)
                && source is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Invulnerable: false }
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(attacker), source))
            {
                int BlockingStats(uint stat) => effects[stat];
                int EnemyStats(uint stat) => source.Effects[stat];
                double ailmentArea = AilmentArea(BlockingStats, static _ => 0, spell: false);
                bool chilled = RandomRolls.Chance(chillOnBlock, 100, random)
                    && source.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4, now, BlockingStats,
                        EnemyStats, ailmentArea, stated: null, rules: default(MonsterElementalAilments.ShockRules),
                        attachment: null, ownAilment: false) is not null;
                bool shocked = RandomRolls.Chance(shockOnBlock, 100, random)
                    && source.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now, BlockingStats,
                        EnemyStats, ailmentArea, stated: null, rules: MonsterShockRules(BlockingStats),
                        attachment: null, ownAilment: false) is not null;
                if (chilled || shocked) source.PresentationChanged?.Invoke();
            }
            if (GolemTracksBlockTypes(effects))
            {
                var history = GolemBlocks.GetOrCreateValue(g);
                if (attack.Spell) history.Spell = now;
                else history.Attack = now;
            }
            if (!reflectedPhysical && !partialBlock)
            {
                GolemWhenHitLocked(player, g, source, now, actorSource ? attacker : 0);
                ApplyPunishmentOnHitLocked(player, source, now);
            }
            if (source.Hostile && !reflectedPhysical && !partialBlock)
                MinionChargesWhenHitLocked(player, g, critical: false, spellHit, now, random);
            if (actorSource && !reflectedPhysical
                && effects[Stat.CurseOnBlockLevel5Vulnerability] is > 0 and var vulnerabilityLevel
                && GolemBlockAttackerCurrent(player, attacker, source))
                ApplyItemCurseLocked(player, source, "Vulnerability", vulnerabilityLevel, now, effects.Stats, casterId: g.Id);
            if (!reflectedPhysical && effects[Stat.ScorchEnemiesInCloseRangeOnBlock] != 0)
            {
                var position = m.Walk.Position(now);
                foreach (var (_, enemy) in player.Area.MonstersNear(position, TargetAccuracy.CloseRangeCells))
                    if (enemy is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Invulnerable: false }
                        && TargetAccuracy.InCloseRange(Dist(position, enemy.Walk.Position(now))))
                        AlternateAilmentWithoutHit(enemy.RuleAilments, AlternateKind.Scorch, now,
                            name => effects[name], name => enemy.Effects[name], g.Id);
            }
            int linkedRecovery = protective
                ? ScaledLinkStat(link!, Stat.BulwarkLinkGrantsRecoverXLifeOnBlock, LinkBuffPercent(player, g, link!, currentPlayer, now)) : 0;
            // A block pays before any damage retained by a partial block. Use the defender's own
            // weapon and defences, and stop recovery at the same ceilings as instant gains on hit.
            if (effects[Stat.RegeneratePctArmourAsLifeOver1SecondOnBlock] is > 0 and var armourPct)
                (MinionRegeneration.GetOrCreateValue(g).Armour ??= new()).Begin(now, 1,
                    GolemArmourRating(g, now, g.Shield, projectile: false, blockedRecently) * armourPct / 100d);
            if (m.Life < m.MaxLife && !LifeRecovery.NonLeechBlocked(name => effects[name]))
            {
                long recovery = m.MaxLife * (long)effects[Stat.RecoverPctOfMaximumLifeOnBlock] / 100
                    + effects[Stat.RecoverXLifeOnBlock] + effects[Stat.LifeGainedOnBlock] + linkedRecovery;
                if (!attack.Spell && effects[Stat.RecoverPctLifeWhenYouBlockAttackDamageWhileWieldingAStaff] is > 0 and var pct
                    && MinionWeaponProfile(player, g).Staff)
                    recovery += m.MaxLife * (long)pct / 100;
                m.Life = (uint)Math.Min(MonsterRecoveryCeiling(m, m.Life, m.MaxLife), m.Life + Math.Max(0, recovery));
                if (m.Life == m.MaxLife) ClearMinionLifeLeechOnFullLocked(player, g, now);
            }
            if (g.Shield < g.MaximumShield && effects[Stat.CannotRecoverEnergyShield] == 0 && effects[Stat.NoEnergyShieldRecovery] == 0)
            {
                double recovery = effects[Stat.EnergyShieldGainedOnBlock]
                    + g.MaximumShield * (long)Math.Max(0, effects[Stat.EnergyShieldPctGainedOnBlock]) / 100;
                if (effects[Stat.EnergyShieldPctOfArmourRatingGainedOnBlock] is > 0 and var fromArmour)
                    recovery += Math.Floor(GolemArmourRating(g, now, g.Shield, projectile: false, blockedRecently) * fromArmour / 100);
                if (effects[Stat.EnergyShieldPctOfEvasionRatingGainedOnBlock] is > 0 and var fromEvasion)
                    recovery += Evasion() * (long)fromEvasion / 100;
                if (spellHit)
                {
                    recovery += Math.Max(0, effects[Stat.RecoverXEnergyShieldOnSpellBlock]);
                    if (effects[Stat.RecoverPctEnergyShieldWhenYouBlockSpellDamageWhileWieldingAStaff] is > 0 and var pct
                        && MinionWeaponProfile(player, g).Staff)
                        recovery += g.MaximumShield * (long)pct / 100;
                }
                RecoverMinionShieldLocked(player, g, recovery, now);
            }
            if (actorSource && !reflectedPhysical)
                AllyReturnOnBlockLocked(player, attacker, source, effects, now, random);
            if (g.Shield < g.MaximumShield && RandomRolls.Chance(effects[Stat.EnergyShieldRechargesOnBlockPct], 100, random))
                g.ShieldPool.StartRecharge(now, name => effects[name]);
            if (meleeThornsContact && actorSource && !projectileContact && !partialBlock)
                AllyMeleeThornsLocked(player, attacker, source, effects, now, 0);
            player.Minions.OutputQueue.Add(new([], null, g.Id, m, PlayerMinions.OutputKind.Life));
            if (!partialBlock && moltenShell is null && (reflectedPhysical || unwavering || stunImmuneWhileBleeding || source.Effects[Stat.CannotStun] != 0
                || effects[Stat.CannotBeStunnedByBlockedHits] != 0))
                return false;
        }
        if (actorSource && !reflectedPhysical && (!blocked || partialBlock))
        {
            ApplyMercenaryStrikeContact(player, attacker, source, attack, g.Id, m.Walk.Position(now), now, sequence);
            if (attack.Effect == MercenaryAbsolutionEffect)
                MarkMercenaryAbsolutionVictim(player, attacker, source, g, now);
        }
        int CriticalReduction() => effects.NoExtraCriticalDamage ? 100
            : ActorScale.Saturate((long)effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct]
                - (source.Poisons.Stacks(now) > 0 ? effects[Stat.ExtraDamageTakenFromCritPlusPctFromPoisonedEnemy] : 0)
                - (effects[Stat.ExtraDamageTakenFromCritWhileNoPowerChargesPlusPct] is not 0 and var noPowerCrit
                    && MinionEffectiveCharges(g, g.Player, effects.Stats, ChargeType.Power) == 0 ? noPowerCrit : 0));
        bool critical = false;
        if (!reflectedPhysical && actorSource && attack.Effect == MercenaryColdElementalHit && !attack.Damage.IsZero
            && !MonsterDamageSuppressed(source, now))
        {
            var ailments = ElementalHitAilmentsOn(m, now);
            var skillStats = NativeMonsterSkillStats(SkillsFor(player), MercenaryColdElementalHit, source.Level);
            if ((!blocked || partialBlock) && !area && attack.AreaRadius <= 0)
                ReleaseMercenaryElementalHit(player, attacker, source, attack, g.Id, m.Walk.Position(now),
                    MonsterActionSequence, skillStats, ailments);
            attack = attack with { Damage = MercenaryElementalHitDamage(attack.Damage, skillStats, ailments) };
        }
        var rolled = reflectedPhysical ? attack.Damage
            : MonsterHitAgainstAlly(player, source, attack, m, hitChance,
                RollHitAgainstAlly(player, source, attack, m, random, now, g), random, now, CriticalReduction, out critical)
            .Scale(source.Ailments.ChillDamageDealtFactor(now) * SappedDamageFactor(source, now)
                * TauntedHitAgainstMinion(player, attacker, source, g, now)
                * LabBootEnchantMechanics.TauntedEnemyAreaDamageFactor(player, source, attack, now, currentPlayer)
                * SigilEnemyDamageFactor(player, source, now));
        // Before the hit changes the charges it reads.
        double criticalFactor = critical ? MonsterCriticalDamageFactor(source.Effects, CriticalReduction(),
            EnemyAuraStatLocked(player, source, player.Walk.Position(now), now, Stat.BaseCriticalStrikeMultiplierPlus)) : 1;
        if (!reflectedPhysical) rolled = ApplyPlaguebringerEnemyDamageLocked(player, source, rolled, now);
        if (!reflectedPhysical)
        {
            int fire = ActorScale.Saturate((long)source.Ignites.ActivePhysicalConversion(now)
                + NearbyEnemyPhysToFireAuraLocked(player, source.Walk.Position(now), now));
            int lightning = source.Ailments.ShockPhysicalConversion(now);
            int cold = source.Effects[Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold];
            if (fire > 0 || cold > 0 || lightning > 0)
            {
                var conversions = new Dictionary<uint, int>();
                AddAilmentConversions(conversions, fire, cold, lightning);
                rolled = MonsterModEffects.ConvertHit(rolled,
                    DamageStats.Conversion(conversions, Stats, attack: true));
            }
        }
        if (!reflectedPhysical) rolled = LimitMonsterHitTypes(rolled, attack, source.Effects);
        bool elementalImmune = GolemElementalImmune(g);
        bool chaosNoBypass = !GolemChaosBypassesEnergyShield(g);
        if (reflectedPhysical && (effects[Stat.CannotTakeReflectedPhysicalDamage] != 0
            || effects[Stat.VirtualCannotTakeReflectedPhysicalDamage] != 0))
            return false;
        int reflectedTaken = reflectedPhysical ? ActorScale.Saturate((long)effects[Stat.PhysicalReflectDamageTakenPlusPct]
            + effects[Stat.ReflectDamageTakenPlusPct] + Player(Stat.MinionsReflectedDamageTakenPlusPct)
            + Player(Stat.ReflectDamageTakenAndMinionReflectDamageTakenPlusPct)
            + Player(Stat.PhysicalReflectDamageTakenAndMinionPhysicalReflectDamageTakenPlusPct)) : 0;
        bool unaffectedByShock = effects[Stat.UnaffectedByShock] != 0
            || effects[Stat.UnaffectedByShockWhileEsLeeching] != 0 && MinionShieldLeeching(g, now);
        double shock = unaffectedByShock ? 0 : m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
        double increasedTaken = shock + effects[Stat.DamageTakenPlusPctFromHits] + reflectedTaken + m.Ailments.ChillDamageTakenPct(now)
            + m.Ailments.FrozenDamageTakenPct(now) + HitDebuffTaken(m, spellHit, now)
            + (actorSource && !reflectedPhysical ? DamageTakenFromMonster(source, effects.Stats) : 0);
        if (g.MaximumShield > 0 && g.ShieldPool.Full) increasedTaken += effects[Stat.DamageTakenPlusPctWhileEsFull];
        double taken = MinionFortificationHitFactor(player, g, now)
            * CompanionshipDamageTaken(player, g, now) * LoyalFewDamageTaken(player, currentPlayer, now)
            * HallowedMonarchDamageTaken(link, currentPlayer) * MinionSoulEaterDamageTaken(g, now);
        if (area)
        {
            increasedTaken += effects[Stat.AreaDamageTakenFromHitsPlusPct];
            // A mixed hit shares both rolls across all of its damage types.
            if (RandomRolls.Chance(effects[Stat.TakeHalfAreaDamageFromHitPctChance], 100, random)) taken *= .5;
            if (RandomRolls.Chance(effects[Stat.VirtualTake20PctLessAreaDamageFromHitsPctChance], 100, random)) taken *= .8;
        }
        bool targetWasFullLife = MonsterOnFullLife(m);
        if (targetWasFullLife) increasedTaken += effects[Stat.DamageTakenPlusPctOnFullLife];
        if (effects[Stat.DamageTakenPlusPctIfNotHitRecentlyFinal] is int first and not 0
            && !(MinionItemEvents.TryGetValue(g, out var recent) && recent.Happened(StatConditions.BeenHit, now)))
            taken *= Math.Max(0, 1 + first / 100d);
        if (spellHit) increasedTaken += effects[Stat.BaseSpellDamageTakenPlusPct];
        if (meleeThornsContact && !projectileContact) increasedTaken += effects[Stat.MeleeDamageTakenPlusPct];
        if (projectileContact) increasedTaken += effects[Stat.ProjectileDamageTakenPlusPct];
        bool lowLifeBefore = MonsterOnLowLife(m);
        if (lowLifeBefore) increasedTaken += effects[Stat.DamageTakenPlusPctOnLowLife];
        int movingPhysical = effects[Stat.AdditionalPhysicalDamageReductionPctWhileMoving];
        int stationaryElemental = effects[Stat.ElementalDamageTakenPlusPctWhileStationary];
        bool moving = (movingPhysical != 0 || stationaryElemental != 0) && m.Walk.Moving(now);
        int prevented = 0;
        bool suppressed = false;
        if (spellHit && !acrobatics && !attack.CannotBeBlockedDodgedOrSuppressed)
        {
            suppressed = suppressionChance >= 100
                || suppressionChance > 0 && DamageModel.Suppresses((int)suppressionChance, random,
                    lucky: effects[Stat.SpellSuppressionChanceIsLucky] != 0, unlucky: false,
                    stable: effects[Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting] != 0);
            if (suppressed)
            {
                prevented = AllySuppressionEffect(effects, suppressedRecently);
                g.SuppressedAt = now;
            }
        }
        bool blocksAilments = AllyBlocksElementalAilments(source, effects, suppressed, now);
        if (suppressed && actorSource && !reflectedPhysical)
            AllySuppressedSpellLocked(player, g.Id, attacker, source, effects, now);
        var rejuvenation = RejuvenationTotemAt(player, m.Walk.Position(now));
        uint shieldBefore = g.Shield;
        long fireTaken = 0, keptNonChaos = 0;
        bool trackFire = !reflectedPhysical && effects[Stat.AttackBlockPctPer200FireHitDamageTakenRecently] != 0;
        long damage = 0, nonChaos = 0, damageAfterInterception = 0;
        int chaos = 0, retainedChaos = 0;
        double retainedPhysical = 0;
        var mitigated = DamagePacket.Empty;
        var unblockedMitigated = DamagePacket.Empty;
        int interceptedPct = 0;
        double soulDamageTaken = 1;
        long interceptedCarry = 0;
        var retainedHit = DamagePacket.Empty;
        if (link is { EffectId: "SoulLink" })
        {
            long linkEffect = LinkBuffPercent(player, g, link, currentPlayer, now);
            soulDamageTaken = SoulLinkDamageTaken(link, linkEffect);
            interceptedPct = Math.Clamp(ScaledLinkStat(link, Stat.SoulLinkGrantsTakePctOfHitDamageFromSoulLinkSourceEnergyShieldBeforeYou,
                linkEffect), 0, 100);
        }
        bool frostShield = source.Hostile && HasFrostShieldZones(player);
        bool checkRecoup = HasMinionItemStats(g);
        double physicalPreventedByArmour = 0;
        var damageToMitigate = PlayerDamageTaken.Shift(rolled, name => effects[name]);
        damageToMitigate = PlayerDamageTaken.Avoid(damageToMitigate, name => effects[name], random, out var avoided);
        var landed = PlayerDamageTaken.Landed(rolled, name => effects[name], avoided);
        double? hitArmour = null;
        double ArmourForHit() => hitArmour ??= GolemHitArmour(g, now, shieldBefore, projectileContact,
            !reflectedPhysical && !attack.Spell && !attack.Secondary && (projectileContact || attack.Ranged),
            !blocked || partialBlock, blockedRecently, suppressedRecently, random);
        int ninetyChance = effects[Stat.EnemyHitsPctChanceToTreatElementalResistancesAs90Pct];
        bool ninety = ninetyChance > 0 && damageToMitigate.Components.Any(component => DamageTypes.IsElemental(component.Type))
            && RandomRolls.Chance(ninetyChance, 100, random);
        foreach (var (type, range) in damageToMitigate.Components)
        {
            if (effects.IsImmuneTo(type) || (elementalImmune && type is DamageType.Fire or DamageType.Cold or DamageType.Lightning)) continue;
            var resistance = MonsterHitResistance(m, type, default, now);
            if (!reflectedPhysical) resistance = resistance with { Penetration = m.Effects.PreventsPenetration(type) ? 0 : Math.Max(0, MonsterPenetration(source.Effects, type)) };
            if (ninety && DamageTypes.IsElemental(type)) resistance = resistance with { Value = 90, Maximum = 90 };
            bool ignoreLightningResistance = type == DamageType.Lightning
                && effects[Stat.LightningResistanceDoesNotApplyToLightingDamage] != 0;
            int value = (int)Math.Round(ignoreLightningResistance ? range.Min
                : DamageModel.Mitigate(DamagePacket.Of(type, range.Min, range.Min), _ => resistance)[type].Min);
            if (type == DamageType.Physical && effects[Stat.NoPhysicalDamageReduction] == 0)
            {
                double armour = effects[Stat.KeystonePrismaticBulwark] == 0 && value > 0 ? ArmourForHit() : 0;
                double flatReduction = (effects.PhysicalReduction - CrushReduction(m, now) + (moving ? movingPhysical : 0)
                    + (m.Walk.Moving(now) ? 0 : effects[Stat.PhysicalDamageReductionRatingPctWhileNotMoving])) / 100.0;
                double reduction = Math.Min(.9, armour / Math.Max(1, armour + 5 * value) + flatReduction);
                if (moltenShell is not null && armour > 0)
                    physicalPreventedByArmour = Math.Max(0, value * (reduction - Math.Min(.9, flatReduction)));
                value = (int)Math.Round(value * (1 - reduction));
            }
            else if (value > 0 && MinionArmourShare(effects, type, blockedRecently) is > 0 and var share)
            {
                double armour = ArmourForHit() * share / 100;
                if (type == DamageType.Chaos)
                    value = (int)Math.Round(value * (1 - Math.Min(.9, armour / Math.Max(1, armour + 5 * value))));
                else
                {
                    int reduction = DamageModel.ArmourReduction((int)Math.Min(int.MaxValue, armour), value);
                    value = DamageModel.Reduce(value, (int)Math.Clamp(
                        (long)reduction + CompanionElementalReduction(m, now), 0, DamageModel.DamageReductionCap));
                }
            }
            else if (DamageTypes.IsElemental(type))
                value = (int)Math.Round(value * MonsterElementalReductionFactor(m, now));
            long flat = effects[PlayerDamageTaken.TypedFlat(type)];
            bool physicalAttack = type == DamageType.Physical && !reflectedPhysical && !attack.Spell && !attack.Secondary;
            if (type == DamageType.Physical && actorSource && !reflectedPhysical && source.Variety is { } beast
                && MonsterModRolls.HasVarietyTag(beast.Row, "beast"))
                flat += effects[Stat.PhysicalDamageTakenPlusVsBeasts];
            if (physicalAttack) flat += effects[Stat.PhysicalAttackDamageTakenPlus];
            if (spellHit) flat += (long)effects[Stat.SpellDamageTakenPlusPerBarkskinStack] * Math.Max(0, effects[Stat.CurrentBarkskinStacks]);
            value = (int)Math.Clamp(value + flat, 0, int.MaxValue);
            if (physicalAttack)
                value = WardBreakEffects.RangedPhysical(value, projectileContact, key => effects[key]);
            double increase = increasedTaken + effects[PlayerDamageTaken.TypedIncreased(type)] + AllyHitDebuffIncrease(m, type, now);
            bool elemental = DamageTypes.IsElemental(type);
            if (elemental) increase += (long)effects[Stat.ElementalDamageTakenPlusPct]
                + effects[Stat.BaseElementalDamageTakenWhenHitPlusPct] + (moving ? 0 : stationaryElemental);
            double typeTaken = effects.DamageTaken(spellHit, increase);
            value = (int)Math.Round(value * typeTaken * taken
                * GolemMeatShieldDamageFactor(g)
                * AllyFinalHitFactor(m, type, now)
                * soulDamageTaken
                * Math.Max(0, 1 + GolemStat(g.Own, Stat.VaalUpgradeMinionDamageTakenPlusPctFinal) / 100d));
            if (prevented != 0) value = DamageModel.Suppress(value, prevented);
            if (blocked && partialBlock && value > 0) unblockedMitigated = unblockedMitigated.Add(type, new(value, value));
            if (blocked && partialBlock) value = ActorScale.Saturate((long)value * PlayerDamageTaken.BlockedPct(type, key => effects[key]) / 100);
            if ((!blocked || partialBlock) && value > 0 && DamageTypes.IsElemental(type) && effects[Stat.BaseElementalDamageHeals] != 0)
            {
                RecoverMinionElementalDamageAsLife(m, value);
                continue;
            }
            if (value > 0)
            {
                mitigated = mitigated.Add(type, new(value, value));
                if (!blocked || partialBlock)
                {
                    if (rejuvenation is null)
                    {
                        int retained = TakePoolDamage(value, type == DamageType.Chaos);
                        if (type == DamageType.Physical) retainedPhysical = retained;
                        if (type == DamageType.Chaos) retainedChaos = retained;
                        if (trackFire && type == DamageType.Fire) fireTaken += retained;
                        if (retained > 0 && checkRecoup && (interceptedPct > 0 || frostShield))
                            retainedHit = retainedHit.Add(type, new(retained, retained));
                    }
                    else if (type == DamageType.Chaos) chaos = value;
                    else nonChaos += value;
                }
            }
        }
        // A type-specific block exception must actually pass some of this hit.
        if (actorSource && !reflectedPhysical && attack.Effect == MercenaryPestilentStrike && !attack.Damage.IsZero
            && (!blocked || partialBlock && !mitigated.IsZero))
            MarkMercenaryPestilentVictim(player, m, g.Id, m.RecipientDebuffRate, attacker, source, now);
        if (blocked && !partialBlock)
        {
            ChargeSpectreMoltenShell(player, g, moltenShell, physicalPreventedByArmour + mitigated[DamageType.Physical].Min, now);
            if (attack.CannotStun || unwavering || stunImmuneWhileBleeding || source.Effects[Stat.CannotStun] != 0
                || effects[Stat.CannotBeStunnedByBlockedHits] != 0) return false;
            long preBlockDamage = (long)Math.Round(mitigated.MinTotal);
            if (preBlockDamage > 0
                && (!suppressed || effects[Stat.CannotBeStunnedBySuppressedSpellDamage] == 0)
                && (attack.AlwaysStuns || source.Effects[Stat.AlwaysStun] != 0 || !(critical && mitigated[DamageType.Cold].Min > 0))
                && HitReaction.TryFlinch(m, MinionIncomingStun(source, attack, preBlockDamage, mitigated,
                    blocked: true, hasEnergyShield: shieldBeforeBlock > 0 && effects[Stat.KeystoneEldritchBattery] == 0), now, random))
            {
                g.Pending = null; g.Pulses.RemoveAll(p => p.Follows);
                player.Minions.OutputQueue.Add(new([], null, g.Id, m, PlayerMinions.OutputKind.Flinch, Until: m.FlinchUntil, Action: m.ActionGeneration));
            }
            return false;
        }
        if (rejuvenation is { } protection && nonChaos + chaos > 0)
        {
            int redirectable = (int)Math.Min(int.MaxValue, nonChaos);
            var kept = RedirectTotemHitLocked(protection.Owner, protection.Totem, redirectable, chaos,
                RejuvenationRedirectPct(protection.Owner, protection.Totem.Aura!), AreaTime(protection.Owner),
                protection.Owner == player ? currentPlayer : PlayerStatValues(protection.Owner));
            // Totem redirection reduces the mitigated hit before Soul Link and the minion's Energy Shield use it.
            for (long overflow = nonChaos - redirectable; overflow > 0;)
            {
                int chunk = (int)Math.Min(int.MaxValue, overflow);
                keptNonChaos += TakePoolDamage(chunk, false);
                overflow -= chunk;
            }
            keptNonChaos += TakePoolDamage(kept.NonChaos, false);
            retainedChaos = TakePoolDamage(kept.Chaos, true);
            double share = nonChaos > 0 ? keptNonChaos / (double)nonChaos : 0;
            retainedPhysical = mitigated[DamageType.Physical].Min * share;
            if (damageAfterInterception < mitigated.MinTotal && checkRecoup)
            {
                foreach (var (type, range) in mitigated.Components)
                    retainedHit = retainedHit.Add(type, type == DamageType.Chaos ? new(retainedChaos, retainedChaos) : range.Scale(share));
            }
            // The redirection path combines non-chaos types, so use fire's share of the retained hit.
            if (trackFire && nonChaos > 0)
                fireTaken = (long)(mitigated[DamageType.Fire].Min * (keptNonChaos / (double)nonChaos));
        }
        if (fireTaken > 0) GolemFireHits.GetOrCreateValue(g).RecordAmount(FireHitDamage, now, fireTaken);

        int TakePoolDamage(int value, bool isChaos)
        {
            if (value <= 0) return 0;
            if (interceptedPct > 0 && player.EnergyShield.Current > 0)
            {
                long share = interceptedCarry + (long)value * interceptedPct;
                int intercept = (int)(share / 100);
                interceptedCarry = share % 100;
                int absorbed = intercept - player.EnergyShield.Damage(intercept, bypass: false, now);
                if (absorbed > 0) player.Frames.Area?.Life.ChangedEnergyShield(player, InstanceProtocol.LifeReasonHit);
                value -= absorbed;
            }
            if (frostShield && value > 0)
                value = AbsorbFrostShield(player, m.Walk.Position(now), source.Walk.Position(now), value, now);
            damageAfterInterception += value;
            bool bypass = bypassByBlock ? !blocked : isChaos && !chaosNoBypass;
            damage += !bypassByBlock && !isChaos
                ? IncomingResourceDefences.Damage(g.ShieldPool, value, effects[IncomingResourceDefences.BypassStat], now)
                : g.ShieldPool.Damage(value, bypass, now);
            return value;
        }

        long damageForStun = damage + Math.Max(0L, (long)shieldBefore - g.Shield);
        PublishEnergyShieldLocked(player, g);
        uint lifeBefore = m.Life;
        if (damageAfterInterception > 0 && checkRecoup)
            RecoupMinionHit(g, damageAfterInterception < mitigated.MinTotal ? retainedHit : mitigated,
                now, suppressed, critical, actorSource && source.Hostile && !reflectedPhysical);
        uint lifeBeforeItemHit = m.Life;
        m.Life = (uint)Math.Max(0, (long)m.Life - damage);
        if (damage > 0) MinionHeldAtOneLife(player, g, now);
        if (!reflectedPhysical)
            RecordMinionItemDefence(g, now, spellHit, blocked, damageAfterInterception > 0,
                lifeBeforeItemHit > m.Life ? lifeBeforeItemHit - m.Life : 0);
        if (reflectedPhysical)
        {
            player.Minions.OutputQueue.Add(new([], "minion takes reflected physical damage", g.Id, m, PlayerMinions.OutputKind.Life));
            if (m.Life == 0) GolemDieLocked(player, g, now);
            else if (!MinionInstabilityLocked(player, g, now)) ShatteringIceGolemBurstLocked(player, g, now);
            return true;
        }
        if (suppressed && m.Life > 0)
        {
            long recovery = Math.Max(0, effects[Stat.RecoverXLifeOnSuppressingSpell])
                + m.MaxLife * (long)Math.Max(0, effects[Stat.RecoverPctMaximumLifeOnSuppressingSpell]) / 100;
            RecoverMinionLifeLocked(player, g, recovery);
            if (effects[Stat.RecoverXEnergyShieldOnSuppressingSpell] is > 0 and var recoverShield)
                RecoverMinionShieldLocked(player, g, recoverShield, now);
        }
        if (!blocked)
        {
            EnemyFortifyOnHitLocked(player, attacker, source, attack, rolled, m.MaxLife, m.Rarity, now);
            if (actorSource) QueueAttackHitSpellsLocked(player, attacker, source, attack, m.Walk.Position(now), now);
            if (!area && !attack.Ranged && !attack.Spell && !attack.Secondary)
                ArmYorishiIcePrison(player, attacker, source, attack, m.Walk.Position(now));
            if (actorSource && !reflectedPhysical && GolemBlockAttackerCurrent(player, attacker, source))
            {
                StealChargesOnMonsterHitLocked(player, attacker, source, g, now, random);
                EnemyHitAllyLocked(player, attacker, source, attack, effects, damageAfterInterception, retainedPhysical, retainedChaos, now);
                if (!attack.Spell && !attack.Secondary && !MonsterDamageSuppressed(source, now))
                {
                    MercenaryRelicOnAttackHitLocked(player, source, now);
                    GainEnemyTraumaLocked(player, attacker, source, attack, now);
                    GainMercenaryChainRage(player, attacker, source, attack, g.Id, m.Walk.Position(now), now);
                }
            }
            if (source.Hostile && m.Life > 0 && AilmentBearerLocked(player, g.Id, m.Walk.Position(now)) is { } bearer)
            {
                RedirectHitAilmentsLocked(player, bearer, attacker, source, attack, landed, RedirectedIgniteBase(player, source,
                    attack, landed, criticalFactor, m.Walk.Position(now), now), critical, area, projectileContact);
                blocksAilments = true;
            }
            if (!elementalImmune && !blocksAilments && m.Life > 0)
                AllyHitAilmentsLocked(player, g.Id, m, source, attack, mitigated, critical, suppressedRecently, lowLifeBefore, now, g);
            if (EqualisingPercent(player, source) is > 0 and var equalising)
            {
                uint equalisingLoss = HitResourceLoss(m.Life, m.MaxLife, equalising);
                m.Life -= equalisingLoss;
                if (equalisingLoss > 0) MinionHeldAtOneLife(player, g, now);
                uint removedShield = HitResourceLoss(g.Shield, g.MaximumShield, equalising);
                if (removedShield > 0 && g.ShieldPool.Spend(removedShield)) PublishEnergyShieldLocked(player, g);
            }
        }
        GolemWhenHitLocked(player, g, source, now, actorSource && !reflectedPhysical ? attacker : 0);
        ApplyPunishmentOnHitLocked(player, source, now);
        if (m.Life > 0)
        {
            ChargeSpectreMoltenShell(player, g, moltenShell, physicalPreventedByArmour
                + Math.Max(0, unblockedMitigated[DamageType.Physical].Min - mitigated[DamageType.Physical].Min), now);
            if (source.Hostile) MinionChargesWhenHitLocked(player, g, critical, spellHit, now, random, suppressed);
            if (mitigated.MinTotal > 0) SpectreDamagedLocked(player, g, now, random);
            if (!blocked)
            {
                var settings = MergeMonsterModAilments(attack.Ailments, source);
                if (blocksAilments) settings = settings with { NeverIgnite = true };
                AllyHostileAilmentsLocked(player, g, m, attacker, source, landed, critical, !attack.Spell && !attack.Secondary, now,
                    settings, (100 - prevented) / 100d, criticalFactor, spellHit, attack, meleeThornsContact && !projectileContact,
                    suppressedRecently);
                if (!attack.Secondary && mitigated.MinTotal > 0)
                    AllyContactDebuffsLocked(player, g.Id, m, source, attack, settings, mitigated, spellHit, critical, now,
                        targetWasFullLife, blocksAilments || elementalImmune, suppressedRecently);
            }
        }
        var from = source.Walk.Position(now);
        var to = m.Walk.Position(now);
        // Immediate kind 3 reaches the attacker's native result consumer; 0xffff never supplies a consuming action.
        // An attacker without an Actor (actorSource false, ArenaHazards.Hit) gets no 0x1af: the client would fault on it.
        if (actorSource)
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionHit(attacker, 0xffff, g.Id,
                flags: MonsterHitFlags(blocked, critical), kind: 0x03, code: HitCode(mitigated),
                angle: HitAngle(to.X - from.X, to.Y - from.Y)), null, g.Id, m, WorldId: attacker));
        player.Minions.OutputQueue.Add(new([], "golem takes damage", g.Id, m, PlayerMinions.OutputKind.Life));
        if (meleeThornsContact && actorSource && !projectileContact && (!blocked || partialBlock))
            AllyMeleeThornsLocked(player, attacker, source, effects, now, mitigated[DamageType.Physical].Min);
        if (m.Life == 0)
        {
            if (source.Hostile && g.Definition.Id == MistyReflectionEffect) MistyReflectionKilled(player, g, now);
            if (actorSource)
                QueueMercenaryHeraldKill(player, attacker, source, g.Id, to, now, (long)damage - lifeBefore,
                    m.Ailments.FrozenAtDeath(now));
            GolemDieLocked(player, g, now);
        }
        else if (MinionInstabilityLocked(player, g, now) || ShatteringIceGolemBurstLocked(player, g, now)) return true;
        else if (!(blocked && effects[Stat.CannotBeStunnedByBlockedHits] != 0) && !attack.CannotStun && !attack.Secondary
            && !unwavering && !stunImmuneWhileBleeding && source.Effects[Stat.CannotStun] == 0
            && (!suppressed || effects[Stat.CannotBeStunnedBySuppressedSpellDamage] == 0)
            && (attack.AlwaysStuns || source.Effects[Stat.AlwaysStun] != 0
                || !(critical && (blocked ? unblockedMitigated : mitigated)[DamageType.Cold].Min > 0))
            && HitReaction.TryFlinch(m, MinionIncomingStun(source, attack,
                blocked ? (long)Math.Round(unblockedMitigated.MinTotal) : damageForStun,
                blocked ? unblockedMitigated : mitigated,
                blocked: blocked,
                hasEnergyShield: (blocked ? shieldBeforeBlock : shieldBefore) > 0 && effects[Stat.KeystoneEldritchBattery] == 0), now, random))
        {
            g.Pending = null; g.Pulses.RemoveAll(p => p.Follows);
            player.Minions.OutputQueue.Add(new([], null, g.Id, m, PlayerMinions.OutputKind.Flinch, Until: m.FlinchUntil, Action: m.ActionGeneration));
        }
        return true;
    }

    static bool TryReserveSpectreIceShield(Player player, GolemState.Golem fighter, (int X, int Y) here, double now)
    {
        if (fighter.Monster.Effects[Stat.ChillEnemyWhenHitDurationMs] > 0
            || fighter.Abilities.FirstOrDefault(a => a.Effect == SpectreIceShield && GolemReady(fighter, a, now)) is not { } shield
            || !player.Area.MonstersNear(here, 35).Any(pair => pair.Value is { Hostile: true, Dead: false, Invulnerable: false }))
            return false;
        GolemReserveLocked(player, fighter, shield, 0, null, here, now);
        return true;
    }

    static void GolemWhenHitLocked(Player player, GolemState.Golem golem, SpawnedMonster source, double now, uint attacker)
    {
        if (golem.Monster.Life > 0) BeginGolemSaneRegeneration(golem, now);
        if (source.Dead || !source.Hostile) return;
        int Own(uint stat) => golem.Monster.Effects[stat];
        if (attacker != 0 && Own(Stat.ChillEnemyWhenHitDurationMs) is > 0 and var milliseconds
            && GolemBlockAttackerCurrent(player, attacker, source))
            InflictedLocked(player, source, source.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill,
                milliseconds / 1000d, now, Own, name => source.Effects[name], 1, stated: 10,
                default(MonsterElementalAilments.ShockRules), attachment: null, ownAilment: false),
                countAsInflicted: true, ownAilment: false);
        int groundLevel = golem.Definition.Kind == "AnimatedGuardian"
            && golem.Equipment.TryGetValue(PlayerInventories.Helmet, out var helmet)
            ? ItemModStats.LocalValue(helmet, ItemsFor(player).Mods, Stat.LocalDisplayCastLevelXShockGroundWhenHit)
            : 0;
        if (golem.Monster.Life > 0 && groundLevel > 0 && now >= golem.ItemShockedGroundReadyAt
            && SkillsFor(player).EffectRow(TriggeredShockedGroundEffect) is >= 0 and var effect)
        {
            var stats = SkillsFor(player).EffectStats(effect, groundLevel).ToDictionary(p => p.Item1, p => p.Item2);
            int chance = stats.GetValueOrDefault(Stat.CastWhenHitPct);
            double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 5000) / 1000d;
            if (duration > 0 && RandomRolls.Chance(chance, 100, player.IncomingHitRandom)
                && PlaceItemShockedGroundLocked(player, TriggeredShockedGroundEffect, golem.Monster.Walk.Position(now), now,
                    duration, 18, stats.GetValueOrDefault(Stat.ShockedGroundBaseMagnitudeOverride, 15), golem.Monster.Effects.Stats))
                golem.ItemShockedGroundReadyAt = now + SkillsFor(player).CooldownMs(effect, groundLevel) / 1000d;
        }
        int curseChance = Own(Stat.RandomCurseWhenHitPctIgnoringCurseLimit);
        var random = AreaRng(player);
        if (golem.Monster.Life > 0 && source is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Invulnerable: false }
            && RandomRolls.Chance(curseChance, 100, random) && RandomWhenHitHexes.Length > 0)
        {
            string hex = RandomWhenHitHexes[random.Next(RandomWhenHitHexes.Length)];
            var curse = ItemCurseStats(SkillsFor(player), hex, 1);
            if (curse.Count != 0)
                ApplyCurseDataLocked(player, source, 0, hex, curse, now, false, golem.Monster.Effects.Stats,
                    casterId: golem.Id, ignoresLimit: true);
        }
        if (RandomRolls.Chance(Own(Stat.ChanceToFreezeEnemiesFor1SecondWhenHitPct), 100, random))
            InflictedLocked(player, source, source.Ailments.Freeze(1, now, Own, name => source.Effects[name],
                AilmentArea(Own, _ => 0, spell: false), default, false), countAsInflicted: true, ownAilment: false);
    }

    static void RecoupMinionHit(GolemState.Golem fighter, DamagePacket taken, double now, bool suppressed, bool critical, bool enemyHit)
    {
        var body = fighter.Monster;
        int Get(uint key) => body.Effects[key];
        long additional = critical ? Get(Stat.DamageTakenFromCriticalsRecoupedAsLifePct) : 0;
        if (Get(Stat.DamageTakenWhileFrozenRecoupedAsLifePct) is int frozen and not 0
            && body.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0) additional += frozen;
        if (Get(Stat.DamageRecoupedAsLifePctIfLeechRemovedByFillingRecently) is int filled and not 0
            && MinionRegeneration.TryGetValue(fighter, out var recent)
            && MinionBlockRecent(recent.LeechFilledAt, now)) additional += filled;
        double life = UnscaledLifeRecoup(Get, taken, additional);
        double shield = UnscaledShieldRecoup(Get, taken, suppressed);
        int physical = enemyHit && taken[DamageType.Physical].Min > 0
            ? Get(Stat.RecoverPctEnergyShieldOver1SecondWhenYouTakePhysicalDamageFromEnemyHits) : 0;
        if (life <= 0 && shield <= 0 && physical <= 0) return;
        var windows = MinionRegeneration.GetOrCreateValue(fighter);
        void AddShield(double amount, double seconds)
        {
            if (amount > 0 && fighter.MaximumShield > 0 && !ShieldRecoupBlocked(Get))
                (windows.ShieldRecoup ??= new()).Add(now, amount * RecoupRate(Get, shield: true), seconds);
        }
        if (life > 0 && Get(Stat.LifeRecoupAppliesToEnergyShieldInstead) != 0)
            AddShield(life, LifeRecoupSeconds(Get));
        else if (life > 0)
        {
            if (!LifeRecovery.NonLeechBlocked(Get))
                (windows.LifeRecoup ??= new()).Add(now, life * RecoupRate(Get, shield: false), LifeRecoupSeconds(Get));
            // The triple-pool portion already contributes once to native shield recoup.
            if (Get(Stat.LifeRecoupAlsoAppliesToEnergyShield) != 0)
                shield += Math.Max(0, life - taken.MinTotal * Get(Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct) / 100d);
        }
        AddShield(shield, ShieldRecoupSeconds(Get));
        if (physical > 0) AddShield(fighter.MaximumShield * (physical / 100d), 1);
    }

    static bool HasMinionItemStats(GolemState.Golem fighter) =>
        fighter.Gear.Count > 0 || GolemStat(fighter.Player, Stat.MinionsGetShieldStatsInsteadOfYou) != 0;

    // Dominating Blow retains the slain monster's affixes. A sentinel with no gear
    // can still have on-hit charges and the recent-hit endurance generator.
    static bool HasMinionChargeSources(GolemState.Golem fighter) =>
        HasMinionItemStats(fighter) || fighter.InheritedMods.Mods.Count != 0;

    static void ApplyMinionItemCharges(Player player, GolemState.Golem fighter, ChargeEvent trigger,
        WeaponProfile weapon, double now, Random random)
    {
        if (fighter.ChargesFollowOwner || fighter.Monster.Dead || fighter.Monster.Life == 0) return;
        var effects = fighter.Monster.Effects;
        foreach (var gain in ChargeGains.Roll(player, trigger, key => effects[key], weapon, random))
            ApplyMinionChargeGain(player, fighter, gain, now);
    }

    static void ApplyMinionChargeGain(Player player, GolemState.Golem fighter, ChargeGains.Gain gain, double now)
    {
        var effects = fighter.Monster.Effects;
        if (gain.Count > 0)
        {
            GrantMinionChargeLocked(player, fighter, gain.Type, gain.Count, now, gain.ToMaximum);
            return;
        }
        ExpireMinionChargesLocked(player, fighter, now);
        if (fighter.CombatCharges is not { } charges || charges.Held(gain.Type) is not (> 0 and var held)) return;
        var limits = Charges.LimitsOf(gain.Type, key => effects[key], held,
            MinionChargeMaximum(fighter, fighter.Player, effects.Stats, gain.Type));
        int loss = gain.Count == ChargeGains.Gain.All ? int.MaxValue : -gain.Count;
        var (before, remaining) = charges.Lose(gain.Type, loss, limits);
        if (remaining != before)
        {
            PublishMinionChargeLocked(player, fighter, gain.Type, remaining,
                remaining <= limits.Minimum ? double.PositiveInfinity : charges.ExpiresAt(gain.Type), now);
            MinionChargeLossLocked(player, fighter, gain.Type, before - remaining, now);
        }
    }

    static void MinionChargesWhenHitLocked(Player player, GolemState.Golem fighter, bool critical, bool spell, double now,
        Random random, bool suppressed = false)
    {
        if (!HasMinionChargeSources(fighter) && fighter.Definition.Kind != "AnimatedGuardian") return;
        if (fighter.Monster.Effects[Stat.GainEnduranceChargePerSecondIfHaveBeenHitRecently] != 0)
            MinionChargeClocks.GetOrCreateValue(fighter).Hit(now);
        // Daresso's Defiance reads the effective charges before the hit takes them away.
        if (fighter.Monster.Effects[Stat.UniqueGainOnslaughtWhenHitDurationMsPerEnduranceCharge] is > 0 and var perCharge)
        {
            ExpireMinionChargesLocked(player, fighter, now);
            int endurance = MinionEffectiveCharges(fighter, fighter.Player, fighter.Monster.Effects.Stats, ChargeType.Endurance);
            if (endurance > 0)
                GainMinionOnslaughtLocked(player, fighter, now, endurance * (perCharge / 1000d));
        }
        ApplyMinionItemCharges(player, fighter, new ChargeEvent.WhenHit(critical) { Spell = spell, Suppressed = suppressed },
            default, now, random);
    }

    static bool ShatteringIceGolemBurstLocked(Player player, GolemState.Golem g, double now)
    {
        if (g.Definition.Kind != "Ice" || !g.Definition.Special || g.DeathBurstDone
            || g.Monster.Life * 2L > g.Monster.MaxLife
            || g.Abilities.FirstOrDefault(a => a.Effect == 4839) is not { } burst) return false;
        g.DeathBurstDone = true;
        GolemReserveLocked(player, g, burst, 0, null, g.Monster.Walk.Position(now), now);
        return true;
    }

    static StunHit MinionIncomingStun(SpawnedMonster source, MonsterAttack attack, long damage, DamagePacket taken,
        bool blocked = false, bool? hasEnergyShield = null)
    {
        bool melee = !attack.Spell && !attack.Ranged;
        return new(HitReaction.StunningDamage(damage, taken[DamageType.Physical].Min / Math.Max(1, taken.MinTotal), melee),
            ActorScale.Saturate((long)source.Effects[Stat.BaseStunThresholdReductionPlusPct]
                + attack.StunThresholdReductionPct),
            source.Effects[Stat.BaseStunDurationPlusPct], Melee: melee,
            Guaranteed: attack.AlwaysStuns || source.Effects[Stat.AlwaysStun] != 0)
        {
            Blocked = blocked,
            MonsterAttacker = true,
            HasEnergyShield = hasEnergyShield,
        };
    }

    static long MinionArmourAndEvasionIncrease(Func<uint, int> get) =>
        (long)get(Stat.GlobalDefencesPlusPct) + get(Stat.CombinedGlobalDefencesPlusPct)
        + get(Stat.CombinedArmourAndEvasionRatingPlusPct) + get(Stat.EvasionAndPhysicalDamageReductionRatingPlusPct);

    static int GolemEvasion(int level, SpawnedMonster? monster, Func<uint, int> get, double now)
    {
        int coldOvercap = 0;
        if (monster is not null && get(Stat.EvasionRatingIncreasedByOvercappedColdResistance) != 0)
        {
            var cold = MonsterHitResistance(monster, DamageType.Cold, default, now);
            coldOvercap = DamageModel.Overcap(cold.Value, cold.Maximum);
        }
        int lowLife = monster is not null && MonsterOnLowLife(monster) ? get(Stat.EvasionRatingPlusPctWhenOnLowLife) : 0;
        int onslaught = get(Stat.CurrentlyHasOnslaught) != 0 ? get(Stat.EvasionRatingPlusPctWhileOnslaughtIsActive) : 0;
        int basis = (Monsters.BaseEvasion(level) ?? 0) + get(Stat.BaseEvasionRating);
        int movement = monster?.Walk.Moving(now) == true
            ? get(Stat.EvasionRatingPlusPctWhileMoving) : get(Stat.EvasionRatingPlusPctWhileStationary);
        int fullLife = monster is not null && MonsterOnFullLife(monster) ? get(Stat.EvasionRatingPlusPctWhenOnFullLife) : 0;
        long increased = MinionArmourAndEvasionIncrease(get) + get(Stat.EvasionRatingPlusPct)
            + lowLife + fullLife + onslaught + coldOvercap + movement;
        double scaled = Math.Round(basis * Math.Max(0, 1 + increased / 100d));
        return (int)Math.Max(0, scaled * (1 + get(Stat.GraceAuraEvasionRatingPlusPctFinal) / 100.0));
    }

    static double GolemArmour(GolemState.Golem minion, double now) => GolemArmourRating(minion, now, minion.Shield, projectile: false);

    static double GolemHitArmour(GolemState.Golem fighter, double now, uint shieldBefore, bool projectile, bool ranged,
        bool roll, bool blockedRecently, bool suppressedRecently, Random random)
    {
        // Earlier components can already have depleted the shield when the first
        // armour-eligible component is reached. Use the pre-hit pool for the whole hit.
        double rating = GolemArmourRating(fighter, now, shieldBefore, projectile, blockedRecently);
        return AllyHitArmour(fighter.Monster.Effects, rating, ranged, roll, suppressedRecently,
            fighter.MaximumShield, shieldBefore, random);
    }

    static double AllyHitArmour(MonsterModEffects effects, double rating, bool ranged, bool roll,
        bool suppressedRecently, uint max, uint shieldBefore, Random random)
    {
        if (rating <= 0) return 0;
        if (roll)
        {
            int generic = effects[Stat.ChanceToDoubleArmourEffectOnHitPct];
            int fromSuppression = effects[Stat.SpellSuppressionChanceModifiersApplyToChanceToDoubleArmourEffectOnHitAtPctValue];
            long chance = generic + Math.Max(0L, MinionSuppressionChance(effects, suppressedRecently))
                * Math.Max(0, fromSuppression) / 100;
            int twice = (int)Math.Clamp(chance, 0, 100);
            int perMissing = effects[Stat.ChanceToDefendWith150PctArmourPctPer5PctMissingEnergyShield];
            int boosted = max == 0 || perMissing <= 0 ? 0
                : (int)Math.Min(100L, 20L * (max - Math.Min(max, shieldBefore)) / max * perMissing);
            if (twice > 0 || boosted > 0)
            {
                // One decision for the entire hit. Double armour takes priority over the 150% roll.
                int draw = random.Next(10000);
                if (draw < twice * 100) rating *= 2;
                else if (draw < twice * 100 + (100 - twice) * boosted) rating *= 1.5;
            }
        }
        if (ranged && effects[Stat.DefendWithPctArmourAgainstRangedAttacks] > 0)
            rating = EffectiveArmourForIncomingHit((int)Math.Min(int.MaxValue, rating), effects.Stats, ranged: true);
        return rating;
    }

    static int MinionArmourShare(MonsterModEffects effects, DamageType type, bool recentBlock)
    {
        if (type == DamageType.Chaos)
            return effects[Stat.BaseArmourAppliesToChaosDamage] != 0 ? 100
                : Math.Clamp(effects[Stat.BaseArmourPctAppliesToChaosDamage], 0, 100);
        if (!DamageTypes.IsElemental(type)) return 0;
        if (effects[Stat.KeystonePrismaticBulwark] != 0
            || type == DamageType.Lightning && effects[Stat.BaseArmourAppliesToLightningDamage] != 0) return 100;
        long share = effects[Stat.ArmourPctAppliesToFireColdLightningDamage];
        if (recentBlock) share += effects[Stat.ArmourPctAppliesToFireColdLightningDamageIfHaveBlockedRecently];
        if (type == DamageType.Lightning) share += effects[Stat.BaseArmourPctAppliesToLightningDamage];
        return (int)Math.Clamp(share, 0, 100);
    }

    static double GolemArmourRating(GolemState.Golem minion, double now, uint shield, bool projectile,
        bool? blockedRecently = null)
    {
        var effects = minion.Monster.Effects;
        if (effects[Stat.MinionsHaveNoArmourOrEnergyShield] != 0 || effects[Stat.YouHaveNoArmourOrEnergyShield] != 0
            || effects[Stat.NoPhysicalDamageReductionRating] != 0) return 0;
        int fireOvercap = 0;
        if (effects[Stat.ArmourIncreasedByOvercappedFireResistance] != 0)
        {
            var fire = MonsterHitResistance(minion.Monster, DamageType.Fire, default, now);
            fireOvercap = DamageModel.Overcap(fire.Value, fire.Maximum);
        }
        bool moving = minion.Monster.Walk.Moving(now);
        bool recentBlock = blockedRecently ?? MinionBlockRecent(minion.BlockedAt, now);
        return Math.Max(0L, (long)GolemStat(minion.Player, Stat.MinionPhysicalDamageReductionRating)
            + (minion.Definition.IsGolem ? GolemStat(minion.Player, Stat.GolemPhysicalDamageReductionRating) : 0)
            + effects[Stat.BasePhysicalDamageReductionRating]
            + (long)minion.Monster.MaxLife * effects[Stat.MaximumLifePctToAddAsMaximumArmour] / 100
            + (recentBlock ? effects[Stat.XArmourIfYouHaveBlockedRecently] : 0)
            + (moving ? 0 : effects[Stat.ArmourWhileStationary]))
            * Math.Max(0, 1 + (effects[Stat.PhysicalDamageReductionRatingPlusPct] + (double)fireOvercap
                + MinionArmourAndEvasionIncrease(key => effects[key])
                + (projectile ? effects[Stat.PhysicalDamageReductionRatingPlusPctAgainstProjectiles] : 0)
                + (moving ? 0 : effects[Stat.ArmourPlusPctWhileStationary])
                + (shield == 0 ? effects[Stat.ArmourPlusPctWhileNoEnergyShield] : 0)) / 100.0)
            * Math.Max(0, 1 + effects[Stat.BasaltFlaskArmourPlusPctFinal] / 100.0)
            * Math.Max(0, 1 + effects[Stat.DeterminationAuraArmourPlusPctFinal] / 100.0)
            * Math.Max(0, 1 + effects[Stat.ArmourPlusPctFinalFromSeismicCryBuff] / 100.0);
    }

    // ownerConsumed: the owner's own skill ended it (Death Wish, Bodyswap, a Reaper's meal): not a kill for Liege of the
    // Primordial, while a Dark Marionette still reforms after its delay.
    internal static void GolemDieLocked(Player player, GolemState.Golem g, double now, bool emitLife = true, bool canReform = true,
        bool ownerConsumed = false)
    {
        if (g.Monster.Dead && double.IsFinite(g.ReviveAt)) return;
        g.Monster.Dead = true; g.Monster.Life = 0; g.Monster.ActionGeneration++; g.Pending = null;
        GolemActionClocks.Remove(g);
        PendingFlinchTeardowns.Remove(g);
        PendingMinionSkillRefreshes.Remove(g);
        ResolveMercenaryAbsolutionDeath(player, g, now, canReform && !ownerConsumed);
        ResolveMercenaryPestilentMinionDeath(player, g, now, canReform && !ownerConsumed);
        ClearMinionAfflictionLocked(player, g);
        ClearMinionPestilentLocked(player, g);
        ClearGuardianDeathsOathLocked(player, g);
        ClearGuardianBootEffectsLocked(g);
        SyncGuardianTyrantResistance(player, g, 0, now);
        ClearAllyEquipmentEnemyAuras(player, g.Id);
        player.Minions.StatRevision++;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.Golems);   // the active-minion counts
        OwnedMinionDeathEffectsLocked(player, g, now, nativeDeath: !ownerConsumed && canReform);
        ClearSpectreSpecialAuras(player, g);
        ClearSharedMinionAuras(player, g.Id);
        ClearMinionFlasksLocked(player, g, now);
        ReconcileLinkedMinionModifiersLocked(player, g, now, dead: true);
        MinionLifeLeeches.Remove(g);
        MinionShieldLeeches.Remove(g);
        GolemSaneRegeneration.Remove(g);
        MinionRegeneration.Remove(g);
        MinionChargeClocks.Remove(g);
        GolemBlocks.Remove(g);
        GolemFireHits.Remove(g);
        ClearAllyArcaneSurgeLocked(player, g.Monster, g.Id);
        ClearMinionSoulEaterLocked(player, g);
        MinionFortification.Remove(g);
        ClearAscendedDominanceSunderLocked(g);
        player.Area.Buffs.Clear(g.Id, FortificationBuffRow, g.Id);
        if (g.Definition.Kind == "Phantasm")
        {
            player.Area.Buffs.Clear(player.Id, PhantasmalMightBuff, g.Id);
            player.Minions.StatRevision++;
        }
        ReconcileGuardianBlessingLocked(player);
        if (g.Definition.Kind == "AnimatedGuardian") RecordAnimatedGuardianDeath(player);
        g.ShieldPool.Empty();
        ExpireMinionChargesLocked(player, g, double.PositiveInfinity);
        PublishEnergyShieldLocked(player, g);
        foreach (var hazard in g.Hazards) if (hazard.Object is uint obj) player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(obj), null, WorldId: obj, RemovesObject: true));
        EndDotBuffLocked(player, g.Id, g.Monster.Ignites);
        EndDot(player, g.Id, ref g.Monster.Bleeds.Buff, g.Monster.Bleeds.BuffSource);
        EndDot(player, g.Id, ref g.Monster.Poisons.Buff, g.Monster.Poisons.BuffSource);
        if (g.SpectreBuff != 0)
        {
            player.Area.Buffs.Clear(g.Id, SpectreBuffRowValue(), g.Id);
            g.SpectreBuff = 0;
        }
        g.Monster.Ignites.Clear();
        g.Monster.Bleeds.Clear();
        g.Monster.Poisons.Clear();
        g.Hazards.Clear(); g.Pulses.Clear();
        g.ReviveAt = double.PositiveInfinity;
        // Liege of the Primordial: "Summoned Golems are Resummoned # seconds after being Killed". Only a kill (canReform and
        // not ownerConsumed),
        // only a golem of the roster, only while its owner lives; GolemsTick resummons it from the same source, in this
        // area (a dead golem is not saved, so an area change or logout cancels it), and unsummoning, recasting or the
        // golem limit remove it without coming here.
        if (canReform && !ownerConsumed && g.Definition.IsGolem && player.PlayerLife > 0
            && player.Golems.All.TryGetValue(g.Id, out var rostered) && ReferenceEquals(rostered, g)
            && GolemStat(g.Player, Stat.ReviveGolemsIfKilledByEnemiesMs) is int golemDelay and > 0)
            g.ReviveAt = now + golemDelay / 1000d;
        // Marionette reformation also follows a lethal Infernal Legion tick or a Minion Instability explosion.
        if (canReform && g.Definition.Kind == "Spectre"
            && g.Monster.Mods.Effects[Stat.ReviveSpectreIfKilledByEnemiesMs] is int delay and > 0)
        {
            g.ReviveAt = now + delay / 1000d;
            player.Summons.RefreshAt = 0;
            player.Minions.StatRevision++;
        }
        else if (canReform && player.Summons.Definitions.GetValueOrDefault(g.Id) is { Id: "RaiseSpectre", Persistent: true })
        {
            // The fallen spectre keeps its slot and source until it can recover in another area.
            g.ReviveAt = SpectreRecoveryOnAreaChange;
            SummonBodyDiesLocked(player, g, shown: true, now);
            ShowFallenSpectreLocked(player, g, now);
        }
        player.Golems.RefreshAt = 0;
        if (emitLife)
            player.Minions.OutputQueue.Add(new([], "golem died", g.Id, g.Monster, PlayerMinions.OutputKind.Life));
    }

    static int GolemSafeguardLocked(Player player, int damage, double now)
    {
        if (damage <= 0) return damage;
        var candidates = player.Golems.All.Values.Where(g => !g.Monster.Dead && g.Definition.Kind == "Stone" && g.Definition.Special)
            .Select(g => (G: g, Pct: GolemStat(g.OwnerBuff, Stat.MeleeDamageRemovedFromStoneGolemBeforeLifeOrEsPct)))
            .Where(c => c.Pct > 0)
            .OrderByDescending(c => c.Pct)
            .ThenBy(c => c.G.Id)
            .ToArray();
        if (candidates.Length == 0) return damage;
        int total = Math.Min(damage, (int)((long)damage * Math.Clamp(candidates.Max(g => g.Pct), 0, 100) / 100));
        int left = total;
        foreach (var (g, _) in candidates)
        {
            int share = Math.Min(left, (int)g.Monster.Life); g.Monster.Life -= (uint)share; left -= share;
            if (share > 0) MinionHeldAtOneLife(player, g, now);
            player.Minions.OutputQueue.Add(new([], "stone golem safeguards owner", g.Id, g.Monster, PlayerMinions.OutputKind.Life));
            if (g.Monster.Life == 0) GolemDieLocked(player, g, now);
            if (left == 0) break;
        }
        return damage - (total - left);
    }
}

using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record MonsterSummonParent(uint Id, SpawnedMonster Monster, bool DiesWithParent, bool DiesWhenDeleted, double? ActivationRange);
    static readonly RuleTable<SpawnedMonster, MonsterSummonParent> MonsterSummonParents = new();
    // A summoner those shares killed, until Owner's frame runs the kill.
    internal sealed class LifeShareKill(uint id, SpawnedMonster body)
    {
        public readonly uint Id = id;
        public readonly SpawnedMonster Body = body;
        public Player? Owner;
    }

    const ushort ProtectorBuff = 671; // melee_ancestor_totem_attack_speed
    sealed record ProtectorTotem(uint Id, SpawnedMonster Actor, int Range, int AttackSpeed);
    sealed class ProtectorOwner(uint id)
    {
        public readonly uint Id = id;
        public readonly List<ProtectorTotem> Totems = [];
        public int Presented;
    }
    static readonly RuleTable<GameArea, Dictionary<SpawnedMonster, ProtectorOwner>> ProtectorOwners = new();

    // Identity matters: a replacement actor under the same id is not this summon skill's parent.
    public static bool MonsterSummonerCurrentLocked(Player player, uint id, SpawnedMonster parent) =>
        CurrentGameWork && !player.Closed && !player.LeavingArea && !parent.Dead && parent.Life > 0
        && !(parent.Variety?.Row == 7363 && parent.ScriptHeld && double.IsPositiveInfinity(parent.TemporaryAllyUntil))
        && player.Area.Monsters.TryGetValue(id, out var held) && ReferenceEquals(held, parent);

    public static void EndElreonSummons(Player player, uint elreonId)
    {
        double now = AreaTime(player);
        foreach (var (id, child) in player.Area.Monsters.Concat(player.Area.DormantRoster))
            if (!child.Dead && child.Life > 0 && child.SummonerId == elreonId
                && child.Variety?.Row is 7513 or 7514 or 7516)
            {
                EndMonsterSummonLocked(player, id, child, now);
                MonsterSoulEaterDeathLocked(player.Area, id, child, now);
            }
    }

    public static void RegisterMonsterSummonLocked(SpawnedMonster child, uint id, SpawnedMonster parent,
        SkillCatalog.MonsterSummonInfo summon)
    {
        child.SummonerId = id;
        child.CombatParticipants = parent.CombatParticipants;
        child.NoRewards = summon.NoRewards;
        bool totemFollowsParent = child.Variety?.Row == 2634 && parent.Variety?.GrantedEffects?.Contains(ArchitectTotems) == true
            || summon.Effect >= 0 && parent.Effects[Stat.KillTrapsMinesAndTotemsOnDeath] != 0;
        if (summon.DiesWithParent || summon.DiesWhenParentDeleted || totemFollowsParent || summon.ParentActivationRange > 0)
            MonsterSummonParents.AddOrUpdate(child, new(id, parent,
                summon.DiesWithParent || totemFollowsParent, summon.DiesWhenParentDeleted || totemFollowsParent,
                summon.ParentActivationRange > 0
                    ? summon.ParentActivationRange * Math.Max(0, 1 + parent.Effects[Stat.AncestorTotemParentActivationRangePlusPct] / 100d)
                    : null));
        else MonsterSummonParents.Remove(child);
        // Minions whose death costs their summoner life (remove_parent_life_on_death_permyriad). The child is not
        // bound yet at admission, so its summoner names the area.
        if (summon.RemoveParentLifeOnDeathPermyriad > 0)
        {
            child.LifeShare = (id, parent, summon.RemoveParentLifeOnDeathPermyriad);
            if (parent.Binding is { } bound) Rosters.GetOrCreateValue(bound.Area).LifeShareMinions.Add(child);
        }
        if (child.Binding is { } binding && Rosters.TryGetValue(binding.Area, out var roster))
        {
            if (MonsterSummonParents.TryGetValue(child, out _)) roster.Summons[binding.Id] = child;
            else roster.Summons.Remove(binding.Id);
        }
    }

    static bool MonsterSummonMayAct(Player player, SpawnedMonster child, double now)
    {
        if (child.SummonerId is null || !MonsterSummonParents.TryGetValue(child, out var parent) || parent.ActivationRange is not double range)
            return true;
        return player.Area.Monsters.TryGetValue(parent.Id, out var held) && ReferenceEquals(held, parent.Monster)
            && !held.Dead && held.Life > 0 && Dist(child.Walk.Position(now), held.Walk.Position(now)) <= range;
    }
    static void RegisterProtectorTotemLocked(Player player, SpawnedMonster parent, uint parentId,
        SpawnedMonster child, uint childId, SkillCatalog.MonsterSummonInfo summon)
    {
        if (summon.Effect < 0) return;
        var stats = GolemData.Skill(SkillsFor(player), summon.Effect, parent.Level).Stats;
        int range = stats.GetValueOrDefault(Stat.AncestorTotemParentActiviationRange);
        int speed = stats.GetValueOrDefault(Stat.MeleeAncestorTotemGrantOwnerAttackSpeedPlusPctFinal);
        if (range <= 0 || speed <= 0) return;
        var owners = ProtectorOwners.GetValue(player.Area, _ => []);
        if (!owners.TryGetValue(parent, out var owner)) owners[parent] = owner = new(parentId);
        owner.Totems.Add(new(childId, child, range, speed));
    }

    static bool ProtectorTotemAlive(GameArea area, ProtectorTotem totem, double now) =>
        !totem.Actor.Dead && totem.Actor.Life > 0 && now < totem.Actor.ExpiresAt
        && (ReferenceEquals(area.Monsters.GetValueOrDefault(totem.Id), totem.Actor)
            || ReferenceEquals(area.DormantRoster.GetValueOrDefault(totem.Id), totem.Actor));

    static int ProtectorAttackSpeed(GameArea area, SpawnedMonster parent, ProtectorOwner owner, double now)
    {
        if (parent.Dead || parent.Life == 0) return 0;
        var origin = parent.Walk.Position(now);
        int strongest = 0;
        foreach (var totem in owner.Totems)
            if (totem.AttackSpeed > strongest && ProtectorTotemAlive(area, totem, now)
                && Dist(origin, totem.Actor.Walk.Position(now)) <= totem.Range)
                strongest = totem.AttackSpeed;
        return strongest;
    }

    static double ProtectorAttackSpeedFactor(Player player, SpawnedMonster parent, double now) =>
        ProtectorOwners.TryGetValue(player.Area, out var owners) && owners.TryGetValue(parent, out var owner)
            ? 1 + ProtectorAttackSpeed(player.Area, parent, owner, now) / 100d : 1;

    static void PresentProtectorBuffsLocked(Player player, double now)
    {
        if (!ProtectorOwners.TryGetValue(player.Area, out var owners)) return;
        foreach (var (parent, owner) in owners)
        {
            owner.Totems.RemoveAll(totem => !ProtectorTotemAlive(player.Area, totem, now));
            bool present = ReferenceEquals(player.Area.Monsters.GetValueOrDefault(owner.Id), parent)
                || ReferenceEquals(player.Area.DormantRoster.GetValueOrDefault(owner.Id), parent);
            int speed = present ? ProtectorAttackSpeed(player.Area, parent, owner, now) : 0;
            if (owner.Presented != speed)
            {
                owner.Presented = speed;
                if (speed > 0)
                    player.Area.Buffs.Set(owner.Id, BuffRows.Spec(ProtectorBuff, owner.Id,
                        new Dictionary<uint, int> { [Stat.MeleeAncestorTotemGrantedAttackSpeedPlusPctFinal] = speed }));
                else
                    player.Area.Buffs.Clear(owner.Id, ProtectorBuff, owner.Id);
            }
            if (!present || owner.Totems.Count == 0) owners.Remove(parent);
        }
    }

    // The runner owns this lifecycle, as it owns hostile AI. These are deaths without a killer or kill rewards.
    public static int TickMonsterSummonParentsLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return 0;
        int ended = 0;
        var tracked = Roster(player.Area).Summons;
        List<uint>? retired = null;
        foreach (var (id, child) in tracked)
        {
            if (!MonsterSummonParents.TryGetValue(child, out var parent) || child.Dead || child.Life == 0)
            {
                MonsterSummonParents.Remove(child);
                (retired ??= []).Add(id);
                continue;
            }
            if (!MonsterSummonParentEnded(player.Area, parent, out bool present))
            {
                if (present && child.Variety?.Row == MercenaryHolyRelicVariety
                    && MercenaryHolyRelics.TryGetValue(parent.Monster, out var relic) && ReferenceEquals(relic.Body, child))
                    FollowMercenaryRelic(player, parent.Monster, relic, now);
                continue;
            }
            EndMonsterSummonLocked(player, id, child, now);
            MonsterSoulEaterDeathLocked(player.Area, id, child, AreaTime(player));
            (retired ??= []).Add(id);
            ended++;
        }
        if (retired is not null) foreach (uint id in retired) tracked.Remove(id);
        // Buried summons join the roster only when they rise: their summoner's death ends them where they lie.
        foreach (var (id, child) in player.Area.DormantRoster)
            if (child.SummonerId is not null && !child.Dead && MonsterSummonParents.TryGetValue(child, out var parent)
                && MonsterSummonParentEnded(player.Area, parent, out _))
            {
                EndMonsterSummonLocked(player, id, child, now);
                ended++;
            }
        PresentProtectorBuffsLocked(player, now);
        return ended;
    }

    // Whether the summon dies now: its summoner died, or left the area, and the skill ends it for that.
    static bool MonsterSummonParentEnded(GameArea area, MonsterSummonParent parent, out bool present)
    {
        present = area.Monsters.TryGetValue(parent.Id, out var held) && ReferenceEquals(held, parent.Monster)
            || area.DormantRoster.TryGetValue(parent.Id, out held) && ReferenceEquals(held, parent.Monster);
        return present
            ? parent.DiesWithParent && (parent.Monster.Dead || parent.Monster.Life == 0)
            : parent.DiesWhenDeleted;
    }

    static void RemoveBuriedSummon(GameArea area, InstanceWorld? world, Player? player, uint id, SpawnedMonster child)
    {
        if (!ReferenceEquals(area.DormantRoster.GetValueOrDefault(id), child)) return;
        area.DormantRoster.Remove(id);
        world?.MonsterOrigins.TryRemove(id, out _);
        // In the area's frame, not the runner's queue: the others still get it if the runner leaves first.
        const string log = "buried summon goes with its parent";
        var gone = InstanceProtocol.RemoveObject(id);
        if (area.Owned || area.Driven) area.Delta.RemoveSharedObject(id, gone, log);
        else if (player is not null) player.Minions.OutputQueue.Add(new([], log, WorldId: id, RemovesObject: true));
        else area.Delta.RemoveSharedObject(id, gone, log); // no frame drives the area and no one is viewing
    }

    // A caller with no viewer passes the world, so a buried body still leaves it and every client.
    static void EndMonsterSummonLocked(Player? player, uint id, SpawnedMonster child, double now,
        InstanceWorld? unwatched = null)
    {
        child.Life = 0;
        child.Dead = true;
        child.ActionGeneration++;
        var at = child.Walk.Position(now);
        child.Walk.Teleport(at.X, at.Y, now);
        MonsterSummonParents.Remove(child);
        child.LifeShare = null;
        // A buried body has no death to show (clients are written life changes of risen monsters only): it goes.
        var world = player?.Instance.World ?? unwatched;
        var area = player?.Area ?? world?.Area;
        if (area is not null && ReferenceEquals(area.DormantRoster.GetValueOrDefault(id), child))
        {
            // The roster is the frame's: a module's cleanup runs outside it.
            if (area.Driven && !area.Owned) area.Defer(a => RemoveBuriedSummon(a, world, null, id, child));
            else RemoveBuriedSummon(area, world, player, id, child);
            return;
        }
        player?.Minions.OutputQueue.Add(new(InstanceEntities.StatsUpdate(id, [(Stat.HideMiniLifeBar, 1)]),
            "summon's parent ended", id, child, WorldId: id));
        player?.Minions.OutputQueue.Add(new([], "summon dies with its parent", id, child, PlayerMinions.OutputKind.Life));
    }

    // The runner charges a dead minion's share from its own tick, not from the kill: a hit, a projectile, a player's
    // minion, damage over time and a consumed corpse are then one case, charged once, and it does not matter who
    // killed it or whether that player is still here. A summon the server takes away drops its share first
    // (EndMonsterSummonLocked, RetireSummonedMonsters).
    public static void TickMonsterLifeShares(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var roster = Roster(player.Area);
        var minions = roster.LifeShareMinions;
        if (roster.LifeShareKills.Count == 0 && !minions.Exists(m => m.Dead || m.Life == 0)) return;
        using (ProjectileMutation(player, advance: false))
        {
            for (int i = minions.Count - 1; i >= 0; i--)
            {
                var minion = minions[i];
                if (!minion.Dead && minion.Life > 0) continue;
                if (minion.LifeShare is not { } share) { minions.RemoveAt(i); continue; }
                uint id = share.ParentId;
                // A buried summoner pays when it is back in the area.
                if (ReferenceEquals(player.Area.DormantRoster.GetValueOrDefault(id), share.Parent)) continue;
                minions.RemoveAt(i);
                minion.LifeShare = null;
                // The same actor, not only the same id.
                if (!player.Area.Monsters.TryGetValue(id, out var body) || !ReferenceEquals(body, share.Parent)
                    || body.Dead || body.Life == 0) continue;
                // As a hit (ApplyMonsterHitCoreLocked): a summoner that cannot be damaged (a Divine shrine's aura) pays
                // nothing, then or later.
                if (body.Effects.BaseCannotBeDamaged) continue;
                int loss = (int)Math.Clamp(
                    Math.Ceiling((double)body.MaxLife * share.Permyriad / 10_000.0), 1, int.MaxValue);
                uint before = body.Life;
                // Not a hit: no mitigation and no energy shield, but what keeps a monster alive still does.
                (body.Life, bool stageStarts) =
                    TakeAreaDamageLocked(player.Area, body, loss, ProjectileWorldTime(player));
                if (body.Kit.Count > 0) BossKits.TakeDamage(body, (long)before - body.Life);
                if (stageStarts) CommitBossStage(player, id, body, ProjectileWorldTime(player));
                if (body.ThresholdReached) QueueShareThreshold(player, id, body);
                if (body.Life != 0) continue;
                body.Aggro = false;
                body.Dead = true;
                BeginPortTransition(player, id, body);
                CleanupDeadMonsterLocked(player.Area, id, body);
                EndDot(player, id, ref body.Poisons.Buff, body.Poisons.BuffSource);
                // Here, not in the queued kill: the corpse may have left the area by then (VaalSouls.cs).
                CollectVaalSoulAtDeathLocked(LifeShareKillOwner(player, body), body);
                body.LifeShareKillPending = true;
                roster.LifeShareKills.Add(new(id, body));
            }
            QueueLifeShareKillsLocked(player, roster);
        }
    }

    // Its own method: a lambda over `player` in the tick would allocate its closure on every tick.
    static void QueueShareThreshold(Player player, uint id, SpawnedMonster body) =>
        player.KillShares.Enqueue(_ => QuestThreshold(player, id, body));

    // Each kill runs from its owner's share queue, so one that fails does not take the others with it. An owner who
    // disconnects or changes area before that leaves it listed, and the runner queues it again for someone here.
    // No player landed it, so it is nobody's own on-kill effect (Gravebind may still credit it).
    static void QueueLifeShareKillsLocked(Player runner, MonsterRoster roster)
    {
        var area = runner.Area;
        bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
        foreach (var kill in roster.LifeShareKills)
        {
            if (kill.Owner is { } held && Here(held) && !HardcoreProgressBlocked(held)) continue;
            var owner = LifeShareKillOwner(runner, kill.Body);
            if (ReferenceEquals(owner, kill.Owner)) continue;
            kill.Owner = owner;
            owner.KillShares.Enqueue(async p =>
            {
                if (!ReferenceEquals(kill.Owner, p)) return;
                // Gone, or a Hardcore death since it was queued: the runner's next tick queues it
                // for someone else, if anyone.
                if (!Here(p) || HardcoreProgressBlocked(p)
                    && LifeShareKillOwner(p, kill.Body) != p) { kill.Owner = null; return; }
                using (ProjectileMutation(p, advance: false))
                {
                    // The body's flag, too: after a reload the new module's roster lists the kill again.
                    if (!roster.LifeShareKills.Remove(kill) || !kill.Body.LifeShareKillPending) return;
                    kill.Body.LifeShareKillPending = false;
                }
                await MonsterKilled(p, kill.Id, kill.Body, byMinion: true, byHit: false);
            });
        }
    }

    // As DotKilled, whoever's hit landed last on the summoner, else the runner; but with no such hitter a living player
    // comes before a dead one. A dead Hardcore character is passed over: its kill gives nobody experience, items or
    // quests (MonsterKilledBy). Another player still loading into the area is passed over too, as in SharedKills.
    static Player LifeShareKillOwner(Player runner, SpawnedMonster body)
    {
        bool Can(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, runner.Area)
            && !HardcoreProgressBlocked(p) && (p == runner || p.Connection.PlayerSent);
        if (body.LastHitBy is { } by && Can(by)) return by;
        IEnumerable<Player> others = runner.Instance?.PlayersExcept(runner.Id) ?? [];
        return others.Prepend(runner).Where(Can).OrderByDescending(p => p.PlayerLife > 0).FirstOrDefault() ?? runner;
    }

    public static IDisposable CleanupMonsterSummons() => new MonsterSummonCleanup();
    sealed class MonsterSummonCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var instance in Program.Instances.Snapshot())
            {
                var world = instance.World;
                if (ProtectorOwners.TryGetValue(world.Area, out var owners))
                    foreach (var owner in owners.Values)
                        if (owner.Presented > 0) world.Area.Buffs.Clear(owner.Id, ProtectorBuff, owner.Id);
                var viewer = world.Runner;
                if (viewer is null || viewer.Closed || viewer.LeavingArea || !ReferenceEquals(viewer.Instance, instance))
                    viewer = null;
                foreach (var (id, child) in world.Area.Monsters.Concat(world.Area.DormantRoster))
                    if (!child.Dead && (MonsterSummonParents.TryGetValue(child, out _)
                        || (IsEssenceExplosiveInsect(child.Variety?.Id) || child.Variety?.Id == ToxicVolatile)
                            && child.SummonerId is not null))
                        EndMonsterSummonLocked(viewer, id, child, world.Clock.Elapsed.TotalSeconds, world);
            }
        }
    }
}

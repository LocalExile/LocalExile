using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record MonsterSummonParent(uint Id, SpawnedMonster Monster, bool DiesWithParent, bool DiesWhenDeleted, double? ActivationRange);
    static readonly RuleTable<SpawnedMonster, MonsterSummonParent> MonsterSummonParents = new();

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
                EndMonsterSummonLocked(player, id, child, now);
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
        return present ? parent.DiesWithParent && (parent.Monster.Dead || parent.Monster.Life == 0) : parent.DiesWhenDeleted;
    }

    // A caller with no viewer passes the world, so a buried body still leaves it.
    static void EndMonsterSummonLocked(Player? player, uint id, SpawnedMonster child, double now,
        InstanceWorld? unwatched = null)
    {
        child.Life = 0;
        child.Dead = true;
        child.ActionGeneration++;
        var at = child.Walk.Position(now);
        child.Walk.Teleport(at.X, at.Y, now);
        MonsterSummonParents.Remove(child);
        // A buried body has no death to show (clients are written life changes of risen monsters only): it goes.
        var world = player?.Instance.World ?? unwatched;
        var area = player?.Area ?? world?.Area;
        if (area is not null && ReferenceEquals(area.DormantRoster.GetValueOrDefault(id), child))
        {
            area.DormantRoster.Remove(id);
            world?.MonsterOrigins.TryRemove(id, out _);
            player?.Minions.OutputQueue.Add(new([], "buried summon goes with its parent", WorldId: id, RemovesObject: true));
            return;
        }
        player?.Minions.OutputQueue.Add(new(InstanceEntities.StatsUpdate(id, [(Stat.HideMiniLifeBar, 1)]),
            "summon's parent ended", id, child, WorldId: id));
        player?.Minions.OutputQueue.Add(new([], "summon dies with its parent", id, child, PlayerMinions.OutputKind.Life));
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
                        || IsEssenceExplosiveInsect(child.Variety?.Id) && child.SummonerId is not null))
                        EndMonsterSummonLocked(viewer, id, child, world.Clock.Elapsed.TotalSeconds, world);
            }
        }
    }
}

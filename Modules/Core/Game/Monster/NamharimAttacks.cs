using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class NamharimAttacks
{
    internal const int VineTrap = 11303, Entangle = 9204;
    internal const int FirstAmbush = 11295, SecondAmbush = 11296, AmbushImpact = 11297;
    internal const int ProwlCast = 11343, ProwlSpike = 11344, ProwlTrigger = 11345;
    const ushort VinesBuff = 2031;
    const string VineModel = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_boss/scale/vine_entrap.ao";
    const int VineCount = 10, SlowPerVine = -5;
    const double DistancePerVine = 2;

    internal static bool IsNamharim(MonsterCatalog.Variety? variety) => variety?.Row == 8654;

    internal static bool IsAmbush(MonsterCatalog.Variety? variety, int? effect) =>
        IsNamharim(variety) && effect is (FirstAmbush or SecondAmbush);

    internal static bool IsProwl(MonsterCatalog.Variety? variety, int? effect) =>
        IsNamharim(variety) && effect == ProwlCast;

    internal static (int X, int Y) ProwlEnd(Player player, SpawnedMonster boss,
        (int X, int Y) from, (int X, int Y) aim)
    {
        var stats = GolemData.Skill(SkillsFor(player), ProwlCast, boss.Level).Stats;
        int minimum = stats.GetValueOrDefault(Stat.Of("leap_slam_minimum_distance"), 20);
        int maximum = stats.GetValueOrDefault(Stat.Of("wall_maximum_length"), 70);
        double distance = Math.Clamp(ArenaHazards.Distance(from, aim), minimum, maximum);
        var direction = GroundSlamWave.Direction(from, aim);
        var end = (from.X + (int)Math.Round(direction.X * distance), from.Y + (int)Math.Round(direction.Y * distance));
        return ArenaHazards.Landing(player, boss, from, end);
    }

    internal static async Task Prowl(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) from, (int X, int Y) end, double start, double seconds, ushort sequence)
    {
        if (from == end || boss.Kit.FirstOrDefault(skill => skill.Effect == ProwlSpike)?.Attack is not { } spike) return;
        var trigger = ClientTables.TableOrNull("GeometryTrigger")?.Row(174);
        if (trigger is not { } row || row.Int("GrantedEffect") != ProwlSpike) return;
        int interval = row.Int("__col26"), duration = row.Int("__col4");
        if (interval <= 0 || duration <= 0) return;
        // Sample each spike in the middle of its segment, before the next order takes over.
        for (double offset = interval / 2d; offset < duration; offset += interval)
        {
            double at = start + seconds * offset / duration;
            if (!await WaitMonsterActionTime(player, id, boss, action, at)) return;
            var point = boss.Walk.Position(at);
            if (!await SendMonsterAction(player, id, boss, action, () => InstanceProtocol.InstantAction(id, spike.SkillId,
                point.X, point.Y, point, targetObjectId: 0, sequence: sequence, triggered: true))) return;
            await MonsterAreaHit(player, id, boss, spike, action, point, spike.AreaRadius * boss.Effects.AreaScaleFactor, sequence);
        }
    }

    internal static async Task Ambush(Player player, uint id, SpawnedMonster boss, MonsterAttack attack, int action)
    {
        if (boss.Kit.FirstOrDefault(skill => skill.Effect == AmbushImpact)?.Attack is not { } impact) return;
        bool second = attack.Effect == SecondAmbush;
        double factor = MonsterActionFactor(boss, AreaTime(player));
        if (factor <= 0) return;

        var instance = player.Instance;
        var start = AreaTime(player);
        bool wasImmune = boss.DamageImmune, wasNonBlocking = boss.NonBlocking;
        bool hidden = false;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            start = AreaTime(player);
            boss.BusyUntil = Math.Max(boss.BusyUntil, start + (1.85 + attack.Seconds) / factor);
            return InstanceProtocol.AnimationUpdate(id, 0, 14, (float)factor);
        })) return;

        try
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, start + 1.2 / factor)) return;
            using (ProjectileMutation(player))
            {
                boss.DamageImmune = true;
                boss.NonBlocking = true;
            }
            hidden = true;
            await SetMonsterStateAsync(player, id, boss, "no_render", 1);
            if (!await WaitMonsterActionTime(player, id, boss, action, start + 1.85 / factor)) return;

            double begins = 0;
            (int X, int Y) origin = default, landing = default;
            ushort sequence = player.NextActionSequence();
            if (!await SendMonsterAction(player, id, boss, action, () =>
            {
                begins = AreaTime(player);
                origin = boss.Walk.Position(begins);
                var aim = player.Walk.Position(begins);
                var dir = GroundSlamWave.Direction(origin, aim);
                double travel = Math.Min(50.6, ArenaHazards.Distance(origin, aim));
                landing = CampaignBossHelpers.WalkableNear(player, (origin.X + (int)Math.Round(dir.X * travel),
                    origin.Y + (int)Math.Round(dir.Y * travel)));
                if (player.Barrier.Contains(landing)) landing = origin;
                return InstanceProtocol.ActionStartedNow(id, origin.X, origin.Y, landing.X, landing.Y, attack.SkillId,
                    sequence, player.MonsterOrderFlags, targetObjectId: 0);
            })) return;

            if (second && !await WaitMonsterActionTime(player, id, boss, action, begins + .3 / factor)) return;
            await Reveal();
            double[] contacts = second ? [.957, 1.111, 1.250] : [.950, 1.147, 1.298];
            if (!await WaitMonsterActionTime(player, id, boss, action, begins + contacts[0] / factor)) return;
            if (!await SendMonsterAction(player, id, boss, action, () =>
            {
                if (!player.Layout.WalkableFor(landing.X, landing.Y, 0) || player.Barrier.Contains(landing))
                    landing = origin;
                boss.Walk.Teleport(landing.X, landing.Y, AreaTime(player));
                return InstanceProtocol.Teleport(id, landing.X, landing.Y);
            })) return;
            foreach (double contact in contacts)
            {
                if (!await WaitMonsterActionTime(player, id, boss, action, begins + contact / factor)) return;
                if (!await SendMonsterAction(player, id, boss, action, () => InstanceProtocol.InstantAction(id, impact.SkillId,
                    landing.X, landing.Y, landing, targetObjectId: 0, sequence: sequence, triggered: true))) return;
                await MonsterAreaHit(player, id, boss, impact, action, landing,
                    impact.AreaRadius * boss.Effects.AreaScaleFactor, sequence);
            }
        }
        finally
        {
            await Reveal();
        }

        async Task Reveal()
        {
            if (!hidden) return;
            hidden = false;
            var viewer = Viewer(player, instance);
            using (ProjectileMutation(viewer ?? player))
            {
                boss.DamageImmune = wasImmune;
                boss.NonBlocking = wasNonBlocking;
            }
            if (viewer is not null && MonsterPresent(viewer, id, boss))
                await SetMonsterStateAsync(viewer, id, boss, "no_render", 0);
        }
    }

    static Player? Viewer(Player owner, InstanceState instance) =>
        ReferenceEquals(owner.Instance, instance) && !owner.Closed && !owner.LeavingArea ? owner
            : instance.PlayersExcept(owner.Id).FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea);

    internal static async Task PlantVineTrap(Player player, uint id, SpawnedMonster boss, int action, (int X, int Y) aim,
        double start, double seconds)
    {
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * .418)) return;
        var at = CampaignBossHelpers.WalkableNear(player, aim);
        if (player.Barrier.Contains(at)) return;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss);
        uint trap = player.TakeObjectId();
        // The server owns arming and contact. Show the trap's native model for its lifetime.
        var vine = new EffectObject(at.X, at.Y, VineModel);
        if (!await SendWorldCreate(player, trap,
                () => InstanceEntities.CreateObject(trap, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), vine.Blob()),
                null, still: Current, wake: true, awaitBirth: false)) return;
        SendAfter(player, .55, WatchTrap);

        async Task WatchTrap()
        {
            Player[] caught = [];
            try
            {
                double until = AreaTime(player) + 8;
                while (Current() && AreaTime(player) < until)
                {
                    double now = AreaTime(player);
                    caught = instance.Presence.PlayersExcept(player.Id).Prepend(player)
                        .Where(peer => CanEntangle(peer) && !InGracePeriod(peer) && !HasPlayerDebuff(peer, VinesBuff)
                            && ArenaHazards.Distance(at, peer.Walk.Position(now)) <= 6)
                        .ToArray();
                    if (caught.Length > 0) break;
                    await AreaDelay(player, .05);
                }
            }
            finally
            {
                if (Viewer(player, instance) is { } viewer)
                    await SendWorldRemoval(viewer, trap);
            }
            await Task.WhenAll(caught.Select(BindUntilMovement));
        }

        bool CanEntangle(Player peer) => !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0
            && ReferenceEquals(peer.Instance, instance);

        async Task BindUntilMovement(Player peer)
        {
            object holder = new();
            double distance = 0;
            var last = peer.Walk.Position(AreaTime(peer));
            try
            {
                int vines = VineCount;
                while (Current() && CanEntangle(peer) && vines > 0)
                {
                    await HoldPlayerDebuff(peer, holder, VinesBuff, id, new Dictionary<uint, int>
                    {
                        [Stat.GraspingVinesMovementSpeedPlusPctFinal] = SlowPerVine * vines,
                        [Stat.YourTravelSkillsAreDisabled] = 1,
                    });
                    int remaining = vines;
                    while (Current() && CanEntangle(peer) && remaining == vines)
                    {
                        await AreaDelay(peer, .05);
                        var next = peer.Walk.Position(AreaTime(peer));
                        distance += ArenaHazards.Distance(last, next);
                        last = next;
                        remaining = Math.Max(0, VineCount - (int)(distance / DistancePerVine));
                    }
                    vines = remaining;
                }
            }
            finally
            {
                await ReleasePlayerDebuff(peer, holder);
            }
        }
    }
}

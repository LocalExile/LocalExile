using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryStormRain = 12014;
    const string StormRainEffect = "StormRain";
    const string StormRainConduit = "StormRainAltX";
    const string StormRainFence = "StormRainAltY";
    const ushort StormRainBeamRow = 456;
    const string StormRainArrowType = "Metadata/MiscellaneousObjects/PrismaticRainLightningArrow";
    const double StormRainBeamSeconds = .325;
    const int StormRainLinkRange = 60;

    static bool IsStormRain(string? id) => id is StormRainEffect or StormRainConduit or StormRainFence;

    static int StormRainArrowCount(Func<uint, int> get, int count, bool mirage = false) =>
        get(Stat.ModifiersToProjectileCountDoNotApply) != 0 || get(Stat.MaximumNumberOfProjectilesToFireIs1) != 0
            ? 1 : Math.Clamp(count
            + get(Stat.StormRainNumAdditionalArrows) + (mirage ? get(Stat.MirageArcherNumberOfAdditionalProjectiles) : 0), 1, 256);

    static int StormRainBeamInterval(Func<uint, int> get)
    {
        double frequency = Math.Max(.01, 1 + get(Stat.PrismaticRainBeamFrequencyPlusPct) / 100d);
        return (int)Math.Clamp(Math.Truncate(get(Stat.PrismaticRainBeamBaseFrequencyMs) / frequency), 1, int.MaxValue);
    }

    public static void ReleaseStormRain(ProjectileSession session, ProjectileUse use, string effect, ushort skill, int effectRow,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> playerStats, double? actionStart)
    {
        var player = session.Player;
        var shot = use.Payload as ProjectileOffense;
        bool companion = use.Payload is ObjectProjectileOffense;
        int Get(uint stat) => own.GetValueOrDefault(stat) + playerStats.GetValueOrDefault(stat);
        int count = StormRainArrowCount(Get, use.Profile.Count, shot?.Mirage == true);
        int limit = Math.Clamp(Get(Stat.NumberOfAllowedStormArrows), 1, 100);
        int pulses = Math.Clamp(Get(Stat.StormRainPulseCount), 1, 100);
        long period = ProjectileRuntime.Time(StormRainBeamInterval(Get) / 1000d);
        var area = companion
            ? NonPlayerSkillAreaStats(player, own, effectRow, playerStats)
            : SkillAreaStats(player, own, effectRow, playerStats);
        int Radius(int basis) => SkillArea.Radius(basis, area.GetValueOrDefault, spell: false);
        int radius = Radius(10);
        int halfWidth = Radius(6);
        int speed = companion ? Get(Stat.AttackSpeedPlusPct) + (Get(Stat.ProjectileSpeedPlusPct) + Get(Stat.BaseArrowSpeedPlusPct)) / 2 : RainOfArrowsFallSpeed(player, skill, playerStats, own, shot!.FromTotem,
            selfUsed: !shot.Mirage && !shot.FromTotem && !shot.FromTrapOrMine);
        double fallTime = 100d / (100 + Math.Max(-99, speed));
        long now = session.Runtime.Now;
        // 3.29.3c PrismaticRain uses a .30 s delay before the first arrow falls, a .25 s fall
        // animation, and a .07 s placement interval. Fall speed scales the delay and interval.
        double start = actionStart ?? now / (double)ProjectileRuntime.QuantaPerSecond;
        var source = companion || shot is { FromTotem: true } or { Mirage: true } or { FromTrapOrMine: true }
            ? use.Origin : ProjectileSession.Vector(player.Walk.Position(start));
        var offset = use.Aim - source;
        double reach = companion ? use.Profile.Range : Math.Max(0, WeaponFor(player).Range + Get(Stat.AttackMaximumActionDistancePlus));
        var requested = offset.Length > reach ? source + offset.Unit * reach : use.Aim;
        var aim = ((int)Math.Round(requested.X), (int)Math.Round(requested.Y));
        var origin = ((int)source.X, (int)source.Y);
        var layout = player.Layout;
        var sight = layout.Sight;
        var barriers = player.SightBarrier;
        bool Walkable((int X, int Y) p) => p.X >= 0 && p.Y >= 0
            && (layout.GridW <= 0 || p.X < layout.GridW) && (layout.GridH <= 0 || p.Y < layout.GridH)
            && layout.WalkableFor(p.X, p.Y, 0) && !player.Barrier.Contains(p);
        bool Visible((int X, int Y) from, (int X, int Y) to) => (sight is null || !ClientPathfinder.LineBelow(from, to, sight, 1))
            && (barriers.Count == 0 || !ClientPathfinder.Line(from, to).Any(barriers.Contains));
        if (!Walkable(aim) || !Visible(origin, aim))
        {
            var last = origin;
            foreach (var cell in ClientPathfinder.Line(origin, aim))
            {
                if (!Walkable(cell) || barriers.Contains(cell)) break;
                // The native action backs up to a cell with three units of clearance when the aim is outside the floor.
                if (layout.WalkableFor(cell.X, cell.Y, 2)) last = cell;
            }
            aim = last;
        }
        use = use with { Origin = source, Aim = ProjectileSession.Vector(aim) };
        long landAt = Math.Max(now, ProjectileRuntime.Time(start + .25 + .3 * Math.Min(2.4, fallTime)));
        long spacing = ProjectileRuntime.Time(.07 * Math.Clamp(fallTime, .5, 2));
        double facing = Math.Atan2(use.Aim.X - source.X, source.Y - use.Aim.Y);
        var plan = new StormRainPlan(effect, limit, pulses, period, halfWidth, shot?.FromTotem == true ? use.Emitter : use.Owner);
        int spread = Radius(7);
        var shift = new AnimationVariantSelector.NativeRandom([use.Sequence, 0, use.Emitter.Id, use.RepeatsLeft, 0, 0, 0, 0]);
        foreach (var (point, step) in StormRainLandings(use, count, spread, Clear))
        {
            var landing = session.StormRainArrowNear(point) ? Separate(point, shift.Range(0, MathF.Tau)) : point;
            long due = landAt + step * spacing;
            var queued = session.PrepareLanding(use, landing, radius, step, due);
            session.Runtime.Schedule(due, () =>
            {
                if (!session.Active || player.PlayerLife == 0 || use.CanEmit?.Invoke() == false)
                {
                    queued?.Dispose();
                    return;
                }
                session.Land(use, landing, new("Storm Rain landing", radius), queued);
                if (!session.Active || player.PlayerLife == 0 || use.CanEmit?.Invoke() == false) return;
                if (companion || shot is { Mirage: true } or { FromTrapOrMine: true } or { FromTotem: true })
                    session.RainArt(landing, Art.Animated("storm_rain_impact", 0), .75, radius);
                session.PlantStormRain(landing, (float)facing, use, plan);
                if (ServerTrace.Projectiles)
                    Console.WriteLine($"[storm-rain] plant {effect} seq={use.Sequence} aim={use.Aim} at={landing} t={session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond:F6}");
            });
        }

        bool Clear(ProjectileVector p)
        {
            var cell = ((int)p.X, (int)p.Y);
            return Walkable(cell) && Visible(cell, aim);
        }

        ProjectileVector Separate(ProjectileVector point, float angle)
        {
            var from = ((int)point.X, (int)point.Y);
            var to = ((int)point.X + (int)MathF.Floor(MathF.Sin(angle) * 7 + .5f),
                (int)point.Y + (int)MathF.Floor(-MathF.Cos(angle) * 7 + .5f));
            var last = from;
            foreach (var candidate in ClientPathfinder.Line(from, to))
            {
                if (sight?.Invoke(candidate.X, candidate.Y) == 0 || barriers.Contains(candidate)) break;
                if (Walkable(candidate)) last = candidate;
            }
            return ProjectileSession.Vector(last);
        }
    }

    static void ReleaseMercenaryStormRain(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence, double startedAt)
    {
        var area = player.Area;
        var session = EncounterProjectiles(player);
        if (!session.Active) return;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryStormRain, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = StormRainArrowCount(Get, Math.Max(1, Get(Stat.BaseNumberOfArrows))
            + Get(Stat.NumberOfAdditionalProjectiles) + monster.Effects.AdditionalProjectiles);
        int limit = Math.Clamp(Get(Stat.NumberOfAllowedStormArrows), 1, 100);
        int pulses = Get(Stat.StormRainPulseCount);
        System.Diagnostics.Debug.Assert(limit == 100 && pulses == 4);

        var caster = session.ActorKey(id, monster);
        var origin = ProjectileSession.Vector(from);
        var target = ProjectileSession.Vector(aim);
        bool Current() => MonsterAreaAlive(area, id, monster) && monster.Hostile;
        var use = new ProjectileUse(new("Storm Rain"), caster, caster, 2, origin, target)
        {
            Sequence = sequence,
            CanEmit = Current,
            Payload = new HostileProjectileOffense(id, monster, attack, monster.ActionGeneration, "mercenary Storm Rain")
            {
                Sequence = sequence,
                MinionDamageFactor = Math.Max(0, 1 + Get(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d),
                CloseRangePenaltyPct = Math.Clamp(Get(Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange)
                    + monster.Effects[Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange], 0, 100),
                ProjectileDamagePct = monster.Effects[Stat.ProjectileDamagePlusPct],
                PointBlank = !attack.Spell && !attack.Secondary && monster.Effects[Stat.KeystonePointBlank] != 0,
            },
        };
        double scale = monster.Effects.AreaScaleFactor;
        double radius = attack.AreaRadius * scale;
        double halfWidth = SkillArea.Radius(6, Get, spell: false) * scale;
        int spread = (int)Math.Round(SkillArea.Radius(7, Get, spell: false) * scale);
        long period = ProjectileRuntime.Time(StormRainBeamInterval(Get) / 1000d);
        var plan = new StormRainPlan("StormRain", limit, pulses, period, halfWidth, caster);
        var layout = player.Layout;
        var barrier = player.SightBarrier;
        bool Clear(ProjectileVector point)
        {
            var cell = ((int)point.X, (int)point.Y);
            return layout.WalkableFor(cell.Item1, cell.Item2, 0) && !player.Barrier.Contains(cell)
                && (layout.Sight is not { } sight || !ClientPathfinder.LineBelow(cell, aim, sight, 1))
                && (barrier.Count == 0 || !ClientPathfinder.Line(cell, aim).Any(barrier.Contains));
        }

        long landAt = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(startedAt + .55));
        float facing = (float)Math.Atan2(target.X - origin.X, origin.Y - target.Y);
        foreach (var (point, step) in StormRainLandings(use, count, spread, Clear))
            session.Runtime.Schedule(landAt + step * ProjectileRuntime.Time(.07), () =>
            {
                if (!session.Active || !Current()) return;
                session.Runtime.Impact(use, point, new("Storm Rain landing", radius));
                session.RainArt(point, Art.Animated("storm_rain_impact", 0), .75, radius);
                session.ShareHostileStormRain(use, point, radius);
                session.PlantStormRain(point, facing, use, plan);
            });
    }

    // PrismaticRain samples expanding annuli using the action's sequence and emitting actor.
    static IEnumerable<(ProjectileVector Point, int Step)> StormRainLandings(ProjectileUse use, int count, int radius,
        Func<ProjectileVector, bool> clear)
    {
        var random = new AnimationVariantSelector.NativeRandom([use.Sequence, 0, use.Emitter.Id, 0, 0, 0, 0, 0]);
        int inner = 0, step = 0;
        for (int i = 0; i < count; i++)
        {
            for (int attempt = 0; attempt < 9; attempt++)
            {
                float angle = random.Range(0, MathF.Tau);
                float distance = inner + MathF.Sqrt(random.Range(0, radius * radius));
                var point = use.Aim + new ProjectileVector((int)(MathF.Sin(angle) * distance), (int)(-MathF.Cos(angle) * distance));
                if (!clear(point)) continue;
                yield return (point, step++);
                inner += Math.Max(2, radius - Math.Max(0, i - 3));
                break;
            }
        }
    }

    internal readonly record struct StormRainPlan(string Effect, int Limit, int Pulses, long Period, double HalfWidth, ProjectileActorKey Caster);

    public sealed partial class ProjectileSession
    {
        readonly Dictionary<(string Effect, ProjectileActorKey? Companion, bool Hostile), LinkedList<StormRainArrow>> stormRainArrows = [];
        readonly HashSet<uint> stormRainObjects = [];

        sealed class StormRainArrow(ProjectileVector at, uint id, int pulses)
        {
            public ProjectileVector At { get; } = at;
            public uint Id { get; } = id;
            public int Remaining { get; set; } = pulses;
            public Action? ResumeBeams { get; set; }
        }

        void ClearStormRain()
        {
            foreach (uint id in stormRainObjects) RetireSkillEffectObject(id);
            stormRainObjects.Clear();
            stormRainArrows.Clear();
        }

        internal bool StormRainArrowNear(ProjectileVector at)
        {
            foreach (var (key, group) in stormRainArrows)
            {
                if (key.Hostile) continue;
                foreach (var arrow in group)
                {
                    var delta = arrow.At - at;
                    if (delta.Dot(delta) <= 4) return true;
                }
            }
            return false;
        }

        internal void PlantStormRain(ProjectileVector at, float facing, ProjectileUse use, StormRainPlan plan)
        {
            bool hostile = use.Payload is HostileProjectileOffense;
            var key = (plan.Effect, use.Payload is ObjectProjectileOffense || hostile ? (ProjectileActorKey?)plan.Caster : null, hostile);
            if (!stormRainArrows.TryGetValue(key, out var arrows))
                stormRainArrows.Add(key, arrows = new());
            while (arrows.Count >= plan.Limit) Remove(arrows.First!);
            stormRainArrows[key] = arrows;
            uint id = Player.TakeObjectId();
            var arrow = arrows.AddLast(new StormRainArrow(at, id, plan.Pulses));
            stormRainObjects.Add(id);
            Player.TrackProjectileObject(id);
            Create(id, () =>
            {
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(StormRainArrowType),
                    new GroundStormArrow((int)at.X, (int)at.Y, facing).Blob());
            }, wake: true);
            bool waitForNeighbour = plan.Effect == StormRainEffect;
            if (waitForNeighbour)
                foreach (var other in arrows)
                {
                    if (other.ResumeBeams is not { } resume || !WithinStormRainLinkRange(other.At, at)) continue;
                    other.ResumeBeams = null;
                    resume();
                }
            SchedulePulse();

            void SchedulePulse() => Runtime.Schedule(Runtime.Now + plan.Period, Pulse);

            void Pulse()
            {
                if (arrow.List is null) return;
                if (!Active || (!hostile && Player.PlayerLife == 0) || use.CanEmit?.Invoke() == false)
                {
                    Remove(arrow);
                    return;
                }
                ProjectileVector end = default;
                uint endId = 0;
                if (plan.Effect == StormRainConduit)
                {
                    if (Actor(plan.Caster, Runtime.Now) is { } caster)
                    {
                        end = caster.Position(Runtime.Now);
                        endId = caster.Key.Id;
                    }
                }
                else
                {
                    double nearest = StormRainLinkRange * StormRainLinkRange + 1;
                    foreach (var other in arrows)
                    {
                        if (other.Id == id) continue;
                        var offset = other.At - at;
                        double squared = offset.Dot(offset);
                        if (squared >= nearest) continue;
                        nearest = squared;
                        end = other.At;
                        endId = other.Id;
                    }
                }
                if (endId != 0)
                {
                    Runtime.ImpactAlong(use, at, end, plan.HalfWidth, "Storm Rain beam");
                    if (hostile) ShareHostileStormRain(use, end, plan.HalfWidth, at);
                    ShowStormRainBeam(at, id, end, endId);
                }
                else if (waitForNeighbour)
                {
                    // A lone arrow keeps its shots until another one lands nearby. Hostile arrows check the caster's
                    // liveness each period so a dead or removed monster does not leave a server object behind.
                    arrow.Value.ResumeBeams = SchedulePulse;
                    if (hostile) Guard();
                    return;
                }

                if (--arrow.Value.Remaining > 0) SchedulePulse();
                else if (waitForNeighbour)
                {
                    // Keep the spent endpoint available through the next beam cycle, including simultaneous pulses.
                    Runtime.Schedule(Runtime.Now + plan.Period + 1, () =>
                    {
                        if (arrow.List is not null) Remove(arrow);
                    });
                }
                else Remove(arrow);
            }

            void Guard()
            {
                Runtime.Schedule(Runtime.Now + plan.Period, () =>
                {
                    if (arrow.List is null || arrow.Value.ResumeBeams is null) return;
                    if (!Active || use.CanEmit?.Invoke() == false)
                    {
                        Remove(arrow);
                        return;
                    }
                    Guard();
                });
            }

            void Remove(LinkedListNode<StormRainArrow> node)
            {
                arrows.Remove(node);
                if (arrows.Count == 0) stormRainArrows.Remove(key);
                // Leave the visual endpoints in place until shots already in flight have finished playing.
                long removeAt = Runtime.Now + ProjectileRuntime.Time(StormRainBeamSeconds);
                Runtime.Schedule(removeAt, () => RemoveStormRainObject(node.Value.Id));
            }
        }

        internal void ShareHostileStormRain(ProjectileUse use, ProjectileVector centre, double radius, ProjectileVector? from = null)
        {
            if (use.Payload is not HostileProjectileOffense shot) return;
            var area = Player.Area;
            double distance = ((from ?? centre) - use.Origin).Length;
            var attack = HostileAreaAttack(shot, 1, distance, radius);
            Enqueue(Impact);

            async Task Impact()
            {
                if (!Active || !ReferenceEquals(Player.Area, area)
                    || !MonsterAreaAlive(area, shot.MonsterId, shot.Monster) || !shot.Monster.Hostile) return;
                HashSet<uint> hit = [];
                foreach (var peer in AreaPlayers(Player).Where(peer => !ReferenceEquals(peer, Player)
                    && !peer.Paused && peer.PlayerLife > 0).ToArray())
                    await MonsterPeerAreaHit(peer, area, shot.MonsterId, shot.Monster, attack, RoundCell(centre), radius,
                        shot.Sequence, pathFrom: from is { } start ? RoundCell(start) : null, hitOnce: hit,
                        current: () => MonsterAreaAlive(area, shot.MonsterId, shot.Monster) && shot.Monster.Hostile,
                        minionDamageFactor: shot.MinionDamageFactor);
            }
        }

        static bool WithinStormRainLinkRange(ProjectileVector from, ProjectileVector to)
        {
            var delta = to - from;
            return delta.Dot(delta) < StormRainLinkRange * StormRainLinkRange + 1;
        }

        void ShowStormRainBeam(ProjectileVector from, uint fromId, ProjectileVector to, uint toId)
        {
            uint id = Player.TakeObjectId();
            var beam = new BeamEffectObject((int)from.X, (int)from.Y, fromId,
                (float)to.X * BeamEffectObject.WorldPerCell, (float)to.Y * BeamEffectObject.WorldPerCell, toId, StormRainBeamRow);
            stormRainObjects.Add(id);
            Player.TrackProjectileObject(id);
            Create(id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()),
                wake: true);
            if (ServerTrace.Projectiles)
                Console.WriteLine($"[storm-rain] beam {fromId} {from} -> {toId} {to} t={Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond:F6}");
            Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(StormRainBeamSeconds), () => RemoveStormRainObject(id));
        }

        void RemoveStormRainObject(uint id)
        {
            WorldRecords(id, () =>
            {
                stormRainObjects.Remove(id);
                Player.UntrackProjectileObject(id);
                return [InstanceProtocol.RemoveObject(id)];
            }, remove: true);
        }
    }

    // Positioned, BaseEvents, StateMachine (no shared states), Animated, Transitionable, LimitedLifespan.
    readonly record struct GroundStormArrow(int X, int Y, float Rotation)
    {
        public byte[] Blob()
        {
            var w = new BlobWriter();
            w.U8(0).U8(0);
            w.Positioned(X, Y, Rotation, team: 1);
            w.U8(0).U8(0);
            w.U8(0).U8(1);
            w.U8(0);
            return w.ToArray();
        }
    }
}

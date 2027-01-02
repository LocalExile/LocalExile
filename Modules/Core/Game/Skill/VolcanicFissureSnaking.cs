using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const double SnakingFissureSpeed = 150;
    internal const int SnakingFissureRange = 60;
    internal const double SnakingFissureContinuation = .33;
    // The VolcanicSlam contact creates the travelling action as the second detached action.
    internal const byte SnakingFissureDetachId = 2;

    internal const int MercenarySnakingFissureEffect = 12236;

    internal static (int X, int Y) SnakingFissureEnd(Player player, (int X, int Y) start, (int X, int Y) target)
    {
        if (Dist(start, target) > SnakingFissureRange)
        {
            var direction = GroundSlamWave.Direction(start, target);
            target = ((int)Math.Round(start.X + direction.X * SnakingFissureRange),
                (int)Math.Round(start.Y + direction.Y * SnakingFissureRange));
        }
        var end = start;
        foreach (var point in ClientPathfinder.Line(start, target).Skip(1))
        {
            if (!player.Layout.WalkableFor(point.X, point.Y, 0) || player.Barrier.Contains(point)) break;
            end = point;
        }
        return end;
    }

    internal static (int X, int Y) SnakingFissureFallback(Player player, (int X, int Y) at, double blast)
    {
        var end = at;
        double angle = AreaRng(player).NextDouble() * Math.Tau;
        double distance = Math.Min(SnakingFissureRange, Math.Max(18, blast + 8));
        for (int direction = 0; direction < 8 && end == at; direction++, angle += Math.Tau / 8)
            end = SnakingFissureEnd(player, at, (at.X + (int)Math.Round(Math.Cos(angle) * distance),
                at.Y + (int)Math.Round(Math.Sin(angle) * distance)));
        return end;
    }

    internal static List<(int X, int Y)> SnakingFissurePath(Player player, (int X, int Y) start, (int X, int Y) end)
    {
        double direct = Dist(start, end);
        var points = new List<(int X, int Y)>(3) { start };
        if (direct >= 12)
        {
            var direction = GroundSlamWave.Direction(start, end);
            double bend = Math.Min(5, direct / 8) * (AreaRng(player).Next(2) == 0 ? 1 : -1);
            var middle = ((int)Math.Round((start.X + end.X) / 2d - direction.Y * bend),
                (int)Math.Round((start.Y + end.Y) / 2d + direction.X * bend));
            if (SnakingFissureEnd(player, start, middle) == middle && SnakingFissureEnd(player, middle, end) == end)
                points.Add(middle);
        }
        points.Add(end);
        return points;
    }

    internal static byte[] SnakingFissureUpdate(IReadOnlyList<(int X, int Y)> path, double length)
    {
        var writer = new BlobWriter().U8((byte)path.Count);
        foreach (var point in path)
            writer.F32((float)((point.X + .5) * WorldUnits.PerCell)).F32((float)((point.Y + .5) * WorldUnits.PerCell));
        if (path.Count != 0) writer.F32((float)(length * WorldUnits.PerCell));
        return writer.ToArray();
    }

    static async Task ReleaseMercenarySnakingFissure(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        ushort sequence, (int X, int Y) start, (int X, int Y) aim)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var layout = player.Layout;
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, MercenarySnakingFissureEffect, monster.Level).Stats;
        int Own(uint stat) => stats.GetValueOrDefault(stat);
        int Get(uint stat) => ActorScale.Saturate((long)Own(stat) + monster.Effects[stat]);
        // The monster's area increase is applied once, by AreaScaleFactor; SkillArea.Radius already reads the
        // skill's own area stat from Own.
        double body = SkillArea.Radius(10, Own, spell: false) * monster.Effects.AreaScaleFactor;
        double blast = SkillArea.Radius(14, Own, spell: false) * monster.Effects.AreaScaleFactor;
        double speed = SnakingFissureSpeed * Math.Max(.01, 1 + Get(Stat.VolcanicFissureSpeedPlusPct) / 100d);
        int additional = Math.Max(0, Own(Stat.VaalVolcanicFissureCrackRepeatCount));
        // The kit already applied the skill's physical-to-fire conversion once (BossKits.ApplyNativeConversion /
        // ScaleAttack); consume attack.Damage as converted.
        ushort? actionHash = catalog.ActionHash(MercenarySnakingFissureEffect);
        var end = SnakingFissureEnd(player, start, aim);
        bool Current(Player peer) => ReferenceEquals(peer.Area, area) && MonsterAreaAlive(area, id, monster);
        bool Visible((int X, int Y) from, (int X, int Y) at) =>
            layout.Sight is not { } sight || !ClientPathfinder.LineBelow(from, at, sight, 1);
        Player? View() => AreaViewer(player, instance, area);
        bool Alive() => MonsterAreaAlive(area, id, monster);

        System.Diagnostics.Debug.Assert(blast >= body && speed > 0);
        for (int leg = 0; leg <= additional && Alive(); leg++)
        {
            var peers = AreaPlayersIn(instance, area).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
            HashSet<uint> eligible = [];
            List<(int X, int Y)> points = [];
            var view = View();
            if (view is null) return;
            await SendWorldBatch(view, [], _ =>
            {
                if (!Alive()) return null;
                eligible = MercenaryCombatTargets(peers, area, monster, AreaTime(view)).Select(t => t.Id).ToHashSet();
                points = SnakingFissurePath(view, start, end);
                return null;
            });
            if (points.Count < 2) return;
            if (leg != 0 && actionHash is ushort action)
            {
                double length = Dist(points[0], points[1]);
                if (points.Count == 3) length += Dist(points[1], points[2]);
                view = View();
                if (view is null) return;
                await SendWorldRecord(view, id, InstanceProtocol.ActionUpdate(id, action, attack.SkillId, sequence,
                    SnakingFissureUpdate(points, length), detachId: SnakingFissureDetachId), null, still: Alive);
            }

            HashSet<uint> contacted = [];
            async Task Hit((int X, int Y) from, (int X, int Y) at, double radius)
            {
                foreach (var peer in AreaPlayersIn(instance, area))
                    await MonsterPeerAreaHit(peer, area, id, monster, attack with { AreaRadius = radius },
                        at, radius, sequence, pathFrom: from, hitOnce: contacted, coverage: target => Visible(at, target),
                        current: () => Current(peer), targets: eligible);
            }

            double scheduled = AreaTime(view ?? player);
            for (int segment = 1; segment < points.Count; segment++)
            {
                var from = points[segment - 1];
                var to = points[segment];
                var previous = from;
                double seconds = Dist(from, to) / speed;
                int steps = Math.Max(1, (int)Math.Ceiling(seconds * 1_000 / FrameMs));
                for (int step = 1; step <= steps; step++)
                {
                    double fraction = step / (double)steps;
                    var sender = View();
                    if (sender is null) return;
                    double delay = scheduled + seconds * fraction - AreaTime(sender);
                    if (delay > 0) await AreaClockDelay(area, delay);
                    if (!Alive()) return;
                    var at = ((int)Math.Round(from.X + (to.X - from.X) * fraction),
                        (int)Math.Round(from.Y + (to.Y - from.Y) * fraction));
                    await Hit(previous, at, body);
                    previous = at;
                }
                scheduled += seconds;
            }
            var lastBlast = new HashSet<uint>();
            await Hit(end, end, blast);
            if (leg == additional || !Alive()) break;
            view = View();
            if (view is null) return;
            await SendWorldBatch(view, [], _ =>
            {
                if (Alive())
                    foreach (var target in MercenaryCombatTargets(peers, area, monster, AreaTime(view)))
                        if (contacted.Contains(target.Id) && Dist(end, target.Position) <= blast && Visible(end, target.Position))
                            lastBlast.Add(target.Id);
                return null;
            });

            await AreaClockDelay(area, SnakingFissureContinuation);
            start = end;
            view = View();
            if (view is null) return;
            await SendWorldBatch(view, [], _ =>
            {
                if (!Alive()) return null;
                end = MercenaryCombatTargets(peers, area, monster, AreaTime(view))
                    .Where(t => !lastBlast.Contains(t.Id) && t.Position != start && Dist(start, t.Position) <= SnakingFissureRange)
                    .OrderBy(t => Dist(start, t.Position)).ThenBy(t => t.Id).Select(t => t.Position)
                    .FirstOrDefault(at => SnakingFissureEnd(view, start, at) == at, start);
                if (end == start) end = SnakingFissureFallback(view, start, blast);
                return null;
            });
            if (end == start)
            {
                if (actionHash is ushort lastAction && View() is { } sender)
                    await SendWorldRecord(sender, id, InstanceProtocol.ActionUpdate(id, lastAction, attack.SkillId, sequence,
                        SnakingFissureUpdate([], 0), detachId: SnakingFissureDetachId), null, still: Alive);
                return;
            }
        }
    }

    static void ScheduleSnakingFissureLocked(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, RetainedAreaAttack source,
        int? offCritical, bool ownSlam, (int X, int Y) from, (int X, int Y) aim, double now, ushort actionHash, ushort sequence, int repeat,
        double radiusMore, SkillCriticalRoll criticalRoll, RuthlessUse ruthlessUse, bool cryExerted, bool seismicExerted, int? rallyingDamage,
        VaalUseReservation? payment, IReadOnlyDictionary<uint, int> areaStats)
    {
        var session = ProjectilesFor(player);
        var stats = SkillAreaStats(player, areaStats, gem.Effect);
        var volley = SkillsFor(player).EffectId(gem.Effect) == VaalVolcanicFissureEffect
            ? CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: source.Hand,
                sequence, cryExerted: cryExerted, repeat: repeat, from: from, capturedSkill: source.Gem with { Stats = areaStats },
                hitAndAilmentMore: source.HitMore, rallyingDamage: rallyingDamage, seismicExerted: seismicExerted)
            : null;
        // Detached legs and their path hits belong to this cast even after a later Vaal use replaces player.VaalUse.
        bool Current() => session.Active && player.PlayerLife != 0 && !player.LeavingArea && !player.Closed
            && (payment is null || RetainedVaalPaymentCurrent(player, payment, skillId, gem.Effect));
        ScheduleSnakingFissureContacts(player, session, source.ProxyActor?.Id ?? player.Id, skillId, actionHash, sequence, from, aim, now,
            stats.GetValueOrDefault, radiusMore, Current, Hit, triggerOwnerSpikes: true, Erupt);

        void Hit((int X, int Y) at, int radius, List<uint> targets, Action<uint>? onHit, string phase)
        {
            if (targets.Count == 0) return;
            var hit = AreaSkillHitStrike(player, skillId, gem, at, at, immediate: true, sequence,
                actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0, criticalRoll,
                channelGeneration: null, targetId: 0, repeat, radiusOverride: radius, once: null, repeatDelay: 0,
                radiusMore: 1, sacrifice: null, swingAt: null, triggeredCurrent: Current, discharge: null,
                strikeIndex: 0, firstContactAt: null, ruthlessUse, priorTargets: null, scaledBlastChaos: 0,
                singleStrikeTarget: null, onHit, scheduledSession: session, cryExerted, prepaidRawExtra: 0, baseChaos: 0,
                hammer: null, retainedAttack: source with { Phase = phase }, allowMeleeSplash: false, contactTargets: targets,
                seismicExerted: seismicExerted, rallyingDamage: rallyingDamage, savedVaalPayment: payment);
            if (!hit.IsCompleted) throw new InvalidOperationException("A scheduled fissure contact must not yield.");
            hit.GetAwaiter().GetResult();
        }

        void Erupt((int X, int Y) start, (int X, int Y) end, double time, int index, bool first, int blast, List<uint> targets, HashSet<uint> lastBlast)
        {
            if (volley is null)
                    Hit(end, blast, targets, id => lastBlast.Add(id), "fissure eruption");
                else
                {
                    lastBlast.UnionWith(targets);
                    ScheduleFissureEruption(player, session, skillId, gem, start, end, time, player.ProjectileEpoch,
                        criticalRoll, sequence, repeat + index, more: 1, cryExerted, seismicExerted,
                        radiusMore, rallyingDamage, prepared: volley, arrived: true);
                }
                if (ownSlam && !first)
                    TriggerSlamSupportLocked(player, skillId, source.Gem, source.Hand, source.Weapon, offCritical, end, time,
                        Stat.SupportFissureTriggerFissureOnSlamSkillImpactChancePct, "TriggeredSupportFissure");
        }
    }

    public static void ScheduleSnakingFissureContacts(Player player, ProjectileSession session, uint source,
        ushort skillId, ushort actionHash, ushort sequence, (int X, int Y) from, (int X, int Y) aim, double now,
        Func<uint, int> Get, double radiusMore, Func<bool> Current,
        Action<(int X, int Y), int, List<uint>, Action<uint>?, string> Hit, bool triggerOwnerSpikes,
        Action<(int X, int Y), (int X, int Y), double, int, bool, int, List<uint>, HashSet<uint>>? erupt = null)
    {
        int body = (int)Math.Floor(SkillArea.Radius(10, Get, spell: false) * radiusMore);
        int blast = (int)Math.Floor(SkillArea.Radius(14, Get, spell: false) * radiusMore);
        double speed = SnakingFissureSpeed * Math.Max(.01, 1 + Get(Stat.VolcanicFissureSpeedPlusPct) / 100d);
        int additional = Math.Max(0, Get(Stat.VaalVolcanicFissureCrackRepeatCount));
        bool Walkable((int X, int Y) point) =>
            player.Layout.WalkableFor(point.X, point.Y, 0) && !player.Barrier.Contains(point);
        bool CanReach((int X, int Y) from, (int X, int Y) target) =>
            player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(from, target, sight, 1);
        bool Eligible(SpawnedMonster monster) =>
            monster is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false };


        var actor = source == player.Id ? null : player.Area.Monsters.GetValueOrDefault(source);
        bool ActorPresent() => source == player.Id || actor is not null
            && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(source), actor);

        void Update(IReadOnlyList<(int X, int Y)> path, double length)
        {
            if (!ActorPresent()) return;
            var packet = InstanceProtocol.ActionUpdate(source, actionHash, skillId, sequence,
                SnakingFissureUpdate(path, length), detachId: SnakingFissureDetachId);
            session.World(source, () => ActorPresent() ? packet : null,
                $"0x02c8 Snaking Fissure at {(path.Count == 0 ? "end" : path[^1].ToString())}");
        }

        void Continue((int X, int Y) at, int remaining, HashSet<uint> lastBlast)
        {
            if (!Current()) return;
            double time = ProjectileWorldTime(player);
            var end = at;
            double best = SnakingFissureRange + 1;
            foreach (var (id, monster) in player.Area.MonstersNear(at, SnakingFissureRange))
            {
                if (!Eligible(monster) || monster.Invulnerable || lastBlast.Contains(id)) continue;
                var position = monster.Walk.Position(time);
                double distance = Dist(at, position);
                if (distance == 0 || distance >= best || distance > SnakingFissureRange) continue;
                var stop = SnakingFissureEnd(player, at, position);
                if (stop != position && (Walkable(position) || stop == at
                    || Dist(stop, position) > blast + Math.Max(0, LivingCollision.Size(monster)) || !CanReach(stop, position))) continue;
                end = stop;
                best = distance;
            }
            if (end == at) end = SnakingFissureFallback(player, at, blast);
            if (end == at)
            {
                Update([], 0);
                return;
            }
            Begin(at, end, remaining, first: false);
        }

        void Begin((int X, int Y) start, (int X, int Y) end, int remaining, bool first)
        {
            var points = SnakingFissurePath(player, start, end);
            var vertices = points.Select(ProjectileSession.Vector).ToArray();
            double length = 0;
            for (int i = 1; i < vertices.Length; i++) length += (vertices[i] - vertices[i - 1]).Length;
            if (!first || source != player.Id) Update(points, length);

            var contacted = new HashSet<uint>();
            var hitOnPath = new HashSet<uint>();
            long startTime = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
            long legStart = startTime;
            var previous = vertices[0];
            int leg = 1;

            void Advance()
            {
                if (!Current()) return;
                var legVector = vertices[leg] - vertices[leg - 1];
                double legLength = legVector.Length;
                long legEnd = legStart + ProjectileRuntime.Time(legLength / speed);
                long at = session.Runtime.Now;
                double fraction = legEnd <= legStart ? 1 : Math.Clamp((double)(at - legStart) / (legEnd - legStart), 0, 1);
                var next = vertices[leg - 1] + legVector * fraction;
                double time = ProjectileWorldTime(player);
                var centre = (previous + next) * .5;
                var direction = (next - previous).Unit;
                double travel = (next - previous).Length;
                var atCell = ((int)Math.Round(next.X), (int)Math.Round(next.Y));
                List<uint> hits = [];
                foreach (var (id, monster) in player.Area.MonstersNear((centre.X, centre.Y), body + travel / 2))
                {
                    if (!Eligible(monster) || contacted.Contains(id)) continue;
                    var position = monster.Walk.Position(time);
                    var local = ProjectileSession.Vector(position) - previous;
                    double along = Math.Clamp(local.Dot(direction), 0, travel);
                    if ((local - direction * along).Length <= body + Math.Max(0, LivingCollision.Size(monster))
                        && CanReach(atCell, position) && contacted.Add(id))
                        hits.Add(id);
                }
                if (triggerOwnerSpikes) TriggerEarthshatterSpikesLocked(player, atCell, body, time);
                Hit(atCell, body, hits, id => hitOnPath.Add(id), "fissure path");
                previous = next;

                if (at < legEnd)
                {
                    session.Runtime.Schedule(Math.Min(legEnd, at + ProjectileRuntime.TickQuanta), Advance);
                    return;
                }
                if (++leg < vertices.Length)
                {
                    legStart = at;
                    session.Runtime.Schedule(at + Math.Min(ProjectileRuntime.TickQuanta,
                        ProjectileRuntime.Time((vertices[leg] - next).Length / speed)), Advance);
                    return;
                }
                var lastBlast = new HashSet<uint>();
                List<uint> targets = [];
                foreach (var (id, monster) in player.Area.MonstersNear(end, blast))
                {
                    if (!Eligible(monster)) continue;
                    var position = monster.Walk.Position(time);
                    if (Dist(end, position) > blast + Math.Max(0, LivingCollision.Size(monster)) || !CanReach(end, position)) continue;
                    // The path and its eruption share the leg's contacts. A path hit still inside the
                    // eruption belongs to its exclusion set for the next target search.
                    if (hitOnPath.Contains(id)) lastBlast.Add(id);
                    if (contacted.Add(id)) targets.Add(id);
                }
                if (triggerOwnerSpikes) TriggerEarthshatterSpikesLocked(player, end, blast, time);
                if (erupt is null) Hit(end, blast, targets, id => lastBlast.Add(id), "fissure eruption");
                else erupt(start, end, time, additional - remaining, first, blast, targets, lastBlast);
                if (remaining > 0)
                    session.Runtime.Schedule(at + ProjectileRuntime.Time(SnakingFissureContinuation),
                        () => Continue(end, remaining - 1, lastBlast));
            }

            session.Runtime.Schedule(startTime + Math.Min(ProjectileRuntime.TickQuanta,
                ProjectileRuntime.Time((vertices[1] - vertices[0]).Length / speed)), Advance);
        }

        Begin(from, SnakingFissureEnd(player, from, aim), additional, first: true);
    }
}

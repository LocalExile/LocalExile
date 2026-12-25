using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;

public static partial class Game
{
    const string KineticAnomalyEffect = "KineticRainKineticInstability";
    const string RainWandProjectile = "Metadata/Projectiles/WandProjectile";
    const string KineticRainMarker = "Metadata/Effects/Spells/kinetic_rain/runic_marker.ao";
    const string KineticRainFall = "Metadata/Effects/Spells/kinetic_rain/projectile.ao";
    const string KineticRainOrb = "Metadata/Effects/Spells/kinetic_rain/orb.ao";
    const double KineticRainTravel = .35, KineticRainSpacing = .04;
    static readonly ProjectileSkillDefinition GroundWandRain = new(RainWandProjectile,
        new((get, speed, _) => GatewayProjectileDefaults.Resolve(RainWandProjectile, get, speed, attack: true)));

    static bool IsKineticRain(string? id) => id is "KineticRain" or "KineticRainAltX";

    static void ReleaseKineticRain(ProjectileSession session, ProjectileUse use,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        string effect, (int X, int Y) aim, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> playerStats, SkillCriticalRoll critical, ushort sequence)
    {
        var player = session.Player;
        int reach = SkillRadius(player, own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius), own, false, gem.Effect, playerStats);
        int halfWidth = SkillRadius(player, own.GetValueOrDefault(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), own, false, gem.Effect, playerStats);
        int radius = SkillRadius(player, own.GetValueOrDefault(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius), own, false, gem.Effect, playerStats);
        if (reach <= 0 || halfWidth <= 0 || radius <= 0) return;

        var areas = KineticRainLandings(session, use.Origin, ProjectileSession.Vector(aim), reach, halfWidth,
            use.Profile.Count, use.Team, use.Owner);

        ProjectileUse? anomaly = null;
        double anomalyDuration = 0;
        int anomalyRadius = 0, anomalyLimit = 0;
        if (effect == "KineticRain" && SupportedSkill(player, gem.Id).SourceGem is { } sourceGem)
        {
            var sourceIdentity = PlayerInventories.GemIdentity(sourceGem);
            var child = GemSkillEffects(player).FirstOrDefault(g => g.Gem == gem.Gem
                && SkillsFor(player).EffectId(g.Effect) == KineticAnomalyEffect
                && SupportedSkill(player, g.Id).SourceGem is { } childGem
                && ReferenceEquals(sourceIdentity, PlayerInventories.GemIdentity(childGem)));
            if (child.Name is not null)
            {
                var stats = SupportedSkill(player, child.Id).Stats;
                anomalyDuration = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    key => playerStats.GetValueOrDefault(key), key => stats.GetValueOrDefault(key));
                anomalyRadius = SkillRadius(player, stats, spell: false, child.Effect);
                anomalyLimit = stats.GetValueOrDefault(Stat.KineticInstabilityMaximumNumberOfInstabilityOrbsAllowed);
                if (anomalyDuration > 0 && anomalyRadius > 0 && anomalyLimit > 0)
                {
                    anomaly = CaptureGemProjectile(player, session, child.Id, child, aim, critical, sequence);
                    var offense = (ProjectileOffense)anomaly.Payload!;
                    offense = offense with { AreaVisual = null, MirageSource = null, CriticalTrigger = null };
                    if (use.Payload is ProjectileOffense { ActualCaster: { } caster } wisp
                        && wisp.SkillStats.GetValueOrDefault(Stat.SkillUsedBySacredWisp) != 0)
                    {
                        double factor = Math.Max(0, 1 + own.GetValueOrDefault(Stat.SkillUsedBySacredWispDamagePlusPctFinal) / 100d);
                        offense = ProjectileSession.SacredWispOffense(offense, caster, factor);
                        anomaly = anomaly with { Emitter = use.Emitter, Origin = use.Origin, ReturnAnchor = use.ReturnAnchor };
                    }
                    anomaly = anomaly with { Payload = offense };
                }
            }
        }
        ScheduleKineticRain(session, areas, () => session.Active && player.PlayerLife > 0, position =>
        {
            session.RainImpact(use, position, new(effect, radius));
            if (anomaly is not null) session.PlantKineticAnomaly(anomaly, position, anomalyRadius, anomalyDuration, anomalyLimit);
        });

        if (areas.Count > 0 && use.Emitter.Id == player.Id && own.GetValueOrDefault(Stat.SummonSacredWispsOnHit) > 0)
            session.SacredWispsOnRelease(use, wisp =>
            {
                var offense = (ProjectileOffense)wisp.Payload!;
                ReleaseKineticRain(session, wisp, gem, effect, aim, offense.SkillStats, offense.ActualCaster!, critical, 0xffff);
            });
    }

    public static List<ProjectileVector> KineticRainLandings(ProjectileSession session, ProjectileVector origin,
        ProjectileVector target, int reach, int halfWidth, int count, int team, ProjectileActorKey owner)
    {
        var direction = (target - origin).Unit;
        var across = new ProjectileVector(-direction.Y, direction.X);
        var areas = session.ActorsNear(origin, Math.Max(reach, halfWidth), session.Runtime.Now)
            .Where(actor => actor.Team != team && actor.Key != owner)
            .Select(actor => actor.Position(session.Runtime.Now))
            .Where(point => WithinRain(point) && session.TraceTerrain(origin, point) is null)
            .OrderBy(point => (point - target).Length)
            .Take(count).ToList();
        bool WithinRain(ProjectileVector point)
        {
            var delta = point - origin;
            double forward = delta.Dot(direction) / reach;
            double side = delta.Dot(across) / halfWidth;
            return forward >= 0 && forward * forward + side * side <= 1;
        }

        var random = AreaRng(session.Player);
        // Give each target a landing before dispersing the other projectiles.
        for (int attempts = 0; areas.Count < count && attempts < count * 3; attempts++)
        {
            double angle = (random.NextDouble() - .5) * Math.PI;
            double distance = Math.Sqrt(random.NextDouble());
            var point = origin + direction * (Math.Cos(angle) * reach * distance)
                + across * (Math.Sin(angle) * halfWidth * distance);
            if (session.TraceTerrain(origin, point) is null) areas.Add(point);
        }
        return areas;
    }

    public static void ScheduleKineticRain(ProjectileSession session, IReadOnlyList<ProjectileVector> areas,
        Func<bool> current, Action<ProjectileVector> impact)
    {
        // Use the ground-volley scheduler's contact lead and spacing until the wand animation is measured.
        for (int i = 0; i < areas.Count; i++)
        {
            var position = areas[i];
            double flight = KineticRainTravel + KineticRainSpacing * i;
            session.RainArt(position, KineticRainMarker, flight, clip: 0);
            session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(flight - .2), () =>
            {
                if (current()) session.RainArt(position, KineticRainFall, .35, clip: 0);
            });
            session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(flight), () =>
            {
                if (current()) impact(position);
            });
        }
    }

    static List<ProjectileVector> KineticRainLandings(ProjectileVector origin, ProjectileVector aim, double reach,
        double halfWidth, int count, IEnumerable<ProjectileVector> targets, Func<ProjectileVector, bool> clear, Random random)
    {
        var direction = (aim - origin).Unit;
        var across = new ProjectileVector(-direction.Y, direction.X);
        var points = targets.Where(point => WithinRain(point) && clear(point))
            .OrderBy(point => (point - aim).Length).Take(count).ToList();
        bool WithinRain(ProjectileVector point)
        {
            var delta = point - origin;
            double forward = delta.Dot(direction) / reach;
            double side = delta.Dot(across) / halfWidth;
            return forward >= 0 && forward * forward + side * side <= 1;
        }

        // Give each target a landing before dispersing the other projectiles.
        for (int attempts = 0; points.Count < count && attempts < count * 3; attempts++)
        {
            double angle = (random.NextDouble() - .5) * Math.PI;
            double distance = Math.Sqrt(random.NextDouble());
            var point = origin + direction * (Math.Cos(angle) * reach * distance)
                + across * (Math.Sin(angle) * halfWidth * distance);
            if (clear(point)) points.Add(point);
        }
        return points;
    }

    public sealed partial class ProjectileSession
    {
        sealed record KineticAnomaly(ProjectileUse Use, ProjectileVector At, int Radius, long Until, string Stage, Action Remove);
        List<KineticAnomaly>? kineticAnomalies;

        internal void PlantKineticAnomaly(ProjectileUse use, ProjectileVector at, int radius, double duration, int limit,
            string stage = KineticAnomalyEffect)
        {
            var orbs = kineticAnomalies ??= [];
            bool idle = orbs.Count == 0;
            int removeCount = orbs.Count(o => o.Stage == stage) - limit + 1;
            for (int i = 0; i < orbs.Count && removeCount > 0;)
            {
                if (orbs[i].Stage != stage) { i++; continue; }
                RemoveKineticAnomaly(orbs[i], "limit");
                orbs.RemoveAt(i);
                removeCount--;
            }
            long lifetime = ProjectileRuntime.Time(duration);
            Action remove = () => { };
            Effect((int)Math.Round(at.X), (int)Math.Round(at.Y), KineticRainOrb, lifetime, radius,
                // The native orb starts on its looping idle view (clip 2).
                startClip: 2, captureRemoval: retire => remove = retire);
            orbs.Add(new(use, at, radius, Runtime.Now + lifetime, stage, remove));
            if (idle) Runtime.Schedule(Runtime.Now + ProjectileRuntime.TickQuanta, CheckKineticAnomalies);
        }

        void CheckKineticAnomalies()
        {
            if (kineticAnomalies is not { } orbs) return;
            bool canTrigger = Active && Player.PlayerLife > 0;
            long now = Runtime.Now;
            for (int i = 0; i < orbs.Count;)
            {
                var orb = orbs[i];
                bool active = canTrigger && now < orb.Until;
                bool hit = active && HasKineticAnomalyTarget(orb, now);
                if (active && !hit) { i++; continue; }
                orbs.RemoveAt(i);
                RemoveKineticAnomaly(orb, hit ? "burst" : canTrigger ? "expiry" : "retire");
                if (hit) Runtime.Impact(orb.Use, orb.At, new(orb.Stage, orb.Radius));
            }
            if (orbs.Count > 0) Runtime.Schedule(now + ProjectileRuntime.TickQuanta, CheckKineticAnomalies);
        }

        void RemoveKineticAnomaly(KineticAnomaly orb, string reason)
        {
            orb.Remove();
            if (ServerTrace.Skills && orb.Stage == KineticFluxStage)
                Console.WriteLine($"[gateway] {Player.Connection.Remote} kinetic flux remove reason={reason} at={Runtime.Now} cell={orb.At}");
        }

        void ClearKineticAnomalies()
        {
            if (kineticAnomalies is not { } orbs) return;
            foreach (var orb in orbs) RemoveKineticAnomaly(orb, "retire");
            orbs.Clear();
        }

        bool HasKineticAnomalyTarget(KineticAnomaly orb, long now)
        {
            var area = Player.Area;
            double at = now / (double)ProjectileRuntime.QuantaPerSecond;
            var centre = orb.At;
            int radius = orb.Radius;
            if (area.Driven)
            {
                nearActorIds.Clear();
                area.Grid.Near(((int)Math.Round(centre.X), (int)Math.Round(centre.Y)),
                    radius + GameArea.WalkSlack + 1, nearActorIds);
                foreach (var id in nearActorIds)
                    if (area.Monsters.TryGetValue(id.Value, out var monster) && CanSetOff(monster)) return true;
            }
            else
                foreach (var (_, monster) in area.SyncLivingMonsters())
                    if (CanSetOff(monster)) return true;
            return false;

            bool CanSetOff(SpawnedMonster monster)
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                    || ArenaHazards.Untargetable(Player, monster)) return false;
                var delta = Vector(monster.Walk.Position(at)) - centre;
                return delta.Dot(delta) <= (double)radius * radius;
            }
        }
    }
}

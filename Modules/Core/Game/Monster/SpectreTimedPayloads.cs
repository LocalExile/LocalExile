using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int AstralProjectileCast = 12736, AstralProjectileImpact = 12737,
        AstralMineImpact = 12738, AstralMineCast = 12739, PustuleCast = 12743, PustuleImpact = 12744,
        DruidicFlaskCast = 3872, DruidicFlaskImpact = 7498;
    const int SpectreDelayedBlast = 2731, SpectreFrostBomb = 5362, SpectreSolarCannon = 8467;
    public sealed partial class ProjectileSession
    {
        const string SolarCannonArt = "Metadata/Effects/Spells/monsters_effects/act8/Special_Beam_Cannon/fire/";
        const double SolarBeamContact = .598517;

        internal void MarkSpectreSolarCannon(GolemState.Action action, double windup)
        {
            var at = action.Aim;
            Effect(at.X, at.Y, SolarCannonArt + "marker.ao", ProjectileRuntime.Time(windup + SolarBeamContact),
                action.Ability.Radius);
        }

        internal void ReleaseSpectreSolarCannon(GolemState.Golem spectre, GolemState.Action action, double now)
        {
            var at = action.Aim;
            bool Current() => SpectreStrikeCurrent(spectre) && spectre.Monster.ActionGeneration == action.Generation;
            Runtime.Schedule(Math.Max(Runtime.Now, ProjectileRuntime.Time(now)), () =>
            {
                if (!Current()) return;
                Effect(at.X, at.Y, SolarCannonArt + "fire_beam.ao", ProjectileRuntime.Time(1), action.Ability.Radius);
                Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(SolarBeamContact), () =>
                {
                    if (!SpectreStrikeCurrent(spectre)) return;
                    Effect(at.X, at.Y, SolarCannonArt + "firebeamnova.ao", ProjectileRuntime.Time(.75), action.Ability.Radius);
                    HitSpectreStrike(spectre, action.Ability, at);
                });
            });
        }

        internal void ReleaseTentacleSnipe(GolemState.Golem fighter, GolemState.Action action, double now)
        {
            if (fighter.Monster.Variety is not { } variety
                || SkillsFor(Player).MonsterContactPool(variety.Id, "Snipe")?.FirstOrDefault() is not { LengthMs: > 0 } clip
                || NamedProjectile(SkillsFor(Player), "Metadata/Projectiles/FemaleDemonRangedGeometryProjectile") is not { } shot)
                return;
            bool ahead = action.Ability.Effect == TentacleSnipeAhead;
            var events = MonsterCombos.DedupeEvents(clip.Events).Where(e => e.Name is "proj_left" or "proj_right").ToArray();
            System.Diagnostics.Debug.Assert(events.Length == 10);
            if (events.Length == 0) return;
            var first = events.Min(e => e.Ms);
            double remainder = Math.Max(0, fighter.Monster.BusyUntil - now);
            foreach (var tick in events)
            {
                bool left = tick.Name == "proj_left";
                int effect = (ahead ? 1842 : 1840) + (left ? 0 : 1);
                double delay = remainder * Math.Max(0, tick.Ms - first) / Math.Max(1, clip.LengthMs - first);
                Runtime.Schedule(Math.Max(Runtime.Now, ProjectileRuntime.Time(now + delay)), () =>
                {
                    if (!SpectreStrikeCurrent(fighter) || fighter.Monster.ActionGeneration != action.Generation
                        || fighter.Abilities.FirstOrDefault(a => a.Effect == effect) is not { } payload) return;
                    double at = ProjectileWorldTime(Player);
                    if (MonsterActionFactor(fighter.Monster, at) <= 0) return;
                    var from = fighter.Monster.Walk.Position(at);
                    var aim = action.Victim is { Dead: false } victim ? victim.Walk.Position(at) : action.Aim;
                    double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
                    var origin = MonsterCombos.ComputeEventOrigin(from, tick.Point, facing);
                    // GeometryProjectiles[19/20] rotate the forward version by opposite 20-degree offsets.
                    double angle = facing + (ahead ? (left ? 20 : -20) * Math.PI / 180 : 0);
                    var destination = (origin.X + (int)Math.Round(40 * Math.Cos(angle)),
                        origin.Y + (int)Math.Round(40 * Math.Sin(angle)));
                    GolemLaunch(Player, fighter, payload with { Projectile = shot }, destination, at, originOverride: origin);
                });
            }
        }

        internal void ReleaseSpectreThicketSlam(GolemState.Golem fighter, GolemState.Action action, double now)
        {
            var ability = action.Ability;
            var origin = fighter.Monster.Walk.Position(now);
            var direction = GroundSlamWave.Direction(origin, action.Aim);
            int Get(uint key) => GolemStat(ability.Stats, key);
            double reach = GroundSlamWave.Length((int)Math.Round(ability.Radius), Get(Stat.ActiveSkillBaseRadiusPlus));
            double angle = GroundSlamWave.HalfAngle(Get);
            int bonus = Get(Stat.GroundslamDamageToCloseTargetsPlusPctFinal);
            System.Diagnostics.Debug.Assert(bonus > 0);
            if (reach <= 0) return;
            long start = Math.Max(Runtime.Now, ProjectileRuntime.Time(now));
            double last = -1;
            var attempted = new HashSet<uint>();
            Advance(start);

            void Advance(long time) => Runtime.Schedule(time, () =>
            {
                if (!SpectreStrikeCurrent(fighter)) return;
                var at = ProjectileWorldTime(Player);
                double front = Math.Min(reach, (Runtime.Now - start) / (double)ProjectileRuntime.QuantaPerSecond
                    * GroundSlamWave.CellsPerSecond);
                bool hit = false;
                foreach (var (id, target) in Player.Area.MonstersNear(origin, front).ToArray())
                {
                    var cell = target.Walk.Position(at);
                    double distance = Dist(origin, cell);
                    if (!target.Hostile || target.Dead || distance <= last
                        || !GroundSlamWave.Covers(direction, origin, cell, angle, front)
                        || TraceTerrain(Vector(origin), Vector(cell)) is not null || !attempted.Add(id)) continue;
                    hit |= ResolveGolemHitLocked(Player, fighter, ability, id, target, at,
                        GroundSlamWave.CloseHitMultiplier(distance, reach, bonus), false);
                }
                if (hit) Enqueue(() => PublishMinionOutcomes(Player));
                last = front;
                if (front < reach) Advance(Runtime.Now + ProjectileRuntime.Time(.025));
            });
        }

        bool SpectreStrikeCurrent(GolemState.Golem spectre) =>
            Active && GolemCurrent(Player, spectre) && !spectre.Monster.Dead && !InGracePeriod(Player);

        void HitSpectreStrike(GolemState.Golem spectre, GolemState.Ability impact, (int X, int Y) at)
        {
            if (!SpectreStrikeCurrent(spectre)) return;
            bool hit = false;
            double now = ProjectileWorldTime(Player);
            foreach (var (id, target) in Player.Area.MonstersNear(at, impact.Radius + 8).ToArray())
                if (Dist(target.Walk.Position(now), at) <= impact.Radius + LivingCollision.Size(target))
                    hit |= GolemHitLocked(Player, spectre, impact, id, target, now);
            if (hit) Enqueue(() => PublishMinionOutcomes(Player));
        }
    }

    const int AstralMineMax = 3;
    const double AstralMineArm = .35, AstralMineChainDelay = .18, PustuleGrowth = .8, MarkerLifetime = 4;
    const string MineMarker = "Metadata/Effects/Spells/barrage_mine/targetzone.ao";
    const string PustuleMarker = "Metadata/Effects/Spells/monsters_effects/League_Faridun/FaridunWarlock/SwarmPustules/pustule_explode.ao";

    sealed record SpectreTimedPayload(uint Id, int Effect, int Group, (int X, int Y) At, double Arm, double Until)
    {
        public GolemState.Ability? EchoImpact;
        public double ChainAt = double.PositiveInfinity;
    }
    sealed class SpectrePayloadSet
    {
        public readonly List<SpectreTimedPayload> Active = [];
        public int Group;
    }
    static readonly RuleTable<GolemState.Golem, SpectrePayloadSet> SpectreTimedPayloads = new();

    static bool ReleaseSpectreTimedPayloadLocked(Player player, GolemState.Golem spectre, GolemState.Action action, double now)
    {
        int effect = action.Ability.Effect;
        if (effect is AstralProjectileCast or DruidicFlaskCast)
        {
            int impactEffect = effect == AstralProjectileCast ? AstralProjectileImpact : DruidicFlaskImpact;
            if (spectre.Abilities.FirstOrDefault(a => a.Effect == impactEffect) is { } impact
                && action.Ability.Projectile is { } flight)
                GolemLaunch(player, spectre, MinionEchoImpact(spectre, action, impact with { Projectile = flight }), action.Aim, now);
            return true;
        }
        if (effect == SpectreSolarCannon)
        {
            ProjectilesFor(player).ReleaseSpectreSolarCannon(spectre, action, now);
            return true;
        }
        if (effect == SpectreFrostBomb)
        {
            ProjectilesFor(player).ReleaseSpectreFrostBomb(spectre, action.Ability, action.Aim);
            return true;
        }
        if (effect is not (AstralMineCast or PustuleCast or SpectreDelayedBlast)) return false;
        if (!GolemCurrent(player, spectre)) return true;
        var markers = SpectreTimedPayloads.GetOrCreateValue(spectre);
        int group = ++markers.Group;
        var at = action.Aim;
        if (effect == PustuleCast)
        {
            Place(at, PustuleImpact, PustuleGrowth, PustuleMarker);
            return true;
        }
        if (effect == SpectreDelayedBlast && BossKits.DelayedBlastStrike is { MarkerArt: { } art } strike)
        {
            Place(at, effect, strike.Seconds, art);
            return true;
        }
        var origin = spectre.Monster.Walk.Position(now);
        double length = Math.Max(1, Dist(origin, at));
        double dx = (at.X - origin.X) / length, dy = (at.Y - origin.Y) / length;
        for (int offset = 0; offset < AstralMineMax; offset++)
        {
            int spacing = offset * 8;
            Place((at.X + (int)Math.Round(dx * spacing), at.Y + (int)Math.Round(dy * spacing)),
                AstralMineImpact, AstralMineArm, MineMarker);
        }
        return true;

        void Place((int X, int Y) cell, int impact, double arm, string animation)
        {
            _ = ProjectilesFor(player);
            uint id = player.TakeObjectId();
            player.TrackProjectileObject(id);
            var visual = new EffectObject(cell.X, cell.Y, animation);
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()), null, WorldId: id, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
            var marker = new SpectreTimedPayload(id, impact, group, cell, now + arm, now + MarkerLifetime);
            if (action.RepeatCriticalRoll.HasValue && spectre.Abilities.FirstOrDefault(a => a.Effect == impact) is { } hit)
                marker.EchoImpact = MinionEchoImpact(spectre, action, hit);
            markers.Active.Add(marker);
        }
    }

    static void TickSpectreTimedPayloadsLocked(Player player, GolemState.Golem spectre, double now)
    {
        if (!SpectreTimedPayloads.TryGetValue(spectre, out var markers)) return;
        foreach (var marker in markers.Active.ToArray())
        {
            if (now >= marker.Until)
            {
                RemoveSpectreMarker(player, markers, marker);
                continue;
            }
            if (now < marker.Arm || spectre.Abilities.FirstOrDefault(a => a.Effect == marker.Effect) is not { } impact) continue;
            impact = marker.EchoImpact ?? impact;
            var victims = player.Area.MonstersNear(marker.At, impact.Radius + 8)
                .Where(pair => pair.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                    && Dist(pair.Value.Walk.Position(now), marker.At) <= impact.Radius + LivingCollision.Size(pair.Value)).ToArray();
            bool mine = marker.Effect == AstralMineImpact;
            if (mine && (double.IsFinite(marker.ChainAt) ? now < marker.ChainAt : victims.Length == 0
                || markers.Active.Any(other => other.Group == marker.Group && double.IsFinite(other.ChainAt)))) continue;
            foreach (var (id, monster) in victims) GolemHitLocked(player, spectre, impact, id, monster, now);
            RemoveSpectreMarker(player, markers, marker);
            if (mine && markers.Active.Where(other => other.Group == marker.Group && other.Effect == AstralMineImpact
                    && !double.IsFinite(other.ChainAt))
                .OrderBy(other => Dist(other.At, marker.At)).FirstOrDefault() is { } next)
                next.ChainAt = now + AstralMineChainDelay;
        }
        if (markers.Active.Count == 0) SpectreTimedPayloads.Remove(spectre);
    }

    static void RemoveSpectreMarker(Player player, SpectrePayloadSet markers, SpectreTimedPayload marker)
    {
        markers.Active.Remove(marker);
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(marker.Id), null, WorldId: marker.Id, RemovesObject: true));
    }

    static void ClearSpectreTimedPayloadsLocked(Player player, GolemState.Golem spectre)
    {
        if (!SpectreTimedPayloads.TryGetValue(spectre, out var markers)) return;
        foreach (var marker in markers.Active.ToArray()) RemoveSpectreMarker(player, markers, marker);
        SpectreTimedPayloads.Remove(spectre);
    }
}

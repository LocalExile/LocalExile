using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryExplosiveArrow = 1106;

    public sealed partial class ProjectileSession
    {
        sealed class HostileFuses(HostileProjectileOffense first, ProjectileVector at, IReadOnlyDictionary<uint, int> stats)
        {
            public HostileProjectileOffense First { get; } = first;
            public ProjectileVector At { get; } = at;
            public IReadOnlyDictionary<uint, int> Stats { get; } = stats;
            public DamagePacket Damage = DamagePacket.Empty;
            public int StackCount;
            public bool Detonated;
        }

        readonly Dictionary<(uint MonsterId, ProjectileActorKey Target), HostileFuses> hostileFuses = [];

        void MercenaryExplosiveArrowAtEnd(ProjectileEvent terminal)
        {
            if (terminal.Projectile.Use.Payload is not HostileProjectileOffense { Attack.Effect: MercenaryExplosiveArrow } source)
                return;
            var target = terminal.HitTarget;
            bool wall = terminal.Reason == ProjectileEndReason.Terrain;
            if (target is null && !wall) return;

            var stats = GolemData.Skill(SkillsFor(Player), MercenaryExplosiveArrow, source.Monster.Level).Stats;
            int Get(uint key) => stats.GetValueOrDefault(key);
            var damage = source.Attack.Damage.Scale(Math.Max(0, 1 + Get(Stat.ExplosiveArrowExplosionBaseDamagePlusPermyriad) / 10000d));
            var addedFire = source.Monster.Effects.Hit(DamagePacket.Empty.Add(DamageType.Fire,
                new(Get(Stat.ExplosiveArrowExplosionMinimumAddedFireDamage), Get(Stat.ExplosiveArrowExplosionMaximumAddedFireDamage))),
                source.Monster.Level);
            foreach (var (type, range) in addedFire.Components) damage = damage.Add(type, range);
            var centre = wall ? terminal.Position - terminal.Projectile.Direction * .05 : terminal.Position;
            var key = target is { } targetKey ? (source.MonsterId, targetKey) : ((uint, ProjectileActorKey)?)null;
            var existing = key is { } lookup ? hostileFuses.GetValueOrDefault(lookup) : null;
            bool first = existing is null;
            var fuses = existing ?? new HostileFuses(source, centre, stats);
            fuses.Damage = fuses.Damage.Add(damage.Scale(terminal.Projectile.DamageMultiplier));
            fuses.StackCount++;
            int limit = Math.Max(1, fuses.Stats.GetValueOrDefault(Stat.ExplosiveArrowStackLimit));
            if (first)
            {
                if (key is { } attached) hostileFuses[attached] = fuses;
                double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
                    stat => source.Monster.Effects[stat], Get);
                long duration = ProjectileRuntime.Time(seconds);
                Runtime.Schedule(terminal.At + Math.Max(1, duration), () => DetonateHostileFuses(target, fuses, wall));
            }
            if (fuses.StackCount >= limit || target is { } struck && Actor(struck, terminal.At) is null)
                DetonateSoon(key, target, fuses, wall);
        }

        void DetonateSoon((uint MonsterId, ProjectileActorKey Target)? key, ProjectileActorKey? target,
            HostileFuses fuses, bool wall)
        {
            if (fuses.Detonated) return;
            if (key is { } lookup && ReferenceEquals(hostileFuses.GetValueOrDefault(lookup), fuses))
                hostileFuses.Remove(lookup);
            Runtime.Schedule(Runtime.Now, () => DetonateHostileFuses(target, fuses, wall));
        }

        void DetonateHostileFuses(ProjectileActorKey? target, HostileFuses fuses, bool wall)
        {
            if (!Active || fuses.Detonated) return;
            fuses.Detonated = true;
            if (target is { } key)
                hostileFuses.Remove((fuses.First.MonsterId, key));
            var centre = target is { } actor && Actor(actor, Runtime.Now) is { } current
                ? current.Position(Runtime.Now) : fuses.At;
            var point = RoundCell(centre);
            var source = fuses.First;
            int Get(uint stat) => fuses.Stats.GetValueOrDefault(stat);
            int bonus = Math.Min(Get(Stat.ExplosiveArrowMaximumBonusExplosionRadius),
                Get(Stat.FuseArrowExplosionRadiusPlusPerFuseArrowOrb) * fuses.StackCount);
            double radius = SkillArea.Radius(15 + bonus, Get, spell: false) * source.Monster.Effects.AreaScaleFactor;
            double hitFactor = Math.Max(0, 1 + Get(Stat.ExplosiveArrowHitDamagePlusPctFinalPerStack) * fuses.StackCount / 100d);
            double ailmentFactor = Math.Max(0, 1 + Get(Stat.ExplosiveArrowAilmentDamagePlusPctFinalPerStack) * fuses.StackCount / 100d);
            var attack = source.Attack with
            {
                Projectile = null, Secondary = true, Ranged = false, Damage = fuses.Damage.Scale(hitFactor), AreaRadius = radius,
                DamagingAilmentFactor = source.Attack.DamagingAilmentFactor * (hitFactor > 0 ? ailmentFactor / hitFactor : 1),
            };
            RainArt(centre, ExplosiveArrowExplosion, 1, radius);
            var area = Player.Area;
            var layout = Player.Layout;
            var barrier = Player.SightBarrier;
            bool WallCovers((int X, int Y) at) => ProjectileGeometry.TraceGrid(centre, Vector(at),
                (x, y) => layout.Sight is { } sight && sight(x, y) < 1 || barrier.Contains((x, y))) is null;
            Enqueue(Impact);

            async Task Impact()
            {
                if (!Active || !ReferenceEquals(Player.Area, area)) return;
                HashSet<uint> hit = [];
                foreach (var peer in AreaPlayers(Player).Where(peer => !peer.Paused && peer.PlayerLife > 0).ToArray())
                {
                    bool Still() => Active && ReferenceEquals(Player.Area, area)
                        && !peer.Closed && !peer.LeavingArea && !peer.Immune && peer.PendingTransfer is null
                        && !peer.Paused && peer.PlayerLife > 0 && !InGracePeriod(peer)
                        && ReferenceEquals(peer.Area, area) && peer.Connection.PlayerSent;
                    await MonsterDetachedAreaHit(peer, source.MonsterId, source.Monster, attack, point, radius,
                        source.Sequence, Still, pathFrom: null, reaveFrom: null, hitOnce: hit,
                        coverage: wall ? WallCovers : null);
                }
            }
        }
    }
}

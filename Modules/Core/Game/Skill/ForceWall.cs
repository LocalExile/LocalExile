using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string ForceWallEffect = "WallOfForce";
    const string ForceWallType = "Metadata/Effects/Spells/kinetic_barrier/KineticBarrier";
    const int ForceWallSegmentWidth = 7;

    static readonly RuleTable<GameArea, List<ProjectileInteraction>> ProjectileSurfaces = new();

    public sealed partial class ProjectileSession
    {
        sealed record ForceWall(GameArea Area, List<ProjectileInteraction> Surfaces, uint[] Objects)
        {
            public ProjectileInteraction Surface = null!;
            public bool Ended;
        }

        readonly List<ForceWall> forceWalls = [];

        internal void ReleaseForceWall(int effect, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster,
            (int X, int Y) from, (int X, int Y) target)
        {
            int length = own.GetValueOrDefault(Stat.WallMaximumLength);
            int hits = own.GetValueOrDefault(Stat.KineticWallMaximumNumberOfHits);
            double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, effect));
            if (length <= 0 || hits <= 0 || seconds <= 0) return;

            var centre = Vector(Player.Layout.WalkableFor(target.X, target.Y, 0) ? target : Player.Layout.Near(target));
            var direction = (Vector(target) - Vector(from)).Unit;
            if (direction.Length == 0) direction = new(1, 0);
            var along = new ProjectileVector(-direction.Y, direction.X);
            var half = along * (length * .5);
            float rotation = (float)Math.Atan2(direction.Y, direction.X);

            var area = Player.Area;
            var surfaces = ProjectileSurfaces.GetOrCreateValue(area);
            int count = (length + ForceWallSegmentWidth - 1) / ForceWallSegmentWidth;
            var wall = new ForceWall(area, surfaces, new uint[count]);
            for (int i = 0; i < count; i++) wall.Objects[i] = Player.TakeObjectId();
            wall.Surface = new(wall.Objects[0], ProjectileInteractionKind.ForceWall, centre - half, centre + half)
            {
                Team = 1,
                Capacity = hits,
                DamageMultiplier = Math.Max(0, 1 + own.GetValueOrDefault(Stat.KineticWallDamagePlusPctFinalForProjectilesChainingOffWall) / 100d),
                StartsAt = Runtime.Now,
                EndsAt = Runtime.Now + ProjectileRuntime.Time(seconds),
                Depleted = () => EndForceWall(wall),
            };
            forceWalls.Add(wall);
            lock (surfaces) surfaces.Add(wall.Surface);

            double spacing = length / (double)count;
            for (int i = 0; i < count; i++)
            {
                uint id = wall.Objects[i];
                var position = centre - half + along * ((i + .5) * spacing);
                int x = (int)Math.Round(position.X), y = (int)Math.Round(position.Y);
                TrackTemporaryWallObject(id);
                Create(id, () => wall.Ended ? null : InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(ForceWallType), TemporaryWallBlob(x, y, rotation, blocking: false)),
                    wake: true, log: "Wall of Force segment");
            }
            Runtime.Schedule(wall.Surface.EndsAt, () => EndForceWall(wall));
        }

        internal static byte[] TemporaryWallBlob(int x, int y, float rotation, bool blocking) => new BlobWriter()
            .U8(0).U8(0)
            .Positioned(x, y, rotation, blocking: blocking, blocksNoWalker: !blocking)
            .Stats(null).U32(0).U32(0).U8(0)
            .U16(0) // Buffs.
            .U32(1).Zeros(51) // Life pools.
            .U8(0) // Animated uses the wall's own rig.
            .U8(0).ToArray(); // Tasks.

        void EndForceWall(ForceWall wall)
        {
            if (wall.Ended) return;
            wall.Ended = true;
            forceWalls.Remove(wall);
            lock (wall.Surfaces) wall.Surfaces.Remove(wall.Surface);
            foreach (uint id in wall.Objects) RemoveTemporaryWallObject(wall.Area, id);
        }

        readonly Dictionary<uint, Player.ProjectileRegistration> wallObjects = [];

        void TrackTemporaryWallObject(uint id)
        {
            if (Player.RegisterProjectileObject(id) is { } registration) wallObjects.Add(id, registration);
        }

        void RemoveTemporaryWallObject(GameArea area, uint id)
        {
            if (!wallObjects.Remove(id, out var registration)) return;
            // Removal may run from deferred surface cleanup after travel already took the objects.
            if (Active && (!area.Driven || registration.PublishedThrough is null))
            {
                RemoveTrackedObject(id, registration);
                return;
            }
            if (Player.UntrackProjectileObject(id, registration) && registration.PublishedThrough is { } sequence)
                area.Objects.RetireShared(id, null, area.DriverGeneration, through: sequence);
        }

        void ClearForceWalls()
        {
            if (forceWalls.Count == 0) return;
            var area = forceWalls[0].Area;
            void Remove(GameArea _)
            {
                while (forceWalls.Count > 0) EndForceWall(forceWalls[^1]);
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}

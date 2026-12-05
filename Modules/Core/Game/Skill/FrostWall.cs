using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string VaalGlacialHammerEffect = "VaalGlacialHammer";
    // The gem data supplies duration, but does not expose the ring's collision radius.
    const int VaalGlacialHammerRingRadius = 24;
    const string FrostWallType = "Metadata/Effects/Spells/frostwall/FrostWall";
    const int FrostWallBlocker = 3; // Positioned.object_size 4, minus one for the walker.
    const int FrostWallSectionWidth = 2 * FrostWallBlocker + 1;

    static bool IsFrostWall(string? effect) => effect is "FrostWall" or "FrostWallAltX";
    static readonly RuleTable<GameArea, List<FrostWall>> FrostWallsByArea = new();

    sealed class FrostWall(GameArea area, uint actor, long end)
    {
        public readonly GameArea Area = area;
        public readonly uint Actor = actor;
        public readonly long End = end;
        public readonly List<((int X, int Y) At, ProjectileInteraction Surface)> Sections = [];
        public readonly HashSet<Player> Viewers = [];
        public readonly List<uint> RingSections = [];
        public (uint Id, (int X, int Y) At, int Radius)? Ring;
        public bool Ended;
        public void Attach(Player viewer)
        {
            if (!Viewers.Add(viewer)) return;
            if (Ring is { } ring) viewer.SetRingBlocker(ring.Id, ring.At.X, ring.At.Y, ring.Radius);
            foreach (var (at, surface) in Sections)
                viewer.SetObjectBlocker((uint)surface.Id, at.X, at.Y, FrostWallBlocker, actorOrChest: false);
        }
    }

    static void AttachFrostWallBlockers(Player player)
    {
        if (!FrostWallsByArea.TryGetValue(player.Area, out var walls)) return;
        lock (walls)
            foreach (var wall in walls) wall.Attach(player);
    }

    internal sealed record FrostWallContact((int X, int Y) At, int Radius, double More,
        Func<uint, (int X, int Y), bool> Covers, Action<uint> Hit);

    public sealed partial class ProjectileSession
    {
        readonly List<FrostWall> frostWalls = [];

        internal void ReleaseVaalGlacialHammerRing(int effect, (int X, int Y) at,
            IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster)
        {
            double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, effect));
            if (!Active || seconds <= 0) return;
            int radius = VaalGlacialHammerRingRadius;
            var area = Player.Area;
            var wall = new FrostWall(area, Player.Id, Runtime.Now + ProjectileRuntime.Time(seconds))
            {
                Ring = (Player.TakeObjectId(), at, radius),
            };
            var areaWalls = FrostWallsByArea.GetOrCreateValue(area);
            frostWalls.Add(wall);
            lock (areaWalls)
            {
                areaWalls.Add(wall);
                foreach (var viewer in Player.Frames.Players()) wall.Attach(viewer);
                wall.Attach(Player);
            }

            int count = (int)Math.Ceiling(Math.Tau * radius / FrostWallSectionWidth);
            for (int section = 0; section < count; section++)
            {
                double angle = Math.Tau * section / count;
                int x = at.X + (int)Math.Round(radius * Math.Cos(angle));
                int y = at.Y + (int)Math.Round(radius * Math.Sin(angle));
                if (!Player.Layout.WalkableFor(x, y, 0)) continue;
                uint id = Player.TakeObjectId();
                wall.RingSections.Add(id);
                Player.TrackProjectileObject(id);
                Create(id, () => wall.Ended ? null : InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(FrostWallType), TemporaryWallBlob(x, y, (float)angle, blocking: false)),
                    wake: true, log: "Vaal Glacial Hammer ice ring section");
            }
            Runtime.Schedule(wall.End, () => EndFrostWall(wall));
        }

        internal void ReleaseFrostWall(uint actor, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) from, (int X, int Y) aim,
            Func<bool> current, Action<FrostWallContact> damage)
        {
            int length = own.GetValueOrDefault(Stat.WallMaximumLength);
            long interval = ProjectileRuntime.Time(own.GetValueOrDefault(Stat.WallExpandDelayMs) / 1000d);
            double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, effect));
            seconds *= Math.Max(0, 1 + (caster.GetValueOrDefault(Stat.FrostWallDurationPlusPct)
                + own.GetValueOrDefault(Stat.FrostWallDurationPlusPct)) / 100d);
            if (length <= 0 || seconds <= 0) return;

            var centre = Vector(Player.Layout.WalkableFor(aim.X, aim.Y, 0) ? aim : Player.Layout.Near(aim));
            var normal = (Vector(aim) - Vector(from)).Unit;
            if (normal.Length == 0) normal = new(1, 0);
            var along = new ProjectileVector(-normal.Y, normal.X);
            float rotation = (float)Math.Atan2(normal.Y, normal.X);
            int count = (length + FrostWallSectionWidth - 1) / FrostWallSectionWidth;
            double spacing = length / (double)count;
            var area = Player.Area;
            var wall = new FrostWall(area, actor, Runtime.Now + ProjectileRuntime.Time(seconds));
            var areaWalls = FrostWallsByArea.GetOrCreateValue(area);
            frostWalls.Add(wall);
            lock (areaWalls)
            {
                areaWalls.Add(wall);
                foreach (var viewer in Player.Frames.Players()) wall.Attach(viewer);
                wall.Attach(Player);
            }

            var struck = new HashSet<uint>();
            int perWall = own.GetValueOrDefault(Stat.FrostWallDamagePlusPctFinalPerActiveWall);
            double more = 1 + perWall * .01 * frostWalls.Count(active => !ReferenceEquals(active, wall)
                && active.Actor == actor && active.Sections.Count > 0 && active.End > Runtime.Now);
            long started = Runtime.Now;
            // Emerge from the aim towards the ends, one section per interval.
            foreach (var (index, order) in Enumerable.Range(0, count)
                .OrderBy(section => Math.Abs(section - (count - 1) * .5)).Select((section, order) => (section, order)))
            {
                var point = centre + along * ((index - (count - 1) * .5) * spacing);
                long due = started + interval * order;
                if (due < wall.End)
                    Runtime.Schedule(due, () => PlaceSection(point));
            }
            Runtime.Schedule(wall.End, () => EndFrostWall(wall));

            void PlaceSection(ProjectileVector point)
            {
                if (wall.Ended || !Active || !current()) return;
                var at = (X: (int)Math.Round(point.X), Y: (int)Math.Round(point.Y));
                if (!Player.Layout.WalkableFor(at.X, at.Y, 0)) return;
                uint id = Player.TakeObjectId();
                var half = along * (spacing * .5);
                var surface = new ProjectileInteraction(id, ProjectileInteractionKind.Solid, point - half, point + half)
                {
                    Team = 2, StartsAt = Runtime.Now, EndsAt = wall.End,
                };
                var surfaces = ProjectileSurfaces.GetOrCreateValue(area);
                lock (surfaces) surfaces.Add(surface);
                lock (areaWalls)
                {
                    wall.Sections.Add((at, surface));
                    foreach (var viewer in wall.Viewers)
                        if (!viewer.Closed && !viewer.LeavingArea && ReferenceEquals(viewer.Area, area))
                            viewer.SetObjectBlocker(id, at.X, at.Y, FrostWallBlocker, actorOrChest: false);
                }

                Player.TrackProjectileObject(id);
                Create(id, () => wall.Ended ? null : InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(FrostWallType), TemporaryWallBlob(at.X, at.Y, rotation, blocking: true)),
                    wake: true, log: "Frost Wall section");
                damage(new(at, FrostWallSectionWidth + 6, Math.Max(0, more), Covers, Hit));

                bool Covers(uint target, (int X, int Y) position)
                {
                    if (struck.Contains(target) || !area.Monsters.TryGetValue(target, out var monster)) return false;
                    int reach = FrostWallBlocker + Math.Max(0, LivingCollision.Size(monster));
                    return Math.Abs((long)at.X - position.X) <= reach && Math.Abs((long)at.Y - position.Y) <= reach;
                }

                void Hit(uint target)
                {
                    struck.Add(target);
                    if (!area.Monsters.TryGetValue(target, out var monster) || !KnockbackAllowed(monster)) return;
                    PushFromFrostWall(Player, monster, point, normal, ProjectileWorldTime(Player));
                }
            }
        }

        static void PushFromFrostWall(Player player, SpawnedMonster monster, ProjectileVector section,
            ProjectileVector normal, double now)
        {
            var at = Vector(monster.Walk.Position(now));
            double side = (at - section).Dot(normal) < 0 ? -1 : 1;
            int body = Math.Max(0, LivingCollision.Size(monster));
            int reach = FrostWallBlocker + body + 1;
            // The wall already intersects the body. Look for its first legal point outside the wall on that side.
            for (int distance = reach; distance <= reach + 2; distance++)
            {
                var to = at + normal * (distance * side);
                var cell = (X: (int)Math.Round(to.X), Y: (int)Math.Round(to.Y));
                if (!player.Layout.WalkableFor(cell.X, cell.Y, body) || player.Barrier.Contains(cell)
                    || ClientPathfinder.ObjectBlocks(player.StationaryBlockers, cell.X, cell.Y, body + 1, reach + 4)) continue;
                KnockbackCommitLocked(monster, cell, now);
                return;
            }
        }

        void EndFrostWall(FrostWall wall)
        {
            if (wall.Ended) return;
            wall.Ended = true;
            frostWalls.Remove(wall);
            var areaWalls = FrostWallsByArea.GetOrCreateValue(wall.Area);
            (ProjectileInteraction Surface, uint Id)[] sections;
            Player[] viewers;
            lock (areaWalls)
            {
                areaWalls.Remove(wall);
                sections = [.. wall.Sections.Select(s => (s.Surface, (uint)s.Surface.Id))];
                viewers = [.. wall.Viewers];
                wall.Viewers.Clear();
            }
            if (wall.Ring is { } ring)
            {
                foreach (var viewer in viewers) viewer.RemoveBlocker(ring.Id);
                foreach (uint id in wall.RingSections) RemoveTemporaryWallObject(wall.Area, id);
                return;
            }
            var surfaces = ProjectileSurfaces.GetOrCreateValue(wall.Area);
            lock (surfaces)
                foreach (var (surface, _) in sections)
                    surfaces.Remove(surface);
            foreach (var (_, id) in sections)
            {
                foreach (var viewer in viewers) viewer.RemoveBlocker(id);
                RemoveTemporaryWallObject(wall.Area, id);
            }
        }

        void ClearFrostWalls()
        {
            if (frostWalls.Count == 0) return;
            var area = frostWalls[0].Area;
            void Remove(GameArea _)
            {
                while (frostWalls.Count > 0) EndFrostWall(frostWalls[^1]);
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}

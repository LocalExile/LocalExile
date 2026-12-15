using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int ExileFrostWallEffect = 1024;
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
        public bool Ended;
        public void Attach(Player viewer)
        {
            if (!Viewers.Add(viewer)) return;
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

    static uint[] DiscardFrostWall(FrostWall wall)
    {
        var areaWalls = FrostWallsByArea.GetOrCreateValue(wall.Area);
        Player[] viewers;
        (ProjectileInteraction Surface, uint Id)[] sections;
        lock (areaWalls)
        {
            if (wall.Ended) return [];
            wall.Ended = true;
            areaWalls.Remove(wall);
            sections = [.. wall.Sections.Select(s => (s.Surface, (uint)s.Surface.Id))];
            viewers = [.. wall.Viewers];
            wall.Viewers.Clear();
        }
        var surfaces = ProjectileSurfaces.GetOrCreateValue(wall.Area);
        lock (surfaces)
            foreach (var (surface, _) in sections)
                surfaces.Remove(surface);
        uint[] ids = [.. sections.Select(section => section.Id)];
        foreach (uint id in ids)
            foreach (var viewer in viewers)
                if (ReferenceEquals(viewer.Area, wall.Area)) viewer.RemoveBlocker(id);
        return ids;
    }

    internal sealed record FrostWallContact((int X, int Y) At, int Radius, double More,
        Func<uint, (int X, int Y), bool> Covers, Action<uint> Hit);

    public sealed partial class ProjectileSession
    {
        readonly List<FrostWall> frostWalls = [];

        readonly record struct FrostWallPattern(int Length, long Interval, double Seconds, int DamagePerWall);

        FrostWallPattern? CaptureFrostWall(int effect, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster)
        {
            int length = own.GetValueOrDefault(Stat.WallMaximumLength);
            long interval = ProjectileRuntime.Time(own.GetValueOrDefault(Stat.WallExpandDelayMs) / 1000d);
            double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, effect));
            seconds *= Math.Max(0, 1 + (caster.GetValueOrDefault(Stat.FrostWallDurationPlusPct)
                + own.GetValueOrDefault(Stat.FrostWallDurationPlusPct)) / 100d);
            return length > 0 && seconds > 0
                ? new(length, interval, seconds, own.GetValueOrDefault(Stat.FrostWallDamagePlusPctFinalPerActiveWall))
                : null;
        }

        internal void ReleaseExileFrostWall(uint actor, SpawnedMonster monster, (int X, int Y) from, (int X, int Y) target)
        {
            var normal = (Vector(target) - Vector(from)).Unit;
            if (normal.Length == 0) return;
            // Keep the first section clear of the target's body; extend the wall across its escape route.
            var centre = Vector(target) + normal * (2 * FrostWallBlocker + 2);
            var aim = ((int)Math.Round(centre.X), (int)Math.Round(centre.Y));
            if (NativeMonsterSkillStats(SkillsFor(Player), ExileFrostWallEffect, monster.Level) is not { } stats) return;
            var area = Player.Area;
            ReleaseFrostWall(actor, ExileFrostWallEffect, stats, new Dictionary<uint, int>(), from, aim,
                () => ReferenceEquals(Player.Area, area), _ => { });
        }

        internal void ReleaseFrostWall(uint actor, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) from, (int X, int Y) aim,
            Func<bool> current, Action<FrostWallContact> damage)
        {
            if (CaptureFrostWall(effect, own, caster) is { } pattern)
                ReleaseFrostWall(actor, pattern, from, aim, current, damage);
        }

        long ReleaseFrostWall(uint actor, FrostWallPattern pattern, (int X, int Y) from, (int X, int Y) aim,
            Func<bool> current, Action<FrostWallContact> damage)
        {
            var (length, interval, seconds, perWall) = pattern;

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
            return wall.End;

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
                    double now = ProjectileWorldTime(Player);
                    if (!area.Monsters.TryGetValue(target, out var monster) || !KnockbackAllowed(monster, now)) return;
                    PushFromFrostWall(Player, monster, point, normal, now);
                }
            }
        }

        /// <summary>Spawns a ring of temporary Frost Wall segments around <paramref name="centre"/> (e.g. Vaal Glacial
        /// Hammer's crystalline cage), reusing the same area blockers, projectile surfaces and expiry cleanup.</summary>
        internal void ReleaseFrostWallRing(uint actor, (int X, int Y) centre, double radius, double seconds,
            byte team, Func<bool> current)
        {
            if (seconds <= 0 || radius < FrostWallBlocker + 4 || !Active || !current()) return;
            double ringRadius = Math.Clamp(radius, 11, 22);
            int count = Math.Clamp((int)Math.Round(Math.Tau * ringRadius / FrostWallSectionWidth), 8, 18);
            double halfChord = Math.Max(2.0, Math.PI * ringRadius / count);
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

            var playersNow = AreaPlayers(Player).Select(p => p.Walk.Position(AreaTime(p))).ToArray();
            var placed = new HashSet<(int X, int Y)>();
            for (int i = 0; i < count; i++)
            {
                double angle = i * (Math.Tau / count);
                double nx = Math.Cos(angle), ny = Math.Sin(angle);
                var point = new ProjectileVector(centre.X + nx * ringRadius, centre.Y + ny * ringRadius);
                var at = (X: (int)Math.Round(point.X), Y: (int)Math.Round(point.Y));
                if (!placed.Add(at) || !Player.Layout.WalkableFor(at.X, at.Y, 0) || Player.Barrier.Contains(at)) continue;
                // Keep wall segments from spawning directly on top of a player and pinning them inside a blocker cell.
                if (playersNow.Any(p => Math.Abs(p.X - at.X) <= FrostWallBlocker + 1 && Math.Abs(p.Y - at.Y) <= FrostWallBlocker + 1)) continue;
                uint id = Player.TakeObjectId();
                var along = new ProjectileVector(-ny, nx);
                float rotation = (float)Math.Atan2(ny, nx);
                var half = along * halfChord;
                var surface = new ProjectileInteraction(id, ProjectileInteractionKind.Solid, point - half, point + half)
                {
                    Team = team, StartsAt = Runtime.Now, EndsAt = wall.End,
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
                    wake: true, log: "Vaal Glacial Hammer ice wall section");
            }
            if (wall.Sections.Count == 0) EndFrostWall(wall);
            else Runtime.Schedule(wall.End, () => EndFrostWall(wall));
        }

        void SuspendFrostWall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem spell,
            (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas, FrostWallPattern pattern,
            SacrificeUse sacrifice, double hitAndAilmentMore)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0) is not { } snapshot)
                return;
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                // Retain the life sacrifice already paid by the owner's hit, without charging for the replay.
                var saved = snapshot with
                {
                    Actor = id,
                    Origin = from,
                    HitInputs = WithSuspendedChaos(snapshot.HitInputs, sacrifice.CapturedAddedChaos),
                };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls);
                long end = Runtime.Now;
                foreach (var centre in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseFrostWall(id, pattern, from, centre, Current, contact =>
                        ReplayDelayedMirageHit(gem, saved, contact.At, contact.Radius, critical, Current,
                            1, hitAndAilmentMore * contact.More * suspension.More,
                            targetFilter: contact.Covers, onDirectHit: contact.Hit)));
                return Task.FromResult(end);
            });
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
                KnockbackCommitLocked(monster, cell, now, player.Area);
                return;
            }
        }

        void EndFrostWall(FrostWall wall)
        {
            if (wall.Ended) return;
            frostWalls.Remove(wall);
            foreach (uint id in DiscardFrostWall(wall)) RemoveTemporaryWallObject(wall.Area, id);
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

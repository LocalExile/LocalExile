using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int ExileFrostWallEffect = 1024;
    internal const int MercenaryFrostWall = 1017;
    const string FrostWallType = "Metadata/Effects/Spells/frostwall/FrostWall";
    const int FrostWallBlocker = 3; // Positioned.object_size 4, minus one for the walker.
    const int FrostWallSectionWidth = 2 * FrostWallBlocker + 1;
    // Local choice, a bound on one ring's objects: +500% area needs about 43 sections, 128 closes a radius of 142
    // (about +5000%). A wider ring stops growing there instead of opening gaps.
    const int PlayerFrostRingMaxSections = 128;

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
                viewer.SetObjectBlocker((uint)surface.Id, at.X, at.Y, FrostWallBlocker, actorOrChest: false,
                    collisionRadius: null, blocks: null, phased: true);
        }
    }

    static void AttachFrostWallBlockers(Player player)
    {
        if (!FrostWallsByArea.TryGetValue(player.Area, out var walls)) return;
        lock (walls)
            foreach (var wall in walls) wall.Attach(player);
    }

    static (int X, int Y)? FrostWallDisplacement(Player player, (int X, int Y) from, ProjectileVector section,
        ProjectileVector normal, int body)
    {
        var at = new ProjectileVector(from.X, from.Y);
        double side = (at - section).Dot(normal) < 0 ? -1 : 1;
        int reach = FrostWallBlocker + body + 1;
        // Start outside the wall that already intersects the body.
        for (int distance = reach; distance <= reach + 2; distance++)
        {
            var to = at + normal * (distance * side);
            var cell = (X: (int)Math.Round(to.X), Y: (int)Math.Round(to.Y));
            if (player.Layout.WalkableFor(cell.X, cell.Y, body) && !player.Barrier.Contains(cell)
                && !ClientPathfinder.ObjectBlocks(player.StationaryBlockers, cell.X, cell.Y, body + 1, reach + 4))
                return cell;
        }
        return null;
    }

    static void PlaceMonsterFrostWall(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int effect,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var own = GolemData.Skill(SkillsFor(player), effect, monster.Level).Stats;
        var modifiers = monster.Effects;
        var struck = new HashSet<uint>();
        bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, monster);
        System.Diagnostics.Debug.Assert(own.GetValueOrDefault(Stat.WallExpandDelayMs) > 0
            && own.GetValueOrDefault(Stat.WallMaximumLength) > 0);
        var session = EncounterProjectiles(player);
        session.ScheduleContact(ProjectileRuntime.Time(AreaTime(player)), Current, () =>
            session.ReleaseFrostWall(id, effect, own, modifiers.Stats, from, aim, Current,
                section => _ = HitSection(section), team: 1));

        async Task HitSection(FrostWallContact section)
        {
            const int reach = FrostWallBlocker + LivingCollision.PlayerSize;
            bool Covers((int X, int Y) at) => Math.Abs((long)at.X - section.At.X) <= reach
                && Math.Abs((long)at.Y - section.At.Y) <= reach;
            foreach (var peer in AreaPlayers(player).ToArray())
            {
                bool push = !struck.Contains(peer.Id);
                await MonsterPeerAreaHit(peer, area, id, monster, attack, section.At, section.Radius, sequence,
                    hitOnce: struck, coverage: Covers, current: Current);
                if (!push || !struck.Contains(peer.Id) || peer.PlayerUpdatesState is not PlayerUpdatesState updates) continue;
                await AsPlayer(peer, updates, () => SendWorldRecord(peer, peer.Id, [], "monster Frost Wall knockback", atGate: () =>
                {
                    using var mutation = ProjectileMutation(peer, phase: "send");
                    double now = AreaTime(peer);
                    if (!Current() || peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || peer.Paused
                        || !ReferenceEquals(peer.Area, area) || InGracePeriod(peer)
                        || ActiveSkillCannotBeKnockedBack(peer, now) || PlayerStat(peer, Stat.CannotBeKnockedBack) != 0) return null;
                    var at = peer.Walk.Position(now);
                    var centre = new ProjectileVector(section.At.X, section.At.Y);
                    if (!Covers(at) || FrostWallDisplacement(peer, at, centre, section.Normal, LivingCollision.PlayerSize) is not { } to)
                        return null;
                    Interlocked.Increment(ref peer.ActionCount);
                    if (peer.Connection.LockstepClient) peer.LockstepSkill.Interrupt();
                    SetChannelSkill(peer, 0, now);
                    peer.Walk.Teleport(to.X, to.Y, now);
                    return [.. InstanceProtocol.ActionEnded(peer.Id), .. InstanceProtocol.Teleport(peer.Id, to.X, to.Y,
                        worldZ: InstanceProtocol.FollowTerrainZ)];
                }));
            }
        }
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

    public sealed record FrostWallContact((int X, int Y) At, int Radius, double More,
        Func<uint, (int X, int Y), bool> Covers, Action<uint> Hit)
    {
        public ProjectileVector Normal { get; init; }
    }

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

        public void ReleaseFrostWall(uint actor, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) from, (int X, int Y) aim,
            Func<bool> current, Action<FrostWallContact> damage) =>
            ReleaseFrostWall(actor, effect, own, caster, from, aim, current, damage, team: 2);

        public void ReleaseFrostWall(uint actor, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) from, (int X, int Y) aim,
            Func<bool> current, Action<FrostWallContact> damage, byte team)
        {
            if (CaptureFrostWall(effect, own, caster) is { } pattern)
                ReleaseFrostWall(actor, pattern, from, aim, current, damage, team);
        }

        long ReleaseFrostWall(uint actor, FrostWallPattern pattern, (int X, int Y) from, (int X, int Y) aim,
            Func<bool> current, Action<FrostWallContact> damage, byte team = 2)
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
                if (!Player.Layout.WalkableFor(at.X, at.Y, 0) || team == 1 && Player.Barrier.Contains(at)) return;
                uint id = Player.TakeObjectId();
                var half = along * (spacing * .5);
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
                            viewer.SetObjectBlocker(id, at.X, at.Y, FrostWallBlocker, actorOrChest: false,
                                collisionRadius: null, blocks: null, phased: true);
                }

                Player.TrackProjectileObject(id);
                Create(id, () => wall.Ended ? null : InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(FrostWallType), TemporaryWallBlob(at.X, at.Y, rotation, blocking: true)),
                    wake: true, log: "Frost Wall section");
                damage(new FrostWallContact(at, FrostWallSectionWidth + 6, Math.Max(0, more), Covers, Hit) { Normal = normal });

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
        public void ReleaseFrostWallRing(uint actor, (int X, int Y) centre, double radius, double seconds,
            byte team, Func<bool> current)
        {
            if (!(seconds > 0 && radius >= FrostWallBlocker + 4) || !Active || !current()) return;
            // The player's ring (team 0) grows with area of effect, with as many sections as it needs to stay shut.
            double ringRadius = Math.Clamp(radius, 11,
                team == 0 ? PlayerFrostRingMaxSections * FrostWallSectionWidth / Math.Tau : 22);
            int count = Math.Clamp((int)Math.Round(Math.Tau * ringRadius / FrostWallSectionWidth), 8,
                team == 0 ? PlayerFrostRingMaxSections : 18);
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
                            viewer.SetObjectBlocker(id, at.X, at.Y, FrostWallBlocker, actorOrChest: false,
                                collisionRadius: null, blocks: null, phased: true);
                }

                Player.TrackProjectileObject(id);
                Create(id, () => wall.Ended ? null : InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(FrostWallType), TemporaryWallBlob(at.X, at.Y, rotation, blocking: true)),
                    wake: true, log: wall.Sections.Count == 1 ? "Vaal Glacial Hammer ice wall" : null);
            }
            if (wall.Sections.Count == 0) EndFrostWall(wall);
            else Runtime.Schedule(wall.End, () => EndFrostWall(wall));
        }

        void SuspendFrostWall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem spell,
            (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas, FrostWallPattern pattern,
            SacrificeUse sacrifice, double hitAndAilmentMore, int suspendedArt)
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
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                long end = Runtime.Now;
                foreach (var centre in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseFrostWall(id, pattern, from, centre, Current, contact =>
                        ReplayDelayedMirageHit(gem, saved, contact.At, contact.Radius, critical, Current,
                            1, hitAndAilmentMore * contact.More * suspension.More,
                            targetFilter: contact.Covers, onDirectHit: contact.Hit)));
                return Task.FromResult(end);
            }, art: suspendedArt);
        }

        static void PushFromFrostWall(Player player, SpawnedMonster monster, ProjectileVector section,
            ProjectileVector normal, double now)
        {
            if (FrostWallDisplacement(player, monster.Walk.Position(now), section, normal,
                Math.Max(0, LivingCollision.Size(monster))) is { } to)
                KnockbackCommitLocked(monster, to, now, player.Area);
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

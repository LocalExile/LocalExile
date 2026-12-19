using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int YorishiVaalGlacialHammer = 1008;

    static bool IsYorishiIcePrison(SpawnedMonster boss, MonsterAttack attack) =>
        boss.Variety?.Row == 4582 && attack.Effect == YorishiVaalGlacialHammer;

    static void ArmYorishiIcePrison(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        (int X, int Y) centre)
    {
        if (!IsYorishiIcePrison(boss, attack)) return;
        var stats = GolemData.Skill(SkillsFor(player), YorishiVaalGlacialHammer, boss.Level).Stats;
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        double radius = SkillArea.Radius(20, stats.GetValueOrDefault, spell: false) * boss.Effects.AreaScaleFactor;
        if (duration <= 0 || radius <= FrostWallBlocker) return;
        var area = player.Area;
        InArea(player, world =>
        {
            if (!ReferenceEquals(world, area) || !MonsterPresent(player, id, boss)) return;
            var walls = FrostWallsByArea.GetOrCreateValue(world);
            var surfaces = ProjectileSurfaces.GetOrCreateValue(world);
            long start = ProjectileRuntime.Time(AreaTime(player));
            var wall = new FrostWall(world, id, start + ProjectileRuntime.Time(duration));
            int count = Math.Clamp((int)Math.Ceiling(Math.Tau * radius / 5), 6, 128);
            var origin = new ProjectileVector(centre.X, centre.Y);
            var players = AreaPlayers(player).Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, world)).ToArray();
            var occupants = players.Select(p => p.Walk.Position(AreaTime(player))).ToArray();
            lock (walls)
            {
                if (walls.Any(existing => existing.Actor == id)) return;
                for (int i = 0; i < count; i++)
                {
                    double angle = i * Math.Tau / count;
                    var point = origin + Unit(angle) * radius;
                    var at = (X: (int)Math.Round(point.X), Y: (int)Math.Round(point.Y));
                    if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
                    // Match Frost Wall's ring rule so a party member cannot be pinned inside a segment.
                    if (occupants.Any(p => Math.Abs(p.X - at.X) <= FrostWallBlocker + 1
                        && Math.Abs(p.Y - at.Y) <= FrostWallBlocker + 1)) continue;
                    uint section = player.TakeObjectId();
                    double halfArc = Math.PI / count;
                    var surface = new ProjectileInteraction(section, ProjectileInteractionKind.Solid,
                        origin + Unit(angle - halfArc) * radius, origin + Unit(angle + halfArc) * radius)
                    { Team = 2, StartsAt = start, EndsAt = wall.End };
                    wall.Sections.Add((at, surface));
                    lock (surfaces) surfaces.Add(surface);
                    world.Delta.Add(section, InstanceEntities.CreateObject(section, InstanceEntities.ObjectTypeHash(FrostWallType),
                        ProjectileSession.TemporaryWallBlob(at.X, at.Y, (float)angle, blocking: true)),
                        "Yorishi ice prison", AreaDelta.Kind.Create);
                    world.Delta.Add(section, InstanceProtocol.EnterWakeZone(section), null, AreaDelta.Kind.World);
                }
                if (wall.Sections.Count == 0) return;
                walls.Add(wall);
                foreach (var viewer in players) wall.Attach(viewer);
            }
            world.Callbacks.Add(new ScheduledCallback
            {
                EndFrame = world.Frame + AreaDelayFrames(duration),
                Source = CombatLifetime,
                OnEnd = _ => Remove(),
                OnCancel = Remove,
            }, world.Frame);

            void Remove()
            {
                foreach (uint section in DiscardFrostWall(wall))
                    world.Delta.RemoveSharedObject(section, InstanceProtocol.RemoveObject(section));
            }
        });

        static ProjectileVector Unit(double angle) => new(Math.Cos(angle), Math.Sin(angle));
    }
}

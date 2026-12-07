using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int YorishiVaalGlacialHammer = 1008;

    static void ArmYorishiIcePrison(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        (int X, int Y) centre)
    {
        if (boss.Variety?.Row != 4582 || attack.Effect != YorishiVaalGlacialHammer) return;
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
            lock (walls)
            {
                if (walls.Any(existing => existing.Actor == id)) return;
                for (int i = 0; i < count; i++)
                {
                    double angle = i * Math.Tau / count;
                    var point = origin + Unit(angle) * radius;
                    var at = (X: (int)Math.Round(point.X), Y: (int)Math.Round(point.Y));
                    if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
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
                foreach (var viewer in AreaPlayers(player)) wall.Attach(viewer);
            }
            world.Timers.After(world.Frame, AreaDelayFrames(duration), _ =>
            {
                foreach (uint section in DiscardFrostWall(wall))
                    world.Delta.RemoveSharedObject(section, InstanceProtocol.RemoveObject(section));
            }, source: CombatLifetime);
        });

        static ProjectileVector Unit(double angle) => new(Math.Cos(angle), Math.Sin(angle));
    }
}

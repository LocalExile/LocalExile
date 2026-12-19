using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int ThornmaulWallEffect = 11328;

    internal static bool ThornmaulWall(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row is (8637 or 8681) && effect == ThornmaulWallEffect;

    static async Task RunThornmaulWalls(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) from, (int X, int Y) aim, double start, double castSeconds)
    {
        var stats = GolemData.Skill(SkillsFor(player), ThornmaulWallEffect, boss.Level).Stats;
        int length = stats.GetValueOrDefault(Stat.WallMaximumLength);
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (length <= 0 || duration <= 0) return;

        var origin = new ProjectileVector(from.X, from.Y);
        var direction = (new ProjectileVector(aim.X, aim.Y) - origin).Unit;
        if (direction.Length == 0) direction = new(1, 0);
        var perpendicular = new ProjectileVector(-direction.Y, direction.X);
        var right = origin + direction * (100 / WorldUnits.PerCell) - perpendicular * (200.725 / WorldUnits.PerCell);
        var left = origin + direction * (100 / WorldUnits.PerCell) + perpendicular * (199.632 / WorldUnits.PerCell);
        if (!await WaitMonsterActionTime(player, id, boss, action, start + castSeconds * .02408)) return;
        PutWall(right);
        if (!await WaitMonsterActionTime(player, id, boss, action, start + castSeconds * .07846)) return;
        PutWall(left);

        void PutWall(ProjectileVector wallStart) => InArea(player, world =>
        {
            if (!MonsterActionCurrent(player, id, boss, action)) return;
            long now = ProjectileRuntime.Time(AreaTime(player));
            var wall = new FrostWall(world, id, now + ProjectileRuntime.Time(duration));
            var walls = FrostWallsByArea.GetOrCreateValue(world);
            var surfaces = ProjectileSurfaces.GetOrCreateValue(world);
            float rotation = (float)Math.Atan2(perpendicular.Y, perpendicular.X);
            for (int offset = 0; offset < length; offset += FrostWallSectionWidth)
            {
                double end = Math.Min(length, offset + FrostWallSectionWidth);
                var point = wallStart + direction * ((offset + end) * .5);
                var at = (X: (int)Math.Round(point.X), Y: (int)Math.Round(point.Y));
                if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
                uint section = player.TakeObjectId();
                var surface = new ProjectileInteraction(section, ProjectileInteractionKind.Solid,
                    wallStart + direction * offset, wallStart + direction * end)
                {
                    Team = 2, StartsAt = now, EndsAt = wall.End,
                };
                wall.Sections.Add((at, surface));
                lock (surfaces) surfaces.Add(surface);
                world.Delta.Add(section, InstanceEntities.CreateObject(section, InstanceEntities.ObjectTypeHash(FrostWallType),
                    ProjectileSession.TemporaryWallBlob(at.X, at.Y, rotation, blocking: true)), "Thornmaul blocking wall",
                    AreaDelta.Kind.Create);
                world.Delta.Add(section, InstanceProtocol.EnterWakeZone(section), null, AreaDelta.Kind.World);
            }
            if (wall.Sections.Count == 0) return;
            lock (walls) walls.Add(wall);
            foreach (var viewer in AreaPlayers(player)) wall.Attach(viewer);
            world.Callbacks.After(world.Frame, AreaDelayFrames(duration), _ =>
            {
                foreach (uint section in DiscardFrostWall(wall))
                    world.Delta.RemoveSharedObject(section, InstanceProtocol.RemoveObject(section));
            }, source: CombatLifetime);
        });
    }
}

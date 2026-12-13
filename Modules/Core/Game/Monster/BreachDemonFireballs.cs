using GameServer.Core.World;

public static partial class Game
{
    const int BreachDemonFireball = 12777;
    const double BreachDemonFireballClip = 2.166;

    internal static bool UsesBreachDemonFireballs(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10461 && effect == BreachDemonFireball;

    // BreachFodderDemon2.ao contacts for SpellAreaOfEffectFire (staff_beam_01).
    static readonly (double Time, ContactPoint Point)[] BreachDemonFireballContacts =
    [
        (.65, new(-33.9921f, -116.7361f, -168.9875f)),
        (.75, new(1.1398f, -138.3947f, -129)),
        (.85, new(46.8892f, -113.0534f, -115.5593f)),
    ];

    static void LaunchBreachDemonFireballs(Player player, uint id, SpawnedMonster demon, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, ushort sequence, double started, double seconds,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        var direction = GroundSlamWave.Direction(origin, aim);
        using (ProjectileMutation(player))
            foreach (var (time, point) in BreachDemonFireballContacts)
            {
                int x = origin.X + (int)Math.Round(direction.X * point.ForwardCells + direction.Y * point.X / WorldUnits.PerCell);
                int y = origin.Y + (int)Math.Round(direction.Y * point.ForwardCells - direction.X * point.X / WorldUnits.PerCell);
                double delay = seconds * time / BreachDemonFireballClip;
                double due = player.Connection.LockstepClient ? LockstepShotAt(started, delay) : started + delay;
                var release = new MonsterRelease("staff_beam_01", time / BreachDemonFireballClip, point, false);
                LaunchMonsterProjectile(player, id, demon, attack with { Release = release },
                    shot, action, aim, due, sequence, releasedFrom: (x, y));
            }
    }

    internal static MonsterAttack? ShapeBreachDemonFireballs(SkillCatalog catalog, MonsterAttack attack)
    {
        const string art = "Metadata/Projectiles/BreachFodderDemon2DelayedFireballs";
        if (catalog.Projectile(art) is not { } projectile) return null;
        return attack with
        {
            Seconds = BreachDemonFireballClip, StationaryAttack = true, Ranged = true, Range = 45,
            Projectile = new(projectile.Id, projectile.Speed, false, 2),
            ReleaseEffect = BreachDemonFireball,
        };
    }
}

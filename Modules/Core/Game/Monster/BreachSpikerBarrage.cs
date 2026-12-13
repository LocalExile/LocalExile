using GameServer.Core.World;

public static partial class Game
{
    const int BreachSpikerBarrage = 12782;
    const int BreachSpikerProjectile = 12781;
    const double BreachSpikerWindup = .666, BreachSpikerLoop = 1;
    const int BreachSpikerLoops = 2;

    internal static bool UsesBreachSpikerBarrage(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10470 && effect == BreachSpikerBarrage;

    internal static double BreachSpikerChannelSeconds => BreachSpikerWindup + BreachSpikerLoops * BreachSpikerLoop;

    // The loop in BreachFodderSpikeThrower.ao has one left and one right launch.
    static readonly (double Time, ContactPoint Point)[] BreachSpikerContacts =
    [
        (.104047, new(22.4519f, -101.996f, -168.959f)),
        (.619119, new(-23.5813f, -96.0867f, -156.25f)),
    ];

    static void LaunchBreachSpikerBarrage(Player player, uint id, SpawnedMonster spiker, MonsterAttack parent,
        int action, ushort sequence, double started, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        var catalog = SkillsFor(player);
        if (spiker.Variety is not { } variety || catalog.MonsterProjectile(BreachSpikerProjectile) is not { } shot) return;
        var raw = BossKits.AttackFor(player, variety, spiker.Level, BreachSpikerProjectile, parent.SkillId);
        var payload = raw with
        {
            Effect = BreachSpikerProjectile, ReleaseEffect = BreachSpikerProjectile, Range = parent.Range,
            Damage = spiker.Effects.Hit(raw.Damage, spiker.Level, raw.SkillPhysicalToCold),
        };
        var dir = GroundSlamWave.Direction(origin, aim);
        var single = shot with { Count = 1, Variation = 0, Lobbed = false };
        using (ProjectileMutation(player))
            for (int loop = 0; loop < BreachSpikerLoops; ++loop)
                foreach (var (time, point) in BreachSpikerContacts)
                {
                    double at = (BreachSpikerWindup + loop * BreachSpikerLoop + time) * seconds / BreachSpikerChannelSeconds;
                    double due = player.Connection.LockstepClient ? LockstepShotAt(started, at) : started + at;
                    var from = (origin.X + (int)Math.Round(dir.X * point.ForwardCells + dir.Y * point.X / WorldUnits.PerCell),
                        origin.Y + (int)Math.Round(dir.Y * point.ForwardCells - dir.X * point.X / WorldUnits.PerCell));
                    var release = new MonsterRelease("barrage_01", time / BreachSpikerLoop, point, false);
                    LaunchMonsterProjectile(player, id, spiker, payload with { Release = release },
                        single, action, aim, due, sequence, releasedFrom: from);
                }
    }
}

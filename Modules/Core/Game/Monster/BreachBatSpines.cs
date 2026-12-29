using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int BreachBatSpine = 12778;

    internal static bool UsesBreachBatSpines(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10468 && effect == BreachBatSpine;

    // BreachEliteFingersBat.ao attack_02, 2100 ms. The four projectiles consume the first four contacts.
    static readonly (double Fraction, ContactPoint Point)[] BreachBatSpineContacts =
    [
        (.9286003 / 2.1, new(-15.9494f, -184.7015f, -246.6533f)),
        (.9409716 / 2.1, new(-15.8162f, -172.5836f, -253.7885f)),
        (.9603593 / 2.1, new(-17.5400f, -164.9807f, -260.7024f)),
        (.9797087 / 2.1, new(-11.6079f, -158.3802f, -263.5961f)),
    ];

    static void LaunchBreachBatSpines(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, ushort sequence, double started, double seconds,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        var forward = GroundSlamWave.Direction(origin, aim);
        double spread = shot.SpreadRadius;
        using (ProjectileMutation(player))
            for (int i = 0; i < BreachBatSpineContacts.Length; ++i)
            {
                var contact = BreachBatSpineContacts[i];
                double lateral = (i / 3d - .5) * spread;
                var landing = (aim.X - (int)Math.Round(forward.Y * lateral), aim.Y + (int)Math.Round(forward.X * lateral));
                var release = new MonsterRelease("attack_02", contact.Fraction, contact.Point, false);
                var due = player.Connection.LockstepClient
                    ? LockstepShotAt(started, seconds * contact.Fraction) : started + seconds * contact.Fraction;
                ScheduleStagedShot(player, id, monster, attack with { Release = release },
                    shot with { Count = 1, SpreadRadians = 0 }, action, landing, due, sequence);
            }
    }

    static async Task ImpactBreachBatSpine(Player player, GameArea area, HostileProjectileOffense shot,
        (int X, int Y) at, (int X, int Y) from, ProjectileEndReason reason)
    {
        var monster = shot.Monster;
        if (monster.Variety is not { } variety || !ReferenceEquals(player.Area, area)) return;
        bool midAir = reason == ProjectileEndReason.Enemy;
        int effect = midAir ? 12780 : 12779;
        int geometryRow = midAir ? 1210 : 1209;
        if (ClientTables.TableOrNull("GeometryAttack")?.Row(geometryRow) is not { } geometry) return;
        var hit = BossKits.TriggeredHit(player, monster, variety, effect, shot.Attack.SkillId)
            with { SharedShot = shot.Attack.SharedShot };
        double radius = geometry.Int("__col6") * monster.Effects.AreaScaleFactor;
        var instance = player.Instance;
        foreach (var target in instance.PlayersSnapshot)
        {
            bool Current() => StagedAttack.Eligible(target, instance) && ReferenceEquals(target.Area, area)
                && StagedSourcePresent(target, shot);
            if (!Current()) continue;
            await MonsterDetachedAreaHit(target, shot.MonsterId, monster, hit, at, radius, shot.Sequence, Current,
                pathFrom: null, reaveFrom: null, hitOnce: null, coverage: to => LobbedBurstReaches(target, from, to));
        }
    }
}

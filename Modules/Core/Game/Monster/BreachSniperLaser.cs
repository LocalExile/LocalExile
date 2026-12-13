using GameServer.Core;

public static partial class Game
{
    internal const int BreachSniperLaser = 12731;
    const int BreachSniperLaserHit = 12732;

    internal static bool UsesBreachSniperLaser(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10450 && effect == BreachSniperLaser;

    static async Task RunBreachSniperLaser(Player player, uint id, SpawnedMonster sniper, int action,
        double started, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        var move = ClientTables.TableOrNull("MoveDaemon")?.Row(101);
        if (move is not { } row || row.Int("__col0") != 103
            || sniper.Variety is not { } variety
            || !await WaitMonsterActionTime(player, id, sniper, action, started + seconds * (1.12732 / 3.733))) return;
        var raw = BossKits.AttackFor(player, variety, sniper.Level, BreachSniperLaserHit, 0);
        var hit = raw with { Effect = BreachSniperLaserHit,
            Damage = sniper.Effects.Hit(raw.Damage, sniper.Level, raw.SkillPhysicalToCold) };
        var heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        await NapuatziSoulWaves.Launch(player, id, sniper, origin, heading, row, trail: (hit, 1208));
    }
}

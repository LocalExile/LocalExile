using GameServer.Core;
using static Game;

internal static class MonsterDirectedAttacks
{
    internal const int ArchitectSawblades = 8603;
    internal const int BeastCleave = 7307;
    internal const int DjinnWaterBeam = 11694;

    internal static bool Handles(int effect) => effect is BeastCleave or ArchitectSawblades or DjinnWaterBeam;

    internal static async Task Run(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (attack.Effect == ArchitectSawblades)
        {
            await ReleaseArchitectSawblades(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        bool beam = attack.Effect == DjinnWaterBeam;
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return;
        dx /= length;
        dy /= length;
        double scale = monster.Effects.AreaScaleFactor;
        bool Inside((int X, int Y) point)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double along = x * dx + y * dy;
            if (along < 0) return false;
            return beam ? along <= 85 * scale && Math.Abs(x * dy - y * dx) <= 5 * scale
                : x * x + y * y <= 15 * scale * (15 * scale);
        }

    static async Task ReleaseArchitectSawblades(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (ClientTables.TableOrNull("MoveDaemon")?.Row(32) is not { } path
            || path.Int("__col0") != 33 || path.Int("MonsterVarietiesKeys") != 4837
            || !await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * .6)) return;
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double step = path.Int("__col9") * Math.PI / 180;
        int count = Math.Clamp(path.Int("__col1"), 1, 16);
        for (int blade = 0; blade < count && MonsterActionCurrent(player, id, monster, action); blade++)
            await NapuatziSoulWaves.Launch(player, id, monster, origin, heading + blade * step, path,
                trail: attack, contactRadius: 6);
    }

        // The djinn's three waterjet_01 contact keys, relative to its 3-second base cast.
        double[] fractions = beam ? [1.495 / 3, 1.795 / 3, 2.108 / 3] : [0.5];
        foreach (double fraction in fractions)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            var peers = player.Instance.Presence.PlayersExcept(player.Id);
            await Task.WhenAll(peers.Prepend(player)
                .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, player.Instance))
                .Select(target => ArenaHazards.Hit(target, id, monster, attack, Inside,
                    () => MonsterActionCurrent(player, id, monster, action))));
        }
    }
}

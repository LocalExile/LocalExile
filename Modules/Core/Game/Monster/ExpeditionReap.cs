public static partial class Game
{
    const int ExpeditionReapLeft = 12053, ExpeditionReapRight = 12054;

    internal static bool IsExpeditionReap(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 9286 && effect is ExpeditionReapLeft or ExpeditionReapRight;

    internal static MonsterAttack BuildExpeditionReap(SkillCatalog catalog, MonsterAttack attack, int effect) => attack with
    {
        Effect = effect, Range = 35, Ranged = true, StationaryAttack = true, Projectile = null,
        Seconds = catalog.CastTimeMs(effect) / 1000d,
    };

    static async Task RunExpeditionReap(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        // The caster's two attack clips place their distinct slash objects at the initial contact.
        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * (.648 / 1.5))) return;
        bool left = attack.Effect == ExpeditionReapLeft;
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        var center = MonsterCombos.ComputeEventOrigin(origin, left
            ? new ContactPoint(-20.3663f, -117.818f, -80.5496f)
            : new ContactPoint(20.3663f, -79.7401f, -80.5496f), facing);
        double scale = monster.Effects.AreaScaleFactor;
        double inner = 16 * scale, outer = 27 * scale;
        double cos = Math.Cos(facing), sin = Math.Sin(facing);
        bool Inside((int X, int Y) at)
        {
            double x = at.X - center.X, y = at.Y - center.Y;
            double distance = Math.Sqrt(x * x + y * y);
            return distance >= inner && distance <= outer && x * cos + y * sin >= -.5 * distance;
        }
        bool Current() => MonsterActionCurrent(player, id, monster, action);
        foreach (var peer in player.Frames.Players())
            if (ReferenceEquals(peer.Instance, player.Instance))
                await ArenaHazards.Hit(peer, id, monster, attack, Inside, Current);
    }
}

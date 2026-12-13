using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    const int BreachDemonFlame = 12775, BreachDemonFlameAlt = 12776;

    // BreachFodderDemon2.ao adds the contacts to the two 1500 ms rig clips.
    static readonly (double Time, float X, float Y)[] BreachDemonFlameContacts =
    [
        (.572401, 111.561f, -95.044f), (.703761, 13.0125f, -136.434f), (.818956, -55.2618f, -115.744f),
    ];
    static readonly (double Time, float X, float Y)[] BreachDemonFlameAltContacts =
    [
        (.492024, -26, -106), (.642217, 15, -111), (.794133, 57, -93),
    ];

    internal static bool UsesBreachDemonFlame(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10461 && effect is BreachDemonFlame or BreachDemonFlameAlt;

    static async Task RunBreachDemonFlame(Player player, uint id, SpawnedMonster demon, MonsterAttack attack,
        int action, double started, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        bool alt = attack.Effect == BreachDemonFlameAlt;
        if (ClientTables.TableOrNull("GeometryAttack")?.Row(alt ? 1214 : 1213) is not { } shape) return;
        double scale = demon.Effects.AreaScaleFactor;
        double radius = shape.Int("__col6") * scale;
        double edge = Math.Cos(shape.Int("__col23") * Math.PI / 360);
        var forward = GroundSlamWave.Direction(origin, aim);
        bool Current() => MonsterActionCurrent(player, id, demon, action);
        var instance = player.Instance;
        var hit = new HashSet<uint>();
        foreach (var (at, offsetX, offsetY) in alt ? BreachDemonFlameAltContacts : BreachDemonFlameContacts)
        {
            if (!await WaitMonsterActionTime(player, id, demon, action, started + seconds * at / 1.5)) return;
            double x = origin.X + (-offsetY * forward.X + offsetX * forward.Y) / WorldUnits.PerCell;
            double y = origin.Y + (-offsetY * forward.Y - offsetX * forward.X) / WorldUnits.PerCell;
            bool Covered((int X, int Y) point)
            {
                double dx = point.X - x, dy = point.Y - y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                return distance <= radius && dx * forward.X + dy * forward.Y >= distance * edge;
            }
            foreach (var target in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                if (ReferenceEquals(target.Instance, instance))
                    await ArenaHazards.Hit(target, id, demon, attack, Covered, Current, minionFactor: 1, actorSource: true, affectsMinions: true, contact: hit.Add);
        }
    }
}

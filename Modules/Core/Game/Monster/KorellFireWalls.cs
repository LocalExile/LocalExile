using GameServer.Core.Projectiles;

internal static class KorellFireWalls
{
    const int Korell = 7390, Cleave = 7956, Left = 9136, Right = 9137;
    internal const double Length = 82, TravelSeconds = .5;
    internal const int Steps = 10;
    static readonly double HalfAngle = Math.PI / 12;
    static readonly double Tangent = Math.Tan(HalfAngle);

    static readonly MonsterKitHooks.ComboEventBinding[] Events = [new("wall_right", Right), new("wall_left", Left)];

    internal static bool IsParent(int? variety, int effect) => variety == Korell && effect == Cleave;
    internal static IReadOnlyList<MonsterKitHooks.ComboEventBinding>? Bindings(MonsterCatalog.Variety variety, int parent) =>
        IsParent(variety.Row, parent) ? Events : null;

    internal static bool IsWall(int? variety, int effect) => variety == Korell && effect is Left or Right;

    internal static ProjectileVector Direction(double facing, int effect) =>
        new ProjectileVector(1, 0).Rotate(facing + (effect == Right ? HalfAngle : -HalfAngle));

    internal static double EnclosingRadius(double length) => length / Math.Cos(HalfAngle);

    internal static bool InFront((int X, int Y) origin, ProjectileVector direction, (int X, int Y) at,
        double near, double far)
    {
        var offset = new ProjectileVector(at.X - origin.X, at.Y - origin.Y);
        double along = offset.Dot(direction);
        return along >= near && along <= far && Math.Abs(offset.X * direction.Y - offset.Y * direction.X) <= along * Tangent;
    }
}

public static partial class Game
{
    internal static void StartKorellFireWall(Player player, uint id, SpawnedMonster m, MonsterAttack attack,
        ushort sequence, (int X, int Y) origin, ProjectileVector direction)
    {
        var area = player.Area;
        var struck = new HashSet<uint>();
        double length = KorellFireWalls.Length * m.Effects.AreaScaleFactor;
        double radius = KorellFireWalls.EnclosingRadius(length);
        double began = AreaTime(player);

        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area)
            && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);

        // shortcut: advance geometry row 103 in 50 ms bands until the client's exact sweep curve is measured.
        SendAfter(player, KorellFireWalls.TravelSeconds / KorellFireWalls.Steps, async () =>
        {
            for (int i = 1; i <= KorellFireWalls.Steps && Current(); i++)
            {
                double now = AreaTime(player);
                double when = began + i * KorellFireWalls.TravelSeconds / KorellFireWalls.Steps;
                if (when > now) await AreaDelay(player, when - now);
                if (!Current()) break;

                double near = (i - 1) * length / KorellFireWalls.Steps;
                double far = i * length / KorellFireWalls.Steps;
                bool Covers(object _, (int X, int Y) at) => KorellFireWalls.InFront(origin, direction, at, near, far);
                // The enclosing circle only culls targets; the moving band owns the actual wall contact.
                await MonsterDetachedAreaHit(player, id, m, attack, origin, radius, sequence,
                    Current, pathFrom: null, reaveFrom: null, hitOnce: struck, covers: Covers);
                if (Current())
                    foreach (var peer in AreaPlayers(player).Where(peer => !ReferenceEquals(peer, player)).ToArray())
                        await MonsterPeerAreaHit(peer, area, id, m, attack, origin, radius, sequence,
                            hitOnce: struck, covers: Covers);
            }
        });
    }
}

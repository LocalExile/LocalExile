using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

static partial class Sirus
{
    internal const int MapStormRow = 3285;
    const string MapStorm = "Metadata/Monsters/InvisibleFire/InvisibleFireOrionDeathZoneSupporter";
    const int MapStormRadius = 38, MapStormCoreRadius = 13;

    sealed class MapStormActor(SpawnedMonster monster, double now, double angle)
    {
        public readonly SpawnedMonster Monster = monster;
        public double NextMove = now + 3;
        public double Angle = angle;
    }

    sealed class MapStorms(Player player, byte level)
    {
        // The supporter actor grants different aura rows for players and minions.
        public readonly DamagePacket Outer = ArenaHazards.Dot(player, 6836, level, minion: false);
        public readonly DamagePacket Core = ArenaHazards.Dot(player, 6837, level, minion: false);
        public readonly DamagePacket MinionOuter = ArenaHazards.Dot(player, 10983, level, minion: true);
        public readonly DamagePacket MinionCore = ArenaHazards.Dot(player, 10984, level, minion: true);
        public readonly Dictionary<uint, MapStormActor> Actors = [];

        public DamagePacket DamageAt((int X, int Y) at, bool minion, double now)
        {
            bool outer = false;
            foreach (var storm in Actors.Values)
            {
                if (storm.Monster.Dead) continue;
                double distance = Distance(at, storm.Monster.Walk.Position(now));
                if (distance < MapStormCoreRadius)
                    return minion ? MinionOuter.Add(MinionCore) : Outer.Add(Core);
                outer |= distance < MapStormRadius;
            }
            return outer ? (minion ? MinionOuter : Outer) : DamagePacket.Empty;
        }
    }

    static readonly RuleTable<GameArea, MapStorms> MapStormAreas = new();

    internal static bool IsMapStorm(MonsterCatalog.Variety variety) => variety.Id == MapStorm;

    internal static void RegisterMapStorm(Player player, uint id, SpawnedMonster monster)
    {
        var area = MapStormAreas.GetValue(player.Area, _ => new(player, monster.Level));
        double angle = unchecked(id * 2654435761u) / (uint.MaxValue + 1d) * Math.Tau;
        area.Actors.TryAdd(id, new(monster, AreaTime(player), angle));
    }

    internal static Func<Player, double, Task>? MapStormWork(Player player)
    {
        if (MapModsOf(player)?.Get(global::Stat.MapContainsXSirusStorms) is not > 0) return null;
        var area = player.Area;
        // A module reload empties the table; the storms already in the area are picked up again here.
        if (!MapStormAreas.TryGetValue(area, out var storms) || storms.Actors.Count == 0)
            foreach (var (id, monster) in area.Monsters)
                if (monster.Variety is { } variety && IsMapStorm(variety))
                    RegisterMapStorm(player, id, monster);
        var exposure = new ArenaHazards.Exposure();
        return (p, _) => TickMapStorms(p, area, exposure);
    }

    static async Task TickMapStorms(Player player, GameArea area, ArenaHazards.Exposure exposure)
    {
        bool Current() => CurrentGameWork && ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;
        if (!Current() || !player.Connection.PlayerSent || player.Paused
            || !MapStormAreas.TryGetValue(area, out var storms) || storms.Actors.Count == 0) return;
        double now = AreaTime(player);
        if (IsMonsterRunner(player))
        {
            foreach (var (id, storm) in storms.Actors)
            {
                if (now < storm.NextMove || storm.Monster.Dead) continue;
                storm.NextMove = now + .75;
                await SendWorldRecord(player, id, [], null, atGate: () =>
                {
                    if (!Current() || storm.Monster.Dead) return null;
                    var at = storm.Monster.Walk.Position(now);
                    int x = at.X + (int)Math.Round(2 * Math.Cos(storm.Angle));
                    int y = at.Y + (int)Math.Round(2 * Math.Sin(storm.Angle));
                    if (!player.Layout.WalkableFor(x, y, 1))
                    {
                        storm.Angle += Math.PI / 2;
                        return null;
                    }
                    storm.Monster.Walk.Teleport(x, y, now);
                    return InstanceProtocol.Teleport(id, x, y, worldZ: InstanceProtocol.FollowTerrainZ);
                });
            }
        }

        if (now - exposure.Last < .25) return;
        await ArenaHazards.Ground(player, exposure, now, (at, minion) => storms.DamageAt(at, minion, now), Current);
    }
}

public static partial class Game
{
    /// <summary>Valdo's unkillable hazards are excluded from its monster-clear requirement.</summary>
    public static bool IsValdoMapHazard(int? varietyRow) =>
        IsValdoRuinGhost(varietyRow) || varietyRow == Sirus.MapStormRow;
}

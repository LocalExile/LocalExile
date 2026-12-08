using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

public static class EshSpiderMines
{
    public const int Dash = 12794;
    public const int Place = 9908;
    public const int Boom = 9740;
    public const int Hit = 7668;
    public const double ActionSeconds = 2.6;
    public const double DashFraction = .48;
    public const double HitDelay = .401;

    internal sealed record Mine(uint Id, (int X, int Y) Position)
    {
        public bool Booming { get; private set; }

        public bool TryBeginBoom((int X, int Y) origin, double searchRadius)
        {
            if (Booming || Dist(origin, Position) > searchRadius) return false;
            return Booming = true;
        }
    }

    public static int SpawnCount => Math.Clamp(ClientTables.TableOrNull("SpawnObject")?.Row(133)?.Int("__col3") ?? 3, 1, 16);
    public static double SearchRadius => ClientTables.TableOrNull("ExecuteGEAL")?.Row(153)?.Int("__col5") ?? 150;
}

public static partial class MonsterSkills
{
    static async Task PlayEshSpiderMines(Player player, uint id, SpawnedMonster esh, int action, double start,
        double seconds, ushort sequence)
    {
        if (esh.Kit.FirstOrDefault(e => e.Effect == EshSpiderMines.Hit) is not { } entry) return;
        var instance = player.Instance;
        bool Current() => MonsterActionCurrent(player, id, esh, action);
        var mines = new List<EshSpiderMines.Mine>();
        try
        {
            int count = EshSpiderMines.SpawnCount;
            for (int i = 0; i < count; i++)
            {
                double at = start + seconds * EshSpiderMines.DashFraction * (i + 1) / (count + 1);
                if (!await WaitMonsterActionTime(player, id, esh, action, at)) return;
                var spot = esh.Walk.Position(at);
                if (mines.Any(m => m.Position == spot)) continue;
                uint mine = player.TakeObjectId();
                mines.Add(new(mine, spot));
                var obj = new EshSpiderMineObject(spot.X, spot.Y);
                await SendWorldCreate(player, mine,
                    () => InstanceEntities.CreateObject(mine, InstanceEntities.ObjectTypeHash(EshSpiderMineObject.TypePath), obj.Blob()),
                    null, still: Current, wake: true, awaitBirth: false);
            }

            double boomAt = start + seconds * .72;
            if (!await WaitMonsterActionTime(player, id, esh, action, boomAt)) return;
            var from = esh.Walk.Position(boomAt);
            double searchRadius = EshSpiderMines.SearchRadius;
            foreach (var mine in mines)
                mine.TryBeginBoom(from, searchRadius);
            if (!mines.Any(m => m.Booming)) return;
            if (!await WaitMonsterActionTime(player, id, esh, action, boomAt + EshSpiderMines.HitDelay)) return;
            var (min, max) = Monsters.BaseDamage(esh.Variety!, esh.Level) ?? (1, 1);
            var native = GolemData.Skill(SkillsFor(player), EshSpiderMines.Hit, esh.Level);
            var hit = entry.Attack with
            {
                Damage = DamagePacket.Of(DamageType.Lightning, min, max).Scale(native.Multiplier),
                AreaHitsAllPlayers = true,
                Spell = true,
            };
            double radius = (BossKits.AreaRadius(SkillsFor(player), EshSpiderMines.Hit, esh.Level) ?? 13)
                * esh.Effects.AreaScaleFactor;
            foreach (var mine in mines.Where(m => m.Booming))
            {
                if (!Current()) return;
                await MonsterAreaHit(player, id, esh, hit, action, mine.Position, radius, sequence);
                await SendWorldRemoval(player, mine.Id, null);
            }
            mines.RemoveAll(m => m.Booming);
        }
        finally
        {
            var viewer = instance?.PlayersExcept(player.Id).Prepend(player)
                .FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea);
            if (viewer is not null)
                foreach (var mine in mines)
                    await SendWorldRemoval(viewer, mine.Id, null);
        }
    }
}

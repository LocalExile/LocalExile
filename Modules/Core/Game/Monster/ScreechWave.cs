using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static async Task ScreechWave(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (ClientTables.TableOrNull("GeometryAttack")?.Row(398) is not { } row) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        double length = row.Int("__col6") * monster.Effects.AreaScaleFactor;
        double speed = row.Int("__col3") / (double)WorldUnits.PerCell;
        if (direction == default || length <= 0 || speed <= 0) return;
        double edge = Math.Cos(row.Int("__col23") * Math.PI / 360);
        var clip = monster.Variety is { } v && SkillCatalog.EffectAnimationName(attack.Effect!.Value) is { } anim
            ? SkillsFor(player).MonsterContact(v.Id, anim, sequence) : null;
        double release = startsAt + duration * (clip?.ContactFraction ?? .6);
        monster.BusyUntil = Math.Max(monster.BusyUntil, release + length / speed + player.LockstepActionTail);
        double previous = -1;
        for (double t = 0; previous < length; t += .1)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, release + t)) return;
            double front = Math.Min(length, t * speed);
            bool Inside((int X, int Y) p)
            {
                double x = p.X - origin.X, y = p.Y - origin.Y;
                double distance = double.Hypot(x, y);
                return distance > previous && distance <= front && x * direction.X + y * direction.Y >= distance * edge;
            }
            foreach (var peer in player.Instance.Presence.PlayersExcept(player.Id).Prepend(player))
                if (ReferenceEquals(peer.Area, player.Area))
                    await ArenaHazards.Hit(peer, id, monster, attack, Inside, () => MonsterActionCurrent(player, id, monster, action));
            previous = front;
        }
    }
}

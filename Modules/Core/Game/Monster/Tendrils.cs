using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static async Task Tendrils(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (monster.Variety is not { Row: 4557 } variety) return;
        var forward = GroundSlamWave.Direction(origin, aim);
        if (forward == default) return;
        var clip = SkillsFor(player).MonsterContact(variety.Id, "LightningTouch", sequence);
        var instance = player.Instance;
        double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
        bool Inside((int X, int Y) target)
        {
            double x = target.X - origin.X, y = target.Y - origin.Y;
            return x * forward.X + y * forward.Y > 0 && x * x + y * y <= radius * radius;
        }

        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);
        // Use a complete contact sequence when available, otherwise space the pulses across the cast.
        bool completeClip = clip?.ContactFractionAt(attack.Hits - 1) is not null;
        for (int pulse = 0; pulse < attack.Hits; pulse++)
        {
            double fallback = (pulse + 1d) / (attack.Hits + 1d);
            double fraction = (completeClip ? clip?.ContactFractionAt(pulse) : null) ?? fallback;
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            await Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .Where(peer => ReferenceEquals(peer.Instance, instance))
                .Select(peer => ArenaHazards.Hit(peer, id, monster, attack, Inside, Current)));
        }
    }
}

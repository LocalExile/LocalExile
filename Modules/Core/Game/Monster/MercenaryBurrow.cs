using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryBurrow = 6095;

    static async Task RunMercenaryBurrow(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds, (int X, int Y) from, (int X, int Y) landing)
    {
        var clip = StanceClipOf(player, monster, attack, sequence);
        double dive = clip?.ContactFractionAt(0) ?? clip?.ContactFraction ?? .5;
        double emerge = clip?.ContactFractionAt(1) ?? 1;
        double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
        if (!await WaitMonsterActionTime(player, id, monster, action, startedAt + seconds * dive)) return;
        await MonsterAreaHit(player, id, monster, attack, action, from, radius, sequence);

        if (!await WaitMonsterActionTime(player, id, monster, action, startedAt + seconds * emerge)) return;
        if (landing != from && !await SendMonsterAction(player, id, monster, action, () =>
        {
            monster.Walk.Teleport(landing.X, landing.Y, AreaTime(player));
            return InstanceProtocol.Teleport(id, landing.X, landing.Y);
        })) return;
        await MonsterAreaHit(player, id, monster, attack, action, landing, radius, sequence);
    }
}

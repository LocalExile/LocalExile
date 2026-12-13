using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int SiloEnrageEffect = 6203;
    const int SiloEnragedMelee = 485;
    internal static bool SiloStanceAllows(Player player, uint id, SpawnedMonster boss, int? effect)
    {
        if (boss.Variety?.Row != 6688 || player.Layout.Id != "MapWorldsSilo"
            || effect is not (SiloEnrageEffect or SiloEnragedMelee)) return true;
        bool enraged = player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) && origin.Object.ActorStance == 1;
        return effect == SiloEnragedMelee ? enraged : !enraged && (long)boss.Life * 2 <= boss.MaxLife;
    }

    internal static byte[]? ApplySiloEnrage(Player player, uint id, SpawnedMonster boss)
    {
        if (!player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin)
            || !SiloStanceAllows(player, id, boss, SiloEnrageEffect)) return null;
        player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = 1 } };
        boss.SetTemporaryStats("silo_vilenta_enrage", VilentaEncounter.EnrageStats);
        boss.RebuildStats();
        player.Area.Buffs.Set(id, new(VilentaEncounter.EnrageBuff, id));
        return InstanceProtocol.SetStance(id, 1, InstanceProtocol.WorldOrderKey(id), 0xa001);
    }
}

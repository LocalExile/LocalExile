using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.CosmeticsAndPets;

// Rare and unique finishers (and other worn cosmetics with an on-kill corpse effect): when the wearer kills a monster
// whose rarity the cosmetic's kill condition names, emit S→C 0x0230 (MicrotransactionOnKillEffect, 0x1421cc8e0 →
// 0x1415e18c0) carrying the MicrotransactionOnKillEffects HASH32 and the dead monster's object id so the client plays
// the native ObjectEffect1/ObjectEffect2, OnKillBeam, EffectPacks and corpse scripts directly.
public static class CosmeticFinishers
{
    internal static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (!CurrentGameWork || MtxEffects is null || player.Closed || player.LeavingArea || kill.Monster.ObjectId == 0) return;
        Dictionary<uint, int>? stats = null;
        foreach (var worn in WornCosmetics(player))
        {
            if (worn.Slot == 49 || MtxEffects.Of(worn.MtxTypeHash)?.Finishers is not { } finishers) continue;
            foreach (var finisher in finishers)
            {
                if (finisher.Hash32 == 0 || !finisher.Fires(kill.Monster.Rarity, Random.Shared.Next(100))) continue;
                if (finisher.Stat != 0)
                {
                    stats ??= CosmeticStats(player).GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
                    if (stats.GetValueOrDefault(finisher.Stat) == 0) continue;
                }
                await SendWorldRecord(player, player.Id,
                    InstanceProtocol.MicrotransactionOnKillEffect(player.Id, finisher.Hash32, kill.Monster.ObjectId,
                        InstanceProtocol.WorldOrderKey(player.Id), 0x9004),
                    $"0x0230 finisher 0x{finisher.Hash32:x8} on 0x{kill.Monster.ObjectId:x}");
            }
        }
    }
}

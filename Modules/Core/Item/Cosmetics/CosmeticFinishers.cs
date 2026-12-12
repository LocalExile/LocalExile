using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.CosmeticsAndPets;

// Rare and unique finishers (and other worn cosmetics with an on-kill corpse effect): when the wearer kills a monster
// whose rarity the cosmetic's kill condition names, emit S→C 0x0230 (MicrotransactionOnKillEffect, 0x1421cc8e0 →
// 0x1415e18c0) carrying the MicrotransactionOnKillEffects HASH32 and the dead monster's object id so the client plays
// the native ObjectEffect1/ObjectEffect2, OnKillBeam, EffectPacks and corpse scripts directly. The packs drag, eat or
// burn the body down on the client, which otherwise drew the corpse lying there again once they ended. A finisher is
// cosmetic, so the corpse stays a corpse for every skill and party member: when the effect is done with it
// (CosmeticEffects.CorpseSecondsOf) the body only gets the ritual_corpse_sink buff (BuffVisuals corpse_fadeout.epk, a
// fade-out material pass, and hide_buff_visuals), which keeps it faded on the client while the object stays.
public static class CosmeticFinishers
{
    internal static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (!CurrentGameWork || MtxEffects is null || player.Closed || player.LeavingArea || kill.Monster.ObjectId == 0) return;
        Dictionary<uint, int>? stats = null;
        double corpseSeconds = 0;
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
                corpseSeconds = Math.Max(corpseSeconds, finisher.CorpseSeconds);
            }
        }
        if (corpseSeconds > 0)
        {
            uint id = kill.Monster.ObjectId;
            SendAfter(player, corpseSeconds, () => FadeFinishedCorpse(player, id));
        }
    }

    const string CorpseFadeBuff = "ritual_corpse_sink";
    static ushort? _corpseFadeRow;

    static ushort? CorpseFadeRow()
    {
        if (_corpseFadeRow is { } known) return known;
        if (!ClientTables.Has("BuffDefinitions")) return null;
        foreach (var row in ClientTables.Table("BuffDefinitions"))
            if (row.Text("Id") == CorpseFadeBuff) return _corpseFadeRow = (ushort)row.Index;
        return null;
    }

    // Only the client's picture of the body changes: the corpse keeps its place in the area's monsters, unconsumed.
    static async Task FadeFinishedCorpse(Player player, uint id)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || CorpseFadeRow() is not ushort row) return;
        ushort instance;
        using (ProjectileMutation(player, advance: false))
        {
            if (!player.Area.Monsters.TryGetValue(id, out var m) || !m.Dead || m.CorpseConsumed) return;
            instance = player.NextBuff++;
        }
        await SendWorldRecord(player, id, InstanceEntities.AddBuff(id, instance, row),
            $"0x01c1 corpse 0x{id:x} faded after a finisher ({CorpseFadeBuff})");
    }
}

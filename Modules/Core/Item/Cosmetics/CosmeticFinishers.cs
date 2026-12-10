using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.CosmeticsAndPets;

// Rare and unique finishers (and the other worn cosmetics with an on-kill corpse effect): when the wearer kills a monster
// whose rarity the cosmetic's kill condition names, its art plays where the monster died (CosmeticEffects.OnKill).
// The server draws it as an effect object per .ao, started on its default clip and removed after FinisherSeconds;
// the official client plays the effect itself from a message not yet traced, which also adds the effect packs and
// corpse scripts this leaves out.
public static class CosmeticFinishers
{
    /// <summary>How long a finisher's art stays before it is removed (no clip lengths are read; the longest
    /// finishers, the dragon and the falling statue, finish well inside it).</summary>
    const double FinisherSeconds = 8;

    internal static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (MtxEffects is null || player.Closed || player.LeavingArea) return;
        Dictionary<uint, int>? stats = null;
        foreach (var worn in WornCosmetics(player))
        {
            if (MtxEffects.Of(worn.MtxTypeHash)?.Finisher is not { } finisher
                || !finisher.Fires(kill.Monster.Rarity, Random.Shared.Next(100))) continue;
            if (finisher.Stat != 0)
            {
                stats ??= CosmeticStats(player).GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
                if (stats.GetValueOrDefault(finisher.Stat) == 0) continue;
            }
            foreach (string art in finisher.Arts) await PlayArt(player, kill.Monster.X, kill.Monster.Y, art);
        }
    }

    static async Task PlayArt(Player player, int x, int y, string art)
    {
        uint id = player.TakeObjectId();
        // Animated bit 3 with animation 0 starts the .ao's default clip, or its only one when it names none.
        var blob = new EffectObject(x, y, art) { Flags0 = EffectObject.FixedRotation, AnimatedFlags = 8 }.Blob();
        if (!await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            $"0x02bb finisher {art} at ({x}, {y})")) return;
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        SendAfter(player, FinisherSeconds, async () =>
        {
            if (!player.Closed && !player.LeavingArea) await SendWorldRemoval(player, id, null);
        });
    }
}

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
        if (!CurrentGameWork || MtxEffects is null || player.Closed || player.LeavingArea) return;
        Dictionary<uint, int>? stats = null;
        foreach (var worn in WornCosmetics(player))
        {
            if (worn.Slot == 49 || MtxEffects.Of(worn.MtxTypeHash)?.Finisher is not { } finisher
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
        var area = player.Area;
        var instance = player.Instance;
        int epoch = player.ProjectileEpoch;
        uint id = player.TakeObjectId();
        // Animated bit 3 with animation 0 starts the .ao's default clip, or its only one when it names none.
        var blob = new EffectObject(x, y, art) { Flags0 = EffectObject.FixedRotation, AnimatedFlags = 8 }.Blob();
        if (!await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                $"0x02bb finisher {art} at ({x}, {y})", wake: true, awaitBirth: false)) return;
        RemoveSharedEffectAfter(player, area, instance, epoch, id, FinisherSeconds);
    }

    // Removes a shared area effect after its lifetime without leaking into a different area or leaving stale creates
    // in area.Objects if the killer disconnects or transitions while co-op peers remain or someone re-enters later
    // (mirrors KillExplosions.RemoveSharedEffectAfter).
    static void RemoveSharedEffectAfter(Player player, GameArea area, InstanceState? instance, int epoch, uint id,
        double seconds) =>
        SendAfter(player, seconds, async () =>
        {
            if (!CurrentGameWork) return;
            try
            {
                if (!player.Closed && !player.LeavingArea && !player.Connection.WorldOutput.Closed
                    && player.ProjectileEpoch == epoch && ReferenceEquals(player.Area, area))
                {
                    try
                    {
                        await SendWorldRemoval(player, id, null);
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
                }
                if (instance is not null)
                {
                    Player? peer = null;
                    foreach (var candidate in instance.PlayersExcept(player.Id))
                    {
                        if (candidate.Closed || candidate.LeavingArea || candidate.Connection.WorldOutput.Closed
                            || !ReferenceEquals(candidate.Instance, instance) || !ReferenceEquals(candidate.Area, area))
                            continue;
                        peer = candidate;
                        if (candidate.Area.Owned && candidate.Connection.WorldOutput.Started) break;
                    }
                    if (peer is not null)
                    {
                        try
                        {
                            await SendWorldRemoval(peer, id, null);
                            return;
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
                    }
                }
                if (area.Owned) area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
            }
            finally
            {
                area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
            }
        });
}

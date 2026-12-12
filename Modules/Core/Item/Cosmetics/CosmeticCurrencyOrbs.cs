using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.CosmeticsAndPets;

// The Currency Orb Charge Effect offers a tier (an orb) only for a currency the account has used: the Cosmetics tab tests
// the bit its TieredMicrotransactionsVisuals row names (__col4: Transmutation 42 … Annulment 56; tier 1 always, 66 none)
// in the Player component's 9 raw bytes at +0x1e8 (0x140cdbf20: byte n >> 3, mask 1 << (n & 7)). The creation blob
// sends them zero, which locked every orb but the first. The server keeps no record of currency use, so on entering an
// area the player gets every orb's bit, through 0x2bc to the Player component with only flag bit 9 (0x200): the update
// reader 0x141e85520 reads that as the 9 bytes alone.
public static class CosmeticCurrencyOrbs
{
    const ushort PlayerUsedCurrencyFlag = 0x200;
    static byte[]? _usedCurrencyBits;

    internal static Task Send(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        var bits = _usedCurrencyBits ??= CosmeticEffects.CurrencyUseBits();
        return SendWorldRecord(player, player.Id, PlayerUsedCurrencyUpdate(player.Id, bits),
            "0x02bc player used currencies (every Currency Orb Charge Effect tier)");
    }

    /// <summary>0x2bc to the Player component: flag bit 9 and the 9 bytes for +0x1e8.</summary>
    public static byte[] PlayerUsedCurrencyUpdate(uint playerId, byte[] bits) =>
        bits.Length != 9 ? throw new ArgumentException("the Player component's +0x1e8 is 9 bytes", nameof(bits))
            : InstanceEntities.ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex,
                new BlobWriter().U16(PlayerUsedCurrencyFlag).Bytes(bits).ToArray());
}

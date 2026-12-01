using System.Buffers.Binary;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Expedition artifact wire messages: S→C <c>0x028a</c> (all 16 faction artifact balances displayed in the Expedition
/// Locker and Expedition vendor sidebars) and S→C <c>0x028b</c> (the native <c>ExpeditionCurrencyAutoLoot</c> world
/// pickup popup and sound when artifacts are collected from Expedition chests or monsters).
/// </summary>
public static class InstanceExpedition
{
    /// <summary>S→C <c>0x028a</c> (class <c>0x1435e7500</c>, read <c>0x1421b6ac0</c>, dispatcher case <c>0xd5</c> at
    /// <c>0x14215a822</c>): 32 raw bytes copied directly into <c>InGameState+0xdaa8</c> (<c>uint16[16]</c>, little-endian,
    /// indexed by <c>factionRow * 4 + (tier - 1)</c>), then signals <c>InGameState+0x56f8</c>.</summary>
    public const ushort CurrencyBalancesId = 0x028a;

    /// <summary>S→C <c>0x028b</c> (class <c>0x1435e67c8</c>, read <c>0x1421b6cb0</c>, dispatcher case <c>0xd6</c> at
    /// <c>0x14215a853</c>): <c>u16 BE count</c>, <c>count</c> × 4-byte raw entries (<c>u8 currencyRow</c> into
    /// <c>ExpeditionCurrency.dat</c>, <c>u8 0</c>, <c>u16 LE amount</c>), then <c>i32 BE gridX, i32 BE gridY</c>.
    /// Signals <c>InGameState+0x5778</c> (<c>0x140cbb100</c>), spawning the floating <c>ExpeditionCurrencyAutoLoot</c>
    /// widget and playing each currency's <c>LootSound</c>.</summary>
    public const ushort CurrencyAutoLootId = 0x028b;

    /// <summary>4 factions × 4 tiers = 16 Expedition artifact slots in <c>0x028a</c>.</summary>
    public const int CurrencySlotCount = 16;

    /// <summary>One currency entry in S→C <c>0x028b</c>: the 0-based <c>ExpeditionCurrency.dat</c> row index (0..15)
    /// and the collected amount.</summary>
    public readonly record struct AutoLootEntry(byte CurrencyRow, ushort Amount);

    /// <summary>S→C <c>0x028a</c> (34 bytes): <c>u16 BE 0x028a</c> followed by 16 little-endian <c>u16</c> balances
    /// ordered by <c>factionRow * 4 + (tier - 1)</c>.</summary>
    public static byte[] CurrencyBalances(ReadOnlySpan<ushort> balances)
    {
        if (balances.Length != CurrencySlotCount)
            throw new ArgumentException($"Expedition currency balance snapshot requires {CurrencySlotCount} slots, got {balances.Length}.", nameof(balances));
        var packet = new byte[2 + CurrencySlotCount * 2];
        BinaryPrimitives.WriteUInt16BigEndian(packet, CurrencyBalancesId);
        for (int i = 0; i < CurrencySlotCount; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2 + i * 2), balances[i]);
        return packet;
    }

    /// <summary>S→C <c>0x028b</c> (<c>12 + 4 * entries.Count</c> bytes): triggers PoE's native floating Expedition
    /// artifact collection popup and loot sound at grid cell (<paramref name="gridX"/>, <paramref name="gridY"/>).</summary>
    public static byte[] CurrencyAutoLoot(IReadOnlyList<AutoLootEntry> entries, int gridX, int gridY)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(entries), "Too many Expedition auto-loot entries for one packet.");
        var packet = new byte[12 + entries.Count * 4];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), CurrencyAutoLootId);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), (ushort)entries.Count);
        int offset = 4;
        for (int i = 0; i < entries.Count; i++)
        {
            packet[offset] = entries[i].CurrencyRow;
            packet[offset + 1] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(offset + 2, 2), entries[i].Amount);
            offset += 4;
        }
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(offset, 4), gridX);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(offset + 4, 4), gridY);
        return packet;
    }
}

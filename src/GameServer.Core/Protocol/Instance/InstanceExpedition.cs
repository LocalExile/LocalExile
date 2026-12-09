using System.Buffers.Binary;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Expedition instance wire messages (3.29.3c/d binary-verified):
/// Logbook activation (C→S <c>0x00d9</c>), Rog crafting offers &amp; decisions (S→C <c>0x0172</c>, C→S <c>0x00da</c>),
/// vendor refresh &amp; discount map (C→S <c>0x0171</c>, S→C <c>0x0173</c>), Tujen haggling (S→C <c>0x0176</c>,
/// C→S <c>0x0177</c>, S→C <c>0x0178</c>), and artifact balances / auto-loot popups (S→C <c>0x028a</c>, <c>0x028b</c>).
/// </summary>
public static class InstanceExpedition
{
    /// <summary>C→S <c>0x00d9</c> (3 bytes; class <c>0x14346cd80</c>, writer <c>0x140e27920</c>, sender <c>0x140486800</c>):
    /// activate the selected <c>ExpeditionSaga.Areas[areaIndex]</c> location on the Logbook in Dannig's Map UI.</summary>
    public const ushort ActivateLogbookId = 0x00d9;
    public const int ActivateLogbookLength = 3;

    /// <summary>C→S <c>0x00da</c> (3 bytes; class <c>0x1435ca2e0</c>, writer <c>0x141fa47f0</c>):
    /// Rog crafting deal decision (<c>(action &lt;&lt; 1) | flag</c>; action 0=Take, 1=Upgrade, 2=Skip).</summary>
    public const ushort RogDealDecisionId = 0x00da;
    public const int RogDealDecisionLength = 3;

    /// <summary>C→S <c>0x0171</c> (2 bytes; class <c>0x1431768d8</c>, writer <c>0x140911160</c>, sender <c>0x140756560</c>):
    /// Expedition vendor stock refresh / reroll button.</summary>
    public const ushort VendorRefreshId = 0x0171;
    public const int VendorRefreshLength = 2;

    /// <summary>S→C <c>0x0172</c> (10 bytes; vtable <c>0x1435e79c0</c>, reader <c>0x1421b6630</c>, dispatcher case <c>0x6f</c>):
    /// present a Rog crafting offer for the item in inventory row 42 (<c>ExpeditionDeal1</c>).</summary>
    public const ushort RogDealOfferId = 0x0172;
    public const int RogDealOfferLength = 10;

    /// <summary>S→C <c>0x0173</c> (<c>3 + 8 * count</c> bytes; vtable <c>0x1435e6ec0</c>, reader <c>0x1421b67c0</c>, dispatcher case <c>0x70</c>):
    /// Expedition vendor item value/discount map (<c>{u32 LE itemId, u8 value, u8[3] pad}</c>).</summary>
    public const ushort VendorDiscountMapId = 0x0173;

    /// <summary>S→C <c>0x0176</c> (11 bytes; vtable <c>0x1435e75a0</c>, reader <c>0x1421b6220</c>, dispatcher case <c>0x73</c>):
    /// sync all 16 Tujen haggle patience/mood 4-bit nibbles (<c>u64 LE bitmask, u8 pad</c>).</summary>
    public const ushort TujenMoodBitmaskId = 0x0176;
    public const int TujenMoodBitmaskLength = 11;

    /// <summary>C→S <c>0x0177</c> (11 bytes; class <c>0x1435ca300</c>, writer <c>0x141fa4610</c>, sender <c>0x14074cd10</c>):
    /// submit a Tujen haggle offer (<c>u32 BE itemId, u8 (quantity &lt;&lt; 1) | confirm, u32 BE offerAmount</c>).</summary>
    public const ushort HaggleOfferId = 0x0177;
    public const int HaggleOfferLength = 11;

    /// <summary>S→C <c>0x0178</c> (8 bytes, or 12 bytes when <c>status == 2</c>; vtable <c>0x1435e7880</c>, reader <c>0x1421b6390</c>,
    /// dispatcher case <c>0x74</c>): Tujen haggle outcome / counter-offer.</summary>
    public const ushort TujenHaggleOutcomeId = 0x0178;
    public const int TujenHaggleOutcomeLength = 8;
    public const int TujenHaggleOutcomeCounterLength = 12;

    /// <summary>Rog <c>0x00da</c> deal decision actions.</summary>
    public const byte RogActionTake = 0, RogActionUpgrade = 1, RogActionSkip = 2;

    /// <summary>Rog <c>0x0172</c> offer flag bits.</summary>
    public const byte RogFlagFinalCraft = 0x01, RogFlagNewOffer = 0x02, RogFlagFreshOfferAlt = 0x04, RogFlagCanSkip = 0x08;

    /// <summary>Tujen <c>0x0178</c> haggle outcome statuses.</summary>
    public const byte TujenHaggleAccepted = 0, TujenHaggleRetry = 1, TujenHaggleCounter = 2, TujenHaggleRefused = 3;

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

    /// <summary>Parses C→S <c>0x00d9</c> (3 bytes): 0-based <paramref name="areaIndex"/> into <c>ExpeditionSaga.Areas</c>.</summary>
    public static bool TryReadActivateLogbook(byte[] packet, out byte areaIndex)
    {
        if (packet is null || packet.Length != ActivateLogbookLength
            || BinaryPrimitives.ReadUInt16BigEndian(packet) != ActivateLogbookId)
        {
            areaIndex = 0;
            return false;
        }
        areaIndex = packet[2];
        return true;
    }

    /// <summary>Parses C→S <c>0x0177</c> (11 bytes): Tujen haggle offer (<c>u32 BE itemId</c>,
    /// <c>u8 (quantity &lt;&lt; 1) | confirm</c>, <c>u32 BE offerAmount</c>).</summary>
    public static bool TryReadHaggleOffer(byte[] packet, out uint itemId, out bool confirm, out byte quantity, out uint offerAmount)
    {
        if (packet is null || packet.Length != HaggleOfferLength
            || BinaryPrimitives.ReadUInt16BigEndian(packet) != HaggleOfferId)
        {
            itemId = 0;
            confirm = false;
            quantity = 0;
            offerAmount = 0;
            return false;
        }
        itemId = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(2, 4));
        byte flags = packet[6];
        confirm = (flags & 0x01) != 0;
        quantity = (byte)(flags >> 1);
        offerAmount = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(7, 4));
        return true;
    }

    /// <summary>Parses C→S <c>0x00da</c> (3 bytes): Rog crafting deal decision (<c>u8 (action &lt;&lt; 1) | flag</c>;
    /// action 0 = Take, 1 = Upgrade, 2 = Skip).</summary>
    public static bool TryReadRogDealDecision(byte[] packet, out byte action, out bool flag)
    {
        if (packet is null || packet.Length != RogDealDecisionLength
            || BinaryPrimitives.ReadUInt16BigEndian(packet) != RogDealDecisionId)
        {
            action = 0;
            flag = false;
            return false;
        }
        byte encoded = packet[2];
        flag = (encoded & 0x01) != 0;
        action = (byte)(encoded >> 1);
        return true;
    }

    /// <summary>S→C <c>0x0176</c> (11 bytes): syncs Tujen's 16 × 4-bit haggle mood/patience nibbles (<c>u64 LE</c>)
    /// followed by <paramref name="pad"/>.</summary>
    public static byte[] TujenMoodBitmask(ulong bitmask, byte pad = 0)
    {
        var packet = new byte[TujenMoodBitmaskLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), TujenMoodBitmaskId);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(2, 8), bitmask);
        packet[10] = pad;
        return packet;
    }

    /// <summary>S→C <c>0x0178</c> (8 bytes, or 12 bytes when <paramref name="status"/> is <c>2</c> counter-offer):
    /// reports the outcome of a Tujen haggle offer and updates the slot's mood nibble.</summary>
    public static byte[] TujenHaggleOutcome(byte status, ushort bitShift, byte newNibble, byte slotX, byte slotY, uint? counterPrice = null)
    {
        bool hasCounter = status == TujenHaggleCounter;
        var packet = new byte[hasCounter ? TujenHaggleOutcomeCounterLength : TujenHaggleOutcomeLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), TujenHaggleOutcomeId);
        packet[2] = status;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(3, 2), bitShift);
        packet[5] = newNibble;
        packet[6] = slotX;
        packet[7] = slotY;
        if (hasCounter)
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8, 4), counterPrice ?? 0u);
        return packet;
    }

    /// <summary>S→C <c>0x0172</c> (10 bytes): presents a Rog crafting offer (<c>u32 BE currencyHash</c>,
    /// <c>u16 BE cost</c>, <c>u8 dealRow</c>, <c>u8 flags</c>).</summary>
    public static byte[] RogDealOffer(uint currencyHash, ushort cost, byte dealRow, byte flags)
    {
        var packet = new byte[RogDealOfferLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), RogDealOfferId);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(2, 4), currencyHash);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6, 2), cost);
        packet[8] = dealRow;
        packet[9] = flags;
        return packet;
    }

    /// <summary>S→C <c>0x0173</c> (<c>3 + 8 * entries.Count</c> bytes): Expedition vendor item discount/value map
    /// (<c>u8 count</c>, then <c>count × {u32 LE itemId, u8 value, u8[3] 0}</c>).</summary>
    public static byte[] VendorDiscountMap(IReadOnlyList<(uint ItemId, byte Value)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(entries), "Too many Expedition vendor discount entries for one packet.");
        var packet = new byte[3 + entries.Count * 8];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), VendorDiscountMapId);
        packet[2] = (byte)entries.Count;
        int offset = 3;
        for (int i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(offset, 4), entries[i].ItemId);
            packet[offset + 4] = entries[i].Value;
            offset += 8;
        }
        return packet;
    }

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

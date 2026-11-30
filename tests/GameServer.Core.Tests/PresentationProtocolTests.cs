using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Tests;

public class PresentationProtocolTests
{
    [Fact]
    public void FadeMove_encodes_31_bytes_by_default_and_32_bytes_with_clearStyle()
    {
        byte[] plain = InstanceProtocol.FadeMove(0x11223344, 120, 240, 0.25f);
        Assert.Equal(31, plain.Length);
        Assert.Equal(InstanceProtocol.FadeMoveId, BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(0, 2)));
        Assert.Equal(0x11223344u, BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(2, 4)));
        Assert.Equal(120, BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(6, 4)));
        Assert.Equal(240, BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(10, 4)));
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleBigEndian(plain.AsSpan(14, 4)));
        Assert.Equal(0x01, plain[30]);

        byte[] styled = InstanceProtocol.FadeMove(0x11223344, 120, 240, 0.25f, fade: true, altClear: true, clearStyle: 2);
        Assert.Equal(32, styled.Length);
        Assert.Equal(0x07, styled[30]);
        Assert.Equal(0x02, styled[31]);
    }

    [Fact]
    public void ItemUsed_and_CurrencyUseEffect_match_verified_3293d_layouts()
    {
        byte[] used = InstanceItems.ItemUsed(0xAABBCCDD, 1, 42, result: 0, soundEffectId: "IdentifyAll");
        var r = new LoginReader(used);
        Assert.Equal(InstanceItems.ItemUsedId, r.U16());
        Assert.Equal(0xAABBCCDDu, r.U32());
        Assert.Equal(1u, r.U32());
        Assert.Equal(42u, r.U32());
        Assert.Equal("IdentifyAll", r.WStr());
        Assert.Equal(0u, r.U32());
        Assert.False(r.Short);
        Assert.Equal(2 + 4 + 4 + 4 + 2 + "IdentifyAll".Length + 4, used.Length);

        byte[] fx = InstanceItems.CurrencyUseEffect(2, 3, 4, 6, 0x12345678, 1);
        Assert.Equal(34, fx.Length);
        Assert.Equal(InstanceItems.CurrencyUseEffectId, BinaryPrimitives.ReadUInt16BigEndian(fx.AsSpan(0, 2)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(2, 4)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(6, 4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(10, 4)));
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(14, 4)));
        Assert.Equal(0x12345678u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(18, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(22, 4)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(26, 4)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(fx.AsSpan(30, 4)));
    }

    [Fact]
    public void Presentation_builders_match_verified_3293d_wire_formats()
    {
        byte[] runesmith = InstanceVillage.RunesmithCraftCue();
        Assert.Equal(6, runesmith.Length);
        Assert.Equal(InstanceVillage.RunesmithCraftCueId, BinaryPrimitives.ReadUInt16BigEndian(runesmith.AsSpan(0, 2)));
        Assert.Equal(0x2bu, BinaryPrimitives.ReadUInt32LittleEndian(runesmith.AsSpan(2, 4)));

        byte[] divTurnIn = InstanceDivination.TurnInEffect(0x55667788);
        Assert.Equal(6, divTurnIn.Length);
        Assert.Equal(InstanceDivination.TurnInEffectId, BinaryPrimitives.ReadUInt16BigEndian(divTurnIn.AsSpan(0, 2)));
        Assert.Equal(0x55667788u, BinaryPrimitives.ReadUInt32BigEndian(divTurnIn.AsSpan(2, 4)));

        byte[] vendorState = InstanceNpcs.VendorDialogueState(true);
        Assert.Equal([0x02, 0xaf, 0x01], vendorState);

        byte[] ritual = InstanceRulesets.RitualHudStatus(2500, 1, 3, 2);
        Assert.Equal(10, ritual.Length);
        Assert.Equal(InstanceRulesets.RitualHudStatusId, BinaryPrimitives.ReadUInt16BigEndian(ritual.AsSpan(0, 2)));
        Assert.Equal(2500u, BinaryPrimitives.ReadUInt32BigEndian(ritual.AsSpan(2, 4)));
        Assert.Equal((1, 0, 3, 2), (ritual[6], ritual[7], ritual[8], ritual[9]));

        byte[] conv = InstanceNpcs.Conversation(0x100, [0x100, 0x200], 17);
        Assert.Equal(25, conv.Length);
        Assert.Equal(InstanceNpcs.ConversationId, BinaryPrimitives.ReadUInt16BigEndian(conv.AsSpan(0, 2)));
        Assert.Equal(0x100u, BinaryPrimitives.ReadUInt32BigEndian(conv.AsSpan(2, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(conv.AsSpan(12, 2)));
        Assert.Equal(17, BinaryPrimitives.ReadUInt16BigEndian(conv.AsSpan(22, 2)));
        Assert.Equal(0, conv[24]);

        byte[] animRow = InstanceProtocol.AnimatedSwapRow(0x300, 99);
        Assert.Equal(16, animRow.Length);
        Assert.Equal(InstanceProtocol.AnimatedSwapRowId, BinaryPrimitives.ReadUInt16BigEndian(animRow.AsSpan(0, 2)));
        Assert.Equal(99u, BinaryPrimitives.ReadUInt32BigEndian(animRow.AsSpan(12, 4)));

        byte[] animSpeed = InstanceProtocol.AnimatedSpeed(0x300, 1.5f, slot: true);
        Assert.Equal(17, animSpeed.Length);
        Assert.Equal(1.5f, BinaryPrimitives.ReadSingleBigEndian(animSpeed.AsSpan(12, 4)));
        Assert.Equal(1, animSpeed[16]);

        byte[] areaStat = InstanceProtocol.AreaStatUpdate(42, -5);
        Assert.Equal(8, areaStat.Length);
        Assert.Equal(InstanceProtocol.AreaStatUpdateId, BinaryPrimitives.ReadUInt16BigEndian(areaStat.AsSpan(0, 2)));
        Assert.Equal(42, BinaryPrimitives.ReadUInt16BigEndian(areaStat.AsSpan(2, 2)));
        Assert.Equal(-5, BinaryPrimitives.ReadInt32BigEndian(areaStat.AsSpan(4, 4)));
    }
}

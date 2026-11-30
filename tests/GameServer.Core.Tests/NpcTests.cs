using GameServer.Core.Protocol.Instance;

namespace GameServer.Core.Tests;

public class NpcTests
{
    [Fact]
    public void Npc_blob_and_dialogue_messages_match_the_client_layouts()
    {
        // Positioned as a monster's (team 0), Animated 00, InteractionAction 00, NPC 01 FF (0x141e7b6e0: has dialogue, no
        // component to check), MinimapIcon 00, tasks.
        byte[] blob = new NpcObject(236, 190, NpcObject.BaseComponents).Blob();
        Assert.Equal("0000" + "EC000000" + "BE000000" + "00000000" + "0000" + "0000" + "00" + "00" + "01FF" + "00" + "00",
            Convert.ToHexString(blob));
        Assert.Equal("02AF01", Convert.ToHexString(InstanceNpcs.VendorDialogueState(true)));
        Assert.Equal("01C800000100000000000000" + "00020000010000000200001100",
            Convert.ToHexString(InstanceNpcs.Conversation(0x100, [0x100, 0x200], 17)));
        Assert.Equal("015C55667788", Convert.ToHexString(InstanceDivination.TurnInEffect(0x55667788)));
    }

    [Fact]
    public void Npc_blob_preserves_overridden_state_machine_flag()
    {
        // Retail StateMachine (0x141e42430): overridden states carry flag 0x02 so the client keeps the server value.
        var states = new StateMachineData([0, 0], 1, ["active", "speaking"]).Set("speaking", 1);
        byte[] plain = new NpcObject(236, 190, NpcObject.BaseComponents).Blob();
        byte[] blob = new NpcObject(236, 190, [.. NpcObject.BaseComponents, "StateMachine"], StateMachine: states).Blob();
        Assert.Equal(plain[..^1], blob[..(plain.Length - 1)]);
        // 2 states, 1 timer; state 0 = (0, flags 0x00); state 1 = (1, flags 0x02); timer 0 = (u32 0, u8 0); tasks 0x00.
        Assert.Equal("0201" + "0000" + "0102" + "0000000000" + "00",
            Convert.ToHexString(blob.AsSpan(plain.Length - 1)));
    }

}

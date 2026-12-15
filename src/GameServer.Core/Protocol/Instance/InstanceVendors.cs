using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

public static class InstanceVendors
{
    public const ushort GambleRevealId = 0x02ab;

    /// <summary>S→C 0x02ab (0x1421b7aa0, case 0xe3). The deferred 0x14076a330 callback looks up the purchased
    /// item in the player's inventory after the following inventory change.</summary>
    public static byte[] GambleReveal(uint inventoryId, uint purchasedItemId) =>
        new LoginWriter().U16(GambleRevealId).U8(0).U32(inventoryId).U32(purchasedItemId).ToArray();

    public const ushort DialogueEventId = 0x02d7;

    /// <summary>NPCVendorDialogueConditions.__col5, matched at 0x141665eb0.</summary>
    public enum DialogueEvent : ushort { AsyncListForSale = 8, AsyncBuyItem = 9 }

    /// <summary>S→C 0x02d7 (0x1421b9b20, case 0xee). Object 0 lets the client resolve the active vendor.</summary>
    public static byte[] VendorDialogue(DialogueEvent condition) =>
        new LoginWriter().U16(DialogueEventId).U8(0).U16((ushort)condition).U32(0).ToArray();
}

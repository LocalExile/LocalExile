using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// What opens the Relic Altar and Relic Locker: account league quest flags (the client's built-in list; ids from the
/// 3.29.3c table at 0x142fcb390). The Locker's Targetable needs <c>SanctumIntroSeenRelicDevice</c>, and each Altar slot
/// its RelicInventoryLayout flag: six slots with that same flag, two for each floor completed (its boss killed:
/// <c>SanctumRelicSlot1</c>…<c>8</c>), one for each floor's miniboss room (the Scriptorium, Reliquary, Bellum and
/// Mausoleum: Slot9, 10, 12, 14), as the slots' "Complete the …" requirements say. The Unique Relic slot
/// (<c>SanctumSpecialRelicSlotUnlocked</c>) has no requirement in the client data; it opens with Lycia's defeat.
/// </summary>
public static class SanctumRelicSlots
{
    public const int SeenRelicDevice = 1011;
    /// <summary>SanctumFreeRelicTaken: the Relic Altar's (SanctumRelicDevice) Targetable needs it.</summary>
    public const int FreeRelicTaken = 1032;
    public const int SpecialRelicSlot = 1030;

    /// <summary>Floor (0-3) → the two slot flags its completion opens.</summary>
    static readonly int[][] FloorSlots = [[1013, 1014], [1015, 1016], [1017, 1018], [1020, 1021]];

    /// <summary>Floor (0-3) → the slot flag of its miniboss room.</summary>
    static readonly int[] MinibossSlots = [1022, 1023, 1024, 1025];

    /// <summary>The Altar's first six slots and the Locker, on reaching the Sanctum.</summary>
    public static Task OnSanctumReached(Player player) => Grant(player, [SeenRelicDevice, FreeRelicTaken], null);

    /// <summary>A floor's boss is dead: its two slots (and the Unique Relic slot after Lycia).</summary>
    public static Task OnFloorCompleted(Player player, int floor) =>
        floor < 0 || floor >= FloorSlots.Length ? Task.CompletedTask
            : Grant(player, floor == FloorSlots.Length - 1 ? [.. FloorSlots[floor], SpecialRelicSlot] : FloorSlots[floor],
                floor == FloorSlots.Length - 1 ? "two Relic slots and the Unique Relic slot" : "two Relic slots");

    /// <summary>A floor's miniboss room is cleared: its slot.</summary>
    public static Task OnMinibossRoomCompleted(Player player, int floor) =>
        floor < 0 || floor >= MinibossSlots.Length ? Task.CompletedTask : Grant(player, [MinibossSlots[floor]], "a Relic slot");

    static async Task Grant(Player player, int[] flags, string? what)
    {
        var missing = flags.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToArray();
        if (missing.Length == 0) return;
        await SetLeagueQuestFlags(player, missing);
        if (what is not null)
            await Send(player, InstanceChat.ChatLine($"[Sanctum] You have unlocked {what} in the Relic Altar."), "Sanctum relic slot unlocked");
    }
}

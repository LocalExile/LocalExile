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
    /// <summary>Sanctum intro complete (<c>QuestStates#1730 sanctum_intro_new</c> state 0).</summary>
    public const int IntroComplete = 416;
    public const int SpecialRelicSlot = 1030;

    /// <summary>Floor (0-3) → the two slot flags its completion opens.</summary>
    static readonly int[][] FloorSlots = [[1013, 1014], [1015, 1016], [1017, 1018], [1020, 1021]];

    /// <summary>Floor (0-3) → the slot flag of its miniboss room.</summary>
    static readonly int[] MinibossSlots = [1022, 1023, 1024, 1025];

    /// <summary>The Altar's first six slots and the Locker, on reaching the Sanctum (leaves <see cref="FreeRelicTaken"/>
    /// to Divinia's free-relic quest offer).</summary>
    public static Task OnSanctumReached(Player player) => Grant(player, [SeenRelicDevice]);

    /// <summary>Marks Divinia's free relic taken so the Relic Altar becomes targetable.</summary>
    public static Task OnFreeRelicTaken(Player player) => Grant(player, [FreeRelicTaken]);

    /// <summary>Marks <c>sanctum_intro_new</c> (Aiding an Archivist) complete when a run starts from the Relic Altar.</summary>
    public static Task OnIntroCompleted(Player player) => Grant(player, [FreeRelicTaken, IntroComplete]);

    /// <summary>A floor's boss is dead: its two slots (and the Unique Relic slot after Lycia).</summary>
    public static Task OnFloorCompleted(Player player, int floor) =>
        floor < 0 || floor >= FloorSlots.Length ? Task.CompletedTask
            : Grant(player, floor == FloorSlots.Length - 1 ? [.. FloorSlots[floor], SpecialRelicSlot] : FloorSlots[floor]);

    /// <summary>A floor's miniboss room is cleared: its slot.</summary>
    public static Task OnMinibossRoomCompleted(Player player, int floor) =>
        floor < 0 || floor >= MinibossSlots.Length ? Task.CompletedTask : Grant(player, [MinibossSlots[floor]]);

    /// <summary>Whether the Special Relic slot (<c>SanctumSpecialRelic1</c>, row 78) is unlocked on this character.</summary>
    public static bool IsSpecialRelicSlotUnlocked(Player player) =>
        player.Character.LeagueQuestFlags.Contains(SpecialRelicSlot);

    /// <summary>Whether one Relic Altar grid cell (<c>Relics1</c>, row 76) exists in <c>RelicInventoryLayout</c> and its required flag is unlocked.</summary>
    public static bool IsAltarCellUnlocked(Player player, int x, int y) =>
        SanctumTables.RelicAltarCellFlags.TryGetValue((x, y), out int flag)
        && player.Character.LeagueQuestFlags.Contains(flag);

    /// <summary>Whether every cell covered by an item of size <paramref name="width"/>×<paramref name="height"/> at (<paramref name="x"/>, <paramref name="y"/>) is unlocked in the Relic Altar.</summary>
    public static bool IsAltarRectUnlocked(Player player, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0 || x < 0 || y < 0) return false;
        for (int cy = y; cy < y + height; cy++)
            for (int cx = x; cx < x + width; cx++)
                if (!IsAltarCellUnlocked(player, cx, cy))
                    return false;
        return true;
    }

    /// <summary>Finds a free, unlocked cell in <c>Relics1</c> (5×4) that fits <paramref name="shape"/> without overlapping existing relics.</summary>
    public static (byte X, byte Y)? FindFreeUnlockedAltarCell(Player player, PlayerInventories inv,
        PlayerInventories.Shape shape, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        if (shape.Width <= 0 || shape.Height <= 0) return null;
        var taken = inv.Items(SanctumRelics.RelicAltarInventoryId)
            .Select(i => (i, s: shapeOf(i.Item) ?? new(1, 1, "")))
            .ToList();
        const int gridWidth = 5, gridHeight = 4;
        for (int x = 0; x + shape.Width <= gridWidth; x++)
        {
            for (int y = 0; y + shape.Height <= gridHeight; y++)
            {
                if (!IsAltarRectUnlocked(player, x, y, shape.Width, shape.Height)) continue;
                if (taken.Any(t => t.i.X < x + shape.Width && x < t.i.X + t.s.Width
                    && t.i.Y < y + shape.Height && y < t.i.Y + t.s.Height))
                    continue;
                return ((byte)x, (byte)y);
            }
        }
        return null;
    }

    static async Task Grant(Player player, int[] flags)
    {
        var missing = flags.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToArray();
        if (missing.Length == 0) return;
        await SetLeagueQuestFlags(player, missing);
    }
}

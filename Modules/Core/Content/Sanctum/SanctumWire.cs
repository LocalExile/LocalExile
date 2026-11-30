using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Byte-exact 3.29 Forbidden Sanctum native client wire protocol:
/// - <c>S->C 0x007b</c> OpenUi kinds from the client screen table (<c>0x142fd89f0</c>):
///   <c>0x44</c> Relic Altar (<c>RelicAtlar</c>), <c>0x45</c> Sanctum Map (<c>SanctumMapWindow</c>),
///   <c>0x46</c> Relic Locker (<c>RelicStorage</c>), <c>0x48</c> Relic Crafting Altar (<c>RelicCraftingAtlar</c>).
/// - <c>S->C 0x02c9</c> ruleset data for <c>SanctumRules</c> (133), <c>SanctumAirlockRules</c> (134), and <c>SanctumHubRules</c> (142):
///   Aureus, Resolve/MaxResolve/Inspiration, 17-byte PersistentEffects bitmask, DeferredRewards list, RoomCleared, Defeat,
///   and the full 8-stage branching Floor Map (<c>ReadSanctumFloorFull</c> at <c>0x141fd0dc0</c>).
/// - <c>C->S 0x02ca</c> ruleset actions: <c>StartFloor</c>, <c>MakeRoomChoice(roomRow)</c>, <c>LeaveSanctum</c>,
///   <c>AbandonSanctum</c>, <c>ExitAfterDefeat</c>, <c>MakeSelection</c>.
/// </summary>
public static class SanctumWire
{
    // S->C 0x007b OpenUi kinds (screen table 0x142fd89f0 f2 field).
    public const byte UiRelicAltar = 0x44;
    public const byte UiSanctumMap = 0x45;
    public const byte UiRelicStorage = 0x46;
    public const byte UiRelicCraftingAltar = 0x48;

    // C->S 0x02ca opcodes (decoded from ClientSanctumHub / ClientSanctumAirlock / ClientSanctum lambdas).
    public const byte OpHubStartFloor = 0x00;
    public const byte OpAirlockMakeRoomChoice = 0x01;
    public const byte OpAirlockAbandonOrLeave3 = 0x03;
    public const byte OpAirlockLeave = 0x04;
    public const byte OpSanctumExitAfterDefeat = 0x00;

    /// <summary>Sends <c>S->C 0x007b</c> to open the native Sanctum Map UI (<c>SanctumMapWindow</c>).</summary>
    public static Task OpenSanctumMap(Player player, uint objectId = 0) =>
        Send(player, InstanceWaypoints.OpenUi(UiSanctumMap, objectId), "0x007b open SanctumMapWindow (0x45)");

    /// <summary>Sends <c>S->C 0x007b</c> to open the native Relic Altar UI (<c>RelicAtlar</c>).</summary>
    public static Task OpenRelicAltar(Player player, uint objectId = 0) =>
        Send(player, InstanceWaypoints.OpenUi(UiRelicAltar, objectId), "0x007b open RelicAltar (0x44)");

    /// <summary>Sends <c>S->C 0x007b</c> to open the native Relic Locker UI (<c>RelicStorage</c>).</summary>
    public static Task OpenRelicStorage(Player player, uint objectId = 0) =>
        Send(player, InstanceWaypoints.OpenUi(UiRelicStorage, objectId), "0x007b open RelicStorage (0x46)");

    /// <summary>
    /// Mode 1 (handler <c>0x141758b10</c>): u16 → ruleset <c>+0x158</c>, then u16 → <c>+0x15c</c>. The HUD gold counter
    /// under the Resolve bar (<c>0x14062e160</c>) prints <c>[+0x15c] "(+" [+0x158] ")"</c>: the SECOND field is the total
    /// Aureus and the first is the "(+N)" gain (here: Aureus collected in the current room).
    /// </summary>
    public static Task SendAureus(Player player, byte rulesetRow, int aureus, int roomAureus = 0)
    {
        var w = new BlobWriter()
            .U8(1)
            .U16((ushort)Math.Clamp(roomAureus, 0, ushort.MaxValue))
            .U16((ushort)Math.Clamp(aureus, 0, ushort.MaxValue));
        return Send(player, InstanceRulesets.Data(rulesetRow, w.ToArray()),
            $"0x02c9 Sanctum mode 1 (Aureus={aureus}, +{roomAureus})");
    }

    /// <summary>Mode 2 (<c>ClientSanctumAirlock::vt[10]</c>): updates Resolve, MaxResolve, and Inspiration on the native HUD bar.</summary>
    public static Task SendResolve(Player player, byte rulesetRow, int resolve, int maxResolve, int inspiration)
    {
        var w = new BlobWriter()
            .U8(2)
            .U16((ushort)Math.Clamp(resolve, 0, ushort.MaxValue))
            .U16((ushort)Math.Clamp(maxResolve, 0, ushort.MaxValue))
            .U16((ushort)Math.Clamp(inspiration, 0, ushort.MaxValue));
        return Send(player, InstanceRulesets.Data(rulesetRow, w.ToArray()),
            $"0x02c9 Sanctum mode 2 (Resolve={resolve}/{maxResolve}, Insp={inspiration})");
    }

    /// <summary>Mode 3 (<c>ClientSanctumAirlock::vt[10]</c>): updates the 17-byte (136-bit) active <c>SanctumPersistentEffects</c> bitmask.</summary>
    public static Task SendEffectsBitmask(Player player, byte rulesetRow, IReadOnlyList<int> effectRows)
    {
        var w = new BlobWriter().U8(3);
        WriteEffectsBitmask(w, effectRows);
        return Send(player, InstanceRulesets.Data(rulesetRow, w.ToArray()),
            $"0x02c9 Sanctum mode 3 ({effectRows.Count} active effects)");
    }

    /// <summary>Mode 4 (<c>ClientSanctumAirlock::vt[10]</c>): updates active deferred rewards (<c>Data/SanctumDeferredRewards.dat</c> rows).</summary>
    public static Task SendDeferredRewards(Player player, byte rulesetRow, SanctumRun run)
    {
        var rows = CollectDeferredRewardRows(run);
        var w = new BlobWriter().U8(4);
        WriteDeferredRewardRows(w, rows);
        return Send(player, InstanceRulesets.Data(rulesetRow, w.ToArray()),
            $"0x02c9 Sanctum mode 4 ({rows.Count} deferred rewards)");
    }

    /// <summary>Mode 5: notifies the client of a newly gained Boon or Affliction (shows the native toast popup when <paramref name="showToast"/> is true).</summary>
    public static Task SendAddEffect(Player player, byte rulesetRow, int effectRow, bool showToast = true)
    {
        if (effectRow < 0 || effectRow > byte.MaxValue) return Task.CompletedTask;
        var w = new BlobWriter().U8(5).U8((byte)effectRow).U8(showToast ? (byte)1 : (byte)0);
        return Send(player, InstanceRulesets.Data(rulesetRow, w.ToArray()),
            $"0x02c9 Sanctum mode 5 add effect {effectRow}");
    }

    /// <summary>Mode 6: notifies the client of a removed Boon or Affliction.</summary>
    public static Task SendRemoveEffect(Player player, byte rulesetRow, int effectRow, bool showToast = true)
    {
        if (effectRow < 0 || effectRow > byte.MaxValue) return Task.CompletedTask;
        var w = new BlobWriter().U8(6).U8((byte)effectRow).U8(showToast ? (byte)1 : (byte)0);
        return Send(player, InstanceRulesets.Data(rulesetRow, w.ToArray()),
            $"0x02c9 Sanctum mode 6 remove effect {effectRow}");
    }

    /// <summary>Mode 9 (<c>ClientSanctum::vt[10]</c>): marks the current room cleared on the client.</summary>
    public static Task SendRoomCleared(Player player)
    {
        if (SanctumTables.SanctumRulesRow is not { } row) return Task.CompletedTask;
        return Send(player, InstanceRulesets.Data(row, [9]), "0x02c9 Sanctum mode 9 (room cleared)");
    }

    /// <summary>Mode 10 (<c>ClientSanctum::vt[10]</c>): triggers the native 0-Resolve Sanctum Defeat overlay.</summary>
    public static Task SendDefeat(Player player)
    {
        if (SanctumTables.SanctumRulesRow is not { } row) return Task.CompletedTask;
        return Send(player, InstanceRulesets.Data(row, [10]), "0x02c9 Sanctum mode 10 (defeat / 0 Resolve)");
    }

    /// <summary>
    /// Mode 12 (handler <c>0x14175a360</c>): u8 → ruleset <c>+0x290</c>, u8 → <c>+0x294</c>, sets <c>+0x298</c> = 1 and a
    /// 2 s timer. The "Sanctum Run Failed" death panel (<c>0x14063ee10</c>) prints its "In Room {N} of …" line only while
    /// <c>+0x298</c> is set: floor = <c>+0x294 &gt;&gt; 3</c> (SanctumFloors.Summary), room = <c>(+0x294 &amp; 7) + 1</c>.
    /// The first byte replaces the handler's default 2, which is kept.
    /// </summary>
    public static Task SendRunEndedSummary(Player player, SanctumRun run)
    {
        if (SanctumTables.SanctumRulesRow is not { } row) return Task.CompletedTask;
        int floor = Math.Clamp(run.CurrentFloor, 0, SanctumRun.FloorCount - 1);
        int stage = Math.Clamp(run.CurrentStage, 0, SanctumRun.StagesPerFloor - 1);
        byte where = (byte)(floor * SanctumRun.StagesPerFloor + stage);
        return Send(player, InstanceRulesets.Data(row, [12, 2, where]),
            $"0x02c9 Sanctum mode 12 run ended (floor {floor + 1}, room {stage + 1})");
    }

    public const byte OpMakeSelection = 0x02;
    public const byte SelectionMerchant = 0, SelectionPact = 1, SelectionOffer = 2;

    /// <summary>One choice of a selection window: its Aureus price and the rows it shows.</summary>
    public sealed record SelectionEntry(int Price, IReadOnlyList<int> DeferredRewardRows, IReadOnlyList<int> EffectRows,
        IReadOnlyList<int>? SecondEffectRows = null, int DisplayOverride = -1);

    /// <summary>
    /// Mode 13 (handler <c>0x14175a360</c> → reader <c>0x141fcffd0</c>): opens the HUD's Sanctum vendor frame
    /// (HUD +0x948, <c>Open</c> <c>0x140648540</c>) on the choices it carries. Wire:
    /// <c>u32 key (non-zero), u8 flag, u8 kind (0 Merchant, 1 Pact, 2 Offer), u32 picks (0 none, else n + 1), u8 count,
    /// count × entry</c>. Entry (<c>0x141fcf500</c>): u32 price (+0), u32 price % (+8), five u32, u8[4], u8[4], u8 n +
    /// n × SanctumDeferredRewards row, u8 n + n × SanctumPersistentEffects row (the shown Boon), u8 n + n × effect row,
    /// u8 n + n × record (none sent), u8 SanctumSelectionDisplayOverride row + 1 (0 none). The Merchant slot prints
    /// <c>price × (100 + %) / 100</c>. With picks = 1 the frame closes after a confirm. The confirm (Merchant Purchase /
    /// Offer Confirm / Pact Accept) sends C→S 0x2ca <c>02, u32 key, u8 slot index</c>.
    /// </summary>
    public static Task SendSelection(Player player, uint key, byte kind, int? picks, IReadOnlyList<SelectionEntry> entries)
    {
        if (SanctumTables.SanctumRulesRow is not { } row || key == 0) return Task.CompletedTask;
        var w = new BlobWriter().U8(13).U32(key).U8(0).U8(kind)
            .U32(picks is int p ? (uint)(p + 1) : 0u)
            .U8((byte)Math.Min(entries.Count, byte.MaxValue));
        foreach (var e in entries.Take(byte.MaxValue))
        {
            w.U32((uint)Math.Max(0, e.Price)).U32(0).U32(0).U32(0).U32(0).U32(0).U32(0);
            w.U8(0).U8(0).U8(0).U8(0).U8(0).U8(0).U8(0).U8(0);
            WriteRows(w, e.DeferredRewardRows);
            WriteRows(w, e.EffectRows);
            WriteRows(w, e.SecondEffectRows ?? []);
            w.U8(0); // records
            w.U8((byte)(e.DisplayOverride + 1)); // SanctumSelectionDisplayOverride row + 1 (0 none)
        }
        return Send(player, InstanceRulesets.Data(row, w.ToArray()),
            $"0x02c9 Sanctum mode 13 selection (key 0x{key:x}, kind {kind}, {entries.Count} choice(s))");
    }

    static void WriteRows(BlobWriter w, IReadOnlyList<int> rows)
    {
        var valid = rows.Where(r => r >= 0 && r <= byte.MaxValue).Take(byte.MaxValue).ToList();
        w.U8((byte)valid.Count);
        foreach (int r in valid) w.U8((byte)r);
    }

    /// <summary>Mode 11 (<c>ClientSanctum::vt[10]</c>): triggers the native Sanctum victory / completion state.</summary>
    public static Task SendRunCompleted(Player player)
    {
        if (SanctumTables.SanctumRulesRow is not { } row) return Task.CompletedTask;
        return Send(player, InstanceRulesets.Data(row, [11]), "0x02c9 Sanctum mode 11 (run completed)");
    }

    /// <summary>
    /// Mode 0 (<c>ClientSanctumAirlock::vt[10]</c>): updates the client's Floor Map state SILENTLY without auto-opening
    /// <c>SanctumMapWindow</c> (used on area entry and room clear so the UI only pops open when the player clicks a door).
    /// </summary>
    public static async Task SyncFloorStateSilent(Player player, SanctumRun run)
    {
        bool airlockRules = SanctumTables.UsesAirlockRules(player.Layout.Hash);
        byte? airlockOrRunRow = airlockRules ? SanctumTables.SanctumAirlockRulesRow : SanctumTables.SanctumRulesRow;
        if (airlockOrRunRow is not { } row) return;

        var w = new BlobWriter().U8(0);
        WriteFloorState(w, run);
        await Send(player, InstanceRulesets.Data(row, w.ToArray()),
            $"0x02c9 Sanctum mode 0 silent floor state (ruleset {row}, floor={run.CurrentFloor + 1}, stage={run.CurrentStage})");
    }

    /// <summary>
    /// Mode 14 on <c>SanctumRules</c> (133) / <c>SanctumAirlockRules</c> (134):
    /// sends the complete 8-stage branching Floor Map and enables room clicking in <c>SanctumMapWindow</c>.
    /// Note: Mode 14 fires the client's open-map notification listener, so call this ONLY when opening the map from a door!
    /// </summary>
    public static async Task SyncFloorMap(Player player, SanctumRun run, bool canChooseNextRoom)
    {
        if (!canChooseNextRoom)
        {
            await SyncFloorStateSilent(player, run);
            return;
        }

        bool inFoyer = SanctumTables.IsSanctumFoyerArea(player.Layout.Hash);
        byte? airlockOrRunRow = SanctumTables.UsesAirlockRules(player.Layout.Hash) ? SanctumTables.SanctumAirlockRulesRow : SanctumTables.SanctumRulesRow;

        if (airlockOrRunRow is { } row)
        {
            var w = new BlobWriter()
                .U8(14)
                .U8(1);
            WriteFloorFull(w, run);
            await Send(player, InstanceRulesets.Data(row, w.ToArray()),
                $"0x02c9 Sanctum mode 14 floor map (ruleset {row}, floor={run.CurrentFloor + 1}, stage={run.CurrentStage}, choose=True)");
        }

        if (inFoyer && SanctumTables.SanctumHubRulesRow is { } hubRow)
        {
            var hw = new BlobWriter().U8(1);
            WriteFloorFull(hw, run);
            await Send(player, InstanceRulesets.Data(hubRow, hw.ToArray()),
                $"0x02c9 SanctumHub mode 1 floor map (floor={run.CurrentFloor + 1})");
        }
    }

    /// <summary>Pushes all native HUD values (Aureus, Resolve/MaxResolve/Inspiration, Boons/Afflictions bitmask, Deferred Rewards) to the client.</summary>
    public static async Task SyncCombatHud(Player player, SanctumRun run, bool includeFloorMap = false, bool canChooseNextRoom = false)
    {
        bool airlockRules = SanctumTables.UsesAirlockRules(player.Layout.Hash);
        byte? row = airlockRules ? SanctumTables.SanctumAirlockRulesRow : SanctumTables.SanctumRulesRow;
        if (row is not { } r) return;

        await SendAureus(player, r, run.Aureus, airlockRules ? 0 : run.RoomAureus);
        await SendResolve(player, r, run.Resolve, run.MaxResolve, run.Inspiration);
        await SendEffectsBitmask(player, r, run.ActiveEffectRows);
        await SendDeferredRewards(player, r, run);
        if (includeFloorMap)
            await SyncFloorMap(player, run, canChooseNextRoom);
    }

    /// <summary>Encodes <c>ReadSanctumFloorFull</c> (<c>0x141fd0dc0</c>).</summary>
    static void WriteFloorFull(BlobWriter w, SanctumRun run)
    {
        WriteFloorState(w, run);
        w.U16((ushort)Math.Clamp(run.Resolve, 0, ushort.MaxValue));
        w.U16((ushort)Math.Clamp(run.MaxResolve, 0, ushort.MaxValue));
        w.U16((ushort)Math.Clamp(run.Inspiration, 0, ushort.MaxValue));
        w.U32(0); // optional uint32 (+0x48): 0 = nullopt
        WriteEffectsBitmask(w, run.ActiveEffectRows);
        WriteDeferredRewardRows(w, CollectDeferredRewardRows(run));
    }

    /// <summary>Encodes <c>ReadSanctumFloorState</c> (<c>0x141fd0d30</c>).</summary>
    static void WriteFloorState(BlobWriter w, SanctumRun run)
    {
        int floorIdx = Math.Clamp(run.CurrentFloor, 0, Math.Max(0, run.Floors.Count - 1));
        var floor = run.Floors[floorIdx];

        // Client computes SanctumFloors row as (roomsCompleted >> 3) and current stage as (roomsCompleted & 7).
        int stageProgress;
        if (run.CurrentStage < 0)
            stageProgress = 0;
        else if (run.CurrentRoomCleared)
            stageProgress = Math.Min(SanctumRun.StagesPerFloor - 1, run.CurrentStage + 1);
        else
            stageProgress = Math.Min(SanctumRun.StagesPerFloor - 1, run.CurrentStage);

        // If the boss room (stage 7) on this floor is cleared, advance the visual progress for the map.
        int roomsCompleted = Math.Clamp(floorIdx * SanctumRun.StagesPerFloor + stageProgress, 0, 31);
        w.U8((byte)roomsCompleted);

        // 8-byte chosen path (ReadSanctumBeforeEdges 0x141fd25c0): the row entered per stage, 0xff for a stage not entered
        // yet. The map builder (0x140636d20, 0x14063762a) reads path[rooms done] as "the next room is already chosen"
        // unless it is 0xff: sending 0 there left only row 0 usable and blacked out the other path (live 2026-11-29).
        var path = floor.ChosenPath ?? [];
        int entered = floorIdx < run.CurrentFloor ? SanctumRun.StagesPerFloor : floorIdx > run.CurrentFloor ? 0 : run.CurrentStage + 1;
        for (int s = 0; s < SanctumRun.StagesPerFloor; s++)
        {
            int chosen = s < entered && s < path.Length ? path[s] : 0xff;
            w.U8(chosen == 0xff ? (byte)0xff : (byte)Math.Clamp(chosen, 0, 7));
        }

        // Graph topology (ReadSanctumGraphEdges 0x141fd0170): u8 numStages, then per stage u8 numRooms, per room u8 numEdges + edges.
        w.U8((byte)floor.Stages.Count);
        for (int s = 0; s < floor.Stages.Count; s++)
        {
            var col = floor.Stages[s];
            w.U8((byte)col.Count);
            for (int r = 0; r < col.Count; r++)
            {
                var nexts = col[r].NextRowIndices;
                w.U8((byte)nexts.Count);
                foreach (int nr in nexts)
                    w.U8((byte)nr);
            }
        }

        // Room details list (ReadSanctumRoomsList 0x141fd0b60): u8 blindFlags, u8 count, then (stage, row, ReadSanctumRoom).
        // blindFlags = 0: client reads all fields directly (0 = hidden/none, row + 1 = 1-based DAT row).
        w.U8(0);
        int totalRooms = 0;
        foreach (var col in floor.Stages) totalRooms += col.Count;
        w.U8((byte)Math.Clamp(totalRooms, 0, byte.MaxValue));

        bool hideAll = run.HasEffect("AfflictionHideRoomAll");
        bool hideEnc = run.HasEffect("AfflictionHideRoomEncounter");
        bool hideRew = run.HasEffect("AfflictionHideRoomReward");
        bool hideAff = run.HasEffect("AfflictionHideRoomAffliction");
        // At floor start (stage -1) the first stage plus the view range shows, matching the generator's initial reveal.
        int visibleStage = floorIdx == run.CurrentFloor
            ? (run.CurrentStage < 0 ? 0 : run.CurrentStage) + SanctumCombat.RoomsAheadVisible(run)
            : int.MaxValue;

        int written = 0;
        for (int s = 0; s < floor.Stages.Count && written < 255; s++)
        {
            var col = floor.Stages[s];
            for (int r = 0; r < col.Count && written < 255; r++)
            {
                var node = col[r];
                w.U8((byte)s);
                w.U8((byte)r);
                w.U8(0); // [r15+0x31] room state flag (0 when blindFlags == 0)

                // Visited rooms always show; others follow the view range and the "unknown on the Sanctum Map" Afflictions.
                bool showRoom = node.Visited || (node.Revealed && !hideAll && s <= visibleStage);
                bool showEnc = showRoom && (node.Visited || !hideEnc);
                bool showRew = showRoom && (node.Visited || !hideRew);
                bool showAff = showRoom && (node.Visited || !hideAff);
                byte enc1 = showEnc && node.EncounterRoomRow >= 0 && node.EncounterRoomRow < 254
                    ? (byte)(node.EncounterRoomRow + 1)
                    : (byte)0;
                byte rew1 = showRew && node.RewardRoomRow >= 0 && node.RewardRoomRow < 254
                    ? (byte)(node.RewardRoomRow + 1)
                    : (byte)0;
                w.U8(enc1);
                w.U8(rew1);

                // 3 Deferred Reward Category slots (Now, End of Floor, End of Sanctum) — 1-based into SanctumDeferredRewardCategories.dat.
                for (int d = 0; d < 3; d++)
                {
                    int catRow = showRew && node.DeferredCategoryRows is not null && d < node.DeferredCategoryRows.Length
                        ? node.DeferredCategoryRows[d]
                        : -1;
                    w.U8(catRow >= 0 && catRow < 254 ? (byte)(catRow + 1) : (byte)0);
                }

                // Room Affliction (u16 LE, 1-based into SanctumPersistentEffects.dat, 0 = none).
                ushort aff1 = showAff && node.AfflictionRow is { } ar && ar >= 0
                    ? (ushort)(ar + 1)
                    : (ushort)0;
                w.U16(aff1);
                written++;
            }
        }
    }

    /// <summary>The client's progress byte: floor × 8 + rooms done on it (ReadSanctumFloorState, the item's +0x2e).</summary>
    public static int RoomsCompleted(SanctumRun run)
    {
        int floorIdx = Math.Clamp(run.CurrentFloor, 0, Math.Max(0, run.Floors.Count - 1));
        int stageProgress = run.CurrentStage < 0 ? 0
            : Math.Min(SanctumRun.StagesPerFloor - 1, run.CurrentStage + (run.CurrentRoomCleared ? 1 : 0));
        return Math.Clamp(floorIdx * SanctumRun.StagesPerFloor + stageProgress, 0, 31);
    }

    /// <summary>
    /// The SanctumKey item component of a "Sanctum … Research" tome (reader 0x1423f9840): u8 progress (+0x2e), u8 the
    /// tome's level (+0x2d; the tooltip shows Area Level min(83, level + floor), 0x1423fc800), u32 Resolve (+0x1c),
    /// u32 maximum Resolve (+0x20), u32 Inspiration (+0x24), u32 Aureus (+0x18) — the tooltip's "Resolve: {0}/{1}",
    /// "Inspiration: {0}", "Aureus: {0}" lines (0x14240c7a6) — then the Boon/Affliction/Pact bitmask and the deferred
    /// rewards (its "Rewards on Floor / Sanctum Completion").
    /// </summary>
    public static byte[] TomeKeyBytes(SanctumRun run)
    {
        var w = new BlobWriter()
            .U8((byte)RoomsCompleted(run))
            .U8((byte)Math.Clamp(run.AreaLevel, 1, 100))
            .U32((uint)Math.Max(0, run.Resolve))
            .U32((uint)Math.Max(0, run.MaxResolve))
            .U32((uint)Math.Max(0, run.Inspiration))
            .U32((uint)Math.Max(0, run.Aureus));
        WriteEffectsBitmask(w, run.ActiveEffectRows);
        WriteDeferredRewardRows(w, CollectDeferredRewardRows(run));
        return w.ToArray();
    }

    static void WriteEffectsBitmask(BlobWriter w, IReadOnlyList<int> effectRows)
    {
        Span<byte> mask = stackalloc byte[17];
        foreach (int row in effectRows)
        {
            if (row < 0 || row >= 17 * 8) continue;
            mask[row >> 3] |= (byte)(1 << (row & 7));
        }
        w.Bytes(mask);
    }

    static List<byte> CollectDeferredRewardRows(SanctumRun run)
    {
        var list = new List<byte>();
        foreach (var o in run.DeferredEndOfFloor)
            if (o.DeferredRewardRow >= 0 && o.DeferredRewardRow <= byte.MaxValue)
                list.Add((byte)o.DeferredRewardRow);
        foreach (var o in run.DeferredEndOfSanctum)
            if (o.DeferredRewardRow >= 0 && o.DeferredRewardRow <= byte.MaxValue)
                list.Add((byte)o.DeferredRewardRow);
        return list;
    }

    static void WriteDeferredRewardRows(BlobWriter w, IReadOnlyList<byte> rows)
    {
        int count = Math.Min(rows.Count, byte.MaxValue);
        w.U8((byte)count);
        for (int i = 0; i < count; i++)
            w.U8(rows[i]);
    }
}

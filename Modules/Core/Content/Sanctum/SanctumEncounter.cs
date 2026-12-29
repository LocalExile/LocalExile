using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

using static GameServer.Modules.Sanctum.SanctumTasks;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Controls live Forbidden Sanctum room encounters across all 4 Floors (Archives, Vaults, Cathedral, Necropolis)
/// and Beyond (<c>SanctumLycia2</c>):
/// - Supplies <c>SanctumPlugin</c> 3-byte room layout state so client and server generate the exact encounter + reward rooms.
/// - Places 3.29 Guards, Fodder, Minibosses, Floor Bosses, and Moderate Chests on the encounter <c>.arm</c>'s exact spawner coordinates.
/// - Unlocks the encounter exit door at its <c>.arm</c> archway (teleporting into the reward room), spawns the Fountain / Merchant /
///   Accursed Pact / Deferred Offer / Major Treasure Chests, Return Portal, and Next-Room Door at the reward <c>.arm</c>'s exact positions.
/// - Clicking the Next-Room Door opens the native 3.29 <c>SanctumMapWindow</c> (<c>0x7b 0x45</c>); clicking a room sends
///   <c>C->S 0x02ca MakeRoomChoice</c>.
/// - Syncs Resolve / MaxResolve / Inspiration / Aureus / Boons / Afflictions / Deferred Rewards live to the native HUD
///   and triggers the native 0-Resolve Run Failed panel (<c>mode 12</c>, reason 0) + <c>ExitAfterDefeat</c>.
/// </summary>
public sealed class SanctumEncounter
{
    public sealed class RoomSpots
    {
        public List<(int X, int Y, string? VarietyId)> BossPoints { get; } = [];
        public List<(int X, int Y, string? VarietyId)> GuardPoints { get; } = [];
        public List<(int X, int Y)> FodderPoints { get; } = [];
        public List<(int X, int Y, float Angle)> EncounterChests { get; } = [];
        public (int X, int Y, float Angle)? EncounterExitDoor { get; set; }
        /// <summary>The room's own transition tile objects (level.Exits; the generator does not create them): the encounter
        /// exit into the reward room and the reward room's way on, re-used as the doors' models and placements.</summary>
        public PlacedTileObject? ExitTransition { get; set; }
        public PlacedTileObject? NextTransition { get; set; }
        /// <summary>Lycia's room (Crypt_Boss_1_1, script "link subarea=SanctumLycia2"): the doorway down its steps into
        /// Beyond (sanctumcrypt_lyciarewardtransition.tmd, Ossuary_Part2_transition).</summary>
        public PlacedTileObject? BeyondTransition { get; set; }

        public (int X, int Y, float Angle)? RewardArrivalSpot { get; set; }
        public (int X, int Y, float Angle)? RewardAnchorSpot { get; set; }
        public (int X, int Y, float Angle)? RewardReturnPortalSpot { get; set; }
        public (int X, int Y, float Angle)? RewardNextRoomDoorSpot { get; set; }
        public List<(int X, int Y, float Angle)> RewardMajorChests { get; } = [];
        /// <summary>All <c>SanctumDeferralObject</c> pedestals in the reward room (two in Floor Boss reward rooms).</summary>
        public List<(int X, int Y, float Angle)> DeferralSpots { get; } = [];
    }

    public sealed class SelectionState
    {
        public uint Key { get; init; }
        public byte Kind { get; init; }
        public byte Flag { get; init; }
        /// <summary>Remaining picks for limited windows (0 after the pick); -1 means unlimited (Merchant).</summary>
        public int PicksRemaining { get; set; } = -1;
        /// <summary>Index into <see cref="SanctumRun.CurrentBossOffers"/> for Boss Room Treasure pedestals, or -1.</summary>
        public int BossOfferIndex { get; init; } = -1;
        /// <summary>Visible stock indices currently shown in the Merchant window (null while a purchase refresh is in flight).</summary>
        public List<int>? MerchantShown { get; set; }
        /// <summary>Visible Pact effect rows currently shown in the Pact window.</summary>
        public List<int>? PactRows { get; set; }
    }

    public sealed class RoomSession
    {
        /// <summary>The run's owner: the player whose run populated the room. Its objectives, Aureus and clear are theirs,
        /// whoever in the party lands the kill.</summary>
        public Player? Owner { get; set; }
        public bool OwnsRun(Player player) => Owner is null || ReferenceEquals(Owner, player)
            || string.Equals(Owner.Character.Name, player.Character.Name, StringComparison.OrdinalIgnoreCase);
        // The instance can stay occupied while the owner reconnects. Only keep what is needed to credit those kills.
        internal List<(uint Id, string Variety, (int X, int Y) At)>? PendingKills;
        /// <summary>Lycia, Unholy Heretic (floor 4's boss): her id, the corridor spots she falls back to, how many she
        /// has used, and whether she is on her way to one.</summary>
        public uint LyciaId { get; set; }
        public uint LyciaAltarId { get; set; }
        public (int X, int Y) LyciaAltarAt { get; set; }
        /// <summary>Where she waits for the second half (the platform by the Beyond doorway), her step in the sequence
        /// (0 fighting in the first area, 1 gone and waiting, 2 the second half), and whether a step is running.</summary>
        public (int X, int Y) LyciaPlatform { get; set; }
        public int LyciaStage { get; set; }
        public bool LyciaMoving { get; set; }
        /// <summary>Lycia's room after Beyond: the Stairs, the reward room's chests and its return portal are out.</summary>
        public bool SanctumRewardsOut { get; set; }
        /// <summary>Beyond Lycia's opening immunity: her id and when it ends (area time).</summary>
        public uint GraceBossId { get; set; }
        public double GraceUntil { get; set; }
        public int Floor { get; set; }
        public int Stage { get; set; }
        public int Row { get; set; }
        public int EncounterType { get; set; }
        public int RewardType { get; set; }
        public bool IsBeyond { get; set; }
        public bool Spawned { get; set; }
        public bool Cleared { get; set; }
        public bool Failed { get; set; }
        public bool RewardSpawned { get; set; }
        public bool RewardUsed { get; set; }
        /// <summary>Active mode 13 selection windows keyed by reward object id (Merchant, Pact, Offer, and Boss Room Treasure pedestals).</summary>
        public Dictionary<uint, SelectionState> Selections { get; } = [];
        /// <summary>Boss Room Treasure <c>SanctumDeferralObject</c> ids mapped to indices in <see cref="SanctumRun.CurrentBossOffers"/>.</summary>
        public Dictionary<uint, int> BossOfferPedestals { get; } = [];

        public RoomSpots Spots { get; set; } = new();
        public HashSet<uint> ObjectiveMonsters { get; } = [];
        /// <summary>The room's Sanctum Guards (Concealed Anomaly releases a Volatile where one dies).</summary>
        public HashSet<uint> Guards { get; } = [];
        /// <summary>Guards Assassin's Blade has already slain (one charge each).</summary>
        public HashSet<uint> Assassinated { get; } = [];
        /// <summary>Musty Wine's Shrine was given for this room.</summary>
        public bool ShrineGiven { get; set; }
        public uint EncounterExitDoorId { get; set; }
        public (int X, int Y) EncounterExitDoorPos { get; set; }
        public uint RewardObjectId { get; set; }
        public uint ReturnPortalId { get; set; }
        public (int X, int Y) ReturnPortalPos { get; set; }
        public uint NextRoomDoorId { get; set; }
        public (int X, int Y) NextRoomDoorPos { get; set; }
        public uint LyciaPortalId { get; set; }
        public (int X, int Y) LyciaPortalPos { get; set; }
        /// <summary>Taken for the room's shared steps that every player's tick may reach (Lycia's stages, the boss grace).</summary>
        public object StepGate { get; } = new();
        public List<uint> TreasureChestIds { get; } = [];
        /// <summary>Treasure chest id -> (position, angle, type) so an opened chest can be re-created as opened.</summary>
        public Dictionary<uint, (int X, int Y, float Angle, string Type)> TreasureChests { get; } = [];
        /// <summary>Explore / Gauntlet / Maze / Vault: the objective is reaching the exit, not killing monsters.</summary>
        public bool IsExploreObjective { get; set; }
        /// <summary>Aureus coin motes on the ground (id, area time created); removed once they have flown to the player.</summary>
        /// <summary>Aureus motes out: id, when they appeared and where (their magnet flies them to a player in range).</summary>
        public List<(uint Id, double At, int X, int Y)> Motes { get; } = [];
        public uint FinalRewardChestId { get; set; }
        public uint FinalBonusChestId { get; set; }
        /// <summary>The final reward room's Gilded Font (SanctumGoldConverter) and where it stands.</summary>
        public uint GoldFontId { get; set; }
        public (int X, int Y) GoldFontPos { get; set; }
    }

    readonly ConditionalWeakTable<InstanceState, RoomSession> _sessions = new();
    /// <summary>The run read from (and pending for) the altar's Research tome: its item id, the run, unsaved changes.</summary>
    sealed class RunCache(uint itemId, SanctumRun run)
    {
        public uint ItemId = itemId;
        public SanctumRun Run = run;
        public bool Dirty;
        public double SavedAt;
        /// <summary>The connection that last used the run, for saving it on unload.</summary>
        public Player? Owner;
    }
    /// <summary>By character: every area change is a new connection (a new Player), and the run must carry over.</summary>
    readonly ConcurrentDictionary<string, RunCache> _runCaches = new(StringComparer.Ordinal);
    static double Clock => Environment.TickCount64 / 1000.0;
    bool TryCache(Player player, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out RunCache? cache) =>
        _runCaches.TryGetValue(player.Character.Name ?? "", out cache);
    void SetCache(Player player, RunCache cache)
    {
        cache.Owner = player;
        _runCaches[player.Character.Name ?? ""] = cache;
    }
    /// <summary>Seconds between writes of a changed run to its tome (each write saves the inventories).</summary>
    const double TomeSaveSeconds = 5.0;
    readonly ConcurrentDictionary<string, PendingRoomTransfer> _pendingRooms = new(StringComparer.Ordinal);

    sealed record PendingRoomTransfer(int Floor, int Stage, int Row, int EncounterRoomRow, int RewardRoomRow);

    /// <summary>The rooms' hazards (traps).</summary>
    SanctumTraps? _traps;
    public SanctumTraps Traps => _traps ??= new SanctumTraps(TrapResolveHit, BloodResolveLoss);

    /// <summary>Lycia's blood floor: Resolve lost while standing in it (a degeneration: no trap modifiers).</summary>
    async Task BloodResolveLoss(Player player, int amount)
    {
        if (RunOwner(player) is not { } owner || LoadRun(owner) is not { Active: true } run) return;
        bool failed = SanctumCombat.ApplyFlatResolveLoss(run, MemberResolveDamage(player, owner, amount), AreaTime(player));
        SaveRun(owner, run);
        await SyncAfterHit(owner, run, failed);
    }

    /// <summary>A trap's Resolve cost (its skill's base_sanctum_damage), through the trap rules: Deadly Snare, Dark Pit,
    /// Black Pearl, Resolve-lost modifiers, Inspiration.</summary>
    async Task TrapResolveHit(Player player, int baseResolve)
    {
        if (RunOwner(player) is not { } owner || LoadRun(owner) is not { Active: true } run) return;
        bool failed = SanctumCombat.ApplyTrapResolveDamage(run, MemberResolveDamage(player, owner, baseResolve), AreaTime(player));
        SaveRun(owner, run);
        await SyncAfterHit(owner, run, failed);
    }

    /// <summary>The floor airlocks (set by the module).</summary>
    public SanctumAirlock? Airlock { get; set; }

    public RoomSession? SessionOf(Player player) => _sessions.TryGetValue(player.Instance, out var s) ? s : null;

    Player? RunOwner(Player player) => SessionOf(player)?.Owner switch
    {
        null => player,
        { Closed: false, LeavingArea: false } owner => owner,
        _ => null,
    };

    // BuffTemplates 527 SanctumLessResolveDamageNonOwner: 30% less Sanctum damage from a party member.
    static double MemberResolveDamage(Player struck, Player owner, int damage) =>
        ReferenceEquals(struck, owner) ? damage : damage * 0.70;

    /// <summary>
    /// The run of the Research tome in the Relic Altar's tome slot (<see cref="SanctumTome"/>): none for an empty slot
    /// or a fresh Forbidden Tome. A run that just ended (its tome used up) stays readable until a tome is placed, for
    /// the defeat and completion screens.
    /// </summary>
    public SanctumRun? LoadRun(Player player)
    {
        if (SessionOf(player) is { } room && !room.OwnsRun(player)) return null;
        var altar = SanctumTome.InAltar(player);
        TryCache(player, out var cache);
        if (altar is null) return cache is { Run.Active: false } ? cache.Run : null;
        if (!SanctumTome.HoldsRun(altar.Item)) return null;
        if (cache is not null && cache.ItemId == altar.Id) return cache.Run;
        if (SanctumTome.RunOf(altar.Item) is not { } run) return null;
        SetCache(player, new RunCache(altar.Id, run) { SavedAt = Clock });
        return run;
    }

    /// <summary>Keeps the run; it reaches its tome within <see cref="TomeSaveSeconds"/> (<see cref="FlushRun"/>), at
    /// once when the run ends (the tome is used up).</summary>
    public void SaveRun(Player player, SanctumRun run)
    {
        if (TryCache(player, out var cache) && ReferenceEquals(cache.Run, run))
            cache.Dirty = true;
        else
        {
            uint id = SanctumTome.InAltar(player) is { } altar && SanctumTome.HoldsRun(altar.Item) ? altar.Id : 0;
            SetCache(player, new RunCache(id, run) { Dirty = true, SavedAt = Clock });
        }
        if (!run.Active) FlushRun(player, notify: true);
    }

    /// <summary>Writes the pending run to its Research tome (a tome of the run's floor), or uses the tome up when the
    /// run has ended; <paramref name="notify"/> sends the client the updated tome (its tooltip).</summary>
    public void FlushRun(Player player, bool notify)
    {
        if (!TryCache(player, out var cache)) return;
        var altar = SanctumTome.InAltar(player);
        if (altar is null || altar.Id != cache.ItemId || !SanctumTome.HoldsRun(altar.Item))
        {
            cache.Dirty = false;
            return;
        }
        // Nothing changed: no save (an area entry only refreshes the tome's tooltip).
        if (!cache.Dirty)
        {
            if (notify) Observe(SanctumTome.Notify(player, altar.Id, altar), "tome tooltip");
            return;
        }
        var item = cache.Run.Active ? SanctumTome.Carrying(altar.Item, cache.Run) : null;
        if (cache.Run.Active && item is null) return;
        var placed = SanctumTome.Replace(player, altar, item);
        cache.ItemId = placed?.Id ?? 0;
        cache.Dirty = false;
        cache.SavedAt = Clock;
        if (notify || placed is null || placed.Id != altar.Id) Observe(SanctumTome.Notify(player, altar.Id, placed), "tome change");
    }

    /// <summary>A new run on the Forbidden Tome in the altar: the tome becomes the run's Research tome.</summary>
    /// <summary>The run now lives on <paramref name="placed"/> (already saved): cache it and show the new tome.</summary>
    public async Task AdoptTome(Player player, uint oldId, InventoryItem placed, SanctumRun run)
    {
        // A new run starts clean: drop any per-player stale defeat or pending-room state from the previous run.
        _defeated.TryRemove(player, out _);
        if (!string.IsNullOrEmpty(player.Character.Name))
            _pendingRooms.TryRemove(player.Character.Name, out _);
        SetCache(player, new RunCache(placed.Id, run) { SavedAt = Clock });
        await SanctumTome.Notify(player, oldId, placed);
    }

    /// <summary>Saves a changed run to its tome every <see cref="TomeSaveSeconds"/>.</summary>
    void TickTomeSave(Player player, double now)
    {
        if (!TryCache(player, out var cache)) return;
        cache.Owner = player;
        if (cache.Dirty && Clock - cache.SavedAt >= TomeSaveSeconds) FlushRun(player, notify: false);
    }

    /// <summary>Supplies <c>SanctumPlugin</c> 3-byte state <c>[encounterRoomRow, rewardRoomRow, 0]</c> for Sanctum floor areas.</summary>
    public IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        if (SanctumTables.TerrainPluginId is not { } pluginId) return null;
        if (!SanctumTables.IsSanctumFloorArea(request.Area)) return null;

        byte encRow = 0;
        byte rewRow = 0xff;
        if (!string.IsNullOrEmpty(request.Character) && _pendingRooms.TryGetValue(request.Character, out var pending))
        {
            encRow = (byte)Math.Clamp(pending.EncounterRoomRow, 0, Math.Max(0, SanctumTables.Rooms.Count - 1));
            rewRow = pending.RewardRoomRow >= 0 && pending.RewardRoomRow < SanctumTables.Rooms.Count
                ? (byte)pending.RewardRoomRow
                : (byte)0xff;
        }
        else if (SanctumTables.FloorOfArea(request.Area) is { } floor)
        {
            var enc = SanctumTables.EncounterRoomsFor(floor.Index, SanctumTables.RoomExplore).FirstOrDefault();
            var rew = SanctumTables.RewardRoomFor(floor.Index, SanctumTables.RewardFountain);
            encRow = (byte)(enc?.Row ?? 0);
            rewRow = (byte)(rew?.Row ?? 0xff);
        }

        // SanctumPlugin (0x141d92f80) requires exactly 3 bytes: [encounterRoomRow, rewardRoomRow, flagByte]. The 3.29
        // constructor stores the third byte at +0x22 but LocalExile/LevelGenerator only reads the two room rows; keep 0.
        return [(pluginId, [encRow, rewRow, 0])];
    }

    /// <summary>Handles native <c>C->S 0x02ca</c> ruleset actions from <c>SanctumMapWindow</c> and the Sanctum defeat overlay.</summary>
    public async Task<bool> OnRulesetAction(Player player, byte rulesetId, ReadOnlyMemory<byte> payload, SanctumHub hub)
    {
        var span = payload.Span;
        if (span.Length == 0) return false;
        byte op = span[0];
        Console.WriteLine($"[sanctum] <= 0x02ca ruleset {rulesetId} op 0x{op:x2} payload={Convert.ToHexString(span)}");

        // Ruleset 142: ClientSanctumHub (Foyer).
        if (SanctumTables.SanctumHubRulesRow == rulesetId)
        {
            if (op == SanctumWire.OpHubStartFloor)
            {
                var run = LoadRun(player);
                if (run is null || !run.Active)
                    run = await hub.TryStartNewRunFromHub(player);
                // Retail: mode 0 on SanctumHubRules names the target airlock; the door opens and walking through enters it.
                if (run is { Active: true } && SanctumWire.TargetAirlockHash(run) is { } airlock)
                {
                    await SanctumWire.SendHubAirlock(player, airlock);
                    await hub.RefreshDoor(player);
                }
                return true;
            }
            if (op is SanctumWire.OpAirlockAbandonOrLeave3 or SanctumWire.OpAirlockLeave)
            {
                await AbandonCurrentRun(player);
                return true;
            }
            return true;
        }

        // Ruleset 133 (ClientSanctum) & Ruleset 134 (ClientSanctumAirlock).
        bool isCombatRuleset = SanctumTables.SanctumRulesRow == rulesetId;
        bool isAirlockRuleset = SanctumTables.SanctumAirlockRulesRow == rulesetId;
        if (!isCombatRuleset && !isAirlockRuleset) return false;

        // Op 1: MakeRoomChoice(u8 roomRow) — player clicked a connected room in SanctumMapWindow!
        if (op == SanctumWire.OpAirlockMakeRoomChoice && span.Length >= 2)
        {
            if (SessionOf(player) is { } room && !room.OwnsRun(player)) return true;
            int chosenRow = span[1];
            var run = LoadRun(player);
            if (run is null || !run.Active)
                run = await hub.TryStartNewRunFromHub(player);
            if (run is null || !run.Active)
                return true;

            if (run.Failed)
            {
                await ReturnToFoyer(player, "Sanctum run already failed");
                return true;
            }

            if (run.IsInBeyond)
            {
                await EnterBeyond(player, run);
                return true;
            }

            // Only resume an already-entered uncleared room when clicking from the Foyer.
            if (SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)
                && run.CurrentStage >= 0 && !run.CurrentRoomCleared && run.CurrentNode() is { } activeNode)
            {
                await EnterRoom(player, run, activeNode, newInstance: false);
                return true;
            }

            // Inside a cleared room whose saved CurrentRoomCleared lagged behind an old reused instance, sync it first.
            if (SessionOf(player) is { Cleared: true } curSess && !run.CurrentRoomCleared)
            {
                run.CurrentRoomCleared = true;
                SaveRun(player, run);
            }

            var choices = run.NextRoomChoices();
            if (choices.Count == 0 && run.CurrentRoomCleared)
            {
                if (run.CurrentFloor + 1 < SanctumRun.FloorCount)
                {
                    AdvanceToNextFloor(player, run);
                    choices = run.NextRoomChoices();
                }
                else
                {
                    await EnterBeyond(player, run);
                    return true;
                }
            }

            var target = choices.FirstOrDefault(n => n.Row == chosenRow)
                ?? (chosenRow >= 0 && chosenRow < choices.Count ? choices[chosenRow] : choices.FirstOrDefault());
            if (target is not null && SanctumTables.IsSanctumAirlockArea(player.Layout.Hash) && Airlock is { } airlock)
            {
                var actualRoom = SanctumCombat.RedirectRoomChoice(run, target, choices, Random.Shared);
                await airlock.OnRoomChosen(player, run, actualRoom, choices.IndexOf(target));
                return true;
            }
            if (target is not null)
            {
                var actual = SanctumCombat.RedirectRoomChoice(run, target, choices, Random.Shared);
                await EnterRoom(player, run, actual, newInstance: true);
            }
            return true;
        }

        // Op 2 on ClientSanctum (133): the vendor frame's confirm (Merchant Purchase / Offer Confirm / Pact Accept),
        // writer 0x141767170: 02, u32 key, u8 slot index.
        if (isCombatRuleset && op == SanctumWire.OpMakeSelection && span.Length >= 6)
        {
            uint key = BitConverter.ToUInt32(span.Slice(1, 4));
            await OnSelection(player, key, span[5]);
            return true;
        }

        // Op 0 on ClientSanctum (133): ExitAfterDefeat (clicked Exit on 0-Resolve defeat overlay) or Abandon in Airlock.
        if (op == SanctumWire.OpSanctumExitAfterDefeat)
        {
            if (SanctumTables.IsSanctumCombatArea(player.Layout.Hash))
                await ReturnToFoyer(player, "Sanctum ExitAfterDefeat");
            else
                await AbandonCurrentRun(player);
            return true;
        }

        // Op 3 / Op 4: LeaveSanctum / AbandonSanctum.
        if (op is SanctumWire.OpAirlockAbandonOrLeave3 or SanctumWire.OpAirlockLeave)
        {
            if (SanctumTables.IsSanctumCombatArea(player.Layout.Hash))
                await ReturnToFoyer(player, "Sanctum LeaveSanctum");
            else
                await AbandonCurrentRun(player);
            return true;
        }

        return true;
    }

    async Task AbandonCurrentRun(Player player)
    {
        var run = LoadRun(player);
        if (run is not null)
        {
            run.Active = false;
            run.Failed = true;
            SaveRun(player, run);
        }
    }

    public void AdvanceToNextFloor(Player player, SanctumRun run)
    {
        SanctumCombat.OnFloorAdvanced(run);
        Observe(FlushEffectChanges(player, run), "FlushEffectChanges");
        run.CurrentFloor++;
        run.CurrentStage = -1;
        run.CurrentRow = 0;
        run.CurrentRoomCleared = false;
        run.CurrentRewardClaimed = false;
        SaveRun(player, run);
    }

    public async Task EnterRoom(Player player, SanctumRun run, SanctumRun.RoomNode node, bool newInstance = true)
    {
        if (node.Floor < 0 || node.Floor >= SanctumTables.Floors.Count) return;
        var floorInfo = SanctumTables.Floors[node.Floor];
        if (floorInfo.AreaHash == 0) return;

        bool isNewChoice = newInstance || run.CurrentFloor != node.Floor || run.CurrentStage != node.Stage || run.CurrentRow != node.Row;
        run.CurrentFloor = node.Floor;
        run.CurrentStage = node.Stage;
        run.CurrentRow = node.Row;
        if (isNewChoice)
        {
            run.CurrentRoomCleared = false;
            run.CurrentRewardClaimed = false;
            run.CurrentMerchantStock.Clear();
            run.CurrentPactChoices.Clear();
            run.CurrentDeferralChoices.Clear();
            run.CurrentBossOffers.Clear();
            SanctumCombat.OnRoomEntered(run, isBossRoom: node.EncounterType == SanctumTables.RoomBoss);
        }
        node.Visited = true;
        node.Revealed = true;

        if (node.Floor < run.Floors.Count)
        {
            var fl = run.Floors[node.Floor];
            if (fl.ChosenPath is null || fl.ChosenPath.Length < SanctumRun.StagesPerFloor)
                fl.ChosenPath = new int[SanctumRun.StagesPerFloor];
            if (node.Stage >= 0 && node.Stage < fl.ChosenPath.Length)
                fl.ChosenPath[node.Stage] = node.Row;
        }

        // Reveal connected next-stage rooms (plus extra rooms from Relic bonuses).
        RevealAhead(run, node.Floor, node.Stage, SanctumCombat.RoomsAheadVisible(run));

        // Apply visible room affliction on entry if present (only once per room).
        if (isNewChoice && node.AfflictionRow is { } affRow && SanctumTables.EffectsByRow.ContainsKey(affRow))
            run.AddEffect(affRow);

        // "Every room grants a random Minor Affliction".
        if (isNewChoice && run.HasEffect("AfflictionEveryRoomIsAfflicted")
            && GrantRandomEffect(run, SanctumTables.MinorAfflictions, Random.Shared) is { } roomAff)
        {
            run.PendingAddedEffects.Add(roomAff.Row);
        }
        await FlushEffectChanges(player, run);

        SaveRun(player, run);
        if (!string.IsNullOrEmpty(player.Character.Name))
            _pendingRooms[player.Character.Name] = new PendingRoomTransfer(node.Floor, node.Stage, node.Row, node.EncounterRoomRow, node.RewardRoomRow);

        FlushRun(player, notify: false);
        await ChangeArea(player, new PendingTransfer(floorInfo.AreaHash, 0, New: isNewChoice, AtSpawn: true),
            $"Enter Sanctum Floor {node.Floor + 1} Stage {node.Stage + 1}: {node.DisplayName} (new={isNewChoice})");
    }

    public async Task EnterBeyond(Player player, SanctumRun run)
    {
        if (SanctumTables.BeyondAreaHash == 0) return;
        run.CurrentFloor = SanctumRun.FloorCount;
        run.CurrentStage = 0;
        run.CurrentRow = 0;
        run.CurrentRoomCleared = false;
        SaveRun(player, run);

        await ChangeArea(player, new PendingTransfer(SanctumTables.BeyondAreaHash, 0, New: true, AtSpawn: true),
            "Enter Beyond (Lycia, Herald of the Scourge)");
    }

    internal static Task ReturnToFoyer(Player player, string reason) =>
        ChangeArea(player, new PendingTransfer(SanctumTables.FoyerAreaHash, 0, false, AtSpawn: true), reason);

    static void RevealAhead(SanctumRun run, int floorIdx, int fromStage, int depth)
    {
        if (floorIdx < 0 || floorIdx >= run.Floors.Count
            || run.HasHideRoomAll || run.HasEffect("AfflictionHideRoomAll")) return;
        var floor = run.Floors[floorIdx];
        for (int s = fromStage; s <= Math.Min(floor.Stages.Count - 1, fromStage + depth); s++)
            foreach (var n in floor.Stages[s])
                n.Revealed = true;
    }

    /// <summary>
    /// Extracts exact world-grid coordinates for spawners, bosses, chests, encounter exit door, reward object,
    /// reward Return Portal, and reward Next-Room Door directly from the generated <c>ServerLevels.Level</c>.
    /// </summary>
    const string BeyondTransitionModel = "Ossuary_Part2_transition";
    const string BeyondTransitionType = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumLyciaRewardTransition";

    static bool IsBeyondLink(PlacedExit e) =>
e.Object.Type == BeyondTransitionType || e.Object.Model.Contains(BeyondTransitionModel, StringComparison.OrdinalIgnoreCase)
        || (e.FeatureWorldArea >= 0 && e.FeatureWorldArea == SanctumTables.BeyondWorldAreaRow);

    static RoomSpots ExtractRoomSpots(Player player)
    {
        var spots = new RoomSpots();
        var level = player.Layout.Level;
        if (level is null) return spots;

        // Separate encounter vs reward rooms by placed bounding boxes and .arm path.
        var rewardRects = new List<(int X0, int Y0, int X1, int Y1)>();
        var encounterExits = new List<PlacedExit>();
        var rewardExits = new List<PlacedExit>();
        var rewardTelepads = new List<(int X, int Y, float Angle)>();
        (int X, int Y, float Angle)? rewardEntrancePt = null;
        (int X, int Y, float Angle)? encounterTelepadPt = null;

        foreach (var record in level.Records)
        {
            foreach (var room in record.Rooms)
            {
                if (room.Orientation is < 0 or > 7) continue;
                bool isReward = room.Room.Path.Contains("/reward/", StringComparison.OrdinalIgnoreCase);
                int w = room.Room.Width * 23;
                int h = room.Room.Height * 23;
                int rx0 = room.X * 23;
                int ry0 = room.Y * 23;
                if (isReward)
                    rewardRects.Add((rx0 - 23, ry0 - 23, rx0 + w + 23, ry0 + h + 23));

                foreach (var p in room.Room.Points)
                {
                    var (mx, my) = Orientation.Map(room.Orientation, (int)p.X, (int)p.Y, w, h);
                    int wx = rx0 + mx;
                    int wy = ry0 + my;
                    string pn = p.Name;

                    if (isReward)
                    {
                        if (pn.Equals("entrance", StringComparison.OrdinalIgnoreCase))
                            rewardEntrancePt ??= (wx, wy, p.Angle);
                        else if (pn.Equals("telepad", StringComparison.OrdinalIgnoreCase))
                            rewardTelepads.Add((wx, wy, p.Angle));
                        else if (pn.Contains("SanctumMajorChest", StringComparison.OrdinalIgnoreCase))
                            spots.RewardMajorChests.Add((wx, wy, p.Angle));
                        else if (pn.Equals("deferral_chest", StringComparison.OrdinalIgnoreCase))
                            spots.RewardAnchorSpot ??= (wx, wy, p.Angle);
                    }
                    else
                    {
                        if (pn.StartsWith("Metadata/Monsters/LeagueSanctum/Boss/", StringComparison.OrdinalIgnoreCase))
                            spots.BossPoints.Add((wx, wy, pn));
                        else if (pn.StartsWith("Metadata/Monsters/LeagueSanctum/Guards/", StringComparison.OrdinalIgnoreCase))
                            spots.GuardPoints.Add((wx, wy, pn));
                        else if (pn.StartsWith("monstergroup::SanctumGuard", StringComparison.OrdinalIgnoreCase)
                            || pn.StartsWith("monstergroup::SanctumGuar", StringComparison.OrdinalIgnoreCase))
                            spots.GuardPoints.Add((wx, wy, null));
                        else if (pn.Equals("sanctum-crypt-asylum-1", StringComparison.OrdinalIgnoreCase)
                            || pn.StartsWith("monstergroup::SanctumFodder", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("/Fodder/", StringComparison.OrdinalIgnoreCase))
                            spots.FodderPoints.Add((wx, wy));
                        else if (pn.Contains("SanctumModerateChest", StringComparison.OrdinalIgnoreCase))
                            spots.EncounterChests.Add((wx, wy, p.Angle));
                        else if (pn.Equals("telepad", StringComparison.OrdinalIgnoreCase) || pn.Equals("entrance", StringComparison.OrdinalIgnoreCase))
                            encounterTelepadPt ??= (wx, wy, p.Angle);
                    }
                }
            }
        }

        bool InRewardRoom(int x, int y) =>
            rewardRects.Any(r => x >= r.X0 && x <= r.X1 && y >= r.Y0 && y <= r.Y1);

        // Scan RoomObjects for spawners, fountains, merchant, deal, deferral, return portal, prox goal.
        foreach (var o in level.RoomObjects)
        {
            string t = o.Type;
            bool inRew = InRewardRoom(o.X, o.Y);

            if (t.Contains("SanctumReturnPortal", StringComparison.OrdinalIgnoreCase))
            {
                if (inRew || spots.RewardReturnPortalSpot is null)
                    spots.RewardReturnPortalSpot = (o.X, o.Y, o.Rotation);
            }
            else if (t.Contains("SanctumDeferralObject", StringComparison.OrdinalIgnoreCase))
            {
                spots.DeferralSpots.Add((o.X, o.Y, o.Rotation));
                spots.RewardAnchorSpot ??= (o.X, o.Y, o.Rotation);
            }
            else if (t.Contains("SanctumFountain", StringComparison.OrdinalIgnoreCase)
                || t.Contains("SanctumNPCMerchant", StringComparison.OrdinalIgnoreCase)
                || t.Contains("SanctumDealObject", StringComparison.OrdinalIgnoreCase)
                || t.Contains("SanctumGoldConverter", StringComparison.OrdinalIgnoreCase))
            {
                spots.RewardAnchorSpot ??= (o.X, o.Y, o.Rotation);
            }
            else if (t.Contains("SanctumProxGoal", StringComparison.OrdinalIgnoreCase))
            {
                spots.EncounterExitDoor ??= (o.X, o.Y, o.Rotation);
            }
            else if (!inRew && t.Contains("SanctumSpawner", StringComparison.OrdinalIgnoreCase))
            {
                if (t.Contains("Fodder", StringComparison.OrdinalIgnoreCase))
                    spots.FodderPoints.Add((o.X, o.Y));
                else
                    spots.GuardPoints.Add((o.X, o.Y, null));
            }
        }

        // Scan Exits (templar_oriathsquare_transition_v01_01_area_transition.ao & SanctumPortal.ao).
        foreach (var e in level.Exits)
        {
            if (IsBeyondLink(e))
            {
                spots.BeyondTransition ??= e.Object;
                continue;
            }
            bool isPortal = e.Object.Model.Contains("SanctumPortal", StringComparison.OrdinalIgnoreCase)
                || e.Object.Type.Contains("SanctumReturnPortal", StringComparison.OrdinalIgnoreCase);
            bool isRewRoom = (e.Room?.Contains("reward_", StringComparison.OrdinalIgnoreCase) ?? false)
                || InRewardRoom(e.Object.X, e.Object.Y);

            if (isPortal)
            {
                if (isRewRoom)
                    spots.RewardReturnPortalSpot ??= (e.Object.X, e.Object.Y, e.Object.Rotation);
                continue;
            }

            if (isRewRoom)
                rewardExits.Add(e);
            else
                encounterExits.Add(e);
        }

        // Encounter exit door: exact transition object in encounter room (fallback to telepad / ProxGoal).
        if (encounterExits.Count > 0)
        {
            // The room's own entrance is also an encounter transition (Holy Trials: (705, 195) beside the (695, 190)
            // arrival); the exit is the one farthest from where the player arrives.
            var arrival = (player.Layout.SpawnX, player.Layout.SpawnY);
            var exit = encounterExits
                .OrderByDescending(e => DistSq(e.Object.X, e.Object.Y, arrival.Item1, arrival.Item2))
                .First();
            var ex = exit.Object;
            spots.EncounterExitDoor = (ex.X, ex.Y, ex.Rotation);
            spots.ExitTransition = exit.Object;
        }
        else if (encounterTelepadPt is { } tp)
        {
            spots.EncounterExitDoor ??= tp;
        }

        // Reward room has two transitions: Arrival (from encounter room, near entrance/ReturnPortal) and Next-Room Door (exit archway).
        if (rewardExits.Count >= 2)
        {
            var refPt = rewardEntrancePt ?? spots.RewardReturnPortalSpot;
            if (refPt is { } rp)
            {
                var ordered = rewardExits.OrderBy(e => DistSq(e.Object.X, e.Object.Y, rp.X, rp.Y)).ToArray();
                spots.RewardArrivalSpot = (ordered[0].Object.X, ordered[0].Object.Y, ordered[0].Object.Rotation);
                spots.RewardNextRoomDoorSpot = (ordered[^1].Object.X, ordered[^1].Object.Y, ordered[^1].Object.Rotation);
                spots.NextTransition = ordered[^1].Object;
            }
            else
            {
                spots.RewardArrivalSpot = (rewardExits[0].Object.X, rewardExits[0].Object.Y, rewardExits[0].Object.Rotation);
                spots.RewardNextRoomDoorSpot = (rewardExits[^1].Object.X, rewardExits[^1].Object.Y, rewardExits[^1].Object.Rotation);
                spots.NextTransition = rewardExits[^1].Object;
            }
        }
        else if (rewardExits.Count == 1)
        {
            var ex = rewardExits[0].Object;
            spots.RewardArrivalSpot = rewardEntrancePt ?? (ex.X, ex.Y, ex.Rotation);
            spots.RewardNextRoomDoorSpot = (ex.X, ex.Y, ex.Rotation);
            spots.NextTransition = rewardExits[0].Object;
        }
        else if (rewardTelepads.Count > 0)
        {
            spots.RewardArrivalSpot = rewardEntrancePt ?? rewardTelepads[0];
            spots.RewardNextRoomDoorSpot = rewardTelepads[^1];
        }

        spots.BeyondTransition ??= level.Objects.Concat(level.TileQuestObjects).FirstOrDefault(o =>
            o.Type == BeyondTransitionType || o.Model.Contains(BeyondTransitionModel, StringComparison.OrdinalIgnoreCase));

        // Fallback RewardAnchorSpot to midpoint between arrival & next door inside the reward room.
        if (spots.RewardAnchorSpot is null && spots.RewardArrivalSpot is { } a && spots.RewardNextRoomDoorSpot is { } b)
            spots.RewardAnchorSpot = ((a.X + b.X) / 2, (a.Y + b.Y) / 2, 0f);

        return spots;
    }

    static long DistSq(int ax, int ay, int bx, int by)
    {
        long dx = ax - bx, dy = ay - by;
        return dx * dx + dy * dy;
    }

    /// <summary>Populates a Sanctum floor room or Beyond arena with its 3.29 enemies and bosses at exact <c>.arm</c> positions.</summary>
    public async Task EnsureRoomPopulated(Player player)
    {
        ushort hash = player.Layout.Hash;
        if (!SanctumTables.IsSanctumCombatArea(hash)) return;

        var run = LoadRun(player);
        if (run is null || !run.Active) return;

        var session = _sessions.GetOrCreateValue(player.Instance);
        lock (session.StepGate)
        {
            if (session.Spawned || session.Cleared) return;
            session.Owner = player;
            session.Spawned = true;
        }

        bool isBeyond = SanctumTables.BeyondAreaHash != 0 && hash == SanctumTables.BeyondAreaHash;
        session.IsBeyond = isBeyond;
        session.Spots = ExtractRoomSpots(player);

        var rng = Random.Shared;
        int level = Math.Clamp(run.AreaLevel, 68, 83);
        var spawn = (player.Layout.SpawnX, player.Layout.SpawnY);

        if (isBeyond)
        {
            session.Floor = SanctumRun.FloorCount;
            session.EncounterType = SanctumTables.RoomBoss;
            await SpawnBeyondLycia(player, session, level, spawn);
            return;
        }

        var node = run.CurrentNode();
        session.Floor = node?.Floor ?? (SanctumTables.FloorOfArea(hash)?.Index ?? 0);
        session.Stage = node?.Stage ?? 0;
        session.Row = node?.Row ?? 0;
        session.EncounterType = node?.EncounterType ?? SanctumTables.RoomArena;
        session.RewardType = node?.RewardType ?? SanctumTables.RewardFountain;
        session.RewardUsed = run.CurrentRewardClaimed;
        session.IsExploreObjective = IsExploreRoom(session.EncounterType) && session.Spots.EncounterExitDoor is not null;

        // Resuming an already-cleared room after relog / instance eviction must never re-spawn enemies,
        // bosses, or encounter chests (which would allow infinite Floor 4 Boss Relic / Resolve farming).
        if (run.CurrentRoomCleared)
        {
            lock (session.StepGate) session.Cleared = true;
            bool isFloor4Boss = session.EncounterType == SanctumTables.RoomBoss && session.Floor == SanctumRun.FloorCount - 1;
            if (isFloor4Boss)
            {
                var bossStart = session.Spots.BossPoints.Count > 0
                    ? player.Layout.Near((session.Spots.BossPoints[0].X, session.Spots.BossPoints[0].Y))
                    : default;
                session.LyciaPlatform = ResolveLyciaPlatform(player, session, bossStart);
            }
            bool lyciaRoom = isFloor4Boss && session.Spots.BeyondTransition is not null && SanctumTables.BeyondAreaHash != 0;
            if (!lyciaRoom) await SpawnEncounterExitDoor(player, session, spawn);
            await SpawnRewardReturnAndNextDoor(player, session, spawn, isFloor4Boss: isFloor4Boss);
            Console.WriteLine($"[sanctum] resumed cleared Floor {session.Floor + 1} Stage {session.Stage + 1} ({node?.DisplayName}) without re-spawning encounter");
            return;
        }

        await SpawnFloorEncounter(player, session, level, spawn, rng);
        await Traps.Populate(player, run, level, [.. session.Spots.FodderPoints.Select(p => (p.X, p.Y))], spawn);
        if (session.LyciaId != 0) BeginLycia(player, session);
        // "Find the exit": the room's monsters are optional; reaching the exit (OnTick) clears the room.
        if (session.IsExploreObjective) session.ObjectiveMonsters.Clear();

        // Spawn Moderate Aureus Chests at their exact encounter .arm coordinates.
        foreach (var ch in session.Spots.EncounterChests)
        {
            var pos = player.Layout.Near((ch.X, ch.Y));
            uint cid = await SpawnSanctumObject(player, SanctumTables.ModerateChestObjectId, pos.X, pos.Y, ch.Angle, "Aureus Chest");
            if (cid != 0)
            {
                session.TreasureChestIds.Add(cid);
                session.TreasureChests[cid] = (pos.X, pos.Y, ch.Angle, SanctumTables.ModerateChestObjectId);
            }
        }

        Console.WriteLine(
            $"[sanctum] populated Floor {session.Floor + 1} Stage {session.Stage + 1} ({node?.DisplayName}): " +
            $"{session.ObjectiveMonsters.Count} objective(s) | spots(boss={session.Spots.BossPoints.Count}, guard={session.Spots.GuardPoints.Count}, fodder={session.Spots.FodderPoints.Count}, " +
            $"exit={session.Spots.EncounterExitDoor?.X},{session.Spots.EncounterExitDoor?.Y}, rewArr={session.Spots.RewardArrivalSpot?.X},{session.Spots.RewardArrivalSpot?.Y}, " +
            $"rewAnchor={session.Spots.RewardAnchorSpot?.X},{session.Spots.RewardAnchorSpot?.Y}, nextDoor={session.Spots.RewardNextRoomDoorSpot?.X},{session.Spots.RewardNextRoomDoorSpot?.Y})");
    }

    public Task OnAreaPopulated(AreaPopulated area) => EnsureRoomPopulated(area.Player);

    /// <summary>
    /// Sanctum bosses (SanctumBossBase) define the shared state "active": created with 0 their client block runs
    /// DisableRendering (Xenathar stayed invisible), with 1 EnableRendering, so they are created active and play their
    /// Actor basic_action (Xenathar's "Emerge" walk-out) where the player sees it.
    /// </summary>
    static Func<MonsterObject, MonsterObject> ActiveOnCreate(MonsterCatalog.Variety variety) => o =>
        (o.StateMachine ?? variety.StateMachine) is { } sm && sm.IndexOf("active") >= 0 ? o with { StateMachine = sm.Set("active", 1) } : o;

    /// <summary>BuffDefinitions #7 god_mode ("Invulnerability"): the client's invulnerable look on a boss.</summary>
    const ushort InvulnerabilityBuffRow = 7;
    /// <summary>Seconds Beyond Lycia stays immune while she emerges.</summary>
    const double BeyondGraceSeconds = 5.0;

    static async Task SetMonsterStates(Player player, uint id, params (string Name, int Value)[] changes)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var monster) || monster.States is not { } current || monster.Variety is not { } variety) return;
        foreach (var (name, value) in changes)
            if (current.IndexOf(name) >= 0) current = current.Set(name, value);
        monster.States = current;
        int comp = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (comp < 0 || monster.Asleep) return;
        await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)comp, current), $"0x02bc Sanctum boss 0x{id:x} states");
    }

    async Task EndBossGrace(Player player, RoomSession session)
    {
        uint id;
        // Every player's tick may get here: one ends the grace.
        lock (session.StepGate)
        {
            id = session.GraceBossId;
            session.GraceBossId = 0;
        }
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var boss) || boss.Dead) return;
        boss.EntranceGrace = false;
        player.Area.Buffs.Clear(id, InvulnerabilityBuffRow, id);
    }

    const string LyciaAltarType = "Metadata/MiscellaneousObjects/Descendancy/LyciaDescensionObject";
    const string LyciaBossId = "Metadata/Monsters/LeagueSanctum/Boss/LyciaBoss";
    /// <summary>encounter_boss_1_1.arm: LyciaArenaCentre (439, 183) less LyciaBoss (217, 449).</summary>
    static readonly (int X, int Y) LyciaToArenaCentre = (222, -266);
    const string LyciaGargoyleId = "Metadata/Monsters/LeagueSanctum/Fodder/GargoyleMediumEmerge_";
    const int LyciaGargoyles = 8;
    const double LyciaGargoyleClear = 60;

    /// <summary>The corridor's gargoyles: encounter_boss_1_1.arm sets GargoyleMediumEmerge_ along it (they rise from the
    /// floor as the player comes); up to <see cref="LyciaGargoyles"/> of those past the first area, spread along it.</summary>
    async Task SpawnLyciaGargoyles(Player player, RoomSession session, SanctumRun? run, int level)
    {
        if (Monsters.Find(LyciaGargoyleId) is not { } gargoyle || !player.Area.Monsters.TryGetValue(session.LyciaId, out var lycia)) return;
        var start = lycia.Walk.Position(AreaTime(player));
        var along = session.Spots.FodderPoints
            .Where(p => Math.Sqrt(DistSq(p.X, p.Y, start.X, start.Y)) > LyciaGargoyleClear)
            .OrderBy(p => DistSq(p.X, p.Y, start.X, start.Y))
            .ToList();
        int count = Math.Min(LyciaGargoyles, along.Count);
        for (int i = 0; i < count; i++)
        {
            var spot = along[count == along.Count ? i : (int)((long)i * along.Count / count)];
            await SpawnRoomMonster(player, run, gargoyle, level, MonsterRarity.Normal, player.Layout.Near(spot));
        }
    }

    /// <summary>
    /// Lycia, Unholy Heretic's room, in three steps:
    /// <list type="number">
    /// <item>The first area: blood shuts the corridor (<see cref="SanctumTraps.LockArena"/>) and she cannot fall below
    /// half her life (a <see cref="LifePhaseGate"/> at 50%).</item>
    /// <item>At half she turns untouchable, says her escape line (NPCTextAudio LyciaCombatEscapeRandom), vanishes (her
    /// SanctumBossBase state "active" 0: DisableRendering) and waits on the platform by the Beyond doorway; the blood drains
    /// and the corridor's traps are the way on.</item>
    /// <item>When the player comes near she shows again, says her transformation line (LyciaCombatTransformationRandom)
    /// and plays her stance change, then can be harmed. Her death clears the room, which opens the Beyond doorway.</item>
    /// </list>
    /// </summary>
    const ushort LyciaSpeakerRow = 567;                     // NPCs: Metadata/Monsters/LeagueSanctum/Boss/LyciaBoss
    const ushort LyciaEscapeLine = 14307, LyciaPlatformLine = 14308;
    const double LyciaArenaRadius = 35, LyciaApproachRadius = 40, LyciaVanishSeconds = 2.0, LyciaRevealSeconds = 3.0;

    (int X, int Y) ResolveLyciaPlatform(Player player, RoomSession session, (int X, int Y) start)
    {
        // The platform: the room's arena centre (encounter_boss_1_1.arm's LyciaArenaCentre, the middle of the platform by
        // the Beyond end); without it, between the Beyond doorway and the corridor's end.
        var marker = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type.Contains("LyciaArenaCentre", StringComparison.OrdinalIgnoreCase));
        if (marker is not null)
            return player.Layout.Near((marker.X, marker.Y));
        if (start != default)
            // The marker is a server-only object the level may leave out: in the .arm it stands (+222, -266) from
            // Lycia's own placement (217, 449 -> 439, 183).
            return player.Layout.Near((start.X + LyciaToArenaCentre.X, start.Y + LyciaToArenaCentre.Y));
        if (session.Spots.BeyondTransition is { } t)
        {
            var link = (t.X, t.Y);
            var end = Traps.CorridorEnd(player, link) ?? link;
            return player.Layout.Near((link.X + (end.X - link.X) * 2 / 5, link.Y + (end.Y - link.Y) * 2 / 5));
        }
        return default;
    }

    void BeginLycia(Player player, RoomSession session)
    {
        if (!player.Area.Monsters.TryGetValue(session.LyciaId, out var lycia)) return;
        lycia.LifePhases ??= new LifePhaseGate([50, 1]);
        var start = lycia.Walk.Position(AreaTime(player));
        Traps.LockArena(player, start, LyciaArenaRadius);
        session.LyciaPlatform = ResolveLyciaPlatform(player, session, start);
    }

    /// <summary>Lycia's next step. Every player in her room ticks it (any of them may reach her platform): the stage
    /// changes under the session's gate, so each step starts once.</summary>
    void StepLycia(Player player, RoomSession session)
    {
        if (!player.Area.Monsters.TryGetValue(session.LyciaId, out var lycia) || lycia.Dead || lycia.Life == 0)
        {
            session.LyciaId = 0;
            return;
        }
        Func<Task>? step = null;
        string what = "";
        var at = player.Walk.Position(AreaTime(player));
        lock (session.StepGate)
        {
            if (session.LyciaMoving) return;
            if (session.LyciaStage == 0 && lycia.LifePhases is { } half && half.Begin(lycia.Life, lycia.MaxLife))
            {
                session.LyciaStage = 1;
                (step, what) = (() => LyciaEscape(player, session, lycia), "LyciaEscape");
            }
            else if (session.LyciaStage == 2 && lycia.LifePhases is { } last && last.Begin(lycia.Life, lycia.MaxLife))
            {
                session.LyciaStage = 3;
                (step, what) = (() => LyciaTransforms(player, session, lycia), "LyciaTransforms");
            }
            else if (session.LyciaStage == 1
                && Math.Sqrt(DistSq(at.X, at.Y, session.LyciaPlatform.X, session.LyciaPlatform.Y)) <= LyciaApproachRadius)
            {
                session.LyciaStage = 2;
                (step, what) = (() => LyciaReveal(player, session, lycia), "LyciaReveal");
            }
            if (step is null) return;
            session.LyciaMoving = true;
        }
        Observe(step(), what);
    }

    async Task LyciaEscape(Player player, RoomSession session, SpawnedMonster lycia)
    {
        uint id = session.LyciaId;
        try
        {
            player.Area.Buffs.Set(id, new(InvulnerabilityBuffRow, id));
            await Send(player, InstanceNpcs.TextAudio(id, LyciaSpeakerRow, LyciaEscapeLine), "0x01c7 Lycia escape line");
            await AreaDelay(player, LyciaVanishSeconds);
            if (lycia.Dead || player.Closed || player.LeavingArea) return;
            await SetMonsterStates(player, id, ("active", 0));
            lycia.Aggro = false;
            var to = session.LyciaPlatform;
            lycia.Walk.Teleport(to.X, to.Y, AreaTime(player));
            await SendWorldRecord(player, id, InstanceProtocol.Teleport(id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                $"[Lycia] waits at ({to.X}, {to.Y}) (arena centre marker {(player.Layout.Level?.RoomObjects.Any(o => o.Type.Contains("LyciaArenaCentre", StringComparison.OrdinalIgnoreCase)) == true ? "found" : "from her placement")})");
            Traps.ReleaseArena(player);
        }
        finally { session.LyciaMoving = false; }
    }

    /// <summary>Lycia beaten on her platform (retail): she cannot die here. Untouchable, she says her transformation
    /// lines (LyciaCombatTransformation2, LyciaCombatTransformRepeat7: "Beidat, take my flesh!"), changes stance, and flies
    /// off (her SanctumBossBase "active" 0, then out of the fight with no death or drops); the room clears, which opens the
    /// Beyond portal on the platform.</summary>
    async Task LyciaTransforms(Player player, RoomSession session, SpawnedMonster lycia)
    {
        uint id = session.LyciaId;
        try
        {
            player.Area.Buffs.Set(id, new(InvulnerabilityBuffRow, id));
            var at = lycia.Walk.Position(AreaTime(player));
            await Send(player, InstanceNpcs.TextAudio(id, LyciaSpeakerRow, LyciaTransformLine), "0x01c7 Lycia transformation line");
            await AreaDelay(player, LyciaTransformLineSeconds);
            if (player.Closed || player.LeavingArea) return;
            await Send(player, InstanceNpcs.TextAudio(id, LyciaSpeakerRow, LyciaFleshLine), "0x01c7 Lycia flesh line");
            if (global::Game.SkillsFor(player).ActionSkillId("ChangeToStance4") is { } stance)
                await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, stance,
                    player.NextActionSequence(), 0x0800, id), "[Lycia] transformation");
            await AreaDelay(player, LyciaFlyAwaySeconds);
            if (player.Closed || player.LeavingArea) return;
            await SetMonsterStates(player, id, ("active", 0));
            using (ProjectileMutation(player))
            {
                lycia.Dead = true;
                lycia.Aggro = false;
                lycia.Life = 0;
                lycia.ActionGeneration++;
                player.Area.Monsters.Remove(id);
            }
            await SendWorldRemoval(player, id, $"[Lycia] flies away (0x{id:x})");
            await SendRemainingMonsters(player);
            session.ObjectiveMonsters.Remove(id);
            session.LyciaId = 0;
            if (LoadRun(player) is { } run) await ClearRoom(player, run, session, at, Random.Shared);
        }
        finally { session.LyciaMoving = false; }
    }

    const ushort LyciaTransformLine = 14309, LyciaFleshLine = 14355;

    /// <summary>Back on Lycia's platform after Beyond: "Stairs" at the bottom of her steps (where the room's own
    /// transition is) lead to her room's reward room, with the End of Floor and End of Sanctum chests and the portal
    /// back to the Forbidden Sanctum.</summary>
    async Task OpenSanctumRewards(Player player, RoomSession session)
    {
        session.SanctumRewardsOut = true;
        await SpawnLyciaAltar(player, session, player.Walk.Position(AreaTime(player)));
        var spots = session.Spots;
        if (spots.RewardArrivalSpot is null) return;
        if (spots.BeyondTransition is { } link)
        {
            var pos = player.Layout.Near((link.X, link.Y));
            session.EncounterExitDoorPos = pos;
            session.EncounterExitDoorId = await SpawnSanctumDoor(player, link, pos, player.Layout.Hash, SanctumTables.StairsLabelHash, "Sanctum Stairs");
        }
        else await SpawnEncounterExitDoor(player, session, (spots.RewardArrivalSpot.Value.X, spots.RewardArrivalSpot.Value.Y));

        // reward_final_01.arm: the "Sanctum Offers" chest at its deferral_chest (both End of Floor and End of Sanctum
        // rewards, no Templar Hoard) and the Gilded Font at its SanctumGoldConverter.
        var anchor = spots.RewardAnchorSpot ?? (spots.RewardArrivalSpot.Value.X + 10, spots.RewardArrivalSpot.Value.Y, 0f);
        var c1 = player.Layout.Near((anchor.X, anchor.Y));
        session.FinalRewardChestId = await SpawnSanctumObject(player, SanctumTables.FloorFinalRewardChestId, c1.X, c1.Y, anchor.Angle, "Sanctum Final Reward Chest");
        session.TreasureChests[session.FinalRewardChestId] = (c1.X, c1.Y, anchor.Angle, SanctumTables.FloorFinalRewardChestId);
        var arrival = spots.RewardArrivalSpot.Value;
        var font = player.Layout.Level?.RoomObjects
            .Where(o => o.Type.EndsWith("/SanctumGoldConverter", StringComparison.Ordinal))
            .MinBy(o => DistSq(o.X, o.Y, arrival.X, arrival.Y));
        var fontAt = font is not null ? player.Layout.Near((font.X, font.Y)) : player.Layout.Near((anchor.X - 14, anchor.Y - 14));
        session.GoldFontPos = fontAt;
        session.GoldFontId = await SpawnSanctumObject(player, SanctumTables.GoldConverterObjectId, fontAt.X, fontAt.Y, font?.Rotation ?? 0,
            "Gilded Font", model: string.IsNullOrEmpty(font?.Model) ? SanctumTables.GoldConverterModel : font!.Model);
        if (session.ReturnPortalId == 0)
        {
            var portalRaw = spots.RewardReturnPortalSpot ?? (anchor.X - 12, anchor.Y, 0f);
            var portalPos = player.Layout.Near((portalRaw.X, portalRaw.Y));
            session.ReturnPortalPos = portalPos;
            session.ReturnPortalId = await SpawnSanctumPortal(player, portalPos, portalRaw.Angle, SanctumTables.FoyerAreaHash,
                SanctumTables.PortalLabelHash, "Sanctum Return Portal");
        }
    }
    const double LyciaTransformLineSeconds = 4.0, LyciaFlyAwaySeconds = 2.5;

    /// <summary>The Beyond portal: on the platform's top-left corner (the grid's -x from its centre; on screen up and
    /// to the left).</summary>
    const int BeyondPortalOffset = 22;

    async Task LyciaReveal(Player player, RoomSession session, SpawnedMonster lycia)
    {
        uint id = session.LyciaId;
        try
        {
            await SetMonsterStates(player, id, ("active", 1));
            await Send(player, InstanceNpcs.TextAudio(id, LyciaSpeakerRow, LyciaPlatformLine), "0x01c7 Lycia platform line");
            if (global::Game.SkillsFor(player).ActionSkillId("ChangeToStance3") is { } stance)
            {
                var at = lycia.Walk.Position(AreaTime(player));
                await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, stance,
                    player.NextActionSequence(), 0x0800, id), "[Lycia] stance change");
            }
            await AreaDelay(player, LyciaRevealSeconds);
            if (lycia.Dead || player.Closed || player.LeavingArea) return;
            lycia.LifePhases?.Finish();
            player.Area.Buffs.Clear(id, InvulnerabilityBuffRow, id);
            lycia.Aggro = true;
        }
        finally { session.LyciaMoving = false; }
    }

    async Task SpawnBeyondLycia(Player player, RoomSession session, int level, (int X, int Y) spawn)
    {
        var bossSpot = session.Spots.BossPoints.Count > 0
            ? player.Layout.Near((session.Spots.BossPoints[0].X, session.Spots.BossPoints[0].Y))
            : WorldOf(player).FindOpenSpot(spawn, minRadius: 28, maxRadius: 85) ?? (spawn.X + 40, spawn.Y);
        var variety = Monsters.Find(SanctumTables.LyciaTrueFormBossId);
        if (variety is not null)
        {
            // Of what the run does to monsters only the Relics' modifiers are put on her.
            var relics = new Dictionary<uint, int>();
            if (LoadRun(player) is { } run)
            {
                if (SanctumCombat.DamageTakenPct(run, variety.Id) is int taken and not 0) relics[Stat.BaseDamageTakenPlusPct] = taken;
                foreach (uint stat in new[] { Stat.MapLycia2DamagePlusPctFinal, Stat.MapLycia2DamageTakenPlusPctFinal })
                    if (SanctumRelics.UniqueRelicStat(run.ActiveUniqueRelic, stat) is int value and not 0) relics[stat] = value;
            }
            uint id = await SpawnMonster(player, variety, (byte)level, MonsterRarity.Unique, bossSpot.X, bossSpot.Y, alone: true, shape: ActiveOnCreate(variety),
                extraMods: relics.Count == 0 ? null : new MonsterModSet([], [], new MonsterModEffects(relics)));
            if (id != 0)
            {
                session.ObjectiveMonsters.Add(id);
                // Retail: she rises (Actor basic_action "Emerge") untouchable, with her boss life bar up from the start.
                if (player.Area.Monsters.TryGetValue(id, out var lycia))
                {
                    lycia.EntranceGrace = true;
                    player.Area.Buffs.Set(id, new(InvulnerabilityBuffRow, id));
                    session.GraceBossId = id;
                    session.GraceUntil = AreaTime(player) + BeyondGraceSeconds;
                }
                await SetMonsterStates(player, id, ("boss_life_bar", 1));
            }
        }
    }

    /// <summary>What the run's Boons, Afflictions and Pacts make of a room monster: its rolled mods (Dauntless Pact: a
    /// Rare rolls one more modifier) and the stats on top:
    /// Spiked Shell 50% more and Sanguine Vial 30% less Maximum Life (map_monsters_life_+%, "more"/"less": an increase
    /// that scales with the monster's own), Fiendish Wings (30% attack, cast and movement speed; action speed not slowed
    /// below base), Viscous Ichor (20% reduced Action Speed), Rusted Mallet (always Knockback, increased distance), and the
    /// Relics' increased Damage taken.</summary>
    static (MonsterModSet? Mods, MonsterModSet? Extra) RoomMonsterMods(Player player, MonsterCatalog.Variety variety, int level,
        MonsterRarity rarity, SanctumRun? run)
    {
        if (run is null) return (null, null);
        var stats = new Dictionary<uint, int>();
        // The effect's StatValues[index] (its Stats in the same order), or the fallback when the row has no such value.
        static int Value(string id, int fallback, int index = 0) =>
            SanctumTables.EffectsById.TryGetValue(id, out var e) && e.StatValues.Length > index ? e.StatValues[index] : fallback;
        if (run.HasEffect("AfflictionMonsterDamage")) stats[Stat.MonsterDamagePlusPctFinalFromDeadlyAtlas] = Value("AfflictionMonsterDamage", 50);
        if (run.HasEffect("BoonMonsterDamage")) stats[Stat.MonsterDamagePlusPctFinalFromVitalAtlas] = Value("BoonMonsterDamage", -40);
        if (run.HasEffect("AfflictionMonsterSpeed"))
        {
            int speed = Value("AfflictionMonsterSpeed", 30);
            stats[Stat.AttackSpeedPlusPct] = speed;
            stats[Stat.BaseCastSpeedPlusPct] = speed;
            stats[Stat.BaseMovementVelocityPlusPct] = speed;
            stats[Stat.ActionSpeedCannotBeReducedBelowBase] = 1;
        }
        if (SanctumCombat.DamageTakenPct(run, variety.Id) is int taken and not 0) stats[Stat.BaseDamageTakenPlusPct] = taken;
        if (run.HasEffect("BoonMonsterReducedActionSpeed")) stats[Stat.ActionSpeedMinusPct] = Value("BoonMonsterReducedActionSpeed", 20);
        if (run.HasEffect("AfflictionMonstersKnockback"))
        {
            stats[Stat.GlobalKnockback] = 1;
            stats[Stat.KnockbackDistancePlusPct] = 50;
        }
        double lifeMore = 1;
        if (run.HasEffect("AfflictionMonsterLife")) lifeMore *= 1 + Value("AfflictionMonsterLife", 50) / 100.0;
        if (run.HasEffect("BoonMonsterReducedMaximumLife")) lifeMore *= 1 + Value("BoonMonsterReducedMaximumLife", -30) / 100.0;
        bool extraRareMod = rarity == MonsterRarity.Rare && run.HasEffect("PactRareMonsters");

        MonsterModSet? mods = null;
        if (lifeMore != 1 || extraRareMod)
        {
            var rng = AreaRng(player);
            mods = extraRareMod
                ? MonsterModRolls.Roll(variety, level, rarity, rng, alone: true,
                    count: MonsterModCatalog.AffixCount(rarity, level, rng)
                        // Dauntless Pact: Stats [1027 more Rare Monsters, 16278 additional Modifier], StatValues [50, 1].
                        + Value("PactRareMonsters", 1, index: 1))
                : MonsterModsFor(player, variety, (byte)level, rarity, null, true);
            if (lifeMore != 1)
                stats[Stat.MaximumLifePlusPct] = (int)Math.Round((100 + mods.Effects[Stat.MaximumLifePlusPct]) * (lifeMore - 1));
        }
        return (mods, stats.Count == 0 ? null : new MonsterModSet([], [], new MonsterModEffects(stats)));
    }

    /// <summary>A room monster with <see cref="RoomMonsterMods"/>.</summary>
    static async Task<uint> SpawnRoomMonster(Player player, SanctumRun? run, MonsterCatalog.Variety variety, int level,
        MonsterRarity rarity, (int X, int Y) at, bool boss = false)
    {
        var (mods, extra) = RoomMonsterMods(player, variety, level, rarity, run);
        return boss
            ? await SpawnMonster(player, variety, (byte)level, rarity, at.X, at.Y, alone: true, shape: ActiveOnCreate(variety), mods: mods, extraMods: extra)
            : await SpawnMonster(player, variety, (byte)level, rarity, at.X, at.Y, bulk: true, mods: mods, extraMods: extra);
    }

    /// <summary>The least distance (cells) between two packs, or a pack and a guard.</summary>
    const int PackSeparation = 20;

    async Task SpawnFloorEncounter(Player player, RoomSession session, int level, (int X, int Y) spawn, Random rng)
    {
        int floor = Math.Clamp(session.Floor, 0, SanctumRun.FloorCount - 1);
        var spots = session.Spots;
        var run = LoadRun(player);

        if (session.EncounterType == SanctumTables.RoomBoss)
        {
            var bossIds = SanctumTables.FloorBossIds[floor];
            for (int i = 0; i < bossIds.Length; i++)
            {
                var variety = Monsters.Find(bossIds[i]);
                if (variety is null) continue;
                var raw = spots.BossPoints.Count > i
                    ? (spots.BossPoints[i].X, spots.BossPoints[i].Y)
                    : spots.BossPoints.Count > 0
                        ? (spots.BossPoints[0].X + i * 10, spots.BossPoints[0].Y)
                        : WorldOf(player).FindOpenSpot(spawn, minRadius: 35 + i * 10, maxRadius: 95) ?? (spawn.X + 35 + i * 10, spawn.Y);
                uint id = await SpawnRoomMonster(player, run, variety, level, MonsterRarity.Unique, player.Layout.Near(raw), boss: true);
                if (id != 0) session.ObjectiveMonsters.Add(id);
                if (id != 0 && variety.Id.Equals(LyciaBossId, StringComparison.OrdinalIgnoreCase)) session.LyciaId = id;
            }
            if (session.LyciaId != 0) await SpawnLyciaGargoyles(player, session, run, level);
            return;
        }

        // Order spawners away from player arrival so monsters stand across the room rather than crowding spawn.
        var guardSpots = spots.GuardPoints
            .Where(p => DistSq(p.X, p.Y, spawn.X, spawn.Y) >= 20 * 20)
            .OrderByDescending(p => DistSq(p.X, p.Y, spawn.X, spawn.Y))
            .ToList();
        var fodderSpots = spots.FodderPoints
            .Where(p => DistSq(p.X, p.Y, spawn.X, spawn.Y) >= 18 * 18)
            .ToList();

        if (session.EncounterType == SanctumTables.RoomMiniboss)
        {
            string mbId = SanctumTables.MinibossIds[floor % SanctumTables.MinibossIds.Length];
            if (Monsters.Find(mbId) is { } mbVar)
            {
                (int X, int Y) raw = spots.BossPoints.Count > 0
                    ? (spots.BossPoints[0].X, spots.BossPoints[0].Y)
                    : guardSpots.Count > 0
                        ? (guardSpots[0].X, guardSpots[0].Y)
                        : WorldOf(player).FindOpenSpot(spawn, minRadius: 35, maxRadius: 90) ?? (spawn.X + 35, spawn.Y);
                uint id = await SpawnRoomMonster(player, run, mbVar, level, MonsterRarity.Unique, player.Layout.Near(raw), boss: true);
                if (id != 0) session.ObjectiveMonsters.Add(id);
            }
        }

        // Spawn 3.29 Sanctum Guards on exact .arm Guard / Spawner coordinates.
        int guardTarget = session.EncounterType switch
        {
            SanctumTables.RoomArena => 5 + floor,
            SanctumTables.RoomLair => 4 + floor,
            SanctumTables.RoomMiniboss => 2,
            SanctumTables.RoomGauntlet => 3,
            _ => 4,
        };
        int guardCount = guardSpots.Count > 0 ? Math.Min(Math.Max(guardTarget, Math.Min(guardSpots.Count, 6)), guardSpots.Count) : guardTarget;
        // Dauntless Pact: "50% more Rare Monsters" (the room's one Rare, half the time a second).
        int rares = 1 + (run?.HasEffect("PactRareMonsters") == true && rng.Next(2) == 0 ? 1 : 0);
        // Doubling Pact: "Guards are Twinned".
        int copies = run?.HasEffect("PactTwinnedGuards") == true ? 2 : 1;
        // Where monsters already stand: a pack keeps clear of them (retail packs are spread over the room, not stacked).
        var taken = new List<(int X, int Y)>();
        // A room without guard points puts its guards on the pack points it leaves the packs (from the far end), not on
        // the points the packs then use too.
        var guardFallback = guardSpots.Count == 0
            ? fodderSpots.Skip(Math.Max(0, fodderSpots.Count - guardCount)).Reverse().ToList()
            : [];
        if (guardFallback.Count > 0) fodderSpots = [.. fodderSpots.Take(fodderSpots.Count - guardFallback.Count)];

        for (int i = 0; i < guardCount; i++)
        {
            string? forcedId = i < guardSpots.Count ? guardSpots[i].VarietyId : null;
            string guardId = forcedId ?? SanctumTables.GuardIds[rng.Next(SanctumTables.GuardIds.Length)];
            if (Monsters.Find(guardId) is not { } gVar) continue;

            (int X, int Y) raw = i < guardSpots.Count
                ? (guardSpots[i].X, guardSpots[i].Y)
                : i < guardFallback.Count
                    ? guardFallback[i]
                    : WorldOf(player).FindOpenSpot(spawn, minRadius: 28, maxRadius: 110) ?? (spawn.X + 25 + i * 8, spawn.Y);
            taken.Add(raw);
            var rarity = i < rares ? MonsterRarity.Rare : (rng.Next(100) < 35 ? MonsterRarity.Magic : MonsterRarity.Normal);
            for (int copy = 0; copy < copies; copy++)
            {
                var pos = player.Layout.Near((raw.X + copy * 5, raw.Y + copy * 3));
                uint id = await SpawnRoomMonster(player, run, gVar, level, rarity, pos);
                if (id == 0) continue;
                session.ObjectiveMonsters.Add(id);
                session.Guards.Add(id);
                // Gargoyle Totem: "Guards are accompanied by a Gargoyle".
                if (run?.HasEffect("AfflictionGuardsHavePet") == true && Monsters.Find(GargoyleVariety) is { } gargoyle)
                    await SpawnRoomMonster(player, run, gargoyle, level, MonsterRarity.Normal, player.Layout.Near((pos.X + 6, pos.Y + 6)));
            }
        }

        // Spawn floor-themed Fodder packs on exact .arm Fodder / pack points.
        var fodderPool = SanctumTables.FloorFodderIds[floor];
        int packSites = fodderSpots.Count > 0 ? Math.Min(fodderSpots.Count, 6 + floor) : 4 + floor;
        int placed = 0;
        for (int i = 0; placed < packSites && i < Math.Max(packSites, fodderSpots.Count); i++)
        {
            (int X, int Y) centre = i < fodderSpots.Count
                ? fodderSpots[i]
                : WorldOf(player).FindOpenSpot(spawn, minRadius: 24, maxRadius: 120) ?? (spawn.X + 20 + i * 10, spawn.Y);
            // Packs keep apart from each other and from the guards.
            if (taken.Any(t => DistSq(t.X, t.Y, centre.X, centre.Y) < PackSeparation * PackSeparation)) continue;
            taken.Add(centre);
            placed++;
            int packSize = 2 + rng.Next(2);
            string fId = fodderPool[rng.Next(fodderPool.Length)];
            if (Monsters.Find(fId) is not { } fVar) continue;
            // The pack around its point, a ring 6-10 cells out at even angles from a random start.
            double start = rng.NextDouble() * Math.PI * 2;
            for (int k = 0; k < packSize; k++)
            {
                double angle = start + k * Math.PI * 2 / packSize, r = 6 + rng.NextDouble() * 4;
                await SpawnRoomMonster(player, run, fVar, level, MonsterRarity.Normal,
                    player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * r), centre.Y + (int)Math.Round(Math.Sin(angle) * r))));
            }
        }
    }

    public async Task OnPlayerEntered(Player player)
    {
        if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return;
        if (SessionOf(player) is { } existing && !existing.OwnsRun(player))
        {
            if (RunOwner(player) is { } owner && LoadRun(owner) is { } shared)
                await SanctumWire.SyncCombatHud(player, shared, includeFloorMap: true);
            return;
        }
        var run = LoadRun(player);
        if (run is { Completed: true } && SessionOf(player) is { IsBeyond: false, SanctumRewardsOut: false } done
            && run.LyciaRoomInstance != 0 && player.InstanceNumber == run.LyciaRoomInstance)
        {
            await OpenSanctumRewards(player, done);
            return;
        }
        if (run is null || !run.Active) return;

        await EnsureRoomPopulated(player);
        var session = SessionOf(player);
        if (session is not null && session.OwnsRun(player))
        {
            List<(uint Id, string Variety, (int X, int Y) At)>? pending;
            lock (session.StepGate)
            {
                session.Owner = player;
                pending = session.PendingKills;
                session.PendingKills = null;
            }
            if (pending is not null)
                foreach (var kill in pending)
                    if (run.Active && !session.Failed)
                        await CreditKill(player, run, session, kill.Id, kill.Variety, kill.At);
        }
        if (session is { Cleared: true } && !run.CurrentRoomCleared)
        {
            run.CurrentRoomCleared = true;
            SaveRun(player, run);
        }
        SanctumCombat.TickAegis(player, run, AreaTime(player));
        // Musty Wine: "At the start of each room, a random Shrine effect is applied to you".
        if (session is { Cleared: false, ShrineGiven: false } && !run.IsInBeyond && run.HasEffect("BoonRandomShrineOnEnteringRoom"))
        {
            session.ShrineGiven = true;
            await GameServer.Modules.Shrines.ShrineManager.GrantRandomShrine(player, ShrineCatalog.Standard, MustyWineShrineSeconds,
                new GameServer.Modules.Shrines.ShrineContext(player, AreaTime(player)));
        }

        // Immediately sync the native Sanctum HUD and floor state silently (never auto-pop SanctumMapWindow on entry!).
        await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: false);

    }

    /// <summary>The run's owner in its rooms: the Resolve panel shows its Aureus counter (the container at +0x2b8) only
    /// when the player holds IsMapOwner (QuestFlags HASH32 0xbd0b7d78, tested by 0x1421728d0 when the panel finds the
    /// SanctumRules ruleset, 0x14062d5c8; live trace 2026-11-30).</summary>
    const string MapOwnerFlag = "IsMapOwner";

    static readonly string[] ExploreEnteredFlag = ["Sanctum-ExploreEntered", MapOwnerFlag];
    static readonly string[] ExploreCompletedFlag = ["Sanctum-ExploreCompleted", MapOwnerFlag];
    static readonly string[] KillMonstersEnteredFlag = ["Sanctum-KillMonstersEntered", MapOwnerFlag];
    static readonly string[] KillMonstersCompletedFlag = ["Sanctum-KillMonstersCompleted", MapOwnerFlag];
    static readonly string[] KillBossEnteredFlag = ["Sanctum-KillBossEntered", MapOwnerFlag];
    static readonly string[] KillBossCompletedFlag = ["Sanctum-KillBossCompleted", MapOwnerFlag];
    static readonly string[] KillFloorBossEnteredFlag = ["Sanctum-KillFloorBossEntered", MapOwnerFlag];
    static readonly string[] KillFloorBossCompletedFlag = ["Sanctum-KillFloorBossCompleted", MapOwnerFlag];
    static readonly string[] EmptyFlags = [];
    static readonly string[] MapOwnerOnlyFlags = [MapOwnerFlag];

    /// <summary>Grants the matching 3.29 Sanctum room objective quest flag so the bottom-corner HUD matches the room.</summary>
    public IReadOnlyList<string> AreaQuestFlagsFor(Player player)
    {
        if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return EmptyFlags;
        var run = LoadRun(player);
        // A finished run's owner still owns its rooms: the final reward room's Gilded Font needs IsMapOwner.
        if (run is { Active: false, Completed: true }) return MapOwnerOnlyFlags;
        if (run is null || !run.Active) return EmptyFlags;
        bool cleared = run.CurrentRoomCleared;
        int encType = run.IsInBeyond ? SanctumTables.RoomBoss : (run.CurrentNode()?.EncounterType ?? SanctumTables.RoomArena);
        return encType switch
        {
            SanctumTables.RoomBoss => cleared ? KillFloorBossCompletedFlag : KillFloorBossEnteredFlag,
            SanctumTables.RoomMiniboss => cleared ? KillBossCompletedFlag : KillBossEnteredFlag,
            SanctumTables.RoomExplore or SanctumTables.RoomGauntlet or SanctumTables.RoomMaze or SanctumTables.RoomVault =>
                cleared ? ExploreCompletedFlag : ExploreEnteredFlag,
            _ => cleared ? KillMonstersCompletedFlag : KillMonstersEnteredFlag,
        };
    }

    public Task OnTick(Player player, double seconds)
    {
        if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return Task.CompletedTask;
        // Before the run check: a failed run is no longer Active.
        if (_defeated.TryGetValue(player, out var defeat)) return ShowRunFailedPanel(player, defeat);
        if (!player.LeavingArea && IsDefeated(player)) return RestoreFailedPanel(player);
        double now = AreaTime(player);
        if (player.Walk.Moving(now))
            Observe(RemoveTimedPlayerDebuff(player, BindingChainsBuffRow), "break Binding Chains");
        if (SessionOf(player) is { } traps) Traps.Tick(player, now, traps.Cleared || traps.Failed);
        var run = LoadRun(player);
        if (run is null || !run.Active) return Task.CompletedTask;
        TickTomeSave(player, now);
        SanctumCombat.TickAegis(player, run, now);
        TickFlaskUses(player, run);
        if (SessionOf(player) is { Motes.Count: > 0 } moteSession)
            Observe(RemoveCollectedMotes(player, moteSession, now), "RemoveCollectedMotes");
        if (SessionOf(player) is { GraceBossId: not 0 } graceSession && now >= graceSession.GraceUntil)
            Observe(EndBossGrace(player, graceSession), "EndBossGrace");
        if (SessionOf(player) is { LyciaId: not 0, LyciaMoving: false } lyciaSession)
            StepLycia(player, lyciaSession);

        if (SessionOf(player) is { IsExploreObjective: true, Cleared: false, Failed: false, Spots.EncounterExitDoor: { } exit } session)
        {
            var pos = player.Walk.Position(now);
            if (DistSq(pos.X, pos.Y, exit.X, exit.Y) <= ExploreExitRadius * ExploreExitRadius)
                return ClearRoom(player, run, session, (exit.X, exit.Y), Random.Shared);
        }
        return Task.CompletedTask;
    }

    /// <summary>Grid distance from the exit at which an explore-type room counts as found.</summary>
    const int ExploreExitRadius = 25;

    static bool IsExploreRoom(int encounterType) => encounterType is SanctumTables.RoomExplore or SanctumTables.RoomGauntlet
        or SanctumTables.RoomMaze or SanctumTables.RoomVault;

    /// <summary>Applies Resolve/Inspiration/Aegis loss on enemy hits in Sanctum rooms, updates the native HUD bar live, and triggers 0-Resolve defeat.</summary>
    /// <summary>What a monster's hit costs in Resolve: the <c>base_sanctum_damage</c> of the skill that hit (the
    /// <see cref="MonsterAttack"/> the hit carries, to its GrantedEffect directly or through the monster's skill list; e.g.
    /// 15 for the Sanctum melee attacks, 30 for Rin's Snipe). A skill that names none costs the ordinary Sanctum melee's.</summary>
    static int HitSanctumDamage(Player player, SpawnedMonster m, MonsterAttack attack)
    {
        int effect = attack.Effect ?? attack.ReleaseEffect ?? -1;
        if (effect < 0)
            foreach (var (e, id) in m.SkillIds)
                if (id == attack.SkillId) { effect = e; break; }
        if (effect < 0) return DefaultHitSanctumDamage;
        int value = HitSanctumDamageByEffect.GetOrAdd(effect, row =>
        {
            foreach (var (key, v) in SkillsFor(player).EffectStats(row, 1))
                if (key == Stat.BaseSanctumDamage) return v;
            return 0;
        });
        return value > 0 ? value : DefaultHitSanctumDamage;
    }

    /// <summary>base_sanctum_damage by GrantedEffects row (a constant stat: the same at every level).</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> HitSanctumDamageByEffect = new();

    /// <summary>MeleeAtAnimationSpeedSanctum's base_sanctum_damage (the Sanctum monsters' ordinary attack).</summary>
    const int DefaultHitSanctumDamage = 15;

    /// <summary>A contact with a guard charges the skill's Resolve cost independently of ordinary damage and block.
    /// If the hit killed the character, the game's death handler ends the run.</summary>
    public void OnHitReceived(Player player, SpawnedMonster m, MonsterAttack attack, bool blocked)
    {
        if (!SanctumTables.IsSanctumFloorArea(player.Layout.Hash) || player.PlayerLife == 0) return;
        if (RunOwner(player) is not { } owner || LoadRun(owner) is not { Active: true, IsInBeyond: false } run) return;
        double at = AreaTime(player);
        int aureusBefore = run.Aureus;
        double damage = MemberResolveDamage(player, owner, HitSanctumDamage(player, m, attack));
        if (m.Variety is { } variety) damage *= Math.Max(0, 1 + SanctumCombat.ResolveDamagePct(run, variety.Id) / 100.0);
        bool projectile = attack.ProjectileContact || attack.Projectile is not null;
        bool melee = !attack.Spell && !attack.Secondary && !attack.Ranged && !projectile;
        bool failed = SanctumCombat.ApplyEnemyHitResolveDamage(player, run, damage, at, Random.Shared, projectile, melee);
        if (!blocked && !failed && m.ObjectId != 0) Observe(InflictOnHit(player, run, m.ObjectId, at), "InflictOnHit");
        SaveRun(owner, run);
        Observe(SyncAfterHit(owner, run, failed, run.Aureus != aureusBefore), "SyncAfterHit");
    }

    const string GargoyleVariety = "Metadata/Monsters/LeagueSanctum/Fodder/GargoyleMedium";
    const string VolatileVariety = "Metadata/Monsters/LeagueSanctum/Hazards/SanctumVolatile";
    // BuffDefinitions rows the on-hit Afflictions put on the player.
    const ushort ResolveWeaknessBuffRow = 2163, BindingChainsBuffRow = 2162, PetrifiedBuffRow = 613;
    static readonly IReadOnlyDictionary<uint, int> NoStats = new Dictionary<uint, int>();
    // Binding Chains grants the Grasping Vines final movement stat. Keep the existing 40% walking speed.
    static readonly IReadOnlyDictionary<uint, int> BindingChainsStats = new Dictionary<uint, int>
    {
        [Stat.GraspingVinesMovementSpeedPlusPctFinal] = -60,
    };
    /// <summary>Petrified: the debuff's own is_petrified, and its hold on every action (the player's action speed reads
    /// debuff stats; 90% slower, as a factor of 0 would freeze the clock).</summary>
    static readonly IReadOnlyDictionary<uint, int> PetrifiedStats = new Dictionary<uint, int>
    {
        [Stat.IsPetrified] = 1, [Stat.ActionSpeedMinusPct] = 90,
    };

    /// <summary>A monster's Hit under the on-hit Afflictions, each for its stat's seconds: Mark of Terror (Resolve
    /// Weakness, 4 s), Chains of Binding (2 s) and Chiselled Stone (Petrified, 4 s; not again until 2 s after it ends).</summary>
    static async Task InflictOnHit(Player player, SanctumRun run, uint attacker, double now)
    {
        static int Seconds(string id, int fallback) =>
            SanctumTables.EffectsById.TryGetValue(id, out var e) && e.StatValues.Length > 0 ? e.StatValues[0] : fallback;
        if (run.HasEffect("AfflictionMonstersResolveVulnerabilityOnHit"))
        {
            int s = Seconds("AfflictionMonstersResolveVulnerabilityOnHit", 4);
            run.ResolveWeakUntil = now + s;
            await AddPlayerDebuff(player, ResolveWeaknessBuffRow, attacker, NoStats, s);
        }
        if (run.HasEffect("AfflictionMonstersBindingChainsOnHit"))
        {
            int s = Seconds("AfflictionMonstersBindingChainsOnHit", 2);
            await AddPlayerDebuff(player, BindingChainsBuffRow, attacker, BindingChainsStats, s);
        }
        if (run.HasEffect("AfflictionMonsterPetrifyOnHit") && now >= run.PetrifiedUntil + 2)
        {
            int s = Seconds("AfflictionMonsterPetrifyOnHit", 4);
            run.PetrifiedUntil = now + s;
            await AddPlayerDebuff(player, PetrifiedBuffRow, attacker, PetrifiedStats, s);
        }
    }

    /// <summary>Resolve lost outright (Liquid Cowardice's flask use, Corrupted Lockpick's chest blast), then the HUD.</summary>
    public async Task LoseResolve(Player player, SanctumRun run, int amount)
    {
        bool failed = SanctumCombat.ApplyFlatResolveLoss(run, amount, AreaTime(player));
        SaveRun(player, run);
        await SyncAfterHit(player, run, failed);
    }

    /// <summary>Musty Wine's Shrine lasts this long (the client data names no time; the standard random Shrine's base is 20 s).</summary>
    const int MustyWineShrineSeconds = 30;

    /// <summary>Each flask's charges as last seen, by item id: a drop is a flask used (the use spends its charges; nothing
    /// else lowers them in the Sanctum).</summary>
    readonly ConditionalWeakTable<Player, Dictionary<uint, int>> _flaskCharges = new();

    /// <summary>Liquid Cowardice: "Lose 10 Resolve when you use a Flask", for each use the flasks' charges show.</summary>
    void TickFlaskUses(Player player, SanctumRun run)
    {
        // Only Liquid Cowardice reads flask uses: without it nothing is tracked (no work per tick).
        if (run.IsInBeyond || !run.HasEffect("AfflictionLoseResolveOnFlaskUse"))
        {
            if (_flaskCharges.TryGetValue(player, out var stale)) stale.Clear();
            return;
        }
        var seen = _flaskCharges.GetValue(player, _ => []);
        int uses = 0, present = 0;
        foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
        {
            if (seen.TryGetValue(flask.Id, out int before) && flask.Item.Charges < before) uses++;
            seen[flask.Id] = flask.Item.Charges;
            present++;
        }
        // A flask taken off: forget it (rare, so the copy is only made then).
        if (seen.Count > present)
        {
            var flasks = ItemsOf(player).Items(PlayerInventories.Flask);
            foreach (uint id in seen.Keys.ToArray())
                if (!flasks.Any(f => f.Id == id)) seen.Remove(id);
        }
        if (uses == 0) return;
        var cowardice = SanctumTables.EffectsById.GetValueOrDefault("AfflictionLoseResolveOnFlaskUse");
        int loss = cowardice is { StatValues.Length: > 0 } ? cowardice.StatValues[0] : 10;
        Observe(LoseResolve(player, run, loss * uses), "LoseResolve");
    }

    /// <summary>Assassin's Blade: "The next N Guards you Hit are killed Instantly" (BoonInstaKillGuards10 … 1, one step per
    /// Guard). The Hit becomes one past the Guard's life.</summary>
    public DamagePacket OnOutgoingHit(Player player, SpawnedMonster target, DamagePacket rolled)
    {
        if (SessionOf(player) is not { } session || !session.Guards.Contains(target.ObjectId)
            || LoadRun(player) is not { Active: true } run || session.Assassinated.Contains(target.ObjectId)
            || !run.StepDown("BoonInstaKillGuards", 10)) return rolled;
        session.Assassinated.Add(target.ObjectId);
        SaveRun(player, run);
        Observe(FlushEffectChanges(player, run), "FlushEffectChanges");
        double lethal = Math.Max(1, target.MaxLife) * 10.0;
        return DamagePacket.Of(DamageType.Physical, lethal, lethal);
    }

    /// <summary>Sends mode 5/6 toasts for effects added or removed by combat/room hooks.</summary>
    static async Task FlushEffectChanges(Player player, SanctumRun run)
    {
        if (run.PendingAddedEffects.Count == 0 && run.PendingRemovedEffects.Count == 0) return;
        int[] added = [.. run.PendingAddedEffects], removed = [.. run.PendingRemovedEffects];
        run.PendingAddedEffects.Clear();
        run.PendingRemovedEffects.Clear();
        await RefreshPlayerStats(player);
        if (SanctumTables.SanctumRulesRow is not { } row) return;
        foreach (int r in removed) await SanctumWire.SendRemoveEffect(player, row, r, showToast: true);
        foreach (int r in added) await SanctumWire.SendAddEffect(player, row, r, showToast: true);
    }

    async Task SyncAfterHit(Player player, SanctumRun run, bool failed, bool aureusChanged = false)
    {
        if (failed)
        {
            if (SessionOf(player) is { } session) session.Failed = true;
            // Put everyone still alive into the failed state before waiting on any connection.
            var eligible = new List<(Player Player, Defeat State)>();
            foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player))
            {
                if (member.PlayerLife == 0 || member.Closed || member.LeavingArea) continue;
                var state = new Defeat();
                if (!_defeated.TryAdd(member, state)) continue;
                ProtectFailedPlayer(member);
                eligible.Add((member, state));
            }
            await Task.WhenAll(eligible.Select(m => SendFailedRun(m.Player, m.State, run,
                aureusChanged && ReferenceEquals(player, m.Player))).Append(FlushEffectChanges(player, run)));
            return;
        }
        await FlushEffectChanges(player, run);
        if (SanctumTables.SanctumRulesRow is { } row)
        {
            await SanctumWire.SendResolve(player, row, run.Resolve, run.MaxResolve, run.Inspiration);
            foreach (var guest in player.Instance.PlayersExcept(player.Id))
                Observe(SanctumWire.SendResolve(guest, row, run.Resolve, run.MaxResolve, run.Inspiration), "guest Resolve HUD");
            if (aureusChanged) await SanctumWire.SendAureus(player, row, run.Aureus, run.RoomAureus);
        }
    }

    static async Task SendFailedRun(Player player, Defeat state, SanctumRun run, bool aureusChanged)
    {
        if (SanctumTables.SanctumRulesRow is { } row)
        {
            await SanctumWire.SendResolve(player, row, run.Resolve, run.MaxResolve, run.Inspiration);
            if (aureusChanged) await SanctumWire.SendAureus(player, row, run.Aureus, run.RoomAureus);
        }
        await SanctumWire.SendRunEndedSummary(player, run);
        await SendWorldRecord(player, player.Id, InstanceEntities.StatsUpdate(player.Id, [(Stat.IsDead, 1)]),
            "client is_dead 1 (Sanctum Run Failed; life untouched)");
        state.ReadyAt = AreaTime(player);
    }

    /// <summary>Dying in Sanctum (including Beyond against Lycia) fails the Sanctum run.</summary>
    public async Task OnPlayerDeath(PlayerDiedContext ctx)
    {
        var player = ctx.Player;
        if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return;
        var run = LoadRun(player);
        if (run is null || !run.Active) return;

        run.Resolve = 0;
        run.Failed = true;
        run.Active = false;
        if (SessionOf(player) is { } session) session.Failed = true;
        SaveRun(player, run);
        if (SanctumTables.SanctumRulesRow is { } row)
            await SanctumWire.SendResolve(player, row, 0, run.MaxResolve, 0);
        await SanctumWire.SendRunEndedSummary(player, run);
    }

    sealed class Defeat
    {
        // The panel follows the frame that delivers the client-only is_dead row.
        public double ReadyAt = double.PositiveInfinity;
        public bool PanelShown;
        public bool Leaving;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<Player, Defeat> _defeated = new();


    /// <summary>The panel's buttons: "Resurrect in Town" (bit 3) and "Resurrect at Checkpoint" (bit 2), never the
    /// Hardcore "Exit" (bit 0): this is not a death.</summary>
    const byte RunFailedPanelFlags = 0x0C;

    // BuffDefinitions[2119] sanctum_failure. The area retains it across a module reload and a refused transfer.
    const ushort FailureBuff = 2119;
    public bool IsDefeated(Player player) => player.Area.Buffs.Has(player.Id, FailureBuff, player.Id);

    static void ProtectFailedPlayer(Player player)
    {
        player.Area.Buffs.Set(player.Id, new Buff(FailureBuff, player.Id));
        InvalidatePlayerStatSources(player);
    }

    async Task RestoreFailedPanel(Player player)
    {
        var state = new Defeat();
        if (!_defeated.TryAdd(player, state)) return;
        await SendWorldRecord(player, player.Id, InstanceEntities.StatsUpdate(player.Id, [(Stat.IsDead, 1)]),
            "restore the Sanctum Run Failed panel");
        state.ReadyAt = AreaTime(player);
    }

    Task ShowRunFailedPanel(Player player, Defeat defeat)
    {
        // The tick after the defeat: its is_dead row went out at that frame's end, so the panel comes after it.
        if (defeat.PanelShown || player.Closed || player.LeavingArea || AreaTime(player) <= defeat.ReadyAt) return Task.CompletedTask;
        defeat.PanelShown = true;
        return ShowPanel(player);
    }

    static async Task ShowPanel(Player player)
    {
        await Send(player, InstanceProtocol.DeathScreen(RunFailedPanelFlags, (ushort)Math.Clamp(player.PlayerDeaths, 0, ushort.MaxValue)),
            "0x0055 Sanctum Run Failed panel (Resolve depleted)");
    }

    /// <summary>A Run Failed panel button (C->S 0x54): the panel goes, the client's life comes back, and the player leaves
    /// for their last town ("in town") or the Foyer ("at checkpoint"). False when the player is not defeated here.</summary>
    public async Task<bool> LeaveDefeated(Player player, bool inTown)
    {
        if (!IsDefeated(player)) return false;
        var defeat = _defeated.GetOrAdd(player, static _ => new Defeat());
        if (defeat.Leaving || player.LeavingArea) return true;
        defeat.Leaving = true;
        await Send(player, InstanceProtocol.DeathScreen(0x02), "0x0055 hide the Sanctum Run Failed panel");
        await SendWorldRecord(player, player.Id, InstanceEntities.StatsUpdate(player.Id, [(Stat.IsDead, 0)]), "client is_dead 0 (Sanctum)");
        ushort town = player.Character.LastTown;
        ushort destination = inTown && town != 0 && town != player.Layout.Hash ? town : SanctumTables.FoyerAreaHash;
        await ChangeArea(player, new PendingTransfer(destination, 0, false, AtSpawn: true)
        {
            Done = result =>
            {
                _defeated.TryRemove(player, out _);
                if (result.Ok) player.Area.Buffs.Clear(player.Id, FailureBuff, player.Id);
                else if (!player.Closed) ProtectFailedPlayer(player); // transfer preparation can clear the old area's buffs
            },
        }, "leave the failed Sanctum");
        return true;
    }

    /// <summary>Apply changed Sanctum stat sources to the player and the displayed character stats.</summary>
    static async Task RefreshPlayerStats(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null);
    }

    /// <summary>"Resurrect at Checkpoint" after a failed run revives in the room; the run is over, so leave for the Foyer.</summary>
    public async Task OnResurrected(Player player)
    {
        if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return;
        if (LoadRun(player) is { Failed: true } || SessionOf(player) is { Failed: true })
            await ReturnToFoyer(player, "Sanctum run failed: resurrected at checkpoint");
    }

    /// <summary>Tracks Sanctum objective kills, awards Aureus coins, drops boss Relics, and unlocks the reward room upon clear.</summary>
    public async Task OnKill(KillContext kill)
    {
        if (!SanctumTables.IsSanctumCombatArea(kill.Player.Layout.Hash)) return;
        if (SessionOf(kill.Player) is not { } session || session.Failed) return;
        // The room is its owner's: a guest's kill (with no tome of their own) counts toward the owner's objectives.
        Player player;
        lock (session.StepGate)
        {
            if (session.Owner is not { Closed: false, LeavingArea: false } owner)
            {
                (session.PendingKills ??= []).Add((kill.Monster.ObjectId, kill.VarietyId, kill.At));
                return;
            }
            player = owner;
        }
        var run = LoadRun(player);
        if (run is null || !run.Active) return;
        await CreditKill(player, run, session, kill.Monster.ObjectId, kill.VarietyId, kill.At);
    }

    async Task CreditKill(Player player, SanctumRun run, RoomSession session, uint id, string variety, (int X, int Y) at)
    {
        var rng = Random.Shared;
        bool wasGuard, cleared, gainedResolve;
        int killGain;
        lock (session.StepGate)
        {
            bool isObjective = session.ObjectiveMonsters.Remove(id);
            wasGuard = session.Guards.Remove(id);
            int baseAureus = isObjective ? rng.Next(12, 26) : rng.Next(2, 7);
            killGain = SanctumCombat.ScaleAureusGain(run, baseAureus, SanctumCombat.AureusSource.Monster);
            // Room drops stay pending until the single room-clear settlement; never add them to both fields.
            if (session.Cleared) run.Aureus += killGain;
            else run.RoomAureus += killGain;
            gainedResolve = SanctumCombat.OnAureusGained(run, killGain) > 0;
            cleared = !session.Cleared && !session.IsExploreObjective && session.ObjectiveMonsters.Count == 0;
        }
        // Concealed Anomaly: "Guards release a Volatile Anomaly on Death".
        if (wasGuard && run.HasEffect("AfflictionMonstersVolatileOnDeath")
            && Monsters.Find(VolatileVariety) is { } volatileVariety)
            Observe(SpawnMonster(player, volatileVariety, (byte)Math.Clamp(run.AreaLevel, 1, 100), MonsterRarity.Normal, at.X, at.Y,
                log: false, owned: (_, m) => m.NoRewards = true), "SpawnMonster");
        if (SanctumTables.MinibossIds.Contains(variety, StringComparer.OrdinalIgnoreCase))
        {
            var relics = run.Relics;
            if (relics.MaxResolveOnBossKill != 0)
            {
                run.AdjustMaxResolve(relics.MaxResolveOnBossKill);
                gainedResolve = true;
            }
            if (SanctumCombat.RestoreResolve(run, relics.ResolveOnBossKill) > 0) gainedResolve = true;
            int minibossRelics = RollRelicDropCount(60, relics.IncreasedRelicQuantityPct, rng);
            for (int i = 0; i < minibossRelics; i++)
                await DropRolledRelic(player, at, run.AreaLevel, rng, "Sanctum Miniboss Relic");
        }
        if (gainedResolve) Observe(SanctumWire.SyncCombatHud(player, run), "SyncCombatHud");

        SaveRun(player, run);
        if (killGain > 0 && SanctumTables.SanctumRulesRow is { } rRow)
        {
            await SpawnAureusMote(player, session, at);
            await SanctumWire.SendAureus(player, rRow, run.Aureus, run.RoomAureus);
        }

        if (cleared) await ClearRoom(player, run, session, at, rng);
    }

    /// <summary>Room objective done (last objective killed, or the exit of an explore room reached).</summary>
    async Task ClearRoom(Player player, SanctumRun run, RoomSession session, (int X, int Y) at, Random rng)
    {
        lock (session.StepGate)
        {
            if (session.Cleared || session.Failed || (!session.IsBeyond && run.CurrentRoomCleared)) return;
            session.Cleared = true;
            run.CurrentRoomCleared = true;
            // Single settlement event: the room's pending drops join the banked total exactly once here.
            if (run.RoomAureus != 0)
            {
                run.Aureus += run.RoomAureus;
                run.RoomAureus = 0;
            }
        }
        SaveRun(player, run);
        // Relic Altar slots: a floor's boss and its miniboss room each open theirs.
        if (!session.IsBeyond && session.EncounterType == SanctumTables.RoomBoss) await SanctumRelicSlots.OnFloorCompleted(player, session.Floor);
        else if (!session.IsBeyond && session.EncounterType == SanctumTables.RoomMiniboss) await SanctumRelicSlots.OnMinibossRoomCompleted(player, session.Floor);
        if (!session.IsBeyond)
        {
            bool completionFailed = SanctumCombat.OnRoomCompleted(run);
            SaveRun(player, run);
            await SyncAfterHit(player, run, completionFailed, aureusChanged: true);
            if (completionFailed) return;
        }

        await SanctumWire.SendRoomCleared(player);
        await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: false);

        if (session.IsBeyond)
            await CompleteSanctumRun(player, run, session, at, rng);
        else if (session.EncounterType == SanctumTables.RoomBoss)
            await CompleteFloorBoss(player, run, session, at, rng);
        else
            await UnlockRoomRewardsAndExits(player, run, session, at);
    }

    async Task CompleteFloorBoss(Player player, SanctumRun run, RoomSession session, (int X, int Y) at, Random rng)
    {
        run.AdjustMaxResolve(run.Relics.MaxResolveOnBossKill);
        SanctumCombat.RestoreResolve(run, run.Relics.ResolveOnBossKill);
        int relicsToDrop = RollRelicDropCount(135, run.Relics.IncreasedRelicQuantityPct, rng);
        for (int i = 0; i < relicsToDrop; i++)
            await DropRolledRelic(player, at, run.AreaLevel, rng, $"Floor {session.Floor + 1} Boss Relic");

        // Lycia's room (retail): the archway by her steps is the Beyond doorway itself, and the floor's End of Floor chest
        // stands in Beyond with the End of Sanctum one, so no reward-room door (it sat on the doorway, labelled "Sanctum
        // Map"), chest or portal.
        bool lyciaRoom = session.Floor == SanctumRun.FloorCount - 1 && session.Spots.BeyondTransition is not null
            && SanctumTables.BeyondAreaHash != 0;
        if (!lyciaRoom)
        {
            await SpawnEncounterExitDoor(player, session, at);

            var chestRaw = session.Spots.RewardAnchorSpot ?? (at.X + 8, at.Y, 0f);
            var chestSpot = player.Layout.Near((chestRaw.X, chestRaw.Y));
            session.FinalRewardChestId = await SpawnSanctumObject(player, SanctumTables.FloorFinalRewardChestId, chestSpot.X, chestSpot.Y, chestRaw.Angle, "Floor Final Reward Chest");
            session.TreasureChests[session.FinalRewardChestId] = (chestSpot.X, chestSpot.Y, chestRaw.Angle, SanctumTables.FloorFinalRewardChestId);

            // Retail reward_final_01.arm places two SanctumDeferralObject Boss Room Treasure pedestals (mode 13 flag = 1).
            for (int i = 0; i < session.Spots.DeferralSpots.Count; i++)
            {
                var dRaw = session.Spots.DeferralSpots[i];
                var dPos = player.Layout.Near((dRaw.X, dRaw.Y));
                uint pedestalId = await SpawnSanctumObject(player, SanctumTables.DeferralObjectId, dPos.X, dPos.Y, dRaw.Angle,
                    $"Boss Room Treasure Offer #{i + 1}", model: SanctumTables.DeferralObjectModel);
                if (pedestalId == 0) continue;
                session.BossOfferPedestals[pedestalId] = i;
                if (i < run.CurrentBossOffers.Count && run.CurrentBossOffers[i].Claimed)
                    await MarkActivated(player, pedestalId);
            }
        }

        await SpawnRewardReturnAndNextDoor(player, session, at, isFloor4Boss: session.Floor == SanctumRun.FloorCount - 1);
        SaveRun(player, run);
        await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: false);

    }

    async Task CompleteSanctumRun(Player player, SanctumRun run, RoomSession session, (int X, int Y) at, Random rng)
    {
        int floorOffersBefore = run.DeferredEndOfFloor.Count;
        int sanctumOffersBefore = run.DeferredEndOfSanctum.Count;
        run.OnHeraldDefeated();
        int converted = run.Aureus;
        uint experience = SanctumCombat.ConvertAureusToExperience(run, player.Pools.Level);
        run.Completed = true;
        run.Active = false;
        SaveRun(player, run);
        if (SanctumTables.SanctumRulesRow is { } dupRuleRow)
        {
            for (int i = floorOffersBefore; i < run.DeferredEndOfFloor.Count; i++)
                if (run.DeferredEndOfFloor[i].DeferredRewardRow >= 0)
                    await SanctumWire.SendAddDeferredReward(player, dupRuleRow, run.DeferredEndOfFloor[i].DeferredRewardRow);
            for (int i = sanctumOffersBefore; i < run.DeferredEndOfSanctum.Count; i++)
                if (run.DeferredEndOfSanctum[i].DeferredRewardRow >= 0)
                    await SanctumWire.SendAddDeferredReward(player, dupRuleRow, run.DeferredEndOfSanctum[i].DeferredRewardRow);
        }
        if (run.Aureus != converted && SanctumTables.SanctumRulesRow is { } row) await SanctumWire.SendAureus(player, row, run.Aureus);
        if (experience > 0) await GainExperience(player, experience, $"{converted} Aureus converted ({run.ActiveUniqueRelic})");
        await SanctumWire.SendRunCompleted(player);
        await SpawnLyciaAltar(player, session, at);

        int relicCount = RollRelicDropCount(250, run.Relics.IncreasedRelicQuantityPct, rng);
        for (int i = 0; i < relicCount; i++)
            await DropRolledRelic(player, at, run.AreaLevel, rng, "Lycia Sanctum Relic");

        // Retail: always one Unique Relic; Relic quantity on the altar can add another (100% -> 2, 200% -> 3).
        int uniqueRelics = RollRelicDropCount(100, run.Relics.IncreasedRelicQuantityPct, rng);
        for (int i = 0; i < uniqueRelics; i++)
            if (SanctumRelics.RollLyciaUniqueRelic(run.AreaLevel, rng) is { } uniqueRelic)
                await DropGroundItem(player, at, uniqueRelic, "Lycia Unique Relic");

        // The boss uniques (Sandstorm Visage, Eternal Damnation, ...) and extra tomes come only from the run's Unique Relic.
        var relicMods = SanctumRelics.ActiveRelicMods(run);
        if (run.AreaLevel >= run.UniqueRelicMinAreaLevel)
        {
            foreach (var (mod, unique, minLevel) in SanctumTables.LyciaRelicUniqueDrops)
                if (relicMods.Contains(mod) && run.AreaLevel >= minLevel && SanctumRelics.CreateNamedUnique(unique, rng) is { } relicUnique)
                    await DropGroundItem(player, at, relicUnique, $"Lycia {unique} ({run.ActiveUniqueRelic})");
            foreach (var (mod, tomes) in SanctumTables.LyciaRelicTomeDrops)
                if (relicMods.Contains(mod) && Items.Find(SanctumTables.ForbiddenTomeBaseId) is { Supported: true } tomeBase)
                    for (int i = 0; i < tomes; i++)
                        await DropGroundItem(player, at, ItemCatalog.Create(tomeBase), $"Lycia Forbidden Tome ({run.ActiveUniqueRelic})");
        }

        var p1 = session.Spots.RewardReturnPortalSpot is { } rp
            ? player.Layout.Near((rp.X, rp.Y))
            : WorldOf(player).FindOpenSpot(at, minRadius: 14, maxRadius: 32) ?? (at.X, at.Y + 12);
        bool backToLycia = run.LyciaRoomInstance != 0;
        // Without Lycia's room to go back to (a run from before), the chests stand here as they did.
        if (!backToLycia)
        {
            var c1 = WorldOf(player).FindOpenSpot(at, minRadius: 8, maxRadius: 25) ?? (at.X + 8, at.Y);
            var c2 = WorldOf(player).FindOpenSpot(at, minRadius: 10, maxRadius: 28) ?? (at.X - 8, at.Y);
            session.FinalRewardChestId = await SpawnSanctumObject(player, SanctumTables.FloorFinalRewardChestId, c1.X, c1.Y, 0, "Sanctum Final Reward Chest");
            session.FinalBonusChestId = await SpawnSanctumObject(player, SanctumTables.FloorFinalBonusChestId, c2.X, c2.Y, 0, "Sanctum Final Bonus Chest");
            session.TreasureChests[session.FinalRewardChestId] = (c1.X, c1.Y, 0f, SanctumTables.FloorFinalRewardChestId);
            session.TreasureChests[session.FinalBonusChestId] = (c2.X, c2.Y, 0f, SanctumTables.FloorFinalBonusChestId);
        }
        session.ReturnPortalPos = p1;
        session.ReturnPortalId = await SpawnSanctumPortal(player, p1, 0,
            backToLycia && SanctumTables.Floors.Count >= SanctumRun.FloorCount ? SanctumTables.Floors[SanctumRun.FloorCount - 1].AreaHash : SanctumTables.FoyerAreaHash,
            SanctumTables.PortalLabelHash, backToLycia ? "Portal to Lycia's platform" : "Sanctum Return Portal");

    }

    static async Task SpawnLyciaAltar(Player player, RoomSession session, (int X, int Y) near)
    {
        if (Descendancies.Find("Lycia") is { } bloodline)
            RecordBloodlineDefeat(player, bloodline.Index);
        var marker = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == LyciaAltarType);
        var spot = marker is null ? (near.X + 12, near.Y) : (marker.X, marker.Y);
        session.LyciaAltarAt = player.Layout.Near(spot);
        session.LyciaAltarId = await SpawnSanctumObject(player, LyciaAltarType, session.LyciaAltarAt.X,
            session.LyciaAltarAt.Y, marker?.Rotation ?? 0, "Heretical Altar");
    }

    async Task UnlockRoomRewardsAndExits(Player player, SanctumRun run, RoomSession session, (int X, int Y) at)
    {
        session.RewardSpawned = true;
        var spots = session.Spots;

        // 1. Encounter exit door at the encounter room's actual .arm exit archway (teleports into the Reward Room).
        await SpawnEncounterExitDoor(player, session, at);

        // 2. Reward object(s) at the reward room's exact .arm coordinates.
        var rewardPos = spots.RewardAnchorSpot is { } ra
            ? player.Layout.Near((ra.X, ra.Y))
            : WorldOf(player).FindOpenSpot(at, minRadius: 8, maxRadius: 30) ?? (at.X + 10, at.Y);
        float rewardAngle = spots.RewardAnchorSpot?.Angle ?? 0f;

        switch (session.RewardType)
        {
            case SanctumTables.RewardFountain:
                session.RewardObjectId = await SpawnSanctumObject(player, SanctumTables.HealingFountainObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Healing Fountain", model: SanctumTables.HealingFountainModel);
                break;
            case SanctumTables.RewardCurseFountain:
                session.RewardObjectId = await SpawnSanctumObject(player, SanctumTables.CursedFountainObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Afflicted Fountain", model: SanctumTables.CursedFountainModel);
                break;
            case SanctumTables.RewardBoonFountain:
                session.RewardObjectId = await SpawnSanctumObject(player, SanctumTables.BoonFountainObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Benevolent Fountain", model: SanctumTables.BoonFountainModel);
                break;
            case SanctumTables.RewardRainbowFountain:
                session.RewardObjectId = await SpawnSanctumObject(player, SanctumTables.RainbowFountainObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Radiant Fountain", model: SanctumTables.RainbowFountainModel);
                break;
            case SanctumTables.RewardDeal:
                session.RewardObjectId = await SpawnSanctumObject(player, SanctumTables.DealObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Accursed Pact", model: SanctumTables.DealObjectModel);
                break;
            case SanctumTables.RewardDeferral:
                session.RewardObjectId = await SpawnSanctumObject(player, SanctumTables.DeferralObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Sanctum Offer", model: SanctumTables.DeferralObjectModel);
                break;
            case SanctumTables.RewardMerchant:
                session.RewardObjectId = Npcs.Find(SanctumTables.DiviniaMerchantNpcId) is { Supported: true } divinia
                    ? await SpawnNpc(player, divinia, rewardPos.X, rewardPos.Y, rewardAngle)
                    : await SpawnSanctumObject(player, SanctumTables.MerchantObjectId, rewardPos.X, rewardPos.Y, rewardAngle, "Divinia (Merchant)", model: SanctumTables.DiviniaModel);
                break;
            case SanctumTables.RewardTreasure:
            case SanctumTables.RewardTreasureMinor:
                int count = session.RewardType == SanctumTables.RewardTreasure ? 5 : 2;
                for (int i = 0; i < count; i++)
                {
                    (int X, int Y, float Angle) rawChest = i < spots.RewardMajorChests.Count
                        ? spots.RewardMajorChests[i]
                        : (rewardPos.X + (i - 1) * 6, rewardPos.Y + (i % 2) * 6, 0f);
                    var cs = player.Layout.Near((rawChest.X, rawChest.Y));
                    uint cid = await SpawnSanctumObject(player, SanctumTables.MajorChestObjectId, cs.X, cs.Y, rawChest.Angle, "Aureus Treasure Chest");
                    if (cid == 0) continue;
                    session.TreasureChestIds.Add(cid);
                    session.TreasureChests[cid] = (cs.X, cs.Y, rawChest.Angle, SanctumTables.MajorChestObjectId);
                }
                break;
        }

        if (run.CurrentRewardClaimed && session.RewardObjectId != 0 && session.RewardType != SanctumTables.RewardMerchant)
        {
            session.RewardUsed = true;
            await MarkActivated(player, session.RewardObjectId);
        }

        // 3. Return Portal and single Next-Room Door at the reward room's exact .arm archway positions.
        await SpawnRewardReturnAndNextDoor(player, session, at, isFloor4Boss: false);
    }

    async Task SpawnEncounterExitDoor(Player player, RoomSession session, (int X, int Y) fallback)
    {
        if (session.EncounterExitDoorId != 0 || session.Spots.RewardArrivalSpot is null) return;
        var exitRaw = session.Spots.EncounterExitDoor ?? (fallback.X + 12, fallback.Y, 0f);
        var exitPos = player.Layout.Near((exitRaw.X, exitRaw.Y));
        session.EncounterExitDoorPos = exitPos;
        // Retail: the room's own transition, labelled "Stairs" (ClientStrings Stairs), leading within the area.
        session.EncounterExitDoorId = session.Spots.ExitTransition is { } exitGate
            ? await SpawnSanctumDoor(player, exitGate, exitPos, player.Layout.Hash, SanctumTables.StairsLabelHash, "Sanctum Stairs")
            : await SpawnSanctumPortal(player, exitPos, exitRaw.Angle, player.Layout.Hash, SanctumTables.StairsLabelHash, "Sanctum Reward Room Door");
    }

    /// <summary>
    /// Spawns a Sanctum doorway as a plain AreaTransition (the room's own tile transition): the client labels it with
    /// <paramref name="label"/> (a ClientStrings HASH32) or else the destination area's name. Its use comes through
    /// ObjectUse (as Breach's exit portal), handled by the Sanctum door logic.
    /// </summary>
    /// <summary>A Sanctum portal (SanctumPortal.ao) as an area transition: retail shows its destination's name ("Beyond")
    /// or <paramref name="label"/> ("Portal", "Stairs") on hover, where the SanctumMapDevice type said "Sanctum Map".</summary>
    internal static async Task<uint> SpawnSanctumPortal(Player player, (int X, int Y) pos, float rotation, ushort destination,
        uint? label, string name)
    {
        uint id = player.TakeObjectId();
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath),
            PortalGate(pos, rotation, destination, label).Blob());
        await SendWorldCreate(player, id, () => blob, $"0x02bb {name} 0x{id:x} at ({pos.X}, {pos.Y})", wake: true, awaitBirth: false);
        return id;
    }

    static AreaTransitionObject PortalGate((int X, int Y) pos, float rotation, ushort destination, uint? label) =>
        new(pos.X, pos.Y, destination, SanctumTables.SanctumPortalModel, Rotation: rotation) { Label = label };

    /// <summary>Whether a create blob is the Sanctum portal <see cref="SpawnSanctumPortal"/> makes with these values (a
    /// module reload finds the portals it left in a kept instance this way).</summary>
    internal static bool IsSanctumPortal(byte[] createBlob, (int X, int Y) pos, float rotation, ushort destination, uint? label) =>
        createBlob.AsSpan().EndsWith(PortalGate(pos, rotation, destination, label).Blob());

    static async Task<uint> SpawnSanctumDoor(Player player, PlacedTileObject template, (int X, int Y) pos, ushort destination,
        uint? label, string name)
    {
        uint id = player.TakeObjectId();
        var gate = new AreaTransitionObject(pos.X, pos.Y, destination, template.Model, Rotation: template.Rotation,
            Height: float.IsNaN(template.Z) ? null : template.Z)
            { Flipped = template.Mirrored, Scale = template.Scale, Label = label };
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath), gate.Blob());
        await SendWorldCreate(player, id, () => blob, $"0x02bb {name} 0x{id:x} at ({pos.X}, {pos.Y})", wake: true, awaitBirth: false);
        return id;
    }

    async Task SpawnRewardReturnAndNextDoor(Player player, RoomSession session, (int X, int Y) fallback, bool isFloor4Boss)
    {
        var spots = session.Spots;
        bool beyondDoorway = isFloor4Boss && spots.BeyondTransition is not null && SanctumTables.BeyondAreaHash != 0;

        // Lycia's room: the return portal would stand in the reward room no door leads to; Beyond has its own.
        if (session.ReturnPortalId == 0 && !beyondDoorway)
        {
            var portalRaw = spots.RewardReturnPortalSpot ?? (fallback.X - 10, fallback.Y, 0f);
            var portalPos = player.Layout.Near((portalRaw.X, portalRaw.Y));
            session.ReturnPortalPos = portalPos;
            session.ReturnPortalId = await SpawnSanctumPortal(player, portalPos, portalRaw.Angle, SanctumTables.FoyerAreaHash,
                SanctumTables.PortalLabelHash, "Sanctum Return Portal");
        }

        var nextRaw = spots.RewardNextRoomDoorSpot ?? (fallback.X + 14, fallback.Y, 0f);
        var nextPos = player.Layout.Near((nextRaw.X, nextRaw.Y));
        if (isFloor4Boss)
        {
            if (session.LyciaPortalId == 0)
            {
                // Lycia's sequence: the portal to Beyond opens on her platform's top-left corner.
                if (session.LyciaPlatform != default && SanctumTables.BeyondAreaHash != 0)
                {
                    var corner = player.Layout.Near((session.LyciaPlatform.X - BeyondPortalOffset, session.LyciaPlatform.Y));
                    session.LyciaPortalPos = corner;
                    session.LyciaPortalId = await SpawnSanctumPortal(player, corner, 0, SanctumTables.BeyondAreaHash, null, "Portal to Beyond");
                }
                // Otherwise the doorway at the bottom of Lycia's steps (labelled with its area, "Beyond").
                else if (spots.BeyondTransition is { } link && SanctumTables.BeyondAreaHash != 0)
                {
                    var linkPos = player.Layout.Near((link.X, link.Y));
                    session.LyciaPortalPos = linkPos;
                    session.LyciaPortalId = await SpawnSanctumDoor(player, link, linkPos, SanctumTables.BeyondAreaHash, null, "Beyond doorway");
                }
                else
                {
                    session.LyciaPortalPos = nextPos;
                    session.LyciaPortalId = await SpawnSanctumPortal(player, nextPos, nextRaw.Angle, SanctumTables.BeyondAreaHash, null, "Portal to Beyond");
                }
            }
        }
        else if (session.NextRoomDoorId == 0)
        {
            session.NextRoomDoorPos = nextPos;
            // Retail: a doorway named after the floor (its airlock area, e.g. "Sanctum Archives"), not a portal.
            session.NextRoomDoorId = spots.NextTransition is { } nextGate
                && SanctumTables.AirlockAreaHash(session.Floor, Math.Clamp(LoadRun(player)?.NextRoomChoices().Count ?? 1, 1, 3)) is ushort airlock
                ? await SpawnSanctumDoor(player, nextGate, nextPos, airlock, null, "Sanctum floor doorway")
                : await SpawnSanctumObject(player, SanctumTables.MapDeviceObjectId,
                    nextPos.X, nextPos.Y, nextRaw.Angle, "Next Sanctum Room Door", model: SanctumTables.SanctumPortalModel);
        }
    }

    /// <summary>A final reward chest: walk up, then it opens (re-created opened, as Aureus chests); where the rewards
    /// drop, or null while the walk is not done.</summary>
    static async Task<(int X, int Y)?> OpenFinalChest(Player player, RoomSession session, InstanceTransfer.UseSkillOnObject use,
        double requestedAt, uint chestId)
    {
        if (!session.TreasureChests.TryGetValue(chestId, out var chest)) return player.Walk.Position(AreaTime(player));
        if (!await WalkUpToSanctumObject(player, use, requestedAt, (chest.X, chest.Y))) return null;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
        session.TreasureChests.Remove(chestId);
        await ShowChestOpened(player, chestId, chest);
        return (chest.X, chest.Y);
    }

    /// <summary>Walks the player cleanly up to an interactive Sanctum door/portal before activating it.</summary>
    internal static async Task<bool> WalkUpToSanctumObject(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt, (int X, int Y) targetPos)
    {
        if (!TryBeginObjectWalk(player, requestedAt, targetPos.X, targetPos.Y, AreaTransitionObjectSize, out var walk))
            return false;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
        {
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, targetPos.X, targetPos.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                null, still: () => PlayerActionCurrent(player, action));
        }
        if (arrive > now)
            await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action))
            return false;
        return DistSq(stop.X, stop.Y, targetPos.X, targetPos.Y) <= 32 * 32;
    }

    /// <summary>Handles clicking the Encounter Exit Door, Reward Objects, Return Portal, Lycia Portal, and Next-Room Door.</summary>
    public async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return false;
        if (SessionOf(player) is not { } session) return false;
        var run = LoadRun(player);

        if (session.LyciaAltarId != 0 && use.TargetId == session.LyciaAltarId)
        {
            if (await WalkUpToSanctumObject(player, use, requestedAt, session.LyciaAltarAt)
                && Descendancies.Find("Lycia") is { } bloodline)
            {
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
                await TryOpenBloodlineAltar(player, bloodline.Index);
            }
            return true;
        }

        // Return Portal -> back to Foyer.
        if (use.TargetId == session.ReturnPortalId && session.ReturnPortalId != 0)
        {
            if (session.ReturnPortalPos != default && !await WalkUpToSanctumObject(player, use, requestedAt, session.ReturnPortalPos))
                return true;
            // Beyond's portal leads back to Lycia's platform (her room's instance), the rest to the Forbidden Sanctum.
            var portalRun = run ?? (RunOwner(player) is { } owner ? LoadRun(owner) : null);
            if (session.IsBeyond && portalRun is { LyciaRoomInstance: not 0 } && SanctumTables.Floors.Count >= SanctumRun.FloorCount
                && SanctumTables.Floors[SanctumRun.FloorCount - 1].AreaHash is var lyciaArea and not 0)
            {
                var back = (portalRun.LyciaPortalX + 6, portalRun.LyciaPortalY + 6);
                await ChangeArea(player, new PendingTransfer(lyciaArea, portalRun.LyciaRoomInstance, false, ArriveAt: back),
                    "Sanctum Beyond -> Lycia's platform");
                return true;
            }
            await ReturnToFoyer(player, "Sanctum Return Portal");
            return true;
        }

        if (session.Failed || run is { Failed: true })
        {
            await ReturnToFoyer(player, "Sanctum failed return");
            return true;
        }

        // Encounter Room Exit Door -> walk up cleanly, then teleport one-way into the Reward Room!
        if (use.TargetId == session.EncounterExitDoorId && session.EncounterExitDoorId != 0 && session.Spots.RewardArrivalSpot is { } arrival)
        {
            // Per player: one already in the reward room has nothing to do here; the others still may go through.
            var cur = player.Walk.Position(AreaTime(player));
            if (DistSq(cur.X, cur.Y, arrival.X, arrival.Y) < 120 * 120) return true;
            if (session.EncounterExitDoorPos != default && !await WalkUpToSanctumObject(player, use, requestedAt, session.EncounterExitDoorPos))
                return true;

            try
            {
                var dest = player.Layout.Near((arrival.X, arrival.Y));
                player.Walk.Teleport(dest.X, dest.Y, ProjectileWorldTime(player));
                await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    $"Sanctum enter Reward Room -> ({dest.X}, {dest.Y})");
            }
            finally
            {
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            }
            return true;
        }

        // Portal to Beyond (Lycia true form).
        if (run is null) return false;
        if (use.TargetId == session.LyciaPortalId && session.LyciaPortalId != 0)
        {
            if (session.LyciaPortalPos != default && !await WalkUpToSanctumObject(player, use, requestedAt, session.LyciaPortalPos))
                return true;
            if (run.Completed)
            {
                return true;
            }
            run.LyciaRoomInstance = player.InstanceNumber;
            (run.LyciaPortalX, run.LyciaPortalY) = session.LyciaPortalPos;
            await EnterBeyond(player, run);
            return true;
        }

        // Next Room Door -> walk up, sync floor map with next stage unlocked, and open native SanctumMapWindow!
        if (use.TargetId == session.NextRoomDoorId && session.NextRoomDoorId != 0)
        {
            if (session.NextRoomDoorPos != default && !await WalkUpToSanctumObject(player, use, requestedAt, session.NextRoomDoorPos))
                return true;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);

            if (session.Cleared && !run.CurrentRoomCleared)
            {
                run.CurrentRoomCleared = true;
                SaveRun(player, run);
            }
            if (run.NextRoomChoices().Count == 0 && run.CurrentRoomCleared && run.CurrentFloor + 1 < SanctumRun.FloorCount)
                AdvanceToNextFloor(player, run);

            // Retail: the way on leads into the floor's airlock (Sanctum Archives …), whose map pedestal picks the room.
            int doors = Math.Clamp(run.NextRoomChoices().Count, 1, 3);
            if (run.CurrentRoomCleared && SanctumTables.AirlockAreaHash(run.CurrentFloor, doors) is ushort airlockArea)
            {
                SaveRun(player, run);
                await ChangeArea(player, new PendingTransfer(airlockArea, 0, New: true, AtSpawn: true),
                    $"Enter Sanctum airlock (floor {run.CurrentFloor + 1}, {doors} door(s))");
                return true;
            }

            await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: true);
            await SanctumWire.OpenSanctumMap(player, session.NextRoomDoorId);
            return true;
        }

        // Treasure chests (Aureus coins).
        if (session.TreasureChestIds.Contains(use.TargetId))
        {
            // Retail: walk up to the chest first; it opens there and spills its coins.
            (int X, int Y)? chestAt = session.TreasureChests.TryGetValue(use.TargetId, out var spot) ? (spot.X, spot.Y) : null;
            if (chestAt is { } walkTo && !await WalkUpToSanctumObject(player, use, requestedAt, walkTo)) return true;
            if (!session.TreasureChestIds.Remove(use.TargetId)) return true;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            if (session.TreasureChests.Remove(use.TargetId, out var chest))
            {
                await ShowChestOpened(player, use.TargetId, chest);
                // Corrupted Lockpick: "Chests in rooms explode when opened" (a corridor-trap sized blast).
                if (run.HasEffect("AfflictionChestsExplodeWhenOpened"))
                {
                    Observe(FlashChestBlast(player, (chest.X, chest.Y)), "FlashChestBlast");
                    await LoseResolve(player, run, ChestBlastResolve);
                }
            }
            int gain = SanctumCombat.ScaleAureusGain(run, Random.Shared.Next(60, 125), SanctumCombat.AureusSource.Chest);
            // Reward-room chests open after the room-clear settlement: banked directly, never into the settled pending total.
            if (session.Cleared) run.Aureus += gain;
            else run.RoomAureus += gain;
            if (SanctumCombat.OnAureusGained(run, gain) > 0) await SanctumWire.SyncCombatHud(player, run);
            // The coins spill around the chest and fly to the player (none when the chest gave nothing: Empty Trove).
            if (gain > 0 && chestAt is { } burstAt)
            {
                int motes = Math.Clamp(gain / 15, 3, 8);
                double start = Random.Shared.NextDouble() * Math.PI * 2;
                for (int m = 0; m < motes; m++)
                {
                    double angle = start + m * Math.PI * 2 / motes, r = 3 + Random.Shared.NextDouble() * 3;
                    await SpawnAureusMote(player, session, player.Layout.Near((burstAt.X + (int)Math.Round(Math.Cos(angle) * r),
                        burstAt.Y + (int)Math.Round(Math.Sin(angle) * r))));
                }
            }
            SaveRun(player, run);
            if (SanctumTables.SanctumRulesRow is { } row)
                await SanctumWire.SendAureus(player, row, run.Aureus, run.RoomAureus);
            return true;
        }

        // End-of-Floor Reward Chest.
        if (use.TargetId == session.FinalRewardChestId && session.FinalRewardChestId != 0)
        {
            uint chestId = session.FinalRewardChestId;
            var chestAt = await OpenFinalChest(player, session, use, requestedAt, chestId);
            if (chestAt is null) return true;
            session.FinalRewardChestId = 0;
            await ClaimDeferredRewards(player, run, run.DeferredEndOfFloor, "End of Floor", chestAt.Value);
            // The final reward room has the one chest: it holds the End of Sanctum rewards too.
            if (session.SanctumRewardsOut && run.DeferredEndOfSanctum.Count > 0)
                await ClaimDeferredRewards(player, run, run.DeferredEndOfSanctum, "End of Sanctum", chestAt.Value);
            SaveRun(player, run);
            await SanctumWire.SyncCombatHud(player, run);
            return true;
        }

        // The Gilded Font: half the run's Aureus becomes Gold (once).
        if (use.TargetId == session.GoldFontId && session.GoldFontId != 0)
        {
            if (!await WalkUpToSanctumObject(player, use, requestedAt, session.GoldFontPos)) return true;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            uint fontId = session.GoldFontId;
            int converted = run.Aureus / 2;
            if (converted <= 0)
            {
                return true;
            }
            session.GoldFontId = 0;
            run.Aureus -= converted;
            SaveRun(player, run);
            FlushRun(player, notify: false);
            await SetObjectState(player, fontId, "activated", 1);
            Observe(FlashChestBlastArt(player, session.GoldFontPos, SanctumTables.GoldConversionSurgeArt), "FlashChestBlastArt");
            await WorldOf(player).AddGoldAsync(converted, "Sanctum Gilded Font");
            await SanctumWire.SyncCombatHud(player, run);
            return true;
        }

        // End-of-Sanctum Bonus Chest.
        if (use.TargetId == session.FinalBonusChestId && session.FinalBonusChestId != 0)
        {
            uint chestId = session.FinalBonusChestId;
            var chestAt = await OpenFinalChest(player, session, use, requestedAt, chestId);
            if (chestAt is null) return true;
            session.FinalBonusChestId = 0;
            await ClaimDeferredRewards(player, run, run.DeferredEndOfSanctum, "End of Sanctum", chestAt.Value);
            SaveRun(player, run);
            await SanctumWire.SyncCombatHud(player, run);
            return true;
        }

        // Boss Room Treasure Offer pedestals (flag = 1, independently keyed per pedestal).
        if (session.BossOfferPedestals.TryGetValue(use.TargetId, out int bossOfferIndex))
        {
            await OpenBossOfferWindow(player, run, session, use.TargetId, bossOfferIndex, Random.Shared);
            return true;
        }

        // Room Reward Object (all 4 Fountains, Merchant, Accursed Pact, Deferred Offer).
        if (use.TargetId == session.RewardObjectId && session.RewardObjectId != 0)
        {
            await HandleRoomRewardInteraction(player, run, session);
            return true;
        }

        return false;
    }

    async Task HandleRoomRewardInteraction(Player player, SanctumRun run, RoomSession session)
    {
        var rng = Random.Shared;
        bool isFountain = session.RewardType is SanctumTables.RewardFountain or SanctumTables.RewardCurseFountain
            or SanctumTables.RewardBoonFountain or SanctumTables.RewardRainbowFountain;
        if (isFountain && !session.RewardUsed)
        {
            await HandleRoomRewardSwitch(player, run, session, rng);
            if (!session.RewardUsed) return;
            await MarkActivated(player, session.RewardObjectId);
            // Fountain-use effects: +40 Maximum Resolve, random Minor Boon, random Minor Affliction.
            SanctumCombat.OnFountainUsed(run);
            // Name the Boon/Affliction behind it, as the fountain's own line only tells the Resolve.
            foreach (var (trigger, pool) in new[] { ("BoonRandomMinorBoonOnFountainUse", SanctumTables.MinorBoons),
                ("AfflictionAfflictionOnUseFountain", SanctumTables.MinorAfflictions) })
            {
                if (!run.HasEffect(trigger)) continue;
                GrantTracked(run, pool, rng);
            }
            SaveRun(player, run);
            await FlushEffectChanges(player, run);
            await SanctumWire.SyncCombatHud(player, run);
            return;
        }
        bool wasUsed = session.RewardUsed;
        await HandleRoomRewardSwitch(player, run, session, rng);
        if (!wasUsed && session.RewardUsed) await MarkActivated(player, session.RewardObjectId);
    }

    async Task HandleRoomRewardSwitch(Player player, SanctumRun run, RoomSession session, Random rng)
    {
        switch (session.RewardType)
        {
            case SanctumTables.RewardFountain:
                if (session.RewardUsed || run.CurrentRewardClaimed) return;
                session.RewardUsed = true;
                run.CurrentRewardClaimed = true;
                SanctumCombat.RestoreResolve(run, (int)Math.Round(run.MaxResolve * 0.25));
                SaveRun(player, run);
                await SanctumWire.SyncCombatHud(player, run);
                break;

            case SanctumTables.RewardCurseFountain:
                if (session.RewardUsed || run.CurrentRewardClaimed) return;
                session.RewardUsed = true;
                run.CurrentRewardClaimed = true;
                SanctumCombat.RestoreResolve(run, (int)Math.Round(run.MaxResolve * 0.50));
                GrantTracked(run, SanctumTables.MinorAfflictions, rng);
                SaveRun(player, run);
                await SanctumWire.SyncCombatHud(player, run);
                break;

            case SanctumTables.RewardBoonFountain:
                if (session.RewardUsed || run.CurrentRewardClaimed) return;
                // Unassuming Brick / Tight Choker: no Boon to give, so the fountain stays for later.
                if (BoonBlocker(run) is not null) return;
                session.RewardUsed = true;
                run.CurrentRewardClaimed = true;
                GrantTracked(run, SanctumTables.MinorBoons, rng);
                SaveRun(player, run);
                await SanctumWire.SyncCombatHud(player, run);
                break;

            case SanctumTables.RewardRainbowFountain:
                if (session.RewardUsed || run.CurrentRewardClaimed) return;
                session.RewardUsed = true;
                run.CurrentRewardClaimed = true;
                SanctumCombat.GainInspiration(run, 200);
                RemoveRandomAffliction(run, rng);
                GrantTracked(run, SanctumTables.MinorBoons, rng);
                SaveRun(player, run);
                await SanctumWire.SyncCombatHud(player, run);
                break;

            case SanctumTables.RewardMerchant:
                await OpenMerchantWindow(player, run, session, rng);
                break;

            case SanctumTables.RewardDeal:
                if (session.RewardUsed || run.CurrentRewardClaimed) return;
                await OpenPactWindow(player, run, session, rng);
                break;

            case SanctumTables.RewardDeferral:
                if (session.RewardUsed || run.CurrentRewardClaimed) return;
                await OpenOfferWindow(player, run, session, rng);
                break;
        }
    }

    SelectionState SetSelection(RoomSession session, uint key, byte kind, int? picks, byte flag, int bossOfferIndex = -1,
        List<int>? merchantShown = null, List<int>? pactRows = null)
    {
        var state = new SelectionState
        {
            Key = key,
            Kind = kind,
            Flag = flag,
            PicksRemaining = picks ?? -1,
            BossOfferIndex = bossOfferIndex,
            MerchantShown = merchantShown,
            PactRows = pactRows,
        };
        lock (session.StepGate) session.Selections[key] = state;
        return state;
    }

    Task SendSelectionWindow(Player player, RoomSession session, uint key, byte kind, int? picks,
        IReadOnlyList<SanctumWire.SelectionEntry> entries, byte flag = 0, int bossOfferIndex = -1,
        List<int>? merchantShown = null, List<int>? pactRows = null)
    {
        SetSelection(session, key, kind, picks, flag, bossOfferIndex, merchantShown, pactRows);
        return SanctumWire.SendSelection(player, key, kind, picks, entries, flag);
    }

    static void PriceMerchantItem(SanctumRun run, SanctumRun.MerchantItem item, int baseCost)
    {
        item.BaseCost = baseCost;
        item.CostAureus = SanctumCombat.ScaleMerchantPrice(run, baseCost);
        item.PricePct = item.CostAureus == baseCost ? 0
            : (int)Math.Round(item.CostAureus * 100.0 / baseCost - 100.0, MidpointRounding.AwayFromZero);
    }

    void EnsureMerchantStock(Player player, SanctumRun run, Random rng)
    {
        // Reprice unsold stock against current merchant-cost modifiers (e.g. buying Silver Tongue immediately
        // discounts the remaining items in the same merchant window).
        foreach (var existing in run.CurrentMerchantStock)
            if (!existing.Purchased && existing.BaseCost > 0)
                PriceMerchantItem(run, existing, existing.BaseCost);

        // Shop reroll (BoonCanRerollMerchantShop): once per Merchant, a sold-out or unaffordable shop is restocked.
        if (run.CurrentMerchantStock.Count > 0 && !run.MerchantRerolled && run.HasEffect("BoonCanRerollMerchantShop")
            && !run.HasEffect("BoonNextMerchantItemFree")
            && !run.CurrentMerchantStock.Any(m => !m.Purchased && run.Aureus >= m.CostAureus))
        {
            run.MerchantRerolled = true;
            run.CurrentMerchantStock.Clear();
        }
        if (run.CurrentMerchantStock.Count > 0) return;

        int slots = Math.Max(1, 3 + run.Relics.AdditionalMerchantChoices);
        if (run.HasEffect("AfflictionMerchantFewerChoices")) slots = Math.Max(1, (slots + 1) / 2);
        if (run.HasEffect("AfflictionMerchantOneItem")) slots = 1;
        bool includeHeal = slots >= 2;
        if (includeHeal)
        {
            // Retail's first merchant slot is the MerchantHeal display override: Gain 50 Resolve for 200 base Aureus.
            var heal = new SanctumRun.MerchantItem
            {
                Kind = "Resolve",
                HealAmount = 50,
                DisplayOverride = 4,
                Label = "Gain 50 Resolve",
            };
            PriceMerchantItem(run, heal, 200);
            run.CurrentMerchantStock.Add(heal);
        }

        // Reserve the final slot for a rolled Sanctum Relic when the shop has at least 3 choices (matching retail 200/360/400).
        SanctumRun.MerchantItem? relicOffer = null;
        if (slots >= 3 && SanctumRelics.RollRelic(player, run.AreaLevel, rng) is { } rolledRelic
            && ItemsFor(player).ByHash(rolledRelic.TypeHash) is { } relicBase
            && SanctumTables.RelicPurchaseOverrides.TryGetValue(relicBase.Id, out int relicOverride))
        {
            relicOffer = new SanctumRun.MerchantItem
            {
                Kind = "Relic",
                DisplayOverride = relicOverride,
                RelicBaseId = relicBase.Id,
                RelicMods = [.. rolledRelic.Mods.Select(m => new SanctumRun.MerchantRelicMod { Hash = m.Hash, Values = [.. m.Values] })],
                Label = relicBase.Name,
            };
            PriceMerchantItem(run, relicOffer, 400);
        }

        int boonSlots = slots - (includeHeal ? 1 : 0) - (relicOffer is not null ? 1 : 0);
        for (int i = 0; i < boonSlots; i++)
        {
            var pool = i == 0 && rng.Next(100) < 25 ? SanctumTables.MajorBoons : SanctumTables.MinorBoons;
            var available = pool.Where(e => !run.ActiveEffectRows.Contains(e.Row)
                && !run.CurrentMerchantStock.Any(m => m.EffectRow == e.Row)).ToArray();
            if (available.Length == 0) continue;
            var pick = available[rng.Next(available.Length)];
            int baseCost = pick.IsMajor ? 360 : 180;
            var boon = new SanctumRun.MerchantItem
            {
                Kind = "Boon",
                EffectRow = pick.Row,
                Label = $"{pick.Name} ({pick.Description})",
            };
            PriceMerchantItem(run, boon, baseCost);
            run.CurrentMerchantStock.Add(boon);
        }

        if (relicOffer is not null)
            run.CurrentMerchantStock.Add(relicOffer);
    }

    /// <summary>Divinia: opens the native Merchant window (mode 13, kind 0) on the unsold items and their prices.</summary>
    async Task OpenMerchantWindow(Player player, SanctumRun run, RoomSession session, Random rng, bool refreshIfEmpty = false)
    {
        EnsureMerchantStock(player, run, rng);
        SaveRun(player, run);
        bool free = run.HasEffect("BoonNextMerchantItemFree");
        var shown = new List<int>();
        var entries = new List<SanctumWire.SelectionEntry>();
        for (int i = 0; i < run.CurrentMerchantStock.Count; i++)
        {
            var item = run.CurrentMerchantStock[i];
            if (item.Purchased) continue;
            int listPrice = item.BaseCost > 0 ? item.BaseCost : item.CostAureus;
            int pct = item.BaseCost > 0 ? item.PricePct : 0;
            int price = free ? 0 : listPrice;
            if (item.Kind == "Boon")
            {
                if (item.EffectRow < 0) continue;
                shown.Add(i);
                entries.Add(new(price, [], [item.EffectRow], DisplayOverride: item.DisplayOverride)
                {
                    PricePct = free ? 0 : pct,
                });
            }
            else if (item.Kind is "Resolve" or "Inspiration")
            {
                int amount = item.HealAmount > 0 ? item.HealAmount : 50;
                shown.Add(i);
                entries.Add(new(price, [], [], DisplayOverride: item.DisplayOverride)
                {
                    PricePct = free ? 0 : pct,
                    ResolveHeal = item.Kind == "Resolve" ? amount : 0,
                    InspirationHeal = item.Kind == "Inspiration" ? amount : 0,
                });
            }
            else if (item.Kind == "Relic" && !string.IsNullOrEmpty(item.RelicBaseId) && item.DisplayOverride >= 0)
            {
                shown.Add(i);
                var records = item.RelicMods
                    .Select(m => new SanctumWire.SelectionRecord(m.Hash, m.Values))
                    .ToList();
                entries.Add(new(price, [], [], DisplayOverride: item.DisplayOverride)
                {
                    PricePct = free ? 0 : pct,
                    Records = records,
                });
            }
        }
        if (entries.Count == 0)
        {
            lock (session.StepGate) session.Selections.Remove(session.RewardObjectId);
            if (refreshIfEmpty && session.RewardObjectId != 0)
                await SanctumWire.SendSelection(player, session.RewardObjectId, SanctumWire.SelectionMerchant, 0, [], 0);
            return;
        }
        await SendSelectionWindow(player, session, session.RewardObjectId, SanctumWire.SelectionMerchant, null, entries,
            merchantShown: shown);
    }

    async Task GrantPurchasedRelic(Player player, SanctumRun run, SanctumRun.MerchantItem offer)
    {
        if (ItemsFor(player).Find(offer.RelicBaseId) is not { Supported: true } bt) return;
        int ilvl = Math.Clamp(run.AreaLevel, 68, 86);
        var mods = offer.RelicMods
            .Select(m => new ItemMod(ModSection.Explicit, m.Hash, [.. m.Values]))
            .ToList();
        var relic = ItemCatalog.Create(bt) with
        {
            ItemLevel = (byte)ilvl,
            Rarity = mods.Count > 0 ? ItemRarity.Magic : ItemRarity.Normal,
            Identified = true,
            Mods = mods,
        };

        var inv = ItemsOf(player);
        var shape = ShapeOf(relic) ?? new(1, 1, "");
        bool expandedGranted = ExpandedInventoryGranted(player);
        byte destRow = PlayerInventories.MainInventory;
        InventoryItem? placed = null;
        Saves.Atomically(() =>
        {
            byte row = PlayerInventories.MainInventory;
            var cell = inv.FreeCell(row, shape.Width, shape.Height, ShapeOf);
            if (cell is null && expandedGranted)
            {
                row = PlayerInventories.ExpandedInventory;
                cell = inv.FreeCell(row, shape.Width, shape.Height, ShapeOf);
            }
            if (cell is not { } dest) return;
            destRow = row;
            placed = inv.Add(row, dest.X, dest.Y, relic);
        });
        if (placed is not null)
        {
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(destRow), inv.NextRevision(destRow), [], [placed]),
                $"0x00bf inventory {PlayerInventories.InventoryId(destRow)}: Merchant Relic {placed.Id} at ({placed.X}, {placed.Y})");
            return;
        }
        await DropGroundItem(player, player.Walk.Position(AreaTime(player)), relic, "Sanctum Merchant Relic");
    }

    async Task BuyMerchantItem(Player player, SanctumRun run, RoomSession session, SelectionState sel, int slot)
    {
        SanctumRun.MerchantItem? item = null;
        bool free = false;
        lock (session.StepGate)
        {
            if (sel.Key != session.RewardObjectId || sel.Kind != SanctumWire.SelectionMerchant) return;
            if (sel.MerchantShown is not { } shown || slot < 0 || slot >= shown.Count) return;
            int stockIndex = shown[slot];
            if (stockIndex < 0 || stockIndex >= run.CurrentMerchantStock.Count) return;
            var candidate = run.CurrentMerchantStock[stockIndex];
            if (candidate.Purchased) return;
            if (candidate.Kind == "Boon" && SanctumTables.EffectsByRow.TryGetValue(candidate.EffectRow, out var bought)
                && bought.IsBoon && BoonBlocker(run) is not null) return;
            free = run.HasEffect("BoonNextMerchantItemFree");
            int paid = free ? 0 : candidate.CostAureus;
            if (run.Aureus < paid) return;
            // Invalidate the current slot mapping synchronously before awaiting so duplicate confirms cannot slip through.
            sel.MerchantShown = null;
            run.Aureus -= paid;
            candidate.Purchased = true;
            item = candidate;
        }
        if (item is null) return;

        if (free) run.ConsumeEffect("BoonNextMerchantItemFree");
        run.ConsumeEffect("BoonGoldPerRoomRemovedAtMerchant"); // "removed when you purchase something from the Merchant"
        switch (item.Kind)
        {
            case "Resolve":
                SanctumCombat.RestoreResolve(run, item.HealAmount > 0 ? item.HealAmount : 50);
                break;
            case "Inspiration":
                SanctumCombat.GainInspiration(run, item.HealAmount > 0 ? item.HealAmount : 50);
                break;
            case "RemoveAffliction":
                RemoveRandomAffliction(run, Random.Shared);
                break;
            case "Relic":
                // Persist deducted Aureus and purchased stock to the Tome before granting the Relic to inventory.
                SaveRun(player, run);
                FlushRun(player, notify: false);
                await GrantPurchasedRelic(player, run, item);
                break;
            default:
                if (item.EffectRow >= 0 && run.AddEffect(item.EffectRow)) run.PendingAddedEffects.Add(item.EffectRow);
                break;
        }
        bool effectsChanged = run.PendingAddedEffects.Count > 0 || run.PendingRemovedEffects.Count > 0;
        SaveRun(player, run);
        await FlushEffectChanges(player, run);
        if (SanctumTables.SanctumRulesRow is { } row)
        {
            await SanctumWire.SendAureus(player, row, run.Aureus, run.RoomAureus);
            await SanctumWire.SendResolve(player, row, run.Resolve, run.MaxResolve, run.Inspiration);
            if (effectsChanged) await SanctumWire.SendEffectsBitmask(player, row, run.ActiveEffectRows);
        }
        // Refresh the window on what is left (sending an empty selection when sold out).
        await OpenMerchantWindow(player, run, session, Random.Shared, refreshIfEmpty: true);
    }

    /// <summary>Accursed Pact: opens the native Pact window (mode 13, kind 1, one pick) on up to three unowned Pacts.</summary>
    async Task OpenPactWindow(Player player, SanctumRun run, RoomSession session, Random rng)
    {
        if (session.RewardUsed || run.CurrentRewardClaimed) return;
        List<int>? rows = null;
        lock (session.StepGate)
        {
            if (session.Selections.TryGetValue(session.RewardObjectId, out var existing) && existing.PactRows is { Count: > 0 })
                rows = existing.PactRows;
        }
        if (rows is null)
            rows = [.. SanctumTables.Pacts.Where(p => !run.ActiveEffectRows.Contains(p.Row)).OrderBy(_ => rng.Next()).Take(3).Select(p => p.Row)];
        if (rows.Count == 0) return;

        var entries = rows.Select(r => new SanctumWire.SelectionEntry(0, [], [r])).ToList();
        await SendSelectionWindow(player, session, session.RewardObjectId, SanctumWire.SelectionPact, 1, entries,
            pactRows: rows);
    }

    async Task TakePact(Player player, SanctumRun run, RoomSession session, SelectionState sel, int slot)
    {
        int row = -1;
        List<int> remaining;
        lock (session.StepGate)
        {
            if (session.RewardUsed || run.CurrentRewardClaimed || sel.Key != session.RewardObjectId
                || sel.Kind != SanctumWire.SelectionPact || sel.PicksRemaining <= 0) return;
            if (sel.PactRows is not { } rows || slot < 0 || slot >= rows.Count) return;
            row = rows[slot];
            rows.RemoveAt(slot);
            remaining = [.. rows];
            session.RewardUsed = true;
            run.CurrentRewardClaimed = true;
            sel.PicksRemaining = 0;
        }
        if (run.AddEffect(row)) run.PendingAddedEffects.Add(row);
        SaveRun(player, run);
        await FlushEffectChanges(player, run);
        var entries = remaining.Select(r => new SanctumWire.SelectionEntry(0, [], [r])).ToList();
        await SendSelectionWindow(player, session, session.RewardObjectId, SanctumWire.SelectionPact, 0, entries,
            sel.Flag, pactRows: remaining);
        if (SanctumTables.SanctumRulesRow is { } ruleRow)
        {
            await SanctumWire.SendResolve(player, ruleRow, run.Resolve, run.MaxResolve, run.Inspiration);
            await SanctumWire.SendEffectsBitmask(player, ruleRow, run.ActiveEffectRows);
        }
        await MarkActivated(player, session.RewardObjectId);
    }

    /// <summary>Divinia (SanctumNPCMerchant) in a Merchant reward room: a click opens her shop instead of a dialogue.</summary>
    public async Task<bool> OnNpcTalk(Player player, uint id, SpawnedNpc npc)
    {
        if (npc.Npc.Id != SanctumTables.DiviniaMerchantNpcId || !SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return false;
        if (SessionOf(player) is not { } session || session.RewardObjectId != id || session.RewardType != SanctumTables.RewardMerchant) return false;
        var run = LoadRun(player);
        if (run is not { Active: true }) return false;
        await OpenMerchantWindow(player, run, session, Random.Shared);
        return true;
    }

    static List<SanctumRun.DeferredOffer> BuildOfferChoices(SanctumRun run, int[]? shownCategories, Random rng,
        bool existingPreview)
    {
        var choices = new List<SanctumRun.DeferredOffer>();
        if (shownCategories is not null)
        {
            for (int slot = 0; slot < shownCategories.Length; slot++)
            {
                if (shownCategories[slot] < 0) continue;
                var mapped = slot == 0 ? NowOffer(run.CurrentFloor, shownCategories[slot], rng, existingPreview)
                    : OfferOfCategory(run.CurrentFloor, shownCategories[slot], endOfSanctum: slot == 2, rng, existingPreview);
                if (mapped is not null && (mapped.DeferredRewardRow < 0 || choices.All(o => o.DeferredRewardRow != mapped.DeferredRewardRow)))
                    choices.Add(mapped);
            }
        }
        var nowFallback = choices.Count == 0
            ? SanctumTables.NowRewards
                .Where(n => SanctumTables.OfferedOnFloor(n.RewardCategoryRow, run.CurrentFloor, existingPreview: false))
                .Select(n => n.RewardCategoryRow).Distinct().ToArray()
            : [];
        for (int tries = 0; tries < 20 && choices.Count < 3; tries++)
        {
            var offer = choices.Count == 0 && nowFallback.Length > 0
                ? NowOffer(run.CurrentFloor, nowFallback[rng.Next(nowFallback.Length)], rng, existingPreview: false)
                : RollDeferredOffer(run.CurrentFloor, rng);
            if (offer is null) continue;
            if (offer.DeferredRewardRow >= 0 && choices.Any(o => o.DeferredRewardRow == offer.DeferredRewardRow)) continue;
            if (offer.DisplayOverrideRow >= 0 && choices.Any(o => o.DisplayOverrideRow == offer.DisplayOverrideRow)) continue;
            choices.Add(offer);
        }
        return choices;
    }

    /// <summary>Offer pedestal: opens the native Offer window (mode 13, kind 2, one pick) on three deferred rewards.</summary>
    async Task OpenOfferWindow(Player player, SanctumRun run, RoomSession session, Random rng)
    {
        if (session.RewardUsed || run.CurrentRewardClaimed) return;
        if (run.CurrentDeferralChoices.Count == 0)
        {
            // The choices are the room's own, as its Sanctum Map entry shows them (RoomNode.DeferredCategoryRows: one
            // currency per slot: right now, end of the Floor, on completing the Sanctum). Saved previews may predate
            // the Sextant migration and still name Veiled Scarabs; fresh fallback rolls never do.
            var categories = run.CurrentNode()?.DeferredCategoryRows;
            run.CurrentDeferralChoices.AddRange(BuildOfferChoices(run, categories, rng, existingPreview: categories is not null));
            SaveRun(player, run);
        }
        if (run.CurrentDeferralChoices.Count == 0) return;
        var entries = OfferEntries(run.CurrentDeferralChoices);
        await SendSelectionWindow(player, session, session.RewardObjectId, SanctumWire.SelectionOffer, 1, entries, flag: 0);
    }

    /// <summary>Boss Room Treasure pedestal (reward_final_01.arm): opens an independently keyed Offer window with flag = 1.</summary>
    async Task OpenBossOfferWindow(Player player, SanctumRun run, RoomSession session, uint pedestalId, int pedestalIndex, Random rng)
    {
        while (run.CurrentBossOffers.Count <= pedestalIndex)
            run.CurrentBossOffers.Add(new SanctumRun.BossOfferPedestal());
        var pedestal = run.CurrentBossOffers[pedestalIndex];
        if (pedestal.Claimed) return;
        if (pedestal.Choices.Count == 0)
        {
            pedestal.Choices.AddRange(BuildOfferChoices(run, null, rng, existingPreview: false));
            SaveRun(player, run);
        }
        if (pedestal.Choices.Count == 0) return;
        var entries = OfferEntries(pedestal.Choices);
        await SendSelectionWindow(player, session, pedestalId, SanctumWire.SelectionOffer, 1, entries, flag: 1,
            bossOfferIndex: pedestalIndex);
    }

    static List<SanctumWire.SelectionEntry> OfferEntries(IReadOnlyList<SanctumRun.DeferredOffer> choices) =>
        choices.Select(o => o.DisplayOverrideRow >= 0
            ? new SanctumWire.SelectionEntry(0, [], [], DisplayOverride: o.DisplayOverrideRow)
            : new SanctumWire.SelectionEntry(0, [o.DeferredRewardRow], [])).ToList();

    async Task TakeOffer(Player player, SanctumRun run, RoomSession session, SelectionState sel, int slot)
    {
        SanctumRun.DeferredOffer offer;
        List<SanctumWire.SelectionEntry> remainingEntries;
        lock (session.StepGate)
        {
            if (session.RewardUsed || run.CurrentRewardClaimed || sel.Key != session.RewardObjectId
                || sel.Kind != SanctumWire.SelectionOffer || sel.PicksRemaining <= 0) return;
            if (slot < 0 || slot >= run.CurrentDeferralChoices.Count) return;
            offer = run.CurrentDeferralChoices[slot];
            session.RewardUsed = true;
            run.CurrentRewardClaimed = true;
            sel.PicksRemaining = 0;
            run.CurrentDeferralChoices.RemoveAt(slot);
            remainingEntries = OfferEntries(run.CurrentDeferralChoices);
        }
        await FinalizeOfferSelection(player, run, session, sel.Key, sel.Flag, offer, remainingEntries, sel.BossOfferIndex);
    }

    async Task TakeBossOffer(Player player, SanctumRun run, RoomSession session, SelectionState sel, int pedestalIndex, int slot)
    {
        SanctumRun.DeferredOffer offer;
        List<SanctumWire.SelectionEntry> remainingEntries;
        lock (session.StepGate)
        {
            if (sel.Kind != SanctumWire.SelectionOffer || sel.PicksRemaining <= 0) return;
            if (pedestalIndex < 0 || pedestalIndex >= run.CurrentBossOffers.Count) return;
            var pedestal = run.CurrentBossOffers[pedestalIndex];
            if (pedestal.Claimed || slot < 0 || slot >= pedestal.Choices.Count) return;
            offer = pedestal.Choices[slot];
            pedestal.Claimed = true;
            sel.PicksRemaining = 0;
            pedestal.Choices.RemoveAt(slot);
            remainingEntries = OfferEntries(pedestal.Choices);
        }
        await FinalizeOfferSelection(player, run, session, sel.Key, sel.Flag, offer, remainingEntries, pedestalIndex);
    }

    async Task FinalizeOfferSelection(Player player, SanctumRun run, RoomSession session, uint key, byte flag,
        SanctumRun.DeferredOffer offer, List<SanctumWire.SelectionEntry> remainingEntries, int bossOfferIndex)
    {
        if (offer.Timing == "Now")
        {
            SaveRun(player, run);
            FlushRun(player, notify: false);
            await SendSelectionWindow(player, session, key, SanctumWire.SelectionOffer, 0, remainingEntries, flag, bossOfferIndex);
            await MarkActivated(player, key);
            await ClaimDeferredRewards(player, run, [offer], "Offer", player.Walk.Position(AreaTime(player)));
            return;
        }
        if (offer.Timing == "Floor") run.DeferredEndOfFloor.Add(offer);
        else run.DeferredEndOfSanctum.Add(offer);
        SaveRun(player, run);
        if (SanctumTables.SanctumRulesRow is { } ruleRow && offer.DeferredRewardRow >= 0)
            await SanctumWire.SendAddDeferredReward(player, ruleRow, offer.DeferredRewardRow);
        await SendSelectionWindow(player, session, key, SanctumWire.SelectionOffer, 0, remainingEntries, flag, bossOfferIndex);
        await FlushEffectChanges(player, run);
        await MarkActivated(player, key);
    }

    /// <summary>C→S op 2: a confirmed choice in the vendor frame, keyed by the reward object the window was opened for.</summary>
    async Task OnSelection(Player player, uint key, int slot)
    {
        if (SessionOf(player) is not { } session || key == 0) return;
        SelectionState? sel;
        lock (session.StepGate) session.Selections.TryGetValue(key, out sel);
        if (sel is null) return;
        var run = LoadRun(player);
        if (run is null || !run.Active) return;
        Console.WriteLine($"[sanctum] selection key 0x{key:x} slot {slot} (kind {sel.Kind}, flag {sel.Flag}, reward type {session.RewardType})");
        if (sel.Kind == SanctumWire.SelectionMerchant && key == session.RewardObjectId && session.RewardType == SanctumTables.RewardMerchant)
            await BuyMerchantItem(player, run, session, sel, slot);
        else if (sel.Kind == SanctumWire.SelectionOffer && sel.BossOfferIndex >= 0
            && session.BossOfferPedestals.TryGetValue(key, out int bossIdx) && bossIdx == sel.BossOfferIndex)
            await TakeBossOffer(player, run, session, sel, bossIdx, slot);
        else if (sel.Kind == SanctumWire.SelectionOffer && key == session.RewardObjectId && session.RewardType == SanctumTables.RewardDeferral)
            await TakeOffer(player, run, session, sel, slot);
        else if (sel.Kind == SanctumWire.SelectionPact && key == session.RewardObjectId && session.RewardType == SanctumTables.RewardDeal)
            await TakePact(player, run, session, sel, slot);
    }

    /// <summary>The offer of one currency (a SanctumDeferredRewardCategories row): its End of Floor reward
    /// (DeferralCategory 6), or End of Sanctum (7) for <paramref name="endOfSanctum"/>, either when the other has none;
    /// the stack size grows with the floor (five sizes per currency).</summary>
    /// <summary>A "right now" offer of one currency: its SanctumSelectionDisplayOverride sizes (three to five), the larger
    /// ones deeper in the Sanctum.</summary>
    static SanctumRun.DeferredOffer? NowOffer(int floor, int category, Random rng, bool existingPreview)
    {
        if (!SanctumTables.OfferedOnFloor(category, floor, existingPreview)
            || !SanctumTables.DeferredCategories.TryGetValue(category, out var cat)) return null;
        var tiers = SanctumTables.NowRewards.Where(n => n.RewardCategoryRow == category).OrderBy(n => n.StackCount).ToArray();
        if (tiers.Length == 0) return null;
        var chosen = tiers[Math.Clamp(floor + rng.Next(0, 2), 0, tiers.Length - 1)];
        return new SanctumRun.DeferredOffer
        {
            Timing = "Now",
            BaseItemId = cat.BaseItemId,
            DisplayName = cat.Name,
            StackCount = chosen.StackCount,
            DisplayOverrideRow = chosen.Row,
        };
    }

    static SanctumRun.DeferredOffer? OfferOfCategory(int floor, int category, bool endOfSanctum, Random rng, bool existingPreview)
    {
        if (!SanctumTables.OfferedOnFloor(category, floor, existingPreview)
            || !SanctumTables.DeferredCategories.TryGetValue(category, out var cat)) return null;
        int want = endOfSanctum ? SanctumTables.CategoryDeferredSanctum : SanctumTables.CategoryDeferredFloor;
        var rows = SanctumTables.DeferredRewards.Where(r => r.RewardCategoryRow == category).ToArray();
        var tiers = rows.Where(r => r.EffectCategory == want).OrderBy(r => r.StackCount).ToArray();
        if (tiers.Length == 0) tiers = [.. rows.OrderBy(r => r.StackCount)];
        if (tiers.Length == 0) return null;
        var chosen = tiers[Math.Clamp(floor + rng.Next(0, 2), 0, tiers.Length - 1)];
        return new SanctumRun.DeferredOffer
        {
            Timing = chosen.EffectCategory == SanctumTables.CategoryDeferredSanctum ? "Sanctum" : "Floor",
            BaseItemId = cat.BaseItemId,
            DisplayName = cat.Name,
            StackCount = chosen.StackCount,
            DeferredRewardRow = chosen.Row,
        };
    }

    static SanctumRun.DeferredOffer RollDeferredOffer(int floor, Random rng)
    {
        bool endOfSanctum = floor >= 2 && rng.Next(100) < 55;
        int targetCat = endOfSanctum ? SanctumTables.CategoryDeferredSanctum : SanctumTables.CategoryDeferredFloor;
        var candidates = SanctumTables.DeferredRewards
            .Where(r => r.EffectCategory == targetCat && SanctumTables.OfferedOnFloor(r.RewardCategoryRow, floor))
            .ToArray();

        if (candidates.Length == 0)
            candidates = [.. SanctumTables.DeferredRewards.Where(r => SanctumTables.OfferedOnFloor(r.RewardCategoryRow, floor))];

        if (candidates.Length == 0)
            return new SanctumRun.DeferredOffer { Timing = endOfSanctum ? "Sanctum" : "Floor", BaseItemId = "Metadata/Items/Currency/CurrencyRerollRare", DisplayName = "Chaos Orbs", StackCount = 4 + floor * 2, DeferredRewardRow = -1 };

        var category = candidates[rng.Next(candidates.Length)].RewardCategoryRow;
        var tiers = candidates.Where(c => c.RewardCategoryRow == category).OrderBy(c => c.StackCount).ToArray();
        int tier = Math.Clamp(floor + rng.Next(0, 2), 0, tiers.Length - 1);
        var chosen = tiers[tier];
        var cat = SanctumTables.DeferredCategories[chosen.RewardCategoryRow];
        return new SanctumRun.DeferredOffer
        {
            Timing = endOfSanctum ? "Sanctum" : "Floor",
            BaseItemId = cat.BaseItemId,
            DisplayName = cat.Name,
            StackCount = chosen.StackCount,
            DeferredRewardRow = chosen.Row,
        };
    }

    async Task ClaimDeferredRewards(Player player, SanctumRun run, List<SanctumRun.DeferredOffer> offers, string label, (int X, int Y) at)
    {
        if (offers.Count == 0)
        {
            return;
        }

        var toClaim = offers.ToList();
        offers.Clear();
        SaveRun(player, run);
        FlushRun(player, notify: false);

        int dropped = 0;
        foreach (var offer in toClaim)
        {
            var bt = Items.Find(offer.BaseItemId);
            if (bt is not { Supported: true }) continue;
            int qty = offer.StackCount;

            // Prepared here so the log names what drops; the ground add does not prepare it again.
            var item = GameEvents.PrepareGroundItem(player,
                ItemCatalog.Create(bt) with { StackSize = (ushort)Math.Clamp(qty, 1, ushort.MaxValue) });
            string name = item.TypeHash == bt.Hash
                ? offer.DisplayName : ItemsFor(player).ByHash(item.TypeHash)?.Name ?? offer.DisplayName;
            await DropGroundItem(player, at, item, $"Sanctum {label} Reward ({item.StackSize}x {name})");
            dropped++;
        }
        if (SanctumTables.SanctumRulesRow is { } ruleRow)
            foreach (var offer in toClaim)
                if (offer.DeferredRewardRow >= 0)
                    await SanctumWire.SendRemoveDeferredReward(player, ruleRow, offer.DeferredRewardRow);
    }

    static SanctumTables.PersistentEffectInfo? PickUnowned(SanctumRun run, IReadOnlyList<SanctumTables.PersistentEffectInfo> pool, Random rng)
    {
        var unowned = pool.Where(e => !run.ActiveEffectRows.Contains(e.Row)).ToArray();
        return unowned.Length == 0 ? null : unowned[rng.Next(unowned.Length)];
    }

    /// <summary>A random effect of <paramref name="pool"/> through the gain rules, and everything that came of it (the
    /// effect, what Silver Chalice / Glass Shard / Crystal Shard turned it into, Accursed Prism's extra), all queued
    /// for the client.</summary>
    static List<SanctumTables.PersistentEffectInfo> GrantTracked(SanctumRun run, IReadOnlyList<SanctumTables.PersistentEffectInfo> pool, Random rng)
    {
        var before = run.ActiveEffectRows.ToHashSet();
        GrantRandomEffect(run, pool, rng);
        var gained = new List<SanctumTables.PersistentEffectInfo>();
        foreach (int row in run.ActiveEffectRows)
            if (!before.Contains(row) && SanctumTables.EffectsByRow.TryGetValue(row, out var info))
            {
                gained.Add(info);
                if (!run.PendingAddedEffects.Contains(row)) run.PendingAddedEffects.Add(row);
            }
        return gained;
    }

    /// <summary>The Affliction keeping Boons away (Unassuming Brick, or Tight Choker at its 5), or null.</summary>
    static string? BoonBlocker(SanctumRun run)
    {
        if (run.CanGainBoon()) return null;
        string id = run.HasEffect("AfflictionPreventBoons") ? "AfflictionPreventBoons" : "AfflictionMaximumNumberOfBoons";
        return SanctumTables.EffectsById.TryGetValue(id, out var e) ? e.Name : id;
    }

    static SanctumTables.PersistentEffectInfo? GrantRandomEffect(SanctumRun run, IReadOnlyList<SanctumTables.PersistentEffectInfo> pool, Random rng)
    {
        var pick = PickUnowned(run, pool, rng);
        return pick is not null && run.AddEffect(pick.Row) ? pick : null;
    }

    static void RemoveRandomAffliction(SanctumRun run, Random rng)
    {
        var affs = run.ActiveEffects().Where(e => e.IsAffliction).ToArray();
        if (affs.Length != 0) run.ConsumeEffect(affs[rng.Next(affs.Length)].Id);
    }

    /// <summary>Scales a base drop rate in percent (e.g. 60 for 60%, 135 for 1 + 35%) by increased Relic quantity,
    /// granting guaranteed drops for each full 100% plus a remainder roll.</summary>
    static int RollRelicDropCount(int basePct, int increasedPct, Random rng)
    {
        long scaled = (long)basePct * Math.Max(0, 100 + increasedPct) / 100;
        return (int)Math.Min(int.MaxValue, scaled / 100 + (rng.Next(100) < scaled % 100 ? 1 : 0));
    }

    static async Task DropRolledRelic(Player player, (int X, int Y) at, int areaLevel, Random rng, string log)
    {
        if (SanctumRelics.RollRelic(player, areaLevel, rng) is { } relic)
            await DropGroundItem(player, at, relic, log);
    }

    static async Task DropGroundItem(Player player, (int X, int Y) near, Item item, string log)
    {
        var at = player.Layout.Near(near);
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = player.Instance.Ground.Add(ground, player);
        await SendGroundItem(player, id, ground, log, justDropped: true);
    }

    internal static async Task<uint> SpawnSanctumObject(Player player, string typePath, int x, int y, float rotation, string label, string? model = null,
        bool opened = false)
    {
        uint id = player.TakeObjectId();
        if (SanctumTables.ExplicitObjectSpecs.TryGetValue(typePath, out var spec))
        {
            var states = new StateMachineData(spec.Values, 0, spec.States);
            var explicitObj = new QuestObject(x, y, spec.Components, rotation, Model: model) { StateMachine = states };
            byte[] explicitBlob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(typePath), explicitObj.Blob());
            await SendWorldCreate(player, id, () => explicitBlob, $"0x02bb {label} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
            await EnableInteraction(player, id, spec.Components, label);
            ObjectStatesOf(player)[id] = (spec, states);
            return id;
        }
        // A Chests row without its own extracted .ot takes its parent's (InheritsFrom) components and StateMachine.
        string componentsFrom = typePath;
        var info = QuestObjectTypes.Find(typePath);
        if (info is null
            && ClientTables.TableOrEmpty("Chests").FirstOrDefault(r => r.TextOrNull("Id") == typePath) is { Table: not null } chestRow
            && chestRow.TextOrNull("InheritsFrom") is { } parent
            && QuestObjectTypes.Find(parent) is { } parentInfo)
        {
            info = parentInfo;
            componentsFrom = parent;
        }
        if (info is null) return 0;

        var types = ClientTables.TableOrNull("object_types");
        var shared = ObjectTypes.SharedStates();
        StateMachineData? sm = types is { Count: > 0 } && types.First("type", componentsFrom) is { } row
            ? ObjectTypes.StateMachine(row, shared)
            : null;

        if (!QuestObject.CanSerialize(info.Components, sm is not null)) return 0;

        if (typePath == LyciaAltarType) sm = sm?.Set("enabled", 1).Set("visible", 1);
        var obj = new QuestObject(x, y, info.Components, rotation, Model: model, Opened: opened) { StateMachine = sm };
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(typePath), obj.Blob());
        await SendWorldCreate(player, id, () => blob, $"0x02bb {label} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
        if (!opened) await EnableInteraction(player, id, info.Components, label);
        return id;
    }

    const string MoteType = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumMote";
    /// <summary>Server components of SanctumMote (.ot: Transitionable, Positioned, Animated, Magnetic; Positioned first).
    /// Magnetic's create reader is a plain return (components.json: slot17 "ret"), so it adds no bytes and the blob is
    /// written from the first three.</summary>
    static readonly string[] MoteWriteComponents = ["Positioned", "Transitionable", "Animated"];
    /// <summary>A mote, created transitioned, plays idle and enables its magnet (range 24, strength 150), flying to a player
    /// nearby. The Aureus is already credited (kill or chest): the server takes the mote away once it has reached the player
    /// (in magnet range for <see cref="MoteFlight"/> seconds), so motes do not gather around them, or after
    /// <see cref="MoteLifetime"/> when nobody came for it.</summary>
    const double MoteFlight = 0.7, MoteLifetime = 12, MoteMagnetRange = 24;

    static async Task SpawnAureusMote(Player player, RoomSession session, (int X, int Y) at)
    {
        uint id = player.TakeObjectId();
        var obj = new QuestObject(at.X, at.Y, MoteWriteComponents, TransitionState: 1);
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MoteType), obj.Blob());
        await SendWorldCreate(player, id, () => blob, $"0x02bb Aureus mote 0x{id:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false);
        lock (session.Motes) session.Motes.Add((id, AreaTime(player), at.X, at.Y));
    }

    static async Task RemoveCollectedMotes(Player player, RoomSession session, double now)
    {
        List<uint> expired;
        var here = player.Walk.Position(now);
        bool Done((uint Id, double At, int X, int Y) m) => now - m.At >= MoteLifetime
            || now - m.At >= MoteFlight && DistSq(m.X, m.Y, here.X, here.Y) <= MoteMagnetRange * MoteMagnetRange;
        lock (session.Motes)
        {
            expired = [.. session.Motes.Where(Done).Select(m => m.Id)];
            if (expired.Count == 0) return;
            session.Motes.RemoveAll(Done);
        }
        byte transitionableIndex = (byte)QuestObject.TransitionableIndex(MoteWriteComponents);
        foreach (uint id in expired)
        {
            // Retail steps the mote's Transitionable to state 2 before emitting DestroyObject + RemoveObject.
            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, transitionableIndex, 2),
                $"0x02bc Aureus mote 0x{id:x} transition 2");
            await SendWorldDestroy(player, id, null);
        }
    }

    /// <summary>Explicit-spec objects' StateMachine, kept so "activated" can be sent when used.</summary>
    /// <summary>Per instance (object ids are an instance's own): dropped with the instance, cleared on unload.</summary>
    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<uint, (SanctumTables.ObjectSpec Spec, StateMachineData States)>> ObjectStates = new();

    static ConcurrentDictionary<uint, (SanctumTables.ObjectSpec Spec, StateMachineData States)> ObjectStatesOf(Player player) =>
        ObjectStates.GetOrCreateValue(player.Instance);

    /// <summary>Retail reward objects: shared state "activated" = 1 plays the use animation, disables targeting and
    /// hides the minimap icon (SanctumRewardObjectBase / SanctumFountainBase client blocks).</summary>
    /// <summary>Sets one shared state of an explicit-spec object (the airlock doors' sanctum_ready).</summary>
    internal static async Task SetObjectState(Player player, uint id, string state, int value)
    {
        var objects = ObjectStatesOf(player);
        if (id == 0 || !objects.TryGetValue(id, out var entry)) return;
        int index = Array.IndexOf(entry.Spec.Components, "StateMachine");
        if (index < 0) return;
        var states = entry.States.Set(state, value);
        objects[id] = (entry.Spec, states);
        await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)index, states),
            $"0x02bc Sanctum object 0x{id:x} {state}={value}");
    }

    /// <summary>Shows one player a shared state of an explicit-spec object without changing it for anyone else (the
    /// Foyer doorway, open for the player whose altar holds a run).</summary>
    internal static async Task SendObjectStateTo(Player player, uint id, string state, int value)
    {
        if (id == 0 || !ObjectStatesOf(player).TryGetValue(id, out var entry)) return;
        int index = Array.IndexOf(entry.Spec.Components, "StateMachine");
        if (index < 0) return;
        // 0x02bc is not an EntityMessage: as this player's own world record it stays ordered behind the frame's queued
        // records instead of overtaking them on the socket.
        await SendOwnWorldRecord(player, InstanceEntities.StateMachineUpdate(id, (byte)index, entry.States.Set(state, value)),
            $"0x02bc Sanctum object 0x{id:x} {state}={value} (this player)");
    }

    static async Task MarkActivated(Player player, uint id)
    {
        if (id == 0 || !ObjectStatesOf(player).TryRemove(id, out var entry)) return;
        int index = Array.IndexOf(entry.Spec.Components, "StateMachine");
        if (index < 0) return;
        await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)index, entry.States.Set("activated", 1)),
            $"0x02bc Sanctum reward 0x{id:x} activated");
    }

    /// <summary>
    /// Chest has no 0x2bc reader: as for campaign chests (<c>CampaignChests.Open</c>), the closed chest is removed and
    /// re-created opened under a new id, which plays its open state.
    /// </summary>
    const int ChestBlastResolve = 30;
    const string ChestBlastArt = "Metadata/Effects/Spells/monsters_effects/League_Sanctum/hazards/sml_explosion.ao";

    static Task FlashChestBlast(Player player, (int X, int Y) at) => FlashChestBlastArt(player, at, ChestBlastArt);

    static async Task FlashChestBlastArt(Player player, (int X, int Y) at, string art)
    {
        uint id = player.TakeObjectId();
        var blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, art) { Awake = true }.Blob());
        if (!await SendWorldCreate(player, id, () => blob, null, wake: false, awaitBirth: false)) return;
        await AreaDelay(player, 1.5);
        await SendWorldRemoval(player, id, null);
    }

    static Task ShowChestOpened(Player player, uint oldId, (int X, int Y, float Angle, string Type) chest) =>
        ChestAnimations.Open(player, oldId);

    /// <summary>
    /// Turns on an object's InteractionAction (flags byte 1, reader <c>0x141e218a0</c>), which the create blob writes as 0.
    /// Without it the client never sends a use for <c>SanctumRelicDevice</c> (Relic Altar, fountains, Pact, Offer):
    /// live 2026-11-28 showed no click on any of them while <c>SanctumMapDevice</c> doors were used.
    /// </summary>
    internal static Task EnableInteraction(Player player, uint id, IReadOnlyList<string> components, string label)
    {
        int index = components.ToList().IndexOf("InteractionAction");
        if (id == 0 || index < 0) return Task.CompletedTask;
        return SendWorldRecord(player, id, InstanceEntities.ComponentUpdate(id, (byte)index, [0x01]),
            $"0x02bc {label} 0x{id:x} interaction on");
    }

    /// <summary>Module unload (hot reload or shutdown): runs still changed reach their tomes, then every table is let go.</summary>
    public void Clear()
    {
        foreach (var cache in _runCaches.Values)
            if (cache.Dirty && cache.Owner is { Closed: false } owner)
                try { FlushRun(owner, notify: false); }
                catch (Exception ex) { Console.WriteLine($"[sanctum] unload: run of {owner.Character.Name} not saved: {ex.Message}"); }
        _runCaches.Clear();
        _pendingRooms.Clear();
        _defeated.Clear();
        _sessions.Clear();
        _flaskCharges.Clear();
        ObjectStates.Clear();
        HitSanctumDamageByEffect.Clear();
        Traps.Clear();
    }

    /// <summary>Leaving the area or the game: a changed run reaches its tome now, and a pending defeat is dropped.</summary>
    public Task OnPlayerLeaving(Player player, string why)
    {
        _defeated.TryRemove(player, out _);
        if (TryCache(player, out var cache) && cache.Dirty) FlushRun(player, notify: false);
        return Task.CompletedTask;
    }

    /// <summary>The character has left the game: its run cache and room plan go (the tome holds the run).</summary>
    public Task OnCharacterAtRest(Player player)
    {
        string name = player.Character.Name ?? "";
        _runCaches.TryRemove(name, out _);
        _pendingRooms.TryRemove(name, out _);
        return Task.CompletedTask;
    }
}

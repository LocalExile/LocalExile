using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

// The Allflame run in an encounter area (DeepwaterRun): made at the first entry of an instance, its lanterns shown again
// at every later entry, placements from the client's ruleset actions, light and drowning each tick (DeepwaterLight).
public sealed partial class DeepwaterModule
{
    const string VoyageGroundStatsKey = "Deepwater.voyageGroundStats";

    static Task PlaceVoyageGroundPatches(Player player, DeepwaterRun run)
    {
        IReadOnlyList<Dictionary<uint, int>> cells = [];
        if (run.Voyage && run.Plan is { Voyage: true } plan && plan.Size == run.Board.Size)
            cells = plan.CellStats;
        else if (run.Voyage && run.Plan is null && player.Instance.ContentState.TryGetValue(VoyageGroundStatsKey, out var saved))
        {
            try
            {
                if (JsonSerializer.Deserialize<Dictionary<uint, int>[]>(saved) is { } restored
                    && restored.Length == run.Board.Cells.Count) cells = restored;
            }
            catch (JsonException) { } // Still retire the old objects if the saved stats cannot be read.
        }

        // MapModExtras already lays the area's ground. Only a voyage's chart-local stats are missing from it.
        var rng = new Random(unchecked((int)player.Seed ^ 0x44574744));
        var batch = new List<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats, (int X, int Y) At, double Radius)>();
        foreach (var cell in run.Board.Cells)
            if (cell.Index < cells.Count && cells[cell.Index] is { } stats)
            {
                var mods = new MapMods(stats);
                batch.AddRange(PlanMapGroundPatches(player, mods, (cell.X0, cell.Y0, cell.X1, cell.Y1), rng));
            }
        return ReplaceMapGroundPatches(player, "Deepwater.voyageGroundPatches", batch);
    }

    DeepwaterRun? RunOf(Player player) =>
        player.Instance is { } instance && _runs.TryGetValue(instance, out var run) && DeepwaterGrid.IsEncounter(PlayerOf(player).AreaId) ? run : null;

    async Task StartRun(IModuleContext module, Player player)
    {
        var modPlayer = PlayerOf(player);
        // Dredge left by a run that ended another way (a crash, a relog): gone, unless this is that run, still going.
        if (RunOf(player) is not { Phase: not DeepwaterRun.RunPhase.Ended })
            await DeepwaterDredge.Remove(module, player, live: true, "found at the next entry");
        if (!DeepwaterGrid.IsEncounter(modPlayer.AreaId))
        {
            // A crash or a relog in a run left its flags on.
            var on = DeepwaterConstants.RunFlags.Where(player.Character.HasQuestFlag).ToList();
            // The Sovereign's owner keeps IsMapOwner (DeepwaterHub).
            if (modPlayer.AreaId == HubId) await SyncHub(module, player, on);
            if (on.Count > 0) await SetQuestFlags(player, on, on: false);
            // A chart left active by a crash or a relog (no run waits for it on this connection) goes back (G).
            if (ItemsOf(player).Items(DeepwaterLocker.ActiveRow).Count > 0 && (!_states.TryGetValue(modPlayer, out var deck) || deck.Armed is null))
                await ReturnActive(module, player, "no run is waiting for it");
            return;
        }
        if (player.Instance is not { } instance) return;
        bool made = false;
        DeepwaterRun? run;
        (int X, int Y) firstAt = default;
        List<MapStrongboxes.SpawnRequest>? pendingStrongboxes = null;
        List<MapEssences.DetailedMonolithRequest>? pendingMonoliths = null;
        lock (_runs)
        {
            if (!_runs.TryGetValue(instance, out run))
            {
                if (DeepwaterBoard.Of(player.Layout.Level, module.Log) is not { } board)
                {
                    module.Log($"{modPlayer.Character}: {modPlayer.AreaId}/{modPlayer.Seed} has no generated Deepwater board; no run");
                    return;
                }
                bool voyage = modPlayer.AreaId == DeepwaterConstants.VoyageArea;
                // A run started from the deck plays its plan (DeepwaterStart): its owner holds the lanterns, at its level.
                var planned = PlanOf(instance.Map);
                if (planned is not null && planned.Size != board.Size)
                {
                    module.Log($"{modPlayer.Character}: the plan's {planned.Size}×{planned.Size} board generated as {board.Size}×{board.Size}; its cell effects are not applied");
                }
                // The instance survives module reloads. Keep the chart inputs before the deferred first tick.
                if (voyage && planned is { Voyage: true } && planned.Size == board.Size)
                    instance.ContentState[VoyageGroundStatsKey] = JsonSerializer.Serialize(planned.CellStats);
                int level = planned?.Level ?? Math.Clamp((int)player.Pools.Level, 1, DeepwaterMonsters.MaxLevel);
                var cursedEffects = planned is not null
                    ? DeepwaterCursedDucats.EffectsFor(planned.Global, new Random((int)(player.Seed ^ 0x43555253u)))
                    : DeepwaterCursedDucats.EffectsFor(new Dictionary<uint, int>());
                // The area's own map stats apply this gain to every ordinary spawn. Keep the other ducat modifiers here.
                var monsterStats = cursedEffects.ExtraElementStat is uint element
                    ? cursedEffects.MonsterStats.Where(stat => stat.Key != element).ToDictionary()
                    : cursedEffects.MonsterStats;
                var effects = planned is { Voyage: true } && planned.Size == board.Size
                    ? CellEffects(planned, level, monsterStats)
                    : default;
                var cellRules = planned is not null && planned.Size == board.Size
                    ? DeepwaterChartStats.BuildFor(planned)
                    : default;
                var runMods = DeepwaterMonsters.ModsFor(level, null, monsterStats);
                var (cellRareDucat, cellRareDucatChance) = DeepwaterLoot.RoomRareDucats(board);
                string owner = planned?.Owner ?? modPlayer.Character;
                run = new DeepwaterRun
                {
                    Voyage = voyage, Board = board, Owner = owner, Controller = owner,
                    Total = planned is { LanternTotal: > 0 } ? planned.LanternTotal : DeepwaterLanterns.Total(player, voyage),
                    Level = level, Plan = planned,
                    CellMods = effects.Mods, CellQuantity = effects.Quantity, CellRarity = effects.Rarity,
                    CursedQuantityFactor = cursedEffects.QuantityFactor, CursedRarityFactor = cursedEffects.RarityFactor,
                    RunMods = runMods, CellRareDucat = cellRareDucat, CellRareDucatChance = cellRareDucatChance,
                    CellRules = cellRules.Rules, HasAnyCellDrops = cellRules.HasDrops,
                    HasAnyExpBonus = cellRules.HasExp, HasAnyRareSulphur = cellRules.HasRareSulphur,
                };
                if (planned is not null) run.OnEnd = (members, success) => Finish(module, planned, members, success);
                run.OnDeckArrival = p => EnterPseudoHubDeck(module, p);
                var plan = DeepwaterMonsters.Plan(player.Layout, player.Seed, run, module.Log);
                run.Planned.AddRange(plan);
                run.PlannedPacks = plan.Count;
                (pendingStrongboxes, pendingMonoliths) = DeepwaterLoot.Plan(player, run, module.Log);
                // The first lantern burns beside the start Bathysphere (cell 0's "bathysphere" point; the wiki: placed on
                // entry) and is not one of the run's (G: the tutorial's count starts at 6 with it already lit). It drops
                // once the owner is in the area (FirstLantern); without an anchor the client allows no placement.
                var start = board.Cells[0].Point("bathysphere") ?? board.Cells[0].Point("default") ?? (player.Layout.SpawnX, player.Layout.SpawnY);
                firstAt = player.Layout.Near((start.X - FirstLanternBeside, start.Y));
                run.AwaitingFirstLight = true;
                DeepwaterExtraction.Plan(player, run, start, module.Log);
                DeepwaterVelka.Plan(player, run, module.Log);
                _runs.Add(instance, run);
                made = true;
            }
        }
        if (made)
        {
            module.Log($"{modPlayer.Character}: Allflame {(run.Voyage ? "Voyage" : "Chart")} in {modPlayer.AreaId}/{modPlayer.Seed}, {run.Board.Size}×{run.Board.Size}, {run.Total} lanterns, level {run.Level}"
                + (run.Plan is null ? " (no plan: a random grid)" : $" (planned by {run.Plan.Owner})"));
            if (pendingStrongboxes is { Count: > 0 })
                await MapStrongboxes.SpawnAt(player, pendingStrongboxes, new Random(unchecked((int)(player.Seed ^ 0x44575342))));
            if (pendingMonoliths is { Count: > 0 })
                await MapEssences.SpawnDetailedMonolithsAt(player, pendingMonoliths, new Random(unchecked((int)(player.Seed ^ 0x44574553))));
            // The first tick of a member who is in the area (the steps wait for PlayerSent) starts the first lantern's wait.
            var run0 = run;
            run.After(0, async ticking =>
            {
                run0.After(AreaTime(ticking) + FirstLanternWait, t => FirstLantern(module, t, run0, firstAt));
                await PlaceVoyageGroundPatches(ticking, run0);
            });
        }
        // Set owner/tracker flags BEFORE sending DeepwaterRules mode 3 / mode 2 / mode 1: the client HUD's "Place Lantern"
        // prompt checks IsDeepwaterLanternController (0x1403fbb40) and ignores mode 1 & mode 2 until mode 3 != 3 sets HUD
        // visibility bit 11 (0x1403fbdb0 / 0x1403fbe20 / 0x1403fbf10).
        bool active = run.Phase != DeepwaterRun.RunPhase.Ended;
        bool ownsRun = active && modPlayer.Character.Equals(run.Owner, StringComparison.OrdinalIgnoreCase);
        await SetQuestFlags(player, [DeepwaterConstants.LanternController], on: active && run.ControlsLanterns(modPlayer.Character));
        bool firstOwnerEntry = false;
        if (ownsRun)
        {
            await SetQuestFlags(player, [DeepwaterConstants.MapOwner]);
            lock (run.Gate)
            {
                firstOwnerEntry = !run.OwnerEntered;
                run.OwnerEntered = true;
            }
            // The Maiden Voyage's tracker: a Chart or a Voyage from the deck, at its owner's first entry (G: the triggers, R1 §6).
            if (firstOwnerEntry && run.Plan is { } planned)
            {
                if (planned.Voyage && planned.DiscardCollection)
                {
                    var items = ItemsOf(player);
                    var removed = new List<uint>();
                    QuestFlagCommit? storedFlag = null;
                    await player.Character.QuestGate.WaitAsync();
                    try
                    {
                        // The collection removal and the cleared StoredItems flag commit in the same save.
                        Saves.Atomically(() =>
                        {
                            foreach (var item in items.Items(DeepwaterExtraction.CollectionRow).ToArray())
                                if (items.Remove(DeepwaterExtraction.CollectionRow, item.Id) is not null) removed.Add(item.Id);
                            storedFlag = CommitQuestFlags(player, [DeepwaterConstants.StoredItems], on: false);
                        });
                    }
                    finally { player.Character.QuestGate.Release(); }
                    if (storedFlag is not null) await PublishQuestFlags(player, storedFlag, on: false);
                    if (removed.Count > 0)
                        await SendRow(player, DeepwaterExtraction.CollectionRow, removed, [], "unclaimed collection discarded on Voyage start");
                }
                if (planned.Voyage) await SetQuestFlags(player, [DeepwaterConstants.VoyageExplore]);
                else
                {
                    await SetQuestFlags(player, [DeepwaterConstants.PlaceLanterns]);
                    await SetQuestFlags(player, [DeepwaterConstants.EnterTheChart], on: false);
                    if (!HasLeagueFlag(player, DeepwaterConstants.FirstChartEnteredLeagueFlag))
                        await SetLeagueQuestFlags(player, [DeepwaterConstants.FirstChartEnteredLeagueFlag]);
                }
            }
        }
        else
        {
            bool keepDeckOwner = !active && HubOwner(player);
            if (!keepDeckOwner && player.Character.HasQuestFlag(DeepwaterConstants.MapOwner))
                await SetQuestFlags(player, [DeepwaterConstants.MapOwner], on: false);
        }
        // Always send mode 3 (including 0 at run start) before mode 2 & mode 1 so the Deepwater HUD shows immediately.
        byte hudState = run.Phase == DeepwaterRun.RunPhase.Ended ? (byte)3 : run.CollapseState;
        if (DeepwaterRuleset.Collapse(hudState) is { } collapse)
            await modPlayer.Send(collapse, $"0x02c9 ruleset DeepwaterRules mode 3: {hudState} (sync)");
        foreach (var lantern in run.Snapshot()) await DeepwaterLanterns.Show(module, player, run, lantern, dropping: false);
        await DeepwaterLanterns.SendCount(player, run);
        DeepwaterLanterns.SetTransferBlockers([player], run);
        await DeepwaterLanterns.ShowTransfer(player, run);
        if (DeepwaterCollapse.RemainingTimerSeconds(run, AreaTime(player)) is uint timerLeft and > 0)
            await modPlayer.Send(InstanceTimers.MissionTimer(InstanceTimers.MissionTimerType.Deepwater, timerLeft),
                $"0x0163 mission timer Deepwater: {timerLeft} s (sync)");
        await DeepwaterLoot.Show(player, run);
        await DeepwaterExtraction.Show(player, run);
        await DeepwaterVelka.Show(player, run);
        await DeepwaterLoot.SpawnPointer(player, run);
        await DeepwaterExtraction.SyncFlags(player, run);
        await DeepwaterCursedDucats.SyncFlags(player);
        await DeepwaterProgression.SyncQuestItemFlags(player);
        if (run.Phase != DeepwaterRun.RunPhase.Ended)
        {
            ushort activeEnv = run.CollapseState > 0
                ? (run.Voyage ? DeepwaterConstants.EnvVoyageEscape : DeepwaterConstants.EnvChartEscape)
                : DeepwaterVelka.IsBossFightActive(run)
                    ? DeepwaterConstants.EnvBossEncounter
                    : (run.Voyage ? DeepwaterConstants.EnvVoyageEncounter : DeepwaterConstants.EnvChartEncounter);
            AreaEnvironments.EnsureState(player, DeepwaterConstants.EnvKey, (activeEnv, DeepwaterConstants.EnvTransitionSeconds));
        }
        else
        {
            bool extracting;
            lock (run.Gate)
                extracting = (run.Extracting || run.ExtractionRiders.Count > 0) && Volatile.Read(ref run.EnvClearedAtMs) == 0;
            if (!extracting)
            {
                try
                {
                    await AreaEnvironments.Clear(player, DeepwaterConstants.EnvKey, -1e-7f,
                        "0x00df clear stale Deepwater environment on entry");
                    long clearedAt = Volatile.Read(ref run.EnvClearedAtMs);
                    if (clearedAt != 0 && Environment.TickCount64 - clearedAt < 10_000)
                        await modPlayer.Send(DeepwaterExtraction.BuildDeepwaterEnvClearPacket(),
                            "0x00df clear raced Deepwater environment on entry");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
            }
        }
        await AreaEnvironments.Sync(player, "0x00df sync Deepwater environment on entry");
        if (firstOwnerEntry) Greet(player, run);
        if (run.Phase == DeepwaterRun.RunPhase.Ended && (ClientHasQuestFlag(player, DeepwaterConstants.InPseudoHub)
            || run.Board.OnDeck(player.Walk.Position(AreaTime(player)))))
        {
            if (!ClientHasQuestFlag(player, DeepwaterConstants.InPseudoHub))
                await SetQuestFlags(player, [DeepwaterConstants.InPseudoHub]);
            await EnterPseudoHubDeck(module, player);
        }
    }

    /// <summary>What each cell of a Voyage adds on its own, precomputed once so the per-kill and per-spawn paths only index
    /// arrays: the monsters' map mods with the level's more life and Cursed Ducat stats, and the drops' quantity and rarity
    /// factors (the cell's increased quantity and rarity, and the border mods' more rarity, G).</summary>
    static (MonsterModSet?[]? Mods, double[]? Quantity, double[]? Rarity) CellEffects(DeepwaterPlan plan, int level,
        IReadOnlyDictionary<uint, int>? cursedMonsterStats)
    {
        int count = plan.CellStats.Count;
        var mods = new MonsterModSet?[count];
        var quantity = new double[count];
        var rarity = new double[count];
        for (int i = 0; i < count; i++)
        {
            var map = new MapMods(plan.CellStats[i]);
            var monsterMods = DeepwaterMonsters.ModsFor(level, global::Game.MapMonsterEffects(map), cursedMonsterStats);
            int wisps = map.Get(MapWisps.CountStat) + plan.Global.GetValueOrDefault(MapWisps.CountStat);
            mods[i] = (monsterMods ?? MonsterModSet.None) with
            {
                SpawnAreaStats = new Dictionary<uint, int> { [MapWisps.CountStat] = wisps },
            };
            quantity[i] = Math.Max(0, 100 + map.Quantity) / 100.0;
            rarity[i] = Math.Max(0, 100 + map.Rarity) / 100.0 * Math.Max(0, 100 + map.Get(Stat.ChartItemDropRarityPlusPctFinalFromBorderModifier)) / 100.0;
        }
        return (mods, quantity, rarity);
    }

    /// <summary>G: how long after the owner is in the area the first lantern drops, so its drop clip, light, flare and
    /// Sulphur collection (the mechanic's introduction) play in view rather than under the loading screen; and how far
    /// from the Bathysphere (size 12, its entry capsule 16 cells to the east) it stands, so the staff is not inside it.</summary>
    const double FirstLanternWait = 1.0;
    const int FirstLanternBeside = 10;

    /// <summary>Valerie's greeting at the owner's first entry (a Chart's <c>ReachOceanFloorChart</c> or tutorial
    /// "See that ghostly light?", a Voyage's <c>ReachOceanFloorVoyage</c>): on the owner's first tick in the area, and
    /// while the first lantern is still to drop, timed after its drop and light.</summary>
    static void Greet(Player owner, DeepwaterRun run)
    {
        var instance = owner.Instance;
        Func<Player, Task>? greet = null;
        greet = async ticking =>
        {
            if (owner.Closed || owner.LeavingArea || owner.Instance != instance) return;
            if (!ReferenceEquals(ticking, owner))
            {
                run.After(0, greet!);
                return;
            }
            uint delay = 500 + (run.AwaitingFirstLight ? (uint)(FirstLanternWait * 1000) : 0);
            await (run.Voyage ? DeepwaterSpeech.EnterVoyage(owner, delay) : DeepwaterSpeech.EnterChart(owner, delay));
        };
        run.After(0, greet);
    }

    /// <summary>The run's first lantern drops (on every member's connection) with its light barrier active immediately.</summary>
    static async Task FirstLantern(IModuleContext module, Player player, DeepwaterRun run, (int X, int Y) at)
    {
        if (run.Phase == DeepwaterRun.RunPhase.Ended || DeepwaterLanterns.TryAdd(player, run, at.X, at.Y, counts: false, out _, out _) is not { } lantern)
        {
            run.AwaitingFirstLight = false;
            return;
        }
        module.Log($"{PlayerOf(player).Character}: the run's first lantern drops at ({at.X}, {at.Y})");
        await DeepwaterLanterns.BroadcastShow(module, DeepwaterLoot.Members(player).ToList(), run, lantern, dropping: true);
        lock (run.Gate) run.AwaitingFirstLight = false;
        await DeepwaterMonsters.Release(module, player, run, lantern);
        await DeepwaterLoot.Collect(module, player, run, lantern);
    }

    async Task<bool> RulesetAction(IModuleContext module, Player player, byte[] bytes)
    {
        (DeepwaterRuleset.Op Op, int X, int Y)? action;
        try { action = DeepwaterRuleset.Read(bytes); }
        catch (InvalidDataException) { return false; }
        if (action is not { } a) return false;
        var modPlayer = PlayerOf(player);
        if (RunOf(player) is not { } run)
        {
            module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules {a.Op}: no run here");
            return true;
        }
        switch (a.Op)
        {
            case DeepwaterRuleset.Op.PlaceLantern:
                if (DeepwaterLanterns.Refusal(player, run, (a.X, a.Y), out var at, out string note) is { } why)
                {
                    // The count is sent again so the client stays in step with the server (it changes only with mode 2).
                    module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules PlaceLantern ({a.X}, {a.Y}) refused: {why}");
                    await DeepwaterLanterns.SendCount(player, run);
                    var state = _states.GetOrCreateValue(modPlayer);
                    long now = Environment.TickCount64;
                    if (now >= state.NextLanternHint && run.Phase == DeepwaterRun.RunPhase.Exploring && run.Placed < run.Total)
                    {
                        string? hint = run.PendingLanternTransfer?.Hint;
                        if (hint is null && run.Controller is { } carrier && !run.ControlsLanterns(modPlayer.Character))
                            hint = $"{carrier} controls the lanterns. Only the carrier can place the next one.";
                        if (hint is not null)
                        {
                            state.NextLanternHint = now + 5000;
                            await modPlayer.Tell($"Allflame: {hint}");
                        }
                    }
                    return true;
                }
                await PlaceLantern(module, player, run, at, $"<= 0x02ca DeepwaterRules PlaceLantern cursor ({a.X}, {a.Y}) -> ({at.X}, {at.Y})", note, manual: true);
                return true;
            case DeepwaterRuleset.Op.SendItemsToSurface:
                await DeepwaterExtraction.SendToSurface(module, player, run);
                return true;
            case DeepwaterRuleset.Op.RequestExtraction:
                await DeepwaterExtraction.CallBathysphere(module, player, run);
                return true;
            default:
                module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules op {(byte)a.Op}: unknown");
                return true;
        }
    }

    async Task PlaceLantern(IModuleContext module, Player player, DeepwaterRun run, (int X, int Y) at, string source, string note = "", bool manual = false)
    {
        if (DeepwaterLanterns.TryAdd(player, run, at.X, at.Y, counts: true, out int placed, out int total) is not { } lantern)
        {
            if (manual) await DeepwaterLanterns.SendCount(player, run);
            return;
        }
        module.Log($"{PlayerOf(player).Character} {source}: lantern {placed}/{total}{note}");
        if (manual) await AwardAchievementItem(player, "DeepwaterLeagueChallenge1_2");
        var members = DeepwaterLoot.Members(player).ToList();
        await DeepwaterLanterns.BroadcastShow(module, members, run, lantern, dropping: true);
        foreach (var member in members)
            await DeepwaterLanterns.SendCount(member, run);
        // The lantern's light task is created immediately in 0x02bb so the water barrier goes up without delay;
        // wake nearby packs, collect Sulphur, and start a Chart's collapse on the last lantern right away.
        await DeepwaterMonsters.Release(module, player, run, lantern);
        await DeepwaterLoot.Collect(module, player, run, lantern);
        if (placed == total && !run.Voyage) await ChartCollapse(module, player, run);
        if (placed >= 1 && placed <= DeepwaterConstants.LanternPlacedFlags.Length)
        {
            string placedFlag = DeepwaterConstants.LanternPlacedFlags[placed - 1];
            if (!player.Character.HasQuestFlag(placedFlag))
                await SetQuestFlags(player, [placedFlag]);
        }
        if (placed < total)
            await DeepwaterSpeech.LanternPlaced(player, placed, lantern.Id);
        if (placed == total)
        {
            await DeepwaterUpgrades.GrantFinalLanternAdrenaline(module, player);
            if (run.Voyage) await DeepwaterSpeech.LanternPlaced(player, placed, lantern.Id);
        }
    }

    // The run's delayed steps first (DeepwaterRun.After), then Auto-Lanterns.
    async Task TickAutoLantern(IModuleContext module, Player player, DeepwaterRun run)
    {
        await TickSteps(module, player, run);
        if (DeepwaterLanterns.TryAutoLantern(player, run, AreaTime(player), out string note) is not { } at) return;
        await PlaceLantern(module, player, run, at, $"Auto-Lanterns -> ({at.X}, {at.Y})", note, manual: false);
    }

    /// <summary>Runs the run's steps that are due, with this member as the one ticking (each step sends to every member).</summary>
    static async Task TickSteps(IModuleContext module, Player player, DeepwaterRun run)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        if (run.TakeDue(AreaTime(player)) is not { } due) return;
        foreach (var step in due)
        {
            try { await step(player); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { module.Log($"{CharacterName(player)}: an Allflame run step failed: {ex.Message}"); }
        }
    }

    // The Chart's collapse: every lantern shrinks, the Bathysphere's own one (the first) only to the floor radius.
    static async Task ChartCollapse(IModuleContext module, Player player, DeepwaterRun run)
    {
        uint? first;
        lock (run.Gate)
        {
            if (run.Phase != DeepwaterRun.RunPhase.Exploring) return;
            run.Phase = DeepwaterRun.RunPhase.Collapsing;
            first = run.Lanterns.FirstOrDefault(l => l.Order == 0)?.Id;
        }
        await DeepwaterCollapse.Start(module, player, run, _ => true, first);
        foreach (var member in DeepwaterLoot.Members(player))
        {
            // The tracker's "return and extract" (QuestFlags 3570) for whoever had its "place lanterns".
            await SetQuestFlags(member, member.Character.HasQuestFlag(DeepwaterConstants.PlaceLanterns)
                ? [DeepwaterConstants.CanExtract, DeepwaterConstants.ReturnToSurface] : [DeepwaterConstants.CanExtract]);
            await DeepwaterSpeech.LanternsShrinking(member, run);
        }
        // The Bathysphere can be used now: its hatch opens.
        await DeepwaterExtraction.OpenHatch(player, run);
    }

    static DeepwaterExtraction.Device[] DevicesOf(DeepwaterRun run) { lock (run.Gate) return [.. run.Devices]; }

    async Task RunFailed(IModuleContext module, Player player, string reason)
    {
        if (RunOf(player) is not { } run) return;
        if (await DeepwaterLanterns.ContinueAfterDeparture(player, run))
        {
            if (player.Closed || player.LeavingArea)
                lock (run.Gate) run.DeathsHandled.Remove(player.Id);
            await DeepwaterExtraction.LoseUnextractedItems(module, player, run, reason);
        }
        else
            await DeepwaterExtraction.Fail(module, player, run, reason);
    }

    static JsonObject PackState(DeepwaterRun run)
    {
        lock (run.Gate)
            return new JsonObject
            {
                ["planned"] = run.PlannedPacks, ["released"] = run.ReleasedPacks, ["waiting"] = run.Planned.Count,
                ["monstersReleased"] = run.ReleasedMonsters,
            };
    }

    void RunState(Player player, JsonObject json)
    {
        if (RunOf(player) is not { } run) return;
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        int placed, total;
        lock (run.Gate) (placed, total) = (run.Placed, run.Total);
        var cell = run.Board.CellAt(at);
        json["deepwater"] = new JsonObject
        {
            ["kind"] = run.Voyage ? "voyage" : "chart",
            ["phase"] = run.Phase.ToString(),
            ["controller"] = run.Controller,
            ["placed"] = placed,
            ["total"] = total,
            ["cell"] = cell?.Index,
            ["biome"] = cell?.BiomeArea,
            ["onDeck"] = run.Board.OnDeck(at),
            ["inLight"] = run.InLight(at, now),
            ["level"] = run.Level,
            ["packs"] = PackState(run),
            ["loot"] = DeepwaterLoot.State(run),
            ["drowningLeft"] = _light.Drowning(player, out double left) ? Math.Round(left, 2) : null,
            ["collapse"] = run.CollapseState,
            ["outcome"] = run.Outcome,
            ["landIn"] = run.LandAt > 0 ? Math.Round(Math.Max(0, run.LandAt - now), 1) : null,
            ["dropStage"] = run.LandAt > 0 ? run.DropStage : null,
            ["devices"] = new JsonArray([.. DevicesOf(run).Select(d => (JsonNode)new JsonObject
            {
                ["id"] = d.Id, ["kind"] = d.Kind.ToString(), ["x"] = d.X, ["y"] = d.Y, ["landed"] = d.Landed, ["sent"] = d.Sent, ["called"] = d.Called, ["entry"] = d.Entry, ["retired"] = d.Retired,
            })]),
            ["capsule"] = ItemsOf(player).Items(DeepwaterExtraction.CapsuleRow).Count,
            ["collection"] = ItemsOf(player).Items(DeepwaterExtraction.CollectionRow).Count,
            ["swarmPacks"] = run.SwarmPacks,
            ["lanterns"] = new JsonArray([.. run.Snapshot().Select(l => (JsonNode)new JsonObject
            {
                ["id"] = l.Id, ["x"] = l.X, ["y"] = l.Y, ["radius"] = Math.Round(l.Radius(now), 1),
            })]),
        };
        if (DeepwaterVelka.State(run) is { } velka && json["deepwater"] is JsonObject dw)
            dw["velka"] = velka;
    }
}

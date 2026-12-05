using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

// The Allflame run in an encounter area (DeepwaterRun): made at the first entry of an instance, its lanterns shown again
// at every later entry, placements from the client's ruleset actions, light and drowning each tick (DeepwaterLight).
public sealed partial class DeepwaterModule
{
    static async Task PlaceChartGrounds(Player player, DeepwaterRun run)
    {
        var random = new Random(unchecked((int)player.Seed ^ 0x44574744));
        var variants = new (string Kind, uint Magnitude, uint Applied)[]
        {
            ("Ice", Stat.MapGroundIceBaseMagnitude, Stat.ActionSpeedMinusPctFromChill),
            ("Lightning", Stat.MapGroundLightningBaseMagnitude, Stat.BaseDamageTakenPlusPctFromShock),
        };
        foreach (var cell in run.Board.Cells)
        {
            var stats = run.Plan?.Effective(cell.Index);
            int Read(uint stat) => stats?.GetValueOrDefault(stat) ?? MapModsOf(player)?.Get(stat) ?? 0;
            int density = Read(Stat.MapGroundEffectPatchesPer100Tiles);
            int radius = Read(Stat.MapGroundEffectRadius);
            if (density <= 0 || radius <= 0) continue;
            const int cellsPerTile = 23;
            int spacing = Math.Max(cellsPerTile, (int)Math.Round(cellsPerTile * Math.Sqrt(100d / density)));
            foreach (var (kind, magnitudeStat, appliedStat) in variants)
            {
                int magnitude = Read(magnitudeStat);
                if (magnitude <= 0 || GroundKindOf(kind) is not { } ground) continue;
                var applied = new Dictionary<uint, int> { [appliedStat] = magnitude };
                for (int y = cell.Y0; y < cell.Y1; y += spacing)
                    for (int x = cell.X0; x < cell.X1; x += spacing)
                    {
                        var at = (X: random.Next(x, Math.Min(x + spacing, cell.X1)),
                            Y: random.Next(y, Math.Min(y + spacing, cell.Y1)));
                        if (player.Layout.WalkableFor(at.X, at.Y, 0))
                            await PlaceHostileGround(player, 0, ground, applied, at, radius, float.MaxValue);
                    }
            }
        }
    }

    DeepwaterRun? RunOf(Player player) =>
        player.Instance is { } instance && _runs.TryGetValue(instance, out var run) && DeepwaterGrid.IsEncounter(PlayerOf(player).AreaId) ? run : null;

    async Task StartRun(IModuleContext module, Player player)
    {
        var modPlayer = PlayerOf(player);
        // Dredge left by a run that ended another way (a crash, a relog): gone, unless this is that run, still going.
        if (RunOf(player) is not { Phase: not DeepwaterRun.RunPhase.Ended } && DeepwaterDredge.Ids(player).Count > 0)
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
        List<MapEssences.MonolithRequest>? pendingMonoliths = null;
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
                run = new DeepwaterRun
                {
                    Voyage = voyage, Board = board, Controller = planned?.Owner ?? modPlayer.Character,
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
                await MapEssences.SpawnMonolithsAt(player, pendingMonoliths, new Random(unchecked((int)(player.Seed ^ 0x44574553))));
            await PlaceChartGrounds(player, run);
            // The first tick of a member who is in the area (the steps wait for PlayerSent) starts the first lantern's wait.
            var run0 = run;
            run.After(0, ticking =>
            {
                run0.After(AreaTime(ticking) + FirstLanternWait, t => FirstLantern(module, t, run0, firstAt));
                return Task.CompletedTask;
            });
        }
        // Set owner/tracker flags BEFORE sending DeepwaterRules mode 3 / mode 2 / mode 1: the client HUD's "Place Lantern"
        // prompt checks IsDeepwaterLanternController (0x1403fbb40) and ignores mode 1 & mode 2 until mode 3 != 3 sets HUD
        // visibility bit 11 (0x1403fbdb0 / 0x1403fbe20 / 0x1403fbf10).
        bool firstOwnerEntry = false;
        if (modPlayer.Character.Equals(run.Controller, StringComparison.OrdinalIgnoreCase) && run.Phase != DeepwaterRun.RunPhase.Ended)
        {
            await SetQuestFlags(player, [DeepwaterConstants.LanternController, DeepwaterConstants.MapOwner]);
            lock (run.Gate)
            {
                firstOwnerEntry = !run.OwnerEntered;
                run.OwnerEntered = true;
            }
            // The Maiden Voyage's tracker: a Chart or a Voyage from the deck, at its owner's first entry (G: the triggers, R1 §6).
            if (firstOwnerEntry && run.Plan is { } planned)
            {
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
        // Always send mode 3 (including 0 at run start) before mode 2 & mode 1 so the Deepwater HUD shows immediately.
        byte hudState = run.Phase == DeepwaterRun.RunPhase.Ended ? (byte)3 : run.CollapseState;
        if (DeepwaterRuleset.Collapse(hudState) is { } collapse)
            await modPlayer.Send(collapse, $"0x02c9 ruleset DeepwaterRules mode 3: {hudState} (sync)");
        foreach (var lantern in run.Snapshot()) await DeepwaterLanterns.Show(module, player, run, lantern, dropping: false);
        await DeepwaterLanterns.SendCount(player, run);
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
            mods[i] = DeepwaterMonsters.ModsFor(level, global::Game.MapMonsterEffects(map), cursedMonsterStats);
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
            uint delay = 500 + (run.AwaitingFirstLight ? (uint)((FirstLanternWait + DeepwaterLanterns.LightDelay) * 1000) : 0);
            await (run.Voyage ? DeepwaterSpeech.EnterVoyage(owner, delay) : DeepwaterSpeech.EnterChart(owner, delay));
        };
        run.After(0, greet);
    }

    /// <summary>The run's first lantern drops (on every member's connection) and lights at its drop clip's light event.</summary>
    static async Task FirstLantern(IModuleContext module, Player player, DeepwaterRun run, (int X, int Y) at)
    {
        if (run.Phase == DeepwaterRun.RunPhase.Ended || DeepwaterLanterns.TryAdd(player, run, at.X, at.Y, counts: false, out _, out _) is not { } lantern)
        {
            run.AwaitingFirstLight = false;
            return;
        }
        module.Log($"{PlayerOf(player).Character}: the run's first lantern drops at ({at.X}, {at.Y})");
        await DeepwaterLanterns.BroadcastShow(module, DeepwaterLoot.Members(player).ToList(), run, lantern, dropping: true);
        run.After(lantern.LitAt, t => LanternLit(module, t, run, lantern.Id, last: false));
    }

    /// <summary>A dropped lantern's drop clip reached its <c>light</c> event: its light task (0x2c2, as its light stands
    /// now, should the collapse have reached it already) on every member's connection, then its light wakes the packs
    /// and collects the Sulphur around it, and a Chart's last lantern starts the collapse.</summary>
    static async Task LanternLit(IModuleContext module, Player player, DeepwaterRun run, uint id, bool last)
    {
        DeepwaterRun.Lantern? lantern;
        bool lit;
        lock (run.Gate)
        {
            if (!run.Unlit.Remove(id)) return;
            lantern = run.Lanterns.FirstOrDefault(l => l.Id == id);
            if (lantern?.Order == 0) run.AwaitingFirstLight = false;
            lit = lantern is not null && run.Shrinks.GetValueOrDefault(id)?.Out != true;
        }
        if (lantern is null) return;
        double now = AreaTime(player);
        if (lit)
            await global::Game.SendToAreaMembers(DeepwaterLoot.Members(player), member => DeepwaterLanterns.Light(member, lantern, now));
        await DeepwaterMonsters.Release(module, player, run, lantern);
        await DeepwaterLoot.Collect(module, player, run, lantern);
        // A Chart's last lantern: the lanterns collapse and its Bathysphere can be used (QuestFlags 3562).
        if (last && !run.Voyage) await ChartCollapse(module, player, run);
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
        // Its light, packs and Sulphur (and a Chart's collapse after the last) wait for the drop clip's light event.
        run.After(lantern.LitAt, t => LanternLit(module, t, run, lantern.Id, last: placed == total));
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

    // A run that failed (a death, drowning, leaving another way) for everyone in it.
    Task RunFailed(IModuleContext module, Player player, string reason) =>
        RunOf(player) is { } run ? DeepwaterExtraction.Fail(module, player, run, reason) : Task.CompletedTask;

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

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Ultimatum;

/// <summary>An instance-owned trial. The native choice packet is the only way to accept the next round.</summary>
public sealed partial class UltimatumModule : IModule
{
    const string StateKey = "Ultimatum/Trial";
    // ClientUltimatum (0x14175fb50, 0x14068db80) clears votes and closes the panel in stage 1.
    // Stage 2 retains the selection and locks the panel until the player decides.
    const uint PreviewStage = 0, CombatStage = 1, DecisionStage = 2, ClosedStage = 4;
    const uint PreviewInventory = 0x554c, BankInventory = 0x554d;
    // Verified retail capture (proton-20261214-202703.jsonl conn=68) and 3.29 ShatteredVaalStatue/rig.amd
    // (clip 8 = shatter_02, 2,000 ms): Altar shatters at t+0.50 s, rewards fountain from t+1.49 s at ~100 ms intervals.
    const uint AltarShatterClip = 8;
    const double VictoryShatterDelaySeconds = 0.50;
    const double WithdrawalLootDelaySeconds = 0.25;
    const double VictoryLootDelaySeconds = 1.49;
    const double VictoryLootStaggerSeconds = 0.10;
    const double VictoryLootMaxSpreadSeconds = 3.5;
    static readonly string[] UltimatumExterminateInputs = ["inc_pct"];
    static readonly string[] UltimatumRoundRadiusInputs = ["base_radius", "per_round_pct", "round_index"];
    static string PreviewKey(Player p) => $"Ultimatum/Preview/{p.Id}";
    static string RingTimerKey(Player p) => $"Ultimatum/RingTimer/{p.Id}";
    readonly ConditionalWeakTable<InstanceState, Live> runs = new();
    readonly ConditionalWeakTable<Player, View> views = new();
    readonly ConditionalWeakTable<PendingTransfer, StrongBox<bool>> begunBossTransfers = new();
    volatile bool stopped;

    sealed class View
    {
        public uint Npc, AltarMaximum, AltarLife;
        public int AltarState = -1, NpcState = -1;
        public bool ApproachShouted;
        public int RewardRound = -1;
        public int PanelRound = -1;
        public readonly HashSet<uint> Objects = [];
        /// <summary>The stage each circle has in this view, and the clip each of its pillars plays.</summary>
        public readonly Dictionary<uint, uint> Shown = [];
        public ushort[] Effects = [];
        public int DynamicPhase = -1;
        public readonly HashSet<ushort> Buffs = [];
        public (uint X, uint Y)[] RuneArrows = [];
        public bool RuneArrowsExitCleared;
        public bool RuleMode3EntrySent, RuleMode3ExitSent, WasActiveParticipant;
        public readonly object RingTimerGate = new();
        public int RingTimerEpoch;
        public int RingTimerShowPending;
        public int RingTimerHidePending;
        public bool RingTimerUnloadQueued;
        public string? RingTimerToken;
        public long RingTimerRetryAfterTick;
        public volatile bool RingTimerShown;
        public bool RewardsInitialized, PreviewInventoryCreated, BankInventoryCreated;
        public byte BankHeight;
        public uint RuleRewardInventory = uint.MaxValue;
        public uint PreviewRevision, BankRevision;
        public InventoryItem[] PreviewItems = [];
        public InventoryItem[] BankItems = [];
        public uint NextPreviewItemId = 2;
    }
    sealed class Live(Kept saved, UltimatumRun run, InstanceState? home = null)
    {
        public readonly SemaphoreSlim Gate = new(1);
        public readonly object Checkpoint = new();
        readonly WeakReference<InstanceState>? homeRef = home is null ? null : new(home);
        public InstanceState? Home => homeRef is not null && homeRef.TryGetTarget(out var instance) ? instance : null;
        public volatile bool Dirty;
        public bool Retired;
        public readonly UltimatumRun Run = run;
        public readonly int[] RuinOrder = RuinFamilies(run.Seed);
        public readonly UltimatumParty Party = saved.Party is { } party ? UltimatumParty.Restore(party)!
            : LegacyParty(saved, run);
        public readonly Dictionary<string, double> Outside = new(StringComparer.Ordinal);
        public readonly ConcurrentQueue<string> PendingRingTimerClears = new();
        public readonly List<Player> TickChallengers = [];
        public readonly List<Rune> Hazards = [.. saved.Hazards ?? []];
        public readonly List<Totem> Totems = [.. saved.Totems ?? []];
        public readonly List<TotemEffect> TotemEffects = [.. saved.TotemEffects ?? []];
        public readonly List<Daemon> Daemons = [.. saved.Daemons ?? []];
        public readonly Dictionary<ushort, double> DaemonNext = saved.DaemonNext ?? [];
        public double NextDaemonEffects;
        public readonly HashSet<uint> Raised = [.. saved.Raised ?? []];
        // Monsters the trial did not spawn itself but that came from its members (UltimatumCorpses.FromTrialLocked):
        // one a trial monster summoned (SummonerId), spawned on death or revived (SpawnedBy), and so on down the chain.
        // Hostile at spawn only, so a player's minion made from a trial corpse (Dominating Blow, a raised zombie) is a
        // new monster and stays the player's; a temporary ally still links. Never pruned, like Members; saved with
        // the run; under Checkpoint.
        public readonly HashSet<uint> Related = [.. saved.Related ?? []];
        // The member each came from, and the instance's next monster id when the current round started (ids only
        // grow, so one taken earlier is from an earlier round, even if admitted late): one whose member is older is a
        // leftover. Not saved, so after a reload leftovers wait for the round's end.
        public readonly Dictionary<uint, uint> RelatedRoot = [];
        public uint RoundFloor;
        // How many times the corpse scan has checked each other monster for Related, whether one still awaits its
        // second check, and the area's monster table versions it last walked; not saved, so a reload checks again.
        public readonly Dictionary<uint, byte> RelatedLooks = [];
        public bool RelatedPending;
        public int RelatedMonstersVersion = -1, RelatedDormantVersion = -1;
        // When each dead trial member was first seen dead and when its death settled (NaN until then); not saved, so a
        // reload restarts the sink delay (and, as SinkCredited is not saved either, waits for the settle cap).
        public readonly Dictionary<uint, (double Dead, double Settled)> DeadSince = [];
        // Trial monsters whose Kill credit has run, for the corpse removal; kept apart from KillCredited, which each
        // round start clears for loot, so a death just before a round starts still settles on its credit.
        public readonly HashSet<uint> SinkCredited = [];
        public double NextCorpseScan;
        // Area time the corpse scan first saw the trial over (NaN until then) and last saw a new death; not saved.
        public double OverSince = double.NaN, LastDeathSeen = double.NegativeInfinity;
        public readonly List<DaemonCast> DaemonCasts = [.. saved.DaemonCasts ?? []];
        public readonly List<BladeGround> BladeBlood = [.. saved.BladeBlood ?? []];
        public readonly Dictionary<uint, double> Births = saved.Births ?? [];
        public double NextEscalation;
        TrialmasterFight? fight;
        public TrialmasterFight Fight => Volatile.Read(ref fight)
            ?? LazyInitializer.EnsureInitialized(ref fight, () => new TrialmasterFight((X, Y), Level, Snapshot.Boss, this));
        public TrialmasterState? Boss { get => Fight.Boss; set => Fight.Boss = value; }
        public readonly string Owner = saved.Owner;
        public readonly UltimatumTrialData? Inscription = saved.Inscribed ? saved.Preview.UltimatumTrial : null;
        public bool CanContinue => Inscription is null ? Party.Any : Party.Find(Owner)?.Status == UltimatumParty.Status.Active;
        public readonly int X = saved.X, Y = saved.Y;
        public readonly byte Level = saved.Level, Encounter = saved.Encounter;
        public CharacterSaves.SavedItem Preview = saved.Preview;
        public readonly ConcurrentDictionary<uint, byte> Members = new((saved.Members ?? [])
            .Select(id => new KeyValuePair<uint, byte>(id, 0)));
        public volatile Kept Snapshot = saved;
        public int Total = saved.Total;

        public readonly Dictionary<ushort, double> EffectsAt = saved.EffectsAt ?? [];
        public readonly List<Item> HeldLoot = [.. saved.HeldLoot ?? []];
        public readonly List<Item> PendingPayout = [.. saved.PendingPayout ?? []];
        /// <summary>Monsters whose TrialDrops roll was accepted this wave (in-memory only; cleared when a wave starts).</summary>
        public readonly HashSet<uint> DropCaptured = [];
        public readonly Queue<uint> DropCapturedOrder = new();
        /// <summary>Last player credited with a wave monster's kill (GameEvents.Kill; cleared when a wave starts).</summary>
        public readonly Dictionary<uint, Player> KillCredited = [];
        public readonly Dictionary<uint, Player> KillProducers = [];
        public uint FinalLootMonster;
        public bool FinalLootPending;
        public bool FinalLootAwaitingKill;
        public Player? FinalLootKiller;
        public string? FinalLootKillerName;
        /// <summary>The player whose kill/loot chain produces the delayed last drop (differs from credit under Gravebind).</summary>
        public Player? FinalLootProducer;
        public string? FinalLootProducerName;
        public double FinalLootDeadline;
        /// <summary>Pending final loot loaded from a checkpoint: its original callback may no longer be able to run.</summary>
        public bool FinalLootRestored;
        /// <summary>Final monsters whose pending roll was settled without a drop; a late roll is still paid once at
        /// the altar instead of falling on the corpse or entering a later wave.</summary>
        public readonly HashSet<uint> LateFinalLoot = [];
        /// <summary>Final kills whose roll was settled (delivered or cancelled); duplicates are discarded.</summary>
        public readonly HashSet<uint> FinalLootSettled = [];
        public long CheckpointVersion;
        public readonly UltimatumDecisionClock Decision = new(saved.ChoiceSeconds ?? UltimatumDecisionClock.Duration);
        public long ChoiceTick = System.Diagnostics.Stopwatch.GetTimestamp();
        public int PublishedChoiceSecond = -1;

        public double LastTick = -1, NextProgress, NextRefill;
        public int Batches;
        public uint Altar = saved.Altar;
        public int AltarShatterSent = saved.AltarShattered ? 1 : 0;
        public int AltarShatterInFlight;
        public long AltarShatterScheduledTick;
        public bool AltarShatterCaptured;
        public uint[] Runes = saved.Runes ?? [];
        /// <summary>The drawn part of the circles: for each one its ring, then its pillars.</summary>
        public uint[] Marks = saved.Marks ?? [];
        /// <summary>When the circles captured last have faded out and are removed.</summary>
        public double CapturedGoneAt = double.PositiveInfinity;
        /// <summary>The ring on the edge of the trial's radius, and the radius it was made for.</summary>
        public uint Range = saved.Range;
        public int RangeRadius = saved.RangeRadius;
        public readonly Dictionary<uint, AltarContact> Contacts = [];
        public volatile Player? BossTransferPlayer;
    }
    sealed record Kept(string Owner, int X, int Y, byte Level, byte Encounter, int Total,
        CharacterSaves.SavedItem Preview, UltimatumRun.Snapshot Run, uint[]? Members = null,
        uint Altar = 0, uint[]? Runes = null, UltimatumParty.Member[]? Party = null, Rune[]? Hazards = null,
        Dictionary<ushort, double>? EffectsAt = null, double? ChoiceSeconds = null,
        Totem[]? Totems = null, TotemEffect[]? TotemEffects = null, Daemon[]? Daemons = null,
        Dictionary<ushort, double>? DaemonNext = null, uint[]? Raised = null,
        DaemonCast[]? DaemonCasts = null, BladeGround[]? BladeBlood = null, Dictionary<uint, double>? Births = null,
        TrialmasterState? Boss = null, bool Inscribed = false, Item[]? HeldLoot = null, Item[]? PendingPayout = null,
        uint Range = 0, int RangeRadius = 0, uint[]? Marks = null, bool AltarShattered = false,
        uint[]? Related = null);
    sealed class Cleanup(Action action) : IDisposable { public void Dispose() => action(); }

    public void Load(IModuleContext module)
    {
        UltimatumTables.LoadData();
        LoadObjectives();
        module.Lifetime.Own(MonsterKitHooks.AddContactOwner(OwnTendrils));
        module.Lifetime.Own(global::Game.AddCorpseCleanupGuard(ProtectsCorpse));
        string id = module.Manifest.Id;
        bossPause = $"Ultimatum/Trialmaster/{module.Lifetime.Generation}";
        choicePause = $"Ultimatum/Choice/{module.Lifetime.Generation}";
        module.Lifetime.Own(new Cleanup(() =>
        {
            stopped = true;
            foreach (var (instance, live) in runs) Flush(instance, live, retire: true);
            List<Task>? hideTasks = null;
            foreach (var entry in views)
            {
                ClearPlayerEffects(entry.Key);
                var peer = entry.Key;
                InstanceState instance;
                string? key = null;
                bool queueHide;
                bool clearToken = false;
                string? unloadToken;
                lock (entry.Value.RingTimerGate)
                {
                    instance = peer.Instance;
                    entry.Value.RingTimerEpoch++;
                    bool wasShown = entry.Value.RingTimerShown;
                    entry.Value.RingTimerShown = false;
                    Volatile.Write(ref entry.Value.RingTimerRetryAfterTick, 0);
                    unloadToken = entry.Value.RingTimerToken;
                    queueHide = (wasShown || entry.Value.RingTimerHidePending > 0)
                        && !entry.Value.RingTimerUnloadQueued;
                    if (queueHide)
                    {
                        entry.Value.RingTimerUnloadQueued = true;
                        if (unloadToken is null)
                        {
                            key = RingTimerKey(peer);
                            unloadToken = NewRingTimerToken();
                            entry.Value.RingTimerToken = unloadToken;
                            instance.ContentState[key] = unloadToken;
                        }
                    }
                    else if (entry.Value.RingTimerShowPending == 0
                        && entry.Value.RingTimerHidePending == 0
                        && !entry.Value.RingTimerUnloadQueued
                        && unloadToken is not null)
                    {
                        entry.Value.RingTimerToken = null;
                        clearToken = true;
                    }
                }
                if (clearToken) RemoveRingTimerToken(instance, key ?? RingTimerKey(peer), unloadToken);
                if (queueHide && unloadToken is { } token)
                {
                    string tokenKey = key ?? RingTimerKey(peer);
                    const string label = "0x0163 mission timer Ultimatum: hidden (unload)";
                    Func<bool> unloadStill = () => !OutputEnded(peer)
                        && IsCurrentRingTimerToken(instance, tokenKey, token);
                    // Task.Run moves off FrameContext so SendAsync's await gate.WaitAsync() cannot post back here;
                    // SuppressFlow stops AsyncLocal flow.
                    Func<Task> runHide = async () =>
                    {
                        try { await SendHideRingTimer(peer, label, unloadStill).ConfigureAwait(false); }
                        finally { RemoveRingTimerToken(instance, tokenKey, token); }
                    };
                    if (ExecutionContext.IsFlowSuppressed())
                        (hideTasks ??= []).Add(Task.Run(runHide));
                    else
                        using (ExecutionContext.SuppressFlow())
                            (hideTasks ??= []).Add(Task.Run(runHide));
                }
            }
            if (hideTasks is not null)
            {
                var allHides = Task.WhenAll(hideTasks);
                _ = allHides.ContinueWith(
                    t => LogUnloadHideOutcome(module, t),
                    CancellationToken.None,
                    TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            foreach (var entry in runs)
            {
                if (InGame.Keys.FirstOrDefault(p => ReferenceEquals(p.Instance, entry.Key)) is { } peer)
                {
                    ClearTotemEffects(peer, entry.Value); ClearDaemonEffects(peer);
                    ClearMonsterEffects(peer, entry.Value);
                    entry.Key.World.SetModulePauseHold(choicePause, false);
                    Func<Task> runRelease = () => ReleasePause(peer);
                    Task releaseTask;
                    if (ExecutionContext.IsFlowSuppressed())
                        releaseTask = Task.Run(runRelease);
                    else
                        using (ExecutionContext.SuppressFlow())
                            releaseTask = Task.Run(runRelease);
                    _ = releaseTask.ContinueWith(
                        t => LogUnloadOutcome(module, t, "pause release"),
                        CancellationToken.None,
                        TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                else entry.Key.World.SetModulePauseHold(choicePause, false);
                StopTrialmaster(entry.Key, entry.Value.Fight);
            }
            foreach (var (instance, fight) in standaloneTrialmasters)
                StopTrialmaster(instance, fight);
            standaloneTrialmasters.Clear();
            runs.Clear(); views.Clear(); begunBossTransfers.Clear();
        }));
        GameEvents.BeforeSaveFlush.Add(id, FlushAll);
        GameEvents.ScriptedMonster.Add(id, StandaloneTrialmasterPlan);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(StandaloneTrialmasterArea, TickStandaloneTrialmaster));
        // The HUD subscribes once when it binds to the area (0x1406973a0). A late 0x1f can open
        // an empty panel but misses round, offer and inventory notifications.
        byte? preload = ClientTables.TableOrEmpty("PreloadGroups").FirstOrDefault(r => r.TextOrNull("Id") == "Ultimatum")
            is { Table: not null, Index: <= byte.MaxValue } group ? (byte)group.Index : null;
        GameEvents.MapOpening.Add(id, OpenTrial);
        GameEvents.AreaHeader.Add(id, TrialHeader);
        GameEvents.InventoryPlacementRefusal.Add(id, CheckSacrifice);
        GameEvents.Packet(0x0102).Add(id, MoveStake);
        GameEvents.InventoryChanged.Add(id, (p, row) => row == PlayerInventories.MainInventory
            ? RecoverStake(p) : Task.CompletedTask);
        GameEvents.AreaRuleset.Add(id, p => HasTrial(p)
            || CanPlace(p) && Rolls(p, AreaPopulation.PopulationSeed(p.Layout.Hash, p.Seed))
                ? (InstanceUltimatum.RulesetRow, preload) : null);
        GameEvents.AreaPopulated.Add(id, area => Place(module, area));
        GameEvents.PlayerEntered.Add(id, Enter);
        GameEvents.PausedTick.Add(id, async p =>
        {
            var fight = p.Layout.Id == StandaloneTrialmasterArea ? StandaloneTrialmaster(p) : Of(p)?.Fight;
            if (fight is null) return;
            bool frozenBoss = fight.Boss?.FreezeSeconds > 0;
            bool round1Choice = fight.Trial is { Run.Current: UltimatumRun.Stage.Choosing, Run.Completed: 0 };
            bool laterChoice = fight.Trial is { Run.Current: UltimatumRun.Stage.Choosing, Run.Completed: > 0 };
            if ((!frozenBoss && !round1Choice && !laterChoice) || !await fight.Gate.WaitAsync(0)) return;
            try
            {
                if (fight.Boss?.FreezeSeconds > 0) await TickFrozenBoss(p, fight);
                else if (fight.Trial is { Run.Current: UltimatumRun.Stage.Choosing, Run.Completed: 0 } round1)
                {
                    // Keep the co-op vote deadline pinned while paused without sending ReleasePause.
                    lock (round1.Checkpoint)
                        round1.ChoiceTick = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                else if (fight.Trial is { Run.Current: UltimatumRun.Stage.Choosing, Run.Completed: > 0 } live)
                    await TickDecision(p, live, paused: true);
            }
            finally { fight.Gate.Release(); }
        });
        // The first player frame can bind its tick before population has placed the trial.
        GameEvents.AreaTick.Add(id, p => HasTrial(p) || CanPlace(p)
            ? (player, _) => Tick(player) : null);
        GameEvents.NpcTalk.Add(id, Talk);
        GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) => npc.Id == UltimatumTables.Trialmaster);
        GameEvents.ObjectUse.Add(id, TakeBossCurrency);
        GameEvents.MonsterKilled.Add(id, Killed);
        GameEvents.Kill.Add(id, CreditKill);
        GameEvents.HitReceived.Add(id, ReceiveRuin);
        GameEvents.MapRewardRequirement.Add(id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteUltimatum && Of(player) is { Run.Completed: >= 10 });
        GameEvents.Packet(InstanceUltimatum.ChoiceId).Add(id, Choose);
        GameEvents.Packet(InstanceUltimatum.WithdrawId).Add(id, Withdraw);
        GameEvents.Drops.Add(id, TrialDrops);
        module.Lifetime.Own(MonsterModEffects.HandOverMore(
            [Stat.UltimatumMonsterLifePlusPctFinal],
            [Stat.UltimatumMonsterDamagePlusPctFinal, Stat.UltimatumMonsterDamagePlusPctFinalFromAtlas]));
        GameEvents.PlayerDied.Add(id, (p, _) => Fail(p, deferIfBusy: true));
        GameEvents.TransferResolved.Add(id, (p, transfer, result) => ResolveBossTravel(p, transfer, result.Ok));
        GameEvents.PlayerLeaving.Add(id, async (p, _) =>
        {
            ClearPlayerEffects(p); visibleTimeStopMarkers.Remove(p);
            InvalidateRingTimer(p);
            // Withdraw the vote before a disconnected socket can interrupt effect cleanup.
            try
            {
                if (p.Connection.PlayerSent) ReturnStake(p);
                if (BossAdmission(p.PendingTransfer))
                {
                    if (begunBossTransfers.TryGetValue(p.PendingTransfer!, out var begun)) begun.Value = true;
                }
                else await Fail(p);
            }
            finally
            {
                if (p.Instance is { } leavingInstance && runs.TryGetValue(leavingInstance, out var live))
                {
                    // A queued kill/loot callback on the departing player's projectile queue will never run. Only clear
                    // when that player is the armed final killer; a bystander leaving must not drop another member's
                    // pending final loot (an unknown killer settles by its deadline in TickActive).
                    lock (live.Checkpoint)
                    {
                        if (live.FinalLootPending
                            && (ReferenceEquals(live.FinalLootKiller, p)
                                || ReferenceEquals(live.FinalLootProducer, p)
                                || live.FinalLootKillerName == CharacterName(p)
                                || live.FinalLootProducerName == CharacterName(p)))
                        {
                            CancelFinalLoot(live, trackLate: true);
                            live.CheckpointVersion++;
                            live.Dirty = true;
                        }
                    }
                    Flush(leavingInstance, live);
                }
                await ClearGroundRecipient(p);
                await LeaveStandaloneTrialmaster(p);
            }
        });
        GameEvents.StateBuilding.Add(id, Describe);
        GameEvents.MapOpening.Add(id, request =>
        {
            if (request.Opening is not { } opening || request.Campaign || !MapDevices.IsMapArea(opening.Area.Hash16)
                || Npcs.Find(UltimatumTables.Trialmaster) is not { Supported: true }
                || UltimatumTables.Monsters.Count == 0 || UltimatumTables.MonsterChoices.Count < 3) return;
            bool containsTrial = opening.Mods.Get(Stat.Of("map_area_contains_ultimatum")) > 0;
            if (!containsTrial && !request.ContentWarnings.Any(w => w.Content == "Ultimatum")) return;
            request.HandledContent.Add("Ultimatum");
            if (opening.Mods.Get(Stat.Of("map_nuke_everything")) != 0
                || opening.Mods.Get(Stat.Of("atlas_keystone_no_extra_content")) != 0
                || (opening.Mods.Get(Stat.Of("map_disable_leagues")) & (1 << 24)) != 0)
                request.ContentWarnings.Add(("Ultimatum.Disabled", $"area={opening.Area.Id} content=Ultimatum: map rules block the trial"));
            else if (containsTrial)
                module.Log("Ultimatum: four objectives, party decisions, player modifiers, daemon hazards, Trialmaster and Inscription rewards enabled; encounter timing and reward weights use local calibration");
        });
    }

    Live? Of(Player p)
    {
        if (stopped || p.Instance is not { } instance) return null;
        return runs.TryGetValue(instance, out var run) ? run : Restore(instance);
    }

    Live? Restore(InstanceState instance)
    {
        if (!instance.ContentState.TryGetValue(StateKey, out string? json)) return null;
        Kept? saved;
        try { saved = JsonSerializer.Deserialize<Kept>(json); }
        catch (JsonException) { return null; }
        if (saved is not { Run: not null, Preview: not null } || UltimatumRun.Restore(saved.Run) is not { } restored
            || saved.Inscribed && (saved.Preview.UltimatumTrial is null || saved.Party is null || restored.Limit != 1 || restored.HasBoss)
            || saved.Party is { } party && UltimatumParty.Restore(party) is null
            || saved.HeldLoot is { } held && held.Any(item => item is null)
            || saved.PendingPayout is { } pending && pending.Any(item => item is null)) return null;
        // A generation interrupted before its complete wave was recorded must never pay that wave.
        restored.CancelBuild();
        return runs.GetValue(instance, _ =>
        {
            var live = new Live(saved, restored, instance);
            if (saved.Run.PendingFinalLoot != 0)
            {
                live.FinalLootMonster = saved.Run.PendingFinalLoot;
                live.FinalLootPending = true;
                live.FinalLootRestored = true;
                live.FinalLootKillerName = saved.Run.PendingFinalLootKiller;
                live.FinalLootProducerName = saved.Run.PendingFinalLootProducer;
                live.FinalLootAwaitingKill = saved.Run.PendingFinalLootAwaitingKill || saved.Run.PendingFinalLootKiller is null;
                live.FinalLootDeadline = double.PositiveInfinity;
            }
            if (saved.Run.LateFinalLoot is { Length: > 0 } late)
                foreach (uint id in late) live.LateFinalLoot.Add(id);
            if (saved.Run.CapturedDrops is { Length: > 0 } captured)
                foreach (uint id in captured) AddCapturedDrop(live, id);
            if (saved.Run.SettledFinalLoot is { Length: > 0 } settled)
                foreach (uint id in settled) live.FinalLootSettled.Add(id);
            RestorePendingWithdrawalParties(instance, live);
            return live;
        });
    }

    // Both Act 7 rooms place a forced NPC and an altar. Their ordinary league chance is zero.
    static bool CampaignTrial(Player p) => p.Layout.Id is "2_7_11" or "2_7_12_1";
    static bool HasTrial(Player p) => p.Instance.ContentState.ContainsKey(StateKey) || Inscription(p) is not null
        || p.Layout.Id == BossArena && MapRunOf(p)?.ContentData?.ContainsKey(BossKey) == true;

    // The side area has no Atlas of its own. Use the original roll for trial damage, radius and payout bonuses.
    static readonly ConditionalWeakTable<MapDevice.Run, Dictionary<uint, int>> parentStats = new();
    static IReadOnlyDictionary<uint, int> Stats(Player p)
    {
        if (CampaignTrial(p)) return System.Collections.Frozen.FrozenDictionary<uint, int>.Empty;
        if (p.Layout.Id == BossArena && MapRunOf(p) is { } map && map.ContentData?.GetValueOrDefault(StatsKey) is { } json)
            return parentStats.GetValue(map, _ => JsonSerializer.Deserialize<Dictionary<uint, int>>(json) ?? []);
        return p.Instance.KeptAreaStats ?? AreaLeagueStats(p);
    }
    static int S(Player p, string id) => Stats(p).GetValueOrDefault(Stat.Of(id));
    static int AstrolabeTier(Player p) =>
        Stats(p) is { } area && area.GetValueOrDefault(Stat.MapAstrolabeUltimatumMonsterRewardAndDifficulty) > 0
            ? Math.Max(0, area.GetValueOrDefault(Stat.MapAtlasMissionNumCompletedMapsInRegion)) : 0;
    static UltimatumTables.OfferRules OfferRules(Player p)
    {
        var stats = Stats(p);
        return new(stats.GetValueOrDefault(Stat.MapUltimatumFaridunSpecialModifiersEnabled) > 0,
            stats.GetValueOrDefault(Stat.MapUltimatumModifiersStart1TierHigher) > 0,
            stats.GetValueOrDefault(Stat.MapUltimatumModifiersAreChosenForYou) > 0);
    }
    static bool ReadyClient(Player peer, InstanceState instance) =>
        peer.HasClient && peer.Connection.PlayerSent && !peer.Closed && !peer.LeavingArea
        && ReferenceEquals(peer.Instance, instance);

    static IEnumerable<Player> Clients(Player p)
    {
        var instance = p.Instance;
        if (ReadyClient(p, instance) && instance.Player(p.Id) is not null) yield return p;
        foreach (var peer in instance.PlayersExcept(p.Id))
            if (ReadyClient(peer, instance)) yield return peer;
    }
    static bool Owner(Player p, Live run) => CharacterName(p) == run.Owner;
    static bool Active(Player p, Live live) => live.Party.Find(CharacterName(p))?.Status == UltimatumParty.Status.Active;
    static IEnumerable<Player> Challengers(Player p, Live live) => Clients(p).Where(peer => Active(peer, live));
    static IEnumerable<Player> Voters(Player p, Live live) =>
        Challengers(p, live).Where(peer => peer.PlayerLife > 0).DistinctBy(CharacterName);
    static UltimatumParty LegacyParty(Kept saved, UltimatumRun run)
    {
        var party = new UltimatumParty();
        if (run.Current != UltimatumRun.Stage.Waiting)
        {
            party.Join(saved.Owner, saved.Preview, run.Rewards);
            if (run.Current is UltimatumRun.Stage.Failed or UltimatumRun.Stage.Claimed) party.Fail(saved.Owner);
        }
        return party;
    }
    string choicePause = "";
    // Round 1 selection (Completed == 0) leaves the world unpaused; Rounds 2+ hard-freeze the world.
    Task Pause(Player p, Live live) => SetModulePause(p, choicePause,
        live.Run.Current == UltimatumRun.Stage.Choosing && live.Run.Completed > 0 && live.Party.Any);
    Task ReleasePause(Player p) => SetModulePause(p, choicePause, false);

    const double OutsideRingSeconds = 5;

    static string NewRingTimerToken() => Guid.NewGuid().ToString("N");

    static bool IsCurrentRingTimerToken(InstanceState instance, string key, string token) =>
        instance.ContentState.TryGetValue(key, out var current)
        && string.Equals(current, token, StringComparison.Ordinal);

    static void RemoveRingTimerToken(InstanceState instance, string key, string? token)
    {
        if (token is not null) instance.ContentState.TryRemove(new KeyValuePair<string, string>(key, token));
    }

    (View View, int Epoch, InstanceState Instance, string? Key, string? Token)? InvalidateRingTimer(
        Player peer, bool willSendHide = false)
    {
        if (!views.TryGetValue(peer, out var view)) return null;
        int epoch;
        InstanceState instance;
        string? clearToken = null;
        string? hideToken = null;
        lock (view.RingTimerGate)
        {
            instance = peer.Instance;
            epoch = ++view.RingTimerEpoch;
            view.RingTimerShown = false;
            Volatile.Write(ref view.RingTimerRetryAfterTick, 0);
            if (willSendHide)
            {
                view.RingTimerHidePending++;
                hideToken = view.RingTimerToken;
            }
            if (view.RingTimerShowPending == 0
                && view.RingTimerHidePending == 0
                && !view.RingTimerUnloadQueued
                && view.RingTimerToken is { } token)
            {
                clearToken = token;
                view.RingTimerToken = null;
            }
        }
        string? hideKey = hideToken is not null ? RingTimerKey(peer) : null;
        if (clearToken is not null) RemoveRingTimerToken(instance, RingTimerKey(peer), clearToken);
        return (view, epoch, instance, hideKey, hideToken);
    }

    static void EndRingTimerHide(View view, InstanceState instance, string? key, string? token)
    {
        bool clearToken = false;
        lock (view.RingTimerGate)
        {
            view.RingTimerHidePending--;
            if (token is not null
                && view.RingTimerShowPending == 0
                && view.RingTimerHidePending == 0
                && !view.RingTimerUnloadQueued
                && string.Equals(view.RingTimerToken, token, StringComparison.Ordinal))
            {
                view.RingTimerToken = null;
                clearToken = true;
            }
        }
        if (clearToken && key is not null) RemoveRingTimerToken(instance, key, token);
    }

    static bool RingTimerEpochMatches(View view, int epoch)
    {
        lock (view.RingTimerGate) return view.RingTimerEpoch == epoch;
    }

    static void LogUnloadHideOutcome(IModuleContext module, Task task) =>
        LogUnloadOutcome(module, task, "ring-timer hide");

    static void LogUnloadOutcome(IModuleContext module, Task task, string action)
    {
        if (task.IsFaulted && task.Exception is { } error)
        {
            foreach (var inner in error.Flatten().InnerExceptions)
                module.Log($"Ultimatum: unload {action} failed: {inner}");
        }
        else if (task.IsCanceled)
        {
            module.Log($"Ultimatum: unload {action} canceled unexpectedly");
        }
    }

    async Task SendHideRingTimer(Player peer, string label, Func<bool>? still = null)
    {
        if (still is not null && !still()) return;
        if (!peer.HasClient || OutputEnded(peer) || !peer.Connection.PlayerSent) return;
        try
        {
            await Program.Send(peer, InstanceTimers.HideMissionTimer(InstanceTimers.MissionTimerType.Ultimatum),
                label, still: still).ConfigureAwait(false);
        }
        catch (Exception e) when (IsOutputFailure(peer, e)) { }
    }

    async Task ShowRingTimer(Player peer, Live live, uint seconds)
    {
        if (stopped || !peer.HasClient || OutputEnded(peer) || !peer.Connection.PlayerSent) return;
        if (!Active(peer, live) || peer.PlayerLife <= 0 || live.Run.Current != UltimatumRun.Stage.Fighting) return;
        var view = views.GetValue(peer, _ => new());
        var instance = peer.Instance;
        string key = RingTimerKey(peer);
        string token = NewRingTimerToken();
        int epoch;
        lock (view.RingTimerGate)
        {
            if (stopped) return;
            epoch = ++view.RingTimerEpoch;
            view.RingTimerShowPending++;
            view.RingTimerToken = token;
            instance.ContentState[key] = token;
        }
        bool pending = true;
        Func<bool> still = () => !stopped && !OutputEnded(peer) && Active(peer, live) && peer.PlayerLife > 0
            && live.Run.Current == UltimatumRun.Stage.Fighting && RingTimerEpochMatches(view, epoch);
        try
        {
            await Program.Send(peer, InstanceTimers.MissionTimer(InstanceTimers.MissionTimerType.Ultimatum, seconds),
                $"0x0163 mission timer Ultimatum: return to the ring ({seconds}s)", still: still);
            bool raced;
            bool sendCompensatingHide = false;
            bool useUnloadGuard = false;
            lock (view.RingTimerGate)
            {
                view.RingTimerShowPending--;
                pending = false;
                raced = stopped || !peer.HasClient || OutputEnded(peer) || !peer.Connection.PlayerSent
                    || !Active(peer, live) || peer.PlayerLife <= 0
                    || live.Run.Current != UltimatumRun.Stage.Fighting
                    || view.RingTimerEpoch != epoch;
                view.RingTimerShown = !raced;
                if (!raced) Volatile.Write(ref view.RingTimerRetryAfterTick, 0);
                else if (!view.RingTimerUnloadQueued)
                {
                    if (stopped)
                    {
                        view.RingTimerUnloadQueued = true;
                        useUnloadGuard = true;
                    }
                    view.RingTimerHidePending++;
                    sendCompensatingHide = true;
                }
            }
            if (sendCompensatingHide)
            {
                Func<bool> hideStill = () => !OutputEnded(peer) && (useUnloadGuard || !stopped)
                    && IsCurrentRingTimerToken(instance, key, token);
                try
                {
                    await SendHideRingTimer(peer, "0x0163 mission timer Ultimatum: hidden (raced)", hideStill);
                }
                finally
                {
                    bool clearToken = false;
                    lock (view.RingTimerGate)
                    {
                        view.RingTimerHidePending--;
                        if (view.RingTimerShowPending == 0
                            && view.RingTimerHidePending == 0
                            && (useUnloadGuard || !view.RingTimerUnloadQueued)
                            && string.Equals(view.RingTimerToken, token, StringComparison.Ordinal))
                        {
                            view.RingTimerToken = null;
                            clearToken = true;
                        }
                    }
                    if (clearToken) RemoveRingTimerToken(instance, key, token);
                }
            }
        }
        catch (Exception e) when (IsOutputFailure(peer, e))
        {
            bool clearToken = false;
            lock (view.RingTimerGate)
            {
                if (pending)
                {
                    view.RingTimerShowPending--;
                    pending = false;
                }
                if (view.RingTimerEpoch == epoch)
                {
                    view.RingTimerShown = false;
                    if (!OutputEnded(peer))
                    {
                        long next = System.Diagnostics.Stopwatch.GetTimestamp()
                            + System.Diagnostics.Stopwatch.Frequency;
                        Volatile.Write(ref view.RingTimerRetryAfterTick, next);
                    }
                }
                if (view.RingTimerShowPending == 0
                    && view.RingTimerHidePending == 0
                    && !view.RingTimerUnloadQueued
                    && string.Equals(view.RingTimerToken, token, StringComparison.Ordinal))
                {
                    view.RingTimerToken = null;
                    clearToken = true;
                }
            }
            if (clearToken) RemoveRingTimerToken(instance, key, token);
        }
        finally
        {
            if (pending)
            {
                bool clearToken = false;
                lock (view.RingTimerGate)
                {
                    view.RingTimerShowPending--;
                    if (view.RingTimerShowPending == 0
                        && view.RingTimerHidePending == 0
                        && !view.RingTimerUnloadQueued
                        && string.Equals(view.RingTimerToken, token, StringComparison.Ordinal))
                    {
                        view.RingTimerToken = null;
                        clearToken = true;
                    }
                }
                if (clearToken) RemoveRingTimerToken(instance, key, token);
            }
        }
    }

    async Task ClearRingTimer(Player peer)
    {
        if (!views.TryGetValue(peer, out var view)) return;
        bool wasShown;
        int clearEpoch;
        InstanceState instance;
        string? clearToken = null;
        string? hideToken = null;
        lock (view.RingTimerGate)
        {
            instance = peer.Instance;
            wasShown = view.RingTimerShown;
            clearEpoch = ++view.RingTimerEpoch;
            view.RingTimerShown = false;
            if (wasShown)
            {
                view.RingTimerHidePending++;
                hideToken = view.RingTimerToken;
            }
            if (view.RingTimerShowPending == 0
                && view.RingTimerHidePending == 0
                && !view.RingTimerUnloadQueued
                && view.RingTimerToken is { } token)
            {
                clearToken = token;
                view.RingTimerToken = null;
            }
        }
        if (clearToken is not null) RemoveRingTimerToken(instance, RingTimerKey(peer), clearToken);
        if (!wasShown) return;
        string? hideKey = hideToken is not null ? RingTimerKey(peer) : null;
        try
        {
            await SendHideRingTimer(peer, "0x0163 mission timer Ultimatum: hidden",
                () => !stopped && RingTimerEpochMatches(view, clearEpoch)
                    && (hideToken is null || IsCurrentRingTimerToken(instance, hideKey!, hideToken)));
        }
        finally { EndRingTimerHide(view, instance, hideKey, hideToken); }
    }

    async Task DrainRingTimerClears(Player p, Live live)
    {
        while (live.PendingRingTimerClears.TryDequeue(out var name))
        {
            lock (live.Checkpoint) live.Outside.Remove(name);
            if (Clients(p).FirstOrDefault(peer => CharacterName(peer) == name) is { } cleared)
                await ClearRingTimer(cleared);
        }
    }

    async Task SayTrialmaster(Player p, (ushort NpcRow, ushort AudioRow)? line, string label)
    {
        if (line is not var (npcRow, audioRow) || !p.HasClient || p.Closed || p.LeavingArea || !p.Connection.PlayerSent) return;
        uint npcId = views.TryGetValue(p, out var view) ? view.Npc : 0;
        if (npcId == 0)
            lock (p.Npcs) npcId = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
        if (npcId == 0) return;
        try
        {
            await PlayerOf(p).Send(InstanceNpcs.TextAudio(npcId, npcRow, audioRow),
                $"0x01c7 Trialmaster {label} (NPCs {npcRow}, NPCTextAudio {audioRow})");
        }
        catch (Exception e) when (IsOutputFailure(p, e)) { }
    }

    Task Greet(Player p, View view)
    {
        if (view.ApproachShouted || view.Npc == 0) return Task.CompletedTask;
        view.ApproachShouted = true;
        var history = TrialmasterHistory.For(CharacterName(p));
        return SayTrialmaster(p, UltimatumTables.PickTrialmasterAudio("ApproachShout", history.Streak, history.WithdrawnRound), "approach shout");
    }

    Task TrialResult(Player p, string character, bool won)
    {
        int previous = TrialmasterHistory.Finish(character, won);
        var peer = Clients(p).FirstOrDefault(c => CharacterName(c) == character);
        string result = won ? "PlayerWon" : "PlayerLost";
        return peer is null ? Task.CompletedTask : SayTrialmaster(peer, UltimatumTables.PickTrialmasterAudio(result, previous), result);
    }

    const int NaturalRollSalt = 0x554c544e;

    /// <summary>Whether the area may hold a trial: the two Act 7 rooms, a forced map or a map rolling league content
    /// (no boss arena, vault or unique map), where <see cref="Rolls"/> decides. The tick binds on this, before population.</summary>
    static bool CanPlace(Player p) => CampaignTrial(p) || MapDevices.IsMapArea(p.Layout.Hash) && S(p, "map_nuke_everything") == 0
        && S(p, "atlas_keystone_no_extra_content") == 0 && (S(p, "map_disable_leagues") & (1 << LeagueChances.Ultimatum)) == 0
        && (S(p, "map_area_contains_ultimatum") > 0 || AllowsRandomLeagueEncounters(p));

    /// <summary>Whether the trial is placed: forced (<c>map_area_contains_ultimatum</c>), or the natural roll. CoreLeagues
    /// row 24 is one the generator does not roll (+0xa0 set, as Expedition's row 21), so the chance is Expedition's: the
    /// area's WorldAreaLeagueChances chance (+116; the Ruthless row in a HardMode league), the map's league stats, then
    /// the row's own stats. Disabling the natural roll still permits forced trials.</summary>
    static bool Rolls(Player p, int seed)
    {
        if (CampaignTrial(p) || S(p, "map_area_contains_ultimatum") > 0) return true;
        if (S(p, "map_disable_ultimatum_from_chance") != 0) return false;
        int natural = LeagueChances.Current.ChanceOf(p.Layout.Id, LeagueChances.Ultimatum, LeagueFor(p).HardMode).Chance;
        int baseChance = S(p, "map_extra_content_has_no_base_chance_to_spawn") > 0 || natural <= 0 ? 0 : natural;
        long chance = baseChance * Math.Max(0L, 100L + S(p, "map_league_base_chance_+%_final")) / 100
            + AdditionalLeagueChance(p.Layout.Id, LeagueChances.Ultimatum, Stats(p), S(p, "map_ultimatum_encounter_additional_chance_%"));
        long multiplier = Math.Max(0L, 100L + S(p, "map_ultimatum_encounter_chance_+%"));
        long percent = Math.Clamp(chance, 0L, 10000L) * Math.Min(multiplier, 10000L) / 100;
        return percent > 0 && (percent >= 100 || new Random(seed ^ NaturalRollSalt).Next(100) < percent);
    }

    static bool RollsTrialmaster(byte level, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        if (stats.GetValueOrDefault(Stat.MapUltimatumTrialmasterCannotSpawn) != 0) return false;
        if (stats.GetValueOrDefault(Stat.MapUltimatumLeadsToBoss) > 0) return true;
        // The 3.23 level gate is public. The 3% base chance is a community estimate (poewiki.net/wiki/Ultimatum).
        return level >= 81 && rng.Next(10_000) < 3L * (100L + stats.GetValueOrDefault(Stat.MapUltimatumTrialmasterSpawnChancePlusPct));
    }

    async Task Place(IModuleContext module, AreaPopulated area)
    {
        var p = area.Player;
        if (stopped || p.Layout.Id is Arena or BossArena || Of(p) is not null || !CanPlace(p) || !Rolls(p, area.Seed)) return;
        var rng = new Random(area.Seed ^ 0x554c5449);
        if (Npcs.Find(UltimatumTables.Trialmaster) is not { Supported: true }
            || UltimatumTables.Monsters.Count == 0 || UltimatumTables.MonsterChoices.Count < 3) return;
        var altar = CampaignTrial(p) ? p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == AltarType) : null;
        var spot = altar is null ? AreaPopulation.EncounterSpot(area, area.Taken, rng) : (altar.X, altar.Y);
        if (spot is not { } at) return;
        var preview = Reward(p, area.Level, 1, rng);
        var encounter = UltimatumTables.PickEncounter(rng, id => S(p, id));
        if (preview is null || encounter is null || !ObjectivesSupported()) return;
        var stats = Stats(p);
        var run = new UltimatumRun(area.Seed, stats.GetValueOrDefault(Stat.MapUltimatumLasts13Rounds) > 0 ? 13 : 10,
            RollsTrialmaster(area.Level, stats, rng));
        // A guest can take the first portal. The map opener owns the first offer and the
        // owner-only catalyst conversion, independently of which connection runs the area.
        string owner = CampaignTrial(p) ? CharacterName(p) : MapOwnerOf(p) ?? CharacterName(p);
        var saved = new Kept(owner, at.X, at.Y, area.Level, encounter.Row, 0,
            CharacterSaves.ToSaved(preview), run.Save());
        var live = runs.GetValue(p.Instance, _ => new(saved, run, p.Instance));
        Keep(p, live);
        module.Log($"Ultimatum placed at ({live.X}, {live.Y}) in {p.Layout.Id}, owner={live.Owner}");
        await Task.CompletedTask;
    }

    void FlushAll()
    {
        foreach (var (instance, live) in runs) Flush(instance, live);
    }

    static Kept BuildSnapshot(Live live)
    {
        // Callers hold Checkpoint (reentrant); every gameplay writer takes the same lock around its state mutation so
        // this copy sees one consistent detached state, and Flush serializes it after releasing the lock.
        lock (live.Checkpoint)
        {
            lock (live.HeldLoot)
            {
                Item[] held = [.. live.HeldLoot], pending = [.. live.PendingPayout];
                string? killerName = live.FinalLootKiller is { } killer ? CharacterName(killer) : live.FinalLootKillerName;
                string? producerName = live.FinalLootProducer is { } producer ? CharacterName(producer) : live.FinalLootProducerName;
                uint finalMonster = live.FinalLootPending ? live.FinalLootMonster : 0;
                return new Kept(live.Owner, live.X, live.Y, live.Level, live.Encounter, live.Total, live.Preview,
                    live.Run.Save(finalMonster, killerName, live.FinalLootAwaitingKill, [.. live.LateFinalLoot],
                        [.. live.DropCaptured], [.. live.FinalLootSettled], live.FinalLootPending ? producerName : null),
                    [.. live.Members.Keys], live.Altar, [.. live.Runes], live.Party.Save(), [.. live.Hazards],
                    new(live.EffectsAt), live.Decision.Remaining, [.. live.Totems], [.. live.TotemEffects], [.. live.Daemons],
                    new(live.DaemonNext), [.. live.Raised], [.. live.DaemonCasts], [.. live.BladeBlood], new(live.Births),
                    live.Boss, live.Inscription is not null,
                    held.Length == 0 ? null : held, pending.Length == 0 ? null : pending, live.Range, live.RangeRadius,
                    [.. live.Marks], Volatile.Read(ref live.AltarShatterSent) != 0,
                    live.Related.Count == 0 ? null : [.. live.Related]);
            }
        }
    }

    // Gameplay publishes a detached Kept while it owns the run. Shutdown never waits for
    // an encounter that may itself be waiting for output or a new area frame.
    static bool Flush(InstanceState instance, Live live, bool retire = false)
    {
        bool retiredNow = false;
        while (true)
        {
            Kept pending;
            long version;
            lock (live.Checkpoint)
            {
                if (live.Retired && !retiredNow) return false;
                if (retire) { live.Retired = true; retiredNow = true; }
                if (!live.Dirty) return true;
                pending = BuildSnapshot(live);
                // Kept contains only primitives/arrays (infallible serialization); mark before releasing lock to close the retire race.
                if (retire && pending.AltarShattered) live.AltarShatterCaptured = true;
                version = live.CheckpointVersion;
            }
            string text = JsonSerializer.Serialize(pending);
            lock (live.Checkpoint)
            {
                if (!retire && live.Retired) return false;
                if (live.CheckpointVersion != version) continue;
                live.Snapshot = pending;
                instance.ContentState[StateKey] = text;
                live.Dirty = false;
                return true;
            }
        }
    }

    // Deferred keeps only mark the run dirty; Flush builds and serializes the latest state once, coalescing a burst
    // of spawns/hits but still materializing the newest state when the module retires.
    static bool Keep(Player p, Live live, bool defer = false)
    {
        lock (live.Checkpoint)
        {
            if (live.Retired) return false;
            live.CheckpointVersion++;
            live.Dirty = true;
            if (defer) return true;
        }
        return (live.Home ?? p.Instance) is { } instance ? Flush(instance, live) : true;
    }

    const string BossArena = "UltimatumBossArena";
    const string StatsKey = "Ultimatum/ParentStats";
    const string BossKey = "Ultimatum/BossAdmission";

    static bool BossAdmission(PendingTransfer? transfer) =>
        transfer?.Map is { DirectEntry: true, Area.Id: BossArena } map && map.ContentData?.ContainsKey(BossKey) == true;

    static bool BossTransferAlive(Player p, Live live) =>
        live.BossTransferPlayer is { } transferring && !Volatile.Read(ref transferring.PendingCharacterSelectExit) && !transferring.Closed
        && !transferring.Character.HardcoreDeathRecorded && ReferenceEquals(transferring.Instance, p.Instance)
        && p.Instance.Player(transferring.Id) is not null;

    async Task<bool> TravelToBoss(Player p, Live live)
    {
        // A direct admission has one occupant. Never split a party's votes and rewards across instances.
        if (!live.Run.BossRound || live.Party.Active.Skip(1).Any() || MapRunOf(p) is not { Atlas: true } map
            || AreaTransitionCatalog.HashOf(BossArena) is not ushort hash
            || p.Closed || p.LeavingArea || p.PlayerLife == 0 || p.PendingTransfer is not null) return false;
        var area = new MapDevice.MapArea(hash, BossArena, "The Tower of Ordeals", map.Area.Tier)
            { Level = live.Level, UsesAtlas = false, TierStats = true };
        // Carry the accepted modifiers and personal banks, never the altar, objects or clocks from the parent.
        var admission = new Kept(live.Owner, 0, 0, live.Level, live.Encounter, 0, live.Preview,
            live.Run.Save(), Party: live.Party.Save());
        var run = new MapDevice.Run(map.Owner, area, map.Mods,
            ReturnTo: new(p.Layout.Hash, p.InstanceNumber, live.X, live.Y))
        {
            Atlas = false, DirectEntry = true,
            ContentData = new Dictionary<string, string>
            {
                [BossKey] = JsonSerializer.Serialize(admission),
                [StatsKey] = JsonSerializer.Serialize(Stats(p)),
            },
        };
        var transfer = new PendingTransfer(hash, 0, true, AtSpawn: true)
        {
            TransitionType = InstanceTransfer.TransitionMapPortal, Map = run,
        };
        var begun = begunBossTransfers.GetOrCreateValue(transfer);
        live.BossTransferPlayer = p;
        bool disconnected = false;
        // Only OutputWriteFailedException comes from socket writes; hook exceptions propagate.
        try
        {
            Keep(p, live);
            await Pause(p, live);
            try { await ChangeArea(p, transfer, "Trialmaster final round"); }
            catch (OutputWriteFailedException) { disconnected = true; }
        }
        catch
        {
            if (!begun.Value && ReferenceEquals(live.BossTransferPlayer, p)) live.BossTransferPlayer = null;
            throw;
        }
        if (!begun.Value)
        {
            if (ReferenceEquals(live.BossTransferPlayer, p)) live.BossTransferPlayer = null;
            if (disconnected || p.Closed || p.LeavingArea || p.PlayerLife == 0)
            {
                await EndFight(p, live);
                return true;
            }
            return false;
        }
        // ChangeArea skips scheduling RunTransfer if the player closed or died in Hardcore before 0x02b4 went out.
        if ((disconnected || p.Closed || p.Character.HardcoreDeathRecorded) && ReferenceEquals(p.PendingTransfer, transfer))
            await EndFight(p, live);
        return true;
    }

    async Task ResolveBossTravel(Player p, PendingTransfer transfer, bool accepted)
    {
        if (!BossAdmission(transfer) || Of(p) is not { } live) return;
        await live.Gate.WaitAsync();
        try
        {
            if (ReferenceEquals(live.BossTransferPlayer, p)) live.BossTransferPlayer = null;
            if (accepted)
            {
                lock (live.Checkpoint)
                {
                    if (live.Run.Current != UltimatumRun.Stage.Building || !live.Run.BossRound || !Active(p, live)) return;
                    live.Party.Withdraw(CharacterName(p));
                    live.Run.FinishTransfer();
                }
                Keep(p, live);
                await ShowAllObjectives(p, live);
                await Publish(p, live);
            }
            else
            {
                bool building;
                lock (live.Checkpoint) building = live.Run.Current == UltimatumRun.Stage.Building && live.Run.BossRound && Active(p, live);
                if (!building) return;
                if (!p.Closed && !p.LeavingArea && p.PlayerLife > 0)
                {
                    await StartWave(p, live);
                    await Publish(p, live);
                }
                else
                {
                    await EndFight(p, live);
                    await Publish(p, live);
                }
            }
        }
        finally { live.Gate.Release(); }
    }

    void AdmitBoss(Player p)
    {
        if (stopped || p.Layout.Id != BossArena || p.Instance.ContentState.ContainsKey(StateKey)
            || MapRunOf(p)?.ContentData?.GetValueOrDefault(BossKey) is not { } json) return;
        Kept? saved;
        try { saved = JsonSerializer.Deserialize<Kept>(json); }
        catch (JsonException) { return; }
        if (saved is not { Party: { } party, Run: { } snapshot }
            || UltimatumParty.Restore(party)?.Find(CharacterName(p))?.Status != UltimatumParty.Status.Active
            || UltimatumRun.Restore(snapshot) is not { Current: UltimatumRun.Stage.Building, BossRound: true } run) return;
        var altar = p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == AltarType + "Arena");
        var (x, y) = altar is null ? p.Layout.Anchor : (altar.X, altar.Y);
        var live = runs.GetValue(p.Instance, _ => new Live(saved with { X = x, Y = y }, run, p.Instance));
        Keep(p, live);
    }


    async Task Enter(Player p)
    {
        AdmitBoss(p);
        if (p.Layout.Id != Arena && ItemsOf(p).Items(SacrificeSlot).Count > 0)
        {
            await RecoverStake(p);
            if (ItemsOf(p).Items(SacrificeSlot).Count > 0)
                await PlayerOf(p).Send(InstanceChat.ChatLine("Make room in your inventory and change areas to recover your Inscribed Ultimatum sacrifice."));
        }
        // The Utzaal Arena has no ordinary packs. The population event may never fire.
        if (!stopped && p.Layout.Id == Arena && !p.Instance.ContentState.ContainsKey(StateKey)
            && Inscription(p) is { } trial && PlaceTrial(p, trial) is { } arena)
        {
            var placed = runs.GetValue(p.Instance, _ => arena);
            if (ReferenceEquals(placed, arena)) Keep(p, placed);
        }
        if (Of(p) is not { } live)
        {
            if (p.Layout.Id == StandaloneTrialmasterArea) await EnterStandaloneTrialmaster(p);
            return;
        }
        if (Npcs.Find(UltimatumTables.Trialmaster) is not { Supported: true } npc) return;
        var view = views.GetValue(p, _ => new());
        // A new scene has a new inventory manager even if restored NPC ids happen to match the previous scene.
        view.RewardRound = -1;
        view.PanelRound = -1;
        view.ApproachShouted = false;
        view.RuneArrows = [];
        view.RuneArrowsExitCleared = false;
        view.RuleMode3EntrySent = view.RuleMode3ExitSent = view.WasActiveParticipant = false;
        InvalidateRingTimer(p);
        view.RewardsInitialized = view.PreviewInventoryCreated = view.BankInventoryCreated = false;
        view.BankHeight = 0;
        view.RuleRewardInventory = uint.MaxValue;
        view.PreviewItems = [];
        view.BankItems = [];
        p.Instance.ContentState.TryRemove(PreviewKey(p), out _);
        view.Objects.Clear();
        view.Shown.Clear(); view.AltarMaximum = 0; view.AltarState = -1;
        lock (p.Npcs)
            view.Npc = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
        if (view.Npc == 0 && p.Layout.Id != BossArena)
        {
            string? marker = CampaignTrial(p) ? UltimatumTables.Trialmaster + "Forced" : live.Inscription is null ? null : npc.Id;
            var at = marker is null ? null : p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == marker);
            try
            {
                view.Npc = await SpawnNpc(p, npc with { StateMachine = NpcStates(npc, live) },
                    at?.X ?? live.X, at?.Y ?? live.Y, at?.Rotation ?? 0);
            }
            catch (Exception e) when (IsOutputFailure(p, e)) { return; }
        }
        view.NpcState = -1;
        await live.Gate.WaitAsync();
        try
        {
            await ReconcilePendingWithdrawals(p, live);
            await DrainRingTimerClears(p, live);
            await Pause(p, live);
            if (p.Layout.Id != BossArena && live.Run.Current is not (UltimatumRun.Stage.Complete
                or UltimatumRun.Stage.Claimed or UltimatumRun.Stage.Failed)) await AnnounceGuards(p, live);
            try { await ShowObjectives(p, live); }
            catch (OutputWriteFailedException) { }
            if (live.PendingPayout.Count > 0) await ReleaseHeldLoot(p, live);
            bool ended = false;
            if (p.Layout.Id == BossArena && live.Run.Current == UltimatumRun.Stage.Building && Active(p, live))
                await StartWave(p, live);
            else if (p.Layout.Id != BossArena && live.Run.Current == UltimatumRun.Stage.Building && !BossTransferAlive(p, live))
            { await EndFight(p, live); ended = true; }
            else await RestoreTrialmaster(p, live.Fight);
            if (live.Fight.Boss is { FreezeSeconds: > 0 } frozen)
                await PresentTimeStopMarkers(p, frozen.Casts ?? []);
            if (p.Layout.Id != BossArena
                && live.Run.Current is not (UltimatumRun.Stage.Claimed or UltimatumRun.Stage.Failed))
            {
                try { await EnsureRuleMode3Entry(p, view); }
                catch (OutputWriteFailedException) { return; }
            }
            if (live.Run.Current == UltimatumRun.Stage.Waiting)
            {
                if (Owner(p, live))
                {
                    try { await Preview(p, view, live); }
                    catch (OutputWriteFailedException) { return; }
                }
                // The altar defaults to an empty Begin panel until it receives a stage.
                else
                {
                    try { await SendChecked(p, () => PlayerOf(p).Send(Choices(live, ClosedStage))); }
                    catch (OutputWriteFailedException) { return; }
                }
            }
            if (!ended && live.Run.Current == UltimatumRun.Stage.Failed) await EndFight(p, live);
            if (live.Run.Current is UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Building
                or UltimatumRun.Stage.Fighting or UltimatumRun.Stage.Complete or UltimatumRun.Stage.Claimed)
            {
                try { await Present(p, live); }
                catch (OutputWriteFailedException) { return; }
            }
        }
        finally { live.Gate.Release(); }
    }

    async Task<bool> Talk(Player p, uint id, SpawnedNpc npc)
    {
        if (npc.Npc.Id != UltimatumTables.Trialmaster || Of(p) is not { } live) return false;
        await live.Gate.WaitAsync();
        try
        {
            if (live.Run.Current == UltimatumRun.Stage.Failed) return true;
            if (live.Run.Current == UltimatumRun.Stage.Claimed)
            {
                // Completed trials still offer dialogue. Bloodline selection has its own eligibility check.
                if (live.Run.Completed == live.Run.Limit) return false;
                return !(Descendancies.Find("Trialmaster") is { } chaos && CanUseBloodlineAltar(p, chaos.Index));
            }
            if (live.Run.Current == UltimatumRun.Stage.Waiting)
            {
                if (!Owner(p, live) || p.PlayerLife == 0) return true;
                var view = views.GetValue(p, _ => new());
                await Greet(p, view);
                try
                {
                    await Preview(p, view, live);
                    await SendChecked(p, () => PlayerOf(p).Send(InstanceWaypoints.OpenUi(0x3a)));
                }
                catch (OutputWriteFailedException) { return true; }
            }
            else if (Active(p, live))
            {
                try { await Present(p, live, reopen: true); }
                catch (OutputWriteFailedException) { return true; }
            }
            return true;
        }
        finally { live.Gate.Release(); }
    }

    /// <summary>S→C 0x20 for every guard the trial can spawn, all of them loaded at once, while the client is still
    /// entering the area. The first wave otherwise names up to nine types in the frame that creates their monsters, and
    /// the client loads the models during the fight.</summary>
    static async Task AnnounceGuards(Player p, Live live)
    {
        if (p.Closed || p.LeavingArea) return;
        var types = new List<(ushort Row, byte Level)>();
        lock (p.Area.MonsterTypes)
            foreach (var guard in UltimatumTables.AllMonstersFor(live.Encounter))
                if (p.Area.MonsterTypes.Add((guard.Row, live.Level))) types.Add(((ushort)guard.Row, live.Level));
        if (types.Count == 0) return;
        var bytes = InstanceEntities.MonsterTypes(types, preload: (ushort)types.Count);
        string log = $"0x0020 Ultimatum guards ({types.Count}, level {live.Level})";
        // As for a type named at its first spawn: a client outside the area's frames is told directly, from a copy,
        // because the writer encrypts in place.
        bool direct = !p.Connection.WorldOutput.Started;
        if (p.Area.Owned) p.Area.Delta.Add(0, bytes, log, AreaDelta.Kind.Message, except: direct ? p : null);
        Player[] told = !p.Area.Owned
            ? [p, .. p.Frames.Players().Where(peer => !ReferenceEquals(peer, p) && !peer.Closed && !peer.LeavingArea)]
            : direct ? [p] : [];
        bool missed = false;
        foreach (var peer in told)
        {
            if (peer.Closed || peer.LeavingArea) continue;
            var sent = peer.Connection.SentMonsterTypes;
            var added = types.Where(type => sent.TryAdd(type, 0)).ToArray();
            // One client's broken connection must not keep the types from the others, or end the player's entry.
            try { await Send(peer, bytes.ToArray(), log); }
            catch (Exception e) when (IsOutputFailure(peer, e))
            {
                Console.WriteLine($"[ultimatum] guard types to {peer.Connection.Remote} failed: {e.Message}");
                foreach (var type in added) sent.TryRemove(type, out _);
                missed |= !peer.Closed && !peer.LeavingArea;
            }
        }
        // A type in the area's set is not sent again. With a client left out, its first spawn has to send it.
        if (missed)
            lock (p.Area.MonsterTypes)
                foreach (var (row, level) in types) p.Area.MonsterTypes.Remove((row, level));
    }

    static async Task EnsureRuleMode3Entry(Player p, View view)
    {
        if (view.RuleMode3EntrySent) return;
        await SendChecked(p, () => PlayerOf(p).Send(InstanceUltimatum.RuleMode3(0),
            "0x02c9 UltimatumRules mode 3 (entry)"));
        view.RuleMode3EntrySent = true;
    }

    // Initial inspection is dismissible (0x1406aca10). Stage 2 is reserved for a committed
    // party decision or a between-round choice, when the area clock must actually stop.
    static async Task Preview(Player p, View view, Live live)
    {
        var channel = PlayerOf(p);
        await SendChecked(p, () => channel.Send(InstanceUltimatum.Encounter(live.Encounter)));
        if (live.Inscription is { } trial)
        {
            await EnsureRuleMode3Entry(p, view);
            await SendChecked(p, () => channel.Send(InstanceUltimatum.Choices(PreviewStage, 0, 1, 0, 1, false,
                byte.MaxValue, UltimatumTables.WireRows(trial.Modifiers), [])));
            return;
        }
        var offers = UltimatumTables.Offers([], live.Run.Seed, 0, live.Encounter, OfferRules(p));
        await PresentRewards(p, view, live, null);
        await EnsureRuleMode3Entry(p, view);
        await SendChecked(p, () => channel.Send(InstanceUltimatum.Choices(PreviewStage, 0, 1, 0,
            (byte)live.Run.Limit, false, offers.Count == 1 ? (byte)0 : byte.MaxValue, [],
            UltimatumTables.WireRows(offers))));
    }

    static bool Begin(Player p, Live live, InstanceUltimatum.Choice choice)
    {
        if (!Owner(p, live) || !choice.Confirmed || Distance(p.Walk.Position(AreaTime(p)), (live.X, live.Y)) > Radius(p, live))
            return false;
        var rules = OfferRules(p);
        if (choice.Index >= UltimatumTables.Offers([], live.Run.Seed, 0, live.Encounter, rules).Count) return false;
        lock (live.Checkpoint)
        {
            live.Party.Join(live.Owner, live.Preview);
            foreach (var peer in Clients(p).Where(peer => peer != p && peer.PlayerLife > 0
                && Distance(peer.Walk.Position(AreaTime(peer)), (live.X, live.Y)) <= Radius(p, live)).Take(5))
            {
                var rng = new Random(RewardSeed(live.Run.Seed, CharacterName(peer), 1));
                if (Reward(peer, live.Level, 1, rng, mapOwner: false) is { } preview)
                    live.Party.Join(CharacterName(peer), CharacterSaves.ToSaved(preview));
            }
            live.Run.Open(live.Encounter, rules);
            BeginDecision(live);
        }
        return true;
    }

    async Task<bool> Choose(Player p, byte[] message)
    {
        if (!InstanceUltimatum.TryReadChoice(message, out var choice)) return true;
        return await Decide(p, choice);
    }

    async Task<bool> Withdraw(Player p, byte[] message) => !InstanceUltimatum.IsWithdraw(message)
        || await Decide(p, new(255, true));

    async Task<bool> Decide(Player p, InstanceUltimatum.Choice choice)
    {
        if (Of(p) is not { } live) return true;
        await live.Gate.WaitAsync();
        try
        {
            var view = views.GetValue(p, _ => new());
            if (view.Npc == 0) lock (p.Npcs) view.Npc = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
            if (stopped || p.Closed || p.LeavingArea || p.PlayerLife == 0 || view.Npc == 0) return true;
            if (live.Inscription is { } trial)
            {
                await AcceptTrial(p, live, trial, choice);
                return true;
            }
            if (live.Run.Current == UltimatumRun.Stage.Waiting && !Begin(p, live, choice)) return true;
            if (!Active(p, live)) return true;
            if (choice.Index == 255 && choice.Confirmed)
            {
                if (live.Run.Current is not (UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Complete)) return true;
                await PayRewards(p, live);
                await StartVotedRound(p, live);
                await Publish(p, live);
                return true;
            }
            if (live.Run.Current != UltimatumRun.Stage.Choosing
                || !live.Party.Vote(CharacterName(p), choice.Index, choice.Confirmed, live.Run.Offered.Count)) return true;
            Keep(p, live);
            await StartVotedRound(p, live);
            if (live.Run.Current == UltimatumRun.Stage.Choosing && live.Run.Completed > 0) await Pause(p, live);
            await Publish(p, live);
            return true;
        }
        finally { live.Gate.Release(); }
    }

    // The last wave has no next inventory. The native decision window disables both buttons
    // in that state, so settle each challenger under the same gate as an early withdrawal.
    static List<(uint Id, WorldItemObject Ground)>? CommitRewards(Player p, Live live)
    {
        if ((live.Home ?? p.Instance) is not { } instance) return null;
        string owner = CharacterName(p);
        List<Item> rewards = [];
        string? withdrawalId = null;
        lock (live.Checkpoint)
        {
            if (live.Retired) return null;
            if (live.Run.Current is not (UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Complete)) return null;
            if (live.Party.Withdraw(owner) is not { } savedRewards) return null;
            if (!live.Party.Any) live.Run.Claim();
            rewards = [.. savedRewards.Select(saved => CharacterSaves.FromSaved(saved, ItemsFor(p)))];
            // Persist the withdrawal record atomically with withdrawing the party: a reload between the two would
            // otherwise restore the party without the rewards record and lose them.
            if (rewards.Count > 0) withdrawalId = AddPendingWithdrawal(instance, owner, rewards);
            live.CheckpointVersion++;
            live.Dirty = true;
        }
        // Persist the withdrawal before any hook in Ground.Add can retire/reload this encounter. If Keep rejects the
        // snapshot because the module retired, leave the record for the replacement module to reconcile and place once.
        if (!Keep(p, live)) return null;
        // If a replacement module already claimed this record, it owns placement; bail out instead of re-persisting.
        if (withdrawalId is not null && !RemovePendingWithdrawal(instance, withdrawalId)) return null;
        var created = new List<(uint Id, WorldItemObject Ground)>();
        int processed = 0;
        try
        {
            for (; processed < rewards.Count; processed++)
            {
                if (live.Retired)
                {
                    if (processed < rewards.Count) AddPendingWithdrawal(instance, owner, rewards.GetRange(processed, rewards.Count - processed));
                    return created;
                }
                var item = rewards[processed];
                var ground = new WorldItemObject(live.X, live.Y, item);
                uint id = instance.Ground.Add(ground, p, shared: false);
                if (id != 0) created.Add((id, ground));
            }
        }
        catch
        {
            if (processed < rewards.Count) AddPendingWithdrawal(instance, owner, rewards.GetRange(processed, rewards.Count - processed));
            throw;
        }
        return created;
    }

    bool ScheduleAltarShatter(Player p, Live live)
    {
        uint altarId = live.Altar;
        if (altarId == 0) return false;
        Player? target = p.HasClient && p.Frames.Running && !p.Closed && !p.LeavingArea ? p
            : Clients(p).FirstOrDefault(c => c.HasClient && c.Frames.Running && !c.Closed && !c.LeavingArea);
        if (target is null) return false;
        // Mark AltarShatterSent and Dirty atomically under Checkpoint so a retiring module never
        // leaves AltarShattered = false in the saved snapshot while still scheduling CommitAfter.
        lock (live.Checkpoint)
        {
            if (live.Retired) return false;
            if (Interlocked.Exchange(ref live.AltarShatterSent, 1) != 0) return false;
            Volatile.Write(ref live.AltarShatterInFlight, 1);
            live.CheckpointVersion++;
            live.Dirty = true;
        }
        bool persisted;
        long scheduledTick = 0;
        bool succeeded = false;
        bool retired = false;
        try
        {
            persisted = (live.Home ?? p.Instance) is not { } instance || Flush(instance, live);
            scheduledTick = System.Diagnostics.Stopwatch.GetTimestamp();
            lock (live.Checkpoint)
            {
                if (!persisted && !live.AltarShatterCaptured && live.Snapshot?.AltarShattered != true)
                    return false;
                Volatile.Write(ref live.AltarShatterScheduledTick, scheduledTick);
                Volatile.Write(ref live.AltarShatterInFlight, 0);
                retired = live.Retired;
                succeeded = true;
            }
        }
        finally
        {
            if (!succeeded)
            {
                lock (live.Checkpoint)
                {
                    Volatile.Write(ref live.AltarShatterInFlight, 0);
                    if (!live.AltarShatterCaptured && live.Snapshot?.AltarShattered != true)
                        Interlocked.Exchange(ref live.AltarShatterSent, 0);
                }
            }
        }
        byte[] packet = InstanceProtocol.AnimationUpdate(altarId, 0, AltarShatterClip, 1);
        string log = $"0x01b2 Ultimatum altar 0x{altarId:x} shatter_02";
        CommitAfter(target.Area, retired ? 0 : VictoryShatterDelaySeconds, here => here.Delta.Add(altarId, packet, log));
        return true;
    }

    async Task PayRewards(Player p, Live live, bool victoryShatter = false)
    {
        bool choosing = live.Run.Current == UltimatumRun.Stage.Choosing;
        if (CommitRewards(p, live) is not { } created) return;
        bool early = choosing && live.Run.Completed > 0;
        if (early) TrialmasterHistory.Withdraw(CharacterName(p), live.Run.Completed);
        if (choosing && live.Run.Completed > 0) await Pause(p, live);
        // Only shatter the altar once the encounter has ended (Complete or Claimed), never under
        // party members who keep fighting after an early withdrawal.
        bool altarShattersNow = live.Run.Current is UltimatumRun.Stage.Complete or UltimatumRun.Stage.Claimed;
        bool shatterStarted = altarShattersNow && ScheduleAltarShatter(p, live);
        if (created.Count > 0)
        {
            var placed = new List<(uint Id, WorldItemObject Item, string Log)>(created.Count);
            foreach (var (id, ground) in created)
                placed.Add((id, ground, "Ultimatum earned reward"));
            if (!p.HasClient || !p.Frames.Running)
            {
                foreach (var (id, ground, log) in placed)
                {
                    if (p.Closed || p.LeavingArea) break;
                    try { await SendGroundItem(p, id, ground, log, justDropped: true); }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[ultimatum] reward notification to {p.Connection.Remote} failed: {e.Message}");
                        break;
                    }
                }
            }
            else if (!p.Closed && !p.LeavingArea)
            {
                bool retired;
                long scheduledTick;
                int inFlight;
                lock (live.Checkpoint)
                {
                    retired = live.Retired;
                    scheduledTick = Volatile.Read(ref live.AltarShatterScheduledTick);
                    inFlight = Volatile.Read(ref live.AltarShatterInFlight);
                }
                double lootDelay;
                if (victoryShatter || shatterStarted)
                    lootDelay = VictoryLootDelaySeconds;
                else if (altarShattersNow && scheduledTick > 0)
                    lootDelay = Math.Max(0, VictoryLootDelaySeconds - System.Diagnostics.Stopwatch.GetElapsedTime(scheduledTick).TotalSeconds);
                else if (altarShattersNow && inFlight != 0)
                    // Post-reload AltarShattered claims use WithdrawalLootDelaySeconds; an active in-flight Flush waits VictoryLootDelaySeconds so peer loot does not drop before the shatter.
                    lootDelay = VictoryLootDelaySeconds;
                else
                    lootDelay = WithdrawalLootDelaySeconds;
                var (batchSize, stepSeconds) = ChestAnimations.FountainStep(
                    placed.Count, VictoryLootStaggerSeconds, VictoryLootMaxSpreadSeconds);
                int batchIndex = 0;
                for (int i = 0; i < placed.Count; i += batchSize, batchIndex++)
                {
                    var batch = placed.GetRange(i, Math.Min(batchSize, placed.Count - i));
                    double when = retired ? 0 : Math.Max(0, lootDelay) + batchIndex * stepSeconds;
                    CommitAfter(p.Area, when, here =>
                    {
                        if (p.Closed || p.LeavingArea || !ReferenceEquals(p.Area, here) || !p.Connection.CanReceiveArea) return;
                        foreach (var (id, ground, log) in batch)
                        {
                            if (here.Objects.Has(id) || here.Delta.HasCreateFor(id, p)
                                || !ReferenceEquals(p.Instance?.Ground.Get(id), ground)) continue;
                            byte[] create = InstanceEntities.CreateObject(
                                id,
                                InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
                                GroundBlob(p, id, ground, justDropped: true));
                            here.Delta.Add(id, create, log, AreaDelta.Kind.Create, only: p);
                            here.Delta.Add(id, InstanceProtocol.EnterWakeZone(id), only: p);
                        }
                    });
                }
            }
        }
        if (early) await SayTrialmaster(p, UltimatumTables.WithdrawalAudio, "reward taken");
    }

    static async Task SendChecked(Player p, Func<Task> send)
    {
        try { await send(); }
        catch (OutputWriteFailedException) { throw; }
        catch (Exception e) when (IsOutputFailure(p, e)) { throw new OutputWriteFailedException(e); }
    }

    static async Task<T> SendChecked<T>(Player p, Func<Task<T>> send)
    {
        try { return await send(); }
        catch (OutputWriteFailedException) { throw; }
        catch (Exception e) when (IsOutputFailure(p, e)) { throw new OutputWriteFailedException(e); }
    }

    static bool ConnectionEnded(Player p) =>
        p.Closed || p.Connection.WorldOutput.Closed || p.Connection.Ended.Task.IsCompleted;

    static bool OutputEnded(Player p) => p.LeavingArea || ConnectionEnded(p);

    static bool IsOutputFailure(Player p, Exception error) =>
        error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || OutputEnded(p) && error is OperationCanceledException or InvalidOperationException;

    static void BeginDecision(Live live)
    {
        lock (live.Checkpoint)
        {
            live.Decision.Reset(); live.ChoiceTick = System.Diagnostics.Stopwatch.GetTimestamp();
            live.PublishedChoiceSecond = -1;
        }
    }

    async Task<bool> ForfeitMissing(Player p, Live live)
    {
        // A disconnect during a module reload can miss PlayerLeaving. Do not let the absent
        // voter hold the instance clock forever. A registered peer still loading keeps their place.
        bool changed = false;
        var present = p.Instance.PlayersSnapshot;
        foreach (var member in live.Party.Active.ToArray())
        {
            if (present.Any(peer => ReferenceEquals(peer.Instance, p.Instance) && !peer.Closed && !peer.LeavingArea
                && CharacterName(peer) == member.Name && (!peer.Connection.PlayerSent || peer.PlayerLife > 0))) continue;
            bool failed;
            lock (live.Checkpoint)
            {
                failed = live.Party.Fail(member.Name);
                if (failed) live.Outside.Remove(member.Name);
            }
            if (!failed) continue;
            if (Clients(p).FirstOrDefault(peer => CharacterName(peer) == member.Name) is { } dead)
                await ClearRingTimer(dead);
            changed = true;
            Keep(p, live);
            if (live.Run.Current == UltimatumRun.Stage.Fighting || live.Run.Completed > 0)
                await TrialResult(p, member.Name, won: false);
        }
        return changed;
    }

    async Task TickDecision(Player p, Live live, bool paused)
    {
        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        double seconds;
        lock (live.Checkpoint)
        {
            seconds = System.Diagnostics.Stopwatch.GetElapsedTime(live.ChoiceTick, at).TotalSeconds;
            live.ChoiceTick = at;
        }
        bool changed = await ForfeitMissing(p, live);
        if (!live.Party.Any)
        {
            await EndFight(p, live);
            await Publish(p, live);
            return;
        }

        int count = live.Party.ActiveCount;
        bool ready = Voters(p, live).Count() == count;
        lock (live.Checkpoint) live.Decision.Advance(seconds, ready && count > 1);
        // After a deferred death, departure or reload the last survivor may already have
        // confirmed. A solo decision has no deadline, so it must not require another packet.
        if (ready && (live.Party.Decided || count > 1 && live.Decision.Expired))
        {
            // PausedTick runs outside the shared world frame. Release the trial's
            // hold there, then recheck the votes and add the wave on AreaTick so
            // every participant receives the creates before the first attack.
            if (paused)
            {
                await ReleasePause(p);
                return;
            }
            await StartVotedRound(p, live, expired: count > 1 && live.Decision.Expired);
        }
        else if (!paused && live.Run.Completed > 0) await Pause(p, live);
        int remaining = (int)Math.Ceiling(live.Decision.Remaining);
        if (changed || remaining != live.PublishedChoiceSecond || live.Run.Current != UltimatumRun.Stage.Choosing)
        {
            live.PublishedChoiceSecond = remaining;
            Keep(p, live); await Publish(p, live);
        }
    }

    async Task StartVotedRound(Player p, Live live, bool expired = false)
    {
        Player? driver;
        lock (live.Checkpoint)
        {
            if (live.Run.Current != UltimatumRun.Stage.Choosing) return;
            var challengers = Voters(p, live).ToArray();
            if (challengers.Length != live.Party.ActiveCount || challengers.MinBy(peer => peer.Id) is not { } picked
                || live.Party.Resolve(live.Run.Seed ^ live.Run.Completed, live.Run.Offered.Count, expired) is not byte index
                || live.Run.Accept(index, true) is null) return;
            driver = picked;
        }
        if (!await TravelToBoss(driver, live)) await StartWave(driver, live);
    }

    async Task StartWave(Player p, Live live)
    {
        lock (live.Checkpoint)
        {
            live.Outside.Clear();
            foreach (ushort hash in live.Run.Active) live.EffectsAt.TryAdd(hash, AreaTime(p));
            live.Party.ClearVotes();
            live.RoundFloor = p.Instance?.World.NextMonsterId ?? 0;
            lock (live.HeldLoot)
            {
                live.DropCaptured.Clear();
                live.DropCapturedOrder.Clear();
                live.KillCredited.Clear();
                live.KillProducers.Clear();
            }
        }
        Keep(p, live);
        foreach (var peer in Clients(p)) await ClearRingTimer(peer);
        foreach (var peer in Challengers(p, live)) await PlayerEffects(peer, live);
        await Pause(p, live);
        await ResetObjectives(p, live);
        await BuildWave(p, live);
        if (live.Run.Current == UltimatumRun.Stage.Fighting)
        {
            if ((p.Closed || p.LeavingArea || p.PlayerLife == 0) && Voters(p, live).MinBy(peer => peer.Id) is { } next)
                p = next;
            var line = UltimatumTables.RoundStartAudio(ObjectiveKind(live));
            foreach (var peer in Clients(p)) await SayTrialmaster(peer, line, $"round {live.Run.Completed + 1} start");
            try { await BuildHazards(p, live); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
            {
                Console.WriteLine($"[Ultimatum] hazard generation failed: {e.Message}");
                await EndFight(p, live);
            }
        }
    }

    static int ScaledPopulation(int count, int percent) => (int)Math.Clamp(count * (100L + percent) / 100, 1, 200);

    static int WavePopulation(Player p) =>
        ScaledPopulation(24, Stats(p).GetValueOrDefault(Stat.MapUltimatumMonsterQuantityPlusPct));

    static (int X, int Y)? WaveCell(AreaLayout layout, (int X, int Y) centre, int radius, int size,
        (int X, int Y) proposed, bool boss)
    {
        bool Fits((int X, int Y) cell) => Distance(cell, centre) <= radius && layout.WalkableFor(cell.X, cell.Y, size);
        // Near starts looking six cells away, so the proposed cell comes first.
        if (Fits(proposed)) return proposed;
        var near = layout.Near(proposed);
        if (Fits(near)) return near;
        // Near accepts any walkable cell. A large guard may not fit there. Search around the
        // proposed point without rerolling the guard, and allow the sole boss the whole arena.
        int reach = boss ? radius + Math.Max(Math.Abs(proposed.X - centre.X), Math.Abs(proposed.Y - centre.Y)) : 6;
        for (int r = 1; r <= reach; r++)
            for (int i = -r; i < r; i++)
            {
                if (Fits((proposed.X + i, proposed.Y - r))) return (proposed.X + i, proposed.Y - r);
                if (Fits((proposed.X + r, proposed.Y + i))) return (proposed.X + r, proposed.Y + i);
                if (Fits((proposed.X - i, proposed.Y + r))) return (proposed.X - i, proposed.Y + r);
                if (Fits((proposed.X - r, proposed.Y - i))) return (proposed.X - r, proposed.Y - i);
            }
        return null;
    }

    /// <summary>A cell anywhere in the trial's radius, every part of it equally likely, that can be walked to from the
    /// altar. Without one, a cell near the altar.</summary>
    static (int X, int Y) WaveSite(Live live, Func<(int X, int Y), bool> reached, int radius, Random rng)
    {
        for (int tries = 0; tries < 40; tries++)
        {
            double angle = rng.NextDouble() * Math.Tau, distance = Math.Sqrt(rng.NextDouble()) * radius;
            (int X, int Y) at = ((int)Math.Round(live.X + Math.Cos(angle) * distance),
                (int)Math.Round(live.Y + Math.Sin(angle) * distance));
            if (reached(at)) return at;
        }
        return (live.X + rng.Next(-30, 31), live.Y + rng.Next(-30, 31));
    }

    async Task BuildWave(Player p, Live live, bool replenish = false)
    {
        var rng = new Random(unchecked(live.Run.Seed ^ (live.Run.Completed + 1) * 7919 ^ live.Batches++ * 2017));
        var spawned = new List<uint>();
        var mods = WaveModifiers(p, live);
        // Server population calibration; the original server's kill quota is not exported in client tables.
        var kind = ObjectiveKind(live);
        int quota = live.Run.BossRound ? 1 : 24;
        if (!live.Run.BossRound && kind == UltimatumObjective.Kind.Exterminate)
        {
            int extermPct = Stats(p).GetValueOrDefault(Stat.MapUltimatumExterminateEncounterMonstersRequiredPlusPct);
            quota = ScaledPopulation(24, extermPct);
            if (Quantities.HasOverrides)
                quota = (int)Math.Clamp(Quantities.Of("ultimatum_exterminate_monster_count", quota,
                    UltimatumExterminateInputs, [extermPct], LeagueFor(p)), 1, 200);
        }
        int count = live.Run.BossRound ? 1 : WavePopulation(p);
        if (replenish) count = Math.Max(0, count - live.Run.Living.Count);
        bool wager = Stats(p).GetValueOrDefault(Stat.MapUltimatumAlwaysRuinMonsters) > 0;
        bool usesGuards = UltimatumTables.Encounters.FirstOrDefault(e => e.Row == live.Encounter) is { } enc
            && UltimatumTables.UsesGuards(enc);
        int types = UltimatumTables.RuinTier(live.Run.Active).Types;
        var ruin = !live.Run.BossRound && usesGuards && (wager || types > 0)
            ? UltimatumTables.RuinGuards.Where(g => wager || live.RuinOrder.AsSpan(0, types).Contains(g.MonsterType))
                .Select(guard => (Guard: guard, Kit: GuardKit(p, guard, live.Level, mods.Effects)))
                .Where(pair => pair.Kit.Any(s => AppliesRuin(s.Attack))).ToArray() : [];
        var replacements = !wager && ruin.Length > 0
            ? ruin.ToDictionary(pair => pair.Guard.Id.Replace("Ruin", "", StringComparison.Ordinal)) : null;
        int radius = Radius(p, live);
        var reached = live.Run.BossRound ? null : ReachedInside(p.Layout, (live.X, live.Y), radius);
        // A kit costs several milliseconds and is the same for every guard of a type in this wave.
        var kits = new Dictionary<int, IReadOnlyList<MonsterKitSkill>>();
        for (int i = 0; i < count && !stopped; i++)
        {
            // Spawning yields between monsters. The driver can leave while its departure handler
            // waits for this gate. Continue the same wave through a living participant.
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0)
            {
                if (Voters(p, live).MinBy(peer => peer.Id) is not { } next) break;
                p = next;
            }
            var special = wager && ruin.Length > 0 ? ruin[rng.Next(ruin.Length)] : default;
            var pool = UltimatumTables.MonstersFor(live.Encounter);
            var variety = live.Run.BossRound ? Monsters.Find(UltimatumTables.Boss)
                : special.Guard ?? (pool is { Count: > 0 } ? pool[rng.Next(pool.Count)] : null);
            if (variety is not null && replacements is not null && replacements.TryGetValue(variety.Id, out special))
                variety = special.Guard;
            if (variety is not { Supported: true }) break;
            var proposed = reached is null ? (live.X + rng.Next(-30, 31), live.Y + rng.Next(-30, 31))
                : WaveSite(live, reached, radius - 3, rng);
            if (WaveCell(p.Layout, (live.X, live.Y), radius, Math.Clamp(variety.ObjectSize - 1, 0, 4),
                proposed, live.Run.BossRound) is not { } at) continue;
            var rarity = live.Run.BossRound ? MonsterRarity.Unique : i % 8 == 0 ? MonsterRarity.Rare : MonsterRarity.Normal;
            var rareMods = rarity == MonsterRarity.Rare
                && live.Run.Active.Any(h => UltimatumTables.Find(h)?.Id == "MonsterExtraRareModifiers")
                ? LethalRareModifiers(variety, live.Level, rng.Next(), S(p, "map_rare_monster_num_additional_modifiers")) : null;
            var controlledKit = live.Run.BossRound ? TrialmasterKit(p, variety, live.Level) : special.Kit;
            if (controlledKit is null && kind == UltimatumObjective.Kind.Defense
                && !kits.TryGetValue(variety.Row, out controlledKit))
                kits[variety.Row] = controlledKit = GuardKit(p, variety, live.Level, mods.Effects);
            uint id = await SpawnMonster(p, variety, live.Level, rarity,
                at.Item1, at.Item2, mods: rareMods, extraMods: mods, instanceOwned: true,
                scripted: live.Run.BossRound || kind == UltimatumObjective.Kind.Defense, extraKit: controlledKit,
                // A member from admission on, so a summon it casts before this await returns links to it.
                owned: (admitted, body) => { live.Members.TryAdd(admitted, 0); body.EntranceGrace = true; });
            if (id != 0)
            {
                lock (live.Checkpoint)
                {
                    spawned.Add(id); live.Members.TryAdd(id, 0);
                    live.Births[id] = AreaTime(p);
                    if (live.Run.BossRound) live.Boss = new(id, Next: AreaTime(p) + 1, Casts: [], Zones: []);
                }
                Keep(p, live, defer: true);
            }
        }
        if ((!replenish && spawned.Count == 0) || stopped)
        {
            await EndFight(p, live);
            Keep(p, live);
            return;
        }
        if (replenish)
            lock (live.Checkpoint) live.Run.Replenished(spawned);
        else
        {
            // Extra monsters increase the population, not the kill requirement. Terrain can limit actual spawns.
            lock (live.Checkpoint)
            {
                live.Total = Math.Min(quota, spawned.Count);
                live.Run.Spawned(spawned, MakeObjective(p, live, kind, live.Total));
                live.LastTick = AreaTime(p); live.NextRefill = live.LastTick + 2;
            }
            await ShowAllObjectives(p, live);
        }
        Keep(p, live);
        foreach (uint id in spawned)
            if (p.Area.Monsters.TryGetValue(id, out var monster)) monster.EntranceGrace = false;
        await RestoreTrialmaster(p, live.Fight);
    }

    /// <summary>Lethal Rare Monsters' client description adds two modifiers; the ordinary pool owns weights and caps.</summary>
    public static MonsterModSet LethalRareModifiers(MonsterCatalog.Variety variety, byte level, int seed, int mapExtra = 0)
    {
        var rng = new Random(seed);
        int count = MonsterModCatalog.AffixCount(MonsterRarity.Rare, level, rng) + 2 + Math.Max(0, mapExtra);
        return MonsterModRolls.Roll(variety, level, MonsterRarity.Rare, rng, alone: true, count: count);
    }

    static MonsterModSet WaveModifiers(Player p, Live live)
    {
        var rng = new Random(unchecked(live.Run.Seed ^ live.Run.Completed * 2017));
        var rows = live.Run.Active.Where(h => UltimatumTables.Find(h)?.Id != "MonsterBuffAcceleratingSpeed")
            .SelectMany(h => UltimatumTables.Find(h)?.Mods ?? [])
            .Concat(UltimatumTables.WaveMods(live.Run.Completed + 1));
        var mods = new List<ItemMod>();
        var stats = new Dictionary<uint, int>();
        foreach (int row in rows)
        {
            if (ItemsFor(p).Mods.Row(row) is not { } mod) continue;
            var rolled = mod.Roll(ModSection.Explicit, rng);
            mods.Add(rolled);
            for (int i = 0; i < mod.Stats.Count && i < rolled.Values.Count; i++)
            {
                uint stat = mod.Stats[i].Id;
                stats[stat] = stats.GetValueOrDefault(stat) + rolled.Values[i];
                if (stat == Stat.Of("resist_all_%"))
                    stats[Stat.BaseResistAllElementsPct] = stats.GetValueOrDefault(Stat.BaseResistAllElementsPct) + rolled.Values[i];
            }
        }
        int tier = AstrolabeTier(p);
        if (tier > 0)
        {
            stats[MonsterModCatalog.EncounterLifeStat] = stats.GetValueOrDefault(MonsterModCatalog.EncounterLifeStat) + 30 * tier;
            stats[Stat.DamagePlusPct] = stats.GetValueOrDefault(Stat.DamagePlusPct) + 20 * tier;
        }
        stats[Stat.MonsterSlainExperiencePlusPct] = S(p, "map_ultimatum_monster_experience_+%");
        int atlasDamage = Stats(p).GetValueOrDefault(Stat.MapUltimatumMonsterDamagePlusPctFinal);
        if (atlasDamage != 0) stats[Stat.UltimatumMonsterDamagePlusPctFinalFromAtlas] = atlasDamage;
        return new(mods, [], new(stats));
    }

    static int Radius(Player p, Live live)
    {
        int radius = 70;
        foreach (ushort hash in live.Run.Active)
        {
            if (UltimatumTables.Find(hash) is not { Id: "Radius1", ArenaRadius: > 0 } limited) continue;
            radius = limited.ArenaRadius;
            break;
        }
        int atlasGrowth = S(p, "map_ultimatum_encounter_radius_+%_per_round");
        int code = Math.Clamp(radius + atlasGrowth * live.Run.Completed * radius / 100, 20, 150);
        return !Quantities.HasOverrides ? code
            : (int)Math.Truncate(Math.Clamp(Quantities.OfDouble("wave13_ultimatum_round_radius", code,
                UltimatumRoundRadiusInputs, [radius, atlasGrowth, live.Run.Completed], Program.LeagueFor(p)), 20, 150));
    }

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    async Task Tick(Player p)
    {
        if (Of(p) is not { } live) return;
        await (live.Run.Current switch
        {
            UltimatumRun.Stage.Waiting when views.TryGetValue(p, out var view) && !view.ApproachShouted => TickApproach(p, live, view),
            UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Fighting => TickActive(p, live),
            UltimatumRun.Stage.Building when p.Layout.Id != BossArena && !BossTransferAlive(p, live) => TickActive(p, live),
            _ => Task.CompletedTask,
        });
        await TrimCorpses(p, live);
    }

    async Task TickApproach(Player p, Live live, View view)
    {
        if (!p.HasClient || p.Closed || p.LeavingArea || p.PlayerLife == 0) return;
        if (Distance(p.Walk.Position(AreaTime(p)), (live.X, live.Y)) > Radius(p, live) + 20) return;
        if (!await live.Gate.WaitAsync(0)) return;
        try
        {
            if (live.Run.Current == UltimatumRun.Stage.Waiting) await Greet(p, view);
        }
        finally { live.Gate.Release(); }
    }

    async Task TickActive(Player p, Live live)
    {
        if ((Challengers(p, live).MinBy(peer => peer.Id) ?? Clients(p).MinBy(peer => peer.Id)) is not { } driver
            || !ReferenceEquals(driver, p) || !await live.Gate.WaitAsync(0)) return;
        try
        {
            await ReconcilePendingWithdrawals(p, live);
            if (AreaTime(p) >= live.CapturedGoneAt) await RemoveCaptured(p, live);
            await DrainRingTimerClears(p, live);
            if (!live.CanContinue)
            { await EndFight(p, live); Keep(p, live); await Publish(p, live); return; }
            // A replacement module restores an existing choice before combat resumes; no new scene entry is needed.
            if (live.Run.Current == UltimatumRun.Stage.Choosing)
            {
                await TickDecision(p, live, paused: false);
                return;
            }
            if (p.Layout.Id != BossArena && live.Run.Current == UltimatumRun.Stage.Building && !BossTransferAlive(p, live))
            { await EndFight(p, live); Keep(p, live); await Publish(p, live); return; }
            if (live.Run.Current != UltimatumRun.Stage.Fighting) return;
            if (ApplyQueuedDeferredDrops(p, live)) _ = ReleaseLateFinalLootAsync(p, live);
            bool changed = false;
            // Settle a pending final roll when its known killer left, when its drop callback already ran, or when no
            // kill/drop callback was ever observed (an unowned death may emit neither MonsterKilled nor a Kill credit).
            // Once a kill/drop callback is known, its drop runs later in the same kill chain even if other hooks or
            // queued projectile work delay it past the grace window, so the deadline must not cut it off.
            if (live.FinalLootPending)
            {
                double killNow = AreaTime(p);
                bool cancelled = false;
                lock (live.Checkpoint)
                {
                    if (double.IsPositiveInfinity(live.FinalLootDeadline))
                        live.FinalLootDeadline = killNow + FinalLootGraceSeconds;
                    var finalKiller = ResolveFinalLootKiller(live, p);
                    if (!live.FinalLootAwaitingKill && live.FinalLootKillerName is not null)
                        cancelled = finalKiller is null || finalKiller.Closed || finalKiller.LeavingArea
                            || !ReferenceEquals(finalKiller.Instance, live.Home ?? p.Instance);
                    if (!cancelled && live.FinalLootProducerName is not null)
                    {
                        var finalProducer = ResolveFinalLootProducer(live, p);
                        cancelled = finalProducer is null || finalProducer.Closed || finalProducer.LeavingArea
                            || !ReferenceEquals(finalProducer.Instance, live.Home ?? p.Instance);
                    }
                    if (!cancelled && FinalDropCaptured(live, live.FinalLootMonster)) cancelled = true;
                    if (!cancelled && (live.FinalLootAwaitingKill || live.FinalLootRestored) && killNow >= live.FinalLootDeadline) cancelled = true;
                    if (cancelled)
                    {
                        CancelFinalLoot(live, trackLate: true);
                        changed = true;
                    }
                }
            }
            bool readyNow;
            lock (live.Checkpoint) readyNow = live.Run.Ready && !live.FinalLootPending;
            if (readyNow)
            {
                await Finish(p, live);
                Keep(p, live);
                await Publish(p, live);
                return;
            }
            changed |= await FailRuined(p, live);
            uint[] livingSnapshot;
            lock (live.Checkpoint) livingSnapshot = [.. live.Run.Living];
            foreach (uint id in livingSnapshot)
                if (p.Area.Monsters.TryGetValue(id, out var monster) && (monster.Dead || monster.Life == 0))
                {
                    lock (live.Checkpoint)
                    {
                        bool wasReady = live.Run.Ready;
                        bool nowReady = live.Run.Killed(id);
                        changed = true;
                        if (!wasReady && nowReady)
                        {
                            // Counted the corpse before its queued kill/loot callback: keep the round in Fighting until the
                            // final roll is captured (TrialDrops may have run before MonsterKilled), or settle it as empty
                            // when no roll is expected or its callback can never arrive (deadline in TickActive).
                            if (ExpectLootRoll(p, id) && !FinalDropCaptured(live, id))
                            {
                                live.FinalLootMonster = id;
                                live.FinalLootPending = true;
                                var credited = KillCreditedOf(live, id);
                                SetFinalLootKiller(live, credited);
                                SetFinalLootProducer(live, KillProducerOf(live, id) ?? credited);
                                live.FinalLootAwaitingKill = credited is null;
                                live.FinalLootDeadline = AreaTime(p) + FinalLootGraceSeconds;
                            }
                            else ClearFinalLoot(live);
                        }
                    }
                }
            if (!live.CanContinue) { await EndFight(p, live); Keep(p, live); await Publish(p, live); return; }
            if (live.Run.Current == UltimatumRun.Stage.Fighting && p.Paused)
            {
                Keep(p, live);
                if (changed) await Publish(p, live);
                return;
            }
            double now = AreaTime(p);
            int radius = Radius(p, live);
            live.TickChallengers.Clear();
            foreach (var c in Challengers(p, live)) live.TickChallengers.Add(c);
            try
            {
                foreach (var peer in live.TickChallengers)
                {
                    // BuildWave sets LastTick for a new round. A restored fight must reclaim its player buffs.
                    await PlayerEffects(peer, live);
                    if (p.Paused)
                    {
                        if (!live.CanContinue) { await EndFight(p, live); changed = true; }
                        Keep(p, live);
                        if (changed) await Publish(p, live);
                        return;
                    }
                    string name = CharacterName(peer);
                    if (!Active(peer, live) || peer.PlayerLife <= 0
                        || live.Run.Current != UltimatumRun.Stage.Fighting)
                    {
                        lock (live.Checkpoint) live.Outside.Remove(name);
                        await ClearRingTimer(peer);
                        continue;
                    }
                    bool inRing = live.Inscription is not null || p.Layout.Id == BossArena
                        || Distance(peer.Walk.Position(now), (live.X, live.Y)) <= radius;
                    if (inRing)
                    {
                        lock (live.Checkpoint) live.Outside.Remove(name);
                        await ClearRingTimer(peer);
                        continue;
                    }
                    double since;
                    bool enteredOutside;
                    bool timedOut = false;
                    lock (live.Checkpoint)
                    {
                        enteredOutside = !live.Outside.TryGetValue(name, out since);
                        if (enteredOutside) live.Outside[name] = since = now;
                        if (now - since >= OutsideRingSeconds && live.Party.Fail(name))
                        {
                            live.Outside.Remove(name);
                            timedOut = true;
                        }
                    }
                    if (timedOut)
                    {
                        await ClearRingTimer(peer);
                        changed = true;
                        Keep(p, live);
                        await TrialResult(p, name, won: false);
                    }
                    else if (!OutputEnded(peer) && (!views.TryGetValue(peer, out var rv)
                        || ((enteredOutside || !rv.RingTimerShown)
                            && System.Diagnostics.Stopwatch.GetTimestamp()
                                >= Volatile.Read(ref rv.RingTimerRetryAfterTick))))
                    {
                        uint rem = enteredOutside
                            ? (uint)OutsideRingSeconds
                            : (uint)Math.Clamp(Math.Ceiling(OutsideRingSeconds - (now - since)), 1, OutsideRingSeconds);
                        await ShowRingTimer(peer, live, rem);
                    }
                }
            }
            finally { live.TickChallengers.Clear(); }
            if (!live.CanContinue) { await EndFight(p, live); changed = true; }
            if (live.Run.Current == UltimatumRun.Stage.Fighting)
            {
                double seconds = live.LastTick < 0 ? 0 : Math.Max(0, now - live.LastTick);
                live.LastTick = now;
                int activeBefore = live.Party.ActiveCount;
                EscalateMonsters(p, live, now);
                await TickTrialmaster(p, live.Fight, now);
                if (p.Paused)
                {
                    if (!live.CanContinue) { await EndFight(p, live); changed = true; }
                    Keep(p, live);
                    if (changed) await Publish(p, live);
                    return;
                }
                bool objectiveProgressed;
                lock (live.Checkpoint)
                {
                    var before = live.Run.Objective?.State;
                    live.Run.Objective?.Advance(seconds, Challengers(p, live).Select(peer => peer.Walk.Position(now)));
                    var after = live.Run.Objective?.State;
                    objectiveProgressed = before is not null && after is not null && !ReferenceEquals(before, after);
                }
                // Mark timed progress dirty without writing per frame; the progress block below flushes it once per
                // interval, and retirement flushes the latest elapsed/capture progress.
                if (objectiveProgressed) Keep(p, live, defer: true);
                if (live.Run.Objective?.State.Kind == UltimatumObjective.Kind.Defense) await Defend(p, live, now);
                await TickHazards(p, live, now);
                if (live.Party.ActiveCount != activeBefore) changed = true;
                if (!live.CanContinue) { await EndFight(p, live); changed = true; }
                else if (live.Run.Objective?.Destroyed == true) { await EndFight(p, live, objectiveLost: true); changed = true; }
                else if (live.Run.Ready && !live.FinalLootPending) { await Finish(p, live); changed = true; }
                else if (live.Run.Objective?.Replenishes == true && now >= live.NextRefill)
                {
                    live.NextRefill = now + 2;
                    if (live.Run.Living.Count <= WavePopulation(p) / 2) await BuildWave(p, live, replenish: true);
                }
                // Routine progress writes/broadcasts stay on the quarter-second cadence; a retiring module still
                // flushes the newest deferred state through Flush(retire:true).
                if (!changed && now >= live.NextProgress)
                {
                    live.NextProgress = now + .25;
                    if (live.Dirty) Keep(p, live);
                    await PublishProgress(p, live);
                }
            }
            if (changed) { Keep(p, live); await Publish(p, live); }
        }
        finally { live.Gate.Release(); }
    }

    // Bounded fallback for a final kill whose kill/loot callback is skipped (minion/totem/trap/mine/unowned kills emit
    // GameEvents.Kill without MonsterKilled, and an unowned death may not roll loot through TrialDrops at all).
    const double FinalLootGraceSeconds = 2.0;

    static void ClearFinalLoot(Live live)
    {
        live.FinalLootMonster = 0;
        live.FinalLootPending = false;
        live.FinalLootAwaitingKill = false;
        live.FinalLootKiller = null;
        live.FinalLootKillerName = null;
        live.FinalLootProducer = null;
        live.FinalLootProducerName = null;
        live.FinalLootDeadline = 0;
        live.FinalLootRestored = false;
    }

    static void SetFinalLootKiller(Live live, Player? killer)
    {
        live.FinalLootKiller = killer;
        live.FinalLootKillerName = killer is null ? null : CharacterName(killer);
    }

    static void SetFinalLootProducer(Live live, Player? producer)
    {
        if (producer is not null) live.FinalLootProducer = producer;
        if (live.FinalLootProducer is { } known) live.FinalLootProducerName = CharacterName(known);
    }

    static Player? ResolveFinalLootKiller(Live live, Player p)
    {
        if (live.FinalLootKiller is { } known) return known;
        if (live.FinalLootKillerName is not { Length: > 0 } name) return null;
        var killer = (live.Home ?? p.Instance)?.PlayersSnapshot.FirstOrDefault(peer => CharacterName(peer) == name)
            ?? p.Instance?.PlayersSnapshot.FirstOrDefault(peer => CharacterName(peer) == name);
        if (killer is not null) live.FinalLootKiller = killer;
        return killer;
    }

    static Player? ResolveFinalLootProducer(Live live, Player p)
    {
        if (live.FinalLootProducer is { } known) return known;
        if (live.FinalLootProducerName is not { Length: > 0 } name) return null;
        var producer = (live.Home ?? p.Instance)?.PlayersSnapshot.FirstOrDefault(peer => CharacterName(peer) == name)
            ?? p.Instance?.PlayersSnapshot.FirstOrDefault(peer => CharacterName(peer) == name);
        if (producer is not null) live.FinalLootProducer = producer;
        return producer;
    }

    // Caller holds Checkpoint. A settled pending roll with no captured drop stays eligible for one late altar payout.
    static void CancelFinalLoot(Live live, bool trackLate)
    {
        if (trackLate && live.FinalLootPending && live.FinalLootMonster is uint id && id != 0)
        {
            lock (live.HeldLoot)
                if (!live.DropCaptured.Contains(id)) live.LateFinalLoot.Add(id);
        }
        ClearFinalLoot(live);
    }

    static bool FinalDropCaptured(Live live, uint monsterId)
    {
        lock (live.Checkpoint)
            lock (live.HeldLoot) return live.DropCaptured.Contains(monsterId);
    }

    static Player? KillCreditedOf(Live live, uint monsterId)
    {
        lock (live.Checkpoint)
            lock (live.HeldLoot) return live.KillCredited.GetValueOrDefault(monsterId);
    }

    static Player? KillProducerOf(Live live, uint monsterId)
    {
        lock (live.Checkpoint)
            lock (live.HeldLoot) return live.KillProducers.GetValueOrDefault(monsterId);
    }

    // GameEvents.Kill runs for indirect kills too (minion/totem/trap/mine), before their queued loot roll. Recording
    // the credited player lets a tick-first final corpse name its killer so only that player's departure cancels it.
    void CreditKill(KillContext kill)
    {
        uint id = kill.Monster.ObjectId;
        // Once the corpse scan has stopped after the trial, nothing reads the credit (the scan stops only in the final
        // stages: Complete, Failed and Claimed).
        // Members.IsEmpty comes last: on an empty dictionary it takes every lock (an altar nobody has started).
        if (Of(kill.Player) is not { } live
            || double.IsPositiveInfinity(Volatile.Read(ref live.NextCorpseScan))
            || !live.Members.ContainsKey(id)
            && (!kill.Monster.OriginallyHostile || kill.Monster.SummonerId is null && kill.Monster.SpawnedBy is null
                || live.Members.IsEmpty))
            return;
        lock (live.Checkpoint)
        {
            // A monster that came from the trial is credited too, so its corpse is removed once its death settles.
            int related = live.Related.Count;
            if (!FromTrialLocked(live, kill.Player.Area, id, RelatedDepthLimit, kill.Monster)) return;
            live.SinkCredited.Add(id);
            // Any trial death, even one whose body is gone before the next scan sees it, holds the scan's stop back.
            live.LastDeathSeen = Math.Max(live.LastDeathSeen, AreaTime(kill.Player));
            if (live.Related.Count != related) Keep(kill.Player, live, defer: true);
            // Loot reads the credit of members only.
            if (!live.Members.ContainsKey(id)) return;
            lock (live.HeldLoot)
            {
                live.KillCredited[id] = kill.Player;
                live.KillProducers[id] = kill.Producer ?? kill.Player;
            }
            // The area tick may have counted a corpse before its Kill credit arrived (indirect/deferred paths): name
            // the killer now so only that player's departure cancels the pending final roll.
            if (live.FinalLootPending && live.FinalLootMonster == id)
            {
                if (live.FinalLootKiller is null) SetFinalLootKiller(live, kill.Player);
                SetFinalLootProducer(live, kill.Producer ?? kill.Player);
                live.FinalLootAwaitingKill = false;
                live.FinalLootDeadline = AreaTime(kill.Player) + FinalLootGraceSeconds;
            }
        }
    }

    static bool ExpectLootRoll(Player p, uint id)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0") return false;
        var body = BodyOf(p.Area, id);
        if (body is null) return false;
        if (global::Game.MonsterGivesNoItems(body)) return false;
        if (global::Game.MapModsOf(p)?.Get(Stat.MapMonsterNoDrops) > 0) return false;
        return GameEvents.AllowsLoot(p);
    }

    async Task Killed(MonsterKill kill)
    {
        if (Of(kill.Player) is not { } live) return;
        await live.Gate.WaitAsync();
        try
        {
            uint id = kill.Monster.ObjectId;
            bool pendingAwaiting, expectRoll, finished, enteredFinal;
            lock (live.Checkpoint)
            {
                if (live.Run.Current != UltimatumRun.Stage.Fighting) return;
                pendingAwaiting = live.FinalLootPending && live.FinalLootAwaitingKill && live.FinalLootMonster == id;
                expectRoll = pendingAwaiting && ExpectLootRoll(kill.Player, id) && !FinalDropCaptured(live, id);
                if (pendingAwaiting && expectRoll)
                {
                    live.FinalLootAwaitingKill = false;
                    SetFinalLootKiller(live, kill.Player);
                    SetFinalLootProducer(live, kill.Producer ?? kill.Player);
                    live.FinalLootDeadline = AreaTime(kill.Player) + FinalLootGraceSeconds;
                }
                else if (pendingAwaiting)
                {
                    CancelFinalLoot(live, trackLate: false);
                }
                finished = false; enteredFinal = false;
                if (!pendingAwaiting)
                {
                    if (!live.Run.Living.Contains(id)) return;
                    finished = live.Run.Killed(id);
                    if (finished && ExpectLootRoll(kill.Player, id) && !FinalDropCaptured(live, id))
                    {
                        // The kill notification runs before DropLoot (Combat) or the queued projectile loot commit.
                        // Keep the round in Fighting until TrialDrops has accepted that final monster's drops.
                        live.FinalLootMonster = id;
                        live.FinalLootPending = true;
                        live.FinalLootAwaitingKill = false;
                        SetFinalLootKiller(live, kill.Player);
                        SetFinalLootProducer(live, kill.Producer ?? kill.Player);
                        live.FinalLootDeadline = AreaTime(kill.Player) + FinalLootGraceSeconds;
                        enteredFinal = true;
                    }
                    else if (finished) ClearFinalLoot(live);
                }
            }
            if (pendingAwaiting)
            {
                if (expectRoll)
                {
                    Keep(kill.Player, live, defer: true);
                    return;
                }
                await Finish(kill.Player, live);
                Keep(kill.Player, live);
                await Publish(kill.Player, live);
                return;
            }
            if (!finished)
            {
                Keep(kill.Player, live, defer: true);
                await RaiseGraveyard(kill, live);
                return;
            }
            if (enteredFinal)
            {
                Keep(kill.Player, live, defer: true);
                return;
            }
            await Finish(kill.Player, live);
            Keep(kill.Player, live);
            await Publish(kill.Player, live);
        }
        finally { live.Gate.Release(); }
    }

    async Task Finish(Player p, Live live)
    {
        if (!live.Run.Ready || live.FinalLootPending) return;
        bool defeatedTrialmaster = live.Run.BossRound;
        await ForfeitMissing(p, live);
        if (!live.CanContinue)
        {
            await EndFight(p, live);
            return;
        }
        await RemoveFighters(p, live);
        // The last kill can beat the next area tick, or the final contact can land during cleanup.
        if (await FailRuined(p, live) && !live.CanContinue)
        {
            await EndFight(p, live, fightersRemoved: true);
            return;
        }
        var challengers = Challengers(p, live).ToArray();
        string[]? winners = null;
        bool completedAll;
        lock (live.Checkpoint)
        {
            if (!live.Run.Finish(live.Preview, live.Encounter, OfferRules(p))) return;
            live.Outside.Clear();
            while (live.PendingRingTimerClears.TryDequeue(out _)) { }
            if (live.Inscription is null)
                live.Party.Bank(name => new Random(RewardSeed(live.Run.Seed, name, live.Run.Completed)).Next(100)
                    < Math.Clamp(S(p, "map_ultimatum_reward_duplicated_chance_%"), 0, 100));
            lock (live.HeldLoot)
            {
                if (live.HeldLoot.Count > 0)
                {
                    live.PendingPayout.AddRange(live.HeldLoot);
                    live.HeldLoot.Clear();
                }
            }
            completedAll = live.Run.Current == UltimatumRun.Stage.Complete;
            if (completedAll) winners = live.Party.Active.Select(member => member.Name).ToArray();
        }
        if (!completedAll)
        {
            BeginDecision(live);
            foreach (var peer in challengers)
            {
                int nextRound;
                lock (live.Checkpoint) nextRound = live.Run.Completed + 1;
                var rng = new Random(RewardSeed(live.Run.Seed, CharacterName(peer), nextRound));
                if (Reward(peer, live.Level, nextRound, rng, Owner(peer, live)) is { } next)
                    live.Party.Preview(CharacterName(peer), CharacterSaves.ToSaved(next));
            }
        }
        // Persist victory, banked rewards and the pending held-loot payout before any output or ground placement.
        Keep(p, live);
        await ReleaseHeldLoot(p, live);
        foreach (var peer in Clients(p))
        {
            var cleared = InvalidateRingTimer(peer, willSendHide: true);
            try
            {
                Func<bool> still = cleared is { } c
                    ? () => !stopped && RingTimerEpochMatches(c.View, c.Epoch)
                        && (c.Token is null || IsCurrentRingTimerToken(c.Instance, c.Key!, c.Token))
                    : () => !stopped;
                await SendHideRingTimer(peer, "0x0163 mission timer Ultimatum: hidden at wave end", still);
            }
            finally { if (cleared is { } c) EndRingTimerHide(c.View, c.Instance, c.Key, c.Token); }
        }
        if (winners is not null)
        {
            bool shatterStarted = ScheduleAltarShatter(p, live);
            await Task.WhenAll(
                Task.WhenAll(challengers.Select(peer => PayRewards(peer, live, victoryShatter: shatterStarted))),
                Task.WhenAll(winners.Select(name => TrialResult(p, name, won: true))));
        }
        if (defeatedTrialmaster)
        {
            var eligible = p.Frames.Players()
                .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, p.Instance))
                .Concat(challengers)
                .Prepend(p)
                .Distinct()
                .ToArray();
            if (Descendancies.Find("Trialmaster") is { } chaos)
                RecordBloodlineDefeat(p, chaos.Index, eligible);
            foreach (var peer in eligible)
                await SetQuestFlags(peer, ["TrialmasterDefeatedInCombat"]);
        }
        await Pause(p, live);
        await ShowAllObjectives(p, live);
    }

    async Task RemoveFighters(Player p, Live live)
    {
        // The trial's instance and area, read before any await: the player can leave while removals are sent.
        var instance = p.Instance;
        var area = p.Area;
        foreach (var peer in Clients(p)) SetTrialEnemyAuraProjection(peer, 0);
        ClearMonsterEffects(p, live);
        ClearTotemEffects(p, live);
        ClearDaemonEffects(p);
        await ClearTrialmaster(p, live.Fight);
        List<BladeGround> bloods;
        lock (live.Checkpoint) bloods = [.. live.BladeBlood];
        foreach (var blood in bloods) await RemoveShared(blood.Art, "Ultimatum blood ground ended", destroy: true);
        lock (live.Checkpoint) { live.BladeBlood.Clear(); live.DaemonCasts.Clear(); }
        var removed = new List<uint>();
        var checkedIds = new HashSet<uint>();
        // A living fighter can summon while an earlier one's disintegration is sent, so the monsters that came from the
        // trial are looked up again until a pass finds none new (bounded: each pass needs a new spawn mid-await).
        try
        {
            for (int pass = 0; pass < RemoveFightersPassLimit; pass++)
            {
                uint[] members;
                lock (live.Checkpoint)
                {
                    NoteRelatedLocked(live, area, all: true);
                    members = [.. live.Members.Keys.Concat(live.Related).Where(checkedIds.Add)];
                }
                if (members.Length == 0) break;
                foreach (uint id in members)
                {
                    var body = BodyOf(area, id);
                    // A linked monster temporarily on the players' side is skipped (the corpse scan removes it once
                    // hostile again or past its ally time).
                    if (body is null || !body.Hostile && !live.Members.ContainsKey(id)) continue;
                    if (await DisintegrateLiving(p, instance, area, id, body)) removed.Add(id);
                }
            }
        }
        catch
        {
            // Whatever left the area still leaves the clients when a step above throws.
            if (removed.Count > 0) RemoveSharedIdsDeferred(area, removed, p, "Ultimatum ended");
            throw;
        }
        HashSet<uint> daemonIds;
        lock (live.Checkpoint)
        {
            daemonIds = [.. live.Hazards.Select(h => h.Id), .. live.Totems.Select(t => t.Id), .. live.Daemons.Select(d => d.Id)];
            live.Contacts.Clear();
            live.Hazards.Clear();
            live.Totems.Clear(); live.TotemEffects.Clear();
            live.Daemons.Clear(); live.DaemonNext.Clear();
            live.Raised.Clear(); live.Births.Clear();
        }
        // Hazards, totems and daemons are destroyed as before; the rest go as corpse removals are sent.
        foreach (uint id in removed.Where(daemonIds.Contains))
            await RemoveShared(id, "Ultimatum ended", destroy: true);
        await RemoveDisintegrated(p, instance, area, [.. removed.Where(id => !daemonIds.Contains(id))], "fighter",
            "Ultimatum ended");
        if (removed.Count > 0 && LiveAreaPlayer(p, instance) is { } remainingViewer
            && ReferenceEquals(remainingViewer.Area, area))
        {
            try { await SendRemainingMonsters(remainingViewer); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
        }

        async Task RemoveShared(uint id, string label, bool destroy = false)
        {
            if (destroy && Program.ViewOf.Value is null && area.Driven)
            {
                byte[] destroyBytes = InstanceProtocol.DestroyObject(id, InstanceProtocol.WorldOrderKey(id), 0x2000);
                byte[] removeBytes = InstanceProtocol.RemoveObject(id, InstanceProtocol.WorldOrderEnd, 0);
                void EmitDestroy(GameArea world)
                {
                    if (world.Objects.IsTracked(id))
                        world.Delta.Add(id, destroyBytes);
                    world.Delta.RemoveSharedObject(id, removeBytes, label);
                }
                if (area.Owned) EmitDestroy(area);
                else area.Defer(EmitDestroy);
                return;
            }
            if (!await TryRemoveSharedZone(p, instance, id, label))
                RemoveSharedIdsDeferred(area, [id], p);
        }
    }

    async Task EndFight(Player p, Live live, bool objectiveLost = false, bool fightersRemoved = false)
    {
        // Disconnect can reject output; the forfeiture is authoritative before any cleanup packet is awaited.
        live.BossTransferPlayer = null;
        UltimatumParty.Member[] active;
        lock (live.Checkpoint)
        {
            live.Outside.Clear();
            CancelFinalLoot(live, trackLate: true);
            lock (live.HeldLoot)
            {
                live.HeldLoot.Clear();
                live.PendingPayout.Clear();
            }
            live.Run.Fail();
            active = live.Party.Active.ToArray();
            foreach (var member in active) live.Party.Fail(member.Name);
        }
        while (live.PendingRingTimerClears.TryDequeue(out _)) { }
        Keep(p, live);
        if (objectiveLost)
            await Task.WhenAll(active.Select(member => TrialResult(p, member.Name, won: false)));
        await Pause(p, live);
        if (!fightersRemoved) await RemoveFighters(p, live);
        foreach (var peer in Clients(p))
        {
            if (!views.TryGetValue(peer, out var view)) continue;
            try { await SendTerminalCleanup(peer, view); }
            catch (OutputWriteFailedException) { }
        }
        await ShowAllObjectives(p, live);
    }

    async Task Fail(Player p, bool deferIfBusy = false)
    {
        if (Of(p) is not { } live || !Active(p, live)) return;
        if (deferIfBusy && !await live.Gate.WaitAsync(0))
        {
            // A hazard can report death while the trial tick owns Gate. Its area frame commits the forfeiture;
            // the tick then cleans up without clearing a hazard collection during its own enumeration.
            bool failed;
            lock (live.Checkpoint)
                failed = live.Run.Current is UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting
                    && live.Party.Fail(CharacterName(p));
            if (failed)
            {
                ClearPlayerEffects(p);
                live.PendingRingTimerClears.Enqueue(CharacterName(p));
                Keep(p, live);
                _ = TrialResult(p, CharacterName(p), won: false);
            }
            return;
        }
        if (!deferIfBusy) await live.Gate.WaitAsync();
        try
        {
            string name = CharacterName(p);
            lock (live.Checkpoint)
            {
                if (live.Run.Current is not (UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting)
                    || !live.Party.Fail(name)) return;
            }
            lock (live.Checkpoint) live.Outside.Remove(name);
            await ClearRingTimer(p);
            Keep(p, live);
            if (live.Run.Current == UltimatumRun.Stage.Fighting || live.Run.Completed > 0)
                await TrialResult(p, name, won: false);
            if (!live.CanContinue) await EndFight(p, live);
            // A surviving challenger resolves the remaining votes on the next
            // decision tick, outside the departing connection's cleanup.
            await Publish(p, live);
        }
        finally { live.Gate.Release(); }
    }

    static int RewardSeed(int seed, string name, int round)
    {
        uint hash = unchecked((uint)(seed ^ round * 3571));
        foreach (char c in name) hash = unchecked((hash ^ c) * 16777619);
        return unchecked((int)hash);
    }

    static Item? Reward(Player p, byte level, int round, Random rng, bool mapOwner = true) => RollReward(p, level, round, rng, mapOwner);

    // The three bytes before the boss flag are party size (0x140694860), zero-based round and limit
    // (0x14068d2b0, UltimatumWindowRound). The round label adds one even during the last decision.
    static byte[] Choices(Live live, uint stage)
    {
        // A spectator must not inherit an active player's countdown or modifiers.
        if (stage == ClosedStage)
            return InstanceUltimatum.Choices(stage, 0, 0, 0, (byte)live.Run.Limit, false, byte.MaxValue, [], []);
        byte players = (byte)live.Party.ActiveCount;
        bool choosing = live.Run.Current == UltimatumRun.Stage.Choosing;
        // ClientUltimatum clears 0x16f's timer (+0x1fc) on combat entry. It is a vote deadline.
        float remaining = choosing && players > 1 ? (float)live.Decision.Remaining : 0;
        return InstanceUltimatum.Choices(stage, remaining, players,
            (byte)Math.Min(live.Run.Completed, live.Run.Limit - 1), (byte)live.Run.Limit,
            live.Run.BossRound, stage == DecisionStage && live.Run.Offered.Count == 1 ? (byte)0 : byte.MaxValue,
            UltimatumTables.WireRows(live.Run.Active),
            stage == DecisionStage ? UltimatumTables.WireRows(live.Run.Offered) : []);
    }

    // 0x140693cf0 and 0x140695140 resolve the two 0x16d fields through inventory manager 1.
    // Keep both inventories alive and send 0x00bf item diffs on each round; only a reload fallback removes them.
    // Duplicated rewards can store up to 2 * limit items (six 2x4 slots per row of height 4).
    static byte BankHeight(int limit, int itemCount = 0) =>
        (byte)Math.Clamp(((Math.Max(2 * Math.Max(1, limit), itemCount) + 5) / 6) * 4, 4, 248);

    async Task SendTerminalCleanup(Player p, View view)
    {
        var channel = PlayerOf(p);
        try
        {
            if (view.RuleMode3EntrySent || view.RuneArrows.Length > 0)
                await ClearRuneArrows(p, view);
            if (view.RuleMode3EntrySent && !view.RuleMode3ExitSent)
            {
                await SendChecked(p, () => channel.Send(InstanceUltimatum.RuleMode3(0),
                    "0x02c9 UltimatumRules mode 3 (end)"));
                view.RuleMode3ExitSent = true;
            }
            if (view.RuleRewardInventory != uint.MaxValue)
            {
                await SendChecked(p, () => channel.Send(InstanceUltimatum.RewardInventory(uint.MaxValue),
                    "0x02c9 UltimatumRules reward inventory cleared"));
                view.RuleRewardInventory = uint.MaxValue;
            }
        }
        finally
        {
            bool timerShown;
            int clearEpoch;
            InstanceState instance;
            string? clearToken = null;
            string? hideToken = null;
            lock (view.RingTimerGate)
            {
                instance = p.Instance;
                timerShown = view.RingTimerShown;
                clearEpoch = ++view.RingTimerEpoch;
                view.RingTimerShown = false;
                Volatile.Write(ref view.RingTimerRetryAfterTick, 0);
                if (timerShown)
                {
                    view.RingTimerHidePending++;
                    hideToken = view.RingTimerToken;
                }
                if (view.RingTimerShowPending == 0
                    && view.RingTimerHidePending == 0
                    && !view.RingTimerUnloadQueued
                    && view.RingTimerToken is { } token)
                {
                    clearToken = token;
                    view.RingTimerToken = null;
                }
            }
            if (clearToken is not null) RemoveRingTimerToken(instance, RingTimerKey(p), clearToken);
            if (timerShown)
            {
                string? hideKey = hideToken is not null ? RingTimerKey(p) : null;
                try
                {
                    await SendHideRingTimer(p, "0x0163 mission timer Ultimatum: hidden (end)",
                        () => !stopped && RingTimerEpochMatches(view, clearEpoch)
                            && (hideToken is null || IsCurrentRingTimerToken(instance, hideKey!, hideToken)));
                }
                finally { EndRingTimerHide(view, instance, hideKey, hideToken); }
            }
        }
    }

    static async Task PresentRewards(Player p, View view, Live live, UltimatumParty.Member? member)
    {
        bool waiting = live.Run.Current == UltimatumRun.Stage.Waiting;
        int round = member is null && !waiting ? -2 : live.Run.Completed;
        if (view.RewardRound == round) return;
        var channel = PlayerOf(p);
        if (!view.RewardsInitialized)
        {
            if (p.Instance.ContentState.TryGetValue(PreviewKey(p), out var previous))
            {
                await SendChecked(p, () => channel.Send(InstanceUltimatum.Progress(uint.MaxValue, uint.MaxValue)));
                if (previous != "bank")
                {
                    await SendChecked(p, () => channel.Send(
                        InstanceInventories.RemoveInventory(PreviewInventory, manager: 1)));
                    if (previous == "both") p.Instance.ContentState[PreviewKey(p)] = "bank";
                }
                if (previous is "both" or "bank")
                    await SendChecked(p, () => channel.Send(
                        InstanceInventories.RemoveInventory(BankInventory, manager: 1)));
                p.Instance.ContentState.TryRemove(PreviewKey(p), out _);
            }
            view.RewardsInitialized = true;
        }
        bool preview = waiting || member is not null && live.Run.Current != UltimatumRun.Stage.Complete;
        bool bank = member?.Rewards.Length > 0;
        var catalog = ItemsFor(p);

        if (preview)
        {
            var item = new InventoryItem(view.NextPreviewItemId, 0, 0,
                CharacterSaves.FromSaved(member?.Preview ?? live.Preview, catalog));
            if (!view.PreviewInventoryCreated)
            {
                await SendChecked(p, () => channel.Send(InstanceInventories.AddInventory(
                    PreviewInventory, new(66, 44, 2, 4), manager: 1, items: [item]),
                    "0x00c0 Ultimatum preview inventory (manager 1)"));
                view.PreviewInventoryCreated = true;
                view.PreviewItems = [item];
                view.NextPreviewItemId += 2;
                view.PreviewRevision = 2;
            }
            else
            {
                uint[] removed = [.. view.PreviewItems.Select(i => i.Id)];
                uint nextRev = view.PreviewRevision + (uint)(removed.Length + 1);
                await SendChecked(p, () => channel.Send(
                    InstanceItems.InventoryChange(PreviewInventory, nextRev, removed, [item], manager: 1),
                    $"0x00bf Ultimatum preview revision {nextRev}"));
                view.PreviewItems = [item];
                view.NextPreviewItemId += 2;
                view.PreviewRevision = nextRev;
            }
        }
        else if (view.PreviewInventoryCreated && view.PreviewItems.Length > 0)
        {
            uint[] removed = [.. view.PreviewItems.Select(i => i.Id)];
            uint nextRev = view.PreviewRevision + (uint)removed.Length;
            await SendChecked(p, () => channel.Send(
                InstanceItems.InventoryChange(PreviewInventory, nextRev, removed, [], manager: 1),
                $"0x00bf Ultimatum preview cleared revision {nextRev}"));
            view.PreviewItems = [];
            view.PreviewRevision = nextRev;
        }

        InventoryItem[] allDesiredBank = bank
            ? [.. member!.Rewards.Select((reward, index) => new InventoryItem((uint)index + 2,
                (byte)(index % 6 * 2), (byte)(index / 6 * 4), CharacterSaves.FromSaved(reward, catalog)))]
            : [];
        if (!view.BankInventoryCreated && allDesiredBank.Length > 0)
        {
            byte height = BankHeight(live.Run.Limit, allDesiredBank.Length);
            await SendChecked(p, () => channel.Send(
                InstanceInventories.AddInventory(BankInventory, new(0, 1, 12, height), manager: 1),
                "0x00c0 Ultimatum reward bank inventory (manager 1)"));
            view.BankInventoryCreated = true;
            view.BankHeight = height;
            view.BankRevision = 1;
        }
        if (view.BankInventoryCreated)
        {
            // Validate every cell fits within the created 12 x BankHeight grid before sending a 0x00bf diff.
            InventoryItem[] desiredBank = [.. allDesiredBank.Where(i => i.X + 2 <= 12 && i.Y + 4 <= view.BankHeight)];
            var existingIds = view.BankItems.Select(i => i.Id).ToHashSet();
            var desiredIds = desiredBank.Select(i => i.Id).ToHashSet();
            uint[] removed = [.. view.BankItems.Where(i => !desiredIds.Contains(i.Id)).Select(i => i.Id)];
            InventoryItem[] added = [.. desiredBank.Where(i => !existingIds.Contains(i.Id))];
            if (removed.Length > 0 || added.Length > 0)
            {
                uint nextRev = view.BankRevision + (uint)(removed.Length + added.Length);
                await SendChecked(p, () => channel.Send(
                    InstanceItems.InventoryChange(BankInventory, nextRev, removed, added, manager: 1),
                    $"0x00bf Ultimatum reward bank revision {nextRev}"));
                view.BankItems = desiredBank;
                view.BankRevision = nextRev;
            }
            else view.BankItems = desiredBank;
        }

        if (view.PreviewInventoryCreated || view.BankInventoryCreated)
            p.Instance.ContentState[PreviewKey(p)] = view.BankInventoryCreated
                ? view.PreviewInventoryCreated ? "both" : "bank" : "next";
        else p.Instance.ContentState.TryRemove(PreviewKey(p), out _);
        uint previewId = preview && view.PreviewInventoryCreated ? PreviewInventory : uint.MaxValue;
        uint bankId = bank && view.BankInventoryCreated ? BankInventory : uint.MaxValue;
        await SendChecked(p, () => channel.Send(InstanceUltimatum.Progress(previewId, bankId),
            $"0x016d Ultimatum reward inventories ({live.Run.Current}, round {live.Run.Completed})"));
        if (previewId != uint.MaxValue || view.RuleRewardInventory != uint.MaxValue)
        {
            string label = previewId == uint.MaxValue ? "cleared" : $"0x{previewId:x}";
            await SendChecked(p, () => channel.Send(InstanceUltimatum.RewardInventory(previewId),
                $"0x02c9 UltimatumRules reward inventory ({label})"));
            view.RuleRewardInventory = previewId;
        }
        view.RewardRound = round;
    }

    async Task Present(Player p, Live live, bool reopen = false)
    {
        if (live.Run.Current == UltimatumRun.Stage.Complete && Active(p, live)) await PayRewards(p, live);
        await PlayerEffects(p, live);
        // The arena has no decision panel or preview inventories. Loot is settled by PayRewards above.
        if (p.Layout.Id == BossArena) return;
        var channel = PlayerOf(p);
        var view = views.GetValue(p, _ => new());
        var member = live.Party.Find(CharacterName(p));
        bool active = member?.Status == UltimatumParty.Status.Active;
        if (active) view.WasActiveParticipant = true;
        bool terminal = live.Run.Current is UltimatumRun.Stage.Claimed or UltimatumRun.Stage.Failed;
        bool personalExit = !active && (view.WasActiveParticipant
            || member is { Status: UltimatumParty.Status.Withdrawn or UltimatumParty.Status.Failed });
        if (!terminal && !personalExit)
            await EnsureRuleMode3Entry(p, view);
        await ShowObjectives(p, live);
        await SendChecked(p, () => channel.Send(
            InstanceUltimatum.Encounter(live.Run.BossRound ? UltimatumTables.BossEncounter : live.Encounter)));
        if (live.Inscription is null) await PresentRewards(p, view, live, active ? member : null);
        if (terminal || personalExit)
            await SendTerminalCleanup(p, view);
        uint npc;
        lock (p.Npcs) npc = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
        if (active && live.Altar != 0)
            await SendChecked(p, () => channel.Send(InstanceRulesets.Event("altar_wake", live.Altar)));
        else if (active && npc != 0)
            await SendChecked(p, () => channel.Send(InstanceRulesets.Event("altar_wake", npc)));
        uint stage = live.Run.Current switch
        {
            UltimatumRun.Stage.Choosing => DecisionStage,
            UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting => CombatStage,
            _ => ClosedStage,
        };
        // A non-0xff selection locks all later choices in this client (0x14175fb50, +0x1f0).
        // Echo voluntary selections only through the vote list.
        await SendChecked(p, () => channel.Send(Choices(live, active ? stage : ClosedStage)));
        if (active && stage == DecisionStage)
            await SendChecked(p, () => channel.Send(InstanceUltimatum.Votes(
                [.. live.Party.Active.Where(m => m.Vote.HasValue)
                    .Select(m => ((uint)m.Vote!.Value, m.Confirmed ? (byte)1 : (byte)0))])));
        await Progress(p, live);
        // 0x142169dd0 kind 0x3a opens the panel via +0x5578 and 0x140d8b660. It selects the middle
        // offer, so vote and timer updates must only refresh the existing panel.
        if (active && stage == DecisionStage && (reopen || view.PanelRound != live.Run.Completed))
        {
            await SendChecked(p, () => channel.Send(InstanceWaypoints.OpenUi(0x3a)));
            view.PanelRound = live.Run.Completed;
        }
    }

    async Task Publish(Player p, Live live)
    {
        // A socket can go away after the final wave is banked. Continue delivering the other
        // challengers' private drops. The departed player's bank or ground items survive re-entry.
        foreach (var peer in Clients(p))
        {
            try { await Present(peer, live); }
            catch (OutputWriteFailedException) { }
        }
    }

    void Describe(Player p, JsonObject state)
    {
        if (Of(p) is not { } live) return;
        Kept saved;
        lock (live.Checkpoint) saved = live.Dirty ? BuildSnapshot(live) : live.Snapshot;
        state["ultimatum"] = JsonSerializer.SerializeToNode(new
        {
            owner = saved.Owner, x = saved.X, y = saved.Y, stage = saved.Run.Stage.ToString(),
            completed = saved.Run.Completed, limit = saved.Run.Limit, boss = saved.Run.Boss,
            living = saved.Run.Living, active = saved.Run.Active, offered = saved.Run.Offered,
            rewards = saved.Party?.FirstOrDefault(m => m.Name == CharacterName(p))?.Rewards.Length ?? saved.Run.Rewards.Length,
            party = saved.Party, hazards = saved.Hazards, paused = !p.Instance.World.Clock.IsRunning, npc = views.TryGetValue(p, out var view) ? view.Npc : 0,
            encounter = saved.Encounter, objective = saved.Run.Objective, altar = saved.Altar, runes = saved.Runes,
            choiceSeconds = saved.ChoiceSeconds, effectsAt = saved.EffectsAt,
            totems = saved.Totems, totemEffects = saved.TotemEffects,
            daemons = saved.Daemons, daemonNext = saved.DaemonNext,
            daemonCasts = saved.DaemonCasts, bladeBlood = saved.BladeBlood,
            bossState = saved.Boss,
        });
    }
}

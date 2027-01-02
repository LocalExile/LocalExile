using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static GameServer.Modules.Betrayal.BetrayalTables;
using Departure = GameServer.Modules.Betrayal.BetrayalRun.Departure;
using Choice = GameServer.Modules.Betrayal.BetrayalBoard.Choice;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Jun's Betrayal mission in an area instance: Jun and the mission stand from the area's population (the Transportation's
/// carts and guards, or the Intervention's ruleset), the member comes out when a character is close, kneels at the floor of
/// its life by a MakeChoice, and once the choice is made leaves with Jun and the carts. The mission belongs to the instance
/// (<see cref="BetrayalRun"/>): every player in it sees and drives the same one, and it ends with the instance, not with a
/// player leaving.
/// </summary>
public sealed partial class BetrayalEncounter
{
    /// <summary>The mission starts when a living character is this close to its spot, in cells [ESTIMATE: the official capture
    /// shows the start but not where the character stood when it came].</summary>
    public const int StartDistance = 55;

    /// <summary>Field Jun is created asleep (spots can exceed the 171-cell wake zone) and woken once a viewer is within
    /// this range.</summary>
    const int FieldJunWakeDistance = 140;

    /// <summary>The member does not die: a hit that would kill it stops at this much of its life and it kneels instead.</summary>
    public const int KneelLifePercent = 1;

    /// <summary>How close a character walks to the MakeChoice to use it (its Positioned object_size).</summary>
    public const int ChoiceReach = 3;
    public const string StartedFlag = "BetrayalEncounterStarted";
    public const string ChoicesReadyFlag = "BetrayalChoicesReady";
    public const string FailedFlag = "BetrayalEncounterFailed";
    public const string CompleteFlag = "BetrayalEncounterComplete";
    /// <summary>LeagueQuestFlags 592: Jun's tutorial done. Town Jun's "Invite to Hideout" (NPCTalk 1891) and her later talk
    /// rows require it. Retail sets it through MasterNinjaCop's Investigation (NPCTalk 1916/1918,
    /// <c>DispatchRulesetEvent( jun_tutorial_complete)</c>), when the player learns how to use the board.</summary>
    public const int JunTutorialCompleteLeagueFlag = 592;
    public const int CampaignCompleteLeagueFlag = 588;

    /// <summary>The member's states at the kneel [capture 4/4]: defeated 1 (the client stops targeting it), post_emerge 3,
    /// walk_emerge_ended 1, stasis −1; a non-Transportation member is also put in shackles 1.</summary>
    static readonly (string Name, int Value)[] KneelStates =
        [("betrayal_target", 1), ("defeated", 1), ("post_emerge", 3), ("walk_emerge_ended", 1), ("stasis", -1)];

    // An admitted drop can outlive a failed send. Only resume unstarted stages.
    internal enum PendingGrant { None, Loot, Veils, Jun }

    const int WalkEmergeEffect = 8783;
    const ushort WalkEmergeSkill = 0x4f80;

    internal sealed class Live(BetrayalRun run)
    {
        public readonly BetrayalRun Run = run;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public StateMachineData? Kneel;
        public PendingGrant Pending;
        public GardenFight? GardenState;
        public Revival? Revive;
        public Reflectors? Beams;
        public Rage? Rage;
        public Arrival? Callout;
        public int[]? CartLegs;
        public Caravan[]? Caravans;
        public Healing? Fort;
        public bool CheckWalls;
        public Wave[] Waves = [];
        public double NextGuardCheck;
        public readonly SyndicateBanner Banners = new();
        public List<AmbushPoint>? Ambushes;
        public double NextAmbushCheck;
        public float[]? ResearchHp;
        public double ResearchLastTick;
        public double ResearchLastBroadcast;
        public uint InterventionTaserNetId;
        public uint[] ResearchPulseTotemIds = [];
        public bool Reinforcement;
        public Saved? Snapshot;
    }

    internal sealed record Saved(BetrayalRun.Snapshot Run, bool Reinforcement,
        [property: JsonConverter(typeof(SavedMonster.StateMachineSnapshotConverter))] StateMachineData? Kneel)
    {
        public PendingGrant Pending { get; init; }
        public bool FailurePending { get; init; }
        public Wave[]? Waves { get; init; }
        public Caravan[]? Caravans { get; init; }
        public Revival? Revive { get; init; }
        public Reflectors? Beams { get; init; }
        public Rage? Rage { get; init; }
        public Arrival? Callout { get; init; }
        public uint InterventionTaserNetId { get; init; }
        public uint[]? ResearchPulseTotemIds { get; init; }
    }
    const string SaveKey = "Betrayal.encounter.v1";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    Saved Snapshot(Live live) => new(live.Run.Save(), live.Reinforcement, live.Kneel)
    {
        Pending = live.Pending,
        FailurePending = live.Run.Failed && live.Run.Current != BetrayalRun.Stage.Done,
        Revive = live.Revive,
        Beams = live.Beams,
        Caravans = live.Caravans,
        Rage = live.Rage,
        Callout = live.Callout,
        InterventionTaserNetId = live.InterventionTaserNetId,
        ResearchPulseTotemIds = live.ResearchPulseTotemIds.Length == 0 ? null : [.. live.ResearchPulseTotemIds],
        Waves = live.Waves.Length == 0 ? null : [.. live.Waves]
    };

    void Persist(Player player, Live live)
    {
        live.Snapshot = Snapshot(live);
        if (!lives.TryGetValue(player.Instance, out var all)) return;
        lock (all) player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(all.Select(l => l.Snapshot).OfType<Saved>().ToArray(), Json);
    }

    readonly ConditionalWeakTable<InstanceState, List<Live>> lives = new();
    readonly ConditionalWeakTable<InstanceState, ConditionalWeakTable<Player, Dictionary<uint, int>>>
        wokenJunAttempts = new();
    const int MaxFieldJunWakeAttempts = 3;

    internal static bool IsDisconnected(Player player) =>
        player.Closed
        || player.LeavingArea
        || player.Connection.WorldOutput.Closed
        || player.Connection.Ended.Task.IsCompleted;

    internal static bool IsDisconnect(Exception ex, Player player) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || (ex is OperationCanceledException or InvalidOperationException
            && IsDisconnected(player));

    /// <summary>Drops the module's state (module unload); the instance's monsters stay as the area's own.</summary>
    public void Clear()
    {
        // A held debuff belongs to Game and would outlive this module. A restored
        // active rune reapplies both effects as appropriate on its next frame.
        foreach (var instance in lives.Select(pair => pair.Key))
            if (instance.ContentState.ContainsKey(GardenKey))
                _ = ClearGardenRitual(instance);
        lives.Clear();
        wokenJunAttempts.Clear();
    }

    Live[] AllOf(Player player)
    {
        if (player.Instance is not { } instance) return [];
        if (!lives.TryGetValue(instance, out var all))
        {
            if (!instance.ContentState.TryGetValue(SaveKey, out var text)) return [];
            all = lives.GetValue(instance, _ =>
            {
                var saved = JsonSerializer.Deserialize<Saved[]>(text, Json) ?? [];
                if (saved.Any(s => s.Run.Failed || s.FailurePending)) instance.ContentState.TryAdd(FailedKey, "1");
                // A retained failure can have reached Done before its removals were sent.
                return [.. saved.Select(s => new Live(BetrayalRun.Restore(s.FailurePending
                    ? s.Run with { Stage = BetrayalRun.Stage.Chosen, Failed = true } : s.Run))
                {
                    Reinforcement = s.Reinforcement, Kneel = s.Kneel, Pending = s.Pending, Revive = s.Revive, Beams = s.Beams,
                    Rage = s.Rage, Callout = s.Callout, InterventionTaserNetId = s.InterventionTaserNetId,
                    ResearchPulseTotemIds = s.ResearchPulseTotemIds ?? [],
                    Waves = s.Waves ?? [], Caravans = s.Caravans, Snapshot = s,
                    CheckWalls = s.Run.Plan is { Job: Job.Fortification, MastermindStage: 0 }
                })];
            });
            if (instance.ContentState.ContainsKey(FailedKey)) BetrayalReceipts.Fail(player);
        }
        Live[] snapshot;
        lock (all)
        {
            snapshot = all.ToArray();
            var used = new HashSet<uint>();
            foreach (var live in snapshot)
                if (live.Run.Member != 0 && live.Run.MemberBody is SpawnedMonster bound
                    && player.Area.Monsters.TryGetValue(live.Run.Member, out var current) && ReferenceEquals(bound, current))
                    used.Add(live.Run.Member);
            foreach (var live in snapshot)
                if (live.Run.Current != BetrayalRun.Stage.Done
                    // A previous save can predate binding the raid defender on create.
                    && (live.Run.Member != 0 || live.Snapshot?.Run is { Stage: BetrayalRun.Stage.Fight, Member: 0, Plan.Raid: not null })
                    && (live.Run.MemberBody is not SpawnedMonster bound
                    || !player.Area.Monsters.TryGetValue(live.Run.Member, out var current) || !ReferenceEquals(bound, current)))
                {
                    var run = live.Run;
                    var anchor = run.ChoiceCell ?? run.Plan.MemberCell;
                    var match = player.Area.Monsters
                        .Where(p => !used.Contains(p.Key) && !p.Value.Dead && p.Value.Variety?.Row == run.Plan.Member.Variety
                            && (run.Member != 0 || p.Value.LifePhases != null))
                        .OrderByDescending(p => p.Key == run.Member)
                        .ThenBy(p => Distance(p.Value.Walk.Position(AreaTime(player)), anchor))
                        .FirstOrDefault();
                    if (match.Value is not { } body) continue;
                    used.Add(match.Key);
                    run.Member = match.Key; run.MemberBody = body;
                    if (run.Plan.MastermindStage > 0) BindMastermind(player, run, body);
                    else body.LifePhases = new LifePhaseGate([KneelLifePercent]);
                    if (run.Current >= BetrayalRun.Stage.Defeated)
                    {
                        body.ScriptHeld = true; body.Aggro = false; body.BusyUntil = double.PositiveInfinity;
                        body.SetTemporaryAllyUntil(double.PositiveInfinity);
                        body.LifePhases!.Begin(body.Life, body.MaxLife);
                    }
                }
        }
        // Save the entire plan, but run only one division and its reinforcements at a time.
        // Pin an active division so concurrent fights never overlap; otherwise pick whichever
        // waiting division a living player is actually approaching or entering (e.g., Research lab).
        if (snapshot.Length > 1 && snapshot[0].Run.Plan is { Raid: null, MastermindStage: 0 })
        {
            Live? active = null;
            Job firstWaitingJob = Job.Unassigned;
            bool hasWaiting = false, multipleWaitingJobs = false;
            for (int i = 0; i < snapshot.Length; i++)
            {
                var stage = snapshot[i].Run.Current;
                if (stage is > BetrayalRun.Stage.Waiting and < BetrayalRun.Stage.Done)
                {
                    active = snapshot[i];
                    break;
                }
                if (stage == BetrayalRun.Stage.Waiting)
                {
                    var job = snapshot[i].Run.Plan.Job;
                    if (!hasWaiting) { hasWaiting = true; firstWaitingJob = job; }
                    else if (job != firstWaitingJob) multipleWaitingJobs = true;
                }
            }
            if (active is not null)
                return FilterByJob(snapshot, active.Run.Plan.Job);
            if (multipleWaitingJobs)
            {
                var viewers = Clients(player);
                if (!viewers.Contains(player) && !player.Closed && !player.LeavingArea) viewers.Add(player);
                double now = AreaTime(player);
                for (int i = 0; i < snapshot.Length; i++)
                {
                    var l = snapshot[i];
                    if (l.Run.Current != BetrayalRun.Stage.Waiting) continue;
                    for (int v = 0; v < viewers.Count; v++)
                        if (CanStart(viewers[v], l.Run.Plan, now))
                            return FilterByJob(snapshot, l.Run.Plan.Job);
                }
            }
            Live next = snapshot[^1];
            for (int i = 0; i < snapshot.Length; i++)
                if (snapshot[i].Run.Current != BetrayalRun.Stage.Done) { next = snapshot[i]; break; }
            return FilterByJob(snapshot, next.Run.Plan.Job);
        }
        return snapshot;
    }

    static Live[] FilterByJob(Live[] snapshot, Job job)
    {
        int count = 0;
        for (int i = 0; i < snapshot.Length; i++)
            if (snapshot[i].Run.Plan.Job == job) count++;
        if (count == snapshot.Length) return snapshot;
        var result = new Live[count];
        int idx = 0;
        for (int i = 0; i < snapshot.Length; i++)
            if (snapshot[i].Run.Plan.Job == job) result[idx++] = snapshot[i];
        return result;
    }

    Live[] AllScheduledOf(Player player)
    {
        if (player.Instance is not { } instance) return [];
        if (!lives.TryGetValue(instance, out var list))
        {
            AllOf(player);
            if (!lives.TryGetValue(instance, out list)) return [];
        }
        lock (list) return list.ToArray();
    }

    bool HasFort(Player player)
    {
        var scheduled = AllScheduledOf(player);
        for (int i = 0; i < scheduled.Length; i++)
            if (scheduled[i].Run.Plan is { Job: Job.Fortification, MastermindStage: 0 }) return true;
        return false;
    }
    Live? LiveOf(Player player) => AllOf(player).FirstOrDefault();
    // A direct MakeChoice create can already be visible while an interrupted
    // kneel still needs to resume. Hold offers until every member is ready.
    static bool Settled(Live live) => live.Run.Current switch
    {
        BetrayalRun.Stage.Defeated => live.Run.Plan.MastermindStage != 0 || live.Run.ChoiceCell != null && live.Pending == PendingGrant.None,
        BetrayalRun.Stage.Chosen or BetrayalRun.Stage.Done => true,
        _ => false,
    };
    // A retained departure can already have removed its actor. A failed spawn never made a choice.
    static bool MissionComplete(Live[] all) => all.All(l => !l.Run.Failed && l.Run.Current >= BetrayalRun.Stage.Chosen && l.Run.Choice == 0)
        && all.Any(l => l.Run.ChoiceCell is not null);

    static byte? RulesetPayload(Live[] all)
    {
        byte? active = null, idle = null;
        foreach (var live in all)
        {
            if (live.Run.Plan.Job != Job.Intervention) continue;
            if (live.Run.Failed) return null;
            if (live.Run.RulesetPayload is { } payload)
            {
                if (payload == 1) active = 1;
                else idle = payload;
            }
        }
        return active ?? idle;
    }
    static Player? Owner(Player player) => Clients(player).FirstOrDefault(p => Saves.SaveNames.Equals(CharacterName(p),
        MapRunOf(player)?.Owner ?? player.Instance.ContentState.GetValueOrDefault("Betrayal.owner")
            ?? CharacterName(player)));

    // Relationship-dependent baseline odds are not in the client tables; 40% is server calibration.
    public static bool Reinforcements(int increasedChance, Random rng) =>
        rng.NextDouble() < Math.Clamp(0.4 * Math.Max(0L, 100L + increasedChance) / 100, 0, 1);

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    internal static List<Player> Clients(Player player) => [.. player.Instance.PlayersExcept(player.Id).Prepend(player)
        .Where(c => Current(c) && ReferenceEquals(c.Instance, player.Instance)).Distinct()];

    /// <summary>Sends to everyone in the instance; the player whose entry populates it may not count as in the area yet.
    /// Each recipient gets its own copy: the wire encrypts the buffer in place, so sharing one array across clients
    /// would send peer #2+ peer #1's ciphertext re-encrypted with their own keystream (review #1379 point 1).</summary>
    static async Task Broadcast(Player player, byte[] message, string log)
    {
        var clients = Clients(player);
        if (!clients.Contains(player) && !player.Closed) clients.Insert(0, player);
        foreach (var member in clients) await Send(member, message.ToArray(), log);
    }

    static async Task SayJun(Player player, (ushort NpcRow, ushort AudioRow)? line, string label)
    {
        if (line is not var (npcRow, audioRow)) return;
        foreach (var member in Clients(player))
            await Send(member, InstanceNpcs.TextAudio(0, npcRow, audioRow),
                $"0x01c7 Jun {label} (NPCs {npcRow}, NPCTextAudio {audioRow})");
    }

    static Task SayMember(Player player, Live live, int cue, string label)
    {
        var plan = live.Run.Plan;
        return PickDialogue(plan.Member.Row, cue, plan.Job) is var (npc, audio)
            ? MemberLine(player, live.Run, npc, audio, label) : Task.CompletedTask;
    }

    static async Task MemberLine(Player player, BetrayalRun run, ushort npcRow, ushort audioRow, string label)
    {
        foreach (var member in Clients(player))
            await Send(member, InstanceNpcs.TextAudio(run.Member, npcRow, audioRow),
                $"0x01c7 {run.Plan.Member.Id} {label} (NPCs {npcRow}, NPCTextAudio {audioRow})");
    }

    static async Task CloseTalk(Player player, uint entityId, string who)
    {
        if (entityId == 0) return;
        foreach (var member in Clients(player))
        {
            if (!EndNpcTalk(member, entityId)) continue;
            await Send(member, InstanceNpcs.Talk(0), $"0x0084 close dialogue for departing {who} 0x{entityId:x}");
        }
    }

    static double Distance((int X, int Y) a, (int X, int Y) b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    // ---- the area ------------------------------------------------------------------------------------------------

    /// <summary>A new instance's monsters are placed (once per instance): the roll says whether it has a mission; its member
    /// and spot are drawn, its guards spawned, Jun and the carts created asleep.</summary>
    public async Task Place(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (player.Instance is not { } instance || layout.Walkable is null || lives.TryGetValue(instance, out _)) return;
        // A Mirage copies its map's terrain (the job index too) but not Jun's mission or safehouse.
        if (IsRecreatedArea(player)) return;
        var rng = new Random(area.Seed ^ 0x4a756e21);
        if (layout.Id == MastermindArea)
        {
            await ReserveRooms(player);
            var fight = PlaceMastermind(area);
            instance.ContentState["Betrayal.owner"] = MapRunOf(player)?.Owner ?? CharacterName(player);
            lives.AddOrUpdate(instance, fight);
            if (fight.Count == 2)
            {
                await PlaceApproach(player, fight[0].Run);
                await PlaceDjinn(player, fight[0]);
            }
            foreach (var stage in fight) Persist(player, stage);
            return;
        }
        if (Safehouses.Current(player) is { } raid)
        {
            await ReserveRooms(player);
            var defenders = Safehouses.Place(area, raid, rng);
            if (defenders.Count > 0)
            {
                await PlaceApproach(player, defenders[0].Run);
                if (raid.Job == Job.Transportation) await PlaceCaravans(player, defenders[0]);
                if (raid.Job == Job.Fortification) await PlaceFort(player, area.Level, raid: true);
            }
            lives.AddOrUpdate(instance, defenders);
            foreach (var defender in defenders) Persist(player, defender);
            return;
        }
        if (!AllowsRandomLeagueEncounters(player)) return;
        Job[] scheduled = [Job.Research, Job.Intervention, rng.Next(2) == 0 ? Job.Transportation : Job.Fortification];
        if (instance.KeptAreaStats is { } stats && stats.TryGetValue(Stat.BetrayalJobIndex, out int mask))
        {
            if (mask == 0) return;
            var jobs = Enum.GetValues<Job>().Where(job => (BetrayalPlan.JobBit(job) & mask) != 0).ToArray();
            if (jobs.Length == 0) return;
            scheduled = mask == -1 ? [Job.Fortification] : jobs;
        }
        else if (!BetrayalPlan.Rolled(layout.Id, AreaLeagueStats(player), MapDevices.IsMapArea(layout.Hash), rng,
            LeagueFor(player).HardMode, BetrayalPlan.ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")))) return;
        if (Members.Count == 0) return;
        // After a restart a kept instance is populated again. Its mission was fought: Jun holds what is left of it.
        if (BetrayalReceipts.Hosted(player)) return;
        var board = BetrayalBoard.ForField(player, rng);
        if (board.Roster.Count != BetrayalBoard.Slots) return;
        var scheduledLives = new List<Live>();
        var reserved = new HashSet<int>();
        bool Floor(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 0);
        var taken = area.Taken.ToList();
        foreach (var job in scheduled)
        {
            if (BetrayalPlan.Pick(board, rng, job, reserved) is not { } member) continue;
            var plan = BetrayalPlan.PlaceTerrain(member, layout.Level, Floor);
            if (plan is null && member.Job is (Job.Fortification or Job.Research))
            {
                if (member.Job == Job.Research || scheduled.Contains(Job.Transportation)
                    || BetrayalPlan.Pick(board, rng, Job.Transportation, reserved) is not { } fallback) continue;
                member = fallback;
            }
            for (int tries = 0; tries < 8 && plan is null; tries++)
            {
                if (AreaPopulation.EncounterSpot(area, taken, rng)
                    is not { } spot) break;
                taken.Add(spot);
                plan = BetrayalPlan.Place(member, spot, Floor, rng, area.Level);
                if (plan is { Job: Job.Transportation, CartOffset: null } && Route(layout, plan) == null)
                    plan = null;
            }
            if (plan is null) continue;
            reserved.Add(member.Row);
            var run = new BetrayalRun(plan, area.Level);
            var live = new Live(run);
            scheduledLives.Add(live);
            if (plan.Job == Job.Fortification) await PlaceFort(player, area.Level, raid: false);
            foreach (var (variety, cell) in plan.Guards)
                if (Monsters.Find(variety) is { Supported: true } guard)
                    await SpawnMonster(player, guard, area.Level, MonsterRarity.Normal, cell.X, cell.Y, bulk: true);
            run.Jun = instance.World.TakeObjectId();
            byte[] jun = BetrayalWire.Create(run.Jun, BetrayalWire.JunType, BetrayalWire.JunBody(plan.Jun, plan.JunRotation, flag: 0));
            // Asleep, as captured, and unwoken: the spot can be over 171 cells (the wake zone) from the arrival, and
            // waking it there crashed the client before (review #1379 point 5). The carts are woken at Start, when a
            // character is within StartDistance; Jun is removed there, so he needs no wake.
            await SendWorldCreate(player, run.Jun, () => jun, $"0x02bb Jun 0x{run.Jun:x} at ({plan.Jun.X}, {plan.Jun.Y})", wake: false, awaitBirth: false);
            foreach (var cell in plan.Carts)
            {
                uint id = instance.World.TakeObjectId();
                run.Carts.Add(id);
                byte[] cart = BetrayalWire.Create(id, BetrayalWire.CartType, BetrayalWire.CartBody(cell, BetrayalPlan.CartRotation(plan.Angle)));
                await SendWorldCreate(player, id, () => cart, $"0x02bb Betrayal cart 0x{id:x}", wake: false, awaitBirth: false);
            }
            Console.WriteLine($"[betrayal] {layout.Id}: {plan.Job} with {member.Id} at ({plan.Spot.X}, {plan.Spot.Y}), level {area.Level}");
        }
        // Build the whole mission before publishing it: readers either see no encounter (this table entry and no saved
        // snapshot) or the complete one, never an empty list being filled or a half-spawned setup. A throw in the loop
        // leaves the instance unregistered so Place can be retried instead of keeping a partial mission.
        lock (scheduledLives)
        {
            foreach (var live in scheduledLives) live.Snapshot = Snapshot(live);
            instance.ContentState["Betrayal.owner"] = MapRunOf(player)?.Owner ?? CharacterName(player);
            instance.ContentState["Betrayal.interrogation.pending"] = JsonSerializer.Serialize(board.PrisonTerms());
            instance.ContentState[SaveKey] = JsonSerializer.Serialize(
                scheduledLives.Select(l => l.Snapshot).OfType<Saved>().ToArray(), Json);
            lives.AddOrUpdate(instance, scheduledLives);
        }
    }

    // ---- the players ---------------------------------------------------------------------------------------------

    /// <summary>The ruleset registration for an entering client, once the encounter exists.</summary>
    public IEnumerable<(string Log, byte[] Message)> EnterMessages(Player player) =>
        RulesetPayload(AllScheduledOf(player)) is not null && AssassinationRules is { } row
            ? [($"0x001f ruleset JobAssassinationRules (row {row})", InstanceProtocol.AddRuleset(row))] : [];

    /// <summary>A player entered (a party member, a re-entry through a portal or after a death): the ruleset's current data.
    /// Jun, the carts, the member and its MakeChoice come with the area's objects and monsters.</summary>
    public async Task Entered(Player player)
    {
        await CancelInteractions(player);
        var all = AllOf(player);
        var scheduled = AllScheduledOf(player);
        // SendPlayer runs before the first population. Register here on every entry,
        // immediately before that client's first data, including a guest arriving first.
        foreach (var (log, message) in EnterMessages(player)) await Send(player, message, log);
        if (RulesetPayload(scheduled) is { } payload && AssassinationRules is { } row)
            await Send(player, InstanceRulesets.Data(row, [payload]), $"0x02c9 JobAssassinationRules {payload}");
        // Unlike the JunMission flags, BetrayalOwner is absent from SessionQuestFlags.
        // Clear a previous instance's ownership even when this area has no encounter.
        bool owner = all.Length > 0 && Owner(player) == player;
        if (!owner && player.Character.HasQuestFlag("BetrayalOwner"))
            await SetQuestFlags(player, ["BetrayalOwner"], on: false);
        if (player.Layout.Id == MastermindArea)
        {
            await Investigation.Progress(player, BetrayalBoard.Load(player));
            Investigation.RegisterJun(player);
            if (all.Length == 2 && owner) await MastermindTracker(player, all);
            await Investigation.SyncEntry(player);
            return;
        }
        await Investigation.EnterHub(player);
        if (all.Length == 0)
        {
            await Investigation.SyncEntry(player);
            return;
        }
        BindFort(player);
        if (all.Any(l => l.Run.Plan.Member.Id == "Janus" && l.Run.Member != 0
            && l.Run.Current is BetrayalRun.Stage.Fight or BetrayalRun.Stage.Defeated))
            await Investigation.Mark(player, Investigation.SeenJanus);
        Investigation.RegisterJun(player);
        if (owner) CheckRaidClaim(player, all[0].Run);
        SyncResearchExitPortal(player);
        if (player.Instance.ContentState.ContainsKey(FailedKey))
        {
            await FailureFlags(player, all[0].Run.Plan.Job, owner);
            await Investigation.SyncEntry(player);
            return;
        }
        if (all[0].Run.Carts.Count != 0 || all[0].Caravans != null) ShowCarts(player, all[0]);
        bool activeFight = all.Any(l => l.Run.Current == BetrayalRun.Stage.Fight);
        if (activeFight && all[0].Run.Plan.Raid == null)
        {
            if (all[0].Run.Plan.Job == Job.Research && all[0].Run.Research != null)
                await SyncResearchHud(player, all[0].Run, only: player, liveHp: all[0].ResearchHp);
            else if (all[0].Run.Plan.Job == Job.Transportation
                && all[0].Run.TransportState(AreaTime(player)) is { Travel: { StoppedAt: null } route, Fraction: var frac })
                await SyncTransportHud(player, (float)frac, (float)(1.0 / Math.Max(0.05, route.Seconds)), only: player);
        }
        foreach (var live in all) ShowDeparture(player, live.Run);
        var enteredInstance = player.Instance;
        player.Frames.AfterFirstFrame(player, () =>
        {
            if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, enteredInstance))
                _ = AreaFrames.Start(() => WakeNearbyFieldJun(player));
        });
        bool complete = MissionComplete(all);
        bool ready = all.All(Settled) && all.Any(l => l.Run.Current == BetrayalRun.Stage.Defeated);
        var flags = new Dictionary<string, bool>
        {
            ["BetrayalOwner"] = owner,
            [StartedFlag] = all.Any(l => l.Run.Current >= BetrayalRun.Stage.Fight),
            [ChoicesReadyFlag] = ready,
            [CompleteFlag] = complete,
        };
        foreach (var group in flags.Where(p => ClientHasQuestFlag(player, p.Key) != p.Value).GroupBy(p => p.Value))
            await SetQuestFlags(player, group.Select(p => p.Key), group.Key);
        if (owner)
        {
            bool changed = ready && AdvanceBoard(player, all);
            if (ready || complete)
            {
                var board = BetrayalBoard.Load(player);
                await Investigation.Progress(player, board);
                if (changed) await Investigation.Show(player, board);
            }
            await MissionTracker(player, all[0].Run.Plan, all.Any(l => l.Run.Current >= BetrayalRun.Stage.Fight), ready,
                complete, AllScheduledOf(player), sendFull: true);
            if (complete) BetrayalReceipts.Settled(player);
        }
        await Investigation.SyncEntry(player);
    }

    // QuestStates 1129 ends the campaign quest with league flag 588. Maps and safehouses use the JunMission
    // session flags instead (408–448). Reconstruct the same tracker when the owner returns through a portal.
    async Task MissionTracker(Player player, BetrayalPlan.Plan plan, bool started, bool ready, bool complete,
        Live[] scheduled, bool sendFull = false)
    {
        if (plan.Raid != null)
        {
            if (complete) await Investigation.Mark(player, Investigation.LeaderIntelligence);
            await SetQuestFlags(player, complete ? ["JunMission-SafehouseCompleted", "JunMission-SafehouseRewardsUnlocked"]
                : [ready ? "JunMission-SafehouseDefeated" : started ? "JunMission-SafehouseBoss" : "JunMission-SafehouseEntered"]);
            return;
        }
        var instance = player.Instance;
        if (player.Closed || player.LeavingArea || instance.ContentState.ContainsKey(FailedKey)) return;
        bool StillHere() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)
            && !instance.ContentState.ContainsKey(FailedKey);
        var (_, done, total) = MissionProgress(scheduled);
        bool allComplete = total > 0 ? done == total : complete;
        string suffix = JobSuffix(plan.Job);
        List<string> flags = ["JunMission-Received"];
        List<Job> completedJobs = complete ? [plan.Job] : [];
        if (started)
        {
            flags.Add("JunMission-Seen" + suffix);
            if (plan.Job == Job.Research) flags.Add("JunMission-EnteredLab");
        }
        if (ready) flags.Add("JunMission-Defeated" + suffix);
        if (complete) flags.Add("JunMission-Completed" + suffix);
        if (sendFull)
        {
            foreach (var group in scheduled.GroupBy(l => l.Run.Plan.Job))
            {
                var members = group.ToArray();
                string groupSuffix = JobSuffix(group.Key);
                if (members.Any(l => l.Run.Current >= BetrayalRun.Stage.Fight))
                {
                    flags.Add("JunMission-Seen" + groupSuffix);
                    if (group.Key == Job.Research) flags.Add("JunMission-EnteredLab");
                }
                if (members.All(Settled) && members.Any(l => l.Run.Current == BetrayalRun.Stage.Defeated))
                    flags.Add("JunMission-Defeated" + groupSuffix);
                if (MissionComplete(members))
                {
                    flags.Add("JunMission-Completed" + groupSuffix);
                    completedJobs.Add(group.Key);
                }
            }
        }
        foreach (var job in completedJobs.Distinct())
        {
            await Investigation.MarkField(player, job);
            if (!StillHere()) return;
        }
        if (allComplete) flags.Add("JunMission-FinishedAllEncounters");
        flags = [.. flags.Distinct(StringComparer.Ordinal).Where(f => !ClientHasQuestFlag(player, f))];
        if (flags.Count > 0)
        {
            await SetQuestFlags(player, flags);
            if (!StillHere()) return;
        }
        ushort junRow = JunWildNpcRow();
        if (junRow == 0) return;
        await MissionTrackers.SendMasterTrackerEntries(player, junRow, () =>
        {
            var (freshJobs, freshDone, freshTotal) = MissionProgress(AllScheduledOf(player));
            bool freshComplete = freshTotal > 0 ? freshDone == freshTotal : complete;
            if (sendFull)
            {
                var entries = BuildMapTrackerEntries(freshJobs, freshDone, freshTotal);
                string log = freshTotal > 1
                    ? $"0x015f Betrayal map tracker ({freshDone}/{freshTotal}, {entries.Count} entries)"
                    : $"0x015f Betrayal map tracker ({entries.Count} entries)";
                return (entries, log);
            }
            if (freshTotal > 1 && !freshComplete)
            {
                List<InstanceTimers.TrackerEntry> entries = [];
                AddTrackerLine(entries, 0, "JunMission-Received", "BetrayalMissionReceivedN",
                    [(0, freshDone), (0, freshTotal)]);
                return entries.Count > 0
                    ? (entries, $"0x015f Betrayal map progress ({freshDone}/{freshTotal})")
                    : null;
            }
            if (freshComplete)
            {
                List<InstanceTimers.TrackerEntry> entries = [];
                AddTrackerLine(entries, 0, "JunMission-FinishedAllEncounters", "BetrayalMissionComplete");
                return entries.Count > 0
                    ? (entries, $"0x015f master tracker npc={junRow} BetrayalMissionComplete")
                    : null;
            }
            return null;
        }, StillHere);
    }

    static string JobSuffix(Job job) => job switch
    {
        Job.Fortification => "Fort", Job.Intervention => "Gank", Job.Research => "Lab", _ => "Cart",
    };

    static (Job[] Jobs, int Done, int Total) MissionProgress(Live[] scheduled)
    {
        var groups = scheduled.GroupBy(l => l.Run.Plan.Job).OrderBy(g => g.Key switch
        {
            Job.Fortification => 1, Job.Transportation => 2, Job.Intervention => 3, Job.Research => 4, _ => 5,
        }).ToArray();
        int done = groups.Count(g => MissionComplete([.. g]));
        return ([.. groups.Select(g => g.Key)], done, groups.Length);
    }

    // Retail S->C 0x015f (3.29 NPCs 338, kind=3) emits key=0 for the overall objective and keys 1..4 for each division
    // present in the map (Fortification=1, Transportation=2, Intervention=3, Research=4).
    static List<InstanceTimers.TrackerEntry> BuildMapTrackerEntries(Job[] jobs, int done, int total)
    {
        var entries = new List<InstanceTimers.TrackerEntry>(3 + jobs.Length * 8);
        AddTrackerLine(entries, 0, "JunMission-FailedAll", "BetrayalMissionFailed");
        AddTrackerLine(entries, 0, "JunMission-FinishedAllEncounters", "BetrayalMissionComplete");
        if (total > 1)
            AddTrackerLine(entries, 0, "JunMission-Received", "BetrayalMissionReceivedN", [(0, done), (0, total)]);
        else
            AddTrackerLine(entries, 0, "JunMission-Received", "BetrayalMissionReceived");

        foreach (var job in jobs)
        {
            switch (job)
            {
                case Job.Fortification:
                    AddTrackerLine(entries, 1, "JunMission-FortRetreated", "BetrayalMissionFortRetreated");
                    AddTrackerLine(entries, 1, "JunMission-FinishedAllEncounters", null);
                    AddTrackerLine(entries, 1, "JunMission-CompletedFort", "BetrayalMissionFortComplete");
                    AddTrackerLine(entries, 1, "JunMission-AbandonedFort", "BetrayalMissionFortAbandoned");
                    AddTrackerLine(entries, 1, "JunMission-DefeatedFort", "BetrayalMissionFortDefeated");
                    AddTrackerLine(entries, 1, "JunMission-SeenFort", "BetrayalMissionFortSeen");
                    break;
                case Job.Transportation:
                    AddTrackerLine(entries, 2, "JunMission-CartRetreated", "BetrayalMissionCartRetreated");
                    AddTrackerLine(entries, 2, "JunMission-FailedCart", "BetrayalMissionCartFailed");
                    AddTrackerLine(entries, 2, "JunMission-FinishedAllEncounters", null);
                    AddTrackerLine(entries, 2, "JunMission-CompletedCart", "BetrayalMissionCartComplete");
                    AddTrackerLine(entries, 2, "JunMission-AbandonedCart", "BetrayalMissionCartAbandoned");
                    AddTrackerLine(entries, 2, "JunMission-DefeatedCart", "BetrayalMissionCartDefeated");
                    AddTrackerLine(entries, 2, "JunMission-SeenCart", "BetrayalMissionCartSeen");
                    break;
                case Job.Intervention:
                    AddTrackerLine(entries, 3, "JunMission-GankRetreated", "BetrayalMissionGankRetreated");
                    AddTrackerLine(entries, 3, "JunMission-FailedGank", "BetrayalMissionGankFailed");
                    AddTrackerLine(entries, 3, "JunMission-FinishedAllEncounters", null);
                    AddTrackerLine(entries, 3, "JunMission-CompletedGank", "BetrayalMissionGankComplete");
                    AddTrackerLine(entries, 3, "JunMission-AbandonedGank", "BetrayalMissionGankAbandoned");
                    AddTrackerLine(entries, 3, "JunMission-DefeatedGank", "BetrayalMissionGankDefeated");
                    AddTrackerLine(entries, 3, "JunMission-SeenGank", "BetrayalMissionGankSeen");
                    break;
                case Job.Research:
                    AddTrackerLine(entries, 4, "JunMission-LabRetreated", "BetrayalMissionLabRetreated");
                    AddTrackerLine(entries, 4, "JunMission-FailedLab", "BetrayalMissionLabFailed");
                    AddTrackerLine(entries, 4, "JunMission-FinishedAllEncounters", null);
                    AddTrackerLine(entries, 4, "JunMission-CompletedLab", "BetrayalMissionLabComplete");
                    AddTrackerLine(entries, 4, "JunMission-AbandonedLab", "BetrayalMissionLabAbandoned");
                    AddTrackerLine(entries, 4, "JunMission-DefeatedLab", "BetrayalMissionLabDefeated");
                    AddTrackerLine(entries, 4, "JunMission-EnteredLab", "BetrayalMissionLabEntered");
                    AddTrackerLine(entries, 4, "JunMission-SeenLab", "BetrayalMissionLabSeen");
                    break;
            }
        }
        return entries;
    }

    static void AddTrackerLine(List<InstanceTimers.TrackerEntry> entries, ushort key, string questFlagId,
        string? clientStringId, IReadOnlyList<(byte Slot, int Value)>? numericArgs = null)
    {
        ushort qf = MissionTrackers.QuestFlagRow1Based(questFlagId);
        if (qf == 0) return;
        ushort cs = clientStringId is null ? (ushort)0 : MissionTrackers.ClientStringRow1Based(clientStringId);
        if (clientStringId is not null && cs == 0) return;
        entries.Add(InstanceTimers.TrackerEntry.ForFlag(key, qf, cs, numericArgs));
    }

    static ushort JunWildNpcRow() => MissionTrackers.NpcRow0Based("Metadata/NPC/League/Betrayal/BetrayalNinjaCop");

    // ---- the tick ------------------------------------------------------------------------------------------------

    /// <summary>Whether the instance has a mission still to advance.</summary>
    public bool Has(Player player)
    {
        var all = AllOf(player);
        return all.Length > 0 && (all[0].Banners.NeedsTick(player.Area) || all.Any(l => l.Run.Current != BetrayalRun.Stage.Done));
    }

    public bool IsActivePause(Player player) => AllOf(player).Any(l =>
        l.Run.Plan.Job == Job.Research && l.Run.Current == BetrayalRun.Stage.Fight);

    async Task WakeNearbyFieldJun(Player player)
    {
        if (player.Instance is not { } instance || !lives.TryGetValue(instance, out var list)) return;
        Live[] snapshot;
        lock (list)
        {
            bool anyWakeable = false;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i].Run;
                if (r.Current == BetrayalRun.Stage.Waiting && r.Jun != 0 && r.Plan.Raid == null
                    && r.Plan.MastermindStage == 0)
                {
                    anyWakeable = true;
                    break;
                }
            }
            if (!anyWakeable) return;
            snapshot = list.ToArray();
        }
        var viewers = Clients(player);
        if (viewers.Count == 0) return;
        double now = AreaTime(player);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var live = snapshot[i];
            var run = live.Run;
            uint expectedJun = run.Jun;
            if (run.Current != BetrayalRun.Stage.Waiting || expectedJun == 0 || run.Plan.Raid != null
                || run.Plan.MastermindStage != 0)
                continue;
            var junPos = run.Plan.Jun;
            for (int v = 0; v < viewers.Count; v++)
            {
                var viewer = viewers[v];
                if (viewer.Closed || viewer.LeavingArea || viewer.PlayerLife == 0
                    || viewer.Frames.WaitingFirstFrame(viewer)
                    || !ReferenceEquals(viewer.Instance, instance)
                    || Distance(viewer.Walk.Position(now), junPos) > FieldJunWakeDistance)
                    continue;
                if (wokenJunAttempts.TryGetValue(instance, out var perViewer)
                    && perViewer.TryGetValue(viewer, out var seen))
                {
                    lock (seen)
                        if (seen.TryGetValue(expectedJun, out int prev)
                            && prev >= MaxFieldJunWakeAttempts)
                            continue;
                }
                if (!await live.Gate.WaitAsync(0)) continue;
                try
                {
                    if (live.Run.Current != BetrayalRun.Stage.Waiting
                        || live.Run.Jun != expectedJun
                        || viewer.Closed
                        || viewer.LeavingArea
                        || viewer.Frames.WaitingFirstFrame(viewer)
                        || !ReferenceEquals(viewer.Instance, instance))
                        continue;
                    var woken = wokenJunAttempts
                        .GetOrCreateValue(instance)
                        .GetOrCreateValue(viewer);
                    lock (woken)
                    {
                        if (woken.TryGetValue(expectedJun, out int prev)
                            && prev >= MaxFieldJunWakeAttempts)
                            continue;
                        woken[expectedJun] = prev + 1;
                    }
                    try
                    {
                        await Private(viewer, () => SendWorldRecord(
                            viewer, expectedJun, InstanceProtocol.EnterWakeZone(expectedJun),
                            $"0x01a9 field Jun 0x{expectedJun:x} enters wake zone"));
                        lock (woken) woken[expectedJun] = int.MaxValue;
                    }
                    catch (Exception ex) when (IsDisconnect(ex, viewer)) { }
                }
                finally
                {
                    live.Gate.Release();
                }
            }
        }
    }

    /// <summary>One tick of the mission, by the connection that steps the area's monsters: what is due, the start when a
    /// character comes close, and the kneel when the member is brought down.</summary>
    public async Task Advance(Player player, double seconds)
    {
        if (!IsMonsterRunner(player) || !Current(player)) return;
        await WakeNearbyFieldJun(player);
        var all = AllOf(player);
        if (all.Length == 0) return;
        all[0].Banners.Step(player.Area, AreaTime(player));
        if (all.All(l => l.Run.Current == BetrayalRun.Stage.Done)) return;
        if (player.Instance.ContentState.ContainsKey(FailedKey))
        {
            await Retreat(player, all);
            return;
        }
        if (all[0].CheckWalls)
        {
            await RestoreWalls(player);
            all[0].CheckWalls = false;
        }
        foreach (var live in all) await AdvanceOne(player, live, seconds);
        var primary = all[0];
        if (primary.Run.Plan is { Job: Job.Fortification, Raid: null, MastermindStage: 0 }
            && all.Any(l => l.Run.Current == BetrayalRun.Stage.Fight))
            await HealFort(player, all, AreaTime(player));
        if (primary.Run.Carts.Count != 0 && primary.Run.TransportState() is { Travel.StoppedAt: null }
            && MoveCarts(player, primary, AreaTime(player)))
            await Retreat(player, all);
        if (primary.Run.Research is { } lab)
        {
            bool fighting = all.Any(l => l.Run.Current == BetrayalRun.Stage.Fight);
            double now = AreaTime(player);
            if (fighting && await ResearchFailed(player, primary, now)) await Retreat(player, all);
            else if (await AdvanceBeams(player, primary, now, fighting) || primary.Run.Research != lab)
                Persist(player, primary);
        }
    }

    async Task AdvanceOne(Player player, Live live, double seconds)
    {
        if (!await live.Gate.WaitAsync(0)) return;
        var before = live.Run.Current;
        var saveStep = live.Run.NeedsSave;
        var callout = live.Callout;
        try
        {
            var run = live.Run;
            // The runner can disconnect between the kneel and the choice create.
            // Resume under the same gate, skipping any grant already started.
            if (before == BetrayalRun.Stage.Defeated && !Settled(live) && run.MemberBody is SpawnedMonster kneeling)
            {
                saveStep = true;
                if (run.ChoiceCell is { } at) await FinishDefeat(player, live, kneeling, at);
                else await Defeat(player, live, kneeling);
                return;
            }
            // A committed choice can outlive its connection. Retire its marker before
            // stepping the saved departure, without repeating the choice or its awards.
            if (before == BetrayalRun.Stage.Chosen && run.Choice != 0 && run.Plan.MastermindStage == 0)
            {
                saveStep = true;
                await RetireChoice(player, run);
                if (run.Choice != 0) return;
                await CompleteChoices(player, run.Plan);
            }
            var due = run.Step(seconds);
            for (int i = 0; i < due.Count; i++)
            {
                try { await Run(player, live, due[i]); }
                catch when (before == BetrayalRun.Stage.Chosen && run.Plan.MastermindStage == 0 && !run.Failed)
                {
                    // Step removes the entire frame. The current reward may already be on
                    // the ground, so retain only the unstarted part of a committed payout.
                    for (int j = i + 1; j < due.Count; j++) run.After(0, due[j]);
                    throw;
                }
            }
            if (run.Plan.MastermindStage > 0)
            {
                await AdvanceMastermind(player, live, seconds);
                return;
            }
            switch (run.Current)
            {
                case BetrayalRun.Stage.Waiting:
                    double now = AreaTime(player);
                    if (!live.Reinforcement && run.Plan.Raid?.Job is Job.Fortification or Job.Intervention)
                        await GuardApproach(player, live, now);
                    var viewers = Clients(player);
                    bool starting = viewers.Any(c => CanStart(c, run.Plan, now));
                    if (live.Caravans != null && await AdvanceCaravans(player, live, viewers, now, starting)) saveStep = true;
                    if (starting && run.Advance(BetrayalRun.Stage.Waiting))
                        await Start(player, live);
                    break;
                case BetrayalRun.Stage.Chosen when run.ExecutedAt is double start:
                    await AdvanceExecution(player, live, AreaTime(player) - start);
                    break;
                case BetrayalRun.Stage.Fight:
                    // A safehouse cannot complete without its leader. If the entering
                    // client left before the create was admitted, resume the introduction.
                    if (run.Plan.Raid != null && run.Member == 0)
                    {
                        saveStep = true;
                        await Start(player, live);
                    }
                    else if (run.MemberBody is SpawnedMonster body
                        && (body.Dead || body.Life == 0 || body.LifePhases is { } phases && phases.Begin(body.Life, body.MaxLife))
                        && run.Advance(BetrayalRun.Stage.Fight))
                        await Defeat(player, live, body);
                    else if (run.MemberBody is SpawnedMonster caster)
                    {
                        if (callout is not null && AreaTime(player) >= callout.At)
                        {
                            live.Callout = null;
                            await MemberLine(player, run, callout.Npc, callout.Audio, ArrivalLabel(live));
                        }
                        if (caster.Variety?.Row == 7399) await Smoke(player, run.Member, caster, AreaTime(player));
                        if (caster.Variety?.Row == 7388) await AdvanceRage(player, live, caster, AreaTime(player));
                        if (run.Casts.Length > 0) await AdvanceGear(player, live, caster);
                    }
                    break;
            }
            if (live.Waves.Length > 0) await AdvanceGuards(player, live, AreaTime(player));
        }
        finally
        {
            // A declined spawn or an interrupted introduction has no actor to finish
            // the job. Let the area runner retire it after this gate is released.
            bool noActor = before == BetrayalRun.Stage.Waiting && !live.Reinforcement
                && live.Run is { Current: BetrayalRun.Stage.Fight, Member: 0, Plan: { Raid: null, MastermindStage: 0 } };
            bool firstNoActor = noActor && player.Instance.ContentState.TryAdd(FailedKey, NoActor);
            if (saveStep || before != live.Run.Current || callout != live.Callout) Persist(player, live);
            live.Gate.Release();
            if (noActor) BetrayalReceipts.Fail(player, markHosted: firstNoActor);
        }
    }

    internal static bool InLaboratory(Player player, (int X, int Y) at) =>
        player.Layout.Level is { } level
        && level.Records.Any(r => r.FeatureRow == LaboratoryFeature
            && at.X >= r.X * 23 && at.Y >= r.Y * 23 && at.X < (r.X + r.W) * 23 && at.Y < (r.Y + r.H) * 23);

    static bool CanStart(Player player, BetrayalPlan.Plan plan, double now)
    {
        if (player.PlayerLife <= 0) return false;
        var at = player.Walk.Position(now);
        if (plan.ActivationCell is not { } arrival) return Distance(at, plan.Spot) <= StartDistance;
        if (plan.Raid != null) return Distance(at, arrival) <= StartDistance;
        // Entering any visible part of the underground Research lab activates it immediately.
        return InLaboratory(player, at);
    }

    /// <summary>The member comes out at the first cart (or the spot): Jun leaves, the Intervention's ruleset goes active, the
    /// entrance portal opens under the member and the assassination portals around it.</summary>
    async Task<double> Start(Player player, Live live, double voiceAt = 0, BetrayalBoard.Relationship? link = null)
    {
        var run = live.Run;
        var plan = run.Plan;
        var instance = player.Instance;
        if (run.Jun != 0 && plan.Raid != null) await LeaveEntrance(player, run.Jun);
        else if (run.Jun != 0)
        {
            await CloseTalk(player, run.Jun, "Jun");
            await SendWorldRecord(player, run.Jun, InstanceEntities.HideMinimapIcon(run.Jun, 5), $"0x02bc hide Jun 0x{run.Jun:x} minimap icon");
            await SendWorldRemoval(player, run.Jun, $"0x02bd Jun 0x{run.Jun:x} leaves");
        }
        run.Jun = 0;
        // The carts were created asleep at Place; a character is within StartDistance now, inside the wake zone, so
        // wake them before anything updates them (Defeat's cart_finished 0x02bc would otherwise reach a client whose
        // copy never woke). Jun is gone, so he gets no wake.
        foreach (uint cart in run.Carts)
            await SendWorldRecord(player, cart, InstanceProtocol.EnterWakeZone(cart), $"0x01a9 cart 0x{cart:x} enters wake zone");
        if (RulesetPayload(AllOf(player)) is { } payload && AssassinationRules is { } row)
            await Broadcast(player, InstanceRulesets.Data(row, [payload]), $"0x02c9 JobAssassinationRules {payload}");
        if (!live.Reinforcement)
        {
            foreach (var member in Clients(player))
                if (!ClientHasQuestFlag(member, StartedFlag))
                    await SetQuestFlags(member, [StartedFlag]);
            if (Owner(player) is { } tracker)
                await MissionTracker(tracker, plan, true, false, false, AllScheduledOf(player));
            var arrivalLine = (plan.Job switch
            {
                Job.Fortification => JunArrivalFortAudio,
                Job.Transportation => JunArrivalCartAudio,
                Job.Intervention => JunArrivalInterventionAudio,
                _ => null,
            }) ?? JunGenericIntroAudio;
            if (plan.Raid == null && arrivalLine is { } jun)
            {
                await SayJun(player, jun, $"arrival ({plan.Job})");
                voiceAt = AreaTime(player) + ArrivalMs(jun.AudioRow) / 1000d;
            }
        }
        var cell = plan.MemberCell;
        int emergeMs = 0, emergeDistance = 0;
        GrantedSkill? emerge = null;
        if (Monsters.All.ElementAtOrDefault(plan.Member.Variety) is { Supported: true } variety)
        {
            int[] equipment = plan.Member.Upgrades;
            if (MapModsOf(player)?.Get(Stat.MapBetrayalAdditionalUpgrade) is int count and > 0)
                BetrayalBoard.ChangeForInstance(player, b =>
                {
                    if (!b.Equip(plan.Member.Row, count, AreaRng(player))) return false;
                    equipment = b.Roster[plan.Member.Row].Equipment;
                    return true;
                });
            var upgrades = Upgrades.Where(u => equipment.Contains(u.Row)).ToArray();
            run.Casts = GearCasts(upgrades, SkillsFor(player), AreaTime(player));
            var effects = GearEffects(upgrades, AreaRng(player));
            if (MapModsOf(player) is { } mods)
                effects = effects.Plus(Stat.BaseItemFoundRarityPlusPct, mods.Get(Stat.MapBetrayalTargetItemDropRarityPlusPct)
                    + upgrades.Length * mods.Get(Stat.MapBetrayalItemRarityPlusPctPerUpgrade));
            if (plan.Job == Job.Transportation && variety.GrantedEffects?.Contains(WalkEmergeEffect) == true
                && variety.StateMachine is { } states && states.IndexOf("post_emerge") >= 0
                && states.IndexOf("walk_emerge_ended") >= 0)
            {
                var catalog = SkillsFor(player);
                var stats = catalog.EffectStats(WalkEmergeEffect, run.Level);
                emergeMs = catalog.CastTimeMs(WalkEmergeEffect);
                emergeDistance = stats.FirstOrDefault(s => s.Item1 == Stat.WalkEmergeDistance).Item2;
                if (emergeMs > 0 && emergeDistance > 0)
                    emerge = catalog.FindByRow(WalkEmergeSkill, WalkEmergeEffect, run.Level, stats);
            }
            var lifeMods = new MonsterModSet([], [], effects.Plus(MonsterModCatalog.EncounterLifeStat, MoreLife(run.Level)));
            try
            {
                await SpawnMonster(player, variety, run.Level, MonsterRarity.Unique, cell.X, cell.Y, rotation: (float)plan.MemberRotation,
                    ownedKit: MemberSkills.Kit(player, variety, run.Level, effects), extraMods: lifeMods,
                    shape: emerge is { } skill ? body => body with
                    {
                        Skills = [.. body.Skills ?? [], skill],
                        StateMachine = body.StateMachine!.Set("post_emerge", 0).Set("walk_emerge_ended", 0),
                    } : null,
                    owned: (admitted, m) =>
                    {
                        // Equipment or count writes can fail after the create was admitted.
                        // Keep the admitted actor for recovery or field retreat.
                        m.LifePhases = new LifePhaseGate([KneelLifePercent]);
                        if (emerge is not null)
                            (m.BusyUntil, m.ScriptHeld, m.EntranceGrace) = (double.PositiveInfinity, true, true);
                        run.Member = admitted;
                        run.MemberBody = m;
                    });
            }
            catch when (!live.Reinforcement && plan.Raid == null)
            {
                MarkFailed(player, NoActor, markHosted: true);
                throw;
            }
            if (run.Member != 0)
            {
                if (plan.Member.Id == "Janus")
                    foreach (var peer in Clients(player)) await Investigation.Mark(peer, Investigation.SeenJanus);
                int? primary = live.Reinforcement ? AllOf(player).FirstOrDefault(l => !l.Reinforcement)?.Run.Plan.Member.Row : null;
                int cue = live.Reinforcement ? CueReinforcementArrive : CueStartFight;
                if (PickDialogue(plan.Member.Row, cue, plan.Job, primary, link, null) is var (npc, audio))
                {
                    // NPCTextAudio priority rises from Jun to primary to reinforcement.
                    // Even a delayed 0x1c7 can evict a lower-priority pending line. Stage
                    // field voices on the area clock without postponing combat.
                    double now = AreaTime(player);
                    if (voiceAt > now) live.Callout = new(voiceAt, npc, audio);
                    else await MemberLine(player, run, npc, audio, ArrivalLabel(live));
                    voiceAt = Math.Max(voiceAt, now) + ArrivalMs(audio) / 1000d;
                }
            }
        }
        if (plan.Raid == null && !live.Reinforcement && run.Member != 0 && lives.TryGetValue(instance, out var mission))
        {
            if (plan.Job == Job.Research) await StartResearch(player, live);
            if (plan.Job == Job.Transportation) await StartCarts(player, run);
            if (plan.Job == Job.Intervention) await SpawnInterventionTaserNet(player, live, cell);
            var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ 0x5245494e);
            if (Reinforcements(MapModsOf(player)?.Get(Stat.MapBetrayalSecondaryTargetAmountPlusPct) ?? 0, rng))
            {
                var board = BetrayalBoard.ForInstance(player);
                int leaderChance = MapModsOf(player)?.Get(Stat.MapBetrayalChanceForLeaderToIntervenePlusPct) ?? 0;
                // Weighted sampling without replacement. Effective Leadership scales the leader's existing weight.
                double Weight(Member m)
                {
                    double weight = board.Link(m.Row, plan.Member.Row) == BetrayalBoard.Relationship.Neutral ? 1 : 2;
                    if (board.Leaders.GetValueOrDefault(plan.Job) == m.Row) weight *= Math.Max(1, 100L + leaderChance) / 100d;
                    return -Math.Log(1 - rng.NextDouble()) / weight;
                }
                var assigned = mission.Select(l => l.Run.Plan.Member.Row).ToHashSet();
                var pool = board.Available().Where(m => !assigned.Contains(m.Row) && Monsters.Find(m.Variety) is { Supported: true })
                    .OrderBy(Weight).Take(rng.Next(1, 3));
                foreach (var member in pool)
                {
                    var layout = player.Layout;
                    var want = (Math.Clamp(cell.X + 8 + rng.Next(12), 0, Math.Max(0, layout.GridW - 1)),
                        Math.Clamp(cell.Y + rng.Next(-12, 13), 0, Math.Max(0, layout.GridH - 1)));
                    var at = layout.Near(want);
                    if (at.X < 0 || at.Y < 0 || at.X >= layout.GridW || at.Y >= layout.GridH || !layout.WalkableFor(at.X, at.Y, 0))
                        at = cell;
                    var companion = new Live(new BetrayalRun(plan with
                    {
                        Member = member with { Job = plan.Job }, Spot = at, Carts = [], Guards = [], Spawners = [],
                    }, run.Level)) { Reinforcement = true };
                    companion.Run.Advance(BetrayalRun.Stage.Waiting);
                    lock (mission) mission.Add(companion);
                    await companion.Gate.WaitAsync();
                    try
                    {
                        voiceAt = await Start(player, companion, voiceAt, board.Link(member.Row, plan.Member.Row));
                    }
                    finally
                    {
                        // An interrupted arrival contributes either one admitted fighter
                        // or no slot. A phantom reinforcement blocks all choices.
                        try
                        {
                            if (companion.Run.Member == 0) { lock (mission) mission.Remove(companion); }
                            else Persist(player, companion);
                        }
                        finally { companion.Gate.Release(); }
                    }
                }
            }
        }
        if (run.Member == 0)
        {
            Console.WriteLine($"[betrayal] {plan.Member.Id} (variety {plan.Member.Variety}) cannot be written; the mission ends");
            if (!live.Reinforcement && plan.Raid == null) return voiceAt;
            run.Advance(BetrayalRun.Stage.Fight);
            run.Advance(BetrayalRun.Stage.Defeated);
            // No Advance(Chosen) here: Leave performs the Chosen -> Done transition, and advancing past it first
            // would make Leave return at once with the carts stranded (review #1379 point 2).
            await Leave(player, live);
            return voiceAt;
        }
        if (!live.Reinforcement && plan.Raid == null)
            live.Waves = FieldWaves(run, AreaTime(player), AreaRng(player));
        if (plan.Raid != null || plan.Job is Job.Fortification or Job.Research) return voiceAt;
        // A server object, not a monster: a monster id would make AreaObjectRecords skip it as a shared monster.
        run.Portal = instance.World.TakeObjectId();
        byte[] portal = BetrayalWire.Create(run.Portal, BetrayalWire.EffectType, BetrayalWire.PortalBody(cell, plan.MemberRotation, run.Member));
        if (await SendWorldCreate(player, run.Portal, () => portal, $"0x02bb entrance portal 0x{run.Portal:x}", awaitBirth: false))
            run.After(BetrayalRun.PortalFrames, BetrayalRun.Due.RemovePortal);
        if (emerge is not null && run.MemberBody is SpawnedMonster emerging)
        {
            double seconds = emergeMs / 1000.0;
            double now = AreaTime(player);
            var from = emerging.Walk.Position(now);
            var to = WalkEmergeEnd(from, plan.MemberRotation, emergeDistance,
                (x, y) => emerging.Walk.Floor(x, y) && !player.Barrier.Contains((x, y)));
            if (to != from) emerging.Walk.Slide(to.X, to.Y, seconds, now);
            run.After((int)Math.Ceiling(seconds / BetrayalRun.FrameSeconds), BetrayalRun.Due.FinishWalkEmerge);
            await SendWorldRecord(player, run.Member, InstanceProtocol.ActionStartedNow(run.Member, from.X, from.Y,
                to.X, to.Y, WalkEmergeSkill, emerging.NextSequence(), 0x0800, run.Member), "member WalkEmerge");
        }
        foreach (var (tier, at) in plan.Spawners)
        {
            uint id = instance.World.TakeObjectId();
            run.Spawners.Add(id);
            byte[] spawner = BetrayalWire.Create(id, tier == 1 ? BetrayalWire.SpawnerTier1 : BetrayalWire.SpawnerTier2, BetrayalWire.SpawnerBody(at));
            await SendWorldCreate(player, id, () => spawner, $"0x02bb assassination portal 0x{id:x}", awaitBirth: false);
        }
        return voiceAt;
    }

    static string ArrivalLabel(Live live) => live.Reinforcement ? "reinforcement arrives" : $"starts fight ({live.Run.Plan.Job})";

    static (int X, int Y) WalkEmergeEnd((int X, int Y) from, double rotation, int distance, Func<int, int, bool> floor)
    {
        // shortcut: apply the Positioned world-unit scale until a native WalkEmerge step is measured.
        double cells = distance * (23.0 / 250.0);
        var aim = (from.X + (int)Math.Round(cells * Math.Sin(rotation)),
            from.Y - (int)Math.Round(cells * Math.Cos(rotation)));
        var to = from;
        foreach (var cell in ClientPathfinder.Line(from, aim))
        {
            if (cell == from) continue;
            if (!floor(cell.X, cell.Y)) break;
            to = cell;
        }
        return to;
    }

    /// <summary>The member is down: it kneels where it fell (its states and its NPC component as the official server's), stops
    /// fighting, and the MakeChoice stands there. The carts finish, the assassination portals close and go, and the
    /// Intervention's ruleset goes idle.</summary>
    async Task Defeat(Player player, Live live, SpawnedMonster body)
    {
        live.Callout = null;
        var run = live.Run;
        var plan = run.Plan;
        var instance = player.Instance;
        if (run.Casts.Length > 0) await DismissGear(player, run);
        await ClearGuards(player, live);
        body.RemoveTemporaryStats(Beam);
        await StopVaganSwordTornadoes(player, run.Member);
        var cell = body.Walk.Position(AreaTime(player));
        var variety = Monsters.All.ElementAtOrDefault(plan.Member.Variety);
        if (!body.Dead && body.Life > 0 && variety is not null)
        {
            var components = variety.ComponentsOrBase.ToList();
            int machine = components.IndexOf("StateMachine"), npc = components.IndexOf("NPC");
            if (machine >= 0 && (body.States ?? variety.StateMachine) is { } states)
            {
                if (variety.Row == 7399) states = states.Set("hidden", 0);
                if (variety.Row == 7388) states = states.Set("angry", 0);
                foreach (var (name, value) in KneelStates) states = states.Set(name, value);
                if (plan.Job != Job.Transportation)
                {
                    states = states.Set("shackles", 1);
                    if (live.Kneel is null) run.After(BetrayalRun.ShacklesFrames, BetrayalRun.Due.Shackles);
                }
                await SetStates(player, live, body, (byte)machine, states, "kneels");
                // All 17 member ACTs use stance2 for idle_interrogate_01 and assassinated_01.
                await ActorStance(player, run.Member, 1, plan.Member.Id);
            }
            // The NPC component's two fields (InstanceNpcs.DialogueAvailability's): 01 01 at the kneel [capture 4/4].
            if (npc >= 0)
            {
                await SendWorldRecord(player, run.Member, InstanceEntities.ComponentUpdate(run.Member, (byte)npc, [1, 1]), "0x02bc member NPC 01 01");
                // And the instance's copy, so a late joiner or re-entrant reconstructs the member with dialogue
                // available instead of NPC 00 ff (review #1379 point 4). The create blob writes the second byte
                // as 0xff by design (MonsterObject), so the origin carries [01 ff], not the live update's [01 01].
                if (player.Instance.World.MonsterOrigins.TryGetValue(run.Member, out var origin))
                    player.Instance.World.MonsterOrigins[run.Member] = origin with { Object = origin.Object with { HasDialogue = true } };
            }
            body.Aggro = false;
            (body.BusyUntil, body.ScriptHeld) = (double.PositiveInfinity, true);
            // Stop it where it kneels: an in-flight swing would otherwise still complete and hit while it kneels
            // (MonsterActionCurrent checks the generation), and a walk left running would drift the MakeChoice cell.
            body.Walk.StopAt(AreaTime(player));
            body.ActionGeneration++;
            body.SwingGeneration = null;
            body.LastTarget = null;
            body.Target = null;
            // Non-hostile while it kneels, so MonsterTargetsLocked never wakes it back up onto another player in
            // multiplayer. Hostile is init-only, so TemporaryAllyUntil is the runtime lever; it is not a conversion
            // (nothing drives it: the AI pass already skips it while the kneel gate holds, and no minion attack is
            // ever queued for a non-minion). Invulnerable already holds through the kneel gate (LifePhases.Active).
            body.SetTemporaryAllyUntil(double.PositiveInfinity);
        }
        if (plan.Member.Id == "Elreon")
            EndElreonSummons(player, run.Member);
        if (!live.Reinforcement && plan.Job == Job.Transportation)
            foreach (var companion in AllOf(player).Where(l => l.Reinforcement && l.Run.Current == BetrayalRun.Stage.Fight))
            {
                await companion.Gate.WaitAsync();
                try
                {
                    // A member already down keeps its normal MakeChoice even if its tick has not run yet.
                    if (companion.Run.MemberBody is SpawnedMonster ally
                        && (ally.Dead || ally.Life == 0 || ally.LifePhases?.CanBegin(ally.Life, ally.MaxLife) == true))
                        continue;
                    await Leave(player, companion, retreat: true);
                }
                finally { Persist(player, companion); companion.Gate.Release(); }
            }
        var all = AllOf(player);
        // Fight advances before the first write. Even if two kneels overlap,
        // cleanup sees the defeated stages while offers still wait for both.
        bool cleared = all.All(l => l.Run.Current >= BetrayalRun.Stage.Defeated);
        if (cleared && plan.Job == Job.Fortification) await ClearFort(player);
        if (cleared && plan.Raid == null && plan.Job == Job.Research && all[0].Run.Research != null)
            await ClearResearchHud(player, all[0].Run, all[0].ResearchHp);
        if (cleared && !instance.ContentState.ContainsKey(FailedKey))
        {
            if (Owner(player) is { } owner)
            {
                if (AdvanceBoard(owner, all)) await Investigation.Show(owner, BetrayalBoard.Load(owner));
            }
            else if (all.All(l => l.Run.Plan.Raid == null)) BetrayalReceipts.MarkHosted(player);
        }
        if ((plan.Raid == null || !live.Reinforcement) && (run.Choice == 0 || !player.Area.Objects.Has(run.Choice)))
        {
            // A direct create may be retained even if the write subsequently failed.
            if (run.Choice == 0) run.Choice = instance.World.TakeObjectId();
            byte[] choice = BetrayalWire.Create(run.Choice, BetrayalWire.ChoiceType, BetrayalWire.ChoiceBody(cell, plan.MemberRotation, run.Member, plan.Member.Row));
            if (!await SendWorldCreate(player, run.Choice, () => choice, $"0x02bb MakeChoice 0x{run.Choice:x} at ({cell.X}, {cell.Y})", awaitBirth: false)) return;
        }
        if (cleared && all[0].Run.Carts.Count > 0)
        {
            var convoy = all[0];
            if (convoy.Run.TransportState() != null)
            {
                convoy.Run.StopTransport(AreaTime(player));
                MoveCarts(player, convoy, AreaTime(player));
                await SyncTransportHud(player, 2f, 0f);
                Persist(player, convoy);
            }
            else
            {
                var finished = BetrayalWire.CartStates.Set("cart_finished", 1);
                foreach (uint cart in convoy.Run.Carts)
                    await SendWorldRecord(player, cart, InstanceEntities.StateMachineUpdate(cart, BetrayalWire.CartStateMachine, finished), "0x02bc cart finished");
            }
        }
        foreach (uint spawner in run.Spawners)
            await SendWorldRecord(player, spawner, InstanceEntities.TransitionableUpdate(spawner, BetrayalWire.SpawnerTransitionable, BetrayalWire.SpawnerClosed),
                "0x02bc assassination portal closes");
        if (RulesetPayload(AllOf(player)) is { } payload && AssassinationRules is { } row)
            await Broadcast(player, InstanceRulesets.Data(row, [payload]), $"0x02c9 JobAssassinationRules {payload}");
        await SayMember(player, live, CueDefeated, "defeated");
        if (Investigation.DefeatFlag(plan.Member) is { } flag)
            foreach (var peer in Clients(player)) await Investigation.Mark(peer, flag);
        // Checkpoint after the presentation and quest updates, directly before
        // the first grant. A resumed kneel cannot repeat XP or drops.
        live.Pending = PendingGrant.Veils;
        run.ChoiceCell = cell;
        if (run.Spawners.Count > 0) run.After(BetrayalRun.SpawnersFrames, BetrayalRun.Due.RemoveSpawners);
        if (!body.Dead && body.Life > 0 && body.Variety != null && !MonsterGivesNoRewards(body))
        {
            live.Pending = PendingGrant.Loot;
            await DefeatExperience(player, body, cell);
        }
        await FinishDefeat(player, live, body, cell);
    }

    async Task FinishDefeat(Player player, Live live, SpawnedMonster body, (int X, int Y) cell)
    {
        var run = live.Run;
        var plan = run.Plan;
        if (live.Pending == PendingGrant.Loot)
        {
            live.Pending = PendingGrant.Veils;
            var credited = body.LastHitBy is { Closed: false, LeavingArea: false } attacker && attacker.Instance == player.Instance
                ? attacker : player;
            if (!credited.Closed && !credited.LeavingArea && credited.Instance == player.Instance)
                await DropLoot(credited, body, cell);
        }
        int drops = 0;
        if (live.Pending == PendingGrant.Veils && plan.Raid == null)
        {
            var rng = AreaRng(player);
            // Allow veiled rares in both campaign Acts 9-10 and maps (50% base estimate, plus Atlas bonuses when
            // present).
            drops = rng.Next(100) < 50 ? 1 : 0;
            if (MapModsOf(player) is { } mods)
            {
                if (rng.Next(100) < mods.Get(Stat.MapBetrayalTargetsDropVeiledItemChancePct)) drops++;
                if (mods.Get(Stat.MapBetrayalLeadersDropAdditionalVeiledRareOfTheirType) > 0
                    && BetrayalBoard.ForInstance(player).Leaders.ContainsValue(plan.Member.Row)) drops++;
            }
        }
        live.Pending = PendingGrant.Jun;
        if (drops > 0) await BetrayalRewards.Drop(player, run, drops);
        if (AllOf(player).All(l => l.Pending == PendingGrant.Jun || Settled(l)))
        {
            if (!await Investigation.TryBringJun(player, run)) return;
            await EnsureResearchExitPortal(player, run);
            live.Pending = PendingGrant.None;
            foreach (var member in Clients(player))
                if (!ClientHasQuestFlag(member, ChoicesReadyFlag))
                    await SetQuestFlags(member, [ChoicesReadyFlag]);
            if (Owner(player) is { } leader)
            {
                // Every defender is down: save the turn now, so the choices outlive this Gateway.
                bool changed = AllOf(player) is var all && all.All(Settled)
                    && !player.Instance.ContentState.ContainsKey(FailedKey)
                    && AdvanceBoard(leader, all);
                await MissionTracker(leader, plan, true, true, false, AllScheduledOf(player));
                var board = BetrayalBoard.Load(leader);
                await Investigation.Progress(leader, board);
                if (changed) await Investigation.Show(leader, board);
            }
            else if (AllOf(player) is var all && all.All(Settled) && all.All(l => l.Run.Plan.Raid == null)
                && !player.Instance.ContentState.ContainsKey(FailedKey))
                BetrayalReceipts.MarkHosted(player);
            var readyLine = plan.Job switch
            {
                Job.Research => JunChoicesLabAudio,
                Job.Transportation => JunChoicesCartAudio,
                Job.Intervention => JunChoicesInterventionAudio,
                _ => null,
            };
            if (plan.Raid == null) await SayJun(player, readyLine, $"choices ready ({plan.Job})");
        }
        else live.Pending = PendingGrant.None;
    }

    // A member stops at the kneel floor, so the death pipeline never awards normal loot or XP.
    // Use the same nearby party split and player queues without running kill hooks or creating a corpse.
    static Task DefeatExperience(Player runner, SpawnedMonster body, (int X, int Y) cell)
    {
        var variety = body.Variety!;
        var instance = runner.Instance;
        int chance = MapModsOf(runner)?.Get(Stat.MapBetrayalTargetDoubleExperienceChancePct) ?? 0;
        bool twice = chance > 0 && AreaRng(runner).Next(100) < chance;
        var monster = ModMonster(body, cell);
        // Queue every peer before observing a failed local XP packet.
        Task local = Task.CompletedTask;
        foreach (var share in PartyExperienceShares(runner, cell))
        {
            async Task Award(Player p)
            {
                if (p.Closed || p.LeavingArea || p.Instance != instance || p.PlayerLife == 0 || HardcoreProgressBlocked(p)) return;
                var (xp, gems) = ComputeKillExperience(p, body, variety, monster, share.Multiplier);
                uint Amount(uint n) => twice ? (uint)Math.Min(uint.MaxValue, n * 2L) : n;
                if (gems > 0) await GainGemExperience(p, Amount(gems));
                if (xp > 0) await GainExperience(p, Amount(xp), $"Syndicate member {body.Label} defeated");
            }
            if (share.Player == runner) local = Award(runner);
            else share.Player.KillShares.Enqueue(Award);
        }
        return local;
    }

    static Task ActorStance(Player p, uint id, byte stance, string label)
    {
        if (!p.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) || origin.Object.ActorStance == stance)
            return Task.CompletedTask;
        p.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = stance } };
        return SendWorldRecord(p, id, InstanceProtocol.SetStance(id, stance, InstanceProtocol.WorldOrderKey(id), 0xa001),
            $"0x01b5 {label} 0x{id:x} stance {stance}");
    }

    /// <summary>The member's states change: the update, and the instance's copy for whoever enters later.</summary>
    static async Task SetStates(Player player, Live live, SpawnedMonster body, byte component, StateMachineData states, string what)
    {
        uint id = live.Run.Member;
        live.Kneel = states;
        body.States = states;
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
        await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, component, states), $"0x02bc member {what}");
    }

    async Task Run(Player player, Live live, BetrayalRun.Due due)
    {
        var run = live.Run;
        switch (due)
        {
            case BetrayalRun.Due.FinishWalkEmerge:
                if (run.Current == BetrayalRun.Stage.Fight && run.MemberBody is SpawnedMonster emerging && !emerging.Dead)
                {
                    await SetMonsterStateAsync(player, run.Member, emerging,
                        [("post_emerge", live.Reinforcement ? 1 : 2), ("walk_emerge_ended", 1)]);
                    (emerging.BusyUntil, emerging.ScriptHeld, emerging.EntranceGrace) = (AreaTime(player), false, false);
                }
                break;
            case BetrayalRun.Due.Cache:
                await Safehouses.CreateChest(Owner(player) ?? player, run);
                break;
            case BetrayalRun.Due.Medallion:
                await BetrayalRewards.DropLeader(Owner(player) ?? player, run);
                break;
            case BetrayalRun.Due.RemovePortal:
                await RemoveEntrancePortal(player, run);
                run.Portal = 0;
                break;
            case BetrayalRun.Due.RemoveSpawners:
                foreach (uint id in run.Spawners) await SendWorldRemoval(player, id, $"0x02bd assassination portal 0x{id:x}");
                run.Spawners.Clear();
                break;
            case BetrayalRun.Due.Shackles when run.Current == BetrayalRun.Stage.Defeated:
            case BetrayalRun.Due.Interrogate when run.Current == BetrayalRun.Stage.Chosen:
                if (run.MemberBody is SpawnedMonster body && live.Kneel is { } kneel
                    && Monsters.All.ElementAtOrDefault(run.Plan.Member.Variety) is { } variety
                    && variety.ComponentsOrBase.ToList().IndexOf("StateMachine") is int machine and >= 0)
                    await SetStates(player, live, body, (byte)machine,
                        due == BetrayalRun.Due.Shackles ? kneel.Set("shackles", 2) : kneel.Set("interrogate", 1),
                        due == BetrayalRun.Due.Shackles ? "shackles 2" : "interrogate");
                break;
            case BetrayalRun.Due.Reward or BetrayalRun.Due.Unique or BetrayalRun.Due.Currency
                or BetrayalRun.Due.Map or BetrayalRun.Due.Scarabs:
            {
                var dropper = Owner(player) ?? player;
                if (!GameEvents.AllowsLoot(dropper)) break;
                BetrayalReceipts.DropDelivered(player, run.Plan.Member.Row, due);
                var placed = BetrayalRewards.Place(dropper, run, 1, fromChest: false, reward: due);
                if (placed.Count > 0) await BetrayalRewards.Present(dropper, placed);
                break;
            }
            case BetrayalRun.Due.Leave:
                await Leave(player, live);
                break;
        }
    }

    // ---- the choice ----------------------------------------------------------------------------------------------

    static bool AdvanceBoard(Player owner, Live[] all)
    {
        if (all.Any(l => l.Run.Plan.Raid != null)) return false;
        var state = owner.Instance.ContentState;
        if (state.ContainsKey(FailedKey)) return false;
        const string turn = "Betrayal.interrogation.turn";
        int[] rows = [.. all.Where(l => l.Run.Member != 0).Select(l => l.Run.Plan.Member.Row).Distinct()];
        bool needTurn = !state.ContainsKey(turn);
        bool needReveal = rows.Any(r => !state.ContainsKey($"Betrayal.reveal.{r}"));
        if (!needTurn && !needReveal) return false;
        var text = state.GetValueOrDefault("Betrayal.interrogation.pending", "{}");
        // Before the term was saved, existing instances held a list of rows, all with Started = 0.
        var pending = text.StartsWith('[') ? (JsonSerializer.Deserialize<int[]>(text) ?? []).ToDictionary(r => r, _ => 0)
            : JsonSerializer.Deserialize<Dictionary<int, int>>(text) ?? [];
        bool changed = false;
        // The turn, per-member reveals, hosted marker, and receipt flush in one transaction: neither survives a restart
        // alone.
        Saves.Atomically(() =>
        {
            if (state.ContainsKey(FailedKey)) return;
            if (!state.ContainsKey(turn))
            {
                if (!BetrayalBoard.RecordProgress(owner, all[0].Run.Level, all[0].Run.Plan.Job, b =>
                    BetrayalBoard.ClaimProgress(owner, turn) && b.Advance(pending, rows))) return;
                foreach (int r in rows) BetrayalBoard.ClaimProgress(owner, $"Betrayal.reveal.{r}");
                BetrayalReceipts.Record(owner, all[0].Run.Level, all[0].Run.Plan.Job,
                    [.. all.Where(l => l.Run.Member != 0 && l.Run.Current == BetrayalRun.Stage.Defeated
                        && l.Run.Plan.MastermindStage == 0).Select(l => l.Run.Plan.Member.Row)]);
                BetrayalReceipts.Saved(owner);
                changed = true;
                return;
            }
            // Divisions #2 and #3 still reveal encountered/defeated members without advancing prison turns again.
            int[] unrevealed = [.. rows.Where(r => !state.ContainsKey($"Betrayal.reveal.{r}"))];
            if (unrevealed.Length == 0) return;
            bool allKnown = false;
            if (BetrayalBoard.Change(owner, b =>
            {
                if (!b.Reveal(unrevealed)) { allKnown = true; return false; }
                foreach (int r in unrevealed) BetrayalBoard.ClaimProgress(owner, $"Betrayal.reveal.{r}");
                return true;
            }))
                changed = true;
            else if (allKnown)
                foreach (int r in unrevealed) state.TryAdd($"Betrayal.reveal.{r}", "1");
        });
        return changed;
    }

    // ClientStrings 4418–4422 distinguish single uniques/maps from bundles of currency, veils and scarabs.
    internal static (BetrayalRun.Due Reward, int Count) Bargain(Choice choice, int additional) => (choice switch
    {
        Choice.UniqueItem => BetrayalRun.Due.Unique,
        Choice.Currency => BetrayalRun.Due.Currency,
        Choice.Map => BetrayalRun.Due.Map,
        Choice.Scarabs => BetrayalRun.Due.Scarabs,
        _ => BetrayalRun.Due.Reward,
    }, (choice is Choice.UniqueItem or Choice.Map ? 1 : 2) * (1 + Math.Clamp(additional, 0, 10)));

    // Confirmation can stay on screen across a module reload. Bind the displayed offer to the
    // connection and its MakeChoice id, not the transient Live wrapper reconstructed on reload.
    sealed record Pending(uint ChoiceId, BetrayalBoard.Offer Offer);
    static string OfferKey(Player player) => "Betrayal.choice." + player.Id;

    internal async Task CancelInteractions(Player player)
    {
        player.Instance?.ContentState.TryRemove(OfferKey(player), out _);
        BetrayalReceipts.Forget(player);
        ushort junRow = JunWildNpcRow();
        if (junRow != 0)
            await MissionTrackers.ClearTracker(player, junRow, InstanceTimers.TrackerKind.MasterNpc,
                "0x015f clear Betrayal mission tracker");
        if (player.Layout.Id == MastermindArea) await ClearRitual(player);
    }

    /// <summary>Walk up to the MakeChoice. Only the owner's reply, never the walk, commits a choice.</summary>
    public async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (await UseSculpture(player, use, requestedAt)) return true;
        if (use.TargetId == 0 || AllOf(player).FirstOrDefault(l => l.Run.Choice == use.TargetId
            || l.Run.Cache == use.TargetId) is not { } live) return false;
        if (Owner(player) != player)
        {
            // ClientStrings ItemErrorNotTheMapOwner. Keep the response private and independent of the offer.
            if (Current(player)) await Send(player, InstanceChat.ChatLine("You must be the map owner to do this."),
                "0x0017 Betrayal interaction requires owner");
            return true;
        }
        bool cache = live.Run.Cache == use.TargetId;
        if (!cache && live.Run.Plan.MastermindStage == 0 && !player.Character.LeagueQuestFlags.Contains(JunTutorialCompleteLeagueFlag) && Investigation.RegisterJun(player))
        {
            await PlayerOf(player).Tell("Speak to Jun about the Investigation first.");
            return true;
        }
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)) return true;
        var run = live.Run;
        // The MakeChoice's own cell, stored when it was created: the member's walk was stopped at the kneel, but
        // its last position still drifts between ticks, and the choice is where it was put, not where the member is.
        var at = (cache ? run.Plan.RewardCell : run.ChoiceCell) ?? run.Plan.MemberCell;
        int reach = cache ? RewardReach(run.Plan.Member, LeagueFor(player).HardMode) : ChoiceReach;
        if (!cache && run.Current != BetrayalRun.Stage.Defeated || !TryBeginObjectWalk(player, requestedAt, at.X, at.Y, reach, out var walk))
            return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await live.Gate.WaitAsync();
        try
        {
            // Re-read under the gate: the choice may have been used or removed since the check above.
            if (use.TargetId != (cache ? run.Cache : run.Choice)) return true;
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), at, reach)
                || !cache && run.Current != BetrayalRun.Stage.Defeated) return true;
            var all = AllOf(player);
            if (Owner(player) != player || !all.Contains(live) || player.Instance.ContentState.ContainsKey(FailedKey) || !all.All(Settled)) return true;
            if (cache)
            {
                if (GameEvents.AllowsLoot(player)) await Safehouses.OpenChest(player, run, () => Persist(player, live));
                return true;
            }
            if (run.Plan.MastermindStage == 2)
            {
                await ExecuteMastermind(player, live, all);
                return true;
            }
            AdvanceBoard(player, all);
            var board = BetrayalBoard.Load(player);
            if (!CheckRaidClaim(player, run, board)) return true;
            var remaining = all.Where(l => l.Run.Current == BetrayalRun.Stage.Defeated).Select(l => l.Run.Plan.Member.Row);
            int row = run.Plan.Member.Row;
            var offer = run.Plan.Raid is { } raid
                ? raid.Leader == row
                    ? new BetrayalBoard.Offer(board.Revision, row, raid.Job, Choice.ExecuteSafehouse) : null
                : board.Propose(row, run.Plan.Job, remaining, new Random(unchecked((int)player.Seed ^ row * 7919)), run.Level,
                    MapModsOf(player)?.Get(Stat.MapBetrayalItemRewardOptionChancePlusPct) ?? 0);
            if (offer == null && run.Plan.Raid == null && !board.Free(row))
            {
                // Another area already imprisoned or replaced this member. Retire the old
                // interaction without paying out, advancing turns again or changing the new roster.
                BetrayalReceipts.Commit(player, row);
                BetrayalReceipts.Saved(player);
                if (run.Choose(Departure.Release, now)) await Choose(player, live, Departure.Release);
                return true;
            }
            if (offer == null || !await Investigation.Show(player, board) || !Current(player)
                || player.PlayerLife == 0 || !PlayerActionCurrent(player, action)) return true;
            BetrayalReceipts.Forget(player);
            player.Instance.ContentState[OfferKey(player)] = JsonSerializer.Serialize(new Pending(run.Choice, offer), Json);
            await Send(player, Investigation.ChoicePacket(offer), $"0x0248 Syndicate member {row} offers {offer.Action}");
        }
        finally
        {
            Persist(player, live);
            live.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    public async Task<bool> Reply(Player player, byte[] bytes)
    {
        if (await BetrayalReceipts.Reply(player, bytes)) return true;
        string key = OfferKey(player);
        if (player.Instance?.ContentState is not { } state || !state.TryGetValue(key, out string? saved)
            || JsonSerializer.Deserialize<Pending>(saved, Json) is not { ChoiceId: > 0 } pending
            || Investigation.Reply(bytes, pending.Offer) is not { } choice
            || AllOf(player).FirstOrDefault(l => l.Run.Choice == pending.ChoiceId) is not { } live) return true;
        await live.Gate.WaitAsync();
        try
        {
            var run = live.Run;
            if (run.Choice != pending.ChoiceId || run.Plan.Member.Row != pending.Offer.Row
                || !Current(player) || player.PlayerLife == 0 || InGracePeriod(player) || Owner(player) != player
                || !AllOf(player).Contains(live) || run.Current != BetrayalRun.Stage.Defeated
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), run.ChoiceCell ?? run.Plan.MemberCell, ChoiceReach)
                || !state.TryRemove(new KeyValuePair<string, string>(key, saved))) return true;
            var mods = MapModsOf(player);
            // An Atlas invitation consumes its own discovery on entry. The instance's
            // choice gate owns this execution, not a claim on Jun's Investigation.
            if (run.Plan.Raid is { Invited: true } invitation)
            {
                if (choice != Choice.ExecuteSafehouse || invitation.Leader != run.Plan.Member.Row) return true;
            }
            else if (run.Plan.Raid is { } raid)
            {
                if (choice != Choice.ExecuteSafehouse) return true;
                if (!BetrayalBoard.Change(player, board => pending.Offer.Revision == board.Revision && board.Finish(raid)))
                {
                    CheckRaidClaim(player, run);
                    return true;
                }
            }
            else
            {
                BetrayalReceipts.PendingDrop? drop = null;
                if (choice is >= Choice.UniqueItem and <= Choice.Scarabs)
                {
                    var (reward, count) = Bargain(choice, mods?.Get(Stat.MapBetrayalItemRewardsDropXAdditionalTimes) ?? 0);
                    drop = new(pending.Offer.Row, reward, count, run.Level,
                        Math.Clamp(mods?.Get(Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod) ?? 0, 0, 100));
                }
                // The choice leaves the receipt in the save that applies it, so a restart cannot offer it twice.
                bool applied = Saves.Atomically(() =>
                {
                    if (!BetrayalBoard.RecordProgress(player, run.Level, Job.Unassigned, board =>
                        board.Apply(pending.Offer, choice, id => mods?.Get(id) ?? 0,
                            new Random(unchecked((int)player.Seed ^ pending.Offer.Row * 7919))))) return false;
                    BetrayalReceipts.Commit(player, drop, choice == Choice.RemoveOther
                        ? [pending.Offer.Row, pending.Offer.Other] : [pending.Offer.Row]);
                    BetrayalReceipts.Saved(player);
                    return true;
                });
                if (!applied) return true;
            }
            var departure = (Departure)ClientTables.Table("BetrayalChoiceActions")[(int)choice].Int("BetrayalChoicesKey");
            if (run.Choose(departure, AreaTime(player)))
            {
                Console.WriteLine($"[betrayal] 0x0249 {run.Plan.Member.Id} {bytes[3]}/{bytes[4]} committed {choice}");
                // The native choice pauses the area. Publish item creates on the first running frame, like the
                // member's departure, so the client gets them after resuming. The run snapshot keeps the timers.
                if (choice is >= Choice.UniqueItem and <= Choice.Scarabs)
                {
                    var (reward, count) = Bargain(choice, mods?.Get(Stat.MapBetrayalItemRewardsDropXAdditionalTimes) ?? 0);
                    for (int i = 0; i < count; i++) run.After(1, reward);
                }
                if (run.Plan.Raid != null)
                {
                    run.After(1, BetrayalRun.Due.Medallion);
                    run.After(1, BetrayalRun.Due.Cache);
                    foreach (var defender in AllOf(player).Where(l => l.Reinforcement))
                    {
                        await defender.Gate.WaitAsync();
                        try
                        {
                            if (defender.Run.Choose(Departure.Release, AreaTime(player)))
                                defender.Run.After(1, BetrayalRun.Due.Cache);
                        }
                        finally { Persist(player, defender); defender.Gate.Release(); }
                    }
                }
                // Arm both departures before either write. A disconnect cannot leave the
                // betrayed member waiting for a choice after they have left the roster.
                if (choice == Choice.RemoveOther
                    && AllOf(player).FirstOrDefault(l => l.Run.Plan.Member.Row == pending.Offer.Other) is { } removed)
                {
                    await removed.Gate.WaitAsync();
                    try
                    {
                        if (removed.Run.Choose(Departure.Release, AreaTime(player)))
                            await Choose(player, removed, Departure.Release);
                    }
                    finally { Persist(player, removed); removed.Gate.Release(); }
                }
                await Choose(player, live, departure);
                var board = BetrayalBoard.Load(player);
                await Investigation.Progress(player, board, safehouseCleared: run.Plan.Raid != null);
                await Investigation.Show(player, board);
            }
        }
        finally
        {
            Persist(player, live);
            live.Gate.Release();
        }
        return true;
    }

    // The execution's six-second assassinated_01 precedes retrieve_corpse_01 (9 s, Tora 6.666 s).
    // Use absolute area time so reloads keep both clips without serializing every frame.
    async Task AdvanceExecution(Player player, Live live, double elapsed)
    {
        if (elapsed < 6) return;
        var run = live.Run;
        if (elapsed >= 6 + (run.Plan.Member.Id == "Tora" ? 6.666 : 9))
        {
            await Leave(player, live);
            return;
        }
        if (run.MemberBody is not SpawnedMonster member || live.Kneel is not { } states
            || member.Variety?.StateMachineComponentIndex is not (int machine and >= 0)
            || !states.TryGet("retrieve_corpse", out int active) || active != 0) return;
        await SetStates(player, live, member, (byte)machine, states.Set("retrieve_corpse", 1), "retrieve corpse");
        Persist(player, live);
    }

    static int LifeComponent(BetrayalRun run) =>
        Monsters.All.ElementAtOrDefault(run.Plan.Member.Variety)?.ComponentsOrBase.ToList().IndexOf("Life") ?? -1;

    // AddMonsterCreate uses the live actor's kneel floor even when the departure has
    // already sent Life 00. Apply it only to the new viewer, after that create.
    static void ShowDeparture(Player player, BetrayalRun run)
    {
        var instance = player.Instance;
        uint id = run.Member;
        if (id == 0 || run.Current != BetrayalRun.Stage.Chosen || run.Plan.MastermindStage != 0
            || instance.World.MonsterOrigins.GetValueOrDefault(id)?.Object.Life != 0) return;
        player.Frames.AfterFirstFrame(player, () =>
        {
            if (Current(player) && ReferenceEquals(player.Instance, instance) && !instance.ContentState.ContainsKey(FailedKey)
                && instance.World.MonsterOrigins.ContainsKey(id) && player.Area.Monsters.ContainsKey(id)
                && LifeComponent(run) is int life and >= 0)
                player.Area.Delta.Add(id, InstanceEntities.ComponentUpdate(id, (byte)life, [0]), "0x02bc member Life 00 on entry", only: player);
        });
    }

    async Task Choose(Player player, Live live, Departure choice)
    {
        var run = live.Run;
        var plan = run.Plan;
        // Persist the result before a stance or Life update can lose its connection.
        int life = choice is Departure.Interrogate or Departure.Execute ? LifeComponent(run) : -1;
        if (life >= 0 && player.Instance.World.MonsterOrigins.TryGetValue(run.Member, out var origin))
            player.Instance.World.MonsterOrigins[run.Member] = origin with { Object = origin.Object with { Life = 0 } };
        if (choice == Departure.Interrogate && !live.Reinforcement && plan.Job == Job.Fortification && MapRunOf(player) == null
            && !player.Character.LeagueQuestFlags.Contains(CampaignCompleteLeagueFlag))
            await Investigation.Mark(player, Investigation.FirstFortInterrogated);
        if (choice != Departure.Interrogate && run.MemberBody is SpawnedMonster target
            && target.Variety?.StateMachineComponentIndex is int machine and >= 0 && live.Kneel is { } states)
        {
            if (states.TryGet("shackles", out int shackles) && shackles is 1 or 2)
                states = states.Set("shackles", 3);
            if (choice == Departure.Execute) states = states.Set("executed", 1);
            if (choice == Departure.Bargain) states = states.Set("bargain", 1);
            if (!ReferenceEquals(states, live.Kneel))
                await SetStates(player, live, target, (byte)machine, states, choice.ToString());
        }
        if (life >= 0)
            await SendWorldRecord(player, run.Member, InstanceEntities.ComponentUpdate(run.Member, (byte)life, [0]), "0x02bc member Life 00");
        await RetireChoice(player, run);
        if (choice == Departure.Interrogate)
        {
            await SayMember(player, live, CueInterrogated, "interrogated");
            if (!live.Reinforcement) await SayJun(player, JunInterrogateAudio, "interrogate");
        }
        await CompleteChoices(player, plan);
    }

    static async Task RetireChoice(Player player, BetrayalRun run)
    {
        if (!Current(player)) return;
        await SendWorldRemoval(player, run.Choice, $"0x02bd MakeChoice 0x{run.Choice:x}");
        run.Choice = 0;
    }

    async Task CompleteChoices(Player player, BetrayalPlan.Plan plan)
    {
        if (MissionComplete(AllOf(player)))
        {
            if (AllOf(player).FirstOrDefault()?.Run is { } run)
                await EnsureResearchExitPortal(player, run);
            var owner = Owner(player);
            if (owner != null)
            {
                await MissionTracker(owner, plan, true, false, true, AllScheduledOf(player));
                BetrayalReceipts.Settled(owner);
            }
            foreach (var member in Clients(player))
            {
                if (member != owner)
                {
                    if (plan.Raid != null) await Investigation.Mark(member, Investigation.LeaderIntelligence);
                    else await Investigation.MarkField(member, plan.Job);
                }
                if (ClientHasQuestFlag(member, ChoicesReadyFlag))
                    await SetQuestFlags(member, [ChoicesReadyFlag], on: false);
                if (!ClientHasQuestFlag(member, CompleteFlag))
                    await SetQuestFlags(member, [CompleteFlag]);
            }
        }
    }

    /// <summary>The mission ends: the member leaves the fight without dying (it is taken out of the area's monsters), and it,
    /// Jun and the carts are removed together [capture 1/1]. The guards stay, as part of the area.</summary>
    async Task Leave(Player player, Live live, bool retreat = false)
    {
        var run = live.Run;
        if (!(retreat ? run.WithdrawReinforcement() : run.Advance(BetrayalRun.Stage.Chosen))) return;
        await RemoveDeparting(player, run);
        if (retreat) await RemoveEntrancePortal(player, run);
    }

    static async Task RemoveDeparting(Player player, BetrayalRun run, bool failed = false)
    {
        if (run.Member != 0)
        {
            await StopVaganSwordTornadoes(player, run.Member);
            await CloseTalk(player, run.Member, run.Plan.Member.Id);
            using (ProjectileMutation(player))
            {
                if (player.Area.Monsters.Remove(run.Member, out var member))
                {
                    player.Area.MonstersVersion++;
                    member.Dead = true;
                    member.Life = 0;
                    member.ActionGeneration++;
                }
            }
            player.Instance.World.MonsterOrigins.TryRemove(run.Member, out _);
            await SendWorldRemoval(player, run.Member, $"0x02bd member 0x{run.Member:x} leaves");
            // Only a successful departure keeps its member id for MissionComplete.
            if (failed)
            {
                run.Member = 0;
                run.MemberBody = null;
            }
        }
        if (run.Jun != 0 && (run.Plan.MastermindStage == 1 || run.Plan.Raid != null))
        {
            await LeaveEntrance(player, run.Jun);
            run.Jun = 0;
        }
        else if (run.Jun != 0)
        {
            await CloseTalk(player, run.Jun, "Jun");
            await SendWorldRecord(player, run.Jun, InstanceEntities.HideMinimapIcon(run.Jun, 5), $"0x02bc hide Jun 0x{run.Jun:x} minimap icon");
            await SendWorldRemoval(player, run.Jun, $"0x02bd Jun 0x{run.Jun:x} leaves");
            // Reset at once: without this a second Leave (or a Start that already removed him) would issue a
            // duplicate SendWorldRemoval for the same id (review #1379 point 2).
            run.Jun = 0;
        }
        // If a send fails, only the unsent ids should survive in the next snapshot.
        while (run.Carts.Count != 0)
        {
            uint cart = run.Carts[0];
            await SendWorldRemoval(player, cart, $"0x02bd cart 0x{cart:x}");
            run.Carts.RemoveAt(0);
        }
        while (run.Spawners.Count != 0)
        {
            uint spawner = run.Spawners[0];
            await SendWorldRemoval(player, spawner, $"0x02bd assassination portal 0x{spawner:x}");
            run.Spawners.RemoveAt(0);
        }
    }

    static async Task RemoveEntrancePortal(Player player, BetrayalRun run)
    {
        if (run.Portal == 0) return;
        uint portal = run.Portal;
        run.Portal = 0;
        await SendWorldRemoval(player, portal, $"0x02bd entrance portal 0x{portal:x}");
    }

    // ---- the kills -----------------------------------------------------------------------------------------------

    /// <summary>A kill (GameEvents.Kill, the character's or a minion's) of the member while it fights: the floor of its life
    /// keeps it from dying, so this is only a kill that went around the floor; the mission goes on to its MakeChoice where it
    /// died. The messages go after the kill's commit.</summary>
    public void Killed(KillContext kill)
    {
        if (kill.Monster.Variety?.Row == SyndicateBanner.Variety)
        {
            kill.Later(() => SetMonsterStateAsync(kill.Player, kill.Monster.ObjectId, kill.Monster, "banner_state", 2));
            return;
        }
        if (kill.Monster.Variety?.Id is Wall or Wall + "Safehouse")
        {
            kill.Later(() => OpenWall(kill.Player, kill.Monster.ObjectId));
            return;
        }
        if (AllOf(kill.Player).FirstOrDefault(l => ReferenceEquals(l.Run.MemberBody, kill.Monster)) is not { } live
            || live.Run.Plan.MastermindStage > 0 || live.Run.MemberBody is not SpawnedMonster body) return;
        kill.Later(async () =>
        {
            await live.Gate.WaitAsync();
            try
            {
                if (!kill.Player.Instance.ContentState.ContainsKey(FailedKey) && live.Run.Advance(BetrayalRun.Stage.Fight))
                    await Defeat(kill.Player, live, body);
            }
            finally { Persist(kill.Player, live); live.Gate.Release(); }
        });
    }
}

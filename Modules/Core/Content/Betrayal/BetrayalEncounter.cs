using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Jun's Betrayal mission in an area instance: Jun and the mission stand from the area's population (the Transportation's
/// carts and guards, or the Intervention's ruleset), the member comes out when a character is close, kneels at the floor of
/// its life by a MakeChoice, and once the choice is made leaves with Jun and the carts. The mission belongs to the instance
/// (<see cref="BetrayalRun"/>): every player in it sees and drives the same one, and it ends with the instance, not with a
/// player leaving.
/// </summary>
public sealed class BetrayalEncounter
{
    /// <summary>The mission starts when a living character is this close to its spot, in cells [ESTIMATE: the official capture
    /// shows the start but not where the character stood when it came].</summary>
    public const int StartDistance = 55;

    /// <summary>The member does not die: a hit that would kill it stops at this much of its life and it kneels instead.</summary>
    public const int KneelLifePercent = 1;

    /// <summary>How close a character walks to the MakeChoice to use it (its Positioned object_size).</summary>
    public const int ChoiceReach = 3;
    public const string StartedFlag = "BetrayalEncounterStarted";
    public const string ChoicesReadyFlag = "BetrayalChoicesReady";
    public const string CompleteFlag = "BetrayalEncounterComplete";
    /// <summary>LeagueQuestFlags 592: Jun's tutorial done. Town Jun's "Invite to Hideout" (NPCTalk 1891) and her later talk
    /// rows require it. Retail sets it through MasterNinjaCop's Investigation (NPCTalk 1916/1918,
    /// <c>DispatchRulesetEvent( jun_tutorial_complete)</c>), which needs the Syndicate board; until that exists, the first
    /// completed mission sets it.</summary>
    public const int JunTutorialCompleteLeagueFlag = 592;

    public const string FailedFlag = "BetrayalEncounterFailed";

    /// <summary>The member's states at the kneel [capture 4/4]: defeated 1 (the client stops targeting it), post_emerge 3,
    /// walk_emerge_ended 1, stasis −1; a non-Transportation member is also put in shackles 1.</summary>
    static readonly (string Name, int Value)[] KneelStates =
        [("betrayal_target", 1), ("defeated", 1), ("post_emerge", 3), ("walk_emerge_ended", 1), ("stasis", -1)];

    internal sealed class Live(BetrayalRun run)
    {
        public readonly BetrayalRun Run = run;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public StateMachineData? Kneel;
        public bool Reinforcement;
        public Saved? Snapshot;
        public int FailurePending;
    }

    internal sealed record Saved(BetrayalRun.Snapshot Run, bool Reinforcement,
        [property: JsonConverter(typeof(SavedMonster.StateMachineSnapshotConverter))] StateMachineData? Kneel, bool FailurePending = false);
    const string SaveKey = "Betrayal.encounter.v1";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    void Persist(Player player, Live live)
    {
        live.Snapshot = new(live.Run.Save(), live.Reinforcement, live.Kneel, Volatile.Read(ref live.FailurePending) != 0);
        if (!lives.TryGetValue(player.Instance, out var all)) return;
        lock (all) player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(all.Select(l => l.Snapshot).OfType<Saved>().ToArray(), Json);
    }

    readonly ConditionalWeakTable<InstanceState, List<Live>> lives = new();

    /// <summary>Drops the module's state (module unload); the instance's monsters stay as the area's own.</summary>
    public void Clear()
    {
        joiningConvoys.Clear();
        lives.Clear();
    }

    Live[] AllOf(Player player)
    {
        if (player.Instance is not { } instance) return [];
        if (!lives.TryGetValue(instance, out var all))
        {
            if (!instance.ContentState.TryGetValue(SaveKey, out var text)) return [];
            all = lives.GetValue(instance, _ => [.. (JsonSerializer.Deserialize<Saved[]>(text, Json) ?? []).Select(s =>
                new Live(BetrayalRun.Restore(s.Run))
                { Reinforcement = s.Reinforcement, Kneel = s.Kneel, Snapshot = s, FailurePending = s.FailurePending ? 1 : 0 })]);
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
                if (live.Run.Current != BetrayalRun.Stage.Done && live.Run.Member != 0 && (live.Run.MemberBody is not SpawnedMonster bound
                    || !player.Area.Monsters.TryGetValue(live.Run.Member, out var current) || !ReferenceEquals(bound, current)))
                {
                    var run = live.Run;
                    var anchor = run.ChoiceCell ?? run.Plan.MemberCell;
                    var match = player.Area.Monsters
                        .Where(p => !used.Contains(p.Key) && !p.Value.Dead && p.Value.Variety?.Row == run.Plan.Member.Variety)
                        .OrderByDescending(p => p.Key == run.Member)
                        .ThenBy(p => Distance(p.Value.Walk.Position(AreaTime(player)), anchor))
                        .FirstOrDefault();
                    if (match.Value is not { } body) continue;
                    used.Add(match.Key);
                    run.Member = match.Key; run.MemberBody = body;
                    body.LifePhases = new LifePhaseGate([KneelLifePercent]);
                    if (run.Current >= BetrayalRun.Stage.Defeated)
                    {
                        body.ScriptHeld = true; body.Aggro = false; body.BusyUntil = double.PositiveInfinity;
                        body.TemporaryAllyUntil = double.PositiveInfinity;
                        body.LifePhases.Begin(body.Life, body.MaxLife);
                    }
                }
        }
        return snapshot;
    }

    // ChoiceCell survives removal of the actor and its choice. A failed spawn also reaches Done but never offered one.
    static bool MissionComplete(Live[] all) => all.All(l => !l.Run.Failed && l.Run.Current >= BetrayalRun.Stage.Chosen)
        && all.Any(l => l.Run.ChoiceCell is not null);

    static bool DefendersDown(Live[] all) => all.All(l => !l.Run.Failed && l.Run.Current >= BetrayalRun.Stage.Defeated);

    static bool CanChoose(Live[] all) => all.Any(l => l.Run.Current == BetrayalRun.Stage.Defeated)
        && (all[0].Run.Plan.Job is not (Job.Transportation or Job.Intervention) || DefendersDown(all));

    static byte? RulesetPayload(Live[] all)
    {
        if (all.Any(l => l.Run.Failed)) return null;
        byte? idle = null;
        foreach (var live in all)
            if (live.Run.RulesetPayload is { } payload)
            {
                if (payload == 1) return 1;
                idle = payload;
            }
        return idle;
    }
    static Player? Owner(Player player) => Clients(player).FirstOrDefault(p => string.Equals(CharacterName(p),
        MapRunOf(player)?.Owner ?? CharacterName(player), StringComparison.OrdinalIgnoreCase));

    // Relationship-dependent baseline odds are not in the client tables; 40% is server calibration.
    public static bool Reinforcements(int increasedChance, Random rng) =>
        rng.NextDouble() < Math.Clamp(0.4 * Math.Max(0L, 100L + increasedChance) / 100, 0, 1);

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static List<Player> Clients(Player player) => [.. player.Instance.PlayersExcept(player.Id).Prepend(player)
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

    static async Task SayMember(Player player, Live live, int cue, string label, int? partnerRow = null)
    {
        var run = live.Run;
        if (PickDialogue(run.Plan.Member.Row, cue, run.Plan.Job, partnerRow) is not var (npcRow, audioRow)) return;
        foreach (var member in Clients(player))
            await Send(member, InstanceNpcs.TextAudio(run.Member, npcRow, audioRow),
                $"0x01c7 {run.Plan.Member.Id} {label} (NPCs {npcRow}, NPCTextAudio {audioRow})");
    }

    static async Task CloseTalk(Player player, uint entityId, string who)
    {
        if (entityId == 0) return;
        foreach (var member in Clients(player))
        {
            if (member.TalkingTo != entityId) continue;
            member.TalkingTo = 0;
            member.InNpcTalk = false;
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
        if (!AllowsRandomLeagueEncounters(player) || player.Instance is not { } instance || layout.Walkable is not { } walkable || lives.TryGetValue(instance, out _)) return;
        var rng = new Random(area.Seed ^ 0x4a756e21);
        Job? plannedJob = null;
        if (instance.KeptAreaStats is { } stats && stats.TryGetValue(Stat.BetrayalJobIndex, out int mask))
        {
            if (mask == 0) return;
            var jobs = Enum.GetValues<Job>().Where(job => (BetrayalPlan.JobBit(job) & mask) != 0).ToArray();
            if (jobs.Length == 0) return;
            plannedJob = mask == -1 ? Job.Fortification : jobs[rng.Next(jobs.Length)];
        }
        else if (!BetrayalPlan.Rolled(layout.Id, AreaLeagueStats(player), MapDevices.IsMapArea(layout.Hash), rng,
            LeagueFor(player).HardMode, BetrayalPlan.ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")))) return;
        if (Members.Count == 0) return;
        var owner = Owner(player) ?? player;
        var board = BetrayalRanks.Read(WorldOf(owner).CharacterData.Get(BetrayalRanks.SaveKey));
        instance.ContentState["Betrayal.interrogation.pending"] = JsonSerializer.Serialize(board.Where(p => p.Value.Turns > 0).Select(p => p.Key).ToArray());
        if ((BetrayalPlan.Pick(board, rng, plannedJob) ?? BetrayalPlan.Pick(board, rng)) is not { } member) return;
        bool Floor(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 0);
        var taken = area.Taken.ToList();
        var arrival = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, (layout.SpawnX, layout.SpawnY));
        var plan = BetrayalPlan.PlaceTerrain(member, layout.Level, Floor);
        if (plan is null && member.Job is (Job.Fortification or Job.Research))
        {
            // Native features can fail placement for some seeds. Still run an encounter the map can host.
            if (BetrayalPlan.Pick(board, rng) is not { } fallback) return;
            member = fallback;
        }
        for (int tries = 0; tries < 8 && plan is null; tries++)
        {
            if (AreaPopulation.EncounterSpot(area, taken, rng)
                is not { } spot) break;
            taken.Add(spot);
            if (arrival is not null && !arrival[spot.Y * layout.GridW + spot.X]) continue;
            plan = BetrayalPlan.Place(member, spot, Floor, rng);
        }
        if (plan is null) return;
        var run = new BetrayalRun(plan, area.Level);
        var live = new Live(run);
        lives.AddOrUpdate(instance, [live]);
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
        Persist(player, live);
        // No ruleset broadcast here: at population time only the entering player is in the instance, and that player
        // already gets the ruleset row from EnterMessages (0x001f) and its data from Entered (0x02c9) on this same
        // entry, so broadcasting either would send it twice (review #1379 point 4).
        Console.WriteLine($"[betrayal] {layout.Id}: {plan.Job} with {member.Id} at ({plan.Spot.X}, {plan.Spot.Y}), level {area.Level}");
    }

    // ---- the players ---------------------------------------------------------------------------------------------

    /// <summary>The ruleset row for an entering client before the area's objects (GameEvents.EnterMessages).</summary>
    public IEnumerable<(string Log, byte[] Message)> EnterMessages(Player player) =>
        RulesetPayload(AllOf(player)) is not null && AssassinationRules is { } row
            ? [($"0x001f ruleset JobAssassinationRules (row {row})", InstanceProtocol.AddRuleset(row))] : [];

    /// <summary>A player entered (a party member, a re-entry through a portal or after a death): the ruleset's current data.
    /// Jun, the carts, the member and its MakeChoice come with the area's objects and monsters.</summary>
    public async Task Entered(Player player)
    {
        var all = AllOf(player);
        if (RulesetPayload(all) is { } payload && AssassinationRules is { } row)
            await Send(player, InstanceRulesets.Data(row, [payload]), $"0x02c9 JobAssassinationRules {payload}");
        if (all.Length == 0) return;
        // AreaObjectRecords replays the carts after PlayerEntered, including a stopped convoy's final
        // position. Only a moving convoy needs a correction for the elapsed part of its journey.
        foreach (var live in all)
            // The leader can already be kneeling while a reinforcement still defends the carts.
            if (live.Run.TransportState() is { Travel.StoppedAt: null })
                joiningConvoys.AddOrUpdate(player, live.Run);
        List<string>? flags = null;
        if (all.Any(l => l.Run.Failed))
        {
            if (!ClientHasQuestFlag(player, FailedFlag)) await SetQuestFlags(player, [FailedFlag]);
            return;
        }
        if (all.Any(l => l.Run.Current >= BetrayalRun.Stage.Fight) && !ClientHasQuestFlag(player, StartedFlag))
            (flags ??= []).Add(StartedFlag);
        if (CanChoose(all) && !ClientHasQuestFlag(player, ChoicesReadyFlag))
            (flags ??= []).Add(ChoicesReadyFlag);
        bool complete = MissionComplete(all);
        if (complete && !ClientHasQuestFlag(player, CompleteFlag))
            (flags ??= []).Add(CompleteFlag);
        if (flags is not null) await SetQuestFlags(player, flags);
        // A member who was away when the last choice was made (dead, in town) still gets Jun's hideout invite.
        if (complete && !player.Character.LeagueQuestFlags.Contains(JunTutorialCompleteLeagueFlag))
            await SetLeagueQuestFlags(player, [JunTutorialCompleteLeagueFlag]);
    }

    // ---- the tick ------------------------------------------------------------------------------------------------

    /// <summary>Whether the instance has a mission still to advance.</summary>
    public bool Has(Player player) => AllOf(player).Any(l => l.Run.Current != BetrayalRun.Stage.Done || Volatile.Read(ref l.FailurePending) != 0);

    public bool IsActivePause(Player player) => AllOf(player).Any(l => l.Run.Current == BetrayalRun.Stage.Fight);

    readonly ConditionalWeakTable<Player, BetrayalRun> joiningConvoys = new();

    /// <summary>One tick of the mission, by the connection that steps the area's monsters: what is due, the start when a
    /// character comes close, and the kneel when the member is brought down.</summary>
    public async Task Advance(Player player, double seconds)
    {
        if (!Current(player)) return;
        // On the first area tick the join snapshot has queued the carts. Append the correction for
        // this viewer only so it follows the create and never resets another player's journey.
        if (joiningConvoys.Remove(player, out var convoy) && convoy.TransportState() is { Travel.StoppedAt: null })
            await PublishTransport(player, convoy, replay: true);
        if (!IsMonsterRunner(player)) return;
        var group = AllOf(player);
        foreach (var live in group)
        {
            await AdvanceOne(player, live, seconds);
            if (live.Run.Failed) return;
        }
        // Resolve every defender's kneel on the arrival frame before deciding whether the carts escaped.
        if (group is [var leader, ..] && leader.Run.TransportState() is { Fraction: >= 1, Travel.StoppedAt: null }
            && await leader.Gate.WaitAsync(0))
        {
            try
            {
                if (leader.Run.TransportState() is { Travel.StoppedAt: null } && !DefendersDown(group))
                    await Fail(player, leader);
            }
            finally { leader.Gate.Release(); }
        }
    }

    async Task AdvanceOne(Player player, Live live, double seconds)
    {
        if (!await live.Gate.WaitAsync(0)) return;
        var before = live.Run.Current;
        var hadTimers = live.Run.HasTimers;
        try
        {
            var run = live.Run;
            if (await FinishPendingFailure(player, live)) return;
            foreach (var due in run.Step(seconds)) await Run(player, live, due);
            switch (run.Current)
            {
                case BetrayalRun.Stage.Waiting:
                    double now = AreaTime(player);
                    if (Clients(player).Any(c => CanStart(c, run.Plan, now))
                        && run.Advance(BetrayalRun.Stage.Waiting))
                        await Start(player, live);
                    break;
                case BetrayalRun.Stage.Fight:
                    if (run.MemberBody is SpawnedMonster body
                        && (body.Dead || body.Life == 0 || body.LifePhases is { } phases && phases.Begin(body.Life, body.MaxLife))
                        && run.Advance(BetrayalRun.Stage.Fight))
                        await Defeat(player, live, body);
                    break;
            }
        }
        finally
        {
            if (hadTimers || before != live.Run.Current) Persist(player, live);
            live.Gate.Release();
        }
    }

    static bool CanStart(Player player, BetrayalPlan.Plan plan, double now)
    {
        if (player.PlayerLife <= 0) return false;
        var at = player.Walk.Position(now);
        if (plan.ActivationCell is not { } arrival) return Distance(at, plan.Spot) <= StartDistance;
        return Distance(at, arrival) <= StartDistance && player.Layout.Level is { } level
            && level.Records.Any(r => r.FeatureRow == LaboratoryFeature
                && at.X >= r.X * 23 && at.Y >= r.Y * 23 && at.X < (r.X + r.W) * 23 && at.Y < (r.Y + r.H) * 23);
    }

    /// <summary>The member comes out at the first cart (or the spot): Jun leaves, the Intervention's ruleset goes active, the
    /// entrance portal opens under the member and the assassination portals around it.</summary>
    async Task Start(Player player, Live live)
    {
        var run = live.Run;
        var plan = run.Plan;
        var instance = player.Instance;
        if (run.Jun != 0)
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
            var arrivalLine = (plan.Job switch
            {
                Job.Transportation => JunArrivalCartAudio,
                Job.Intervention => JunArrivalInterventionAudio,
                _ => null,
            }) ?? JunGenericIntroAudio;
            await SayJun(player, arrivalLine, $"arrival ({plan.Job})");
        }
        var cell = plan.MemberCell;
        if (Monsters.All.ElementAtOrDefault(plan.Member.Variety) is { Supported: true } variety)
        {
            int moreLife = MoreLife(run.Level);
            var lifeMods = moreLife == 0 ? null : new MonsterModSet([], [],
                new MonsterModEffects(new Dictionary<uint, int> { [MonsterModCatalog.EncounterLifeStat] = moreLife }));
            uint id = await SpawnMonster(player, variety, run.Level, MonsterRarity.Unique, cell.X, cell.Y, rotation: (float)plan.MemberRotation,
                owned: (_, m) => m.LifePhases = new LifePhaseGate([KneelLifePercent]), extraMods: lifeMods);
            if (id != 0 && player.Area.Monsters.TryGetValue(id, out var body))
            {
                run.Member = id;
                run.MemberBody = body;
                if (live.Reinforcement)
                {
                    int? primaryRow = AllOf(player).FirstOrDefault(l => !l.Reinforcement)?.Run.Plan.Member.Row;
                    await SayMember(player, live, CueReinforcementArrive, "reinforcement arrives", primaryRow);
                }
                else
                {
                    await SayMember(player, live, CueStartFight, $"starts fight ({plan.Job})");
                }
            }
        }
        if (!live.Reinforcement && run.Member != 0 && lives.TryGetValue(instance, out var mission))
        {
            var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ 0x5245494e);
            if (Reinforcements(MapModsOf(player)?.Get(Stat.MapBetrayalSecondaryTargetAmountPlusPct) ?? 0, rng))
            {
                var owner = Owner(player) ?? player;
                var board = BetrayalRanks.Read(WorldOf(owner).CharacterData.Get(BetrayalRanks.SaveKey));
                var pool = Targets.Where(m => m.Row != plan.Member.Row && BetrayalRanks.Of(board, m).Turns == 0
                    && Monsters.Find(m.Variety.ToString()) is { Supported: true })
                    .Select(m => m with { Rank = BetrayalRanks.Of(board, m).Rank }).OrderBy(_ => rng.Next()).Take(rng.Next(1, 3));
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
                        await Start(player, companion);
                        Persist(player, companion);
                    }
                    finally { companion.Gate.Release(); }
                }
            }
        }
        if (run.Member == 0)
        {
            Console.WriteLine($"[betrayal] {plan.Member.Id} (variety {plan.Member.Variety}) cannot be written; the mission ends");
            if (!live.Reinforcement && plan.Job is (Job.Intervention or Job.Transportation))
            {
                await Fail(player, live);
                return;
            }
            run.Advance(BetrayalRun.Stage.Fight);
            run.Advance(BetrayalRun.Stage.Defeated);
            // No Advance(Chosen) here: Leave performs the Chosen -> Done transition, and advancing past it first
            // would make Leave return at once with the carts stranded (review #1379 point 2).
            await Leave(player, live);
            return;
        }
        if (!live.Reinforcement && plan.Job == Job.Transportation) await StartTransport(player, run);
        if (plan.Job is Job.Fortification or Job.Research) return;
        // A server object, not a monster: a monster id would make AreaObjectRecords skip it as a shared monster.
        run.Portal = instance.World.TakeObjectId();
        byte[] portal = BetrayalWire.Create(run.Portal, BetrayalWire.EffectType, BetrayalWire.PortalBody(cell, plan.MemberRotation, run.Member));
        if (await SendWorldCreate(player, run.Portal, () => portal, $"0x02bb entrance portal 0x{run.Portal:x}", awaitBirth: false))
            run.After(BetrayalRun.PortalFrames, BetrayalRun.Due.RemovePortal);
        foreach (var (tier, at) in plan.Spawners)
        {
            uint id = instance.World.TakeObjectId();
            run.Spawners.Add(id);
            byte[] spawner = BetrayalWire.Create(id, tier == 1 ? BetrayalWire.SpawnerTier1 : BetrayalWire.SpawnerTier2, BetrayalWire.SpawnerBody(at));
            await SendWorldCreate(player, id, () => spawner, $"0x02bb assassination portal 0x{id:x}", awaitBirth: false);
        }
    }

    async Task StartTransport(Player player, BetrayalRun run)
    {
        var plan = run.Plan;
        var offset = plan.CartOffset ?? BetrayalPlan.FindCartRoute(plan.Carts, plan.Angle,
            (x, y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH && player.Layout.WalkableFor(x, y, 0));
        if (offset is { } delta && run.BeginTransport(delta))
            await PublishTransport(player, run, replay: false);
    }

    static async Task PublishTransport(Player player, BetrayalRun run, bool replay)
    {
        if (run.TransportState() is not { } state) return;
        var moving = state.Travel.StoppedAt is null;
        for (int i = 0; i < Math.Min(run.Carts.Count, run.Plan.Carts.Count); i++)
        {
            var cart = run.Carts[i];
            var from = run.Plan.Carts[i];
            var delta = state.Travel.Offset;
            var position = (X: from.X + (int)Math.Round(delta.X * state.Fraction), Y: from.Y + (int)Math.Round(delta.Y * state.Fraction));
            var frames = new List<byte[]>();
            if (replay || !moving) frames.Add(InstanceProtocol.Teleport(cart, position.X, position.Y));
            var states = BetrayalWire.CartStates.Set("movement", moving ? 1 : 0).Set("cart_finished", moving ? 0 : 1);
            frames.Add(InstanceEntities.StateMachineUpdate(cart, BetrayalWire.CartStateMachine, states));
            if (moving)
                frames.Add(InstanceProtocol.MoveTo(cart, from.X + delta.X, from.Y + delta.Y,
                    (float)Math.Max(BetrayalRun.FrameSeconds, state.Travel.Seconds * (1 - state.Fraction)), InstanceProtocol.FollowTerrain));
            if (replay)
            {
                foreach (var frame in frames) player.Area.Delta.Add(cart, frame, "Betrayal transport rejoined", only: player);
            }
            else await SendWorldRecords(player, cart, () => [.. frames], "Betrayal transport movement");
        }
    }

    /// <summary>The member is down: it kneels where it fell (its states and its NPC component as the official server's), stops
    /// fighting, and the MakeChoice stands there. The carts finish, the assassination portals close and go, and the
    /// Intervention's ruleset goes idle.</summary>
    async Task Defeat(Player player, Live live, SpawnedMonster body)
    {
        var run = live.Run;
        var plan = run.Plan;
        var instance = player.Instance;
        var cell = body.Walk.Position(AreaTime(player));
        var variety = Monsters.All.ElementAtOrDefault(plan.Member.Variety);
        if (!body.Dead && body.Life > 0 && variety is not null)
        {
            var components = variety.ComponentsOrBase.ToList();
            int machine = components.IndexOf("StateMachine"), npc = components.IndexOf("NPC");
            if (machine >= 0 && (body.States ?? variety.StateMachine) is { } states)
            {
                foreach (var (name, value) in KneelStates) states = states.Set(name, value);
                if (plan.Job != Job.Transportation)
                {
                    states = states.Set("shackles", 1);
                    run.After(BetrayalRun.ShacklesFrames, BetrayalRun.Due.Shackles);
                }
                await SetStates(player, live, body, (byte)machine, states, "kneels");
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
            body.TemporaryAllyUntil = double.PositiveInfinity;
        }
        var group = AllOf(player);
        if (group.Any(l => l.Run.Failed)) return;
        if (DefendersDown(group) && Owner(player) is { } owner
            && instance.ContentState.TryAdd("Betrayal.interrogation.turn", "1"))
        {
            var pending = instance.ContentState.TryGetValue("Betrayal.interrogation.pending", out var text)
                ? JsonSerializer.Deserialize<int[]>(text) ?? [] : [];
            if (!BetrayalRanks.Begin(owner, pending.ToHashSet())) instance.ContentState.TryRemove("Betrayal.interrogation.turn", out _);
        }
        run.Choice = instance.World.TakeObjectId();
        // The cell the MakeChoice actually stands on: Use walks to this, not to where the member's walk has drifted
        // to by the time the choice is used (review #1379 point 5).
        run.ChoiceCell = cell;
        byte[] choice = BetrayalWire.Create(run.Choice, BetrayalWire.ChoiceType, BetrayalWire.ChoiceBody(cell, plan.MemberRotation, run.Member, plan.Member.Row));
        await SendWorldCreate(player, run.Choice, () => choice, $"0x02bb MakeChoice 0x{run.Choice:x} at ({cell.X}, {cell.Y})", awaitBirth: false);
        if (plan.Job == Job.Transportation && DefendersDown(group))
        {
            if (group.FirstOrDefault(l => l.Run.Carts.Count > 0) is { Run: var convoy } leader)
            {
                if (convoy.TransportState() is not null)
                {
                    convoy.StopTransport();
                    // A reinforcement's tick only snapshots that reinforcement on exit.
                    if (leader != live) Persist(player, leader);
                    await PublishTransport(player, convoy, replay: false);
                }
                else
                {
                    var finished = BetrayalWire.CartStates.Set("cart_finished", 1);
                    foreach (uint cart in convoy.Carts)
                        await SendWorldRecord(player, cart, InstanceEntities.StateMachineUpdate(cart, BetrayalWire.CartStateMachine, finished), "Betrayal cart finished");
                }
            }
        }
        foreach (uint spawner in run.Spawners)
            await SendWorldRecord(player, spawner, InstanceEntities.TransitionableUpdate(spawner, BetrayalWire.SpawnerTransitionable, BetrayalWire.SpawnerClosed),
                "0x02bc assassination portal closes");
        if (run.Spawners.Count > 0) run.After(BetrayalRun.SpawnersFrames, BetrayalRun.Due.RemoveSpawners);
        if (RulesetPayload(AllOf(player)) is { } payload && AssassinationRules is { } row)
            await Broadcast(player, InstanceRulesets.Data(row, [payload]), $"0x02c9 JobAssassinationRules {payload}");
        if (CanChoose(group))
            foreach (var member in Clients(player))
                if (!ClientHasQuestFlag(member, ChoicesReadyFlag))
                    await SetQuestFlags(member, [ChoicesReadyFlag]);
        await SayMember(player, live, CueDefeated, "defeated");
        if (DefendersDown(group))
        {
            var readyLine = plan.Job switch
            {
                Job.Transportation => JunChoicesCartAudio,
                Job.Intervention => JunChoicesInterventionAudio,
                _ => null,
            };
            await SayJun(player, readyLine, $"choices ready ({plan.Job})");
        }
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
            case BetrayalRun.Due.RemovePortal:
                await SendWorldRemoval(player, run.Portal, $"0x02bd entrance portal 0x{run.Portal:x}");
                run.Portal = 0;
                break;
            case BetrayalRun.Due.RemoveSpawners:
                foreach (uint id in run.Spawners) await SendWorldRemoval(player, id, $"0x02bd assassination portal 0x{id:x}");
                run.Spawners.Clear();
                break;
            case BetrayalRun.Due.Shackles or BetrayalRun.Due.Interrogate:
                if (run.MemberBody is SpawnedMonster body && live.Kneel is { } kneel
                    && Monsters.All.ElementAtOrDefault(run.Plan.Member.Variety) is { } variety
                    && variety.ComponentsOrBase.ToList().IndexOf("StateMachine") is int machine and >= 0)
                    await SetStates(player, live, body, (byte)machine,
                        due == BetrayalRun.Due.Shackles ? kneel.Set("shackles", 2) : kneel.Set("interrogate", 1),
                        due == BetrayalRun.Due.Shackles ? "shackles 2" : "interrogate");
                break;
            case BetrayalRun.Due.Leave:
                await Leave(player, live);
                break;
        }
    }

    // ---- the choice ----------------------------------------------------------------------------------------------

    /// <summary>A character uses the MakeChoice (GameEvents.ObjectUse): walks up to it, and the choice is made. The choice
    /// window and the Syndicate board are not built, so the choice is the first one, Interrogate: the member's life goes out,
    /// the MakeChoice goes, Jun comes back, and the member leaves after its interrogation.</summary>
    public async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (AllOf(player).FirstOrDefault(l => l.Run.Choice != 0 && l.Run.Choice == use.TargetId) is not { } live) return false;
        if (Owner(player) is null) return true;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)) return true;
        var run = live.Run;
        // The MakeChoice's own cell, stored when it was created: the member's walk was stopped at the kneel, but
        // its last position still drifts between ticks, and the choice is where it was put, not where the member is.
        var at = run.ChoiceCell ?? run.Plan.MemberCell;
        if (run.Current != BetrayalRun.Stage.Defeated || !TryBeginObjectWalk(player, requestedAt, at.X, at.Y, ChoiceReach, out var walk))
            return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: run.Choice), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await live.Gate.WaitAsync();
        try
        {
            // Re-read under the gate: the choice may have been used or removed since the check above.
            if (run.Choice == 0 || use.TargetId != run.Choice) return true;
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), at, ChoiceReach)
                || run.Current != BetrayalRun.Stage.Defeated) return true;
            if (!CanChoose(AllOf(player))) return true;
            if (Owner(player) is not { } owner || !BetrayalRanks.Interrogate(owner, run.Plan.Member,
                MapModsOf(player)?.Get(Stat.MapBetrayalInterrogatedTargetsPctChanceToNotLoseRankOnRelease) ?? 0,
                new Random(unchecked((int)player.Seed ^ run.Plan.Member.Row * 7919)))) return true;
            if (!run.Advance(BetrayalRun.Stage.Defeated)) return true;
            await Choose(player, live);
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

    /// <summary>The choice is made: the member's Life component goes 00 [capture 4/4: the whole update is that one byte], the
    /// MakeChoice is removed and Jun comes back awake; the interrogation and the leaving follow on the frames.</summary>
    async Task Choose(Player player, Live live)
    {
        var run = live.Run;
        var plan = run.Plan;
        if (Monsters.All.ElementAtOrDefault(plan.Member.Variety) is { } variety
            && variety.ComponentsOrBase.ToList().IndexOf("Life") is int life and >= 0)
        {
            await SendWorldRecord(player, run.Member, InstanceEntities.ComponentUpdate(run.Member, (byte)life, [0]), "0x02bc member Life 00");
            // And the instance's copy, so a late joiner or re-entrant reconstructs the member with Life 00 instead
            // of its kneel-floor life (review #1379 point 4).
            if (player.Instance.World.MonsterOrigins.TryGetValue(run.Member, out var origin))
                player.Instance.World.MonsterOrigins[run.Member] = origin with { Object = origin.Object with { Life = 0 } };
        }
        await SendWorldRemoval(player, run.Choice, $"0x02bd MakeChoice 0x{run.Choice:x}");
        run.Choice = 0;
        await SayMember(player, live, CueInterrogated, "interrogated");
        if (!live.Reinforcement)
        {
            run.Jun = player.Instance.World.TakeObjectId();
            byte[] jun = BetrayalWire.Create(run.Jun, BetrayalWire.JunType, BetrayalWire.JunBody(plan.Jun, plan.JunRotation, flag: 2));
            await SendWorldCreate(player, run.Jun, () => jun, $"0x02bb Jun 0x{run.Jun:x} comes back", awaitBirth: false);
            await SayJun(player, JunInterrogateAudio, "interrogate");
        }
        if (MissionComplete(AllOf(player)))
            foreach (var member in Clients(player))
            {
                if (ClientHasQuestFlag(member, ChoicesReadyFlag))
                    await SetQuestFlags(member, [ChoicesReadyFlag], on: false);
                if (!ClientHasQuestFlag(member, CompleteFlag))
                    await SetQuestFlags(member, [CompleteFlag]);
                if (!member.Character.LeagueQuestFlags.Contains(JunTutorialCompleteLeagueFlag))
                    await SetLeagueQuestFlags(member, [JunTutorialCompleteLeagueFlag]);
            }
        run.After(BetrayalRun.InterrogateFrames, BetrayalRun.Due.Interrogate);
        run.After(BetrayalRun.LeaveFrames, BetrayalRun.Due.Leave);
    }

    /// <summary>The mission ends: the member leaves the fight without dying (it is taken out of the area's monsters), and it,
    /// Jun and the carts are removed together [capture 1/1]. The guards stay, as part of the area.</summary>
    async Task Leave(Player player, Live live)
    {
        var run = live.Run;
        if (!run.Advance(BetrayalRun.Stage.Chosen)) return;
        await RemovePieces(player, live);
    }

    static async Task RemovePieces(Player player, Live live)
    {
        var run = live.Run;
        if (run.Choice != 0)
        {
            await SendWorldRemoval(player, run.Choice, "Betrayal choice removed");
            run.Choice = 0;
        }
        if (run.Portal != 0)
        {
            await SendWorldRemoval(player, run.Portal, "Betrayal portal removed");
            run.Portal = 0;
        }
        if (run.Member != 0)
        {
            await CloseTalk(player, run.Member, run.Plan.Member.Id);
            if (player.Area.Monsters.Remove(run.Member, out var member)) { member.Dead = true; member.Life = 0; member.ActionGeneration++; }
            player.Instance.World.MonsterOrigins.TryRemove(run.Member, out _);
            await SendWorldRemoval(player, run.Member, $"0x02bd member 0x{run.Member:x} leaves");
            run.Member = 0;
            run.MemberBody = null;
        }
        if (run.Jun != 0)
        {
            await CloseTalk(player, run.Jun, "Jun");
            await SendWorldRecord(player, run.Jun, InstanceEntities.HideMinimapIcon(run.Jun, 5), $"0x02bc hide Jun 0x{run.Jun:x} minimap icon");
            await SendWorldRemoval(player, run.Jun, $"0x02bd Jun 0x{run.Jun:x} leaves");
            // Reset at once: without this a second Leave (or a Start that already removed him) would issue a
            // duplicate SendWorldRemoval for the same id (review #1379 point 2).
            run.Jun = 0;
        }
        foreach (uint cart in run.Carts) await SendWorldRemoval(player, cart, $"0x02bd cart 0x{cart:x}");
        foreach (uint spawner in run.Spawners) await SendWorldRemoval(player, spawner, $"0x02bd assassination portal 0x{spawner:x}");
        run.Spawners.Clear();
        run.Carts.Clear();
    }

    public async Task PlayerDied(Player player)
    {
        var group = AllOf(player);
        var live = group.FirstOrDefault(l => !l.Reinforcement && l.Run.Plan.Job == Job.Intervention);
        if (live is null || !live.Run.OnInterventionDeath(group.Any(l => l.Reinforcement && l.Run.Current == BetrayalRun.Stage.Fight)))
            return;
        // Commit the death before waiting for any publication that may already own the area frame.
        Interlocked.Exchange(ref live.FailurePending, 1);
        if (!await live.Gate.WaitAsync(0))
        {
            Persist(player, live);
            return;
        }
        try { await FinishPendingFailure(player, live); }
        finally { live.Gate.Release(); }
    }

    // The caller holds the leader's gate. Keep cleanup retryable if publication yields or fails.
    async Task Fail(Player player, Live live)
    {
        if (live.Run.Fail()) Volatile.Write(ref live.FailurePending, 1);
        await FinishPendingFailure(player, live);
    }

    async Task<bool> FinishPendingFailure(Player player, Live live)
    {
        if (Volatile.Read(ref live.FailurePending) == 0) return false;
        try
        {
            if (await PublishFailure(player, live)) Volatile.Write(ref live.FailurePending, 0);
        }
        finally { Persist(player, live); }
        return true;
    }

    async Task<bool> PublishFailure(Player player, Live primary)
    {
        foreach (var live in AllOf(player))
        {
            if (ReferenceEquals(live, primary)) continue;
            // A reinforcement can be waiting for publication on this same frame. Retry from the next tick.
            if (!await live.Gate.WaitAsync(0)) return false;
            try
            {
                if (live.Run.Fail() || live.Run.Failed) await RemovePieces(player, live);
                Persist(player, live);
            }
            finally { live.Gate.Release(); }
        }
        await RemovePieces(player, primary);
        foreach (var member in Clients(player))
        {
            if (ClientHasQuestFlag(member, ChoicesReadyFlag)) await SetQuestFlags(member, [ChoicesReadyFlag], on: false);
            if (!ClientHasQuestFlag(member, FailedFlag)) await SetQuestFlags(member, [FailedFlag]);
        }
        if (primary.Run.Plan.Job == Job.Transportation) await SayJun(player, JunFailedCartAudio, "transport escaped");
        if (primary.Run.Plan.Job == Job.Intervention && AssassinationRules is { } row)
            await Broadcast(player, InstanceRulesets.Data(row, [0]), "Betrayal Intervention failed");
        return true;
    }

    // ---- the kills -----------------------------------------------------------------------------------------------

    /// <summary>A kill (GameEvents.Kill, the character's or a minion's) of the member while it fights: the floor of its life
    /// keeps it from dying, so this is only a kill that went around the floor; the mission goes on to its MakeChoice where it
    /// died. The messages go after the kill's commit.</summary>
    public void Killed(KillContext kill)
    {
        if (AllOf(kill.Player).FirstOrDefault(l => ReferenceEquals(l.Run.MemberBody, kill.Monster)) is not { } live
            || live.Run.MemberBody is not SpawnedMonster body) return;
        kill.Later(async () =>
        {
            await live.Gate.WaitAsync();
            try { if (live.Run.Advance(BetrayalRun.Stage.Fight)) await Defeat(kill.Player, live, body); }
            finally { Persist(kill.Player, live); live.Gate.Release(); }
        });
    }
}

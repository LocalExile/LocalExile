using System.Diagnostics;
using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
using GameServer.Core.World;

/// <summary>
/// The area's own movement: every walker of an instance (each player's walk, every monster's, a lockstep player's kept
/// corpses) stepped once per frame by the area, not by one connection's view. It is the lockstep tick (StepFrames) for the
/// whole area: frame by frame, each walker taking its steps in its turn, checked against the bodies as the turns before it
/// left them. The turn order is the players' first, in the order they joined (each client ticks its own player first),
/// then every other walker by id. A solo area ticks exactly as its client; with several players each client agrees on its
/// own player and the monsters and differs only on the other players, which the position syncs correct.
/// </summary>
public static partial class Game
{
    sealed class AreaWalkState
    {
        public double SteppedTo = double.NaN;
        public readonly WalkingBodies Sample = new();
        public readonly Dictionary<uint, PlayerWalk> Walks = [];
        public readonly Dictionary<uint, TotemState.Totem> MovingTotems = [];
        public readonly Dictionary<uint, (SpawnedMonster M, Player Target)> Chases = [];
        public readonly Dictionary<uint, (Player Player, LockstepAttack Attack)> Attacks = [];
        public readonly List<uint> Order = [];
        public readonly Dictionary<uint, int> Turn = [];
        public readonly AreaBodies Bodies = new();
        public readonly List<(double At, (int X, int Y) Cell)> StepScratch = [];
    }
    static readonly ConditionalWeakTable<InstanceWorld, AreaWalkState> AreaWalks = new();

    // The wake transition stops a walk. A script can still teleport a sleeping actor, change
    // its collision policy or issue a new walk. Check those inputs when gathering the awake
    // list, so neither the step loop nor each AI pass needs to find the sleepers again.
    sealed class WalkingBodies
    {
        public readonly List<(uint Id, SpawnedMonster Monster)> Living = [], Changing = [];
        readonly List<(uint Id, (int X, int Y) At, int Size, bool Phasing, bool Blocking, bool Allied)> resting = [];
        public object Revision = new();
        public long Frame = -1;
        public int Version = -1;
        public long MotionRevision = -1;
        public int DeadRevision = -1;
        int live, asleep;
        bool changed;

        public void Begin(GameArea area)
        {
            live = asleep = 0;
            Changing.Clear();
            changed = Version != area.MonstersVersion
                || MotionRevision != area.MonsterMotionRevision
                || DeadRevision != area.DeadMonstersRevision;
            Version = area.MonstersVersion;
            MotionRevision = area.MonsterMotionRevision;
            DeadRevision = area.DeadMonstersRevision;
            Frame = area.Frame;
        }

        public void Observe(Player first, uint id, SpawnedMonster m, double from)
        {
            if (m.Dead || m.Life == 0) return;
            if (live == Living.Count || Living[live].Id != id || !ReferenceEquals(Living[live].Monster, m))
            {
                changed = true;
                if (live == Living.Count) Living.Add((id, m));
                else Living[live] = (id, m);
                if (!ClientEntityGrid.Lists(first, id)) ClientEntityGrid.Stepped(first, id, m.Walk.Position(from));
            }
            live++;
            var walk = m.Walk;
            if (!m.Asleep || !walk.Reached || walk.ArrivesAt > from || m.ClientActionWalkStop is not null || ServerTrace.Sync)
            {
                Changing.Add((id, m));
                return;
            }
            var body = (id, walk.Position(from), LivingCollision.Size(m),
                LivingCollision.StepsWithBodies(m) && LivingCollision.Phases(m),
                LivingCollision.Blocks(m), LivingCollision.PlayerPassesThrough(m));
            if (asleep == resting.Count || resting[asleep] != body)
            {
                changed = true;
                if (asleep == resting.Count) resting.Add(body);
                else resting[asleep] = body;
            }
            asleep++;
        }

        public void End()
        {
            if (changed || live != Living.Count || asleep != resting.Count) Revision = new();
            if (live < Living.Count) Living.RemoveRange(live, Living.Count - live);
            if (asleep < resting.Count) resting.RemoveRange(asleep, resting.Count - asleep);
        }
    }

    /// <summary>Whether this connection's area steps its walkers itself: an instance whose frames run, with a lockstep
    /// player in it (an area of predictive clients only keeps their own time-ordered pass).</summary>
    public static bool AreaSteps(Player player)
    {
        if (player.Instance is null || !player.Frames.Running) return false;
        var players = player.Frames.Players();
        for (int i = 0; i < players.Length; i++)
            if (players[i].Connection.LockstepClient) return true;
        return false;
    }

    /// <summary>Puts every living walker where it stands now in the area's grid (with its body), and drops the dead and
    /// gone: true when one changed cell, came or went. In the area's frame.</summary>
    public static bool PlaceWalkers(Player[] players, double now, AreaGrid grid)
    {
        bool moved = false;
        var area = players[0].Area;
        var zones = area.Zones;
        long revisionBefore = grid.Revision;
        var members = Roster(area).Members;
        var activity = Activities.GetOrCreateValue(area);
        activity.Contagions.Clear();
        activity.Drains.Clear();
        activity.HitTargets.Clear();
        for (int i = 0; i < members.Count; i++)
        {
            var (id, m, _, _) = members[i];
            // Direct and spread applications can arrive between AI and movement. Observe them
            // here while stamping the area's grid, including a final expired buff to remove.
            activity.ObserveDots(id, m);
            m.Contagion.PruneHistory(now);
            m.EssenceDrain.PruneHistory(now);
            m.PruneCopiedValues(now);
            if (!m.Dead && m.Life > 0)
            {
                EntityId entity = new(id);
                var at = m.Walk.Position(now);
                int body = m.StopRange;
                int zoneRadius = Math.Max(body, LivingCollision.Size(m));
                bool hadOld = grid.TryGet(entity, out var oldAt, out _);
                if (grid.Set(entity, at, body))
                {
                    moved = true;
                    if (hadOld) zones.NoteMoved(oldAt, at, zoneRadius);
                    else zones.NoteMoved(at.X, at.Y, zoneRadius);
                }
            }
        }
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            if (p.Connection.PlayerSent)
            {
                EntityId entity = new(p.Id);
                var at = p.Walk.Position(now);
                bool hadOld = grid.TryGet(entity, out var oldAt, out _);
                if (grid.Set(entity, at))
                {
                    moved = true;
                    if (hadOld) zones.NoteMoved(oldAt, at, LivingCollision.PlayerSize);
                    else zones.NoteMoved(at.X, at.Y, LivingCollision.PlayerSize);
                }
            }
        }
        // Keep both endpoints of the previous simulation tick, including quantisation.
        bool removed = grid.EndPass(now - 0.034);
        zones.TrackGridPass(revisionBefore, removed);
        return removed | moved;
    }

    public static void StepAreaWalkers(Player player, double now)
    {
        var world = player.Instance.World;
        var players = player.Frames.Players();
        if (players.Length == 0) return;
        var state = AreaWalks.GetValue(world, _ => new());
        if (player.Frames.Running && !double.IsNaN(player.Frames.Time)) now = Math.Min(now, player.Frames.Time);
        if (double.IsNaN(state.SteppedTo))
        {
            double maxStepped = now;
            for (int i = 0; i < players.Length; i++)
                if (players[i].WalkersSteppedTo > maxStepped) maxStepped = players[i].WalkersSteppedTo;
            state.SteppedTo = maxStepped;
            return;
        }
        double from = state.SteppedTo;
        if (now <= from) return;
        state.SteppedTo = now;
        bool anyCorpses = false;
        for (int i = 0; i < players.Length; i++)
        {
            players[i].WalkersSteppedTo = now;
            if (players[i].HasCorpses) anyCorpses = true;
        }
        var first = players[0];
        var sample = state.Sample;
        if (sample.Frame != first.Area.Frame
            || sample.Version != first.Area.MonstersVersion
            || sample.MotionRevision != first.Area.MonsterMotionRevision
            || sample.DeadRevision != first.Area.DeadMonstersRevision
            || !first.Area.Driven)
        {
            sample.Begin(first.Area);
            foreach (var (id, monster, _, _) in Roster(first.Area).Members) sample.Observe(first, id, monster, from);
            sample.End();
        }
        var walks = state.Walks;
        walks.Clear();
        var chases = state.Chases;
        chases.Clear();
        foreach (var (id, m) in sample.Changing)
        {
            var walk = m.Walk;
            bool chasing = m.ClientChase is not null && m.Target is { } target && ContainsPlayer(players, target) && WalkUpOpen(target, m);
            if (chasing) chases[id] = (m, m.Target!);
            // Resting bodies still block. Only an unfinished path, a pending stop or a walk-up
            // needs a turn. A step already in progress must finish even if a script set Asleep.
            if ((chasing || walk.ArrivesAt > from || !walk.Reached || m.ClientActionWalkStop is not null || ServerTrace.Sync)
                && LivingCollision.StepsWithBodies(m)) walks[id] = walk;
        }
        if (anyCorpses)
        {
            for (int pi = 0; pi < players.Length; pi++)
            {
                var p = players[pi];
                if (!p.HasCorpses) continue;
                foreach (uint id in p.KeptCorpseIds)
                {
                    if (walks.ContainsKey(id)) continue;
                    if (!first.Area.Monsters.TryGetValue(id, out var m)) continue;
                    if (!ClientEntityGrid.Lists(first, id)) ClientEntityGrid.Stepped(first, id, m.Walk.Position(from));
                    if (p.CorpseWalks(id, m)) walks[id] = m.Walk;
                }
            }
        }
        var movingTotems = state.MovingTotems;
        movingTotems.Clear();
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            if (p.Connection.PlayerSent && p.PlayerLife > 0) walks[p.Id] = p.Walk;
            foreach (var totem in p.Totems.All)
                if (totem.Movement is { } movement && totem.Alive(from))
                {
                    walks[totem.Id] = movement.Path;
                    movingTotems[totem.Id] = totem;
                }
        }
        try
        {
            StepAreaFrames(first, players, state, anyCorpses, from, now, Program.FrameMs / 1000d);
            MonsterSkills.SettleTravelStops(first.Area, now);
        }
        finally
        {
            walks.Clear();
            movingTotems.Clear();
            state.Chases.Clear();
            state.Attacks.Clear();
        }
    }

    static bool ContainsPlayer(Player[] players, Player target)
    {
        for (int i = 0; i < players.Length; i++)
            if (ReferenceEquals(players[i], target)) return true;
        return false;
    }

    static void StepAreaFrames(Player first, Player[] players, AreaWalkState state,
        bool anyCorpses,
        double from, double to, double length)
    {
        var walks = state.Walks;
        var chases = state.Chases;
        var attacks = state.Attacks;
        attacks.Clear();
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            if (PlayerWalkUpOpen(p) is { } attack) attacks[p.Id] = (p, attack);
        }
        if (chases.Count == 0 && attacks.Count == 0)
        {
            bool anyMoving = false;
            foreach (var w in walks.Values)
                if (w.ArrivesAt > from || !w.Reached) { anyMoving = true; break; }
            if (!anyMoving) return;
        }
        // The turn order: ascending object id, matching the client's object tree (0x14218a650: monsters 0x08000000+ tick
        // before players 0x20000000+). Reversing that order flips every player-vs-monster collision and chase goal test.
        var order = state.Order;
        order.Clear();
        foreach (uint id in walks.Keys) order.Add(id);
        foreach (uint id in chases.Keys) if (!walks.ContainsKey(id)) order.Add(id);
        foreach (uint id in attacks.Keys) if (!walks.ContainsKey(id) && !chases.ContainsKey(id)) order.Add(id);
        order.Sort();
        var turn = state.Turn;
        turn.Clear();
        for (int i = 0; i < order.Count; i++) turn[order[i]] = i;
        var bodies = state.Bodies;
        bodies.Reset(first, players, state.Sample, state.MovingTotems, anyCorpses, from);
        var stepScratch = state.StepScratch;
        var world = first.Instance.World;
        world.AreaBodies = bodies.For;
        try
        {
            int frames = Math.Clamp((int)Math.Ceiling((to - from) / length - 1e-9), 1, 100);
            for (int i = frames; i >= 1; i--)
            {
                double end = to - (i - 1) * length, start = i == frames ? from : end - length;
                for (int oi = 0; oi < order.Count; oi++)
                {
                    uint id = order[oi];
                    if (attacks.TryGetValue(id, out var player) && PlayerWalkUpOpen(player.Player) == player.Attack)
                    {
                        var attack = player.Attack;
                        bool targetFirst = attack.TargetId is var t && turn.TryGetValue(t, out int at) && at < oi;
                        var (result, timer) = StepAreaWalkUp(first, bodies, id, player.Player.Walk, true, attack.Target?.Walk,
                            targetFirst, attack.Reach, attack.Tolerance, attack.TimerFrom, attack.GroundTarget, start, end, length, stepScratch);
                        attack.TimerFrom = timer;
                        if (result == WalkUpResult.Swings) LockstepAttackSwings(player.Player, attack, start, end);
                        else if (result == WalkUpResult.Fails) attack.Fails();
                        continue;
                    }
                    if (chases.TryGetValue(id, out var chase) && WalkUpOpen(chase.Target, chase.M))
                    {
                        var chaser = chase.M;
                        bool targetFirst = turn.TryGetValue(chase.Target.Id, out int at) && at < oi;
                        var (result, timer) = StepAreaWalkUp(first, bodies, id, chaser.Walk, walks.ContainsKey(id),
                            walks.GetValueOrDefault(chase.Target.Id) ?? chase.Target.Walk, targetFirst,
                            (int)(chaser.Attack!.Range - 1), LivingCollision.PlayerSize, chaser.ClientChaseTimerFrom, default, start, end, length, stepScratch);
                        chaser.ClientChaseTimerFrom = timer;
                        if (result != WalkUpResult.Walking) WalkUpEnds(chaser, start, result == WalkUpResult.Swings);
                        continue;
                    }
                    if (!walks.TryGetValue(id, out var walk)) continue;
                    SpawnedMonster? monster = null;
                    if (first.Area.Monsters.TryGetValue(id, out monster)
                        && monster.ClientActionWalkStop is { } stopAt && start >= stopAt - 1e-6)
                    {
                        monster.ClientActionWalkStop = null;
                        if (walk.Moving(start)) walk.StopAfter(end, start);
                    }
                    for (int round = 0; round < 8; round++)
                    {
                        bool stopped = false;
                        walk.Steps(start, end, stepScratch);
                        for (int si = 0; si < stepScratch.Count; si++)
                        {
                            var (stepAt, cell) = stepScratch[si];
                            if (!AreaStep(first, bodies, id, walk, stepAt, cell)) { stopped = true; break; }
                        }
                        if (stopped || walk.Reached || walk.ArrivesAt > end) break;
                        walk.Repath(walk.ArrivesAt);
                    }
                    // A corpse's death clip clears its body in its own turn, once it has on every lockstep client.
                    if (anyCorpses && monster is not null && (monster.Dead || monster.Life == 0))
                    {
                        bool someClears = false, allClear = true;
                        for (int pi = 0; pi < players.Length; pi++)
                        {
                            var p = players[pi];
                            bool clears = p.CorpseClears(id, start);
                            if (clears) someClears = true;
                            if (p.Connection.LockstepClient && p.CorpseWalks(id, monster) && !clears) allClear = false;
                        }
                        if (someClears && allClear) bodies.Remove(id);
                    }
                }
                if (ServerTrace.Sync) TraceAreaFrame(first, order, walks, end, to, length);
            }
        }
        finally { world.AreaBodies = null; }
    }

    static void TraceAreaFrame(Player first, List<uint> order, Dictionary<uint, PlayerWalk> walks, double end, double to, double length)
    {
        var line = new System.Text.StringBuilder();
        line.Append($"[frame] qpc={Stopwatch.GetTimestamp()} n={first.Connection.ServerFrame - 1 - (long)Math.Round((to - end) / length)} end={end:0.000} now={to:0.000} m=");
        foreach (uint id in order)
        {
            if (!walks.TryGetValue(id, out var traced)) continue;
            var at = traced.Position(end);
            var (into, step) = traced.StepPhase(end);
            // The trace names a player as its own client does (0x1000), so the sync scripts read the solo case as before.
            line.Append($"{(id == first.Id ? first.Id : id):x}:{at.X},{at.Y}/{into:0.0000}/{step:0.0000};");
        }
        Console.WriteLine(line);
    }

    // StepWalkUp for the area: the target's cell is the one its turn this frame left (it ticked first) or the frame before.
    static (WalkUpResult Result, double TimerFrom) StepAreaWalkUp(Player first, AreaBodies bodies, uint id, PlayerWalk walk,
        bool blocks, PlayerWalk? targetWalk, bool targetFirst, int reach, int tolerance, double timerFrom, (int X, int Y) ground,
        double start, double end, double length, List<(double At, (int X, int Y) Cell)> stepScratch)
    {
        var target = targetWalk?.Position(targetFirst ? end : start) ?? ground;
        bool InGoal((int X, int Y) cell) => walk.InReachOf(cell, target, reach, tolerance);
        for (int round = 0; round < 8; round++)
        {
            walk.Steps(start, end, stepScratch);
            for (int si = 0; si < stepScratch.Count; si++)
            {
                var (at, cell) = stepScratch[si];
                if (blocks && !AreaStep(first, bodies, id, walk, at, cell))
                    return (InGoal(walk.Position(end)) ? WalkUpResult.Swings : WalkUpResult.Fails, timerFrom);
                if (!blocks) ClientEntityGrid.Stepped(first, id, cell);
                if (walk.EndsPiece(at) && InGoal(cell))
                {
                    walk.StopAfter(at);
                    return (WalkUpResult.Swings, timerFrom);
                }
            }
            bool walking = walk.ArrivesAt > end;
            if (InGoal(walk.Position(end)))
            {
                walk.StopAfter(walking ? end + length : walk.ArrivesAt, end);
                return (WalkUpResult.Swings, timerFrom);
            }
            if (walking)
            {
                var searched = walk.SearchedFor;
                long dx = searched.X - target.X, dy = searched.Y - target.Y;
                double timer = end - timerFrom;
                if (searched == target || timer < 2.0 && (timer < 0.7 || dx * dx + dy * dy < 4096))
                    return (WalkUpResult.Walking, timerFrom);
                var before = walk.Save();
                walk.Approach(target.X, target.Y, reach, end, tolerance, walk.Precision, walk.WalkGrid);
                if (walk.ArrivesAt > end) return (WalkUpResult.Walking, end);
                bool met = walk.ReachedGoal;
                walk.Restore(before);
                walk.StopAfter(end + length, end);
                return (met ? WalkUpResult.Swings : WalkUpResult.Fails, end);
            }
            walk.Approach(target.X, target.Y, reach, Math.Max(walk.ArrivesAt, start), tolerance, walk.Precision, walk.WalkGrid);
            timerFrom = start;
            if (walk.Reached && !walk.ReachedGoal) return (WalkUpResult.Fails, timerFrom);
        }
        return (WalkUpResult.Walking, timerFrom);
    }

    // One step, as the client checks it (Step), against the area's bodies.
    static bool AreaStep(Player first, AreaBodies bodies, uint id, PlayerWalk walk, double at, (int X, int Y) cell)
    {
        bool floor = walk.Slides || walk.Floor(cell.X, cell.Y);
        if (!floor)
        {
            StopBlockedWalk(first, id, walk, at);
            return false;
        }
        if (walk.ChargesThrough && !walk.Slides)
        {
            if (ShieldChargeStepBlocked(first, id, walk, at, cell))
            {
                StopBlockedWalk(first, id, walk, at);
                return false;
            }
            bodies.Move(id, cell.X, cell.Y);
            ClientEntityGrid.Stepped(first, id, cell);
            return true;
        }
        bool body = ClientPathfinder.ObjectBlocks(walk.OrderBodies?.Invoke() ?? bodies.For(id), cell.X, cell.Y,
            walk.Size + 1, walk.Size + 4);
        if (body && !walk.WalksThrough && !walk.Slides)
        {
            StopBlockedWalk(first, id, walk, at);
            return false;
        }
        if (!body) walk.WalksThrough = false;
        bodies.Move(id, cell.X, cell.Y);
        ClientEntityGrid.Stepped(first, id, cell);
        return true;
    }

    /// <summary>The bodies of an area's walkers in one pass: the area's fixed blockers, every living player that is not
    /// phasing, and every monster with a body (a kept corpse while it blocks on a lockstep client). A walker is checked
    /// against all but itself; a monster that phases, or a phasing player, only against the fixed ones.</summary>
    sealed class AreaBodies
    {
        readonly BlockerSet current = new(), fixedSet = new();
        readonly BlockerSet playerCurrent = new(), playerFixedSet = new();
        readonly Dictionary<uint, int> index = [], playerIndex = [];
        readonly List<IReadOnlyList<ClientPathfinder.Blocker>?> currentViews = [], playerViews = [];
        readonly HashSet<uint> passThrough = [], playerIds = [];
        IReadOnlyList<ClientPathfinder.Blocker>? lastStationary, lastPlayerStationary, lastPhasing;
        int lastStationaryCount = -1, lastPlayerStationaryCount = -1, lastPhasingCount = -1;
        bool separatePlayerView;
        // Per-player views for co-op players whose stationary blockers differ from first's (e.g., different quest/league flags).
        readonly Dictionary<uint, (BlockerSet Set, Dictionary<uint, int> Index)> peerPlayerViews = [];
        readonly Dictionary<uint, (BlockerSet Set, Dictionary<uint, int> Index)> peerPlayerViewPool = [];
        readonly Dictionary<uint, (IReadOnlyList<ClientPathfinder.Blocker> Peer, IReadOnlyList<ClientPathfinder.Blocker> First, bool Same)> peerSameCache = [];
        // When respawns, co-op or a changed collision policy make a snapshot
        // ambiguous, use the complete construction below. Otherwise update only displaced slots.
        readonly List<(uint Id, bool Blocks, bool Phases, bool Allied, int Size, int Slot, int PlayerSlot)> slots = [];
        readonly List<(uint Id, SpawnedMonster Monster, bool Allied, int Size, int Slot, int PlayerSlot)> corpseSlots = [];
        readonly List<(uint Id, SpawnedMonster Monster, bool Phases, bool Allied, int Size, int Slot, int PlayerSlot)> dormantSlots = [];
        readonly Dictionary<uint, IReadOnlyList<ClientPathfinder.Blocker>> phasing = [];
        uint solo;
        object? revision;
        int dormantVersion = -1;
        int dormantCount = -1;

        bool TryRefresh(Player first, List<(uint Id, SpawnedMonster Monster)> living, double now)
        {
            if (solo != first.Id || slots.Count != living.Count
                || dormantVersion != first.Area.DormantRoster.Version || dormantCount != first.Area.DormantRoster.Count
                || dormantSlots.Count != dormantCount
                || first.KeptCorpseIds.Count != corpseSlots.Count
                || !ReferenceEquals(first.StationaryBlockers, lastStationary)
                || first.StationaryBlockers.Count != lastStationaryCount
                || !ReferenceEquals(first.PlayerStationaryBlockers, separatePlayerView ? lastPlayerStationary : lastStationary)
                || (separatePlayerView && first.PlayerStationaryBlockers.Count != lastPlayerStationaryCount)
                || (first.IsPhasing && (!ReferenceEquals(first.PhasingBlockers, lastPhasing) || first.PhasingBlockers.Count != lastPhasingCount))
                || first.IsPhasing != passThrough.Contains(first.Id)) return false;
            for (int i = 0; i < slots.Count; i++)
            {
                var (id, m) = living[i];
                var slot = slots[i];
                if (id != slot.Id || slot.Blocks != LivingCollision.Blocks(m)
                    || slot.Phases != (LivingCollision.StepsWithBodies(m) && LivingCollision.Phases(m))
                    || slot.Allied != LivingCollision.PlayerPassesThrough(m) || slot.Size != LivingCollision.Size(m))
                    return false;
                if (!slot.Blocks) continue;
                var at = m.Walk.Position(now);
                var old = current[slot.Slot];
                if (at.X == old.X && at.Y == old.Y) continue;
                current.Replace(slot.Slot, new(at.X, at.Y, slot.Size));
                if (slot.PlayerSlot >= 0) playerCurrent.Replace(slot.PlayerSlot, new(at.X, at.Y, slot.Size));
            }
            for (int i = 0; i < corpseSlots.Count; i++)
            {
                var c = corpseSlots[i];
                if (!first.Area.Monsters.TryGetValue(c.Id, out var live) || !ReferenceEquals(live, c.Monster)
                    || !first.CorpseWalks(c.Id, c.Monster)
                    || c.Allied != LivingCollision.PlayerPassesThrough(c.Monster)) return false;
                var body = first.MonsterBody(c.Id, c.Monster, now);
                if (body is not { } b)
                {
                    if (c.Slot >= 0) return false;
                    continue;
                }
                if (c.Slot < 0 || b.Size != c.Size) return false;
                var old = current[c.Slot];
                if (b.X != old.X || b.Y != old.Y)
                {
                    current.Replace(c.Slot, b);
                    if (c.PlayerSlot >= 0) playerCurrent.Replace(c.PlayerSlot, b);
                }
            }
            for (int i = 0; i < dormantSlots.Count; i++)
            {
                var d = dormantSlots[i];
                if (!first.Area.DormantRoster.TryGetValue(d.Id, out var live) || !ReferenceEquals(live, d.Monster)
                    || d.Phases != (LivingCollision.StepsWithBodies(d.Monster) && LivingCollision.Phases(d.Monster))
                    || d.Allied != LivingCollision.PlayerPassesThrough(d.Monster))
                    return false;
                var body = first.MonsterBody(d.Id, d.Monster, now);
                if (body is not { } b)
                {
                    if (d.Slot >= 0) return false;
                    continue;
                }
                if (d.Slot < 0 || b.Size != d.Size) return false;
                var old = current[d.Slot];
                if (b.X != old.X || b.Y != old.Y)
                {
                    current.Replace(d.Slot, b);
                    if (d.PlayerSlot >= 0) playerCurrent.Replace(d.PlayerSlot, b);
                }
            }
            var playerAt = first.Walk.Position(now);
            Move(first.Id, playerAt.X, playerAt.Y);
            return true;
        }

        public void Reset(Player first, Player[] players, WalkingBodies sample,
            IReadOnlyDictionary<uint, TotemState.Totem> movingTotems, bool anyCorpses, double now)
        {
            bool simple = players.Length == 1 && first.Connection.PlayerSent && first.PlayerLife > 0
                && movingTotems.Count == 0;
            if (simple && revision == sample.Revision && TryRefresh(first, sample.Changing, now)) return;
            var living = sample.Living;
            revision = null;
            slots.Clear();
            corpseSlots.Clear();
            dormantSlots.Clear();
            var stationary = first.StationaryBlockers;
            var playerStationary = first.PlayerStationaryBlockers;
            if (!ReferenceEquals(stationary, lastStationary) || stationary.Count != lastStationaryCount)
            {
                fixedSet.Reset(stationary);
                lastStationary = stationary;
                lastStationaryCount = stationary.Count;
            }
            bool separateFixed = !ReferenceEquals(stationary, playerStationary);
            separatePlayerView = separateFixed || movingTotems.Count > 0;
            current.Reset(stationary);
            if (separatePlayerView)
            {
                if (!ReferenceEquals(playerStationary, lastPlayerStationary) || playerStationary.Count != lastPlayerStationaryCount)
                {
                    playerFixedSet.Reset(playerStationary);
                    lastPlayerStationary = playerStationary;
                    lastPlayerStationaryCount = playerStationary.Count;
                }
                playerCurrent.Reset(playerStationary);
            }
            index.Clear();
            if (playerIndex.Count > 0) playerIndex.Clear();
            playerIds.Clear();
            passThrough.Clear();
            phasing.Clear();
            if (peerPlayerViews.Count > 0) peerPlayerViews.Clear();
            lastPhasing = first.PhasingBlockers;
            lastPhasingCount = lastPhasing.Count;

            void PromoteToSeparatePlayerView()
            {
                if (separatePlayerView) return;
                separatePlayerView = true;
                if (!ReferenceEquals(playerStationary, lastPlayerStationary) || playerStationary.Count != lastPlayerStationaryCount)
                {
                    playerFixedSet.Reset(playerStationary);
                    lastPlayerStationary = playerStationary;
                    lastPlayerStationaryCount = playerStationary.Count;
                }
                playerCurrent.Reset(current);
                foreach (var (k, v) in index) playerIndex[k] = v;
            }

            for (int i = 0; i < players.Length; i++)
            {
                var p = players[i];
                if (!p.Connection.PlayerSent || p.PlayerLife == 0) continue;
                playerIds.Add(p.Id);
                if (p.IsPhasing) { passThrough.Add(p.Id); phasing[p.Id] = p.PhasingBlockers; continue; }
                var at = p.Walk.Position(now);
                ClientPathfinder.Blocker body = new(at.X, at.Y, LivingCollision.PlayerSize);
                index[p.Id] = current.Add(body);
                if (separatePlayerView) playerIndex[p.Id] = playerCurrent.Add(body);
            }
            for (int i = 0; i < living.Count; i++)
            {
                var (id, m) = living[i];
                if (LivingCollision.StepsWithBodies(m) && LivingCollision.Phases(m)) passThrough.Add(id);
                if (LivingCollision.Blocks(m))
                {
                    var p = m.Walk.Position(now);
                    ClientPathfinder.Blocker body = new(p.X, p.Y, LivingCollision.Size(m));
                    if (LivingCollision.PlayerPassesThrough(m))
                    {
                        PromoteToSeparatePlayerView();
                        index[id] = current.Add(body);
                    }
                    else
                    {
                        index[id] = current.Add(body);
                        if (separatePlayerView) playerIndex[id] = playerCurrent.Add(body);
                    }
                }
            }
            foreach (var (id, totem) in movingTotems)
            {
                var at = totem.Movement!.Path.Position(now);
                index[id] = current.Add(new(at.X, at.Y, totem.BodySize));
            }
            if (anyCorpses)
            {
                for (int pi = 0; pi < players.Length; pi++)
                {
                    var p = players[pi];
                    if (!p.HasCorpses) continue;
                    foreach (uint id in p.KeptCorpseIds)
                    {
                        if (index.ContainsKey(id))
                        {
                            if (simple) simple = false;
                            continue;
                        }
                        if (!first.Area.Monsters.TryGetValue(id, out var m))
                        {
                            if (simple) simple = false;
                            continue;
                        }
                        if (p.MonsterBody(id, m, now) is { } found)
                        {
                            int cSlot;
                            int pSlot = -1;
                            bool allied = LivingCollision.PlayerPassesThrough(m);
                            if (allied)
                            {
                                PromoteToSeparatePlayerView();
                                cSlot = current.Add(found);
                                index[id] = cSlot;
                            }
                            else
                            {
                                cSlot = current.Add(found);
                                index[id] = cSlot;
                                if (separatePlayerView) playerIndex[id] = pSlot = playerCurrent.Add(found);
                            }
                            if (simple) corpseSlots.Add((id, m, allied, found.Size, cSlot, pSlot));
                        }
                        else if (simple)
                        {
                            corpseSlots.Add((id, m, LivingCollision.PlayerPassesThrough(m), -1, -1, -1));
                        }
                    }
                }
            }
            if (first.Area.DormantRoster.Count > 0)
            {
                foreach (var (id, m) in first.Area.DormantRoster)
                {
                    bool phases = LivingCollision.StepsWithBodies(m) && LivingCollision.Phases(m);
                    if (phases) passThrough.Add(id);
                    bool allied = LivingCollision.PlayerPassesThrough(m);
                    int dSlot = -1, pSlot = -1, dSize = -1;
                    for (int pi = 0; pi < players.Length; pi++)
                        if (players[pi].MonsterBody(id, m, now) is { } found)
                        {
                            dSize = found.Size;
                            if (allied)
                            {
                                PromoteToSeparatePlayerView();
                                dSlot = current.Add(found);
                                index[id] = dSlot;
                            }
                            else
                            {
                                dSlot = current.Add(found);
                                index[id] = dSlot;
                                if (separatePlayerView) playerIndex[id] = pSlot = playerCurrent.Add(found);
                            }
                            break;
                        }
                    if (simple) dormantSlots.Add((id, m, phases, allied, dSize, dSlot, pSlot));
                }
            }
            if (simple)
            {
                solo = first.Id;
                dormantVersion = first.Area.DormantRoster.Version;
                dormantCount = first.Area.DormantRoster.Count;
                slots.Clear();
                foreach (var (id, m) in sample.Changing)
                {
                    bool blocks = index.TryGetValue(id, out int slot);
                    slots.Add((id, blocks, passThrough.Contains(id), LivingCollision.PlayerPassesThrough(m), LivingCollision.Size(m),
                        slot, separatePlayerView ? playerIndex.GetValueOrDefault(id, -1) : -1));
                }
                if (separatePlayerView && corpseSlots.Count > 0)
                {
                    for (int ci = 0; ci < corpseSlots.Count; ci++)
                    {
                        var c = corpseSlots[ci];
                        if (c.Slot >= 0)
                            corpseSlots[ci] = c with { PlayerSlot = playerIndex.GetValueOrDefault(c.Id, -1) };
                    }
                }
                if (separatePlayerView && dormantSlots.Count > 0)
                {
                    for (int di = 0; di < dormantSlots.Count; di++)
                    {
                        var d = dormantSlots[di];
                        if (d.Slot >= 0)
                            dormantSlots[di] = d with { PlayerSlot = playerIndex.GetValueOrDefault(d.Id, -1) };
                    }
                }
                revision = sample.Revision;
            }
            if (players.Length > 1)
            {
                if (peerPlayerViewPool.Count > players.Length * 2 + 8) peerPlayerViewPool.Clear();
                if (peerSameCache.Count > players.Length * 2 + 8) peerSameCache.Clear();
                for (int i = 0; i < players.Length; i++)
                {
                    var p = players[i];
                    if (!p.Connection.PlayerSent || p.PlayerLife == 0 || p.IsPhasing) continue;
                    var peerStationary = p.PlayerStationaryBlockers;
                    bool same;
                    if (peerSameCache.TryGetValue(p.Id, out var cached)
                        && ReferenceEquals(cached.Peer, peerStationary)
                        && ReferenceEquals(cached.First, playerStationary))
                    {
                        same = cached.Same;
                    }
                    else
                    {
                        same = SameBlockers(peerStationary, playerStationary);
                        peerSameCache[p.Id] = (peerStationary, playerStationary, same);
                    }
                    if (same) continue;
                    if (!peerPlayerViewPool.TryGetValue(p.Id, out var pooled))
                        peerPlayerViewPool[p.Id] = pooled = (new BlockerSet(), []);
                    var (peerSet, peerIdx) = pooled;
                    peerSet.Reset(peerStationary);
                    peerIdx.Clear();
                    for (int j = 0; j < players.Length; j++)
                    {
                        var other = players[j];
                        if (other.Id == p.Id || !other.Connection.PlayerSent || other.PlayerLife == 0 || other.IsPhasing) continue;
                        var at = other.Walk.Position(now);
                        peerIdx[other.Id] = peerSet.Add(new(at.X, at.Y, LivingCollision.PlayerSize));
                    }
                    for (int j = 0; j < living.Count; j++)
                    {
                        var (mid, m) = living[j];
                        if (!LivingCollision.Blocks(m) || LivingCollision.PlayerPassesThrough(m)) continue;
                        var at = m.Walk.Position(now);
                        peerIdx[mid] = peerSet.Add(new(at.X, at.Y, LivingCollision.Size(m)));
                    }
                    if (anyCorpses)
                    {
                        for (int pi = 0; pi < players.Length; pi++)
                        {
                            var cp = players[pi];
                            if (!cp.HasCorpses) continue;
                            foreach (uint cid in cp.KeptCorpseIds)
                            {
                                if (peerIdx.ContainsKey(cid) || !first.Area.Monsters.TryGetValue(cid, out var cm)
                                    || LivingCollision.PlayerPassesThrough(cm)) continue;
                                if (cp.MonsterBody(cid, cm, now) is { } found)
                                    peerIdx[cid] = peerSet.Add(found);
                            }
                        }
                    }
                    if (first.Area.DormantRoster.Count > 0)
                    {
                        foreach (var (did, dm) in first.Area.DormantRoster)
                        {
                            if (peerIdx.ContainsKey(did) || LivingCollision.PlayerPassesThrough(dm)) continue;
                            for (int pi = 0; pi < players.Length; pi++)
                                if (players[pi].MonsterBody(did, dm, now) is { } found)
                                {
                                    peerIdx[did] = peerSet.Add(found);
                                    break;
                                }
                        }
                    }
                    peerPlayerViews[p.Id] = (peerSet, peerIdx);
                }
            }
        }

        static bool SameBlockers(IReadOnlyList<ClientPathfinder.Blocker> a, IReadOnlyList<ClientPathfinder.Blocker> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Count != b.Count) return false;
            for (int k = 0; k < a.Count; k++)
                if (a[k] != b[k]) return false;
            return true;
        }

        static IReadOnlyList<ClientPathfinder.Blocker> ViewFor(BlockerSet set, List<IReadOnlyList<ClientPathfinder.Blocker>?> cache, int slot)
        {
            while (cache.Count <= slot) cache.Add(null);
            return cache[slot] ??= set.Without(slot);
        }

        public IReadOnlyList<ClientPathfinder.Blocker> For(uint self)
        {
            if (phasing.TryGetValue(self, out var phased)) return phased;
            if (peerPlayerViews.TryGetValue(self, out var peer)) return peer.Set;
            if (separatePlayerView && playerIds.Contains(self))
            {
                if (passThrough.Contains(self)) return playerFixedSet;
                if (!playerIndex.TryGetValue(self, out int pi)) return playerCurrent;
                return ViewFor(playerCurrent, playerViews, pi);
            }
            if (passThrough.Contains(self)) return fixedSet;
            if (!index.TryGetValue(self, out int i)) return current;
            return ViewFor(current, currentViews, i);
        }

        public void Move(uint id, int x, int y)
        {
            if (index.TryGetValue(id, out int i))
                current.Replace(i, new(x, y, current[i].Size));
            if (separatePlayerView && playerIndex.TryGetValue(id, out int pi))
                playerCurrent.Replace(pi, new(x, y, playerCurrent[pi].Size));
            if (peerPlayerViews.Count > 0)
                foreach (var (set, idx) in peerPlayerViews.Values)
                    if (idx.TryGetValue(id, out int slot)) set.Replace(slot, new(x, y, set[slot].Size));
        }

        public void Remove(uint id)
        {
            revision = null;
            if (index.Remove(id, out int i)) current.Remove(i);
            if (separatePlayerView && playerIndex.Remove(id, out int pi)) playerCurrent.Remove(pi);
            if (peerPlayerViews.Count > 0)
                foreach (var (set, idx) in peerPlayerViews.Values)
                    if (idx.Remove(id, out int slot)) set.Remove(slot);
        }
    }
}

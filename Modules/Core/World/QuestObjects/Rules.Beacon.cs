using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    const string BeaconRefueled = "a6q1-RefueledBeacon", BeaconDelivered = "a6q1-DeliveredFlag";
    const double BeaconSpeed = 13, BeaconRollbackSpeed = BeaconSpeed * 0.5, BeaconRollbackDelay = 1.0;
    const string BeaconRailsState = "BeaconRailsSpawned";
    const string BeaconTimerGears = "Metadata/Terrain/Labyrinth/Objects/Puzzle_Parts/TimerGears";
    const string BeaconTotemVariety = "Metadata/Monsters/Totems/MonsterTotemBeacon";              // MV 219
    const string BeaconPirateVariety = "Metadata/Monsters/GhostPirates/GhostPirateBeacon";        // MV 210
    const string BeaconCaptainVariety = "Metadata/Monsters/GhostPirates/GhostPirateBeaconBoss";   // MV 211
    static readonly string[] BeaconStatues =
    [
        "Metadata/Monsters/Statue/BeaconStoneStatueFemaleMaul",       // MV 1942
        "Metadata/Monsters/Statue/BeaconStoneStatueMaleMaul",         // MV 1943
        "Metadata/Monsters/Statue/BeaconStoneStatueFemaleBow",        // MV 1944
        "Metadata/Monsters/Statue/BeaconStoneStatueMaleBow",          // MV 1945
        "Metadata/Monsters/Statue/BeaconStoneStatueLargeMaleSpear",   // MV 1946
        "Metadata/Monsters/Statue/BeaconStoneStatueLargeFemaleSpear", // MV 1947
    ];
    const int MaxBeaconCaptainsPerInstance = 3;
    const string BeaconCircle = "Metadata/Effects/Spells/monsters_effects/labyrinth/skeleton_king/circles_of_virtue/aoe_circle.ao";
    // BeaconPayload attaches the PedestalBuffZone art. MiscAnimated stores its radius in world units.
    static double BeaconEscortRadius => (global::Game.Art.ArtRadius(BeaconCircle) ?? 250) * 23d / 250;
    static string BeaconCartFlag(GlyphQuest.Placement at) => Quests.InstanceFlag($"BeaconCart:{at.X}:{at.Y}");
    static string BeaconCaptainFlag(int index) => Quests.InstanceFlag($"BeaconCaptain:{index}");
    static string BeaconTimerGearSceneKey(GlyphQuest.Placement at) => $"BeaconTimerGears:{at.X}:{at.Y}";
    static readonly RuleTable<Player, BeaconView> BeaconViews = new();
    static readonly RuleTable<InstanceState, BeaconRun> BeaconRuns = new();

    internal sealed class BeaconCart(GlyphQuest.Placement start, RailEscort walk, double lastUpdate = 0)
    {
        public double LastUpdate = lastUpdate;
        public readonly GlyphQuest.Placement Start = start;
        public (int X, int Y) End { get; init; }
        public readonly RailEscort Walk = walk;
        public bool Moving { get; private set; }
        public bool RollingBack { get; private set; }
        public bool InMotion => Moving || RollingBack;
        double unattendedSeconds;

        public (int X, int Y) CommandTarget { get; private set; }
        public double CommandSeconds { get; private set; }

        public void Update(double elapsed, IReadOnlyList<(int X, int Y)> escorts)
        {
            // Only simulate the part of this leg which was actually sent to the client.
            if (Moving) Walk.AdvanceCurrentLeg(Math.Min(elapsed, CommandSeconds));
            else if (RollingBack) Walk.RetreatCurrentLeg(Math.Min(elapsed, CommandSeconds), BeaconRollbackSpeed);
            // An order that ran to the leg's end can leave the cart a hair short of the corner (its seconds times the
            // speed, rounded). That is the corner: the cart turns it, or the hair would count as not moving and the cart
            // would never take the next leg (seen live at the Beacon, 2026-11-14).
            var (cx, cy) = Walk.Position;
            if (!Walk.Complete && Math.Abs(Walk.Destination.X - cx) + Math.Abs(Walk.Destination.Y - cy) < 0.01)
                Walk.AdvanceCurrentLeg(0.02 / Walk.Speed);
            else if (RollingBack && !Walk.Complete && !Walk.AtStart
                && Math.Abs(Walk.RetreatDestination.X - cx) + Math.Abs(Walk.RetreatDestination.Y - cy) < 0.01)
                Walk.RetreatCurrentLeg(0.02 / BeaconRollbackSpeed, BeaconRollbackSpeed);
            var (x, y) = Walk.Position;
            if (Walk.Complete)
            {
                Moving = false;
                RollingBack = false;
                unattendedSeconds = 0;
                CommandSeconds = 0;
                CommandTarget = ((int)Math.Round(x), (int)Math.Round(y));
                return;
            }
            var (tx, ty) = Walk.Destination;
            double dx = tx - x, dy = ty - y, length = Math.Sqrt(dx * dx + dy * dy);
            double reach = 0, radius = BeaconEscortRadius;
            if (length > 0)
                foreach (var p in escorts)
                {
                    double px = p.X - x, py = p.Y - y, squared = px * px + py * py;
                    if (squared > radius * radius) continue;
                    // Exit of this straight rail from the escort's visible circle.
                    double projection = (px * dx + py * dy) / length;
                    double exit = projection + Math.Sqrt(Math.Max(0, projection * projection + radius * radius - squared));
                    reach = Math.Max(reach, Math.Min(length, exit));
                }
            if (reach > 0.001)
            {
                Moving = true;
                RollingBack = false;
                unattendedSeconds = 0;
                CommandSeconds = reach / Walk.Speed;
                CommandTarget = ((int)Math.Round(x + dx * reach / length), (int)Math.Round(y + dy * reach / length));
                return;
            }
            Moving = false;
            unattendedSeconds += elapsed;
            if (!Walk.AtStart && unattendedSeconds >= BeaconRollbackDelay)
            {
                var (rx, ry) = Walk.RetreatDestination;
                double rdx = rx - x, rdy = ry - y, rlen = Math.Sqrt(rdx * rdx + rdy * rdy);
                if (rlen > 0.001)
                {
                    RollingBack = true;
                    CommandSeconds = rlen / BeaconRollbackSpeed;
                    CommandTarget = (rx, ry);
                    return;
                }
            }
            RollingBack = false;
            CommandSeconds = 0;
            CommandTarget = ((int)Math.Round(x), (int)Math.Round(y));
        }
    }
    sealed class BeaconRun
    {
        public readonly SemaphoreSlim Gate = new(1);
        public readonly List<BeaconCart> Carts = [];
        public readonly List<uint> CartIds = [];
        public readonly List<(uint Id, string SceneKey, int CartIndex, int TrIdx)> TimerGears = [];
        public readonly List<WeakReference<Player>> Players = [];
        public readonly Dictionary<uint, ((int X, int Y) Target, bool Moving, bool RollingBack)> ShownMoves = [];
        public readonly Dictionary<uint, byte> ShownStates = [];
        public readonly HashSet<uint> EscortAdds = [];
        public List<GlyphQuest.Placement> Controllers = [], Spawners = [];
        public double LastAt, NextEscortWave;
        public bool Loaded;
    }
    sealed class BeaconView
    {
        public readonly List<uint> Carts = [];
        public bool Loaded;
    }

    internal static bool CanUseBeacon(Player player, string type) => player.Layout.Id != Act6Areas.Beacon || type switch
    {
        Act6Objects.BeaconLever => BeaconRuns.TryGetValue(player.Instance, out var run) && run.Carts.Count == 2 && run.Carts.All(c => c.Walk.Complete),
        Act6Objects.BeaconStatue => player.Instance.HasState(Act6Objects.BeaconIgnited),
        _ => true,
    };

    internal static async Task TickBeacon(Player player)
    {
        if (player.Layout.Id != Act6Areas.Beacon || !player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        var run = BeaconRuns.GetValue(player.Instance, _ => new());
        await run.Gate.WaitAsync();
        try
        {
            var view = BeaconViews.GetValue(player, _ => new());
            if (!view.Loaded) await CreateBeacon(player, run, view);
            if (!IsMonsterRunner(player) || run.Carts.Count != 2) return;
            double now = AreaTime(player);
            double seconds = Math.Max(0, now - run.LastAt);
            run.LastAt = now;
            var players = run.Players.Select(w => w.TryGetTarget(out var c) ? c : null)
                .Where(c => c is { Closed: false, LeavingArea: false }).Cast<Player>().ToArray();
            var escorts = players.Where(c => c.PlayerLife > 0 && !c.Paused).Select(c => c.Walk.Position(now)).ToArray();
            (double X, double Y)? movingAt = null;
            foreach (var cart in run.Carts)
            {
                cart.Update(seconds, escorts);
                if (cart.Walk.Complete)
                {
                    player.Instance.Transition(Act6Objects.BeaconPayload, cart.Start.X, cart.Start.Y);
                    player.Instance.SetState(BeaconCartFlag(cart.Start));
                }
                if (cart.Moving)
                {
                    movingAt ??= cart.Walk.Position;
                    await SpawnBeaconGuards(player, run, cart.Walk.Position);
                }
            }
            if (movingAt is { } at && now >= run.NextEscortWave)
            {
                run.NextEscortWave = now + 12;
                await SpawnEscortWave(player, run, at);
            }
            bool refueled = run.Carts.All(c => c.Walk.Complete);
            foreach (var peer in players)
                if (refueled && !ClientHasQuestFlag(peer, BeaconRefueled))
                    await SetQuestFlags(peer, [BeaconRefueled]);
            await ShowBeacon(player, run, players);
        }
        finally { run.Gate.Release(); }
    }

    static async Task CreateBeacon(Player player, BeaconRun run, BeaconView view)
    {
        var placed = CampaignBossHelpers.AreaPlacements(player);
        // Rebind the old quest rules and add missing objects when this module is hot-reloaded in an occupied area.
        foreach (var rule in QuestsOf(player).Objects(Act6Areas.Beacon))
        {
            bool found = false;
            lock (player.QuestObjects)
                foreach (var (id, o) in player.QuestObjects.Where(p => p.Value.Rule.ObjectType == rule.ObjectType).ToArray())
                { player.QuestObjects[id] = (rule, o.At, o.Info); found = true; }
            if (!found)
                foreach (var at in placed.Of(rule.ObjectType)) await CreateQuestObject(player, rule, at);
        }
        var starts = placed.Of(Act6Objects.BeaconPayload);
        if (!run.Loaded)
        {
            var rails = placed.Of(LabyrinthTrials.VisibleRail);
            if (player.Instance.SetState(BeaconRailsState))
            {
                // Spawn the server-only rail corners, ends, cogs and ramp segments (Rail_Visible) once per instance
                // as shared area objects (ViewOf = null) so co-op peers and re-entrants receive them via Area.Objects.
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = null;
                try
                {
                    foreach (var rail in rails)
                    {
                        if (string.IsNullOrEmpty(rail.Model)) continue;
                        uint railId = player.Instance.World.TakeObjectId();
                        await global::Game.SendWorldCreate(player, railId,
                            () => InstanceEntities.CreateObject(railId, InstanceEntities.ObjectTypeHash(rail.Type),
                                LabyrinthTrials.RailBlob(rail.X, rail.Y, rail.Rotation, rail.Model, rail.Z, rail.Flipped)),
                            null, wake: true, awaitBirth: false);
                    }
                }
                finally { Program.ViewOf.Value = prevView; }
            }
            var paths = LabyrinthTrials.RoombaPaths([.. rails.Select(p => (p.X, p.Y))], [.. starts.Select(p => (p.X, p.Y, p.Rotation))]);
            for (int i = 0; i < starts.Count; i++)
            {
                if (paths[i] is not { Ring: false } path) continue;
                var start = starts[i];
                var points = path.Rails.ToList();
                static double Distance((int X, int Y) p, GlyphQuest.Placement a) => Math.Pow(p.X - a.X, 2) + Math.Pow(p.Y - a.Y, 2);
                if (Distance(points[^1], start) < Distance(points[0], start)) points.Reverse();
                // Each route ends at its straight rail beside the tank's ramp, before the shared central gap.
                int end = points.FindIndex(1, p => rails.Any(r => r.X == p.X && r.Y == p.Y && r.Model.Contains("rail_straight", StringComparison.OrdinalIgnoreCase)));
                if (end < 1) continue;
                points = points.Take(end + 1).ToList();
                var walk = new RailEscort(points, BeaconSpeed);
                (int X, int Y)? old = null;
                lock (player.QuestObjects)
                {
                    var payloads = player.QuestObjects.Where(p => p.Value.Rule.ObjectType == Act6Objects.BeaconPayload).OrderBy(p => p.Key).ToArray();
                    if (i < payloads.Length) old = (payloads[i].Value.At.X, payloads[i].Value.At.Y);
                }
                if (player.Instance.Transitioned(start.Type, start.X, start.Y) || ClientHasQuestFlag(player, BeaconRefueled) || ClientHasQuestFlag(player, BeaconDelivered))
                    walk.Advance(double.MaxValue, true);
                else if (old is { } at) walk.Restore(at);
                run.Carts.Add(new(start, walk) { End = points[^1] });
            }
            await CreateBeaconTimerGears(player, run, placed.Of(BeaconTimerGears));
            run.Controllers = placed.Of("Metadata/QuestObjects/Act6/BeaconPayload_SpawnController");
            foreach (string suffix in new[] { "GhostPirateSpawner", "GhostPirateSpawnerMagic", "GhostPirateSpawnerRare", "GhostTotemSpawner" })
                run.Spawners.AddRange(placed.Of("Metadata/QuestObjects/Act6/BeaconPayload_" + suffix));
            run.LastAt = AreaTime(player);
            run.NextEscortWave = run.LastAt + 6;
            run.Loaded = true;
            Console.WriteLine($"[gateway] Beacon: {run.Carts.Count}/2 fuel carts, {run.TimerGears.Count} timer gears, {run.Controllers.Count} encounter triggers");
        }
        var info = QuestObjectTypes.Find(Act6Objects.BeaconPayload) ?? throw new InvalidOperationException("BeaconPayload metadata missing");
        for (int i = 0; i < run.Carts.Count; i++)
        {
            var cart = run.Carts[i];
            var at = cart.Walk.Position;
            var position = cart.Start with { X = (int)Math.Round(at.X), Y = (int)Math.Round(at.Y) };
            uint id = i < run.CartIds.Count ? run.CartIds[i] : 0;
            if (id == 0)
            {
                lock (player.QuestObjects)
                    id = player.QuestObjects.Where(p => p.Value.Rule.ObjectType == Act6Objects.BeaconPayload).OrderBy(p => p.Key).Skip(i).Select(p => p.Key).FirstOrDefault();
                if (id == 0)
                {
                    id = player.Instance.World.TakeObjectId();
                    lock (player.QuestObjects)
                        player.QuestObjects[id] = (new Quests.ObjectRule(Act6Areas.Beacon, Act6Objects.BeaconPayload, BeaconCartFlag(cart.Start)), position, info);
                    var prevCartView = Program.ViewOf.Value;
                    Program.ViewOf.Value = null;
                    try
                    {
                        await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Act6Objects.BeaconPayload),
                            new QuestObject(position.X, position.Y, info.Components, position.Rotation, position.Z,
                                TransitionState: (byte)(cart.Walk.Complete ? 2 : 1), Team: 4).Blob()),
                                    $"[Beacon] fuel cart at ({position.X}, {position.Y})", wake: true, awaitBirth: false);
                    }
                    finally { Program.ViewOf.Value = prevCartView; }
                }
                run.CartIds.Add(id);
            }
            else
            {
                // SendWorldCreate already recorded this cart in Area.Objects for late joiners; just register locally.
                lock (player.QuestObjects)
                    player.QuestObjects.TryAdd(id, (new Quests.ObjectRule(Act6Areas.Beacon, Act6Objects.BeaconPayload, BeaconCartFlag(cart.Start)), position, info));
            }
            lock (player.QuestObjects)
                if (player.QuestObjects.TryGetValue(id, out var shown))
                    player.QuestObjects[id] = (shown.Rule with { TransitionedBy = BeaconCartFlag(cart.Start) }, shown.At, shown.Info);
            view.Carts.Add(id);
        }
        if (ClientHasQuestFlag(player, BeaconDelivered)) player.Instance.SetState(Act6Objects.BeaconIgnited);
        if (!run.Players.Any(w => w.TryGetTarget(out var peer) && !peer.Closed && !peer.LeavingArea))
        {
            run.LastAt = AreaTime(player);
            foreach (var cart in run.Carts) cart.Update(0, []);
        }
        run.Players.RemoveAll(w => !w.TryGetTarget(out var peer) || peer.Closed || peer.LeavingArea);
        if (!run.Players.Any(w => w.TryGetTarget(out var peer) && ReferenceEquals(peer, player)))
            run.Players.Add(new(player));
        view.Loaded = true;
    }

    static async Task ShowBeacon(Player runner, BeaconRun run, Player[] players)
    {
        int delivered = run.Carts.Count(c => c.Walk.Complete);
        bool flag = players.Any(p => ClientHasQuestFlag(p, BeaconDelivered));
        bool lit = flag || runner.Instance.HasState(Act6Objects.BeaconIgnited);
        for (int i = 0; i < Math.Min(run.Carts.Count, run.CartIds.Count); i++)
        {
            var cart = run.Carts[i];
            uint id = run.CartIds[i];
            var at = cart.Walk.Position;
            var cell = ((int)Math.Round(at.X), (int)Math.Round(at.Y));
            foreach (var peer in players)
                lock (peer.QuestObjects)
                    if (peer.QuestObjects.TryGetValue(id, out var o))
                        peer.QuestObjects[id] = (o.Rule, o.At with { X = cell.Item1, Y = cell.Item2 }, o.Info);
            var movement = (cart.CommandTarget, cart.Moving, cart.RollingBack);
            if (!run.ShownMoves.TryGetValue(id, out var shown) || shown != movement)
            {
                run.ShownMoves[id] = movement;
                var target = cart.CommandTarget;
                bool inMotion = cart.InMotion;
                float seconds = inMotion ? (float)Math.Max(0.05, cart.CommandSeconds) : 0.05f;
                var move = InstanceProtocol.MoveTo(id, target.Item1, target.Item2, seconds, InstanceProtocol.FollowTerrain);
                // Keep the cart facing forward along the rail both while advancing and while rolling back.
                float heading = cart.RollingBack
                    ? (float)Math.Atan2(at.X - target.Item1, target.Item2 - at.Y)
                    : (float)Math.Atan2(target.Item1 - at.X, at.Y - target.Item2);
                string verb = cart.Moving ? "moving" : cart.RollingBack ? "rolling back" : "stopped";
                await global::Game.SendWorldRecords(runner, id, () => inMotion
                    ? [InstanceProtocol.Orientation(id, heading), move]
                    : [move],
                    $"[Beacon] cart {i + 1} {verb} at {cell}, target {target}");
            }
            await BeaconState(runner, run, id, (byte)(cart.Walk.Complete ? 2 : 1));
        }
        (uint Id, string Type)[] objects;
        lock (runner.QuestObjects) objects = [.. runner.QuestObjects.Select(p => (p.Key, p.Value.Rule.ObjectType))];
        foreach (var (id, type) in objects)
        {
            byte state = type switch
            {
                Act6Objects.BeaconFuelTank => (byte)(1 + delivered),
                Act6Objects.BeaconLever => (byte)(lit ? 3 : delivered == 2 ? 2 : 1),
                Act6Objects.BeaconFlame or Act6Objects.BeaconStatue => (byte)(flag ? 3 : lit ? 2 : 1),
                Act6Objects.BeaconShip => (byte)(flag ? 2 : 1),
                _ => 0,
            };
            if (state > 0) await BeaconState(runner, run, id, state);
        }
        foreach (var (gearId, sceneKey, cartIndex, trIdx) in run.TimerGears)
        {
            byte state = (byte)(cartIndex >= 0 && cartIndex < run.Carts.Count && run.Carts[cartIndex].Walk.Complete ? 2 : 1);
            if (run.ShownStates.TryGetValue(gearId, out var prev) && prev == state) continue;
            var prevGearView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                if (runner.Instance.World.SceneObjects.TryGetValue(sceneKey, out var entry))
                {
                    var updated = entry.Object with { TransitionState = state };
                    runner.Instance.World.SceneObjects[sceneKey] = (entry.Id, entry.Type, updated);
                    runner.Area.Objects.ReplaceCreate(gearId,
                        InstanceEntities.CreateObject(gearId, InstanceEntities.ObjectTypeHash(BeaconTimerGears), updated.Blob()),
                        $"[Beacon] TimerGears 0x{gearId:x} create state {state}");
                }
                await global::Game.SendWorldRecord(runner, gearId,
                    InstanceEntities.TransitionableUpdate(gearId, (byte)trIdx, state),
                    $"[Beacon] TimerGears 0x{gearId:x} state {state}");
            }
            finally { Program.ViewOf.Value = prevGearView; }
            run.ShownStates[gearId] = state;
        }
    }

    static async Task CreateBeaconTimerGears(Player player, BeaconRun run, List<GlyphQuest.Placement> gears)
    {
        if (gears.Count == 0
            || QuestObjectTypes.Find(BeaconTimerGears) is not { } info
            || !QuestObject.CanSerialize(info.Components))
            return;
        int trIdx = QuestObject.TransitionableIndex(info.Components);
        if (trIdx < 0) return;

        var usedCarts = new HashSet<int>();
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        try
        {
            foreach (var gear in gears)
            {
                int cartIndex = -1;
                double bestDist = double.PositiveInfinity;
                for (int i = 0; i < run.Carts.Count; i++)
                {
                    if (usedCarts.Contains(i)) continue;
                    var anchor = run.Carts[i].End != default ? run.Carts[i].End : (run.Carts[i].Start.X, run.Carts[i].Start.Y);
                    double dx = anchor.X - gear.X, dy = anchor.Y - gear.Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 < bestDist) { bestDist = d2; cartIndex = i; }
                }
                if (cartIndex >= 0) usedCarts.Add(cartIndex);

                byte state = (byte)(cartIndex >= 0 && run.Carts[cartIndex].Walk.Complete ? 2 : 1);
                string sceneKey = BeaconTimerGearSceneKey(gear);
                if (player.Instance.World.SceneObjects.TryGetValue(sceneKey, out var existing))
                {
                    if (!player.Area.Objects.Has(existing.Id))
                    {
                        var objToUse = existing.Object.TransitionState == state
                            ? existing.Object
                            : existing.Object with { TransitionState = state };
                        if (!ReferenceEquals(objToUse, existing.Object))
                            player.Instance.World.SceneObjects[sceneKey] = (existing.Id, existing.Type, objToUse);
                        await global::Game.SendWorldCreate(player, existing.Id,
                            () => InstanceEntities.CreateObject(existing.Id, InstanceEntities.ObjectTypeHash(BeaconTimerGears), objToUse.Blob()),
                            $"[Beacon] TimerGears at ({gear.X}, {gear.Y})", wake: true, awaitBirth: false);
                        run.TimerGears.Add((existing.Id, sceneKey, cartIndex, trIdx));
                        run.ShownStates[existing.Id] = objToUse.TransitionState;
                    }
                    else
                    {
                        // Keep the retained TransitionState in ShownStates so ShowBeacon detects any mismatch
                        // with the cart's restored state and performs both ReplaceCreate and TransitionableUpdate.
                        run.TimerGears.Add((existing.Id, sceneKey, cartIndex, trIdx));
                        run.ShownStates[existing.Id] = existing.Object.TransitionState;
                    }
                    continue;
                }

                string? model = info.OwnModel ? null : (string.IsNullOrEmpty(gear.Model) ? info.Model : gear.Model);
                uint id = player.Instance.World.TakeObjectId();
                var obj = new QuestObject(gear.X, gear.Y, info.Components, gear.Rotation, gear.Z, model, TransitionState: state)
                {
                    Flipped = gear.Flipped,
                    Scale = gear.Scale > 0 && float.IsFinite(gear.Scale) ? gear.Scale : 1f,
                };
                player.Instance.World.SceneObjects[sceneKey] = (id, BeaconTimerGears, obj);
                await global::Game.SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeaconTimerGears), obj.Blob()),
                    $"[Beacon] TimerGears at ({gear.X}, {gear.Y})", wake: true, awaitBirth: false);
                run.TimerGears.Add((id, sceneKey, cartIndex, trIdx));
                run.ShownStates[id] = state;
            }
        }
        finally { Program.ViewOf.Value = prevView; }
    }

    static bool TryReserveBeaconCaptain(InstanceState instance)
    {
        for (int i = 0; i < MaxBeaconCaptainsPerInstance; i++)
            if (instance.SetState(BeaconCaptainFlag(i))) return true;
        return false;
    }

    static async Task BeaconState(Player runner, BeaconRun run, uint id, byte state)
    {
        if (run.ShownStates.TryGetValue(id, out var previous) && previous == state) return;
        int component;
        lock (runner.QuestObjects) component = runner.QuestObjects.TryGetValue(id, out var o) ? QuestObject.TransitionableIndex(o.Info.Components) : -1;
        if (component < 0) return;
        await global::Game.SendWorldRecord(runner, id, InstanceEntities.TransitionableUpdate(id, (byte)component, state), $"[Beacon] 0x{id:x} state {state}");
        run.ShownStates[id] = state;
    }

    static async Task SpawnBeaconGuards(Player player, BeaconRun run, (double X, double Y) at)
    {
        if (Environment.GetEnvironmentVariable("Game_MONSTERS") == "0") return;
        var rng = AreaRng(player);
        foreach (var trigger in run.Controllers.Where(p => Math.Pow(p.X - at.X, 2) + Math.Pow(p.Y - at.Y, 2) <= 14 * 14))
        {
            if (!player.Instance.Transition(trigger.Type, trigger.X, trigger.Y)) continue;
            int spawnIndex = 0;
            foreach (var spawn in run.Spawners.Where(p => ReferenceEquals(run.Controllers.MinBy(t => Math.Pow(t.X - p.X, 2) + Math.Pow(t.Y - p.Y, 2)), trigger)))
            {
                bool totem = spawn.Type.EndsWith("GhostTotemSpawner", StringComparison.Ordinal);
                bool isRare = spawn.Type.EndsWith("Rare", StringComparison.Ordinal);
                bool isMagic = spawn.Type.EndsWith("Magic", StringComparison.Ordinal);
                string monster;
                MonsterRarity rarity;
                if (totem)
                {
                    monster = BeaconTotemVariety;
                    rarity = MonsterRarity.Normal;
                }
                else if (isRare && TryReserveBeaconCaptain(player.Instance))
                {
                    monster = BeaconCaptainVariety;
                    rarity = MonsterRarity.Unique;
                }
                else
                {
                    monster = (spawnIndex++ % 3) == 1
                        ? BeaconStatues[rng.Next(BeaconStatues.Length)]
                        : BeaconPirateVariety;
                    rarity = isRare ? MonsterRarity.Rare : isMagic ? MonsterRarity.Magic : MonsterRarity.Normal;
                }
                var variety = Monsters.Find(monster) is { Supported: true } found
                    ? found
                    : Monsters.Find(BeaconPirateVariety);
                if (variety is not { Supported: true }) continue;
                var pos = player.Layout.Near((spawn.X, spawn.Y));
                await SpawnMonster(player, variety, 49, rarity, pos.X, pos.Y,
                    instanceOwned: true,
                    owned: (mid, m) => { m.NoRewards = true; m.Aggro = true; run.EscortAdds.Add(mid); });
            }
            Console.WriteLine($"[gateway] Beacon encounter at ({trigger.X}, {trigger.Y})");
        }
    }

    static async Task SpawnEscortWave(Player player, BeaconRun run, (double X, double Y) at)
    {
        if (Environment.GetEnvironmentVariable("Game_MONSTERS") == "0") return;
        run.EscortAdds.RemoveWhere(id => !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0);
        if (run.EscortAdds.Count >= 12) return;
        int count = Math.Min(3, 12 - run.EscortAdds.Count);
        var center = ((int)Math.Round(at.X), (int)Math.Round(at.Y));
        var rng = AreaRng(player);
        for (int i = 0; i < count; i++)
        {
            string kind = i == 1 ? BeaconStatues[rng.Next(BeaconStatues.Length)] : BeaconPirateVariety;
            var variety = Monsters.Find(kind) is { Supported: true } found
                ? found
                : Monsters.Find(BeaconPirateVariety);
            if (variety is not { Supported: true }) continue;
            double angle = rng.NextDouble() * Math.Tau;
            var pos = CampaignBossHelpers.RingSpot(player, center, angle, 18 + rng.Next(10));
            await SpawnMonster(player, variety, 49, MonsterRarity.Normal, pos.X, pos.Y,
                instanceOwned: true,
                owned: (mid, m) => { m.NoRewards = true; m.Aggro = true; run.EscortAdds.Add(mid); });
        }
    }
}

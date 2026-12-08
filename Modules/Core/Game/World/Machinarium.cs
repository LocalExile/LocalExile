using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class Machinarium
{
    internal const string Area = "MapWorldsMazeUnique";
    internal const int BossRow = 3439;
    internal const int ArmsRow = 3440;
    const string Objects = "Metadata/Terrain/EndGame/MapMachinarium/Objects/";
    const string AltarType = "Metadata/Monsters/IncaShadowBoss/IncaBossSpawnerDoryani";
    const string Rail = "Metadata/Terrain/Labyrinth/Traps/Rail_";
    const int Reach = 3;
    const string SaveKey = "machinarium-deliveries";
    static readonly string[] ArmNames = ["Laser", "Minion", "Slam"];
    static readonly int[] SlamEffects = [8911, 8912, 8913];
    static readonly Store<InstanceState, Encounter> Runs = new();

    internal sealed record Route(PlacedTileObject Payload, PlacedTileObject[] Rail, PlacedTileObject[] Buttons);
    internal sealed record Layout(PlacedTileObject Altar, Route[] Routes);

    sealed class Fixture(PlacedTileObject at, QuestObjectTypes.Info type, StateMachineData? states = null)
    {
        public readonly PlacedTileObject At = at;
        public readonly QuestObjectTypes.Info Type = type;
        public StateMachineData? States = states;
        public uint Id;
        public byte Stage = 1;
    }

    sealed class Delivery(Route route, Fixture payload, Fixture[] buttons)
    {
        public readonly Route Route = route;
        public readonly Fixture Payload = payload;
        public readonly Fixture[] Buttons = buttons;
        public int Next;
        public double ArrivesAt;
        public int Element;
        public bool Delivered => Next == Route.Rail.Length && ArrivesAt == 0;
    }

    sealed record SavedDelivery(int Rail, int Element);
    sealed record SavedRun(SavedDelivery[] Deliveries, bool Activated, uint Boss, bool Defeated);

    sealed class Encounter(Fixture altar, Delivery[] deliveries)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Fixture Altar = altar;
        public readonly Delivery[] Deliveries = deliveries;
        public bool Activated;
        public uint Boss;
        public uint Arms;
        public bool Defeated;
    }

    static bool Is(PlacedTileObject point, string type) => point.Type.Equals(type, StringComparison.OrdinalIgnoreCase);
    static (int X, int Y) At(PlacedTileObject point) => (point.X, point.Y);

    internal static Layout? Plan(ServerLevels.Level? layout)
    {
        if (layout?.RoomObjects is not { } objects || objects.FirstOrDefault(p => Is(p, AltarType)) is not { } altar)
            return null;
        var routes = new List<Route>();
        foreach (string arm in ArmNames)
        {
            var payload = objects.FirstOrDefault(p => Is(p, Objects + "PayloadDelivery" + arm + "Arm"));
            if (payload?.SourceRoom is null) return null;
            var buttons = Enumerable.Range(1, 3).Select(element => objects.FirstOrDefault(p =>
                p.SourceRoom == payload.SourceRoom && Is(p, Objects + arm + "Arm" + element))).OfType<PlacedTileObject>().ToArray();
            var rail = RailPath(objects, layout.RoomLinks, payload, buttons);
            if (buttons.Length != 3 || rail.Length == 0) return null;
            routes.Add(new(payload, rail, buttons));
        }
        return new(altar, [.. routes]);
    }

    static PlacedTileObject[] RailPath(IReadOnlyList<PlacedTileObject> objects, IReadOnlyList<PlacedLink> links,
        PlacedTileObject payload, PlacedTileObject[] buttons)
    {
        var rail = Enumerable.Range(0, objects.Count).Where(i => objects[i].SourceRoom == payload.SourceRoom
            && objects[i].Type.StartsWith(Rail, StringComparison.OrdinalIgnoreCase)).ToHashSet();
        if (rail.Count == 0 || buttons.Length == 0) return [];
        var connected = links.Where(link => link.Name.Equals("previous", StringComparison.OrdinalIgnoreCase)
            && rail.Contains(link.From) && rail.Contains(link.To)).ToArray();
        int first = rail.MinBy(i => Dist(At(objects[i]), At(payload)));
        var distance = new Dictionary<int, int> { [first] = 0 };
        var parent = new Dictionary<int, int>();
        Queue<int> queue = new();
        queue.Enqueue(first);
        while (queue.TryDequeue(out int at))
        {
            foreach (var edge in connected.Where(e => e.From == at || e.To == at))
            {
                int other = edge.From == at ? edge.To : edge.From;
                if (!distance.TryAdd(other, distance[at] + 1)) continue;
                parent[other] = at;
                queue.Enqueue(other);
            }
        }
        if (distance.Count < 2) return [];
        int last = distance.Keys.MinBy(i => buttons.Min(b => Dist(At(objects[i]), At(b))));
        var path = new List<PlacedTileObject> { objects[last] };
        while (parent.TryGetValue(last, out int previous))
        {
            last = previous;
            path.Add(objects[last]);
        }
        path.Reverse();
        return [.. path];
    }

    internal static int[] WeaponEffects(int laser, int minion, int slam) =>
        [8914 + slam, 8917 + laser, 8929 + minion, SlamEffects[slam - 1]];

    static Encounter? State(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance) return null;
        if (Runs.TryGetValue(instance, out var run)) return run;
        if (Plan(player.Layout.Level) is not { } layout || QuestObjectTypes.Find(layout.Altar.Type) is not { } altar)
            return null;
        var routes = new List<Delivery>();
        foreach (var route in layout.Routes)
        {
            if (QuestObjectTypes.Find(route.Payload.Type) is not { } payload) return null;
            var buttons = new List<Fixture>();
            foreach (var at in route.Buttons)
            {
                if (QuestObjectTypes.Find(at.Type) is not { } button) return null;
                buttons.Add(new(at, button));
            }
            routes.Add(new(route, new(route.Payload, payload), [.. buttons]));
        }
        return Runs.GetValue(instance, _ =>
        {
            var encounter = new Encounter(new(layout.Altar, altar), [.. routes]);
            if (instance.ContentState.TryGetValue(SaveKey, out string? recorded))
            {
                var saved = System.Text.Json.JsonSerializer.Deserialize<SavedRun>(recorded);
                if (saved is not null && saved.Deliveries.Length == routes.Count)
                {
                    encounter.Activated = saved.Activated;
                    encounter.Altar.Stage = saved.Activated ? (byte)2 : (byte)1;
                    encounter.Boss = saved.Boss;
                    encounter.Defeated = saved.Defeated;
                    for (int i = 0; i < routes.Count; i++)
                    {
                        var route = routes[i];
                        route.Next = Math.Clamp(saved.Deliveries[i].Rail, 0, route.Route.Rail.Length);
                        route.Element = Math.Clamp(saved.Deliveries[i].Element, 0, 3);
                        route.Payload.Stage = route.Delivered ? (byte)2 : (byte)1;
                        foreach (var button in route.Buttons)
                            button.Stage = route.Element > 0 ? (byte)3 : route.Delivered ? (byte)2 : (byte)1;
                    }
                }
            }
            encounter.Altar.States = AltarStates(encounter);
            return encounter;
        });
    }

    static StateMachineData AltarStates(Encounter encounter) => new(
        [encounter.Deliveries.Count(d => d.Element != 0), .. encounter.Deliveries.Select(d => d.Element)], 0,
        ["payloadcount", "laser", "minion", "slam"]);

    static void Save(InstanceState instance, Encounter run)
    {
        var entries = run.Deliveries.Select(d => new SavedDelivery(d.Next - (d.ArrivesAt > 0 ? 1 : 0), d.Element)).ToArray();
        instance.ContentState[SaveKey] = System.Text.Json.JsonSerializer.Serialize(new SavedRun(entries, run.Activated, run.Boss, run.Defeated));
    }

    public static async Task Tick(Player player)
    {
        var instance = player.Instance;
        if (instance is null || player.PlayerLife == 0 || player.Paused || InGracePeriod(player) || State(player) is not { } run
            || !run.Gate.Wait(0)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current()) return;
            await Present(player, run.Altar);
            foreach (var delivery in run.Deliveries)
            {
                if (!Current()) return;
                await Present(player, delivery.Payload, delivery.Next > 0 ? delivery.Route.Rail[delivery.Next - 1] : null);
                foreach (var button in delivery.Buttons) await Present(player, button);
                if (!delivery.Delivered && delivery.Payload.Id != 0 && await Escort(player, delivery))
                    Save(instance, run);
            }

            if (!run.Activated || !Current() || run.Defeated && run.Arms == 0) return;
            if (run.Defeated || run.Boss != 0 && Actor(player, run.Boss) is { Dead: true })
            {
                run.Defeated = true;
                if (run.Arms != 0)
                {
                    await CampaignBossHelpers.RetireMonsters(player, [run.Arms]);
                    run.Arms = 0;
                }
                Save(instance, run);
                return;
            }

            uint previous = run.Boss;
            await SpawnAssembly(player, run, Current);
            if (run.Boss != previous) Save(instance, run);
        }
        finally { run.Gate.Release(); }
    }

    public static void Kill(KillContext kill)
    {
        if (kill.Monster.Variety?.Row != BossRow || kill.Player.Instance is not { } instance
            || !Runs.TryGetValue(instance, out var run) || run.Boss != kill.Monster.ObjectId) return;
        run.Defeated = true;
        Save(instance, run);
    }

    static SpawnedMonster? Actor(Player player, uint id) =>
        player.Area.Monsters.GetValueOrDefault(id) ?? player.Area.DormantMonsters.GetValueOrDefault(id);

    static async Task<bool> Escort(Player player, Delivery delivery)
    {
        double now = AreaTime(player);
        if (now < delivery.ArrivesAt) return false;
        bool arrived = delivery.ArrivesAt > 0;
        delivery.ArrivesAt = 0;
        if (delivery.Delivered)
        {
            await SetStage(player, delivery.Payload, 2);
            foreach (var button in delivery.Buttons) await SetStage(player, button, 2);
            return true;
        }

        var from = At(delivery.Next == 0 ? delivery.Route.Payload : delivery.Route.Rail[delivery.Next - 1]);
        var playerAt = player.Walk.Position(now);
        if (Dist(from, playerAt) > 12) return arrived;
        var destination = At(delivery.Route.Rail[delivery.Next++]);
        float seconds = (float)Math.Max(.05, Dist(from, destination) / 20d);
        delivery.ArrivesAt = now + seconds;
        await SendWorldRecord(player, delivery.Payload.Id,
            InstanceProtocol.MoveTo(delivery.Payload.Id, destination.X, destination.Y, seconds, InstanceProtocol.FollowTerrain), null);
        return arrived;
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance || use.TargetId == 0 || State(player) is not { } run)
            return false;
        var delivery = run.Deliveries.FirstOrDefault(d => d.Buttons.Any(b => b.Id == use.TargetId));
        var target = use.TargetId == run.Altar.Id ? run.Altar : delivery?.Buttons.FirstOrDefault(b => b.Id == use.TargetId);
        if (target is null) return false;
        if (player.PlayerLife == 0 || !TryBeginObjectWalk(player, requestedAt, target.At.X, target.At.Y, Reach, out var walk))
            return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                target.At.X, target.At.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: target.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);

        await run.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(instance, player.Instance) || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !PlayerActionCurrent(player, action) || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), At(target.At), Reach))
                return true;
            if (delivery is { Delivered: true, Element: 0 })
            {
                delivery.Element = Array.IndexOf(delivery.Buttons, target) + 1;
                foreach (var button in delivery.Buttons) await SetStage(player, button, 3);
                run.Altar.States = AltarStates(run);
                Save(instance, run);
                int index = run.Altar.Type.Components.ToList().IndexOf("StateMachine");
                if (run.Altar.Id != 0 && index >= 0)
                    await SendWorldRecord(player, run.Altar.Id,
                        InstanceEntities.StateMachineUpdate(run.Altar.Id, (byte)index, run.Altar.States), null);
            }
            else if (ReferenceEquals(target, run.Altar) && !run.Activated && run.Deliveries.All(d => d.Element != 0))
            {
                run.Activated = true;
                await SetStage(player, run.Altar, 2);
                Save(instance, run);
                await SendWorldRecord(player, target.Id, InstanceEntities.BlockageUpdate(target.Id, false), null);
            }
        }
        finally
        {
            run.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    static async Task SpawnAssembly(Player player, Encounter run, Func<bool> current)
    {
        if (run.Arms != 0 || Monsters.Find(BossRow.ToString()) is not { Supported: true } body
            || Monsters.Find(ArmsRow.ToString()) is not { Supported: true } arms) return;
        int laser = run.Deliveries[0].Element, minion = run.Deliveries[1].Element, slam = run.Deliveries[2].Element;
        var at = run.Altar.At;
        byte level = (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level
            : ServerLevels.PlayedLevel(Area, player.Seed), 1, 100);
        MonsterObject Configured(MonsterObject monster) => monster with
        {
            StateMachine = monster.StateMachine?.Set("laser", laser).Set("minion", minion).Set("slam", slam).Set("visible", 1),
            TransitionState = 2,
        };
        if (run.Boss == 0)
            run.Boss = await SpawnMonster(player, body, level, MonsterRarity.Unique, at.X, at.Y, log: false, rotation: at.Rotation,
                unrisen: false, scripted: true, shape: Configured, ownedCurrent: current);
        if (run.Boss == 0 || !current() || Actor(player, run.Boss) is not { } boss || !MonsterLiving(boss)) return;
        var kit = BossKits.EncounterKit(player, arms, level, WeaponEffects(laser, minion, slam));
        if (kit.Count == 0) return;
        run.Arms = await SpawnMonster(player, arms, level, MonsterRarity.Unique, at.X, at.Y, log: false, rotation: at.Rotation,
            unrisen: false, shape: Configured, ownedCurrent: current, ownedKit: kit, nonBlocking: true,
            owned: (_, monster) =>
            {
                monster.DamageImmune = true;
                monster.NoRewards = true;
                monster.Aggro = true;
                monster.SummonerId = run.Boss;
            });
    }

    static async Task Present(Player player, Fixture fixture, PlacedTileObject? position = null)
    {
        if (fixture.Id != 0) return;
        var at = fixture.At;
        uint id = player.TakeObjectId();
        var shape = new QuestObject(position?.X ?? at.X, position?.Y ?? at.Y, fixture.Type.Components, at.Rotation, position?.Z ?? at.Z,
            Model: fixture.Type.OwnModel ? null : at.Model, TransitionState: fixture.Stage, Blocked: fixture.States is not null && fixture.Stage == 1)
        {
            InteractionFlags = fixture.Type.Components.Contains("InteractionAction") ? (byte)1 : (byte)0,
            Scale = at.Scale,
            StateMachine = fixture.States,
        };
        await SendWorldCreate(player, id, () =>
        {
            fixture.Id = id;
            return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(at.Type), shape.Blob());
        }, null, wake: true, awaitBirth: false);
    }

    static Task SetStage(Player player, Fixture fixture, byte stage)
    {
        fixture.Stage = stage;
        if (fixture.Id == 0) return Task.CompletedTask;
        return SendWorldRecord(player, fixture.Id,
            InstanceEntities.TransitionableUpdate(fixture.Id, (byte)QuestObject.TransitionableIndex(fixture.Type.Components), stage), null);
    }
}

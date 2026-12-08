using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// Doryani's Machinarium (<c>MapWorldsMazeUnique</c>, poewiki): three paths, each with a payload cart
/// (<c>PayloadDelivery{Laser,Minion,Slam}Arm</c>, Movement <c>FollowPath</c> <c>pushed_by_player</c>, base speed 20) on its
/// own rail. A cart rolls while a player stands in its circle, and the rail's <c>PayloadSpawnController</c>s wake their
/// linked <c>PayloadSpawner*</c> objects' monsters as it passes. At the rail's end the arm's three buttons
/// (<c>{Laser,Minion,Slam}Arm1..3</c>: fire, cold, lightning) become usable; using one augments that arm. Once all three
/// arms are augmented, The Apex Assembly rises in the empty boss room (at <c>IncaBossSpawnerDoryani</c>):
/// <list type="bullet">
/// <item>Laser (claw) arm: its hits gain 50% of physical damage as the element; the Doryani's Delusion's added damage.</item>
/// <item>Minion (bone) arm: it calls the element's Shadow Minions and Vaal Fallen; the Delusion's base (fire armour, cold
/// evasion, lightning energy shield).</item>
/// <item>Slam (meat) arm: it lays the element's ground (burning, chilled, shocked) under the players; the Delusion's
/// purity.</item>
/// </list>
/// The Delusion always drops (poewiki). The native arms kit is driven by the three delivered payloads. The fallback
/// supplies equivalent elemental augments when that kit is unavailable. The encounter fixtures come from the generated
/// room objects and their <c>next</c>/<c>disable</c> links.
/// </summary>
public static class Machinarium
{
    public const string Area = "MapWorldsMazeUnique";
    public const string Boss = "Metadata/Monsters/IncaShadowBoss/BossIncaShadowDoryani";
    const int ArmsRow = 3440;
    static readonly int[] SlamEffects = [8911, 8912, 8913];
    const string Objects = "Metadata/Terrain/EndGame/MapMachinarium/Objects/";
    const string RailPrefix = "Metadata/Terrain/Labyrinth/Traps/Rail_";
    const string BossSpawner = "Metadata/Monsters/IncaShadowBoss/IncaBossSpawnerDoryani";
    const string CartArt = "Metadata/Effects/Spells/monsters_effects/inca_shadow/payloads/aoe.ao";
    const string ButtonModel = "Metadata/Terrain/Doodads/IncaDungeon/VaalSwitch_01.ao";
    const string CartModel = "Metadata/Terrain/EndGame/MapMachinarium/Objects/VaalPayload.ao";
    const double CartSpeed = 20, TriggerCells = 8, BossReach = 80;
    static readonly string[] Arms = ["Laser", "Minion", "Slam"];
    static readonly string[] Elements = ["", "Fire", "Cold", "Lightning"];
    static readonly string[] ButtonComponents = ["Positioned", "BaseEvents", "Animated", "InteractionAction", "Transitionable"];
    static readonly string[] CartComponents = ["Positioned", "Animated", "BaseEvents", "Stats", "Movement", "Transitionable", "Preload"];

    static string ButtonType(int arm, int element) => $"{Objects}{Arms[arm]}Arm{element}";
    static string CartType(int arm) => $"{Objects}PayloadDelivery{Arms[arm]}Arm";
    static double EscortRadius => (Art.ArtRadius(CartArt) ?? 250) * 23d / 250;

    sealed class Cart
    {
        public required int Arm;
        public required RailEscort Walk;
        public required float Rotation;
        public uint Id;
        public bool Moving, Delivered;
        public (int X, int Y) Target;
        public double Seconds;
        public ((int X, int Y) Target, bool Moving)? Shown;
        public byte ShownState;
    }
    sealed class Button
    {
        public required int Arm, Element, X, Y;
        public required float Rotation;
        public uint Id;
        public byte Shown;
    }
    sealed class Trigger
    {
        public required int X, Y;
        public required List<(string Type, int X, int Y)> Spawners;
        public required List<int> Disables;
        public bool Done;
    }
    sealed class Run
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly List<Cart> Carts = [];
        public readonly List<Button> Buttons = [];
        public readonly List<Trigger> Triggers = [];
        public readonly int[] Choice = new int[3];
        public readonly HashSet<uint> Minions = [];
        // Spawners already fired: two controllers' next chains can reach the same spawner (live 2026-12-06: monsters twice).
        public readonly HashSet<(int X, int Y)> SpawnersUsed = [];
        public (int X, int Y) BossAt;
        public bool Planned, Created, BossSpawned, Dropped;
        public uint BossId, ArmsId;
        public double LastAt, NextMinions, NextGround;
    }

    static readonly RuleTable<InstanceState, Run> Runs = new();
    // Kept on the instance, which outlives a module reload (Runs does not): the objects this module created, and that the
    // boss has risen.
    const string ObjectsKey = "Machinarium.objects";
    static readonly string BossRisen = Quests.InstanceFlag("MachinariumBossRisen");
    static readonly string DelusionDropped = Quests.InstanceFlag("MachinariumDelusionDropped");

    public static bool HoldsBoss(string areaId, string varietyId) => areaId == Area && varietyId == Boss;

    /// <summary>The buttons' and carts' types: their .ot files' deserialized components (scripts/re/ot_components.py),
    /// which object-types.json does not carry.</summary>
    public static void Register(string owner)
    {
        for (int arm = 0; arm < 3; arm++)
        {
            for (int element = 1; element <= 3; element++)
                ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(ButtonType(arm, element), ButtonComponents,
                    TransitionStates: 3, ObjectSize: 3, Model: ButtonModel, Static: true));
            ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(CartType(arm), CartComponents,
                ObjectSize: 2, Model: CartModel));
        }
    }

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || !CurrentGameWork || !player.Connection.PlayerSent || player.Closed
            || player.LeavingArea || player.Paused || player.Instance is not { } instance || player.Layout.Level is not { } level) return;
        var run = Runs.GetValue(instance, _ => new Run());
        await run.Gate.WaitAsync();
        try
        {
            if (!run.Planned) Plan(player, run, level);
            if (!run.Created) await Create(player, run);
            if (!IsMonsterRunner(player)) return;
            double now = AreaTime(player);
            // All the time since the last tick: Roll spends at most the leg the client was sent, so a long tick cannot
            // overrun it. Capping it at 1 s left the server's cart behind the client's after a slow tick; a player
            // standing on the cart they saw was then outside its circle and the cart stopped (live 2026-12-06).
            double seconds = Math.Max(0, now - run.LastAt);
            run.LastAt = now;
            var players = CampaignBossHelpers.ActivePlayers(player);
            var escorts = players.Where(p => p.PlayerLife > 0 && !p.Paused).Select(p => p.Walk.Position(now)).ToArray();
            List<(double X, double Y)>? wake = null;
            foreach (var cart in run.Carts)
            {
                if (cart.Delivered) continue;
                Roll(cart, seconds, escorts);
                if (cart.Walk.Complete)
                {
                    cart.Delivered = true;
                    Console.WriteLine($"[gateway] {Area}: {Arms[cart.Arm]} payload delivered");
                }
                else if (cart.Moving) (wake ??= []).Add(cart.Walk.Position);
            }
            // The carts' moves go out first; the controllers' monsters, which take a while to spawn, after.
            await Show(player, run);
            if (wake is not null)
                foreach (var at in wake) await WakeTriggers(player, run, at);
            if (!run.BossSpawned && run.Choice.All(c => c > 0)) await SpawnBoss(player, run);
            if (run.BossSpawned && run.Choice.All(c => c > 0)
                && !await UseNativeArms(player, run, instance))
                await Augments(player, run, players, now);
        }
        finally { run.Gate.Release(); }
    }

    static void Plan(Player player, Run run, ServerLevels.Level level)
    {
        run.Planned = true;
        var objs = level.RoomObjects;
        bool Rail(int i) => objs[i].Type.StartsWith(RailPrefix, StringComparison.Ordinal);
        var railNext = level.RoomLinks.Where(l => l.Name == "next" && Rail(l.From) && Rail(l.To))
            .GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.First().To);
        var linked = railNext.Values.ToHashSet();
        var heads = Enumerable.Range(0, objs.Count).Where(i => Rail(i) && railNext.ContainsKey(i) && !linked.Contains(i)).ToList();
        for (int arm = 0; arm < 3; arm++)
        {
            string type = CartType(arm);
            if (objs.FirstOrDefault(o => o.Type == type) is not { } start || heads.Count == 0) continue;
            int head = heads.MinBy(h => Math.Pow(objs[h].X - start.X, 2) + Math.Pow(objs[h].Y - start.Y, 2));
            heads.Remove(head);
            var path = new List<(int X, int Y)> { (start.X, start.Y), (objs[head].X, objs[head].Y) };
            var seen = new HashSet<int> { head };
            for (int at = head; railNext.TryGetValue(at, out int next) && seen.Add(next); at = next)
                path.Add((objs[next].X, objs[next].Y));
            // The rail ends (Rail_Invisible) inside its arm's base: the client's cart, which follows the terrain, stopped
            // at the base's edge short of it (live 2026-12-06). The cart's run ends at the last walkable cell instead.
            TrimToWalkable(player, path);
            var walk = new RailEscort(path, CartSpeed);
            bool done = player.Instance.Transitioned(type, start.X, start.Y);
            if (done) walk.Advance(double.MaxValue, true);
            run.Carts.Add(new Cart { Arm = arm, Walk = walk, Rotation = start.Rotation, Delivered = done });
            for (int element = 1; element <= 3; element++)
            {
                string buttonType = ButtonType(arm, element);
                if (objs.FirstOrDefault(o => o.Type == buttonType) is not { } button) continue;
                run.Buttons.Add(new Button { Arm = arm, Element = element, X = button.X, Y = button.Y, Rotation = button.Rotation });
                if (player.Instance.Transitioned(buttonType, button.X, button.Y)) run.Choice[arm] = element;
            }
        }
        var controllers = Enumerable.Range(0, objs.Count).Where(i => objs[i].Type == Objects + "PayloadSpawnController").ToList();
        var index = controllers.Select((c, k) => (c, k)).ToDictionary(p => p.c, p => p.k);
        foreach (int c in controllers)
        {
            var spawners = new HashSet<int>();
            var queue = new Queue<int>([c]);
            while (queue.TryDequeue(out int from))
                foreach (var link in level.RoomLinks.Where(l => l.From == from && l.Name == "next"
                    && objs[l.To].Type.StartsWith(Objects + "PayloadSpawner", StringComparison.Ordinal)))
                    if (spawners.Add(link.To)) queue.Enqueue(link.To);
            run.Triggers.Add(new Trigger
            {
                X = objs[c].X, Y = objs[c].Y,
                Spawners = [.. spawners.Select(s => (objs[s].Type, objs[s].X, objs[s].Y))],
                Disables = [.. level.RoomLinks.Where(l => l.From == c && l.Name == "disable" && index.ContainsKey(l.To)).Select(l => index[l.To])],
            });
        }
        run.BossSpawned = player.Instance.HasState(BossRisen);
        if (run.BossSpawned)
        {
            var monsters = player.Area.Monsters.Concat(player.Area.DormantMonsters);
            run.BossId = monsters.FirstOrDefault(p => p.Value.Variety?.Id == Boss && MonsterLiving(p.Value)).Key;
            if (run.BossId != 0)
                run.ArmsId = monsters.FirstOrDefault(p => p.Value.Variety?.Row == ArmsRow && p.Value.SummonerId == run.BossId).Key;
        }
        run.BossAt = objs.FirstOrDefault(o => o.Type == BossSpawner) is { } spawner ? (spawner.X, spawner.Y)
            : (level.RoomObjects.Count > 0 ? (objs[0].X, objs[0].Y) : (0, 0));
        run.LastAt = AreaTime(player);
        Console.WriteLine($"[gateway] {Area}: {run.Carts.Count} payload(s) (rails {string.Join("/", run.Carts.Select(c => c.Walk.Path.Count))}), " +
            $"{run.Buttons.Count} arm buttons, {run.Triggers.Count} spawn controllers ({run.Triggers.Sum(t => t.Spawners.Count)} spawners)");
    }

    static void TrimToWalkable(Player player, List<(int X, int Y)> path)
    {
        if (path.Count < 3) return;
        var (ax, ay) = path[^2];
        var (bx, by) = path[^1];
        int steps = Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay));
        for (int s = 1; s <= steps; s++)
        {
            int x = ax + (bx - ax) * s / steps, y = ay + (by - ay) * s / steps;
            if (player.Layout.WalkableFor(x, y, 0)) continue;
            int back = Math.Max(0, s - 1);
            var last = (ax + (bx - ax) * back / steps, ay + (by - ay) * back / steps);
            if (back == 0) path.RemoveAt(path.Count - 1);
            else path[^1] = last;
            return;
        }
    }

    static async Task Create(Player player, Run run)
    {
        run.Created = true;
        // After a module reload: the old carts and buttons are still in the area; take them away before making new ones.
        if (player.Instance.ContentState.TryRemove(ObjectsKey, out var old))
            foreach (var text in old.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (uint.TryParse(text, out uint stale)) await SendWorldRemoval(player, stale, $"[{Area}] reload: old object 0x{stale:x}");
        foreach (var cart in run.Carts)
        {
            cart.Id = player.Instance.World.TakeObjectId();
            var at = cart.Walk.Position;
            var (x, y) = ((int)Math.Round(at.X), (int)Math.Round(at.Y));
            cart.ShownState = (byte)(cart.Delivered ? 2 : 1);
            var blob = new QuestObject(x, y, CartComponents, cart.Rotation, TransitionState: cart.ShownState).Blob();
            uint id = cart.Id;
            await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(CartType(cart.Arm)), blob),
                $"[{Area}] {Arms[cart.Arm]} payload 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
        }
        foreach (var button in run.Buttons)
        {
            button.Id = player.Instance.World.TakeObjectId();
            button.Shown = ButtonState(run, button);
            var blob = new QuestObject(button.X, button.Y, ButtonComponents, button.Rotation, TransitionState: button.Shown).Blob();
            uint id = button.Id;
            await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(ButtonType(button.Arm, button.Element)), blob),
                $"[{Area}] {Arms[button.Arm]} arm {Elements[button.Element]} button 0x{id:x} at ({button.X}, {button.Y}), state {button.Shown}",
                wake: true, awaitBirth: false);
        }
        player.Instance.ContentState[ObjectsKey] = string.Join(',', run.Carts.Select(c => c.Id).Concat(run.Buttons.Select(b => b.Id)));
    }

    // ArmBase: 1 disabled, 2 usable, 3 disabled (the arm is augmented).
    static byte ButtonState(Run run, Button button) =>
        run.Choice[button.Arm] > 0 ? (byte)3 : run.Carts.Any(c => c.Arm == button.Arm && c.Delivered) ? (byte)2 : (byte)1;

    /// <summary>As the Beacon's fuel carts (Rules.Beacon): the cart goes as far along its current rail as the escorts'
    /// circles reach, and only the sent part of the leg is simulated.</summary>
    static void Roll(Cart cart, double elapsed, IReadOnlyList<(int X, int Y)> escorts)
    {
        if (cart.Moving) cart.Walk.AdvanceCurrentLeg(Math.Min(elapsed, cart.Seconds));
        var (cx, cy) = cart.Walk.Position;
        if (!cart.Walk.Complete && Math.Abs(cart.Walk.Destination.X - cx) + Math.Abs(cart.Walk.Destination.Y - cy) < 0.01)
            cart.Walk.AdvanceCurrentLeg(0.02 / cart.Walk.Speed);
        var (x, y) = cart.Walk.Position;
        var (tx, ty) = cart.Walk.Destination;
        double dx = tx - x, dy = ty - y, length = Math.Sqrt(dx * dx + dy * dy), reach = 0, radius = EscortRadius;
        if (length > 0 && !cart.Walk.Complete)
            foreach (var p in escorts)
            {
                double px = p.X - x, py = p.Y - y, squared = px * px + py * py;
                if (squared > radius * radius) continue;
                double projection = (px * dx + py * dy) / length;
                double exit = projection + Math.Sqrt(Math.Max(0, projection * projection + radius * radius - squared));
                reach = Math.Max(reach, Math.Min(length, exit));
            }
        cart.Moving = reach > 0.001;
        cart.Seconds = reach / cart.Walk.Speed;
        cart.Target = cart.Moving
            ? ((int)Math.Round(x + dx * reach / length), (int)Math.Round(y + dy * reach / length))
            : ((int)Math.Round(x), (int)Math.Round(y));
    }

    static async Task Show(Player runner, Run run)
    {
        foreach (var cart in run.Carts.Where(c => c.Id != 0))
        {
            var movement = (cart.Target, cart.Moving);
            if (!cart.Delivered && cart.Shown != movement)
            {
                cart.Shown = movement;
                var at = cart.Walk.Position;
                var target = cart.Target;
                float seconds = cart.Moving ? (float)Math.Max(0.05, cart.Seconds) : 0.05f;
                var move = InstanceProtocol.MoveTo(cart.Id, target.X, target.Y, seconds, InstanceProtocol.FollowTerrain);
                await SendWorldRecords(runner, cart.Id, () => cart.Moving
                    ? [InstanceProtocol.Orientation(cart.Id, (float)Math.Atan2(target.X - at.X, at.Y - target.Y)), move]
                    : [move], $"[{Area}] {Arms[cart.Arm]} payload {(cart.Moving ? "moving" : "stopped")}, target {target}");
            }
            byte state = (byte)(cart.Delivered ? 2 : 1);
            if (cart.ShownState != state)
            {
                cart.ShownState = state;
                runner.Instance.Transition(CartType(cart.Arm), cart.Walk.Path[0].X, cart.Walk.Path[0].Y);
                await SendWorldRecord(runner, cart.Id, InstanceEntities.TransitionableUpdate(cart.Id,
                    (byte)Array.IndexOf(CartComponents, "Transitionable"), state), $"[{Area}] {Arms[cart.Arm]} payload state {state}");
            }
        }
        foreach (var button in run.Buttons.Where(b => b.Id != 0))
        {
            byte state = ButtonState(run, button);
            if (button.Shown == state) continue;
            button.Shown = state;
            await SendWorldRecord(runner, button.Id, InstanceEntities.TransitionableUpdate(button.Id,
                (byte)Array.IndexOf(ButtonComponents, "Transitionable"), state),
                $"[{Area}] {Arms[button.Arm]} arm {Elements[button.Element]} button state {state}");
        }
    }

    static readonly Dictionary<string, string[]> SpawnerMonsters = new(StringComparer.Ordinal)
    {
        ["Snake"] = ["Metadata/Monsters/Snake/SnakeMeleeIncaMachinarium", "Metadata/Monsters/Snake/SnakeMeleeIncaMachinariumNormal_"],
        ["SkeletonKnight"] = ["Metadata/Monsters/Skeletons/SkeletonMeleeKnightElementalMaulMachinarium",
            "Metadata/Monsters/Skeletons/SkeletonMeleeKnightElementalMaulMachinariumNormal_"],
        ["Fragment"] = ["Metadata/Monsters/incaminion/FragmentMachinarium", "Metadata/Monsters/incaminion/FragmentMachinariumNormal"],
        ["CasterFire"] = ["Metadata/Monsters/Skeletons/SkeletonCasterKnightFireMachinarium", "Metadata/Monsters/Skeletons/SkeletonCasterKnightFireMachinariumNormal"],
        ["CasterCold"] = ["Metadata/Monsters/Skeletons/SkeletonCasterKnightColdMachinarium", "Metadata/Monsters/Skeletons/SkeletonCasterKnightColdMachinariumNormal"],
        ["CasterLightning"] = ["Metadata/Monsters/Skeletons/SkeletonCasterKnightLightningMachinarium",
            "Metadata/Monsters/Skeletons/SkeletonCasterKnightLightningMachinariumNormal"],
    };

    static byte Level(Player player) => (byte)Math.Clamp(MapRunOf(player)?.Area.Level ?? 72, 1, 100);

    static async Task WakeTriggers(Player player, Run run, (double X, double Y) at)
    {
        if (Environment.GetEnvironmentVariable("Game_MONSTERS") == "0") return;
        for (int i = 0; i < run.Triggers.Count; i++)
        {
            var trigger = run.Triggers[i];
            if (trigger.Done || Math.Pow(trigger.X - at.X, 2) + Math.Pow(trigger.Y - at.Y, 2) > TriggerCells * TriggerCells) continue;
            trigger.Done = true;
            foreach (int k in trigger.Disables) run.Triggers[k].Done = true;
            int spawned = 0;
            var rng = AreaRng(player);
            foreach (var (type, x, y) in trigger.Spawners)
            {
                if (!run.SpawnersUsed.Add((x, y))) continue;
                string kind = type[(Objects.Length + "PayloadSpawner".Length)..];
                if (!SpawnerMonsters.TryGetValue(kind, out var ids)
                    || ids.Select(Monsters.Find).FirstOrDefault(v => v is { Supported: true }) is not { } variety) continue;
                var rarity = rng.NextDouble() < 0.12 ? MonsterRarity.Magic : MonsterRarity.Normal;
                if (await Spawn(player, variety, Level(player), rarity, (x, y), null) != 0) spawned++;
            }
            Console.WriteLine($"[gateway] {Area}: spawn controller ({trigger.X}, {trigger.Y}) woke {spawned} monster(s)");
        }
    }

    static async Task<uint> Spawn(Player player, MonsterCatalog.Variety variety, byte level, MonsterRarity rarity,
        (int X, int Y) spot, Action<SpawnedMonster>? shape)
    {
        var at = player.Layout.WalkableFor(spot.X, spot.Y, 1) ? spot : player.Layout.Near(spot);
        var instance = player.Instance;
        uint id = await SpawnEncounterMonster(player, variety, level, rarity, at.X, at.Y, MonsterModSet.None,
            () => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea, _ => { });
        if (id != 0 && player.Area.Monsters.TryGetValue(id, out var monster))
        {
            monster.Aggro = true;
            shape?.Invoke(monster);
        }
        return id;
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != Area || player.Instance is null || !Runs.TryGetValue(player.Instance, out var run)) return false;
        var button = run.Buttons.FirstOrDefault(b => b.Id != 0 && b.Id == use.TargetId);
        if (button is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, button.X, button.Y, 2, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                button.X, button.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: button.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && PlayerWalk.InWalkUpRange(stop, (button.X, button.Y), 2))
        {
            await run.Gate.WaitAsync();
            try
            {
                if (run.Choice[button.Arm] == 0 && ButtonState(run, button) == 2)
                {
                    run.Choice[button.Arm] = button.Element;
                    player.Instance.Transition(ButtonType(button.Arm, button.Element), button.X, button.Y);
                    Console.WriteLine($"[gateway] {Area}: {Arms[button.Arm]} arm augmented with {Elements[button.Element]}");
                    await Show(player, run);
                }
            }
            finally { run.Gate.Release(); }
        }
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    static uint GainStat(int element) => element switch
    {
        1 => Stat.PhysicalDamagePctToAddAsFire,
        2 => Stat.PhysicalDamagePctToAddAsCold,
        _ => Stat.PhysicalDamagePctToAddAsLightning,
    };

    static async Task SpawnBoss(Player player, Run run)
    {
        if (Monsters.Find(Boss) is not { Supported: true } boss) return;
        var instance = player.Instance;
        // Its .ot creates it untransitioned, paused in its emerge with the body meshes hidden until its "visible" state:
        // created risen (transitioned, visible 1) it stands at the altar. Without that it fought invisible (live 2026-12-06).
        var at = player.Layout.WalkableFor(run.BossAt.X, run.BossAt.Y, 1) ? run.BossAt : player.Layout.Near(run.BossAt);
        run.BossId = await SpawnMonster(player, boss, Level(player), MonsterRarity.Unique, at.X, at.Y, alone: false,
            shape: m => Configure(m, run.Choice), ownedCurrent: () => ReferenceEquals(player.Instance, instance),
            owned: (_, m) => m.Aggro = true);
        if (run.BossId == 0) return;
        run.BossSpawned = true;
        instance.SetState(BossRisen);
        double now = AreaTime(player);
        run.NextMinions = now + 6;
        run.NextGround = now + 4;
        Console.WriteLine($"[gateway] {Area}: The Apex Assembly rises (laser {Elements[run.Choice[0]]}, minions {Elements[run.Choice[1]]}, " +
            $"slam {Elements[run.Choice[2]]}) as 0x{run.BossId:x}");
    }

    internal static int[] WeaponEffects(int laser, int minion, int slam) =>
        [8914 + slam, 8917 + laser, 8929 + minion, SlamEffects[slam - 1]];

    static MonsterObject Configure(MonsterObject monster, int[] choice) => monster with
    {
        TransitionState = 2,
        StateMachine = monster.StateMachine?.Set("laser", choice[0]).Set("minion", choice[1]).Set("slam", choice[2]).Set("visible", 1),
    };

    static async Task<bool> UseNativeArms(Player player, Run run, InstanceState instance)
    {
        if (run.ArmsId != 0 || run.BossId == 0
            || !player.Area.Monsters.TryGetValue(run.BossId, out var boss) || !MonsterLiving(boss)) return true;
        if (Monsters.Find(ArmsRow.ToString()) is not { Supported: true } arms) return false;
        byte level = Level(player);
        var kit = BossKits.EncounterKit(player, arms, level, WeaponEffects(run.Choice[0], run.Choice[1], run.Choice[2]));
        if (kit.Count == 0) return false;

        var at = boss.Walk.Position(AreaTime(player));
        run.ArmsId = await SpawnMonster(player, arms, level, MonsterRarity.Unique, (int)at.X, (int)at.Y, log: false,
            unrisen: false, shape: m => Configure(m, run.Choice), ownedKit: kit, nonBlocking: true,
            ownedCurrent: () => ReferenceEquals(player.Instance, instance) && MonsterLiving(boss),
            owned: (_, monster) =>
            {
                monster.DamageImmune = true;
                monster.NoRewards = true;
                monster.ExcludedFromRemaining = true;
                monster.Aggro = true;
                monster.SummonerId = run.BossId;
            });
        return true;
    }

    static async Task Augments(Player player, Run run, Player[] players, double now)
    {
        if (run.BossId == 0 || !player.Area.Monsters.TryGetValue(run.BossId, out var boss) || boss.Dead || boss.Life <= 0) return;
        boss.EncounterStats ??= new Dictionary<uint, int> { [GainStat(run.Choice[0])] = 50 };
        var at = boss.Walk.Position(now);
        var near = players.Where(p => p.PlayerLife > 0 && Math.Pow(p.Walk.Position(now).X - at.X, 2)
            + Math.Pow(p.Walk.Position(now).Y - at.Y, 2) <= BossReach * BossReach).ToArray();
        if (near.Length == 0) return;
        var rng = AreaRng(player);
        if (now >= run.NextMinions)
        {
            run.NextMinions = now + 12;
            run.Minions.RemoveWhere(id => !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life <= 0);
            string element = Elements[run.Choice[1]];
            string[] wave =
            [
                $"Metadata/Monsters/incaminion/ShadowBossMinion{element}Doryani{(element == "Cold" ? "_" : "")}",
                $"Metadata/Monsters/incaminion/ShadowBossMinion{element}Doryani{(element == "Cold" ? "_" : "")}",
                $"Metadata/Monsters/Skeletons/SkeletonMeleeKnight{element}SummonedDoryani",
            ];
            foreach (string id in wave)
            {
                if (run.Minions.Count >= 6 || Monsters.Find(id) is not { Supported: true } variety) continue;
                double angle = rng.NextDouble() * Math.Tau;
                var spot = ((int)(at.X + Math.Cos(angle) * 12), (int)(at.Y + Math.Sin(angle) * 12));
                uint minion = await Spawn(player, variety, Level(player), MonsterRarity.Normal, spot, m => m.NoRewards = true);
                if (minion != 0) run.Minions.Add(minion);
            }
        }
        if (now >= run.NextGround)
        {
            run.NextGround = now + 8;
            var target = near[rng.Next(near.Length)].Walk.Position(now);
            var cell = (target.X, target.Y);
            var (kind, stats) = run.Choice[2] switch
            {
                1 => (GroundKindOf("Fire"), new Dictionary<uint, int>
                {
                    [Stat.BaseFireDamageTakenPerMinute] = (int)Math.Min(int.MaxValue, 60 * 0.4 * BossAverageDamage(boss)),
                }),
                2 => (GroundKindOf("Ice"), new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 30 }),
                _ => (GroundKindOf("Lightning"), new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = 20 }),
            };
            if (kind is { } ground) await PlaceHostileGround(player, run.BossId, ground, stats, cell, 12, 8);
        }
    }

    static double BossAverageDamage(SpawnedMonster boss) =>
        boss.Variety is { } v && Monsters.BaseDamage(v, (byte)boss.Level) is var (min, max) ? (min + max) / 2d : 100;

    // The Delusion's mods the arms choose (unique_item_variant_mods): the slam arm's purity, the laser arm's added damage.
    static readonly string[] Purities = ["", "GrantsPurityOfFireUnique__1", "GrantsPurityOfIceUnique__1", "GrantsPurityOfLightningUnique__1"];
    static readonly string[] AddedDamage = ["", "AddedFireDamageUnique__2", "AddedColdDamageUnique__2", "AddedLightningDamageUnique__2_"];
    static readonly string[] Bases = ["", "Metadata/Items/Armours/Boots/BootsStr11", "Metadata/Items/Armours/Boots/BootsDex11", "Metadata/Items/Armours/Boots/BootsInt11"];

    /// <summary>GameEvents.Kill, whoever killed The Apex Assembly (the player or their totem, trap, mine or minion): its
    /// Delusion drops after the kill's commit.</summary>
    public static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        if (player.Layout.Id != Area || kill.VarietyId != Boss || player.Instance is not { } instance) return;
        var run = Runs.GetValue(instance, _ => new Run());
        var at = kill.At;
        int areaLevel = Level(player);
        var level = player.Layout.Level;
        uint boss = kill.Monster.ObjectId;
        kill.Later(async () =>
        {
            if (LiveAreaPlayer(player, instance) is { } carrier)
            {
                var arms = carrier.Area.Monsters.Where(pair => pair.Value.Variety?.Row == ArmsRow && pair.Value.SummonerId == boss)
                    .Select(pair => pair.Key).ToArray();
                await CampaignBossHelpers.RetireMonsters(carrier, arms);
            }
            await DropDelusion(player, instance, run, at, areaLevel, level);
        });
    }

    static async Task DropDelusion(Player player, InstanceState instance, Run run, (int X, int Y) at, int areaLevel,
        ServerLevels.Level? level)
    {
        await run.Gate.WaitAsync();
        try
        {
            if (run.Dropped || !instance.SetState(DelusionDropped)) return;
            run.Dropped = true;
            if (!run.Planned && level is not null)
            {
                var objs = level.RoomObjects;
                for (int arm = 0; arm < 3; arm++)
                    for (int element = 1; element <= 3; element++)
                    {
                        string buttonType = ButtonType(arm, element);
                        if (objs.FirstOrDefault(o => o.Type == buttonType) is { } button
                            && instance.Transitioned(buttonType, button.X, button.Y))
                            run.Choice[arm] = element;
                    }
            }
            var carrier = LiveAreaPlayer(player, instance);
            var rng = carrier is not null ? AreaRng(carrier) : Random.Shared;
            int Pick(int arm) => run.Choice[arm] > 0 ? run.Choice[arm] : 1 + rng.Next(3);
            int laser = Pick(0), minion = Pick(1), slam = Pick(2);
            if (Uniques.All.FirstOrDefault(d => d.Name == "Doryani's Delusion" && d.BaseTypeId == Bases[minion]) is not { } definition) return;
            string[] chosen = [Purities[slam], AddedDamage[laser]];
            var mods = definition.Mods.Where(m => !Purities.Contains(m) && !AddedDamage.Contains(m)).ToArray();
            byte itemLevel = (byte)Math.Clamp(areaLevel + 2, 1, 100);
            if (Uniques.Create(definition with { Variants = null, Mods = [.. chosen, .. mods], ItemLevel = itemLevel }, rng) is not { } item) return;
            item = item with { Identified = false };
            var spot = carrier is not null ? CampaignBossHelpers.WalkableNear(carrier, at) : at;
            var ground = new WorldItemObject(spot.X, spot.Y, item);
            uint gid = instance.Ground.Add(ground, carrier ?? player, shared: true);
            if (carrier is null) return;
            await SendWorldCreate(carrier, gid, () => InstanceEntities.CreateObject(gid,
                InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), ground.Blob(justDropped: true)),
                $"[{Area}] The Apex Assembly drops Doryani's Delusion ({Elements[minion]} base, {Elements[slam]} purity, " +
                $"{Elements[laser]} damage) 0x{gid:x} at ({spot.X}, {spot.Y})", wake: true, awaitBirth: false);
        }
        finally { run.Gate.Release(); }
    }
}

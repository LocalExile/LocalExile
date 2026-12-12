using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>A single-use contract instance. The ticket carries the signed wing and the original
/// mission slot; the owner commits payment only after reaching a generated, playable instance.</summary>
static class HeistTrip
{
    const string StateKey = "Heist.contract", Paid = "Heist.signed", Portal = "Heist.portal";
    const string Slot = "Heist.slot", Payload = "Heist.payload", Cost = "Heist.cost";
    static readonly ConditionalWeakTable<MapDevice.Run, HeistContractPlan> Plans = new();

    // A signed contract opens the harbour's mission portal and the heist starts when it is clicked: retail's own
    // Heist/Objects/MissionEntryPortal, which hub_1.arm places at room cell (152, 289) unturned (the room stands at (92, 92)).
    // Its shared state open = 1 at its create stands it open at once (create_state_open_1, the idle loop); created closed
    // (open = 0) and then set to 1, on_state_open_1 tells Adiyah (globals.driver) to play her relaxed_place_portal_01, whose
    // open_portal event plays the portal's opening into the idle loop (MissionEntryPortal.ot): the signing's opening. Its
    // Render lifts the label to selection_height_override 270, and Targetable needs the player's HeistMissionPortalOpen quest flag.
    // It stands until the next contract is signed, its owner dies in the heist, the heist's instance is gone or its owner
    // came out with the target. Until then it leads back into the same instance. The launch is the owner's (each area is a
    // connection of its own) and every portal of it is one player's own view (ViewOf), the owner's and their party's, so
    // the harbour's records never keep one to create again for whoever enters next.
    const string LaunchType = "Metadata/Terrain/Leagues/Heist/Objects/MissionEntryPortal", LaunchFlag = "HeistMissionPortalOpen";
    static readonly uint LaunchTypeHash = InstanceEntities.ObjectTypeHash(LaunchType);
    const int LaunchX = 92 + 152, LaunchY = 92 + 289;
    sealed record View(uint Id, int X, int Y, byte Machine, StateMachineData States);
    sealed class Launch(string owner, ushort area, uint seed, MapDevice.Run run)
    {
        public string Owner => owner;
        public ushort Area => area;
        public uint Seed => seed;
        public MapDevice.Run Run => run;
        /// <summary>The heist's instance once it is opened (0 before), and its state for its closing.</summary>
        public ulong Instance;
        public InstanceState? World;
        /// <summary>A transfer opening the instance is under way: nobody else opens a second one meanwhile.</summary>
        public bool Opening;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<Player, View> Views = new();
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Launch> Launches = new(StringComparer.OrdinalIgnoreCase);

    // Back through the heist's exit the player arrives outside the mission portal (resolved in the harbour: GameEvents.ArrivalSpot).
    const byte ArrivalOutsideLaunch = 0x48;

    // The heist's own way out: retail's Heist/Objects/MissionExitPortalDisabled ("Return to the Rogue Harbour",
    // AdiyahPortal/heist_exit_portal.ao). Created with shared state disabled = 1 (hidden, untargetable) and then set to 0,
    // it plays townportalopen into its townportal loop and turns targetable (MissionExitPortalDisabled.ot).
    const string ExitType = "Metadata/Terrain/Leagues/Heist/Objects/MissionExitPortalDisabled";
    static readonly uint ExitTypeHash = InstanceEntities.ObjectTypeHash(ExitType);

    static HeistContractPlan? Plan(MapDevice.Run? run)
    {
        if (run?.ContentData?.GetValueOrDefault(StateKey) is not { } hex) return null;
        if (Plans.TryGetValue(run, out var existing)) return existing;
        var plan = HeistContractPlan.Restore(run.Area.Id, (byte)run.Area.Level, Convert.FromHexString(hex));
        if (plan is not null) Plans.AddOrUpdate(run, plan);
        return plan;
    }

    public static bool IsOwner(Player player) =>
        string.Equals(MapRunOf(player)?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    public static HeistContractPlan? Current(Player player) =>
        player.Instance.HasState(Paid) ? Plan(MapRunOf(player)) : null;
    public static void MarkPaid(Player player) => player.Instance.SetState(Paid);

    // Extra doorway overlays follow the wing rooms in e.g. the Laboratory and the Courts.
    // The encounter and guard slots address only the initial room placements.
    public static IReadOnlyList<PlacedRoom> Rooms(Player player)
    {
        if (Plan(MapRunOf(player)) is not { } plan || player.Layout.Level?.Records.ElementAtOrDefault(2)?.Rooms is not { } rooms)
            return [];
        return rooms.Count == plan.Route.Rooms.Count ? rooms : rooms.Take(plan.Route.Rooms.Count).ToArray();
    }

    public static (int X, int Y)? Door(Player player, int index)
    {
        var placed = Rooms(player);
        if (Current(player) is not { } plan || index <= 0 || index >= plan.Route.Rooms.Count || index >= placed.Count)
            return null;
        var room = plan.Route.Rooms[index];
        if (room.Entry is not { } entry) return null;
        var origin = plan.Route.Rooms[room.Parent].Origin;
        int Tile(int c, int from, int parent, int width) =>
            3 + 6 * (c - from) + 3 * (Math.Clamp(c, parent, parent + (width - 1) / 6 - 1) - c);
        return ((placed[index].X + Tile(entry.X, room.Origin.X, origin.X, placed[room.Parent].Width)) * 23 + 11,
            (placed[index].Y + Tile(entry.Y, room.Origin.Y, origin.Y, placed[room.Parent].Height)) * 23 + 11);
    }

    static bool Ready(ServerLevels.Level? level, HeistContractPlan plan) =>
        level is { Start: not null, Records.Count: 3 } && level.Records[2].Rooms.Count >= plan.Route.Rooms.Count
        && level.Exits.Count(e => e is { Kind: ExitKind.Teleport, Target: not null, Enabled: true }) == 2;

    public static async Task<bool> Start(IModuleContext module, Player player, HeistContractPlan plan,
        InventoryItem entry, int cost, IReadOnlyDictionary<uint, int> stats)
    {
        var state = plan.State();
        if (player.PendingTransfer is not null || plan.Seed == 0
            || !LevelGenerator.ProvidesLayout(HeistTables.HeistPluginId, state)
            || AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is not { } plugin
            || AreaTransitionCatalog.HashOf(plan.Area) is not { } area
            || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is null) return false;
        var destination = new MapDevice.MapArea(area, plan.Area, AreaTransitionCatalog.NameOf(area) ?? plan.Area, 0)
            { Level = plan.AreaLevel };
        var mods = new MapMods(stats) { MapRarity = entry.Item.Rarity, Corrupted = entry.Item.Corrupted };
        var run = new MapDevice.Run(CharacterName(player), destination, mods)
        {
            Atlas = false,
            ContentData = new Dictionary<string, string>
            {
                [StateKey] = Convert.ToHexString(state), [Slot] = entry.Id.ToString(), [Cost] = cost.ToString(),
                [Payload] = Convert.ToHexString(entry.Item.Payload()),
            },
        };
        // Checked with the area stats, category and HardMode flag the instance is prepared with on arrival
        // (PrepareInstanceArea): a seed reserved with other stats is played at a replacement seed.
        var league = ServerLeagues.Resolve(player.Character.LeagueForm, player.Character.League, LeagueCatalog.Startup);
        var request = new AreaStatsRequest(CharacterName(player), player.Character.League, area, run)
            { Seed = plan.Seed, HardMode = league.HardMode };
        uint seed = ServerLevels.PlayableSeed(plan.Area, plan.Seed, plan.AreaLevel, InstanceEvents.ComposeAreaStats(league, request),
            InstanceEvents.ComposeLeagueCategory(league, request), [(plugin, state)], league.HardMode);
        if (!Ready(ServerLevels.For(plan.Area, seed, plan.AreaLevel), plan)) return false;
        Plans.Add(run, plan);
        module.Log($"{run.Owner}: signing contract {plan.ContractRow}, {plan.Area} level {plan.AreaLevel}, seed {plan.Seed}, "
            + $"rogue {plan.Wing.Crew[0]}, objective {plan.Objective}, {cost} Markers due on arrival");
        return await OpenLaunch(player, area, seed, run);
    }

    // HeistHubRules (Rulesets row 106): the client's MissionEntryPortal reports itself to it (heist_portal_created) and
    // labels itself with the WorldAreas row the ruleset holds, else "Heist Location". 0x2c9 mode 1 (u16 WorldAreas hash)
    // sets that row and relabels the portal (reader 0x14168fdc0, label 0x14168fc60).
    static byte? hubRules;
    static byte? HubRules => hubRules ??= ClientTables.TableOrEmpty("Rulesets")
        .FirstOrDefault(r => r.Text("Id") == "HeistHubRules") is { Table: not null } row && row.Index <= byte.MaxValue ? (byte)row.Index : null;

    static (QuestObjectTypes.Info Info, StateMachineData States, int Machine)? Machine(string type)
    {
        var info = QuestObjectTypes.Find(type);
        var typeRow = ObjectTypes.All().FirstOrDefault(t => t.Type == type);
        if (info is null || typeRow.Type is null || !QuestObject.CanSerialize(info.Components, true)
            || ObjectTypes.StateMachine(typeRow.Row, ObjectTypes.SharedStates()) is not { } states
            || info.Components.ToList().IndexOf("StateMachine") is not (>= 0 and var machine)) return null;
        return (info, states, machine);
    }

    static (int X, int Y, float Rotation, float? Z) LaunchSpot(Player player)
    {
        var placed = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == LaunchType);
        var (x, y) = placed is not null ? (placed.X, placed.Y) : player.Layout.Near((LaunchX, LaunchY));
        return (x, y, placed?.Rotation ?? 0, placed is not null && !float.IsNaN(placed.Z) ? placed.Z : null);
    }

    static async Task<bool> OpenLaunch(Player player, ushort area, uint seed, MapDevice.Run run)
    {
        await CloseLaunch(CharacterName(player));
        if (Machine(LaunchType) is null) return false;
        var launch = new Launch(CharacterName(player), area, seed, run);
        Launches[launch.Owner] = launch;
        if (!await ShowLaunch(player, launch, opening: true))
        {
            Launches.TryRemove(new(launch.Owner, launch));
            return false;
        }
        // The party in the harbour with the owner sees it open too.
        foreach (var member in GameEvents.ResolvePartyMembers(player))
            if (member != player && ReferenceEquals(member.Area, player.Area) && !member.Closed && !member.LeavingArea)
                await ShowLaunch(member, launch, opening: true);
        return true;
    }

    // One player's own view of the launch.
    static async Task<bool> ShowLaunch(Player player, Launch launch, bool opening)
    {
        if (Machine(LaunchType) is not var (info, states, machine)) return false;
        var (x, y, rotation, z) = LaunchSpot(player);
        var open = states.Set("open", opening ? 0 : 1);
        await SetQuestFlags(player, [LaunchFlag]);
        if (HubRules is byte rules)
            await Send(player, InstanceRulesets.Data(rules, [1, (byte)launch.Area, (byte)(launch.Area >> 8)]),
                $"0x02c9 HeistHubRules mission portal area {AreaTransitionCatalog.NameOf(launch.Area) ?? launch.Area.ToString()}");
        uint id = player.Instance.World.TakeObjectId();
        var obj = new QuestObject(x, y, info.Components, rotation, z) { StateMachine = open, InteractionFlags = 1 };
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, LaunchTypeHash, obj.Blob()),
                $"0x02bb Heist mission portal 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: opening))
                return false;
            if (opening)
            {
                open = open.Set("open", 1);
                await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)machine, open),
                    $"0x02bc Heist mission portal 0x{id:x} opens");
            }
        }
        finally { Program.ViewOf.Value = previousView; }
        launch.Views[player] = new View(id, x, y, (byte)machine, open);
        return true;
    }

    // The owner's launch closes: shared state open = 0 plays its closing (animation 1) and turns its targeting and map
    // marker off, in front of everyone shown it who is still there.
    static async Task CloseLaunch(string owner)
    {
        if (!Launches.TryRemove(owner, out var launch)) return;
        foreach (var (player, view) in launch.Views.ToArray())
        {
            launch.Views.TryRemove(player, out _);
            if (player.Closed || player.LeavingArea || !HeistTables.IsRogueHarbour(player.Layout.Id)) continue;
            await SetQuestFlags(player, [LaunchFlag], on: false);
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await SendWorldRecord(player, view.Id, InstanceEntities.StateMachineUpdate(view.Id, view.Machine, view.States.Set("open", 0)),
                    $"0x02bc Heist mission portal 0x{view.Id:x} closed");
                RemoveAfterDelay(player, view.Id, 1.5, $"0x02bd remove Heist mission portal 0x{view.Id:x}");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
    }

    // The heist's instance a launch leads into: the owner's run of it.
    static Launch? LaunchInto(Player player) => MapRunOf(player) is { } run && Launches.TryGetValue(run.Owner, out var launch)
        && ReferenceEquals(launch.Run, run) ? launch : null;

    /// <summary>The owner came out of the heist with its target: the harbour's portal to it closes.</summary>
    static Task Escaped(Player player) => HeistWingEncounter.Escaped(player.Instance) && IsOwner(player)
        ? CloseLaunch(CharacterName(player)) : Task.CompletedTask;

    static async Task UseLaunch(Player player, Launch launch, View view, double at)
    {
        if (player.PlayerLife == 0 || player.LeavingArea || player.PendingTransfer is not null) return;
        if (!await WorldOf(player).WalkUpTo(view.X, view.Y, 10, at)) return;
        if (!Launches.TryGetValue(launch.Owner, out var still) || still != launch || player.PendingTransfer is not null) return;
        bool owner = string.Equals(launch.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);
        ulong instance;
        lock (launch)
        {
            instance = launch.Instance;
            if (instance == 0 && (launch.Opening || !owner)) instance = ulong.MaxValue;
            else if (instance == 0) launch.Opening = true;
        }
        if (instance == ulong.MaxValue)
        {
            await PlayerOf(player).Tell(owner ? "The Heist is opening." : "The Heist has not been opened by its owner yet.");
            return;
        }
        if (instance != 0 && await AreaInstances.Gone(player, launch.Area, instance))
        {
            await PlayerOf(player).Tell("The instance does not exist.");
            await CloseLaunch(launch.Owner);
            return;
        }
        bool answered = false;
        await ChangeArea(player, new PendingTransfer(launch.Area, instance, New: instance == 0, AtSpawn: true)
        {
            Map = launch.Run, Seed = instance == 0 ? launch.Seed : 0, TransitionType = InstanceTransfer.TransitionMapPortal,
            Done = response =>
            {
                lock (launch)
                {
                    answered = true;
                    if (instance == 0) launch.Opening = false;
                    if (response.Ok && response.Instance != 0 && launch.Instance == 0) launch.Instance = response.Instance;
                }
            },
        }, "Heist contract");
        // Refused before Auth was asked (dead, already leaving): nobody else waits on this opening.
        if (instance == 0 && player.PendingTransfer is null) lock (launch) if (!answered) launch.Opening = false;
    }

    public static void Register(IModuleContext module)
    {
        var id = module.Manifest.Id;
        InstanceEvents.TerrainPluginStates.Add(id, request => Plan(request.Map) is { } plan
            && request.Area == request.Map!.Area.Hash16 && AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is { } plugin
            ? [(plugin, plan.State())] : null);
        GameEvents.PortalBlocked.Add(id, player => Plan(MapRunOf(player)) is not null);
        GameEvents.AreaRuleset.Add(id, player => HubRules is byte rules && HeistTables.IsRogueHarbour(player.Layout.Id) ? (rules, null) : null);
        GameEvents.PlayerLeaving.Add(id, (player, why) =>
        {
            foreach (var launch in Launches.Values) launch.Views.TryRemove(player, out var gone);
            return Task.CompletedTask;
        });
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            foreach (var launch in Launches.Values)
                if (launch.Views.TryGetValue(player, out var view) && view.Id == use.TargetId)
                {
                    await UseLaunch(player, launch, view, at);
                    return true;
                }
            return false;
        });
        // The standing launch is there again whenever its owner or one of their party comes back to the harbour: one only,
        // the player's own else a party member's, as they all stand at the same cell.
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (!HeistTables.IsRogueHarbour(player.Layout.Id)) return;
            var launch = Launches.GetValueOrDefault(CharacterName(player)) ?? GameEvents.ResolvePartyMembers(player)
                .Select(member => Launches.GetValueOrDefault(CharacterName(member))).FirstOrDefault(l => l is not null);
            if (launch is not null) await ShowLaunch(player, launch, opening: false);
        });
        GameEvents.ArrivalSpot.Add(id, (player, kind) => kind == ArrivalOutsideLaunch && HeistTables.IsRogueHarbour(player.Layout.Id)
            ? OutsideLaunch(player) : null);
        // The owner's death in the heist closes it, and so does its instance's end.
        GameEvents.PlayerDied.Add(id, (player, _) => Current(player) is not null && IsOwner(player)
            && LaunchInto(player) is { } launch ? CloseLaunch(launch.Owner) : Task.CompletedTask);
        InstanceEvents.InstanceClosing.Add(id, instance =>
        {
            foreach (var launch in Launches.Values.Where(l => ReferenceEquals(l.World, instance)).ToArray())
                _ = CloseLaunch(launch.Owner);
        });
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            var run = MapRunOf(player);
            if (Plan(run) is not { } plan || run!.ContentData is not { } data
                || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } hub) return;
            if (LaunchInto(player) is { } launch)
                lock (launch)
                {
                    launch.Instance = player.InstanceNumber;
                    launch.World = player.Instance;
                }
            if (!Ready(player.Layout.Level, plan) || !HeistWingEncounter.Supported(player, plan)
                || !await AddPortal(player)
                || (!player.Instance.HasState(Paid) && (!IsOwner(player)
                    || !await HeistPlanning.Pay(player, plan, uint.Parse(data[Slot]), data[Payload], int.Parse(data[Cost])))))
            {
                module.Log($"{CharacterName(player)}: contract not admitted in {plan.Area} seed {player.Seed}");
                await PlayerOf(player).Tell("Unable to start that Heist. No payment taken.");
                await Return(player, hub);
            }
        });
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (Current(player) is null || !player.Instance.ContentState.TryGetValue(Portal, out var value)
                || value != use.TargetId.ToString()) return false;
            if (player.PlayerLife == 0 || player.LeavingArea || player.PendingTransfer is not null
                || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } hub) return true;
            var (x, y) = PortalAt(player);
            if (!await WorldOf(player).WalkUpTo(x, y, 10, at)) return true;
            await HeistWingEncounter.Leave(player);
            await HeistContraband.Extracted(player, HeistWingEncounter.Escaped(player.Instance));
            await Escaped(player);
            await Return(player, hub);
            return true;
        });
    }

    // Outside the mission portal: a step from it towards the harbour's spawn, where its waypoint stands (Estimated: the
    // official server's arrival cell is not in our captures).
    static (int X, int Y) OutsideLaunch(Player player)
    {
        var (x, y, _, _) = LaunchSpot(player);
        double dx = player.Layout.SpawnX - x, dy = player.Layout.SpawnY - y, length = Math.Sqrt(dx * dx + dy * dy);
        return length < 1 ? player.Layout.Near((x, y))
            : player.Layout.Near((x + (int)Math.Round(dx / length * 10), y + (int)Math.Round(dy / length * 10)));
    }

    static (int X, int Y) PortalAt(Player player)
    {
        var (x, y, _) = player.Layout.Level!.Start!.Value;
        return player.Layout.Near((x + 8, y));
    }

    static async Task<bool> AddPortal(Player player)
    {
        var contents = player.Instance.ContentState;
        if (contents.TryGetValue(Portal, out var saved) && uint.TryParse(saved, out uint id) && player.Area.Objects.Has(id)) return true;
        if (Machine(ExitType) is not var (info, states, machine)) return false;
        var (x, y) = PortalAt(player);
        id = player.Instance.World.TakeObjectId();
        var obj = new QuestObject(x, y, info.Components, player.PortalRotationRadians) { StateMachine = states.Set("disabled", 1), InteractionFlags = 1 };
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, ExitTypeHash, obj.Blob()),
            $"0x02bb Heist extraction portal 0x{id:x} at ({x}, {y})", wake: true)) return false;
        contents[Portal] = id.ToString();
        await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)machine, states.Set("disabled", 0)),
            $"0x02bc Heist extraction portal 0x{id:x} opens");
        return true;
    }

    static async Task Return(Player player, ushort hub) =>
        await ChangeArea(player, new PendingTransfer(hub, 0, false, AtSpawn: true)
            { TransitionType = InstanceTransfer.TransitionMapPortal, ArrivalKind = ArrivalOutsideLaunch }, "Heist extraction");
}

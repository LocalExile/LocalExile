using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>How a run ends: the Bathysphere (<c>ExtractionObject</c>), the Allflame Capsules of a Voyage
/// (<c>SummonExtractionObject</c>, their window on inventory 113 and its Send to Surface / Call Bathysphere, ruleset ops
/// 2 and 3), a Chart's backup capsule (<c>SummonExtractionObjectFallback</c>), the ride up to the encounter's own deck
/// with the Sulphur and the CollectionChest (inventory 114), and the failures: death, drowning, leaving another way.
/// <para>H: the objects, their states (<c>landed</c> 0 suspended, 1 dropped, 2 the start one), the gates (QuestFlags
/// 3562 on the Bathysphere, 2020 and a filled 113 for Send to Surface, an empty 113 for Call Bathysphere), the window
/// kind 0x68 and the ruleset modes. M/G: the window's first u32 = the capsule (what enables its buttons was not found),
/// the 30 s descent in 3 stages, the backup capsule beside the Bathysphere, "the last capsule" = the last
/// unsent one, the fail line under 25 % of the run's possible Sulphur, the CollectionChest's window kind 0x6f, a death
/// or another exit ending the run for everyone in it, and the Sulphur as one stack at the deck's LootSpiralMarker.</para></summary>
internal static class DeepwaterExtraction
{
    public enum Kind { Bathysphere, Capsule, Backup }

    /// <summary>A Bathysphere or capsule of the run: its object, place and state.</summary>
    public sealed class Device
    {
        public required Kind Kind { get; init; }
        public required uint Id { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        /// <summary>A Bathysphere's <c>landed</c>: 2 the start one, 0 while a called one descends, 1 once it landed.</summary>
        public int Landed { get; set; }
        /// <summary>A capsule that sent its items up, or that called the Bathysphere: it took off.</summary>
        public bool Sent, Called;
        /// <summary>A Voyage's start Bathysphere once another was called: sent with <c>landed</c> 0, which disables its
        /// Targetable (ExtractionObject.ot, H), since QuestFlags 3562 would otherwise enable it with the called one. It
        /// gets no drop task. G: the real server's handling is unknown (removing it is the fallback).</summary>
        public bool Retired { get; set; }
        /// <summary>A Voyage's entry capsule beside the start Bathysphere: it can only call the Bathysphere (the wiki).</summary>
        public bool Entry { get; init; }
        /// <summary>A Bathysphere whose hatch opened when it became usable (its <c>open</c> clip), and one that is closing
        /// for the ride up.</summary>
        public bool HatchOpen, Closing;
        public string Name => Entry ? "entry capsule" : Kind.ToString();
        public string Type => Kind switch
        {
            Kind.Bathysphere => DeepwaterConstants.ExtractionObject,
            Kind.Capsule => DeepwaterConstants.SummonExtractionObject,
            _ => DeepwaterConstants.SummonExtractionObjectFallback,
        };
    }

    /// <summary>The capsule and Loot (collection) windows' owners (ClientState.ModuleWindow).</summary>
    public const string CapsuleWindow = "deepwater-capsule", CollectionWindow = "deepwater-collection";
    /// <summary>Inventories rows 113 (DeepwaterExtractionInventory1, the capsule's 12×5) and 114
    /// (DeepwaterCollectionInventory1, the deck's 12×40; 05-inventories-and-ui.md).</summary>
    public const byte CapsuleRow = 113, CollectionRow = 114;
    /// <summary>S→C 0x7b kinds: ExtractionInventory (the capsule window) and CollectionInventory.</summary>
    const byte CapsuleUi = 0x68, CollectionUi = 0x6f;
    /// <summary>G: the called Bathysphere's descent, in <see cref="DropStages"/> stages of the
    /// <c>DeepwaterBathysphereDrop</c> task (stage 0 at the call, 1500 up; the last one on the ground).</summary>
    public const double Descent = 30;
    public const uint DropStages = 3;
    /// <summary>G: the backup (Chart) or entry (Voyage) capsule's distance from the start Bathysphere (size 12).</summary>
    const int BackupBeside = 16;
    const string CollectionChest = "Metadata/Terrain/Leagues/Deepwater/Objects/CollectionChest";
    const string LootSpiralMarker = "Metadata/Terrain/Leagues/Deepwater/Objects/LootSpiralMarker";
    const string Sulphur = "Metadata/Items/Currency/CurrencyDeepwater";
    /// <summary>MainBathysphere01.ao's rig (MainBathyspheres/rig.amd, clips in file order): <c>close</c> 0 (1666 ms:
    /// HatchCreak, HatchClose, HatchSpin), <c>land_01</c> 7 (1666 ms), <c>open</c> 8 (1666 ms: steam, HatchOpen, its light,
    /// the <c>blast</c> event). ExtractionObject.ot has no state hook for <c>open</c> or <c>close</c>, so only the server
    /// plays them: <c>open</c> once the Bathysphere can be used (after <c>land_01</c> for a called one), <c>close</c> at
    /// the ride up, which waits for it. The .ao's <c>open_idle_01</c> (a looping view of <c>open</c>'s last frame) has no
    /// clip index that is known, so the hatch is left as <c>open</c> ends (G: whether it holds open; check live).</summary>
    const uint HatchCloseClip = 0, HatchOpenClip = 8;
    internal const double HatchSeconds = 1.666;
    const double LandSeconds = 1.666;
    internal static readonly object ExtractionProtectionOwner = new();
    static readonly IReadOnlyDictionary<uint, int> ExtractionProtectionStats = new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1 };

    static Dictionary<string, StateMachineData?> States = [];

    public static void LoadGameData()
    {
        var shared = ObjectTypes.SharedStates();
        string[] types = [DeepwaterConstants.ExtractionObject, CollectionChest];
        States = ObjectTypes.All().Where(t => types.Contains(t.Type)).ToDictionary(t => t.Type, t => ObjectTypes.StateMachine(t.Row, shared));
    }

    static QuestObjectTypes.Info? Info(string type) =>
        QuestObjectTypes.Find(type) is { } info && QuestObject.CanSerialize(info.Components, States.GetValueOrDefault(type) is not null) ? info : null;

    // ---- the plan ----

    /// <summary>Finds a walkable, reachable spot near <paramref name="start"/> with at least <see cref="BackupBeside"/>
    /// cells of clearance so the capsule never overlaps the Bathysphere.</summary>
    static (int X, int Y) FindCapsuleSpot(AreaLayout layout, (int X, int Y) start)
    {
        (int X, int Y)? best = null;
        double bestDist = 0;
        const int Angles = 16;
        int[] radii = [BackupBeside, BackupBeside + 4, BackupBeside + 8, BackupBeside + 12, BackupBeside + 16];
        bool Open(int x, int y) => layout.Walkable is null || layout.WalkableFor(x, y, 0);
        foreach (int r in radii)
        {
            for (int i = 0; i < Angles; i++)
            {
                double a = i * (Math.Tau / Angles);
                var raw = (start.X + (int)Math.Round(Math.Cos(a) * r), start.Y + (int)Math.Round(Math.Sin(a) * r));
                var candidate = layout.Near(raw);
                if (!Open(candidate.X, candidate.Y)) continue;
                double dist = double.Hypot(candidate.X - start.X, candidate.Y - start.Y);
                if (dist <= bestDist) continue;
                if (layout.Walkable is not null)
                {
                    ClientPathfinder.FindPath(start, candidate, Open, layout.GridW, layout.GridH,
                        blockers: null, moverSize: 1, minRange: 0, maxRange: 2, tolerance: -1,
                        limit: ClientPathfinder.SearchLimit.Player, out bool reached);
                    if (!reached) continue;
                }
                (best, bestDist) = (candidate, dist);
                if (dist >= BackupBeside) return candidate;
            }
        }
        return best ?? layout.Near((start.X + BackupBeside, start.Y));
    }

    /// <summary>Places the Bathysphere and a capsule at the start, plus a capsule in each other Voyage cell.</summary>
    public static void Plan(Player player, DeepwaterRun run, (int X, int Y) start, Action<string> log)
    {
        var at = FindCapsuleSpot(player.Layout, start);
        uint bathysphereId = player.TakeObjectId();
        var entry = new Device
        {
            Kind = run.Voyage ? Kind.Capsule : Kind.Backup,
            Entry = run.Voyage, Id = player.TakeObjectId(), X = at.X, Y = at.Y,
        };
        var devices = new List<Device>
        {
            new() { Kind = Kind.Bathysphere, Id = bathysphereId, X = start.X, Y = start.Y, Landed = 2 },
            entry,
        };
        if (run.Voyage)
            foreach (var cell in run.Board.Cells.Skip(1))
                if (cell.Point("bathysphere") is { } p)
                    devices.Add(new() { Kind = Kind.Capsule, Id = player.TakeObjectId(), X = p.X, Y = p.Y });
        lock (run.Gate) run.Devices.AddRange(devices);
        log($"Allflame extraction: Bathysphere at ({start.X}, {start.Y}), {entry.Name} at ({entry.X}, {entry.Y})"
            + (run.Voyage ? $", {devices.Count - 2} cell capsules" : ""));
    }

    // ---- the objects ----

    /// <summary>Creates a device; <paramref name="stage"/> is a descending Bathysphere's current drop stage.</summary>
    static async Task Create(Player player, Device device, uint? stage)
    {
        if (Info(device.Type) is not { } info) return;
        var obj = new QuestObject(device.X, device.Y, info.Components, 0, null, null,
            TransitionState: (byte)(device.Sent || device.Called ? info.States : 1));
        if (device.Kind == Kind.Bathysphere)
            obj = obj with
            {
                StateMachine = States.GetValueOrDefault(device.Type)?.Set("landed", device.Landed),
                HideMinimapIcon = device.Retired,
                // A re-entry during the descent picks it up at the current stage.
                Tasks = device.Landed == 0 && !device.Retired && stage is { } s ? [(DeepwaterConstants.BathysphereDropTask, DropTask(DropStages, s))] : [],
            };
        var modPlayer = PlayerOf(player);
        if (!await global::Game.SendWorldCreate(modPlayer, device.Id, InstanceEntities.CreateObject(device.Id, InstanceEntities.ObjectTypeHash(device.Type), obj.Blob()),
            $"0x02bb Allflame {device.Name} 0x{device.Id:x} at ({device.X}, {device.Y}){(device.Kind == Kind.Bathysphere ? $" landed {device.Landed}" : device.Sent || device.Called ? " (gone)" : "")}"))
            return;
        await global::Game.SendWorldRecord(modPlayer, device.Id, InstanceProtocol.EnterWakeZone(device.Id));
    }

    static byte[] DropTask(uint stages, uint stage)
    {
        var b = new byte[8];
        BitConverter.TryWriteBytes(b.AsSpan(0), stages);
        BitConverter.TryWriteBytes(b.AsSpan(4), stage);
        return b;
    }

    /// <summary>The descent's stage at <paramref name="now"/>: one per <see cref="Descent"/> / <see cref="DropStages"/>
    /// seconds, the last one held until the landing.</summary>
    static uint DropStage(double descentStart, double now) =>
        (uint)Math.Clamp(Math.Floor((now - descentStart) / (Descent / DropStages)), 0, DropStages - 1);

    static async Task SendDropStage(Player player, Device device, uint stage) =>
        await global::Game.SendWorldRecord(PlayerOf(player), device.Id, InstanceEntities.UpdateTask(device.Id, DeepwaterConstants.BathysphereDropTask, DropTask(DropStages, stage)),
            $"0x02c3 Allflame Bathysphere 0x{device.Id:x} drop stage {stage}/{DropStages}");

    /// <summary>Creates the run's Bathyspheres and capsules on this connection as they are now, and the deck's
    /// CollectionChest once someone rode up.</summary>
    public static async Task Show(Player player, DeepwaterRun run)
    {
        Device[] devices;
        uint? stage;
        double now = AreaTime(player);
        lock (run.Gate)
        {
            devices = [.. run.Devices];
            stage = run.Phase == DeepwaterRun.RunPhase.Descending && run.LandAt > 0 ? DropStage(run.DescentStart, now) : null;
        }
        foreach (var device in devices)
        {
            await Create(player, device, stage);
            // G: a hatch that opened before this entry opens again, as the clip's end pose has no create state.
            if (device.HatchOpen && !device.Closing) await PlayHatch(player, device, open: true);
        }
        if (run.Phase == DeepwaterRun.RunPhase.Descending && run.LandAt > now)
            await PlayerOf(player).Send(InstanceTimers.CountdownTimer((uint)Math.Max(1, Math.Ceiling(run.LandAt - now))),
                $"0x0162 countdown timer: {Math.Max(1, Math.Ceiling(run.LandAt - now)):0} s (Bathysphere descent)");
        if (run.DeckChest != 0) await ShowDeckChest(player, run);
    }

    static Task PlayHatch(Player player, Device device, bool open) =>
        global::Game.SendWorldRecord(PlayerOf(player), device.Id, InstanceProtocol.AnimationUpdate(device.Id, 0, open ? HatchOpenClip : HatchCloseClip, 1),
            $"0x01b2 Allflame Bathysphere 0x{device.Id:x} hatch {(open ? "opens" : "closes")}");

    internal static bool IsDisconnected(Player player) =>
        player.Closed
        || player.LeavingArea
        || player.Connection.WorldOutput.Closed
        || player.Connection.Ended.Task.IsCompleted;

    internal static bool IsDisconnect(Exception ex, Player player) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || (ex is OperationCanceledException or InvalidOperationException
            && IsDisconnected(player));

    /// <summary>Sends a per-viewer device update to each live member with isolated transport-error handling.</summary>
    static async Task BroadcastDeviceUpdate(IEnumerable<Player> members, Func<Player, Task> send)
    {
        var previousView = Program.ViewOf.Value;
        try
        {
            foreach (var member in members)
            {
                if (member.Closed || member.LeavingArea) continue;
                Program.ViewOf.Value = member;
                try { await send(member); }
                catch (Exception ex) when (IsDisconnect(ex, member)) { }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    /// <summary>The Bathysphere that can be used now (a Chart's start one, a Voyage's called one once landed) opens its
    /// hatch on every member's connection; once per Bathysphere.</summary>
    public static async Task OpenHatch(Player player, DeepwaterRun run)
    {
        Device? device;
        lock (run.Gate)
        {
            device = run.Devices.LastOrDefault(d => d.Kind == Kind.Bathysphere && !d.Retired && (run.Voyage ? d.Landed == 1 : d.Landed == 2));
            if (device is null || device.HatchOpen || run.Phase == DeepwaterRun.RunPhase.Ended) return;
            device.HatchOpen = true;
        }
        await BroadcastDeviceUpdate(DeepwaterLoot.Members(player), member => PlayHatch(member, device, open: true));
    }

    static async Task Transition(Player player, Device device)
    {
        if (Info(device.Type) is not { } info || QuestObject.TransitionableIndex(info.Components) is not (int t and >= 0)) return;
        await global::Game.SendWorldRecord(PlayerOf(player), device.Id, InstanceEntities.TransitionableUpdate(device.Id, (byte)t, (byte)info.States),
            $"0x02bc Allflame {device.Kind} 0x{device.Id:x} takes off (Transitionable → {info.States})");
    }

    static async Task SendLanded(Player player, Device device)
    {
        if (Info(device.Type) is not { } info || States.GetValueOrDefault(device.Type) is not { } states) return;
        int index = info.Components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        await global::Game.SendWorldRecord(PlayerOf(player), device.Id, InstanceEntities.StateMachineUpdate(device.Id, (byte)index, states.Set("landed", device.Landed)),
            $"0x02bc Allflame Bathysphere 0x{device.Id:x} landed = {device.Landed}");
    }

    /// <summary>The run's flags on an entry: the Bathysphere's gate (3562) while it can be used, the Voyage's defence
    /// (3572) while a called Bathysphere is coming or waiting; the deck's 3625 only after a ride up; the CollectionChest's
    /// 3547 while the collection (114) holds items, as it is a session flag the save drops (L: gone after an area change).</summary>
    public static async Task SyncFlags(Player player, DeepwaterRun run)
    {
        bool extract = run.Phase == DeepwaterRun.RunPhase.Extractable || run.Phase == DeepwaterRun.RunPhase.Collapsing && !run.Voyage;
        bool defend = run.Phase == DeepwaterRun.RunPhase.Descending;
        var on = new List<string>();
        var off = new List<string>();
        void Want(string flag, bool want) { if (player.Character.HasQuestFlag(flag) != want) (want ? on : off).Add(flag); }
        Want(DeepwaterConstants.CanExtract, extract);
        Want(DeepwaterConstants.VoyageDefend, defend);
        if (run.Phase != DeepwaterRun.RunPhase.Ended) Want(DeepwaterConstants.InPseudoHub, false);
        Want(DeepwaterConstants.StoredItems, ItemsOf(player).Items(CollectionRow).Count > 0);
        if (on.Count > 0) await SetQuestFlags(player, on);
        if (off.Count > 0) await SetQuestFlags(player, off, on: false);
    }

    // ---- use ----

    /// <summary>C→S 0x24 on a Bathysphere, capsule or the deck's CollectionChest of the run; false when the object is not
    /// one of these.</summary>
    public static async Task<bool> Use(IModuleContext module, Player player, DeepwaterRun run, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var world = WorldOf(player);
        var modPlayer = PlayerOf(player);
        if (run.DeckChest != 0 && use.TargetId == run.DeckChest)
        {
            if (DeckChestAt(player) is { } chest && await world.WalkUpTo(chest.X, chest.Y, (Info(CollectionChest)?.Size ?? 1) + 2, requestedAt))
            {
                player.StashOpen = false;
                player.GuildStashOpen = false;
                player.TradeStashOpen = false;
                global::Game.CloseBenchState(player);
                player.ModuleWindow = CollectionWindow;
                player.ModuleWindowAnchor = (CollectionWindow, chest.X, chest.Y);
                await modPlayer.Send(InstanceWaypoints.OpenUi(CollectionUi, run.DeckChest), $"0x007b open CollectionInventory (kind 0x{CollectionUi:x2}, inventory 114) at the CollectionChest 0x{run.DeckChest:x} (G)");
            }
            return true;
        }
        Device? device;
        lock (run.Gate) device = run.Devices.FirstOrDefault(d => d.Id == use.TargetId);
        if (device is null) return false;
        double now = AreaTime(player);
        string? why = null;
        if (run.Phase == DeepwaterRun.RunPhase.Ended) why = "the run ended";
        else if (player.PlayerLife == 0) why = "dead";
        else if (device.Retired) why = "a Voyage leaves by the called Bathysphere";
        else if (device.Kind == Kind.Bathysphere && (!player.Character.HasQuestFlag(DeepwaterConstants.CanExtract) || device.Landed == 0))
            why = device.Landed == 0 ? "still descending" : "not DeepwaterCanExtract";
        // A Voyage leaves only by the Bathysphere it called (the wiki: calling "moves the Bathysphere there"); the start
        // one at cell 0 stays as scenery (G: the client may still show it as usable).
        else if (device.Kind == Kind.Bathysphere && run.Voyage && device.Landed == 2) why = "a Voyage leaves by the called Bathysphere";
        else if (device.Kind != Kind.Bathysphere && (device.Sent || device.Called)) why = "it took off";
        else if (device.Kind != Kind.Bathysphere && !run.InLight((device.X, device.Y), now)) why = "not within Lanternlight";
        if (why is not null)
        {
            module.Log($"{modPlayer.Character} <= 0x0024 Allflame {device.Name} 0x{device.Id:x} refused: {why}");
            await DeepwaterLoot.EndAction(player);
            return true;
        }
        int reach = (Info(device.Type)?.Size ?? 1) + 2;
        if (!await world.WalkUpTo(device.X, device.Y, reach, requestedAt)) return true;
        double arrivedAt = AreaTime(player);
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || run.Phase == DeepwaterRun.RunPhase.Ended
            || (device.Kind != Kind.Bathysphere && (device.Sent || device.Called || !run.InLight((device.X, device.Y), arrivedAt))))
        {
            await DeepwaterLoot.EndAction(player);
            return true;
        }
        switch (device.Kind)
        {
            case Kind.Bathysphere:
                if (!await BeginBathysphereExtraction(module, player, run, device, arrivedAt))
                    await DeepwaterLoot.EndAction(player);
                break;
            case Kind.Backup:
                lock (run.Gate)
                {
                    if (device.Called) return true;
                    device.Called = true;
                }
                module.Log($"{modPlayer.Character} <= 0x0024 Allflame backup capsule 0x{device.Id:x}: an early exit, a failure");
                await BroadcastDeviceUpdate(DeepwaterLoot.Members(player), member => Transition(member, device));
                await global::Game.AreaDelay(player, BackupTakeoffSeconds);
                await End(module, player, run, backup: true);
                break;
            default:
                lock (run.Gate)
                {
                    if (run.Phase == DeepwaterRun.RunPhase.Ended || device.Sent || device.Called) return true;
                    run.OpenCapsule[modPlayer.Character] = device.Id;
                    run.CapsuleUsers.Add(modPlayer.Character);
                }
                global::Game.CloseBenchState(player);
                player.StashOpen = false;
                player.GuildStashOpen = false;
                player.TradeStashOpen = false;
                player.ModuleWindow = CapsuleWindow;
                player.ModuleWindowAnchor = (CapsuleWindow, device.X, device.Y);
                await modPlayer.Send(InstanceWaypoints.OpenUi(CapsuleUi, device.Id),
                    $"0x007b open ExtractionInventory (kind 0x{CapsuleUi:x2}, inventory 113) for {device.Name} 0x{device.Id:x} (G: the u32 is the capsule)");
                break;
        }
        return true;
    }

    /// <summary>Why the held item may not go into inventory 113: only a Dredge item (the client's own gate, the item's
    /// contraband flag) through an open capsule window of a running run.</summary>
    public static string? CapsuleRefusal(Player player, DeepwaterRun? run, byte row, Item item)
    {
        if (row != CapsuleRow) return null;
        if (run is null || run.Phase == DeepwaterRun.RunPhase.Ended) return "no Allflame run here";
        if (!DredgeItem(player, item)) return "only Dredge items go into a capsule";
        lock (run.Gate) return UsableCapsule(player, run) is null ? "no capsule window is open" : null;
    }

    static Device? UsableCapsule(Player player, DeepwaterRun run) =>
        run.Phase != DeepwaterRun.RunPhase.Ended && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && player.ModuleWindow == CapsuleWindow
            && OpenCapsuleOf(player, run) is { Sent: false, Called: false } capsule ? capsule : null;

    static PlayerInventories CapsuleItemsOf(Player player, string character) =>
        PlayerInventories.For(character, global::Game.ItemsFor(player));

    static InventoryItem[] OtherCapsuleItems(Player player, DeepwaterRun run) => run.CapsuleUsers
        .Where(name => !StringComparer.OrdinalIgnoreCase.Equals(name, CharacterName(player)))
        .SelectMany(name => CapsuleItemsOf(player, name).Items(CapsuleRow))
        .ToArray();

    static bool CanOccupy(IEnumerable<InventoryItem> occupied, int x, int y, PlayerInventories.Shape shape)
    {
        var slot = InstanceInventories.PlayerDefaults[CapsuleRow];
        return x >= 0 && y >= 0 && x + shape.Width <= slot.Width && y + shape.Height <= slot.Height
            && !occupied.Any(i => ShapeOf(i.Item) is { } size
                && i.X < x + shape.Width && x < i.X + size.Width
                && i.Y < y + shape.Height && y < i.Y + size.Height);
    }

    static (byte X, byte Y)? FreeCapsuleCell(InventoryItem[] occupied, PlayerInventories.Shape shape)
    {
        var slot = InstanceInventories.PlayerDefaults[CapsuleRow];
        for (int x = 0; x + shape.Width <= slot.Width; x++)
            for (int y = 0; y + shape.Height <= slot.Height; y++)
                if (CanOccupy(occupied, x, y, shape)) return ((byte)x, (byte)y);
        return null;
    }

    public static async Task<bool> PickCapsule(Player player, DeepwaterRun? run, InstanceItems.PickUpItem pick)
    {
        if (pick.InventoryId != PlayerInventories.InventoryId(CapsuleRow)) return false;
        if (run is null) return true;
        var items = ItemsOf(player);
        InventoryItem? held = null;
        lock (run.Gate)
            if (UsableCapsule(player, run) is not null) held = items.PickUp(CapsuleRow, pick.ItemId);
        if (held is not null)
            await SendMove(player, items, held, CapsuleRow, PlayerInventories.Cursor);
        return true;
    }

    public static Task<bool> PlaceCapsule(Player player, DeepwaterRun? run, InstanceItems.PlaceItem place) =>
        PlaceCapsule(player, run, place.InventoryId, (int)place.X, (int)place.Y, place.A != 0);

    public static Task<bool> PlaceOnCapsuleItem(Player player, DeepwaterRun? run, InstanceItems.ItemAction action) =>
        PlaceCapsule(player, run, action.InventoryId, 0, 0, global::Game.OneOf(action), action.ItemId);

    static async Task<bool> PlaceCapsule(Player player, DeepwaterRun? run, uint inventory, int x, int y, bool one, uint? onto = null)
    {
        if (inventory != PlayerInventories.InventoryId(CapsuleRow)) return false;
        if (run is null) return true;
        var items = ItemsOf(player);
        PlayerInventories.Placement? done = null;
        lock (run.Gate)
        {
            if (onto is uint target)
            {
                if (items.Items(CapsuleRow).FirstOrDefault(item => item.Id == target) is not { } cell) return true;
                (x, y) = (cell.X, cell.Y);
            }
            if (UsableCapsule(player, run) is not null && items.Items(PlayerInventories.Cursor).FirstOrDefault() is { } held
                && DeepwaterDredge.Dredged(held.Item) && ShapeOf(held.Item) is { } shape
                && CanOccupy(OtherCapsuleItems(player, run), x, y, shape))
                done = items.Place(CapsuleRow, x, y, ShapeOf, out _, one: one, player: player);
        }
        if (done is null) return true;
        if (done.Merged || done.Rest is not null)
        {
            await global::Game.SendMerged(player, items, done);
        }
        else
        {
            var modPlayer = PlayerOf(player);
            await modPlayer.Send(InstanceItems.InventoryChange(inventory, items.NextRevision(CapsuleRow),
                done.Displaced is { } displaced ? [displaced.Id] : [], [done.Placed]), "0x00bf place an item in the Allflame Capsule");
            await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [done.Held.Id], done.Displaced is { } swap ? [swap] : []),
                "0x00bf update cursor after Allflame Capsule placement");
        }
        return true;
    }

    /// <summary>The held item carries the Dredge flag (includes stacks split via 0x7c).</summary>
    static bool DredgeItem(Player player, Item item) =>
        DeepwaterDredge.Dredged(item) && ItemsOf(player).Items(PlayerInventories.Cursor).Any(i => ReferenceEquals(i.Item, item) || i.Item == item);

    /// <summary>Why a Dredge item may not go into this row: the client keeps a contraband item out of every inventory but
    /// the main and expanded ones (InventoryIdKey 0) and the capsule's (0x41) (0x141d65f80); the server mirrors it (G: the
    /// exact rows, by Inventories row).</summary>
    public static string? DredgeRefusal(byte row, Item item) =>
        row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory or CapsuleRow
            || !DeepwaterDredge.Dredged(item)
            ? null : "a Dredge item goes only into the main inventory or a capsule";

    /// <summary>C→S 0x0112, Ctrl + click with the capsule window open: an item from the main (or expanded) inventory into
    /// the first free cell of 113, or one from 113 to the first free cell of the main inventory. The client waits for
    /// nothing but the two 0xbf (B2 of the step's research), so a refusal is only logged.</summary>
    public static async Task QuickMove(IModuleContext module, Player player, DeepwaterRun run, InstanceItems.LeagueWindowMove move)
    {
        var modPlayer = PlayerOf(player);
        var items = ItemsOf(player);
        byte from = move.Into ? move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory : CapsuleRow;
        byte to = move.Into ? CapsuleRow : PlayerInventories.MainInventory;
        string what = $"0x0112 Ctrl + click item {move.ItemId} {(move.Into ? "into" : "out of")} the capsule";
        InventoryItem? placed = null;
        lock (run.Gate)
        {
            var it = items.Items(from).FirstOrDefault(i => i.Id == move.ItemId);
            if (UsableCapsule(player, run) is not null && it is not null && (!move.Into || DeepwaterDredge.Dredged(it.Item)))
            {
                var shape = ShapeOf(it.Item) ?? new(1, 1, "");
                var cell = move.Into
                    ? FreeCapsuleCell([.. items.Items(CapsuleRow), .. OtherCapsuleItems(player, run)], shape)
                    : items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
                if (cell is { } target) placed = MoveItem(items, it, from, to, target);
            }
        }
        if (placed is not null)
        {
            await SendMove(player, items, placed, from, to);
            module.Log($"{modPlayer.Character} <= {what}: row {from} → row {to} at ({placed.X}, {placed.Y})");
        }
        else module.Log($"{modPlayer.Character} <= {what}: refused (capsule unavailable, invalid item or no shared space)");
    }

    /// <summary>Moves an item to the first free cell and sends the inventory changes.</summary>
    static async Task<InventoryItem?> Move(Player player, InventoryItem it, byte from, byte to)
    {
        var items = ItemsOf(player);
        var shape = ShapeOf(it.Item) ?? new(1, 1, "");
        if (items.FreeCell(to, shape.Width, shape.Height, ShapeOf) is not { } cell) return null;
        var placed = MoveItem(items, it, from, to, cell);
        if (placed is not null) await SendMove(player, items, placed, from, to);
        return placed;
    }

    static InventoryItem? MoveItem(PlayerInventories items, InventoryItem it, byte from, byte to, (byte X, byte Y) cell)
    {
        InventoryItem? placed = null;
        Saves.Atomically(() =>
        {
            if (items.Remove(from, it.Id) is { } taken) placed = items.Put(to, taken with { X = cell.X, Y = cell.Y });
        });
        return placed;
    }

    static async Task SendMove(Player player, PlayerInventories items, InventoryItem placed, byte from, byte to)
    {
        var modPlayer = PlayerOf(player);
        await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from), [placed.Id], []),
            $"0x00bf inventory {PlayerInventories.InventoryId(from)}: remove item {placed.Id}");
        await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: add item {placed.Id} at ({placed.X}, {placed.Y})");
    }

    // ---- the collection (114) ----

    /// <summary>C→S 0x0113 (Ctrl + click in the Loot window) takes one item, ruleset 172 op 9 (Take All) every item that
    /// fits, out of the collection into the main inventory, the client waiting for the 0xbf pairs as for 0x0112. Then the
    /// CollectionChest's flag 3547 and model follow the count (G: the real server's order and a full inventory's answer
    /// are unknown; what does not fit stays).</summary>
    public static async Task TakeFromCollection(IModuleContext module, Player player, uint? itemId)
    {
        var modPlayer = PlayerOf(player);
        var items = ItemsOf(player);
        string what = itemId is { } one ? $"0x0113 Ctrl + click item {one} out of the collection" : "ruleset DeepwaterHubRules TakeAllLoot";
        if (player.ModuleWindow != CollectionWindow)
        {
            module.Log($"{modPlayer.Character} <= {what}: refused (no Loot window is open)");
            return;
        }
        var wanted = items.Items(CollectionRow).Where(i => itemId is null || i.Id == itemId).ToList();
        int taken = 0;
        foreach (var it in wanted)
            if (await Move(player, it, CollectionRow, PlayerInventories.MainInventory) is not null) taken++;
        module.Log($"{modPlayer.Character} <= {what}: {taken} of {wanted.Count} taken to the main inventory");
        if (taken == 0) return;
        if (items.Items(CollectionRow).Count == 0)
            await SetQuestFlags(player, [DeepwaterConstants.StoredItems], on: false);
        await SendCount(player);
    }

    /// <summary>C→S 0x0114: Ctrl + click an item from the collection (inventory 114) into the open personal stash,
    /// updating the CollectionChest quest flag and deck count when it succeeds.</summary>
    public static async Task MoveCollectionToStash(IModuleContext module, Player player, InstanceStash.CollectionToStash request)
    {
        var modPlayer = PlayerOf(player);
        if (player.ModuleWindow != CollectionWindow || !player.StashOpen)
        {
            module.Log($"{modPlayer.Character} <= 0x0114 collection item {request.ItemId} to stash tab {request.Tab}: refused (window or stash closed)");
            return;
        }
        if (!await global::Game.MoveCollectionToStash(player, request)) return;
        if (ItemsOf(player).Items(CollectionRow).Count == 0)
            await SetQuestFlags(player, [DeepwaterConstants.StoredItems], on: false);
        await SendCount(player);
    }

    // ---- the capsule's buttons ----

    static Device? OpenCapsuleOf(Player player, DeepwaterRun run)
    {
        lock (run.Gate)
            return run.OpenCapsule.TryGetValue(CharacterName(player), out uint id) ? run.Devices.FirstOrDefault(d => d.Id == id && d.Kind == Kind.Capsule) : null;
    }

    /// <summary>Ruleset op 2. Send the voyage’s stored items to each depositor’s own surface collection in one save.
    /// Needs IsMapOwner (the original owner). The entry or last usable capsule must stay available for calling the
    /// Bathysphere.</summary>
    public static async Task<IReadOnlyList<uint>> SendToSurface(IModuleContext module, Player player, DeepwaterRun run)
    {
        var modPlayer = PlayerOf(player);
        var members = DeepwaterLoot.Members(player).ToDictionary(CharacterName, StringComparer.OrdinalIgnoreCase);
        var deliveries = new List<(string Character, PlayerInventories Items, List<InventoryItem> Moved)>();
        Device? capsule;
        string? why;
        bool windowOpen;
        lock (run.Gate)
        {
            capsule = UsableCapsule(player, run);
            windowOpen = capsule is not null || run.OpenCapsule.ContainsKey(modPlayer.Character) || player.ModuleWindow == CapsuleWindow;
            var deposits = run.CapsuleUsers.Select(name => (Name: name, Items: CapsuleItemsOf(player, name)))
                .Where(owner => owner.Items.Items(CapsuleRow).Count > 0).ToArray();
            if (capsule is null) why = "no usable capsule window open";
            else if (capsule.Entry) why = "the entry capsule can only call the Bathysphere";
            // H: the window enables Send to Surface only with IsMapOwner (DeepwaterModule grants it to the run's
            // owner). Guests' deposits go to their own collections when the owner sends.
            else if (!player.Character.HasQuestFlag(DeepwaterConstants.MapOwner)) why = "not IsMapOwner";
            else if (deposits.Length == 0) why = "the capsule is empty";
            else if (run.Devices.Count(d => d.Kind == Kind.Capsule && !d.Sent && !d.Called) <= 1)
                why = "the last capsule (the player would be stranded)";
            else if (deposits.Any(owner => !AllFit(owner.Items))) why = "a surface collection has no room for its deposit";
            else
            {
                Saves.Atomically(() =>
                {
                    foreach (var (name, items) in deposits)
                    {
                        var moved = new List<InventoryItem>();
                        foreach (var stored in items.Items(CapsuleRow))
                        {
                            var shape = ShapeOf(stored.Item) ?? new(1, 1, "");
                            var cell = items.FreeCell(CollectionRow, shape.Width, shape.Height, ShapeOf)
                                ?? throw new InvalidOperationException("The reserved Allflame collection cells have changed.");
                            var removed = items.Remove(CapsuleRow, stored.Id)
                                ?? throw new InvalidOperationException("An Allflame Capsule deposit changed during take-off.");
                            moved.Add(items.Put(CollectionRow, removed with
                            {
                                X = cell.X, Y = cell.Y,
                                Item = removed.Item with { HeaderFlags = (ushort)(removed.Item.HeaderFlags & ~DeepwaterDredge.DredgeFlags) },
                            }));
                        }
                        DeepwaterDredge.Untrack(name, moved.Select(item => item.Id).ToArray());
                        // QuestFlags 3547 is a session flag (SessionQuestFlags), never saved: the live send below and
                        // SyncFlags (from the collection) set it.
                        deliveries.Add((name, items, moved));
                    }
                });
                capsule.Sent = true;
                why = null;
            }
        }

        if (why is not null)
        {
            module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules SendItemsToSurface refused: {why}");
            // The client closed its window after sending op 2; the server's window state follows when it had one.
            if (windowOpen) await CloseWindow(player, run);
            if (capsule is { Entry: true })
                await modPlayer.Send(InstanceChat.ChatLine("This capsule can only call the Bathysphere. Take the items out of it first."),
                    "0x0017 chat line: the entry capsule cannot send to the surface");
            return [];
        }

        foreach (var (name, items, moved) in deliveries)
        {
            if (!members.TryGetValue(name, out var member)) continue;
            uint[] removed = [.. moved.Select(item => item.Id)];
            await PlayerOf(member).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(CapsuleRow),
                items.NextRevision(CapsuleRow), removed, []), "0x00bf remove sent Allflame Capsule items");
            await PlayerOf(member).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(CollectionRow),
                items.NextRevision(CollectionRow), [], moved), "0x00bf items arrive in the player's surface collection");
            await SetQuestFlags(member, [DeepwaterConstants.StoredItems]);
            await SendCount(member);
        }
        foreach (var member in members.Values)
            await CloseWindow(member, run, capsule);
        AfterWindow(module, player, "the capsule's take-off", async () =>
        {
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), capsule!.Id,
                member => Transition(member, capsule!));
        });
        module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules SendItemsToSurface: capsule 0x{capsule!.Id:x} sent "
            + $"{deliveries.Sum(delivery => delivery.Moved.Count)} items for {deliveries.Count} players");
        return [.. deliveries.Where(delivery => StringComparer.OrdinalIgnoreCase.Equals(delivery.Character, modPlayer.Character))
            .SelectMany(delivery => delivery.Moved.Select(item => item.Id))];
    }

    /// <summary>Whether every item in the capsule (113) finds a cell in the collection (114) at once, placed as
    /// <see cref="SendToSurface"/> places them (the first free cell, column by column).</summary>
    static bool AllFit(PlayerInventories items)
    {
        var slot = InstanceInventories.PlayerDefaults[CollectionRow];
        var taken = items.Items(CollectionRow).Select(i => ShapeOf(i.Item) is { } s ? (X: (int)i.X, Y: (int)i.Y, W: (int)s.Width, H: (int)s.Height) : (X: (int)i.X, Y: (int)i.Y, W: 0, H: 0)).ToList();
        foreach (var it in items.Items(CapsuleRow))
        {
            var shape = ShapeOf(it.Item) ?? new(1, 1, "");
            int w = shape.Width, h = shape.Height;
            (int X, int Y)? cell = null;
            for (int x = 0; cell is null && x + w <= slot.Width; x++)
                for (int y = 0; y + h <= slot.Height; y++)
                    if (!taken.Any(t => t.X < x + w && x < t.X + t.W && t.Y < y + h && y < t.Y + t.H)) { cell = (x, y); break; }
            if (cell is not { } c) return false;
            taken.Add((c.X, c.Y, w, h));
        }
        return true;
    }

    /// <summary>Ruleset op 3, Call Bathysphere (also the HUD's leave button): at an open, unsent capsule of a Voyage (the
    /// entry one too) with an empty 113. The capsule takes off, a Bathysphere descends there (<c>landed</c> 0, task 0x2387) for 30 s, the
    /// lanterns of the other cells collapse and the swarm starts; then it lands (<c>landed</c> 1) and can be used.</summary>
    public static async Task CallBathysphere(IModuleContext module, Player player, DeepwaterRun run)
    {
        var modPlayer = PlayerOf(player);
        Device? capsule = null;
        double now = AreaTime(player);
        string? why = null;
        bool windowOpen = false;
        Device? bathysphere = null, start = null;
        if (!run.Voyage) why = "a Chart leaves by its Bathysphere or the backup capsule (G)";
        else
            lock (run.Gate)
            {
                capsule = UsableCapsule(player, run);
                windowOpen = capsule is not null || run.OpenCapsule.ContainsKey(modPlayer.Character) || player.ModuleWindow == CapsuleWindow;
                if (run.Phase != DeepwaterRun.RunPhase.Exploring) why = $"the run is {run.Phase}";
                else if (capsule is null) why = "no usable capsule window open";
                else if (run.CapsuleUsers.Any(name => CapsuleItemsOf(player, name).Items(CapsuleRow).Count > 0))
                    why = "the capsule holds items";
                else
                {
                    capsule.Called = true;
                    run.Phase = DeepwaterRun.RunPhase.Descending;
                    run.LandAt = now + Descent;
                    run.DescentStart = now;
                    run.DropStage = 0;
                    bathysphere = new Device { Kind = Kind.Bathysphere, Id = player.TakeObjectId(), X = capsule.X, Y = capsule.Y, Landed = 0 };
                    run.Devices.Add(bathysphere);
                    start = run.Devices.FirstOrDefault(d => d.Kind == Kind.Bathysphere && d.Landed == 2);
                    if (start is not null) (start.Retired, start.Landed) = (true, 0);
                }
            }
        if (why is not null || bathysphere is null)
        {
            module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules RequestExtraction refused: {why}");
            if (windowOpen) await CloseWindow(player, run);
            return;
        }
        module.Log($"{modPlayer.Character} <= 0x02ca DeepwaterRules RequestExtraction: {capsule!.Name} 0x{capsule.Id:x} calls the Bathysphere 0x{bathysphere.Id:x}, {Descent:0} s");
        await CloseWindow(player, run);
        await CloseOtherOpenCapsules(player, run, capsule);
        AfterWindow(module, player, "the Bathysphere call", async () =>
        {
            var members = DeepwaterLoot.Members(player).ToList();
            await DeepwaterLoot.SendAbout(members, capsule.Id, member => Transition(member, capsule));
            await global::Game.SendToAreaMembers(members, member => Create(member, bathysphere, 0));
            if (start is not null)
                await DeepwaterLoot.SendAbout(members, start.Id, async member =>
                {
                    await SendLanded(member, start);
                    int miIdx = Info(start.Type)?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
                    if (miIdx >= 0)
                        await global::Game.SendWorldRecord(PlayerOf(member), start.Id, InstanceEntities.HideMinimapIcon(start.Id, (byte)miIdx),
                            $"0x02bc Allflame retired Bathysphere 0x{start.Id:x} hide minimap icon");
                });
            foreach (var member in members)
            {
                await SetQuestFlags(member, [DeepwaterConstants.VoyageDefend]);
                await PlayerOf(member).Send(InstanceTimers.CountdownTimer((uint)Math.Ceiling(Descent)),
                    $"0x0162 countdown timer: {Descent:0} s (Bathysphere descent)");
            }
            // The light at the capsule holds (G: the lanterns of its cell and any lighting it); the others collapse.
            var cell = run.Board.CellAt((capsule.X, capsule.Y));
            if (await DeepwaterCollapse.Start(module, player, run, l =>
            {
                long dx = l.X - capsule.X, dy = l.Y - capsule.Y;
                return !(cell is not null && cell.Contains((l.X, l.Y)) || dx * dx + dy * dy <= (long)DeepwaterConstants.BaseLanternRadius * DeepwaterConstants.BaseLanternRadius);
            }, null))
                // Valerie's warning, as at a Chart's collapse (lantern.ot LanternShrinkDialogueSubsequent).
                foreach (var member in DeepwaterLoot.Members(player)) await DeepwaterSpeech.LanternsShrinking(member, run);
        });
    }

    /// <summary>The capsule window pauses a lone player's game (C→S 0x1d4 1 as it opens) and a lockstep world record waits
    /// for the client's frames, so a button's world changes (the capsule taking off, the Bathysphere) go out after the
    /// window closes and the game runs again, off the message loop that has to read the client's 0x1d4 0 (L: sending
    /// them from the handler hung the connection). A caller who leaves before the pause ends skips the body for everyone:
    /// leaving fails the run for all its players (GameEvents.PlayerLeaving, <see cref="Fail"/>), and the per-tick work
    /// stops at the ended run, so nothing is left half done.</summary>
    static void AfterWindow(IModuleContext module, Player player, string what, Func<Task> body)
    {
        var instance = player.Instance;
        _ = Task.Run(async () =>
        {
            try
            {
                await global::Program.WhilePaused(player);
                if (!player.Closed && !player.LeavingArea && player.Instance == instance) await body();
            }
            catch (Exception ex) { module.Log($"{CharacterName(player)}: {what} failed: {ex.Message}"); }
        });
    }

    static async Task CloseOtherOpenCapsules(Player caller, DeepwaterRun run, Device capsule)
    {
        foreach (var member in DeepwaterLoot.Members(caller))
            if (!ReferenceEquals(member, caller)) await CloseWindow(member, run, capsule);
    }

    static async Task CloseWindow(Player player, DeepwaterRun run, Device? expected = null)
    {
        lock (run.Gate)
        {
            if (expected is not null && OpenCapsuleOf(player, run) != expected) return;
            run.OpenCapsule.Remove(CharacterName(player));
            if (player.ModuleWindow == CapsuleWindow)
            {
                player.ModuleWindow = null;
                player.ModuleWindowAnchor = null;
            }
        }
        if (DeepwaterRuleset.CloseCapsule() is { } close)
            await PlayerOf(player).Send(close, "0x02c9 ruleset DeepwaterRules mode 7: close the capsule window");
    }

    static async Task SendCount(Player player)
    {
        // Ruleset 171 is only in the encounter areas (03 §8); The Sovereign's CollectionChest has no count to follow.
        if (!DeepwaterGrid.IsEncounter(PlayerOf(player).AreaId)) return;
        int count = ItemsOf(player).Items(CollectionRow).Count;
        if (DeepwaterRuleset.CollectionCount((uint)count) is { } message)
            await PlayerOf(player).Send(message, $"0x02c9 ruleset DeepwaterRules mode 4: collection {count} items");
    }

    // ---- per tick ----

    /// <summary>One tick: a dead player ends the run (a failure); a called Bathysphere goes down a stage at a time and
    /// lands after its descent.</summary>
    public static async Task Tick(IModuleContext module, Player player, DeepwaterRun run, Func<Player, string, Task> failed)
    {
        if (run.Phase == DeepwaterRun.RunPhase.Ended || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        if (player.PlayerLife == 0)
        {
            // Peers can keep exploring while this player waits for resurrection.
            lock (run.Gate) if (!run.DeathsHandled.Add(player.Id)) return;
            await failed(player, "died");
            return;
        }
        lock (run.Gate) run.DeathsHandled.Remove(player.Id);
        if (run.Phase != DeepwaterRun.RunPhase.Descending) return;
        double now = AreaTime(player);
        Device? landed = null, lower = null;
        uint stage = 0;
        lock (run.Gate)
            if (run.Phase == DeepwaterRun.RunPhase.Descending && run.LandAt > 0)
            {
                var descending = run.Devices.LastOrDefault(d => d.Kind == Kind.Bathysphere && d.Landed == 0 && !d.Retired);
                if (now >= run.LandAt)
                {
                    run.Phase = DeepwaterRun.RunPhase.Extractable;
                    run.LandAt = 0;
                    landed = descending;
                    if (landed is not null) landed.Landed = 1;
                }
                else if ((stage = DropStage(run.DescentStart, now)) > run.DropStage && descending is not null)
                {
                    run.DropStage = stage;
                    lower = descending;
                }
            }
        if (lower is not null)
        {
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), lower.Id,
                member => SendDropStage(member, lower, stage));
            return;
        }
        if (landed is null) return;
        module.Log($"{CharacterName(player)}: Allflame Bathysphere 0x{landed.Id:x} landed at ({landed.X}, {landed.Y})");
        // M: whether Targetable re-reads its required quest flag on a flag change is untraced, so the flag goes first and
        // landed = 1 (which refreshes it) last. The stage past the last plays land_01 and ends the task.
        var members = DeepwaterLoot.Members(player).ToList();
        foreach (var member in members)
        {
            // With the tracker's "extract" (QuestFlags 3573) in a Voyage from the deck (G: the trigger).
            await SetQuestFlags(member, run is { Voyage: true, Plan: not null }
                ? [DeepwaterConstants.CanExtract, DeepwaterConstants.VoyageReturn] : [DeepwaterConstants.CanExtract]);
            if (member.Character.HasQuestFlag(DeepwaterConstants.VoyageDefend))
                await SetQuestFlags(member, [DeepwaterConstants.VoyageDefend], on: false);
            await PlayerOf(member).Send(InstanceTimers.HideCountdownTimer(),
                "0x0162 hide countdown timer (Bathysphere landed)");
        }
        await DeepwaterLoot.SendAbout(members, landed.Id, async member =>
        {
            await SendDropStage(member, landed, DropStages);
            await SendLanded(member, landed);
        });
        // The hatch opens once land_01 is over.
        run.After(now + LandSeconds, ticking => OpenHatch(ticking, run));
    }

    // ---- the ends ----

    /// <summary>Brief beat after triggering the backup capsule takeoff transition so its lift-off is visible before
    /// the screen fades to black for the ride up.</summary>
    const double BackupTakeoffSeconds = 0.4;

    /// <summary>Commits a Bathysphere extraction as soon as the hatch starts closing so neither lethal damage,
    /// drowning, nor a party member leaving during the <see cref="HatchSeconds"/> clip can fail an already-committed
    /// ride up. Riders gain <c>BaseCannotBeDamaged</c> and <c>0x00bb</c> action freeze for the hold and clear both on
    /// deck arrival (or on cancellation/error); capsule leftovers, Dredge unmarking, run-flag cleanup, and
    /// <see cref="DeepwaterRun.OnEnd"/> commit immediately so even an owner disconnect mid-clip preserves completion.</summary>
    internal static async Task<bool> BeginBathysphereExtraction(IModuleContext module, Player player, DeepwaterRun run, Device device, double arrivedAt)
    {
        if (!TryCommitExtraction(run, backup: false, device, out int sulphur, out bool success)) return false;
        var committed = DeepwaterLoot.Members(player).ToList();
        module.Log($"{CharacterName(player)} <= 0x0024 Allflame Bathysphere 0x{device.Id:x}: ride up after the hatch closes ({run.Outcome}, {sulphur} Sulphur, {committed.Count} players)");
        try
        {
            lock (run.Gate)
            {
                foreach (var member in committed)
                    if (!run.ExtractionRiders.Contains(member)) run.ExtractionRiders.Add(member);
            }
            foreach (var member in committed)
            {
                member.Area.SetStatBuff(new EntityId(member.Id), ExtractionProtectionOwner, ExtractionProtectionStats);
                if (!member.Closed && !member.LeavingArea)
                {
                    try
                    {
                        await PlayerOf(member).Send(InstanceProtocol.FreezeActions(true),
                            "0x00bb freeze actions for Bathysphere hatch close");
                    }
                    catch (Exception ex) when (IsDisconnect(ex, member)) { }
                }
            }
            await BroadcastDeviceUpdate(committed, member => PlayHatch(member, device, open: false));
            await CommitMembersAndEnd(module, run, committed, success);
            var rider = player;
            var instance = player.Instance;
            // Start the ride up on the area frame loop rather than awaiting FadeTeleportPlayer's ~0.2 s fade delay
            // inside Deepwater's AreaTick handler. Clear per-player ExecutionContext guards so a ticking member
            // disconnecting during the fade cannot suppress surviving party members' teleport or unfreeze packets.
            run.After(arrivedAt + HatchSeconds, ticking =>
            {
                if (module.Lifetime.Stopping.IsCancellationRequested) return Task.CompletedTask;
                var target = !rider.Closed && !rider.LeavingArea && rider.Instance == instance ? rider : ticking;
                _ = AreaFrames.Start(async () =>
                {
                    global::Game.AreaUpdateContext.Value = null;
                    Program.ActingPlayer.Value = null;
                    Program.ProjectileOutputGuard.Value = null;
                    if (module.Lifetime.Stopping.IsCancellationRequested) return;
                    try
                    {
                        await CompleteRideUp(module, target, run, sulphur, success, committed, actionsFrozen: true);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        module.Log($"{CharacterName(target)}: Bathysphere ride up failed: {ex.Message}");
                    }
                });
                return Task.CompletedTask;
            });
            return true;
        }
        catch
        {
            lock (run.Gate)
            {
                run.Extracting = false;
                run.ExtractionRiders.Clear();
            }
            foreach (var member in committed)
            {
                member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                if (!member.Closed && !member.LeavingArea)
                {
                    try
                    {
                        await PlayerOf(member).Send(InstanceProtocol.FreezeActions(false),
                            "0x00bb unfreeze actions after Bathysphere extraction abort");
                    }
                    catch (Exception ex) when (IsDisconnect(ex, member)) { }
                }
            }
            throw;
        }
    }

    internal static void UnloadExtraction(InstanceState instance, DeepwaterRun run)
    {
        Player[] riders;
        lock (run.Gate)
        {
            run.Extracting = false;
            if (run.ExtractionRiders.Count == 0) return;
            riders = [.. run.ExtractionRiders];
            run.ExtractionRiders.Clear();
        }
        var area = instance.World.Area;
        void Release(GameArea world)
        {
            foreach (var member in riders)
            {
                if (!ReferenceEquals(member.Instance, instance)) continue;
                world.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                if (!member.Closed && !member.LeavingArea)
                    _ = PlayerOf(member).Send(InstanceProtocol.FreezeActions(false), "0x00bb unfreeze actions on Deepwater unload");
            }
        }
        if (area.Driven && !area.Owned) area.Defer(Release);
        else Release(area);
    }

    static bool TryCommitExtraction(DeepwaterRun run, bool backup, Device? bathysphere, out int sulphur, out bool success)
    {
        lock (run.Gate)
        {
            if (run.Phase == DeepwaterRun.RunPhase.Ended || bathysphere is { Closing: true })
            {
                sulphur = 0;
                success = false;
                return false;
            }
            if (bathysphere is not null) bathysphere.Closing = true;
            int cap;
            (sulphur, cap) = (run.Sulphur, run.SulphurCap);
            bool done = run.Voyage ? run.Phase == DeepwaterRun.RunPhase.Extractable : run.Phase == DeepwaterRun.RunPhase.Collapsing;
            success = !backup && done && (cap == 0 || sulphur * 4 >= cap);
            run.Phase = DeepwaterRun.RunPhase.Ended;
            run.Extracting = true;
            run.LandAt = 0;
            run.CollapseEndAt = 0;
            run.Outcome = success ? "success" : backup ? "failure: the backup capsule" : !done ? "failure: not finished" : $"failure: {sulphur}/{cap} Sulphur";
            run.OpenCapsule.Clear();
            return true;
        }
    }

    static async Task CommitMember(IModuleContext module, Player member)
    {
        await Leftovers(module, member);
        await DeepwaterDredge.Clear(module, member);
        try
        {
            await SetQuestFlags(member,
                [DeepwaterConstants.CanExtract, DeepwaterConstants.LanternController,
                    DeepwaterConstants.MapOwner, DeepwaterConstants.VoyageDefend,
                    .. DeepwaterConstants.TutorialRunFlags.Where(member.Character.HasQuestFlag)],
                on: false);
        }
        catch (Exception ex) when (IsDisconnect(ex, member)) { }
    }

    static async Task CommitMembersAndEnd(
        IModuleContext module, DeepwaterRun run, IReadOnlyList<Player> members, bool success)
    {
        try { await DeepwaterLanterns.ClearTransfer(run, members); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
            or ObjectDisposedException)
        { }
        foreach (var member in members)
        {
            try { await CommitMember(module, member); }
            catch (Exception ex) when (IsDisconnect(ex, member)) { }
        }
        // Update post-run quest/league flags before deck arrival so the PseudoHub deck spawns
        // Valerie and props in the new quest stage.
        if (run.OnEnd is { } ended)
            await ended(members, success);
    }

    /// <summary>The ride up: everyone in the run goes to the deck's <c>default</c> point with the run's flags off and 3625
    /// on, the HUD's state 3 and the success or fail line (mode 5/6), the collection count (mode 4); the CollectionChest
    /// appears; the Sulphur drops as one stack at the deck's LootSpiralMarker (the clicker's). Success needs a Chart's
    /// lanterns all placed or a Voyage's called Bathysphere, and a quarter of the possible Sulphur (G); the backup capsule
    /// is a failure. Without a deck point the players travel to The Sovereign and the Sulphur goes to the inventory.
    /// Returns the members who rode up.</summary>
    public static async Task<IReadOnlyList<Player>> End(IModuleContext module, Player player, DeepwaterRun run, bool backup)
    {
        if (!TryCommitExtraction(run, backup, bathysphere: null, out int sulphur, out bool success)) return [];
        var members = DeepwaterLoot.Members(player).ToList();
        module.Log($"{CharacterName(player)}: Allflame {(run.Voyage ? "Voyage" : "Chart")} ends by the {(backup ? "backup capsule" : "Bathysphere")}: {run.Outcome}, {sulphur} Sulphur, {members.Count} players ride up");
        try
        {
            await CommitMembersAndEnd(module, run, members, success);
            return await CompleteRideUp(module, player, run, sulphur, success, members);
        }
        finally
        {
            lock (run.Gate) run.Extracting = false;
        }
    }

    static async Task<IReadOnlyList<Player>> CompleteRideUp(IModuleContext module, Player player, DeepwaterRun run,
        int sulphur, bool success, IReadOnlyList<Player> committedMembers, bool actionsFrozen = false)
    {
        if (module.Lifetime.Stopping.IsCancellationRequested) return [];
        var members = DeepwaterLoot.Members(player).Where(m => !m.Closed && !m.LeavingArea).ToList();
        var unfrozen = new HashSet<Player>();
        try
        {
            foreach (var member in committedMembers)
                if (!members.Contains(member))
                    member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
            foreach (var member in members)
            {
                if (!committedMembers.Contains(member))
                {
                    member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                    await CommitMember(module, member);
                }
            }
            if (module.Lifetime.Stopping.IsCancellationRequested) return [];
            var deck = run.Board.DeckDefault;
            if (deck is not null && run.DeckChest == 0 && DeckChestAt(player) is not null) run.DeckChest = player.TakeObjectId();
            var recipient = members.Contains(player) ? player : members.FirstOrDefault(m => !m.Closed && !m.LeavingArea);
            var instance = player.Instance;
            var deckRiders = new List<(Player Member, (int X, int Y) To)>();
            try
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (module.Lifetime.Stopping.IsCancellationRequested) return [];
                    var member = members[i];
                    if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Instance, instance))
                    {
                        member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                        continue;
                    }
                    try { await DeepwaterLoot.RemovePointer(member, run); }
                    catch (Exception ex) when (IsDisconnect(ex, member)) { }
                    if (deck is not { } at)
                    {
                        module.Log($"{CharacterName(member)}: the deck has no default point; "
                            + "travelling to The Sovereign");
                        if (member == recipient)
                        {
                            try { await Receive(member, sulphur); }
                            catch (Exception ex) when (IsDisconnect(ex, member)) { }
                        }
                        if (AreaTransitionCatalog.HashOf(DeepwaterModule.HubId) is { } hubHash)
                        {
                            try
                            {
                                await ChangeArea(member, new PendingTransfer(hubHash, 0, false, AtSpawn: true)
                                {
                                    TransitionType = InstanceTransfer.TransitionWaypoint,
                                }, "Allflame extraction (no deck)");
                            }
                            catch (Exception ex) when (IsDisconnect(ex, member)) { }
                        }
                        member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                        lock (run.Gate) run.ExtractionRiders.Remove(member);
                        continue;
                    }
                    try { await SetQuestFlags(member, [DeepwaterConstants.InPseudoHub]); }
                    catch (Exception ex) when (IsDisconnect(ex, member))
                    {
                        member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                        lock (run.Gate) run.ExtractionRiders.Remove(member);
                        continue;
                    }
                    if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Instance, instance))
                    {
                        member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                        lock (run.Gate) run.ExtractionRiders.Remove(member);
                        continue;
                    }
                    var to = member.Layout.Near((at.X + 4 * i, at.Y));
                    BumpPlayerAction(member);
                    // Avoid double-freezing when BeginBathysphereExtraction already froze riders.
                    if (!actionsFrozen && !member.Closed && !member.LeavingArea)
                    {
                        try
                        {
                            await PlayerOf(member).Send(InstanceProtocol.FreezeActions(true),
                                "0x00bb freeze actions for Deepwater bathysphere extraction");
                        }
                        catch (Exception ex) when (IsDisconnect(ex, member))
                        {
                            member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                            lock (run.Gate) run.ExtractionRiders.Remove(member);
                            continue;
                        }
                    }
                    if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Instance, instance))
                    {
                        member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                        lock (run.Gate) run.ExtractionRiders.Remove(member);
                        continue;
                    }
                    deckRiders.Add((member, to));
                }
                if (deckRiders.Count > 0)
                {
                    await Task.WhenAll(deckRiders.Select(async r =>
                    {
                        try
                        {
                            await global::Game.SendTransitionFade(
                                r.Member, r.To, "Deepwater bathysphere extraction");
                        }
                        catch (Exception ex) when (IsDisconnect(ex, r.Member)) { }
                    }));
                    if (!module.Lifetime.Stopping.IsCancellationRequested)
                        await ClearDeepwaterEnvironment(
                            player, run, "0x00df clear Deepwater environment on deck return");
                    foreach (var (member, to) in deckRiders)
                    {
                        if (module.Lifetime.Stopping.IsCancellationRequested) return [];
                        bool teleported = false;
                        bool Still() => !module.Lifetime.Stopping.IsCancellationRequested
                            && !member.Closed
                            && !member.LeavingArea
                            && member.PlayerLife > 0
                            && ReferenceEquals(member.Instance, instance);
                        try
                        {
                            if (!member.Closed && !member.LeavingArea && Still())
                            {
                                using (ProjectileMutation(member))
                                    member.Walk.Teleport(to.X, to.Y, ProjectileWorldTime(member));
                                teleported = await global::Game.SendWorldRecord(member, member.Id,
                                    () => InstanceProtocol.Teleport(
                                        member.Id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                                    $"0x01b7 player through Deepwater bathysphere extraction to ({to.X}, {to.Y})",
                                    still: Still);
                            }
                        }
                        catch (Exception ex) when (IsDisconnect(ex, member)) { }
                        member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
                        lock (run.Gate) run.ExtractionRiders.Remove(member);
                        if (!actionsFrozen && !member.Closed && !member.LeavingArea)
                        {
                            try
                            {
                                await PlayerOf(member).Send(InstanceProtocol.FreezeActions(false),
                                    "0x00bb unfreeze actions after Deepwater bathysphere extraction");
                            }
                            catch (Exception ex) when (IsDisconnect(ex, member)) { }
                            unfrozen.Add(member);
                        }
                        if (module.Lifetime.Stopping.IsCancellationRequested) return [];
                        if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Instance, instance))
                            continue;
                        if (teleported) await GameEvents.RunLocalGateUsed(member);
                        try
                        {
                            await SendEnd(member, success);
                            await SendCount(member);
                        }
                        catch (Exception ex) when (IsDisconnect(ex, member)) { }
                    }
                }
                else if (!module.Lifetime.Stopping.IsCancellationRequested)
                {
                    await ClearDeepwaterEnvironment(
                        player, run, "0x00df clear Deepwater environment on extraction end");
                }
            }
            finally
            {
                if (!actionsFrozen)
                    foreach (var (member, _) in deckRiders)
                    {
                        if (unfrozen.Contains(member) || member.Closed || member.LeavingArea) continue;
                        try
                        {
                            await PlayerOf(member).Send(InstanceProtocol.FreezeActions(false),
                                "0x00bb unfreeze actions after Deepwater bathysphere extraction");
                            unfrozen.Add(member);
                        }
                        catch (Exception ex) when (IsDisconnect(ex, member)) { }
                    }
            }
            List<Player> LiveMembers() =>
                DeepwaterLoot.Members(player).Where(m => !m.Closed && !m.LeavingArea).ToList();
            Player? SelectRecipient(List<Player> current) =>
                recipient is not null && !recipient.Closed && !recipient.LeavingArea
                    ? recipient : current.FirstOrDefault();
            if (module.Lifetime.Stopping.IsCancellationRequested) return [];
            var live = LiveMembers();
            // Each member's own, as on entry.
            if (deck is not null && run.DeckChest != 0)
                await BroadcastDeviceUpdate(live, member => ShowDeckChest(member, run));
            if (module.Lifetime.Stopping.IsCancellationRequested) return [];
            live = LiveMembers();
            if (deck is not null && sulphur > 0 && SelectRecipient(live) is { } dropTarget)
                await DropSulphur(module, dropTarget, sulphur);
            if (module.Lifetime.Stopping.IsCancellationRequested) return [];
            live = LiveMembers();
            if (deck is not null && run.OnDeckArrival is { } arrive)
            {
                foreach (var member in live)
                {
                    if (member.Closed || member.LeavingArea
                        || module.Lifetime.Stopping.IsCancellationRequested)
                        continue;
                    try { await arrive(member); }
                    catch (Exception ex) when (IsDisconnect(ex, member)) { }
                }
            }
            return live;
        }
        finally
        {
            lock (run.Gate)
            {
                run.Extracting = false;
                run.ExtractionRiders.Clear();
            }
            foreach (var member in committedMembers)
                member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
            foreach (var member in members)
                member.Area.RemoveStatBuff(new EntityId(member.Id), ExtractionProtectionOwner);
            if (actionsFrozen)
            {
                foreach (var member in committedMembers)
                {
                    if (unfrozen.Contains(member) || member.Closed || member.LeavingArea) continue;
                    try
                    {
                        await PlayerOf(member).Send(InstanceProtocol.FreezeActions(false),
                            "0x00bb unfreeze actions after Bathysphere extraction");
                    }
                    catch (Exception ex) when (IsDisconnect(ex, member)) { }
                }
            }
        }
    }

    /// <summary>At a ride up, what is still in the capsule grid (113) goes up with the player, unmarked: into the
    /// collection (114), or the main inventory when that is full; what fits nowhere stays in 113 (G: the wiki does not
    /// say; left there it would be a plain item in a grid the client keeps for contraband).</summary>
    static async Task Leftovers(IModuleContext module, Player player)
    {
        var items = ItemsOf(player);
        var left = items.Items(CapsuleRow).ToList();
        if (left.Count == 0) return;
        int collected = 0, carried = 0;
        var moved = new List<uint>(left.Count);
        bool expanded = ExpandedInventoryGranted(player);
        foreach (var it in left)
        {
            var plain = it with { Item = it.Item with { HeaderFlags = (ushort)(it.Item.HeaderFlags & ~DeepwaterDredge.DredgeFlags) } };
            InventoryItem? placed = null;
            byte row = 0;
            Saves.Atomically(() =>
            {
                ReadOnlySpan<byte> targets = expanded
                    ? [CollectionRow, PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
                    : [CollectionRow, PlayerInventories.MainInventory];
                foreach (byte to in targets)
                {
                    var shape = ShapeOf(it.Item) ?? new(1, 1, "");
                    if (items.FreeCell(to, shape.Width, shape.Height, ShapeOf) is not { } cell) continue;
                    if (items.Remove(CapsuleRow, it.Id) is null) return;
                    (placed, row) = (items.Put(to, plain with { X = cell.X, Y = cell.Y }), to);
                    if (to == CollectionRow) collected++; else carried++;
                    return;
                }
            });
            if (placed is null) continue;
            moved.Add(it.Id);
            if (player.Closed || player.LeavingArea) continue;
            try
            {
                await PlayerOf(player).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(CapsuleRow), items.NextRevision(CapsuleRow), [it.Id], []),
                    $"0x00bf inventory 113: remove item {it.Id} (ride up)");
                await PlayerOf(player).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(row), items.NextRevision(row), [], [placed]),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: "
                    + $"add item {placed.Id} from the capsule (ride up)");
            }
            catch (Exception ex) when (IsDisconnect(ex, player)) { }
        }
        DeepwaterDredge.Untrack(player, moved);
        if (collected > 0)
        {
            try { await SetQuestFlags(player, [DeepwaterConstants.StoredItems]); }
            catch (Exception ex) when (IsDisconnect(ex, player)) { }
        }
        module.Log($"{CharacterName(player)}: ride up with {left.Count} items in the capsule: {collected} to the collection, {carried} to the inventory (G)");
    }

    static async Task SendEnd(Player player, bool success)
    {
        var modPlayer = PlayerOf(player);
        await modPlayer.Send(InstanceTimers.HideMissionTimer(InstanceTimers.MissionTimerType.Deepwater),
            "0x0163 hide mission timer Deepwater (the run is over)");
        await modPlayer.Send(InstanceTimers.HideCountdownTimer(),
            "0x0162 hide countdown timer (the run is over)");
        if (DeepwaterRuleset.Collapse(3) is { } hide) await modPlayer.Send(hide, "0x02c9 ruleset DeepwaterRules mode 3: 3 (the run is over)");
        if ((success ? DeepwaterRuleset.Success() : DeepwaterRuleset.Failure()) is { } line)
            await modPlayer.Send(line, $"0x02c9 ruleset DeepwaterRules mode {(success ? 5 : 6)}: {(success ? "success" : "failure")}");
    }

    internal static async Task LoseUnextractedItems(IModuleContext module, Player member, DeepwaterRun run, string reason)
    {
        lock (run.Gate) run.OpenCapsule.Remove(CharacterName(member));
        bool live = !member.Closed && !member.LeavingArea;
        var items = ItemsOf(member);
        var left = items.Items(CapsuleRow);
        var removed = left.Where(it => items.Remove(CapsuleRow, it.Id) is not null).Select(it => it.Id).ToList();
        if (removed.Count > 0) module.Log($"{CharacterName(member)}: {removed.Count} items left in the capsule are lost");
        await DeepwaterDredge.Remove(module, member, live, reason);
        if (member.ModuleWindow == CapsuleWindow)
        {
            member.ModuleWindow = null;
            member.ModuleWindowAnchor = null;
        }
        if (!live) return;
        if (removed.Count > 0)
        {
            try
            {
                await PlayerOf(member).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(CapsuleRow), items.NextRevision(CapsuleRow), removed, []),
                    $"0x00bf inventory 113: {removed.Count} items lost");
            }
            catch (Exception ex) when (IsDisconnect(ex, member)) { }
        }
    }

    /// <summary>A failed run (a death, drowning, leaving another way): the run ends for everyone in it, its Sulphur is
    /// lost, the capsule's leftovers (113) and the Dredge are removed (G: for every player in it) and the fail line plays
    /// for those still here. The flags are
    /// put right at the next entry (StartRun). Returns the players it ended for.</summary>
    public static async Task<IReadOnlyList<Player>> Fail(IModuleContext module, Player player, DeepwaterRun run, string reason)
    {
        lock (run.Gate)
        {
            if (run.Phase == DeepwaterRun.RunPhase.Ended) return [];
            run.Phase = DeepwaterRun.RunPhase.Ended;
            run.LandAt = 0;
            run.CollapseEndAt = 0;
            run.Outcome = $"failure: {reason}, {run.Sulphur} Sulphur lost";
            run.Failed = true;
            run.OpenCapsule.Clear();
        }
        var members = DeepwaterLoot.Members(player).Append(player).Distinct().ToList();
        try { await DeepwaterLanterns.ClearTransfer(run, members); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
            or ObjectDisposedException)
        { }
        module.Log($"{CharacterName(player)}: Allflame {(run.Voyage ? "Voyage" : "Chart")} {run.Outcome}");
        foreach (var member in members)
        {
            try { await LoseUnextractedItems(module, member, run, reason); }
            catch (Exception ex) when (IsDisconnect(ex, member)) { }
            if (member.Closed || member.LeavingArea) continue;
            try
            {
                await SetQuestFlags(member,
                    [DeepwaterConstants.CanExtract, DeepwaterConstants.VoyageDefend,
                        .. DeepwaterConstants.TutorialRunFlags.Where(member.Character.HasQuestFlag)],
                    on: false);
                await SendEnd(member, success: false);
                await DeepwaterLoot.RemovePointer(member, run);
            }
            catch (Exception ex) when (IsDisconnect(ex, member)) { }
        }
        await ClearDeepwaterEnvironment(player, run, "0x00df clear Deepwater environment on run failure");
        if (run.OnEnd is { } ended) await ended(members, false);
        return members;
    }

    internal static readonly ushort[] DeepwaterEnvFallbackRows =
    [
        DeepwaterConstants.EnvChartEncounter,
        DeepwaterConstants.EnvVoyageEncounter,
        DeepwaterConstants.EnvBossEncounter,
        DeepwaterConstants.EnvChartEscape,
        DeepwaterConstants.EnvVoyageEscape,
    ];

    internal static async Task ClearDeepwaterEnvironment(Player target, DeepwaterRun run, string log)
    {
        try
        {
            await AreaEnvironments.Clear(target, DeepwaterConstants.EnvKey, -1e-7f, log,
                fallbackRows: DeepwaterEnvFallbackRows);
            Volatile.Write(ref run.EnvCleared, true);
        }
        catch (Exception ex) when (IsDisconnect(ex, target)) { }
    }

    // ---- the haul ----

    static (int X, int Y)? DeckChestAt(Player player) =>
        player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == CollectionChest) is { } o ? (o.X, o.Y) : null;

    static async Task ShowDeckChest(Player player, DeepwaterRun run)
    {
        if (DeckChestAt(player) is not { } at || Info(CollectionChest) is not { } info) return;
        var o = player.Layout.Level!.RoomObjects.First(r => r.Type == CollectionChest);
        var blob = new QuestObject(at.X, at.Y, info.Components, o.Rotation, null, null) { StateMachine = States.GetValueOrDefault(CollectionChest) }.Blob();
        var modPlayer = PlayerOf(player);
        if (await global::Game.SendWorldCreate(modPlayer, run.DeckChest, InstanceEntities.CreateObject(run.DeckChest, InstanceEntities.ObjectTypeHash(CollectionChest), blob),
            $"0x02bb Allflame CollectionChest 0x{run.DeckChest:x} at ({at.X}, {at.Y})"))
            await global::Game.SendWorldRecord(modPlayer, run.DeckChest, InstanceProtocol.EnterWakeZone(run.DeckChest));
    }

    static async Task DropSulphur(IModuleContext module, Player player, int amount)
    {
        if (ItemsFor(player).Find(Sulphur) is not { Supported: true } type)
        {
            module.Log($"{CharacterName(player)}: {Sulphur} is not an item the server writes; {amount} Sulphur not given");
            return;
        }
        var marker = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == LootSpiralMarker);
        var pos = player.Walk.Position(AreaTime(player));
        var at = player.Layout.Near(marker is not null ? (marker.X, marker.Y) : (pos.X + 3, pos.Y));
        int max = Math.Max(1, (int)(ShapeOf(ItemCatalog.Create(type))?.MaxStack ?? ushort.MaxValue));
        for (int left = amount, i = 0; left > 0; i++)
        {
            int stack = Math.Min(Math.Min(left, max), ushort.MaxValue);
            left -= stack;
            var ground = new WorldItemObject(at.X + i, at.Y, ItemCatalog.Create(type) with { StackSize = (ushort)stack });
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground,
                $"Allflame haul: {stack} Dead Man's Sulphur at ({ground.GridX}, {ground.GridY}){(marker is null ? " (beside the player, no LootSpiralMarker)" : "")}", justDropped: true);
        }
    }

    static async Task Receive(Player player, int amount)
    {
        if (amount <= 0 || ItemsFor(player).Find(Sulphur) is not { Supported: true } type) return;
        await WorldOf(player).ReceiveCurrency(type.Hash, amount, _ => true, "Allflame haul");
    }
}

using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Manages the Forbidden Sanctum hub (<c>SanctumFoyer_Fellshrine</c>, retail <c>church_intro.arm</c> layout)
/// and <c>SanctumFoyer_Start</c> (<c>grand_foyer.arm</c>):
/// spawns the Relic Altar (128, 190), Relic Locker (129, 130), and the airlock door (<c>SanctumAirlockBlocker</c>,
/// 151, 161) alongside Divinia (<c>SanctumNPCAirlock</c> at 142, 133), as <c>church_intro.arm</c> places them.
/// Placing a Forbidden Tome (<c>Metadata/Items/Sanctum/SanctumKey</c>) with Relics in the Relic Altar opens the door
/// (its <c>open</c> state); walking through the open door starts the run, sends the hub's target airlock (mode 0) and
/// hands off to that floor airlock.
/// </summary>
public sealed class SanctumHub
{
    // Retail church_intro.arm coordinates (placement code 0 at origin (46, 46) in the 391x391 grid):
    //   Spawn:                 (44 + 46, 143 + 46) = (90, 189)
    //   Stash:                 (67 + 46, 143 + 46) = (113, 189) angle 0.279523 (placed by StashCatalog)
    //   SanctumRelicDevice:    (82 + 46, 144 + 46) = (128, 190) angle 0
    //   SanctumLocker:         (83 + 46, 84 + 46)  = (129, 130) angle 3.1269
    //   SanctumNPCAirlock:     (96 + 46, 87 + 46)  = (142, 133) angle -2.27165 (placed by NpcCatalog)
    //   SanctumAirlockBlocker: (105 + 46, 115 + 46)= (151, 161) angle -1.5708 scale 1.07 (Shaper door model)
    public static readonly (int X, int Y, float Angle) RelicAltarSpot = (128, 190, 0f);
    public static readonly (int X, int Y, float Angle) RelicLockerSpot = (129, 130, 3.1269f);
    public static readonly (int X, int Y, float Angle) EntranceDoorSpot = (151, 161, 2 * MathF.PI - 1.5708f);
    const string AirlockDoorType = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumAirlockBlocker";
    const string AirlockDoorModel = "Metadata/Terrain/Theopolis/Reliquary/Feature/Shaper_thickwall_open_door_v01_01_shaperdoor.ao";
    /// <summary>Grid distance from the door at which walking through it enters the Sanctum.</summary>
    const int DoorEnterRadius = 6;

    public sealed class HubObjects
    {
        /// <summary>Set before the first await: area population and the player's entry both ask for the objects, and
        /// the second must not spawn a second set while the first is still being created.</summary>
        public bool ObjectsSpawning { get; set; }
        public uint RelicAltarId { get; set; }
        public uint RelicLockerId { get; set; }
        public uint EntranceDoorId { get; set; }
        /// <summary>The doorway's SanctumAirlockTransition (sanctumchurch_airlocktransition's tile object): the hover
        /// outline and "Area transition" label, targetable while the door is open (sanctum_ready 1).</summary>
        public uint DoorwayId { get; set; }
        public StateMachineData? DoorStates { get; set; }
        /// <summary>Each player's own view of the door: it opens for the one whose altar holds a run, not for the others.</summary>
        public System.Runtime.CompilerServices.ConditionalWeakTable<Player, DoorView> Views { get; } = new();
    }

    public sealed class DoorView
    {
        /// <summary>What this player was last sent (null: nothing yet).</summary>
        public bool? Open;
        /// <summary>The player was inside the door's enter radius last tick (entering triggers once per approach).</summary>
        public bool AtDoor;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<InstanceState, HubObjects> _hubs = new();

    /// <summary>Module unload: the hubs' object records go (a reload clears the objects it finds, see EnsureHubObjects).</summary>
    public void Clear() => _hubs.Clear();
    readonly SanctumEncounter _encounter;

    public SanctumHub(SanctumEncounter encounter) => _encounter = encounter;

    public HubObjects? Of(Player player) => _hubs.TryGetValue(player.Instance, out var h) ? h : null;

    /// <summary>Spawns the retail interactive objects in <c>SanctumFoyer_Fellshrine</c> / <c>SanctumFoyer_Start</c> (idempotent per instance).</summary>
    public async Task EnsureHubObjects(Player player)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return;

        var hub = _hubs.GetOrCreateValue(player.Instance);
        if (hub.RelicAltarId != 0 || hub.ObjectsSpawning) return;
        hub.ObjectsSpawning = true;

        // A module reload forgets the objects it put in this instance, which keeps them: clear any hub objects already
        // there (the Relic Altar, also its older SanctumMapDevice form, the Locker, the door and its doorway) so one set
        // stands, not one per reload.
        var hubTypes = new[]
        {
            SanctumTables.RelicAltarObjectId, SanctumTables.ClickableObjectId, SanctumTables.RelicLockerObjectId,
            AirlockDoorType, SanctumTables.AirlockTransitionObjectId,
        }.Select(InstanceEntities.ObjectTypeHash).ToHashSet();
        foreach (var (oldId, typeHash, _) in player.Area.Objects.SnapshotCreates())
            if (hubTypes.Contains(typeHash))
                await SendWorldRemoval(player, oldId, $"0x02bd Sanctum hub object 0x{oldId:x} (left over)");

        hub.RelicAltarId = await SpawnHubObject(player, SanctumTables.RelicAltarObjectId,
            RelicAltarSpot.X, RelicAltarSpot.Y, RelicAltarSpot.Angle,
            "Metadata/Terrain/Leagues/Sanctum/Objects/sanctum_relic_altar.ao", "Sanctum Relic Altar");

        hub.RelicLockerId = await SpawnHubObject(player, SanctumTables.RelicLockerObjectId,
            RelicLockerSpot.X, RelicLockerSpot.Y, RelicLockerSpot.Angle,
            "Metadata/Chests/Sanctum/Sanctum_Stash.ao", "Sanctum Relic Locker");

        // Both stand solid (object_size 4, blocking): the server's walking must know them as the client does, or a player
        // walking into one is moved back (rubber-banding by the altar and locker).
        if (hub.RelicAltarId != 0)
            await RegisterStationaryCollision(player, hub.RelicAltarId, SanctumTables.RelicAltarObjectId, RelicAltarSpot.X, RelicAltarSpot.Y,
                RelicAltarSpot.Angle, model: "Metadata/Terrain/Leagues/Sanctum/Objects/sanctum_relic_altar.ao");
        if (hub.RelicLockerId != 0)
            await RegisterStationaryCollision(player, hub.RelicLockerId, SanctumTables.RelicLockerObjectId, RelicLockerSpot.X, RelicLockerSpot.Y,
                RelicLockerSpot.Angle, model: "Metadata/Chests/Sanctum/Sanctum_Stash.ao");

        // Retail church_intro.arm has no portal here: the airlock door, closed until a Forbidden Tome is in the altar.
        (hub.EntranceDoorId, hub.DoorStates) = await SpawnHubObjectWithStates(player, AirlockDoorType,
            EntranceDoorSpot.X, EntranceDoorSpot.Y, EntranceDoorSpot.Angle, AirlockDoorModel, "Sanctum airlock door", scale: 1.07f);

        // Retail's doorway object, from the church's airlock-transition tile (nearest the door), else at the door.
        var level = player.Layout.Level;
        var doorway = (level?.TileQuestObjects ?? []).Concat(level?.RoomObjects ?? [])
            .Where(o => o.Type == SanctumTables.AirlockTransitionObjectId)
            .MinBy(o => (long)(o.X - EntranceDoorSpot.X) * (o.X - EntranceDoorSpot.X) + (long)(o.Y - EntranceDoorSpot.Y) * (o.Y - EntranceDoorSpot.Y));
        hub.DoorwayId = doorway is not null
            ? await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.AirlockTransitionObjectId, doorway.X, doorway.Y, doorway.Rotation,
                "Sanctum hub doorway", model: string.IsNullOrEmpty(doorway.Model) ? null : doorway.Model)
            : await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.AirlockTransitionObjectId,
                EntranceDoorSpot.X, EntranceDoorSpot.Y, EntranceDoorSpot.Angle, "Sanctum hub doorway");
        Console.WriteLine($"[sanctum] hub doorway 0x{hub.DoorwayId:x} " +
            (doorway is not null ? $"from tile object at ({doorway.X}, {doorway.Y}) {doorway.Model}" : "at the door (no tile object)"));
        await SyncDoor(player, hub);
    }

    /// <summary>Opens the airlock door while a run is active or a Forbidden Tome sits in the Relic Altar; walking
    /// through the open door starts the run (consuming the tome and Relics) and opens the Sanctum Map.</summary>
    public async Task OnTick(Player player)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash) || Of(player) is not { EntranceDoorId: not 0 } hub) return;
        var view = hub.Views.GetOrCreateValue(player);
        await SyncDoor(player, hub, view);
        if (view.Open != true) { view.AtDoor = false; return; }

        var pos = player.Walk.Position(AreaTime(player));
        long dx = pos.X - EntranceDoorSpot.X, dy = pos.Y - EntranceDoorSpot.Y;
        bool atDoor = dx * dx + dy * dy <= DoorEnterRadius * DoorEnterRadius;
        if (atDoor && !view.AtDoor)
        {
            view.AtDoor = true;
            await OpenSanctumMapFromHub(player);
        }
        else if (!atDoor) view.AtDoor = false;
    }

    /// <summary>Shows <paramref name="player"/> the door as their own altar has it: sent to them alone, so in a shared
    /// Foyer each player sees it open only for their own run (the world keeps it closed for newcomers).</summary>
    async Task SyncDoor(Player player, HubObjects hub, DoorView? view = null)
    {
        if (hub.DoorStates is null || hub.EntranceDoorId == 0) return;
        view ??= hub.Views.GetOrCreateValue(player);
        // Locked until a Forbidden Tome is in the Relic Altar (an unfinished run continues through Divinia's Sanctum Map).
        bool open = FindAltarTome(player) is { } tome && SanctumTome.HoldsRun(tome.Item)
            && _encounter.LoadRun(player) is { Active: true };
        if (open == view.Open) return;
        view.Open = open;
        // Set() marks the state server-owned (flag 0x02) so the client keeps "closed" instead of its own default.
        var states = hub.DoorStates.Set("open", open ? 1 : 0);
        var info = QuestObjectTypes.Find(AirlockDoorType);
        int smIndex = info is null ? 3 : info.Components.ToList().IndexOf("StateMachine");
        // 0x02bc is not an EntityMessage: as this player's own world record it stays ordered behind the frame's queued
        // records instead of overtaking them on the socket.
        await SendOwnWorldRecord(player, InstanceEntities.StateMachineUpdate(hub.EntranceDoorId, (byte)Math.Max(0, smIndex), states),
            open ? "0x02bc Sanctum airlock door open" : "0x02bc Sanctum airlock door closed");
        if (hub.DoorwayId != 0) await SanctumEncounter.SendObjectStateTo(player, hub.DoorwayId, "sanctum_ready", open ? 1 : 0);
    }

    /// <summary>The Forbidden Tome in the Relic Altar's tome slot (<c>CurrentSanctumRun1</c>), if any.</summary>
    static InventoryItem? FindAltarTome(Player player) => SanctumTome.InAltar(player);

    public Task OnAreaPopulated(AreaPopulated area) => EnsureHubObjects(area.Player);

    /// <summary>Spawns hub objects and sends the hub's target airlock for an active run (never opens the map in the Foyer).</summary>
    public async Task OnPlayerEntered(Player player)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return;
        await EnsureHubObjects(player);
        // The Relic Locker and the Altar's first slots need SanctumIntroSeenRelicDevice (the client re-checks it).
        await SanctumRelicSlots.OnSanctumReached(player);

        var run = _encounter.LoadRun(player);
        if (run is { Active: true } && SanctumWire.TargetAirlockHash(run) is { } airlock)
            await SanctumWire.SendHubAirlock(player, airlock);
    }

    /// <summary>Handles clicking the Relic Altar, Relic Locker, or Sanctum Entrance Door in the Foyer.</summary>
    public async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return false;
        if (Of(player) is not { } hub) return false;

        if (use.TargetId == hub.RelicAltarId)
        {
            await OpenRelicAltarWindow(player, hub.RelicAltarId);
            return true;
        }

        if (use.TargetId == hub.RelicLockerId)
        {
            // The Game module's Relic Locker window: its locker rules (Relics only, window open) guard every move.
            await WorldOf(player).OpenWindow(LeagueLockers.RelicWindow, InstanceWaypoints.RelicLockerUi, "0x007b open Relic Locker (0x46)");
            return true;
        }

        if (use.TargetId == hub.EntranceDoorId || (use.TargetId == hub.DoorwayId && hub.DoorwayId != 0))
        {
            await OpenSanctumMapFromHub(player);
            return true;
        }

        return false;
    }

    async Task OpenRelicAltarWindow(Player player, uint objectId)
    {
        player.BenchOpen = false;
        player.ModuleWindow = SanctumWire.RelicAltarWindow;
        var here = player.Walk.Position(AreaTime(player));
        player.ModuleWindowAnchor = (SanctumWire.RelicAltarWindow, here.X, here.Y);
        await SanctumWire.OpenRelicAltar(player, objectId);
    }

    /// <summary>Sends the hub's target airlock and hands off to that airlock (the Foyer never opens <c>SanctumMapWindow</c>).</summary>
    public async Task OpenSanctumMapFromHub(Player player)
    {
        if (player.LeavingArea) return;
        var run = _encounter.LoadRun(player);
        if (run is null || !run.Active)
            run = await TryStartNewRunFromHub(player);
        if (run is null || !run.Active)
            return;

        if (run.IsInBeyond)
        {
            await _encounter.EnterBeyond(player, run);
            return;
        }

        if (run.CurrentRoomCleared && run.NextRoomChoices().Count == 0 && run.CurrentFloor + 1 < SanctumRun.FloorCount)
            _encounter.AdvanceToNextFloor(player, run);
        if (SanctumWire.TargetAirlockHash(run) is not { } airlock)
            return;

        await SanctumWire.SendHubAirlock(player, airlock);
        await ChangeArea(player, new PendingTransfer(airlock, 0, New: true, AtSpawn: true),
            $"Enter Sanctum airlock 0x{airlock:x4} (floor {run.CurrentFloor + 1}, {Math.Clamp(run.NextRoomChoices().Count, 1, 3)} door(s))");
    }

    /// <summary>Re-sends the hub door's open state for this player after a run/tome change.</summary>
    public Task RefreshDoor(Player player) => Of(player) is { } hub ? SyncDoor(player, hub) : Task.CompletedTask;

    /// <summary>
    /// C→S 0x0106 (9 bytes: u16 opcode, u32 BE item id, u8 fromExpanded, u8 sourceSelector, u8 actionSelector):
    /// Ctrl+click of a Forbidden Tome/Research Tome or Relic into or out of the Relic Altar in
    /// <c>SanctumFoyer_Fellshrine</c>, with open-window, legality, space, ownership and atomic-save validation.
    /// </summary>
    public async Task<bool> OnRelicAltarMove(Player player, byte[] bytes)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return false;
        if (bytes.Length < 9) return true;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (Of(player) is not { RelicAltarId: not 0 } || player.ModuleWindow != SanctumWire.RelicAltarWindow)
        {
            Console.WriteLine("[sanctum] <= 0x0106 relic altar move refused: altar window is not open");
            return true;
        }
        uint itemId = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2));
        bool fromExpanded = bytes[6] != 0;
        byte sourceSelector = bytes[7];
        byte actionSelector = bytes[8];
        var inv = ItemsOf(player);
        if (itemId == 0 || inv.IsOffered(itemId)) return true;
        if (inv.RowOf(itemId) is not byte from) return true;

        bool fromAltar = from is SanctumRelics.RelicAltarInventoryId or SanctumRelics.SpecialRelicInventoryId
            or SanctumRelics.CurrentRunInventoryId;
        bool fromMain = from is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory;
        if (!fromAltar && !fromMain) return true;
        if (from == PlayerInventories.ExpandedInventory && !ExpandedInventoryGranted(player)) return true;
        if (fromMain && fromExpanded && from != PlayerInventories.ExpandedInventory) return true;
        if (fromMain && !fromExpanded && from == PlayerInventories.ExpandedInventory) return true;

        var entry = inv.Items(from).FirstOrDefault(i => i.Id == itemId);
        if (entry is null) return true;
        byte to;
        bool intoAltar;
        if (fromMain)
        {
            intoAltar = true;
            if (SanctumTome.IsTome(entry.Item) || SanctumTome.IsResearch(entry.Item))
                to = SanctumRelics.CurrentRunInventoryId;
            else if (LeagueLockers.IsRelicItem(ItemsFor(player), entry.Item))
                to = ItemsFor(player).ByHash(entry.Item.TypeHash)?.Class == "SanctumSpecialRelic"
                    ? SanctumRelics.SpecialRelicInventoryId
                    : SanctumRelics.RelicAltarInventoryId;
            else
                return true;
        }
        else
        {
            intoAltar = false;
            to = PlayerInventories.MainInventory;
            // A Tome slot / Relic Altar item only moves out; row 78 is the special relic slot.
            if (!SanctumTome.IsTome(entry.Item) && !SanctumTome.IsResearch(entry.Item)
                && !LeagueLockers.IsRelicItem(ItemsFor(player), entry.Item)) return true;
        }
        if (intoAltar && to == SanctumRelics.CurrentRunInventoryId
            && !(SanctumTome.IsTome(entry.Item) || SanctumTome.IsResearch(entry.Item))) return true;
        if (intoAltar && to != SanctumRelics.CurrentRunInventoryId && to != SanctumRelics.RelicAltarInventoryId
            && to != SanctumRelics.SpecialRelicInventoryId) return true;

        var shape = ShapeOf(entry.Item) ?? new(1, 1, "");
        (byte X, byte Y)? cell = null;
        if (intoAltar)
        {
            if (to == SanctumRelics.CurrentRunInventoryId)
            {
                if (inv.Items(to).Count == 0) cell = (0, 0);
            }
            else
            {
                cell = inv.FreeCell(to, shape.Width, shape.Height, ShapeOf);
            }
        }
        else
        {
            cell = inv.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf);
            if (cell is null && ExpandedInventoryGranted(player))
            {
                to = PlayerInventories.ExpandedInventory;
                cell = inv.FreeCell(to, shape.Width, shape.Height, ShapeOf);
            }
        }
        if (cell is not { } dest)
        {
            Console.WriteLine($"[sanctum] <= 0x0106 relic altar move item {itemId} from {from} to {to}: refused (no room)");
            return true;
        }

        InventoryItem? placed = null;
        Saves.Atomically(() =>
        {
            var live = inv.Items(from).FirstOrDefault(i => i.Id == itemId);
            if (live is null || inv.IsOffered(live.Id)) return;
            if (inv.Remove(from, live.Id) is not { } taken) return;
            placed = inv.Put(to, taken with { X = dest.X, Y = dest.Y });
        });
        if (placed is null) return true;

        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), inv.NextRevision(from), [itemId], []),
            $"0x00bf inventory {PlayerInventories.InventoryId(from)}: relic altar quick-move out item {itemId}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), inv.NextRevision(to), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: relic altar quick-move in item {placed.Id} at ({placed.X}, {placed.Y})");
        Console.WriteLine($"[sanctum] <= 0x0106 relic altar quick-move item {itemId} row {from} -> row {to} " +
            $"(selectors {sourceSelector}/{actionSelector}, expanded={fromExpanded}, into={intoAltar})");
        if (from == SanctumRelics.CurrentRunInventoryId || to == SanctumRelics.CurrentRunInventoryId)
            await RefreshDoor(player);
        return true;
    }

    /// <summary>Handles Divinia's dialogue options in the Forbidden Sanctum hub.</summary>
    public async Task<bool> OnNpcOption(NpcOption talk)
    {
        var player = talk.Player;
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return false;

        string opt = talk.Option ?? "";
        bool isEnterOrStart = opt.Contains("Exploring the Sanctum", StringComparison.OrdinalIgnoreCase)
            || opt.Contains("Offer Relic", StringComparison.OrdinalIgnoreCase)
            || opt.Contains("The Forbidden Sanctum", StringComparison.OrdinalIgnoreCase)
            || opt.Contains("Aiding an Archivist", StringComparison.OrdinalIgnoreCase);
        bool isRelicInfo = opt.Contains("Relics", StringComparison.OrdinalIgnoreCase)
            || opt.Contains("The Altar", StringComparison.OrdinalIgnoreCase);

        if (isEnterOrStart)
        {
            await WorldOf(player).NpcClose($"0x0084 close Divinia dialogue ({opt})");
            // An active run continues on the Sanctum Map; a new one starts at the Relic Altar (tome + Relics).
            if (_encounter.LoadRun(player) is { Active: true })
                await OpenSanctumMapFromHub(player);
            else
                await OpenRelicAltarWindow(player, Of(player)?.RelicAltarId ?? 0);
            return true;
        }

        if (isRelicInfo)
        {
            await WorldOf(player).NpcClose($"0x0084 close Divinia dialogue ({opt})");
            await OpenRelicAltarWindow(player, Of(player)?.RelicAltarId ?? 0);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Starts a new 3.29 Forbidden Sanctum run ONLY when the player provides a Forbidden Tome
    /// (<c>Metadata/Items/Sanctum/SanctumKey</c>) in the Relic Altar (<c>CurrentSanctumRun1</c>) or inventory.
    /// Consumes the Forbidden Tome (and any equipped Unique Relic) and syncs the inventory removal to the client.
    /// </summary>
    public async Task<SanctumRun?> TryStartNewRunFromHub(Player player)
    {
        var inv = ItemsOf(player);
        // Retail: the tome must be in the Relic Altar's tome slot, not just carried.
        var tome = FindAltarTome(player);

        // A Research tome carries its own run: continue it. A failed/completed Research tome left in the altar (e.g. after
        // a reload before its save flushed) is used up so a fresh Forbidden Tome can start a new run.
        if (tome is not null && SanctumTome.HoldsRun(tome.Item))
        {
            if (_encounter.LoadRun(player) is { Active: true } carried) return carried;
            try
            {
                Saves.Atomically(() =>
                {
                    if (SanctumTome.ReplaceInSave(player, tome, null) is not null)
                        throw new SanctumTome.AbortSave();
                });
                await SanctumTome.Notify(player, tome.Id, null);
            }
            catch (SanctumTome.AbortSave) { }
            return null;
        }

        if (tome is null)
        {
            return null;
        }

        int areaLevel = Math.Clamp((int)tome.Item.ItemLevel, 68, 83);
        var (bonuses, uniqueName, uniqueEntry) = SanctumRelics.CollectRelics(player);

        // Unique Relics with a Sanctum area level restriction (e.g. The Original Scripture = 83, The Broken Censer = 75)
        // require a Tome of at least that level; reject at the Altar before consuming the relic or tome.
        int minAreaLevel = SanctumRelics.UniqueRelicStat(uniqueName, Stat.LocalUniqueRelicSanctumLevelRestriction);
        if (minAreaLevel <= 0 && string.Equals(uniqueName, SanctumTables.OriginalScriptureName, StringComparison.OrdinalIgnoreCase))
            minAreaLevel = 83;
        if (minAreaLevel > 0 && areaLevel < minAreaLevel)
            return null;

        var run = SanctumRun.CreateNew(areaLevel, bonuses, uniqueName, Random.Shared);
        // Retail: the Forbidden Tome becomes "Sanctum Archives Research", which carries this run, and the Unique Relic in
        // the altar is used up. One save: if the tome cannot take the run, the relic stays.
        byte usedRow = 0;
        InventoryItem? placed = null;
        if (SanctumTome.Carrying(tome.Item, run) is { } research)
        {
            try
            {
                placed = Saves.Atomically(() =>
                {
                    if (uniqueEntry is not null)
                    {
                        usedRow = inv.Items(SanctumRelics.SpecialRelicInventoryId).Any(e => e.Id == uniqueEntry.Id)
                            ? SanctumRelics.SpecialRelicInventoryId : SanctumRelics.RelicAltarInventoryId;
                        if (inv.Remove(usedRow, uniqueEntry.Id) is null) throw new SanctumTome.AbortSave();
                    }
                    return SanctumTome.ReplaceInSave(player, tome, research) ?? throw new SanctumTome.AbortSave();
                });
            }
            catch (SanctumTome.AbortSave) { placed = null; }
        }
        if (placed is null)
        {
            return null;
        }
        if (uniqueEntry is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(usedRow), inv.NextRevision(usedRow), [uniqueEntry.Id], []),
                $"0x00bf consume Unique Relic '{uniqueName}' from inventory {usedRow}");
        await _encounter.AdoptTome(player, tome.Id, placed, run);

        return run;
    }

    static async Task<uint> SpawnHubObject(Player player, string typePath, int x, int y, float rotation, string? model, string label) =>
        (await SpawnHubObjectWithStates(player, typePath, x, y, rotation, model, label)).Id;

    static async Task<(uint Id, StateMachineData? States)> SpawnHubObjectWithStates(Player player, string typePath, int x, int y,
        float rotation, string? model, string label, float scale = 1f)
    {
        uint id = player.TakeObjectId();
        var info = QuestObjectTypes.Find(typePath);
        if (info is null) return (0, null);

        var types = ClientTables.TableOrNull("object_types");
        var shared = ObjectTypes.SharedStates();
        StateMachineData? sm = types is { Count: > 0 } && types.First("type", typePath) is { } row
            ? ObjectTypes.StateMachine(row, shared)
            : null;

        if (!QuestObject.CanSerialize(info.Components, sm is not null)) return (0, null);

        var obj = new QuestObject(x, y, info.Components, rotation, Model: model) { StateMachine = sm, Scale = scale };
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(typePath), obj.Blob());
        await SendWorldCreate(player, id, () => blob, $"0x02bb {label} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
        await SanctumEncounter.EnableInteraction(player, id, info.Components, label);
        return (id, sm);
    }
}

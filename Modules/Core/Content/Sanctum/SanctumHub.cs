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
/// (its <c>open</c> state); walking through the open door starts the run and opens <c>SanctumMapWindow</c>.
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
            await OpenSanctumMapFromHub(player, hub.EntranceDoorId);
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
        await Send(player, InstanceEntities.StateMachineUpdate(hub.EntranceDoorId, (byte)Math.Max(0, smIndex), states),
            open ? "0x02bc Sanctum airlock door open" : "0x02bc Sanctum airlock door closed");
        if (hub.DoorwayId != 0) await SanctumEncounter.SendObjectStateTo(player, hub.DoorwayId, "sanctum_ready", open ? 1 : 0);
    }

    /// <summary>The Forbidden Tome in the Relic Altar's tome slot (<c>CurrentSanctumRun1</c>), if any.</summary>
    static InventoryItem? FindAltarTome(Player player) => SanctumTome.InAltar(player);

    public Task OnAreaPopulated(AreaPopulated area) => EnsureHubObjects(area.Player);

    /// <summary>Spawns hub objects and silently syncs any active run (never auto-opens <c>SanctumMapWindow</c> on entry).</summary>
    public async Task OnPlayerEntered(Player player)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return;
        await EnsureHubObjects(player);
        // The Relic Locker and the Altar's first slots need SanctumIntroSeenRelicDevice (the client re-checks it).
        await SanctumRelicSlots.OnSanctumReached(player);

        var run = _encounter.LoadRun(player);
        if (run is { Active: true })
        {
            await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: false);
            await Send(player, InstanceChat.ChatLine(
                $"[Sanctum] Active Floor {Math.Min(run.CurrentFloor + 1, 4)} (Stage {Math.Max(1, run.CurrentStage + 1)}/8) | " +
                $"Resolve {run.Resolve}/{run.MaxResolve} | Inspiration {run.Inspiration} | Aureus {run.Aureus}. " +
                "Walk through the Sanctum door to open the Sanctum Map."), "Sanctum hub status");
        }
        else
        {
            await Send(player, InstanceChat.ChatLine(
                "[Sanctum] Welcome to The Forbidden Sanctum. Place a Forbidden Tome and your Relics in the Relic Altar " +
                "to open the Sanctum door, then walk through it to begin a run."), "Sanctum hub welcome");
        }
    }

    /// <summary>Handles clicking the Relic Altar, Relic Locker, or Sanctum Entrance Door in the Foyer.</summary>
    public async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return false;
        if (Of(player) is not { } hub) return false;

        if (use.TargetId == hub.RelicAltarId)
        {
            await SanctumWire.OpenRelicAltar(player, hub.RelicAltarId);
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
            await OpenSanctumMapFromHub(player, hub.EntranceDoorId);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Opens <c>SanctumMapWindow</c> from the Sanctum Entrance Door:
    /// continues an active run, or consumes a Forbidden Tome (<c>Metadata/Items/Sanctum/SanctumKey</c>) to start a new run.
    /// </summary>
    public async Task OpenSanctumMapFromHub(Player player, uint objectId = 0)
    {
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

        await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: true);
        await SanctumWire.OpenSanctumMap(player, objectId);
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
                await OpenSanctumMapFromHub(player, Of(player)?.EntranceDoorId ?? 0);
            else
                await SanctumWire.OpenRelicAltar(player, Of(player)?.RelicAltarId ?? 0);
            return true;
        }

        if (isRelicInfo)
        {
            await WorldOf(player).NpcClose($"0x0084 close Divinia dialogue ({opt})");
            await SanctumWire.OpenRelicAltar(player, Of(player)?.RelicAltarId ?? 0);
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

        // A Research tome carries its own run: continue it.
        if (tome is not null && SanctumTome.HoldsRun(tome.Item))
        {
            if (_encounter.LoadRun(player) is { Active: true } carried) return carried;
            await Send(player, InstanceChat.ChatLine("[Sanctum] This tome's Sanctum has ended."), "Sanctum tome ended");
            return null;
        }

        if (tome is null)
        {
            await Send(player, InstanceChat.ChatLine(
                "[Sanctum] A Forbidden Tome is required to open The Forbidden Sanctum. Place a Forbidden Tome in the Relic Altar."),
                "Sanctum tome required");
            return null;
        }

        int areaLevel = Math.Clamp((int)tome.Item.ItemLevel, 68, 83);
        var (bonuses, uniqueName, uniqueEntry) = SanctumRelics.CollectRelics(player);

        // The Original Scripture requires area level 83 (3.29 rule).
        if (string.Equals(uniqueName, SanctumTables.OriginalScriptureName, StringComparison.OrdinalIgnoreCase))
            areaLevel = 83;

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
            await Send(player, InstanceChat.ChatLine("[Sanctum] The Forbidden Tome could not hold a Sanctum run."), "Sanctum tome bind failed");
            return null;
        }
        if (uniqueEntry is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(usedRow), inv.NextRevision(usedRow), [uniqueEntry.Id], []),
                $"0x00bf consume Unique Relic '{uniqueName}' from inventory {usedRow}");
        await _encounter.AdoptTome(player, tome.Id, placed, run);

        string relicMsg = uniqueName is not null
            ? $" Unique Relic '{uniqueName}' consumed!" + (run.IsOriginalScriptureRun ? " (NO-HIT RUN: 1 Max Resolve, 0 Inspiration — defeat Lycia for Original Sin!)" : "")
            : "";

        await Send(player, InstanceChat.ChatLine(
            $"[Sanctum] The Forbidden Tome (Level {run.AreaLevel}) now holds this run — opened The Forbidden Sanctum! " +
            $"Resolve: {run.Resolve}/{run.MaxResolve} | Inspiration: {run.Inspiration} | Aureus: {run.Aureus}.{relicMsg}"),
            "Sanctum run started");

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

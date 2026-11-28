using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// Vault map (<c>MapWorldsVault</c> / <c>MapAtlasVault</c>) mechanism controller:
/// <list type="bullet">
/// <item>Spawns and persists per-<see cref="InstanceState"/> room puzzle switches (<c>Puzzle_Parts/Switch_Once</c>,
/// <c>Counter_Handler_Any</c>, <c>Door_Closed</c>), vault wing levers (<c>Switch_Once_Vault_1..3</c>), matching wall
/// gears (<c>TimerGears_Vault_1..3</c>), the entrance counter lever (<c>Switch_Once_Vault_Counter</c>), and the main
/// <c>Vault_Door</c> leading to the boss arena (<c>boss.arm</c>).</item>
/// <item>Pulling each <c>Switch_Once_Vault_n</c> transitions the lever, opens any wired <c>Door_Closed</c> doors, spins
/// all <c>TimerGears_Vault_n</c> gears, and—once all vault switches are active (or on counter use thereafter)—trips
/// <c>Switch_Once_Vault_Counter</c> and opens <c>Vault_Door</c>.</item>
/// <item>Spawns the six <c>Metadata/Chests/VaultTreasurePile</c> chests in <c>boss.arm</c>, kept locked/untargetable
/// until <c>TreasureGolemMapBoss</c> is defeated, then unlocks them for opening and treasure drops.</item>
/// </list>
/// </summary>
public static class MapVaultMechanism
{
    public const string MapWorldsVault = "MapWorldsVault";
    public const string MapAtlasVault = "MapAtlasVault";

    public const string Switch1 = "Metadata/Terrain/EndGame/MapVault/Objects/Switch_Once_Vault_1";
    public const string Switch2 = "Metadata/Terrain/EndGame/MapVault/Objects/Switch_Once_Vault_2";
    public const string Switch3 = "Metadata/Terrain/EndGame/MapVault/Objects/Switch_Once_Vault_3";
    public const string SwitchCounter = "Metadata/Terrain/EndGame/MapVault/Objects/Switch_Once_Vault_Counter";
    public const string Gear1 = "Metadata/Terrain/EndGame/MapVault/Objects/TimerGears_Vault_1";
    public const string Gear2 = "Metadata/Terrain/EndGame/MapVault/Objects/TimerGears_Vault_2";
    public const string Gear3 = "Metadata/Terrain/EndGame/MapVault/Objects/TimerGears_Vault_3";
    public const string VaultDoor = "Metadata/Terrain/EndGame/MapVault/Objects/Vault_Door";

    public const string PuzzleSwitch = "Metadata/Terrain/Labyrinth/Objects/Puzzle_Parts/Switch_Once";
    public const string PuzzleCounter = "Metadata/Terrain/Labyrinth/Objects/Puzzle_Parts/Counter_Handler_Any";
    public const string PuzzleDoor = "Metadata/Terrain/Labyrinth/Objects/Puzzle_Parts/Door_Closed";

    public const string VaultTreasurePile = "Metadata/Chests/VaultTreasurePile";
    const string DefaultTreasurePileModel = "Metadata/Terrain/Doodads/Cave/treasure_pile_01.ao";
    const string TreasureGolemPrefix = "Metadata/Monsters/RockGolem/TreasureGolemMapBoss";
    static readonly string BossDeadFlag = Quests.InstanceFlag("vault-boss-dead");
    const double DoorRemoveDelaySeconds = 1.5;

    enum ObjKind { PuzzleSwitch, PuzzleCounter, PuzzleDoor, VaultSwitch, VaultCounter, VaultGear, VaultDoor, TreasurePile }

    sealed record ObjDef(string Type, QuestObjectTypes.Info Info, int TransitionableIndex, bool IsDoor, bool HasBlockage);

    sealed class PlacedObj
    {
        public uint Id;
        public required int RoomIndex;
        public required ObjKind Kind;
        public required ObjDef Def;
        public required string? Model;
        public required int X;
        public required int Y;
        public required float Rotation;
        public required float? Z;
        public required float Scale;
        public int VaultIndex;
        public bool Opened;
    }

    sealed class VaultArea
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly List<PlacedObj> Objects = [];
        public readonly Dictionary<uint, PlacedObj> ById = [];
        public readonly Dictionary<int, PlacedObj> ByRoomIndex = [];
        public LabyrinthWiring? Wiring;
        public bool Planned;
        public bool BossSeen;
    }

    static readonly string[] HandledTypes =
    [
        Switch1, Switch2, Switch3, SwitchCounter,
        Gear1, Gear2, Gear3, VaultDoor,
        PuzzleSwitch, PuzzleCounter, PuzzleDoor,
        VaultTreasurePile,
    ];

    static Dictionary<string, ObjDef> Defs = new(StringComparer.Ordinal);
    static string TreasurePileModel = DefaultTreasurePileModel;

    static readonly RuleTable<InstanceState, VaultArea> Areas = new();
    static readonly RuleTable<Player, HashSet<uint>> Presented = new();

    public static bool IsVaultArea(string? areaId) => areaId is MapWorldsVault or MapAtlasVault;

    static int SwitchIndex(string type) => type switch
    {
        Switch1 => 1,
        Switch2 => 2,
        Switch3 => 3,
        _ => 0,
    };

    static int GearIndex(string type) => type switch
    {
        Gear1 => 1,
        Gear2 => 2,
        Gear3 => 3,
        _ => 0,
    };

    static bool IsVaultBoss(string? varietyId) =>
        varietyId is not null && varietyId.StartsWith(TreasureGolemPrefix, StringComparison.OrdinalIgnoreCase);

    static bool Alive(SpawnedMonster m) => !m.Dead && m.Life > 0;

    static void EnsureDefsLoaded()
    {
        if (Defs.Count > 0) return;
        LoadGameData();
    }

    public static void LoadGameData()
    {
        var map = new Dictionary<string, ObjDef>(StringComparer.Ordinal);
        foreach (string type in HandledTypes)
        {
            if (QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components))
                continue;
            int trIdx = QuestObject.TransitionableIndex(info.Components);
            if (trIdx < 0) continue;
            bool isDoor = type is VaultDoor or PuzzleDoor;
            bool hasBlockage = info.Components.Contains("TriggerableBlockage");
            map[type] = new ObjDef(type, info, trIdx, isDoor, hasBlockage);
        }
        Defs = map;

        string? pileModel = null;
        if (ClientTables.Has("Chests"))
        {
            foreach (var r in ClientTables.Table("Chests"))
            {
                if (string.Equals(r.Text("Id"), VaultTreasurePile, StringComparison.OrdinalIgnoreCase))
                {
                    pileModel = r.Texts("AOFiles").FirstOrDefault();
                    break;
                }
            }
        }
        TreasurePileModel = string.IsNullOrEmpty(pileModel) ? DefaultTreasurePileModel : pileModel;
    }

    public static Task OnAreaGenerated(Player player) => EnsureAndPresent(player);
    public static Task OnPlayerEntered(Player player) => EnsureAndPresent(player);

    public static Task Tick(Player player)
    {
        if (!IsVaultArea(player.Layout.Id) || player.Instance is null || !CurrentGameWork
            || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused)
            return Task.CompletedTask;
        return TickCore(player);
    }

    static async Task TickCore(Player player)
    {
        if (player.Instance is null || !Areas.TryGetValue(player.Instance, out var area))
        {
            await EnsureAndPresent(player);
            return;
        }
        if (player.Instance.HasState(BossDeadFlag)) return;
        await area.Gate.WaitAsync();
        try
        {
            await CheckBossDefeatedLocked(player, area);
        }
        finally { area.Gate.Release(); }
    }

    public static async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (!IsVaultArea(player.Layout.Id) || player.Instance is null || !IsVaultBoss(kill.Monster.VarietyId))
            return;
        var area = Areas.GetOrCreateValue(player.Instance);
        await area.Gate.WaitAsync();
        try
        {
            area.BossSeen = true;
            await CheckBossDefeatedLocked(player, area);
        }
        finally { area.Gate.Release(); }
    }

    public static void Leave(Player player) => Presented.Remove(player);

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            Presented.Clear();
            Areas.Clear();
        }
    }

    static IEnumerable<Player> Members(Player player) => player.Instance.PlayersExcept(player.Id)
        .Prepend(player)
        .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance).Distinct();

    static async Task EnsureAndPresent(Player player)
    {
        if (!IsVaultArea(player.Layout.Id) || player.Instance is null || player.Layout.Level is not { } level)
            return;
        EnsureDefsLoaded();
        if (Defs.Count == 0) return;

        var area = Areas.GetOrCreateValue(player.Instance);
        await area.Gate.WaitAsync();
        try
        {
            if (!area.Planned)
                Plan(player, area, level);
            await CheckBossDefeatedLocked(player, area);
            foreach (var o in area.Objects)
                await Present(player, o);
        }
        finally { area.Gate.Release(); }
    }

    static void Plan(Player player, VaultArea area, ServerLevels.Level level)
    {
        area.Planned = true;
        var roomObjects = level.RoomObjects;
        var wiring = new LabyrinthWiring([.. roomObjects.Select(o => o.Type)], level.RoomLinks);
        for (int i = 0; i < roomObjects.Count; i++)
        {
            if (wiring.Wired(i) && player.Instance.Transitioned(roomObjects[i].Type, roomObjects[i].X, roomObjects[i].Y))
                wiring.Turn(i, true);
        }
        area.Wiring = wiring;

        var seenKeys = new HashSet<(string Type, int X, int Y)>();
        void TryAdd(PlacedTileObject src, int roomIndex)
        {
            if (!Defs.TryGetValue(src.Type, out var def)) return;
            if (!seenKeys.Add((src.Type, src.X, src.Y))) return;

            ObjKind kind = src.Type switch
            {
                PuzzleSwitch => ObjKind.PuzzleSwitch,
                PuzzleCounter => ObjKind.PuzzleCounter,
                PuzzleDoor => ObjKind.PuzzleDoor,
                Switch1 or Switch2 or Switch3 => ObjKind.VaultSwitch,
                SwitchCounter => ObjKind.VaultCounter,
                Gear1 or Gear2 or Gear3 => ObjKind.VaultGear,
                VaultDoor => ObjKind.VaultDoor,
                VaultTreasurePile => ObjKind.TreasurePile,
                _ => ObjKind.PuzzleSwitch,
            };

            string? model;
            if (kind == ObjKind.TreasurePile)
                model = TreasurePileModel;
            else
            {
                float? zVal = float.IsNaN(src.Z) ? null : src.Z;
                model = zVal is not null
                    ? (string.IsNullOrEmpty(src.Model) ? null : src.Model)
                    : (def.Info.OwnModel || string.IsNullOrEmpty(src.Model) ? null : src.Model);
            }

            int vaultIdx = kind == ObjKind.VaultSwitch ? SwitchIndex(src.Type)
                : kind == ObjKind.VaultGear ? GearIndex(src.Type) : 0;

            uint id = player.Instance.World.TakeObjectId();
            var obj = new PlacedObj
            {
                Id = id,
                RoomIndex = roomIndex,
                Kind = kind,
                Def = def,
                Model = model,
                X = src.X,
                Y = src.Y,
                Rotation = src.Rotation,
                Z = float.IsNaN(src.Z) ? null : src.Z,
                Scale = src.Scale > 0 ? src.Scale : 1f,
                VaultIndex = vaultIdx,
                Opened = kind == ObjKind.TreasurePile && player.Instance.ChestOpened(src.X, src.Y),
            };
            area.Objects.Add(obj);
            area.ById[id] = obj;
            if (roomIndex >= 0) area.ByRoomIndex[roomIndex] = obj;
        }

        for (int i = 0; i < roomObjects.Count; i++)
            TryAdd(roomObjects[i], i);
        foreach (var tileObj in level.TileQuestObjects)
            TryAdd(tileObj, -1);
    }

    static bool IsObjectTransitioned(Player player, VaultArea area, PlacedObj obj)
    {
        if (obj.Kind == ObjKind.TreasurePile)
            return obj.Opened || player.Instance.ChestOpened(obj.X, obj.Y) || player.Instance.HasState(BossDeadFlag);
        bool transitioned = player.Instance.Transitioned(obj.Def.Type, obj.X, obj.Y);
        if (!transitioned && obj.RoomIndex >= 0 && area.Wiring is { } wiring && wiring.IsDisabled(obj.RoomIndex))
            return true;
        return transitioned;
    }

    static byte[] BuildBlob(Player player, VaultArea area, PlacedObj obj)
    {
        bool on = IsObjectTransitioned(player, area, obj);
        byte state = (byte)(on ? 2 : 1);
        bool opened = obj.Kind == ObjKind.TreasurePile && (obj.Opened || player.Instance.ChestOpened(obj.X, obj.Y));
        bool blocked = obj.Def.IsDoor && !on;
        return new QuestObject(obj.X, obj.Y, obj.Def.Info.Components, obj.Rotation, obj.Z, obj.Model,
            TransitionState: state, Opened: opened, Blocked: blocked)
        {
            Scale = obj.Scale,
        }.Blob();
    }

    static async Task Present(Player player, PlacedObj obj)
    {
        var shown = Presented.GetOrCreateValue(player);
        if (shown.Contains(obj.Id)) return;
        if (player.Instance is null || !Areas.TryGetValue(player.Instance, out var area)) return;

        bool on = IsObjectTransitioned(player, area, obj);
        if (obj.Kind == ObjKind.PuzzleDoor && on && LabyrinthTrials.GoesWhenOpened(obj.Def.Type, obj.Model ?? ""))
        {
            shown.Add(obj.Id);
            return;
        }

        var blob = BuildBlob(player, area, obj);
        await SendWorldCreate(player, obj.Id,
            () => InstanceEntities.CreateObject(obj.Id, InstanceEntities.ObjectTypeHash(obj.Def.Type), blob),
            $"vault object 0x{obj.Id:x} {obj.Def.Type.Split('/')[^1]} at ({obj.X}, {obj.Y}), state={(on ? 2 : 1)}",
            wake: true, awaitBirth: false);

        if (obj.Def.IsDoor)
            ApplyDoorBlocking(player, obj, opened: on);
        else if (obj.Def.Info.Static)
            BarStaticHull(player, obj);

        shown.Add(obj.Id);
    }

    static bool HasGameFiles() => File.Exists(GameServer.Data.Ggpk.GamePack.DefaultFile);

    static void BarStaticHull(Player player, PlacedObj obj)
    {
        if (!HasGameFiles()) return;
        string? model = obj.Model ?? obj.Def.Info.AnimatedModel;
        if (string.IsNullOrEmpty(model)) return;
        var cells = ServerLevels.ModelWalkCells(model, obj.X, obj.Y, obj.Rotation, obj.Scale);
        if (cells.Count == 0) return;
        player.DoorBarriers[obj.Id] = cells;
        player.UpdateBarrier();
    }

    static HashSet<(int X, int Y)> DoorBarrierCells(Player player, PlacedObj door)
    {
        if (!string.IsNullOrEmpty(door.Model) && HasGameFiles())
        {
            var hull = ServerLevels.ModelWalkCells(door.Model, door.X, door.Y, door.Rotation, door.Scale);
            if (hull.Count > 0) return hull;
        }
        if (player.Layout.Walkable is { } walk)
        {
            var (halfX, halfY) = LabyrinthTrials.DoorHull(door.Model ?? "");
            var cells = LabyrinthTrials.HullCells(door.X, door.Y, door.Rotation, halfX, halfY)
                .Where(c => walk(c.X, c.Y)).ToHashSet();
            if (cells.Count > 0) return cells;
        }
        return [];
    }

    static void ApplyDoorBlocking(Player player, PlacedObj door, bool opened)
    {
        if (opened)
        {
            player.RemoveBlocker(door.Id);
            bool removed = player.DoorBarriers.Remove(door.Id);
            removed |= player.SightDoorBarriers.Remove(door.Id);
            if (removed) player.UpdateBarrier();
            return;
        }
        var barrier = DoorBarrierCells(player, door);
        if (barrier.Count == 0)
            player.SetBlocker(door.Id, door.X, door.Y, door.Def.Info.Size);
        else
            player.RemoveBlocker(door.Id);
        if (barrier.Count > 0)
        {
            player.DoorBarriers[door.Id] = barrier;
            if (!string.IsNullOrEmpty(door.Model) && HasGameFiles() && ServerLevels.HasModelHull(door.Model))
                player.SightDoorBarriers[door.Id] = ServerLevels.ModelSightCells(door.Model, door.X, door.Y, door.Rotation, door.Scale);
            else
                player.SightDoorBarriers.Remove(door.Id);
            player.UpdateBarrier();
        }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!IsVaultArea(player.Layout.Id) || player.Instance is null
            || !Areas.TryGetValue(player.Instance, out var area))
            return false;
        PlacedObj? obj;
        await area.Gate.WaitAsync();
        try { area.ById.TryGetValue(use.TargetId, out obj); }
        finally { area.Gate.Release(); }
        if (obj is null) return false;

        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;

        int reach = obj.Kind == ObjKind.TreasurePile ? 1 : obj.Def.Info.Size;
        if (!TryBeginObjectWalk(player, requestedAt, obj.X, obj.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, obj.X, obj.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: obj.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);

        await area.Gate.WaitAsync();
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (obj.X, obj.Y), reach))
                return true;

            switch (obj.Kind)
            {
                case ObjKind.PuzzleSwitch:
                    await ActivatePuzzleSwitchLocked(player, area, obj);
                    break;
                case ObjKind.VaultSwitch:
                    await ActivateVaultSwitchLocked(player, area, obj);
                    break;
                case ObjKind.VaultCounter:
                    await ActivateVaultCounterLocked(player, area);
                    break;
                case ObjKind.PuzzleDoor or ObjKind.VaultDoor:
                    if (!player.Instance.Transitioned(obj.Def.Type, obj.X, obj.Y))
                        await Send(player, InstanceChat.ChatLine("This door is sealed by a mechanism."), null);
                    break;
                case ObjKind.TreasurePile:
                    await OpenTreasurePileLocked(player, area, obj);
                    break;
            }
        }
        finally
        {
            area.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    static async Task ActivatePuzzleSwitchLocked(Player player, VaultArea area, PlacedObj sw)
    {
        if (area.Wiring is not { } wiring || sw.RoomIndex < 0)
        {
            await TransitionObjectOnLocked(player, sw);
            return;
        }
        if (wiring.IsOn(sw.RoomIndex) || wiring.IsDisabled(sw.RoomIndex) || wiring.IsSpent(sw.RoomIndex))
            return;
        var changes = wiring.Turn(sw.RoomIndex, true);
        await ApplyWiringChangesLocked(player, area, changes);
    }

    static async Task ApplyWiringChangesLocked(Player player, VaultArea area,
        List<(int Index, LabyrinthWiring.Change Change)> changes)
    {
        if (changes.Count == 0) return;
        // Lookup room index -> PlacedObj
        foreach (var (index, change) in changes)
        {
            if (!area.ByRoomIndex.TryGetValue(index, out var target)) continue;
            if (change == LabyrinthWiring.Change.On && target.Kind == ObjKind.PuzzleDoor)
            {
                await OpenDoorLocked(player, target);
                continue;
            }
            if (change == LabyrinthWiring.Change.On || change == LabyrinthWiring.Change.Disabled)
                await TransitionObjectOnLocked(player, target);
        }
    }

    static async Task ActivateVaultSwitchLocked(Player player, VaultArea area, PlacedObj sw)
    {
        if (!await TransitionObjectOnLocked(player, sw)) return;

        if (area.Wiring is { } wiring && sw.RoomIndex >= 0 && wiring.Wired(sw.RoomIndex))
            await ApplyWiringChangesLocked(player, area, wiring.Turn(sw.RoomIndex, true));

        // Spin all TimerGears_Vault_{n} across the map.
        foreach (var gear in area.Objects)
        {
            if (gear.Kind == ObjKind.VaultGear && gear.VaultIndex == sw.VaultIndex)
                await TransitionObjectOnLocked(player, gear);
        }

        if (AllVaultSwitchesActivated(player, area))
            await UnlockVaultCounterAndDoorLocked(player, area);
    }

    static async Task ActivateVaultCounterLocked(Player player, VaultArea area)
    {
        var switches = area.Objects.Where(o => o.Kind == ObjKind.VaultSwitch).ToList();
        int active = switches.Count(s => player.Instance.Transitioned(s.Def.Type, s.X, s.Y));
        if (active < switches.Count)
        {
            await Send(player, InstanceChat.ChatLine($"Vault mechanism locked ({active}/{switches.Count} levers activated)."), null);
            return;
        }
        await UnlockVaultCounterAndDoorLocked(player, area);
    }

    static bool AllVaultSwitchesActivated(Player player, VaultArea area)
    {
        bool any = false;
        foreach (var o in area.Objects)
        {
            if (o.Kind != ObjKind.VaultSwitch) continue;
            any = true;
            if (!player.Instance.Transitioned(o.Def.Type, o.X, o.Y))
                return false;
        }
        return any;
    }

    static async Task UnlockVaultCounterAndDoorLocked(Player player, VaultArea area)
    {
        foreach (var o in area.Objects)
        {
            if (o.Kind == ObjKind.VaultCounter)
                await TransitionObjectOnLocked(player, o);
            else if (o.Kind == ObjKind.VaultDoor)
                await OpenDoorLocked(player, o);
        }
    }

    static async Task<bool> TransitionObjectOnLocked(Player player, PlacedObj obj)
    {
        if (!player.Instance.Transition(obj.Def.Type, obj.X, obj.Y))
            return false;
        await SendWorldRecord(player, obj.Id,
            InstanceEntities.TransitionableUpdate(obj.Id, (byte)obj.Def.TransitionableIndex, 2),
            $"vault {obj.Def.Type.Split('/')[^1]} 0x{obj.Id:x} at ({obj.X}, {obj.Y}) activated");
        return true;
    }

    static async Task OpenDoorLocked(Player player, PlacedObj door)
    {
        if (!player.Instance.Transition(door.Def.Type, door.X, door.Y))
            return;
        await SendWorldRecord(player, door.Id,
            InstanceEntities.TransitionableUpdate(door.Id, (byte)door.Def.TransitionableIndex, 2),
            $"vault door 0x{door.Id:x} {door.Def.Type.Split('/')[^1]} opens at ({door.X}, {door.Y})");
        if (door.Def.HasBlockage)
            await SendWorldRecord(player, door.Id, InstanceEntities.BlockageUpdate(door.Id, false), null);
        foreach (var member in Members(player))
            ApplyDoorBlocking(member, door, opened: true);
        if (door.Kind == ObjKind.PuzzleDoor && LabyrinthTrials.GoesWhenOpened(door.Def.Type, door.Model ?? ""))
            _ = RemoveOpenedDoorAfterDelay(player, door);
    }

    static async Task RemoveOpenedDoorAfterDelay(Player player, PlacedObj door)
    {
        try
        {
            await AreaDelay(player, DoorRemoveDelaySeconds);
            if (player.Closed || player.LeavingArea || player.Instance is null) return;
            await SendWorldRemoval(player, door.Id, $"0x02bd opened vault puzzle door 0x{door.Id:x} removed");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    static async Task CheckBossDefeatedLocked(Player player, VaultArea area)
    {
        if (player.Instance.HasState(BossDeadFlag)) return;
        bool bossAlive = false;
        bool sawBoss = area.BossSeen;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (!IsVaultBoss(m.Variety?.Id)) continue;
            sawBoss = true;
            if (Alive(m)) { bossAlive = true; break; }
        }
        if (!bossAlive && player.Instance.World.HeldBackMonsters is { Count: > 0 } held)
        {
            foreach (var h in held)
            {
                var v = Monsters.Find(h.Variety.ToString());
                if (!IsVaultBoss(v?.Id)) continue;
                sawBoss = true;
                if (h.Life > 0) { bossAlive = true; break; }
            }
        }
        area.BossSeen = sawBoss;
        if (bossAlive || !sawBoss) return;
        if (!player.Instance.SetState(BossDeadFlag)) return;

        foreach (var pile in area.Objects)
        {
            if (pile.Kind != ObjKind.TreasurePile || pile.Opened || player.Instance.ChestOpened(pile.X, pile.Y))
                continue;
            await SendWorldRecord(player, pile.Id,
                InstanceEntities.TransitionableUpdate(pile.Id, (byte)pile.Def.TransitionableIndex, 2),
                $"vault treasure pile 0x{pile.Id:x} unlocked at ({pile.X}, {pile.Y})");
        }
    }

    public static async Task OpenNear(Player player, (int X, int Y) at, int radius)
    {
        if (!IsVaultArea(player.Layout.Id) || player.Instance is null
            || !Areas.TryGetValue(player.Instance, out var area))
            return;
        await area.Gate.WaitAsync();
        try
        {
            await CheckBossDefeatedLocked(player, area);
            if (!player.Instance.HasState(BossDeadFlag)) return;
            foreach (var pile in area.Objects.ToArray())
            {
                if (pile.Kind != ObjKind.TreasurePile || pile.Opened || player.Instance.ChestOpened(pile.X, pile.Y))
                    continue;
                long dx = pile.X - at.X, dy = pile.Y - at.Y;
                if (dx * dx + dy * dy <= (long)radius * radius)
                    await OpenTreasurePileLocked(player, area, pile);
            }
        }
        finally { area.Gate.Release(); }
    }

    static async Task OpenTreasurePileLocked(Player player, VaultArea area, PlacedObj pile)
    {
        if (!player.Instance.HasState(BossDeadFlag))
        {
            await Send(player, InstanceChat.ChatLine("Defeat the Guardian of the Vault to unlock the treasure piles."), null);
            return;
        }
        if (!player.Instance.OpenChest(pile.X, pile.Y)) return;
        pile.Opened = true;

        uint oldId = pile.Id;
        uint openedId = player.Instance.World.TakeObjectId();
        pile.Id = openedId;
        area.ById.Remove(oldId);
        area.ById[openedId] = pile;

        await SendWorldRemoval(player, oldId, null);
        var blob = BuildBlob(player, area, pile);
        await SendWorldCreate(player, openedId,
            () => InstanceEntities.CreateObject(openedId, InstanceEntities.ObjectTypeHash(pile.Def.Type), blob),
            $"vault treasure pile 0x{openedId:x} opened at ({pile.X}, {pile.Y})",
            wake: true, awaitBirth: false);
        foreach (var member in Members(player))
        {
            var presented = Presented.GetOrCreateValue(member);
            presented.Remove(oldId);
            presented.Add(openedId);
        }

        await DropTreasurePileLoot(player, pile);
    }

    static async Task DropTreasurePileLoot(Player player, PlacedObj pile)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        int level = Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        int charLevel = player.Pools.Level;
        string areaId = player.Layout.Id;
        var mapMods = MapModsOf(player);
        int areaIir = mapMods?.Rarity ?? 0;
        double areaIiq = mapMods?.QuantityFactor ?? 1;
        int mapTier = Math.Max(0, MapRunOf(player)?.Area.Tier ?? 0);
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: areaId, leagueId: league.Id, hardMode: league.HardMode);

        var rolled = new List<ItemDrops.Drop>();
        rolled.AddRange(drops.Roll(level, MonsterRarity.Rare, rng, increasedRarity: areaIir, quantityMultiplier: areaIiq,
            rarityMultiplier: 1, mapTier: mapTier, mods: null, areaId: areaId, characterLevel: charLevel, areaLevel: level, context: context));
        rolled.AddRange(drops.Roll(level, MonsterRarity.Magic, rng, increasedRarity: areaIir, quantityMultiplier: areaIiq,
            rarityMultiplier: 1, mapTier: mapTier, mods: null, areaId: areaId, characterLevel: charLevel, areaLevel: level, context: context));
        if (level >= 58 && drops.Map(level, MonsterRarity.Rare, mapTier: mapTier, rng, chanceFactor: areaIiq) is { } mapDrop)
            rolled.Add(mapDrop);
        if (drops.Gold(level, MonsterRarity.Rare, rng, multiplier: 1.2, increasedRarity: areaIir, quantityFactor: areaIiq) is { } gold)
            rolled.Add(gold);
        if (rolled.Count == 0) return;

        foreach (var drop in ItemDrops.Stacked(rolled))
        {
            var at = player.Layout.Near((pile.X + rng.Next(-3, 4), pile.Y + rng.Next(-3, 4)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground, $"vault treasure pile drops {drop.Type.Name}", justDropped: true);
        }
    }
}

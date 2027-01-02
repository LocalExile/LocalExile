using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition Logbook subterranean side areas (<c>WA 1827..1836</c>, plus buried surface entrance unlocking for
/// <c>ExpeditionSideArea</c> EF 25, <c>ExpeditionSideAreaCave</c> EF 26, and <c>ExpeditionBossSideArea</c> EF 24).
/// <para>
/// Surface entrances (<see cref="AreaTransitionObject.LayoutDisabled"/> = true) stay buried/hidden until
/// <see cref="OnDetonationBlast"/> overlaps their <see cref="FeatureRoom.CellRect"/> (<c>expedition_obstructed</c>),
/// at which point the entrance <see cref="AreaTransitionObject"/> spawns with minimap icon and nameplate so players can
/// descend into the subarea and return via <c>teleport{back}</c>.
/// </para>
/// </summary>
public static class ExpeditionSubareas
{
    public const string FeatureSideArea = "ExpeditionSideArea";
    public const string FeatureSideAreaCave = "ExpeditionSideAreaCave";
    public const string FeatureBossSideArea = "ExpeditionBossSideArea";

    public const int WaUhtredArena = 1825;
    public const int WaOlrothArena = 1826;
    public const int WaCryptArchers = 1827;
    public const int WaSewers = 1828;
    public const int WaUndergroundSand = 1829;
    public const int WaCryptSarcophagi = 1830;
    public const int WaPirateCave = 1831;
    public const int WaForgottenGrotto = 1832;
    public const int WaFungiDungeon = 1833;
    public const int WaBaitCave = 1834;
    public const int WaSealedVault = 1835;
    public const int WaSpiderNest = 1836;

    // Exact .arm / Chests / object_types paths verified against data/game-files.zip & client.db.
    const string ChestGenericLocked = "Metadata/Chests/LeaguesExpedition/GenericMid_Locked";
    const string ChestSubareaBase = "Metadata/Chests/LeagueExpedition/ExpeditionChestSubarea";
    const string ChestSubareaEpic = "Metadata/Chests/LeaguesExpedition/SubareaSarcophagus_Locked";
    const string ChestSubareaEpicBase = "Metadata/Chests/LeagueExpedition/ExpeditionChestSubareaEpic";
    const string ChestTrappedSarcophagus = "Metadata/Chests/LeaguesExpedition/TrappedSarcophagus";
    const string ObjTrappedSarcophagus = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/CryptSarcophagi/TrappedSarcophagus";
    const string ObjSarcophagusSpawner = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/CryptSarcophagi/SarcophagusTrapSkeletonSpawner";
    const string ChestSpiderEgg = "Metadata/Chests/LeaguesExpedition/SpiderEgg";
    const string ObjEggSac = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/SpiderNest/EggSac";
    const string ObjSpiderSpawner = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/SpiderNest/SpiderNestSpawner";
    const string ChestFisherman = "Metadata/Chests/LeaguesExpedition/Fisherman";
    const string ObjFisherman = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/Bait/Fisherman";
    const string ObjCrabSpawner = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/Bait/CrabSpawner";
    const string ObjCrabEmerge = "Metadata/Monsters/CrabMonsters/CrabCoconutEmerge";
    const string ObjIronGate = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/CryptArchers/Objects/IronGate";
    const string ObjArbalestEncounter = "Metadata/Monsters/LeagueExpedition/Arbalest/ExpeditionArbalestEncounter";
    const string ObjMummySpawner = "Metadata/Terrain/Leagues/Expedition/Objects/Spawners/MummySpawnerProximity";
    const string ObjRockDoor = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/FungiDungeon/Objects/RockDoor";
    const string ObjRockDoorSwitch = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/FungiDungeon/Objects/RockDoorSwitch";
    const string ObjBossBubble = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/SealedVault/Objects/BossBubble";
    const string ObjRunePlate = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/SealedVault/Objects/RunePlate";
    const string ObjVaultDoorClosed = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/SealedVault/Objects/VaultDoorClosed";
    const string ObjVaultSwitch = "Metadata/Terrain/Leagues/Expedition/UndergroundFeatures/SealedVault/Objects/VaultSwitch";
    const string ObjMegaSkeletonBoss = "Metadata/Monsters/LeagueExpedition/SwordSkeleton/ExpeditionMegaSkeletonBoss";

    // Verified MonsterVarieties rows.
    const int MvCaveCrab = 6452;          // CrabCoconutExpedition
    const int MvArbalest = 9279;          // ExpeditionArbalestEncounter
    const int MvEdryd = 9293;             // Edryd, the Second Seer
    const int MvLlyr = 9297;              // Llyr, Loyal Familiar
    const int MvUhtredDisciple = 9305;    // Uhtred's Disciple
    const int MvSpider = 9313;            // Arachnid Familiar

    const string SaveKey = "Expedition.subareas.v1";

    public static bool IsSubterraneanFeature(string? feature) =>
        feature is FeatureSideArea or FeatureSideAreaCave or FeatureBossSideArea;

    static Dictionary<int, (ushort Hash16, string Id, string Name)> SubareaMeta = [];
    static Dictionary<string, (IReadOnlyList<string> Components, StateMachineData? States)> ObjectDefs =
        new(StringComparer.OrdinalIgnoreCase);
    static volatile bool DataLoaded;

    static readonly ConditionalWeakTable<InstanceState, InstanceSubareas> Instances = new();
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public sealed record Rect(int X0, int Y0, int X1, int Y1)
    {
        public bool Contains(int x, int y, int margin = 0) =>
            x >= X0 - margin && x < X1 + margin && y >= Y0 - margin && y < Y1 + margin;

        public (int X, int Y) Center => ((X0 + X1) / 2, (Y0 + Y1) / 2);

        public bool OverlapsCircle(int cx, int cy, int radius)
        {
            int nearX = Math.Clamp(cx, X0, Math.Max(X0, X1 - 1));
            int nearY = Math.Clamp(cy, Y0, Math.Max(Y0, Y1 - 1));
            long dx = cx - nearX, dy = cy - nearY;
            return dx * dx + dy * dy <= (long)radius * radius;
        }
    }

    public enum SubObjKind { Chest, EpicChest, TrappedSarcophagus, EggSac, Fisherman, IronGate, RockDoor, RockDoorSwitch, VaultDoor, VaultSwitch, BossBubble, RunePlate }

    public sealed class SubObject
    {
        public uint Id { get; set; }
        public SubObjKind Kind { get; set; }
        public string Type { get; set; } = "";
        public string ChestType { get; set; } = "";
        public string Model { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Unlocked { get; set; }
        public bool Opened { get; set; }
        public bool Created { get; set; }
    }

    public sealed class SubareaEntry
    {
        public int Index { get; set; }
        public string Feature { get; set; } = "";
        public int WorldAreaRow { get; set; }
        public ushort WorldAreaHash { get; set; }
        public string AreaId { get; set; } = "";
        public string AreaName { get; set; } = "";
        public Rect SurfaceRect { get; set; } = new(0, 0, 0, 0);
        public List<Rect> ObstructedRects { get; set; } = [];
        public Rect SubRect { get; set; } = new(0, 0, 0, 0);
        public uint SurfaceTransitionId { get; set; }
        public uint ReturnTransitionId { get; set; }
        public bool Unlocked { get; set; }
        public bool Populated { get; set; }
        public bool EncounterCleared { get; set; }
        public List<SubObject> Objects { get; set; } = [];
        public List<uint> Guardians { get; set; } = [];
    }

    sealed class InstanceSubareas
    {
        [JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);
        volatile bool _built;
        public bool Built { get => _built; set => _built = value; }
        public List<SubareaEntry> Rooms { get; set; } = [];
    }

    sealed class UnloadCleanup : IDisposable
    {
        public void Dispose() => Instances.Clear();
    }

    /// <summary>Loads subterranean <c>WorldAreas</c> metadata and object component definitions from <c>client.db</c>.</summary>
    public static void LoadData()
    {
        var meta = new Dictionary<int, (ushort, string, string)>();
        var wa = ClientTables.TableOrEmpty("WorldAreas").ToArray();
        for (int row = WaUhtredArena; row <= WaSpiderNest && row < wa.Length; row++)
        {
            int h = wa[row].IntOrNull("HASH16") ?? 0;
            string id = wa[row].TextOrNull("Id") ?? "";
            string name = wa[row].TextOrNull("Name") ?? id;
            if (h > 0 && id.Length > 0) meta[row] = ((ushort)h, id, name);
        }

        var shared = ObjectTypes.SharedStates();
        var defs = new Dictionary<string, (IReadOnlyList<string>, StateMachineData?)>(StringComparer.OrdinalIgnoreCase);
        string[] wanted =
        [
            ChestSubareaBase, ChestSubareaEpicBase, ObjTrappedSarcophagus, ObjEggSac, ObjFisherman,
            ObjIronGate, ObjRockDoor, ObjRockDoorSwitch, ObjBossBubble, ObjRunePlate, ObjVaultDoorClosed, ObjVaultSwitch,
        ];
        var wantedSet = new HashSet<string>(wanted, StringComparer.OrdinalIgnoreCase);
        foreach (var (type, row) in ObjectTypes.All())
        {
            if (wantedSet.Contains(type) || type.Contains("UndergroundFeatures", StringComparison.OrdinalIgnoreCase))
                defs[type] = (ObjectTypes.Components(row), ObjectTypes.StateMachine(row, shared));
        }
        foreach (var chest in ClientTables.TableOrEmpty("Chests"))
        {
            if (chest.TextOrNull("Id") is not { Length: > 0 } cid
                || !cid.StartsWith("Metadata/Chests/LeaguesExpedition/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!defs.ContainsKey(cid) && chest.TextOrNull("InheritsFrom") is { Length: > 0 } parent
                && defs.TryGetValue(parent, out var inherited))
                defs[cid] = inherited;
        }

        // Verified fallback component lists from each subterranean .ot in game-files.zip (client constructor always
        // inserts Positioned first, then top-level server blocks in file order per scripts/re/ot_components.py).
        static void AddFallback(Dictionary<string, (IReadOnlyList<string>, StateMachineData?)> map,
            string path, IReadOnlyList<string> components, StateMachineData? sm = null)
        {
            if (!map.ContainsKey(path)) map[path] = (components, sm);
        }
        AddFallback(defs, ObjIronGate, ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "Transitionable"]);
        AddFallback(defs, ObjRockDoor, ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"]);
        AddFallback(defs, ObjRockDoorSwitch, ["Positioned", "Transitionable", "BaseEvents", "Animated", "InteractionAction"]);
        AddFallback(defs, ObjBossBubble, ["Positioned", "BaseEvents", "StateMachine", "Animated", "TriggerableBlockage"],
            new StateMachineData([0], 0, ["epk"]));
        AddFallback(defs, ObjRunePlate, ["Positioned", "Transitionable", "BaseEvents", "Animated"]);
        AddFallback(defs, ObjVaultDoorClosed, ["Positioned", "InteractionAction", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"]);
        AddFallback(defs, ObjVaultSwitch, ["Positioned", "Transitionable", "BaseEvents", "Animated", "MinimapIcon", "InteractionAction"]);

        SubareaMeta = meta;
        ObjectDefs = defs;
        DataLoaded = true;
    }

    /// <summary>Registers subterranean entrance unlocking, local gate traversal, subarea encounters, and cleanup hooks.</summary>
    public static void Register(IModuleContext module)
    {
        if (!DataLoaded) LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new UnloadCleanup());
        GameEvents.AreaGenerated.Add(id, OnAreaGeneratedAsync);
        GameEvents.PlayerEntered.Add(id, OnPlayerEnteredAsync);
        GameEvents.ObjectUse.Add(id, OnObjectUseAsync);
        GameEvents.LocalGateUsed.Add(id, OnLocalGateUsedAsync);
        GameEvents.Kill.Add(id, OnKill);
        GameEvents.AreaTick.Add(id, TickFor);
    }

    static InstanceSubareas? StateOf(Player player)
    {
        if (player.Instance is not { } instance || !ExpeditionLogbookRun.IsLogbookInstance(player)) return null;
        if (Instances.TryGetValue(instance, out var existing)) return existing;
        return Instances.GetValue(instance, inst =>
        {
            if (inst.ContentState.TryGetValue(SaveKey, out string? saved))
            {
                try
                {
                    if (JsonSerializer.Deserialize<InstanceSubareas>(saved, Json) is { } restored)
                        return restored;
                }
                catch { }
            }
            return new InstanceSubareas();
        });
    }

    static void Persist(Player player, InstanceSubareas state)
    {
        if (player.Instance is null) return;
        // Snapshot Guardians serialization under per-room lock so concurrent OnKill removals cannot throw.
        var rooms = SnapshotRooms(state);
        foreach (var r in rooms) Monitor.Enter(r.Guardians);
        try { player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(state, Json); }
        finally
        {
            for (int i = rooms.Length - 1; i >= 0; i--) Monitor.Exit(rooms[i].Guardians);
        }
    }

    static SubareaEntry[] SnapshotRooms(InstanceSubareas state)
    {
        lock (state.Rooms) return [.. state.Rooms];
    }

    static int GuardianCount(SubareaEntry room)
    {
        lock (room.Guardians) return room.Guardians.Count;
    }

    static void AddGuardian(SubareaEntry room, uint id)
    {
        lock (room.Guardians) room.Guardians.Add(id);
    }

    /// <summary>Exposes the discovered subterranean rooms for this instance (also consumed by <see cref="ExpeditionBosses"/>).</summary>
    public static IReadOnlyList<SubareaEntry> RoomsOf(Player player)
    {
        if (StateOf(player) is not { } state) return [];
        EnsureBuilt(player, state);
        return state.Rooms;
    }

    /// <summary>Builds the subterranean room list from <see cref="AreaExits.FeatureRooms"/> and pairs each room with its
    /// surface (<c>LayoutDisabled</c>) and subterranean return (<c>!LayoutDisabled</c>) transitions.</summary>
    static void EnsureBuilt(Player player, InstanceSubareas state)
    {
        if (state.Built) return;
        lock (state.Rooms)
        {
            if (state.Built) return;
            EnsureBuiltLocked(player, state);
            state.Built = true;
        }
    }

    static void EnsureBuiltLocked(Player player, InstanceSubareas state)
    {
        if (!DataLoaded) LoadData();
        var level = player.Layout.Level;
        if (level is null) return;

        var featureRooms = AreaExits.FeatureRooms(level.Records);
        var (obstructedBoxes, _, _) = ExpeditionTables.CollectLayoutRegions(player.Layout);
        var transitions = player.Layout.AreaTransitions;
        var usedSurfaceIds = new HashSet<uint>();
        var usedReturnIds = new HashSet<uint>();
        int idx = 0;

        foreach (var fr in featureRooms)
        {
            if (!IsSubterraneanFeature(fr.Feature) || fr.SubArea is null || fr.SubAreaWorldArea < 0) continue;
            var (sx0, sy0, sx1, sy1) = fr.CellRect;
            var surfRect = new Rect(sx0, sy0, sx1, sy1);
            var subRec = fr.SubArea;
            var subRect = new Rect(subRec.X * 23, subRec.Y * 23, (subRec.X + subRec.W) * 23, (subRec.Y + subRec.H) * 23);

            var meta = SubareaMeta.TryGetValue(fr.SubAreaWorldArea, out var m)
                ? m
                : (Hash16: (ushort)0, Id: $"ExpeditionSubarea_{fr.SubAreaWorldArea}", Name: "Subterranean Chamber");

            uint surfaceId = 0;
            foreach (int margin in (ReadOnlySpan<int>)[0, 12])
            {
                foreach (var (tid, t) in transitions)
                {
                    if (usedSurfaceIds.Contains(tid) || !t.LayoutDisabled || t.TeleportTo is not { } dest) continue;
                    if (t.Feature != fr.Feature) continue;
                    if (surfRect.Contains(t.GridX, t.GridY, margin: margin) && subRect.Contains(dest.X, dest.Y, margin: 12))
                    {
                        surfaceId = tid;
                        usedSurfaceIds.Add(tid);
                        break;
                    }
                }
                if (surfaceId != 0) break;
            }
            if (surfaceId == 0 && meta.Hash16 != 0)
            {
                foreach (var (tid, t) in transitions)
                {
                    if (usedSurfaceIds.Contains(tid) || !t.LayoutDisabled || t.TeleportTo is not { } dest) continue;
                    if (t.Feature == fr.Feature && t.DestinationHash16 == meta.Hash16 && subRect.Contains(dest.X, dest.Y, margin: 12))
                    {
                        surfaceId = tid;
                        usedSurfaceIds.Add(tid);
                        break;
                    }
                }
            }

            uint returnId = 0;
            foreach (var (tid, t) in transitions)
            {
                if (usedReturnIds.Contains(tid) || t.LayoutDisabled || t.TeleportTo is not { } dest) continue;
                if (t.Feature != fr.Feature) continue;
                if (subRect.Contains(t.GridX, t.GridY, margin: 12) && surfRect.Contains(dest.X, dest.Y, margin: 12))
                {
                    returnId = tid;
                    usedReturnIds.Add(tid);
                    break;
                }
            }

            var roomObstructed = new List<Rect>();
            foreach (var b in obstructedBoxes)
            {
                if (b.MinX < sx1 && b.MaxX > sx0 && b.MinY < sy1 && b.MaxY > sy0)
                    roomObstructed.Add(new Rect(b.MinX, b.MinY, b.MaxX, b.MaxY));
            }

            var entry = new SubareaEntry
            {
                Index = idx++,
                Feature = fr.Feature,
                WorldAreaRow = fr.SubAreaWorldArea,
                WorldAreaHash = meta.Hash16,
                AreaId = meta.Id,
                AreaName = meta.Name,
                SurfaceRect = surfRect,
                ObstructedRects = roomObstructed,
                SubRect = subRect,
                SurfaceTransitionId = surfaceId,
                ReturnTransitionId = returnId,
            };
            CollectSubareaObjects(player, entry);
            state.Rooms.Add(entry);
        }
    }

    static void CollectSubareaObjects(Player player, SubareaEntry entry)
    {
        if (entry.WorldAreaRow is WaUhtredArena or WaOlrothArena) return; // Driven by ExpeditionBosses.
        var roomObjs = player.Layout.Level?.RoomObjects ?? [];
        var world = player.Instance.World;

        void AddObj(SubObjKind kind, string type, string chestType, string? model, int x, int y, float rot, bool unlocked)
        {
            entry.Objects.Add(new SubObject
            {
                Id = world.TakeObjectId(),
                Kind = kind,
                Type = type,
                ChestType = chestType,
                Model = model ?? "",
                X = x,
                Y = y,
                Rotation = rot,
                Unlocked = unlocked,
            });
        }

        foreach (var o in roomObjs)
        {
            if (!entry.SubRect.Contains(o.X, o.Y)) continue;
            switch (o.Type)
            {
                case ChestGenericLocked:
                    AddObj(SubObjKind.Chest, ChestGenericLocked, ChestGenericLocked, o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
                case ChestSubareaEpic:
                    AddObj(SubObjKind.EpicChest, ChestSubareaEpic, ChestSubareaEpic, o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
                case ChestTrappedSarcophagus:
                case ObjTrappedSarcophagus:
                    AddObj(SubObjKind.TrappedSarcophagus, ChestTrappedSarcophagus, ChestTrappedSarcophagus, o.Model, o.X, o.Y, o.Rotation, unlocked: true);
                    break;
                case ChestSpiderEgg:
                case ObjEggSac:
                    AddObj(SubObjKind.EggSac, ChestSpiderEgg, ChestSpiderEgg, o.Model, o.X, o.Y, o.Rotation, unlocked: true);
                    break;
                case ChestFisherman:
                case ObjFisherman:
                    AddObj(SubObjKind.Fisherman, ChestFisherman, ChestFisherman, o.Model, o.X, o.Y, o.Rotation, unlocked: true);
                    break;
                case ObjIronGate:
                    AddObj(SubObjKind.IronGate, ObjIronGate, "", o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
                case ObjRockDoor:
                    AddObj(SubObjKind.RockDoor, ObjRockDoor, "", o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
                case ObjRockDoorSwitch:
                    AddObj(SubObjKind.RockDoorSwitch, ObjRockDoorSwitch, "", o.Model, o.X, o.Y, o.Rotation, unlocked: true);
                    break;
                case ObjVaultDoorClosed:
                    AddObj(SubObjKind.VaultDoor, ObjVaultDoorClosed, "", o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
                case ObjVaultSwitch:
                    AddObj(SubObjKind.VaultSwitch, ObjVaultSwitch, "", o.Model, o.X, o.Y, o.Rotation, unlocked: true);
                    break;
                case ObjBossBubble:
                    AddObj(SubObjKind.BossBubble, ObjBossBubble, "", o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
                case ObjRunePlate:
                    AddObj(SubObjKind.RunePlate, ObjRunePlate, "", o.Model, o.X, o.Y, o.Rotation, unlocked: false);
                    break;
            }
        }

        // FungiDungeon (WA 1833) rooms have sub-bosses and no GenericMid_Locked lines in some topologies: guarantee 2 reward chests near the center.
        if (entry.WorldAreaRow == WaFungiDungeon && !entry.Objects.Any(o => o.Kind is SubObjKind.Chest or SubObjKind.EpicChest))
        {
            var c = NearbyWalkable(player, entry.SubRect.Center, 0, 12, AreaRng(player), entry.SubRect);
            var c2 = NearbyWalkable(player, (c.X + 8, c.Y), 0, 12, AreaRng(player), entry.SubRect);
            AddObj(SubObjKind.Chest, ChestGenericLocked, ChestGenericLocked, null, c.X, c.Y, 0, unlocked: false);
            AddObj(SubObjKind.EpicChest, ChestSubareaEpic, ChestSubareaEpic, null, c2.X, c2.Y, 0, unlocked: false);
        }
    }

    // ---- Area Entry & Gate Presentation --------------------------------------------------------------------------------

    static async Task OnAreaGeneratedAsync(Player player)
    {
        if (StateOf(player) is not { } state) return;
        await state.Gate.WaitAsync();
        try
        {
            EnsureBuilt(player, state);
            await PresentTransitionsAsync(player, state);
            Persist(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task OnPlayerEnteredAsync(Player player)
    {
        if (StateOf(player) is not { } state) return;
        await state.Gate.WaitAsync();
        try
        {
            EnsureBuilt(player, state);
            await PresentTransitionsAsync(player, state);
            foreach (var room in state.Rooms)
            {
                if (room.Populated) await PresentSubareaObjectsAsync(player, room);
            }
            Persist(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task PresentTransitionsAsync(Player player, InstanceSubareas state)
    {
        foreach (var room in state.Rooms)
        {
            // Subterranean return gate is always open so players inside can always return to the surface.
            if (room.ReturnTransitionId != 0)
                await EnsureTransitionCreatedAsync(player, room.ReturnTransitionId, $"subarea return ({room.AreaName})");
            // Surface entrance stays buried until uncovered by an explosive blast.
            if (room.Unlocked && room.SurfaceTransitionId != 0)
                await EnsureTransitionCreatedAsync(player, room.SurfaceTransitionId, $"subarea entrance ({room.AreaName})");
        }
    }

    static async Task EnsureTransitionCreatedAsync(Player player, uint transitionId, string label)
    {
        if (transitionId == 0) return;
        var (_, transition) = player.Layout.AreaTransitions.FirstOrDefault(t => t.Id == transitionId);
        if (transition is null) return;
        byte[] packet = InstanceEntities.CreateObject(transitionId, InstanceEntities.ObjectTypeHash(transition.Type), transition.Blob());
        await BroadcastCreateAsync(player, transitionId, packet,
            $"0x02bb Expedition {label} 0x{transitionId:x} at ({transition.GridX}, {transition.GridY})", wake: true);
    }

    // ---- Explosive Detonation Blast Hook -------------------------------------------------------------------------------

    /// <summary>Called by <c>ExpeditionEncounter</c> when an explosive blast lands at (<paramref name="x"/>, <paramref name="y"/>)
    /// with <paramref name="radius"/>. Unlocks any buried subterranean side area or boss entrance whose
    /// <see cref="FeatureRoom.CellRect"/> (<c>expedition_obstructed</c>) overlaps the blast.</summary>
    public static async Task OnDetonationBlast(Player player, int x, int y, int radius)
    {
        if (StateOf(player) is not { } state) return;
        List<SubareaEntry>? newlyUnlocked = null;
        await state.Gate.WaitAsync();
        try
        {
            EnsureBuilt(player, state);
            foreach (var room in state.Rooms)
            {
                if (room.Unlocked) continue;
                bool hit = room.ObstructedRects.Count > 0
                    ? room.ObstructedRects.Any(r => r.OverlapsCircle(x, y, radius))
                    : room.SurfaceRect.OverlapsCircle(x, y, radius);
                if (!hit) continue;
                room.Unlocked = true;
                (newlyUnlocked ??= []).Add(room);
                if (room.SurfaceTransitionId != 0)
                    await EnsureTransitionCreatedAsync(player, room.SurfaceTransitionId, $"uncovered {room.AreaName}");
            }
            if (newlyUnlocked is not null) Persist(player, state);
        }
        finally { state.Gate.Release(); }

        if (newlyUnlocked is null) return;
        var peers = ActivePeers(player);
        foreach (var room in newlyUnlocked)
        {
            Console.WriteLine($"[expedition] Uncovered subterranean entrance to {room.AreaName} ({room.AreaId}, WA {room.WorldAreaRow}) at ({x}, {y}) r={radius}");
            foreach (var peer in peers)
            {
                try
                {
                    await Send(peer, InstanceChat.ChatLine($"An entrance to {room.AreaName} has been uncovered!"),
                        $"0x0017 uncovered {room.AreaName}");
                }
                catch { }
            }
        }
    }

    // ---- Local Gate Traversal & Subarea Population ---------------------------------------------------------------------

    static async Task<bool> OnObjectUseAsync(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (StateOf(player) is not { } state) return false;
        EnsureBuilt(player, state);

        // 1. Subterranean surface entrance / return gate click.
        foreach (var room in state.Rooms)
        {
            bool isSurface = room.SurfaceTransitionId != 0 && use.TargetId == room.SurfaceTransitionId;
            bool isReturn = room.ReturnTransitionId != 0 && use.TargetId == room.ReturnTransitionId;
            if (!isSurface && !isReturn) continue;

            if (isSurface && !room.Unlocked)
                return true; // Still buried!

            var (_, transition) = player.Layout.AreaTransitions.FirstOrDefault(t => t.Id == use.TargetId);
            if (transition is null || transition.TeleportTo is not { } pair) return true;

            if (!TryBeginObjectWalk(player, requestedAt, transition.GridX, transition.GridY, AreaTransitionObjectSize, out var walk))
                return true;
            var (action, now, here, stop, arrive) = walk;
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action)) return true;
            if (!PlayerWalk.InReach(stop, (transition.GridX, transition.GridY), AreaTransitionObjectSize, player.Layout.Walkable)
                && !PlayerWalk.InWalkUpRange(stop, player.Layout.Near((transition.GridX, transition.GridY)), AreaTransitionObjectSize))
                return true;

            if (isSurface)
                await EnsureSubareaPopulatedAsync(player, state, room);

            var (tx, ty) = GateArrival(player.Layout, transition);
            using (ProjectileMutation(player))
            {
                if (!PlayerActionCurrent(player, action)) return true;
                player.Walk.Teleport(tx, ty, ProjectileWorldTime(player));
                RememberLocalGateCheckpoint(player, transition, stop, (tx, ty));
            }
            await SendTransitionFade(player, (tx, ty), $"Expedition gate 0x{use.TargetId:x}");
            if (await SendWorldRecord(player, player.Id, () => InstanceProtocol.Teleport(player.Id, tx, ty, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 Expedition {(isSurface ? "enter" : "leave")} {room.AreaName} to ({tx}, {ty})",
                still: () => PlayerActionCurrent(player, action)))
                await GameEvents.RunLocalGateUsed(player);
            return true;
        }

        // 2. Interactive subterranean objects (chests, switches, doors, TrappedSarcophagus, EggSac, Fisherman).
        SubareaEntry? hitRoom = null;
        SubObject? hitObj = null;
        foreach (var room in state.Rooms)
        {
            foreach (var obj in room.Objects)
            {
                if (obj.Id == use.TargetId) { hitRoom = room; hitObj = obj; break; }
            }
            if (hitObj is not null) break;
        }
        if (hitRoom is null || hitObj is null) return false;
        if (!hitRoom.Unlocked || !hitRoom.Populated) return true;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;

        if (!TryBeginObjectWalk(player, requestedAt, hitObj.X, hitObj.Y, 10, out var objWalk)) return true;
        var (act, t0, from, objStop, arr) = objWalk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, from.X, from.Y, hitObj.X, hitObj.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                null, still: () => PlayerActionCurrent(player, act));
        if (arr > t0) await AreaDelay(player, arr - t0);
        try
        {
            if (!PlayerActionCurrent(player, act) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (!hitRoom.SubRect.Contains(objStop.X, objStop.Y)) return true;
            if (!PlayerWalk.InReach(objStop, (hitObj.X, hitObj.Y), 10, player.Layout.Walkable)
                && !PlayerWalk.InWalkUpRange(objStop, player.Layout.Near((hitObj.X, hitObj.Y)), 10))
                return true;
            await state.Gate.WaitAsync();
            try
            {
                if (!hitRoom.Unlocked || !hitRoom.Populated) return true;
                await InteractSubObjectAsync(player, state, hitRoom, hitObj);
                Persist(player, state);
            }
            finally { state.Gate.Release(); }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, act));
        }
        return true;
    }

    static async Task OnLocalGateUsedAsync(Player player)
    {
        if (StateOf(player) is not { } state) return;
        var pos = player.Walk.Position(AreaTime(player));
        foreach (var room in state.Rooms)
        {
            if (room.SubRect.Contains(pos.X, pos.Y))
                await EnsureSubareaPopulatedAsync(player, state, room);
        }
    }

    // ---- Subarea Population for All 10 Non-Boss Subterranean Features --------------------------------------------------

    static async Task EnsureSubareaPopulatedAsync(Player player, InstanceSubareas state, SubareaEntry room)
    {
        if (room.Populated || room.WorldAreaRow is WaUhtredArena or WaOlrothArena) return;
        await state.Gate.WaitAsync();
        try
        {
            if (room.Populated) return;
            await PresentSubareaObjectsAsync(player, room);
            await PopulateSubareaMonstersAsync(player, room);
            room.Populated = true;
            // If no guardians spawned (e.g. peaceful BaitCave or unsupported variety), unlock chests so the room cannot soft-lock.
            if (GuardianCount(room) == 0 && !room.EncounterCleared)
                await UnlockRoomRewardsAsync(player, room);
            Persist(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task PresentSubareaObjectsAsync(Player player, SubareaEntry room)
    {
        byte level = ExpeditionLogbookRun.LogbookAreaLevel(player);
        var peers = ActivePeers(player);
        foreach (var obj in room.Objects)
        {
            if (obj.Kind is SubObjKind.IronGate or SubObjKind.RockDoor or SubObjKind.VaultDoor or SubObjKind.BossBubble && !obj.Opened)
            {
                foreach (var peer in peers)
                    peer.SetObjectBlocker(obj.Id, obj.X, obj.Y, 4, true, collisionRadius: null, blocks: null, phased: true);
                if (!peers.Contains(player))
                    player.SetObjectBlocker(obj.Id, obj.X, obj.Y, 4, true, collisionRadius: null, blocks: null, phased: true);
            }

            byte[]? blob = BuildSubObjectBlob(obj, level);
            if (blob is null) continue;
            byte[] packet = InstanceEntities.CreateObject(obj.Id, InstanceEntities.ObjectTypeHash(obj.Type), blob);
            await BroadcastCreateAsync(player, obj.Id, packet,
                $"0x02bb Expedition subarea {room.AreaId} {obj.Kind} 0x{obj.Id:x} at ({obj.X}, {obj.Y})", wake: false);
            obj.Created = true;
        }
    }

    static byte[]? BuildSubObjectBlob(SubObject obj, byte level)
    {
        if (!ObjectDefs.TryGetValue(obj.Type, out var def)) return null;
        var (components, baseStates) = def;
        var sm = baseStates;

        switch (obj.Kind)
        {
            case SubObjKind.Chest:
            case SubObjKind.EpicChest:
                // ExpeditionChestSubarea: hidden=1 hides minimap icon & targetable; hidden=0 shows both via on_state_hidden_0.
                if (sm is not null) sm = sm.Set("hidden", obj.Unlocked && !obj.Opened ? 0 : 1);
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: 1, blocked: false, opened: obj.Opened, hideMinimap: obj.Opened);

            case SubObjKind.TrappedSarcophagus:
                if (sm is not null) sm = sm.Set("encounter", obj.Opened ? 2 : 0);
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: 1, blocked: false, opened: obj.Opened, hideMinimap: obj.Opened);

            case SubObjKind.EggSac:
                // eggsac.ot: targetable = false until encounter == 2; Transitionable 1=idle, 2=open.
                if (sm is not null) sm = sm.Set("encounter", obj.Opened ? 0 : 2);
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: (byte)(obj.Opened ? 2 : 1), blocked: false, opened: obj.Opened, hideMinimap: obj.Opened);

            case SubObjKind.Fisherman:
                if (sm is not null) sm = sm.Set("encounter", obj.Opened ? 1 : 0);
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: 1, blocked: false, opened: obj.Opened, hideMinimap: obj.Opened);

            case SubObjKind.IronGate:
            case SubObjKind.RockDoor:
            case SubObjKind.VaultDoor:
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: (byte)(obj.Opened ? 2 : 1), blocked: !obj.Opened, opened: false, hideMinimap: true);

            case SubObjKind.RockDoorSwitch:
            case SubObjKind.VaultSwitch:
            case SubObjKind.RunePlate:
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: (byte)(obj.Opened ? 2 : 1), blocked: false, opened: false, hideMinimap: obj.Opened);

            case SubObjKind.BossBubble:
                if (sm is not null) sm = sm.Set("epk", obj.Opened ? 1 : 0);
                return BuildQuestOrChestBlob(obj, components, sm, level,
                    transitionState: 1, blocked: !obj.Opened, opened: false, hideMinimap: true);
        }
        return null;
    }

    static byte[]? BuildQuestOrChestBlob(SubObject obj, IReadOnlyList<string> components, StateMachineData? sm,
        byte level, byte transitionState, bool blocked, bool opened, bool hideMinimap)
    {
        if (QuestObject.CanSerialize(components, haveStateMachine: sm is not null))
        {
            var q = new QuestObject(obj.X, obj.Y, components, obj.Rotation,
                Model: obj.Model.Length > 0 ? obj.Model : null,
                TransitionState: transitionState, Opened: opened, Blocked: blocked)
            {
                Awake = true,
                StateMachine = sm,
                HideMinimapIcon = hideMinimap,
            };
            return q.Blob();
        }
        return ExpeditionWire.Object(obj.Type, (obj.X, obj.Y), obj.Rotation, level: level,
            interaction: (byte)(!opened ? 1 : 0), stateValues: sm?.SharedStates,
            hideMinimapIcon: hideMinimap, opened: opened);
    }

    static async Task PopulateSubareaMonstersAsync(Player player, SubareaEntry room)
    {
        byte level = ExpeditionLogbookRun.LogbookAreaLevel(player);
        var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ (room.WorldAreaRow * 7919) ^ room.Index);
        int factionIdx = Math.Clamp(ExpeditionLogbookRun.FactionOf(player), 0, ExpeditionTables.FactionIds.Length - 1);
        string factionId = ExpeditionTables.FactionIds[factionIdx];
        var roomObjs = player.Layout.Level?.RoomObjects ?? [];
        var center = NearbyWalkable(player, room.SubRect.Center, 0, 16, rng, room.SubRect);

        async Task SpawnRow(int mvRow, (int X, int Y) cell, MonsterRarity rarity, bool trackGuardian = true)
        {
            if (Monsters.Find(mvRow.ToString()) is not { Supported: true } variety) return;
            var at = room.SubRect.Contains(cell.X, cell.Y) && player.Layout.WalkableFor(cell.X, cell.Y, 0)
                ? cell : NearbyWalkable(player, cell, 0, 10, rng, room.SubRect);
            if (!room.SubRect.Contains(at.X, at.Y)) return;
            uint id = await SpawnMonster(player, variety, level, rarity, at.X, at.Y, unrisen: false, alone: false, instanceOwned: true);
            if (id != 0 && trackGuardian) AddGuardian(room, id);
        }

        async Task SpawnExpeditionPacks((int X, int Y) origin, int regularPacks, int elitePacks)
        {
            var regs = ExpeditionTables.RegularPacks;
            var elites = ExpeditionTables.ElitePacks(factionId);
            for (int p = 0; p < regularPacks && regs.Count > 0; p++)
            {
                var pack = regs[rng.Next(regs.Count)];
                int count = rng.Next(pack.MinCount, pack.MaxCount + 1);
                var anchor = NearbyWalkable(player, origin, 8, 28, rng, room.SubRect);
                await SpawnPackMembers(pack, anchor, count, MonsterRarity.Normal);
            }
            for (int p = 0; p < elitePacks && elites.Count > 0; p++)
            {
                var pack = elites[rng.Next(elites.Count)];
                int count = Math.Max(1, rng.Next(pack.MinCount, pack.MaxCount + 1));
                var anchor = NearbyWalkable(player, origin, 6, 22, rng, room.SubRect);
                await SpawnPackMembers(pack, anchor, count, MonsterRarity.Rare);
            }
        }

        async Task SpawnPackMembers(ExpeditionTables.Pack pack, (int X, int Y) anchor, int count, MonsterRarity rarity)
        {
            int total = pack.Members.Sum(m => m.Weight);
            if (total <= 0) return;
            for (int i = 0; i < count; i++)
            {
                int roll = rng.Next(total), pick = pack.Members[0].Variety;
                foreach (var (v, w) in pack.Members) if ((roll -= w) < 0) { pick = v; break; }
                var spot = NearbyWalkable(player, anchor, 2, 10, rng, room.SubRect);
                var r = rarity == MonsterRarity.Normal && rng.NextDouble() < 0.2 ? MonsterRarity.Magic : rarity;
                await SpawnRow(pick, spot, r);
            }
        }

        switch (room.WorldAreaRow)
        {
            case WaCryptArchers: // 1827 Fortified Redoubt
            {
                var spots = roomObjs.Where(o => o.Type == ObjArbalestEncounter && room.SubRect.Contains(o.X, o.Y)).ToList();
                if (spots.Count > 0)
                    foreach (var s in spots) await SpawnRow(MvArbalest, (s.X, s.Y), rng.Next(4) == 0 ? MonsterRarity.Rare : MonsterRarity.Magic);
                else
                    for (int i = 0; i < 6; i++) await SpawnRow(MvArbalest, NearbyWalkable(player, center, 8, 30, rng, room.SubRect), i == 0 ? MonsterRarity.Rare : MonsterRarity.Magic);
                await SpawnExpeditionPacks(center, regularPacks: 2, elitePacks: 1);
                break;
            }

            case WaSewers: // 1828 Noxious Gutter
                await SpawnExpeditionPacks(center, regularPacks: 3, elitePacks: 2);
                break;

            case WaUndergroundSand: // 1829 Sandy Vestige
            {
                var mummies = roomObjs.Where(o => o.Type == ObjMummySpawner && room.SubRect.Contains(o.X, o.Y)).Take(8).ToList();
                foreach (var s in mummies)
                    await SpawnExpeditionPacks((s.X, s.Y), regularPacks: 1, elitePacks: 0);
                await SpawnExpeditionPacks(center, regularPacks: 2, elitePacks: 2);
                break;
            }

            case WaCryptSarcophagi: // 1830 Heroic Tomb
                // Initial tomb guards; clicking TrappedSarcophagus spawns the skeleton ambush wave from SarcophagusTrapSkeletonSpawner!
                await SpawnExpeditionPacks(center, regularPacks: 2, elitePacks: 1);
                break;

            case WaPirateCave: // 1831 Spectral Hollow
                await SpawnExpeditionPacks(center, regularPacks: 3, elitePacks: 2);
                break;

            case WaForgottenGrotto: // 1832 Forgotten Grotto
                await SpawnExpeditionPacks(center, regularPacks: 3, elitePacks: 2);
                break;

            case WaBaitCave: // 1834 Alluring Pool (easter egg crabs + Fisherman chest)
            {
                var crabSpots = roomObjs.Where(o => o.Type is ObjCrabSpawner or ObjCrabEmerge && room.SubRect.Contains(o.X, o.Y)).ToList();
                if (crabSpots.Count > 0)
                    foreach (var s in crabSpots)
                        for (int k = 0; k < 3; k++)
                            await SpawnRow(MvCaveCrab, NearbyWalkable(player, (s.X, s.Y), 2, 10, rng, room.SubRect), k == 0 ? MonsterRarity.Magic : MonsterRarity.Normal, trackGuardian: false);
                        else
                    for (int k = 0; k < 6; k++)
                        await SpawnRow(MvCaveCrab, NearbyWalkable(player, center, 4, 18, rng, room.SubRect), MonsterRarity.Normal, trackGuardian: false);
                break;
            }

            case WaFungiDungeon: // 1833 Mushroom Thicket (Edryd MV 9293 & Llyr MV 9297 + RockDoor/RockDoorSwitch)
                await SpawnRow(MvEdryd, NearbyWalkable(player, center, 4, 14, rng, room.SubRect), MonsterRarity.Unique);
                await SpawnRow(MvLlyr, NearbyWalkable(player, center, 6, 16, rng, room.SubRect), MonsterRarity.Unique);
                await SpawnExpeditionPacks(center, regularPacks: 2, elitePacks: 1);
                break;

            case WaSealedVault: // 1835 Lost Sanctum (Uhtred's Disciple MV 9305 + BossBubble/VaultDoorClosed/RunePlate)
            {
                var discipleSpots = roomObjs.Where(o => o.Type == ObjMegaSkeletonBoss && room.SubRect.Contains(o.X, o.Y)).ToList();
                if (discipleSpots.Count > 0)
                    foreach (var s in discipleSpots)
                        await SpawnRow(MvUhtredDisciple, (s.X, s.Y), MonsterRarity.Unique);
                else
                    await SpawnRow(MvUhtredDisciple, center, MonsterRarity.Unique);
                await SpawnExpeditionPacks(center, regularPacks: 1, elitePacks: 1);
                break;
            }

            case WaSpiderNest: // 1836 Chittering Chamber (EggSac + spider spawns)
            {
                var spiderSpots = roomObjs.Where(o => o.Type == ObjSpiderSpawner && room.SubRect.Contains(o.X, o.Y)).ToList();
                foreach (var s in spiderSpots.Take(4))
                    for (int k = 0; k < 3; k++)
                        await SpawnRow(MvSpider, NearbyWalkable(player, (s.X, s.Y), 2, 10, rng, room.SubRect), k == 0 ? MonsterRarity.Magic : MonsterRarity.Normal);
                if (spiderSpots.Count == 0)
                    for (int k = 0; k < 8; k++)
                        await SpawnRow(MvSpider, NearbyWalkable(player, center, 4, 24, rng, room.SubRect), k == 0 ? MonsterRarity.Rare : MonsterRarity.Normal);
                break;
            }
        }
    }

    // ---- Subarea Object Interactions -----------------------------------------------------------------------------------

    static async Task InteractSubObjectAsync(Player player, InstanceSubareas state, SubareaEntry room, SubObject obj)
    {
        if (obj.Opened) return;
        byte level = ExpeditionLogbookRun.LogbookAreaLevel(player);

        switch (obj.Kind)
        {
            case SubObjKind.RockDoorSwitch:
            case SubObjKind.VaultSwitch:
                obj.Opened = true;
                await UpdateTransitionableAsync(player, obj, 2);
                foreach (var door in room.Objects.Where(o => o.Kind is SubObjKind.RockDoor or SubObjKind.VaultDoor && !o.Opened))
                    await OpenBarrierObjectAsync(player, door);
                if (GuardianCount(room) == 0 && !room.EncounterCleared)
                    await UnlockRoomRewardsAsync(player, room);
                break;

            case SubObjKind.IronGate:
            case SubObjKind.RockDoor:
            case SubObjKind.VaultDoor:
                if (obj.Unlocked || room.EncounterCleared || GuardianCount(room) == 0)
                    await OpenBarrierObjectAsync(player, obj);
                else
                    await Send(player, InstanceChat.ChatLine("Defeat the guardians to unlock this barrier."), null);
                break;

            case SubObjKind.TrappedSarcophagus:
            {
                obj.Opened = true;
                await UpdateStateMachineAsync(player, obj, ("encounter", 1));
                await SpawnTrappedSarcophagusAmbushAsync(player, room, (obj.X, obj.Y), level);
                await DropSubareaChestLootAsync(player, room, obj, ExpeditionTables.ChestTier.High, level);
                break;
            }

            case SubObjKind.EggSac:
            {
                obj.Opened = true;
                await UpdateTransitionableAsync(player, obj, 2);
                await UpdateStateMachineAsync(player, obj, ("encounter", 0));
                var rng = AreaRng(player);
                if (Monsters.Find(MvSpider.ToString()) is { Supported: true } spider)
                    for (int i = 0; i < 3; i++)
                    {
                        var spot = NearbyWalkable(player, (obj.X, obj.Y), 2, 10, rng, room.SubRect);
                        await SpawnMonster(player, spider, level, i == 0 ? MonsterRarity.Magic : MonsterRarity.Normal, spot.X, spot.Y, unrisen: false, alone: false, instanceOwned: true);
                    }
                await DropSubareaChestLootAsync(player, room, obj, ExpeditionTables.ChestTier.Mid, level);
                break;
            }

            case SubObjKind.Fisherman:
            {
                obj.Opened = true;
                await UpdateStateMachineAsync(player, obj, ("encounter", 1));
                await DropSubareaChestLootAsync(player, room, obj, ExpeditionTables.ChestTier.High, level, fishermanBonus: true);
                break;
            }

            case SubObjKind.Chest:
            case SubObjKind.EpicChest:
            {
                if (!obj.Unlocked) return;
                obj.Opened = true;
                // Chest has no 0x2bc update reader: recreate opened so nameplate & minimap icon clear cleanly.
                await BroadcastRemovalAsync(player, obj.Id);
                uint openedId = player.TakeObjectId();
                obj.Id = openedId;
                if (BuildSubObjectBlob(obj, level) is { } openedBlob)
                    await BroadcastCreateAsync(player, openedId,
                        InstanceEntities.CreateObject(openedId, InstanceEntities.ObjectTypeHash(obj.Type), openedBlob),
                        $"0x02bb Expedition subarea chest opened 0x{openedId:x}", wake: false);
                var tier = obj.Kind == SubObjKind.EpicChest ? ExpeditionTables.ChestTier.High : ExpeditionTables.ChestTier.Mid;
                await DropSubareaChestLootAsync(player, room, obj, tier, level);
                break;
            }
        }
    }

    static async Task SpawnTrappedSarcophagusAmbushAsync(Player player, SubareaEntry room, (int X, int Y) around, byte level)
    {
        var rng = AreaRng(player);
        var spawners = (player.Layout.Level?.RoomObjects ?? [])
            .Where(o => o.Type == ObjSarcophagusSpawner && room.SubRect.Contains(o.X, o.Y))
            .OrderBy(o => (long)(o.X - around.X) * (o.X - around.X) + (long)(o.Y - around.Y) * (o.Y - around.Y))
            .Take(4).ToList();
        var packs = ExpeditionTables.RegularPacks;
        if (packs.Count == 0) return;
        for (int i = 0; i < Math.Max(2, spawners.Count); i++)
        {
            var origin = i < spawners.Count ? (spawners[i].X, spawners[i].Y) : around;
            var pack = packs[rng.Next(packs.Count)];
            int pick = pack.Members[rng.Next(pack.Members.Count)].Variety;
            if (Monsters.Find(pick.ToString()) is not { Supported: true } variety) continue;
            for (int k = 0; k < 2; k++)
            {
                var spot = NearbyWalkable(player, origin, 2, 8, rng, room.SubRect);
                uint mid = await SpawnMonster(player, variety, level, k == 0 ? MonsterRarity.Magic : MonsterRarity.Normal, spot.X, spot.Y, unrisen: false, alone: false, instanceOwned: true);
                if (mid != 0 && !room.EncounterCleared && room.SubRect.Contains(spot.X, spot.Y)) AddGuardian(room, mid);
            }
        }
    }

    static async Task OpenBarrierObjectAsync(Player player, SubObject barrier)
    {
        if (barrier.Opened) return;
        barrier.Opened = true;
        barrier.Unlocked = true;
        var peers = ActivePeers(player);
        foreach (var peer in peers)
            peer.RemoveBlocker(barrier.Id);

        if (barrier.Kind == SubObjKind.BossBubble)
            await UpdateStateMachineAsync(player, barrier, ("epk", 1));
        else
            await UpdateTransitionableAsync(player, barrier, 2);

        if (ObjectDefs.TryGetValue(barrier.Type, out var def)
            && def.Components.Contains("TriggerableBlockage"))
            await BroadcastBlockageUnblockAsync(player, peers, barrier.Id);
    }

    static bool Framed(Player player) =>
        player.Area.Owned && player.Connection.WorldOutput.Started;

    static async Task BroadcastCreateAsync(Player runner, uint objectId, byte[] packet, string? note, bool wake)
    {
        if (Framed(runner))
        {
            if (!runner.Area.Objects.Has(objectId) && !runner.Connection.WorldOutput.Has(objectId))
                await SendWorldCreate(runner, objectId, () => packet, note, wake: wake, awaitBirth: false);
            return;
        }
        foreach (var peer in ActivePeers(runner))
        {
            if (peer.Area.Objects.Has(objectId) || peer.Connection.WorldOutput.Has(objectId)) continue;
            try { await SendWorldCreate(peer, objectId, () => packet, note, wake: wake, awaitBirth: false); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static async Task BroadcastRecordAsync(Player runner, uint objectId, byte[] packet, string? note)
    {
        if (Framed(runner))
        {
            await SendWorldRecord(runner, objectId, packet, note);
            return;
        }
        foreach (var peer in ActivePeers(runner))
        {
            try { await SendWorldRecord(peer, objectId, packet, note); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static async Task BroadcastRemovalAsync(Player runner, uint objectId)
    {
        if (Framed(runner))
        {
            await SendWorldRemoval(runner, objectId, null);
            return;
        }
        foreach (var peer in ActivePeers(runner))
        {
            try { await SendWorldRemoval(peer, objectId, null); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static async Task BroadcastBlockageUnblockAsync(Player runner, Player[] peers, uint objectId) =>
        await BroadcastRecordAsync(runner, objectId, InstanceEntities.BlockageUpdate(objectId, false), null);

    static async Task UnlockRoomRewardsAsync(Player player, SubareaEntry room)
    {
        room.EncounterCleared = true;
        foreach (var obj in room.Objects)
        {
            if (obj.Kind is SubObjKind.IronGate or SubObjKind.RockDoor or SubObjKind.VaultDoor or SubObjKind.BossBubble)
            {
                await OpenBarrierObjectAsync(player, obj);
                continue;
            }
            if (obj.Kind == SubObjKind.RunePlate && !obj.Opened)
            {
                obj.Opened = true;
                await UpdateTransitionableAsync(player, obj, 2);
                continue;
            }
            if (obj.Kind is SubObjKind.Chest or SubObjKind.EpicChest && !obj.Unlocked)
            {
                obj.Unlocked = true;
                if (obj.Created && !obj.Opened)
                    await UpdateStateMachineAsync(player, obj, ("hidden", 0));
            }
        }
    }

    static async Task UpdateTransitionableAsync(Player player, SubObject obj, byte newState)
    {
        if (!ObjectDefs.TryGetValue(obj.Type, out var def)) return;
        int idx = def.Components.ToList().IndexOf("Transitionable");
        if (idx < 0) return;
        await BroadcastRecordAsync(player, obj.Id, InstanceEntities.TransitionableUpdate(obj.Id, (byte)idx, newState), null);
    }

    static async Task UpdateStateMachineAsync(Player player, SubObject obj, params (string Name, int Value)[] changes)
    {
        if (!ObjectDefs.TryGetValue(obj.Type, out var def) || def.States is not { } sm) return;
        int idx = def.Components.ToList().IndexOf("StateMachine");
        if (idx < 0) return;
        foreach (var (name, val) in changes) sm = sm.Set(name, val);
        await BroadcastRecordAsync(player, obj.Id, InstanceEntities.StateMachineUpdate(obj.Id, (byte)idx, sm), null);
    }

    // ---- Guardian Tracking & Room Completion ---------------------------------------------------------------------------

    static void OnKill(KillContext kill)
    {
        if (StateOf(kill.Player) is not { } state || !state.Built) return;
        uint deadId = kill.Monster.ObjectId;
        foreach (var room in SnapshotRooms(state))
        {
            if (!room.Populated || room.EncounterCleared) continue;
            bool clearedNow;
            lock (room.Guardians)
            {
                if (room.Guardians.Count == 0 || !room.Guardians.Remove(deadId)) continue;
                clearedNow = room.Guardians.Count == 0;
            }
            if (clearedNow)
            {
                var capturedRoom = room;
                var instance = kill.Player.Instance;
                kill.Later(async () =>
                {
                    await state.Gate.WaitAsync();
                    try
                    {
                        if (!capturedRoom.Populated || capturedRoom.EncounterCleared || GuardianCount(capturedRoom) > 0)
                            return;
                        var runner = InGame.Keys.FirstOrDefault(c => ReferenceEquals(c.Instance, instance) && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent);
                        if (runner is null) return;
                        await UnlockRoomRewardsAsync(runner, capturedRoom);
                        Persist(runner, state);
                    }
                    finally { state.Gate.Release(); }
                });
            }
        }
    }

    static Func<Player, double, Task>? TickFor(Player player) =>
        ExpeditionLogbookRun.IsLogbookInstance(player) ? StepAsync : null;

    static async Task StepAsync(Player player, double dt)
    {
        if (StateOf(player) is not { } state || !state.Built || !IsMonsterRunner(player)) return;
        if (!await state.Gate.WaitAsync(0)) return;
        try
        {
            bool dirty = false;
            Player[]? peers = null;
            double now = 0;
            foreach (var room in SnapshotRooms(state))
            {
                if (!room.Populated) continue;
                // SealedVault variants 02..04 place RunePlate on the telepad side of VaultDoorClosed with the boss behind it.
                if (room.WorldAreaRow == WaSealedVault)
                {
                    foreach (var plate in room.Objects)
                    {
                        if (plate.Kind != SubObjKind.RunePlate || plate.Opened) continue;
                        peers ??= ActivePeers(player);
                        if (now == 0) now = AreaTime(player);
                        bool stepped = false;
                        for (int i = 0; i < peers.Length; i++)
                        {
                            var pos = peers[i].Walk.Position(now);
                            long dx = pos.X - plate.X, dy = pos.Y - plate.Y;
                            if (dx * dx + dy * dy <= 14 * 14) { stepped = true; break; }
                        }
                        if (!stepped) continue;
                        plate.Opened = true;
                        await UpdateTransitionableAsync(player, plate, 2);
                        foreach (var door in room.Objects)
                            if (door.Kind == SubObjKind.VaultDoor && !door.Opened)
                                await OpenBarrierObjectAsync(player, door);
                        dirty = true;
                    }
                }
                if (room.EncounterCleared) continue;
                bool becameEmpty = false;
                lock (room.Guardians)
                {
                    if (room.Guardians.Count > 0)
                    {
                        room.Guardians.RemoveAll(id => !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0);
                        becameEmpty = room.Guardians.Count == 0;
                    }
                }
                if (becameEmpty)
                {
                    await UnlockRoomRewardsAsync(player, room);
                    dirty = true;
                }
            }
            if (dirty) Persist(player, state);
        }
        finally { state.Gate.Release(); }
    }

    // ---- Subterranean Chest Loot (Artifacts, Rerolls, Ward Bases, Logbooks) -------------------------------------------

    /// <summary>Shared 9 Ward armour base types (<c>ward_armour</c> tag: Runic Helm/Crest/Crown, Gauntlets/Gloves,
    /// Sabatons/Greaves/Sollerets) from <see cref="ExpeditionTables.RewardsFor"/> so subterranean Expedition chests
    /// and bosses drop Ward gear without duplicating base-type caches.</summary>
    public static ItemCatalog.BaseType[] WardBasesFor(ItemCatalog catalog) =>
        ExpeditionTables.RewardsFor(catalog).WardBases;

    static async Task DropSubareaChestLootAsync(Player player, SubareaEntry room, SubObject chest,
        ExpeditionTables.ChestTier tier, int level, bool fishermanBonus = false)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        var rng = AreaRng(player);
        int factionIdx = Math.Clamp(ExpeditionLogbookRun.FactionOf(player), 0, ExpeditionTables.FactionIds.Length - 1);
        string factionId = ExpeditionTables.FactionIds[factionIdx];
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);

        var items = ExpeditionEncounter.RollChestRewards(player, factionId, tier, [], level, rng, out var artifacts);

        // Subterranean Expedition chests always grant Ward armour base chance + Fisherman/Epic bonus loot.
        var wardBases = WardBasesFor(catalog);
        if (wardBases.Length > 0 && (tier == ExpeditionTables.ChestTier.High || rng.NextDouble() < 0.45))
        {
            var eligible = wardBases.Where(t => t.DropLevel <= level).ToArray();
            if (eligible.Length == 0) eligible = wardBases;
            var baseType = eligible[rng.Next(eligible.Length)];
            var (sockets, links) = catalog.DropSockets(baseType, level, rng);
            var wardItem = ItemCatalog.Create(baseType, sockets, links, random: rng) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
            wardItem = rolls.Roll(wardItem, ItemRarity.Rare, rng) with { Identified = false };
            items.Add(wardItem);
        }

        if (fishermanBonus)
        {
            var pools = ExpeditionTables.RewardsFor(catalog);
            for (int f = 0; f < ExpeditionTables.FactionIds.Length; f++)
                if (pools.Rerolls[f] is { } reroll)
                    items.Add(ItemCatalog.Create(reroll) with { StackSize = (ushort)Math.Clamp(rng.Next(2, 5), 1, reroll.MaxStack), ItemLevel = (byte)level });
            if (ExpeditionLogbooks.Create(level, rng, fourImplicits: false) is { } book)
                items.Add(book);
        }

        await ExpeditionEncounter.AwardArtifactsToPartyAsync(player, artifacts, (chest.X, chest.Y));
        for (int i = 0; i < items.Count; i++)
        {
            double angle = i * 2.399963229728653, radius = 3 + Math.Sqrt(i) * 1.5;
            var at = player.Layout.Near(((int)Math.Round(chest.X + Math.Cos(angle) * radius),
                                         (int)Math.Round(chest.Y + Math.Sin(angle) * radius)));
            var ground = new WorldItemObject(at.X, at.Y, items[i]);
            uint gid = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, gid, ground, $"Expedition subarea {room.AreaId} chest loot", justDropped: true);
        }
    }

    static (int X, int Y) NearbyWalkable(Player player, (int X, int Y) origin, double minR, double maxR, Random rng, Rect? bounds = null)
    {
        bool Valid(int x, int y) =>
            x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH
            && (bounds is null || bounds.Contains(x, y))
            && player.Layout.WalkableFor(x, y, 0);

        for (int attempt = 0; attempt < 16; attempt++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            double r = minR + rng.NextDouble() * (maxR - minR);
            int x = (int)Math.Round(origin.X + Math.Cos(angle) * r);
            int y = (int)Math.Round(origin.Y + Math.Sin(angle) * r);
            if (Valid(x, y)) return (x, y);
        }
        var near = player.Layout.Near(origin);
        if (bounds is null || bounds.Contains(near.X, near.Y))
            return near;
        for (int r = 1; r <= 24; r += 2)
            for (int dy = -r; dy <= r; dy += r)
                for (int dx = -r; dx <= r; dx += r)
                    if (Valid(origin.X + dx, origin.Y + dy))
                        return (origin.X + dx, origin.Y + dy);
        return origin;
    }

    static Player[] ActivePeers(Player player) =>
        [.. InGame.Keys.Where(c => ReferenceEquals(c.Instance, player.Instance) && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent)];
}

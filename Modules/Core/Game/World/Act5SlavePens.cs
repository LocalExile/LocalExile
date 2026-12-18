using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static CampaignBossHelpers;
using static Game;

/// <summary>
/// Act 5 The Slave Pens (1_5_1) intro script (3.4): the arrival crater effects step 1→2 (+0.75 s) →3 (+4.7 s), the
/// spear-ladder <c>ProximitySpearLadderOnce</c> waits in state 1, steps 2 when Krow dies, 3 as a player comes within
/// 30 cells, falls for 3.3 s and steps 4 while the tower exit <c>tower_v01_01_area_transition.ao</c> appears, the
/// <c>BloodWingIntro</c> plays on approach, and the <c>SlavePensDoubleDoors</c> open when the ambush packs wake then
/// close three seconds later. Runtime state is shared per <see cref="InstanceState"/> so co-op players never duplicate
/// shared objects and a new instance starts fresh.
/// </summary>
public static partial class Game
{
    const string SlavePens = "1_5_1";
    const string SpearLadderType = "Metadata/Terrain/Act5/Area1/Objects/ProximitySpearLadderOnce";
    const string BloodWingIntroType = "Metadata/QuestObjects/Act5/BloodWingIntro";
    const string SlavePensDoorsType = "Metadata/Terrain/Theopolis/SlaveDens/Objects/SlavePensDoubleDoors";
    public const string TowerTransitionModel = "tower_v01_01_area_transition.ao";
    public const string LadderStateKey = "slave_pens_ladder_state";
    public static bool SlavePensTowerExitReady(Player player) =>
        player.Instance?.ContentState.TryGetValue(LadderStateKey, out var state) == true && state == "4";

    sealed class SlavePensDoorState(uint id, GlyphQuest.Placement placement, byte state = 1)
    {
        public uint Id { get; } = id;
        public GlyphQuest.Placement Placement { get; } = placement;
        public byte State = state;
        public bool Triggered;
        public double CloseAt;
    }

    sealed class SlavePensRuntime
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint LadderId;
        public GlyphQuest.Placement? LadderPlacement;
        public byte LadderState = 1;
        public double FallEndsAt;
        public bool LadderSpawned;
        public uint BloodWingId;
        public GlyphQuest.Placement? BloodWingPlacement;
        public bool BloodWingSpawned, BloodWingTriggered;
        public readonly List<SlavePensDoorState> Doors = [];
        public int IntroSent = 1;
        public readonly HashSet<uint> SeenViewers = [];
        public readonly Dictionary<uint, byte> LadderStateDelivered = [];
        public readonly HashSet<uint> TowerExitDelivered = [];
    }

    static readonly RuleTable<InstanceState, SlavePensRuntime> SlavePensRuntimes = new();

    static GlyphQuest.Placement? FindSlavePensObject(Player player, string type)
    {
        if (player.Layout.Level is not { } level) return null;
        foreach (var o in level.RoomObjects)
            if (o.Type == type) return new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, 0);
        foreach (var o in level.TileQuestObjects)
            if (o.Type == type) return new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, 0);
        return null;
    }

    static byte[] SlavePensObjectBlob(QuestObjectTypes.Info info, GlyphQuest.Placement at, byte state)
    {
        string? model = info.OwnModel ? null : (string.IsNullOrEmpty(at.Model) ? info.Model : at.Model);
        return new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, model, TransitionState: state).Blob();
    }

    public static async Task OnSlavePensEntered(Player player)
    {
        if (player.Layout.Id != SlavePens || player.Instance is not { } instance) return;
        var runtime = SlavePensRuntimes.GetOrCreateValue(instance);
        await runtime.Gate.WaitAsync();
        try
        {
            if (!instance.ContentState.ContainsKey("slave_pens_intro_started"))
            {
                // First entry: effects were created in state 1 by TransitionEffectInitialState; schedule steps from area time.
                instance.ContentState["slave_pens_intro_started"] = AreaTime(player).ToString("R", CultureInfo.InvariantCulture);
                instance.ContentState["slave_pens_intro_state"] = "1";
            }
            else if (instance.ContentState.TryGetValue("slave_pens_intro_state", out var s) && byte.TryParse(s, out byte state))
            {
                runtime.IntroSent = Math.Max(runtime.IntroSent, state);
            }
            bool killedBoss = ClientHasQuestFlag(player, "a5q1-KilledBoss");

            if (killedBoss && runtime.LadderState < 4)
            {
                runtime.LadderState = 4;
                runtime.FallEndsAt = 0;
                instance.ContentState[LadderStateKey] = "4";
            }

            if (!runtime.LadderSpawned && FindSlavePensObject(player, SpearLadderType) is { } ladder
                && QuestObjectTypes.Find(SpearLadderType) is { } ladderInfo && QuestObject.CanSerialize(ladderInfo.Components))
            {
                runtime.LadderPlacement = ladder;
                runtime.LadderState = killedBoss ? (byte)4 : runtime.LadderState;
                instance.ContentState[LadderStateKey] = runtime.LadderState.ToString();
                runtime.LadderId = instance.World.TakeObjectId();
                var blob = SlavePensObjectBlob(ladderInfo, ladder, runtime.LadderState);
                if (await SendWorldCreate(player, runtime.LadderId,
                    () => InstanceEntities.CreateObject(runtime.LadderId, InstanceEntities.ObjectTypeHash(SpearLadderType), blob),
                    $"0x02bb ProximitySpearLadderOnce 0x{runtime.LadderId:x} state={runtime.LadderState} at ({ladder.X}, {ladder.Y})",
                    wake: true, awaitBirth: false))
                {
                    runtime.LadderSpawned = true;
                    runtime.LadderStateDelivered[player.Id] = runtime.LadderState;
                }
            }
            else if (runtime.LadderSpawned && !runtime.SeenViewers.Contains(player.Id) && runtime.LadderPlacement is { } existingLadder
                && QuestObjectTypes.Find(SpearLadderType) is { } existingLadderInfo && QuestObject.CanSerialize(existingLadderInfo.Components))
            {
                var blob = SlavePensObjectBlob(existingLadderInfo, existingLadder, runtime.LadderState);
                bool replayed = false;
                await Private(player, async () =>
                {
                    replayed = await SendWorldCreate(player, runtime.LadderId,
                        () => InstanceEntities.CreateObject(runtime.LadderId, InstanceEntities.ObjectTypeHash(SpearLadderType), blob),
                        $"0x02bb ProximitySpearLadderOnce 0x{runtime.LadderId:x} state={runtime.LadderState} at ({existingLadder.X}, {existingLadder.Y}) (replay)",
                        wake: true, awaitBirth: false);
                });
                if (replayed) runtime.LadderStateDelivered[player.Id] = runtime.LadderState;
            }

            if (runtime.LadderState == 4)
            {
                await ReconcileSlavePensLadderAndExitLocked(instance, runtime, "Slave Pens spear ladder already fallen");
            }

            if (!runtime.BloodWingSpawned && FindSlavePensObject(player, BloodWingIntroType) is { } bw
                && QuestObjectTypes.Find(BloodWingIntroType) is { } bwInfo && QuestObject.CanSerialize(bwInfo.Components))
            {
                runtime.BloodWingPlacement = bw;
                runtime.BloodWingId = instance.World.TakeObjectId();
                var blob = SlavePensObjectBlob(bwInfo, bw, runtime.BloodWingTriggered ? (byte)2 : (byte)1);
                if (await SendWorldCreate(player, runtime.BloodWingId,
                    () => InstanceEntities.CreateObject(runtime.BloodWingId, InstanceEntities.ObjectTypeHash(BloodWingIntroType), blob),
                    $"0x02bb BloodWingIntro 0x{runtime.BloodWingId:x} state={(runtime.BloodWingTriggered ? 2 : 1)} at ({bw.X}, {bw.Y})",
                    wake: true, awaitBirth: false))
                {
                    runtime.BloodWingSpawned = true;
                }
            }
            else if (runtime.BloodWingSpawned && !runtime.SeenViewers.Contains(player.Id) && runtime.BloodWingPlacement is { } existingBw
                && QuestObjectTypes.Find(BloodWingIntroType) is { } existingBwInfo && QuestObject.CanSerialize(existingBwInfo.Components))
            {
                byte bwState = runtime.BloodWingTriggered ? (byte)2 : (byte)1;
                var blob = SlavePensObjectBlob(existingBwInfo, existingBw, bwState);
                await Private(player, () => SendWorldCreate(player, runtime.BloodWingId,
                    () => InstanceEntities.CreateObject(runtime.BloodWingId, InstanceEntities.ObjectTypeHash(BloodWingIntroType), blob),
                    $"0x02bb BloodWingIntro 0x{runtime.BloodWingId:x} state={bwState} at ({existingBw.X}, {existingBw.Y}) (replay)",
                    wake: true, awaitBirth: false));
            }

            if (runtime.Doors.Count == 0 && player.Layout.Level is { } level
                && QuestObjectTypes.Find(SlavePensDoorsType) is { } doorInfo && QuestObject.CanSerialize(doorInfo.Components))
            {
                HashSet<(int X, int Y)> seenDoors = [];
                foreach (var o in level.RoomObjects.Concat(level.TileQuestObjects).Where(o => o.Type == SlavePensDoorsType))
                {
                    if (!seenDoors.Add((o.X, o.Y))) continue;
                    var at = new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, 0);
                    uint id = instance.World.TakeObjectId();
                    var blob = SlavePensObjectBlob(doorInfo, at, 1);
                    if (await SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(SlavePensDoorsType), blob),
                        $"0x02bb SlavePensDoubleDoors 0x{id:x} state=1 at ({o.X}, {o.Y})", wake: true, awaitBirth: false))
                    {
                        runtime.Doors.Add(new SlavePensDoorState(id, at, 1));
                    }
                }
            }
            else if (runtime.Doors.Count > 0 && !runtime.SeenViewers.Contains(player.Id)
                && QuestObjectTypes.Find(SlavePensDoorsType) is { } existingDoorInfo && QuestObject.CanSerialize(existingDoorInfo.Components))
            {
                foreach (var door in runtime.Doors)
                {
                    var blob = SlavePensObjectBlob(existingDoorInfo, door.Placement, door.State);
                    await Private(player, () => SendWorldCreate(player, door.Id,
                        () => InstanceEntities.CreateObject(door.Id, InstanceEntities.ObjectTypeHash(SlavePensDoorsType), blob),
                        $"0x02bb SlavePensDoubleDoors 0x{door.Id:x} state={door.State} at ({door.Placement.X}, {door.Placement.Y}) (replay)",
                        wake: true, awaitBirth: false));
                }
            }

            if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                runtime.SeenViewers.Add(player.Id);
        }
        finally { runtime.Gate.Release(); }
    }

    public static async Task OnSlavePensTick(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Layout.Id != SlavePens
            || player.Instance is not { } instance)
            return;
        if (!SlavePensRuntimes.TryGetValue(instance, out var runtime) || !IsMonsterRunner(player)) return;
        await runtime.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            double now = AreaTime(player);
            var players = ActivePlayers(player);

            // Crater effects: 1 → 2 at +0.75 s, 2 → 3 at +4.7 s, shared per instance and scoped to the placed crater pair.
            if (runtime.IntroSent < 3
                && instance.ContentState.TryGetValue("slave_pens_intro_started", out var startedText)
                && double.TryParse(startedText, NumberStyles.Float, CultureInfo.InvariantCulture, out double startedAt))
            {
                double elapsed = now - startedAt;
                byte wanted = elapsed >= 4.7 ? (byte)3 : elapsed >= 0.75 ? (byte)2 : (byte)1;
                if (wanted > runtime.IntroSent)
                {
                    runtime.IntroSent = wanted;
                    instance.ContentState["slave_pens_intro_state"] = wanted.ToString();
                    var craterIds = SlavePensCraterEffectIds(player);
                    foreach (var (id, _) in player.Layout.Effects)
                        if (craterIds.Contains(id))
                            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 3, wanted),
                                $"0x02bc Slave Pens crater effect 0x{id:x} Transitionable → {wanted}");
                }
            }

            // Spear ladder: 1 → 2 on Krow death, 2 → 3 near (30 cells), 3 → 4 after 3.3 s with the tower exit.
            // Track pending viewer deliveries independently of shared state advancement and reconcile even if the
            // ladder object placement is missing.
            bool anyKilledBoss = players.Any(p => ClientHasQuestFlag(p, "a5q1-KilledBoss"));
            if (runtime.LadderState == 1 && anyKilledBoss)
            {
                runtime.LadderState = 2;
                instance.ContentState[LadderStateKey] = "2";
            }
            if (runtime.LadderState == 2)
            {
                var lp = runtime.LadderPlacement ?? FindSlavePensObject(player, SpearLadderType);
                if (lp is null)
                {
                    runtime.LadderState = 4;
                    runtime.FallEndsAt = 0;
                    instance.ContentState[LadderStateKey] = "4";
                }
                else if (players.Any(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), (lp.X, lp.Y)) <= 30))
                {
                    runtime.LadderState = 3;
                    runtime.FallEndsAt = now + 3.3;
                    instance.ContentState[LadderStateKey] = "3";
                }
            }
            if (runtime.LadderState == 3 && now >= runtime.FallEndsAt)
            {
                runtime.LadderState = 4;
                instance.ContentState[LadderStateKey] = "4";
            }
            if (runtime.LadderState >= 2)
                await ReconcileSlavePensLadderAndExitLocked(instance, runtime, "Slave Pens spear ladder state sync");

            // BloodWingIntro: 1 → 2 near the entrance (one shared transition for the instance).
            if (!runtime.BloodWingTriggered && runtime.BloodWingId != 0 && FindSlavePensObject(player, BloodWingIntroType) is { } bw
                && players.Any(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), (bw.X, bw.Y)) <= 40))
            {
                runtime.BloodWingTriggered = true;
                await SendWorldRecord(player, runtime.BloodWingId, InstanceEntities.TransitionableUpdate(runtime.BloodWingId, 3, 2),
                    $"0x02bc BloodWingIntro 0x{runtime.BloodWingId:x} Transitionable → 2 (approach)");
            }

            // Double doors: track each door placement independently; open (comp 2 → 5) when nearby ambush packs wake,
            // close again (→ 4) after ~3 s, and never resend unchanged gate state.
            if (runtime.Doors.Count > 0)
            {
                foreach (var door in runtime.Doors)
                {
                    if (!door.Triggered && door.CloseAt == 0)
                    {
                        bool ambushAwake = player.Area.Monsters.Values.Any(m => m.Hostile && !m.Dead && m.Life > 0 && !m.Asleep
                            && Distance(m.Walk.Position(now), (door.Placement.X, door.Placement.Y)) <= 45);
                        if (ambushAwake)
                        {
                            door.Triggered = true;
                            door.CloseAt = now + 3.0;
                            if (door.State != 5)
                            {
                                door.State = 5;
                                await SendWorldRecord(player, door.Id, InstanceEntities.TransitionableUpdate(door.Id, 2, 5),
                                    $"0x02bc SlavePensDoubleDoors 0x{door.Id:x} Transitionable → 5 (ambush packs awake)");
                            }
                        }
                    }
                    else if (door.CloseAt > 0 && now >= door.CloseAt)
                    {
                        door.CloseAt = -1;
                        if (door.State != 4)
                        {
                            door.State = 4;
                            await SendWorldRecord(player, door.Id, InstanceEntities.TransitionableUpdate(door.Id, 2, 4),
                                $"0x02bc SlavePensDoubleDoors 0x{door.Id:x} Transitionable → 4 (closing)");
                        }
                    }
                }
            }
        }
        finally { runtime.Gate.Release(); }
    }

    static async Task ReconcileSlavePensLadderAndExitLocked(InstanceState instance, SlavePensRuntime runtime, string why)
    {
        byte targetState = runtime.LadderState;
        foreach (var member in instance.PlayersSnapshot)
        {
            if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent) continue;
            try
            {
                if (runtime.LadderSpawned && runtime.LadderId != 0
                    && (!runtime.LadderStateDelivered.TryGetValue(member.Id, out byte delivered) || delivered < targetState))
                {
                    bool sent = false;
                    await Private(member, async () =>
                    {
                        sent = await SendWorldRecord(member, runtime.LadderId,
                            () => InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, targetState),
                            $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → {targetState} ({why})");
                    });
                    if (sent) runtime.LadderStateDelivered[member.Id] = targetState;
                }
                if (targetState == 4 && SlavePensTowerExitReady(member) && ClientHasQuestFlag(member, "a5q1-KilledBoss")
                    && !runtime.TowerExitDelivered.Contains(member.Id))
                {
                    await UpdateShownTransitions(member, why);
                    if (await EnsureSlavePensTowerExitDelivered(member))
                        runtime.TowerExitDelivered.Add(member.Id);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                if (GameServer.Core.Diagnostics.ServerTrace.Packets)
                    Console.WriteLine($"[gateway] Slave Pens delivery for {member.Connection.Remote}: {ex.Message}");
            }
        }
    }

    static async Task<bool> EnsureSlavePensTowerExitDelivered(Player player)
    {
        if (!SlavePensTowerExitReady(player) || !ClientHasQuestFlag(player, "a5q1-KilledBoss")) return false;
        var existing = player.Layout.AreaTransitions.FirstOrDefault(e => e.Transition.Model?.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase) == true);
        if (existing.Transition is not null)
        {
            lock (player.Connection.ShownTransitions)
                return player.Connection.ShownTransitions.Contains(existing.Id);
        }
        return await SpawnSlavePensTowerExit(player);
    }

    static async Task<bool> SpawnSlavePensTowerExit(Player player)
    {
        if (!SlavePensTowerExitReady(player) || !ClientHasQuestFlag(player, "a5q1-KilledBoss")) return false;
        var existing = player.Layout.AreaTransitions.FirstOrDefault(e => e.Transition.Model?.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase) == true);
        if (existing.Transition is not null) return true;
        if (player.Layout.Level is not { } level
            || AreaTransitionCatalog.HashOf("1_5_town") is not ushort destination) return false;
        PlacedTileObject? record = null;
        foreach (var o in level.Objects.Concat(level.TileQuestObjects))
            if (o.Model.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase)) { record = o; break; }
        if (record is null) return false;
        var type = string.IsNullOrEmpty(record.Type) ? "Metadata/MiscellaneousObjects/AreaTransition" : record.Type;
        var components = AreaTransitionCatalog.ComponentsOf(type);
        var gate = new AreaTransitionObject(record.X, record.Y, destination, record.Model, Rotation: record.Rotation,
            Height: float.IsNaN(record.Z) ? null : record.Z, Type: type)
        {
            Components = components,
            SourceType = "Metadata/MiscellaneousObjects/AreaTransition",
        };
        uint id = player.TakeObjectId();
        bool created = false;
        await Private(player, async () =>
        {
            created = await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(gate.Type), global::VaalSideAreas.TransitionBlob(player, gate)),
                $"0x02bb Slave Pens tower exit 0x{id:x} at ({record.X}, {record.Y}) → 1_5_town (spear ladder fell)",
                wake: true, awaitBirth: false);
        });
        if (!created) return false;
        player.AddAreaTransition(id, gate);
        lock (player.Connection.ShownTransitions) player.Connection.ShownTransitions.Add(id);
        return true;
    }
}

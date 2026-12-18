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

    sealed class SlavePensRuntime
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint LadderId;
        public byte LadderState = 1;
        public double FallEndsAt;
        public bool LadderSpawned;
        public uint BloodWingId;
        public bool BloodWingSpawned, BloodWingTriggered;
        public readonly List<(uint Id, byte State)> Doors = [];
        public readonly List<GlyphQuest.Placement> DoorPlacements = [];
        public double DoorsCloseAt;
        public bool DoorAmbushTriggered;
        public int IntroSent = 1;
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

            if (!runtime.LadderSpawned && FindSlavePensObject(player, SpearLadderType) is { } ladder
                && QuestObjectTypes.Find(SpearLadderType) is { } ladderInfo && QuestObject.CanSerialize(ladderInfo.Components))
            {
                runtime.LadderSpawned = true;
                runtime.LadderState = killedBoss ? (byte)4 : (byte)1;
                instance.ContentState[LadderStateKey] = runtime.LadderState.ToString();
                runtime.LadderId = instance.World.TakeObjectId();
                var blob = SlavePensObjectBlob(ladderInfo, ladder, runtime.LadderState);
                await SendWorldCreate(player, runtime.LadderId,
                    () => InstanceEntities.CreateObject(runtime.LadderId, InstanceEntities.ObjectTypeHash(SpearLadderType), blob),
                    $"0x02bb ProximitySpearLadderOnce 0x{runtime.LadderId:x} state={runtime.LadderState} at ({ladder.X}, {ladder.Y})",
                    wake: true, awaitBirth: false);
            }
            if (runtime.LadderSpawned && runtime.LadderState == 4 && killedBoss)
                await UpdateShownTransitions(player, "Slave Pens spear ladder already fallen");
            if (!runtime.BloodWingSpawned && FindSlavePensObject(player, BloodWingIntroType) is { } bw
                && QuestObjectTypes.Find(BloodWingIntroType) is { } bwInfo && QuestObject.CanSerialize(bwInfo.Components))
            {
                runtime.BloodWingSpawned = true;
                runtime.BloodWingId = instance.World.TakeObjectId();
                var blob = SlavePensObjectBlob(bwInfo, bw, 1);
                await SendWorldCreate(player, runtime.BloodWingId,
                    () => InstanceEntities.CreateObject(runtime.BloodWingId, InstanceEntities.ObjectTypeHash(BloodWingIntroType), blob),
                    $"0x02bb BloodWingIntro 0x{runtime.BloodWingId:x} state=1 at ({bw.X}, {bw.Y})",
                    wake: true, awaitBirth: false);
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
                    runtime.Doors.Add((id, 1));
                    runtime.DoorPlacements.Add(at);
                    await SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(SlavePensDoorsType), blob),
                        $"0x02bb SlavePensDoubleDoors 0x{id:x} state=1 at ({o.X}, {o.Y})", wake: true, awaitBirth: false);
                }
            }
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
            if (runtime.LadderId != 0)
            {
                if (runtime.LadderState == 1 && ClientHasQuestFlag(player, "a5q1-KilledBoss"))
                {
                    runtime.LadderState = 2;
                    instance.ContentState[LadderStateKey] = "2";
                    await SendWorldRecord(player, runtime.LadderId, InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, 2),
                        $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → 2 (a5q1-KilledBoss)");
                }
                if (runtime.LadderState == 2 && FindSlavePensObject(player, SpearLadderType) is { } lp
                    && players.Any(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), (lp.X, lp.Y)) <= 30))
                {
                    runtime.LadderState = 3;
                    runtime.FallEndsAt = now + 3.3;
                    instance.ContentState[LadderStateKey] = "3";
                    await SendWorldRecord(player, runtime.LadderId, InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, 3),
                        $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → 3 (player within 30 cells; fall 3.3 s)");
                }
                if (runtime.LadderState == 3 && now >= runtime.FallEndsAt)
                {
                    runtime.LadderState = 4;
                    instance.ContentState[LadderStateKey] = "4";
                    await SendWorldRecord(player, runtime.LadderId, InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, 4),
                        $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → 4 (fall finished)");
                    foreach (var member in instance.PlayersSnapshot)
                        if (!member.Closed && !member.LeavingArea && member.Connection.PlayerSent)
                        {
                            await UpdateShownTransitions(member, "Slave Pens spear ladder fell");
                            await SpawnSlavePensTowerExit(member);
                        }
                }
            }

            // BloodWingIntro: 1 → 2 near the entrance (one shared transition for the instance).
            if (!runtime.BloodWingTriggered && runtime.BloodWingId != 0 && FindSlavePensObject(player, BloodWingIntroType) is { } bw
                && players.Any(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), (bw.X, bw.Y)) <= 40))
            {
                runtime.BloodWingTriggered = true;
                await SendWorldRecord(player, runtime.BloodWingId, InstanceEntities.TransitionableUpdate(runtime.BloodWingId, 3, 2),
                    $"0x02bc BloodWingIntro 0x{runtime.BloodWingId:x} Transitionable → 2 (approach)");
            }

            // Double doors: open (comp 2 → 5) when the ambush packs wake near them, close again (→ 4) after ~3 s.
            if (runtime.Doors.Count > 0)
            {
                if (runtime.DoorsCloseAt == 0 && !runtime.DoorAmbushTriggered && runtime.DoorPlacements.Count > 0)
                {
                    bool ambushAwake = player.Area.Monsters.Values.Any(m => m.Hostile && !m.Dead && m.Life > 0 && !m.Asleep
                        && runtime.DoorPlacements.Any(dp => Distance(m.Walk.Position(now), (dp.X, dp.Y)) <= 45));
                    if (ambushAwake)
                    {
                        runtime.DoorAmbushTriggered = true;
                        runtime.DoorsCloseAt = now + 3.0;
                        for (int i = 0; i < runtime.Doors.Count; i++)
                        {
                            var (id, _) = runtime.Doors[i];
                            runtime.Doors[i] = (id, 5);
                            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 2, 5),
                                $"0x02bc SlavePensDoubleDoors 0x{id:x} Transitionable → 5 (ambush packs awake)");
                        }
                    }
                }
                else if (runtime.DoorsCloseAt > 0 && now >= runtime.DoorsCloseAt)
                {
                    runtime.DoorsCloseAt = -1;
                    for (int i = 0; i < runtime.Doors.Count; i++)
                    {
                        var (id, _) = runtime.Doors[i];
                        runtime.Doors[i] = (id, 4);
                        await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 2, 4),
                            $"0x02bc SlavePensDoubleDoors 0x{id:x} Transitionable → 4 (closing)");
                    }
                }
            }
        }
        finally { runtime.Gate.Release(); }
    }

    static async Task SpawnSlavePensTowerExit(Player player)
    {
        if (!SlavePensTowerExitReady(player) || !ClientHasQuestFlag(player, "a5q1-KilledBoss")) return;
        var existing = player.Layout.AreaTransitions.FirstOrDefault(e => e.Transition.Model?.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase) == true);
        if (existing.Transition is not null) return;
        if (player.Layout.Level is not { } level
            || AreaTransitionCatalog.HashOf("1_5_town") is not ushort destination) return;
        PlacedTileObject? record = null;
        foreach (var o in level.Objects.Concat(level.TileQuestObjects))
            if (o.Model.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase)) { record = o; break; }
        if (record is null) return;
        var type = string.IsNullOrEmpty(record.Type) ? "Metadata/MiscellaneousObjects/AreaTransition" : record.Type;
        var components = AreaTransitionCatalog.ComponentsOf(type);
        var gate = new AreaTransitionObject(record.X, record.Y, destination, record.Model, Rotation: record.Rotation,
            Height: float.IsNaN(record.Z) ? null : record.Z, Type: type)
        {
            Components = components,
            SourceType = "Metadata/MiscellaneousObjects/AreaTransition",
        };
        uint id = player.TakeObjectId();
        player.AddAreaTransition(id, gate);
        lock (player.Connection.ShownTransitions) player.Connection.ShownTransitions.Add(id);
        await Private(player, () => SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(gate.Type), global::VaalSideAreas.TransitionBlob(player, gate)),
            $"0x02bb Slave Pens tower exit 0x{id:x} at ({record.X}, {record.Y}) → 1_5_town (spear ladder fell)",
            wake: true, awaitBirth: false));
    }
}

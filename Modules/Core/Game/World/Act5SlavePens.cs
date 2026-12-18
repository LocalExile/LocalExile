using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// Act 5 The Slave Pens (1_5_1) intro script (3.4): the arrival crater effects step 1→2 (+0.75 s) →3 (+4.7 s), the
/// spear-ladder <c>ProximitySpearLadderOnce</c> waits in state 1, steps 2 when Krow dies, 3 as the player comes within
/// 30 cells, falls for 3.3 s and steps 4 while the tower exit <c>tower_v01_01_area_transition.ao</c> appears, the
/// <c>BloodWingIntro</c> plays on approach, and the <c>SlavePensDoubleDoors</c> open then close three seconds later.
/// </summary>
public static partial class Game
{
    const string SlavePens = "1_5_1";
    const string SpearLadderType = "Metadata/Terrain/Act5/Area1/Objects/ProximitySpearLadderOnce";
    const string BloodWingIntroType = "Metadata/QuestObjects/Act5/BloodWingIntro";
    const string SlavePensDoorsType = "Metadata/Terrain/Theopolis/SlaveDens/Objects/SlavePensDoubleDoors";
    const string TowerTransitionModel = "tower_v01_01_area_transition.ao";

    sealed class SlavePensRuntime
    {
        public uint LadderId;
        public byte LadderState = 1;
        public double FallEndsAt;
        public bool LadderSpawned;
        public uint BloodWingId;
        public bool BloodWingTriggered;
        public readonly List<(uint Id, byte State)> Doors = [];
        public double DoorsCloseAt;
        public int IntroSent = 1;
    }

    static readonly RuleTable<Player, SlavePensRuntime> SlavePensRuntimes = new();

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
        if (player.Layout.Id != SlavePens || player.Instance is null) return;
        var runtime = SlavePensRuntimes.GetOrCreateValue(player);
        if (!player.Instance.ContentState.ContainsKey("slave_pens_intro_started_ms"))
        {
            // First entry: effects were created in state 1 by TransitionEffectInitialState; schedule steps from now.
            player.Instance.ContentState["slave_pens_intro_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            player.Instance.ContentState["slave_pens_intro_state"] = "1";
        }
        else if (player.Instance.ContentState.TryGetValue("slave_pens_intro_state", out var s) && byte.TryParse(s, out byte state))
        {
            runtime.IntroSent = state;
        }
        bool killedBoss = ClientHasQuestFlag(player, "a5q1-KilledBoss");

        if (!runtime.LadderSpawned && FindSlavePensObject(player, SpearLadderType) is { } ladder
            && QuestObjectTypes.Find(SpearLadderType) is { } ladderInfo && QuestObject.CanSerialize(ladderInfo.Components))
        {
            runtime.LadderSpawned = true;
            runtime.LadderState = killedBoss ? (byte)4 : (byte)1;
            runtime.LadderId = player.TakeObjectId();
            var blob = SlavePensObjectBlob(ladderInfo, ladder, runtime.LadderState);
            await Private(player, () => SendWorldCreate(player, runtime.LadderId,
                () => InstanceEntities.CreateObject(runtime.LadderId, InstanceEntities.ObjectTypeHash(SpearLadderType), blob),
                $"0x02bb ProximitySpearLadderOnce 0x{runtime.LadderId:x} state={runtime.LadderState} at ({ladder.X}, {ladder.Y})",
                wake: true, awaitBirth: false));
            if (killedBoss) await SpawnSlavePensTowerExit(player);
        }
        if (!runtime.BloodWingTriggered && FindSlavePensObject(player, BloodWingIntroType) is { } bw
            && QuestObjectTypes.Find(BloodWingIntroType) is { } bwInfo && QuestObject.CanSerialize(bwInfo.Components))
        {
            runtime.BloodWingId = player.TakeObjectId();
            var blob = SlavePensObjectBlob(bwInfo, bw, 1);
            await Private(player, () => SendWorldCreate(player, runtime.BloodWingId,
                () => InstanceEntities.CreateObject(runtime.BloodWingId, InstanceEntities.ObjectTypeHash(BloodWingIntroType), blob),
                $"0x02bb BloodWingIntro 0x{runtime.BloodWingId:x} state=1 at ({bw.X}, {bw.Y})",
                wake: true, awaitBirth: false));
        }
        if (runtime.Doors.Count == 0 && player.Layout.Level is { } level
            && QuestObjectTypes.Find(SlavePensDoorsType) is { } doorInfo && QuestObject.CanSerialize(doorInfo.Components))
        {
            foreach (var o in level.RoomObjects.Concat(level.TileQuestObjects).Where(o => o.Type == SlavePensDoorsType))
            {
                if (runtime.Doors.Any(d => d.Id != 0 && level.RoomObjects.Any(r => r.X == o.X && r.Y == o.Y))) continue;
                var at = new GlyphQuest.Placement(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, 0);
                uint id = player.TakeObjectId();
                var blob = SlavePensObjectBlob(doorInfo, at, 1);
                runtime.Doors.Add((id, 1));
                await Private(player, () => SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(SlavePensDoorsType), blob),
                    $"0x02bb SlavePensDoubleDoors 0x{id:x} state=1 at ({o.X}, {o.Y})", wake: true, awaitBirth: false));
            }
        }
    }

    public static async Task OnSlavePensTick(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Layout.Id != SlavePens)
            return;
        if (!SlavePensRuntimes.TryGetValue(player, out var runtime)) return;
        double now = AreaTime(player);
        var at = player.Walk.Position(now);

        // Crater effects: 1 → 2 at +0.75 s, 2 → 3 at +4.7 s, shared per instance.
        if (player.Instance is { } instance && runtime.IntroSent < 3
            && instance.ContentState.TryGetValue("slave_pens_intro_started_ms", out var startedText)
            && long.TryParse(startedText, out long startedMs))
        {
            double elapsed = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - startedMs) / 1000d;
            byte wanted = elapsed >= 4.7 ? (byte)3 : elapsed >= 0.75 ? (byte)2 : (byte)1;
            if (wanted > runtime.IntroSent)
            {
                runtime.IntroSent = wanted;
                instance.ContentState["slave_pens_intro_state"] = wanted.ToString();
                foreach (var (id, effect) in player.Layout.Effects)
                    if (effect.Type is "Metadata/MiscellaneousObjects/AreaTransitionEffects/GlowyFX"
                        or "Metadata/MiscellaneousObjects/AreaTransitionEffects/SlavePensIntroGround")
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
                await SendWorldRecord(player, runtime.LadderId, InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, 2),
                    $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → 2 (a5q1-KilledBoss)");
            }
            if (runtime.LadderState == 2 && FindSlavePensObject(player, SpearLadderType) is { } lp
                && Dist(at, (lp.X, lp.Y)) <= 30)
            {
                runtime.LadderState = 3;
                runtime.FallEndsAt = now + 3.3;
                await SendWorldRecord(player, runtime.LadderId, InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, 3),
                    $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → 3 (player within 30 cells; fall 3.3 s)");
            }
            if (runtime.LadderState == 3 && now >= runtime.FallEndsAt)
            {
                runtime.LadderState = 4;
                await SendWorldRecord(player, runtime.LadderId, InstanceEntities.TransitionableUpdate(runtime.LadderId, 3, 4),
                    $"0x02bc ProximitySpearLadderOnce 0x{runtime.LadderId:x} Transitionable → 4 (fall finished)");
                await SpawnSlavePensTowerExit(player);
            }
        }

        // BloodWingIntro: 1 → 2 near the entrance.
        if (!runtime.BloodWingTriggered && runtime.BloodWingId != 0 && FindSlavePensObject(player, BloodWingIntroType) is { } bw
            && Dist(at, (bw.X, bw.Y)) <= 40)
        {
            runtime.BloodWingTriggered = true;
            await SendWorldRecord(player, runtime.BloodWingId, InstanceEntities.TransitionableUpdate(runtime.BloodWingId, 3, 2),
                $"0x02bc BloodWingIntro 0x{runtime.BloodWingId:x} Transitionable → 2 (approach)");
        }

        // Double doors: open (comp 2 → 5) as the player reaches them, close again (→ 4) after ~3 s.
        if (runtime.Doors.Count > 0)
        {
            if (runtime.DoorsCloseAt == 0 && FindSlavePensObject(player, SlavePensDoorsType) is { } dp && Dist(at, (dp.X, dp.Y)) <= 35)
            {
                runtime.DoorsCloseAt = now + 3.0;
                for (int i = 0; i < runtime.Doors.Count; i++)
                {
                    var (id, _) = runtime.Doors[i];
                    runtime.Doors[i] = (id, 5);
                    await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 2, 5),
                        $"0x02bc SlavePensDoubleDoors 0x{id:x} Transitionable → 5 (ambush)");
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

    static async Task SpawnSlavePensTowerExit(Player player)
    {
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

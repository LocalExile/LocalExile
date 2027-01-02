using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>
/// Runtime handlers for Act 5/10 fountain statue ambushes (<c>StatueFingerMageSpawner</c> -> <c>StatueFingerMageMonster</c>)
/// and Utula's Ruined Square voice lines (<c>NPCTextAudio</c> 1435/1436).
/// </summary>
public static class Act5Ambush
{
    public const string SpawnerType = "Metadata/Monsters/StatueFingerMage/StatueFingerMageSpawner";
    public const string StatueMonster = "Metadata/Monsters/StatueFingerMage/StatueFingerMageMonster";
    public const string UtulaArea = "1_5_3b";
    public const string UtulaVariety = "Metadata/Monsters/BlacksmithGolem/BlacksmithGolem";
    const ushort UtulaSpeakerNpc = 184; // Metadata/NPC/Act5/Utula
    const ushort UtulaRuinedSquareAudio = 1435, UtulaFightIntroAudio = 1436;
    const string UtulaRuinedAudioFlag = "instance:act5-utula-ruined-audio";
    const string UtulaIntroAudioFlag = "instance:act5-utula-intro-audio";
    const string SpawnerPlanKey = "Act5Ambush/Spawners";
    const int AmbushRange = 22;
    const int UtulaProximityRange = 60;

    public static readonly ImmutableArray<string> SpawnerAreas = ["1_5_3", "1_5_3b", "1_5_8", "2_10_2"];

    sealed record SavedSpawner(uint Id, int X, int Y, float Rotation, float? Z, string? Model, float Scale, bool Flipped);

    sealed class SpawnerState(uint id, int x, int y, float rotation, float? z, string? model, float scale, bool flipped)
    {
        public readonly uint Id = id;
        public readonly int X = x, Y = y;
        public readonly float Rotation = rotation;
        public readonly float? Z = z;
        public readonly string? Model = model;
        public readonly float Scale = scale;
        public readonly bool Flipped = flipped;
        public volatile bool Triggered;
    }

    sealed class AreaState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile bool Initialized, AllTriggered, UtulaRuinedAudioSent, UtulaIntroAudioSent;
        public int TransitionSlot = -1;
        public uint UtulaId;
        public SpawnedMonster? Utula;
        public readonly List<SpawnerState> Spawners = [];
    }

    static readonly RuleTable<InstanceState, AreaState> States = new();
    static readonly RuleTable<Player, HashSet<uint>> Presented = new();

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            States.Clear();
            Presented.Clear();
        }
    }

    public static void Leave(Player player) => Presented.Remove(player);

    public static async Task OnPlayerEntered(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        string area = player.Layout.Id;
        if (!SpawnerAreas.Contains(area)) return;
        var state = States.GetValue(player.Instance, _ => new());
        await state.Gate.WaitAsync();
        try
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
                return;
            await EnsureSpawners(player, state);
            await PresentSpawners(player, state);
        }
        finally { state.Gate.Release(); }
    }

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Paused)
            return;
        string area = player.Layout.Id;
        bool hasSpawners = SpawnerAreas.Contains(area);
        bool hasUtula = area == UtulaArea;
        if (!hasSpawners && !hasUtula) return;

        var state = States.GetValue(player.Instance, _ => new());
        bool needSpawners = hasSpawners && (!state.Initialized || !state.AllTriggered);
        bool needUtula = hasUtula && (!state.UtulaRuinedAudioSent || !state.UtulaIntroAudioSent);
        if (!needSpawners && !needUtula) return;

        await state.Gate.WaitAsync();
        try
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
                return;
            if (hasSpawners && (!state.Initialized || !state.AllTriggered))
                await TickSpawners(player, area, state);
            if (hasUtula && (!state.UtulaRuinedAudioSent || !state.UtulaIntroAudioSent))
                await TickUtulaAudio(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static string TriggeredFlag(int x, int y) => $"instance:act5-spawner:{x},{y}";

    static async Task EnsureSpawners(Player player, AreaState state)
    {
        if (state.Initialized) return;
        if (QuestObjectTypes.Find(SpawnerType) is not { } info || !QuestObject.CanSerialize(info.Components))
        {
            state.Initialized = true;
            state.AllTriggered = true;
            return;
        }
        state.TransitionSlot = QuestObject.TransitionableIndex(info.Components);
        if (state.Spawners.Count == 0 && player.Instance.ContentState.TryGetValue(SpawnerPlanKey, out var json))
        {
            try
            {
                if (JsonSerializer.Deserialize<List<SavedSpawner>>(json) is { } saved)
                {
                    foreach (var s in saved)
                    {
                        var sp = new SpawnerState(s.Id, s.X, s.Y, s.Rotation, s.Z, s.Model, s.Scale, s.Flipped)
                        {
                            Triggered = player.Instance.HasState(TriggeredFlag(s.X, s.Y)),
                        };
                        state.Spawners.Add(sp);
                    }
                    state.AllTriggered = state.Spawners.All(s => s.Triggered);
                    state.Initialized = true;
                    return;
                }
            }
            catch (JsonException) { }
        }

        if (state.Spawners.Count == 0)
        {
            var placed = CampaignBossHelpers.AreaPlacements(player);
            foreach (var spot in placed.Of(SpawnerType))
            {
                uint id = player.TakeObjectId();
                var sp = new SpawnerState(id, spot.X, spot.Y, spot.Rotation, spot.Z,
                    spot.VirtualModel ? spot.Model : null, spot.Scale, spot.Flipped)
                {
                    Triggered = player.Instance.HasState(TriggeredFlag(spot.X, spot.Y)),
                };
                state.Spawners.Add(sp);
            }
            player.Instance.ContentState[SpawnerPlanKey] = JsonSerializer.Serialize(
                state.Spawners.Select(s => new SavedSpawner(s.Id, s.X, s.Y, s.Rotation, s.Z, s.Model, s.Scale, s.Flipped)).ToList());
        }

        if (!await PresentSpawners(player, state)) return;
        state.AllTriggered = state.Spawners.All(s => s.Triggered);
        state.Initialized = true;
    }

    static async Task<bool> PresentSpawners(Player player, AreaState state)
    {
        if (state.Spawners.Count == 0) return true;
        if (QuestObjectTypes.Find(SpawnerType) is not { } info || !QuestObject.CanSerialize(info.Components)) return true;
        var seen = Presented.GetOrCreateValue(player);
        bool allOk = true;
        foreach (var sp in state.Spawners)
        {
            if (seen.Contains(sp.Id)) continue;
            if (player.Connection.WorldOutput.Has(sp.Id)
                || (player.Area.Owned && player.Area.Delta.HasCreateFor(sp.Id, player))
                || player.Area.Objects.HasDirectRecipient(sp.Id, player))
            {
                seen.Add(sp.Id);
                continue;
            }
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
                return false;
            byte transitionState = sp.Triggered ? (byte)2 : (byte)1;
            var blob = new QuestObject(sp.X, sp.Y, info.Components, sp.Rotation, sp.Z,
                sp.Model, TransitionState: transitionState, Blocked: false)
            {
                Scale = sp.Scale,
                Flipped = sp.Flipped,
            }.Blob();
            bool created = await SendWorldCreate(player, sp.Id, () =>
                InstanceEntities.CreateObject(sp.Id, InstanceEntities.ObjectTypeHash(SpawnerType), blob),
                $"0x02bb StatueFingerMageSpawner 0x{sp.Id:x} at ({sp.X}, {sp.Y})", wake: true, awaitBirth: false);
            if (created) seen.Add(sp.Id);
            else allOk = false;
        }
        return allOk;
    }

    static async Task TickSpawners(Player player, string area, AreaState state)
    {
        await EnsureSpawners(player, state);
        if (!state.Initialized || state.Spawners.Count == 0 || player.PlayerLife == 0) return;
        await PresentSpawners(player, state);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.PlayerLife == 0)
            return;
        var pos = player.Walk.Position(AreaTime(player));
        byte level = (byte)Math.Clamp(Packs.For(area)?.AreaLevel ?? 43, 1, 100);
        bool anyPending = false;
        foreach (var sp in state.Spawners)
        {
            if (sp.Triggered) continue;
            int dx = pos.X - sp.X, dy = pos.Y - sp.Y;
            if (dx * dx + dy * dy > AmbushRange * AmbushRange) { anyPending = true; continue; }
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.PlayerLife == 0)
            {
                anyPending = true;
                break;
            }
            string flag = TriggeredFlag(sp.X, sp.Y);
            if (player.Instance.HasState(flag))
            {
                sp.Triggered = true;
                continue;
            }
            uint spawnedId = 0;
            bool admitted = false;
            try
            {
                if (Monsters.Find(StatueMonster) is { Supported: true } variety && variety.Id == StatueMonster)
                {
                    var (sx, sy) = player.Layout.Walkable is { } walks && !walks(sp.X, sp.Y)
                        ? player.Layout.Near((sp.X, sp.Y)) : (sp.X, sp.Y);
                    spawnedId = await SpawnMonster(player, variety, level, MonsterRarity.Normal, sx, sy,
                        rotation: sp.Rotation,
                        ownedAdmission: () => !sp.Triggered && !player.Instance.HasState(flag),
                        owned: (_, m) =>
                        {
                            m.Aggro = true;
                            admitted = true;
                            sp.Triggered = true;
                            player.Instance.SetState(flag);
                        });
                }
                if (spawnedId == 0 && !admitted)
                {
                    if (player.Instance.HasState(flag)) sp.Triggered = true;
                    else anyPending = true;
                    continue;
                }
                await BroadcastSpawnerAwaken(player, state, sp.Id);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                if (admitted)
                    await BroadcastSpawnerAwaken(player, state, sp.Id);
                else
                    anyPending = true;
            }
        }
        if (!anyPending) state.AllTriggered = true;
    }

    static async Task TickUtulaAudio(Player player, AreaState state)
    {
        if (player.PlayerLife == 0) return;
        if (player.Instance.HasState(UtulaRuinedAudioFlag)) state.UtulaRuinedAudioSent = true;
        if (player.Instance.HasState(UtulaIntroAudioFlag)) state.UtulaIntroAudioSent = true;
        if (state.UtulaRuinedAudioSent && state.UtulaIntroAudioSent) return;

        var utula = state.Utula;
        uint utulaId = state.UtulaId;
        if (utula is null || utula.Dead || utula.Life <= 0)
        {
            utula = null;
            utulaId = 0;
            lock (player.Area.Monsters)
            {
                foreach (var pair in player.Area.Monsters)
                {
                    var m = pair.Value;
                    if (!m.Dead && m.Life > 0 && m.Variety?.Id == UtulaVariety)
                    {
                        utulaId = pair.Key;
                        utula = m;
                        break;
                    }
                }
            }
            state.UtulaId = utulaId;
            state.Utula = utula;
        }
        if (utula is null || utulaId == 0) return;

        var pPos = player.Walk.Position(AreaTime(player));
        var uPos = utula.Walk.Position(AreaTime(player));
        int dx = pPos.X - uPos.X, dy = pPos.Y - uPos.Y;
        if (!state.UtulaRuinedAudioSent && dx * dx + dy * dy <= UtulaProximityRange * UtulaProximityRange
            && player.Instance.SetState(UtulaRuinedAudioFlag))
        {
            state.UtulaRuinedAudioSent = true;
            await EmitUtulaAudio(player, utulaId, UtulaRuinedSquareAudio, "UtulaRuinedSquare");
        }
        if (!CurrentGameWork || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        if (!state.UtulaIntroAudioSent && (utula.Aggro || utula.Life < utula.MaxLife)
            && player.Instance.SetState(UtulaIntroAudioFlag))
        {
            state.UtulaIntroAudioSent = true;
            await EmitUtulaAudio(player, utulaId, UtulaFightIntroAudio, "UtulaFightIntro");
        }
    }

    static async Task BroadcastSpawnerAwaken(Player player, AreaState state, uint spawnerId)
    {
        if (state.TransitionSlot < 0) return;
        byte[] packet = InstanceEntities.TransitionableUpdate(spawnerId, (byte)state.TransitionSlot, 2);
        string log = $"0x02bc StatueFingerMageSpawner 0x{spawnerId:x} awakens";
        bool framedSent = false;
        if (player.Area.Owned && player.Connection.WorldOutput.Started
            && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            try
            {
                await SendWorldRecord(player, spawnerId, packet, log);
                if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                    framedSent = true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        }
        foreach (var peer in AreaPlayersIn(player.Instance, player.Area))
        {
            if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
            bool framed = peer.Area.Owned && peer.Connection.WorldOutput.Started;
            if (framed && framedSent) continue;
            if (!framed && !peer.Connection.WorldOutput.Has(spawnerId)
                && !peer.Area.Objects.HasDirectRecipient(spawnerId, peer)
                && !(Presented.TryGetValue(peer, out var pSeen) && pSeen.Contains(spawnerId)))
                continue;
            try
            {
                await SendWorldRecord(peer, spawnerId, packet, log);
                if (framed && !peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent)
                    framedSent = true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        }
    }

    static async Task EmitUtulaAudio(Player player, uint utulaId, ushort audio, string label)
    {
        foreach (var peer in AreaPlayersIn(player.Instance, player.Area))
        {
            if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
            try
            {
                await Send(peer, InstanceNpcs.TextAudio(utulaId, UtulaSpeakerNpc, audio),
                    $"0x01c7 {label} (NPCTextAudio {audio})");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        }
    }
}

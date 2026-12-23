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
    const int AmbushRange = 22;
    const int UtulaProximityRange = 60;

    public static readonly string[] SpawnerAreas = ["1_5_3", "1_5_3b", "1_5_8", "2_10_2"];

    sealed class SpawnerState(uint id, int x, int y, float rotation, float? z)
    {
        public readonly uint Id = id;
        public readonly int X = x, Y = y;
        public readonly float Rotation = rotation;
        public readonly float? Z = z;
        public bool Triggered;
    }

    sealed class AreaState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Initialized, UtulaRuinedAudioSent, UtulaIntroAudioSent;
        public readonly List<SpawnerState> Spawners = [];
    }

    static readonly RuleTable<InstanceState, AreaState> States = new();

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Paused)
            return;
        string area = player.Layout.Id;
        bool hasSpawners = Array.IndexOf(SpawnerAreas, area) >= 0;
        bool hasUtula = area == UtulaArea;
        if (!hasSpawners && !hasUtula) return;

        var state = States.GetValue(player.Instance, _ => new());
        await state.Gate.WaitAsync();
        try
        {
            if (hasSpawners)
                await TickSpawners(player, area, state);
            if (hasUtula && (!state.UtulaRuinedAudioSent || !state.UtulaIntroAudioSent))
                await TickUtulaAudio(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task TickSpawners(Player player, string area, AreaState state)
    {
        if (!state.Initialized)
        {
            state.Initialized = true;
            if (QuestObjectTypes.Find(SpawnerType) is { } info && QuestObject.CanSerialize(info.Components))
            {
                var placed = new QuestObjectTypes.AreaPlacements(area, player.Seed, []);
                foreach (var spot in placed.Of(SpawnerType))
                {
                    uint id = player.TakeObjectId();
                    var blob = new QuestObject(spot.X, spot.Y, info.Components, spot.Rotation, spot.Z,
                        spot.VirtualModel ? spot.Model : null, TransitionState: 1, Blocked: false)
                    {
                        Scale = spot.Scale,
                        Flipped = spot.Flipped,
                    }.Blob();
                    bool created = await SendWorldCreate(player, id, () =>
                        InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(SpawnerType), blob),
                        $"0x02bb StatueFingerMageSpawner 0x{id:x} at ({spot.X}, {spot.Y})", wake: true, awaitBirth: false);
                    if (created)
                        state.Spawners.Add(new(id, spot.X, spot.Y, spot.Rotation, spot.Z));
                }
            }
        }
        if (state.Spawners.Count == 0 || player.PlayerLife == 0) return;
        int tSlot = QuestObjectTypes.Find(SpawnerType) is { } spInfo
            ? QuestObject.TransitionableIndex(spInfo.Components) : -1;
        var pos = player.Walk.Position(AreaTime(player));
        byte level = (byte)Math.Clamp(Packs.For(area)?.AreaLevel ?? 43, 1, 100);
        foreach (var sp in state.Spawners)
        {
            if (sp.Triggered) continue;
            int dx = pos.X - sp.X, dy = pos.Y - sp.Y;
            if (dx * dx + dy * dy > AmbushRange * AmbushRange) continue;
            sp.Triggered = true;
            if (tSlot >= 0)
                await SendWorldRecord(player, sp.Id, InstanceEntities.TransitionableUpdate(sp.Id, (byte)tSlot, 2),
                    $"0x02bc StatueFingerMageSpawner 0x{sp.Id:x} awakens");
            if (Monsters.Find(StatueMonster) is { Supported: true } variety && variety.Id == StatueMonster)
            {
                var (sx, sy) = player.Layout.Walkable is { } walks && !walks(sp.X, sp.Y)
                    ? player.Layout.Near((sp.X, sp.Y)) : (sp.X, sp.Y);
                await SpawnMonster(player, variety, level, MonsterRarity.Normal, sx, sy,
                    rotation: sp.Rotation, owned: (_, m) => m.Aggro = true);
            }
        }
    }

    static async Task TickUtulaAudio(Player player, AreaState state)
    {
        var entry = player.Area.Monsters.FirstOrDefault(p => !p.Value.Dead && p.Value.Life > 0 && p.Value.Variety?.Id == UtulaVariety);
        if (entry.Value is not { } utula) return;
        uint utulaId = entry.Key;
        var pPos = player.Walk.Position(AreaTime(player));
        var uPos = utula.Walk.Position(AreaTime(player));
        int dx = pPos.X - uPos.X, dy = pPos.Y - uPos.Y;
        if (!state.UtulaRuinedAudioSent && dx * dx + dy * dy <= UtulaProximityRange * UtulaProximityRange)
        {
            state.UtulaRuinedAudioSent = true;
            foreach (var peer in AreaPlayersIn(player.Instance, player.Area))
                await Send(peer, InstanceNpcs.TextAudio(utulaId, UtulaSpeakerNpc, UtulaRuinedSquareAudio),
                    $"0x01c7 UtulaRuinedSquare (NPCTextAudio {UtulaRuinedSquareAudio})");
        }
        if (!state.UtulaIntroAudioSent && (utula.Aggro || utula.Life < utula.MaxLife))
        {
            state.UtulaIntroAudioSent = true;
            foreach (var peer in AreaPlayersIn(player.Instance, player.Area))
                await Send(peer, InstanceNpcs.TextAudio(utulaId, UtulaSpeakerNpc, UtulaFightIntroAudio),
                    $"0x01c7 UtulaFightIntro (NPCTextAudio {UtulaFightIntroAudio})");
        }
    }
}

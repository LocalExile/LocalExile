using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const string PhoenixArea = "MapWorldsPhoenix";
    const int PhoenixGuardian = 5169;
    const string PhoenixSpawnerType = "Metadata/Monsters/Phoenix/PhoenixSpawner";
    const string PhoenixMinionType = "Metadata/Monsters/Phoenix/PhoenixMinion";
    static readonly RuleTable<GameArea, PhoenixSpawnerSet> PhoenixSpawners = new();

    sealed class PhoenixSpawnerSet(PhoenixSpawner[] sources)
    {
        public PhoenixSpawner[] Sources { get; } = sources;
        public int Active;
    }

    sealed class PhoenixSpawner((int X, int Y) at, CampaignBossHelpers.ArenaMarker? marker)
    {
        public (int X, int Y) At { get; } = at;
        public CampaignBossHelpers.ArenaMarker? Marker { get; } = marker;
        public uint Add;
        public double ReadyAt;
    }

    internal static async Task TickPhoenixSpawners(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == PhoenixGuardian);
        bool Current() => ReferenceEquals(player.Area, area) && guardian.Value is { } boss && MonsterPresent(player, guardian.Key, boss);
        if (!Current())
        {
            if (!PhoenixSpawners.TryGetValue(area, out var finished) || finished.Active == 0) return;
            await CampaignBossHelpers.RetireMonsters(player, finished.Sources.Where(source => source.Add != 0).Select(source => source.Add));
            foreach (var source in finished.Sources)
            {
                await PresentPhoenixSpawner(player, source, 1);
                source.Add = 0;
            }
            finished.Active = 0;
            return;
        }
        var phoenix = guardian.Value!;
        if (phoenix.EntranceGrace || !AreaPlayers(player).Any(peer => ReferenceEquals(peer.Area, area)
            && peer.PlayerLife > 0 && !peer.Closed && !peer.LeavingArea && !InGracePeriod(peer))) return;

        int steps = Math.Clamp((int)(((long)phoenix.MaxLife - phoenix.Life) * 10 / Math.Max(1u, phoenix.MaxLife)), 0, 9);
        if (steps == 0) return;
        if (!PhoenixSpawners.TryGetValue(area, out var spawners))
        {
            var placements = CampaignBossHelpers.AreaPlacements(player).Of(PhoenixSpawnerType).ToArray();
            var markers = CampaignBossHelpers.RegisterSceneMarkers(player.Instance, "phoenix-spawner:", placements);
            await CampaignBossHelpers.BindSceneMarkers(player, markers, "Phoenix vent");
            spawners = PhoenixSpawners.GetValue(area, _ => new(placements.DistinctBy(p => (p.X, p.Y))
                .Select(p => new PhoenixSpawner((p.X, p.Y), markers.FirstOrDefault(m => m.X == p.X && m.Y == p.Y))).ToArray()));
        }
        spawners.Active = Math.Max(spawners.Active, Math.Min(steps, spawners.Sources.Length));
        double now = AreaTime(player);
        foreach (var source in spawners.Sources.Take(spawners.Active))
        {
            if (!Current()) return;
            if (source.Add != 0)
            {
                if (CampaignBossHelpers.Alive(area.Monsters.GetValueOrDefault(source.Add))) continue;
                await CampaignBossHelpers.RetireMonsters(player, [source.Add]);
                source.Add = 0;
                source.ReadyAt = now + 4;
                await PresentPhoenixSpawner(player, source, 1);
                continue;
            }
            if (now < source.ReadyAt) continue;
            source.ReadyAt = now + 1;
            source.Add = await CampaignBossHelpers.SpawnAdd(player, PhoenixMinionType, phoenix.Level, source.At,
                guardian.Key, ownedCurrent: Current);
            if (source.Add != 0) await PresentPhoenixSpawner(player, source, 2);
        }
    }

    static async Task PresentPhoenixSpawner(Player player, PhoenixSpawner source, byte state)
    {
        if (source.Marker is not { } marker || !player.Instance.World.SceneObjects.TryGetValue(marker.Key, out var entry)) return;
        state = Math.Clamp(state, (byte)1, (byte)2);
        int index = QuestObject.TransitionableIndex(entry.Object.Components);
        if (index < 0) return;
        player.Instance.World.SceneObjects[marker.Key] = (entry.Id, entry.Type, entry.Object with { TransitionState = state });
        await SendWorldRecord(player, marker.Id, InstanceEntities.TransitionableUpdate(marker.Id, (byte)index, state), null);
    }
}

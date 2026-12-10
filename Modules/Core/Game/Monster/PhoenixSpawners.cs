using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const string PhoenixArea = "MapWorldsPhoenix";
    const int PhoenixGuardian = 5169;
    const string PhoenixSpawnerType = "Metadata/Monsters/Phoenix/PhoenixSpawner";
    const string PhoenixMinionType = "Metadata/Monsters/Phoenix/PhoenixMinion";
    static readonly RuleTable<GameArea, PhoenixSpawnerSet> PhoenixSpawners = new();

    sealed class PhoenixSpawnerSet(InstanceWorld world, PhoenixSpawner[] sources)
    {
        public InstanceWorld World { get; } = world;
        public PhoenixSpawner[] Sources { get; } = sources;
        public bool Bound;
        public int Active;
    }

    sealed class PhoenixSpawner((int X, int Y) at, CampaignBossHelpers.ArenaMarker? marker)
    {
        public (int X, int Y) At { get; } = at;
        public CampaignBossHelpers.ArenaMarker? Marker { get; } = marker;
        public readonly HashSet<uint> Adds = [];
        public uint Add;
        public double ReadyAt;
    }

    internal static async Task TickPhoenixSpawners(Player player)
    {
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == PhoenixGuardian);
        bool Current() => !guardianArenasUnloading && ReferenceEquals(player.Area, area) && guardian.Value is { } boss && MonsterPresent(player, guardian.Key, boss);
        if (guardian.Value is not { Dead: false, Life: > 0 })
        {
            if (PhoenixSpawners.TryGetValue(area, out var finished) && finished.Active > 0)
            {
                ResetPhoenixSpawners(area, finished);
                await SendRemainingMonsters(player);
            }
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
            spawners = PhoenixSpawners.GetValue(area, _ => new(player.Instance.World, placements.DistinctBy(p => (p.X, p.Y))
                .Select(p => new PhoenixSpawner((p.X, p.Y), markers.FirstOrDefault(m => m.X == p.X && m.Y == p.Y))).ToArray()));
        }
        if (!spawners.Bound)
        {
            var markers = spawners.Sources.Select(source => source.Marker).OfType<CampaignBossHelpers.ArenaMarker>();
            if (!await CampaignBossHelpers.BindSceneMarkers(player, markers, "Phoenix vent") || !Current()) return;
            spawners.Bound = true;
        }
        spawners.Active = Math.Max(spawners.Active, Math.Min(steps, spawners.Sources.Length));
        double now = AreaTime(player);
        foreach (var source in spawners.Sources.Take(spawners.Active))
        {
            if (!Current()) return;
            if (source.Add != 0)
            {
                if (CampaignBossHelpers.Alive(area.Monsters.GetValueOrDefault(source.Add)))
                {
                    SetGuardianMarker(area, spawners.World, source.Marker, 2);
                    continue;
                }
                CampaignBossHelpers.RetireMonsters(area, spawners.World, [source.Add]);
                source.Add = 0;
                source.Adds.Clear();
                source.ReadyAt = now + 4;
                SetGuardianMarker(area, spawners.World, source.Marker, 1);
                continue;
            }
            if (now < source.ReadyAt) continue;
            source.ReadyAt = now + 1;
            await CampaignBossHelpers.SpawnAdd(player, PhoenixMinionType, phoenix.Level, source.At,
                guardian.Key, source.Adds, ownedCurrent: Current);
            source.Add = source.Adds.FirstOrDefault();
            if (source.Add != 0 && Current()) SetGuardianMarker(area, spawners.World, source.Marker, 2);
        }
    }

    static void ResetPhoenixSpawners(GameArea area, PhoenixSpawnerSet spawners)
    {
        CampaignBossHelpers.RetireMonsters(area, spawners.World, spawners.Sources.SelectMany(source => source.Adds));
        foreach (var source in spawners.Sources)
        {
            SetGuardianMarker(area, spawners.World, source.Marker, 1);
            source.Adds.Clear();
            source.Add = 0;
        }
        spawners.Active = 0;
    }
}

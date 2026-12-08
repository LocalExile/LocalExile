using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain;

public static partial class Game
{
    internal sealed record MapGroundPlan((int X, int Y)[] Cells, int Radius, int FirePerMinute,
        int ChaosPerMinute, int ConsecratedRegenPerMinute);

    const int MapGroundTileSize = TilePlacement.CellsPerTile;

    sealed record MapConsecratedGround(int Radius, int RegenPerMinute,
        Dictionary<(int X, int Y), (int X, int Y)> Centres);

    sealed record MapGroundState(MonsterPlacedObjects.Ground[] Hostile, MapConsecratedGround? Consecrated);
    static readonly RuleTable<GameArea, MapGroundState> MapGrounds = new();

    internal static MapGroundPlan? PlanMapGrounds(AreaLayout layout, uint seed, MapMods mods)
    {
        int fire = ActorScale.Saturate(Math.Max(0L, Math.Max((long)mods.Get(Stat.MapBaseGroundFireDamageToDealPer10Seconds) * 6,
            mods.Get(Stat.MapBaseGroundFireDamageToDealPerMinute))));
        int chaos = Math.Max(0, mods.Get(Stat.MapBaseGroundDesecrationDamageToDealPerMinute));
        int consecration = Math.Max(0, mods.Get(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct));
        int density = mods.Get(Stat.MapGroundEffectPatchesPer100Tiles);
        int radius = mods.Get(Stat.MapGroundEffectRadius);
        if (density <= 0 || radius <= 0 || fire == 0 && chaos == 0 && consecration == 0 || layout.Walkable is not { } walk)
            return null;

        const int tile = MapGroundTileSize;
        var reach = AreaPopulation.Reachable(layout.GridW, layout.GridH, walk, layout.Anchor);
        if (reach is null) return null;
        var candidates = new List<(int X, int Y)>();
        for (int y = 0; y < layout.GridH; y += tile)
            for (int x = 0; x < layout.GridW; x += tile)
            {
                var point = (X: Math.Min(x + tile / 2, layout.GridW - 1), Y: Math.Min(y + tile / 2, layout.GridH - 1));
                if (!reach[point.Y * layout.GridW + point.X]) continue;
                if (Dist(point, layout.Anchor) <= radius + 3d) continue;
                if (layout.AreaTransitions.Any(t => Dist(point, (t.Transition.GridX, t.Transition.GridY)) <= radius + 3d)) continue;
                candidates.Add(point);
            }
        if (candidates.Count == 0) return null;
        int count = (int)Math.Clamp(((long)candidates.Count * density + 99) / 100, 1, candidates.Count);
        var random = new Random(unchecked((int)(seed ^ 0x47524e44)));
        for (int i = 0; i < count; i++)
        {
            int j = random.Next(i, candidates.Count);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        return new(candidates.GetRange(0, count).ToArray(), radius, fire, chaos, consecration);
    }

    internal static async Task StartMapGrounds(Player player)
    {
        if (MapModsOf(player) is not { } mods) return;
        var area = player.Area;
        if (MapGrounds.TryGetValue(area, out _)) return;
        var plan = PlanMapGrounds(player.Layout, player.Seed, mods);
        if (plan is null) return;
        await SendWorldBatch(player, [], admission =>
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
                || MapGrounds.TryGetValue(area, out _)) return null;
            List<MonsterPlacedObjects.Ground> hostile = [];
            var bytes = new WorldRecordBuilder(player, admission);
            Place("Fire", plan.FirePerMinute, Stat.BaseFireDamageTakenPerMinute);
            Place("Desecration", plan.ChaosPerMinute, Stat.BaseChaosDamageTakenPerMinute);
            Place("Consecration", plan.ConsecratedRegenPerMinute);
            var consecrated = plan.ConsecratedRegenPerMinute > 0
                ? new MapConsecratedGround(plan.Radius, plan.ConsecratedRegenPerMinute,
                    plan.Cells.ToDictionary(cell => (cell.X / MapGroundTileSize, cell.Y / MapGroundTileSize)))
                : null;
            MapGrounds.AddOrUpdate(area, new(hostile.ToArray(), consecrated));
            return bytes.Count > 0 ? bytes.Build() : null;

            void Place(string type, int value, uint damageStat = 0)
            {
                if (value <= 0 || GroundKindOf(type) is not { } kind) return;
                var stats = damageStat == 0 ? null : new Dictionary<uint, int> { [damageStat] = value };
                float scale = kind.ArtRadius > 0 ? (float)(plan.Radius * WorldPerCell / kind.ArtRadius) : 1;
                foreach (var (x, y) in plan.Cells)
                {
                    uint id = player.TakeObjectId();
                    if (stats is not null)
                        hostile.Add(new(id, 0, kind.BuffRow, stats, (x, y), plan.Radius, double.PositiveInfinity, false));
                    var visual = new GroundEffectObject(x, y, kind.ArtRow, kind.Art, float.PositiveInfinity) { Scale = scale, Team = 1 };
                    bytes.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), visual.Blob()));
                    bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
                }
            }
        });
    }

    static int MapConsecratedRegenAt(MapConsecratedGround? ground, (int X, int Y) point)
    {
        if (ground is null) return 0;
        int tile = MapGroundTileSize, radius = ground.Radius;
        int maxX = (int)Math.Min(int.MaxValue, (long)point.X + radius) / tile;
        int maxY = (int)Math.Min(int.MaxValue, (long)point.Y + radius) / tile;
        for (int y = Math.Max(0, point.Y - radius) / tile; y <= maxY; y++)
            for (int x = Math.Max(0, point.X - radius) / tile; x <= maxX; x++)
                if (ground.Centres.TryGetValue((x, y), out var cell) && Dist(point, cell) <= radius)
                    return ground.RegenPerMinute;
        return 0;
    }
}

using static Game;
using static Program;

public static partial class MapTorment
{
    /// <summary>Room-authored spirits are in addition to roaming ones. Record placement
    /// separately because fleeing spirits change cells, and a late arrival must never revive them.</summary>
    public static async Task EnterRoom(Player player, int possessions, Func<string, bool> resident)
    {
        if (player.Layout.Level is not { } level || TormentCatalog.All.Count == 0) return;
        var area = Of(player) ?? Areas.GetValue(player.Instance, _ => new());
        await area.Gate.WaitAsync();
        try
        {
            byte areaLevel = AreaLevel(player);
            var pool = TormentCatalog.Pool(areaLevel, false);
            if (area.Spirits is null)
            {
                // Packless areas skip the map roll but still get their explicit roaming count.
                area.Spirits = [];
                var random = new Random(unchecked((int)(player.Seed ^ Salt)));
                foreach (var (x, y) in MapStrongboxes.Positions(player.Layout, player.Seed ^ Salt, Count(player, areaLevel)))
                    if (PickSpirit(player, areaLevel, pool, random, false) is { } pick)
                        area.Spirits.Add(new() { Index = area.Spirits.Count, Row = pick.Row, X = x, Y = y });
            }
            if (player.Instance.ContentState.TryAdd("Torment/room-spirits", "1"))
            {
                foreach (var point in level.RoomObjects)
                    if (!player.Layout.InFeatureArea(point.X, point.Y) && TormentCatalog.ByVariety(point.Type) is { } spirit)
                        area.Spirits.Add(new() { Index = area.Spirits.Count, Row = spirit.Row, X = point.X, Y = point.Y });
                Keep(player, area);
            }
            await Restore(player, area);

            if (possessions <= 0) return;
            foreach (var (id, monster) in player.Area.Monsters.Concat(player.Area.DormantMonsters))
            {
                if (monster.Dead || monster.Variety is not { } variety || !resident(variety.Id)
                    || TormentCatalog.Has(monster.Mods, grip: true)) continue;
                var available = pool.ToList();
                for (int i = 0; i < possessions && available.Count > 0; i++)
                {
                    if (TormentCatalog.Pick(available, Random.Shared, false) is not { } spirit) break;
                    available.Remove(spirit);
                    Apply(player, area, id, monster, spirit, grip: true, AreaTime(player));
                }
            }
            FlushMarks(player, area);
        }
        finally { area.Gate.Release(); }
    }
}

using GameServer.Core.World;
using static Game;

internal static class IvoryFlameWall
{
    internal const int Cast = 11669;
    const int Inner = 11662, Outer = 11663, Center = 11664;
    const double Windup = .65, Recovery = .65, WalkLoop = .92;
    static readonly double[] GroundContacts = [.05, .28, .51, .74];

    internal static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8956 && effect is Cast or Inner or Outer or Center;

    internal static (int X, int Y) Landing(Player player, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) aim)
    {
        var end = from;
        int size = Math.Max(0, LivingCollision.Size(boss));
        foreach (var cell in ClientPathfinder.Line(from, aim).Skip(1))
        {
            if (!player.Layout.WalkableFor(cell.X, cell.Y, size) || player.Barrier.Contains(cell)) break;
            end = cell;
        }
        return end;
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) from, (int X, int Y) end, double start, double seconds)
    {
        if (GroundKindOf("Fire") is not { } fire) return;
        var area = player.Area;
        var catalog = SkillsFor(player);
        var bands = new (int Effect, int Left)[] { (Center, 0), (Inner, 50), (Inner, -50), (Outer, 100), (Outer, -100) }
            .Select(band =>
            {
                var stats = GolemData.Skill(catalog, band.Effect, boss.Level).Stats;
                int Get(uint key) => stats.GetValueOrDefault(key);
                return (band.Left, Radius: SkillArea.Radius(12, Get, spell: true),
                    Duration: Get(Stat.BaseSkillEffectDuration) / 1000d,
                    Damage: (IReadOnlyDictionary<uint, int>)new Dictionary<uint, int>
                    {
                        [Stat.BaseFireDamageTakenPerMinute] = Get(Stat.BaseFireDamageToDealPerMinute),
                    });
            }).ToArray();
        double scale = seconds / 6;
        double begin = start + Windup * scale, finish = start + seconds - Recovery * scale;
        if (!await WaitMonsterActionTime(player, id, boss, action, begin)) return;
        var (dx, dy) = (end.X - from.X, end.Y - from.Y);
        if (dx == 0 && dy == 0) (dx, dy) = boss.Walk.Facing(AreaTime(player));
        double length = Math.Max(1, Math.Sqrt((double)dx * dx + (double)dy * dy));
        using (ProjectileMutation(player))
        {
            if (!ReferenceEquals(player.Area, area) || !MonsterActionCurrent(player, id, boss, action)) return;
            if (from != end) boss.Walk.Slide(end.X, end.Y, finish - begin, AreaTime(player));
        }

        for (double loop = begin; loop < finish; loop += WalkLoop * scale)
            foreach (double offset in GroundContacts)
            {
                double contact = loop + offset * scale;
                if (contact >= finish || !await WaitMonsterActionTime(player, id, boss, action, contact)) return;
                var at = boss.Walk.Position(AreaTime(player));
                foreach (var band in bands)
                {
                    if (!ReferenceEquals(player.Area, area) || !MonsterActionCurrent(player, id, boss, action)) return;
                    double left = band.Left / WorldUnits.PerCell;
                    var point = (X: at.X - (int)Math.Round(left * dy / length),
                        Y: at.Y + (int)Math.Round(left * dx / length));
                    if (!player.Layout.WalkableFor(point.X, point.Y, 0) || player.Barrier.Contains(point)) continue;
                    await PlaceHostileGround(player, id, fire, band.Damage, point, band.Radius, band.Duration);
                }
            }
    }
}

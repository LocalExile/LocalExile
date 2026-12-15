public static partial class Game
{
    internal const int HydraDoomArrowEffect = 5896;
    const string HydraDoomArt = "Metadata/Effects/Spells/monsters_effects/Hydra/doom_arrow/";

    internal static bool HydraDoomArrowSkill(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 5176 && effect == HydraDoomArrowEffect;

    static async Task RunHydraDoomArrow(Player player, uint id, SpawnedMonster hydra, MonsterAttack attack,
        int action, (int X, int Y) origin, (int X, int Y) aim, double start, double seconds)
    {
        int count = Math.Clamp(ArenaHazards.Stat(player, HydraDoomArrowEffect, hydra.Level,
            Stat.DoomArrowNumberOfArrows), 0, 64);
        if (count == 0) return;
        double release = start + seconds * (attack.Release?.Fraction ?? .45);
        if (!await WaitMonsterActionTime(player, id, hydra, action, release)) return;
        var area = player.Area;
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double x = Math.Cos(heading), y = Math.Sin(heading);
        double stride = Math.Max(4, attack.AreaRadius);
        var points = new HashSet<(int X, int Y)>();
        var impact = attack with { AreaRadius = attack.AreaRadius * hydra.Effects.AreaScaleFactor };
        var drop = new MonsterDelayedStrike(.332, HydraDoomArt + "arrow_drop.ao", HydraDoomArt + "explosion.ao", .8, false);
        for (int i = 0; i < count; i++)
        {
            double distance = stride * (i + 1);
            var point = player.Layout.Near(((int)Math.Round(origin.X + x * distance), (int)Math.Round(origin.Y + y * distance)));
            for (int offset = 1; points.Contains(point) && offset <= count; offset++)
            {
                double lateral = (offset % 2 == 0 ? -1 : 1) * ((offset + 1) / 2) * stride;
                point = player.Layout.Near(((int)Math.Round(origin.X + x * distance - y * lateral),
                    (int)Math.Round(origin.Y + y * distance + x * lateral)));
            }
            if (!points.Add(point)) continue;
            var landing = point;
            SendAfter(player, .055 * i, () => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, hydra)
                ? PlaceMonsterMarker(player, id, hydra, impact, drop, landing)
                : Task.CompletedTask);
        }
    }
}

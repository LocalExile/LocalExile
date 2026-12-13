using GameServer.Core;
using static Game;

static class AukunaLightningLine
{
    const int Bolt = 10738;

    internal static bool IsDash(MonsterCatalog.Variety? variety, int? parent, int child) =>
        variety?.Row == 7754 && parent == 10731 && child == 10728;

    internal static async Task Place(Player player, uint id, SpawnedMonster boss, (int X, int Y) origin,
        (int X, int Y) aim, ushort sequence)
    {
        var tables = ClientTables.TableOrNull("GeometryTrigger")?.Row(31);
        var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(269);
        if (tables?.Int("Id") != 33 || tables?.Int("GrantedEffect") != Bolt || geometry is not { } attackGeometry
            || boss.Variety is not { } variety) return;
        var artRows = attackGeometry.Ints("Animation").ToArray();
        if (artRows.Length == 0) return;
        var art = ClientTables.TableOrNull("MiscAnimated");
        var attack = BossKits.AttackFor(player, variety, boss.Level, Bolt, 0) with
        {
            Effect = Bolt, Spell = true, AreaHitsAllPlayers = true,
            AreaRadius = attackGeometry.Int("__col6") * boss.Effects.AreaScaleFactor
        };
        int count = Math.Clamp(tables?.Int("__col5") ?? 4, 1, 12);
        double range = tables?.Int("__col7") ?? 100;
        double interval = Math.Max(.05, (tables?.Int("__col4") ?? 100) / 1000d);
        var direction = GroundSlamWave.Direction(origin, aim);
        for (int point = 0; point < count; point++)
        {
            double distance = range * (point + 1) / count;
            var target = (X: origin.X + (int)Math.Round(direction.X * distance),
                Y: origin.Y + (int)Math.Round(direction.Y * distance));
            if (!player.Layout.WalkableFor(target.X, target.Y, 0) || player.Barrier.Contains(target))
                continue;
            string? impact = art?.Row(artRows[(sequence + point) % artRows.Length])?.TextOrNull("AOFile");
            var strike = new MonsterDelayedStrike(interval * (point + 1), null, impact, .4, false);
            await PlaceMonsterMarker(player, id, boss, attack, strike, target);
        }
    }
}

using GameServer.Core;
using static Game;

static class MurgethTree
{
    internal const string Area = "MapWorldsStagnation";
    internal const int Windup = 8201, Trunk = 1865;
    const int GeometryRow = 56, GeometryId = 58;
    const string TreeMarker = "Metadata/Monsters/BeehiveBehemoth/Objects/TreeMarker";

    internal static bool Skill(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8709 && effect is Windup or Trunk;

    internal static async Task Throw(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) origin, double start, double seconds, ushort sequence)
    {
        if (player.Layout.Id != Area || boss.Kit.FirstOrDefault(skill => skill.Effect == Trunk)?.Attack is not { } payload)
            return;
        var geometry = ClientTables.TableOrNull("GeometryProjectiles")?.Row(GeometryRow);
        if (geometry is not { } values || values.Int("Id") != GeometryId
            || ClientTables.TableOrNull("Projectiles")?.Row(values.Int("Projectile")) is not { } projectile
            || projectile.Text("Id") is not { } metadata)
            return;
        var marker = CampaignBossHelpers.AreaPlacements(player).Of(TreeMarker)
            .MinBy(point => Dist(origin, (point.X, point.Y)));
        if (marker is null) return;

        // tree_upheaval_01 stops tracking before the final move_all_stationary event.
        double clock = seconds / 5;
        double lockAt = start + 3.546130 * clock;
        if (!await WaitMonsterActionTime(player, id, boss, action, lockAt)) return;
        var aim = player.Walk.Position(lockAt);
        if (!await WaitMonsterActionTime(player, id, boss, action, start + 4.011690 * clock)) return;
        var shot = new SkillCatalog.MonsterProjectileInfo(metadata, projectile.Int("ProjectileSpeed"), false,
            projectile.Int("CollisionRadius"));
        LaunchMonsterProjectile(player, id, boss, payload with { Projectile = shot }, shot, action,
            orderedAim: aim, sequence: sequence, releasedFrom: (marker.X, marker.Y));
    }
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    // Both Shrapnel Totems play cast_01. The secondary GeometryAttack
    // belongs to that cast, never the stand-alone GroundSlam action.
    static MonsterKitSkill[] TotemKit(Player p, MonsterCatalog.Variety type, byte level)
    {
        int bolt = type.Row == 8799 ? 11640 : 11641, cone = bolt + 4;
        var catalog = SkillsFor(p);
        var attack = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, type, level, bolt, 0x4000)) with
        {
            Effect = bolt, Ranged = true, StationaryAttack = true,
            Projectile = BossKits.ArtShot(catalog, bolt, level), ReleaseEffect = null,
            Release = new("cast_01", .076271, new(-1.23f, -58.51f, 0), false),
        };
        var hit = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, type, level, cone, 0x4001)) with { Effect = cone };
        return [new(bolt, attack, 0), new(cone, hit, 0) { ContinuationOnly = true }];
    }
}

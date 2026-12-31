using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    internal const int ExpeditionEgg = 11871, ExpeditionEggBurst = 11930;

    internal static MonsterAttack? BuildExpeditionEgg(Player player, MonsterCatalog.Variety variety, byte level, MonsterAttack cast)
    {
        const string egg = "Metadata/Effects/Spells/monsters_effects/League_Expedition/general/bone_cultist/eggpop.ao";
        if (ClientTables.TableOrNull("GeometryAttack")?.Row(753) is not { } geometry) return null;

        var catalog = SkillsFor(player);
        var blast = BossKits.AttackFor(player, variety, level, ExpeditionEggBurst, cast.SkillId);
        int chaos = GolemData.Skill(catalog, ExpeditionEggBurst, level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos);
        return cast with
        {
            Effect = ExpeditionEgg, Spell = true, Ranged = true, Seconds = catalog.CastTimeMs(ExpeditionEgg) / 1000d,
            Range = Math.Clamp(cast.Range, 28, 55), Projectile = null,
            AreaRadius = geometry.Int("__col6"),
            Damage = MonsterModEffects.ConvertHit(blast.Damage, new DamageConversion()
                .AddSkill(DamageType.Physical, DamageType.Chaos, chaos)),
            Release = new("spellcast_aoe_01", 1.10635 / 2, null, false),
            Strike = new(1.18598, egg, ExpeditionGeometryArt(753), .9, StrikesTogether: false),
        };
    }
}

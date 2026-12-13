using GameServer.Core.World;

public static partial class Game
{
    internal const int IncursionSummonPipe = 3469, IncursionPipeSpark = 912, IncursionPipeGround = 5691;

    internal static bool IsIncursionPipe(MonsterCatalog.Variety? variety) => variety?.Row is >= 6962 and <= 6964;

    internal static MonsterAttack? BuildIncursionPipeSkill(Player player, MonsterCatalog.Variety variety, byte level,
        int effect, MonsterAttack raw)
    {
        var catalog = SkillsFor(player);
        if (variety.Row == 6869 && effect == IncursionSummonPipe)
        {
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            int count = Math.Max(1, stats.GetValueOrDefault(Stat.NumberOfMonstersToSummon));
            int radius = stats.GetValueOrDefault(Stat.SummonSpecificMonstersRadiusPlusPct);
            return raw with
            {
                Effect = effect, Damage = DamagePacket.Empty, Use = null, Seconds = 2.9,
                Ranged = true, Range = 55, StationaryAttack = true,
                Release = new("heal_01", 2.3355 / 2.9, null, false),
                Summon = new(6962, count, 0, NoRewards: true, 2.9,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
                {
                    Limit = count, PlacementRadiusPercent = radius, DiesWithParent = true, DiesWhenParentDeleted = true,
                },
            };
        }
        if (!IsIncursionPipe(variety) || effect != IncursionPipeSpark
            || catalog.Projectile("Metadata/Projectiles/IncursionPipeSpark") is not { } art) return null;

        var groundStats = GolemData.Skill(catalog, IncursionPipeGround, level).Stats;
        int GetGround(uint key) => groundStats.GetValueOrDefault(key);
        int variation = GetGround(Stat.GroundCausticArtVariation);
        var kind = GroundKindOf("CausticCloud", variation);
        int chaos = GetGround(Stat.BaseChaosDamageToDealPerMinute);
        MonsterGroundSpec? ground = kind is { ArtCells: > 0 } && chaos > 0
            ? new("CausticCloud", variation, new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = chaos },
                SkillArea.Radius((int)Math.Round(kind.ArtCells), GetGround, spell: true),
                GetGround(Stat.BaseSkillEffectDuration) / 1000d)
            : null;
        var contact = variety.Row switch
        {
            6963 => new ContactPoint(35.8988f, 0, -37.8211f),
            6964 => new ContactPoint(5.1054f, -25.1316f, -40.1848f),
            _ => new ContactPoint(0, 0, -53.9756f),
        };
        return raw with
        {
            Effect = effect, Seconds = 1.166, Ranged = true, Range = 45, Spell = true,
            Projectile = new(art.Id, art.Speed, false, catalog.ProjectileContactCells(art.Id) ?? 2),
            Release = new($"cast{variety.Row - 6961:00}", (variety.Row == 6962 ? .587081 : .581834) / 1.166,
                contact.Scaled(variety.ModelScale), false),
            Ground = ground,
        };
    }
}

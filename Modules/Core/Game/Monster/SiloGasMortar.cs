using GameServer.Core.World;
public static partial class Game
{
    const int SiloGasMortar = 8905;
    static readonly (double Time, ContactPoint Point)[] SiloMortarContacts =
    [
        (.79298, new(-27.121f, -93.9984f, -110.228f)),
        (.82456, new(29.3001f, -117.923f, -111.205f)),
        (.85614, new(56.4136f, -104.078f, -93.4114f)),
    ];

    static async Task RunSiloGasMortar(Player player, uint id, SpawnedMonster caster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo projectile, int action, ushort sequence, double start, double seconds,
        (int X, int Y) from, (int X, int Y) aim)
    {
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        int fire = GolemData.Skill(SkillsFor(player), SiloGasMortar, caster.Level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        var damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, fire));
        for (int i = 0; i < SiloMortarContacts.Length; i++)
        {
            var (time, point) = SiloMortarContacts[i];
            if (!await WaitMonsterActionTime(player, id, caster, action, start + seconds * (time / 1.5))) return;
            var origin = MonsterCombos.ComputeEventOrigin(from, point, facing);
            var landing = (aim.X + origin.X - from.X, aim.Y + origin.Y - from.Y);
            var shot = attack with { Damage = damage, Release = new("throwbomb_01", time / 1.5, point, false) };
            LaunchMonsterProjectile(player, id, caster, shot, projectile with { Count = 1, Variation = 0 },
                action, orderedAim: landing, sequence: sequence, releasedFrom: origin);
        }
    }
}

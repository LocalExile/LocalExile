using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;
using static Game;

internal static class LioneyeDelayedBarrage
{
    const int Barrage = 10688;
    const double NativeSeconds = 4, LandBeat = 3.10654;
    const string Arrow = "Metadata/Projectiles/LegionLioneyeAreaBarrage";
    static readonly double[] Releases = [.480702, .770175, 1.06316, 1.32105];

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7723 && effect == Barrage;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, ushort id)
    {
        var attack = BossKits.AttackFor(player, variety, level, Barrage, id);
        int conversion = GolemData.Skill(SkillsFor(player), Barrage, level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        return attack with
        {
            Effect = Barrage, Seconds = NativeSeconds, Projectile = null, Use = null, Ranged = true,
            Damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, conversion)).Round(),
        };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        (int X, int Y) origin, (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var skills = SkillsFor(player);
        if (skills.Projectile(Arrow) is not { } asset || player.Instance is not { } instance) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        var projectile = new SkillCatalog.MonsterProjectileInfo(asset.Id, asset.Speed, Lobbed: true,
            skills.ProjectileContactCells(asset.Id) ?? 1)
        {
            AreaRadius = 6 * monster.Effects.AreaScaleFactor,
        };
        var forward = GroundSlamWave.Direction(origin, aim);
        var release = (X: origin.X + (int)Math.Round(forward.X * 6.8 + forward.Y * .7),
            Y: origin.Y + (int)Math.Round(forward.Y * 6.8 - forward.X * .7));
        double heading = Math.Atan2(forward.Y, forward.X);
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);

        for (int wave = 0; wave < Releases.Length; wave++)
        {
            double fireAt = start + seconds * Releases[wave] / NativeSeconds;
            if (!await WaitMonsterActionTime(player, id, monster, action, fireAt)) return;
            session.Advance();
            for (int arrow = 0; arrow < 3; arrow++)
            {
                double angle = heading + (arrow + (wave & 1) * .5) * Math.Tau / 3;
                double radius = 4 + 4 * wave;
                var at = (X: aim.X + (int)Math.Round(radius * Math.Cos(angle)), Y: aim.Y + (int)Math.Round(radius * Math.Sin(angle)));
                if (player.Barrier.Contains(at) || !player.Layout.WalkableFor(at.X, at.Y, 0)) continue;
                double flight = Math.Max(.1, start + seconds * LandBeat / NativeSeconds + wave * .09 - AreaTime(player));
                session.Schedule(session.Runtime.Now, Current, () =>
                {
                    var use = MonsterProjectileUse(session, id, monster, attack, projectile, action,
                        orderedAim: at, sequence: sequence, releasedFrom: release);
                    return use with
                    {
                        Profile = use.Profile with { Count = 1, Speed = Math.Max(.1, use.Profile.Range / flight) },
                    };
                });
            }
        }
    }
}

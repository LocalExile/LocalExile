using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;
using static Game;

static class KaruiAxeMortars
{
    const int Mortar = 4480;

    internal static void Release(Player player, uint id, SpawnedMonster monster, int action, ushort sequence,
        bool first, (int X, int Y) origin, (int X, int Y) actorAt, (int X, int Y) aim)
    {
        var trigger = ClientTables.TableOrNull("GeometryTrigger")?.Row(first ? 13 : 272);
        var mortar = ClientTables.TableOrNull("MonsterMortar")?.Row(82);
        if (trigger?.Int("GrantedEffect") != Mortar || mortar?.Int("Id") != 82 || monster.Variety is not { } variety
            || ClientTables.TableOrNull("Projectiles")?.Row(mortar?.Int("Projectile") ?? -1) is not { } asset
            || asset.TextOrNull("Id") is not { } metadata) return;

        var session = ProjectilesFor(player);
        if (!session.Active) return;
        var instance = player.Instance;
        bool Current() => session.Active && ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, monster);
        var profile = new SkillCatalog.MonsterProjectileInfo(metadata, asset.Int("ProjectileSpeed"), true, asset.Int("CollisionRadius"))
        {
            AreaRadius = (mortar?.Int("__col10") ?? 10) * monster.Effects.AreaScaleFactor,
        };
        var attack = BossKits.AttackFor(player, variety, monster.Level, Mortar, 0);
        int fire = GolemData.Skill(SkillsFor(player), Mortar, monster.Level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        attack = attack with
        {
            Effect = Mortar, Ranged = true, Projectile = profile,
            Damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, fire)).Round(),
        };

        session.Advance();
        long now = session.Runtime.Now;
        var direction = GroundSlamWave.Direction(actorAt, aim);
        double angle = Math.Atan2(direction.Y, direction.X) + (trigger?.Int("__col12") ?? 0) * Math.PI / 180;
        double spread = (trigger?.Int("__col9") ?? 45) * Math.PI / 180;
        double min = trigger?.Int("__col8") ?? 35, max = trigger?.Int("__col7") ?? 60;
        double period = (trigger?.Int("__col4") ?? 200) / 1000d;
        int count = Math.Clamp(trigger?.Int("__col3") ?? 3, 1, 8);
        for (int i = 0; i < count; i++)
        {
            double fraction = (i + .5) / count;
            double heading = angle + (fraction - .5) * spread;
            double distance = min + fraction * (max - min);
            var point = (X: origin.X + (int)Math.Round(distance * Math.Cos(heading)),
                Y: origin.Y + (int)Math.Round(distance * Math.Sin(heading)));
            if (!player.Layout.WalkableFor(point.X, point.Y, 0) || player.Barrier.Contains(point)) continue;
            session.Schedule(now + ProjectileRuntime.Time(i * period), Current,
                () => MonsterProjectileUse(session, id, monster, attack, profile, action, orderedAim: point,
                    sequence: sequence, releasedFrom: origin));
        }
    }
}

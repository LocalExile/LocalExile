using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class HarvestChieftainStrike
{
    const int Cast = 10178, Contact = 7117, Mortar = 4514;

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8543 && effect is Cast or Contact or Mortar;

    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8543 && effect == Cast;

    internal static MonsterKitSkill? Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var catalog = SkillsFor(player);
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Stationary = true, Use = null,
        };
        if (effect == Cast)
            return new(effect, attack with { Range = 16, Seconds = catalog.CastTimeMs(effect) / 1000d, Damage = DamagePacket.Empty }, 4);
        if (effect == Mortar)
        {
            if (catalog.MonsterProjectile(Mortar) is not { } shot) return null;
            var mortar = new MonsterKitSkill(effect, attack with
            {
                Range = 40, Ranged = true,
                Projectile = shot with
                {
                    Lobbed = true, Count = 1, AreaRadius = 10,
                    LandingArt = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/thorn/Chieftain/moltenchunk_impact.ao",
                },
            }, 0);
            return mortar with { ContinuationOnly = true };
        }
        int fire = GolemData.Skill(catalog, Contact, level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        return new MonsterKitSkill(effect, attack with
        {
            Damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, fire)),
            AreaHitsAllPlayers = true, AreaRadius = 10,
        }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var contact = monster.Kit.FirstOrDefault(skill => skill.Effect == Contact)?.Attack;
        var payload = monster.Kit.FirstOrDefault(skill => skill.Effect == Mortar)?.Attack;
        var trigger = ClientTables.TableOrNull("GeometryTrigger")?.Row(167);
        if (contact is null || payload?.Projectile is not { } shot || trigger is not { } row
            || row.Int("GrantedEffect") != Mortar) return;

        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * (.583083 / 1.5))) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        var point = ((int)Math.Round(origin.X + direction.X * 6), (int)Math.Round(origin.Y + direction.Y * 6));
        if (!await SendMonsterAction(player, id, monster, action, () => InstanceProtocol.InstantAction(id, contact.SkillId,
            origin.X, origin.Y, point, targetObjectId: 0, sequence: sequence, triggered: true))) return;
        double radius = contact.AreaRadius * monster.Effects.AreaScaleFactor;
        await MonsterAreaHit(player, id, monster, contact, action, point, radius, sequence);

        double heading = Math.Atan2(direction.Y, direction.X);
        int count = Math.Clamp(row.Int("__col5"), 1, 8);
        double outer = row.Int("__col7"), inner = row.Int("__col8");
        for (int index = 0; index < count; ++index)
        {
            double angle = heading + (-30 + 60 * (index + .5) / count) * Math.PI / 180;
            double distance = (index & 1) == 0 ? outer : (inner + outer) / 2;
            var landing = (point.Item1 + (int)Math.Round(Math.Cos(angle) * distance),
                point.Item2 + (int)Math.Round(Math.Sin(angle) * distance));
            if (player.Barrier.Contains(landing)) continue;
            LaunchMonsterProjectile(player, id, monster, payload, shot, action, orderedAim: landing,
                sequence: sequence, releasedFrom: point);
        }
    }
}

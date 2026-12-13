using GameServer.Core;
using GameServer.Core.World;
using static Game;

internal static class HarvestSpikebackBarrage
{
    const int Cast = 10174, Spike = 11204;
    const double FirstContact = .389999;

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8546 && effect is Cast or Spike;

    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8546 && effect == Cast;

    internal static MonsterKitSkill? Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var catalog = SkillsFor(player);
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Use = null, Ranged = true,
        };
        if (effect == Cast)
            return new(effect, attack with
            {
                Damage = DamagePacket.Empty, Seconds = catalog.CastTimeMs(effect) / 1000d, Range = 70, Stationary = true,
            }, MonsterKits.NativeCooldown(player, effect, level));
        if (catalog.MonsterProjectile(effect) is not { } projectile) return null;
        return new MonsterKitSkill(effect, attack with
        {
            Projectile = projectile with
            {
                Count = 1, Lobbed = true, Variation = 0, AreaRadius = 7,
                LandingArt = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/thorn/Spiker/spiker_projectile_impact.ao",
            },
        }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var impact = monster.Kit.FirstOrDefault(skill => skill.Effect == Spike)?.Attack;
        var rule = ClientTables.TableOrNull("GeometryTrigger")?.Row(161);
        if (impact?.Projectile is not { } projectile || rule is not { } trigger || trigger.Int("GrantedEffect") != Spike) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        double heading = Math.Atan2(direction.Y, direction.X);
        double halfAngle = trigger.Int("__col10") * .5;
        double step = trigger.Int("__col8"), outer = trigger.Int("__col7");
        double interval = trigger.Int("__col4") / 1000d;
        int waves = Math.Clamp(trigger.Int("__col5"), 1, 8);
        int rays = Math.Clamp(trigger.Int("__col11"), 1, 6);
        double range = Math.Clamp(ArenaHazards.Distance(origin, aim), step, outer);
        for (int wave = 0; wave < waves; ++wave)
        {
            double time = start + seconds * (FirstContact + wave * interval);
            if (!await WaitMonsterActionTime(player, id, monster, action, time)) return;
            double distance = Math.Clamp(range + (wave - (waves - 1) / 2d) * step, step, outer);
            for (int ray = 0; ray < rays; ++ray)
            {
                double angle = heading + (2 * (ray + .5) / rays - 1) * halfAngle * Math.PI / 180;
                var at = (origin.X + (int)Math.Round(Math.Cos(angle) * distance),
                    origin.Y + (int)Math.Round(Math.Sin(angle) * distance));
                if (!player.Barrier.Contains(at))
                    LaunchMonsterProjectile(player, id, monster, impact, projectile, action, orderedAim: at, sequence: sequence);
            }
        }
    }
}

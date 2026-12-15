using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

static class AukunaFlickerThrust
{
    const int Effect = 10007;
    static readonly uint Teleports = Stat.Of("flicker_thrust_number_of_teleports");

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7754 && effect == Effect;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        var attack = BossKits.AttackFor(player, variety, level, Effect, skill);
        var stats = GolemData.Skill(SkillsFor(player), Effect, level).Stats;
        return attack with
        {
            Effect = Effect, Stationary = true, Range = 26, AreaRadius = 6, AreaHitsAllPlayers = true,
            BlindChance = stats.GetValueOrDefault(Stat.GlobalChanceToBlindOnHitPct)
        };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        int action, double start, double seconds, ushort sequence)
    {
        var stats = GolemData.Skill(SkillsFor(player), Effect, boss.Level).Stats;
        int count = Math.Clamp(stats.GetValueOrDefault(Teleports, 5), 1, 12);
        for (int strike = 0; strike < count; strike++)
        {
            double segment = seconds / count;
            double jumpAt = start + segment * (strike + .35);
            if (!await WaitMonsterActionTime(player, id, boss, action, jumpAt)) return;
            var center = (X: 0, Y: 0);
            if (!await SendMonsterAction(player, id, boss, action, () =>
            {
                double now = AreaTime(player);
                var aim = player.Walk.Position(now);
                var from = boss.Walk.Position(now);
                double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X) + (strike % 2 == 0 ? Math.PI / 2 : -Math.PI / 2);
                var desired = (X: aim.X + (int)Math.Round(8 * Math.Cos(angle)),
                    Y: aim.Y + (int)Math.Round(8 * Math.Sin(angle)));
                desired = ArenaHazards.Toward(from, desired, attack.Range);
                var landing = CampaignBossHelpers.WalkableNear(player, desired);
                if (Dist(from, landing) > attack.Range + .71 || player.Barrier.Contains(landing)
                    || !player.Layout.WalkableFor(landing.X, landing.Y, Math.Max(0, LivingCollision.Size(boss))))
                    landing = from;
                center = ArenaHazards.Toward(landing, aim, 5);
                boss.Walk.Teleport(landing.X, landing.Y, now);
                return InstanceProtocol.Teleport(id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ);
            })) return;
            if (!await WaitMonsterActionTime(player, id, boss, action, start + segment * (strike + .82))) return;
            await MonsterAreaHit(player, id, boss, attack, action, center,
                attack.AreaRadius * boss.Effects.AreaScaleFactor, sequence);
        }
    }
}

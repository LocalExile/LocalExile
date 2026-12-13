using GameServer.Core;
using GameServer.Core.World;
using static Game;

internal static class HarvestVultureSwarm
{
    internal const int Cast = 10177;
    const int Parasite = 3551, Caustic = 5706;
    const double Release = .41737 / 1.333;

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8593 && effect is Cast or Parasite or Caustic;

    internal static MonsterKitSkill Build(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var attack = BossKits.AttackFor(player, variety, level, Cast, 0x4000) with
        {
            Effect = Cast, Use = null, Damage = DamagePacket.Empty, Spell = true, Ranged = true,
            Seconds = SkillsFor(player).CastTimeMs(Cast) / 1000d, Range = 60,
        };
        return new(Cast, attack, MonsterKits.NativeCooldown(player, Cast, level));
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action,
        (int X, int Y) from, (int X, int Y) aim, double start, double seconds)
    {
        var skills = SkillsFor(player);
        var geometry = ClientTables.TableOrNull("GeometryTrigger")?.Row(166);
        if (geometry is not { } ring || ring.Int("GrantedEffect") != Parasite
            || MonsterSummonOf(skills, Parasite, monster.Level) is not { } summon) return;

        var ground = GolemData.Skill(skills, Caustic, monster.Level).Stats;
        int variation = ground.GetValueOrDefault(Stat.GroundCausticArtVariation);
        if (GroundKindOf("CausticCloud", variation) is not { } kind) return;
        int damage = ground.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute);
        double radius = kind.ArtCells * (1 + ground.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
        double lifetime = ground.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        var stats = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = damage };
        Task GroundAt(uint _, (int X, int Y) at) => MonsterActionCurrent(player, id, monster, action)
            ? PlaceHostileGround(player, id, kind, stats, at, radius, lifetime) : Task.CompletedTask;

        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * Release)) return;
        var direction = GroundSlamWave.Direction(from, aim);
        double angle = Math.Atan2(direction.Y, direction.X);
        int count = Math.Clamp(ring.Int("__col11"), 1, 20);
        int reach = ring.Int("__col7");
        var recipe = summon with { Count = 1 };
        for (int point = 0; point < count; ++point)
        {
            if (!MonsterActionCurrent(player, id, monster, action)) return;
            double heading = angle + Math.Tau * point / count;
            var at = (from.X + (int)Math.Round(Math.Cos(heading) * reach),
                from.Y + (int)Math.Round(Math.Sin(heading) * reach));
            if (player.Layout.WalkableFor(at.Item1, at.Item2, 0) && !player.Barrier.Contains(at))
                await MonsterSummon(player, id, monster, recipe, at, onSpawn: GroundAt);
        }
    }
}

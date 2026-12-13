using GameServer.Core;
using GameServer.Core.World;
using static Game;

internal static class HarvestHoundBreath
{
    const int Cast = 8155, Left = 10438, Right = 10439;
    const double ClipTime = 2.7, Release = .654108, WaveSeconds = .4, WaveStep = .05;
    static readonly double[] WaveTimes = [.010, .125, .250, .375, .500, .625, .750, .875, 1, 1.125, 1.250, 1.375, 1.490];
    static readonly int[] RightSweep = [30, 15, 0, -15, -30, -15, 0, 15, 30, 15, 0, -15, -30];

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8538 && effect is Cast or Left or Right;

    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8538 && effect == Cast;

    internal static MonsterKitSkill Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect, Use = null };
        if (effect == Cast)
            return new(effect, attack with { Seconds = ClipTime, Range = 32, Damage = DamagePacket.Empty, Ranged = true }, 6);
        var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
        return new MonsterKitSkill(effect, attack with
        {
            Spell = true, Ranged = true,
            Damage = DamagePacket.Of(DamageType.Fire, min, max).Scale(GolemData.Skill(SkillsFor(player), effect, level).Multiplier),
        }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double seconds)
    {
        if (player.Instance is not { } instance) return;
        double release = start + seconds * Release / ClipTime;
        if (!await WaitMonsterActionTime(player, id, monster, action, release)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);
        var direction = GroundSlamWave.Direction(origin, aim);
        double heading = Math.Atan2(direction.Y, direction.X);
        var visuals = new List<CampaignBossHelpers.TimedEffect>();
        var waves = new List<Task>();
        try
        {
            foreach (var (effect, sign, rowNumber, lateral) in new[] { (Left, -1, 30, -2.2), (Right, 1, 31, 2.5) })
            {
                var hit = monster.Kit.FirstOrDefault(skill => skill.Effect == effect)?.Attack;
                var rule = ClientTables.TableOrNull("EffectDrivenSkill")?.Row(rowNumber);
                int animated = rule?.Ints("Animation").FirstOrDefault() ?? 0;
                if (hit is null || rule is not { } shape || animated <= 0
                    || ClientTables.TableOrNull("MiscAnimated")?.Row(animated)?.TextOrNull("AOFile") is not { } art)
                    continue;

                var from = (X: (int)Math.Round(origin.X + direction.X * 4.5 - direction.Y * lateral),
                    Y: (int)Math.Round(origin.Y + direction.Y * 4.5 + direction.X * lateral));
                double facing = heading + shape.Int("__col12") * Math.PI / 180;
                double range = shape.Int("__col18") * monster.Effects.AreaScaleFactor;
                await CampaignBossHelpers.SpawnTimedEffect(player, visuals, from, art,
                    release + WaveTimes[^1] + WaveSeconds, rotation: (float)facing);
                waves.Add(Sweep(hit, from, facing, range, sign));
            }
            await Task.WhenAll(waves);
        }
        finally
        {
            var viewer = instance.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(peer =>
                ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea);
            if (viewer is not null) await CampaignBossHelpers.ClearAllEffects(viewer, visuals);
        }

        async Task Sweep(MonsterAttack hit, (int X, int Y) from, double facing, double range, int sign)
        {
            var lastHits = new Dictionary<uint, double>();
            var samples = WaveTimes.SelectMany((offset, wave) => Enumerable.Range(1, 8)
                .Select(step => (At: release + offset + step * WaveStep, Wave: wave, Step: step)))
                .OrderBy(sample => sample.At);
            foreach (var sample in samples)
            {
                if (!await WaitMonsterActionTime(player, id, monster, action, sample.At)) return;
                double angle = facing + sign * RightSweep[sample.Wave] * Math.PI / 180;
                var cone = (Math.Cos(angle), Math.Sin(angle));
                double near = range * (sample.Step - 1) * WaveStep / WaveSeconds;
                double far = range * sample.Step * WaveStep / WaveSeconds;
                bool Inside((int X, int Y) point) => ArenaHazards.Distance(from, point) >= near
                    && GroundSlamWave.Covers(cone, from, point, 15, far);
                foreach (var peer in instance.PlayersExcept(player.Id).Prepend(player))
                    if (ReferenceEquals(peer.Instance, instance))
                        await ArenaHazards.Hit(peer, id, monster, hit, Inside, Current,
                            1, true, true, target =>
                            {
                                if (sample.At < lastHits.GetValueOrDefault(target)) return false;
                                lastHits[target] = sample.At + WaveSeconds;
                                return true;
                            });
            }
        }
    }
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int ExpeditionBallCast = 12091, ExpeditionBallBlast = 12095;

    internal static bool IsExpeditionBalls(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 9283 && effect == ExpeditionBallCast;

    internal static bool IsExpeditionBallChild(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 9283 && effect is >= 12092 and <= ExpeditionBallBlast;

    internal static MonsterAttack BuildExpeditionBalls(SkillCatalog catalog, MonsterAttack attack) => attack with
    {
        Effect = ExpeditionBallCast, Range = 55, Ranged = true, Spell = true, StationaryAttack = true,
        Projectile = null, Seconds = catalog.CastTimeMs(ExpeditionBallCast) / 1000d,
    };

    static async Task RunExpeditionBalls(Player player, uint id, SpawnedMonster monster, int action,
        double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (monster.Variety is not { } variety || ClientTables.TableOrNull("GeometryTrigger")?.Row(262) is not { } scatter
            || ClientTables.TableOrNull("GeometryAttack")?.Row(776) is not { } blast
            || ClientTables.TableOrNull("ExecuteGEAL")?.Row(116) is not { } selector
            || ClientTables.TableOrNull("MiscObjects")?.Row(566)?.TextOrNull("EffectVirtualPath") is not { } path
            || QuestObjectTypes.Find(path) is not { } type || !QuestObject.CanSerialize(type.Components)
            || QuestObject.TransitionableIndex(type.Components) is not (>= 0 and var component)) return;

        var instance = player.Instance;
        var balls = new List<(uint Id, (int X, int Y) At)>();
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);
        bool cleanupScheduled = false;
        try
        {
            double lay = start + seconds * (.494714 / 3.2);
            double wave = start + seconds * (2.713620 / 3.2);
            int count = Math.Max(1, scatter.Int("__col11"));
            var target = ArenaHazards.Toward(origin, aim, scatter.Int("__col7"));
            double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
            for (int i = 0; i < count; i++)
            {
                if (!await WaitMonsterActionTime(player, id, monster, action, lay + i * scatter.Int("__col4") / 1000d)) return;
                double angle = facing + (i / (double)Math.Max(1, count - 1) - .5) * scatter.Int("__col9") * Math.PI / 180;
                double distance = Dist(origin, target) + (i % 2 == 0 ? -1 : 1) * scatter.Int("__col3");
                var at = CampaignBossHelpers.WalkableNear(player, (origin.X + (int)Math.Round(Math.Cos(angle) * distance),
                    origin.Y + (int)Math.Round(Math.Sin(angle) * distance)));
                if (balls.Any(ball => ball.At == at)) continue;
                uint objectId = player.TakeObjectId();
                var obj = new QuestObject(at.X, at.Y, type.Components, TransitionState: 1);
                if (await SendWorldCreate(player, objectId, InstanceEntities.CreateObject(objectId,
                    InstanceEntities.ObjectTypeHash(path), obj.Blob()), null))
                    balls.Add((objectId, at));
            }

            if (!await WaitMonsterActionTime(player, id, monster, action, wave)) return;
            var waveAt = MonsterCombos.ComputeEventOrigin(origin, new(-11.1774f, -31.1503f, -65.2072f), facing);
            var armed = balls.Where(ball => Dist(ball.At, waveAt) <= selector.Int("__col5"))
                .OrderBy(ball => Dist(ball.At, waveAt)).Take(selector.Int("__col8")).ToArray();
            foreach (var ball in armed)
                await SendWorldRecord(player, ball.Id, InstanceEntities.TransitionableUpdate(ball.Id, (byte)component, 2), null, Current);

            var raw = BossKits.AttackFor(player, variety, monster.Level, ExpeditionBallBlast, 0);
            var stats = GolemData.Skill(SkillsFor(player), ExpeditionBallBlast, monster.Level).Stats;
            var hit = raw with
            {
                Effect = ExpeditionBallBlast, Spell = true, Ranged = true,
                Damage = monster.Effects.Hit(raw.Damage, monster.Level, raw.SkillPhysicalToCold),
                BlindChance = stats.GetValueOrDefault(Stat.GlobalChanceToBlindOnHitPct),
            };
            double radius = blast.Int("__col6") * monster.Effects.AreaScaleFactor;
            bool BallsLive() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, monster) && !monster.Dead;
            // The volatile's pulse clip makes eight contacts, half a second apart, after the transition.
            for (int pulse = 0; pulse < 8 && armed.Length != 0; pulse++)
                SendAfter(player, pulse * .5, async () =>
                {
                    if (!BallsLive()) return;
                    foreach (var ball in armed)
                        foreach (var peer in player.Frames.Players())
                            if (ReferenceEquals(peer.Instance, instance))
                                await ArenaHazards.Hit(peer, id, monster, hit, p => Dist(p, ball.At) <= radius, BallsLive);
                });
            SendAfter(player, armed.Length == 0 ? 0 : 4, async () =>
            {
                if (!ReferenceEquals(player.Instance, instance)) return;
                foreach (var ball in balls)
                    await SendWorldRecord(player, ball.Id, InstanceEntities.TransitionableUpdate(ball.Id, (byte)component, 3), null);
                SendAfter(player, .5, RemoveBalls);
            });
            cleanupScheduled = true;
        }
        finally
        {
            if (!cleanupScheduled) await RemoveBalls();
        }

        async Task RemoveBalls()
        {
            if (!ReferenceEquals(player.Instance, instance)) return;
            foreach (var ball in balls)
                await SendWorldRemoval(player, ball.Id, null);
        }
    }
}

using GameServer.Core;

public static partial class Game
{
    internal const int ExpeditionRain = 12039, ExpeditionArrowFall = 12042, ExpeditionRainCircle = 12046;

    internal static MonsterAttack BuildExpeditionRain(SkillCatalog catalog, MonsterAttack attack) => attack with
    {
        Effect = ExpeditionRain, Range = 55, Ranged = true, StationaryAttack = true, Projectile = null,
        Seconds = catalog.CastTimeMs(ExpeditionRain) / 1000d,
    };

    static async Task RunExpeditionRain(Player player, uint id, SpawnedMonster m, int action, ushort sequence,
        double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (m.Variety is not { } variety || ClientTables.TableOrNull("GeometryTrigger")?.Row(259) is not { } trigger
            || ClientTables.TableOrNull("MiscAnimated") is not { } art
            || art.Row(trigger.Ints("GroundMarker").FirstOrDefault())?.TextOrNull("AOFile") is not { } warning)
            return;
        if (!await WaitMonsterActionTime(player, id, m, action, start + seconds * (.933 / 2))) return;
        double warningTime = trigger.Int("__col26") / 1000d;
        var center = player.Layout.Near(ArenaHazards.Toward(origin, aim, trigger.Int("__col7")));
        var area = player.Area;
        var warningObjects = new List<CampaignBossHelpers.TimedEffect>();
        await CampaignBossHelpers.SpawnTimedEffect(player, warningObjects, center, warning, AreaTime(player) + warningTime);

        MonsterAttack Payload(int effect, int radius)
        {
            var hit = BossKits.AttackFor(player, variety, m.Level, effect, 0);
            return hit with
            {
                Effect = effect, Ranged = true, AreaRadius = radius * m.Effects.AreaScaleFactor,
                Damage = m.Effects.Hit(hit.Damage, m.Level, hit.SkillPhysicalToCold),
                MaimChance = GolemData.Skill(SkillsFor(player), effect, m.Level).Stats.GetValueOrDefault(Stat.MaimOnHitPct),
            };
        }
        var circle = Payload(ExpeditionRainCircle, 15);
        var arrow = Payload(ExpeditionArrowFall, 7);
        var circleStrike = new MonsterDelayedStrike(1.100, art.Row(5652)?.TextOrNull("AOFile"), null, 0, false);
        var arrowStrike = new MonsterDelayedStrike(.2273, art.Row(5805)?.TextOrNull("AOFile"), null, 0, false);
        int count = Math.Clamp(trigger.Int("__col11"), 1, 24);
        double scatter = trigger.Int("__col3") * m.Effects.AreaScaleFactor;
        double interval = trigger.Int("__col4") / 1000d / Math.Max(count - 1, 1);
        SendAfter(player, warningTime, async () =>
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) return;
            await CampaignBossHelpers.ClearAllEffects(player, warningObjects);
            if (!MonsterPresent(player, id, m) || m.Dead) return;
            await PlaceMonsterMarker(player, id, m, circle, circleStrike, center);
            for (int i = 0; i < count; i++)
            {
                double angle = (sequence / 65536d + i / (double)count) * Math.Tau;
                var at = (X: center.X + (int)Math.Round(Math.Cos(angle) * scatter),
                    Y: center.Y + (int)Math.Round(Math.Sin(angle) * scatter));
                if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
                SendAfter(player, i * interval, () => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, m) && !m.Dead
                    ? PlaceMonsterMarker(player, id, m, arrow, arrowStrike, at) : Task.CompletedTask);
            }
        });
    }
}

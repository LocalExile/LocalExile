using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MineBatRain = 5263;
    const int MineBatAmbush = 5264, RainBat = 4147;

    static void ArmMineBatRain(Player player, uint parentId, SpawnedMonster boss, (int X, int Y) aim)
    {
        var native = GolemData.Skill(SkillsFor(player), MineBatRain, boss.Level).Stats;
        int count = native.GetValueOrDefault(Stat.NumberOfMonstersToSummon);
        if (count <= 0 || native.GetValueOrDefault(Stat.AlternateMinion) != 1
            || Monsters.Find(RainBat.ToString()) is not { Supported: true } variety)
            return;
        var area = player.Area;
        var frames = player.Frames;
        double bearing = AreaRng(player).NextDouble() * Math.Tau;
        var used = new HashSet<(int X, int Y)>();
        for (int i = 0; i < count; i++)
        {
            double angle = bearing + i * Math.Tau / count;
            var expected = (X: aim.X + (int)Math.Round(12 * Math.Cos(angle)),
                Y: aim.Y + (int)Math.Round(12 * Math.Sin(angle)));
            var spot = CampaignBossHelpers.WalkableNear(player, expected);
            if (player.Barrier.Contains(spot) || !used.Add(spot))
            {
                var replacement = ClientPathfinder.Line(expected, aim)
                    .Where(at => !player.Barrier.Contains(at) && player.Layout.WalkableFor(at.X, at.Y, 0))
                    .Where(at => !used.Contains(at)).Select(at => ((int X, int Y)?)at).FirstOrDefault();
                if (replacement is not { } available) continue;
                spot = available;
                used.Add(spot);
            }
            var landing = spot;
            long delay = AreaDelayFrames(.15 + i * .12);
            InArea(player, a => a.Timers.After(a.Frame, delay, _ =>
            {
                if (!CurrentGameWork) return;
                var driver = frames.Players().FirstOrDefault(peer => ReferenceEquals(peer.Area, area)
                    && MonsterSummonerCurrentLocked(peer, parentId, boss));
                if (driver is not null)
                    ProjectilesFor(driver).Enqueue(() => LandRainBat(driver, parentId, boss, variety, landing));
            }, source: CombatLifetime));
        }
    }

    static async Task LandRainBat(Player player, uint parentId, SpawnedMonster boss, MonsterCatalog.Variety variety,
        (int X, int Y) at)
    {
        if (!MonsterSummonerCurrentLocked(player, parentId, boss) || player.Barrier.Contains(at)) return;
        var catalog = SkillsFor(player);
        double dropSeconds = catalog.CastTimeMs(MineBatAmbush) / 1000d;
        var drop = BossKits.AttackFor(player, variety, boss.Level, MineBatAmbush, 0x4000) with
        { Effect = MineBatAmbush, Seconds = dropSeconds };
        var recipe = new SkillCatalog.MonsterSummonInfo(RainBat, 1, 0, true, 0, 0) { DiesWithParent = true };
        SpawnedMonster? bat = null;
        uint id = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, alone: true,
            placement: MonsterPlacement.Established, extraKit: [new(MineBatAmbush, drop, 0) { ContinuationOnly = true }],
            ownedAdmission: () => MonsterSummonerCurrentLocked(player, parentId, boss),
            owned: (_, child) =>
            {
                bat = child;
                child.BusyUntil = AreaTime(player) + dropSeconds;
                RegisterMonsterSummonLocked(child, parentId, boss, recipe);
            });
        if (id == 0 || bat is not { } spawned || spawned.Kit.FirstOrDefault(x => x.Effect == MineBatAmbush) is not { } entry)
            return;
        ushort sequence = player.NextActionSequence();
        await SendMonsterAction(player, id, spawned, spawned.ActionGeneration, () =>
            InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, entry.Attack.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: 0));
    }
}

using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class DistantMemory
{
    internal const string Area = "Synthesis_MapGuardian1";
    internal const int MinionPhase = 8016;
    const int Guardian = 7582, Drone = 7651;
    const string ShieldKey = "Synthete minion phase";
    const double ShieldDuration = 25;
    static readonly IReadOnlyDictionary<uint, int> ShieldStats = new Dictionary<uint, int>
    {
        [Stat.BaseDamageTakenPlusPct] = -90,
    };
    static readonly RuleTable<SpawnedMonster, Wave> Waves = new();

    sealed class Wave { public bool Starting = true; }

    internal static bool IsPhaseEffect(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == Guardian && effect == MinionPhase;

    internal static bool IsShielded(SpawnedMonster boss) =>
        boss.Variety?.Row == Guardian && boss.TemporaryStats.ContainsKey(ShieldKey);

    internal static MonsterAttack PhaseAttack(Player player, MonsterCatalog.Variety variety, MonsterAttack attack, int effect)
    {
        var catalog = SkillsFor(player);
        return attack with
        {
            Damage = DamagePacket.Empty,
            Seconds = catalog.CastTimeMs(effect) / 1000d,
            Range = variety.AggroRange,
            CannotBeStunnedDuringAction = true,
            Use = new(MonsterSkillShape.Self, 0, 0, ShieldStats),
        };
    }

    internal static async Task BeginWave(Player player, uint id, SpawnedMonster boss)
    {
        if (!MonsterSummonerCurrentLocked(player, id, boss) || Waves.TryGetValue(boss, out _)
            || boss.TemporaryStats.ContainsKey(ShieldKey)
            || Monsters.Find(Drone.ToString()) is not { Supported: true } variety) return;
        var wave = new Wave();
        Waves.AddOrUpdate(boss, wave);
        boss.ScriptHeld = true;
        boss.BusyUntil = double.PositiveInfinity;
        boss.ActionGeneration++;
        boss.SetTemporaryStats(ShieldKey, ShieldStats);
        var area = player.Area;
        bool Current() => ReferenceEquals(area, player.Area) && MonsterSummonerCurrentLocked(player, id, boss);
        double now = AreaTime(player);
        var center = boss.Walk.Position(now);
        try
        {
            await SetMonsterStateAsync(player, id, boss, "minion_phase", 1);
            const int count = 4;
            var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, count, 0, NoRewards: true, 0, 0)
            {
                DiesWithParent = true,
                DiesWhenParentDeleted = true,
            };
            for (int i = 0; i < count && Current(); i++)
            {
                var point = CampaignBossHelpers.RingSpot(player, center, i * Math.Tau / count, 15);
                await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, point.X, point.Y, log: false,
                    ownedAdmission: Current, extraKit: BossKits.SummonKit(player, variety, boss.Level),
                    owned: (_, child) =>
                    {
                        RegisterMonsterSummonLocked(child, id, boss, summon);
                        child.ExpiresAt = now + ShieldDuration;
                    });
            }
        }
        finally { wave.Starting = false; }
    }

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea
            || player.Paused || !IsMonsterRunner(player)) return;
        foreach (var (id, boss) in player.Area.Monsters.ToArray())
        {
            if (boss.Variety?.Row != Guardian || !boss.TemporaryStats.ContainsKey(ShieldKey)) continue;
            if (Waves.TryGetValue(boss, out var wave) && wave.Starting) continue;
            if (!boss.Dead && player.Area.Monsters.Values.Any(m => m.SummonerId == id
                && m.Variety?.Row == Drone && !m.Dead && m.Life > 0))
            {
                boss.ScriptHeld = true;
                boss.BusyUntil = double.PositiveInfinity;
                continue;
            }
            boss.ScriptHeld = false;
            boss.BusyUntil = AreaTime(player);
            boss.RemoveTemporaryStats(ShieldKey);
            Waves.Remove(boss);
            if (!boss.Dead)
                await SetMonsterStateAsync(player, id, boss, "minion_phase", 0);
        }
    }
}

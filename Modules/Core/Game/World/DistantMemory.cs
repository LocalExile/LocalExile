using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class DistantMemory
{
    const int MinionPhase = 8016, GolemPhase = 8017, Drone = 7651;
    const string ShieldKey = "Synthete minion phase";
    const string ShieldArt = "Metadata/Effects/Spells/monsters_effects/League_Synthesis/guardians_fx/mitigation_shield/shield.ao";
    const double ShieldDuration = 25;
    static readonly IReadOnlyDictionary<uint, int> ShieldStats = new Dictionary<uint, int>
    {
        [Stat.BaseDamageTakenPlusPct] = -90,
    };
    static readonly RuleTable<SpawnedMonster, Wave> Waves = new();

    internal static readonly string[] Areas = ["Synthesis_MapGuardian1", "Synthesis_MapGuardian2",
        "Synthesis_MapGuardian3", "Synthesis_MapGuardian4"];
    internal readonly record struct Phase(int Action, int Summon, bool HasShieldState);
    sealed class Wave
    {
        public bool Starting = true;
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
    }

    internal static Phase? PhaseFor(string area, int variety)
    {
        int index = Array.IndexOf(Areas, area);
        if (index < 0 || variety != 7582 + index * 4) return null;
        // The Rewritten guardian has its own golem-phase action and no minion_phase state.
        return index == 3 ? new(GolemPhase, 7580, false) : new(MinionPhase, Drone, true);
    }

    internal static bool IsPhaseEffect(MonsterCatalog.Variety variety, int effect) =>
        effect == (variety.Row switch { 7582 or 7586 or 7590 => MinionPhase, 7594 => GolemPhase, _ => -1 });

    internal const string QuicksandKind = "SynthesisQuicksand";
    internal const string QuicksandStartArt = "Metadata/Effects/Spells/monsters_effects/League_Synthesis/bosses/all_voidsand_start.ao";
    internal const ushort QuicksandBuff = 946;

    internal static bool IsQuicksandEffect(MonsterCatalog.Variety variety, int effect) =>
        effect == (variety.Row switch { 7582 or 7586 or 7590 => 8828, 7594 => 8829, _ => -1 });

    internal static MonsterAttack QuicksandAttack(Player player, MonsterCatalog.Variety variety, byte level, MonsterAttack attack, int effect)
    {
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double radius = SkillArea.Radius(23, Get, spell: true);
        var ground = new MonsterGroundSpec(QuicksandKind, Get(Stat.GroundQuicksandArtVariation),
            new Dictionary<uint, int>
            {
                [Stat.BaseMovementVelocityPlusPct] = -38,
                [Stat.BasePhysicalDamageTakenPerMinute] = Get(Stat.BasePhysicalDamageToDealPerMinute),
            }, radius, double.PositiveInfinity);
        return attack with
        {
            Damage = DamagePacket.Empty,
            Seconds = catalog.CastTimeMs(effect) / 1000d,
            Range = variety.AggroRange,
            Spell = true,
            Ranged = true,
            Projectile = null,
            AreaRadius = radius,
            // The pre-ground visual is the effect of the paired 10613 row.
            Strike = new(catalog.CastTimeMs(10613) / 1000d, QuicksandStartArt, null, 0, StrikesTogether: false),
            Ground = ground,
        };
    }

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

    internal static async Task BeginWave(Player player, uint id, SpawnedMonster boss, Phase phase)
    {
        if (!MonsterSummonerCurrentLocked(player, id, boss) || Waves.TryGetValue(boss, out _)
            || Monsters.Find(phase.Summon.ToString()) is not { Supported: true } variety) return;
        var wave = new Wave();
        Waves.AddOrUpdate(boss, wave);
        boss.ScriptHeld = true;
        boss.SetTemporaryStats(ShieldKey, ShieldStats);
        var area = player.Area;
        bool Current() => ReferenceEquals(area, player.Area) && MonsterSummonerCurrentLocked(player, id, boss);
        double now = AreaTime(player);
        var center = boss.Walk.Position(now);
        try
        {
            if (phase.HasShieldState)
                await SetMonsterStateAsync(player, id, boss, "minion_phase", 1);
            else
                await CampaignBossHelpers.SpawnTimedEffect(player, wave.Effects, center, ShieldArt, now + ShieldDuration);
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
        if (player.Layout.Id == SyntheteMark.Area)
        {
            await SyntheteMark.Tick(player);
            await SyntheteVolatiles.Tick(player);
        }
        foreach (var (id, boss) in player.Area.Monsters.ToArray())
        {
            if (!boss.TemporaryStats.ContainsKey(ShieldKey)
                || boss.Variety is not { } variety || PhaseFor(player.Layout.Id, variety.Row) is not { } phase) continue;
            Waves.TryGetValue(boss, out var wave);
            if (wave?.Starting == true) continue;
            if (!boss.Dead && player.Area.Monsters.Values.Any(m => m.SummonerId == id
                && m.Variety?.Row == phase.Summon && !m.Dead && m.Life > 0)) continue;
            boss.ScriptHeld = false;
            boss.RemoveTemporaryStats(ShieldKey);
            Waves.Remove(boss);
            if (!boss.Dead && phase.HasShieldState)
                await SetMonsterStateAsync(player, id, boss, "minion_phase", 0);
            if (wave is not null) await CampaignBossHelpers.ClearAllEffects(player, wave.Effects);
        }
    }
}

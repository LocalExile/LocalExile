using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class DistantMemory
{
    internal const string Area = "Synthesis_MapGuardian1";
    internal const int MinionPhase = 8016;
    const int Rewritten = 7594, GolemPhase = 8017;
    const string ShieldArt = "Metadata/Effects/Spells/monsters_effects/League_Synthesis/guardians_fx/mitigation_shield/shield.ao";
    static int Reinforcement(int row) => row == Rewritten ? 7580 : 7651;
    const string ShieldKey = "Synthete minion phase";
    const double ShieldDuration = 25;
    static readonly IReadOnlyDictionary<uint, int> ShieldStats = new Dictionary<uint, int>
    {
        [Stat.BaseDamageTakenPlusPct] = -90,
    };
    static readonly RuleTable<GameArea, Dictionary<SpawnedMonster, Wave>> Waves = new();

    sealed class Wave(Player player, uint id)
    {
        public readonly Player Player = player;
        public readonly uint Id = id;
        public readonly List<SpawnedMonster> Children = [];
        public bool Starting = true;
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
    }

    internal static bool IsPhaseEffect(MonsterCatalog.Variety variety, int effect) =>
        variety.Row switch
        {
            7582 or 7586 or 7590 => effect == MinionPhase,
            Rewritten => effect == GolemPhase,
            _ => false,
        };

    internal static bool IsShielded(SpawnedMonster boss) =>
        boss.TemporaryStats.ContainsKey(ShieldKey);

    internal const string QuicksandKind = "SynthesisQuicksand";
    internal const string QuicksandStartArt = "Metadata/Effects/Spells/monsters_effects/League_Synthesis/bosses/all_voidsand_start.ao";
    internal const ushort QuicksandBuff = 946;

    internal static bool IsGuardianArea(string area, int row) => row switch
    {
        7582 => area == Area,
        7586 => area == SyntheteMark.Area,
        7590 => area == "Synthesis_MapGuardian3",
        7594 => area == "Synthesis_MapGuardian4",
        _ => false,
    };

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

    internal static async Task BeginWave(Player player, uint id, SpawnedMonster boss)
    {
        if (!MonsterSummonerCurrentLocked(player, id, boss)
            || boss.TemporaryStats.ContainsKey(ShieldKey)
            || boss.Variety is not { } guardian || !IsGuardianArea(player.Layout.Id, guardian.Row)
            || Monsters.Find(Reinforcement(guardian.Row).ToString()) is not { Supported: true } variety) return;
        var area = player.Area;
        var waves = Waves.GetOrCreateValue(area);
        var wave = new Wave(player, id);
        if (!waves.TryAdd(boss, wave)) return;
        boss.ScriptHeld = true;
        boss.BusyUntil = double.PositiveInfinity;
        boss.ActionGeneration++;
        boss.SetTemporaryStats(ShieldKey, ShieldStats);
        bool Current() => ReferenceEquals(area, player.Area) && MonsterSummonerCurrentLocked(player, id, boss)
            && ReferenceEquals(waves.GetValueOrDefault(boss), wave);
        double now = AreaTime(player);
        var center = boss.Walk.Position(now);
        try
        {
            // Rewritten has a separate golem action and no minion_phase state.
            if (guardian.Row == Rewritten)
                await CampaignBossHelpers.SpawnTimedEffect(player, wave.Effects, center, ShieldArt, now + ShieldDuration, still: Current);
            else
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
                        wave.Children.Add(child);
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
        var area = player.Area;
        if (!Waves.TryGetValue(area, out var waves) || waves.Count == 0) return;
        foreach (var (boss, wave) in waves)
        {
            if (wave.Starting) continue;
            if (!boss.Dead && boss.Life > 0 && ReferenceEquals(area.Monsters.GetValueOrDefault(wave.Id), boss)
                && wave.Children.Any(child => !child.Dead && child.Life > 0
                    && ReferenceEquals(area.Monsters.GetValueOrDefault(child.ObjectId), child)))
            {
                boss.ScriptHeld = true;
                boss.BusyUntil = double.PositiveInfinity;
                continue;
            }
            waves.Remove(boss);
            EndWave(area, boss, wave, player);
        }
    }

    static void EndWave(GameArea area, SpawnedMonster boss, Wave wave, Player player)
    {
        boss.ScriptHeld = false;
        boss.BusyUntil = area.Time;
        boss.RemoveTemporaryStats(ShieldKey);
        if (wave.Effects.Count > 0) ArenaHazards.RetireObjects(area, [.. wave.Effects.Select(fx => fx.Id)]);
        if (!boss.Dead && boss.Variety?.Row != Rewritten && ReferenceEquals(area.Monsters.GetValueOrDefault(wave.Id), boss)
            && ReferenceEquals(player.Area, area)
            && MonsterStateMachine.TrySet(player, wave.Id, boss, "minion_phase", 0, out var packet) && packet is not null)
            area.Delta.Add(wave.Id, packet);
    }

    internal static void CleanupOnUnload()
    {
        foreach (var (area, waves) in Waves)
        {
            void Clear(GameArea world)
            {
                foreach (var (boss, wave) in waves)
                    EndWave(world, boss, wave, wave.Player);
                waves.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Clear);
            else Clear(area);
        }
    }
}

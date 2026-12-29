using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Monster ground-effect (on-death & walking trails) and Random Mark curse mods backed by client.db
// GroundEffectTypes / BuffDefinitions and existing HostileGrounds.PlaceHostileGround / PlayerDebuffs primitives:
//   - MonsterModBurningGroundOnDeath, MonsterModBurningGroundOnDeathSanctum, MonsterModBurningGroundTrail
//   - MonsterModChilledGroundOnDeath, MonsterModChilledGroundTrail (monster walking trail)
//   - MonsterModShockedGroundOnDeath, MonsterModShockedGroundTrail
//   - MonsterModApplyRandomMark (Warlord's / Assassin's / Sniper's / Poacher's Mark on hit with cooldown)
public static partial class Game
{
    const double MonsterDeathGroundRadius = 14.0;
    const double MonsterDeathGroundDuration = 6.0;
    // ESTIMATE: the client data gives no radius for the altar consecration ground.
    const double AltarConsecrationRadius = 10;
    const double MonsterTrailGroundRadius = 9.0;
    const double MonsterTrailGroundDuration = 4.0;
    const double MonsterTrailStepDistance = 8.0;
    const double MonsterTrailCooldownSeconds = 0.75;
    const double MonsterRandomMarkDurationSeconds = 8.0;
    const double MonsterRandomMarkCooldownSeconds = 8.0;

    // Exact client.db BuffDefinitions rows for the four Marks.
    const ushort MonsterWarlordsMarkBuffRow = 74;
    const ushort MonsterAssassinsMarkBuffRow = 77;
    const ushort MonsterSnipersMarkBuffRow = 78;
    const ushort MonsterPoachersMarkBuffRow = 80;

    enum MonsterGroundEffectKind { None = 0, Burning = 1, Chilled = 2, Shocked = 3, BurningSanctum = 4, Consecrated = 5 }

    readonly record struct MonsterMarkDefinition(ushort BuffRow, string Id, IReadOnlyDictionary<uint, int> Stats);

    static readonly IReadOnlyDictionary<uint, int> ChilledGroundStats = new Dictionary<uint, int>
    {
        [Stat.ActionSpeedMinusPctFromChill] = 15,
    };

    static readonly IReadOnlyDictionary<uint, int> ShockedGroundStats = new Dictionary<uint, int>
    {
        [Stat.BaseDamageTakenPlusPctFromShock] = 20,
    };

    // Warlord's, Assassin's and Poacher's stats are from GrantedEffects 1182, 1213 and 4049, which the mod's daemon
    // (DeadeyeDaemon) casts. The daemon has no Sniper's Mark; that row's value is not from those effects.
    static readonly MonsterMarkDefinition[] RandomMarkPool =
    [
        new(MonsterWarlordsMarkBuffRow, "curse_warlords_mark", new Dictionary<uint, int>
        {
            [Stat.EnemyChanceToDoubleStunDurationPctVsSelf] = 40,
            [Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad] = 200,
        }),
        new(MonsterAssassinsMarkBuffRow, "curse_assassins_mark", new Dictionary<uint, int>
        {
            [Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf] = 150,
            [Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf] = 44,
        }),
        new(MonsterSnipersMarkBuffRow, "curse_snipers_mark", new Dictionary<uint, int>
        {
            [Stat.ProjectileDamageTakenPlusPct] = 20,
        }),
        new(MonsterPoachersMarkBuffRow, "curse_poachers_mark", new Dictionary<uint, int>
        {
            [Stat.BaseAdditionalPhysicalDamageReductionPct] = -20,
            [Stat.LifeGrantedWhenHitByAttacks] = 9,
        }),
    ];

    static volatile bool _groundMarkHashesLoaded;
    static ushort _burningGroundDeathHash, _burningGroundDeathSanctumHash, _burningGroundTrailHash;
    static ushort _chilledGroundDeathHash, _chilledGroundTrailHash;
    static ushort _shockedGroundDeathHash, _shockedGroundTrailHash;
    static ushort _applyRandomMarkHash;

    public static void LoadMonsterGroundAndMarkModData()
    {
        var catalog = MonsterModRolls?.Mods ?? Items?.Mods;
        if (catalog is null) return;
        ushort HashOf(string id) => catalog.ById(id)?.Hash ?? 0;
        _burningGroundDeathHash = HashOf("MonsterModBurningGroundOnDeath");
        _burningGroundDeathSanctumHash = HashOf("MonsterModBurningGroundOnDeathSanctum");
        _burningGroundTrailHash = HashOf("MonsterModBurningGroundTrail");
        _chilledGroundDeathHash = HashOf("MonsterModChilledGroundOnDeath");
        _chilledGroundTrailHash = HashOf("MonsterModChilledGroundTrail");
        _shockedGroundDeathHash = HashOf("MonsterModShockedGroundOnDeath");
        _shockedGroundTrailHash = HashOf("MonsterModShockedGroundTrail");
        _applyRandomMarkHash = HashOf("MonsterModApplyRandomMark");
        _groundMarkHashesLoaded = true;
    }

    static void EnsureGroundMarkHashes()
    {
        if (!_groundMarkHashesLoaded) LoadMonsterGroundAndMarkModData();
    }

    static bool HasGroundMarkModHash(SpawnedMonster monster, ushort hash)
    {
        if (hash == 0) return false;
        var list = monster.Mods.Mods;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Hash == hash) return true;
        return false;
    }

    // -------------------------------------------------------------------------
    // 1. Burning / Chilled / Shocked Ground On-Death & Walking Trails
    // -------------------------------------------------------------------------

    sealed record PendingMonsterGround(uint OwnerId, MonsterGroundEffectKind Kind, (int X, int Y) At,
        double Radius, double Duration, IReadOnlyDictionary<uint, int> Stats);

    sealed class PendingMonsterGroundQueue { public readonly ConcurrentQueue<PendingMonsterGround> Pending = new(); }

    sealed class MonsterGroundTrailState
    {
        public bool Checked;
        public MonsterGroundEffectKind Kind;
        public bool HasLast;
        public int LastX, LastY;
        public double NextAt;
    }

    static readonly RuleTable<GameArea, PendingMonsterGroundQueue> PendingMonsterGrounds = new();
    static readonly RuleTable<SpawnedMonster, object> DeathGroundReceipts = new();
    static readonly RuleTable<SpawnedMonster, MonsterGroundTrailState> MonsterGroundTrailStates = new();

    static MonsterGroundEffectKind DeathGroundKindOf(SpawnedMonster monster)
    {
        EnsureGroundMarkHashes();
        if (HasGroundMarkModHash(monster, _burningGroundDeathSanctumHash)) return MonsterGroundEffectKind.BurningSanctum;
        if (HasGroundMarkModHash(monster, _burningGroundDeathHash)) return MonsterGroundEffectKind.Burning;
        if (HasGroundMarkModHash(monster, _chilledGroundDeathHash)) return MonsterGroundEffectKind.Chilled;
        if (HasGroundMarkModHash(monster, _shockedGroundDeathHash)) return MonsterGroundEffectKind.Shocked;
        return MonsterGroundEffectKind.None;
    }

    static MonsterGroundEffectKind TrailGroundKindOf(SpawnedMonster monster)
    {
        EnsureGroundMarkHashes();
        if (HasGroundMarkModHash(monster, _burningGroundTrailHash)) return MonsterGroundEffectKind.Burning;
        if (HasGroundMarkModHash(monster, _chilledGroundTrailHash)) return MonsterGroundEffectKind.Chilled;
        if (HasGroundMarkModHash(monster, _shockedGroundTrailHash)) return MonsterGroundEffectKind.Shocked;
        return MonsterGroundEffectKind.None;
    }

    static IReadOnlyDictionary<uint, int> BuildMonsterGroundStats(MonsterGroundEffectKind kind, byte level) => kind switch
    {
        MonsterGroundEffectKind.Burning or MonsterGroundEffectKind.BurningSanctum => new Dictionary<uint, int>
        {
            [Stat.BaseFireDamageTakenPerMinute] = Math.Max(60, (int)Math.Round((Monsters.BaseDamage(level) ?? 10) * 60.0 * 1.2)),
            [Stat.IsOnGroundFireBurn] = 1,
        },
        MonsterGroundEffectKind.Chilled => ChilledGroundStats,
        MonsterGroundEffectKind.Shocked => ShockedGroundStats,
        _ => new Dictionary<uint, int>(),
    };

    static void QueueMonsterConsecration(GameArea area, uint owner, (int X, int Y) at) =>
        PendingMonsterGrounds.GetOrCreateValue(area).Pending.Enqueue(new(
            owner, MonsterGroundEffectKind.Consecrated, at, AltarConsecrationRadius, ConsecratedGroundDuration, MonsterConsecratedGroundStats));

    // Kept for compiled mods: derive a deterministic roll from the area seed and monster id instead of Random.Shared,
    // so replays and saves stay reproducible; internal callers pass the area RNG explicitly.
    public static bool QueueMonsterDeathGroundLocked(GameArea area, uint id, SpawnedMonster dead, (int X, int Y) at) =>
        QueueMonsterDeathGroundLocked(area, id, dead, at,
            new Random(unchecked((int)(area.Seed ^ (area.Seed >> 32) ^ id))));

    public static bool QueueMonsterDeathGroundLocked(GameArea area, uint id, SpawnedMonster dead, (int X, int Y) at, Random random)
    {
        if (!dead.Hostile || (!dead.Dead && dead.Life > 0) || DeathGroundReceipts.TryGetValue(dead, out _)) return false;
        var kind = DeathGroundKindOf(dead);
        bool consecrates = RandomRolls.Chance(dead.Effects[Stat.ConsecratedGroundOnDeath], 100, random);
        if (kind == MonsterGroundEffectKind.None && !consecrates) return false;

        DeathGroundReceipts.Add(dead, new object());
        if (kind != MonsterGroundEffectKind.None)
            PendingMonsterGrounds.GetOrCreateValue(area).Pending.Enqueue(new(
                id, kind, at, MonsterDeathGroundRadius, MonsterDeathGroundDuration, BuildMonsterGroundStats(kind, dead.Level)));
        if (consecrates) QueueMonsterConsecration(area, id, at);
        return true;
    }

    public static int StepMonsterGroundTrailsLocked(GameArea area, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now)
    {
        int queued = 0;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            if (!m.Hostile || m.Dead || m.Life == 0 || m.EntranceGrace || m.OnNonLethalZero is not null
                || m.Mods.Mods.Count == 0) continue;

            MonsterGroundTrailState state;
            if (MonsterGroundTrailStates.TryGetValue(m, out var existing) && existing.Checked)
            {
                if (existing.Kind == MonsterGroundEffectKind.None) continue;
                state = existing;
            }
            else
            {
                var kind = TrailGroundKindOf(m);
                state = MonsterGroundTrailStates.GetOrCreateValue(m);
                state.Checked = true;
                state.Kind = kind;
                if (kind == MonsterGroundEffectKind.None) continue;
            }

            if (now < state.NextAt) continue;
            var at = m.Walk.Position(now);
            if (!state.HasLast)
            {
                state.HasLast = true;
                state.LastX = at.X;
                state.LastY = at.Y;
                continue;
            }
            int dx = at.X - state.LastX, dy = at.Y - state.LastY;
            if (dx * dx + dy * dy < MonsterTrailStepDistance * MonsterTrailStepDistance) continue;
            state.LastX = at.X;
            state.LastY = at.Y;
            state.NextAt = now + MonsterTrailCooldownSeconds;

            PendingMonsterGrounds.GetOrCreateValue(area).Pending.Enqueue(new(
                id, state.Kind, at, MonsterTrailGroundRadius, MonsterTrailGroundDuration, BuildMonsterGroundStats(state.Kind, m.Level)));
            queued++;
        }
        return queued;
    }

    // -------------------------------------------------------------------------
    // 2. Random Mark Curse (MonsterModApplyRandomMark)
    // -------------------------------------------------------------------------

    sealed class MonsterMarkCooldown { public double NextAt; }
    sealed record PendingMonsterMark(GameArea Area, uint CasterId, MonsterMarkDefinition Mark);
    sealed class PendingMonsterMarkQueue { public readonly ConcurrentQueue<PendingMonsterMark> Pending = new(); }

    static readonly RuleTable<SpawnedMonster, MonsterMarkCooldown> MonsterMarkCooldowns = new();
    static readonly RuleTable<Player, PendingMonsterMarkQueue> PendingMonsterMarks = new();

    static bool HasRandomMarkMod(SpawnedMonster monster)
    {
        EnsureGroundMarkHashes();
        return HasGroundMarkModHash(monster, _applyRandomMarkHash);
    }

    static MonsterMarkDefinition PickRandomMark(Random random) =>
        RandomMarkPool[random.Next(0, RandomMarkPool.Length)];

    public static bool TryQueueRandomMarkOnHitLocked(Player player, uint monsterId, SpawnedMonster monster,
        double now, Random random)
    {
        if (!monster.Hostile || monster.Dead || monster.Life == 0 || !HasRandomMarkMod(monster)) return false;
        var cd = MonsterMarkCooldowns.GetOrCreateValue(monster);
        if (now < cd.NextAt) return false;

        cd.NextAt = now + MonsterRandomMarkCooldownSeconds;
        var chosen = PickRandomMark(random);
        PendingMonsterMarks.GetOrCreateValue(player).Pending.Enqueue(new(player.Area, monsterId, chosen));
        return true;
    }

    public static async Task TickMonsterGroundsAndMarks(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
        var area = player.Area;

        if (PendingMonsterMarks.TryGetValue(player, out var markQueue))
        {
            while (markQueue.Pending.TryDequeue(out var m))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) break;
                if (!ReferenceEquals(m.Area, area) || player.PlayerLife == 0) continue;
                await AddPlayerDebuff(player, m.Mark.BuffRow, m.CasterId, m.Mark.Stats, MonsterRandomMarkDurationSeconds,
                    endsOnDeath: true);
            }
        }

        if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
            || !IsMonsterRunner(player)) return;
        if (PendingMonsterGrounds.TryGetValue(area, out var groundQueue))
        {
            while (CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area)
                && groundQueue.Pending.TryDequeue(out var g))
            {
                if (g.Kind == MonsterGroundEffectKind.Consecrated)
                {
                    InArea(player, target =>
                    {
                        if (!ReferenceEquals(target, area)) return;
                        MonsterConsecratedGrounds.GetOrCreateValue(target).Add(
                            CreateMonsterConsecrationLocked(target, [player], g.At, AreaTime(player), g.Radius, g.Duration));
                    });
                    continue;
                }
                string typeName = g.Kind switch
                {
                    MonsterGroundEffectKind.Burning => "Fire",
                    MonsterGroundEffectKind.BurningSanctum => "SanctumFire",
                    MonsterGroundEffectKind.Chilled => "Ice",
                    MonsterGroundEffectKind.Shocked => "Lightning",
                    _ => "",
                };
                var kind = typeName.Length > 0 ? (GroundKindOf(typeName) ?? (g.Kind == MonsterGroundEffectKind.BurningSanctum ? GroundKindOf("Fire") : null)) : null;
                if (kind is not null)
                    await PlaceHostileGround(player, g.OwnerId, kind, g.Stats, g.At, g.Radius, g.Duration);
            }
        }
    }
}

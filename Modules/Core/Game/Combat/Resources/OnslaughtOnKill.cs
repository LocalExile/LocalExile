using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// Onslaught gained on kill. chance_to_gain_onslaught_on_kill_% lasts onslaught_time_granted_on_kill_ms, 4 s when that is
/// 0 (its stat description: "% chance to gain Onslaught for 4 seconds on Kill"); the _for_4_seconds_% and
/// _for_10_seconds_% stats last 4 and 10 s, and onslaught_buff_duration_on_kill_ms ("You gain Onslaught for X seconds on
/// Kill": a unique ring and dagger, Maraketh's timeless notable) always gains for its own time. Each stat rolls on its own
/// and a gain never shortens the Onslaught running.
/// The stats apply while the client has been told (<see cref="Applied"/>), so both switch together.
/// </summary>
public sealed class KillOnslaught
{
    public IReadOnlyList<(int Chance, double Seconds)> Rolls = [];
    // "You gain Onslaught for 4 seconds on Hit" (gain_onslaught_on_hit_duration_ms): every hit, no roll.
    public int HitMs;
    public int TauntedKillMs;
    public int EnemyOnslaughtChance, EnemyChaoticMightChance;
    public double Until = double.NegativeInfinity;
    public double SentUntil = double.NegativeInfinity;
    public ushort Buff;
    double expiryRate = 1;
    bool deadlineRetimed;
    // A refresh that moves the shown deadline by less than this keeps the client's buff: a hit every tick would
    // otherwise remove and re-add it every tick (#849 review follow-up).
    const double RepresentSeconds = 1;
    public bool Applied => double.IsFinite(SentUntil);
    /// <summary>Whether the client would be told something new now: the buff starts, or its shown end moved enough.
    /// A gain on every hit otherwise waits for the player tick, which presents it anyway.</summary>
    public bool PresentationDue => !Applied || Until - SentUntil >= RepresentSeconds;

    public static IReadOnlyList<(int Chance, double Seconds)> From(Func<uint, int> get)
    {
        int ms = get(Stat.OnslaughtTimeGrantedOnKillMs);
        int always = Math.Max(get(Stat.OnslaughtBuffDurationOnKillMs), get(Stat.GainOnslaughtOnKillMsWhileAffectedByHaste));
        return [.. new[]
        {
            (get(Stat.ChanceToGainOnslaughtOnKillPct), ms > 0 ? ms / 1000.0 : 4),
            (always > 0 ? 100 : 0, always / 1000.0),
            (get(Stat.ChanceToGainOnslaughtOnKillFor4SecondsPct), 4.0),
            (get(Stat.ChanceToGainOnslaughtOnKillFor10SecondsPct), 10.0),
        }.Where(r => r.Item1 > 0)];
    }

    /// <summary>One kill at <paramref name="now"/>: whether it started or lengthened Onslaught.</summary>
    public bool Kill(double now, Random random)
    {
        double seconds = 0;
        foreach (var (chance, s) in Rolls)
            if (RandomRolls.Chance(chance, 100, random)) seconds = Math.Max(seconds, s);
        return Gain(now, seconds);
    }

    /// <summary>A gain of <paramref name="seconds"/> at <paramref name="now"/> (an effect rule's): whether it started
    /// or lengthened Onslaught. A gain never shortens the Onslaught running.</summary>
    public bool Extend(double now, double seconds)
    {
        if (seconds <= 0 || now + seconds <= Until) return false;
        Until = now + seconds;
        return true;
    }

    /// <summary>One hit at <paramref name="now"/>: whether it started or lengthened Onslaught ("You gain Onslaught for
    /// X seconds on Hit"). A gain never shortens the Onslaught running.</summary>
    public bool Hit(double now) => Gain(now, HitMs / 1000d);

    public bool Gain(double now, double seconds)
    {
        if (seconds <= 0) return false;
        double next = now + seconds / expiryRate;
        if (next <= Until) return false;
        Until = next;
        return true;
    }

    public bool SetExpiryRate(double now, double rate)
    {
        if (expiryRate == rate) return false;
        double next = RecipientEffectTime.RetimedDeadline(Until, now, expiryRate, rate);
        expiryRate = rate;
        if (next == Until) return false;
        Until = next;
        return deadlineRetimed = true;
    }

    /// <summary>What the client is told at <paramref name="now"/>, marked as told: the buff to remove (0 for none), the
    /// seconds of a new one (null for none; the caller numbers it into <see cref="Buff"/>), whether the stats change.
    /// Null when nothing changed. Death ends it; <paramref name="hidden"/> (a flask shows its own Onslaught) hides the
    /// buff but not the stats. A running buff is re-added only when the shown deadline is extended by at least
    /// <see cref="RepresentSeconds"/>, so a hit every tick does not re-send it every tick.</summary>
    public (ushort Removed, double? Seconds, bool Stats)? Present(double now, bool alive, bool hidden)
    {
        if (!alive) Until = double.NegativeInfinity;
        double until = now < Until ? Until : double.NegativeInfinity;
        bool show = double.IsFinite(until) && !hidden;
        bool applied = double.IsFinite(until);
        bool remove = Buff != 0 && !show;
        bool add = show && (Buff == 0 || deadlineRetimed || until - SentUntil >= RepresentSeconds);
        deadlineRetimed = false;
        if (!remove && !add && applied == Applied) return null;
        var change = (Buff, add ? until - now : (double?)null, applied != Applied);
        Buff = 0;
        SentUntil = applied ? until : double.NegativeInfinity;
        return change;
    }
}

public static partial class Game
{
    public static readonly Store<Player, KillOnslaught> KillOnslaughts = new();
    public static KillOnslaught KillOnslaughtOf(Player player)
    {
        if (KillOnslaughts.TryGetValue(player, out var onslaught)) return onslaught;
        return KillOnslaughts.GetValue(player, static _ => new());
    }

    // Read when the player stats are built, not per death: an area hit that kills a pack does not rebuild them per corpse.
    public static void ConfigureKillOnslaught(Player player, Func<uint, int> get)
    {
        var rules = ItemEffectRules.Enabled ? ItemEffectRules.For(player) : null;
        var rolls = rules is not null ? rules.OnslaughtRolls(get) : KillOnslaught.From(get);
        var onslaught = KillOnslaughtOf(player);
        if (onslaught.SetExpiryRate(AreaTime(player), RecipientEffectTime.Rate(1, get)))
            MarkPlayerStats(player, PlayerStatStep.Onslaught);
        onslaught.Rolls = rolls;
        onslaught.HitMs = rules is not null ? rules.OnslaughtHitMs(get) : get(Stat.GainOnslaughtOnHitDurationMs);
        onslaught.TauntedKillMs = rules is not null ? rules.OnslaughtTauntedKillMs(get)
            : get(Stat.OnslaughtBuffDurationOnKillingTauntedEnemyMs);
        var (enemyOnslaught, enemyChaotic) = rules is not null ? rules.NearbyEnemyKillBuffChances(get)
            : (get(Stat.ChanceToGrantNearbyEnemiesOnslaughtOnKillPct),
                get(Stat.ChanceToGrantNearbyEnemiesOldUnholyMightOnKillPct));
        onslaught.EnemyOnslaughtChance = enemyOnslaught;
        onslaught.EnemyChaoticMightChance = enemyChaotic;
    }

    const int ExtractorEnemyRadius = 40;
    const int EnemyOnslaughtSpeed = 20;
    const double ExtractorEnemySeconds = 4;
    const ushort EnemyOnslaughtRow = 215, EnemyChaoticMightRow = 2452;
    const string EnemyOnslaughtKey = "extractor-onslaught", EnemyChaoticMightKey = "extractor-chaotic-might";
    static readonly IReadOnlyDictionary<uint, int> EnemyOnslaughtStats = new Dictionary<uint, int>
    {
        [Stat.AttackSpeedPlusPct] = EnemyOnslaughtSpeed,
        [Stat.BaseCastSpeedPlusPct] = EnemyOnslaughtSpeed,
        [Stat.BaseMovementVelocityPlusPct] = EnemyOnslaughtSpeed,
    };
    static readonly IReadOnlyDictionary<uint, int> EnemyChaoticMightStats = new Dictionary<uint, int>
    {
        [Stat.PhysicalDamagePctToAddAsChaos] = 30,
    };
    const string EnemyArcaneSurgeKey = "enemy-arcane-surge";
    static readonly IReadOnlyDictionary<uint, int> EnemyArcaneSurgeStats = new Dictionary<uint, int>
    {
        [Stat.BaseCastSpeedPlusPct] = ArcaneSurgeCastSpeedPct,
        [Stat.ManaRegenerationRatePlusPct] = ArcaneSurgeManaRegenPct,
        [Stat.HasArcaneSurge] = 1,
    };

    sealed class EnemyBuffTimers(GameArea area, uint id)
    {
        public readonly GameArea Area = area;
        public readonly uint Id = id;
        public readonly Dictionary<ushort, AreaTimer> Active = [];
    }
    static readonly RuleTable<SpawnedMonster, EnemyBuffTimers> EnemyTimers = new();

    static void GrantEnemiesKillBuffsLocked(Player player, SpawnedMonster slain, double now)
    {
        if (!KillOnslaughts.TryGetValue(player, out var equipment)
            || (equipment.EnemyOnslaughtChance <= 0 && equipment.EnemyChaoticMightChance <= 0)) return;
        var rng = AreaRng(player);
        bool onslaught = RandomRolls.Chance(equipment.EnemyOnslaughtChance, 100, rng);
        bool chaoticMight = RandomRolls.Chance(equipment.EnemyChaoticMightChance, 100, rng);
        if (!onslaught && !chaoticMight) return;
        var area = player.Area;
        var centre = slain.Walk.Position(now);
        foreach (var (id, enemy) in area.MonstersNear(centre, ExtractorEnemyRadius))
        {
            if (enemy.Dead || enemy.Life == 0 || !enemy.Hostile
                || Dist(centre, enemy.Walk.Position(now)) > ExtractorEnemyRadius) continue;
            if (onslaught) GrantEnemyBuff(area, id, enemy, EnemyOnslaughtRow, ExtractorEnemySeconds);
            if (chaoticMight) GrantEnemyBuff(area, id, enemy, EnemyChaoticMightRow, ExtractorEnemySeconds);
        }
    }

    // The same buff from two sources refreshes its duration instead of stacking the stats.
    static (string Key, IReadOnlyDictionary<uint, int> Stats) EnemyBuff(ushort row) => row switch
    {
        EnemyOnslaughtRow => (EnemyOnslaughtKey, EnemyOnslaughtStats),
        EnemyChaoticMightRow => (EnemyChaoticMightKey, EnemyChaoticMightStats),
        ArcaneSurgeBuffRow => (EnemyArcaneSurgeKey, EnemyArcaneSurgeStats),
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    static void GrantEnemyBuff(GameArea area, uint id, SpawnedMonster enemy, ushort row, double seconds)
    {
        if (enemy.Dead || enemy.Life == 0 || !enemy.Hostile || seconds <= 0) return;
        var timers = EnemyTimers.GetValue(enemy, _ => new(area, id));
        var (key, stats) = EnemyBuff(row);
        long frames = (long)Math.Ceiling(seconds / FrameSeconds);
        if (timers.Active.TryGetValue(row, out var active))
        {
            if (active.EndFrame >= area.Frame + frames) return;
            active.EndFrame = area.Frame + frames;
        }
        else
        {
            enemy.SetTemporaryStats(key, stats);
            if (row == EnemyOnslaughtRow) enemy.PresentationChanged?.Invoke();
            timers.Active[row] = area.Timers.After(area.Frame, frames, _ =>
            {
                timers.Active.Remove(row);
                ClearEnemyBuff(enemy, timers, row);
                if (timers.Active.Count == 0) EnemyTimers.Remove(enemy);
            }, source: CombatLifetime);
        }
        area.Buffs.Set(id, BuffRows.Spec(row, 0, stats, seconds, tag: 1));
    }

    static void ClearEnemyBuff(SpawnedMonster enemy, EnemyBuffTimers timers, ushort row)
    {
        enemy.RemoveTemporaryStats(EnemyBuff(row).Key);
        if (!timers.Area.Monsters.TryGetValue(timers.Id, out var existing) || !ReferenceEquals(existing, enemy)) return;
        timers.Area.Buffs.Clear(timers.Id, row, tag: 1);
        if (row == EnemyOnslaughtRow) enemy.PresentationChanged?.Invoke();
    }

    public static IDisposable CleanupExtractorBuffs() => new ExtractorBuffCleanup();

    sealed class ExtractorBuffCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (enemy, timers) in EnemyTimers)
                foreach (var row in timers.Active.Keys)
                    ClearEnemyBuff(enemy, timers, row);
        }
    }

    // A hostile monster the player killed (MonsterKilled, CommitProjectileKill): whether Onslaught started or lengthened.
    // AreaRng(conn), so a projectile commit's own draws stay in order.
    // Onslaught from kills and hits lasts until its deadline (on the connection clock); the reading step runs again then.
    static bool KillOnslaughtActiveLocked(Player player)
    {
        if (player.PlayerLife == 0 || !KillOnslaughts.TryGetValue(player, out var onslaught)) return false;
        double now = AreaTime(player), until = onslaught.Until;
        if (now >= until) return false;
        StatsChangeIn(until - now);
        return true;
    }

    public static bool OnslaughtOnKill(Player player) => OnslaughtOnKill(player, AreaTime(player), taunted: false);

    // The Reliquarian's Vaal Caress: "You gain Onslaught for {0} seconds on using a Vaal Skill"
    // (onslaught_on_vaal_skill_use_duration_ms), the same timed Onslaught as the kill one.
    public static bool OnslaughtOnVaalUse(Player player)
    {
        if (player.PlayerLife == 0) return false;
        int ms = CharacterPlayerStats(player).GetValueOrDefault(Stat.OnslaughtOnVaalSkillUseDurationMs);
        return ms > 0 && KillOnslaughtOf(player).Gain(AreaTime(player), ms / 1000d)
            && Marked(player, PlayerStatStep.Onslaught);
    }

    sealed record AttackKillOnslaught(int Chance);
    static readonly RuleTable<SpawnedMonster, AttackKillOnslaught> AttackKillOnslaughts = new();

    static bool OnslaughtOnKill(Player player, double now, bool taunted, SpawnedMonster? victim = null)
    {
        if (player.PlayerLife == 0) return false;
        var onslaught = KillOnslaughtOf(player);
        bool gained = onslaught.Kill(now, AreaRng(player));
        if (victim is not null && AttackKillOnslaughts.TryGetValue(victim, out var attack)
            && AttackKillOnslaughts.Remove(victim) && RandomRolls.Chance(attack.Chance, 100, AreaRng(player)))
            gained |= onslaught.Gain(now, 4);
        if (taunted) gained |= onslaught.Gain(now, onslaught.TauntedKillMs / 1000d);
        return gained && Marked(player, PlayerStatStep.Onslaught);
    }

    // "You gain Onslaught for X seconds on Hit" (the Honoured Berserker tattoo and other sources): every player hit.
    public static bool OnslaughtOnHitLocked(Player player, double now) => OnslaughtOnHitLocked(player, now, 0);

    public static bool OnslaughtOnHitLocked(Player player, double now, int criticalDurationMs)
    {
        if (player.PlayerLife == 0) return false;
        var onslaught = KillOnslaughtOf(player);
        return onslaught.Gain(now, Math.Max(onslaught.HitMs, criticalDurationMs) / 1000d)
            && Marked(player, PlayerStatStep.Onslaught);
    }

    // The kill Onslaught's stats while applied, as sources of the same buff as a Silver Flask's (UtilityStats): with both,
    // the strongest counts once. Its effect is the character's increased Onslaught effect.
    public static IEnumerable<UtilityFlasks.Source> KillOnslaughtSources(Player player, Func<uint, int> character)
    {
        bool applied;
        applied = player.PlayerLife > 0 && KillOnslaughtOf(player).Applied;
        return applied && ItemsFor(player).Onslaught is { } onslaught
            ? UtilityFlasks.OnslaughtSources(onslaught, Math.Max(0, 1 + character(Stat.OnslaughtEffectPlusPct) / 100.0)) : [];
    }

    // The kill Onslaught's buff (timed like Adrenaline's) and, when it starts or ends, the pools, walk speed, stats and
    // skills it changes. A running Silver Flask or Mageblood's shows its own Onslaught buff, so this one hides meanwhile.
    public static byte[]? KillOnslaughtPresentation(Player player)
    {
        if (!player.CanPublishToArea || player.RageRetired) return null;
        var o = KillOnslaughtOf(player);
        var onslaught = ItemsFor(player).Onslaught;
        bool hidden = onslaught is null || player.UtilityFlaskEffects.ShowsOnslaught
            || player.MagebloodBuffs.Values.Any(b => b.Extra is not null);
        if (o.Buff != 0 && !hidden && !player.Area.Buffs.Has(player.Id, onslaught!.BuffRow, player.Id))
            o.Buff = 0;
        if (o.Present(AreaTime(player), player.PlayerLife > 0, hidden) is not var (removed, seconds, stats))
            return null;
        var bytes = new List<byte>();
        if (removed != 0 && onslaught is not null) player.Area.Buffs.ClearForPlayer(player, onslaught.BuffRow, player.Id);
        if (seconds is double left)
        {
            o.Buff = 1;
            player.Area.Buffs.SetForPlayer(player, new(onslaught!.BuffRow, player.Id, U68: Buff.Seconds(left),
                Visual: BuffArtVisual(player, "onslaught_buff", Stat.VirtualOnslaughtArtVariation)));
        }
        if (stats)
        {
            MarkPlayerStats(player, PlayerStatStep.Onslaught);
            RecomputePoolsAndSpeed(player);
            bytes.AddRange(PlayerStatsOffFrames(player));
            bytes.AddRange(PlayerSkillsIfChanged(player, PlayerSkills(player)));
            if (ServerTrace.Combat)
                ServerLog.EnqueueDiagnostic($"[gateway] Onslaught {(o.Applied ? "started" : "ended")} (t={AreaTime(player):0.000})");
        }
        return [.. bytes];
    }

    public static Task SendKillOnslaught(Player player) =>
        Send(player, [], null, atGate: () => OnslaughtPresentation(player));

    public static byte[] OnslaughtPresentation(Player player) =>
        [.. KillOnslaughtPresentation(player) ?? [], .. ChargeOnslaughtPresentation(player) ?? []];
}

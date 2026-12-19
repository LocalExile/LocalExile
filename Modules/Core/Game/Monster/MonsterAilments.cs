using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Kind = MonsterElementalAilments.Kind;

// The player's chill, freeze and shock on monsters (MonsterElementalAilments, Agents/docs/protocol/20-damage.md §3):
// inflicted by every outgoing hit, shock as increased damage taken, chill and freeze in the monster AI, and their buffs.
public static partial class Game
{
    // Raw monster effects omit the combined chance already included in player and minion panel totals.
    static int MonsterHitAilmentStat(MonsterModEffects effects, uint stat) =>
        stat is Stat.ChanceToFreezePct or Stat.ChanceToShockPct
            ? ActorScale.Saturate((long)effects[stat] + effects[Stat.ChanceToFreezeShockIgnitePct])
            : effects[stat];

    static int UnappliedAilmentDurationPct(Player? player, string recentEvent, Func<uint, int> get)
    {
        int bonus = get(Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently);
        return bonus != 0 && player is not null && !player.RecentEvents.Happened(recentEvent, AreaTime(player))
            ? bonus : 0;
    }

    static void ApplyRetaliationAilmentDuration(IDictionary<uint, int> stats)
    {
        uint duration = Stat.BaseAllAilmentDurationPlusPct;
        if (stats.TryGetValue(Stat.RetaliationSkillsAllAilmentDurationPlusPct, out int increased) && increased != 0)
            stats[duration] = ActorScale.Add(duration, stats.TryGetValue(duration, out int cur) ? cur : 0, increased);
    }

    static Func<uint, int> SupportedAilmentStats(Player player, ushort skillId,
        IReadOnlyDictionary<uint, int> playerStats, SupportedHitInputs? capturedInputs)
    {
        if (capturedInputs is not null) return capturedInputs.Get;
        var skill = SupportedSkill(player, skillId);
        var merged = MergeSkillStats(playerStats, skill.Stats);
        if (SkillsFor(player).IsRetaliation(skill.Effect)) ApplyRetaliationAilmentDuration(merged);
        return merged.GetValueOrDefault;
    }

    /// <summary>The factor on damage a monster takes: its mods' increased damage taken, its shock, Glacial Wave's chill and
    /// the player's debuffs on it (his taunt's on every type, his enemy auras' on <paramref name="elemental"/> damage, his
    /// Withered on <paramref name="chaos"/> damage), added together (PoB DamageTaken, ElementalDamageTaken and
    /// ChaosDamageTaken INC), then a spell's less damage taken.</summary>
    public static double MonsterDamageTaken(SpawnedMonster m, bool spell, double now, bool elemental = false, bool hit = false,
        bool chaos = false) => MonsterDamageTaken(m, spell, now, elemental, hit, chaos, 0);

    /// <summary>Distinguishes damage over time from non-hit damage such as a reflected Molten Shell burst.</summary>
    public static double MonsterDamageTaken(SpawnedMonster m, bool spell, double now, bool elemental, bool hit,
        bool chaos, bool overTime) => MonsterDamageTaken(m, spell, now, elemental, hit, chaos, 0, overTime);

    static double MonsterDamageTakenBase(SpawnedMonster m, bool spell, double now, bool hit, bool overTime,
        int? maimTaken, int? mineAuraTaken, out double multiplier)
    {
        multiplier = MonsterToughnessFactor(m.Effects) * (hit ? EnemyFortificationHitFactor(m, now) : 1);
        double ailmentTaken = m.Ailments.HasAny
            ? m.Ailments.Magnitude(Kind.Shock, now) + m.Ailments.ChillDamageTakenPct(now) + m.Ailments.FrozenDamageTakenPct(now)
            : 0;
        return ailmentTaken
            + m.TakenFromPlayer.All
            + (overTime ? m.Effects[Stat.DegenEffectPlusPct] : 0) + (hit ? HitDebuffTaken(m, spell, now) : 0)
            + GlacialCageTakenPct(m, now) + MistyReflectionDamageTaken(m, now) + (mineAuraTaken ?? StormblastDamageTaken(m, now))
            + (overTime ? maimTaken ?? (MaimDotTaken.TryGetValue(m, out var maim) ? maim.Strongest(now) : 0) : 0)
            + m.SpiderWebs.Taken(now)
            + m.Ignites.DamageTaken(now)
            + PerAilmentTypeTakenPct(m, now)
            + (m.HasCurses ? m.Curses.DamageTaken(now)
                + m.Curses.DelayedStat(Stat.EnemiesPacifiedByYouTakePlusPctDamage, now)
                + (m.Life * 2L <= m.MaxLife ? m.Curses[Stat.DamageTakenPlusPctOnLowLife] : 0) : 0)
            + MaledictionPct(m, now)
            + BrandMonsterTakenPctLocked(m)
            + SurveillanceTakenPct(m) + BannerDamageTaken(m) + FreezeDamageTakenPct(m, now) + SabotageMineTakenPct(m);
    }

    static double MonsterDamageTaken(SpawnedMonster m, bool spell, double now, bool elemental, bool hit,
        bool chaos, double increasedPct, bool overTime = false, int? maimTaken = null, int? mineAuraTaken = null)
    {
        double baseTaken = MonsterDamageTakenBase(m, spell, now, hit, overTime, maimTaken, mineAuraTaken, out double multiplier);
        double extra = increasedPct
            + (elemental ? m.TakenFromPlayer.Elemental + m.Effects[Stat.ElementalDamageTakenPlusPct] : 0)
            + (chaos ? WitheredTaken(m, now) + Math.Max(VaalBlightChaosTaken(m, now), HinderChaosDamageTakenPct(m, now)) : 0);
        return m.Effects.DamageTaken(spell, baseTaken + extra) * multiplier;
    }

    static MonsterElementalAilments.ShockRules MonsterShockRules(Func<uint, int> get) =>
        new(get(Stat.RaiderShockMaximumEffectOverridePct), get(Stat.RaiderShocksYouApplyCanStackUpTo50Times) != 0 ? 50 : 0);

    static MonsterElementalAilments.HitRules MonsterHitAilmentRules(Func<uint, int> get)
    {
        bool buildup = get(Stat.HoarfrostOnNonFreezingFreezingHit) != 0;
        return new(MonsterShockRules(get), new(buildup ? 20 : 0, buildup ? 10 : 0,
            get(Stat.EnemiesChillAsUnfrozen) != 0 ? 30 : 0)
        {
            DamageTakenPct = (int)Math.Clamp((long)get(Stat.FrozenMonstersTakePctIncreasedDamage)
                + (get(Stat.FrozenMonstersTakeIncreasedDamage) != 0 ? 20 : 0), 0, int.MaxValue),
        });
    }

    static int MaledictionPct(SpawnedMonster monster, double now) =>
        now < monster.MaledictedUntil ||
        (monster.HasCurses && monster.Curses.Malediction(now))
        || monster.Ignites.HasMalediction(now)
        || (monster.HasSourceValues && (monster.HasSourceValue(ProfaneMaledictionSourceKey)
            || monster.HasSourceValue(NearbyMaledictionSourceKey)))
            ? 10 : 0;

    static double SurveillanceTakenPct(SpawnedMonster monster)
    {
        if (!monster.HasSourceValues) return 0;
        double total = 0;
        foreach (var (_, value) in monster.SourceValues(SurveillanceDamageTaken)) total += value;
        return total;
    }

    // Cold Mastery: permanent increased damage taken for each second the player has frozen it, up to 50%. Per player: the
    // percent banked by earlier freezes and the freeze that runs now, which counts only its elapsed time. It is kept on
    // the monster for its life, so it outlasts the player leaving the instance. A freeze removed early still counts to
    // the end of its duration.
    readonly record struct FrozenBy(uint Source, double Banked, double From, double Until, int PctPerSecond)
    {
        public double Pct(double now) => Math.Min(FreezeDamageTakenCap,
            Banked + Math.Max(0, Math.Min(now, Until) - From) * PctPerSecond);
    }
    sealed class FreezeHistory
    {
        public readonly Lock Gate = new();
        public volatile FrozenBy[] Entries = [];
    }
    const double FreezeDamageTakenCap = 50;
    static readonly RuleTable<SpawnedMonster, FreezeHistory> FrozenByPlayers = new();
    // Set by the first Cold Mastery freeze, so every hit and damage over time tick skips the table until one exists.
    static volatile bool AnyFrozenByPlayers;

    static void AccrueFreezeDamageTaken(SpawnedMonster m, uint source, int pctPerSecond, double from, double until)
    {
        if (until <= from) return;
        AnyFrozenByPlayers = true;
        var history = FrozenByPlayers.GetOrCreateValue(m);
        lock (history.Gate)
        {
            var current = history.Entries;
            for (int i = 0; i < current.Length; i++)
            {
                if (current[i].Source != source) continue;
                var earlier = current[i];
                var updated = new FrozenBy[current.Length];
                Array.Copy(current, updated, current.Length);
                // An overlapping refreeze continues the running one, so the overlap counts once.
                updated[i] = new(source, earlier.Pct(from), from,
                    from <= earlier.Until ? Math.Max(until, earlier.Until) : until, pctPerSecond);
                history.Entries = updated;
                return;
            }
            var added = new FrozenBy[current.Length + 1];
            Array.Copy(current, added, current.Length);
            added[current.Length] = new(source, 0, from, until, pctPerSecond);
            history.Entries = added;
        }
    }

    static double SabotageMineTakenPct(SpawnedMonster monster)
    {
        if (!monster.HasSourceValues) return 0;
        double total = 0;
        foreach (var (_, value) in monster.SourceValues(SabotageMineDamageTaken)) total += value;
        return total;
    }

    static double FreezeDamageTakenPct(SpawnedMonster monster, double now)
    {
        if (!AnyFrozenByPlayers || !FrozenByPlayers.TryGetValue(monster, out var history)) return 0;
        double total = 0;
        foreach (var by in history.Entries) total += by.Pct(now);
        return Math.Min(FreezeDamageTakenCap, total);
    }

    /// <summary>Yoke of Suffering: "Enemies take X% increased Damage for each type of Ailment you have inflicted on them".
    /// Each wearer keeps their own value on the monster (SpawnedMonster.SetSourceValue, EnemyDebuffsTick); the enemy
    /// takes, from every source of damage, the sum over the wearers of each one's value times the types of ailment that
    /// wearer inflicted on it which are still on it.</summary>
    public const string PerAilmentTypeTaken = "ailment_types_apply_damage_taken_+%";

    static double PerAilmentTypeTakenPct(SpawnedMonster m, double now)
    {
        // Every hit's damage taken passes here: a monster no wearer keeps a value on returns before the enumeration.
        if (!m.HasSourceValues) return 0;
        double total = 0;
        foreach (var (source, value) in m.SourceValues(PerAilmentTypeTaken)) total += value * AilmentTypesInflicted(m, source, now);
        return total;
    }

    /// <summary>The ailment types that can qualify a monster for damage modifiers.</summary>
    public enum AilmentType { Ignite, Chill, Freeze, Shock, Bleed, Poison, Scorch, Brittle, Sap }
    static readonly string[] InflictedKeys = ["inflicted_ignite", "inflicted_chill", "inflicted_freeze", "inflicted_shock",
        "inflicted_bleed", "inflicted_poison"];

    static bool AilmentOn(SpawnedMonster m, AilmentType type, double now) => type switch
    {
        AilmentType.Ignite => m.Ignites.IgnitedAt(now),
        AilmentType.Bleed => m.Bleeds.IgnitedAt(now),
        AilmentType.Poison => m.Poisons.Stacks(now) > 0,
        AilmentType.Chill => m.Ailments.Magnitude(Kind.Chill, now) > 0,
        AilmentType.Freeze => m.Ailments.Magnitude(Kind.Freeze, now) > 0,
        AilmentType.Shock => m.Ailments.Magnitude(Kind.Shock, now) > 0,
        _ => m.RuleAilments.Magnitude(AlternateAilmentKey(type), now) > 0,
    };

    static AilmentType TypeOf(Kind kind) => kind switch
    {
        Kind.Chill => AilmentType.Chill,
        Kind.Freeze => AilmentType.Freeze,
        _ => AilmentType.Shock,
    };

    /// <summary>The types of ailment on a monster at <paramref name="now"/> that the player with Id
    /// <paramref name="source"/> inflicted: their own ailment of that type has not run out (InflictedLocked) and the
    /// monster still has the type.</summary>
    public static int AilmentTypesInflicted(SpawnedMonster m, uint source, double now)
    {
        int count = 0;
        for (var type = AilmentType.Ignite; type <= AilmentType.Sap; type++)
            if (AilmentInflictedBy(m, source, type, now)) count++;
        return count;
    }

    static bool AilmentInflictedBy(SpawnedMonster monster, uint source, AilmentType type, double now) =>
        type >= AilmentType.Scorch ? monster.RuleAilments.ActiveFrom(AlternateAilmentKey(type), source, now)
            : monster.SourceMarked(source, InflictedKeys[(int)type], now) && AilmentOn(monster, type, now);

    static int AlternateAilmentKey(AilmentType type) => (int)AlternateKind.Scorch + (int)type - (int)AilmentType.Scorch;

    /// <summary>Records that this player (their hit, or their own totem's, trap's or mine's) inflicted an ailment of
    /// <paramref name="type"/> on a monster lasting until <paramref name="until"/>. A minion's ailments are not its
    /// owner's. Under the Monsters lock.</summary>
    const string PoisonedChaosResistance = "poisoned_chaos_resistance";
    const string PoisonedPhysicalToChaos = "poisoned_physical_to_chaos";

    public static void InflictedLocked(Player player, SpawnedMonster m, AilmentType type, double until) =>
        InflictedLocked(player, m, type, until, countAsInflicted: true, playerStats: null);

    static int PoisonedPhysicalToChaosPct(SpawnedMonster target, double now)
    {
        if (!target.HasSourceValues || target.Poisons.Stacks(now) == 0) return 0;
        int conversion = 0;
        foreach (var (source, value) in target.SourceValues(PoisonedPhysicalToChaos))
            if (target.SourceMarked(source, InflictedKeys[(int)AilmentType.Poison], now))
                conversion = Math.Max(conversion, value);
        return Math.Min(100, conversion);
    }

    internal static void InflictedLocked(Player player, SpawnedMonster m, AilmentType type, double until, bool countAsInflicted,
        IReadOnlyDictionary<uint, int>? playerStats = null, bool wasNotChilledBefore = false)
    {
        m.MarkSource(player.Id, InflictedKeys[(int)type], until);
        if (countAsInflicted) GainHeraldHivePressureLocked(player);
        if (type == AilmentType.Poison)
        {
            m.SetSourceValue(player.Id, PoisonedChaosResistance,
                playerStats?.GetValueOrDefault(Stat.EnemiesPoisonedByYouChaosResistancePlusPct)
                    ?? PlayerStat(player, Stat.EnemiesPoisonedByYouChaosResistancePlusPct));
            m.SetSourceValue(player.Id, PoisonedPhysicalToChaos,
                playerStats?.GetValueOrDefault(Stat.EnemiesPoisonedByYouHavePhysicalDamagePctConvertedToChaos)
                    ?? PlayerStat(player, Stat.EnemiesPoisonedByYouHavePhysicalDamagePctConvertedToChaos));
        }
        if (!countAsInflicted || !m.Hostile) return;
        bool rules = EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Inflict);
        if (!rules && !GameEvents.Combat.Any) return;
        var lastByPlayer = InflictRaised.GetOrCreateValue(m);
        if (!lastByPlayer.TryGetValue(player.Id, out var last))
            lastByPlayer[player.Id] = last = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity,
                double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
        double at = ProjectileWorldTime(player);
        if (at - last[(int)type] < 0.25) return;
        last[(int)type] = at;
        var inflict = new ChargeEvent.Inflict(InflictNames[(int)type])
        {
            Monster = m, MonsterId = m.ObjectId, WasNotChilledBefore = wasNotChilledBefore,
            Depth = TriggerDepth,
        };
        if (rules) EffectRules.Run(player, inflict);
        GameEvents.RaiseCombat(player, inflict);
    }

    static readonly string[] InflictNames = ["ignite", "chill", "freeze", "shock", "bleed", "poison"];
    static readonly RuleTable<SpawnedMonster, Dictionary<uint, double[]>> InflictRaised = new();

    static int PoisonedChaosResistancePct(SpawnedMonster target, double now)
    {
        if (!target.HasSourceValues || target.Poisons.Stacks(now) == 0) return 0;
        int weakestResistance = 0;
        foreach (var (source, value) in target.SourceValues(PoisonedChaosResistance))
            if (target.SourceMarked(source, InflictedKeys[(int)AilmentType.Poison], now))
                weakestResistance = Math.Min(weakestResistance, value);
        return weakestResistance;
    }

    /// <summary><see cref="InflictedLocked(Player, SpawnedMonster, AilmentType, double)"/> for a chill, freeze or
    /// shock the player's hit or effect put on it (null: none).</summary>
    public static void InflictedLocked(Player player, SpawnedMonster m, MonsterElementalAilments.Effect? effect) =>
        InflictedLocked(player, m, effect, countAsInflicted: true, playerStats: null);

    internal static void InflictedLocked(Player player, SpawnedMonster m, MonsterElementalAilments.Effect? effect, bool countAsInflicted,
        IReadOnlyDictionary<uint, int>? playerStats = null, bool recoverOnNewChill = true, bool wasNotChilledBefore = false)
    {
        if (effect is null) return;
        bool startsChill = wasNotChilledBefore || (effect.Kind == Kind.Chill && effect.StartsChill);
        InflictedLocked(player, m, TypeOf(effect.Kind), effect.Until, countAsInflicted, playerStats, startsChill);
        if (effect.Kind == Kind.Chill)
        {
            player.RecentEvents.Record(StatConditions.ChilledEnemy, effect.From);
            RecordGlacialCageChill(player, m, effect.From, effect.Until, playerStats);
            if (countAsInflicted && recoverOnNewChill) RecoverLifeOnNewChillLocked(player, m, effect, playerStats);
        }
    }

    static void RecoverLifeOnNewChillLocked(Player player, SpawnedMonster monster, MonsterElementalAilments.Effect effect,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        if (!effect.StartsChill) return;
        RecoverLifeOnNewChillLocked(player, monster, playerStats);
    }

    static void RecoverLifeOnNewChillLocked(Player player, SpawnedMonster monster, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        if (!monster.Hostile || player.PlayerLife == 0) return;
        var stats = playerStats ?? PlayerStatValues(player);
        int percent = stats.GetValueOrDefault(Stat.RecoverPctLifeWhenYouChillANonChilledEnemy);
        if (percent <= 0 || LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)) return;
        var leech = LeechOf(player);
        uint before = player.PlayerLife;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before,
            player.PlayerMaxLife * (double)percent / 100, ref leech.LifeInstantCarry, minimum: 1);
        if (player.PlayerLife == before) return;
        leech.InstantLifeChanged = true;
        TrimLeechLocked(player);
    }

    sealed class GlacialCageChill(double from, int perSecond)
    {
        double earned, since = from;
        public int PerSecond = perSecond;
        public double DirectUntil = from;
        public readonly Dictionary<ulong, double> Auras = [];

        public double Taken(double now)
        {
            double until = DirectUntil;
            foreach (double end in Auras.Values) until = Math.Max(until, end);
            return Math.Min(10, earned + Math.Max(0, Math.Min(now, until) - since) * PerSecond);
        }

        public void Settle(double now)
        {
            if (now <= since) return;
            earned = Taken(now);
            since = now;
            List<ulong>? expired = null;
            foreach (var (aura, until) in Auras)
                if (until <= now) (expired ??= []).Add(aura);
            if (expired is not null)
                foreach (ulong aura in expired) Auras.Remove(aura);
        }
    }

    static readonly RuleTable<SpawnedMonster, Dictionary<uint, GlacialCageChill>> GlacialCageChills = new();

    static void RecordGlacialCageChill(Player player, SpawnedMonster monster, double from, double until,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        int perSecond = playerStats?.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill)
            ?? PlayerStat(player, Stat.PermanentDamagePlusPctPerSecondOfChill);
        if (perSecond <= 0 || until <= from) return;
        var state = GlacialCageChillFor(monster, player.Id, from, perSecond);
        state.DirectUntil = Math.Max(state.DirectUntil, until);
    }

    static GlacialCageChill GlacialCageChillFor(SpawnedMonster monster, uint owner, double now, int perSecond)
    {
        var sources = GlacialCageChills.GetOrCreateValue(monster);
        if (!sources.TryGetValue(owner, out var state)) sources.Add(owner, state = new(now, perSecond));
        state.Settle(now);
        state.PerSecond = perSecond;
        return state;
    }

    static void RecordGlacialCageAuraChill(SpawnedMonster monster, uint owner, ulong aura, double now, double until,
        int perSecond)
    {
        if (perSecond > 0 && until > now)
            GlacialCageChillFor(monster, owner, now, perSecond).Auras[aura] = until;
        else EndGlacialCageAuraChill(monster, owner, aura, now);
    }

    static void EndGlacialCageAuraChill(SpawnedMonster monster, uint owner, ulong aura, double now)
    {
        if (!GlacialCageChills.TryGetValue(monster, out var sources) || !sources.TryGetValue(owner, out var state)
            || !state.Auras.ContainsKey(aura)) return;
        state.Settle(now);
        state.Auras.Remove(aura);
    }

    static int GlacialCageTakenPct(SpawnedMonster monster, double now)
    {
        if (!double.IsFinite(now) || !GlacialCageChills.TryGetValue(monster, out var sources)) return 0;
        double strongest = 0;
        foreach (var source in sources.Values) strongest = Math.Max(strongest, source.Taken(now));
        return (int)Math.Floor(strongest + 1e-9);
    }

    static void RetimeGlacialCageChills(SpawnedMonster monster, double now, double previousRate, double newRate)
    {
        if (!GlacialCageChills.TryGetValue(monster, out var sources)) return;
        foreach (var state in sources.Values)
        {
            state.Settle(now);
            state.DirectUntil = RecipientEffectTime.RetimedDeadline(state.DirectUntil, now, previousRate, newRate);
            foreach (ulong aura in state.Auras.Keys.ToArray())
                state.Auras[aura] = RecipientEffectTime.RetimedDeadline(state.Auras[aura], now, previousRate, newRate);
        }
    }

    static void EndGlacialCageChills(SpawnedMonster monster, double now)
    {
        if (!GlacialCageChills.TryGetValue(monster, out var sources)) return;
        foreach (var state in sources.Values)
        {
            state.Settle(now);
            state.DirectUntil = now;
            state.Auras.Clear();
        }
    }

    static void RefreshGlacialCageChills(SpawnedMonster monster, double now)
    {
        if (!GlacialCageChills.TryGetValue(monster, out var sources)) return;
        foreach (var (source, state) in sources)
            if (state.DirectUntil > now)
            {
                state.Settle(now);
                state.DirectUntil = monster.Ailments.AppliedUntil(Kind.Chill, source, now);
            }
    }

    /// <summary>A proliferated ailment is its inflicters' too: the source monster's marks of the type pass to the
    /// monster it reached, for no longer than the spread copy lasts.</summary>
    static void ProliferatedMarksLocked(SpawnedMonster from, SpawnedMonster to, AilmentType type, double until)
    {
        string key = InflictedKeys[(int)type];
        foreach (var (source, mark) in from.SourceMarks(key).ToList()) to.MarkSource(source, key, Math.Min(mark, until));
    }

    /// <summary>The shocks a kill of a monster by the player (its life reached 0 from a hit or Righteous Fire) inflicts.
    /// Berek's Respite (shock_X_nearby_enemies_for_2_s_on_killing_shocked_enemy): when it was shocked, each other living
    /// hostile monster within 2 m of it (20 cells, which area of effect does not change) gets an equivalent shock (wiki
    /// Berek's Respite). Within the Tempest (enemy_shock_on_kill): it is shocked through the player's modifiers, and its
    /// corpse spreads that shock by the player's own area of effect. <paramref name="player"/> is the caller's
    /// CharacterPlayerStats, so a kill computes no stats of its own. In the area's frame.</summary>
    public static void ShockOnKillLocked(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        // Before Within the Tempest's, which comes after the death.
        if (Get(Stat.ShockXNearbyEnemiesFor2SOnKillingShockedEnemy) != 0 && m.Ailments.ShockAtDeath(now) is { } shock)
        {
            var at = m.Walk.Position(now);
            foreach (var other in player.Area.Monsters.Values)
                if (!ReferenceEquals(other, m) && !other.Dead && other.Hostile && Dist(other.Walk.Position(now), at) <= 20)
                {
                    other.Ailments.Equivalent(m.Ailments, shock, now, name => other.Effects[name]);
                    InflictedLocked(player, other, AilmentType.Shock, shock.Until);
                    player.ProjectileRuntime?.GalvanicOnShock(other, now);
                }
        }
        if (Get(Stat.EnemyShockOnKill) != 0
            && m.Ailments.ShockOnKill(now, Get, name => m.Effects[name],
                AilmentArea(Get, _ => 0, spell: false), MonsterShockRules(Get)) is { } killShock)
        {
            InflictedLocked(player, m, killShock);
            player.ProjectileRuntime?.GalvanicOnShock(m, now);
        }
        IgniteOnKillProliferateLocked(player, m, playerStats, now);
    }

    static IEnumerable<SpawnedMonster> BlockAilmentTargets(Player player, double now, double radius)
    {
        var here = player.Walk.Position(now);
        foreach (var (_, target) in player.Area.MonstersNear(here, radius))
            if (target is { Hostile: true, Life: > 0, Dead: false, EntranceGrace: false, Invulnerable: false }
                && Dist(target.Walk.Position(now), here) <= radius)
                yield return target;
    }

    /// <summary>The chills and shocks without damage (MonsterElementalAilments.WithoutDamage) a monster hit that lands on
    /// the player puts on its monster: "Chill Enemy for X seconds when Hit, reducing their Action Speed by 30%" (The
    /// Pandemonius) on every one, blocked too, as Brine Bound's freeze, and "X% chance to Chill/Shock Attackers for 4
    /// seconds on Block" on a blocked one, each on its own roll of AreaRng(conn) so the incoming hit's draws stay in order.
    /// Each spreads by the player's area modifier, as Within the Tempest's shock.
    /// </summary>
    public static void AilmentsWhenHitLocked(Player player, SpawnedMonster m, Func<uint, int> playerStats, bool blocked, double now, Random random)
    {
        int Target(uint name) => m.Effects[name];
        double area = AilmentArea(playerStats, _ => 0, spell: false);
        if (playerStats(Stat.ChillEnemyWhenHitDurationMs) is > 0 and int ms)
            InflictedLocked(player, m, m.Ailments.WithoutDamage(Kind.Chill, ms / 1000.0, now, playerStats, Target, area, stated: 30));
        bool enemy = m is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Invulnerable: false };
        if (enemy && RandomRolls.Chance(playerStats(Stat.ApplyCoveredInAshToAttackerWhenHitPct), 100, random))
        {
            m.CoveredInAshUntil = Math.Max(m.CoveredInAshUntil, now + HitDebuffSeconds / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
        if (!blocked) return;
        if (enemy && playerStats(Stat.PermanentlyIntimidateEnemyOnBlock) != 0)
            ApplyIntimidateLocked(m, now, double.PositiveInfinity,
                playerStats(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), playerStats);
        if (!ItemEffectRules.Enabled && playerStats(Stat.NearbyEnemiesChilledOnBlock) != 0)
            foreach (var target in BlockAilmentTargets(player, now, Slayer.NearbyRadius))
                InflictedLocked(player, target, target.Ailments.WithoutDamage(Kind.Chill, 4, now, playerStats,
                    name => target.Effects[name], area));
        if (playerStats(Stat.ScorchEnemiesInCloseRangeOnBlock) != 0)
            foreach (var target in BlockAilmentTargets(player, now, TargetAccuracy.CloseRangeCells))
                if (AlternateAilmentWithoutHit(target.RuleAilments, AlternateKind.Scorch, now, playerStats,
                    name => target.Effects[name]) is not null)
                    GainHeraldHivePressureLocked(player);
        AlternateAilmentsOnBlockLocked(player, m, playerStats, now);
        if (RandomRolls.Chance(playerStats(Stat.ChillAttackersFor4SecondsOnBlockPctChance), 100, random))
            InflictedLocked(player, m, m.Ailments.WithoutDamage(Kind.Chill, 4, now, playerStats, Target, area));
        if (RandomRolls.Chance(playerStats(Stat.ShockAttackersFor4SecondsOnBlockPctChance), 100, random))
        {
            bool unshocked = IsUnshockedLivingEnemy(m, now);
            if (m.Ailments.WithoutDamage(Kind.Shock, 4, now, playerStats, Target, area,
                stated: null, rules: MonsterShockRules(playerStats)) is { } shock)
            {
                InflictedLocked(player, m, shock);
                player.ProjectileRuntime?.GalvanicOnShock(m, now);
                if (unshocked) player.RecentEvents.RecordAmount(ShockedUnshockedEnemy, now);
            }
        }
    }

    /// <summary>The ailments an ailment without damage can be for the effect rules' "ailment".</summary>
    public static bool AttackerAilment(string ailment) => ailment is "chill" or "shock" or "freeze" or "scorch" or "brittle" or "sap";

    /// <summary>An ailment without damage on the monster whose hit reached the player (the effect rules' "ailment").</summary>
    public static void AilmentOnAttackerLocked(Player player, SpawnedMonster m, string ailment, double seconds, double stated,
        Func<uint, int> playerStats, double now)
    {
        if (m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable
            || m.EntranceGrace || BanditChoices.IsProtectedLeader(player, m)) return;
        int Target(uint name) => m.Effects[name];
        double area = AilmentArea(playerStats, _ => 0, spell: false);
        switch (ailment)
        {
            case "chill" or "shock":
                InflictedLocked(player, m, m.Ailments.WithoutDamage(ailment == "chill" ? Kind.Chill : Kind.Shock, seconds, now, playerStats,
                    Target, area, stated > 0 ? (int)Math.Round(stated) : null));
                break;
            case "freeze": InflictedLocked(player, m, m.Ailments.Freeze(seconds, now, playerStats, Target, area)); break;
            case "scorch" or "brittle" or "sap":
                var kind = ailment switch { "scorch" => AlternateKind.Scorch, "brittle" => AlternateKind.Brittle, _ => AlternateKind.Sap };
                if (!m.EntranceGrace && AlternateAilmentWithoutHit(m.RuleAilments, kind, now, playerStats, Target) is not null)
                    GainHeraldHivePressureLocked(player);
                break;
        }
    }

    static bool IsUnshockedLivingEnemy(SpawnedMonster monster, double now) =>
        monster is { Hostile: true, Dead: false, Life: > 0 } && monster.Ailments.Magnitude(Kind.Shock, now) <= 0;

    /// <summary>The area of effect modifier a hit's shock spreads by (SkillArea.Modifier): the player's panel total
    /// skill_area_of_effect_+% (which holds the player's base form, so that is left out, as AreaPlayerStats does) and the
    /// skill's own stats.</summary>
    public static uint AilmentThresholdOf(SpawnedMonster monster)
    {
        uint baseLife = monster.MaxLifeWithoutParty ?? monster.MaxLife;
        double scale = MonsterAilmentThresholdScaling;
        long threshold = scale > 0 && monster.Variety is { } variety
            ? Math.Max(1L, (long)Math.Round(Monsters.AilmentThreshold(variety, monster.Level, baseLife) * scale))
            : baseLife;
        return (uint)Math.Min(uint.MaxValue, threshold);
    }

    static double AilmentArea(Func<uint, int> player, Func<uint, int> skill, bool spell) =>
        SkillArea.Modifier(name => (name == SkillArea.BaseIncreased ? 0 : player(name)) + skill(name), spell);

    /// <summary>Proliferation, once per AI tick before the buffs are sent: every living hostile monster within a
    /// spreading chill's, freeze's or shock's own radius (cells, 10 to the metre) of the monster it is on, a corpse
    /// included, has the strongest of each kind that reaches it until that ends (MonsterElementalAilments.Proliferated).
    /// In the area's frame.</summary>
    static void ProliferateLocked(Player player, double now)
    {
        if (!MonsterElementalAilments.AnySpreadAdded && !player.Area.HasProliferatedAilments) return;
        List<(SpawnedMonster M, (int X, int Y) At, MonsterElementalAilments.Effect Ailment)>? sources = null;
        foreach (var m in player.Area.Monsters.Values)
            if (!m.Ailments.Idle)
                foreach (var ailment in m.Ailments.Spreading(now))
                    (sources ??= []).Add((m, m.Walk.Position(now), ailment));
        if (sources is null && !player.Area.HasProliferatedAilments) return;
        player.Area.HasProliferatedAilments = sources is not null;
        foreach (var m in player.Area.Monsters.Values)
        {
            bool reached = sources is not null && !m.Dead && m.Hostile;
            var at = reached ? m.Walk.Position(now) : default;
            for (var kind = Kind.Chill; kind <= Kind.Shock; kind++)
            {
                var reaching = reached ? sources!.Where(s => s.Ailment.Kind == kind && !ReferenceEquals(s.M, m)
                    && Dist(s.At, at) <= s.Ailment.Spread).ToList() : [];
                var chosen = reaching.Count == 0 ? default : reaching.MaxBy(s => (s.Ailment.Magnitude, s.Ailment.Until));
                // A weaker Bonechill can still increase cold damage taken under a stronger ordinary chill.
                MonsterElementalAilments.Effect? coldTaken = chosen.Ailment is { ColdTaken: true } marked ? marked : null;
                if (kind == Kind.Chill && coldTaken is null)
                    foreach (var (_, _, ailment) in reaching)
                        if (ailment.ColdTaken && (coldTaken is null
                            || (ailment.Magnitude, ailment.Until).CompareTo((coldTaken.Magnitude, coldTaken.Until)) > 0))
                            coldTaken = ailment;
                m.Ailments.Proliferated(kind, chosen.M is null ? null : chosen.Ailment, name => m.Effects[name],
                    coldTaken);
                if (chosen.M is not null) ProliferatedMarksLocked(chosen.M, m, TypeOf(kind), chosen.Ailment.Until);
            }
        }
    }

    /// <summary>Ignite proliferation, once per AI tick: every living hostile monster that can be ignited, within a
    /// spreading ignite's own radius (cells) of the monster it is on, a corpse included, burns with the strongest that
    /// reaches it (MonsterIgnites.Proliferated). A monster that starts burning from it gets the ignited buff. Under the
    /// Monsters lock.</summary>
    static void ProliferateIgnitesLocked(Player player, double now)
    {
        if (!MonsterIgnites.AnySpreadAdded && !player.Area.HasProliferatedIgnites) return;
        List<(uint Id, (int X, int Y) At, MonsterIgnites.SpreadingIgnite Ignite, int PhysicalConversion)>? sources = null;
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (!m.Ignites.MaySpread) continue;
            // A shattered or consumed corpse is gone: its retained ignites retire, and the copies it gave end below.
            if (m.Dead && (m.Ailments.Shattered || m.CorpseConsumed))
            {
                m.Ignites.RetireCorpse();
                continue;
            }
            foreach (var (ignite, conversion) in m.Ignites.SpreadingIgnitesWithPhysicalConversion(now))
                (sources ??= []).Add((id, m.Walk.Position(now), ignite, conversion));
        }
        if (sources is null && !player.Area.HasProliferatedIgnites) return;
        player.Area.HasProliferatedIgnites = sources is not null;
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (sources is null && m.Ignites.Idle) continue;
            MonsterIgnites.SpreadingIgnite? best = null;
            uint from = 0;
            int conversion = 0;
            var e = m.Mods.Effects;
            if (sources is not null && !m.Dead && m.Life > 0 && m.Hostile && !m.Invulnerable
                && e[Stat.ImmuneToIgnite] == 0 && e[Stat.CannotBeIgnited] == 0)
            {
                var at = m.Walk.Position(now);
                foreach (var s in sources)
                    if (s.Id != id && Dist(s.At, at) <= s.Ignite.Radius && (best is not { } b
                        || (s.Ignite.DamagePerSecond, s.Ignite.Until).CompareTo((b.DamagePerSecond, b.Until)) > 0))
                        (best, from, conversion) = (s.Ignite, s.Id, s.PhysicalConversion);
            }
            bool showing = m.Ignites.Buff is not null;
            bool started = m.Ignites.ApplySpreadWithPhysicalConversion(best, conversion, now);
            if (best is { Owner: { } owner } spread)
                m.MarkSource(owner.Id, InflictedKeys[(int)AilmentType.Ignite], spread.Until);
            if (!started || showing) continue;
            player.Area.ActiveIgniteMonsters.Add(id);
            string log = $"monster 0x{id:x} ({m.Label}) ignited by proliferation from 0x{from:x}: {best!.Value.DamagePerSecond:0.#}/s for {best.Value.Until - now:0.##} s";
            Console.WriteLine($"[gateway] {log}");
            // Not showing yet, so this is the add alone (no old instance to take off).
            ShowDotBuffLocked(player, id, m.Ignites, IgnitedBuffRow, now);
        }
    }

    /// <summary>Increased/reduced action speed adds with chill; less action speed (Temporal Chains) multiplies it.
    /// Freeze stops actions, while Unstoppable floors the final factor at the base value without discarding haste.</summary>
    public static double MonsterActionFactor(SpawnedMonster m, double now) => MonsterActionFactor(m, now, freeze: true);

    static readonly string[] MonsterActionSpeedInputs = ["frozen", "slow_pct", "received_factor", "cap_90", "floor"];

    static double MonsterActionFactor(SpawnedMonster m, double now, bool freeze)
    {
        if (freeze && MonsterPetrifiedByStatue(m, now)) return 0;
        bool isFrozen = freeze && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0;
        double slowPct = isFrozen ? 0 : m.Effects[Stat.ActionSpeedMinusPct] + PetrificationStatueGazeSlowPct(m, now)
            + GlimpseOfEternityActionSlowPct(m, now)
            + m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now);
        double received = now < m.ReceivedActionUntil ? m.ReceivedActionFactor : 1;
        double factor = isFrozen ? 0 : (1 - slowPct / 100.0) * received;
        bool cap90 = m.Effects[Stat.ActionSpeedIsAtMost90Pct] > 0;
        if (cap90) factor = Math.Min(factor, 0.9);
        // A row-stated floor (CannotBeSlowedBelowValueBosses: "Action Speed cannot be modified to below 50% of base
        // value") holds against freeze, chill, and every other slow (except petrification statues above).
        // Looked up only when slowed below base, so unslowed monsters pay nothing.
        double floor = m.Effects[Stat.ActionSpeedCannotBeReducedBelowBase] > 0 || m.ReceivedActionFloor ? 1 : 0;
        if (factor < 1 && BossMods.ActionFloor(m.Variety) is double actionFloor) floor = Math.Max(floor, actionFloor);
        double code = Math.Max(floor, factor);
        if (!Quantities.HasOverrides) return code;
        double result = Quantities.OfDouble("monster_action_speed_factor", code, MonsterActionSpeedInputs,
            [isFrozen ? 1 : 0, slowPct, received, cap90 ? 1 : 0, floor]);
        return Math.Max(floor, cap90 ? Math.Min(result, 0.9) : result);
    }

    /// <summary>Maim's relative walk factor and the movement_velocity_+% the client should hold. Maim adds -30 into the
    /// monster's existing increased/reduced movement bucket; it never overwrites the speed roll or another modifier.</summary>
    public static (double Factor, int Pct) MaimedMovementFactor(SpawnedMonster m, double now) => MaimedMovementFactor(m, now, 0);

    static (double Factor, int Pct) MaimedMovementFactor(SpawnedMonster m, double now, int groundHinder, int tarSlow = 0)
    {
        int onslaught = m.TemporaryStats.ContainsKey(EnemyOnslaughtKey) ? EnemyOnslaughtSpeed : 0;
        int basePct = m.Effects.MovementPct - onslaught;
        int maimPct = EnemyMaimed(m, now) ? -30 : 0;
        if (StrongMaims.TryGetValue(m, out var maims)) maimPct = Math.Min(maimPct, -maims.Strongest(now));
        // The totem notable's local stat specifies 25%. The common 30% Hinder can expire independently.
        int timedHinder = Math.Max(m.HinderedUntil > now ? 30 : 0, m.TotemHinderedUntil > now ? 25 : 0);
        int hinderPct = Math.Max(Math.Max(groundHinder, Math.Max(SpiderHinder(m, now), timedHinder)),
            Math.Max(WitherHinder(m, now), BlightHinder(m, now).Slow));
        int lowLife = MonsterOnLowLife(m) ? m.Effects[Stat.MovementVelocityPlusPctWhenOnLowLife] : 0;
        int shockMove = m.Ailments.ShockSpeedModifiers(now).Movement;
        int totalPct = basePct + onslaught + maimPct - hinderPct - tarSlow + lowLife + shockMove;
        bool debilitated = now < m.DebilitatedUntil;
        if (debilitated) totalPct = ActorScale.Saturate((100L + totalPct) * (100 + DebilitateMovementPct) / 100 - 100);
        if ((maimPct != 0 || hinderPct != 0 || tarSlow != 0 || lowLife != 0 || shockMove != 0 || debilitated)
            && m.Effects[Stat.MovementSpeedCannotBeReducedBelowBase] > 0)
            totalPct = Math.Max(0, totalPct);
        double Movement(double pct) => m.Variety is { } variety
            ? MonsterSpeedRoll.Factor(m.SpeedRoll) * Math.Max(1, variety.MovementSpeed * (100 + pct) / 100.0)
            : Math.Max(.01, 1 + pct / 100.0);
        int run = MonsterSkills.BramblebackRunningPct(m, now);
        if (run != 0)
            totalPct = ActorScale.Saturate((100L + totalPct) * (100 + run) / 100 - 100);
        double before = Movement(m.Mods.Effects.MovementPct);
        double after = Movement(totalPct);
        return (after / before, totalPct);
    }

    /// <summary>
    /// A player hit that landed inflicts its ailments (MonsterElementalAilments.Inflict) from the damage the monster took
    /// per type: the mitigated packet × its damage taken × the critical multiplier on a critical strike. The threshold is
    /// its maximum life (wiki: equal to it for most monsters). <paramref name="player"/> is CharacterPlayerStats,
    /// <paramref name="skill"/> the skill's own stats; both count. In the area's frame, after the hit's damage, so the
    /// hit does not gain from its own shock.
    /// A killing hit's ailments stay on the corpse (wiki Ailment: a killing hit that inflicts an elemental ailment counts
    /// as killing an affected enemy; Elemental proliferation goes on from corpses), then the kill's own shock (Within the
    /// Tempest), unless the monster shatters; a corpse neither flees nor reflects. A living monster may flee (MonsterFlee), and a Mirrored one puts the
    /// ailments on the player too: at once, or into <paramref name="reflected"/> for the caller to apply after a sweep
    /// whose hits land together (<see cref="ReflectAilmentsLocked"/>). <paramref name="poison"/>: the hit's poison rows
    /// (<see cref="PoisonOnHitLocked"/>); a hit without them does not poison.
    /// </summary>
    public static void AilmentsOnHitLocked(Player player, uint targetId, SpawnedMonster m, DamagePacket mitigated, bool spell,
        bool critical, int criticalMultiplier, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double now, Random random, List<MonsterElementalAilments.Effect>? reflected = null,
        MonsterPoisons.Settings poison = default, ushort sourceSkill = 0, BlindHitInput blind = default, (int X, int Y)? hitOrigin = null,
        bool playerHit = true, int attackerSize = LivingCollision.PlayerSize, bool attackerHasReversedStat = true, SkillPoisonStats poisonSkill = default) =>
        AilmentsOnHitLocked(player, targetId, m, mitigated, spell, critical, criticalMultiplier, playerStats, skill,
            now, random, default(AttackAilmentGains), reflected, poison, sourceSkill, blind, hitOrigin, playerHit,
            attackerSize, attackerHasReversedStat, poisonSkill);

    public static void AilmentsOnHitLocked(Player player, uint targetId, SpawnedMonster m, DamagePacket mitigated, bool spell,
        bool critical, int criticalMultiplier, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double now, Random random, AttackAilmentGains attackGains, List<MonsterElementalAilments.Effect>? reflected = null,
        MonsterPoisons.Settings poison = default, ushort sourceSkill = 0, BlindHitInput blind = default, (int X, int Y)? hitOrigin = null,
        bool playerHit = true, int attackerSize = LivingCollision.PlayerSize, bool attackerHasReversedStat = true, SkillPoisonStats poisonSkill = default) =>
        AilmentsOnHitLocked(player, targetId, m, mitigated, spell, critical, criticalMultiplier, playerStats, skill,
            now, random, attackGains, false, 0, reflected, poison, sourceSkill, blind, hitOrigin, playerHit,
            attackerSize, attackerHasReversedStat, poisonSkill: poisonSkill);

    static void AilmentsOnHitLocked(Player player, uint targetId, SpawnedMonster m, DamagePacket mitigated, bool spell,
        bool critical, int criticalMultiplier, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double now, Random random, int sourceEffect, AttackAilmentGains attackGains = default,
        List<MonsterElementalAilments.Effect>? reflected = null, MonsterPoisons.Settings poison = default,
        ushort sourceSkill = 0, BlindHitInput blind = default, (int X, int Y)? hitOrigin = null,
        bool playerHit = true, int attackerSize = LivingCollision.PlayerSize, bool attackerHasReversedStat = true,
        SkillPoisonStats poisonSkill = default, bool? ownHit = null, bool playerAilmentOwned = true, DecayContact decay = default,
        bool fleeFromHitOrigin = false, string? who = null) =>
        AilmentsOnHitLocked(player, targetId, m, mitigated, spell, critical, criticalMultiplier, playerStats, skill,
            now, random, attackGains, false, 0, reflected, poison, sourceSkill, blind, hitOrigin, playerHit,
            attackerSize, attackerHasReversedStat, sourceEffect: sourceEffect, ownHit: ownHit, poisonSkill: poisonSkill,
            playerAilmentOwned: playerAilmentOwned, decay: decay, fleeFromHitOrigin: fleeFromHitOrigin, who: who);

    sealed class AilmentHitPlan
    {
        public IReadOnlyDictionary<uint, int>? PlayerStats;
        public IReadOnlyDictionary<uint, int>? SkillStats;
        public long GraphRuleRuns = -1;
        public ushort SourceSkill;
        public int SourceEffect;
        public bool Spell;
        public bool WeaponAllDamageChills;

        public int IntimidateChance;
        public int MainHandPhasingChance, OffHandPhasingChance;
        public int BlindChilled;
        public long ShockVsCursed, LightningVsChilled, ColdVsShocked;
        public int Stormrider;
        public bool HasNativeExposure;
        public int WitherAgainstCursed;
        public long SapChilling, ColdSnapSap;
        public bool IsColdSnapOrCreepingFrost;
        public bool HasHolyStrike;
        public int PrismaticBurstChance;
        public int WindburstMetres;
        public int StealChargesPct, RemoveChargesPct;
        public int LoseEsOnCrit, LoseLifeOnCrit;
        public int OnslaughtOnCritMs;
        public int SurgeVsUnique;
        public int SoulInterval;
        public int FrenzyCloseCritChance;
        public bool TinctureWeapon;
        public int SpellShockFrozenPct;
        public long CritNonDamagingEffect;
        public bool PrismaticSap;
        public bool ColdPurist;
        public bool ChillsGrantColdTaken;
        public bool SharedSuffering;
        public bool HasCorrosionOnAttack, HasMadnessOnCrit;
        public bool ChillShattering;
        public int PermanentFreezeDmg;
        public int ChilledGroundOnFreezePct;
        public bool DebilitateOnShock;
        public bool HeraldThunderOnShock;
        public int ConsecratedOnMeleeKillPct;
        public long CursedAilmentChance;
        public int FreezeDurationVsCursed;
        public int UnappliedAilmentDuration;
        public bool ChaosCanIgniteChillShock;
        public bool AlwaysInflictEle;
        public int LocalChillOnHitMs;
        public bool AlwaysShockLowLife;
        public int ChillMinMastery;
        public double AilmentArea;
        public bool HasCritProjKnockback, HasCritKnockback, HasCritWeaponKnockback;
        public bool HasMeleeKnockback, HasShockedCritKnockback, HasBarbedTips;
        public bool HasAnyItemCurseOnHit;
        public bool HasLinkedCurseOnHit;
        public bool IsAttackEffect;
        public bool IsMeleeEffect;
        public bool IsStrikeEffect;
        public MonsterElementalAilments.HitRules HitAilmentRules;
        public MonsterElementalAilments.AttackerSnapshot ElementalNormal;
        public MonsterElementalAilments.AttackerSnapshot ElementalCrit;
        public bool CanUseFastElemental;
        public bool HasAnyAlternateSource;
        public bool HasAnyKnockback;
        public bool HasAnyHitDebuffs;
        public bool HasAnyExposure;
        public bool HasAnyWither;
        public bool ChaosSpell;
        public bool RequiresShieldEffect;
        public bool IsViperStrike;
        public long ViperStrikeUnholyMightChance;
        public long ChanceToTauntBase;
        public long ChanceToTauntProj;
        public int GraspingVinesLifeFlaskLimit;
        public int RetaliationDebilitateMs;
        public int AshVsRareOrUniquePct;
        public int BaseFleeChance;
        public int BleedFleeChance;
        public (int Fire, int Cold, int Lightning) SkillExposure;
        public long FreshPoisonPct;
        public long BleedPoisonMulti;
        public int ElementalSkillPoisonChance;
        public int PoisonReflectedPlayerHitCap;
        public int PoisonReflectedOwnHitCap;
    }

    sealed class AilmentHitPlanCache
    {
        public readonly AilmentHitPlan[] Slots = [new(), new(), new(), new()];
        public int Next;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, AilmentHitPlanCache> AilmentHitPlans = new();
    static readonly List<(AlternateAilment A, RuleAilments.Instance Instance)> EmptyAlternateAilments = [];
    static readonly List<MonsterElementalAilments.Effect> EmptyElementalEffects = [];

    static bool SameSkillStats(IReadOnlyDictionary<uint, int>? a, IReadOnlyDictionary<uint, int>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        foreach (var kv in a)
            if (!b.TryGetValue(kv.Key, out int v) || v != kv.Value) return false;
        return true;
    }

    static AilmentHitPlan GetAilmentHitPlan(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, bool spell, ushort sourceSkill, int sourceEffect, bool weaponAllDamageChills)
    {
        long runs = player.StatsComp.Graph?.RuleRuns ?? -1;
        var cache = AilmentHitPlans.GetOrCreateValue(player);
        var slots = cache.Slots;
        for (int si = 0; si < slots.Length; si++)
        {
            var s = slots[si];
            if (ReferenceEquals(s.PlayerStats, playerStats)
                && s.GraphRuleRuns == runs && s.Spell == spell
                && s.SourceSkill == sourceSkill && s.SourceEffect == sourceEffect
                && s.WeaponAllDamageChills == weaponAllDamageChills
                && SameSkillStats(s.SkillStats, skill))
            {
                s.SkillStats = skill;
                return s;
            }
        }
        var plan = slots[cache.Next];
        cache.Next = (cache.Next + 1) & 3;

        int P(uint k) => playerStats.GetValueOrDefault(k);
        int S(uint k) => skill is not null ? skill.GetValueOrDefault(k) : 0;
        long E(uint k) => (long)P(k) + S(k);

        plan.PlayerStats = playerStats;
        plan.SkillStats = skill;
        plan.GraphRuleRuns = runs;
        plan.Spell = spell;
        plan.SourceSkill = sourceSkill;
        plan.SourceEffect = sourceEffect;
        plan.WeaponAllDamageChills = weaponAllDamageChills;

        plan.IntimidateChance = P(Stat.IntimidateOnHitChanceWithAttacksWhileAtMaximumEnduranceChargesPct);
        plan.MainHandPhasingChance = S(Stat.MainHandChanceToGainPhasingOnHitPct);
        plan.OffHandPhasingChance = S(Stat.OffHandChanceToGainPhasingOnHitPct);
        plan.BlindChilled = Math.Max(0, P(Stat.BlindChilledEnemiesOnHitPct));
        plan.ShockVsCursed = E(Stat.ShockEffectAgainstCursedEnemiesPlusPct);
        plan.LightningVsChilled = E(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies);
        plan.Stormrider = P(Stat.ChanceToGrantPowerChargeOnShockingChilledEnemyPct);
        plan.ColdVsShocked = E(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies);
        plan.HasNativeExposure = E(Stat.PurgeExposeResistPctMatchingHighestElementDamage) < 0;
        plan.WitherAgainstCursed = ActorScale.Saturate(E(Stat.WitheredOnHitChancePctVsCursedEnemies));
        plan.SapChilling = E(Stat.ChanceToSapPctVsEnemiesInChillingAreas);
        plan.ColdSnapSap = E(Stat.CreepingFrostColdSnapChanceToSapPctVsEnemiesInChillingAreas);
        int eff = sourceEffect >= 0 ? sourceEffect : sourceSkill != 0 ? SupportedSkill(player, sourceSkill).Effect : -1;
        var skills = SkillsFor(player);
        plan.IsColdSnapOrCreepingFrost = plan.ColdSnapSap != 0 && eff >= 0 && skills.EffectId(eff) is { } eid
            && (IsColdSnap(eid) || IsCreepingFrost(eid));
        plan.IsAttackEffect = sourceEffect >= 0 && skills.IsAttack(sourceEffect);
        plan.IsMeleeEffect = sourceEffect >= 0 && skills.IsMelee(sourceEffect);
        plan.IsStrikeEffect = sourceEffect >= 0 && skills.IsStrike(sourceEffect);
        plan.HasHolyStrike = !spell && skill is not null && GolemStat(skill, Stat.HolyStrikeAnimatesOwnersMainHandWeapon) != 0;
        plan.PrismaticBurstChance = !spell && sourceSkill != 0 ? S(Stat.TriggerPrismaticBurstOnHitPctChance) : 0;
        plan.WindburstMetres = !spell && sourceSkill != 0 ? S(WindburstDistanceStat) : 0;
        plan.StealChargesPct = P(Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct);
        plan.RemoveChargesPct = P(Stat.RemoveChargesOnHitPct);
        plan.LoseEsOnCrit = P(Stat.LosePctOfEsOnCrit);
        plan.LoseLifeOnCrit = P(Stat.LosePctOfLifeOnCrit);
        plan.OnslaughtOnCritMs = P(Stat.OnslaughtOnCritDurationMs);
        plan.SurgeVsUnique = ActorScale.Saturate(E(Stat.GainArcaneSurgeOnHitVsUniqueEnemyPctChance));
        plan.SoulInterval = !spell && skill is not null && S(Stat.PreventVaalSoulsOnHit) == 0
            ? S(Stat.GainVaalSoulOnHitCooldownMs) : 0;
        plan.FrenzyCloseCritChance = P(Stat.GainFrenzyChargeOnCriticalStrikeAtCloseRangePct);
        plan.TinctureWeapon = !spell && P(Stat.TinctureApplied) != 0;
        plan.SpellShockFrozenPct = spell ? ActorScale.Saturate(E(Stat.SpellChanceToShockFrozenEnemiesPct)) : 0;
        plan.CritNonDamagingEffect = P(Stat.KeystoneElementalOverload) == 0 ? E(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) : 0;
        plan.PrismaticSap = P(Stat.PrismaticSkillsAlwaysInflictSapped) != 0 && eff >= 0 && skills.EffectHasGemTag(eff, "random_element");
        plan.ColdPurist = P(Stat.KeystoneColdPurist) != 0;
        plan.ChillsGrantColdTaken = P(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0
            || S(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        plan.SharedSuffering = P(Stat.KeystoneSharedSuffering) != 0;
        plan.HasCorrosionOnAttack = !spell && P(Stat.AttacksCorrosionOnHitPct) > 0;
        plan.HasMadnessOnCrit = P(Stat.InflictMalignantMadnessOnCriticalStrikePct) > 0;
        plan.ChillShattering = P(Stat.ChillsFromYourHitsCauseShattering) != 0;
        plan.PermanentFreezeDmg = P(Stat.PermanentDamagePlusPctPerSecondOfFreeze);
        plan.ChilledGroundOnFreezePct = P(Stat.ChilledGroundOnFreezePctChanceFor3Seconds);
        plan.DebilitateOnShock = P(Stat.ShocksReflectedToSelf) == 0 && E(Stat.EnemiesShockedByYourHitsAreDebilitated) > 0;
        plan.HeraldThunderOnShock = P(Stat.CreateHeraldOfThunderStormOnShockingEnemy) != 0;
        plan.ConsecratedOnMeleeKillPct = P(Stat.ChanceToCreateConsecratedGroundOnMeleeKillPct);
        plan.CursedAilmentChance = E(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies);
        plan.FreezeDurationVsCursed = ActorScale.Saturate(E(Stat.FreezeDurationAgainstCursedEnemiesPlusPct));
        plan.UnappliedAilmentDuration = ActorScale.Saturate(E(Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently));
        plan.ChaosCanIgniteChillShock = P(Stat.ChaosDamageCanIgniteChillAndShock) != 0 || S(Stat.ChaosDamageCanIgniteChillAndShock) != 0;
        plan.AlwaysInflictEle = !spell && S(Stat.LocalHitsAlwaysInflictElementalAilments) != 0;
        plan.LocalChillOnHitMs = !spell ? S(Stat.LocalChillOnHitMsIfInOffHand) : 0;
        plan.AlwaysShockLowLife = P(Stat.AlwaysShockLowLifeEnemies) != 0 || S(Stat.AlwaysShockLowLifeEnemies) != 0;
        plan.ChillMinMastery = P(Stat.ChillMinimumSlowPctFromMastery) + S(Stat.ChillMinimumSlowPctFromMastery);
        plan.AilmentArea = AilmentArea(P, S, spell);
        plan.HasCritProjKnockback = (P(Stat.KnockbackOnCritWithProjectileDamage) != 0 || S(Stat.KnockbackOnCritWithProjectileDamage) > 0)
            && (skill is null || skill.GetValueOrDefault(Stat.BaseIsProjectile, 1) != 0);
        plan.HasCritKnockback = P(Stat.GlobalKnockbackOnCrit) != 0 || S(Stat.GlobalKnockbackOnCrit) != 0
            || P(Stat.VirtualGlobalKnockbackOnCrit) != 0 || S(Stat.VirtualGlobalKnockbackOnCrit) != 0;
        plan.HasCritWeaponKnockback = !spell && (P(Stat.KnockbackOnCritWithBow) != 0 || S(Stat.KnockbackOnCritWithBow) != 0
            || P(Stat.KnockbackOnCritWithStaff) != 0 || S(Stat.KnockbackOnCritWithStaff) != 0
            || P(Stat.KnockbackOnCritWithWand) != 0 || S(Stat.KnockbackOnCritWithWand) != 0);
        plan.HasMeleeKnockback = !spell && (P(Stat.MeleeKnockback) != 0 || P(Stat.StrikeSkillsKnockbackOnMeleeHit) != 0 || S(Stat.StrikeSkillsKnockbackOnMeleeHit) != 0);
        plan.HasShockedCritKnockback = P(Stat.CriticalStrikesAlwaysKnockbackShockedEnemies) != 0 || S(Stat.CriticalStrikesAlwaysKnockbackShockedEnemies) != 0;
        plan.HasBarbedTips = !spell && (P(Stat.KeystoneBarbedTips) != 0 || S(Stat.KeystoneBarbedTips) != 0);
        plan.HasLinkedCurseOnHit = sourceSkill != 0 && (skill is null || GolemStat(skill, Stat.ApplyLinkedCursesOnHitPct) > 0);
        bool anyItemCurse = P(Stat.RandomCurseOnHitPctAgainstUncursedEnemies) > 0
            || P(Stat.CurseOnHitPctTemporalChains) > 0
            || P(Stat.CurseWithEnfeebleOnHitPctAgainstUncursedEnemies) > 0
            || P(Stat.CurseOnMeleeStrikeHitLevelFlammabilityIgnoringCurseLimit) > 0
            || P(Stat.CurseOnHitLevelAssassinsMark) > 0
            || HasAnyUniqueCurseOnHitPct(playerStats);
        if (!anyItemCurse)
            for (int ci = 0; ci < ItemCurseOnHitStats.Length; ci++)
                if (P(ItemCurseOnHitStats[ci].Stat) > 0) { anyItemCurse = true; break; }
        plan.HasAnyItemCurseOnHit = anyItemCurse;
        Func<uint, int> planSkill = S;
        int BaseAttacker(uint k, bool crit)
        {
            int v = P(k) + PanelStats.Of(k, planSkill);
            if (k == Stat.ChillMinimumSlowPct && plan.ChillMinMastery > v) v = plan.ChillMinMastery;
            if (k == Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal) return spell ? 0 : S(k);
            if (crit && plan.CritNonDamagingEffect != 0 && k is Stat.VirtualShockEffectPlusPct or Stat.VirtualSapEffectPlusPct
                or Stat.VirtualChillEffectPlusPct or Stat.VirtualFrostburnEffectPlusPct or Stat.VirtualScorchEffectPlusPct)
                v = ActorScale.Saturate(v + plan.CritNonDamagingEffect);
            if (weaponAllDamageChills && k == Stat.AllDamageCanChill) v |= 1;
            if (plan.ChaosCanIgniteChillShock && (k == Stat.ChaosDamageCanChill || k == Stat.ChaosDamageCanShock)) v |= 1;
            if (plan.AlwaysInflictEle && k is Stat.ChanceToShockPct or Stat.ChanceToFreezePct) v = Math.Max(100, v);
            return v;
        }
        plan.HitAilmentRules = MonsterHitAilmentRules(k => BaseAttacker(k, false));
        plan.CanUseFastElemental = !plan.TinctureWeapon && !plan.PrismaticSap && plan.UnappliedAilmentDuration == 0
            && !Quantities.HasOverrides;
        if (plan.CanUseFastElemental)
        {
            plan.ElementalNormal = new MonsterElementalAilments.AttackerSnapshot(k => BaseAttacker(k, false), plan.AilmentArea);
            plan.ElementalCrit = plan.CritNonDamagingEffect == 0
                ? plan.ElementalNormal
                : new MonsterElementalAilments.AttackerSnapshot(k => BaseAttacker(k, true), plan.AilmentArea);
        }
        bool anyAlt = plan.PrismaticSap || plan.SapChilling != 0 || plan.ColdSnapSap != 0
            || BaseAttacker(SecretsOfSuffering, false) != 0
            || BaseAttacker(AnyAlternateChance, false) > 0
            || BaseAttacker(Stat.ApplyScorchInsteadOfIgnite, false) != 0;
        if (!anyAlt)
            for (int ai = 0; ai < AlternateAilments.Length; ai++)
            {
                var a = AlternateAilments[ai];
                if (BaseAttacker(a.Always, false) != 0 || BaseAttacker(a.OnCritical, false) != 0 || BaseAttacker(a.Chance, false) > 0)
                { anyAlt = true; break; }
            }
        plan.HasAnyAlternateSource = anyAlt;
        plan.HasAnyKnockback = E(Stat.CannotKnockback) == 0 && (
            E(KnockbackChanceStat) > 0
            || (spell && E(Stat.SpellsChanceToKnockbackOnHitPct) > 0)
            || E(Stat.AreaSkillKnockbackChancePct) > 0
            || E(Stat.GlobalKnockback) != 0
            || plan.HasCritProjKnockback || plan.HasCritKnockback || plan.HasCritWeaponKnockback
            || plan.HasMeleeKnockback || plan.HasShockedCritKnockback || plan.HasBarbedTips);
        plan.ChaosSpell = spell && eff >= 0 && skills.HasType(eff, "Chaos");
        plan.RequiresShieldEffect = !spell && sourceSkill != 0 && (sourceEffect < 0 || skills.RequiresShield(sourceEffect));
        plan.HasAnyHitDebuffs = E(Stat.PermanentlyIntimidateEnemiesYouHitOnFullLife) != 0
            || E(Stat.CrushOnHitMsVsFullLifeEnemies) > 0
            || E(Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy) > 0
            || (spell && E(Stat.SpellsInflictIntimidateOnCrit) != 0)
            || E(Stat.ChanceToIntimidateOnHitPct) > 0
            || (!spell && (E(Stat.AttacksIntimidateOnHitPct) > 0 || E(Stat.LocalChanceToIntimidateOnHitPct) > 0
                || E(Stat.AttacksInflictUnnerveOnCrit) != 0 || E(Stat.LocalMaimOnHit) != 0
                || E(Stat.CauseMaimOnCriticalStrikeAttack) != 0 || E(Stat.LocalMaimOnHitPct) > 0
                || E(Stat.MaimOnCritPctWithAttacks) > 0 || E(Stat.MaimOnHitPctVsPoisonedEnemies) > 0))
            || E(Stat.ChanceToUnnerveOnHitPct) > 0
            || (spell && E(Stat.ChanceToUnnerveOnHitWithSpellsPct) > 0)
            || E(Stat.ChanceToCrushOnHitPct) > 0
            || E(Stat.MaimOnHitPct) > 0
            || (spell && (E(Stat.SpellsChanceToHinderOnHitPct) > 0 || (plan.ChaosSpell && E(Stat.ChaosSkillChanceToHinderOnHitPct) > 0)))
            || E(Stat.AddXGraspingVinesOnHit) > 0
            || E(Stat.CoverInAshOnHitPct) > 0
            || P(Stat.CoverInAshOnHitPctWhileYouAreBurning) > 0;
        var skillExp = sourceEffect < 0 && sourceSkill == 0 ? default : (
            Fire: ActorScale.Saturate(E(Stat.FireSkillChanceToInflictFireExposurePct)),
            Cold: ActorScale.Saturate(E(Stat.ColdSkillChanceToInflictColdExposurePct)),
            Lightning: ActorScale.Saturate(E(Stat.LightningSkillChanceToInflictLightningExposurePct)));
        if (skillExp != default && eff >= 0)
        {
            if (!skills.HasType(eff, "Fire")) skillExp.Fire = 0;
            if (!skills.HasType(eff, "Cold")) skillExp.Cold = 0;
            if (!skills.HasType(eff, "Lightning")) skillExp.Lightning = 0;
        }
        plan.SkillExposure = skillExp;
        plan.HasAnyExposure = E(Stat.CannotInflictExposure) == 0 && (
            skillExp != default || plan.HasNativeExposure
            || E(Stat.InflictAllExposureOnHit) != 0 || E(Stat.KeystoneElementalEquilibrium) != 0
            || E(Stat.BaseInflictFireExposureOnHitPctChance) > 0 || E(Stat.ChanceToInflictFireExposureOnHitWithFireDamagePct) > 0 || E(Stat.FireExposureOnHitMagnitude) < 0
            || E(Stat.BaseInflictColdExposureOnHitPctChance) > 0 || E(Stat.ChanceToInflictColdExposureOnHitWithColdDamagePct) > 0 || E(Stat.ColdExposureOnHitMagnitude) < 0
            || E(Stat.BaseInflictLightningExposureOnHitPctChance) > 0 || E(Stat.ChanceToInflictLightningExposureOnHitWithLightningDamagePct) > 0 || E(Stat.LightningExposureOnHitMagnitude) < 0);
        plan.HasAnyWither = E(Stat.WitheredOnHitFor2SecondsPctChance) > 0
            || E(Stat.WitheredOnHitChancePct) > 0
            || plan.WitherAgainstCursed > 0
            || E(Stat.WitheredOnHitFor2SecondsIfEnemyHas5OrLessWitheredChancePct) > 0
            || E(Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons) > 0;
        plan.ChanceToTauntBase = E(Stat.ChanceToTauntOnHitPct);
        plan.ChanceToTauntProj = E(Stat.TauntOnProjectileHitChancePct);
        plan.GraspingVinesLifeFlaskLimit = P(Stat.GraspingVinesOnHitWhileLifeFlaskActiveUpToX);
        plan.RetaliationDebilitateMs = P(Stat.RetaliationSkillsDebilitateOnHitMs) is > 0 and int debMs && eff >= 0 && skills.IsRetaliation(eff) ? debMs : 0;
        plan.AshVsRareOrUniquePct = P(Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy);
        plan.BaseFleeChance = MonsterFlee.Chance(spell, P, S);
        plan.BleedFleeChance = P(Stat.PctChanceToCauseBleedingEnemiesToFleeOnHit);
        plan.FreshPoisonPct = E(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct);
        plan.BleedPoisonMulti = P(Stat.KeystoneAilmentCrit) == 0 && S(Stat.KeystoneAilmentCrit) == 0
            ? E(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) : 0;
        int fireP = ActorScale.Saturate(E(Stat.FireSkillsChanceToPoisonOnHitPct));
        int coldP = ActorScale.Saturate(E(Stat.ColdSkillsChanceToPoisonOnHitPct));
        int lightP = ActorScale.Saturate(E(Stat.LightningSkillsChanceToPoisonOnHitPct));
        int elePoison = 0;
        if ((fireP != 0 || coldP != 0 || lightP != 0) && eff >= 0)
        {
            long sum = (fireP != 0 && skills.HasType(eff, "Fire") ? (long)fireP : 0)
                + (coldP != 0 && skills.HasType(eff, "Cold") ? (long)coldP : 0)
                + (lightP != 0 && skills.HasType(eff, "Lightning") ? (long)lightP : 0);
            elePoison = ActorScale.Saturate(sum);
        }
        plan.ElementalSkillPoisonChance = elePoison;
        plan.PoisonReflectedPlayerHitCap = P(Stat.PoisonReflectedToSelf) != 0 ? 100 : 0;
        plan.PoisonReflectedOwnHitCap = sourceEffect >= 0 && P(Stat.TravelSkillsPoisonReflectedToSelfUpTo5Poisons) != 0
            && skills.IsTravel(sourceEffect) ? 5 : 0;
        plan.IsViperStrike = !spell && sourceEffect >= 0 && IsViperStrike(skills.EffectId(sourceEffect));
        plan.ViperStrikeUnholyMightChance = plan.IsViperStrike ? E(Stat.ViperStrikeChanceToGainUnholyMightPctOnHitPerPoisonStackOnEnemy) : 0;
        return plan;
    }

    static Func<uint, int> BuildAilmentAttacker(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, AilmentHitPlan plan, bool spell, bool critical,
        bool targetLowLifeBeforeHit, bool preCursed, bool weaponAllDamageChills, bool playerAilmentOwned, double now,
        int frozenShock, int extraShockChance, int projectileFreezeChance, long shockVsCursed, long lightningVsChilled,
        long coldVsShocked, long extraSapChance, (int Chance, int Duration) galvanic)
    {
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint name) => skill is not null ? skill.GetValueOrDefault(name) : 0;
        Func<uint, int> skillStat = Skill;
        bool tinctureWeapon = plan.TinctureWeapon;
        long criticalEffect = critical ? plan.CritNonDamagingEffect : 0;
        bool prismaticSap = playerAilmentOwned && plan.PrismaticSap;
        long cursedAilmentChance = preCursed ? plan.CursedAilmentChance : 0;
        return name =>
        {
            if (name == Stat.VirtualAlwaysInflictSapped && prismaticSap) return 1;
            int value = Player(name) + PanelStats.Of(name, skillStat);
            if (name == Stat.ChillMinimumSlowPct && plan.ChillMinMastery > value)
                value = plan.ChillMinMastery;
            if (name == Stat.AlwaysShock && targetLowLifeBeforeHit && plan.AlwaysShockLowLife)
                return 1;
            if (name == Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal) return spell ? 0 : Skill(name);
            long effect = name switch
            {
                Stat.VirtualShockEffectPlusPct => criticalEffect + shockVsCursed + lightningVsChilled,
                Stat.VirtualSapEffectPlusPct => criticalEffect + lightningVsChilled,
                Stat.VirtualChillEffectPlusPct or Stat.VirtualFrostburnEffectPlusPct => criticalEffect + coldVsShocked,
                Stat.VirtualScorchEffectPlusPct => criticalEffect,
                _ => 0,
            };
            if (effect != 0) value = ActorScale.Saturate(value + effect);
            if (name == Stat.ChanceToShockPct)
                value = ActorScale.Saturate((long)value + frozenShock + extraShockChance + galvanic.Chance + cursedAilmentChance);
            if (name == Stat.VirtualShockDurationPlusPct)
                value = ActorScale.Saturate((long)value + galvanic.Duration);
            if (preCursed && plan.FreezeDurationVsCursed != 0 && name == Stat.VirtualFreezeDurationPlusPct)
                value = ActorScale.Saturate((long)value + plan.FreezeDurationVsCursed);
            if (extraSapChance != 0 && name == Stat.ChanceToInflictSappedPct)
                value = ActorScale.Saturate((long)value + extraSapChance);
            if (playerAilmentOwned && plan.UnappliedAilmentDuration != 0
                && name is Stat.VirtualChillDurationPlusPct or Stat.VirtualFreezeDurationPlusPct
                or Stat.VirtualShockDurationPlusPct or Stat.VirtualScorchDurationPlusPct
                or Stat.VirtualFrostburnDurationPlusPct or Stat.VirtualSapDurationPlusPct)
            {
                string eventKey = name switch
                {
                    Stat.VirtualChillDurationPlusPct => StatConditions.ChilledEnemy,
                    Stat.VirtualFreezeDurationPlusPct => StatConditions.FrozeEnemy,
                    Stat.VirtualShockDurationPlusPct => StatConditions.ShockedEnemy,
                    Stat.VirtualScorchDurationPlusPct => StatConditions.ScorchedEnemy,
                    Stat.VirtualFrostburnDurationPlusPct => StatConditions.BrittleEnemy,
                    _ => StatConditions.SappedEnemy,
                };
                if (!player.RecentEvents.Happened(eventKey, now))
                    value = ActorScale.Saturate((long)value + plan.UnappliedAilmentDuration);
            }
            if (name == Stat.ChanceToFreezePct)
                value = ActorScale.Saturate((long)value + projectileFreezeChance + cursedAilmentChance);
            if (weaponAllDamageChills && name == Stat.AllDamageCanChill)
                value |= 1;
            if (plan.ChaosCanIgniteChillShock && (name == Stat.ChaosDamageCanChill || name == Stat.ChaosDamageCanShock))
                value |= 1;
            if (plan.AlwaysInflictEle && name is Stat.ChanceToShockPct or Stat.ChanceToFreezePct)
                value = Math.Max(100, value);
            if (!tinctureWeapon) return value;
            return name switch
            {
                Stat.ChanceToFreezePct => value + Player(Stat.ChanceToFreezePctWithTincturedWeapons),
                Stat.ChanceToShockPct => value + Player(Stat.ChanceToShockPctWithTincturedWeapons),
                Stat.VirtualChillEffectPlusPct => value + Player(Stat.ChillEffectPlusPctWithTincturedWeapons),
                Stat.VirtualShockEffectPlusPct => value + Player(Stat.ShockEffectPlusPctWithTincturedWeapons),
                Stat.VirtualChillDurationPlusPct or Stat.VirtualFreezeDurationPlusPct or Stat.VirtualShockDurationPlusPct =>
                    value + Player(Stat.ElementalAilmentDurationPlusPctWithTincturedWeapons),
                Stat.AllDamageCanFreeze => value | Player(Stat.AllDamageWithTincturedWeaponsCanFreeze),
                Stat.AllDamageCanShock => value | Player(Stat.AllDamageWithTincturedWeaponsCanShock),
                _ => value,
            };
        };
    }

    static bool AilmentsOnHitLocked(Player player, uint targetId, SpawnedMonster m, DamagePacket mitigated, bool spell,
        bool critical, int criticalMultiplier, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double now, Random random, AttackAilmentGains attackGains, bool projectileDamage, int projectileFreezeChance,
        List<MonsterElementalAilments.Effect>? reflected = null, MonsterPoisons.Settings poison = default,
        ushort sourceSkill = 0, BlindHitInput blind = default, (int X, int Y)? hitOrigin = null,
        bool playerHit = true, int attackerSize = LivingCollision.PlayerSize, bool attackerHasReversedStat = true,
        bool areaHit = false, int glacialFreezeMore = 0, int sourceEffect = -1, bool? ownHit = null,
        SkillPoisonStats poisonSkill = default, bool kineticismKnockback = false, bool meleeSplashHit = false,
        bool targetLowLifeBeforeHit = false, int weaponWitherChance = 0, int extraShockChance = 0, CascadeBurst cascadeBurst = CascadeBurst.None,
        bool meleeAttack = false, bool closeRangeBowKnockback = false, bool playerAilmentOwned = true, DecayContact decay = default,
        bool meleeStrike = false, bool fleeFromHitOrigin = false, bool defaultWeaponAttack = false,
        bool weaponAllDamageChills = false, string? who = null, DamagePacket? maceChillDamage = null)
    {
        var plan = GetAilmentHitPlan(player, playerStats, skill, spell, sourceSkill, sourceEffect, weaponAllDamageChills);
        bool owned = ownHit ?? playerHit;
        if (owned && !spell && plan.IntimidateChance > 0 && m is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
            && (defaultWeaponAttack || plan.IsAttackEffect))
        {
            var charges = ChargesOf(player);
            int maximum = charges.Limits(ChargeType.Endurance).Maximum;
            if (maximum > 0 && (charges.Effective(ChargeType.Endurance) >= maximum
                || ChargeScaling.CountsAsMaximum(ChargeType.Endurance, playerStats.GetValueOrDefault))
                && RandomRolls.Chance(plan.IntimidateChance, 100, random))
                ApplyIntimidateLocked(m, now, now + 4, playerStats.GetValueOrDefault(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), playerStats.GetValueOrDefault);
        }
        if (owned && !spell && m.Hostile && (plan.MainHandPhasingChance > 0 || plan.OffHandPhasingChance > 0)
            && (RandomRolls.Chance(plan.MainHandPhasingChance, 100, random)
                || RandomRolls.Chance(plan.OffHandPhasingChance, 100, random)))
            GainPhasing(player, 4);
        if (owned && m.Hostile && m.Effects[Stat.ChillEnemyWhenHitDurationMs] is > 0 and var retaliatoryChill)
        {
            double magnitude = 10 * DamageFactor(m.Effects[Stat.ChillEffectPlusPct]);
            ApplyPlayerAilmentsLocked(player, now, ailments => ailments.Inflict(PlayerElementalAilments.Kind.Chill,
                magnitude, retaliatoryChill / 1000.0, now, playerStats.GetValueOrDefault, player.IncomingHitRandom));
        }
        if (poison.TargetConditions is not null)
            poison = poison.ForTarget(m.Poisons.Stacks(now) == 0, m.Bleeds.IgnitedAt(now));
        int blindChilled = owned && plan.BlindChilled > 0 && m is { Hostile: true, EntranceGrace: false, Invulnerable: false }
            ? plan.BlindChilled : 0;
        bool preCursed = m.HasCurses && m.Curses.HasActive(now);
        long shockVsCursed = plan.ShockVsCursed != 0 && preCursed ? plan.ShockVsCursed : 0;
        long lightningVsChilled = plan.LightningVsChilled;
        int stormrider = owned && plan.Stormrider > 0 && m.Hostile && player.PlayerLife > 0 ? plan.Stormrider : 0;
        bool chilledBeforeHit = (blindChilled > 0 || lightningVsChilled != 0 || stormrider > 0) && m.Ailments.Magnitude(Kind.Chill, now) > 0;
        if (!chilledBeforeHit) lightningVsChilled = 0;
        long coldVsShocked = plan.ColdVsShocked != 0 && m.Ailments.Magnitude(Kind.Shock, now) > 0 ? plan.ColdVsShocked : 0;
        int? dominantExposure = plan.HasNativeExposure ? HighestElementalDamageTaken(m, mitigated, now) : null;
        int witherAgainstCursed = plan.WitherAgainstCursed;
        HitLandedLocked(player, m, critical, spell, skill, who ?? (playerHit ? CombatActors.Self : CombatActors.Trap), sourceSkill, now,
            mitigated, playerStats, targetId);
        long extraSapChance = 0;
        if ((plan.SapChilling != 0 || plan.ColdSnapSap != 0)
            && (ProjectileSession.OnChillingDamageGround(player.Area, m, now)
                || InFlaskGround(player, FlaskGrounds.Kind.ChilledGround, targetId)))
        {
            extraSapChance = plan.SapChilling + (plan.IsColdSnapOrCreepingFrost ? plan.ColdSnapSap : 0);
        }
        HitSummonsOnHitLocked(player, m, skill, sourceSkill, now, random);
        if (playerHit) QueueLivingLightningLocked(player, targetId, m, sourceSkill, skill, mitigated, now);
        if (playerHit && plan.HasHolyStrike && !meleeSplashHit)
            QueueHolyArmamentLocked(player, targetId, m, sourceSkill);
        if (plan.PrismaticBurstChance > 0 && (ownHit ?? playerHit) && m.Hostile)
            TriggerPrismaticBurstLocked(player, sourceSkill, sourceEffect, m.Walk.Position(now), now, playerStats, plan.PrismaticBurstChance);
        if (plan.WindburstMetres > 0 && owned && m is { Hostile: true, EntranceGrace: false, Invulnerable: false })
            TriggerWindburstLocked(player, sourceSkill, sourceEffect, m.Walk.Position(now), now, plan.WindburstMetres, playerStats);
        PhantasmsOnHitLocked(player, m, sourceSkill, now, random, skill: skill);
        if (plan.HasAnyItemCurseOnHit || plan.HasLinkedCurseOnHit
            || owned && !spell && m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            || owned && CurrentActiveSkills(player)?.HitHexes is not { Length: 0 })
            CursesOnHitLocked(player, m, sourceSkill, spell, now, skill, playerStats, playerHit, owned, random, meleeStrike);
        if (ownHit ?? playerHit)
        {
            ItemMarksOnHitLocked(player, m, now);
            if (plan.StealChargesPct > 0) StealMonsterChargesOnHitLocked(player, m, now, plan.StealChargesPct, random);
            if (plan.RemoveChargesPct > 0) RemoveMonsterChargesOnHitLocked(player, m, now, plan.RemoveChargesPct, random);
            TryApplyExtinguishOnHitLocked(player, m, playerStats, now, random);
            GameEvents.RunPlayerHitMonster(player, targetId, m, now);
        }
        if (!mitigated.IsZero && m.Hostile && !m.Dead && !m.Invulnerable)
        {
            QueueTalismanBloodWormsOnHitLocked(player, targetId, m, now, random);
            if (playerHit && plan.RequiresShieldEffect && ShieldWeapon(player, sourceSkill) is not null)
                TryCreateBarnacleOnOffhandEventLocked(player, m, sourceEffect, offhandAttack: true,
                    killingBlow: m.Life == 0 || m.Dead, now, random);
        }
        if (playerHit && critical) ArcaneSurgeOnCritLocked(player, playerStats, now, random);
        if (critical && owned && m.Hostile && !m.Invulnerable)
        {
            OverwhelmingMaliceOnCritLocked(player, playerStats, now, random);
            if (player.PlayerLife > 0)
                SpectralCompanionsOnCriticalLocked(player, m, sourceEffect, playerStats, now);
            if (plan.LoseEsOnCrit > 0 && player.PlayerLife > 0)
            {
                double carry = 0;
                player.EnergyShield.Lose(player.EnergyShield.Maximum * (long)plan.LoseEsOnCrit / 100, ref carry);
            }
            if (plan.LoseLifeOnCrit > 0) LoseLifeOnCriticalStrikeLocked(player, plan.LoseLifeOnCrit, now);
        }
        bool ownMeleeHit = !spell && !projectileDamage && (ownHit ?? playerHit) && (meleeAttack || plan.IsMeleeEffect);
        bool knockedBack = false;
        if (cascadeBurst != CascadeBurst.Final && (plan.HasAnyKnockback || kineticismKnockback || closeRangeBowKnockback))
        {
            bool criticalProjectileKnockback = critical && projectileDamage && plan.HasCritProjKnockback;
            bool criticalKnockback = critical && plan.HasCritKnockback;
            if (!criticalKnockback && critical && owned && plan.HasCritWeaponKnockback)
            {
                bool hasWeaponTypes = playerStats.TryGetValue(Stat.MainHandWeaponType, out int mainType);
                int offType = playerStats.GetValueOrDefault(Stat.OffHandWeaponType, WeaponTypeStats.EmptyHand);
                bool bow = hasWeaponTypes ? mainType == WeaponTypeStats.Bow : WeaponProfileFor(player, activeSet: true).Bow;
                bool staff = hasWeaponTypes ? WeaponTypeDamage.FamilyOf(mainType) == "staff" : WeaponProfileFor(player, activeSet: true).Staff;
                bool wand = hasWeaponTypes
                    ? WeaponTypeDamage.FamilyOf(mainType) == "wand" || WeaponTypeDamage.FamilyOf(offType) == "wand"
                    : WeaponProfileFor(player, activeSet: true).Wand;
                criticalKnockback = bow && (playerStats.GetValueOrDefault(Stat.KnockbackOnCritWithBow) != 0 || (skill?.GetValueOrDefault(Stat.KnockbackOnCritWithBow) ?? 0) != 0)
                    || staff && (playerStats.GetValueOrDefault(Stat.KnockbackOnCritWithStaff) != 0 || (skill?.GetValueOrDefault(Stat.KnockbackOnCritWithStaff) ?? 0) != 0)
                    || wand && (playerStats.GetValueOrDefault(Stat.KnockbackOnCritWithWand) != 0 || (skill?.GetValueOrDefault(Stat.KnockbackOnCritWithWand) ?? 0) != 0);
            }
            bool meleeKnockback = ownMeleeHit && plan.HasMeleeKnockback && (playerStats.GetValueOrDefault(Stat.MeleeKnockback) != 0
                || (playerStats.GetValueOrDefault(Stat.StrikeSkillsKnockbackOnMeleeHit) != 0 || (skill?.GetValueOrDefault(Stat.StrikeSkillsKnockbackOnMeleeHit) ?? 0) != 0)
                    && (meleeAttack || plan.IsStrikeEffect));
            bool shockedCriticalKnockback = critical && plan.HasShockedCritKnockback && m.Ailments.Magnitude(Kind.Shock, now) > 0;
            bool limitCascadeKnockback = cascadeBurst == CascadeBurst.Early && m.Rarity == MonsterRarity.Unique;
            bool barbedTipsKnockback = kineticismKnockback || (projectileDamage && plan.HasBarbedTips);
            knockedBack = (!limitCascadeKnockback || !CascadeKnockbacks.TryGetValue(m, out var last) || now >= last.ReadyAt)
                && KnockbackOnHitLocked(player, m, playerStats, skill, now, random, hitOrigin,
                    attackerSize: attackerSize, attackerHasReversedStat: attackerHasReversedStat,
                    guaranteed: criticalProjectileKnockback || criticalKnockback || meleeKnockback || shockedCriticalKnockback || closeRangeBowKnockback || barbedTipsKnockback,
                    area: areaHit, spell: spell);
            if (knockedBack && limitCascadeKnockback)
                CascadeKnockbacks.GetValue(m, static _ => new()).ReadyAt = now + 1;
        }
        if (knockedBack && playerHit && m.Hostile)
        {
            bool inflictRules = EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Inflict);
            if (inflictRules || GameEvents.Combat.Any)
            {
                var knockbackEvent = new ChargeEvent.Inflict("knockback", Melee: !spell && !projectileDamage, Spell: spell)
                { Monster = m, MonsterId = targetId, Depth = TriggerDepth };
                if (inflictRules) EffectRules.Run(player, knockbackEvent);
                GameEvents.RaiseCombat(player, knockbackEvent);
            }
        }
        // "You gain Onslaught for 4 seconds on Hit" and "Gain Arcane Surge on Hit with Spells" (Honoured Berserker
        // and Flood tattoos): every player hit, the spells-only one gated by the hit's own spell flag.
        if (playerHit)
            OnslaughtOnHitLocked(player, now, critical && (ownHit ?? playerHit) ? plan.OnslaughtOnCritMs : 0);
        if (playerHit && m.Hostile && m.Rarity == MonsterRarity.Unique)
        {
            player.RecentEvents.Record(StatConditions.HitUniqueEnemy, now);
            if (plan.SurgeVsUnique > 0 && RandomRolls.Chance(plan.SurgeVsUnique, 100, random))
                GainArcaneSurgeLocked(player, now);
        }
        if (playerHit && spell) ArcaneSurgeOnSpellHitLocked(player, playerStats, now, random);
        // "on Critical Strike against Marked Unique Enemy" (Loyalty Tattoo of Rakiata).
        if (playerHit && critical) LoyaltyCritVsMarkedUniqueLocked(player, m, playerStats);
        if (playerHit && !spell && player.Summons.Fighters.Count > 0 && player.Summons.Fighters.Values.Any(g => g.Definition.Kind == "HolyRelic"))
            HolyRelicsOnHitLocked(player, targetId, m, now);
        if (playerHit && plan.SoulInterval > 0 && m.Hostile)
            HarvestVaalSoulOnHitLocked(player, plan.SoulInterval, now, playerStats);
        if (owned && critical && plan.FrenzyCloseCritChance > 0 && m is { Hostile: true, EntranceGrace: false, Invulnerable: false }
            && InCloseRange(player, m, now) && RandomRolls.Chance(plan.FrenzyCloseCritChance, 100, random))
            GainFromAttackAilmentLocked(player, true, ChargeType.Frenzy, Stat.GainFrenzyChargeOnCriticalStrikeAtCloseRangePct);
        int frozenShock = plan.SpellShockFrozenPct != 0 && m.Ailments.Magnitude(Kind.Freeze, now) > 0 ? plan.SpellShockFrozenPct : 0;
        var galvanic = playerHit ? player.ProjectileRuntime?.GalvanicShockBonus() ?? default : default;
        bool fastEle = plan.CanUseFastElemental && maceChillDamage is null
            && frozenShock == 0 && extraShockChance == 0 && projectileFreezeChance == 0
            && shockVsCursed == 0 && lightningVsChilled == 0 && coldVsShocked == 0
            && galvanic.Chance == 0 && galvanic.Duration == 0
            && (!preCursed || (plan.CursedAilmentChance == 0 && plan.FreezeDurationVsCursed == 0))
            && (!targetLowLifeBeforeHit || !plan.AlwaysShockLowLife);
        ref readonly var eleSnap = ref (critical ? ref plan.ElementalCrit : ref plan.ElementalNormal);
        bool skipElemental = fastEle && !plan.HasAnyAlternateSource && plan.LocalChillOnHitMs == 0
            && !eleSnap.MayInflict(mitigated, critical);
        bool unshocked = !skipElemental && owned && IsUnshockedLivingEnemy(m, now);
        List<MonsterElementalAilments.Effect> added;
        List<(AlternateAilment A, RuleAilments.Instance Instance)> alternate;
        if (skipElemental)
        {
            added = EmptyElementalEffects;
            alternate = EmptyAlternateAilments;
        }
        else
        {
            double factor = MonsterDamageTaken(m, spell, now, hit: true) * (critical ? criticalMultiplier / 100.0 : 1);
            // The physical part counts after the monster's armour + physical reduction and its Maim, as the hit's damage does.
            double physRaw = mitigated[DamageType.Physical].Min;
            double physFactor = factor;
            if (physRaw > 0)
            {
                double physReduction = HitMitigation.PhysicalReduction(Monsters, m, physRaw,
                    m.Effects.PhysicalReduction - CrushReduction(m, now), MonsterArmourEnabled);
                physFactor = factor * Math.Max(0, 1 - physReduction / 100.0) * (1 + MaimedPhysicalTaken(m, now) / 100.0);
            }
            var taken = mitigated.ScaleWithPhysical(factor, physFactor);
            if (fastEle && !plan.HasAnyAlternateSource && plan.LocalChillOnHitMs == 0)
            {
                added = m.Ailments.InflictFast(taken, critical, AilmentThresholdOf(m), now,
                    in eleSnap, m.Effects, random,
                    coldTakenFromChill: plan.ColdPurist || plan.ChillsGrantColdTaken,
                    freezeDamageMultiplier: Math.Max(0, 1 + glacialFreezeMore / 100.0), rules: plan.HitAilmentRules);
                alternate = EmptyAlternateAilments;
            }
            else
            {
                Func<uint, int> attackerFn = BuildAilmentAttacker(player, playerStats, skill, plan, spell, critical,
                    targetLowLifeBeforeHit, preCursed, weaponAllDamageChills, playerAilmentOwned, now,
                    frozenShock, extraShockChance, projectileFreezeChance, shockVsCursed, lightningVsChilled, coldVsShocked,
                    extraSapChance, galvanic);
                if (fastEle)
                {
                    added = m.Ailments.InflictFast(taken, critical, AilmentThresholdOf(m), now,
                        in eleSnap, m.Effects, random,
                        coldTakenFromChill: plan.ColdPurist || plan.ChillsGrantColdTaken,
                        freezeDamageMultiplier: Math.Max(0, 1 + glacialFreezeMore / 100.0), rules: plan.HitAilmentRules);
                }
                else
                {
                    added = m.Ailments.Inflict(taken, critical, AilmentThresholdOf(m), now, attackerFn, name => m.Effects[name], random,
                        plan.AilmentArea, coldTakenFromChill: plan.ColdPurist || plan.ChillsGrantColdTaken,
                        freezeDamageMultiplier: Math.Max(0, 1 + glacialFreezeMore / 100.0), rules: plan.HitAilmentRules, maceChillDamage: maceChillDamage);
                }
                if (plan.LocalChillOnHitMs > 0 && m.Hostile && !m.Dead && m.Life > 0 && !m.Invulnerable
                    && !MonsterElementalAilments.CannotInflict("chill", attackerFn)
                    && m.Ailments.WithoutDamage(Kind.Chill, plan.LocalChillOnHitMs / 1000d, now, attackerFn, name => m.Effects[name],
                        plan.AilmentArea) is { } weaponChill)
                {
                    if (added.Count == 0) added = [weaponChill];
                    else added.Add(weaponChill);
                }
                // Scorch, Brittle and Sap (MonsterAlternateAilments): only from a source, after chill, freeze and shock's draws.
                alternate = plan.HasAnyAlternateSource
                    ? AlternateAilmentsOnHitLocked(m, taken, critical, now, attackerFn, random, attack: !spell, source: playerAilmentOwned ? player.Id : 0)
                    : EmptyAlternateAilments;
            }
        }
        if (owned && plan.SharedSuffering)
        {
            foreach (var effect in added)
                player.ElementalAilments.Remove(now, effect.Kind switch
                {
                    Kind.Chill => PlayerElementalAilments.Kind.Chill,
                    Kind.Freeze => PlayerElementalAilments.Kind.Freeze,
                    _ => PlayerElementalAilments.Kind.Shock,
                });
            foreach (var (ailment, _) in alternate)
                if (player.RuleAilments.RemoveActive((int)ailment.Kind, now))
                    MarkPlayerAlternateAilmentStats(player, ailment.Kind);
        }
        if (owned && (plan.HasCorrosionOnAttack || critical && plan.HasMadnessOnCrit))
            UniqueEffectsOnHit(player, m, playerStats, !spell && (defaultWeaponAttack || plan.IsAttackEffect), critical, now, random);
        if (playerAilmentOwned && alternate.Count != 0) GainHeraldHivePressureLocked(player, alternate.Count);
        if (playerHit)
        {
            RecordUnboundFuryAilmentsLocked(player, added, alternate, now);
            if (m.Hostile)
                for (int i = 0; i < alternate.Count; i++)
                    player.RecentEvents.Record(alternate[i].A.Kind switch
                    {
                        AlternateKind.Scorch => StatConditions.ScorchedEnemy,
                        AlternateKind.Brittle => StatConditions.BrittleEnemy,
                        _ => StatConditions.SappedEnemy,
                    }, now);
        }
        bool froze = false;
        for (int ai = 0; ai < added.Count; ai++)
        {
            var effect = added[ai];
            froze |= effect.Kind == Kind.Freeze;
            if (playerAilmentOwned) InflictedLocked(player, m, effect, countAsInflicted: true, playerStats: playerStats,
                recoverOnNewChill: owned);
            if ((ownHit ?? playerHit) && effect.Kind == Kind.Chill && plan.ChillShattering)
                m.MarkSource(player.Id, "shatter_from_hit_chill", effect.Until);
            if (playerHit && effect.Kind == Kind.Freeze)
            {
                player.RecentEvents.Record(StatConditions.FrozeEnemy, now);
                if (m.Hostile)
                {
                    if (plan.PermanentFreezeDmg > 0)
                        AccrueFreezeDamageTaken(m, player.Id, plan.PermanentFreezeDmg, Math.Max(effect.From, now), effect.Until);
                    ApplyPolaricFrostOnFreezeLocked(player, m, now);
                    GainFromAttackAilmentLocked(player, attackGains.FreezeEndurance,
                        ChargeType.Endurance, EnduranceOnAttackFreeze);
                    if (plan.ChilledGroundOnFreezePct > 0 && RandomRolls.Chance(plan.ChilledGroundOnFreezePct, 100, random))
                        CreateFreezeRewardGroundLocked(player, m, FlaskGrounds.Kind.ChilledGround, now, playerStats);
                }
            }
            else if (effect.Kind == Kind.Shock)
            {
                player.RecentEvents.Record(StatConditions.ShockedEnemy, now);
                if (playerHit) player.ProjectileRuntime?.GalvanicOnShock(m, now);
                if (owned && stormrider > 0 && chilledBeforeHit)
                    OnShockEnemyLocked(player, m, stormrider, chilledBeforeHit, random);
                if (unshocked) player.RecentEvents.RecordAmount(ShockedUnshockedEnemy, now);
                if (owned && plan.DebilitateOnShock && m.Hostile && !m.Dead && m.Life > 0)
                    ApplyDebilitateLocked(player, targetId, m, now, effect.Until - now);
                if (playerHit && plan.HeraldThunderOnShock && m.Hostile && !m.Dead && m.Life > 0)
                    ReservationShockLocked(player, now, sourceEffect);
            }
        }
        if (m.Dead || m.Life == 0)
        {
            if (owned) RecordKilledByCriticalStrike(m, critical);
            if (owned) GainInnervationLocked(player, m, skill, playerStats, now, sourceEffect);
            if (ownMeleeHit && plan.ConsecratedOnMeleeKillPct > 0 && m.Hostile
                && RandomRolls.Chance(plan.ConsecratedOnMeleeKillPct, 100, AreaRng(player)))
            {
                var at = m.Walk.Position(now);
                player.FlaskGrounds.Add(CreateOwnConsecratedGroundLocked(player, at, 14, now + 4, playerStats));
                PresentNearby(player);
            }
            int intimidate = playerStats.GetValueOrDefault(Stat.ChanceToIntimidateNearbyEnemiesOnMeleeKillPct);
            if (intimidate > 0 && (ownHit ?? playerHit) && !spell && !projectileDamage
                && sourceEffect >= 0 && SkillsFor(player).IsMelee(sourceEffect))
                FearsomeWarriorOnMeleeKillLocked(player, m, now, intimidate,
                    playerStats.GetValueOrDefault(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), random);
            if (playerHit && playerStats.GetValueOrDefault(Stat.ExplodeOnKillPctFireDamageToDeal) > 0
                && (spell || sourceSkill != 0 && SkillsFor(player).IsAttack(SupportedSkill(player, sourceSkill).Effect)))
                CaptureEquippedHitExplosionLocked(m, playerStats);
            // Shatter (wiki Shatter, Freeze): a non-unique monster a hit kills while frozen, the killing hit's own freeze
            // included, leaves no corpse, so nothing spreads from it and the kill's shock has nothing to land on.
            bool shatterByState = (playerStats.GetValueOrDefault(Stat.ShatterOnKillVsBleedingEnemies) != 0 || (skill?.GetValueOrDefault(Stat.ShatterOnKillVsBleedingEnemies) ?? 0) != 0)
                    && m.Bleeds.IgnitedAt(now)
                || (playerStats.GetValueOrDefault(Stat.ShatterOnKillVsPoisonedEnemies) != 0 || (skill?.GetValueOrDefault(Stat.ShatterOnKillVsPoisonedEnemies) ?? 0) != 0)
                    && m.Poisons.Stacks(now) > 0
                || (ownHit ?? playerHit) && playerStats.GetValueOrDefault(Stat.ChillsFromYourHitsCauseShattering) != 0
                    && m.SourceMarked(player.Id, "shatter_from_hit_chill", now) && m.Ailments.Magnitude(Kind.Chill, now) > 0;
            bool canGainShatterSoul = (ownHit ?? playerHit) && !m.Ailments.Shattered;
            if (m.Rarity != MonsterRarity.Unique && (m.Ailments.Magnitude(Kind.Freeze, now) > 0 || shatterByState))
            {
                bool newlyShattered = !m.Ailments.Shattered;
                m.Ailments.Shatter();
                if (newlyShattered && owned && m.Hostile && sourceEffect >= 0
                    && playerStats.GetValueOrDefault(Stat.GlacialHammerItemRarityOnShatteringEnemyPlusPct) is var rarity && rarity != 0
                    && SkillsFor(player).EffectId(sourceEffect) is "GlacialHammer" or "GlacialHammerAltX" or "GlacialHammerAltY" or VaalGlacialHammerEffect)
                    m.KilledWithItemRarityPct = ActorScale.Saturate((long)m.KilledWithItemRarityPct + rarity);
                if (canGainShatterSoul) CollectVaalSoulOnShatterLocked(player, targetId, m, now, playerStats, random);
                m.RuleAilments.Clear();
                player.RecentEvents.Record(StatConditions.ShatteredEnemy, now);
                if (newlyShattered && owned && m.Hostile
                    && RandomRolls.Chance(playerStats.GetValueOrDefault(Stat.ConsecrateGroundOnShatterPctChanceFor3Seconds), 100, random))
                    CreateFreezeRewardGroundLocked(player, m, FlaskGrounds.Kind.ConsecratedGround, now, playerStats);
            }
            else ShockOnKillLocked(player, m, playerStats, now);
            return froze;
        }
        ApplySkillDecayLocked(player, targetId, m, playerStats, skill, spell, now, decay);
        if (playerAilmentOwned && plan.GraspingVinesLifeFlaskLimit > 0 && m.Hostile && !m.Invulnerable && player.FlaskEffects.AnyLife)
            AddMonsterGraspingVineLocked(m, now, plan.GraspingVinesLifeFlaskLimit);
        long chanceToTaunt = plan.ChanceToTauntBase + (projectileDamage ? plan.ChanceToTauntProj : 0);
        if (chanceToTaunt > 0 && (ownHit ?? playerHit) && m.Hostile && !m.Invulnerable
            && RandomRolls.Chance(ActorScale.Saturate(chanceToTaunt), 100, random))
        {
            int TauntGet(uint k) => playerStats.GetValueOrDefault(k) + PanelStats.Of(k, sk => skill is not null ? skill.GetValueOrDefault(sk) : 0);
            ApplyPlayerTauntLocked(player, m, now, TauntSeconds(TauntGet));
        }
        if (plan.HasAnyHitDebuffs)
        {
            int ContactStat(uint name)
            {
                int value = playerStats.GetValueOrDefault(name) + (skill is not null ? skill.GetValueOrDefault(name) : 0);
                return name == Stat.CoverInAshOnHitPct && owned && !m.Invulnerable
                    ? ActorScale.Saturate((long)value + BurningAshChance(player, playerStats, now)) : value;
            }
            HitDebuffsOnHitLocked(m, ContactStat, spell, critical, now, random,
                targetWasFullLife: false, minionAttack: false, chaosSpell: plan.ChaosSpell);
        }
        // Retaliation Mastery: "Retaliation Skills Debilitate Enemies for 3 seconds on Hit".
        if (plan.RetaliationDebilitateMs > 0 && (ownHit ?? playerHit) && m is { Hostile: true, Invulnerable: false })
            ApplyDebilitateLocked(player, targetId, m, now, plan.RetaliationDebilitateMs / 1000d);
        if (plan.AshVsRareOrUniquePct > 0 && (ownHit ?? playerHit) && m.Hostile && !m.Invulnerable
            && m.Rarity is (MonsterRarity.Rare or MonsterRarity.Unique)
            && RandomRolls.Chance(plan.AshVsRareOrUniquePct, 100, random))
        {
            m.CoveredInAshUntil = Math.Max(m.CoveredInAshUntil, now + 10 / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
        if (blindChilled > 0 && chilledBeforeHit)
        {
            if (blind == default) blind = BlindHitInput.Capture(playerStats, skill);
            blind = blind with { GlobalChance = blind.GlobalChance + blindChilled };
        }
        InflictMonsterBlind(player, targetId, m, now, blind, spell, critical, random,
            ownerStats: owned && playerAilmentOwned ? playerStats : null);
        if (plan.HasAnyExposure)
            ExposureOnHitLocked(m, name => playerStats.GetValueOrDefault(name) + (skill is not null ? skill.GetValueOrDefault(name) : 0),
                mitigated, now, AreaRng(player), dominantExposure, plan.SkillExposure);
        if (plan.HasAnyWither || (!spell && weaponWitherChance > 0))
        {
            int WitherStat(uint name) => ActorScale.Saturate((long)playerStats.GetValueOrDefault(name)
                + (skill is not null ? skill.GetValueOrDefault(name) : 0)
                + (preCursed && name == Stat.WitheredOnHitFor2SecondsPctChance ? witherAgainstCursed : 0)
                + (!spell && name == Stat.WitheredOnHitFor2SecondsPctChance ? weaponWitherChance : 0));
            uint? witherSource = owned ? player.Id : null;
            WitherOnHitLocked(m, WitherStat, now, AreaRng(player), witherSource, applyResistances: playerAilmentOwned);
        }
        if (playerHit) CorruptingFeverOnHitLocked(player, targetId, m, playerStats, now, random);
        int poisonStacksBefore = m.Poisons.Stacks(now);
        if (plan.IsViperStrike && (ownHit ?? playerHit) && poisonStacksBefore > 0 && plan.ViperStrikeUnholyMightChance > 0)
        {
            int chance = (int)Math.Clamp(plan.ViperStrikeUnholyMightChance * poisonStacksBefore, 0, 100);
            if (RandomRolls.Chance(chance, 100, random)) GrantTimedUnholyMightLocked(player, now, 4);
        }
        double poisonUntilBefore = m.Poisons.Until;
        var effectivePoison = poison;
        if ((plan.FreshPoisonPct != 0 || plan.BleedPoisonMulti != 0)
            && effectivePoison.TargetConditions is null && !effectivePoison.TargetConditionsApplied
            && effectivePoison.Seconds > 0 && (effectivePoison.Max > 0 || effectivePoison.CriticalMax > 0))
        {
            int P(uint k) => playerStats.GetValueOrDefault(k);
            int S(uint k) => skill is not null ? skill.GetValueOrDefault(k) : 0;
            double poisonScale = 1;
            if (poisonStacksBefore == 0 && plan.FreshPoisonPct is long freshPct and not 0)
            {
                long baseIncreased = 100L + P(Stat.DamagePlusPct) + S(Stat.DamagePlusPct)
                    + P(Stat.OnWeaponGlobalDamagePlusPct) + S(Stat.OnWeaponGlobalDamagePlusPct)
                    + P(Stat.DamageOverTimePlusPct) + S(Stat.DamageOverTimePlusPct)
                    + P(Stat.BaseAilmentDamagePlusPct) + S(Stat.BaseAilmentDamagePlusPct)
                    + P(Stat.ChaosDamagePlusPct) + S(Stat.ChaosDamagePlusPct)
                    + P(Stat.ChaosDamageOverTimePlusPct) + S(Stat.ChaosDamageOverTimePlusPct)
                    + P(Stat.BasePoisonDamagePlusPct) + S(Stat.BasePoisonDamagePlusPct)
                    + (!spell ? (long)P(Stat.AttackAilmentDamagePlusPct) + S(Stat.AttackAilmentDamagePlusPct) : 0);
                if (baseIncreased > 0)
                    poisonScale *= Math.Max(0, (baseIncreased + freshPct) / (double)baseIncreased);
            }
            double nonCritScale = poisonScale, critScale = poisonScale;
            if (plan.BleedPoisonMulti is long bleedMulti and not 0 && m.Bleeds.IgnitedAt(now))
            {
                long baseMulti = 100L + P(Stat.DotMultiplierPlus) + S(Stat.DotMultiplierPlus)
                    + P(Stat.ChaosDotMultiplierPlus) + S(Stat.ChaosDotMultiplierPlus)
                    + P(Stat.AilmentDotMultiplierPlus) + S(Stat.AilmentDotMultiplierPlus)
                    + P(Stat.PoisonDotMultiplierPlus) + S(Stat.PoisonDotMultiplierPlus)
                    + (spell ? (long)P(Stat.PoisonDotMultiplierPlusWithSpells) + S(Stat.PoisonDotMultiplierPlusWithSpells) : 0);
                long critBonus = P(Stat.KeystoneElementalOverload) == 0 && S(Stat.KeystoneElementalOverload) == 0
                    ? (long)P(Stat.CriticalAilmentDotMultiplierPlus) + S(Stat.CriticalAilmentDotMultiplierPlus)
                        + P(Stat.CriticalPoisonDotMultiplierPlus) + S(Stat.CriticalPoisonDotMultiplierPlus) : 0;
                if (baseMulti > 0) nonCritScale *= Math.Max(0, (baseMulti + bleedMulti) / (double)baseMulti);
                if (baseMulti + critBonus > 0) critScale *= Math.Max(0, (baseMulti + critBonus + bleedMulti) / (double)(baseMulti + critBonus));
            }
            if (nonCritScale != 1 || critScale != 1)
                effectivePoison = effectivePoison.ScaleDamage(nonCritScale, critScale);
        }
        if (TryPoisonOnHitLocked(player, m, mitigated, spell, critical, playerStats, skill, effectivePoison, now, random,
                poisonSkill, out double poisonDps, out double poisonSeconds, playerAilmentOwned, cursedBeforeHit: preCursed,
                elementalSkillChance: plan.ElementalSkillPoisonChance, ownHit: owned))
        {
            if (player.Reservations.Secondary && playerAilmentOwned && sourceEffect >= 0
                && SkillsFor(player).EffectId(sourceEffect) == "HeraldOfThunder")
                ReservationPoisonLocked(player, now, thunderPoison: true);
            player.Area.ActivePoisonMonsters.Add(targetId);
            if (owned) AlchemistGroundOnAilmentLocked(player, m, DamageType.Chaos, now);
            if (m.Poisons.Stacks(now) > poisonStacksBefore || m.Poisons.Until > poisonUntilBefore)
                ShowPoisonBuff(player, targetId, m, PoisonBuffToShow(player, m, now));
            int reflectionCap = playerHit && plan.PoisonReflectedPlayerHitCap > 0 ? plan.PoisonReflectedPlayerHitCap
                : (ownHit ?? playerHit) ? plan.PoisonReflectedOwnHitCap : 0;
            if (reflectionCap > 0 && playerStats.GetValueOrDefault(Stat.CannotBePoisoned) == 0 && playerStats.GetValueOrDefault(Stat.ImmuneToPoison) == 0
                && MasteryMechanics.AllowsPlayerDamagingAilment(player, playerStats.GetValueOrDefault, now))
            {
                int accepted = m.Poisons.Stacks(now) - poisonStacksBefore;
                if (playerStats.GetValueOrDefault(Stat.CannotHaveMoreThan1DamagingAilment) != 0) accepted = Math.Min(accepted, 1);
                var victim = DamagingAilmentDefencesAt(player, now, playerStats.GetValueOrDefault);
                for (int i = 0; i < accepted && player.IncomingAilments.PoisonStacks(now) < reflectionCap; i++)
                    player.IncomingAilments.ApplyPoison(now, poisonDps, poisonSeconds, reflected: true, victim: victim);
            }
        }
        int fleeChance = plan.BaseFleeChance;
        if (owned && plan.BleedFleeChance != 0 && m.Bleeds.IgnitedAt(now))
            fleeChance = ActorScale.Saturate((long)fleeChance + plan.BleedFleeChance);
        MonsterWhenHitRulesLocked(player, targetId, m, spell, critical, ownMeleeHit, now);
        if (fleeChance > 0 && TryFleeFromHitLocked(player, m, hitOrigin ?? player.Walk.Position(now), fleeChance, now))
        {
            // Which hit made it run, and from what chance: the stat sources are not logged by the panel, and a fleeing
            // monster reads as broken AI (reported live 2026-11-23).
            Console.WriteLine($"[gateway] monster 0x{targetId:x} ({m.Label}) flees from a {(spell ? "spell" : "hit")} " +
                $"0x{sourceSkill:x4}: {fleeChance}% chance, {m.Effects[Stat.MonsterChanceToNotFleePct]}% not to, to {m.FleeTo}");
        }
        if (added.Count + alternate.Count == 0 || player.PlayerLife == 0) return froze;
        if ((ownHit ?? playerHit) && (playerStats.GetValueOrDefault(Stat.NonDamagingAilmentsReflectedToSelf) != 0
                || playerStats.GetValueOrDefault(Stat.ElementalAilmentsReflectedToSelf) != 0)
            || RandomRolls.Chance(m.Effects[Stat.ReflectNonDamagingAilmentsPctChance], 100, random))
        {
            // Scorch and Brittle stop no action, so they act on the player at once, even inside a sweep.
            ReflectAlternateAilmentsLocked(player, alternate, now, playerStats.GetValueOrDefault, random);
        }
        else
        {
            if (!FilterReflectedElementalAilments(added, playerStats, ownHit ?? playerHit)) return froze;
        }
        if (added.Count == 0) return froze;
        if (reflected is not null) reflected.AddRange(added);
        else ReflectAilmentsLocked(player, added, now, playerStats, random);
        return froze;
    }

    static bool TryFleeFromHitLocked(Player player, SpawnedMonster monster, (int X, int Y) from, int chance, double now)
    {
        if (chance <= 0 || monster.Fleeing
            || !MonsterFlee.Rolls(chance, monster.Effects[Stat.MonsterChanceToNotFleePct], AreaRng(player))) return false;
        int size = Math.Max(0, LivingCollision.Size(monster));
        monster.FleeTo = MonsterFlee.Point(monster.Walk.Position(now), from,
            (x, y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y)), AreaRng(player));
        return monster.Fleeing = monster.FleeTo is not null;
    }

    internal static void ReflectPendingAilmentsLocked(Player player, List<MonsterElementalAilments.Effect> pending,
        double now, IReadOnlyDictionary<uint, int> playerStats, Random random)
    {
        if (pending.Count == 0) return;
        var accepted = pending.ToArray();
        pending.Clear();
        ReflectAilmentsLocked(player, accepted, now, playerStats, random);
    }

    /// <summary>Mirrored: the ailments a hit added act on the player as well (wiki Reflect), as they landed, then through
    /// the player's own modifiers; the exact reflected magnitude is not verified. A new freeze cancels the player's action.
    /// In the area's frame.</summary>
    public static void ReflectAilmentsLocked(Player player, IEnumerable<MonsterElementalAilments.Effect> added, double now,
        IReadOnlyDictionary<uint, int> playerStats, Random random)
    {
        if (player.PlayerLife == 0) return;
        var defences = PlayerElementalDefencesAt(player, now, playerStats.GetValueOrDefault);
        ApplyPlayerAilmentsLocked(player, now, ailments =>
        {
            foreach (var e in added)
                ailments.Inflict(Enum.Parse<PlayerElementalAilments.Kind>(e.Kind.ToString()), e.Magnitude,
                    e.Until - e.From, now, defences, random);
        });
    }

    /// <summary>
    /// What changed on the monsters' ailments since the last AI tick, spread ones included, as packets: the chilled, frozen and shocked buffs
    /// (BuffDefinitions 1, 2, 3, which draw BuffVisuals 3, 4, 5) and the virtual_action_speed_+% the native walk
    /// (0x141e827a0) and action clips read, which network stats do not derive (04 §4.1a). A chill re-times the server's
    /// walk by the same factor, so both walk the monster alike. A freeze is not sent there (−100 would divide the native
    /// clip by zero); the AI stops the monster instead, by a Move onto its cell on a predictive client and a knockback's
    /// teleport onto it on a lockstep one (07 §6). In the area's frame.
    /// </summary>
    public static List<(byte[] Packet, string Log)> MonsterAilmentChangesLocked(Player player, double now) =>
        AreaAilmentChangesLocked(player, now);

    /// <summary><see cref="MonsterAilmentChangesLocked"/> for the whole area.</summary>
    public static List<(byte[] Packet, string Log)> AreaAilmentChangesLocked(Player player, double now) =>
        CollectAreaAilmentChangesLocked(player, now) ?? [];

    internal static IReadOnlyList<(byte[] Packet, string Log)> AreaAilmentChangesReadOnlyLocked(Player player, double now) =>
        CollectAreaAilmentChangesLocked(player, now) is { } list ? list : [];

    static List<(byte[] Packet, string Log)>? CollectAreaAilmentChangesLocked(Player player, double now)
    {
        ProliferateLocked(player, now);
        List<(byte[] Packet, string Log)>? changes = null;
        if (ConvertedMonsters.TryGetValue(player.Area, out var converted) && converted.Count > 0)
            ExpireConversionTrapsLocked(player, now, changes ??= []);
        ProliferateIgnitesLocked(player, now);
        TickBlockTarGroundsLocked(player, now);
        if (!MonsterElementalAilments.AnyApplied && !player.Area.HasProliferatedAilments && !player.Area.HasSpiderWebs)
        {
            var living = player.Area.SyncLivingMonsters();
            for (int i = 0; i < living.Count; i++)
            {
                var (id, m) = living[i];
                if (m.Dead || m.Life <= 0 || m.Asleep) continue;
                ProcessMonsterAilmentLocked(player, id, m, now, ref changes);
            }
            return changes;
        }
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (m.Asleep) continue;
            if ((m.Dead || m.Life <= 0)
                && (m.CorpseConsumed || m.Ailments.Shattered
                    || (m.Ailments.Idle && m.RuleAilments.Idle && m.TemporaryAllyUntil <= 0
                        && m.KnockbackPending is null && !BearTraps.TryGetValue(m, out _)
                        && !ExtinguishedMonsters.TryGetValue(m, out _))))
                continue;
            ProcessMonsterAilmentLocked(player, id, m, now, ref changes);
        }
        return changes;
    }

    static void ProcessMonsterAilmentLocked(Player player, uint id, SpawnedMonster m, double now,
        ref List<(byte[] Packet, string Log)>? packets)
    {
        if (m.TemporaryAllyUntil > 0 && (now >= m.TemporaryAllyUntil || m.Dead || m.Life == 0))
            EndConversionTrap(player, id, m, now, packets ??= []);
        if (BearTraps.TryGetValue(m, out _))
            BearTrapChangesLocked(player, id, m, now, packets ??= []);
        // A knockback is presented before the ailment-idle skip: an idle monster still moves.
        if (m.KnockbackPending is (int kx, int ky))
        {
            m.KnockbackPending = null;
            (packets ??= []).Add((InstanceProtocol.Teleport(id, kx, ky, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x0f8 monster 0x{id:x} ({m.Label}) knocked back to ({kx}, {ky})"));
        }
        var a = m.Ailments;
        const ushort HoarfrostBuffRow = 2513;
        if (a.FreezeBuildupChanged(m.Dead || m.Life == 0 ? double.PositiveInfinity : now, out double hoarfrostRemaining))
        {
            if (hoarfrostRemaining > 0)
                player.Area.Buffs.Set(id, BuffRows.Spec(HoarfrostBuffRow, id, null, hoarfrostRemaining));
            else player.Area.Buffs.Clear(id, HoarfrostBuffRow, id);
        }
        double vines = ToxicWalkFactor(m);
        double grasping = StepMonsterGraspingVinesLocked(player.Area, id, m, now);
        double trap = BearTrapWalkFactor(m, now);
        double snare = EnsnaredWalkFactor(m, now);
        if (!m.RuleAilments.Idle)
        {
            var alternateBuffs = AlternateAilmentBuffs(id, $"monster 0x{id:x} ({m.Label})", m.RuleAilments, now);
            if (alternateBuffs.Count > 0) (packets ??= []).AddRange(alternateBuffs);
        }
        StepExtinguishedBuffLocked(player.Area, id, m, now);
        int groundHinder = MonsterGroundHinder(player.Area, m, now);
        int tarSlow = BlockTarSlowPct(player.Area, m, now);
        bool elementalIdle = a.Idle && now >= m.ReceivedActionUntil;
        bool lowLifeMove = MonsterOnLowLife(m) && m.Effects[Stat.MovementVelocityPlusPctWhenOnLowLife] != 0;
        bool temporaryMove = m.Effects.MovementPct != m.Mods.Effects.MovementPct
            || MonsterSkills.BramblebackRunningPct(m, now) != 0;
        bool onslaught = m.TemporaryStats.ContainsKey(EnemyOnslaughtKey);
        if (elementalIdle && groundHinder == 0 && tarSlow == 0 && !onslaught && !TimedWalkDebuff(now, m) && SpiderHinder(m, now) == 0
            && vines == 1 && grasping == 1 && trap == 1 && snare == 1
            && m.Effects[Stat.ActionSpeedMinusPct] == 0 && m.Effects[Stat.ActionSpeedIsAtMost90Pct] == 0
            && a.WalkFactor == 1 && a.SentActionSpeed == 0 && !m.MaimedMovementShown && !lowLifeMove && !temporaryMove) return;
        if (!elementalIdle) PresentMonsterElementalAilmentsLocked(player, id, a, now);
        // Only fall back to freeze: false when freeze actually stops the monster (factor == 0), so a frozen boss
        // clamped by BossMods.ActionFloor (e.g. 0.5) still syncs -50% VirtualActionSpeedPlusPct to the client.
        double actionWithFreeze = MonsterActionFactor(m, now, freeze: true);
        double action = actionWithFreeze > 0 ? actionWithFreeze : MonsterActionFactor(m, now, freeze: false);
        int speed = (int)Math.Round(100 * (action - 1));
        if (speed != a.SentActionSpeed && Stat.VirtualActionSpeedPlusPct is var key)
        {
            RetimeMonsterMeleeClockLocked(m, now, speed);
            a.SentActionSpeed = speed;
            SetStats(player, id, [(key, speed)]);
        }
        var shockSpeeds = a.ShockSpeedModifiers(now);
        if (m.Attack?.Spell == true && shockSpeeds.Cast != 0) player.Area.SlowedAttackers.Add(id);
        SyncMonsterWalkLocked(player.Area, id, m, now, speed, vines, trap, snare, groundHinder,
            grasping, lowLifeMove, temporaryMove, tarSlow);
    }

    static int MonsterGroundHinder(World area, SpawnedMonster monster, double now) =>
        Math.Max(StormbindHinder(area, monster, now),
            Math.Max(VoidSphereHinder(area, monster, now), TornadoHinder(area, monster, now)));

    static void SyncMonsterWalkLocked(World area, uint id, SpawnedMonster m, double now, int speed,
        double vines, double trap, double snare, int groundHinder, double grasping, bool lowLifeMove, bool temporaryMove,
        int tarSlow = 0)
    {
        var a = m.Ailments;
        var (walk, movementPct) = MonsterWalkModifiers(m, now, speed, vines, trap, snare, groundHinder, grasping, tarSlow);
        if (walk != a.WalkFactor)
        {
            // PlayerWalk cannot represent zero. Keep the last recoverable speed so thawing or an expiry can restore
            // it without dividing by a zero factor.
            if (walk <= 0)
            {
                if (a.WalkFactor > 0) m.WalkSpeedAtZeroFactor = m.Walk.Speed / a.WalkFactor;
            }
            else
            {
                double baseline = a.WalkFactor > 0
                    ? m.Walk.Speed / a.WalkFactor
                    : m.WalkSpeedAtZeroFactor;
                if (baseline > 0) m.Walk.SetSpeed(baseline * walk, now);
            }
            a.WalkFactor = walk;
        }
        bool maimed = groundHinder != 0 || tarSlow != 0 || TimedWalkDebuff(now, m) || SpiderHinder(m, now) != 0 || a.ShockSpeedModifiers(now).Movement != 0
            || lowLifeMove || temporaryMove || trap != 1 || snare != 1 || grasping != 1;
        bool maimShown = m.MaimedMovementShown;
        bool movementChanged = maimed
            ? !maimShown || movementPct != m.MaimedMovementShownPct
            : maimShown && movementPct != m.MaimedMovementShownPct;
        m.MaimedMovementShown = maimed;
        if (movementChanged)
        {
            m.MaimedMovementShownPct = movementPct;
            area.Stats.Set(id, Stat.MovementVelocityPlusPct, movementPct);
        }
        else if (!m.MaimedMovementShown)
        {
            m.MaimedMovementShownPct = 0;
        }
    }

    static void PresentMonsterElementalAilmentsLocked(Player player, uint id, MonsterElementalAilments ailments, double now)
    {
        foreach (var (kind, removed, added, magnitude, source) in ailments.PresentWithSource(now))
        {
            if (removed is not null && added is null) player.Area.Buffs.ClearRow(id, (ushort)(kind + 1));
            if (added is not null) SetAilmentBuff(player, id, kind, magnitude, source, ailments.Remaining(kind, now),
                AilmentArtVisual(player, kind switch { Kind.Chill => "chill", Kind.Freeze => "freeze", _ => "shock" }));
        }
    }

    static (double Factor, int Pct) MonsterWalkModifiers(SpawnedMonster m, double now, int actionSpeedPct, double vines,
        double trap, double snare, int groundHinder = 0, double grasping = 1, int tarSlow = 0)
    {
        // Maim changes movement only. Bear Trap's movement multiplier also enters the client's movement_velocity stat.
        bool speedFloored = m.Effects[Stat.MovementSpeedCannotBeReducedBelowBase] > 0;
        var movement = MaimedMovementFactor(m, now, groundHinder, tarSlow);
        int finalPct = movement.Pct;
        double lessMove = trap * snare * grasping * (now < m.CoveredInAshUntil ? .8 : 1) * (Enervated(m, now) ? .8 : 1);
        if (lessMove != 1 && !(speedFloored && lessMove < 1))
            finalPct = (int)Math.Round((100 + finalPct) * lessMove - 100);
        // Match the client's float32 walk speed by deriving both factors from the exact integer-rounded
        // VirtualActionSpeedPlusPct and MovementVelocityPlusPct stats published in 0x01b3.
        double clientAction = Math.Max(0, 1 + actionSpeedPct / 100.0);
        int clientBasePct = MonsterClientMovementPct(m.Mods.Effects, m.Mods.Effects.MovementPct);
        int clientFinalPct = MonsterClientMovementPct(m.Effects, finalPct);
        double movementFactor;
        if (lessMove == 0 && !speedFloored)
            movementFactor = 0;
        else if (clientFinalPct == clientBasePct)
            movementFactor = 1;
        else
        {
            double Movement(int pct) => m.Variety is { } variety
                ? MonsterSpeedRoll.Factor(m.SpeedRoll) * Math.Max(1, variety.MovementSpeed * (100 + pct) / 100.0)
                : Math.Max(.01, 1 + pct / 100.0);
            movementFactor = Movement(clientFinalPct) / Movement(clientBasePct);
        }
        double walk = (speedFloored ? Math.Max(1, clientAction) : clientAction) * movementFactor;
        return (speedFloored ? walk : walk * vines, clientFinalPct);
    }

    /// <summary>
    /// The ailment buff on a monster (0x1c1): no duration (the server ends it with 0x1c2, so a pause cannot desync it).
    /// All three rows have the +0xff bool, so the reader takes a u16 (+0x82); chilled and shocked are IsRecovery and
    /// carry their one GrantedStats value (action_speed_-%_from_chill, base_damage_taken_+%_from_shock), the magnitude.
    /// The client shows that value increased by +0x82 percent (a 15% shock with +0x82 15 shows 17%, live 2026-11-03),
    /// so +0x82 is 0.
    /// </summary>
    // Freeze carries no value, so it is the one sent with its duration (u68): without one the client draws no icon under
    // the monster's life bar (live 2026-10-30). Chill and shock still end only by 0x1c2.
    // An elemental ailment's buff (its row is the kind's + 1): one per object, whoever caused it.
    public static void SetAilmentBuff(Player player, uint id, Kind kind, int magnitude, uint source, double seconds = 0, ushort? visual = null)
    {
        player.Area.Buffs.ClearRow(id, (ushort)(kind + 1));
        player.Area.Buffs.Set(id, new((ushort)(kind + 1), source, U82: 0, Values: kind == Kind.Freeze ? null : [(uint)magnitude],
            U68: kind == Kind.Freeze && seconds > 0 ? Buff.Seconds(seconds) : null, Visual: visual));
    }
    public static void AilmentsOnHitLocked(Player player, SpawnedMonster m, DamagePacket mitigated, bool spell,
        bool critical, int criticalMultiplier, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double now, Random random, List<MonsterElementalAilments.Effect>? reflected = null,
        MonsterPoisons.Settings poison = default, ushort sourceSkill = 0, (int X, int Y)? hitOrigin = null) =>
        AilmentsOnHitLocked(player, player.Area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, m)).Key, m,
            mitigated, spell, critical, criticalMultiplier, playerStats, skill, now, random, reflected, poison,
            sourceSkill, BlindHitInput.Capture(playerStats, skill), hitOrigin);

}

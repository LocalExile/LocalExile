using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary><c>BuffDefinitions</c> row for <c>extinguished</c> (IsRecovery = 0, no values).</summary>
    public const ushort ExtinguishedBuffRow = 2055;

    /// <summary>Base duration of Extinguished on hit in seconds (PoE 3.29).</summary>
    public const double ExtinguishedDurationSeconds = 4.0;

    /// <summary>Extinguished enemies deal 25% less Fire Damage (PoE 3.29).</summary>
    public const int ExtinguishedFireDamageLessPct = 25;

    /// <summary>Duration in seconds for <see cref="Stat.ChanceToGainUnholyMightOnKillFor3SecondsPct"/>.</summary>
    public const double UnholyMightOnKill3Seconds = 3.0;

    /// <summary>Radius in cells (2.5m) for <see cref="Stat.BasePctMaximumLifeInflictedAsAoeFireDamageWhenHit"/>.</summary>
    public const int RetaliationFireAoeRadius = 25;

    sealed class ExtinguishedState
    {
        public double Until = double.NegativeInfinity;
        public double ShownUntil = double.NegativeInfinity;
        public uint SourceId;
        public bool BuffShown;
    }

    sealed class GloveRageCooldownState
    {
        public GameArea? Area;
        public int Epoch;
        public double ReadyAt = double.NegativeInfinity;
    }

    static readonly RuleTable<SpawnedMonster, ExtinguishedState> ExtinguishedMonsters = new();
    static readonly RuleTable<Player, GloveRageCooldownState> GloveRageOnHitCooldowns = new();

    [ThreadStatic] static List<EntityId>? retaliationFireCandidates;

    /// <summary>Rolls <see cref="Stat.ExtinguishOnHitPctChance"/> and inflicts Extinguished for 4 seconds on a living
    /// hostile monster. Extinguished enemies cannot Ignite and deal 25% less Fire Damage.</summary>
    public static bool TryApplyExtinguishOnHitLocked(Player player, SpawnedMonster monster,
        IReadOnlyDictionary<uint, int> playerStats, double now, Random? random = null)
    {
        if (!double.IsFinite(now) || !monster.Hostile || monster.Dead || monster.Life == 0 || monster.Invulnerable)
            return false;
        int chance = playerStats.GetValueOrDefault(Stat.ExtinguishOnHitPctChance);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, random ?? AreaRng(player)))
            return false;
        double rate = monster.RecipientDebuffRate;
        double duration = double.IsFinite(rate) && rate > 0 ? ExtinguishedDurationSeconds / rate : ExtinguishedDurationSeconds;
        if (!double.IsFinite(duration) || duration <= 0) return false;
        var state = ExtinguishedMonsters.GetOrCreateValue(monster);
        double until = now + duration;
        if (until > state.Until) state.Until = until;
        state.SourceId = player.Id;
        monster.PresentationChanged?.Invoke();
        return true;
    }

    /// <summary>Whether <paramref name="monster"/> is currently Extinguished at <paramref name="now"/>.</summary>
    public static bool IsMonsterExtinguished(SpawnedMonster monster, double now) =>
        double.IsFinite(now) && !monster.Dead && monster.Life > 0
        && ExtinguishedMonsters.TryGetValue(monster, out var state) && now < state.Until;

    /// <summary>Whether <paramref name="monster"/> is prevented from inflicting Ignite (Extinguished enemies cannot Ignite).</summary>
    public static bool MonsterCannotIgnite(SpawnedMonster monster, double now) =>
        IsMonsterExtinguished(monster, now);

    /// <summary>Applies Extinguished's 25% less Fire Damage penalty to an outgoing monster damage packet.</summary>
    public static DamagePacket ApplyExtinguishedFireDamagePenalty(SpawnedMonster monster, DamagePacket packet, double now)
    {
        if (!IsMonsterExtinguished(monster, now) || ReferenceEquals(packet, DamagePacket.Empty)) return packet;
        const double factor = (100 - ExtinguishedFireDamageLessPct) / 100.0;
        return packet.Select(static (type, range) => type == DamageType.Fire ? range.Scale(factor) : range);
    }

    /// <summary>Synchronizes the <c>extinguished</c> buff icon (row 2055) on <paramref name="monster"/> during enemy debuff stepping.</summary>
    public static void StepExtinguishedBuffLocked(GameArea area, uint monsterId, SpawnedMonster monster, double now)
    {
        if (!ExtinguishedMonsters.TryGetValue(monster, out var state)) return;
        if (!double.IsFinite(now) || monster.Dead || monster.Life == 0 || !monster.Hostile || now >= state.Until)
        {
            if (state.BuffShown)
            {
                area.Buffs.Clear(monsterId, ExtinguishedBuffRow, state.SourceId);
                state.BuffShown = false;
            }
            state.ShownUntil = double.NegativeInfinity;
            if (monster.Dead || monster.Life == 0 || !double.IsFinite(now) || now >= state.Until)
                ExtinguishedMonsters.Remove(monster);
            return;
        }
        if (!state.BuffShown || state.ShownUntil != state.Until)
        {
            double rate = monster.RecipientDebuffRate;
            double remaining = (state.Until - now) * (double.IsFinite(rate) && rate > 0 ? rate : 1.0);
            if (!double.IsFinite(remaining) || remaining <= 0) return;
            area.Buffs.Set(monsterId, new(ExtinguishedBuffRow, state.SourceId, U68: Buff.Seconds(remaining)));
            state.BuffShown = true;
            state.ShownUntil = state.Until;
        }
    }

    /// <summary>Rolls <see cref="Stat.ChanceToGainUnholyMightOnKillFor3SecondsPct"/> on kill and grants timed
    /// Unholy Might for 3 seconds via <see cref="GrantTimedUnholyMightLocked"/>.</summary>
    public static bool TryGrantUnholyMight3SecondsOnKillLocked(Player player, IReadOnlyDictionary<uint, int>? stats,
        double now, Random? random = null)
    {
        if (!double.IsFinite(now) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        var resolved = stats ?? PlayerStatValues(player);
        int chance = resolved.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnKillFor3SecondsPct);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, random ?? AreaRng(player))) return false;
        GrantTimedUnholyMightLocked(player, now, UnholyMightOnKill3Seconds);
        return true;
    }

    /// <summary>Scales Tempest Shield's Spell Block chance by <see cref="Stat.TempestShieldBuffEffectPlusPct"/>.</summary>
    public static int ScaledTempestShieldSpellBlockPct(int baseSpellBlockPct, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (baseSpellBlockPct <= 0) return 0;
        int effectPct = playerStats.GetValueOrDefault(Stat.TempestShieldBuffEffectPlusPct);
        if (effectPct == 0) return baseSpellBlockPct;
        double scale = Math.Max(0.0, (100.0 + effectPct) / 100.0);
        return double.IsFinite(scale) ? (int)Math.Clamp(Math.Floor(baseSpellBlockPct * scale), 0, int.MaxValue) : baseSpellBlockPct;
    }

    /// <summary>Computes Tempest Shield's effective Spell Block chance for <paramref name="aura"/>.</summary>
    public static int ScaledTempestShieldSpellBlockPct(Player player, AuraCatalog.Aura aura,
        IReadOnlyDictionary<uint, int> playerStats) =>
        ScaledTempestShieldSpellBlockPct(ReservationStat(player, aura, Stat.ShieldSpellBlockPct), playerStats);

    static bool HasPlayerAuraEffect(Player player, string effectId)
    {
        foreach (var aura in player.Auras.Values)
            if (aura.EffectId == effectId) return true;
        return false;
    }

    /// <summary>Applies attribute-scaled, fortified, Discipline, and during-flask combat affixes to a mutable stat
    /// source dictionary (zero-LINQ, lazy flag reads, overflow-safe).</summary>
    public static void ApplyEldritchCombatSourceBonuses(Dictionary<uint, int> sources, int strength, int dexterity,
        IReadOnlyDictionary<string, bool> conditionFlags, Player player)
    {
        int clampedStr = Math.Max(0, strength);
        int clampedDex = Math.Max(0, dexterity);

        if (sources.TryGetValue(Stat.AccuracyRatingPlusPer2Dexterity, out int accPer2Dex) && accPer2Dex != 0)
            AddSaturatedEldritch(sources, Stat.AccuracyRating, (long)accPer2Dex * (clampedDex / 2));

        if (sources.TryGetValue(Stat.AreaDamagePlusPctPer12Strength, out int areaDmgPer12Str) && areaDmgPer12Str != 0)
            AddSaturatedEldritch(sources, Stat.AreaDamagePlusPct, (long)areaDmgPer12Str * (clampedStr / 12));

        if (clampedStr >= 500 && sources.TryGetValue(Stat.AreaOfEffectPlusPctWith500OrMoreStrength, out int aoe500Str) && aoe500Str != 0)
            AddSaturatedEldritch(sources, Stat.BaseSkillAreaOfEffectPlusPct, aoe500Str);

        if (sources.TryGetValue(Stat.ArmourAndEvasionRatingPlusWhileFortified, out int fortDef) && fortDef != 0
            && conditionFlags.GetValueOrDefault("_while_fortified"))
        {
            AddSaturatedEldritch(sources, Stat.BasePhysicalDamageReductionRating, fortDef);
            AddSaturatedEldritch(sources, Stat.BaseEvasionRating, fortDef);
        }

        if (sources.TryGetValue(Stat.EnergyShieldRegenerationRatePerMinutePctWhileAffectedByDiscipline, out int discEsRegen)
            && discEsRegen != 0 && HasPlayerAuraEffect(player, "Discipline"))
            AddSaturatedEldritch(sources, Stat.BaseEnergyShieldRegenerationRatePerMinutePct, discEsRegen);

        bool hasEsDelay = sources.TryGetValue(Stat.EnergyShieldDelayDuringFlaskEffectMinusPct, out int esDelay) && esDelay != 0;
        bool hasStunRed = sources.TryGetValue(Stat.StunThresholdReductionPlusPctWhileUsingFlask, out int stunRed) && stunRed != 0;
        if ((hasEsDelay || hasStunRed) && conditionFlags.GetValueOrDefault(StatConditions.DuringAnyFlaskEffect))
        {
            if (hasEsDelay) AddSaturatedEldritch(sources, Stat.EnergyShieldDelayMinusPct, esDelay);
            if (hasStunRed) AddSaturatedEldritch(sources, Stat.BaseStunThresholdReductionPlusPct, stunRed);
        }
    }

    static void AddSaturatedEldritch(Dictionary<uint, int> sources, uint key, long delta)
    {
        if (delta == 0) return;
        sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + delta);
    }

    /// <summary>Deals <see cref="Stat.BasePctMaximumLifeInflictedAsAoeFireDamageWhenHit"/>% of the player's maximum Life
    /// as AoE Fire Damage to nearby living hostile monsters when Hit (zero-LINQ).</summary>
    public static int TriggerMaxLifeAoeFireWhenHitLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (!double.IsFinite(now) || player.PlayerLife == 0 || player.PlayerMaxLife == 0) return 0;
        int pct = playerStats.GetValueOrDefault(Stat.BasePctMaximumLifeInflictedAsAoeFireDamageWhenHit);
        if (pct <= 0) return 0;
        int fireDamage = ActorScale.Saturate((long)player.PlayerMaxLife * pct / 100);
        if (fireDamage <= 0) return 0;

        var area = player.Area;
        if (area.Monsters.Count == 0) return 0;
        var here = player.Walk.Position(now);
        var candidates = retaliationFireCandidates ??= [];
        candidates.Clear();
        area.Grid.Near(here, RetaliationFireAoeRadius + GameArea.WalkSlack, candidates);
        if (candidates.Count == 0) return 0;

        var packet = DamagePacket.Of(DamageType.Fire, fireDamage, fireDamage);
        int damaged = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            uint id = candidates[i].Value;
            if (!area.Monsters.TryGetValue(id, out var m) || !m.Hostile || m.Dead || m.Life == 0
                || m.Invulnerable || m.Effects[Stat.BaseCannotBeDamaged] > 0)
                continue;
            if (Dist(m.Walk.Position(now), here) > RetaliationFireAoeRadius) continue;
            ApplyMeleeThornsDamageLocked(player, id, m, packet, now);
            damaged++;
        }
        return damaged;
    }

    /// <summary>Eldritch glove implicit <see cref="Stat.GloveImplicitGainRageOnAttackHitCooldownMs"/>: grants 1 Rage on
    /// Attack hit subject to its per-player internal cooldown in milliseconds.</summary>
    public static bool TryGainGloveImplicitRageOnAttackHitLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
        bool isAttack, double now)
    {
        if (!isAttack || !double.IsFinite(now) || player.PlayerLife == 0 || player.RageRetired
            || player.Closed || player.LeavingArea)
            return false;
        int cooldownMs = playerStats.GetValueOrDefault(Stat.GloveImplicitGainRageOnAttackHitCooldownMs);
        if (cooldownMs <= 0) return false;

        var state = GloveRageOnHitCooldowns.GetOrCreateValue(player);
        bool sameLife = ReferenceEquals(state.Area, player.Area) && state.Epoch == player.IncomingHitEpoch;
        if (sameLife && now < state.ReadyAt) return false;

        var inputs = RageStats.Inputs(player, name => RageStat(playerStats, name));
        bool gained = player.Rage.Gain(1, now, inputs,
            soulGainPrevention: RageStat(playerStats, Stat.HasSoulGainPrevention) != 0);
        if (!gained) return false;

        state.Area = player.Area;
        state.Epoch = player.IncomingHitEpoch;
        state.ReadyAt = now + cooldownMs / 1000.0;
        return true;
    }

    /// <summary>Global Accuracy more multiplier from <see cref="Stat.AccuracyRatingIsDoubled"/>
    /// (PoE 3.29: "50% more Global Accuracy Rating", i.e. 1.5x).</summary>
    public static double GlobalAccuracyMoreMultiplier(IReadOnlyDictionary<uint, int> playerStats) =>
        playerStats.GetValueOrDefault(Stat.AccuracyRatingIsDoubled) != 0 ? 1.5 : 1.0;
}

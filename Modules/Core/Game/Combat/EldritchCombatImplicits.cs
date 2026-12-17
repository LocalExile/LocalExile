using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary><c>BuffDefinitions</c> row for <c>extinguished</c> (IsRecovery = 0, grants Stats row 2809
    /// <c>cannot_inflict_status_ailments</c>).</summary>
    public const ushort ExtinguishedBuffRow = 2055;

    /// <summary>Base duration of Extinguished on hit in seconds (PoE 3.29).</summary>
    public const double ExtinguishedDurationSeconds = 4.0;

    /// <summary>Duration in seconds for <see cref="Stat.ChanceToGainUnholyMightOnKillFor3SecondsPct"/>.</summary>
    public const double UnholyMightOnKill3Seconds = 3.0;

    /// <summary>Radius in cells (1.8m) for <see cref="Stat.BasePctMaximumLifeInflictedAsAoeFireDamageWhenHit"/>.</summary>
    public const int RetaliationFireAoeRadius = 18;

    sealed class ExtinguishedState
    {
        public double Until = double.NegativeInfinity;
        public double ShownUntil = double.NegativeInfinity;
        public double ShownRate = double.NaN;
        public bool BuffShown;
    }

    static readonly RuleTable<SpawnedMonster, ExtinguishedState> ExtinguishedMonsters = new();

    [ThreadStatic] static List<EntityId>? retaliationFireCandidates;

    /// <summary>Rolls <see cref="Stat.ExtinguishOnHitPctChance"/> and inflicts Extinguished for 4 seconds on a living
    /// hostile monster. Extinguished enemies cannot inflict Elemental Ailments (PoE 3.29 BuffDefinitions row 2055 ->
    /// Stats row 2809 <c>cannot_inflict_status_ailments</c>).</summary>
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
        monster.PresentationChanged?.Invoke();
        return true;
    }

    /// <summary>Whether <paramref name="monster"/> is currently Extinguished at <paramref name="now"/>.</summary>
    public static bool IsMonsterExtinguished(SpawnedMonster monster, double now) =>
        double.IsFinite(now) && !monster.Dead && monster.Life > 0
        && ExtinguishedMonsters.TryGetValue(monster, out var state) && now < state.Until;

    /// <summary>Clears Extinguished state and its buff icon (row 2055) immediately on monster death.</summary>
    public static void ClearExtinguishedLocked(GameArea area, uint monsterId, SpawnedMonster monster)
    {
        if (!ExtinguishedMonsters.TryGetValue(monster, out var state)) return;
        if (state.BuffShown && monsterId != 0)
        {
            area.Buffs.Clear(monsterId, ExtinguishedBuffRow, monsterId);
            state.BuffShown = false;
        }
        state.ShownUntil = double.NegativeInfinity;
        ExtinguishedMonsters.Remove(monster);
    }

    /// <summary>Synchronizes the <c>extinguished</c> buff icon (row 2055) on <paramref name="monster"/> during enemy
    /// debuff stepping. Keyed by stable <paramref name="monsterId"/> source so co-op refreshes overwrite cleanly.</summary>
    public static void StepExtinguishedBuffLocked(GameArea area, uint monsterId, SpawnedMonster monster, double now)
    {
        if (!ExtinguishedMonsters.TryGetValue(monster, out var state)) return;
        if (!double.IsFinite(now) || monster.Dead || monster.Life == 0 || !monster.Hostile || now >= state.Until)
        {
            if (state.BuffShown)
            {
                area.Buffs.Clear(monsterId, ExtinguishedBuffRow, monsterId);
                state.BuffShown = false;
            }
            state.ShownUntil = double.NegativeInfinity;
            if (monster.Dead || monster.Life == 0 || !double.IsFinite(now) || now >= state.Until)
                ExtinguishedMonsters.Remove(monster);
            return;
        }
        double rate = monster.RecipientDebuffRate;
        double effectiveRate = double.IsFinite(rate) && rate > 0 ? rate : 1.0;
        if (!state.BuffShown || state.ShownUntil != state.Until || state.ShownRate != effectiveRate)
        {
            double remaining = (state.Until - now) * effectiveRate;
            if (!double.IsFinite(remaining) || remaining <= 0) return;
            area.Buffs.Set(monsterId, BuffRows.Spec(ExtinguishedBuffRow, monsterId, null, remaining) with
            {
                F6c = effectiveRate != 1.0 ? (float)effectiveRate : null,
            });
            state.BuffShown = true;
            state.ShownUntil = state.Until;
            state.ShownRate = effectiveRate;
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
        return (int)Math.Clamp(decimal.Truncate((decimal)baseSpellBlockPct * Math.Max(0m, 100m + effectPct) / 100m),
            0, int.MaxValue);
    }

    /// <summary>Computes Tempest Shield's effective Spell Block chance for <paramref name="aura"/>.</summary>
    public static int ScaledTempestShieldSpellBlockPct(Player player, AuraCatalog.Aura aura,
        IReadOnlyDictionary<uint, int> playerStats) =>
        ScaledTempestShieldSpellBlockPct(ReservationStat(player, aura, Stat.ShieldSpellBlockPct), playerStats);

    /// <summary>Applies attribute-scaled, fortified, and during-flask combat affixes to a mutable stat source
    /// dictionary (zero-LINQ, lazy flag reads, overflow-safe).</summary>
    public static void ApplyEldritchCombatSourceBonuses(Dictionary<uint, int> sources, int strength, int dexterity,
        IReadOnlyDictionary<string, bool> conditionFlags)
    {
        ApplyEldritchAttributeBonuses(sources, sources, strength, dexterity);
        if (strength >= 400 && sources.TryGetValue(Stat.LifeRegenerationRatePerMinutePctWith400OrMoreStrength, out int regen400Str))
            AddSaturatedEldritch(sources, Stat.LifeRegenerationRatePerMinutePct, regen400Str);

        if (sources.TryGetValue(Stat.ArmourAndEvasionRatingPlusWhileFortified, out int fortDef) && fortDef != 0
            && conditionFlags.GetValueOrDefault("_while_fortified"))
        {
            AddSaturatedEldritch(sources, Stat.BasePhysicalDamageReductionRating, fortDef);
            AddSaturatedEldritch(sources, Stat.BaseEvasionRating, fortDef);
        }

        bool hasEsDelay = sources.TryGetValue(Stat.EnergyShieldDelayDuringFlaskEffectMinusPct, out int esDelay) && esDelay != 0;
        bool hasStunRed = sources.TryGetValue(Stat.StunThresholdReductionPlusPctWhileUsingFlask, out int stunRed) && stunRed != 0;
        if ((hasEsDelay || hasStunRed) && conditionFlags.GetValueOrDefault(StatConditions.DuringAnyFlaskEffect))
        {
            if (hasEsDelay) AddSaturatedEldritch(sources, Stat.EnergyShieldDelayMinusPct, esDelay);
            if (hasStunRed) AddSaturatedEldritch(sources, Stat.BaseStunThresholdReductionPlusPct, stunRed);
        }
    }

    static void ApplyEldritchAttributeBonuses(Dictionary<uint, int> sources, IReadOnlyDictionary<uint, int> coefficients,
        int strength, int dexterity)
    {
        int clampedStr = Math.Max(0, strength);
        int clampedDex = Math.Max(0, dexterity);

        if (coefficients.TryGetValue(Stat.AccuracyRatingPlusPer2Dexterity, out int accPer2Dex) && accPer2Dex != 0)
            AddSaturatedEldritch(sources, Stat.AccuracyRating, (long)accPer2Dex * (clampedDex / 2));

        if (coefficients.TryGetValue(Stat.AreaDamagePlusPctPer12Strength, out int areaDmgPer12Str) && areaDmgPer12Str != 0)
            AddSaturatedEldritch(sources, Stat.AreaDamagePlusPct, (long)areaDmgPer12Str * (clampedStr / 12));

        if (clampedStr >= 500 && coefficients.TryGetValue(Stat.AreaOfEffectPlusPctWith500OrMoreStrength, out int aoe500Str) && aoe500Str != 0)
            AddSaturatedEldritch(sources, Stat.BaseSkillAreaOfEffectPlusPct, aoe500Str);
        if (clampedStr >= 500 && coefficients.TryGetValue(Stat.StunThresholdReductionPlusPctWith500OrMoreStrength, out int stun500Str))
            AddSaturatedEldritch(sources, Stat.BaseStunThresholdReductionPlusPct, stun500Str);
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
        if (!double.IsFinite(now) || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.PlayerMaxLife == 0) return 0;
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
                || m.Invulnerable || m.Effects[Stat.BaseCannotBeDamaged] > 0
                || m.Effects[Stat.ImmuneToReflectedDamage] > 0)
                continue;
            if (Dist(m.Walk.Position(now), here) > RetaliationFireAoeRadius) continue;
            ApplyMeleeThornsDamageLocked(player, id, m, packet, now);
            damaged++;
        }
        return damaged;
    }
}

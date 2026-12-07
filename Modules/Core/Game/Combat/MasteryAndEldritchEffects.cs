using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class MasteryEldritchPlayerState
    {
        // Eldritch glove implicit: Gain 1 Rage on Attack Hit, no more than once every X ms.
        public double NextGloveRageAt = double.NegativeInfinity;

        // Recovery Mastery: Consume a nearby Corpse every 3 seconds to recover X% of max Life.
        public double NextCorpseRecoveryAt = double.NegativeInfinity;

        // Staff Mastery: Unholy Might buff granted on Block.
        public double UnholyMightFromBlockUntil = double.NegativeInfinity;

        // Link Masteries: active link beam state & count.
        public bool LinkBeamActive;
    }

    sealed class MasteryEldritchMonsterState
    {
        // Eater of Worlds implicit: Extinguish on Hit (25% less damage with hits & ailments, cannot ignite, 4s).
        public double ExtinguishedUntil = double.NegativeInfinity;
    }

    static readonly Store<Player, MasteryEldritchPlayerState> MasteryEldritchPlayers = new();
    static readonly RuleTable<SpawnedMonster, MasteryEldritchMonsterState> MasteryEldritchMonsters = new();
    static readonly RuleTable<GameArea, AreaFrames> MasteryEldritchAreaFrames = new();
    static MasteryEldritchPlayerState MasteryEldritchStateOf(Player player) => MasteryEldritchPlayers.GetValue(player, static _ => new());

    public static void RegisterAreaFrames(GameArea area, AreaFrames frames) => MasteryEldritchAreaFrames.AddOrUpdate(area, frames);

    static Player[] MasteryEldritchPlayersIn(GameArea area) =>
        MasteryEldritchAreaFrames.TryGetValue(area, out var frames) ? frames.Players() : [];

    public const double ExtinguishDurationSeconds = 4.0;
    public const int ExtinguishLessDamagePct = -25;
    public const double CorpseMasteryIntervalSeconds = 3.0;
    public const int MasteryNearbyRadius = 60;

    static readonly string[] CorpseRecInputs = ["max_life", "pct"],
        AilmentDoubleDmgInputs = ["per_ailment_pct", "ailment_count"],
        EnemyEleLeechInputs = ["fire", "fire_pm", "cold", "cold_pm", "lightning", "lightning_pm"],
        ManaDegenInputs = ["per_minute", "in_grace"],
        NearbyRegenFactorInputs = ["regen_pct"],
        ExtinguishFactorInputs = ["active"];
    static (int Version, Formula? CorpseRec, Formula? AilmentDouble, Formula? EnemyLeech, Formula? ManaDegen,
        Formula? NearbyRegen, Formula? Extinguish) _wave10Formulas = (-1, null, null, null, null, null, null);

    static (int Version, Formula? CorpseRec, Formula? AilmentDouble, Formula? EnemyLeech, Formula? ManaDegen,
        Formula? NearbyRegen, Formula? Extinguish) MasteryEldritchFormulas()
    {
        var cached = _wave10Formulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v,
            Quantities.For("corpse_mastery_life_recovery", CorpseRecInputs),
            Quantities.For("ailment_types_double_damage_chance", AilmentDoubleDmgInputs),
            Quantities.For("enemy_elemental_leech_amount", EnemyEleLeechInputs, inDoubles: true),
            Quantities.For("mana_degen_per_second", ManaDegenInputs, inDoubles: true),
            Quantities.For("nearby_enemy_regen_factor", NearbyRegenFactorInputs, inDoubles: true),
            Quantities.For("extinguished_damage_factor", ExtinguishFactorInputs, inDoubles: true));
        _wave10Formulas = cached;
        return cached;
    }

    /// <summary>Recovery Mastery: Life recovered when consuming a nearby corpse every 3s.</summary>
    public static int ComputeCorpseMasteryLifeRecovery(uint maxLife, int pct)
    {
        int code = (int)Math.Clamp((long)maxLife * Math.Max(0, pct) / 100L, 0, int.MaxValue);
        return MasteryEldritchFormulas().CorpseRec is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [maxLife, pct]), 0, int.MaxValue) : code;
    }

    /// <summary>Essence mod: X% chance to deal Double Damage per distinct ailment type inflicted on the enemy (capped 0..100%).</summary>
    public static int ComputeAilmentTypesDoubleDamageChance(int perAilmentPct, int distinctAilmentTypes)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perAilmentPct) * Math.Max(0, distinctAilmentTypes), 0, 100);
        return MasteryEldritchFormulas().AilmentDouble is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [perAilmentPct, distinctAilmentTypes]), 0, 100) : code;
    }

    /// <summary>Kalandra reflected mod: Life leeched by enemy from elemental damage taken by the player.</summary>
    public static double ComputeEnemyElementalLeechAmount(double fire, int firePermyriad,
        double cold, int coldPermyriad, double lightning, int lightningPermyriad)
    {
        double code = Math.Max(0, fire) * Math.Max(0, firePermyriad) / 10_000d
            + Math.Max(0, cold) * Math.Max(0, coldPermyriad) / 10_000d
            + Math.Max(0, lightning) * Math.Max(0, lightningPermyriad) / 10_000d;
        return MasteryEldritchFormulas().EnemyLeech is { } f
            ? Math.Max(0, Quantities.RunDouble(f, code, [fire, firePermyriad, cold, coldPermyriad, lightning, lightningPermyriad])) : code;
    }

    /// <summary>Kalandra reflected mod: Mana lost per second while not in area grace period.</summary>
    public static double ComputeManaDegenPerSecond(int perMinute, bool inGrace)
    {
        double code = inGrace || perMinute <= 0 ? 0d : perMinute / 60d;
        return MasteryEldritchFormulas().ManaDegen is { } f
            ? Math.Max(0, Quantities.RunDouble(f, code, [perMinute, inGrace ? 1 : 0])) : code;
    }

    /// <summary>Life Mastery: multiplier on nearby enemy life regeneration rate (e.g. -50% -> 0.5x).</summary>
    public static double ComputeNearbyEnemyRegenFactor(int regenPct)
    {
        double code = Math.Max(0d, 1d + regenPct / 100d);
        return MasteryEldritchFormulas().NearbyRegen is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [regenPct])) : code;
    }

    /// <summary>Eater of Worlds implicit: Extinguished enemies deal 25% less damage with hits and ailments.</summary>
    public static double ComputeExtinguishedDamageFactor(bool extinguished)
    {
        double code = extinguished ? 0.75d : 1d;
        return MasteryEldritchFormulas().Extinguish is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [extinguished ? 1 : 0])) : code;
    }

    /// <summary>Charges Mastery: "Nearby Enemies cannot gain Power, Frenzy or Endurance Charges".</summary>
    public static bool NearbyPlayerBlocksMonsterChargesLocked(GameArea area, SpawnedMonster monster, double now)
    {
        var players = MasteryEldritchPlayersIn(area);
        if (players.Length == 0) return false;
        var mPos = monster.Walk.Position(now);
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || !ReferenceEquals(p.Area, area)) continue;
            if (Dist(p.Walk.Position(now), mPos) > MasteryNearbyRadius) continue;
            if (PlayerStatValues(p).GetValueOrDefault(Stat.GuardianNearbyEnemiesCannotGainCharges) != 0)
                return true;
        }
        return false;
    }

    /// <summary>Life Mastery: "Nearby Enemies have 50% reduced Life Regeneration Rate" (most negative nearby player wins).</summary>
    public static double NearbyPlayerEnemyRegenFactorLocked(GameArea area, SpawnedMonster monster, double now)
    {
        var players = MasteryEldritchPlayersIn(area);
        if (players.Length == 0) return 1d;
        int pct = 0;
        var mPos = monster.Walk.Position(now);
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || !ReferenceEquals(p.Area, area)) continue;
            if (Dist(p.Walk.Position(now), mPos) > MasteryNearbyRadius) continue;
            int v = PlayerStatValues(p).GetValueOrDefault(Stat.LifeMasteryNearbyEnemyLifeRegenerationRatePlusPct);
            if (v < pct) pct = v;
        }
        return pct == 0 ? 1d : ComputeNearbyEnemyRegenFactor(pct);
    }

    /// <summary>Flask Mastery: "Enemies you Kill that are affected by Elemental Ailments grant X% increased Flask Charges".</summary>
    public static int AilmentKillFlaskGain(Player player, SpawnedMonster monster)
    {
        double now = ProjectileWorldTime(player);
        bool hasEleAilment = monster.ShockedAtDeath == true
            || monster.FrozenAtDeath == true
            || monster.Ailments.Shattered
            || monster.Ailments.ShockedAtDeath(now)
            || monster.Ailments.FrozenAtDeath(now)
            || monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0
            || monster.Ignites.BurningAt(now);
        if (!hasEleAilment) return 0;
        return PlayerStatValues(player).GetValueOrDefault(Stat.FlaskChargesPlusPctFromEnemiesWithStatusAilments);
    }

    /// <summary>Link Mastery: "Enemies in your Link Beams cannot apply Elemental Ailments".</summary>
    public static bool LinkBeamBlocksElementalAilment(IReadOnlyDictionary<uint, int> playerStats, bool enemyInLinkBeam) =>
        enemyInLinkBeam && playerStats.GetValueOrDefault(Stat.LinkSkillsEnemiesInBeamAoeCannotInflictElementalAilments) != 0;

    /// <summary>Link Mastery: "Link Skills Link to X additional random targets".</summary>
    public static int AdditionalLinkTargets(IReadOnlyDictionary<uint, int> playerStats) =>
        Math.Max(0, playerStats.GetValueOrDefault(Stat.LinkToXAdditionalRandomAllies));

    public static void SetLinkBeamActive(Player player, bool active) => MasteryEldritchStateOf(player).LinkBeamActive = active;
    public static bool HasActiveLinkBeam(Player player) => MasteryEldritchPlayers.TryGetValue(player, out var st) && st.LinkBeamActive;

    /// <summary>Recovery Mastery: "Every 3 seconds, Consume a nearby Corpse to Recover X% of Life".</summary>
    public static int StepCorpseRecoveryMasteryLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool corpseNearby)
    {
        int pct = stats.GetValueOrDefault(Stat.ConsumeNearbyCorpseEvery3SecondsToRecoverPctMaximumLife);
        if (pct <= 0 || !corpseNearby || player.PlayerLife == 0) return 0;
        var st = MasteryEldritchStateOf(player);
        if (now < st.NextCorpseRecoveryAt) return 0;
        st.NextCorpseRecoveryAt = now + CorpseMasteryIntervalSeconds;
        int amount = ComputeCorpseMasteryLifeRecovery(player.PlayerMaxLife, pct);
        if (amount > 0) RecoverByRuleLocked(player, "life", false, amount, 0);
        return amount;
    }

    /// <summary>Staff Mastery: "X% chance to gain Unholy Might on Block for Y seconds" (default 3s when ms == 0).</summary>
    public static bool TryGainUnholyMightOnBlockLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, Random? rng = null)
    {
        int chance = stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnBlockPct);
        int ms = stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnBlockMs);
        // PassiveSkillMasteryEffects Staff5 carries Stat1 = chance_to_gain_unholy_might_on_block_ms = 100 (or ms duration).
        if (chance <= 0 && ms <= 0) return false;
        int effectiveChance = chance > 0 ? chance : 100;
        if (!RandomRolls.Chance(effectiveChance, 100, rng ?? AreaRng(player))) return false;
        double seconds = ms >= 1000 ? ms / 1000d : 3.0;
        var st = MasteryEldritchStateOf(player);
        st.UnholyMightFromBlockUntil = Math.Max(st.UnholyMightFromBlockUntil, now + seconds);
        return true;
    }

    public static bool HasUnholyMightFromBlock(Player player, double now) =>
        MasteryEldritchPlayers.TryGetValue(player, out var st) && st.UnholyMightFromBlockUntil > now;

    /// <summary>Eater of Worlds implicit: "X% chance to Extinguish Enemies on Hit" (4s: 25% less damage, cannot ignite).</summary>
    public static bool TryExtinguishOnHitLocked(Player player, SpawnedMonster target, IReadOnlyDictionary<uint, int> stats, double now, Random? rng = null)
    {
        int chance = stats.GetValueOrDefault(Stat.ExtinguishOnHitPctChance);
        if (chance <= 0 || target.Dead || target.Life == 0) return false;
        if (!RandomRolls.Chance(chance, 100, rng ?? AreaRng(player))) return false;
        var ms = MasteryEldritchMonsters.GetOrCreateValue(target);
        ms.ExtinguishedUntil = Math.Max(ms.ExtinguishedUntil, now + ExtinguishDurationSeconds);
        return true;
    }

    public static bool IsMonsterExtinguished(SpawnedMonster monster, double now) =>
        MasteryEldritchMonsters.TryGetValue(monster, out var ms) && ms.ExtinguishedUntil > now;

    public static double MonsterExtinguishedDamageFactor(SpawnedMonster monster, double now) =>
        ComputeExtinguishedDamageFactor(IsMonsterExtinguished(monster, now));

    /// <summary>Eldritch glove implicit: "Gain 1 Rage on Hit with Attacks" with per-item cooldown in ms.</summary>
    public static int TryGloveImplicitRageOnAttackHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int cdMs = stats.GetValueOrDefault(Stat.GloveImplicitGainRageOnAttackHitCooldownMs);
        if (cdMs <= 0) return 0;
        var st = MasteryEldritchStateOf(player);
        if (now < st.NextGloveRageAt) return 0;
        st.NextGloveRageAt = now + cdMs / 1000d;
        return 1;
    }

    /// <summary>Essence of Sorrow Quiver pierce bonuses (+1 / +2 additional targets pierced).</summary>
    public static int QuiverBonusPierceTargets(IReadOnlyDictionary<uint, int> stats)
    {
        int bonus = 0;
        if (stats.GetValueOrDefault(Stat.QuiverProjectilesPierce1AdditionalTarget) != 0) bonus += 1;
        if (stats.GetValueOrDefault(Stat.QuiverProjectilesPierce2AdditionalTargets) != 0) bonus += 2;
        return bonus;
    }

    /// <summary>Essence mod: chance to deal double damage per distinct ailment type currently on the enemy.</summary>
    public static int AilmentTypesDoubleDamageChanceOnTarget(IReadOnlyDictionary<uint, int> stats, SpawnedMonster target, double now)
    {
        int perAilment = stats.GetValueOrDefault(Stat.AilmentTypesApplyEnemyChanceToDealDoubleDamagePctAgainstSelf);
        if (perAilment <= 0) return 0;
        int types = 0;
        if (target.Ignites.BurningAt(now)) types++;
        if (target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0) types++;
        if (target.Ailments.FrozenAtDeath(now)) types++;
        if (target.Ailments.ShockedAtDeath(now)) types++;
        if (target.Bleeds.BurningAt(now)) types++;
        if (target.Poisons.Strongest(now) is not null) types++;
        return ComputeAilmentTypesDoubleDamageChance(perAilment, types);
    }

    /// <summary>Kalandra reflected negative mods: flat attack damage added to enemy attacks against the player.</summary>
    public static DamagePacket SelfAddedAttackDamageTaken(IReadOnlyDictionary<uint, int> stats)
    {
        var packet = DamagePacket.Empty;
        void Add(DamageType type, uint minStat, uint maxStat)
        {
            int min = Math.Max(0, stats.GetValueOrDefault(minStat));
            int max = Math.Max(min, stats.GetValueOrDefault(maxStat));
            if (max > 0) packet = packet.Add(type, new DamageRange(min, max));
        }
        Add(DamageType.Physical, Stat.FromSelfMinimumAddedAttackPhysicalDamageTaken, Stat.FromSelfMaximumAddedAttackPhysicalDamageTaken);
        Add(DamageType.Fire, Stat.FromSelfMinimumAddedAttackFireDamageTaken, Stat.FromSelfMaximumAddedAttackFireDamageTaken);
        Add(DamageType.Cold, Stat.FromSelfMinimumAddedAttackColdDamageTaken, Stat.FromSelfMaximumAddedAttackColdDamageTaken);
        Add(DamageType.Lightning, Stat.FromSelfMinimumAddedAttackLightningDamageTaken, Stat.FromSelfMaximumAddedAttackLightningDamageTaken);
        return packet;
    }

    /// <summary>Kalandra reflected negative mods: enemy life leeched from elemental damage dealt to player.</summary>
    public static double EnemyElementalLeechFromPlayerHit(double fire, double cold, double lightning, IReadOnlyDictionary<uint, int> stats) =>
        ComputeEnemyElementalLeechAmount(
            fire, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromFireDamagePermyriad),
            cold, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromColdDamagePermyriad),
            lightning, stats.GetValueOrDefault(Stat.EnemyLifeLeechFromLightningDamagePermyriad));

    /// <summary>Kalandra reflected negative mod: mana degeneration per second when not in grace period.</summary>
    public static double PlayerManaDegenPerSecond(IReadOnlyDictionary<uint, int> stats, bool inGrace) =>
        ComputeManaDegenPerSecond(stats.GetValueOrDefault(Stat.ManaDegenerationPerMinuteNotInGrace), inGrace);
}

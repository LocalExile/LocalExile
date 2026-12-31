using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Kind = MonsterElementalAilments.Kind;
using IgniteSpread = (uint From, MonsterIgnites.SpreadingIgnite Ignite, int Conversion);

// The player's chill, freeze and shock on monsters (MonsterElementalAilments, Agents/docs/protocol/20-damage.md §3):
// inflicted by every outgoing hit, shock as increased damage taken, chill and freeze in the monster AI, and their buffs.
public static partial class Game
{
    static readonly List<(AlternateAilment A, RuleAilments.Instance Instance)> NoAlternateAilments = [];

    sealed class RetaliatoryChillAction(Player player, Func<uint, int> playerGet, double magnitude, double seconds, double now)
    {
        public void Apply(PlayerElementalAilments ailments) => ailments.Inflict(PlayerElementalAilments.Kind.Chill,
            magnitude, seconds, now, playerGet, player.IncomingHitRandom);
    }

    // One hit's ailment stat lookups, reusable across the victims of an area sweep. The area-hit context owns one;
    // nested or single-hit callers allocate their own. BaseValue reads the once-per-sweep combined player+skill panel
    // dictionary, so the hot per-victim delegate calls do not redo two dictionary lookups and PanelStats.Of each time.
    sealed class AilmentHitCalculator
    {
        readonly IReadOnlyDictionary<uint, int> playerStats;
        readonly Dictionary<uint, int>? playerDict;
        readonly IReadOnlyDictionary<uint, int>? skill;
        readonly Dictionary<uint, int>? skillDict;
        readonly Func<uint, int>? skillPanelLookup;
        readonly Dictionary<uint, int>? combined;
        public readonly List<MonsterElementalAilments.Effect> Inflicted = [];
        public bool InUse;
        public Player Owner = null!;
        public SpawnedMonster Monster = null!;
        public uint TargetId;
        public double Now;
        public bool Spell, SecondaryHit, Owned, Critical, TinctureWeapon, WeaponAllDamageChills, Prismatic,
            TargetLowLifeBeforeHit, AllColdSkillDamageCanSap, PreCursed, PlayerAilmentOwned;
        public int ProjectileFreezeChance, FrozenShock, ExtraShockChance, GalvanicChance, GalvanicDuration,
            WeaponWitherChance, CinderflameExposure;
        public long CriticalEffect, ShockVsCursed, LightningVsChilled, ColdVsShocked, ExtraSapChance, WitherAgainstCursed;

        public AilmentHitCalculator(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
            Func<uint, int>? skillPanelLookup, Dictionary<uint, int>? combined)
        {
            this.playerStats = playerStats;
            playerDict = playerStats as Dictionary<uint, int>;
            this.skill = skill;
            skillDict = skill as Dictionary<uint, int>;
            this.skillPanelLookup = skillPanelLookup;
            this.combined = combined;
        }

        public readonly struct Lease(AilmentHitCalculator calculator, bool release) : IDisposable
        {
            public readonly AilmentHitCalculator Calculator = calculator;
            public void Dispose() { if (release) Calculator.InUse = false; }
        }

        public static Lease Rent(HitAilmentContext? context, IReadOnlyDictionary<uint, int> playerStats,
            IReadOnlyDictionary<uint, int>? skill, Func<uint, int>? skillLookup)
        {
            if (context?.Calculator is { } shared)
            {
                if (!shared.InUse)
                {
                    shared.InUse = true;
                    return new(shared, true);
                }
                return new(new AilmentHitCalculator(playerStats, skill, skillLookup, null), false);
            }
            return new(new AilmentHitCalculator(playerStats, skill, skillLookup, null), false);
        }

        int PlayerStat(uint key) => playerDict is not null
            ? (playerDict.TryGetValue(key, out int value) ? value : 0) : playerStats.GetValueOrDefault(key);
        int SkillStat(uint name) => skill is null ? 0
            : skillDict is not null ? (skillDict.TryGetValue(name, out int value) ? value : 0)
            : skill.GetValueOrDefault(name);

        Func<uint, int>? playerGet, skillGet, attackerGet, witherGet, contactGet, exposureGet;
        public Func<uint, int> PlayerGet => playerGet ??= PlayerStat;
        public Func<uint, int> SkillGet => skillGet ??= SkillStat;
        public Func<uint, int> AttackerGet => attackerGet ??= Attacker;
        public Func<uint, int> WitherGet => witherGet ??= WitherStat;
        public Func<uint, int> ContactGet => contactGet ??= ContactStat;
        public Func<uint, int> ExposureGet => exposureGet ??= ExposureStat;

        int BaseValue(uint name) => combined is not null
            ? (combined.TryGetValue(name, out int value) ? value : 0)
            : PlayerStat(name) + PanelStats.Of(name, skillPanelLookup ?? SkillGet);

        int Attacker(uint name)
        {
            if (Prismatic && name switch
            {
                Stat.VirtualAlwaysInflictSapped => PlayerStat(Stat.PrismaticSkillsAlwaysInflictSapped) != 0
                    || SkillStat(Stat.PrismaticSkillsAlwaysInflictSapped) != 0,
                Stat.VirtualAlwaysInflictScorch => PlayerStat(Stat.PrismaticSkillsAlwaysScorch) != 0
                    || SkillStat(Stat.PrismaticSkillsAlwaysScorch) != 0,
                Stat.VirtualAlwaysInflictFrostburn => PlayerStat(Stat.PrismaticSkillsAlwaysInflictFrostburn) != 0
                    || SkillStat(Stat.PrismaticSkillsAlwaysInflictFrostburn) != 0,
                _ => false,
            }) return 1;
            int value = BaseValue(name);
            if (name == Stat.ChillMinimumSlowPct)
            {
                value = Math.Max(value, PlayerStat(Stat.ChillMinimumSlowPctFromMastery) + SkillStat(Stat.ChillMinimumSlowPctFromMastery));
                value = Math.Max(value, PlayerStat(Stat.ChillMinimumSlowPctFromSkill) + SkillStat(Stat.ChillMinimumSlowPctFromSkill));
            }
            if (name == Stat.AlwaysShock && TargetLowLifeBeforeHit
                && (PlayerStat(Stat.AlwaysShockLowLifeEnemies) != 0 || SkillStat(Stat.AlwaysShockLowLifeEnemies) != 0))
                return 1;
            if (name is Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal
                or Stat.LocalHitsWithThisWeaponFreezeAsThoughDamagePlusPctFinal) return Spell || SecondaryHit ? 0 : SkillStat(name);
            long effect = name switch
            {
                Stat.VirtualShockEffectPlusPct => CriticalEffect + ShockVsCursed + LightningVsChilled,
                Stat.VirtualSapEffectPlusPct => CriticalEffect + LightningVsChilled,
                Stat.VirtualChillEffectPlusPct or Stat.VirtualFrostburnEffectPlusPct => CriticalEffect + ColdVsShocked,
                Stat.VirtualScorchEffectPlusPct => CriticalEffect,
                _ => 0,
            };
            if (effect != 0) value = ActorScale.Saturate(value + effect);
            long cursedAilmentChance = PreCursed
                ? (long)PlayerStat(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies)
                    + SkillStat(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies)
                : 0;
            if (name == Stat.ChanceToShockPct)
                value = ActorScale.Saturate((long)value + FrozenShock + ExtraShockChance + GalvanicChance + cursedAilmentChance);
            if (name == Stat.VirtualShockDurationPlusPct)
                value = ActorScale.Saturate((long)value + GalvanicDuration);
            if (PreCursed && name == Stat.VirtualFreezeDurationPlusPct)
                value = ActorScale.Saturate((long)value + PlayerStat(Stat.FreezeDurationAgainstCursedEnemiesPlusPct)
                    + SkillStat(Stat.FreezeDurationAgainstCursedEnemiesPlusPct));
            if (AllColdSkillDamageCanSap && name == Stat.AllDamageCanSap) return 1;
            if (ExtraSapChance != 0 && name == Stat.ChanceToInflictSappedPct)
                value = ActorScale.Saturate((long)value + ExtraSapChance);
            if (PlayerAilmentOwned && name is Stat.VirtualChillDurationPlusPct or Stat.VirtualFreezeDurationPlusPct
                or Stat.VirtualShockDurationPlusPct or Stat.VirtualScorchDurationPlusPct
                or Stat.VirtualFrostburnDurationPlusPct or Stat.VirtualSapDurationPlusPct)
            {
                int unapplied = PlayerStat(Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently)
                    + SkillStat(Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently);
                if (unapplied != 0)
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
                    if (!Owner.RecentEvents.Happened(eventKey, Now))
                        value = ActorScale.Saturate((long)value + unapplied);
                }
            }
            if (name == Stat.ChanceToFreezePct)
                value = ActorScale.Saturate((long)value + ProjectileFreezeChance + cursedAilmentChance);
            if (WeaponAllDamageChills && name == Stat.AllDamageCanChill)
                value |= 1;
            if ((name == Stat.ChaosDamageCanChill || name == Stat.ChaosDamageCanShock)
                && (PlayerStat(Stat.ChaosDamageCanIgniteChillAndShock) != 0 || SkillStat(Stat.ChaosDamageCanIgniteChillAndShock) != 0))
                value |= 1;
            if (!Spell && !SecondaryHit && name is Stat.ChanceToShockPct or Stat.ChanceToFreezePct
                && SkillStat(Stat.LocalHitsAlwaysInflictElementalAilments) != 0)
                value = Math.Max(100, value);
            if (!TinctureWeapon) return value;
            return name switch
            {
                Stat.ChanceToFreezePct => value + PlayerStat(Stat.ChanceToFreezePctWithTincturedWeapons),
                Stat.ChanceToShockPct => value + PlayerStat(Stat.ChanceToShockPctWithTincturedWeapons),
                Stat.VirtualChillEffectPlusPct => value + PlayerStat(Stat.ChillEffectPlusPctWithTincturedWeapons),
                Stat.VirtualShockEffectPlusPct => value + PlayerStat(Stat.ShockEffectPlusPctWithTincturedWeapons),
                Stat.VirtualChillDurationPlusPct or Stat.VirtualFreezeDurationPlusPct or Stat.VirtualShockDurationPlusPct =>
                    value + PlayerStat(Stat.ElementalAilmentDurationPlusPctWithTincturedWeapons),
                Stat.AllDamageCanFreeze => value | PlayerStat(Stat.AllDamageWithTincturedWeaponsCanFreeze),
                Stat.AllDamageCanShock => value | PlayerStat(Stat.AllDamageWithTincturedWeaponsCanShock),
                _ => value,
            };
        }

        int WitherStat(uint name) => ActorScale.Saturate((long)PlayerStat(name) + SkillStat(name)
            + (PreCursed && name == Stat.WitheredOnHitFor2SecondsPctChance ? WitherAgainstCursed : 0)
            + (!Spell && !SecondaryHit && name == Stat.WitheredOnHitFor2SecondsPctChance ? WeaponWitherChance : 0));

        int ContactStat(uint name)
        {
            int value = PlayerStat(name) + SkillStat(name);
            if (!Spell && !SecondaryHit && name == Stat.MaimOnHitPct)
            {
                const uint againstBlind = Stat.AttackChanceToMaimOnHitPctVsBlindedEnemies;
                long bonus = (long)PlayerStat(againstBlind) + SkillStat(againstBlind);
                if (bonus != 0 && MonsterBlindValue(Owner, TargetId, Monster, Now).Less > 0)
                    value = ActorScale.Saturate(value + bonus);
            }
            return name == Stat.CoverInAshOnHitPct && Owned && !Monster.Invulnerable
                ? ActorScale.Saturate((long)value + BurningAshChance(Owner, playerStats, Now)) : value;
        }

        int ExposureStat(uint name) => name == Stat.FireExposureOnHitMagnitude
            ? Math.Min(PlayerStat(name) + SkillStat(name), CinderflameExposure)
            : PlayerStat(name) + SkillStat(name);
    }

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

    static void ApplyRetaliationAilmentDuration(Dictionary<uint, int> stats)
    {
        uint duration = Stat.BaseAllAilmentDurationPlusPct;
        if (stats.GetValueOrDefault(Stat.RetaliationSkillsAllAilmentDurationPlusPct) is int increased and not 0)
            stats[duration] = ActorScale.Add(duration, stats.GetValueOrDefault(duration), increased);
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

    static double MonsterDamageTaken(SpawnedMonster m, bool spell, double now, bool elemental, bool hit,
        bool chaos, double increasedPct, bool overTime = false, int? maimTaken = null, int? mineAuraTaken = null,
        MonsterDefenseDerived? derived = null, MonsterModEffects? effects = null, bool secondary = false)
    {
        var e = effects ?? m.Effects;
        var d = derived ?? Derived(e);
        m.Ailments.DamageTakenParts(now, out double shockMagnitude, out double chillDamageTaken, out int frozenDamageTaken, out _);
        if (!overTime && !chaos && !m.HasSourceValues && !m.HasCurses && m.Ignites.Idle && m.Withered.Count == 0
            && m.SpiderWebs.Webs.Count == 0 && m.MaledictedUntil <= now && !MonsterOnLowLife(m)
            && mineAuraTaken is null
            && !AnyVoidSpheres && !AnyGlacialCageChills && !AnyMistyReflections && !AnyEnemyMineAuraRecipient
            && !AnyFrozenByPlayers && !AnyDarkSeerMalediction && !AnyEnemyFortification
            && Volatile.Read(ref _globalActiveBrandCount) == 0)
        {
            double plain = increasedPct + shockMagnitude + chillDamageTaken + frozenDamageTaken + m.TakenFromPlayer.All
                + (elemental ? m.TakenFromPlayer.Elemental + d.ElementalDamageTakenPlusPct : 0)
                + (hit && !secondary ? HitDebuffTaken(m, spell, now) : 0);
            double plainResult = e.DamageTaken(spell, plain) * d.Toughness
                * (hit ? EnemyFortificationHitFactor(m, now) : 1);
            return plainResult;
        }
        double increased = increasedPct + shockMagnitude + chillDamageTaken
            + frozenDamageTaken + VoidSphereDamageTaken(m, now)
            + m.TakenFromPlayer.All + (elemental ? m.TakenFromPlayer.Elemental + d.ElementalDamageTakenPlusPct
                + ShockedOrFrozenElementalTakenPct(m, now) : 0)
            + (overTime ? d.DegenEffectPlusPct : 0) + (hit && !secondary ? HitDebuffTaken(m, spell, now) : 0)
            + GlacialCageTakenPct(m, now) + MistyReflectionDamageTaken(m, now) + (mineAuraTaken ?? StormblastDamageTaken(m, now))
            + (overTime ? maimTaken ?? (MaimDotTaken.TryGetValue(m, out var maim) ? maim.Strongest(now) : 0) : 0)
            + m.SpiderWebs.Taken(now)
            + (chaos ? WitheredTaken(m, now) + Math.Max(VaalBlightChaosTaken(m, now), HinderChaosDamageTakenPct(m, now)) : 0)
            + m.Ignites.DamageTaken(now)
            + PerAilmentTypeTakenPct(m, now)
            + (m.HasCurses ? m.Curses.DamageTaken(now)
                + m.Curses.DelayedStat(Stat.EnemiesPacifiedByYouTakePlusPctDamage, now) : 0)
            + MaledictionPct(m, now)
            + BrandMonsterTakenPctLocked(m)
            + SurveillanceTakenPct(m) + BannerDamageTaken(m) + FreezeDamageTakenPct(m, now) + SabotageMineTakenPct(m)
            + (MonsterOnLowLife(m) ? HitCurseStat(m, Stat.DamageTakenPlusPctOnLowLife, now) : 0);
        double dtResult = e.DamageTaken(spell, increased) * d.Toughness * (hit ? EnemyFortificationHitFactor(m, now) : 1);
        return dtResult;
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

    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> MinionMalediction = new();

    static void ApplyMinionMalediction(SpawnedMonster monster, double now)
    {
        bool started = monster.MaledictedUntil <= now;
        monster.MaledictedUntil = Math.Max(monster.MaledictedUntil, now + 2.0); // ReminderText[123]
        var intervals = MinionMalediction.GetOrCreateValue(monster);
        if (started) intervals.ForgetEnded(now - 10);
        intervals.Add(now, monster.MaledictedUntil, 10);
        if (started) monster.PresentationChanged?.Invoke();
    }

    static int MaledictionPct(SpawnedMonster monster, double now) =>
        now < monster.MaledictedUntil && (!MinionMalediction.TryGetValue(monster, out var intervals) || intervals.Strongest(now) > 0)
        || (monster.HasCurses && monster.Curses.Malediction(now))
        || monster.Ignites.HasMalediction(now)
        || HasBlindMalediction(monster, now)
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
        if (!double.IsFinite(now) || !AnyFrozenByPlayers || !FrozenByPlayers.TryGetValue(monster, out var history)) return 0;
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
        if (!m.HasSourceValue(PerAilmentTypeTaken, now)) return 0;
        double total = 0;
        foreach (var (source, value) in m.SourceValues(PerAilmentTypeTaken, now)) total += value * AilmentTypesInflicted(m, source, now);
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
        type == AilmentType.Bleed ? monster.Bleeds.InflictedBy(source, now)
            : type == AilmentType.Poison ? monster.Poisons.InflictedBy(source, now)
            : type == AilmentType.Ignite ? monster.Ignites.InflictedBy(source, now)
            : type >= AilmentType.Scorch ? monster.RuleAilments.ActiveFrom(AlternateAilmentKey(type), source, now)
            : AilmentMarked(monster, source, type, own: false, now) && AilmentOn(monster, type, now);

    static int AlternateAilmentKey(AilmentType type) => (int)AlternateKind.Scorch + (int)type - (int)AilmentType.Scorch;

    /// <summary>Records that this player (their hit, or their own totem's, trap's or mine's) inflicted an ailment of
    /// <paramref name="type"/> on a monster lasting until <paramref name="until"/>. A minion's ailments are not its
    /// owner's own: one that still records the owner's mark passes ownAilment false. Under the Monsters lock.</summary>
    const string PoisonedChaosResistance = "poisoned_chaos_resistance";
    const string PoisonedPhysicalToChaos = "poisoned_physical_to_chaos";
    const string IgnitedOrChilledResistance = "ignited_or_chilled_elemental_resistance";
    const string ShockedOrFrozenElementalTaken = "shocked_or_frozen_elemental_damage_taken";
    // The player's own ignite, chill, freeze or shock, by AilmentType, while they keep a value for it: InflictedKeys
    // also hold an ally's ailment for them, which their "Enemies Ignited/Chilled/Shocked/Frozen by you" lines ignore.
    static readonly string[] OwnInflictedKeys = ["own_ignite", "own_chill", "own_freeze", "own_shock"];
    // The same marks for an ignite, chill, freeze or shock another monster's proliferated to it, kept apart: the copy
    // keeps its source's clock, so a curse retiming this monster's own ailments (RetimeAilmentMarksLocked) leaves them.
    static readonly string[] SpreadInflictedKeys = ["spread_ignite", "spread_chill", "spread_freeze", "spread_shock"];
    static readonly string[] SpreadOwnInflictedKeys =
        ["spread_own_ignite", "spread_own_chill", "spread_own_freeze", "spread_own_shock"];

    static bool HeldShockMark(SpawnedMonster m, uint source, double until, double at) =>
        m.Ailments.ShockHeldAt(source, until, at, spread: false);

    /// <summary>Whether <paramref name="source"/>'s ailment of <paramref name="type"/>, only their own one when
    /// <paramref name="own"/>, still marks the monster, directly or through a proliferated copy.</summary>
    static bool AilmentMarked(SpawnedMonster m, uint source, AilmentType type, bool own, double now)
    {
        if (m.SourceMarked(source, (own ? OwnInflictedKeys : InflictedKeys)[(int)type], now,
            type == AilmentType.Shock ? HeldShockMark : null)) return true;
        if (type is AilmentType.Chill or AilmentType.Shock or AilmentType.Freeze && !own
            && SpreadMarks(type).Inflicted.TryGetValue(m, out var marks)
            && marks.ActiveFrom(source, now, type == AilmentType.Shock ? m.Ailments : null)) return true;
        return type <= AilmentType.Shock
            && m.SourceMarked(source, (own ? SpreadOwnInflictedKeys : SpreadInflictedKeys)[(int)type], now);
    }

    public static void InflictedLocked(Player player, SpawnedMonster m, AilmentType type, double until) =>
        InflictedLocked(player, m, type, until, countAsInflicted: true, playerStats: null);

    static int PoisonedPhysicalToChaosPct(SpawnedMonster target, double now)
    {
        if (!target.HasSourceValues || target.Poisons.Stacks(now) == 0) return 0;
        int conversion = 0;
        foreach (var (source, value) in target.SourceValues(PoisonedPhysicalToChaos))
            if (target.Poisons.InflictedBy(source, now))
                conversion = Math.Max(conversion, value);
        return Math.Min(100, conversion);
    }

    // ownAilment false: an ally's ailment that records the player's mark (a minion's, a golem's, a companion's, a
    // mirage's). It is not their own, so their "Enemies Ignited/Chilled/Shocked/Frozen by you" notables don't read it.
    internal static void InflictedLocked(Player player, SpawnedMonster m, AilmentType type, double until, bool countAsInflicted,
        IReadOnlyDictionary<uint, int>? playerStats = null, bool wasNotChilledBefore = false, bool ownAilment = true,
        bool? inflictRulesListens = null, int? ignitedOrChilledValue = null, int? shockedOrFrozenValue = null,
        double? appliedAt = null)
    {
        if (m.NonTargetable) return;
        double from = type == AilmentType.Ignite ? appliedAt ?? m.Ignites.LastApplied
            : type is AilmentType.Chill or AilmentType.Freeze or AilmentType.Shock or AilmentType.Poison
                ? appliedAt ?? ProjectileWorldTime(player) : double.NegativeInfinity;
        m.MarkSource(player.Id, InflictedKeys[(int)type], from, until);
        if (countAsInflicted && ownAilment) GainHeraldHivePressureLocked(player);
        if (type == AilmentType.Poison)
        {
            m.SetSourceValue(player.Id, PoisonedChaosResistance,
                playerStats?.GetValueOrDefault(Stat.EnemiesPoisonedByYouChaosResistancePlusPct)
                    ?? PlayerStat(player, Stat.EnemiesPoisonedByYouChaosResistancePlusPct), from);
            m.SetSourceValue(player.Id, PoisonedPhysicalToChaos,
                playerStats?.GetValueOrDefault(Stat.EnemiesPoisonedByYouHavePhysicalDamagePctConvertedToChaos)
                    ?? PlayerStat(player, Stat.EnemiesPoisonedByYouHavePhysicalDamagePctConvertedToChaos));
        }
        if (ownAilment && type is AilmentType.Ignite or AilmentType.Chill)
        {
            int value = ignitedOrChilledValue ?? playerStats?.GetValueOrDefault(Stat.IgnitesAndChillApplyElementalResistancePlus)
                ?? PlayerStat(player, Stat.IgnitesAndChillApplyElementalResistancePlus);
            if (value != 0 || m.HasSourceValues)
                OwnAilmentValueLocked(m, player.Id, type, from, until, IgnitedOrChilledResistance, value);
        }
        if (ownAilment && type is AilmentType.Shock or AilmentType.Freeze)
        {
            int value = shockedOrFrozenValue ?? playerStats?.GetValueOrDefault(Stat.ShockAndFreezeApplyElementalDamageTakenPlusPct)
                ?? PlayerStat(player, Stat.ShockAndFreezeApplyElementalDamageTakenPlusPct);
            if (value != 0 || m.HasSourceValues)
                OwnAilmentValueLocked(m, player.Id, type, from, until, ShockedOrFrozenElementalTaken, value);
        }
        if (!countAsInflicted || !m.Hostile) return;
        bool rules = inflictRulesListens ?? (EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Inflict));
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

    sealed class PreHitChillState
    {
        public double At = double.NaN;
        public bool NotChilledBefore;
    }
    static readonly RuleTable<SpawnedMonster, PreHitChillState> PreHitChillStates = new();

    static void RecordPreHitChillLocked(SpawnedMonster m, double now, bool notChilledBefore)
    {
        var state = PreHitChillStates.GetOrCreateValue(m);
        state.At = now;
        state.NotChilledBefore = notChilledBefore;
    }

    internal static bool PreHitNotChilledLocked(SpawnedMonster m, double now) =>
        PreHitChillStates.TryGetValue(m, out var state) && state.At == now
            ? state.NotChilledBefore
            : m.Ailments.Magnitude(Kind.Chill, now) <= 0;

    static int PoisonedChaosResistancePct(SpawnedMonster target, double now)
    {
        if (!target.HasSourceValue(PoisonedChaosResistance, now) || target.Poisons.Stacks(now) == 0) return 0;
        int weakestResistance = 0;
        foreach (var (source, value) in target.SourceValues(PoisonedChaosResistance, now))
            if (target.Poisons.InflictedBy(source, now))
                weakestResistance = Math.Min(weakestResistance, value);
        return weakestResistance;
    }

    /// <summary>Keeps <paramref name="source"/>'s value of an "Enemies ... by you" line, read when their own ailment
    /// reached the monster, and marks that ailment as their own while they have a value.</summary>
    static void OwnAilmentValueLocked(SpawnedMonster m, uint source, AilmentType type, double from, double until, string key,
        int value)
    {
        m.SetSourceValue(source, key, value, from);
        if (value != 0) m.MarkSource(source, OwnInflictedKeys[(int)type], from, until);
    }

    /// <summary>Snowforged: "Enemies Ignited or Chilled by you have -5% to Elemental Resistances", the strongest value
    /// among the players whose own ignite or chill is still on the monster.</summary>
    static int IgnitedOrChilledResistancePct(SpawnedMonster target, double now)
    {
        bool direct = target.HasSourceValue(IgnitedOrChilledResistance, now);
        if (!direct && !target.HasSourceValues && !target.HasPriorSourceValues && !target.HasCopiedValues) return 0;
        string cold = SpreadOwnInflictedKeys[(int)AilmentType.Chill];
        string fire = SpreadOwnInflictedKeys[(int)AilmentType.Ignite];
        int copiedChill = target.StrongestCopiedValue(cold, now);
        int copiedIgnite = target.StrongestCopiedValue(fire, now);
        if (!direct && copiedChill == 0 && copiedIgnite == 0) return 0;
        bool chilled = AilmentOn(target, AilmentType.Chill, now);
        bool ignited = AilmentOn(target, AilmentType.Ignite, now);
        int weakestResistance = -Math.Max(chilled ? copiedChill : 0, ignited ? copiedIgnite : 0);
        if (!direct) return weakestResistance;
        if (!ignited && !chilled) return 0;
        string chill = OwnInflictedKeys[(int)AilmentType.Chill], ignite = OwnInflictedKeys[(int)AilmentType.Ignite];
        foreach (var (source, value) in target.SourceValues(IgnitedOrChilledResistance, now))
        {
            // When a cleanse has removed the marks, the elapsed ignite still
            // records its owner. A Chill's value alone never qualifies an ignite.
            if (chilled && target.SourceMarked(source, chill, now)
                || ignited && target.Ignites.InflictedBy(source, now, own: true)
                    && (target.SourceMarked(source, ignite, now)
                        || !target.HasSourceMark(source, ignite) && !target.HasSourceMark(source, chill)))
                weakestResistance = Math.Min(weakestResistance, value);
        }
        return weakestResistance;
    }

    /// <summary>Storm Weaver: "Enemies Shocked or Frozen by you take 5% increased Elemental Damage", the strongest value
    /// among the players whose own shock or freeze is still on the monster.</summary>
    static int ShockedOrFrozenElementalTakenPct(SpawnedMonster target, double now)
    {
        if (!target.HasSourceValue(ShockedOrFrozenElementalTaken, now)) return 0;
        bool shocked = AilmentOn(target, AilmentType.Shock, now), frozen = AilmentOn(target, AilmentType.Freeze, now);
        if (!shocked && !frozen) return 0;
        return Math.Max(shocked ? Strongest(AilmentType.Shock) : 0, frozen ? Strongest(AilmentType.Freeze) : 0);

        int Strongest(AilmentType type)
        {
            int direct = target.StrongestMarkedValue(OwnInflictedKeys[(int)type], ShockedOrFrozenElementalTaken, now,
                type == AilmentType.Shock ? HeldShockMark : null);
            if (!SpreadMarks(type).Taken.TryGetValue(target, out var spread)) return direct;
            return Math.Max(direct, spread.Strongest(now, type == AilmentType.Shock ? target.Ailments : null));
        }
    }

    /// <summary><see cref="InflictedLocked(Player, SpawnedMonster, AilmentType, double)"/> for a chill, freeze or
    /// shock the player's hit or effect put on it (null: none).</summary>
    public static void InflictedLocked(Player player, SpawnedMonster m, MonsterElementalAilments.Effect? effect) =>
        InflictedLocked(player, m, effect, countAsInflicted: true, playerStats: null);

    internal static void InflictedLocked(Player player, SpawnedMonster m, MonsterElementalAilments.Effect? effect, bool countAsInflicted,
        IReadOnlyDictionary<uint, int>? playerStats = null, bool recoverOnNewChill = true,
        bool wasNotChilledBefore = false, bool ownAilment = true, bool? inflictRulesListens = null, bool? chillCagePossible = null,
        int? ignitedOrChilledValue = null, int? shockedOrFrozenValue = null)
    {
        if (effect is null) return;
        effect.Inflicter = player.Id;
        // Callers that create the effect through a forwarding overload set ownership before AddEffect pruning;
        // keep the wrapper's flag consistent for direct callers of this overload.
        effect.OwnAilment = ownAilment;
        bool startsChill = wasNotChilledBefore || (effect.Kind == Kind.Chill && effect.StartsChill);
        InflictedLocked(player, m, TypeOf(effect.Kind), effect.Until, countAsInflicted, playerStats, startsChill,
            ownAilment, inflictRulesListens, ignitedOrChilledValue, shockedOrFrozenValue, effect.From);
        if (effect.Kind == Kind.Chill)
        {
            player.RecentEvents.Record(StatConditions.ChilledEnemy, effect.From);
            if (chillCagePossible != false) RecordGlacialCageChill(player, m, effect.From, effect.Until, playerStats);
            if (countAsInflicted && recoverOnNewChill) RecoverLifeOnNewChillLocked(player, m, effect, playerStats);
        }
    }

    static void ApplyShockManaLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int percent = stats.GetValueOrDefault(Stat.RecoverPctMaximumManaWhenEnemyShocked);
        if (percent == 0 || player.PlayerLife == 0 || player.Pools.Mana == 0) return;
        if (percent > 0 && (stats.GetValueOrDefault(Stat.NoManaRecovery) != 0 || ManaRecoveryBlocked(player, now)))
            return;

        var leech = LeechOf(player);
        uint before = player.PlayerMana;
        player.PlayerMana = RecoveryPool.Advance(before, (uint)UnreservedMana(player),
            player.Pools.Mana * (double)percent / 100, ref leech.ManaInstantCarry);
        if (player.PlayerMana == before) return;
        leech.InstantManaChanged = true;
        if (player.PlayerMana > before) TrimLeechLocked(player);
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
    static volatile bool AnyGlacialCageChills;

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
        AnyGlacialCageChills = true;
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
        if (!AnyGlacialCageChills || !double.IsFinite(now) || !GlacialCageChills.TryGetValue(monster, out var sources)) return 0;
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

    // Copied resistance and its interval must survive a rules reload alongside the ailment.
    static void MarkCopiedResistance(SpawnedMonster target, AilmentType type, uint source, int value,
        double now, double until)
    {
        string key = SpreadOwnInflictedKeys[(int)type];
        target.SetCopiedValue(source, key, ActorScale.Saturate(-(long)value), now, until);
        target.MarkSource(source, key, now, until);
    }

    internal static void EndCopiedResistance(SpawnedMonster m, AilmentType type, double now)
    {
        if (type is AilmentType.Ignite or AilmentType.Chill)
            m.EndCopiedValues(SpreadOwnInflictedKeys[(int)type], now);
    }

    // The copy can change sources without changing magnitude. Keep the actual
    // Storm Weaver increases and Yoke marks over their own intervals.
    sealed class SpreadAilmentMarks
    {
        public readonly RuleTable<SpawnedMonster, TimedEnemyModifier> Taken = new(), Inflicted = new();

        public void End(SpawnedMonster m, double now, uint? source = null)
        {
            if (Taken.TryGetValue(m, out var taken)) Close(taken);
            if (Inflicted.TryGetValue(m, out var marks)) Close(marks);

            void Close(TimedEnemyModifier effects)
            {
                effects.EndSource(source, now);
                effects.ForgetEnded(now - 10);
            }
        }

        public void CollectChanges(SpawnedMonster m, double from, double until, ref List<double>? cuts)
        {
            if (Taken.TryGetValue(m, out var taken)) taken.CollectChanges(from, until, ref cuts);
            if (Inflicted.TryGetValue(m, out var marks)) marks.CollectChanges(from, until, ref cuts);
        }
    }

    internal static void ForgetAilmentSource(SpawnedMonster m, uint source, double now)
    {
        m.ForgetCopiedValue(source, SpreadOwnInflictedKeys[(int)AilmentType.Ignite], now);
        m.ForgetCopiedValue(source, SpreadOwnInflictedKeys[(int)AilmentType.Chill], now);
        SpreadChill.End(m, now, source);
        SpreadFreeze.End(m, now, source);
        SpreadShock.End(m, now, source);
        m.SetSourceValue(source, PerAilmentTypeTaken, 0, now);
        m.SetSourceValue(source, PoisonedChaosResistance, 0, now);
        m.SetSourceValue(source, IgnitedOrChilledResistance, 0, now);
        m.SetSourceValue(source, ShockedOrFrozenElementalTaken, 0, now);
    }

    static readonly SpreadAilmentMarks SpreadChill = new(),
        SpreadFreeze = new(), SpreadShock = new();
    static SpreadAilmentMarks SpreadMarks(AilmentType type) => type switch
    {
        AilmentType.Chill => SpreadChill,
        AilmentType.Freeze => SpreadFreeze,
        _ => SpreadShock,
    };

    // Attribute only applications that reached this recipient. A second hop carries
    // the selected copy, not every other effect present on its original holder.
    static void ProliferatedMarksLocked(SpawnedMonster from, SpawnedMonster to, SpreadChoice choice, double now)
    {
        var best = choice.Best!;
        var type = TypeOf(best.Kind);
        string key = InflictedKeys[(int)type], spread = SpreadInflictedKeys[(int)type];
        var intervals = SpreadMarks(type);
        foreach (var (source, mark) in from.SourceMarks(key))
        {
            double end = End(source, mark, personal: false);
            if (end <= now) continue;
            to.MarkSource(source, spread, now, end);
            // A player can acquire Yoke after the visit begins.
            intervals.Inflicted.GetOrCreateValue(to).Add(now, end, 1, source);
        }
        string valueKey = type == AilmentType.Chill ? IgnitedOrChilledResistance : ShockedOrFrozenElementalTaken;
        if (!from.HasSourceValues || !from.HasSourceValue(valueKey)) return;
        string own = OwnInflictedKeys[(int)type];
        foreach (var (source, value) in from.SourceValues(valueKey))
            foreach (var (marked, mark) in from.SourceMarks(own))
            {
                if (marked != source || mark <= now) continue;
                double end = End(source, mark, personal: true);
                if (end <= now) continue;
                if (type == AilmentType.Chill)
                {
                    if (value < 0) MarkCopiedResistance(to, type, source, value, now, end);
                    continue;
                }
                int applied = value;
                var pair = type == AilmentType.Shock ? AilmentType.Freeze : AilmentType.Shock;
                if (!AilmentMarked(to, source, type, own: true, now)
                    && !AilmentMarked(to, source, pair, own: true, now))
                    to.SetSourceValue(source, valueKey, value, now);
                else
                {
                    applied = 0;
                    foreach (var (owner, existing) in to.SourceValues(valueKey))
                        if (owner == source) { applied = existing; break; }
                }
                to.MarkSource(source, SpreadOwnInflictedKeys[(int)type], now, end);
                if (applied > 0) intervals.Taken.GetOrCreateValue(to).Add(now, end, applied, source);
            }

        double End(uint source, double mark, bool personal)
        {
            double until = Math.Min(best.Until, mark);
            if (until <= now || best.CreditedSource == source && (!personal || best.OwnAilment)) return until;
            // A mark recorded separately from its effect can be the only attribution
            // available. Never use it to override a known application or its radius.
            if (best.Inflicter is null && !from.SourceMarked(best.Source, key, now)
                && from.Ailments.AppliedUntil(best.Kind, source, now) <= now) return until;
            if (choice.Relay) return now;
            double distance = Dist(from.Walk.Position(now), to.Walk.Position(now));
            double reached = now;
            foreach (var effect in from.Ailments.Spreading(now))
                if (effect.Kind == best.Kind && effect.CreditedSource == source
                    && (!personal || effect.OwnAilment) && effect.Spread >= distance)
                    reached = Math.Max(reached, effect.Until);
            return Math.Min(until, reached);
        }
    }

    /// <summary>A proliferated copy is set again on every AI tick, and so are its marks: the last tick's go first, so a
    /// copy that ended, moved to another source or shortened with its source's clock takes its marks with it. A corpse
    /// keeps the marks it died with until they run out, for the kill rewards read after the death.</summary>
    static void EndSpreadMarks(SpawnedMonster m, AilmentType type, double now)
    {
        m.ClearSourceMarks(SpreadInflictedKeys[(int)type]);
        if (type is AilmentType.Ignite or AilmentType.Chill)
            m.EndSourceMarks(SpreadOwnInflictedKeys[(int)type], now);
        else m.ClearSourceMarks(SpreadOwnInflictedKeys[(int)type]);
    }

    static readonly AilmentType[] ElementalAilmentTypes = [AilmentType.Chill, AilmentType.Freeze, AilmentType.Shock];

    internal static void UpdateAilmentMarks(SpawnedMonster m, Kind kind, double now,
        MonsterElementalAilments.Effect? refreshed)
    {
        var type = TypeOf(kind);
        if (refreshed is null)
        {
            m.EndSourceMarks(InflictedKeys[(int)type], now);
            m.EndSourceMarks(OwnInflictedKeys[(int)type], now);
            SpreadMarks(type).End(m, now);
            EndSpreadMarks(m, type, now);
            EndCopiedResistance(m, type, now);
            return;
        }
        Extend(InflictedKeys[(int)type]);
        if (refreshed.OwnAilment) Extend(OwnInflictedKeys[(int)type]);

        void Extend(string key)
        {
            if (m.SourceMarked(refreshed.CreditedSource, key, now))
                m.MarkSource(refreshed.CreditedSource, key, now, refreshed.Until);
        }
    }

    /// <summary>When the rate the monster's ignites, or its chills, freezes and shocks, expire at changed (a curse,
    /// Curses; Contagion's chill) from <paramref name="oldIgniteRate"/> or <paramref name="oldAilmentRate"/> to the
    /// one they run at now, the marks of who inflicted them, the own ones too, move the same way, so they end with the
    /// ailment. A proliferated copy's marks (SpreadInflictedKeys) stay, as the copy keeps its source's clock.</summary>
    static void RetimeAilmentMarksLocked(SpawnedMonster m, double now, double oldIgniteRate, double oldAilmentRate)
    {
        RetimeMarksLocked(m, AilmentType.Ignite, now, oldIgniteRate, m.Ignites.ExpiryRate);
        foreach (var type in ElementalAilmentTypes)
            RetimeMarksLocked(m, type, now, oldAilmentRate, m.Ailments.ExpiryRate);
    }

    static void RetimeMarksLocked(SpawnedMonster m, AilmentType type, double now, double oldRate, double newRate)
    {
        if (oldRate == newRate) return;
        m.RetimeSourceMarks(InflictedKeys[(int)type], now, oldRate, newRate);
        m.RetimeSourceMarks(OwnInflictedKeys[(int)type], now, oldRate, newRate);
    }

    /// <summary>The shocks a kill of a monster by the player (its life reached 0 from a hit or Righteous Fire) inflicts.
    /// Berek's Respite (shock_X_nearby_enemies_for_2_s_on_killing_shocked_enemy): when it was shocked, each other living
    /// hostile monster within 2 m of it (20 cells, which area of effect does not change) gets an equivalent shock (wiki
    /// Berek's Respite). Within the Tempest (enemy_shock_on_kill): it is shocked through the player's modifiers, and its
    /// corpse spreads that shock by the player's own area of effect. <paramref name="player"/> is the caller's
    /// CharacterPlayerStats, so a kill computes no stats of its own. ownAilment false: an ally's hit killed it, so the
    /// ailments it spreads are not the player's own (InflictedLocked). In the area's frame.</summary>
    public static void ShockOnKillLocked(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats,
        double now, bool ownAilment)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        // Before Within the Tempest's, which comes after the death.
        if (Get(Stat.ShockXNearbyEnemiesFor2SOnKillingShockedEnemy) != 0)
            SpreadShockOnKillLocked(player, m, now, playerKill: true, ownAilment);
        if (Get(Stat.EnemyShockOnKill) != 0
            && m.Ailments.ShockOnKill(now, Get, name => m.Effects[name],
                AilmentArea(Get, _ => 0, spell: false), MonsterShockRules(Get), ownAilment) is { } killShock)
        {
            InflictedLocked(player, m, killShock, countAsInflicted: true, ownAilment: ownAilment);
            player.ProjectileRuntime?.GalvanicOnShock(m, now);
        }
        IgniteOnKillProliferateLocked(player, m, playerStats, now, ownAilment: ownAilment);
    }

    /// <summary>The player's own kill: the five-argument form with ownAilment true, kept for mods built against this
    /// one.</summary>
    public static void ShockOnKillLocked(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats,
        double now) => ShockOnKillLocked(player, m, playerStats, now, ownAilment: true);

    static IEnumerable<SpawnedMonster> BlockAilmentTargets(Player player, double now, double radius)
    {
        var here = player.Walk.Position(now);
        foreach (var (_, target) in player.Area.MonstersNear(here, radius))
            if (target is { Hostile: true, Life: > 0, Dead: false, EntranceGrace: false, Invulnerable: false }
                && Dist(target.Walk.Position(now), here) <= radius)
                yield return target;
    }

    static void SpreadShockOnKillLocked(Player player, SpawnedMonster killed, double now, bool playerKill = false,
        bool ownAilment = true)
    {
        if (killed.Ailments.ShockAtDeath(now) is not { } shock) return;
        var at = killed.Walk.Position(now);
        foreach (var other in player.Area.Monsters.Values)
            if (!ReferenceEquals(other, killed) && !other.Dead && !other.NonTargetable && other.Hostile && Dist(other.Walk.Position(now), at) <= 20)
            {
                other.Ailments.Equivalent(killed.Ailments, shock, now, name => other.Effects[name]);
                // Equivalent moves the shock's remaining time to this monster's expiry rate; its marks too.
                double until = now + Math.Max(0, shock.Until - now) * killed.Ailments.ExpiryRate
                    / other.Ailments.ExpiryRate;
                InflictedLocked(player, other, AilmentType.Shock, until, countAsInflicted: true,
                    ownAilment: ownAilment);
                if (playerKill) player.ProjectileRuntime?.GalvanicOnShock(other, now);
            }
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
            CoverInAshLocked(m, now, now + HitDebuffSeconds / m.RecipientDebuffRate);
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

    // The lethal damage recorded the ailments at death (CaptureLethalStateLocked) before this hit inflicted its own: the
    // killing hit's shock, freeze and chill count as well ("Shocked Enemies you Kill"), and a shatter below would clear them.
    static void CountKillingHitAilmentsLocked(SpawnedMonster m, double now)
    {
        if (m.ShockedAtDeath is null) CaptureLootAilmentsAtDeath(m, now);
        m.ShockedAtDeath |= m.Ailments.ShockedAtDeath(now);
        m.FrozenAtDeath |= m.Ailments.FrozenAtDeath(now);
        m.ChilledAtDeath |= m.Ailments.Magnitude(Kind.Chill, now) > 0;
    }

    // As above for the chill that the killing hit's own poison or bleed inflicts, which comes later.
    static void CountKillingHitChillLocked(SpawnedMonster m, double now)
    {
        if (m.Dead || m.Life == 0) m.ChilledAtDeath |= m.Ailments.Magnitude(Kind.Chill, now) > 0;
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
        if (monster.CachedAilmentThresholdValid
            && monster.CachedAilmentThresholdBase == baseLife
            && monster.CachedAilmentThresholdScale == scale
            && monster.CachedAilmentThresholdLevel == monster.Level
            && ReferenceEquals(monster.CachedAilmentThresholdVariety, monster.Variety))
            return monster.CachedAilmentThreshold;
        long threshold = scale > 0 && monster.Variety is { } variety
            ? Math.Max(1L, (long)Math.Round(Monsters.AilmentThreshold(variety, monster.Level, baseLife) * scale))
            : baseLife;
        uint value = (uint)Math.Min(uint.MaxValue, threshold);
        monster.CachedAilmentThresholdBase = baseLife;
        monster.CachedAilmentThresholdScale = scale;
        monster.CachedAilmentThresholdLevel = monster.Level;
        monster.CachedAilmentThresholdVariety = monster.Variety;
        monster.CachedAilmentThreshold = value;
        monster.CachedAilmentThresholdValid = true;
        return value;
    }

    static double AilmentArea(Func<uint, int> player, Func<uint, int> skill, bool spell) =>
        SkillArea.Modifier(name => (name == SkillArea.BaseIncreased ? 0 : player(name)) + skill(name), spell);

    /// <summary>Proliferation, once per AI tick before the buffs are sent: every living hostile monster within a
    /// spreading chill's, freeze's or shock's own radius (cells, 10 to the metre) of its holder, a monster corpse
    /// included, has the strongest of each kind that reaches it until that ends (MonsterElementalAilments.Proliferated).
    /// In the area's frame.</summary>
    struct SpreadChoice
    {
        public SpawnedMonster? Origin;
        public bool Relay;
        public MonsterElementalAilments.Effect? Best, ColdTaken;
        // Whose ailments Best and ColdTaken are, for the copies that spread on (ProliferatedCopiesSpread).
        public object? Holder, ColdHolder;

        public void Offer(SpawnedMonster? origin, MonsterElementalAilments.Effect effect,
            object holder, bool relay = false)
        {
            if (Best is null || (effect.Magnitude, effect.Until).CompareTo((Best.Magnitude, Best.Until)) > 0)
                (Origin, Best, Holder, Relay) = (origin, effect, holder, relay);
            // A weaker Bonechill still increases cold damage under a stronger ordinary chill.
            if (effect.ColdTaken && (ColdTaken is null
                || (effect.Magnitude, effect.Until).CompareTo((ColdTaken.Magnitude, ColdTaken.Until)) > 0))
                (ColdTaken, ColdHolder) = (effect, holder);
        }
    }

    static void ProliferateLocked(Player player, double now, MonsterActivity state)
    {
        var area = player.Area;
        var choices = state.Effects;
        choices.Clear();
        var affected = state.ElementalRecipients;
        bool chain = MonsterElementalAilments.ProliferatedCopiesSpread;
        var first = state.FirstEffects;
        first.Clear();
        state.Holders.Clear();
        foreach (var (_, m) in state.Elemental)
            foreach (var ailment in m.Ailments.Spreading(now))
                Spread(m, m.Walk.Position(now), ailment, m.Ailments);
        foreach (var peer in AreaPlayers(player))
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || !ReferenceEquals(peer.Area, area)) continue;
            foreach (var shock in peer.ElementalAilments.SpreadingShocks(now, peer.Id))
                Spread(null, peer.Walk.Position(now), shock, peer.ElementalAilments);
        }
        if (first.Count > 0)
            foreach (var (id, m) in state.Elemental)
                for (var kind = Kind.Chill; kind <= Kind.Shock; kind++)
                {
                    SpreadCopy(id, m, m.Ailments.SpreadingCopy(kind, now), coldTaken: false);
                    if (kind == Kind.Chill) SpreadCopy(id, m, m.Ailments.SpreadingColdTakenCopy(now), coldTaken: true);
                }
        area.HasProliferatedAilments = choices.Count != 0;
        if (affected.Count == 0) return;
        var order = state.Order;
        order.Clear();
        order.AddRange(affected);
        order.Sort();
        affected.Clear();
        foreach (uint id in order)
        {
            if (!area.Monsters.TryGetValue(id, out var m)) continue;
            for (var kind = Kind.Chill; kind <= Kind.Shock; kind++)
            {
                var chosen = choices.GetValueOrDefault((id, kind));
                if (chosen.Best is not null) affected.Add(id);
                m.Ailments.Proliferated(kind, chosen.Best, name => m.Effects[name], chosen.ColdTaken, chosen.Holder, chosen.ColdHolder, now);
                if (!m.Dead)
                {
                    SpreadMarks(TypeOf(kind)).End(m, now);
                    EndSpreadMarks(m, TypeOf(kind), now);
                }
                if (chosen.Origin is not null) ProliferatedMarksLocked(chosen.Origin, m, chosen, now);
                if (!m.Dead && kind == Kind.Chill)
                    m.RetireUnmarkedCopiedValues(SpreadOwnInflictedKeys[(int)AilmentType.Chill], now);
            }
        }

        void Spread(SpawnedMonster? origin, (int X, int Y) at, MonsterElementalAilments.Effect effect, object holder)
        {
            if (chain) AddFirst(state, first, (origin, effect), holder);
            SpreadFrom(origin, at, origin, effect, holder);
        }

        // Spreads the holder's ailment that the copy is of. One that a new hit replaced is not there any more; the copy
        // takes the new one.
        void SpreadCopy(uint id, SpawnedMonster m, MonsterElementalAilments.Effect? copy, bool coldTaken)
        {
            if (m.NonTargetable || copy is not { Holder: { } holder } || !state.Holders.TryGetValue(holder, out var range)) return;
            (SpawnedMonster? Origin, MonsterElementalAilments.Effect? Effect) best = default;
            for (int i = range.Start; i < range.Start + range.Count; i++)
                if (first[i] is var (_, e) && e.Kind == copy.Kind && (!coldTaken || e.ColdTaken) && (best.Effect is null
                    || CloserToCopy((e.Magnitude, e.Spread, e.Until), (best.Effect.Magnitude, best.Effect.Spread, best.Effect.Until),
                        (copy.Magnitude, copy.Spread))))
                    best = first[i];
            if (best.Effect is not { } effect) return;
            SpreadFrom(m, m.Walk.Position(now), best.Origin, effect, holder);
            // Nothing reaches a corpse, but one that spreads its copy on keeps it as long as a living one.
            if (!m.Dead) return;
            affected.Add(id);
            System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(choices, (id, effect.Kind), out _)
                .Offer(null, effect, holder);
        }

        // From the carrier, the monster the ailment is on (origin) or one with a copy of it. It never comes back to origin.
        void SpreadFrom(SpawnedMonster? carrier, (int X, int Y) at, SpawnedMonster? origin,
            MonsterElementalAilments.Effect effect, object holder)
        {
            state.Near.Clear();
            area.CollectNearbyMonsters(at, effect.Spread, now, state.Near);
            foreach (var key in state.Near)
            {
                uint id = key.Value;
                if (!area.Monsters.TryGetValue(id, out var m) || m.Dead || m.NonTargetable || !m.Hostile
                    || ReferenceEquals(m, origin) || ReferenceEquals(m, carrier)
                    || Dist(at, m.Walk.Position(now)) > effect.Spread) continue;
                affected.Add(id);
                ref var choice = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
                    choices, (id, effect.Kind), out _);
                choice.Offer(origin, effect, holder, relay: !ReferenceEquals(carrier, origin));
            }
        }
    }

    // Records an ailment that is no copy for the copies that spread on: each holder's come one after another.
    static void AddFirst<T>(MonsterActivity state, List<T> first, T ailment, object holder)
    {
        ref var range = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(state.Holders, holder, out bool known);
        range = known ? (range.Start, range.Count + 1) : (first.Count, 1);
        first.Add(ailment);
    }

    // On both hops, tied ignites contribute their best loot support without changing
    // which holder, owner or combat modifiers the copy carries.
    static IgniteSpread SelectIgniteSpread(IgniteSpread first, IgniteSpread other)
    {
        var a = first.Ignite;
        var b = other.Ignite;
        int strength = (a.DamagePerSecond, a.Until, a.Radius, a.DamageTakenPct, a.Malediction, !a.TakenAsChaos)
            .CompareTo((b.DamagePerSecond, b.Until, b.Radius, b.DamageTakenPct, b.Malediction, !b.TakenAsChaos));
        if (strength == 0)
            strength = (a.PreventsWitherExpiry, a.OwnAilment, !a.KillCreditOnly)
                .CompareTo((b.PreventsWitherExpiry, b.OwnAilment, !b.KillCreditOnly));
        if (strength != 0) return strength > 0 ? first : other;

        var best = (a.Owner?.Id, first.Conversion, first.From).CompareTo((b.Owner?.Id, other.Conversion, other.From)) >= 0
            ? first : other;
        if (a.Loot != b.Loot)
            best.Ignite = best.Ignite with { Loot = a.Loot.Precedes(b.Loot) ? a.Loot : b.Loot };
        return best;
    }

    // Which of a holder's ailments a copy is of: the strongest no stronger than it, else the weakest; of equal ones the
    // one with its radius, then the longest.
    static bool CloserToCopy((double Strength, int Radius, double Until) one, (double Strength, int Radius, double Until) other,
        (double Strength, int Radius) copy)
    {
        if (one.Strength != other.Strength)
        {
            bool within = one.Strength <= copy.Strength;
            return within != (other.Strength <= copy.Strength) ? within : within == (one.Strength > other.Strength);
        }
        bool same = one.Radius == copy.Radius;
        return same != (other.Radius == copy.Radius) ? same : one.Until > other.Until;
    }

    /// <summary>Ignite proliferation, once per AI tick: every living hostile monster that can be ignited, within a
    /// spreading ignite's own radius (cells) of the monster it is on, a corpse included, burns with the strongest that
    /// reaches it (MonsterIgnites.Proliferated). A monster that starts burning from it gets the ignited buff. Under the
    /// Monsters lock.</summary>
    static void ProliferateIgnitesLocked(Player player, double now, MonsterActivity state)
    {
        var area = player.Area;
        var choices = state.Ignites;
        choices.Clear();
        var affected = state.IgniteRecipients;
        bool chain = MonsterIgnites.ProliferatedCopiesSpread;
        var first = state.FirstIgnites;
        first.Clear();
        state.Holders.Clear();
        foreach (var (sourceId, source) in state.Burning)
        {
            if (!chain) source.Ignites.EndSpreadingCopy();
            if (source.NonTargetable) continue;
            if (source.Dead && (source.Ailments.Shattered || source.CorpseConsumed))
            {
                source.Ignites.RetireCorpse();
                continue;
            }
            foreach (var (ignite, physical) in source.Ignites.SpreadingIgnitesWithPhysicalConversion(now))
            {
                if (chain) AddFirst(state, first, (sourceId, ignite, physical), source.Ignites);
                Spread(sourceId, source, sourceId, ignite, physical);
            }
        }
        if (chain)
            foreach (var (sourceId, source) in state.Burning)
                if (!source.NonTargetable && source.Ignites.SpreadingCopy(now) is { } copy)
                {
                    if (!state.Holders.TryGetValue(copy.Holder, out var range))
                    {
                        source.Ignites.EndSpreadingCopy();
                        continue;
                    }
                    var own = first[range.Start];
                    for (int i = range.Start + 1; i < range.Start + range.Count; i++)
                    {
                        var next = first[i].Ignite;
                        var candidate = (next.DamagePerSecond, next.Radius, next.Until);
                        var current = (own.Ignite.DamagePerSecond, own.Ignite.Radius, own.Ignite.Until);
                        if (candidate == current) own = SelectIgniteSpread(own, first[i]);
                        else if (CloserToCopy(candidate, current, (copy.DamagePerSecond, copy.Radius))) own = first[i];
                    }
                    Spread(sourceId, source, own.From, own.Ignite, own.Conversion);
                }
        area.HasProliferatedIgnites = choices.Count != 0;
        if (affected.Count != 0) ApplyIgniteSpreadsLocked(player, now, state);
        // A source's own radius changes with no spread reaching anyone (its spreading ignite ran out under a longer one,
        // or a wider one ended): its art follows it whether or not it receives a spread itself.
        foreach (var (id, burning) in state.Burning) RefreshIgniteAuraLocked(player, id, burning, now);

        // From the carrier, the monster the ignite is on (from) or one with a copy of it. It never comes back to from.
        void Spread(uint carrierId, SpawnedMonster carrier, uint from, MonsterIgnites.SpreadingIgnite ignite, int physical)
        {
            var at = carrier.Walk.Position(now);
            state.Near.Clear();
            area.CollectNearbyMonsters(at, ignite.Radius, now, state.Near);
            foreach (var key in state.Near)
            {
                uint id = key.Value;
                if (carrierId == id || from == id || !area.Monsters.TryGetValue(id, out var target)
                    || target.Dead || target.Life == 0 || !target.Hostile || target.Invulnerable || target.NonTargetable
                    || Dist(at, target.Walk.Position(now)) > ignite.Radius || CannotBeIgnited(target.Effects)) continue;
                affected.Add(id);
                ref var choice = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(choices, id, out bool known);
                choice = known ? SelectIgniteSpread(choice, (from, ignite, physical)) : (from, ignite, physical);
            }
        }
    }

    // Puts each recipient's strongest spreading ignite on it, or takes the copy off a monster out of every one's reach.
    static void ApplyIgniteSpreadsLocked(Player player, double now, MonsterActivity state)
    {
        var area = player.Area;
        var choices = state.Ignites;
        var affected = state.IgniteRecipients;
        var order = state.Order;
        order.Clear();
        order.AddRange(affected);
        order.Sort();
        affected.Clear();
        foreach (uint id in order)
        {
            if (!area.Monsters.TryGetValue(id, out var m)) continue;
            MonsterIgnites.SpreadingIgnite? best = choices.TryGetValue(id, out var chosen) ? chosen.Ignite : null;
            if (best is not null) affected.Add(id);
            else if ((m.Dead || m.Life == 0) && m.Ignites.SpreadingCopy(now) is not null)
            {
                // Nothing reaches a corpse, but one that spreads its copy on keeps it: the burn tick may not have cleared it yet.
                affected.Add(id);
                continue;
            }
            uint from = chosen.From;
            int conversion = chosen.Conversion;
            bool showing = m.Ignites.Buff is not null;
            bool started = m.Ignites.ApplySpreadWithPhysicalConversion(best, conversion, now);
            if (!m.Dead) EndSpreadMarks(m, AilmentType.Ignite, now);
            if (best is { Owner: { } owner, KillCreditOnly: false } spread)
            {
                m.MarkSource(owner.Id, SpreadInflictedKeys[(int)AilmentType.Ignite], now, spread.Until);
                // Only the owner's own ignite carries their value on, not one an ally inflicted for them.
                if (spread.OwnAilment && player.Area.Monsters.GetValueOrDefault(from) is { } origin
                    && origin.SourceMarked(owner.Id, OwnInflictedKeys[(int)AilmentType.Ignite], now))
                {
                    // The copy has its own interval, independent of any direct ignite or copied Chill.
                    double ownUntil = spread.Until;
                    foreach (var (source, mark) in origin.SourceMarks(OwnInflictedKeys[(int)AilmentType.Ignite]))
                        if (source == owner.Id) ownUntil = Math.Min(ownUntil, mark);
                    foreach (var (source, value) in origin.SourceValues(IgnitedOrChilledResistance, now))
                        if (source == owner.Id && value < 0)
                            MarkCopiedResistance(m, AilmentType.Ignite, source, value, now, ownUntil);
                }
            }
            if (!m.Dead) m.RetireUnmarkedCopiedValues(SpreadOwnInflictedKeys[(int)AilmentType.Ignite], now);
            if (best is { PreventsWitherExpiry: true } witherSpread)
                ExtendWitherThroughIgniteLocked(m, now, witherSpread.Until);
            if (!started || showing) continue;
            player.Area.ActiveIgniteMonsters.Add(id);
            string log = $"monster 0x{id:x} ({m.Label}) ignited by proliferation from 0x{from:x}: {best!.Value.DamagePerSecond:0.#}/s for {best.Value.Until - now:0.##} s";
            Console.WriteLine($"[gateway] {log}");
            // Not showing yet, so this is the add alone (no old instance to take off).
            // An anonymous ignite can still name a source on the original monster's buff.
            var by = best.Value.Owner ?? (area.Monsters.TryGetValue(from, out var burning)
                ? AreaPlayer(player, burning.Ignites.BuffSource) : null) ?? player;
            ShowDotBuffLocked(player, id, m.Ignites, IgnitedBuffRow, now, by);
        }
    }

    /// <summary>Increased/reduced action speed adds with chill; less action speed (Temporal Chains) multiplies it.
    /// Freeze stops actions, while Unstoppable floors the final factor at the base value without discarding haste.</summary>
    public static double MonsterActionFactor(SpawnedMonster m, double now) => MonsterActionFactor(m, now, freeze: true);

    static readonly string[] MonsterActionSpeedInputs = ["frozen", "slow_pct", "received_factor", "cap_90", "floor"];

    static double MonsterActionFactor(SpawnedMonster m, double now, bool freeze)
    {
        bool isFrozen = freeze && (MonsterPetrifiedByStatue(m, now)
            || m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0);
        double slowPct = isFrozen ? 0 : m.Effects[Stat.ActionSpeedMinusPct] + PetrificationStatueGazeSlowPct(m, now)
            + GlimpseOfEternityActionSlowPct(m, now)
            + m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now);
        double received = now < m.ReceivedActionUntil ? m.ReceivedActionFactor : 1;
        double factor = isFrozen ? 0 : (1 - slowPct / 100.0) * received;
        bool cap90 = m.Effects[Stat.ActionSpeedIsAtMost90Pct] > 0;
        if (cap90) factor = Math.Min(factor, 0.9);
        // A row-stated floor (CannotBeSlowedBelowValueBosses: "Action Speed cannot be modified to below 50% of base
        // value") holds against freeze, chill, and every other slow, including petrification.
        // Looked up only when slowed below base, so unslowed monsters pay nothing.
        double floor = m.Effects[Stat.ActionSpeedCannotBeReducedBelowBase] > 0 || m.ReceivedActionFloor ? 1
            : m.Effects[Stat.ActionSpeedIsAtLeast90Pct] != 0 ? .9 : 0;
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

    static int MonsterLifeMovementPct(SpawnedMonster m) =>
        ActorScale.Saturate(
            (MonsterOnLowLife(m) ? (long)m.Effects[Stat.MovementVelocityPlusPctWhenOnLowLife] : 0)
            + (m.IsAlliedCompanion && m.Life > 0 && m.Life >= m.MaxLife ? m.Effects[Stat.MovementVelocityPlusPctWhenOnFullLife] : 0));

    static (double Factor, int Pct) MaimedMovementFactor(SpawnedMonster m, double now, int groundHinder, int tarSlow = 0, int extraMovementPct = 0)
    {
        int onslaught = m.TemporaryStats.ContainsKey(EnemyOnslaughtKey) ? EnemyOnslaughtSpeed : 0;
        // A granted Hinder is part of its stats: only the strongest Hinder counts, so it is compared with the others below.
        var granted = GrantedHinder(m);
        int basePct = m.Effects.MovementPct - onslaught + granted.Sum;
        int maimPct = EnemyMaimed(m, now) ? -30 : 0;
        if (StrongMaims.TryGetValue(m, out var maims)) maimPct = Math.Min(maimPct, -maims.Strongest(now));
        // The totem notable's local stat specifies 25%. The common 30% Hinder can expire independently.
        int timedHinder = Math.Max(m.HinderedUntil > now ? 30 : 0, m.TotemHinderedUntil > now ? 25 : 0);
        if (m.AbyssalHinderedUntil > now) timedHinder = Math.Max(timedHinder, m.AbyssalHinderPct);
        int hinderPct = Math.Max(Math.Max(groundHinder, Math.Max(SpiderHinder(m, now), timedHinder)),
            Math.Max(granted.Strongest, Math.Max(WitherHinder(m, now), BlightHinder(m, now).Slow)));
        int lifeMovement = MonsterLifeMovementPct(m);
        int shockMove = m.Ailments.ShockSpeedModifiers(now).Movement;
        int totalPct = basePct + onslaught + maimPct - hinderPct - tarSlow + lifeMovement + shockMove + extraMovementPct + HostileCryMovement(m, now);
        bool debilitated = now < m.DebilitatedUntil;
        if (debilitated) totalPct = ActorScale.Saturate((100L + totalPct) * (100 + DebilitateMovementPct) / 100 - 100);
        if ((maimPct != 0 || hinderPct != 0 || tarSlow != 0 || lifeMovement != 0 || shockMove != 0 || extraMovementPct != 0 || debilitated)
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
    /// (<see cref="HitPoisonLocked"/>); a hit without them does not poison.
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
        bool fleeFromHitOrigin = false, string? who = null, bool areaHit = false, bool secondaryHit = false) =>
        AilmentsOnHitLocked(player, targetId, m, mitigated, spell, critical, criticalMultiplier, playerStats, skill,
            now, random, attackGains, false, 0, reflected, poison, sourceSkill, blind, hitOrigin, playerHit,
            attackerSize, attackerHasReversedStat, areaHit: areaHit, sourceEffect: sourceEffect, ownHit: ownHit,
            poisonSkill: poisonSkill, playerAilmentOwned: playerAilmentOwned, decay: decay,
            fleeFromHitOrigin: fleeFromHitOrigin, who: who, secondaryHit: secondaryHit);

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
        bool weaponAllDamageChills = false, string? who = null, DamagePacket? maceChillDamage = null,
        bool secondaryHit = false, TotemState.Totem? sourceTotem = null, bool hallowHandledByMelee = false, uint? witherAttacker = null,
        Func<uint, int>? playerLookup = null, Func<uint, int>? skillLookup = null, double? ailmentAreaOverride = null,
        DamagePacket? precomputedTaken = null, HitAilmentContext? context = null, bool resolvesKill = true)
    {
        if (m.NonTargetable) return false;
        using var calcLease = AilmentHitCalculator.Rent(context, playerStats, skill, skillLookup);
        var calc = calcLease.Calculator;
        bool owned = ownHit ?? playerHit;
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint name) => skill is not null && name is var key ? skill.GetValueOrDefault(key) : 0;
        Func<uint, int> playerGet = playerLookup is not null ? playerLookup : calc.PlayerGet;
        Func<uint, int> skillGet = skillLookup is not null ? skillLookup : calc.SkillGet;
        calc.Owner = player; calc.Monster = m; calc.TargetId = targetId; calc.Now = now;
        calc.Spell = spell; calc.SecondaryHit = secondaryHit; calc.Owned = owned; calc.Critical = critical;
        calc.WeaponAllDamageChills = weaponAllDamageChills;
        calc.TargetLowLifeBeforeHit = targetLowLifeBeforeHit;
        calc.ProjectileFreezeChance = projectileFreezeChance;
        calc.ExtraShockChance = extraShockChance; calc.WeaponWitherChance = weaponWitherChance;
        if (owned && !spell && !secondaryHit && m is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
            && playerStats.GetValueOrDefault(Stat.IntimidateOnHitChanceWithAttacksWhileAtMaximumEnduranceChargesPct) is > 0 and var intimidateChance
            && (defaultWeaponAttack || sourceEffect >= 0 && SkillsFor(player).IsAttack(sourceEffect)))
        {
            var charges = ChargesOf(player);
            int maximum = charges.Limits(ChargeType.Endurance).Maximum;
            if (maximum > 0 && (charges.Effective(ChargeType.Endurance) >= maximum
                || ChargeScaling.CountsAsMaximum(ChargeType.Endurance, playerGet))
                && RandomRolls.Chance(intimidateChance, 100, random))
                ApplyIntimidateLocked(m, now, now + HitDebuffSeconds / m.RecipientDebuffRate, playerStats.GetValueOrDefault(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), playerGet);
        }
        if (owned && !spell && !secondaryHit && m.Hostile && skill is not null
            && (RandomRolls.Chance(skill.GetValueOrDefault(Stat.MainHandChanceToGainPhasingOnHitPct), 100, random)
                || RandomRolls.Chance(skill.GetValueOrDefault(Stat.OffHandChanceToGainPhasingOnHitPct), 100, random)))
            GainPhasing(player, 4);
        if (owned && !spell && !secondaryHit && !hallowHandledByMelee) HallowOnWeaponHitLocked(player, m, skill, now, playerStats);
        if (owned && m.Hostile && m.Effects.ChillEnemyWhenHitMs is > 0 and var retaliatoryChill)
        {
            double magnitude = 10 * DamageFactor(m.Effects.ChillEffectPlusPct);
            var retaliatory = new RetaliatoryChillAction(player, playerGet, magnitude, retaliatoryChill / 1000.0, now);
            ApplyPlayerAilmentsLocked(player, now, retaliatory.Apply);
        }
        if (poison.TargetConditions is not null)
            poison = poison.ForTarget(m.Poisons.Stacks(now) == 0, m.Bleeds.IgnitedAt(now));
        int blindChilled = owned && m is { Hostile: true, EntranceGrace: false, Invulnerable: false }
            && (context?.BlindPossible ?? true)
            ? Math.Max(0, playerStats.GetValueOrDefault(Stat.BlindChilledEnemiesOnHitPct)) : 0;
        long Effect(uint key) => (long)playerStats.GetValueOrDefault(key) + (skill?.GetValueOrDefault(key) ?? 0);
        long shockVsCursed = context?.ShockVsCursedPct ?? Effect(Stat.ShockEffectAgainstCursedEnemiesPlusPct);
        if (shockVsCursed != 0 && (!m.HasCurses || !m.Curses.HasActive(now))) shockVsCursed = 0;
        long lightningVsChilled = context?.LightningVsChilledPct ?? Effect(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies);
        int stormrider = owned && m.Hostile && player.PlayerLife > 0
            ? context?.StormriderPct ?? playerStats.GetValueOrDefault(Stat.ChanceToGrantPowerChargeOnShockingChilledEnemyPct) : 0;
        bool needInflictPreChill = context is { } inflictionContext ? inflictionContext.InflictEventsNeeded
            : (EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Inflict)) || GameEvents.Combat.Any;
        bool hitListened = context is { } hitContext ? hitContext.HitEventsNeeded : HitListened(player);
        bool needPreChill = blindChilled > 0 || lightningVsChilled != 0 || stormrider > 0
            || hitListened || needInflictPreChill;
        bool chilledBeforeHit = needPreChill && m.Ailments.Magnitude(Kind.Chill, now) > 0;
        if (needInflictPreChill) RecordPreHitChillLocked(m, now, !chilledBeforeHit);
        if (!chilledBeforeHit) lightningVsChilled = 0;
        long coldVsShocked = context?.ColdVsShockedPct ?? Effect(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies);
        if (coldVsShocked != 0 && m.Ailments.Magnitude(Kind.Shock, now) <= 0) coldVsShocked = 0;
        bool sharedSuffering = context?.SharedSuffering ?? Player(Stat.KeystoneSharedSuffering) != 0;
        bool chillsCauseShattering = context?.ChillsCauseShattering ?? Player(Stat.ChillsFromYourHitsCauseShattering) != 0;
        const uint nativeExposure = Stat.PurgeExposeResistPctMatchingHighestElementDamage;
        int? dominantExposure = (context?.ExposurePossible ?? true)
            && (long)playerStats.GetValueOrDefault(nativeExposure) + (skill?.GetValueOrDefault(nativeExposure) ?? 0) < 0
            ? HighestElementalDamageTaken(m, mitigated, now) : null;
        int witherAgainstCursed = context?.WitherPossible == false ? 0
            : ActorScale.Saturate((long)Player(Stat.WitheredOnHitChancePctVsCursedEnemies)
                + Skill(Stat.WitheredOnHitChancePctVsCursedEnemies));
        bool preCursed = m.HasCurses && m.Curses.HasActive(now);
        if (context?.HitEventsNeeded != false)
            HitLandedLocked(player, m, critical, spell, skill, who ?? (playerHit ? CombatActors.Self : CombatActors.Trap), sourceSkill, now,
                mitigated, playerStats, targetId, enemyWasFullLife: null, wasNotChilledBefore: !chilledBeforeHit,
                killing: resolvesKill && (m.Dead || m.Life == 0), secondary: secondaryHit);
        long sapChilling = 0, coldSnapSap = 0, extraSapChance = 0;
        bool allColdSkillDamageCanSap = false;
        if (context?.SapPossible != false)
        {
            sapChilling = (long)Player(Stat.ChanceToSapPctVsEnemiesInChillingAreas)
                + Skill(Stat.ChanceToSapPctVsEnemiesInChillingAreas);
            coldSnapSap = (long)Player(Stat.CreepingFrostColdSnapChanceToSapPctVsEnemiesInChillingAreas)
                + Skill(Stat.CreepingFrostColdSnapChanceToSapPctVsEnemiesInChillingAreas);
            allColdSkillDamageCanSap = Player(Stat.CreepingFrostColdSnapAllDamageCanSap) != 0
                || Skill(Stat.CreepingFrostColdSnapAllDamageCanSap) != 0;
            if (allColdSkillDamageCanSap || coldSnapSap != 0)
            {
                int effect = sourceEffect >= 0 ? sourceEffect : sourceSkill != 0 ? SupportedSkill(player, sourceSkill).Effect : -1;
                string? id = effect >= 0 ? SkillsFor(player).EffectId(effect) : null;
                if (!IsColdSnap(id) && !IsCreepingFrost(id))
                {
                    coldSnapSap = 0;
                    allColdSkillDamageCanSap = false;
                }
            }
            if ((sapChilling != 0 || coldSnapSap != 0)
                && (ProjectileSession.OnChillingDamageGround(player.Area, m, now)
                    || InFlaskGround(player, FlaskGrounds.Kind.ChilledGround, targetId)))
                extraSapChance = sapChilling + coldSnapSap;
        }
        if (context?.HitSummonsPossible != false)
            HitSummonsOnHitLocked(player, m, skill, sourceSkill, now, random);
        if (playerHit && context?.LivingLightningPossible != false)
            QueueLivingLightningLocked(player, targetId, m, sourceSkill, skill, mitigated, now);
        if (playerHit && !spell && !meleeSplashHit
            && skill is not null && GolemStat(skill, Stat.HolyStrikeAnimatesOwnersMainHandWeapon) != 0)
            QueueHolyArmamentLocked(player, targetId, m, sourceSkill);
        if (sourceSkill != 0 && !spell && (ownHit ?? playerHit) && m.Hostile
            && skill?.GetValueOrDefault(Stat.TriggerPrismaticBurstOnHitPctChance) is > 0 and var burstChance)
            TriggerPrismaticBurstLocked(player, sourceSkill, sourceEffect, m.Walk.Position(now), now, playerStats, burstChance);
        if (sourceSkill != 0 && !spell && owned && m is { Hostile: true, EntranceGrace: false, Invulnerable: false }
            && skill?.GetValueOrDefault(WindburstDistanceStat) is > 0 and var movementMetres)
            TriggerWindburstLocked(player, sourceSkill, sourceEffect, m.Walk.Position(now), now, movementMetres, playerStats);
        if (sourceSkill != 0 && player.PlayerLife != 0 && m.Hostile
            && (m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique || m.Dead || m.Life == 0))
            PhantasmsOnHitLocked(player, m, sourceSkill, now, random, skill: skill, killingBlow: resolvesKill);
        if (context?.CurseOnHit != false)
            CursesOnHitLocked(player, m, sourceSkill, spell, now, skill, playerStats, playerHit, owned, random, meleeStrike,
                secondaryHit: secondaryHit, capturedHitHexes: context?.SocketedHitHexes);
        if (ownHit ?? playerHit)
        {
            if (context?.ItemMarksPossible != false)
                ItemMarksOnHitLocked(player, m, now);
            if (context?.StealChargesPossible != false)
                StealMonsterChargesOnHitLocked(player, m, now, Player(Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct), random);
            if (context?.RemoveChargesPossible != false)
                RemoveMonsterChargesOnHitLocked(player, m, now, Player(Stat.RemoveChargesOnHitPct), random);
            if (context?.ExtinguishPossible != false)
                TryApplyExtinguishOnHitLocked(player, m, playerStats, now, random);
            if (context is not null)
                GameEvents.RunPlayerHitMonsterCached(player, targetId, m, now, ref context.PlayerHitMonsterCache);
            else
                GameEvents.RunPlayerHitMonster(player, targetId, m, now);
        }
        if (!mitigated.IsZero && m.Hostile && !m.Dead && !m.Invulnerable)
        {
            if (m.Mods.Mods.Count != 0) QueueTalismanBloodWormsOnHitLocked(player, targetId, m, now, random);
            if (playerHit && !spell && sourceSkill != 0 && ShieldWeapon(player, sourceSkill) is not null)
                TryCreateBarnacleOnOffhandEventLocked(player, m, sourceEffect, offhandAttack: true,
                    killingBlow: resolvesKill && (m.Life == 0 || m.Dead), now, random);
        }
        if (playerHit && critical && context?.ArcaneSurgeOnCritPossible != false)
            ArcaneSurgeOnCritLocked(player, playerStats, now, random);
        if (critical && owned && m.Hostile && !m.Invulnerable && context?.CriticalOnHitPossible != false)
        {
            OverwhelmingMaliceOnCritLocked(player, playerStats, now, random);
            if (player.PlayerLife > 0 && Player(Stat.ChanceToGainChaoticMightOnCritFor4SecondsPct) is int might and > 0
                && RandomRolls.Chance(might, 100, random))
                GrantChaoticMight(player, now, 4);
            if (player.PlayerLife > 0)
                SpectralCompanionsOnCriticalLocked(player, m, sourceEffect, playerStats, now);
            if (Player(Stat.LosePctOfEsOnCrit) is > 0 and var shieldLoss && player.PlayerLife > 0)
            {
                double carry = 0;
                player.EnergyShield.Lose(player.EnergyShield.Maximum * (long)shieldLoss / 100, ref carry);
            }
            LoseLifeOnCriticalStrikeLocked(player, Player(Stat.LosePctOfLifeOnCrit), now);
        }
        bool ownMeleeHit = !spell && !secondaryHit && !projectileDamage && (ownHit ?? playerHit)
            && (meleeAttack || sourceEffect >= 0 && SkillsFor(player).IsMelee(sourceEffect));
        bool knockedBack = false;
        if (context?.KnockbackPossible != false || closeRangeBowKnockback || kineticismKnockback)
        {
            bool criticalProjectileKnockback = critical && projectileDamage
                && (playerStats.GetValueOrDefault(Stat.KnockbackOnCritWithProjectileDamage) != 0
                    || skill?.GetValueOrDefault(Stat.KnockbackOnCritWithProjectileDamage) > 0);
            if (criticalProjectileKnockback && skill?.GetValueOrDefault(Stat.BaseIsProjectile, 1) == 0)
                criticalProjectileKnockback = false;
            bool criticalKnockback = critical && (Player(Stat.GlobalKnockbackOnCrit) != 0 || Skill(Stat.GlobalKnockbackOnCrit) != 0
                || Player(Stat.VirtualGlobalKnockbackOnCrit) != 0 || Skill(Stat.VirtualGlobalKnockbackOnCrit) != 0);
            bool KnockbackFlag(uint key) => Player(key) != 0 || Skill(key) != 0;
            bool weaponKnockback = false;
            if (!criticalKnockback && !spell && !secondaryHit && owned
                && (KnockbackFlag(Stat.KnockbackWithBow) || KnockbackFlag(Stat.KnockbackWithStaff)
                    || KnockbackFlag(Stat.KnockbackWithWand)
                    || critical && (KnockbackFlag(Stat.KnockbackOnCritWithBow) || KnockbackFlag(Stat.KnockbackOnCritWithStaff)
                        || KnockbackFlag(Stat.KnockbackOnCritWithWand))))
            {
                bool hasWeaponTypes = playerStats.TryGetValue(Stat.MainHandWeaponType, out int mainType);
                int offType = playerStats.GetValueOrDefault(Stat.OffHandWeaponType, WeaponTypeStats.EmptyHand);
                bool bow = hasWeaponTypes ? mainType == WeaponTypeStats.Bow : WeaponProfileFor(player, activeSet: true).Bow;
                bool staff = hasWeaponTypes ? WeaponTypeDamage.FamilyOf(mainType) == "staff" : WeaponProfileFor(player, activeSet: true).Staff;
                bool wand = hasWeaponTypes
                    ? WeaponTypeDamage.FamilyOf(mainType) == "wand" || WeaponTypeDamage.FamilyOf(offType) == "wand"
                    : WeaponProfileFor(player, activeSet: true).Wand;
                weaponKnockback = bow && (KnockbackFlag(Stat.KnockbackWithBow) || critical && KnockbackFlag(Stat.KnockbackOnCritWithBow))
                    || staff && (KnockbackFlag(Stat.KnockbackWithStaff) || critical && KnockbackFlag(Stat.KnockbackOnCritWithStaff))
                    || wand && (KnockbackFlag(Stat.KnockbackWithWand) || critical && KnockbackFlag(Stat.KnockbackOnCritWithWand));
            }
            bool meleeKnockback = ownMeleeHit && (Player(Stat.MeleeKnockback) != 0 || Skill(Stat.MeleeKnockback) != 0
                || (Player(Stat.StrikeSkillsKnockbackOnMeleeHit) != 0 || Skill(Stat.StrikeSkillsKnockbackOnMeleeHit) != 0)
                    && (meleeAttack || sourceEffect >= 0 && SkillsFor(player).IsStrike(sourceEffect)));
            bool shockedCriticalKnockback = critical
                && (Player(Stat.CriticalStrikesAlwaysKnockbackShockedEnemies) != 0
                    || Skill(Stat.CriticalStrikesAlwaysKnockbackShockedEnemies) != 0)
                && m.Ailments.Magnitude(Kind.Shock, now) > 0;
            bool limitCascadeKnockback = cascadeBurst == CascadeBurst.Early && m.Rarity == MonsterRarity.Unique;
            bool barbedTipsKnockback = kineticismKnockback
                || !spell && !secondaryHit && projectileDamage && (Player(Stat.KeystoneBarbedTips) != 0 || Skill(Stat.KeystoneBarbedTips) != 0);
            knockedBack = cascadeBurst != CascadeBurst.Final
                && (!limitCascadeKnockback || !CascadeKnockbacks.TryGetValue(m, out var last) || now >= last.ReadyAt)
                && KnockbackOnHitLocked(player, m, playerStats, skill, now, random, hitOrigin,
                    attackerSize: attackerSize, attackerHasReversedStat: attackerHasReversedStat,
                    guaranteed: criticalProjectileKnockback || criticalKnockback || weaponKnockback || meleeKnockback || shockedCriticalKnockback || closeRangeBowKnockback || barbedTipsKnockback,
                    area: areaHit, spell: spell);
            if (knockedBack && limitCascadeKnockback)
                CascadeKnockbacks.GetValue(m, static _ => new()).ReadyAt = now + 1;
        }
        if (knockedBack && playerHit && m.Hostile)
        {
            bool inflictRules = EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Inflict);
            if (inflictRules || GameEvents.Combat.Any)
            {
                var knockbackEvent = new ChargeEvent.Inflict("knockback", Melee: ownMeleeHit, Spell: spell)
                { Monster = m, MonsterId = targetId, Depth = TriggerDepth, WasNotChilledBefore = !chilledBeforeHit };
                if (inflictRules) EffectRules.Run(player, knockbackEvent);
                GameEvents.RaiseCombat(player, knockbackEvent);
            }
        }
        // "You gain Onslaught for 4 seconds on Hit" and "Gain Arcane Surge on Hit with Spells" (Honoured Berserker
        // and Flood tattoos): every player hit, the spells-only one gated by the hit's own spell flag.
        if (playerHit && context?.OnslaughtOnHitPossible != false)
            OnslaughtOnHitLocked(player, now, critical && (ownHit ?? playerHit)
                ? playerStats.GetValueOrDefault(Stat.OnslaughtOnCritDurationMs) : 0);
        if (playerHit && m.Hostile && m.Rarity == MonsterRarity.Unique)
        {
            player.RecentEvents.Record(StatConditions.HitUniqueEnemy, now);
            int surgeVsUnique = ActorScale.Saturate((long)Player(Stat.GainArcaneSurgeOnHitVsUniqueEnemyPctChance)
                + Skill(Stat.GainArcaneSurgeOnHitVsUniqueEnemyPctChance));
            if (surgeVsUnique > 0 && RandomRolls.Chance(surgeVsUnique, 100, random))
                GainArcaneSurgeLocked(player, now);
        }
        if (playerHit && spell && context?.ArcaneSurgeOnHitPossible != false)
            ArcaneSurgeOnSpellHitLocked(player, playerStats, now, random);
        // "on Critical Strike against Marked Unique Enemy" (Loyalty Tattoo of Rakiata).
        if (playerHit && critical) LoyaltyCritVsMarkedUniqueLocked(player, m, playerStats);
        if (playerHit && !spell && !secondaryHit && (sourceEffect < 0 || SkillsFor(player).IsAttack(sourceEffect)) && player.Summons.Fighters.Count > 0 && player.Summons.Fighters.Values.Any(g => g.Definition.Kind == "HolyRelic"))
            HolyRelicsOnHitLocked(player, targetId, m, now);
        if (playerHit && !spell && !secondaryHit && m.Hostile && skill?.GetValueOrDefault(Stat.GainVaalSoulOnHitCooldownMs) is int soulInterval and > 0
            && skill.GetValueOrDefault(Stat.PreventVaalSoulsOnHit) == 0)
            HarvestVaalSoulOnHitLocked(player, soulInterval, now, playerStats);
        int closeRangeFrenzy = owned && critical && m is { Hostile: true, EntranceGrace: false, Invulnerable: false }
            ? context?.CloseRangeCritFrenzyChance
                ?? Player(Stat.GainFrenzyChargeOnCriticalStrikeAtCloseRangePct) : 0;
        if (closeRangeFrenzy > 0 && InCloseRange(player, m, now) && RandomRolls.Chance(closeRangeFrenzy, 100, random))
            GainFromAttackAilmentLocked(player, true, ChargeType.Frenzy, Stat.GainFrenzyChargeOnCriticalStrikeAtCloseRangePct);
        // Use the hit's typed mitigation, including the target's armour at impact, for ailment thresholds.
        var taken = precomputedTaken ?? MonsterTakenComponents(m, mitigated, spell, now, new HitTakenRules(0, 0, false, Secondary: secondaryHit));
        if (critical) taken = taken.Scale(criticalMultiplier / 100.0);
        bool tinctureWeapon = !spell && !secondaryHit && Player(Stat.TinctureApplied) != 0;
        int frozenShock = context?.FrozenShockPossible != false && spell && m.Ailments.Magnitude(Kind.Freeze, now) > 0
            ? ActorScale.Saturate((long)Player(Stat.SpellChanceToShockFrozenEnemiesPct) +
                Skill(Stat.SpellChanceToShockFrozenEnemiesPct)) : 0;
        long criticalEffect = context is not null
            ? critical && !context.ElementalOverload ? context.CriticalAilmentEffectValue : 0
            : critical && Player(Stat.KeystoneElementalOverload) == 0
                ? (long)Player(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes)
                    + Skill(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) : 0;
        bool prismatic = false;
        if (playerAilmentOwned && context?.PrismaticPossible != false
            && (Player(Stat.PrismaticSkillsAlwaysInflictSapped) != 0 || Skill(Stat.PrismaticSkillsAlwaysInflictSapped) != 0
            || Player(Stat.PrismaticSkillsAlwaysScorch) != 0 || Skill(Stat.PrismaticSkillsAlwaysScorch) != 0
            || Player(Stat.PrismaticSkillsAlwaysInflictFrostburn) != 0 || Skill(Stat.PrismaticSkillsAlwaysInflictFrostburn) != 0))
        {
            int effect = sourceEffect >= 0 ? sourceEffect : sourceSkill != 0 ? SupportedSkill(player, sourceSkill).Effect : -1;
            prismatic = effect >= 0 && SkillsFor(player).EffectHasGemTag(effect, "random_element");
        }
        calc.PreCursed = preCursed;
        calc.WitherAgainstCursed = witherAgainstCursed;
        calc.CriticalEffect = criticalEffect;
        calc.ShockVsCursed = shockVsCursed;
        calc.LightningVsChilled = lightningVsChilled;
        calc.ColdVsShocked = coldVsShocked;
        calc.AllColdSkillDamageCanSap = allColdSkillDamageCanSap;
        calc.ExtraSapChance = extraSapChance;
        calc.TinctureWeapon = tinctureWeapon;
        calc.FrozenShock = frozenShock;
        if (context is null)
        {
            var galvanic = playerHit ? player.ProjectileRuntime?.GalvanicShockBonus() ?? default : default;
            calc.GalvanicChance = galvanic.Chance;
            calc.GalvanicDuration = galvanic.Duration;
        }
        else
        {
            calc.GalvanicChance = context.GalvanicChance;
            calc.GalvanicDuration = context.GalvanicDuration;
        }
        calc.Prismatic = prismatic;
        calc.PlayerAilmentOwned = playerAilmentOwned;
        Func<uint, int> attacker = calc.AttackerGet;
        Func<uint, int> targetGet = m.Effects.GetDelegate;
        double ailmentArea = ailmentAreaOverride ?? AilmentArea(playerGet, skillGet, spell);
        bool unshocked = owned && (context?.PlainElementalAilments != true || mitigated[DamageType.Lightning].Min > 0)
            && IsUnshockedLivingEnemy(m, now);
        var added = calc.Inflicted;
        added.Clear();
        bool coldTakenFromChill = context is not null ? context.ColdTakenFromChill
            : Player(Stat.KeystoneColdPurist) != 0
                || attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        double freezeDamageMultiplier = Math.Max(0, 1 + glacialFreezeMore / 100.0);
        uint ailmentThreshold = AilmentThresholdOf(m);
        if (context is { PlainElementalAilments: true } && maceChillDamage is null && projectileFreezeChance == 0)
            m.Ailments.InflictPlain(added, taken, critical, ailmentThreshold, now, random,
                freezeDamageMultiplier, context.HitRules, m.Effects, coldTakenFromChill,
                context.ChillSpread, context.FreezeSpread, context.ShockSpread,
                context.PlainFreezeChance, context.PlainShockChance, playerAilmentOwned ? player.Id : 0,
                playerAilmentOwned);
        else
            m.Ailments.InflictInto(added, taken, critical, ailmentThreshold, now, attacker, targetGet, random,
                ailmentArea, coldTakenFromChill: coldTakenFromChill,
                freezeDamageMultiplier: freezeDamageMultiplier,
                rules: context?.HitRules ?? MonsterHitAilmentRules(attacker), maceChillDamage: maceChillDamage,
                chillSpread: context?.ChillSpread, freezeSpread: context?.FreezeSpread,
                shockSpread: context?.ShockSpread, ownAilment: playerAilmentOwned);
        if (!spell && !secondaryHit && m.Hostile && !m.Dead && m.Life > 0 && !m.Invulnerable
            && Skill(Stat.LocalChillOnHitMsIfInOffHand) is > 0 and var chillMs
            && !MonsterElementalAilments.CannotInflict("chill", attacker)
            && m.Ailments.WithoutDamage(Kind.Chill, chillMs / 1000d, now, attacker, targetGet,
                ailmentArea, null, default(MonsterElementalAilments.ShockRules),
                attachment: null, ownAilment: playerAilmentOwned) is { } weaponChill)
            added.Add(weaponChill);
        // Scorch, Brittle and Sap (MonsterAlternateAilments): only from a source, after chill, freeze and shock's draws.
        var alternate = context?.AlternateAilmentsPossible == false && !m.Effects.AlternateWhenHitPossible
            ? NoAlternateAilments
            : AlternateAilmentsOnHitLocked(m, taken, critical, now, attacker, random, attack: !spell && !secondaryHit,
                source: playerAilmentOwned ? player.Id : 0, targetLookup: targetGet);
        if (owned && sharedSuffering)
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
        if (owned && context?.UniqueEffectsPossible != false)
        {
            uint corrosion = spell ? Stat.SpellsCorrosionOnHitPct : Stat.AttacksCorrosionOnHitPct;
            int chance = secondaryHit ? 0 : ActorScale.Saturate((long)Player(corrosion) + Skill(corrosion));
            if (chance > 0 && !spell && !defaultWeaponAttack && (sourceEffect < 0 || !SkillsFor(player).IsAttack(sourceEffect)))
                chance = 0;
            if (chance > 0 || critical && Player(Stat.InflictMalignantMadnessOnCriticalStrikePct) > 0)
                UniqueEffectsOnHit(player, m, playerStats, chance, critical, now, random);
        }
        if (playerAilmentOwned && alternate.Count != 0) GainHeraldHivePressureLocked(player, alternate.Count);
        if (playerHit && playerAilmentOwned && context?.UnboundFuryPossible != false)
            RecordUnboundFuryAilmentsLocked(player, added, alternate, now);
        if (playerHit)
        {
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
        foreach (var effect in added)
        {
            froze |= effect.Kind == Kind.Freeze;
            if (playerAilmentOwned) InflictedLocked(player, m, effect, countAsInflicted: true, playerStats: playerStats,
                recoverOnNewChill: owned && (context?.RecoverOnNewChillPossible ?? true), wasNotChilledBefore: !chilledBeforeHit,
                inflictRulesListens: context?.InflictRulesListening, chillCagePossible: context?.ChillCagePossible,
                ignitedOrChilledValue: context?.IgnitedOrChilledResistanceValue,
                shockedOrFrozenValue: context?.ShockedOrFrozenElementalTakenValue);
            if ((ownHit ?? playerHit) && effect.Kind == Kind.Chill && chillsCauseShattering)
                m.MarkSource(player.Id, "shatter_from_hit_chill", effect.Until);
            if (playerHit && effect.Kind == Kind.Freeze)
            {
                player.RecentEvents.Record(StatConditions.FrozeEnemy, now);
                if (m.Hostile)
                {
                    int freezePerSecond = context is null ? Player(Stat.PermanentDamagePlusPctPerSecondOfFreeze)
                        : context.FreezeDamageTakenPctPerSecond;
                    if (freezePerSecond > 0)
                        AccrueFreezeDamageTaken(m, player.Id, freezePerSecond, Math.Max(effect.From, now), effect.Until);
                    if (context is null) ApplyPolaricFrostOnFreezeLocked(player, m, now);
                    else if (context.PolaricFrostSeconds > 0) ApplyPolaricFrostOnFreezeLocked(m, now, context.PolaricFrostSeconds);
                    if (attackGains.FreezeEndurance)
                        GainFromAttackAilmentLocked(player, true, ChargeType.Endurance, EnduranceOnAttackFreeze);
                    int freezeGroundChance = context is null
                        ? Player(Stat.ChilledGroundOnFreezePctChanceFor3Seconds) : context.ChilledGroundOnFreezePct;
                    if (freezeGroundChance > 0 && RandomRolls.Chance(freezeGroundChance, 100, random))
                        CreateFreezeRewardGroundLocked(player, m, FlaskGrounds.Kind.ChilledGround, now, playerStats);
                }
            }
            else if (effect.Kind == Kind.Shock)
            {
                if (owned && playerAilmentOwned)
                {
                    player.RecentEvents.Record(StatConditions.ShockedEnemy, now);
                    if (unshocked) player.RecentEvents.RecordAmount(ShockedUnshockedEnemy, now);
                }
                if (owned && playerAilmentOwned && m.Hostile) ApplyShockManaLocked(player, playerStats, now);
                if (playerHit) player.ProjectileRuntime?.GalvanicOnShock(m, now);
                if (owned && stormrider > 0 && chilledBeforeHit)
                    OnShockEnemyLocked(player, m, stormrider, chilledBeforeHit, random);
                if (owned && m.Hostile && !m.Dead && m.Life > 0 && Player(Stat.ShocksReflectedToSelf) == 0
                    && Effect(Stat.EnemiesShockedByYourHitsAreDebilitated) > 0)
                    ApplyDebilitateLocked(player, targetId, m, now, effect.Until - now);
                if (playerHit && m.Hostile && !m.Dead && m.Life > 0
                    && Player(Stat.CreateHeraldOfThunderStormOnShockingEnemy) != 0)
                    ReservationShockLocked(player, now, sourceEffect);
            }
        }
        // A killing hit still inflicts its ailments: chill, freeze, shock and the alternates above, its poison below
        // (HitPoisonLocked), and the callers' ignite and bleed. The corpse keeps them, so they spread and count for
        // "enemies you kill while ignited/poisoned/bleeding".
        if (m.Dead || m.Life == 0)
        {
            CountKillingHitAilmentsLocked(m, now);
            if (!resolvesKill) return froze;
            if (owned) RecordKilledByCriticalStrike(m, critical);
            if (owned) GainInnervationLocked(player, m, skill, playerStats, now, sourceEffect);
            if (ownMeleeHit && m.Hostile
                && RandomRolls.Chance(Player(Stat.ChanceToCreateConsecratedGroundOnMeleeKillPct), 100, AreaRng(player)))
            {
                var at = m.Walk.Position(now);
                player.FlaskGrounds.Add(CreateOwnConsecratedGroundLocked(player, at, 14, now + 4, playerStats));
                PresentNearby(player);
            }
            int intimidate = Player(Stat.ChanceToIntimidateNearbyEnemiesOnMeleeKillPct);
            if (intimidate > 0 && (ownHit ?? playerHit) && !spell && !secondaryHit && !projectileDamage
                && sourceEffect >= 0 && SkillsFor(player).IsMelee(sourceEffect))
                FearsomeWarriorOnMeleeKillLocked(player, m, now, intimidate,
                    Player(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), random);
            if (playerHit && Player(Stat.ExplodeOnKillPctFireDamageToDeal) > 0
                && (spell || sourceSkill != 0 && SkillsFor(player).IsAttack(SupportedSkill(player, sourceSkill).Effect)))
                CaptureEquippedHitExplosionLocked(m, playerStats);
            if (!ShatterKilledLocked(player, targetId, m, playerStats, skill, now, random, owned, sourceEffect, chillsCauseShattering))
                ShockOnKillLocked(player, m, playerStats, now, playerAilmentOwned);
            HitPoisonLocked(player, targetId, m, mitigated, spell, critical, playerStats, skill, now, random, poison, poisonSkill,
                sourceEffect, sourceSkill, playerHit, owned, playerAilmentOwned, preCursed, needPreChill ? !chilledBeforeHit : null,
                context, playerGet, sourceTotem, secondaryHit: secondaryHit);
            return froze;
        }
        if (context?.SkillDecayPossible != false)
            ApplySkillDecayLocked(player, targetId, m, playerStats, skill, spell, now, decay);
        if (context?.GraspingVinesPossible != false && playerAilmentOwned && m.Hostile && !m.Invulnerable
            && Player(Stat.GraspingVinesOnHitWhileLifeFlaskActiveUpToX) is > 0 and var vineLimit
            && player.FlaskEffects.CategoriesAt(now).Life)
            AddMonsterVineLocked(MonsterVines, m, now, vineLimit);
        if (context?.TauntPossible != false)
        {
            long chanceToTaunt = (long)Player(Stat.ChanceToTauntOnHitPct) + Skill(Stat.ChanceToTauntOnHitPct);
            if (!secondaryHit && !spell && (defaultWeaponAttack || sourceEffect >= 0 && SkillsFor(player).IsAttack(sourceEffect)))
                chanceToTaunt += (long)Player(Stat.AttacksChanceToTauntOnHitPct) + Skill(Stat.AttacksChanceToTauntOnHitPct);
            if (projectileDamage)
                chanceToTaunt += (long)Player(Stat.TauntOnProjectileHitChancePct) + Skill(Stat.TauntOnProjectileHitChancePct);
            if ((ownHit ?? playerHit) && m.Hostile && !m.Invulnerable
                && RandomRolls.Chance(ActorScale.Saturate(chanceToTaunt), 100, random))
                ApplyPlayerTauntLocked(player, m, now, TauntSeconds(attacker));
        }
        bool needWither = context?.WitherPossible != false;
        bool needHitDebuffs = context?.HitDebuffsPossible != false;
        int fullWitherSeconds = needWither && !secondaryHit && playerAilmentOwned
            ? ActorScale.Saturate((long)Player(Stat.ApplyMaximumWitherForXsOnChaosSkillHit) + Skill(Stat.ApplyMaximumWitherForXsOnChaosSkillHit)) : 0;
        bool chaosSkill = false;
        if (needWither || needHitDebuffs)
        {
            int chaosEffect = (spell || fullWitherSeconds > 0) && (sourceEffect >= 0 || sourceSkill != 0)
                ? (sourceEffect >= 0 ? sourceEffect : SupportedSkill(player, sourceSkill).Effect) : -1;
            chaosSkill = chaosEffect >= 0 && SkillsFor(player).HasType(chaosEffect, "Chaos");
        }
        if (needHitDebuffs)
            HitDebuffsOnHitLocked(m, calc.ContactGet, spell, critical, now, random,
                targetWasFullLife: false, minionAttack: false, chaosSpell: spell && chaosSkill, secondaryHit: secondaryHit);
        else if (m.Hostile && !m.Dead && m.Life != 0 && context?.FullLifeMarkPossible != false)
            ConsumeFullLifeHitMark(m, now);
        // Retaliation Mastery: "Retaliation Skills Debilitate Enemies for 3 seconds on Hit".
        if (context?.RetaliationDebilitatePossible != false
            && Player(Stat.RetaliationSkillsDebilitateOnHitMs) is > 0 and int debilitateMs && (ownHit ?? playerHit)
            && m is { Hostile: true, Invulnerable: false } && (sourceEffect >= 0 || sourceSkill != 0)
            && SkillsFor(player).IsRetaliation(sourceEffect >= 0 ? sourceEffect : SupportedSkill(player, sourceSkill).Effect))
            ApplyDebilitateLocked(player, targetId, m, now, debilitateMs / 1000d);
        if ((ownHit ?? playerHit) && m.Hostile && !m.Invulnerable && m.Rarity is (MonsterRarity.Rare or MonsterRarity.Unique)
            && context?.RareAshPossible != false
            && RandomRolls.Chance(Player(Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy), 100, random))
        {
            CoverInAshLocked(m, now, now + 10 / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
        if (context?.BlindPossible != false)
        {
            if (blindChilled > 0 && chilledBeforeHit)
            {
                if (blind == default) blind = secondaryHit ? BlindHitInput.CaptureSecondary(playerStats, skill) : BlindHitInput.Capture(playerStats, skill);
                blind = blind with { GlobalChance = blind.GlobalChance + blindChilled };
            }
            InflictMonsterBlind(player, targetId, m, now, blind, spell, critical, random,
                ownerStats: owned && playerAilmentOwned ? playerStats : null);
        }
        if (context?.ExposurePossible != false)
        {
            int ExposureChance(uint name) => ActorScale.Saturate((long)Player(name) + Skill(name));
            var skillExposure = (Fire: ExposureChance(Stat.FireSkillChanceToInflictFireExposurePct),
                Cold: ExposureChance(Stat.ColdSkillChanceToInflictColdExposurePct),
                Lightning: ExposureChance(Stat.LightningSkillChanceToInflictLightningExposurePct));
            if (sourceEffect < 0 && sourceSkill == 0) skillExposure = default;
            else if (skillExposure != default)
            {
                var catalog = SkillsFor(player);
                int effect = sourceEffect >= 0 ? sourceEffect : SupportedSkill(player, sourceSkill).Effect;
                if (!catalog.HasType(effect, "Fire")) skillExposure.Fire = 0;
                if (!catalog.HasType(effect, "Cold")) skillExposure.Cold = 0;
                if (!catalog.HasType(effect, "Lightning")) skillExposure.Lightning = 0;
            }
            calc.CinderflameExposure = CinderflameExposure(m, Player(Stat.FireExposureOnHitMagnitudeVsMaxStacksResentmentDebuff), now);
            ExposureOnHitLocked(m, calc.ExposureGet,
                mitigated, now, AreaRng(player), dominantExposure, skillExposure);
        }
        if (needWither)
        {
            uint? witherSource = witherAttacker ?? (owned ? player.Id : (uint?)null);
            if (chaosSkill && fullWitherSeconds > 0)
                ApplyWitherStacksLocked(m, WitheredMaxStacks, WitherDurationSeconds(fullWitherSeconds, calc.WitherGet),
                    calc.WitherGet, now, witherSource, AreaRng(player), playerAilmentOwned, owned ? player : null);
            else
                WitherOnHitLocked(m, calc.WitherGet, now, AreaRng(player), witherSource, applyResistances: playerAilmentOwned, reflectTo: owned ? player : null);
        }
        if (playerHit && (context?.CorruptingFeverPossible ?? true))
            CorruptingFeverOnHitLocked(player, targetId, m, playerStats, now, random);
        if (!spell && (ownHit ?? playerHit) && sourceEffect >= 0 && IsViperStrike(SkillsFor(player).EffectId(sourceEffect)))
        {
            int stacks = m.Poisons.Stacks(now);
            if (stacks > 0)
            {
                const uint gain = Stat.ViperStrikeChanceToGainUnholyMightPctOnHitPerPoisonStackOnEnemy;
                int chance = (int)Math.Clamp(((long)Player(gain) + Skill(gain)) * stacks, 0, 100);
                if (RandomRolls.Chance(chance, 100, random)) GrantTimedUnholyMightLocked(player, now, 4);
            }
        }
        HitPoisonLocked(player, targetId, m, mitigated, spell, critical, playerStats, skill, now, random, poison, poisonSkill,
            sourceEffect, sourceSkill, playerHit, owned, playerAilmentOwned, preCursed, needPreChill ? !chilledBeforeHit : null,
            context, playerGet, sourceTotem, secondaryHit: secondaryHit);
        if (context?.FleePossible != false)
        {
            int fleeChance = MonsterFlee.Chance(spell || secondaryHit, playerGet, skillGet);
            if (owned && m.Bleeds.IgnitedAt(now))
                fleeChance = ActorScale.Saturate((long)fleeChance + Player(Stat.PctChanceToCauseBleedingEnemiesToFleeOnHit));
            if (context is null || context.MonsterWhenHitRulesPossible || m.HasProjectedMonsterRules)
                MonsterWhenHitRulesLocked(player, targetId, m, spell, critical, ownMeleeHit, now, secondary: secondaryHit);
            if (fleeChance > 0 && TryFleeFromHitLocked(player, m, hitOrigin ?? player.Walk.Position(now), fleeChance, now))
            {
                // Which hit made it run, and from what chance: the stat sources are not logged by the panel, and a fleeing
                // monster reads as broken AI (reported live 2026-11-23).
                Console.WriteLine($"[gateway] monster 0x{targetId:x} ({m.Label}) flees from a {(spell ? "spell" : "hit")} " +
                    $"0x{sourceSkill:x4}: {fleeChance}% chance, {m.Effects[Stat.MonsterChanceToNotFleePct]}% not to, to {m.FleeTo}");
            }
        }
        else if (context is null || context.MonsterWhenHitRulesPossible || m.HasProjectedMonsterRules)
            MonsterWhenHitRulesLocked(player, targetId, m, spell, critical, ownMeleeHit, now, secondary: secondaryHit);
        if (added.Count + alternate.Count == 0 || player.PlayerLife == 0) return froze;
        bool directReflect = (ownHit ?? playerHit) && context?.PlayerDirectReflectPossible != false
            && (Player(Stat.NonDamagingAilmentsReflectedToSelf) != 0
                || Player(Stat.ElementalAilmentsReflectedToSelf) != 0);
        int monsterReflectChance = m.Effects[Stat.ReflectNonDamagingAilmentsPctChance];
        if (directReflect || monsterReflectChance > 0 && RandomRolls.Chance(monsterReflectChance, 100, random))
        {
            // Scorch and Brittle stop no action, so they act on the player at once, even inside a sweep.
            ReflectAlternateAilmentsLocked(player, alternate, now, playerGet, random);
        }
        else
        {
            if (owned && alternate.Count > 0)
                ReflectAlternateAilmentsLocked(player, alternate, now, playerGet, random, individualOnly: true);
            if (context?.PlayerFilterReflectPossible == false || !FilterReflectedElementalAilments(added, playerStats, owned))
                return froze;
        }
        if (added.Count == 0) return froze;
        if (reflected is not null) reflected.AddRange(added);
        else ReflectAilmentsLocked(player, added, now, playerStats, random);
        return froze;
    }

    // A kill by a hit of the player's that does not go through AilmentsOnHitLocked: it shatters, or spreads what the
    // monster had. Before the hit's own ignite and poison reach the corpse.
    static void KilledByOwnHitLocked(Player player, uint id, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, double now, Random random, int sourceEffect)
    {
        if (!ShatterKilledLocked(player, id, m, playerStats, skill, now, random, owned: true, sourceEffect,
            playerStats.GetValueOrDefault(Stat.ChillsFromYourHitsCauseShattering) != 0))
            ShockOnKillLocked(player, m, playerStats, now, ownAilment: true);
    }

    /// <summary>The shatter decision of a killing hit (wiki Shatter, Freeze), for every hit that kills, before its ignite,
    /// bleed and poison: a non-unique monster killed while frozen, the killing hit's own freeze included, leaves no corpse,
    /// so nothing spreads from it and the kill's shock has nothing to land on. True when it shattered now.</summary>
    static bool ShatterKilledLocked(Player player, uint targetId, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, double now, Random random, bool owned, int sourceEffect,
        bool chillsCauseShattering)
    {
        if (m.Rarity == MonsterRarity.Unique) return false;
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint key) => skill?.GetValueOrDefault(key) ?? 0;
        bool shatterByState = Skill(Stat.ShatterOnKillingBlow) != 0
            || (Player(Stat.ShatterOnKillVsBleedingEnemies) != 0 || Skill(Stat.ShatterOnKillVsBleedingEnemies) != 0)
                && m.Bleeds.IgnitedAt(now)
            || (Player(Stat.ShatterOnKillVsPoisonedEnemies) != 0 || Skill(Stat.ShatterOnKillVsPoisonedEnemies) != 0)
                && m.Poisons.Stacks(now) > 0
            || owned && chillsCauseShattering
                && m.SourceMarked(player.Id, "shatter_from_hit_chill", now) && m.Ailments.Magnitude(Kind.Chill, now) > 0;
        if (!shatterByState && m.Ailments.Magnitude(Kind.Freeze, now) <= 0) return false;
        bool newlyShattered = !m.Ailments.Shattered;
        m.Ailments.Shatter();
        if (newlyShattered && owned && m.Hostile && sourceEffect >= 0
            && Player(Stat.GlacialHammerItemRarityOnShatteringEnemyPlusPct) is var rarity && rarity != 0
            && SkillsFor(player).EffectId(sourceEffect) is "GlacialHammer" or "GlacialHammerAltX" or "GlacialHammerAltY" or VaalGlacialHammerEffect)
            m.KilledWithItemRarityPct = ActorScale.Saturate((long)m.KilledWithItemRarityPct + rarity);
        if (newlyShattered && owned) CollectVaalSoulOnShatterLocked(player, targetId, m, now, playerStats, random);
        m.RuleAilments.Clear();
        if (owned) player.RecentEvents.Record(StatConditions.ShatteredEnemy, now);
        if (newlyShattered && owned && m.Hostile
            && RandomRolls.Chance(Player(Stat.ConsecrateGroundOnShatterPctChanceFor3Seconds), 100, random))
            CreateFreezeRewardGroundLocked(player, m, FlaskGrounds.Kind.ConsecratedGround, now, playerStats);
        return true;
    }

    // A hit's poison, a killing one's on the corpse it leaves included: a shattered monster has none.
    static void HitPoisonLocked(Player player, uint targetId, SpawnedMonster m, DamagePacket mitigated, bool spell, bool critical,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill, double now, Random random,
        MonsterPoisons.Settings poison, SkillPoisonStats poisonSkill, int sourceEffect, ushort sourceSkill, bool playerHit,
        bool owned, bool playerAilmentOwned, bool preCursed, bool? notChilledBefore, HitAilmentContext? context,
        Func<uint, int> playerGet, TotemState.Totem? sourceTotem = null, bool secondaryHit = false)
    {
        bool killingHit = m.Dead || m.Life == 0;
        if (killingHit && m.Ailments.Shattered) return;
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint key) => skill?.GetValueOrDefault(key) ?? 0;
        bool poisonPossible = poison.Seconds > 0 || poison.RecentDuration is not null;
        int poisonStacksBefore = poisonPossible ? m.Poisons.Stacks(now) : 0;
        if (poisonPossible)
        {
            bool poisonAgainstVines = poison.AllDamageAgainstVines is { } vineDamage
                && (critical ? vineDamage.CriticalMax : vineDamage.Max) > 0
                && HasMonsterGraspingVinesLocked(m, now, Player(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines));
            bool tinctureCanPoison = !spell && !secondaryHit && !poison.Secondary && Player(Stat.TinctureApplied) != 0
                && (Player(Stat.AllDamageWithTincturedWeaponsCanPoison) != 0 || Skill(Stat.AllDamageWithTincturedWeaponsCanPoison) != 0);
            bool all = poisonSkill.AllDamage || poison.AllDamageWithTriggeredSpell || poison.AllDamageWithWeapon
                || poisonAgainstVines || tinctureCanPoison
                || (context is { } pc ? pc.AllDamageCanPoison
                    : Player(Stat.AllDamageCanPoison) != 0 || Skill(Stat.AllDamageCanPoison) != 0);
            bool fire = all || (context is { } pcF ? pcF.FireDamageCanPoison
                : Player(Stat.BaseFireDamageCanPoison) != 0 || Skill(Stat.BaseFireDamageCanPoison) != 0);
            bool cold = all || (context is { } pcC ? pcC.ColdDamageCanPoison
                : Player(Stat.BaseColdDamageCanPoison) != 0 || Skill(Stat.BaseColdDamageCanPoison) != 0);
            bool lightning = all || (context is { } pcL ? pcL.LightningDamageCanPoison
                : Player(Stat.BaseLightningDamageCanPoison) != 0 || Skill(Stat.BaseLightningDamageCanPoison) != 0);
            poisonPossible = mitigated[DamageType.Physical].Min + mitigated[DamageType.Chaos].Min > 0
                || fire && mitigated[DamageType.Fire].Min > 0 || cold && mitigated[DamageType.Cold].Min > 0
                || lightning && mitigated[DamageType.Lightning].Min > 0;
        }
        if (poisonPossible)
        {
        double poisonUntilBefore = m.Poisons.Until;
        var effectivePoison = poison;
        if (effectivePoison.TargetConditions is null && !effectivePoison.TargetConditionsApplied
            && effectivePoison.Seconds > 0 && (effectivePoison.Max > 0 || effectivePoison.CriticalMax > 0))
        {
            double poisonScale = 1;
            long conditionalIncrease = poisonStacksBefore == 0
                ? (long)Player(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) + Skill(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) : 0;
            if (m.Bleeds.IgnitedAt(now))
                conditionalIncrease += (long)Player(Stat.PoisonDamagePlusPctVsBleedingEnemies) + Skill(Stat.PoisonDamagePlusPctVsBleedingEnemies);
            if (conditionalIncrease != 0)
            {
                long baseIncreased = 100L + Player(Stat.DamagePlusPct) + Skill(Stat.DamagePlusPct)
                    + Player(Stat.OnWeaponGlobalDamagePlusPct) + Skill(Stat.OnWeaponGlobalDamagePlusPct)
                    + Player(Stat.DamageOverTimePlusPct) + Skill(Stat.DamageOverTimePlusPct)
                    + Player(Stat.BaseAilmentDamagePlusPct) + Skill(Stat.BaseAilmentDamagePlusPct)
                    + Player(Stat.ChaosDamagePlusPct) + Skill(Stat.ChaosDamagePlusPct)
                    + Player(Stat.ChaosDamageOverTimePlusPct) + Skill(Stat.ChaosDamageOverTimePlusPct)
                    + Player(Stat.BasePoisonDamagePlusPct) + Skill(Stat.BasePoisonDamagePlusPct)
                    + (spell && !secondaryHit
                        ? (long)Player(Stat.DamageOverTimePlusPctWithSpells)
                            + Skill(Stat.DamageOverTimePlusPctWithSpells)
                        : 0)
                    + (!spell && !secondaryHit ? (long)Player(Stat.AttackAilmentDamagePlusPct) + Skill(Stat.AttackAilmentDamagePlusPct) : 0);
                if (baseIncreased > 0)
                    poisonScale *= Math.Max(0, (baseIncreased + conditionalIncrease) / (double)baseIncreased);
            }
            double nonCritScale = poisonScale, critScale = poisonScale;
            if (m.Bleeds.IgnitedAt(now) && Player(Stat.KeystoneAilmentCrit) == 0 && Skill(Stat.KeystoneAilmentCrit) == 0
                && (long)Player(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) + Skill(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) is long bleedMulti and not 0)
            {
                long baseMulti = 100L + Player(Stat.DotMultiplierPlus) + Skill(Stat.DotMultiplierPlus)
                    + Player(Stat.ChaosDotMultiplierPlus) + Skill(Stat.ChaosDotMultiplierPlus)
                    + Player(Stat.AilmentDotMultiplierPlus) + Skill(Stat.AilmentDotMultiplierPlus)
                    + Player(Stat.PoisonDotMultiplierPlus) + Skill(Stat.PoisonDotMultiplierPlus)
                    + (spell && !secondaryHit
                        ? (long)Player(Stat.DamageOverTimeMultiplierPlusWithSpells)
                            + Skill(Stat.DamageOverTimeMultiplierPlusWithSpells)
                            + Player(Stat.PoisonDotMultiplierPlusWithSpells)
                            + Skill(Stat.PoisonDotMultiplierPlusWithSpells)
                        : 0);
                long critBonus = Player(Stat.KeystoneElementalOverload) == 0 && Skill(Stat.KeystoneElementalOverload) == 0
                    ? (long)Player(Stat.CriticalAilmentDotMultiplierPlus) + Skill(Stat.CriticalAilmentDotMultiplierPlus)
                        + Player(Stat.CriticalPoisonDotMultiplierPlus) + Skill(Stat.CriticalPoisonDotMultiplierPlus) : 0;
                if (baseMulti > 0) nonCritScale *= Math.Max(0, (baseMulti + bleedMulti) / (double)baseMulti);
                if (baseMulti + critBonus > 0) critScale *= Math.Max(0, (baseMulti + critBonus + bleedMulti) / (double)(baseMulti + critBonus));
            }
            if (nonCritScale != 1 || critScale != 1)
                effectivePoison = effectivePoison.ScaleDamage(nonCritScale, critScale);
        }
        int firePoison = ActorScale.Saturate((long)Player(Stat.FireSkillsChanceToPoisonOnHitPct) + Skill(Stat.FireSkillsChanceToPoisonOnHitPct));
        int coldPoison = ActorScale.Saturate((long)Player(Stat.ColdSkillsChanceToPoisonOnHitPct) + Skill(Stat.ColdSkillsChanceToPoisonOnHitPct));
        int lightningPoison = ActorScale.Saturate((long)Player(Stat.LightningSkillsChanceToPoisonOnHitPct) + Skill(Stat.LightningSkillsChanceToPoisonOnHitPct));
        int elementalSkillPoison = 0;
        if (firePoison != 0 || coldPoison != 0 || lightningPoison != 0)
        {
            int effect = sourceEffect >= 0 ? sourceEffect : sourceSkill != 0 ? SupportedSkill(player, sourceSkill).Effect : -1;
            if (effect >= 0)
            {
                var catalog = SkillsFor(player);
                long sum = (firePoison != 0 && catalog.HasType(effect, "Fire") ? (long)firePoison : 0)
                    + (coldPoison != 0 && catalog.HasType(effect, "Cold") ? (long)coldPoison : 0)
                    + (lightningPoison != 0 && catalog.HasType(effect, "Lightning") ? (long)lightningPoison : 0);
                elementalSkillPoison = ActorScale.Saturate(sum);
            }
        }
        int reflectionCap = playerHit && Player(Stat.PoisonReflectedToSelf) != 0 ? 100
            : owned && sourceEffect >= 0
                && Player(Stat.TravelSkillsPoisonReflectedToSelfUpTo5Poisons) != 0
                && SkillsFor(player).IsTravel(sourceEffect) ? 5 : 0;
        List<double>? reflectedPoison = reflectionCap > 0 ? [] : null;
        if (TryPoisonOnHitLocked(player, m, mitigated, spell, critical, playerStats, skill, effectivePoison, now, random,
                poisonSkill, out double poisonDps, out double poisonSeconds, playerAilmentOwned, cursedBeforeHit: preCursed,
                elementalSkillChance: elementalSkillPoison, ownHit: owned, appliedPoisonDamage: reflectedPoison,
                 wasNotChilledBefore: notChilledBefore, killingHit: killingHit, targetId: targetId))
        {
            if (player.Reservations.Secondary && playerAilmentOwned && sourceEffect >= 0
                && SkillsFor(player).EffectId(sourceEffect) is { } poisonEffect
                && (IsHeraldAura(poisonEffect) || poisonEffect == "TempestShield"))
                ReservationPoisonLocked(player, now, allowSecondary: true);
            // The death was captured before this hit's poison landed (CaptureLethalStateLocked): count it in.
            if (killingHit) m.Poisons.RememberDeath(now);
            if (owned) AlchemistGroundOnAilmentLocked(player, m, DamageType.Chaos, now);
            if (m.Poisons.Stacks(now) > poisonStacksBefore || m.Poisons.Until > poisonUntilBefore)
                ShowPoisonBuff(player, targetId, m, PoisonBuffToShow(player, m, now));
            if (sourceTotem is { Ballista: true } && Player(Stat.PoisonReflectedToSelf) != 0)
                ReflectBallistaPoisonLocked(player, sourceTotem, now, poisonDps, poisonSeconds, m.Poisons.Stacks(now) - poisonStacksBefore);
            if (reflectedPoison is { Count: > 0 } && Player(Stat.CannotBePoisoned) == 0 && Player(Stat.ImmuneToPoison) == 0
                && MasteryMechanics.AllowsPlayerDamagingAilment(player, playerGet, now))
            {
                int accepted = reflectedPoison.Count;
                if (Player(Stat.CannotHaveMoreThan1DamagingAilment) != 0) accepted = Math.Min(accepted, 1);
                var victim = DamagingAilmentDefencesAt(player, now, playerGet);
                for (int i = 0; i < accepted && player.IncomingAilments.PoisonStacks(now) < reflectionCap; i++)
                    if (player.IncomingAilments.ApplyPoison(now, reflectedPoison[i], poisonSeconds, reflected: true, victim: victim)
                        && Player(Stat.PoisonReflectedToSelf) != 0)
                        ReservationPoisonLocked(player, now);
            }
        }
        }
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
                    e.Until - e.From, now, defences, random, reflected: true,
                    chillColdTaken: e.ColdTaken, chillLessDealt: e.LessDealt, chillOnShock: e.ChillOnShock,
                    shockSpread: e.Kind == Kind.Shock ? e.Spread : 0);
        }, playerStats, reflect: false);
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

    static List<(byte[] Packet, string Log)>? CollectAreaAilmentChangesLocked(Player player, double now, MonsterAiPlan? plan = null)
    {
        var activity = Activities.GetOrCreateValue(player.Area);
        activity.Refresh(player, now);
        ProliferateLocked(player, now, activity);
        List<(byte[] Packet, string Log)>? changes = null;
        if (ConvertedMonsters.TryGetValue(player.Area, out var converted) && converted.Count > 0)
        {
            Roster(player.Area).Changed.UnionWith(converted);
            ExpireConversionTrapsLocked(player, now, changes ??= []);
        }
        ProliferateIgnitesLocked(player, now, activity);
        TickBlockTarGroundsLocked(player, now);
        foreach (var (id, m) in activity.Presentation)
            ProcessMonsterAilmentLocked(player, id, m, now, ref changes, plan);
        return changes;
    }

    static void ProcessMonsterAilmentLocked(Player player, uint id, SpawnedMonster m, double now,
        ref List<(byte[] Packet, string Log)>? packets, MonsterAiPlan? plan)
    {
        if (m.TemporaryAllyUntil > 0 && (now >= m.TemporaryAllyUntil || m.Dead || m.Life == 0))
            EndConversionTrap(player, id, m, now, packets ??= []);
        if (BearTraps.TryGetValue(m, out _))
            BearTrapChangesLocked(player, id, m, now, packets ??= []);
        // A knockback or pull slide is presented before the ailment-idle skip: an idle monster still moves.
        if (m.KnockbackPending is (int kx, int ky))
        {
            m.KnockbackPending = null;
            string log = $"0x0f8 monster 0x{id:x} ({m.Label}) knocked back to ({kx}, {ky})";
            if (plan is null) (packets ??= []).Add((MonsterPositionCorrection(id, m, (kx, ky)), log));
            else (plan.Knockbacks ??= []).Add((id, m, (kx, ky), log));
        }
        if (m.SlidePending is (int sx, int sy, float slideSeconds, int slideGen))
        {
            m.SlidePending = null;
            if (!m.Dead && m.Life > 0
                && m.ActionGeneration == slideGen
                && m.KnockbackPending is null && m.NativeKnockbackPending is null)
            {
                string log = GameServer.Core.Diagnostics.ServerTrace.Packets
                    ? $"0x01ba monster 0x{id:x} ({m.Label}) pulled to ({sx}, {sy}) in {slideSeconds:0.000}s"
                    : "";
                if (plan is null) (packets ??= []).Add((InstanceProtocol.MoveTo(id, sx, sy, slideSeconds, InstanceProtocol.FollowTerrain), log));
                else (plan.Slides ??= []).Add((id, m, (sx, sy), slideSeconds, slideGen, log));
            }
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
        StepGroundHinderModifiersLocked(player.Area, m, now, groundHinder > 0);
        var (groundTar, groundOil) = ProjectileSession.GroundSlow(player.Area, m, now);
        int tarSlow = Math.Max(BlockTarSlowPct(player.Area, m, now), groundTar) + groundOil;
        bool elementalIdle = a.Idle && now >= m.ReceivedActionUntil;
        bool lifeMovement = MonsterLifeMovementPct(m) != 0;
        bool temporaryMove = m.Effects.MovementPct != m.Mods.Effects.MovementPct
            || MonsterSkills.BramblebackRunningPct(m, now) != 0;
        bool onslaught = m.TemporaryStats.ContainsKey(EnemyOnslaughtKey);
        if (elementalIdle && groundHinder == 0 && tarSlow == 0 && !onslaught && !TimedWalkDebuff(now, m) && SpiderHinder(m, now) == 0
            && vines == 1 && grasping == 1 && trap == 1 && snare == 1
            && m.Effects[Stat.ActionSpeedMinusPct] == 0 && m.Effects[Stat.ActionSpeedIsAtMost90Pct] == 0
            && GlimpseOfEternityActionSlowPct(m, now) == 0
            && a.WalkFactor == 1 && a.SentActionSpeed == 0 && !m.MaimedMovementShown && !lifeMovement && !temporaryMove && (!m.Hostile || !MinionCryGifts.TryGetValue(m, out _))) return;
        if (!elementalIdle) PresentMonsterElementalAilmentsLocked(player, id, a, now);
        // Only fall back to freeze: false when freeze actually stops the monster (factor == 0), so a frozen boss
        // clamped by BossMods.ActionFloor (e.g. 0.5) still syncs -50% VirtualActionSpeedPlusPct to the client.
        double actionWithFreeze = MonsterActionFactor(m, now, freeze: true);
        double action = actionWithFreeze > 0 ? actionWithFreeze : MonsterActionFactor(m, now, freeze: false);
        int speed = (int)Math.Round(100 * (action - 1));
        if (speed != a.SentActionSpeed && Stat.VirtualActionSpeedPlusPct is var key)
        {
            RetimeMonsterMeleeClockLocked(m, now, speed);
            MonsterSkills.RetimeTravel(m, now, speed);
            a.SentActionSpeed = speed;
            SetStats(player, id, [(key, speed)]);
        }
        var shockSpeeds = a.ShockSpeedModifiers(now);
        if (m.Attack?.Spell == true && shockSpeeds.Cast != 0) player.Area.SlowedAttackers.Add(id);
        SyncMonsterWalkLocked(player.Area, id, m, now, speed, vines, trap, snare, groundHinder,
            grasping, lifeMovement, temporaryMove, tarSlow);
    }

    static int MonsterGroundHinder(GameArea area, SpawnedMonster monster, double now) =>
        Math.Max(StormbindHinder(area, monster, now),
            Math.Max(VoidSphereHinder(area, monster, now), TornadoHinder(area, monster, now)));

    static void SyncMonsterWalkLocked(GameArea area, uint id, SpawnedMonster m, double now, int speed,
        double vines, double trap, double snare, int groundHinder, double grasping, bool lifeMovement, bool temporaryMove,
        int tarSlow = 0)
    {
        var a = m.Ailments;
        var (walk, movementPct) = MonsterWalkModifiers(m, now, speed, vines, trap, snare, groundHinder, grasping, tarSlow);
        int? chargePct = MonsterSkills.SyncChargeMovement(m, movementPct, walk, now);
        if (chargePct is null && walk != a.WalkFactor)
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
        }
        a.WalkFactor = walk;
        bool maimed = groundHinder != 0 || tarSlow != 0 || TimedWalkDebuff(now, m) || SpiderHinder(m, now) != 0 || a.ShockSpeedModifiers(now).Movement != 0
            || lifeMovement || temporaryMove || trap != 1 || snare != 1 || grasping != 1;
        bool maimShown = m.MaimedMovementShown;
        bool movementChanged = maimed
            ? !maimShown || movementPct != m.MaimedMovementShownPct
            : maimShown && movementPct != m.MaimedMovementShownPct;
        m.MaimedMovementShown = maimed;
        if (movementChanged)
        {
            m.MaimedMovementShownPct = movementPct;
            area.Stats.Set(id, Stat.MovementVelocityPlusPct, chargePct ?? movementPct);
        }
        else if (!m.MaimedMovementShown)
        {
            m.MaimedMovementShownPct = 0;
        }
    }

    static void PresentMonsterElementalAilmentsLocked(Player player, uint id, MonsterElementalAilments ailments, double now)
    {
        foreach (var (kind, removed, added, magnitude, source, spread, spreadOnly) in ailments.PresentWithSourceAndSpread(now))
        {
            if (removed is not null && added is null) player.Area.Buffs.ClearRow(id, (ushort)(kind + 1));
            if (added is null) continue;
            // The art of who inflicted it, not of whoever drives the area's tick; an inflicter who left keeps what it showed.
            var by = source == 0 ? player : AreaPlayer(player, source);
            if (!ailments.ShownVisuals.TryGetValue(kind, out var art) || art.Source != source || !spreadOnly && by is not null)
                art = ailments.ShownVisuals[kind] = (source, by is null ? null : AilmentArtVisual(by,
                    kind switch { Kind.Chill => "chill", Kind.Freeze => "freeze", _ => "shock" }));
            SetAilmentBuff(player, id, kind, magnitude, source, ailments.Remaining(kind, now), art.Visual, spread, ailments.ExpiryRate);
        }
    }

    static (double Factor, int Pct) MonsterWalkModifiers(SpawnedMonster m, double now, int actionSpeedPct, double vines,
        double trap, double snare, int groundHinder = 0, double grasping = 1, int tarSlow = 0, int extraMovementPct = 0)
    {
        // Maim changes movement only. Bear Trap's movement multiplier also enters the client's movement_velocity stat.
        bool speedFloored = m.Effects[Stat.MovementSpeedCannotBeReducedBelowBase] > 0;
        var movement = MaimedMovementFactor(m, now, groundHinder, tarSlow, extraMovementPct);
        int finalPct = movement.Pct;
        double lessMove = trap * snare * grasping * (now < m.CoveredInAshUntil ? .8 : 1) * (Enervated(m, now) ? .8 : 1);
        if (lessMove != 1 && !(speedFloored && lessMove < 1))
            finalPct = (int)Math.Round((100 + finalPct) * lessMove - 100);
        // Match the client's float32 walk speed by deriving both factors from the exact integer-rounded
        // VirtualActionSpeedPlusPct and MovementVelocityPlusPct stats published in 0x01b3.
        double clientAction = Math.Max(0, 1 + actionSpeedPct / 100.0);
        int clientBasePct = MonsterClientMovementPct(m.Mods.Effects, m.Mods.Effects.MovementPct);
        int clientFinalPct = MonsterClientMovementPct(m.Effects, finalPct);
        double movementFactor = lessMove == 0 && !speedFloored
            ? 0 : MonsterMovementRatio(m, clientBasePct, clientFinalPct);
        double walk = (speedFloored ? Math.Max(1, clientAction) : clientAction) * movementFactor;
        return (speedFloored ? walk : walk * vines, clientFinalPct);
    }

    internal static double MonsterMovementRatio(SpawnedMonster m, int fromPct, int toPct)
    {
        if (fromPct == toPct) return 1;
        double Movement(int pct) => m.Variety is { } variety
            ? MonsterSpeedRoll.Factor(m.SpeedRoll) * Math.Max(1, variety.MovementSpeed * (100 + pct) / 100.0)
            : Math.Max(.01, 1 + pct / 100.0);
        return Movement(toPct) / Movement(fromPct);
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
    // An elemental ailment's buff (its row is the kind's + 1): one per object, whoever caused it. A proliferating one
    // (spread: its radius in cells) goes as an aura source (AddBuff flags bit0), which makes the client draw the row's
    // BuffVisuals EPKFiles2, the Elemental Proliferation art (supports/aurafy/chilled, ice, light), in place of EPKFiles1.
    public static void SetAilmentBuff(Player player, uint id, Kind kind, int magnitude, uint source, double seconds = 0,
        ushort? visual = null) => SetAilmentBuff(player, id, kind, magnitude, source, seconds, visual, spread: 0);

    public static void SetAilmentBuff(Player player, uint id, Kind kind, int magnitude, uint source, double seconds,
        ushort? visual, int spread, double expiryRate = 1)
    {
        player.Area.Buffs.ClearRow(id, (ushort)(kind + 1));
        player.Area.Buffs.Set(id, new Buff((ushort)(kind + 1), source, U82: 0, Values: kind == Kind.Freeze ? null : [(uint)magnitude],
            U68: kind == Kind.Freeze && seconds > 0 ? Buff.Seconds(seconds) : null, Visual: spread > 0 ? AuraVisual(visual) : visual, AuraSource: spread > 0)
            { AuraRadius = AuraRadiusByte(spread), ExpiryRate = expiryRate });
    }

    /// <summary>A proliferation radius in cells as AddBuff's aura radius byte (1..255).</summary>
    internal static byte AuraRadiusByte(int cells) => (byte)Math.Clamp(cells, 1, byte.MaxValue);
    public static void AilmentsOnHitLocked(Player player, SpawnedMonster m, DamagePacket mitigated, bool spell,
        bool critical, int criticalMultiplier, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double now, Random random, List<MonsterElementalAilments.Effect>? reflected = null,
        MonsterPoisons.Settings poison = default, ushort sourceSkill = 0, (int X, int Y)? hitOrigin = null) =>
        AilmentsOnHitLocked(player, player.Area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, m)).Key, m,
            mitigated, spell, critical, criticalMultiplier, playerStats, skill, now, random, reflected, poison,
            sourceSkill, BlindHitInput.Capture(playerStats, skill), hitOrigin);

}

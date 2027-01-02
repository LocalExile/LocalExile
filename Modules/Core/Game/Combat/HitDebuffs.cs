using GameServer.Core.World;

// Intimidate and Unnerve from the player's hits (poedb Intimidate: "Intimidate Enemies for 4 seconds on Hit",
// "Intimidated enemies take 10% increased Attack Damage"; Grattus Signet: "Unnerved enemies take 10% increased Spell
// Damage"), Exposure and Withered. Each lasts from the hit that inflicts it, a later one restarting it;
// EnemyDebuffsTick shows the buff.
public static partial class Game
{
    static void FearsomeWarriorOnMeleeKillLocked(Player player, SpawnedMonster killed, double now, int chance,
        int stunDurationPct, Random random)
    {
        if (!killed.Hostile || !RandomRolls.Chance(chance, 100, random)) return;
        const int radius = 40; // Fearsome Warrior: within four metres of the melee kill.
        var at = killed.Walk.Position(now);
        var nearby = new List<EntityId>();
        player.Area.Grid.Near(at, radius, nearby);
        foreach (var id in nearby)
        {
            if (!player.Area.Monsters.TryGetValue(id.Value, out var monster) || !monster.Hostile
                || monster.Dead || monster.Life == 0 || monster.Invulnerable || Dist(monster.Walk.Position(now), at) > radius) continue;
            ApplyPlayerIntimidateLocked(player, monster, now, now + HitDebuffSeconds / monster.RecipientDebuffRate, stunDurationPct);
        }
    }

    static void IntimidateOnRuthlessHitLocked(SpawnedMonster monster, double ruthlessMore,
        IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        // Every native Ruthless Support level has a positive more multiplier on its Ruthless Blow.
        if (ruthlessMore <= 1 || playerStats.GetValueOrDefault(Stat.RuthlessHitsIntimidateEnemiesFor4Seconds) == 0
            || !monster.Hostile || monster.Dead || monster.Life == 0) return;
        ApplyIntimidateLocked(monster, now, now + HitDebuffSeconds / monster.RecipientDebuffRate,
            playerStats.GetValueOrDefault(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), playerStats.GetValueOrDefault);
    }

    public const double HitDebuffSeconds = 4;
    public const int HitDebuffTakenPct = 10;
    // BuffDefinitions intimidated and unnerved; neither is IsRecovery, so 0x1c1 carries no values.
    public const ushort IntimidatedBuffRow = 733, UnnervedBuffRow = 1412;
    // Crush (Awakened Brutality: "10% chance to Crush Enemies for 4 seconds on Hit"): its own buff, and 15% off the
    // monster's physical damage reduction for those 4 seconds.
    public const ushort CrushedBuffRow = 1600;
    public const double CrushSeconds = 4;
    public const int CrushReductionPct = 15;
    // Maim (Maim Support: "30% chance to Maim on Hit"; Maimed enemies have 30% reduced Movement Speed): its own
    // BuffDefinitions row and four seconds. The support's physical damage taken is a separate timed property; plain
    // Maim only changes movement.
    public const ushort MaimedBuffRow = 513;
    public const double MaimSeconds = 4;
    // Hinder ("X% chance to Hinder Enemies on Hit with Spells"; ReminderTextHinder: 4 seconds, 30% reduced Movement
    // Speed): the client's own BuffDefinitions row (505) and the walk factor MonsterAilments applies while it runs.
    internal const ushort HinderedBuffRow = 505;
    internal const double HinderSeconds = 4;
    // Covered in Ash (BuffDefinitions 807, cover_in_ash): 20% less Movement Speed and 20% increased Fire Damage taken.
    public const ushort CoveredInAshBuffRow = 807;
    public const int CoveredInAshFireTakenPct = 20;
    const ushort CoveredInFrostBuffRow = 1991;
    const int CoveredInFrostColdTakenPct = 20, CoveredInFrostCriticalPct = -50;
    static readonly uint[] CoveredInFrostBuffValues = [unchecked((uint)CoveredInFrostCriticalPct), CoveredInFrostColdTakenPct];

    /// <summary>Polaric Devastation: seconds to cover an enemy in Ash when igniting from an active ring in the left slot
    /// (<see cref="PlayerInventories.Ring1"/>), or Frost when freezing from an active ring in the right slot
    /// (<see cref="PlayerInventories.Ring2"/>).</summary>
    public static int PolaricRingDebuffSeconds(Player player, byte ringSlot, uint stat)
    {
        if (ItemsOf(player).Items(ringSlot) is not [var ring, ..] || IsInactive(player, ring.Id)) return 0;
        var mods = ItemsFor(player).Mods;
        var source = ring.Item;
        if (ReflectsOtherRing(source, mods))
        {
            byte otherSlot = ringSlot == PlayerInventories.Ring1 ? PlayerInventories.Ring2 : PlayerInventories.Ring1;
            if (ItemsOf(player).Items(otherSlot) is not [var other, ..] || IsInactive(player, other.Id)
                || ReflectsOtherRing(other.Item, mods))
                return 0;
            source = other.Item;
        }
        return ItemModStats.LocalValue(source, mods, stat);
    }

    public static bool ApplyPolaricAshOnIgniteLocked(Player player, SpawnedMonster m, double now)
    {
        if (m.Dead || m.Life == 0 || !m.Hostile) return false;
        // The ring's slot-bound line, or the non-local stat (the Reliquarian's Polaric Devastation): the longer one.
        int seconds = Math.Max(PolaricRingDebuffSeconds(player, PlayerInventories.Ring1,
            Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy),
            CharacterPlayerStats(player).GetValueOrDefault(Stat.CoverInAshForXSecondsWhenIgnitingEnemy));
        return ApplyPolaricAshOnIgniteLocked(m, now, seconds);
    }

    static bool ApplyPolaricAshOnIgniteLocked(SpawnedMonster m, double now, int seconds)
    {
        if (seconds <= 0 || m.Dead || m.Life == 0 || !m.Hostile) return false;
        CoverInAshLocked(m, now, now + seconds / m.RecipientDebuffRate);
        m.PresentationChanged?.Invoke();
        return true;
    }

    internal static int PolaricFrostSecondsOnFreeze(Player player, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        Math.Max(PolaricRingDebuffSeconds(player, PlayerInventories.Ring2,
                Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy),
            (playerStats ?? CharacterPlayerStats(player)).GetValueOrDefault(Stat.CoverInFrostForXSecondsWhenFreezingEnemy));

    public static bool ApplyPolaricFrostOnFreezeLocked(Player player, SpawnedMonster m, double now)
    {
        if (m.Dead || m.Life == 0 || !m.Hostile) return false;
        int seconds = PolaricFrostSecondsOnFreeze(player);
        return ApplyPolaricFrostOnFreezeLocked(m, now, seconds);
    }

    internal static bool ApplyPolaricFrostOnFreezeLocked(SpawnedMonster m, double now, int seconds)
    {
        if (seconds <= 0 || m.Dead || m.Life == 0 || !m.Hostile) return false;
        m.CoveredInFrostUntil = Math.Max(m.CoveredInFrostUntil, now + seconds / m.RecipientDebuffRate);
        m.PresentationChanged?.Invoke();
        return true;
    }

    sealed class TimedEnemyModifier
    {
        readonly List<(double From, double Until, int Percent, uint Source)> effects = [];
        double firstStart = double.PositiveInfinity, lastEnd = double.NegativeInfinity;

        public void Add(double from, double until, int percent, uint source = 0)
        {
            if (until <= from || percent <= 0) return;
            firstStart = Math.Min(firstStart, from);
            lastEnd = Math.Max(lastEnd, until);
            for (int i = 0; i < effects.Count; i++)
            {
                var effect = effects[i];
                if (effect.Source == source && effect.Percent == percent && effect.Until >= from && until >= effect.From)
                {
                    effects[i] = (Math.Min(effect.From, from), Math.Max(effect.Until, until), percent, source);
                    return;
                }
            }
            effects.Add((from, until, percent, source));
        }

        public TimedEnemyModifier Copy()
        {
            var copy = new TimedEnemyModifier();
            foreach (var effect in effects) copy.Add(effect.From, effect.Until, effect.Percent, effect.Source);
            return copy;
        }

        public void EndSource(uint? source, double now)
        {
            bool changed = false;
            for (int i = effects.Count - 1; i >= 0; i--)
            {
                var entry = effects[i];
                if (entry.Until <= now || source is uint id && entry.Source != id) continue;
                if (now <= entry.From) effects.RemoveAt(i);
                else effects[i] = (entry.From, now, entry.Percent, entry.Source);
                changed = true;
            }
            if (!changed) return;
            firstStart = double.PositiveInfinity;
            lastEnd = double.NegativeInfinity;
            for (int i = 0; i < effects.Count; i++)
            {
                var entry = effects[i];
                firstStart = Math.Min(firstStart, entry.From);
                lastEnd = Math.Max(lastEnd, entry.Until);
            }
        }

        public void Retime(double now, double oldRate, double rate)
        {
            for (int i = 0; i < effects.Count; i++)
            {
                var entry = effects[i];
                effects[i] = (entry.From, RecipientEffectTime.RetimedDeadline(entry.Until, now, oldRate, rate),
                    entry.Percent, entry.Source);
            }
            if (effects.Count > 0) lastEnd = effects.Max(effect => effect.Until);
        }

        public bool ActiveFrom(uint source, double at, MonsterElementalAilments? held = null)
        {
            if (at < firstStart || at >= lastEnd && held is null) return false;
            foreach (var effect in effects)
                if (effect.Source == source && effect.From <= at
                    && (at < effect.Until || held?.ShockHeldAt(source, effect.Until, at, spread: true) == true)) return true;
            return false;
        }

        public int Strongest(double at, MonsterElementalAilments? held = null)
        {
            if (at < firstStart || at >= lastEnd && held is null) return 0;
            int percent = 0;
            foreach (var effect in effects)
                if (effect.From <= at && (at < effect.Until || held?.ShockHeldAt(effect.Source, effect.Until, at, spread: true) == true))
                    percent = Math.Max(percent, effect.Percent);
            return percent;
        }

        public double ReducedTime(double from, double until, Func<double, double, double> time)
        {
            if (until <= from) return 0;
            if (effects.Count == 0) return time(from, until);
            var cuts = effects.SelectMany(effect => new[] { effect.From, effect.Until })
                .Where(cut => from < cut && cut < until).Append(from).Append(until).Distinct().Order().ToArray();
            double total = 0;
            for (int i = 1; i < cuts.Length; i++)
                total += time(cuts[i - 1], cuts[i]) * (1 - Math.Clamp(Strongest((cuts[i - 1] + cuts[i]) / 2), 0, 100) / 100d);
            return total;
        }

        public bool Overlaps(double from, double until) => from < until && from < lastEnd && until > firstStart;

        public void CollectChanges(double from, double until, ref List<double>? cuts)
        {
            if (!Overlaps(from, until)) return;
            foreach (var effect in effects)
            {
                if (effect.From > from && effect.From < until) (cuts ??= []).Add(effect.From);
                if (effect.Until > from && effect.Until < until) (cuts ??= []).Add(effect.Until);
            }
        }

        public double Average(double from, double until, Func<int, double> factor)
        {
            double total = 0, first = from;
            while (first < until)
            {
                double last = until;
                foreach (var effect in effects)
                {
                    if (effect.From > first) last = Math.Min(last, effect.From);
                    if (effect.Until > first) last = Math.Min(last, effect.Until);
                }
                total += (last - first) * factor(Strongest(first));
                first = last;
            }
            return total / (until - from);
        }

        public void ForgetEnded(double now)
        {
            if (firstStart > now) return;
            int keep = 0;
            for (int i = 0; i < effects.Count; i++)
                if (effects[i].Until > now) effects[keep++] = effects[i];
            if (keep == effects.Count) return;
            effects.RemoveRange(keep, effects.Count - keep);
            firstStart = double.PositiveInfinity;
            lastEnd = double.NegativeInfinity;
            foreach (var effect in effects)
            {
                firstStart = Math.Min(firstStart, effect.From);
                lastEnd = Math.Max(lastEnd, effect.Until);
            }
        }
    }

    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> IntimidateStunDurations = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> IntimidateAttackTaken = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> IntimidateDamageReduction = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> MaimDotTaken = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> StrongMaims = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> MaimCriticalChance = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> MaimCannotCrit = new();

    internal static int MaimCriticalChanceMore(SpawnedMonster monster, double now) =>
        monster.MaimedUntil > now && MaimCriticalChance.TryGetValue(monster, out var effect) ? effect.Strongest(now) : 0;

    static bool MaimPreventsCritical(SpawnedMonster monster, double now) =>
        monster.MaimedUntil > now && MaimCannotCrit.TryGetValue(monster, out var effect) && effect.Strongest(now) > 0;

    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> HinderRegeneration = new();
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> HinderChaosTaken = new();

    public static int HinderChaosDamageTakenPct(SpawnedMonster monster, double now)
    {
        if (CannotBeHindered(monster)) return 0;
        int pct = HinderChaosTaken.TryGetValue(monster, out var modifiers) ? modifiers.Strongest(now) : 0;
        if (monster.HasCurses) pct = Math.Max(pct, monster.Curses.HinderChaosDamageTaken(now));
        return Math.Max(pct, GroundHinderChaosTaken(monster, now));
    }

    static int GroundHinderChaosTaken(SpawnedMonster monster, double now)
    {
        if (monster.ActiveArea is not { } area || !monster.Hostile || monster.Dead || monster.WorldHidden) return 0;
        return Math.Max(StormbindHinderModifiers(area, monster, now).ChaosTaken,
            Math.Max(VoidSphereHinderModifiers(area, monster, now).ChaosTaken,
                TornadoHinderModifiers(area, monster, now).ChaosTaken));
    }

    static bool CannotBeHindered(SpawnedMonster monster) =>
        monster.Effects[Stat.YouCannotBeHindered] != 0 || monster.Effects[Stat.ImmuneToHinder] != 0;

    /// <summary>The life regeneration the monster's hinders take away: the recorded ones and those of its curses.</summary>
    static TimedEnemyModifier? HinderRegenerationOf(SpawnedMonster monster)
    {
        HinderRegeneration.TryGetValue(monster, out var recorded);
        if (monster.ExistingCurses is not { HinderReducesRegeneration: true } curses || CannotBeHindered(monster)) return recorded;
        var all = recorded?.Copy() ?? new TimedEnemyModifier();
        foreach (var (from, until, percent) in curses.HinderRegenerationPeriods()) all.Add(from, until, percent);
        return all;
    }

    /// <summary>A character's modifiers on the enemies he Hinders, as a placed source of Hinder took them when it was made.</summary>
    readonly record struct HinderModifiers(int RegenerationReduction, int ChaosTaken)
    {
        public static HinderModifiers Of(IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int>? skill = null) => new(
            Math.Clamp(-Sum(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct, caster, skill), 0, 100),
            Math.Max(0, Sum(Stat.HinderEnemyChaosDamageTakenPlusPct, caster, skill)));

        public HinderModifiers Strongest(HinderModifiers other) => new(
            Math.Max(RegenerationReduction, other.RegenerationReduction), Math.Max(ChaosTaken, other.ChaosTaken));

        static int Sum(uint stat, IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int>? skill) =>
            ActorScale.Saturate((long)caster.GetValueOrDefault(stat) + (skill?.GetValueOrDefault(stat) ?? 0));
    }

    // The Hinder of Stormbind's runes, a Void Sphere and a Tornado is on a monster while it stands there. Chaos damage
    // taken is queried live in GroundHinderChaosTaken; each monster step carries life regeneration reduction across
    // intervals and ends it once the monster is out.
    const uint GroundHinderSource = uint.MaxValue;
    const double GroundHinderHold = .25;

    static uint GrantedHinderSource(uint playerId) => uint.MaxValue - 1 - playerId;

    static void StepGroundHinderModifiersLocked(GameArea area, SpawnedMonster monster, double now, bool hindered)
    {
        int regeneration = hindered
            ? Math.Max(StormbindHinderModifiers(area, monster, now).RegenerationReduction,
                Math.Max(VoidSphereHinderModifiers(area, monster, now).RegenerationReduction,
                    TornadoHinderModifiers(area, monster, now).RegenerationReduction))
            : 0;
        HoldHinderRegenerationLocked(monster, now, GroundHinderHold, regeneration, GroundHinderSource);
    }

    static void HoldHinderRegenerationLocked(SpawnedMonster monster, double now, double hold, int regenerationReduction, uint source)
    {
        if (regenerationReduction <= 0 && !HinderRegeneration.TryGetValue(monster, out _)) return;
        var regeneration = HinderRegeneration.GetOrCreateValue(monster);
        regeneration.EndSource(source, now);
        regeneration.Add(now, now + hold, regenerationReduction, source);
    }

    /// <summary>The modifiers of a Hinder that lasts as long as its source is near: held until the next step, ended by a
    /// step that gives none.</summary>
    static void HoldHinderModifiersLocked(SpawnedMonster monster, double now, double hold, HinderModifiers modifiers, uint source)
    {
        HoldHinderRegenerationLocked(monster, now, hold, modifiers.RegenerationReduction, source);
        if (modifiers.ChaosTaken > 0 || HinderChaosTaken.TryGetValue(monster, out _))
        {
            var chaosTaken = HinderChaosTaken.GetOrCreateValue(monster);
            chaosTaken.ForgetEnded(now - 10);
            chaosTaken.EndSource(source, now);
            chaosTaken.Add(now, now + hold, modifiers.ChaosTaken, source);
        }
    }

    static void EndHinderModifiersLocked(SpawnedMonster monster, double now, uint source)
    {
        if (HinderRegeneration.TryGetValue(monster, out var regeneration)) regeneration.EndSource(source, now);
        if (HinderChaosTaken.TryGetValue(monster, out var chaosTaken))
        {
            chaosTaken.ForgetEnded(now - 10);
            chaosTaken.EndSource(source, now);
        }
    }

    // A grant to nearby enemies that Hinders (Singularity) is a temporary stat source with is_hindered and its own slow.
    const double GrantedHinderHold = 2 * GrantStepMs / 1000d;

    static bool Hinders(IReadOnlyDictionary<uint, int>? stats) => stats is not null && stats.GetValueOrDefault(Stat.IsHindered) != 0;

    static bool HasGrantedHinder(SpawnedMonster monster)
    {
        if (monster.TemporaryStats.Count == 0 || CannotBeHindered(monster)) return false;
        foreach (var stats in monster.TemporaryStats.Values)
            if (Hinders(stats)) return true;
        return false;
    }

    /// <summary>The slows of the granted Hinders on the monster, in %: the strongest one and their sum.</summary>
    static (int Strongest, int Sum) GrantedHinder(SpawnedMonster monster)
    {
        int strongest = 0, sum = 0;
        if (monster.Effects[Stat.IsHindered] == 0) return (0, 0);
        foreach (var stats in monster.TemporaryStats.Values)
        {
            if (!Hinders(stats)) continue;
            int slow = -stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
            strongest = Math.Max(strongest, slow);
            sum += slow;
        }
        if (strongest > 0)
            strongest = CannotBeHindered(monster) ? 0
                : Math.Clamp((int)Math.Round(strongest * Math.Max(0, 1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100);
        return (strongest, sum);
    }

    /// <summary>Advances and reads the Grasping Vines movement factor on a monster.</summary>
    public static double GraspingVinesWalkFactor(GameArea area, uint id, SpawnedMonster monster, double now) =>
        StepMonsterGraspingVinesLocked(area, id, monster, now);

    public static void RecordHinderChaosTakenLocked(SpawnedMonster monster, double now, double seconds, int chaosTakenPct)
    {
        if (chaosTakenPct <= 0 || seconds <= 0
            || monster.Effects[Stat.YouCannotBeHindered] != 0 || monster.Effects[Stat.ImmuneToHinder] != 0) return;
        var modifiers = HinderChaosTaken.GetOrCreateValue(monster);
        modifiers.ForgetEnded(now - 10);
        modifiers.Add(now, now + seconds, chaosTakenPct);
    }

    /// <summary>Applies block-triggered Unholy Might and shield-block Intimidate.</summary>
    public static bool ApplyOnBlockEffectsLocked(Player player, IReadOnlyDictionary<uint, int> stats,
        SpawnedMonster? attacker, double now, bool? holdingShield = null, Random? random = null)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        bool changed = false;
        int unholyPct = stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnBlockPct);
        if (unholyPct > 0 && RandomRolls.Chance(unholyPct, 100, random ?? AreaRng(player)))
        {
            int ms = stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnBlockMs);
            GrantTimedUnholyMightLocked(player, now, ms > 0 ? ms / 1000.0 : 3.0);
            changed = true;
        }
        if (stats.GetValueOrDefault(Stat.IntimidateEnemiesFor4SecondsOnBlockWhileHoldingAShield) != 0
            && attacker is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
            && (holdingShield ?? WeaponProfileFor(player, activeSet: true).Shield))
        {
            ApplyIntimidateLocked(attacker, now, now + HitDebuffSeconds / attacker.RecipientDebuffRate,
                stats.GetValueOrDefault(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), stats.GetValueOrDefault);
            changed = true;
        }
        return changed;
    }

    public static BlindHitInput WithWeaponHandBlind(BlindHitInput blind, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, bool offHandUsed)
    {
        if (!offHandUsed) return blind;
        long extra = (long)playerStats.GetValueOrDefault(Stat.BaseOffHandChanceToBlindOnHitPct)
            + (skillStats?.GetValueOrDefault(Stat.BaseOffHandChanceToBlindOnHitPct) ?? 0);
        return extra == 0 ? blind : blind with { AttackChance = blind.AttackChance + extra };
    }

    public static IReadOnlyDictionary<uint, int>? WithWeaponHandDebuffStats(IReadOnlyDictionary<uint, int>? skill,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? weapon,
        bool offHand = false, IReadOnlyDictionary<uint, int>? otherWeapon = null, string? weaponClass = null)
    {
        var merged = WithWeaponAilmentStats(skill, weapon, offHand, otherWeapon);
        // Mace Mastery: "Crush Enemies on hit with Maces and Sceptres".
        if (weaponClass is not null && playerStats.GetValueOrDefault(Stat.HitsFromMacesAndSceptresCrushEnemies) != 0
            && MasteryMechanics.IsMaceOrSceptre(weaponClass, weapon))
        {
            var crush = merged is null ? new Dictionary<uint, int>() : new Dictionary<uint, int>(merged);
            crush[Stat.ChanceToCrushOnHitPct] = 100;
            merged = crush;
        }
        bool usesMainHand = !offHand || otherWeapon is not null;
        if (!usesMainHand) return merged;
        int mainMaim = playerStats.GetValueOrDefault(Stat.BaseMainHandMaimOnHitPct);
        if (mainMaim == 0) return merged;
        var hit = merged is null ? new Dictionary<uint, int>() : new Dictionary<uint, int>(merged);
        hit[Stat.LocalMaimOnHitPct] = ActorScale.Saturate((long)hit.GetValueOrDefault(Stat.LocalMaimOnHitPct) + mainMaim);
        return hit;
    }

    static volatile bool AnyIntimidateStunDurations;

    internal static int IntimidateStunDuration(SpawnedMonster monster, double now) =>
        AnyIntimidateStunDurations && IntimidateStunDurations.TryGetValue(monster, out var modifiers)
            ? modifiers.Strongest(now) : 0;

    /// <summary>Whether a hit intimidates and unnerves: chance_to_intimidate_on_hit_% (and attacks_intimidate_on_hit_%
    /// for an attack), chance_to_unnerve_on_hit_% (and chance_to_unnerve_on_hit_with_spells_% for a spell), and Grattus
    /// Signet's crits: spells_inflict_intimidate_on_crit, attacks_inflict_unnerve_on_crit.</summary>
    public static (bool Intimidate, bool Unnerve) HitDebuffRolls(Func<uint, int> get, bool spell, bool critical, Random random) =>
        HitDebuffRolls(get, spell, critical, random, secondaryHit: false);

    internal static (bool Intimidate, bool Unnerve) HitDebuffRolls(Func<uint, int> get, bool spell, bool critical, Random random, bool secondaryHit)
    {
        bool attack = !spell && !secondaryHit;
        bool intimidate = spell && critical && get(Stat.SpellsInflictIntimidateOnCrit) != 0
            || RandomRolls.Chance(ActorScale.Saturate((long)get(Stat.ChanceToIntimidateOnHitPct)
                + (attack ? (long)get(Stat.AttacksIntimidateOnHitPct) + get(Stat.LocalChanceToIntimidateOnHitPct) : 0)), 100, random);
        bool unnerve = attack && critical && get(Stat.AttacksInflictUnnerveOnCrit) != 0
            || RandomRolls.Chance(get(Stat.ChanceToUnnerveOnHitPct) + (spell ? get(Stat.ChanceToUnnerveOnHitWithSpellsPct) : 0), 100, random);
        return (intimidate, unnerve);
    }

    /// <summary>Whether a hit blinds: global_chance_to_blind_on_hit_% (the Blind support's 10%), attacks_chance_to_blind_on_hit_%
    /// (plus local_chance_to_blind_on_hit_% on the weapon) for an attack and %_chance_to_blind_on_critical_strike on a
    /// critical strike, one roll for their sum.</summary>
    public static bool BlindRoll(Func<uint, int> get, bool spell, bool critical, Random random) =>
        RandomRolls.Chance(ActorScale.Saturate((long)get(Stat.GlobalChanceToBlindOnHitPct)
            + (spell ? get(Stat.SpellsChanceToBlindOnHitPct) : (long)get(Stat.AttacksChanceToBlindOnHitPct) + get(Stat.LocalChanceToBlindOnHitPct))
            + (critical ? get(Stat.PctChanceToBlindOnCriticalStrike) : 0)), 100, random);

    /// <summary>A Blind's duration: 4 s base (poedb Blind), with blind_duration_+%.</summary>
    public static double BlindSeconds(Func<uint, int> get) =>
        HitDebuffSeconds * Math.Max(0, 1 + get(Stat.BlindDurationPlusPct) / 100.0);

    static IReadOnlyDictionary<uint, int>? WithWeaponAilmentStats(IReadOnlyDictionary<uint, int>? skill,
        IReadOnlyDictionary<uint, int>? weapon, bool offHand = false, IReadOnlyDictionary<uint, int>? otherWeapon = null)
    {
        if (weapon is null && otherWeapon is null) return skill;
        int guaranteed = (weapon?.GetValueOrDefault(Stat.LocalMaimOnHit) ?? 0)
            | (otherWeapon?.GetValueOrDefault(Stat.LocalMaimOnHit) ?? 0);
        int chance = ActorScale.Saturate((long)(weapon?.GetValueOrDefault(Stat.LocalMaimOnHitPct) ?? 0)
            + (otherWeapon?.GetValueOrDefault(Stat.LocalMaimOnHitPct) ?? 0));
        int critGuaranteed = (weapon?.GetValueOrDefault(Stat.CauseMaimOnCriticalStrikeAttack) ?? 0)
            | (otherWeapon?.GetValueOrDefault(Stat.CauseMaimOnCriticalStrikeAttack) ?? 0);
        int chillMs = (offHand ? weapon : otherWeapon)?.GetValueOrDefault(Stat.LocalChillOnHitMsIfInOffHand) ?? 0;
        int mainPhasing = (offHand ? otherWeapon : weapon)?.GetValueOrDefault(Stat.LocalChanceToGainPhasingOnHitPct) ?? 0;
        int offPhasing = (offHand ? weapon : otherWeapon)?.GetValueOrDefault(Stat.LocalChanceToGainPhasingOnHitPct) ?? 0;
        int witherPoisonMin = Math.Max(weapon?.GetValueOrDefault(Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons) ?? 0,
            otherWeapon?.GetValueOrDefault(Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons) ?? 0);
        int alwaysAilments = Math.Max(weapon?.GetValueOrDefault(Stat.LocalHitsAlwaysInflictElementalAilments) ?? 0,
            otherWeapon?.GetValueOrDefault(Stat.LocalHitsAlwaysInflictElementalAilments) ?? 0);
        int intimidate = ActorScale.Saturate((long)(weapon?.GetValueOrDefault(Stat.LocalChanceToIntimidateOnHitPct) ?? 0)
            + (otherWeapon?.GetValueOrDefault(Stat.LocalChanceToIntimidateOnHitPct) ?? 0));
        int shockAsThough = Math.Max(weapon?.GetValueOrDefault(Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal) ?? 0,
            otherWeapon?.GetValueOrDefault(Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal) ?? 0);
        int freezeAsThough = Math.Max(weapon?.GetValueOrDefault(Stat.LocalHitsWithThisWeaponFreezeAsThoughDamagePlusPctFinal) ?? 0,
            otherWeapon?.GetValueOrDefault(Stat.LocalHitsWithThisWeaponFreezeAsThoughDamagePlusPctFinal) ?? 0);
        bool hallows = (weapon?.GetValueOrDefault(Stat.LocalInflictHallowingFlameOnHit) ?? 0) != 0
            || (otherWeapon?.GetValueOrDefault(Stat.LocalInflictHallowingFlameOnHit) ?? 0) != 0;
        if (guaranteed == 0 && chance == 0 && critGuaranteed == 0 && chillMs <= 0 && witherPoisonMin <= 0
            && mainPhasing <= 0 && offPhasing <= 0 && alwaysAilments == 0 && shockAsThough == 0 && freezeAsThough == 0
            && intimidate == 0 && !hallows) return skill;
        Dictionary<uint, int> hit = skill is null ? new() : new(skill);
        if (guaranteed != 0) hit[Stat.LocalMaimOnHit] = guaranteed;
        if (chance != 0) hit[Stat.LocalMaimOnHitPct] = chance;
        if (critGuaranteed != 0) hit[Stat.CauseMaimOnCriticalStrikeAttack] = critGuaranteed;
        if (chillMs > 0) hit[Stat.LocalChillOnHitMsIfInOffHand] = chillMs;
        if (mainPhasing > 0) hit[Stat.MainHandChanceToGainPhasingOnHitPct] = mainPhasing;
        if (offPhasing > 0) hit[Stat.OffHandChanceToGainPhasingOnHitPct] = offPhasing;
        if (witherPoisonMin > 0) hit[Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons] = witherPoisonMin;
        if (alwaysAilments != 0) hit[Stat.LocalHitsAlwaysInflictElementalAilments] = alwaysAilments;
        if (intimidate != 0) hit[Stat.LocalChanceToIntimidateOnHitPct] = intimidate;
        if (hallows) hit[Stat.LocalInflictHallowingFlameOnHit] = 1;
        if (shockAsThough != 0) hit[Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal] = shockAsThough;
        if (freezeAsThough != 0) hit[Stat.LocalHitsWithThisWeaponFreezeAsThoughDamagePlusPctFinal] = freezeAsThough;
        return hit;
    }

    // A hit that landed on a living hostile monster, in the area's frame. <paramref name="random"/> belongs to the
    // hit so projectile draws stay in order; others pass AreaRng(player).
    public static void HitDebuffsOnHitLocked(SpawnedMonster m, Func<uint, int> get, bool spell, bool critical, double now,
        Random random) => HitDebuffsOnHitLocked(m, get, spell, critical, now, random, targetWasFullLife: false);

    public static void HitDebuffsOnHitLocked(SpawnedMonster m, Func<uint, int> get, bool spell, bool critical, double now,
        Random random, bool targetWasFullLife) =>
        HitDebuffsOnHitLocked(m, get, spell, critical, now, random, targetWasFullLife, minionAttack: false);

    internal static void HitDebuffsOnHitLocked(SpawnedMonster m, Func<uint, int> get, bool spell, bool critical, double now,
        Random random, bool targetWasFullLife, bool minionAttack, bool chaosSpell = false, bool secondaryHit = false)
    {
        if (m.Hostile) ApplyContactDebuffsLocked(m, get, spell, critical, now, random, targetWasFullLife, minionAttack, chaosSpell, secondaryHit: secondaryHit);
    }

    /// <summary>The debuffs the effect rules' "debuff" can put on the monster of a hit.</summary>
    public static bool NamedDebuff(string debuff) => debuff is "intimidated" or "unnerved" or "crushed" or "hindered"
        or "maimed" or "blinded" or "withered" or "fire_exposure" or "cold_exposure" or "lightning_exposure" or "covered_in_ash"
        or "covered_in_frost";

    /// <summary>What the effect rules' "debuff" does to the monster of a hit: one of the debuffs below, from
    /// <paramref name="now"/>, a later one restarting it.</summary>
    public static bool ApplyNamedDebuffLocked(Player player, SpawnedMonster m, uint id, string debuff, double seconds, double amount,
        double now, Func<uint, int> get) =>
        ApplyNamedDebuffLocked(player, m, id, debuff, seconds, amount, now, get, CombatActors.Self);

    internal static bool ApplyNamedDebuffLocked(Player player, SpawnedMonster m, uint id, string debuff, double seconds, double amount,
        double now, Func<uint, int> get, string who)
    {
        if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable
            || m.EntranceGrace || BanditChoices.IsProtectedLeader(player, m)) return true;
        switch (debuff)
        {
            case "intimidated": ApplyIntimidateLocked(m, now, now + seconds / m.RecipientDebuffRate, get(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), get); break;
            case "unnerved": m.UnnervedUntil = Math.Max(m.UnnervedUntil, now + seconds / m.RecipientDebuffRate); break;
            case "crushed": m.CrushedUntil = Math.Max(m.CrushedUntil, now + seconds / m.RecipientDebuffRate); break;
            case "hindered":
                ApplyHinderLocked(m, now, regeneration: get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct),
                    seconds: seconds, chaosTaken: get(Stat.HinderEnemyChaosDamageTakenPlusPct));
                break;
            case "covered_in_ash": CoverInAshLocked(m, now, now + seconds / m.RecipientDebuffRate); break;
            case "covered_in_frost": m.CoveredInFrostUntil = Math.Max(m.CoveredInFrostUntil, now + seconds / m.RecipientDebuffRate); break;
            case "maimed":
                TryApplyMaimLocked(m, 100, Math.Max(0, get(Stat.SupportMaimedEnemiesPhysicalDamageTakenPlusPct)), now, AreaRng(player),
                    dotTaken: get(Stat.EnemiesYouMaimHaveDamageTakenOverTimePlusPct), seconds: seconds, get: get);
                return true;
            case "blinded":
                if (id != 0) InflictMonsterBlind(player, id, m, now,
                    (100, get(Stat.BlindEffectPlusPct), seconds * Math.Max(0, 1 + get(Stat.BlindDurationPlusPct) / 100.0)),
                    random: null, ownerStats: who == CombatActors.Self ? PlayerStatValues(player) : null);
                return true;
            case "withered":
                double baseSeconds = get(Stat.SupportWitheredBaseDurationMs) is > 0 and var ms ? ms / 1000.0 : seconds;
                uint? source = who == CombatActors.Self ? player.Id : null;
                bool applyResistances = who is CombatActors.Self or CombatActors.Totem or CombatActors.Trap or CombatActors.Mine;
                ApplyWitherStacksLocked(m, 1, WitherDurationSeconds(baseSeconds, get), get, now, source, null, applyResistances,
                    reflectTo: who == CombatActors.Self ? player : null);
                return true;
            case "fire_exposure" or "cold_exposure" or "lightning_exposure":
                int element = debuff[0] switch { 'f' => 0, 'c' => 1, _ => 2 };
                if (m.Mods.Effects[Stat.ImmuneToExposure] > 0 || amount >= 0) return true;
                if (InflictedExposure(get, ExposureTypes[element], (int)Math.Round(amount)) is < 0 and var magnitude)
                    Expose(m, element, magnitude, now, seconds);
                return true;
            default: return false;
        }
        m.PresentationChanged?.Invoke();
        return true;
    }

    static void ApplyContactDebuffsLocked(SpawnedMonster m, Func<uint, int> get, bool spell, bool critical, double now,
        Random random, bool targetWasFullLife = false, bool minionAttack = false, bool chaosSpell = false, bool hostileSource = false,
        bool secondaryHit = false)
    {
        if (m.Dead || m.Life == 0) return;
        bool fullLife = targetWasFullLife || ConsumeFullLifeHitMark(m, now);
        if (fullLife && get(Stat.PermanentlyIntimidateEnemiesYouHitOnFullLife) != 0)
            ApplyIntimidateLocked(m, now, double.PositiveInfinity, get(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), get);
        if (fullLife && get(Stat.CrushOnHitMsVsFullLifeEnemies) is > 0 and var crushMs)
        {
            m.CrushedUntil = Math.Max(m.CrushedUntil, now + crushMs / 1000.0 / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
        if (m.Rarity is (GameServer.Core.Protocol.Instance.MonsterRarity.Rare or GameServer.Core.Protocol.Instance.MonsterRarity.Unique)
            && RandomRolls.Chance(get(Stat.ApplyCoveredInAshToAttackerOnHitPctVsRareOrUniqueEnemy), 100, random))
        {
            CoverInAshLocked(m, now, now + 10.0 / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
        bool attack = !spell && !secondaryHit;
        var (intimidate, unnerve) = HitDebuffRolls(get, spell, critical, random, secondaryHit);
        if (intimidate)
            ApplyIntimidateLocked(m, now, now + HitDebuffSeconds / m.RecipientDebuffRate, get(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), get);
        if (unnerve) { m.UnnervedUntil = Math.Max(m.UnnervedUntil, now + HitDebuffSeconds / m.RecipientDebuffRate); m.PresentationChanged?.Invoke(); }
        if (RandomRolls.Chance(get(Stat.ChanceToCrushOnHitPct), 100, random))
            { m.CrushedUntil = Math.Max(m.CrushedUntil, now + CrushSeconds / m.RecipientDebuffRate); m.PresentationChanged?.Invoke(); }
        int maim = get(Stat.GlobalMaimOnHit) != 0
            || attack && (get(Stat.LocalMaimOnHit) != 0 || critical && get(Stat.CauseMaimOnCriticalStrikeAttack) != 0) ? 100
            : ActorScale.Saturate((long)get(Stat.MaimOnHitPct)
                + (attack ? (long)get(Stat.LocalMaimOnHitPct) + (minionAttack ? get(Stat.MinionMaimOnHitPct) : 0)
                    + (critical ? get(Stat.MaimOnCritPctWithAttacks) : 0)
                    + (m.Poisons.Stacks(now) > 0 ? get(Stat.MaimOnHitPctVsPoisonedEnemies) : 0) : 0));
        TryApplyMaimLocked(m, maim, Math.Max(0, get(Stat.SupportMaimedEnemiesPhysicalDamageTakenPlusPct)),
            now, random, get(Stat.EnemiesYouMaimHaveDamageTakenOverTimePlusPct), get: get);
        int spellHinder = spell ? ActorScale.Saturate((long)get(Stat.SpellsChanceToHinderOnHitPct)
            + (chaosSpell ? get(Stat.ChaosSkillChanceToHinderOnHitPct) : 0)) : 0;
        if (spellHinder > 0 && RandomRolls.Chance(spellHinder, 100, random))
            ApplyHinderLocked(m, now, regeneration: get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct),
                chaosTaken: get(Stat.HinderEnemyChaosDamageTakenPlusPct));
        int graspingVines = get(Stat.AddXGraspingVinesOnHit);
        for (int i = 0; i < graspingVines; i++)
            AddMonsterGraspingVineLocked(m, now);
        CoverInAshOnHitLocked(m, get(Stat.CoverInAshOnHitPct), now, random, hostileSource);
        if (!m.Invulnerable && (get(Stat.CoverInFrostOnHit) != 0
            || RandomRolls.Chance(get(Stat.CoverInFrostOnHitPct), 100, random)))
        {
            m.CoveredInFrostUntil = Math.Max(m.CoveredInFrostUntil, now + HitDebuffSeconds / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
    }

    static int BurningAshChance(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int chance = stats.GetValueOrDefault(Stat.CoverInAshOnHitPctWhileYouAreBurning);
        return chance > 0 && PlayerBurningAt(player, now) ? chance : 0;
    }

    static void CoverInAshOnHitLocked(SpawnedMonster m, int chance, double now, Random random, bool hostileSource = false)
    {
        if (m.Hostile != hostileSource && !m.Invulnerable && RandomRolls.Chance(chance, 100, random))
        {
            CoverInAshLocked(m, now, now + HitDebuffSeconds / m.RecipientDebuffRate);
            m.PresentationChanged?.Invoke();
        }
    }

    static void ApplyPlayerIntimidateLocked(Player player, SpawnedMonster monster, double now, double until, int stunDurationPct) =>
        ApplyIntimidateLocked(monster, now, until, stunDurationPct, PlayerStatValues(player).GetValueOrDefault);

    public static void ApplyIntimidateLocked(SpawnedMonster monster, double now, double until, int stunDurationPct, Func<uint, int> get)
    {
        monster.IntimidatedUntil = Math.Max(monster.IntimidatedUntil, until);
        AddTimedEnemyModifier(IntimidateStunDurations, monster, now, until, stunDurationPct);
        AnyIntimidateStunDurations = true;
        bool gaze = get(Stat.AbyssalGazeMeleeAbyssJewelsNeeded) is > 0 and var needed
            && get(Stat.NumberOfMeleeAbyssJewels) >= needed;
        int taken = get(Stat.IntimidateYouApplyCausesAttackDamageTakenPlusPct)
            + (gaze ? get(Stat.AbyssalGazeIntimidateYouApplyCausesAttackDamageTakenPlusPctIfEnoughMeleeAbyssJewels) : 0);
        int dealt = get(Stat.IntimidateYouApplyCausesDamagePlusPctFinal)
            + (gaze ? get(Stat.AbyssalGazeIntimidateYouApplyCausesDamagePlusPctFinalIfEnoughMeleeAbyssJewels) : 0);
        AddTimedEnemyModifier(IntimidateAttackTaken, monster, now, until, taken);
        AddTimedEnemyModifier(IntimidateDamageReduction, monster, now, until, -Math.Max(-100, dealt));
        monster.PresentationChanged?.Invoke();
    }

    // Only the unelapsed part changes speed. Keep side effects and source-specific stacks on the same clock.
    static void RetimeContactDebuffs(Player player, uint id, SpawnedMonster m, double now, double oldRate, double rate)
    {
        double End(double until) => RecipientEffectTime.RetimedDeadline(until, now, oldRate, rate);
        void Retime(RuleTable<SpawnedMonster, TimedEnemyModifier> table)
        {
            if (table.TryGetValue(m, out var modifiers)) modifiers.Retime(now, oldRate, rate);
        }
        foreach (var blind in TimedBlindsFromArea(player, m)) blind.Retime(now, oldRate, rate);
        if (m.RampageBlindUntil > now)
        {
            m.RampageBlindUntil = End(m.RampageBlindUntil);
            foreach (var owner in AreaPlayers(player))
                if (ReferenceEquals(owner.Area, player.Area) && owner.StandingRampageWorld is { } world
                    && world.Blinds.TryGetValue(id, out var blind))
                    world.Blinds[id] = (End(blind.Until), blind.Buff);
        }
        Retime(IntimidateStunDurations);
        Retime(IntimidateAttackTaken);
        Retime(IntimidateDamageReduction);
        m.UnnervedUntil = End(m.UnnervedUntil);
        m.CrushedUntil = End(m.CrushedUntil);
        m.MaimedUntil = End(m.MaimedUntil);
        m.MaimedPhysicalTakenUntil = End(m.MaimedPhysicalTakenUntil);
        Retime(MaimDotTaken);
        Retime(StrongMaims);
        Retime(MaimCriticalChance);
        Retime(MaimCannotCrit);
        m.HinderedUntil = End(m.HinderedUntil);
        m.TotemHinderedUntil = End(m.TotemHinderedUntil);
        m.AbyssalHinderedUntil = End(m.AbyssalHinderedUntil);
        if (m.WitherHinders is { } hinders)
            for (int i = 0; i < hinders.Count; i++)
                hinders[i] = (End(hinders[i].Until), hinders[i].Pct);
        Retime(HinderRegeneration);
        Retime(HinderChaosTaken);
        Retime(AshTaken);
        if (m.DebilitatedUntil > now)
        {
            m.DebilitatedUntil = End(m.DebilitatedUntil);
            if (m.DebilitateSource != 0)
                player.Area.Buffs.Set(id, BuffRows.Spec(DebilitateBuffRow, m.DebilitateSource, DebilitateStats, m.DebilitatedUntil - now));
        }
        if (m.Exposures.Count != 0)
        {
            foreach (var key in m.Exposures.Keys) m.Exposures[key] = End(m.Exposures[key]);
            for (int i = 0; i < ExposureTypes.Length; i++) m.ExposureUntil[i] = End(m.ExposureUntil[i]);
        }
        if (WitherExpiryFloors.TryGetValue(m, out var floor) && floor.Until > now)
            WitherExpiryFloors.AddOrUpdate(m, new(End(floor.Until)));
        if (m.Withered.Count > 0)
        {
            var resistances = CurrentWitherResistances(m);
            for (int i = 0; i < m.Withered.Count; i++)
            {
                var stack = m.Withered[i];
                stack.Until = End(stack.Until);
                m.Withered[i] = stack;
                if (resistances is not null) resistances[i] = resistances[i] with { Stack = stack };
            }
        }
        m.PresentationChanged?.Invoke();
    }

    static void AddTimedEnemyModifier(RuleTable<SpawnedMonster, TimedEnemyModifier> table, SpawnedMonster monster,
        double now, double until, int magnitude)
    {
        if (magnitude <= 0) return;
        var modifiers = table.GetOrCreateValue(monster);
        modifiers.ForgetEnded(now);
        modifiers.Add(now, until, magnitude);
    }

    static double IntimidateOutgoingFactor(SpawnedMonster monster, double now) =>
        monster.IntimidatedUntil > now && IntimidateDamageReduction.TryGetValue(monster, out var effect)
            ? 1 - effect.Strongest(now) / 100d : 1;

    public static void ApplyHinderLocked(SpawnedMonster monster, double now, bool fromTotem = false, int regeneration = 0,
        double seconds = HinderSeconds, int chaosTaken = 0)
    {
        if (monster.Effects[Stat.YouCannotBeHindered] != 0 || monster.Effects[Stat.ImmuneToHinder] != 0 || seconds <= 0) return;
        seconds /= monster.RecipientDebuffRate;
        double until = now + seconds;
        if (fromTotem) monster.TotemHinderedUntil = Math.Max(monster.TotemHinderedUntil, until);
        else monster.HinderedUntil = Math.Max(monster.HinderedUntil, until);
        RecordHinderRegeneration(monster, now, until, regeneration);
        if (chaosTaken > 0)
            RecordHinderChaosTakenLocked(monster, now, seconds, chaosTaken);
        monster.PresentationChanged?.Invoke();
    }

    static void RecordHinderRegeneration(SpawnedMonster monster, double now, double until, int regeneration)
    {
        if (regeneration < 0)
            HinderRegeneration.GetOrCreateValue(monster).Add(now, until, -Math.Max(-100, regeneration));
    }

    /// <summary>The shared Maim application for a surviving hostile hit. RandomRolls.Chance returns false without drawing
    /// when the chance is at most zero, and true without drawing when it is at least the scale.</summary>
    public static bool TryMaimOnHitLocked(SpawnedMonster m, int chance, int physicalTaken, double now, Random random) =>
        TryMaimOnHitLocked(m, chance, physicalTaken, now, random, 0);

    public static bool TryMaimOnHitLocked(SpawnedMonster m, int chance, int physicalTaken, double now, Random random,
        int dotTaken) => m.Hostile && TryApplyMaimLocked(m, chance, physicalTaken, now, random, dotTaken);

    static bool TryMaimOnHitLocked(SpawnedMonster m, int chance, int physicalTaken, double now, Random random,
        Func<uint, int> get) => m.Hostile && TryApplyMaimLocked(m, chance, physicalTaken, now, random,
            get(Stat.EnemiesYouMaimHaveDamageTakenOverTimePlusPct), get: get);

    /// <summary>Whether the player avoids an incoming Maim (immune_to_maim or Garukhan's avoid_maim_%_chance).</summary>
    public static bool PlayerAvoidsMaim(Func<uint, int> get, Random random) =>
        get(Stat.ImmuneToMaim) != 0 || RandomRolls.Chance(get(Stat.AvoidMaimPctChance), 100, random);

    static bool TryApplyMaimLocked(SpawnedMonster m, int chance, int physicalTaken, double now, Random random, int dotTaken = 0,
        double seconds = MaimSeconds, Func<uint, int>? get = null)
    {
        if (m.Dead || m.Life == 0) return false;
        if (m.Effects[Stat.ImmuneToMaim] != 0 || RandomRolls.Chance(m.Effects[Stat.AvoidMaimPctChance], 100, random))
            return false;
        if (!RandomRolls.Chance(chance, 100, random)) return false;
        seconds /= m.RecipientDebuffRate;
        // Settle elapsed bleed damage at its Rupture deadlines using the target's previous Maim.
        if ((physicalTaken > 0 || dotTaken > 0) && m.Bleeds.Burning) SettleBleeding(m, now);
        if (dotTaken > 0)
        {
            // A delayed DoT can still settle a time before this hit. Keep the monster's accepted windows
            // until it dies, and skip integration for intervals that cannot overlap any of them.
            var modifiers = MaimDotTaken.GetOrCreateValue(m);
            modifiers.Add(now, now + seconds, dotTaken);
        }
        double until = now + seconds;
        m.MaimedUntil = Math.Max(m.MaimedUntil, until);
        if (get is not null)
        {
            int maimEffect = get(Stat.MaimEffectPlusPct);
            int scaledSlow = (int)Math.Truncate(30 * Math.Max(0, 100L + maimEffect) / 100d);
            if (scaledSlow > 30)
            {
                var maims = StrongMaims.GetOrCreateValue(m);
                maims.ForgetEnded(now);
                maims.Add(now, until, scaledSlow);
            }
            bool gaze = get(Stat.AbyssalGazeRangedAbyssJewelsNeeded) is > 0 and var needed
                && get(Stat.NumberOfRangedAbyssJewels) >= needed;
            int crit = get(Stat.MaimYouApplyCausesEnemyCriticalStrikeChancePlusPctFinalAgainstSelf)
                + (gaze ? get(Stat.AbyssalGazeMaimYouApplyCausesEnemyCriticalStrikeChancePlusPctFinalAgainstSelfIfEnoughRangedAbyssJewels) : 0);
            AddTimedEnemyModifier(MaimCriticalChance, m, now, until, crit);
            if (get(Stat.MaimYouApplyCausesCannotDealCriticalStrikes) != 0
                || gaze && get(Stat.AbyssalGazeMaimYouApplyCausesCannotDealCriticalStrikesIfEnoughRangedAbyssJewels) != 0)
                AddTimedEnemyModifier(MaimCannotCrit, m, now, until, 1);
        }
        m.PresentationChanged?.Invoke();
        physicalTaken = Math.Max(0, physicalTaken);
        if (physicalTaken > 0 && (physicalTaken >= m.MaimedPhysicalTakenPct || m.MaimedPhysicalTakenUntil <= now))
        {
            m.MaimedPhysicalTakenPct = physicalTaken;
            m.MaimedPhysicalTakenUntil = now + seconds;
        }
        return true;
    }

    /// <summary>Whether a timed movement debuff is running, so an otherwise idle monster still needs its walk factor
    /// recomputed (the ailment-idle skip must not starve Maim, Hinder or Covered in Ash).</summary>
    const ushort DebilitateBuffRow = 1583;
    const int DebilitateDamagePct = -10, DebilitateMovementPct = -20;
    static readonly IReadOnlyDictionary<uint, int> DebilitateStats = new Dictionary<uint, int>
    {
        [Stat.DebilitateDamagePlusPctFinal] = DebilitateDamagePct,
        [Stat.DebilitateMovementSpeedPlusPctFinal] = DebilitateMovementPct,
    };

    // BuffDefinitions "infested" grants no stats; how fast it drains flask charges is not in the client's tables.
    static readonly IReadOnlyDictionary<uint, int> NoDebuffStats = new Dictionary<uint, int>();

    internal static IReadOnlyList<MonsterDebuffSpec> MonsterSkillHitDebuffs(Func<uint, int> get)
    {
        List<MonsterDebuffSpec>? debuffs = null;
        if (get(Stat.DebilitateOnHitMs) is > 0 and var milliseconds)
            (debuffs ??= []).Add(new(DebilitateBuffRow, DebilitateStats, milliseconds / 1000d));
        // Every client skill that names infest_on_hit_chance_% has 100.
        if (get(Stat.InfestOnHitChancePct) >= 100 && get(Stat.InfestOnHitDurationMs) is > 0 and var infest
            && BuffRows.Find("infested") is > 0 and var infested)
            (debuffs ??= []).Add(new(infested, NoDebuffStats, infest / 1000d));
        return debuffs is null ? [] : debuffs;
    }

    static void ApplyPunishmentOnHitLocked(Player player, SpawnedMonster monster, double now)
    {
        if (!monster.HasCurses || monster.Curses[Stat.DebilitateSelfForXMillisecondsOnHit] <= 0
            || monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }) return;
        monster.Curses.Expire(now, rewardSouls: true);
        GrantHexSoulsLocked(player, monster, now);
        int milliseconds = HitCurseStat(monster, Stat.DebilitateSelfForXMillisecondsOnHit, now);
        if (milliseconds > 0)
            ApplyDebilitateLocked(player, monster.ObjectId, monster, now, milliseconds / 1000d);
    }

    static void ApplyDebilitateLocked(Player player, uint id, SpawnedMonster monster, double now, double seconds, uint? caster = null)
    {
        double until = now + seconds / monster.RecipientDebuffRate;
        if (until <= monster.DebilitatedUntil) return;
        if (monster.DebilitateSource != 0)
            player.Area.Buffs.Clear(id, DebilitateBuffRow, monster.DebilitateSource);
        monster.DebilitateSource = caster ?? player.Id;
        monster.DebilitatedUntil = until;
        player.Area.Buffs.Set(id, BuffRows.Spec(DebilitateBuffRow, monster.DebilitateSource, DebilitateStats, until - now));
        monster.PresentationChanged?.Invoke();
    }

    static void StepDebilitateLocked(Player player, uint id, SpawnedMonster monster, double now)
    {
        if (monster.DebilitateSource == 0 || monster.Hostile && !monster.Dead && monster.Life > 0
            && now < monster.DebilitatedUntil) return;
        player.Area.Buffs.Clear(id, DebilitateBuffRow, monster.DebilitateSource);
        monster.DebilitateSource = 0;
        monster.DebilitatedUntil = double.NegativeInfinity;
    }

    public static void ApplyAbyssalHinderLocked(SpawnedMonster monster, double now, double seconds, int slow)
    {
        if (slow <= 0 || seconds <= 0 || monster.Effects[Stat.YouCannotBeHindered] != 0
            || monster.Effects[Stat.ImmuneToHinder] != 0) return;
        double until = now + seconds / monster.RecipientDebuffRate;
        if (monster.AbyssalHinderedUntil > now && monster.AbyssalHinderPct > slow && monster.AbyssalHinderedUntil >= until) return;
        monster.AbyssalHinderPct = monster.AbyssalHinderedUntil > now && monster.AbyssalHinderedUntil > until
            ? Math.Max(monster.AbyssalHinderPct, slow) : slow;
        monster.AbyssalHinderedUntil = Math.Max(monster.AbyssalHinderedUntil, until);
        monster.PresentationChanged?.Invoke();
    }

    internal static bool TimedWalkDebuff(double now, SpawnedMonster m) => EnemyMaimed(m, now) || m.HinderedUntil > now
        || m.TotemHinderedUntil > now || m.AbyssalHinderedUntil > now || m.CoveredInAshUntil > now || HasNearbyAsh(m) || m.DebilitatedUntil > now
        || Enervated(m, now) || WitherHinder(m, now) > 0 || BlightHinder(m, now).Slow > 0 || m.Effects[Stat.IsHindered] != 0;

    // The visible buff combines a timed debuff and a nearby aura. Keep their intervals
    // separate so leaving the aura or clearing the buff cannot change an unpaid burn.
    static readonly RuleTable<SpawnedMonster, TimedEnemyModifier> AshTaken = new();

    static void CoverInAshLocked(SpawnedMonster m, double now, double until)
    {
        if (until <= m.CoveredInAshUntil) return;
        var ash = AshTaken.GetOrCreateValue(m);
        ash.ForgetEnded(now - 10);
        ash.Add(now, until, CoveredInAshFireTakenPct);
        m.CoveredInAshUntil = until;
    }

    /// <summary>The increased fire damage Covered in Ash applies at <paramref name="now"/> (20% while active, 0 otherwise).</summary>
    public static int CoveredInAshFireTaken(SpawnedMonster m, double now) =>
        AshTaken.TryGetValue(m, out var ash) ? ash.Strongest(now)
            : m.CoveredInAshUntil > now || HasNearbyAsh(m) ? CoveredInAshFireTakenPct : 0;

    /// <summary>The physical damage reduction Crush takes away from a monster at <paramref name="now"/> (15% while
    /// crushed, 0 otherwise); without a time Crush does not count.</summary>
    public static int CrushReduction(SpawnedMonster m, double now) => m.CrushedUntil > now
        || m.PlayerAuras.Count > 0 && m.PlayerAuras.Keys.Any(key => key.Definition == CrushedBuffRow) ? CrushReductionPct : 0;

    /// <summary>The increased physical damage a maimed monster takes from its actual support at <paramref name="now"/>;
    /// plain Maim gives 0.</summary>
    public static int MaimedPhysicalTaken(SpawnedMonster m, double now) =>
        m.MaimedUntil > now && m.MaimedPhysicalTakenUntil > now ? m.MaimedPhysicalTakenPct : 0;

    // Exposure (poedb Exposure): an unspecified value "defaults to -10% to the affected resistance", a duration "defaults to
    // 4 seconds", and "only the highest Exposure of the element applies". BuffDefinitions Fire, Cold and Lightning
    // Exposure (reduced_*_resistance_from_skill); none is IsRecovery, so 0x1c1 carries no values.
    public const int DefaultExposure = -10;
    public const double ExposureSeconds = 4;
    public static readonly DamageType[] ExposureTypes = [DamageType.Fire, DamageType.Cold, DamageType.Lightning];
    public static readonly ushort[] ExposureBuffRows = [1268, 1269, 1270];
    // Elemental Equilibrium (poedb: "Exposure inflicted this way applies -25% to Resistances").
    public const int ElementalEquilibriumExposure = -25;

    /// <summary>The Exposure of one element a hit inflicts, 0 for none. {element}_exposure_on_hit_magnitude always
    /// inflicts its own; inflict_all_exposure_on_hit, base_inflict_{element}_exposure_on_hit_%_chance and, for a hit with
    /// that damage, chance_to_inflict_{element}_exposure_on_hit_with_{element}_damage_% inflict the default -10%. The
    /// stronger one counts (<see cref="InflictedExposure"/>).</summary>
    public static int ExposureRoll(Func<uint, int> get, DamageType type, bool withType, Random random) =>
        ExposureRoll(get, type, withType, random, 0);

    static int ExposureRoll(Func<uint, int> get, DamageType type, bool withType, Random random, int skillChance)
    {
        // Each hit checks all three elements, even with no elemental damage. Custom callers can
        // still name other damage types, whose server-only keys are resolved on the original reads.
        var (chanceKey, damageKey, magnitudeKey) = type switch
        {
            DamageType.Fire => (Stat.BaseInflictFireExposureOnHitPctChance,
                Stat.ChanceToInflictFireExposureOnHitWithFireDamagePct, Stat.FireExposureOnHitMagnitude),
            DamageType.Cold => (Stat.BaseInflictColdExposureOnHitPctChance,
                Stat.ChanceToInflictColdExposureOnHitWithColdDamagePct, Stat.ColdExposureOnHitMagnitude),
            DamageType.Lightning => (Stat.BaseInflictLightningExposureOnHitPctChance,
                Stat.ChanceToInflictLightningExposureOnHitWithLightningDamagePct, Stat.LightningExposureOnHitMagnitude),
            _ => default,
        };
        string? e = chanceKey == 0 ? type.ToString().ToLowerInvariant() : null;
        int chance = ActorScale.Saturate((long)get(e is null ? chanceKey : Stat.Of($"base_inflict_{e}_exposure_on_hit_%_chance"))
            + skillChance + (withType ? get(e is null ? damageKey : Stat.Of($"chance_to_inflict_{e}_exposure_on_hit_with_{e}_damage_%")) : 0));
        bool rolled = get(Stat.InflictAllExposureOnHit) != 0 || RandomRolls.Chance(chance, 100, random);
        int magnitude = Math.Min(rolled ? DefaultExposure : 0,
            get(e is null ? magnitudeKey : Stat.Of($"{e}_exposure_on_hit_magnitude")));
        return magnitude >= 0 ? 0 : InflictedExposure(get, type, magnitude);
    }

    /// <summary>The player's Exposure of this base magnitude as he inflicts it: plus the extra stats, at least
    /// exposure_you_inflict_has_minimum_resistance_%, none with cannot_inflict_exposure.</summary>
    public static int InflictedExposure(Func<uint, int> get, DamageType type, int magnitude)
    {
        if (get(Stat.CannotInflictExposure) != 0) return 0;
        string e = type.ToString().ToLowerInvariant();
        magnitude += get(Stat.Of($"{e}_exposure_you_inflict_applies_extra_{e}_resistance_+%"))
            + get(Stat.ExposureYouInflictAppliesExtraPctToAffectedResistance);
        int minimum = get(Stat.ExposureYouInflictHasMinimumResistancePct);
        return Math.Min(0, minimum < 0 ? Math.Min(magnitude, minimum) : magnitude);
    }

    // A hit that landed on a living monster, in the area's frame: each element's Exposure for 4 s, a later one of the
    // same magnitude restarting it. Then Elemental Equilibrium (poedb: "Hits that deal Elemental Damage remove Exposure to
    // those Elements and inflict Exposure to other Elements"), after the hit's own Exposure as in PoB, for 4 s too:
    // Exposure's default duration, as the keystone names none.
    public static void ExposureOnHitLocked(SpawnedMonster m, Func<uint, int> get, DamagePacket mitigated, double now, Random random) =>
        ExposureOnHitLocked(m, get, mitigated, now, random, null);

    static void ExposureOnHitLocked(SpawnedMonster m, Func<uint, int> get, DamagePacket mitigated, double now, Random random,
        int? dominantElement, (int Fire, int Cold, int Lightning) skill = default, bool recordPlayerEvent = true)
    {
        if (m.Effects[Stat.ImmuneToExposure] > 0) return;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            var type = ExposureTypes[i];
            int chance = type switch { DamageType.Fire => skill.Fire, DamageType.Cold => skill.Cold, _ => skill.Lightning };
            if (ExposureRoll(get, type, mitigated[type].Max > 0, random, chance) is < 0 and var magnitude)
                Expose(m, i, magnitude, now, recordPlayerEvent: recordPlayerEvent);
        }
        int strongestExposure = get(Stat.PurgeExposeResistPctMatchingHighestElementDamage);
        if (strongestExposure < 0)
        {
            int index = dominantElement ?? HighestElementalDamageTaken(m, mitigated, now);
            if (index >= 0 && InflictedExposure(get, ExposureTypes[index], strongestExposure) is < 0 and var magnitude)
            {
                int basis = get(Stat.BaseSecondarySkillEffectDuration);
                double seconds = basis > 0 ? SkillDurationModifiers.Seconds(basis, get, _ => 0, SkillDurationModifiers.Kinds.Secondary)
                    : ExposureSeconds;
                if (seconds > 0) Expose(m, index, magnitude, now, seconds, recordPlayerEvent: recordPlayerEvent);
            }
        }
        bool anyElementalDamage = false;
        for (int i = 0; i < ExposureTypes.Length; i++)
            if (mitigated[ExposureTypes[i]].Max > 0) { anyElementalDamage = true; break; }
        if (get(Stat.KeystoneElementalEquilibrium) == 0 || !anyElementalDamage) return;
        double effect = Math.Max(0, 1 + get(Stat.ElementalEquilibriumEffectPlusPct) / 100.0);
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            var type = ExposureTypes[i];
            if (mitigated[type].Max > 0)
            {
                EndExposureLocked(m, type);
                m.ExposureUntil[i] = double.NegativeInfinity;
            }
            else if (InflictedExposure(get, type, (int)(ElementalEquilibriumExposure * effect)) is < 0 and var magnitude)
                Expose(m, i, magnitude, now, recordPlayerEvent: recordPlayerEvent);
        }
    }

    // Incoming hit effects such as Covered in Ash multiply the individual elemental shares. Critical strikes and
    // suppression scale every share equally, so their common factor cannot change the selected element.
    static int HighestElementalDamageTaken(SpawnedMonster m, DamagePacket mitigated, double now)
    {
        int index = -1;
        double largest = 0;
        var effects = m.Effects;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            DamageType type = ExposureTypes[i];
            double amount = mitigated[type].Max * (100 + ElementalHitTakenPercent(effects, m, type, now));
            if (amount <= largest) continue;
            largest = amount;
            index = i;
        }
        return index;
    }

    static void Expose(SpawnedMonster m, int i, int magnitude, double now, double seconds = ExposureSeconds,
        double refreshWindow = 0, bool recordPlayerEvent = true)
    {
        var key = (ExposureTypes[i], magnitude);
        double until = now + seconds / m.RecipientDebuffRate;
        m.Exposures[key] = Math.Max(m.Exposures.GetValueOrDefault(key, double.NegativeInfinity), until);
        m.ExposureUntil[i] = Math.Max(m.ExposureUntil[i], until);
        if (recordPlayerEvent) Program.ActingPlayer.Value?.RecentEvents.Record("inflicted_exposure", now);
        if (refreshWindow == 0 || m.ExposureBuff[i] == 0 || m.ExposureShownUntil[i] <= now
            || m.ExposureUntil[i] - m.ExposureShownUntil[i] >= refreshWindow)
            m.PresentationChanged?.Invoke();
    }

    /// <summary>The resistance its Exposure of this type applies at <paramref name="now"/>: the highest running one, 0
    /// without a time.</summary>
    public static int MonsterExposure(SpawnedMonster m, DamageType type, double now)
    {
        int strongest = type == DamageType.Fire
            ? Math.Min(PyroclastExposure(m, now), NearbyExposureOn(m, type))
            : NearbyExposureOn(m, type);
        foreach (var ((t, magnitude), until) in m.Exposures)
            if (t == type && until > now) strongest = Math.Min(strongest, magnitude);
        if (strongest == 0 || m.Effects[Stat.ImmuneToExposure] != 0) return 0;
        return ActorScale.Saturate((long)strongest * (100L + SunscaldEffect(m, now)) / 100);
    }

    // Its Exposure of this type ended (EnemyDebuffsTick: it ran out, or it or the player died).
    public static void EndExposureLocked(SpawnedMonster m, DamageType type)
    {
        if (m.Exposures.Count == 0) return;
        foreach (var key in m.Exposures.Keys.Where(k => k.Type == type).ToArray()) m.Exposures.Remove(key);
    }

    // Withered (poedb Withered: "6% increased chaos damage taken on the affected target, stacking up to 15 times"; most
    // sources inflict it "for 2 seconds"). Each stack keeps its own end, and a 16th replaces the one ending first.
    // BuffDefinitions withered is IsRecovery, with chaos_damage_taken_+% and is_withered.
    public const double WitheredPct = 6;
    public const int WitheredMaxStacks = 15;
    public const ushort WitheredBuffRow = 506;
    static readonly string[] WitheredStackChaosInputs = ["base_pct", "effect_inc_pct"];

    public static double WitherDurationSeconds(double baseSeconds, Func<uint, int> get) =>
        baseSeconds / Math.Max(0.01, 1 + get(Stat.WitherExpireSpeedPlusPct) / 100.0);

    /// <summary>How long a hit withers for, 0 for not: one roll for withered_on_hit_for_2_seconds_%_chance and Withering
    /// Touch's withered_on_hit_chance_%, for its support_withered_base_duration_ms or else 2 s, expiring slower by
    /// wither_expire_speed_+% (the Eldritch gloves' "Withered you Inflict expires X% slower").</summary>
    public static double WitherRoll(Func<uint, int> get, Random random)
    {
        if (!RandomRolls.Chance(ActorScale.Saturate((long)get(Stat.WitheredOnHitFor2SecondsPctChance)
            + get(Stat.WitheredOnHitChancePct)), 100, random)) return 0;
        double seconds = get(Stat.SupportWitheredBaseDurationMs) is > 0 and var ms ? ms / 1000.0 : 2;
        return WitherDurationSeconds(seconds, get);
    }

    static double WitheredStackTaken(int effect)
    {
        double pct = WitheredPct * Math.Max(0, 1 + effect / 100d);
        return !Quantities.HasOverrides ? pct : Quantities.OfDouble("withered_stack_chaos_taken_pct", pct,
            WitheredStackChaosInputs, [WitheredPct, effect]);
    }

    // A hit that landed on a living monster, in the area's frame: one more Withered stack, with withered_effect_+%.
    public static void WitherOnHitLocked(SpawnedMonster m, Func<uint, int> get, double now, Random random) =>
        WitherOnHitLocked(m, get, now, random, null, applyResistances: false);

    public static void WitherOnHitLocked(SpawnedMonster m, Func<uint, int> get, double now, Random random, uint? source) =>
        WitherOnHitLocked(m, get, now, random, source, applyResistances: source is not null);

    internal static void WitherOnHitLocked(SpawnedMonster m, Func<uint, int> get, double now, Random random, uint? source,
        bool applyResistances, Player? reflectTo = null)
    {
        if (m.Mods.Effects[Stat.ImmuneToWither] > 0) return;
        if (get(Stat.CanOnlyInflictWitherAgainstFullLifeEnemies) != 0 && m.MaxLife > 0 && m.Life < m.MaxLife) return;
        double seconds = WitherRoll(get, random);
        if (get(Stat.LocalWitherOnHitVsEnemiesWithXOrHigherPoisons) is > 0 and var poisonMin
            && m.Poisons.Stacks(now) >= poisonMin)
            seconds = Math.Max(seconds, WitherDurationSeconds(2, get));
        double unconditional = seconds;
        if (get(Stat.WitheredOnHitFor2SecondsIfEnemyHas5OrLessWitheredChancePct) is > 0 and var chance
            && ReadWithered(m, now).Count <= 5 && RandomRolls.Chance(chance, 100, random))
            seconds = Math.Max(seconds, WitherDurationSeconds(2, get));
        if (seconds > 0) ApplyWitherStacksLocked(m, 1, seconds, get, now, source, random, applyResistances, reflectTo,
            unconditionalSeconds: unconditional);
    }

    sealed record WitherExpiryFloor(double Until)
    {
        // Only needed if Wither arrives first at this exact deadline. A qualifying ignite arriving
        // next in the same hit keeps the old stacks and changes the hit's count and cap checks.
        public List<WitherResistance>? IfRenewed;
        public bool Renewed;
    }
    static readonly RuleTable<SpawnedMonster, WitherExpiryFloor> WitherExpiryFloors = new();

    // Keep the original public tuple list. A parallel list is needed only for resistance-bearing stacks.
    readonly record struct WitherResistance((double Until, double Pct, uint? Source) Stack, int Percent);
    static readonly RuleTable<SpawnedMonster, List<WitherResistance>> TimedWitherResistances = new();

    static List<WitherResistance>? CurrentWitherResistances(SpawnedMonster m)
    {
        if (!TimedWitherResistances.TryGetValue(m, out var state)) return null;
        // A mod can edit the public list directly. Keep its stacks and their original damage-taken behavior.
        if (state.Count == m.Withered.Count)
        {
            int i = 0;
            while (i < state.Count && state[i].Stack.Equals(m.Withered[i])) i++;
            if (i == state.Count) return state;
        }

        Span<bool> used = state.Count <= 32 ? stackalloc bool[state.Count] : new bool[state.Count];
        var matching = new List<WitherResistance>(m.Withered.Count);
        foreach (var stack in m.Withered)
        {
            int index = -1;
            for (int j = 0; j < state.Count; j++)
            {
                if (!used[j] && state[j].Stack.Equals(stack)) { index = j; break; }
            }
            if (index >= 0)
            {
                used[index] = true;
                matching.Add(state[index]);
            }
            else matching.Add(new(stack, 0));
        }
        if (!matching.Exists(static wither => wither.Percent < 0))
        {
            TimedWitherResistances.Remove(m);
            return null;
        }
        TimedWitherResistances.AddOrUpdate(m, matching);
        return matching;
    }

    static void ExtendTimedWitherStack(SpawnedMonster m, int index, double seconds, List<WitherResistance>? resistances)
    {
        var stack = m.Withered[index];
        stack.Until += seconds;
        m.Withered[index] = stack;
        if (resistances is not null) resistances[index] = resistances[index] with { Stack = stack };
    }

    static double ActiveWitherExpiryFloor(SpawnedMonster m, double now) =>
        WitherExpiryFloors.TryGetValue(m, out var floor) && floor.Until > now && m.Ignites.IgnitedAt(now) ? floor.Until : 0;

    static void ExtendWitherThroughIgniteLocked(SpawnedMonster m, double now, double until)
    {
        if (until <= ActiveWitherExpiryFloor(m, now)) return;
        if (PruneTimedWitherLocked(m, now) is { IfRenewed: { } renewed } floor)
        {
            floor.Renewed = true;
            m.Withered.Clear();
            foreach (var entry in renewed) m.Withered.Add(entry.Stack);
            if (renewed.Exists(static entry => entry.Percent < 0)) TimedWitherResistances.AddOrUpdate(m, renewed);
            else TimedWitherResistances.Remove(m);
        }
        WitherExpiryFloors.AddOrUpdate(m, new(until));
        if (m.Withered.Count > 0) m.PresentationChanged?.Invoke();
    }

    // The public Withered list describes the current stacks only. A later damage tick also
    // needs their combined effect before an application, cap replacement or expiry.
    sealed class WitherHistory
    {
        public double Since = double.NegativeInfinity;
        public readonly List<(double From, double Until, int Count, double Taken, int Resistances)> Past = [];
    }
    static readonly RuleTable<SpawnedMonster, WitherHistory> WitherHistories = new();

    static void RecordTimedWitherUntil(SpawnedMonster m, double now)
    {
        var history = WitherHistories.GetOrCreateValue(m);
        if (now <= history.Since) return;
        double start = Math.Max(history.Since, now - 10);
        history.Since = now;
        int stale = 0;
        while (stale < history.Past.Count && history.Past[stale].Until <= now - 10) stale++;
        if (stale > 0) history.Past.RemoveRange(0, stale);
        while (start < now && m.Withered.Count > 0)
        {
            var state = TimedWitherAt(m, start, null, out double next);
            if (state.Count == 0) break;
            double end = Math.Min(now, next);
            if (history.Past is [.., var previous] && previous.Until == start
                && previous.Count == state.Count && previous.Taken == state.Taken && previous.Resistances == state.Resistances)
                history.Past[^1] = previous with { Until = end };
            else history.Past.Add((start, end, state.Count, state.Taken, state.Resistances));
            start = end;
        }
    }

    static void CollectWitherChanges(SpawnedMonster m, double from, double until, ref List<double>? cuts)
    {
        if (WitherHistories.TryGetValue(m, out var history) && from < history.Since)
        {
            if (history.Since < until) (cuts ??= []).Add(history.Since);
            for (int i = history.Past.Count - 1; i >= 0; i--)
            {
                var span = history.Past[i];
                if (span.Until <= from) break;
                if (span.From > from && span.From < until) (cuts ??= []).Add(span.From);
                if (span.Until < until) (cuts ??= []).Add(span.Until);
            }
        }
        if (m.Withered.Count > 0)
        {
            foreach (var stack in m.Withered)
                if (stack.Until > from && stack.Until < until) (cuts ??= []).Add(stack.Until);
            if (WitherExpiryFloors.TryGetValue(m, out var floor) && floor.Until > from && floor.Until < until)
                (cuts ??= []).Add(floor.Until);
        }
        if (AnyToxicVines && ToxicVines.TryGetValue(m, out var vines))
            lock (vines.Pods)
                foreach (var (pod, start, end) in vines.Visits(from))
                {
                    if (pod.Withered is null) continue;
                    if (start > from && start < until) (cuts ??= []).Add(start);
                    if (end > from && end < until) (cuts ??= []).Add(end);
                }
    }

    static WitherExpiryFloor? PruneTimedWitherLocked(SpawnedMonster m, double now)
    {
        if (ActiveWitherExpiryFloor(m, now) != 0) return null;
        foreach (var stack in m.Withered)
            if (stack.Until <= now)
            {
                RecordTimedWitherUntil(m, now);
                break;
            }
        WitherExpiryFloors.TryGetValue(m, out var floor);
        if (floor is not null && floor.Until < now)
        {
            WitherExpiryFloors.Remove(m);
            floor = null;
        }
        if (m.Withered.Count == 0)
        {
            TimedWitherResistances.Remove(m);
            return floor;
        }
        var resistances = CurrentWitherResistances(m);
        if (floor is not null && floor.Until == now && floor.IfRenewed is null
            && m.Ignites.IgnitedAt(Math.BitDecrement(now)) && m.Withered.Exists(s => s.Until <= now))
        {
            floor.IfRenewed = resistances is not null ? [.. resistances]
                : m.Withered.ConvertAll(static stack => new WitherResistance(stack, 0));
        }
        if (resistances is not null)
        {
            resistances.RemoveAll(wither => wither.Stack.Until <= now);
            if (!resistances.Exists(static wither => wither.Percent < 0)) TimedWitherResistances.Remove(m);
        }
        m.Withered.RemoveAll(s => s.Until <= now);
        return floor;
    }

    // Adds <paramref name="stacks"/> Withered stacks with already-scaled duration <paramref name="seconds"/>
    // (capped at WitheredMaxStacks = 15, replacing the earliest-ending stack).
    public static void ApplyWitherStacksLocked(SpawnedMonster m, int stacks, double seconds, Func<uint, int> get, double now) =>
        ApplyWitherStacksLocked(m, stacks, seconds, get, now, null, null, applyResistances: false);

    public static void ApplyWitherStacksLocked(SpawnedMonster m, int stacks, double seconds, Func<uint, int> get, double now,
        uint? source) => ApplyWitherStacksLocked(m, stacks, seconds, get, now, source, null, applyResistances: source is not null);

    public static void ApplyWitherStacksLocked(SpawnedMonster m, int stacks, double seconds, Func<uint, int> get, double now,
        uint? source, Random? random) => ApplyWitherStacksLocked(m, stacks, seconds, get, now, source, random,
            applyResistances: source is not null);

    internal static void ApplyWitherStacksLocked(SpawnedMonster m, int stacks, double seconds, Func<uint, int> get, double now,
        uint? source, Random? random, bool applyResistances, Player? reflectTo = null, double? unconditionalSeconds = null)
    {
        if (stacks <= 0 || seconds <= 0 || m.Mods.Effects[Stat.ImmuneToWither] > 0) return;
        if (get(Stat.CanOnlyInflictWitherAgainstFullLifeEnemies) != 0 && m.MaxLife > 0 && m.Life < m.MaxLife) return;
        double reflectedSeconds = seconds; // The player's own duration modifier is applied on receipt.
        double scale = Math.Max(0, 1 + m.Effects[Stat.SelfWitherDurationPlusPct] / 100d) / m.RecipientDebuffRate;
        seconds *= scale;
        if (seconds <= 0) return;
        double pct = WitheredStackTaken(get(Stat.WitheredEffectPlusPct));
        int resistances = applyResistances ? Math.Min(0, get(Stat.EnemiesYouWitherHaveAllResistancesPct)) : 0;
        RecordTimedWitherUntil(m, now);
        var floor = PruneTimedWitherLocked(m, now);
        bool maximum = random is not null
            && RandomRolls.Chance(get(Stat.ApplyMaximumWitherStacksPctChanceWhenYouApplyWithered), 100, random);
        int renewedCount = stacks;
        double renewedSeconds = reflectedSeconds;
        if (floor?.IfRenewed is { } renewed)
        {
            int pods = AnyToxicVines ? ReadWithered(m, now).Count - m.Withered.Count : 0;
            if (renewed.Count + pods > 5 && unconditionalSeconds is double ordinary) renewedSeconds = ordinary;
            if (maximum) renewedCount = Math.Max(stacks, WitheredMaxStacks - renewed.Count);
            for (int i = 0; renewedSeconds > 0 && i < renewedCount; i++)
            {
                if (renewed.Count >= WitheredMaxStacks) renewed.Remove(renewed.MinBy(s => s.Stack.Until));
                renewed.Add(new((now + renewedSeconds * scale, pct, source), resistances));
            }
        }
        if (maximum) stacks = Math.Max(stacks, WitheredMaxStacks - m.Withered.Count);
        var timedResistances = CurrentWitherResistances(m);
        if (timedResistances is null && resistances < 0)
        {
            timedResistances = TimedWitherResistances.GetOrCreateValue(m);
            foreach (var existing in m.Withered) timedResistances.Add(new(existing, 0));
        }
        for (int i = 0; i < stacks; i++)
        {
            if (m.Withered.Count >= WitheredMaxStacks)
            {
                int index = m.Withered.IndexOf(m.Withered.MinBy(s => s.Until));
                timedResistances?.RemoveAt(index);
                m.Withered.RemoveAt(index);
            }
            var stack = (now + seconds, pct, source);
            m.Withered.Add(stack);
            timedResistances?.Add(new(stack, resistances));
        }
        if (reflectTo is not null && get(Stat.WitheredReflectedToSelf) != 0
            && get(Stat.ImmuneToWither) == 0 && reflectedSeconds > 0)
        {
            var debuff = new Dictionary<uint, int> { [Stat.ChaosDamageTakenPlusPct] = (int)Math.Round(pct) };
            var area = reflectTo.Area;
            int epoch = reflectTo.ProjectileEpoch;
            _ = AreaFrames.Start(() =>
            {
                // The frame runs this after the hit, when both of its ailments have been applied.
                var (duration, count) = floor?.Renewed == true ? (renewedSeconds, renewedCount) : (reflectedSeconds, stacks);
                return duration > 0 && CurrentGameWork && !reflectTo.Closed && !reflectTo.LeavingArea
                    && reflectTo.PlayerLife > 0 && ReferenceEquals(reflectTo.Area, area) && reflectTo.ProjectileEpoch == epoch
                    ? AddPlayerDebuffStacks(reflectTo, WitheredBuffRow, reflectTo.Id, debuff, duration,
                        Math.Min(count, WitheredMaxStacks), endsOnDeath: true)
                    : Task.CompletedTask;
            });
        }
        if (timedResistances is not null && !timedResistances.Exists(static wither => wither.Percent < 0))
            TimedWitherResistances.Remove(m);
        m.PresentationChanged?.Invoke();
    }

    /// <summary>The increased chaos damage from active Withered stacks at <paramref name="now"/>.</summary>
    public static double WitheredTaken(SpawnedMonster m, double now) => ReadWithered(m, now).Taken;

    static int ActiveWitherResistances(SpawnedMonster m, double now) =>
        double.IsFinite(now) && (m.Withered.Count > 0 && TimedWitherResistances.TryGetValue(m, out _)
            || WitherHistories.TryGetValue(m, out var history) && now < history.Since
            || HasToxicWitherResistancePods(m, now))
        && !m.Mods.Effects.ImmuneToWitherValue ? ReadWithered(m, now).Resistances : 0;

    static int WitheredElementalHitTaken(SpawnedMonster m, uint source, double now, IReadOnlyDictionary<uint, int> stats) =>
        WitheredElementalHitTaken(m, source, now,
            stats.GetValueOrDefault(Stat.EnemiesWitheredByYouTakePlusPctIncreasedElementalDamageFromYourHits));

    static int WitheredElementalHitTaken(SpawnedMonster m, uint source, double now, int perStack)
    {
        if (perStack == 0 || m.Mods.Effects[Stat.ImmuneToWither] > 0) return 0;
        return ActorScale.Saturate((long)perStack * ReadWithered(m, now, source).Own);
    }

    static (int Count, double Taken, double Until, int Own, int Resistances) TimedWitherAt(
        SpawnedMonster m, double now, uint? source, out double next)
    {
        next = double.PositiveInfinity;
        if (m.Withered.Count == 0) return default;
        int count = 0, own = 0, resistances = 0;
        double taken = 0, latest = 0;
        double expiryFloor = ActiveWitherExpiryFloor(m, now);
        var timedResistances = CurrentWitherResistances(m);
        for (int i = 0; i < m.Withered.Count; i++)
        {
            var (until, pct, owner) = m.Withered[i];
            double expiry = Math.Max(until, expiryFloor);
            if (expiry <= now) continue;
            next = Math.Min(next, expiry);
            count++;
            if (source is uint id && owner == id) own++;
            if (timedResistances is not null) resistances = Math.Min(resistances, timedResistances[i].Percent);
            taken += pct;
            latest = Math.Max(latest, expiry);
        }
        return (count, taken, latest, own, resistances);
    }

    static (int Count, double Taken, double Until, int Own, int Resistances) TimedWitherAt(
        SpawnedMonster m, double now, uint? source)
    {
        if (source is not null || !WitherHistories.TryGetValue(m, out var history) || now >= history.Since)
            return TimedWitherAt(m, now, source, out _);
        for (int i = history.Past.Count - 1; i >= 0; i--)
        {
            var span = history.Past[i];
            if (span.Until <= now) break;
            if (span.From <= now) return (span.Count, span.Taken, span.Until, 0, span.Resistances);
        }
        return default;
    }

    // A Withering pod contributes once while an enemy is in its radius. It shares the timed stacks' cap, and
    // leaving removes that pod immediately without changing any of the Withered stacks from hits or other skills.
    static (int Count, double Taken, double Until, int Own, int Resistances) ReadWithered(SpawnedMonster m, double now,
        uint? source = null)
    {
        if (!double.IsFinite(now)) return default;
        var (count, taken, latest, own, resistances) = TimedWitherAt(m, now, source);
        if (AnyToxicVines && count < WitheredMaxStacks && ToxicVines.TryGetValue(m, out var vines) && m.Mods.Effects[Stat.ImmuneToWither] == 0)
            lock (vines.Pods)
                foreach (var visit in vines.Visits(now))
                {
                    var pod = visit.Pod;
                    if (pod.Withered is not double increase || !visit.Covers(m, now)) continue;
                    count++;
                    if (source is uint id && pod.Source == id) own++;
                    if (pod.WitheredResistances < resistances) resistances = pod.WitheredResistances;
                    taken += increase;
                    latest = Math.Max(latest, visit.Until);
                    if (count == WitheredMaxStacks) break;
                }
        if (count > 0)
        {
            if (m.Effects[Stat.ImmuneToWither] != 0) return default;
            taken *= Math.Max(0, 1 + m.Effects[Stat.WitheredEffectOnSelfPlusPct] / 100d);
        }
        return (count, taken, latest, own, resistances);
    }

    internal static bool HasPlayerAura(SpawnedMonster m, ushort buffRow)
    {
        if (m.PlayerAuras.Count == 0) return false;
        foreach (var key in m.PlayerAuras.Keys)
            if (key.Definition == buffRow) return true;
        return false;
    }

    /// <summary>The increased damage a hit takes from them at <paramref name="now"/>: Intimidate's on an attack, Unnerve's
    /// on a spell.</summary>
    public static int HitDebuffTaken(SpawnedMonster m, bool spell, double now)
    {
        if (spell)
            return m.UnnervedUntil > now || (m.HasCurses && m.Curses.UnnerveUntil(now) > now)
                || TargetStateSnapshot.HasPlayerAura(m, UnnervedBuffRow) ? HitDebuffTakenPct : 0;
        if (!(m.IntimidatedUntil > now))
            return TargetStateSnapshot.HasPlayerAura(m, IntimidatedBuffRow) ? HitDebuffTakenPct : 0;
        return HitDebuffTakenPct + (IntimidateAttackTaken.TryGetValue(m, out var effect) ? effect.Strongest(now) : 0);
    }
}

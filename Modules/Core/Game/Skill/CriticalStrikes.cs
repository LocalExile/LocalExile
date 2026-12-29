
public static partial class Game
{
    static readonly RuleTable<Player, TravelCriticalCycle> TravelCriticalCycles = new();

    internal sealed class TravelCriticalCycle
    {
        int interval;
        int used;

        public bool Use(int every)
        {
            if (interval != every)
            {
                interval = every;
                used = 0;
            }
            if (every <= 0 || ++used < every) return false;
            used = 0;
            return true;
        }
    }

    static void RecordTravelCriticalUse(Player player, SkillCriticalRoll? roll)
    {
        int every = CharacterPlayerStats(player).GetValueOrDefault(Stat.TravelSkillsCritEveryXUses);
        if (every <= 0 && !TravelCriticalCycles.TryGetValue(player, out _)) return;
        var cycle = TravelCriticalCycles.GetValue(player, _ => new());
        lock (cycle)
            if (cycle.Use(every) && roll is not null) roll.Forced = true;
    }

    static int AttributeCriticalIncrease(CharacterStats.Pools pools, int useLowest, int at200Int) =>
        ActorScale.Saturate((useLowest != 0 ? (long)Math.Min(pools.Strength, pools.Intelligence) : 0)
            + (pools.Intelligence >= 200 ? at200Int : 0));

    static void LoseLifeOnCriticalStrikeLocked(Player player, int percent, double now)
    {
        if (percent <= 0 || player.PlayerLife == 0) return;
        uint before = player.PlayerLife;
        uint lost = (uint)Math.Min(before, (long)player.PlayerMaxLife * percent / 100);
        if (lost == 0) return;
        player.PlayerLife = VaalImmortalCallLife(player, before - lost, now);
        LeechOf(player).InstantLifeChanged |= player.PlayerLife != before;
        if (player.PlayerLife != 0) return;
        player.InvalidateIncomingHits();
        ClearWardBreakOnDeath(player);
        RecordHardcoreDeath(player);
        int epoch = player.IncomingHitEpoch;
        ProjectilesFor(player).Enqueue(() => RunOnAreaFrame(player,
            () => PlayerDiedAtEpoch(player, "life lost on critical strike", epoch,
                cause: DeathCause.LifeLostOnCriticalStrike)));
    }

    // "Your Critical Strikes do not deal extra Damage": the stat, and the two keystones whose text says the same
    // (Elemental Overload, Perfect Agony). Resolute and Precise Technique say "Never deal Critical Strikes", which is
    // CriticalProhibitedBy instead.
    public static bool CriticalHitsDealNoExtraDamage(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null, IReadOnlyDictionary<uint, int>? weaponLocal = null)
    {
        bool Flag(uint key) => player.GetValueOrDefault(key) != 0 || (own?.GetValueOrDefault(key) ?? 0) != 0;
        return weaponLocal?.GetValueOrDefault(Stat.LocalNoCriticalStrikeMultiplier) > 0 || Flag(Stat.NoCriticalStrikeMultiplier)
            || Flag(Stat.CriticalStrikeMultiplierIs100) || Flag(Stat.VirtualCriticalStrikesDealNoExtraDamage)
            || Flag(Stat.KeystoneElementalOverload) || Flag(Stat.KeystoneAilmentCrit);
    }

    public static int CriticalHitMultiplier(long ordinary, bool noExtra) =>
        CriticalHitMultiplier(ordinary, noExtra, fixedMultiplier: false);

    public static int CriticalHitMultiplier(long ordinary, bool noExtra, bool fixedMultiplier) => noExtra ? 100
        : fixedMultiplier ? 300 : (int)Math.Clamp(ordinary, int.MinValue, int.MaxValue);

    static bool FixedCriticalHitMultiplier(IReadOnlyDictionary<uint, int>? player, IReadOnlyDictionary<uint, int>? own) =>
        (player?.GetValueOrDefault(Stat.CriticalStrikeMultiplierIs300) ?? 0) != 0
        || (own?.GetValueOrDefault(Stat.CriticalStrikeMultiplierIs300) ?? 0) != 0;

    public static int CriticalHitMultiplier(long ordinary, IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null) => CriticalHitMultiplier(ordinary,
            CriticalHitsDealNoExtraDamage(player, own), FixedCriticalHitMultiplier(player, own));

    static long ClawDaggerCriticalBonus(SkillCatalog.Unarmed weapon, IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own)
    {
        const uint stat = Stat.CriticalStrikeMultiplierPlusPctWithClawsDaggers;
        long bonus = (long)player.GetValueOrDefault(stat) + (own?.GetValueOrDefault(stat) ?? 0);
        return bonus != 0 && (weapon.ItemClass is "Claw" or "Dagger" or "Rune Dagger"
            || WeaponIdentity.AllOneHandMelee(weapon.LocalSources)) ? bonus : 0;
    }

    static int? SpellBaseCritical(Player player, int? basis, Func<uint, int> character, Func<uint, int> own)
    {
        const uint useMainHand = Stat.BaseSpellCriticalChanceEqualToTheCriticalStrikeChanceOfMainWeapon;
        return basis is >= 0 && (character(useMainHand) != 0 || own(useMainHand) != 0)
            && WeaponProfileFor(player, activeSet: true) is { Unarmed: false } mainHand
            ? mainHand.Critical : basis;
    }

    public static bool IsCriticalProhibition(uint name) => name is Stat.GlobalCannotCrit
        or Stat.VirtualGlobalCannotCrit or Stat.CannotCriticalStrikeWithAttacks
        or Stat.ResoluteTechnique or Stat.KeystonePreciseTechnique;

    public static (bool LowLife, bool Focused, int ExtraRolls) CriticalContext(Player player)
    {
        var playerStats = CharacterPlayerStats(player);
        bool focused = Stat.HasFocus is var key && playerStats.GetValueOrDefault(key) != 0;
        return (CriticalOnLowLife(player, playerStats), focused, CriticalExtraRollsFor(player, playerStats));
    }

    // Compute the native virtual_on_low_life input from current pools. Actions capture its luck contribution at use;
    // the panel continues to show the owner's current state.
    // Focus and Vulnerability use their current raw state inputs; their skill/curse lifecycles are separate mechanics.
    public static bool CriticalOnLowLife(Player player, IReadOnlyDictionary<uint, int> playerStats) =>
        CriticalOnLowLife(() => player.PlayerLife, () => player.PlayerMaxLife, playerStats);

    // From the life and maximum life as read once (the stat snapshot's tail inputs), or as they are now.
    public static bool CriticalOnLowLife(uint life, uint maximumLife, IReadOnlyDictionary<uint, int> player) =>
        CriticalOnLowLife(() => life, () => maximumLife, player);

    static bool CriticalOnLowLife(Func<uint> life, Func<uint> maximumLife, IReadOnlyDictionary<uint, int> player)
    {
        int Get(uint key) => player.GetValueOrDefault(key);
        bool counts = Get(Stat.YouCountAsLowLifeWhileNotOnFullLife) != 0 && !CountsAsFullLife(life(), maximumLife(), player)
            || Get(Stat.YouCountAsLowLifeWhileAffectedByVulnerability) != 0
                && (Get(Stat.CursedByVulnerability) != 0 || Get(Stat.YouAreCursedWithVulnerability) != 0);
        return CriticalStrikePolicy.OnLowLife(life(), maximumLife(),
            Get(Stat.LowLifeThresholdPctOverride), Get(Stat.LowLifeThresholdPct), counts);
    }

    public static int CriticalExtraRolls(Player player, IReadOnlyDictionary<uint, int>? own = null)
    {
        return CriticalExtraRollsFor(player, CharacterPlayerStats(player), own);
    }

    public static int CriticalExtraRollsFor(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? own = null) =>
        CriticalExtraRollsFor(CriticalOnLowLife(player, playerStats), playerStats, own);

    public static int CriticalExtraRollsFor(bool onLowLife, IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null)
    {
        int Player(uint key) => player.GetValueOrDefault(key);
        int Own(uint key) => own?.GetValueOrDefault(key) ?? 0;
        long Sum(uint name) => (long)Player(name) + Own(name);
        return CriticalStrikePolicy.ExtraRolls(Sum(Stat.ExtraCriticalRolls),
            Sum(Stat.ExtraCriticalRollsWhileOnLowLife), onLowLife,
            Sum(Stat.ExtraCriticalRollsDuringFocus), Player(Stat.HasFocus) != 0,
            Player(Stat.KeystoneSharpAndBrittle) != 0 || Own(Stat.KeystoneSharpAndBrittle) != 0);
    }

    public static bool CriticalProhibited(Player player, bool attack, IReadOnlyDictionary<uint, int>? own = null)
        => CriticalProhibitedBy(CharacterPlayerStats(player), attack, own);

    public static bool CriticalProhibitedBy(IReadOnlyDictionary<uint, int> player, bool attack,
        IReadOnlyDictionary<uint, int>? own)
    {
        bool Flag(uint key) => player.GetValueOrDefault(key) != 0 || (own?.GetValueOrDefault(key) ?? 0) != 0;
        return Flag(Stat.GlobalCannotCrit) || Flag(Stat.VirtualGlobalCannotCrit)
            // Resolute Technique and Precise Technique ("Never deal Critical Strikes") prohibit both attacks and spells.
            || Flag(Stat.ResoluteTechnique) || Flag(Stat.KeystonePreciseTechnique)
            || attack && Flag(Stat.CannotCriticalStrikeWithAttacks);
    }

    internal readonly record struct SweepCritical(bool Spell, bool FinalSpellRepeat, bool NeverSpellExceptFinalRepeat,
        bool AlwaysSpellFinalRepeat, bool Prohibited, bool AlwaysCritical, int Limit, bool Bifurcates, bool Stable = false);

    internal static SweepCritical CaptureSweepCritical(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own, bool spell, bool finalSpellRepeat)
    {
        bool never = false, alwaysFinal = false;
        if (spell)
        {
            bool Has(uint stat) => playerStats.GetValueOrDefault(stat) != 0 || own.GetValueOrDefault(stat) != 0;
            never = Has(Stat.SpellSkillsNeverCritExceptOnFinalRepeat);
            alwaysFinal = Has(Stat.SpellSkillsAlwaysCritOnFinalRepeat);
        }
        return new(spell, finalSpellRepeat, never, alwaysFinal,
            CriticalProhibitedBy(playerStats, attack: !spell, own),
            AlwaysCritical(player, name => name is var key ? playerStats.GetValueOrDefault(key) : 0),
            CriticalChanceLimit(playerStats, own),
            spell && BifurcatesSpellCritical(playerStats, own),
            CriticalStrikePolicy.IsUnexciting(playerStats, own));
    }

    // The per-hit critical roll for an area sweep: the player/skill constants were captured once; the cached skill
    // roll and random sequence are the same as RollCriticalStrikeCore.
    internal static bool RollSweepCritical(SkillCriticalRoll skillRoll, Player player, int chance, out bool twice,
        in SweepCritical p, bool forced)
    {
        twice = false;
        forced |= skillRoll.Forced;
        if (p.Spell)
        {
            if (!p.FinalSpellRepeat && p.NeverSpellExceptFinalRepeat) return false;
            forced |= p.FinalSpellRepeat && p.AlwaysSpellFinalRepeat;
        }
        if (!forced && chance <= 0 && !p.AlwaysCritical) return false;
        if (p.Prohibited) return false;
        if (forced || p.AlwaysCritical) return true;
        if (chance <= 0) return false;
        chance = Math.Min(chance, p.Limit);
        var random = player.CriticalRandom;
        bool first = skillRoll.Check(chance, random, p.Stable);
        if (!p.Bifurcates) return first;
        bool second = skillRoll.CheckSecond(chance, random, p.Stable);
        twice = first && second;
        return first || second;
    }

    static bool CanCritTarget(SpawnedMonster target, IReadOnlyDictionary<uint, int> stats, double now) =>
        !target.Effects.CannotBeCrit && (stats.GetValueOrDefault(Stat.CannotCritNonShockedEnemies) == 0
            || AilmentOn(target, AilmentType.Shock, now));

    static int WeaponCriticalChanceOverride(int chance, IReadOnlyDictionary<uint, int>? weaponLocal) =>
        weaponLocal?.GetValueOrDefault(Stat.LocalWeaponCritChanceIsPct) is > 0 and var fixedPct
            ? Math.Min(100, fixedPct) * 100 : chance;

    // The original per-type damage draws still precede the original critical Next(10000). Conditional luck adds
    // at most one following draw. This RNG order is a local policy, not evidence of the official server's sequence.
    public static bool RollCriticalStrike(Player player, int chance, IReadOnlyDictionary<uint, int>? own = null,
        bool attack = true, SkillCriticalRoll? skillRoll = null, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        RollCriticalStrike(player, chance, out _, own, attack, skillRoll, playerStats);

    public static bool RollCriticalStrike(Player player, int chance, out bool twice,
        IReadOnlyDictionary<uint, int>? own = null, bool attack = true, SkillCriticalRoll? skillRoll = null,
        IReadOnlyDictionary<uint, int>? playerStats = null, bool forced = false, Random? random = null) =>
        RollCriticalStrikeCore(player, chance, out twice, own, attack, spell: !attack, skillRoll, playerStats, forced, random);

    internal static bool RollSecondaryCriticalStrike(Player player, int chance, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int>? own = null) =>
        RollCriticalStrikeCore(player, chance, out _, own: own, attack: false, spell: false, skillRoll: null,
            playerStats: stats, forced: false, random: null);

    // The numeric maximum is already in hundredths of a percent. An absent maximum imposes no cap.
    static int CriticalChanceLimit(int maximum, bool half) =>
        Math.Min(maximum > 0 ? maximum : int.MaxValue, half ? 5_000 : int.MaxValue);

    static int CriticalChanceLimit(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int>? own)
    {
        int limit = CriticalChanceLimit(stats.GetValueOrDefault(Stat.MaximumCriticalStrikeChance),
            stats.GetValueOrDefault(Stat.MaximumCriticalStrikeChanceIs50Pct) != 0);
        return own is null ? limit : Math.Min(limit, CriticalChanceLimit(own.GetValueOrDefault(Stat.MaximumCriticalStrikeChance),
            own.GetValueOrDefault(Stat.MaximumCriticalStrikeChanceIs50Pct) != 0));
    }

    static bool RollCriticalStrikeCore(Player player, int chance, out bool twice, IReadOnlyDictionary<uint, int>? own,
        bool attack, bool spell, SkillCriticalRoll? skillRoll, IReadOnlyDictionary<uint, int>? playerStats, bool forced,
        Random? random, bool finalSpellRepeat = false)
    {
        twice = false;
        forced |= skillRoll?.Forced == true;
        if (spell)
        {
            var spellStats = playerStats ?? CharacterPlayerStats(player);
            bool Has(uint stat) => spellStats.GetValueOrDefault(stat) != 0 || own?.GetValueOrDefault(stat) is not (null or 0);
            if (!finalSpellRepeat && Has(Stat.SpellSkillsNeverCritExceptOnFinalRepeat)) return false;
            forced |= finalSpellRepeat && Has(Stat.SpellSkillsAlwaysCritOnFinalRepeat);
            playerStats = spellStats;
        }
        if (!forced && chance <= 0 && !(playerStats is null
            ? BoundFateRotations.TryGetValue(player, out _)
            : playerStats.GetValueOrDefault(Stat.AlwaysCrit) != 0) && !HoldingFishingRod(player)) return false;
        playerStats ??= CharacterPlayerStats(player);
        // Critical strike prohibitions (Resolute Technique, Precise Technique, GlobalCannotCrit) override always-crit and forced crits.
        if (CriticalProhibitedBy(playerStats, attack, own)) return false;
        if (forced || AlwaysCritical(player, name => name is var key ? playerStats.GetValueOrDefault(key) : 0))
            return true;
        if (chance <= 0) return false;
        chance = Math.Min(chance, CriticalChanceLimit(playerStats, own));
        random ??= player.CriticalRandom;
        int luck = skillRoll is null ? CriticalExtraRollsFor(player, playerStats, own) : 0;
        bool stable = CriticalStrikePolicy.IsUnexciting(playerStats, own);
        bool first = skillRoll?.Check(chance, random, stable) ?? CriticalStrikePolicy.Roll(chance, random, luck, stable);
        if (!spell || !BifurcatesSpellCritical(playerStats, own)) return first;
        bool second = skillRoll?.CheckSecond(chance, random, stable) ?? CriticalStrikePolicy.Roll(chance, random, luck, stable);
        twice = first && second;
        return first || second;
    }

    // Dual-wield attacks that hit with both weapons at once (Dual Strike, Viper Strike, Cleave, etc.) roll and confirm
    // critical strikes independently per hand; the combined hit is a critical strike if either hand crits.
    internal static bool RollDualWieldBothHandsCriticalStrike(Player player, int mainChance, int offChance,
        out (bool Main, bool Off) confirmed, IReadOnlyDictionary<uint, int>? own = null, int mainHitChance = 100, int offHitChance = 100,
        SkillCriticalRoll? skillRoll = null, IReadOnlyDictionary<uint, int>? playerStats = null,
        bool forced = false, Random? random = null)
    {
        confirmed = default;
        playerStats ??= CharacterPlayerStats(player);
        if (CriticalProhibitedBy(playerStats, attack: true, own)) return false;
        bool always = forced || skillRoll?.Forced == true || AlwaysCritical(player, name => name is var key ? playerStats.GetValueOrDefault(key) : 0);
        random ??= player.CriticalRandom;
        int luck = skillRoll is null ? CriticalExtraRollsFor(player, playerStats, own) : 0;
        bool stable = CriticalStrikePolicy.IsUnexciting(playerStats, own);
        int limit = CriticalChanceLimit(playerStats, own);
        mainChance = Math.Min(mainChance, limit);
        offChance = Math.Min(offChance, limit);
        bool mainCrit = always || mainChance > 0
            && (skillRoll?.Check(mainChance, random, stable) ?? CriticalStrikePolicy.Roll(mainChance, random, luck, stable));
        confirmed.Main = mainCrit && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(mainHitChance, player.AttackAccuracyRandom);
        bool offCrit = always || offChance > 0
            && (skillRoll?.CheckSecond(offChance, random, stable) ?? CriticalStrikePolicy.Roll(offChance, random, luck, stable));
        confirmed.Off = offCrit && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(offHitChance, player.AttackAccuracyRandom);
        return confirmed.Main || confirmed.Off;
    }

    static bool BifurcatesSpellCritical(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? own) =>
        player.GetValueOrDefault(Stat.SpellCriticalStrikesBifurcate) != 0 || (own?.GetValueOrDefault(Stat.SpellCriticalStrikesBifurcate) ?? 0) != 0;

    static int BifurcatedCriticalMultiplier(int multiplier, bool twice) => twice && multiplier > 100
        ? ActorScale.Saturate(100L + 2L * (multiplier - 100)) : multiplier;

    public static SkillCriticalRoll CaptureSkillCriticalRoll(Player player, ushort skillId) =>
        CaptureSkillCriticalRoll(player, skillId, forced: false);

    static SkillCriticalRoll CaptureSkillCriticalRoll(Player player, ushort skillId, bool forced)
    {
        int effect = SkillEffectId(player, skillId) is { } id ? SkillsFor(player).EffectRow(id) : -1;
        var own = skillId == SkillCatalog.FirstSkillId
            ? SkillsFor(player).EffectStats(effect, 1).ToDictionary(kv => kv.Item1, kv => kv.Item2)
            : SupportedSkill(player, skillId).Stats;
        var stats = CharacterPlayerStats(player);
        return new(CriticalExtraRollsFor(player, stats, own), CriticalStrikePolicy.IsUnexciting(stats, own)) { Forced = forced };
    }

    // Baited Breath (always_crit_while_holding_fishing_rod): while holding a Fishing Rod every hit is a critical strike
    // without a roll, whatever its base chance; a cannot-crit prohibition still wins (wiki). The client's
    // virtual_always_crit calculator (0x1427625b0) reads the stat only for main_hand_weapon_type 15; PoB: CritChance
    // OVERRIDE 100.
    static bool AlwaysCritical(Player player, Func<uint, int> get) =>
        get(Stat.AlwaysCrit) != 0 || get(Stat.AlwaysCritWhileHoldingFishingRod) != 0 && HoldingFishingRod(player);

    // The chance the panel shows under it: 100% where the hit could crit at all; a 0% base still shows 0 although its
    // hits crit (wiki Baited Breath). Global prohibitions (RT/PT/GlobalCannotCrit) always force 0.
    static int DisplayedCriticalChance(Player player, int chance, Func<uint, int> get) =>
        get(Stat.GlobalCannotCrit) != 0 || get(Stat.VirtualGlobalCannotCrit) != 0
        || get(Stat.ResoluteTechnique) != 0 || get(Stat.KeystonePreciseTechnique) != 0
            ? 0 : chance > 0 && AlwaysCritical(player, get) ? 10_000
                : Math.Min(chance, CriticalChanceLimit(get(Stat.MaximumCriticalStrikeChance),
                    get(Stat.MaximumCriticalStrikeChanceIs50Pct) != 0));

    public static int AttackCriticalMultiplier(Player player, IReadOnlyDictionary<uint, int> playerStats,
        int effect = -1, IReadOnlyDictionary<uint, int>? own = null) =>
        AttackCriticalMultiplier(player.Pools, WeaponProfileFor(player, activeSet: true).Unarmed, MeleeAttack(player, effect),
            effect >= 0 && SkillsFor(player).IsSpell(effect), playerStats, own);

    // The default attack's (no gem effect) from the stat snapshot's tail inputs: the active set's profile decides both.
    public static int AttackCriticalMultiplier(CharacterStats.Pools pools, bool unarmed, bool melee, bool spell,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? own = null)
    {
        uint? key = (CriticalStrikePolicy.UnarmedMeleeMultiplierStat);
        long extra = key is uint k ? (long)player.GetValueOrDefault(k) + (own?.GetValueOrDefault(k) ?? 0) : 0;
        return CriticalHitMultiplier(CriticalStrikePolicy.Multiplier(pools.CriticalStrikeMultiplier,
            extra, unarmed, melee, spell), player, own);
    }
}

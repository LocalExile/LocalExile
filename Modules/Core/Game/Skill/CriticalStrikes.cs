
public static partial class Game
{
    static int LowestStrengthOrIntelligenceCriticalIncrease(CharacterStats.Pools pools, int enabled) =>
        enabled != 0 ? Math.Min(pools.Strength, pools.Intelligence) : 0;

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
            () => PlayerDiedAtEpoch(player, "life lost on critical strike", epoch)));
    }

    // "Your Critical Strikes do not deal extra Damage": the stat, and the two keystones whose text says the same
    // (Elemental Overload, Perfect Agony). Resolute and Precise Technique say "Never deal Critical Strikes", which is
    // CriticalProhibitedBy instead.
    public static bool CriticalHitsDealNoExtraDamage(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null)
    {
        bool Flag(uint key) => player.GetValueOrDefault(key) != 0 || (own?.GetValueOrDefault(key) ?? 0) != 0;
        return Flag(Stat.NoCriticalStrikeMultiplier)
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
            Player(Stat.KeystoneSharpAndBrittle) != 0 || Own(Stat.KeystoneSharpAndBrittle) != 0,
            extreme: Player(Stat.ExtremeLuckUnluck) != 0 || Own(Stat.ExtremeLuckUnluck) != 0);
    }

    public static bool CriticalProhibited(Player player, bool attack, IReadOnlyDictionary<uint, int>? own = null)
        => CriticalProhibitedBy(CharacterPlayerStats(player), attack, own);

    public static bool CriticalProhibitedBy(IReadOnlyDictionary<uint, int> player, bool attack,
        IReadOnlyDictionary<uint, int>? own)
    {
        bool Flag(uint key) => player.GetValueOrDefault(key) != 0 || (own?.GetValueOrDefault(key) ?? 0) != 0;
        return Flag(Stat.GlobalCannotCrit) || Flag(Stat.VirtualGlobalCannotCrit)
            // Resolute Technique and Precise Technique ("Never deal Critical Strikes"), and the attack-only cannot-crit.
            || attack && (Flag(Stat.CannotCriticalStrikeWithAttacks)
                || Flag(Stat.ResoluteTechnique) || Flag(Stat.KeystonePreciseTechnique));
    }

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

    internal static bool RollSecondaryCriticalStrike(Player player, int chance, IReadOnlyDictionary<uint, int> stats) =>
        RollCriticalStrikeCore(player, chance, out _, own: null, attack: false, spell: false, skillRoll: null,
            playerStats: stats, forced: false, random: null);

    static bool RollCriticalStrikeCore(Player player, int chance, out bool twice, IReadOnlyDictionary<uint, int>? own,
        bool attack, bool spell, SkillCriticalRoll? skillRoll, IReadOnlyDictionary<uint, int>? playerStats, bool forced, Random? random)
    {
        twice = false;
        if (attack && skillRoll?.GuaranteedAttackCritical == true)
            return !CriticalProhibitedBy(playerStats ?? CharacterPlayerStats(player), attack, own);
        if (!forced && chance <= 0 && !(playerStats is null
            ? BoundFateRotations.TryGetValue(player, out _)
            : playerStats.GetValueOrDefault(Stat.AlwaysCrit) != 0) && !HoldingFishingRod(player)) return false;
        playerStats ??= CharacterPlayerStats(player);
        if (AlwaysCritical(player, name => name is var key ? playerStats.GetValueOrDefault(key) : 0))
            return !CriticalProhibitedBy(playerStats, attack, own);
        if (chance <= 0) return false;
        int allowedChance = CriticalProhibitedBy(playerStats, attack, own) ? 0 : chance;
        if (allowedChance == 0) return false;
        random ??= player.CriticalRandom;
        int luck = skillRoll is null ? CriticalExtraRollsFor(player, playerStats, own) : 0;
        bool first = skillRoll?.Check(allowedChance, random) ?? CriticalStrikePolicy.Roll(allowedChance, random, luck);
        if (!spell || forced || !BifurcatesSpellCritical(playerStats, own)) return first;
        bool second = skillRoll?.CheckSecond(allowedChance, random) ?? CriticalStrikePolicy.Roll(allowedChance, random, luck);
        twice = first && second;
        return first || second;
    }

    static bool BifurcatesSpellCritical(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? own) =>
        player.GetValueOrDefault(Stat.SpellCriticalStrikesBifurcate) != 0 || (own?.GetValueOrDefault(Stat.SpellCriticalStrikesBifurcate) ?? 0) != 0;

    static int BifurcatedCriticalMultiplier(int multiplier, bool twice) => twice && multiplier > 100
        ? ActorScale.Saturate(100L + 2L * (multiplier - 100)) : multiplier;

    sealed record RetaliationCritical(double From, double Until, int Epoch);
    static readonly RuleTable<Player, RetaliationCritical> RetaliationCriticals = new();
    const uint RetaliationCriticalWindow = Stat.AlwaysCritOnNextNonChannellingAttackWithinXMsAfterBeingCrit;

    internal static void ArmRetaliationCritical(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (player.PlayerLife > 0 && stats.GetValueOrDefault(RetaliationCriticalWindow) is > 0 and var milliseconds)
            RetaliationCriticals.AddOrUpdate(player, new(now, now + milliseconds / 1000d, player.IncomingHitEpoch));
    }

    public static SkillCriticalRoll CaptureSkillCriticalRoll(Player player, ushort skillId) =>
        CaptureSkillCriticalRoll(player, skillId, acceptedAt: null);

    internal static SkillCriticalRoll CaptureSkillCriticalRoll(Player player, ushort skillId, double? acceptedAt)
    {
        var skills = SkillsFor(player);
        int effect = SkillEffectId(player, skillId) is { } id ? skills.EffectRow(id) : -1;
        bool ordinary = skillId == SkillCatalog.FirstSkillId;
        var gem = ordinary ? null : SupportedSkill(player, skillId);
        var own = ordinary ? skills.EffectStats(effect, 1).ToDictionary(kv => kv.Item1, kv => kv.Item2) : gem!.Stats;
        var stats = CharacterPlayerStats(player);
        int extraRolls = CriticalExtraRollsFor(player, stats, own);
        bool shieldBlock = !ordinary && stats.GetValueOrDefault(Stat.CountAsBlockingAttackFromShieldAttackFirstTarget) != 0
            && ShieldWeapon(player, skillId) is not null;
        bool guaranteed = false;
        if (acceptedAt is double now && RetaliationCriticals.TryGetValue(player, out var armed)
            && now >= armed.From && armed.Epoch == player.IncomingHitEpoch
            && (ordinary || skills.IsAttack(effect) && !skills.IsChannelled(effect)
                && PlacedKind(gem!) == (false, false) && !IsTotemSkill(player, skillId)))
        {
            RetaliationCriticals.Remove(player);
            guaranteed = now < armed.Until && stats.GetValueOrDefault(RetaliationCriticalWindow) > 0;
        }
        return new(extraRolls) { GuaranteedAttackCritical = guaranteed, BlocksFirstShieldTarget = shieldBlock };
    }

    // Baited Breath (always_crit_while_holding_fishing_rod): while holding a Fishing Rod every hit is a critical strike
    // without a roll, whatever its base chance; a cannot-crit prohibition still wins (wiki). The client's
    // virtual_always_crit calculator (0x1427625b0) reads the stat only for main_hand_weapon_type 15; PoB: CritChance
    // OVERRIDE 100.
    static bool AlwaysCritical(Player player, Func<uint, int> get) =>
        get(Stat.AlwaysCrit) != 0 || get(Stat.AlwaysCritWhileHoldingFishingRod) != 0 && HoldingFishingRod(player);

    // The chance the panel shows under it: 100% where the hit could crit at all; a 0% base still shows 0 although its
    // hits crit (wiki Baited Breath). Prohibited chances are already 0.
    static int DisplayedCriticalChance(Player player, int chance, Func<uint, int> get) =>
        chance > 0 && AlwaysCritical(player, get) ? 10_000 : chance;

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

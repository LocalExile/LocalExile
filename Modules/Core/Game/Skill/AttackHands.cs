using System.Runtime.CompilerServices;
using GameServer.Core.World;

/// <summary>Which weapon an attack use swings: the main hand, the off hand, or both at once.</summary>
public enum AttackHand : byte { Main, Off, Both }

/// <summary>
/// The hand each dual-wielded attack use swings (Agents/docs/protocol/11-skills.md, "Which hand swings").
/// The client picks it itself from the action: native melee selector <c>0x141b725a0</c> (the same rule as the projectile
/// selectors in Agents/docs/re/projectiles/hand-selection.md) asks the availability slot (<c>0x1419e7570</c>: bit 0 the
/// main hand's weapon class fits the skill, bit 1 the off hand's) and, when both fit, takes the main hand when the
/// action's sequence plus its result stage is even. The use's sequence is the client's own (C→S 0x24 / 0x190, echoed in
/// 0x1ab), so the server picks the same hand from it: no hand field is sent. The choice is recorded per connection at
/// the use's first question (its timing gate) so its attack time, hit, critical chance, accuracy and local modifiers
/// all come from one hand even if the equipment changes before the hit.
/// </summary>
public static class AttackHands
{
    const int Remembered = 16;

    sealed class Log
    {
        public readonly (ushort Skill, ushort Sequence, AttackHand Hand)[] Uses = new (ushort, ushort, AttackHand)[Remembered];
        public int Next, Count;
    }

    // Per connection, never on a shared object: the last few uses' hands.
    static readonly ConditionalWeakTable<Player, Log> Logs = new();

    /// <summary>A sequence the client allocated for its own action. The server's own uses (triggers, totems, an echo
    /// it forces) carry 0 or 0xffff: they do not alternate (the main hand when both fit) and are not recorded.</summary>
    public static bool ClientSequence(ushort sequence) => sequence is not (0 or 0xffff);

    /// <summary>The native parity rule for an action whose both hands fit: main hand when sequence + stage is even
    /// (<c>~(stage + low8(sequence)) &amp; 1</c>). A new use starts at stage 0.</summary>
    public static AttackHand Alternate(ushort sequence, int stage = 0) =>
        ((sequence + stage) & 1) == 0 ? AttackHand.Main : AttackHand.Off;

    /// <summary>The hand recorded for this use, or <paramref name="select"/>'s answer (given the sequence to alternate
    /// on, 0 for a server use) recorded now. The log's lock is a leaf: <paramref name="select"/> runs outside it, since
    /// it reads the skill and equipment under the connection's own locks, which a caller may already
    /// hold (a contact under its combat lock) or take later (a use's admission). When two threads select the same use
    /// at once, the first to record wins and both return its hand.</summary>
    public static AttackHand Resolve(Player player, ushort skill, ushort sequence, Func<ushort, AttackHand> select)
    {
        if (!ClientSequence(sequence)) return select(0);
        var log = Logs.GetValue(player, _ => new Log());
        lock (log)
            if (Recorded(log, skill, sequence) is { } known) return known;
        var hand = select(sequence);
        lock (log)
        {
            if (Recorded(log, skill, sequence) is { } raced) return raced;
            log.Uses[log.Next] = (skill, sequence, hand);
            log.Next = (log.Next + 1) % Remembered;
            log.Count = Math.Min(Remembered, log.Count + 1);
            return hand;
        }

        static AttackHand? Recorded(Log log, ushort skill, ushort sequence)
        {
            for (int i = 0; i < log.Count; i++)
                if (log.Uses[i].Skill == skill && log.Uses[i].Sequence == sequence) return log.Uses[i].Hand;
            return null;
        }
    }

    /// <summary>
    /// Whether a weapon class fits a skill, in the client's order (0x141ee8410 in the 3.29.3b notes): the skill's
    /// bow/non-melee/wand stats, the supports' weapon-family stats, then the ActiveSkills restriction list unless
    /// <c>ignore_skill_weapon_restrictions</c>. A shield or quiver is never a weapon here (the caller passes weapons only).
    /// </summary>
    public static bool Fits(string itemClass, int classRow, IReadOnlySet<int> allowed, Func<string, int> skill) =>
        Fits(itemClass, classRow, allowed, skill, allOneHandMelee: false);

    internal static bool Fits(string itemClass, int classRow, IReadOnlySet<int> allowed, Func<string, int> skill, bool allOneHandMelee)
    {
        if (skill("skill_can_only_use_non_melee_weapons") != 0 && itemClass is not ("Wand" or "Bow")) return false;
        if (skill("skill_can_only_use_bow") != 0 && itemClass != "Bow") return false;
        if (skill("supported_skill_can_only_use_wand") != 0 && itemClass != "Wand") return false;
        if (!allOneHandMelee && skill("supported_skill_can_only_use_axe_and_sword") != 0 && itemClass is not ("One Hand Sword"
            or "Thrusting One Hand Sword" or "One Hand Axe" or "Two Hand Sword" or "Two Hand Axe")) return false;
        if (!allOneHandMelee && skill("supported_skill_can_only_use_dagger_and_claw") != 0 && itemClass is not ("Claw" or "Dagger" or "Rune Dagger"))
            return false;
        if (!allOneHandMelee && skill("supported_skill_can_only_use_mace_and_staff") != 0 && itemClass is not ("One Hand Mace" or "Staff"
            or "Two Hand Mace" or "Sceptre" or "Warstaff")) return false;
        if (!allOneHandMelee && skill("supported_skill_can_only_use_axe_mace_and_staff") != 0 && itemClass is not ("One Hand Axe" or "One Hand Mace"
            or "Staff" or "Two Hand Axe" or "Two Hand Mace" or "Sceptre" or "Warstaff")) return false;
        return skill("ignore_skill_weapon_restrictions") != 0 || WeaponIdentity.Allows(allowed, classRow, allOneHandMelee);
    }

    /// <summary>The hand a use swings from which hands fit: both fit → <see cref="Alternate"/>, or
    /// <see cref="AttackHand.Both"/> for a skill with <c>skill_double_hits_when_dual_wielding</c>; one fits → that one.</summary>
    public static AttackHand Choose(bool mainFits, bool offFits, bool doubleHits, ushort sequence) =>
        mainFits && offFits ? doubleHits ? AttackHand.Both : Alternate(sequence)
        : offFits ? AttackHand.Off : AttackHand.Main;
}

public static partial class Game
{
    static bool OffHandInvertsElementalResistance(AttackHand hand, IReadOnlyDictionary<uint, int> stats) =>
        hand == AttackHand.Off && stats.GetValueOrDefault(Stat.OffHandTreatEnemyResistancesAsNegatedOnElementalDamageHit) != 0;

    public static int AttackSpeedIncrease(WeaponProfile weapons, Func<uint, int> Get)
    {
        long attackSpeed = (long)Get(Stat.AttackSpeedPlusPct) + Get(Stat.AttackAndCastSpeedPlusPct)
            + (weapons.Melee ? Get(Stat.MeleeAttackSpeedPlusPct) : 0)
            + (weapons.OneHandMelee ? Get(Stat.OneHandedMeleeAttackSpeedPlusPct) : 0)
            + (weapons.TwoHandMelee ? Get(Stat.TwoHandedMeleeAttackSpeedPlusPct) : 0)
            + (weapons.OneHand ? Get(Stat.OneHandedAttackSpeedPlusPct) : 0)
            + (weapons.Unarmed ? Get(Stat.UnarmedMeleeAttackSpeedPlusPct) : 0)
            + (weapons.Shield ? Get(Stat.AttackSpeedPlusPctWhileHoldingShield) + Get(Stat.ShieldAttackSpeedPlusPct) : 0)
            + (weapons.DualWield ? Get(Stat.AttackSpeedWhileDualWieldingPlusPct) : 0)
            + ActorScale.Saturate(AttackFamilySpeed(weapons, Get))
            + (weapons.Bow ? Get(Stat.BowAttackSpeedPlusPct) : 0)
            + (weapons.Staff ? Get(Stat.StaffAttackSpeedPlusPct) : 0);
        int castSpeedAsAttack = Get(Stat.UniqueHelmetCastSpeedPlusPctAppliesToAttackSpeedAtPctOfOriginalValue);
        if (castSpeedAsAttack != 0)
            attackSpeed = ActorScale.Saturate(attackSpeed + (long)castSpeedAsAttack * PanelStats.Of(Stat.CastSpeedPlusPct, Get) / 100);
        return ActorScale.Saturate(attackSpeed);
    }

    public static int InherentAttackSpeedMore(WeaponProfile weapons, Func<uint, int> get)
    {
        int dualWield = !weapons.DualWield && !weapons.Unarmed ? 0
            : (weapons.DualWield && get(Stat.DualWieldInherentBonusesAreDoubled) != 0)
              || (weapons.DualClaws && get(Stat.DualWieldInherentAttackSpeedIsDoubledWhileDualWieldingClaws) != 0)
            ? 20 : 10;
        int ring = get(Stat.LocalRingAttackSpeedPlusPctFinal);
        if (ring == 0) return dualWield;
        double factor = (1 + dualWield / 100d) * Math.Max(.01, 1 + ring / 100d);
        return (int)Math.Clamp(Math.Round((factor - 1) * 100d, MidpointRounding.AwayFromZero), -99, int.MaxValue);
    }
    /// <summary>The hand an attack gem's use swings (<see cref="AttackHands"/>), recorded at its first question.</summary>
    public static AttackHand AttackHandFor(Player player, ushort skillId, ushort sequence) =>
        skillId == SkillCatalog.FirstSkillId ? DefaultAttackHand(player, sequence)
        : AttackHands.Resolve(player, skillId, sequence, at => SelectAttackHand(player, skillId, at));

    /// <summary>The default attack's hand: it has no weapon restriction, so two melee weapons or two wands alternate.
    /// A wand beside a melee weapon keeps the main hand: the ranged and melee executors are separate.</summary>
    public static AttackHand DefaultAttackHand(Player player, ushort sequence) =>
        AttackHands.Resolve(player, SkillCatalog.FirstSkillId, sequence, at =>
        {
            var main = WeaponIn(player, ActiveMainHand(player));
            var off = EquippedOffhandWeaponFor(player);
            if (main is null)
                return off is null ? AttackHand.Main
                    : WeaponAttributeDamage.Armed(off) ? AttackHand.Off : AttackHands.Alternate(at);
            if (off is null) return AttackHand.Main;
            return main.WieldingWand == off.WieldingWand ? AttackHands.Alternate(at) : AttackHand.Main;
        });

    static AttackHand SelectAttackHand(Player player, ushort skillId, ushort sequence)
    {
        var gem = SupportedSkill(player, skillId);
        // A shield skill swings the shield (ShieldWeapon); a spell or a non-attack has no weapon hand.
        if (!SkillsFor(player).IsAttack(gem.Effect) || SkillsFor(player).IsSpell(gem.Effect) || ShieldWeapon(player, skillId) is not null)
            return AttackHand.Main;
        var (mainFits, offFits) = HandsFit(player, gem);
        int Own(string name) => Stats.Key(name) is uint key ? gem.Stats.GetValueOrDefault(key) : 0;
        // A channel's stages (Cyclone) share one use; which stage swings which hand is not traced, so a channel keeps the
        // main hand when both fit, as its interval does (SupportedChannelSeconds).
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        // Spectral Helix's attack clip overrides the sequence selector at 0x141b720e0. The native player action kept
        // the main hand with mixed weapons, dual swords and dual daggers. Trarthus chooses a hand at trap placement.
        if (effect == SpectralHelixEffect && mainFits) return AttackHand.Main;
        return AttackHands.Choose(mainFits, offFits, IsSwordstorm(effect) || LacerateEffect(effect)
            || Own("skill_double_hits_when_dual_wielding") != 0,
            SkillsFor(player).IsChannelled(gem.Effect) ? (ushort)0 : sequence);
    }

    /// <summary>Whether each active hand's weapon fits the skill (AttackHands.Fits). No main-hand weapon: the fists fit
    /// and the off hand does not swing. The off hand needs a weapon (not a shield or quiver) beside a main-hand weapon.</summary>
    public static (bool Main, bool Off) HandsFit(Player player, int effect, IReadOnlyDictionary<uint, int> skillStats) =>
        HandsFit(player, effect, skillStats, []);

    static (bool Main, bool Off) HandsFit(Player player, SupportedGem gem) =>
        HandsFit(player, gem.Effect, gem.Stats, gem.Supports);

    static (bool Main, bool Off) HandsFit(Player player, int effect, IReadOnlyDictionary<uint, int> skillStats,
        IReadOnlyList<GemSupports.Applied> supports)
    {
        bool SupportsAllow(int row, bool all)
        {
            for (int i = 0; i < supports.Count; i++)
                if (!WeaponIdentity.Allows(supports[i].Effect.Weapons, row, all)) return false;
            return true;
        }
        var main = ActiveMainHand(player);
        int Own(string name) => Stats.Key(name) is uint key ? skillStats.GetValueOrDefault(key) : 0;
        var allowed = SkillsFor(player).WeaponRestrictions(effect);
        bool Fits(string itemClass, int row, bool all) =>
            SupportsAllow(row, all) && AttackHands.Fits(itemClass, row, allowed, Own, all);
        var mods = ItemsFor(player).Mods;
        if (WeaponIn(player, main) is null || main?.Type is not { } mainType)
        {
            var soloOff = ActiveOffHand(player);
            if (soloOff?.Type is { } soloOffType && SkillsFor(player).WeaponBase(soloOffType.Row) is not null)
                return (false, Fits(soloOffType.Class, soloOffType.ClassRow,
                    WeaponIdentity.AllOneHandMelee(soloOff.Value.Item, mods)));
            bool mainFitsUnarmed = SupportsAllow(UnarmedClassRow, false);
            bool offFitsUnarmed = mainFitsUnarmed && IsHollowPalmUnencumbered(player)
                && AttackHands.Fits("", UnarmedClassRow, allowed, Own, false);
            return (mainFitsUnarmed, offFitsUnarmed);
        }
        var off = OffHandForAttack(main, ActiveOffHand(player), ItemsFor(player));
        bool mainFits = Fits(mainType.Class, mainType.ClassRow,
            WeaponIdentity.AllOneHandMelee(main.Value.Item, mods));
        bool offFits = off?.Type is { } offType && SkillsFor(player).WeaponBase(offType.Row) is not null
            && Fits(offType.Class, offType.ClassRow,
                WeaponIdentity.AllOneHandMelee(off.Value.Item, mods));
        return (mainFits, offFits);
    }

    /// <summary>The weapon a hand swings; the off hand falls back to the main hand when it no longer holds a weapon.</summary>
    public static SkillCatalog.Unarmed HandWeapon(Player player, AttackHand hand) =>
        hand == AttackHand.Off && EquippedOffhandWeaponFor(player) is { } off ? off : WeaponFor(player);

    /// <summary>The weapon override an off-hand swing passes where the main hand's is the default (null otherwise).</summary>
    public static SkillCatalog.Unarmed? OffHandSwing(Player player, AttackHand hand) =>
        hand == AttackHand.Off ? EquippedOffhandWeaponFor(player) : null;

    // Viper Strike of the Mamba (ViperStrikeAltX) strikes with both weapons simultaneously like Dual Strike -> Math.Max reach.
    internal static bool IsViperStrikeEffect(string? effectId) =>
        effectId is "ViperStrike" or "ViperStrikeAltY" or "ViperStrikeRoyale";

    /// <summary>Melee strike reach for a hand: Viper Strike alternates weapon ranges when dual wielding;
    /// other dual-wield both-weapon attacks (Dual Strike, etc.) always use the longer weapon's range.</summary>
    public static int HandMeleeSkillReach(Player player, int effect, AttackHand hand, ushort sequence,
        IReadOnlyDictionary<uint, int>? skillStats = null, SkillCatalog.Unarmed? weapon = null)
    {
        if (hand != AttackHand.Both || OffhandWeaponFor(player) is not { } off)
            return MeleeSkillReach(player, weapon ?? HandWeapon(player, hand), effect, skillStats);
        var main = WeaponFor(player);
        if (IsViperStrikeEffect(SkillsFor(player).EffectId(effect)))
        {
            ushort selector = AttackHands.ClientSequence(sequence) ? sequence : (ushort)0;
            var chosen = AttackHands.Alternate(selector) == AttackHand.Off ? off : main;
            return MeleeSkillReach(player, chosen, effect, skillStats);
        }
        return Math.Max(MeleeSkillReach(player, main, effect, skillStats), MeleeSkillReach(player, off, effect, skillStats));
    }

    /// <summary>The swinging hand's weapon base critical chance with its local modifiers (WeaponProfile.Critical for
    /// the main hand).</summary>
    public static int HandWeaponCritical(Player player, AttackHand hand) => HandWeaponCritical(player, hand, null);

    static int HandWeaponCritical(Player player, AttackHand hand, IReadOnlyDictionary<uint, int>? playerStats)
    {
        if (hand != AttackHand.Off || EquippedOffhandWeaponFor(player) is not { } off)
            return WeaponProfileFor(player, activeSet: true).Critical;
        if (!WeaponAttributeDamage.Armed(off))
            return OffHandWeaponCriticalBase(0, null, playerStats ?? CharacterPlayerStats(player));
        if ((OffHandForAttack(player) ?? ActiveOffHand(player))?.Type is not { } type)
            return WeaponProfileFor(player, activeSet: true).Critical;
        // The off-hand weapon's sources are already its qualified local stats (WeaponIn), as HandLocalStats gives them.
        var local = off.LocalSources;
        return OffHandWeaponCriticalBase(ItemsFor(player).WeaponCritical(type), local, playerStats ?? CharacterPlayerStats(player));
    }

    static int OffHandWeaponCriticalBase(int weaponBase, IReadOnlyDictionary<uint, int>? local, IReadOnlyDictionary<uint, int> playerStats) =>
        ActorScale.Saturate((long)AddedBaseCriticalStrike.LocalWeaponChance(weaponBase,
                local?.GetValueOrDefault(Stat.LocalCriticalStrikeChance) ?? 0,
                local?.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPct) ?? 0,
                (local?.GetValueOrDefault(Stat.LocalWeaponCritChanceIs100) ?? 0) != 0)
            + playerStats.GetValueOrDefault(Stat.AdditionalOffHandCriticalStrikeChanceWhileDualWielding)
            + playerStats.GetValueOrDefault(Stat.AdditionalOffHandCriticalStrikeChancePermyriad));

    /// <summary>The off-hand swing's weapon base critical chance for the target-conditional chances (null: the main
    /// hand's, also for both hands at once).</summary>
    public static int? SwingWeaponCritical(Player player, AttackHand hand) => SwingWeaponCritical(player, hand, null);

    static int? SwingWeaponCritical(Player player, AttackHand hand, IReadOnlyDictionary<uint, int>? playerStats) =>
        hand == AttackHand.Off && EquippedOffhandWeaponFor(player) is not null ? HandWeaponCritical(player, hand, playerStats) : null;

    /// <summary>The default attack's accuracy for the swinging hand, Blind included (PlayerAccuracy for the main hand);
    /// the off hand swaps in its local accuracy (WeaponAccuracyFor), as its panel row does.</summary>
    public static int HandAccuracy(Player player, AttackHand hand, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        HandAccuracy(player, hand, playerStats, extraIncreased: 0);

    internal static int HandAccuracy(Player player, AttackHand hand, IReadOnlyDictionary<uint, int>? playerStats, long extraIncreased) =>
        hand == AttackHand.Off && EquippedOffhandWeaponFor(player) is { } off
            ? WeaponAccuracyFor(player, off, playerStats ?? CharacterPlayerStats(player), null, effect: -1, extraIncreased)
            : WeaponAccuracyFor(player, null, playerStats ?? CharacterPlayerStats(player), null, effect: -1, extraIncreased);

    static long AttackCriticalIncreaseForAccuracy(CharacterStats.Pools pools, int per200Accuracy, int accuracy) =>
        // The shared pool already includes the main-hand contribution.
        pools.CriticalStrikeChancePct + (long)per200Accuracy
            * (Math.Max(0, accuracy) / 200 - Math.Max(0, pools.Accuracy) / 200);

    static long HandAttackCriticalIncrease(Player player, AttackHand hand, IReadOnlyDictionary<uint, int> playerStats)
    {
        int per200Accuracy = playerStats.GetValueOrDefault(Stat.AttackCriticalStrikeChancePlusPctPer200AccuracyRating);
        if (per200Accuracy == 0) return player.Pools.CriticalStrikeChancePct;
        var off = hand == AttackHand.Off ? EquippedOffhandWeaponFor(player) : null;
        if (off is null && !WeaponProfileFor(player, activeSet: true).DualWield)
            return player.Pools.CriticalStrikeChancePct;
        return AttackCriticalIncreaseForAccuracy(player.Pools, per200Accuracy, WeaponAccuracyFor(player, off, playerStats));
    }

    /// <summary>The default attack's critical chance with the swinging hand (Pools.AttackCriticalStrikeChance is the
    /// main hand's): the off-hand weapon's own base, local modifiers and accuracy-scaled increases.</summary>
    public static int HandAttackCriticalChance(Player player, AttackHand hand, IReadOnlyDictionary<uint, int> playerStats) =>
        HandAttackCriticalChance(player, hand, playerStats, extraBaseCrit: 0);

    internal static int HandAttackCriticalChance(Player player, AttackHand hand, IReadOnlyDictionary<uint, int> playerStats,
        int extraBaseCrit, long extraIncreasedCrit = 0)
    {
        var equipped = WeaponProfileFor(player, activeSet: true);
        var weapon = AttackWeaponProfile(equipped, HandWeapon(player, hand));
        bool main = hand != AttackHand.Off || EquippedOffhandWeaponFor(player) is null;
        if (main && playerStats.GetValueOrDefault(Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance) != 0
            && extraIncreasedCrit == 0)
            return player.Pools.AttackCriticalStrikeChance;
        if (main && weapon == equipped && extraIncreasedCrit == 0 && extraBaseCrit == 0)
            return player.Pools.AttackCriticalStrikeChance;
        int PlayerStat(uint key) => playerStats.GetValueOrDefault(key);
        int RawCritical(uint key) => IsCriticalProhibition(key) ? 0 : PlayerStat(key);
        long familyIncrease = weapon == equipped ? 0
            : AttackBaseCriticalStrike.IncreasedSum(weapon, key => RawCritical(key))
                - AttackBaseCriticalStrike.IncreasedSum(equipped, key => RawCritical(key));
        var off = hand == AttackHand.Off ? EquippedOffhandWeaponFor(player) : null;
        int weaponBase = off is not null ? HandWeaponCritical(player, hand, playerStats) : weapon.Critical;
        int unarmedOffBonus = off is not null && !WeaponAttributeDamage.Armed(off) ? weaponBase : 0;
        int basis = ActorScale.Saturate(
            (long)AttackBaseCriticalStrike.OfMainHand(!weapon.Unarmed, weaponBase, RawCritical)
            + unarmedOffBonus + extraBaseCrit);
        long increased = HandAttackCriticalIncrease(player, hand, playerStats) + familyIncrease + extraIncreasedCrit
            + JewelRound5AttackCriticalChanceBonusPct(playerStats, hand);
        int chance = AttackBaseCriticalStrike.ChanceOfBase(basis, increased, RawCritical,
            skill: null, meleeMore: SecondSightCriticalMore(player, playerStats, off?.Melee ?? (weapon.Unarmed || weapon.Melee)));
        return DisplayedCriticalChance(player, chance, RawCritical);
    }

    internal static WeaponProfile AttackWeaponProfile(WeaponProfile equipped, SkillCatalog.Unarmed weapon)
    {
        if (!equipped.DualWield || weapon.ItemClass is null) return equipped;
        return WithAttackFamily(equipped, weapon.ItemClass, weapon.LocalSources);
    }

    public static WeaponProfile WithAttackFamily(WeaponProfile equipped, string? itemClass,
        IReadOnlyDictionary<uint, int>? local)
    {
        string? family = WeaponTypeDamage.FamilyOf(itemClass);
        bool allMelee = WeaponIdentity.AllOneHandMelee(local);
        return equipped with
        {
            Axe = allMelee || family == "axe",
            Sword = allMelee || family == "sword",
            Mace = allMelee || family == "mace",
            Claw = allMelee || family == "claw",
            Dagger = allMelee || family == "dagger",
            Wand = family == "wand",
        };
    }

    static long AttackFamilySpeed(WeaponProfile weapons, Func<uint, int> get) =>
        (weapons.Axe ? (long)get(Stat.AxeAttackSpeedPlusPct) : 0)
        + (weapons.Sword ? get(Stat.SwordAttackSpeedPlusPct) : 0)
        + (weapons.Mace ? get(Stat.MaceAttackSpeedPlusPct) : 0)
        + (weapons.Claw ? get(Stat.ClawAttackSpeedPlusPct) : 0)
        + (weapons.Dagger ? get(Stat.DaggerAttackSpeedPlusPct) : 0)
        + (weapons.Wand ? get(Stat.WandAttackSpeedPlusPct) : 0);

    public static long GlobalCriticalIncrease(WeaponProfile weapons, Func<uint, int> get) =>
        (long)get(Stat.CriticalStrikeChancePlusPct)
        + (weapons.Shield ? get(Stat.CriticalStrikeChanceWhileWieldingShieldPlusPct) : 0)
        + (weapons.Bow ? get(Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingBow) : 0)
        + (weapons.Staff ? get(Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingStaff) : 0);

    static long ClampLong(Int128 value) => (long)Int128.Clamp(value, long.MinValue, long.MaxValue);

    public static int SecondaryCriticalChance(int? basePerMyriad, WeaponProfile weapons,
        Func<uint, int> player, Func<uint, int>? skill = null, bool herald = false, long extraIncrease = 0,
        int extraBaseCrit = 0) =>
        SecondaryCriticalChance(basePerMyriad, weapons, player, skill, herald, (Int128)extraIncrease, extraBaseCrit);

    static int SecondaryCriticalChance(int? basePerMyriad, WeaponProfile weapons,
        Func<uint, int> player, Func<uint, int>? skill, bool herald, Int128 extraIncrease, int extraBaseCrit)
    {
        int Own(uint name) => skill?.Invoke(name) ?? 0;
        if (basePerMyriad is null or < 0
            || player(Stat.GlobalCannotCrit) != 0 || Own(Stat.GlobalCannotCrit) != 0
            || player(Stat.VirtualGlobalCannotCrit) != 0 || Own(Stat.VirtualGlobalCannotCrit) != 0)
            return 0;
        long basis = (long)basePerMyriad.Value + extraBaseCrit
            + player(AddedBaseCriticalStrike.Generic) + Own(AddedBaseCriticalStrike.Generic)
            + (herald ? player(Stat.AdditionalCriticalStrikeChancePermyriadWithHeraldSkills) : 0);
        if (basis <= 0) return 0;
        Int128 increased = (Int128)GlobalCriticalIncrease(weapons, player)
            + Own(Stat.CriticalStrikeChancePlusPct) + extraIncrease;
        return CriticalChanceFinal.Project(basis, ClampLong(increased), player, skill);
    }

    public static long SpellCriticalIncrease(WeaponProfile weapons, Func<uint, int> get) =>
        GlobalCriticalIncrease(weapons, get) + get(Stat.SpellCriticalStrikeChancePlusPct);

    public static long AttackCriticalMultiplierBonus(WeaponProfile weapons, Func<uint, int> get) =>
        (long)get(Stat.BaseCriticalStrikeMultiplierPlus) + get(Stat.AttackCriticalStrikeMultiplierPlus)
        + (weapons.Melee ? (long)get(Stat.Of("melee_critical_strike_multiplier_+")) + get(Stat.MeleeWeaponCriticalStrikeMultiplierPlus) : 0)
        + (weapons.OneHandMelee ? get(Stat.OneHandedMeleeCriticalStrikeMultiplierPlus) : 0)
        + (weapons.TwoHandMelee ? get(Stat.TwoHandedMeleeCriticalStrikeMultiplierPlus) : 0)
        + (weapons.DualWield ? get(Stat.CriticalStrikeMultiplierWhileDualWieldingPlus) : 0)
        + AttackFamilyCriticalMultiplier(weapons, get)
        + (weapons.Bow ? (long)get(Stat.BowCriticalStrikeMultiplierPlus) + get(Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingBow) : 0)
        + (weapons.Staff ? (long)get(Stat.StaffCriticalStrikeMultiplierPlus) + get(Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingStaff) : 0)
        + (get(Stat.TinctureApplied) != 0 ? get(Stat.CriticalStrikeMultiplierPlusWithTincturedWeapons) : 0);

    public static long GlobalCriticalMultiplierBonus(WeaponProfile weapons, Func<uint, int> get) =>
        (long)get(Stat.BaseCriticalStrikeMultiplierPlus)
        + Slayer.CritMultiplierFromNearby(get)
        + (weapons.Bow ? get(Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingBow) : 0)
        + (weapons.Staff ? get(Stat.GlobalCriticalStrikeMultiplierPlusWhileHoldingStaff) : 0);

    public static long SpellCriticalMultiplierBonus(WeaponProfile weapons, Func<uint, int> get) =>
        GlobalCriticalMultiplierBonus(weapons, get)
        + get(Stat.BaseSpellCriticalStrikeMultiplierPlus) + get(Stat.SpellCriticalStrikeMultiplierPlus);

    static long AttackFamilyCriticalMultiplier(WeaponProfile weapons, Func<uint, int> get) =>
        (weapons.Axe ? (long)get(Stat.AxeCriticalStrikeMultiplierPlus) : 0)
        + (weapons.Sword ? get(Stat.SwordCriticalStrikeMultiplierPlus) : 0)
        + (weapons.Mace ? get(Stat.MaceCriticalStrikeMultiplierPlus) : 0)
        + (weapons.Claw ? get(Stat.ClawCriticalStrikeMultiplierPlus) : 0)
        + (weapons.Dagger ? (long)get(Stat.Of("dagger_critical_strike_multiplier_+")) + get(Stat.CriticalStrikeMultiplierWithDaggerPlus) : 0)
        + (weapons.Wand ? get(Stat.WandCriticalStrikeMultiplierPlus) : 0);

    static int AttackSpeedWithDelta(CharacterStats.Pools pools, WeaponProfile weapons,
        IReadOnlyDictionary<uint, int> stats, int speed, long bonus)
    {
        if (bonus == 0) return speed;
        long delta = pools.AttackSpeedIncreasedPct is not null
            ? (long)pools.AttackSpeedWithIncrease(bonus) - pools.AttackSpeedPct
            : (long)Math.Round(bonus * (1 + InherentAttackSpeedMore(weapons, stats.GetValueOrDefault) / 100d));
        return ActorScale.Saturate((long)speed + delta);
    }

    /// <summary>Increased attack speed exclusive to the off hand, before inherent dual-wield multipliers.</summary>
    public static int OffHandAttackSpeedBonus(WeaponProfile weapons, Func<uint, int> get)
    {
        long bonus = get(Stat.BaseOffHandAttackSpeedPlusPct);
        if (!weapons.DualWield) return (int)bonus;
        bonus += get(Stat.OffHandAttackSpeedPlusPctWhileDualWielding);
        int different = get(Stat.OffHandAttackSpeedPlusPctWhileWieldingTwoWeaponTypes);
        if (different != 0 && WeaponIdentity.WieldingDifferentTypes(get))
            bonus += different;
        return ActorScale.Saturate(bonus);
    }

    static int DefaultOffHandAttackSpeedPct(CharacterStats.Pools pools, WeaponProfile weapons, SkillCatalog.Unarmed off,
        IReadOnlyDictionary<uint, int> stats, int speed, int accuracyDelta, bool includeUnarmedMelee = true)
    {
        var selected = AttackWeaponProfile(weapons, off);
        bool unarmedMelee = includeUnarmedMelee && off is { ItemClass: null, Melee: true };
        Func<uint, int>? get = selected != weapons || unarmedMelee ? stats.GetValueOrDefault : null;
        long family = selected == weapons ? 0
            : AttackFamilySpeed(selected, get!) - AttackFamilySpeed(weapons, get!);
        long unarmedClaw = unarmedMelee ? UnarmedClawAttackSpeed(get!) : 0;
        double extraMore = unarmedMelee ? UnarmedMeleeAttackSpeedMultiplier(get!) : 1.0;
        return DefaultOffHandAttackSpeedPctCore(pools, weapons, stats, get, speed,
            ActorScale.Saturate(family + accuracyDelta + unarmedClaw), extraMore);
    }

    /// <summary>The off hand's final attack speed percentage for the default attack: the shared main-hand bucket plus
    /// off-hand-only increased attack speed scaled by the inherent dual-wield more multiplier. Neither hand strips
    /// <c>local_attack_speed_+%</c>, because <c>main_hand_attack_speed_+%</c> does not carry it.</summary>
    internal static int DefaultOffHandAttackSpeedPct(CharacterStats.Pools pools, WeaponProfile weapons,
        IReadOnlyDictionary<uint, int> stats, int mainHandSpeedPct, int accuracySpeedDelta = 0) =>
        DefaultOffHandAttackSpeedPctCore(pools, weapons, stats, null, mainHandSpeedPct, accuracySpeedDelta, 1.0);

    static int DefaultOffHandAttackSpeedPctCore(CharacterStats.Pools pools, WeaponProfile weapons,
        IReadOnlyDictionary<uint, int> stats, Func<uint, int>? get, int mainHandSpeedPct, int accuracySpeedDelta,
        double extraMore)
    {
        // accuracySpeedDelta: Undeniable's increase from the off hand's own accuracy (AccuracyAttackSpeedDelta).
        int bonus = ActorScale.Saturate(
            (long)OffHandAttackSpeedBonus(weapons, get ?? stats.GetValueOrDefault) + accuracySpeedDelta);
        int speed = AttackSpeedWithDelta(pools, weapons, stats, mainHandSpeedPct, bonus);
        if (stats.GetValueOrDefault(Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal) is int coveredMore and not 0)
            speed = SkillAttackTiming.FinalSpeedPercent(speed, Math.Max(.01, 1 + coveredMore / 100d));
        double factor = extraMore * SkillAttackTiming.SelfUsedAttackFactor(weapons.Melee, stats)
            * EchoingShrineAttackSpeedMultiplier(stats);
        return factor == 1 ? speed : SkillAttackTiming.FinalSpeedPercent(speed, factor);
    }

    static double EchoingShrineAttackSpeedMultiplier(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.EchoingShrineAttackSpeedPlusPctFinal) is int more and not 0
            ? Math.Max(.01, 1 + more / 100d) : 1;

    static double OffHandRunegraftSpeedMultiplier(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(.01, 1 + stats.GetValueOrDefault(Stat.RunegraftOffhandAttackSpeedPlusPctFinal) / 100d);

    internal static int DefaultMainHandFamilySpeedPct(Player player, WeaponProfile equipped, SkillCatalog.Unarmed main,
        IReadOnlyDictionary<uint, int> stats, int speed)
    {
        var selected = AttackWeaponProfile(equipped, main);
        if (selected == equipped) return speed;
        long delta = AttackFamilySpeed(selected, stats.GetValueOrDefault)
            - AttackFamilySpeed(equipped, stats.GetValueOrDefault)
            + AccuracyAttackSpeedDelta(player, stats, null, null, effect: -1);
        return AttackSpeedWithDelta(player.Pools, equipped, stats, speed, delta);
    }

    /// <summary>The default attack's attack time with the swinging hand, before the action factor: the off hand's own
    /// duration at the off-hand increased speed, as its panel row.</summary>
    public static double DefaultAttackSeconds(Player player, AttackHand hand, IReadOnlyDictionary<uint, int> playerStats)
    {
        var main = WeaponFor(player);
        var profile = WeaponProfileFor(player, activeSet: true);
        if (hand != AttackHand.Off || EquippedOffhandWeaponFor(player) is not { } off)
        {
            int speed = DefaultMainHandFamilySpeedPct(player, profile, main, playerStats, main.IncreasedAttackSpeed(playerStats));
            speed = DefaultMainHandAttackSpeed(player.Pools, main, playerStats, speed);
            return Math.Max(TickSeconds, main.AttackMs / 1000d / Math.Max(0.01, 1 + speed / 100d));
        }
        int offSpeed = DefaultOffHandAttackSpeedPct(player.Pools, profile, off,
            playerStats, main.IncreasedAttackSpeed(playerStats), AccuracyAttackSpeedDelta(player, playerStats, off, null, effect: -1));
        return Math.Max(TickSeconds,
            DualWieldPanel.OffHandSeconds(off, offSpeed) / OffHandRunegraftSpeedMultiplier(playerStats));
    }

    static int UnarmedClawAttackSpeed(Func<uint, int> get) =>
        get(Stat.ModifiersToClawAttackSpeedAlsoAffectUnarmedMeleeAttackSpeed) != 0
            ? get(Stat.ClawAttackSpeedPlusPct) : 0;

    static long ResolvedUnarmedAttackSpeedIncrease(CharacterStats.Pools pools, Func<uint, int> get,
        int skillSpeed = 0, int skillSpeedAfterMore = 0)
    {
        int claw = UnarmedClawAttackSpeed(get);
        return claw == 0 ? skillSpeedAfterMore
            : (long)pools.AttackSpeedWithIncrease((long)claw + skillSpeed) - pools.AttackSpeedPct;
    }

    // Keep the snapshot's timed speed. Claw increases join the pool first, so every final multiplier scales them
    // too, and the unarmed melee ones scale the resulting speed.
    internal static int DefaultMainHandAttackSpeed(CharacterStats.Pools pools, SkillCatalog.Unarmed weapon,
        IReadOnlyDictionary<uint, int> stats, int speed)
    {
        bool unarmed = weapon is { ItemClass: null, Melee: true };
        if (unarmed)
            speed = ActorScale.Saturate(speed + ResolvedUnarmedAttackSpeedIncrease(pools, stats.GetValueOrDefault));
        int handMore = stats.GetValueOrDefault(Stat.MainHandAttackSpeedPlusPctFinal);
        if (handMore != 0) speed = SkillAttackTiming.FinalSpeedPercent(speed, Math.Max(.01, 1 + handMore / 100d));
        if (stats.GetValueOrDefault(Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal) is int coveredMore and not 0)
            speed = SkillAttackTiming.FinalSpeedPercent(speed, Math.Max(.01, 1 + coveredMore / 100d));
        if (!unarmed)
        {
            double factor = SkillAttackTiming.SelfUsedAttackFactor(weapon.Melee, stats)
                * EchoingShrineAttackSpeedMultiplier(stats);
            return factor == 1 ? speed : SkillAttackTiming.FinalSpeedPercent(speed, factor);
        }
        double mult = UnarmedMeleeAttackSpeedMultiplier(stats.GetValueOrDefault)
            * SkillAttackTiming.SelfUsedAttackFactor(melee: true, stats)
            * EchoingShrineAttackSpeedMultiplier(stats);
        if (mult == 1.0) return speed;
        return SkillAttackTiming.FinalSpeedPercent(speed, mult);
    }

    internal static double UnarmedMeleeAttackSpeedMultiplier(Func<uint, int> get)
    {
        double mult = 1.0;
        if (get(Stat.UniqueBodyArmourUnarmedMeleeAttackSpeedPlusPctFinal) is not 0 and var bodyMore)
            mult *= Math.Max(.01, 1 + bodyMore / 100d);
        if (get(Stat.HollowPalmTechniqueMeleeSkillAttackSpeedPlusPctFinalFromKeystone) is not 0 and var keystoneMore)
            mult *= Math.Max(.01, 1 + keystoneMore / 100d);
        return mult;
    }

    /// <summary>The default attack's time for this use (its recorded hand), before the action factor.</summary>
    public static double DefaultAttackSeconds(Player player, ushort sequence, IReadOnlyDictionary<uint, int> playerStats) =>
        DefaultAttackSeconds(player, DefaultAttackHand(player, sequence), playerStats);

    /// <summary>A supported attack's time with a hand. Both hands at once: the average of the two weapons' times
    /// (Path of Building's harmonic mean of the two speeds), or the off hand's alone with
    /// <c>dual_strike_off_hand_weapon_determines_attack_time</c>, then <c>viper_strike_dual_wield_attack_speed_+%_final</c>.</summary>
    public static double SupportedAttackSeconds(Player player, ushort skillId, AttackHand hand) =>
        AttackSecondsForHand(player, skillId, hand, startingPair: false);

    // With a source, the storm keeps the gem and supports it was made with (they may have left their sockets since),
    // while the weapon and the character's stats are the current ones.
    static double WeaponStormAttackSeconds(Player player, ushort skillId, AttackHand hand, SupportedGem? source = null) =>
        AttackSecondsForHand(player, skillId, hand, startingPair: false, includeActionSpeed: false, source: source);

    static double StartingAttackSeconds(Player player, ushort skillId, ushort sequence) =>
        AttackSecondsForHand(player, skillId, AttackHandFor(player, skillId, sequence), startingPair: true);

    static double AttackSecondsForHand(Player player, ushort skillId, AttackHand hand, bool startingPair,
        int? doubleStrikeStages = null, bool selfUsed = true, bool includeActionSpeed = true, SupportedGem? source = null)
    {
        double Seconds(SkillCatalog.Unarmed? weapon) =>
            SupportedAttackTiming(player, skillId, weapon, clampToTick: true, proxy: false,
                doubleStrikeStages: doubleStrikeStages, startingPair: startingPair, selfUsed: selfUsed, includeActionSpeed: includeActionSpeed,
                source: source).Seconds;
        if (hand == AttackHand.Main || EquippedOffhandWeaponFor(player) is not { } off) return Seconds(null);
        double offSeconds = Seconds(off);
        if (hand == AttackHand.Off) return offSeconds;
        int Own(string name) => Stats.Key(name) is uint key ? (source ?? SupportedSkill(player, skillId)).Stats.GetValueOrDefault(key) : 0;
        double seconds = Own("dual_strike_off_hand_weapon_determines_attack_time") != 0 ? offSeconds
            : (Seconds(null) + offSeconds) / 2;
        return Math.Max(TickSeconds, seconds / Math.Max(.01, 1 + Own("viper_strike_dual_wield_attack_speed_+%_final") / 100.0));
    }

    /// <summary>A supported attack's time for this use (its recorded hand).</summary>
    public static double SupportedAttackSeconds(Player player, ushort skillId, ushort sequence) =>
        SupportedAttackSeconds(player, skillId, AttackHandFor(player, skillId, sequence));

    /// <summary>The swing's hit for a supported attack with a hand. Both hands: each weapon's hit, the main hand's with
    /// <c>active_skill_main_hand_weapon_damage_+%_final</c>, added into one hit ("dealing the damage of both in one
    /// strike", ActiveSkills dual_strike), then the skill's dual-wield more multipliers. One hand while dual wielding still
    /// takes <c>active_skill_merged_damage_+%_final_while_dual_wielding</c> (Cleave's 40% less).</summary>
    public static DamagePacket SupportedSwingHit(Player player, ushort skillId, AttackHand hand,
        Func<SkillCatalog.Unarmed?, DamagePacket> hit)
    {
        var gem = SupportedSkill(player, skillId);
        if (!SkillsFor(player).IsAttack(gem.Effect) || SkillsFor(player).IsSpell(gem.Effect)) return hit(null);
        var (mainMore, dualMore) = HandDamageMore(player, gem.Stats);
        var off = EquippedOffhandWeaponFor(player);
        DamagePacket swing;
        if (hand == AttackHand.Both && off is not null)
        {
            swing = Scaled(hit(null), mainMore);
            foreach (var (type, range) in hit(off).Components) swing = swing.Add(type, range);
        }
        else swing = hand == AttackHand.Off && off is not null ? hit(off) : Scaled(hit(null), mainMore);
        return Scaled(swing, dualMore);

        static DamagePacket Scaled(DamagePacket packet, double more) => more == 1 ? packet : packet.Scale(more);
    }

    /// <summary>A skill's more multipliers by hand: <c>active_skill_main_hand_weapon_damage_+%_final</c> on the main
    /// hand's hit, and while dual wielding <c>active_skill_merged_damage_+%_final_while_dual_wielding</c> and
    /// <c>viper_strike_dual_wield_damage_+%_final</c> on the whole use (Path of Building's MainHandAttack and DualWielding
    /// conditions).</summary>
    public static (double MainHand, double DualWielding) HandDamageMore(Player player, IReadOnlyDictionary<uint, int> skillStats)
    {
        int Own(string name) => Stats.Key(name) is uint key ? skillStats.GetValueOrDefault(key) : 0;
        double main = Math.Max(0, 1 + Own("active_skill_main_hand_weapon_damage_+%_final") / 100.0);
        double dual = WeaponProfileFor(player, activeSet: true).DualWield
            ? Math.Max(0, 1 + Own("active_skill_merged_damage_+%_final_while_dual_wielding") / 100.0)
                * Math.Max(0, 1 + Own("viper_strike_dual_wield_damage_+%_final") / 100.0) : 1;
        return (main, dual);
    }

    /// <summary>Which hands a skill's panel shows (its Off Hand rows only when the off hand swings it).</summary>
    public static AttackHand PanelHands(Player player, ushort skillId)
    {
        var gem = SupportedSkill(player, skillId);
        var (mainFits, offFits) = HandsFit(player, gem);
        if (mainFits && SkillsFor(player).EffectId(gem.Effect) == SpectralHelixEffect) return AttackHand.Main;
        int Own(string name) => Stats.Key(name) is uint key ? gem.Stats.GetValueOrDefault(key) : 0;
        return !offFits ? AttackHand.Main : !mainFits ? AttackHand.Off
            : Own("skill_double_hits_when_dual_wielding") != 0 ? AttackHand.Both : AttackHand.Off;
    }

    /// <summary>Combined critical strike chance for a dual-wield both-weapon hit: crits if either hand crits
    /// (<c>1 - (1 - p_main) * (1 - p_off)</c> in basis points 0..10000).</summary>
    public static int CombinedBothHandCriticalChance(int main, int off)
    {
        int m = Math.Clamp(main, 0, 10_000);
        int o = Math.Clamp(off, 0, 10_000);
        return (int)Math.Clamp(Math.Round(m + o - (long)m * o / 10_000.0, MidpointRounding.AwayFromZero), 0, 10_000);
    }

    /// <summary>A supported attack's critical chance with a hand; both hands at once combine both hands'
    /// independent crit probabilities (crits if either hand crits).</summary>
    public static int SupportedCriticalChance(Player player, ushort skillId, AttackHand hand) =>
        SupportedCriticalChance(player, skillId, hand, hand != AttackHand.Main && EquippedOffhandWeaponFor(player) is not null
            ? HandWeaponCritical(player, AttackHand.Off) : null);

    /// <summary><see cref="SupportedCriticalChance(Player, ushort, AttackHand)"/> with the off-hand weapon's base
    /// critical chance read once by the caller (null: no off-hand weapon), for a sweep that asks per victim.</summary>
    public static int SupportedCriticalChance(Player player, ushort skillId, AttackHand hand, int? offCritical) =>
        SupportedCriticalChance(player, skillId, hand, offCritical, 0, extraBaseCrit: 0);

    static int SupportedCriticalChance(Player player, ushort skillId, AttackHand hand, int? offCritical,
        long extraIncrease, int extraBaseCrit = 0) => (hand, offCritical) switch
        {
            (AttackHand.Off, int off) => SupportedCriticalChanceFor(player, skillId, false, extraIncrease, off, extraBaseCrit),
            (AttackHand.Both, int off) => CombinedBothHandCriticalChance(
                SupportedCriticalChanceFor(player, skillId, false, extraIncrease, null, extraBaseCrit),
                SupportedCriticalChanceFor(player, skillId, false, extraIncrease, off, extraBaseCrit)),
            _ => SupportedCriticalChanceFor(player, skillId, false, extraIncrease, null, extraBaseCrit),
        };

    /// <summary>A supported attack's accuracy with a hand: the off hand's local accuracy in the main hand's place.
    /// Both hands at once use the main hand's (one hit, one evasion roll).</summary>
    public static AttackAccuracyProfile SupportedAccuracy(Player player, ushort skillId, AttackHand hand) =>
        SupportedAccuracy(player, skillId, hand, extraIncreased: 0);

    internal static AttackAccuracyProfile SupportedAccuracy(Player player, ushort skillId, AttackHand hand, long extraIncreased)
    {
        var accuracy = SupportedAccuracy(player, skillId, extraIncreased);
        if (hand != AttackHand.Off || EquippedOffhandWeaponFor(player) is not { } off) return accuracy;
        var gem = SupportedSkill(player, skillId);
        var playerStats = CharacterPlayerStats(player);
        return AttackAccuracyProfile.From(player.Pools, playerStats, Stats, gem.Stats, off.LocalSources)
            with { Rating = WeaponAccuracyFor(player, off, playerStats, gem.Stats, gem.Effect, extraIncreased) };
    }

    /// <summary>The swinging hand's local modifiers (on-hit chances, leech, penetration): the main hand's for both
    /// hands at once.</summary>
    public static IReadOnlyDictionary<uint, int>? HandLocalSources(Player player, AttackHand hand) =>
        HandWeapon(player, hand).LocalSources;

    /// <summary>", main hand" / ", off hand" / ", both hands" for the gateway log while the off hand holds a weapon;
    /// empty otherwise, so one-weapon logs read as before.</summary>
    public static string HandNote(Player player, AttackHand hand) =>
        EquippedOffhandWeaponFor(player) is null ? "" : ", " + HandLog(hand);

    /// <summary>The hand's word in the gateway log.</summary>
    public static string HandLog(AttackHand hand) => hand switch
    {
        AttackHand.Off => "off hand",
        AttackHand.Both => "both hands",
        _ => "main hand",
    };
}

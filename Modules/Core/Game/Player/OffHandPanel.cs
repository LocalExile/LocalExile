using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>
    /// The Offence tab's Off Hand rows (issue #75) for an attack that swings the off-hand weapon of a dual-wielded pair:
    /// <c>skill_uses_off_hand</c> makes the panel draw them, and the hand's accuracy rating, chance to hit (plain and
    /// evasive monsters), attack speed, critical strike chance and multiplier are that weapon's own, from the shared
    /// character buckets with the off-hand item's local modifiers in the main hand's place. The client derives none
    /// of them (11-skills.md §4). Null when nothing is swung with the off hand (empty, a shield, a quiver, no main-hand
    /// weapon): the rows then keep the main hand's values the class attributes send, and the flag clears.
    /// <paramref name="player"/> is the character's final stats; <paramref name="own"/> a selected attack gem's own
    /// stats, whose flat/increased accuracy and critical increases join as they do for the main hand.
    /// </summary>
    public static List<(uint Stat, int Value)>? OffHandPanelStats(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> mainLocal, IReadOnlyDictionary<uint, int> offLocal,
        int mainHandAttackSpeedPct, IReadOnlyDictionary<uint, int>? own = null, int effect = -1)
    {
        bool melee = effect < 0 || (SkillsFor(player).IsMelee(effect) && !SkillsFor(player).IsSpell(effect));
        return OffHandPanelStats(() => OffhandWeaponFor(player), () => OffHandForAttack(player), () => player.Pools,
            () => WeaponProfileFor(player, activeSet: true), ItemsFor(player),
            () => AttackCriticalMultiplier(player, playerStats, effect, own),
            playerStats, mainLocal, offLocal, mainHandAttackSpeedPct, own, PlayerBlindPenalty(player, playerStats),
            elusiveActive: SkillDynamic.RecordBool(SkillDynamicKey.ElusiveActive, ElusiveFactor(player) > 0),
            extraCriticalMultiplier: own is null ? 0 : NightbladeCriticalMultiplier(player, own),
            meleeCriticalMore: SecondSightCriticalMore(player, playerStats, melee),
            mainHandWeapon: () => WeaponFor(player), melee: melee);
    }

    // The same rows from inputs read once (the stat snapshot's tail inputs), each asked where the line above asks conn.
    public static List<(uint Stat, int Value)>? OffHandPanelStats(Func<SkillCatalog.Unarmed?> offhandWeapon,
        Func<(Item Item, ItemCatalog.BaseType? Type)?> activeOffHand, Func<CharacterStats.Pools> currentPools,
        Func<WeaponProfile> weaponProfile, ItemCatalog catalog, Func<int> attackCriticalMultiplier,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> mainLocal, IReadOnlyDictionary<uint, int> offLocal,
        int mainHandAttackSpeedPct, IReadOnlyDictionary<uint, int>? own, int blindLess = 0,
        bool elusiveActive = false, int extraCriticalMultiplier = 0) =>
        OffHandPanelStats(offhandWeapon, activeOffHand, currentPools, weaponProfile, catalog, attackCriticalMultiplier,
            player, mainLocal, offLocal, mainHandAttackSpeedPct, own, blindLess, elusiveActive, extraCriticalMultiplier,
            OffHandSecondSight(player, blindLess));

    // A caller without a Player can supply a temporary Blind penalty or permanent self-Blind in the stat inputs.
    static int OffHandSecondSight(IReadOnlyDictionary<uint, int> stats, int blindLess) =>
        stats.GetValueOrDefault(Stat.CannotBeBlinded) == 0 && (blindLess > 0 ||
            stats.GetValueOrDefault(Stat.KeystoneBlindMonk) != 0 || stats.GetValueOrDefault(Stat.YouAreBlind) != 0)
            ? SecondSightModifier(stats) : 0;

    static List<(uint Stat, int Value)>? OffHandPanelStats(Func<SkillCatalog.Unarmed?> offhandWeapon,
        Func<(Item Item, ItemCatalog.BaseType? Type)?> activeOffHand, Func<CharacterStats.Pools> currentPools,
        Func<WeaponProfile> weaponProfile, ItemCatalog catalog, Func<int> attackCriticalMultiplier,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> mainLocal, IReadOnlyDictionary<uint, int> offLocal,
        int mainHandAttackSpeedPct, IReadOnlyDictionary<uint, int>? own, int blindLess,
        bool elusiveActive, int extraCriticalMultiplier, int meleeCriticalMore,
        Func<SkillCatalog.Unarmed>? mainHandWeapon = null, bool melee = true)
    {
        if (offhandWeapon() is not { } offWeapon) return null;
        bool armed = WeaponAttributeDamage.Armed(offWeapon);
        var offType = armed ? activeOffHand()?.Type : null;
        if (armed && offType is null) return null;
        var pools = currentPools();
        int Player(uint key) => player.GetValueOrDefault(key);
        int Own(uint key) => own?.GetValueOrDefault(key) ?? 0;
        var profile = weaponProfile();
        var offProfile = AttackWeaponProfile(profile, offWeapon);
        // Accuracy: the pools' unrounded basis carries the main weapon's local accuracy; swap in the off hand's and
        // scope weapon-family accuracy bonuses to the attacking hand (or main hand under Sword Mastery).
        bool offHandMatchesMain = profile.DualWield && profile.Sword
            && Player(Stat.OffHandAccuracyEqualToMainHandAccuracyWhileWieldingSword) != 0;
        long localDifference = offHandMatchesMain ? 0
            : (long)offLocal.GetValueOrDefault(Stat.LocalAccuracyRating) - mainLocal.GetValueOrDefault(Stat.LocalAccuracyRating);
        var accuracyProfile = offHandMatchesMain
            ? (mainHandWeapon is not null ? AttackWeaponProfile(profile, mainHandWeapon()) : profile)
            : offProfile;
        long Raw(uint key) => Player(key);
        long flatDifference = accuracyProfile == profile ? 0
            : AccuracyRating.Flat(accuracyProfile, Raw, includeLocal: false) - AccuracyRating.Flat(profile, Raw, includeLocal: false);
        long increaseDifference = accuracyProfile == profile ? 0
            : AccuracyRating.Increased(accuracyProfile, Raw) - AccuracyRating.Increased(profile, Raw);
        int rating = PlayerAccuracyModifiers.Selected(pools, accuracyProfile, n => Own(n),
            Player(PlayerAccuracyModifiers.BootsMore), localDifference, blindLess, flatDifference, increaseDifference);
        var accuracy = AttackAccuracyProfile.From(pools, player, Stats, own, offLocal) with { Rating = rating };
        // Undeniable (as AccuracyAttackSpeedDelta): the off hand's own accuracy, without Blind like the pools' count. Only
        // the default attack's row: a skill's main-hand speed already holds its own accuracy, and its off-hand row comes
        // from SupportedOffHandAttackSeconds.
        int accuracySpeedDelta = own is not null || Player(Stat.AttackSpeedPlusPctPer200AccuracyRating) is not (not 0 and var per150) ? 0
            : ActorScale.Saturate(((long)(blindLess == 0 ? rating : PlayerAccuracyModifiers.Selected(pools, accuracyProfile, n => Own(n),
                Player(PlayerAccuracyModifiers.BootsMore), localDifference, 0, flatDifference, increaseDifference)) / 150 - pools.Accuracy / 150) * per150);
        // Critical chance: the off-hand weapon's base with its local mods, the same override and global increases.
        int basis;
        if (armed)
        {
            int weaponBase = OffHandWeaponCriticalBase(catalog.WeaponCritical(offType!), offLocal, player);
            basis = AttackBaseCriticalStrike.OfMainHand(true, weaponBase, Player);
        }
        else if (melee)
        {
            basis = ActorScale.Saturate((long)AttackBaseCriticalStrike.OfMainHand(false, 0, Player)
                + OffHandWeaponCriticalBase(0, null, player));
        }
        else
        {
            basis = 0;
        }
        if (own is not null && elusiveActive
            && Own(Stat.AdditionalCriticalStrikeChancePermyriadWhileAffectedByElusive) is int elusiveBase and not 0)
            basis = ActorScale.Saturate((long)basis + elusiveBase);
        long familyCriticalIncrease = offProfile == profile ? 0
            : AttackBaseCriticalStrike.IncreasedSum(offProfile, key => Player(key))
                - AttackBaseCriticalStrike.IncreasedSum(profile, key => Player(key));
        long criticalIncrease = AttackCriticalIncreaseForAccuracy(pools,
            Player(Stat.AttackCriticalStrikeChancePlusPctPer200AccuracyRating), rating) + familyCriticalIncrease;
        if (own is not null)
            criticalIncrease += AttackBaseCriticalStrike.IncreasedSum(offProfile, n => Own(n));
        int chance = AttackBaseCriticalStrike.ChanceOfBase(basis, criticalIncrease, Player, own is null ? null : Own,
            meleeMore: melee && offWeapon.Melee ? meleeCriticalMore : 0);
        if (CriticalProhibitedBy(player, attack: true, own)) chance = 0;
        else if (chance > 0 && Player(Stat.AlwaysCrit) != 0) chance = 10_000;
        else chance = Math.Min(chance, CriticalChanceLimit(player, own));
        long familyMultiplier = offProfile == profile ? 0
            : AttackFamilyCriticalMultiplier(offProfile, Player) - AttackFamilyCriticalMultiplier(profile, Player);
        int multiplier = CriticalHitMultiplier((long)attackCriticalMultiplier() + familyMultiplier
            + Own(Stat.BaseCriticalStrikeMultiplierPlus) + extraCriticalMultiplier
            + JewelRound5HandCriticalMultiplierBonus(player, AttackHand.Off), player, own);
        return
        [
            (Stat.SkillUsesOffHand, 1),
            (Stat.OffHandAccuracyRating, rating),
            (Stat.OffHandChanceToHitPct, accuracy.Chance(Monsters.BaseEvasion(pools.Level) ?? 0, false, false)),
            (Stat.OffHandChanceToHitEvasiveMonstersPct, accuracy.Chance(Monsters.BaseEvasiveEvasion(pools.Level) ?? 0, false, false)),
            // The attack's final off-hand speed: the shared bucket plus off-hand-only increased speed (scaled by any
            // inherent dual-wield more multiplier). MainHandAttackSpeedPlusPct does not carry local_attack_speed_+%.
            (Stat.OffHandAttackSpeedPlusPct, DefaultOffHandAttackSpeedPct(pools, profile, offWeapon, player,
                mainHandAttackSpeedPct, accuracySpeedDelta, includeUnarmedMelee: false)),
            (Stat.OffHandCriticalStrikeChance, chance),
            (Stat.OffHandCriticalStrikeMultiplier, multiplier),
        ];
    }

    /// <summary>The off hand's twelve damage rows for a selected attack gem: the same supported hit swung with the
    /// off-hand weapon, every type written (zero clears a type the conversion no longer deals).</summary>
    public static IEnumerable<(uint Stat, int Value)> OffHandDamageRows(DamagePacket hit)
    {
        var ranges = PanelStats.HandDamage(hit, "off_hand").ToDictionary(r => r.Stat, r => r.Value);
        foreach (uint stat in PanelStats.DamageRows("off_hand")) yield return (stat, ranges.GetValueOrDefault(stat));
    }
}

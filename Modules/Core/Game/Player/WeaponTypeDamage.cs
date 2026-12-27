using GameServer.Core;
using GameServer.Core.World;

/// <summary>The tree's "with &lt;weapon type&gt;" damage rows for one attacking hand (issue #1102, batch 1). The
/// spellings are the client's own: a family's plain row, its "hit and ailment" row, its ailment row, its physical,
/// elemental and per-element rows, and the rows two families read together ("Axe or Sword", "Mace or Staff", "Claw or
/// Dagger"), which the tree spells as separate ids rather than as aliases. A family a hand cannot hold counts nothing.
/// <para>
/// The plain, hit-and-ailment and ailment rows apply to every damage type, so they join the resolver's common bucket;
/// the physical, elemental and per-element rows are separate buckets and travel as a <see cref="HitIncreases"/>, so a
/// converted portion keeps each type it came from. The same rows reach the hit (<see cref="PlayerHitDamage"/>) and the
/// damaging ailments (<see cref="AilmentPanelStats"/>), which is why the ailment flag only adds the ailment-only ids.
/// </para>
/// </summary>
public static class WeaponTypeDamage
{
    /// <summary>The tree's family name for the item class of the attacking hand, null when the hand holds no weapon
    /// this build maps (a bow's own rows are read by the bow path, and an empty hand has none).</summary>
    public static string? FamilyOf(string? itemClass) => itemClass switch
    {
        "One Hand Mace" or "Two Hand Mace" or "Sceptre" => "mace",
        "One Hand Axe" or "Two Hand Axe" => "axe",
        "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword" => "sword",
        "Claw" => "claw",
        "Dagger" or "Rune Dagger" => "dagger",
        "Staff" or "Warstaff" => "staff",
        "Wand" => "wand",
        _ => null,
    };

    /// <summary>The same family from the native main_hand_weapon_type / off_hand_weapon_type value
    /// (<see cref="WeaponTypeStats"/>), which is what the ailment rows' context carries.</summary>
    public static string? FamilyOf(int weaponType) => weaponType switch
    {
        0 or 1 or 2 => "sword",
        3 or 4 or 5 => "mace",
        6 => "wand",
        7 or 8 => "axe",
        10 or 16 => "dagger",
        11 or 17 => "staff",
        12 => "claw",
        _ => null,
    };

    // A bow is two-handed (PoB weaponTypeInfo) but not a melee weapon, and has no family row here.
    internal static bool TwoHanded(string? itemClass) => itemClass is "Two Hand Mace" or "Two Hand Axe" or "Two Hand Sword"
        or "Staff" or "Warstaff" or "Bow";

    static bool TwoHanded(int weaponType) => weaponType is 2 or 4 or 8 or 11 or 17 or WeaponTypeStats.Bow;

    /// <summary>The rows that apply to every damage type of this hand's hits ("increased Damage with Maces",
    /// "increased Hit and Ailment Damage with Axes or Swords", and the tree's "with Two Handed / One Handed Weapons"
    /// rows, which are the Two Hand Mastery's 60% and its attack speed cost).</summary>
    internal static bool AppliesClawDamage(SkillCatalog.Unarmed weapon, Func<uint, int> get, bool melee) =>
        melee && weapon.ItemClass is null && get(Stat.ModifiersToClawDamageAlsoAffectUnarmedMeleeDamage) != 0;

    public static int Any(SkillCatalog.Unarmed weapon, Func<uint, int> get) => Any(weapon, get, melee: false);

    public static int Any(SkillCatalog.Unarmed weapon, Func<uint, int> get, bool melee) =>
        ActorScale.Saturate((long)Any(FamiliesOf(weapon), TwoHanded(weapon.ItemClass), get, ailment: false)
            + (AppliesClawDamage(weapon, get, melee) ? (long)get(Claw.Damage) + get(Claw.HitAndAilment) : 0)
            + (!weapon.OffHand && (weapon.ItemClass is not null
                    || (get(Stat.KeystoneHollowPalmTechnique) != 0 && get(Stat.UnarmedCountsAsDualWielding) != 0))
                && get(Stat.IsDualWielding) != 0
                ? (long)get(Stat.MainHandDamagePlusPctWhileDualWielding)
                    + (get(Stat.MainHandAttackDamagePlusPctWhileWieldingTwoWeaponTypes) is var different and not 0
                        && WeaponIdentity.WieldingDifferentTypes(get) ? different : 0)
                : 0));

    /// <summary>The physical, elemental and per-element rows of this hand's weapon type, in the shape
    /// <see cref="PlayerHitDamage.Resolve"/> applies after conversion.</summary>
    public static HitIncreases Of(SkillCatalog.Unarmed weapon, Func<uint, int> get) => Of(weapon, get, melee: false);

    public static HitIncreases Of(SkillCatalog.Unarmed weapon, Func<uint, int> get, bool melee)
    {
        var families = AppliesClawDamage(weapon, get, melee) ? Single["claw"] : FamiliesOf(weapon);
        var weaponIncreases = Extra(families, TwoHanded(weapon.ItemClass), get, ailment: false,
            unarmed: weapon.ItemClass is null);
        int rangedPhysical = weapon.Bow || weapon.WieldingWand ? get(Stat.RangedWeaponPhysicalDamagePlusPct) : 0;
        int localElemental = weapon.LocalSources?.GetValueOrDefault(Stat.LocalAttacksWithThisWeaponElementalDamagePlusPct) ?? 0;
        return weaponIncreases with
        {
            Physical = ActorScale.Saturate((long)weaponIncreases.Physical + rangedPhysical),
            Elemental = ActorScale.Saturate((long)weaponIncreases.Elemental + localElemental),
            MeleePhysicalMorePct = get(Stat.WarBannerPhysicalDamagePlusPctFinalWithMeleeSkills),
            AdditionalMeleePhysicalMorePct = get(Stat.UniqueLionsRoarMeleePhysicalDamagePlusPctFinal),
            UnarmedMeleePhysicalMorePct = weapon.ItemClass is null && weapon.Melee
                ? get(Stat.UniqueFacebreakerUnarmedMeleePhysicalDamagePlusPctFinal) : 0,
            MaximumMore = (DamageTypeHistory.Physical, get(Stat.MaximumPhysicalAttackDamagePlusPctFinal)),
            AttackMorePct = get(Game.NonInstantAttackMore),
        };
    }



    /// <summary>The same rows for a damaging ailment of that hand: the ailment-only ids (including melee and
    /// two-handed melee ailment rows) join the common bucket.</summary>
    public static (int Any, HitIncreases Extra) Ailment(int weaponType, Func<uint, int> get) =>
        Ailment(weaponType, get, offHand: false);

    public static (int Any, HitIncreases Extra) Ailment(int weaponType, Func<uint, int> get, bool offHand)
    {
        var families = FamiliesOf(weaponType);
        bool twoHanded = TwoHanded(weaponType);
        long any = Any(families, twoHanded, get, ailment: true);
        if (!offHand && (weaponType is not (WeaponTypeStats.EmptyHand or WeaponTypeStats.Shield)
                || weaponType == WeaponTypeStats.EmptyHand
                    && get(Stat.KeystoneHollowPalmTechnique) != 0
                    && get(Stat.UnarmedCountsAsDualWielding) != 0)
            && get(Stat.IsDualWielding) != 0)
            any += get(Stat.MainHandDamagePlusPctWhileDualWielding);
        return (ActorScale.Saturate(any), Extra(families, twoHanded, get, ailment: true));
    }

    static readonly DamageType[] DamageTypeFamilies = [DamageType.Fire, DamageType.Cold, DamageType.Lightning];

    static readonly (DamageTypeHistory History, uint Stat)[] TwoHandedMeleeTyped =
    [
        (DamageTypes.HistoryOf(DamageType.Fire), Stat.TwoHandedMeleeFireDamagePlusPct),
        (DamageTypes.HistoryOf(DamageType.Cold), Stat.TwoHandedMeleeColdDamagePlusPct),
    ];

    /// <summary>One family's row ids, resolved once: this runs on every attack hit and damaging ailment.</summary>
    sealed class Family(string name)
    {
        public readonly string Name = name;
        public readonly uint Damage = Stat.Of($"{name}_damage_+%"), HitAndAilment = Stat.Of($"{name}_hit_and_ailment_damage_+%"),
            Ailment = Stat.Of($"{name}_ailment_damage_+%"), AttackAilment = Stat.Of($"attack_ailment_damage_+%_while_wielding_{name}"),
            Physical = Stat.Of($"physical_{name}_damage_+%"), Elemental = Stat.Of($"{name}_elemental_damage_+%");
        public readonly (DamageTypeHistory History, uint Stat)[] Typed = DamageTypeFamilies
            .Select(type => (DamageTypes.HistoryOf(type), Stat.Of($"{type.ToString().ToLowerInvariant()}_{name}_damage_+%"))).ToArray();
    }

    static readonly Family[] NoFamily = [];
    static readonly Dictionary<string, Family[]> Single = new[] { "sword", "mace", "axe", "claw", "dagger", "staff", "wand" }
        .ToDictionary(name => name, name => new[] { new Family(name) }, StringComparer.Ordinal);
    static readonly Family Claw = Single["claw"][0];
    static readonly Family[] AllOneHandMeleeFamilies = [.. new[] { "sword", "mace", "axe", "claw", "dagger" }.Select(name => Single[name][0])];

    /// <summary>The families this hand counts as: its own class's family, or every one-hand melee family for a weapon
    /// that counts as all of them (Varunastra, <see cref="WeaponIdentity"/>). The native weapon-type enum a damaging
    /// ailment carries does not hold that identity, so the ailment path reads the one family it spells.</summary>
    static Family[] FamiliesOf(SkillCatalog.Unarmed weapon) =>
        WeaponIdentity.AllOneHandMelee(weapon.LocalSources) ? AllOneHandMeleeFamilies : Families(FamilyOf(weapon.ItemClass));

    static Family[] FamiliesOf(int weaponType) => Families(FamilyOf(weaponType));

    static Family[] Families(string? family) => family is null ? NoFamily : Single[family];

    static bool Has(Family[] families, string name)
    {
        foreach (var family in families)
            if (family.Name == name) return true;
        return false;
    }

    static int Any(Family[] families, bool twoHanded, Func<uint, int> get, bool ailment)
    {
        if (families.Length == 0 && !twoHanded) return 0;
        // A bow is two-handed with no family here, and a wand is the one family that is not a melee weapon.
        bool melee = families.Length > 0 && !Has(families, "wand");
        int value = 0;
        foreach (var family in families)
        {
            value += get(family.Damage) + get(family.HitAndAilment);
            if (ailment) value += get(family.Ailment) + get(family.AttackAilment);
        }
        if (ailment && melee) value += get(Stat.MeleeWeaponAilmentDamagePlusPct);
        // The handedness rows are separate ids from the family's own, and the two-handed melee ones sit beside them.
        if (twoHanded)
        {
            value += get(Stat.DamagePlusPctWithTwoHandedWeapons) + get(Stat.TwoHandedWeaponHitAndAilmentDamagePlusPct)
                + (melee ? get(Stat.TwoHandedMeleeWeaponHitAndAilmentDamagePlusPct) : 0);
            if (ailment) value += get(Stat.TwoHandedWeaponAilmentDamagePlusPct)
                + get(Stat.AttackAilmentDamagePlusPctWhileWieldingTwoHandedWeapon)
                + get(Stat.DamageOverTimePlusPctWhileWieldingTwoHandedWeapon)
                + (melee ? get(Stat.TwoHandedMeleeWeaponAilmentDamagePlusPct) : 0);
        }
        else
        {
            value += get(Stat.DamagePlusPctWithOneHandedWeapons) + get(Stat.OneHandedWeaponHitAndAilmentDamagePlusPct);
            if (ailment) value += get(Stat.OneHandedWeaponAilmentDamagePlusPct)
                + get(Stat.AttackAilmentDamagePlusPctWhileWieldingOneHandedWeapon)
                + (melee ? get(Stat.OneHandedMeleeWeaponAilmentDamagePlusPct) : 0);
        }
        // A row two families read together counts once, however many of them this hand counts as.
        if (Has(families, "mace") || Has(families, "staff"))
            value += get(Stat.MaceOrStaffHitAndAilmentDamagePlusPct) + get(Stat.DamagePlusPctWithMacesSceptresStaves)
                + (ailment ? get(Stat.MaceOrStaffAilmentDamagePlusPct) : 0);
        if (Has(families, "axe") || Has(families, "sword"))
            value += get(Stat.AxeOrSwordHitAndAilmentDamagePlusPct)
                + (ailment ? get(Stat.AxeOrSwordAilmentDamagePlusPct)
                    + get(Stat.AttackSkillAilmentDamagePlusPctWhileWieldingAxesSwords) : 0);
        if (Has(families, "claw") || Has(families, "dagger"))
            value += get(Stat.ClawOrDaggerHitAndAilmentDamagePlusPct)
                + (ailment ? get(Stat.ClawOrDaggerAilmentDamagePlusPct) : 0);
        if (Has(families, "wand")) value += get(Stat.DamagePlusPctWhileWieldingWand);
        return value;
    }

    static HitIncreases Extra(Family[] families, bool twoHanded, Func<uint, int> get, bool ailment, bool unarmed = false)
    {
        // Every physical and elemental row here belongs to a melee family or a two-handed melee weapon.
        if (families.Length == 0) return default;
        int physical = 0, elemental = 0;
        List<(DamageTypeHistory, int)>? typed = null;
        foreach (var family in families)
        {
            physical += get(family.Physical);
            elemental += get(family.Elemental);
            foreach (var (history, stat) in family.Typed)
                if (get(stat) is var value && value != 0) (typed ??= []).Add((history, value));
        }
        if (Has(families, "axe") || Has(families, "sword")) physical += get(Stat.PhysicalDamagePlusPctWithAxesSwords);
        if (twoHanded)
        {
            physical += get(Stat.TwoHandedMeleePhysicalDamagePlusPct);
            foreach (var (history, stat) in TwoHandedMeleeTyped)
                if (get(stat) is var value && value != 0) (typed ??= []).Add((history, value));
        }
        else if (!unarmed && !Has(families, "wand")) physical += get(Stat.OneHandedMeleePhysicalDamagePlusPct);
        return new(physical, elemental, typed);
    }
}

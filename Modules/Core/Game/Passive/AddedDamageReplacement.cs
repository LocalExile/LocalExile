using GameServer.Core.World;

public static partial class Game
{
    // Breachlord Bloodline "Cryogenesis": while Intelligence (or Dexterity) strictly exceeds both other attributes, the added
    // damage the player gains is added Lightning (Cold) damage of the same range. Two places apply it: the final stat
    // snapshot (the character panel: DerivedStats step) and each hit's added-damage packet (DamageStats.UseAddedDamageRetype:
    // gem supports, Rage, mana, life, Ward and the other amounts worked out per hit). The weapon's local damage and the
    // Elemental Hit skill's own added damage keep their types.
    static readonly DamageType[] ReplacedAddedTypes =
        [DamageType.Physical, DamageType.Lightning, DamageType.Cold, DamageType.Fire, DamageType.Chaos];

    // One family of added-damage stat pairs, indexed like ReplacedAddedTypes (0 = the family has no such type).
    sealed record AddedFamily(uint[] Min, uint[] Max);

    static AddedFamily Family(string min, string max, Func<DamageType, bool>? has = null)
    {
        var mins = new uint[ReplacedAddedTypes.Length];
        var maxes = new uint[ReplacedAddedTypes.Length];
        for (int i = 0; i < ReplacedAddedTypes.Length; i++)
        {
            if (has is not null && !has(ReplacedAddedTypes[i])) continue;
            string slug = ReplacedAddedTypes[i].ToString().ToLowerInvariant();
            mins[i] = Stat.Of(min.Replace("{0}", slug));
            maxes[i] = Stat.Of(max.Replace("{0}", slug));
        }
        return new(mins, maxes);
    }

    static readonly AddedFamily AttackAdded = Family("attack_minimum_added_{0}_damage", "attack_maximum_added_{0}_damage");
    static readonly AddedFamily SpellAdded = Family("spell_minimum_added_{0}_damage", "spell_maximum_added_{0}_damage");
    static readonly AddedFamily GlobalAddedFamily = Family("global_minimum_added_{0}_damage", "global_maximum_added_{0}_damage");
    // Wands have no chaos row, and their physical one is "wands" where the elements are "wand".
    static readonly AddedFamily WandAdded = new(
        [Stat.AttackMinimumAddedPhysicalDamageWithWands, Stat.AttackMinimumAddedLightningDamageWithWand,
            Stat.AttackMinimumAddedColdDamageWithWand, Stat.AttackMinimumAddedFireDamageWithWand, 0],
        [Stat.AttackMaximumAddedPhysicalDamageWithWands, Stat.AttackMaximumAddedLightningDamageWithWand,
            Stat.AttackMaximumAddedColdDamageWithWand, Stat.AttackMaximumAddedFireDamageWithWand, 0]);
    // Bows spell physical/fire singular ("_with_bow") and lightning/cold/chaos plural ("_with_bows"): one family.
    static readonly AddedFamily BowAdded = new(
        [Stat.AttackMinimumAddedPhysicalDamageWithBow, Stat.AttackMinimumAddedLightningDamageWithBows,
            Stat.AttackMinimumAddedColdDamageWithBows, Stat.AttackMinimumAddedFireDamageWithBow,
            Stat.AttackMinimumAddedChaosDamageWithBows],
        [Stat.AttackMaximumAddedPhysicalDamageWithBow, Stat.AttackMaximumAddedLightningDamageWithBows,
            Stat.AttackMaximumAddedColdDamageWithBows, Stat.AttackMaximumAddedFireDamageWithBow,
            Stat.AttackMaximumAddedChaosDamageWithBows]);
    static bool NonChaos(DamageType type) => type != DamageType.Chaos;
    static readonly AddedFamily[] ReplacedAddedFamilies =
    [
        AttackAdded, SpellAdded, GlobalAddedFamily, WandAdded, BowAdded,
        Family("attack_minimum_added_{0}_damage_with_claws", "attack_maximum_added_{0}_damage_with_claws"),
        Family("attack_minimum_added_{0}_damage_with_daggers", "attack_maximum_added_{0}_damage_with_daggers"),
        Family("attack_minimum_added_{0}_damage_with_axes", "attack_maximum_added_{0}_damage_with_axes", NonChaos),
        Family("attack_minimum_added_{0}_damage_with_swords", "attack_maximum_added_{0}_damage_with_swords", NonChaos),
        Family("attack_minimum_added_{0}_damage_with_maces", "attack_maximum_added_{0}_damage_with_maces", NonChaos),
        Family("attack_minimum_added_{0}_damage_with_staves", "attack_maximum_added_{0}_damage_with_staves", NonChaos),
    ];
    // "Adds # to # Physical Damage" without a scope is global physical added damage.
    static readonly uint UnscopedPhysicalMin = Stat.Of("minimum_added_physical_damage"),
        UnscopedPhysicalMax = Stat.Of("maximum_added_physical_damage");

    // The type the added damage becomes from the attributes: Lightning when Intelligence is strictly highest and the stat is
    // on, Cold the same with Dexterity, otherwise none.
    internal static DamageType? AddedDamageTarget(Func<uint, int> get)
    {
        bool lightning = get(Stat.AllAddedDamageTreatedAsAddedLightningDamageIfIntHigherThanDexAndStrength) != 0;
        bool cold = get(Stat.AllAddedDamageTreatedAsAddedColdDamageIfDexHigherThanIntAndStrength) != 0;
        if (!lightning && !cold) return null;
        int strength = get(Stat.Strength), dexterity = get(Stat.Dexterity), intelligence = get(Stat.Intelligence);
        if (lightning && intelligence > dexterity && intelligence > strength) return DamageType.Lightning;
        if (cold && dexterity > intelligence && dexterity > strength) return DamageType.Cold;
        return null;
    }

    internal static DamagePacket RetypeTargetAdded(DamagePacket added, Func<uint, int> get) =>
        added.IsZero ? added : RetypeTargetAdded(added, AddedDamageTarget(get));

    internal static DamagePacket RetypeTargetAdded(DamagePacket added, DamageType? target)
    {
        if (added.IsZero || target is not { } replacement) return added;
        var total = default(DamageRange);
        foreach (var type in ReplacedAddedTypes)
            total = total.Add(added[type]);
        return DamagePacket.Of(replacement, total.Min, total.Max);
    }

    internal static DamagePacket AddRetyped(DamagePacket raw, DamageType type, DamageRange range, Func<uint, int> get) =>
        range.IsZero ? raw : raw.Add(AddedDamageTarget(get) ?? type, range);

    /// <summary>Installs the per-hit part; the module owns the returned handle.</summary>
    internal static IDisposable InstallAddedDamageReplacement() => DamageStats.UseAddedDamageRetype(AddedRetyperFor);

    // Runs on every hit: the closure is only built (in its own method) once the rule applies, so other players allocate nothing.
    static DamageStats.AddedRetype? AddedRetyperFor(Func<uint, int> get) =>
        AddedDamageTarget(get) is { } target ? RetyperTo(get, target) : null;

    static DamageStats.AddedRetype RetyperTo(Func<uint, int> get, DamageType target) =>
        (added, spell, effectiveness) => RetypeAdded(added, get, spell, target, effectiveness);

    // The attack's own Elemental Hit added damage stays as it is (it is the skill's, not the player's).
    static readonly (DamageType Type, uint Min, uint Max)[] ElementalHitOwnAdded =
    [
        (DamageType.Lightning, Stat.AttackMinimumAddedLightningDamageForElementalHit, Stat.AttackMaximumAddedLightningDamageForElementalHit),
        (DamageType.Cold, Stat.AttackMinimumAddedColdDamageForElementalHit, Stat.AttackMaximumAddedColdDamageForElementalHit),
        (DamageType.Fire, Stat.AttackMinimumAddedFireDamageForElementalHit, Stat.AttackMaximumAddedFireDamageForElementalHit),
    ];

    /// <summary>The added-damage packet of a hit with every type but <paramref name="target"/> moved onto it (same ranges),
    /// keeping an attack's Elemental Hit own added damage where it is.</summary>
    static DamagePacket RetypeAdded(DamagePacket added, Func<uint, int> get, bool spell, DamageType target, double effectiveness)
    {
        var kept = DamagePacket.Empty;
        var moved = default(DamageRange);
        foreach (var type in ReplacedAddedTypes)
        {
            if (type == target) continue;
            var range = added[type];
            if (!spell)
                foreach (var (ownType, min, max) in ElementalHitOwnAdded)
                    if (ownType == type)
                    {
                        var own = new DamageRange(get(min), get(max)).Scale(effectiveness);
                        own = new(Math.Min(own.Min, range.Min), Math.Min(own.Max, range.Max));
                        kept = kept.Add(type, own);
                        range = new DamageRange(range.Min - own.Min, range.Max - own.Max);
                    }
            moved = moved.Add(range);
        }
        return kept.Add(target, added[target].Add(moved));
    }

    /// <summary><c>GameEvents.DerivedStats</c>: from the final attributes, moves the player's added damage of the other types
    /// onto Lightning (Intelligence strictly highest) or Cold (Dexterity strictly highest).</summary>
    internal static void WithAddedDamageTypeReplacement(Player player, StatMap stats)
    {
        if (AddedDamageTarget(name => stats.GetValueOrDefault(name)) is not { } target) return;
        int to = Array.IndexOf(ReplacedAddedTypes, target);
        foreach (var family in ReplacedAddedFamilies)
        {
            if (family.Min[to] == 0) continue;
            for (int from = 0; from < ReplacedAddedTypes.Length; from++)
                if (from != to && family.Min[from] != 0)
                    MoveAdded(stats, family.Min[from], family.Max[from], family.Min[to], family.Max[to]);
        }
        // Armed weapon-scoped added physical joins attack added damage of the target type (no *_with_weapons element row exists).
        if (WeaponIn(player, ActiveMainHand(player)) is not null
            || OffhandWeaponFor(player) is { } off && WeaponAttributeDamage.Armed(off))
            MoveAdded(stats, Stat.AttackMinimumAddedPhysicalDamageWithWeapons, Stat.AttackMaximumAddedPhysicalDamageWithWeapons,
                AttackAdded.Min[to], AttackAdded.Max[to]);
        // The unscoped one and the condition-kept critical one are global physical added damage.
        MoveAdded(stats, UnscopedPhysicalMin, UnscopedPhysicalMax, GlobalAddedFamily.Min[to], GlobalAddedFamily.Max[to]);
        MoveAdded(stats, Stat.MinimumAddedPhysicalDamageIfHaveCritRecently, Stat.MaximumAddedPhysicalDamageIfHaveCritRecently,
            GlobalAddedFamily.Min[to], GlobalAddedFamily.Max[to]);
        // Added damage per attribute, level or mana: the complete groups become flat stats of the new type, so the
        // per-group rows of the other types stop contributing.
        MoveAddedPerAttribute(stats, DamageStats.AttackAddedPerAttribute, target, AttackAdded.Min[to], AttackAdded.Max[to]);
        MoveAddedPerAttribute(stats, DamageStats.SpellAddedPerAttribute, target, SpellAdded.Min[to], SpellAdded.Max[to]);
    }

    static void MoveAddedPerAttribute(StatMap stats,
        (DamageType Type, uint Minimum, uint Maximum, uint Attribute, int Per)[] rows, DamageType target, uint toMin, uint toMax)
    {
        foreach (var (type, minimum, maximum, attribute, per) in rows)
        {
            if (type == target) continue;
            int low = stats.GetValueOrDefault(minimum), high = stats.GetValueOrDefault(maximum);
            if (low == 0 && high == 0) continue;
            long groups = Math.Max(0, stats.GetValueOrDefault(attribute)) / per;
            stats.Remove(minimum);
            stats.Remove(maximum);
            AddAddedRange(stats, toMin, toMax, groups * low, groups * high);
        }
    }

    static void MoveAdded(StatMap stats, uint fromMin, uint fromMax, uint toMin, uint toMax)
    {
        int low = stats.GetValueOrDefault(fromMin), high = stats.GetValueOrDefault(fromMax);
        if (low == 0 && high == 0) return;
        stats.Remove(fromMin);
        stats.Remove(fromMax);
        AddAddedRange(stats, toMin, toMax, low, high);
    }

    static void AddAddedRange(StatMap stats, uint toMin, uint toMax, long low, long high)
    {
        stats[toMin] = ActorScale.Saturate(stats.GetValueOrDefault(toMin) + low);
        stats[toMax] = ActorScale.Saturate(stats.GetValueOrDefault(toMax) + high);
    }
}

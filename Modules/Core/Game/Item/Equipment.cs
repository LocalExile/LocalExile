using System.Net.Sockets;
using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static bool IncompatibleWithChaosInoculation(Item item, ModCatalog mods) =>
        ItemModStats.LocalValue(item.OriginalItem ?? item, mods, Stat.LocalCannotBeUsedWithChaosInnoculation) != 0;

    static bool IsTwoHandMeleeClass(string? itemClass) => itemClass is "Two Hand Sword" or "Two Hand Axe"
        or "Two Hand Mace" or "Staff" or "Warstaff";

    // Pools and published stats already include effective item ES. Raw bases would count suppressed/converted ES.
    public static bool PlayerHasEnergyShieldForRecovery(Player player, Func<uint, int> get) =>
        get(Stat.KeystoneEldritchBattery) == 0
        && (player.Pools.EnergyShield > 0 || PlayerHitRecovery.EnergyShieldPresent(get));

    public static PlayerInventories ItemsOf(Player player)
    {
        StatGraph.ReadInput((int)StatInput.Items);
        return ItemsOfUnread(player);
    }

    static PlayerInventories ItemsOfUnread(Player player) => PlayerInventories.For(string.IsNullOrEmpty(player.Character.Name) ? "Exile" : player.Character.Name, ItemsFor(player));

    // Active local item defences retain their base roll, local conversions and final native rounding.
    public static IEnumerable<(byte Row, (decimal Armour, decimal Evasion, int EnergyShield, decimal Ward) Defence)> EquippedArmourDefences(
        Player player, Func<uint, int>? get = null)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        foreach (var (row, equipped) in EquipmentForStats(player))
            if (row is PlayerInventories.BodyArmour or PlayerInventories.Helmet or PlayerInventories.Gloves or PlayerInventories.Boots or PlayerInventories.Offhand1
                && !IsInactive(player, equipped.Id)
                && catalog.ByHash(equipped.Item.TypeHash) is { } type && catalog.Defences(type) is { } defences)
            {
                var item = WithBoundModifierEffect(equipped.Item, type.Class,
                    get?.Invoke(Stat.GlovesModEffectPlusPct) ?? 0, get?.Invoke(Stat.BootsModEffectPlusPct) ?? 0);
                var (a, e, s) = ItemDefences.Calculate(item, defences, catalog.Mods);
                int percent = row == PlayerInventories.BodyArmour
                    ? Math.Clamp(get?.Invoke(Stat.WardInsteadOfPctBodyArmourAndEvasion) ?? 0, 0, 100) : 0;
                decimal armourWard = a * percent / 100m, evasionWard = e * percent / 100m;
                decimal ward = armourWard + evasionWard
                    + ItemDefences.Ward(item, defences, catalog.Mods);
                yield return (row, (a - armourWard, e - evasionWard, s, ward));
            }
    }

    // Active item-tooltip values become flat inputs to the character-wide pool calculation.
    public static (decimal Armour, decimal Evasion, int EnergyShield, decimal Ward) EquippedBaseDefences(Player player, Func<uint, int>? get = null)
    {
        decimal armour = 0, evasion = 0, ward = 0; long energyShield = 0;
        foreach (var (_, defence) in EquippedArmourDefences(player, get))
        {
            armour += defence.Armour;
            evasion += defence.Evasion;
            energyShield += defence.EnergyShield;
            ward += defence.Ward;
        }
        return (armour, evasion, (int)Math.Min(int.MaxValue, energyShield), ward);
    }

    // Native 0x14252a660: flag selects 100%, otherwise use the percentage; truncate each item's local ES separately.
    // The conversion removes all armour-item ES, even when the Life gained is only 50% of its value.
    public static (int Life, int EnergyShield) ConvertEquipmentEnergyShield(Player player, Func<uint, int> get, int energyShield)
    {
        int percent = get(Stat.GainMaximumLifeInsteadOfMaximumEsFromArmour) != 0 ? 100
            : Math.Max(0, get(Stat.GainMaximumLifeInsteadOfMaximumEsFromArmourAtXPctOfTheValue));
        if (percent == 0) return (0, energyShield);
        bool shieldExcluded = get(Stat.MinionsGetShieldStatsInsteadOfYou) != 0
            || get(Stat.GainNoDefencesFromEquippedShield) != 0;
        long life = 0;
        foreach (var (row, defence) in EquippedArmourDefences(player, get))
            if (row != PlayerInventories.Offhand1 || !shieldExcluded)
                life += (long)defence.EnergyShield * percent / 100;
        return ((int)Math.Min(int.MaxValue, life), 0);
    }

    // The item in the main hand (row 2, the active set) and its base type, unless its requirements are not met.
    public static (Item Item, ItemCatalog.BaseType? Type)? ActiveMainHand(Player player) => ActiveHand(player, PlayerInventories.Weapon1);

    // "While holding a Fishing Rod" (PoB Condition UsingFishing from weaponData1): the active set's main hand only, and
    // not a rod whose requirements are unmet. The client's calculators test main_hand_weapon_type 15 the same way.
    static bool HoldingFishingRod(Player player) => ActiveMainHand(player)?.Type?.Class == "FishingRod";

    // The item in the off hand (row 3, the active set). The weapon swap trades the hands' items with rows 14/15
    // (SwapWeaponSets), so Offhand2 always holds the inactive set's off hand, which is never swung.
    public static (Item Item, ItemCatalog.BaseType? Type)? ActiveOffHand(Player player) => ActiveHand(player, PlayerInventories.Offhand1);

    // Wings of Entropy occupies one equipment row but supplies a weapon to each attack hand.
    static bool CountsAsDualWielding(Item? item, ModCatalog mods) =>
        item is not null && ItemModStats.LocalValue(item, mods, Stat.LocalUniqueCountsAsDualWielding) != 0;

    static (Item Item, ItemCatalog.BaseType? Type)? OffHandForAttack(
        (Item Item, ItemCatalog.BaseType? Type)? main, (Item Item, ItemCatalog.BaseType? Type)? off, ItemCatalog catalog) =>
        off ?? (CountsAsDualWielding(main?.Item, catalog.Mods) ? main : null);

    static (Item Item, ItemCatalog.BaseType? Type)? OffHandForAttack(Player player) =>
        OffHandForAttack(ActiveMainHand(player), ActiveOffHand(player), ItemsFor(player));

    public static (Item Item, ItemCatalog.BaseType? Type)? ActiveHand(Player player, byte row) =>
        DancingDervishManifested(player) && row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1 ? null
            : ActiveHandIn(EnergyBladeRow(player, row, ItemsOf(player).Items(row)), id => IsInactive(player, id), ItemsFor(player));

    // ActiveHand from a row read once, with the items whose requirements are not met (the stat snapshot's tail inputs).
    public static (Item Item, ItemCatalog.BaseType? Type)? ActiveHandIn(IEnumerable<InventoryItem> row, Func<uint, bool> inactive,
        ItemCatalog catalog)
    {
        foreach (var held in row)
            if (!inactive(held.Id)) return (held.Item, catalog.ByHash(held.Item.TypeHash));
        return null;
    }

    // The active weapon's local typed damage, quality and duration; no weapon uses the class's unarmed attack.
    public static SkillCatalog.Unarmed WeaponFor(Player player) => WeaponOf(player, ActiveMainHand(player));

    public static SkillCatalog.Unarmed WeaponOf(Player player, (Item Item, ItemCatalog.BaseType? Type)? mainHand) =>
        WeaponIn(player, mainHand, isMain: true, isOff: false) ?? SkillsFor(player).UnarmedFor(player.Character.ClassRow);

    // A hand's weapon attack (WeaponOf); null when the hand holds no weapon (empty, a shield, a quiver).
    public static SkillCatalog.Unarmed? WeaponIn(Player player, (Item Item, ItemCatalog.BaseType? Type)? hand)
    {
        if (hand is not { } held) return null;
        bool main = ReferenceEquals(held.Item, ActiveMainHand(player)?.Item);
        return WeaponIn(player, held, main, !main && ReferenceEquals(held.Item, ActiveOffHand(player)?.Item));
    }

    static SkillCatalog.Unarmed? WeaponIn(Player player, (Item Item, ItemCatalog.BaseType? Type)? hand, bool isMain, bool isOff)
    {
        if (WeaponIn(SkillsFor(player), ItemsFor(player), player.Character.ClassRow, hand, isMain, isOff, player.Pools.Level) is not { } weapon
            || hand is not { } active) return null;
        var entry = SupportedAttackDamage.WeaponSourcesEntry(active.Item, ItemsFor(player).Mods);
        if (!entry.HasConditionalLocal) return weapon;
        return weapon with { LocalSources = QualifiedHandLocalStats(player, active.Item, weapon.LocalSources!, isMain, isOff).ToFrozenDictionary() };
    }

    static readonly Func<string, int?> MainHandCondition = key => key switch { "in_main_hand" => 1, "in_off_hand" => 0, _ => null };
    static readonly Func<string, int?> OffHandCondition = key => key switch { "in_main_hand" => 0, "in_off_hand" => 1, _ => null };

    static IReadOnlyDictionary<uint, int> QualifiedHandLocalStatsReadOnly(Player player, Item item,
        bool isMain = false, bool isOff = false)
    {
        var mods = ItemsFor(player).Mods;
        var entry = SupportedAttackDamage.WeaponSourcesEntry(item, mods);
        if (!entry.HasConditionalLocal) return entry.Sources;
        return QualifiedHandLocalStats(player, item, entry.Sources, isMain, isOff);
    }

    static Dictionary<uint, int> QualifiedHandLocalStats(Player player, Item item,
        IReadOnlyDictionary<uint, int>? weaponSources = null, bool isMain = false, bool isOff = false)
    {
        var mods = ItemsFor(player).Mods;
        var entry = weaponSources is null ? SupportedAttackDamage.WeaponSourcesEntry(item, mods) : null;
        var result = new Dictionary<uint, int>(weaponSources ?? entry!.Sources);
        bool hasConditional = entry is not null ? entry.HasConditionalLocal
            : SupportedAttackDamage.WeaponSourcesEntry(item, mods).HasConditionalLocal;
        if (hasConditional)
        {
            var local = ItemModStats.LocalReadOnly(item, mods);
            // The cached key's flags are the build-time values: a flag the sum never read can flip while the cache still
            // hits, and the first local-mods read after the flip would see the build-time value. Read the live flags, so
            // a conditional local mod always answers from the flag as it is now.
            var flags = ItemConditionFlags(player, ResourceEffectsTime(player));
            foreach (uint name in local.Keys) result.Remove(name);
            var subject = new StatConditions.Subject(Flags: flags, Value: isMain ? MainHandCondition : isOff ? OffHandCondition : null);
            foreach (var (name, value) in ItemModStats.Local(item, mods, subject, Stats.Has))
                result[name] = value;
        }
        return result;
    }

    sealed record WeaponInCacheKey(int ClassRow, byte HandKind, int Level, int AttackMs, int Min, int Max, int Range, int UnarmedRange);
    sealed record WeaponInCacheEntry(long CatalogRevision, long ModRevision, long ExtraRevision, int QuantityVersion, long ConditionRevision,
        LeagueRuntime? League, WeaponInCacheKey Key, SkillCatalog.Unarmed Weapon);
    static readonly RuleTable<ModCatalog, System.Runtime.CompilerServices.ConditionalWeakTable<Item, WeaponInCacheEntry>> WeaponInCache = new();

    public static SkillCatalog.Unarmed? WeaponIn(SkillCatalog skills, ItemCatalog catalog, int classRow,
        (Item Item, ItemCatalog.BaseType? Type)? hand, bool mainHand = false, bool offHand = false, int level = 0)
    {
        var unarmed = skills.UnarmedFor(classRow);
        if (hand is not var (item, type) || type is null || skills.WeaponBase(type.Row) is not var (ms, min, max, range)) return null;
        byte handKind = (byte)((mainHand ? 1 : 0) | (offHand ? 2 : 0));
        var byItem = WeaponInCache.GetOrCreateValue(catalog.Mods);
        long catRev = catalog.Revision;
        long modRev = catalog.Mods.Revision;
        long extraRev = GameEvents.ItemExtraMods.Revision;
        int qtyVer = Quantities.Version;
        long condRev = StatConditions.TableRevision;
        LeagueRuntime? league = (GameEvents.ItemExtraMods.Any || Quantities.HasOverrides || StatConditions.HasOverlays)
            ? ((Program.ViewOf.Value ?? Program.ActingPlayer.Value) is { } p ? Program.LeagueFor(p) : GameArea.Current?.League)
            : null;
        var key = new WeaponInCacheKey(classRow, handKind, level, ms, min, max, range, unarmed.Range);
        if (byItem.TryGetValue(item, out var cached)
            && cached.CatalogRevision == catRev
            && cached.ModRevision == modRev && cached.ExtraRevision == extraRev
            && cached.QuantityVersion == qtyVer && cached.ConditionRevision == condRev
            && ReferenceEquals(cached.League, league)
            && cached.Key == key)
            return cached.Weapon;
        var handSubject = new StatConditions.Subject(Value: mainHand ? MainHandCondition : offHand ? OffHandCondition : null);
        var local = ItemWeaponStats.Calculate(item, (ms, min, max, range), catalog.Mods, handSubject,
            mainHand || offHand ? Stats.Has : null, level);
        var physical = local.Damage[GameServer.Core.World.DamageType.Physical];
        var sources = SupportedAttackDamage.WeaponSources(item, catalog.Mods);
        // "+# to Weapon Range" is in the same tenths of a metre as WeaponTypes' range.
        range += sources.GetValueOrDefault(Stat.LocalWeaponRangePlus);
        // The weapon's class decides Arcane Might's wand-only grant and the melee context of its own components.
        var weapon = new SkillCatalog.Unarmed(local.AttackMs, (int)physical.Min, (int)physical.Max, Math.Max(range, unarmed.Range))
        {
            LocalDamage = local.Damage, LocalSources = sources, OffHand = offHand,
            ItemClass = type.Class, UnlinkedSockets = SocketLayout.CountUnlinked(item),
            WieldingWand = type.Class == "Wand", Bow = type.Class == "Bow", Melee = type.Class is not ("Wand" or "Bow"),
        };
        byItem.AddOrUpdate(item, new WeaponInCacheEntry(catRev, modRev, extraRev, qtyVer, condRev, league, key, weapon));
        return weapon;
    }

    static readonly RuleTable<SkillCatalog,
        System.Collections.Concurrent.ConcurrentDictionary<int, SkillCatalog.Unarmed>> UnarmedOffHands = new();

    internal static SkillCatalog.Unarmed UnarmedOffHandFor(SkillCatalog skills, int classRow) =>
        UnarmedOffHands.GetOrCreateValue(skills).GetOrAdd(classRow,
            static (row, s) => s.UnarmedFor(row) with { OffHand = true }, skills);

    // The off-hand weapon of a dual-wielded attack (the active set's Offhand1), with the same values WeaponIn gives
    // the main hand. Null when there is nothing to swing with there (empty, a shield, a quiver) or the main hand
    // holds no weapon, except unencumbered Hollow Palm Technique which alternates unarmed main-hand and off-hand.
    public static SkillCatalog.Unarmed? OffhandWeaponFor(Player player)
    {
        var main = ActiveMainHand(player);
        if (main?.Type is not { } type || SkillsFor(player).WeaponBase(type.Row) is null)
            return main is null && ActiveOffHand(player) is null && IsHollowPalmUnencumbered(player)
                ? UnarmedOffHandFor(SkillsFor(player), player.Character.ClassRow) : null;
        var off = OffHandForAttack(main, ActiveOffHand(player), ItemsFor(player));
        return WeaponIn(player, off, isMain: false, isOff: true);
    }

    // The active off-hand weapon when swinging AttackHand.Off, including a solo off-hand weapon with an empty main hand.
    // OffhandWeaponFor remains dual-wield-only so dual-wield bonuses do not activate with an empty main hand.
    public static SkillCatalog.Unarmed? EquippedOffhandWeaponFor(Player player) =>
        OffhandWeaponFor(player) ?? WeaponIn(player, ActiveOffHand(player), isMain: false, isOff: true);

    public static (Dictionary<uint, int> Main, Dictionary<uint, int> Off) HandLocalStats(Player player)
    {
        Dictionary<uint, int> Local((Item Item, ItemCatalog.BaseType? Type)? hand, bool mainHand) => hand is { } active
            ? QualifiedHandLocalStats(player, active.Item, isMain: mainHand, isOff: !mainHand) : [];
        // Weapon swaps exchange the equipment rows; rows 14/15 remain inactive even when an active hand is empty.
        var main = ActiveMainHand(player);
        return (Local(main, true), Local(OffHandForAttack(main, ActiveOffHand(player), ItemsFor(player)), false));
    }

    // Current attack executors use the main hand. Read only its qualified active item; a shield, an inactive
    // weapon set or an unqualified weapon cannot supply local modifiers to this contact.
    public static IReadOnlyDictionary<uint, int>? MainHandLocalSources(Player player) =>
        WeaponFor(player).LocalSources;

    static bool OneHandMelee(ItemCatalog.BaseType type) => WeaponIdentity.OneHandMelee(type.Class);

    static IReadOnlyList<InventoryItem> WeaponProfileRow(Player player, byte row, IReadOnlyList<InventoryItem> items) =>
        DancingDervishManifested(player) && row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1
            ? [] : EnergyBladeRow(player, row, items);
    // Current actions and passive weapon conditions use only the hands' active rows. A normal weapon swap trades
    // these rows with 14/15 before recomputing pools; an explicit false is reserved for inspecting both stored sets.
    public static WeaponProfile WeaponProfileFor(Player player, bool activeSet = true)
    {
        var items = ItemsOf(player);
        var weapons = WeaponProfileFrom(row => WeaponProfileRow(player, row, items.Items(row)),
            id => IsInactive(player, id), ItemsFor(player), activeSet, () => HasShield(player));
        return weapons.Unarmed && IsHollowPalmUnencumbered(player) ? weapons.WithHollowPalm(true) : weapons;
    }

    // Animation suffixes and contact geometry use the physical weapon, not its additional gameplay identities.
    public static WeaponProfile AnimationWeaponProfileFor(Player player)
    {
        var items = ItemsOf(player);
        return WeaponProfileFrom(row => WeaponProfileRow(player, row, items.Items(row)),
            id => IsInactive(player, id), ItemsFor(player), activeSet: true, () => HasShield(player), expandedIdentities: false);
    }

    // WeaponProfileFor from rows read once (the stat snapshot's tail inputs hold rows 2 and 3, the active set's hands).
    public static WeaponProfile WeaponProfileFrom(Func<byte, IReadOnlyList<InventoryItem>> rowItems, Func<uint, bool> inactive,
        ItemCatalog catalog, bool activeSet, Func<bool> hasShield) =>
        WeaponProfileFrom(rowItems, inactive, catalog, activeSet, hasShield, expandedIdentities: true);

    static WeaponProfile WeaponProfileFrom(Func<byte, IReadOnlyList<InventoryItem>> rowItems, Func<uint, bool> inactive,
        ItemCatalog catalog, bool activeSet, Func<bool> hasShield, bool expandedIdentities)
    {
        // An inactive weapon (requirements not met) is not there at all: the class is unarmed, as the default attack's
        // unarmed fallback (WeaponFor) is.
        (Item Item, ItemCatalog.BaseType? Type)? At(byte row)
        {
            var items = rowItems(row);
            for (int i = 0; i < items.Count; i++)
                if (!inactive(items[i].Id) && catalog.ByHash(items[i].Item.TypeHash) is { } type)
                    return (items[i].Item, type);
            return null;
        }
        static bool OneHand(ItemCatalog.BaseType t) => OneHandMelee(t) || t.Class == "Wand";
        static bool TwoHandMelee(ItemCatalog.BaseType t) => IsTwoHandMeleeClass(t.Class);
        static bool Pair(ItemCatalog.BaseType? main, ItemCatalog.BaseType? off) =>
            main is { } m && off is { } o && OneHand(m) && OneHand(o);
        var first = At(PlayerInventories.Weapon1);
        var second = activeSet ? null : At(PlayerInventories.Weapon2);
        var main1 = first?.Type;
        var main2 = second?.Type;
        var off1 = At(PlayerInventories.Offhand1)?.Type;
        var off2 = activeSet ? null : At(PlayerInventories.Offhand2)?.Type;
        // A loop, not LINQ: every stat-sources lookup reaches this through ItemConditionFlags.
        bool AllTypes(byte row)
        {
            if (!expandedIdentities) return false;
            var items = rowItems(row);
            for (int k = 0; k < items.Count; k++)
                if (!inactive(items[k].Id) && WeaponIdentity.AllOneHandMelee(items[k].Item, catalog.Mods)) return true;
            return false;
        }
        bool mainAll1 = AllTypes(2), offAll1 = AllTypes(3),
            mainAll2 = !activeSet && AllTypes(14), offAll2 = !activeSet && AllTypes(15);
        bool allTypes = mainAll1 || offAll1 || mainAll2 || offAll2;
        bool staff = false, bow = false, oneHand = false, twoHand = false, anyMelee = false, oneHandMelee = false,
            twoHandMelee = false, axe = allTypes, sword = allTypes, mace = allTypes, claw = allTypes, dagger = allTypes, wand = false;
        void Accumulate(ItemCatalog.BaseType? t)
        {
            if (t is null) return;
            string cls = t.Class;
            if (cls is "Staff" or "Warstaff") staff = true;
            if (cls == "Bow") { bow = true; twoHand = true; }
            if (OneHandMelee(t)) { oneHand = true; oneHandMelee = true; anyMelee = true; }
            else if (cls == "Wand") { oneHand = true; wand = true; }
            if (TwoHandMelee(t)) { twoHand = true; twoHandMelee = true; anyMelee = true; }
            if (cls is "One Hand Axe" or "Two Hand Axe") axe = true;
            else if (cls is "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword") sword = true;
            else if (cls is "One Hand Mace" or "Two Hand Mace" or "Sceptre") mace = true;
            else if (cls == "Claw") claw = true;
            else if (cls is "Dagger" or "Rune Dagger") dagger = true;
        }
        Accumulate(main1); Accumulate(off1); Accumulate(main2); Accumulate(off2);
        var dual = Pair(main1, off1) || Pair(main2, off2)
            || CountsAsDualWielding(first?.Item, catalog.Mods) || CountsAsDualWielding(second?.Item, catalog.Mods);
        var claws = ((main1?.Class == "Claw" || mainAll1) && (off1?.Class == "Claw" || offAll1))
            || ((main2?.Class == "Claw" || mainAll2) && (off2?.Class == "Claw" || offAll2));
        var unarmed = main1 is null && main2 is null;
        var mainItem = (first ?? second)?.Item;
        IReadOnlyDictionary<uint, int> local = mainItem is null
            ? System.Collections.Frozen.FrozenDictionary<uint, int>.Empty
            : ItemModStats.LocalReadOnly(mainItem, catalog.Mods);
        return new WeaponProfile(
            Shield: activeSet ? off1?.Class == "Shield" : hasShield(),
            DualWield: dual,
            Staff: staff,
            Bow: bow,
            DualClaws: claws,
            Unarmed: unarmed,
            OneHand: oneHand,
            TwoHand: twoHand,
            Melee: unarmed || anyMelee,
            OneHandMelee: oneHandMelee,
            TwoHandMelee: twoHandMelee,
            Axe: axe,
            Sword: sword,
            Mace: mace,
            Claw: claw,
            Dagger: dagger,
            Wand: wand,
            // The main hand's local critical chance and accuracy feed its character calculations. Local attack speed
            // is item metadata here; ItemWeaponStats already includes it in that hand's duration.
            Critical: (main1 ?? main2) is { } main ? AddedBaseCriticalStrike.LocalWeaponChance(catalog.WeaponCritical(main),
                local.GetValueOrDefault(Stat.LocalCriticalStrikeChance),
                local.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPct),
                local.GetValueOrDefault(Stat.LocalWeaponCritChanceIs100) != 0) : 0,
            LocalAttackSpeedPct: local.GetValueOrDefault(Stat.LocalAttackSpeedPlusPct),
            LocalAccuracy: local.GetValueOrDefault(Stat.LocalAccuracyRating))
        {
            // The active set's hands, as the client names their animation stance (main hand, then off hand).
            // Native 0x141e9da30 forces default ("Unarmed") when main hand is empty and off hand is not a Shield.
            Stance = activeSet
                ? main1 is null && off1?.Class != "Shield" ? "" : SkillAnimations.StanceName(main1?.Stance ?? 0xff, off1?.Stance ?? 0xff)
                : null,
        };
    }

    // Both stored offhands, used only by the explicit inventory-wide profile inspection above.
    public static bool HasShield(Player player) => OffhandTypes(player).Any(t => t.Class == "Shield");

    // Base block comes from the active, requirement-enabled shield, like its local defences and global modifiers.
    public static int ShieldBaseBlock(Player player) => ActiveOffHand(player)?.Type is { Class: "Shield" } shield
        ? ItemsFor(player).ShieldBlock(shield) : 0;

    public static IEnumerable<ItemCatalog.BaseType> OffhandTypes(Player player)
    {
        var items = ItemsOf(player);
        foreach (byte row in new byte[] { PlayerInventories.Offhand1, 15 })
            foreach (var item in items.Items(row))
                if (ItemsFor(player).ByHash(item.Item.TypeHash) is { } type) yield return type;
    }

    public static PlayerInventories.Shape? ShapeOf(Item i) => Items.ByHash(i.TypeHash) is { } t
        ? new PlayerInventories.Shape(t.Width, t.Height, t.Class, t.MaxStack,
            t.BecomesWhenFull && Items.Row(t.FullStackRow) is { Supported: true } full ? () => ItemCatalog.Create(full) : null,
            t.IsFossil)
        {
            UsesBothHands = UsesBothHandSlots(i, Items.Mods),
            RequiresCorruptedGems = RequiresCorruptedSocketedGems(i),
        }
        : null;

    static bool RequiresCorruptedSocketedGems(Item item) =>
        item.Rarity == ItemRarity.Unique
        && ItemModStats.LocalValue(item, Items.Mods, Stat.LocalCanOnlySocketCorruptedGems) != 0;

    static bool UsesBothHandSlots(Item item, ModCatalog mods)
    {
        // Energy Blade retains the original weapon's equipment requirements.
        var original = item.OriginalItem ?? item;
        return original.Rarity == ItemRarity.Unique && original.Components.Contains("Weapon")
            && ItemModStats.LocalValue(original, mods, Stat.LocalWeaponUsesBothHands) != 0;
    }

    // The weapon type of an equipment row's item (its BaseItemTypes row), or null: the active (not inactive) item.
    public static ItemCatalog.BaseType? HandType(Player player, byte row) =>
        ItemsOf(player).Items(row).Where(i => !IsInactive(player, i.Id))
            .Select(i => ItemsFor(player).ByHash(i.Item.TypeHash)).FirstOrDefault();

    static ushort VisualOf(Item i, ItemCatalog.BaseType t) =>
        Items.IsVisual(i.VisualIdentity) ? i.VisualIdentity : t.VisualIdentity;

    // The record's type is the item's ItemClasses row + 1: the client checks skills' weapon restrictions against it.
    // The art is the item's own (a unique's is not its base type's), or the base type's when the client has no such row.
    public static VisibleItem? LookOf(Item i) => Items.ByHash(i.TypeHash) is { } t
        ? new VisibleItem(0, VisualOf(i, t), t.Stance,
            t.ClassRow is >= 0 and < 255 ? (byte)(t.ClassRow + 1) : (byte)1)
            { SkinVisual = i.SkinTransferSource is { } source && Items.ByHash(source.TypeHash) is { } donor ? VisualOf(source, donor) : (ushort)0 } : null;

    // What the model wears: the equipped items, dressed in the worn cosmetics (CosmeticEffects). A skin replaces the item's
    // art in its entry's first reference and a weapon effect fills the second; attachments and character effects fill the
    // model slots no item uses, which go out empty when nothing is worn there so taking one off clears it. An armour or
    // jewellery skin shows with nothing equipped in its slot too; the hands and the quiver need their item.
    public static IReadOnlyList<VisibleItem> Looks(Player player, PlayerInventories items)
    {
        var looks = items.Equipped(LookOf).ToList();
        // A weapon whose requirements are not met is not in the hands (WeaponProfileFor, WeaponFor): the model leaves it out
        // and its slot goes out empty, so the client greys out the skills that need it (11-skills.md §10a) and the default
        // attack punches, while the inventory still shows the item where it is.
        foreach (var (row, slot) in new[] { (PlayerInventories.Weapon1, (byte)0), (PlayerInventories.Offhand1, (byte)1) })
        {
            int hand = looks.FindIndex(l => l.Slot == slot);
            if (hand < 0 || EnergyBladeRow(player, row, items.Items(row)) is not [var held, ..]) continue;
            looks[hand] = IsInactive(player, held.Id) ? VisibleItem.Empty(slot) : LookOf(held.Item) is { } look
                ? look with { Slot = slot } : looks[hand];
        }
        // A bow is held in the left hand, and its model slot is not the main hand's: BowSetup holds the record the live server
        // sends (the bow's art in slot 1, an arrow in slot 0 with the weapon type and stance, the quiver on the back in 7).
        var weapon = HandType(player, PlayerInventories.Weapon1);
        // The ItemClasses row of the item in each model slot (LookOf's type is the row + 1): a skin or a weapon effect is
        // drawn only on an item of a class it lists.
        var classes = looks.Where(l => l.VisualIdentity != 0).GroupBy(l => l.Slot).ToDictionary(g => g.Key, g => g.First().Type - 1);
        if (weapon is { Class: "Bow" } bow)
        {
            int quiver = looks.FindIndex(l => l.Slot == 1 && l.VisualIdentity != 0);
            ushort quiverArt = quiver >= 0 ? looks[quiver].VisualIdentity : ItemsFor(player).Visual("DefaultQuiver") ?? 0x328b;
            var heldBow = looks.Find(l => l.Slot == 0);
            ushort bowArt = heldBow is { VisualIdentity: not 0 } ? heldBow.VisualIdentity : bow.VisualIdentity;
            byte quiverType = quiver >= 0 && looks[quiver].Type != 0 ? looks[quiver].Type : BowSetup.NoWeaponType;
            ushort bowSkin = heldBow?.SkinVisual ?? 0, quiverSkin = quiver >= 0 ? looks[quiver].SkinVisual : (ushort)0;
            // The bow moves to the left hand's entry and the worn quiver to the back; the default quiver is no item.
            classes.Remove(0);
            classes.Remove(7);
            if (quiver >= 0) classes[7] = looks[quiver].Type - 1;
            classes[1] = bow.ClassRow;
            looks.RemoveAll(l => l.Slot is 0 or 1 or 7);
            looks.AddRange(BowSetup.Entries(bow, bowArt, ItemsFor(player).Visual("DefaultArrow") ?? 0xb2f6, quiverArt, quiverType)
                .Select(l => l.Slot switch { 1 => l with { SkinVisual = bowSkin }, 7 => l with { SkinVisual = quiverSkin }, _ => l }));
        }
        var cosmeticSlots = CosmeticEffects.CosmeticOnlySlots.ToDictionary(s => s, VisibleItem.Empty);
        foreach (var worn in WornCosmetics(player))
        {
            if (MtxEffects.SlotOf(worn.Slot) is not { ModelSlot: byte model } slot || MtxEffects.Of(worn.MtxTypeHash) is not { } fx) continue;
            byte tier = fx.ResolveTier(worn.Option);
            if (cosmeticSlots.ContainsKey(model))
            {
                if (fx.Visual != 0)
                    cosmeticSlots[model] = new VisibleItem(model, fx.Visual) { SkinVisual = fx.Visual, SkinHash = worn.MtxTypeHash, SkinTier = tier };
                continue;
            }
            // With a bow the main hand's cosmetics dress the bow, which is the left hand's entry, and the off hand's dress
            // the quiver on the back ("Changes the appearance of any equipped Quiver").
            if (weapon is { Class: "Bow" } && model is 0 or 1) model = model == 0 ? (byte)1 : (byte)7;
            int at = looks.FindIndex(l => l.Slot == model);
            if (at < 0) continue;
            if (looks[at].VisualIdentity == 0)
            {
                // Nothing equipped there: the skin is an entry of its own, as in the cosmetic-only slots. A weapon the
                // character does not hold would change its stance and which skills the client allows.
                if (slot.IsWeaponEffect || fx.Visual == 0) continue;
                if (EmptySlotClass(model) is not int slotClass || !fx.Fits(slotClass)) continue;
                looks[at] = new VisibleItem(model, fx.Visual)
                    { SkinVisual = fx.Visual, SkinHash = worn.MtxTypeHash, SkinTier = tier };
                continue;
            }
            if (!classes.TryGetValue(model, out int itemClass) || !fx.Fits(itemClass)) continue;   // not an item it dresses
            if (slot.IsWeaponEffect && fx.WeaponEffect != 0)
                looks[at] = looks[at] with { EffectVisual = fx.WeaponEffect, EffectHash = worn.MtxTypeHash, EffectTier = tier };
            else if (!slot.IsWeaponEffect && fx.Visual != 0)
                looks[at] = looks[at] with { SkinVisual = fx.Visual, SkinHash = worn.MtxTypeHash, SkinTier = tier };
        }
        return [.. looks, .. cosmeticSlots.Values];
    }

    // The ItemClasses row of what goes in a model slot whose skin shows without an item, or null for the hands and
    // the quiver.
    static int? EmptySlotClass(byte model) => model switch
    {
        2 => 24,        // Body Armour
        4 => 25,        // Helmet
        5 => 22,        // Gloves
        6 => 23,        // Boots
        8 or 9 => 5,    // Ring
        10 => 21,       // Belt
        11 => 4,        // Amulet
        _ => null,
    };

    // The stats worn cosmetics give the character (footprints, apparitions, …), summed per stat. A pet is the stat the client
    // spawns it from: pet_slot1 for the first Pet slot (MicrotransactionSlot 18), pet_slot2 for the second (19).
    // Skill Gem Effect (slot 49) is left out: its skill_art_variation belongs to one skill's stats, not the character's.
    // A Flask Effect slot's flask_effect_variation belongs to its flask's buff (FlaskEffectVisual); its other stats stay.
    // The stats the client reads in place of a cosmetic's own join them (CosmeticDerivedStats): it does not work out a
    // derived stat for a player the server describes.
    public static IEnumerable<(uint Stat, int Value)> CosmeticStats(Player player)
    {
        var equipped = WornCosmetics(player);
        if (equipped.Count == 0) return [];
        Dictionary<uint, long>? sums = null;
        void Add(uint stat, int value)
        {
            sums ??= [];
            sums[stat] = sums.GetValueOrDefault(stat) + value;
        }
        // A tiered cosmetic's tier stats (Effect.TierStats) at the worn tier join its own.
        foreach (var w in equipped)
        {
            if (w.Slot == 49 || MtxEffects.Of(w.MtxTypeHash) is not { } fx) continue;
            bool flask = IsFlaskEffectSlot(w.Slot);
            for (int i = 0; i < fx.Stats.Count; i++)
            {
                var (stat, value) = fx.Stats[i];
                if (!flask || stat != Stat.FlaskEffectVariation) Add(stat, value);
            }
            if (fx.Pet != 0)
            {
                uint petStat = w.Slot == 19 ? Stat.PetSlot2 : Stat.PetSlot1;
                if (!flask || petStat != Stat.FlaskEffectVariation) Add(petStat, fx.Pet);
            }
            // The Currency Orb Charge Effect's picked orb (its option; the first when none is picked).
            if (fx.ActiveTierStat != 0) (sums ??= []).TryAdd(fx.ActiveTierStat, Math.Max(1, (int)w.Option));
            if (fx.TierCount > 0)
            {
                var tierStats = fx.StatsAtTier(fx.ResolveTier(w.Option));
                for (int i = 0; i < tierStats.Count; i++)
                {
                    var (stat, value) = tierStats[i];
                    if (!flask || stat != Stat.FlaskEffectVariation) Add(stat, value);
                }
            }
        }
        if (sums is null) return [];
        var byStat = new Dictionary<uint, int>(sums.Count);
        var result = new List<(uint Stat, int Value)>(sums.Count);
        foreach (var (stat, sum) in sums)
        {
            int value = ActorScale.IsInput(stat) ? ActorScale.Saturate(sum) : (int)sum;
            byStat[stat] = value;
            result.Add((stat, value));
        }
        foreach (var derived in CosmeticDerivedStats(player, byStat)) result.Add(derived);
        return result;
    }

    // Challenge counts only unlock the client's past-league tiers. Keep them out of actor-scale and hit calculations.
    static void AddClientCosmeticStats(Player player, Dictionary<uint, int> stats)
    {
        foreach (var (key, value) in CosmeticStats(player))
            if (!ActorScale.IsInput(key)) stats.TryAdd(key, value);
        foreach (var (key, value) in CosmeticEffects.PastLeagueChallengeStats()) stats.TryAdd(key, value);
    }

    public static IEnumerable<(uint Stat, int Value)> CosmeticScaleSources(Player player) =>
        CosmeticStats(player).Where(s => ActorScale.IsInput(s.Stat));

    // What the player wears changed (an item went into or out of a visible equipment row): 0x2bc Inventories for the model,
    // then the Actor skill list again, since the gems socketed in the equipment grant skills.
    public static async Task SendEquipment(Player player, PlayerInventories items, bool refreshCosmetics = true)
    {
        RefreshVaalSouls(player);
        // Refresh the canonical inactive qualification before reconciling grants: a swapped item may change another
        // worn item's requirements. Keep the same mutation lock as owned spawn commits.
        bool bladeEnded;
        using (ProjectileMutation(player, advance: false, phase: "equipment output"))
        {
            bladeEnded = ReconcileEnergyBlade(player);
            RecomputePoolsAndSpeed(player);
            ReconcileBeastCompanionsLocked(player);
            player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
        }
        if (bladeEnded) await SendEnergyBladeInventories(player);
        await SendModel(player, Looks(player, items), "equipment");
        // The socketed gems may have changed: the Cosmetics tab's skill slots follow them.
        if (refreshCosmetics) await SendWornCosmetics(player, "equipment changed");
        await SendSkills(player);
        await SendPlayerStatSnapshot(player,
            () => PlayerStatsOffFrames(player),
            "0x01b3 player stats (equipment)");
        await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (equipment)");
        await RunMinionDeathHits(player);
        await CheckEquipmentAchievements(player, items);
    }

    public static async Task SendModel(Player player,
        IReadOnlyList<VisibleItem> equipped, string why)
    {
        player.ModelHands = HandsKey(equipped);
        await SendWorldRecord(player, player.Id, InstanceEntities.PlayerEquipmentUpdate(player.Id, equipped),
            $"0x02bc player equipment ({why}): {string.Join(", ", equipped.Select(e => $"slot {e.Slot} visual 0x{e.VisualIdentity:x4} stance {e.Stance}"))}");
    }

    // The hands' part of the model (main hand 0, off hand 1, a bow's quiver 7) as it was last sent.
    public static string HandsKey(IEnumerable<VisibleItem> equipped) => string.Join(",",
        equipped.Where(e => e.Slot is 0 or 1 or 7).OrderBy(e => e.Slot).Select(e => $"{e.Slot}:{e.VisualIdentity:x4}:{e.SkinVisual:x4}:{e.Type}"));

    // A weapon's requirements can start or stop being met while the equipment stays (a level, a passive, another item's
    // attributes): the model follows, so a weapon that became inactive leaves the hands and one that qualifies again returns.
    public static async Task SendModelIfHandsChanged(Player player)
    {
        var equipped = Looks(player, ItemsOf(player));
        if (player.ModelHands is { } sent && sent != HandsKey(equipped))
            await SendModel(player, equipped, "weapon requirements changed");
    }

    // Takes the held item off the cursor (0xbf); null when nothing is held.
    public static async Task<InventoryItem?> TakeHeld(Player player, PlayerInventories items, string why)
    {
        if (items.Items(PlayerInventories.Cursor) is not [var held, ..] || items.Remove(PlayerInventories.Cursor, held.Id) is null) return null;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [held.Id], []), $"0x00bf cursor: remove item {held.Id} ({why})");
        return held;
    }
}

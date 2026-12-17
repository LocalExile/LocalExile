using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    [Flags]
    enum GearPresence { None = 0, Unique = 1, Pinnacle = 2 }

    sealed class AnimatedGearState
    {
        public GearPresence Watched, Applied;
        public double CheckAfter;
        public GameArea? Area;
    }

    // The item set lasts for the fighter's lifetime. Replacing an item creates a new fighter.
    static readonly RuleTable<GolemState.Golem, AnimatedGearState> AnimatedGearStates = new();

    static GearPresence AnimatedGearConditions(IEnumerable<Item> items, ModCatalog mods)
    {
        var watched = GearPresence.None;
        foreach (var item in items)
            foreach (var mod in ItemModStats.AllMods(item))
                if (mods.ByHash(mod.Hash) is { } row)
                    for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                        if (mod.Values[i] != 0)
                            watched |= row.Stats[i].Id switch
                            {
                                Stat.LocalInfluenceModRequiresUniqueMonsterPresence => GearPresence.Unique,
                                Stat.LocalInfluenceModRequiresCelestialBossPresence => GearPresence.Pinnacle,
                                _ => GearPresence.None,
                            };
        return watched;
    }

    static GearPresence AnimatedEnemiesInRange(Player player, (int X, int Y) at, double now, GearPresence watched)
    {
        var present = GearPresence.None;
        var area = player.Area;
        if (watched == present || area.Monsters.Count == 0 || !double.IsFinite(now)) return present;
        var candidates = nearbyRareCandidates ??= [];
        candidates.Clear();
        area.Grid.Near(at, PresenceRadius + GameArea.WalkSlack, candidates);
        foreach (var id in candidates)
        {
            if (!area.Monsters.TryGetValue(id.Value, out var enemy) || !enemy.Hostile || enemy.Dead || enemy.Life == 0
                || Dist(at, enemy.Walk.Position(now)) > PresenceRadius) continue;
            if (enemy.Rarity == MonsterRarity.Unique) present |= GearPresence.Unique;
            if ((watched & GearPresence.Pinnacle) != 0 && BossMods.Has(enemy.Variety, BossMods.PinnacleAtlasBoss))
                present |= GearPresence.Pinnacle;
            if ((present & watched) == watched) break;
        }
        return present & watched;
    }

    static GearPresence PresenceOfAnimatedGear(Player player, (int X, int Y) at, double now,
        GearPresence watched, bool areaLocked)
    {
        if (areaLocked) return AnimatedEnemiesInRange(player, at, now, watched);
        using (ProjectileMutation(player, advance: false))
            return AnimatedEnemiesInRange(player, at, now, watched);
    }

    public static void ApplyWornAbyssBonuses(IReadOnlyList<Item> sources, ItemCatalog catalog, Dictionary<uint, int> stats)
    {
        AbyssJewels.Count(sources, catalog, Stats, stats);
        ApplyAbyssJewelBonuses(stats);
        int count = stats.GetValueOrDefault(Stat.NumberOfAbyssJewels);
        void AddPool(uint target, uint perJewel)
        {
            if (stats.GetValueOrDefault(perJewel) is int bonus and not 0)
                stats[target] = ActorScale.Saturate(stats.GetValueOrDefault(target) + (long)bonus * count);
        }
        AddPool(Stat.MaximumLifePlusPct, Stat.MaximumLifePlusPctPerAbyssalJewelAffectingYou);
        AddPool(Stat.MaximumManaPlusPct, Stat.MaximumManaPlusPctPerAbyssalJewelAffectingYou);
    }

    static IReadOnlyDictionary<uint, int> GuardianItemStats(GolemState.Golem fighter, ItemCatalog catalog,
        Dictionary<string, bool>? presence)
    {
        // Count only the guardian's own items. GolemSkills handles the empty off hand separately,
        // including weapons that occupy both slots.
        var equipment = fighter.Equipment.Select(pair =>
            (Row: pair.Key, Item: new InventoryItem(pair.Key, 0, 0, pair.Value))).ToArray();
        var counts = EquipmentConditionValues(equipment, catalog);
        var profile = WeaponProfileFrom(row => fighter.Equipment.TryGetValue(row, out var item)
            ? [new InventoryItem(row, 0, 0, item)] : [], static _ => false, catalog, activeSet: true, static () => false);
        var conditions = presence ?? new Dictionary<string, bool>();
        conditions["_while_no_life_is_reserved"] = true;
        SetWeaponConditionFlags(conditions, profile);
        var flags = QualifiedEquipmentItemFlags(conditions, equipment, catalog);
        // Socketed abyss jewels contribute rolls. Only their hosts count as worn pieces.
        var sources = AbyssJewels.Sources(fighter.Equipment.Values, catalog).ToArray();
        var stats = ItemModStats.Sum(sources, catalog.Mods,
            subject: new(DualWield: profile.DualWield, Shield: profile.Shield, TwoHanded: profile.TwoHand,
                OneHanded: profile.OneHand, Axe: profile.Axe, Flags: flags,
                Value: key => counts.TryGetValue(key, out int value) ? value : null,
                NamedConditions: NamedItemConditionSuffixes, InfluencedEquipment: fighter.Equipment.Values),
            statExists: Stats.Has);
        if (sources.Length > fighter.Equipment.Count) ApplyWornAbyssBonuses(sources, catalog, stats);
        if (counts["equipped_unique_influence_amoung_equipped_non_amulet"] < 6)
            stats.Remove(Stat.GainElementalConfluxIf6UniqueInfluenceAmoungEquippedNonAmuletItems);
        ItemStatAliases.Apply(stats);
        return stats;
    }

    // WornItemSum caches by equipment identity. A conditional roll also depends on the wearer's location.
    static void RefreshAnimatedGear(Player player, GolemState.Golem fighter, (int X, int Y) at, double now, bool areaLocked)
    {
        AnimatedGearState? state = null;
        GearPresence? nearby = null;
        if (fighter.Definition.Kind is "AnimatedGuardian" or "Clone")
        {
            if (AnimatedGearStates.TryGetValue(fighter, out state))
            {
                if (state.Watched == GearPresence.None) return;
                if (ReferenceEquals(state.Area, player.Area) && double.IsFinite(now) && now < state.CheckAfter) return;
                state.Area = player.Area;
                state.CheckAfter = double.IsFinite(now) ? now + 0.25 : 0;
                nearby = PresenceOfAnimatedGear(player, at, now, state.Watched, areaLocked);
                if (state.Applied == nearby) return;
            }
            else state = AnimatedGearStates.GetOrCreateValue(fighter);
        }

        using var leagueScope = new GameEvents.ItemLeagueScope(player);
        var catalog = ItemsFor(player);
        bool inheritGloves = fighter.Definition.Kind == "Clone"
            && fighter.Equipment.GetValueOrDefault(PlayerInventories.Offhand1) is { } quiver
            && catalog.ByHash(quiver.TypeHash)?.Class == "Quiver"
            && PlainItemSum(quiver, catalog.Mods).GetValueOrDefault(Stat.BlinkAndMirrorArrowClonesInheritGloves) != 0;
        IEnumerable<Item> items = fighter.Definition.Kind == "Clone"
            ? WithQuiverModifierEffect([.. fighter.Equipment.Where(p => p.Key is PlayerInventories.Weapon1 or PlayerInventories.Offhand1
                || inheritGloves && p.Key == PlayerInventories.Gloves).Select(p => p.Value)], catalog, new Dictionary<uint, int>())
            : fighter.Equipment.Values;
        if (state is not null && state.Watched == GearPresence.None)
            state.Watched = AnimatedGearConditions(items, catalog.Mods);
        Dictionary<string, bool>? flags = null;
        if (state is not null && state.Watched != GearPresence.None)
        {
            state.Area = player.Area;
            state.Applied = nearby ?? PresenceOfAnimatedGear(player, at, now, state.Watched, areaLocked);
            state.CheckAfter = double.IsFinite(now) ? now + 0.25 : 0;
            flags = new Dictionary<string, bool>
            {
                [StatConditions.UniqueEnemyInPresence] = (state.Applied & GearPresence.Unique) != 0,
                [StatConditions.CelestialBossInPresence] = (state.Applied & GearPresence.Pinnacle) != 0,
            };
        }
        var equipped = items as IReadOnlyList<Item> ?? items.ToArray();
        if (fighter.Definition.Kind == "AnimatedGuardian")
            fighter.Gear = new(GuardianItemStats(fighter, catalog, flags));
        else
        {
            // Expand only after selecting the clone's inherited items. Other player sockets stay with the owner.
            var sources = AbyssJewels.Sources(equipped, catalog).ToArray();
            fighter.Gear = flags is not null
                ? new(ItemModStats.Sum(sources, catalog.Mods, subject: new(Flags: flags)))
                : new(WornItemSum(player, sources));
            if (sources.Length > equipped.Count) ApplyWornAbyssBonuses(sources, catalog, fighter.Gear);
        }
        if (inheritGloves)
        {
            // Count only the clone's bow, quiver and inherited gloves.
            int elder = equipped.Count(item => (item.Influences & ItemInfluence.Elder) != 0);
            void PerElder(uint stat, uint target)
            {
                if (elder > 0 && fighter.Gear.TryGetValue(stat, out int value) && value != 0)
                    fighter.Gear[target] = ActorScale.Saturate((long)fighter.Gear.GetValueOrDefault(target) + (long)value * elder);
            }
            PerElder(Stat.MaximumLifePerEquippedElderItem, Stat.BaseMaximumLife);
            PerElder(Stat.NonDamagingAilmentEffectPlusPctPerEquippedElderItem, Stat.NonDamagingAilmentEffectPlusPct);
            PerElder(Stat.AilmentDamagePlusPctPerEquippedElderItem, Stat.BaseAilmentDamagePlusPct);
            PerElder(Stat.AilmentDotMultiplierPlusPerEquippedElderItem, Stat.AilmentDotMultiplierPlus);
        }
        // The guardian's local helmet aura is already shared through SyncGuardianItemAuras.
        EmptySocketPools.ApplyItemSocketScaling(equipped, catalog.Mods, fighter.Gear, includeLocal: false);
        // Saemus' Gift stores a local coefficient. Read the already scaled quiver, not the owner's attributes.
        if (fighter.Definition.Kind == "Clone")
            foreach (var item in equipped)
                if (catalog.ByHash(item.TypeHash)?.Class == "Quiver")
                {
                    const uint key = Stat.LightningDamagePlusPctPer10Intelligence;
                    int value = ItemModStats.LocalValue(item, catalog.Mods, key);
                    if (value != 0) fighter.Gear[key] = ActorScale.Add(key, fighter.Gear.GetValueOrDefault(key), value);
                }
        if (fighter.Definition.Kind == "AnimatedGuardian" || inheritGloves)
        {
            foreach (var (slot, defenceItem) in fighter.Equipment)
            {
                if (inheritGloves && slot != PlayerInventories.Gloves) continue;
                if (slot is not (PlayerInventories.BodyArmour or PlayerInventories.Helmet or PlayerInventories.Gloves
                    or PlayerInventories.Boots or PlayerInventories.Offhand1)
                    || catalog.ByHash(defenceItem.TypeHash) is not { } type) continue;
                if (slot == PlayerInventories.Offhand1 && type.Class == "Shield")
                    AddDefence(Stat.MonsterBaseBlockPct, ItemModStats.ShieldBlock(catalog, defenceItem, type));
                if (catalog.Defences(type) is not { } defences) continue;
                var (armour, evasion, shield) = ItemDefences.Calculate(defenceItem, defences, catalog.Mods);
                AddDefence(Stat.BasePhysicalDamageReductionRating, armour);
                AddDefence(Stat.BaseEvasionRating, evasion);
                AddDefence(Stat.BaseMaximumEnergyShield, shield);
                if (slot == PlayerInventories.Offhand1 && type.Class == "Shield")
                {
                    // Cerberus Limb reads only the shield's local defences, before global scaling.
                    int Coefficient(uint key) => fighter.Gear.GetValueOrDefault(key);
                    var bonus = DynamicScalingStats.ShieldConversionBonuses(armour, shield, Coefficient);
                    AddDefence(Stat.BasePhysicalDamageReductionRating, ActorScale.Saturate(
                        (long)(evasion / 5) * Coefficient(Stat.PhysicalDamageReductionRatingPer5EvasionOnShield)));
                    AddDefence(Stat.BaseEvasionRating, ActorScale.Saturate(bonus.Evasion));
                    AddDefence(Stat.BaseMaximumEnergyShield, ActorScale.Saturate(bonus.EnergyShield));
                }
            }
            int conditionalShield = GolemStat(fighter.Gear, Stat.MaximumEnergyShieldPlusIfNoDefenceModifiersOnEquipmentExceptBodyArmour);
            if (fighter.Definition.Kind == "AnimatedGuardian" && conditionalShield > 0 && !fighter.Equipment.Any(slot => slot.Key != PlayerInventories.BodyArmour
                && HasDefenceModifier(slot.Value)))
                AddDefence(Stat.BaseMaximumEnergyShield, conditionalShield);

            bool HasDefenceModifier(Item item)
            {
                foreach (var mod in ItemModStats.AllMods(item))
                    if (catalog.Mods.ByHash(mod.Hash) is { } row && row.Tags.Contains("defences")) return true;
                return false;
            }

            void AddDefence(uint stat, int value)
            {
                if (value > 0)
                    fighter.Gear[stat] = ActorScale.Saturate((long)fighter.Gear.GetValueOrDefault(stat) + value);
            }
        }
        if (fighter.Definition.Kind is "Clone" or "AnimatedWeapon" or "VaalAnimatedWeapon")
            ItemStatAliases.Apply(fighter.Gear);
    }

    static (byte Slot, byte X, byte Y)[] AnimatedGuardianPanelSlots = [];

    static void LoadAnimatedGuardianPanelSlots() =>
        AnimatedGuardianPanelSlots = [.. ClientTables.TableOrEmpty("AnimatedGuardianInventories")
            .Select(row => ((byte)row.Int("Inventory"), (byte)row.Int("__col1"), (byte)row.Int("__col4")))];

    static Task SyncAnimatedGuardianPanel(Player player)
    {
        const byte row = PlayerInventories.AnimatedGuardianEquipment;
        var state = player.Summons;
        var items = ItemsOf(player);
        Dictionary<byte, Item> equipment;
        (Dictionary<byte, Item>? Equipment, uint[]? ItemIds) shown;
        GolemState.Golem? guardian;
        Dictionary<byte, Item>? next;
        GameArea area;
        using (ProjectileMutation(player, advance: false))
        {
            equipment = state.GuardianEquipment;
            shown = state.PresentedGuardianEquipment;
            if (equipment.Count == 0 && shown.ItemIds is null) return Task.CompletedTask;

            // Saved inventory contents from older versions remain recoverable through the remove-only panel.
            guardian = equipment.Count > 0 && items.Items(row).Count == 0
                ? state.Fighters.Values.FirstOrDefault(f => f.Definition.Kind == "AnimatedGuardian" && !f.Monster.Dead && f.Monster.Life > 0)
                : null;
            next = guardian is null ? null : equipment;
            if (ReferenceEquals(shown.Equipment, next)) return Task.CompletedTask;
            area = player.Area;
        }

        // These ids exist only on the client. The authoritative items stay on the guardian.
        InventoryItem[] added = next is null ? [] : [.. AnimatedGuardianPanelSlots.Where(slot => next.ContainsKey(slot.Slot))
            .Select(slot => new InventoryItem(0x7000_0000u + slot.Slot, slot.X, slot.Y,
                next[slot.Slot] with { MercenaryLocked = true }))];
        return Send(player, [], $"0x00bf Animated Guardian panel items {added.Length}",
            atGate: () =>
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Area != area
                    || !ReferenceEquals(equipment, state.GuardianEquipment) || state.PresentedGuardianEquipment != shown
                    || (guardian is not null && (guardian.Monster.Dead || guardian.Monster.Life == 0 || items.Items(row).Count > 0)))
                    return null;
                var message = InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), shown.ItemIds ?? [], added);
                state.PresentedGuardianEquipment = next is null ? default : (next, [.. added.Select(item => item.Id)]);
                return message;
            });
    }

    internal sealed record AnimatedGuardianGear(Dictionary<byte, Item> Reference, Dictionary<byte, Item> Equipment);

    internal sealed record AnimatedSource(uint Id, WorldItemObject? Ground, Dictionary<byte, Item> Equipment,
        AnimatedGuardianGear? GuardianGear = null, BladefallTrarthusState? BladeSource = null, (int X, int Y)? BladeAt = null);

    sealed record GuardianItemDefences(ItemCatalog Catalog, IReadOnlyDictionary<uint, int> Sources,
        int Armour, int Evasion, int EnergyShield);
    static readonly RuleTable<Item, GuardianItemDefences> GuardianDefenceValues = new();

    static GuardianItemDefences GuardianDefences(Item item, ItemCatalog catalog)
    {
        // LocalReadOnly replaces the snapshot on a mod revision, extra provider change or league switch.
        var sources = ItemModStats.LocalReadOnly(item, catalog.Mods);
        if (GuardianDefenceValues.TryGetValue(item, out var values) && ReferenceEquals(values.Catalog, catalog)
            && ReferenceEquals(values.Sources, sources)) return values;
        var local = catalog.ByHash(item.TypeHash) is { } type && catalog.Defences(type) is { } basis
            ? ItemDefences.Calculate(item, basis, catalog.Mods) : default;
        values = new(catalog, sources, local.Armour, local.Evasion, local.EnergyShield);
        GuardianDefenceValues.AddOrUpdate(item, values);
        return values;
    }

    static (int Armour, int Evasion, int EnergyShield) SharedGuardianDefences(Player player, GolemState.Golem weapon,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (weapon.Definition.Kind is not ("AnimatedWeapon" or "VaalAnimatedWeapon")
            || playerStats.GetValueOrDefault(Stat.DefencesFromAnimatedGuardiansItemsApplyToAnimatedWeapon) == 0)
            return default;

        var guardian = player.Summons.Fighters.Values.FirstOrDefault(fighter => fighter.Definition.Kind == "AnimatedGuardian"
            && fighter.Monster is { Dead: false, Life: > 0 } && GolemCurrent(player, fighter));
        if (guardian is null) return default;

        var catalog = ItemsFor(player);
        long armour = 0, evasion = 0, shield = 0;
        bool twoHanded = guardian.Equipment.GetValueOrDefault(PlayerInventories.Weapon1) is { } hand
            && GuardianWeaponUsesBothHands(hand, catalog);
        foreach (var (slot, item) in guardian.Equipment)
        {
            if (twoHanded && slot == PlayerInventories.Offhand1) continue;
            var values = GuardianDefences(item, catalog);
            armour += values.Armour;
            evasion += values.Evasion;
            shield += values.EnergyShield;
        }
        return (ActorScale.Saturate(armour), ActorScale.Saturate(evasion), ActorScale.Saturate(shield));
    }

    static string AnimatedGuardianDeathKey(Player player) =>
        "Game.AnimatedGuardianDeath:" + CharacterName(player).ToUpperInvariant();

    static void RecordAnimatedGuardianDeath(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null)
            player.Instance?.ContentState.TryAdd(AnimatedGuardianDeathKey(player), "1");
    }

    static bool AnimatedGuardianUnavailable(Player player) =>
        HideoutCatalog.ByArea(player.Layout.Hash) is null
        && player.Instance?.ContentState.ContainsKey(AnimatedGuardianDeathKey(player)) == true;

    static AnimatedGuardianGear? CaptureAnimatedGuardianGearLocked(Player player, SummonCatalog.Definition definition) =>
        definition.Family == "AnimatedGuardian"
            ? new(player.Summons.GuardianEquipment, new(player.Summons.GuardianEquipment))
            : null;

    static bool AnimatedGuardianGearCurrentLocked(Player player, AnimatedGuardianGear gear)
    {
        var current = player.Summons.GuardianEquipment;
        return ReferenceEquals(current, gear.Reference) && current.Count == gear.Equipment.Count
            && current.All(pair => gear.Equipment.TryGetValue(pair.Key, out var item) && ReferenceEquals(item, pair.Value));
    }

    static AnimatedSource? AnimatedItems(Player player, SummonCatalog.Definition definition, SupportedGem gem,
        (int X, int Y) aim, uint target, Dictionary<byte, Item>? restored, double radius = 15)
    {
        var guardian = CaptureAnimatedGuardianGearLocked(player, definition);
        if (restored is not null) return new(0, null, new(restored), guardian);
        if (definition.Id == "AnimateWeaponAltX")
        {
            if (ActiveMainHand(player) is not { Type: { } type } hand
                || WeaponIn(player, hand) is not { Melee: true }
                || ItemModStats.LevelRequirement(hand.Item, type.DropLevel, ItemsFor(player).Mods)
                    > GolemStat(gem.Stats, Stat.AnimateItemMaximumLevelRequirement)) return null;
            return new(0, null, new() { [2] = hand.Item }, guardian);
        }
        if (definition.Family == "Clone")
        {
            if (ActiveMainHand(player) is not { Type.Class: "Bow" } bow) return null;
            var equipment = ItemsOf(player).EquipmentSnapshot().ToDictionary(p => p.Row, p => p.Item.Item);
            return new(0, null, equipment);
        }
        byte Slot(Item item) => AnimatedItemSlot(player, definition, gem, item);
        bool supportsBlades = definition.Id is "AnimateWeapon" or "AnimateWeaponAltY" or JorrhastAnimateWeaponEffect;
        bool rangedBlade = definition.Id == "AnimateWeaponAltY";
        bool explicitTarget = target != 0 && target != player.Id;
        if (explicitTarget && supportsBlades
            && LingeringBladeForAnimate(player, aim, double.PositiveInfinity, rangedBlade, target) is { } targetedBlade)
            return targetedBlade;
        if (explicitTarget && !GroundItemVisibleTo(player, target)) return null;
        var ground = explicitTarget ? player.Instance.Ground.Get(target) : null;
        if (explicitTarget && ground is null) return null;
        uint id = explicitTarget ? target : 0;
        if (ground is null)
        {
            var found = player.Instance.Ground.Within(aim.X, aim.Y, radius, p => Slot(p.Item) != 0)
                .Where(p => GroundItemVisibleTo(player, p.Id)).OrderBy(p => Dist((p.Item.GridX, p.Item.GridY), aim)).FirstOrDefault();
            id = found.Id; ground = found.Item;
            if (supportsBlades
                && LingeringBladeForAnimate(player, aim,
                    ground is null ? radius : Math.Max(0, Dist((ground.GridX, ground.GridY), aim) - 1e-6),
                    rangedBlade) is { } blade)
                return blade;
        }
        var gear = guardian is null ? [] : new Dictionary<byte, Item>(guardian.Equipment);
        if (ground is null) return gear.Count > 0 ? new(0, null, gear, guardian) : null;
        byte slot = Slot(ground.Item);
        if (slot == 0) return null;
        if (guardian is not null)
        {
            var catalog = ItemsFor(player);
            if (slot == PlayerInventories.Weapon1 && GuardianWeaponUsesBothHands(ground.Item, catalog))
                gear.Remove(PlayerInventories.Offhand1);
            else if (slot == PlayerInventories.Offhand1 && gear.GetValueOrDefault(PlayerInventories.Weapon1) is { } hand
                && GuardianWeaponUsesBothHands(hand, catalog))
                gear.Remove(PlayerInventories.Weapon1);
        }
        gear[slot] = ground.Item;
        return new(id, ground, gear, guardian);
    }

    public static byte AnimatedItemSlot(Player player, SummonCatalog.Definition definition, SupportedGem gem, Item item)
    {
        var catalog = ItemsFor(player);
        if (!item.Identified || catalog.ByHash(item.TypeHash) is not { } type
            || ItemModStats.LevelRequirement(item, type.DropLevel, catalog.Mods)
                > GolemStat(gem.Stats, Stat.AnimateItemMaximumLevelRequirement)) return 0;
        if (WeaponIn(player, (item, type)) is { } weapon)
        {
            if (definition.Family == "AnimatedGuardian") return weapon.Melee ? (byte)2 : (byte)0;
            if (definition.Family is not ("AnimatedWeapon" or "VaalAnimatedWeapon") || item.Sockets.Count >= 6) return 0;
            bool allowed = definition.Id == "AnimateWeaponAltY" ? !weapon.Melee : weapon.Melee
                || definition.Id == "AnimateWeapon" && RangedAnimatedWeaponLimit(PlayerStatValues(player)) > 0;
            return allowed ? (byte)2 : (byte)0;
        }
        if (definition.Family != "AnimatedGuardian") return 0;
        return type.Class switch { "Body Armour" => 1, "Shield" => 3, "Helmet" => 4, "Gloves" => 8, "Boots" => 9, _ => (byte)0 };
    }

    static int RangedAnimatedWeaponLimit(IReadOnlyDictionary<uint, int> playerStats) =>
        Math.Clamp(GolemStat(playerStats, Stat.AnimateWeaponCanAnimateUpToXAdditionalRangedWeapons), 0, 200);

    static bool SpiritGuardsAnimatedWeapon(GolemState.Golem fighter) =>
        fighter.Definition.Id == "AnimateWeapon" && fighter.Weapon is { Melee: false };

    static bool GuardianWeaponUsesBothHands(Item item, ItemCatalog catalog) =>
        WeaponTypeDamage.TwoHanded(catalog.ByHash(item.TypeHash)?.Class) || UsesBothHandSlots(item, catalog.Mods);

    static IReadOnlyList<VisibleItem> SummonLooks(Player player, IEnumerable<KeyValuePair<byte, Item>> gear)
    {
        var items = ItemsFor(player);
        var looks = new List<VisibleItem>();
        foreach (var (row, item) in gear)
        {
            if (!SummonVisibleSlots.TryGetValue(row, out byte slot) || items.ByHash(item.TypeHash) is not { } baseType) continue;
            ushort visual = items.IsVisual(item.VisualIdentity) ? item.VisualIdentity : baseType.VisualIdentity;
            ushort skinVisual = 0;
            if (item.SkinTransferSource is { } donor)
            {
                if (items.IsVisual(donor.VisualIdentity)) skinVisual = donor.VisualIdentity;
                else if (items.ByHash(donor.TypeHash) is { } donorType) skinVisual = donorType.VisualIdentity;
            }
            looks.Add(new VisibleItem(slot, visual, baseType.Stance,
                baseType.ClassRow is >= 0 and < 255 ? (byte)(baseType.ClassRow + 1) : (byte)1)
            {
                SkinVisual = skinVisual,
            });
        }
        return looks;
    }
    static readonly IReadOnlyDictionary<byte, byte> SummonVisibleSlots = new Dictionary<byte, byte>
        { [1] = 2, [2] = 0, [3] = 1, [4] = 4, [5] = 11, [6] = 8, [7] = 9, [8] = 5, [9] = 6, [10] = 10 };

    static void AnimatedGuardianSmiteLocked(Player player, GolemState.Golem guardian, GolemState.Action action, double now)
    {
        var ability = action.Ability;
        var origin = guardian.Monster.Walk.Position(now);
        int range = GolemStat(ability.Stats, Stat.SmiteLightningTargetRange);
        int count = GolemStat(ability.Stats, Stat.BaseSmiteNumberOfTargets);
        var enemies = player.Area.Monsters.Where(p => p.Value is { Hostile: true, Dead: false, Life: > 0,
                Invulnerable: false, Asleep: false } && !MonsterAsleep(player, p.Key) && MinionAbilityCanReach(player, p.Value, ability))
            .Select(p => (Id: p.Key, Monster: p.Value, At: p.Value.Walk.Position(now))).ToArray();
        var centres = enemies.Where(e => Dist(origin, e.At) <= range + LivingCollision.Size(e.Monster))
            .OrderByDescending(e => e.Id == action.Target).ThenBy(e => Dist(e.At, action.Aim)).ThenBy(e => e.Id)
            .Take(count).Select(e => e.At).ToArray();
        // The client's minion action does not create the lightning impact on its own.
        foreach (var centre in centres.Length > 0 ? centres : [action.Aim])
            PresentAreaImpact(player, SmiteArt(0).Strike, origin, centre, ability.Radius);
        foreach (var enemy in enemies)
            if (centres.Any(centre => Dist(centre, enemy.At) <= ability.Radius + LivingCollision.Size(enemy.Monster)))
                GolemHitLocked(player, guardian, ability, enemy.Id, enemy.Monster, now);
    }

    static SummonCatalog.Definition? AnimatedCastDefinition(Player player, int effect) =>
        SummonData.Find(SkillsFor(player).EffectId(effect)) is
            { Family: "AnimatedWeapon" or "VaalAnimatedWeapon" or "AnimatedGuardian" } definition ? definition : null;

    static bool GroundItemVisibleTo(Player player, uint target)
    {
        var origin = player.Instance.Ground.Origin(target);
        return (origin.Shared || ReferenceEquals(origin.By, player))
            && !player.Instance.Ground.AllocatedToOther(target, player);
    }

    static bool AnimatedGroundTargetHidden(Player player, uint target) =>
        player.Instance.Ground.Get(target) is not null && !GroundItemVisibleTo(player, target);

    static (int X, int Y)? AnimatedObjectAim(Player player, SummonCatalog.Definition definition, uint target)
    {
        if (player.Instance.Ground.Get(target) is { } item)
            return GroundItemVisibleTo(player, target) ? (item.GridX, item.GridY) : null;
        return definition.Id is "AnimateWeapon" or "AnimateWeaponAltY" or "VaalAnimateWeapon"
            ? LingeringBladeForAnimate(player, default, 0, definition.Id == "AnimateWeaponAltY", target)?.BladeAt : null;
    }

    static async Task<bool> AnimateObject(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
        if (skill.Name is null || AnimatedCastDefinition(player, skill.Effect) is not { } definition) return false;
        if (AnimatedObjectAim(player, definition, use.TargetId) is not { } aim)
            return player.Instance.Ground.Get(use.TargetId) is not null;
        var here = player.Walk.Position(AreaTime(player));
        bool Available() => definition.Family == "VaalAnimatedWeapon"
            ? AnimatedObjectAim(player, definition, use.TargetId) is { } currentAim
                && VaalWeaponSources(player, SupportedSkill(player, use.SkillId), currentAim, 15).Any()
            : AnimatedItems(player, definition, SupportedSkill(player, use.SkillId), aim, use.TargetId, null) is not null;
        if (!TryBeginSkillCooldownUse(player, use.SkillId, skill.Effect, CooldownForSkill(player, use.SkillId), false,
            () => { Interlocked.Increment(ref player.ActionCount); player.Walk.Order(here.X, here.Y, AreaTime(player)); },
            out var accepted, requestedAt: requestedAt, admit: Available)) return true;
        bool acknowledged = false;
        await SendWorldRecords(player, player.Id, () =>
            [InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, aim.X, aim.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                InstanceProtocol.ActionEnded(player.Id)], "animate ground equipment",
            still: () => acknowledged = SkillAcknowledgementAllowed(player, skill.Effect, use.SkillId, () => accepted?.CommitNativeUse(player, use.SkillId) ?? true));
        if (acknowledged)
        {
            await SendNativeCooldownRefresh(player);
            _ = CastGemSkill(player, use.SkillId, here, aim, use.TargetId,
                sequence: use.Sequence, actionToken: accepted?.ActionToken, cooldownUse: accepted);
        }
        return true;
    }
}

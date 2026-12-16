using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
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
                Invulnerable: false, Asleep: false } && !MonsterAsleep(player, p.Key))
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

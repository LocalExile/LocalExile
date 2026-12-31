using GameServer.Core.Protocol.Instance;
using GameServer.Core.Projectiles;

public static partial class Game
{
    const string EnergyBladeEffect = "EnergyBlade";
    const string EnergyBladeModuleDataKey = "Game.EnergyBlade";
    const string OneHandEnergyBlade = "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/StormBladeOneHand";
    const string TwoHandEnergyBlade = "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/StormBladeTwoHand";
    const string EnergyBladeImplicit = "StormBladeImplicitLocalLightningDamage_1";
    static ushort EnergyBladeBuffRow = 1942;

    sealed record EnergyBladeState(ushort Skill, GemSourceLifetimes.SourceLifetime Source,
        EnergyBladeHand Main, EnergyBladeHand? Off, ushort Implicit, int ShieldMore, int AttackSpeed,
        int MinimumPercent, int MaximumPercent, int MinimumFlat, int MaximumFlat, int TwoHandMore)
    {
        public uint PublishedShield;
        public Item? PublishedHelmet;
        public volatile BladeEquipment? Equipment;
    }

    // The helmet's Storm Blade enchantments are read through the mod catalog: a mod's overlay can change it.
    sealed record BladeEquipment(IReadOnlyList<(byte Row, InventoryItem Item)> Original, uint Shield, Item? Helmet,
        ModCatalog Mods, long ModsRevision, IReadOnlyList<(byte Row, InventoryItem Item)> Projected);

    sealed record BladeProjection(Item Original, uint Shield, Item? Helmet, ModCatalog Mods, long ModsRevision, InventoryItem Item)
    {
        public readonly IReadOnlyList<InventoryItem> Row = [Item];
    }

    sealed class EnergyBladeHand(InventoryItem original, ItemCatalog.BaseType type)
    {
        public ItemCatalog.BaseType Type => type;
        public bool Matches(InventoryItem item) => original.Id == item.Id && original.Item.TypeHash == item.Item.TypeHash;
        public volatile BladeProjection? Projection;
    }

    static EnergyBladeState? CurrentEnergyBlade(Player player) =>
        SelfBuffs.TryGetValue(player, out var set) ? set.EnergyBlade : null;

    static bool EnergyBladeSword(ItemCatalog.BaseType? type) =>
        type?.Class is "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword";

    static bool CanUseEnergyBlade(Player player)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        if (items.Items(PlayerInventories.Weapon1) is not [var main, ..] || IsInactive(player, main.Id)
            || !EnergyBladeSword(catalog.ByHash(main.Item.TypeHash))) return false;
        return items.Items(PlayerInventories.Offhand1) is not [var off, ..]
            || catalog.ByHash(off.Item.TypeHash) is { } type
                && (type.Class == "Shield" || EnergyBladeSword(type) && !IsInactive(player, off.Id));
    }

    static bool ScheduleEnergyBlade(Player player, ushort skill, int effect, int castMs, int recovery,
        double? startedAt, Func<bool> current)
    {
        double spellAreaRelease = Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
        using var mutation = ProjectileMutation(player);
        if (!current() || !CanUseEnergyBlade(player)
            || CaptureGemSourceLifetimeLocked(player, skill, effect) is not { } source) return false;
        double release = (startedAt ?? AreaTime(player)) + castMs / 1000d * spellAreaRelease;
        ProjectilesFor(player).ScheduleContact(ProjectileRuntime.Time(release),
            () => current() && player.ActionInterruptionGeneration == recovery
                && GemSourceLifetimeCurrentLocked(player, skill, effect, source),
            () => ReleaseEnergyBlade(player, skill, source));
        return true;
    }

    static string FormatEnergyBladeIntent(ushort skill, GemSkillIds.Gem key) =>
        $"{(byte)key.Source}:{key.Host}:{key.Socket}:{key.Effect}:{skill}";

    static bool TryParseEnergyBladeIntent(string raw, out ushort skill, out GemSkillIds.Gem key)
    {
        skill = 0;
        key = default;
        var parts = raw.Split(':');
        if (parts.Length != 5
            || !byte.TryParse(parts[0], out byte kind)
            || !Enum.IsDefined((GemSkillIds.SourceKind)kind)
            || !uint.TryParse(parts[1], out uint host)
            || !int.TryParse(parts[2], out int socket)
            || !int.TryParse(parts[3], out int effect)
            || !ushort.TryParse(parts[4], out skill))
            return false;
        key = new(host, socket, effect, (GemSkillIds.SourceKind)kind);
        return true;
    }

    sealed class EnergyBladeIntentSlot
    {
        public readonly Lock Gate = new();
        public readonly Lock WriteGate = new();
        public string? Desired;
        public bool HasDesired;
        public bool Draining;
        public bool Removed;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, EnergyBladeIntentSlot>
        EnergyBladeIntentSlots = new(StringComparer.Ordinal);
    static int energyBladeIntentsRetired;

    internal static void ResetEnergyBladeIntentsOnLoad() =>
        Volatile.Write(ref energyBladeIntentsRetired, 0);

    internal static void FlushEnergyBladeIntentsOnUnload()
    {
        Volatile.Write(ref energyBladeIntentsRetired, 1);
        foreach (var (character, slot) in EnergyBladeIntentSlots.ToArray())
        {
            lock (slot.WriteGate)
            {
                string? next = null;
                bool hasDesired;
                lock (slot.Gate)
                {
                    hasDesired = slot.HasDesired;
                    if (hasDesired)
                    {
                        next = slot.Desired;
                        slot.HasDesired = false;
                    }
                }
                if (hasDesired)
                    WriteEnergyBladeIntent(character, next);
                lock (slot.Gate)
                {
                    slot.Draining = false;
                    slot.Removed = true;
                    EnergyBladeIntentSlots.TryRemove(
                        new KeyValuePair<string, EnergyBladeIntentSlot>(character, slot));
                }
            }
        }
    }

    static string? ReadEnergyBladeIntent(string character)
    {
        if (string.IsNullOrEmpty(character)) return null;
        if (EnergyBladeIntentSlots.TryGetValue(character, out var slot))
            lock (slot.Gate)
                if (!slot.Removed && (slot.Draining || slot.HasDesired))
                    return slot.Desired;
        return CharacterSaves.ModuleData(character, EnergyBladeModuleDataKey);
    }

    static void QueueEnergyBladeIntent(Player player, (ushort Skill, GemSkillIds.Gem Key)? intent)
    {
        if (Volatile.Read(ref energyBladeIntentsRetired) != 0) return;
        string character = CharacterName(player);
        if (string.IsNullOrEmpty(character)) return;
        string? encoded = intent is { } active ? FormatEnergyBladeIntent(active.Skill, active.Key) : null;
        while (true)
        {
            var slot = EnergyBladeIntentSlots.GetOrAdd(character, static _ => new EnergyBladeIntentSlot());
            bool start;
            lock (slot.Gate)
            {
                if (Volatile.Read(ref energyBladeIntentsRetired) != 0)
                {
                    slot.Removed = true;
                    EnergyBladeIntentSlots.TryRemove(
                        new KeyValuePair<string, EnergyBladeIntentSlot>(character, slot));
                    return;
                }
                if (slot.Removed) continue;
                slot.Desired = encoded;
                slot.HasDesired = true;
                start = !slot.Draining;
                if (start) slot.Draining = true;
            }
            if (start && Volatile.Read(ref energyBladeIntentsRetired) == 0)
                StartEnergyBladeIntentDrain(character, slot);
            return;
        }
    }

    static void StartEnergyBladeIntentDrain(string character, EnergyBladeIntentSlot slot)
    {
        if (!ExecutionContext.IsFlowSuppressed())
        {
            using var flow = ExecutionContext.SuppressFlow();
            _ = Task.Run(() => DrainEnergyBladeIntent(character, slot));
            return;
        }
        _ = Task.Run(() => DrainEnergyBladeIntent(character, slot));
    }

    static void DrainEnergyBladeIntent(string character, EnergyBladeIntentSlot slot)
    {
        lock (slot.WriteGate)
        {
            while (true)
            {
                string? next;
                lock (slot.Gate)
                {
                    if (Volatile.Read(ref energyBladeIntentsRetired) != 0)
                        return;
                    if (!slot.HasDesired)
                    {
                        slot.Draining = false;
                        slot.Removed = true;
                        EnergyBladeIntentSlots.TryRemove(
                            new KeyValuePair<string, EnergyBladeIntentSlot>(character, slot));
                        return;
                    }
                    next = slot.Desired;
                    slot.HasDesired = false;
                }
                WriteEnergyBladeIntent(character, next);
            }
        }
    }

    static void WriteEnergyBladeIntent(string character, string? next)
    {
        try
        {
            if (next is null)
                CharacterSaves.RemoveModuleData(character, EnergyBladeModuleDataKey);
            else
                CharacterSaves.ChangeModuleData(character, EnergyBladeModuleDataKey,
                    existing => existing == next ? null : next);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[skills] Energy Blade save failed for {character}: {ex.Message}");
        }
    }

    static void ReleaseEnergyBlade(Player player, ushort skill, GemSourceLifetimes.SourceLifetime source)
    {
        if (!CanUseEnergyBlade(player)) return;
        if (ClearEnergyBlade(player))
        {
            EnergyBladeChanged(player);
            _ = PublishEnergyBlade(player);
            return;
        }
        if (ActivateEnergyBlade(player, skill, source, persistIntent: true))
            _ = PublishEnergyBlade(player);
    }

    static bool ActivateEnergyBlade(
        Player player, ushort skill, GemSourceLifetimes.SourceLifetime source, bool persistIntent)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var gem = SupportedSkill(player, skill);
        if (catalog.Mods.ById(EnergyBladeImplicit) is not { } implicitMod) return false;
        EnergyBladeHand? Hand(byte row)
        {
            if (items.Items(row) is not [var original, ..]) return null;
            var type = catalog.ByHash(original.Item.TypeHash);
            return EnergyBladeSword(type)
                && catalog.ById(type!.Class == "Two Hand Sword" ? TwoHandEnergyBlade : OneHandEnergyBlade) is { } blade
                ? new(original, blade) : null;
        }
        if (Hand(PlayerInventories.Weapon1) is not { } main) return false;
        int Read(uint stat) => gem.Stats.GetValueOrDefault(stat);
        var state = new EnergyBladeState(skill, source, main, Hand(PlayerInventories.Offhand1), implicitMod.Hash,
            Read(Stat.StormBladeEnergyShieldPlusPctFinal), Read(Stat.StormBladeGlobalAttackSpeedPlusPct),
            Read(Stat.StormBladeMinimumLightningDamageFromEsPct), Read(Stat.StormBladeMaximumLightningDamageFromEsPct),
            Read(Stat.StormBladeMinimumLightningDamage), Read(Stat.StormBladeMaximumLightningDamage),
            Read(Stat.StormBladeDamagePlusPctFinalWithTwoHandWeapon));
        var set = SelfBuffs.GetOrCreateValue(player);
        set.EnergyBlade = state;
        if (persistIntent) QueueEnergyBladeIntent(player, (skill, source.Key));
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Area.Buffs.Set(player.Id, new(EnergyBladeBuffRow, player.Id, skill));
        EnergyBladeChanged(player);
        state.PublishedShield = player.Pools.EnergyShield;
        state.PublishedHelmet = EnergyBladeHelmet(player);
        EveryFrameAsPlayer(player, () => ReferenceEquals(set.EnergyBlade, state), async _ =>
        {
            using (ProjectileMutation(player, advance: false))
            {
                if (!ReferenceEquals(set.EnergyBlade, state)) return;
                if (ReconcileEnergyBlade(player)) EnergyBladeChanged(player);
                state.PublishedShield = player.Pools.EnergyShield;
                state.PublishedHelmet = EnergyBladeHelmet(player);
            }
            await PublishEnergyBlade(player);
        }, needsWork: () => state.PublishedShield != player.Pools.EnergyShield
            || !ReferenceEquals(state.PublishedHelmet, EnergyBladeHelmet(player)) || !EnergyBladeCurrent(player, state));
        return true;
    }

    internal static async Task RestoreEnergyBlade(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || CurrentEnergyBlade(player) is not null) return;
        string? raw = ReadEnergyBladeIntent(CharacterName(player));
        if (string.IsNullOrEmpty(raw)) return;
        if (!TryParseEnergyBladeIntent(raw, out _, out var expectedKey) || !CanUseEnergyBlade(player))
        {
            QueueEnergyBladeIntent(player, null);
            return;
        }
        GemSourceLifetimes.SourceLifetime? matchedSource = null;
        ushort matchedSkill = 0;
        bool activated = false;
        using (ProjectileMutation(player, advance: false))
        {
            foreach (var gem in GemSkillEffects(player))
            {
                if (SkillsFor(player).EffectId(gem.Effect) != EnergyBladeEffect
                    || GemSkillInstanceDisabled(player, gem.Effect, gem.Id) is not null) continue;
                if (CaptureGemSourceLifetimeLocked(player, gem.Id, gem.Effect) is { } candidate
                    && candidate.Key == expectedKey)
                {
                    matchedSource = candidate;
                    matchedSkill = gem.Id;
                    break;
                }
            }
            activated = matchedSource is not null
                && ActivateEnergyBlade(player, matchedSkill, matchedSource, persistIntent: false);
        }
        if (!activated)
        {
            QueueEnergyBladeIntent(player, null);
            return;
        }
        await PublishEnergyBlade(player);
    }

    static bool EnergyBladeCurrent(Player player, EnergyBladeState state)
    {
        var items = ItemsOf(player);
        return player.PlayerLife > 0 && player.GemSourceLifetimes.IsCurrent(state.Source)
            && items.Items(PlayerInventories.Weapon1) is [var main, ..] && state.Main.Matches(main) && !IsInactive(player, main.Id)
            && (state.Off is { } off
                ? items.Items(PlayerInventories.Offhand1) is [var actual, ..] && off.Matches(actual) && !IsInactive(player, actual.Id)
                : items.Items(PlayerInventories.Offhand1) is not [var other, ..]
                    || ItemsFor(player).ByHash(other.Item.TypeHash)?.Class == "Shield");
    }

    static bool ReconcileEnergyBlade(Player player) => CurrentEnergyBlade(player) is { } state
        && !EnergyBladeCurrent(player, state) && ClearEnergyBlade(player);

    static bool ClearEnergyBlade(Player player, bool clearIntent = true)
    {
        if (!SelfBuffs.TryGetValue(player, out var set) || set.EnergyBlade is null) return false;
        set.EnergyBlade = null;
        player.Area.Buffs.Clear(player.Id, EnergyBladeBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (clearIntent) QueueEnergyBladeIntent(player, null);
        return true;
    }

    static void EnergyBladeChanged(Player player)
    {
        player.PlayerSkillsCache = null;
        ActiveSkillSets.Remove(player);
        RecomputePoolsAndSpeed(player);
        player.Frames.Area?.Life.Resend(player);
    }

    static async Task PublishEnergyBlade(Player player)
    {
        await SendEnergyBladeInventories(player);
        await SendModelIfHandsChanged(player);
        await SendCharacterStats(player, PlayerStatChange.Build);
    }

    internal static Task SendEnergyBladeInventories(Player player)
    {
        var items = ItemsOf(player);
        return Send(player, [], "0x00bf Energy Blade equipment", atGate: () =>
        {
            if (player.Closed || player.LeavingArea) return null;
            var bytes = new List<byte>();
            foreach (byte row in new[] { PlayerInventories.Weapon1, PlayerInventories.Offhand1 })
            {
                if (items.Items(row) is not [var original, ..]) continue;
                bytes.AddRange(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row),
                    [original.Id], [EnergyBladeItem(player, row, original)]));
            }
            // The weapons go out with their gems' experience: a queued 0x00c3 would count it twice.
            if (bytes.Count > 0) items.GemRowsResent();
            return bytes.ToArray();
        });
    }

    static EnergyBladeHand? TransformedHand(EnergyBladeState state, byte row) => row switch
    {
        PlayerInventories.Weapon1 => state.Main,
        PlayerInventories.Offhand1 => state.Off,
        _ => null,
    };

    static InventoryItem EnergyBladeItem(Player player, byte row, InventoryItem original) =>
        ProjectEnergyBlade(player, row, original)?.Item ?? original;

    // Read the equipped enchant directly: projecting these hands is itself part of building player stats.
    static Item? EnergyBladeHelmet(Player player) =>
        ItemsOf(player).Items(PlayerInventories.Helmet) is [var helmet, ..] && !IsInactive(player, helmet.Id)
            ? helmet.Item : null;

    static BladeProjection? ProjectEnergyBlade(Player player, byte row, InventoryItem original)
    {
        if (row is not (PlayerInventories.Weapon1 or PlayerInventories.Offhand1)
            || CurrentEnergyBlade(player) is not { } state || TransformedHand(state, row) is not { } hand
            || !hand.Matches(original)) return null;
        uint shield = player.Pools.EnergyShield;
        var helmet = EnergyBladeHelmet(player);
        var catalog = ItemsFor(player).Mods;
        long modsRevision = catalog.Revision;
        if (hand.Projection is { } cached && cached.Shield == shield && ReferenceEquals(cached.Helmet, helmet)
            && ReferenceEquals(cached.Original, original.Item) && ReferenceEquals(cached.Mods, catalog)
            && cached.ModsRevision == modsRevision) return cached;
        long more = hand.Type.Class == "Two Hand Sword" ? 100L + state.TwoHandMore : 100L;
        int Damage(int percent, int flat) =>
            (int)Math.Clamp(((long)shield * percent / 100 + flat) * more / 100, 0, int.MaxValue);
        List<ItemMod> mods = [new(ModSection.Implicit, state.Implicit,
            [Damage(state.MinimumPercent, state.MinimumFlat), Damage(state.MaximumPercent, state.MaximumFlat)])];
        if (helmet is not null)
        {
            void Enchant(uint key, string id)
            {
                int value = ItemModStats.ModifierStatValue(helmet, catalog, key);
                if (value != 0 && catalog.ById(id) is { } mod) mods.Add(new(ModSection.Enchant, mod.Hash, [value]));
            }
            Enchant(Stat.StormBladeHasLocalAttackSpeedPlusPct, "StormBladeEnchantmentLocalIncreasedAttackSpeed");
            Enchant(Stat.StormBladeHasLocalLightningPenetrationPct, "StormBladeEnchantmentLocalLightningPenetration");
        }
        var blade = new Item(hand.Type.Hash, hand.Type.Components, hand.Type.VisualIdentity)
        {
            OriginalItem = original.Item,
            ItemLevel = original.Item.ItemLevel,
            Sockets = original.Item.Sockets,
            Links = original.Item.Links,
            Mods = mods,
        };
        return hand.Projection = new(original.Item, shield, helmet, catalog, modsRevision, original with { Item = blade });
    }

    static IReadOnlyList<(byte Row, InventoryItem Item)> EnergyBladeEquipment(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment)
    {
        if (CurrentEnergyBlade(player) is not { } state) return equipment;
        uint shield = player.Pools.EnergyShield;
        var helmet = EnergyBladeHelmet(player);
        var catalog = ItemsFor(player).Mods;
        long modsRevision = catalog.Revision;
        if (state.Equipment is { } cache && cache.Shield == shield && ReferenceEquals(cache.Helmet, helmet)
            && ReferenceEquals(cache.Original, equipment) && ReferenceEquals(cache.Mods, catalog)
            && cache.ModsRevision == modsRevision)
            return cache.Projected;
        // These are effective items for item stats and item-granted skills. The original inventory remains the gem host.
        var projected = new (byte Row, InventoryItem Item)[equipment.Count];
        for (int i = 0; i < equipment.Count; i++)
        {
            var (row, item) = equipment[i];
            projected[i] = (row, EnergyBladeItem(player, row, item));
        }
        state.Equipment = new(equipment, shield, helmet, catalog, modsRevision, projected);
        return projected;
    }

    static IReadOnlyList<InventoryItem> EnergyBladeRow(Player player, byte row, IReadOnlyList<InventoryItem> items)
    {
        if (items is not [var original, ..]) return items;
        return ProjectEnergyBlade(player, row, original)?.Row ?? items;
    }
}

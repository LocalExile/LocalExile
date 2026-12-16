using GameServer.Core.Protocol.Instance;

/// <summary>
/// The per-empty-socket modifiers of an equipped item (The Untouched Soul's four stats: Red -> flat Life,
/// Green -> flat Accuracy, Blue -> flat Mana, White -> All Elemental Resistances): each stat is multiplied by the
/// number of empty sockets of that colour on the active equipped items and joins its flat target bucket. Path of
/// Building counts the same way: CalcSetup.lua sums each slot's empty sockets per colour into the
/// <c>Empty*SocketsInAnySlot</c> multipliers and applies each modifier as a base contribution before increases.
/// </summary>
public static class EmptySocketPools
{
    /// <summary>Each counted socket colour, its per-empty-socket stat, and the flat stat it feeds.</summary>
    public static readonly (SocketColour Colour, uint Source, uint Target)[] PerEmptySocket =
    [
        (SocketColour.Red, Stat.MaximumLifePlusPerEmptyRedSocket, Stat.BaseMaximumLife),
        (SocketColour.Green, Stat.AccuracyRatingPlusPerEmptyGreenSocket, Stat.AccuracyRating),
        (SocketColour.Blue, Stat.MaximumManaPlusPerEmptyBlueSocket, Stat.BaseMaximumMana),
        (SocketColour.White, Stat.ElementalResistancePctPerEmptyWhiteSocket, Stat.BaseResistAllElementsPct),
    ];

    /// <summary>The empty sockets of <paramref name="colour"/> on these items: a socket with no gem in it.</summary>
    public static int Empty(IReadOnlyList<Item> items, SocketColour colour)
    {
        int count = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var sockets = items[i].Sockets;
            for (int s = 0; s < sockets.Count; s++)
            {
                var socket = sockets[s];
                if (socket.Colour == colour && socket.Gem is null) count++;
            }
        }
        return count;
    }

    /// <summary>Fold the per-empty-socket modifiers of <paramref name="active"/> into their flat target stats so pools,
    /// accuracy, resistances, and the character panel read them uniformly. Nothing changes when no active item carries
    /// one.</summary>
    public static void Apply(IReadOnlyList<Item> active, Dictionary<uint, int> sources)
    {
        for (int i = 0; i < PerEmptySocket.Length; i++)
        {
            var (colour, source, target) = PerEmptySocket[i];
            int per = sources.GetValueOrDefault(source);
            if (per == 0) continue;
            int count = Empty(active, colour);
            if (count == 0) continue;
            sources[target] = (int)Math.Clamp(sources.GetValueOrDefault(target) + (long)per * count,
                int.MinValue, int.MaxValue);
        }
    }

    readonly record struct ItemSocketRule(uint Source, SocketColour? Colour, bool EmptyGemSocket, uint Target);

    // Global (IsLocal = 0) per-socket-colour / empty-socket rules on individual items (The Pariah, Scaeva, Prismatic Eclipse).
    static readonly ItemSocketRule[] GlobalItemSocketRules =
    [
        // The Pariah / generic socket-colour scaling
        new(Stat.BaseMaximumLifePerRedSocketOnItem, SocketColour.Red, false, Stat.BaseMaximumLife),
        new(Stat.BaseMaximumEnergyShieldPerBlueSocketOnItem, SocketColour.Blue, false, Stat.BaseMaximumEnergyShield),
        new(Stat.BaseMaximumManaPerGreenSocketOnItem, SocketColour.Green, false, Stat.BaseMaximumMana),
        new(Stat.ItemFoundQuantityPlusPctPerWhiteSocketOnItem, SocketColour.White, false, Stat.BaseItemFoundQuantityPlusPct),
        new(Stat.ItemFoundRarityPlusPctPerWhiteSocketOnItem, SocketColour.White, false, Stat.BaseItemFoundRarityPlusPct),
        // Scaeva
        new(Stat.BaseSkillAreaOfEffectPlusPctPerRedSocketOnItem, SocketColour.Red, false, Stat.BaseSkillAreaOfEffectPlusPct),
        new(Stat.GlobalCriticalStrikeChancePlusPctPerBlueSocketOnItem, SocketColour.Blue, false, Stat.CriticalStrikeChancePlusPct),
        new(Stat.GlobalCriticalStrikeMulitplierPlusPerGreenSocketOnItem, SocketColour.Green, false, Stat.BaseCriticalStrikeMultiplierPlus),
        new(Stat.GlobalDefencesPlusPctPerWhiteSocketOnItem, SocketColour.White, false, Stat.GlobalDefencesPlusPct),
        new(Stat.GlobalDefencesPlusPctPerEmptyGemSocketOnItem, null, true, Stat.GlobalDefencesPlusPct),
        // Prismatic Eclipse / leech
        new(Stat.GlobalAttackSpeedPlusPctPerGreenSocketOnItem, SocketColour.Green, false, Stat.AttackSpeedPlusPct),
        new(Stat.GlobalWeaponPhysicalDamagePlusPctPerRedSocketOnItem, SocketColour.Red, false, Stat.PhysicalDamagePlusPct),
        new(Stat.GlobalManaLeechFromPhysicalAttackDamagePermyriadPerBlueSocketOnItem, SocketColour.Blue, false, Stat.ManaLeechFromPhysicalAttackDamagePermyriad),
        new(Stat.GlobalLifeLeechFromPhysicalAttackDamagePerRedSocketOnItemPermyriad, SocketColour.Red, false, Stat.LifeLeechFromPhysicalAttackDamagePermyriad),
        new(Stat.GlobalMeleeRangePlusPerWhiteSocketOnItem, SocketColour.White, false, Stat.MeleeRangePlus),
    ];

    // Local (IsLocal = 1) per-socket rules for Crown of the Tyrant's flat added damage.
    static readonly ItemSocketRule[] LocalItemSocketRules =
    [
        new(Stat.LocalGrantsAuraMinimumAddedFireDamagePerRedSocket, SocketColour.Red, false, Stat.GlobalMinimumAddedFireDamage),
        new(Stat.LocalGrantsAuraMaximumAddedFireDamagePerRedSocket, SocketColour.Red, false, Stat.GlobalMaximumAddedFireDamage),
        new(Stat.LocalGrantsAuraMinimumAddedColdDamagePerGreenSocket, SocketColour.Green, false, Stat.GlobalMinimumAddedColdDamage),
        new(Stat.LocalGrantsAuraMaximumAddedColdDamagePerGreenSocket, SocketColour.Green, false, Stat.GlobalMaximumAddedColdDamage),
        new(Stat.LocalGrantsAuraMinimumAddedLightningDamagePerBlueSocket, SocketColour.Blue, false, Stat.GlobalMinimumAddedLightningDamage),
        new(Stat.LocalGrantsAuraMaximumAddedLightningDamagePerBlueSocket, SocketColour.Blue, false, Stat.GlobalMaximumAddedLightningDamage),
        new(Stat.LocalGrantsAuraMinimumAddedChaosDamagePerWhiteSocket, SocketColour.White, false, Stat.GlobalMinimumAddedChaosDamage),
        new(Stat.LocalGrantsAuraMaximumAddedChaosDamagePerWhiteSocket, SocketColour.White, false, Stat.GlobalMaximumAddedChaosDamage),
    ];

    static int CountItemSockets(Item item, SocketColour? colour, bool emptyGemSocket)
    {
        int count = 0;
        var sockets = item.Sockets;
        for (int i = 0; i < sockets.Count; i++)
        {
            var socket = sockets[i];
            if (emptyGemSocket)
            {
                if (socket.Colour is not (SocketColour.Abyss or SocketColour.Delve) && socket.Gem is null) count++;
            }
            else if (socket.Colour == colour)
                count++;
        }
        return count;
    }

    /// <summary>Folds per-item socket-colour and empty-gem-socket modifiers (The Pariah, Scaeva, Prismatic Eclipse,
    /// Crown of the Tyrant) into <paramref name="sources"/> using each item's own socket counts.</summary>
    public static void ApplyItemSocketScaling(IReadOnlyList<Item> active, ModCatalog mods, Dictionary<uint, int> sources) =>
        ApplyItemSocketScaling(active, mods, sources, includeLocal: true);

    internal static void ApplyItemSocketScaling(IReadOnlyList<Item> active, ModCatalog mods, Dictionary<uint, int> sources,
        bool includeLocal)
    {
        bool anyGlobal = false;
        for (int i = 0; i < GlobalItemSocketRules.Length; i++)
            if (sources.ContainsKey(GlobalItemSocketRules[i].Source)) { anyGlobal = true; break; }

        for (int a = 0; a < active.Count; a++)
        {
            var item = active[a];
            if (item.Sockets.Count == 0) continue;
            if (anyGlobal)
            {
                var itemStats = Game.PlainItemSum(item, mods);
                for (int i = 0; i < GlobalItemSocketRules.Length; i++)
                {
                    var rule = GlobalItemSocketRules[i];
                    if (!itemStats.TryGetValue(rule.Source, out int value) || value == 0) continue;
                    int count = CountItemSockets(item, rule.Colour, rule.EmptyGemSocket);
                    if (count > 0)
                        sources[rule.Target] = (int)Math.Clamp(sources.GetValueOrDefault(rule.Target) + (long)value * count,
                            int.MinValue, int.MaxValue);
                }
            }
            if (!includeLocal) continue;
            for (int i = 0; i < LocalItemSocketRules.Length; i++)
            {
                var rule = LocalItemSocketRules[i];
                int value = ItemModStats.LocalValue(item, mods, rule.Source);
                if (value == 0) continue;
                int count = CountItemSockets(item, rule.Colour, rule.EmptyGemSocket);
                if (count > 0)
                    sources[rule.Target] = (int)Math.Clamp(sources.GetValueOrDefault(rule.Target) + (long)value * count,
                        int.MinValue, int.MaxValue);
            }
        }
    }

    // Foulborn Doomsower checks the gems actually in this item, including gems in white sockets.
    public static void ApplySocketedImmortalAmbition(IReadOnlyList<Item> active, ItemCatalog catalog, Dictionary<uint, int> sources)
    {
        if (sources.GetValueOrDefault(Stat.KeystoneSoulTether) != 0) return;
        foreach (var item in active)
        {
            if (item.Sockets.Count == 0
                || ItemModStats.LocalValue(item, catalog.Mods, Stat.LocalGainImmortalAmbitionIfAllSocketedGemsRed) <= 0)
                continue;
            bool hasRedGem = false;
            foreach (var socket in item.Sockets)
            {
                if (socket.Gem is not { } gem || socket.Colour is SocketColour.Abyss or SocketColour.Delve) continue;
                if (!RedGem(gem, catalog))
                {
                    hasRedGem = false;
                    break;
                }
                hasRedGem = true;
            }
            if (!hasRedGem) continue;
            sources[Stat.KeystoneSoulTether] = 1;
            return;
        }
    }

    static bool RedGem(Item gem, ItemCatalog catalog) =>
        catalog.ByHash(gem.TypeHash) is { } type && catalog.Gem(type)?.Colour == (int)SocketColour.Red;

    public static void ApplySocketedRedGemRecoup(IReadOnlyList<Item> active, ItemCatalog catalog, Dictionary<uint, int> sources)
    {
        const uint source = Stat.DamageTakenRecoupedAsLifePctPerSocketedRedGem;
        const uint target = Stat.DamageTakenGoesToLifeOver4SecondsPct;
        if (!sources.ContainsKey(source)) return;

        foreach (var item in active)
        {
            if (item.Sockets.Count == 0) continue;
            int recovery = Game.PlainItemSum(item, catalog.Mods).GetValueOrDefault(source);
            if (recovery <= 0) continue;
            int count = 0;
            foreach (var socket in item.Sockets)
                if (socket.Gem is { } gem && RedGem(gem, catalog))
                    count++;
            if (count > 0)
                sources[target] = ActorScale.Saturate(sources.GetValueOrDefault(target) + (long)recovery * count);
        }
    }
}

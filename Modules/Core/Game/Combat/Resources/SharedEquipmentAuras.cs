using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int UniqueHelmetAuraRadius = 60;

    static Item? ActiveUniqueHelmet(Player player) => ItemsOf(player).Items(PlayerInventories.Helmet)
        .FirstOrDefault(item => item.Item.Rarity == ItemRarity.Unique && !IsInactive(player, item.Id))?.Item;

    static IEnumerable<SharedAura> SharedEquipmentAndAscendancyAuras(Player player)
    {
        if (player.PlayerLife == 0 || InTown(player)) yield break;
        var (_, resistance, damage) = CommanderOfDarkness(StatSourceValues(player));
        if (resistance > 0 || damage > 0)
            yield return new(new(ushort.MaxValue, -1, AuraCatalog.CommanderProximity, "Commander of Darkness",
                0, 0, 0, 0, CommanderElementalResistancePct: resistance, CommanderDamagePct: damage), AuraCatalog.BaseRadius, 0);

        if (ActiveUniqueHelmet(player) is not { } helmet) yield break;
        var mods = ItemsFor(player).Mods;
        var damageFromSockets = new Dictionary<uint, int>();
        EmptySocketPools.ApplyItemSocketScaling([helmet], mods, damageFromSockets);
        if (damageFromSockets.Count > 0)
            yield return new(new(ushort.MaxValue - 1, -1, AuraCatalog.TyrantCrownAlly, "Crown of the Tyrant",
                0, 0, 0, 0, SkillStats: [.. damageFromSockets.Select(x => (x.Key, x.Value))]), UniqueHelmetAuraRadius, 0);

        var stats = PlainItemSum(helmet, mods);
        int PerHundred(uint stat, int attribute) => ActorScale.Saturate((long)stats.GetValueOrDefault(stat) * (attribute / 100));
        int block = PerHundred(Stat.DominanceAdditionalBlockPctOnNearbyAlliesPer100Strength, player.Pools.Strength);
        int critical = PerHundred(Stat.DominanceCriticalStrikeMultiplierPlusOnNearbyAlliesPer100Dexterity, player.Pools.Dexterity);
        int cast = PerHundred(Stat.DominanceCastSpeedPlusPctOnNearbyAlliesPer100Intelligence, player.Pools.Intelligence);
        if (block != 0 || critical != 0 || cast != 0)
            yield return new(new(ushort.MaxValue - 4, -1, AuraCatalog.TribunalAlly, "Mask of the Tribunal", 0, 0, 0, 0,
                SkillStats: [(Stat.AdditionalBlockPct, block), (Stat.BaseCriticalStrikeMultiplierPlus, critical),
                    (Stat.BaseCastSpeedPlusPct, cast)]), UniqueHelmetAuraRadius, 0);
    }

    static int SharedSkillAuraEffect(Player player) => ActorScale.Saturate((long)player.Pools.AuraEffectPct
        - StatSourceValues(player).GetValueOrDefault(Stat.AuraEffectOnSelfFromYourSkillsPlusPct));
}

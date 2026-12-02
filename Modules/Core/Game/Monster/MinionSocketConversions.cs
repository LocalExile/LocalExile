using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly (uint Source, uint Conversion, SocketColour Colour, bool GemColour)[] MinionSocketConversions =
    [
        (Stat.MinionBasePhysicalDamagePctToConvertToFirePerSocketedRedGem, Stat.MinionBasePhysicalDamagePctToConvertToFire, SocketColour.Red, true),
        (Stat.MinionBasePhysicalDamagePctToConvertToColdPerSocketedGreenGem, Stat.MinionBasePhysicalDamagePctToConvertToCold, SocketColour.Green, true),
        (Stat.MinionBasePhysicalDamagePctToConvertToLightningPerSocketedBlueGem, Stat.MinionBasePhysicalDamagePctToConvertToLightning, SocketColour.Blue, true),
        (Stat.MinionBasePhysicalDamagePctToConvertToChaosPerEmptyGemSocket, Stat.MinionBasePhysicalDamagePctToConvertToChaos, SocketColour.White, true),
        (Stat.MinionBasePhysicalDamagePctToConvertToFirePerRedSocketOnItem, Stat.MinionBasePhysicalDamagePctToConvertToFire, SocketColour.Red, false),
        (Stat.MinionBasePhysicalDamagePctToConvertToColdPerGreenSocketOnItem, Stat.MinionBasePhysicalDamagePctToConvertToCold, SocketColour.Green, false),
        (Stat.MinionBasePhysicalDamagePctToConvertToLightningPerBlueSocketOnItem, Stat.MinionBasePhysicalDamagePctToConvertToLightning, SocketColour.Blue, false),
        (Stat.MinionBasePhysicalDamagePctToConvertToChaosPerWhiteSocketOnItem, Stat.MinionBasePhysicalDamagePctToConvertToChaos, SocketColour.White, false),
    ];

    static readonly (uint Source, uint Target, SocketColour Colour)[] SocketedGemResistances =
    [
        (Stat.UniqueFireDamageResistancePctWhenRedGemSocketed, Stat.BaseFireDamageResistancePct, SocketColour.Red),
        (Stat.UniqueColdDamageResistancePctWhenGreenGemSocketed, Stat.BaseColdDamageResistancePct, SocketColour.Green),
        (Stat.UniqueLightningDamageResistancePctWhenBlueGemSocketed, Stat.BaseLightningDamageResistancePct, SocketColour.Blue),
    ];

    // The multiplier belongs to the item carrying the source modifier. Legacy items count socket colours. The
    // current rows count the gems' own colours and treat empty gem sockets as the separate chaos conversion.
    static void ApplyMinionSocketConversions(IReadOnlyList<Item> active, ItemCatalog catalog, Dictionary<uint, int> stats)
    {
        bool any = false;
        for (int i = 0; i < MinionSocketConversions.Length; i++)
            if (stats.ContainsKey(MinionSocketConversions[i].Source)) { any = true; break; }
        bool anyRes = false;
        for (int i = 0; i < SocketedGemResistances.Length; i++)
            if (stats.ContainsKey(SocketedGemResistances[i].Source)) { anyRes = true; break; }
        bool anyDoomsower = stats.ContainsKey(Stat.AttackSkillsPctPhysicalAsExtraFireDamagePerSocketedRedGem)
            || stats.ContainsKey(Stat.LocalGainVaalPactIfAllSocketedGemsRed);
        if (!any && !anyRes && !anyDoomsower) return;
        for (int a = 0; a < active.Count; a++)
        {
            var item = active[a];
            if (item.Sockets.Count == 0) continue;
            var itemStats = PlainItemSum(item, catalog.Mods);
            if (anyDoomsower)
            {
                int redGems = 0, totalGems = 0;
                for (int s = 0; s < item.Sockets.Count; s++)
                {
                    var socket = item.Sockets[s];
                    if (socket.Colour == SocketColour.Abyss || socket.Gem is not { } gem
                        || catalog.ByHash(gem.TypeHash) is not { } type || catalog.Gem(type) is not { } gemInfo) continue;
                    totalGems++;
                    if (gemInfo.Colour == (int)SocketColour.Red) redGems++;
                }
                if (itemStats.TryGetValue(Stat.AttackSkillsPctPhysicalAsExtraFireDamagePerSocketedRedGem, out int firePerRed)
                    && firePerRed != 0 && redGems > 0)
                    GolemAdd(stats, Stat.AttackPhysicalDamagePctToAddAsFire, ActorScale.Saturate((long)firePerRed * redGems));
                if (itemStats.GetValueOrDefault(Stat.LocalGainVaalPactIfAllSocketedGemsRed) != 0
                    && totalGems > 0 && redGems == totalGems)
                    stats[Stat.KeystoneVaalPact] = 1;
            }
            if (any)
                for (int i = 0; i < MinionSocketConversions.Length; i++)
                {
                    var (source, conversion, colour, gemColour) = MinionSocketConversions[i];
                    if (!itemStats.TryGetValue(source, out int value) || value == 0) continue;
                    int count = 0;
                    for (int s = 0; s < item.Sockets.Count; s++)
                    {
                        var socket = item.Sockets[s];
                        if (!gemColour ? socket.Colour == colour
                            : colour == SocketColour.White ? socket.Colour != SocketColour.Abyss && socket.Gem is null
                            : socket.Colour != SocketColour.Abyss && socket.Gem is { } gem
                                && catalog.ByHash(gem.TypeHash) is { } type && catalog.Gem(type)?.Colour == (int)colour)
                            count++;
                    }
                    if (count > 0)
                        GolemAdd(stats, conversion, ActorScale.Saturate((long)value * count));
                }
            if (anyRes)
                for (int i = 0; i < SocketedGemResistances.Length; i++)
                {
                    var (source, target, colour) = SocketedGemResistances[i];
                    if (!itemStats.TryGetValue(source, out int value) || value == 0) continue;
                    bool hasGem = false;
                    for (int s = 0; s < item.Sockets.Count; s++)
                    {
                        var socket = item.Sockets[s];
                        if (socket.Colour != SocketColour.Abyss && socket.Gem is { } gem
                            && catalog.ByHash(gem.TypeHash) is { } type && catalog.Gem(type)?.Colour == (int)colour)
                        {
                            hasGem = true;
                            break;
                        }
                    }
                    if (hasGem)
                        stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + value);
                }
        }
    }
}

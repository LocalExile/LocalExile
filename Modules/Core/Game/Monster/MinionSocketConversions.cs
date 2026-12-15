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

    sealed record SocketGemLocalIndex(ModCatalog Mods, long Revision, uint[] ModHashes, bool HasNonUnique);

    static SocketGemLocalIndex? _socketGemLocalIndex;

    static SocketGemLocalIndex SocketGemLocalIndexFor(ModCatalog mods)
    {
        long revision = mods.Revision;
        var cached = Volatile.Read(ref _socketGemLocalIndex);
        if (cached is not null && ReferenceEquals(cached.Mods, mods) && cached.Revision == revision)
            return cached;

        var hashes = new List<uint>();
        bool hasNonUnique = false;
        foreach (var mod in mods.All)
        {
            bool match = false;
            for (int i = 0; i < mod.Stats.Count; i++)
            {
                uint id = mod.Stats[i].Id;
                if (id is Stat.LocalGainVaalPactIfAllSocketedGemsRed
                    or Stat.UniqueFireDamageResistancePctWhenRedGemSocketed
                    or Stat.UniqueColdDamageResistancePctWhenGreenGemSocketed
                    or Stat.UniqueLightningDamageResistancePctWhenBlueGemSocketed)
                {
                    match = true;
                    break;
                }
            }
            if (!match) continue;
            hashes.Add(mod.Hash);
            if (mod.GenerationType != 3) hasNonUnique = true;
        }
        var built = new SocketGemLocalIndex(mods, revision, hashes.ToArray(), hasNonUnique);
        Volatile.Write(ref _socketGemLocalIndex, built);
        return built;
    }

    static bool ItemHasAnyModHash(Item item, uint[] hashes)
    {
        for (int i = 0; i < item.Mods.Count; i++)
        {
            uint h = item.Mods[i].Hash;
            for (int j = 0; j < hashes.Length; j++)
                if (h == hashes[j]) return true;
        }
        return false;
    }

    // The multiplier belongs to the item carrying the source modifier. Legacy items count socket colours. The
    // current rows count the gems' own colours and treat empty gem sockets as the separate chaos conversion.
    // Doomsower's Vaal Pact grant and the Prismatic-style gem resistances are IsLocal=1 in Stats.dat, so they are
    // gated in O(1) via ModCatalog's mod hashes and read via ItemModStats.LocalValue only on matching items.
    static void ApplyMinionSocketConversions(IReadOnlyList<Item> active, ItemCatalog catalog, Dictionary<uint, int> stats)
    {
        bool anyMinion = false;
        for (int i = 0; i < MinionSocketConversions.Length; i++)
            if (stats.ContainsKey(MinionSocketConversions[i].Source)) { anyMinion = true; break; }
        bool anyDoomsowerFire = stats.ContainsKey(Stat.AttackSkillsPctPhysicalAsExtraFireDamagePerSocketedRedGem);
        int perRed = stats.GetValueOrDefault(Stat.SkillEffectDurationPlusPctPerRedSkillGem);
        int perBlue = stats.GetValueOrDefault(Stat.NonDamagingAilmentEffectPlusPctPerBlueSkillGem);
        bool countSkills = perRed != 0 || perBlue != 0 || stats.GetValueOrDefault(Stat.CooldownSpeedPlusPctPerGreenSkillGem) != 0;
        var index = SocketGemLocalIndexFor(catalog.Mods);
        bool extraModsAny = GameEvents.ItemExtraMods.Any;
        if (!anyMinion && !anyDoomsowerFire && !countSkills && !extraModsAny && index.ModHashes.Length == 0) return;

        int totalRedSkillGems = 0, totalGreenSkillGems = 0, totalBlueSkillGems = 0;
        for (int a = 0; a < active.Count; a++)
        {
            var item = active[a];
            if (item.Sockets.Count == 0) continue;
            bool mayHaveLocals = extraModsAny
                || (index.ModHashes.Length > 0
                    && (index.HasNonUnique || item.Rarity == ItemRarity.Unique)
                    && ItemHasAnyModHash(item, index.ModHashes));
            if (!mayHaveLocals && !anyMinion && !anyDoomsowerFire && !countSkills) continue;

            int redGems = 0, greenGems = 0, blueGems = 0, totalGems = 0;
            for (int s = 0; s < item.Sockets.Count; s++)
            {
                var socket = item.Sockets[s];
                if (socket.Colour == SocketColour.Abyss || socket.Gem is not { } gem
                    || catalog.ByHash(gem.TypeHash) is not { } type || catalog.Gem(type) is not { } gemInfo) continue;
                totalGems++;
                if (gemInfo.Colour == (int)SocketColour.Red)
                {
                    redGems++;
                    if (!gemInfo.IsSupport) totalRedSkillGems++;
                }
                else if (gemInfo.Colour == (int)SocketColour.Green)
                {
                    greenGems++;
                    if (!gemInfo.IsSupport) totalGreenSkillGems++;
                }
                else if (gemInfo.Colour == (int)SocketColour.Blue)
                {
                    blueGems++;
                    if (!gemInfo.IsSupport) totalBlueSkillGems++;
                }
            }

            if (totalGems > 0 && mayHaveLocals)
            {
                if (redGems == totalGems
                    && ItemModStats.LocalValue(item, catalog.Mods, Stat.LocalGainVaalPactIfAllSocketedGemsRed) != 0)
                    stats[Stat.KeystoneVaalPact] = 1;
                if (redGems > 0
                    && ItemModStats.LocalValue(item, catalog.Mods, Stat.UniqueFireDamageResistancePctWhenRedGemSocketed) is int fireRes and not 0)
                    stats[Stat.BaseFireDamageResistancePct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseFireDamageResistancePct) + fireRes);
                if (greenGems > 0
                    && ItemModStats.LocalValue(item, catalog.Mods, Stat.UniqueColdDamageResistancePctWhenGreenGemSocketed) is int coldRes and not 0)
                    stats[Stat.BaseColdDamageResistancePct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseColdDamageResistancePct) + coldRes);
                if (blueGems > 0
                    && ItemModStats.LocalValue(item, catalog.Mods, Stat.UniqueLightningDamageResistancePctWhenBlueGemSocketed) is int lightRes and not 0)
                    stats[Stat.BaseLightningDamageResistancePct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseLightningDamageResistancePct) + lightRes);
            }

            if (!anyMinion && !anyDoomsowerFire) continue;
            var itemStats = PlainItemSum(item, catalog.Mods);
            if (anyDoomsowerFire && redGems > 0
                && itemStats.TryGetValue(Stat.AttackSkillsPctPhysicalAsExtraFireDamagePerSocketedRedGem, out int firePerRed)
                && firePerRed != 0)
                GolemAdd(stats, Stat.AttackPhysicalDamagePctToAddAsFire, ActorScale.Saturate((long)firePerRed * redGems));

            if (!anyMinion) continue;
            for (int i = 0; i < MinionSocketConversions.Length; i++)
            {
                var (source, conversion, colour, gemColour) = MinionSocketConversions[i];
                if (!itemStats.TryGetValue(source, out int value) || value == 0) continue;
                int count = !gemColour ? CountRawSocketColour(item, colour)
                    : colour == SocketColour.White ? CountEmptyNonAbyssSockets(item)
                    : colour == SocketColour.Red ? redGems
                    : colour == SocketColour.Green ? greenGems
                    : colour == SocketColour.Blue ? blueGems : 0;
                if (count > 0)
                    GolemAdd(stats, conversion, ActorScale.Saturate((long)value * count));
            }
        }
        ApplyGreenSkillGemCooldownSpeed(stats, totalGreenSkillGems);
        if (perRed != 0 && totalRedSkillGems > 0)
            stats[Stat.SkillEffectDurationPlusPct] = ActorScale.Saturate(
                stats.GetValueOrDefault(Stat.SkillEffectDurationPlusPct) + (long)perRed * totalRedSkillGems);
        if (perBlue != 0 && totalBlueSkillGems > 0)
            stats[Stat.NonDamagingAilmentEffectPlusPct] = ActorScale.Saturate(
                stats.GetValueOrDefault(Stat.NonDamagingAilmentEffectPlusPct) + (long)perBlue * totalBlueSkillGems);
    }

    static int CountRawSocketColour(Item item, SocketColour colour)
    {
        int count = 0;
        for (int s = 0; s < item.Sockets.Count; s++)
            if (item.Sockets[s].Colour == colour) count++;
        return count;
    }

    static int CountEmptyNonAbyssSockets(Item item)
    {
        int count = 0;
        for (int s = 0; s < item.Sockets.Count; s++)
            if (item.Sockets[s].Colour != SocketColour.Abyss && item.Sockets[s].Gem is null) count++;
        return count;
    }
}

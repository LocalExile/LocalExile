using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>The map this connection's instance plays with (InstanceState.Map), or null outside a map.</summary>
    public static MapDevice.Run? MapRunOf(Player player) => player.Instance?.Map is { } run && run.Area.Hash16 == player.Layout.Hash ? run : null;

    /// <summary>The map mods this connection's instance plays with: its area stats as the client got them in 0x1d
    /// (MapAreaStats: the explicit mods scaled by the atlas's map mod effect, the atlas's own stats, the fragments), so
    /// what the server applies is what the map shows; the map item's own sum when the instance has no stats.</summary>
    public static MapMods? MapModsOf(Player player)
    {
        if (MapRunOf(player) is not { } run) return null;
        if (player.Instance?.KeptAreaStats is not { Count: > 0 } stats) return run.Mods;
        return MapModsByStats.GetOrAdd(stats, static (s, run) =>
        {
            var byId = new Dictionary<uint, int>();
            foreach (var (key, value) in s)
                if (key >= 1 && key <= Stats.Names.Count) byId[key] = byId.GetValueOrDefault(key) + value;
            return new MapMods(byId, run.Mods.Quality) { ContentFlags = run.Mods.ContentFlags };
        }, run);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyDictionary<uint, int>, MapMods> MapModsByStats = new();

    const ushort MarkedForDeathBuffRow = 2431;
    static readonly IReadOnlyDictionary<uint, int> MarkedForDeathStats =
        new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = 50 };

    static int MapDeathMarkDuration(Player player, SpawnedMonster monster) =>
        monster.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            ? MapModsOf(player)?.Get(Stat.MapPlayerDeathMarkOnRareUniqueKillMs) ?? 0 : 0;

    static Task ApplyMapDeathMarkOnKill(Player player, int milliseconds) =>
        AddPlayerDebuff(player, MarkedForDeathBuffRow, player.Id, MarkedForDeathStats, milliseconds / 1000d);

    static void AddMapMinionActionStats(MapMods? map, Dictionary<uint, int> stats)
    {
        if (map is null) return;
        void Add(uint mapStat, uint minionStat)
        {
            int value = map.Get(mapStat);
            if (value != 0) stats[minionStat] = ActorScale.Saturate((long)stats.GetValueOrDefault(minionStat) + value);
        }
        Add(Stat.MapMinionAttackSpeedPlusPct, Stat.AttackSpeedPlusPct);
        Add(Stat.MapMinionCastSpeedPlusPct, Stat.CastSpeedPlusPct);
        Add(Stat.MapMinionMovementSpeedPlusPct, Stat.BaseMovementVelocityPlusPct);
    }

    static double MapMinionDamageFactor(Player player)
    {
        if (MapModsOf(player)?.Get(Stat.MapPlayersMinionDamagePlusPctFinalPerEquippedItem) is not int perItem || perItem == 0) return 1;
        return Math.Max(0, 1 + (double)perItem * ItemsOf(player).EquipmentSnapshot().Count / 100);
    }

    internal static bool ScarabsDisabled(MapMods? mods) => (mods?.Get(Stat.MapDisableScarabDrops) ?? 0) > 0;

    public static double MapScarabQuantity(MapMods? mods) =>
        ScarabsDisabled(mods) ? 0 : Math.Max(0, 1 + (mods?.Get(Stat.MapPlusPctIncreasedScarabDrops) ?? 0) / 100d);

    public static ItemDrops.Drop? MapScarab(ItemDrops drops, Random random, int level, MapMods? mods) =>
        MapScarab(drops, random, level, mods, null);

    public static ItemDrops.Drop? MapScarab(ItemDrops drops, Random random, int level, MapMods? mods, DropWeights? weights, DropContext? context = null) =>
        ScarabsDisabled(mods) ? null : drops.Scarab(random, level, mods, weights, context);

    static readonly uint[] RandomPhysicalGain =
        [Stat.PhysicalDamagePctToAddAsFire, Stat.PhysicalDamagePctToAddAsCold, Stat.PhysicalDamagePctToAddAsLightning];
    sealed record MapElement(uint Stat);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MapMods, MapElement> PhysicalGainElementByMap = new();

    /// <summary>The vital and deadly Atlas keystones' more monster life and damage (Wellspring of Creation, Dance of
    /// Destruction): the area's map_ stat becomes the monster stat of the same name, which acts as a more modifier on
    /// the monster's life or hit (handed over to MonsterModEffects.HandOverMore in GameModule.Load).</summary>
    internal static readonly uint[] AtlasMoreLife = [Stat.MonsterLifePlusPctFinalFromVitalAtlas, Stat.MonsterLifePlusPctFinalFromDeadlyAtlas],
        AtlasMoreDamage = [Stat.MonsterDamagePlusPctFinalFromVitalAtlas, Stat.MonsterDamagePlusPctFinalFromDeadlyAtlas];

    // Each atlas monster stat with the area's map_ stat of the same name.
    static readonly (uint Map, uint Monster)[] AtlasPairs =
        [.. AtlasMoreLife.Concat(AtlasMoreDamage).Select(m => (Stat.Of("map_" + Stats.Name(m)), m))];

    public static Dictionary<uint, int> MapMonsterEffects(MapMods mods)
    {
        var extra = mods.MonsterEffectStats();
        if (mods.Get(Stat.MapMonstersStealCharges) is > 0 and var steal)
            extra[Stat.MapMonstersStealCharges] = steal;
        foreach (var (map, atlas) in AtlasPairs)
            if (mods.Get(map) is int more and not 0) extra[atlas] = more;
        if (mods.Get(Stat.MapMonstersCannotBeStunned) != 0)
            extra[Stat.BaseCannotBeStunned] = 1;
        void Gain(uint mapId, uint monsterId)
        {
            if (mods.Get(mapId) is int value and not 0)
                extra[monsterId] = extra.GetValueOrDefault(monsterId) + value;
        }
        Gain(Stat.MapMonstersPctPhysicalDamageToAddAsFire, Stat.PhysicalDamagePctToAddAsFire);
        Gain(Stat.MapMonstersPctPhysicalDamageToAddAsCold, Stat.PhysicalDamagePctToAddAsCold);
        Gain(Stat.MapMonstersPctPhysicalDamageToAddAsLightning, Stat.PhysicalDamagePctToAddAsLightning);
        Gain(Stat.MapMonstersPctPhysicalDamageToAddAsChaos, Stat.PhysicalDamagePctToAddAsChaos);
        if (mods.Get(Stat.MapMonstersPhysicalDamagePctToAddAsRandomElement) is int elementalGain and > 0)
        {
            uint element = PhysicalGainElementByMap.GetValue(mods, static _ =>
                new(RandomPhysicalGain[Random.Shared.Next(RandomPhysicalGain.Length)])).Stat;
            extra[element] = ActorScale.Saturate((long)extra.GetValueOrDefault(element) + elementalGain);
        }
        Gain(Stat.MapRareMonstersPhysicalThornsForXDamage, Stat.PhysicalThornsBaseDamage);
        Gain(Stat.MapRareMonstersElementalThornsForXDamage, Stat.ElementalThornsBaseDamage);
        Gain(Stat.MapMonstersAttackSpeedPlusPct, Stat.AttackSpeedPlusPct);
        Gain(Stat.MapMonstersCastSpeedPlusPct, Stat.BaseCastSpeedPlusPct);
        Gain(Stat.MapMonstersMovementSpeedPlusPct, Stat.BaseMovementVelocityPlusPct);
        Gain(Stat.MapMonsterSkillsChainXAdditionalTimes, Stat.NumberOfChains);
        Gain(Stat.MapMonsterProjectileChainFromTerrainChancePct, Stat.ProjectileChainFromTerrainChancePct);
        if (mods.Get(Stat.DelveBiomeMonsterProjectilesAlwaysPierce) != 0)
            extra[Stat.AlwaysPierce] = 1;
        if (mods.Get(Stat.MapMonstersMovementSpeedCannotBeReducedBelowBase) != 0
            || mods.Get(Stat.MapMonsterMovementSpeedCannotBeReducedBelowBase) != 0)
            extra[Stat.MovementSpeedCannotBeReducedBelowBase] = 1;
        if (mods.Get(Stat.MapMonsterActionSpeedCannotBeReducedBelowBase) != 0)
            extra[Stat.ActionSpeedCannotBeReducedBelowBase] = 1;
        Gain(Stat.MapMonsterDebuffTimePassedPlusPct, Stat.DebuffTimePassedPlusPct);
        Gain(Stat.MapMonstersAddFrenzyChargeOnHitPct, Stat.AddFrenzyChargeOnSkillHitPct);
        Gain(Stat.MapMonstersAddPowerChargeOnHitPct, Stat.AddPowerChargeOnSkillHitPct);
        Gain(Stat.MapMonstersAddEnduranceChargeOnHitPct, Stat.AddEnduranceChargeOnSkillHitPct);
        Gain(Stat.MapMonstersAdditionalNumberOfProjecitles, Stat.NumberOfAdditionalProjectiles);
        Gain(Stat.MapKillEnemyOnHitIfUnder20PctLife, Stat.KillEnemyOnHitIfUnder20PctLife);
        Gain(Stat.MapMonsterChanceToGainEnduranceChargeWhenHitPct, Stat.ChanceToGainEnduranceChargeWhenHitPct);
        Gain(Stat.MapMonsterMaximumEnduranceCharges, Stat.MapMonsterMaximumEnduranceCharges);
        Gain(Stat.MapMonsterMaximumFrenzyCharges, Stat.MapMonsterMaximumFrenzyCharges);
        Gain(Stat.MapMonsterMaximumPowerCharges, Stat.MapMonsterMaximumPowerCharges);
        Gain(Stat.MapMonstersAdditionalPhysicalDamageReduction, Stat.BaseAdditionalPhysicalDamageReductionPct);
        Gain(Stat.MapMonstersMaximumLifePctToAddToMaximumEnergyShield, Stat.MaximumLifePctToAddAsMaximumEnergyShield);
        Gain(Stat.MapMonstersBaseBlockPct, Stat.MonsterBaseBlockPct);
        Gain(Stat.MapMonstersAdditionalElementalResistance, Stat.BaseResistAllElementsPct);
        Gain(Stat.MapMonstersAdditionalChaosResistance, Stat.BaseChaosDamageResistancePct);
        Gain(Stat.MapMonstersSpellSuppressionChancePct, Stat.BaseSpellSuppressionChancePct);
        if (mods.Get(Stat.MapMonstersAreHexproof) != 0)
            extra[Stat.Hexproof] = 1;
        Gain(Stat.MapMonsterCurseEffectOnSelfPlusPct, Stat.CurseEffectOnSelfPlusPct);
        Gain(Stat.MapMonstersCurseEffectOnSelfPlusPctFinal, Stat.MapMonstersCurseEffectOnSelfPlusPctFinal);
        Gain(Stat.MapMonstersChanceToBlindOnHitPct, Stat.GlobalChanceToBlindOnHitPct);
        Gain(Stat.MapMonstersCriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPct);
        Gain(Stat.MapMonstersCriticalStrikeMultiplierPlus, Stat.BaseCriticalStrikeMultiplierPlus);
        Gain(Stat.MapMonstersBaseSelfCriticalStrikeMultiplierMinusPct, Stat.BaseSelfCriticalStrikeMultiplierMinusPct);
        Gain(Stat.MapMonstersCannotBeLeechedFrom, Stat.MapMonstersCannotBeLeechedFrom);
        Gain(Stat.MapMonstersPenetrateElementalResistancesPct, Stat.ReduceEnemyElementalResistancePct);
        Gain(Stat.MapMonstersBaseBleedDurationPlusPct, Stat.BaseBleedDurationPlusPct);
        // The extracted map rows use the real monster stats rather than a synthetic "global" flag:
        // MapPoisoning: map_monsters_poison_on_hit=1;
        // MapUberModPoison: the same plus all_damage_can_poison and +100% poison duration.
        if (mods.Get(Stat.MapMonstersPoisonOnHit) != 0)
            extra[Stat.BaseChanceToPoisonOnHitPct] =
                extra.GetValueOrDefault(Stat.BaseChanceToPoisonOnHitPct) + 100;
        Gain(Stat.MapMonstersChanceToImpalePct, Stat.MapMonstersChanceToImpalePct);
        Gain(Stat.MapImpalesOnPlayersDetonateWhenPlayersHaveXImpaleDebuffs, Stat.MapImpalesOnPlayersDetonateWhenPlayersHaveXImpaleDebuffs);
        Gain(Stat.MapMonstersBasePoisonDurationPlusPct, Stat.BasePoisonDurationPlusPct);
        Gain(Stat.MapMonstersAllDamageCanPoison, Stat.AllDamageCanPoison);
        Gain(Stat.MapMonstersPctChanceToInflictStatusAilments, Stat.BaseChanceToIgnitePct);
        Gain(Stat.MapMonstersPctChanceToInflictStatusAilments, Stat.BaseChanceToFreezePct);
        Gain(Stat.MapMonstersPctChanceToInflictStatusAilments, Stat.BaseChanceToShockPct);
        Gain(Stat.MapMonsterAllDamageCanIgniteFreezeShock, Stat.AllDamageCanIgnite);
        Gain(Stat.MapMonsterAllDamageCanIgniteFreezeShock, Stat.AllDamageCanFreeze);
        Gain(Stat.MapMonsterAllDamageCanIgniteFreezeShock, Stat.AllDamageCanShock);
        // Unique map modifiers: The Vinktar Square's "Monsters are Unaffected by Shock", Pillars of Arun's "Monsters have
        // 50% chance to avoid Ailments" and Whakawairua Tuahu's "50% reduced Effect of Curses on Monsters".
        if (mods.Get(Stat.MapMonsterUnaffectedByShock) != 0)
            extra[Stat.BaseCannotBeShocked] = 1;
        foreach (uint avoid in (ReadOnlySpan<uint>)[Stat.BaseAvoidChillPct, Stat.BaseAvoidFreezePct, Stat.BaseAvoidShockPct,
            Stat.BaseAvoidIgnitePct, Stat.BaseAvoidPoisonPct, Stat.BaseAvoidBleedPct])
            Gain(Stat.MapMonstersAvoidAilmentsPct, avoid);
        Gain(Stat.MapMonstersCurseEffectPlusPct, Stat.CurseEffectOnSelfPlusPct);
        if (mods.Get(Stat.MapMonstersReflectCurses) != 0)
            extra[Stat.ReflectCurses] = 1;
        return extra;
    }

    public static IReadOnlyDictionary<uint, int> MapBossEffects(MapMods mods) => new Dictionary<uint, int>
    {
        [Stat.MaximumLifePlusPct] = mods.Get(Stat.MapBossMaximumLifePlusPct),
        [Stat.DamagePlusPct] = mods.Get(Stat.MapBossDamagePlusPct),
        [Stat.AttackSpeedPlusPct] = mods.Get(Stat.MapBossAttackAndCastSpeedPlusPct),
        [Stat.BaseCastSpeedPlusPct] = mods.Get(Stat.MapBossAttackAndCastSpeedPlusPct),
        [Stat.BaseItemFoundQuantityPlusPct] = mods.Get(Stat.MapBossDroppedItemQuantityPlusPct),
        [Stat.BaseItemFoundRarityPlusPct] = mods.Get(Stat.MapBossItemRarityPlusPct),
    };

    static IEnumerable<AreaPopulation.Spawn> WithTwinBosses(IEnumerable<AreaPopulation.Spawn> spawns, MapMods? mods)
    {
        if ((mods?.Get(Stat.MapSpawnTwoBosses) ?? 0) == 0) return spawns;
        var list = spawns.ToList();
        foreach (var boss in list.Where(s => s.Rarity == MonsterRarity.Unique).ToList())
            list.Add(boss with { X = boss.X + 6, Pack = boss.Pack + "-twin" });
        return list;
    }

    public static ItemDrops.Drop? RollMapDropForKill(Player player, int level, MonsterRarity rarity, int tier, Random rng, double chanceFactor)
    {
        var mods = MapModsOf(player);
        if (mods is not null)
        {
            if (mods.Get(Stat.MapMonsterNoMapDrops) > 0) return null;
            int explicitMods = mods.Get(Stat.MapNumberOfExplicitMods);
            if (explicitMods == 0) explicitMods = mods.ExplicitMods.Count;
            long increased = 100L + mods.Get(Stat.MapMapItemDropChancePlusPct)
                + (long)mods.Get(Stat.MapMapItemDropChancePlusPctPerMapMod) * explicitMods;
            chanceFactor *= Math.Max(0L, increased) / 100.0;
            chanceFactor *= MapDropFactor(mods, Stat.MapMapItemDropChancePlusPctFinalFromUberMod,
                Stat.MapUnscaledMapItemDropChancePlusPctFinalFromUberMod);
        }
        chanceFactor *= ItemQuantityFactor(player);
        int voidstones = tier > 0 ? System.Numerics.BitOperations.PopCount((uint)SocketedVoidstoneMask(player)) : 0;
        int upgrade = mods?.Get(Stat.MapTierBonusPermillage) ?? 0;
        bool corruptEightMods = (mods?.Get(Stat.MapDroppedMapsAreCorruptedWith8Mods) ?? 0) > 0;
        return DropsFor(player).Map(level, rarity, tier, rng, voidstones, chanceFactor, upgrade,
            IncreasedItemRarity(player), corruptEightMods, nightmareChancePermyriad: 0,
            elevatedRegion: mods?.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant) == true);
    }

    internal static int SocketedVoidstoneMask(Player player) =>
        MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), ItemsFor(player));

    /// <summary>A map's extra drops: a card from each monster of the card-dropping magic packs, and the map's card and
    /// scarab drop factors (its increased and more modifiers multiplied, 1 for none) on the base map chances
    /// (<c>drop_card_chance_pct</c>, <c>drop_scarab_chance_pct</c>, ItemDrops.Roll): a factor f adds the base chance
    /// × (f − 1) per kill. A mod's factors per card, scarab and currency (<see cref="DropWeights.Item"/>) weigh the picks;
    /// a currency kind factor of 0 leaves the extra currency out.</summary>
    internal static IEnumerable<ItemDrops.Drop> ExtraDropsFromMap(Player player, int monsterLevel, MonsterRarity rarity, Random rng,
        DropWeights? weights = null, DropContext? context = null)
    {
        if (MapModsOf(player) is not { } mods) yield break;
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var map = MapRunOf(player);
        int mapTier = map?.Area.Tier ?? 0;
        string cardAreaId = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, mods, rng);
        var ctx = context ?? DropContext.MapCurrency(rarity, areaId: cardAreaId, leagueId: league.Id, hardMode: league.HardMode);
        var cardCtx = ctx with { AreaId = cardAreaId };
        if (rarity == MonsterRarity.Magic && mods.PacksDropCards > 0
            && drops.Card(rng, monsterLevel, cardAreaId, mapTier, weights, cardCtx) is { } packCard)
            yield return packCard;
        double card = MapDropFactor(mods, Stat.MapDivinationCardDropChancePlusPct, Stat.MapDivinationCardDropChancePlusPctFinalFromQuality,
            Stat.MapDivinationCardDropChancePlusPctFinalFromFaridunWish);
        if (card > 1 && MapDropExtra("drop_card_chance_pct", card - 1, rng)
            && drops.Card(rng, monsterLevel, cardAreaId, mapTier, weights, cardCtx) is { } extraCard)
            yield return extraCard;
        double scarab = MapDropFactor(mods, Stat.MapScarabDropChancePlusPctFinalFromUberMod,
            Stat.MapUnscaledScarabDropChancePlusPctFinalFromUberMod, Stat.MapScarabDropChancePlusPctFinalFromFaridunWish);
        if (scarab > 1 && MapDropExtra("drop_scarab_chance_pct", (scarab - 1) * MapScarabQuantity(mods), rng)
            && MapScarab(drops, rng, monsterLevel, mods, weights, ctx) is { } extraScarab)
            yield return extraScarab;
        double currency = MapDropFactor(mods, Stat.MapCurrencyDropChancePlusPctFinalFromUberMod);
        if (currency > 1 && (weights is null || weights.Currency > 0))
        {
            double expected = CurrencyDropExpected(rarity) * (currency - 1);
            int whole = (int)expected + (rng.NextDouble() < expected - (int)expected ? 1 : 0);
            for (int i = 0; i < whole; i++)
                if (drops.CurrencyDrop(monsterLevel, rng, weights, ctx) is { } extraCurrency) yield return extraCurrency;
        }
    }

    /// <summary>Whether <paramref name="m"/> is the map's own boss: a unique monster its run must kill (the area's
    /// WorldAreas bosses), which the unique maps' "Unique Boss drops ..." modifiers name.</summary>
    static bool IsMapBoss(Player player, SpawnedMonster m) =>
        m.Rarity == MonsterRarity.Unique && m.Variety is { } variety && MapModsOf(player) is not null
        && CompletionBosses(player.Layout.Id).Contains(variety.Row);

    /// <summary>The 24 equipment classes <c>unique_map_boss_class_of_rare_items_to_drop</c> (0..23) names, in ItemClasses
    /// row order: checked against Poorjoy's Asylum tooltips (0 Amulets, 11 Two Hand Swords, 13 Two Hand Maces, 14 Quivers,
    /// 15 Belts, 19 Helmets), live 2026-12-03; poewiki lists the same 24.</summary>
    static readonly string[] UniqueBossRareClasses =
    [
        "Amulet", "Ring", "Claw", "Dagger", "Wand", "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe",
        "One Hand Mace", "Bow", "Staff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Quiver", "Belt", "Gloves",
        "Boots", "Body Armour", "Helmet", "Shield", "Sceptre", "Rune Dagger", "Warstaff",
    ];

    /// <summary>A unique map's boss rewards: "Unique Boss drops X additional Maps" (Caer Blaidd, Hallowed Ground), Death
    /// and Taxes' additional Currency, The Putrid Cloister's divination cards (one per kill: poewiki gives no count) and
    /// Poorjoy's Asylum's X additional Rare items of one class.</summary>
    static IEnumerable<ItemDrops.Drop> UniqueMapBossDrops(Player player, SpawnedMonster m, Random rng, DropWeights? weights,
        DropContext context)
    {
        if (MapModsOf(player) is not { } mods || !IsMapBoss(player, m)) yield break;
        var drops = DropsFor(player);
        int tier = MapRunOf(player)?.Area.Tier ?? 0;
        for (int i = mods.Get(Stat.MapDisplayUniqueBossDropsXMaps); i > 0; i--)
            if (drops.Map(m.Level, MonsterRarity.Unique, Math.Max(1, tier), rng, chanceFactor: 1_000_000) is { } map) yield return map;
        for (int i = mods.Get(Stat.MapDeathAndTaxesBossDropsAdditionalCurrency); i > 0; i--)
            if (drops.CurrencyDrop(m.Level, rng, weights, context) is { } currency) yield return currency;
        if (mods.Get(Stat.MapUniqueBossDropsDivinationCards) > 0 && drops.Card(rng, m.Level, weights, context) is { } card)
            yield return card;
        int rares = mods.Get(Stat.UniqueMapBossNumberOfRareItemsToDrop);
        int classIndex = mods.Get(Stat.UniqueMapBossClassOfRareItemsToDrop);
        if (rares <= 0 || (uint)classIndex >= (uint)UniqueBossRareClasses.Length) yield break;
        var catalog = ItemsFor(player);
        var bases = catalog.All.Where(t => t is { Supported: true } && t.Class == UniqueBossRareClasses[classIndex]
            && t.DropLevel <= m.Level && !t.Id.Contains("Talisman", StringComparison.Ordinal)).ToList();
        if (bases.Count == 0) yield break;
        var rolls = RollsFor(player);
        int itemLevel = Math.Clamp(m.Level + ItemDrops.ItemLevelBonus(m.Rarity), 1, 100);
        for (int i = 0; i < rares; i++)
        {
            var type = bases[rng.Next(bases.Count)];
            var item = ItemCatalog.Create(type) with { ItemLevel = (byte)itemLevel };
            if (rolls.Pool(type, item).Count == 0) continue;
            yield return new(rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false }, type);
        }
    }

    public static double CurrencyDropExpected(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 0.45,
        MonsterRarity.Rare => 1.0,
        MonsterRarity.Unique => 1.75,
        _ => 0.15,
    };

    sealed record CachedCurrencyPool(object Snapshot, long OverlayRevision, long CatalogRevision,
        (ItemCatalog.BaseType Type, double Weight, int DropLevel, ushort StackSize, DropPoolEntry? Overlay)[] Pool);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemCatalog, CachedCurrencyPool> CurrencyPoolsByCatalog = new();

    public static ItemDrops.Drop? RollWeightedCurrency(ItemCatalog catalog, int level, Random rng, DropContext? context = null)
    {
        var snapshot = DropDataProvider.Default.Current;
        long overlayRev = DropPoolOverlays.Default.Revision;
        long catalogRev = catalog.Revision;
        if (!CurrencyPoolsByCatalog.TryGetValue(catalog, out var cached)
            || !ReferenceEquals(cached.Snapshot, snapshot)
            || cached.OverlayRevision != overlayRev
            || cached.CatalogRevision != catalogRev)
        {
            var list = new List<(ItemCatalog.BaseType Type, double Weight, int DropLevel, ushort StackSize, DropPoolEntry? Overlay)>();
            if (snapshot.CurrencyWeights.Count > 0)
            {
                foreach (var row in snapshot.CurrencyWeights.Values)
                    if (row is { Enabled: true, Weight: > 0 } && catalog.Find(row.CurrencyId) is { Supported: true } t && t.Id == row.CurrencyId)
                        list.Add((t, row.Weight, Math.Max(t.DropLevel, row.DropLevel), (ushort)1, null));
            }
            if (list.Count == 0)
            {
                for (int i = 0; i < ItemDrops.Currency.Length; i++)
                    if (catalog.Find(ItemDrops.Currency[i].Id) is { Supported: true } t)
                        list.Add((t, ItemDrops.Currency[i].Weight, t.DropLevel, (ushort)1, null));
            }
            foreach (var reg in DropPoolOverlays.Default.Snapshot)
            {
                var ov = reg.Entry;
                if (ov.Category != DropPoolCategory.Currency || ov.Weight <= 0) continue;
                var type = catalog.ById(ov.ItemId) ?? catalog.Find(ov.ItemId);
                if (type is { Supported: true })
                    list.Add((type, ov.Weight, Math.Max(type.DropLevel, ov.MinAreaLevel), ov.StackSize, ov));
            }
            cached = new CachedCurrencyPool(snapshot, overlayRev, catalogRev, [.. list]);
            CurrencyPoolsByCatalog.AddOrUpdate(catalog, cached);
        }
        var ctx = context ?? DropContext.MapCurrency(MonsterRarity.Normal);
        var pool = cached.Pool;
        double total = 0;
        for (int i = 0; i < pool.Length; i++)
        {
            var e = pool[i];
            if (e.DropLevel <= level && e.Weight > 0 && (e.Overlay is null || e.Overlay.Matches(level, ctx)))
                total += e.Weight;
        }
        if (total <= 0) return null;
        double roll = rng.NextDouble() * total;
        (ItemCatalog.BaseType Type, ushort StackSize)? picked = null;
        for (int i = 0; i < pool.Length; i++)
        {
            var entry = pool[i];
            if (entry.DropLevel > level || entry.Weight <= 0 || (entry.Overlay is not null && !entry.Overlay.Matches(level, ctx))) continue;
            picked = (entry.Type, entry.StackSize);
            if ((roll -= entry.Weight) < 0) break;
        }
        if (picked is not { } chosen) return null;
        ushort stack = (ushort)Math.Clamp(chosen.StackSize == 0 ? 1 : chosen.StackSize, 1, Math.Max(1, (int)chosen.Type.MaxStack));
        return new(ItemCatalog.Create(chosen.Type) with { StackSize = stack, ItemLevel = (byte)Math.Clamp(level, 1, 100) }, chosen.Type);
    }

    static double MapDropFactor(MapMods mods, params ReadOnlySpan<uint> ids)
    {
        double factor = 1.0;
        foreach (uint id in ids) factor *= Math.Max(0, 100 + mods.Get(id)) / 100.0;
        return factor;
    }

    static bool MapDropExtra(string setting, double quantity, Random rng) =>
        rng.NextDouble() < Math.Clamp(SystemSettings.Default.Get(setting), 0, 100) / 100.0 * quantity;

    static SingleUseCooldown? WithMapCooldown(Player player, SingleUseCooldown? plan)
    {
        if (plan is not { } cooldown) return plan;
        int more = MapModsOf(player)?.Get(Stat.MapPlayerCooldownSpeedPlusPctFinal) ?? 0;
        if (more == 0) return cooldown;
        double rate = cooldown.RecoveryRate * Math.Max(0, 1 + more / 100.0);
        return cooldown with { RecoveryPercent = (int)Math.Round((rate - 1) * 100) };
    }
}

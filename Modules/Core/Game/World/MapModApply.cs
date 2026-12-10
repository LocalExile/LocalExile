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

    // loot_constants (map_boss.*): chance factor of the boss's extra-map rolls, and the map tier from which the guardian/synthesis drops apply.
    static readonly LootConstant BossExtraMapChanceFactor = new("map_boss.extra_map_chance_factor", 100),
        GuardianMinTier = new("map_boss.guardian_min_tier", 14);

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

    /// <summary>GameEvents.Experience: map_experience_gain_+% on a kill in a map. Its sources that reach MapModsOf are the
    /// MapIncreasedExperienceGain* mods (legendary maps, Breachstones, Darkshrine), Crucible "Wise" mods and Atlas area
    /// stats ("of Experience" is a Vaal side-area mod and never gets here). Deepwater charts apply the same stat per cell
    /// in their own subscriber and their areas are not map areas, so they are not counted twice.</summary>
    public static void MapExperience(ExperienceGain gain)
    {
        int inc = MapModsOf(gain.Player)?.Get(Stat.MapExperienceGainPlusPct) ?? 0;
        if (inc == 0 || !MapDevices.IsMapArea(gain.Player.Layout.Hash)) return;
        gain.Experience = (uint)Math.Clamp(gain.Experience * Math.Max(0, 100 + inc) / 100.0, 0, uint.MaxValue);
    }

    public static Dictionary<uint, int> MapMonsterEffects(MapMods mods) =>
        MapMonsterEffects(mods, GameData.CurrentLeague());

    public static Dictionary<uint, int> MapMonsterEffects(MapMods mods, LeagueRuntime? league)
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
        Gain(Stat.MapMonsterAddXGraspingVinesOnHit, Stat.AddXGraspingVinesOnHit);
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
        // Red-map monster buffs; each monster stat is read per hit from the monster's own merged effects.
        Gain(Stat.MapMonstersAreaOfEffectPlusPct, Stat.BaseSkillAreaOfEffectPlusPct);
        Gain(Stat.MapMonstersSpellDamagePctSuppressed, Stat.BaseSpellDamagePctSuppressed);
        Gain(Stat.MapMonstersBaseSpellBlockPct, Stat.BaseSpellBlockPct);
        Gain(Stat.MapMonstersUnaffectedByCurses, Stat.UnaffectedByCurses);
        Gain(Stat.MapMonstersReflectCurses, Stat.ReflectCurses);
        Gain(Stat.MapMonstersAccuracyRatingPlusPct, Stat.AccuracyRatingPlusPct);
        Gain(Stat.MapMonstersAlwaysIgnite, Stat.AlwaysIgnite);
        Gain(Stat.MapMonstersAlwaysIgnite, Stat.AllDamageCanIgnite);
        Gain(Stat.MapMonstersCannotBeTaunted, Stat.CannotBeTaunted);
        Gain(Stat.MapMonstersWitheredOnHitFor2SecondsPctChance, Stat.WitheredOnHitFor2SecondsPctChance);
        Gain(Stat.MapMonstersAvoidElementalAilmentsPct, Stat.AvoidIgnitePct);
        Gain(Stat.MapMonstersAvoidElementalAilmentsPct, Stat.BaseAvoidChillPct);
        Gain(Stat.MapMonstersAvoidElementalAilmentsPct, Stat.BaseAvoidFreezePct);
        Gain(Stat.MapMonstersAvoidElementalAilmentsPct, Stat.BaseAvoidShockPct);
        Gain(Stat.MapMonstersAvoidPoisonBleedImpalePct, Stat.AvoidPoisonPct);
        Gain(Stat.MapMonstersAvoidPoisonBleedImpalePct, Stat.AvoidBleedPct);
        Gain(Stat.MapMonstersAvoidPoisonBleedImpalePct, Stat.AvoidImpalePct);
        Gain(Stat.MapMonstersMaimOnHitPctChance, Stat.MaimOnHitPct);
        Gain(Stat.MapMonstersSpellsChanceToHinderOnHitPctChance, Stat.SpellsChanceToHinderOnHitPct);
        // Unique map modifiers: The Vinktar Square's "Monsters are Unaffected by Shock", Pillars of Arun's "Monsters have
        // 50% chance to avoid Ailments" and Whakawairua Tuahu's "50% reduced Effect of Curses on Monsters".
        if (mods.Get(Stat.MapMonsterUnaffectedByShock) != 0)
            extra[Stat.BaseCannotBeShocked] = 1;
        foreach (uint avoid in (ReadOnlySpan<uint>)[Stat.AvoidIgnitePct, Stat.BaseAvoidChillPct, Stat.BaseAvoidFreezePct,
            Stat.BaseAvoidShockPct, Stat.AvoidPoisonPct, Stat.AvoidBleedPct])
            Gain(Stat.MapMonstersAvoidAilmentsPct, avoid);
        Gain(Stat.MapMonstersCurseEffectPlusPct, Stat.CurseEffectOnSelfPlusPct);
        Gain(Stat.MapMonstersGainXFrenzyChargesEvery20Seconds, Stat.MapMonstersGainXFrenzyChargesEvery20Seconds);
        Gain(Stat.MapMonstersGainXEnduranceChargesEvery20Seconds, Stat.MapMonstersGainXEnduranceChargesEvery20Seconds);
        Gain(Stat.MapMonstersGainXPowerChargesEvery20Seconds, Stat.MapMonstersGainXPowerChargesEvery20Seconds);
        foreach (var (map, monster, scale) in TableMonsterPairs(league))
            if (mods.Get(map) is int value and not 0)
                extra[monster] = ActorScale.Saturate((long)extra.GetValueOrDefault(monster)
                    + (scale == 1 ? value : (long)Math.Round(value * scale, MidpointRounding.AwayFromZero)));
        if (EffectRules.Enabled)
            foreach (var grant in EffectRules.AreaGrantsFor(league))
                if (grant.Target == "enemies_area" && mods.Get(grant.Stat) is int has and not 0)
                    foreach (var (stat, value) in ForMonsters(BundleAt(grant.Bundle, grant.Roll + grant.RollPerPoint * has, grant.Effect + grant.EffectPerPoint * has, has), league))
                        extra[stat] = ActorScale.Saturate((long)extra.GetValueOrDefault(stat) + value);
        return extra;
    }

    sealed record TableAreaStats(object Rows, (uint Map, uint Target, double Scale)[] Pairs);
    static readonly TableAreaStats EmptyTableArea = new(new object(), []);
    static TableAreaStats _tableMonsterPairs = EmptyTableArea;
    static TableAreaStats _tablePlayerPairs = EmptyTableArea;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, TableAreaStats> _leagueMonsterPairs = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, TableAreaStats> _leaguePlayerPairs = new();

    static (uint Map, uint Target, double Scale)[] TableMonsterPairs(LeagueRuntime? league) =>
        TableAreaPairs(GameData.FxAreaMonsterStatsFor(league), league, ref _tableMonsterPairs, _leagueMonsterPairs, "monsters");

    static (uint Map, uint Target, double Scale)[] TablePlayerPairs(LeagueRuntime? league) =>
        TableAreaPairs(GameData.FxAreaPlayerStatsFor(league), league, ref _tablePlayerPairs, _leaguePlayerPairs, "players");

    static (uint Map, uint Target, double Scale)[] TableAreaPairs(
        IReadOnlyList<GameServer.Storage.GameDataStore.FxAreaStatRow> rows,
        LeagueRuntime? league,
        ref TableAreaStats slot,
        System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, TableAreaStats> leagueCache,
        string label)
    {
        if (rows.Count == 0) return [];
        bool perLeague = GameData.HasFxOverlays && league is not null;
        var cached = perLeague && leagueCache.TryGetValue(league!, out var lCached) ? lCached : Volatile.Read(ref slot);
        if (ReferenceEquals(cached.Rows, rows)) return cached.Pairs;
        var pairs = new List<(uint, uint, double)>();
        foreach (var row in rows)
            if (double.IsFinite(row.Scale) && Stats.Key(row.Stat) is uint map && Stats.Key(row.TargetStat) is uint target)
                pairs.Add((map, target, row.Scale));
            else Console.WriteLine($"[rules] fx_modifiers {row.Stat}: invalid stat or scale; the area modifier is left out");
        if (!perLeague && pairs.Count > 0)
            Console.WriteLine($"[rules] {pairs.Count} area modifier(s) on {label} from the fx tables");
        var built = new TableAreaStats(rows, [.. pairs]);
        if (perLeague) leagueCache.AddOrUpdate(league!, built);
        else Volatile.Write(ref slot, built);
        return built.Pairs;
    }

    internal static void AddFxAreaStatsForPlayer(MapMods map, Action<uint, int> add, LeagueRuntime? league)
    {
        foreach (var (mapStat, playerStat, scale) in TablePlayerPairs(league))
            if (map.Get(mapStat) is int value and not 0)
            {
                int amount = scale == 1
                    ? value
                    : ActorScale.Saturate((long)Math.Round(value * scale, MidpointRounding.AwayFromZero));
                add(playerStat, amount);
            }
    }

    internal static int FxAreaPlayerStat(MapMods map, uint targetStat, LeagueRuntime? league)
    {
        long total = 0;
        foreach (var (mapStat, playerStat, scale) in TablePlayerPairs(league))
            if (playerStat == targetStat && map.Get(mapStat) is int value and not 0)
                total += scale == 1 ? value : (long)Math.Round(value * scale, MidpointRounding.AwayFromZero);
        return ActorScale.Saturate(total);
    }

    static void AddAreaStatsForPlayer(Player player, Dictionary<uint, int> sources)
    {
        if (!EffectRules.Enabled) return;
        var grants = EffectRules.AreaGrantsFor(LeagueFor(player));
        if (grants.Count == 0 || MapModsOf(player) is not { } mods) return;
        foreach (var grant in grants)
            if (grant.Target == "players_area" && mods.Get(grant.Stat) is int has and not 0)
                foreach (var (stat, value) in BundleAt(grant.Bundle, grant.Roll + grant.RollPerPoint * has, grant.Effect + grant.EffectPerPoint * has, has))
                    sources[stat] = ActorScale.Saturate((long)sources.GetValueOrDefault(stat) + value);
    }

    public static IReadOnlyDictionary<uint, int> MapBossEffects(MapMods mods) => new Dictionary<uint, int>
    {
        [Stat.MaximumLifePlusPct] = mods.Get(Stat.MapBossMaximumLifePlusPct),
        [Stat.DamagePlusPct] = mods.Get(Stat.MapBossDamagePlusPct),
        [Stat.AttackSpeedPlusPct] = mods.Get(Stat.MapBossAttackAndCastSpeedPlusPct),
        [Stat.BaseCastSpeedPlusPct] = mods.Get(Stat.MapBossAttackAndCastSpeedPlusPct),
        [Stat.BaseSkillAreaOfEffectPlusPct] = mods.Get(Stat.MapBossAreaOfEffectPlusPct),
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
        var league = LeagueFor(player);
        // Ruthless maps drop far less often; how much is unpublished, so 0.35 is an estimate.
        if (league.HardMode) chanceFactor *= 0.35;
        var instanceLoot = LootStateIfAny(player.Instance);
        var (areaIiq, effectiveAreaIir) = AreaQuantityRarityPct(mods, player.Instance);
        double effectiveAreaIiqFactor = Math.Max(0, 100 + areaIiq) / 100.0;
        if (mods is not null)
        {
            if (mods.Get(Stat.MapMonsterNoMapDrops) > 0) return null;
            int explicitMods = mods.Get(Stat.MapNumberOfExplicitMods);
            if (explicitMods == 0) explicitMods = mods.ExplicitMods.Count;
            long increased = 100L + mods.Get(Stat.MapMapItemDropChancePlusPct)
                + (long)mods.Get(Stat.MapMapItemDropChancePlusPctPerMapMod) * explicitMods;
            chanceFactor *= Math.Max(0L, increased) / 100.0;
            // Sum scaled + unscaled T17 More Maps into one additive MORE bucket.
            int uberMoreMaps = mods.Get(Stat.MapMapItemDropChancePlusPctFinalFromUberMod)
                + mods.Get(Stat.MapUnscaledMapItemDropChancePlusPctFinalFromUberMod);
            if (uberMoreMaps != 0) chanceFactor *= Math.Max(0, 100 + uberMoreMaps) / 100.0;
            // Official PoE: Area/Map IIQ (incl. Eldritch Altars) scales map drops; Player IIQ and Party IIQ NEVER affect map drops.
            chanceFactor *= effectiveAreaIiqFactor;
            // Ruthless: map modifiers also give twice their item quantity as increased chance to drop maps, multiplying
            // with the quantity (Announcing Ruthless, forum thread 3320651: 6% quantity also gives 12% more maps).
            if (league.HardMode)
                chanceFactor *= Math.Max(0, 100 + 2 * mods.Get(Stat.MapItemDropQuantityPlusPct)) / 100.0;
        }
        int voidstones = tier > 0 ? System.Numerics.BitOperations.PopCount((uint)SocketedVoidstoneMask(player)) : 0;
        // Completed bonus objectives give map item quantity instead (AtlasProgress.ApplyCompletionQuantity), not tiers.
        int upgrade = mods?.Get(Stat.MapTierBonusPermillage) ?? 0;
        // Official PoE: Map drop rarity is governed by Atlas map_dropped_maps_rarity_+% (NOT Player IIR).
        int mapRarity = mods?.Get(Stat.MapDroppedMapsRarityPlusPct) ?? 0;
        int uniqueMapPermillage = mods?.Get(Stat.MapDroppedMapAsRandomUniqueMapPermilliage) ?? 0;
        bool corruptEightMods = (mods?.Get(Stat.MapDroppedMapsAreCorruptedWith8Mods) ?? 0) > 0;
        return DropsFor(player).Map(level, rarity, tier, rng, voidstones: voidstones, chanceFactor: chanceFactor,
            tierUpgradePermillage: upgrade, increasedRarity: mapRarity,
            corruptEightMods: corruptEightMods, nightmareChancePermyriad: 0,
            elevatedRegion: mods?.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant) == true,
            uniqueMapPermillage: uniqueMapPermillage,
            nightmareDroppedInArea: instanceLoot?.NightmareMapsDropped ?? 0,
            goldQuantityFactor: effectiveAreaIiqFactor,
            goldIncreasedRarity: effectiveAreaIir,
            useTierDistribution: tier >= 2,
            equity: player.Instance is { } equityInstance ? LootStateOf(equityInstance).Equity : null,
            goldMultiplier: league.Rules.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier);
    }

    /// <summary>Builds true multiplicative <see cref="DropCategoryMultipliers"/> for <see cref="ItemDrops.Roll"/>:
    /// sums T17 scaled + unscaled More Currency/Scarabs into one MORE bucket, folds Maven Chisel &amp; Faridun Wish
    /// final multipliers, wires Atlas Scarab notables (Significant Troves, Amplified Artefacts, Remarkable Relics),
    /// and carries retail 3.26–3.29 Party Currency (+100%/player) and Unique (+50%/player) scaling.</summary>
    static DropCategoryMultipliers CategoryMultipliersFor(SpawnedMonster monster, MapMods? mods, in LootModifiers loot)
    {
        double currencyMore = 1.0, scarabMore = 1.0, cardMore = 1.0, cardInc = 1.0, scarabExp = 1.0;
        if (mods is not null)
        {
            int curUber = mods.Get(Stat.MapCurrencyDropChancePlusPctFinalFromUberMod)
                + mods.Get(Stat.MapUnscaledCurrencyDropChancePlusPctFinalFromUberMod);
            currencyMore = Math.Max(0, 100 + curUber) / 100.0
                * Math.Max(0, 100 + mods.Get(Stat.MapCurrencyDropChancePlusPctFinalFromFaridunWish)) / 100.0;

            int scarabUber = mods.Get(Stat.MapScarabDropChancePlusPctFinalFromUberMod)
                + mods.Get(Stat.MapUnscaledScarabDropChancePlusPctFinalFromUberMod);
            double scarabMonsterInc = 1.0;
            if (monster.Rarity == MonsterRarity.Unique)
                scarabMonsterInc += Math.Max(0, mods.Get(Stat.MapUniqueMonsterScarabDropsPlusPct)) / 100.0;
            else if (monster.Rarity == MonsterRarity.Rare)
                scarabMonsterInc += Math.Max(0, mods.Get(Stat.MapRareMonsterScarabDropsPlusPctPerModifier)) * monster.Mods.AffixCount / 100.0;
            scarabMore = Math.Max(0, 100 + scarabUber) / 100.0
                * Math.Max(0, 100 + mods.Get(Stat.MapScarabDropChancePlusPctFinalFromFaridunWish)) / 100.0
                * scarabMonsterInc;

            cardInc = Math.Max(0, 100 + mods.Get(Stat.MapDivinationCardDropChancePlusPct)) / 100.0;
            cardMore = Math.Max(0, 100 + mods.Get(Stat.MapDivinationCardDropChancePlusPctFinalFromQuality)) / 100.0
                * Math.Max(0, 100 + mods.Get(Stat.MapDivinationCardDropChancePlusPctFinalFromFaridunWish)) / 100.0;

            int lessCommon = mods.Get(Stat.ScarabsMoreLikelyLessCommonTypes);
            if (lessCommon > 0)
                scarabExp = Math.Clamp(1.0 / (1.0 + lessCommon / 100.0), 0.50, 1.0);
        }
        double partyCurRatio = loot.SafePartyFactor > 0 ? loot.SafePartyCurrencyFactor / loot.SafePartyFactor : 1.0;
        // Scarabs follow the map drop rules: no player item quantity and no party bonus (3.25.0 patch notes).
        double playerAndParty = loot.PlayerQuantityFactor * loot.SafePartyFactor;
        double scarabQuantityRatio = playerAndParty > 0 ? 1.0 / playerAndParty : 1.0;
        return new DropCategoryMultipliers(
            CurrencyMore: currencyMore,
            ScarabMore: scarabMore,
            CardMore: cardMore,
            CardIncreased: cardInc,
            ScarabRarityExponent: scarabExp,
            PartyCurrencyRatio: partyCurRatio,
            PartyUniqueMultiplier: loot.SafePartyFactor > 0 ? loot.SafePartyUniqueFactor / loot.SafePartyFactor : 1.0,
            ScarabQuantityRatio: scarabQuantityRatio,
            PartyQuantityFactor: loot.SafePartyFactor,
            PartyScaled: PartyScaledRule);
    }

    public static int SocketedVoidstoneMask(Player player) =>
        MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), ItemsFor(player));

    /// <summary>Divination Scarab of Plenty extra magic-pack card drops, scaled cleanly by Area/Player/Party IIQ,
    /// Card Increased/More multipliers, and over-level penalty (T17/Chisel More Currency/Scarabs/Cards now apply
    /// multiplicatively inside <see cref="ItemDrops.Roll"/> via <see cref="CategoryMultipliersFor"/>).</summary>
    internal static IEnumerable<ItemDrops.Drop> ExtraDropsFromMap(Player player, int monsterLevel, MonsterRarity rarity, Random rng,
        DropWeights? weights = null, string? areaId = null, int mapTier = 0, double dropPenalty = 1.0,
        DropContext? context = null, LootModifiers? loot = null, DropCategoryMultipliers? categoryMults = null)
    {
        if (rarity != MonsterRarity.Magic || MapModsOf(player) is not { PacksDropCards: > 0 } mods) yield break;
        if (weights is not null && weights.Cards <= 0) yield break;
        var drops = DropsFor(player);
        var map = MapRunOf(player);
        var league = LeagueFor(player);
        var ctx = context ?? DropContext.MapCurrency(rarity, areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        string cardArea = areaId ?? AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, mods, rng);
        int tier = mapTier > 0 ? mapTier : map?.Area.Tier ?? 0;
        var cardCtx = ctx with { AreaId = cardArea };
        var secondaryArea = map?.Area.SecondaryDivinationCardArea;
        double penalty = double.IsFinite(dropPenalty) ? Math.Clamp(dropPenalty, 0.0, 1.0) : 1.0;
        // Divination cards are not among the items a party drops more of (ClientStrings PartyModifierInfoHoverLootNoArgs).
        double iiqScale = (loot?.MonsterQuantityFactor ?? 1.0) * league.Rules.ItemDropMultiplier;
        var cat = categoryMults ?? DropCategoryMultipliers.Neutral;
        double packShare = mods.PacksDropCards / (ItemDrops.PackCardBase.Value + mods.PacksDropCards);
        double expected = Math.Clamp(SystemSettings.Default.Get("drop_card_chance_pct"), 0, 100) / 100.0
            * ItemDrops.PackCardScale.Value * packShare * iiqScale * cat.CardIncreased * cat.CardMore * penalty * (weights?.Cards ?? 1.0);
        int count = (int)Math.Min(Math.Floor(expected), 20) + (rng.NextDouble() < expected - Math.Floor(expected) ? 1 : 0);
        for (int i = 0; i < count; i++)
            if (drops.Card(rng, monsterLevel, cardArea, tier, weights, cardCtx, secondaryArea) is { } packCard)
                yield return packCard;
    }

    static readonly (uint StatId, string FamilyPrefix)[] BossMasterScarabStats =
    [
        (Stat.MapBossChanceToDropNikoScarabPct, "Metadata/Items/Scarabs/ScarabSulphite"),
        (Stat.MapBossChanceToDropAlvaScarabPct, "Metadata/Items/Scarabs/ScarabIncursion"),
        (Stat.MapBossChanceToDropEinharScarabPct, "Metadata/Items/Scarabs/ScarabBeasts"),
        (Stat.MapBossChanceToDropJunScarabPct, "Metadata/Items/Scarabs/ScarabBetrayal"),
    ];

    /// <summary>Atlas passive &amp; Scarab map-boss extra drops (Enriched Entities currency, Fated Conflict unique,
    /// Chittering Champions scarab, Shaping the World adjacent map, Remnants of the Past Shaper/Elder guardian map,
    /// Vivid Memories Synthesis map, Cartography Scarab of Singularity unique map, extra card/map, and master scarabs).</summary>
    static IEnumerable<ItemDrops.Drop> AtlasBossExtraDrops(Player player, int monsterLevel, int mapTier, string? areaId,
        Random rng, DropWeights? weights = null)
    {
        if (mapTier <= 0 || MapModsOf(player) is not { } mods) yield break;
        var drops = DropsFor(player);
        var catalog = ItemsFor(player);
        int extraCurrency = mods.Get(Stat.MapBossDropsAdditionalCurrencyItems);
        for (int i = 0; i < extraCurrency; i++)
            if (drops.CurrencyDrop(monsterLevel, rng, excludeScrolls: true, weights: weights) is { } cur)
                yield return cur;

        int uniquePermyriad = mods.Get(Stat.MapBossChanceToDropAdditionalUniqueItemPermyriad)
            + mods.Get(Stat.MapBossChanceToDropAdditionalUniquePermillage) * 10;
        if (uniquePermyriad > 0)
        {
            int guaranteed = uniquePermyriad / 10000;
            int rem = uniquePermyriad % 10000;
            int count = guaranteed + (rem > 0 && rng.Next(10000) < rem ? 1 : 0);
            for (int i = 0; i < count; i++)
                if (drops.UniqueDrop(monsterLevel, rng, itemLevel: monsterLevel + 2, inMap: true) is { } u)
                    yield return u;
        }

        int cardPermillage = mods.Get(Stat.MapBossChanceToDropAdditionalDivinationCardPermillage);
        if (cardPermillage > 0 && rng.Next(1000) < cardPermillage
            && drops.Card(rng, monsterLevel, areaId, mapTier, weights, null, MapRunOf(player)?.Area.SecondaryDivinationCardArea) is { } card)
            yield return card;

        int extraMapPermyriad = mods.Get(Stat.MapBossChanceToDropAdditionalMapPermillage) * 10
            + mods.Get(Stat.MapBossAdditionalChanceToDropAdjacentMapPermyriad);
        if (extraMapPermyriad > 0 && rng.Next(10000) < extraMapPermyriad
            && RollMapDropForKill(player, monsterLevel, MonsterRarity.Unique, mapTier, rng, chanceFactor: BossExtraMapChanceFactor.Value) is { } bossMap)
            yield return bossMap;

        // Cartography Scarab of Singularity: map boss drops X additional Unique Maps.
        int extraUniqueMaps = mods.Get(Stat.MapBossDropsXAdditionalUniqueMaps);
        for (int i = 0; i < extraUniqueMaps; i++)
            if (drops.UniqueMapDrop(monsterLevel, rng, itemLevel: monsterLevel + 2) is { } uMap)
                yield return uMap;

        // Remnants of the Past: Shaper Guardian Map (MapKeyShaperGuardian) & Elder Guardian / Vivid Memories Synthesis Map.
        int shaperGuardianPermyriad = mods.Get(Stat.MapBossChanceToDropAdditionalShaperGuardianMapPermyriad);
        if (mapTier >= GuardianMinTier.Value && shaperGuardianPermyriad > 0 && rng.Next(10000) < shaperGuardianPermyriad
            && catalog.Find("Metadata/Items/Maps/MapKeyShaperGuardian") is { Supported: true } shaperMap)
            yield return new(ItemCatalog.Create(shaperMap) with { ItemLevel = (byte)Math.Clamp(monsterLevel + 2, 1, 100) }, shaperMap);

        int elderGuardianPermyriad = mods.Get(Stat.MapBossChanceToDropAdditionalElderGuardianMapPermyriad);
        if (mapTier >= GuardianMinTier.Value && elderGuardianPermyriad > 0 && rng.Next(10000) < elderGuardianPermyriad
            && RollMapDropForKill(player, monsterLevel, MonsterRarity.Unique, Math.Max((int)GuardianMinTier.Value, mapTier), rng, chanceFactor: BossExtraMapChanceFactor.Value) is { } elderMap)
            yield return elderMap;

        int synthPermyriad = mods.Get(Stat.MapBossSynthesisMapDropAdditionalChancePermyriad);
        if (mapTier >= GuardianMinTier.Value && synthPermyriad > 0 && rng.Next(10000) < synthPermyriad)
        {
            var synthPool = catalog.MapStock.Where(m => m.Item.Rarity == ItemRarity.Unique
                && (m.Name == "Cortex" || m.Name.EndsWith("Distant Memory", StringComparison.Ordinal))).ToArray();
            if (synthPool.Length > 0)
            {
                var chosen = synthPool[rng.Next(synthPool.Length)];
                yield return new(chosen.Item with { ItemLevel = (byte)Math.Clamp(monsterLevel + 2, 1, 100), Identified = false }, chosen.Type);
            }
        }

        if (!ScarabsDisabled(mods))
        {
            // Chittering Champions: map boss chance to drop an additional Scarab.
            int bossScarabPermillage = mods.Get(Stat.MapBossChanceToDropAdditionalScarabPermillage);
            if (bossScarabPermillage > 0 && rng.Next(1000) < bossScarabPermillage
                && MapScarab(drops, rng, monsterLevel, mods, weights) is { } extraBossScarab)
                yield return extraBossScarab;

            foreach (var (statId, prefix) in BossMasterScarabStats)
            {
                int pct = mods.Get(statId);
                if (pct > 0 && rng.Next(100) < pct
                    && drops.ScarabByFilter(rng, monsterLevel, t => t.Id.StartsWith(prefix, StringComparison.Ordinal), mods) is { } scarab)
                    yield return scarab;
            }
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

    static SingleUseCooldown? WithMapCooldown(Player player, SingleUseCooldown? plan)
    {
        if (plan is not { } cooldown) return plan;
        int more = MapModsOf(player)?.Get(Stat.MapPlayerCooldownSpeedPlusPctFinal) ?? 0;
        if (more == 0) return cooldown;
        double rate = cooldown.RecoveryRate * Math.Max(0, 1 + more / 100.0);
        return cooldown with { RecoveryPercent = (int)Math.Round((rate - 1) * 100) };
    }
}

using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageRange = GameServer.Core.World.DamageRange;
using DamageOverTime = GameServer.Core.World.DamageOverTime;
using DamageType = GameServer.Core.World.DamageType;
using DamageTypes = GameServer.Core.World.DamageTypes;
using HitResistances = GameServer.Core.World.HitResistances;

public static partial class Game
{
    static readonly string[] NearbyRegenInputs = ["regen_pct"];

    static double NearbyRegenFactor(double pct)
    {
        double code = Math.Max(0, 1 + pct / 100d);
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("nearby_enemy_regen_factor", code, NearbyRegenInputs, [pct]));
    }

    // Derived values of one MonsterModEffects snapshot that the hit/defence pipeline reads repeatedly. The snapshot
    // dictionary is immutable once published (StatGraph publishes a new one per step), so these are computed once per
    // snapshot and reused until a new snapshot or a formula override replaces them.
    sealed class MonsterDefenseDerived
    {
        public readonly int Version;
        public readonly double[] FinalTaken = new double[5];
        public readonly double[] HitOnly = new double[5];
        public readonly int ArcticPhysicalPct, ArcticFirePct;
        public readonly double Toughness;
        public readonly int TakenFromHits, MovingPhysical, MovingFire, StationaryElemental, TakenOnFullLife, TakenOnLowLife;
        public readonly bool UnaffectedByShock;
        public readonly int PhysicalTakenPct, BaseElementalTakenWhenHit, ChaosTakenPct;
        public readonly int ElementalDamageTakenPlusPct, DegenEffectPlusPct;
        public readonly bool FullLifeOverridePossible;
        public readonly bool LowLifeNotFullLife, LowLifeVulnerability;
        public readonly int PdrBase, PdrNoPlayer, PdrHits, PdrLowLife, PdrMoving, PdrStationary, PdrMinionStationary;
        public readonly int ResFire, ResCold, ResLightning, ResChaos;
        public readonly long MaxResFire, MaxResCold, MaxResLightning, MaxResChaos;
        public readonly int EmptyEnduranceMaxRes;
        public readonly bool ZeroFireRes, ZeroColdRes, ZeroLightningRes, ZeroChaosRes;
        public readonly bool LightningResIgnored, SharedResistance, EyeOfMalice, ChaosResDoubled;
        public readonly int FixedResFire, FixedResCold, FixedResLightning;
        public readonly int ScaleResFire, ScaleResCold, ScaleResLightning, ScaleResChaos;
        public readonly int FireResLowLife, ChaosResLowLife, ChaosResStationary, ChaosResOverTime;
        public readonly bool BaseCannotBeDamaged, ImmuneToExposure, ImmuneToWither;
        public readonly int FireTakenPct, ColdTakenPct, LightningTakenPct;
        public readonly int ArmourLifePct, ArmourFlat, ArmourInc, ArmourFinal, ArmourMoving, ArmourStationary, ArmourStationaryInc, ArmourLowLifeInc;
        public readonly bool NoArmour, ArmourOvercappedFire;
        public readonly double ArmourMoreFinal;
        public readonly int EvasionFlat, EvasionInc, EvasionFinal;
        public readonly int ElementalReductionPct;
        public readonly bool ElementalReductionChaosHalf;
        public readonly bool HasAlternateWhenHit;

        public MonsterDefenseDerived(MonsterModEffects e)
        {
            Version = Quantities.Version;
            static double More(MonsterModEffects x, uint stat) => Math.Max(0, 1 + x[stat] / 100d);
            double elementalFamily = More(e, Stat.ElementalDamageTakenPlusPctFinal);
            int strPer = e[IncomingResourceDefences.LessPerStrength];
            int dexPer = e[IncomingResourceDefences.LessPerDexterity];
            int intPer = e[IncomingResourceDefences.LessPerIntelligence];
            int less = strPer > 0 || dexPer > 0 || intPer > 0
                ? IncomingResourceDefences.AttributeLessTakenPct(e[Stat.Strength], e[Stat.Dexterity], e[Stat.Intelligence], strPer, dexPer, intPer)
                : 0;
            double lessFactor = Math.Max(0, 1 - less / 100d);
            double commonFinal = More(e, Stat.DamageTakenPlusPctFinal) * More(e, IncomingResourceDefences.TakenStat) *
                lessFactor
                * More(e, Stat.DamageTakenPlusPctFinalFromSoulEaterIfNotPlayer);
            double sane = Math.Max(0, 1 + e[IncomingResourceDefences.UnhingedSaneDamageFinal] / 100d);
            for (int i = 0; i < 5; i++)
            {
                var type = (DamageType)i;
                bool elementalType = DamageTypes.IsElemental(type);
                double family = elementalType ? elementalFamily : type is DamageType.Physical or DamageType.Chaos ? sane : 1;
                uint typed = type switch
                {
                    DamageType.Physical => Stat.PhysicalDamageTakenPlusPctFinal,
                    DamageType.Fire => Stat.FireDamageTakenPlusPctFinal,
                    DamageType.Cold => Stat.ColdDamageTakenPlusPctFinal,
                    DamageType.Lightning => Stat.LightningDamageTakenPlusPctFinal,
                    _ => Stat.ChaosDamageTakenPlusPctFinal,
                };
                FinalTaken[i] = family * More(e, typed) * commonFinal;
                double hitTyped = type switch
                {
                    DamageType.Physical => More(e, Stat.PhysicalDamageTakenWhenHitPlusPctFinal),
                    DamageType.Fire => More(e, Stat.FireDamageTakenWhenHitPlusPctFinal),
                    DamageType.Cold => More(e, Stat.ColdDamageTakenWhenHitPlusPctFinal),
                    DamageType.Lightning => More(e, Stat.LightningDamageTakenWhenHitPlusPctFinal),
                    _ => More(e, Stat.ChaosDamageTakenWhenHitPlusPctFinal),
                };
                HitOnly[i] = hitTyped * More(e, Stat.DamageTakenWhenHitPlusPctFinal)
                    * More(e, Stat.FortifyDamageTakenWhenHitPlusPctFinal)
                    * More(e, Stat.VaalArcticArmourDamageTakenPlusPctFinalFromHits)
                    * More(e, Stat.AncestralJadeDamageTakenPlusPctFinalFromHits);
            }
            ArcticPhysicalPct = e[Stat.NewArcticArmourPhysicalDamageTakenWhenHitPlusPctFinal];
            ArcticFirePct = e[Stat.NewArcticArmourFireDamageTakenWhenHitPlusPctFinal];
            Toughness = MonsterToughnessFactor(e);
            TakenFromHits = e[Stat.DamageTakenPlusPctFromHits];
            MovingPhysical = e[Stat.PhysicalDamageTakenPlusPctWhileMoving];
            MovingFire = e[Stat.FireDamageTakenPlusPctWhileMoving];
            StationaryElemental = e[Stat.ElementalDamageTakenPlusPctWhileStationary];
            TakenOnFullLife = e[Stat.DamageTakenPlusPctOnFullLife];
            TakenOnLowLife = e[Stat.DamageTakenPlusPctOnLowLife];
            UnaffectedByShock = e[Stat.UnaffectedByShock] != 0;
            PhysicalTakenPct = e[Stat.PhysicalDamageTakenPlusPct];
            BaseElementalTakenWhenHit = e[Stat.BaseElementalDamageTakenWhenHitPlusPct];
            ChaosTakenPct = e[Stat.ChaosDamageTakenPlusPct];
            ElementalDamageTakenPlusPct = e[Stat.ElementalDamageTakenPlusPct];
            DegenEffectPlusPct = e[Stat.DegenEffectPlusPct];
            FullLifeOverridePossible = e.Stats.Count != 0
                && (e[Stat.FullLifeThresholdPctOverride] > 0 || e[Stat.YouCountAsFullLifeWhileAffectedByVulnerability] != 0);
            LowLifeNotFullLife = e[Stat.YouCountAsLowLifeWhileNotOnFullLife] != 0;
            LowLifeVulnerability = e[Stat.YouCountAsLowLifeWhileAffectedByVulnerability] != 0;
            PdrBase = e.PhysicalReduction;
            PdrNoPlayer = e[Stat.AdditionalPhysicalDamageReductionPctIfNotPlayer];
            PdrHits = e[Stat.AdditionalPhysicalDamageReductionPctAgainstHits];
            PdrLowLife = e[Stat.AdditionalPhysicalDamageReductionPctWhenOnLowLife];
            PdrMoving = e[Stat.AdditionalPhysicalDamageReductionPctWhileMoving];
            PdrStationary = e[Stat.WhileStationaryGainAdditionalPhysicalDamageReductionPct];
            PdrMinionStationary = e[Stat.PhysicalDamageReductionRatingPctWhileNotMoving];
            ResFire = e.Resistance(DamageType.Fire);
            ResCold = e.Resistance(DamageType.Cold);
            ResLightning = e.Resistance(DamageType.Lightning);
            ResChaos = e.Resistance(DamageType.Chaos);
            long baseMaxFire = e[Stat.BaseMaximumFireDamageResistancePct];
            long baseMaxCold = e[Stat.BaseMaximumColdDamageResistancePct];
            long baseMaxLightning = e[Stat.BaseMaximumLightningDamageResistancePct];
            long baseMaxChaos = e[Stat.BaseMaximumChaosDamageResistancePct];
            if (e[Stat.ModifiersToMaximumFireResistanceApplyToMaximumColdAndLightningResistance] != 0)
            {
                baseMaxCold += baseMaxFire;
                baseMaxLightning += baseMaxFire;
            }
            if (e[Stat.KeystonePrismaticBulwark] != 0)
            {
                baseMaxFire -= 15;
                baseMaxCold -= 15;
                baseMaxLightning -= 15;
            }
            MaxResFire = baseMaxFire;
            MaxResCold = baseMaxCold;
            MaxResLightning = baseMaxLightning;
            MaxResChaos = baseMaxChaos;
            EmptyEnduranceMaxRes = e[Stat.AdditionalMaximumAllResistancesPctWithNoEnduranceCharges];
            bool zeroElemental = e[Stat.ZeroElementalResistance] != 0;
            ZeroFireRes = zeroElemental || e[Stat.ZeroFireResistance] != 0;
            ZeroColdRes = zeroElemental || e[Stat.ZeroColdResistance] != 0;
            ZeroLightningRes = zeroElemental || e[Stat.ZeroLightningResistance] != 0;
            ZeroChaosRes = e[Stat.ZeroChaosResistance] != 0;
            LightningResIgnored = e[Stat.LightningResistanceDoesNotApplyToLightingDamage] != 0;
            SharedResistance = e[SharedResistanceMarker] != 0;
            EyeOfMalice = e[EyeOfMaliceMarker] != 0;
            ChaosResDoubled = e[Stat.ChaosDamageResistanceIsDoubled] != 0;
            FixedResFire = e[Stat.FireDamageResistanceIsPct];
            FixedResCold = e[Stat.ColdDamageResistanceIsPct];
            FixedResLightning = e[Stat.LightningDamageResistanceIsPct];
            int allRes = e[Stat.AllDamageResistancePlusPct];
            int eleRes = e[Stat.ElementalDamageResistancePlusPct];
            ScaleResFire = e[Stat.FireDamageResistancePlusPct] + eleRes + allRes;
            ScaleResCold = e[Stat.ColdDamageResistancePlusPct] + eleRes + allRes;
            ScaleResLightning = e[Stat.LightningDamageResistancePlusPct] + eleRes + allRes;
            ScaleResChaos = allRes;
            FireResLowLife = e[Stat.FireDamageResistancePctWhenOnLowLife];
            ChaosResLowLife = e[Stat.ChaosDamageResistancePctWhenOnLowLife];
            ChaosResStationary = e[Stat.ChaosDamageResistancePctWhenStationary];
            ChaosResOverTime = e[Stat.AdditionalChaosResistanceAgainstDamageOverTimePct];
            ImmuneToExposure = e[Stat.ImmuneToExposure] > 0;
            ImmuneToWither = e[Stat.ImmuneToWither] > 0;
            FireTakenPct = e[Stat.FireDamageTakenPlusPct];
            ColdTakenPct = e[Stat.ColdDamageTakenPlusPct];
            LightningTakenPct = e[Stat.LightningDamageTakenPlusPct];
            ArmourLifePct = e[Stat.MaximumLifePctToAddAsMaximumArmour];
            ArmourFlat = e[Stat.BasePhysicalDamageReductionRating];
            ArmourInc = e[Stat.PhysicalDamageReductionRatingPlusPct];
            ArmourFinal = e[Stat.DeterminationAuraArmourPlusPctFinal];
            ArmourMoving = e[Stat.GlobalPhysicalDamageReductionRatingWhileMoving];
            ArmourStationary = e[Stat.ArmourWhileStationary];
            ArmourStationaryInc = e[Stat.ArmourPlusPctWhileStationary];
            ArmourLowLifeInc = e[Stat.ArmourAndEvasionOnLowLifePlusPct];
            NoArmour = e[Stat.NoPhysicalDamageReductionRating] != 0 || e[Stat.YouHaveNoArmourOrEnergyShield] != 0;
            ArmourOvercappedFire = e[Stat.ArmourIncreasedByOvercappedFireResistance] != 0;
            ArmourMoreFinal = More(e, Stat.ArmourPlusPctFinal) * More(e, Stat.BasaltFlaskArmourPlusPctFinal)
                * More(e, Stat.ArmourPlusPctFinalFromSeismicCryBuff);
            EvasionFlat = e[Stat.BaseEvasionRating];
            EvasionInc = e[Stat.EvasionRatingPlusPct];
            EvasionFinal = e[Stat.GraceAuraEvasionRatingPlusPctFinal];
            ElementalReductionPct = e[Stat.AdditionalElementalDamageReductionPct];
            ElementalReductionChaosHalf = e[Stat.AdditionalElementalDamageReductionAsHalfOfChaosResistance] != 0;
            HasAlternateWhenHit = e.AlternateWhenHitPossible;
            BaseCannotBeDamaged = e.BaseCannotBeDamaged;
        }
    }

    static readonly Store<MonsterModEffects, MonsterDefenseDerived> MonsterDefenseDerivedCache = new();

    static MonsterDefenseDerived Derived(MonsterModEffects e)
    {
        if (MonsterDefenseDerivedCache.TryGetValue(e, out var derived) && derived.Version == Quantities.Version) return derived;
        derived = new MonsterDefenseDerived(e);
        MonsterDefenseDerivedCache.AddOrUpdate(e, derived);
        return derived;
    }

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadMonsterModsData()
    {
        MonsterModRolls = new MonsterModCatalog(Items.Mods)
        {
            AdditionalSupportedMods = new HashSet<string>(StringComparer.Ordinal) { "MonsterModSoulConduit", "MonsterModFinalGasp", "MonsterModTreantHorde" },
        };
        MonsterModRolls.WarmUp();
        LegionVarietyRows = GameServer.Core.ClientTables.TableOrEmpty("LegionMonsterVarieties")
            .Select(r => r.Int("MonsterVarietiesKey")).ToHashSet();
        LoadMonsterChargesData();
        LoadMonsterAurasData();
        LoadMonsterGroundAndMarkModData();
        LoadMonsterPackBeaconModData();
    }

    public static bool MonsterOnLowLife(SpawnedMonster monster)
    {
        if (monster.Dead || monster.Life == 0 || monster.MaxLife == 0) return false;
        var effects = monster.Effects;
        if (LowLife.Is(monster.Life, monster.MaxLife, effects.LowLifeThresholdPctValue)) return true;
        return effects.LowLifeNotFullLifeValue && !MonsterOnFullLife(monster)
            || effects.LowLifeVulnerabilityValue
                && (effects[Stat.CursedByVulnerability] != 0 || effects[Stat.YouAreCursedWithVulnerability] != 0);
    }

    internal static bool MonsterOnFullLife(SpawnedMonster monster) =>
        !monster.Dead && MonsterLifeIsFull(monster, monster.Life);

    internal static bool MonsterLifeIsFull(SpawnedMonster monster, uint life)
    {
        if (life == 0 || monster.MaxLife == 0) return false;
        if (life >= monster.MaxLife) return true;
        var effects = monster.Effects;
        return effects.FullLifeOverridePossibleValue && CountsAsFullLife(life, monster.MaxLife, effects.Stats);
    }
    // Monster-domain Mods.dat rows, their names and effects; loaded with the first magic or rare monster.
    public static MonsterModCatalog MonsterModRolls = default!;

    // Per instance, the mods its magic monsters share: "all monsters in an instance that are the same or very similar
    // will have the same magic monster modifier" (3.19.0 patch notes). Very similar: the same name (The Coast's
    // Drowned are several MonsterVarieties rows), as long as the affix can roll on it (MonsterModCatalog.SharedMagic).
    public static readonly Store<InstanceState, Dictionary<string, MonsterModSet>> MagicModsOf = new();

    /// <summary>The mods a new monster gets: <paramref name="kept"/> (a monster of a kept instance, a /mob_mods
    /// choice) when it has any, else freshly rolled for its rarity. Area packs pass <paramref name="alone"/> false;
    /// their magic monsters share one roll per monster name in the instance.</summary>
    public static MonsterModSet MonsterModsFor(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterRarity rarity,
        MonsterModSet? kept, bool alone) =>
        MonsterModsFor(player, variety, level, rarity, kept, alone, extraMagicMods: 0);

    /// <summary>Overload allowing an area/cell to grant additional modifiers to magic monsters
    /// (<c>map_magic_monster_num_additional_modifiers</c>).</summary>
    public static MonsterModSet MonsterModsFor(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterRarity rarity,
        MonsterModSet? kept, bool alone, int extraMagicMods) =>
        MonsterModsFor(player, variety, level, rarity, kept, alone, extraMagicMods, extraRareMods: 0);

    public static MonsterModSet MonsterModsFor(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterRarity rarity,
        MonsterModSet? kept, bool alone, int extraMagicMods, int extraRareMods) =>
        MonsterModsFor(player, variety, level, rarity, kept, alone, extraMagicMods, extraRareMods, spawnTag: null);

    /// <summary>Overload for a spawn that adds a tag to the monster's tags, such as an essence's monster.</summary>
    public static MonsterModSet MonsterModsFor(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterRarity rarity,
        MonsterModSet? kept, bool alone, int extraMagicMods, int extraRareMods, string? spawnTag)
    {
        if (kept is { Mods.Count: > 0 } or { ShrineBuffRows: not null }
            || kept is not null && rarity == MonsterRarity.Normal) return kept;
        var rolls = MonsterModRolls;
        spawnTag ??= MonsterSpawnTag(player, variety);
        int magicExtra = rarity == MonsterRarity.Magic
            ? Math.Max(0, extraMagicMods + (MapModsOf(player)?.Get(Stat.MapMagicMonsterNumAdditionalModifiers) ?? 0))
            : 0;
        // map_rare_monster_num_additional_modifiers: rare monsters roll that many more affixes (within their prefix/suffix caps).
        long rareExtra = rarity == MonsterRarity.Rare
            ? (long)extraRareMods + (MapModsOf(player)?.Get(Stat.MapRareMonsterNumAdditionalModifiers) ?? 0)
            : 0;
        if (rareExtra > 0)
        {
            var rng = AreaRng(player);
            int count = ActorScale.Saturate(MonsterModCatalog.AffixCount(rarity, level, rng) + rareExtra);
            return rolls.Roll(variety, level, rarity, rng, alone, count, forced: null, spawnTag);
        }
        if (rarity != MonsterRarity.Magic)
            return rolls.Roll(variety, level, rarity, AreaRng(player), alone, count: null, forced: null, spawnTag);
        if (magicExtra == 0)
        {
            if (alone) return rolls.Roll(variety, level, rarity, AreaRng(player), alone,
                count: null, forced: null, spawnTag);
            var shared = MagicModsOf.GetValue(player.Instance, _ => []);
            lock (shared) return rolls.SharedMagic(shared, variety, level, AreaRng(player), spawnTag);
        }
        int want = 1 + magicExtra;
        if (alone) return RollMagicWithExtra(rolls, variety, level, want, alone: true, AreaRng(player), spawnTag);
        var sharedExtra = MagicModsOf.GetValue(player.Instance, _ => []);
        string key = $"{variety.Name}|+{magicExtra}|{spawnTag ?? ""}";
        lock (sharedExtra)
        {
            var tags = rolls.TagsOf(variety, MonsterRarity.Magic, alone: false).ToHashSet();
            if (spawnTag is { } tag) tags.Add(tag);
            bool Fits(MonsterModSet s) => s.Affixes.All(a => rolls.Mods.ByHash(a.Hash) is { } m && m.Level <= level && m.WeightFor(tags) > 0);
            if (sharedExtra.TryGetValue(key, out var existing) && Fits(existing)) return existing;
            string scopedKey = key + "|" + string.Join(",", tags.Order(StringComparer.Ordinal));
            if (!sharedExtra.TryGetValue(scopedKey, out existing))
                sharedExtra[scopedKey] = existing = RollMagicWithExtra(rolls, variety, level, want,
                    alone: false, AreaRng(player), spawnTag);
            sharedExtra.TryAdd(key, existing);
            return existing;
        }
    }

    static HashSet<int> LegionVarietyRows = [];

    /// <summary>The tag an area or encounter adds to its monsters' spawn tags: a LegionMonsterVarieties monster is a
    /// legion_monster (the Faridun soldiers' rows lack the tag), every monster of the Azurite Mine a delve_monster,
    /// every Abyss monster an abyss_monster. An imprisoned essence monster's essence_monster is passed by
    /// its caller.</summary>
    internal static string? MonsterSpawnTag(Player player, MonsterCatalog.Variety variety) =>
        LegionVarietyRows.Contains(variety.Row) ? "legion_monster"
        : player.Layout.Id == "Delve_Main" ? "delve_monster"
        : variety.BaseType.StartsWith("Metadata/Monsters/LeagueAbyss", StringComparison.Ordinal) ? "abyss_monster"
        : null;

    static MonsterModSet RollMagicWithExtra(MonsterModCatalog rolls, MonsterCatalog.Variety variety, int level,
        int want, bool alone,
        Random rng, string? spawnTag = null)
    {
        var set = rolls.Roll(variety, level, MonsterRarity.Magic, rng, alone, count: want, forced: null, spawnTag);
        var currentAffixes = set.Affixes.ToList();
        if (currentAffixes.Count >= want) return set;
        // Rarity.dat caps magic prefix+suffix at 1+1=2; when a map/cell grants +2 additional magic mods (want=3),
        // draw remaining distinct-family mods from the monster's pool so all requested affixes apply.
        var tags = rolls.TagsOf(variety, MonsterRarity.Magic, alone).ToHashSet();
        if (spawnTag is { } tag) tags.Add(tag);
        var pool = rolls.Pool(tags, level, rolls.RollUnsupported);
        var chosen = currentAffixes.Select(a => rolls.Mods.ByHash(a.Hash)).OfType<ModCatalog.Mod>().ToList();
        var all = set.Mods.ToList();
        while (chosen.Count < want)
        {
            var allowed = pool.Where(p => !chosen.Any(c => c.Hash == p.Mod.Hash || c.Families.Intersect(p.Mod.Families).Any())).ToList();
            if (allowed.Count == 0) break;
            long total = allowed.Sum(p => (long)p.Weight);
            if (total <= 0) break;
            long pick = rng.NextInt64(total);
            var picked = allowed[^1].Mod;
            foreach (var (mod, weight) in allowed)
            {
                if (pick < weight) { picked = mod; break; }
                pick -= weight;
            }
            chosen.Add(picked);
            all.Add(picked.Roll(ModSection.Explicit, rng));
        }
        return rolls.Create(all, set.NameWords, MonsterRarity.Magic, level);
    }

    /// <summary>The stats the client needs for the mods (it applies no modifier of its own to a monster, 14 §2): the
    /// rarity's life stats and the final maximum_life its life bars read, movement_velocity_+% for its walk (the server
    /// walks it at the same speed), actor_scale_+% for its size and life_regeneration_rate_per_minute_%.</summary>
    public static IEnumerable<(uint Key, int Value)> MonsterModClientStats(MonsterModEffects e, uint maxLife, int baseLife)
    {
        if (e[Stat.MonsterLifePlusPctFinalFromRarity] is int rarity and not 0) yield return (Stat.MonsterLifePlusPctFinalFromRarity, rarity);
        if (e[MonsterModCatalog.RarityTableLifeStat] is int table and not 0 && MonsterModCatalog.RarityTableLifeStat is var tk)
            yield return (tk, table);
        if (maxLife != baseLife) yield return (Stat.MaximumLife, (int)maxLife);
        if (MonsterClientMovementPct(e, e.MovementPct) is int move and not 0)
            yield return (Stat.MovementVelocityPlusPct, move);
        if (e.ActorScalePct != 0 && Stat.ActorScalePlusPct is var scale) yield return (scale, e.ActorScalePct);
        if (e[Stat.LifeRegenerationRatePerMinutePct] is int regen and not 0 && Stat.LifeRegenerationRatePerMinutePct is var rk)
            yield return (rk, regen);
    }

    // The client walks the entity from one published modifier. Keep the skill's more multiplier
    // separate from increased movement in the simulation and combine them only at publication.
    static int MonsterClientMovementPct(MonsterModEffects effects, int increased)
    {
        if (effects[Stat.MovementSpeedIsPctOfBase] is > 0 and var fixedMovement) return fixedMovement - 100;
        int more = effects[Stat.ActiveSkillMinionMovementVelocityPlusPctFinal];
        if (more == 0) return increased;
        double combined = (100d + increased) * Math.Max(0, 1 + more / 100d) - 100;
        return ActorScale.Saturate((long)Math.Round(combined, MidpointRounding.AwayFromZero));
    }

    /// <summary>The monster's own part of its hit on the player, after the roll and before the player's defences: its
    /// critical strike (base 5% for attacks or skill SpellCritChance, scaled by critical_strike_chance_+% and power
    /// charges; × Monster.ot's 130% multiplier less the player's <paramref name="selfCriticalReduction"/>), Frenzy
    /// charge more damage (+4% per charge), and Executioner's missing-life scaling. Call in the area's frame.</summary>
    public static DamagePacket MonsterModHit(SpawnedMonster m, DamagePacket rolled, uint playerLife, uint playerMaxLife, Random random,
        out bool critical, Func<int>? selfCriticalReduction = null, double now = double.NaN, bool cannotCrit = false,
        int additionalCritical = 0, Func<int>? extraCriticalMultiplier = null, int baseCritPermyriad = -1) =>
        MonsterModHitAgainstTarget(m, rolled, playerLife, playerMaxLife, random, out critical, selfCriticalReduction, now,
            cannotCrit, additionalCritical, extraCriticalMultiplier, baseCritPermyriad, increasedCriticalAgainstTarget: 0, damageSuppressed: MonsterDamageSuppressed(m, now));

    static DamagePacket RollHitAgainstAlly(Player player, SpawnedMonster source, MonsterAttack attack, SpawnedMonster target,
        Random random, double now, GolemState.Golem? minion = null)
    {
        var effects = target.Effects;
        long extra = effects[Stat.BaseEnemyExtraDamageRolls];
        if (effects[Stat.EnemyExtraDamageRollsWhenOnFullLife] is int full and not 0 && MonsterOnFullLife(target))
            extra += full;
        if (effects[Stat.EnemyExtraDamageRollsWhenOnLowLife] is int low and not 0 && MonsterOnLowLife(target))
            extra += low;
        if (effects[Stat.CursedByVulnerability] != 0 || effects[Stat.YouAreCursedWithVulnerability] != 0)
            extra += effects[Stat.EnemyExtraDamageRollsWhileAffectedByVulnerability];
        long lightning = effects[Stat.EnemiesExtraDamageRollsWithLightningDamage];
        if (effects[Stat.EnemiesExtraDamageRollsWithLightningDamageWhileYouAreShocked] is int shocked and not 0
            && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0)
            lightning += shocked;
        var rolls = new HitRollModifiers(EnemyDamageExtraRolls: ActorScale.Saturate(extra))
        {
            EnemyPhysicalExtraRolls = effects[Stat.EnemiesExtraDamageRollsWithPhysicalDamage],
        };
        var hit = MonsterTemporaryHit(source, attack, random, nearbyStats: null,
            altarAura: EldritchAltarAuraStats(player, source, PlayerStatValues(player), now));
        hit = EnemySigilBonus(player, source, hit, now);
        if (!attack.Spell && !attack.Secondary && !attack.Damage.IsZero)
            hit = WithMercenaryRallyingDamage(player.Area, source, hit, now);
        hit = ApplyEnemyAttackResources(player.Area, source.ObjectId, source, attack, hit, now);
        int frenzy = effects[Stat.FromSelfMaximumAddedColdDamageTakenPerFrenzyCharge] <= 0 ? 0
            : minion is null ? MonsterEffectiveCharges(target, ChargeType.Frenzy)
            : MinionEffectiveCharges(minion, minion.Player, effects.Stats, ChargeType.Frenzy);
        hit = ApplyIncomingDamageMods(hit, effects.Stats, !attack.Spell && !attack.Secondary, player, frenzy);
        double more = MonsterOutgoingDamageMoreFactor(player, source);
        if (more != 1) hit = hit.Scale(more);
        return RollModifiedMonsterHit(hit, random, rolls,
            ActorScale.Saturate(lightning), BoneFeederHitUnlucky(source, now));
    }

    static DamagePacket MonsterHitAgainstAlly(Player player, SpawnedMonster source, MonsterAttack attack,
        SpawnedMonster target, int hitChance, DamagePacket rolled, Random random, double now, Func<int> criticalReduction, out bool critical)
    {
        var effects = target.Effects;
        long increased = (long)effects[Stat.BaseEnemyCriticalStrikeChancePlusPctAgainstSelf]
            + 20L * effects[Stat.EnemyCriticalStrikeChancePlusPctAgainstSelf20TimesValue]
            + attack.ProjectileFormCriticalIncreasePct
            + BlindedEnemyModifier(player, source, now, Stat.EnemiesYouBlindHaveCriticalStrikeChancePlusPct, reduction: true);
        if (attack.Spell && !attack.Secondary) increased += source.Effects[Stat.SpellCriticalStrikeChancePlusPct];
        int added = ActorScale.Saturate((long)BrittleCriticalChance(target, now)
            + (attack.Secondary ? 0 : effects[Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf]));
        return MonsterModHitAgainstTarget(source, rolled, target.Life, target.MaxLife, random, out critical,
            criticalReduction, now, effects.CannotBeCrit || MonsterAttackCannotCrit(player, source, attack),
            added, () => EnemyAuraStatLocked(player, source, player.Walk.Position(now), now, Stat.BaseCriticalStrikeMultiplierPlus),
            MonsterAttackCriticalBase(player, source, attack, now), ActorScale.Saturate(increased),
            MonsterDamageSuppressed(source, now), forceCritical: !attack.Secondary && effects[Stat.AlwaysTakeCriticalStrikes] != 0,
            criticalHitChance: hitChance);
    }

    static DamagePacket MonsterModHitAgainstTarget(SpawnedMonster m, DamagePacket rolled, uint playerLife, uint playerMaxLife,
        Random random, out bool critical, Func<int>? selfCriticalReduction, double now, bool cannotCrit, int additionalCritical,
        Func<int>? extraCriticalMultiplier, int baseCritPermyriad, int increasedCriticalAgainstTarget, bool damageSuppressed, bool forceCritical = false,
        MonsterModEffects? hitEffects = null, double criticalMore = 1, int criticalHitChance = 100,
        bool overrideBaseCritAsFinal = false)
    {
        var e = hitEffects ?? m.Effects;
        // additionalCritical: the target's Brittle (PlayerBrittleCriticalChance), in hundredths as the mods' chance.
        int basePermyriad = baseCritPermyriad >= 0 ? baseCritPermyriad : MonsterBaseCritChancePermyriad;
        int fullLifeCrit = playerMaxLife > 0 && playerLife >= playerMaxLife
            ? e[Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct] : 0;
        int baseCrit = overrideBaseCritAsFinal
            ? (e[Stat.AlwaysCrit] > 0 ? 10_000 : Math.Clamp(basePermyriad, 0, 10_000))
            : e.CriticalChanceWith(basePermyriad,
                ActorScale.Saturate((long)increasedCriticalAgainstTarget + fullLifeCrit));
        if (!overrideBaseCritAsFinal && criticalMore != 1 && e[Stat.AlwaysCrit] <= 0)
            baseCrit = (int)Math.Clamp(Math.Round(baseCrit * criticalMore), 0, 10_000);
        int chance = ActorScale.Saturate((long)baseCrit + additionalCritical);
        if (m.CoveredInFrostUntil > now)
            chance = ActorScale.Saturate(chance * (100L + CoveredInFrostCriticalPct) / 100);
        critical = !cannotCrit && !MaimPreventsCritical(m, now)
            && !TargetStateSnapshot.HasPlayerAura(m, GarbCriticalBuff)
            && !(m.HasCurses && m.Curses.PreventsCritical(now))
            && (forceCritical || chance > 0 && random.Next(10_000) < chance)
            && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(criticalHitChance, random);
        if (damageSuppressed) return DamagePacket.Empty;
        // Excommunicate Support: an excommunicated enemy cannot deal chaos damage.
        if (m.ExcommunicatedUntil > now && !rolled[DamageType.Chaos].IsZero)
            rolled = rolled.Select(static (type, range) => type == DamageType.Chaos ? default : range);
        double factor = critical
            ? MonsterCriticalDamageFactor(e, selfCriticalReduction?.Invoke() ?? 0, extraCriticalMultiplier?.Invoke() ?? 0) : 1;
        factor *= MonsterFrenzyDamageFactor(m) * DamageFactor(e[Stat.ActiveSkillMinionDamagePlusPctFinal]) * IntimidateOutgoingFactor(m, now);
        if (now < m.DebilitatedUntil) factor *= 1 + DebilitateDamagePct / 100d;
        factor *= 1 - MistyReflectionDamageTaken(m, now) / 100d;
        factor *= Math.Max(0, 1 + e[m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            ? Stat.EnfeebleDamagePlusPctVsRareOrUniqueFinal : Stat.EnfeebleDamagePlusPctFinal] / 100.0);
        int executioner = e.ExecutionerPct(playerLife, playerMaxLife);
        int spiderDamage = m.SpiderWebs.Damage(now) - MaledictionPct(m, now);
        int lowLife = MonsterOnLowLife(m) ? e[Stat.DamagePlusPctWhenOnLowLife] : 0;
        if (executioner > 0 || spiderDamage != 0 || lowLife != 0)
        {
            int increased = e[Stat.DamagePlusPct] + e[MonsterModEffects.FightDamagePlusPct] +
                e[Stat.PhysicalDamagePlusPct];
            factor *= 100d + increased > 0 ? Math.Max(0, 100d + increased + executioner + spiderDamage + lowLife) / (100d + increased) : 0;
        }
        return factor == 1 ? rolled : rolled.Scale(factor);
    }

    static double MonsterCriticalDamageFactor(MonsterModEffects effects, int reduction, int additionalMultiplier = 0)
    {
        double extra = effects[Stat.CriticalStrikeMultiplierIs300] != 0 ? 200
            : Math.Max(0L, MonsterModEffects.CriticalMultiplier - 100L
                + effects[Stat.BaseCriticalStrikeMultiplierPlus] + additionalMultiplier);
        return 1 + extra * (100d - Math.Min(reduction, 100)) / 10_000d;
    }

    static bool MonsterAttackCannotCrit(Player player, SpawnedMonster source, MonsterAttack attack) =>
        VaalOversoul.CannotCrit(source, attack)
        || source.Effects[Stat.GlobalCannotCrit] != 0
        || attack.Effect is int effect
            && NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), effect, source.Level), Stat.GlobalCannotCrit) != 0;

    internal static double MonsterSpellReachFactor(MonsterModEffects effects) =>
        Math.Max(.2, 1 + effects[Stat.SpellMaximumActionDistancePlusPct] / 100d);

    /// <summary>
    /// The damage a hit of the player deals to a monster, rolled: each type less the resistance the monster's mods give
    /// (capped at Monster.ot's 75%), the physical part less its physical damage reduction, then its damage taken
    /// (Berserking's reduction, Spell Resistant's less spell damage). Blocking is rolled before (<see cref="MonsterBlocks"/>).
    /// Base and mod resistance compose before the cap; penetration subtracts once after that cap.
    /// </summary>
    public static int MonsterTakes(SpawnedMonster m, DamagePacket hit, Random random, bool spell,
        Penetration.PerType pen = default, double now = double.NaN)
    {
        var roll = default(HitRollModifiers).Against(m, now);
        bool? suppressed = CaptureMonsterSuppressionRoll(m, spell, false, random, ref roll);
        var rolled = roll.ApplyDamageMultiplier(hit.Roll(random, roll.DamageExtraRolls), random);
        return MonsterTakesMitigatedCoreWithTaken(m, MitigateMonsterHit(m, rolled, now, pen), spell, now, 0, false, random,
            wantTaken: false, suppressed: suppressed).Damage;
    }

    static bool? CaptureMonsterSuppressionRoll(SpawnedMonster target, bool spell, bool cannotSuppress, Random random,
        ref HitRollModifiers roll)
    {
        if (!spell || cannotSuppress || target.Effects[Stat.DamageTakenFromSuppressedHitsIsUnlucky] == 0)
            return null;

        int chance = target.Effects.BaseSpellSuppressionPct;
        bool suppressed = chance > 0 && GameServer.Core.World.RandomRolls.Chance(chance, 100, random);
        if (suppressed && roll.DamageExtraRolls >= 0)
            roll = roll with { DamageExtraRolls = roll.DamageExtraRolls - 1 };
        return suppressed;
    }

    static bool MonsterResistanceIsZero(MonsterModEffects effects, DamageType type) => MonsterResistanceIsZero(Derived(effects), type);

    static bool MonsterResistanceIsZero(MonsterDefenseDerived derived, DamageType type) => type switch
    {
        DamageType.Fire => derived.ZeroFireRes,
        DamageType.Cold => derived.ZeroColdRes,
        DamageType.Lightning => derived.ZeroLightningRes,
        DamageType.Chaos => derived.ZeroChaosRes,
        _ => false,
    };

    static int ScaleMonsterResistance(MonsterModEffects effects, DamageType type, int total, int eye = 0) =>
        ScaleMonsterResistance(Derived(effects), type, total, eye);

    static int ScaleMonsterResistance(MonsterDefenseDerived derived, DamageType type, int total, int eye = 0)
    {
        int resistancePct = type switch
        {
            DamageType.Fire => derived.ScaleResFire,
            DamageType.Cold => derived.ScaleResCold,
            DamageType.Lightning => derived.ScaleResLightning,
            DamageType.Chaos => derived.ScaleResChaos,
            _ => 0,
        };
        resistancePct = ActorScale.Saturate((long)resistancePct + eye);
        if (resistancePct != 0)
            total = (int)Math.Clamp((decimal)total * Math.Max(0L, 100L + resistancePct) / 100m, int.MinValue, int.MaxValue);
        return total;
    }

    /// <summary>A monster's resistance to one type of the player's hit: base and mod resistance compose before
    /// Monster.ot's 75% cap; penetration subtracts once after that cap, the cold one against a chilled monster at
    /// <paramref name="now"/> too (without a time it is not chilled).</summary>
    public static DamageModel.ResistanceValue MonsterHitResistance(SpawnedMonster m, DamageType type,
        Penetration.PerType pen, double now = double.NaN) =>
        MonsterResistance(m, type, pen, now, overTime: false);

    static int MonsterMaximumResistance(SpawnedMonster m, DamageType type, MonsterDefenseDerived derived, MonsterModEffects e)
    {
        long bonus = type switch
        {
            DamageType.Fire => derived.MaxResFire,
            DamageType.Cold => derived.MaxResCold,
            DamageType.Lightning => derived.MaxResLightning,
            DamageType.Chaos => derived.MaxResChaos,
            _ => 0,
        };
        if (derived.EmptyEnduranceMaxRes != 0 && MonsterEffectiveCharges(m, ChargeType.Endurance) == 0)
            bonus += derived.EmptyEnduranceMaxRes;
        return e.MaximumResistance(type, bonus);
    }

    static DamageModel.ResistanceValue MonsterResistance(SpawnedMonster m, DamageType type,
        Penetration.PerType pen, double now, bool overTime)
    {
        int penetration = m.Effects.PreventsPenetration(type) ? 0 : pen.Of(type)
            + (type == DamageType.Cold && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0 ? pen.ColdVsChilled : 0);
        var resistance = HitMitigation.Resistance(Monsters, m.Variety, m.Level, type);
        var e = m.Effects;
        var derived = Derived(e);
        int maximum = MonsterMaximumResistance(m, type, derived, e);
        if (type == DamageType.Lightning && derived.LightningResIgnored)
            return new(0, maximum, 0);
        if ((type == DamageType.Chaos && m.HasSourceValues && m.SourceValues(OriginalSinZeroChaosResistance).Any())
            || (m.ZeroElementalResistanceUntil is { } zeroResistance && DamageTypes.IsElemental(type)
                && zeroResistance[(int)type] > now)
            || MonsterResistanceIsZero(derived, type))
        {
            return resistance with
            {
                Value = 0,
                Maximum = maximum,
                Penetration = penetration,
            };
        }
        // Multiple sources (including Doryani's Prototype) use the lowest active resistance.
        if ((type == DamageType.Lightning && m.HasSourceValues) || derived.SharedResistance)
        {
            int? lowest = null;
            if (type == DamageType.Lightning && m.HasSourceValues)
                foreach (var (_, encoded) in m.SourceValues(LightningResistEqualsYours))
                {
                    int v = encoded - DoryaniResistOffset;
                    if (lowest is null || v < lowest.Value) lowest = v;
                }
            if (derived.SharedResistance)
                foreach (var grant in m.TemporaryStats.Values)
                    if (grant is SharedResistance shared && shared.For(type) is int value
                        && (lowest is null || value < lowest.Value)) lowest = value;
            if (lowest is int ownResist)
                return resistance with
                {
                    Value = ownResist,
                    Maximum = maximum,
                    Penetration = penetration,
                };
        }
        int fixedValue = type switch
        {
            DamageType.Fire => derived.FixedResFire,
            DamageType.Cold => derived.FixedResCold,
            DamageType.Lightning => derived.FixedResLightning,
            _ => 0,
        };
        if (fixedValue != 0) return new(fixedValue, maximum, penetration);

        // Add conditional points to uncapped resistance before scaling it. Penetration is hit-only.
        long conditional = 0;
        if (type == DamageType.Fire && derived.FireResLowLife != 0 && MonsterOnLowLife(m)) conditional += derived.FireResLowLife;
        if (type == DamageType.Chaos)
        {
            if (derived.ChaosResLowLife != 0 && MonsterOnLowLife(m)) conditional += derived.ChaosResLowLife;
            if (derived.ChaosResStationary != 0 && !(overTime ? MovingDuringDot(m, now) : m.Walk.Moving(now)))
                conditional += derived.ChaosResStationary;
            if (overTime) conditional += derived.ChaosResOverTime;
        }
        int tyrant = 0;
        if (type != DamageType.Physical && m.HasSourceValues)
            foreach (var (_, value) in m.SourceValues(TyrantCrownResistance)) tyrant = Math.Min(tyrant, value);
        int baseResist = type switch
        {
            DamageType.Fire => derived.ResFire,
            DamageType.Cold => derived.ResCold,
            DamageType.Lightning => derived.ResLightning,
            DamageType.Chaos => derived.ResChaos,
            _ => 0,
        };
        int total = ActorScale.Saturate(conditional + resistance.Value + baseResist + MonsterExposure(m, type, now) + tyrant
            + ScorchedResistance(m, type, now)
            + (DamageTypes.IsElemental(type) ? IgnitedOrChilledResistancePct(m, now) : 0)
            + (type == DamageType.Chaos ? PoisonedChaosResistancePct(m, now) + VoidGazeChaosResistancePct(m, now) : 0)
            + (type == DamageType.Physical ? 0 : m.SpiderWebs.Resistance(now)
                + (overTime || m.Withered.Count > 0 || AnyToxicVines ? ActiveWitherResistances(m, now) : 0)));
        int eye = 0;
        if (type is DamageType.Fire or DamageType.Cold)
        {
            if (derived.EyeOfMalice)
                foreach (var grant in m.TemporaryStats.Values)
                    eye = Math.Max(eye, grant.GetValueOrDefault(EyeOfMaliceMarker));
            if (m.HasSourceValues)
                foreach (var (_, percent) in m.SourceValues(EyeOfMaliceResistance)) eye = Math.Max(eye, percent);
        }
        total = ScaleMonsterResistance(derived, type, total, eye);
        if (type == DamageType.Chaos && derived.ChaosResDoubled)
            total = ActorScale.Saturate(2L * total);
        return new(total, maximum, penetration);
    }

    readonly record struct ElementalHitResistanceSample(DamageModel.ResistanceValue Fire, DamageModel.ResistanceValue Cold,
        DamageModel.ResistanceValue Lightning, (DamageType Type, DamageModel.ResistanceValue Value)? Lowest = null)
    {
        public DamageModel.ResistanceValue Of(DamageType type) => type switch
        {
            DamageType.Fire => Fire,
            DamageType.Cold => Cold,
            _ => Lightning,
        };
    }

    static ElementalHitResistanceSample? ReadElementalHitResistances(
        SpawnedMonster target, DamagePacket packet, double now, Penetration.PerType pen,
        HitResistances.Strike strike, HitResistances.Mods mods)
    {
        if (!mods.ElementalUsesLowestResistance || packet[DamageType.Fire].IsZero && packet[DamageType.Cold].IsZero
            && packet[DamageType.Lightning].IsZero) return null;

        var sample = new ElementalHitResistanceSample(MonsterHitResistance(target, DamageType.Fire, pen, now),
            MonsterHitResistance(target, DamageType.Cold, pen, now), MonsterHitResistance(target, DamageType.Lightning, pen, now));
        (DamageType, DamageModel.ResistanceValue)? result = null;
        int lowest = int.MaxValue;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            if (!DamageTypes.IsElemental(type) || HitResistances.Ignores(type, strike, mods)) continue;
            var value = sample.Of(type);
            int capped = DamageModel.Capped(value.Value, value.Maximum);
            if (capped >= lowest) continue;
            result = (type, value);
            lowest = capped;
        }
        return sample with { Lowest = result };
    }

    static (DamageType Type, DamageModel.ResistanceValue Value) ElementalHitResistance(SpawnedMonster target,
        DamageType type, Penetration.PerType pen, double now, HitResistances.Strike strike, HitResistances.Mods mods,
        ElementalHitResistanceSample? elemental)
    {
        if (elemental is not { } sample || !DamageTypes.IsElemental(type))
            return (type, MonsterHitResistance(target, type, pen, now));
        var value = sample.Of(type);
        // Select from capped resistances before the hit's penetration, which then follows the selected resistance type.
        if (sample.Lowest is { } candidate && !HitResistances.Ignores(type, strike, mods)
            && DamageModel.Capped(candidate.Value.Value, candidate.Value.Maximum) < DamageModel.Capped(value.Value, value.Maximum))
            return candidate;
        return (type, value);
    }

    // Already rolled: no extra RNG or per-component rounding, including ordinary bow contact snapshots.
    public static int MonsterTakesRolled(SpawnedMonster m, DamagePacket rolled, bool spell, Penetration.PerType pen = default,
        double now = double.NaN, Random? random = null)
        => MonsterTakesMitigated(m, MitigateMonsterHit(m, rolled, now, pen), spell, now, random: random);

    /// <summary>
    /// The damage a resisted hit of the player deals to a monster: the physical part less its physical damage reduction,
    /// then its damage taken (Berserking's reduction, Spell Resistant's less spell damage, its shock and Glacial Wave's
    /// chill, the Intimidate or Unnerve on it at <paramref name="now"/>; without a time those do not count). Blocking is rolled before
    /// (<see cref="MonsterBlocks"/>).
    /// </summary>
    public static int MonsterTakesMitigated(SpawnedMonster m, DamagePacket mitigated, bool spell, double now = double.NaN,
        bool ignorePhysicalReduction = false, Random? random = null, int overwhelmPhysicalReduction = 0)
        => MonsterTakesMitigatedCore(m, mitigated, spell, now, 0, ignorePhysicalReduction, random,
            overwhelmPhysicalReduction: overwhelmPhysicalReduction);

    static int MonsterTakesMitigated(SpawnedMonster m, DamagePacket mitigated, bool spell, double now,
        int additionalElementalTakenPct, bool ignorePhysicalReduction = false, Random? random = null, bool secondary = false)
        => MonsterTakesMitigatedCore(m, mitigated, spell, now, 0, ignorePhysicalReduction, random, additionalElementalTakenPct,
            secondary: secondary);

    public static int MonsterTakesTrapOrMineHit(SpawnedMonster m, DamagePacket mitigated, bool spell, double now,
        Random? random = null, bool ignorePhysicalReduction = false)
        => MonsterTakesMitigatedCore(m, mitigated, spell, now, BearTrapDamageTaken(m, now), ignorePhysicalReduction, random);

    static int MonsterFlatReduction(SpawnedMonster m, double now, bool hit, bool minion = false) =>
        MonsterFlatReduction(m, now, hit, minion, Derived(m.Effects), m.Effects);

    static int MonsterFlatReduction(SpawnedMonster m, double now, bool hit, bool minion,
        MonsterDefenseDerived derived, MonsterModEffects e)
    {
        long flat = derived.PdrBase + derived.PdrNoPlayer;
        if (hit) flat += derived.PdrHits;
        if (derived.PdrLowLife != 0 && MonsterOnLowLife(m)) flat += derived.PdrLowLife;
        long stationary = (long)derived.PdrStationary + (minion ? derived.PdrMinionStationary : 0);
        flat += derived.PdrMoving == stationary || (hit ? m.Walk.Moving(now) : MovingDuringDot(m, now))
            ? derived.PdrMoving : stationary;
        return ActorScale.Saturate(Math.Max(0, flat) - CrushReduction(m, now));
    }

    static double MonsterPhysicalReduction(SpawnedMonster m, double physical, double now) =>
        HitMitigation.PhysicalReduction(Monsters, m, physical, MonsterFlatReduction(m, now, hit: true), MonsterArmourEnabled, now);

    static double MonsterPhysicalReduction(SpawnedMonster m, double physical, double now,
        MonsterDefenseDerived derived, MonsterModEffects e) =>
        HitMitigation.PhysicalReduction(Monsters, m, physical, MonsterFlatReduction(m, now, true, false, derived, e), MonsterArmourEnabled, now);

    static int MonsterOvercapAt(SpawnedMonster m, DamageType type, double now)
    {
        var resistance = MonsterHitResistance(m, type, default, now);
        return DamageModel.Overcap(resistance.Value, resistance.Maximum);
    }

    internal static int MonsterArmourAt(SpawnedMonster m, int basis, double now)
    {
        var e = m.Effects;
        if (e[Stat.NoPhysicalDamageReductionRating] != 0 || e[Stat.YouHaveNoArmourOrEnergyShield] != 0) return 0;
        bool moving = m.Walk.Moving(now);
        long flat = (long)m.MaxLife * e[Stat.MaximumLifePctToAddAsMaximumArmour] / 100
            + (moving ? e[Stat.GlobalPhysicalDamageReductionRatingWhileMoving] : e[Stat.ArmourWhileStationary]);
        long increased = moving ? 0 : e[Stat.ArmourPlusPctWhileStationary];
        if (MonsterOnLowLife(m)) increased += e[Stat.ArmourAndEvasionOnLowLifePlusPct];
        if (e[Stat.ArmourIncreasedByOvercappedFireResistance] != 0)
            increased += MonsterOvercapAt(m, DamageType.Fire, now);
        double More(uint stat) => Math.Max(0, 1 + e[stat] / 100d);
        double rating = e.Armour(basis, flat, increased) * More(Stat.ArmourPlusPctFinal)
            * More(Stat.BasaltFlaskArmourPlusPctFinal) * More(Stat.ArmourPlusPctFinalFromSeismicCryBuff);
        return AfterCorrosion(m, (int)Math.Min(int.MaxValue, Math.Round(rating)), 5000);
    }

    /// <summary>"Enemies with no Armour": the rating hits are mitigated with, after Corrosion and every modifier.</summary>
    internal static bool HasNoArmour(SpawnedMonster m, double now) =>
        MonsterArmourAt(m, Monsters?.BaseArmour(m.Variety, m.Level) ?? 0, now) <= 0;

    /// <summary>"Enemies with no Evasion Rating": the rating hits are checked against. With <paramref name="attacker"/>,
    /// what that player's own recent hits take from it counts too; a minion or an ally passes none.</summary>
    internal static bool HasNoEvasion(SpawnedMonster m, double now, Player? attacker = null) =>
        EnemyEvasionAt(m, m.Effects, Monsters?.BaseEvasion(m.Variety, m.Level) ?? 0, now, attacker) <= 0;

    static double PhysicalAfterReduction(double physical, double reduction, bool ignore, int overwhelm)
    {
        if (ignore && reduction > 0) reduction = 0;
        else if (overwhelm > 0 && reduction > 0) reduction = Math.Max(0, reduction - overwhelm);
        return physical * Math.Max(0, 1 - reduction / 100.0);
    }

    static int MonsterTakesMitigatedCore(SpawnedMonster m, DamagePacket mitigated, bool spell, double now,
        int additionalTakenPct, bool ignorePhysicalReduction, Random? random, int additionalElementalTakenPct = 0,
        int overwhelmPhysicalReduction = 0, double? physicalAfterReduction = null, bool cannotSuppress = false,
        bool secondary = false) =>
        MonsterTakesMitigatedCoreWithTaken(m, mitigated, spell, now, additionalTakenPct, ignorePhysicalReduction, random,
            additionalElementalTakenPct, overwhelmPhysicalReduction, physicalAfterReduction, cannotSuppress, false, secondary: secondary).Damage;

    static (int Damage, DamagePacket Taken) MonsterTakesMitigatedCoreWithTaken(SpawnedMonster m, DamagePacket mitigated,
        bool spell, double now, int additionalTakenPct, bool ignorePhysicalReduction, Random? random,
        int additionalElementalTakenPct = 0, int overwhelmPhysicalReduction = 0, double? physicalAfterReduction = null,
        bool cannotSuppress = false, bool wantTaken = true, bool? suppressed = null, bool secondary = false)
    {
        // The shrine aura's base_cannot_be_damaged (MonsterAuraEffect, temporary stats by name): the Divine shrine's
        // monsters cannot be damaged while it is unclaimed, as the row's own buff promises.
        var e = m.Effects;
        var derived = Derived(e);
        if (derived.BaseCannotBeDamaged) return (0, DamagePacket.Empty);
        var rules = new HitTakenRules(additionalTakenPct, additionalElementalTakenPct, ignorePhysicalReduction, overwhelmPhysicalReduction, secondary);
        var (damage, _, taken) = MonsterHitAmountsWithTaken(m, mitigated, spell, now, rules, physicalAfterReduction, derived, e, wantTaken);
        if (!cannotSuppress && spell && (suppressed ?? (e.BaseSpellSuppressionPct is int chance and > 0
            && GameServer.Core.World.RandomRolls.Chance(chance, 100, random ?? Random.Shared))))
        {
            int prevented = Math.Clamp(DamageModel.SpellSuppressionEffect + e[Stat.BaseSpellDamagePctSuppressed], 0, 100);
            damage *= (100 - prevented) / 100d;
        }
        return ((int)Math.Round(damage), taken);
    }

    internal readonly record struct HitTakenRules(int General, int Elemental, bool IgnorePhysicalReduction, int OverwhelmPhysicalReduction = 0, bool Secondary = false);

    /// <summary>Computes the explicit chaos-damage portion of <paramref name="finalDamage"/> (after crits, suppression,
    /// and global multipliers, before physical Impale reflection) so <see cref="AbsorbMonsterEnergyShieldLocked"/> lets
    /// chaos bypass monster Energy Shield without any mutable side-channel state.</summary>
    public static int MonsterHitChaosDamage(SpawnedMonster m, DamagePacket mitigated, bool spell, double now,
        int finalDamage, int additionalTakenPct = 0, bool ignorePhysicalReduction = false) =>
        MonsterHitChaosDamage(m, mitigated, spell, now, finalDamage, new HitTakenRules(additionalTakenPct, 0, ignorePhysicalReduction));

    static int MonsterHitChaosDamage(SpawnedMonster m, DamagePacket mitigated, bool spell, double now,
        int finalDamage, HitTakenRules rules)
    {
        var e = m.Effects;
        double rawChaos = e.IsImmuneTo(DamageType.Chaos) ? 0 : mitigated[DamageType.Chaos].Min;
        if (finalDamage <= 0 || rawChaos <= 0 || e.BaseCannotBeDamaged) return 0;
        var (totalTaken, chaosTaken) = MonsterHitAmounts(m, mitigated, spell, now, rules);
        if (totalTaken <= 0) return 0;
        return Math.Clamp((int)Math.Round(finalDamage * Math.Clamp(chaosTaken / totalTaken, 0.0, 1.0)), 0, finalDamage);
    }

    // Keep the unrounded hit, its shield bypass share and its component ranges on the same per-type rules.
    // Impales supply their own physical amount after each stack's independent overwhelm/ignore roll.
    static (double Total, double Chaos) MonsterHitAmounts(SpawnedMonster m, DamagePacket packet, bool spell,
        double now, HitTakenRules rules, double? physicalAfterReduction = null)
    {
        var e = m.Effects;
        var (total, chaos, _) = MonsterHitAmountsWithTaken(m, packet, spell, now, rules, physicalAfterReduction,
            Derived(e), e, wantTaken: false);
        return (total, chaos);
    }

    static (double Total, double Chaos, DamagePacket Taken) MonsterHitAmountsWithTaken(SpawnedMonster m, DamagePacket packet,
        bool spell, double now, HitTakenRules rules, double? physicalAfterReduction, MonsterDefenseDerived derived,
        MonsterModEffects e, bool wantTaken)
    {
        int mine = StormblastDamageTaken(m, now);
        double total = 0, chaos = 0;
        Span<DamageRange> ranges = stackalloc DamageRange[5];
        bool any = false;
        for (var type = DamageType.Physical; type <= DamageType.Chaos; type++)
        {
            var range = packet[type];
            double min = range.Min;
            if (min <= 0 || e.IsImmuneTo(type)) { if (wantTaken) ranges[(int)type] = default; continue; }
            double reduction = 1;
            if (type == DamageType.Physical && physicalAfterReduction is null)
                reduction = PhysicalHitReductionFactor(m, min, now, rules, derived, e);
            double hitFactor = MonsterHitFactor(m, type, spell, now, rules, mine, derived, e);
            double amount = physicalAfterReduction ?? min * reduction;
            amount *= hitFactor;
            total += amount;
            if (type == DamageType.Chaos) chaos = amount;
            if (wantTaken)
            {
                double takenFactor = type == DamageType.Physical ? hitFactor * reduction : hitFactor;
                ranges[(int)type] = range.Scale(takenFactor);
                any = true;
            }
        }
        var taken = DamagePacket.Empty;
        if (wantTaken)
        {
            var pendingChaos = packet.PendingChaosGain;
            var pendingChaosChanged = default(DamageRange);
            if (!pendingChaos.IsZero && !e.IsImmuneTo(DamageType.Chaos))
            {
                pendingChaosChanged = pendingChaos.Scale(MonsterHitFactor(m, DamageType.Chaos, spell, now, rules, mine, derived, e));
                any = true;
            }
            taken = any ? packet.SelectRanges(ranges, pendingChaosChanged) : packet.PendingChaosGain.IsZero ? DamagePacket.Empty : packet;
        }
        return (total, chaos, taken);
    }

    static double PhysicalHitReductionFactor(SpawnedMonster m, double physical, double now, HitTakenRules rules) =>
        PhysicalHitReductionFactor(m, physical, now, rules, Derived(m.Effects), m.Effects);

    static double PhysicalHitReductionFactor(SpawnedMonster m, double physical, double now, HitTakenRules rules,
        MonsterDefenseDerived derived, MonsterModEffects e) =>
        PhysicalAfterReduction(1, MonsterPhysicalReduction(m, physical, now, derived, e),
            rules.IgnorePhysicalReduction || e[Stat.NoPhysicalDamageReduction] != 0, rules.OverwhelmPhysicalReduction);

    static double MonsterTypedFinal(SpawnedMonster m, DamageType type, double now) =>
        MonsterTypedFinal(m, type, now, Derived(m.Effects));

    static double MonsterTypedFinal(SpawnedMonster m, DamageType type, double now, MonsterDefenseDerived derived) =>
        (DamageTypes.IsElemental(type) ? MonsterElementalReductionFactor(m, now, derived) : 1)
        * derived.FinalTaken[(int)type];

    static double MonsterHitFactor(SpawnedMonster m, DamageType type, bool spell, double now, HitTakenRules rules, int mine,
        MonsterDefenseDerived derived, MonsterModEffects e)
    {
        bool elemental = DamageTypes.IsElemental(type);
        bool moving = m.Walk.Moving(now);
        double movingTaken = moving
            ? type switch
            {
                DamageType.Physical => derived.MovingPhysical,
                DamageType.Fire => derived.MovingFire,
                _ => 0,
            }
            : elemental ? derived.StationaryElemental : 0;
        double increased = (double)rules.General + derived.TakenFromHits + movingTaken;
        if (MonsterOnFullLife(m)) increased += derived.TakenOnFullLife;
        if (MonsterOnLowLife(m)) increased += derived.TakenOnLowLife;
        if (derived.UnaffectedByShock) increased -= m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
        double factor = MonsterTypedFinal(m, type, now, derived)
            * MonsterHitOnlyFactor(m, type, now, moving, derived);
        if (type == DamageType.Physical)
        {
            increased += (double)derived.PhysicalTakenPct + FortifyPhysicalTakenPct(m) + MaimedPhysicalTaken(m, now);
            var (pride, flesh) = PhysicalEnemyAuraTaken(m, now, hit: true);
            factor *= (1 + Math.Max(0, pride) / 100d) * (1 + Math.Max(0, flesh) / 100d);
        }
        else if (elemental)
        {
            increased += (double)rules.Elemental + derived.BaseElementalTakenWhenHit
                + ElementalHitTakenPercent(derived, m, type, now);
            if (type == DamageType.Cold) increased += m.Ailments.ColdDamageTakenFromChillPct(now);
        }
        else
        {
            increased += derived.ChaosTakenPct;
        }
        return factor * MonsterDamageTaken(m, spell, now, elemental, true, type == DamageType.Chaos,
            increased, false, null, mine, derived, e, secondary: rules.Secondary);
    }

    // Allies already applied elemental reduction alongside armour, before flat hit adjustments.
    static double AllyFinalHitFactor(SpawnedMonster m, DamageType type, double now)
    {
        var e = m.Effects;
        var derived = Derived(e);
        return derived.FinalTaken[(int)type] * MonsterHitOnlyFactor(m, type, now, m.Walk.Moving(now), derived);
    }

    static double MonsterHitOnlyFactor(SpawnedMonster m, DamageType type, double now, bool moving, MonsterDefenseDerived derived)
    {
        double result = derived.HitOnly[(int)type];
        if (type == DamageType.Physical && derived.ArcticPhysicalPct != 0 && !moving)
            result *= Math.Max(0, 1 + derived.ArcticPhysicalPct / 100.0);
        else if (type == DamageType.Fire && derived.ArcticFirePct != 0 && !moving)
            result *= Math.Max(0, 1 + derived.ArcticFirePct / 100.0);
        return result;
    }

    static int FortifyPhysicalTakenPct(SpawnedMonster monster) => monster.HasSourceValues
        ? monster.SourceValues(FortifyPhysicalTaken).Select(entry => entry.Value).DefaultIfEmpty(0).Max() : 0;

    static double ElementalHitTakenPercent(MonsterModEffects effects, SpawnedMonster m, DamageType type, double now) =>
        ElementalHitTakenPercent(Derived(effects), m, type, now);

    static double ElementalHitTakenPercent(MonsterDefenseDerived derived, SpawnedMonster m, DamageType type, double now) => type switch
    {
        DamageType.Fire => derived.FireTakenPct + CoveredInAshFireTaken(m, now),
        DamageType.Cold => derived.ColdTakenPct + (m.CoveredInFrostUntil > now ? CoveredInFrostColdTakenPct : 0),
        DamageType.Lightning => derived.LightningTakenPct + ChillingAreaLightningTaken(m, now),
        _ => 0,
    };

    public static DamagePacket MonsterTakenComponents(SpawnedMonster m, DamagePacket mitigated, bool spell,
        double now = double.NaN) => MonsterTakenComponents(m, mitigated, spell, now, default);

    static DamagePacket MonsterTakenComponents(SpawnedMonster m, DamagePacket mitigated, bool spell,
        double now, HitTakenRules rules, MonsterDefenseDerived? cachedDerived = null, MonsterModEffects? cachedEffects = null)
    {
        var effects = cachedEffects ?? m.Effects;
        var derived = cachedDerived ?? Derived(effects);
        if (derived.BaseCannotBeDamaged) return DamagePacket.Empty;
        int mine = StormblastDamageTaken(m, now);
        Span<DamageRange> ranges = stackalloc DamageRange[5];
        bool any = false;
        for (int i = 0; i < ranges.Length; i++)
        {
            var type = (DamageType)i;
            var range = mitigated[type];
            if (range.IsZero || effects.IsImmuneTo(type)) { ranges[i] = default; continue; }
            double factor = MonsterHitFactor(m, type, spell, now, rules, mine, derived, effects);
            if (type == DamageType.Physical) factor *= PhysicalHitReductionFactor(m, range.Min, now, rules, derived, effects);
            ranges[i] = range.Scale(factor);
            any = true;
        }
        var pendingChaos = mitigated.PendingChaosGain;
        var pendingChaosChanged = default(DamageRange);
        if (!pendingChaos.IsZero && !effects.IsImmuneTo(DamageType.Chaos))
        {
            pendingChaosChanged = pendingChaos.Scale(MonsterHitFactor(m, DamageType.Chaos, spell, now, rules, mine, derived, effects));
            any = true;
        }
        if (!any) return mitigated.PendingChaosGain.IsZero ? DamagePacket.Empty : mitigated;
        return mitigated.SelectRanges(ranges, pendingChaosChanged);
    }

    /// <summary>The player's base_self_critical_strike_multiplier_-% (critical strikes against them deal less extra damage).</summary>
    public static int SelfCriticalReduction(Player player) => SelfCriticalReduction(player, null, AreaTime(player));

    static int SelfCriticalReduction(Player player, SpawnedMonster? attacker, double now)
    {
        var stats = CharacterPlayerStats(player);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double rechargeAge = now - player.EnergyShield.LastRechargeStartedAt;
        // A player who cannot be critically struck also takes no extra damage from a crit a path rolled anyway.
        if (NoExtraDamageTakenFromCrit(Get)
            || Get(Stat.SelfTakeNoExtraDamageFromCriticalStrikesIfOnlyOneNearbyEnemy) != 0 && Get(Stat.NumberOfNearbyEnemies) == 1
            || Get(Stat.SelfTakeNoExtraDamageFromCriticalStrikesIfThereIsAtMost1RareOrUniqueEnemyNearby) != 0
                && AtMostOneRareEnemy(player, now)
            || Get(Stat.SelfTakeNoExtraDamageFromCriticalStrikesIfEnergyShieldRechargeStartedRecently) != 0
                && rechargeAge >= 0 && rechargeAge < RecentEvents.WindowSeconds
            || Get(Stat.SelfTakeNoExtraDamageFromCriticalStrikesIfHaveBeenCritRecently) != 0
                && player.LastCritTakenAt <= now && now - player.LastCritTakenAt < RecentEvents.WindowSeconds) return 100;
        if (Get(Stat.SelfTakeNoExtraDamageFromCriticalStrikesWhileAffectedByElusive) != 0
            && ElusiveFactor(player) > 0)
            return 100;
        int reduction = SelfCriticalReduction(Get);
        if (attacker is null) return reduction;
        long extra = 0;
        if (Get(Stat.ExtraDamageTakenFromCritPlusPctFromPoisonedEnemy) is int poisoned and not 0
            && attacker.Poisons.Stacks(now) > 0) extra += poisoned;
        // Curse Mastery: "You take 40% reduced Extra Damage from Critical Strikes by Cursed Enemies".
        if (Get(Stat.ExtraDamageTakenFromCritPlusPctFromCursedEnemy) is int cursed and not 0
            && attacker.HasCurses && attacker.Curses.HasActive(now)) extra += cursed;
        return extra != 0 ? ActorScale.Saturate(reduction - extra) : reduction;
    }

    static bool NoExtraDamageTakenFromCrit(Func<uint, int> get) =>
        get(Stat.SelfTakeNoExtraDamageFromCriticalStrikes) != 0 || get(Stat.VirtualSelfTakeNoExtraDamageFromCriticalStrikes) != 0
        || get(Stat.NeverTakeCriticalStrike) != 0;

    public static int SelfCriticalReduction(Func<uint, int> get) =>
        NoExtraDamageTakenFromCrit(get) ? 100
            : ActorScale.Saturate((long)get(Stat.BaseSelfCriticalStrikeMultiplierMinusPct)
                - (get(Stat.CurrentPowerCharges) == 0 ? get(Stat.ExtraDamageTakenFromCritWhileNoPowerChargesPlusPct) : 0));

    sealed class ChargeProjectileBlock { public double Until; }
    static readonly RuleTable<SpawnedMonster, ChargeProjectileBlock> ChargeProjectileBlocks = new();

    internal static void SetChargeProjectileBlock(SpawnedMonster monster, double until)
    {
        if (until <= 0) ChargeProjectileBlocks.Remove(monster);
        else ChargeProjectileBlocks.GetOrCreateValue(monster).Until = until;
    }

    /// <summary>Whether the monster blocks a hit of the player (Stalwart's / species monster_base_block_% for attacks,
    /// and species base_spell_block_% for spells). Rolled before damage; a block prevents impale and other offensive
    /// on-hit effects even when the defender takes a share of the damage. The skill's "reduced Enemy Block Chance" (Block Chance Reduction) applies
    /// to both attack and spell block, <see cref="Stat.GlobalReduceEnemyBlockPct"/> reduces attack block without
    /// double-counting shared dictionaries, and a blocked supported hit applies Overpowered.</summary>
    public static bool MonsterBlocks(SpawnedMonster m, Random random, bool spell, double now,
        IReadOnlyDictionary<uint, int>? skill = null, IReadOnlyDictionary<uint, int>? attacker = null, uint playerId = 0) =>
        MonsterBlocks(m, random, spell, now, skill, attacker, projectile: false, playerId: playerId);

    public static bool MonsterBlocks(SpawnedMonster m, Random random, bool spell, double now,
        IReadOnlyDictionary<uint, int>? skill, IReadOnlyDictionary<uint, int>? attacker, uint playerId,
        SkillCatalog.Unarmed? weapon = null, string? weaponClass = null, IReadOnlyDictionary<uint, int>? weaponLocal = null) =>
        MonsterBlocks(m, random, spell, now, skill, attacker, projectile: false, playerId: playerId, weapon: weapon,
            weaponClass: weaponClass, weaponLocal: weaponLocal);

    static bool MonsterBlocks(SpawnedMonster m, Random random, bool spell, double now,
        IReadOnlyDictionary<uint, int>? skill, IReadOnlyDictionary<uint, int>? attacker, bool projectile, uint playerId = 0,
        SkillCatalog.Unarmed? weapon = null, string? weaponClass = null, IReadOnlyDictionary<uint, int>? weaponLocal = null)
    {
        var effects = m.Effects;
        int baseChance = spell ? effects.SpellBlockChance : effects.BlockChance;
        if (projectile && ChargeProjectileBlocks.TryGetValue(m, out var charge) && now < charge.Until)
            baseChance = ActorScale.Saturate((long)baseChance + effects[Stat.TriggerChargeAdditionalBlockChanceAgainstProjectilesPct]);
        if (baseChance <= 0) return false;
        if (TargetStateModifiers.CannotBeBlockedOrSuppressed(m, now, playerId, attacker, skill)) return false;
        static int Skill(IReadOnlyDictionary<uint, int>? skill, uint name) => skill?.GetValueOrDefault(name) ?? 0;
        if (!spell && ((attacker?.GetValueOrDefault(Stat.YourAttacksCannotBeBlocked) ?? 0) != 0
            || Skill(skill, Stat.YourAttacksCannotBeBlocked) != 0)) return false;
        long swordReduce = MasteryMechanics.SwordReduceEnemyBlockPct(
            skill, attacker, weaponClass ?? weapon?.ItemClass, weaponLocal ?? weapon?.LocalSources, spell);
        long globalReduce = spell ? 0 : Math.Max(0L, (long)Skill(skill, Stat.GlobalReduceEnemyBlockPct)
            + (!ReferenceEquals(skill, attacker) ? (attacker?.GetValueOrDefault(Stat.GlobalReduceEnemyBlockPct) ?? 0) : 0));
        double chance = baseChance - Math.Max(0L, Skill(skill, Stat.SupportReduceEnemyBlockAndSpellBlockPct)) - globalReduce;
        if (m.OverpoweredUntil > now) chance -= m.OverpoweredPercent;
        chance *= Math.Max(0, 100 - swordReduce) / 100d;
        if (chance <= 0 || (swordReduce == 0 ? random.Next(100) : random.NextDouble() * 100) >= chance) return false;
        m.LastBlockedAt = now;
        if (Skill(skill, Stat.ApplyOverpoweredOnEnemyBlockReducedBlockAndSpellBlockPct) is var overpowered and > 0
            && Skill(skill, Stat.SupportOverpoweredBaseDurationMs) is var duration and > 0)
        {
            m.OverpoweredPercent = overpowered;
            m.OverpoweredUntil = Math.Max(m.OverpoweredUntil, now + duration / 1000.0);
        }
        if (m.Hostile && !m.Dead && m.Kit.Any(entry => entry.Effect == MercenaryDivineRetribution))
        {
            var skillStats = NativeMonsterSkillStats(Skills, MercenaryDivineRetribution, m.Level);
            var windowStats = m.Effects.Stats;
            long milliseconds = NativeMonsterStat(skillStats, Stat.RetaliationBaseUseWindowDurationMs);
            if (milliseconds > 0)
            {
                milliseconds += (long)NativeMonsterStat(skillStats, Stat.RetaliationSkillAdditionalUseWindowDurationMs)
                    + windowStats.GetValueOrDefault(Stat.RetaliationSkillAdditionalUseWindowDurationMs);
                long increased = (long)NativeMonsterStat(skillStats, Stat.RetaliationUseWindowDurationPlusPct)
                    + windowStats.GetValueOrDefault(Stat.RetaliationUseWindowDurationPlusPct);
                double seconds = Math.Max(0, milliseconds) * Math.Max(0, 100d + increased) / 100000d;
                if (seconds > 0) MercenaryRetributionWindows.GetOrCreateValue(m).Until = now + seconds;
            }
        }
        return true;
    }

    static int MonsterBlockedDamagePct(SpawnedMonster monster) => Math.Max(0, monster.Effects[Stat.BaseBlockPctDamageTaken]);

    // A blocked contact can debit the target's pools without applying any on-hit effects.
    static void ApplyMonsterBlockedDamageLocked(Player player, SpawnedMonster monster, int percent, int damage,
        int chaosDamage, double now, (int X, int Y)? allyAt = null, bool ignoresProximityShield = false,
        bool bypassesShell = false, bool cannotKill = false, bool byMinion = false, bool byTotem = false,
        IReadOnlyDictionary<uint, int>? skillStats = null, bool meleeKill = false, bool partyScaled = false,
        Action? onAccepted = null)
    {
        System.Diagnostics.Debug.Assert(percent > 0);
        if (damage <= 0 || monster is { Dead: true } or { Life: 0 } or { Invulnerable: true }
            || BanditChoices.IsProtectedLeader(player, monster) || monster.Effects.BaseCannotBeDamaged)
            return;
        if (!ignoresProximityShield && (MapEssences.ProximityShieldBlocksLocked(player, monster, allyAt)
            || MonsterProximityShieldBlocksLocked(player, monster, allyAt, hitContact: true))) return;
        // Default strikes already scale their roll before mitigation. Other hits scale at pool resolution.
        double factor = percent / 100d;
        if (!partyScaled && monster.Hostile) factor *= PartyOutgoingDamageFactor(player);
        factor *= Math.Max(0, 1 + monster.Effects[Stat.BlightMonstersDamageTakenFromPlayerSourcesPlusPctFinal] / 100d);
        damage = ActorScale.Saturate((long)Math.Round(damage * factor));
        if (damage <= 0 || AvoidsMonsterHit(monster)) return;
        onAccepted?.Invoke();
        chaosDamage = Math.Min(damage, ActorScale.Saturate((long)Math.Round(chaosDamage * factor)));
        int afterFrost = AbsorbMercenaryFrostShieldLocked(player, monster, damage, ref chaosDamage, allyAt, now);
        int afterMoltenShell = AbsorbMercenaryMoltenShell(player.Area, monster, afterFrost, ref chaosDamage, now);
        int afterShell = AbsorbSomaticShell(monster, afterMoltenShell, ref chaosDamage, now, bypassesShell);
        int afterWard = AbsorbMonsterWardLocked(player.Area, monster, afterShell, ref chaosDamage, now);
        afterWard = ShareHitWithPackMinionsLocked(player, monster, afterWard, ref chaosDamage, now,
            new Cull(0, 0, CannotKill: cannotKill), byMinion, byTotem);
        int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, monster, afterWard, chaosDamage, now);
        if (cannotKill) lifeDamage = (int)Math.Min(lifeDamage, monster.Life - 1L);
        if (lifeDamage <= 0) return;
        uint before = monster.Life;
        uint id = monster.ObjectId;
        monster.LastHitBy = player;
        bool stageStarts;
        using (new FloorDamageScope(
            byMinion || byTotem ? FloorDamageSource.Proxy(player) : FloorDamageSource.Direct(player)))
            (monster.Life, stageStarts) = TakeOwnerDamageLocked(player, monster, lifeDamage);
        if (monster.Kit.Count > 0) BossKits.TakeDamage(monster, (long)before - monster.Life);
        if (byTotem) TotemKillLocked(monster, monster.Life);
        else if (byMinion) OwnedKillLocked(monster, monster.Life);
        if (stageStarts) CommitBossStage(player, id, monster, now);
        if (monster.Life == 0)
        {
            monster.Overkill = (int)Math.Clamp((long)lifeDamage - before, 0, int.MaxValue);
            monster.Aggro = false;
            monster.Dead = true;
            CleanupDeadMonsterLocked(player.Area, id, monster);
            CollectVaalSoulAtDeathLocked(player, monster);
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
            EndDot(player, id, ref monster.Poisons.Buff, monster.Poisons.BuffSource);
            player.KillShares.Enqueue(_ => MonsterKilled(player, id, monster, byMinion, byHit: true, skillStats, meleeKill));
        }
        if (monster.ThresholdReached) player.KillShares.Enqueue(_ => QuestThreshold(player, id, monster));
    }

    /// <summary>A blocked contact does not apply the attacker's on-hit effects.</summary>
    public const int Blocked = -1;
    public const int Evaded = -2;

    /// <summary>A contact's hit unless blocked or evaded; rejected contacts have no life or on-hit mutation.
    /// The caller holds the area's frame.</summary>
    public static MonsterHit? HitUnlessBlockedLocked(Player player, SpawnedMonster m, int damage) =>
        HitUnlessBlockedLocked(player, m, damage, playerSource: true);

    static MonsterHit? HitUnlessBlockedLocked(Player player, SpawnedMonster m, int damage, bool playerSource) =>
        damage is Blocked or Evaded ? null : ApplyMonsterHitCoreLocked(player, m, damage, null, null, null,
            default, null, 0, playerSource: playerSource);

    internal readonly record struct TargetCriticalBonuses(long FullLife, long Unique, long Taunted, long Bleeding,
        bool FixedMultiplier = false)
    {
        internal long LowLife { get; init; }
        internal long OtherLife { get; init; }
        internal long Burning { get; init; }
        internal long Stunned { get; init; }
        internal long LifeBonus(SpawnedMonster target) => LowLife == OtherLife || EnemyOnLowLife(target) ? LowLife : OtherLife;

        // Impale stores the source's critical damage before target-side reductions.
        internal long Against(SpawnedMonster target, double at, Player? source)
        {
            if (FixedMultiplier) return 0;
            long bonus = LifeBonus(target);
            if (target.MaxLife > 0 && target.Life >= target.MaxLife) bonus += FullLife;
            if (target.Rarity == MonsterRarity.Unique) bonus += Unique;
            if (Taunted != 0 && Game.IsTauntedForHit(target, at)) bonus += Taunted;
            if (target.FlinchUntil > at) bonus += Stunned;
            if (Burning != 0 && BurningAt(target, at, source)) bonus += Burning;
            if (Bleeding != 0 && target.Bleeds.IgnitedAt(at)) bonus += Bleeding;
            return bonus;
        }

        public static TargetCriticalBonuses From(IReadOnlyDictionary<uint, int>? player, IReadOnlyDictionary<uint, int>? own)
        {
            long Sum(uint key) => (long)(player?.GetValueOrDefault(key) ?? 0) + (own?.GetValueOrDefault(key) ?? 0);
            return new(Sum(Stat.CriticalStrikeMultiplierVsEnemiesOnFullLifePlus),
                Sum(Stat.CriticalStrikeMultiplierPlusVsUniqueEnemies), Sum(Stat.CriticalStrikeMultiplierPlusVsTauntedEnemies),
                Sum(Stat.CriticalStrikeMultiplierPlusVsBleedingEnemies), FixedCriticalHitMultiplier(player, own))
            {
                LowLife = Sum(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesOnLowLife),
                OtherLife = Sum(Stat.AssassinCriticalStrikeMultiplierPlusVsEnemiesNotOnLowLife),
                Burning = Sum(Stat.CriticalStrikeMultiplierPlusVsBurningEnemies),
                Stunned = Sum(Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies),
            };
        }
    }

    /// <summary>The critical strike multiplier against this monster after reductions to the bonus above 100%.</summary>
    public static int CriticalMultiplierOn(SpawnedMonster m, int multiplier,
        IReadOnlyDictionary<uint, int>? player = null, IReadOnlyDictionary<uint, int>? own = null, bool noExtra = false) =>
        CriticalMultiplierOn(m, multiplier, TargetCriticalBonuses.From(player, own), double.PositiveInfinity,
            noExtra || player is not null && CriticalHitsDealNoExtraDamage(player, own));

    static int CriticalMultiplierOn(SpawnedMonster m, int multiplier, double at,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? own = null, Player? source = null,
        IReadOnlyDictionary<uint, int>? weaponLocal = null) =>
        CriticalMultiplierOn(m, multiplier, TargetCriticalBonuses.From(player, own), at,
            CriticalHitsDealNoExtraDamage(player, own, weaponLocal), source);

    static int CriticalMultiplierOn(SpawnedMonster m, int multiplier, TargetCriticalBonuses bonuses, double at, bool noExtra,
        Player? source = null)
    {
        if (noExtra || m.Effects.NoExtraCriticalDamage || m.Effects.CannotBeCrit) return 100;
        long ordinary = 300;
        if (!bonuses.FixedMultiplier)
            ordinary = (long)multiplier + HitCurseStat(m, Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf, at)
                + bonuses.Against(m, at, source);
        if (ordinary > 100)
        {
            int reduction = Math.Clamp(m.Effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct], 0, 100);
            ordinary = 100 + (ordinary - 100) * (100 - reduction) / 100;
        }
        return CriticalHitMultiplier(ordinary, noExtra: false);
    }

    // For an impale's source multiplier.
    static int ImpaleCriticalBonus(SpawnedMonster m, IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own, double at, Player source) =>
        CriticalHitsDealNoExtraDamage(player, own) ? 0 : ActorScale.Saturate(TargetCriticalBonuses.From(player, own).Against(m, at, source));

    static int CriticalMultiplierWithWeapon(int multiplier, SpawnedMonster target, IReadOnlyDictionary<uint, int>? local)
    {
        int perPower = local?.GetValueOrDefault(Stat.HitsHaveCriticalStrikeMultiplerPlusPerMonsterPower) ?? 0;
        return perPower == 0 ? multiplier : ActorScale.Saturate((long)multiplier + (long)perPower * WarcryPower(target.Rarity));
    }

    /// <summary>One burn tick on a monster (Righteous Fire, fire damage over time), less <see cref="MonsterDotTaken"/>.</summary>
    public static (int Damage, double Carry) MonsterBurn(SpawnedMonster m, DamageOverTime burn, double seconds,
        double now = double.NaN) => MonsterBurn(m, burn, seconds, now, m.Burn);

    static (int Damage, double Carry) MonsterBurn(SpawnedMonster m, DamageOverTime burn, double seconds,
        double now, double carry)
    {
        if (burn.Expired) return (0, 0);
        double duration = Math.Clamp(seconds, 0, burn.RemainingSeconds);
        if (duration == 0) return (0, carry);
        double from = now - seconds;
        double factor = MonsterDotTakenOver(m, burn.Type, from, from + duration, now);
        // The caller has the duration before subtraction of two large area timestamps loses precision.
        double total = Math.FusedMultiplyAdd(Math.Max(0, burn.DamagePerSecond) * factor, duration, carry);
        int damage = (int)Math.Clamp(Math.Floor(total + 1e-10), 0, int.MaxValue);
        return (damage, total >= int.MaxValue ? 0 : total - damage);
    }

    // A poison, beam or ground effect can pay after several path changes, even
    // when no bleed or ignite was ticking. Keep only the elapsed moving intervals
    // for monsters whose mitigation can depend on them, never the paths themselves.
    sealed class DotMovement
    {
        public readonly TimedEnemyModifier Moving = new();
        public double Through = double.NegativeInfinity;
    }
    static readonly RuleTable<SpawnedMonster, DotMovement> DotMovements = new();

    internal static void RecordDotMovement(SpawnedMonster m, double now)
    {
        if (m.Walk.MovingInterval is not { } path) return;
        var e = m.Effects;
        if (e.Stats.Count == 0 || e[Stat.ChaosDamageResistancePctWhenStationary] == 0
            && e[Stat.FireDamageTakenPlusPctWhileMoving] == 0 && e[Stat.ElementalDamageTakenPlusPctWhileStationary] == 0
            && e[Stat.PhysicalDamageTakenPlusPctWhileMoving] == 0 && e[Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving] == 0
            && e[Stat.AdditionalPhysicalDamageReductionPctWhileMoving] == 0 && e[Stat.WhileStationaryGainAdditionalPhysicalDamageReductionPct] == 0
            && e[Stat.PhysicalDamageReductionRatingPctWhileNotMoving] == 0) return;
        var history = DotMovements.GetOrCreateValue(m);
        history.Moving.ForgetEnded(now - 10);
        history.Moving.Add(Math.Max(history.Through, path.From), Math.Min(now, path.Until), 1);
        history.Through = Math.Max(history.Through, now);
    }

    static bool MovingDuringDot(SpawnedMonster m, double at) =>
        DotMovements.TryGetValue(m, out var history) && at < history.Through
            ? history.Moving.ActiveFrom(0, at) : m.Walk.Moving(at);

    static List<double>? MonsterDotTakenBoundaries(SpawnedMonster m, double from, double until)
    {
        if (!(from < until)) return null;
        List<double>? cuts = null;
        double current = from;
        if (DotMovements.TryGetValue(m, out var movement) && from < movement.Through)
        {
            movement.Moving.CollectChanges(from, until, ref cuts);
            // A speed change may backdate the new first step to preserve its fraction.
            current = movement.Through;
            if (current < until) (cuts ??= []).Add(current);
        }
        for (double at = current; at < until && m.Walk.MovingChangesIn(at) is double delay;)
        {
            double change = at + delay;
            if (!(change > at && change < until)) break;
            (cuts ??= []).Add(change);
            at = change;
        }
        if (AshTaken.TryGetValue(m, out var ash)) ash.CollectChanges(from, until, ref cuts);
        else if (from < m.CoveredInAshUntil && m.CoveredInAshUntil < until) (cuts ??= []).Add(m.CoveredInAshUntil);
        if (HinderChaosTaken.TryGetValue(m, out var hinder)) hinder.CollectChanges(from, until, ref cuts);
        if (m.HasCurses)
            foreach (var curse in m.Curses.Applications)
            {
                if (curse.HinderChaosTaken <= 0) continue;
                if (from < curse.HindersFrom && curse.HindersFrom < until) (cuts ??= []).Add(curse.HindersFrom);
                if (from < curse.Until && curse.Until < until) (cuts ??= []).Add(curse.Until);
            }
        if (MaimDotTaken.TryGetValue(m, out var maim)) maim.CollectChanges(from, until, ref cuts);
        if (FleshrendDebuffs.TryGetValue(m, out var rend)) rend.CollectChanges(from, until, ref cuts);
        if (m.MaledictedUntil > from)
        {
            if (MinionMalediction.TryGetValue(m, out var intervals))
            {
                intervals.CollectChanges(from, until, ref cuts);
            }
            else if (m.MaledictedUntil < until) (cuts ??= []).Add(m.MaledictedUntil);
        }
        if (!m.SettlingPath)
        {
            if (m.Walk.HasPath) m.ActiveArea?.SampleMonsterPath(m, until);
            m.Ailments.SettleEndedHolds(until);
        }
        CollectWitherChanges(m, from, until, ref cuts);
        for (double at = m.Ailments.NextChangeAt(from); at < until; at = m.Ailments.NextChangeAt(at))
            (cuts ??= []).Add(at);
        for (double at = m.RuleAilments.NextChangeAt(from, IsAlternateElementalAilment); at < until;
            at = m.RuleAilments.NextChangeAt(at, IsAlternateElementalAilment))
            (cuts ??= []).Add(at);
        SpreadChill.CollectChanges(m, from, until, ref cuts);
        if (m.HasSourceValues || m.HasPriorSourceValues || m.HasCopiedValues)
        {
            m.CollectSourceMarkChanges(from, until, ref cuts);
            SpreadShock.CollectChanges(m, from, until, ref cuts);
            SpreadFreeze.CollectChanges(m, from, until, ref cuts);
            // Poison also affects chaos resistance independently of increased damage per ailment.
            m.Poisons.CollectChanges(from, until, ref cuts);
            m.Bleeds.CollectChanges(from, until, ref cuts);
        }
        // Ignites can grant Malediction or increased damage taken without any per-source stats.
        m.Ignites.CollectChanges(from, until, ref cuts);
        if (cuts is { Count: > 1 })
        {
            cuts.Sort();
            int write = 1;
            for (int i = 1; i < cuts.Count; i++)
                if (cuts[i] != cuts[write - 1]) cuts[write++] = cuts[i];
            cuts.RemoveRange(write, cuts.Count - write);
        }
        return cuts;
    }

    static double MonsterDotTakenOver(SpawnedMonster monster, DamageType type, double from, double until, double sample)
    {
        if (!(from < until)) return MonsterDotTaken(monster, type, sample, maimTaken: 0);
        var cuts = MonsterDotTakenBoundaries(monster, from, until);
        double final = MonsterDotTaken(monster, type, Math.BitDecrement(until));
        if (cuts is null) return final;
        // Accumulate differences so a uniform factor survives arbitrarily many irrelevant cuts.
        double start = from, delta = 0;
        foreach (double cut in cuts)
        {
            double factor = MonsterDotTaken(monster, type, Math.BitDecrement(cut));
            delta += (factor - final) * (cut - start);
            start = cut;
        }
        return final + delta / (until - from);
    }

    /// <summary>The share of damage over time of this type a monster takes (Righteous Fire's burn, ignites): less its
    /// resistance (its type's base and its mods', as for hits, without penetration) and with its damage taken
    /// (<see cref="MonsterDamageTaken"/>: its shock and Glacial Wave's chill at <paramref name="now"/>, without a time
    /// they do not count, and the player's debuffs on it). Spell Resistant counts for hits only: its stat has no
    /// description saying it covers damage over time.</summary>
    public static double MonsterDotTaken(SpawnedMonster m, DamageType type, double now = double.NaN) =>
        MonsterDotTaken(m, type, now, maimTaken: null);

    static double MonsterDotIncrease(SpawnedMonster m, GolemState.Golem? minion, DamageType type, double now)
    {
        var effects = m.Effects;
        double increase = 0;
        if (MonsterOnFullLife(m)) increase += effects[Stat.DamageTakenPlusPctOnFullLife];
        if (MonsterOnLowLife(m)) increase += effects[Stat.DamageTakenPlusPctOnLowLife];
        if (minion is not null && minion.MaximumShield > 0 && minion.ShieldPool.Full) increase += effects[Stat.DamageTakenPlusPctWhileEsFull];
        // MonsterDamageTaken adds the current shock. Unaffected actors still count as shocked.
        if (effects[Stat.UnaffectedByShock] != 0
            || minion is not null && effects[Stat.UnaffectedByShockWhileEsLeeching] != 0 && MinionShieldLeeching(minion, now))
            increase -= m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
        if (type == DamageType.Chaos) return increase + effects[Stat.ChaosDamageTakenPlusPct];
        var derived = Derived(effects);
        long moving = 0, stationary = 0;
        if (type == DamageType.Physical)
        {
            increase += (long)effects[Stat.BasePhysicalDamageOverTimeTakenPlusPct] + effects[Stat.PhysicalDamageOverTimeTakenPlusPct];
            moving = (long)derived.MovingPhysical + effects[Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving];
        }
        else if (DamageTypes.IsElemental(type))
        {
            if (type == DamageType.Fire) moving = derived.MovingFire;
            stationary = derived.StationaryElemental;
        }
        return increase + (moving == stationary || MovingDuringDot(m, now) ? moving : stationary);
    }

    static double MonsterDotFinalFactor(SpawnedMonster m, DamageType type, double now, bool minion)
    {
        double factor = 1;
        if (type == DamageType.Physical && m.Effects[Stat.NoPhysicalDamageReduction] == 0)
        {
            int reduction = MonsterFlatReduction(m, now, hit: false, minion);
            factor *= (100 - Math.Clamp(reduction, 0, minion ? DamageModel.DamageReductionCap : MonsterModEffects.MaxPhysicalReduction)) / 100d;
        }
        double More(uint stat) => Math.Max(0, 1 + m.Effects[stat] / 100d);
        uint typed = type switch
        {
            DamageType.Physical => Stat.PhysicalDamageTakenOverTimePlusPctFinal,
            DamageType.Fire => Stat.FireDamageTakenOverTimePlusPctFinal,
            DamageType.Cold => Stat.ColdDamageTakenOverTimePlusPctFinal,
            DamageType.Lightning => Stat.LightningDamageTakenOverTimePlusPctFinal,
            _ => Stat.ChaosDamageTakenOverTimePlusPctFinal,
        };
        return factor * More(Stat.DamageTakenOverTimePlusPctFinal) * More(typed)
            * MonsterTypedFinal(m, type, now);
    }

    static DamageModel.ResistanceValue MonsterDotResistance(SpawnedMonster m, DamageType type, double now)
    {
        var resistance = MonsterResistance(m, type, default, now, overTime: true);
        // Ramako, Sun's Light: nearby enemies' Fire Resistance against Damage over Time is -20% (0% in Hardmode) while stationary.
        if (type == DamageType.Fire && RamakoFireDotResistance(m) is int ramakoResist)
            resistance = resistance with { Value = ramakoResist };
        return resistance;
    }

    static double MonsterDotTaken(SpawnedMonster m, DamageType type, double now, int? maimTaken,
        GolemState.Golem? minion = null, bool spell = false)
    {
        if (m.Effects.BaseCannotBeDamaged || MonsterIsImmuneTo(m.Effects, type)) return 0;
        var resistance = MonsterDotResistance(m, type, now);
        double increasedTaken = type switch
        {
            DamageType.Physical => (double)m.Effects[Stat.PhysicalDamageTakenPlusPct] + MaimedPhysicalTaken(m, now) + FortifyPhysicalTakenPct(m),
            DamageType.Fire => (double)m.Effects[Stat.FireDamageTakenPlusPct] + CoveredInAshFireTaken(m, now),
            DamageType.Cold => ElementalHitTakenPercent(Derived(m.Effects), m, DamageType.Cold, now) + m.Ailments.ColdDamageTakenFromChillPct(now),
            DamageType.Lightning => ElementalHitTakenPercent(Derived(m.Effects), m, DamageType.Lightning, now),
            DamageType.Chaos => m.Effects[Stat.ChaosDamageTakenOverTimePlusPct],
            _ => 0,
        };
        increasedTaken += FleshrendDamageTaken(m, now);
        increasedTaken += MonsterDotIncrease(m, minion, type, now);
        double factor = (100 - DamageModel.Capped(resistance.Value, resistance.Maximum)) / 100.0
            * MonsterDamageTaken(m, spell, now, DamageTypes.IsElemental(type), hit: false,
                chaos: type == DamageType.Chaos, increasedPct: increasedTaken, overTime: true, maimTaken: maimTaken);
        // Pride is a separate more multiplier; Flesh and Stone's Blood Stance affects hits only.
        if (type == DamageType.Physical)
            factor *= 1 + Math.Max(0, PhysicalEnemyAuraTaken(m, now, hit: false).Pride) / 100.0;
        return factor * MonsterDotFinalFactor(m, type, now, minion is not null)
            * Math.Max(0, 1 + m.Effects.BlightTakenFromPlayerPct / 100d);
    }

    // Monsters with life regeneration regain life in the area's frame (MonsterRegeneration).

    /// <summary>Whether a regenerated life is still the monster's when its 0x1b1 goes out: alive and unchanged.</summary>
    public static bool RegenStillCurrent(IReadOnlyDictionary<uint, SpawnedMonster> monsters, uint id, uint life) =>
        monsters.TryGetValue(id, out var m) && !m.Dead && m.Life == life;

    public const uint EnemyRegenerationOnHit = Stat.EnemyLifeRegenerationRatePlusPctFor4SecondsOnHit;

    readonly record struct EnemyRegenWindow(uint Source, double From, double Until, int Percent);
    static readonly RuleTable<SpawnedMonster, List<EnemyRegenWindow>> EnemyRegenWindows = new();

    static readonly RuleTable<SpawnedMonster, Dictionary<Player, double>> HitEvasionSources = new();

    static int EnemyEvasionAt(SpawnedMonster monster, MonsterModEffects effects, int basis, double now,
        Player? attacker = null)
    {
        if (effects[Stat.NoEvasionRating] != 0) return 0;
        bool moving = monster.Walk.Moving(now);
        long flat = moving ? effects[Stat.GlobalEvasionRatingPlusWhileMoving] : 0;
        long increased = moving ? effects[Stat.EvasionRatingPlusPctWhileMoving] : effects[Stat.EvasionRatingPlusPctWhileStationary];
        if (MonsterOnLowLife(monster))
        {
            flat += effects[Stat.EvasionRatingPlusWhenOnLowLife];
            increased += (long)effects[Stat.EvasionRatingPlusPctWhenOnLowLife] + effects[Stat.ArmourAndEvasionOnLowLifePlusPct];
        }
        if (MonsterOnFullLife(monster))
        {
            flat += effects[Stat.EvasionRatingPlusWhenOnFullLife];
            increased += effects[Stat.EvasionRatingPlusPctWhenOnFullLife];
        }
        if (effects[Stat.CurrentlyHasOnslaught] != 0) increased += effects[Stat.EvasionRatingPlusPctWhileOnslaughtIsActive];
        if (effects[Stat.EvasionRatingIncreasedByOvercappedColdResistance] != 0)
            increased += MonsterOvercapAt(monster, DamageType.Cold, now);
        int Rating(int penalty) => AfterCorrosion(monster, effects.Evasion(ActorScale.Saturate(basis + flat),
            ActorScale.Saturate(increased + penalty)), 1000);
        if (attacker is null || !HitEvasionSources.TryGetValue(monster, out var sources)) return Rating(0);

        int reduced = 0;
        foreach (var (source, at) in sources)
        {
            if (source.Closed || source.LeavingArea || now - at >= RecentlySeconds)
            {
                sources.Remove(source);
                continue;
            }
            if (ReferenceEquals(source, attacker) && at <= now && source.PlayerLife > 0)
                reduced = Math.Min(0, source.Pools.RecentlyHitEnemyEvasionPct);
        }
        if (sources.Count == 0) HitEvasionSources.Remove(monster);
        return Rating(reduced);
    }

    static void RecordOwnerEnemyHitLocked(Player player, SpawnedMonster target, double at)
    {
        player.LastEnemyHitAt = at;
        TormentSilenceOnHitLocked(player, target);
        if (target.Life > 0 && player.Pools.RecentlyHitEnemyEvasionPct < 0)
        {
            var sources = HitEvasionSources.GetValue(target, _ => []);
            sources[player] = Math.Max(at, sources.GetValueOrDefault(player, double.NegativeInfinity));
        }
        int percent = player.Pools.EnemyRegenerationOnHitPct;
        if (percent == 0 || target.Life == 0) return;
        var windows = EnemyRegenWindows.GetOrCreateValue(target);
        double cutoff = at - RecentlySeconds;
        for (int i = windows.Count - 1; i >= 0; i--)
            if (windows[i].Until < cutoff) windows.RemoveAt(i);
        for (int i = windows.Count - 1; i >= 0; i--)
        {
            var held = windows[i];
            if (held.Source != player.Id || held.Percent != percent || held.Until < at) continue;
            windows[i] = held with { Until = Math.Max(held.Until, at + RecentlySeconds) };
            return;
        }
        windows.Add(new(player.Id, at, at + RecentlySeconds, percent));
    }

    static double EnemyRegenWindowTime(List<EnemyRegenWindow>? windows, double from, double to, Func<double, double, double> measure)
    {
        if (from >= to) return 0;
        if (windows is not { Count: > 0 }) return measure(from, to);
        double weighted = 0, cursor = from;
        while (cursor < to)
        {
            int strongest = 0;
            double next = to;
            foreach (var window in windows)
            {
                if (window.Until <= cursor) continue;
                if (window.From > cursor) next = Math.Min(next, window.From);
                else
                {
                    next = Math.Min(next, window.Until);
                    if (Math.Abs((long)window.Percent) > Math.Abs((long)strongest)) strongest = window.Percent;
                }
            }
            weighted += measure(cursor, next) * Math.Max(0, 1 + strongest / 100d);
            cursor = next;
        }
        return weighted;
    }

    /// <summary>One regeneration step over the living, damaged monsters (in the area's frame): the ones whose life
    /// changed, with their new life. The part of the step within 4 s of the player's last hit on a monster regenerates at
    /// (1 + <paramref name="onHitPct"/> / 100) of its rate, at least 0.</summary>
    public static List<(uint Id, uint Life)> RegenerateMonstersLocked(IReadOnlyList<(uint Id, SpawnedMonster Monster)> monsters,
        double seconds, double now = 0, int onHitPct = 0, Func<SpawnedMonster, int>? nearbyRegeneration = null)
    {
        var changed = new List<(uint, uint)>();
        for (int i = 0; i < monsters.Count; i++)
        {
            var (id, m) = monsters[i];
            RegenerateOneMonsterLocked(id, m, seconds, now, onHitPct, changed, nearbyRegeneration);
        }
        return changed;
    }

    public static List<(uint Id, uint Life)> RegenerateMonstersLocked(IReadOnlyDictionary<uint, SpawnedMonster> monsters, double seconds,
        double now = 0, int onHitPct = 0)
    {
        var changed = new List<(uint, uint)>();
        foreach (var (id, m) in monsters)
            RegenerateOneMonsterLocked(id, m, seconds, now, onHitPct, changed);
        return changed;
    }

    static readonly RuleTable<SpawnedMonster, LeechRecoveryState> MonsterLifeLeeches = new();
    static readonly RuleTable<SpawnedMonster, object> MonsterExecutionerLimits = new();

    internal static void SetMonsterExecutionerLimited(SpawnedMonster monster, bool limited)
    {
        if (limited) MonsterExecutionerLimits.GetOrCreateValue(monster);
        else MonsterExecutionerLimits.Remove(monster);
    }

    // The aura limits recovery to half of the pool, but it cannot take away resources already above that limit.
    static int MonsterRecoveryCeilingPct(SpawnedMonster monster)
    {
        int pct = MonsterExecutionerLimits.TryGetValue(monster, out _) ? 50 : 100;
        return Math.Min(pct, PetrifiedBlood.RecoveryCeilingPct(monster.Effects.Stats));
    }

    static uint MonsterRecoveryCeiling(SpawnedMonster monster, uint current, uint maximum) =>
        Math.Max(current, (uint)((long)maximum * MonsterRecoveryCeilingPct(monster) / 100));

    static readonly string[] s_monsterLeechAmountInputs = ["damage", "any_pm", "phys_atk", "phys_atk_pm", "phys", "phys_pm", "ele", "ele_pm"];

    static void LeechFromMonsterHit(SpawnedMonster monster, double now, long damage, long physicalAttackDamage = 0,
        double physical = 0, double elemental = 0, double additional = 0, int resistance = 0)
    {
        if (damage <= 0 || Enervated(monster, now) || monster.Dead || monster.Life == 0 || monster.Life >= monster.MaxLife) return;
        var effects = monster.Effects;
        int anyPm = effects[Stat.LifeLeechFromAnyDamagePermyriad];
        int physAtkPm = effects[Stat.LifeLeechFromPhysicalAttackDamagePermyriad];
        int physPm = effects[Stat.BaseLifeLeechFromPhysicalDamagePermyriad];
        int elePm = effects[Stat.BaseLifeLeechFromElementalDamagePermyriad];
        double amount = damage * (Math.Max(0, anyPm) / 10_000d)
            + Math.Max(0, physicalAttackDamage) * Math.Max(0, physAtkPm) / 10_000d
            + Math.Max(0, physical) * Math.Max(0, physPm) / 10_000d
            + Math.Max(0, elemental) * Math.Max(0, elePm) / 10_000d;
        if (Quantities.HasOverrides)
            amount = Quantities.OfDouble("monster_leech_amount", amount, s_monsterLeechAmountInputs,
                [damage, anyPm, physicalAttackDamage, physAtkPm, physical, physPm, elemental, elePm]);
        amount = (amount + additional) * LeechFactor(resistance);
        if (amount > 0) GrantMonsterLifeLeech(monster, now, amount);
    }

    static void GainMonsterLifeOnHitLocked(GameArea area, uint id, SpawnedMonster monster, int amount)
    {
        var effects = monster.Effects;
        if (monster.Dead || monster.Life == 0 || LifeRecovery.NonLeechBlocked(key => effects[key])) return;
        uint ceiling = MonsterRecoveryCeiling(monster, monster.Life, monster.MaxLife);
        if (monster.Life >= ceiling) return;
        monster.Life = (uint)Math.Min(ceiling, monster.Life + (long)amount);
        area.Life.Set(id, AreaLife.LifePool, monster.Life);
    }

    internal static double GrantMonsterLifeLeech(SpawnedMonster monster, double now, double amount,
        double instantPct = 0)
    {
        var effects = monster.Effects;
        var rules = MonsterLeechFor(monster);
        if (rules.Life.CannotLeech || effects[Stat.CannotRecoverLife] != 0) return 0;
        var leech = MonsterLifeLeeches.GetOrCreateValue(monster);
        ConfigureMonsterLifeLeech(leech, rules, now);
        return leech.Grant(now, amount, monster.MaxLife, rules.Life.MaximumPerInstance, instantPct);
    }

    static void ConfigureMonsterLifeLeech(LeechRecoveryState leech, MonsterLeechRules rules, double now)
    {
        double recovery = rules.Effects[Stat.KeystoneStrengthOfBlood] != 0 ? 0
            : Math.Max(0, 1 + rules.Effects[Stat.LifeRecoveryRatePlusPct] / 100d);
        leech.Configure(now, new(rules.LifeSpeed, rules.Life.MaximumPerSecond, recovery));
    }

    static void RegenerateOneMonsterLocked(uint id, SpawnedMonster m, double seconds, double now, int onHitPct,
        List<(uint Id, uint Life)> changed, Func<SpawnedMonster, int>? nearbyRegeneration = null)
    {
        // Ground and innate recovery both consume the preceding interval.
        m.ExistingCurses?.ForgetRegenerationThrough(now - seconds);
        m.Poisons.ForgetLifeRegenerationBlocks(now - seconds);
        double spreadRecovery = SpreadPoisonRecovery(m, now);
        if (Enervated(m, now)) spreadRecovery = 0;
        int periodic = m.Effects[Stat.GuardianGainLifeRegenerationPerMinutePctFor1SecondEvery10Seconds];
        if (periodic > 0) m.PeriodicLifeRegenStarted ??= now;
        else m.PeriodicLifeRegenStarted = null;
        // Not while EntranceGrace or a non-lethal encounter floor holds it out of the fight: it does not regain life.
        HinderRegeneration.TryGetValue(m, out var hinder);
        EnemyRegenWindows.TryGetValue(m, out var windows);
        if (m.Dead || m.EntranceGrace || m.OnNonLethalZero is not null || m.Life == 0 || m.Life >= m.MaxLife)
        {
            if (MonsterLifeLeeches.TryGetValue(m, out _)) MonsterLifeLeeches.Remove(m);
            m.Regen = 0;
            hinder?.ForgetEnded(now);
            return;
        }
        var effects = m.Effects;
        double leechRecovery = 0;
        if (MonsterLifeLeeches.TryGetValue(m, out var leech))
        {
            if (Enervations.TryGetValue(m, out var enervation) && enervation.Started < now
                && enervation.Until > now - seconds)
            {
                leechRecovery = leech.TakeRecovery(enervation.Started);
                leech.TakeRecovery(Math.Min(now, enervation.Until));
                if (now > enervation.Until) leechRecovery += leech.TakeRecovery(now);
            }
            else leechRecovery = leech.TakeRecovery(now);
            if (effects[Stat.CannotRecoverLife] != 0) leechRecovery = 0;
            var rules = MonsterLeechFor(m);
            if (rules.Life.CannotLeech) { leechRecovery = 0; MonsterLifeLeeches.Remove(m); }
            else if (leech.Count == 0) MonsterLifeLeeches.Remove(m);
            else ConfigureMonsterLifeLeech(leech, rules, now);
        }
        long perMinute = 0;
        long flatPerMinute = 0;
        int regenerationIncrease = effects[Stat.LifeRegenerationRatePlusPct];
        bool zealot = PanelStats.ZealotsOath(key => effects[key]);
        if (!m.IsAlliedCompanion && !zealot)
        {
            perMinute = (long)effects[Stat.LifeRegenerationRatePerMinutePct]
                + (MonsterOnLowLife(m) ? effects[Stat.LifeRegenerationRatePerMinutePctWhenOnLowLife] : 0);
            if (now - m.LastBlockedAt is >= 0 and <= 4) perMinute += effects[Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently];
            flatPerMinute = effects[Stat.BaseLifeRegenerationRatePerMinute]
                + (long)effects[Stat.LifeRegenerationPerMinutePer1PctUncappedFireDamageResistance]
                    * Math.Max(0, effects[Stat.UncappedFireDamageResistancePct]);
            flatPerMinute += MonsterRejuvenationPerMinute(m, now);
        }
        var rejuvenation = MonsterAuraStates.TryGetValue(m, out var aura) ? aura.Rejuvenation : null;
        if (rejuvenation is { } expired && expired.End <= now - seconds)
        {
            aura!.Rejuvenation = null;
            rejuvenation = null;
        }
        MercenaryRelicRegeneration.TryGetValue(m, out var relicRecovery);
        if (relicRecovery is not null && relicRecovery.Until <= now - seconds)
        {
            MercenaryRelicRegeneration.Remove(m);
            relicRecovery = null;
        }
        MonsterSkills.LanternHeals.TryGetValue(m, out var lantern);
        if (lantern is not null && lantern.Until <= now - seconds)
        {
            MonsterSkills.LanternHeals.Remove(m);
            lantern = null;
        }
        double recovery = 0, periodicRecovery = 0;
        if (seconds > 0 && (perMinute > 0 || flatPerMinute > 0 || Quantities.HasOverrides
            || periodic > 0 || rejuvenation is not null || relicRecovery is not null || lantern is not null))
        {
            double from = now - seconds;
            FrostBombDebuffs.TryGetValue(m, out var frostBomb);
            if (frostBomb is not null && frostBomb.Until <= from)
            {
                FrostBombDebuffs.Remove(m);
                frostBomb = null;
            }
            double blightReduction = 1 - BlightRegenerationFactor(m, from, now);
            var hinders = HinderRegenerationOf(m);
            int nearbyPct = DarkReaperRegenerationTaken(m, nearbyRegeneration?.Invoke(m) ?? 0);
            if (perMinute > 0 || flatPerMinute > 0
                || Quantities.HasOverrides && !m.IsAlliedCompanion && !PanelStats.ZealotsOath(key => effects[key]))
                recovery = Integrate(static (first, last) => Math.Max(0, last - first),
                    rate => MonsterModEffects.LifeRegenPerSecond(m.MaxLife, perMinute, rate, flatPerMinute));
            if (rejuvenation is { } pulse)
                recovery += (double)m.MaxLife * pulse.PerMinute / 6000 * Integrate((first, last) =>
                    Math.Max(0, Math.Min(last, pulse.End) - Math.Max(first, pulse.Start)));
            if (!zealot && relicRecovery is { } relic)
                recovery += relic.PerSecond * Math.Max(0, 1 + effects[Stat.LifeRegenerationRatePlusPct] / 100d)
                    * Integrate((first, last) => Math.Max(0, Math.Min(last, relic.Until) - Math.Max(first, relic.Since)));
            if (!zealot && lantern is { } heal)
                recovery += (double)m.MaxLife * heal.PerMinute / 6000
                    * Math.Max(0, 1 + effects[Stat.LifeRegenerationRatePlusPct] / 100d)
                    * Integrate((first, last) => Math.Max(0, Math.Min(last, heal.Until) - Math.Max(first, heal.Since)));
            if (m.PeriodicLifeRegenStarted is double start)
                periodicRecovery = (double)m.MaxLife * periodic / 6000
                    * Integrate((first, last) => last > first
                        ? PeriodicRegenSeconds(last - start) - PeriodicRegenSeconds(first - start) : 0);

            double Integrate(Func<double, double, double> window, Func<long, double>? rate = null)
            {
                double nearbyFactor = NearbyRegenFactor(nearbyPct);
                double recentFactor = onHitPct == 0 ? nearbyFactor : NearbyRegenFactor((double)nearbyPct + onHitPct);
                double AfterRecentHit(double first, double last) => window(first, last) * nearbyFactor
                    + window(Math.Max(first, m.PlayerHitAt), Math.Min(last, m.PlayerHitAt + RecentlySeconds))
                        * (recentFactor - nearbyFactor);
                double AfterOwnedHits(double first, double last) => EnemyRegenWindowTime(windows, first, last, AfterRecentHit);
                double AfterHinder(double first, double last) => hinders?.ReducedTime(first, last, AfterOwnedHits)
                    ?? AfterOwnedHits(first, last);
                double RecoveryBetween(double first, double last) =>
                    m.Poisons.LifeRegenerationTime(first, last, RecoveryWithoutPoison);
                double RecoveryWithoutPoison(double first, double last)
                {
                    if (last <= first) return 0;
                    double baseElapsed = AfterHinder(first, last);
                    double elapsed = baseElapsed;
                    if (frostBomb is not null && elapsed > 0)
                        elapsed -= AfterHinder(Math.Max(first, frostBomb.Started), Math.Min(last, frostBomb.Until))
                            * Math.Clamp(-frostBomb.Regeneration / 100d, 0, 1);
                    if (blightReduction > 0 && elapsed > 0)
                        elapsed -= baseElapsed * blightReduction;
                    return Math.Max(0, elapsed);
                }
                double AfterEnervation(double first, double last) =>
                    Enervations.TryGetValue(m, out var enervation) && enervation.Started < last && enervation.Until > first
                        ? RecoveryBetween(first, enervation.Started) + RecoveryBetween(enervation.Until, last)
                        : RecoveryBetween(first, last);
                return m.ExistingCurses is { } curses ? curses.LifeRegenerationTime(from, now, regenerationIncrease, AfterEnervation, rate)
                    : AfterEnervation(from, now) * (rate?.Invoke(regenerationIncrease) ?? Math.Max(0, 1 + regenerationIncrease / 100d));
            }
        }
        hinder?.ForgetEnded(now);
        if (windows is not null)
        {
            windows.RemoveAll(window => window.Until <= now);
            if (windows.Count == 0) EnemyRegenWindows.Remove(m);
        }
        if (effects[Stat.CannotRecoverLife] != 0) { m.Regen = 0; return; }
        if (effects[Stat.NoLifeRegeneration] != 0
            || (m.IsAlliedCompanion && effects[Stat.LifeRecoveryFromRegenerationIsNotApplied] != 0))
            recovery = periodicRecovery = 0;
        if (effects[Stat.KeystoneVaalPact] != 0) recovery = periodicRecovery = spreadRecovery = 0;
        if (recovery <= 0 && spreadRecovery <= 0 && periodicRecovery <= 0 && leechRecovery <= 0) return;
        uint ceiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
        if (m.Life >= ceiling) { m.Regen = 0; return; }
        // Spread poison regeneration and leech already apply LifeRecoveryRatePlusPct when settling.
        double rateMultiplier = Math.Max(0, 1 + effects[Stat.LifeRecoveryRatePlusPct] / 100d);
        double total = m.Regen + (recovery + periodicRecovery) * rateMultiplier + spreadRecovery + leechRecovery;
        uint whole = (uint)Math.Min(ceiling - m.Life, Math.Floor(total + 1e-9));
        m.Regen = Math.Max(0, total - whole);
        if (whole == 0) return;
        m.Life = (uint)Math.Min(ceiling, (long)m.Life + whole);
        if (m.Life == ceiling) m.Regen = 0;
        changed.Add((id, m.Life));
    }
}

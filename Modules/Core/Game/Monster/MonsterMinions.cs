using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// Minions a monster's skill brings, for any monster: what a SummonSpecificMonsters skill names
/// (SkillCatalog.MonsterSummon), or, for a minion skill the player also has, the player's minion of that skill
/// (SummonCatalog.ForActiveSkill) with the monster skill's own count, limit and duration. Monsters.MonsterSummon brings
/// them; this retires them when their duration ends or a newer use takes their place.
/// </summary>
public static partial class Game
{
    internal const int MercenaryDoubleStrike = 9566;
    internal const int AbyssVendigoComboAttack = 6416; // GrantedEffects.AbyssVendigoComboAttack,
                                                       // the Abyss Vendigo's three-contact combo
    const int MercenaryDoubleVariety = 3617;
    const int DoubleMeleeEffect = 406;

    internal const int CarrionQueenSpawnEffect = 2071;
    internal const int TriskeriakiTailEffect = 4424;
    internal const int ParasiteTreeSummonEffect = 884;
    internal const int MassSummonBloodRavensEffect = 6252;
    internal const int GhostMonkeysEffect = 3711;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadMonsterMinionsData()
    {
        TotemSkins = LoadTotemSkins();
        LoadSpectreChildrenData();
        AfflictionSplitVarieties = LoadAfflictionSplitDemons();
    }

    /// <summary>What a monster's skill summons at a level, or null for a skill that brings none the server can name.
    /// <para>A player minion skill's monster version brings the player's minion only when its stats name no
    /// <c>alternate_minion</c>: ExileSummonSkeletons' stat set has none, as the gem's has none. Its monster versions that
    /// set one (ExileRaiseZombie, ExileSummonRagingSpirit, ExileSummonIceGolem: 1) pick a variant the client never
    /// resolves (outside the SummonSpecificMonsters classes the value names no data row; the server alone creates the
    /// minion), so they bring nothing. A skill that raises a corpse needs one (MonsterSkills.OnCorpse).</para></summary>
    public static SkillCatalog.MonsterSummonInfo? MonsterSummonOf(SkillCatalog catalog, int effect, byte level)
    {
        if (effect == MercenaryDoubleStrike)
        {
            var doubleStats = NativeMonsterSkillStats(catalog, effect, level);
            int count = NativeMonsterStat(doubleStats, Stat.NumberOfMonstersToSummon);
            int duration = NativeMonsterStat(doubleStats, Stat.BaseSkillEffectDuration);
            int limit = NativeMonsterStat(doubleStats, Stat.MaximumNumberOfSummonedDoubles);
            return count > 0 && duration > 0 && limit > 0 && Monsters.Find(MercenaryDoubleVariety) is { Supported: true }
                ? new(MercenaryDoubleVariety, count, 0, NoRewards: true,
                    catalog.CastTimeMs(effect) / 1000d, catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
                { Lifetime = duration / 1000d, Limit = limit, KeepsAttack = true }
                : null;
        }
        if (effect == MercenarySummonHolyRelic)
            return MercenaryHolyRelicSummon(catalog, effect, level);
        if (effect is MercenaryGigaRaiseZombie or MercenaryRaiseFallingZombie or GemlingRaiseZombie)
            return MercenaryZombieSummon(catalog, effect, level);
        if (effect == MercenarySummonSkitterbots) return MercenarySkitterbotSummon(catalog, effect, level);
        if (effect == ParasiteTreeSummonEffect)
        {
            var treeStats = NativeMonsterSkillStats(catalog, effect, level);
            // TriggerSpawners[14] (TreeMonkeyParasite) chooses the parasite tree, not a MonsterVarieties row.
            if (NativeMonsterStat(treeStats, Stat.TriggerSpawnersOverrideRow) != 15
                || Monsters.Find("Metadata/Monsters/Monkeys/MonkeyBloodParasite") is not { Supported: true } ape)
                return null;
            return new(ape.Row, 1, 0, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
                catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d);
        }
        if (effect == MassSummonBloodRavensEffect)
        {
            // The mass action has its own count and no alternate_minion. BloodwingSummonBloodRaven
            // identifies the matching raven via SummonedSpecificMonsters 62.
            var ravenStats = NativeMonsterSkillStats(catalog, effect, level);
            int count = NativeMonsterStat(ravenStats, Stat.NumberOfBloodRavensToSummon);
            int duration = NativeMonsterStat(ravenStats, Stat.BaseSkillEffectDuration);
            return count > 0 && duration > 0
                && Monsters.Find("Metadata/Monsters/SummonedSkull/SummonedBloodRavenBossBloodwing") is { Supported: true } raven
                ? new(raven.Row, count, 0, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
                {
                    Lifetime = duration / 1000d,
                    DiesWithParent = NativeMonsterStat(ravenStats, Stat.MinionDiesWhenParentDies) != 0,
                }
                : null;
        }
        if (effect == GhostMonkeysEffect)
        {
            // Simi, the Nature Touched: the skill has a count of its own and names no monster. The client has one variety
            // for them, "Aspect of Simi", without loot and experience. That they die with Simi is our own choice.
            int count = NativeMonsterStat(NativeMonsterSkillStats(catalog, effect, level), Stat.NumGhostMonkeysToSummon);
            return count > 0 && Monsters.Find("Metadata/Monsters/Monkeys/MonkeySideAreaMinion") is { Supported: true } aspect
                ? new(aspect.Row, count, 0, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
                {
                    DiesWithParent = true,
                    DiesWhenParentDeleted = true,
                }
                : null;
        }
        if (effect == TriskeriakiTailEffect)
        {
            var tailStats = NativeMonsterSkillStats(catalog, effect, level);
            int count = NativeMonsterStat(tailStats, Stat.NumberOfMonstersToSummon);
            int duration = NativeMonsterStat(tailStats, Stat.BaseSkillEffectDuration);
            return count > 0 && duration > 0
                && Monsters.Find("Metadata/Monsters/TaniwhaTail/TaniwhaTailBoss") is { Supported: true } tail
                ? new(tail.Row, count, 0, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
                {
                    Limit = NativeMonsterStat(tailStats, Stat.NumberOfTaniwhaTailsAllowed),
                    Lifetime = duration / 1000d,
                    DiesWithParent = NativeMonsterStat(tailStats, Stat.MinionDiesWhenParentDies) != 0,
                }
                : null;
        }
        if (effect == CarrionQueenSpawnEffect)
        {
            int limit = NativeMonsterStat(NativeMonsterSkillStats(catalog, effect, level), Stat.NumberOfInsectsAllowed);
            return limit > 0 && Monsters.Find("Metadata/Monsters/InsectMinion/InsectMinionSpawned") is { Supported: true } insect
                ? new(insect.Row, 1, 65, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
                    catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d) { Limit = limit }
                : null;
        }
        string? effectId = catalog.EffectId(effect);
        switch (effectId)
        {
            case "MaelstromCellSummonClockworkGolems":
                return MaelstromGolemSummon(catalog, effect, level, "UniqueDivStrongboxFire");
            case "MaelstromCellSummonClockworkGolems2":
                return MaelstromGolemSummon(catalog, effect, level, "UniqueDivStrongboxIce");
            case "MaelstromCellSummonClockworkGolems3":
                return MaelstromGolemSummon(catalog, effect, level, "UniqueDivStrongboxLightning");
            case "BrutusUniqueMapCloneStrike":
                return BrutusCloneSummon(catalog, effect, level);
            case "SummonSpawn":
                return SeaWitchSpawnSummon(catalog, effect, level);
            case "StatueSummonWaterElementals" or "MonsterSummonWaterElementals" or "SummonWaterElementalsSideAreaBoss":
                return WaterElementalSummon(catalog, effect, level);
            case "SummonSandSpittersSideArea" or "SummonSandSpittersOnDamageTakenSideArea" or "SummonSandSpittersDexMission":
                return SandSpitterSummon(catalog, effect, level);
        }
        if (effectId is not null && (effectId.StartsWith("AfflictionSplit", StringComparison.Ordinal)
            || effectId.StartsWith("AfflictionUniqueSplit", StringComparison.Ordinal)))
            return AfflictionSplitSummon(catalog, effect, level);
        if (catalog.MonsterSummon(effect, level) is { } specific) return specific;
        if (MonsterTotemOf(catalog, effect, level) is { } totem) return totem;
        if (SummonData.ForActiveSkill(effect) is not { Corpse: false } definition) return null;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.AlternateMinion) != 0 || Monsters.Find(definition.Variety) is not { Supported: true } variety) return null;
        int ms = Get(Stat.BaseSkillEffectDuration);
        var groups = definition.Family == "VaalSkeleton" ? MonsterSkeletonArmy(Get) : null;
        int summonCount = groups?.Sum(group => group.Count) ?? SummonCount(definition, Get);
        if (summonCount == 0) return null;
        return new(variety.Row, summonCount, 0, false, catalog.CastTimeMs(effect) / 1000.0,
            catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000.0)
        {
            Groups = groups,
            Limit = definition.LimitStat == 0 ? 0 : Math.Max(0, Get(definition.LimitStat)),
            Lifetime = definition.Persistent || ms <= 0 ? double.PositiveInfinity : ms / 1000.0,
            AtTarget = true,
        };
    }

    /// <summary>The Maelström Cell boss's golems: SummonedSpecificMonsters 305-307 name no monster. Their
    /// GameObjectRegisterKeys (68-70) are those of the Cell daemon's 290, 292 and 294 (fire, cold, lightning), so that
    /// element's Void Constructs stand in (OUR choice, as for the daemon's waves).</summary>
    static SkillCatalog.MonsterSummonInfo? MaelstromGolemSummon(SkillCatalog catalog, int effect, byte level,
        string daemonSkill)
    {
        var stats = catalog.EffectStats(effect, level);
        int Get(uint key) => stats.FirstOrDefault(stat => stat.Item1 == key).Item2;
        int[] rows = [.. MapStrongboxes.SummonStandIns[daemonSkill]
            .Select(id => Monsters.Find(id) is { Supported: true } golem ? golem.Row : -1).Where(row => row >= 0)];
        int count = Get(Stat.NumberOfMonstersToSummon);
        if (rows.Length == 0 || count <= 0) return null;
        return new(rows[0], count, 0, Get(Stat.MonsterNoDropsOrExperience) != 0, catalog.CastTimeMs(effect) / 1000d,
            catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
        {
            Groups = [new(count, rows)],
            AtCaster = true, // their active skill is summon_specific_monsters_on_self
            PlacementRadiusPercent = Get(Stat.SummonSpecificMonstersRadiusPlusPct),
            LifeMorePct = Get(Stat.ActiveSkillMinionLifePlusPctFinal),
            DiesWithParent = Get(Stat.MinionDiesWhenParentDies) != 0,
            DiesWhenParentDeleted = Get(Stat.MinionDiesWhenParentDeleted) != 0,
        };
    }

    const string ParasiteTreeSpawner = "Metadata/Monsters/Monkeys/TreeMonkeySpawnerParasite";
    static readonly RuleTable<ServerLevels.Level, (int X, int Y)[]> ParasiteTrees = new();

    static (int X, int Y)? ParasiteTreeFor(Player player, (int X, int Y) from, double reach)
    {
        if (player.Layout.Level is not { } level) return null;
        var trees = ParasiteTrees.GetValue(level, static layout => layout.TileMonsterObjects.Concat(layout.RoomObjects)
            .Where(o => o.Type.Equals(ParasiteTreeSpawner, StringComparison.OrdinalIgnoreCase))
            .Select(o => (o.X, o.Y)).Distinct().ToArray());
        (int X, int Y)? closest = null;
        double nearest = reach;
        foreach (var tree in trees)
        {
            double distance = Dist(from, tree);
            if (distance > nearest || distance == nearest && closest.HasValue) continue;
            var at = player.Layout.Near(tree);
            if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
            closest = at;
            nearest = distance;
        }
        return closest;
    }

    static List<SkillCatalog.SummonGroup> MonsterSkeletonArmy(Func<uint, int> stat)
    {
        List<SkillCatalog.SummonGroup> groups = [];
        foreach (var (countStat, body, variants) in VaalSkeletonGroups)
        {
            int count = Math.Clamp(stat(countStat), 0, 200);
            if (count == 0) continue;
            List<int> rows = [];
            for (int variant = 1; variant <= variants; variant++)
                if (Monsters.Find(VaalSkeletonVariety(body, variant)) is { Supported: true } variety)
                    rows.Add(variety.Row);
            if (rows.Count > 0) groups.Add(new(count, [.. rows]));
        }
        return groups;
    }

    static bool IsSummonedVariety(SpawnedMonster monster, SkillCatalog.MonsterSummonInfo summon)
    {
        if (monster.Variety?.Row is not int row) return false;
        if (summon.Variety is >= 6962 and <= 6964 && row is >= 6962 and <= 6964) return true;
        if (row == summon.Variety)
        {
            // Both mercenary zombie skills use the same body, but keep separate limits.
            if (summon.FallsOnSpawn || summon.ActorScalePct != 0) return monster.Scripted == summon.FallsOnSpawn;
            return true;
        }
        if (summon.Groups is { } groups)
            foreach (var group in groups)
                if (Array.IndexOf(group.Varieties, row) >= 0) return true;
        return false;
    }

    static SkillCatalog.MonsterSummonInfo? BrutusCloneSummon(SkillCatalog catalog, int effect, byte level)
    {
        if (Monsters.Find("Metadata/Monsters/Brute/BossBruteUniqueMapClone") is not { } clone) return null;
        var stats = catalog.EffectStats(effect, level);
        int Get(uint key) => stats.FirstOrDefault(stat => stat.Item1 == key).Item2;
        int duration = Get(Stat.BaseSkillEffectDuration);
        if (duration <= 0) return null;
        return new(clone.Row, Math.Max(1, Get(Stat.NumberOfMonstersToSummon)), 0,
            NoRewards: true, catalog.CastTimeMs(effect) / 1000.0, catalog.CooldownMs(effect, level) / 1000.0)
        {
            Limit = Get(Stat.MaximumNumberOfSummonedDoubles),
            Lifetime = duration / 1000.0,
            DiesWithParent = true,
            KeepsAttack = true,
        };
    }

    static SkillCatalog.MonsterSummonInfo? SeaWitchSpawnSummon(SkillCatalog catalog, int effect, byte level)
    {
        if (Monsters.Find("Metadata/Monsters/Seawitch/SeaWitchSpawn") is not { } spawn) return null;
        var stats = catalog.EffectStats(effect, level);
        int Get(uint key) => stats.FirstOrDefault(stat => stat.Item1 == key).Item2;
        return new(spawn.Row, Math.Max(1, Get(Stat.NumberOfMonstersToSummon)),
            Get(Stat.SummonSpecificMonstersInFrontOffset), NoRewards: true,
            catalog.CastTimeMs(effect) / 1000.0, catalog.CooldownMs(effect, level) / 1000.0);
    }

    /// <summary>The water elementals of the Goddess of Purity, Asphyxia and the Torrent of Fear. The skill's stats give how many
    /// come at a use (<c>number_of_water_elementals_to_summon</c>: 2, the Torrent's 6) and how many the boss keeps
    /// (<c>number_of_water_elementals_allowed</c>: 4, the Torrent's 10), not the monster. The client has two summoned water
    /// elementals, "Pure Water": one casts Ice Nova when it dies, the weak one has no skill but its attack. The elementals of the
    /// Goddess and of Asphyxia in the maps cast Ice Nova when killed (the wiki), and both bosses use StatueSummonWaterElementals,
    /// so the skills without <c>alternate_minion</c> bring the first; MonsterSummonWaterElementals sets it to 1 and brings the
    /// weak one (ours). As the guessed boss summons did: 65 units ahead, no loot or experience, gone with the boss.</summary>
    static SkillCatalog.MonsterSummonInfo? WaterElementalSummon(SkillCatalog catalog, int effect, byte level)
    {
        var stats = NativeMonsterSkillStats(catalog, effect, level);
        int count = NativeMonsterStat(stats, Stat.NumberOfWaterElementalsToSummon);
        string id = NativeMonsterStat(stats, Stat.AlternateMinion) == 1
            ? "Metadata/Monsters/WaterElemental/SummonedWaterElementalWeak"
            : "Metadata/Monsters/WaterElemental/SummonedWaterElemental";
        if (count <= 0 || Monsters.Find(id) is not { Supported: true } elemental) return null;
        return BossMinionSummon(catalog, effect, level, elemental.Row, count) with
        {
            Limit = Math.Max(0, NativeMonsterStat(stats, Stat.NumberOfWaterElementalsAllowed)),
        };
    }

    /// <summary>The sand spitters of the Mother of the Hive and the Mutated Winterclaw. The skill's stats give how many come at a
    /// use by its level (<c>num_sandspitters_to_summon</c>: 2 to 5, 3 to 8, 3 to 5) and no limit; <c>alternate_minion</c> picks
    /// the monster (ours, by the client's names): none brings the Mother's own "SandSpitterEmergeMinionSideArea", 2 the
    /// crab's "SandSpitterColdFromShieldCrab" (1, the Dweller's minion, is the skill no monster holds).</summary>
    static SkillCatalog.MonsterSummonInfo? SandSpitterSummon(SkillCatalog catalog, int effect, byte level)
    {
        var stats = NativeMonsterSkillStats(catalog, effect, level);
        int count = NativeMonsterStat(stats, Stat.NumSandspittersToSummon);
        string? id = NativeMonsterStat(stats, Stat.AlternateMinion) switch
        {
            0 => "Metadata/Monsters/SandSpitterEmerge/SandSpitterEmergeMinionSideArea",
            1 => "Metadata/Monsters/SandSpitters/SandSpitterColdDwellerMinion",
            2 => "Metadata/Monsters/SandSpitters/SandSpitterColdFromShieldCrab",
            _ => null,
        };
        if (count <= 0 || id is null || Monsters.Find(id) is not { Supported: true } spitter) return null;
        return BossMinionSummon(catalog, effect, level, spitter.Row, count);
    }

    static SkillCatalog.MonsterSummonInfo BossMinionSummon(SkillCatalog catalog, int effect, byte level, int variety, int count)
    {
        double cast = catalog.CastTimeMs(effect) / 1000d;
        double cooldown = catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d;
        return new(variety, count, 65, NoRewards: true, cast > 0 ? cast : 1, cooldown > 0 ? cooldown : 14) { DiesWithParent = true };
    }

    static Dictionary<int, int> AfflictionSplitVarieties = [];

    static Dictionary<int, int> LoadAfflictionSplitDemons()
    {
        var result = new Dictionary<int, int>();
        foreach (var row in ClientTables.TableOrEmpty("AfflictionSplitDemons"))
            if (row.IntOrNull("MonsterVarietiesKey") is int variety)
                result[row.Int("Id")] = variety;
        return result;
    }

    static SkillCatalog.MonsterSummonInfo? AfflictionSplitSummon(SkillCatalog catalog, int effect, byte level)
    {
        if (AfflictionSplitVarieties.Count == 0) AfflictionSplitVarieties = LoadAfflictionSplitDemons();
        int effLevel = catalog.MaxLevelAt(effect, level);
        var stats = catalog.EffectStats(effect, effLevel);
        int Get(uint key) => stats.FirstOrDefault(stat => stat.Item1 == key).Item2;
        int alt = Get(Stat.AlternateMinion);
        if (!AfflictionSplitVarieties.TryGetValue(alt, out int varietyRow)) return null;
        int durationMs = Get(Stat.BaseSkillEffectDuration);
        return new(varietyRow, Math.Max(1, Get(Stat.NumberOfMonstersToSummon)), 0,
            NoRewards: true, catalog.CastTimeMs(effect) / 1000.0, catalog.CooldownMs(effect, effLevel) / 1000.0)
        {
            Limit = 1,
            Lifetime = durationMs > 0 ? durationMs / 1000.0 : 8.0,
            DiesWithParent = true,
            AtTarget = true,
        };
    }

    /// <summary>Metadata/Monsters/Monster.ot: base_number_of_totems_allowed 1 (traps 3, remote mines 5), every monster's.</summary>
    public const int MonsterTotemsAllowed = 1;

    // SkillTotemVariations: (SkillTotemsKey, TotemSkinId) → MonsterVarieties row.
    static Dictionary<(int Key, int Skin), int> TotemSkins = default!;

    static Dictionary<(int Key, int Skin), int> LoadTotemSkins()
    {
        var result = new Dictionary<(int, int), int>();
        foreach (var v in ClientTables.TableOrEmpty("SkillTotemVariations"))
            if (v.IntOrNull("MonsterVarietiesKey") is int row) result.TryAdd((v.Int("SkillTotemsKey"), v.Int("TotemSkinId")), row);
        return result;
    }

    /// <summary>A monster's totem skill (stats is_totem, or the SummonsTotem type: Siege Ballista) as a summon of its
    /// body, which then uses the skill (MonsterSummonInfo.Effect).
    /// <para>The body is SkillTotemVariations' row for the skill's ActiveSkills.SkillTotemId (12 for Siege Ballista's
    /// Snipe totems) or, for a skill that names none of its keys (22, as Fireball's, Wither's and Ensnaring Arrow's do),
    /// the player's generic totem of its kind (spell 3, ranged attack 2: Totems.Rules: TotemVariety), at the skin <c>totem_art_variation</c> names (the Rogue
    /// Exiles' 5: ZigguratTotem, SnipeZigguratTotem). It stands base_totem_duration (with totem_duration_+%), as many
    /// come at once as number_of_totems_summoned_in_formation, and the summoner keeps Monster.ot's one plus the skill's
    /// number_of_additional_totems_allowed. It rises where the summoner stands.</para></summary>
    public static SkillCatalog.MonsterSummonInfo? MonsterTotemOf(SkillCatalog catalog, int effect, byte level) =>
        MonsterTotemOf(catalog, effect, level, inheritedSkin: 0);

    static SkillCatalog.MonsterSummonInfo? MonsterTotemOf(SkillCatalog catalog, int effect, byte level, int inheritedSkin)
    {
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        // Non-totem monsters can share an ActiveSkill row with a player totem (e.g. Voidbearer FlamebearerFlameBlue
        // uses totem_fire_spray which has ActiveSkillType SummonsTotem even though is_totem == 0 and base_totem_duration == 0).
        bool isTotemSkill = Get(Stat.IsTotem) != 0 || Get(Stat.BaseSkillIsTotemified) != 0
            || (catalog.HasType(effect, "SummonsTotem") && Get(Stat.BaseTotemDuration) > 0);
        if (!isTotemSkill) return null;
        // Dominus' Chilling Bond totem casts the native bond, which links to an entity the server never creates: the client
        // crashed at 0x1401297ca a few seconds later (#1952, as the attack did: MavenNucleus.CombatEffect). DominusEncounter
        // raises its own safe totems.
        if (catalog.EffectId(effect)?.StartsWith("DominusChillingBond", StringComparison.Ordinal) == true) return null;
        int? skillKey = ClientTables.TableOrNull("GrantedEffects")?.Row(effect)?.IntOrNull("ActiveSkill") is int active
            ? ClientTables.TableOrNull("ActiveSkills")?.Row(active)?.IntOrNull("SkillTotemId") : null;
        int skin = Get(Stat.TotemArtVariation) is int ownSkin and not 0 ? ownSkin : inheritedSkin;
        // As the player's (Totems.Rules: TotemVariety): a spell totem is the intelligence one (3), a ranged attack
        // totem (is_ranged_attack_totem: Ensnaring Arrow's ballista) the dexterity one (2).
        int key = skillKey is int k && TotemSkins.ContainsKey((k, skin)) ? k
            : catalog.IsSpell(effect) ? 3 : Get(Stat.IsRangedAttackTotem) != 0 ? 2 : -1;
        if (!TotemSkins.TryGetValue((key, skin), out int body) || Monsters.Find(body.ToString()) is not { Supported: true }) return null;
        double seconds = Get(Stat.BaseTotemDuration) / 1000.0 * Math.Max(0, 100 + Get(Stat.TotemDurationPlusPct)) / 100;
        int ring = effect == MercenaryRingBallista && Get(Stat.TotemFireInFormation) != 0
            ? Get(Stat.ActiveSkillSummonXTotemsInRingOverride) : 0;
        int count = ring > 0 ? ring : Math.Max(1, Get(Stat.NumberOfTotemsSummonedInFormation));
        return new(body, count, 0, true, catalog.CastTimeMs(effect) / 1000.0,
            catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000.0)
        {
            Limit = ring > 0 ? ring : MonsterTotemsAllowed + Get(Stat.NumberOfAdditionalTotemsAllowed),
            Lifetime = seconds > 0 ? seconds : double.PositiveInfinity,
            AtTarget = ring > 0,
            Effect = effect,
            FillTotemFormation = Get(Stat.SummonYourMaximumNumberOfTotemsInFormation) != 0,
            ParentActivationRange = Math.Max(0, Get(Stat.AncestorTotemParentActiviationRange)),
        };
    }

    // Whether a body is one of a summon's living monsters. The risen ones and those buried waiting to rise both count.
    static bool LivingSummonOf(SpawnedMonster m, uint summoner, SkillCatalog.MonsterSummonInfo summon) =>
        m.SummonerId == summoner && !m.Dead && m.Life > 0 && IsSummonedVariety(m, summon);

    /// <summary>How many of a summon's monsters its summoner has alive, the buried ones included. In the area's
    /// frame.</summary>
    public static int LivingSummonsLocked(Player player, uint summoner, SkillCatalog.MonsterSummonInfo summon) =>
        LivingSummonsLocked(player, summoner, summon, cachedAreaLists: false);

    internal static int LivingSummonsLocked(Player player, uint summoner, SkillCatalog.MonsterSummonInfo summon, bool cachedAreaLists)
    {
        if (!cachedAreaLists) player.Area.SyncLivingMonsters();
        var summons = player.Area.LivingSummons;
        int count = 0;
        for (int i = 0; i < summons.Count; i++)
            if (LivingSummonOf(summons[i].Monster, summoner, summon)) count++;
        foreach (var (_, buried) in player.Area.DormantRoster)
            if (LivingSummonOf(buried, summoner, summon)) count++;
        return count;
    }

    /// <summary>In the area's frame: the summoner's living minions of a variety beyond its limit, oldest (lowest
    /// object id) first, to make room for <paramref name="incoming"/> more.</summary>
    static List<uint> SurplusMinionsLocked(Player player, uint summoner, SkillCatalog.MonsterSummonInfo summon, int incoming)
    {
        if (summon.Limit <= 0) return [];
        var living = player.Area.Monsters.Concat(player.Area.DormantRoster)
            .Where(p => LivingSummonOf(p.Value, summoner, summon)).Select(p => p.Key).Order().ToList();
        int surplus = living.Count + Math.Min(incoming, summon.Limit) - summon.Limit;
        return surplus > 0 ? living.GetRange(0, Math.Min(surplus, living.Count)) : [];
    }

    /// <summary>Takes summoned monsters out of the area (as a player's expired minion is: Golems.RemoveGolemLocked).</summary>
    static Task RetireSummonedMonsters(Player player, IReadOnlyCollection<uint> ids, string why) =>
        RetireSummonedMonsters(player, player.Area, player.Instance, ids, why);

    static async Task RetireSummonedMonsters(Player player, GameArea area, InstanceState? instance,
        IReadOnlyCollection<uint> ids, string why)
    {
        List<uint> gone = [];
        foreach (uint id in ids)
            if (area.Monsters.Remove(id, out var m) || area.DormantRoster.Remove(id, out m))
            {
                m.LifeShare = null;   // taken away, not killed: its summoner pays nothing
                m.Dead = true; m.Life = 0; m.ActionGeneration++;
                (instance ?? player.Instance)?.World.MonsterOrigins.TryRemove(id, out _);
                gone.Add(id);
            }
        if (gone.Count == 0) return;
        var ownerInstance = instance ?? player.Instance;
        var sender = ownerInstance is null ? null : AreaViewer(player, ownerInstance, area);
        if (sender is not null)
            foreach (uint id in gone)
                await SendWorldRemoval(sender, id, $"0x0013 summoned monster 0x{id:x} {why}");
        else
            foreach (uint id in gone)
            {
                var remove = InstanceProtocol.RemoveObject(id);
                void Record(GameArea world) => world.Objects.RecordDirect(id, remove, AreaDelta.Kind.Remove, player);
                if (area.Driven && !area.Owned) area.Defer(Record);
                else Record(area);
            }
    }

    /// <summary>The summoned monsters whose duration has run out leave (MonsterSummonInfo.Lifetime).</summary>
    static Task ExpireSummonedMonsters(Player player)
    {
        double now = AreaTime(player);
        // Made only when something runs out: an AI pass calls this.
        List<uint>? expired = null;
        foreach (var (id, m) in player.Area.Monsters)
            if (m.ExpiresAt <= now && !m.Dead) (expired ??= []).Add(id);
        // A buried one's time runs while it waits to rise.
        double next = double.PositiveInfinity;
        foreach (var (id, m) in player.Area.DormantRoster)
            if (m.Dead) continue;
            else if (m.ExpiresAt <= now) (expired ??= []).Add(id);
            else next = Math.Min(next, m.ExpiresAt);
        Roster(player.Area).DormantNextExpiry = next;
        return expired is null ? Task.CompletedTask
            : RetireSummonedMonsters(player, expired, "expires");
    }
}

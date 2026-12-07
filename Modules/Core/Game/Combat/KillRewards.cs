using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

// Unified monster kill-reward & NoRewards funnel shared across melee/AoE/DoT (Combat.cs), projectiles
// (ProjectileReactions.cs), minions/accepted hits (MinionOutcomes.cs), and party kill shares (SharedKills.cs).
public static partial class Game
{
    /// <summary>Whether a monster gives no experience, loot, or gold (either instance-flagged
    /// <see cref="SpawnedMonster.NoRewards"/> or species mod <see cref="BossMods.NoRewards"/>).</summary>
    public static bool MonsterGivesNoRewards(SpawnedMonster m) =>
        m.NoRewards || BossMods.NoRewards(m.Variety);

    static bool MonsterGrantsKillFlaskCharges(SpawnedMonster monster) =>
        (!MonsterGivesNoRewards(monster) || monster.Variety?.Id == PenancePhantasmVariety)
            && monster.Effects[Stat.MonsterGrantsNoFlaskCharges] == 0;

    // A kill with none of these effects costs the same single stat read as Adrenaline alone.
    // Refresh after a grant so a later effect still sees any newly active conditional stats.
    static bool GrantKillBuffsLocked(Player player, SpawnedMonster monster, bool meleeKill, double now, Random random,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (player.PlayerLife == 0 || player.RageRetired) return false;
        var stats = PlayerStatValues(player);
        if (ArcaneSurgeOnKillLocked(player, now, random, stats)) stats = PlayerStatValues(player);
        if (FortificationOnMeleeKillLocked(player, monster, meleeKill, now, stats, skillStats)) stats = PlayerStatValues(player);
        return AdrenalineOnKillLocked(player, now, stats);
    }

    /// <summary>Death Rush (<c>gain_adrenaline_for_X_seconds_on_kill</c>): grants timed Adrenaline on kill when not
    /// already active, applies Champion on-gain-Adrenaline effects if present, and returns true when Adrenaline started
    /// so the caller can publish <see cref="SendWardBreak"/>.</summary>
    public static bool AdrenalineOnKillLocked(Player player, double now, IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (player.PlayerLife == 0 || player.RageRetired) return false;
        var resolved = stats ?? PlayerStatValues(player);
        int seconds = resolved.GetValueOrDefault(Stat.GainAdrenalineForXSecondsOnKill);
        if (seconds <= 0 || player.WardBreak.Adrenaline(now)) return false;
        if (!player.WardBreak.GrantAdrenaline(now, seconds * 1000, Stat.GainAdrenalineForXSecondsOnKill)) return false;
        ApplyOnGainAdrenalineEffectsLocked(player, now, resolved);
        EnsureWardBreakPools(player);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }

    /// <summary>Grants Arcane Surge on kill when <c>gain_arcane_surge_on_kill_chance_%</c> succeeds.</summary>
    public static bool ArcaneSurgeOnKillLocked(Player player, double now, Random random,
        IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (player.PlayerLife == 0 || player.RageRetired) return false;
        var resolved = stats ?? PlayerStatValues(player);
        int chance = resolved.GetValueOrDefault(Stat.GainArcaneSurgeOnKillChancePct);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, random)) return false;
        GainArcaneSurgeLocked(player, now);
        return true;
    }

    /// <summary>Grants explicit Fortification stacks on melee kill against a Rare or Unique monster.</summary>
    public static bool FortificationOnMeleeKillLocked(Player player, SpawnedMonster killed, bool meleeKill,
        double now, IReadOnlyDictionary<uint, int>? stats = null) =>
        FortificationOnMeleeKillLocked(player, killed, meleeKill, now, stats, skillStats: null);

    static bool FortificationOnMeleeKillLocked(Player player, SpawnedMonster killed, bool meleeKill, double now,
        IReadOnlyDictionary<uint, int>? stats, IReadOnlyDictionary<uint, int>? skillStats)
    {
        if (!meleeKill || killed.MeleeKillFortificationGranted || player.PlayerLife == 0 || player.RageRetired
            || killed.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return false;
        var resolved = stats ?? PlayerStatValues(player);
        int Get(uint key) => ActorScale.Saturate((long)resolved.GetValueOrDefault(key) + (skillStats?.GetValueOrDefault(key) ?? 0));
        int count = Get(Stat.GainXFortificationOnKillingRareOrUniqueMonster);
        if (count <= 0 || Get(FortificationSession.CannotGain) != 0) return false;
        var session = FortificationOf(player);
        bool wasFortified = session.Read(now).Current > 0;
        if (!session.GrantFromMeleeKill(now, count, Get)) return false;
        killed.MeleeKillFortificationGranted = true;
        if (!wasFortified && session.Value.Current > 0) EnsureFortificationPools(player);
        AfterFortificationGainLocked(player, resolved);
        return true;
    }

    /// <summary>Whether a monster drops no items or gold (includes <see cref="BossMods.NoDrops"/> and the tutorial zombie).</summary>
    public static bool MonsterGivesNoItems(SpawnedMonster m) =>
        m.NoRewards || BossMods.GivesNoItems(m.Variety) || m.Variety?.Id is TutorialObjects.Zombie or BossForms.MaelstromFirst;

    /// <summary>Computes solo/party-scaled player XP and gem XP for a kill, uniformly honouring
    /// <see cref="MonsterGivesNoRewards"/> and species XP bonuses (<c>MonsterActBoss*</c> / <c>MonsterQuestBoss*</c>).</summary>
    public static (uint Xp, uint GemXp) ComputeKillExperience(Player player, SpawnedMonster m,
        MonsterCatalog.Variety variety, MonsterInfo modMonster, double partyShare)
    {
        if (MonsterGivesNoRewards(m) || Monsters.BaseExperience(variety, m.Level) is not int baseXp)
            return (0, 0);
        long xpBonus = Math.Max(0, m.Effects.SpeciesExperienceBonusPct(m.Rarity))
            + (long)m.Effects[Stat.MapAbyssMonsterExperiencePlusPct];
        int xpMultiplier = xpBonus == 0 ? variety.ExperienceMultiplier
            : (int)Math.Clamp(Math.Round(variety.ExperienceMultiplier * (1 + xpBonus / 100.0)), 0, int.MaxValue);
        var experience = KillExperience(PlayerOf(player), modMonster, baseXp, xpMultiplier, m.Rarity,
            player.Pools.Level, m.Level, partyShare);
        return NativeAreaRule(player.Layout.Hash, Stat.MapNoExperienceGain) > 0
            || MapModsOf(player)?.Get(Stat.MapNoExperienceGain) > 0
            ? (0u, experience.Gems) : experience;
    }

    /// <summary>Call BEFORE committing kill quest flags or quest item drops: returns true if this kill advances a
    /// first-time campaign kill objective for <paramref name="player"/> (<c>On.Killed</c>, <c>On.KilledAll</c> when
    /// the last boss in the group falls, Act 10 Kitava's Heart before <see cref="Quests.EndGameAvailable"/> is earned,
    /// or <c>On.Drops</c> for a needed quest item like Hailrake's Medicine Chest / Weaver's Maligaro's Spike).</summary>
    public static bool HasUnsetKillQuestFlag(Player player, string varietyId)
    {
        var flags = QuestFlagsOnKill(player, varietyId);
        for (int i = 0; i < flags.Count; i++)
            if (!player.Character.HasQuestFlag(flags[i])) return true;

        // Multi-boss fights (Solaris & Lunaris, Gemling Legion, Vastiri Desert, etc.): grant on the final boss kill.
        foreach (var rule in QuestsOf(player).KilledAllOf(player.Layout.Id, varietyId))
        {
            bool anyUnset = false;
            foreach (string flag in rule.Flags)
                if (!player.Character.HasQuestFlag(flag)) { anyUnset = true; break; }
            if (!anyUnset) continue;
            bool anyOtherAlive = false;
            foreach (var other in player.Area.Monsters.Values)
            {
                if (!other.Dead && other.Life > 0 && other.Variety is { } v && rule.Varieties.Contains(v.Id))
                { anyOtherAlive = true; break; }
            }
            if (!anyOtherAlive) return true;
        }

        // Act 10 Kitava (The Feeding Trough): EndGameAvailable is set by the encounter controller after KitavaFinalHeart dies.
        if (player.Layout.Id == "2_10_6" && varietyId == "Metadata/Monsters/KitavaBoss/KitavaFinalHeart"
            && !player.Character.EarnedQuestFlag(Quests.EndGameAvailable))
            return true;

        // Quest-item drop bosses (e.g. Hailrake -> Medicine Chest, The Weaver -> Maligaro's Spike).
        foreach (string itemId in QuestDropsOnKill(player, varietyId))
        {
            if (ItemsFor(player).Find(itemId) is not { Supported: true } type || type.Id != itemId) continue;
            bool carried = QuestItems.Carried(ItemsOf(player)).Any(c => c.Item.Item.TypeHash == type.Hash);
            bool onGround = player.Instance.Ground.All().Any(e => e.Item.Item.TypeHash == type.Hash
                && QuestDropVisibleTo(player, e.Id));
            if (QuestItems.Drops(type.Quest, f => ClientHasQuestFlag(player, f), carried, onGround, lqf => player.Character.LeagueQuestFlags.Contains(lqf)))
                return true;
        }

        return false;
    }

    /// <summary>Whether this kill is Act 1 Twilight Strand Hillock (eligible for curated starter drop).</summary>
    public static bool IsTwilightStrandHillock(string areaId, string varietyId) =>
        areaId == TutorialObjects.Strand
        && varietyId is "Metadata/Monsters/ZombieBoss/ZombieBossHillockNormal" or "Metadata/Monsters/ZombieBoss/ZombieBossHillock";

    // Final killable Act Boss varieties whose second form does not repeat the Form 1 MonsterActBoss* mod row.
    static readonly HashSet<string> FinalActBossVarieties = new(StringComparer.Ordinal)
    {
        "Metadata/Monsters/Seawitch/BossMerveil2",
        "Metadata/Monsters/IncaShadowBoss/BossIncaShadow",
        "Metadata/Monsters/Dominusdemon/Dominusdemon",
        "Metadata/Monsters/Malachai/MalachaiBoss2",
        "Metadata/Monsters/BrineKing/BrineKing",
        "Metadata/Monsters/VaalSpiderGod/Arakaali",
        "Metadata/Monsters/LunarisSolaris/Solaris",
        "Metadata/Monsters/LunarisSolaris/Lunaris",
        "Metadata/Monsters/UnholyTrio/UnholyTrio",
        "Metadata/Monsters/KitavaBoss/KitavaFinal",
        "Metadata/Monsters/KitavaBoss/KitavaFinalHeart",
    };

    /// <summary>Classifies a unique campaign boss for first-kill bonus loot (<see cref="ItemDrops.RollBossFirstKillBonus"/>).
    /// Returns null for non-bosses, Twilight Strand Hillock (uses <see cref="ItemDrops.RollHillockStarterDrop"/>), and
    /// map bosses.</summary>
    public static bool? ClassifyFirstKillCampaignBoss(Player player, MonsterCatalog.Variety variety)
    {
        if (MapDevices.IsMapArea(player.Layout.Hash)) return null;
        if (IsTwilightStrandHillock(player.Layout.Id, variety.Id)) return null;
        if (BossMods.IsActBoss(variety) || FinalActBossVarieties.Contains(variety.Id)) return true;
        if (BossMods.IsQuestBoss(variety)) return false;
        if (BossKits.IsCampaignBoss(variety)) return false;
        return null;
    }

    /// <summary>Unified monster loot roll across Combat, Projectiles, and Minions: wires area-scoped campaign Divination
    /// Cards, overlevel currency/card penalty, curved IIR/IIQ gold scaling, Twilight Strand Hillock starter drops,
    /// first-kill Act/Quest boss bonuses, King in the Mists / Encounter Jewels / Party Currency / Map drops,
    /// and mod hooks.</summary>
    public static IReadOnlyList<ItemDrops.Drop> RollKillLoot(Player player, SpawnedMonster m, (int X, int Y) at,
        Random rng, bool firstBossKill = false) => RollKillLoot(player, m, at, rng, firstBossKill, award: false);

    static IReadOnlyList<ItemDrops.Drop> RollKillLoot(Player player, SpawnedMonster m, (int X, int Y) at,
        Random rng, bool firstBossKill, bool award)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0") return [];
        if (MonsterGivesNoItems(m)) return [];
        // "Monsters drop no Items" (map_monster_no_drops, a Valdo modifier).
        if (MapModsOf(player)?.Get(Stat.MapMonsterNoDrops) > 0) return [];
        if (!GameEvents.AllowsLoot(player)) return [];

        var lootStats = PlayerStatValues(player);
        var league = LeagueFor(player);
        var balance = league.Rules;
        var modded = GameEvents.RunDrops(player, ModMonster(m, at), preview: !award, sourceMonster: m);
        int areaLevel = ServerLevels.AreaLevel(player.Layout.Id) is > 0 and var al ? al : m.Level;
        var loot = LootModifiersOf(player, m, areaLevel, at);
        int iir = loot.MonsterIncreasedRarityPct;
        bool noMaps = m.Effects[Stat.MonsterNoMapDrops] > 0
            || m.Rarity != MonsterRarity.Rare && m.Effects[Stat.MonsterNoMapDropsIfNotRare] > 0;
        var mapMods = MapModsOf(player);
        bool isBoss = m.Rarity == MonsterRarity.Unique && m.Variety is { } variety
            && (variety.BossHealthBar || BossMods.IsActBoss(variety) || BossMods.IsQuestBoss(variety)
                || BossKits.IsCampaignBoss(variety) || FinalActBossVarieties.Contains(variety.Id));
        List<ItemDrops.Drop> drops = [];

        // The King in the Mists always drops one of four uniques, plus its support gems and card.
        if (KingInMists.IsBoss3(m.Variety))
        {
            drops.AddRange(DropsFor(player).KingInMists(m.Level, rng));
            if (KingInMists.RollRitualCorpse(m.Level, rng) is { } corpse) drops.Add(corpse);
        }

        if (modded is not { Cancel: true })
        {
            bool sirusClaimed = Sirus.ClaimRewards(player, m, award);
            if (m.Rarity == MonsterRarity.Unique && m.Variety is { } boss)
            {
                // The Incarnations' encounter-only uniques drop through AtlasBosses.Drops alone.
                if (!AtlasBosses.IsFear(boss) && !AtlasBosses.IsDread(boss))
                    drops.AddRange(DropsFor(player).EncounterJewels(boss.Id, m.Level, rng, DropDataProvider.Default.Current));
                // Roll world.db drop_boss_items (fragments, crests, memory echoes, Uber fragments, boss-only currency,
                // and boss unique pools), skipping bosses owned by dedicated module drop handlers.
                bool hasDedicatedDrops = KingInMists.IsBoss3(boss)
                    || Sirus.OwnsKill(player, boss) && !sirusClaimed // his loot rolls from drop_boss_pools once, on the final phase
                    || boss.Id.StartsWith("Metadata/Monsters/LeagueHarvest/", StringComparison.Ordinal);
                if (!hasDedicatedDrops)
                {
                    // Uber pinnacles run at area level 85+; Uber Atziri is Alluring Abyss (MapAtziri2, area level 80).
                    // Regular Uber Elder (MapWorldsElderArenaUber, area level 84) is distinct from Uber Uber Elder (level 85).
                    // T17 Nightmare map bosses scale their Uber Boss Fragment drops with Area IIQ (map_is_uber_map).
                    // A gauntlet's Incarnation drops its own Incarnation's pool.
                    string dropBossId = AtlasBosses.IsFear(boss)
                        ? (AtlasBosses.IsFearUber(boss) ? AtlasBosses.FearBossUber : AtlasBosses.FearBoss)
                        : AtlasBosses.IsDread(boss)
                            ? (AtlasBosses.IsDreadUber(boss) ? AtlasBosses.DreadBossUber : AtlasBosses.DreadBoss)
                            : boss.Id;
                    bool isUber = areaLevel >= 85 || player.Layout.Id == "MapAtziri2";
                    double bossFragIiq = (mapMods?.Get(Stat.MapIsUberMap) ?? 0) > 0 ? loot.AreaQuantityFactor : 1.0;
                    drops.AddRange(DropsFor(player).BossDrops(dropBossId, m.Level, rng, isUber: isUber,
                        snapshot: DropDataProvider.Default.Current, fragmentQuantityFactor: bossFragIiq));
                }
                if (IsTwilightStrandHillock(player.Layout.Id, boss.Id))
                {
                    drops.AddRange(DropsFor(player).RollHillockStarterDrop(player.Character.ClassRow, rng));
                }
                else if (firstBossKill && ClassifyFirstKillCampaignBoss(player, boss) is bool actBoss)
                {
                    var bossContext = DropContext.BossBonus(boss.Id, player.Layout.Id,
                        leagueId: league.Id, hardMode: league.HardMode);
                    drops.AddRange(DropsFor(player).RollBossFirstKillBonus(m.Level, rng, actBoss: actBoss,
                        increasedRarity: iir, rarityMultiplier: balance.EquipmentRarityMultiplier * (modded?.Rarity ?? 1),
                        context: bossContext));
                }
            }

            var map = MapRunOf(player);
            double scarabQuantity = MapScarabQuantity(mapMods, m);
            int mapTier = map?.Area.Tier ?? 0;
            string cardArea = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, mapMods, rng);
            double dropPenalty = loot.CurrencyAndCardPenalty;
            var killContext = DropContext.MonsterKill(m.Rarity, isBoss, m.Variety?.Id,
                areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
            var catMults = CategoryMultipliersFor(m, mapMods, loot) with { ScarabStackSize = OrdinaryMapScarabStackSize };
            // Party bonus multiplies regular monster drops (Currency +100%/player, armour/jewellery/gems +23%/player, Uniques +50%/player in total; cards stay solo) — NEVER Map drops.
            drops.AddRange(DropsFor(player).Roll(
                m.Level, m.Rarity, rng, iir,
                balance.ItemDropMultiplier * (modded?.Quantity ?? 1) * loot.MonsterQuantityWithPartyFactor,
                balance.EquipmentRarityMultiplier * (modded?.Rarity ?? 1),
                mapTier, mapMods, cardArea, scarabQuantity,
                characterLevel: player.Pools.Level,
                areaLevel: areaLevel, weights: modded?.Weights, context: killContext,
                equipmentLevelBonus: Math.Max(0, m.Mods.Effects[Stat.MonsterDropHigherLevelGear] - ItemDrops.ItemLevelBonus(m.Rarity)),
                secondaryCardArea: map?.Area.SecondaryDivinationCardArea, categoryMultipliers: catMults));
            if (!noMaps && RollMapDropForKill(player, m.Level, m.Rarity, mapTier, rng, modded?.MapRelated ?? 1, award) is { } mapDrop)
            {
                if (award && mapDrop.Type.Id == "Metadata/Items/Maps/MapKeyNightmareBoss" && player.Instance is not null)
                    Interlocked.Increment(ref LootStateOf(player.Instance).NightmareMapsDropped);
                drops.Add(mapDrop);
                if (mapDrop.Type.Class != ItemDrops.GoldClass && mapMods is not null && mapMods.Get(Stat.MapDroppedMapsAreDuplicatedChancePermillage) is int dupPerm and > 0
                    && rng.Next(1000) < dupPerm)
                    drops.Add(mapDrop with { Item = mapDrop.Item });
            }
            if (!noMaps)
            {
                if (RollVividMemoriesMap(player, m, map, mapMods, rng) is { } memory)
                    drops.Add(memory);
                AddGuardianMapDrops(player, m, at, map, mapMods, rng, award, drops);
            }
            // Gold scales with Player+Area+Monster(normalized excess)+League IIQ/IIR, Party Currency (+100%/player),
            // map quality (+2%/quality per GameConstants.GoldPlusPercentPerQuality), and native gold stats.
            double goldIirFactor = Math.Max(0.0, 100.0 + loot.EffectivePlayerIirPct) / 100.0
                * loot.AreaRarityFactor
                * Math.Min(3.0, Math.Max(0.0, loot.MonsterIirFactor))
                * Math.Max(0.0, modded?.Rarity ?? 1.0);
            int goldIir = (int)Math.Round((goldIirFactor - 1.0) * 100.0);
            double goldStatMult = Math.Max(0.0, 1.0 + (lootStats.GetValueOrDefault(Stat.ItemFoundGoldPlusPct)
                    + lootStats.GetValueOrDefault(Stat.KilledMonsterDroppedGoldPlusPct)
                    + (mapMods?.Get(Stat.MapGoldFoundPlusPct) ?? 0)
                    + (mapMods?.Quality ?? 0) * 2) / 100.0)
                * Math.Max(0.0, 1.0 + m.Effects[Stat.MonsterDroppedGoldPlusPct] / 100.0);
            double goldQty = loot.PlayerQuantityFactor * loot.AreaQuantityFactor * loot.SafePartyCurrencyFactor
                * Math.Min(4.0, Math.Max(0.0, loot.MonsterIiqFactor)) * Math.Max(0.0, modded?.Quantity ?? 1.0);
            if (DropsFor(player).Gold(
                m.Level, m.Rarity, rng,
                balance.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier * (modded?.Gold ?? 1) * goldStatMult,
                increasedRarity: goldIir,
                quantityFactor: goldQty) is { } gold)
                drops.Add(gold);
            if (RandomRolls.Chance(lootStats.GetValueOrDefault(Stat.AdditionalScrollOfWisdomDropChancePct), 100, rng)
                && ItemsFor(player).Find("Metadata/Items/Currency/CurrencyIdentification") is { Supported: true } wisdom)
                drops.Add(new(ItemCatalog.Create(wisdom) with { StackSize = 1 }, wisdom));
            var mapCurrencyContext = DropContext.MapCurrency(m.Rarity, isBoss, m.Variety?.Id,
                areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
            drops.AddRange(ExtraDropsFromMap(player, m.Level, m.Rarity, rng, modded?.Weights, cardArea, mapTier, dropPenalty, mapCurrencyContext, loot, catMults, m.DropsAreaCard));
            // The Atlas "map boss drops ..." stats belong to the map's own boss, not to every unique in the map (rogue
            // exiles, league uniques).
            if (m.Rarity == MonsterRarity.Unique && mapTier > 0 && MapEssences.IsMapBoss(player, m.Variety))
                drops.AddRange(AtlasBossExtraDrops(player, m.Level, mapTier, cardArea, rng, modded?.Weights, award));
        }

        if (modded is { Stacks.Count: > 0 }) drops.AddRange(ModStacks(player, modded));
        drops = ModdedDrops(player, modded, drops, m.Level, m.Rarity, iir, balance.EquipmentRarityMultiplier, rng);
        drops.AddRange(MadeDrops(player, modded));
        modded?.ApplyTransforms(drops);
        if (noMaps) drops.RemoveAll(d => d.Type.Class is "Map" or "MapKey");
        if (MapBeyond.CorruptsDrops(player, m.Variety?.Id)) CorruptDrops(player, drops, 100, rng);
        else if (mapMods is not null)
        {
            int corruptionChance = m.Rarity switch
            {
                MonsterRarity.Rare => mapMods.Get(Stat.MapRareMonsterItemsDropCorruptedPct),
                // map_unique_monsters_drop_corrupted_items (Mods 6234; the client's stat 5161 is a flag, Semantics 4, "Unique Monsters drop Corrupted Items"): the same as stat 19193 at 100.
                MonsterRarity.Unique => mapMods.Get(Stat.MapUniqueMonstersDropCorruptedItems) != 0 ? 100 : mapMods.Get(Stat.MapUniqueMonsterItemsDropCorruptedPct),
                _ => 0,
            };
            if (corruptionChance > 0) CorruptDrops(player, drops, corruptionChance, rng);
        }
        int monsterCorruptionChance = m.Effects[Stat.MonsterAllDroppedItemsAreCorruptedPct];
        if (monsterCorruptionChance > 0) CorruptDrops(player, drops, monsterCorruptionChance, rng);
        if (m.Effects[Stat.DroppedItemsAreFullyLinked] > 0)
            for (int i = 0; i < drops.Count; i++)
                if (drops[i] is { Item: { Mirrored: false, Sockets.Count: > 1 } item } drop)
                    drops[i] = drop with { Item = item with { Links = [(byte)item.Sockets.Count] } };
        if (lootStats.GetValueOrDefault(Stat.MagicItemsDropIdentified) != 0)
            for (int i = 0; i < drops.Count; i++)
                if (drops[i].Item is { Rarity: ItemRarity.Magic, Identified: false } magic)
                    drops[i] = drops[i] with { Item = magic with { Identified = true } };
        var stacked = ItemDrops.Stacked(drops);
        if (award) modded?.Award();
        return stacked;
    }

    static void AddGuardianMapDrops(Player player, SpawnedMonster monster, (int X, int Y) at, MapDevice.Run? run,
        MapMods? mods, Random rng, bool award, List<ItemDrops.Drop> drops)
    {
        if (run is not { Atlas: true, Area.Tier: >= 14 } || monster.Rarity != MonsterRarity.Unique
            || mods is null || mods.Get(Stat.MapMonsterNoMapDrops) > 0 || player.Instance is not { } instance) return;

        int shaper = mods.Get(Stat.MapBossChanceToDropAdditionalShaperGuardianMapPermyriad);
        int elder = mods.Get(Stat.MapBossChanceToDropAdditionalElderGuardianMapPermyriad);
        const string rolled = "Atlas.GuardianMapsRolled";
        if ((shaper <= 0 && elder <= 0) || instance.ContentState.ContainsKey(rolled)
            || !GameEvents.IsMapCompletionKill(player, run.Area.Id, ModMonster(monster, at))
            || (award && !instance.ContentState.TryAdd(rolled, "1"))) return;

        var items = ItemsFor(player);
        bool dropShaper = RandomRolls.Chance(shaper, 10_000, rng);
        bool dropElder = RandomRolls.Chance(elder, 10_000, rng);
        if (dropShaper && items.Find("Metadata/Items/Maps/MapKeyShaperGuardian") is { Supported: true } shaperKey)
            Add(shaperKey);
        if (dropElder && items.Find("Metadata/Items/Maps/MapKeyTier16") is { Supported: true } elderKey
            && items.Mods.ById("MapElderContainsBossAny___") is { } guardian)
            Add(elderKey, guardian.Roll(ModSection.Implicit, rng));

        void Add(ItemCatalog.BaseType type, ItemMod? guardian = null)
        {
            var item = ItemCatalog.Create(type, random: rng);
            if (guardian is not null) item = item with { Mods = [.. item.Mods, guardian] };
            drops.Add(new(item with { ItemLevel = (byte)Math.Clamp(Math.Max(type.DropLevel, monster.Level), 1, 100) }, type));
        }
    }

    static readonly string[] VividMemoriesMaps =
        ["Cortex", "Altered Distant Memory", "Augmented Distant Memory", "Twisted Distant Memory", "Rewritten Distant Memory"];

    static ItemDrops.Drop? RollVividMemoriesMap(Player player, SpawnedMonster monster, MapDevice.Run? run, MapMods? mods,
        Random rng)
    {
        if (run is not { Atlas: true, Area.IsMapArea: true, Area.IsUniqueMapArea: false }
            || monster.Rarity != MonsterRarity.Unique || monster.Variety is not { } boss || mods is null
            || mods.Get(Stat.MapMonsterNoMapDrops) > 0) return null;
        int chance = mods.Get(Stat.MapBossSynthesisMapDropAdditionalChancePermyriad);
        if (chance <= 0 || !CompletionBosses(run.Area.Id).Contains(boss.Row) || !RandomRolls.Chance(chance, 10_000, rng))
            return null;

        var drops = DropsFor(player);
        var uniques = UniquesFor(player);
        var items = ItemsFor(player);
        List<(ItemDrops.Drop Drop, double Weight)> candidates = [];
        double total = 0;
        foreach (string name in VividMemoriesMaps)
        {
            if (uniques.NamedMap(name) is not { } item || items.ByHash(item.TypeHash) is not { Supported: true } type)
                continue;
            double weight = drops.UniqueWeight(name);
            if (weight <= 0) continue;
            candidates.Add((new(item, type), weight));
            total += weight;
        }
        if (candidates.Count == 0) return null;
        double roll = rng.NextDouble() * total;
        foreach (var candidate in candidates)
        {
            roll -= candidate.Weight;
            if (roll < 0) return candidate.Drop;
        }
        return candidates[^1].Drop;
    }

    /// <summary>Scatters a dropped item 3 to 6 cells around <paramref name="at"/>, falling back to <paramref name="at"/>
    /// if the scattered cell is unwalkable.</summary>
    public static (int X, int Y) ScatterDropPosition(Player player, (int X, int Y) at, Random rng)
    {
        double angle = rng.NextDouble() * Math.Tau, radius = 3 + rng.NextDouble() * 3;
        int x = at.X + (int)Math.Round(Math.Cos(angle) * radius);
        int y = at.Y + (int)Math.Round(Math.Sin(angle) * radius);
        if (player.Layout.Walkable is { } walks && !walks(x, y)) return at;
        return (x, y);
    }
}

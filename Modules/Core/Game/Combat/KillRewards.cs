using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

// Unified monster kill-reward & NoRewards funnel shared across melee/AoE/DoT (Combat.cs), projectiles
// (ProjectileReactions.cs), minions/accepted hits (MinionOutcomes.cs), and party kill shares (SharedKills.cs).
public static partial class Game
{
    static readonly string[] StunAdrenalineInputs = ["stun_seconds", "ms_per_100"];

    static void AddPactBossRewards(Player player, string bossId, int level, List<ItemDrops.Drop> drops, Random rng)
    {
        string? pact = bossId switch
        {
            "Metadata/Monsters/LeagueHellscape/DemonFaction/HellscapeDemonBoss" => "Ktash",
            "Metadata/Monsters/LeagueHellscape/FleshFaction/HellscapeFleshBoss" => "Ghorr",
            "Metadata/Monsters/LeagueHellscape/PaleFaction/HellscapePaleBoss" => "Beidat",
            "Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss" when level >= 80 => "Lycia",
            _ => null,
        };
        if (pact is null) return;
        // shortcut: PoE Wiki samples Beyond drops; tune the Lycia chances when equivalent samples are available.
        double gemChance = pact == "Lycia" ? 0.02 : 0.043;
        if (rng.NextDouble() < gemChance
            && ItemsFor(player).Find("Metadata/Items/Gems/SkillGemPactOf" + pact) is { Supported: true } type)
            drops.Add(new(ItemCatalog.Create(type) with { ItemLevel = 1 }, type));

        if (rng.NextDouble() < 0.002
            && ModDrop(player, "Unholy Accomplice", level + ItemDrops.ItemLevelBonus(MonsterRarity.Unique)) is { } belt)
            drops.Add(belt);
    }

    /// <summary>Whether a monster gives no experience, loot, or gold (either instance-flagged
    /// <see cref="SpawnedMonster.NoRewards"/> or species mod <see cref="BossMods.NoRewards"/>).</summary>
    public static bool MonsterGivesNoRewards(SpawnedMonster m) =>
        m.NoRewards || BossMods.NoRewards(m.Variety);

    // shortcut: the invitation rate is unpublished, replace this estimate when a measured rate is available.
    internal static bool RollFearedBossUnique(Random rng) => rng.Next(10) == 0;

    internal static ItemDrops.Drop? RollCortexReward(Player player, int level, Random rng)
    {
        // shortcut: this encounter-only chance is estimated, replace it when a measured rate is available.
        if (rng.Next(20) != 0 || UniquesFor(player).NamedMap("Cortex", rng) is not { } item
            || ItemsFor(player).ByHash(item.TypeHash) is not { } type) return null;
        return new(item with { Identified = false, ItemLevel = (byte)Math.Clamp(level + 2, 80, 100) }, type);
    }

    static int SpeciesFlaskChargesPct(Player player, SpawnedMonster monster) => monster.Variety is { } variety
        ? FlaskCharges.SpeciesKillIncrease(variety.ActiveSpeciesModsOrEmpty, ItemsFor(player).Mods) : 0;

    // A variety whose own row gives more charges gives them without experience or items too (KaomArcherEmerge has
    // both MonsterNoDropsOrExperience and +200; "no flask charges" is a stat of its own).
    static bool MonsterGrantsKillFlaskCharges(SpawnedMonster monster, int speciesPct) =>
        (!MonsterGivesNoRewards(monster) || monster.Variety?.Id == PenancePhantasmVariety || speciesPct > 0)
            && monster.Effects[Stat.MonsterGrantsNoFlaskCharges] == 0;

    // A kill with none of these effects costs the same single stat read as Adrenaline alone.
    // Refresh after a grant so a later effect still sees any newly active conditional stats.
    static bool GrantKillBuffsLocked(Player player, SpawnedMonster monster, bool meleeKill, double now, Random random)
    {
        if (player.PlayerLife == 0 || player.RageRetired) return false;
        var stats = PlayerStatValues(player);
        OnCombatNotableKillLocked(player, monster, now, stats);
        if (ArcaneSurgeOnKillLocked(player, now, random, stats)) stats = PlayerStatValues(player);
        if (FortificationOnMeleeKillLocked(player, monster, meleeKill, now, stats)) stats = PlayerStatValues(player);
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

    /// <summary>Stun Mastery (<c>gain_adrenaline_for_x_ms_per_100_ms_stun_duration_on_you</c>): "Gain Adrenaline when
    /// Stunned, for 2 seconds per 100ms of Stun Duration". <paramref name="msPer100"/> is the stat's value, already
    /// read by the caller; the stun's <paramref name="stunSeconds"/> sets the length. Adrenaline already active is kept.</summary>
    static void AdrenalineOnStunnedLocked(Player player, double now, float stunSeconds, int msPer100)
    {
        if (msPer100 <= 0 || stunSeconds <= 0 || player.PlayerLife == 0 || player.RageRetired) return;
        double rawMs = (double)msPer100 * stunSeconds * 10.0;
        if (Quantities.HasOverrides)
        {
            double seconds = Quantities.OfDouble("wave12_stun_adrenaline_seconds", rawMs / 1000, StunAdrenalineInputs,
                [stunSeconds, msPer100], LeagueFor(player));
            if (seconds != rawMs / 1000) rawMs = seconds * 1000;
        }
        if (!(rawMs > 0)) return;
        int ms = rawMs >= int.MaxValue ? int.MaxValue : (int)Math.Round(rawMs, MidpointRounding.AwayFromZero);
        if (ms <= 0 || !player.WardBreak.GrantAdrenaline(now, ms, Stat.GainAdrenalineForXMsPer100MsStunDurationOnYou)) return;
        ApplyOnGainAdrenalineEffectsLocked(player, now, PlayerStatValues(player));
        EnsureWardBreakPools(player);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Stun Mastery (<c>stun_nearby_enemies_when_stunned_chance_%</c>): rolled once per stun, a success stuns every
    /// living hostile monster within <see cref="Slayer.NearbyRadius"/> with a plain stun (base duration, always lands).
    /// Call under the Monsters lock. Returns whether it queued any monster's 0x1d1 on the minion outbox.</summary>
    static bool StunNearbyEnemiesWhenStunnedLocked(Player player, double now, int chancePct)
    {
        if (chancePct <= 0 || player.PlayerLife == 0 || player.RageRetired) return false;
        var rng = AreaRng(player);
        if (!RandomRolls.Chance(Math.Min(chancePct, 100), 100, rng)) return false;
        var at = player.Walk.Position(now);
        var stun = new StunHit(1, Guaranteed: true);
        bool queued = false;
        foreach (var (id, m) in player.Area.MonstersNear(at, Slayer.NearbyRadius))
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || Dist(at, m.Walk.Position(now)) > Slayer.NearbyRadius) continue;
            if (!HitReaction.TryFlinch(m, stun, now, rng)) continue;
            player.Minions.OutputQueue.Add(new([], $"0x01d1 monster 0x{id:x} TakeHit recovery", id, m,
                PlayerMinions.OutputKind.Flinch, m.FlinchUntil, m.ActionGeneration));
            queued = true;
        }
        return queued;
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
        double now, IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (!meleeKill || player.PlayerLife == 0 || player.RageRetired
            || killed.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return false;
        var resolved = stats ?? PlayerStatValues(player);
        int count = resolved.GetValueOrDefault(Stat.GainXFortificationOnKillingRareOrUniqueMonster);
        if (count <= 0 || resolved.GetValueOrDefault(FortificationSession.CannotGain) != 0) return false;
        var session = FortificationOf(player);
        session.Observe(now, resolved.GetValueOrDefault);
        if (!session.State.GrantExplicitStacks(now, count, resolved.GetValueOrDefault(FortificationState.DurationStat)))
            return false;
        session.Read(now);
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
        int speciesXpBonus = m.Effects.SpeciesExperienceBonusPct(m.Rarity);
        int xpMultiplier = speciesXpBonus > 0
            ? (int)Math.Round(variety.ExperienceMultiplier * (1 + speciesXpBonus / 100.0))
            : variety.ExperienceMultiplier;
        var experience = KillExperience(PlayerOf(player), modMonster, baseXp, xpMultiplier, m.Rarity,
            EffectivePartyLevel(player), m.Level, partyShare);
        // The map's own experience bonuses for this kill (Synthesised monsters, "Unique Boss gives X% increased Experience").
        if (MapKillExperienceBonus(player, m) is > 0 and var mapBonus)
            experience = ((uint)Math.Min(uint.MaxValue, experience.Character * (1 + mapBonus / 100d)), experience.Gems);
        return NativeAreaRule(player.Layout.Hash, Stat.MapNoExperienceGain) > 0
            || MapModsOf(player)?.Get(Stat.MapNoExperienceGain) > 0
            ? (0u, experience.Gems) : experience;
    }

    /// <summary>Call BEFORE committing kill quest flags: whether this kill is a first-time campaign kill for the killer
    /// or for a peer in the instance who takes its quest credit (SharedKills), so its first-kill loot rolls once.
    /// Every kill path (direct hit, minion, projectile) asks this.</summary>
    public static bool AnyFirstKill(Player killer, string varietyId)
    {
        if (HasUnsetKillQuestFlag(killer, varietyId)) return true;
        if (killer.Instance is not { } instance) return false;
        foreach (var peer in instance.Presence.PlayersExcept(killer.Id))
        {
            // As SharedKills takes a peer: one still bound to this instance, so its area (and the monsters read below)
            // is the killer's, on this frame.
            if (peer is not { Closed: false, LeavingArea: false } other || !other.Connection.PlayerSent
                || !ReferenceEquals(other.Instance, instance) || HardcoreProgressBlocked(other)) continue;
            if (HasUnsetKillQuestFlag(other, varietyId)) return true;
        }
        return false;
    }

    /// <summary>Call BEFORE committing kill quest flags or quest item drops: returns true if this kill advances a
    /// first-time campaign kill objective for <paramref name="player"/> (<c>On.Killed</c>, <c>On.KilledAll</c> when
    /// the last boss in the group falls, Act 10 Kitava's Heart before <see cref="Quests.EndGameAvailable"/> is earned,
    /// or <c>On.Drops</c> for a needed quest item like Hailrake's Medicine Chest / Weaver's Maligaro's Spike).</summary>
    public static bool HasUnsetKillQuestFlag(Player player, string varietyId)
    {
        // An instance flag (Quests.InstanceFlag: the Brine King's per-instance ending, Avarius's shortcut) is never
        // saved on the character, so it says nothing about a first kill.
        var flags = QuestFlagsOnKill(player, varietyId);
        for (int i = 0; i < flags.Count; i++)
            if (!Quests.IsInstanceFlag(flags[i]) && !player.Character.HasQuestFlag(flags[i])) return true;

        // Multi-boss fights (Solaris & Lunaris, Gemling Legion, Vastiri Desert, etc.): grant on the final boss kill.
        foreach (var rule in QuestsOf(player).KilledAllOf(player.Layout.Id, varietyId))
        {
            bool anyUnset = false;
            foreach (string flag in rule.Flags)
                if (!Quests.IsInstanceFlag(flag) && !player.Character.HasQuestFlag(flag)) { anyUnset = true; break; }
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
            if (QuestItems.Drops(type.Quest, f => ClientHasQuestFlag(player, f), carried, onGround,
                player.Character.HasLeagueQuestFlag))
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

    // These arenas have a WorldAreas level of 84 even on Uber runs. Only the matching MapDeviceRecipes
    // run raises it to 85, including Uber Uber Elder in the regular Uber Elder arena.
    static bool IsUberBossDrop(string bossId, MapDevice.Run? run, DropDataProvider.Snapshot data, string areaId, int areaLevel)
    {
        if (bossId is AtlasBosses.MavenBrain or AtlasBosses.SearingExarch or AtlasBosses.EaterOfWorlds or AtlasBosses.ElderUber)
            return run is { Area.Level: >= 85 } && run.Area.Id == areaId
                && data.Bosses.TryGetValue(bossId, out var boss) && boss.AreaId == areaId;
        return areaLevel >= 85 || areaId == "MapAtziri2";
    }

    /// <summary>Unified monster loot roll across Combat, Projectiles, and Minions: wires area-scoped campaign Divination
    /// Cards, overlevel currency/card penalty, curved IIR/IIQ gold scaling, Twilight Strand Hillock starter drops,
    /// first-kill Act/Quest boss bonuses, King in the Mists / Encounter Jewels / Party Currency / Map drops,
    /// and mod hooks.</summary>
    public static IReadOnlyList<ItemDrops.Drop> RollKillLoot(Player player, SpawnedMonster m, (int X, int Y) at,
        Random rng, bool firstBossKill = false) => RollKillLoot(player, m, at, rng, firstBossKill, award: false);

    static void AddMutewindBoots(Player player, string boss, int level, List<ItemDrops.Drop> drops, Random rng)
    {
        if (boss is not ("Metadata/Monsters/Wb/WbColdLeader1" or "Metadata/Monsters/Wb/WbColdLeader2"
            or "Metadata/Monsters/Wb/WbColdLeader3")) return;
        // shortcut: chance for the warband prefix is estimated until a retail sample is available.
        if (rng.Next(100) >= 5) return;
        var catalog = ItemsFor(player);
        if (catalog.Mods.ById("CannotBeFrozenWarbands") is not { } prefix) return;
        var bases = catalog.All.Where(type => type.Class == "Boots" && ItemDrops.Droppable(type)
            && type.CanBeMirrored && type.DropLevel <= level).ToArray();
        if (bases.Length == 0) return;
        var type = ItemDrops.PickLevelWeighted(bases, level, rng);
        byte itemLevel = (byte)Math.Clamp(level + ItemDrops.ItemLevelBonus(MonsterRarity.Unique), 1, 100);
        var (sockets, links) = catalog.DropSockets(type, itemLevel, rng);
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = itemLevel };
        item = RollsFor(player).Roll(item, ItemRarity.Magic, rng, guaranteed: prefix) with { Identified = true };
        drops.Add(new(item, type));
    }

    static IReadOnlyList<ItemDrops.Drop> RollKillLoot(Player player, SpawnedMonster m, (int X, int Y) at,
        Random rng, bool firstBossKill, bool award)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0") return [];
        var mapMods = MapModsOf(player);
        if (m.AnimatedStrongboxWeapon is null && (MonsterGivesNoItems(m)
            // "Monsters drop no Items" (map_monster_no_drops, a Valdo modifier).
            || mapMods?.Get(Stat.MapMonsterNoDrops) > 0) || !GameEvents.AllowsLoot(player))
        {
            if (!award) return [];
            List<ItemDrops.Drop> released = [];
            MapPilfering.ReleaseOnKill(player, m, released);
            return released.Count == 0 ? [] : ItemDrops.Stacked(released);
        }
        if (m.AnimatedStrongboxWeapon is { } weapon)
        {
            if (!award) return [weapon];
            return Interlocked.Exchange(ref m.AnimatedStrongboxWeapon, null) is { } held ? [held] : [];
        }

        var lootStats = PlayerStatValues(player);
        var league = LeagueFor(player);
        var balance = league.Rules;
        bool isBoss = m.Rarity == MonsterRarity.Unique && m.Variety is { } variety
            && (variety.BossHealthBar || BossMods.IsActBoss(variety) || BossMods.IsQuestBoss(variety)
                || BossKits.IsCampaignBoss(variety) || BossKits.IsAtlasGuardianOrConqueror(variety)
                || FinalActBossVarieties.Contains(variety.Id));
        var killContext = DropContext.MonsterKill(m.Rarity, isBoss, m.Variety?.Id,
            areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var modded = GameEvents.RunDrops(player, ModMonster(m, at), m.Mods.AffixCount, killContext);
        int areaLevel = LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed) is > 0 and var al ? al : m.Level;
        var loot = LootModifiersOf(player, m, areaLevel, at);
        int iir = loot.MonsterIncreasedRarityPct;
        // Synthesised monsters' quantity and rarity from the map's Synthesis mods (MapModExtras.cs).
        var synthesised = SynthesisedDropBonus(player, m);
        iir += synthesised.Rarity;
        bool noMaps = m.Effects[Stat.MonsterNoMapDrops] > 0
            || m.Rarity != MonsterRarity.Rare && m.Effects[Stat.MonsterNoMapDropsIfNotRare] > 0;
        List<ItemDrops.Drop> drops = [];

        // The King in the Mists always drops one of four uniques, plus its support gems and card.
        if (KingInMists.IsBoss3(m.Variety))
        {
            drops.AddRange(DropsFor(player).KingInMists(m.Level, rng));
            if (KingInMists.RollRitualCorpse(m.Level, rng) is { } corpse) drops.Add(corpse);
        }

        if (modded is not { Cancel: true })
        {
            var map = MapRunOf(player);
            bool sirusClaimed = Sirus.ClaimRewards(player, m);
            if (m.Rarity == MonsterRarity.Unique && m.Variety is { } boss)
            {
                int bossDropStart = drops.Count;
                AddMutewindBoots(player, boss.Id, m.Level, drops, rng);
                // The Incarnations' encounter-only uniques drop through AtlasBosses.Drops alone; Oshabi's guaranteed
                // weighting is rolled by OshabiEncounter.Drops from the same rows and must not also roll independently.
                if (!AtlasBosses.IsFear(boss) && !AtlasBosses.IsDread(boss)
                    && boss.Id != "Metadata/Monsters/LeagueHarvest/Oshabi/OshabiBoss")
                    drops.AddRange(DropsFor(player).EncounterJewels(boss.Id, m.Level, rng, DropDataProvider.Default.Current,
                        uberForbidden: boss.Id is AtlasBosses.EaterOfWorlds or AtlasBosses.SearingExarch
                            && IsUberBossDrop(boss.Id, map, DropDataProvider.Default.Current, player.Layout.Id, areaLevel)));
                    AddPactBossRewards(player, boss.Id, m.Level, drops, rng);
                // Roll world.db drop_boss_items (fragments, crests, memory echoes, Uber fragments, boss-only currency,
                // and boss unique pools), skipping bosses owned by dedicated module drop handlers. Harvest T4 bosses
                // roll their exclusive unique through EncounterJewels above and their Blossom in HarvestLifeforce, so
                // BossDrops must skip them to avoid rolling the Blossom a second time.
                bool hasDedicatedDrops = KingInMists.IsBoss3(boss)
                    || Sirus.OwnsKill(player, boss) && !sirusClaimed // his loot rolls from drop_boss_pools once, on the final phase
                    || boss.Id.StartsWith("Metadata/Monsters/LeagueHarvest/", StringComparison.Ordinal);
                bool fearedSirus = player.Layout.Id == "MavenHub"
                    && MapBossFights.Current.InvitationOf(MapRunOf(player)?.ItemRow ?? 0)?.Id == "Void5"
                    && boss.Id == MapBossFights.WalkingSirus;
                if (!hasDedicatedDrops)
                {
                    bool fearedUniques = !fearedSirus || RollFearedBossUnique(rng);
                    // Uber pinnacles run at area level 85+; Uber Atziri is Alluring Abyss (MapAtziri2, area level 80).
                    // T17 Nightmare map bosses scale their Uber Boss Fragment drops with Area IIQ (map_is_uber_map).
                    // A gauntlet's Incarnation drops its own Incarnation's pool.
                    string dropBossId = AtlasBosses.IsFear(boss)
                        ? (AtlasBosses.IsFearUber(boss) ? AtlasBosses.FearBossUber : AtlasBosses.FearBoss)
                        : AtlasBosses.IsDread(boss)
                            ? (AtlasBosses.IsDreadUber(boss) ? AtlasBosses.DreadBossUber : AtlasBosses.DreadBoss)
                            : boss.Id;
                    var data = DropDataProvider.Default.Current;
                    bool isUber = IsUberBossDrop(dropBossId, map, data, player.Layout.Id, areaLevel);
                    double bossFragIiq = (mapMods?.Get(Stat.MapIsUberMap) ?? 0) > 0 ? loot.AreaQuantityFactor : 1.0;
                    foreach (var reward in DropsFor(player).BossDrops(dropBossId, m.Level, rng, isUber: isUber,
                        snapshot: data, fragmentQuantityFactor: bossFragIiq, areaQuantityFactor: isUber ? 1 : loot.AreaQuantityFactor))
                        if ((fearedUniques || reward.Item.Rarity != ItemRarity.Unique) && modded?.AllowsBossReward(reward.Type.Id) != false)
                            drops.Add(reward);
                }
                // The atlas stat "additional chance of a Watcher's Eye from the Elder boss": one more independent roll
                // on an Elder kill, not a bigger weight. 0 or less rolls nothing and consumes no draw, so the other
                // drops keep their random sequence; 100 or more always adds one. The Shaper-escort removal below strips
                // it when the Shaper did not survive. Uber Elder (ElderUber) is a separate boss and does not count.
                int watchersEyeChance = mapMods?.Get(Stat.MapElderBossWatchersEyeDropAdditionalChancePct) ?? 0;
                // The arena run carries the opening player's map chance in its ContentData (ElderGuardianMaps); outside
                // the arena the map's own atlas stats apply once, so this never rolls twice.
                if (map is { } arenaRun && arenaRun.ContentData is { } arenaContent
                    && arenaContent.TryGetValue(ElderArenaWatchersEyeKey, out var carried)
                    && int.TryParse(carried, out var carriedChance))
                    watchersEyeChance = carriedChance;
                if (boss.Id == AtlasBosses.Elder && watchersEyeChance > 0
                    && (watchersEyeChance >= 100 || rng.NextDouble() * 100 < watchersEyeChance)
                    && modded?.AllowsBossReward("Metadata/Items/Jewels/JewelPrismatic") != false)
                {
                    var uniques = UniquesFor(player);
                    if (uniques.Find("Watcher's Eye") is { } watchersEye
                        && ItemsFor(player).Find("Metadata/Items/Jewels/JewelPrismatic")
                            is { Supported: true } jewelType
                        && uniques.Create(watchersEye with
                            { ItemLevel = (byte)Math.Clamp(m.Level
                                + ItemDrops.ItemLevelBonus(MonsterRarity.Unique), 1, 100) }, rng) is { } jewel
                        && ItemsFor(player).ByHash(jewel.TypeHash) is { } jewelDropType)
                        drops.Add(new(jewel with { Identified = false }, jewelDropType));
                }
                if (ElderFight.UsesShaperEscort(player.Layout.Id, boss) && !ElderFight.ShaperSurvived(m))
                    for (int i = drops.Count - 1; i >= bossDropStart; i--)
                        if (drops[i].Type.Id == "Metadata/Items/Jewels/JewelPrismatic"
                            && UniquesFor(player).NameOf(drops[i].Item) == "Watcher's Eye")
                            drops.RemoveAt(i);
                if (player.Layout.Id is "Synthesis_MapGuardian1" or "Synthesis_MapGuardian2" or "Synthesis_MapGuardian3" or "Synthesis_MapGuardian4"
                    && IsMapBoss(player, m) && RollCortexReward(player, m.Level, rng) is { } cortex)
                    drops.Add(cortex);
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

            int mapTier = map?.Area.Tier ?? 0;
            string cardArea = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, mapMods, rng);
            double dropPenalty = loot.CurrencyAndCardPenalty;
            var catMults = CategoryMultipliersFor(mapMods, loot);
            // Party bonus multiplies regular monster drops (Currency +100%/player, armour/jewellery/gems +23%/player, Uniques +50%/player in total; cards stay solo) — NEVER Map drops.
            int regularStart = drops.Count;
            drops.AddRange(DropsFor(player).Roll(
                m.Level, m.Rarity, rng, iir,
                balance.ItemDropMultiplier * (modded?.Quantity ?? 1) * loot.MonsterQuantityWithPartyFactor * synthesised.Quantity,
                balance.EquipmentRarityMultiplier * (modded?.Rarity ?? 1) * synthesised.Unique,
                mapTier, mapMods, cardArea, MapScarabQuantity(mapMods),
                characterLevel: player.Pools.Level,
                areaLevel: areaLevel, weights: modded?.Weights, context: MapDropContext(killContext, mapMods),
                equipmentLevelBonus: Math.Max(0, m.Mods.Effects[Stat.MonsterDropHigherLevelGear] - ItemDrops.ItemLevelBonus(m.Rarity))
                    + Math.Max(0, mapMods?.Get(Stat.MapMonsterDropHigherLevelGear) ?? 0)
                    // "Final Boss drops higher Level Items" (Olmec's Sanctum: +4 item level).
                    + (mapMods?.Get(Stat.DisplayMapFinalBossDropsHigherLevelGear) is > 0 and var higher && IsMapBoss(player, m) ? higher : 0),
                secondaryCardArea: map?.Area.SecondaryDivinationCardArea, categoryMultipliers: catMults,
                areaCardPack: m.DropsAreaCard, rollStrands: modded?.RollStrands));
            if (drops.Count > regularStart && mapMods is not null && (m.Rarity switch
                {
                    MonsterRarity.Rare => mapMods.Get(Stat.MapRewardingRareMonsters),
                    MonsterRarity.Unique => mapMods.Get(Stat.MapRewardingUniqueMonsters),
                    _ => 0,
                }) > 0)
            {
                // One hidden reward modifier per monster. Relative weights are not published.
                int conversion = rng.Next(noMaps || mapTier <= 0 ? 2 : 3);
                var pool = DropsFor(player);
                for (int index = regularStart; index < drops.Count; index++)
                {
                    var original = drops[index];
                    if (original.Type.Class == ItemDrops.GoldClass) continue;
                    var converted = conversion switch
                    {
                        1 => pool.Card(rng, m.Level, cardArea, mapTier, modded?.Weights, killContext),
                        2 => pool.MapAtTier(mapTier, m.Level, m.Rarity, rng, iir, corruptEightMods: false),
                        _ => null,
                    };
                    converted ??= pool.CurrencyDrop(m.Level, rng, excludeScrolls: original.Item.Rarity is ItemRarity.Rare or ItemRarity.Unique,
                        weights: modded?.Weights, context: killContext);
                    if (converted is not null) drops[index] = converted;
                }
            }
            // A preview must account for the current bank without depositing or spending the map's equity.
            var equity = player.Instance is not { } lootInstance ? null
                : award ? LootStateOf(lootInstance).Equity
                : LootStateIfAny(lootInstance)?.Equity.Copy() ?? new MapDropEquity();
            double monsterMapFactor = Math.Max(0, 1 + m.Effects[Stat.MapItemDropChancePlusPct] / 100d);
            if (!noMaps && RollMapDropForKill(player, m.Level, m.Rarity, mapTier, rng,
                (modded?.MapRelated ?? 1) * synthesised.Maps * monsterMapFactor, equity) is { } mapDrop)
            {
                if (award && mapDrop.Type.Id == "Metadata/Items/Maps/MapKeyNightmareBoss" && player.Instance is not null)
                    Interlocked.Increment(ref LootStateOf(player.Instance).NightmareMapsDropped);
                var convertedMap = ConvertValdoMapDrop(player, mapDrop, mapMods, m.Level, rng, modded?.Weights, killContext);
                drops.Add(convertedMap);
                if (mapDrop.Type.Class != ItemDrops.GoldClass && mapMods is not null && mapMods.Get(Stat.MapDroppedMapsAreDuplicatedChancePermillage) is int dupPerm and > 0
                    && rng.Next(1000) < dupPerm)
                    drops.Add(convertedMap with { Item = convertedMap.Item });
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
            // The Atlas "map boss drops ..." stats belong to the map's own boss, not to every unique in the map (rogue
            // exiles, league uniques).
            if (m.Rarity == MonsterRarity.Unique && mapTier > 0 && MapEssences.IsMapBoss(player, m.Variety))
                drops.AddRange(AtlasBossExtraDrops(player, m.Level, mapTier, cardArea, rng, modded?.Weights, equity));
            // A map's own boss and Synthesised drops: only in a map, so other kills build no iterator for them.
            if (mapMods is not null)
            {
                if (m.Rarity == MonsterRarity.Unique && mapMods.Get(Stat.MapUniqueMonsterXSpecialRewards) is int rewards and > 0)
                {
                    var pool = DropsFor(player);
                    for (int i = 0; i < rewards; i++)
                    {
                        // Estimated mix of special rewards, one roll for each scarab.
                        var reward = rng.Next(4) switch
                        {
                            0 => pool.Scarab(rng, m.Level, mapMods, modded?.Weights, killContext),
                            1 => pool.Card(rng, m.Level, cardArea, mapTier, modded?.Weights, killContext),
                            2 => pool.GemDrop(m.Level, rng, context: killContext),
                            _ => null,
                        };
                        reward ??= pool.CurrencyDrop(m.Level, rng, excludeScrolls: true, weights: modded?.Weights, context: killContext);
                        if (reward is not null) drops.Add(reward);
                    }
                }
                drops.AddRange(UniqueMapBossDrops(player, m, rng, modded?.Weights, mapCurrencyContext));
                drops.AddRange(SynthesisedExtraDrops(player, m, rng, modded?.Weights, mapCurrencyContext));
            }
        }

        if (modded is { Stacks.Count: > 0 }) drops.AddRange(ModStacks(player, modded));
        drops = ModdedDrops(player, modded, drops, m.Level, m.Rarity, iir, balance.EquipmentRarityMultiplier, rng);
        drops.AddRange(MadeDrops(player, modded));
        if (modded is { HasTransforms: true }) modded.ApplyTransforms(drops, rng);
        if (m.Effects[Stat.MonsterEquipmentDropsConvertedToGoldPct] is > 0 and var toGold)
            EquipmentToGold(player, drops, toGold, m.Level, rng);
        if (noMaps) drops.RemoveAll(d => d.Type.Class is "Map" or "MapKey");
        if (MapBeyond.CorruptsDrops(player, m.Variety?.Id)) CorruptDrops(player, drops, 100, rng);
        else
        {
            int corruptionChance = m.Effects[Stat.DroppedItemsAreCorrupted] > 0 || lootStats.GetValueOrDefault(Stat.PlayerFoundItemsAreCorrupted) > 0
                ? 100 : Math.Max(0, m.Effects[Stat.MonsterAllDroppedItemsAreCorruptedPct]);
            if (mapMods is not null)
            {
                int mapCorruption = m.Rarity switch
                {
                    MonsterRarity.Rare => mapMods.Get(Stat.MapRareMonsterItemsDropCorruptedPct),
                    // map_unique_monsters_drop_corrupted_items (Mods 6234; the client's stat 5161 is a flag, Semantics 4, "Unique Monsters drop Corrupted Items"): the same as stat 19193 at 100.
                    MonsterRarity.Unique => mapMods.Get(Stat.MapUniqueMonstersDropCorruptedItems) != 0 ? 100 : mapMods.Get(Stat.MapUniqueMonsterItemsDropCorruptedPct),
                    _ => 0,
                };
                // "Found Items have X% chance to drop Corrupted in Area" (unique maps: Vaults of Atziri, Machinarium).
                corruptionChance += mapCorruption + mapMods.Get(Stat.MapItemsDropCorruptedPct) + synthesised.Corrupted;
                SynthesisedFracture(player, m, drops, synthesised.Fractured, rng);
            }
            corruptionChance = Math.Min(100, corruptionChance);
            if (corruptionChance > 0) CorruptDrops(player, drops, corruptionChance, rng);
        }
        // Corruption can reroll sockets and links, so the remnant links the finished drops.
        if (m.Effects[Stat.DroppedItemsAreFullyLinked] > 0) FullyLinkDrops(drops);
        if (lootStats.GetValueOrDefault(Stat.MagicItemsDropIdentified) != 0)
            for (int i = 0; i < drops.Count; i++)
                if (drops[i].Item is { Rarity: ItemRarity.Magic, Identified: false } magic)
                    drops[i] = drops[i] with { Item = magic with { Identified = true } };
        ApplyMapDropTransforms(mapMods, player, drops, rng);
        // Returned pilfered cards join the kill's drops before Stacked merges identical cards into stacks.
        if (award && m.Hostile && modded is not { Cancel: true } && mapMods?.Get(Stat.MapPlayersHaveDecayQuantRarityBuff) > 0)
            GrantGlitteringKill(player);
        if (award) MapPilfering.ReleaseOnKill(player, m, drops);
        var stacked = ItemDrops.Stacked(mapMods?.Get(Stat.MapNonUniqueEquipmentDropsAsSellPrice) > 0
            ? EquipmentSellPriceDrops(player, drops)
            : drops);
        if (!award || modded is null) return stacked;
        if (modded.HasPlacing)
        {
            var placed = stacked as List<ItemDrops.Drop> ?? stacked.ToList();
            modded.ApplyPlacing(placed);
            stacked = placed;
        }
        modded.Award();
        return stacked;
    }

    static bool AnimateMapWeaponDrops(Player player, SpawnedMonster source) => source.AnimatedStrongboxWeapon is null
        && MapModsOf(player)?.Get(Stat.MapWeaponsDropAnimated) > 0;

    /// <summary>The Gold that drops in place of a piece of equipment, by the monster's level and the item's rarity.</summary>
    public static ItemDrops.Drop EquipmentGold(ItemCatalog.BaseType goldType, ItemDrops.Drop equipment, int monsterLevel, Random rng)
    {
        double rarityScale = equipment.Item.Rarity switch
        {
            ItemRarity.Magic => 1.5,
            ItemRarity.Rare => 2.5,
            ItemRarity.Unique => 5.0,
            _ => 1.0,
        };
        int amount = Math.Max(1, (int)Math.Round((8 + 2.5 * Math.Max(1, monsterLevel)) * rarityScale * (0.75 + 0.5 * rng.NextDouble())));
        return new(ItemCatalog.Create(goldType) with { StackSize = (ushort)Math.Min(amount, ushort.MaxValue) }, goldType);
    }

    static IEnumerable<ItemDrops.Drop> EquipmentSellPriceDrops(Player player, List<ItemDrops.Drop> drops)
    {
        var catalog = ItemsFor(player);
        foreach (var drop in drops)
        {
            // Each rolled item has its own sale price. Quoting the entire kill as a sale would trigger set recipes.
            if (drop.Item.Rarity == ItemRarity.Unique || !ItemDrops.EquipmentClasses.Contains(drop.Type.Class)
                || GameEvents.QuoteVendor(player, [new InventoryItem(1, 0, 0, drop.Item)]) is not { Error: null } quote)
            {
                yield return drop;
                continue;
            }

            foreach (var reward in quote.Rewards)
                if (catalog.ByHash(reward.TypeHash) is { Supported: true, Class: "StackableCurrency" } currency)
                    yield return new ItemDrops.Drop(reward, currency);
        }
    }

    // A Deserter's Touch (50%) or Grip (100%): "Equipment dropped is converted to Gold". Uniques stay items (an
    // assumption: the client text does not say). The amount follows Deepwater's charted conversion.
    static void EquipmentToGold(Player player, List<ItemDrops.Drop> drops, int pct, int level, Random rng)
    {
        if (ItemsFor(player).Find(ItemDrops.GoldId) is not { Supported: true } goldType) return;
        for (int i = 0; i < drops.Count; i++)
        {
            var item = drops[i].Item;
            if (!ItemDrops.EquipmentClasses.Contains(drops[i].Type.Class) || item.Rarity == ItemRarity.Unique) continue;
            if (pct < 100 && rng.Next(100) >= pct) continue;
            double scale = item.Rarity switch { ItemRarity.Magic => 1.5, ItemRarity.Rare => 2.5, _ => 1.0 };
            int amount = Math.Max(1, (int)Math.Round((8 + 2.5 * Math.Max(1, level)) * scale * (0.75 + 0.5 * rng.NextDouble())));
            drops[i] = new(ItemCatalog.Create(goldType) with { StackSize = (ushort)Math.Min(amount, ushort.MaxValue) }, goldType);
        }
    }

    static void FullyLinkDrops(List<ItemDrops.Drop> drops)
    {
        for (int i = 0; i < drops.Count; i++)
        {
            var d = drops[i];
            if (d.Type.Stackable || d.Type.Unmodifiable || d.Type.Class == ItemDrops.GoldClass
                || d.Item.Mirrored || d.Item.Vestigial) continue;
            int total = d.Item.Sockets.Count;
            if (total <= 1) continue;
            int abyss = 0;
            for (int s = 0; s < total; s++)
                if (d.Item.Sockets[s].Colour == SocketColour.Abyss) abyss++;
            int ordinary = total - abyss;
            if (ordinary <= 1) continue;
            byte[] links;
            if (abyss == 0)
            {
                links = [(byte)ordinary];
            }
            else
            {
                links = new byte[1 + abyss];
                links[0] = (byte)ordinary;
                for (int a = 0; a < abyss; a++) links[1 + a] = 1;
            }
            drops[i] = d with { Item = d.Item with { Links = links } };
        }
    }

    /// <summary>Scatter 3 to 6 cells from the kill, keeping the kill cell as the first fallback.</summary>
    public static (int X, int Y) ScatterDropPosition(Player player, (int X, int Y) at, Random rng)
    {
        double angle = rng.NextDouble() * Math.Tau, radius = 3 + rng.NextDouble() * 3;
        int x = at.X + (int)Math.Round(Math.Cos(angle) * radius);
        int y = at.Y + (int)Math.Round(Math.Sin(angle) * radius);
        return DropPosition(player, at, (x, y));
    }

    internal static (int X, int Y) DropPosition(Player player, (int X, int Y) at, (int X, int Y) rolled)
    {
        var layout = player.Layout;
        var walk = player.Walk;
        bool Floor(int x, int y) =>
            (layout.GridW <= 0 || (uint)x < (uint)layout.GridW) && (layout.GridH <= 0 || (uint)y < (uint)layout.GridH)
            && walk.Floor(x, y) && (layout.Walkable is not null || !player.Barrier.Contains((x, y)));

        // A scatter across a thin wall can end on floor in a different room. Keep ordinary drops
        // within pickup sight of the kill, without starting a path search for each item.
        if (Floor(at.X, at.Y))
            return Floor(rolled.X, rolled.Y) && CanPickUp(at, rolled) ? rolled : at;

        // A boss can die inside solid terrain. Approach from the player's side so the nearest
        // walkable pocket behind the wall cannot win the search. Stop on the first obstruction.
        var here = walk.Position(AreaTime(player));
        var anchor = here;
        bool onFloor = Floor(here.X, here.Y);
        if (onFloor)
        {
            int dx = rolled.X - here.X, dy = rolled.Y - here.Y;
            int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            for (int i = 1; i <= steps; i++)
            {
                int x = here.X + i * dx / steps, y = here.Y + i * dy / steps;
                if (!Floor(x, y)) break;
                anchor = (x, y);
            }
            if (anchor == rolled) return rolled;
            if (Math.Abs(anchor.X - rolled.X) > PickupReach || Math.Abs(anchor.Y - rolled.Y) > PickupReach)
                return anchor;
        }

        // Search around the roll to preserve spread and the area's RNG sequence.
        bool Fits(int x, int y) => Floor(x, y) && CanPickUp(anchor, (x, y));
        bool CanPickUp((int X, int Y) from, (int X, int Y) target) =>
            ClientPathfinder.InReach(from, target, 0, (int)PickupReach, 1, layout.Sight, 1);

        // A movement skill can leave the player over a gap for this frame. In that case
        // search from the player, who still has pickup range, instead of a distant kill.
        var (rx, ry) = onFloor ? rolled : here;
        if (Fits(rx, ry)) return (rx, ry);
        for (int r = 1; r <= PickupReach; r++)
            for (int i = -r; i < r; i++)
            {
                if (Fits(rx + i, ry - r)) return (rx + i, ry - r);
                if (Fits(rx + r, ry + i)) return (rx + r, ry + i);
                if (Fits(rx - i, ry + r)) return (rx - i, ry + r);
                if (Fits(rx - r, ry - i)) return (rx - r, ry - i);
            }
        return anchor;
    }
}

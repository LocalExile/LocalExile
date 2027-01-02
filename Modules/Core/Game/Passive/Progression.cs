using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using Progression = GameServer.Core.World.Progression;
using DamageModel = GameServer.Core.World.DamageModel;

public static partial class Game
{
    // Called before inventory loading or any save normalization on a real connection.
    public static void CheckAscendancyClientCompatibility(Player player) =>
        AscendancyClientCompatibility.RequirePlayable(player, CharacterSaves.Load(CharacterName(player))?.MainAscendancy?.Selection);

    // Read-only admission checks, shared with LoadProgress: no inventory normalization or gold migration. A saved
    // Intuitive Leap/Thread of Hope needs the saved items to prove its bypass nodes, so PlayerInventories.For may load
    // them read-only here; a save-less character has no passives and does not build a start kit.
    public static void ValidateSavedProgress(Player player, CharacterSaves.Save? save)
    {
        // Without the tree the saved passives can't be checked; dropping them would lose them at the next save.
        if (save?.Passives is { Count: > 0 } && !PassivesFor(player).Loaded)
            throw new UnknownSavedItemException("allocated passives, but the passive tree (the PassiveSkills client table) is not loaded");
        var ordinary = save?.Passives ?? [];
        var ascendancy = save?.MainAscendancy ?? new();
        AscendancyPolicies.RequireAvailable(player, ascendancy.Selection);
        if (ordinary.Any(n => PassivesFor(player).Find(n) is { IsAscendancy: true }))
            throw new UnknownSavedItemException("ascendancy nodes in the ordinary passive allocation; the save was retained");
        Game.AscendancyRules.Validate((byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId, ascendancy);
        if (save?.Descendancy is { } descRow && descRow != 0)
        {
            int mainSpent = Game.AscendancyRules.SpentPoints((byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId, ascendancy);
            Game.Descendancies.Validate(descRow, save.DescendancyNodes ?? [], mainSpent, ascendancy.EarnedPoints,
                DescendancyCatalog.BonusPoints(descRow));
        }
        ValidateOrdinaryPassives(player, SavedOrdinaryPassives(player, ordinary, ascendancy, log: false), ascendancy);
    }

    // Before 686414176 Intuitive Leap and Impossible Escape also let a jewel socket in their radius stand without a path;
    // no Passage jewel does now (poewiki "Jewel"). Anoint-only passives once had a tree position too, so a Passage jewel's
    // radius could reach them; they are off the drawn tree now (PassiveTree.Position). A save holding such a socket or
    // passive would fail validation and lock the character out, so when they are the only detached allocations they are
    // left out as it loads: their points are unspent again and NormalizePassiveJewels returns the sockets' jewels. Any
    // other detached passive still fails validation.
    internal static List<ushort> SavedOrdinaryPassives(Player player, List<ushort> saved, AscendancyProgress ascendancy, bool log)
    {
        var tree = PassivesFor(player);
        if (saved.Any(id => tree.Find(id) is null))
        {
            byte baseClass = (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
            var family = ascendancy.Selection?.Family ?? AscendancyFamily.Normal;
            var known = new List<ushort>(saved.Count);
            foreach (var id in saved)
            {
                if (tree.Find(id) is not null) known.Add(id);
                else if (!OrdinaryPassives.Removed(baseClass, family, id))
                    throw new UnknownSavedItemException($"incomplete passive graph at {id}; the save was retained");
            }
            var providers = AllocationBypassNodes(player, known);
            var unreachable = OrdinaryPassives.Detached(baseClass, family, known, ascendancy.Allocated,
                providers.Keys.ToHashSet(), providers);
            known.RemoveAll(id => Array.IndexOf(unreachable, id) >= 0);
            return known;
        }
        // No allocated socket, no Passage jewel: and a save-less character must not load (and so build) its items here.
        if (!saved.Any(id => tree.Find(id) is { IsJewelSocket: true })) return saved;
        var mods = ItemsFor(player).Mods;
        var allocated = saved.ToHashSet();
        var held = new HashSet<ushort>();
        foreach (var item in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
        {
            if (tree.ClusterNodeForSlot(item.X) is not null || tree.JewelNodeForSlot(item.X) is not ushort socket
                || !allocated.Contains(socket)) continue;
            IEnumerable<ushort> reach = ImpossibleEscapeCatalogue.Read(item.Item, mods) is { } escape
                ? ImpossibleEscapeCatalogue.ForStoredValue(escape.Value) is { GraphId: var keystone } ? tree.NodesInRadius(keystone, escape.Radius) : []
                : RadiusJewelCatalogue.ReadConversion(item.Item, mods) is { AllocateDisconnected: true, Ring: 0, KeystonesOnly: false } leap
                    ? tree.NodesInRadius(socket, leap.Radius) : [];
            foreach (ushort node in reach)
                if (allocated.Contains(node) && tree.Find(node) is { IsJewelSocket: true }) held.Add(node);
        }
        foreach (ushort node in saved)
            if (tree.Find(node) is { IsAnointmentOnly: true }) held.Add(node);
        if (held.Count == 0) return saved;
        var bypass = AllocationBypassNodes(player, saved);
        var detached = OrdinaryPassives.Detached((byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId,
            ascendancy.Selection?.Family ?? AscendancyFamily.Normal, saved, ascendancy.Allocated, bypass.Keys.ToHashSet(), bypass);
        if (detached.Length == 0 || !detached.All(held.Contains)) return saved;
        if (log)
            Console.WriteLine($"[gateway] {CharacterName(player)}: passive(s) {string.Join(", ", detached)} held only by the old "
                + "Passage rules left the tree; their points are unspent again");
        return [.. saved.Where(id => Array.IndexOf(detached, id) < 0)];
    }

    // The character's experience and passives from its save; returns its level. The saved experience decides the level: the
    // account's (the ticket's) is only a copy for the character list, which a failed update at a level-up leaves behind. A save
    // without experience (an older one) starts at the account's level. Passives beyond the level's points are dropped.
    public static int LoadProgress(Player player, int level)
    {
        ImportedProgress.Restore(CharacterName(player));
        var save = CharacterSaves.Load(CharacterName(player));
        // Quest flags whose refund points were never credited (QuestStaticRewards; a save from before the credit): now, once.
        if (save is not null && QuestStaticRewards.Default.NewRefunds(save.QuestFlags ?? [], save.QuestRefundsCredited ?? []).Points > 0)
        {
            CharacterSaves.CreditQuestRefunds(CharacterName(player));
            save = CharacterSaves.Load(CharacterName(player));
        }
        level = CharacterSaves.LevelOf(save, level);
        ValidateSavedProgress(player, save);
        var ascendancy = save?.MainAscendancy ?? new();
        var ordinary = SavedOrdinaryPassives(player, save?.Passives ?? [], ascendancy, log: true);
        // Gold is the account's (AccountStash.Gold): gold an older save kept with the character moves into the account, in one
        // transaction with the save letting go of it.
        if (save?.Gold is > 0 and uint oldGold)
        {
            uint now = Saves.Atomically(() =>
            {
                uint gold = PersonalStashOf(player).AddGold(oldGold);
                CharacterSaves.TakeGold(CharacterName(player));
                return gold;
            });
            Console.WriteLine($"[gateway] {CharacterName(player)}: {oldGold} gold from the character save moved to the account, now {now}");
        }
        player.Character.MainAscendancy = ascendancy;
        player.Character.DescendancyRow = save?.Descendancy ?? 0;
        // The layer's start is implicit, like an ascendancy start: sending it in 0x33 would allocate it and spend a point.
        player.Character.DescendancyNodes.Clear();
        foreach (ushort n in save?.DescendancyNodes ?? []) player.Character.DescendancyNodes.Add(n);
        player.Character.UnlockedDescendancies.Clear();
        foreach (byte unlocked in CharacterSaves.UnlockedDescendanciesOf(save))
            player.Character.UnlockedDescendancies.Add(unlocked);
        AscendancyPolicies.SelectionChanged(player);
        player.Character.Passives = [.. ordinary];
        EnsureAccountAtlasMigrated(player);
        var accountAtlas = RecoverAccountAtlas(player);
        var atlasPresets = accountAtlas?.Presets ?? save?.AtlasPassivePresets ?? [];
        IncompleteAtlasPresetsOnEntry.AddOrUpdate(player,
            [.. Enumerable.Range(0, atlasPresets.Count).Where(i => HasUnavailableAtlasPassives(player, atlasPresets[i]))]);
        for (int i = 0; i < player.Character.AtlasPassives.Length; i++)
        {
            if (i >= atlasPresets.Count) { player.Character.AtlasPassives[i] = []; continue; }
            var activeClusters = AtlasClusterPassives.ActiveJewels(player, atlasPresets[i]);
            player.Character.AtlasPassives[i] = [.. atlasPresets[i]
                .Where(n => AtlasPassiveNodes.Find(n) is not null || AtlasClusterPassives.ContainsClusterNode(activeClusters, n))
                .Distinct().Order()];
        }
        player.Character.AtlasPassivePoints = accountAtlas?.Points ?? save?.AtlasPassivePoints ?? 0;

        // The Atlas layout picked on the map device follows the account+league Atlas; fall back to the character save or starting node.
        if ((SelectedAtlasLayout(player) ?? save?.SelectedAtlasLayout) is { } atlasId && MapDevices.Atlas is { } atlas
            && atlas.Find(atlasId) is { } selected && CharacterName(player) is { } atlasCharacter)
            atlas.Select(atlasCharacter, selected);
        player.Character.Waypoints.UnionWith(save?.Waypoints ?? []);
        player.Character.Visited.UnionWith(save?.Visited ?? []);
        player.Character.KilledVarieties.UnionWith(save?.KilledVarieties ?? []);
        // Legacy saves (before OpeningTutorial) and imported builds have no Tutorial record: keep their tutorials
        // disabled without rewriting the save, while new characters start with tutorials active until skipped or completed.
        var initialFlags = save is { Tutorial: null } ? Quests.EveryCharacter.Concat(Quests.AllTutorialFlags) : Quests.EveryCharacter;
        lock (player.Character.QuestFlagsLock)
        {
            player.Character.UnearnedQuestFlags = [.. initialFlags.Except(save?.QuestFlags ?? [])];
            // An unearned endgame flag is not the character's (Quests.EndgameOnly): PlayerQuestFlags sends it where it is needed.
            player.Character.QuestFlags = [.. save?.QuestFlags ?? [], .. initialFlags.Where(f => !(Quests.EndgameOnly.Contains(f) && player.Character.UnearnedQuestFlags.Contains(f)))];
        }
        // The league's (SetLeagueQuestFlags): every character of the account in this league shares them.
        player.Character.AddLeagueQuestFlags(PersonalStashOf(player).LeagueQuestFlags);
        SyncAccountUnlocksAndBackfill(player, save);
        player.Character.ExtraPassivePoints = save?.ExtraPassivePoints ?? 0;
        player.Character.RefundPoints = save?.RefundPoints ?? 0;
        // The chosen Pantheon gods (the Pantheon module chooses and applies them; the Player object shows them).
        player.Character.PantheonMajor = save?.PantheonMajor;
        player.Character.PantheonMinor = save?.PantheonMinor;
        RestoreGod(player);
        // The cluster jewel nodes are the client's own layout ids, so they come back only as far as the socketed
        // jewels still have room for them; with no cluster jewel they are dropped rather than listed for nodes the
        // client cannot resolve.
        // A jewel socketed in another cluster jewel counts only while its parent's socket node is allocated, so the
        // budget is measured against the saved ids.
        player.Character.SetClusterPassives([.. save?.ClusterPassives ?? []]);
        int clusterBudget = ClusterNodeBudget(player);
        player.Character.SetClusterPassives(clusterBudget > 0 ? [.. (save?.ClusterPassives ?? []).Take(clusterBudget)] : []);
        player.Character.Experience = save?.Experience ?? CharacterStats.ExperienceFor(level);
        TrimPassives(player, level);
        // Only the passives the socketed cluster jewels still have, as far as they have room (listing ids for a slot
        // without a graph breaks the client). Every load, not only when a socket given up above (level trim, an old
        // Passage socket) returned its jewel: that jewel's move is saved first, so a stop before the ids are saved would
        // otherwise keep them for good. The saved list is filtered before the budget cuts it (another jewel's ids must
        // not lose their place to stale ones), and saved when it changes, or the next load would bring them back.
        if (save?.ClusterPassives is { Count: > 0 } saved)
        {
            HashSet<ushort> kept = [.. saved.Where(id => ClusterNodeExists(player, id)).Take(ClusterNodeBudget(player))];
            if (!kept.SetEquals(saved)) CharacterSaves.SetClusterPassives(CharacterName(player), kept);
            player.Character.SetClusterPassives(kept);
        }
        player.Character.MasteryEffects = (save?.MasteryEffects ?? []).Where(kv => player.Character.Passives.Contains(kv.Key)
            && PassivesFor(player).FindEffect(kv.Value) is { } effect && PassivesFor(player).IsEffectFor(kv.Key, effect))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        player.Character.Tattoos = (save?.Tattoos ?? []).Where(kv => PassivesFor(player).Find(kv.Key) is not null
            && TattooCatalogue.Find(kv.Value) is not null).ToDictionary(kv => kv.Key, kv => kv.Value);
        // A random tattoo (Journey Makanui's keystone, a Forbidden ascendancy notable) keeps its saved pick; one
        // whose pick did not survive validation is dropped with the tattoo.
        bool RandomPickSaved(ushort node, ushort chosen)
        {
            if (player.Character.Tattoos.GetValueOrDefault(node) is not { } name) return false;
            if (name == "Journey Tattoo of Makanui") return JourneyMakanuiCatalogue.FindByGraphId(chosen) is not null;
            return ForbiddenTattoo.IsForbidden(name) && ForbiddenTattoo.Pool(name)?.Contains(chosen) == true;
        }
        player.Character.TattooKeystones = (save?.TattooKeystones ?? [])
            .Where(kv => RandomPickSaved(kv.Key, kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (ushort node in player.Character.Tattoos
            .Where(kv => kv.Value == "Journey Tattoo of Makanui" || ForbiddenTattoo.IsForbidden(kv.Value))
            .Where(kv => !player.Character.TattooKeystones.ContainsKey(kv.Key))
            .Select(kv => kv.Key).ToList())
            player.Character.Tattoos.Remove(node);
        player.Character.TattooRevision++;
        SourceRevisionClock.Bump();
        player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy, player.Character.Passives, player.Character.MasteryEffects, player.Character.RefundPoints);
        // Persist the pre-existing ordinary level/mastery normalization once. The compare protects a newer connection.
        if (save?.Passives is { } original && original.Any(id => PassivesFor(player).Find(id) is null))
            RecoverSavedPassives(player, save, original.Except(ordinary).ToArray());
        else if (!player.Character.SavedPassiveProgress.Matches(save ?? new CharacterSaves.Save([])))
            CharacterSaves.SetMainAscendancy(CharacterName(player), player.Character.MainAscendancy, player.Character.Passives, player.Character.MasteryEffects,
                expected: CharacterSaves.PassiveProgressSnapshot.From(save));
        player.Pools = PoolsFor(player, level);
        RestoreRememberedAuras(player, save?.ActiveAuras ?? []);
        player.ApplyMovementSpeed();
        return level;
    }

    /// <summary>Marks Scion as unlocked account-wide in <c>auth.db</c> when freed in Act 3 Upper Sceptre of God.</summary>
    public static void UnlockAccountScion(Player player)
    {
        if (!Saves.IsOpen || string.IsNullOrWhiteSpace(player.Character.Account)) return;
        try
        {
            var store = new GameServer.Storage.SqliteAccountStore(Saves.Db);
            if (store.FindAccount(player.Character.Account) is { ScionUnlocked: false } account)
                store.UpdateAccount(account with { ScionUnlocked = true });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] UnlockAccountScion({player.Character.Account}): {ex.Message}");
        }
    }

    // Account-wide hideout unlocks carry across all leagues (matching retail PoE), while legacy pre-PR saves that
    // already visited hubs / completed quests keep their earned access without pre-granting anything on fresh accounts.
    public static void SyncAccountUnlocksAndBackfill(Player player, CharacterSaves.Save? save)
    {
        var added = new List<int>();
        void EnsureLqf(int id)
        {
            if (player.Character.AddLeagueQuestFlag(id)) added.Add(id);
        }

        // Account-wide hideout unlock propagation across leagues and characters (including skip-campaign / legacy saves).
        var unlockedHideouts = AccountUnlockedHideouts(player);
        var home = HomeHideout(player);
        if (home is null && unlockedHideouts.Count == 0 && !HardcoreProgressBlocked(player))
        {
            static bool SaveHasHideoutProgress(CharacterSaves.Save s, IReadOnlySet<string>? liveFlags = null, IReadOnlySet<string>? liveVisited = null)
            {
                bool HasFlag(string f) => (liveFlags is not null && liveFlags.Contains(f))
                    || (s.QuestFlags is not null && s.QuestFlags.Contains(f));
                bool HasArea(string a) => (liveVisited is not null && liveVisited.Contains(a))
                    || (s.Visited is not null && s.Visited.Contains(a));
                return s.SelectedHideout is { Length: > 0 }
                    || s.HideoutPlacements is { Count: > 0 }
                    || s.MonsterStatues is { Count: > 0 }
                    || HasFlag(Quests.HideoutCleared)
                    || HasFlag("HideoutCongratulated")
                    || HasArea("2_11_lab")
                    || (HasFlag(Quests.EndGameAvailable) && (s.AtlasPassivePoints > 0 || HasArea("2_11_endgame_town") || HasArea("2_11_lab")));
            }

            CharacterSaves.Save? sourceSave = null;
            if (save is not null && SaveHasHideoutProgress(save, player.Character.QuestFlagsSnapshot(), player.Character.Visited))
                sourceSave = save;
            else if (Saves.IsOpen && !string.IsNullOrWhiteSpace(player.Character.Account))
            {
                var store = new GameServer.Storage.SqliteAccountStore(Saves.Db);
                if (store.FindAccount(player.Character.Account) is { } identity)
                {
                    foreach (var other in store.CharactersOf(identity.Id))
                    {
                        if (CharacterSaves.Load(other.Name) is { } otherSave && SaveHasHideoutProgress(otherSave))
                        {
                            sourceSave = otherSave;
                            break;
                        }
                    }
                }
            }

            if (sourceSave is not null)
            {
                string defaultArea = sourceSave.SelectedHideout is { Length: > 0 } chosen && HideoutCatalog.ByAreaId(chosen) is not null
                    ? chosen
                    : sourceSave.Visited is not null && sourceSave.Visited.Contains("2_11_lab") && sourceSave.HideoutPlacements is not { Count: > 0 }
                        ? "HideoutTemplarLab"
                        : HideoutCatalog.DefaultArea;
                bool hadUnlockedHideouts = player.Character.HasLeagueQuestFlag(Quests.League.UnlockedHideouts);
                bool hadHaveHideout = player.Character.HasLeagueQuestFlag(Quests.League.HaveHideout);
                if (BackfillLegacyAccountHideout(player, sourceSave, defaultArea) is not null)
                {
                    unlockedHideouts = AccountUnlockedHideouts(player);
                    home = HomeHideout(player);
                    if (!hadUnlockedHideouts && player.Character.HasLeagueQuestFlag(Quests.League.UnlockedHideouts))
                        added.Add(Quests.League.UnlockedHideouts);
                    if (!hadHaveHideout && player.Character.HasLeagueQuestFlag(Quests.League.HaveHideout))
                        added.Add(Quests.League.HaveHideout);
                }
            }
        }
        if (unlockedHideouts.Count > 0) EnsureLqf(Quests.League.UnlockedHideouts);
        if (home is not null)
        {
            EnsureLqf(Quests.League.UnlockedHideouts);
            EnsureLqf(Quests.League.HaveHideout);
        }

        if (save is not null)
        {
            var visited = player.Character.Visited;
            if (visited.Contains(WaypointCatalog.MenagerieHub))
            {
                EnsureLqf(Quests.League.EinharMissionComplete);
                EnsureLqf(Quests.League.MenagerieUnlocked);
            }
            if (visited.Contains(WaypointCatalog.DelveHub) || visited.Contains("Delve_Main"))
            {
                EnsureLqf(Quests.League.NikoHaveMinedSulphite);
                EnsureLqf(Quests.League.DelveSulphiteUnlocked);
            }
            if (visited.Contains(WaypointCatalog.HeistHub))
                EnsureLqf(Quests.League.HeistVisitedHub);
            if (visited.Contains(WaypointCatalog.Kingsmarch))
                EnsureLqf(Quests.League.VillageKingsmarchUnlocked);
            if (visited.Contains(WaypointCatalog.ChayulaHub))
            {
                EnsureLqf(Quests.League.ChayulaLeagueAreaUnlocked);
                EnsureLqf(Quests.League.ChayulaGraftLockerUnlocked);
            }

            if (player.Character.HasQuestFlag(GemVendorStock.LillyUnlock)
                || player.Character.HasQuestFlag("a6q4-QuestRewardSeen"))
                EnsureLqf(Quests.League.LillyHideoutUnlocked);

            if (player.Character.HasQuestFlag(Quests.EndGameAvailable)
                && (save.AtlasPassivePoints > 0 || player.Character.AtlasPassivePoints > 0
                    || visited.Contains("2_11_endgame_town") || visited.Contains("2_11_lab")))
            {
                EnsureLqf(Quests.League.AtlasUnlocked);
                EnsureLqf(Quests.League.UsedMapDevice);
                EnsureLqf(Quests.League.UnlockedMapDevice);
                EnsureLqf(Quests.League.KiracUnlocked);
            }

            if (player.Character.HasQuestFlag("ScionUnlocked"))
                UnlockAccountScion(player);
        }

        if (added.Count > 0 && !HardcoreProgressBlocked(player))
            PersonalStashOf(player).ChangeLeagueQuestFlags(added, on: true);
    }

    // The character's stats from its allocated passives and the global mods of its active equipped items (ItemModStats),
    // by client stat key. Worn items whose requirements the class, the passives and the other active items do not meet are
    // inactive (ItemModStats.Inactive): remembered per character for the weapon profile and the gem skills.
    public static (Dictionary<uint, int> Stats, AttributeModifiers Attributes) CharacterStatSources(Player player,
        IEnumerable<ushort>? nodes = null, int? level = null)
    {
        var before = InactiveItems.GetValueOrDefault(CharacterName(player));
        var exemptions = GameEvents.ExemptItems(player);
        if (exemptions.Count > 0)
            before = new HashSet<uint>((before ?? []).Where(id => !exemptions.Contains(id)));
        var equipment = ItemsOf(player).EquipmentSnapshot();
        var (sources, attributes, inactive, worn) = EquipmentStatSources(player, equipment, nodes, level);
        if (!player.Closed && !player.LeavingArea && !player.RageRetired)
        {
            // A queued old-area calculation must not replace the new connection's qualification snapshot.
            InactiveItems[CharacterName(player)] = inactive;
            if (inactive.Count > 0 && (before is null || !before.SetEquals(inactive)))
                Console.WriteLine($"[gateway] {CharacterName(player)}: inactive items (requirements not met): " +
                    string.Join(", ", worn.Where(w => inactive.Contains(w.Id)).Select(w =>
                        $"{w.Id} {ItemsFor(player).ByHash(w.Item.TypeHash)?.Name} (str {w.Strength}, dex {w.Dexterity}, int {w.Intelligence}, level {w.Level})")));
        }
        bool wasSourcePhasing = player.SourcePhasing;
        player.SourcePhasing = player.StatSourcesCache?.Key.Flags?.GetValueOrDefault("source_phasing") == true;
        if (wasSourcePhasing != player.SourcePhasing) SkillDynamic.MarkChanged(player, SkillDynamicKey.Phasing);
        if (player.SourcePhasing)
        {
            sources[Stat.PhaseThroughObjects] = Math.Max(1, sources.GetValueOrDefault(Stat.PhaseThroughObjects));
            sources[Stat.VirtualPhaseThroughObjects] = Math.Max(1, sources.GetValueOrDefault(Stat.VirtualPhaseThroughObjects));
        }
        foreach (var (key, value) in MadnessRawStatsLocked(player, sources))
            sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value);
        AddRetributionConfluxStats(player, sources);
        ConfigureChargeDegeneration(player, worn, inactive);
        ConfigureRecentHitLifeLoss(player, worn, inactive);
        sources = WithAvatarOfFire(player, sources);
        sources = WithHerEmbrace(player, sources);
        sources = WithElusive(player, sources);
        sources = WithTinctures(player, sources);
        sources = WithAlchemistsGenius(player, sources);
        AddBannerAuraStats(player, sources);
        sources = WithTimedBuffs(player, sources);
        AddWildSavageryStats(player, sources);
        AddPlayerSapStats(player, sources);
        AddGroundContactStats(player, sources);
        ReconcileBloodsoakedMedallion(player, sources);
        AddMalachaiMarkStats(player, sources);
        AddBoundFateStats(player, sources);
        AddAugyreStats(player, sources);
        AddSingleConfluxStats(player, sources);
        AddOnHitMovementStats(player, sources);
        AddCorpsewalkerStats(player, sources);
        AddFragileRegrowthStats(player, sources);
        int beforeOnslaughtBonus = sources.GetValueOrDefault(Stat.AttackCastAndMovementSpeedPlusPctDuringOnslaught);
        sources = GameHooks.ApplyBeforeCharges(player, WithSupportGemBuffs(player, sources));
        sources = WithFortification(player, WithChargesInPlace(player, sources));
        sources = WithQuestStatsInPlace(player, WithWardBreak(player, sources, equipment, inactive));
        sources = WithLinks(player, GameEvents.WithPlayerStatSources(player, sources));
        if (sources.GetValueOrDefault(Stat.AttackCastAndMovementSpeedPlusPctDuringOnslaught) - beforeOnslaughtBonus is int addedOnslaughtBonus and not 0
            && player.StatSourcesCache?.Key.Flags?.GetValueOrDefault("_while_have_onslaught") == true)
        {
            sources[Stat.AttackAndCastSpeedPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct) + addedOnslaughtBonus);
            sources[Stat.MovementVelocityPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.MovementVelocityPlusPct) + addedOnslaughtBonus);
        }
        bool hasStatTailwind = sources.GetValueOrDefault(Stat.ShouldHaveTailwindFromStat) != 0;
        SetStatTailwindActive(player, hasStatTailwind);
        if (hasStatTailwind && sources.GetValueOrDefault(Stat.HasTailwind) == 0)
        {
            sources[Stat.HasTailwind] = 1;
            sources[Stat.ActionSpeedMinusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.ActionSpeedMinusPct) - 8);
        }
        if (sources.GetValueOrDefault(Stat.MovementSpeedPlusPctPerNearbyEnemy) is int perEnemy and not 0)
            sources[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
                + (long)Math.Min(8, sources.GetValueOrDefault(Stat.NumberOfNearbyEnemies)) * perEnemy);
        if (sources.GetValueOrDefault(Stat.MovementSpeedPlusPctPerNearbyEnemyUpTo50Pct) is int cappedPerEnemy and not 0)
            sources[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
                + Math.Min(50L, (long)sources.GetValueOrDefault(Stat.NumberOfNearbyEnemies) * cappedPerEnemy));
        // The stat buffs on the player's entity in its area (AreaStatBuffs): sources like any other, so the pools have them.
        if (player.Frames.Area is { } statArea) statArea.AddPlayerStatBuffs(player, sources);
        AddAugyreResoluteTechniqueDamage(sources);
        AddWarcryStats(player, sources);
        sources = WithSummonBuffs(player, sources);
        sources = WithRighteousFireBonuses(player, sources);
        sources = WithSpreadPoisonRegeneration(player, sources);
        if (sources.GetValueOrDefault(Stat.AdditiveModifiersToMinionAttackSpeedAlsoAffectYou) != 0)
            sources[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.AttackSpeedPlusPct)
                + sources.GetValueOrDefault(Stat.MinionAttackSpeedPlusPct) + sources.GetValueOrDefault(Stat.MinionAttackAndCastSpeedPlusPct));
        if (sources.GetValueOrDefault(Stat.AdditiveModifiersToMinionCastSpeedAlsoAffectYou) != 0)
            sources[Stat.BaseCastSpeedPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.BaseCastSpeedPlusPct)
                + sources.GetValueOrDefault(Stat.MinionCastSpeedPlusPct) + sources.GetValueOrDefault(Stat.MinionAttackAndCastSpeedPlusPct));
        int lightRadius = sources.GetValueOrDefault(Stat.LightRadiusPlusPct);
        if (lightRadius != 0)
        {
            if (sources.GetValueOrDefault(Stat.LightRadiusAdditiveModifiersApplyToDamage) != 0)
                sources[Stat.DamagePlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.DamagePlusPct) + lightRadius);
            int areaShare = sources.GetValueOrDefault(Stat.LightRadiusAdditiveModifiersApplyToAreaPctValue);
            if (areaShare != 0)
                sources[Stat.SkillAreaOfEffectPlusPct] = ActorScale.Saturate(
                    sources.GetValueOrDefault(Stat.SkillAreaOfEffectPlusPct) + (long)lightRadius * areaShare / 100);
        }
        ApplyRecoveryKeystoneStats(player, sources);
        ApplyDamageTakenKeystoneStats(sources);
        if (sources.GetValueOrDefault(Stat.KeystoneQuietMight) != 0)
            sources.TryAdd(Stat.QuietMightKeystoneSpellDamagePlusPctFinalPerPowerCharge, 3);
        if (sources.GetValueOrDefault(Stat.KeystoneFirePurist) != 0)
            sources[Stat.DealNoNonFireDamage] = 1;
        if (sources.GetValueOrDefault(Stat.KeystoneColdPurist) != 0)
            sources[Stat.DealNoNonColdDamage] = 1;
        if (sources.GetValueOrDefault(Stat.KeystoneLightningPurist) != 0)
            sources[Stat.DealNoNonLightningDamage] = 1;
        double now = AreaTime(player);
        ApplyZombieDamageBonus(player, sources, now);
        int mapBuffTime = MapModsOf(player)?.Get(Stat.MapPlayerBuffTimePassedPlusPctOnlyBuffCategory) ?? 0;
        Func<uint, int> expiryStat = k => k == Stat.BuffTimePassedPlusPctOnlyBuffCategory
            ? ActorScale.Saturate((long)sources.GetValueOrDefault(k) + mapBuffTime)
            : sources.GetValueOrDefault(k);
        FortificationOf(player).SetExpiryRate(now, RecipientEffectTime.Rate(1, expiryStat));
        if (player.SupportGems.SetArcaneSurgeExpiryRate(now, RecipientEffectTime.Rate(13, expiryStat))) PresentStats(player);
        player.UtilityFlaskEffects.SetExpiryRate(now, RecipientEffectTime.Rate(16, expiryStat));
        player.ElementalAilments.SetExpiryRate(now, RecipientEffectTime.Rate(2, expiryStat));
        MadnessExpiryRateLocked(player, AreaTime(player), RecipientEffectTime.Rate(2, expiryStat));
        return (sources, attributes);
    }

    // Shared equipment/passive resolver. The requirement snapshot uses this without publishing caches or pools.
    public static (Dictionary<uint, int> Sources, AttributeModifiers Attributes, HashSet<uint> Inactive,
        List<ItemModStats.Worn> Worn) EquipmentStatSources(
        Player player, IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
        IEnumerable<ushort>? nodes = null, int? level = null) =>
        EquipmentStatSources(player, equipment, nodes, level, null);

    public static (Dictionary<uint, int> Sources, AttributeModifiers Attributes, HashSet<uint> Inactive,
        List<ItemModStats.Worn> Worn) EquipmentStatSources(
        Player player, IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
        IEnumerable<ushort>? nodes, int? level, Action? afterConditionCapture)
    {
        var wornEquipment = equipment is StatEquipment ? null : equipment;
        equipment = EquipmentForStats(player, equipment);
        uint? lockedRing3 = (equipment as StatEquipment)?.LockedRing3;
        HashSet<uint> WithLockedRing(HashSet<uint> inactive)
        {
            if (lockedRing3 is not uint id) return inactive;
            return new HashSet<uint>(inactive) { id };
        }
        // A level change can trim the list while /set_stat builds pools outside the combat lock.
        // Mastery dictionaries are replaced as a whole, so retaining their current reference is safe.
        long probe = ConnectionPerformance.ProbeStart();   // Game_TRACE=lag: [latency-lookup]
        AscendancyIdentity? selection = player.Character.MainAscendancy.Selection;
        AscendancyPolicies.RequireAvailable(player, selection);
        var items = ItemsOf(player);
        var tree = PassivesFor(player);
        var catalog = ItemsFor(player);
        long extraModsRev = GameEvents.ItemExtraMods.Revision;
        long grantedPassivesRev = GameEvents.GrantedPassives.Revision;
        long reqAttrRev = GameEvents.RequirementAttribute.Revision + GameEvents.RequirementLevel.Revision
            + GameEvents.EquipmentHandRules.Revision;
        long passiveHooksRev = PassiveTree.StatsHookRevision + PassiveTree.MasteryStatsHookRevision + ClusterJewelStats.AlsoGrantHookRevision;
        var rawBefore = InactiveItems.GetValueOrDefault(CharacterName(player));
        var exemptions = GameEvents.ExemptItems(player);
        var socketedJewels = items.Items(PlayerInventories.PassiveJewels);
        int resolvedLevel = level ?? player.Pools.Level;
        if (afterConditionCapture is null && player.StatSourcesCache is { } fastCached
            && TryFastMatchEquipmentStatSources(player, fastCached, equipment, nodes, resolvedLevel, selection,
                tree, catalog, socketedJewels, rawBefore, exemptions, lockedRing3,
                extraModsRev, grantedPassivesRev, reqAttrRev, passiveHooksRev))
        {
            player.RecentEvents.RecordDependencies(fastCached.RecentDependencies);
            if (fastCached.Key.Flags is ReadFlags fastReadFlags)
                RecordFlagRecentEventReads(player.RecentEvents, fastReadFlags);
            PublishQualifiedItemLifeReservationPercent(player, fastCached.Key.QualifiedItemLifeReservationPercent);
            player.Connection.Performance.LookupHit(probe);
            return (new(fastCached.Sources), fastCached.Attributes, WithLockedRing(new(fastCached.Inactive)), fastCached.Worn);
        }
        IReadOnlyDictionary<ushort, ushort> masteries;
        Dictionary<ushort, string> tattoos;
        Dictionary<ushort, ushort> tattooKeystones;
        AscendancyFamily family;
        nodes = (nodes ?? player.Character.Passives).Concat(player.Character.MainAscendancy.Allocated).Concat(player.Character.DescendancyNodes).ToArray();
        masteries = player.Character.MasteryEffects;
        tattoos = new(player.Character.Tattoos);
        tattooKeystones = new(player.Character.TattooKeystones);
        family = selection?.Family ?? AscendancyFamily.Normal;
        var c = SkillsFor(player).ClassFor(player.Character.ClassRow);
        var allocated = nodes.ToHashSet();
        var selectedDefinition = selection is null ? null : Ascendancies.Find(selection);
        bool suppressOrdinaryJewels = SuppressOrdinaryJewels(player, tree, selection);
        // Jewels in the passive tree count like worn items (their global mods, requirements and inactive state): the
        // PassiveJewels1 pane holds one per allocated ordinary jewel socket and one per open cluster jewel socket. The
        // Adorned scales corrupted magic jewels in those sockets before their mods are summed.
        List<InventoryItem> treeJewels = [];
        List<InventoryItem>? clusterImplicits = null;
        List<InventoryItem>? charms = null;
        var uniques = UniquesFor(player);
        var orderedJewels = socketedJewels.Count <= 1 ? socketedJewels
            : socketedJewels
                .OrderBy(i => tree.JewelNodeForSlot(i.X) is not null || tree.CharmNodeForSlot(i.X) is not null ? 0
                    : tree.ClusterParent(i.X) is int p && tree.JewelNodeForSlot(p) is not null ? 1 : 2)
                .ThenBy(i => i.X).ToArray();
        foreach (var jewel in orderedJewels)
        {
            if (!jewel.Item.Identified) continue;
            if (tree.IsAtlasJewelSlot(jewel.X)) continue;
            if (IsCharm(jewel.Item))
            {
                if (tree.CharmNodeForSlot(jewel.X) is { } charmNode && allocated.Contains(charmNode))
                    (charms ??= []).Add(jewel);
                continue;
            }
            bool normal = IsNormalJewel(jewel.Item);
            if (!normal && (ClusterSize(jewel.Item) is null || !HasImplicitMods(jewel.Item))) continue;
            bool inTree = tree.JewelNodeForSlot(jewel.X) is { } node && allocated.Contains(node);
            if (!inTree && !ClusterSlotOpen(player, jewel.X)) continue;
            if (normal)
            {
                if (!inTree && TimelessJewelCatalog.IsTimeless(jewel.Item, catalog)) continue;
                if (jewel.Item.Rarity == ItemRarity.Unique
                    && SocketedJewelLimitRefusal(catalog, uniques, treeJewels, jewel.Item) is not null)
                    continue;
                if (!suppressOrdinaryJewels || ImpossibleEscapeCatalogue.Read(jewel.Item, catalog.Mods) is not null
                    || RadiusJewelCatalogue.ReadConversion(jewel.Item, catalog.Mods) is { AllocateDisconnected: true })
                    treeJewels.Add(jewel);
            }
            else (clusterImplicits ??= []).Add(jewel);
        }
        IReadOnlyList<InventoryItem> ordinaryJewelInputs = suppressOrdinaryJewels ? [] : treeJewels;

        InventoryItem[] WornWithJewels()
        {
            int adorned = AdornedPercent(treeJewels, catalog.Mods);
            var result = new InventoryItem[equipment.Count + treeJewels.Count + (clusterImplicits?.Count ?? 0) + (charms?.Count ?? 0)];
            int index = 0;
            for (int i = 0; i < equipment.Count; i++) result[index++] = equipment[i].Item;
            foreach (var jewel in treeJewels)
            {
                var scaled = AdornedJewel(jewel.Item, adorned, catalog);
                result[index++] = ReferenceEquals(scaled, jewel.Item) ? jewel : jewel with { Item = scaled };
            }
            // Explicit cluster mods belong to their passive nodes. Only the implicit view contributes here.
            if (clusterImplicits is not null)
                foreach (var jewel in clusterImplicits)
                    result[index++] = jewel with { Item = AdornedClusterImplicitJewel(jewel.Item, adorned, catalog) };
            charms?.CopyTo(result, index);
            return result;
        }
        var worn = WornWithJewels();
        var before = rawBefore;
        if (exemptions.Count > 0 || lockedRing3 is not null)
            before = new HashSet<uint>((before ?? []).Where(id => id != lockedRing3 && !exemptions.Contains(id)));
        // Conditional item stats (issue #504) depend on state the connection keeps: the auras running now, the events of
        // the last four seconds, the maximum pools a resource condition compares, and current named amounts such
        // as the player's active non-Vaal minion count. Capture one snapshot for both the cache key and the resolver.
        IReadOnlySet<string> auraEffects;
        double conditionNow;
        IReadOnlySet<string> recentEvents;
        double? recentExpiry;
        int poisonStacks;
        IReadOnlyDictionary<string, bool> conditionFlags;
        LifeReservationConditionSnapshot lifeReservationConditions;
        ReadAmounts recentAmounts;
        auraEffects = StatConditions.AuraSet(AffectingAuras(player).Where(a => a.EffectId != "Vulnerability").Select(a => a.EffectId));
        conditionNow = AreaTime(player);
        long recentHistoryRev = player.RecentEvents.HistoryRevision;
        recentEvents = player.RecentEvents.SnapshotUntracked(conditionNow);
        recentExpiry = player.RecentEvents.NextExpiryUntracked(conditionNow);
        // The maximum pools, read only by stat conditions on them (ResourceDifference, "at least N life"): a buff applied
        // after the cache (charges, fortification, tinctures) or the previous rebuild itself changes them, and that alone
        // must not discard a sum that never read them (#1959). The attributes are not captured: the build derives them
        // from its own raw sum.
        var maximumPools = new ReadPools((int)player.Pools.Life, (int)player.Pools.Mana,
            (int)Math.Min(int.MaxValue, player.Pools.EnergyShield));
        poisonStacks = player.IncomingAilments.PoisonStacks(conditionNow);
        conditionFlags = ItemConditionFlags(player, conditionNow, null, out lifeReservationConditions,
            ResourceEffectsTime(player), recentEvents, out var elusiveQualification);
        if (conditionFlags.GetValueOrDefault("cursed_by_vulnerability"))
            auraEffects = StatConditions.AuraSet(AffectingAuras(player).Where(a => a.EffectId != "Vulnerability")
                .Select(a => a.EffectId).Append("Vulnerability"));
        var measured = player.RecentEvents.AmountsUntracked(conditionNow);
        measured.TryAdd(StatConditions.KilledEnemy, 0);
        measured.TryAdd(StatConditions.SpentMana, 0);
        measured.TryAdd(StatConditions.SpentLife, 0);
        measured.TryAdd(OpenedChest, 0);
        measured.TryAdd(StatConditions.UsedWarcry, 0);
        measured[StatConditions.ActiveNonVaalSkillMinionCount] =
            ActiveNonVaalSkillMinionCountLocked(player, conditionNow);
        OwnedCountItemStats.Capture(player, conditionNow, AreaTime(player), measured);
        recentAmounts = new(measured);
        // A deterministic test can interleave another owner update here, after this call has captured its condition view.
        afterConditionCapture?.Invoke();
        // The sum below is a pure function of these inputs (items are immutable records), and the combat paths ask for
        // it many times a second (every monster hit): reuse the last result while none of them changed.
        var standingAttrs = StandingAttributeInputs(player);
        var sourcesKey = new StatSourcesKey([.. nodes], masteries, worn, player.Character.ClassRow, player.God, resolvedLevel,
            before, [.. player.Character.ClusterPassives.Order()], player.Character.TattooRevision, [.. exemptions.Order()],
            auraEffects, recentEvents, recentExpiry, maximumPools,
            conditionFlags, recentAmounts, poisonStacks, ItemsFor(player), RingIds: EquipmentSlotIds(equipment, out var handIds),
            WorldRevision: GameData.Current.Revision, FxOverlayRevision: GameData.OverlayRevision,
            StatConditionsRevision: StatConditions.TableRevision, SourceInputRevision: SourceRevisionClock.Value)
        {
            QuantityRevision = Quantities.Version, ChargeEffectsRevision = ChargeEffects.TableRevision,
            HandIds = handIds, WeaponsDisabled = DancingDervishManifested(player), Selection = selection,
        };
        if (player.StatSourcesCache is { } cached && cached.ItemExtraModsRevision == extraModsRev
            && cached.GrantedPassivesRevision == grantedPassivesRev && cached.RequirementAttributeRevision == reqAttrRev
            && cached.PassiveHooksRevision == passiveHooksRev
            && cached.Key.Matches(sourcesKey)
            && RecentDependenciesMatch(cached, recentHistoryRev, conditionNow, measured)
            && (cached.NgamahuJewels is null || cached.NgamahuJewels.SequenceEqual(socketedJewels))
            && StandingAttributesMatch(cached.StandingAttributes, standingAttrs))
        {
            player.RecentEvents.RecordDependencies(cached.RecentDependencies);
            // What ItemConditionFlags above derived for these inputs.
            if (cached.HasElusiveStat) cached.Elusive = elusiveQualification;
            PublishQualifiedItemLifeReservationPercent(player, cached.Key.QualifiedItemLifeReservationPercent);
            player.Connection.Performance.LookupHit(probe);
            return (new(cached.Sources), cached.Attributes, WithLockedRing(new(cached.Inactive)), cached.Worn);
        }
        using var missReads = new RecentEvents.ReadScope(player.RecentEvents).Begin(mergeIntoOuter: true);
        using var itemLeagueScope = new GameEvents.ItemLeagueScope(player);
        string missed = probe == 0 ? "" : player.StatSourcesCache is not { } previous ? "first build"
            : previous.ItemExtraModsRevision != extraModsRev || previous.GrantedPassivesRevision != grantedPassivesRev
                || previous.RequirementAttributeRevision != reqAttrRev || previous.PassiveHooksRevision != passiveHooksRev ? "mod hooks"
            : !RecentDependenciesMatch(previous, recentHistoryRev, conditionNow, measured) ? "recent provider reads"
            : previous.NgamahuJewels is { } priorJewels && !priorJewels.SequenceEqual(socketedJewels) ? "Ngamahu jewels"
            : !StandingAttributesMatch(previous.StandingAttributes, standingAttrs) ? "standing attributes"
            : previous.Key.Difference(sourcesKey);
        // A timeless jewel replaces or augments allocated passives according to its local alternate-tree stats.
        var pathJewels = treeJewels.Count == 0 ? treeJewels : JewelPathEffects.Apply(player, tree, catalog, family, sourcesKey.Nodes,
            sourcesKey.ClusterPassives, socketedJewels, treeJewels);
        if (!ReferenceEquals(pathJewels, treeJewels))
        {
            treeJewels = pathJewels;
            worn = WornWithJewels();
        }
        var timeless = ordinaryJewelInputs.Where(i => TimelessJewelCatalog.IsTimeless(i.Item, catalog)
                && tree.JewelNodeForSlot(i.X) is { } socket && allocated.Contains(socket))
            .OrderBy(i => i.X)
            .Select(i => (Jewel: i, Socket: tree.JewelNodeForSlot(i.X)!.Value,
                Spec: TimelessJewelCatalog.Read(i.Item, catalog.Mods)))
            .FirstOrDefault(x => x.Spec is not null);
        var nodeStats = new Dictionary<ushort, IReadOnlyList<(uint Key, int Value)>>();
        foreach (ushort node in nodes)
            if (tree.Find(node) is { } passive)
                // Descendancy nodes (Bloodlines / Wildwood) belong to the second ascendancy layer,
                // not the main ascendancy policy.
                nodeStats[node] = passive.IsAscendancy && passive.DescendancyKey == 0 && selectedDefinition is not null
                    ? AscendancyPolicies.NodeStats(player, selectedDefinition, node, passive.Stats) : passive.Stats;
        // A jewel that "Allocates" a node adds that node's own stats while socketed (JewelAllocatedPassives). Radius and
        // timeless jewels below still read only the allocated tree, so these nodes are not transformed again.
        var jewelNodes = ReadJewelNodes(player, socketedJewels, tree, catalog.Mods, allocated, suppressOrdinaryJewels);
        if (jewelNodes.Count != 0)
        {
            foreach (ushort node in jewelNodes)
            {
                nodeStats[node] = JewelNodeStats(tree.Find(node)!.Stats);
                allocated.Add(node);
            }
            nodes = [.. nodes, .. jewelNodes];
        }
        var radiusJewels = treeJewels
            .Where(i => Passives.ClusterNodeForSlot(i.X) is null)
            .Select(i => (Socket: tree.JewelNodeForSlot(i.X), Conversion: RadiusJewelCatalogue.ReadConversion(i.Item, catalog.Mods)))
            .Where(x => x.Socket is not null && x.Conversion is not null)
            .OrderBy(x => x.Socket)
            .Select(x => (Socket: x.Socket!.Value, Conversion: x.Conversion!))
            .ToList();
        var tattooEffect = new Dictionary<ushort, int>();
        foreach (var (socket, conversion) in radiusJewels)
            if (conversion.TattooEffectPct != 0)
                foreach (ushort node in tree.NodesInRadius(socket, conversion.Radius))
                    if (tattoos.TryGetValue(node, out string? tattooName) && tattooName != "Journey Tattoo of Makanui"
                        && TattooCatalogue.Find(tattooName)?.IsRunegraft != true)
                        tattooEffect[node] = tattooEffect.GetValueOrDefault(node) + conversion.TattooEffectPct;
        IReadOnlyList<(uint Key, int Value)> TattooEffect(ushort node, IReadOnlyList<(uint Key, int Value)> stats) =>
            tattooEffect.TryGetValue(node, out int pct) ? ScaleStats(stats, pct) : stats;
        // An applied tattoo replaces the allocated passive's stats. A timeless jewel that replaces the node still
        // wins (the tattoo is disabled); an augmenting timeless jewel adds its stats to the tattoo stats.
        // Makanga/Honoured Makanga tattoos are conditional on the number of allocated direct neighbours: when the
        // condition is not met the replacement grants nothing, but the tattoo stays applied and can activate later.
        var grantedReplacements = new List<(ushort Tattooed, ushort Granted)>();
        if (tattoos.Count > 0)
            foreach (var (node, name) in tattoos)
                if (allocated.Contains(node) && nodeStats.ContainsKey(node)
                    && (tree.Find(node) is { IsAscendancy: false } || ForbiddenTattoo.IsForbidden(name))
                    && TattooCatalogue.Find(name) is { } entry)
                {
                    IReadOnlyList<(uint Key, int Value)>? tattooStats = TattooStats.For(name);
                    if (name == "Journey Tattoo of Makanui")
                        tattooStats = tattooKeystones.TryGetValue(node, out ushort chosen)
                            && tree.Find(chosen) is { IsKeystone: true } chosenKeystone
                                ? chosenKeystone.Stats : [];
                    else if (ForbiddenTattoo.IsForbidden(name) && tattooKeystones.TryGetValue(node, out ushort granted)
                        && tree.Find(granted) is { IsAscendancy: true } grantedPassive)
                        // The granted notable replaces this node's stats, so it goes through the same ascendancy
                        // policy as a normally allocated ascendancy node (per-node choices included).
                        tattooStats = grantedPassive.DescendancyKey == 0 && selectedDefinition is not null
                            ? AscendancyPolicies.NodeStats(player, selectedDefinition, granted, grantedPassive.Stats)
                            : grantedPassive.Stats;
                    if (tattooStats is null) continue;
                    int adjacent = OrdinaryPassives.Adjacent(node, family).Count(allocated.Contains);
                    bool tattooActive = entry.RequiresAdjacent > 0
                        ? adjacent >= entry.RequiresAdjacent
                        : entry.MaxAdjacent <= 0 || adjacent <= entry.MaxAdjacent;
                    if (!tattooActive)
                    {
                        nodeStats[node] = [];
                        continue;
                    }
                    nodeStats[node] = tattooStats;
                    // Remember only a replacement that actually went in: an inactive tattoo must not silence the
                    // allocated copy of its granted passive.
                    if (tattooKeystones.TryGetValue(node, out ushort appliedGrant))
                        grantedReplacements.Add((node, appliedGrant));
                }
        var conquered = new HashSet<ushort>();
        var replacedByTimeless = new HashSet<ushort>();
        if (timeless.Spec is { } timelessSpec)
        {
            var affected = TimelessJewels.Affected(tree, timeless.Socket, timelessSpec, allocated, c.IntegerId, selectedDefinition);
            conquered = affected;
            foreach (ushort node in nodes)
                if (affected.Contains(node) && tree.Find(node) is { } passive
                    && TimelessJewels.Alternate(passive, timelessSpec, node) is { } alternate)
                {
                    if (alternate.Replaces)
                    {
                        nodeStats[node] = alternate.Stats;
                        replacedByTimeless.Add(node);
                    }
                    else nodeStats[node] = [.. TattooEffect(node, nodeStats[node]), .. alternate.Stats];
                    tattooEffect.Remove(node);
                }
        }
        TimelessJewelEngine.AlternateNode? AnointedAlternate(ushort node) =>
            conquered.Contains(node) && timeless.Spec is { } spec && tree.Find(node) is { } passive
                ? TimelessJewels.Alternate(passive, spec, node) : null;
        Func<ushort, TimelessJewelEngine.AlternateNode?>? anointedAlternate = timeless.Spec is null ? null : AnointedAlternate;
        // A random tattoo's pick replaces its node's stats with the granted passive's. If that passive is also
        // allocated, its own node must not add the same stats a second time: the granted node keeps none. A granted
        // node a timeless jewel replaced has already lost its stats, and a node with its own tattoo was replaced by
        // that tattoo, so both are left alone. A tattooed node a timeless jewel replaced has lost the tattoo's stats
        // with it, so the granted passive is no longer granted there and keeps its own stats.
        foreach (var (tattooedNode, grantedNode) in grantedReplacements)
            if (!replacedByTimeless.Contains(tattooedNode) && allocated.Contains(grantedNode)
                && !conquered.Contains(grantedNode) && !tattoos.ContainsKey(grantedNode)
                && nodeStats.ContainsKey(grantedNode))
                nodeStats[grantedNode] = [];
        // Forbidden Flame + Forbidden Flesh: resolved before radius/Ngamahu passes so a stolen Ngamahu notable also applies.
        ushort? forbiddenGranted = null;
        IReadOnlyList<(uint Key, int Value)>? forbiddenStats = null;
        if (ForbiddenJewels.Granted(treeJewels.Select(i => i.Item), catalog.Mods, player.Character.ClassRow, allocated) is ushort forbidden
            && !jewelNodes.Contains(forbidden)
            && tree.Find(forbidden) is { IsAscendancy: true } forbiddenPassive)
        {
            forbiddenGranted = forbidden;
            forbiddenStats = forbiddenPassive.DescendancyKey == 0 && selectedDefinition is not null
                ? AscendancyPolicies.NodeStats(player, selectedDefinition, forbidden, forbiddenPassive.Stats) : forbiddenPassive.Stats;
        }
        // Chieftain Ngamahu, Flame's Advance: non-unique jewels in tree sockets transform non-fire damage types on allocated
        // passives in Large radius to Fire Damage and grant Strength on Small/Notable passives (zero alloc when absent).
        bool ngamahuFire = false;
        int ngamahuStrength = 0;
        void CheckNgamahu(IReadOnlyList<(uint Key, int Value)> s)
        {
            for (int i = 0; i < s.Count; i++)
            {
                if (s[i].Key == Stat.DisplayAdditiveDamageModifiersInLargeRadiusOfNonUniqueJewelsInsteadApplyToFireDamage && s[i].Value != 0)
                    ngamahuFire = true;
                else if (s[i].Key == Stat.DisplayPassivesInLargeRadiusOfNonUniqueJewelsGrantAdditionalStrength)
                    ngamahuStrength += s[i].Value;
            }
        }
        foreach (var (n, s) in nodeStats)
            if (tree.Find(n) is { IsAscendancy: true }) CheckNgamahu(s);
        if (forbiddenStats is not null) CheckNgamahu(forbiddenStats);
        if (ngamahuFire || ngamahuStrength != 0)
        {
            foreach (var jewel in socketedJewels)
            {
                if (jewel.Item.Rarity == ItemRarity.Unique || tree.JewelNodeForSlot(jewel.X) is not ushort socket
                    || !allocated.Contains(socket) || !IsNormalJewel(jewel.Item) && ClusterSize(jewel.Item) is null) continue;
                foreach (ushort node in tree.NodesInRadius(socket, RadiusJewelCatalogue.LargeRadius))
                {
                    if (!allocated.Contains(node) || conquered.Contains(node) || !nodeStats.TryGetValue(node, out var stats)) continue;
                    if (tree.Find(node) is not { IsAscendancy: false, IsStart: false, IsJewelSocket: false,
                        IsMastery: false, IsProxy: false, IsExpansion: false, IsKeystone: false }) continue;
                    nodeStats[node] = NgamahuTransformed(stats, ngamahuStrength, ngamahuFire);
                }
            }
        }
        // Radius jewels run in Path of Building's order: the first pass applies conversions, notable replacements,
        // passive additions and resistance additions; Might of the Meek's effect/suppression are collected here and
        // applied after the pass; the second pass reads the resulting stats for copying and per-node scaling.
        // The first pass leaves passives conquered by a Timeless Jewel intact.
        var effectPct = new Dictionary<ushort, int>();
        var independentAdditions = new Dictionary<ushort, IReadOnlyList<(uint Key, int Value)>>();
        var suppressedNotables = new HashSet<ushort>();
        var suppressedAllocatedNotables = new HashSet<ushort>();
        var suppressedSmalls = new HashSet<ushort>();
        var replacedNotables = new Dictionary<ushort, List<(uint Key, int Value)>>();
        var preRadiusStats = new Dictionary<ushort, IReadOnlyList<(uint Key, int Value)>>(nodeStats);
        var unallocatedBase = new Dictionary<ushort, IReadOnlyList<(uint Key, int Value)>>();
        var effectiveUnallocated = new Dictionary<ushort, IReadOnlyList<(uint Key, int Value)>>();

        bool TattooActive(ushort node, TattooCatalogue.Entry entry)
        {
            if (!entry.HasAdjacency) return true;
            int adjacent = OrdinaryPassives.Adjacent(node, family).Count(allocated.Contains);
            return entry.RequiresAdjacent > 0
                ? adjacent >= entry.RequiresAdjacent
                : entry.MaxAdjacent <= 0 || adjacent <= entry.MaxAdjacent;
        }

        IReadOnlyList<(uint Key, int Value)> BaseUnallocated(ushort node, PassiveTree.Node passive)
        {
            if (unallocatedBase.TryGetValue(node, out var cached)) return cached;
            var alternate = conquered.Contains(node) && timeless.Spec is { } spec
                ? TimelessJewels.Alternate(passive, spec, node) : null;
            IReadOnlyList<(uint Key, int Value)> stats;
            if (alternate is { Replaces: true })
                stats = alternate.Stats;
            else
            {
                if (tattoos.TryGetValue(node, out string? tattooName)
                    && TattooCatalogue.Find(tattooName) is { } tattooEntry && TattooStats.For(tattooName) is { } tattoo)
                    stats = TattooActive(node, tattooEntry) ? tattoo : [];
                else
                    stats = passive.Stats;
                if (alternate is not null) stats = [.. stats, .. alternate.Stats];
            }
            unallocatedBase[node] = stats;
            return stats;
        }

        IReadOnlyList<(uint Key, int Value)> BaseOf(ushort node, PassiveTree.Node passive) =>
            allocated.Contains(node) && preRadiusStats.TryGetValue(node, out var allocatedStats)
                ? allocatedStats : BaseUnallocated(node, passive);

        void StoreNode(ushort node, IReadOnlyList<(uint Key, int Value)> stats)
        {
            if (allocated.Contains(node) && nodeStats.ContainsKey(node)) nodeStats[node] = stats;
            else effectiveUnallocated[node] = stats;
        }

        foreach (var (socket, conversion) in radiusJewels)
        {
            if (!allocated.Contains(socket)) continue;
            var affected = tree.NodesInRadius(socket, conversion.Radius).ToList();
            if (conversion.EffectPct != 0 || conversion.SuppressNotables || conversion.SuppressAllocatedNotables
                || conversion.SuppressAllocatedSmalls)
                foreach (ushort node in affected)
                {
                    if (conquered.Contains(node) || tree.Find(node) is not { } passive
                        || passive.IsAscendancy || passive.IsStart || passive.IsJewelSocket || passive.IsMastery
                        || passive.IsProxy || passive.IsExpansion) continue;
                    if (conversion.SuppressNotables && passive.IsNotable) suppressedNotables.Add(node);
                    if (conversion.SuppressAllocatedNotables && passive.IsNotable) suppressedAllocatedNotables.Add(node);
                    if (conversion.SuppressAllocatedSmalls && !passive.IsNotable && !passive.IsKeystone)
                        suppressedSmalls.Add(node);
                    if (conversion.EffectPct != 0 && !passive.IsKeystone)
                        effectPct[node] = effectPct.GetValueOrDefault(node) + conversion.EffectPct;
                }
            bool transforms = conversion.NotableStats is not null || conversion.AdditionStats is not null
                || conversion.Resistance is not null || conversion.Moves.Count != 0 || conversion.Swap is not null;
            if (!transforms) continue;
            foreach (ushort node in affected)
                if (!conquered.Contains(node) && tree.Find(node) is { } passive
                    && !passive.IsAscendancy && !passive.IsStart && !passive.IsJewelSocket && !passive.IsMastery
                    && !passive.IsProxy && !passive.IsExpansion)
                {
                    IReadOnlyList<(uint Key, int Value)> stats;
                    if (allocated.Contains(node) && nodeStats.TryGetValue(node, out var allocatedStats))
                        stats = allocatedStats;
                    else
                    {
                        if (!effectiveUnallocated.TryGetValue(node, out var unallocatedStats))
                            unallocatedStats = BaseUnallocated(node, passive);
                        stats = unallocatedStats;
                    }
                    var separate = independentAdditions.GetValueOrDefault(node) ?? [];
                    if (conversion.NotableStats is { } notable)
                    {
                        if (passive.IsNotable)
                        {
                            if (!replacedNotables.TryGetValue(node, out var replacement))
                            {
                                replacement = [];
                                replacedNotables[node] = replacement;
                            }
                            replacement.AddRange(notable);
                            independentAdditions.Remove(node);
                            tattooEffect.Remove(node);
                        }
                        continue;
                    }
                    if (replacedNotables.ContainsKey(node)) continue;
                    if (conversion.AdditionStats is { } additions)
                    {
                        if (!passive.IsKeystone)
                        {
                            // Keep radius additions separate on tattooed nodes so Warrior's Tale scales only the
                            // tattoo's own stats while Might of the Meek scales both.
                            if (tattooEffect.ContainsKey(node)) independentAdditions[node] = [.. separate, .. additions];
                            else StoreNode(node, [.. stats, .. additions]);
                        }
                        continue;
                    }
                    if (conversion.Resistance is { } resistance)
                    {
                        var combined = separate.Count == 0 ? stats : [.. stats, .. separate];
                        var added = new List<(uint Key, int Value)>();
                        void AddResistance(RadiusJewelCatalogue.ResistanceAddition rule)
                        {
                            int value = rule.Added(combined);
                            if (value != 0) added.Add((rule.Target, value));
                        }
                        AddResistance(resistance);
                        if (conversion.ExtraResistances is { } extra)
                            foreach (var rule in extra) AddResistance(rule);
                        if (added.Count > 0)
                        {
                            if (tattooEffect.ContainsKey(node)) independentAdditions[node] = [.. separate, .. added];
                            else StoreNode(node, [.. stats, .. added]);
                        }
                        continue;
                    }
                    StoreNode(node, RadiusJewelCatalogue.Convert(stats, conversion, BaseOf(node, passive)));
                }
        }
        foreach (var (node, replacement) in replacedNotables)
        {
            var stats = replacement.ToArray();
            if (allocated.Contains(node) && nodeStats.ContainsKey(node)) nodeStats[node] = stats;
            else effectiveUnallocated[node] = stats;
            independentAdditions.Remove(node);
        }
        foreach (ushort node in suppressedNotables)
        {
            if (allocated.Contains(node) && nodeStats.ContainsKey(node)) nodeStats[node] = [];
            if (effectiveUnallocated.ContainsKey(node)) effectiveUnallocated[node] = [];
            independentAdditions.Remove(node);
        }
        foreach (ushort node in suppressedAllocatedNotables)
            if (allocated.Contains(node) && nodeStats.ContainsKey(node))
            {
                nodeStats[node] = [];
                independentAdditions.Remove(node);
            }
        foreach (ushort node in suppressedSmalls)
            if (allocated.Contains(node) && nodeStats.ContainsKey(node))
            {
                nodeStats[node] = [];
                independentAdditions.Remove(node);
            }

        // Path of Building applies PassiveSkillEffect after the first pass and before its per-node scaling pass.
        // Might of the Meek scales both the node's own stats and radius additions; Warrior's Tale scales only the
        // tattoo's own stats on tattooed nodes (keeping Light of Meaning / Perandus Pact / Nightmare additions at
        // effectPct only).
        foreach (ushort node in effectPct.Keys.Concat(tattooEffect.Keys).Concat(independentAdditions.Keys).Distinct())
        {
            int effect = effectPct.GetValueOrDefault(node);
            int tattoo = effect + tattooEffect.GetValueOrDefault(node);
            var separate = independentAdditions.GetValueOrDefault(node) ?? [];
            if (effect == 0 && tattoo == 0 && separate.Count == 0) continue;
            if (tree.Find(node) is not { IsKeystone: false } passive) continue;
            if (allocated.Contains(node) && nodeStats.TryGetValue(node, out var stats))
            {
                if (!suppressedNotables.Contains(node) && !suppressedAllocatedNotables.Contains(node)
                    && !suppressedSmalls.Contains(node))
                    nodeStats[node] = [.. (tattoo == 0 ? stats : ScaleStats(stats, tattoo)),
                        .. (effect == 0 ? separate : ScaleStats(separate, effect))];
            }
            else if (!allocated.Contains(node))
            {
                if (suppressedNotables.Contains(node)) continue;
                if (!effectiveUnallocated.TryGetValue(node, out var unallocated))
                    unallocated = BaseUnallocated(node, passive);
                effectiveUnallocated[node] = [.. (tattoo == 0 ? unallocated : ScaleStats(unallocated, tattoo)),
                    .. (effect == 0 ? separate : ScaleStats(separate, effect))];
            }
        }

        // The second pass is the per-node scaling (Anatomical Knowledge, the Tempered/Transcendent jewels, ...) and
        // Unnatural Instinct's copy of the unallocated small passives in its radius.
        var scalingStats = new Dictionary<uint, int>();
        var copiedSmallStats = new Dictionary<uint, int>();
        HashSet<ushort>? anointedByEquipment = null;
        foreach (var (socket, conversion) in radiusJewels)
        {
            if (conversion.CopyUnallocatedSmalls)
                foreach (ushort node in tree.NodesInRadius(socket, conversion.Radius))
                {
                    if (allocated.Contains(node) || tree.Find(node) is not { } passive
                        || passive.IsNotable || passive.IsKeystone || passive.IsAscendancy || passive.IsStart
                        || passive.IsJewelSocket || passive.IsMastery || passive.IsProxy || passive.IsExpansion)
                        continue;
                    AddCounts(copiedSmallStats, UnallocatedStats(node, passive));
                }
            if (conversion.CopyUnallocatedNotables)
                foreach (ushort node in tree.NodesInRadius(socket, conversion.Radius))
                {
                    // A notable a worn item's anointment allocates is not unallocated: the anointment grants it, once.
                    anointedByEquipment ??= [.. AnointPassives.Granted(equipment.Select(e => e.Item.Item), catalog.Mods, allocated)];
                    if (allocated.Contains(node) || anointedByEquipment.Contains(node) || tree.Find(node) is not { } passive
                        || !passive.IsNotable || passive.IsKeystone || passive.IsAscendancy || passive.IsStart
                        || passive.IsJewelSocket || passive.IsMastery || passive.IsProxy || passive.IsExpansion)
                        continue;
                    AddCounts(copiedSmallStats, UnallocatedStats(node, passive));
                }
            if (conversion.Scaling is { } scaling)
            {
                var allocatedCounts = new Dictionary<uint, int>();
                var unallocatedCounts = new Dictionary<uint, int>();
                foreach (ushort node in tree.NodesInRadius(socket, conversion.Radius))
                {
                    if (tree.Find(node) is not { } passive || passive.IsAscendancy || passive.IsStart
                        || passive.IsJewelSocket || passive.IsMastery || passive.IsProxy || passive.IsExpansion)
                        continue;
                    if (allocated.Contains(node) && nodeStats.TryGetValue(node, out var stats))
                        AddScalingCounts(allocatedCounts, stats);
                    else if (!allocated.Contains(node))
                        AddScalingCounts(unallocatedCounts, UnallocatedStats(node, passive));
                }
                foreach (var stat in scaling)
                {
                    int count = stat.Allocated ? allocatedCounts.GetValueOrDefault(stat.Count)
                        : unallocatedCounts.GetValueOrDefault(stat.Count);
                    int value = stat.ValueIsDivisor
                        ? (stat.Value != 0 ? (int)Math.Floor(count / (double)stat.Value) : 0)
                        : (int)Math.Floor(count * (double)stat.Value / stat.Per);
                    scalingStats[stat.Target] = scalingStats.GetValueOrDefault(stat.Target) + value;
                }
            }
        }
        IReadOnlyList<(uint Key, int Value)> UnallocatedStats(ushort node, PassiveTree.Node passive)
        {
            if (effectiveUnallocated.TryGetValue(node, out var stats)) return stats;
            var alternate = conquered.Contains(node) && timeless.Spec is { } spec
                ? TimelessJewels.Alternate(passive, spec, node) : null;
            if (suppressedNotables.Contains(node)) return alternate?.Stats ?? [];
            stats = BaseUnallocated(node, passive);
            int pct = effectPct.GetValueOrDefault(node) + tattooEffect.GetValueOrDefault(node);
            if (pct != 0 && !passive.IsKeystone) stats = ScaleStats(stats, pct);
            return stats;
        }
        static IReadOnlyList<(uint Key, int Value)> ScaleStats(
            IReadOnlyList<(uint Key, int Value)> stats, int pct)
        {
            var scaled = new List<(uint Key, int Value)>(stats.Count);
            foreach (var (key, value) in stats)
            {
                int scaledValue = RadiusJewelCatalogue.ScaleEffect(value, pct);
                if (scaledValue != 0) scaled.Add((key, scaledValue));
            }
            return scaled;
        }
        static void AddCounts(Dictionary<uint, int> counts, IReadOnlyList<(uint Key, int Value)> stats)
        {
            foreach (var (key, value) in stats)
                counts[key] = counts.GetValueOrDefault(key) + value;
        }
        static void AddScalingCounts(Dictionary<uint, int> counts, IReadOnlyList<(uint Key, int Value)> stats)
        {
            foreach (var (key, value) in stats)
                if (!AttributeModifiers.IsInput(key))
                    counts[key] = counts.GetValueOrDefault(key) + value;
            var (strength, dexterity, intelligence) = RadiusJewelCatalogue.Attributes(stats);
            if (strength != 0) counts[Stat.BaseStrength] = counts.GetValueOrDefault(Stat.BaseStrength) + strength;
            if (dexterity != 0) counts[Stat.BaseDexterity] = counts.GetValueOrDefault(Stat.BaseDexterity) + dexterity;
            if (intelligence != 0) counts[Stat.BaseIntelligence] = counts.GetValueOrDefault(Stat.BaseIntelligence) + intelligence;
        }
        var passives = new Dictionary<uint, int>();
        var classJewelStats = JewelPathEffects.PureTalentStats(tree, catalog.Mods, family, c.IntegerId, allocated, treeJewels);
        foreach (var (key, value) in classJewelStats)
            passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        foreach (ushort node in nodes)
        {
            if (nodeStats.TryGetValue(node, out var stats))
                foreach (var (key, value) in stats) passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
            if (!(tattoos.TryGetValue(node, out var replacement) && TattooCatalogue.Find(replacement)?.IsRunegraft == true)
                && masteries.TryGetValue(node, out ushort effect) && tree.FindEffect(effect) is { } mastery)
                foreach (var (key, value) in mastery.Stats)
                    passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        }
        // Forbidden Flame + Forbidden Flesh: stats go through the ascendancy policy as an allocated ascendancy node's do.
        if (forbiddenStats is not null)
            foreach (var (key, value) in forbiddenStats)
                passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        var combinedEffect = new Dictionary<ushort, int>(effectPct);
        foreach (var (node, pct) in tattooEffect)
            combinedEffect[node] = combinedEffect.GetValueOrDefault(node) + pct;
        foreach (var (key, value) in TattooCountingStats(tattoos, allocated.Where(n => !suppressedNotables.Contains(n)
            && !suppressedAllocatedNotables.Contains(n) && !suppressedSmalls.Contains(n)
            && !replacedByTimeless.Contains(n) && !replacedNotables.ContainsKey(n)).ToHashSet(), combinedEffect))
            passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        foreach (var (key, value) in scalingStats)
            passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        foreach (var (key, value) in copiedSmallStats)
            passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        // Socketed cluster jewels' own passives: each node gives its theme, notables or nothing (ClusterJewelStats).
        var clusterJewels = items.Items(PlayerInventories.PassiveJewels)
            .Where(i => ClusterSize(i.Item) is not null
                && (tree.JewelNodeForSlot(i.X) is { } ordinary && allocated.Contains(ordinary) || ClusterSlotOpen(player, i.X)))
            .OrderBy(i => i.X).ToList();
        var clusterAttributes = new Dictionary<uint, long>();
        var clusterStats = ClusterJewelStats.For(player, clusterJewels, catalog.Mods, Stats).ToArray();
        foreach (var (key, value) in clusterStats)
        {
            passives[key] = passives.GetValueOrDefault(key) + value;
            if (AttributeModifiers.IsInput(key))
                clusterAttributes[key] = clusterAttributes.GetValueOrDefault(key) + value;
        }
        Dictionary<uint, int>? thresholdBonuses = null;
        // Threshold jewels: Path of Building's Threshold pass sums the attributes of every ordinary passive in
        // radius, allocated or not, and grants the skill stat only when the total reaches the requirement. The
        // client applies the same local mods; this keeps the server's stat view in step. Unknown target stats are
        // skipped by ThresholdJewels.Read.
        foreach (var item in ordinaryJewelInputs)
        {
            if (Passives.ClusterNodeForSlot(item.X) is not null) continue;
            if (tree.JewelNodeForSlot(item.X) is not ushort thresholdSocket || !allocated.Contains(thresholdSocket))
                continue;
            var (thresholdRadius, thresholdEffects) = ThresholdJewels.Read(item.Item, catalog.Mods);
            if (thresholdEffects.Count == 0) continue;
            var thresholdAttributes = new Dictionary<uint, int>();
            foreach (ushort node in tree.NodesInRadius(thresholdSocket, thresholdRadius))
            {
                if (node == thresholdSocket || tree.Find(node) is not { IsAscendancy: false, IsStart: false,
                    IsJewelSocket: false, IsMastery: false, IsProxy: false, IsExpansion: false } passive)
                    continue;
                if (allocated.Contains(node) && nodeStats.TryGetValue(node, out var stats))
                    AddScalingCounts(thresholdAttributes, stats);
                else AddScalingCounts(thresholdAttributes, UnallocatedStats(node, passive));
            }
            foreach (var effect in thresholdEffects)
                if (ThresholdJewels.Met(effect, thresholdAttributes))
                {
                    passives[effect.Key] = passives.GetValueOrDefault(effect.Key) + effect.Value;
                    thresholdBonuses ??= [];
                    thresholdBonuses[effect.Key] = thresholdBonuses.GetValueOrDefault(effect.Key) + effect.Value;
                    Console.WriteLine($"[gateway] threshold jewel socket {thresholdSocket}: " +
                        $"{Stats.Name(effect.Key)} {effect.Value}");
                }
        }
        // Might in All Forms: Dexterity and Intelligence from allocated passives in the jewel's radius count toward
        // the Strength melee damage bonus. PoB reads the pre-radius node mod list (after timeless/tattoo replacement,
        // before radius conversions/additions/scaling), so use the pre-radius snapshot captured above.
        int meleeAttributes = 0;
        foreach (var (socket, conversion) in radiusJewels)
            if (conversion.StrengthMeleeBonus)
                foreach (ushort node in tree.NodesInRadius(socket, conversion.Radius))
                    if (allocated.Contains(node)
                        && preRadiusStats.TryGetValue(node, out var stats)
                        && tree.Find(node) is { IsAscendancy: false, IsStart: false, IsJewelSocket: false,
                            IsMastery: false, IsProxy: false, IsExpansion: false })
                        meleeAttributes += RadiusJewelCatalogue.MeleeAttributes(stats);
        if (meleeAttributes != 0)
        {
            const uint key = Stat.MeleeDamageBonusAttributesFromJewels;
            passives[key] = ActorScale.Saturate((long)passives.GetValueOrDefault(key) + meleeAttributes);
        }
        // The allocated passives' self buffs (PassiveBuffAuras) add their stats like the passives themselves.
        IEnumerable<ushort> selfBuffNodes = suppressedNotables.Count == 0 && suppressedAllocatedNotables.Count == 0
            && suppressedSmalls.Count == 0 && replacedNotables.Count == 0 ? nodes
            : nodes.Where(node => !suppressedNotables.Contains(node) && !suppressedAllocatedNotables.Contains(node)
                && !suppressedSmalls.Contains(node) && !replacedNotables.ContainsKey(node));
        PassiveBuffAuras.WithSelfBuffs(passives, selfBuffNodes, LeagueFor(player).HardMode);
        if (forbiddenGranted is ushort fg)
            PassiveBuffAuras.WithSelfBuffs(passives, [fg], LeagueFor(player).HardMode);
        // Only attributes need a wide source view. Keep each raw key until overrides have replaced its entire total.
        var passiveAttributes = standingAttrs is null
            ? new Dictionary<uint, long>()
            : new Dictionary<uint, long>(standingAttrs);
        foreach (var (name, value) in clusterAttributes)
            passiveAttributes[name] = passiveAttributes.GetValueOrDefault(name) + value;
        foreach (ushort node in nodes)
        {
            var effects = !(tattoos.TryGetValue(node, out var replacement) && TattooCatalogue.Find(replacement)?.IsRunegraft == true)
                && masteries.TryGetValue(node, out ushort effect) ? tree.FindEffect(effect)?.Stats : null;
            foreach (var (key, value) in (nodeStats.GetValueOrDefault(node) ?? []).Concat(effects ?? []))
            {
                if (AttributeModifiers.IsInput(key))
                    passiveAttributes[key] = passiveAttributes.GetValueOrDefault(key) + value;
            }
        }
        if (forbiddenStats is not null)
            foreach (var (key, value) in forbiddenStats)
                if (AttributeModifiers.IsInput(key))
                    passiveAttributes[key] = passiveAttributes.GetValueOrDefault(key) + value;
        foreach (var (key, value) in scalingStats.Concat(copiedSmallStats).Concat(classJewelStats.Select(pair => new KeyValuePair<uint, int>(pair.Key, pair.Value))))
            if (AttributeModifiers.IsInput(key))
                passiveAttributes[key] = passiveAttributes.GetValueOrDefault(key) + value;
        foreach (var (key, value) in MasteryCounts.Apply(passives, nodes, tree, deferRecharge: true))
            passiveAttributes[key] = passiveAttributes.GetValueOrDefault(key) + value;
        Item? omniAmulet = null;
        foreach (var (row, entry) in equipment)
            if (row == PlayerInventories.Amulet
                && PlainItemSum(entry.Item, catalog.Mods).GetValueOrDefault(Stat.ModifiersToAttributesInsteadApplyToAscendance) != 0)
                omniAmulet = entry.Item;
        var offhand = equipment.FirstOrDefault(e => e.Row == PlayerInventories.Offhand1).Item?.Item;
        var shield = offhand is not null && catalog.ByHash(offhand.TypeHash)?.Class == "Shield" ? offhand : null;
        bool passiveAegis = passives.GetValueOrDefault(Stat.MinionsGetShieldStatsInsteadOfYou) != 0;
        var aegisItems = shield is null || passiveAegis ? [] : worn.Select(i => i.Item)
            .Where(item => !ReferenceEquals(item, shield)
                && PlainItemSum(item, catalog.Mods).GetValueOrDefault(Stat.MinionsGetShieldStatsInsteadOfYou) != 0)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        IReadOnlyList<Item> ItemBonuses(IReadOnlyList<Item> activeItems)
            => shield is not null && (passiveAegis || aegisItems.Count > 0 && activeItems.Any(aegisItems.Contains))
                ? activeItems.Where(item => !ReferenceEquals(item, shield)).ToArray()
                : activeItems;

        StatConditions.Subject ConditionSubject(IReadOnlyDictionary<uint, long> raw, IReadOnlyList<Item>? activeItems = null,
            IReadOnlyCollection<Item>? influencedEquipment = null)
        {
            bool converts = omniAmulet is not null && activeItems?.Contains(omniAmulet) == true;
            var attributes = (converts ? default : AttributeInputs(raw)).Apply(c.Strength + (player.God ? 1000 : 0),
                c.Dexterity + (player.God ? 1000 : 0), c.Intelligence + (player.God ? 1000 : 0));
            var equipmentValues = EquipmentConditionValues(equipment, catalog, activeItems);
            var itemFlags = QualifiedEquipmentItemFlags(conditionFlags, equipment, catalog, activeItems);
            bool hasHollowPalmKeystone = raw.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0
                || passives.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0;
            bool unencumbered = false;
            WeaponProfile weapons;
            if (activeItems is null)
            {
                weapons = WeaponProfileFor(player);
                unencumbered = hasHollowPalmKeystone && weapons.Unarmed && IsUnencumberedSlots(player);
            }
            else
            {
                var inv = ItemsOf(player);
                bool SolvedInactive(uint id)
                {
                    for (int i = 0; i < equipment.Count; i++)
                    {
                        var entry = equipment[i];
                        if (entry.Item.Id != id) continue;
                        for (int k = 0; k < activeItems.Count; k++)
                            if (ReferenceEquals(activeItems[k], entry.Item.Item)) return false;
                        return true;
                    }
                    return true;
                }
                weapons = WeaponProfileFrom(
                    row => WeaponProfileRow(player, row, inv.Items(row)),
                    SolvedInactive, catalog, activeSet: true, () => false);
                if (hasHollowPalmKeystone && weapons.Unarmed)
                    unencumbered = IsUnencumberedSlots(equipment, SolvedInactive);
            }
            weapons = weapons.WithHollowPalm(hasHollowPalmKeystone && unencumbered);
            bool offHandEmpty = equipment.All(e => e.Row != PlayerInventories.Offhand1);
            bool axe = weapons.Axe;
            var rings = ConditionalRings(equipment, activeItems, catalog.Mods);
            var hands = ConditionalHands(equipment, activeItems, catalog.Mods);
            return new(DualWield: weapons.DualWield, Shield: weapons.Shield, TwoHanded: weapons.TwoHand,
                OneHanded: weapons.OneHand, OffHandEmpty: offHandEmpty, Axe: axe, Auras: auraEffects, Recent: recentEvents,
                Value: name => name switch
                {
                    "strength" => attributes.Strength, "dexterity" => attributes.Dexterity, "intelligence" => attributes.Intelligence,
                    "life" or "mana" or "energy_shield" => maximumPools[name],
                    _ => equipmentValues.TryGetValue(name, out int count) ? count : null,
                }, KnownRecent: TrackedItemRecentEvents, Flags: itemFlags, Amounts: recentAmounts,
                ItemValue: (item, key) => rings.Value(item, key) ?? hands.Value(item, key), NamedConditions: NamedItemConditionSuffixes,
                InfluencedEquipment: influencedEquipment,
                // Dyadus is read from the striking weapon. Folding it here would also add its chance to all hits.
                DeferFold: static name => name == "unique_ignite_chance_%_when_in_main_hand" || CappedManaCoefficient(name));
        }

        // Anointments and mod grants skip the jewel-allocated nodes already in allocated above.
        static Dictionary<uint, long>? GrantedPassiveAttributes(Player player, PassiveTree tree, HashSet<ushort> allocated,
            ushort? forbiddenGranted, IReadOnlyList<Item> activeBonuses, HashSet<ushort>? precollected = null)
        {
            var extraPassives = precollected ?? (GameEvents.GrantedPassives.Any ? GameEvents.CollectGrantedPassives(player, activeBonuses) : null);
            if (extraPassives is not { Count: > 0 }) return null;
            AscendancyCatalog.Definition? ascDef = null;
            bool ascLoaded = false;
            Dictionary<uint, long>? grantedAttrs = null;
            foreach (ushort graphId in extraPassives)
            {
                if (allocated.Contains(graphId) || graphId == forbiddenGranted
                    || tree.Find(graphId) is not { } passive)
                    continue;
                bool mainAscendancy = passive.IsAscendancy && passive.DescendancyKey == 0;
                if (mainAscendancy && !ascLoaded)
                {
                    ascLoaded = true;
                    ascDef = player.Character.MainAscendancy.Selection is { } sel ? Ascendancies.Find(sel) : null;
                }
                var stats = mainAscendancy && ascDef is not null
                    ? AscendancyPolicies.NodeStats(player, ascDef, graphId, passive.Stats) : passive.Stats;
                foreach (var (key, value) in stats)
                    if (AttributeModifiers.IsInput(key))
                    {
                        grantedAttrs ??= [];
                        grantedAttrs[key] = grantedAttrs.GetValueOrDefault(key) + value;
                    }
            }
            return grantedAttrs;
        }

        Dictionary<uint, long> RawAttributes(IEnumerable<Item> active, ushort? forbidden = null, HashSet<ushort>? precollectedGranted = null)
        {
            var items = active.ToArray();
            var itemBonuses = ItemBonuses(items);
            var extraGranted = precollectedGranted ?? (GameEvents.GrantedPassives.Any ? GameEvents.CollectGrantedPassives(player, itemBonuses) : null);
            var grantedAttrs = GrantedPassiveAttributes(player, tree, allocated, forbidden, itemBonuses, extraGranted);
            var raw = ItemModStats.RawAttributes(itemBonuses, ItemsFor(player).Mods);
            foreach (var (name, value) in passiveAttributes) raw[name] = raw.GetValueOrDefault(name) + value;
            AnointPassives.AddAttributes(items, catalog.Mods, tree, allocated, tattoos, raw, extraGranted, anointedAlternate);
            if (grantedAttrs is not null)
                foreach (var (name, value) in grantedAttrs) raw[name] = raw.GetValueOrDefault(name) + value;
            // Independent equipment-count modifiers settle before comparisons that read those final attributes.
            // Keep wide attribute inputs and use the same conditional view for qualification and final pools.
            for (int pass = 0; pass < 4; pass++)
            {
                var next = ItemModStats.RawAttributes(itemBonuses, ItemsFor(player).Mods, ConditionSubject(raw, items), Stats.Has);
                foreach (var (name, value) in passiveAttributes) next[name] = next.GetValueOrDefault(name) + value;
                AnointPassives.AddAttributes(items, catalog.Mods, tree, allocated, tattoos, next, extraGranted, anointedAlternate);
                if (grantedAttrs is not null)
                    foreach (var (name, value) in grantedAttrs) next[name] = next.GetValueOrDefault(name) + value;
                bool same = raw.Count == next.Count && raw.All(p => next.TryGetValue(p.Key, out long value) && p.Value == value);
                raw = next;
                if (same) break;
            }
            return raw;
        }
        int god = player.God ? 1000 : 0;
        int requirementsPct = AttributeRequirementsStat is var reqKey ? passives.GetValueOrDefault(reqKey) : 0;
        int Req(int value) => ScaledRequirement(value, requirementsPct);
        // A worn item needs the most any of its socketed gems needs too, as the client shows it: a gem the character is too
        // low for makes the whole item inactive, so its mods and every gem in it do nothing and its skills leave the skill
        // list and the skill bar (GemSkillEffectsAt). The gems' requirements are catalog data compared with the totals this
        // resolver counts itself, never the pools, which may not exist yet (the old check read them and switched items off
        // at login; PR #175 then dropped the rule entirely).
        bool ignoreAttributes = passives.GetValueOrDefault(Stat.KeystoneSupremeProdigy) != 0;
        ItemModStats.Worn WithGems(ItemModStats.Worn item)
        {
            if (ignoreAttributes) item = item with { Strength = 0, Dexterity = 0, Intelligence = 0 };

            foreach (var socket in item.Item.Sockets)
                if (socket is { Colour: SocketColour.Abyss, Gem: { } jewel } && catalog.ByHash(jewel.TypeHash) is { Class: "AbyssJewel" } eye)
                    item = item with { Level = Math.Max(item.Level, SentLevelRequirement(jewel, eye.DropLevel, catalog.Mods)) };
                else if (socket.Gem is { } gem && SocketedGemRequirements(player, gem, requirementsPct,
                    ignoreAttributes || SocketedGemAttributeRequirementsIgnored(catalog, item.Item, socket.Colour)) is var g)
                    item = item with { Level = Math.Max(item.Level, g.Level), Strength = Math.Max(item.Strength, g.Str),
                        Dexterity = Math.Max(item.Dexterity, g.Dex), Intelligence = Math.Max(item.Intelligence, g.Int) };
            return item;
        }
        var wornItems = worn
            .Select(i =>
            {
                // The native transformed item keeps the original sword's socket and equipment requirements.
                var basis = i.Item.OriginalItem ?? i.Item;
                if (catalog.ByHash(basis.TypeHash) is not { } type)
                    return new ItemModStats.Worn(i.Id, i.Item, 0, 0, 0, 0);
                var (str, dex, intel) = ItemModStats.AttributeRequirements(catalog, basis, type);
                var requirements = new ItemModStats.Worn(i.Id, basis, Req(str), Req(dex), Req(intel),
                    SentLevelRequirement(basis, type.DropLevel, catalog.Mods));
                return WithGems(ItemModStats.ApplyBaseRequirementOverrides(requirements, catalog.Mods))
                    with { Item = i.Item };
            }).ToList();
        // Keep equipment blocked by the slot rules in its slot, outside qualification, granted skills and stats.
        uint invalidOffHand = 0;
        var mainHand = equipment.FirstOrDefault(e => e.Row == PlayerInventories.Weapon1).Item;
        var offHand = equipment.FirstOrDefault(e => e.Row == PlayerInventories.Offhand1).Item;
        var handRules = GameEvents.ResolveEquipmentHandRules(player);
        if (offHand is not null
            && ((!handRules.TwoHandedInOffHand && (UsesBothHandSlots(offHand.Item, catalog.Mods)
                    || PlayerInventories.IsTwoHandedClass(catalog.ByHash(offHand.Item.TypeHash)?.Class)))
                || (!handRules.IgnoreHandConflict && mainHand is not null && UsesBothHandSlots(mainHand.Item, catalog.Mods))))
            invalidOffHand = offHand.Id;
        uint invalidHelmet = HelmetSlotDisabled(passives)
            ? equipment.FirstOrDefault(e => e.Row == PlayerInventories.Helmet).Item?.Id ?? 0 : 0;
        var incompatible = passives.GetValueOrDefault(Stat.KeystoneChaosInoculation) != 0
            ? wornItems.Where(w => IncompatibleWithChaosInoculation(w.Item, catalog.Mods)).Select(w => w.Id).ToHashSet()
            : null;
        bool disableAmulet = passives.GetValueOrDefault(Stat.DisableAmuletSlot) != 0;
        bool disableBelt = passives.GetValueOrDefault(Stat.DisableBeltSlot) != 0;
        if (disableAmulet || disableBelt)
        {
            for (int i = 0; i < equipment.Count; i++)
            {
                var (row, entry) = equipment[i];
                if (disableAmulet && row == PlayerInventories.Amulet || disableBelt && row == PlayerInventories.Belt)
                    (incompatible ??= []).Add(entry.Id);
            }
        }
        var disabledWeapons = new HashSet<Item>(ReferenceEqualityComparer.Instance);
        if (sourcesKey.WeaponsDisabled)
            foreach (var (row, entry) in equipment)
                if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1)
                    disabledWeapons.Add(entry.Item);
        var qualifying = invalidOffHand == 0 && invalidHelmet == 0 && incompatible is not { Count: > 0 }
            ? wornItems : wornItems.Where(w => w.Id != invalidOffHand && w.Id != invalidHelmet && incompatible?.Contains(w.Id) != true).ToList();
        // The mod catalog lets the resolver see the hidden modifier that waives requirements.
        HashSet<uint> inactive;
        IReadOnlyList<Item> active;
        {
            // Keep forbiddenGranted out of the method-level display class allocated before the cache-hit fast return.
            ushort? resolveForbidden = forbiddenGranted;
            (int Str, int Dex, int Int) Totals(IReadOnlyList<ItemModStats.Worn> active)
            {
                var ids = active.Select(w => w.Id).ToHashSet();
                var candidateItems = WithWornModifierEffects(AbyssJewels.Sources(active.Select(w => w.Item)
                    .Where(item => !disabledWeapons.Contains(item))
                    .Concat(RingReflections(equipment, i => ids.Contains(i.Id), catalog.Mods)), catalog).ToArray(), catalog, passives);
                var raw = RawAttributes(candidateItems, resolveForbidden);
                int requirement = 0;
                bool converts = omniAmulet is not null && candidateItems.Contains(omniAmulet);
                if (converts)
                {
                    var values = PlainItemSum(omniAmulet!, catalog.Mods);
                    var league = LeagueFor(player);
                    int total = ComputeOmniscienceTotal(raw, values.GetValueOrDefault(Stat.BaseAscendance), league);
                    requirement = OmniscienceRequirement(total, values.GetValueOrDefault(Stat.AttributeRequirementsCanBeSatisfiedByPctOfAscendance), league);
                }
                var (str, dex, intel) = (converts ? default : AttributeInputs(raw))
                    .Apply(c.Strength + god, c.Dexterity + god, c.Intelligence + god);
                return (GameEvents.ResolveRequirementAttribute(player, Stat.Strength, Math.Max(str, requirement)),
                    GameEvents.ResolveRequirementAttribute(player, Stat.Dexterity, Math.Max(dex, requirement)),
                    GameEvents.ResolveRequirementAttribute(player, Stat.Intelligence, Math.Max(intel, requirement)));
            }
            (inactive, active) = ResolveRestrictedEquipment(qualifying, equipment,
                GameEvents.ResolveRequirementLevel(player, level ?? player.Pools.Level),
                Totals, before, exemptions, catalog.Mods);
        }
        if (invalidOffHand != 0) inactive.Add(invalidOffHand);
        if (invalidHelmet != 0) inactive.Add(invalidHelmet);
        if (incompatible is { Count: > 0 }) inactive.UnionWith(incompatible);
        // Manifest still needs its qualified skill host, but its disabled weapon contributes no equipment stats.
        if (disabledWeapons.Count != 0) active = active.Where(item => !disabledWeapons.Contains(item)).ToArray();
        var equippedActive = active;
        var anointedNodes = AnointPassives.Apply(equippedActive, catalog.Mods, tree, allocated, tattoos, passives,
            LeagueFor(player).HardMode, excluded: null, alternateFor: anointedAlternate);
        MasteryCounts.ApplyRecharge(passives, nodes, tree);
        // Bound By Destiny counts the reflected ring's influence as well as the original's.
        var reflectedRings = RingReflections(equipment, i => !inactive.Contains(i.Id), catalog.Mods).ToArray();
        if (reflectedRings.FirstOrDefault() is { } reflectedRing)
            active = [.. active, reflectedRing];
        if (treeJewels.Count > 0)
        {
            var jewelAllocations = anointedNodes.Count == 0 ? allocated : allocated.Concat(anointedNodes).ToHashSet();
            foreach (var jewel in treeJewels)
                if (tree.JewelNodeForSlot(jewel.X) is ushort source && tree.ClusterNodeForSlot(jewel.X) is null)
                {
                    int count = InspiredLearning.Granted(jewel.Item, catalog.Mods, tree, source, jewelAllocations);
                    if (count > 0) passives[StolenMods.RandomSourceStat] = passives.GetValueOrDefault(StolenMods.RandomSourceStat) + count;
                }
        }
        var influencedEquipment = active;
        active = AbyssJewels.Sources(active, catalog).ToArray();
        // The Bow Mastery's increased effect on the equipped quiver's own modifiers: scale the quiver in the copy
        // whose stats become the character's, before the raw attributes and the item sum read it.
        active = WithWornModifierEffects(active, catalog, passives);
        var itemBonuses = ItemBonuses(active);
        // Additional passives granted by active items or mod rules (deduplicated against the allocated tree, anointed
        // equipment passives, and Forbidden Flame/Flesh). Their attribute inputs already participated in ResolveEquipment
        // via RawAttributes; pass the collected set into the final RawAttributes call below so it is neither re-collected nor double-counted.
        var extraPassives = GameEvents.CollectGrantedPassives(player, itemBonuses);
        if (extraPassives is { Count: > 0 })
        {
            List<ushort>? appliedGranted = null;
            foreach (ushort graphId in extraPassives)
            {
                if (allocated.Contains(graphId) || graphId == forbiddenGranted
                    || anointedNodes.Contains(graphId) || tree.Find(graphId) is not { } passive)
                    continue;
                var stats = passive.IsAscendancy && passive.DescendancyKey == 0 && selectedDefinition is not null
                    ? AscendancyPolicies.NodeStats(player, selectedDefinition, graphId, passive.Stats) : passive.Stats;
                foreach (var (key, value) in stats)
                    passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
                (appliedGranted ??= []).Add(graphId);
            }
            if (appliedGranted is not null)
            {
                bool hardMode = LeagueFor(player).HardMode;
                var grantedBuffs = PassiveBuffAuras.SelfBuffsFor(appliedGranted, hardMode);
                if (grantedBuffs.Count > 0)
                {
                    var alreadyApplied = PassiveBuffAuras.SelfBuffsFor(nodes, hardMode);
                    foreach (var buff in grantedBuffs)
                    {
                        bool seen = false;
                        for (int b = 0; b < alreadyApplied.Count; b++)
                            if (alreadyApplied[b].Template == buff.Template) { seen = true; break; }
                        if (seen) continue;
                        foreach (var (key, value) in buff.Stats)
                            passives[key] = (int)Math.Clamp((long)passives.GetValueOrDefault(key) + value, int.MinValue, int.MaxValue);
                    }
                }
            }
        }
        GameEvents.AddPlayerModifiers(player, passives);
        var rawAttributes = RawAttributes(active, forbiddenGranted, extraPassives);
        // Qualification for this exact build is now known. Re-evaluate reservation-only conditions from that active set,
        // so an item's first action after a requirement change cannot use the previous inactive cache.
        conditionFlags = RequalifyLifeReservation(conditionFlags, player, active, lifeReservationConditions);
        var qualifiedSlotFlags = new Dictionary<string, bool>(conditionFlags);
        foreach (var (key, value) in ConditionalRings(equipment, active, catalog.Mods).Flags) qualifiedSlotFlags[key] = value;
        conditionFlags = qualifiedSlotFlags;
        var curseInputs = SelfCurseConditionInputs(player, itemBonuses, passives, conditionNow, recentEvents);
        bool cursedByVulnerability = Stat.CursedByVulnerability is var cursedKey && curseInputs.GetValueOrDefault(cursedKey) != 0;
        bool cursed = PlayerIsCursed(player, curseInputs, conditionNow, cursedByVulnerability);
        auraEffects = StatConditions.AuraSet(AffectingAuras(player).Where(a => a.EffectId != "Vulnerability").Select(a => a.EffectId)
            .Concat(cursedByVulnerability ? ["Vulnerability"] : []));
        bool lowLife = CriticalOnLowLife(player, curseInputs);
        bool convertsForFlag = omniAmulet is not null && active.Contains(omniAmulet);
        var freshAttributes = (convertsForFlag ? default : AttributeInputs(rawAttributes)).Apply(
            c.Strength + (player.God ? 1000 : 0),
            c.Dexterity + (player.God ? 1000 : 0),
            c.Intelligence + (player.God ? 1000 : 0));
        int topAttr = Math.Max(freshAttributes.Strength, Math.Max(freshAttributes.Dexterity, freshAttributes.Intelligence));
        int secondAttr = freshAttributes.Strength == topAttr
            ? Math.Max(freshAttributes.Dexterity, freshAttributes.Intelligence)
            : freshAttributes.Dexterity == topAttr
                ? Math.Max(freshAttributes.Strength, freshAttributes.Intelligence)
                : Math.Max(freshAttributes.Strength, freshAttributes.Dexterity);
        conditionFlags = new Dictionary<string, bool>(conditionFlags)
        {
            ["_while_on_low_life"] = lowLife,
            ["_while_not_low_life"] = player.PlayerLife > 0 && !lowLife,
            ["_while_not_on_low_life"] = player.PlayerLife > 0 && !lowLife,
            ["_while_on_full_life"] = CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, curseInputs),
            ["cursed_by_vulnerability"] = cursedByVulnerability,
            ["_while_cursed"] = player.PlayerLife > 0 && cursed,
            ["_while_not_cursed"] = player.PlayerLife > 0 && !cursed,
            ["_while_blinded"] = conditionFlags.GetValueOrDefault("_while_blinded")
                && !(Stat.CannotBeBlinded is var blindImmunity && curseInputs.GetValueOrDefault(blindImmunity) != 0),
            ["_while_two_highest_attributes_equal"] = topAttr > 0 && topAttr == secondAttr,
        };
        var phaseInputs = curseInputs;
        conditionFlags = RequalifyAvatarOfFire(player, RequalifyElusive(player,
            RequalifyHerEmbrace(player, conditionFlags, active, phaseInputs), phaseInputs, active), phaseInputs, active);
        conditionFlags = RequalifySourcePhasing(player, conditionFlags, phaseInputs, recentEvents, auraEffects, conditionNow);
        conditionFlags = QualifiedEquipmentItemFlags(conditionFlags, equipment, catalog, active);
        // From here the map is only read, never requalified: wrap it so the build records which flags it
        // reads. The cached key then compares only those (Matches), like ReadAmounts. Nine flags are
        // marked read on purpose, so their flips must still miss the cache even when no conditional stat
        // reads them: seven are consumed from the cached key by other decisions -- source_phasing
        // (player.SourcePhasing), _while_in_her_embrace (ConditionalItemPools sameHerEmbrace),
        // _while_you_have_avatar_of_fire and _while_affected_by_elusive (the avatar / elusive gates),
        // source_onslaught (the charge-onslaught gate), _while_no_life_is_reserved and
        // _while_no_mana_reserved (the reservation mastery gate) -- and two are the ring-slot flags,
        // _if_left_ring_is_magic_item and _if_right_ring_is_magic_item: the ring-slot conditions are
        // answered through ConditionalRings(...).Value, which reads the equipment list directly and never
        // touches this map, so without the mark a same-item move between ring slots would flip no read
        // flag and the cached sum would be reused with the old slot's answer.
        var flagReads = new ReadFlags(conditionFlags);
        flagReads.MarkRead("source_phasing");
        flagReads.MarkRead("_while_in_her_embrace");
        flagReads.MarkRead("_while_you_have_avatar_of_fire");
        flagReads.MarkRead("_while_affected_by_elusive");
        flagReads.MarkRead("source_onslaught");
        if (phaseInputs.GetValueOrDefault(Stat.GainOnslaughtDuringSoulGainPrevention) != 0)
            flagReads.MarkRead(DuringSoulGainPrevention);
        flagReads.MarkRead("_if_changed_stance_recently");
        flagReads.MarkRead("_while_no_life_is_reserved");
        flagReads.MarkRead("_while_no_mana_reserved");
        flagReads.MarkRead("_if_left_ring_is_magic_item");
        flagReads.MarkRead("_if_right_ring_is_magic_item");
        conditionFlags = flagReads;
        int qualifiedItemReservationPercent = LifeReservation.ItemPercentStat is var itemReservationKey
            ? WornItemSum(player, itemBonuses).GetValueOrDefault(itemReservationKey)
            : 0;
        sourcesKey = sourcesKey with
        {
            Flags = conditionFlags,
            Auras = auraEffects,
            QualifiedItemLifeReservationPercent = qualifiedItemReservationPercent,
        };
        // A stat whose id carries a condition only counts while that condition holds (issue #504). The subject answers
        // from state the server already keeps: the weapon profile, the auras running right now, the events of the last
        // four seconds (RecentEvents), and the attributes an "if you have at least N X" id compares. A condition it
        // cannot answer stays unmodelled and keeps its previous behaviour rather than counting wrongly.
        var conditionSubject = ConditionSubject(rawAttributes, active, influencedEquipment);
        var sources = ItemModStats.Plus(FoldPassiveConditions(passives, conditionSubject, out bool hasConditionalPassives),
            ItemModStats.Global(itemBonuses, ItemsFor(player).Mods, Stats, conditionSubject));
        // The tree's base_devotion and the item's ..._per_10_devotion stats meet here: replace the latter with their
        // normal stat at floor(Devotion / 10) steps before the pools and panels read this view.
        DevotionStats.Apply(sources, Stats, conditionFlags);
        GrandSpectrum.Apply(sources, Stats);
        // The first snapshot after equipment/point changes must use the new limits and conversion, before the charge
        // ticker observes them. Rebuild the conditional sum from its inputs, never add a second folded contribution.
        for (int pass = 0; pass < 4; pass++)
        {
            var chargeFlags = RequalifySourcePhasing(player,
                RequalifyChargeConditions(player, conditionFlags, sources), phaseInputs, recentEvents, auraEffects, conditionNow);
            // Compare without recording: this check touches every flag in the requalified map,
            // and a recorded read would mark all of them read -- the moving flag included --
            // even though no conditional stat reads them. The requalification result, not the
            // comparison, is what the build keeps.
            if (chargeFlags.All(p => conditionFlags is ReadFlags recorded
                ? recorded.TryGetValueUnrecorded(p.Key, out bool prior) && p.Value == prior
                : conditionFlags.TryGetValue(p.Key, out bool plain) && p.Value == plain)) break;
            // Keep the read set across the replacement: the new map is a requalification of the same build.
            conditionFlags = conditionFlags is ReadFlags recorded ? recorded.Rewrap(chargeFlags) : chargeFlags;
            var passSubject = ConditionSubject(rawAttributes, active, influencedEquipment);
            sources = ItemModStats.Plus(FoldPassiveConditions(passives, passSubject, out hasConditionalPassives),
                ItemModStats.Global(itemBonuses, ItemsFor(player).Mods, Stats, passSubject));
            DevotionStats.Apply(sources, Stats, conditionFlags);
            GrandSpectrum.Apply(sources, Stats);
        }
        ApplyCappedManaStats(sources, recentAmounts);
        sourcesKey = sourcesKey with { Flags = conditionFlags };
        if (sources.GetValueOrDefault(Stat.ElementalDamagePctToAddAsChaosPerShaperItemEquipped) is int perShaper and not 0
            && conditionSubject.Value?.Invoke("equipped_shaper") is int shaperItems and > 0)
            sources[Stat.ElementalDamagePctToAddAsChaos] = ActorScale.Saturate(
                sources.GetValueOrDefault(Stat.ElementalDamagePctToAddAsChaos) + (long)perShaper * shaperItems);

        int defences = sources.GetValueOrDefault(Stat.GlobalDefencesPlusPctIfNoDefenceModifiersOnEquipmentExceptBodyArmour);
        int extraShield = sources.GetValueOrDefault(Stat.MaximumEnergyShieldPlusIfNoDefenceModifiersOnEquipmentExceptBodyArmour);
        if ((defences != 0 || extraShield != 0)
            && !equipment.Any(e => e.Row != PlayerInventories.BodyArmour && !inactive.Contains(e.Item.Id)
                && e.Item.Item.Mods.Any(mod => catalog.Mods.ByHash(mod.Hash)?.Tags.Contains("defences") == true)))
        {
            if (defences != 0)
                sources[Stat.GlobalDefencesPlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.GlobalDefencesPlusPct) + defences);
            if (extraShield != 0)
                sources[Stat.BaseMaximumEnergyShield] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.BaseMaximumEnergyShield) + extraShield);
        }
        if (!ItemEffectRules.Enabled)
        {
            // The legacy trigger reads the item-local level from actual active equipment.
            const uint itemMark = Stat.CurseOnHitLevelAssassinsMark;
            int markLevel = 0;
            foreach (var (_, equipped) in wornEquipment ?? items.EquipmentSnapshot())
                if (!inactive.Contains(equipped.Id))
                    markLevel = Math.Max(markLevel, ItemModStats.LocalValue(equipped.Item, catalog.Mods, itemMark));
            if (markLevel > 0) sources[itemMark] = markLevel;
        }
        // The conditional modifier folds into the wearer's regeneration. Retain the item roll for nearby allies.
        const uint matua = Stat.YouAndNearbyAlliesLifeRegenerationRatePerMinutePctIfHaveBlockedRecently;
        if (WornItemSum(player, itemBonuses).GetValueOrDefault(matua) is > 0 and var sharedRegen)
            sources[matua] = sharedRegen;
        ApplyMinionSocketConversions(active, catalog, sources);
        // Clamp only this outgoing integer view; the authoritative attribute inputs remain wide beside it.
        foreach (var (name, value) in rawAttributes)
            sources[name] = AttributeModifiers.Signed(value);
        AbyssJewels.Count(active, catalog, Stats, sources);
        ApplyJewelRound5Sources(sources, rawAttributes, sourcesKey.Nodes, tree,
            HasJewelRound5WeaponStanceStat(sources)
                ? WeaponProfileFrom(row => WeaponProfileRow(player, row, items.Items(row)),
                    inactive.Contains, catalog, activeSet: true, () => false)
                    .WithHollowPalm(sources.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0
                        && IsUnencumberedSlots(equipment, inactive.Contains))
                : null);
        // Per-empty-socket modifiers (The Untouched Soul: Red -> Life, Green -> Accuracy, Blue -> Mana,
        // White -> All Elemental Resistances) multiply by empty sockets on genuine active equipped items.
        EmptySocketPools.Apply(equippedActive, sources);
        EmptySocketPools.ApplyItemSocketScaling(equippedActive, catalog.Mods, sources);
        EmptySocketPools.ApplySocketedRedGemRecoup(equippedActive, catalog, sources);
        EmptySocketPools.ApplySocketedImmortalAmbition(equippedActive, catalog, sources);
        ApplySocketedGhastlyEyeBonuses(active, catalog, sources);
        int corruptedThreshold = sources.GetValueOrDefault(Stat.HalfPhysicalBypassesEsHalfChaosDamagesEsWhenXCorruptedItemsEquipped);
        int leechChaosThreshold = sources.GetValueOrDefault(Stat.LifeLeechUsesChaosDamageWhenXCorruptedItemsEquipped);
        bool shepherd = sources.GetValueOrDefault(Stat.KeystoneShepherdOfSoulsIfAtLeast4CorruptedItemsEquipped) != 0;
        bool everlasting = sources.GetValueOrDefault(Stat.KeystoneEverlastingSacrificeIfAtLeast6CorruptedItemsEquipped) != 0;
        bool sacrifice = sources.GetValueOrDefault(Stat.KeystoneSacrificeOfBloodIfAtLeast8CorruptedItemsEquipped) != 0;
        int perMagic = sources.GetValueOrDefault(Stat.DamagePlusPctPerEquippedMagicItem);
        int corruptedSouls = sources.GetValueOrDefault(Stat.GainSoulEaterWithEquippedCorruptedItemsOnVaalSkillUseMs);
        if (corruptedThreshold > 0 || leechChaosThreshold > 0 || corruptedSouls > 0 || shepherd || everlasting || sacrifice || perMagic != 0)
        {
            // Hidden Potential and corruption thresholds count physical slots by id, excluding passive
            // jewels, reflected modifiers, module-supplied items and a disabled third ring.
            int corruptedWorn = 0, magicWorn = 0;
            var slots = wornEquipment ?? items.EquipmentSnapshot();
            for (int i = 0; i < slots.Count; i++)
            {
                var (row, equipped) = slots[i];
                if (inactive.Contains(equipped.Id)) continue;
                var effective = equipped.Item;
                if (!ReferenceEquals(slots, equipment))
                {
                    // Stat projections can remove a slot or replace its item (Energy Blade).
                    int j = 0;
                    while (j < equipment.Count && (equipment[j].Row != row || equipment[j].Item.Id != equipped.Id)) j++;
                    if (j == equipment.Count) continue;
                    effective = equipment[j].Item.Item;
                }
                if (equipped.Item.Corrupted) corruptedWorn++;
                if (effective.Rarity == ItemRarity.Magic) magicWorn++;
            }
            if (perMagic != 0 && magicWorn > 0)
                sources[Stat.DamagePlusPct] = ActorScale.Saturate(sources.GetValueOrDefault(Stat.DamagePlusPct) + (long)magicWorn * perMagic);
            if (shepherd && corruptedWorn >= 4) sources[Stat.KeystoneShepherdOfSouls] = 1;
            if (corruptedSouls > 0 && corruptedWorn >= 5)
                sources[Stat.GainSoulEaterForXMsOnVaalSkillUse] = Math.Max(
                    sources.GetValueOrDefault(Stat.GainSoulEaterForXMsOnVaalSkillUse), corruptedSouls);
            if (everlasting && corruptedWorn >= 6) sources[Stat.KeystoneEverlastingSacrifice] = 1;
            if (sacrifice && corruptedWorn >= 8) sources[Stat.KeystoneSacrificeOfBlood] = 1;
            if (leechChaosThreshold > 0 && corruptedWorn >= leechChaosThreshold)
                sources[Stat.LifeLeechUsesChaosDamage] = 1;
            if (corruptedThreshold > 0 && corruptedWorn >= corruptedThreshold)
            {
                sources[Stat.PctPhysicalDamageBypassesEnergyShield] = Math.Max(50, sources.GetValueOrDefault(Stat.PctPhysicalDamageBypassesEnergyShield));
                // The jewel adds to the non-bypass share from equipment and the Energy Shield mastery.
                sources[Stat.BaseChaosDamageDamagesEnergyShieldPct] = ActorScale.Saturate(
                    50L + sources.GetValueOrDefault(Stat.BaseChaosDamageDamagesEnergyShieldPct));
            }
        }
        foreach (var (slot, entry) in equipment)
            if (slot is PlayerInventories.Amulet or PlayerInventories.Boots && !inactive.Contains(entry.Id)
                && active.Contains(entry.Item))
                ApplyLocalUniqueCombatStats(player, slot, entry.Item, catalog.Mods, sources);
        ApplyItemLocalRows(equipment, inactive, active, catalog.Mods, sources, LeagueFor(player));
        ItemStatAliases.Apply(sources, LeagueFor(player));
        int foulbornLightning = sources.GetValueOrDefault(Stat.LightningSkillGemLevelPlusIfAtLeast4FoulbornUniquesEquipped);
        int foulbornCold = sources.GetValueOrDefault(Stat.ColdSkillGemLevelPlusIfAtLeast4FoulbornUniquesEquipped);
        if ((foulbornLightning != 0 || foulbornCold != 0)
            && equippedActive.Count(item => item.Foulborn && item.Rarity == ItemRarity.Unique) >= 4)
        {
            if (foulbornLightning != 0)
                sources[Stat.LightningSkillGemLevelPlus] = ActorScale.Saturate(
                    (long)sources.GetValueOrDefault(Stat.LightningSkillGemLevelPlus) + foulbornLightning);
            if (foulbornCold != 0)
                sources[Stat.ColdSkillGemLevelPlus] = ActorScale.Saturate(
                    (long)sources.GetValueOrDefault(Stat.ColdSkillGemLevelPlus) + foulbornCold);
        }
        int esh = sources.GetValueOrDefault(Stat.HitsIgnoreEnemyLightningResistanceIfAllEquippedRingsAreSynaptic);
        int tul = sources.GetValueOrDefault(Stat.HitsIgnoreEnemyColdResistanceIfAllEquippedRingsAreCryonic);
        if (esh != 0 || tul != 0)
        {
            var synaptic = catalog.Find("Metadata/Items/Rings/RingB3");
            var cryonic = catalog.Find("Metadata/Items/Rings/RingB1");
            bool allSynaptic = true, allCryonic = true;
            bool hasRing = false;
            foreach (var slot in equipment)
            {
                if (slot.Row is not (PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3)
                    || inactive.Contains(slot.Item.Id) || !active.Contains(slot.Item.Item)) continue;
                hasRing = true;
                allSynaptic &= slot.Item.Item.TypeHash == synaptic?.Hash;
                allCryonic &= slot.Item.Item.TypeHash == cryonic?.Hash;
            }
            if (hasRing && esh != 0 && allSynaptic)
                sources[Stat.VirtualHitsIgnoreEnemyLightningResistance] = esh;
            if (hasRing && tul != 0 && allCryonic)
                sources[Stat.VirtualHitsIgnoreEnemyColdResistance] = tul;
        }

        // The Cloak of Tawm'r Isley's identification flag is local in the item data.
        // Its drops use the same character sources as other equipment loot rules.
        if (equipment.FirstOrDefault(entry => entry.Row == PlayerInventories.BodyArmour).Item is { } lootArmour
            && !inactive.Contains(lootArmour.Id) && active.Contains(lootArmour.Item)
            && ItemModStats.LocalValue(lootArmour.Item, catalog.Mods, Stat.MagicItemsDropIdentified) != 0)
            sources[Stat.MagicItemsDropIdentified] = 1;
        // The mod grants an unqualified final stat. Keep the two active hands separate until multiplication.
        if (sources.ContainsKey(Stat.WeaponTreeDamagePlusPctFinal)
            || sources.ContainsKey(Stat.WeaponTreeCastSpeedPlusPctFinal)
            || sources.ContainsKey(Stat.WeaponTreeMaximumManaPlusPctFinal)
            || sources.ContainsKey(Stat.SpectralThrowAnSpectralHelixActiveSkillProjectileSpeedPlusPctVariationFinal))
        {
            foreach (var (row, equipped) in equipment)
            {
                if (row is not (PlayerInventories.Weapon1 or PlayerInventories.Offhand1)
                    || inactive.Contains(equipped.Id) || !active.Contains(equipped.Item)) continue;
                var held = PlainItemSum(equipped.Item, catalog.Mods);
                void Assign(uint raw, uint main, uint off)
                {
                    if (held.GetValueOrDefault(raw) is int value and not 0)
                        sources[row == PlayerInventories.Weapon1 ? main : off] = value;
                }
                Assign(Stat.WeaponTreeDamagePlusPctFinal, Stat.WeaponTreeDamagePlusPctFinalInMainHand, Stat.WeaponTreeDamagePlusPctFinalInOffHand);
                Assign(Stat.WeaponTreeCastSpeedPlusPctFinal, Stat.WeaponTreeCastSpeedPlusPctFinalInMainHand, Stat.WeaponTreeCastSpeedPlusPctFinalInOffHand);
                Assign(Stat.WeaponTreeMaximumManaPlusPctFinal, Stat.WeaponTreeMaximumManaPlusPctFinalInMainHand, Stat.WeaponTreeMaximumManaPlusPctFinalInOffHand);
                Assign(Stat.SpectralThrowAnSpectralHelixActiveSkillProjectileSpeedPlusPctVariationFinal,
                    Stat.SpectralThrowAndSpectralHelixActiveSkillProjectileSpeedPlusPctVariationFinalFromMainHand,
                    Stat.SpectralThrowAndSpectralHelixActiveSkillProjectileSpeedPlusPctVariationFinalFromOffHand);
            }
        }
        ApplyRingSlotStats(equipment, inactive, active, catalog, conditionSubject, sources);
        foreach (uint key in ItemStatAliases.RingFinalStats)
        {
            decimal factor = 1;
            foreach (var (row, equipped) in equipment)
                if (row is PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3
                    && !inactive.Contains(equipped.Id) && active.Contains(equipped.Item))
                {
                    int value = ItemModStats.LocalValue(equipped.Item, catalog.Mods, key);
                    factor *= Math.Max(0m, 100m + value) / 100m;
                }
            foreach (var ring in reflectedRings)
                factor *= Math.Max(0m, 100m + ItemModStats.LocalValue(ring, catalog.Mods, key)) / 100m;
            if (factor != 1)
                sources[key] = (int)Math.Clamp(decimal.Round((factor - 1) * 100, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
        }
        const uint daggerCrit = Stat.GladiatorCriticalStrikeChancePlusPctFinalWhileWieldingDagger;
        if (sources.GetValueOrDefault(daggerCrit) != 0
            && !WeaponProfileFrom(row => WeaponProfileRow(player, row, items.Items(row)),
                inactive.Contains, catalog, activeSet: true, () => false).Dagger)
            sources.Remove(daggerCrit);
        double ringSpeed = 1, ringBurning = 1;
        foreach (var item in itemBonuses)
        {
            string? itemClass = catalog.ByHash(item.TypeHash)?.Class;
            // The quiver's local coefficient scales the wearer's Lightning Damage from their final Intelligence.
            const uint lightningPerIntelligence = Stat.LightningDamagePlusPctPer10Intelligence;
            if (itemClass == "Quiver" && ItemModStats.LocalValue(item, catalog.Mods, lightningPerIntelligence) is int coefficient and not 0)
                sources[lightningPerIntelligence] = ActorScale.Add(lightningPerIntelligence,
                    sources.GetValueOrDefault(lightningPerIntelligence), coefficient);
            if (itemClass == "Helmet")
            {
                if (ItemModStats.LocalValue(item, catalog.Mods, Stat.MinimumLightningDamageToReturnOnBlock) is int blockMin and > 0)
                    sources[Stat.MinimumLightningDamageToReturnOnBlock] = ActorScale.Add(Stat.MinimumLightningDamageToReturnOnBlock,
                        sources.GetValueOrDefault(Stat.MinimumLightningDamageToReturnOnBlock), blockMin);
                if (ItemModStats.LocalValue(item, catalog.Mods, Stat.MaximumLightningDamageToReturnOnBlock) is int blockMax and > 0)
                    sources[Stat.MaximumLightningDamageToReturnOnBlock] = ActorScale.Add(Stat.MaximumLightningDamageToReturnOnBlock,
                        sources.GetValueOrDefault(Stat.MaximumLightningDamageToReturnOnBlock), blockMax);
            }
            if (itemClass != "Ring") continue;
            ringSpeed *= Math.Max(.01, 1 + ItemModStats.LocalValue(item, catalog.Mods, Stat.LocalRingAttackSpeedPlusPctFinal) / 100d);
            ringBurning *= Math.Max(0, 1 + ItemModStats.LocalValue(item, catalog.Mods, Stat.LocalRingBurningDamagePlusPctFinal) / 100d);
            if (item.Mods.Any(mod => catalog.Mods.ByHash(mod.Hash)?.BuffTemplate == OriginalSinAuraTemplate))
                sources[Stat.LocalDisplayNearbyEnemyNoChaosDamageResistance] = 1;
        }
        if (ringSpeed != 1)
            sources[Stat.LocalRingAttackSpeedPlusPctFinal] = (int)Math.Round((ringSpeed - 1) * 100, MidpointRounding.AwayFromZero);
        if (ringBurning != 1)
            sources[RingBurningDamageFactorDelta] = ActorScale.Saturate((long)Math.Round((ringBurning - 1) * 1_000_000));
        if (sources.GetValueOrDefault(Stat.ModifiersToAttributesInsteadApplyToAscendance) != 0)
            ConvertOmniscience(sources, rawAttributes, LeagueFor(player));
        var attributes = AttributeInputs(rawAttributes);
        var finalAttributes = attributes.Apply(c.Strength + (player.God ? 1000 : 0),
            c.Dexterity + (player.God ? 1000 : 0), c.Intelligence + (player.God ? 1000 : 0));
        AttributeOffenceSources.Apply(sources, Stats,
            finalAttributes.Strength, finalAttributes.Dexterity, finalAttributes.Intelligence, LeagueFor(player));
        AttributeDefenceSources.Apply(sources, Stats, finalAttributes.Strength);
        ApplyStrengthThresholdElementalResistance(sources, finalAttributes.Strength);
        ApplyEldritchCombatSourceBonuses(sources, finalAttributes.Strength, finalAttributes.Dexterity, conditionFlags);
        int damageStrDivisor = sources.GetValueOrDefault(Stat.DamagePlus1PctPerXStrengthWhenInMainHand) != 0
            && equipment.FirstOrDefault(e => e.Row == PlayerInventories.Weapon1
                && (active is null || active.Any(item => ReferenceEquals(item, e.Item.Item)))).Item is { } mainWeapon
            ? PlainItemSum(mainWeapon.Item, catalog.Mods).GetValueOrDefault(Stat.DamagePlus1PctPerXStrengthWhenInMainHand)
            : 0;
        if (damageStrDivisor > 0)
            sources[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct,
                sources.GetValueOrDefault(Stat.DamagePlusPct), Math.Max(0, finalAttributes.Strength) / damageStrDivisor);
        if (sources.GetValueOrDefault(Stat.DamagePlus1PctPerXStrength) is int plainStrDivisor and > 0)
            sources[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct,
                sources.GetValueOrDefault(Stat.DamagePlusPct), Math.Max(0, finalAttributes.Strength) / plainStrDivisor);
        LevelItemSources.Apply(sources, Stats, sourcesKey.Level);
        OwnedCountItemStats.Apply(sources, Stats, sourcesKey.Amounts);
        if (sources.GetValueOrDefault(Stat.MovementSpeedPlusPctWhileNotUsingFlask) is int flasklessSpeed and not 0
            && !conditionFlags.GetValueOrDefault(StatConditions.DuringAnyFlaskEffect))
            sources[Stat.BaseMovementVelocityPlusPct] = ActorScale.Add(Stat.BaseMovementVelocityPlusPct,
                sources.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct), flasklessSpeed);
        ApplyRecentSavageHitItemStats(sources, Stats, sourcesKey.Flags);
        ApplyFlaggedItemStats(sources, sourcesKey.Flags);
        if (sources.GetValueOrDefault(Stat.TailwindIfHaveCritRecently) != 0
            && sources.GetValueOrDefault(Stat.HasTailwind) == 0
            && recentEvents.Contains(StatConditions.Crit))
        {
            sources[Stat.HasTailwind] = 1;
            sources[Stat.ActionSpeedMinusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.ActionSpeedMinusPct) - 8);
        }
        if (sources.GetValueOrDefault(Stat.PhysicalDotMultiplierPlusWhileWieldingAxesSwords) is not 0 and var physicalDot)
        {
            var weapons = WeaponProfileFrom(row => WeaponProfileRow(player, row, items.Items(row)),
                inactive.Contains, catalog, activeSet: true, () => false);
            if (weapons.Axe || weapons.Sword)
                sources[Stat.PhysicalDotMultiplierPlus] = ActorScale.Saturate(
                    (long)sources.GetValueOrDefault(Stat.PhysicalDotMultiplierPlus) + physicalDot);
        }
        if (recentAmounts.GetValueOrDefault(StatConditions.DetonatedMine) is long mines and > 0)
        {
            int count = ActorScale.Saturate(mines);
            long recovery = Math.Min(600L, (long)count * sources.GetValueOrDefault(
                Stat.LifeRegenerationRatePerMinutePctPerMineDetonatedRecentlyUpTo20Pct))
                + sources.GetValueOrDefault(Stat.LifeRegenerationPctPerMinuteIfDetonatedMineRecently);
            if (recovery != 0)
                sources[Stat.LifeRegenerationRatePerMinutePct] = ActorScale.Saturate(
                    sources.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) + recovery);
            if (sources.GetValueOrDefault(Stat.TrapCooldownSpeedPlusPctPerRecentMineDetonation) != 0)
                sources[Stat.NumberOfMinesDetonatedRecently] = count;
            if (sources.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctPerMineDetonatedRecentlyUpTo100Pct) is int perMine and > 0)
                sources[Stat.CriticalStrikeChancePlusPct] = ActorScale.Saturate(sources.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct)
                    + Math.Min(100L, (long)count * perMine));
            if (sources.GetValueOrDefault(Stat.CriticalStrikeMultiplierPlusPerMineDetonatedRecentlyUpTo40) is int perMineMultiplier and > 0)
                sources[Stat.BaseCriticalStrikeMultiplierPlus] = ActorScale.Saturate(
                    sources.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus)
                    + Math.Min(40L, (long)count * perMineMultiplier));
        }
        // Read only by characters with the stat, so a trap trigger does not discard everyone else's cached sum.
        if (sources.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePctPerTrapTriggeredRecentlyUpTo20Pct) is int perTrap and not 0
            && recentAmounts.GetValueOrDefault(StatConditions.TriggeredTrap) is long traps and > 0)
        {
            int count = ActorScale.Saturate(traps);
            long recovery = Math.Min(600L, (long)count * perTrap);
            if (recovery != 0)
                sources[Stat.LifeRegenerationRatePerMinutePct] = ActorScale.Saturate(
                    sources.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) + recovery);
        }
        // Spell Suppression Mastery: per spell hit suppressed in the last four seconds. The pools floor the chance at 0.
        if (sources.GetValueOrDefault(Stat.SpellSuppressionChancePctPerHitSuppressedRecently) is var suppressChancePerHit
            && sources.GetValueOrDefault(Stat.SpellDamagePctSuppressedPerHitSuppressedRecently) is var suppressEffectPerHit
            && (suppressChancePerHit != 0 || suppressEffectPerHit != 0)
            && recentAmounts.GetValueOrDefault(StatConditions.SuppressedSpell) is long suppressedHits and > 0)
        {
            if (suppressChancePerHit != 0)
                sources[Stat.BaseSpellSuppressionChancePct] = ActorScale.Saturate(
                    sources.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct) + suppressedHits * suppressChancePerHit);
            if (suppressEffectPerHit != 0)
                sources[Stat.BaseSpellDamagePctSuppressed] = ActorScale.Saturate(
                    sources.GetValueOrDefault(Stat.BaseSpellDamagePctSuppressed) + suppressedHits * suppressEffectPerHit);
        }
        // These affect the defence pools as well as the panel. Use the same active equipment
        // and recent-event snapshot as the rest of this cached sum.
        if (sources.GetValueOrDefault(Stat.ChanceToBlockAttackDamageIfStunnedAnEnemyRecentlyPlusPct) is int block and not 0
            && recentEvents.Contains(StatConditions.StunnedEnemy))
            sources[Stat.AdditionalBlockPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.AdditionalBlockPct) + block);
        if (sources.GetValueOrDefault(Stat.DamageOverTimeMultiplierPlusIfEnemyKilledRecently) is int dot and not 0
            && recentEvents.Contains(StatConditions.KilledEnemy))
            sources[Stat.DotMultiplierPlus] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.DotMultiplierPlus) + dot);
        if (sources.GetValueOrDefault(Stat.SpellSuppressionChancePctPerEquippedDagger) is int perDagger and not 0)
            foreach (var (row, equipped) in equipment)
                if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1 && !inactive.Contains(equipped.Id)
                    && catalog.ByHash(equipped.Item.TypeHash)?.Class is "Dagger" or "Rune Dagger")
                    sources[Stat.BaseSpellSuppressionChancePct] = ActorScale.Saturate(
                        (long)sources.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct) + perDagger);
        ApplyRecentItemBonuses(sources, recentAmounts);
        if (sources.GetValueOrDefault(Stat.PhysicalDamageReductionRatingDuringSoulGainPrevention) is int preventionArmour and not 0
            && conditionFlags.GetValueOrDefault(DuringSoulGainPrevention))
            sources[Stat.BasePhysicalDamageReductionRating] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + preventionArmour);
        bool hasSourcePhasingStat = phaseInputs.GetValueOrDefault(Stat.GainPhasingWhileYouHaveLowLife) > 0
            || phaseInputs.GetValueOrDefault(Stat.GainPhasingIfEnemyKilledRecently) > 0
            || phaseInputs.GetValueOrDefault(Stat.PhasingIfBlockedRecently) > 0
            || phaseInputs.GetValueOrDefault(Stat.GainPhasingWhileYouHaveOnslaught) > 0
            || phaseInputs.GetValueOrDefault(Stat.GainPhasingWhileAtMaximumFrenzyCharges) > 0
            || phaseInputs.GetValueOrDefault(Stat.GainPhasingWhileAffectedByHaste) > 0
            || phaseInputs.GetValueOrDefault(Stat.GainPhasingIfSuppressedSpellRecently) > 0
            || phaseInputs.GetValueOrDefault(Stat.GainPhasingFor4SecondsOnBeginEsRecharge) > 0;
        bool hasConditionalOnslaught = false;
        for (int i = 0; i < SourceOnslaughtPredicates.Length; i++)
            if (phaseInputs.GetValueOrDefault(SourceOnslaughtPredicates[i].Stat) != 0) { hasConditionalOnslaught = true; break; }
        int fullLifeThresh = phaseInputs.GetValueOrDefault(Stat.FullLifeThresholdPctOverride) is int fv and > 0 and < 100 ? fv : 100;
        int GetChargeSource(uint key) => sources.GetValueOrDefault(key);
        Func<uint, int> chargeSourceGet = GetChargeSource;
        ChargeConditionProfile CaptureChargeProfile(ChargeType type) => new(
            ChargeMaxima.LimitsOf(type, chargeSourceGet),
            sources.GetValueOrDefault(Charges.ConversionFlag(type)) != 0,
            ChargeScaling.CountsAsMaximum(type, chargeSourceGet));
        if (sourcesKey.Flags is ReadFlags finalReadFlags)
            RecordFlagRecentEventReads(player.RecentEvents, finalReadFlags);
        player.StatSourcesCache = new(sourcesKey with { Before = inactive }, new(sources), attributes, inactive, wornItems,
            extraModsRev, grantedPassivesRev, reqAttrRev)
        {
            PassiveHooksRevision = passiveHooksRev,
            ThresholdBonuses = thresholdBonuses,
            HasConditionalPassives = hasConditionalPassives,
            NgamahuJewels = ngamahuFire || ngamahuStrength != 0 ? socketedJewels : null,
            StandingAttributes = standingAttrs,
            RecentDependencies = missReads.CaptureDirect(recentEvents),
            RecentHistoryRevision = recentHistoryRev,
            RecentConditionTime = conditionNow,
            CatalogRevision = catalog.Revision,
            EquipmentCount = equipment.Count,
            SocketedJewels = socketedJewels.Count == 0 ? null : socketedJewels,
            SuppressOrdinaryJewels = suppressOrdinaryJewels,
            AuraMask = StatConditions.AuraMaskOf(auraEffects),
            HasAvatarOfFireStat = phaseInputs.GetValueOrDefault(AvatarRotationStat) > 0 || phaseInputs.GetValueOrDefault(AvatarKeystone) > 0,
            HasHerEmbraceStat = phaseInputs.GetValueOrDefault(HerEmbraceGain) > 0,
            HasElusiveStat = phaseInputs.GetValueOrDefault(ElusiveOnCritical) > 0
                || phaseInputs.GetValueOrDefault(ElusiveOnKill) > 0
                || phaseInputs.GetValueOrDefault(ElusiveOnLowLife) > 0,
            HasSourcePhasingStat = hasSourcePhasingStat,
            HasBaseOnslaught = phaseInputs.GetValueOrDefault(Stat.BaseShouldHaveOnslaughtFromStat) != 0,
            HasConditionalOnslaught = hasConditionalOnslaught,
            HasSelfVulnerabilityStat = phaseInputs.GetValueOrDefault(SelfVulnerabilityLevel) > 0,
            HasSpecialLifeCondition = phaseInputs.GetValueOrDefault(Stat.YouCountAsLowLifeWhileNotOnFullLife) != 0
                || phaseInputs.GetValueOrDefault(Stat.YouCountAsLowLifeWhileAffectedByVulnerability) != 0
                || phaseInputs.GetValueOrDefault(Stat.YouCountAsFullLifeWhileAffectedByVulnerability) != 0,
            LowLifeThresholdOverride = phaseInputs.GetValueOrDefault(Stat.LowLifeThresholdPctOverride),
            LowLifeThresholdPctVal = phaseInputs.GetValueOrDefault(Stat.LowLifeThresholdPct),
            FullLifeThresholdPct = fullLifeThresh,
            HasMageblood = MagebloodBounds(player, phaseInputs) != (0, 0),
            HasUtilityFlasksDisabled = UtilityFlasksDisabled(player, phaseInputs),
            EnduranceCharges = CaptureChargeProfile(ChargeType.Endurance),
            FrenzyCharges = CaptureChargeProfile(ChargeType.Frenzy),
            PowerCharges = CaptureChargeProfile(ChargeType.Power),
        };
        PublishQualifiedItemLifeReservationPercent(player, qualifiedItemReservationPercent);
        player.Connection.Performance.LookupMiss(probe, missed);
        return (sources, attributes, WithLockedRing(inactive), wornItems);
    }

    /// <summary>Moves a conditional passive stat onto its plain name when its condition holds, exactly as an item mod
    /// does (issue #504, #1102): <c>attack_skills_damage_+%_while_dual_wielding</c> counts as
    /// <c>attack_skills_damage_+%</c> only while dual wielding, and not at all otherwise. A condition this build cannot
    /// answer, a stat with a consumer of its own (<c>DedicatedConsumers</c>) and an id whose plain name this build does
    /// not know all keep their previous behaviour, so nothing that counted before stops counting.</summary>
    internal static Dictionary<uint, int> FoldPassiveConditions(IReadOnlyDictionary<uint, int> passives,
        StatConditions.Subject subject) => FoldPassiveConditions(passives, subject, out _);

    internal static Dictionary<uint, int> FoldPassiveConditions(IReadOnlyDictionary<uint, int> passives,
        StatConditions.Subject subject, out bool hasConditionalPassives)
    {
        hasConditionalPassives = false;
        var folded = new Dictionary<uint, int>(passives.Count);
        void Add(uint key, int value) => folded[key] = ActorScale.Add(key, folded.GetValueOrDefault(key), value);
        foreach (var (key, raw) in passives)
        {
            if (Stats.Name(key) is not { } name) { Add(key, raw); continue; }
            var state = StatConditions.Of(key, name, subject);
            if (state is StatConditions.State.Holds or StatConditions.State.Fails
                || StatConditions.IsActiveNonVaalSkillMinionCoefficient(name)
                || OwnedCountItemStats.IsCoefficient(key)
                || IsFlaggedItemStat(key)
                || key is Stat.MovementSpeedPlusPctWhileNotUsingFlask or Stat.OnslaughtEffectPlusPct)
                hasConditionalPassives = true;
            if (!StatConditions.Counts(state)) continue;
            int value = StatConditions.Counted(name, raw, state, subject, Stats.Has, out var targets);
            if (targets is null) Add(key, value);
            else foreach (string target in targets)
                    if (Stats.Key(target) is uint targetKey) Add(targetKey, value);
        }
        return folded;
    }

    // These limits apply once to the combined coefficient, before adding other sources of the plain stat.
    internal static bool CappedManaCoefficient(string name) => name is "spell_damage_+%_per_200_mana_spent_recently"
        or "arcane_surge_effect_+%_per_200_mana_spent_recently_up_to_50%";

    const string OpenedChest = "opened_chest";

    internal static void RecordOpenedChest(Player player, bool strongbox = false)
    {
        double now = AreaTime(player);
        player.RecentEvents.RecordAmount(OpenedChest, now);
        if (!strongbox || player.PlayerLife == 0) return;
        int ms = Math.Max(PlayerStatValues(player).GetValueOrDefault(Stat.GainOnslaughtAfterOpeningAStrongboxMs),
            MapModsOf(player)?.Get(Stat.MapPlayersGainOnslaughtAfterOpeningAStrongboxMs) ?? 0);
        if (ms > 0 && KillOnslaughtOf(player).Gain(now, ms / 1000d) && Marked(player, PlayerStatStep.Onslaught))
            PresentStats(player);
    }

    static void ApplyRecentItemBonuses(Dictionary<uint, int> sources, IReadOnlyDictionary<string, long> amounts)
    {
        int Get(uint key) => sources.GetValueOrDefault(key);
        void Add(uint target, int coefficient, long groups)
        {
            if (groups != 0)
                sources[target] = ActorScale.Saturate(Get(target) + coefficient * (long)ActorScale.Saturate(groups));
        }
        if (Get(Stat.BlockChancePlusPctPer100LifeSpentRecently) is int block and not 0)
            Add(Stat.BlockChancePlusPct, block, amounts.GetValueOrDefault(StatConditions.SpentLife) / 100);
        if (Get(Stat.MovementSpeedPlusPctPerChestOpenedRecently) is int speed and not 0)
            Add(Stat.BaseMovementVelocityPlusPct, speed, amounts.GetValueOrDefault(OpenedChest));
        if (Get(Stat.ItemFoundQuantityPlusPctPerChestOpenedRecently) is int quantity and not 0)
            Add(Stat.BaseItemFoundQuantityPlusPct, quantity, amounts.GetValueOrDefault(OpenedChest));

        // Only unconditional player modifiers count here, before kill, monster and map loot bonuses.
        if (Get(Stat.MaximumLifePer2PctIncreasedItemFoundRarity) is int life and not 0)
            Add(Stat.BaseMaximumLife, life, Math.Max(0L, (long)Get(Stat.BaseItemFoundRarityPlusPct) + Get(Stat.ItemFoundRarityPlusPct)) / 2);
        if (Get(Stat.DamagePlusPctPer1PctIncreasedItemFoundQuantity) is int damage and not 0)
            Add(Stat.DamagePlusPct, damage, (long)Get(Stat.BaseItemFoundQuantityPlusPct) + Get(Stat.ItemFoundQuantityPlusPct));
    }

    internal static void ApplyCappedManaStats(Dictionary<uint, int> sources, IReadOnlyDictionary<string, long> amounts)
    {
        Apply(Stat.SpellDamagePlusPctPer200ManaSpentRecently, Stat.SpellDamagePlusPct, 2000);
        Apply(Stat.ArcaneSurgeEffectPlusPctPer200ManaSpentRecentlyUpTo50Pct, Stat.ArcaneSurgeEffectPlusPct, 50);

        void Apply(uint key, uint target, int cap)
        {
            if (!sources.Remove(key, out int coefficient) || coefficient == 0) return;
            long groups = amounts.GetValueOrDefault(StatConditions.SpentMana) / 200;
            if (groups <= 0) return;
            long value = Math.Min(cap, Math.Min(groups, (long)int.MaxValue + 1) * coefficient);
            sources[target] = ActorScale.Saturate(sources.GetValueOrDefault(target) + value);
        }
    }

    static int ActiveNonVaalSkillMinionCountLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return 0;
        var skills = SkillsFor(player);
        int count = 0;
        foreach (var minion in player.Minions.All)
        {
            if (minion.Monster.Dead || minion.Monster.Life == 0 || now >= minion.Until
                || !player.Area.Monsters.TryGetValue(minion.Id, out var held) || !ReferenceEquals(held, minion.Monster)) continue;
            int effect = skills.EffectRow(minion.Skill);
            // Missing provenance and a Vaal creator cannot establish this item's non-Vaal predicate.
            if (effect >= 0 && !skills.IsVaal(effect)) count++;
        }
        return count;
    }

    static void PublishQualifiedItemLifeReservationPercent(Player player, int percent)
    {
        player.QualifiedItemLifeReservationPercent = percent;
    }

    // "Items and Gems have X% increased/reduced Attribute Requirements", rounded down (PoB CalcPerform m_floor).
    // shortcut: only passives (and /set_stat) count, not an item's own global mod, which would decide its own activation.
    public const uint AttributeRequirementsStat = Stat.GlobalItemAttributeRequirementsPlusPct;
    public static int ScaledRequirement(int requirement, int increasedPct) =>
        requirement <= 0 ? requirement : (int)Math.Max(0, (long)requirement * (100 + increasedPct) / 100);

    public static int AttributeRequirementsPct(Player player)
    {
        if (!(AttributeRequirementsStat is var key)) return 0;
        var tree = PassivesFor(player);
        long passiveHooksRev = PassiveTree.StatsHookRevision + PassiveTree.MasteryStatsHookRevision;
        if (AttributeRequirementSources.TryGetValue(player, out var last)
            && ReferenceEquals(tree, last.Tree)
            && last.PassiveHooksRevision == passiveHooksRev
            && player.Character.Passives.SequenceEqual(last.Ordinary) && player.Character.MainAscendancy.Allocated.SequenceEqual(last.Ascendancy)
            && player.Character.MasteryEffects.Count == last.Masteries.Count
            && player.Character.MasteryEffects.All(kv => last.Masteries.TryGetValue(kv.Key, out ushort value) && value == kv.Value))
            return last.Value;
        ushort[] ordinary = [.. player.Character.Passives], ascendancy = [.. player.Character.MainAscendancy.Allocated];
        var masteries = new Dictionary<ushort, ushort>(player.Character.MasteryEffects);
        int value = tree.Stats([.. ordinary, .. ascendancy], masteries).GetValueOrDefault(key);
        AttributeRequirementSources.AddOrUpdate(player, new(tree, passiveHooksRev, ordinary, ascendancy, masteries, value));
        return value;
    }

    sealed record AttributeRequirementSource(PassiveTree Tree, long PassiveHooksRevision, ushort[] Ordinary, ushort[] Ascendancy,
        Dictionary<ushort, ushort> Masteries, int Value);
    static readonly Store<Player, AttributeRequirementSource> AttributeRequirementSources = new();

    /// <summary>The inputs of CharacterStatSources' passive and equipment sum, compared by value (items by reference).</summary>
    /// PoisonStacks stays in the shape so existing callers keep compiling, but it is not compared: no part of
    /// the sum reads it (the poison regeneration is applied after the cache), so a poison gained or lost alone
    /// must not discard the cached sum. The pools layer tracks the count separately
    /// (ConditionalItemPoolState.AppliedPoisonStacks): the pools are built from the post-cache layers that do
    /// read it, so a poison change still rebuilds the pools even though the sum itself is reused.
    static readonly HashSet<uint> NgamahuNonFireDamageStats = [.. RadiusJewelCatalogue.DamageIncreasesMovedToFire];

    /// <summary>Chieftain Ngamahu, Flame's Advance: non-fire additive damage modifiers (the radius jewels' own "apply to
    /// Fire Damage instead" set, elemental included) on a passive in a non-unique jewel's
    /// Large radius apply to Fire Damage instead, and the passive grants additional Strength; <paramref name="stats"/> is
    /// returned unchanged when neither applies.</summary>
    static IReadOnlyList<(uint Key, int Value)> NgamahuTransformed(
        IReadOnlyList<(uint Key, int Value)> stats, int addStrength, bool transformDamage)
    {
        bool needsTransform = false;
        if (transformDamage)
            for (int i = 0; i < stats.Count; i++)
                if (NgamahuNonFireDamageStats.Contains(stats[i].Key)) { needsTransform = true; break; }
        if (!needsTransform && addStrength == 0) return stats;

        var result = new List<(uint Key, int Value)>(stats.Count + (addStrength != 0 ? 1 : 0));
        for (int i = 0; i < stats.Count; i++)
        {
            var entry = stats[i];
            uint key = transformDamage && NgamahuNonFireDamageStats.Contains(entry.Key) ? Stat.FireDamagePlusPct : entry.Key;
            result.Add((key, entry.Value));
        }
        if (addStrength != 0) result.Add((Stat.BaseStrength, addStrength));
        return result;
    }

    static (uint Left, uint Right) EquipmentSlotIds(IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
        out (uint Main, uint Off) hands)
    {
        (uint left, uint right) = (0, 0);
        hands = default;
        for (int i = 0; i < equipment.Count; i++)
        {
            var (row, item) = equipment[i];
            // First per slot: the physical ring comes before any mod-added ring layer.
            if (row == PlayerInventories.Ring1 && left == 0) left = item.Id;
            else if (row == PlayerInventories.Ring2 && right == 0) right = item.Id;
            else if (row == PlayerInventories.Weapon1 && hands.Main == 0) hands.Main = item.Id;
            else if (row == PlayerInventories.Offhand1 && hands.Off == 0) hands.Off = item.Id;
        }
        return (left, right);
    }

    public sealed record StatSourcesKey(ushort[] Nodes, IReadOnlyDictionary<ushort, ushort> Masteries,
        GameServer.Core.Protocol.Instance.InventoryItem[] Worn, int ClassRow, bool God, int Level,
        IReadOnlySet<uint>? Before, ushort[] ClusterPassives, int TattooRevision, uint[] RunItems,
        IReadOnlySet<string> Auras, IReadOnlySet<string> Recent, double? RecentExpiry,
        ReadPools MaximumPools,
        IReadOnlyDictionary<string, bool>? Flags = null, ReadAmounts? Amounts = null,
        int PoisonStacks = 0, ItemCatalog? Catalog = null, int QualifiedItemLifeReservationPercent = 0,
        (uint Left, uint Right) RingIds = default,
        int WorldRevision = 0, long FxOverlayRevision = 0, long StatConditionsRevision = 0,
        long SourceInputRevision = 0)
    {
        internal int QuantityRevision { get; init; }
        internal long ChargeEffectsRevision { get; init; }
        internal bool WeaponsDisabled { get; init; }
        internal (uint Main, uint Off) HandIds { get; init; }
        internal AscendancyIdentity? Selection { get; init; }
        public bool Matches(StatSourcesKey o) =>
            WeaponsDisabled == o.WeaponsDisabled && QuantityRevision == o.QuantityRevision && ChargeEffectsRevision == o.ChargeEffectsRevision &&
            Selection == o.Selection && ClassRow == o.ClassRow && God == o.God && Level == o.Level && TattooRevision == o.TattooRevision
            && WorldRevision == o.WorldRevision && FxOverlayRevision == o.FxOverlayRevision
            && StatConditionsRevision == o.StatConditionsRevision && SourceInputRevision == o.SourceInputRevision
            && ReferenceEquals(Catalog, o.Catalog)
            && ReferenceEquals(Masteries, o.Masteries)
            && Nodes.AsSpan().SequenceEqual(o.Nodes) && ClusterPassives.AsSpan().SequenceEqual(o.ClusterPassives)
            && WornMatches(Worn, o.Worn, Catalog)
            // Moving a ring or weapon between slots preserves its id and X but changes its conditional stats.
            && RingIds == o.RingIds && HandIds == o.HandIds
            && SetsEqual(Before, o.Before)
            && RunItems.AsSpan().SequenceEqual(o.RunItems)
            // A refreshed deadline does not change the resolver's boolean "recently" inputs. Snapshot(now) above
            // drops an expired event, which invalidates this cache at the actual boundary.
            && Auras.SetEquals(o.Auras) && Recent.SetEquals(o.Recent)
            && MaximumPools.ReadSame(o.MaximumPools)
            // The poison count is not compared: nothing in the sources sum reads it, and the poison
            // regeneration is applied after the cache, so a poison gained or lost alone keeps the hit.
            && FlagsMatch(Flags, o.Flags)
            && (Amounts?.Count ?? 0) == (o.Amounts?.Count ?? 0)
            && (Amounts is null || o.Amounts is not null && Amounts.ReadSame(o.Amounts));

        /// <summary>The first input in which <paramref name="o"/> differs, in Matches' order, for the lag probe's
        /// [latency-lookup] line: why a lookup built its result again.</summary>
        public string Difference(StatSourcesKey o) =>
            ClassRow != o.ClassRow || God != o.God || Level != o.Level ? "class or level"
            : Selection != o.Selection ? "ascendancy"
            : TattooRevision != o.TattooRevision ? "tattoos"
            : WorldRevision != o.WorldRevision ? "world data"
            : SourceInputRevision != o.SourceInputRevision ? "source providers"
            : QuantityRevision != o.QuantityRevision ? "fx quantities"
            : ChargeEffectsRevision != o.ChargeEffectsRevision ? "charge effects"
            : FxOverlayRevision != o.FxOverlayRevision ? "fx overlays"
            : StatConditionsRevision != o.StatConditionsRevision ? "stat conditions"
            : !ReferenceEquals(Catalog, o.Catalog) ? "item catalogue"
            : !ReferenceEquals(Masteries, o.Masteries) ? "masteries"
            : !Nodes.AsSpan().SequenceEqual(o.Nodes) ? "passives"
            : !ClusterPassives.AsSpan().SequenceEqual(o.ClusterPassives) ? "cluster passives"
            : Worn.Length != o.Worn.Length || !Worn.Zip(o.Worn).All(p => p.First.Id == p.Second.Id && p.First.X == p.Second.X
                && (ReferenceEquals(p.First.Item, p.Second.Item) || Catalog is not null && SameSkillItem(p.First.Item, p.Second.Item, Catalog)))
                || RingIds != o.RingIds || HandIds != o.HandIds ? "worn items"
            : !(Before ?? new HashSet<uint>()).SetEquals(o.Before ?? new HashSet<uint>()) ? "inactive items"
            : !RunItems.AsSpan().SequenceEqual(o.RunItems) ? "exempt items"
            : !Auras.SetEquals(o.Auras) ? "auras"
            : !Recent.SetEquals(o.Recent) ? "recent event " + (o.Recent.Except(Recent).FirstOrDefault() is { } began ? "+" + began : "-" + Recent.Except(o.Recent).FirstOrDefault())
            : !MaximumPools.ReadSame(o.MaximumPools) ? "pools"
            : FlagDifference(Flags, o.Flags) is { } flagDiff ? flagDiff
            : Amounts is not null && o.Amounts is not null && !Amounts.ReadSame(o.Amounts) ? "recent amounts"
            : "other";
    }

        /// <summary>Whether the two flag maps agree on every flag the cached build read. A map that is not a
        /// <see cref="ReadFlags"/> (a caller-built key, a test) falls back to the old full comparison, so the
        /// answer never changes for callers that do not record reads. Only the cached-to-fresh direction is
        /// used in production (the lookup at the top of EquipmentStatSources), and only that direction can
        /// use the read set: the fresh key carries a plain map whose read set is empty.</summary>
        static bool FlagsMatch(IReadOnlyDictionary<string, bool>? mine, IReadOnlyDictionary<string, bool>? other) =>
            mine is null ? (other?.Count ?? 0) == 0
            : other is null ? false
            : (mine as ReadFlags) is { } read ? read.ReadSame(other)
            : mine.Count == other.Count
                && mine.All(p => other.TryGetValue(p.Key, out bool active) && p.Value == active);

        /// <summary>The first flag the cached build read whose value differs, as a probe reason, or null when
        /// the maps agree on every read flag (or when either side is not a <see cref="ReadFlags"/> and the
        /// full comparison finds no difference).</summary>
        static string? FlagDifference(IReadOnlyDictionary<string, bool>? mine, IReadOnlyDictionary<string, bool>? other) =>
            mine is null || other is null ? null
            : (mine as ReadFlags) is { } read ? read.ReadDifference(other) is { } flag ? "flag " + flag : null
            : other.FirstOrDefault(p => !mine.TryGetValue(p.Key, out bool was) || was != p.Value) is { Key: { } key } ? "flag " + key : null;

    /// <summary>The maximum life, mana and energy shield one stat-sources build saw, remembering which of them it read
    /// (#1959): one small object per lookup, where a <see cref="ReadAmounts"/> would allocate two dictionaries.</summary>
    public sealed class ReadPools(int life, int mana, int energyShield)
    {
        readonly int life = life, mana = mana, energyShield = energyShield;
        int read; // bits: 1 life, 2 mana, 4 energy shield
        public int this[string name]
        {
            get
            {
                int bit = name switch { "life" => 1, "mana" => 2, "energy_shield" => 4, _ => throw new ArgumentOutOfRangeException(nameof(name)) };
                Interlocked.Or(ref read, bit);
                return bit == 1 ? life : bit == 2 ? mana : energyShield;
            }
        }
        /// <summary>Whether every pool this build read has the same value in <paramref name="other"/>.</summary>
        public bool ReadSame(ReadPools other) => ReadSameValues(other.life, other.mana, other.energyShield);

        internal bool ReadSameValues(int otherLife, int otherMana, int otherEnergyShield)
        {
            int r = Volatile.Read(ref read);
            return ((r & 1) == 0 || life == otherLife) && ((r & 2) == 0 || mana == otherMana)
                && ((r & 4) == 0 || energyShield == otherEnergyShield);
        }
    }

    /// <summary>The named amounts of one stat-sources build (kills and mana spent recently, living minions and totems),
    /// remembering which of them the build read. Its result depends on those alone, so a kill or a paid cost does not
    /// discard the cached sum of a character none of whose stats count them (live 2026-11-17: every kill and every cast
    /// rebuilt it, three to four times the stat builds' CPU in a fight).</summary>
    public sealed class ReadAmounts(Dictionary<string, long> values) : IReadOnlyDictionary<string, long>
    {
        readonly Dictionary<string, long> values = values;
        // A resolver kept by a later consumer may read on another thread. Allocated lazily so probe keys stay free.
        System.Collections.Concurrent.ConcurrentDictionary<string, bool>? read;
        System.Collections.Concurrent.ConcurrentDictionary<string, bool> Reads =>
            Volatile.Read(ref read) ?? Interlocked.CompareExchange(ref read, new(), null) ?? Volatile.Read(ref read)!;
        internal bool HasReads => Volatile.Read(ref read) is { IsEmpty: false };
        public bool TryGetValue(string key, out long value) { Reads[key] = true; return values.TryGetValue(key, out value); }
        public bool WasRead(string key) => Volatile.Read(ref read)?.ContainsKey(key) == true;
        internal long RawValue(string key) => values.GetValueOrDefault(key);
        public long this[string key] { get { Reads[key] = true; return values[key]; } }
        // Every amount is always present (zero when nothing happened), so asking whether one is reads no value.
        public bool ContainsKey(string key) => values.ContainsKey(key);
        public int Count => values.Count;
        public IEnumerable<string> Keys => values.Keys;
        public IEnumerable<long> Values => All().Select(p => p.Value);
        public IEnumerator<KeyValuePair<string, long>> GetEnumerator() => All().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        Dictionary<string, long> All() { var r = Reads; foreach (string key in values.Keys) r[key] = true; return values; }
        /// <summary>Whether every amount this build read has the same value in <paramref name="other"/>.</summary>
        public bool ReadSame(ReadAmounts other)
        {
            var r = Volatile.Read(ref read);
            if (r is null || r.IsEmpty) return true;
            // Enumerated in place: ConcurrentDictionary.Keys takes every lock and copies (4% of a lookup).
            foreach (var (key, _) in r)
                if (values.TryGetValue(key, out long mine) != other.values.TryGetValue(key, out long theirs) || mine != theirs)
                    return false;
            return true;
        }
        internal bool TryReadSameWith(Func<string, (bool Supported, long Value)> evaluator)
        {
            var r = Volatile.Read(ref read);
            if (r is null || r.IsEmpty) return true;
            foreach (var (key, _) in r)
            {
                var (supported, theirs) = evaluator(key);
                if (!supported || values.GetValueOrDefault(key) != theirs) return false;
            }
            return true;
        }
    }

    /// <summary>The named condition flags of one stat-sources build (on low life, poisoned, moving, ...),
    /// remembering which of them the build read. Its result depends on those alone, so a flag that flips
    /// without any conditional stat reading it does not discard the cached sum. Mirrors
    /// <see cref="ReadAmounts"/>: the key compares only what the build read. One deliberate difference:
    /// <see cref="ContainsKey"/> also records a read, because unlike amounts a flag can be absent --
    /// <c>CelestialBossInPresence</c> is only present while a worn item carries the mod, and a resolver
    /// gates on its presence (StatConditions.PlainOf) -- so presence itself is an input to the result.
    /// Nine flags are always read on purpose (see the build site): <c>source_phasing</c>,
    /// <c>_while_in_her_embrace</c>, <c>_while_you_have_avatar_of_fire</c>,
    /// <c>_while_affected_by_elusive</c>, <c>source_onslaught</c>,
    /// <c>_while_no_life_is_reserved</c> and <c>_while_no_mana_reserved</c> are consumed from the
    /// cached key by other decisions, and <c>_if_left_ring_is_magic_item</c> and
    /// <c>_if_right_ring_is_magic_item</c> are read because the ring-slot conditions are answered
    /// through the equipment list, never through this map; their flips must still miss the cache.</summary>
    public sealed class ReadFlags(IReadOnlyDictionary<string, bool> values, System.Collections.Concurrent.ConcurrentDictionary<string, bool>? sharedRead = null) : IReadOnlyDictionary<string, bool>
    {
        readonly IReadOnlyDictionary<string, bool> values = values;
        // A resolver kept by a later consumer may read on another thread. Shared with re-wraps: the charge
        // loop replaces the flag map, and the new map must keep the reads recorded before the replacement.
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> read = sharedRead ?? new();
        public bool TryGetValue(string key, out bool value) { read[key] = true; return values.TryGetValue(key, out value); }
        public bool WasRead(string key) => read.ContainsKey(key);
        /// <summary>Read <paramref name="key"/> without recording it: for comparisons that check
        /// whether a requalification changed anything, not for values the build consumes. A
        /// comparison that recorded would mark every flag it touches as read, even ones no stat uses.</summary>
        public bool TryGetValueUnrecorded(string key, out bool value) => values.TryGetValue(key, out value);
        /// <summary>Mark <paramref name="key"/> read without reading its value: for flags other decisions
        /// consume from the cached key, whose flips must still miss the cache.</summary>
        public void MarkRead(string key) => read[key] = true;
        // A comparison reads the other map without recording into it.
        static bool Peek(IReadOnlyDictionary<string, bool> other, string key, out bool value) =>
            other is ReadFlags recorded ? recorded.TryGetValueUnrecorded(key, out value) : other.TryGetValue(key, out value);
        /// <summary>The values as a new map, recording no read: for a requalification that copies the map
        /// to change some flags, where the copy is not a use of any value.</summary>
        public Dictionary<string, bool> CopyUnrecorded() => new(values);
        /// <summary>A new wrapper over <paramref name="values"/> sharing this read set, for when the build
        /// replaces the flag map (the charge requalification loop).</summary>
        public ReadFlags Rewrap(IReadOnlyDictionary<string, bool> values) => new(values, read);
        public bool this[string key] { get { read[key] = true; return values[key]; } }
        // Presence is an input (see the class summary), so asking whether a flag is present reads it.
        public bool ContainsKey(string key) { read[key] = true; return values.ContainsKey(key); }
        public int Count => values.Count;
        public IEnumerable<string> Keys => values.Keys;
        public IEnumerable<bool> Values => All().Select(p => p.Value);
        public IEnumerator<KeyValuePair<string, bool>> GetEnumerator() => All().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        Dictionary<string, bool> All() { foreach (string key in values.Keys) read[key] = true; return values.ToDictionary(p => p.Key, p => p.Value); }
        /// <summary>Whether every flag this build read has the same value in <paramref name="other"/>.</summary>
        public bool ReadSame(IReadOnlyDictionary<string, bool> other)
        {
            // Enumerated in place: ConcurrentDictionary.Keys takes every lock and copies (4% of a lookup).
            foreach (var (key, _) in read)
                if (values.TryGetValue(key, out bool mine) != Peek(other, key, out bool theirs) || mine != theirs)
                    return false;
            return true;
        }
        /// <summary>The first flag this build read whose value differs in <paramref name="other"/>, if any.</summary>
        public string? ReadDifference(IReadOnlyDictionary<string, bool> other)
        {
            foreach (var (key, _) in read)
                if (values.TryGetValue(key, out bool mine) != Peek(other, key, out bool theirs) || mine != theirs)
                    return key;
            return null;
        }
        /// <summary>Validates every recorded read flag against <paramref name="evaluator"/> without building a full flag map.
        /// Return value of <paramref name="evaluator"/>: 1=true, 0=false, -1=absent, -2=cannot evaluate fast (fall back).</summary>
        internal bool TryValidateReads(Func<string, bool, int> evaluator)
        {
            foreach (var (key, _) in read)
            {
                bool present = values.TryGetValue(key, out bool mine);
                int live = evaluator(key, mine);
                if (live == -2) return false;
                if (live == -1) { if (present) return false; }
                else if (!present || mine != (live != 0)) return false;
            }
            return true;
        }
    }

    public sealed record StatSourcesResult(StatSourcesKey Key, Dictionary<uint, int> Sources, AttributeModifiers Attributes,
        HashSet<uint> Inactive, List<ItemModStats.Worn> Worn, long ItemExtraModsRevision = 0, long GrantedPassivesRevision = 0,
        long RequirementAttributeRevision = 0)
    {
        internal long PassiveHooksRevision { get; init; }
        internal IReadOnlyDictionary<uint, int>? ThresholdBonuses { get; init; }
        public bool HasConditionalPassives { get; init; }
        // A cluster jewel with no implicit mods is absent from Worn but still gives Ngamahu its radius.
        internal IReadOnlyList<InventoryItem>? NgamahuJewels { get; init; }
        internal IReadOnlyDictionary<uint, long>? StandingAttributes { get; init; }
        internal RecentEvents.Dependencies? RecentDependencies { get; init; }
        internal long RecentHistoryRevision { get; init; }
        internal double RecentConditionTime { get; init; }
        internal long CatalogRevision { get; init; }
        internal int EquipmentCount { get; init; }
        internal IReadOnlyList<InventoryItem>? SocketedJewels { get; init; }
        internal bool SuppressOrdinaryJewels { get; init; }
        internal uint AuraMask { get; init; }
        internal bool HasAvatarOfFireStat { get; init; }
        internal bool HasHerEmbraceStat { get; init; }
        internal bool HasElusiveStat { get; init; }
        // What the last full key match qualified the Elusive state as. Null until one has run for this result.
        internal ElusiveQualification? Elusive { get; set; }
        internal bool HasSourcePhasingStat { get; init; }
        internal bool HasBaseOnslaught { get; init; }
        internal bool HasConditionalOnslaught { get; init; }
        internal bool HasSelfVulnerabilityStat { get; init; }
        internal bool HasSpecialLifeCondition { get; init; }
        internal int LowLifeThresholdOverride { get; init; }
        internal int LowLifeThresholdPctVal { get; init; }
        internal int FullLifeThresholdPct { get; init; } = 100;
        internal bool HasMageblood { get; init; }
        internal bool HasUtilityFlasksDisabled { get; init; }
        internal ChargeConditionProfile EnduranceCharges { get; init; }
        internal ChargeConditionProfile FrenzyCharges { get; init; }
        internal ChargeConditionProfile PowerCharges { get; init; }
    }

    internal readonly record struct ChargeConditionProfile(Charges.Limits Limits, bool Converted, bool CountsAsMax);

    static bool WornMatches(InventoryItem[] a, InventoryItem[] b, ItemCatalog? catalog)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i].Id != b[i].Id || a[i].X != b[i].X
                || (!ReferenceEquals(a[i].Item, b[i].Item) && (catalog is null || !SameSkillItem(a[i].Item, b[i].Item, catalog))))
                return false;
        return true;
    }

    static bool SetsEqual(IReadOnlySet<uint>? a, IReadOnlySet<uint>? b)
    {
        int ac = a?.Count ?? 0, bc = b?.Count ?? 0;
        if (ac != bc) return false;
        if (ac == 0) return true;
        foreach (uint id in a!) if (!b!.Contains(id)) return false;
        return true;
    }

    static bool TryFastMatchEquipmentStatSources(
        Player player, StatSourcesResult cached,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
        IEnumerable<ushort>? nodes, int level, AscendancyIdentity? selection,
        PassiveTree tree, ItemCatalog catalog, IReadOnlyList<InventoryItem> socketedJewels,
        IReadOnlySet<uint>? rawBefore, IReadOnlySet<uint> exemptions, uint? lockedRing3,
        long extraModsRev, long grantedPassivesRev, long reqAttrRev, long passiveHooksRev)
    {
        if (cached.ItemExtraModsRevision != extraModsRev
            || cached.GrantedPassivesRevision != grantedPassivesRev
            || cached.RequirementAttributeRevision != reqAttrRev
            || cached.PassiveHooksRevision != passiveHooksRev
            || cached.HasSelfVulnerabilityStat)
            return false;
        var ck = cached.Key;
        if (ck.Level != level
            || ck.ClassRow != player.Character.ClassRow
            || ck.God != player.God
            || ck.TattooRevision != player.Character.TattooRevision
            || ck.WorldRevision != GameData.Current.Revision
            || ck.FxOverlayRevision != GameData.OverlayRevision
            || ck.StatConditionsRevision != StatConditions.TableRevision
            || ck.SourceInputRevision != SourceRevisionClock.Value
            || ck.QuantityRevision != Quantities.Version
            || ck.ChargeEffectsRevision != ChargeEffects.TableRevision
            || ck.Selection != selection
            || ck.WeaponsDisabled != DancingDervishManifested(player)
            || !ReferenceEquals(ck.Catalog, catalog)
            || cached.CatalogRevision != catalog.Revision
            || !ReferenceEquals(ck.Masteries, player.Character.MasteryEffects))
            return false;
        if (ck.Flags is not ReadFlags readFlags) return false;
        if (!ck.MaximumPools.ReadSameValues((int)player.Pools.Life, (int)player.Pools.Mana,
                (int)Math.Min(int.MaxValue, player.Pools.EnergyShield)))
            return false;
        if (!NodesMatchInOrder(ck.Nodes, nodes ?? player.Character.Passives,
                player.Character.MainAscendancy.Allocated, player.Character.DescendancyNodes))
            return false;
        var clusters = player.Character.ClusterPassives;
        if (ck.ClusterPassives.Length != clusters.Count) return false;
        for (int i = 0; i < ck.ClusterPassives.Length; i++)
            if (!clusters.Contains(ck.ClusterPassives[i])) return false;
        if (ck.RunItems.Length != exemptions.Count) return false;
        for (int i = 0; i < ck.RunItems.Length; i++)
            if (!exemptions.Contains(ck.RunItems[i])) return false;
        var ringIds = EquipmentSlotIds(equipment, out var handIds);
        if (ck.RingIds != ringIds || ck.HandIds != handIds) return false;
        if (!BeforeMatchesFiltered(ck.Before, rawBefore, exemptions, lockedRing3)) return false;
        if (cached.EquipmentCount != equipment.Count) return false;
        if (socketedJewels.Count == 0)
        {
            if (cached.SocketedJewels is not null || ck.Worn.Length != equipment.Count) return false;
            if (cached.NgamahuJewels is { Count: > 0 }) return false;
        }
        else
        {
            if (cached.SocketedJewels is not { } prevJewels || !JewelListsMatch(prevJewels, socketedJewels)) return false;
            if (cached.SuppressOrdinaryJewels != SuppressOrdinaryJewels(player, tree, selection)) return false;
            if (cached.NgamahuJewels is { } prevNgamahu && !JewelListsMatch(prevNgamahu, socketedJewels)) return false;
        }
        for (int i = 0; i < equipment.Count; i++)
        {
            var e = equipment[i].Item;
            var w = ck.Worn[i];
            if (w.Id != e.Id || w.X != e.X
                || (!ReferenceEquals(w.Item, e.Item) && !SameSkillItem(w.Item, e.Item, catalog)))
                return false;
        }
        if (!StandingAttributesMatch(cached.StandingAttributes, StandingAttributeInputs(player))) return false;
        double conditionNow = AreaTime(player);
        bool alive = player.PlayerLife > 0;
        uint auraMask = 0;
        if (player.Auras.Count > 0)
            foreach (var aura in player.Auras.Values)
                if (aura.AffectsSelf && aura.EffectId != "Vulnerability")
                    auraMask |= StatConditions.AuraBitOfEffect(aura.EffectId);
        if (!player.Pools.ImmuneToAllyBuffAuras && player.ReceivedAuras.Count > 0)
            foreach (var aura in player.ReceivedAuras.Values)
                if (aura.EffectId != "Vulnerability")
                    auraMask |= StatConditions.AuraBitOfEffect(aura.EffectId);
        if (cached.Sources.GetValueOrDefault(SelfVulnerabilityLevel) > 0
            || cached.Sources.GetValueOrDefault(Stat.CursedByVulnerability) != 0
            || (cached.AuraMask & StatConditions.VulnerabilityAuraBit) != 0
            || (MapModsOf(player) is { } vulnMap && vulnMap.Get(Stat.MapPlayerHasLevelXVulnerability) > 0)
            || (DebuffsOf.TryGetValue(player, out var vulnDebuffs) && ReferenceEquals(vulnDebuffs.Area, player.Layout) && vulnDebuffs.ActiveCurses.Count > 0))
        {
            if (WitchbaneImmunityActive(player, conditionNow)
                || ElementalWardingImmunityActive(player, conditionNow)
                || KiaraImmunityAt(player, conditionNow)
                || (MapModsOf(player) is { } m && m.Get(Stat.MapPlayerHasLevelXVulnerability) > 0)
                || (DebuffsOf.TryGetValue(player, out var vd) && ReferenceEquals(vd.Area, player.Layout) && vd.ActiveCurses.Count > 0))
                return false;
            if (alive && cached.Sources.GetValueOrDefault(SelfVulnerabilityLevel) > 0
                && !CurseImmunity(k => cached.Sources.GetValueOrDefault(k)))
                auraMask |= StatConditions.VulnerabilityAuraBit;
        }
        if (auraMask != cached.AuraMask) return false;
        long recentHistoryRev = player.RecentEvents.HistoryRevision;
        if (!player.RecentEvents.MatchesSnapshot(ck.Recent, conditionNow)) return false;
        if (cached.RecentDependencies is { } deps)
        {
            if ((deps.ReadsHistory || deps.ReadsSkillCrit)
                && (cached.RecentHistoryRevision != recentHistoryRev
                    || ck.RecentExpiry is double expiry && conditionNow >= expiry && cached.RecentConditionTime < expiry))
                return false;
            if (deps.AmountKeys.Length != 0 && ck.Amounts is not null)
                foreach (string key in deps.AmountKeys)
                {
                    var (ok, liveVal) = TryEvaluateFastAmount(player, key, conditionNow);
                    if (!ok || ck.Amounts.RawValue(key) != liveVal) return false;
                }
        }
        if (ck.Amounts is { HasReads: true } readAmounts
            && !readAmounts.TryReadSameWith(key => TryEvaluateFastAmount(player, key, conditionNow)))
            return false;
        double wardNow = ResourceEffectsTime(player);
        bool activeOwner = CurrentGameWork && !player.Closed && !player.LeavingArea && !player.RageRetired;
        double pendingElusiveUntil = double.NaN;
        bool valid = readFlags.TryValidateReads((flag, cachedVal) =>
            EvaluateFastConditionFlag(player, cached, conditionNow, wardNow, alive, activeOwner, flag, cachedVal, ref pendingElusiveUntil));
        if (valid && !double.IsNaN(pendingElusiveUntil)) player.ElusiveUntil = pendingElusiveUntil;
        return valid;
    }

    static bool NodesMatchInOrder(ushort[] cached, IEnumerable<ushort> ordinary,
        IReadOnlyCollection<ushort> asc, IReadOnlyCollection<ushort> desc)
    {
        int idx = 0;
        if (ordinary is IReadOnlyList<ushort> list)
        {
            if (cached.Length != list.Count + asc.Count + desc.Count) return false;
            for (int i = 0; i < list.Count; i++) if (cached[idx++] != list[i]) return false;
        }
        else
        {
            foreach (ushort n in ordinary)
                if (idx >= cached.Length || cached[idx++] != n) return false;
            if (cached.Length != idx + asc.Count + desc.Count) return false;
        }
        foreach (ushort n in asc) if (cached[idx++] != n) return false;
        foreach (ushort n in desc) if (cached[idx++] != n) return false;
        return idx == cached.Length;
    }

    static bool BeforeMatchesFiltered(IReadOnlySet<uint>? cachedBefore, IReadOnlySet<uint>? rawBefore,
        IReadOnlySet<uint> exemptions, uint? lockedRing3)
    {
        if (exemptions.Count == 0 && lockedRing3 is null) return SetsEqual(cachedBefore, rawBefore);
        int expectedCount = cachedBefore?.Count ?? 0;
        if (rawBefore is null || rawBefore.Count == 0) return expectedCount == 0;
        int matched = 0;
        foreach (uint id in rawBefore)
        {
            if (id == lockedRing3 || exemptions.Contains(id)) continue;
            if (cachedBefore is null || !cachedBefore.Contains(id)) return false;
            matched++;
        }
        return matched == expectedCount;
    }

    static bool JewelListsMatch(IReadOnlyList<InventoryItem> a, IReadOnlyList<InventoryItem> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Id != b[i].Id || a[i].X != b[i].X || !ReferenceEquals(a[i].Item, b[i].Item)) return false;
        return true;
    }

    static (bool Supported, long Value) TryEvaluateFastAmount(Player player, string key, double now)
    {
        if (key.StartsWith("Item.", StringComparison.Ordinal)) return (false, 0);
        if (key == StatConditions.ActiveNonVaalSkillMinionCount)
            return (true, ActiveNonVaalSkillMinionCountLocked(player, now));
        return (true, player.RecentEvents.AmountUntracked(key, now));
    }

    static int EvaluateFastConditionFlag(Player player, StatSourcesResult cached, double now, double wardNow,
        bool alive, bool activeOwner, string key, bool cachedVal, ref double pendingElusiveUntil)
    {
        switch (key)
        {
            // Pure equipment / passive / ring-slot facts: already proven unchanged on fast path.
            case "_if_left_ring_is_magic_item":
            case "_if_right_ring_is_magic_item":
            case "_while_unarmed":
            case "_while_wielding_staff":
            case "_while_holding_staff":
            case "_while_wielding_sword":
            case "_while_wielding_bow":
            case "_while_holding_bow":
            case "_while_wielding_wand":
            case "_while_wielding_mace_sceptre_staff":
            case "_while_no_gems_in_body_armour":
            case "_while_no_gems_in_boots":
            case "_while_no_gems_in_gloves":
            case "_while_no_gems_in_helmet":
            case NoOtherLifeModifiersCondition:
            case AllPiecesHaveArmour:
            case AllPiecesHaveEvasion:
            case ArmourAndEnergyShieldCondition:
            case HelmetEvasionCondition:
            case HelmetArmourCondition:
            case NoBodyLifeModifiersCondition:
            case StaffRedBlueCondition:
            case MainHandRedGreenCondition:
            case RingsEvasionCondition:
            case AmuletEvasionCondition:
            case "_while_unencumbered":
            case "_while_wielding_two_different_weapon_types":
            case "_while_do_not_have_iron_reflexes":
                return cachedVal ? 1 : 0;
            case "source_phasing":
                return cached.HasSourcePhasingStat ? -2 : 0;
            case "_while_in_her_embrace":
                if (player.LeavingArea) return 0;
                return cached.HasHerEmbraceStat ? -2 : 0;
            case "_while_you_have_avatar_of_fire":
                if (player.LeavingArea) return 0;
                return cached.HasAvatarOfFireStat ? -2 : 0;
            case "_while_you_do_not_have_avatar_of_fire":
                if (player.LeavingArea) return 0;
                return cached.HasAvatarOfFireStat ? -2 : (alive && activeOwner ? 1 : 0);
            case "_while_affected_by_elusive":
            case "_while_elusive":
            case "_while_you_have_elusive":
            {
                if (player.LeavingArea) return 0;
                // The sources and grant depend only on inputs the fast path has already matched, so the state needs no new
                // qualification while it still holds what the last full match gave it.
                if (cached.HasElusiveStat && (!alive || !activeOwner || cached.Elusive is not { } qualified
                    || player.ResourceEffectsState is not ResourceEffectsState resources || !ResourceEffectsCurrent(player, resources)
                    || !ElusiveStillQualified(player, qualified)))
                    return -2;
                if (alive && activeOwner)
                {
                    // Must requalify on area/epoch/rule change so ElusiveState.Epoch tracks the new area for Nightblade/Withering Step.
                    if (!Elusives.TryGetValue(player, out var el) || !ReferenceEquals(el.Rules, CombatLifetime)
                        || el.Epoch != player.ProjectileEpoch)
                        return -2;
                    bool running = el.Effect(wardNow) > 0;
                    pendingElusiveUntil = running ? wardNow + el.Remaining(wardNow) : 0;
                    return running ? 1 : 0;
                }
                return Elusives.TryGetValue(player, out var inactiveEl) && inactiveEl.Effect(wardNow) > 0 ? -2 : 0;
            }
            case "source_onslaught":
            {
                if (cached.HasConditionalOnslaught) return -2;
                if (!alive || !activeOwner) return 0;
                if (cached.HasBaseOnslaught) return 1;
                if (player.Frames.Area is { } area
                    && area.PlayerStatBuffValue(player, Stat.BaseShouldHaveOnslaughtFromStat) != 0)
                    return 1;
                if ((MapModsOf(player)?.Get(Stat.MapPlayersGainOnslaughtDuringFlaskEffect) ?? 0) != 0)
                    return cached.HasMageblood || cached.HasUtilityFlasksDisabled ? -2
                        : (player.FlaskEffects.CategoriesAt(now).Any || player.UtilityFlaskEffects.ActiveAt(now)) ? 1 : 0;
                return 0;
            }
            case "_while_have_onslaught":
            case "_while_onslaught_is_active":
            case "_during_onslaught":
            {
                if (HasIndependentOnslaught(player)) return 1;
                return EvaluateFastConditionFlag(player, cached, now, wardNow, alive, activeOwner, "source_onslaught", cachedVal, ref pendingElusiveUntil);
            }
            case "_if_changed_stance_recently":
            case "_while_changed_stance_recently":
                return player.RecentEvents.HappenedUntracked(StatConditions.ChangedStance, now) ? 1 : 0;
            case "_while_no_life_is_reserved":
            {
                int itemPct = cached.Key.QualifiedItemLifeReservationPercent;
                int addSkill = AdditionalLifeReservation(player);
                if (itemPct == 0 && player.Auras.Count == 0 && addSkill == 0) return 1;
                return LifeReservation.FromInputs((int)Math.Min(int.MaxValue, player.Pools.Life), itemPct,
                    player.Pools.LifeReservationEfficiencyPct, player.Auras.Values, addSkill).Reserved == 0 ? 1 : 0;
            }
            case "_while_no_mana_reserved":
            {
                if (player.Auras.Count == 0 && !player.PetrifiedBlood.Active && player.Placed.All.Count == 0
                    && CooldownTriggerReservation(player, life: false) == 0) return 1;
                long manaReq = (long)AuraCatalog.RequiredMana(player.Pools, player.Auras.Values)
                    + PetrifiedBlood.RequiredMana(player.Pools, player.PetrifiedBlood)
                    + PlacedSkills.Reserved(player.Pools, player.Placed.All.Values, false)
                    + CooldownTriggerReservation(player, life: false);
                return (int)Math.Min(player.Pools.Mana, Math.Min(int.MaxValue, manaReq)) == 0 ? 1 : 0;
            }
            case "_while_moving":
                return player.Walk.Moving(now) ? 1 : 0;
            case "_while_stationary":
            case "_while_not_moving":
                return !player.Walk.Moving(now) ? 1 : 0;
            case "_while_poisoned":
                return player.IncomingAilments.PoisonStacks(now) > 0 ? 1 : 0;
            case "_while_bleeding":
                return player.IncomingAilments.Bleeding(now) ? 1 : 0;
            case "_while_dead":
                return !alive ? 1 : 0;
            case "_while_on_full_life":
            case "_when_on_full_life":
                return cached.HasSpecialLifeCondition ? -2
                    : (alive && player.PlayerMaxLife > 0 && (long)player.PlayerLife * 100 >= (long)player.PlayerMaxLife * cached.FullLifeThresholdPct) ? 1 : 0;
            case "_while_on_low_life":
            case "_when_on_low_life":
                return cached.HasSpecialLifeCondition ? -2
                    : (alive && CriticalStrikePolicy.OnLowLife(player.PlayerLife, player.PlayerMaxLife, cached.LowLifeThresholdOverride, cached.LowLifeThresholdPctVal, false)) ? 1 : 0;
            case "_while_not_low_life":
            case "_while_not_on_low_life":
            case "_when_not_on_low_life":
                return cached.HasSpecialLifeCondition ? -2
                    : (alive && !CriticalStrikePolicy.OnLowLife(player.PlayerLife, player.PlayerMaxLife, cached.LowLifeThresholdOverride, cached.LowLifeThresholdPctVal, false)) ? 1 : 0;
            case "_while_on_full_mana":
            case "_when_on_full_mana":
                return alive && player.Pools.Mana > 0 && player.PlayerMana >= player.Pools.Mana ? 1 : 0;
            case "_while_on_low_mana":
            case "_when_on_low_mana":
                return alive && player.Pools.Mana > 0 && (long)player.PlayerMana * 2 <= player.Pools.Mana ? 1 : 0;
            case "_while_not_low_mana":
            case "_while_not_on_low_mana":
                return alive && (player.Pools.Mana == 0 || (long)player.PlayerMana * 2 > player.Pools.Mana) ? 1 : 0;
            case "_while_on_full_energy_shield":
            case "_while_es_full":
            case "_on_full_energy_shield":
                return alive && player.EnergyShield.Full ? 1 : 0;
            case "_while_no_energy_shield":
            case "_when_currently_has_no_energy_shield":
                return player.EnergyShield.Current == 0 ? 1 : 0;
            case HaveEnergyShieldCondition:
                return alive && player.EnergyShield.Current > 0 ? 1 : 0;
            case "_while_on_consecrated_ground":
            case "_on_consecrated_ground":
                return player.FlaskGrounds.Consecrated ? 1 : 0;
            case "_while_using_flask":
            case "_during_flask_effect":
            case StatConditions.DuringAnyFlaskEffect:
                return cached.HasMageblood || cached.HasUtilityFlasksDisabled ? -2
                    : (player.FlaskEffects.CategoriesAt(now).Any || player.UtilityFlaskEffects.ActiveAt(now)) ? 1 : 0;
            case "_if_affected_by_no_flasks":
                return cached.HasMageblood || cached.HasUtilityFlasksDisabled ? -2
                    : !(player.FlaskEffects.CategoriesAt(now).Any || player.UtilityFlaskEffects.ActiveAt(now)) ? 1 : 0;
            case "_while_affected_by_a_life_flask":
            case "_during_life_flask_effect":
                return alive && player.FlaskEffects.CategoriesAt(now).Life ? 1 : 0;
            case "_while_affected_by_a_mana_flask":
                return alive && player.FlaskEffects.CategoriesAt(now).Mana ? 1 : 0;
            case "_while_under_effect_of_life_or_mana_flask":
            {
                var cats = player.FlaskEffects.CategoriesAt(now);
                return alive && (cats.Life || cats.Mana) ? 1 : 0;
            }
            case "_while_ignited":
            case "_while_you_are_ignited":
                return player.ElementalAilments.Snapshot(now).Ignite ? 1 : 0;
            case "_while_chilled":
                return player.ElementalAilments.Snapshot(now).Chill > 0 ? 1 : 0;
            case "_while_frozen":
                return (player.ElementalAilments.Snapshot(now).Freeze || VaalArcticArmourActive(player, now)) ? 1 : 0;
            case "_while_chilled_or_frozen":
            {
                var a = player.ElementalAilments.Snapshot(now);
                return (a.Chill > 0 || a.Freeze || VaalArcticArmourActive(player, now)) ? 1 : 0;
            }
            case "_while_shocked":
                return player.ElementalAilments.Snapshot(now).Shock > 0 ? 1 : 0;
            case "_while_not_ignited_frozen_shocked":
            {
                var a = player.ElementalAilments.Snapshot(now);
                return (!a.Ignite && !a.Freeze && !VaalArcticArmourActive(player, now) && a.Shock == 0) ? 1 : 0;
            }
            case "_while_life_leeching":
                return alive && LeechOf(player).Active(now).Life ? 1 : 0;
            case "_while_mana_leeching":
                return alive && LeechOf(player).Active(now).Mana ? 1 : 0;
            case "_while_energy_shield_leeching":
            case "_while_leeching_energy_shield":
            case "_while_es_leeching":
                return alive && LeechOf(player).Active(now).EnergyShield ? 1 : 0;
            case "_while_leeching":
            {
                var l = LeechOf(player).Active(now);
                return alive && (l.Life || l.Mana || l.EnergyShield) ? 1 : 0;
            }
            case "_while_channelling":
                return (player.PaidChannel is { } ch && ChannelPaymentActionCurrent(player, ch, now)) ? 1 : 0;
            case "_while_not_channelling":
                return !(player.PaidChannel is { } nch && ChannelPaymentActionCurrent(player, nch, now)) ? 1 : 0;
            case "_while_focused":
            case "_during_focus":
                return FocusActive(player) ? 1 : 0;
            case DuringSoulGainPrevention:
                return alive && player.VaalPreventionUntil > VaalResourceTime(player) ? 1 : 0;
            case BrokenWardItemFlag:
                return alive && player.Ward.Maximum > 0 && player.Ward.Broken && wardNow < player.Ward.RestoresAt ? 1 : 0;
            case UnbrokenWardItemFlag:
                return alive && player.Ward.Maximum > 0 && !(player.Ward.Broken && wardNow < player.Ward.RestoresAt) ? 1 : 0;
            case "_while_phasing":
            case "_while_you_have_phasing":
                return cached.HasSourcePhasingStat ? -2
                    : (player.Phasing || now < player.TimedPhasingUntil || player.Reservations.CatPhasing) ? 1 : 0;
            case "_in_blood_stance":
            case "_while_in_blood_stance":
                return StanceCatalog.Selected(player.Auras.Values) == StanceCatalog.BloodSelection ? 1 : 0;
            case "_in_sand_stance":
            case "_while_in_sand_stance":
                return StanceCatalog.Selected(player.Auras.Values) == StanceCatalog.SandSelection ? 1 : 0;
            case RecentSavageHitItemFlag:
                return alive && !player.Closed && !player.LeavingArea && player.RecentEvents.HappenedUntracked(StatConditions.TakenSavageHit, now) ? 1 : 0;
            case RecentlyDamagedByHitItemFlag:
                return alive && !player.Closed && !player.LeavingArea && player.RecentEvents.HappenedUntracked(DamagedByHitEvent, now) ? 1 : 0;
            case "_if_havent_summoned_totem_in_past_2_seconds":
                return !player.RecentEvents.HappenedUntracked(TotemSummonedInPastTwoSeconds, now) ? 1 : 0;
            default:
                return TryEvaluateFastChargeFlag(player, cached, alive, key);
        }
    }

    static void RecordFlagRecentEventReads(RecentEvents events, ReadFlags flags)
    {
        if (flags.WasRead("_if_changed_stance_recently") || flags.WasRead("_while_changed_stance_recently"))
            events.NoteWindowRead(StatConditions.ChangedStance);
        if (flags.WasRead(RecentSavageHitItemFlag))
            events.NoteWindowRead(StatConditions.TakenSavageHit);
        if (flags.WasRead(RecentlyDamagedByHitItemFlag))
            events.NoteWindowRead(DamagedByHitEvent);
        if (flags.WasRead("_if_havent_summoned_totem_in_past_2_seconds"))
            events.NoteWindowRead(TotemSummonedInPastTwoSeconds);
    }

    static int TryEvaluateFastChargeFlag(Player player, StatSourcesResult cached, bool alive, string key)
    {
        ChargeType type;
        int kind; // 0=none, 1=any, 2=atMax, 3=atMin
        switch (key)
        {
            case "_while_no_endurance_charges":
            case "_while_you_have_no_endurance_charges": type = ChargeType.Endurance; kind = 0; break;
            case "_while_have_any_endurance_charges": type = ChargeType.Endurance; kind = 1; break;
            case "_while_at_maximum_endurance_charges":
            case "_while_at_max_endurance_charges": type = ChargeType.Endurance; kind = 2; break;
            case "_while_at_minimum_endurance_charges": type = ChargeType.Endurance; kind = 3; break;
            case "_while_no_frenzy_charges":
            case "_while_you_have_no_frenzy_charges": type = ChargeType.Frenzy; kind = 0; break;
            case "_while_have_any_frenzy_charges": type = ChargeType.Frenzy; kind = 1; break;
            case "_while_at_maximum_frenzy_charges":
            case "_while_at_max_frenzy_charges": type = ChargeType.Frenzy; kind = 2; break;
            case "_while_at_minimum_frenzy_charges": type = ChargeType.Frenzy; kind = 3; break;
            case "_while_no_power_charges":
            case "_while_you_have_no_power_charges": type = ChargeType.Power; kind = 0; break;
            case "_while_have_any_power_charges": type = ChargeType.Power; kind = 1; break;
            case "_while_at_maximum_power_charges":
            case "_while_at_max_power_charges": type = ChargeType.Power; kind = 2; break;
            case "_while_at_minimum_power_charges": type = ChargeType.Power; kind = 3; break;
            default: return -2;
        }
        if (!alive) return 0;
        var profile = type switch
        {
            ChargeType.Endurance => cached.EnduranceCharges,
            ChargeType.Frenzy => cached.FrenzyCharges,
            _ => cached.PowerCharges,
        };
        int effective = ChargesOf(player).State.Effective(type, profile.Limits);
        int standard = profile.CountsAsMax && profile.Limits.Maximum >= 0 ? profile.Limits.Maximum : (profile.Converted ? 0 : effective);
        return kind switch
        {
            0 => standard == 0 ? 1 : 0,
            1 => standard > 0 ? 1 : 0,
            2 => StandardChargesAtMaximum(effective, profile.Limits.Maximum, profile.Converted, profile.CountsAsMax) ? 1 : 0,
            _ => StandardChargesAtMinimum(standard, profile.Limits.Minimum, profile.Limits.Maximum, profile.Converted) ? 1 : 0,
        };
    }

    static bool RecentDependenciesMatch(StatSourcesResult cached, long historyRevision, double now,
        Dictionary<string, long> measured)
    {
        if (cached.RecentDependencies is not { } deps) return true;
        if ((deps.ReadsHistory || deps.ReadsSkillCrit)
            && (cached.RecentHistoryRevision != historyRevision
                || cached.Key.RecentExpiry is double expiry && now >= expiry && cached.RecentConditionTime < expiry))
            return false;
        if (deps.AmountKeys.Length != 0 && cached.Key.Amounts is not null)
            foreach (string key in deps.AmountKeys)
                if (cached.Key.Amounts.RawValue(key) != measured.GetValueOrDefault(key)) return false;
        return true;
    }

    static bool StandingAttributesMatch(IReadOnlyDictionary<uint, long>? a, IReadOnlyDictionary<uint, long>? b)
    {
        if (a is null || a.Count == 0) return b is null || b.Count == 0;
        if (b is null || a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out long other) || other != v) return false;
        return true;
    }

    // Only raw attribute keys are inputs. A final pool/panel attribute must never feed the flat bucket on a rebuild.
    public static AttributeModifiers AttributeInputs(IReadOnlyDictionary<uint, long> raw) =>
        AttributeModifiers.FromWide(name => raw.GetValueOrDefault(name));

    // Spell block before the maximum: the base plus the flat gains that Path of Building keeps in the same BASE pool
    // ("+1% per 5% attack block", floored, and Versatile Combatant's "+2% per 1% overcapped attack block"), then the
    // block multipliers. Players, minions, golems and companions all use this order.
    // Computed in long so that a huge overcap cannot wrap around to a negative gain.
    internal static long SpellBlockFlatGain(long attackBlock, int per5, long attackOvercap)
        => (per5 != 0 && attackBlock > 0 ? attackBlock / 5 * per5 : 0) + (attackOvercap > 0 ? attackOvercap * 2 : 0);

    // Path of Building rounds with floor(x + 0.5), so an exact half goes up (Math.Round alone rounds it to even).
    internal static long BlockRound(double value)
        => (long)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, int.MaxValue);

    // The flat "against projectiles" block bonus belongs to the projectile row only: the conversions that read the
    // attack block (the per-5 and Versatile Combatant spell gains) read PoB's BlockChance, which does not include it.
    internal static long ProjectileBlockBonus(bool projectileContact, bool readForSpellConversion, int bonus)
        => projectileContact && !readForSpellConversion ? bonus : 0;

    internal static int SpellBlockBeforeCap(int spellBase, int attackBlock, int per5, double blockFactor,
        int attackOvercap = 0)
        => (int)BlockRound(Math.Max(0, spellBase + SpellBlockFlatGain(attackBlock, per5, attackOvercap)) * blockFactor);

    // The block pools in their order: attack block (multipliers, cap, Bulwark Link override), then spell block as the
    // base plus the flat gains from the final attack block, times the same multipliers, capped last (as in PoB).
    internal static CharacterStats.Pools ResolveBlock(CharacterStats.Pools pools, int shieldBlock, int rawAttack,
        double blockIncrease, double blockMorePct, int? staffBlock, bool attackAtMaximum, bool spellAtMaximum,
        int bastionSpellBlock, (int Block, int Max)? bulwark)
    {
        double blockFactor = Math.Max(0, 1 + blockIncrease / 100) * (1 + blockMorePct / 100.0);
        if (staffBlock is { } staff) blockFactor *= Math.Max(0, 1 + staff / 100.0);
        int totalAttack = (int)BlockRound(Math.Max(0, rawAttack) * blockFactor);
        pools = pools with
        {
            BlockChanceBase = shieldBlock,
            BlockChanceUncapped = Math.Max(0, totalAttack),
            AttackBlockBeforeMultipliers = (rawAttack, blockFactor),
            BlockFactor = blockFactor,
            AttackBlockAtMaximum = attackAtMaximum,
            SpellBlockAtMaximum = spellAtMaximum,
            BlockChance = attackAtMaximum
                ? pools.BlockChanceMax : Math.Min(Math.Max(0, totalAttack), pools.BlockChanceMax)
        };
        if (bulwark is var (linkedBlock, linkedMax))
            pools = pools with
            {
                BlockChance = linkedBlock,
                BlockChanceUncapped = linkedBlock,
                AttackBlockBeforeMultipliers = null,
                BlockChanceMax = linkedMax,
                AttackBlockAtMaximum = false,
            };
        // "+1% Chance to Block Spell Damage per 5% Chance to Block Attack Damage": the attack value is the final capped
        // chance, with the shield base (floored per 5). Like Path of Building, the result joins the spell base
        // before the block "more" multipliers (Mana-Infused Staff, Glancing Blows; PoB #10132); the cap is last.
        // Versatile Combatant: +2% spell block for each 1% of attack block above its (keystone-reduced) maximum;
        // PoB's SpellBlockChance BASE PerStat mod, so it sits in the same pool as the conversion above.
        int overcap = pools.VersatileCombatant ? Math.Max(0, pools.BlockChanceUncapped - pools.BlockChanceMax) : 0;
        int totalSpell = SpellBlockBeforeCap(pools.SpellBlockChance + bastionSpellBlock, pools.BlockChance,
            pools.SpellBlockPer5AttackBlock, blockFactor, overcap);
        pools = pools with
        {
            SpellBlockChanceUncapped = Math.Max(0, totalSpell),
            SpellBlockChance = Math.Min(Math.Max(0, totalSpell), pools.SpellBlockChanceMax)
        };
        // The source's condition has already been evaluated from the captured blocked history. The Replica's
        // retained value 75 is an unscalable flag, not a chance to add or a replacement for the current maximum.
        if (pools.SpellBlockAtMaximum) pools = pools with { SpellBlockChance = pools.SpellBlockChanceMax };
        return pools;
    }

    public static CharacterStats.Pools PoolsFor(Player player, int level)
    {
        {
            using var snapshot = FortificationOf(player).Capture(AreaTime(player));
            var state = ConditionalItemPools.GetOrCreateValue(player);
            bool building = state.Building;
            state.Building = true;
            // The poison count the pools were built with is recorded inside BuildPoolsFor (AppliedPoisonStacks):
            // direct rebuilds bypass PoolsFor, so recording here would miss them.
            try
            {
                var pools = BuildPoolsFor(player, level);
                state.Applied = player.StatSourcesCache;
                return pools;
            }
            finally { state.Building = building; }
        }
    }

    public static CharacterStats.Pools BuildPoolsFor(Player player, int level)
    {
        // The pools are built from the live poison count (the post-cache layers read it fresh), so remember the count
        // they were built with, next to Applied: a poison gained or lost after this build must rebuild them, even
        // though the sources sum itself never reads the count and its cache still hits. Recorded here, in the build
        // itself, so the direct rebuilds (which bypass PoolsFor) record it too.
        var conditional = ConditionalItemPools.GetOrCreateValue(player);
        double conditionalNow = AreaTime(player);
        conditional.AppliedPoisonStacks = player.IncomingAilments.PoisonStacks(conditionalNow);
        conditional.AppliedTotemPlacementCritical = player.RecentEvents.Happened(TotemPlacementCriticalEvent, conditionalNow);
        conditional.AppliedBastionAttackedRecently = player.RecentEvents.Happened(StatConditions.UsedAttack, conditionalNow);
        conditional.AppliedBastionCastSpellRecently = player.RecentEvents.Happened(StatConditions.CastSpell, conditionalNow);
        // The stat sources first: they decide which worn items are inactive, which the weapon profile reads.
        var snapshot = CharacterStatSources(player, level: level);
        // Cat starts its Stealth phase in the same build that first sees its accepted root aura. Re-read sources because
        // Bite's conditional base critical chance becomes qualified only once the exact root owner exists.
        if (CatAspectReconcileLocked(player, AreaTime(player), snapshot.Stats) && CatAspectRootActiveLocked(player))
            snapshot = CharacterStatSources(player, level: level);
        conditional.AppliedAugyreCriticalWindow = snapshot.Stats.GetValueOrDefault(Stat.ElementalOverloadRotationActive) != 0
            && AugyreCriticalWindowActive(player);
        var sources = new Dictionary<uint, int>(snapshot.Stats);
        if (Stat.BaseMovementVelocityPlusPct is var cryMovement)
            sources[cryMovement] = ActorScale.Saturate((long)sources.GetValueOrDefault(cryMovement)
                + ScaleReceivedBuff(IntimidatingCryMovement(player), snapshot.Stats.GetValueOrDefault(Stat.BuffEffectOnSelfPlusPct)));
        AvianReconcileLocked(player, AreaTime(player), snapshot.Stats);
        CrabReconcileLocked(player, AreaTime(player), snapshot.Stats);
        foreach (var (key, value) in AvianRawStatsLocked(player, snapshot.Stats, includeReceived: true).Concat(CrabRawStatsLocked(player, snapshot.Stats)))
            sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value);
        player.Reservations.CrabPoolsDirty = false;
        AddGolemStats(player, new PlainStatMap(sources));
        AddSelfOfferingStats(player, new PlainStatMap(sources));
        AddDivinationBuffStats(player, sources, conditionalNow);
        // Detach forbidden self auras before any pool bonus is sampled. No restoration here: it needs completed pools.
        SuspendRestrictedOwnAuras(player, new(sources));
        var activeWeapon = WeaponProfileFor(player, activeSet: true);
        var weapons = activeWeapon.WithHollowPalm(
            sources.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0
            && sources.GetValueOrDefault(Stat.UnarmedCountsAsDualWielding) != 0);
        // A module's own per-attribute pool stats (GameEvents.PoolSources), on the final attributes the pools will have.
        if (GameEvents.PoolSources.Any)
        {
            (int Strength, int Dexterity, int Intelligence)? attributes = null;
            foreach (var run in GameEvents.PoolSources.For(player))
            {
                if (attributes is null)
                {
                    var c = SkillsFor(player).ClassFor(player.Character.ClassRow);
                    int god = player.God ? 1000 : 0;
                    attributes = snapshot.Attributes.Apply(c.Strength + god, c.Dexterity + god, c.Intelligence + god);
                }
                run(player, sources, attributes.Value);
            }
        }
        int taunted = TauntedKillDefence(player, sources, conditionalNow);
        ConditionalItemPools.GetOrCreateValue(player).AppliedTauntedKill = taunted;
        if (taunted != 0) GolemAdd(sources, Stat.EvasionAndPhysicalDamageReductionRatingPlusPct, taunted);
        int stationaryArmour = StationaryArmour(player, sources, AreaTime(player));
        ConditionalItemPools.GetOrCreateValue(player).AppliedStationaryArmour = stationaryArmour;
        if (stationaryArmour != 0)
            sources[Stat.PhysicalDamageReductionRatingPlusPct] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.PhysicalDamageReductionRatingPlusPct) + stationaryArmour);
        int rechargeEvasion = RechargeEvasion(player, sources, AreaTime(player));
        ConditionalItemPools.GetOrCreateValue(player).AppliedRechargeEvasion = rechargeEvasion;
        if (rechargeEvasion != 0)
            sources[Stat.EvasionRatingPlusPct] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.EvasionRatingPlusPct) + rechargeEvasion);
        int retaliationArmour = RetaliationArmour(player, sources, AreaTime(player));
        ConditionalItemPools.GetOrCreateValue(player).AppliedRetaliationArmour = retaliationArmour;
        if (retaliationArmour != 0)
            sources[Stat.PhysicalDamageReductionRatingPlusPct] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.PhysicalDamageReductionRatingPlusPct) + retaliationArmour);
        ConditionalItemPools.GetOrCreateValue(player).AppliedEverlastingSacrifice = ActiveEverlastingSacrifice(player) is not null;
        conditional.AppliedBlockLuckRecently = sources.GetValueOrDefault(Stat.SpellAndAttackBlockChanceIsLuckyIfBlockedRecently) != 0
            && player.RecentEvents.Happened(StatConditions.Blocked, conditionalNow);
        var bonus = PassiveBonus(sources, weapons, snapshot.Attributes, conditional.AppliedBlockLuckRecently);
        int rageSpeed = sources.GetValueOrDefault(Stat.MovementSpeedPlusPctPer5Rage);
        int rageArmour = sources.GetValueOrDefault(Stat.ArmourPlusPctPerRage);
        if (rageSpeed != 0 || rageArmour != 0)
        {
            // These sources are without auras, flasks and buffs, so the mana regeneration read from them is too low: the
            // bar keeps the rate of its last full read while mana-based Rage regeneration is still present.
            var rageInputs = RageStats.Inputs(player, key => sources.GetValueOrDefault(key));
            if (sources.GetValueOrDefault(Stat.Regenerate1RagePerXManaRegeneration) > 0)
                rageInputs = rageInputs with { NonDelayingRegenerationPerMinute = player.Rage.NonDelayingRegenerationPerMinute };
            int effectiveRage = player.Rage.Read(ProjectileWorldTime(player), rageInputs).Effective;
            if (rageSpeed != 0)
                bonus = bonus with { MovementVelocityPct = ActorScale.Saturate(
                    bonus.MovementVelocityPct + (effectiveRage / 5) * (long)rageSpeed) };
            if (rageArmour != 0)
                bonus = bonus with { ArmourPct = ActorScale.Saturate(
                    bonus.ArmourPct + (long)effectiveRage * rageArmour) };
        }
        var map = MapModsOf(player);
        if (map?.Get(Stat.MapPlayerNonCurseAuraEffectPlusPct) is int auraEffect and not 0)
            bonus = bonus with { AuraEffectPct = ActorScale.Saturate((long)bonus.AuraEffectPct + auraEffect) };
        if (map?.Get(Stat.MapPlayersSpellDamagePctSuppressed) is int prevention and not 0)
            bonus = bonus with { SpellSuppressionEffect = ActorScale.Saturate((long)bonus.SpellSuppressionEffect + prevention) };
        if (map?.Get(Stat.MapAdditionalPlayerMaximumResistancesPct) is int maximumResistance and not 0)
            bonus = bonus with
            {
                FireMaxResistance = ActorScale.Saturate((long)bonus.FireMaxResistance + maximumResistance),
                ColdMaxResistance = ActorScale.Saturate((long)bonus.ColdMaxResistance + maximumResistance),
                LightningMaxResistance = ActorScale.Saturate((long)bonus.LightningMaxResistance + maximumResistance),
                ChaosMaxResistance = ActorScale.Saturate((long)bonus.ChaosMaxResistance + maximumResistance),
            };
        if (EquipmentInput(Stat.KeystonePrismaticBulwark) != 0)
            bonus = bonus with
            {
                FireMaxResistance = bonus.FireMaxResistance - 15,
                ColdMaxResistance = bonus.ColdMaxResistance - 15,
                LightningMaxResistance = bonus.LightningMaxResistance - 15,
            };
        int EquipmentInput(uint key) => sources.GetValueOrDefault(key);
        var gear = EquippedBaseDefences(player, EquipmentInput);
        var slots = EquippedArmourDefences(player, EquipmentInput).ToArray();
        var shieldDefence = slots.FirstOrDefault(d => d.Row == PlayerInventories.Offhand1).Defence;
        decimal extraShieldArmour = EquipmentInput(Stat.ArmourFromShieldDoubled) == 0 ? 0 : shieldDefence.Armour;
        decimal armourFromShieldEvasion = Math.Truncate(shieldDefence.Evasion / 5)
            * EquipmentInput(Stat.PhysicalDamageReductionRatingPer5EvasionOnShield);
        var bodyDefence = slots.FirstOrDefault(d => d.Row == PlayerInventories.BodyArmour).Defence;
        var helmet = slots.FirstOrDefault(d => d.Row == PlayerInventories.Helmet).Defence;
        var gloves = slots.FirstOrDefault(d => d.Row == PlayerInventories.Gloves).Defence;
        var boots = slots.FirstOrDefault(d => d.Row == PlayerInventories.Boots).Defence;
        decimal wardFromOtherDefences = Math.Truncate(helmet.Armour / 10)
            * EquipmentInput(Stat.GainXWardPer10ArmourOnHelmet);
        if (EquipmentInput(Stat.GainXWardPer10EvasionOnGloves) is not 0 and var gloveWard)
            wardFromOtherDefences += Math.Truncate(gloves.Evasion / 10)
                * gloveWard;
        if (EquipmentInput(Stat.GainXWardPer10EnergyShieldOnBoots) is not 0 and var bootWard)
            wardFromOtherDefences += (long)(boots.EnergyShield / 10)
                * bootWard;
        if (EquipmentInput(Stat.AdditionalMaximumAllElementalResistancesPctIfAllEquipmentGrantsArmour) is int armourMastery and not 0
            && helmet.Armour > 0 && bodyDefence.Armour > 0
            && slots.Any(d => d.Row == PlayerInventories.Gloves && d.Defence.Armour > 0)
            && slots.Any(d => d.Row == PlayerInventories.Boots && d.Defence.Armour > 0))
        {
            bonus = bonus with
            {
                FireMaxResistance = ActorScale.Saturate((long)bonus.FireMaxResistance + armourMastery),
                ColdMaxResistance = ActorScale.Saturate((long)bonus.ColdMaxResistance + armourMastery),
                LightningMaxResistance = ActorScale.Saturate((long)bonus.LightningMaxResistance + armourMastery),
            };
        }
        // The mastery reads evasion on the item, before its defences contribute Ward to the character.
        var body = bodyDefence;
        if (EquipmentInput(Stat.MaximumEnergyShieldPlusPerXBodyArmourEvasionRating) > 0
            && EquipmentInput(Stat.WardInsteadOfPctBodyArmourAndEvasion) > 0)
            body = EquippedArmourDefences(player).FirstOrDefault(d => d.Row == PlayerInventories.BodyArmour).Defence;
        int EquipmentStat(uint key) => sources.GetValueOrDefault(key);
        var converted = ConvertEquipmentEnergyShield(player, EquipmentStat, gear.EnergyShield);
        int bodyEvasionStep = EquipmentInput(Stat.MaximumEnergyShieldPlusPerXBodyArmourEvasionRating);
        long bodyArmourEnergyShield = bodyEvasionStep > 0 ? (long)(body.Evasion / bodyEvasionStep) : 0;
        var (shieldEvasionBonus, shieldEsBonus) = DynamicScalingStats.ShieldConversionBonuses(
            shieldDefence.Armour, shieldDefence.EnergyShield, EquipmentInput);
        bonus = bonus with
        {
            Armour = bonus.Armour + gear.Armour + extraShieldArmour + armourFromShieldEvasion
                + (long)helmet.EnergyShield * EquipmentInput(Stat.ArmourPlusPer1HelmetMaximumEnergyShield),
            Evasion = bonus.Evasion + gear.Evasion
                + Math.Truncate(gloves.Armour) * EquipmentInput(Stat.EvasionRatingPlusPer1ArmourOnGloves)
                + helmet.EnergyShield * EquipmentInput(Stat.EvasionRatingPlusPer1HelmetEnergyShield)
                + shieldEvasionBonus,
            Ward = bonus.Ward + wardFromOtherDefences,
            EquipmentWard = gear.Ward,
            ShieldWard = shieldDefence.Ward,
            BodyWard = bodyDefence.Ward,
            HelmetWard = helmet.Ward,
            GlovesBootsWard = gloves.Ward + boots.Ward,
            EquipmentWardPct = EquipmentInput(Stat.WardFromArmourItemPlusPct),
            Life = (int)Math.Min(int.MaxValue, (long)bonus.Life + converted.Life),
            ShieldArmour = shieldDefence.Armour + extraShieldArmour, ShieldEvasion = shieldDefence.Evasion,
            EnergyShield = ActorScale.Saturate((long)bonus.EnergyShield + converted.EnergyShield + bodyArmourEnergyShield
                + shieldEsBonus + (long)(boots.Evasion / 8) * EquipmentInput(Stat.EnergyShieldPlusPer8EvasionOnBoots)),
            // ES-to-Life consumes the local item source before any shield/global increases can act on it.
            ShieldEnergyShield = converted.EnergyShield == 0 ? 0 : shieldDefence.EnergyShield,
            BodyArmour = bodyDefence.Armour, BodyEvasion = bodyDefence.Evasion,
            BodyEnergyShield = converted.EnergyShield == 0 ? 0 : bodyDefence.EnergyShield,
            HelmetEnergyShield = converted.EnergyShield == 0 ? 0 : helmet.EnergyShield,
            GlovesBootsArmour = gloves.Armour + boots.Armour, GlovesBootsEvasion = gloves.Evasion + boots.Evasion,
            HelmetGlovesArmour = helmet.Armour + gloves.Armour, GlovesArmour = gloves.Armour,
            HelmetBootsEvasion = helmet.Evasion + boots.Evasion, BootsEvasion = boots.Evasion,
            GlovesBootsEnergyShield = converted.EnergyShield == 0 ? 0 : (long)gloves.EnergyShield + boots.EnergyShield,
            HelmetGlovesArmourPct = EquipmentInput(Stat.ArmourFromHelmetAndGlovesPlusPct),
            HelmetBootsEvasionPct = EquipmentInput(Stat.EvasionRatingFromHelmetAndBootsPlusPct),
            GlovesBootsEnergyShieldPct = EquipmentInput(Stat.EnergyShieldFromGlovesAndBootsPlusPct),
        };
        int ActiveHandStat(uint stat, Func<Player, (Item Item, ItemCatalog.BaseType? Type)?> hand)
        {
            if (EquipmentStat(stat) == 0 || hand(player) is not { } active) return 0;
            return PlainItemSum(active.Item, ItemsFor(player).Mods).GetValueOrDefault(stat);
        }
        bonus = WithSlotMasteries(player, bonus, shieldDefence.EnergyShield, EquipmentStat) with
        {
            LifeToEnergyShieldPct = EquipmentStat(Stat.MaximumLifePctToConvertToMaximumEnergyShield),
            EvasionIncreasePer500MaximumMana = EquipmentStat(Stat.EvasionRatingPlusPctPer500MaximumMana),
            EvasionPerTenMaximumLife = EquipmentStat(Stat.EvasionRatingPlusPer10PlayerLife),
            ArmourStrengthDivisor = ActiveHandStat(Stat.PhysicalDamageReductionRatingPlus1PctPerXStrengthWhenInOffHand, ActiveOffHand),
            ManaStrengthDivisor = ActiveHandStat(Stat.MaximumManaPlus1PctPerXStrengthWhenInMainHandFromFoulbornDoonCuebiyari, ActiveMainHand),
            ManaMoreFactor = Math.Max(0m, 1 + EquipmentStat(Stat.WeaponTreeMaximumManaPlusPctFinalInMainHand) / 100m)
                * Math.Max(0m, 1 + EquipmentStat(Stat.WeaponTreeMaximumManaPlusPctFinalInOffHand) / 100m),
            EnergyShieldStrengthDivisor = ActiveHandStat(Stat.EnergyShieldPlus1PctPerXStrengthWhenInOffHandFromFoulbornDoonCuebiyari, ActiveOffHand),
        };
        if (EquipmentInput(Stat.MaximumLifePlusPctWhileNoGemsInGloves) is int glovesLife and not 0 && EquipmentSlotHasNoGems(player, PlayerInventories.Gloves))
            bonus = bonus with { LifePct = ActorScale.Saturate((long)bonus.LifePct + glovesLife) };
        if (EquipmentInput(Stat.ElementalResistancePctWhileNoGemsInHelmet) is int helmetResistance and not 0
            && EquipmentSlotHasNoGems(player, PlayerInventories.Helmet))
        {
            bonus = bonus with
            {
                FireResistance = ActorScale.Saturate((long)bonus.FireResistance + helmetResistance),
                ColdResistance = ActorScale.Saturate((long)bonus.ColdResistance + helmetResistance),
                LightningResistance = ActorScale.Saturate((long)bonus.LightningResistance + helmetResistance),
            };
        }
        if (EquipmentInput(Stat.BodyArmourDefencesDoubledWhileNoGemsInBodyArmour) != 0
            && EquipmentSlotHasNoGems(player, PlayerInventories.BodyArmour))
            bonus = bonus with { DoubleBodyDefences = true };
        List<AuraCatalog.Aura> auras;
        auras = AffectingAuras(player);
        var minionAuras = SelectMinionAuras(player, player.Id, auras, bonus.AuraEffectPct);
        int auraPerHerald = sources.GetValueOrDefault(Stat.AuraEffectOnSelfFromSkillsPlusPctPerHeraldEffectingYou);
        var ownAuraProjection = WithHeraldScaledOwnAuras(auras, SkillsFor(player), auraPerHerald,
            auraPerHerald == 0 ? 0 : ActiveHeraldCount(auras));
        var aura = AuraCatalog.Bonus(ownAuraProjection.Where(a => a.AffectsSelf), bonus.AuraEffectPct, SkillsFor(player), Stats);
        aura = WithTemporaryAuraBonus(auras, bonus.AuraEffectPct, aura);
        int heraldColdResistance = sources.GetValueOrDefault(Stat.ColdDamageResistancePctWhileAffectedByHeraldOfIce);
        int heraldColdMaximum = sources.GetValueOrDefault(Stat.MaximumColdDamageResistancePctWhileAffectedByHeraldOfIce);
        if ((heraldColdResistance != 0 || heraldColdMaximum != 0) && AffectedByHeraldOfIce(auras))
            aura = aura with { ColdResistance = aura.ColdResistance + heraldColdResistance,
                ColdMaxResistance = aura.ColdMaxResistance + heraldColdMaximum };
        // Commander of Darkness ("You and nearby Allies have +30% to Elemental Resistances") and Loyalty ("You and
        // nearby Allies have 30% increased Attack and Cast Speed"): apply to the caster even with zero active auras,
        // deduplicated against any value already counted by AuraCatalog.
        int ownCommanderRes = Math.Max(0, sources.GetValueOrDefault(Stat.ElementalResistancesPlusPctForYouAndAlliesAffectedByYourAuras));
        int auraCommanderRes = auras.Where(a => a.AffectsSelf && AuraCatalog.CommanderEligible(a, SkillsFor(player)))
            .Select(a => a.CommanderElementalResistancePct).DefaultIfEmpty(0).Max();
        int extraCommanderRes = Math.Max(0, ownCommanderRes - auraCommanderRes);
        int ownAllySpeed = Math.Max(0, sources.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctForYouAndAlliesAffectedByYourAuras));
        int auraAllySpeed = ownAllySpeed > 0
            ? auras.Where(a => a.AffectsSelf && AuraCatalog.CommanderEligible(a, SkillsFor(player)))
                .Select(a => a.AllyAuraAttackCastSpeedPct).DefaultIfEmpty(0).Max()
            : 0;
        int extraAllySpeed = Math.Max(0, ownAllySpeed - auraAllySpeed);
        int sentinelChaos = 0, sentinelCritMultiplier = 0;
        foreach (var sentinel in minionAuras)
        {
            if (sentinel.PoolBonus is { } poolBonus)
                aura = AuraCatalog.CombineAuraPoolBonuses(aura, poolBonus);
            bool hasChaosPool = sentinel.PoolBonus is { ChaosResistance: not 0 };
            foreach (var (key, value) in sentinel.Stats)
            {
                if (!hasChaosPool && key == Stat.BaseChaosDamageResistancePct) sentinelChaos += value;
                else if (key == Stat.BaseCriticalStrikeMultiplierPlus)
                    sentinelCritMultiplier = ActorScale.Saturate((long)sentinelCritMultiplier + value);
            }
        }
        int CatInput(uint key) => sources.GetValueOrDefault(key);
        var cat = CatAspectPhaseStatsLocked(player, bonus.AuraEffectPct, CatInput);
        bool ignoreAttributeRequirements = EquipmentStat(Stat.KeystoneSupremeProdigy) != 0;
        bonus = bonus with
        {
            LifePerLevel = bonus.LifePerLevel,
            ManaPerLevel = bonus.ManaPerLevel,
            LifePerTenDexterity = bonus.LifePerTenDexterity,
            LifePerTenIntelligence = bonus.LifePerTenIntelligence,
            LifePerFourDexterity = bonus.LifePerFourDexterity,
            LifePerTwoIntelligence = bonus.LifePerTwoIntelligence,
            EnergyShieldPctPerTenStrength = bonus.EnergyShieldPctPerTenStrength,
            EvasionPctPerTenIntelligence = bonus.EvasionPctPerTenIntelligence,
            MeleeDamageBonusAttributesFromJewels = EquipmentStat(Stat.MeleeDamageBonusAttributesFromJewels),
            NoLifeFromStrength = EquipmentStat(InherentAttributeBonuses.NoLifeFromStrength) != 0,
            NoManaFromIntelligence = EquipmentStat(InherentAttributeBonuses.NoManaFromIntelligence) != 0,
            NoStrengthBonuses = ignoreAttributeRequirements || EquipmentStat(InherentAttributeBonuses.NoStrengthBonuses) != 0,
            NoDexterityBonuses = ignoreAttributeRequirements || EquipmentStat(InherentAttributeBonuses.NoDexterityBonuses) != 0,
            NoIntelligenceBonuses = ignoreAttributeRequirements || EquipmentStat(InherentAttributeBonuses.NoIntelligenceBonuses) != 0,
        };
        long RawCriticalSum(uint name)
        {
            if (!(name is var key)) return 0;
            return (long)sources.GetValueOrDefault(key) + (name switch
            {
                Stat.CriticalStrikeChancePlusPct => aura.CriticalStrikeChancePct + cat.CriticalStrikeChancePct
                    + (conditional.AppliedTotemPlacementCritical ? TotemPlacementCriticalIncrease : 0),
                Stat.SpellCriticalStrikeChancePlusPct => aura.SpellCriticalStrikeChancePct - aura.CriticalStrikeChancePct,
                _ => 0,
            });
        }
        int RawCritical(uint name) => (int)Math.Clamp(RawCriticalSum(name), int.MinValue, int.MaxValue);
        long attackIncrease = AttackBaseCriticalStrike.IncreasedSum(activeWeapon, RawCriticalSum);
        long spellIncrease = RawCriticalSum(Stat.CriticalStrikeChancePlusPct)
            + RawCriticalSum(Stat.SpellCriticalStrikeChancePlusPct)
            + (activeWeapon.Shield ? RawCriticalSum(Stat.CriticalStrikeChanceWhileWieldingShieldPlusPct) : 0)
            + (activeWeapon.Bow ? RawCriticalSum(Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingBow) : 0)
            + (activeWeapon.Staff ? RawCriticalSum(Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingStaff) : 0);
        long groundAccuracy = player.FlaskGrounds.AccuracyRatingPct;
        long RawAccuracy(uint name)
        {
            long value = sources.GetValueOrDefault(name);
            if (name == Stat.AccuracyRating) value += aura.Accuracy;
            if (name == Stat.AccuracyRatingPlusPct)
                value += groundAccuracy + (sources.GetValueOrDefault(Stat.LightRadiusIncreasesApplyToAccuracy) != 0
                    ? sources.GetValueOrDefault(Stat.LightRadiusPlusPct) : 0);
            return value;
        }
        bonus = bonus with
        {
            FireResistance = bonus.FireResistance + aura.FireResistance + extraCommanderRes,
            ColdResistance = bonus.ColdResistance + aura.ColdResistance + extraCommanderRes,
            LightningResistance = bonus.LightningResistance + aura.LightningResistance + extraCommanderRes,
            ChaosResistance = bonus.ChaosResistance + aura.ChaosResistance + sentinelChaos,
            FireMaxResistance = bonus.FireMaxResistance + aura.FireMaxResistance,
            ColdMaxResistance = bonus.ColdMaxResistance + aura.ColdMaxResistance,
            LightningMaxResistance = bonus.LightningMaxResistance + aura.LightningMaxResistance,
            ChaosMaxResistance = bonus.ChaosMaxResistance + aura.ChaosMaxResistance + player.FlaskGrounds.MaximumChaosResistance,
            Accuracy = AccuracyRating.Flat(activeWeapon, RawAccuracy),
            AccuracyPct = AccuracyRating.Increased(activeWeapon, RawAccuracy),
            AccuracyPerLevel = (int)RawAccuracy(Stat.AccuracyRatingPerLevel),
            DexterityAccuracyTriple = RawAccuracy(Stat.DexterityAccuracyBonusGrantsAccuracyRatingPlus3PerDexterityInstead) != 0,
            AccuracyEqualsIntelligence = RawAccuracy(Stat.GainAccuracyRatingEqualToIntelligence) != 0
                || (activeWeapon.Wand && RawAccuracy(Stat.GainWandAccuracyRatingEqualToIntelligence) != 0),
            AccuracyFromStrengthPct = (RawAccuracy(Stat.GainAccuracyRatingEqualTo2TimesStrength) != 0 ? 200 : 0)
                + (RawAccuracy(Stat.GainAccuracyRatingEqualToStrength) != 0 ? 100 : 0),
            AttackSpeedPer150Accuracy = (int)RawAccuracy(Stat.AttackSpeedPlusPctPer200AccuracyRating),
            AccuracyMoreVsUniquePct = (int)RawAccuracy(Stat.AccuracyRatingPlusPctFinalVsUniqueEnemiesFromMastery),
            AccuracyMoreInCloseRangePct = (int)RawAccuracy(Stat.AccuracyRatingPlusPctFinalVsEnemiesInCloseRangeFromMastery),
            Armour = bonus.Armour + aura.Armour,
            Evasion = bonus.Evasion + aura.Evasion,
            // Discipline is a global flat ES source, added after equipment ES-to-Life conversion.
            EnergyShield = (int)Math.Min(int.MaxValue, (long)bonus.EnergyShield + aura.EnergyShield),
            ArmourMorePct = (100m + aura.ArmourMorePct) * (100m + EquipmentInput(Stat.ArmourPlusPctFinalFromSeismicCryBuff)) / 100m - 100m,
            EvasionMorePct = aura.EvasionMorePct,
            ExtraDefenceMorePct = EvaluateFortificationLocked(player, AreaTime(player), sources).Above20DefenceMorePct,
            CriticalStrikeChancePct = attackIncrease,
            SpellCriticalStrikeChancePct = spellIncrease,
            CriticalStrikeMultiplier = ActorScale.Saturate((long)bonus.CriticalStrikeMultiplier + sentinelCritMultiplier),
            SpellCriticalStrikeMultiplier = ActorScale.Saturate((long)bonus.SpellCriticalStrikeMultiplier + sentinelCritMultiplier),
            AttackSpeedPct = bonus.AttackSpeedPct + aura.AttackSpeedPct + extraAllySpeed + cat.AttackSpeedPct,
            BlockChance = bonus.BlockChance + ActiveHandStat(Stat.AdditionalBlockChancePctWhenInOffHand, ActiveOffHand),
            SpellBlockChance = bonus.SpellBlockChance + ActiveHandStat(Stat.UniqueSpellBlockPctWhenInOffHand, ActiveOffHand) + (activeWeapon.Shield
                ? auras.Where(a => a.EffectId == "TempestShield").Select(a => ScaledTempestShieldSpellBlockPct(player, a, sources)).DefaultIfEmpty(0).Max() : 0),
            MovementVelocityPct = bonus.MovementVelocityPct + aura.MovementVelocityPct + ShieldChargeMovementPct(player)
                + FlickerMovementPct(player) + BladestormBonuses(player).MoveIncreased
                + MasteryMechanics.ArmourMovementPenaltyPct(player, sources)
        };
        // Running utility flasks and Mageblood's permanent ones combined before one strongest-per-effect pass: the same
        // effect never counts twice.
        int MagebloodGet(uint k) => sources.GetValueOrDefault(k);
        var utilityStats = UtilityStats(player, MagebloodGet, level);
        bonus = ApplyItemUtilityFlaskBonuses(bonus, utilityStats);
        if (GameEvents.PoolBonuses.Any)
            foreach (var apply in GameEvents.PoolBonuses.For(player)) bonus = apply(player, bonus);
        // Set on pool builds as well as RecomputePoolsAndSpeed so new area entry activates Quartz phasing at spawn.
        bool wasPhasing = player.Phasing;
        player.Phasing = UtilityFlasks.Phasing(utilityStats);
        if (wasPhasing != player.Phasing) SkillDynamic.MarkChanged(player, SkillDynamicKey.Phasing);
        bool fixedCriticalMultiplier = EquipmentInput(Stat.CriticalStrikeMultiplierIs300) != 0;
        bool noExtraCriticalDamage = EquipmentInput(Stat.NoCriticalStrikeMultiplier) != 0
            || EquipmentInput(Stat.CriticalStrikeMultiplierIs100) != 0 || EquipmentInput(Stat.VirtualCriticalStrikesDealNoExtraDamage) != 0
            || utilityStats.Any(row => row.Stat == Stat.NoCriticalStrikeMultiplier && row.Value != 0);
        if (player.God)
            bonus = bonus with { Strength = bonus.Strength + 1000, Dexterity = bonus.Dexterity + 1000, Intelligence = bonus.Intelligence + 1000,
                Life = bonus.Life + 10_000, AttackSpeedPct = bonus.AttackSpeedPct + 1000 };
        // The overcapped-resistance flags' consumers (ResistanceOvercap), derived once per pool build from the final
        // raw inputs: the resistances after the Kitava penalty and the per-type maxima. Pools stores the derived
        // increases, so the pools, the panel and the spell consumers read them from one place and nothing counts them
        // twice. The bonus already includes Purity.
        var resistanceSources = new Dictionary<uint, int>(sources);
        foreach (var (key, value) in AuraCatalog.ResistanceStats(auras.Where(a => a.AffectsSelf), bonus.AuraEffectPct, SkillsFor(player), Stats))
            resistanceSources[key] = resistanceSources.GetValueOrDefault(key) + value;
        int mapTemporalChains = 0;
        var hexMap = MapModsOf(player);
        if (HasMapHexes(hexMap))
        {
            int Get(uint key) => resistanceSources.GetValueOrDefault(key);
            int allBefore = Get(Stat.BaseResistAllElementsPct);
            int fireBefore = Get(Stat.BaseFireDamageResistancePct);
            int coldBefore = Get(Stat.BaseColdDamageResistancePct);
            int lightningBefore = Get(Stat.BaseLightningDamageResistancePct);
            int actionBefore = Get(Stat.TemporalChainsActionSpeedPlusPctFinal);
            int curseEffect = utilityStats.Concat(player.FlaskGrounds.PlayerStats())
                .Where(row => row.Stat == Stat.CurseEffectOnSelfPlusPct).Sum(row => row.Value);
            AddMapHexStats(player, hexMap, new PlainStatMap(resistanceSources), auras, curseEffect, includeResistances: true);
            int all = Get(Stat.BaseResistAllElementsPct) - allBefore;
            bonus = bonus with
            {
                FireResistance = ActorScale.Saturate((long)bonus.FireResistance + all + Get(Stat.BaseFireDamageResistancePct) - fireBefore),
                ColdResistance = ActorScale.Saturate((long)bonus.ColdResistance + all + Get(Stat.BaseColdDamageResistancePct) - coldBefore),
                LightningResistance = ActorScale.Saturate((long)bonus.LightningResistance + all + Get(Stat.BaseLightningDamageResistancePct) - lightningBefore),
            };
            mapTemporalChains = Get(Stat.TemporalChainsActionSpeedPlusPctFinal) - actionBefore;
        }
        if (EquipmentInput(Stat.ModifiersToMaximumFireResistanceApplyToMaximumColdAndLightningResistance) != 0)
        {
            long flaskFireMax = utilityStats.Where(row => row.Stat == Stat.BaseMaximumFireDamageResistancePct).Sum(row => (long)row.Value);
            long fireMaximum = (long)EquipmentInput(Stat.BaseMaximumFireDamageResistancePct) + aura.FireMaxResistance + flaskFireMax;
            bonus = bonus with
            {
                ColdMaxResistance = ActorScale.Saturate(bonus.ColdMaxResistance + fireMaximum),
                LightningMaxResistance = ActorScale.Saturate(bonus.LightningMaxResistance + fireMaximum),
            };
        }
        if (EquipmentInput(Stat.ModifiersToFireResistanceAlsoApplyToColdLightningResistanceAtPctValue) is int fireShare and not 0)
        {
            long flaskFire = utilityStats.Where(row => row.Stat == Stat.BaseFireDamageResistancePct).Sum(row => (long)row.Value);
            long fireOnly = (long)resistanceSources.GetValueOrDefault(Stat.BaseFireDamageResistancePct)
                + resistanceSources.GetValueOrDefault(Stat.FireAndChaosDamageResistancePct)
                + flaskFire;
            // Dual-element modifiers already apply to their second element; share each only to the missing element.
            long toCold = (fireOnly + resistanceSources.GetValueOrDefault(Stat.FireAndLightningDamageResistancePct)) * fireShare / 100;
            long toLightning = (fireOnly + resistanceSources.GetValueOrDefault(Stat.FireAndColdDamageResistancePct)) * fireShare / 100;
            bonus = bonus with
            {
                ColdResistance = ActorScale.Saturate(bonus.ColdResistance + toCold),
                LightningResistance = ActorScale.Saturate(bonus.LightningResistance + toLightning),
            };
        }
        bonus = ApplyLoreweaveMaxResistanceBonus(bonus, sources);
        bonus = ResistanceOvercap.Applied(bonus, resistanceSources, ResistancePenalty(player), Stats);
        var classInfo = SkillsFor(player).ClassFor(player.Character.ClassRow);
        int areaAccuracy = map?.Get(Stat.MapPlayerAccuracyRatingPlusPctFinal) ?? 0;
        int weaponAccuracy = (int)RawAccuracy(Stat.GladiatorAccuracyRatingPlusPctFinalWhileWieldingSword);
        if (weaponAccuracy != 0 && !activeWeapon.Sword) weaponAccuracy = 0;
        // Deadeye's Avidity: "5% more Accuracy Rating per Frenzy Charge" (PassiveSkills AscendancyDeadeye10, Stats row
        // 20753; the charge count is already in the sources through WithCharges). The per-charge value
        // times the charges held is a more multiplier of the resolved rating, so it reaches every attack through
        // PlayerAccuracyModifiers -- read once here, once per pool build, not per hit.
        int chargeAccuracyMore = (int)Math.Clamp(RawAccuracy(Stat.DeadeyeAccuracyRatingPlusPctFinalPerFrenzyCharge)
            * sources.GetValueOrDefault(Stat.CurrentFrenzyCharges), int.MinValue, int.MaxValue);
        // The Reliquarian's Ahn's Might: "{0}% more Accuracy Rating while at maximum Frenzy Charges". The condition engine
        // (FoldPassiveConditions) keeps the id only while the condition holds, "count as at maximum" included; this
        // applies its value as another more multiplier, folded into the charge one (rounded down to a whole percent).
        if (RawAccuracy(Stat.ReliquarianAccuracyRatingPlusPctFinalWhileAtMaximumFrenzyCharges) is var maxFrenzyMore and not 0)
            chargeAccuracyMore = (int)Math.Clamp(
                (100L + chargeAccuracyMore) * Math.Max(0L, 100L + maxFrenzyMore) / 100 - 100, int.MinValue, int.MaxValue);
        int globalAccuracyMore = sources.GetValueOrDefault(Stat.AccuracyRatingIsDoubled) != 0 ? 50 : 0;
        int ResolveAccuracy(long basis, long increased) => PlayerAccuracyModifiers.Calculate(basis, increased,
            (int)RawAccuracy(PlayerAccuracyModifiers.BootsMore), blindLess: 0, areaMorePct: areaAccuracy,
            weaponMorePct: weaponAccuracy, chargeMorePct: chargeAccuracyMore, globalMorePct: globalAccuracyMore);
        var pools = CharacterStats.For(classInfo, level, bonus, ResolveAccuracy);
        long tribunalReservation = EquipmentInput(Stat.ManaReservationEfficiencyPlusPctPer250TotalAttributes)
            - 2L * EquipmentInput(Stat.ManaReservationEfficiencyMinus2PctPer250TotalAttributes);
        if (tribunalReservation != 0)
        {
            long attributes = (long)pools.Strength + pools.Dexterity + pools.Intelligence;
            int efficiency = ActorScale.Saturate(bonus.ManaReservationEfficiencyPct + attributes / 250 * tribunalReservation);
            bonus = bonus with { ManaReservationEfficiencyPct = efficiency };
            pools = pools with { ManaReservationEfficiencyPct = efficiency };
        }
        if (EquipmentInput(Stat.MaximumManaPlusPctPer2PctSpellBlockChance) is int manaPerBlock and not 0)
        {
            // Resolve capped spell block before mana contributes to reservation, armour and Energy Shield.
            ApplyBlock();
            long increase = (long)(pools.SpellBlockChance / 2) * manaPerBlock;
            bonus = bonus with { ManaPct = ActorScale.Saturate(bonus.ManaPct + increase) };
            pools = CharacterStats.For(classInfo, level, bonus, ResolveAccuracy);
        }
        // Life-derived defences use the completed maximum Life. Their flat grants cannot feed back into it.
        int itemReservationPercent = EquipmentStat(LifeReservation.ItemPercentStat);
        var reservedLife = LifeReservation.FromInputs((int)pools.Life, itemReservationPercent,
            pools.LifeReservationEfficiencyPct, player.Auras.Values, AdditionalLifeReservation(player));
        int perHundred = LifeReservation.EnergyShieldPerReservedStat is var reservedEsKey
            ? sources.GetValueOrDefault(reservedEsKey) : 0;
        int reservationEnergyShield = LifeReservation.EnergyShield(reservedLife.Reserved, perHundred);
        int perTen = EquipmentInput(Stat.ArmourPlusPer10UnreservedMaxMana);
        long unreservedArmour = perTen == 0 ? 0
            : Math.Max(0, (long)pools.Mana - ReservedManaFor(player, pools)) / 10 * perTen;
        int armourPer50ManaReserved = EquipmentInput(Stat.GainXPctArmourPer50ManaReserved);
        int armourPer100ManaReserved = EquipmentInput(Stat.GainXPctArmourPer100ManaReserved);
        int armourIncrease = armourPer50ManaReserved == 0 && armourPer100ManaReserved == 0 ? 0
            : ReservedManaArmourIncrease(ReservedManaFor(player, pools), armourPer50ManaReserved, armourPer100ManaReserved);
        int lifeArmourPct = EquipmentInput(Stat.MaximumLifePctToAddAsMaximumArmour);
        var (radiantArmourDelta, radiantEsDelta) = ReconcileRadiantFaithForPools(player, sources, pools);
        if (reservationEnergyShield != 0 || armourIncrease != 0 || unreservedArmour != 0 || lifeArmourPct != 0
            || radiantArmourDelta != 0 || radiantEsDelta != 0)
        {
            bonus = bonus with
            {
                Armour = bonus.Armour + unreservedArmour + radiantArmourDelta + pools.Life * (decimal)lifeArmourPct / 100m,
                EnergyShield = ActorScale.Saturate((long)bonus.EnergyShield + reservationEnergyShield + radiantEsDelta),
                ArmourPct = ActorScale.Saturate((long)bonus.ArmourPct + armourIncrease),
            };
            pools = CharacterStats.For(classInfo, level, bonus, ResolveAccuracy);
        }
        int attributeCritical = AttributeCriticalIncrease(pools,
            EquipmentInput(Stat.IncreaseCritChanceByLowestOfStrOrInt),
            EquipmentInput(Stat.CriticalStrikeChancePlusPctWithAtLeast200Int));
        long spellCriticalPerLife = MaximumPoolItemSources.Amount(EquipmentInput(MaximumPoolItemSources.SpellCriticalPerLife), pools.Life);
        int criticalPerAccuracy = EquipmentInput(Stat.AttackCriticalStrikeChancePlusPctPer200AccuracyRating);
        pools = pools with
        {
            MapTemporalChainsActionSpeedPct = mapTemporalChains,
            ArmourPctPer50ReservedMana = armourPer50ManaReserved,
            ArmourPctPer100ReservedMana = armourPer100ManaReserved,
            ArmourPctFromReservedMana = armourIncrease,
            CriticalStrikeChancePct = pools.CriticalStrikeChancePct + attributeCritical
                + (long)criticalPerAccuracy * (Math.Max(0, pools.Accuracy) / 200),
            SpellCriticalStrikeChancePct = pools.SpellCriticalStrikeChancePct + attributeCritical + spellCriticalPerLife,
        };
        player.PlayerLifeCap = reservedLife.Unreserved;
        // The pure base critical stats (/set_stat too) sit outside the passive increases: the weapon override replaces
        // the armed main hand's base and the unarmed base replaces the empty one, before the global increases.
        pools = pools with
        {
            AttackBlockLucky = pools.AttackBlockLucky || player.ForceAttackBlockLucky,
            SpellBlockLucky = pools.SpellBlockLucky || player.ForceSpellBlockLucky,
            SpellSuppressionLucky = pools.SpellSuppressionLucky || player.ForceSpellSuppressionLucky,
            SpellSuppressionUnlucky = pools.SpellSuppressionUnlucky || player.ForceSpellSuppressionUnlucky,
            // WeaponTypes.dat gives the main hand's base critical chance (permyriad, e.g. 830 = 8.30%); unarmed is 0.
            // A pure base stat takes its place before the global increases: the weapon override (Slayer Overwhelm,
            // Blind Prophet's Sightless) replaces the armed weapon's base, already with its local mods, and unarmed
            // melee uses its own Behemoth base. Neither base is a spell value; the spell route stays on SpellCriticalStrike.
            AttackCriticalStrikeChance = DisplayedCriticalChance(player,
                RawCritical(Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance) != 0 ? RawCritical(Stat.OverrideMainHandCriticalStrikeChancePctFromCriticalLink)
                    : AttackBaseCriticalStrike.Chance(!activeWeapon.Unarmed, activeWeapon.Critical,
                        pools.CriticalStrikeChancePct + JewelRound5AttackCriticalChanceBonusPct(sources, AttackHand.Main), RawCritical,
                        skill: null, meleeMore: SecondSightCriticalMore(player, sources, activeWeapon.Unarmed || activeWeapon.Melee)),
                RawCritical),
            SpellCriticalStrikeChance = DisplayedCriticalChance(player, SpellCriticalStrike.Chance(
                DamageModel.BaseSpellCriticalStrikeChancePerMyriad, RawCritical,
                playerIncrease: pools.SpellCriticalStrikeChancePct), RawCritical)
        };
        ApplyBlock();
        void ApplyBlock()
        {
            // Only the active usable shield contributes. The alternate set and unmet requirements cannot grant block.
            int localShieldBlock = 0, shieldBlock = 0;
            if (EquipmentInput(Stat.MinionsGetShieldStatsInsteadOfYou) == 0
                && ActiveOffHand(player) is { Type.Class: "Shield" } shield)
            {
                localShieldBlock = ItemModStats.ShieldBlock(ItemsFor(player), shield.Item, shield.Type);
                shieldBlock = EquipmentInput(Stat.BlockChanceFromEquippedShieldIsPct) is > 0 and var replacement
                    ? replacement : localShieldBlock;
            }
            // The Shield Mastery's "+1% Chance to Block Attack Damage per 5% Chance to Block on Equipped Shield".
            int bastionAttackStat = EquipmentInput(Stat.YouAndAlliesAdditionalBlockPctIfHaveAttackedRecently);
            int bastionSpellStat = EquipmentInput(Stat.YouAndAlliesAdditionalSpellBlockPctIfCastSpellRecently);
            conditional.HasBastionBlock = bastionAttackStat != 0 || bastionSpellStat != 0;
            int bastionAttackBlock = conditional.AppliedBastionAttackedRecently ? bastionAttackStat : 0;
            int bastionSpellBlock = conditional.AppliedBastionCastSpellRecently ? bastionSpellStat : 0;
            int rawAttack = pools.BlockChanceUncapped + shieldBlock + bastionAttackBlock
                + Math.Max(0, localShieldBlock) / 5 * EquipmentStat(Stat.ChanceToBlockAttackDamagePer5PctChanceToBlockOnEquippedShieldPlusPct);
            int tribunalBlock = 0;
            if (player.ReceivedAuras.Count > 0)
                foreach (var received in player.ReceivedAuras.Values)
                    if (received.EffectId == AuraCatalog.TribunalAlly && received.SkillStats is { } stats)
                        foreach (var (key, value) in stats)
                            if (key == Stat.AdditionalBlockPct) tribunalBlock = Math.Max(tribunalBlock, value);
            foreach (var sentinel in minionAuras)
                if (sentinel.EffectId == AuraCatalog.TribunalAlly)
                    foreach (var (key, value) in sentinel.Stats)
                        if (key == Stat.AdditionalBlockPct) tribunalBlock = Math.Max(tribunalBlock, value);
            rawAttack += tribunalBlock;
            pools = ResolveBlock(pools, shieldBlock, rawAttack,
                bonus.BlockChanceInc + (double)(map?.Get(Stat.MapPlayersBlockChancePlusPct) ?? 0),
                bonus.BlockChanceMore,
                activeWeapon.Staff && ManaStaffAura(player) is { } staff ? ManaStaffGrants(staff).Block : null,
                EquipmentInput(Stat.MaxChanceToBlockAttacksIfNotBlockedRecently) > 0,
                EquipmentInput(Stat.SpellBlockIsMaximumIfNotBlockedRecently) > 0, bastionSpellBlock,
                sources.GetValueOrDefault(Stat.DisplayBulwarkLinkOverridesAttackBlockAndMaximumAttackBlock) != 0
                    ? (sources.GetValueOrDefault(Stat.OverrideAttackBlockPctFromBulwarkLink),
                        sources.GetValueOrDefault(Stat.OverrideMaximumAttackBlockPctFromBulwarkLink)) : null);
            if (EquipmentInput(Stat.NeverBlock) != 0)
                pools = pools with { BlockChance = 0, SpellBlockChance = 0 };
        }
        if (EquipmentInput(Stat.CriticalStrikeMultiplierPlusPer1PctBlockChance) is int perBlock and not 0)
        {
            long multiplier = (long)perBlock * pools.BlockChance;
            pools = pools with
            {
                CriticalStrikeMultiplier = ActorScale.Saturate(pools.CriticalStrikeMultiplier + multiplier),
                SpellCriticalStrikeMultiplier = ActorScale.Saturate(pools.SpellCriticalStrikeMultiplier + multiplier),
            };
        }
        pools = pools with
        {
            CriticalStrikeMultiplier = CriticalHitMultiplier(pools.CriticalStrikeMultiplier, noExtraCriticalDamage, fixedCriticalMultiplier),
            SpellCriticalStrikeMultiplier = CriticalHitMultiplier(pools.SpellCriticalStrikeMultiplier, noExtraCriticalDamage, fixedCriticalMultiplier),
        };
        if (EquipmentInput(Stat.ArmourAndEvasionRatingPlusPer1PctAttackBlockChance) is int defencePerBlock and not 0
            && pools.BlockChance > 0)
        {
            long flat = (long)defencePerBlock * pools.BlockChance;
            var blockDerivedDefences = CharacterStats.For(classInfo, level, bonus with
            {
                Armour = bonus.Armour + flat,
                Evasion = bonus.Evasion + flat,
            }, ResolveAccuracy);
            pools = pools with
            {
                Armour = blockDerivedDefences.Armour,
                ArmourWhileMoving = blockDerivedDefences.ArmourWhileMoving,
                Evasion = blockDerivedDefences.Evasion,
                EvasionWhileMoving = blockDerivedDefences.EvasionWhileMoving,
            };
        }
        if ((!bonus.NoEnergyShield || bonus.EnergyShieldAdditiveModifiersInsteadApplyToWard) && pools.SpellBlockChance > 0
            && EquipmentInput(Stat.MaximumEnergyShieldIncreasedBySpellBlockChance) != 0)
        {
            // Vile Bastion uses the final capped spell block chance as increased maximum Energy Shield.
            // Reuse the ordinary shield calculation so the increase joins each local and global source once.
            var shieldPools = CharacterStats.For(classInfo, level, bonus with
            {
                EnergyShieldPct = ActorScale.Saturate((long)bonus.EnergyShieldPct + pools.SpellBlockChance),
            }, ResolveAccuracy);
            pools = pools with
            {
                EnergyShield = shieldPools.EnergyShield,
                EnergyShieldPct = shieldPools.EnergyShieldPct,
                Ward = shieldPools.Ward,
                SpellBlockEnergyShieldIncrease = pools.SpellBlockChance,
            };
        }
        if (map?.Get(Stat.MapPlayersArmourPlusPctFinal) is int armourMore and not 0)
        {
            int ScaleArmour(int value) => ActorScale.Saturate((value * Math.Max(0, 100L + armourMore) + 50) / 100);
            pools = pools with
            {
                Armour = ScaleArmour(pools.Armour),
                ArmourWhileMoving = pools.ArmourWhileMoving is int moving ? ScaleArmour(moving) : null,
            };
        }
        player.AppliedAdrenaline = player.WardBreak.Adrenaline(AreaTime(player));
        ConfigureFortificationRecovery(player, pools.Life, sources);
        int lifeAsEnergyShield = ActorScale.Saturate((long)EquipmentInput(Stat.MaximumLifePctToAddAsMaximumEnergyShield)
            + (EquipmentInput(Stat.KeystoneCorruptedDefences) != 0 ? 15 : 0));
        bool lifeIsOne = bonus.ChaosInoculation || EquipmentInput(Stat.MaximumLifeIsOne) != 0;
        pools = pools with { EnergyShield = bonus.NoEnergyShield ? 0u : IncomingResourceDefences.MaximumFromBases(
            pools.EnergyShield, pools.BaseLife, pools.NoMana ? 0 : pools.BaseMana,
            pools.LifePct, pools.ManaPct, pools.EnergyShieldPct,
            pools.LifeMoreFactor, pools.ManaMoreFactor,
            lifeAsEnergyShield, EquipmentInput(Stat.ManaPctToAddAsEnergyShield),
            lifeIsOne: lifeIsOne, lifeAlreadyConverted: bonus.LifeToEnergyShieldPct > 0) };
        if (map?.Get(Stat.MapPlayerGlobalDefencesPlusPct) is int defences and not 0)
        {
            long percent = Math.Max(0, 100L + defences);
            long Scale(long value) => (value * percent + 50) / 100;
            pools = pools with
            {
                Armour = ActorScale.Saturate(Scale(pools.Armour)),
                ArmourWhileMoving = pools.ArmourWhileMoving is int movingArmour ? ActorScale.Saturate(Scale(movingArmour)) : null,
                Evasion = ActorScale.Saturate(Scale(pools.Evasion)),
                EvasionWhileMoving = pools.EvasionWhileMoving is int moving ? ActorScale.Saturate(Scale(moving)) : null,
                EnergyShield = (uint)Math.Min(uint.MaxValue, Scale(pools.EnergyShield)),
                Ward = (uint)Math.Min(uint.MaxValue, Scale(pools.Ward)),
            };
        }
        int shieldEqualsLife = EquipmentInput(Stat.MaximumEnergyShieldIsXPctOfMaximumLife);
        // The native maximum-ES calculation (3.29.3c 0x142531880) returns the Life-based value from its own branch,
        // and zero under Chaos Inoculation or maximum_life_is_one.
        if (!bonus.NoEnergyShield && shieldEqualsLife > 0)
            pools = pools with
            {
                EnergyShield = lifeIsOne
                    ? 0u
                    : (uint)Math.Min(int.MaxValue, (long)pools.Life * shieldEqualsLife / 100),
            };
        else if (sources.GetValueOrDefault(Stat.StormBladeEnergyShieldPlusPctFinal) is int bladeShield and not 0)
            pools = pools with { EnergyShield = (uint)Math.Min(uint.MaxValue,
                pools.EnergyShield * Math.Max(0, 100L + bladeShield) / 100) };
        if (EquipmentInput(Stat.KeystoneMedvedsExchange) != 0)
            pools = pools with { Ward = (uint)(pools.Ward * 60L / 100) };
        bool defencesAreZero = EquipmentInput(Stat.DefencesAreZero) != 0;
        if (defencesAreZero)
            pools = pools with
            {
                Armour = 0, ArmourWhileMoving = null,
                Evasion = 0, EvasionWhileMoving = null,
                EnergyShield = 0, Ward = 0,
            };
        // Evasion is final here, including area modifiers and effects that remove defences.
        int movementStep = EquipmentInput(Stat.MovementVelocityPlus1PctPerXEvasionRating);
        long evasionSpeed = movementStep > 0 ? Math.Min(75, pools.Evasion / movementStep) : 0;
        evasionSpeed += Math.Min(25L, (long)(pools.Evasion / 1800)
            * EquipmentInput(Stat.MovementVelocityPlusXPctPer1800EvasionRatingUpTo25Pct));
        if (evasionSpeed != 0)
            pools = pools with { MovementVelocityPct = ActorScale.Saturate(pools.MovementVelocityPct + evasionSpeed) };
        // Final movement modifiers (a trial dart's labyrinth_arrow_movement_speed_+%_final): movement_velocity_+% is the
        // whole speed the client walks and the panel shows, so (1 + increased) × (1 + final) − 1 (the original under the
        // darts: +19% became −52%).
        // Every such stat multiplies (a tether's tethered_movement_speed_+%_final, Bear Trap's
        // bear_trap_movement_speed_+%_final, Toxic Rain's vines'); no_movement_speed (Bear Trap's beartrap_debuff) stops it.
        void ApplyFinalMovement(int percent)
        {
            if (percent != 0)
                pools = pools with { MovementVelocityPct = ActorScale.Saturate(
                    (long)Math.Round((100.0 + pools.MovementVelocityPct) * Math.Max(0L, 100L + percent) / 100) - 100) };
        }
        foreach (uint finalKey in BuffRows.FinalMovementKeys)
            ApplyFinalMovement(sources.GetValueOrDefault(finalKey));
        ApplyFinalMovement(sources.GetValueOrDefault(Stat.MovementVelocityPlusPctFinalFromSupporterMapMod));
        if (player.ProjectileRuntime is { HostileSnareMovementFactor: < 1 and var tethers })
            pools = pools with { MovementVelocityPct = (int)Math.Round((100.0 + pools.MovementVelocityPct) * tethers) - 100 };
        int fixedMovement = EquipmentInput(Stat.MovementSpeedIsPctOfBase);
        if (fixedMovement > 0)
            pools = pools with { MovementVelocityPct = fixedMovement - 100 };
        if (player.Links.Count > 0 || player.Links.Incoming is not null)
        {
            RecordPreLinkMovementVelocityPct(player, pools.MovementVelocityPct);
            if (player.Links.Count > 0)
            {
                int linkedMove = LinkedPartyMovementVelocityPct(player, sources, pools.MovementVelocityPct);
                if (linkedMove != pools.MovementVelocityPct)
                    pools = pools with { MovementVelocityPct = linkedMove };
            }
        }
        else
            ClearPreLinkMovementVelocityPct(player);
        if (Stat.NoMovementSpeed is var stopKey && sources.GetValueOrDefault(stopKey) > 0)
            pools = pools with { MovementVelocityPct = -100 };
        // "Movement Speed cannot be modified to below Base Value" (PoB CalcDefence: max(mod, 1)). The client bounds
        // movement_velocity_+% below by 0 instead of -100 from the same raw flag (0x142523780).
        if (EquipmentInput(Stat.MovementSpeedCannotBeReducedBelowBase) != 0)
            pools = pools with { MovementVelocityPct = Math.Max(0, pools.MovementVelocityPct) };
        player.Ward.SetMaximum(player.PlayerLife > 0 ? pools.Ward : 0);
        return pools with
        {
            IgnoreAttributeRequirements = ignoreAttributeRequirements,
            FixedMovementVelocity = fixedMovement > 0,
            EvasionBasedOnWard = !defencesAreZero && EquipmentInput(Stat.KeystoneVoranasAdaption) != 0,
            ImpalesNearbyEnemies = EquipmentInput(Stat.KeystoneImpale) != 0,
            HalveColdAndLightningResistance = EquipmentInput(Stat.KeystoneTemperedByWar) != 0,
            FixedElementalResistances = (ResistanceOvercap.Fixed(sources, Stat.FireDamageResistanceIsPct),
                ResistanceOvercap.Fixed(sources, Stat.ColdDamageResistanceIsPct),
                ResistanceOvercap.Fixed(sources, Stat.LightningDamageResistanceIsPct)),
            ZeroElementalResistance = EquipmentInput(Stat.ZeroElementalResistance) != 0,
            ZeroChaosResistance = EquipmentInput(Stat.ZeroChaosResistance) != 0,
            ResistanceModifiers = ResistanceOvercap.Modifiers(resistanceSources),
            IgnoreLightningResistance = EquipmentInput(Stat.LightningResistanceDoesNotApplyToLightingDamage) != 0,
            ImmuneToAllyBuffAuras = EquipmentInput(Stat.ImmuneToAllyBuffAuras) != 0,
            BuffAurasDoNotReachAllies = EquipmentInput(Stat.BuffAurasDontAffectAllies) != 0,
            ChaosResistancePerLightningResistance = EquipmentInput(Stat.ChaosDamageResistancePctPer1PctLightningResistance),
            AccuracyAreaMorePct = areaAccuracy,
            AccuracyWeaponMorePct = weaponAccuracy,
            AccuracyChargeMorePct = chargeAccuracyMore,
            AccuracyGlobalMorePct = globalAccuracyMore,
            FortificationRevision = FortificationOf(player).Revision,
            AttackerSlowPct = EquipmentInput(AttackerSlow), EnemyRegenerationOnHitPct = EquipmentInput(EnemyRegenerationOnHit),
            RecentlyHitEnemyEvasionPct = EquipmentInput(Stat.EnemyEvasionPlusPctIfYouHaveHitThemRecently),
            VsBlindedCriticalPct = EquipmentInput(VsBlindedCriticalStat),
            VsPoisonedCriticalPct = EquipmentInput(Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies),
            ChillsUnchilledEnemiesOnBleed = EquipmentInput(Stat.NonChilledEnemiesYouBleedAreChilled) != 0,
            WhileMovingStats = WhileMovingInputs.Any(n => EquipmentInput(n) != 0),
        };
    }

    static void ApplyDamageTakenKeystoneStats(Dictionary<uint, int> sources)
    {
        void Add(uint stat, int value) => sources[stat] = ActorScale.Saturate((long)sources.GetValueOrDefault(stat) + value);
        if (sources.GetValueOrDefault(Stat.KeystoneDivineFlesh) != 0)
        {
            sources[IncomingResourceDefences.BypassStat] = 100;
            Add(Stat.FireDamageTakenPctAsChaos, 50);
            Add(Stat.ColdDamageTakenPctAsChaos, 50);
            Add(Stat.LightningDamageTakenPctAsChaos, 50);
            Add(Stat.FireDamageOverTimePctTakenAsChaos, 50);
            Add(Stat.ColdDamageOverTimePctTakenAsChaos, 50);
            Add(Stat.LightningDamageOverTimePctTakenAsChaos, 50);
            Add(Stat.BaseMaximumChaosDamageResistancePct, 5);
        }
        if (sources.GetValueOrDefault(Stat.KeystoneTemperedByWar) != 0)
        {
            Add(Stat.ColdDamageTakenPctAsFire, 50);
            Add(Stat.LightningDamageTakenPctAsFire, 50);
            Add(Stat.ColdDamageOverTimePctTakenAsFire, 50);
            Add(Stat.LightningDamageOverTimePctTakenAsFire, 50);
        }
    }

    static (int Attack, int Spell) EquipmentBlockChances(IReadOnlyDictionary<uint, int> stats, WeaponProfile weapons)
    {
        int Get(uint k) => stats.GetValueOrDefault(k);
        int blockWhileDualOrShield = weapons is { Shield: true } or { DualWield: true } ? Get(Stat.DualWieldOrShieldBlockPct) : 0;
        int shieldBlock = weapons.Shield ? Get(Stat.ShieldBlockPct) + Get(Stat.BlockChancePctWhileHoldingShield) : 0;
        int staffBlock = weapons.Staff ? Get(Stat.StaffBlockPct) + Get(Stat.AdditionalStaffBlockPct) : 0;
        // 20 is the inherent dual-wield block chance (PoB Misc.lua); the Dual Wielding Mastery can remove it.
        bool doubleDualWield = Get(Stat.DualWieldInherentBonusesAreDoubled) != 0;
        int dualBlock = weapons.DualWield
            ? Get(Stat.BlockWhileDualWieldingPct) + (weapons.DualClaws ? Get(Stat.BlockWhileDualWieldingClawsPct) : 0)
                + (Get(Stat.NoInherentChanceToBlockWhileDualWielding) != 0 ? 0 : doubleDualWield ? 40 : 20)
            : 0;
        int bowBlock = weapons.Bow ? Get(Stat.WithBowAdditionalBlockPct) : 0;
        // Spell block has the matching weapon-specific stats; the staff-or-shield stat is shared.
        int staffOrShieldSpell = weapons is { Staff: true } or { Shield: true } ? Get(Stat.SpellBlockChancePctWhileHoldingStaffOrShield) : 0;
        int shieldSpellBlock = weapons.Shield ? Get(Stat.ShieldSpellBlockPct) + Get(Stat.BlockSpellsChancePctWhileHoldingShield) : 0;
        int staffSpellBlock = weapons.Staff ? Get(Stat.SpellBlockWithStaffPct) : 0;
        int dualSpellBlock = weapons.DualWield ? Get(Stat.SpellBlockWhileDualWieldingPct) : 0;
        int bowSpellBlock = weapons.Bow ? Get(Stat.SpellBlockWithBowPct) : 0;
        return (Get(Stat.AdditionalBlockPct) + Get(Stat.AttackBlockPct) + Get(Stat.MonsterBaseBlockPct)
                + blockWhileDualOrShield + shieldBlock + staffBlock + dualBlock + bowBlock,
            Get(Stat.BaseSpellBlockPct) + Get(Stat.AdditionalSpellBlockPct) + staffOrShieldSpell
                + shieldSpellBlock + staffSpellBlock + dualSpellBlock + bowSpellBlock);
    }

    // What the allocated passives add to the pools: attributes (base_* and additional_*, all attributes and the pairs),
    // flat and increased life, mana and accuracy, flat and increased armour and evasion, energy shield and melee physical
    // damage, the base resistances (base_resist_all_elements_% applies to fire, cold and lightning), the shield-specific
    // block nodes when a shield is equipped, critical strike chance and multiplier, and reservation efficiency and aura
    // effect.

    public static CharacterStats.Bonus PassiveBonus(Dictionary<uint, int> stats, WeaponProfile weapons,
        AttributeModifiers attributes, bool blockedRecently = false)
    {
        int Get(uint k) => stats.GetValueOrDefault(k);
        int allRes = Get(Stat.BaseResistAllElementsPct);
        // "X% increased maximum Life, Mana and Global Energy Shield" is one increase on each of the three pools
        // (PoB ModParser.lua:427 lists Life, Mana and EnergyShield for that one phrase).
        int allPoolsPct = Get(Stat.MaximumLifeManaAndEnergyShieldPlusPct);
        // "+X% to Elemental Resistances while holding a Shield": despite the stat's "+%" name it is a flat
        // resistance, as PoB's parse of the tree node shows (ModCache.lua:651, ElementalResist BASE 15 under the
        // UsingShield condition), so it joins the three elemental resistances and not chaos.
        int shieldElementalRes = weapons.Shield ? Get(Stat.ResistAllElementsPlusPctWhileHoldingShield) : 0;
        // The item tables also spell resistances without the base_ prefix (The Annihilating Light's -70% elemental,
        // the Cowl uniques' reduced single resistances); both spellings are the same character stat.
        // The game's block stats are conditional on the equipped weapons:
        // - dual_wield_or_shield_block_%: dual wielding or a shield;
        // - block_while_dual_wielding_% / _claws: dual wielding (the latter with two claws);
        // - staff_block_% / additional_staff_block_%: a staff;
        // - shield_block_% / block_chance_%_while_holding_shield: a shield.
        var block = EquipmentBlockChances(stats, weapons);
        // Attack speed passives, conditional on the equipped weapon shape as in PoB's ModFlags: generic, melee,
        // one-/two-handed melee, all one-handed, the weapon families, shields and dual wielding. Minion, totem and
        // timed/conditional stats are not player attack speed here.
        int attackSpeed = AttackSpeedIncrease(weapons, Get);
        // PoB Misc.lua: 10% more attack speed while dual wielding; unarmed attacks count as dual wielding.
        // ItemWeaponStats already applies the weapon's local speed to its duration, before character increases.
        // The Claw Mastery doubles it while wielding two claws.
        int attackSpeedMore = InherentAttackSpeedMore(weapons, Get);
        // Unconditional critical strike chance and multiplier passives: generic, attack/melee/weapon-shape and spell.
        // Timed or enemy-state conditions are not modelled.
        long criticalChance = AttackBaseCriticalStrike.IncreasedSum(weapons, name => Get(name));
        long spellCriticalChance = SpellCriticalIncrease(weapons, Get);
        int criticalMultiplier = ActorScale.Saturate(AttackCriticalMultiplierBonus(weapons, Get));
        int spellCriticalMultiplier = ActorScale.Saturate(SpellCriticalMultiplierBonus(weapons, Get));
        // Overwhelm's per-nearby-enemy multiplier joins the generic one (client 0x14276e1f0), for attacks, spells and
        // secondary hits (GlobalCriticalMultiplierBonus already includes it for spells and secondary hits).
        criticalMultiplier += (int)Slayer.CritMultiplierFromNearby(Get);
        // Accuracy passives: generic flat and increased, the weapon-specific flat and increased stats, and the Accuracy
        // Mastery's conversions, plus its two target-conditional "more" effects (below; TargetAccuracy applies them to
        // the hit's own target at the roll). Other conditional accuracy stays unmodelled. Unarmed attacks count as dual
        // wielding, as they do for attack speed.
        long accuracyFlat = AccuracyRating.Flat(weapons, name => Get(name));
        long accuracyPct = AccuracyRating.Increased(weapons, name => Get(name));
        // The Accuracy Mastery's two target-conditional effects (11-skills.md panels): final "more" accuracy for a hit's
        // own target, which TargetAccuracy applies at the roll. Kept out of the additive pools, so the panel and
        // /accuracy keep showing only the unconditional rating and never claim a target condition statically.
        int accuracyMoreVsUnique = Get(Stat.AccuracyRatingPlusPctFinalVsUniqueEnemiesFromMastery);
        int accuracyMoreCloseRange = Get(Stat.AccuracyRatingPlusPctFinalVsEnemiesInCloseRangeFromMastery);
        int allMax = Get(Stat.AdditionalMaximumAllResistancesPct), allElemMax = Get(Stat.AdditionalMaximumAllElementalResistancesPct);
        // The pair-resistance stats: one input adds to both named elements (Cold and Lightning is Sea Legs').
        int pairRes = Get(ResistanceOvercap.ColdAndLightningResistance);
        int fireColdRes = Get(Stat.FireAndColdDamageResistancePct);
        int fireLightningRes = Get(Stat.FireAndLightningDamageResistancePct);
        // The three chaos pairs follow the same rule: each adds to both named resistances.
        int fireChaosRes = Get(Stat.FireAndChaosDamageResistancePct);
        int coldChaosRes = Get(Stat.ColdAndChaosDamageResistancePct);
        int lightningChaosRes = Get(Stat.LightningAndChaosDamageResistancePct);
        // Reservation efficiency: generic efficiency applies to both pools; the mana/life-specific stats only to theirs.
        // Aura effect is the generic non-curse/aura effect; the Reservation mastery's self-aura effect is included.
        long reservationEfficiency = (long)Get(Stat.BaseReservationEfficiencyPlusPct) + Get(Stat.ReservationEfficiencyPlusPct)
            - 2L * Get(Stat.ReservationEfficiencyMinus2PctPer1);
        int manaReservation = ActorScale.Saturate(reservationEfficiency + Get(Stat.BaseManaReservationEfficiencyPlusPct)
            + Get(Stat.ManaReservationEfficiencyPlusPct) - 2L * Get(Stat.ManaReservationEfficiencyMinus2PctPer1));
        int lifeReservation = ActorScale.Saturate(reservationEfficiency + Get(Stat.BaseLifeReservationEfficiencyPlusPct)
            + Get(Stat.LifeReservationEfficiencyPlusPct));
        // Absolution's increase counts while the player has a linked target, as the client's 0x142829960 adds it.
        int auraEffect = Get(Stat.NonCurseAuraEffectPlusPct) + Get(Stat.AuraEffectPlusPct)
            + Get(Stat.AuraEffectOnSelfFromYourSkillsPlusPct)
            + (Get(Stat.NumberOfActiveLinks) > 0 ? Get(Stat.NonCurseAuraEffectPlusPctWhileLinked) : 0);
        int auraArea = Get(Stat.BaseAuraAreaOfEffectPlusPct);
        // Defences: the tree's flat armour/evasion and their increased modifiers. "Defences" and the combined armour and
        // evasion increase apply to both ratings, as in PoB's calcLib.mod.
        int globalDefencesPct = Get(Stat.GlobalDefencesPlusPct) + Get(Stat.CombinedGlobalDefencesPlusPct);
        int defencesPct = globalDefencesPct
            + Get(Stat.EvasionAndPhysicalDamageReductionRatingPlusPct)
            + Get(Stat.CombinedArmourAndEvasionRatingPlusPct);
        int armourPct = Get(Stat.PhysicalDamageReductionRatingPlusPct) + defencesPct;
        int evasionPct = Get(Stat.EvasionRatingPlusPct) + defencesPct;
        // "+X to Armour and Evasion Rating" (the Vanguard Belt implicit, the bench and Jun belt crafts) is one stat that
        // adds X to each rating.
        long armourAndEvasion = Get(Stat.BasePhysicalDamageReductionAndEvasionRating);
        long attackBlockLuck = PlayerHitMitigation.BlockLuck(Get, spell: false, blockedRecently);
        long spellBlockLuck = PlayerHitMitigation.BlockLuck(Get, spell: true, blockedRecently);
        decimal lifeMorePct = Get(Stat.LifeMasteryCountMaximumLifePlusPctFinal);
        int reservedBloodLifeMore = Get(Stat.UniqueJewelReservedBloodMaximumLifePlusPctFinal);
        lifeMorePct = (100m + lifeMorePct) * (100m + reservedBloodLifeMore) / 100m - 100m;
        if (Get(Stat.KeystoneBloodMagic) != 0)
            lifeMorePct = (100m + lifeMorePct) * (100m + BloodMagic.LifeMorePct) / 100m - 100m;
        if (Get(Stat.KeystoneAbyssMurderous) != 0)
            lifeMorePct = (100m + lifeMorePct) * 80m / 100m - 100m;
        lifeMorePct = DissolutionOfTheFlesh.CombineLifeMorePct(lifeMorePct,
            Get(Stat.UniqueJewelReservedBloodMaximumLifePlusPctFinal));
        int abyssalJewels = Math.Max(0, Get(Stat.NumberOfAbyssJewels));
        int lifePct = ActorScale.Saturate((long)Get(Stat.MaximumLifePlusPct) + allPoolsPct
            + (long)Get(Stat.MaximumLifePlusPctPerAbyssalJewelAffectingYou) * abyssalJewels);
        int manaPct = ActorScale.Saturate((long)Get(Stat.MaximumManaPlusPct) + allPoolsPct
            + (long)Get(Stat.MaximumManaPlusPctPerAbyssalJewelAffectingYou) * abyssalJewels);
        return new CharacterStats.Bonus(
            Attributes: attributes, Ward: Get(Stat.BaseWard), WardPct: Get(Stat.WardPlusPct) + globalDefencesPct,
            Life: Get(Stat.BaseMaximumLife), LifePct: lifePct, Mana: Get(Stat.BaseMaximumMana), ManaPct: manaPct,
            LifeMorePct: lifeMorePct,
            ManaPerFourStrength: Get(StrengthMana.PerFourStrength),
            LifePerLevel: Get(LifeManaPoolSources.LifePerLevel), ManaPerLevel: Get(LifeManaPoolSources.ManaPerLevel),
            ManaPerTwoIntelligence: Get(LifeManaPoolSources.ManaPerTwoIntelligence),
            LifePerTenDexterity: Get(LifeManaPoolSources.LifePerTenDexterity),
            LifePerTenIntelligence: Get(LifeManaPoolSources.LifePerTenIntelligence),
            LifePerFourDexterity: Get(LifeManaPoolSources.LifePerFourDexterity),
            LifePerTwoIntelligence: Get(LifeManaPoolSources.LifePerTwoIntelligence),
            NoLifeFromStrength: Get(InherentAttributeBonuses.NoLifeFromStrength) != 0,
            NoManaFromIntelligence: Get(InherentAttributeBonuses.NoManaFromIntelligence) != 0,
            NoStrengthBonuses: Get(Stat.KeystoneSupremeProdigy) != 0 || Get(InherentAttributeBonuses.NoStrengthBonuses) != 0,
            NoDexterityBonuses: Get(Stat.KeystoneSupremeProdigy) != 0 || Get(InherentAttributeBonuses.NoDexterityBonuses) != 0,
            NoIntelligenceBonuses: Get(Stat.KeystoneSupremeProdigy) != 0 || Get(InherentAttributeBonuses.NoIntelligenceBonuses) != 0,
            // Magebane: "Dexterity provides no inherent bonus to Evasion Rating; +1% Chance to Suppress Spell Damage
            // per 15 Dexterity" (poewiki /wiki/Magebane).
            NoDexterityEvasion: Get(Stat.KeystoneMagebane) != 0
                || Get(Stat.GainNoInherentEvasionRatingPlusPctFromDexterity) != 0,
            SpellSuppressionPerFifteenDexterity: Get(Stat.KeystoneMagebane) != 0 ? 1 : 0,
            Armour: Get(Stat.BasePhysicalDamageReductionRating) + armourAndEvasion, ArmourPct: armourPct,
            Evasion: Get(Stat.BaseEvasionRating) + armourAndEvasion, EvasionPct: evasionPct,
            EvasionWhileMovingPct: Get(Stat.EvasionRatingPlusPctWhileMoving),
            EvasionPctPerTenIntelligence: Get(AttributeDefenceSources.EvasionPerTenIntelligence)
                + Get(AttributeDefenceSources.MasteryEvasionPerTenIntelligence),
            SharedDefencesPct: defencesPct, IronReflexes: Get(Stat.KeystoneIronReflexes) != 0,
            MentalConditioning: Get(PowerOfPurpose.RawFlag) != 0,
            ChaosInoculation: Get(Stat.KeystoneChaosInoculation) != 0,
            // Blood Magic (the tree keystone and every item mod grant keystone_blood_magic): "Removes all mana. 10% more
            // maximum Life" (ReminderTextKeystoneBloodMagic). no_mana/base_no_mana ("Removes all Mana") remove it too.
            NoMana: Get(Stat.KeystoneBloodMagic) != 0 || Get(Stat.NoMana) != 0 || Get(Stat.BaseNoMana) != 0,
            ArmourAppliesToChaosDamage: Get(PlayerHitMitigation.ArmourAppliesToChaos) != 0,
            EnergyShield: Get(Stat.BaseMaximumEnergyShield),
            EnergyShieldPctPerTenStrength: Get(AttributeDefenceSources.EnergyShieldPerTenStrength),
            EnergyShieldPct: Get(Stat.MaximumEnergyShieldPlusPct) + globalDefencesPct + allPoolsPct,
            ShieldArmourPct: Get(Stat.ShieldPhysicalDamageReductionRatingPlusPct),
            ShieldEvasionPct: Get(Stat.ShieldEvasionRatingPlusPct),
            ShieldEnergyShieldPct: Get(Stat.ShieldMaximumEnergyShieldPlusPct),
            // Despite its name, shield_armour_+% increases all shield defences (native 0x14272b800).
            // DevotionStats maps Militant Faith's per-10-Devotion shield defences onto combined_shield_defences_+%.
            SharedShieldDefencesPct: ActorScale.Saturate((long)Get(Stat.ShieldArmourPlusPct)
                + Get(Stat.CombinedShieldDefencesPlusPct)),
            NoShieldDefences: Get(Stat.MinionsGetShieldStatsInsteadOfYou) != 0
                || Get(Stat.GainNoDefencesFromEquippedShield) != 0,
            // The Armour and Energy Shield Mastery's body increase reaches here only while its named equipment
            // condition holds (NamedItemConditions); otherwise the condition fold drops it.
            BodyEnergyShieldPct: Get(Stat.MaximumEnergyShieldFromBodyArmourPlusPct)
                + Get(Stat.ArmourAndEnergyShieldPlusPctFromBodyArmourIfGlovesHelmetBootsHaveArmourAndEnergyShield),
            BodyArmourPct: Get(Stat.ArmourAndEnergyShieldPlusPctFromBodyArmourIfGlovesHelmetBootsHaveArmourAndEnergyShield),
            BodyEvasionPct: Get(Stat.BodyArmourEvasionRatingPlusPct),
            HelmetEnergyShieldPct: Get(Stat.EnergyShieldFromHelmetPlusPct),
            GlovesBootsArmourPct: Get(Stat.ArmourFromGlovesAndBootsPlusPct),
            DoubleBodyArmour: Get(Stat.DamageReductionRatingFromBodyArmourDoubled) != 0,
            NoBodyArmour: Get(Stat.GainNoArmourFromBodyArmour) != 0,
            MeleePhysicalDamagePct: Get(Stat.MeleePhysicalDamagePlusPct),
            FireResistance: allRes + shieldElementalRes + Get(Stat.BaseFireDamageResistancePct)
                + fireColdRes + fireLightningRes + fireChaosRes,
            ColdResistance: allRes + shieldElementalRes + Get(Stat.BaseColdDamageResistancePct)
                + pairRes + fireColdRes + coldChaosRes,
            LightningResistance: allRes + shieldElementalRes + Get(Stat.BaseLightningDamageResistancePct)
                + pairRes + fireLightningRes + lightningChaosRes,
            ChaosResistance: Get(Stat.BaseChaosDamageResistancePct) + fireChaosRes + coldChaosRes + lightningChaosRes,
            FireMaxResistance: allMax + allElemMax + Get(Stat.BaseMaximumFireDamageResistancePct),
            ColdMaxResistance: allMax + allElemMax + Get(Stat.BaseMaximumColdDamageResistancePct),
            LightningMaxResistance: allMax + allElemMax + Get(Stat.BaseMaximumLightningDamageResistancePct),
            ChaosMaxResistance: allMax + Get(Stat.BaseMaximumChaosDamageResistancePct),
            // The former dodge mods: "150% of value" is the description's multiplier, shown rounded down.
            SpellSuppressionChance: Get(Stat.BaseSpellSuppressionChancePct) + Get(Stat.BaseSpellSuppressionChance150PctOfValue) * 3 / 2,
            SpellSuppressionEffect: Get(Stat.BaseSpellDamagePctSuppressed),
            SpellSuppressionLucky: Get(Stat.SpellSuppressionChanceIsLucky) != 0,
            SpellSuppressionUnlucky: Get(Stat.Of("spell_suppression_chance_is_unlucky")) != 0,
            SpellSuppressionWhileFullLife: Get(Stat.SpellSuppressionChancePctWhileOnFullLife),
            SpellSuppressionWhileMoving: Get(Stat.SpellSuppressionChancePctWhileMoving),
            SpellSuppressionIfHitRecently: Get(Stat.SpellSuppressionChancePctIfEnemyHitRecently),
            SpellSuppressionWhileFullEnergyShield: Get(Stat.SpellSuppressionChancePctWhileOnFullEnergyShield),
            // Item mods state movement as movement_velocity_+% (the conditional "when on low/full life" ones fold onto
            // it); passives and base-speed mods use base_movement_velocity_+%. Both are speed inputs.
            MovementVelocityPct: ActorScale.Saturate(
                (100L + Get(Stat.BaseMovementVelocityPlusPct) + Get(Stat.MovementVelocityPlusPct))
                * Math.Max(0L, 100L + Get(Stat.GraspingVinesMovementSpeedPlusPctFinal)) / 100
                * Math.Max(0L, 100L + Get(Stat.CoveredInAshMovementSpeedPlusPctFinal)) / 100 - 100),
            BlockChance: block.Attack, SpellBlockChance: block.Spell,
            BlockChanceMax: Get(Stat.MaximumBlockPct), SpellBlockChanceMax: Get(Stat.BaseMaximumSpellBlockPct),
            // Glancing Blows doubles attack and spell block, a 100% more (PoB ModParser), before the caps.
            BlockChanceInc: Get(Stat.BlockChancePlusPct), BlockChanceMore: Get(Stat.KeystoneGlancingBlows) != 0
                ? 2 * Get(Stat.BlockChancePlusPctFinal) + 100 : Get(Stat.BlockChancePlusPctFinal),
            SpellBlockPer5AttackBlock: Get(Stat.SpellBlockPctPer5AttackBlock),
            LifeGainedOnBlock: Get(Stat.LifeGainedOnBlock) + Get(Stat.RecoverXLifeOnBlock),
            ManaGainedOnBlock: Get(Stat.ManaGainedOnBlock),
            VersatileCombatant: Get(Stat.KeystoneVersatileCombatant) != 0,
            AttackBlockLucky: attackBlockLuck > 0, AttackBlockUnlucky: attackBlockLuck < 0,
            SpellBlockLucky: spellBlockLuck > 0, SpellBlockUnlucky: spellBlockLuck < 0,
            AttackSpeedPct: attackSpeed, AttackSpeedMorePct: attackSpeedMore,
            CriticalStrikeChancePct: criticalChance, SpellCriticalStrikeChancePct: spellCriticalChance,
            CriticalStrikeMultiplier: criticalMultiplier, SpellCriticalStrikeMultiplier: spellCriticalMultiplier,
            Accuracy: accuracyFlat, AccuracyPct: accuracyPct,
            AccuracyMoreVsUniquePct: accuracyMoreVsUnique,
            AccuracyMoreInCloseRangePct: accuracyMoreCloseRange,
            AccuracyPerLevel: Get(Stat.AccuracyRatingPerLevel),
            DexterityAccuracyTriple: Get(Stat.DexterityAccuracyBonusGrantsAccuracyRatingPlus3PerDexterityInstead) != 0,
            AccuracyEqualsIntelligence: Get(Stat.GainAccuracyRatingEqualToIntelligence) != 0,
            ManaReservationEfficiencyPct: manaReservation, LifeReservationEfficiencyPct: lifeReservation,
            AuraEffectPct: auraEffect, AuraAreaPct: auraArea)
        {
            IronFortressStrengthBonus = Get(Stat.StrengthDamageBonusGrantsMeleePhysicalDamagePlus3PctPer10StrengthInstead) != 0,
            ConvertSuppressionToSpellDodge = Get(Stat.KeystoneAcrobatics) != 0,
            BaseSpellDodgeChance = Get(Stat.ChanceToDodgeSpellsPct),
            NoArmour = Get(Stat.YouHaveNoArmourOrEnergyShield) != 0,
            NoEnergyShield = Get(Stat.KeystoneMiracleOfThaumaturgy) != 0 || Get(Stat.KeystoneVoranasAdaption) != 0
                || Get(Stat.NoEnergyShield) != 0 || Get(Stat.YouHaveNoArmourOrEnergyShield) != 0,
            NoEnergyShieldFromIntelligence = Get(Stat.KeystoneSolipsism) != 0,
            GlobalDefencesPct = globalDefencesPct,
            EnergyShieldAdditiveModifiersInsteadApplyToWard = Get(Stat.EnergyShieldAdditiveModifiersInsteadApplyToWard) != 0,
        };
    }

    // The character's passive skill points (one per level after the first, plus the extra points from
    // /add_passive_points; the client computes the same from the level in 0x33 and its extra_skill_points field), the
    // allocated nodes and the selected mastery effects. The client allows that many nodes plus the points the allocated
    // nodes grant themselves.
    public static (ushort Points, ushort RefundPoints, List<ushort> Nodes, Dictionary<ushort, ushort> Masteries) PassiveState(Player player)
    {
        return ((ushort)Math.Min(ushort.MaxValue, Progression.PassivePoints(player.Pools.Level) + player.Character.ExtraPassivePoints + QuestPassivePoints(player)),
            player.Character.RefundPoints, [.. player.Character.Passives], new(player.Character.MasteryEffects));
    }

    // Drops the last allocated passives beyond the level's points (call in the area's frame).
    public static void TrimPassives(Player player, int level)
    {
        int points = Progression.PassivePoints(level) + player.Character.ExtraPassivePoints + QuestPassivePoints(player) + AscendancyOrdinaryPoints(player);
        TrimOrdinaryPassives(player, player.Character.Passives, points);
        // A socket that had to be given up returns its jewel to the inventory (the normal case keeps jeweled sockets).
        NormalizePassiveJewels(player);
    }

    public static void ValidateOrdinaryPassives(Player player, IEnumerable<ushort> nodes, AscendancyProgress ascendancy) =>
        ValidateOrdinaryPassives(player, nodes, ascendancy, bypass: null);

    public static void ValidateOrdinaryPassives(Player player, IEnumerable<ushort> nodes, AscendancyProgress ascendancy,
        IReadOnlyDictionary<ushort, HashSet<ushort>>? bypass)
    {
        var candidate = nodes as IReadOnlyCollection<ushort> ?? nodes.ToArray();
        bypass ??= AllocationBypassNodes(player, candidate);
        OrdinaryPassives.Validate((byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId,
            ascendancy.Selection?.Family ?? AscendancyFamily.Normal, candidate, ascendancy.Allocated,
            bypass.Keys.ToHashSet(), bypass);
    }

    // Allocated passives that Intuitive Leap, Thread of Hope or Impossible Escape lets stand without a path to the class start,
    // with the socket(s) of the jewels that grant each one. The candidate set decides whether the jewel's own socket
    // is still allocated; skipItemId simulates taking that jewel out before the item move validates the remaining
    // tree.
    // A Timeless Jewel conquering a passive does not take it out of a Passage jewel's reach: it changes what it
    // grants, not how it is allocated (poewiki version 3.7.3; Path of Building's AllocNode). The overloads that
    // take newlyAllocated stay for compiled mods and give the same result.
    public static Dictionary<ushort, HashSet<ushort>> AllocationBypassNodes(Player player, IEnumerable<ushort> candidate,
        uint? skipItemId = null) =>
        AllocationBypassNodes(candidate.ToHashSet(), ItemsOf(player).Items(PlayerInventories.PassiveJewels)
            .Where(item => item.Id != skipItemId).Select(item => (item.X, item.Item)),
            ItemsFor(player).Mods, PassivesFor(player));

    public static Dictionary<ushort, HashSet<ushort>> AllocationBypassNodes(Player player, IEnumerable<ushort> candidate,
        uint? skipItemId, IReadOnlySet<ushort>? newlyAllocated) =>
        AllocationBypassNodes(player, candidate, skipItemId);

    public static Dictionary<ushort, HashSet<ushort>> AllocationBypassNodes(IReadOnlySet<ushort> allocated,
        IEnumerable<(byte X, Item Item)> jewels, ModCatalog mods, PassiveTree tree,
        IReadOnlySet<ushort>? newlyAllocated) =>
        AllocationBypassNodes(allocated, jewels, mods, tree);

    public static Dictionary<ushort, HashSet<ushort>> AllocationBypassNodes(IReadOnlySet<ushort> allocated,
        IEnumerable<(byte X, Item Item)> jewels, ModCatalog mods, PassiveTree tree)
    {
        var result = new Dictionary<ushort, HashSet<ushort>>();
        // No socket is allocated, so no jewel counts. A character with no save gets here from the read-only admission
        // preflight, and its first item load would build and save its start kit.
        if (allocated.Count == 0) return result;
        foreach (var item in jewels)
        {
            if (tree.ClusterNodeForSlot(item.X) is not null) continue;
            if (tree.JewelNodeForSlot(item.X) is not ushort socket || !allocated.Contains(socket)) continue;
            if (ImpossibleEscapeCatalogue.Read(item.Item, mods) is { } escape)
            {
                if (ImpossibleEscapeCatalogue.ForStoredValue(escape.Value) is { GraphId: var keystone })
                    foreach (ushort node in tree.NodesInRadius(keystone, escape.Radius))
                        if (node != keystone && tree.Find(node) is { IsAscendancy: false, IsStart: false,
                            IsMastery: false, IsProxy: false, IsExpansion: false, IsJewelSocket: false })
                        {
                            if (!result.TryGetValue(node, out var providers)) result[node] = providers = [];
                            providers.Add(socket);
                        }
                continue;
            }
            if (RadiusJewelCatalogue.ReadConversion(item.Item, mods) is not { AllocateDisconnected: true } conversion)
                continue;
            var (inner, outer) = RadiusJewelCatalogue.RingRadii(conversion.Ring);
            var nodes = outer > 0
                ? tree.NodesInRing(socket, inner, outer)
                : tree.NodesInRadius(socket, conversion.Radius);
            foreach (ushort node in nodes)
                if (tree.Find(node) is { IsAscendancy: false, IsStart: false,
                    IsMastery: false, IsProxy: false, IsExpansion: false } passive
                    && RadiusJewelCatalogue.BypassIncludes(conversion, passive))
                {
                    if (!result.TryGetValue(node, out var providers)) result[node] = providers = [];
                    providers.Add(socket);
                }
        }
        return result;
    }

    // A batch may list its leaf before its prerequisite. Removing the last allocation alone could orphan that leaf.
    // Keep the historical last-first preference, but only remove a node whose remaining tree is still connected.
    public static void TrimOrdinaryPassives(Player player, List<ushort> nodes, int points,
        AscendancyProgress? ascendancy = null)
    {
        ascendancy ??= player.Character.MainAscendancy;
        ValidateOrdinaryPassives(player, nodes, ascendancy);
        var items = ItemsOf(player);
        // Prefer leaves that do not hold a jewel; an emptied socket is a normal allocation choice, while taking a
        // socketed jewel away would need an item move. If only jewel sockets remain, the next pass still removes one
        // (NormalizePassiveJewels then returns the jewel to the inventory).
        var jeweled = nodes.Where(n => PassivesFor(player).JewelSlotForNode(n) is int slot
            && items.Items(PlayerInventories.PassiveJewels).Any(i => i.X == slot)).ToHashSet();
        while (nodes.Count > points + PassivesFor(player).PointsGranted(nodes))
        {
            int removable = -1;
            for (int pass = 0; pass < 2 && removable < 0; pass++)
                for (int i = nodes.Count - 1; i >= 0; i--)
                {
                    if (pass == 0 && jeweled.Contains(nodes[i])) continue;
                    try
                    {
                        ValidateOrdinaryPassives(player, nodes.Where((_, index) => index != i), ascendancy);
                        removable = i;
                        break;
                    }
                    catch (AscendancyRuleException) { }
                }
            if (removable < 0) throw new AscendancyRuleException("Ordinary passives cannot be reduced to the level's point budget");
            nodes.RemoveAt(removable);
        }
    }

    // Chooses the main ascendancy (/ascendancy, the Ascendancy Chamber's class selector) and saves it; the caller reloads
    // the area to show its tree. An AscendancyRuleException leaves everything as it was.
    public static void SelectMainAscendancy(Player player, AscendancyCatalog.Definition chosen) =>
        SelectMainAscendancy(player, chosen, firstChoiceOnly: false);

    static void SelectMainAscendancy(Player player, AscendancyCatalog.Definition chosen, bool firstChoiceOnly)
    {
        byte baseClass = (byte)Skills.ClassFor(player.Character.ClassRow).IntegerId;
        AscendancyClientCompatibility.RequirePlayable(player, chosen.Identity);
        {
            using var availability = AscendancyPolicies.Enter(player, chosen.Identity);
            var next = Saves.Atomically(() =>
            {
                var saved = CharacterSaves.Load(CharacterName(player));
                return CharacterSaves.ChangeMainAscendancy(CharacterName(player), latest =>
                {
                    // Another connection may have saved a choice while the hideout selector was open.
                    if (firstChoiceOnly && !CanChooseFirstAscendancy(latest)) throw new PassiveProgressConflictException();
                    var candidate = AscendancyRules.Select(baseClass, latest, chosen.Identity);
                    ValidateOrdinaryPassives(player, saved?.Passives ?? [], candidate);
                    return candidate;
                });
            });
            player.Character.MainAscendancy = next;
            AscendancyPolicies.SelectionChanged(player);
            player.Character.SavedPassiveProgress = new(next, player.Character.Passives, player.Character.MasteryEffects, player.Character.RefundPoints);
        }
    }

    // Earns the Labyrinth tiers' ascendancy points (two each, once: AscendancyRules.AwardKeys), saved, and sends the tree.
    public static async Task<int> AwardAscendancyPoints(Player player,
        IEnumerable<string> awards)
    {
        if (HardcoreProgressBlocked(player)) return player.Character.MainAscendancy.EarnedPoints;
        byte baseClass = (byte)Skills.ClassFor(player.Character.ClassRow).IntegerId;
        AscendancyProgress next;
        {
            using var availability = AscendancyPolicies.Enter(player, player.Character.MainAscendancy.Selection);
            next = CharacterSaves.ChangeMainAscendancy(CharacterName(player), latest =>
            {
                AscendancyPolicies.RequireCurrentSelection(player.Character.MainAscendancy.Selection, latest.Selection);
                foreach (string award in awards) latest = AscendancyRules.Award(baseClass, latest, award);
                return latest;
            });
            player.Character.MainAscendancy = next;
            AscendancyPolicies.SelectionChanged(player);
            player.Character.SavedPassiveProgress = new(next, player.Character.Passives, player.Character.MasteryEffects, player.Character.RefundPoints);
        }
        if (!player.Closed && player.Connection.PlayerSent) await SendPassives(player);
        await CheckAscendancyAwardAchievements(player, awards);
        return next.EarnedPoints;
    }

    /// <summary>Sets the character's passive refund points, persists them, refreshes <c>SavedPassiveProgress</c>,
    /// and sends 0x0033 when connected.</summary>
    public static async Task<ushort> SetRefundPoints(Player player, ushort points)
    {
        if (HardcoreProgressBlocked(player)) return player.Character.RefundPoints;
        CharacterSaves.SetRefundPoints(CharacterName(player), points);
        player.Character.RefundPoints = points;
        player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy, player.Character.Passives, player.Character.MasteryEffects, points);
        if (!player.Closed && player.Connection.PlayerSent) await SendPassives(player);
        return points;
    }

    // The second ascendancy layer (Descendancy.dat): Affliction's Wildwood specialisations and the 3.29 Bloodline
    // classes. Its row is 0x33's spare byte, so the client draws that row's tree beside the main ascendancy; the
    // selection saves like the main one. The client's point budget sums both layers against the earned ascendancy points.
    /// <summary>Whether the game may switch to <paramref name="row"/> now. A selector the server opened (0x7b kind 0x4c)
    /// must still be active in this area; the client may choose any row it shows, so the row itself is checked for its
    /// unlock flag and for a refunded layer. The GM mod's /descendancy bypasses this through
    /// <see cref="SelectDescendancyForDevelopment"/>.
    /// </summary>
    public static bool CanSelectDescendancy(Player player, byte row, out string? reason)
    {
        var definition = Descendancies.Rows.FirstOrDefault(r => r.Index == row);
        if (row == 0 || definition is null) { reason = $"no Descendancy row {row}"; return false; }
        if (player.Character.OfferedDescendancyRow == 0 || player.Character.OfferedDescendancyArea != player.Layout.Hash)
        {
            reason = "No Descendancy selector is open in this area";
            return false;
        }
        if (row != player.Character.OfferedDescendancyRow)
        {
            string offeredName = Descendancies.Rows.FirstOrDefault(r => r.Index == player.Character.OfferedDescendancyRow)?.Name
                ?? $"row {player.Character.OfferedDescendancyRow}";
            reason = $"This selector only offers {offeredName}";
            return false;
        }
        // Switching to another Bloodline at its altar refunds all passives on the old Bloodline tree for free;
        // Wildwood specialisations (rows 1..3) still require refunding allocated points first.
        bool freeBloodlineSwitch = DescendancyCatalog.IsBloodline(row)
            && (player.Character.DescendancyRow == 0 || DescendancyCatalog.IsBloodline(player.Character.DescendancyRow));
        if (!freeBloodlineSwitch && row != player.Character.DescendancyRow && player.Character.DescendancyNodes.Count > 0)
        {
            reason = "Refund the current Descendancy's points before choosing another";
            return false;
        }
        if (DescendancyCatalog.UnlockFlag(row) is { } flag && !player.Character.HasQuestFlag(flag))
        {
            reason = $"{definition.Name} is locked";
            return false;
        }
        reason = null;
        return true;
    }

    /// <summary>Chooses the second ascendancy layer after an offer from the server; the caller reloads the area.</summary>
    public static void SelectDescendancy(Player player, byte row)
    {
        if (!CanSelectDescendancy(player, row, out string? reason)) throw new AscendancyRuleException(reason!);
        ApplyDescendancy(player, row);
    }

    /// <summary>The GM mod's unrestricted selection: any existing row, without an offer or its unlock flag, and a switch
    /// clears the old layer's nodes. Never used by a client packet.</summary>
    public static void SelectDescendancyForDevelopment(Player player, byte row)
    {
        if (row != 0 && Descendancies.Rows.All(r => r.Index != row))
            throw new ArgumentOutOfRangeException(nameof(row), $"no Descendancy row {row}");
        ApplyDescendancy(player, row);
    }

    // Starts are implicit for both layers; an explicit start node would count as an allocated node and cost a point.
    // The caller holds conn.Monsters: a switch saves the row and the cleared nodes before publishing them.
    static void ApplyDescendancy(Player player, byte row)
    {
        if (row == player.Character.DescendancyRow)
        {
            if (row != 0 && !player.Character.UnlockedDescendancies.Contains(row))
            {
                if (CharacterName(player) is { Length: > 0 } sameChar)
                    CharacterSaves.UnlockDescendancy(sameChar, row);
                player.Character.UnlockedDescendancies.Add(row);
            }
            return;
        }
        if (CharacterName(player) is { Length: > 0 } character)
            CharacterSaves.SetDescendancy(character, row, expectedRow: player.Character.DescendancyRow, expectedNodes: player.Character.DescendancyNodes);
        player.Character.DescendancyRow = row;
        player.Character.DescendancyNodes.Clear();
        if (row != 0) player.Character.UnlockedDescendancies.Add(row);
    }

    /// <summary>Offers a Descendancy row to the client (S→C 0x7b kind 0x4c, DescendancyClassSelectorWindow) and records
    /// it as the only row C→S 0x3a may accept in this area.</summary>
    public static async Task OpenDescendancySelector(Player player, byte row)
    {
        var definition = Descendancies.Rows.FirstOrDefault(r => r.Index == row)
            ?? throw new ArgumentOutOfRangeException(nameof(row), $"no Descendancy row {row}");
        if (row == 0) throw new ArgumentOutOfRangeException(nameof(row), "no Descendancy row to offer");
        player.Character.OfferedDescendancyRow = row;
        player.Character.OfferedDescendancyArea = player.Layout.Hash;
        await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.DescendancySelectUi, row),
            $"0x007b kind 0x4c row {row} ({definition.Name})");
    }

    // C→S 0x3a: the Descendancy class selector (S→C 0x7b kind 0x4c, DescendancyClassSelectorWindow) accepted a
    // Descendancy.dat row. The second ascendancy layer: selects it, saves, and reloads so the client builds its tree.
    internal static async Task ChooseDescendancy(Player player, byte row)
    {
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x003a descendancy row {row} chosen");
        if (!CanSelectDescendancy(player, row, out string? reason))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} 0x003a descendancy row {row} refused: {reason}");
            return;
        }
        try { SelectDescendancy(player, row); }
        catch (Exception ex) when (ex is AscendancyRuleException or PassiveProgressConflictException)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} descendancy row {row} refused: {ex.Message}");
            return;
        }
        player.Character.OfferedDescendancyRow = 0;
        await ChangeArea(player, AscendancyReload(player), $"descendancy row {row} chosen");
    }

    static bool CanChooseFirstAscendancy(AscendancyProgress progress) =>
        progress is { Selection: null, EarnedPoints: > 0 };

    // C→S 0x39 selects an Ascendancy.dat row. Only the Chamber after Izaro allows changing an existing class.
    public static async Task ChooseAscendancyClass(Player player, byte row)
    {
        byte baseClass = (byte)Skills.ClassFor(player.Character.ClassRow).IntegerId;
        var family = AscendancyPolicies.SelectorFamily(player);
        var chosen = AscendancyPolicies.NativeChoice(player, Ascendancies, baseClass, row);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0039 ascendancy row {row} ({family.Name()}) chosen: {chosen?.Name ?? "not one of this class's"}");
        if (chosen is null) return;
        bool hideoutChoice = !LabyrinthDay.IsChamber(player.Layout.Id);
        if (hideoutChoice && (!LeagueFor(player).Rules.AscendancyChoiceInHideout
            || HideoutCatalog.ByArea(player.Layout.Hash) is null || !CanChooseFirstAscendancy(player.Character.MainAscendancy))) return;
        if (!hideoutChoice && !player.Instance.HasState(IzaroFights.Beaten))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {chosen.Name} refused: Izaro is not beaten in this instance");
            return;
        }
        // An ascended character changes class at any Labyrinth's Altar once its main ascendancy nodes are unallocated
        // (AscendancyRules.Select refuses otherwise); descendancy nodes do not block it, as the client's selector test
        // (0x140dcb330) does not count them. Choosing the same class again changes nothing.
        if (player.Character.MainAscendancy.Selection is { } current && AscendancyCatalog.SameChoice(current, chosen.Identity))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {chosen.Name}: already the class");
            return;
        }
        try { SelectMainAscendancy(player, chosen, firstChoiceOnly: hideoutChoice); }
        catch (Exception ex) when (ex is AscendancyRuleException or PassiveProgressConflictException)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {chosen.Name} refused: {ex.Message}");
            return;
        }
        await AwardAchievementItem(player, "ChooseAscendancyClass");
        await ChangeArea(player, AscendancyReload(player), $"ascendancy {chosen.Name} chosen");
    }

    public static PendingTransfer AscendancyReload(Player player) => SameInstanceReload(player);

    // The character's passive skill tree (0x33): its level (from which the client counts the points), its class (the
    // tree's start) and the allocated nodes.
    public static async Task SendPassives(Player player)
    {
        if (QuestKillCommitOutput is { } output)
        {
            output.Add(new([], "current quest reward tree", Kind: PlayerMinions.OutputKind.Passives));
            return;
        }
        // A queued publication must not restore a tree captured before a later allocation/refund or level change.
        await Send(player, [], "0x0033 current passive skill tree",
            atGate: () => PassivesMessage(player).Bytes);
    }

    // The signature compiled mods call, from before goldRespec.
    public static Task ChangeClusterPassive(Player player, ushort node, bool allocate) =>
        ChangeClusterPassive(player, node, allocate, false);

    /// <summary>
    /// Allocates or refunds one cluster jewel node: the client's own expansion id, sent with the expansion flag
    /// (C->S 0x34/0x36). The client's layout decides which ids it offers, so the server keeps the set and answers with
    /// the tree, which carries them in its third list. Any socketed cluster jewel has such nodes (a large jewel in a
    /// tree socket, a medium one in a large tree socket or in a large jewel's socket, and so on), and their ids are the
    /// client's layout indices (202, 206 live), never a PassiveSkillGraphId. A refund costs what the client charges for
    /// the node (<see cref="ClusterNodeRefundCost"/>): refund points, or with <paramref name="goldRespec"/> (0x36's gold
    /// flag) that many times a passive's gold.
    /// </summary>
    public static async Task ChangeClusterPassive(Player player,
        ushort node, bool allocate, bool goldRespec)
    {
        bool changed = false;
        string? refusal = null;
        int refundCost = 0;
        long goldCost = 0;
        uint? goldLeft = null;
        if (!ClusterJewelSocketed(player)) refusal = "no cluster jewel socketed";
        else if (node > MaxClusterNodeId) refusal = "not a cluster node id";
        else
        {
            bool willChange = allocate ? !player.Character.ClusterPassives.Contains(node) : player.Character.ClusterPassives.Contains(node);
            var candidateClusters = new HashSet<ushort>(player.Character.ClusterPassives);
            if (willChange)
            {
                if (allocate) candidateClusters.Add(node);
                else candidateClusters.Remove(node);
            }
            if (allocate && willChange)
            {
                var (points, _, nodes, _) = PassiveState(player);
                int unspent = points + PassivesFor(player).PointsGranted(nodes) + AscendancyOrdinaryPoints(player)
                    - nodes.Count - player.Character.ClusterPassives.Count;
                if (unspent <= 0) refusal = "no passive skill points remaining";
                else if (!ClusterNodeExists(player, node)) refusal = "node absent from socketed cluster jewels";
                else if (player.Character.ClusterPassives.Count >= ClusterNodeBudget(player)) refusal = "cluster jewel passive budget reached";
                else if (!ValidateClusterConnectivity(player, candidateClusters, player.Character.Passives.ToHashSet()))
                    refusal = "cluster passive tree must stay connected";
            }
            // Like an ordinary socket: the nested jewel would keep its stats with the socket's point back.
            else if (willChange && ClusterSocketHoldsJewel(player, node))
                refusal = "the cluster jewel socket holds a jewel; take it out first";
            else if (willChange && !ValidateClusterConnectivity(player, candidateClusters, player.Character.Passives.ToHashSet()))
                refusal = "cluster passive tree must stay connected";
            else if (willChange && (refundCost = ClusterNodeRefundCost(player, node)) > 0)
            {
                // The client prices a single refund as the Refund Subtree dialog does (0x141f01860, gold 0x141f018f0).
                if (goldRespec)
                {
                    goldCost = refundCost * PassivesFor(player).GoldRespecCostPerPassive(player.Pools.Level);
                    if (PersonalStashOf(player).Gold < goldCost)
                        refusal = $"not enough gold ({goldCost} needed, {PersonalStashOf(player).Gold} held)";
                }
                else if (player.Character.RefundPoints < refundCost)
                    refusal = $"refunding it costs {refundCost} refund point(s), {player.Character.RefundPoints} held";
            }
            if (refusal is null)
            {
                IReadOnlyList<PlayerSkillSource> sourcesBefore = willChange
                    ? CaptureGemSourceRowsLocked(player) : [];
                HashSet<ushort> next = [.. player.Character.ClusterPassives];
                changed = allocate ? next.Add(node) : next.Remove(node);
                if (changed)
                {
                    ushort refundsLeft = (ushort)(player.Character.RefundPoints - (goldRespec ? 0 : refundCost));
                    // Saved before it applies, in one transaction with what it costs (nothing is taken when refused).
                    refusal = Saves.Atomically(() =>
                    {
                        if (goldCost > 0)
                        {
                            if (PersonalStashOf(player).TrySpendGold(goldCost) is not uint left)
                                return $"not enough gold ({goldCost} needed, {PersonalStashOf(player).Gold} held)";
                            goldLeft = left;
                        }
                        CharacterSaves.SetClusterPassives(CharacterName(player), next);
                        if (refundsLeft != player.Character.RefundPoints) CharacterSaves.SetRefundPoints(CharacterName(player), refundsLeft);
                        if (allocate && HasPassiveFreeReset(player)) SetPassiveFreeReset(player, false);
                        return (string?)null;
                    });
                    if (refusal is not null) changed = false;
                    else
                    {
                        player.Character.SetClusterPassives(next);
                        if (refundsLeft != player.Character.RefundPoints)
                        {
                            player.Character.RefundPoints = refundsLeft;
                            player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy,
                                player.Character.Passives, player.Character.MasteryEffects, refundsLeft);
                        }
                        CompletePassiveJewelMutationLocked(player, sourcesBefore);
                    }
                }
            }
        }
        if (refusal is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} cluster jewel node {node} {(allocate ? "allocation" : "refund")} refused: {refusal}");
            await SendPassives(player);
            return;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} cluster jewel node {node} {(allocate ? "allocated" : "refunded")}" +
            $"{(changed ? "" : " (no change)")}, {player.Character.ClusterPassives.Count} cluster node(s)" +
            (goldLeft is uint g ? $", {goldCost} gold paid, {g} left"
                : !goldRespec && changed && refundCost > 0 ? $", {refundCost} refund point(s) spent, {player.Character.RefundPoints} left" : ""));
        if (goldLeft is uint gold) await Send(player, InstanceEntities.Gold(gold), $"0x02aa gold: {gold} (cluster node refund, {goldCost} paid)");
        await SendPassives(player);
        if (!changed) return;
        // A cluster's passives give their stats only when the whole cluster is allocated (ClusterJewelStats), so the
        // node that completes it must refresh the character's stats as well as the tree.
        await SendPassiveJewelStats(player);
    }

    static bool ValidateClusterConnectivity(Player player, IReadOnlySet<ushort> candidateClusters,
        IReadOnlySet<ushort> ordinaryNodes)
    {
        if (candidateClusters.Count == 0) return true;
        var layouts = new Dictionary<int, ClusterJewelLayout.Layout>();
        foreach (var jewel in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
        {
            if (Passives.IsAtlasJewelSlot(jewel.X) || ClusterSize(jewel.Item) is null) continue;
            if (ClusterJewelLayout.For(jewel.X, jewel.Item) is { } layout)
                layouts[jewel.X] = layout;
        }
        if (layouts.Count == 0) return true;

        var graph = new Dictionary<ushort, HashSet<ushort>>();
        var measuredNodes = new HashSet<ushort>();
        var queue = new Queue<ushort>();
        var visited = new HashSet<ushort>();
        void Edge(ushort a, ushort b)
        {
            if (!candidateClusters.Contains(a) || !candidateClusters.Contains(b)) return;
            if (!graph.TryGetValue(a, out var x)) graph[a] = x = [];
            if (!graph.TryGetValue(b, out var y)) graph[b] = y = [];
            x.Add(b);
            y.Add(a);
        }

        foreach (var (cell, layout) in layouts)
        {
            int[] ring = layout.ByOffset.Keys.Order().ToArray();
            foreach (int offset in ring)
                measuredNodes.Add((ushort)(layout.Base + offset));
            for (int i = 0; i < ring.Length; i++)
                if (ring.Length > 1)
                    Edge((ushort)(layout.Base + ring[i]), (ushort)(layout.Base + ring[(i + 1) % ring.Length]));

            ushort entryNode = (ushort)(layout.Base + layout.EntryOffset);
            if (Passives.JewelNodeForSlot(cell) is ushort treeSocket)
            {
                if (ordinaryNodes.Contains(treeSocket) && candidateClusters.Contains(entryNode) && visited.Add(entryNode))
                    queue.Enqueue(entryNode);
            }
            else if (ClusterJewelLayout.TryFindParent(Passives, layouts, cell, out var parentLayout, out int parentOffset))
            {
                Edge((ushort)(parentLayout.Base + parentOffset), entryNode);
            }
        }

        while (queue.TryDequeue(out ushort current))
        {
            if (!graph.TryGetValue(current, out var neighbours)) continue;
            foreach (ushort next in neighbours)
                if (visited.Add(next)) queue.Enqueue(next);
        }

        foreach (ushort n in candidateClusters)
            if (measuredNodes.Contains(n) && !visited.Contains(n))
                return false;
        return true;
    }

    static HashSet<ushort> UnblockedClusterPassives(Player player)
    {
        if (player.Character.ClusterPassives.Count == 0) return [];
        bool anyPinned = false;
        foreach (ushort n in player.Character.ClusterPassives)
            if (ClusterSocketHoldsJewel(player, n)) { anyPinned = true; break; }
        if (!anyPinned) return new HashSet<ushort>(player.Character.ClusterPassives);

        var ordinary = player.Character.Passives.ToHashSet();
        var remaining = new HashSet<ushort>(player.Character.ClusterPassives);
        var removed = new HashSet<ushort>();
        bool progress = true;
        while (progress)
        {
            progress = false;
            foreach (ushort n in remaining.ToArray())
            {
                if (ClusterSocketHoldsJewel(player, n)) continue;
                remaining.Remove(n);
                if (ValidateClusterConnectivity(player, remaining, ordinary))
                {
                    removed.Add(n);
                    progress = true;
                }
                else
                {
                    remaining.Add(n);
                }
            }
        }
        return removed;
    }

    public static bool ClusterNodeExists(Player player, ushort node)
    {
        foreach (var jewel in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
        {
            if (ClusterSize(jewel.Item) is null) continue;
            if (Passives.JewelNodeForSlot(jewel.X) is null && !ClusterSlotOpen(player, jewel.X)) continue;
            // An unmeasured layout still uses the existing point and jewel budget checks.
            if (ClusterJewelLayout.For(jewel.X, jewel.Item) is not { } layout
                || layout.ByOffset.ContainsKey(node - layout.Base)) return true;
        }
        return false;
    }

    /// <summary>The largest cluster jewel node id the client sends with the expansion flag: its own layout index, well
    /// below the PassiveSkillGraphId range of the tree's nodes.</summary>
    public const ushort MaxClusterNodeId = 0xFFF;

    /// <summary>Module data key for an unused one-off free full passive skill tree reset (S→C 0x33 flags bit 0, C→S 0x38).</summary>
    public const string PassiveFreeResetKey = "passives.free_reset";

    public static bool HasPassiveFreeReset(Player player) =>
        CharacterSaves.ModuleData(CharacterName(player), PassiveFreeResetKey) == "1";

    public static void SetPassiveFreeReset(Player player, bool available) =>
        CharacterSaves.ChangeModuleData(CharacterName(player), PassiveFreeResetKey, _ => available ? "1" : "");

    /// <summary>C→S 0x38: consumes an unused one-off free passive tree reset to refund all ordinary passives free.</summary>
    public static async Task ResetPassivesFree(Player player)
    {
        if (!HasPassiveFreeReset(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0038 free passive reset refused: none available");
            await SendPassives(player);
            return;
        }
        var nodes = PassiveState(player).Nodes.Where(n => PassivesFor(player).Find(n) is not { IsAscendancy: true }).ToList();
        var unblockedClusters = UnblockedClusterPassives(player);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0038 free passive reset ({nodes.Count} ordinary, {unblockedClusters.Count} cluster)");
        if (nodes.Count == 0 && unblockedClusters.Count == 0)
        {
            await SendPassives(player);
            return;
        }
        string? error = await ChangePassives(player, nodes, allocate: false, "Free passive reset",
            consumeFreeReset: true);
        if (error is not null && player.Commands is { } commands) await commands.Reply(error);
    }

    public static (byte[] Bytes, string Label) PassivesMessage(Player player)
    {
        var (points, refundPoints, nodes, masteries) = PassiveState(player);
        // The client derives one point per level from the level byte. Any points beyond that (the dev extra
        // points and the part of the configured per-level value above one) must travel as questPoints.
        ushort clientExtra = (ushort)Math.Min(ushort.MaxValue,
            Math.Max(0, points - Math.Max(0, player.Pools.Level - 1)));
        int cluster = player.Character.ClusterPassives.Count;
        int unspent = points + PassivesFor(player).PointsGranted(nodes) + AscendancyOrdinaryPoints(player) - nodes.Count - cluster;
        var tattoos = player.Character.Tattoos
            .Select(kv =>
            {
                var entry = TattooCatalogue.Find(kv.Value);
                ushort hash = (ushort)(entry?.OverrideHash ?? 0);
                if (kv.Value == "Journey Tattoo of Makanui"
                    && player.Character.TattooKeystones.TryGetValue(kv.Key, out ushort chosen)
                    && JourneyMakanuiCatalogue.FindByGraphId(chosen) is { } keystone)
                    hash = keystone.OverrideHash;
                // A Forbidden tattoo sends the granted ascendancy notable's own HASH16 (its PassiveSkillGraphId),
                // the same value the client's random override row carries.
                else if (ForbiddenTattoo.IsForbidden(kv.Value) && player.Character.TattooKeystones.TryGetValue(kv.Key, out ushort notable))
                    hash = notable;
                return (Node: kv.Key, Hash: hash, Entry: entry);
            })
            .Where(pair => pair.Entry is not null)
            .ToDictionary(pair => pair.Node, pair => pair.Hash);
        int descendancyPoints = DescendancyCatalog.BonusPoints(player.Character.DescendancyRow);
        return (InstanceEntities.CharacterPassives((byte)player.Pools.Level, PackedClass(player), [.. nodes, .. player.Character.MainAscendancy.Allocated, .. player.Character.DescendancyNodes],
                questPoints: clientExtra, refundPoints: refundPoints,
                ascendancyPoints: (ushort)(player.Character.MainAscendancy.EarnedPoints + descendancyPoints), masteryEffects: masteries,
                clusterNodes: [.. player.Character.ClusterPassives], tattoos: tattoos, descendancy: player.Character.DescendancyRow,
                grantedNodes: ForbiddenPassives.DrawnArrayFor(player),
                freeReset: HasPassiveFreeReset(player)),
            $"0x0033 passive skill tree: level {player.Pools.Level}, {points} skill point(s) ({clientExtra} extra), " +
            $"{refundPoints} refund point(s), {nodes.Count} allocated, {cluster} cluster, {unspent} unspent; " +
            $"ascendancy {player.Character.MainAscendancy.Selection?.Family.Name()}/{player.Character.MainAscendancy.Selection?.Id}, {player.Character.MainAscendancy.EarnedPoints} earned, {player.Character.MainAscendancy.Allocated.Count} nodes" +
            (descendancyPoints > 0 ? $" + {descendancyPoints} descendancy points (row {player.Character.DescendancyRow})" : ""));
    }

    // The native family selector is a world stat, independently of the character's stored league. With no selected
    // family, the optional family listed by this connection's league supplies it.
    public static IReadOnlyDictionary<uint, int>? LeagueStatsFor(Player player) =>
        AscendancyPolicies.AreaStats(player, player.Character.MainAscendancy.Selection);

    public static int AscendancyOrdinaryPoints(Player player) =>
        Game.AscendancyRules.OrdinaryPointsGranted((byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId, player.Character.MainAscendancy);

    public static byte PackedClass(Player player)
    {
        byte baseClass = (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
        // A choice of a family whose module is away for a moment (a reload) has no definition: the base class, as
        // ClassDisplayName shows it.
        if (player.Character.MainAscendancy.Selection is { } selection && Ascendancies.Find(selection) is null)
            return CharacterClassByte.Encode(baseClass, 0);
        byte number = Game.AscendancyRules.Validate(baseClass, player.Character.MainAscendancy)?.ClassNo ?? 0;
        return CharacterClassByte.Encode(baseClass, number);
    }

    // Keep the signature used by mods built against 0.6.0-beta.
    public static Task<string?> ChangePassives(Player player, IReadOnlyList<ushort> nodes, bool allocate, string why,
        ushort? masteryEffect, bool goldRespec, bool refundPoints) =>
        ChangePassives(player, nodes, allocate, why, masteryEffect, goldRespec, refundPoints, consumeFreeReset: false);

    // Allocates (or, with allocate false, refunds) passive nodes: checked against the tree's nodes and the character's
    // points and complete ordinary/ascendancy connectivity, then saved, applied to the stats and sent back (0x33).
    // A gold respec (goldRespec) refunds only allocated nodes and charges their cost (PassiveTree.GoldRespecCost, and an
    // ascendancy node's refund-point cost in GoldRespecCostPerPassive); a refund-point refund (refundPoints) spends each
    // node's refund-point cost (1, 0 for a multiple-choice parent, 5 for an ascendancy node or choice effect).
    // /reset_passives sets neither.
    public static async Task<string?> ChangePassives(Player player,
        IReadOnlyList<ushort> nodes, bool allocate, string why, ushort? masteryEffect = null, bool goldRespec = false,
        bool refundPoints = false, bool consumeFreeReset = false)
    {
        string? error = null;
        List<ushort> now;
        Dictionary<ushort, ushort> effectsNow;
        string? effectLabel = null;
        long cost = 0;
        uint gold = 0;
        ushort refundsNow = 0;
        int refundsSpent = 0;
        // An ascendancy point refunded with gold costs what its refund points would, each at a normal passive's gold.
        int ascendancyGoldUnits = 0;
        AscendancyProgress ascendancyNow;
        CharacterSaves.PassiveProgressSnapshot? expectedProgress;
        AscendancyIdentity? selectionBefore = null;
        IReadOnlyList<PlayerSkillSource> sourcesBefore = [];
        // Validate, save and publish under one connection lock; level changes cannot split these phases.
        // All network sends remain outside it (connection lock -> database, never connection lock -> cipher gate).
        {
            using var availability = AscendancyPolicies.Enter(player, player.Character.MainAscendancy.Selection);
            var next = new List<ushort>(player.Character.Passives);
            var effects = new Dictionary<ushort, ushort>(player.Character.MasteryEffects);
            byte baseClass = (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
            var ascendancy = player.Character.MainAscendancy;
            expectedProgress = player.Character.SavedPassiveProgress;
            var ascendancyNodes = new List<ushort>();
            var descendancyChanges = new List<ushort>();
            foreach (var n in nodes)
            {
                if (PassivesFor(player).Find(n) is not { } node) { error = $"unknown passive {n}"; break; }
                if (node.IsAscendancy)
                {
                    if (!allocate && !refundPoints && !goldRespec) { error = "Ascendancy passives require refund points or gold, not a free reset"; break; }
                    if (masteryEffect is not null) { error = "An ascendancy passive is not an ordinary mastery"; break; }
                    if (node.DescendancyKey > 0) { descendancyChanges.Add(n); continue; }
                    ascendancyNodes.Add(n);
                    continue;
                }
                if (masteryEffect is { } raw)
                {
                    if (!allocate) { error = "a mastery effect cannot be refunded on its own"; break; }
                    if (next.Contains(n)) { error = $"{node.Name} ({n}) is already allocated; refund it before choosing another mastery effect"; break; }
                    var effect = PassivesFor(player).EffectsFor(n).FirstOrDefault(e => e.Hash == raw || e.Row == raw);
                    if (effect is null) { error = $"{node.Name} ({n}) has no mastery effect {raw}"; break; }
                    if (effects.Any(kv => kv.Key != n && kv.Value == effect.Hash))
                    {
                        error = $"mastery effect {effect.Id} ({effect.Hash}) is already allocated on another wheel";
                        break;
                    }
                    next.Add(n);
                    effects[n] = effect.Hash;
                    effectLabel = $"{effect.Id} ({effect.Hash})";
                }
                else if (allocate) { if (!next.Contains(n)) next.Add(n); }
                else if ((goldRespec || refundPoints) && !next.Contains(n)) { error = $"{node.Name} ({n}) is not allocated"; break; }
                else
                {
                    next.Remove(n);
                    effects.Remove(n);
                    if (refundPoints) refundsSpent++;
                }
            }
            int ordinaryBudget = Progression.PassivePoints(player.Pools.Level) + player.Character.ExtraPassivePoints + QuestPassivePoints(player) + PassivesFor(player).PointsGranted(next);
            if (error is null && ascendancyNodes.Count > 0)
            {
                try
                {
                    if (allocate)
                        ascendancy = Game.AscendancyRules.Allocate(baseClass, ascendancy, ascendancyNodes);
                    else
                    {
                        var result = Game.AscendancyRules.Refund(baseClass, ascendancy, ascendancyNodes, next.Count, ordinaryBudget);
                        ascendancy = result.Progress;
                        if (refundPoints) refundsSpent += result.Cost;
                        else if (goldRespec) ascendancyGoldUnits += result.Cost;
                    }
                }
                catch (AscendancyRuleException e) { error = e.Message; }
            }
            if (error is null)
            {
                try
                {
                    ValidateOrdinaryPassives(player, next, ascendancy);
                }
                catch (AscendancyRuleException e) { error = e.Message; }
            }
            // The second ascendancy layer shares the same earned points; its nodes count against them.
            var descendancyNext = new HashSet<ushort>(player.Character.DescendancyNodes);
            if (error is null && descendancyChanges.Count > 0)
            {
                foreach (ushort n in descendancyChanges)
                {
                    if (allocate) descendancyNext.Add(n);
                    else if (!descendancyNext.Remove(n)) { error = $"descendancy passive {n} is not allocated"; break; }
                }
                if (error is null)
                {
                    try
                    {
                        int mainSpent = Game.AscendancyRules.SpentPoints(baseClass, ascendancy);
                        Game.Descendancies.Validate(player.Character.DescendancyRow, descendancyNext, mainSpent, ascendancy.EarnedPoints,
                            DescendancyCatalog.BonusPoints(player.Character.DescendancyRow));
                        // The client's per-node refund cost (0x141f01950) gives a descendancy node an ordinary node's
                        // multiplier, not GameConstants.AscendancyRespecCost: one regret or one node's gold, none for a
                        // multiple-choice parent.
                        int descendancyCost = descendancyChanges.Sum(n => PassivesFor(player).Find(n)?.RespecMultiplier ?? 1);
                        if (refundPoints && !allocate) refundsSpent += descendancyCost;
                        else if (goldRespec && !allocate) ascendancyGoldUnits += descendancyCost;
                    }
                    catch (AscendancyRuleException e) { error = e.Message; }
                }
            }
            bool isBulkReset = !allocate && (consumeFreeReset || (goldRespec && string.Equals(why, "Respecialisation, Refund All", StringComparison.Ordinal)));
            HashSet<ushort> clusterRefunded = isBulkReset ? UnblockedClusterPassives(player) : [];
            var clusterNext = new HashSet<ushort>(player.Character.ClusterPassives);
            if (clusterRefunded.Count > 0) clusterNext.ExceptWith(clusterRefunded);
            // A socketed jewel would be left behind by a refund: the client has no automatic return, so it must be taken
            // out (into the cursor or the inventory) first.
            if (error is null && !allocate
                && PassiveJewelRemovalRefusal(player, player.Character.Passives.Where(n => !next.Contains(n))) is { } jewelError)
                error = jewelError;
            if (error is null && next.Count + clusterNext.Count > ordinaryBudget + Game.AscendancyRules.OrdinaryPointsGranted(baseClass, ascendancy))
                error = $"not enough passive skill points ({Progression.PassivePoints(player.Pools.Level) + player.Character.ExtraPassivePoints + QuestPassivePoints(player)} at level {player.Pools.Level}, {next.Count} wanted)";
            if (error is null && refundPoints && refundsSpent > player.Character.RefundPoints)
                error = $"not enough refund points ({refundsSpent} needed, {player.Character.RefundPoints} held)";
            if (goldRespec)
            {
                long perNode = PassivesFor(player).GoldRespecCostPerPassive(player.Pools.Level);
                cost = PassivesFor(player).GoldRespecCost(nodes, player.Pools.Level)
                    + ascendancyGoldUnits * perNode;
                if (clusterRefunded.Count > 0)
                    cost += clusterRefunded.Sum(c => perNode * ClusterNodeRefundCost(player, c));
            }
            now = next;
            ascendancyNow = ascendancy;
            effectsNow = effects;
            refundsNow = (ushort)(player.Character.RefundPoints - (refundPoints && error is null ? refundsSpent : 0));
            if (error is null)
            {
                selectionBefore = player.Character.MainAscendancy.Selection;
                sourcesBefore = CaptureGemSourceRowsLocked(player);
            }
            // Saved before it applies, in one transaction: the gold (paid last, from the account's gold: nothing is taken when the
            // change is refused), the passives, their mastery effects and the refund points.
            if (error is null)
                error = Saves.Atomically(() =>
                {
                    if (goldRespec)
                    {
                        if (PersonalStashOf(player).TrySpendGold(cost) is not uint left) return $"not enough gold ({cost} needed, {PersonalStashOf(player).Gold} held)";
                        gold = left;
                    }
                    CharacterSaves.SetMainAscendancy(CharacterName(player), ascendancyNow, now, effectsNow, refundPoints ? refundsNow : null,
                        expected: expectedProgress);
                    if (clusterRefunded.Count > 0)
                        CharacterSaves.SetClusterPassives(CharacterName(player), clusterNext);
                    if (player.Character.DescendancyRow != 0 || descendancyNext.Count > 0)
                        CharacterSaves.SetDescendancy(CharacterName(player), player.Character.DescendancyRow, descendancyNext,
                            expectedRow: player.Character.DescendancyRow, expectedNodes: player.Character.DescendancyNodes);
                    if ((consumeFreeReset || allocate) && HasPassiveFreeReset(player))
                        SetPassiveFreeReset(player, false);
                    return null;
                });
            if (error is null)
            {
                player.Character.Passives = now;
                player.Character.MainAscendancy = ascendancyNow;
                player.Character.DescendancyNodes = descendancyNext;
                if (clusterRefunded.Count > 0) player.Character.SetClusterPassives(clusterNext);
                AscendancyPolicies.SelectionChanged(player);
                player.Character.MasteryEffects = effectsNow;
                player.Character.RefundPoints = refundsNow;
                player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy, now, effectsNow, refundsNow);
                // Also reconciles the ailments on the player with the new stats: a gained or refunded action-speed floor,
                // Changing Seasons reversing a running chill.
                using (new PlayerStatScope(player, fresh: true))
                    RecomputePoolsAndSpeed(player);
                // A passive can change gem qualification without changing the ascendancy provider. Reuse the actual
                // equipment-source reconciliation so invalid direct owners and their durable activation end before the
                // first output can resume. Selection changes keep their separate provider-retirement matrix.
                if (selectionBefore == player.Character.MainAscendancy.Selection)
                    ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                // Retirement can remove an aura or profile that supplied the pools. Clamp from a new snapshot after it.
                using (new PlayerStatScope(player, fresh: true))
                {
                    player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
                    player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
                }
            }
            now = [.. player.Character.Passives];
            effectsNow = new(player.Character.MasteryEffects);
            refundsNow = player.Character.RefundPoints;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} passives {(allocate ? "allocate" : "refund")} [{string.Join(", ", nodes.Select(n => $"{n} {PassivesFor(player).Find(n)?.Name}"))}]" +
            (effectLabel is null ? "" : $" mastery {effectLabel}") + $" ({why}): " +
            (error ?? $"{now.Count} allocated, life {player.Pools.Life}, mana {player.Pools.Mana}" +
                (goldRespec ? $", {cost} gold paid, {gold} left" : "") +
                (refundPoints ? $", {refundsSpent} refund point(s) spent, {refundsNow} left" : "")));
        if (error is null)
        {
            if (goldRespec)
            {
                await Send(player, InstanceEntities.Gold(gold), $"0x02aa gold: {gold} (respec, {cost} paid)");
            }
            await SendCharacterStats(player, PlayerStatChange.Build);
            await Send(player, [], "0x01c1/0x01c2 passive buffs (passives)", atGate: () => ForbiddenPassives.PassiveBuffPresentation(player));
            await SendFortification(player);
            // A refund can lower the maximum life: the current life needs its own 0x1b1 (0x1b3 only carries the maximum).
            Note($"0x01b1 player life {player.PlayerLife} (passives)");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (passives)");
        }
        // Sent either way: on a refusal it puts the client's tree back to the server's.
        await SendPassives(player);
        if (error is null && allocate) await CheckPassiveAchievements(player, now);
        return error;
    }

    // Experience from a kill: added (up to the last level), sent as the Player component's experience (0x2bc; the client
    // derives the level and plays the level up from it), saved, and at a new level the level's stats, life and passive
    // points from current experience and the account's level (Auth set_level, for the character list).
    public static async Task GainExperience(Player player, uint gain, string why, Func<ControlRequest, Task<ControlResponse>>? control = null)
    {
        if (RecordExperienceGain(player, gain) is { } change)
            await CompleteExperienceGain(player, change, why, control);
    }

    // A kill's experience goes to the gems too: every one socketed in an equipped item, in either weapon set, gains 10% of the
    // player's gain (support gems too, a gem in an inactive item, at its last level or over its cap nothing), up to the
    // threshold of the first level whose requirement the character does not meet â€” the gem's level stalls there, as the
    // game's does (the client would level the gem to whatever its experience says, so the experience stops just below that
    // threshold; a gem already past it, after /set_level down, keeps its level and experience and is disabled instead) and
    // the last level's threshold. Written into the gem item inside the socket list â€” the equipped
    // item's own component has no skill gems. Sent as the socket's equipment row 0x00bf item change, the same item id removed
    // and added again (the replace idiom: an addition of a known id alone is dropped as a duplicate, so the client would keep
    // the stale gem), so the client's gem XP bar and tooltip follow; the next save keeps it.
    public static async Task GainGemExperience(Player player, uint gain)
    {
        var (packets, leveled) = CommitGemExperience(player, gain);
        foreach (var packet in packets) await Send(player, packet, "gem experience");
        if (leveled) await SendSkills(player);
    }

    public static (List<byte[]> Packets, bool Leveled) CommitGemExperience(Player player, uint gain,
        List<(byte Row, uint[] Items)>? projectRows = null)
    {
        if (gain == 0 || HardcoreProgressBlocked(player)) return ([], false);
        double gemShare = LeagueFor(player).Rules.GemExperienceMultiplier ?? 1.0;
        int share = LeagueGameplay.GemExperience(gain, gemShare, ref player.Character.GemExperienceCarry);
        return CommitGemShare(player, share, projectRows);
    }

    // A direct gem XP award is already the amount for each eligible gem.
    public static async Task GrantGemExperience(Player player, int share)
    {
        if (HardcoreProgressBlocked(player)) return;
        var (packets, leveled) = CommitGemShare(player, share, null);
        foreach (var packet in packets) await Send(player, packet, "gem experience");
        if (leveled) await SendSkills(player);
    }

    static (List<byte[]> Packets, bool Leveled) CommitGemShare(Player player, int share,
        List<(byte Row, uint[] Items)>? projectRows)
    {
        if (share <= 0) return ([], false);
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var skills = SkillsFor(player);
        int playerLevel = GameEvents.ResolveRequirementLevel(player, player.Pools.Level);
        int corruptedBonus = PlayerStat(player, Stat.CorruptedGemExperienceGainPlusPct);
        Item? lastBlueHost = null;
        int blueBonus = 0;
        int? NextExperience(uint itemId, Item host, ItemSocket socket, out bool levels)
        {
            levels = false;
            var gem = socket.Gem!;
            if (IsInactive(player, itemId) || catalog.ByHash(gem.TypeHash) is not { } baseType || catalog.Gem(baseType) is not { } type) return null;
            // The experience stops one point below the next level's threshold, where the client draws the "+", so a
            // kill never levels a gem: only the player's click (0x31, or Level Up All's 0x32) writes the threshold.
            // A gem already above the highest level the character meets keeps its experience and gains nothing.
            int level = type.Level(gem.GemExperience);
            if (level < 0) return null; // -1 is a corrupted gem over its cap (GemType.Level)
            int effect = type.Variant(gem.GemVariant).Effect;
            int allowed = Math.Min(skills.MaxLevelAt(effect, playerLevel), type.MaxLevel);
            int cap = type.ExperienceFor(Math.Min(level + 1, allowed + 1)) - 1;
            if (gem.GemExperience < 0 || gem.GemExperience >= cap) return null;
            long increased = gem.Corrupted ? corruptedBonus : 0;
            if (gem.Quality > 0)
                increased += skills.QualityStatValue(effect, gem.Quality, Stat.LocalGemExperienceGainPlusPct);
            if (socket.Colour == SocketColour.Blue)
            {
                if (!ReferenceEquals(host, lastBlueHost))
                {
                    lastBlueHost = host;
                    blueBonus = HasBlueSocketXpMod(host, catalog)
                        ? ItemModStats.LocalValue(host, catalog.Mods, Stat.LocalSocketedGemsInBlueSocketsExperienceGainedPlusPct)
                        : 0;
                }
                increased += blueBonus;
            }
            long earned = (long)share * Math.Max(0, 100L + ActorScale.Saturate(increased)) / 100;
            if (earned == 0) return null;
            int nextXp = (int)Math.Min(gem.GemExperience + earned, cap);
            levels = type.Level(nextXp) > level;
            return nextXp;
        }
        // AddExperience caps at one point below the next level's threshold, so kills almost never level a gem;
        // scan once without allocating to detect level-ups and per-gem 0x00c3 divergence before mutating.
        bool mayLevel = false, gemDiverges = false;
        items.AnySocketedGem((itemId, host, socket) =>
        {
            var gem = socket.Gem!;
            if (NextExperience(itemId, host, socket, out bool levels) is not null && levels) mayLevel = true;
            if (!gemDiverges && catalog.ByHash(gem.TypeHash) is { } baseType && catalog.Gem(baseType) is { } type)
            {
                int level = type.Level(gem.GemExperience);
                if (level >= 0 && level < type.MaxLevel)
                {
                    int nextThreshold = type.ExperienceFor(level + 1) - 1;
                    if (gem.GemExperience >= 0 && gem.GemExperience < nextThreshold)
                    {
                        int effect = type.Variant(gem.GemVariant).Effect;
                        if (type.MaxLevel <= 4 && gem.Quality > 0 || IsInactive(player, itemId)
                            || gem.Quality > 0 && skills.QualityStatValue(effect, gem.Quality, Stat.LocalGemExperienceGainPlusPct) != 0)
                            gemDiverges = true;
                        else if (Math.Min(skills.MaxLevelAt(effect, playerLevel), type.MaxLevel) < level)
                            gemDiverges = true;
                    }
                }
            }
            return mayLevel && gemDiverges;
        });
        IReadOnlyList<PlayerSkillSource> sourcesBefore = mayLevel ? CaptureGemSourceRowsLocked(player) : [];
        bool leveled = false;
        var changed = items.ChangeGemExperience(catalog, (itemId, host, socket) =>
        {
            int? xp = NextExperience(itemId, host, socket, out bool levels);
            leveled |= levels;
            return xp;
        });
        if (changed.Count == 0) return ([], false);
        if (leveled || GameServer.Core.Diagnostics.ServerTrace.Projectiles)
            foreach (var (before, after) in changed.SelectMany(c => c.Gems))
            {
                int afterLevel = catalog.GemLevel(after);
                if (afterLevel > catalog.GemLevel(before))
                    Console.WriteLine($"[gateway] {CharacterName(player)}'s {catalog.GemName(after)} levels to {afterLevel}");
                // A plain gain is logged only with the projectile trace: three lines a kill per gem were written under the
                // Monsters lock for every monster an explosion killed.
                else if (GameServer.Core.Diagnostics.ServerTrace.Projectiles)
                    Console.WriteLine($"[gateway] {CharacterName(player)}'s {catalog.GemName(after)} gains experience " +
                        $"+{after.GemExperience - before.GemExperience} ({after.GemExperience}, level {afterLevel})");
            }
        if (leveled)
        {
            using (new PlayerStatScope(player, fresh: true))
            {
                RecomputePoolsAndSpeed(player);
                ReconcileBeastCompanionsLocked(player);
                ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                RefreshVaalSouls(player);
            }
        }
        var packets = new List<byte[]>();
        if (!leveled && !gemDiverges && CanEmitIncrementalGemExperience(player, items, catalog))
        {
            // S→C 0x00c3 distributes the exact share across every eligible socketed gem on equipment without resending
            // full 0x00bf item blobs; when any item would diverge (inactive host, de-level stall, bonus stat or level-up),
            // fall back to full 0x00bf updates below. Deferred output also keeps the rows, sent instead when
            // CommittedGemExperienceStillLands no longer holds.
            packets.Add(InstanceItems.GemExperience((uint)share));
            if (projectRows is null) return (packets, leveled);
        }
        else if (projectRows is null) items.GemRowsResent();
        foreach (var row in changed.GroupBy(c => c.Row))
        {
            uint[] ids = [.. row.Select(c => c.Item.Id)];
            // Accepted output may wait behind a hook/refund/item move. Keep ids for a current row projection.
            if (projectRows is not null) projectRows.Add((row.Key, ids));
            else packets.Add(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                ids, [.. row.Select(c => EnergyBladeItem(player, row.Key, c.Item))]));
        }
        return (packets, leveled);
    }

    // A queued S→C 0x00c3 lands on whichever gems are socketed when it is sent: only while nothing moved or resent them
    // since it was committed (PlayerInventories.GemLayout) does it reach the gems that earned it. An unchanged layout
    // also means no equipped item changed since the commit checked the blue-socket mods, so only the player stats are read again.
    public static bool CommittedGemExperienceStillLands(Player player, long gemLayout) =>
        ItemsOf(player).GemLayout == gemLayout
        && PlayerStat(player, Stat.GemExperienceGainPlusPct) == 0
        && PlayerStat(player, Stat.CorruptedGemExperienceGainPlusPct) == 0;

    // S→C 0x00c3 (0x14217a930) scales the sent XP by player stats 0xd6 / 0xbbd and item stat 0x19f8 (blue sockets),
    // checked only after at least one socketed gem gained XP so non-gem kills stay zero-allocation.
    static bool CanEmitIncrementalGemExperience(Player player, PlayerInventories items, ItemCatalog catalog)
    {
        if (PlayerStat(player, Stat.GemExperienceGainPlusPct) != 0
            || PlayerStat(player, Stat.CorruptedGemExperienceGainPlusPct) != 0) return false;
        foreach (var (_, equipped) in items.EquipmentSnapshot())
            if (HasBlueSocketXpMod(equipped.Item, catalog)) return false;
        foreach (var swapItem in items.Items(PlayerInventories.Weapon2))
            if (HasBlueSocketXpMod(swapItem.Item, catalog)) return false;
        foreach (var swapItem in items.Items(PlayerInventories.Offhand2))
            if (HasBlueSocketXpMod(swapItem.Item, catalog)) return false;
        return true;
    }

    internal static bool EquipmentSlotHasNoGems(Player player, byte row) =>
        ItemsOf(player).EquipmentSnapshot().Any(e => e.Row == row && !IsInactive(player, e.Item.Id)
            && e.Item.Item.Sockets.All(s => s.Gem is null));

    static bool HasBlueSocketXpMod(Item item, ItemCatalog catalog)
    {
        if (item.Sockets.Count == 0) return false;
        foreach (var m in ItemModStats.AllMods(item))
            if (catalog.Mods.ByHash(m.Hash) is { } mod)
                foreach (var s in mod.Stats)
                    if (s.Id == Stat.LocalSocketedGemsInBlueSocketsExperienceGainedPlusPct)
                        return true;
        return false;
    }
}

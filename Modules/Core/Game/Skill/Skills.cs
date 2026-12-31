using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.World;
using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using Progression = GameServer.Core.World.Progression;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;

public static partial class Game
{
    internal readonly record struct GemSkillInfo(ushort Id, int Effect, string Name, int Level, int Quality, uint Gem);

    // The player's granted skills: the default attack with the unarmed weapon's stats and every stat the server set on the
    // player since (a skill's stats include the character's; the client reads the skill's). A gem whose requirements the
    // character does not meet makes its item inactive (EquipmentStatSources) like a worn item the character is too low for,
    // so GemSkillEffects leaves its skill out: the client has nothing to cast. A use that arrives anyway (a stale client) is
    // refused (GemDisabled).
    public static IReadOnlyList<GrantedSkill> PlayerSkills(Player player)
    {
        using var leagueScope = new GameEvents.ItemLeagueScope(player);
        ReconcileBeastCompanionsLocked(player);
        long dynamicRevision = Volatile.Read(ref player.SkillDynamicRevision);
        double now = AreaTime(player);
        var currentStats = PlayerStatValues(player);
        if (FrameStatsOf.TryGetValue(player, out var pendingFrame))
        {
            bool dirty;
            lock (pendingFrame)
            {
                dirty = pendingFrame.SkillsDirty;
                if (dirty) pendingFrame.SkillsDirty = false;
            }
            if (dirty) return BuildPlayerSkills(player, currentStats, now, dynamicRevision);
        }
        if (PlayerSkillsStates.TryGetValue(player, out var state) && ReferenceEquals(player.PlayerSkillsCache, state.Container)
            && TryUpdatePlayerSkills(player, state, currentStats, now, dynamicRevision, out var updated))
            return GatheringLightningSkillRecords(player, updated, now);
        return BuildPlayerSkills(player, currentStats, now, dynamicRevision);
    }

    // The player's stat changes that only altered records, not which skills exist or their inputs. The expensive work
    // (each gem's calculation) is reused unless a player stat it read changed; the record's stat list is replayed over the
    // new player stats otherwise. The stable cache list reference is kept, so this is not a full list rebuild.
    static bool TryUpdatePlayerSkills(Player player, PlayerSkillsState state, IReadOnlyDictionary<uint, int> currentStats,
        double now, long dynamicRevision, out IReadOnlyList<GrantedSkill> skills)
    {
        skills = state.Container.Current;
        ulong dynamicMarks = Interlocked.Exchange(ref player.SkillDynamicChangedMask, 0);
        // CanUpdateSkills covers equipment, passive grants and SkillHooksRevision (including GrantedSkills).
        // A provider's output can also change for just this player without its registration changing.
        if (!state.Inputs.CanUpdateSkills(player, currentStats) || !ExtraSkillsMatch(player, state.ExtraSkills)) return false;
        ulong checkDynamic = SkillDynamic.CheapPollMask | state.Inputs.Dynamic.Conflicts | dynamicMarks;
        // A revision bump with no recorded key (or a mark that raced the exchange) is validated conservatively.
        if ((dynamicMarks == 0 && dynamicRevision != Volatile.Read(ref state.DynamicRevision)) || ActiveSkillsExpired(player))
            checkDynamic = ulong.MaxValue;
        ulong dynamicChanged = state.Inputs.Dynamic.ChangedMask(player, checkDynamic);
        if (state.Inputs.StatsMatch(currentStats) && dynamicChanged == 0)
        {
            state.AdvanceDynamicRevision(dynamicRevision);
            EnsureActiveSkills(player, state);
            return true;
        }
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph) return false;
        var character = new Dictionary<uint, int>(currentStats);
        var finalStats = new Dictionary<uint, int>(character);
        FinalPlayerStatsFrom(player, finalStats);
        var finalChanged = new HashSet<uint>();
        DiffPlayerStats(state.FinalStats, finalStats, finalChanged);
        var changed = new HashSet<uint>(finalChanged);
        DiffPlayerStats(state.CharacterStats, character, changed);
        if (changed.Count == 0 && dynamicChanged == 0)
        {
            state.AdvanceDynamicRevision(dynamicRevision);
            EnsureActiveSkills(player, state);
            return true;
        }
        var rawSources = frame.Outputs.Sources;
        bool sameBaseShape = state.FinalStats.Count == finalStats.Count;
        if (sameBaseShape)
            foreach (uint key in changed)
                if (state.FinalStats.ContainsKey(key) != finalStats.ContainsKey(key)) { sameBaseShape = false; break; }
        var entries = new List<SkillListEntry>(state.Entries.Count);
        bool recordsChanged = false;
        var outer = StatsScope.Value;
        var build = new SkillBuildScope(player, character) { Building = true };
        StatsScope.Value = build;
        bool failed = false;
        List<GrantedSkill>? defaults = null;
        int defaultIndex = 0;
        PanelSourceSnapshot? panelSources = null;
        var finalPairs = new (uint Key, int Value)[finalStats.Count];
        int fi = 0;
        foreach (var (fk, fv) in finalStats) finalPairs[fi++] = (fk, fv);
        IReadOnlyList<(uint, int)> finalList = finalPairs;
        uint[] finalChangedKeys = finalChanged.Count == 0 ? [] : [.. finalChanged];
        var baseSnapshot = new SkillBaseStats(finalStats, finalPairs, state.FinalStats, finalChangedKeys);
        bool rawSourcesSame = rawSources is not null && ReferenceEquals(rawSources, state.RawSources);
        try
        {
            build.FinalReadOnly = finalList;
            build.FinalDictionary = finalStats;
            build.BaseStats = baseSnapshot;
            build.GemInfos = state.Gems;
            foreach (var entry in state.Entries)
            {
                switch (entry.Kind)
                {
                    case SkillListEntryKind.Default:
                    {
                        defaults ??= PlayerDefaultSkills(player, finalList, character, baseSnapshot).ToList();
                        if (defaultIndex >= defaults.Count) { failed = true; break; }
                        var record = defaults[defaultIndex++];
                        if (!ReferenceEquals(record, entry.Record)) recordsChanged = true;
                        entries.Add(new SkillListEntry(SkillListEntryKind.Default, record));
                        break;
                    }
                    case SkillListEntryKind.Gem:
                    {
                        bool affected = entry.Deps!.Affected(changed) || entry.Deps.AffectedDynamic(dynamicChanged);
                        if (affected)
                        {
                            panelSources ??= PanelSources(player, graph.ValuesBefore((int)PlayerStatStep.TailPanels));
                            var result = ComputeGemSkill(player, entry.Gem, finalStats, character, panelSources,
                                state.Inputs.RecoveryWaivesManaCost, state.Inputs.Cosmetics, state.Gems, build);
                            if (result is null) { failed = true; break; }
                            entries.Add(new SkillListEntry(result.Info, result.Record, result.Deps, result.Log,
                                result.LocalKeys, result.Overlay, result.Supported));
                            recordsChanged = true;
                        }
                        else if (ChangedTouchesBase(entry, changed))
                        {
                            var record = entry.Overlay is { } overlay
                                ? entry.Record with { Stats = new OverlaySkillStats(baseSnapshot, overlay) }
                                : sameBaseShape
                                    ? UpdateRecordStats(entry.Record, changed, entry.LocalKeys!, finalStats)
                                    : entry.Record with { Stats = SkillStatMap.Replay(finalStats, entry.Log!) };
                            entries.Add(new SkillListEntry(entry.Gem, record, entry.Deps!, entry.Log!, entry.LocalKeys!, entry.Overlay, entry.Supported));
                            recordsChanged = true;
                        }
                        else entries.Add(entry);
                        break;
                    }
                    case SkillListEntryKind.Extra:
                        entries.Add(entry);
                        break;
                    case SkillListEntryKind.Sentinel:
                    {
                        // SentinelSourceSkills mirrors a regular gem from the same socket, with its own id and parent.
                        // The socket layout was checked above. Mirror the parent's updated stats as well.
                        if (entry.Record.Parent is not { } parent
                            || entries.Find(e => e.Kind == SkillListEntryKind.Gem && e.Record.Id == parent.Skill) is not { } source)
                            return false;
                        entries.Add(new(SkillListEntryKind.Sentinel, source.Record with { Id = entry.Record.Id, Parent = parent }));
                        recordsChanged = true;
                        break;
                    }
                    default:
                        failed = true;
                        break;
                }
                if (failed) break;
            }
            if (failed || entries.Count != state.Entries.Count || defaultIndex != state.DefaultCount)
            {
                failed = true;
                return false;
            }
        }
        finally
        {
            build.Active = false;
            StatsScope.Value = outer;
        }
        if (failed) return false;
        IReadOnlyList<GrantedSkill> snapshot = skills;
        if (recordsChanged)
        {
            var records = new GrantedSkill[entries.Count];
            for (int i = 0; i < entries.Count; i++) records[i] = entries[i].Record;
            snapshot = records;
            state.Container.Set(records);
        }
        skills = snapshot;
        ulong dynamicMask = 0;
        foreach (var entry in entries)
            if (entry.Deps is { } deps) dynamicMask |= deps.DynamicMask;
        var nextDynamic = SkillDynamicSnapshot.Merge(state.Inputs.Dynamic, player, dynamicMask,
            build.DynamicDraftMask, build.DynamicDraft, build.DynamicDraftConflict);
        var nextInputs = state.Inputs with { Stats = character, Pools = player.Pools, Dynamic = nextDynamic };
        long nextDynamicRevision = Math.Max(dynamicRevision, Volatile.Read(ref state.DynamicRevision));
        PlayerSkillsStates.AddOrUpdate(player, new PlayerSkillsState
        {
            Inputs = nextInputs,
            Container = state.Container,
            CharacterStats = character,
            FinalStats = finalStats,
            FinalList = finalList,
            Entries = entries,
            Gems = state.Gems,
            DefaultCount = defaultIndex,
            DynamicRevision = nextDynamicRevision,
            ExtraSkills = state.ExtraSkills,
            RawSources = rawSources ?? state.RawSources,
        });
        KeepActiveSkillsUpdate(player, finalList, finalStats, finalChanged, entries, state, rawSourcesSame,
            nextDynamic, nextDynamicRevision);
        player.PlayerSkillsAt = now;
        return true;
    }

    // A base stat value change keeps the record's stat list order: only the changed values are replaced. A change to
    // keys the skill added/removed leaves its record untouched (ChangedTouchesBase skips it).
    static GrantedSkill UpdateRecordStats(GrantedSkill record, HashSet<uint> changed, HashSet<uint> localKeys,
        IReadOnlyDictionary<uint, int> finalStats)
    {
        var before = record.Stats!;
        var next = new (uint Key, int Value)[before.Count];
        for (int i = 0; i < before.Count; i++) next[i] = before[i];
        foreach (uint key in changed)
        {
            if (localKeys.Contains(key)) continue;
            int value = finalStats.GetValueOrDefault(key);
            for (int i = 0; i < next.Length; i++)
                if (next[i].Key == key) { next[i] = (key, value); break; }
        }
        return record with { Stats = next };
    }

    static bool ChangedTouchesBase(SkillListEntry entry, HashSet<uint> changed)
    {
        foreach (uint id in changed)
            if (!entry.LocalKeys!.Contains(id)) return true;
        return false;
    }

    // Update the ActiveSkillSet (the server uses' view) after an incremental stat update, including a recomputed gem's
    // SupportedGem when its resolution changed.
    static void KeepActiveSkillsUpdate(Player player, IReadOnlyList<(uint, int)> final,
        Dictionary<uint, int> finalMap, HashSet<uint>? finalChanged, List<SkillListEntry> entries,
        PlayerSkillsState state, bool preserveCaches, SkillDynamicSnapshot dynamic, long dynamicRevision)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph) return;
        var items = ItemsOf(player);
        long itemChanges = items.Changes, gemContent = items.GemContent;
        if (!ReferenceEquals(items, frame.Items) || itemChanges != frame.ItemChanges || gemContent != frame.GemContent
            || state.Inputs.SkillHooksRevision != GameHooks.SkillHooksRevision) return;
        var validity = DynamicValidityOf(player, dynamic);
        int ownAuraRestriction = OwnAuraRestrictionValue(player, frame.Outputs.Sources ?? state.RawSources);
        // CanUpdateSkills validated the equipment. A new inventory revision can leave that equipment identical,
        // e.g. swapping twice before Stats. Recreate the use caches under the validated revision in that case.
        if (!ActiveSkillSets.TryGetValue(player, out var set) || !set.MatchesInputs(player, items)
            || set.SkillHooksRevision != state.Inputs.SkillHooksRevision)
        {
            var supported = new Dictionary<ushort, SupportedGem>();
            foreach (var entry in entries)
                if (entry is { Kind: SkillListEntryKind.Gem, Gem.Id: var id, Supported: { } gem }) supported[id] = gem;
            var gems = state.Gems.Select(g => (g.Id, g.Effect, g.Name, g.Level, g.Quality, g.Gem)).ToArray();
            ActiveSkillSets.AddOrUpdate(player, new ActiveSkillSet(graph.Values, GemEligibility.Of(player), items, itemChanges, gemContent,
                state.Inputs.SkillHooksRevision, gems, supported, final, dynamic, dynamicRevision, validity, ownAuraRestriction));
            return;
        }
        Dictionary<ushort, SupportedGem>? changed = null;
        for (int i = 0; finalChanged is not null && i < entries.Count; i++)
        {
            var after = entries[i];
            if (after.Kind != SkillListEntryKind.Gem || after.Supported is not { } gem) continue;
            var before = state.Entries.Count == entries.Count ? state.Entries[i] : null;
            if (before is not null && ReferenceEquals(before.Supported, gem)) continue;
            changed ??= new(set.Supported);
            changed[after.Gem.Id] = gem;
        }
        if (ReferenceEquals(set.Values, graph.Values) && changed is null
            && ReferenceEquals(set.Dynamic, dynamic) && set.DynamicRevision == dynamicRevision
            && set.DynamicValidity == validity && set.OwnAuraRestrictionVal == ownAuraRestriction) return;
        ActiveSkillSets.AddOrUpdate(player, set.WithValues(graph.Values, final, finalMap, finalChanged,
            changed, preserveCaches, dynamic, dynamicRevision, validity, ownAuraRestriction));
    }

    // The stat phase's cache-hit path: the ActiveSkillSet keeps current for server uses, even before its first build in
    // a frame (the initial off-frame build created only the published cache).
    static void EnsureActiveSkills(Player player, PlayerSkillsState state) =>
        KeepActiveSkillsUpdate(player, state.FinalList, state.FinalStats, null, state.Entries, state, false,
            state.Inputs.Dynamic, Volatile.Read(ref state.DynamicRevision));

    static GemSkillResult? ComputeGemSkill(Player player, GemSkillInfo info, IReadOnlyDictionary<uint, int> baseStats,
        IReadOnlyDictionary<uint, int> characterInputs, PanelSourceSnapshot panelSources, bool freeManaFromRecovery,
        IReadOnlyDictionary<string, CharacterSaves.SavedCosmetic> cosmetics, GemSkillInfo[] gems, SkillBuildScope build)
    {
        var tracker = new SkillStatTracker();
        var trackedPlayer = new TrackedStatMap(baseStats, tracker);
        var trackedCharacter = new TrackedStatMap(characterInputs, tracker);
        build.SetCharacterOverride(trackedCharacter);
        build.SetTracker(tracker);
        var outerTracker = SkillDynamic.Tracker;
        var outerScope = SkillDynamic.Scope;
        SkillDynamic.Tracker = tracker;
        SkillDynamic.Scope = build;
        try
        {
            var record = BuildGemSkill(player, info, trackedPlayer, baseStats, trackedCharacter, panelSources,
                freeManaFromRecovery, cosmetics, gems, build, tracker, out var stats, out var overlay);
            if (record is null) return null;
            tracker.Read(OwnAuraRestriction.BaseDisabled);
            tracker.Read(OwnAuraRestriction.HeraldOfDoom);
            tracker.Read(OwnAuraRestriction.Disabled);
            tracker.Read(Stat.CurrentMomentum);
            tracker.Read(Stat.BaseCurrentMomentum);
            build.TryGetSupported(info.Id, out var supported);
            return new GemSkillResult(info, record, tracker, stats!.Log, stats.LocalKeys, overlay, supported);
        }
        finally
        {
            SkillDynamic.Tracker = outerTracker;
            SkillDynamic.Scope = outerScope;
            build.SetCharacterOverride(null);
            build.SetTracker(null);
        }
    }

    static IReadOnlyList<GrantedSkill> BuildPlayerSkills(Player player, IReadOnlyDictionary<uint, int> currentStats, double now,
        long dynamicRevision)
    {
        Interlocked.Exchange(ref player.SkillDynamicChangedMask, 0);
        var inputs = SkillSnapshotInputs.Capture(player, currentStats);
        // One build reads one snapshot of the character's stats, final stats and supported gems: every gem's cast time,
        // hit, crit and panel rows used to recompute them (CharacterPlayerStats, FinalPlayerStats, SupportedSkill) five or
        // six times per gem, 180-270 ms per build in the Debug server, inside the send gate. The snapshot also captures
        // the panel's raw sources for the selected-skill aliases (GemSkills).
        var character = CachedPlayerStats(player, out _, out var panelSources, capturePanelSources: true);
        var outer = StatsScope.Value;
        var build = new SkillBuildScope(player, character) { Building = true, CapturedGems = [] };
        StatsScope.Value = build;
        try
        {
            var playerStats = FinalPlayerStatsFrom(player, new(character)).ToList();
            var finalStats = new Dictionary<uint, int>(playerStats.Count);
            var finalPairs = new (uint Key, int Value)[playerStats.Count];
            for (int i = 0; i < playerStats.Count; i++)
            {
                var (key, value) = playerStats[i];
                finalStats[key] = value;
                finalPairs[i] = (key, value);
            }
            var baseSnapshot = new SkillBaseStats(finalStats, finalPairs, null, null);
            build.Final = playerStats;
            build.FinalDictionary = finalStats;
            build.BaseStats = baseSnapshot;
            var defaultSkills = PlayerDefaultSkills(player, playerStats, character, baseSnapshot).ToList();
            var gemSkills = GemSkills(player, playerStats, character, panelSources!).ToList();
            var dynamicSnapshot = build.DynamicSnapshot();
            // A full build already recomputed every gem as it read it. Keep a fresh conflict for one validation pass,
            // but never let the same conflict stay dirty across repeated full builds.
            ulong priorConflicts = PlayerSkillsStates.TryGetValue(player, out var priorSkills) ? priorSkills.Inputs.Dynamic.Conflicts : 0;
            if (dynamicSnapshot.Conflicts != 0) dynamicSnapshot = dynamicSnapshot.WithoutConflicts(priorConflicts);
            inputs = inputs with { Dynamic = dynamicSnapshot };
            var gemResults = build.CapturedGems!;
            var extraSkills = GameEvents.ExtraSkills(player);
            var skills = new List<GrantedSkill>(defaultSkills.Count + gemSkills.Count + extraSkills.Count + 4);
            skills.AddRange(defaultSkills);
            skills.AddRange(gemSkills);
            skills.AddRange(extraSkills);
            var sentinel = SentinelSourceSkills(player, skills).ToArray();
            skills.AddRange(sentinel);
            var entries = new List<SkillListEntry>(skills.Count);
            foreach (var skill in defaultSkills) entries.Add(new(SkillListEntryKind.Default, skill));
            foreach (var result in gemResults)
                entries.Add(new SkillListEntry(result.Info, result.Record, result.Deps, result.Log, result.LocalKeys, result.Overlay, result.Supported));
            foreach (var skill in extraSkills) entries.Add(new SkillListEntry(SkillListEntryKind.Extra, skill));
            foreach (var skill in sentinel) entries.Add(new SkillListEntry(SkillListEntryKind.Sentinel, skill));
            var container = new SkillListSnapshot();
            container.Set(skills);
            player.PlayerSkillsCache = container;
            player.PlayerSkillsAt = now;
            KeepActiveSkills(player, build, playerStats, dynamicSnapshot, dynamicRevision);
            FrameStatsOf.TryGetValue(player, out var frame);
            PlayerSkillsStates.AddOrUpdate(player, new PlayerSkillsState
            {
                Inputs = inputs,
                Container = container,
                CharacterStats = character,
                FinalStats = finalStats,
                FinalList = playerStats,
                Entries = entries,
                Gems = build.GemInfos ?? [],
                DefaultCount = defaultSkills.Count,
                DynamicRevision = dynamicRevision,
                ExtraSkills = extraSkills,
                RawSources = frame?.Outputs.Sources,
            });
            return GatheringLightningSkillRecords(player, skills, now);
        }
        finally { build.Active = false; StatsScope.Value = outer; }
    }

    // A fresh mutable copy of the player's final stats, without recording reads of a tracking view.
    static Dictionary<uint, int> FinalStatsCopyUntracked(Player player) =>
        BuildScopeOf(player) is { Building: true, FinalDictionary: { } final }
            ? new Dictionary<uint, int>(final)
            : FinalPlayerStats(player).ToDictionary(v => v.Item1, v => v.Item2);

    // The final player stats as a map for a skill calculation: the build's own final map through a dependency-tracking
    // view when one is running, otherwise a fresh snapshot copy as before.
    static IReadOnlyDictionary<uint, int> FinalStatView(Player player, SkillStatTracker? tracker)
    {
        if (BuildScopeOf(player) is { Building: true, FinalDictionary: { } final } scope
            && (tracker ?? scope.CurrentTracker) is { } track)
            return new TrackedStatMap(final, track);
        return FinalPlayerStats(player).ToDictionary(v => v.Item1, v => v.Item2);
    }

    /// <summary>Whether two published inactive sets (<see cref="InactiveItems"/>) hold the same items.
    /// <see cref="CharacterStatSources"/> replaces the set even on a cache hit, so its identity alone says nothing.</summary>
    static bool SameInactiveItems(IReadOnlySet<uint>? known, IReadOnlySet<uint>? current) =>
        ReferenceEquals(known, current) || known is not null && current is not null && known.SetEquals(current);

    readonly record struct GemEligibility(int Passives, HashSet<ushort> Clusters, int Tattoos, int Level,
        string Stance, int StanceRevision, int Auras)
    {
        public static GemEligibility Of(Player player) => new(player.PassiveRevision, player.Character.ClusterPassives,
            player.Character.TattooRevision, player.Pools.Level, player.Stance, player.StanceRevision, player.Auras.Count);
    }

    /// <summary>The PlayerSkills build running on this flow: what it computed once and reuses instead of recomputing.</summary>
    public sealed class SkillBuildScope(Player player, Dictionary<uint, int>? stats = null)
    {
        IReadOnlyDictionary<uint, int>? character = stats;
        public Player Player => player;
        public volatile bool Active = true;
        /// <summary>The one character snapshot of this flow's work: a client message's whole validation, payment and
        /// launch, or one PlayerSkills build. Built on the first read, so a message that reads no stats pays nothing.
        /// (2026-11-05: a cast message built it five or six times, and 154 builds a second cost a full core.)
        /// In an area's frames that is the graph's last Stats phase (a change made in this flow reaches the stats, and the
        /// client, in the next one); off them a fresh build.</summary>
        internal IReadOnlyDictionary<uint, int>? CharacterOverride;
        internal SkillStatTracker? CurrentTracker;
        internal IReadOnlyDictionary<uint, int>? FinalDictionary;
        internal SkillBaseStats? BaseStats;
        internal (ushort SkillId, SkillStatTracker? Tracker, IReadOnlyDictionary<uint, int>? Stats) CachedSupportedStats;
        public IReadOnlyDictionary<uint, int> Stats => CharacterOverride ?? (character ??= PlayerStatValues(player));
        internal IReadOnlyDictionary<uint, int>? CharacterSnapshot => CharacterOverride ?? character;
        internal void SetCharacterOverride(IReadOnlyDictionary<uint, int>? next) => CharacterOverride = next;
        internal void SetTracker(SkillStatTracker? next)
        {
            CurrentTracker = next;
            CachedSupportedStats = default;
        }
        public List<(uint, int)>? Final;
        internal IReadOnlyList<(uint, int)>? FinalReadOnly;
        Dictionary<ushort, SupportedGem>? supported;
        Dictionary<(ushort Id, SkillStatTracker? Tracker), SupportedGem>? buildSupported;
        public Dictionary<ushort, SupportedGem> Supported => supported ??= [];
        internal Dictionary<(ushort Id, SkillStatTracker? Tracker), SupportedGem> BuildSupported =>
            buildSupported ??= [];
        internal bool HasSupported => supported is { Count: > 0 };
        internal bool TryGetSupported(ushort id, out SupportedGem? value)
        {
            if (supported is not null) return supported.TryGetValue(id, out value);
            value = null;
            return false;
        }
        /// <summary>The PlayerSkills build itself (not a message's scope): it works every skill out anew.</summary>
        public bool Building;
        internal SkillSourceSnapshot? SkillSources;
        internal IReadOnlyDictionary<uint, int>? GemSources;
        internal long GemSourcesAt;
        internal IReadOnlyDictionary<uint, int>? RawSources;
        internal PlayerInventories? RawSourcesItems;
        internal long RawSourcesItemChanges, RawSourcesGemContent, RawSourcesRevision;
        internal long RawSourcesFlaskUses, RawSourcesOutsideRuns;
        internal int RawSourcesLevel, RawSourcesThread;
        internal HashSet<ushort>? RawSourcesClusters;
        /// <summary>The build's gem skills (GemSkillEffects), kept with the skills (ActiveSkills).</summary>
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[]? Gems;
        internal GemSkillInfo[]? GemInfos;
        internal List<GemSkillResult>? CapturedGems;
        internal PlayerInventories? GemsItems;
        internal long GemsItemChanges, GemsContent, GemsHooks;
        internal IReadOnlySet<uint>? GemsInactive;
        GemEligibility eligibility;
        internal int GemsAscendancyCount;
        internal int GemsDescendancyCount;

        // A projectile or reservation batch can span an equipment edit. The fallback skill list,
        // resolved supports and socketed curses all belong to the same inputs.
        internal void CheckGemInputs(PlayerInventories items, IReadOnlySet<uint>? inactive)
        {
            var character = Player.Character;
            var current = GemEligibility.Of(Player);
            if (ReferenceEquals(GemsItems, items) && GemsItemChanges == items.Changes && GemsContent == items.GemContent
                && GemsHooks == GameHooks.SkillHooksRevision
                && SameInactiveItems(GemsInactive, inactive)
                && eligibility == current && GemsAscendancyCount == character.MainAscendancy.Allocated.Count
                && GemsDescendancyCount == character.DescendancyNodes.Count) return;
            if (GemsItems is not null)
            {
                Gems = null;
                GemSources = null;
                RawSources = null;
                SkillSources = null;
                supported?.Clear();
                ScopedHitHexes.Remove(this);
            }
            GemsItems = items;
            GemsItemChanges = items.Changes;
            GemsContent = items.GemContent;
            GemsHooks = GameHooks.SkillHooksRevision;
            GemsInactive = inactive;
            eligibility = current;
            GemsAscendancyCount = character.MainAscendancy.Allocated.Count;
            GemsDescendancyCount = character.DescendancyNodes.Count;
        }

        /// <summary>The build's own-aura restriction (OwnAuraRestrictionValue): every gem's record publishes the same
        /// value, and each read summed the item-stat sources again (2026-12-05: 7% of a fighting Gateway's CPU).</summary>
        public int? OwnAuraRestriction;
        internal long[]? DynamicDraft;
        internal ulong DynamicDraftMask;
        internal ulong DynamicDraftConflict;

        internal void RecordDynamic(int key, long value)
        {
            var draft = DynamicDraft ??= new long[(int)SkillDynamicKey.Count];
            ulong bit = 1UL << key;
            if ((DynamicDraftMask & bit) != 0 && draft[key] != value) DynamicDraftConflict |= bit;
            draft[key] = value;
            DynamicDraftMask |= bit;
        }

        internal SkillDynamicSnapshot DynamicSnapshot() =>
            SkillDynamicSnapshot.FromDraft(DynamicDraftMask, DynamicDraft, DynamicDraftConflict);
    }

    static int BuildOwnAuraRestriction(Player player) => BuildScopeOf(player) is { Building: true } build
        ? build.OwnAuraRestriction ??= OwnAuraRestrictionValue(player) : OwnAuraRestrictionValue(player);

    public static readonly AsyncLocal<SkillBuildScope?> StatsScope = new();

    /// <summary>One character snapshot for this flow's work (<c>using var</c> scope). A client message's validation,
    /// payment and launch reuse the first build; a fresh one starts outside any scope. Nested scopes keep the outermost.</summary>
    public readonly struct PlayerStatScope : IDisposable
    {
        readonly SkillBuildScope? outer;
        readonly SkillBuildScope? owned;
        public PlayerStatScope(Player player, bool fresh = false)
        {
            outer = StatsScope.Value;
            owned = fresh || outer is null || !outer.Active || !ReferenceEquals(outer.Player, player) ? new(player) : null;
            if (owned is not null) StatsScope.Value = owned;
        }
        public void Dispose()
        {
            // AsyncLocal restoration affects only this flow. A frame loop or delayed action can retain the same
            // scope, so retire its snapshot too. Native attack timing reads the current skill stats (0x141b58740).
            // Idempotent so a `using var` scope can also be disposed eagerly before an await without corrupting later scopes.
            if (owned is null || !owned.Active) return;
            owned.Active = false;
            StatsScope.Value = outer;
        }
    }

    public static SkillBuildScope? BuildScopeOf(Player player) =>
        StatsScope.Value is { Active: true } scope && ReferenceEquals(scope.Player, player) ? scope : null;

    internal static void RemoveLocalThresholdBonuses(List<(uint Key, int Value)> stats, IReadOnlyDictionary<uint, int> bonuses)
    {
        // Only full wire snapshots need this adjustment. Skill calculations retain the entire projection.
        for (int i = stats.Count - 1; i >= 0; i--)
        {
            var (key, value) = stats[i];
            if (!bonuses.TryGetValue(key, out int local)) continue;
            if (value == local) stats.RemoveAt(i);
            else stats[i] = (key, value - local);
        }
    }

    // The player's stats as the server sets them: what /set_stat set, then the attack's final values computed from them
    // (the client derives nothing itself: 11-skills.md §4). They are the player's whole list in the Stats component
    // (AreaStats), which writes what changed at the frame's start; nothing is sent here.
    public static byte[] PublishPlayerStats(Player player)
    {
        RefreshSingleUseCooldowns(player);
        var stats = ClientStats(player, FinalPlayerStats(player).ToList());
        if (player.StatSourcesCache?.ThresholdBonuses is { } bonuses) RemoveLocalThresholdBonuses(stats, bonuses);
        if (RecoveryFlaskWaivesManaCost(player)) PublishFlag(Stat.NoManaCost);
        if (KiaraImmunityAt(player, AreaTime(player)))
            foreach (uint flag in KiaraClientImmunities) PublishFlag(flag);
        void PublishFlag(uint flag)
        {
            int index = stats.FindIndex(row => row.Item1 == flag);
            if (index < 0) stats.Add((flag, 1));
            else if (stats[index].Item2 == 0) stats[index] = (flag, 1);
        }
        if (!player.CanPublishToArea) return [];
        player.Area.Stats.SetAllForPlayer(player, stats);
        RefreshPeerScale(player, stats.Single(s => s.Item1 == ActorScale.Final).Item2);
        // The ground around a stationary player follows the stats the client was told (the stat presentations).
        int Sent(uint key) => stats.FirstOrDefault(s => s.Item1 == key).Item2;
        player.FlaskGrounds.Configure(FlaskGrounds.StationaryRadius(Sent), Sent(FlaskGrounds.LingerStat),
            Sent(FlaskGrounds.ProfaneLingerStat));
        // So do the player's debuffs on monsters (EnemyDebuffsTick): his passives' enemy auras and his taunt's increase.
        player.EnemyDebuffs = new(Sent(Stat.TauntedEnemiesDamageTakenPlusPct));
        return [];
    }

    public const uint LowestAttributeDamage = Stat.DamagePlusPctPer5OfYourLowestAttribute;
    public static readonly (uint Conditional, uint Plain, uint Higher, uint Lower)[] AttributeAilmentConditions =
    [
        (Stat.CannotBeIgnitedWithStrengthHigherThanDex, Stat.CannotBeIgnited, Stat.Strength, Stat.Dexterity),
        (Stat.CannotBeFrozenWithDexHigherThanInt, Stat.CannotBeFrozen, Stat.Dexterity, Stat.Intelligence),
        (Stat.CannotBeShockedWithIntHigherThanStrength, Stat.CannotBeShocked, Stat.Intelligence, Stat.Strength),
    ];

    public static IEnumerable<(uint, int)> FinalPlayerStats(Player player)
    {
        var buildScope = BuildScopeOf(player);
        if (buildScope is not { Building: true } && CurrentActiveSkills(player) is { } current)
            return current.Final ??= [.. FinalPlayerStatsCore(player)];
        if (buildScope is not { } scope) return FinalPlayerStatsCore(player);
        if (scope.FinalReadOnly is { } ro) return ro;
        return [.. scope.Final ??= [.. FinalPlayerStatsCore(player)]];
    }

    public static IEnumerable<(uint, int)> FinalPlayerStatsCore(Player player) =>
        FinalPlayerStatsFrom(player, new Dictionary<uint, int>(CharacterPlayerStats(player)));

    // The final stats from a character snapshot already worked out (PlayerSkills reuses its own).
    public static IEnumerable<(uint, int)> FinalPlayerStatsFrom(Player player, Dictionary<uint, int> stats)
    {
        KeepExpandedInventoryVisible(player, stats);
        // Both hands' native weapon types and whether they dual wield (a value /set_stat set stays). The client derives none
        // of them from network stats: quivers need a bow's 9 in the main hand, and without is_dual_wielding it held 1,
        // which greyed out Shield Charge beside a one-handed weapon (13-items.md "Client weapon-type stats").
        var mainHand = ActiveMainHand(player);
        int mainType = WeaponTypeStats.Of(mainHand?.Type?.Class);
        int offType = WeaponTypeStats.Of(OffHandForAttack(mainHand, ActiveOffHand(player), ItemsFor(player))?.Type?.Class);
        if (Stat.MainHandWeaponType is var mainTypeKey) stats.TryAdd(mainTypeKey, mainType);
        if (Stat.OffHandWeaponType is var offTypeKey) stats.TryAdd(offTypeKey, offType);
        if (Stat.IsDualWielding is var dualKey)
            stats.TryAdd(dualKey, WeaponTypeStats.IsDualWielding(mainType, offType,
                stats.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0
                && stats.GetValueOrDefault(Stat.UnarmedCountsAsDualWielding) != 0) ? 1 : 0);
        // Both hands' weapon stats. A dual-wielded attack swings the off hand as well, and the client sets that strike's
        // weapon up from the off hand's own final stats (it derives nothing itself, 11-skills.md §4).
        foreach (var (k, v) in WeaponStats(player, WeaponOf(player, mainHand), stats)) stats[k] = v;
        AddClientCosmeticStats(player, stats);
        foreach (var build in GameEvents.FinalStatsBuilding.For(player)) build(player, stats);
        return stats.Select(kv => (kv.Key, kv.Value));
    }

    // The main hand's final weapon stats and, when the off hand holds a weapon, the off hand's too (off_hand_… instead of
    // main_hand_…). Until issue #167 the Gateway sent no off-hand stat at all, so the second weapon of a dual-wielded attack
    // had no attack time, damage or reach on the client; the off-hand animation of a Holy Strike on the ground then ran
    // with a null animation set and the next action crashed (0x141c9b351, AnimationController+0x180 = 0). Frida 2026-10-25:
    // while it creates the attack action the client reads off_hand_minimum/maximum_attack_distance.
    // Each hand's local speed is already in its own duration; both receive only the character's shared speed bucket.
    public static List<(uint, int)> WeaponStats(Player player, SkillCatalog.Unarmed weapon,
        IReadOnlyDictionary<uint, int> stats) => WeaponStats(player, weapon, stats, null);

    static List<(uint, int)> WeaponStats(Player player, SkillCatalog.Unarmed weapon,
        IReadOnlyDictionary<uint, int> stats, int? defaultMainHandSpeed)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        var equipped = WeaponProfileFor(player, activeSet: true);
        var selected = AttackWeaponProfile(equipped, weapon);
        var conversion = SupportedAttackDamage.WithWeaponGains(DamageStats.Conversion(stats, Stats, attack: true), weapon, Get);
        var accuracy = OrdinaryAccuracy(player, stats, weapon.LocalSources);
        var mainHit = AttackHitConverted(weapon, stats, MeleeAttack(player), conversion, accuracy);
        int mainCritChance = CriticalProhibitedBy(stats, attack: true, own: null)
            ? 0 : HandAttackCriticalChance(player, AttackHand.Main, stats);
        int baseMultiplier = AttackCriticalMultiplier(player, stats);
        long mainFamilyMultiplier = selected == equipped ? 0
            : AttackFamilyCriticalMultiplier(selected, Get) - AttackFamilyCriticalMultiplier(equipped, Get);
        int mainCritMultiplier = mainFamilyMultiplier == 0 ? baseMultiplier
            : CriticalHitMultiplier((long)baseMultiplier + mainFamilyMultiplier, stats);
        double damageFactor = CriticalStrikePolicy.DamageFactor(stats, mainCritChance, mainCritMultiplier,
            CriticalExtraRollsFor(player, stats),
            accuracy.Chance(Monsters.BaseEvasion(player.Pools.Level) ?? 0, false, false));
        int baseSpeed = weapon.IncreasedAttackSpeed(stats);
        int mainSpeed = defaultMainHandSpeed ?? DefaultMainHandFamilySpeedPct(player, equipped, weapon, stats, baseSpeed);
        var mainStats = mainSpeed != baseSpeed
            ? new Dictionary<uint, int>(stats) { [Stat.MainHandAttackSpeedPlusPct] = mainSpeed } : stats;
        var list = weapon.Stats(mainStats, mainHit, damageFactor).ToList();
        AddHand(mainHit, "main_hand");
        if (EquippedOffhandWeaponFor(player) is { } off)
        {
            var offConversion = SupportedAttackDamage.WithWeaponGains(DamageStats.Conversion(stats, Stats, attack: true), off, Get);
            var offHit = AttackHitConverted(off, stats, MeleeAttack(player), offConversion, new(WeaponAccuracyFor(player, off, stats)));
            // Undeniable's off-hand accuracy too, as the default attack's timing (DefaultAttackSeconds) counts it.
            int offSpeed = DefaultOffHandAttackSpeedPct(player.Pools, equipped, off,
                stats, baseSpeed, AccuracyAttackSpeedDelta(player, stats, off, null, effect: -1),
                includeUnarmedMelee: defaultMainHandSpeed is not null);
            double offMultiplier = OffHandRunegraftSpeedMultiplier(stats);
            double offSeconds = DualWieldPanel.OffHandSeconds(off, offSpeed) / offMultiplier;
            list.AddRange(off.OffStats(stats, offHit,
                offHandAttackSpeedPct: SkillAttackTiming.FinalSpeedPercent(offSpeed, offMultiplier)));
            AddHand(offHit, "off_hand");
            if (OffhandWeaponFor(player) is not null)
            {
                // The hands alternate: the panel's per-use, per-second and attacks-per-second rows average both, each hand
                // weighted by its own critical chance and chance to hit (the Off Hand rows, OffHandPanelStats).
                var (perUse, perSecond, attacksPerSecond) = DualWieldPanel.Average(mainHit, weapon.AttackSeconds(mainStats),
                    offHit, offSeconds, damageFactor,
                    OffHandDamageFactor(player, stats, n => n is var key ? stats.GetValueOrDefault(key) : 0, own: null));
                Put(Stat.DisplayHundredTimesDamagePerSkillUse, perUse);
                Put(Stat.HundredTimesDamagePerSecond, perSecond);
                Put(Stat.HundredTimesAttacksPerSecond, attacksPerSecond);
            }
        }
        return list;

        void Put(uint key, int value)
        {
            int index = list.FindIndex(s => s.Item1 == key);
            if (index >= 0) list[index] = (key, value);
            else list.Add((key, value));
        }

        void AddHand(GameServer.Core.World.DamagePacket hit, string hand)
        {
            foreach (var (stat, value) in PanelStats.HandDamage(hit, hand))
                if (stat is var key) Put(key, value);
        }
    }

    // The off hand's critical-weighted, hit-chance-weighted damage factor for the dual-wield average, from the Off Hand
    // rows already worked out (OffHandPanelStats; rows: the published ones, or a selected gem's); null when no off hand
    // is swung, so the average falls back to the main hand's factor.
    public static double? OffHandDamageFactor(Player player, IReadOnlyDictionary<uint, int> playerStats, Func<uint, int> rows,
        IReadOnlyDictionary<uint, int>? own)
    {
        if (rows(Stat.SkillUsesOffHand) == 0) return null;
        return CriticalStrikePolicy.DamageFactor(playerStats, CriticalProhibitedBy(playerStats, attack: true, own) ? 0 : rows(Stat.OffHandCriticalStrikeChance),
            rows(Stat.OffHandCriticalStrikeMultiplier), CriticalExtraRollsFor(player, playerStats, own), rows(Stat.OffHandChanceToHitPct));
    }

    public static AttackAccuracyProfile OrdinaryAccuracy(Player player, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int>? local) =>
        OrdinaryAccuracy(SkillsFor(player), SkillEffectId(player, SkillCatalog.FirstSkillId), player.Pools, stats, local)
            with { Rating = HandAccuracy(player, AttackHand.Main, stats) };

    // From the default attack's GrantedEffects Id (SkillEffectId of the first skill) and the pools as read once.
    public static AttackAccuracyProfile OrdinaryAccuracy(SkillCatalog skills, string? attackEffectId, CharacterStats.Pools pools,
        IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int>? local)
    {
        int effect = attackEffectId is { } id ? skills.EffectRow(id) : -1;
        var own = skills.EffectStats(effect, 1).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        return AttackAccuracyProfile.From(pools, stats, Stats, own, local);
    }

    // The player's stats (PlayerStatSteps.cs): in an area's frames the stat graph's last step.
    public static IReadOnlyDictionary<uint, int> CharacterPlayerStats(Player player)
    {
        // Not to be changed: in an area's frames the stat graph's own values (a caller that changes them copies them).
        if (BuildScopeOf(player) is { } scope) return scope.Stats;
        return PlayerStatValues(player);
    }

    // spell_effective_total_chance_permyriad_for_hit_to_be_critical / _double_critical: the spell chance after the
    // luck policy (CriticalExtraRollsFor) and the Assassin's bifurcation (spell_critical_strikes_bifurcate); zero when
    // critical strikes are prohibited, as the chance row itself is.
    public static IEnumerable<(uint Stat, int Value)> SpellEffectiveCritical(Player player, IReadOnlyDictionary<uint, int> playerStats,
        int chance, IReadOnlyDictionary<uint, int>? own) =>
        SpellEffectiveCritical(() => CriticalOnLowLife(player, playerStats), playerStats, chance, own);

    // onLowLife: CriticalOnLowLife of the same player stats, asked when the rows are enumerated, as the line above does.
    public static IEnumerable<(uint Stat, int Value)> SpellEffectiveCritical(Func<bool> onLowLife, IReadOnlyDictionary<uint, int> player,
        int chance, IReadOnlyDictionary<uint, int>? own)
    {
        bool Flag(uint key) => (player.GetValueOrDefault(key) != 0 || (own?.GetValueOrDefault(key) ?? 0) != 0);
        int allowed = CriticalProhibitedBy(player, attack: false, own) ? 0 : chance;
        int extraRolls = CriticalExtraRollsFor(onLowLife(), player, own);
        bool bifurcate = Flag(Stat.SpellCriticalStrikesBifurcate);
        bool stable = Flag(Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting);
        yield return (Stat.SpellEffectiveTotalChancePermyriadForHitToBeCritical,
            CriticalStrikePolicy.EffectiveChance(allowed, extraRolls, bifurcate, stable));
        yield return (Stat.SpellEffectiveTotalChancePermyriadForHitToBeDoubleCritical,
            CriticalStrikePolicy.DoubleCriticalChance(allowed, extraRolls, bifurcate, stable));
    }

    // The melee context of an attack's damage modifiers. An attack gem classifies
    // its own ActiveSkillType Melee; the default attack and the panel swing the active weapon set's weapon where an
    // inactive weapon is not there at all (WeaponProfileFor) and unarmed swings are melee.
    public static bool MeleeAttack(Player player, int gemEffect = -1) =>
        gemEffect >= 0 && SkillsFor(player).IsAttack(gemEffect) ? SkillsFor(player).IsMelee(gemEffect)
            : WeaponProfileFor(player, activeSet: true).Melee;

    // Conversion for one hit: the player's stats plus the skill's own stats (base/skill conversion). Player stats win on
    // a key collision; the normal case is that the skill adds stats the player does not have.
    public static DamagePacket AttackHit(SkillCatalog.Unarmed weapon, IReadOnlyDictionary<uint, int> stats, bool melee,
        AttackAccuracyProfile accuracy) => AttackHitConverted(weapon, stats, melee, null, accuracy);

    /// <summary>Elemental Overload's skill-icon diamond: the client draws it from the <c>elemental_overload</c> buff
    /// bound to the skill (AddBuff bit3, <c>activeSkill</c>). The buff is Invisible — no buff-bar icon — but its presence
    /// drives the indicator below the skill's icon (poewiki). Sent on the skill's critical strike and refreshed for the
    /// eight-second window; the player tick removes it when the window ends. One instance, bound to the skill that last
    /// crit.</summary>
    public const ushort ElementalOverloadBuffRow = 606;   // BuffDefinitions.elemental_overload

    public static bool HasElementalOverload(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.KeystoneElementalOverload) != 0;

    /// <summary>A landed hit of this skill: a critical strike with the keystone opens the skill's window and returns the
    /// indicator packet. Everything else returns null before any lookup, as this runs on every hit.</summary>
    public static byte[]? ElementalOverloadCritLocked(Player player, ushort skillId, string? effect,
        IReadOnlyDictionary<uint, int> playerStats, bool critical)
    {
        if (!critical || !HasElementalOverload(playerStats)) return null;
        player.RecentEvents.RecordSkillCrit(effect ?? SkillEffectId(player, skillId) ?? "", AreaTime(player), true);
        if (SkillsFor(player).ActionHash(SupportedSkill(player, skillId).Effect) is not ushort action) return null;
        ushort buff = player.ElementalOverloadBuff;
        if (buff == 0) buff = player.ElementalOverloadBuff = player.NextBuff++;
        player.ElementalOverloadBuffUntil = AreaTime(player) + RecentEvents.EightSecondWindow;
        return InstanceEntities.AddBuff(player.Id, buff, ElementalOverloadBuffRow, player.Id, skillId,
            u68: BitConverter.SingleToUInt32Bits((float)RecentEvents.EightSecondWindow), activeSkill: (skillId, action));
    }

    /// <summary>Elemental Overload's per-skill window on a damage snapshot: while the keystone is allocated and this
    /// skill dealt a critical strike in the past eight seconds, its hits and ailments deal 40% more Elemental Damage
    /// (the client's carrier stat, <c>keystone_elemental_overload_damage_+%_final</c>). The window is per skill, not per
    /// character (poewiki); PoB models it as a global flag because it cannot track per-skill crits. The activating
    /// critical strike does not benefit — its damage is built before the crit is recorded.</summary>
    public static IReadOnlyDictionary<uint, int> WithElementalOverload(Player player, ushort skillId,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (!HasElementalOverload(stats)) return stats;
        var result = new Dictionary<uint, int>(stats);
        return AddElementalOverload(player, SkillEffectId(player, skillId), result) ? result : stats;
    }

    /// <summary>Adds the window's 40% more to <paramref name="stats"/> when the keystone is in them and the skill's
    /// window is open; true when it did.</summary>
    public static bool AddElementalOverload(Player player, string? effect, Dictionary<uint, int> stats)
    {
        if (!HasElementalOverload(stats) || effect is not { Length: > 0 }
            || !player.RecentEvents.SkillCritRecently(effect, AreaTime(player))) return false;
        stats[Stat.KeystoneElementalOverloadDamagePlusPctFinal] = 40;
        return true;
    }

    // Resolve conversion history and modifiers from raw local/added damage, then apply Rage once.
    public static DamagePacket AttackHitConverted(SkillCatalog.Unarmed weapon, IReadOnlyDictionary<uint, int> stats,
        bool melee, GameServer.Core.World.DamageConversion? conversion, AttackAccuracyProfile accuracy, long additionalIncreased = 0)
        => AttackHitConverted(weapon, stats, melee, conversion, accuracy, additionalIncreased, default);

    static DamagePacket AttackHitConverted(SkillCatalog.Unarmed weapon, IReadOnlyDictionary<uint, int> stats,
        bool melee, GameServer.Core.World.DamageConversion? conversion, AttackAccuracyProfile accuracy, long additionalIncreased,
        DamageRange addedPhysical, TargetStateEffects targetEffects = default)
    {
        var Get = WeaponAttributeDamage.Read(WeaponAttributeDamage.Armed(weapon), name => RageStat(stats, name));
        var retype = AddedDamageTarget(Get);
        var raw = targetEffects.AddHitOnlyTo(
            targetEffects.AddBaseTo(SupportedAttackDamage.Raw(weapon, Get, accuracy, melee: melee), 1.0, retype), 1.0, retype);
        if (!addedPhysical.IsZero) raw = raw.Add(retype ?? DamageType.Physical, addedPhysical);
        var effectiveConversion = targetEffects.ApplyConversionGain(conversion ?? new());
        var hit = PlayerHitDamage.Resolve(raw, SupportedAttackDamage.HitModifiers(weapon, Get, accuracy.Rating),
            effectiveConversion, spell: false, melee: melee, projectile: !melee, wieldingBow: weapon.Bow, wieldingWand: weapon.WieldingWand,
            additionalIncreased: additionalIncreased + targetEffects.HitIncreased + SupportedAttackDamage.WeaponIncrease(weapon, Get, melee),
            additional: targetEffects.CombineIncreases(WeaponTypeDamage.Of(weapon, Get, melee)));
        if (melee) hit = WithVaalWarchiefBuff(hit, Get);
        hit = GameEvents.WithAttackHit(RageStats.ApplyAttack(hit, Get), Get);
        return ApplyRoilingTempest(hit, Get).Scale(HitRollsFor(stats).DamageFactor * targetEffects.GeneralMoreFactor);
    }

    public static double AddedEffectiveness(Player player, int effect, int level) => SkillsFor(player).DamageEffectiveness(effect, level) is int value and > 0 ? value / 10000.0 : 1;

    public static GameServer.Core.World.DamageConversion ConversionFor(Player player, int effectRow, int level, bool attack)
    {
        return DamageStats.Conversion(CharacterPlayerStats(player),
            effectRow >= 0 ? SkillsFor(player).EffectStats(effectRow, level) : [], Stats, attack);
    }

    // The class's attributes (Characters.dat BaseStrength / BaseDexterity / BaseIntelligence) as final stats: strength,
    // dexterity and intelligence for the character panel, and virtual_*_for_requirements, which item requirements are
    // checked against (0x1402ceb80 via the Player cache 0x141e86a30, keys 0x3d1b-0x3d1d; global_no_attribute_requirements
    // skips the check, global_item_attribute_requirements_+% scales it).
    // With the level-based pools (CharacterStats): level, maximum_life / maximum_mana (and their base_ forms),
    // accuracy_rating, physical_damage_reduction_rating (armour) and evasion_rating (base_evasion_rating 15), as final
    // values, and the attributes' increases: armour/evasion_rating_+%, maximum_energy_shield_+% (intelligence) and
    // melee_physical_damage_+% (strength). The Offence panel's accuracy row reads main_hand_accuracy_rating
    // (CharacterPanelStats MH_Accuracy); its Chance to
    // Hit rows read main_hand_chance_to_hit_% and main_hand_chance_to_hit_evasive_monsters_% directly. The reference is a
    // monster of the character's level (the normal and high-dexterity evasion rows of DefaultMonsterStats).
    public static IEnumerable<(uint, int)> ClassAttributes(int classRow, CharacterStats.Pools pools)
    {
        int referenceEvasion = Monsters.BaseEvasion(pools.Level) ?? 0;
        int referenceEvasiveEvasion = Monsters.BaseEvasiveEvasion(pools.Level) ?? 0;
        int chanceToHit = DamageModel.AccuracyHitChance(referenceEvasion, pools.Accuracy);
        int evasiveChanceToHit = DamageModel.AccuracyHitChance(referenceEvasiveEvasion, pools.Accuracy);
        foreach (var (stat, value) in new[] { (Stat.Level, pools.Level), (Stat.BaseMaximumLife, (int)pools.Life), (Stat.MaximumLife, (int)pools.Life),
            (Stat.BaseMaximumMana, (int)pools.Mana), (Stat.MaximumMana, (int)pools.Mana), (Stat.AccuracyRating, pools.Accuracy),
            (Stat.MainHandAccuracyRating, pools.Accuracy), (Stat.OffHandAccuracyRating, pools.Accuracy),
            (Stat.MainHandChanceToHitPct, chanceToHit), (Stat.OffHandChanceToHitPct, chanceToHit),
            (Stat.MainHandChanceToHitEvasiveMonstersPct, evasiveChanceToHit),
            (Stat.OffHandChanceToHitEvasiveMonstersPct, evasiveChanceToHit),
            (Stat.CharacterSheetReferenceEvasion, referenceEvasion),
            (Stat.CharacterSheetReferenceHighDexEvasion, referenceEvasiveEvasion),
            (Stat.PhysicalDamageReductionRating, pools.Armour), (Stat.PhysicalDamageReductionRatingPlusPct, pools.ArmourPct),
            (Stat.BaseEvasionRating, CharacterStats.BaseEvasion), (Stat.EvasionRating, pools.Evasion), (Stat.EvasionRatingPlusPct, pools.EvasionPct),
            (Stat.MaximumEnergyShield, (int)pools.EnergyShield), (Stat.MaximumEnergyShieldPlusPct, pools.EnergyShieldPct), (Stat.MeleePhysicalDamagePlusPct, pools.MeleePhysicalDamagePct),
            (Stat.MovementVelocityPlusPct, pools.MovementVelocityPct),
            (Stat.CombinedBaseBlockPct, pools.BlockChanceBase), (Stat.AttackBlockPct, pools.BlockChance),
            // The character panel prints attack block as "capped% (uncapped%)"; the client does not derive the second value.
            (Stat.UncappedAttackBlockPct, pools.BlockChanceUncapped),
            // A separate spell block row is only drawn when display_spell_block_chance is non-zero.
            (Stat.SpellBlockPct, pools.SpellBlockChance), (Stat.DisplaySpellBlockChance, pools.SpellBlockChance),
            (Stat.BaseSpellBlockPct, 0),
            (Stat.AttackBlockLuck, pools.AttackBlockLucky == pools.AttackBlockUnlucky ? 0 : pools.AttackBlockLucky ? 1 : -1),
            (Stat.SpellBlockLuck, pools.SpellBlockLucky == pools.SpellBlockUnlucky ? 0 : pools.SpellBlockLucky ? 1 : -1),
            // Resistance display: the client shows fire_damage_resistance_% as the capped value and
            // uncapped_fire_damage_resistance_% (and the other three) in parentheses as the overcap. The passives' base
            // resistances are already summed into the pools, so zero the all-elements input to avoid counting it twice. The
            // maximum-resistance passives stay in BaseStats: the client adds them to its own 75 base. Do not send maximum_*
            // here; those keys are additive maximum-resistance modifiers, so sending 75 would count the base twice.
            (Stat.BaseResistAllElementsPct, 0),
            (Stat.BaseFireDamageResistancePct, pools.FireResistance),
            (Stat.FireDamageResistancePct, DamageModel.Capped(pools.FireResistance, pools.FireMaxResistance)),
            (Stat.UncappedFireDamageResistancePct, pools.FireResistance),
            (Stat.BaseColdDamageResistancePct, pools.ColdResistance),
            (Stat.ColdDamageResistancePct, DamageModel.Capped(pools.ColdResistance, pools.ColdMaxResistance)),
            (Stat.UncappedColdDamageResistancePct, pools.ColdResistance),
            (Stat.BaseLightningDamageResistancePct, pools.LightningResistance),
            (Stat.LightningDamageResistancePct, DamageModel.Capped(pools.LightningResistance, pools.LightningMaxResistance)),
            (Stat.UncappedLightningDamageResistancePct, pools.LightningResistance),
            (Stat.BaseChaosDamageResistancePct, pools.ChaosResistance),
            (Stat.ChaosDamageResistancePct, DamageModel.Capped(pools.ChaosResistance, pools.ChaosMaxResistance)),
            (Stat.UncappedChaosDamageResistancePct, pools.ChaosResistance),
            // The character panel reads the final suppression values, not only the raw passive input.
            (Stat.SpellSuppressionChancePct, pools.SpellSuppressionChance),
            (Stat.BaseSpellSuppressionChancePct, pools.SpellSuppressionChance),
            (Stat.CombinedSpellSuppressionChancePct, pools.SpellSuppressionChance),
            (Stat.SpellDamagePctSuppressed, pools.SpellSuppressionEffect),
            (Stat.BaseSpellDamagePctSuppressed, pools.SpellSuppressionEffect),
            // The Offence panel's crit rows read these final values (permyriad for chance, percent for multiplier).
            (Stat.MainHandCriticalStrikeChance, pools.AttackCriticalStrikeChance),
            (Stat.MainHandCriticalStrikeMultiplier, pools.CriticalStrikeMultiplier),
            (Stat.SpellCriticalStrikeChance, pools.SpellCriticalStrikeChance),
            (Stat.SpellCriticalStrikeMultiplier, pools.SpellCriticalStrikeMultiplier) })
            if (stat is var key) yield return (key, value);
        // Calculated attributes include legitimate all-zero values. Legacy partial pool records without attributes
        // still fall back to the class's own; record clones preserve the explicit resolved marker.
        var c = Skills.ClassFor(classRow);
        var (str, dex, intel) = pools.AttributesResolved || pools.Strength != 0 || pools.Dexterity != 0 || pools.Intelligence != 0
            ? (pools.Strength, pools.Dexterity, pools.Intelligence) : (c.Strength, c.Dexterity, c.Intelligence);
        foreach (var (stat, value) in new[] { (Stat.Strength, str), (Stat.Dexterity, dex), (Stat.Intelligence, intel) })
            if (stat is var key) yield return (key, value);
    }

    // The skills of the gems socketed in the equipped items: each gem's GrantedEffects row at the gem's level with its own stats
    // (SkillCatalog.EffectStats: damage, cast time, mana cost) after the player's, with ids after the default attack's that
    // no basic action uses (SkillCatalog.SkillIds).
    public static IEnumerable<GrantedSkill> GemSkills(Player player, IEnumerable<(uint, int)> playerStats2,
        IReadOnlyDictionary<uint, int> characterInputs, PanelSourceSnapshot panelSources)
    {
        string? character = player.Character.Name;
        var playerStats = new Dictionary<uint, int>();
        foreach (var (key, value) in playerStats2) playerStats[key] = value;
        bool freeManaFromRecovery = RecoveryFlaskWaivesManaCost(player);
        var gems = GemSkillEffects(player).ToArray();
        var infos = new GemSkillInfo[gems.Length];
        for (int i = 0; i < gems.Length; i++)
            infos[i] = new(gems[i].Id, gems[i].Effect, gems[i].Name, gems[i].Level, gems[i].Quality, gems[i].Gem);
        var build = BuildScopeOf(player);
        if (build is { Building: true }) { build.Gems = gems; build.GemInfos = infos; }
        RemoveMissingSealSources(player, gems.Select(g => g.Id));
        var skillCosmetics = CharacterSaves.SkillCosmetics(string.IsNullOrEmpty(character) ? "Exile" : character);
        var capture = build?.CapturedGems;
        foreach (var info in infos)
        {
            var tracker = new SkillStatTracker();
            var trackedPlayer = new TrackedStatMap(playerStats, tracker);
            var trackedCharacter = new TrackedStatMap(characterInputs, tracker);
            build?.SetCharacterOverride(trackedCharacter);
            build?.SetTracker(tracker);
            GrantedSkill? record;
            SkillStatMap? stats;
            var outerTracker = SkillDynamic.Tracker;
            var outerScope = SkillDynamic.Scope;
            SkillDynamic.Tracker = tracker;
            SkillDynamic.Scope = build;
            SkillStatOverlay? overlay = null;
            try
            {
                record = BuildGemSkill(player, info, trackedPlayer, playerStats, trackedCharacter, panelSources,
                    freeManaFromRecovery, skillCosmetics, infos, build, tracker, out stats, out overlay);
            }
            finally
            {
                SkillDynamic.Tracker = outerTracker;
                SkillDynamic.Scope = outerScope;
                build?.SetCharacterOverride(null);
                build?.SetTracker(null);
            }
            if (record is null) continue;
            if (capture is not null)
            {
                tracker.Read(OwnAuraRestriction.BaseDisabled);
                tracker.Read(OwnAuraRestriction.HeraldOfDoom);
                tracker.Read(OwnAuraRestriction.Disabled);
                tracker.Read(Stat.CurrentMomentum);
                tracker.Read(Stat.BaseCurrentMomentum);
                SupportedGem? supported = null;
                build!.TryGetSupported(info.Id, out supported);
                capture.Add(new GemSkillResult(info, record, tracker, stats!.Log, stats.LocalKeys, overlay, supported));
            }
            yield return record;
        }
    }

    // One gem's skill record and the work it read: the player stat ids it depends on and the ordered writes over the
    // player's final stats that make its record's stat list.
    internal sealed class GemSkillResult(GemSkillInfo info, GrantedSkill record, SkillStatTracker deps, SkillStatOp[] log,
        HashSet<uint> localKeys, SkillStatOverlay? overlay, SupportedGem? supported)
    {
        public readonly GemSkillInfo Info = info;
        public readonly GrantedSkill Record = record;
        public readonly SkillStatTracker Deps = deps;
        public readonly SkillStatOp[] Log = log;
        public readonly HashSet<uint> LocalKeys = localKeys;
        public readonly SkillStatOverlay? Overlay = overlay;
        public readonly SupportedGem? Supported = supported;
    }

    static TotemDefences PreviewTotemDefences(Player player, double now) => HasAnyDefensiveSharedAura(player)
        ? TotemDefensiveAuras(player, player.Walk.Position(now), now) : default;

    // Poll both inputs in one peer scan. Shield is capped at int.MaxValue (31 bits), leaving
    // 33 bits for the difference of two signed resistance values, including negative margins.
    static long TotemPreviewKey(TotemDefences defences) =>
        (TotemFireMargin(defences) << 31) | defences.MaxEnergyShield;

    // These DoT previews only need the proxy damage restrictions from TotemCasterStats/PlacedCasterStats.
    // Enumerating the character here would make every stat a dependency of the gem, even on a cache hit.
    static SkillStatMap FireDotProxy(IReadOnlyDictionary<uint, int> owner)
    {
        var proxy = owner is TrackedStatMap tracked ? tracked.Overlay() : new SkillStatMap(owner);
        proxy[Stat.KeystoneAncestralBond] = 0;
        proxy[Stat.DealNoDamageYourself] = 0;
        return proxy;
    }

    static SkillStatMap DotProxy(IReadOnlyDictionary<uint, int> owner, bool totem)
    {
        var proxy = FireDotProxy(owner);
        if (!totem) return proxy;
        if (owner.GetValueOrDefault(Stat.KeystoneAncestralBond) != 0)
            proxy[Stat.NumberOfAdditionalTotemsAllowed] =
                owner.GetValueOrDefault(Stat.NumberOfAdditionalTotemsAllowed) + 1;
        foreach (uint stat in CoveredInSpidersStats) proxy[stat] = 0;
        return proxy;
    }

    static SkillStatMap MergedOverlay(SkillStatMap proxy, IReadOnlyDictionary<uint, int> own)
    {
        var merged = new SkillStatMap(proxy);
        MergeSkillStatsInto(merged.GetValueOrDefault, merged.Set, own);
        return merged;
    }

    // The skill popup reads the per-minute DoT separately from any hit. Channels/pods show one stage/pod, and
    // enemy-specific modifiers (resistances, Wither) stay out of the character sheet.
    static void AddDotDisplay(Player player, ushort id, SupportedGem gem, string? effect,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own, SkillStatMap stats,
        SkillStatTracker tracker)
    {
        if (effect is null) return;
        bool totem = own.GetValueOrDefault(Stat.IsTotem) != 0;
        var placed = PlacedKind(gem);
        bool proxySkill = totem || placed.Trap || placed.Mine;
        double now = AreaTime(player);
        static void SetPerMinute(SkillStatMap target, uint key, double dps)
        {
            if (dps > 0) target[key] = (int)Math.Min(int.MaxValue, Math.Round(dps * 60));
        }

        if (IsScorchingRay(effect))
        {
            double dps;
            if (totem)
            {
                var proxy = FireDotProxy(caster);
                proxy[Stat.CoveredInSpidersDamagePlusPctFinal] = 0;
                dps = TotemScorchingRayDps(player, own, proxy, MergedOverlay(proxy, own), 1, 1, now);
            }
            else
                dps = ScorchingRayDps(caster, own, stats, duration: 1, elapsed: 0, pact: 1)
                    * ScorchingRaySupportFactor(player, now, caster, own, stats);
            SetPerMinute(stats, Stat.IntermediaryFireSkillDotDamageToDealPerMinute, dps);
            return;
        }
        if (IsRighteousFireEffect(effect))
        {
            double dps;
            if (totem)
            {
                if (!IsRighteousFireTotem(effect)
                    || TotemVariety(player, id, gem.Effect, own) is not { } variety) return;
                // Before placement, evaluate defensive auras at the caster's position.
                var at = player.Walk.Position(now);
                var defences = PreviewTotemDefences(player, now);
                var supported = SupportedStats(player, id);
                var placement = TotemPlacementStats(
                    player, gem.Effect, gem.Level, variety, at, own, supported, defences);
                if (supported.GetValueOrDefault(Stat.TotemLifeIncreasedByOvercappedFireResistance) != 0)
                    SkillDynamic.Record(SkillDynamicKey.TotemShieldAndFire, TotemPreviewKey(defences));
                else
                    SkillDynamic.Record(SkillDynamicKey.TotemShield, defences.MaxEnergyShield);
                var proxy = FireDotProxy(caster);
                proxy[Stat.CoveredInSpidersDamagePlusPctFinal] = 0;
                proxy[Stat.DamagePlusPct] = RighteousFireTotemIncrease(proxy);
                dps = RighteousFireTotemDamage(proxy, own, placement.Life, defences.MaxEnergyShield, 1).DamagePerSecond;
            }
            else
            {
                var rates = RighteousFireDamageRates(stats, effect == "RighteousFireAltX");
                double basis = ((double)stats.GetValueOrDefault(Stat.MaximumLife) * rates.Life
                    + (double)stats.GetValueOrDefault(Stat.MaximumEnergyShield) * rates.Shield
                    + (double)stats.GetValueOrDefault(Stat.MaximumMana) * rates.Mana) / 6000d;
                double scaled = RighteousFireEnemyDps(player, basis, caster, own)
                    * FireDotSupportFactor(player, now, own);
                dps = new SkillDamageContext(SkillHitKind.Spell, caster)
                    .OverTime(new(DamageType.Fire, scaled, 1)).DamagePerSecond;
            }
            SetPerMinute(stats, Stat.IntermediaryFireSkillDotAreaDamageToDealPerMinute, dps);
            return;
        }
        switch (effect)
        {
            case "FireTrap" or "FireTrapAltX":
            {
                if (!HasPlacedBurn(own)) return;
                var proxy = FireDotProxy(caster);
                double skitterMore = Math.Max(
                    0, 1 + proxy.GetValueOrDefault(Stat.SkitterbotsTrapMineDamagePlusPctFinal) / 100d);
                double more = HazardBeltMore(player, placed.Mine, own, proxy, now, preview: true);
                double dps = PlacedBurnDamage(player, own, proxy, proxy, placed.Mine, fireTrap: true,
                    skitterMore, more, now).DamagePerSecond;
                SetPerMinute(stats, Stat.IntermediaryFireSkillDotAreaDamageToDealPerMinute, dps);
                return;
            }
            case DeathAuraEffect:
            {
                bool lifetap = own.GetValueOrDefault(Lifetap.DamageStat) != 0
                    && SkillDynamic.RecordBool(SkillDynamicKey.LifetapActive, Lifetap.ActiveAt(player, now));
                double scaled = DeathAuraDps(caster, own, lifetap);
                double dps = new SkillDamageContext(SkillHitKind.Spell, caster)
                    .OverTime(new(DamageType.Chaos, scaled, 1)).DamagePerSecond;
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotAreaDamageToDealPerMinute, dps);
                return;
            }
            case "EssenceDrain" or "EssenceDrainAltX" or "EssenceDrainAltY" or "EssenceDrainRoyale":
            {
                IReadOnlyDictionary<uint, int> playerStats = proxySkill ? DotProxy(caster, totem) : caster;
                IReadOnlyDictionary<uint, int> merged = playerStats is SkillStatMap p ? MergedOverlay(p, own) : stats;
                double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    playerStats.GetValueOrDefault, own.GetValueOrDefault)
                    * Math.Max(0, 1 + merged.GetValueOrDefault(Stat.SiphonDurationPlusPct) / 100.0);
                bool? mine = placed.Mine ? true : placed.Trap ? false : null;
                double dps = EssenceDrainDps(
                    player, id, gem.Effect, playerStats, own, merged, totem, mine, seconds, ownerStats: caster);
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotDamageToDealPerMinute, dps);
                return;
            }
            case "Contagion" or "ContagionAltX" or "ContagionAltY":
            {
                IReadOnlyDictionary<uint, int> playerStats = proxySkill ? DotProxy(caster, totem) : caster;
                IReadOnlyDictionary<uint, int> merged = playerStats is SkillStatMap p ? MergedOverlay(p, own) : stats;
                double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    playerStats.GetValueOrDefault, own.GetValueOrDefault);
                double dps = ContagionDps(
                    player, id, playerStats, own, merged, placed.Trap, placed.Mine, totem, seconds, now);
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotDamageToDealPerMinute, dps);
                return;
            }
            case "Blight" or "BlightAltX" or "BlightAltY" or "BlightRoyale" or "VaalBlight":
            {
                var targetCaster = proxySkill ? DotProxy(caster, totem) : caster;
                double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    targetCaster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(player, gem.Effect));
                double dps = BlightDamage(own.GetValueOrDefault, targetCaster, seconds, more: 1);
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotDamageToDealPerMinute, dps);
                return;
            }
            case "Bane" or "BaneAltX" or "BaneAltY":
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotDamageToDealPerMinute,
                    BaneDps(player, id, caster, own, now));
                return;
            case "Soulrend" or "SoulrendAltX" or "SoulrendAltY":
            {
                IReadOnlyDictionary<uint, int> playerStats = proxySkill ? DotProxy(caster, totem) : caster;
                IReadOnlyDictionary<uint, int> merged = playerStats is SkillStatMap p ? MergedOverlay(p, own) : stats;
                double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    playerStats.GetValueOrDefault, own.GetValueOrDefault);
                double dps = SoulrendDps(player, id, gem.Effect, caster, playerStats, own,
                    own.GetValueOrDefault, merged.GetValueOrDefault,
                    dotProfileMore: 1, ghorrDotMore: GhorrDotMore(player, id), totem, placed.Trap, placed.Mine,
                    hasActualCaster: false, seconds);
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotDamageToDealPerMinute, dps);
                return;
            }
            case "ToxicRain" or "ToxicRainAltX" or "ToxicRainAltY" or "ToxicRainRoyale"
                or "VaalToxicRain" or ToxicRainTriggeredEffect:
            {
                var targetCaster = proxySkill ? DotProxy(caster, totem) : caster;
                double scaled = ToxicPodDps(
                    stats.GetValueOrDefault, own.GetValueOrDefault, totem, placed.Trap, placed.Mine);
                double dps = new SkillDamageContext(SkillHitKind.Attack, targetCaster)
                    .OverTime(new(DamageType.Chaos, scaled, 1)).DamagePerSecond;
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotAreaDamageToDealPerMinute, dps);
                return;
            }
            case "CausticArrow" or "CausticArrowAltX" or "CausticArrowAltY" or "VaalCausticArrow":
            {
                var targetCaster = proxySkill ? DotProxy(caster, totem) : caster;
                double scaled = CausticGroundDps(stats.GetValueOrDefault, own.GetValueOrDefault);
                double dps = new SkillDamageContext(SkillHitKind.Attack, targetCaster)
                    .OverTime(new(DamageType.Chaos, scaled, 1)).DamagePerSecond;
                SetPerMinute(stats, Stat.IntermediaryChaosSkillDotAreaDamageToDealPerMinute, dps);
                return;
            }
            case "Exsanguinate" or "ExsanguinateAltX" or "ExsanguinateAltY"
                or "Reap" or "ReapAltX" or "ReapAltY" or "ReapRoyale" or "VaalReap":
            {
                bool reap = effect.StartsWith("Reap", StringComparison.Ordinal) || effect == "VaalReap";
                bool vaal = effect == "VaalReap";
                IReadOnlyDictionary<uint, int> playerStats = proxySkill ? DotProxy(caster, totem) : caster;
                double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    key => !reap && key == Stat.SkillEffectDurationPlusPct
                        ? ActorScale.Saturate((long)playerStats.GetValueOrDefault(key)
                            + playerStats.GetValueOrDefault(Stat.ExsanguinateDurationPlusPct)
                            + own.GetValueOrDefault(Stat.ExsanguinateDurationPlusPct))
                        : playerStats.GetValueOrDefault(key),
                    own.GetValueOrDefault, DurationKinds(player, gem.Effect));
                bool? mine = placed.Mine ? true : placed.Trap ? false : null;
                var (dps, type) = BloodSpellDps(
                    player, id, reap, playerStats, own, more: 1, now, duration, totem, mine, preview: true);
                uint key = (type == DamageType.Fire, vaal) switch
                {
                    (true, true) => Stat.IntermediaryFireSkillDotAreaDamageToDealPerMinute,
                    (true, false) => Stat.IntermediaryFireSkillDotDamageToDealPerMinute,
                    (false, true) => Stat.IntermediaryPhysicalSkillDotAreaDamageToDealPerMinute,
                    (false, false) => Stat.IntermediaryPhysicalSkillDotDamageToDealPerMinute,
                };
                SetPerMinute(stats, key, dps);
                return;
            }
            case "CorruptingFever":
                SetPerMinute(stats, Stat.IntermediaryPhysicalSkillDotDamageToDealPerMinute,
                    CorruptedBloodDps(player, caster, own,
                        own.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute), now,
                        ActorScale.Saturate((long)caster.GetValueOrDefault(Stat.CorruptingFeverDamagePlusPct)
                            + own.GetValueOrDefault(Stat.CorruptingFeverDamagePlusPct)), spell: true));
                return;
            case "Vortex" or "VortexRoyale"
                or "ColdSnap" or "ColdSnapAltX" or "ColdSnapAltY" or "ColdSnapRoyale" or "VaalColdSnap"
                or "CreepingFrost" or "CreepingFrostAltX" or "CreepingFrostAltY" or "CreepingFrostRoyale":
            {
                var targetCaster = proxySkill ? DotProxy(caster, totem) : caster;
                double scaled = ColdGroundDps(
                    stats.GetValueOrDefault, own.GetValueOrDefault, spell: true, placed.Mine, placed.Trap, totem);
                double dps = new SkillDamageContext(SkillHitKind.Spell, targetCaster)
                    .OverTime(new(DamageType.Cold, scaled, 1)).DamagePerSecond;
                SetPerMinute(stats, Stat.IntermediaryColdSkillDotAreaDamageToDealPerMinute, dps);
                return;
            }
            case "WintertideBrand":
            {
                IReadOnlyDictionary<uint, int> playerStats = proxySkill ? DotProxy(caster, totem) : caster;
                IReadOnlyDictionary<uint, int> merged = playerStats is SkillStatMap p ? MergedOverlay(p, own) : stats;
                SetPerMinute(stats, Stat.IntermediaryColdSkillDotDamageToDealPerMinute,
                    WintertideDpsFor(
                        player, gem, playerStats, stages: 0, now, placement: null, totem, preMerged: merged));
                return;
            }
            case "SearingBond":
            {
                var proxy = DotProxy(caster, totem: true);
                var merged = MergedOverlay(proxy, own);
                bool lifetap = own.GetValueOrDefault(Lifetap.DamageStat) != 0
                    && SkillDynamic.RecordBool(SkillDynamicKey.LifetapActive, Lifetap.ActiveAt(player, now));
                SetPerMinute(stats, Stat.IntermediaryFireSkillDotDamageToDealPerMinute,
                    SearingBondDps(player, gem.Effect, own, proxy, merged, lifetap, activeTotems: null));
                return;
            }
            case "FlameWall":
            {
                var areaCaster = proxySkill ? DotProxy(caster, totem) : caster;
                var kinds = DurationKinds(player, gem.Effect);
                double primarySec = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    areaCaster.GetValueOrDefault, own.GetValueOrDefault, kinds);
                double secondarySec = SkillDurationModifiers.Seconds(
                    own.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration),
                    areaCaster.GetValueOrDefault, own.GetValueOrDefault, kinds);
                var areaStats = SkillAreaStatsTracked(player, own, gem.Effect, areaCaster, tracker);
                SetPerMinute(stats, Stat.IntermediaryFireSkillDotAreaDamageToDealPerMinute,
                    FireSpellGroundDps(player, own, areaCaster, areaStats, primarySec,
                        own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute), placed.Mine, placed.Trap, totem));
                SetPerMinute(stats, Stat.SecondaryIntermediaryFireSkillDotDamageToDealPerMinute,
                    FireSpellGroundDps(player, own, areaCaster, areaStats, secondarySec,
                        own.GetValueOrDefault(Stat.SecondaryBaseFireDamageToDealPerMinute),
                        placed.Mine, placed.Trap, totem));
                return;
            }
        }
    }

    static GrantedSkill? BuildGemSkill(Player player, GemSkillInfo gemInfo,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> basePlayerStats,
        IReadOnlyDictionary<uint, int> characterInputs, PanelSourceSnapshot panelSources, bool freeManaFromRecovery,
        IReadOnlyDictionary<string, CharacterSaves.SavedCosmetic> skillCosmetics, GemSkillInfo[] gems, SkillBuildScope? build,
        SkillStatTracker tracker, out SkillStatMap? statsOut, out SkillStatOverlay? overlayOut)
    {
        statsOut = null;
        overlayOut = null;
        var (id, effect, name, _, quality, gem) = gemInfo;
        var resolvedGem = BaseSupportedSkill(player, id);
        if (build is { Building: true }) build.Supported[id] = resolvedGem;
        var supported = ProjectSupportedSkill(player, id, resolvedGem);
        int level = supported.Level;
        UnleashSeals(player, id, supported, ProjectileWorldTime(player));
        var skills = SkillsFor(player);
        var costScope = SkillCostScopeFor(skills, supported);
        var own = WithResourcePoolCosts(player, supported, WithBlessingCost(player, supported), ManaCostPool(player, supported),
            AdditionalLifeCostPercent(costScope, playerStats, supported.Stats));
        var stats = new SkillStatMap(basePlayerStats, tracker);
        MergeSkillStatsInto(stats.GetValueOrDefault, stats.Set, own, skills.IsChannelled(effect), SkillCostMore(player, own), costScope,
            LightningCostShock(player, costScope, playerStats, own));
        AddDotDisplay(player, id, supported, skills.EffectId(effect), characterInputs, own, stats, tracker);
        // A shield attack swings the shield in the off hand, which OffStats leaves out (not a weapon): the client then
        // read off_hand_total_base_weapon_attack_duration_ms 0, and Shield Charge's end-of-charge attack never finished
        // (Frida 2026-11-01, 11-skills.md "Shield Charge"). Its base time is the gem's own AttackTime.
        if (SkillsFor(player).IsAttack(effect) && SkillsFor(player).RequiresShield(effect)
            && ActiveOffHand(player)?.Type?.Class == "Shield" && SkillsFor(player).AttackTimeMs(effect, level) is int shieldMs and > 0)
        {
            stats[Stat.OffHandBaseWeaponAttackDurationMs] = shieldMs;
            stats[Stat.OffHandTotalBaseWeaponAttackDurationMs] = shieldMs;
        }
        if (Stat.VirtualExtraCriticalRolls is var criticalRolls)
            stats[criticalRolls] = CriticalExtraRollsFor(player, playerStats, own);
        if (CooldownPlan(player, supported, playerStats) is { } cooldown
            && Stat.VirtualCooldownSpeedPlusPct is var recoveryKey)
        {
            stats[recoveryKey] = cooldown.RecoveryPercent;
            // Otherwise the client propagates the use to the GEPL group before the second key can send its request.
            if (SkillsFor(player).CooldownGroup(effect, level) is 1 or 11 && Stat.SkillCooldownGroupOverride is var group)
                stats[group] = cooldown.SharedGroup ?? 36;
            if (Stat.VirtualTotalCooldownCount is var countKey) stats[countKey] = cooldown.Uses;
            // The client takes a skill's cooldown time from the record's GEPL time or this stat on the skill, and the
            // network record runs no calculator: the Reliquarian's Al Dhih ("Warcry Skills' Cooldown Time is 4
            // seconds", a player stat) reaches a warcry only through it. Without it the client kept the gem's 6.67 s
            // and sent no use before then (live 2026-12-05), though the server allowed one after 4 s.
            if (skills.IsWarcry(effect) && (GolemStat(playerStats, Stat.WarcrySkillsCooldownIs4Seconds) != 0
                || GolemStat(own, Stat.WarcrySkillsCooldownIs4Seconds) != 0))
                stats[Stat.SkillCooldownIs4Seconds] = 1;
            // Native Skill::UseCooldown (0x141ef0759) reads virtual_skill_ignores_cooldown (0x29d0) directly;
            // network 0x01b4 records run no calculator (0x142826ae0), so project it for non-instant manual warcries.
            if (IgnoresCooldown(player, effect, playerStats, own,
                triggered: TriggerOnlyReason(player, supported) is not null))
                stats[Stat.VirtualSkillIgnoresCooldown] = 1;
        }
        int additionalAttackMs = SkillsFor(player).IsAttack(effect) ? SkillAttackTiming.AdditionalMilliseconds(stats) : 0;
        SkillAttackTiming.Apply(SkillsFor(player), effect, level, stats);
        // Spark's slot 0x310 selects its tornado art and repeat policy from this final stat. The Twister stat
        // set does not contain it; without the projection the native triggered action creates ordinary Spark.
        if (SkillsFor(player).EffectId(effect) == TwisterEffect && Stat.SkillBehaviourVariation is var tornadoMode)
            stats[tornadoMode] = 4;
        // The network skill record does not run the client's GrantedEffects.SkillID calculator. LeapSlam reads
        // this value for Groundbreaking's shorter range and its unskipped startup (0x1412fafd0 / 0x1419fda80).
        // StaticStrikeNew selects Gathering Lightning's beam at melee contact with variation 1 (0x141b16580).
        string? effectId = skills.EffectId(effect);
        if (CooldownTriggerController(effectId) != 0)
            stats[Stat.MetaSkillLinkedSkillCount] = CooldownTriggerLinkedCount(player, id, effect);
        if (effectId == SpellslingerEffect)
            stats[Stat.MetaSkillLinkedSkillCount] = SpellslingerLinks(player, id).Count();
        if (effectId == TrarthusBlastRain)
            stats[Stat.SkillBehaviourVariation] = skills.BehaviourVariation(effect);
        bool gatheringLightning = IsGatheringLightning(effect);
        // StaticStrikeNew::Tick (0x141b17220) reads only virtual_static_strike_base_zap_frequency_ms (0x32a5); with 0
        // it logs an error and falls back to 400 ms instead of the gem level's frequency (360 ms L10, 320 ms L20).
        if (SkillsFor(player).EffectId(effect) is "StaticStrike" or "StaticStrikeAltX"
            && Stat.VirtualStaticStrikeBaseZapFrequencyMs is var zapFrequencyKey)
            stats[zapFrequencyKey] = StaticStrikeIntervalMs(supported.Stats.GetValueOrDefault);
        // These melee and projectile actions select their native behaviour through this stat.
        if (IsLeapSlam(player, effect) || gatheringLightning || skills.ActionHash(effect) is HolyHammersAction or EarthshatterFissures.Action
            || IsDirectedFissure(effectId) || effectId is "SparkAltY" or "BallLightningAltX"
            || IsTrarthusChainHook(effectId) || IsRainOfArrowsVariant(effectId) || IsStormRain(effectId)
            || IsChargedDash(player, effect) || IsIceSpear(effectId) || IsWaveOfConviction(effectId) || IsSpectralHelix(effectId)
            || IsConcoction(effectId))
            stats[Stat.SkillBehaviourVariation] = skills.BehaviourVariation(effect);
        if (LacerateEffect(effectId))
        {
            stats[Stat.SkillBehaviourVariation] = skills.BehaviourVariation(effect);
            stats[Stat.InSandStance] = player.Stance == StanceCatalog.SandSelection ? 1 : 0;
        }
        else if (IsBladestorm(effectId))
        {
            // Bladestorm's native action (0x141b5ea30) reads in_sand_stance directly from the skill stats to pick Sand vs Blood spin visuals.
            stats[Stat.InSandStance] = player.Stance == StanceCatalog.SandSelection ? 1 : 0;
        }
        // A melee Strike's spirit strikes (0x1428b7e90 → 0x141c9d7c0) and its splash are drawn by the client from these
        // virtual stats, which network stats do not calculate: without them it drew neither while the server's
        // spirit strikes and splash hit (live 2026-12-01, Frida: melee_attack_number_of_spirit_strikes 1 and
        // melee_splash 1, virtual_number_of_spirit_strikes 0 in the melee action).
        if (skills.IsStrike(effect) && MeleeAttack(player, effect))
        {
            int spirit = StrikeTargets.SpiritStrikes(stats.GetValueOrDefault, strike: true, skills.IsVaal(effect), melee: true);
            if (spirit > 0) stats[Stat.VirtualNumberOfSpiritStrikes] = spirit;
            if (MeleeSplash.Settings(stats.GetValueOrDefault) is not null) stats[Stat.VirtualMeleeSplash] = 1;
            // Ancestral Fury / Ancestral Echo: the client strikes and draws the previous location from this calculated
            // count (0x14289ced0), which the record did not carry: the server hit the old centre and nothing was drawn.
            if (StrikesPreviousLocation(stats))
                stats[Stat.MeleeStrikeSkillNumberOfPreviousLocationsToStrike] = 1;
        }
        bool perforate = skills.ActionHash(effect) == PerforateAction;
        if (perforate) PublishPerforateStats(player, skills, effect, stats);
        if (gatheringLightning)
            stats[Stat.VirtualNumberOfChainsForBeams] = GatheringLightningChains(stats.GetValueOrDefault, 0);
        // The client reads the final duration, not its base: its own Spark sparks live skill_effect_duration ms
        // (0x141b3860a) and without it died on their first tick, so none was drawn.
        if (Stat.BaseSkillEffectDuration is var baseDurationKey && own.GetValueOrDefault(baseDurationKey) > 0
            && Stat.SkillEffectDuration is var durationKey)
        {
            int baseDuration = effectId == IcestormEffect
                ? IcestormBaseDuration(own[baseDurationKey], playerStats.GetValueOrDefault(Stat.Intelligence),
                    own.GetValueOrDefault(Stat.SkillEffectDurationPer100Int))
                : own[baseDurationKey];
            stats[durationKey] = (int)Math.Round(1000 * SkillDurationModifiers.Seconds(baseDuration,
                name => playerStats.GetValueOrDefault(name),
                name => own.GetValueOrDefault(name), DurationKinds(player, effect)));
        }
        if (TraumaBaseDurationMs(own) is int traumaBaseMs and > 0)
            stats[Stat.TraumaDurationMs] = (int)Math.Round(1000 * SkillDurationModifiers.Seconds(traumaBaseMs,
                name => playerStats.GetValueOrDefault(name),
                name => own.GetValueOrDefault(name), DurationKinds(player, effect)));
        // Devout of Lunaris: the client aims a self-targeted Nova at the cursor only on
        // virtual_self_targeted_skills_target_location_instead, which its calculator (FUN_14289d210) derives from these
        // three stats; network stats run no calculators (04 §4.1a), so without it the Nova stayed on the caster (live).
        if (new[] { Stat.NovaSpellsCastAtTargetLocation, Stat.CastingSpell, Stat.SkillIsNovaSkill }
                .All(n => n is var k && stats.GetValueOrDefault(k) != 0)
            && Stat.VirtualSelfTargetedSkillsTargetLocationInstead is var novaKey)
            stats[novaKey] = 1;
        if (stats.GetValueOrDefault(Stat.NovaSpellsCastAtMarkedTarget) != 0
            && stats.GetValueOrDefault(Stat.CastingSpell) != 0 && stats.GetValueOrDefault(Stat.SkillIsNovaSkill) != 0)
            stats[Stat.VirtualNovaSpellsCastAtMarkedTarget] = 1;
        // Parallel volley (0x141bbb460): the client reads virtual_additional_projectiles_fire_parallel_x_dist;
        // without it the distance is zero and parallel projectiles collapse onto each other.
        if (Stat.VirtualAdditionalProjectilesFireParallelXDist is var virtualParallelXKey
            && !stats.ContainsKey(virtualParallelXKey))
        {
            int parallelX = 0;
            if (Stat.VolleyAdditionalProjectilesFireParallelXDist is var volleyX && stats.TryGetValue(volleyX, out int vx) && vx > 0)
                parallelX = vx;
            else if (Stat.GreaterVolleyAdditionalProjectilesFireParallelXDist is var gVolleyX && stats.TryGetValue(gVolleyX, out int gvx) && gvx > 0)
                parallelX = gvx;
            if (parallelX > 0) stats[virtualParallelXKey] = parallelX;
        }
        if (SkillsFor(player).IsSpell(effect) && !SkillsFor(player).IsAttack(effect) && Stat.SpellCriticalStrikeChance is var critKey)
            stats[critKey] = SupportedCriticalChance(player, id);
        // Its tooltip's Reservation (ReservationDisplayStats.cs).
        AddReservationDisplayStats(player, id, stats);
        // The skill effects worn in the gem's Cosmetics tab slots: their stats (skill_art_variation …) on this skill only.
        uint artKey = Stat.SkillArtVariation;
        int rawArt = stats.GetValueOrDefault(artKey);
        int? wornArt = null;
        bool appliedSkillCosmetic = false;
        if (skillCosmetics.Count > 0)
        {
            foreach (var (key, worn) in skillCosmetics)
                if (CharacterSaves.SkillCosmeticGem(key) == gem && Mtx.Resolve(worn) is { } record
                    && SavedSkillEffect(player, gem, key, record.MtxTypeHash) is { } fx)
                    foreach (var (k, v) in fx.Stats)
                    {
                        stats[k] = v;
                        if (k == artKey) wornArt = v;
                        appliedSkillCosmetic = true;
                    }
            if (stats.GetValueOrDefault(Stat.IsTotem) != 0 && stats.GetValueOrDefault(Stat.TotemArtVariation) == 0)
            {
                var (supportTotemArt, supportSkillArt) = LinkedTotemCosmeticStats(player, supported, skillCosmetics);
                if (supportTotemArt != 0)
                {
                    stats[Stat.TotemArtVariation] = supportTotemArt;
                    if (supportSkillArt != 0 && stats.GetValueOrDefault(Stat.SkillEffectArtVariationFromTotem) == 0)
                        stats[Stat.SkillEffectArtVariationFromTotem] = supportSkillArt;
                    appliedSkillCosmetic = true;
                }
            }
        }
        // The derived stats the client reads in place of them (a hit effect, a surge, an ailment's art).
        foreach (var (k, v) in SkillCosmeticDerivedStats(player, stats)) stats[k] = v;
        // A Crucible weapon's "Flicker Strike and Vigilant Strike's Cooldown can be bypassed by Power Charges": the client
        // reads only the skill's own override (CooldownBypass.FlickerVigilantPowerOverride), so it goes on these skills.
        if (CooldownBypass.FlickerVigilantPowerOverride is var crucibleKey && playerStats.GetValueOrDefault(crucibleKey) != 0
            && CooldownBypass.FlickerVigilantOverride(SkillsFor(player).EffectId(effect), SkillsFor(player).CooldownBypassType(effect, level))
            && CooldownBypass.PowerOverride is var overrideKey)
            stats[overrideKey] = 1;
        // The worn effect's skill_art_variation counts from the skill's own (SkillArtBase: Arc's 10, Holy Sweep's 2).
        int art = SkillArtBase.Variation(SkillsFor(player), effect, wornArt, rawArt);
        if (art != stats.GetValueOrDefault(artKey)) stats[artKey] = art;
        // The Fissure support's companion uses the radial VolcanicSlam behaviour.
        if (own.GetValueOrDefault(Stat.TriggeredByFissureSupport) != 0)
            stats[Stat.SkillBehaviourVariation] = 2;
        // The native spell action divides virtual BASE time by cast speed itself. Keep the catalog base
        // intact; only the panel's final casts-per-second stat is adjusted here.
        bool castTimeUnmodified = own.GetValueOrDefault(Stat.SpellCastTimeCannotBeModified) != 0;
        int supportCastSpeed = castTimeUnmodified ? 0
            : own.GetValueOrDefault(Stat.BaseCastSpeedPlusPct)
            + BrandCastSpeedBonusPct(player, effect, playerStats, own)
            + TaggedCastSpeedBonusPct(player, effect, playerStats.GetValueOrDefault, own.GetValueOrDefault);
        int castSpeedTotal = castTimeUnmodified ? 0 : FinalCastSpeedPct(player, stats, CastSpeedPct(stats) + supportCastSpeed);
        var supportedTiming = GolemStat(own, Stat.BaseSpellCastTimeMsOverride) is int castBasis and > 0
            ? SpellCastTiming.Calculate(castBasis, castSpeedTotal) : SpellCastTiming.ForSkill(SkillsFor(player), effect, castSpeedTotal);
        if (supportedTiming is { } spellTiming)
        {
            spellTiming.ApplyTo(stats, Stats);
            // The native action divides by this skill's cast_speed_+% (0x1419e9f10): the total the server wait uses.
            if (Stat.CastSpeedPlusPct is var castKey && (castTimeUnmodified || castSpeedTotal != CastSpeedPct(stats)))
                stats[castKey] = castSpeedTotal;
        }
        // Preserve the legacy non-spell/attack display path; attack timing is outside this fix.
        else if (!castTimeUnmodified && (CastSpeedPct(stats) + supportCastSpeed) is int castSpeed and not 0 && SkillsFor(player).CastMs(effect) is int castMs and > 0)
        {
            int ms = (int)Math.Round(castMs / (1 + castSpeed / 100.0));
            if (Stat.VirtualBaseSpellCastTimeMs is var vk) stats[vk] = ms;
            if (Stat.HundredTimesCastsPerSecond is var hk) stats[hk] = (int)Math.Round(100_000.0 / Math.Max(1, ms));
        }
        // A spell's tooltip DPS is its own hit (SpellDamage) × casts per second, not the default attack's values that
        // came with the player's stats.
        int Get(uint k) => stats.GetValueOrDefault(k);
        // The client's spell action repeats the cast this many times (SpellRepeats); the server repeats its hits as many.
        int repeats = SpellRepeats(player, id, effect, Get);
        if (repeats > 0)
            stats[Stat.SpellRepeatCount] = repeats;
        else if (stats.ContainsKey(Stat.SpellRepeatCount))
            stats[Stat.SpellRepeatCount] = 0;
        // Network stats run no calculators. The native melee action (0x141b71600) and the bow base (0x141b6eb70)
        // read this final count.
        if (SkillsFor(player).IsAttack(effect) && Stat.AttackRepeatCount is var attackRepeatKey)
            stats[attackRepeatKey] = AttackRepeatCount(skills, supported, characterInputs);
        if (IsBladeFlurry(player, effect))
            stats[Stat.VirtualMaxChargedAttackStages] = BladeFlurryMaxStages(own, characterInputs);
        // Cyclone's client effect reads the final radius, not the increased-area input. Match AreaSkillHit.
        if (SkillArea.IsCyclone(SkillsFor(player).EffectId(effect)))
        {
            var areaStats = SkillAreaStatsTracked(player, own, effect, basePlayerStats, tracker);
            int AreaGet(uint key) => areaStats.GetValueOrDefault(key);
            int baseRadius = SkillArea.BaseRadius(skills.EffectId(effect), AreaGet);
            int increased = SkillArea.Increased(AreaGet, spell: false);
            int radiusPercent = SkillArea.RadiusPercent(AreaGet, spell: false);
            int radius = SkillArea.Radius(baseRadius, AreaGet, spell: false);
            if (Stat.ActiveSkillBaseAreaOfEffectRadius is var baseKey) stats[baseKey] = baseRadius;
            if (Stat.ActiveSkillAreaOfEffectRadius is var radiusKey)
                stats[radiusKey] = radius;
            if (areaStats.TryGetValue(Stat.VirtualCycloneSkillAreaOfEffectPlusPctFromMeleeRange, out int meleeRangeArea)
                && meleeRangeArea != 0)
                stats[Stat.VirtualCycloneSkillAreaOfEffectPlusPctFromMeleeRange] = meleeRangeArea;
            // Channelled Cyclone's conditional-radius path reads these derived stats instead of 0x4876.
            // Compute them before writing skill_area_of_effect_+%, or the base increase would count twice.
            if (Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal is var scaleKey) stats[scaleKey] = radiusPercent;
            if (Stat.SkillAreaOfEffectPlusPct is var areaKey) stats[areaKey] = increased;
            if (ServerTrace.Combat)
                ServerLog.EnqueueDiagnostic($"[gateway] Cyclone area: base {baseRadius}, radius {radius}, increased area {increased}%, radius scale {radiusPercent}%");
        }
        // Molten Strike's client ballistic/explosion builders read 0x1591 (0x14193efd0) for both scatter range and
        // explosion radius; its StatSet omits active_skill_base_area_of_effect_radius, whose base is 9 (0x141b6baa0).
        else if (GatewayProjectileSkillProfiles.IsMoltenStrike(SkillsFor(player).EffectId(effect)))
        {
            int AreaGet(uint name) => name == SkillArea.BaseIncreased
                ? own.GetValueOrDefault(name) + Get(Stat.MoltenStrikeRadiusPlusPct)
                : Get(name);
            int baseRadius = Get(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var br ? br : 9;
            int increased = SkillArea.Increased(AreaGet, spell: false);
            int radiusPercent = SkillArea.RadiusPercent(AreaGet, spell: false);
            int radius = SkillArea.Radius(baseRadius, AreaGet, spell: false);
            if (Stat.ActiveSkillAreaOfEffectRadius is var radiusKey) stats[radiusKey] = radius;
            if (Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal is var scaleKey) stats[scaleKey] = radiusPercent;
            if (Stat.SkillAreaOfEffectPlusPct is var areaKey) stats[areaKey] = increased;
        }
        // Other area skills (slams, sweeps, area spells): the client reads final radius (0x4876) as well as
        // total_skill_area_of_effect_radius_+%_including_final (0x1591) and skill_area_of_effect_+% (0xd7) for
        // visual scaling; publishing all three aligns client visuals with server SkillRadius.
        else if (Get(Stat.ActiveSkillBaseAreaOfEffectRadius) > 0 || SkillsFor(player).IsArea(effect))
        {
            bool spellArea = SkillsFor(player).IsSpell(effect) && !SkillsFor(player).IsAttack(effect);
            var areaStats = SkillAreaStatsTracked(player, own, effect, basePlayerStats, tracker);
            int AreaGet(uint key) => areaStats.GetValueOrDefault(key);
            bool sand = perforate && PerforateSand(player, effect);
            int baseRadius = perforate ? PerforateBaseRadius(sand, skills.BehaviourVariation(effect) == 3)
                : SkillArea.BaseRadius(skills.EffectId(effect), AreaGet);
            double areaMore = sand ? PerforateSandAreaMore(AreaGet) : 1;
            // An exerted slam's art grows with Seismic Cry's more area, as its hit does (radiusMore in Combat): the
            // client read the same area stats before and after the cry and drew the wave unchanged (live 2026-12-01,
            // Frida: total_skill_area_of_effect_radius_+%_including_final; server wave 79.8 → 96.6 cells).
            if (skills.HasType(effect, "Slam") && SeismicSlamArea(player) is var seismicArea and not 0
                    && WarcryCanExert(player, id, effect))
                areaMore *= Math.Max(0, 1 + seismicArea / 100.0);
            // Fist of War. The plain slam is drawn from the radius sent below; the ancestor's
            // blow from the parts: skill_area_of_effect_+% plus the blow's area, added (0x141b10be0, add at
            // 0x141b10c69), times skill_area_of_effect_+%_final. The final makes that product the plain area times the
            // blow's (live 2026-12-08: with the radius holding the blow the plain slams were drawn big, the blow small).
            int increasedArea = SkillArea.Increased(AreaGet, spellArea);
            int blowArea = Get(Stat.SupportAncestralSlamBigHitMaxCount) > 0 ? Get(Stat.SupportAncestralSlamBigHitAreaPlusPct) : 0;
            if (blowArea != 0 && Stat.SkillAreaOfEffectPlusPctFinal is var finalKey)
            {
                double partsIncreased = Math.Max(0.01, 1 + (increasedArea + blowArea) / 100.0);
                double target = SkillArea.Modifier(AreaGet, spellArea) * areaMore * Math.Max(0, 1 + blowArea / 100.0);
                stats[finalKey] = (int)Math.Round((target / partsIncreased - 1) * 100);
            }
            if (Stat.ActiveSkillAreaOfEffectRadius is var finalRadius)
                stats[finalRadius] = SkillArea.Radius(baseRadius, AreaGet, spellArea, areaMore);
            if (Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal is var scaleKey)
                stats[scaleKey] = SkillArea.RadiusPercent(AreaGet, spellArea, areaMore);
            if (Stat.SkillAreaOfEffectPlusPct is var areaKey)
                stats[areaKey] = increasedArea;
        }
        // Fist of War's blow is the client's own: its ancestral_slam_big_hit_counter buff
        // keeps the charge (Buff+0x40), counts the interval from its list (Buff+0x80: interval ms, max count;
        // 0x141e0c9f0, null there crashed it) and on a use with a charge draws the ancestor and adds the blow's
        // area (0x141e0cc20, 0x141b10c32). The server applies the blow's damage and area on the same rhythm (Combat).
        FistOfWarCounter(player, id, effect, Get(Stat.SupportAncestralSlamBigHitMaxCount),
            Get(Stat.AncestralSlamIntervalDuration));
        // The final secondary radius too (0x4879): Holy Sweep's hammer art scales to it over its base size
        // (0x1414f44b0, 0x1414f50e0), and at 0 the hammers were drawn at scale 0, never seen (live 2026-11-09).
        if (Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius) > 0
            && Stat.ActiveSkillSecondaryAreaOfEffectRadius is var secondaryRadius)
            stats[secondaryRadius] = SkillSecondaryRadius(player, own, SkillsFor(player).IsSpell(effect), effect,
                basePlayerStats, tracker);
        // Hammerfalls' controller times its waves by the skill's combined_main_hand_attack_speed_+% (0x141b1a270); with
        // none sent its waves kept 0.7 s whatever the attack speed (live 2026-11-11). The server's waves read the same.
        if (Get(Stat.HolySweepHammerfallRateMs) > 0 && Stat.CombinedMainHandAttackSpeedPlusPct is var combinedSpeed)
            stats[combinedSpeed] = SupportedMainHandAttackSpeedPct(player, id);
        // A trap or herald that deals secondary damage (Bear Trap carries the Spell type but no spell base damage,
        // Herald of Ice's shatter): its own secondary rows, before the attack/spell hit rows.
        if (!SkillsFor(player).IsAttack(effect) && Get(Stat.DisplaySkillDealsSecondaryDamage) != 0
            && SkillsFor(player).SecondaryHitDamage(effect, supported.Level, supported.Quality) is { IsZero: false } secondaryBase)
        {
            foreach (var (stat, value) in SecondaryPanelRows(player, Get, playerStats, supported, secondaryBase, id))
                if (stat is var key)
                    stats[key] = value;
        }
        else if (SkillsFor(player).IsAttack(effect) || SkillsFor(player).IsSpell(effect))
        {
            // One read of the gem's hit inputs serves its hit, its ailment rows and (dual-wielded) the off hand's.
            // Reap's more damage per Blood Charge held scales the hit itself, as AreaSkillHit does, so the damage
            // ranges, the ailment rows and the per-use/per-second rows agree.
            double bloodMore = BloodChargeDamageMore(player, name => name is var k ? own.GetValueOrDefault(k) : 0);
            if (perforate && !PerforateSand(player, effect)) bloodMore *= PerforateBloodDamageMore(Get);
            // A shield skill's rows are the shield's hit and swing (ShieldWeapon), as its hits are: the gem's own
            // AttackTime at the off hand's speed, without the main weapon's local attack speed.
            var shieldWeapon = ShieldWeapon(player, id);
            double chargeMore = ConditionalSupportMore(own, attack: SkillsFor(player).IsAttack(effect),
                chilled: false, lowLife: false, fullLife: false, lifetap: false,
                powerCharges: StandardChargeCount(player, ChargeType.Power),
                enduranceCharges: StandardChargeCount(player, ChargeType.Endurance));
            double hitMore = bloodMore * chargeMore * LyciaPanelMore(player, id, effect, supported);
            var inputs = SupportedHitInputsFor(player, id, weapon: shieldWeapon);
            SupportedHitInputs? offInputs = null;
            if (inputs is not null && hitMore != 1) inputs = inputs with { Raw = inputs.Raw.Scale(hitMore) };
            var supportedHit = inputs is null ? GameServer.Core.World.DamagePacket.Empty : SupportedHitFrom(inputs, suppress: true);
            // The skill's per-hand more multipliers, as its hits take them (SupportedSwingHit).
            var (mainHandMore, dualWieldMore) = SkillsFor(player).IsAttack(effect) && shieldWeapon is null
                ? HandDamageMore(player, own) : (1, 1);
            if (mainHandMore * dualWieldMore != 1) supportedHit = supportedHit.Scale(mainHandMore * dualWieldMore);
            var shieldSpeed = SkillsFor(player).IsAttack(effect) && shieldWeapon is not null
                ? SupportedOffHandAttackSpeed(player, id, shieldWeapon) : ((double Seconds, int IncreasedPct, int MorePct, int FinalPct)?)null;
            double seconds = SkillsFor(player).IsAttack(effect)
                ? shieldSpeed?.Seconds ?? SupportedAttackSeconds(player, id)
                : Math.Max(.001, (CastMs(player, effect, id) ?? 0) / 1000.0);
            var finalPlan = ManaStaffHitPlan(player,
                SkillHitPlan.ForSkill(SkillsFor(player), effect, supported.Level, supported.Quality), own);
            int criticalChance = SupportedCriticalChance(player, id);
            int criticalMultiplier = SupportedCriticalMultiplier(player, id);
            var accuracy = SkillsFor(player).IsAttack(effect) ? SupportedAccuracy(player, id) : default;
            bool attack = skills.IsAttack(effect);
            if (CriticalProhibitedBy(characterInputs, attack, own)) criticalChance = 0;
            int luck = CriticalExtraRollsFor(player, characterInputs, own);
            double damageFactor;
            if (attack)
                damageFactor = CriticalStrikePolicy.DamageFactor(characterInputs, criticalChance, criticalMultiplier, luck,
                    accuracy.Chance(Monsters.BaseEvasion(player.Pools.Level) ?? 0, false, false));
            else if (IsSecondaryCriticalSkill(skills, effect, finalPlan))
            {
                bool stable = CriticalStrikePolicy.IsUnexciting(characterInputs, own);
                damageFactor = CriticalStrikePolicy.DamageFactor(characterInputs, criticalChance, criticalMultiplier, luck,
                    bifurcate: false, stable: stable);
                stats[Stat.SpellEffectiveTotalChancePermyriadForHitToBeCritical] =
                    CriticalStrikePolicy.EffectiveChance(criticalChance, luck, bifurcate: false, stable);
                stats[Stat.SpellEffectiveTotalChancePermyriadForHitToBeDoubleCritical] = 0;
            }
            else
            {
                int finalChance = criticalChance;
                // Blade Vortex's repeats only add blades: its hits get no final repeat bonus, so the panel shows none.
                int bonusRepeats = own.GetValueOrDefault(Stat.SkillCannotGainRepeatBonuses) != 0 ? 0 : repeats;
                if (bonusRepeats > 0 && CriticalStrikePolicy.FinalRepeatIncrease(characterInputs, own) is long extra and not 0
                    && !CriticalProhibitedBy(characterInputs, attack: false, own))
                    finalChance = SupportedCriticalChanceFor(player, id, release: false, extraIncrease: extra);
                var projection = CriticalStrikePolicy.SpellPanel(characterInputs, own, criticalChance, criticalMultiplier,
                    luck, BifurcatesSpellCritical(characterInputs, own), bonusRepeats, finalChance);
                damageFactor = projection.Factor;
                criticalChance = projection.Chance;
                stats[Stat.SpellEffectiveTotalChancePermyriadForHitToBeCritical] = projection.Effective;
                stats[Stat.SpellEffectiveTotalChancePermyriadForHitToBeDoubleCritical] = projection.Twice;
            }
            var ranges = SkillsFor(player).IsAttack(effect)
                ? AttackPanelStats.Compute(finalPlan, supportedHit, 1 / seconds, damageFactor)
                : SpellPanelStats.Compute(finalPlan, supportedHit, 1 / seconds,
                    includeMainHand: true, damageFactor: damageFactor);
            foreach (var (key, value) in ranges)
                if (key is var statKey) stats[statKey] = value;
            if (SkillsFor(player).IsAttack(effect))
            {
                // Additional base time belongs in the duration row, not in an equivalent attack-speed penalty.
                int attackBaseMs = (shieldWeapon ?? WeaponFor(player)).AttackMs;
                if (additionalAttackMs != 0) attackBaseMs = SkillAttackTiming.BaseMilliseconds(attackBaseMs, additionalAttackMs);
                stats[Stat.MainHandAttackSpeedPlusPct] = (int)Math.Round((attackBaseMs / (seconds * 1000) - 1) * 100);
                stats[Stat.HundredTimesAttacksPerSecond] = (int)Math.Round(100 / seconds);
                // Shield Charge (and shield attacks, +0x311 = 0) read off_hand_attack_speed_+% (0x127, 0x141b58740) for
                // their end-attack time and combined_off_hand_attack_speed_+% / _final (0x211e / 0x531e, 0x141a70760)
                // for charge travel speed. Network skill stats run no calculators, so publish all three explicitly.
                if (shieldSpeed is { } shieldOffSpeed)
                {
                    stats[Stat.OffHandAttackSpeedPlusPct] = shieldOffSpeed.FinalPct;
                    stats[Stat.CombinedOffHandAttackSpeedPlusPct] = shieldOffSpeed.IncreasedPct;
                    stats[Stat.CombinedOffHandAttackSpeedPlusPctFinal] = shieldOffSpeed.MorePct;
                }
                int hitChance = accuracy.Chance(Monsters.BaseEvasion(player.Pools.Level) ?? 0, false, false);
                int evasiveHitChance = accuracy.Chance(Monsters.BaseEvasiveEvasion(player.Pools.Level) ?? 0, false, false);
                stats[Stat.MainHandAccuracyRating] = accuracy.Rating;
                stats[Stat.MainHandChanceToHitPct] = hitChance;
                stats[Stat.MainHandChanceToHitEvasiveMonstersPct] = evasiveHitChance;
                if (shieldWeapon is not null)
                {
                    // The client rolls the shield attack through its off-hand fields; the panel uses the main-hand rows.
                    int alwaysHit = accuracy.CannotBeEvaded ? 1 : 0;
                    stats[Stat.MainHandAlwaysHit] = alwaysHit;
                    stats[Stat.OffHandAlwaysHit] = alwaysHit;
                    stats[Stat.OffHandAccuracyRating] = accuracy.Rating;
                    stats[Stat.OffHandChanceToHitPct] = hitChance;
                    stats[Stat.OffHandChanceToHitEvasiveMonstersPct] = evasiveHitChance;
                }
                // A dual-wielded attack gem whose weapon restriction the off hand fits swings it too: its own rows,
                // with the same supports, and the per-use / per-second / attacks-per-second rows combine both hands
                // (alternating, or both at once for skill_double_hits_when_dual_wielding: AttackHands).
                var panelHands = shieldWeapon is null ? PanelHands(player, id) : AttackHand.Main;
                if (panelHands != AttackHand.Main && OffHandPanelStats(player, playerStats,
                        new TrackedStatMap(panelSources.MainHand, tracker), new TrackedStatMap(panelSources.OffHand, tracker),
                        stats.GetValueOrDefault(Stat.MainHandAttackSpeedPlusPct), own, effect) is { } offHand
                    && OffhandWeaponFor(player) is { } offWeapon)
                {
                    offInputs = SupportedHitInputsFor(player, id, weapon: offWeapon);
                    if (offInputs is not null && hitMore != 1)
                        offInputs = offInputs with { Raw = offInputs.Raw.Scale(hitMore) };
                    var offHit = offInputs is null ? GameServer.Core.World.DamagePacket.Empty : SupportedHitFrom(offInputs, suppress: true);
                    if (dualWieldMore != 1) offHit = offHit.Scale(dualWieldMore);
                    var offRows = offHand.ToDictionary(r => r.Stat, r => r.Value);
                    double offSeconds = SupportedOffHandAttackSeconds(player, id, offWeapon);
                    int offBaseMs = additionalAttackMs != 0
                        ? SkillAttackTiming.BaseMilliseconds(offWeapon.AttackMs, additionalAttackMs)
                        : offWeapon.AttackMs;
                    int offSpeed = (int)Math.Round((offBaseMs / (offSeconds * 1000) - 1) * 100);
                    offHand[offHand.FindIndex(row => row.Stat == Stat.OffHandAttackSpeedPlusPct)] = (Stat.OffHandAttackSpeedPlusPct, offSpeed);
                    var (perUse, perSecond, attacksPerSecond) = DualWieldPanel.Average(supportedHit, seconds, offHit,
                        offSeconds, damageFactor,
                        OffHandDamageFactor(player, characterInputs, n => offRows.GetValueOrDefault(n), own),
                        both: panelHands == AttackHand.Both,
                        bothSeconds: panelHands == AttackHand.Both ? SupportedAttackSeconds(player, id, AttackHand.Both) : null);
                    foreach (var (field, value) in offHand.Concat(OffHandDamageRows(offHit)))
                        if (field is var key)
                            stats[key] = value;
                    stats[Stat.DisplayHundredTimesDamagePerSkillUse] = perUse;
                    stats[Stat.HundredTimesDamagePerSecond] = perSecond;
                    stats[Stat.HundredTimesAttacksPerSecond] = attacksPerSecond;
                }
                // A skill only the main hand swings draws no Off Hand rows, whatever the character's default attack has.
                else if (panelHands == AttackHand.Main) stats[Stat.SkillUsesOffHand] = 0;
            }
            stats[SkillsFor(player).IsAttack(effect) ? Stat.MainHandCriticalStrikeChance : Stat.SpellCriticalStrikeChance] = criticalChance;
            stats[SkillsFor(player).IsAttack(effect) ? Stat.MainHandCriticalStrikeMultiplier : Stat.SpellCriticalStrikeMultiplier] = criticalMultiplier;
            // A spell flagged as dealing secondary damage (Vaal Detonate Dead) fills the secondary rows with its
            // hit and critical values; the panel then draws those instead of the spell rows.
            bool secondary = !SkillsFor(player).IsAttack(effect) && Get(Stat.DisplaySkillDealsSecondaryDamage) != 0;
            if (secondary)
            {
                foreach (var (stat, value) in PanelStats.HandDamage(supportedHit, "secondary"))
                    if (stat is var key) stats[key] = value;
                if (Stat.SecondaryCriticalStrikeChance is var sc) stats[sc] = criticalChance;
                if (Stat.SecondaryCriticalStrikeMultiplier is var sm) stats[sm] = criticalMultiplier;
            }
            // The damaging-ailment rows of this skill's hit, per hand for a (dual-wielded) attack, from the same inputs.
            string ailmentHand = SkillsFor(player).IsAttack(effect) ? "main_hand" : secondary ? "secondary" : "spell";
            var ailmentRows = inputs is null ? [] : SupportedAilmentRowsFrom(inputs, ailmentHand);
            // A spell inherits the default attack's hand rows with the player's stats: clear them, as the hit rows are.
            if (!SkillsFor(player).IsAttack(effect))
                ailmentRows.InsertRange(0, AilmentPanelStats.Rows("main_hand").Concat(AilmentPanelStats.Rows("off_hand")).Select(n => (n, 0)));
            if (offInputs is not null) ailmentRows.AddRange(SupportedAilmentRowsFrom(offInputs, "off_hand"));
            foreach (var (stat, value) in ailmentRows)
                if (stat is var key)
                    stats[key] = value;
        }
        // Movement and other skills whose base flag asks the panel for Damage per Use rather than per second.
        if (Stat.SkillShowAverageDamageInsteadOfDps is var showAverage)
            stats[showAverage] = Get(Stat.BaseSkillShowAverageDamageInsteadOfDps) != 0 ? 1 : 0;
        stats[OwnAuraRestriction.BaseAura] = own.GetValueOrDefault(OwnAuraRestriction.BaseAura);
        bool ownAura = OwnAuraRestriction.IsAura(stats);
        int actorRestriction = BuildOwnAuraRestriction(player);
        stats[OwnAuraRestriction.Aura] = ownAura ? 1 : 0;
        if (ownAura && actorRestriction != 0) stats[OwnAuraRestriction.SkillDisabled] = 1;
        stats[OwnAuraRestriction.Disabled] = actorRestriction;
        if (OwnAuraRestriction.IsAura(stats) && SublimeDisables(player, effect, playerStats))
            stats[OwnAuraRestriction.SkillDisabled] = 1;
        // Published like the own-aura reason (never zero over another); the client also derives it (FUN_1428d6330).
        if (CastingSpell(player, effect) && Stat.YourSpellsAreDisabled is var spellsOff
            && playerStats.GetValueOrDefault(spellsOff) != 0) stats[OwnAuraRestriction.SkillDisabled] = 1;
        // Triggered 0x1ce (0x14219c1f0, flag 0x80) needs +0xb0, but ignores +0xb1 (0x141ef22b0).
        // skill_unusable sets only +0xb1. Keep hard disables for weapons and unsupported payloads.
        bool weaponDisabled = SupportWeaponDisabledReason(player, effect, supported) is not null;
        uint TriggerOnlyFlag() => !weaponDisabled && (supported.WornGrant is not null
                && !supported.Supports.Any(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered))
            || TriggerPayloadExecutableForGem(player, id, supported))
            ? Stat.SkillUnusable : OwnAuraRestriction.SkillDisabled;
        if (GolemStat(own, Stat.SpellHasTriggerFromCraftedItemMod) != 0
            || supported.Supports.Any(s => s.Effect.Id == "SupportTriggerSpellOnSkillUse"))
        {
            stats[Stat.SpellUncastableIfTriggerable] = 1;
            stats[TriggerOnlyFlag()] = 1;
        }
        // These companion skills have a native instant action, which checks the disabled flag too.
        else if (own.GetValueOrDefault(Stat.TriggeredByFissureSupport) == 0
            && own.GetValueOrDefault(Stat.TriggeredByCrystalfallSupport) == 0
            && own.GetValueOrDefault(Stat.TriggeredByInfernalCry) == 0
            && own.GetValueOrDefault(Stat.TriggeredByShockwaveSupport) == 0
            && own.GetValueOrDefault(Stat.TriggeredByPyreSupport) == 0
            && supported.WornGrant is not { EffectId: GoreShockwaveEffect or StormCascadeEffect or ConsecrateEffect }
            && own.GetValueOrDefault(Stat.TriggeredByDivineCry) == 0
            && own.GetValueOrDefault(Stat.TriggeredPrismaticBurst) == 0 && TriggerOnlyReason(player, supported) is not null
            || weaponDisabled)
            stats[TriggerOnlyFlag()] = 1;
        // These display aliases use the same raw snapshot as the character derivation. Apply them after
        // runtime radius calculations so an already-derived selected AoE alias cannot count its base twice.
        int RawPanel(uint key) { tracker.Read(key); return panelSources.Raw.GetValueOrDefault(key); }
        int MainLocal(uint key) { tracker.Read(key); return panelSources.MainHand.GetValueOrDefault(key); }
        int OffLocal(uint key) { tracker.Read(key); return panelSources.OffHand.GetValueOrDefault(key); }
        int OwnPanel(uint key) => own.GetValueOrDefault(key);
        bool projectileAttack = SkillsFor(player).IsAttack(effect) && ResolveProjectilePanelParameters(effect) is not null;
        bool cyclone = SkillArea.IsCyclone(SkillsFor(player).EffectId(effect));
        foreach (var (stat, value) in PanelStats.Selected(RawPanel, OwnPanel, panelSources.PlayerLevel,
            MainLocal, OffLocal,
            panelSources.MainArmed, panelSources.OffArmed, projectileAttack, projectileAttack && panelSources.OffArmed))
            if (stat is var key && !(cyclone && key == Stat.SkillAreaOfEffectPlusPct))
                stats[key] = value;
        if (VaalSoulCost.Aura is var aura)
            stats[aura] = VaalSoulInput(player, playerStats, own, VaalSoulCost.Aura);
        if (SkillsFor(player).VaalBudget(effect, supported.Level) is not null)
            foreach (uint soulKey in VaalSoulCost.Inputs) stats[soulKey] = VaalSoulInput(player, playerStats, own, soulKey);
        if (SkillsFor(player).EffectId(effect) == "BallLightningAltX")
            stats[Stat.ProjectileSpeedPlusPct] = OrbitingBallLightningSpeedPercent(playerStats.GetValueOrDefault, OwnPanel);
        else if (GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(skills.EffectId(effect)))
            stats[Stat.ProjectileSpeedPlusPct] = SpectralThrowSpeedPercent(playerStats.GetValueOrDefault, OwnPanel);
        else if (FiresArrows(effect, playerStats.GetValueOrDefault(Stat.MainHandWeaponType),
            own.GetValueOrDefault(Stat.SkillCanFireArrows)))
        {
            // Client 0x141bb35f0 reads arrow_speed_+% for bow arrow skills; include support more/less multipliers once.
            double scaledArrow = ProjectileSpeed.Scale(
                100, playerStats.GetValueOrDefault, OwnPanel, firesArrows: true);
            stats[Stat.ArrowSpeedPlusPct] = (int)Math.Clamp(
                Math.Floor(scaledArrow + .5) - 100, -99, int.MaxValue);
        }
        // The next bow attack's arrows (The Gluttonous Tide, Spinehail): the client draws its volley from this record. A totem,
        // a trap and a mine do not fire them, a triggered skill only those of a sacrificed minion.
        if (own.GetValueOrDefault(Stat.SkillCanFireArrows) != 0
            && own.GetValueOrDefault(Stat.IsTotem) == 0 && PlacedKind(supported) == default
            && MinionArrowsFor(player, effect) + (BowArrowsFor(player, effect) is int waiting and > 0
                && TriggerOnlyReason(player, supported) is null ? waiting : 0) is int bowArrows and > 0)
            stats[Stat.NumberOfAdditionalArrows] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.NumberOfAdditionalArrows) + bowArrows);
        ApplyProjectilePanelStats(effect, stats, playerStats.GetValueOrDefault(Stat.MainHandWeaponType));
        // These native actions read the derived fall speed directly from the network skill record.
        var summon = SummonData.Find(effectId);
        bool directBlastRain = DirectBlastRain(player, effectId, supported);
        if (directBlastRain || IsRainOfArrowsVariant(effectId) || effectId is TrarthusBlastRain or ConflagrationEffect
            || IsStormRain(effectId) || summon is { Family: "Clone" })
            stats[Stat.ArrowRainFallSpeedPlusPct] = RainOfArrowsFallSpeed(player, id, characterInputs, supported.Stats);
        if (directBlastRain)
            stats[Stat.TotalNumberOfArrowsToFire] = GroundArrow.Parameters.Resolve(stats.GetValueOrDefault, 1, true).Count;
        if (effectId == ConflagrationEffect)
            stats[Stat.TotalNumberOfArrowsToFire] = ConflagrationArrowCount(stats.GetValueOrDefault);
        if (IsStormRain(effectId))
        {
            int count = GroundArrow.Parameters.Resolve(stats.GetValueOrDefault, 1, true).Count;
            stats[Stat.TotalNumberOfArrowsToFire] = StormRainArrowCount(stats.GetValueOrDefault, count);
            stats[Stat.PrismaticRainBeamFrequencyMs] = StormRainBeamInterval(stats.GetValueOrDefault);
        }
        if (SkillsFor(player).VaalBudget(effect, supported.Level) is not null)
            PublishVaalRageCost(player, id, stats);
        else if (ChainbreakerRageCost(Get) is > 0 and var rageCost)
            stats[Stat.RageCost] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.RageCost) + rageCost);
        // Native CanStart reads final limits, not the base inputs in the gem's stat set.
        // Network stat snapshots do not run the client's stat calculators.
        void Publish(uint stat, int value) { if (stat is var key) stats[key] = value; }
        // A cost of a share of maximum mana over time (Bladefall of Trarthus): its final, virtual per-minute amount.
        bool paysLife = Lifetap.ConvertsCostToLife(own, stats, skills.IsAttack(effect));
        if (Get(Stat.BaseManaCostPctPerMinute) is int costPct and > 0)
            Publish(Stat.ManaCostPerMinute, BladefallVolleys.ManaPerMinute(costPct, paysLife ? player.Pools.Life : player.Pools.Mana));
        else if ((skills.HasType(effect, "Link") || IsLinkSkill(player, effect)) && Get(Stat.ManaCostPerMinute) is int linkCost and > 0)
            Publish(Stat.ManaCostPerMinute, EffectiveLinkCostPerMinute(linkCost, playerStats.GetValueOrDefault, own.GetValueOrDefault, paysLife));
        // Network skill stats skip the client's cost-conversion calculators (0x141eedb80 reads mana_cost and
        // life_cost directly). Publish the final admitted Mana and Life costs on the wire so the client matches
        // server admission (Lifetap/Blood Magic, Deathmarked, Cannibalistic Rite), while leaving
        // SupportedSkill/SupportedStats unchanged for server cost accounting.
        if (paysLife)
        {
            Publish(Stat.SkillCostLifeInsteadOfMana, 1);
            int manaCost = Get(Stat.ManaCost);
            if (manaCost > 0)
            {
                Publish(Stat.LifeCost, (int)Math.Min(int.MaxValue, (long)Math.Max(0, Get(Stat.LifeCost)) + manaCost));
                Publish(Stat.ManaCost, 0);
            }
            int manaPerMinute = Get(Stat.ManaCostPerMinute);
            if (manaPerMinute > 0)
            {
                Publish(Stat.LifeCostPerMinute, (int)Math.Min(int.MaxValue, (long)Math.Max(0, Get(Stat.LifeCostPerMinute)) + manaPerMinute));
                Publish(Stat.ManaCostPerMinute, 0);
            }
        }
        else if (Get(Stat.MarkSkillsCostNoMana) != 0 && skills.HasType(effect, "Mark"))
        {
            Publish(Stat.ManaCost, 0);
        }
        else if (ManaRecoveryRules.LifeCostSplitPct(Get, skills.IsAttack(effect)) is int split and > 0
            && own.TryGetValue(Stat.ManaCost, out int baseMana))
        {
            var (remainingMana, _, convertedLife) = ManaRecoveryRules.SplitCostToLife(
                baseMana, Get, skills.IsChannelled(effect),
                ScopedManaCostMore(player, SkillCostMore(player, own), skills.HasType(effect, "Lightning"), Get), split);
            Publish(Stat.ManaCost, remainingMana);
            if (convertedLife > 0)
                Publish(Stat.LifeCost, (int)Math.Min(int.MaxValue, (long)Math.Max(0, Get(Stat.LifeCost)) + convertedLife));
        }
        if (freeManaFromRecovery || Get(Stat.NoManaCost) != 0)
        {
            Publish(Stat.ManaCost, 0);
            Publish(Stat.ManaCostPerMinute, 0);
        }
        if (Get(Stat.LifeCost) is > 0 and var lifeCost
            && Get(Stat.SkillLifeCostPlusPctFinalWhileOnLowLife) is var lowLifeCost and not 0
            && CriticalOnLowLife(player, stats))
            Publish(Stat.LifeCost, LowLifeSkillCost(lifeCost, lowLifeCost));
        if (Get(Stat.LifeCost) is int totalLife and > 0)
            Publish(Stat.LifeCost, ManaRecoveryRules.AdjustTotalLifeCost(totalLife, Get, skills.IsChannelled(effect)));
        // Whispers of Infinity: the final Mana and Life costs go on the wire as one es_cost, matching admission
        // (SkillCostLocked), so the client checks and spends Energy Shield instead of Mana or Life.
        if (Get(Stat.BaseSkillsCostEsInsteadOfManaLife) != 0)
        {
            long upfront = (long)Math.Max(0, Get(Stat.ManaCost)) + Math.Max(0, Get(Stat.LifeCost));
            if (upfront > 0)
            {
                Publish(Stat.EsCost, (int)Math.Min(int.MaxValue, Math.Max(0, Get(Stat.EsCost)) + upfront));
                Publish(Stat.ManaCost, 0);
                Publish(Stat.LifeCost, 0);
            }
        }
        // Transformer, Reciprocation and Battery Staves grant spend_energy_shield_for_costs_before_mana locally to
        // socketed skills; network skill stats run no calculator, so publish its public virtual flag for the client.
        if (own.GetValueOrDefault(Stat.SpendEnergyShieldForCostsBeforeMana) != 0)
            Publish(Stat.VirtualSpendEnergyShieldForCostsBeforeMana, 1);
        // From Below (Reclaimed Malevolence) and melee-without-mana-cost: client 0x1428a36c0 checks
        // skill_usable_with_insufficient_mana (0x378e) on wire skill stats because network snapshots skip calculators.
        if (Get(Stat.ReclaimedMalevolenceNotableAbyssHypnotic) != 0 && skills.IsSpell(effect)
            || Get(Stat.MeleeAttacksUsableWithoutManaCost) != 0 && skills.IsAttack(effect) && skills.IsMelee(effect))
            Publish(Stat.SkillUsableWithInsufficientMana, 1);
        // Bladefall of Trarthus' volley interval: 0 hung the client on its first use (#584).
        if (Get(Stat.BladefallBaseVolleyFrequencyMs) is int volleyMs and > 0)
            Publish(Stat.BladefallVolleyFrequencyMs, BladefallVolleys.FrequencyMs(volleyMs,
                Get(Stat.BladefallVolleyFrequencyPlusPctPer100MaximumMana), player.Pools.Mana));
        if (summon is { LimitStat: > 0 })
        {
            int limit = SummonLimit(player, summon, supported);
            Publish(summon.FinalLimitStat, limit);
            Publish(summon.LimitStat, limit);
        }
        if (SkillsFor(player).EffectId(effect) is "DominatingBlow" or "DominatingBlowAltX")
            foreach (var rarity in new[] { MonsterRarity.Normal, MonsterRarity.Magic, MonsterRarity.Rare })
                if (HitSummonDefinition(SkillsFor(player).EffectId(effect), rarity) is { } sentinel)
                    Publish(sentinel.FinalLimitStat, SummonLimit(player, sentinel, supported));
        if (SkillsFor(player).EffectId(effect) is "Absolution" or "AbsolutionAltX" or "VaalAbsolution"
            or "DominatingBlow" or "DominatingBlowAltX" or "VaalDomination")
        {
            Publish(Stat.SkillBehaviourVariation, SkillsFor(player).BehaviourVariation(effect));
            bool absolution = SkillsFor(player).EffectId(effect)!.Contains("Absolution", StringComparison.Ordinal);
            string family = absolution ? "absolution_sentinels" : "dominated_monsters";
            uint display = absolution ? Stat.DisplayMaxUpgradedSentinelsOfAbsolution : Stat.DisplayMaxUpgradedSentinelsOfDominance;
            int basis = GolemStat(own, Stat.Of("base_max_number_of_vaal_" + family));
            if (basis == 0) basis = GolemStat(own, display);
            Publish(Stat.Of("max_number_of_vaal_" + family), SupportedMinionLimit(ApplyDarkMonarchLimit(Math.Clamp(basis
                + GolemStat(playerStats, Stat.Of("base_max_number_of_vaal_" + family))
                + GolemStat(playerStats, Stat.Of("max_number_of_vaal_" + family)), 0, 200),
                n => GolemStat(playerStats, n), absolution ? "VaalAbsolution" : "VaalDomination"), own));
            foreach (uint count in new[] { Stat.NumberOfActiveAbsolutionSentinels, Stat.NumberOfActiveVaalAbsolutionSentinels,
                Stat.NumberOfDominatedMonsters, Stat.NumberOfDominatedVaalMonsters }) Publish(count, GolemStat(playerStats, count));
        }
        if (GolemData.Find(SkillsFor(player).EffectId(effect)) is { IsGolem: true })
            Publish(Stat.NumberOfGolemsAllowed, GolemRosterLimit(own, playerStats));
        var placed = PlacedKind(supported);
        if (placed.Trap || placed.Mine)
        {
            int limit = PlacedSkillLimit(player, supported, placed.Mine);
            Publish(placed.Mine ? Stat.NumberOfRemoteMinesAllowed : Stat.NumberOfTrapsAllowed, limit);
            Publish(placed.Mine ? Stat.SkillDisplayNumberOfRemoteMinesAllowed : Stat.SkillDisplayNumberOfTrapsAllowed, limit);
            Publish(placed.Mine ? Stat.SkillIsMined : Stat.SkillIsTrapped, 1);
            Publish(placed.Mine ? Stat.NumberOfMinesToPlace : Stat.NumberOfTrapsToThrow,
                PlacedSkillCount(player, supported, placed.Mine));
            int frenzy = StandardChargeCount(player, ChargeType.Frenzy);
            // Read the same additive inputs as placement, before final cast speed is projected into the skill stats.
            int ThrowStat(uint key) => GolemStat(supported.Stats, key) + GolemStat(playerStats, key);
            int throwSpeed = PlacedThrowIncrease(ThrowStat, placed.Mine, frenzy, PlacedWeaponThrowSpeed(player, ThrowStat, placed.Mine));
            Publish(placed.Mine ? Stat.VirtualMineThrowingSpeedPlusPct : Stat.VirtualTrapThrowingSpeedPlusPct, throwSpeed);
            string? placedEffect = SkillsFor(player).EffectId(effect);
            if (IsLightningSpireTrap(placedEffect))
                Publish(Stat.LightningTowerTrapIntervalDurationMs, LightningSpireInterval(player, ThrowStat));
            if (IsSeismicTrap(placedEffect))
                Publish(Stat.PhysCascadeTrapIntervalDurationMs, SeismicTrapInterval(player, ThrowStat));
            if (Get(Stat.TrapTriggerRadiusPlusPct) is int triggerPct and not 0)
                Publish(Stat.VirtualTrapTriggerRadiusPlusPct, triggerPct);
            if (Get(Stat.ThrowTrapsInCircleRadius) is int circleRadius and > 0)
                Publish(Stat.VirtualThrowTrapsInCircleRadius, circleRadius);
            bool spellArea = !SkillsFor(player).IsAttack(effect);
            var areaStats = SkillAreaStatsTracked(player, own, effect, basePlayerStats, tracker);
            int AreaGet(uint key) => areaStats.GetValueOrDefault(key);
            int baseRadius = SkillArea.BaseRadius(SkillsFor(player).EffectId(effect), Get);
            Publish(Stat.ActiveSkillBaseAreaOfEffectRadius, baseRadius);
            Publish(Stat.ActiveSkillAreaOfEffectRadius, SkillArea.Radius(baseRadius, AreaGet, spellArea));
            Publish(Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal, SkillArea.RadiusPercent(AreaGet, spellArea));
            Publish(Stat.SkillAreaOfEffectPlusPct, SkillArea.Increased(AreaGet, spellArea));
        }
        if (GolemStat(own, Stat.IsTotem) != 0)
        {
            // Native PlacementWrap::CanStart (0x141962e30) refuses any totem skill when number_of_totems_allowed
            // (0x3be) is 0, and network stat snapshots skip its calculator (0x1427b75c0).
            var totemStats = SupportedStats(player, id);
            int totemLimit = TotemLimit(player, id, totemStats);
            Publish(Stat.NumberOfTotemsAllowed, totemLimit);
            Publish(Stat.SkillDisplayNumberOfTotemsAllowed, totemLimit);
            Publish(Stat.SkillIsTotemified, 1);
            Publish(Stat.TotemRange, (int)Math.Round(TotemTargetRange(player, id, totemStats)));
            if (Get(Stat.BaseTotemDuration) is int baseTotemMs and > 0)
                Publish(Stat.TotemDuration, (int)Math.Round(baseTotemMs * Math.Max(0, 100 + Get(Stat.TotemDurationPlusPct)) / 100.0));
        }
        if (SkillsFor(player).IsBrand(effect))
        {
            Publish(Stat.BrandsPerTargetLimit, BrandMaxPerTarget(playerStats, own));
            if (GolemStat(own, Stat.BaseSigilRepeatFrequencyMs) > 0)
                Publish(Stat.SigilRepeatFrequencyMs, (int)Math.Round(1000 * BrandActivationSeconds(player, supported, playerStats)));
            if (GolemStat(own, Stat.BaseSecondarySkillEffectDuration) > 0)
                Publish(Stat.SecondarySkillEffectDuration, (int)Math.Round(1000 * BrandDetachedDurationSeconds(playerStats, own)));
        }
        Publish(Stat.SkillIsInstant, GolemStat(own, Stat.BaseSkillIsInstant) != 0 ? 1 : 0);
        // A Pact's charges: when its cast ends the client empowers the pact with
        // virtual_skill_empowers_next_x_spells_cast (0x141b47030 → slot +0x4f0, 0x141d205a0):
        // skill_empowers_next_x_spells_cast, plus pact_empowers_next_x_spells_cast when is_pact (0x1428ca5a0), which
        // network stat snapshots don't calculate. Without it the pact gets no charges and draws no empowered spell
        // (live 2026-12-15). is_pact is the Pact skill type's flag, which skill stats don't carry.
        if (Get(Stat.SkillEmpowersNextXSpellsCast) + (IsPactSkill(player, effect) ? Get(Stat.PactEmpowersNextXSpellsCast) : 0)
            is int empowers and > 0)
            Publish(Stat.VirtualSkillEmpowersNextXSpellsCast, empowers);
        if (CurseCatalog.Hex(SkillsFor(player).EffectId(effect) ?? ""))
        {
            Publish(Stat.ActiveSkillBaseAreaOfEffectRadius, 22);
            Publish(Stat.ActiveSkillAreaOfEffectRadius, CurseRadius(player, id, OwnAuraRestriction.IsAura(own), supported, playerStats));
        }
        // Armour on the Defence tab belongs to the player (0x1b3). Copying it into every skill sent
        // one 0x1b4 per skill whenever Inexorable switched on or off. Strip only inherited values after
        // calculating damage, keeping local modifiers and the armour input for Molten Shell's limit.
        if (!own.ContainsKey(Stat.MoltenShellDamageAbsorbLimitPctOfArmour))
        {
            if (!own.ContainsKey(Stat.PhysicalDamageReductionRating)) stats.Remove(Stat.PhysicalDamageReductionRating);
            if (!own.ContainsKey(Stat.PhysicalDamageReductionRatingPlusPct)) stats.Remove(Stat.PhysicalDamageReductionRatingPlusPct);
        }
        var skillStatsList = stats.StatsListUntracked(build?.BaseStats, out overlayOut);
        if (SkillsFor(player).FindByRow(id, effect, supported.Level, skillStatsList) is { } skill)
        {
            if (appliedSkillCosmetic && Stat.SkillArtVariation is var extraArtKey
                && stats.TryGetValue(extraArtKey, out int extraArt) && extraArt != 0 && skill.ExtraStatSets.Count > 0)
                skill = skill with
                {
                    ExtraStatSets =
                    [
                        .. skill.ExtraStatSets.Select(set => (set.Row,
                            (IReadOnlyList<(uint, int)>)[.. set.Stats.Where(s => s.Item1 != extraArtKey), (extraArtKey, extraArt)]))
                    ]
                };
            // Per gem, every time a stat rebuild walks the bar: 1264 lines (up to 64 in one second) in a 3-minute
            // fight, ~45 KB/s of log, which the rebuild then waited on. Only under Game_TRACE=skills.
            if (ServerTrace.Skills)
                ServerLog.EnqueueDiagnostic($"[gateway] gem skill 0x{skill.Id:x4} {name} level {level} quality {quality} (effect {effect}): GEPL {skill.EffectsPerLevelRow}, " +
                    $"GESSPL {skill.StatSetsPerLevelRow}, " + string.Join(", ", own.Select(kv => $"{Stats.Name(kv.Key)} {kv.Value}")));
            statsOut = stats;
            return skill with { Supports = [.. supported.Supports.Select(s => SkillsFor(player).FindByRow(0, s.Effect.Row, s.Gem.Level))
                .OfType<GrantedSkill>().Select(s => new GrantedSupport(s.EffectsPerLevelRow, s.StatSetsPerLevelRow)
                { ExtraStatSets = [.. s.ExtraStatSets.Select(e => e.Row)] })] };
        }
        return null;
    }

    // What a skill bar slot holds, as saved (CharacterSaves): a gem or the default attack by GrantedEffects Id (skill ids
    // change with the socketed gems), a basic action as "Action/<ActionTypes Id>" ("Action/Move": "Move only" on a mouse
    // button), "" for a cleared slot. Null for an id the server does not know.
    public static string? SkillBarEntry(Player player, ushort skillId) =>
        skillId == 0 ? "" : SkillEffectId(player, skillId) ?? (SkillsFor(player).ActionName(skillId) is { } a ? "Action/" + a : null);

    static string? BindSkillBar(Player player, byte slot, ushort skillId)
    {
        if (slot >= InstanceProtocol.SkillBarSlots) return null;
        return Saves.Atomically(() =>
        {
            string? entry;
            if (SkillsFor(player).IsGemSkill(skillId))
            {
                var selected = PlayerSkillSourcesNow(player).FirstOrDefault(source => source.Id == skillId && source.Active);
                if (selected is null || SkillsFor(player).EffectId(selected.Effect) is not { } effect) return null;
                // The built-in Detonate Mines has its own D button and never takes a bar slot (live 3.30): nothing
                // is saved, and the bar sent back takes it off the slot the client put it in.
                if (effect == BuiltInDetonateMinesEffect) return "";
                entry = effect;
                if (selected.SourceGem is { } gem)
                {
                    if (ItemsOf(player).EnsureSkillBarGemId(selected.Identity.Host, selected.Identity.Socket, gem) is not Guid id)
                        return null;
                    entry = SkillBarLayout.GemBinding(id, effect);
                }
            }
            else entry = SkillBarEntry(player, skillId);
            if (entry is null) return null;
            SkillBarLayout.Bind(CharacterName(player), slot, entry, ItemsOf(player).WeaponSet);
            return entry;
        });
    }

    // The saved skill bar as the player's current skill ids, sent with S→C 0x53 together with the per-slot option
    // masks (0x53 sets them, so 0 would clear "Always Attack Without Moving": a slot the player never touched is sent
    // its skill's own default, AttackInPlaceDefaults). The default attack goes on slot 0 (left mouse button) only when
    // nothing at all was saved for that slot; nothing is sent without a saved bar, so the client keeps its own default.
    public static Task SendSkillBar(Player player) =>
        Send(player, [], "0x0053 current skill bar", atGate: () => SkillBarAtGate(player));

    static byte[]? SkillBarAtGate(Player player, byte[]? prepared = null)
    {
        if (!player.HasClient && QuestKillCommitOutput is null && Program.ViewOf.Value is null && !VerifyPresentations)
        {
            player.SkillBarPending = Program.HasDroppedOutbox(player);
            if (player.SkillBarPending) return null;
        }
        return prepared ?? SkillBarRecord(player);
    }

    // A 0x2bc Actor skill update is queued into the current lockstep frame (WorldOutput) and processed by the client
    // when it steps that frame, whereas 0x0053 is an instance packet handled immediately on receipt. Wait two lockstep
    // frames on wall-clock time (coalesced via SkillBarRestoreGeneration, working both while playing and while paused)
    // so 0x0053 always arrives after the client has applied 0x2bc and cannot be overwritten by it.
    public static Task RestoreSkillBarAfterActorUpdate(Player player, bool force = false)
    {
        var pending = PendingBarRestores.GetOrCreateValue(player);
        int gen;
        lock (pending)
        {
            // The generation moves with the force: a newer call must both supersede this timer and be the one whose
            // force the timer reads, or a stale one consumes it (review 2026-11-26).
            pending.Force |= force;
            gen = Interlocked.Increment(ref player.SkillBarRestoreGeneration);
        }
        var area = player.Area;
        Task Restore()
        {
            bool forced;
            lock (pending)
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
                    || player.SkillBarRestoreGeneration != gen) return Task.CompletedTask;
                forced = pending.Force;
                pending.Force = false;
            }
            return SendSkillBarHoldingGuard(player, forced);
        }
        if (player.Connection.LockstepClient)
            _ = Task.Delay(2 * FrameMs + 16).ContinueWith(_ => player.Frames.Run(Restore));
        else if (area.Driven && InAreaFrame(player))
        {
            // Predictive writes the bar immediately, but the Actor update is still in this frame's AreaDelta.
            // A restore requested by another deferred callback can be drained in the very same Step.
            long frame = area.Frame;
            area.Defer(a =>
            {
                if (!ReferenceEquals(player.Area, a)) return;
                if (a.Frame == frame) a.Timers.After(frame, 1, timer => _ = Restore(), source: CombatLifetime);
                else _ = Restore();
            });
        }
        else if (!Program.AfterSendProjection(player, () => _ = Restore())) return Restore();
        return Task.CompletedTask;
    }

    // The bar re-creates every slot's cooldown entry, so a held guard's frozen entry goes out again behind it, or its
    // cooldown counts while the buff runs (issue #1127). Built at the send gate, as SendSkills' re-hold is.
    // A skill-list update schedules this restore for its own bindings, but during a guard's buff the list changes far
    // more often than the bar does: every rebuild re-creates the slots' cooldown entries and replays the ring, which
    // the re-held entry behind it cannot stop (the client applies the rebuild after that entry; live 2026-11-25, a 5-10 %
    // sweep on every move or cast). While a guard is held, the same bar goes out only once.
    static readonly RuleTable<Player, byte[]> HeldSkillBar = new();

    // A forced restore cancels an earlier pending one while it coalesces, but the force itself must survive that: the
    // aura toggle's own 0x0053 was dropped that way on lockstep (review 2026-11-26).
    sealed class PendingBarRestore { public bool Force; }
    static readonly RuleTable<Player, PendingBarRestore> PendingBarRestores = new();

    static async Task SendSkillBarHoldingGuard(Player player, bool force = false)
    {
        // An entry left in the store by a finished guard still answers TryGetValue: only a running buff may hold the
        // bar back, or every later unchanged restore would stay suppressed for the rest of the area (review 2026-11-26).
        if (TriggeredGuards.TryGetValue(player, out var running) && running.Until > AreaTime(player)
            && TriggeredGuardCurrent(player, running) && SkillBarRecord(player) is { Length: > 0 } bar)
        {
            HeldSkillBar.TryGetValue(player, out var prev);
            if (force || prev is null || !prev.AsSpan().SequenceEqual(bar))
            {
                // The copy is what the compare above needs: the send writes into the packet's own buffer (the client
                // receives it encrypted), so an array kept past the send no longer holds the bar (live 2026-11-25).
                HeldSkillBar.AddOrUpdate(player, bar.ToArray());
                await Send(player, [], "0x0053 current skill bar (held)", atGate: () => SkillBarAtGate(player, bar));
                // A rebuild re-creates every slot's cooldown entry at the skill's own rate, so the held entry follows
                // it. Only a rebuild: the entry repeats with nothing to replay it, and a repeated entry replays the
                // bar's animation too (11-skills §9).
                await SendOwnWorldRecord(player, [], "0x02bc guard cooldown re-held after the skill bar",
                    atGate: () => HeldGuardCooldownRefresh(player));
            }
            return;
        }
        HeldSkillBar.Remove(player);
        await SendSkillBar(player);
    }

    // A bind received while an earlier refresh waits for the send gate must win over that refresh.
    // Resolve a saved slot's effect, specific gem, or basic action to the skill id the client uses now.
    // Taken out of SkillBarRecord so the slot options can be read
    // against the same bar (AttackInPlaceDefaults).
    public static ushort[] SkillBarIds(Player player, IReadOnlyDictionary<int, string>? saved)
    {
        // When a caller (e.g. Messages.cs 0x004f/0x0052) passes the raw Save.SkillBar dictionary while Weapon Set 2
        // is active, project the Set 2 slot range (WeaponSet2SlotOffset..). Already-sliced 0..12 dictionaries pass through.
        if (ItemsOf(player).WeaponSet == 1 && saved is { Count: > 0 }
            && saved.Keys.Any(k => k >= CharacterSaves.WeaponSet2SlotOffset))
        {
            var set2 = new Dictionary<int, string>();
            foreach (var (k, v) in saved)
                if (k >= CharacterSaves.WeaponSet2SlotOffset)
                    set2[k - CharacterSaves.WeaponSet2SlotOffset] = v;
            saved = set2;
        }
        var ids = new ushort[InstanceProtocol.SkillBarSlots];
        var byEffect = GemSkillEffects(player).Select(g => (g.Id, Effect: SkillsFor(player).EffectId(g.Effect)))
            .Append((Id: SkillCatalog.FirstSkillId, Effect: SkillEffectId(player, SkillCatalog.FirstSkillId)))
            .Where(e => e.Effect is not null).GroupBy(e => e.Effect!).ToDictionary(g => g.Key, g => g.First().Id);
        if (saved is { Count: > 0 })
        {
            if (saved.Values.Any(entry => SkillBarLayout.BoundGemEffect(entry) is not null))
                foreach (var source in PlayerSkillSourcesNow(player))
                    if (source.Active && source.SourceGem?.SkillBarGemId is Guid gem && SkillsFor(player).EffectId(source.Effect) is { } effect)
                        byEffect.TryAdd(SkillBarLayout.GemBinding(gem, effect), source.Id);
            foreach (var (slot, entry) in saved)
            {
                if (slot < 0 || slot >= ids.Length) continue;
                if (entry.StartsWith("Action/") && SkillsFor(player).ActionSkillId(entry["Action/".Length..]) is ushort action) ids[slot] = action;
                else if (byEffect.TryGetValue(entry, out ushort id)) ids[slot] = id;
            }
        }
        if (saved is not { Count: > 0 } || !saved.ContainsKey(0)) ids[0] = SkillCatalog.FirstSkillId;
        foreach (var build in GameEvents.SkillBarBuilding.For(player)) build(player, ids);
        return ids;
    }

    // The "Always Attack Without Moving" bits a slot carries by its skill's own data: ActiveSkillType
    // AttackInPlaceIsDefault (row 82; artillery_ballista's ActiveSkills row carries it, the default attack's does
    // not). The client ticks such a box itself, and 0x53 overwrites both masks (instance +0xcfd0 / +0xcfd2), so a bar
    // sent with 0 unticks it -- and then the client's ground press carries no flag 0x0001, its action asks MoveTo for
    // the aim with the weapon's range instead of for its own cell, and it walks up to a far aim while every following
    // action start puts it back. The saved mask, once the player has touched a box, always wins.
    public static ushort AttackInPlaceDefaults(Player player, IReadOnlyList<ushort> ids)
    {
        ushort mask = 0;
        for (int slot = 0; slot < ids.Count && slot < 16; slot++)
            if (ids[slot] != 0 && GemSkillEffects(player).FirstOrDefault(g => g.Id == ids[slot]) is { Name: not null } gem
                && SkillsFor(player).HasType(gem.Effect, "AttackInPlaceIsDefault")) mask |= (ushort)(1 << slot);
        return mask;
    }

    sealed record LastSkillBar(ushort[] Ids, byte WeaponSet);
    static readonly Store<Player, LastSkillBar> LastSentSkillBar = new();

    internal static byte[]? SkillBarRecord(Player player)
    {
        FillSkillBar(player);
        byte weaponSet = ItemsOf(player).WeaponSet;
        var save = CharacterSaves.Load(CharacterName(player));
        var saved = CharacterSaves.SkillBarForSet(save, weaponSet);
        if (saved.Count == 0 && GameEvents.ExtraSkills(player).Count == 0) return null;
        var ids = SkillBarIds(player, saved);
        LastSentSkillBar.AddOrUpdate(player, new LastSkillBar(ids, weaponSet));
        var (savedAttackInPlace, savedMask52) = CharacterSaves.SkillBarOptions(save, weaponSet);
        ushort attackInPlace = savedAttackInPlace ?? AttackInPlaceDefaults(player, ids), mask52 = savedMask52 ?? 0;
        return InstanceProtocol.SkillBar(ids, attackInPlace, mask52);
    }

    // Puts the skills that are nowhere on the saved bar into its empty slots (SkillBarLayout), leaving every other slot as
    // it is: the default attack on the left mouse button of a new bar, each gem skill of the equipment on the right mouse
    // button or the next empty slot. True when the bar changed (saved).
    public static bool FillSkillBar(Player player)
    {
        if (player.Closed || player.LeavingArea || player.RageRetired || HardcoreProgressBlocked(player)) return false;
        string character = CharacterName(player);
        byte weaponSet = ItemsOf(player).WeaponSet;
        var save = CharacterSaves.Load(character);
        bool InInventory(Guid gem) => ItemsOf(player).AnyOwnedItem(item => IsBoundGem(item, gem));
        if (CharacterSaves.SkillBarForSet(save, weaponSet).Values.Any(entry => SkillBarLayout.TryGemBinding(entry, out Guid gem, out _)
                && !InInventory(gem)))
            // Observe cursor, inventory and stash under the same transaction used to transfer between them.
            return Saves.Atomically(() => Fill(CharacterSaves.Load(character), findDiscarded: true));
        return Fill(save, findDiscarded: false);

        static bool IsBoundGem(Item item, Guid bound) =>
            item.SkillBarGemId == bound || item.Sockets.Any(socket => socket.Gem?.SkillBarGemId == bound);

        bool Fill(CharacterSaves.Save? current, bool findDiscarded)
        {
            var bar = CharacterSaves.SkillBarForSet(current, weaponSet);
            var unassigned = SkillBarLayout.Unassigned(current, weaponSet);
            string attack = SkillEffectId(player, SkillCatalog.FirstSkillId)!;
            var gems = GemSkillEffects(player).Select(g => SkillsFor(player).EffectId(g.Effect)).OfType<string>()
                .Where(effect => effect != BuiltInDetonateMinesEffect).ToList();
            // Seed Weapon Set 2 once from Set 1's shared actions and still-available skills when Set 2 has never been saved.
            List<(int Slot, string Entry)> seeded = [];
            if (weaponSet == 1 && bar.Count == 0)
            {
                var set1 = CharacterSaves.SkillBarForSet(current, 0);
                if (set1.Count > 0)
                {
                    HashSet<Guid>? activeGemIds = null;
                    foreach (var (s, e) in set1)
                    {
                        bool keep = e == "" || e == attack || e.StartsWith("Action/", StringComparison.Ordinal) || gems.Contains(e);
                        if (!keep && SkillBarLayout.TryGemBinding(e, out Guid gId, out _))
                        {
                            activeGemIds ??= PlayerSkillSourcesNow(player)
                                .Where(src => src.Active && src.SourceGem?.SkillBarGemId is not null)
                                .Select(src => src.SourceGem!.SkillBarGemId!.Value).ToHashSet();
                            keep = activeGemIds.Contains(gId);
                        }
                        if (keep)
                        {
                            bar[s] = e;
                            seeded.Add((s, e));
                        }
                    }
                }
            }
            List<int> discarded = [];
            // The built-in Detonate Mines (the D button) was put on the bar by earlier fills: take it off.
            foreach (var (slot, entry) in bar)
                if (entry == BuiltInDetonateMinesEffect) discarded.Add(slot);
            if (discarded.Count > 0)
            {
                bar = new(bar);
                foreach (int slot in discarded) bar.Remove(slot);
            }
            if (findDiscarded)
            {
                foreach (var (slot, entry) in bar)
                {
                    if (!SkillBarLayout.TryGemBinding(entry, out Guid bound, out _)) continue;
                    bool Matches(Item item) => IsBoundGem(item, bound);
                    if (InInventory(bound) || PersonalStashOf(player).AnyOwnedItem(Matches)
                        || !player.Character.Ssf && TradeStashOf(player).AnyOwnedItem(Matches)) continue;
                    discarded.Add(slot);
                }
                if (discarded.Count > 0)
                {
                    bar = new(bar);
                    foreach (int slot in discarded) bar.Remove(slot);
                }
            }
            var explicitlyBound = bar.Values.Select(SkillBarLayout.BoundGemEffect).OfType<string>().ToHashSet();
            // The inactive weapon set's gem and item-granted skills are preserved rather than reading as empty slots.
            byte[] otherRows = weaponSet == 1
                ? [PlayerInventories.Weapon1, PlayerInventories.Offhand1]
                : [PlayerInventories.Weapon2, PlayerInventories.Offhand2];
            var otherItems = otherRows.SelectMany(row => ItemsOf(player).Items(row).Select(i => (row, i))).ToList();
            var otherSet = otherItems
                .SelectMany(p => p.i.Item.Sockets.Select(s => s.Gem)).OfType<Item>()
                .SelectMany(gem => ItemsFor(player).GemEffects(gem))
                .Select(effect => SkillsFor(player).EffectId(effect)).OfType<string>()
                .Concat(WornGrantedSkillOwner(player).For(otherItems).Where(g => !g.Support).Select(g => g.EffectId))
                .ToHashSet();
            var added = SkillBarLayout.Fill(bar, attack, gems.Where(g => !unassigned.Contains(g) && !explicitlyBound.Contains(g)),
                entry => entry == attack || entry.StartsWith("Action/") || SkillBarLayout.BoundGemEffect(entry) is not null || gems.Contains(entry) || otherSet.Contains(entry));
            List<(int Slot, string Entry)> allAdded = seeded.Count > 0 ? [.. seeded, .. added] : added;
            if (allAdded.Count + discarded.Count > 0) CharacterSaves.UpdateSkillBar(character, discarded, allAdded, weaponSet);
            if (allAdded.Count > 0)
                ServerLog.EnqueueDiagnostic($"[gateway] {character} skill bar (set {weaponSet + 1}): {string.Join(", ", allAdded.Select(a => $"{a.Entry} on slot {a.Slot}"))}");
            return allAdded.Count + discarded.Count > 0;
        }
    }

    // The GrantedEffects Id behind a skill id of the player (the default attack or a gem skill), or null.
    public static string? SkillEffectId(Player player, ushort skillId) =>
        skillId == SkillCatalog.FirstSkillId ? Environment.GetEnvironmentVariable("Game_PLAYER_ATTACK") ?? "PlayerMelee"
        : GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId) is { Name: not null } g ? SkillsFor(player).EffectId(g.Effect) : null;

    // Why the held item may not go into an equipment row: the character is below its level requirement
    // (ItemModStats.LevelRequirement). The client also checks it (0x1421f33c0) against the level we send in the item data,
    // but the server does not trust that.
    public static string? LevelTooLow(Player player, byte row, Item? held)
    {
        if (held is null || !(ItemModStats.EquipmentRows.Contains(row) || row is 14 or 15)) return null;
        if (ItemsFor(player).ByHash(held.TypeHash) is not { } t) return null;
        int needs = SentLevelRequirement(held, t.DropLevel, ItemsFor(player).Mods);
        return RequirementLevelRefusal(player, t.Name, needs);
    }

    // Why the character is below a worn item's level requirement, by the level that mods let it count as
    // (GameEvents.RequirementLevel), or null.
    static string? RequirementLevelRefusal(Player player, string item, int needs)
    {
        int level = GameEvents.ResolveRequirementLevel(player, player.Pools.Level);
        return level < needs ? $"{item} requires level {needs} (character is {level})" : null;
    }

    // Why a gem may not go into a socket: the character's level is below the gem's level requirement (GrantedEffectStatSetsPerLevel
    // PlayerLevelReq at the gem's level) or an attribute requirement is not met. The client checks both (0x142476ac0 for the
    // level, 0x142476710 per attribute) and refuses the move itself, but the server does not trust that.
    public static string? GemRequirementsUnmet(Player player, Item? gem)
    {
        // From the gem, the level and the attributes: kept with the skills (ActiveSkills).
        if (gem is not null && BuildScopeOf(player) is not { Building: true } && CurrentActiveSkills(player) is { } current)
        {
            if (!current.Requirements.TryGetValue(gem, out var known)) current.Requirements[gem] = known = GemRequirementsUnmetAt(player, gem, null);
            return known;
        }
        return GemRequirementsUnmetAt(player, gem, null);
    }

    public static string? GemRequirementsUnmetAt(Player player, Item? gem, GemRequirementSnapshot? snapshot, uint? targetItemId = null) =>
        GemRequirementsUnmetAt(player, gem, snapshot, targetItemId, targetSocket: null);

    public static string? GemRequirementsUnmetAt(Player player, Item? gem, GemRequirementSnapshot? snapshot,
        uint? targetItemId, (InventoryItem Host, SocketColour Colour)? targetSocket)
    {
        if (gem is null || ItemsFor(player).ByHash(gem.TypeHash) is not { } baseType || ItemsFor(player).Gem(baseType) is not { } type) return null;
        if (!LeagueFor(player).Rules.AllowsGemBase(baseType.Id))
            return $"{baseType.Name} is unavailable in {LeagueFor(player).Name}";
        // Gems socketed in (or being socketed into) a worn item whose requirements are waived by a league system
        // (GameEvents.RequirementExemptions, e.g. Survivors items and test fixtures using TestRequirements.Waive)
        // inherit that exemption so pool rebuilds do not silently drop socketed supports on low-attribute characters.
        if (GameEvents.RequirementExemptions.Any && GameEvents.ExemptItems(player) is { Count: > 0 } exemptions)
        {
            if ((targetSocket?.Host.Id ?? targetItemId) is uint hostId && exemptions.Contains(hostId)) return null;
            var places = snapshot?.Places ?? GemRequirementSnapshot.PlacesIn(ItemsOf(player).EquipmentSnapshot());
            if (places.Any(p => ReferenceEquals(p.Gem, gem) && exemptions.Contains(p.ItemId)))
                return null;
        }
        int level = ItemsFor(player).GemLevel(gem);
        int effect = type.Variant(gem.GemVariant).Effect;
        if (effect < 0) return null;
        string name = ItemsFor(player).GemName(gem);
        int characterLevel = GameEvents.ResolveRequirementLevel(player, snapshot?.Level ?? player.Pools.Level);
        if (SkillsFor(player).PlayerLevelReq(effect, level) is int needs and > 0 && characterLevel < needs)
            return $"{name} at level {level} requires level {needs} (character is {characterLevel})";
        if (snapshot?.IgnoreAttributeRequirements ?? player.Pools.IgnoreAttributeRequirements) return null;
        // A gem's attributes come from its percentage shares and the level requirement, at the gem's level clamped to its cap
        // (a corrupted level 21 gem keeps level 20's requirement; 0x142476710). The client checks them against
        // virtual_*_for_requirements, which are the attributes unless something overrides them (/set_stat).
        var (str, dex, intel) = GemAttributeRequirements(player, gem, type, effect);
        foreach (var (need, attr, has) in new[] { (str, Stat.Strength, snapshot?.Strength ?? RequirementAttribute(player, Stat.Strength, player.Pools.Strength)),
            (dex, Stat.Dexterity, snapshot?.Dexterity ?? RequirementAttribute(player, Stat.Dexterity, player.Pools.Dexterity)),
            (intel, Stat.Intelligence, snapshot?.Intelligence ?? RequirementAttribute(player, Stat.Intelligence, player.Pools.Intelligence)) })
            if (need > 0 && has < need)
                return (targetSocket ?? GemRequirementHost(player, gem, snapshot, targetItemId)) is { } placement
                    && SocketedGemAttributeRequirementsIgnored(ItemsFor(player), placement.Host.Item, placement.Colour)
                    ? null : $"{name} at level {level} requires {need} {attr} (character has {has})";
        return null;
    }

    // A gem's attribute requirements at its level: each SkillGems percentage through SkillCatalog.GemAttributeRequirement.
    public static (int Str, int Dex, int Int) GemAttributeRequirements(Player player, Item gem, ItemCatalog.GemType type, int effect)
        => GemAttributeRequirements(player, gem, type, effect, AttributeRequirementsPct(player));

    public static (int Str, int Dex, int Int) GemAttributeRequirements(Player player, Item gem, ItemCatalog.GemType type, int effect, int pct)
    {
        int level = Math.Clamp(ItemsFor(player).GemLevel(gem), 1, Math.Max(1, type.MaxLevel));
        int needs = SkillsFor(player).PlayerLevelReq(effect, level);
        return (ScaledRequirement(SkillCatalog.GemAttributeRequirement(type.StrengthPercent, needs, type.IsSupport), pct),
            ScaledRequirement(SkillCatalog.GemAttributeRequirement(type.DexterityPercent, needs, type.IsSupport), pct),
            ScaledRequirement(SkillCatalog.GemAttributeRequirement(type.IntelligencePercent, needs, type.IsSupport), pct));
    }

    // The requirements a gem socketed in a worn item adds to that item (the client shows the item red when they are not
    // met): the level its skill needs at the gem's level, and its attribute requirements. Pure catalog data, so the
    // equipment resolver can read it before the pools exist.
    public static (int Level, int Str, int Dex, int Int) SocketedGemRequirements(Player player, Item gem, int attributePct) =>
        SocketedGemRequirements(player, gem, attributePct, ignoreAttributes: false);

    public static (int Level, int Str, int Dex, int Int) SocketedGemRequirements(Player player, Item gem,
        int attributePct, bool ignoreAttributes)
    {
        if (ItemsFor(player).ByHash(gem.TypeHash) is not { } baseType || ItemsFor(player).Gem(baseType) is not { } type) return default;
        int effect = type.Variant(gem.GemVariant).Effect;
        if (effect < 0) return default;
        int level = SkillsFor(player).PlayerLevelReq(effect, ItemsFor(player).GemLevel(gem));
        if (ignoreAttributes) return (level, 0, 0, 0);
        var (str, dex, intel) = GemAttributeRequirements(player, gem, type, effect, attributePct);
        return (level, str, dex, intel);
    }

    // The value the client's requirement checks compare (virtual_*_for_requirements, 13-items.md §2d): what /set_stat set,
    // else the character's attribute, overridable via GameEvents.RequirementAttribute.
    public static int RequirementAttribute(Player player, uint attribute, int value) =>
        GameEvents.ResolveRequirementAttribute(player, attribute, Math.Max(value,
            player.StatSourcesCache?.Sources.GetValueOrDefault(Stat.OmniscienceForAttributeRequirements) ?? 0));

    // Actor restrictions use the actual caster's current sources, never a skill overlay (which may replace a key).
    // CharacterPlayerStats does not build PlayerSkills or call GemDisabled, so this cannot recurse through admission.
    public static string? ActorSkillDisabled(Player player, int effect)
    {
        // Legacy effect-only callers can use support metadata only when the instance is unambiguous.
        // Production admission always supplies the requested skill ID through ActorSkillInstanceDisabled.
        var copies = GemSkillEffects(player).Where(g => g.Effect == effect).Take(2).ToArray();
        return ActorSkillDisabledCore(player, effect, copies.Length == 1 ? copies[0].Id : null);
    }

    public static string? ActorSkillInstanceDisabled(Player player, int effect, ushort skillId) =>
        ActorSkillDisabledCore(player, effect, skillId);

    public static bool OwnAuraSkillRestricted(Player player, int effect, ushort? skillId)
    {
        if (effect == 0 && (skillId is not ushort sid || !SkillsFor(player).IsGemSkill(sid))) return false;
        // The restriction can only disable an aura skill: a non-aura effect and gem are allowed regardless of the
        // source stats, so do not build them for the common case (GemSkillInstanceDisabled runs per cast).
        if (!SkillsFor(player).IsAura(effect))
        {
            if (skillId is not ushort id) return false;
            var gem = SupportedSkill(player, id);
            if (gem.Effect != effect || !OwnAuraRestriction.IsAura(gem.Stats)) return false;
        }
        var sources = StatSourceValues(player);
        if (OwnAuraRestrictionValue(player, sources) == 0 && !SublimeDisables(player, effect, sources)) return false;
        return true;
    }

    public static string? ActorSkillDisabledCore(Player player, int effect, ushort? skillId)
    {
        if (HasPlayerDebuff(player, SilencePlayerBuffRow) && (CastingSpell(player, effect) || SkillsFor(player).IsWarcry(effect)))
            return "Silence prevents using this skill";
        if (SkillsFor(player).EffectId(effect) is "AnimateGuardian" or "AnimateGuardianAltX"
            && AnimatedGuardianUnavailable(player)) return "the Animated Guardian died in this area";
        if (EternalBlessingDisables(player, skillId)) return "Eternal Blessing disables mana reservations";
        if (skillId is ushort blessingSkill && GuardianBlessingDisables(player, effect, blessingSkill))
            return "Guardian's Blessing requires a living minion linked to its support";
        // What it reads (the skill's gem, the stat sources, the stats) changes only with the skills (ActiveSkills).
        if (BuildScopeOf(player) is not { Building: true } && CurrentActiveSkills(player) is { } current)
        {
            if (!current.ActorDisabled.TryGetValue((effect, skillId), out var known))
                current.ActorDisabled[(effect, skillId)] = known = ActorSkillDisabledNow(player, effect, skillId);
            return known;
        }
        return ActorSkillDisabledNow(player, effect, skillId);
    }

    static string? ActorSkillDisabledNow(Player player, int effect, ushort? skillId)
    {
        if (skillId is ushort blessing && SkillsFor(player).IsAura(effect)
            && IsBlessingSkill(SupportedSkill(player, blessing)) && BlessingsDisabled(player))
            return "equipment disables Blessing skills";
        // RingOfIceSweep is a derived action of the Frozen Legion statues, including the Rallying variant.
        if (SkillsFor(player).ActionHash(effect) == 0x93fb) return "this skill can only be used by Frozen Legion statues";
        if (VaalMinionProxyDisabled(player, effect, skillId) is { } proxy) return proxy;
        if (SkillMinionFamily(SkillsFor(player).EffectId(effect)) is { } family && !CanHaveMinion(PlayerStatValues(player), family))
            return "equipment prevents summoning this type of minion";
        if (DarkMonarchCastFamily(SkillsFor(player).EffectId(effect)) is { } darkFamily
            && !DarkMonarchAllows(darkFamily, StatSourceValues(player)))
            return "The Dark Monarch prevents this minion type";
        if (OwnAuraSkillRestricted(player, effect, skillId)) return "own aura skills are disabled";
        if (skillId is ushort beastSkill && BeastKindFor(SkillsFor(player).EffectId(effect)) is { } beastKind)
        {
            var gem = SupportedSkill(player, beastSkill);
            if (gem.Effect != effect || !gem.RequirementsMet
                || gem.WornGrant is not { } grant || grant.EffectId != beastKind.EffectId)
                return "the beast companion source is unavailable";
        }
        // Devout of Gruthkul: every spell, auras and triggered spells too (wiki: they cannot be cast or triggered).
        if (CastingSpell(player, effect) && SpellsDisabled(player)) return "spells are disabled";
        return SkillsFor(player).IsWarcry(effect) && Stat.YourWarcrySkillsAreDisabled is var key
            && CharacterPlayerStats(player).GetValueOrDefault(key) != 0 ? "warcry skills are disabled" : null;
    }

    // Why a gem skill may not be used: an actor restriction, unmet gem requirements or provider equipment restrictions.
    // The client reds the gem but still sends the use, so this is the backstop for a client whose item is not inactive yet.
    // Null when the actor restriction and requirements allow the effect.
    public static string? GemDisabled(Player player, int effect)
    {
        if (ActorSkillDisabled(player, effect) is { } restriction) return restriction;
        if (WeaponRestricted(player, effect) is { } weapon) return weapon;
        if (!LeagueFor(player).Rules.AllowsGemEffect(SkillsFor(player).EffectId(effect)))
            return $"This skill is unavailable in {LeagueFor(player).Name}";
        if (WornGrantedSkillsOf(player).Any(g => g.Effect == effect && IsInactive(player, g.Host)))
            return "the granting item is inactive";
        foreach (var place in PlayerInventories.For(CharacterName(player), ItemsFor(player)).SocketedGemPlaces())
            if (ItemsFor(player).GemEffects(place.Gem).Contains(effect) && GemRequirementsUnmet(player, place.Gem) is { } missing)
                return missing;
        if (SkillsFor(player).EffectId(effect) is { } effectId
            && ProjectileDefinition(effectId)?.Unavailable?.Invoke(player) is { } unavailable) return unavailable;
        return null;
    }

    // Keep source-gem requirements and accepted supports local to the actual requested instance.
    // A second gem with the same GrantedEffects row may have a different level or link group.
    public static string? GemSkillInstanceDisabled(Player player, int effect, ushort skillId, bool triggered = false)
    {
        if (!LeagueFor(player).Rules.AllowsGemEffect(SkillsFor(player).EffectId(effect)))
            return $"This skill is unavailable in {LeagueFor(player).Name}";
        var gem = SupportedSkill(player, skillId);
        if (gem.Effect != effect || gem.SourceGem is null && !gem.Granted && gem.WornGrant is null)
            return "skill is unavailable";
        if (gem.WornGrant is not null && !gem.RequirementsMet) return "the granting item is inactive";
        if (!triggered && gem.WornGrant is { } grant && TriggeredItemMinion(grant) is not null)
            return "this minion is triggered by its item";
        if (GolemStat(gem.Stats, Stat.CannotCastCurses) != 0)
        {
            if (GloveCurseTrigger(gem) is not null)
            {
                if (!triggered) return "this curse is triggered by casting another curse";
            }
            else if (GolemStat(gem.Stats, Stat.UniqueCurseEnemiesWithSocketedCurseOnHitPctChance) > 0)
                return "this curse is applied on hit by the item it is socketed in";
            else if (GolemStat(gem.Stats, Stat.HexAppliedWhenTrapTriggers) > 0)
                return "this curse is applied to the enemy that triggers your trap";
            else return "this curse is triggered by Hextouch";
        }
        if (!triggered && CurseCatalog.Hex(SkillsFor(player).EffectId(effect)) && IsBaneLinkedHex(player, gem))
            return "this curse is triggered by Bane";
        if (!triggered && SkillProxyCapabilityRefusal(player, effect, skillId) is { } proxyRefusal) return proxyRefusal;
        if ((AllTravelSkillsDisabled(player, effect) ?? TravelSkillsExceptDashDisabled(player, effect, skillId) ?? TravelSkillsDisabledByMap(player, effect)) is { } travel) return travel;
        if (gem.Supports.Any(s => s.Effect.Added.Contains(36))
            && !TriggerPayloadExecutableForGem(player, skillId, gem))
            return TriggerPayloadExclusionReason(player, skillId, gem) ?? "this trigger payload has no server executor";
        if (SkillsFor(player).EffectId(effect) == EnergyBladeEffect)
        {
            if (triggered) return "Energy Blade must be used directly";
            if (!CanUseEnergyBlade(player)) return "Energy Blade requires swords in the active weapon set";
        }
        if (!triggered && gem.Granted && SkillsFor(player).EffectId(effect) == CompanionWolfEffect)
            return "this minion is triggered on a critical strike";
        if (triggered && SkillsFor(player).EffectId(effect) == ThunderstormEffect)
            return "Thunderstorm must be used directly";
        if (!triggered && TriggerOnlyReason(player, gem) is { } trigger) return trigger;
        if (SkillsFor(player).EffectId(effect) == SpellslingerEffect && !SpellslingerLinks(player, skillId).Any())
            return "Spellslinger requires a linked spell";
        if (SkillsFor(player).EffectId(effect) == ManaInfusedStaffEffect && player.Pools.Mana == 0)
            return "Mana-Infused Staff requires mana to reserve";
        if ((SupportWeaponDisabledReason(player, effect, gem)
                ?? ActorSkillInstanceDisabled(player, effect, skillId) ?? WeaponRestricted(player, effect)
                ?? GemRequirementsUnmet(player, gem.SourceGem)) is { } disabled)
            return disabled;
        return SkillsFor(player).EffectId(effect) is { } effectId ? ProjectileDefinition(effectId)?.Unavailable?.Invoke(player) : null;
    }

    static string? SupportWeaponDisabledReason(Player player, int effect, SupportedGem gem)
    {
        var own = gem.Stats;
        for (int i = 0; i < gem.Supports.Count; i++)
            if (gem.Supports[i].Effect.Weapons.Length > 0 && HandsFit(player, gem) is (false, false))
                return "the equipped weapon cannot use this supported skill";
        if (own.GetValueOrDefault(Stat.DisableSkillIfMeleeAttack) != 0
            && SkillsFor(player).IsAttack(effect)
            && (SkillsFor(player).IsMelee(effect) || WeaponProfileFor(player, activeSet: true).Melee))
            return "supported attack skills cannot be used with melee weapons";
        if (own.GetValueOrDefault(Stat.DisableSkillIfWeaponNotBow) != 0
            && !WeaponProfileFor(player, activeSet: true).Bow)
            return "this skill requires a bow";
        return null;
    }

    static string? AllTravelSkillsDisabled(Player player, int effect) =>
        SkillsFor(player).IsTravel(effect)
        && CharacterPlayerStats(player).GetValueOrDefault(Stat.YourTravelSkillsAreDisabled) != 0
            ? "travel skills are disabled" : null;

    static string? TravelSkillsExceptDashDisabled(Player player, int effect, ushort skillId)
    {
        if (!SkillsFor(player).IsTravel(effect) || IsDashEffect(SkillsFor(player).EffectId(effect))
            || !(Stat.YourTravelSkillsExceptDashAreDisabled is var travelKey)) return null;
        var gem = SupportedSkill(player, skillId);
        if (gem.Effect != effect || gem.SourceGem is null && !gem.Granted && gem.WornGrant is null
            || gem.WornGrant is not null && !gem.RequirementsMet) return null;
        return CharacterPlayerStats(player).GetValueOrDefault(travelKey) == 0
            ? null : "travel skills except Dash are disabled";
    }

    // ItemClasses row 36: the hand type the client gives an empty main hand (11-skills.md §10a, Unarmed 37 = row + 1).
    public const int UnarmedClassRow = 36;

    // A skill neither active hand can use (its ActiveSkills weapon restriction, the client's FUN_141eeec70): the client
    // greys it out, and a use that still arrives is refused here. An empty or inactive main hand is Unarmed; an inactive
    // weapon is not in the hands (HandType), as the model the client checks does not show it (Looks).
    public static string? WeaponRestricted(Player player, int effect)
    {
        var skills = SkillsFor(player);
        string? effectId = skills.EffectId(effect);
        if (skills.RequiresShield(effect) && ActiveOffHand(player)?.Type?.Class != "Shield")
            return effectId == "Eviscerate" ? "Eviscerate requires a shield" : "this skill requires a shield";
        var allowed = skills.WeaponRestrictions(effect);
        if (allowed.Count == 0) return null;
        if (effectId == "CleaveAltX" && !CleaveHasAxeAndSword(player))
            return "Cleave of Rage requires dual wielding a one-handed axe and a one-handed sword";
        bool Fits((Item Item, ItemCatalog.BaseType? Type)? hand, int? emptyClass) =>
            WeaponIdentity.Allows(allowed, hand?.Type?.ClassRow ?? emptyClass,
                hand is { } held && WeaponIdentity.AllOneHandMelee(held.Item, ItemsFor(player).Mods));
        var main = ActiveMainHand(player);
        if (effectId == "DualStrikeAltX")
        {
            var off = OffHandForAttack(main, ActiveOffHand(player), ItemsFor(player));
            var mainClass = main?.Type?.Class;
            var offClass = off?.Type?.Class;
            if (WeaponIdentity.OneHandMelee(mainClass) && WeaponIdentity.OneHandMelee(offClass)
                && Fits(main, null) && Fits(off, null))
            {
                var mods = ItemsFor(player).Mods;
                bool allOneHandMelee = WeaponIdentity.AllOneHandMelee(main!.Value.Item, mods)
                    || WeaponIdentity.AllOneHandMelee(off!.Value.Item, mods);
                if (WeaponIdentity.WieldingDifferentTypes(WeaponTypeStats.Of(mainClass), WeaponTypeStats.Of(offClass), allOneHandMelee))
                    return null;
            }
            return "Dual Strike of Ambidexterity requires two different one-handed melee weapon types";
        }
        if (IsSwordstorm(effectId))
        {
            var off = OffHandForAttack(main, ActiveOffHand(player), ItemsFor(player));
            return WeaponIn(player, main) is { Melee: true } && OffhandWeaponFor(player) is { Melee: true }
                && Fits(main, null) && Fits(off, null) ? null : "Swordstorm requires dual wielding melee weapons";
        }
        if (IceCrashUse.Cadence(effectId))
        {
            bool CadenceWeapon((Item Item, ItemCatalog.BaseType? Type)? hand) =>
                WeaponIdentity.OneHandMelee(hand?.Type?.Class) && Fits(hand, null);
            return CadenceWeapon(main) && CadenceWeapon(ActiveOffHand(player))
                ? null : "Ice Crash of Cadence requires two compatible one-handed melee weapons";
        }
        var offHand = ActiveOffHand(player);
        bool mainIsWeapon = main?.Type is { } mainType && skills.WeaponBase(mainType.Row) is not null;
        bool offIsWeapon = offHand?.Type is { } offType && skills.WeaponBase(offType.Row) is not null;
        if (skills.HasType(effect, "DualWieldOnly") && !(mainIsWeapon && offIsWeapon))
            return "this skill requires dual wielding";
        if (skills.IsAttack(effect))
        {
            // Retail PoE requires BOTH equipped weapons to be compatible with an attack skill when dual wielding.
            if (mainIsWeapon && offIsWeapon)
                return Fits(main, null) && Fits(offHand, null) ? null : "the equipped weapon cannot use this skill";
            if (!mainIsWeapon && offIsWeapon)
                return Fits(offHand, null) ? null : "the equipped weapon cannot use this skill";
            if (mainIsWeapon)
                return Fits(main, null) || Fits(offHand, null) ? null : "the equipped weapon cannot use this skill";
            return Fits(main, UnarmedClassRow) || Fits(offHand, null) ? null : "the equipped weapon cannot use this skill";
        }
        if (Fits(main, UnarmedClassRow))
        {
            // An empty main hand fits Doryani's Touch only if the off hand also holds no weapon.
            if (!allowed.Contains(UnarmedClassRow) || effectId != "DoryanisTouch" || !offIsWeapon) return null;
        }
        else if (Fits(offHand, null)) return null;
        return "the equipped weapon cannot use this skill";
    }

    // A worn item whose requirements are not met (CharacterStatSources): its mods and gems do nothing.
    public static bool IsInactive(Player player, uint itemId) => InactiveItems.GetValueOrDefault(CharacterName(player))?.Contains(itemId) == true;

    // The skills of the active gems socketed in the equipped items in skill-list order: skill id, GrantedEffects row, gem
    // name, the gem's own level (from its experience; the experience stalls at the character's level requirement instead,
    // GainGemExperience) and quality. A transfigured or Trarthan gem grants its variant's skill, a Vaal gem its Vaal skill and
    // its base skill (ItemCatalog.GemEffects). Each skill keeps its id while its gem stays socketed (GemSkillIds): the client
    // binds skill bar keys by skill id. A gem whose requirements the character does not meet makes its item inactive
    // (EquipmentStatSources), so it grants nothing here; a use that still arrives is refused (GemDisabled).
    public static IEnumerable<(ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)> GemSkillEffects(Player player)
    {
        var scope = BuildScopeOf(player);
        if (scope is not { Building: true } && CurrentActiveSkills(player) is { } current) return current.Gems;
        string name = CharacterName(player);
        var items = ItemsOf(player);
        var inactive = InactiveItems.GetValueOrDefault(name);
        if (scope is { Building: false })
        {
            scope.CheckGemInputs(items, inactive);
            if (scope.Gems is { } scoped) return scoped;
        }
        var equipment = items.EquipmentSnapshot();
        var effects = GemSkillEffectsAt(name, equipment, inactive, LeagueFor(player),
            GrantedSkillsOf(player), WornGrantedSkillsOf(player, equipment));
        if (scope is { Building: false }) return scope.Gems = effects.ToArray();
        return effects;
    }

    // Worn-item grants follow socketed gems; passive grants (GrantedSkillsOf) follow those. Gem 0 marks both virtual
    // source kinds, while PlayerSkillSourcesAt carries their explicit host identities for admission and supports.
    public static IEnumerable<(ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)> GemSkillEffectsAt(
        string? character, IReadOnlyList<(byte Row, InventoryItem Item)> equipment, IReadOnlySet<uint>? inactive,
        LeagueRuntime league, IReadOnlyList<PassiveGrantedSkills.Grant> granted,
        IReadOnlyList<WornGrantedSkills.Grant> worn)
    {
        // An inactive source keeps its assigned id while present, but grants no published skill.
        return PlayerSkillSourcesAt(character, equipment, inactive, league, granted, worn)
            .Where(s => s.Active)
            .Select(s => (s.Id, s.Effect, s.Name, s.Level, s.Quality, s.Gem));
    }

    public static double Dist((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // The projection channels from the player's current cell even without the Movement skill type.
    static bool AttackUsesWalkUp(Player player, int effect) =>
        !SkillsFor(player).IsMovement(effect) && !IsChargedDash(player, effect)
        && !IsTrarthusChainHook(SkillsFor(player).EffectId(effect));

    static bool GroundAttackUsesWalkUp(Player player, int effect)
    {
        var skills = SkillsFor(player);
        return AttackUsesWalkUp(player, effect) && (HasProjectileApproach(skills, effect)
            || !skills.IsProjectile(effect) && WeaponProfileFor(player, activeSet: true).Melee);
    }

    // An attack gem used at the ground: a point beyond the weapon's reach is an attack-move (the client walks there);
    // within reach it is a swing at the ground that pays the skill's mana even with nothing standing there (§5 of
    // 11-skills.md; live 2026-10-26: every empty point used to be walked, so swinging cost nothing).
    public static bool GroundAttackWalks((int X, int Y) here, (int X, int Y) aim, double reach) => Dist(here, aim) > reach;

    public sealed record PassiveLevelChange(int Level, int Before, ushort ExtraPoints,
        IReadOnlyList<ushort> Nodes, IReadOnlyDictionary<ushort, ushort> Masteries, AscendancyProgress Ascendancy,
        ushort RefundPoints, CharacterSaves.PassiveProgressSnapshot? Expected, bool Trimmed);

    public static PassiveLevelChange CaptureLevelChange(Player player, int level)
    {
        var next = new List<ushort>(player.Character.Passives);
        int points = Progression.PassivePoints(level) + player.Character.ExtraPassivePoints + QuestPassivePoints(player) + AscendancyOrdinaryPoints(player);
        TrimOrdinaryPassives(player, next, points);
        var effects = player.Character.MasteryEffects.Where(kv => next.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        return new(level, player.Pools.Level, player.Character.ExtraPassivePoints, next, effects, player.Character.MainAscendancy,
            player.Character.RefundPoints, player.Character.SavedPassiveProgress, next.Count != player.Character.Passives.Count);
    }

    public static int CommitLevelChange(Player player, PassiveLevelChange change)
    {
        {
            using var availability = AscendancyPolicies.Enter(player, player.Character.MainAscendancy.Selection);
            if (HardcoreProgressBlocked(player)) return player.Pools.Level;
            // An allocation/refund may have committed after capture, even when this level did not need a trim.
            // Rebuild against the current runtime snapshot; keep the durable comparison for other connections.
            if (!ReferenceEquals(change.Expected, player.Character.SavedPassiveProgress) || change.Before != player.Pools.Level ||
                change.ExtraPoints != player.Character.ExtraPassivePoints || change.RefundPoints != player.Character.RefundPoints)
                change = CaptureLevelChange(player, change.Level);
            if (change.Trimmed)
                CharacterSaves.SetMainAscendancy(CharacterName(player), change.Ascendancy, change.Nodes, change.Masteries,
                    expected: change.Expected);
            return PublishCommittedLevel(player, change);
        }
    }

    // XP is shared by overlapping area connections. Reconcile from the durable tree, not a stale connection's
    // candidate; the read, optional trim and comparison stay in one transaction before runtime publication.
    public static int CommitExperienceLevel(Player player, int level)
    {
        {
            using var availability = AscendancyPolicies.Enter(player, player.Character.MainAscendancy.Selection);
            if (HardcoreProgressBlocked(player)) return player.Pools.Level;
            var change = Saves.Atomically(() =>
            {
                var save = CharacterSaves.Load(CharacterName(player)) ?? new CharacterSaves.Save([]);
                AscendancyPolicies.RequireCurrentSelection(player.Character.MainAscendancy.Selection, save.MainAscendancy?.Selection);
                ValidateSavedProgress(player, save);
                var ascendancy = save.MainAscendancy ?? new();
                var nodes = new List<ushort>(SavedOrdinaryPassives(player, save.Passives ?? [], ascendancy, log: false));
                ushort extra = save.ExtraPassivePoints ?? 0, refunds = save.RefundPoints ?? 0;
                int points = Progression.PassivePoints(level) + extra + QuestStaticRewards.Default.PassivePoints(save.QuestFlags ?? []) + Game.AscendancyRules.OrdinaryPointsGranted(
                    (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId, ascendancy);
                TrimOrdinaryPassives(player, nodes, points, ascendancy);
                var masteries = (save.MasteryEffects ?? []).Where(kv => nodes.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                var current = new PassiveLevelChange(level, player.Pools.Level, extra, nodes, masteries, ascendancy,
                    refunds, CharacterSaves.PassiveProgressSnapshot.From(save), nodes.Count != (save.Passives?.Count ?? 0));
                if (current.Trimmed)
                    CharacterSaves.SetMainAscendancy(CharacterName(player), ascendancy, nodes, masteries,
                        expected: current.Expected);
                return current;
            });
            return PublishCommittedLevel(player, change);
        }
    }

    public static int PublishCommittedLevel(Player player, PassiveLevelChange change)
    {
        player.Character.Passives = [.. change.Nodes];
        player.Character.MasteryEffects = new(change.Masteries);
        player.Character.MainAscendancy = change.Ascendancy;
        AscendancyPolicies.SelectionChanged(player);
        player.Character.ExtraPassivePoints = change.ExtraPoints;
        player.Character.RefundPoints = change.RefundPoints;
        player.Character.SavedPassiveProgress = new(change.Ascendancy, change.Nodes, change.Masteries, change.RefundPoints);
        player.Pools = PoolsFor(player, change.Level);
        player.ApplyMovementSpeed();
        return change.Before;
    }

    // A new level in place, after the Player component's experience (0x2bc; the client derives the level from it and runs
    // its level change): the level's stats (0x1b3: level, life, mana, accuracy, ...), the skills with them (0x2bc Actor),
    // full life, as a level up gives, and the passive skill points (0x33). Passives beyond a lower level's points are
    // taken back, last allocated first.
    public static async Task ApplyLevel(Player player, int level)
    {
        if (HardcoreProgressBlocked(player)) return;
        int before = CommitLevelChange(player, CaptureLevelChange(player, level));
        await PublishLevelChange(player, before, level);
    }

    public static string ClassDisplayName(Player player)
    {
        var cls = SkillsFor(player).ClassFor(player.Character.ClassRow);
        if (player.Character.MainAscendancy?.Selection is { } sel
            && Ascendancies?.Find(sel) is { } asc
            && asc.BaseClass == (byte)cls.IntegerId)
            return asc.Name;
        var baseClass = (GameServer.Core.Accounts.CharacterClass)cls.IntegerId;
        return Enum.IsDefined(baseClass) ? baseClass.ToString() : "Exile";
    }

    public static string ClassDisplayName(GameServer.Core.Accounts.CharacterClass baseClass, string? ascendancyId, string? ascendancyFamily = null)
    {
        if (!string.IsNullOrEmpty(ascendancyId) && Ascendancies is { } catalog)
        {
            AscendancyFamily? family = string.IsNullOrEmpty(ascendancyFamily) ? null : AscendancyFamilies.Named(ascendancyFamily);
            if (catalog.Definitions.FirstOrDefault(d => d.BaseClass == (byte)baseClass
                && (family is null || d.Identity.Family == family)
                && d.Identity.Id.Equals(ascendancyId, StringComparison.OrdinalIgnoreCase)) is { } asc)
                return asc.Name;
        }
        return Enum.IsDefined(baseClass) ? baseClass.ToString() : "Exile";
    }

    internal static async Task BroadcastLevelChange(Player player, int level)
    {
        if (player.Instance is not { Presence: { } presence }) return;
        // BackendErrors LevelUp (143): "{0} ({1}) is now level {2}". Each recipient gets its own bytes (in-place cipher).
        string text = $"{CharacterName(player)} ({ClassDisplayName(player)}) is now level {level}";
        var seen = new HashSet<Player>(ReferenceEqualityComparer.Instance);
        foreach (var recipient in InGame.Keys.Append(player))
        {
            if (!seen.Add(recipient)
                || recipient is not { HasClient: true, Closed: false, LeavingArea: false, Connection: { PlayerSent: true, Outbox: { } outbox } }
                || !ReferenceEquals(recipient.Instance?.Presence, presence)) continue;
            try { await outbox(InstanceChat.ChatLine(text), $"0x0017 level up \"{text}\""); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }

    public static async Task PublishLevelChange(Player player, int before, int level)
    {
        if (HardcoreProgressBlocked(player)) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}: level {before} â†’ {level} (life {player.Pools.Life}, mana {player.Pools.Mana}, {Progression.PassivePoints(level)} passive point(s))");
        await SendCharacterStats(player, PlayerStatChange.Build);
        int mana = UnreservedMana(player);
        // A lethal hit while SendCharacterStats awaited must not turn a Hardcore death into a level-up heal.
        if (player.Character.Hardcore && (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded)) return;
        // A dead character's life comes back only through Resurrect, which refuses while PlayerLife > 0: a level-up refill
        // here would leave it alive behind the death screen, with nothing to press. The level's effects still go out.
        if (player.PlayerLife > 0)
        {
            (player.PlayerLife, player.PlayerMana) = (LifeCap(player), (uint)mana);
            RefillPlayerEnergyShield(player);
            Note($"0x01b1 player life {player.PlayerLife}");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana}");
        }
        await SendPassives(player);
        await CheckLevelAchievements(player, level);
        await BroadcastLevelChange(player, level);
        await GameEvents.RunPlayerLevelUp(player, level);
        await GameEvents.RunLevelUp(player, before, level);
    }

    // The cached skill list's inputs, player stat snapshots and per-skill work.
    static readonly Store<Player, PlayerSkillsState> PlayerSkillsStates = new();

    public static Task SendCharacterStats(Player player, PlayerStatChange why) =>
        SendCharacterStats(player, why, renewedAura: false);

    static async Task SendCharacterStats(Player player, PlayerStatChange why, bool renewedAura)
    {
        // The skill list is built again when its inputs changed (PlayerSkills), and at once by the full publication.
        if (QuestKillCommitOutput is not null)
        {
            player.PlayerSkillsCache = null;
            ActiveSkillSets.Remove(player);
            player.Minions.StatRevision++;
            return;
        }
        // In an area's frames the next Stats phase builds and publishes them, once for all the changes of a frame.
        if (PublishByFrame(player, why, renewedAura)) return;
        await PublishCharacterStats(player, why);
    }

    // The character panel, the skills and the Energy Shield as they are now.
    internal static async Task PublishCharacterStats(Player player, PlayerStatChange why, bool renewedAura = false)
    {
        // In an area's frames the Stats phase keeps the cache current (its inputs and per-skill dependencies checked);
        // clearing it here forced a second full build on every full publication (Smite's aura renewal, auras, flasks).
        // A Build publication still pending its frame rebuild must not reuse a stale cache if it is published directly.
        if (!StatsPublishedByFrame(player))
        {
            player.PlayerSkillsCache = null;
            ActiveSkillSets.Remove(player);
        }
        else if (why == PlayerStatChange.Build && FrameStatsOf.TryGetValue(player, out var frame))
        {
            bool dirty;
            lock (frame)
            {
                dirty = frame.SkillsDirty;
                if (dirty) frame.SkillsDirty = false;
            }
            if (dirty)
            {
                player.PlayerSkillsCache = null;
                ActiveSkillSets.Remove(player);
            }
        }
        await SendPlayerStatSnapshot(player,
            () => PublishPlayerStats(player), $"0x01b3 player stats ({why})");
        await SendSkills(player, renewedAura);
        await SendPlayerEnergyShield(player);
    }

    /// <summary>BuffDefinitions ancestral_slam_big_hit_counter (invisible): the client's Fist of War charge for one
    /// skill.</summary>
    internal const ushort FistOfWarCounterBuffRow = 1553;

    /// <summary>The counter buff of skill <paramref name="skillId"/>, while it carries Fist of War: one charge, its
    /// interval the gem level's. Re-stated only when it changes (a new area or level), as the client keeps the charge
    /// and its countdown itself; a new buff starts full on the client, so the server's interval starts over too.</summary>
    static void FistOfWarCounter(Player player, ushort skillId, int effect, int maxCount, int intervalMs)
    {
        var buffs = player.Area.Buffs;
        if (maxCount <= 0 || intervalMs <= 0)
        {
            if (buffs.Has(player.Id, FistOfWarCounterBuffRow, player.Id, tag: skillId))
                buffs.Clear(player.Id, FistOfWarCounterBuffRow, player.Id, tag: skillId);
            return;
        }
        ushort action = SkillsFor(player).ActionHash(effect) is ushort h ? h : (ushort)0;
        (ushort, ushort)? activeSkill = action != 0 ? (skillId, action) : null;
        var old = buffs.Get(player.Id, FistOfWarCounterBuffRow, player.Id, tag: skillId);
        if (old?.List is [var ms, var max] && ms == (uint)intervalMs && max == (uint)maxCount
            && old.ActiveSkill == activeSkill) return;
        player.FistOfWarAt.Remove(skillId);
        buffs.Set(player.Id, new(FistOfWarCounterBuffRow, player.Id, SourceSkill: skillId,
            ActiveSkill: activeSkill, Stacks: (ushort)maxCount,
            List: [(uint)intervalMs, (uint)maxCount], Tag: skillId));
    }

    // The player's skills again, and the removal of the ones the client still has whose gems left the equipment, in one
    // Actor 0x20 update (PlayerSkillsChange): the 0x40 list neither removes skills nor tells the character panel.
    public static Task SendSkills(Player player) => SendSkills(player, renewedAura: false);

    static async Task SendSkills(Player player, bool renewedAura)
    {
        if (!CurrentGameRules) return;
        ReconcileBeastCompanionsLocked(player);
        // A support can change while the active gem keeps its skill id and source lease.
        if (player.RighteousFire is not null)
            using (ProjectileMutation(player, advance: false)) RefreshRighteousFireProfileLocked(player);
        RefreshVaalSouls(player);
        // Named, because it is a large block (auras, pools, cooldowns) that runs on every skill refresh, and a waiter that
        // found the combat lock busy here had no name to show for it.
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.RageRetired) return;
        RefreshVaalSouls(player);
        RefreshSingleUseCooldowns(player);
        EnsureWardBreakPools(player);
        EnsureOwnAuraPools(player);
        var changedAuras = new List<AuraCatalog.Aura>();
        foreach (var id in player.Auras.Keys.ToList())
        {
            var gem = SupportedSkill(player, id);
            if (gem.Effect < 0 || SupportedReservationCost(player, id) is not { } reservation) continue;
            var before = player.Auras[id];
            var context = ReservationContext(player, id);
            var skillStats = gem.Stats.Select(kv => (kv.Key, kv.Value)).ToArray();
            var updated = before with
            {
                ManaFlat = reservation.ManaFlat, ManaPercent = reservation.ManaPercent,
                LifeFlat = reservation.LifeFlat, LifePercent = reservation.LifePercent,
                ReservesLife = context.Life, ReservationEfficiencyPct = context.Efficiency,
                FixedManaReservation = reservation.FixedMana,
                FixedLifeReservation = reservation.FixedLife,
                Level = gem.Level, Quality = gem.Quality, WornGrant = gem.WornGrant,
                SkillStats = skillStats
            };
            player.Auras[id] = updated;
            bool reservationChanged = before.ManaFlat != reservation.ManaFlat || before.ManaPercent != reservation.ManaPercent
                || before.LifeFlat != reservation.LifeFlat || before.LifePercent != reservation.LifePercent
                || before.ReservesLife != context.Life || before.ReservationEfficiencyPct != context.Efficiency
                || before.FixedManaReservation != reservation.FixedMana || before.FixedLifeReservation != reservation.FixedLife;
            if (reservationChanged) changedAuras.Add(updated);
            player.AuraStatsDirty |= reservationChanged
                || before.Level != gem.Level || before.Quality != gem.Quality || before.WornGrant != gem.WornGrant
                || before.SkillStats is null || !before.SkillStats.SequenceEqual(skillStats);
        }
        // Leveling a flat-reservation aura (Clarity, Precision, Vitality) can push total reservation over 100%;
        // suspend over-budget auras deterministically (keeping saved intent) rather than letting them stay over-reserved.
        if (changedAuras.Count > 0)
            player.Pools = PoolsFor(player, player.Pools.Level);
        bool trimmedStance = false;
        while (!ReservationBudgetFits(player) && player.Auras.Count > 0)
        {
            var overCapacity = changedAuras.Count > 0
                ? changedAuras.Where(a => player.Auras.ContainsKey(a.SkillId)).OrderByDescending(a => a.SkillId)
                : player.Auras.Values.OrderByDescending(a => a.SkillId);
            if (!overCapacity.Any())
                overCapacity = player.Auras.Values.OrderByDescending(a => a.SkillId);
            if (overCapacity.FirstOrDefault() is not { } aura) break;
            if (!player.Auras.Remove(aura.SkillId)) break;
            EndReservationRuntimeLocked(player, aura);
            trimmedStance |= StanceCatalog.IsStance(aura.EffectId);
            player.AuraStatsDirty = true;
            player.Pools = PoolsFor(player, player.Pools.Level);
        }
        if (trimmedStance) ReconcileStanceSelectionLocked(player, persist: true);
        if (player.PetrifiedBlood.Active)
        {
            var id = player.PetrifiedBlood.SkillId;
            var gem = SupportedSkill(player, id);
            if (gem.Effect < 0 || SkillsFor(player).EffectId(gem.Effect) != PetrifiedBlood.EffectId
                || SupportedReservationCost(player, id) is not { } reservation) player.PetrifiedBlood.Suspend();
            else
            {
                var stats = PetrifiedBloodEffectStats(player, gem.Effect, gem.Level, gem.Quality);
                var context = ReservationContext(player, id);
                player.PetrifiedBlood.Refresh(gem.Effect, Get(stats, PetrifiedBlood.LoseOverTimeSource),
                    Get(stats, PetrifiedBlood.PreventSource), Get(stats, PetrifiedBlood.LifeCostSource),
                    reservation.Percent, LowLifeThresholdPct(CharacterPlayerStats(player)), context.Life, context.Efficiency);
                if (!ReservationBudgetFits(player)) player.PetrifiedBlood.Suspend();
                ClampReservedResources(player);
                player.AuraStatsDirty = true;
            }
        }
        if (player.Auras.Count > 0 || player.PetrifiedBlood.Active)
        {
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
        }
        List<ushort> gone = [], added = [];
        bool deferred = false, discarded = false, restoring = false;
        // Built at the send gate, as every full stat and Actor refresh is (SendPlayerStatSnapshot): the packet that is
        // written last is then the one built last, the own-aura records it depends on go with it, and a lockstep client
        // gets it as a world record of the player.
        await SendSkillSnapshot(player, () =>
        {
            var skills = PlayerSkills(player);
            if (player.ClientSkillIds.SetEquals(skills.Select(s => s.Id)) && DeferMomentumChannelSkills(player))
            {
                deferred = true;
                return VaalSoulRecordAtGate(player) is { } souls ? [souls] : [];
            }
            gone = player.ClientSkillIds.Except(skills.Select(s => s.Id)).Order().ToList();
            added = skills.Select(s => s.Id).Where(id => !player.ClientSkillIds.Contains(id)).ToList();
            // Only the wire removals span missed updates. Effect teardown and bar changes use this refresh's diff.
            var output = BeginSkillList(player);
            player.ClientSkillIds = [.. skills.Select(s => s.Id)];
            if (output == StatOutput.Discard)
            {
                // Reconcile the sources without advancing the client's last-sent soul balances.
                discarded = true;
                RefreshVaalSouls(player);
                return [];
            }
            // Only stat values changed and nothing else needs the list: the changed skills as 0x1b4 (SkillStatDeltas), the
            // Vaal soul budgets (not stats) behind them as one small 0x2bc record. An unchanged renewal has
            // nothing to resend; an explicit refresh still resyncs the whole list.
            var removals = player.PublishedSkillIds?.Except(player.ClientSkillIds).Order().ToList() ?? gone;
            if (gone.Count == 0 && removals.Count == 0 && SkillStatDeltasAtGate(player, skills, out bool detonate) is { } deltas
                && (deltas.Length > 0 || renewedAura))
            {
                var souls = VaalSoulRecordAtGate(player);
                RecordSkillDeltas(player, skills, detonate);
                return souls is null ? deltas : [.. deltas, souls];
            }
            var batches = PlayerSkillsBatchesWithVaalSouls(player, skills, removals);
            if (output == StatOutput.Publish)
            {
                restoring = player.SkillListPending;
                RecordPlayerSkills(player, skills);
            }
            return batches;
        }, "0x02bc player Actor: current skill stats");
        if (!CurrentGameRules) return;
        await SendNativeCooldownRefresh(player);
        if (deferred)
        {
            await SendModelIfHandsChanged(player);
            return;
        }
        // The skill list above replaces every skill record, and the client's replacement refreshes an existing zero-rate
        // cooldown entry (0x141ef1573): a guard's held entry would start counting again while its buff runs (issue #1127,
        // seen on movement, which refreshes the conditional item stats). Re-publish the held rate-0 entry behind the list
        // so the bar stays frozen; a zero-rate refresh replaces the entry without restarting its animation.
        // Built at the send gate: a guard that ended while this send waited has its counting entry queued behind, and a
        // held entry built before would go out after it and freeze the bar with no buff.
        if (TriggeredGuards.TryGetValue(player, out _))
            await SendOwnWorldRecord(player, [], "0x02bc guard cooldown re-held after its skill refresh",
                atGate: () => HeldGuardCooldownRefresh(player));
        if (gone.Count > 0) await EndSkillEffects(player, gone);

        // The update can take a bound skill off the skill bar (live 2026-10-21: Haste's slot emptied when its aura went on,
        // and came back with the area change's 0x53), and a gem socketed again does not get its slot back by itself, so the
        // saved bar goes out again. Not when a skill the saved bar never had was added: the client binds a new skill to a free
        // slot itself (C→S 0x4e), and the bar sent now would clear it there. A new gem skill gets an empty slot of the saved
        // bar first (FillSkillBar: the right mouse button, then Q W E R T …), so it goes out with the bar.
        bool filled = FillSkillBar(player);
        // Keep the saved bindings current. The pending Actor list restores the private bar
        // when output resumes, so an unobserved refresh needs no bar comparison or packet.
        if (discarded)
        {
            await SendModelIfHandsChanged(player);
            return;
        }
        byte activeWeaponSet = ItemsOf(player).WeaponSet;
        var save = CharacterSaves.Load(CharacterName(player));
        var savedSet = CharacterSaves.SkillBarForSet(save, activeWeaponSet);
        var saved = savedSet.Values;
        bool hasPreviousBar = LastSentSkillBar.TryGetValue(player, out var previousBar);
        bool weaponSetChanged = hasPreviousBar && previousBar!.WeaponSet != activeWeaponSet;
        bool checkBar = filled || weaponSetChanged || gone.Count > 0 || added.Count > 0
            || saved.Any(entry => SkillBarLayout.BoundGemEffect(entry) is not null);
        ushort[]? resolvedBar = checkBar ? SkillBarIds(player, savedSet) : null;
        bool barChanged = weaponSetChanged
            || (resolvedBar is not null && hasPreviousBar && !previousBar!.Ids.SequenceEqual(resolvedBar));
        // Only a real skill change rebuilds the bar: a 0x53 re-creates every slot and resets its cooldown entry to the
        // skill's own recovery rate, replaying the bar's cooldown animation (issue #1127: a guard's held entry was reset
        // by the rebuild its own stat-only start sent). A pure stat refresh (a guard or self buff starting/ending, an
        // aura's stats recalculated) adds and removes nothing, so the slots keep their entries. `added.All` is true on an
        // empty list, so the change gate comes first. Transient league skills are not part of the saved bar.
        if (restoring || GameEvents.ExtraSkills(player).Count > 0
            || barChanged
            || (gone.Count > 0 || added.Count > 0)
                && added.All(id => resolvedBar is not null && Array.IndexOf(resolvedBar, id) >= 0
                    || SkillEffectId(player, id) is { } effect
                        && (effect == BuiltInDetonateMinesEffect || saved.Contains(effect))))
            // A skill really joining or leaving (or a weapon set swap) can empty/swap bound slots: force 0x0053.
            await RestoreSkillBarAfterActorUpdate(player, force: restoring || weaponSetChanged || gone.Count > 0 || added.Count > 0);
        // The same recalculation may have changed which worn weapons qualify.
        await SendModelIfHandsChanged(player);
    }

    // Skills the player no longer has (their gems left the equipment): their auras and Righteous Fire end with them, and the
    // reserved mana comes back.
    public static async Task EndSkillEffects(Player player, IReadOnlyCollection<ushort> gone)
    {
        if (!CurrentGameRules || !CurrentGameWork) return;
        (List<AuraCatalog.Aura> EndedAuras, bool PetrifiedEnded) ending;
        RighteousFireState? expectedRf = null;
        HashSet<ushort> ended = [];
        if (!CurrentGameRules || !CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return;
        // This notification can outlive the source mutation that produced it. Resolve the canonical rows again so a
        // current replacement for the same numeric id keeps its owners and saved activation. Actual direct source
        // retirement calls the shared cleanup eagerly and never uses this stale-notification authority check.
        using (new PlayerStatScope(player, fresh: true))
            foreach (ushort id in gone.Distinct())
            {
                if (CurrentPlayerSkillSourceLocked(player, id) is not { Active: true } source)
                {
                    ended.Add(id);
                    continue;
                }
                var supported = SupportedSkill(player, id);
                if (supported.Effect < 0 || supported.Effect != source.Effect || !supported.RequirementsMet)
                    ended.Add(id);
            }
        if (ended.Count > 0)
        {
            ending = EndNonRighteousFireSkillEffectsLocked(player, ended);
            // Non-Righteous-Fire cleanup can change the stats that qualify RF, so evaluate its exact lease after that
            // dependency. The check still uses the original gone id, independently of the current-row filter.
            if (player.RighteousFire is { } rf && gone.Contains(rf.Skill) && !RighteousFireCurrentLocked(player, rf))
                expectedRf = rf;
        }
        else
        {
            // RF-only stale cleanup must not call the shared helper: it also reconciles unrelated owners.
            if (player.RighteousFire is { } rf && gone.Contains(rf.Skill) && !RighteousFireCurrentLocked(player, rf))
                expectedRf = rf;
            if (expectedRf is null) return;
            ending = (new List<AuraCatalog.Aura>(), false);
        }
        SaveSummons(player);
        SaveGolems(player);
        await RefreshGolemBuffs(player);
        if (ending.EndedAuras.Count > 0 || ending.PetrifiedEnded)
        {
            await SendOwnAuraChanges(player);
            string why = ending.EndedAuras.Count > 0
                ? $"aura {string.Join(", ", ending.EndedAuras.Select(a => a.Name))} off (gem left)"
                : "Petrified Blood off (gem left)";
            Console.WriteLine($"[gateway] {player.Connection.Remote} {why}");
            await SendCharacterStats(player, PlayerStatChange.Auras);
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana}/{player.Pools.Mana}, {ReservedMana(player)} reserved");
        }
        if (expectedRf is not null) await EndRighteousFire(player, "its gem left", expectedRf);
    }

    // The non-Righteous-Fire owners that end with an actual source can share this synchronous mutation. The caller holds
    // Monsters; only immutable cleanup packets are queued here and every async presentation remains in a wrapper.
    private static (List<AuraCatalog.Aura> EndedAuras, bool PetrifiedEnded) EndNonRighteousFireSkillEffectsLocked(
        Player player, IReadOnlyCollection<ushort> gone)
    {
        if (player.PaidChannel is { } payment && payment.Action == player.ActionCount
            && payment.Skill == player.ChannelSkill && gone.Contains(payment.Skill))
            AbortStartedChannel(player, payment.Generation);
        List<AuraCatalog.Aura> ended = [.. player.Auras.Values.Where(a => gone.Contains(a.SkillId))];
        foreach (var aura in ended)
        {
            player.Auras.Remove(aura.SkillId);
            EndReservationRuntimeLocked(player, aura);
        }
        foreach (var aura in ended.DistinctBy(a => a.EffectId))
            if (!player.Auras.Values.Any(a => a.EffectId == aura.EffectId))
                CharacterSaves.SetAuraActive(CharacterName(player), aura.EffectId, false);
        if (ended.Any(a => StanceCatalog.IsStance(a.EffectId)))
            ReconcileStanceSelectionLocked(player, persist: true);
        bool petrifiedEnded = player.PetrifiedBlood.Active && gone.Contains(player.PetrifiedBlood.SkillId);
        if (petrifiedEnded)
        {
            player.PetrifiedBlood.Suspend();
            CharacterSaves.SetPetrifiedBlood(CharacterName(player), false);
        }
        player.ProjectileRuntime?.RetireCremationGeysers(gone);
        ClearCooldownTriggersLocked(player, gone);
        ClearInstantBuffSkillsLocked(player, gone);
        foreach (ushort goneId in gone)
        {
            player.FistOfWarAt.Remove(goneId);
            if (player.Area.Buffs.Has(player.Id, FistOfWarCounterBuffRow, player.Id, tag: goneId))
                player.Area.Buffs.Clear(player.Id, FistOfWarCounterBuffRow, player.Id, tag: goneId);
        }
        if (CurrentEnergyBlade(player) is { } blade && gone.Contains(blade.Skill) && ClearEnergyBlade(player))
        {
            EnergyBladeChanged(player);
            _ = PublishEnergyBlade(player);
        }
        double now = AreaTime(player);
        foreach (var fighter in player.Summons.Fighters.Values.Where(g => gone.Contains(g.Source)).ToArray())
            RetireSummonWithDeathEffectsLocked(player, fighter, now);
        foreach (var golem in player.Golems.All.Values.Where(g => gone.Contains(g.Source)).ToArray())
            RetireGolemWithDeathEffectsLocked(player, golem, now);
        List<MinionOwnershipChange>? removedPlaced = null;
        foreach (var placed in player.Placed.All.Values.Where(p => gone.Contains(p.Skill)).ToArray())
        {
            player.Placed.All.Remove(placed.Id);
            RemoveEnemyMineAura(player.Area, placed.Id);
            player.Area.Buffs.Clear(placed.Id, TrarthanRuin, placed.Id);
            BladeTrapSpins.Remove(placed);
            SpectralTrapHands.Remove(placed);
            if (!player.Placed.Grounds.Any(g => g.Object == placed.Id))
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(placed.Id), "placed skill source removed", WorldId: placed.Id, RemovesObject: true));
            (removedPlaced ??= []).Add(new(placed.Id, 0, PlacedMinionType(placed.Mine)));
            player.Placed.Dirty = true;
            player.Minions.StatRevision++;
        }
        if (removedPlaced is not null)
        {
            bool detonation = CanDetonateMines(player);
            player.Minions.OutputQueue.Add(new(InstanceEntities.PlayerMinionsChange(player.Id, removedPlaced, detonation),
                "placed skill source removed from roster", WorldId: player.Id));
            RecordDetonationPublished(player, detonation);
        }
        foreach (var ground in player.Placed.Grounds.Where(g => gone.Contains(g.Source)).ToArray())
        {
            ground.Cancelled = true;
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(ground.Object), "placed ground source removed", WorldId: ground.Object, RemovesObject: true));
            player.Placed.Grounds.Remove(ground);
        }
        if (ended.Count > 0 || petrifiedEnded)
        {
            player.AuraStatsDirty = true;
            player.Minions.StatRevision++;
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
        }
        return (ended, petrifiedEnded);
    }


}

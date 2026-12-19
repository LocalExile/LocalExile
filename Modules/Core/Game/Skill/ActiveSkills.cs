using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>
    /// The player's skills as the client holds them (its ActiveSkillManager, 11-skills.md §1): each skill's gem with its
    /// supports (SupportedGem) and the stats it is cast with. They are worked out by the Stats phase's skill build
    /// (PlayerSkills) when what they are made from changed, and a use reads them instead of working them out again, as the
    /// client's own use reads its skill's state. Current while the stats are the graph's last step's (its Values) and the
    /// equipment is unchanged; otherwise a use works them out as before.
    /// </summary>
    /// <summary>Persistent per-skill instance cache mirroring PoE <c>ActiveSkillInstance</c> (<c>0x141eedc30</c>):
    /// stores the skill's last wire record, sorted local stat overrides, and the exact sorted set of player stat IDs
    /// read when computing those overrides so stat-only updates skip untouched skills entirely.</summary>
    internal sealed class CachedGemRecord
    {
        public required GrantedSkill LastSkill;
        public required (uint Key, int? Value)[] SortedOverrides;
        public required uint[] ReadKeys;
        public bool ReadsAll;
        public bool AlwaysRebuild;
    }

    internal sealed class ActiveSkillSet(IReadOnlyDictionary<uint, int> values, PlayerInventories items, long itemChanges,
        long skillHooksRevision, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] gems,
        Dictionary<ushort, SupportedGem> supported, IReadOnlyList<(uint, int)>? final)
    {
        public IReadOnlyDictionary<uint, int> Values = values;
        public readonly PlayerInventories Items = items;
        public readonly long ItemChanges = itemChanges;
        public readonly long SkillHooksRevision = skillHooksRevision;
        public object? StatSourcesCache;
        public int WorldRevision;
        public int EffectRulesRevision;
        public int QuantitiesVersion;
        public int PassivesCount;
        public readonly (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] Gems = gems;
        public readonly Dictionary<ushort, SupportedGem> Supported = supported;
        public SocketedHitHex[]? HitHexes;
        // Where the skills come from (PlayerSkillSourcesLocked): made on the first use, kept while the gems are.
        public IReadOnlyList<PlayerSkillSource>? Sources;
        public (bool Resolved, PlayerSkillSource? Source) PassiveMoltenBurst;
        // The final stats (FinalPlayerStats) and those a skill's area and hits start from (AreaPlayerStats), made on the
        // first use when the build did not leave them.
        public IReadOnlyList<(uint, int)>? Final = final;
        public StatsMap? FinalFlat;
        public StatsMap? AreaFlat;
        public IReadOnlyDictionary<uint, int>? AreaStats;
        public IReadOnlyDictionary<uint, int>? PanelRaw;
        // The last published gem records must be diffed against their own snapshot.
        // WithValues clears current derived maps before the Stats phase rebuilds them.
        public StatsMap? GemRecordBaseline;
        public SkillSnapshotInputs? LastInputs;
        public readonly Dictionary<ushort, CachedGemRecord> GemRecords = [];
        // Why the actor may not use a skill now (ActorSkillDisabledCore), by effect and skill: the client's usable flag.
        public readonly Dictionary<(int Effect, ushort? Skill), string?> ActorDisabled = [];
        // A cast time without a skill (SpellTimingFor of an effect alone), by effect; a skill's is its graph's.
        public readonly Dictionary<int, SpellCastTiming?> SpellTimings = [];
        // A gem's skill effect cosmetic (SkillArtVariation), by gem.
        public readonly Dictionary<uint, int> ArtVariations = [];
        // Why a gem's requirements are not met (GemRequirementsUnmet), by gem item.
        public readonly Dictionary<Item, string?> Requirements = new(ReferenceEqualityComparer.Instance);
        // Cached FinalPlayerStatsInto overrides + tracked character stat reads so stat-only frames (Resonance/Rage)
        // skip recomputing WeaponStats and AddClientCosmeticStats when no read character stat changed.
        public StatsMap? FinalCharFlat;
        public (uint Key, int? Value)[]? FinalOverrides;
        public uint[]? FinalReadKeys;
        public bool FinalReadsAll;
        public long FinalStatsEventRev = -1;
        public CharacterStats.Pools? FinalPools;
        public IReadOnlyDictionary<byte, CharacterSaves.SavedCosmetic>? FinalCosmetics;
        public (int Level, int Str, int Dex, int Int, bool IgnoreAttr, object? Sources, long ReqRev) RequirementsKey;
        public object? ActorDisabledSources;
        // Each skill's own graph (SupportedStats): kept while its gem and supports are, across the player's stat changes.
        public readonly Dictionary<ushort, SkillGraph> Graphs = [];
        // The player's final stats as a map (what the skills' graphs read), and the list it was made from.
        public IReadOnlyDictionary<uint, int>? FinalMap;
        public IReadOnlyList<(uint, int)>? FinalMapOf;
        public StatsMap? GraphsSyncedFlat;
        public readonly List<uint> DiffScratch = [];

        // The skill's graph, stepped for the player's stats now.
        public SkillGraph SkillGraphOf(Player owner, ushort skillId, SupportedGem supported)
        {
            bool channelled = SkillsFor(owner).IsChannelled(supported.Effect);
            if (!Graphs.TryGetValue(skillId, out var skill) || !ReferenceEquals(skill.Supported, supported) || skill.Channelled != channelled)
                Graphs[skillId] = skill = new(owner, supported, channelled);
            var final = FinalPlayerStatMap(owner, this);
            var areaStats = AreaStats ??= AreaFlat ?? (IReadOnlyDictionary<uint, int>)SkillArea.WithoutPlayerBase(new(final), SkillArea.BaseIncreased);
            skill.Step(final, areaStats, SkillCostMore(owner, supported.Stats));
            return skill;
        }

        // In-place stat update when gems/equipment are unchanged: preserves Graphs, GemRecords, Sources, ArtVariations,
        // and preserves Requirements / ActorDisabled whenever their actual inputs did not change.
        public void UpdateStatsInPlace(Player owner, IReadOnlyDictionary<uint, int> nextValues, IReadOnlyList<(uint, int)>? nextFinal,
            StatsMap? nextFinalFlat, StatsMap? nextAreaFlat, IReadOnlyDictionary<uint, int>? nextPanelRaw,
            SkillSnapshotInputs? nextInputs)
        {
            Values = nextValues;
            Final = nextFinal;
            FinalFlat = nextFinalFlat;
            AreaFlat = nextAreaFlat;
            AreaStats = nextAreaFlat;
            PanelRaw = nextPanelRaw;
            LastInputs = nextInputs;
            SpellTimings.Clear();
            var reqKey = ComputeRequirementsKey(owner);
            if (reqKey != RequirementsKey)
            {
                Requirements.Clear();
                RequirementsKey = reqKey;
            }
            bool clearActorDisabled = !ReferenceEquals(ActorDisabledSources, owner.StatSourcesCache);
            if (nextFinalFlat is not null)
            {
                if (GraphsSyncedFlat is { } prevFlat && !ReferenceEquals(prevFlat, nextFinalFlat))
                {
                    StatsMap.DiffKeys(prevFlat, nextFinalFlat, DiffScratch);
                    if (DiffScratch.Count > 0)
                    {
                        if (!clearActorDisabled && AnyActorDisableStatChanged(DiffScratch))
                            clearActorDisabled = true;
                        if (Graphs.Count > 0)
                            foreach (var g in Graphs.Values) g.Changed(DiffScratch);
                    }
                }
                GraphsSyncedFlat = nextFinalFlat;
                FinalMap = nextFinalFlat;
                FinalMapOf = nextFinal;
                if (owner.Entity?.Actor is { } actor)
                    actor.Skills.RebindParentStats(nextFinalFlat);
            }
            else clearActorDisabled = true;
            if (clearActorDisabled)
            {
                ActorDisabled.Clear();
                ActorDisabledSources = owner.StatSourcesCache;
            }
        }

        public ActiveSkillSet WithValues(Player owner, IReadOnlyDictionary<uint, int> next)
        {
            UpdateStatsInPlace(owner, next, null, null, null, PanelRaw, LastInputs);
            return this;
        }

        public static (int Level, int Str, int Dex, int Int, bool IgnoreAttr, object? Sources, long ReqRev) ComputeRequirementsKey(Player owner)
        {
            var pools = owner.Pools;
            return (pools.Level, pools.Strength, pools.Dexterity, pools.Intelligence, pools.IgnoreAttributeRequirements,
                owner.StatSourcesCache, GameEvents.RequirementAttribute.Revision + GameEvents.RequirementExemptions.Revision);
        }

        static bool AnyActorDisableStatChanged(List<uint> changed)
        {
            for (int i = 0; i < changed.Count; i++)
            {
                uint k = changed[i];
                if (k == Stat.YourSpellsAreDisabled || k == Stat.YourWarcrySkillsAreDisabled
                    || k == Stat.YouCannotHaveNonGolemMinions
                    || k == Stat.YouCannotHaveNonSpectreMinions
                    || k == Stat.YouCannotHaveNonAnimatedMinions)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// A skill's own stat graph (the client's skill in its ActiveSkillManager): its supported gem's stats over the player's
    /// final stats, the same over the area stats (what its area and burning read), its cooldown and its cast time. Each
    /// rule reads the player's stats as inputs (StatGraph.ReadInput with the stat's id), so a change of the player's stats
    /// runs a rule again only when a stat it read changed (<see cref="Changed"/>).
    /// </summary>
    internal sealed class SkillGraph
    {
        readonly StatGraph graph = new();
        readonly Player owner;
        readonly int merge, area, cooldown, timing;
        public readonly SupportedGem Supported;
        public readonly bool Channelled;
        readonly SkillCostScope costScope;
        readonly bool costsMaximumMana, costsMaximumLife;
        double costMore = double.NaN;
        bool? shockedForPayment;
        (int ManaSupport, uint MaximumMana, uint MaximumLife, int ExtraLifePercent) resourceCostPools = (-1, 0, 0, 0);
        IReadOnlyDictionary<uint, int> costStats;
        object? mapMods;
        uint cooldownWard = uint.MaxValue;
        IReadOnlyDictionary<uint, int> player = new Dictionary<uint, int>(), areaPlayer = new Dictionary<uint, int>();
        Dictionary<uint, int> areaWritten = [];
        SkillStatValues? stats, areaStats;
        public SingleUseCooldown? Cooldown { get; private set; }
        public SpellCastTiming? Timing { get; private set; }

        public SkillGraph(Player owner, SupportedGem supported, bool channelled)
        {
            (this.owner, Supported, Channelled) = (owner, supported, channelled);
            costStats = supported.Stats;
            costsMaximumMana = costStats.GetValueOrDefault(Stat.BaseManaCostPct) > 0;
            costsMaximumLife = costStats.GetValueOrDefault(Stat.BaseLifeCostPct) > 0;
            int Tracked(IReadOnlyDictionary<uint, int> from, uint key)
            {
                StatGraph.ReadInput((int)key);
                return from.GetValueOrDefault(key);
            }
            // The skill's own stats and costs over the player's (Merged): written into the graph's values.
            costScope = SkillCostScopeFor(SkillsFor(owner), supported);
            string? effectId = SkillsFor(owner).EffectId(supported.Effect);
            Dictionary<uint, int> Merge(IReadOnlyDictionary<uint, int> over, double cost, bool? shocked = null)
            {
                var written = new Dictionary<uint, int>();
                MergeSkillStatsInto(key => written.TryGetValue(key, out int own) ? own : Tracked(over, key),
                    (key, value) => written[key] = value, costStats, Channelled, cost, costScope, shocked);
                MinionAndThresholdMechanics.ApplyThresholdJewelSkillStatsInto(effectId,
                    key => written.TryGetValue(key, out int own) ? own : Tracked(over, key),
                    (key, value) => written[key] = value);
                return written;
            }
            merge = graph.AddRule(view =>
            {
                foreach (var (key, value) in Merge(player, costMore, shockedForPayment)) view[key] = value;
            });
            area = graph.AddRule(_ => areaWritten = Merge(areaPlayer, 1));
            cooldown = graph.AddRule(_ => Cooldown = SkillsFor(owner).EffectId(Supported.Effect) == MadnessEffect ? null
                : CooldownPlan(owner, Supported, new TrackedStats(player)));
            timing = graph.AddRule(_ =>
            {
                var merged = Merge(player, 1);
                int Own(uint key) => Supported.Stats.GetValueOrDefault(key);
                Timing = SpellTiming(owner, Supported.Effect, key => Tracked(player, key), Own,
                    key => merged.TryGetValue(key, out int value) ? value : Tracked(player, key));
            });
        }

        /// <summary>The player stats that changed (the player graph's step): the rules run again for those they read.</summary>
        public void Changed(List<uint> ids) => graph.MarkInputs(ids);

        public void Step(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> areaPlayerStats, double cost)
        {
            (player, areaPlayer) = (playerStats, areaPlayerStats);
            if (cost != costMore) { costMore = cost; graph.MarkRule(merge); }
            // The last character frame can predate an ailment change in this use's admission frame.
            bool? shocked = LightningCostShock(owner, costScope, playerStats, Supported.Stats);
            if (shocked != shockedForPayment) { shockedForPayment = shocked; graph.MarkRule(merge); }
            int extraLifePercent = AdditionalLifeCostPercent(costScope, playerStats, Supported.Stats);
            var nextPools = (ManaSupport: ManaCostPool(owner, Supported),
                MaximumMana: costsMaximumMana ? owner.Pools.Mana : 0u,
                MaximumLife: costsMaximumLife || extraLifePercent != 0 ? owner.Pools.Life : 0u,
                ExtraLifePercent: extraLifePercent);
            if (resourceCostPools != nextPools)
            {
                resourceCostPools = nextPools;
                costStats = WithResourcePoolCosts(owner, Supported, Supported.Stats, nextPools.ManaSupport, nextPools.ExtraLifePercent);
                graph.MarkRule(merge);
                graph.MarkRule(area);
                graph.MarkRule(timing);
            }
            // The map's cooldown mod (WithMapCooldown) is the area's, not a stat.
            var mods = MapModsOf(owner);
            if (!ReferenceEquals(mods, mapMods)) { mapMods = mods; graph.MarkRule(cooldown); }
            if ((Supported.Stats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctPer100Ward) != 0
                    || playerStats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctPer100Ward) != 0)
                && owner.Pools.Ward != cooldownWard)
            {
                cooldownWard = owner.Pools.Ward;
                graph.MarkRule(cooldown);
            }
            if (graph.Step() || stats is null || !ReferenceEquals(stats.Player, playerStats)) stats = new(graph.Values, playerStats);
            if (areaStats is null || !ReferenceEquals(areaStats.Player, areaPlayerStats) || !ReferenceEquals(areaStats.Own, areaWritten))
                areaStats = new(areaWritten, areaPlayerStats);
        }

        public IReadOnlyDictionary<uint, int> Stats => stats!;
        public IReadOnlyDictionary<uint, int> AreaStats => areaStats!;
    }

    /// <summary>A stat map whose reads are a skill graph rule's inputs (StatGraph.ReadInput); a rule that enumerates it reads
    /// every stat it has.</summary>
    sealed class TrackedStats(IReadOnlyDictionary<uint, int> stats) : IReadOnlyDictionary<uint, int>
    {
        public int this[uint key] { get { StatGraph.ReadInput((int)key); return stats[key]; } }
        public bool TryGetValue(uint key, out int value) { StatGraph.ReadInput((int)key); return stats.TryGetValue(key, out value); }
        public bool ContainsKey(uint key) { StatGraph.ReadInput((int)key); return stats.ContainsKey(key); }
        public IEnumerable<uint> Keys => this.Select(p => p.Key);
        public IEnumerable<int> Values => this.Select(p => p.Value);
        public int Count => stats.Count;
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator()
        {
            foreach (var pair in stats) { StatGraph.ReadInput((int)pair.Key); yield return pair; }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A skill's stats: what its graph wrote, over the player's.</summary>
    sealed class SkillStatValues(IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> player) : IReadOnlyDictionary<uint, int>
    {
        public readonly IReadOnlyDictionary<uint, int> Player = player, Own = own;
        public int this[uint key] => TryGetValue(key, out int value) ? value : throw new KeyNotFoundException();
        public bool TryGetValue(uint key, out int value) => Own.TryGetValue(key, out value) || Player.TryGetValue(key, out value);
        public bool ContainsKey(uint key) => Own.ContainsKey(key) || Player.ContainsKey(key);
        public IEnumerable<uint> Keys => this.Select(p => p.Key);
        public IEnumerable<int> Values => this.Select(p => p.Value);
        public int Count => Player.Count + Own.Keys.Count(k => !Player.ContainsKey(k));
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator()
        {
            foreach (var pair in Own) yield return pair;
            foreach (var pair in Player) if (!Own.ContainsKey(pair.Key)) yield return pair;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // The player's final stats as a map for the skills' graphs; a new step's tells each graph which of them changed.
    static IReadOnlyDictionary<uint, int> FinalPlayerStatMap(Player player, ActiveSkillSet set)
    {
        if (set.FinalFlat is { } flat)
        {
            if (set.GraphsSyncedFlat is { } prevFlat && !ReferenceEquals(prevFlat, flat) && set.Graphs.Count > 0)
            {
                StatsMap.DiffKeys(prevFlat, flat, set.DiffScratch);
                if (set.DiffScratch.Count > 0)
                    foreach (var g in set.Graphs.Values) g.Changed(set.DiffScratch);
            }
            set.GraphsSyncedFlat = flat;
            return set.FinalMap = flat;
        }
        var final = set.Final ??= [.. FinalPlayerStatsCore(player)];
        if (set.FinalMap is { } known && ReferenceEquals(set.FinalMapOf, final)) return known;
        var next = final.ToDictionary(p => p.Item1, p => p.Item2);
        if (set.FinalMap is { } before && set.Graphs.Count > 0)
        {
            var diff = set.DiffScratch;
            diff.Clear();
            foreach (var (k, v) in next)
                if (!before.TryGetValue(k, out int was) || was != v) diff.Add(k);
            foreach (var k in before.Keys)
                if (!next.ContainsKey(k)) diff.Add(k);
            if (diff.Count > 0)
                foreach (var graph in set.Graphs.Values) graph.Changed(diff);
        }
        set.FinalMapOf = final;
        return set.FinalMap = next;
    }

    // Direct field-backed slot on Player.ActiveSkillsComponent: 1-instruction load, zero Store hashing,
    // and automatically invalidated on hot module reload (different runtime ActiveSkillSet type).
    readonly struct ActiveSkillSetAccessor
    {
        public bool TryGetValue(Player player, out ActiveSkillSet set)
        {
            if (player.ActorComp.ActiveSkillSet is ActiveSkillSet existing) { set = existing; return true; }
            set = null!;
            return false;
        }
        public void AddOrUpdate(Player player, ActiveSkillSet set) => player.ActorComp.ActiveSkillSet = set;
        public void Remove(Player player) => player.ActorComp.ActiveSkillSet = null;
    }
    static readonly ActiveSkillSetAccessor ActiveSkillSets = default;

    static void SeedBuildFromActiveSkills(Player player, SkillBuildScope build, SkillSnapshotInputs currentInputs,
        IReadOnlyDictionary<uint, int>? curPanelRaw, bool allowIncremental)
    {
        if (GameHooks.SkillTypes.Any || GameHooks.Supports.Any || GameHooks.SkillStats.Any
            || GameEvents.GemLevelStats.Any) return;
        if (!ActiveSkillSets.TryGetValue(player, out var existing) || existing.Supported.Count == 0) return;
        var items = ItemsOf(player);
        if (!ReferenceEquals(items, existing.Items) || items.Changes != existing.ItemChanges
            || existing.SkillHooksRevision != GameHooks.SkillHooksRevision
            || !ReferenceEquals(player.StatSourcesCache, existing.StatSourcesCache)
            || existing.StatSourcesCache is null
            || existing.WorldRevision != GameData.Current.Revision
            || existing.EffectRulesRevision != EffectRules.Revision
            || existing.QuantitiesVersion != Quantities.Version
            || existing.PassivesCount != player.Character.Passives.Count)
            return;
        build.Gems = existing.Gems;
        foreach (var (k, v) in existing.Supported) build.Supported[k] = v;
        build.SeededFromActiveSkills = true;
        build.PreviousSet = existing;
        // Stat-only incremental update: every non-stat input matches the previous build, so only skills whose tracked
        // player stat reads intersect the changed stat keys need recomputing.
        if (allowIncremental && existing.LastInputs is { } prev && existing.GemRecordBaseline is { } prevFinal
            && existing.GemRecords.Count > 0
            && prev.LockstepClient == currentInputs.LockstepClient
            && prev.Stance == currentInputs.Stance
            && prev.Pools == currentInputs.Pools
            && prev.LifeStatus == currentInputs.LifeStatus
            && prev.RecoveryWaivesManaCost == currentInputs.RecoveryWaivesManaCost
            && prev.ItemExtraModsRevision == currentInputs.ItemExtraModsRevision
            && prev.SkillHooksRevision == currentInputs.SkillHooksRevision
            && prev.SeismicSlamArea == currentInputs.SeismicSlamArea
            && prev.LyciaPanel == currentInputs.LyciaPanel
            && prev.PowerCharges == currentInputs.PowerCharges
            && prev.EnduranceCharges == currentInputs.EnduranceCharges
            && prev.FrenzyCharges == currentInputs.FrenzyCharges
            && SameCosmetics(prev.Cosmetics, currentInputs.Cosmetics)
            && build.FinalFlat is { } curFinal)
        {
            var changed = existing.DiffScratch;
            StatsMap.DiffKeys(prevFinal, curFinal, changed);
            if (prev.Stats is StatsMap prevChar && currentInputs.Stats is StatsMap curChar
                && !ReferenceEquals(prevChar, curChar))
            {
                var charDiff = new List<uint>(8);
                StatsMap.DiffKeys(prevChar, curChar, charDiff);
                if (charDiff.Count > 0)
                {
                    foreach (uint ck in charDiff)
                        if (changed.BinarySearch(ck) < 0) changed.Add(ck);
                    if (changed.Count > 1) changed.Sort();
                }
            }
            if (existing.PanelRaw is StatsMap prevRaw && curPanelRaw is StatsMap curRaw
                && !ReferenceEquals(prevRaw, curRaw))
            {
                var rawDiff = new List<uint>(8);
                StatsMap.DiffKeys(prevRaw, curRaw, rawDiff);
                if (rawDiff.Count > 0)
                {
                    foreach (uint rk in rawDiff)
                        if (changed.BinarySearch(rk) < 0) changed.Add(rk);
                    if (changed.Count > 1) changed.Sort();
                }
            }
            else if (!ReferenceEquals(existing.PanelRaw, curPanelRaw))
            {
                return;
            }
            build.CanIncremental = true;
            build.ChangedKeys = changed.Count == 0 ? [] : [.. changed];
        }
    }

    static bool SameCosmetics<TKey>(IReadOnlyDictionary<TKey, CharacterSaves.SavedCosmetic> a,
        IReadOnlyDictionary<TKey, CharacterSaves.SavedCosmetic> b) where TKey : notnull
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var bv) || bv != v) return false;
        return true;
    }

    // The skill build's results, kept for the uses until the next build. Updates ActiveSkillSet in-place across
    // stat-only changes (mirrors PoE ActiveSkillManager 0x141eedc30 / 0x14219adf2).
    static void KeepActiveSkills(Player player, SkillBuildScope build, IReadOnlyList<(uint, int)> final,
        IReadOnlyDictionary<uint, int>? panelRaw, SkillSnapshotInputs inputs)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph || build.Gems is null) return;
        var items = ItemsOf(player);
        long changes = items.Changes;
        long hooksRev = GameHooks.SkillHooksRevision;
        if (ActiveSkillSets.TryGetValue(player, out var existing)
            && ReferenceEquals(items, existing.Items) && changes == existing.ItemChanges
            && existing.SkillHooksRevision == hooksRev && SameGemList(existing.Gems, build.Gems))
        {
            existing.UpdateStatsInPlace(player, graph.ValuesMap, final, build.FinalFlat, build.AreaPlayerFlat, panelRaw, inputs);
            existing.GemRecordBaseline = build.FinalFlat;
            if (build.FinalOverrides is not null)
            {
                existing.FinalCharFlat = build.FinalCharFlat;
                existing.FinalOverrides = build.FinalOverrides;
                existing.FinalReadKeys = build.FinalReadKeys;
                existing.FinalReadsAll = build.FinalReadsAll;
                existing.FinalStatsEventRev = build.FinalStatsEventRev;
                existing.FinalPools = build.FinalPools;
                existing.FinalCosmetics = build.FinalCosmetics;
            }
            existing.StatSourcesCache = player.StatSourcesCache;
            existing.WorldRevision = GameData.Current.Revision;
            existing.EffectRulesRevision = EffectRules.Revision;
            existing.QuantitiesVersion = Quantities.Version;
            existing.PassivesCount = player.Character.Passives.Count;
            if (!build.SeededFromActiveSkills)
            {
                existing.Supported.Clear();
                foreach (var (k, v) in build.Supported) existing.Supported[k] = v;
            }
            if (build.GemRecords is { Count: > 0 } recs)
            {
                foreach (var (k, v) in recs) existing.GemRecords[k] = v;
            }
            SyncActorSkillManager(player, existing.Gems, existing.FinalFlat, existing.GemRecords);
            return;
        }
        var fresh = new ActiveSkillSet(graph.ValuesMap, items, changes, hooksRev,
            build.Gems, new(build.Supported), final)
        {
            FinalFlat = build.FinalFlat,
            AreaFlat = build.AreaPlayerFlat,
            AreaStats = build.AreaPlayerFlat,
            FinalMap = build.FinalFlat,
            FinalMapOf = final,
            GraphsSyncedFlat = build.FinalFlat,
            PanelRaw = panelRaw,
            LastInputs = inputs,
            GemRecordBaseline = build.FinalFlat,
            StatSourcesCache = player.StatSourcesCache,
            WorldRevision = GameData.Current.Revision,
            EffectRulesRevision = EffectRules.Revision,
            QuantitiesVersion = Quantities.Version,
            PassivesCount = player.Character.Passives.Count,
            FinalCharFlat = build.FinalCharFlat,
            FinalOverrides = build.FinalOverrides,
            FinalReadKeys = build.FinalReadKeys,
            FinalReadsAll = build.FinalReadsAll,
            FinalStatsEventRev = build.FinalStatsEventRev,
            FinalPools = build.FinalPools,
            FinalCosmetics = build.FinalCosmetics,
            RequirementsKey = ActiveSkillSet.ComputeRequirementsKey(player),
            ActorDisabledSources = player.StatSourcesCache,
        };
        if (build.GemRecords is { Count: > 0 } freshRecs)
            foreach (var (k, v) in freshRecs) fresh.GemRecords[k] = v;
        ActiveSkillSets.AddOrUpdate(player, fresh);
        SyncActorSkillManager(player, fresh.Gems, fresh.FinalFlat, fresh.GemRecords);
    }

    /// <summary>Synchronizes the player entity's native <see cref="ActorComponent.Skills"/>
    /// (<see cref="ActiveSkillManager"/>) with every socketed/granted skill and binds each
    /// <see cref="ActiveSkillInstance"/> to the player's parent <see cref="StatsMap"/>.</summary>
    static void SyncActorSkillManager(Player player, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] gems,
        StatsMap? parentStats, Dictionary<ushort, CachedGemRecord> records)
    {
        if (player.Entity?.Actor is not { } actor) return;
        var parent = parentStats ?? player.Entity.Stats?.Map;
        var mgr = actor.Skills;
        for (int i = 0; i < gems.Length; i++)
        {
            var g = gems[i];
            var inst = mgr.GetOrAdd(g.Id, g.Effect, parent);
            inst.Level = g.Level;
            inst.Quality = g.Quality;
            inst.GemItemId = g.Gem;
            if (records.TryGetValue(g.Id, out var rec))
            {
                inst.LastWireSkill = rec.LastSkill;
                inst.ReadParentKeys = rec.ReadKeys;
                inst.Dirty = false;
                inst.ClearPendingWireDeltas();
            }
        }
        // Remove skills that are no longer granted.
        if (mgr.Count > gems.Length)
        {
            for (int i = mgr.All.Count - 1; i >= 0; i--)
            {
                ushort sid = mgr.All[i].SkillId;
                bool kept = false;
                for (int j = 0; j < gems.Length; j++)
                    if (gems[j].Id == sid) { kept = true; break; }
                if (!kept) mgr.Remove(sid);
            }
        }
    }

    static bool SameGemList((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] a,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i].Id != b[i].Id || a[i].Effect != b[i].Effect || a[i].Level != b[i].Level
                || a[i].Quality != b[i].Quality || a[i].Gem != b[i].Gem)
                return false;
        return true;
    }

    // A build found the skills unchanged (PlayerSkillsInputs): their gems stay, with the stats of this step.
    static void KeepActiveSkills(Player player)
    {
        if (!ActiveSkillSets.TryGetValue(player, out var set) || !FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame
            || frame.Graph is not { } graph || ReferenceEquals(set.Values, graph.Values)) return;
        var items = ItemsOf(player);
        if (ReferenceEquals(items, set.Items) && items.Changes == set.ItemChanges
            && set.SkillHooksRevision == GameHooks.SkillHooksRevision)
            ActiveSkillSets.AddOrUpdate(player, set.WithValues(player, graph.Values));
    }

    // Server-driven clientless actors skip wire skill-list serialization (PlayerSkills), so keep their ActiveSkillSet
    // aligned with graph.Values here; skill lookups (SupportedSkill, SkillGraph, Sources) then hit cache in O(1).
    static void KeepServerDrivenActiveSkills(Player player, StatGraph graph)
    {
        var items = ItemsOf(player);
        long itemChanges = items.Changes;
        long hooksRev = GameHooks.SkillHooksRevision;
        if (ActiveSkillSets.TryGetValue(player, out var set)
            && ReferenceEquals(items, set.Items) && itemChanges == set.ItemChanges
            && set.SkillHooksRevision == hooksRev)
        {
            if (!ReferenceEquals(set.Values, graph.Values))
                ActiveSkillSets.AddOrUpdate(player, set.WithValues(player, graph.Values));
            return;
        }
        var gems = GemSkillEffects(player).ToArray();
        ActiveSkillSets.AddOrUpdate(player, new ActiveSkillSet(graph.Values, items, itemChanges, hooksRev, gems, [], null));
    }

    // The player's skills as the last build left them, while still current.
    static ActiveSkillSet? CurrentActiveSkills(Player player)
    {
        if (!ActiveSkillSets.TryGetValue(player, out var set)) return null;
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph
            || !ReferenceEquals(graph.Values, set.Values)
            || set.SkillHooksRevision != GameHooks.SkillHooksRevision) return null;
        var items = ItemsOf(player);
        return ReferenceEquals(items, set.Items) && items.Changes == set.ItemChanges ? set : null;
    }

    // In the Stats phase, after the skill build: what a use of each skill reads, worked out now (the client sets its skills'
    // usable flags when their stats change, 0x141ef1aa0), so the use only reads it.
    internal static void ReadyActiveSkills(Player player)
    {
        if (CurrentActiveSkills(player) is not { } set) return;
        PlayerSkillSourcesLocked(player);
        var skills = SkillsFor(player);
        var final = FinalPlayerStatMap(player, set);
        var areaStats = set.AreaStats ??= set.AreaFlat ?? (IReadOnlyDictionary<uint, int>)SkillArea.WithoutPlayerBase(new(final), SkillArea.BaseIncreased);
        var gems = set.Gems;
        for (int i = 0; i < gems.Length; i++)
        {
            var gem = gems[i];
            if (!set.ActorDisabled.ContainsKey((gem.Effect, gem.Id)))
                ActorSkillInstanceDisabled(player, gem.Effect, gem.Id);
            var supported = SupportedSkill(player, gem.Id);
            if (supported.SourceGem is { } srcGem && !set.Requirements.ContainsKey(srcGem))
                GemRequirementsUnmet(player, srcGem);
            bool channelled = skills.IsChannelled(supported.Effect);
            if (!set.Graphs.TryGetValue(gem.Id, out var sg) || !ReferenceEquals(sg.Supported, supported) || sg.Channelled != channelled)
                set.Graphs[gem.Id] = sg = new(player, supported, channelled);
            sg.Step(final, areaStats, SkillCostMore(player, supported.Stats));
            if (!set.ArtVariations.ContainsKey(gem.Gem))
                SkillArtVariation(player, gem.Gem);
        }
    }

    /// <summary>The final stats a skill's area and hits start from (AreaPlayerStats), not to be changed: the skills'
    /// current ones, or worked out now.</summary>
    public static IReadOnlyDictionary<uint, int> AreaPlayerStatValues(Player player)
    {
        if (BuildScopeOf(player) is { Building: true } build)
        {
            if (build.TrackedArea is { } trackedArea) return trackedArea;
            if (build.AreaPlayerFlat is { } areaFlat) return areaFlat;
            if (build.FinalMap is { } finalMap)
                return build.AreaPlayerStatsMap ??= SkillArea.WithoutPlayerBase(new(finalMap), SkillArea.BaseIncreased);
        }
        if (CurrentActiveSkills(player) is not { } set) return AreaPlayerStats(player);
        return set.AreaStats ??= set.AreaFlat ?? (IReadOnlyDictionary<uint, int>)SkillArea.WithoutPlayerBase(new(FinalPlayerStatMap(player, set)), SkillArea.BaseIncreased);
    }

    /// <summary>A skill's own stats over the area stats (AreaPlayerStatValues), not to be changed: what its area and
    /// burning read; kept with the skills (ActiveSkills).</summary>
    public static IReadOnlyDictionary<uint, int> AreaSkillStats(Player player, ushort skillId, SupportedGem supported)
    {
        if (BuildScopeOf(player) is { Building: true } || CurrentActiveSkills(player) is not { } set)
            return MergeSkillStats(AreaPlayerStats(player), supported.Stats);
        return set.SkillGraphOf(player, skillId, supported).AreaStats;
    }
}

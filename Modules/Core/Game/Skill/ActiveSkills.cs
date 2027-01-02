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
    sealed class ActiveSkillSet(IReadOnlyDictionary<uint, int> values, GemEligibility eligibility, PlayerInventories items, long itemChanges, long gemContent,
        long skillHooksRevision, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] gems,
        Dictionary<ushort, SupportedGem> supported, IReadOnlyList<(uint, int)>? final,
        SkillDynamicSnapshot dynamic, long dynamicRevision, SkillDynamicValidity dynamicValidity,
        int ownAuraRestrictionVal = 0)
    {
        public readonly IReadOnlyDictionary<uint, int> Values = values;
        public readonly int OwnAuraRestrictionVal = ownAuraRestrictionVal;
        public readonly PlayerInventories Items = items;
        public readonly long ItemChanges = itemChanges;
        public readonly long GemContent = gemContent;
        public bool MatchesInputs(Player player, PlayerInventories current) =>
            eligibility == GemEligibility.Of(player) &&
            ReferenceEquals(current, Items) && current.Changes == ItemChanges && current.GemContent == GemContent;
        public readonly long SkillHooksRevision = skillHooksRevision;
        public readonly SkillDynamicSnapshot Dynamic = dynamic;
        public readonly long DynamicRevision = dynamicRevision;
        public readonly SkillDynamicValidity DynamicValidity = dynamicValidity;
        public readonly (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem)[] Gems = gems;
        public readonly Dictionary<ushort, SupportedGem> Supported = supported;
        public SocketedHitHex[]? HitHexes;
        // Where the skills come from (PlayerSkillSourcesLocked): made on the first use, kept while the gems are.
        public IReadOnlyList<PlayerSkillSource>? Sources;
        public (bool Resolved, PlayerSkillSource? Source) PassiveMoltenBurst;
        // The final stats (FinalPlayerStats) and those a skill's area and hits start from (AreaPlayerStats), made on the
        // first use when the build did not leave them.
        public IReadOnlyList<(uint, int)>? Final = final;
        public IReadOnlyDictionary<uint, int>? AreaStats;
        // Why the actor may not use a skill now (ActorSkillDisabledCore), by effect and skill: the client's usable flag.
        public readonly Dictionary<(int Effect, ushort? Skill), string?> ActorDisabled = [];
        // A cast time without a skill (SpellTimingFor of an effect alone), by effect; a skill's is its graph's.
        public readonly Dictionary<int, SpellCastTiming?> SpellTimings = [];
        // A gem's skill effect cosmetic (SkillArtVariation), by gem.
        public readonly Dictionary<uint, int?> ArtVariations = [];
        // Why a gem's requirements are not met (GemRequirementsUnmet), by gem item.
        public readonly Dictionary<Item, string?> Requirements = new(ReferenceEqualityComparer.Instance);
        // Each skill's own graph (SupportedStats): kept while its gem and supports are, across the player's stat changes.
        public readonly Dictionary<ushort, SkillGraph> Graphs = [];
        // The player's final stats as a map (what the skills' graphs read), and the list it was made from.
        public Dictionary<uint, int>? FinalMap;
        public IReadOnlyList<(uint, int)>? FinalMapOf;

        // The skill's graph, stepped for the player's stats now.
        public SkillGraph SkillGraphOf(Player owner, ushort skillId, SupportedGem supported)
        {
            bool channelled = SkillsFor(owner).IsChannelled(supported.Effect);
            if (!Graphs.TryGetValue(skillId, out var skill) || !ReferenceEquals(skill.Supported, supported) || skill.Channelled != channelled)
                Graphs[skillId] = skill = new(owner, supported, channelled);
            var final = FinalPlayerStatMap(owner, this);
            skill.Step(final, AreaStats ??= WithoutKeyStatView.Of(final, SkillArea.BaseIncreased), SkillCostMore(owner, supported.Stats));
            return skill;
        }

        sealed record ActorDisabledCache((string Family, uint Key)[]? Sublime, HashSet<uint> Stats);
        static ActorDisabledCache? s_actorDisabledCache;

        static HashSet<uint> ActorDisabledStatIds()
        {
            var sublime = SublimeRestrictions;
            var cached = Volatile.Read(ref s_actorDisabledCache);
            if (cached is not null && ReferenceEquals(cached.Sublime, sublime))
                return cached.Stats;
            var set = new HashSet<uint>
            {
                Stat.YourWarcrySkillsAreDisabled,
                Stat.YourSpellsAreDisabled,
                OwnAuraRestriction.BaseDisabled,
                OwnAuraRestriction.HeraldOfDoom,
                OwnAuraRestriction.Disabled,
                Stat.DisableBlessingSkillsAndDisplaySocketedAuraGemsReserveNoMana,
                Stat.YouCannotHaveNonGolemMinions,
                Stat.YouCannotHaveNonSpectreMinions,
                Stat.YouCannotHaveNonAnimatedMinions,
                Stat.MaximumNumberOfXMinionTypeDoubled,
            };
            if (sublime is not null)
                for (int i = 0; i < sublime.Length; i++)
                    set.Add(sublime[i].Key);
            Volatile.Write(ref s_actorDisabledCache, new ActorDisabledCache(sublime, set));
            return set;
        }

        static bool AffectsActorDisabled(HashSet<uint>? finalChanged)
        {
            if (finalChanged is null) return true;
            var set = ActorDisabledStatIds();
            foreach (uint id in finalChanged)
                if (set.Contains(id)) return true;
            return false;
        }
        // The same gems with the stats of a later step (a build that found its skills unchanged).
        public ActiveSkillSet WithValues(IReadOnlyDictionary<uint, int> next,
            IReadOnlyList<(uint, int)>? final = null, Dictionary<uint, int>? finalMap = null,
            HashSet<uint>? finalChanged = null, Dictionary<ushort, SupportedGem>? supported = null,
            bool preserveCaches = false, SkillDynamicSnapshot? dynamic = null, long? dynamicRevision = null,
            SkillDynamicValidity? dynamicValidity = null, int? ownAuraRestrictionVal = null)
        {
            int nextRestriction = ownAuraRestrictionVal ?? OwnAuraRestrictionVal;
            var later = new ActiveSkillSet(next, eligibility, Items, ItemChanges, GemContent, SkillHooksRevision, Gems, supported ?? Supported, final,
                dynamic ?? Dynamic, dynamicRevision ?? DynamicRevision, dynamicValidity ?? DynamicValidity, nextRestriction)
            {
                Sources = Sources,
                PassiveMoltenBurst = PassiveMoltenBurst,
                // Each captured hex holds the resolved gem and its chance, including negative lookups.
                HitHexes = supported is null ? HitHexes : null,
            };
            foreach (var (gem, variation) in ArtVariations) later.ArtVariations[gem] = variation;
            // The skills' graphs go on: each one runs again only for the player stats it read that changed (Changed).
            foreach (var (skill, graph) in Graphs) later.Graphs[skill] = graph;
            later.FinalMap = finalMap ?? FinalMap;
            if (finalMap is not null && final is not null)
            {
                later.FinalMapOf = final;
                if (finalChanged is { Count: > 0 })
                    foreach (var graph in later.Graphs.Values) graph.Changed(finalChanged);
            }
            if (preserveCaches)
            {
                foreach (var (gem, reason) in Requirements) later.Requirements[gem] = reason;
                if (supported is null && nextRestriction == OwnAuraRestrictionVal && !AffectsActorDisabled(finalChanged))
                    foreach (var (key, reason) in ActorDisabled) later.ActorDisabled[key] = reason;
            }
            return later;
        }
    }

    /// <summary>
    /// A skill's own stat graph (the client's skill in its ActiveSkillManager): its supported gem's stats over the player's
    /// final stats, the same over the area stats (what its area and burning read), its cooldown and its cast time. Each
    /// rule reads the player's stats as inputs (StatGraph.ReadInput with the stat's id), so a change of the player's stats
    /// runs a rule again only when a stat it read changed (<see cref="Changed"/>).
    /// </summary>
    sealed class SkillGraph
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
        IReadOnlyDictionary<uint, int>? stats, areaStats;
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
        public void Changed(IEnumerable<uint> ids)
        {
            foreach (uint id in ids)
                if (graph.HasInputReader((int)id)) graph.MarkInput((int)id);
        }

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
            // The map's cooldown mod (MapCooldownRateFactor) is the area's, not a stat.
            var mods = MapModsOf(owner);
            if (!ReferenceEquals(mods, mapMods)) { mapMods = mods; graph.MarkRule(cooldown); }
            if ((Supported.Stats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctPer100Ward) != 0
                    || playerStats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctPer100Ward) != 0)
                && owner.Pools.Ward != cooldownWard)
            {
                cooldownWard = owner.Pools.Ward;
                graph.MarkRule(cooldown);
            }
            if (graph.Step() || stats is null || (stats is SkillStatValues ssv ? !ReferenceEquals(ssv.Player, playerStats) : !ReferenceEquals(stats, playerStats)))
                stats = graph.Values.Count == 0 ? playerStats : new SkillStatValues(graph.Values, playerStats);
            if (areaStats is null || (areaStats is SkillStatValues asv ? !ReferenceEquals(asv.Player, areaPlayerStats) || !ReferenceEquals(asv.Own, areaWritten) : areaWritten.Count > 0 || !ReferenceEquals(areaStats, areaPlayerStats)))
                areaStats = areaWritten.Count == 0 ? areaPlayerStats : new SkillStatValues(areaWritten, areaPlayerStats);
        }

        public IReadOnlyDictionary<uint, int> Stats => stats!;
        public IReadOnlyDictionary<uint, int> AreaStats => areaStats!;
    }

    sealed class WithoutKeyStatView(IReadOnlyDictionary<uint, int> inner, uint omitted) : IReadOnlyDictionary<uint, int>
    {
        public static IReadOnlyDictionary<uint, int> Of(IReadOnlyDictionary<uint, int> inner, uint omitted) =>
            inner.ContainsKey(omitted) ? new WithoutKeyStatView(inner, omitted) : inner;

        public int this[uint key] => key == omitted ? throw new KeyNotFoundException() : inner[key];
        public bool TryGetValue(uint key, out int value)
        {
            if (key == omitted) { value = 0; return false; }
            return inner.TryGetValue(key, out value);
        }
        public bool ContainsKey(uint key) => key != omitted && inner.ContainsKey(key);
        public int Count => inner.ContainsKey(omitted) ? inner.Count - 1 : inner.Count;
        public IEnumerable<uint> Keys => inner.Keys.Where(k => k != omitted);
        public IEnumerable<int> Values => this.Select(p => p.Value);
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator()
        {
            foreach (var pair in inner)
                if (pair.Key != omitted) yield return pair;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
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
        var final = set.Final ??= [.. FinalPlayerStatsCore(player)];
        if (set.FinalMap is { } known && ReferenceEquals(set.FinalMapOf, final)) return known;
        var next = final.ToDictionary(p => p.Item1, p => p.Item2);
        if (set.FinalMap is { } before)
        {
            var changed = next.Where(p => !before.TryGetValue(p.Key, out int was) || was != p.Value).Select(p => p.Key)
                .Concat(before.Keys.Where(k => !next.ContainsKey(k))).ToList();
            foreach (var graph in set.Graphs.Values) graph.Changed(changed);
        }
        set.FinalMapOf = final;
        return set.FinalMap = next;
    }

    static readonly Store<Player, ActiveSkillSet> ActiveSkillSets = new();

    /// <summary>
    /// When each tracked dynamic key can next change by itself, in that key's own clock domain (a key that can change
    /// for another reason is invalidated by <see cref="SkillDynamic.MarkChanged"/>). A positive infinity field means
    /// no tracked key on that clock has a timed change.
    /// </summary>
    internal readonly record struct SkillDynamicValidity(
        double AreaUntil, double ResourceEffectsUntil, double ProjectileWorldUntil, double VaalResourceUntil, double PlayerClockUntil)
    {
        public static readonly SkillDynamicValidity Forever =
            new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        public bool IsValid(Player player) =>
            (AreaUntil == double.PositiveInfinity || AreaTime(player) < AreaUntil) &&
            (ResourceEffectsUntil == double.PositiveInfinity || ResourceEffectsTime(player) < ResourceEffectsUntil) &&
            (ProjectileWorldUntil == double.PositiveInfinity || ProjectileWorldTime(player) < ProjectileWorldUntil) &&
            (VaalResourceUntil == double.PositiveInfinity || VaalResourceTime(player) < VaalResourceUntil) &&
            (PlayerClockUntil == double.PositiveInfinity || player.Clock.Elapsed.TotalSeconds < PlayerClockUntil);
    }

    // The next time a tracked dynamic key can change by itself, in each key's read clock domain; a key without a
    // known timed change is invalidated by MarkChanged instead.
    static SkillDynamicValidity DynamicValidityOf(Player player, SkillDynamicSnapshot dynamic)
    {
        if (dynamic.Mask == 0) return SkillDynamicValidity.Forever;
        bool Tracks(SkillDynamicKey key) => (dynamic.Mask & (1UL << (int)key)) != 0;
        double areaNow = 0, resourceNow = 0, pwtNow = 0, vaalNow = 0, clockNow = 0;
        bool areaReady = false, resourceReady = false, pwtReady = false, vaalReady = false, clockReady = false;
        double AreaNow() { if (!areaReady) { areaNow = AreaTime(player); areaReady = true; } return areaNow; }
        double ResourceNow() { if (!resourceReady) { resourceNow = ResourceEffectsTime(player); resourceReady = true; } return resourceNow; }
        double PwtNow() { if (!pwtReady) { pwtNow = ProjectileWorldTime(player); pwtReady = true; } return pwtNow; }
        double VaalNow() { if (!vaalReady) { vaalNow = VaalResourceTime(player); vaalReady = true; } return vaalNow; }
        double ClockNow() { if (!clockReady) { clockNow = player.Clock.Elapsed.TotalSeconds; clockReady = true; } return clockNow; }
        double area = double.PositiveInfinity, resource = double.PositiveInfinity, pwt = double.PositiveInfinity,
            vaal = double.PositiveInfinity, clock = double.PositiveInfinity;
        void Since(ref double slot, double? at, double now)
        {
            if (at is double t && double.IsFinite(t) && t >= now && t < slot) slot = t;
        }
        if (Tracks(SkillDynamicKey.ChargeEndurance) || Tracks(SkillDynamicKey.ChargeFrenzy) || Tracks(SkillDynamicKey.ChargePower))
        {
            var charges = ChargesOf(player);
            double now = PwtNow();
            foreach (var type in Charges.Types)
            {
                var key = type switch
                {
                    ChargeType.Endurance => SkillDynamicKey.ChargeEndurance,
                    ChargeType.Frenzy => SkillDynamicKey.ChargeFrenzy,
                    _ => SkillDynamicKey.ChargePower,
                };
                if (!Tracks(key) || charges.State.Held(type) <= 0) continue;
                Since(ref pwt, charges.State.ExpiresAt(type), now);
            }
        }
        if (Tracks(SkillDynamicKey.CrueltyPct)) Since(ref area, CrueltyNextChangeAt(player, AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.ShockForCost))
        {
            double now = PwtNow();
            Since(ref pwt, player.ElementalAilments.Until(PlayerElementalAilments.Kind.Shock, now), now);
        }
        if (Tracks(SkillDynamicKey.RecentShatteredEnemy) || Tracks(SkillDynamicKey.RecentConsumedCorpse)
            || Tracks(SkillDynamicKey.RecentDetonatedMine) || Tracks(SkillDynamicKey.RecentTriggeredTrap)
            || Tracks(SkillDynamicKey.RecentChangedStance))
            Since(ref area, player.RecentEvents.NextExpiry(AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.RecentVaalUses))
            Since(ref vaal, player.RecentEvents.NextExpiry(VaalNow()), VaalNow());
        if (Tracks(SkillDynamicKey.ElementalOverloadWindows))
            Since(ref area, player.RecentEvents.NextSkillCritExpiry(AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.CombatRush))
            Since(ref area, player.CombatRushUntil, AreaNow());
        if (Tracks(SkillDynamicKey.LifetapActive))
            Since(ref area, player.Lifetap.Until, AreaNow());
        if (Tracks(SkillDynamicKey.ArcaneSurge))
            Since(ref area, player.SupportGems.ArcaneSurgeAt(AreaNow()).Until, AreaNow());
        if ((Tracks(SkillDynamicKey.InspirationCharges) || Tracks(SkillDynamicKey.FireDotInspiration))
            && player.SupportGems.InspirationCharges > 0)
            Since(ref area, player.SupportGems.InspirationUntil, AreaNow());
        if (Tracks(SkillDynamicKey.ElusiveActive) || Tracks(SkillDynamicKey.NightbladeElusive))
            Since(ref resource, ElusiveNextChangeAt(player, ResourceNow()), ResourceNow());
        if (Tracks(SkillDynamicKey.LivingSpectres))
        {
            double now = AreaNow();
            foreach (var minion in player.Summons.Fighters.Values)
                if (minion.Definition.Kind == "Spectre" && !minion.Monster.Dead && minion.Monster.Life > 0
                    && player.Summons.Until.TryGetValue(minion.Id, out double until) && until > now)
                    Since(ref area, until, now);
        }
        if (Tracks(SkillDynamicKey.PaidChannel) && player.PaidChannel is { } channel
            && ReferenceEquals(channel.Rules, CombatLifetime) && channel.Rules.IsActive
            && ChannelCurrent(player, channel.Skill, channel.Action, channel.Generation))
        {
            double deadline = channel.StartedAt + 1;
            Since(ref area, deadline, AreaNow());
        }
        if (Tracks(SkillDynamicKey.RampageStacks) && player.Rampage.Current.ExpiresAt is double rampageEnd)
            Since(ref pwt, rampageEnd, PwtNow());
        if (Tracks(SkillDynamicKey.ActionFactor))
        {
            double now = AreaNow();
            Since(ref area, player.ElementalAilments.NextChangeAt(now), now);
            if (MapSkillActionSpeedPerUse(player) != 0)
                Since(ref area, player.RecentEvents.NextExpiry(now), now);
            if (player.PlayerLife > 0 && player.SpiritChieftains.Active(now) is { } leadership)
                Since(ref area, leadership.Until, now);
            Since(ref area, SlipstreamNextExpiryAt(player, now), now);
        }
        if (Tracks(SkillDynamicKey.PlayerBlind) && player.ResourceEffectsState is ResourceEffectsState blind)
            Since(ref resource, blind.PlayerBlind.NextEnd, ResourceNow());
        if (Tracks(SkillDynamicKey.Intensity))
            Since(ref area, IntensityNextChangeAt(player, AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.Momentum))
            Since(ref area, MomentumNextChangeAt(player, AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.BrandRecentCast))
            Since(ref area, BrandRecentCastUntil(player, AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.StationaryWalk))
        {
            double now = AreaNow(), rest = player.Walk.ArrivesAt;
            double nextTick = rest + Math.Floor(Math.Max(0, now - rest)) + 1;
            if (nextTick > now && Math.Floor(now - rest) < 50) Since(ref area, nextTick, now);
        }
        if (Tracks(SkillDynamicKey.Phasing))
            Since(ref clock, player.TimedPhasingUntil, ClockNow());
        if (Tracks(SkillDynamicKey.VaalMinionRoster))
        {
            double now = AreaNow();
            foreach (var minion in player.Summons.Fighters.Values)
                if (LivingSummonAt(player, minion, now) && player.Summons.Until.TryGetValue(minion.Id, out double until))
                    Since(ref area, until, now);
        }
        if (Tracks(SkillDynamicKey.TotemLiving))
        {
            double now = AreaNow();
            foreach (var totem in player.Totems.Living(now))
                if (totem.Until > now) Since(ref area, totem.Until, now);
        }
        if (Tracks(SkillDynamicKey.CycloneStages))
            Since(ref area, CycloneNextChangeAt(player, AreaNow()), AreaNow());
        if (Tracks(SkillDynamicKey.DoubleStrikeStages))
        {
            double now = AreaNow();
            if (player.Walk.MovingChangesIn(now) is double walkChange and > 0)
                Since(ref area, now + walkChange, now);
        }
        if (Tracks(SkillDynamicKey.TraumaStacks))
        {
            double now = PwtNow();
            Since(ref pwt, TraumaNextExpiryAt(player, now), now);
        }
        if (Tracks(SkillDynamicKey.PlayerBurning))
        {
            double now = PwtNow();
            Since(ref pwt, player.ElementalAilments.Until(PlayerElementalAilments.Kind.Ignite, now), now);
            if (HerEmbraces.TryGetValue(player, out var embrace)) Since(ref pwt, embrace.Until, now);
        }
        return new(area, resource, pwt, vaal, clock);
    }

    // The skill build's results, kept for the uses until the next build.
    static void KeepActiveSkills(Player player, SkillBuildScope build, IReadOnlyList<(uint, int)> final,
        SkillDynamicSnapshot dynamic, long dynamicRevision)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph || build.Gems is null) return;
        var items = ItemsOf(player);
        var validity = DynamicValidityOf(player, dynamic);
        ActiveSkillSets.AddOrUpdate(player, new ActiveSkillSet(graph.Values, GemEligibility.Of(player), items,
            items.Changes, items.GemContent, GameHooks.SkillHooksRevision,
            build.Gems, build.Supported.Count > 0 ? new(build.Supported) : [], [.. final], dynamic, dynamicRevision,
            validity));
    }

    // A cached skill set whose timed dynamic validity passed is revalidated in the next Stats phase.
    static bool ActiveSkillsExpired(Player player) =>
        ActiveSkillSets.TryGetValue(player, out var set) && !set.DynamicValidity.IsValid(player);

    // Uses between Stats phases share the last published skills. Dynamic marks and deadlines belong to the
    // next PlayerSkills refresh, just as pending stat rules belong to the next graph step.
    static ActiveSkillSet? CurrentActiveSkills(Player player)
    {
        if (!ActiveSkillSets.TryGetValue(player, out var set)) return null;
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph
            || !ReferenceEquals(graph.Values, set.Values)
            || set.SkillHooksRevision != GameHooks.SkillHooksRevision) return null;
        if (!PlayerSkillsStates.TryGetValue(player, out var skillsState)
            || !ReferenceEquals(skillsState.Inputs.Dynamic, set.Dynamic)
            || set.Dynamic.Conflicts != 0) return null;
        var items = ItemsOf(player);
        return set.MatchesInputs(player, items) ? set : null;
    }

    // In the Stats phase, after the skill build: what a use of each skill reads, worked out now (the client sets its skills'
    // usable flags when their stats change, 0x141ef1aa0), so the use only reads it.
    internal static void ReadyActiveSkills(Player player)
    {
        if (CurrentActiveSkills(player) is not { } set) return;
        PlayerSkillSourcesLocked(player);
        var skills = SkillsFor(player);
        var gems = set.Gems;
        for (int i = 0; i < gems.Length; i++)
        {
            var gem = gems[i];
            ActorSkillInstanceDisabled(player, gem.Effect, gem.Id);
            GemRequirementsUnmet(player, SupportedSkill(player, gem.Id).SourceGem);
            SupportedStats(player, gem.Id);
            CooldownForSkill(player, gem.Id);
            SkillArtVariation(player, gem.Gem);
            if (skills.IsSpell(gem.Effect) && !skills.IsAttack(gem.Effect)) CastMs(player, gem.Effect, gem.Id);
        }
    }

    /// <summary>The final stats a skill's area and hits start from (AreaPlayerStats), not to be changed: the skills'
    /// current ones, or worked out now.</summary>
    public static IReadOnlyDictionary<uint, int> AreaPlayerStatValues(Player player)
    {
        if (CurrentActiveSkills(player) is not { } set) return AreaPlayerStats(player);
        return set.AreaStats ??= WithoutKeyStatView.Of(FinalPlayerStatMap(player, set), SkillArea.BaseIncreased);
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

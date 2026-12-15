using System.Runtime.CompilerServices;
using GameServer.Core.World;
using Progression = GameServer.Core.World.Progression;

public static partial class Game
{
    sealed class RadiantFaithState
    {
        public int SelfArmour;
        public int SelfEnergyShield;
        public int AppliedArmour;
        public int AppliedEnergyShield;
        public bool HasAura;
        public bool InCombatArea;
        public bool AppliedInCurrentBuild;
        public (int Armour, int EnergyShield) BuildPeerBonus;
        public RadiantFaithInputs BuildInputs;
    }

    sealed class MinionRadiantFaithState
    {
        public Dictionary<uint, int>? OwnRef;
        public int AppliedArmour;
        public int AppliedEnergyShield;
        public bool Counted;
    }

    sealed class OwnerMinionRadiantFaith
    {
        public readonly HashSet<GolemState.Golem> CountedMinions = [];
        public readonly List<GolemState.Golem> StaleMinions = [];
    }

    static readonly RuleTable<Player, RadiantFaithState> RadiantFaithStates = new();
    static readonly ConditionalWeakTable<GolemState.Golem, MinionRadiantFaithState> MinionRadiantFaithStates = new();
    static readonly RuleTable<Player, OwnerMinionRadiantFaith> PlayerMinionRadiantFaith = new();
    static int ActiveRadiantFaithCount;

    static bool HasRadiantFaithSource(IReadOnlyDictionary<uint, int> sources) =>
        sources.GetValueOrDefault(Stat.GuardianReservedManaPctGivenToYouAndNearbyAlliesAsBaseMaximumEnergyShield) > 0
        || sources.GetValueOrDefault(Stat.GuardianReservedManaGrantedToYouAndAlliesAsArmourPct) > 0
        || sources.GetValueOrDefault(Stat.GuardianReservedLifeGrantedToYouAndAlliesAsArmourPct) > 0;

    static void SetRadiantFaithAuraActive(RadiantFaithState state, bool active)
    {
        if (state.HasAura == active) return;
        state.HasAura = active;
        if (active) Interlocked.Increment(ref ActiveRadiantFaithCount);
        else Interlocked.Decrement(ref ActiveRadiantFaithCount);
    }

    readonly record struct RadiantFaithInputs(int ManaEsPct, int ManaArmourPct, int LifeArmourPct,
        uint Mana, int ManaEfficiency, uint Life, int LifeEfficiency, int ItemLifePercent);

    static RadiantFaithInputs RadiantFaithInputsFor(IReadOnlyDictionary<uint, int> sources, CharacterStats.Pools pools)
    {
        int manaEsPct = Math.Max(0, sources.GetValueOrDefault(
            Stat.GuardianReservedManaPctGivenToYouAndNearbyAlliesAsBaseMaximumEnergyShield));
        int manaArmourPct = Math.Max(0, sources.GetValueOrDefault(
            Stat.GuardianReservedManaGrantedToYouAndAlliesAsArmourPct));
        int lifeArmourPct = Math.Max(0, sources.GetValueOrDefault(
            Stat.GuardianReservedLifeGrantedToYouAndAlliesAsArmourPct));
        if (manaEsPct == 0 && manaArmourPct == 0 && lifeArmourPct == 0) return default;

        bool usesMana = manaEsPct > 0 || manaArmourPct > 0;
        return new(manaEsPct, manaArmourPct, lifeArmourPct,
            usesMana ? pools.Mana : 0, usesMana ? pools.ManaReservationEfficiencyPct : 0,
            lifeArmourPct > 0 ? pools.Life : 0, lifeArmourPct > 0 ? pools.LifeReservationEfficiencyPct : 0,
            lifeArmourPct > 0 ? sources.GetValueOrDefault(LifeReservation.ItemPercentStat) : 0);
    }

    static (int Armour, int EnergyShield) ComputeOwnRadiantFaith(Player player, IReadOnlyDictionary<uint, int> sources,
        CharacterStats.Pools pools) => ComputeOwnRadiantFaith(player, RadiantFaithInputsFor(sources, pools), pools);

    static (int Armour, int EnergyShield) ComputeOwnRadiantFaith(Player player, RadiantFaithInputs inputs,
        CharacterStats.Pools pools)
    {
        int reservedMana = inputs.ManaEsPct > 0 || inputs.ManaArmourPct > 0 ? ReservedManaFor(player, pools) : 0;
        int reservedLife = inputs.LifeArmourPct > 0
            ? LifeReservation.FromInputs((int)inputs.Life, inputs.ItemLifePercent,
                inputs.LifeEfficiency, player.Auras.Values, AdditionalLifeReservation(player)).Required
            : 0;
        int armour = ActorScale.Saturate((long)reservedMana * inputs.ManaArmourPct / 100 + (long)reservedLife * inputs.LifeArmourPct / 100);
        int es = ActorScale.Saturate((long)reservedMana * inputs.ManaEsPct / 100);
        return (Math.Max(0, armour), Math.Max(0, es));
    }

    static CharacterStats.Pools RadiantFaithReservationPools(Player player, Dictionary<uint, int> sources,
        (int Strength, int Dexterity, int Intelligence) attributes)
    {
        var cls = SkillsFor(player).ClassFor(player.Character.ClassRow);
        int level = player.Pools.Level > 0 ? player.Pools.Level : Math.Clamp(Progression.LevelFor(player.Character.Experience, CharacterStats.LevelStarts), 1, Progression.MaxLevel);
        var bonus = PassiveBonus(sources, WeaponProfileFor(player), default);
        var gear = EquippedBaseDefences(player, key => sources.GetValueOrDefault(key));
        var converted = ConvertEquipmentEnergyShield(player, key => sources.GetValueOrDefault(key), gear.EnergyShield);
        int manaStrDivisor = sources.GetValueOrDefault(
            Stat.MaximumManaPlus1PctPerXStrengthWhenInMainHandFromFoulbornDoonCuebiyari) != 0
            && ActiveMainHand(player) is { } main
                ? PlainItemSum(main.Item, ItemsFor(player).Mods).GetValueOrDefault(
                    Stat.MaximumManaPlus1PctPerXStrengthWhenInMainHandFromFoulbornDoonCuebiyari)
                : 0;
        bool ignoreRequirements = sources.GetValueOrDefault(Stat.KeystoneSupremeProdigy) != 0;
        long flatLife = (long)bonus.Life + converted.Life + (player.God ? 10_000L : 0L);
        bonus = bonus with
        {
            Attributes = default,
            StrengthPct = 0,
            DexterityPct = 0,
            IntelligencePct = 0,
            AllAttributesPct = 0,
            Strength = attributes.Strength - cls.Strength,
            Dexterity = attributes.Dexterity - cls.Dexterity,
            Intelligence = attributes.Intelligence - cls.Intelligence,
            Life = (int)Math.Clamp(flatLife, int.MinValue, int.MaxValue),
            ManaStrengthDivisor = manaStrDivisor,
            NoLifeFromStrength = sources.GetValueOrDefault(InherentAttributeBonuses.NoLifeFromStrength) != 0,
            NoManaFromIntelligence = sources.GetValueOrDefault(InherentAttributeBonuses.NoManaFromIntelligence) != 0,
            NoStrengthBonuses = ignoreRequirements || sources.GetValueOrDefault(InherentAttributeBonuses.NoStrengthBonuses) != 0,
            NoDexterityBonuses = ignoreRequirements || sources.GetValueOrDefault(InherentAttributeBonuses.NoDexterityBonuses) != 0,
            NoIntelligenceBonuses = ignoreRequirements || sources.GetValueOrDefault(InherentAttributeBonuses.NoIntelligenceBonuses) != 0,
        };
        return CharacterStats.For(cls, level, bonus);
    }

    static (int Armour, int EnergyShield) NearbyPeerRadiantFaith(Player recipient, (int X, int Y) at, double now,
        bool selfCandidate, int selfArmour, int selfEs)
    {
        int bestArmour = selfCandidate ? selfArmour : 0;
        int bestEs = selfCandidate ? selfEs : 0;
        if (recipient.Closed || recipient.LeavingArea || recipient.PlayerLife == 0 || InTown(recipient)
            || recipient.Instance is not { } instance || Volatile.Read(ref ActiveRadiantFaithCount) == 0)
            return (bestArmour, bestEs);

        foreach (var peer in instance.PlayersExcept(recipient.Id))
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InTown(peer)) continue;
            if (!RadiantFaithStates.TryGetValue(peer, out var peerState) || !peerState.HasAura || !peerState.InCombatArea)
                continue;
            if (Dist(at, peer.Walk.Position(now)) > AuraCatalog.BaseRadius) continue;
            if (peerState.SelfArmour > bestArmour) bestArmour = peerState.SelfArmour;
            if (peerState.SelfEnergyShield > bestEs) bestEs = peerState.SelfEnergyShield;
        }
        return (bestArmour, bestEs);
    }

    /// <summary>GameEvents.PoolSources hook: adds Guardian Radiant Faith's flat base Armour and flat base Maximum Energy Shield before % increased/more scaling.</summary>
    public static void RadiantFaithPoolSources(Player player, Dictionary<uint, int> sources,
        (int Strength, int Dexterity, int Intelligence) attributes)
    {
        bool hasOwn = HasRadiantFaithSource(sources);
        if (!hasOwn && Volatile.Read(ref ActiveRadiantFaithCount) == 0 && !RadiantFaithStates.TryGetValue(player, out _))
            return;

        var state = RadiantFaithStates.GetOrCreateValue(player);
        var reservationPools = hasOwn ? RadiantFaithReservationPools(player, sources, attributes) : player.Pools;
        state.BuildInputs = hasOwn ? RadiantFaithInputsFor(sources, reservationPools) : default;
        (int selfArmour, int selfEs) = hasOwn ? ComputeOwnRadiantFaith(player, state.BuildInputs, reservationPools) : default;

        state.SelfArmour = selfArmour;
        state.SelfEnergyShield = selfEs;
        state.InCombatArea = player.PlayerLife > 0 && !InTown(player) && !player.Closed && !player.LeavingArea;
        SetRadiantFaithAuraActive(state, (selfArmour > 0 || selfEs > 0) && state.InCombatArea);

        double now = AreaTime(player);
        state.BuildPeerBonus = NearbyPeerRadiantFaith(player, player.Walk.Position(now), now,
            selfCandidate: false, 0, 0);
        int totalArmour = Math.Max(selfArmour, state.BuildPeerBonus.Armour);
        int totalEs = Math.Max(selfEs, state.BuildPeerBonus.EnergyShield);

        state.AppliedArmour = totalArmour;
        state.AppliedEnergyShield = totalEs;
        state.AppliedInCurrentBuild = true;
        if (totalArmour > 0)
            sources[Stat.BasePhysicalDamageReductionRating] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + totalArmour);
        if (totalEs > 0)
            sources[Stat.BaseMaximumEnergyShield] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.BaseMaximumEnergyShield) + totalEs);
    }

    /// <summary>Reconciles Radiant Faith's cached and applied base Armour/ES against the final completed
    /// <paramref name="pools"/> in <see cref="BuildPoolsFor"/> (whose Mana/Life include all attribute, mastery, and
    /// flask modifiers that <see cref="RadiantFaithReservationPools"/> omits). Prevents <see cref="RadiantFaithTick"/>
    /// from seeing a permanent mismatch against <c>player.Pools</c> and rebuilding stats every frame.</summary>
    internal static (int ArmourDelta, int EnergyShieldDelta) ReconcileRadiantFaithForPools(
        Player player, IReadOnlyDictionary<uint, int> sources, CharacterStats.Pools pools)
    {
        if (!RadiantFaithStates.TryGetValue(player, out var state) || !state.AppliedInCurrentBuild)
            return default;
        state.AppliedInCurrentBuild = false;
        var inputs = RadiantFaithInputsFor(sources, pools);
        if (inputs == state.BuildInputs) return default;
        var (selfArmour, selfEs) = ComputeOwnRadiantFaith(player, inputs, pools);
        state.SelfArmour = selfArmour;
        state.SelfEnergyShield = selfEs;
        SetRadiantFaithAuraActive(state, (selfArmour > 0 || selfEs > 0) && state.InCombatArea);
        // The peer grants sampled by the hook still compete with our corrected self grant in this build.
        int totalArmour = Math.Max(selfArmour, state.BuildPeerBonus.Armour);
        int totalEs = Math.Max(selfEs, state.BuildPeerBonus.EnergyShield);
        int armourDelta = totalArmour - state.AppliedArmour;
        int esDelta = totalEs - state.AppliedEnergyShield;
        state.AppliedArmour = totalArmour;
        state.AppliedEnergyShield = totalEs;
        return (armourDelta, esDelta);
    }

    internal static bool RadiantFaithReservationChanged(Player player, IReadOnlyDictionary<uint, int>? sources = null)
    {
        if (!RadiantFaithStates.TryGetValue(player, out var state))
            return (sources ?? player.StatSourcesCache?.Sources) is { } cached && HasRadiantFaithSource(cached);
        var current = sources ?? StatSourceValues(player);
        if (!HasRadiantFaithSource(current))
            return state.SelfArmour != 0 || state.SelfEnergyShield != 0;
        var (nextArmour, nextEs) = ComputeOwnRadiantFaith(player, current, player.Pools);
        return nextArmour != state.SelfArmour || nextEs != state.SelfEnergyShield;
    }

    internal static void SyncRadiantFaithPools(Player player, IReadOnlyDictionary<uint, int>? sources = null)
    {
        if (RadiantFaithReservationChanged(player, sources))
        {
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.AuraStatsDirty = true;
            player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
        }
    }

    static IReadOnlyDictionary<uint, int> MinionOwnerBaseSources(Player player) =>
        player.StatSourcesCache?.Sources ?? CharacterStatSources(player).Stats;

    static (int Armour, int EnergyShield) RadiantFaithForAlly(Player owner, (int X, int Y) at, double now)
    {
        bool active = !owner.Closed && !owner.LeavingArea && owner.PlayerLife > 0 && !InTown(owner);
        int armour = 0, shield = 0;
        if (active && Dist(at, owner.Walk.Position(now)) <= AuraCatalog.BaseRadius)
        {
            if (RadiantFaithStates.TryGetValue(owner, out var state))
                (armour, shield) = (state.SelfArmour, state.SelfEnergyShield);
            else if (HasRadiantFaithSource(MinionOwnerBaseSources(owner)))
                (armour, shield) = ComputeOwnRadiantFaith(owner, MinionOwnerBaseSources(owner), owner.Pools);
        }
        return NearbyPeerRadiantFaith(owner, at, now, active, armour, shield);
    }

    internal static void ApplyMinionRadiantFaith(Player owner, GolemState.Golem minion, double now, (int X, int Y)? spawnAt = null)
    {
        IReadOnlyDictionary<uint, int>? playerStats = null;
        ApplyMinionRadiantFaithCore(owner, minion, now, refreshIfChanged: false, ref playerStats, spawnAt);
    }

    static void ApplyMinionRadiantFaithCore(Player owner, GolemState.Golem minion, double now,
        bool refreshIfChanged, ref IReadOnlyDictionary<uint, int>? playerStats, (int X, int Y)? spawnAt = null)
    {
        var at = spawnAt ?? minion.Monster?.Walk.Position(now) ?? owner.Walk.Position(now);
        var (targetArmour, targetEs) = RadiantFaithForAlly(owner, at, now);
        bool hadBefore = MinionRadiantFaithStates.TryGetValue(minion, out var applied);
        if (!hadBefore && targetArmour == 0 && targetEs == 0) return;

        applied ??= MinionRadiantFaithStates.GetOrCreateValue(minion);
        if (!ReferenceEquals(applied.OwnRef, minion.Own))
        {
            applied.OwnRef = minion.Own;
            applied.AppliedArmour = 0;
            applied.AppliedEnergyShield = 0;
        }

        bool isActive = targetArmour > 0 || targetEs > 0;
        bool shouldCount = isActive && minion.Monster is { } m && !m.Dead && m.Life > 0;
        if (applied.AppliedArmour == targetArmour && applied.AppliedEnergyShield == targetEs && applied.Counted == shouldCount)
            return;

        int armourDelta = targetArmour - applied.AppliedArmour;
        int esDelta = targetEs - applied.AppliedEnergyShield;
        AdjustMinionStat(minion.Own, Stat.BasePhysicalDamageReductionRating, armourDelta, targetArmour == 0);
        AdjustMinionStat(minion.Own, Stat.BaseMaximumEnergyShield, esDelta, targetEs == 0);

        applied.AppliedArmour = targetArmour;
        applied.AppliedEnergyShield = targetEs;
        if (applied.Counted != shouldCount)
        {
            applied.Counted = shouldCount;
            if (shouldCount)
                PlayerMinionRadiantFaith.GetOrCreateValue(owner).CountedMinions.Add(minion);
            else if (PlayerMinionRadiantFaith.TryGetValue(owner, out var tracked))
                tracked.CountedMinions.Remove(minion);
        }

        if (refreshIfChanged && (armourDelta != 0 || esDelta != 0))
            RefreshGolemLocked(owner, minion, playerStats ??= CharacterPlayerStats(owner), now);
    }

    internal static void TrackMinionRadiantFaith(Player owner, GolemState.Golem minion)
    {
        if (minion.Monster is not { } m || m.Dead || m.Life == 0) return;
        if (!MinionRadiantFaithStates.TryGetValue(minion, out var applied)) return;
        if ((applied.AppliedArmour <= 0 && applied.AppliedEnergyShield <= 0) || applied.Counted) return;
        applied.Counted = true;
        PlayerMinionRadiantFaith.GetOrCreateValue(owner).CountedMinions.Add(minion);
    }

    internal static void UntrackMinionRadiantFaith(Player owner, GolemState.Golem minion)
    {
        if (MinionRadiantFaithStates.TryGetValue(minion, out var applied))
            applied.Counted = false;
        if (PlayerMinionRadiantFaith.TryGetValue(owner, out var tracked))
            tracked.CountedMinions.Remove(minion);
    }

    internal static int ActiveRadiantFaithMinionCount(Player owner) =>
        PlayerMinionRadiantFaith.TryGetValue(owner, out var tracked) ? tracked.CountedMinions.Count : 0;

    static bool IsTrackedLivingMinion(Player owner, GolemState.Golem minion)
    {
        if (minion.Monster is not { } m || m.Dead || m.Life == 0) return false;
        uint id = minion.Id;
        return owner.Golems.All.TryGetValue(id, out var g) && ReferenceEquals(g, minion)
            || owner.Summons.Fighters.TryGetValue(id, out g) && ReferenceEquals(g, minion)
            || owner.Reservations.Fighters.TryGetValue(id, out g) && ReferenceEquals(g, minion);
    }

    static bool PruneStaleRadiantFaithMinions(Player owner)
    {
        if (!PlayerMinionRadiantFaith.TryGetValue(owner, out var tracked) || tracked.CountedMinions.Count == 0)
            return false;
        tracked.StaleMinions.Clear();
        foreach (var minion in tracked.CountedMinions)
        {
            if (!IsTrackedLivingMinion(owner, minion))
                tracked.StaleMinions.Add(minion);
        }
        for (int i = 0; i < tracked.StaleMinions.Count; i++)
        {
            var stale = tracked.StaleMinions[i];
            tracked.CountedMinions.Remove(stale);
            if (MinionRadiantFaithStates.TryGetValue(stale, out var staleState))
                staleState.Counted = false;
        }
        tracked.StaleMinions.Clear();
        return tracked.CountedMinions.Count > 0;
    }

    static void AdjustMinionStat(Dictionary<uint, int> own, uint stat, int delta, bool removeIfZero)
    {
        if (delta == 0) return;
        int next = ActorScale.Saturate((long)own.GetValueOrDefault(stat) + delta);
        if (next == 0 && removeIfZero) own.Remove(stat);
        else own[stat] = next;
    }

    /// <summary>GameEvents.AreaTick hook: keeps Radiant Faith pools and nearby ally / minion bonuses synchronized.</summary>
    public static void RadiantFaithTick(Player player, double now)
    {
        bool hasState = RadiantFaithStates.TryGetValue(player, out var state);
        bool hasOwnSource = player.StatSourcesCache is { Sources: var cachedSources }
            ? HasRadiantFaithSource(cachedSources)
            : HasRadiantFaithSource(MinionOwnerBaseSources(player));
        bool peersActive = Volatile.Read(ref ActiveRadiantFaithCount) > 0;
        bool hasTrackedMinions = PlayerMinionRadiantFaith.TryGetValue(player, out var tracked) && tracked.CountedMinions.Count > 0;

        if (!hasState && !hasOwnSource && !peersActive && !hasTrackedMinions)
            return;

        var sources = StatSourceValues(player);
        bool activeOwnSource = hasOwnSource || HasRadiantFaithSource(sources);
        var (selfArmour, selfEs) = activeOwnSource ? ComputeOwnRadiantFaith(player, sources, player.Pools) : default;
        if (state is null && (activeOwnSource || peersActive))
            state = RadiantFaithStates.GetOrCreateValue(player);

        if (state is not null)
        {
            bool inCombatArea = player.PlayerLife > 0 && !InTown(player) && !player.Closed && !player.LeavingArea;
            state.InCombatArea = inCombatArea;
            SetRadiantFaithAuraActive(state, (selfArmour > 0 || selfEs > 0) && inCombatArea);

            var (desiredArmour, desiredEs) = NearbyPeerRadiantFaith(player, player.Walk.Position(now), now,
                selfCandidate: true, selfArmour, selfEs);

            if (selfArmour != state.SelfArmour || selfEs != state.SelfEnergyShield
                || desiredArmour != state.AppliedArmour || desiredEs != state.AppliedEnergyShield)
            {
                player.Pools = PoolsFor(player, player.Pools.Level);
                player.ApplyMovementSpeed();
                player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
                player.AuraStatsDirty = true;
                MarkPlayerStats(player, PlayerStatStep.Sources);
                if (!player.Closed && !player.LeavingArea)
                    _ = SendCharacterStats(player, PlayerStatChange.Auras);
            }
        }

        if (hasTrackedMinions || peersActive || selfArmour > 0 || selfEs > 0)
        {
            using (ProjectileMutation(player, advance: false))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
                bool hasActiveMinions = PruneStaleRadiantFaithMinions(player);
                if ((peersActive || hasActiveMinions || selfArmour > 0 || selfEs > 0)
                    && player.Golems.All.Count + player.Summons.Fighters.Count + player.Reservations.Fighters.Count > 0)
                {
                    IReadOnlyDictionary<uint, int>? playerStats = null;
                    foreach (var g in player.Golems.All.Values)
                        if (!g.Monster.Dead && g.Monster.Life > 0)
                            ApplyMinionRadiantFaithCore(player, g, now, refreshIfChanged: true, ref playerStats);
                    foreach (var s in player.Summons.Fighters.Values)
                        if (!s.Monster.Dead && s.Monster.Life > 0)
                            ApplyMinionRadiantFaithCore(player, s, now, refreshIfChanged: true, ref playerStats);
                    foreach (var r in player.Reservations.Fighters.Values)
                        if (!r.Monster.Dead && r.Monster.Life > 0)
                            ApplyMinionRadiantFaithCore(player, r, now, refreshIfChanged: true, ref playerStats);
                }
            }
        }
    }

    /// <summary>GameEvents.PlayerLeaving hook: clears Radiant Faith state when leaving an area.</summary>
    public static void RadiantFaithLeaving(Player player)
    {
        if (RadiantFaithStates.TryGetValue(player, out var state))
        {
            SetRadiantFaithAuraActive(state, false);
            RadiantFaithStates.Remove(player);
        }
        if (PlayerMinionRadiantFaith.TryGetValue(player, out var tracked))
        {
            foreach (var minion in tracked.CountedMinions)
                if (MinionRadiantFaithStates.TryGetValue(minion, out var applied))
                    applied.Counted = false;
            tracked.CountedMinions.Clear();
            tracked.StaleMinions.Clear();
            PlayerMinionRadiantFaith.Remove(player);
        }
    }
}

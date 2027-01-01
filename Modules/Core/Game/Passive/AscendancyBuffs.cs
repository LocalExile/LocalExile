using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>
/// Stateful, rotating, stacking, periodic, and player-and-ally Ascendancy &amp; Cluster <c>PassiveSkillBuffs</c>
/// (verified against 3.29.3c <c>client.db</c> <c>BuffTemplates</c>/<c>BuffDefinitions</c>):
/// <list type="bullet">
/// <item>Trickster <b>Heartstopper</b> (<c>TricksterAlternatingLessDamageTaken</c>, BuffDefinitions 2097/2098):
/// 5s Hit / 5s DoT alternating cycle with template values (-50% Hit / -50% DoT).</item>
/// <item>Deadeye <b>Gathering Winds</b> &amp; <b>Wind Ward</b> + Ascendant Deadeye (<c>DeadeyeTailwind</c> /
/// <c>ScionTailwind</c>, BuffDefinitions 1094/1095): permanent Tailwind for self &amp; nearby allies, independent 4s
/// Gale Force stacks on skill use (max 10, +10%/5% Tailwind effect per stack), and Wind Ward less damage taken
/// per Gale Force (-4%/stack) cleared when hit.</item>
/// <item>Occultist <b>Frigid Wake</b> (<c>OccultistFreezeNearbyChilledEnemies</c>, 4s 50% chance to freeze
/// non-frozen enemies within 60 cells for 0.4s) &amp; <b>Withering Presence</b> (<c>OccultistWitherNearbyEnemies</c>,
/// 1s Wither pulse for 15s within 60 cells).</item>
/// <item>Champion <b>Master of Metal</b> (<c>ChampionDamageAgainstImpaled</c>, BuffDefinitions 1251, +6-12 phys per
/// Impale on enemy + 1000 Armour if impaled recently, shared with nearby allies) &amp; <b>First to Strike, Last to Fall</b>
/// (permanent Intimidate on full-life hits; 20s/10s Adrenaline + ailment/burning cleanse + 25% life recovery on Low Life).</item>
/// <item>Cluster Notable <b>Replenishing Presence</b> (<c>ReplenishingPresenceLifeRegenAura</c>, BuffDefinitions 1565,
/// 1% life regen/sec for self &amp; nearby allies within 60 cells).</item>
/// </list>
/// </summary>
public static partial class Game
{
    public const ushort HeartstopperHitBuffRow = 2097;
    public const ushort HeartstopperDotBuffRow = 2098;
    public const ushort TailwindBuffRow = 1094;
    public const ushort GaleForceBuffRow = 1095;
    public const ushort MasterOfMetalBuffRow = 1251;
    public const ushort ReplenishingPresenceBuffRow = 1565;
    public const ushort FanaticChargeBuffRow = 1700;
    public const ushort FanaticismBuffRow = 1719;
    public const ushort SpiritInfusionBuffRow = 2797;
    // The stat is named gain_fanaticism_for_4_seconds_..., but its 3.29 description (stat_descriptions 6877) says 5 seconds.
    public const double FanaticismDurationSeconds = 5.0;
    public const double FanaticChargeDurationSeconds = 4.0;
    public const double FanaticChargeIntervalSeconds = 1.0;
    public const int FanaticismBonusValue = 75;
    public const int SpiritInfusionMaxStacks = 10;
    public const double SpiritInfusionDecayDelaySeconds = 4.0;
    public const double SpiritInfusionDecayIntervalSeconds = 0.5;
    public const int SpiritInfusionEsDelayPerStack = 15;
    public const int SpiritInfusionDamagePerStack = 5;
    public const int SpiritInfusionManaCostPerStack = 10;
    public const string HallowingFlameConsumedEvent = "hallowing_flame_consumed_by_ally";

    public const string HeartstopperTemplate = "TricksterAlternatingLessDamageTaken";
    public const string FrigidWakeFreezeTemplate = "OccultistFreezeNearbyChilledEnemies";
    public const string WitheringPresencePulseTemplate = "OccultistWitherNearbyEnemies";
    public const string DeadeyeTailwindTemplate = "DeadeyeTailwind";
    public const string ScionTailwindTemplate = "ScionTailwind";
    public const string MasterOfMetalTemplate = "ChampionDamageAgainstImpaled";
    public const string ReplenishingPresenceTemplate = "ReplenishingPresenceLifeRegenAura";
    public const string RamakoNormalTemplate = "ChieftainStationaryNearbyEnemiesFireDotResist";
    public const string RamakoHardmodeTemplate = "ChieftainStationaryNearbyEnemiesFireDotResistHardMode";
    public const string SettlingAshTemplate = "CoverInAshWhileStationary";

    public const double HeartstopperPhaseSeconds = 5.0;
    public const int GaleForceMaxStacks = 10;
    public const double GaleForceDurationSeconds = 4.0;
    public const double FrigidWakeIntervalSeconds = 4.0;
    public const double FrigidWakeFreezeSeconds = 0.4;
    public const int FrigidWakeRadius = 60;
    public const double WitheringPresenceIntervalSeconds = 1.0;
    public const int WitheringPresenceRadius = 60;
    public const int RamakoRadius = 60;
    public const int SettlingAshRadius = 40;
    public const int MasterOfMetalArmourRadius = 60;

    // Matches StatConditions.Impaled ("impaled").
    const string ImpaledRecentEvent = "impaled";

    /// <summary>Synthetic final damage-taken stat for Deadeye Wind Ward (handed over to
    /// <see cref="IncomingResourceDefences.HandOverFinalTaken"/>) carrying <c>stacks * damage_taken_+%_final_per_gale_force</c>
    /// so all stacks compose as one final multiplier (e.g. 10 × -4% = -40% less damage taken).</summary>
    public static readonly uint WindWardDamageTakenFinalStat = Stat.Of("server_wind_ward_damage_taken_+%_final");

    static readonly HashSet<string> SharedAllyAuraTemplates =
    [
        DeadeyeTailwindTemplate,
        ScionTailwindTemplate,
        MasterOfMetalTemplate,
        ReplenishingPresenceTemplate,
    ];

    static readonly HashSet<string> StatefulSelfBuffTemplates =
    [
        HeartstopperTemplate,
        FrigidWakeFreezeTemplate,
        WitheringPresencePulseTemplate,
        RamakoNormalTemplate,
        RamakoHardmodeTemplate,
        SettlingAshTemplate,
    ];

    sealed class AscendancyBuffState
    {
        public double HeartstopperStartedAt = double.NegativeInfinity;
        public int HeartstopperShownPhase; // 0 = none, 1 = hit, 2 = dot
        public readonly List<double> GaleForceExpiries = new(GaleForceMaxStacks);
        public int GaleForceShownStacks;
        public double GaleForceShownUntil = double.NegativeInfinity;
        public double NextFrigidWakeAt = double.NegativeInfinity;
        public double NextWitheringPresenceAt = double.NegativeInfinity;
        public bool ShownTailwind;
        public bool VaalTailwindOnly;
        public bool ShownMasterOfMetal;
        public bool ShownReplenishingPresence;
        public bool LastRamakoActive;
        public bool LastSettlingAshActive;
        public bool? ChampionWasLowLife;
        public int LastGaleForceStatCount;
        public int FanaticCharges;
        public double FanaticLastAttackAt = double.NegativeInfinity;
        public double FanaticNextChargeAt = double.NegativeInfinity;
        public double FanaticChargeUntil = double.NegativeInfinity;
        public double FanaticismUntil = double.NegativeInfinity;
        public int FanaticShownCharges;
        public double FanaticShownUntil = double.NegativeInfinity;
        public bool FanaticismShown;
        public double FanaticismShownUntil = double.NegativeInfinity;
        public bool LastFanaticismActive;
        public int SpiritInfusionStacks;
        public double SpiritInfusionNextGainAt = double.NegativeInfinity;
        public double SpiritInfusionLastGainAt = double.NegativeInfinity;
        public double SpiritInfusionNextDecayAt = double.NegativeInfinity;
        public int SpiritInfusionShownStacks;
        public int LastSpiritInfusionStatStacks;

        public int PruneGaleForce(double now)
        {
            if (GaleForceExpiries.Count == 0) return 0;
            GaleForceExpiries.RemoveAll(until => until <= now);
            return GaleForceExpiries.Count;
        }

        public double LatestGaleForceExpiry()
        {
            double latest = double.NegativeInfinity;
            for (int i = 0; i < GaleForceExpiries.Count; i++)
                if (GaleForceExpiries[i] > latest) latest = GaleForceExpiries[i];
            return latest;
        }

        public void AddGaleForce(double now)
        {
            PruneGaleForce(now);
            double until = now + GaleForceDurationSeconds;
            if (GaleForceExpiries.Count >= GaleForceMaxStacks)
            {
                int earliest = 0;
                for (int i = 1; i < GaleForceExpiries.Count; i++)
                    if (GaleForceExpiries[i] < GaleForceExpiries[earliest]) earliest = i;
                GaleForceExpiries[earliest] = until;
            }
            else GaleForceExpiries.Add(until);
        }
    }

    sealed class FullLifeHitMark
    {
        public double MarkedAt = double.NegativeInfinity;
    }

    static readonly RuleTable<Player, AscendancyBuffState> AscendancyBuffStates = new();
    static readonly RuleTable<Player, System.Runtime.CompilerServices.StrongBox<bool>> StatTailwindStates = new();
    static readonly RuleTable<SpawnedMonster, FullLifeHitMark> FullLifeHitMarks = new();
    static volatile bool AnyFullLifeHitMarks;

    static void SetStatTailwindActive(Player player, bool active)
    {
        if (StatTailwindStates.TryGetValue(player, out var box))
            box.Value = active;
        else if (active)
            StatTailwindStates.AddOrUpdate(player, new System.Runtime.CompilerServices.StrongBox<bool>(true));
    }

    static bool HasStatTailwindActive(Player player) =>
        player.PlayerLife > 0 && StatTailwindStates.TryGetValue(player, out var box) && box.Value;

    static int ascendancyBuffsInstalled;

    /// <summary>Installs the Ascendancy &amp; Cluster passive buff hooks on <see cref="GameEvents"/> and
    /// <see cref="IncomingResourceDefences"/>. Owned by <see cref="CleanupNearbyChills"/> in <c>GameModule.Load</c>
    /// and safe to call from tests.</summary>
    public static IDisposable InstallAscendancyBuffs()
    {
        if (Interlocked.Exchange(ref ascendancyBuffsInstalled, 1) != 0)
            return NoopDisposable.Instance;
        const string owner = "Game";
        IDisposable[] handles =
        [
            IncomingResourceDefences.HandOverHitMoreStat(Stat.TricksterHitDamageTakenPlusPctFinal),
            IncomingResourceDefences.HandOverOverTimeMoreStat(Stat.TricksterDamageOverTimeTakenPlusPctFinal),
            IncomingResourceDefences.HandOverFinalTaken([WindWardDamageTakenFinalStat, Stat.MarauderHiddenAscendancyDamageTakenPlusPctFinal]),
            GameEvents.PlayerStatSources.Add(owner, WithAscendancyBuffStats),
            GameEvents.AreaTick.Add(owner, GameEvents.Always(TickAscendancyBuffs)),
            GameEvents.SkillCast.Add(owner, (player, _, _, _, _) =>
            {
                RecordGaleForceSkillUse(player, AreaTime(player));
                return null;
            }),
            GameEvents.OutgoingDamage.Add(owner, ObserveFullLifeHitForIntimidate),
            GameEvents.PlayerLeaving.Add(owner, (player, _) =>
            {
                ForgetAscendancyBuffs(player);
                return Task.CompletedTask;
            }),
        ];
        return new AscendancyBuffRegistration(handles);
    }

    sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class AscendancyBuffRegistration(IDisposable[] handles) : IDisposable
    {
        int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            foreach (var handle in handles) handle.Dispose();
            Interlocked.Exchange(ref ascendancyBuffsInstalled, 0);
        }
    }

    sealed class ClusterNotableCache
    {
        public HashSet<ushort>? ClusterSet;
        public ushort[] ClusterSnapshot = [];
        public PlayerInventories? Items;
        public long ItemChanges = -1;
        public long AlsoGrantRevision = -1;
        public long SpecialSkillsRevision = -1;
        public long ItemExtraModsRevision = -1;
        public long ItemModsRevision = -1;
        public long MarkerStatRevision = -1;
        public bool HardMode;
        public long DataRevision = -1;
        public long OverlayRevision = -1;
        public IReadOnlyList<ushort> Result = [];
    }

    sealed class PassiveBuffAuraCache
    {
        public ushort[] Passives = [];
        public ushort[] Ascendancy = [];
        public ushort[] Descendancy = [];
        public IReadOnlyList<ushort> ClusterNodes = [];
        public ushort[] JewelNodes = [];
        public ushort? Forbidden;
        public bool HardMode;
        public long DataRevision = -1;
        public long OverlayRevision = -1;
        public IReadOnlyList<PassiveBuffAuras.Aura> Result = [];
    }

    static readonly RuleTable<Player, ClusterNotableCache> ClusterNotableCaches = new();
    static readonly RuleTable<Player, PassiveBuffAuraCache> PassiveBuffAuraCaches = new();

    static bool SetMatches(HashSet<ushort> set, ushort[] snapshot)
    {
        if (set.Count != snapshot.Length) return false;
        for (int i = 0; i < snapshot.Length; i++)
            if (!set.Contains(snapshot[i])) return false;
        return true;
    }

    static bool ListMatches(IReadOnlyList<ushort> list, ushort[] snapshot)
    {
        if (list.Count != snapshot.Length) return false;
        for (int i = 0; i < snapshot.Length; i++)
            if (list[i] != snapshot[i]) return false;
        return true;
    }

    static IReadOnlyList<ushort> AllocatedClusterNotableGraphIds(Player player)
    {
        var clusterPassives = player.Character.ClusterPassives;
        if (clusterPassives.Count == 0) return [];
        var items = ItemsOf(player);
        long itemChanges = items.Changes;
        long alsoGrantRev = ClusterJewelStats.AlsoGrantHookRevision;
        long specialSkillsRev = ClusterJewelStats.SpecialSkillsRevision;
        long itemExtraModsRev = GameEvents.ItemExtraMods.Revision;
        long itemModsRev = Program.Items.Mods.Revision;
        long markerStatRev = AtlasClusterPassives.MarkerStatRevision;
        bool hardMode = LeagueFor(player).HardMode;
        long dataRev = GameData.Current.Revision;
        long overlayRev = GameData.OverlayRevision;
        var cache = ClusterNotableCaches.GetOrCreateValue(player);
        lock (cache)
        {
            if (ReferenceEquals(cache.Items, items) && cache.ItemChanges == itemChanges
                && cache.AlsoGrantRevision == alsoGrantRev
                && cache.SpecialSkillsRevision == specialSkillsRev
                && cache.ItemExtraModsRevision == itemExtraModsRev
                && cache.ItemModsRevision == itemModsRev
                && cache.MarkerStatRevision == markerStatRev
                && cache.HardMode == hardMode
                && cache.DataRevision == dataRev && cache.OverlayRevision == overlayRev
                && ReferenceEquals(cache.ClusterSet, clusterPassives)
                && SetMatches(clusterPassives, cache.ClusterSnapshot))
                return cache.Result;
        }
        var result = ClusterJewelStats.AllocatedNotableGraphIds(player,
            items.Items(PlayerInventories.PassiveJewels));
        ushort[] snapshot = [.. clusterPassives];
        lock (cache)
        {
            cache.ClusterSet = clusterPassives;
            cache.ClusterSnapshot = snapshot;
            cache.Items = items;
            cache.ItemChanges = itemChanges;
            cache.AlsoGrantRevision = alsoGrantRev;
            cache.SpecialSkillsRevision = specialSkillsRev;
            cache.ItemExtraModsRevision = itemExtraModsRev;
            cache.ItemModsRevision = itemModsRev;
            cache.MarkerStatRevision = markerStatRev;
            cache.HardMode = hardMode;
            cache.DataRevision = dataRev;
            cache.OverlayRevision = overlayRev;
            cache.Result = result;
        }
        return result;
    }

    /// <summary>Zero-allocation fast-out: true only when the character has a passive/ascendancy/descendancy node
    /// with a <c>PassiveSkillBuffs</c> row or any allocated Cluster Jewel passives.</summary>
    static bool HasRelevantPassiveBuffs(Player player)
    {
        var c = player.Character;
        if (c.ClusterPassives.Count > 0) return true;
        bool hardMode = LeagueFor(player).HardMode;
        if (PassiveBuffAuras.AnyFor(c.Passives, hardMode)
            || PassiveBuffAuras.AnyFor(c.MainAscendancy.Allocated, hardMode)
            || PassiveBuffAuras.AnyFor(c.DescendancyNodes, hardMode)
            || PassiveBuffAuras.AnyFor(Game.JewelAllocatedNodes(player), hardMode))
            return true;
        return ForbiddenPassives.GrantedFor(player) is ushort fg
            && PassiveBuffAuras.AnyFor((IReadOnlyList<ushort>)[fg], hardMode);
    }

    static bool AnyPeerHasRelevantPassiveBuffs(Player player)
    {
        if (player.Instance is not { } instance) return false;
        var peers = instance.PlayersExcept(player.Id);
        for (int i = 0; i < peers.Length; i++)
            if (HasRelevantPassiveBuffs(peers[i])) return true;
        return false;
    }

    static IReadOnlyList<PassiveBuffAuras.Aura> PlayerPassiveBuffAuras(Player player)
    {
        var c = player.Character;
        bool hardMode = LeagueFor(player).HardMode;
        var clusterNodes = AllocatedClusterNotableGraphIds(player);
        var jewelNodes = Game.JewelAllocatedNodes(player);
        ushort? forbidden = ForbiddenPassives.GrantedFor(player);
        long dataRev = GameData.Current.Revision;
        long overlayRev = GameData.OverlayRevision;
        var cache = PassiveBuffAuraCaches.GetOrCreateValue(player);
        lock (cache)
        {
            if (cache.HardMode == hardMode && cache.Forbidden == forbidden
                && cache.DataRevision == dataRev && cache.OverlayRevision == overlayRev
                && ReferenceEquals(cache.ClusterNodes, clusterNodes)
                && ListMatches(c.Passives, cache.Passives)
                && ListMatches(c.MainAscendancy.Allocated, cache.Ascendancy)
                && SetMatches(c.DescendancyNodes, cache.Descendancy)
                && ListMatches(jewelNodes, cache.JewelNodes))
                return cache.Result;
        }
        IReadOnlyList<ushort> ascendancy = (forbidden, jewelNodes.Count > 0) switch
        {
            (ushort fg, true) => [.. c.MainAscendancy.Allocated, fg, .. jewelNodes],
            (ushort fg, false) => [.. c.MainAscendancy.Allocated, fg],
            (null, true) => [.. c.MainAscendancy.Allocated, .. jewelNodes],
            (null, false) => c.MainAscendancy.Allocated,
        };
        var result = PassiveBuffAuras.For(c.Passives, ascendancy, c.DescendancyNodes, clusterNodes, hardMode);
        ushort[] passivesSnap = [.. c.Passives];
        ushort[] ascSnap = [.. c.MainAscendancy.Allocated];
        ushort[] descSnap = [.. c.DescendancyNodes];
        ushort[] jewelSnap = jewelNodes.Count == 0 ? [] : [.. jewelNodes];
        lock (cache)
        {
            cache.Passives = passivesSnap;
            cache.Ascendancy = ascSnap;
            cache.Descendancy = descSnap;
            cache.ClusterNodes = clusterNodes;
            cache.JewelNodes = jewelSnap;
            cache.Forbidden = forbidden;
            cache.HardMode = hardMode;
            cache.DataRevision = dataRev;
            cache.OverlayRevision = overlayRev;
            cache.Result = result;
        }
        return result;
    }

    static bool IsSharedAllyAura(PassiveBuffAuras.Aura aura) =>
        SharedAllyAuraTemplates.Contains(aura.Template);

    static bool IsStatefulSelfBuff(PassiveBuffAuras.Aura aura) =>
        StatefulSelfBuffTemplates.Contains(aura.Template);

    static int StatValueFrom(PassiveBuffAuras.Aura aura, uint key)
    {
        for (int i = 0; i < aura.Stats.Count; i++)
            if (aura.Stats[i].Key == key) return aura.Stats[i].Value;
        return 0;
    }

    // ---- Champion First to Strike, Last to Fall: permanent Intimidate on full-life hit ----

    static DamagePacket ObserveFullLifeHitForIntimidate(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SpawnedMonster monster, DamagePacket rolled)
    {
        if (monster.Hostile && MonsterOnFullLife(monster))
        {
            if (EffectRules.Listens(player, EffectRules.What.Hit)
                || playerStats.GetValueOrDefault(Stat.PermanentlyIntimidateEnemiesYouHitOnFullLife) != 0
                    && !double.IsPositiveInfinity(monster.IntimidatedUntil)
                || playerStats.GetValueOrDefault(Stat.CrushOnHitMsVsFullLifeEnemies) > 0)
            {
                FullLifeHitMarks.GetOrCreateValue(monster).MarkedAt = AreaTime(player);
                AnyFullLifeHitMarks = true;
            }
        }
        else if (AnyFullLifeHitMarks && FullLifeHitMarks.TryGetValue(monster, out var stale))
            stale.MarkedAt = double.NegativeInfinity;
        return rolled;
    }

    internal static bool WasFullLifeAtHitLocked(SpawnedMonster monster, double now) =>
        MonsterOnFullLife(monster)
        || (AnyFullLifeHitMarks && FullLifeHitMarks.TryGetValue(monster, out var mark) && double.IsFinite(mark.MarkedAt) && Math.Abs(now - mark.MarkedAt) <= 0.5);

    internal static bool ConsumeFullLifeHitMark(SpawnedMonster monster, double now)
    {
        if (!AnyFullLifeHitMarks || !FullLifeHitMarks.TryGetValue(monster, out var mark)) return false;
        double markedAt = mark.MarkedAt;
        mark.MarkedAt = double.NegativeInfinity;
        return double.IsFinite(markedAt) && Math.Abs(now - markedAt) <= 0.5;
    }

    // ---- Deadeye Gale Force & Wind Ward + Champion Low-Life Adrenaline hooks ----

    static int _ascendancyEventRulesInstalled;

    /// <summary>Registers the ascendancy rules that ride on shared calculations (Spirit Infusion's spell hit more, the
    /// Ranger ailment multiplier). Idempotent and safe to call from both <c>GameModule.Load</c> and unit tests.</summary>
    public static IDisposable InstallAscendancyEventRules()
    {
        if (Interlocked.Exchange(ref _ascendancyEventRulesInstalled, 1) != 0) return NoopDisposable.Instance;
        const string owner = "Game";
        var spellHit = GameEvents.SpellHit.Add(owner, SpiritInfusionSpellHit);
        var derived = GameEvents.DerivedStats.Add(owner, NonDamagingAilmentDerivedStats);
        return new AscendancyEventRules(spellHit, derived);
    }

    sealed class AscendancyEventRules(IDisposable spellHit, IDisposable derived) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            spellHit.Dispose();
            derived.Dispose();
            Interlocked.Exchange(ref _ascendancyEventRulesInstalled, 0);
        }
    }

    /// <summary>Occultist Unhallowed Rite: Spirit Infusion's more damage for a channelling spell's hit (GameEvents.SpellHit).</summary>
    internal static DamagePacket SpiritInfusionSpellHit(DamagePacket hit, Func<uint, int> get, IReadOnlySet<int> skillTypes) =>
        skillTypes.Contains(47) && SpiritInfusionDamageFactor(get) is not 1 and var factor ? hit.Scale(factor) : hit;

    internal static double SpiritInfusionDamageFactor(Func<uint, int> get) =>
        Math.Max(0, 1 + get(Stat.ChannellingSpellDamagePlusPctFinalFromSpiritInfusion) / 100d);

    /// <summary>GameEvents.DerivedStats: Fury of Nature's hidden Ranger stat ("more effect of Non-Damaging Elemental
    /// Ailments"; every non-damaging ailment is elemental) feeds the generic final multiplier the ailment calculations read.</summary>
    internal static void NonDamagingAilmentDerivedStats(Player player, StatMap stats)
    {
        if (stats.GetValueOrDefault(Stat.RangerHiddenAscendancyNonDamagingElementalAilmentEffectPlusPctFinal) is not (not 0 and int ranger))
            return;
        stats[Stat.VirtualNonDamagingAilmentEffectPlusPctFinal] = ActorScale.Saturate(
            (long)stats.GetValueOrDefault(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal) + ranger);
    }

    /// <summary>Records an attack for Inquisitor Instruments of Zeal (Fanaticism).</summary>
    public static void RecordFanaticismAttack(Player player, double now)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        var cached = player.StatSourcesCache?.Sources;
        if (cached is not null && cached.GetValueOrDefault(Stat.MaximumFanaticismCharges) <= 0
            && cached.GetValueOrDefault(Stat.GainXFanaticChargesEverySecondIfHaveAttackedInPastSecond) <= 0)
            return;
        var state = AscendancyBuffStates.GetOrCreateValue(player);
        state.FanaticLastAttackAt = now;
        if (!double.IsFinite(state.FanaticNextChargeAt))
            state.FanaticNextChargeAt = now;
    }

    static bool HasFanaticismSource([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] IReadOnlyDictionary<uint, int>? sources) =>
        sources is not null
        && sources.GetValueOrDefault(Stat.MaximumFanaticismCharges) > 0
        && sources.GetValueOrDefault(Stat.GainXFanaticChargesEverySecondIfHaveAttackedInPastSecond) > 0;

    static void PresentFanaticismLocked(Player player, AscendancyBuffState state, double now)
    {
        bool active = player.PlayerLife > 0 && now < state.FanaticismUntil;
        int charges = player.PlayerLife > 0 && now < state.FanaticChargeUntil ? state.FanaticCharges : 0;
        double fanaticismUntil = active ? state.FanaticismUntil : double.NegativeInfinity;
        if (active != state.FanaticismShown || fanaticismUntil != state.FanaticismShownUntil)
        {
            state.FanaticismShown = active;
            state.FanaticismShownUntil = fanaticismUntil;
            if (active)
                player.Area.Buffs.Set(player.Id, new(FanaticismBuffRow, player.Id,
                    U68: Buff.Seconds(Math.Max(0.001, state.FanaticismUntil - now)),
                    Values: [(uint)FanaticismBonusValue, (uint)FanaticismBonusValue, unchecked((uint)-FanaticismBonusValue)]));
            else
                player.Area.Buffs.Clear(player.Id, FanaticismBuffRow, player.Id);
        }
        double chargeUntil = charges > 0 ? state.FanaticChargeUntil : double.NegativeInfinity;
        if (charges != state.FanaticShownCharges || chargeUntil != state.FanaticShownUntil)
        {
            state.FanaticShownCharges = charges;
            state.FanaticShownUntil = chargeUntil;
            if (charges > 0)
                player.Area.Buffs.Set(player.Id, new(FanaticChargeBuffRow, player.Id,
                    U68: Buff.Seconds(Math.Max(0.001, chargeUntil - now)), Stacks: (ushort)charges));
            else
                player.Area.Buffs.Clear(player.Id, FanaticChargeBuffRow, player.Id);
        }
    }

    static void PresentSpiritInfusionLocked(Player player, AscendancyBuffState state)
    {
        int stacks = player.PlayerLife > 0 ? state.SpiritInfusionStacks : 0;
        if (stacks == state.SpiritInfusionShownStacks) return;
        state.SpiritInfusionShownStacks = stacks;
        if (stacks > 0)
            player.Area.Buffs.Set(player.Id, new(SpiritInfusionBuffRow, player.Id,
                Stacks: (ushort)stacks,
                Values: [
                    (uint)(SpiritInfusionEsDelayPerStack * stacks),
                    (uint)(SpiritInfusionDamagePerStack * stacks),
                    (uint)(SpiritInfusionManaCostPerStack * stacks),
                ]));
        else
            player.Area.Buffs.Clear(player.Id, SpiritInfusionBuffRow, player.Id);
    }

    /// <summary>Records one skill use for Deadeye Gathering Winds / Wind Ward (adds a 4-second Gale Force stack,
    /// capped at 10 independent stacks; an 11th replaces the earliest-expiring stack).</summary>
    public static void RecordGaleForceSkillUse(Player player, double now)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || !HasRelevantPassiveBuffs(player)) return;
        var cached = player.StatSourcesCache?.Sources;
        bool hasGaleSource;
        if (cached is not null)
            hasGaleSource = cached.GetValueOrDefault(Stat.TailwindEffectOnSelfPlusPctPerGaleForce) > 0
                || cached.GetValueOrDefault(Stat.DamageTakenPlusPctFinalPerGaleForce) != 0;
        else
        {
            hasGaleSource = false;
            var auras = PlayerPassiveBuffAuras(player);
            for (int i = 0; i < auras.Count; i++)
                if (auras[i].Template == DeadeyeTailwindTemplate) { hasGaleSource = true; break; }
        }
        if (!hasGaleSource) return;
        var state = AscendancyBuffStates.GetOrCreateValue(player);
        state.AddGaleForce(now);
        PresentGaleForceLocked(player, state, now);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Called when an enemy hit lands on the player (including blocked hits, excluding evaded/dodged hits):
    /// clears all Gale Force stacks for Wind Ward (<c>lose_all_gale_force_when_hit</c>) and immediately evaluates
    /// Champion First to Strike, Last to Fall low-life Adrenaline.</summary>
    public static void OnPlayerHitAscendancyLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats, uint? lifeBefore = null)
    {
        LoseGaleForceOnHitLocked(player, now, stats);
        CheckLowLifeAdrenalineLocked(player, now, stats, lifeBefore);
    }

    static void LoseGaleForceOnHitLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.LoseAllGaleForceWhenHit) != 0
            && AscendancyBuffStates.TryGetValue(player, out var state) && state.GaleForceExpiries.Count > 0)
        {
            state.GaleForceExpiries.Clear();
            PresentGaleForceLocked(player, state, now);
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    /// <summary>Champion First to Strike, Last to Fall: when reaching Low Life without Adrenaline, grants Adrenaline
    /// for 20s (10s Hardmode), removes all ailments &amp; burning, and recovers 25% of Maximum Life.</summary>
    public static bool CheckLowLifeAdrenalineLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats,
        uint? lifeBefore = null)
    {
        if (player.Closed || player.LeavingArea) return false;
        int seconds = stats.GetValueOrDefault(Stat.GainAdrenalineForXSecondsOnLowLifeUnlessYouHaveAdrenaline);
        if (seconds <= 0 || player.PlayerLife == 0)
        {
            if (AscendancyBuffStates.TryGetValue(player, out var inactive)) inactive.ChampionWasLowLife = null;
            return false;
        }
        var state = AscendancyBuffStates.GetOrCreateValue(player);
        bool low = CriticalOnLowLife(player, stats);
        bool wasLow = lifeBefore is uint before ? CriticalOnLowLife(before, player.PlayerMaxLife, stats)
            : state.ChampionWasLowLife ?? low;
        state.ChampionWasLowLife = low;
        if (!low || wasLow || player.WardBreak.Adrenaline(now)) return false;
        double milliseconds = seconds * 1000d / RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
        if (!player.WardBreak.GrantAdrenaline(now, milliseconds, Stat.GainAdrenalineForXSecondsOnLowLifeUnlessYouHaveAdrenaline))
            return false;
        ApplyOnGainAdrenalineEffectsLocked(player, now, stats);
        state.ChampionWasLowLife = CriticalOnLowLife(player, stats);
        EnsureWardBreakPools(player);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }

    /// <summary>Applies Champion on-gaining-Adrenaline effects: removing all ailments and burning
    /// (<c>remove_ailments_and_burning_on_gaining_adrenaline</c>) and recovering a percentage of maximum life
    /// (<c>recover_%_life_when_gaining_adrenaline</c>).</summary>
    public static void ApplyOnGainAdrenalineEffectsLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.RemoveAilmentsAndBurningOnGainingAdrenaline) != 0)
        {
            player.ElementalAilments.ClearEffects();
            player.IncomingAilments.Clear();
            RemovePlayerAlternateElementalAilments(player, now);
        }
        int recoverPct = stats.GetValueOrDefault(Stat.RecoverPctLifeWhenGainingAdrenaline);
        if (recoverPct > 0 && player.PlayerLife > 0 && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            double carry = 0;
            uint maxLife = player.Pools.Life > 0 ? player.Pools.Life : player.PlayerMaxLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife,
                (double)maxLife * recoverPct / 100.0, ref carry, minimum: 1);
            TrimLeechLocked(player);
        }
    }

    // ---- Champion Master of Metal: added physical damage per Impale on target ----

    /// <summary>Master of Metal (<c>ChampionDamageAgainstImpaled</c>): returns the flat added physical damage range
    /// for hitting <paramref name="target"/> based on its current Impale stack count (6 to 12 per Impale).</summary>
    public static DamageRange MasterOfMetalAddedPhysical(IReadOnlyDictionary<uint, int> stats, SpawnedMonster target)
    {
        int max = stats.GetValueOrDefault(Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy);
        if (max <= 0) return default;
        int stacks = target.Impale.Stacks;
        if (stacks <= 0) return default;
        int min = Math.Max(0, stats.GetValueOrDefault(Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy));
        return new((long)min * stacks, (long)max * stacks);
    }

    // ---- PlayerStatSources: Heartstopper, Tailwind/Gale Force/Wind Ward, Master of Metal, Replenishing Presence ----

    readonly record struct AllyPassiveAuras(bool HasTailwind, int TailwindActionSpeedMinusPct,
        int ImpaleMinPhys, int ImpaleMaxPhys, int ReplenishingLifeRegenPerMin, int ImpaledArmour);

    static int MasterOfMetalSharedArmour(Player source, double now, IReadOnlyDictionary<uint, int>? stats, bool allowPassiveFallback)
    {
        if (!source.RecentEvents.Happened(ImpaledRecentEvent, now)) return 0;
        const uint stat = Stat.YouAndNearbyAlliesArmourPlusIfHaveImpaledRecently;
        int armour = stats?.GetValueOrDefault(stat) ?? 0;
        if (armour > 0 || !allowPassiveFallback || LeagueFor(source).HardMode) return armour;
        var tree = PassivesFor(source);
        foreach (ushort id in source.Character.MainAscendancy.Allocated)
            if (tree.Find(id) is { } node)
                foreach (var (key, value) in node.Stats)
                    if (key == stat) armour = Math.Max(armour, value);
        if (ForbiddenPassives.GrantedFor(source) is ushort forbidden && tree.Find(forbidden) is { } granted)
            foreach (var (key, value) in granted.Stats)
                if (key == stat) armour = Math.Max(armour, value);
        return armour;
    }

    static int MasterOfMetalNearbyArmour(Player player, (int X, int Y) at, double now)
    {
        int armour = 0;
        foreach (var source in AreaPlayers(player))
            if (source.PlayerLife > 0 && Dist(at, source.Walk.Position(now)) <= MasterOfMetalArmourRadius)
                armour = Math.Max(armour, MasterOfMetalSharedArmour(source, now, source.StatSourcesCache?.Sources,
                    PlayerPassiveBuffAuras(source).Any(aura => aura.Template == MasterOfMetalTemplate)));
        return armour;
    }

    static AllyPassiveAuras CollectAllyPassiveAuras(Player player, double now, IReadOnlyDictionary<uint, int>? selfSources,
        (int X, int Y)? recipient = null)
    {
        if (player.PlayerLife == 0) return default;
        bool hasTailwind = false;
        int tailwindSpeed = 0;
        int impaleMin = 0, impaleMax = 0;
        int regenPerMin = 0;
        int impaledArmour = 0;

        void FoldFrom(Player source, bool isSelf, (int X, int Y) here)
        {
            if (source.PlayerLife == 0) return;
            bool relevant = HasRelevantPassiveBuffs(source);
            double dist = isSelf ? 0 : Dist(here, source.Walk.Position(now));
            bool hasMasterOfMetal = false;
            if (relevant)
            {
                var auras = PlayerPassiveBuffAuras(source);
                for (int i = 0; i < auras.Count; i++)
                {
                    var aura = auras[i];
                    if (aura.Radius <= 0 || !aura.AffectsPlayerAndAllies || !IsSharedAllyAura(aura)) continue;
                    if (!isSelf && dist > aura.Radius) continue;
                    switch (aura.Template)
                    {
                        case DeadeyeTailwindTemplate:
                        case ScionTailwindTemplate:
                            hasTailwind = true;
                            int speed = StatValueFrom(aura, Stat.ActionSpeedMinusPct);
                            if (speed < tailwindSpeed) tailwindSpeed = speed;
                            break;
                        case MasterOfMetalTemplate:
                            hasMasterOfMetal = true;
                            impaleMin = Math.Max(impaleMin, StatValueFrom(aura, Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy));
                            impaleMax = Math.Max(impaleMax, StatValueFrom(aura, Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy));
                            break;
                        case ReplenishingPresenceTemplate:
                            regenPerMin = Math.Max(regenPerMin, StatValueFrom(aura, Stat.LifeRegenerationRatePerMinutePct));
                            break;
                    }
                }
            }
            if (isSelf || dist <= MasterOfMetalArmourRadius)
                impaledArmour = Math.Max(impaledArmour, MasterOfMetalSharedArmour(source, now,
                    isSelf ? selfSources : source.StatSourcesCache?.Sources, !isSelf && hasMasterOfMetal));
        }

        var pos = recipient ?? player.Walk.Position(now);
        FoldFrom(player, isSelf: recipient is null, pos);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                FoldFrom(peer, isSelf: false, pos);

        return new(hasTailwind, tailwindSpeed, impaleMin, impaleMax, regenPerMin, impaledArmour);
    }

    /// <summary>Evaluates Heartstopper's current phase for <paramref name="player"/> at <paramref name="now"/>:
    /// <c>(HitPhase, RemainingSeconds, HitPct, DotPct)</c>, or <c>null</c> when Heartstopper is not allocated.</summary>
    public static (bool HitPhase, double RemainingSeconds, int HitPct, int DotPct)? HeartstopperPhaseAt(Player player, double now)
    {
        if (player.PlayerLife == 0 || !HasRelevantPassiveBuffs(player)) return null;
        PassiveBuffAuras.Aura? template = null;
        var auras = PlayerPassiveBuffAuras(player);
        for (int i = 0; i < auras.Count; i++)
            if (auras[i].Radius == 0 && auras[i].Template == HeartstopperTemplate) { template = auras[i]; break; }
        if (template is null) return null;
        var state = AscendancyBuffStates.GetOrCreateValue(player);
        if (!double.IsFinite(state.HeartstopperStartedAt) || now < state.HeartstopperStartedAt)
            state.HeartstopperStartedAt = now;
        double elapsed = Math.Max(0, now - state.HeartstopperStartedAt);
        long index = (long)Math.Floor(elapsed / HeartstopperPhaseSeconds);
        bool hitPhase = (index & 1) == 0;
        double remaining = HeartstopperPhaseSeconds - (elapsed - index * HeartstopperPhaseSeconds);
        return (hitPhase, Math.Max(0.001, remaining),
            StatValueFrom(template, Stat.TricksterHitDamageTakenPlusPctFinal),
            StatValueFrom(template, Stat.TricksterDamageOverTimeTakenPlusPctFinal));
    }

    /// <summary><c>GameEvents.PlayerStatSources</c>: injects active Heartstopper phase stat, Tailwind / Gale Force /
    /// Wind Ward stats, Master of Metal impale damage &amp; recent-impale armour, and Replenishing Presence life regen
    /// (zero allocation when none apply).</summary>
    public static Dictionary<uint, int> WithAscendancyBuffStats(Player player, Dictionary<uint, int> sources)
    {
        if (player.PlayerLife == 0) return sources;
        bool hasSelf = HasRelevantPassiveBuffs(player);
        bool hasState = AscendancyBuffStates.TryGetValue(player, out var state);
        bool hasSelfArmour = sources.GetValueOrDefault(Stat.YouAndNearbyAlliesArmourPlusIfHaveImpaledRecently) > 0;
        int hallowingPerStack = sources.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsLightningDamagePerHallowingFlameConsumedByAllyUpTo80Pct);
        double vaalTailwindUntil = VaalTailwindUntil(player);
        if (!hasSelf && !hasState && !hasSelfArmour && hallowingPerStack <= 0 && vaalTailwindUntil == 0 && !AnyPeerHasRelevantPassiveBuffs(player))
            return sources;
        double now = AreaTime(player);
        var heartstopper = hasSelf ? HeartstopperPhaseAt(player, now) : null;
        var allyAuras = CollectAllyPassiveAuras(player, now, sources);
        int galeStacks = hasState ? state!.PruneGaleForce(now) : 0;
        bool fanaticismActive = hasState && now < state!.FanaticismUntil;
        int spiritStacks = hasState ? state!.SpiritInfusionStacks : 0;
        long hallowingConsumed = hallowingPerStack > 0 ? player.RecentEvents.Amount(HallowingFlameConsumedEvent, now) : 0;

        if (vaalTailwindUntil > 0) StatsChangeAt(vaalTailwindUntil, () => ResourceEffectsTime(player));
        bool needsTailwind = (allyAuras.HasTailwind || vaalTailwindUntil > 0) && sources.GetValueOrDefault(Stat.HasTailwind) == 0;
        bool needsChange = heartstopper.HasValue || needsTailwind || galeStacks > 0 || fanaticismActive
            || spiritStacks > 0 || hallowingConsumed > 0
            || allyAuras.ImpaleMaxPhys > 0 || allyAuras.ReplenishingLifeRegenPerMin > 0 || allyAuras.ImpaledArmour > 0;
        if (!needsChange) return sources;

        var merged = new Dictionary<uint, int>(sources);
        if (fanaticismActive)
        {
            merged[Stat.FanaticismHandCastSpeedPlusPctFinal] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.FanaticismHandCastSpeedPlusPctFinal) + FanaticismBonusValue);
            merged[Stat.FanaticismHandCastAreaOfEffectPlusPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.FanaticismHandCastAreaOfEffectPlusPct) + FanaticismBonusValue);
            merged[Stat.FanaticismHandCastManaCostPlusPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.FanaticismHandCastManaCostPlusPct) - FanaticismBonusValue);
        }
        if (spiritStacks > 0)
        {
            merged[Stat.EnergyShieldDelayMinusPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.EnergyShieldDelayMinusPct) + (long)spiritStacks * SpiritInfusionEsDelayPerStack);
            merged[Stat.ChannellingSpellDamagePlusPctFinalFromSpiritInfusion] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.ChannellingSpellDamagePlusPctFinalFromSpiritInfusion) + (long)spiritStacks * SpiritInfusionDamagePerStack);
            merged[Stat.ChannellingSpellManaCostPlusPctFinalFromSpiritInfusion] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.ChannellingSpellManaCostPlusPctFinalFromSpiritInfusion) + (long)spiritStacks * SpiritInfusionManaCostPerStack);
        }
        if (hallowingConsumed > 0)
        {
            int extraLightning = (int)Math.Min(80L, hallowingConsumed * hallowingPerStack);
            if (extraLightning > 0)
                merged[Stat.PhysicalDamagePctToAddAsLightning] = ActorScale.Saturate(
                    (long)merged.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsLightning) + extraLightning);
            merged[Stat.HallowingFlameConsumedByAllyRecently] = (int)Math.Min(int.MaxValue, hallowingConsumed);
        }
        if (heartstopper is var (hitPhase, _, hitPct, dotPct))
        {
            uint key = hitPhase ? Stat.TricksterHitDamageTakenPlusPctFinal : Stat.TricksterDamageOverTimeTakenPlusPctFinal;
            int value = hitPhase ? hitPct : dotPct;
            if (value != 0) merged[key] = ActorScale.Saturate((long)merged.GetValueOrDefault(key) + value);
        }
        if (needsTailwind)
        {
            merged[Stat.HasTailwind] = 1;
            int speed = allyAuras.TailwindActionSpeedMinusPct != 0 ? allyAuras.TailwindActionSpeedMinusPct : -8;
            merged[Stat.ActionSpeedMinusPct] = ActorScale.Saturate((long)merged.GetValueOrDefault(Stat.ActionSpeedMinusPct) + speed);
        }
        if (galeStacks > 0)
        {
            merged[Stat.GaleForceStacks] = galeStacks;
            int perStack = merged.GetValueOrDefault(Stat.TailwindEffectOnSelfPlusPctPerGaleForce);
            if (perStack > 0)
                merged[Stat.TailwindEffectOnSelfPlusPct] = ActorScale.Saturate(
                    (long)merged.GetValueOrDefault(Stat.TailwindEffectOnSelfPlusPct) + (long)galeStacks * perStack);
            int perTaken = merged.GetValueOrDefault(Stat.DamageTakenPlusPctFinalPerGaleForce);
            if (perTaken != 0)
                merged[WindWardDamageTakenFinalStat] = ActorScale.Saturate((long)galeStacks * perTaken);
        }
        if (allyAuras.ImpaleMaxPhys > 0)
        {
            merged[Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy) + allyAuras.ImpaleMinPhys);
            merged[Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy) + allyAuras.ImpaleMaxPhys);
        }
        if (allyAuras.ReplenishingLifeRegenPerMin > 0)
            merged[Stat.LifeRegenerationRatePerMinutePct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) + allyAuras.ReplenishingLifeRegenPerMin);
        if (allyAuras.ImpaledArmour > 0)
            merged[Stat.BasePhysicalDamageReductionRating] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + allyAuras.ImpaledArmour);
        return merged;
    }

    // ---- AreaTick: Heartstopper rotation, Gale Force expiry, Frigid Wake & Withering Presence pulses,
    //      First to Strike low-life check, Ramako/Settling Ash stationary transitions, and buff presentation ----

    static void PresentGaleForceLocked(Player player, AscendancyBuffState state, double now)
    {
        int count = player.PlayerLife > 0 ? state.PruneGaleForce(now) : 0;
        double latest = count > 0 ? state.LatestGaleForceExpiry() : double.NegativeInfinity;
        if (count == state.GaleForceShownStacks && latest == state.GaleForceShownUntil) return;
        state.GaleForceShownStacks = count;
        state.GaleForceShownUntil = latest;
        if (count > 0)
            player.Area.Buffs.Set(player.Id, new(GaleForceBuffRow, player.Id,
                U68: Buff.Seconds(Math.Max(0.001, latest - now)), Stacks: (ushort)count));
        else
            player.Area.Buffs.Clear(player.Id, GaleForceBuffRow, player.Id);
    }

    /// <summary>Executes one Occultist Frigid Wake pulse at <paramref name="now"/>: rolls <paramref name="chancePct"/>%
    /// to freeze each living hostile non-frozen enemy within 60 cells for 0.4s (base, modified by freeze duration).</summary>
    public static int PulseFrigidWakeLocked(Player player, double now, int chancePct, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (player.PlayerLife == 0 || chancePct <= 0 || InTown(player)
            || MonsterElementalAilments.CannotInflict("freeze", playerStats.GetValueOrDefault)) return 0;
        var here = player.Walk.Position(now);
        var rng = AreaRng(player);
        double area = AilmentArea(playerStats.GetValueOrDefault, _ => 0, spell: false);
        int frozen = 0;
        foreach (var (_, m) in player.Area.MonstersNear(here, FrigidWakeRadius))
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable || m.EntranceGrace) continue;
            if (Dist(here, m.Walk.Position(now)) > FrigidWakeRadius) continue;
            if (m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0) continue;
            if (!RandomRolls.Chance(chancePct, 100, rng)) continue;
            bool cursed = m.HasCurses && m.Curses.HasActive(now);
            int AttackerStat(uint stat) => ActorScale.Saturate((long)playerStats.GetValueOrDefault(stat)
                + (cursed && stat == Stat.VirtualFreezeDurationPlusPct
                    ? playerStats.GetValueOrDefault(Stat.FreezeDurationAgainstCursedEnemiesPlusPct) : 0));
            if (m.Ailments.Freeze(FrigidWakeFreezeSeconds, now, AttackerStat,
                name => m.Effects[name], area) is { } effect)
            {
                InflictedLocked(player, m, effect);
                player.RecentEvents.Record(StatConditions.FrozeEnemy, now);
                ApplyPolaricFrostOnFreezeLocked(player, m, now);
                frozen++;
            }
        }
        return frozen;
    }

    /// <summary>Executes one Occultist Withering Presence pulse at <paramref name="now"/>: inflicts 1 stack of
    /// Withered for <paramref name="durationMs"/> ms (scaled by wither expiry modifiers) on every living hostile enemy
    /// within 60 cells.</summary>
    public static int PulseWitheringPresenceLocked(Player player, double now, int durationMs, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (player.PlayerLife == 0 || durationMs <= 0 || InTown(player)) return 0;
        var here = player.Walk.Position(now);
        double seconds = WitherDurationSeconds(durationMs / 1000.0, playerStats.GetValueOrDefault);
        if (seconds <= 0) return 0;
        var rng = AreaRng(player);
        int withered = 0;
        foreach (var (_, m) in player.Area.MonstersNear(here, WitheringPresenceRadius))
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable || m.EntranceGrace) continue;
            if (Dist(here, m.Walk.Position(now)) > WitheringPresenceRadius) continue;
            ApplyWitherStacksLocked(m, 1, seconds, playerStats.GetValueOrDefault, now, player.Id, rng, applyResistances: true, reflectTo: player);
            withered++;
        }
        return withered;
    }

    static bool NeedsAscendancyTick(Player player) =>
        AscendancyBuffStates.TryGetValue(player, out _)
        || player.ResourceEffectsState is ResourceEffectsState { VaalTailwindUses.Count: > 0 }
        || HasPassiveBuffTick(player);

    static bool HasPassiveBuffTick(Player player) =>
        HasRelevantPassiveBuffs(player)
        || HasStatTailwindActive(player)
        || (AscendancyBuffStates.TryGetValue(player, out var twState) && twState.ShownTailwind)
        || (player.PlayerLife > 0 && player.StatSourcesCache?.Sources is { } cached
            && (cached.GetValueOrDefault(Stat.GainAdrenalineForXSecondsOnLowLifeUnlessYouHaveAdrenaline) > 0
                || cached.GetValueOrDefault(Stat.GainSpiritInfusionEveryXMsWhileChannellingSpells) > 0
                || HasFanaticismSource(cached)))
        || AnyPeerHasRelevantPassiveBuffs(player);

    /// <summary>Steps all stateful Ascendancy &amp; Cluster passive buffs for <paramref name="player"/> at area time
    /// <paramref name="now"/>.</summary>
    public static void StepAscendancyBuffsLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || !NeedsAscendancyTick(player)) return;

        if (!AscendancyBuffStates.TryGetValue(player, out var state))
        {
            state = new() { VaalTailwindOnly = !HasPassiveBuffTick(player) };
            AscendancyBuffStates.Add(player, state);
        }
        else if (state.VaalTailwindOnly && HasPassiveBuffTick(player)) state.VaalTailwindOnly = false;
        bool statsDirty = false;
        bool nearbyDirty = false;

        // 1. Heartstopper alternating 5s Hit / 5s DoT cycle.
        var heartstopper = HeartstopperPhaseAt(player, now);
        int wantedPhase = heartstopper is { } hs ? (hs.HitPhase ? 1 : 2) : 0;
        double hsRemaining = heartstopper?.RemainingSeconds ?? 0;
        if (wantedPhase != state.HeartstopperShownPhase)
        {
            if (state.HeartstopperShownPhase == 1) player.Area.Buffs.Clear(player.Id, HeartstopperHitBuffRow, player.Id);
            else if (state.HeartstopperShownPhase == 2) player.Area.Buffs.Clear(player.Id, HeartstopperDotBuffRow, player.Id);
            if (wantedPhase == 1)
                player.Area.Buffs.Set(player.Id, new(HeartstopperHitBuffRow, player.Id,
                    U68: Buff.Seconds(hsRemaining), Values: [unchecked((uint)heartstopper!.Value.HitPct)]));
            else if (wantedPhase == 2)
                player.Area.Buffs.Set(player.Id, new(HeartstopperDotBuffRow, player.Id,
                    U68: Buff.Seconds(hsRemaining), Values: [unchecked((uint)heartstopper!.Value.DotPct)]));
            state.HeartstopperShownPhase = wantedPhase;
            if (wantedPhase == 0) state.HeartstopperStartedAt = double.NegativeInfinity;
            statsDirty = true;
        }

        // 2. Gale Force expiry & buff presentation.
        if (player.PlayerLife == 0 && state.GaleForceExpiries.Count > 0)
            state.GaleForceExpiries.Clear();
        int galeStacks = state.PruneGaleForce(now);
        PresentGaleForceLocked(player, state, now);
        if (galeStacks != state.LastGaleForceStatCount)
        {
            state.LastGaleForceStatCount = galeStacks;
            statsDirty = true;
        }

        // 3. Player + nearby ally buff icons (Tailwind, Master of Metal, Replenishing Presence).
        var allyAuras = CollectAllyPassiveAuras(player, now, player.StatSourcesCache?.Sources);
        bool vaalTailwind = VaalTailwindUntil(player) > 0;
        bool tailwind = allyAuras.HasTailwind || vaalTailwind || HasStatTailwindActive(player);
        if (!vaalTailwind && player.ResourceEffectsState is ResourceEffectsState { VaalTailwindUses: not null } resources)
            resources.VaalTailwindUses = null;
        int tailwindSpeed = allyAuras.HasTailwind ? allyAuras.TailwindActionSpeedMinusPct : -8;
        SyncToggleBuff(player, TailwindBuffRow, tailwind, ref state.ShownTailwind, ref statsDirty,
            tailwind ? [unchecked((uint)tailwindSpeed)] : null);
        SyncToggleBuff(player, MasterOfMetalBuffRow, allyAuras.ImpaleMaxPhys > 0, ref state.ShownMasterOfMetal, ref statsDirty,
            allyAuras.ImpaleMaxPhys > 0 ? [(uint)allyAuras.ImpaleMinPhys, (uint)allyAuras.ImpaleMaxPhys] : null);
        SyncToggleBuff(player, ReplenishingPresenceBuffRow, allyAuras.ReplenishingLifeRegenPerMin > 0,
            ref state.ShownReplenishingPresence, ref statsDirty,
            allyAuras.ReplenishingLifeRegenPerMin > 0 ? [(uint)allyAuras.ReplenishingLifeRegenPerMin] : null);

        // 4. Periodic Occultist pulses (Frigid Wake 4s freeze, Withering Presence 1s wither) & stationary aura transitions.
        int frigidChance = 0, witherMs = 0, settlingAshSeconds = 0;
        bool hasRamako = false;
        if (player.PlayerLife > 0 && HasRelevantPassiveBuffs(player))
        {
            var buffs = PlayerPassiveBuffAuras(player);
            for (int i = 0; i < buffs.Count; i++)
            {
                var buff = buffs[i];
                if (buff.Radius != 0 || !IsStatefulSelfBuff(buff)) continue;
                switch (buff.Template)
                {
                    case FrigidWakeFreezeTemplate:
                        frigidChance = Math.Max(frigidChance, StatValueFrom(buff, Stat.Every4SecondsPctChanceFreezeNonFrozenEnemiesFor300ms));
                        break;
                    case WitheringPresencePulseTemplate:
                        witherMs = Math.Max(witherMs, StatValueFrom(buff, Stat.Every1SecondNearbyEnemiesWitheredForXMs));
                        break;
                    case RamakoNormalTemplate:
                    case RamakoHardmodeTemplate:
                        hasRamako = true;
                        break;
                    case SettlingAshTemplate:
                        settlingAshSeconds = Math.Max(settlingAshSeconds, StatValueFrom(buff, Stat.CoverNearbyEnemiesInAshIfHaventMovedInPastXSeconds));
                        break;
                }
            }
        }

        if (frigidChance > 0 && !InTown(player))
        {
            if (!double.IsFinite(state.NextFrigidWakeAt))
                state.NextFrigidWakeAt = now + FrigidWakeIntervalSeconds;
            else if (now >= state.NextFrigidWakeAt)
            {
                state.NextFrigidWakeAt = now + FrigidWakeIntervalSeconds;
                PulseFrigidWakeLocked(player, now, frigidChance, CharacterPlayerStats(player));
            }
        }
        else state.NextFrigidWakeAt = double.NegativeInfinity;

        if (witherMs > 0 && !InTown(player))
        {
            if (!double.IsFinite(state.NextWitheringPresenceAt))
                state.NextWitheringPresenceAt = now + WitheringPresenceIntervalSeconds;
            else if (now >= state.NextWitheringPresenceAt)
            {
                state.NextWitheringPresenceAt = now + WitheringPresenceIntervalSeconds;
                PulseWitheringPresenceLocked(player, now, witherMs, CharacterPlayerStats(player));
            }
        }
        else state.NextWitheringPresenceAt = double.NegativeInfinity;

        // 5. Ramako / Settling Ash stationary state change triggers EnemyDebuffsTick.
        bool ramakoActive = hasRamako && player.PlayerLife > 0 && !player.Walk.Moving(now);
        if (ramakoActive != state.LastRamakoActive) { state.LastRamakoActive = ramakoActive; nearbyDirty = true; }
        if (double.IsFinite(player.StationarySince) && player.Walk.LastDisplacementAt > player.StationarySince)
            player.StationarySince = player.Walk.LastDisplacementAt;
        bool ashActive = settlingAshSeconds > 0 && player.PlayerLife > 0 && !player.Walk.Moving(now)
            && double.IsFinite(player.StationarySince) && now - player.StationarySince >= settlingAshSeconds;
        if (ashActive != state.LastSettlingAshActive) { state.LastSettlingAshActive = ashActive; nearbyDirty = true; }

        // 6. Champion First to Strike, Last to Fall low-life Adrenaline (catches DoTs / reservations / life costs).
        var cachedStats = player.StatSourcesCache?.Sources;
        if (cachedStats is not null) CheckLowLifeAdrenalineLocked(player, now, cachedStats);

        // 7. Inquisitor Instruments of Zeal (Fanatic Charges -> 5s Fanaticism).
        if (player.PlayerLife == 0)
        {
            state.FanaticCharges = 0;
            state.FanaticChargeUntil = double.NegativeInfinity;
            state.FanaticismUntil = double.NegativeInfinity;
        }
        else if (HasFanaticismSource(cachedStats))
        {
            int maxCharges = Math.Max(1, cachedStats!.GetValueOrDefault(Stat.MaximumFanaticismCharges));
            int gainPerSec = Math.Max(0, cachedStats.GetValueOrDefault(Stat.GainXFanaticChargesEverySecondIfHaveAttackedInPastSecond));
            // Charges keep coming while Fanaticism lasts (stat_descriptions 6962); reaching the maximum again restarts its
            // five seconds (6877) after losing the charges (8285).
            if (state.FanaticCharges > 0 && now >= state.FanaticChargeUntil)
            {
                state.FanaticCharges = 0;
                state.FanaticChargeUntil = double.NegativeInfinity;
            }
            if (gainPerSec > 0 && now - state.FanaticLastAttackAt <= FanaticChargeIntervalSeconds
                && now >= state.FanaticNextChargeAt)
            {
                state.FanaticNextChargeAt = now + FanaticChargeIntervalSeconds;
                state.FanaticCharges = Math.Min(maxCharges, state.FanaticCharges + gainPerSec);
                state.FanaticChargeUntil = now + FanaticChargeDurationSeconds;
                if (state.FanaticCharges >= maxCharges)
                {
                    if (cachedStats.GetValueOrDefault(Stat.LoseAllFanaticChargesOnReachingMaximumFanaticCharges) != 0)
                    {
                        state.FanaticCharges = 0;
                        state.FanaticChargeUntil = double.NegativeInfinity;
                    }
                    if (cachedStats.GetValueOrDefault(Stat.GainFanaticismFor4SecondsOnReachingMaximumFanaticCharges) != 0)
                        state.FanaticismUntil = now + FanaticismDurationSeconds;
                }
            }
        }
        bool fanaticismActiveNow = player.PlayerLife > 0 && now < state.FanaticismUntil;
        PresentFanaticismLocked(player, state, now);
        if (fanaticismActiveNow != state.LastFanaticismActive)
        {
            state.LastFanaticismActive = fanaticismActiveNow;
            statsDirty = true;
        }

        // 9. Occultist Unhallowed Rite (Spirit Infusion gain while channelling a spell, 4s delay then 0.5s decay).
        if (player.PlayerLife == 0)
        {
            state.SpiritInfusionStacks = 0;
            state.SpiritInfusionNextGainAt = double.NegativeInfinity;
            state.SpiritInfusionLastGainAt = double.NegativeInfinity;
            state.SpiritInfusionNextDecayAt = double.NegativeInfinity;
        }
        else
        {
            int intervalMs = (cachedStats ?? CharacterPlayerStats(player)).GetValueOrDefault(Stat.GainSpiritInfusionEveryXMsWhileChannellingSpells);
            bool channellingSpell = intervalMs > 0 && player.PaidChannel is { } ch && PaidChannelCurrent(player, ch)
                && SkillsFor(player).IsSpell(ch.Effect);
            if (channellingSpell)
            {
                double step = intervalMs / 1000.0;
                if (!double.IsFinite(state.SpiritInfusionNextGainAt))
                    state.SpiritInfusionNextGainAt = now + step;
                while (now >= state.SpiritInfusionNextGainAt)
                {
                    state.SpiritInfusionNextGainAt += step;
                    if (state.SpiritInfusionStacks < SpiritInfusionMaxStacks)
                        state.SpiritInfusionStacks++;
                    state.SpiritInfusionLastGainAt = now;
                    state.SpiritInfusionNextDecayAt = double.NegativeInfinity;
                }
            }
            else
            {
                state.SpiritInfusionNextGainAt = double.NegativeInfinity;
            }
            if (state.SpiritInfusionStacks > 0 && now >= state.SpiritInfusionLastGainAt + SpiritInfusionDecayDelaySeconds)
            {
                if (!double.IsFinite(state.SpiritInfusionNextDecayAt))
                    state.SpiritInfusionNextDecayAt = state.SpiritInfusionLastGainAt
                        + SpiritInfusionDecayDelaySeconds + SpiritInfusionDecayIntervalSeconds;
                while (state.SpiritInfusionStacks > 0 && now >= state.SpiritInfusionNextDecayAt)
                {
                    state.SpiritInfusionStacks--;
                    state.SpiritInfusionNextDecayAt += SpiritInfusionDecayIntervalSeconds;
                }
                if (state.SpiritInfusionStacks == 0)
                    state.SpiritInfusionNextDecayAt = double.NegativeInfinity;
            }
        }
        PresentSpiritInfusionLocked(player, state);
        if (state.SpiritInfusionStacks != state.LastSpiritInfusionStatStacks)
        {
            state.LastSpiritInfusionStatStacks = state.SpiritInfusionStacks;
            statsDirty = true;
        }

        if (statsDirty)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            player.ApplyMovementSpeedAt(now);
        }
        if (nearbyDirty) PresentNearby(player);
        if (state.VaalTailwindOnly && !vaalTailwind) AscendancyBuffStates.Remove(player);
    }

    static void SyncToggleBuff(Player player, ushort buffRow, bool active, ref bool shown, ref bool statsDirty,
        uint[]? values = null)
    {
        if (active == shown) return;
        shown = active;
        if (active) player.Area.Buffs.Set(player.Id, new(buffRow, player.Id, Values: values));
        else player.Area.Buffs.Clear(player.Id, buffRow, player.Id);
        statsDirty = true;
    }

    static Task TickAscendancyBuffs(Player player, double dt)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !NeedsAscendancyTick(player))
            return Task.CompletedTask;
        return Send(player, [], null, atGate: () =>
        {
            if (CurrentGameWork && !player.Closed && !player.LeavingArea)
                StepAscendancyBuffsLocked(player, AreaTime(player));
            return null;
        });
    }

    public static void ForgetAscendancyBuffs(Player player)
    {
        if (!AscendancyBuffStates.TryGetValue(player, out var state)) return;
        if (state.HeartstopperShownPhase == 1) player.Area.Buffs.Clear(player.Id, HeartstopperHitBuffRow, player.Id);
        else if (state.HeartstopperShownPhase == 2) player.Area.Buffs.Clear(player.Id, HeartstopperDotBuffRow, player.Id);
        if (state.GaleForceShownStacks > 0) player.Area.Buffs.Clear(player.Id, GaleForceBuffRow, player.Id);
        if (state.ShownTailwind) player.Area.Buffs.Clear(player.Id, TailwindBuffRow, player.Id);
        if (state.ShownMasterOfMetal) player.Area.Buffs.Clear(player.Id, MasterOfMetalBuffRow, player.Id);
        if (state.ShownReplenishingPresence) player.Area.Buffs.Clear(player.Id, ReplenishingPresenceBuffRow, player.Id);
        if (state.FanaticShownCharges > 0) player.Area.Buffs.Clear(player.Id, FanaticChargeBuffRow, player.Id);
        if (state.FanaticismShown) player.Area.Buffs.Clear(player.Id, FanaticismBuffRow, player.Id);
        if (state.SpiritInfusionShownStacks > 0) player.Area.Buffs.Clear(player.Id, SpiritInfusionBuffRow, player.Id);
        AscendancyBuffStates.Remove(player);
    }
}
